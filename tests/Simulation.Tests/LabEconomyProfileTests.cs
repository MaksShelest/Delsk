using System.Text;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class LabEconomyProfileTests
{
    private static EconomyProfile Control() => VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());

    [Fact]
    public void CustomProfileRebuildsDependenciesAndPreservesOrdinaryDefaults()
    {
        var control = Control();
        var world = control.World;
        var development = world.Rules.Development! with { ExpansionXp = [300, 1500, 9000, 30000] };
        var variant = control with
        {
            Id = VNextLabEconomyProfile.CustomId,
            World = world with
            {
                Population = 25, StartingCashMinor = 23123, PlotPriceMinor = 3000,
                Rules = world.Rules with { Development = development },
                Recipes = world.Recipes.Select(r => r.Id == "saw_planks" ? r with { FullStaffTicks = 21 } : r).ToArray()
            }
        };
        var profile = EconomyProfile.Read(EconomyProfile.RefreshProjectionPayload(
            Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(variant))));
        var map = System.Text.Json.JsonSerializer.Deserialize<ScenarioDefinition>(
            OrdinaryNewGameTests.Text(PlayMaps.NewGameResource(PlayMaps.CompactValley).Replace("Play.", "")), SimulationJson.Options)!;
        var result = OrdinaryNewGame.Resolve(map, profile, new(3, Seed:42, StartingIndustry:"food"),
            vnextBalance:MapDesignTests.Balance());
        var engine = new SimulationEngine(result.Scenario);
        Assert.Equal(100, result.Scenario.Population);
        Assert.Equal(23123, engine.Observe(new(2)).Account.BalanceMinor);
        Assert.Equal(18000, engine.ProvincialProgramOf(new(1))!.ParcelReserved);
        var session = new GameSession(engine);
        var anchor = engine.DevelopmentOf(new(1))!.BuildAnchors.First();
        var plot = engine.Observe(new(1)).Plots.Single(p => p.Position == anchor);
        StorageC1Tests.Move(session, anchor);
        StorageC1Tests.Step(session, new(ActionKind.BuyPlot, Plot:plot.Id));
        Assert.Equal(18000, engine.Ledger().Single(l => l.Reason == "ParcelPurchase").AmountMinor);
        Assert.Equal(95, result.Scenario.Recipes.Single(r => r.Id == "saw_planks_v2").FullStaffTicks);
        Assert.Equal(300, engine.DevelopmentOf(new(2))!.Rules.ExpansionThreshold("woodworking", 2));
        Assert.Equal(600, control.World.Rules.Development!.ExpansionThreshold("woodworking", 2));
        Assert.Throws<ArgumentException>(() => (development with { ExpansionXp = [300, 300, 9000, 30000] }).Validate());
        Assert.Equal(engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(session)).Engine.ComputeStateHash());
    }

    [Fact]
    public void VariantsRoundTripAndApplyIndependentFactors()
    {
        var control = Control();
        var demand = VNextLabEconomyProfile.Create(control, demand: true, development: false);
        var development = VNextLabEconomyProfile.Create(control, demand: false, development: true);
        var combined = VNextLabEconomyProfile.Create(control, demand: true, development: true);

        foreach (var profile in new[] { control, demand, development, combined })
        {
            var restored = EconomyProfile.Read(Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(profile)));
            Assert.Equal(profile.Id, restored.Id);
            Assert.Equal(20_000, restored.World.StartingCashMinor);
            Assert.Equal(20, restored.World.PersonalInventoryCapacity);
            Assert.Equal(20_000, restored.World.CapitalDemand.BootstrapBaseBudgetMinor);
            Assert.Equal(60, restored.World.CapitalDemand.PeriodTicks);
            Assert.Equal(new[] { 20, 40, 60 }, restored.World.Rules.Roads!.Stages.Select(s => s.Speed));
            Assert.Equal(2, restored.World.Rules.PlayerWageStepMinor);
            Assert.Equal(15, restored.World.Rules.Fleet!.WageMinor);
            Assert.True(restored.World.Rules.ProvincialSupport!.Applies);
            Assert.Equal(60_000, IndustrialParcels.QuotedMinor(restored.World.Rules, false, false, restored.World.PlotPriceMinor, false));
            var ant = restored.World.Rules.Fleet.Models.Single(m => m.Id == "muravey70");
            Assert.Equal((130_000L, 70L), (ant.PriceMinor, ant.CapacityVolume));
        }
        Assert.Equal(50, control.World.CapitalDemand.Allocation!.ProductionBudgetPercent);
        Assert.Equal(control.World.CapitalDemand with { Allocation = control.World.CapitalDemand.Allocation with { ProductionBudgetPercent = 65 } },
            demand.World.CapitalDemand);
        Assert.Same(control.World.Rules, demand.World.Rules);
        Assert.Equal(control.World.CapitalDemand, development.World.CapitalDemand);
        Assert.Equal(demand.World.CapitalDemand, combined.World.CapitalDemand);
        Assert.Equal((90_000L, 20L), FirstVehicle(control));
        Assert.Equal((52_000L, 35L), FirstVehicle(development));
        Assert.Equal(5, development.World.Rules.Development!.Industries.Single(i => i.Id == "dairy")
            .Products.Single(p => p.RecipeId == "make_cheese").XpPerUnit);
    }

    private static (long, long) FirstVehicle(EconomyProfile profile)
    {
        var model = profile.World.Rules.Fleet!.Models.Single(v => v.Id == "sputnik20");
        return (model.PriceMinor, model.CapacityVolume);
    }

    [Fact]
    public void TheExpansionCommandAccepts200XpAndChargesTheQuotedMaterialsAndCash()
    {
        var control = Control();
        var candidate = VNextLabEconomyProfile.Create(control, demand: false, development: true);
        var paidTier = candidate.World.BuildingTypes.Single(b => b.Id == "woodworking").Levels.Single(l => l.Level == 2);
        var fixture = ExpansionD2Tests.Definition(fastExperience: false);
        var rules = fixture.Economy!.Development!;
        fixture = fixture with
        {
            Plots = fixture.Plots!.Select(p => p.Id is >= 50 and <= 55 ? p with { OwnerId = 1 } : p).ToArray(),
            Economy = fixture.Economy with
            {
                Development = rules with
                {
                    StarterExpansionXp = candidate.World.Rules.Development!.StarterExpansionXp,
                    Industries = [.. rules.Industries.Select(i => i.Id != "woodworking" ? i : i with
                    { Products = [i.Products.Single() with { XpPerUnit = 200 }] })]
                }
            },
            BuildingTypes = fixture.BuildingTypes!.Select(b => b.Id != "woodworking" ? b : b with
            {
                Levels = b.Levels.Select(l => l.Level != 2 ? l : l with
                { PriceMinor = paidTier.PriceMinor, Materials = paidTier.Materials }).ToArray()
            }).ToArray()
        };
        var session = ExpansionD2Tests.Initial(definition: fixture);
        var building = ExpansionD2Tests.Factory(session);
        Assert.Contains("IndustryTechnologyRequired", session.Engine.QuoteExpansion(new(1), building.Id)!.Blockers);
        ExpansionD2Tests.Unlock(session);
        var experience = session.Engine.DevelopmentOf(new(1))!.Experience.Single(x => x.Industry == "woodworking");
        Assert.Equal(200, experience.Total);
        Assert.Equal(1, experience.TechnologyLevel);
        ExpansionD2Tests.ReadyExpansion(session);
        var quote = session.Engine.QuoteExpansion(new(1), building.Id)!;
        Assert.Empty(quote.Blockers);
        Assert.All(quote.Land, p => Assert.Equal(new ParticipantId(1), p.Owner));
        Assert.Equal(48_000, quote.PriceMinor + quote.Materials.Sum(m =>
            m.Quantity * candidate.World.Items.Single(i => i.Id == m.ItemId).BasePriceMinor));
        long cash = session.Engine.Observe(new(1)).Account.AvailableMinor;
        ExpansionD2Tests.Step(session, new(ActionKind.UpgradeBuilding, Building: building.Id, Quantity: 2));
        Assert.Equal(cash - 17_500, session.Engine.Observe(new(1)).Account.AvailableMinor);
        Assert.Equal(2, session.Engine.DevelopmentOf(new(1))!.Projects.Single().Level);
        Assert.Equal(session.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(session)).Engine.ComputeStateHash());
    }
}
