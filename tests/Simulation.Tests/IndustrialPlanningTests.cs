using System.Text;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class IndustrialPlanningTests
{
    private static EconomyProfile Control() =>
        VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());

    [Theory]
    [InlineData(12,4,560,32,12)] // Молоко занимало 48 из 50 у терминала. Сталь ждала на складе.
    [InlineData(12,4,43,32,2)]
    [InlineData(12,4,33,32,0)]
    [InlineData(12,4,20,32,0)]
    [InlineData(0,4,560,32,0)]
    public void UnloadProductionRawWithoutDisplacingConstructionMaterials(
        long carried, long volume, long room, long construction, long expected)
    {
        long returned = AlgorithmicController.ReturnRawForConstruction(carried,volume,room,construction);
        Assert.Equal(expected,returned);
        Assert.InRange(returned,0,carried);
        Assert.True(room-returned*volume >= Math.Min(room,construction));
    }

    [Fact]
    public void ForecastSeparatesSharedDriverTimeFromParallelProduction()
    {
        const int horizon = 360;
        const int margin = 700;
        long manual = AlgorithmicController.OperatingForecast(horizon,margin,12,30+15);
        long driver = AlgorithmicController.OperatingForecast(horizon,margin-50,12,30,15);
        long slowExtraction = AlgorithmicController.OperatingForecast(horizon,margin-100,12,0,30+15,60);
        Assert.Equal(8*margin,manual);
        Assert.Equal(12*(margin-50),driver);
        Assert.Equal(6*(margin-100),slowExtraction);
        Assert.True(driver > manual && manual > slowExtraction);
    }

    [Fact]
    public void IndustrialPlanningAndHorizonsAreExplicitInOrdinaryObservations()
    {
        var old = RealEconomyV11.Create(Control());
        var bytes = Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(old));
        Assert.DoesNotContain("industrialPlanning",bytes);
        Assert.DoesNotContain("investmentHorizonTicks",bytes);
        var profile = RealEconomyV12.Create(Control());
        var game = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV2),profile,
            new(3,Seed:42,StartingIndustry:"woodworking"),vnextBalance:MapDesignTests.Balance());
        var o = new SimulationEngine(game.Scenario).ObserveController(new(2),true);
        var supply = o.Economics!.EnterpriseSupply!;
        Assert.True(supply.IndustrialPlanning);
        Assert.False(supply.UseLegacyInvestment);
        Assert.Equal(profile.World.Rules.EnterpriseSupply,supply);
        Assert.True(supply.InvestmentHorizonTicks > 0 && supply.StrategicHorizonTicks > supply.InvestmentHorizonTicks);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void BothPoliciesEarnAndDelegateSalesWithoutAFullyAutomatedSupplyLine(bool strategic)
    {
        var profile = RealEconomyV12.Create(Control());
        var game = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV2),profile,
            new(3,Seed:42,StartingIndustry:"woodworking",
                NpcProductionPolicy:strategic ? OrdinaryGameOptions.StrategicMedium : null),
            vnextBalance:MapDesignTests.Balance());
        var config = OrdinaryNewGameTests.Config().ForOrdinary(game.Scenario,1,game.Controllers);
        var s = new GameSession(new SimulationEngine(game.Scenario)) { AggregateOnly = _ => { } };
        s.AttachControllers(config.Npcs.Select(n => (IController)new AlgorithmicController(
            AlgorithmicController.WithEconomy(n with { ProductionPolicy = game.NpcProductionPolicy },profile.Npc),
            AlgorithmicController.RuntimeSeed(game.Scenario.Seed,n.ActorId),game.Scenario.Participants.Select(p => p.Id)))
            .Append(new SelfBallotController(new(1))));
        var watched = new ParticipantId(2);
        while (s.Engine.Tick < 1700 && !s.Engine.Inspect().Logistics.Any(l => l.OwnerId == watched && l.CompletedTrips > 0))
            s.Step();
        var events = s.Engine.EventsSince(0).Where(x => x.ActorId == watched).ToArray();
        var purchase = events.First(e => e.Type == "VehiclePurchased");
        Assert.Equal("sputnik20",purchase.ItemId);
        Assert.Equal(profile.World.Rules.Fleet!.Models.Single(v => v.Id == purchase.ItemId).PriceMinor,purchase.AmountMinor);
        Assert.Contains(events,e => e.Type == "CapitalSaleSettled" && e.Tick < purchase.Tick && e.AmountMinor > 0);
        Assert.Contains(events,e => e.Type == "DeliveryReceived" && e.Tick > purchase.Tick && e.AmountMinor > 0);
        Assert.DoesNotContain(events,e => e.Type == "EquipmentPlaced");
        var checkpoint = s.ControllerStates.Single(c => c.Actor == watched);
        Assert.Equal(checkpoint.StateJson,AlgorithmicController.Restore(checkpoint).Capture().StateJson);
        Assert.Single(s.Engine.Inspect().Enterprises.Single(e => e.OwnerId == watched).Workshops);
        s.Engine.ValidateInvariants();
    }
}
