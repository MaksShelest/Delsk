using System.Globalization;

namespace Agents.Llm;

public record ModelLifecycleSettings(bool DedicatedRuntime = false, bool UnloadOnExit = false);
public record ModelShutdown(string Provider, string Model, string Reason, int CancelledRequests, string Outcome, bool? Loaded);
public record ModelDrain(int Cancelled, Task Active)
{
    public async Task<bool> WaitAsync()
    {
        try { await Active.WaitAsync(TimeSpan.FromSeconds(2)).ConfigureAwait(false); return true; }
        catch (TimeoutException) { return false; }
    }
}

/// <summary>Общий доступ к endpoint держится файловым дескриптором до конца работы.</summary>
internal sealed class ModelOwnership(Uri endpoint, string provider, string model, ModelLifecycleSettings? settings, bool tracked) : IDisposable
{
    private readonly object _gate = new();
    private FileStream? _shared;
    private bool _closed;
    private Task<ModelShutdown>? _closing;

    private string LeasePath()
    {
        var root = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrEmpty(root)) throw new IOException("Missing local application data");
        var folder = Path.Combine(root, "Delsk", "model-leases");
        Directory.CreateDirectory(folder);
        // Порт общий для всех loopback-алиасов и тегов. Это также защищает другой тег того же GGUF.
        return Path.Combine(folder, endpoint.Port.ToString(CultureInfo.InvariantCulture) + ".lease");
    }

    public bool Retain()
    {
        lock (_gate)
        {
            if (_closed) return false;
            if (!tracked || _shared is not null) return true;
            try
            {
                string path = LeasePath();
                if (!File.Exists(path))
                {
                    try { using var created = File.Open(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read); }
                    catch (IOException) when (File.Exists(path)) { }
                }
                _shared = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
        }
    }

    public Task<ModelShutdown> CloseAsync(string reason, int cancelled, bool drained, bool allowUnload,
        Func<CancellationToken, Task<(string Outcome, bool? Loaded)>> unload)
    {
        lock (_gate)
        {
            return _closing ??= CloseCoreAsync(reason, cancelled, drained, allowUnload, unload);
        }
    }

    private async Task<ModelShutdown> CloseCoreAsync(string reason, int cancelled, bool drained, bool allowUnload,
        Func<CancellationToken, Task<(string Outcome, bool? Loaded)>> unload)
    {
        var used = _shared is not null;
        Dispose();
        ModelShutdown Record(string outcome, bool? loaded = null) => new(provider, model, reason, cancelled, outcome, loaded);
        if (!drained) return Record("DrainTimeout");
        if (!allowUnload) return Record("DeferredToSeries");
        if (!used) return Record("NoLease");
        if (settings?.UnloadOnExit != true) return Record("UnloadDisabled");
        if (!settings.DedicatedRuntime) return Record("SharedRuntime");
        FileStream exclusive;
        try { exclusive = File.Open(LeasePath(), FileMode.Open, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException) { return Record("OtherDelskConsumersOrLeaseUnavailable"); }
        catch (UnauthorizedAccessException) { return Record("LeaseUnavailable"); }
        using (exclusive)
        using (var limit = new CancellationTokenSource(TimeSpan.FromSeconds(3)))
        {
            try
            {
                var result = await unload(limit.Token).ConfigureAwait(false);
                return Record(result.Outcome, result.Loaded);
            }
            catch (OperationCanceledException) { return Record("UnloadTimeout"); }
            catch (Exception ex) when (ex is HttpRequestException or IOException or System.Text.Json.JsonException or
                                       InvalidOperationException or KeyNotFoundException)
            { return Record("UnloadError"); }
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _closed = true;
            _shared?.Dispose();
            _shared = null;
        }
    }
}
