using System.Diagnostics;
using Simulation.Core;

internal static class RunFault
{
    // Не продолжаем симуляцию при нарушении инвариантов восстановленного мира.
    internal static bool IsStorageFault(Exception ex) => ex is IOException or UnauthorizedAccessException ||
        ex is CheckpointException { ReasonCode:"CheckpointTooLarge" or "CheckpointValueTooLarge" or
            "MissingCheckpointPage" or "MissingCheckpointPages" or "CheckpointPageChecksumMismatch" or
            "InvalidCheckpointPages" or "InvalidCheckpointPage" or "InvalidCheckpointPageSize" or
            "CheckpointChecksumMismatch" or "InvalidCompressedCheckpoint" or "InvalidCheckpointJson" };

    // Только имена методов и типы, без входных строк, путей и запросов моделей.
    internal static object Describe(Exception error, string stage, long tick, bool disabled)
    {
        var source=error.InnerException??error;
        return new
        {
            Tick=tick, Stage=stage, Disabled=disabled, Exception=source.GetType().Name,
            Code=(error as CheckpointException)?.ReasonCode,
            Bytes=error.Data["bytes"] as long?, LimitBytes=error.Data["limitBytes"] as long?,
            WrittenBytes=error.Data["writtenBytes"] as long?,
            Stack=new StackTrace(source,false).GetFrames().Take(12)
                .Select(frame=>frame.GetMethod()).Select(m=>m?.DeclaringType?.Name+"."+m?.Name).ToArray()
        };
    }
}
