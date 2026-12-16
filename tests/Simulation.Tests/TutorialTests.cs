using Simulation.Core;
using Simulation.Hosting;
using System.Text;
using System.Text.Json;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class TutorialTests
{
    private static readonly ParticipantId Player = new(1);

    private static ScenarioDefinition World(string industry)
    {
        var control = VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var profile = RealEconomyV12.Create(control);
        var map = MapDesignReader.Read(Encoding.UTF8.GetBytes(OrdinaryNewGameTests.Text("compact_valley_i6c8c.json")), profile);
        return OrdinaryNewGame.Resolve(map, profile, new(3, Seed: 42, StartingIndustry: industry), vnextBalance: MapDesignTests.Balance()).Scenario;
    }

    [Theory]
    [InlineData("food")]
    [InlineData("materials")]
    [InlineData("dairy")]
    [InlineData("woodworking")]
    public void LivingCityLessonsAreOptionalAndUseOnlyConfirmedEvents(string industry)
    {
        var world = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.Default),
            EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile()),
            new(3, Seed:42, StartingIndustry:industry), vnextBalance:MapDesignTests.Balance()).Scenario;
        var engine = new SimulationEngine(world);
        var view = PlayerDesk.Read(engine, Player);
        var initial = engine.ComputeStateHash();
        var progress = new TutorialProgress();
        var added = new[]{ Lesson.AutoOrder, Lesson.StopOrders, Lesson.ResidentSale, Lesson.FoodAid, Lesson.RoadUpgrade };
        foreach(var step in added)
        {
            Assert.Contains(step, TutorialProgress.InChapter(TutorialProgress.Chapter(step), view));
            foreach(string language in new[]{"ru","en"})
                Assert.NotEmpty(TutorialGuide.Explain(step, view, world, language).Body);
            Assert.False(progress.Done(step));
        }
        foreach(var lesson in Enum.GetValues<Lesson>().Except(added))progress.Skip(lesson);
        Assert.Null(progress.Current(view));
        progress.Follow(Lesson.FoodAid);
        Assert.Equal(Lesson.FoodAid, progress.Current(view));
        var paid = new PublicSimulationEvent(1,1,1,"MunicipalFood",Player,2,"cheese",1,100,"");
        Assert.False(progress.Observe(paid with { ActorId = new(2) }, view, world));
        Assert.False(progress.Observe(paid with { Quantity = 0 }, view, world));
        Assert.False(progress.Observe(paid with { AmountMinor = 0 }, view, world));
        Assert.False(progress.Done(Lesson.FoodAid));
        Assert.True(progress.Observe(paid, view, world));
        Assert.False(progress.Observe(paid, view, world));
        Assert.False(progress.Done(Lesson.ResidentSale));
        Assert.True(progress.Observe(paid with { Type="ResidentPurchase" }, view, world));
        Assert.False(progress.Observe(paid with { Type="RoadStageCompleted" }, view, world));
        Assert.True(progress.Observe(paid with { Type="RoadStageCompleted", Quantity=2 }, view, world));
        Assert.False(progress.Done(Lesson.Sale));
        var resumed=TutorialProgress.Restore(progress.Capture(2),2);
        Assert.True(resumed.Done(Lesson.FoodAid));
        Assert.True(resumed.Done(Lesson.ResidentSale));
        Assert.True(resumed.Done(Lesson.RoadUpgrade));
        Assert.Equal(initial,engine.ComputeStateHash());
    }

    [Fact]
    public void HistoricalProgressAndChapterNumbersSurviveNewOptionalSteps()
    {
        var view=PlayerDesk.Read(new(World("food")),Player);
        var previous=TutorialProgress.Restore(new([(Lesson)10,(Lesson)70,(Lesson)91],[(Lesson)61],
            false,(Lesson)50,0,null),0);
        Assert.True(previous.Done(Lesson.Move));
        Assert.True(previous.Done(Lesson.Fleet));
        Assert.True(previous.Done(Lesson.Vote));
        Assert.True(previous.Skipped(Lesson.Purchase));
        Assert.Equal(Lesson.Gather,previous.Current(view));
        Assert.DoesNotContain(Lesson.AutoOrder,TutorialProgress.InChapter(5,view));
        Assert.DoesNotContain(Lesson.FoodAid,TutorialProgress.InChapter(9,view));
        Assert.DoesNotContain(Lesson.ResidentSale,TutorialProgress.InChapter(9,view));
    }

    [Fact]
    public void SkipDisableRestoreRestartAndEarlierBackup()
    {
        var view = PlayerDesk.Read(new(SustainableEconomyTests.World()), Player);
        var progress = TutorialProgress.Restore(null, 0);
        Assert.Equal(Lesson.Move, progress.Current(view));
        progress.Note(Lesson.Map);
        progress.Skip(Lesson.Move);
        Assert.Equal(Lesson.Camera, progress.Current(view));
        progress.Disabled = true;
        Assert.Null(progress.Current(view));
        var memory = JsonSerializer.Deserialize<TutorialMemory>(JsonSerializer.Serialize(progress.Capture(80)));
        var loaded = TutorialProgress.Restore(memory, 80);
        Assert.True(loaded.Disabled);
        Assert.True(loaded.Skipped(Lesson.Move));
        Assert.False(loaded.Done(Lesson.Move));
        Assert.True(loaded.Done(Lesson.Map));
        Assert.False(TutorialProgress.Restore(memory, 79).Done(Lesson.Map));
        Assert.False(TutorialProgress.Restore(memory! with { Done = [(Lesson)1000] }, 80).Disabled);
        loaded.Follow(Lesson.Camera);
        Assert.True(loaded.Skipped(Lesson.Move));
        loaded.Follow(Lesson.Move);
        Assert.True(loaded.Pending(Lesson.Move));
        loaded.Follow(Lesson.Experience);
        Assert.Equal(Lesson.Experience, loaded.Current(view));
        loaded.Follow(Lesson.Technology);
        Assert.Equal(Lesson.Technology, TutorialProgress.Restore(loaded.Capture(80), 80).Current(view));
        loaded.Restart();
        Assert.Equal(Lesson.Move, loaded.Current(view));
        Assert.True(loaded.Pending(Lesson.Map));
    }

    [Theory]
    [InlineData("food")]
    [InlineData("materials")]
    [InlineData("woodworking")]
    [InlineData("dairy")]
    public void EachSpecialtyCanPreviewEveryLessonWithoutChangingTheWorld(string industry)
    {
        var world = World(industry);
        var session = new GameSession(new(world));
        var view = PlayerDesk.Read(session.Engine, Player);
        var initial = session.Engine.ComputeStateHash();
        var recipe = world.Recipes.Single(r => r.Id == StartingSpecializations.Direction(industry)!.RecipeId);
        foreach (var language in new[] { "ru", "en" })
        {
            for (int chapter = 1; chapter <= 9; ++chapter)
            {
                Assert.NotEmpty(TutorialGuide.Chapter(chapter, language));
                Assert.NotEmpty(TutorialProgress.InChapter(chapter));
                foreach (var step in TutorialProgress.InChapter(chapter))
                {
                    var help = TutorialGuide.Explain(step, view, world, language);
                    Assert.NotEmpty(help.Title);
                    Assert.NotEmpty(help.Body);
                    Assert.NotEmpty(help.Topic);
                }
            }
            Assert.Contains(PlayerText.Item(language, recipe.OutputItem), TutorialGuide.Explain(Lesson.Enable, view, world, language).Body);
            var point = TutorialGuide.Explain(Lesson.Gather, view, world, language).Position;
            Assert.Contains(view.Resources, r => r.Position == point && recipe.Uses(r.ItemId) && r.Stock > 0);
        }
        Assert.Equal(initial, session.Engine.ComputeStateHash());
        Assert.Empty(session.CommandTape);
    }

    [Fact]
    public void ProgressRecognizesAnActiveSecondLineAfterRestore()
    {
        var session = WorkshopD1Tests.Equipped();
        WorkshopD1Tests.Supply(session);
        WorkshopD1Tests.StartBoth(session);
        WorkshopD1Tests.Step(session, new(ActionKind.SetProductionEnabled, Enterprise:new(8), Enabled:false));
        session.AdvanceTo(session.Engine.Tick + 100);
        Assert.Equal(0, WorkshopD1Tests.Lines(session).Single(w => w.Id == 8).CompletedBatches);
        Assert.True(WorkshopD1Tests.Lines(session).Single(w => w.Id != 8).CompletedBatches > 0);
        var loaded = CheckpointStore.Decode(CheckpointStore.Encode(session));
        var view = PlayerDesk.Read(loaded.Engine, Player);
        var world = loaded.Engine.Configuration();
        var progress = new TutorialProgress();
        progress.Observe(view, world);
        Assert.True(progress.Done(Lesson.Batch));
        Assert.True(progress.Done(Lesson.Line));
        Assert.Contains(PlayerText.Item("ru", "bread"), TutorialGuide.Explain(Lesson.Batch, view, world, "ru").Body);
    }

    [Fact]
    public void ImportCreditsPurchaseAndGatheringRequiresARelevantIngredient()
    {
        var world = World("woodworking");
        var session = new GameSession(new(world));
        session.AttachControllers(world.Participants.Select(p => (IController)new SelfBallotController(new(p.Id))).ToArray());
        var progress = new TutorialProgress();
        PlayerView View() => PlayerDesk.Read(session.Engine, Player);
        Move(session, world.CapitalDemand!.Terminal);
        Step(session, new(ActionKind.BuyImport, ItemId: "steel", Quantity: 10000), accepted:false);
        progress.Observe(View(), world);
        Assert.False(progress.Done(Lesson.Purchase));
        Step(session, new(ActionKind.BuyImport, ItemId: "steel", Quantity: 1));
        progress.Observe(View(), world);
        Assert.True(progress.Done(Lesson.Purchase));
        Assert.False(progress.Done(Lesson.Delivery));
        foreach (var item in new[] { "grain", "wood" })
        {
            var site = FriendlyGuidance.GatherSite(View(), "ru", item)!;
            Move(session, new(site.X, site.Z));
            Step(session, PlayerDesk.Harvest(item, 1));
            Idle(session);
            foreach (var e in session.Engine.PublicEventsSince(0)) progress.Observe(e, View(), world);
            Assert.Equal(item == "wood", progress.Done(Lesson.Gather));
        }
    }

    [Fact]
    public void GuidanceRecordsRealReceiptsAndIgnoresOtherActorsAndRejectedOrders()
    {
        var world = World("woodworking");
        var session = new GameSession(new(world));
        session.AttachControllers(world.Participants.Select(p => (IController)new SelfBallotController(new(p.Id))).ToArray());
        var progress = new TutorialProgress();
        PlayerView View() => PlayerDesk.Read(session.Engine, Player);
        Step(session, new(ActionKind.AcceptProvincialSupport));
        Move(session, View().Fleet!.Dealer);
        Step(session, new(ActionKind.BuyHandcart));
        var goal = FriendlyGuidance.Read(View(), world, "ru");
        var anchor = new Cell(goal.X, goal.Z);
        Move(session, anchor);
        Step(session, PlayerDesk.BuyPlot(goal.TargetId));
        progress.Observe(View(), world);
        Assert.True(progress.Done(Lesson.Support));
        Assert.True(progress.Done(Lesson.Cart));
        Assert.True(progress.Done(Lesson.Parcel));
        Assert.False(progress.Done(Lesson.Materials));
        Move(session, world.CapitalDemand!.Terminal);
        Step(session, new(ActionKind.CollectProvincialSupply));
        var supply = View().Inventories.Single(i => i.Stock.Any(s => s.ItemId == "steel"));
        var ground = new InventoryId(View().Storage!.Ground.Single(g => g.PlotId == goal.TargetId).InventoryId);
        foreach (var m in supply.Stock)
            ProvincialSupportI6C8CTests.Haul(session, supply.Id, ground, m.ItemId, m.Quantity);
        Step(session, PlayerDesk.Build(anchor, "woodworking"));
        session.AdvanceTo(View().Development!.Projects.Single().CompletesTick);
        var enterprise = View().Enterprises.Single();
        var guide = TutorialGuide.Explain(Lesson.Enable, View(), world, "ru");
        Assert.Contains("Запас сырья в партиях — " + View().Economy!.EnterpriseSupply!.StartBatches, guide.Body);
        Step(session, PlayerDesk.Work(enterprise.Id.Value, true));
        session.AdvanceTo(session.Engine.Tick + 200);
        progress.Observe(View(), world);
        Assert.True(progress.Done(Lesson.Batch));
        Assert.True(progress.Done(Lesson.Staff));
        Assert.False(progress.Done(Lesson.Sale));
        Step(session, PlayerDesk.Transfer(enterprise.OutputId.Value, Carrier(session).Value, "plank", 1));
        Idle(session);
        Move(session, world.CapitalDemand.Terminal);
        var offer = View().CapitalOffers.First(o => o.ItemId == "plank" && o.RemainingQuantity > 0);
        Step(session, PlayerDesk.Sell(offer.Id, "plank", 2), accepted: false);
        Step(session, PlayerDesk.Sell(offer.Id, "plank", 1));
        var pending = View();
        foreach (var e in session.Engine.PublicEventsSince(0)) progress.Observe(e, pending, world);
        Assert.True(progress.Done(Lesson.Cargo));
        Assert.False(progress.Done(Lesson.Sale));
        session.AdvanceTo(pending.CapitalOffers.Single(o => o.Id == offer.Id).CutoffTick!.Value);
        var paid = session.Engine.PublicEventsSince(0).Single(e => e.Type == "CapitalSaleSettled" && e.ActorId == Player);
        Assert.False(progress.Observe(paid with { ActorId = new(2) }, View(), world));
        Assert.True(progress.Observe(paid, View(), world));
        Assert.False(progress.Observe(paid, View(), world));
        Assert.True(progress.Done(Lesson.Sale));
        progress.Restart(View().Participant.Position);
        progress.Observe(View(), world);
        Assert.Equal(Lesson.Move, progress.Current(View()));
        Assert.True(progress.Done(Lesson.Sale));
        Assert.Equal(session.Engine.ComputeStateHash(), CheckpointStore.Decode(CheckpointStore.Encode(session)).Engine.ComputeStateHash());
    }
}
