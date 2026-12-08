using System.Text.Json;

namespace Agents.Llm;

internal static class ModelWire
{
    internal const int MaximumBytes = 64 * 1024;
    internal static async Task<JsonDocument?> ReadBounded(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > MaximumBytes) return null;
        using var stream = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var bytes = new byte[4096];
        int n;
        while ((n = await stream.ReadAsync(bytes, token).ConfigureAwait(false)) != 0)
        {
            if (buffer.Length + n > MaximumBytes) return null;
            buffer.Write(bytes, 0, n);
        }
        buffer.Position = 0;
        return JsonDocument.Parse(buffer, new JsonDocumentOptions { MaxDepth = 24 });
    }

}
