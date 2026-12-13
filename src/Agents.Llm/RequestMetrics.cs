using System.Diagnostics;
using System.Text;

namespace Agents.Llm;

/// <summary>Счётчики попытки без текстов промптов и ответов. Независимы от состояния контроллера.</summary>
public sealed class RequestMetrics
{
    private long _created, _sent, _completed, _responses, _timeouts, _discarded, _input, _output;
    private double _queue, _latency;
    private long _prompt, _validation;
    private long? _promptTokens, _completionTokens, _generationMs, _loadMs, _serverPromptMs;
    private readonly Dictionary<string, long> _errors = [];

    internal void Created() => _created++;
    internal void Sent(ModelRequest request, double delay)
    {
        _sent++;
        _queue += delay;
        _input += Encoding.UTF8.GetByteCount(request.Prompt);
    }
    internal void Completed(ModelReply reply, bool discarded, double elapsed)
    {
        _completed++;
        _latency += elapsed;
        if (discarded) _discarded++;
        if (reply.Outcome == "Completed") _responses++;
        else _errors[reply.Outcome] = _errors.GetValueOrDefault(reply.Outcome) + 1;
        if (reply.Outcome.Contains("Timeout", StringComparison.OrdinalIgnoreCase)) _timeouts++;
        if (reply.Text is { } text) _output += Encoding.UTF8.GetByteCount(text);
        if (reply.PromptTokens is long p) _promptTokens = (_promptTokens ?? 0) + p;
        if (reply.CompletionTokens is long c) _completionTokens = (_completionTokens ?? 0) + c;
        if (reply.ServerTiming?.GenerationMilliseconds is long g) _generationMs = (_generationMs ?? 0) + g;
        if (reply.ServerTiming?.LoadMilliseconds is long l) _loadMs = (_loadMs ?? 0) + l;
        if (reply.ServerTiming?.PromptMilliseconds is long s) _serverPromptMs = (_serverPromptMs ?? 0) + s;
    }

    internal Scope Time(bool validation) => new(this, validation);
    internal readonly struct Scope(RequestMetrics owner, bool validation) : IDisposable
    {
        private readonly long _start = Stopwatch.GetTimestamp();
        public void Dispose()
        {
            long ticks = Stopwatch.GetTimestamp() - _start;
            if (validation) Interlocked.Add(ref owner._validation, ticks);
            else Interlocked.Add(ref owner._prompt, ticks);
        }
    }

    internal object Snapshot() => new
    {
        Created = _created, Sent = _sent, Completed = _completed, Responses = _responses,
        Timeouts = _timeouts, Discarded = _discarded, Errors = new Dictionary<string, long>(_errors),
        InputBytes = _input, OutputBytes = _output, QueueMs = _queue, LatencyMs = _latency,
        PromptMs = Interlocked.Read(ref _prompt) * 1000d / Stopwatch.Frequency,
        ValidationMs = Interlocked.Read(ref _validation) * 1000d / Stopwatch.Frequency,
        PromptTokens = _promptTokens, CompletionTokens = _completionTokens, ServerGenerationMs = _generationMs,
        ServerPromptMs = _serverPromptMs, ServerLoadMs = _loadMs
    };
}
