using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class EconomyCatalogTests
{
    [Fact]
    public void OrdinaryDefaultsAndExplicitEarlierChoicesReachCoreIndependently()
    {
        Assert.Equal(PlayMaps.LongTractV3, PlayMaps.Default);
        Assert.Equal("Длинный тракт", PlayMaps.Name(PlayMaps.Default, "ru"));
        Assert.Equal("Длинный тракт · Первая версия", PlayMaps.Name(OrdinaryNewGameTests.Map(PlayMaps.LongTract), "ru"));
        var mobile = MobileEquipmentI4Tests.Profile();
        Assert.Equal(RealEconomyV18.ProfileId, EconomyCatalog.ForNewGame(mobile).Id);
        Assert.Equal(new[] { "Классическая экономика", "Реалистичная экономика 1.0", "Реалистичная экономика 1.1", "Реалистичная экономика 1.2", "Реалистичная экономика 1.3", "Реалистичная экономика 1.4", "Реалистичная экономика 1.5", "Реалистичная экономика 1.6", "Реалистичная экономика 1.7", "Реалистичная экономика 1.8", "Экономика 1.16 · Живая экономика", "Экономика 1.17 · Промышленная прогрессия", "Экономика 1.18 · Рост города", "Экономика 1.19 · Производство и снабжение", "Экономика 1.20 · Устойчивый город", "Экономика 1.21 · Развитие предприятий" },
            EconomyCatalog.Choices.Select(item => item.Title("ru")));
        foreach (var choice in EconomyCatalog.Choices)
        {
            var profile = EconomyCatalog.ForNewGame(mobile, choice.Choice);
            Assert.Equal(choice.Id, profile.Id);
            Assert.Equal(choice.IsCurrent, choice.Choice == EconomyCatalog.CurrentChoice);
            Assert.NotEmpty(choice.Summary("ru"));
            foreach (var key in PlayMaps.UserCatalog)
            {
                string resource = PlayMaps.NewGameResource(key);
                var template = JsonSerializer.Deserialize<ScenarioDefinition>(OrdinaryNewGameTests.Text(resource[5..]), SimulationJson.Options)!;
                var world = OrdinaryNewGame.Resolve(template, profile, new(3, Seed: 42, StartingIndustry: "woodworking"),
                    vnextBalance: MapDesignTests.Balance()).Scenario;
                Assert.Equal(key, PlayMaps.KeyForScenario(world.Id));
                Assert.Equal(choice.Id, world.EconomyProfileId);
                Assert.Equal(template.Id, world.NewGame!.SourceMapId);
                Assert.NotEmpty(PlayMaps.Description(key, "ru"));
            }
        }
    }

    [Fact]
    public void OpeningIsFrozenBeforeTheFirstTickAndDoesNotChargeForShops()
    {
        var profile = EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile());
        var balance = MapDesignTests.Balance();
        var map = JsonSerializer.Deserialize<ScenarioDefinition>(OrdinaryNewGameTests.Text(
            PlayMaps.NewGameResource(PlayMaps.LongTractV3)[5..]),SimulationJson.Options)!;
        ScenarioDefinition Resolve(OrdinaryGameOptions options) =>
            OrdinaryNewGame.Resolve(map,profile,options,vnextBalance:balance).Scenario;
        var options = new OrdinaryGameOptions(6, Seed:42, StartingIndustry:"dairy", PreliminaryIndustry:"dairy");
        var first = Resolve(options);
        var last = Resolve(options with { StartingIndustry="woodworking" });
        Assert.Equal(first.StartingSpecializationRoster!.Skip(1),last.StartingSpecializationRoster!.Skip(1));
        Assert.Equal("woodworking",last.StartingSpecializationRoster![0].IndustryId);
        var engine=new SimulationEngine(last);
        Assert.Equal(0,engine.Tick);
        Assert.All(engine.Ledger(), p => Assert.Equal("CapitalDemandBudget",p.Reason));
        Assert.Equal(7,engine.PublicShops().Select(s=>s.Position).Distinct().Count());
        foreach (var person in last.Participants)
        {
            var own = engine.Observe(new(person.Id));
            var shop=own.OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop);
            Assert.Equal(50,own.OwnInventories.Single(i=>i.Id==shop.InputId).Capacity);
            Assert.Equal(person.CashMinor,own.Account.BalanceMinor);
        }
        var game = new GameSession(engine);
        StorageC1Tests.Step(game, new(ActionKind.AcceptProvincialSupport));
        StorageC1Tests.Step(game, new(ActionKind.AcceptProvincialSupport), accepted:false);
        var loaded=CheckpointStore.Decode(CheckpointStore.Encode(game));
        Assert.Equal(engine.ComputeStateHash(),loaded.Engine.ComputeStateHash());
        Assert.Equal(7,loaded.Engine.PublicShops().Length);
        StorageC1Tests.Step(loaded, new(ActionKind.AcceptProvincialSupport), accepted:false);
        var fixedChoices = new OrdinaryGameOptions(6,Seed:42,SpecializationMode:"manual",
            SpecializationRoster:last.StartingSpecializationRoster, MaximumSupportPercent:100);
        var repeat=Resolve(fixedChoices);
        Assert.All(repeat.StartingSpecializationRoster!,a=>
        {
            Assert.Equal(last.StartingSpecializationRoster.Single(r=>r.ActorId==a.ActorId).IndustryId,a.IndustryId);
            Assert.Equal(0,StartingSpecializations.Package(repeat,a.ActorId,a.IndustryId).ExtraUnits);
        });
        foreach(string mode in new[]{"random","balanced","economic"})
        {
            var plan = new OrdinaryGameOptions(10,Seed:73,SpecializationMode:mode);
            var scenario=Resolve(plan);
            var roster=scenario.StartingSpecializationRoster!;
            Assert.Equal(roster,Resolve(plan).StartingSpecializationRoster);
            Assert.Equal(Enumerable.Range(1,11),roster.Select(a=>a.Decision!.Order).Order());
            foreach(var group in roster.GroupBy(r=>r.IndustryId))
            {
                if(mode=="balanced") Assert.InRange(group.Count(),2,3);
                Assert.Single(group.Select(a=>StartingSpecializations.Package(scenario,a.ActorId,a.IndustryId).Percent).Distinct());
            }
        }
        var rules=new OpeningRules();
        Assert.Equal(new[]{120,110,105,100,100},Enumerable.Range(0,5).Select(n=>rules.Percent(n,7)));
        Assert.Equal(100,rules.Percent(0,1));
        Assert.Throws<ArgumentException>(()=>Resolve(options with {MaximumSupportPercent=121}));
        Assert.Throws<ArgumentException>(()=>Resolve(options with {MaximumSupportPercent=99}));
    }

    [Fact]
    public void CurrentReleaseMustBeUniqueAndAvailableInTheGame()
    {
        var current = EconomyCatalog.Choices.Single(e => e.IsCurrent);
        var previous = current with { Status = "historical" };
        var other = current with { Choice = 42, Version = "99", Id = "future" };
        Assert.Throws<InvalidOperationException>(() => EconomyCatalog.Validate([previous]));
        Assert.Throws<InvalidOperationException>(() => EconomyCatalog.Validate([current, other]));
        Assert.Throws<InvalidOperationException>(() => EconomyCatalog.Validate([other with { Choice = null }]));
        Assert.Throws<InvalidOperationException>(() => EconomyCatalog.Validate([current, other with { Status = "diagnostic" }]));
        var valid = EconomyCatalog.Validate([other with { Status = "research", Choice = null }, current]);
        Assert.Equal(current, valid.Single(item => item.IsCurrent));
    }
}
