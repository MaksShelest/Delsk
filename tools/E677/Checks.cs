using Simulation.Core;
using Simulation.Hosting;
using System.Text.Json;

sealed partial class Study
{
    // Отдельный расчёт карты при t=0. Время в пути прогнозируется штатным поиском.
    public void Geometry(string folder)
    {
        var o = E.ObserveController(actor, true);
        var truck = o.Fleet!.Models.Single(x => x.Id == "sputnik20");
        var vendor = Store(Plant.InputId).Position;
        var buyer = E.Observe(new(2)).OwnEnterprises.Single();
        var dest = E.Observe(new(2)).OwnInventories.Single(i => i.Id == buyer.InputId).Position;
        var stall = Shop.Position;
        var rows = new List<object>();
        void Leg(string item, Cell a, Cell b)
        {
            long? walk = MovementTiming.TryPersonalTicks(o, a, b);
            var freight = MovementTiming.TryFreightTicks(o, a, b, truck);
            rows.Add(new
            {
                item,
                a,
                b,
                walk,
                freight,
                cells = walk == null ? (int?)null : MovementTiming.Path(o.Map, a, b).Length - 1
            });
        }
        Leg("plant-shop", vendor, stall);
        Leg("plant-port", vendor, Terminal);
        Leg("buyer-port", dest, Terminal);
        Leg("buyer-shop", dest, stall);
        foreach (var group in E.ResourceSites().GroupBy(x => x.ItemId))
        {
            var site = group.Select(r => (r.Position, ticks: MovementTiming.TryPersonalTicks(o, dest, r.Position)))
                .Where(r => r.ticks != null).MinBy(x => x.ticks);
            if (site.ticks != null) Leg(group.Key, dest, site.Position);
        }
        File.WriteAllText(Path.Combine(folder, "geometry.json"), Json(rows));
        File.WriteAllText(Path.Combine(folder, "terms.json"), Json(o.ProductionContent!.Rules.Imports));
    }

    public void Replay()
    {
        using var record = JsonDocument.Parse(File.ReadAllBytes(path + ".json"));
        var result = record.RootElement;
        var tape = File.ReadLines(path + ".tape").Select(s => JsonSerializer.Deserialize<RecordedCommand>(s, SimulationJson.Options)!).ToArray();
        if (result.GetProperty("commands").GetString() != Hash(tape) || result.GetProperty("config").GetString() != Hash(d))
            throw new InvalidDataException("Подменены входы");
        long count = result.GetProperty("tick").GetInt64();
        var replay = GameSession.Replay(d, tape, count);
        replay.Engine.ValidateInvariants();
        string world = replay.Engine.ComputeStateHash();
        if (!replay.PerTickHashes || result.GetProperty("world").GetString() != world ||
            !replay.Engine.Ledger().Select(Json).SequenceEqual(File.ReadLines(path + ".ledger")) ||
            !replay.Engine.EventsSince(0).Select(Json).SequenceEqual(File.ReadLines(path + ".events")))
            throw new InvalidDataException("Отличается воспроизведение " + name);
        Console.WriteLine(Json(new { name, count, world, mode = replay.ModeId, ledger = true, events = true }));
    }
}
