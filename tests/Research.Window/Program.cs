using Simulation.Hosting;
using Simulation.Core;
using Agents.Algorithmic;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
// Изолированное окно на копии состояния. Время загрузки и выгрузки не входит в стоимость шага.
if (args.Length < 4 || !int.TryParse(args[1], out var workers) || workers is not (1 or 2 or 4) ||
    !int.TryParse(args[2], out var count) || count is < 1 or > 1000)
    throw new ArgumentException("SAVE WORKERS TICKS NEW_OUTPUT [detail] [silent] [progress] [save] [export] [large]");
if (Path.GetFullPath(args[0]) == Path.GetFullPath(args[3]) || File.Exists(args[3]) || File.Exists(args[3] + ".bak") || Directory.Exists(args[3] + ".export") || Directory.Exists(args[3] + ".progress"))
    throw new ArgumentException("Нужен новый выходной путь");
using var p = Process.GetCurrentProcess();
var load = Stopwatch.StartNew();
var session = CheckpointStore.Load(args[0]).Session;
session.RestoreControllers(c => c.Kind == SelfBallotController.Kind ? SelfBallotController.Restore(c) : AlgorithmicController.Restore(c));
load.Stop();
var engine = session.Engine;
engine.ValidationWorkers = ExecutionBudget.Workers(workers);
RunProgress? progress = null;
void Advance(int count)
{
    long to = engine.Tick + count;
    while (engine.Tick < to)
    {
        if (session.Paused || session.WaitingForModel) throw new InvalidOperationException("Нужна активная алгоритмическая сессия");
        if (engine.WaitingForBallots && !session.PumpVoting()) throw new InvalidOperationException("Нужно голосование");
        session.Step();
        progress?.Write();
    }
}
Advance(40);
var start = engine.Tick;

var metrics = new SessionMeasurements { Detailed = args.Contains("detail") };
if (!args.Contains("silent")) session.Measurements = metrics;
if (args.Contains("detail"))
{
    SessionMeasurements.Mark part = default, inv = default;
    engine.ObservationBoundary += (name, id) =>
    {
        if (name is "eligible" or "quote" or "search" or "end" || name.StartsWith("result-")) return;
        if (name != "begin") metrics.End("obs-" + name, part);
        part = metrics.Start();
    };
    engine.InvariantBoundary += name => { if (name != "$begin") metrics.End("inv-" + name, inv); inv = metrics.Start(); };
}
using var recorder = args.Contains("progress")
    ? new RunProgress(args[3] + ".progress", session, start + count, engine.Configuration().Seed, () => null)
    : null;
progress = recorder;
var cpu = p.TotalProcessorTime;
var alloc = GC.GetTotalAllocatedBytes(true);
var timer = Stopwatch.StartNew();
Advance(count);
timer.Stop();
progress?.Write(true, "completed");
var stepCpu = (p.TotalProcessorTime - cpu).TotalMilliseconds;
var allocated = GC.GetTotalAllocatedBytes(true) - alloc;
p.Refresh();
var simPeak = p.PeakWorkingSet64;
var elapsed = timer.Elapsed.TotalMilliseconds;
double save = 0, export = 0; long bytes = 0;
// Искусственно удлиняем описания в диагностическом журнале только в памяти тестового процесса.
// Состояние, номера событий и команды берём из настоящего сохранения.
if (args.Contains("large"))
{
    var events = (List<SimulationEvent>)typeof(SimulationEngine)
        .GetField("_events", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(engine)!;
    var random = new Random(42);
    var block = new byte[16384];
    int chars = 0;
    for (int i = 0; chars < 65 * 1024 * 1024; i++)
    {
        if (i == events.Count) throw new ArgumentException("Для проверки нужно 1000 завершённых тиков");
        if (events[i].Type != "TickCommitted") continue;
        random.NextBytes(block);
        string text = Convert.ToHexString(block) + new string('x', 36 * 1024);
        events[i] = events[i] with { ReasonCode = text };
        chars += text.Length;
    }
    Console.Error.WriteLine($"Вложенный мир: {engine.CreateCheckpointJson().Length} символов");
}
if (args.Contains("save") || args.Contains("large"))
{
    timer.Restart(); CheckpointStore.Save(session, args[3]); save = timer.Elapsed.TotalMilliseconds; bytes = new FileInfo(args[3]).Length;
}
if (args.Contains("large"))
{
    var copy = CheckpointStore.Load(args[3]).Session;
    copy.RestoreControllers(c => c.Kind == SelfBallotController.Kind ? SelfBallotController.Restore(c) : AlgorithmicController.Restore(c));
    string Json(object o) => JsonSerializer.Serialize(o, SimulationJson.Options);
    for (int i = 0; i < 30; i++)
    {
        session.Step();
        copy.Step();
        if (engine.ComputeStateHash() != copy.Engine.ComputeStateHash() || session.ComputeControllerStateHash() != copy.ComputeControllerStateHash())
            throw new InvalidOperationException("Расхождение состояния после загрузки");
    }
    if (Json(session.CommandTape) != Json(copy.CommandTape) || Json(engine.Inspect()) != Json(copy.Engine.Inspect()))
        throw new InvalidOperationException("Расхождение команд или экономики");
    Console.Error.WriteLine($"Возобновлено 30 тиков, файл {bytes} байт");
}
if (args.Contains("export"))
{
    timer.Restart(); RunArtifacts.Export(session, engine.Configuration(), args[3] + ".export", "E552", "loaded", elapsed, compressControllerTurns: true); export = timer.Elapsed.TotalMilliseconds;
}
p.Refresh();
string Digest<T>(T value) => Convert.ToHexStringLower(
    SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, SimulationJson.Options)));
Console.WriteLine(JsonSerializer.Serialize(new
{
    start, count, load = load.Elapsed.TotalMilliseconds, workers = engine.ValidationWorkers, engine.ParallelChecks,
    msTick = elapsed / count, tps = count * 1000 / elapsed, stepCpu, allocated, simPeak,
    peak = p.PeakWorkingSet64, save, bytes, export, phases = metrics.Capture(),
    hash = engine.ComputeStateHash(), controller = session.ComputeControllerStateHash(),
    tape = Digest(session.CommandTape), samples = Digest(session.Samples)
}, SimulationJson.Options));
