using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class IndustrialLaborTests
{
    private static ScenarioDefinition Scenario(int staff = 10, int population = 10, int ticks = 11,
        int step = 10, int growth = 0, long cash = 100_000)
        => Fixtures.Cycle() with
        {
            Id = "industrial-labor", MaxTicks = 2000, Population = population, HarvestTicksPerUnit = 1,
            Economy = new(Workshops: new() { RecipeStaffing = true, StaffLimit = 20 }),
            Recipes = [new("sawmill", "wood", 2, "plank", 1, ticks, 10, 2, 2 * ticks)],
            Enterprises = [new(1, 1, new(0, 0), "sawmill", 40, 40, staff, 20, 5)],
            Participants = [new(1, cash, new(0, 0), 40), new(2, 100000, new(0, 0), 40)],
            Labor = new(StepTicks: step, MobilityNumerator: 2, GrowthPeriodTicks: Math.Max(30, step), GrowthPerPeriod: growth)
                { Industrial = new() }
        };

    private static void Supply(GameSession s, int actor = 1, int line = 1)
    {
        StorageC1Tests.Step(s, new(ActionKind.Harvest, ItemId: "wood", Quantity: 2), actor);
        Fixtures.UntilIdle(s, actor);
        var o = s.Engine.Observe(new(actor));
        StorageC1Tests.Step(s, new(ActionKind.Transfer, ItemId: "wood", Quantity: 2, Source: o.Participant.InventoryId,
            Destination: o.OwnEnterprises.Single(e => e.Id.Value == line).InputId), actor);
        StorageC1Tests.Step(s, new(ActionKind.SetProductionEnabled, Enterprise: new(line), Enabled: true), actor);
    }

    private static long Wages(GameSession s) => s.Engine.Inspect().Accounts.Single(a => a.Kind == "WagesSink").BalanceMinor;
    private static EmploymentView Crew(GameSession s) => Assert.Single(s.Engine.Inspect().EmploymentGroups);

    [Theory]
    [InlineData(10, 10)]
    [InlineData(6, 19)]
    public void FractionalWagesSurviveLoadAndBatchRetainsAgreedRate(int staff, int duration)
    {
        var scenario = Scenario(staff, ticks:10, step:1000);
        var s = Fixtures.Session(scenario with { Economy = scenario.Economy! with
            { Workshops = scenario.Economy!.Workshops! with { CyclePercent = 150 } } });
        long total = s.Engine.Inspect().Accounts.Sum(a=>a.BalanceMinor);
        Supply(s);
        Assert.Equal(333 * staff / 100, Wages(s));
        var loaded = CheckpointStore.Decode(CheckpointStore.Encode(s));
        foreach (var run in new[] { s, loaded })
        {
            long end = run.Engine.Tick + duration - 1;
            StorageC1Tests.Step(run, new(ActionKind.SetWage, Group:new(1), WageMinor:7));
            run.AdvanceTo(end);
            var view = run.Engine.Inspect();
            Assert.Equal(333 * staff * duration / 100, Wages(run));
            Assert.Equal(1, Fixtures.Count(run, view.Enterprises.Single().OutputId, "plank"));
            Assert.Equal(2, view.Flows.Single(f=>f.ItemId=="wood").RecipeInput);
            Assert.Equal(20, view.Enterprises.Single().EnergyPaidMinor);
            Assert.Equal(total, view.Accounts.Sum(a=>a.BalanceMinor));
            run.AdvanceTo(end + 10);
            Assert.Equal(333 * staff * duration / 100, Wages(run));
            run.Engine.ValidateInvariants();
        }
        Assert.Equal(s.Engine.ComputeStateHash(),loaded.Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(0, 0)] [InlineData(1, 0)] [InlineData(2, 10)] [InlineData(4, 30)] [InlineData(6, 55)]
    [InlineData(8, 80)] [InlineData(10, 100)]
    public void PartialCrewPaysExactTicksAndOnlyOneSetOfInputs(int staff, int rate)
    {
        var s = Fixtures.Session(Scenario(staff, step: 1000));
        Supply(s);
        var line = s.Engine.Inspect().Enterprises.Single();
        Assert.Equal(rate, line.WorkDone);
        Assert.Equal(rate, line.Workshops.Single().ProductivityPercent);
        if (rate == 0)
        {
            Assert.Equal(0, Wages(s));
            Assert.Equal(2, Fixtures.Count(s, line.InputId, "wood"));
            Assert.Equal(0, s.Engine.Inspect().Inventories.Single(i => i.Id == line.OutputId).ReservedCapacity);
            return;
        }
        int elapsed = (1100 + rate - 1) / rate;
        s.AdvanceTo(s.Engine.Tick + elapsed - 1);
        Assert.Equal(1, Fixtures.Count(s, line.OutputId, "plank"));
        Assert.Equal(2, s.Engine.Inspect().Flows.Single(f => f.ItemId == "wood").RecipeInput);
        Assert.Equal(5L * staff * elapsed, Wages(s));
        Assert.Equal(22, s.Engine.Inspect().Enterprises.Single().EnergyPaidMinor);
        s.Engine.ValidateInvariants();
    }

    [Fact]
    public void ShortSupplyGapKeepsCrewWithoutWagesAndResumesAtFullRate()
    {
        var s = Fixtures.Session(Scenario());
        Supply(s);
        s.AdvanceTo(s.Engine.Tick + 10);
        long completion = s.Engine.Tick;
        s.AdvanceTo(completion + 60);
        Assert.Equal(10, Crew(s).Headcount);
        Assert.False(Crew(s).Ready);
        Assert.Equal("NoInputs", Crew(s).ReadinessReason);
        Assert.Equal((0L, 0L), s.Engine.InspectLaborDemand());
        Assert.Equal(550, Wages(s));
        Supply(s);
        Assert.Equal(100, s.Engine.Inspect().Enterprises.Single().Workshops.Single().ProductivityPercent);
        Assert.True(Wages(s) > 550);
    }

    [Fact]
    public void AttritionContinuesAfterLoadAndSavedLastPaymentCannotBeFalsified()
    {
        var d = Scenario();
        var s = Fixtures.Session(d);
        Supply(s);
        s.AdvanceTo(80);
        var loaded = CheckpointStore.Decode(CheckpointStore.Encode(s));
        s.AdvanceTo(150);
        Assert.InRange(Crew(s).Headcount, 1, 9);
        s.AdvanceTo(220);
        loaded.AdvanceTo(220);
        Assert.Equal(0, Crew(s).Headcount);
        Assert.Equal(10, s.Engine.Inspect().Unemployed);
        Assert.Equal(550, Wages(s));
        Assert.Equal(s.Engine.ComputeStateHash(), loaded.Engine.ComputeStateHash());
        Assert.Equal(s.Samples, GameSession.Replay(d, s.CommandTape, 220).Samples);
        var tampered = JsonNode.Parse(s.Engine.CreateCheckpointJson())!;
        tampered["events"]!.AsArray().Last(e => (string?)e!["type"] == "WagesPaid")!["type"] = "Other";
        Assert.Throws<CheckpointException>(() => SimulationEngine.FromCheckpointJson(tampered.ToJsonString()));
    }

    [Fact]
    public void FundedJobsTakePrecedenceOverWaitingWorkersWithConservedCounts()
    {
        var d = Scenario();
        d = d with { Enterprises = [d.Enterprises[0], d.Enterprises[0] with { Id = 2, OwnerId = 2, Staff = 0, WageMinor = 7 }] };
        var s = Fixtures.Session(d);
        Supply(s);
        s.AdvanceTo(20);
        Supply(s, 2, 2);
        s.AdvanceTo(40);
        var world = s.Engine.Inspect();
        Assert.Equal(new[] { 6, 4 }, world.EmploymentGroups.Select(g => g.Headcount));
        Assert.Equal(0, world.Unemployed);
        Assert.Equal(10, world.Population);
        Assert.Equal(s.Engine.ComputeStateHash(), GameSession.Replay(d, s.CommandTape, 40).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(9, 0)] [InlineData(15, 3)] [InlineData(1000, 10)]
    public void VacanciesRespectCrewSizeMinimumPayrollAndService(long cash, int funded)
    {
        var s = Fixtures.Session(Scenario(staff: 0, cash: cash));
        Supply(s);
        Assert.Equal((10L, (long)funded), s.Engine.InspectLaborDemand());
        Assert.Equal(funded, s.Engine.PublicEconomy().Labor.VacancyRate.Weight);
        s.AdvanceTo(10);
        Assert.Equal(Math.Min(funded, 2), Crew(s).Headcount);
        Assert.Equal(0, Wages(s));
        Assert.Equal(funded, Crew(s).TargetHeadcount);
    }

    [Fact]
    public void MigrationRequiresSustainedFundedDemandNeverBackfillsMissedPeriodsAndRespectsCap()
    {
        var d = Scenario(staff: 0, population: 6, ticks: 400, growth: 1);
        d = d with { Labor = d.Labor! with { MaximumPopulation = 8 } };
        var s = Fixtures.Session(d);
        s.AdvanceTo(120);
        Assert.Equal("DemandCovered", s.Engine.ResearchLabor!.Reason);
        Assert.Equal(6, s.Engine.Inspect().Population);
        Supply(s);
        s.AdvanceTo(150);
        Assert.Equal(6, s.Engine.Inspect().Population);
        s.AdvanceTo(180);
        Assert.Equal(7, s.Engine.Inspect().Population);
        var decision = s.Engine.ResearchLabor!;
        Assert.True(decision.Checked && decision.Demand > decision.Workforce);
        Assert.True(decision.Employed >= decision.Threshold);
        Assert.Equal(1, decision.Arrivals);
        Assert.Equal("Admitted",decision.Reason);
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
        copy.AdvanceTo(300);
        s.AdvanceTo(300);
        Assert.Equal(8, s.Engine.Inspect().Population);
        Assert.Equal("PopulationCap",s.Engine.ResearchLabor!.Reason);
        Assert.Equal(s.Engine.ResearchLabor,copy.Engine.ResearchLabor);
        Assert.Equal(8, Crew(s).Headcount);
        Assert.Equal(0, s.Engine.Inspect().Unemployed);
        Assert.Equal(new long[] { 180, 210 }, s.Engine.EventsSince(0).Where(e => e.Type == "PopulationGrew").Select(e => e.Tick));
        Assert.Equal(s.Engine.ComputeStateHash(), copy.Engine.ComputeStateHash());
        Assert.Equal(s.Samples, GameSession.Replay(d, s.CommandTape, 300).Samples);
        var forged = JsonNode.Parse(s.Engine.CreateCheckpointJson())!;
        forged["events"]!.AsArray().First(e => (string?)e!["type"] == "PopulationGrew")!["quantity"] = 0;
        Assert.Throws<CheckpointException>(() => SimulationEngine.FromCheckpointJson(forged.ToJsonString()));
    }

    [Fact]
    public void WaitingWorkersVoteUntilTheyLeaveAndExactlyHalfIsNotMajority()
    {
        var d = Scenario(population: 23);
        d = d with { Enterprises = [d.Enterprises[0], d.Enterprises[0] with { Id = 2, OwnerId = 2 }], Elections = new(60) };
        var s = Fixtures.Session(d);
        Supply(s);
        Supply(s, 2, 2);
        s.AdvanceTo(60);
        var result = Assert.Single(s.Engine.Inspect().Elections.Results);
        Assert.Null(result.Winner);
        Assert.Equal(3, result.Unemployed);
        Assert.Equal(22, result.TotalWeight);
        Assert.All(result.Ballots, b => Assert.Equal(10, b.WorkerWeight));
        Assert.Equal(1100, Wages(s));
        s.AdvanceTo(240);
        var after = s.Engine.Inspect().Elections.Results.Last();
        Assert.Equal(180, after.VotingTick);
        Assert.Equal(16, after.Unemployed);
        Assert.Equal(new long[] { 4, 5 }, after.Ballots.Select(b => b.Weight));
        Assert.Equal(new ParticipantId(2), after.Winner);
        Assert.Equal(23, s.Engine.Inspect().Unemployed);
        Assert.Equal(1100, Wages(s));
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(300, 0)]
    public void ReconfiguringDeliveryServiceCreatesOneVoteGroupEvenWhenIdle(int delay, int drivers)
    {
        var (s, vehicle, _) = ServiceF2Tests.Prepare();
        foreach (bool on in new[] { false, true })
            ServiceF2Tests.Step(s, new(ActionKind.SetServiceAutomation, VehicleId: vehicle.Id, Enabled: on));
        long tick = s.Engine.Tick + delay;
        var d = s.Engine.Configuration();
        var voted = GameSession.Replay(d with
        {
            Labor = d.Labor! with { Industrial = new() },
            Elections = new(tick)
        }, s.CommandTape, tick);
        var result = Assert.Single(voted.Engine.Inspect().Elections.Results);
        var crew = Assert.Single(result.Employment.Where(g => g.Role == EmploymentRole.DeliveryService));
        Assert.Equal(drivers, crew.Headcount);
        Assert.Equal(1 + drivers, result.Ballots.Single(b => b.Voter.Value == 2).Weight);
        Assert.Equal(voted.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(voted)).Engine.ComputeStateHash());
    }

    [Fact]
    public void SubminimumAllocationDoesNotKeepAPermanentUnpaidVoter()
    {
        var d = Scenario(staff: 0, population: 32, ticks: 300);
        var big = d.Enterprises[0] with { RecipeId = "large", WageMinor = 13 };
        d = d with
        {
            Participants = [..d.Participants, d.Participants[0] with { Id = 3 }],
            Recipes = [d.Recipes[0] with { RequiredStaff = 6 },
                d.Recipes[0] with { Id = "large", RequiredStaff = 20, MinimumStaff = 4 }],
            Enterprises = [d.Enterprises[0], big with { Id = 2, OwnerId = 2 }, big with { Id = 3, OwnerId = 3 }],
            Elections = new(80)
        };
        var s = Fixtures.Session(d);
        Supply(s);
        Supply(s, 2, 2);
        Supply(s, 3, 3);
        s.AdvanceTo(80);
        var result = Assert.Single(s.Engine.Inspect().Elections.Results);
        Assert.Equal(new long[] { 0, 16, 16 }, result.Ballots.Select(b => b.WorkerWeight));
        Assert.Null(result.Winner);
        Assert.Equal(s.Engine.ComputeStateHash(), GameSession.Replay(d, s.CommandTape, 80).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(10, 5, 5, 5, false)]
    [InlineData(10, 6, 4, 6, true)]
    [InlineData(32, 5, 6, 20, true)]
    public void WageAndAvailableWorkersDetermineVotingPowerOfLargeAndSmallLines(
        int population, int largeWage, int small, int large, bool majority)
    {
        var d = Scenario(staff: 0, population: population, ticks: 300);
        d = d with
        {
            Recipes = [d.Recipes[0] with { RequiredStaff = 6 },
                d.Recipes[0] with { Id = "large", RequiredStaff = 20, MinimumStaff = 4 }],
            Enterprises = [d.Enterprises[0],
                d.Enterprises[0] with { Id = 2, OwnerId = 2, RecipeId = "large", WageMinor = largeWage }],
            Elections = new(80)
        };
        var s = Fixtures.Session(d);
        Supply(s);
        Supply(s, 2, 2);
        s.AdvanceTo(80);
        var result = Assert.Single(s.Engine.Inspect().Elections.Results);
        Assert.Equal(new long[] { small, large }, result.Ballots.Select(b => b.WorkerWeight));
        Assert.Equal(population - small - large, result.Unemployed);
        Assert.Equal(2 + small + large, result.TotalWeight);
        Assert.Equal(majority ? new ParticipantId(2) : null, result.Winner);
        Assert.Equal(s.Engine.ComputeStateHash(), GameSession.Replay(d, s.CommandTape, 80).Engine.ComputeStateHash());
    }

    [Fact]
    public void SecondEquippedLineHasIndependentCrewAndSharedInventory()
    {
        var d = WorkshopD1Tests.Definition(staff: 10);
        d = d with
        {
            Population = 20,
            Recipes = [..d.Recipes.Select(r => r with { RequiredStaff = 10, MinimumStaff = 2 })],
            BuildingTypes = [..d.BuildingTypes!.Select(b => b.Kind != BuildingKind.Production ? b : b with
                { Levels = [..b.Levels.Select(l => l with { StaffCapacity = 20, WageMinor = 5 })] })],
            Economy = d.Economy! with { Workshops = new() { RecipeStaffing = true, StaffLimit = 20 } },
            Labor = d.Labor! with { Industrial = new() }
        };
        var s = WorkshopD1Tests.Equipped(d);
        Assert.Equal(new[] { 10, 0 }, WorkshopD1Tests.Lines(s).Select(w => w.Staff));
        WorkshopD1Tests.Supply(s, 8, 0);
        long other = WorkshopD1Tests.Second(s);
        WorkshopD1Tests.Step(s, new(ActionKind.AssignWorkshopWorkers, Enterprise: new(8), WorkshopId: other, Group: new(8), Quantity: 6));
        foreach (var w in WorkshopD1Tests.Lines(s))
            s.Send(new(1), new(ActionKind.SetProductionEnabled, Enterprise: new(8), WorkshopId: w.Id, Enabled: true));
        s.Step();
        Assert.Equal(new[] { 30, 55 }, WorkshopD1Tests.Lines(s).Select(w => w.ProductivityPercent));
        Assert.Equal((10L, 10L), s.Engine.InspectLaborDemand());
        Assert.Equal(4, s.Engine.Inspect().Flows.Single(f => f.ItemId == "wood").RecipeInput);
        Assert.Equal(50, Wages(s));
        Assert.Equal(s.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(s)).Engine.ComputeStateHash());
    }

    [Fact]
    public void IndependentCalendarControlChangesGrowthButNotWorkshopRules()
    {
        var d = Scenario(staff: 0, growth: 1);
        var control = d with { Labor = d.Labor! with { Industrial = new(UseCalendarGrowth: true) } };
        var s = Fixtures.Session(control);
        var alt = Fixtures.Session(d);
        s.AdvanceTo(120);
        alt.AdvanceTo(120);
        Assert.Equal(14, s.Engine.Inspect().Population);
        Assert.Equal(10, alt.Engine.Inspect().Population);
        Assert.Equal(s.Engine.EconomyRules.Workshops, alt.Engine.EconomyRules.Workshops);
        Assert.Equal(s.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(s)).Engine.ComputeStateHash());
    }

    [Fact]
    public void PendingZeroWageDoesNotStrandPaidWorkAndDoesNotStartUnpaidWork()
    {
        var s = Fixtures.Session(Scenario(ticks: 90));
        Supply(s);
        long end = s.Engine.Tick + 89;
        StorageC1Tests.Step(s, new(ActionKind.SetWage, Group: new(1), WageMinor: 0));
        s.AdvanceTo(end);
        Assert.Equal(4500, Wages(s));
        Assert.Equal(1, s.Engine.Inspect().Enterprises.Single().CompletedBatches);
        Supply(s);
        var line = s.Engine.Inspect().Enterprises.Single();
        Assert.Equal("NoPaidOffer", line.ReasonCode);
        Assert.Equal(2, Fixtures.Count(s, line.InputId, "wood"));
        s.AdvanceTo(end + 80);
        Assert.Equal(0, Crew(s).Headcount);
        Assert.Equal(4500, Wages(s));
    }

    [Fact]
    public void ExtractionCrewRetainsShortBufferStopsAndLeavesAfterLongStops()
    {
        var d = JsonSerializer.Deserialize<ScenarioDefinition>(OrdinaryNewGameTests.Text("equipment-cycle.json"), SimulationJson.Options)!;
        var s = Fixtures.Session(d with { Labor = d.Labor! with { Industrial = new(), MobilityNumerator = 10 } });
        StorageC1Tests.Step(s, new(ActionKind.BuyEquipment, Target: new(0,0), EquipmentTypeId: "wood-extractor"));
        var machine = s.Engine.Inspect().Equipment.Single();
        StorageC1Tests.Step(s, new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: EquipmentMode.Automatic));
        s.AdvanceTo(70);
        Assert.Equal(2, Crew(s).Headcount);
        Assert.Equal("NoOutputSpace", Crew(s).ReadinessReason);
        Assert.Equal(20, Fixtures.Count(s, machine.StorageId, "wood"));
        Assert.Equal(1000, Wages(s));
        s.AdvanceTo(230);
        Assert.Equal(0, Crew(s).Headcount);
        Assert.Equal(1000, Wages(s));
    }

    [Fact]
    public void UnusedPlatformCannotKeepAVoterAndPhysicalDemandRestartsHiring()
    {
        var d = FleetE1Tests.Prepared();
        var s = Fixtures.Session(d with { Labor = d.Labor! with { Industrial = new() } });
        StorageC1Tests.Harvest(s, "wood", 30);
        FleetE1Tests.Move(s, new(4,4));
        FleetE1Tests.Step(s, new(ActionKind.BuildLoadingPlatform, Building: new(8), EquipmentLevel: 1));
        s.AdvanceTo(s.Engine.Tick + 70);
        LoadingPlatform Platform() => Assert.Single(s.Engine.InspectFleet()!.Platforms);
        Assert.Equal(0, Platform().Group.Headcount);
        var input = s.Engine.Observe(new(1)).OwnBuildings.Single().InputId;
        FleetE1Tests.Step(s, new(ActionKind.Transfer, Source: StorageC1Tests.Carrier(s), Destination: input, ItemId: "wood", Quantity: 30));
        s.Step();
        Assert.Equal(1, Platform().Group.Headcount);
        Assert.Equal(s.Engine.Tick, Platform().LastDemandTick);
        StorageC1Tests.Idle(s);
        long paid = Wages(s);
        Assert.True(paid > 0);
        var loaded = CheckpointStore.Decode(CheckpointStore.Encode(s));
        s.AdvanceTo(s.Engine.Tick + 70);
        loaded.AdvanceTo(s.Engine.Tick);
        Assert.Equal(0, Platform().Group.Headcount);
        Assert.Equal(paid, Wages(s));
        Assert.Equal(s.Engine.ComputeStateHash(), loaded.Engine.ComputeStateHash());
    }

    [Fact]
    public void AutomaticRoadCrewCannotRecruitAtAnEmptyPaver()
    {
        var d = RoadE2Tests.Prepared();
        var s = Fixtures.Session(d with { Labor = d.Labor! with { Industrial = new() } });
        var paver = RoadE2Tests.Paver(s, materials: false);
        RoadE2Tests.Step(s, new(ActionKind.LeaveVehicle));
        RoadE2Tests.Step(s, RoadE2Tests.Work(paver, mode: EquipmentMode.Automatic));
        s.AdvanceTo(s.Engine.Tick + 10);
        var group = s.Engine.InspectRoads()!.Works.Single().Group;
        Assert.Equal(0, group.Headcount);
        Assert.Equal("NoRoadMaterials", group.ReadinessReason);
        Assert.Equal(0, Wages(s));
    }

    [Fact]
    public void ConstructionCannotCountStagePriceTwiceAsAvailablePayroll()
    {
        var d = RoadE2Tests.Prepared();
        long price = d.Economy!.Fleet!.Models.Single(v => v.Id == "trakt_d1").PriceMinor;
        var s = Fixtures.Session(d with
        {
            Participants = [d.Participants[0] with { CashMinor = price + 400 }, d.Participants[1]],
            Labor = d.Labor! with { Industrial = new() }
        });
        var paver = RoadE2Tests.Paver(s);
        RoadE2Tests.Step(s, new(ActionKind.LeaveVehicle));
        RoadE2Tests.Step(s, RoadE2Tests.Work(paver, mode: EquipmentMode.Automatic));
        s.AdvanceTo(s.Engine.Tick + 10);
        var group = s.Engine.InspectRoads()!.Works.Single().Group;
        Assert.Equal((2L, 0L), s.Engine.InspectLaborDemand());
        Assert.Equal(0, group.Headcount);
        Assert.Equal("NoMoney", group.ReadinessReason);
        Assert.Equal(400, s.Engine.Observe(new(1)).Account.BalanceMinor);
    }

    [Fact]
    public void RealProfilesPreserveHistoricalStaffAndScaleNewHeadcountWithParticipants()
    {
        var basis = VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var old = RealEconomyV11.Create(basis);
        var oldText = Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(old));
        Assert.DoesNotContain("\"staffLimit\"", oldText);
        Assert.DoesNotContain("\"industrial\"", oldText);
        var current = EconomyProfile.Read(Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(RealEconomyV12.Create(basis))));
        Assert.Equal(69, current.World.Recipes.Length);
        Assert.All(current.World.Recipes, r =>
        {
            Assert.InRange(r.RequiredStaff, 6, 20);
            Assert.Equal((r.RequiredStaff + 4) / 5, r.MinimumStaff);
        });
        var map = OrdinaryNewGameTests.Map(PlayMaps.LongTractV2);
        ScenarioDefinition Resolve(EconomyProfile p, int npcs) => OrdinaryNewGame.Resolve(map, p, new(npcs, Seed: 42,
            StartingIndustry: "food"), vnextBalance: MapDesignTests.Balance()).Scenario;
        Assert.Equal(80, Resolve(old, 3).Population);
        foreach (int count in new[] { 3, 6, 10 })
            Assert.Equal((count + 1) * current.World.Population, Resolve(current, count).Population);
        Assert.Equal(oldText, Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(old)));
    }

    [Fact]
    public void ImpossibleMinimumInvalidInertiaAndLegacyCapacityRemainRejected()
    {
        var d = Scenario();
        Assert.Throws<ArgumentException>(() => new SimulationEngine(d with { Recipes = [d.Recipes[0] with { MinimumStaff = 11 }] }));
        Assert.Throws<ArgumentException>(() => new SimulationEngine(d with { Labor = d.Labor! with { Industrial = new(60, 60) } }));
        Assert.Throws<ArgumentException>(() => new SimulationEngine(d with { Economy = new(Workshops: new() { RecipeStaffing = true }) }));
    }
}
