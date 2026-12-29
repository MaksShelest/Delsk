using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace Agents.Llm;

public record OpenAiSettings(string Endpoint = "http://127.0.0.1:8080/", string Model = "",
    int MaximumOutputTokens = 512, double Temperature = 0, int? Seed = 42, string ResponseFormat = "json-schema", ModelLifecycleSettings? Lifecycle = null);

/// <summary>Ограниченный транспорт для локального chat completions llama.cpp.</summary>
public sealed class OpenAiAdapter : ILocalModelProvider
{
    private readonly OpenAiSettings _settings;
    private readonly HttpClient _client;
    private readonly Uri _root;
    private readonly ModelOwnership _ownership;
    private readonly Action<ModelRequest, string>? _dispatch;

    public OpenAiAdapter(OpenAiSettings settings, HttpMessageHandler? handler = null, bool trackUse = false,
        Action<ModelRequest, string>? dispatch = null)
    {
        if (!Uri.TryCreate(settings.Endpoint, UriKind.Absolute, out var uri) || !uri.IsLoopback ||
            uri.Scheme is not ("http" or "https") || uri.UserInfo.Length != 0 || uri.Query.Length != 0 ||
            uri.Fragment.Length != 0 || uri.AbsolutePath is not ("/" or "/v1/") ||
            string.IsNullOrWhiteSpace(settings.Model) || settings.Model.Length > 120 || settings.Model.Any(char.IsControl) ||
            settings.MaximumOutputTokens is < 16 or > 4096 || !double.IsFinite(settings.Temperature) ||
            settings.Temperature is < 0 or > 2 || settings.ResponseFormat is not ("json-schema" or "json-object" or "prompt"))
            throw new ArgumentException("Invalid local OpenAI-compatible configuration");
        _settings = settings;
        _dispatch = dispatch;
        _ownership = new(uri, "openai", settings.Model, settings.Lifecycle, trackUse);
        _root = uri.AbsolutePath == "/" ? new(uri, "v1/") : uri;
        _client = new(handler ?? new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
        { Timeout = Timeout.InfiniteTimeSpan };
    }

    public async Task<string> CheckAvailabilityAsync(CancellationToken token)
    {
        try
        {
            using var response = await _client.GetAsync(new Uri(_root, "models"), HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return "RuntimeUnavailable";
            using var doc = await ModelWire.ReadBounded(response, token).ConfigureAwait(false);
            if (doc is null) return "InvalidModelList";
            return doc.RootElement.GetProperty("data").EnumerateArray().Any(row => row.GetProperty("id").GetString() == _settings.Model)
                ? "Available" : "ModelMissing";
        }
        catch (OperationCanceledException) { return "AvailabilityTimeout"; }
        catch (Exception e) when (e is HttpRequestException or IOException or JsonException or InvalidOperationException or KeyNotFoundException)
        { return "RuntimeUnavailable"; }
    }

    public async Task<ModelReply> CompleteAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        var watch = Stopwatch.StartNew();
        if (!Retain()) return new(null, "ModelLeaseUnavailable");
        ModelReply Fail(string reason) => new(null, reason, watch.ElapsedMilliseconds);
        var payload = new Dictionary<string, object>
        {
            ["model"] = _settings.Model, ["stream"] = false, ["temperature"] = _settings.Temperature,
            ["max_tokens"] = _settings.MaximumOutputTokens,
            ["messages"] = new[] { new { role = "user", content = request.Prompt } }
        };
        if (_settings.Seed is { } seed) payload["seed"] = seed;
        if (_settings.ResponseFormat == "json-schema")
            payload["response_format"] = new { type = "json_schema", json_schema = new { name = "delsk_intent", strict = true, schema = ModelIntentSchema.For(request) } };
        else if (_settings.ResponseFormat == "json-object") payload["response_format"] = new { type = "json_object" };
        byte[] body = JsonSerializer.SerializeToUtf8Bytes(payload);
        if (body.Length > ModelWire.MaximumBytes) return Fail("RequestTooLarge");
        try
        {
            using var message = new HttpRequestMessage(HttpMethod.Post, new Uri(_root, "chat/completions"))
                { Content = new ByteArrayContent(body) };
            message.Content.Headers.ContentType = new("application/json");
            _dispatch?.Invoke(request, _settings.Model);
            using var response = await _client.SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return Fail("ModelHttpError");
            using var doc = await ModelWire.ReadBounded(response, cancellationToken).ConfigureAwait(false);
            if (doc is null) return Fail("ResponseTooLarge");
            var root = doc.RootElement;
            var choices = root.GetProperty("choices");
            if (choices.GetArrayLength() != 1) return Fail("InvalidModelResponse");
            var choice = choices[0];
            if (choice.TryGetProperty("finish_reason", out var finish) && finish.GetString() != "stop")
                return Fail(finish.GetString() == "length" ? "TokenLimitExceeded" : "InvalidModelResponse");
            var assistant = choice.GetProperty("message");
            if (assistant.GetProperty("role").GetString() != "assistant") return Fail("InvalidModelResponse");
            string? answer = assistant.GetProperty("content").GetString();
            if (string.IsNullOrWhiteSpace(answer)) return Fail("EmptyModelResponse");
            if (Encoding.UTF8.GetByteCount(answer) > 4096) return Fail("ResponseTooLarge");
            long? Tokens(string name) => root.TryGetProperty("usage", out var usage) && usage.ValueKind == JsonValueKind.Object &&
                usage.TryGetProperty(name, out var value) && value.TryGetInt64(out long n) && n >= 0 ? n : null;
            if (Tokens("completion_tokens") > _settings.MaximumOutputTokens) return Fail("TokenLimitExceeded");
            string? reported = root.TryGetProperty("model",out var model) && model.ValueKind==JsonValueKind.String &&
                model.GetString() is {Length:>0 and <=160} name && !name.Any(char.IsControl) ? name : null;
            long? generation = root.TryGetProperty("timings",out var timings) && timings.ValueKind==JsonValueKind.Object &&
                timings.TryGetProperty("predicted_ms",out var ms) && ms.ValueKind==JsonValueKind.Number &&
                ms.TryGetDouble(out double n) && n is >0 and <86400000 ? (long)Math.Ceiling(n) : null;
            return new(answer, "Completed", watch.ElapsedMilliseconds, Tokens("prompt_tokens"), Tokens("completion_tokens"), _settings.Model)
                {ReportedModel=reported,ServerTiming=generation==null ? null : new(null,generation,null)};
        }
        catch (OperationCanceledException) { return Fail("Cancelled"); }
        catch (Exception e) when (e is JsonException or InvalidOperationException or KeyNotFoundException or FormatException)
        { return Fail("InvalidModelResponse"); }
        catch (Exception e) when (e is HttpRequestException or IOException) { return Fail("ModelUnavailable"); }
    }

    public bool Retain() => _ownership.Retain();
    public Task<ModelShutdown> CloseUsageAsync(string reason, int cancelled, bool drained, bool allowUnload = true) =>
        _ownership.CloseAsync(reason, cancelled, drained, allowUnload, UnloadRouterModel);

    private async Task<(string, bool?)> UnloadRouterModel(CancellationToken token)
    {
        // Управление llama.cpp существует только в router mode. Сначала проверяем его статус.
        var models = new Uri(_root, "/models");
        async Task<string?> Status()
        {
            using var response = await _client.GetAsync(models, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var doc = await ModelWire.ReadBounded(response, token).ConfigureAwait(false);
            if (doc is null || !doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) return null;
            foreach (var item in data.EnumerateArray())
                if (item.GetProperty("id").GetString() == _settings.Model && item.TryGetProperty("status", out var status) &&
                    status.ValueKind == JsonValueKind.Object && status.TryGetProperty("value", out var value)) return value.GetString();
            return null;
        }
        var prior = await Status().ConfigureAwait(false);
        if (prior is null) return ("UnloadUnsupported", null);
        if (prior == "unloaded") return ("AlreadyUnloaded", false);
        if (prior != "loaded") return ("ModelNotReadyToUnload", null);
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(_root, "/models/unload"))
        {
            Content = new StringContent(JsonSerializer.Serialize(new { model = _settings.Model }), Encoding.UTF8, "application/json")
        };
        using var result = await _client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false);
        if (result.StatusCode is System.Net.HttpStatusCode.NotFound or System.Net.HttpStatusCode.MethodNotAllowed or System.Net.HttpStatusCode.NotImplemented)
            return ("UnloadUnsupported", null);
        if (!result.IsSuccessStatusCode) return ("UnloadHttpError", null);
        using var reply = await ModelWire.ReadBounded(result, token).ConfigureAwait(false);
        if (reply is null || !reply.RootElement.TryGetProperty("success", out var success) || success.ValueKind != JsonValueKind.True)
            return ("UnloadUnconfirmed", null);
        return (await Status().ConfigureAwait(false)) switch
        {
            "unloaded" => ("NoLongerListed", false),
            "loaded" => ("StillLoaded", true),
            _ => ("UnloadAcknowledged", null)
        };
    }

    public void Dispose() { _ownership.Dispose(); _client.Dispose(); }
}
