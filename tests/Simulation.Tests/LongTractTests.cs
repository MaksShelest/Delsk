using System.Text;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class LongTractTests
{
    private static EconomyProfile Control() => VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
    private static ScenarioDefinition Map() => OrdinaryNewGameTests.Map(PlayMaps.LongTractV2);
    private static ScenarioDefinition Resolve(EconomyProfile profile, int npcs) => OrdinaryNewGame.Resolve(
        Map(), profile, new(npcs, Seed: 42, StartingIndustry: "woodworking"), vnextBalance: MapDesignTests.Balance()).Scenario;

    [Fact]
    public void DesignAndExportResolveIdenticallyWithAllOrdinaryProfiles()
    {
        var control = Control();
        var input = Encoding.UTF8.GetBytes(OrdinaryNewGameTests.Text("long_tract_v2.json"));
        var exported = Map();
        Assert.Equal(RealEconomyV11.ProfileId, exported.EconomyProfileId);
        foreach (var profile in new[] { control, RealEconomyV1.Create(control), RealEconomyV11.Create(control), RealEconomyV12.Create(control) })
        {
            var design = MapDesignReader.Read(input, profile);
            var expected = profile.Apply(design);
            Assert.Equal(design.ResourceNodes, expected.ResourceNodes);
            Assert.Equal(ScenarioValidation.Hash(expected), ScenarioValidation.Hash(profile.Apply(exported)));
            if (profile.Id == exported.EconomyProfileId)
                Assert.Equal(ScenarioValidation.Hash(expected), ScenarioValidation.Hash(exported));
            var map = Resolve(profile, 10);
            Assert.Equal((120, 28, 11), (map.MapWidth, map.MapHeight, map.Participants.Length));
            Assert.Equal(expected.ResourceNodes, map.ResourceNodes);
            Assert.Equal(46, map.Layout!.IndustrialLots.Length);
            Assert.Equal(24, map.Layout.ResourceDistricts.Length);
            Assert.Equal(176, map.ResourceNodes.Length);
            var old = profile.Apply(OrdinaryNewGameTests.Map(PlayMaps.LongTract));
            Assert.Equal(112, old.ResourceNodes.Length);
            foreach (var type in profile.World.Resources!)
            {
                var deposit = map.ResourceNodes.Where(n => n.ItemId == type.ItemId).ToArray();
                var legacy = old.ResourceNodes.Where(n => n.ItemId == type.ItemId).ToArray();
                foreach (bool shared in new[] { true, false })
                {
                    var previous = legacy.Where(n => n.Rules!.Public == shared).ToArray();
                    var actual = deposit.Where(n => n.Rules!.Public == shared).ToArray();
                    int scale = shared ? 2 : 1;
                    Assert.Equal(scale * previous.Length, actual.Length);
                    var rules = shared ? type.Public : type.Private;
                    Assert.All(actual, node => Assert.Equal(rules with
                    {
                        Capacity = rules.Capacity / scale, RegenerationTicks = rules.RegenerationTicks * scale
                    }, node.Rules));
                }
                long Stock(Func<int, bool> include) => deposit.Where(n => include(n.Position.X)).Sum(n => n.Rules!.Capacity);
                var tenth = Stock(x => x >= 80);
                Assert.Equal(2 * tenth, Stock(x => x is >= 40 and < 80));
                Assert.Equal(7 * tenth, Stock(x => x < 40));
                Assert.Equal(legacy.Sum(n => n.Rules!.Capacity), 10 * tenth);
            }
        }
    }

    [Fact]
    public void OddPublicStocksRetainTheRemainderInTheirOwnDistrict()
    {
        var control = Control();
        var profile = control with { World = control.World with
        {
            Resources = [..control.World.Resources!.Select(r => r with { Public = r.Public with { Capacity = 33 } })]
        } };
        var map = profile.Apply(Map());
        foreach (var district in map.Layout!.ResourceDistricts)
        {
            var cells = map.ResourceNodes.Where(n => district.PublicCells.Contains(n.Position)).ToArray();
            Assert.Equal(33L * (cells.Length / 2), cells.Sum(n => n.Rules!.Capacity));
        }
    }

    [Fact]
    public void EveryDestinationHasAnIndependentApproachAndRoadsSurviveAnySingleClosure()
    {
        var map = Map();
        var layout = map.Layout!;
        var roads = layout.InitialCityDirtCells.ToHashSet();
        var dealer = layout.CivicObjects.Single(s => s.Kind == "dealership");
        var parking = dealer.Parking!.Concat(dealer.EquipmentParking!);
        var targets = layout.IndustrialLots.Select(l => l.Entry).Concat(layout.MarketStalls.Select(s => s.Cell))
            .Concat(layout.CivicObjects.Select(s => s.Entry)).Concat(parking).Concat(map.ResourceNodes.Select(n => n.Position)).ToArray();
        var navigation = new ScenarioNavigation(map);
        foreach (var spawn in layout.SpawnCells)
        {
            var paths = navigation.DistancesFrom(spawn);
            Assert.All(targets, c => Assert.True(paths.ContainsKey(c), $"{spawn} -> {c}"));
        }

        // Закрываем даже незастроенные площадки и все чужие месторождения. Любую клетку можно
        // обслужить со свободной соседней клетки, не проезжая сквозь другие участки.
        var taken = layout.CivicObjects.SelectMany(s => s.Footprint).Concat(parking)
            .Concat(map.Plots!.Select(p => p.Position)).Concat(map.ResourceNodes.Select(n => n.Position));
        var open = new GridMap(map.MapWidth, map.MapHeight, taken).DistancesFrom(layout.SpawnCells[0]);
        Assert.All(layout.IndustrialLots, l => Assert.Contains(l.Entry, roads));
        Assert.All(layout.ResourceDistricts, district =>
        {
            Assert.Contains(district.Cells, p => Adjacent(p).Any(roads.Contains));
            Assert.All(district.Cells, p => Assert.Contains(Adjacent(p), open.ContainsKey));
        });
        Assert.All(layout.MarketStalls, stall => Assert.Contains(Adjacent(stall.Cell), open.ContainsKey));
        Assert.All(parking, bay => Assert.Contains(Adjacent(bay), roads.Contains));
        Assert.NotEmpty(layout.RoadCorridorCells.Except(layout.RoadCenterCells));
        Assert.NotEmpty(layout.RoadCorridorCells.Except(roads));
        var original = OrdinaryNewGameTests.Map(PlayMaps.LongTract);
        Assert.Equal(204, DisconnectedByClosure(original, original.Layout!.InitialCityDirtCells));
        Assert.Equal(0, DisconnectedByClosure(map, layout.InitialCityDirtCells));
        Assert.Equal(0, DisconnectedByClosure(map, layout.RoadCorridorCells));
    }

    private static int DisconnectedByClosure(ScenarioDefinition map, Cell[] network)
    {
        var grid = from x in Enumerable.Range(0, map.MapWidth) from z in Enumerable.Range(0, map.MapHeight) select new Cell(x, z);
        var topology = new GridMap(map.MapWidth, map.MapHeight, grid.Except(network));
        Assert.Equal(network.Length, topology.DistancesFrom(network[0]).Count);
        int critical = 0;
        foreach (var closed in network)
        {
            topology.SetBuildingWalls([closed]);
            if (topology.DistancesFrom(network.First(c => c != closed)).Count != network.Length - 1) critical++;
        }
        return critical;
    }

    private static IEnumerable<Cell> Adjacent(Cell p) =>
        [new(p.X - 1, p.Z), new(p.X + 1, p.Z), new(p.X, p.Z - 1), new(p.X, p.Z + 1)];

    [Fact]
    public void ShortestWalkingPathsStillDistinguishTheThreeBelts()
    {
        var map = Map();
        var nav = new ScenarioNavigation(map);
        var layout = map.Layout!;
        var terminal = nav.DistancesFrom(map.CapitalDemand!.Terminal);
        var deposits = map.ResourceNodes.GroupBy(n => n.ItemId).ToArray();
        // Для каждой площадки считаем путь к каждому виду, даже если на соседней площадке он короче.
        var journeys = layout.IndustrialLots.Where(l => l.Entry.X >= 76).SelectMany(lot =>
        {
            var paths = nav.DistancesFrom(lot.Entry);
            return deposits.Select(group =>
            {
                int Nearest(Func<int, bool> include) => group.Where(n => include(n.Position.X)).Min(n => paths[n.Position]);
                return new
                {
                    lot.Entry, item = group.Key, local = Nearest(x => x >= 80),
                    central = Nearest(x => x is >= 40 and < 80), west = Nearest(x => x < 40)
                };
            });
        }).ToArray();
        Assert.Equal(24 * 8, journeys.Length);
        var main = journeys.Where(r => r.Entry.X == 88).ToArray();
        Assert.Equal(8 * 8, main.Length);
        var rows = deposits.Select(group =>
        {
            var approach = main.Where(r => r.item == group.Key).ToArray();
            var haul = group.Where(n => n.Position.X < 40).Select(n => terminal[n.Position]).ToArray();
            return new
            {
                item = group.Key, local = approach.Min(r => r.local), central = approach.Min(r => r.central),
                west = approach.Min(r => r.west), first = haul.Min(), last = haul.Max()
            };
        }).ToArray();
        Assert.Equal(8, rows.Length);
        Assert.All(rows, row =>
        {
            Assert.InRange(row.local, 5, 12);
            Assert.InRange(row.central, 15, 35);
            Assert.InRange(row.west, 45, 80);
            Assert.InRange(row.first, 80, 110);
            Assert.InRange(row.last, 80, 110);
        });
        var toMarket = layout.IndustrialLots.Where(l => l.Entry.X < 40).Select(l =>
        {
            var paths = nav.DistancesFrom(l.Entry);
            return new { l.Entry, stalls = layout.MarketStalls.Min(stall => paths[stall.Cell]), terminal = terminal[l.Entry] };
        }).ToArray();
        Assert.Equal(9, toMarket.Length);
        Assert.Equal((72, 98), (toMarket.Min(row => row.stalls), toMarket.Max(row => row.stalls)));
        Assert.Equal((80, 107), (toMarket.Min(row => row.terminal), toMarket.Max(row => row.terminal)));
        if (Environment.GetEnvironmentVariable("DELSK_MAP_EVIDENCE") is { } output)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, map.Id + ".json"),
                JsonSerializer.Serialize(new { layout.SourceSha256, rows, toMarket, journeys }, SimulationJson.Options));
        }
    }

    [Fact]
    public void PurchasedTruckTravelsFromDealerToWesternForestAndBackThroughRestore()
    {
        // Проверяем геометрию рейса на подготовленном капитале. Обычная партия начинается без грузовика.
        var world = Resolve(RealEconomyV11.Create(Control()), 3);
        world = world with { Participants = world.Participants.Select(p => p.Id == 1 ? p with { CashMinor = 100000 } : p).ToArray() };
        var session = new GameSession(new SimulationEngine(world));
        var truck = FleetE1Tests.Buy(session, "sputnik20");
        FleetE1Tests.Board(session, truck);
        var forest = world.ResourceNodes.First(n => n.ItemId == "wood" && n.Position.X < 40 && n.Rules!.Public).Position;
        var path = session.Engine.PreviewMovement(new(1), forest);
        Assert.True(path.Allowed, path.Reason);
        var depart = session.Engine.Tick;
        FleetE1Tests.Step(session, new(ActionKind.MoveTo, Target: forest));
        session.AdvanceTo(session.Engine.Tick + 10);
        Assert.True(session.Engine.Observe(new(1)).Participant.Busy);
        var replay = GameSession.Replay(world, session.CommandTape, session.Engine.Tick);
        Assert.Equal(session.Engine.ComputeStateHash(), replay.Engine.ComputeStateHash());
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(session));
        StorageC1Tests.Idle(session);
        copy.AdvanceTo(session.Engine.Tick);
        Assert.Equal(session.Engine.ComputeStateHash(), copy.Engine.ComputeStateHash());
        Assert.Equal(forest, StorageC1Tests.Inventory(copy, truck.CargoInventory).Position);
        var turn = copy.Engine.Tick;
        var back = copy.Engine.PreviewMovement(new(1), world.CapitalDemand!.Terminal);
        Assert.True(back.Allowed, back.Reason);
        FleetE1Tests.Move(copy, world.CapitalDemand.Terminal);
        Assert.Equal(world.CapitalDemand.Terminal, StorageC1Tests.Inventory(copy, truck.CargoInventory).Position);
        if (Environment.GetEnvironmentVariable("DELSK_MAP_EVIDENCE") is { } output)
        {
            Directory.CreateDirectory(output);
            File.WriteAllText(Path.Combine(output, world.Id + "-truck.json"), JsonSerializer.Serialize(new
            {
                forest, outboundCells = path.Path.Length - 1, returnCells = back.Path.Length - 1, depart, turn, arrived = copy.Engine.Tick
            }, SimulationJson.Options));
        }
    }
}
