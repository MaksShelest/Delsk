#:property PublishAot=false
#:property RestorePackagesWithLockFile=false
#:project ../../../src/Simulation.Core/Simulation.Core.csproj
using System.Diagnostics;
using System.Text.Json;
using Simulation.Core;

// Поиск на фактическом старте. Время подготовки проекции измеряется отдельно от расчёта пути.
foreach (var file in args)
{
    var definition = JsonSerializer.Deserialize<ScenarioDefinition>(File.ReadAllText(file), SimulationJson.Options)!;
    var engine = new SimulationEngine(definition);
    var view = engine.ObserveController(new(2), true);
    var model = view.Fleet!.Models.Single(v => v.Id == "muravey70");
    var start = definition.CapitalDemand!.Terminal;
    var cells = definition.ResourceNodes.Where(n => n.Rules!.Public)
        .Select(n => n.Position).OrderByDescending(c => Math.Abs(c.X-start.X)+Math.Abs(c.Z-start.Z))
        .ThenBy(c => c.Z).ThenBy(c => c.X).Take(8).ToArray();
    Console.WriteLine($"{definition.Id} {definition.EconomyProfileId}, {cells.Length} целей");
    Sample("observe", () => engine.ObserveController(new(2), true).Resources.Length);
    Sample("foot", () => cells.Sum(c => MovementTiming.PersonalTicks(view,start,c)), cells.Length);
    Sample("truck", () => cells.Sum(c => MovementTiming.FreightTicks(view,start,c,model)), cells.Length);
}

static void Sample(string name, Func<long> run, int calls = 1)
{
    var check = run();
    List<double> timings = [];
    List<long> allocations = [];
    for (int sample = 0; sample < 11; sample++)
    {
        long before = GC.GetAllocatedBytesForCurrentThread();
        var started = Stopwatch.GetTimestamp();
        if (run() != check) throw new InvalidOperationException();
        timings.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds/calls);
        allocations.Add((GC.GetAllocatedBytesForCurrentThread()-before)/calls);
    }
    Console.WriteLine($"{name} sum={check}, ms={timings.Order().ElementAt(5):F3}, bytes={allocations.Order().ElementAt(5)}");
}
