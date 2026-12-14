using System.Diagnostics;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Agents.Llm;

public record OllamaSettings(string Endpoint = "http://127.0.0.1:11434/", string Model = "qwen3.5:4b",
    int ContextTokens = 4096, int MaximumOutputTokens = 512, int Seed = 42,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] double Temperature = 0,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int KeepAliveSeconds = 0,
    [property:JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] ModelLifecycleSettings? Lifecycle = null);

public sealed class OllamaAdapter : ILocalModelProvider
{
    private readonly int? _managedThreads;
    private readonly bool _retainManaged;
    private readonly HttpClient _http;
    private readonly OllamaSettings _settings;
    private readonly Uri _endpoint;
    private readonly ModelOwnership _ownership;
    private readonly Action<ModelRequest, string>? _dispatch;
    public OllamaAdapter(OllamaSettings settings, HttpMessageHandler? handler = null, bool trackUse = false,
        Action<ModelRequest, string>? dispatch = null, int? managedThreads = null, bool retainManaged = false)
    {
        _managedThreads = managedThreads;
        _retainManaged = retainManaged;
        if (!Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out var uri) || !uri.IsLoopback ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || uri.AbsolutePath != "/" || string.IsNullOrWhiteSpace(settings.Model) ||
            settings.Model.Length > 120 || settings.Model.Any(char.IsControl) || settings.ContextTokens is < 256 or > 4096 ||
            settings.MaximumOutputTokens is < 16 or > 512 || !double.IsFinite(settings.Temperature) || settings.Temperature is < 0 or > 2 || settings.KeepAliveSeconds is < 0 or > 3600) throw new ArgumentException("Invalid local Ollama configuration");
        _settings = settings; _endpoint = new(uri, "api/chat");
        _dispatch = dispatch;
        _ownership = new(uri, "ollama", settings.Model, settings.Lifecycle, trackUse);
        _http = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false }) { Timeout = Timeout.InfiniteTimeSpan };
    }
    public async Task<string> CheckAvailabilityAsync(CancellationToken token)
    {
        try
        {
            using var response=await _http.GetAsync(new Uri(_endpoint,"tags"),HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(response.StatusCode!=HttpStatusCode.OK)return "RuntimeUnavailable";
            using var stream=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            using var buffer=new MemoryStream();var bytes=new byte[4096];int n;
            while((n=await stream.ReadAsync(bytes,token).ConfigureAwait(false))>0){if(buffer.Length+n>65536)return "InvalidModelList";buffer.Write(bytes,0,n);}
            using var json=JsonDocument.Parse(buffer.ToArray(),new JsonDocumentOptions{MaxDepth=16});
            return json.RootElement.GetProperty("models").EnumerateArray().Any(m=>m.GetProperty("name").GetString()==_settings.Model)?"Available":"ModelMissing";
        }
        catch(OperationCanceledException){return "AvailabilityTimeout";}
        catch(Exception e) when(e is HttpRequestException or IOException or JsonException or KeyNotFoundException or InvalidOperationException){return "RuntimeUnavailable";}
    }
    public Task<ModelReply> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        Action? dispatch = _dispatch is null ? null : () => _dispatch(request, _settings.Model);
        return CompleteStructuredAsync(request.Prompt, ModelIntentSchema.For(request), cancellationToken, dispatch);
    }

    public Task<ModelReply> CompleteStructuredAsync(string prompt, object schema, CancellationToken cancellationToken) =>
        CompleteStructuredAsync(prompt, schema, cancellationToken, null);

    private async Task<ModelReply> CompleteStructuredAsync(string prompt, object schema, CancellationToken cancellationToken, Action? dispatch)
    {
        var watch = Stopwatch.StartNew();
        if (!Retain()) return new(null, "ModelLeaseUnavailable");
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(new
        {
            // qwen3.5 по умолчанию думает и забирает весь num_predict, оставляя content пустым.
            model = _settings.Model, stream = false, think = false, format = schema, keep_alive = _retainManaged ? (object)(-1) : _settings.KeepAliveSeconds == 0 ? "5m" : FormattableString.Invariant($"{_settings.KeepAliveSeconds}s"),
            options = _managedThreads is {} threads
                ? (object)new { num_ctx = _settings.ContextTokens, num_predict = _settings.MaximumOutputTokens, temperature = _settings.Temperature, seed = _settings.Seed, num_thread=threads }
                : new { num_ctx = _settings.ContextTokens, num_predict = _settings.MaximumOutputTokens, temperature = _settings.Temperature, seed = _settings.Seed },
            messages = new[] { new { role = "user", content = prompt } }
        });
        if (body.Length > 64 * 1024) return new(null, "RequestTooLarge");
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, _endpoint)
                { Content = new ByteArrayContent(body) };
            message.Content.Headers.ContentType = new("application/json");
            dispatch?.Invoke();
            using var response = await _http.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return new(null, "ModelUnavailable");
            using var input = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var output = new MemoryStream(); var buffer = new byte[4096];
            int read;
            while ((read = await input.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) != 0)
            {
                if (output.Length + read > 64 * 1024) return new(null, "ResponseTooLarge");
                output.Write(buffer, 0, read);
            }
            using var doc = JsonDocument.Parse(output.ToArray(), new JsonDocumentOptions { MaxDepth = 16 });
            var root = doc.RootElement;
            if (!root.TryGetProperty("done", out var done) || done.ValueKind != JsonValueKind.True ||
                !root.TryGetProperty("message", out var content) || content.GetProperty("role").GetString() != "assistant")
                return new(null, "InvalidModelResponse");
            string? text = content.GetProperty("content").GetString();
            if (text is null || Encoding.UTF8.GetByteCount(text) > 4096) return new(null, "ResponseTooLarge");
            long? Tokens(string field) => root.TryGetProperty(field, out var p) && p.TryGetInt64(out long n) && n >= 0 ? n : null;
            if (Tokens("prompt_eval_count") > _settings.ContextTokens || Tokens("eval_count") > _settings.MaximumOutputTokens)
                return new(null, "TokenLimitExceeded", watch.ElapsedMilliseconds);
            long? Milliseconds(string field) => Tokens(field) / 1_000_000;
            return new(text, "Completed", watch.ElapsedMilliseconds, Tokens("prompt_eval_count"), Tokens("eval_count"), _settings.Model)
            {
                ServerTiming = ModelPrompt.IsAdvisory(prompt) ? new(Milliseconds("prompt_eval_duration"),
                    Milliseconds("eval_duration"), Milliseconds("load_duration")) : null
            };
        }
        catch (OperationCanceledException) { return new(null, "Cancelled", watch.ElapsedMilliseconds); }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException or KeyNotFoundException)
        { return new(null, "ModelUnavailable", watch.ElapsedMilliseconds); }
    }
    public bool Retain() => _ownership.Retain();
    public Task<ModelShutdown> CloseUsageAsync(string reason, int cancelled, bool drained, bool allowUnload = true) =>
        _ownership.CloseAsync(reason, cancelled, drained, allowUnload, Unload);

    private async Task<(string, bool?)> Unload(CancellationToken token)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_endpoint, "generate"))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { model = _settings.Model, prompt = "", stream = false, keep_alive = 0 }),
                Encoding.UTF8, "application/json")
        };
        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.MethodNotAllowed or HttpStatusCode.NotImplemented) return ("UnloadUnsupported", null);
        if (!response.IsSuccessStatusCode) return ("UnloadHttpError", null);
        using var state = await _http.GetAsync(new Uri(_endpoint, "ps"), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (!state.IsSuccessStatusCode) return ("UnloadAcknowledged", null);
        using var doc = await ModelWire.ReadBounded(state, token).ConfigureAwait(false);
        if (doc is null || !doc.RootElement.TryGetProperty("models", out var loaded) || loaded.ValueKind != JsonValueKind.Array)
            return ("UnloadAcknowledged", null);
        static string Tag(string name) => name.LastIndexOf(':') > name.LastIndexOf('/') ? name : name + ":latest";
        bool present = loaded.EnumerateArray().Any(item => item.TryGetProperty("name", out var name) &&
            name.GetString() is { } identified && Tag(identified) == Tag(_settings.Model));
        return (present ? "StillLoaded" : "NoLongerListed", present);
    }

    public void Dispose() { _ownership.Dispose(); _http.Dispose(); }
}
