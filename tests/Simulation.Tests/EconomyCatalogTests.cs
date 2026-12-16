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
        Assert.Equal(RealEconomyV13.ProfileId, EconomyCatalog.ForNewGame(mobile).Id);
        Assert.Equal(new[] { "Классическая экономика", "Реалистичная экономика 1.0", "Реалистичная экономика 1.1", "Реалистичная экономика 1.2", "Реалистичная экономика 1.3" },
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
