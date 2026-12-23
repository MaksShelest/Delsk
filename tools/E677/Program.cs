using System.Security.Cryptography;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;

if (args.Length < 3) throw new ArgumentException("series output case[:seed] ...");
var profile = EconomyProfile.Read(File.ReadAllText(Path.Combine(args[0], "profiles/real-v1-14.json")));
if (profile.Id != RealEconomyV114.ProfileId) throw new InvalidDataException(profile.Id);
var map = RunArtifacts.LoadScenario("scenarios/vnext/long-tract-v3.json", profile);
var balance = VNextBalanceReader.Read(File.ReadAllBytes("config/vnext/balance.b1.json")).Balance!;
Directory.CreateDirectory(args[1]);
foreach (var key in args.Skip(2))
{
    var pair = key.Split(':');
    if (pair.Length > 2) throw new ArgumentException(key);
    var seed = pair.Length > 1 ? int.Parse(pair[1]) : 42;
    var dir = Path.Combine(args[0], $"run-D-{seed}");
    var game = OrdinaryGameOptions.Read(File.ReadAllText(Path.Combine(dir, "game.json")));
    var d = OrdinaryNewGame.Resolve(map, profile, game, vnextBalance: balance).Scenario;
    string name = pair[0];
    if (name == "catalog")
    {
        File.WriteAllText(Path.Combine(args[1], "catalog.json"), Study.Json(d));
        new Study("B2", d, "").Geometry(args[1]);
        continue;
    }
    bool replay = name.StartsWith("replay-", StringComparison.Ordinal);
    if (replay) name = name[7..];
    if (name is not ("B1" or "B2" or "B2export" or "B2mix" or "B3" or
        "D1" or "Dother" or "D2" or "D2local" or "D2mix" or "D3" or "Lcurd" or "Lcream" or
        "P1" or "P2" or "Pimport" or "P3" or "F1" or "F3" or "M3" or "Mshare" or "G3" or "G4" or
        "R3" or "R4" or "City0" or "City2" or "City3" or "City5"))
        throw new ArgumentException(key);
    var study = new Study(name, d, Path.Combine(args[1], $"{name}-{seed}"));
    if (replay) study.Replay(); else study.Run(dir);
}

sealed partial class Study
{
    readonly string name, path;
    readonly ScenarioDefinition d;
    readonly GameSession session;
    readonly WorldView initial;
    readonly CapitalBreakdown[] opening;
    readonly List<object> trace = [];
    readonly List<object> slices = [];
    readonly Dictionary<long, Dictionary<string, long>> time = [];
    readonly Dictionary<string, long> used = [];
    SimulationEngine E => session.Engine;
    long T => E.Tick;
    bool City => name.StartsWith("City", StringComparison.Ordinal);
    public static string Json<T>(T value) => JsonSerializer.Serialize(value, SimulationJson.Options);
    static string Hash<T>(T value) => Convert.ToHexStringLower(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, SimulationJson.Options)));
    CapitalBreakdown[] Capital() => d.Participants.OrderBy(a => a.Id).Select(a => E.CapitalOf(new(a.Id))).ToArray();
    public Study(string name, ScenarioDefinition control, string path)
    {
        this.name = name;
        this.path = path;
        d = City ? control : Fixture(control);
        session = new(new(d), researchMode: ResearchMode.Fast);
        initial = E.Inspect();
        opening = Capital();
        foreach (var a in initial.Participants) time.Add(a.Id.Value, new());
        session.StateSampled += Sample;
    }

    void Sample(WorldView w)
    {
        foreach (var p in w.Participants)
        {
            var counters = time[p.Id.Value];
            void Count(string key) => counters[key] = counters.GetValueOrDefault(key) + 1;
            Count(p.Destination != null ? "travel" : !p.Busy ? "free" : E.HarvestOf(p.Id) != null ? "harvest" : "otherBusy");
            foreach (var e in w.Enterprises.Where(e => e.OwnerId == p.Id))
                Count("line/" + e.ReasonCode);
        }
        if (w.Tick % 1000 == 0) slices.Add(new
        {
            w.Tick,
            capital = Capital(),
            flows = w.Flows,
            time = time.ToDictionary(x => x.Key, x => new Dictionary<string, long>(x.Value))
        });
    }

    void Step()
    {
        if (T >= limit) throw new TimeoutException($"horizon {limit}");
        session.Step();
        if (!City || !E.WaitingForBallots) return;
        ParticipantId voter = new(1);
        var ballot = E.Observe(voter).Elections.Voting!;
        if (ballot.Awaiting.Contains(voter))
            session.Send(voter, new(ActionKind.SetVoteChoice, Election: ballot.Election, Candidate: ballot.RequiredCandidate ?? voter));
        if (!session.PumpVoting() || E.PoliticalMode == ElectionMode.Victory)
            throw new InvalidOperationException("Проверить итог выборов перед продолжением");
    }

    long limit = 6000;
    void Until(long tick) { while (T < tick) Step(); }
    void Mark(string task) => trace.Add(new { tick = T, task, capital = Capital(), hash = E.ComputeStateHash() });

    public void Run(string dir)
    {
        string? failure = null;
        try
        {
            if (City) RunCity(dir);
            else Execute();
        }
        catch (Exception e)
        {
            failure = e.Message;
            Console.Error.WriteLine($"{name} t{T}: {e}");
            Environment.ExitCode = 1;
        }
        E.ValidateInvariants();
        var end = E.Inspect();
        var community = E.Community()!;
        if (community.Error != 0 || E.ResearchModified) throw new InvalidDataException("Состояние мира");
        var tape = session.CommandTape;
        var data = new
        {
            name,
            seed = d.Seed,
            tick = T,
            failure,
            config = Hash(d),
            opening,
            capital = Capital(),
            openingMoney = initial.InitialMoneyMinor,
            time,
            used,
            trace,
            slices,
            programs = d.Participants.Select(a => E.ProvincialProgramOf(new(a.Id))),
            community,
            world = E.ComputeStateHash(),
            commands = Hash(tape),
            count = tape.Length,
            rejections = tape.Where(c => E.Result(c.Command.CommandId)?.Status == ResultStatus.Rejected)
                .GroupBy(c => c.Command.Action.Kind + "/" + E.Result(c.Command.CommandId)!.ReasonCode).ToDictionary(g => g.Key, g => g.Count())
        };
        File.WriteAllText(path + ".json", Json(data));
        File.WriteAllText(path + ".state", Json(end));
        File.WriteAllLines(path + ".events", E.EventsSince(0).Select(Json));
        File.WriteAllLines(path + ".ledger", E.Ledger().Select(Json));
        File.WriteAllLines(path + ".tape", tape.Select(Json));
        Console.WriteLine($"{name} {d.Seed} t{T} {failure ?? "ok"} Δ {string.Join(",", Capital().Zip(opening, (a, b) => a.MoneyMinor - b.MoneyMinor))}");
    }
}
