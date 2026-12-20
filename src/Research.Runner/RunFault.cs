using System.Diagnostics;
using Simulation.Core;

internal static class RunFault
{
    // Только имена методов и типы, без входных строк, путей и запросов моделей.
    internal static object Describe(Exception error, string stage, long tick, bool disabled)
    {
        var source=error.InnerException??error;
        return new
        {
            Tick=tick, Stage=stage, Disabled=disabled, Exception=source.GetType().Name,
            Code=(error as CheckpointException)?.ReasonCode,
            Stack=new StackTrace(source,false).GetFrames().Take(12)
                .Select(frame=>frame.GetMethod()).Select(m=>m?.DeclaringType?.Name+"."+m?.Name).ToArray()
        };
    }
}
