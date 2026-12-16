using System.Text.Json.Nodes;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class CapitalTradeTests
{
    // D3 fixture with a funded actor and a short review interval. Not an ordinary start.
    private static ScenarioDefinition City(CapitalTradeRules? trade = null, ulong seed = 7, int period = 120)
    {
        var fixture = ProductionD3Tests.Prepared();
        var content = fixture.Economy!.ProductionContent!;
        return fixture with
        {
            Seed = seed,
            CapitalDemand = fixture.CapitalDemand! with { PeriodTicks = period, PriceScaleBasisPoints = 30000 },
            Economy = fixture.Economy with
            {
                ProductionContent = content with
                {
                    Trade = trade ?? new(),
                    Imports = [new("steel", 12, period, 3125)]
                }
            }
        };
    }

    private static ProductionContentObservation Terms(GameSession session) => session.Engine.ProductionContentOf(new(1))!;
    private static long Price(GameSession session) => Terms(session).Rules.Imports.Single().UnitPriceMinor;
    private static long Stock(GameSession session) => Terms(session).Imports.Single().Remaining;
    private static GameAction Buy(long number, long limit = 0)
        => new(ActionKind.BuyImport, ItemId: "steel", Quantity: number, MaximumPriceMinor: limit);

    [Fact]
    public void ShortageRecallsOnlyUnpaidUnitsAndRestoresWithoutResettingStock()
    {
        var d = City();
        var s = new GameSession(new(d));
        StorageC1Tests.Move(s, d.CapitalDemand!.Terminal);
        Assert.True(s.Engine.Tick < 116);
        Assert.Equal(2969, Price(s));
        var cash = s.Engine.Observe(new(1)).Account.BalanceMinor;
        StorageC1Tests.Step(s, Buy(3, 2968), accepted: false);
        Assert.Null(Terms(s).Pickup);
        StorageC1Tests.Step(s, Buy(3, 2969));
        Assert.Equal(9, Stock(s));
        var section = Terms(s).Pickup!.Value;
        Assert.Null(s.Engine.ProductionContentOf(new(2))!.Pickup);
        Assert.Equal(cash - 8907, s.Engine.Observe(new(1)).Account.BalanceMinor);
        s.AdvanceTo(119);
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
        s.Step();
        copy.Step();
        Assert.Equal(0, Stock(s));
        Assert.Equal(s.Engine.ComputeStateHash(), copy.Engine.ComputeStateHash());
        Assert.Contains(s.Engine.EventsSince(0), e => e.Type == "ImportStockRecalled" && e.Quantity == 9);
        Assert.Contains(s.Engine.PublicEventsSince(0), e => e.Type == "ImportRestocked" && e.ReasonCode == "ImportShortage");
        Assert.DoesNotContain(s.Engine.PublicEventsSince(0), e => e.Type == "ImportPurchased");
        s = CheckpointStore.Decode(CheckpointStore.Encode(s));
        StorageC1Tests.Step(s, Buy(1), accepted: false);
        Assert.Equal(3, StorageC1Tests.Inventory(s, section).Stock.Single().Quantity);
        StorageC1Tests.Step(s, new(ActionKind.Transfer, Source: section, Destination: StorageC1Tests.Carrier(s), ItemId: "steel", Quantity: 1));
        StorageC1Tests.Idle(s);
        s.AdvanceTo(240);
        Assert.Equal(13, Stock(s));
        Assert.Equal(3063, Price(s));
        Assert.Equal(2, StorageC1Tests.Inventory(s, section).Stock.Single().Quantity);
        Assert.Equal(3, s.Engine.Inspect().Flows.Single(f => f.ItemId == "steel").Imported);
        Assert.Equal(s.Engine.ComputeStateHash(), GameSession.Replay(d, s.CommandTape, s.Engine.Tick).Engine.ComputeStateHash());
        Assert.Equal(s.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(s)).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(7, 25, 20, 2)]
    [InlineData(834, 250, 6, 1)]
    [InlineData(42, 100, 0, 0)]
    public void EvenOldBidsCannotMakeRoundTripProfitableAndWindowsAreBounded(int seed, int spread, int swing, int shortages)
    {
        const int period = 12;
        var d = City(new(SpreadPercent: spread, PriceSwingPercent: swing, ShortagePeriods: shortages), (ulong)seed, period);
        var s = new GameSession(new(d));
        long minimumAsk = long.MaxValue;
        int unavailable = 0;
        for (int i = 0; i <= 12; ++i)
        {
            s.AdvanceTo(i * period);
            if (Stock(s) > 0) minimumAsk = Math.Min(minimumAsk, Price(s));
            else ++unavailable;
            Assert.InRange(Stock(s), 0, 24);
        }
        Assert.Equal(2 * shortages, unavailable);
        var demand = s.Engine.Inspect().CapitalDemand!;
        Assert.All(demand.Periods.SelectMany(p => p.Goods).Where(g => g.ItemId == "steel"),
            g => Assert.InRange(g.UnitPriceMinor, 1, minimumAsk - 1));
        Assert.Equal(s.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(s)).Engine.ComputeStateHash());
    }

    [Fact]
    public void TwoSimultaneousBuyersCannotSpendTheSameStockOrBeChargedForARejectedOrder()
    {
        // Start at the terminal to exercise contention within one command window.
        var basis = City();
        var scenario = basis with
        {
            Participants = [..basis.Participants.Select(p => p with { Position = basis.CapitalDemand!.Terminal })]
        };
        var session = new GameSession(new(scenario));
        var one = session.Send(new(1), Buy(8));
        var two = session.Send(new(2), Buy(8));
        var fork = CheckpointStore.Decode(CheckpointStore.Encode(session));
        session.Step();
        fork.Step();
        Assert.Equal(session.Engine.ComputeStateHash(), fork.Engine.ComputeStateHash());
        Assert.NotEqual(session.Engine.Result(one)!.Status, session.Engine.Result(two)!.Status);
        Assert.Equal(4, Stock(session));
        Assert.Equal(8 * Price(session), Assert.Single(session.Engine.Ledger(), p => p.Reason == "ImportPurchase").AmountMinor);
        long other = session.Engine.Result(one)!.Status == ResultStatus.Accepted ? 2 : 1;
        Assert.Null(session.Engine.ProductionContentOf(new(other))!.Pickup);
        StorageC1Tests.Step(session, Buy(4), other);
        Assert.Equal(0, Stock(session));
        Assert.Equal(12, session.Engine.Inspect().Flows.Single(f => f.ItemId == "steel").Imported);
        Assert.Equal(2, session.Engine.InspectProductionContent()!.Pickups.Length);
        Assert.Equal(session.Engine.ComputeStateHash(), GameSession.Replay(scenario, session.CommandTape, session.Engine.Tick).Engine.ComputeStateHash());
    }

    [Fact]
    public void StockCannotReappearByEditingARecallOrSkippingTheScarcityWindow()
    {
        var s = new GameSession(new(City()));
        s.AdvanceTo(120);
        var root = JsonNode.Parse(s.Engine.CreateCheckpointJson())!;
        root["events"]!.AsArray().Single(e => (string?)e!["type"] == "ImportStockRecalled")!["quantity"] = 0;
        Assert.Throws<CheckpointException>(() => SimulationEngine.FromCheckpointJson(root.ToJsonString()));
        root = JsonNode.Parse(s.Engine.CreateCheckpointJson())!;
        root["productionContent"]!["imports"]![0]!["remaining"] = 24;
        Assert.Throws<CheckpointException>(() => SimulationEngine.FromCheckpointJson(root.ToJsonString()));
    }

    [Fact]
    public void ControlDisablesGapsAndInvalidCyclesAreRejected()
    {
        var s = new GameSession(new(City(new(Enabled: false), period: 12)));
        s.AdvanceTo(72);
        Assert.Equal(24, Stock(s));
        Assert.Equal(3125, Price(s));
        Assert.DoesNotContain(s.Engine.EventsSince(0), e => e.Type == "ImportStockRecalled");
        foreach (var invalid in new CapitalTradeRules[] { new(ShortagePeriods: 3), new(CyclePeriods: 2),
                     new(VolumeSwingPercent: 81), new(PriceSwingPercent: -1), new(SpreadPercent: 0) })
            Assert.Throws<ArgumentException>(() => new SimulationEngine(City(invalid)));
    }
}
