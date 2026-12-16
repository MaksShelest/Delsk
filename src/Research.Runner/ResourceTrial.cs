using System.Diagnostics;
using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Hosting;

// Отдельный процесс, только копия алгоритмической сессии, без публикации в очередь.
internal static class ResourceTrial
{
    internal static int Run(string path)
    {
        using var process=Process.GetCurrentProcess();
        var timer=Stopwatch.StartNew();
        var session=CheckpointStore.Load(path).Session;
        session.RestoreControllers(c=>c.Kind==SelfBallotController.Kind
            ? SelfBallotController.Restore(c) : AlgorithmicController.Restore(c));
        session.SetPaused(false);
        var engine=session.Engine;
        engine.ValidationWorkers=ExecutionBudget.Workers(int.TryParse(Environment.GetEnvironmentVariable("DELSK_WORKERS"),out var budget)?budget:1);
        long start=engine.Tick;
        double load=timer.Elapsed.TotalSeconds;
        void Step()
        {
            if(engine.WaitingForBallots || engine.TickLimitReached)
                throw new InvalidOperationException("Для пробы нужна точка до голосования и конца партии");
            session.Step();
        }
        for(int i=0;i<24;i++) Step();
        double begin=timer.Elapsed.TotalSeconds;
        long before=GC.GetTotalAllocatedBytes(true);
        var cpu=process.TotalProcessorTime;
        double worst=0;
        for(int i=0;i<72;i++)
        {
            long t=Stopwatch.GetTimestamp();
            Step();
            worst=Math.Max(worst,Stopwatch.GetElapsedTime(t).TotalMilliseconds);
        }
        double elapsed=timer.Elapsed.TotalSeconds-begin;
        process.Refresh();
        Console.WriteLine(JsonSerializer.Serialize(new {
            start,load,warm=begin-load,elapsed,ticks=72,worstMs=worst,
            cpu=(process.TotalProcessorTime-cpu).TotalSeconds,peak=process.PeakWorkingSet64,
            allocated=GC.GetTotalAllocatedBytes(true)-before,checks=engine.ParallelChecks,
            hash=engine.ComputeStateHash(),controllers=session.ComputeControllerStateHash()
        }));
        return 0;
    }
}
