using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public class FriendlyGuidanceTests
{
    private static readonly ParticipantId Human = new(1);

    private static (ScenarioDefinition Scenario, GameSession Session, PlayerView View) World()
    {
        var scenario = OrdinaryNewGame.Resolve(MapDesignTests.Template("compact_valley"), MobileEquipmentI4Tests.Profile(), new(3), vnextBalance: MapDesignTests.Balance()).Scenario;
        var session = new GameSession(new(scenario));
        return (scenario, session, PlayerDesk.Read(session.Engine, Human));
    }

    [Fact]
    public void BothPresentationsReachTheSameSections()
    {
        var simple = FriendlyGuidance.Navigation(true).SelectMany(page => page.Keys).Order(StringComparer.Ordinal).ToArray();
        var advanced = FriendlyGuidance.Navigation(false).SelectMany(page => page.Keys).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(simple, advanced);
        Assert.Contains("negotiations", simple);
        Assert.Contains("account", simple);
        Assert.Contains("roads", simple);
        Assert.Equal(FriendlyGuidance.Simple, FriendlyGuidance.Normalize(null));
        Assert.Equal(FriendlyGuidance.Advanced, FriendlyGuidance.Normalize("advanced"));
        Assert.Equal(FriendlyGuidance.Simple, FriendlyGuidance.Normalize("other"));
    }

    [Fact]
    public void DefaultPrimaryOrderStaysAndFriendlyKeepsAnImportantDisabledChoice()
    {
        var choices = new[]
        {
            new ContextChoice("section:fleet", "Fleet", null),
            Choice("build", ActionKind.Build),
            Choice("stop", ActionKind.StopHarvest),
            Choice("board", ActionKind.BoardVehicle),
            Choice("harvest", ActionKind.StartHarvesting)
        };
        var state = new ContextSelection();
        state.Update("scope", choices.OrderBy(ContextActions.Priority).ThenBy(c => c.Key, StringComparer.Ordinal).ToArray());
        Assert.Equal(["stop", "board", "harvest"], state.PrimaryKeys());
        var friendly = state.PrimaryKeys(true);
        Assert.Equal("stop", friendly[0]);
        Assert.Contains("harvest", friendly);
        var blocked = new ContextSelection();
        blocked.Update("plot", [Choice("buy", ActionKind.BuyPlot) with { Enabled = false, Details = "money" }, Choice("card", ActionKind.MoveTo)]);
        Assert.Contains("buy", blocked.PrimaryKeys(true));
        Assert.Equal("Биржа", FriendlyGuidance.Caption(new("exchange", "Биржа", null), "ru"));
        Assert.Equal("Exchange", FriendlyGuidance.Caption(new("exchange", "Exchange", null), "en"));
    }

    [Fact]
    public void ProcurementDraftCountsOnlyFreeStockAndUnfilledCommitmentsAtThisDestination()
    {
        var (scenario,session,view)=World();
        string before=session.Engine.ComputeStateHash();
        var input=new InventoryView(new(9001),Human,new(1,1),1000,12,0,[new("wood",6,2)]);
        var enterprise=new EnterpriseView(new(9),Human,input.Id,new(9002),false,0,"NoInputs",0,0,8,0,0,"planks",1,2,1);
        var recipe=new RecipeDefinition("planks","wood",10,"plank",5);
        var offer=new BuyOfferView(1,Human,input.Id,input.Position,"wood",8,5,45,0,80,null,1,3,0,"Open");
        var delivery=new DeliveryContractView(1,1,0,Human,new(2),input.Id,input.Position,"wood",
            3,45,new(1),new(2),new(3),1,"hold",0,90,DeliveredQuantity:1);
        var draft=EnterpriseTradePlan.Read(scenario,view with
        {
            Inventories=[input],
            BuyOffers=[offer,offer with {Id=2,Status="Closed"},offer with {Id=3,DestinationInventory=new(9999)}],
            Contracts=[delivery, delivery with {Id=2,ClosedTick=10}]
        },enterprise,recipe,"wood",false);
        Assert.Equal(0,draft.Shortage(1));
        Assert.Equal(9,draft.Shortage(2));
        Assert.Equal(4,draft.Available);
        Assert.Equal(5,draft.Ordered);
        Assert.Equal(2,draft.InTransit);
        Assert.Equal(new GameAction(ActionKind.CreateBuyOffer,ItemId:"wood",Quantity:9,UnitPriceMinor:45,
            Destination:input.Id),draft.Publish(false,9,45));
        Assert.Equal(before,session.Engine.ComputeStateHash());
    }

    [Fact]
    public void FreshValleyNamesARealResourceAndDoesNotMutateTheWorld()
    {
        var (scenario, session, view) = World();
        string before = session.Engine.ComputeStateHash();
        var step = FriendlyGuidance.Read(view, scenario, "ru");
        Assert.Equal(before, session.Engine.ComputeStateHash());
        Assert.Contains(step.Id, new[] { "find", "harvest" });
        var site = view.Resources.Single(r => r.Position.X == step.X && r.Position.Z == step.Z);
        Assert.True(site.Public);
        Assert.True(site.Stock > 0);
        string title = PlayerText.Local("ru", step.TitleRu, step.TitleEn);
        Assert.Contains(PlayerText.Accusative("ru", site.ItemId), title);
        Assert.DoesNotContain("Добудьте " + PlayerText.Item("ru", site.ItemId), title);
        long price = view.Plots.Where(p => p.OwnerId is null && !p.IsCorridor && !p.IsShopSite && p.ExpansionFor is null).Min(p => p.PriceMinor);
        Assert.DoesNotContain(PlayerText.Money(price, "ru"), PlayerText.Local("ru", step.DetailRu, step.DetailEn));
        Assert.Equal($"resource:{step.X}:{step.Z}:{site.ItemId}", FriendlyGuidance.PredictedKey(step));
        var en = FriendlyGuidance.Read(view, scenario, "en");
        Assert.Equal(step.Id, en.Id);
        Assert.Equal(step.X, en.X);
        Assert.Equal(step.Z, en.Z);
    }

    [Fact]
    public void AProductionBuildingSkipsTheFirstHarvestLesson()
    {
        var (scenario, _, view) = World();
        var owner = view.Participant.Id;
        var enterprise = new EnterpriseView(new(9), owner, new(9), new(10), false, 0, "NoInputs", 0, 0, 8, 0, 0, "planks", 1, 2, 1);
        var building = new BuildingView(new(9), owner, "sawmill", BuildingKind.Production, 1, view.Participant.Position, [view.Participant.Position], new(9), new(10));
        var step = FriendlyGuidance.Read(view with { Enterprises = [enterprise], Buildings = [building] }, scenario, "ru");
        Assert.Equal("produce", step.Id);
        Assert.NotEqual("find", step.Id);
    }

    [Fact]
    public void ConstructionTextUsesCatalogNumbersAndNamesTheShortage()
    {
        var (scenario, _, view) = World();
        var type = scenario.BuildingTypes!.Where(t => t.Kind == BuildingKind.Production).OrderBy(t => t.Levels.Single(l => l.Level == 1).PriceMinor).First();
        var level = type.Levels.Single(l => l.Level == 1);
        var pack = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        string text = FriendlyGuidance.ConstructionText(view, scenario, type, level, pack, "ru");
        Assert.Contains(PlayerText.Money(level.PriceMinor, "ru"), text);
        Assert.Contains(PlayerText.Money(view.AvailableCashMinor, "ru"), text);
        Assert.Contains("Цена каталога", text);
        foreach (var material in level.Materials)
        {
            Assert.Contains(material.Quantity.ToString(System.Globalization.CultureInfo.InvariantCulture), text);
            Assert.Contains(PlayerText.Item("ru", material.ItemId), text);
        }
        Assert.Contains("не хватает", text);
        Assert.Contains(" / ", text);
    }

    [Fact]
    public void PhrasesUseTheResourceFormAndTheFactoryKeepsItsOwnName()
    {
        Assert.Equal("Соберите 1 свёклу", PlayerText.ActionPhrase("ru", "gather", "beet", 1));
        Assert.Equal("Соберите зерно", PlayerText.ActionPhrase("ru", "gather", "grain", 0));
        Assert.Equal("Добудьте 1 древесину", PlayerText.ActionPhrase("ru", "extract", "wood", 1));
        Assert.Equal("Добудьте 1 железную руду", PlayerText.ActionPhrase("ru", "extract", "iron_ore", 1));
        Assert.Equal("Продайте 1 свёклу", PlayerText.ActionPhrase("ru", "sell", "beet", 1));
        Assert.Equal("Продайте древесину", PlayerText.ActionPhrase("ru", "sell", "wood", 0));
        Assert.Equal("Начать добычу: Кокс", PlayerText.ActionPhrase("ru", "gather", "coke", 1));
        Assert.Equal("Gather 1 beet", PlayerText.ActionPhrase("en", "gather", "beet", 1));
        Assert.Equal("Harvest 1 wood", PlayerText.ActionPhrase("en", "extract", "wood", 1));
        Assert.Equal("Sell beet", PlayerText.ActionPhrase("en", "sell", "beet", 0));
        Assert.Equal("Лесопилка", PlayerText.Enterprise("ru", "woodworking", 1));
        Assert.Equal("Sawmill", PlayerText.Enterprise("en", "woodworking", 1));
        Assert.Equal("Пекарня", PlayerText.Enterprise("ru", "food", 1));
        Assert.NotEqual(PlayerText.Enterprise("ru", "food", 1), PlayerText.Enterprise("ru", "woodworking", 1));
    }

    [Fact]
    public void AConfirmedSaleMovesToAPlotAndAnUnobservedSaleDoesNot()
    {
        var (scenario, _, view) = World();
        var before = FriendlyGuidance.Read(view, scenario, "ru");
        Assert.Contains(before.Id, new[] { "find", "harvest" });
        var after = FriendlyGuidance.Read(view, scenario, "ru", sold: true);
        Assert.Equal("plot", after.Id);
        Assert.StartsWith("plot:", FriendlyGuidance.PredictedKey(after));
        Assert.DoesNotContain(PlayerText.Money(view.AvailableCashMinor, "ru"), after.TitleRu);
        var plot = view.Plots.First(p => p.OwnerId is null && !p.IsCorridor && !p.IsShopSite && p.ExpansionFor is null);
        var owned = view with { Plots = view.Plots.Select(p => p.Id == plot.Id ? p with { OwnerId = view.Participant.Id } : p).ToArray() };
        var building = FriendlyGuidance.Read(owned, scenario, "ru", sold: true);
        Assert.Equal("materials", building.Id);
        Assert.Equal("woodworking", building.ItemId);
        Assert.Contains("Лесопилка", building.TitleRu);
        Assert.DoesNotContain("Пищевое", building.TitleRu);
        var memory = new CityReadState();
        Assert.False(memory.Note("harvest"));
        Assert.True(memory.Note("sale"));
        var restored = CityReadState.Restore(System.Text.Json.JsonSerializer.Deserialize<CityReadMemory>(System.Text.Json.JsonSerializer.Serialize(memory.Capture()))!);
        Assert.True(restored.Noted("sale"));
        Assert.False(CityReadState.Restore(new(["seen"], 0)).Noted("sale"));
    }

    [Fact]
    public void SaleProgressCountsAConfirmedSaleNotTheBackpack()
    {
        var (scenario, _, view) = World();
        var pack = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        var offer = new CapitalOfferView(1, "grain", 3, 100, view.Participant.Position, null, 3);
        PlayerView With(StockView stock) => view with
        {
            Inventories = view.Inventories.Select(i => i.Id == pack.Id ? i with { Stock = [stock] } : i).ToArray(),
            CapitalOffers = [offer]
        };
        var step = FriendlyGuidance.Read(With(new("grain", 7, 0)), scenario, "ru");
        Assert.Equal("sell", step.Id);
        Assert.Equal(0, step.Have);
        Assert.Equal(1, step.Need);
        Assert.Contains("Остаток 7", step.DetailRu);
        Assert.Contains("3", step.DetailRu);
        Assert.DoesNotContain("7/3", step.TitleRu + step.DetailRu);
        var waiting = FriendlyGuidance.Read(With(new("grain", 7, 7)), scenario, "ru");
        Assert.Equal("sell", waiting.Id);
        Assert.Equal(0, waiting.Have);
        Assert.Equal(1, waiting.Need);
        Assert.Contains("не подтверждена", waiting.DetailRu);
        var done = FriendlyGuidance.Read(With(new("grain", 7, 0)), scenario, "ru", sold: true);
        Assert.Equal("plot", done.Id);
        var english = FriendlyGuidance.Read(With(new("grain", 7, 0)), scenario, "en");
        Assert.Contains("Remainder 7", english.DetailEn);
        Assert.Equal(1, english.Need);
    }

    [Fact]
    public void BuyPlotHighlightsTheWholeLotAndAResourceStaysOneCell()
    {
        var (scenario, _, _) = World();
        var lot = scenario.Layout!.IndustrialLots[0];
        var plot = new GameAction(ActionKind.BuyPlot, lot.Cells[0]);
        Assert.Equal(lot.Cells.OrderBy(c => c.X).ThenBy(c => c.Z), FriendlyGuidance.Cells(plot, scenario).OrderBy(c => c.X).ThenBy(c => c.Z));
        var byId = scenario.Plots!.First(p => lot.Cells.Contains(p.Position));
        Assert.Equal(lot.Cells.OrderBy(c => c.X).ThenBy(c => c.Z), FriendlyGuidance.Cells(new(ActionKind.BuyPlot, Plot: new(byId.Id)), scenario).OrderBy(c => c.X).ThenBy(c => c.Z));
        var resource = new GameAction(ActionKind.BuyResource, new Cell(2, 2));
        Assert.Equal([new Cell(2, 2)], FriendlyGuidance.Cells(resource, scenario));
        Assert.Empty(FriendlyGuidance.Cells(new GameAction(ActionKind.SellAvailableToCapital), scenario));
    }

    private static ContextChoice Choice(string key, ActionKind kind) => new(key, key, new(kind));
}
