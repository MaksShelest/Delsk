using System.Text;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class IndustrialProfileTests
{
    private static EconomyProfile Released() => EconomyProfile.Read(
        Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile()))));

    [Fact]
    public void EveryTechnologyHasRoomAndAPositiveMarginBeforeFreightAtReferencePrices()
    {
        var world = Released().World;
        var items = world.Items.ToDictionary(i => i.Id);
        var recipes = world.Recipes.ToDictionary(r => r.Id);
        Assert.Equal(102, recipes.Count);
        foreach (var sector in world.Rules.Development!.Industries)
        foreach (var product in sector.Products)
        {
            var level = world.BuildingTypes.Single(b => b.Id == sector.Id).Levels[product.TechnologyLevel - 1];
            var recipe = recipes[product.RecipeId];
            var output = items[recipe.OutputItem];
            Assert.InRange(recipe.RequiredStaff, 1, level.StaffCapacity);
            bool added = sector.Id is "chemical" or "electronics" || recipe.OutputItem is "box" or "aluminum" or "spare";
            int minimum = added ? Math.Max(2,recipe.RequiredStaff/4) : (recipe.RequiredStaff+4)/5;
            Assert.Equal(minimum, recipe.MinimumStaff);
            Assert.True(level.InputCapacity >= recipe.Ingredients.Sum(i => items[i.ItemId].UnitVolume * i.Quantity));
            Assert.True(level.OutputCapacity >= output.UnitVolume * recipe.OutputQuantity);
            long inputs = recipe.Ingredients.Sum(i => items[i.ItemId].BasePriceMinor * i.Quantity);
            long payroll = WorkshopRules.Payroll(world.Rules.Workshops, level.WageMinor, recipe.RequiredStaff * recipe.FullStaffTicks);
            Assert.True(recipe.OutputQuantity * output.BasePriceMinor > inputs + payroll + recipe.EnergyPerBatchMinor, recipe.Id);
        }
    }

    [Fact]
    public void ResolvedProfileAndReplayKeepCurrentRulesAndTheOldProfileStaysSeparate()
    {
        var profile = Released();
        var scenario = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.Default), profile,
            new(3, Seed: 42, StartingIndustry: "materials"), vnextBalance: MapDesignTests.Balance()).Scenario;
        var game = new GameSession(new(scenario));
        var dealer = game.Engine.FleetOf(new(1))!.Dealer;
        StorageC1Tests.Move(game, dealer);
        StorageC1Tests.Step(game, new(ActionKind.BuyHandcart));
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(game));
        var replay = GameSession.Replay(scenario, [.. game.CommandTape], game.Engine.Tick);
        Assert.Equal(game.Engine.ComputeStateHash(), copy.Engine.ComputeStateHash());
        Assert.Equal(game.Engine.ComputeStateHash(), replay.Engine.ComputeStateHash());
        Assert.Equal(RealEconomyV18.ProfileId, scenario.EconomyProfileId);
        Assert.Equal(32, scenario.Population);
        var earlier = EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile(), 2);
        Assert.Equal(RealEconomyV11.ProfileId, earlier.Id);
        Assert.Null(earlier.World.Labor.Industrial);
        Assert.Equal(60, earlier.World.Rules.Fleet!.Models.Single(m => m.Id == "sputnik20").CapacityVolume);
        Assert.Equal(100, profile.World.Rules.Fleet!.Models.Single(m => m.Id == "sputnik20").CapacityVolume);
    }
}
