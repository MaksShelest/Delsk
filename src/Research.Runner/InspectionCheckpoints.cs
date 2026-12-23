using System.Globalization;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

internal sealed class InspectionCheckpoints
{
    private sealed record Point(long Tick, string File, string StateHash, long Bytes, bool VotingPending);
    private sealed record RejectedPoint(long Tick, string Reason);
    private readonly string _directory;
    private readonly GameSession _session;
    private readonly long? _interval;
    private readonly HashSet<long> _selected;
    private readonly List<Point> _points = [];
    private readonly List<RejectedPoint> _rejected = [];

    public InspectionCheckpoints(string output, GameSession session, long? interval, HashSet<long> selected)
    {
        _directory = Path.Combine(output, "world-checkpoints");
        _session = session;
        _interval = interval;
        _selected = selected;
        if (Directory.Exists(_directory) && Directory.EnumerateFileSystemEntries(_directory).Any())
            throw new ArgumentException("Inspection checkpoint destination is not empty");
    }

    public static InspectionCheckpoints? Configure(Dictionary<string, string> options, GameSession session, long? target, string output)
    {
        var enabled = options.GetValueOrDefault("--inspection-checkpoints") == "true";
        if (!enabled)
        {
            if (options.ContainsKey("--inspection-interval") || options.ContainsKey("--inspection-ticks"))
                throw new ArgumentException("Inspection schedule requires --inspection-checkpoints true");
            return null;
        }
        if (target is null || options.GetValueOrDefault("--profile") == "true")
            throw new ArgumentException("Inspection checkpoints require a bounded unprofiled run");
        long? interval = options.TryGetValue("--inspection-interval", out var period) ? Parse(period) : null;
        var ticks = options.TryGetValue("--inspection-ticks", out var raw)
            ? raw.Split(',').Select(Parse).ToHashSet() : [];
        if (interval is <= 0 || ticks.Count > 64 || ticks.Any(t => t < 0 || t > target) ||
            interval is { } step && target / step + ticks.Count > 64)
            throw new ArgumentException("Invalid inspection schedule (maximum 64 scheduled points)");
        return new(output, session, interval, ticks);

        static long Parse(string value) => long.Parse(value, NumberStyles.None, CultureInfo.InvariantCulture);
    }

    public static int Reconstruct(string[] args)
    {
        try
        {
            if (args.Length != 7 || !long.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out long tick) ||
                (args[5].Length != 64 && args[5] != "fast") || File.Exists(args[6]) ||
                new FileInfo(args[2]).Length > CheckpointStore.MaximumBytes || new FileInfo(args[3]).Length > 1024 * 1024)
                throw new ArgumentException("Usage: --reconstruct-inspection CHECKPOINT COMMANDS MODIFICATIONS TICK EXPECTED_HASH NEW_CHECKPOINT");
            var session = CheckpointStore.Load(args[1]).Session;
            if (tick <= session.Engine.Tick || tick - session.Engine.Tick > 5000)
                throw new ArgumentException("Inspection replay requires an earlier point within 5000 ticks");
            var tape = File.ReadLines(args[2]).Select(line => JsonSerializer.Deserialize<RecordedCommand>(line, SimulationJson.Options)
                       ?? throw new CheckpointException("InvalidRecordedCommand"))
                .TakeWhile(command => command.SubmittedAtTick <= tick)
                .Where(command => command.SubmittedAtTick < tick || command.Command.NotBeforeTick <= tick)
                .ToArray();
            var modifications = (JsonSerializer.Deserialize<ResearchModification[]>(File.ReadAllText(args[3]), SimulationJson.Options)
                                 ?? throw new CheckpointException("InvalidResearchPlayback")).Where(change => change.Tick <= tick).ToArray();
            session.PrepareInspectionPlayback(tape, modifications, tick);
            session.AdvanceTo(tick);
            string digest = session.Engine.ComputeStateHash();
            bool sparse = args[5] == "fast" && !session.PerTickHashes;
            if (session.Engine.Tick != tick || (!sparse && digest != args[5]))
                throw new CheckpointException("InspectionReplayHashMismatch");
            CheckpointStore.Save(session, args[6]);
            if (sparse) Console.WriteLine(digest);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                       InvalidOperationException or JsonException or CheckpointException)
        { Console.Error.WriteLine(ex.Message); return 1; }
    }

    public static int RenderFrame(string[] args)
    {
        try
        {
            if (args.Length != 4 || !long.TryParse(args[2], NumberStyles.None, CultureInfo.InvariantCulture, out long tick) ||
                args[3].Length != 64 || new FileInfo(args[1]).Length > CheckpointStore.MaximumPortableBytes)
                throw new ArgumentException("Usage: --inspect-frame CHECKPOINT TICK EXPECTED_HASH");
            var engine = CheckpointStore.Load(args[1]).Session.Engine;
            string hash = engine.ComputeStateHash();
            if (engine.Tick != tick || !string.Equals(hash, args[3], StringComparison.Ordinal))
                throw new CheckpointException("InspectionFrameHashMismatch");
            Console.WriteLine(JsonSerializer.Serialize(ResearchObservation.Frame(engine, engine.Configuration(), hash), SimulationJson.Options));
            return 0;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or
                                       InvalidOperationException or JsonException or CheckpointException)
        { Console.Error.WriteLine(ex.Message); return 1; }
    }

    public RunProgress? Progress { get; set; }
    public void Capture(bool final = false)
    {
        long tick = _session.Engine.Tick;
        if (!final && (_session.Engine.WaitingForBallots || !_selected.Contains(tick) && (_interval is null || tick % _interval != 0)))
            return;
        if (_points.Any(point => point.Tick == tick) || _rejected.Any(point => point.Tick == tick)) return;

        Progress?.Write(true, "checkpointing");
        string file = "t" + tick.ToString(CultureInfo.InvariantCulture) + ".checkpoint.json";
        string full = Path.Combine(_directory, file);
        try
        {
            CheckpointStore.Save(_session, full);
            _points.Add(new(tick, file, _session.Engine.ComputeStateHash(), new FileInfo(full).Length, _session.Engine.WaitingForBallots));
        }
        catch (Exception ex) when (RunFault.IsStorageFault(ex))
        {
            _rejected.Add(new(tick, ex is CheckpointException checkpoint ? checkpoint.ReasonCode : ex.GetType().Name));
            Progress?.NoteInspectionWarning(tick, _rejected[^1].Reason);
            Console.Error.WriteLine("Inspection checkpoint t" + tick + ": " + _rejected[^1].Reason);
        }
        try
        {
            Directory.CreateDirectory(_directory);
            string index = Path.Combine(_directory, "index.json");
            string temp = index + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(new { Version = 1, Points = _points, Unavailable = _rejected }, SimulationJson.Options));
            File.Move(temp, index, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Progress?.NoteInspectionWarning(tick, ex.GetType().Name);
            Console.Error.WriteLine("Inspection checkpoint index: " + ex.Message);
        }
    }
}
