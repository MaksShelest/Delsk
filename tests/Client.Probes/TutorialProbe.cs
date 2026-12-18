using Godot;
using Simulation.Core;
using Simulation.Hosting;
using System.Reflection;
using System.Text.Json;

/// <summary>Обычная партия с тремя NPC. Окна и кнопки настоящие, ход тиков под управлением теста.</summary>
public partial class TutorialProbe : Control
{
    private const BindingFlags Flags = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly ParticipantId Human = new(1);
    private string _output = "";
    private Playfield _game = null!;
    private GameSession Session => Field<GameSession>("_session");
    private PlayerView View => PlayerDesk.Read(Session.Engine, Human);
    private readonly List<string> _checks = [], _pressed = [];
    private T Field<T>(string key) => (T)typeof(Playfield).GetField(key, Flags)!.GetValue(_game)!;
    private void Call(string method, params object[] args) => typeof(Playfield).GetMethod(method, Flags)!.Invoke(_game, args);
    private void Check(bool success, string message)
    {
        if (!success) throw new InvalidOperationException(message);
        _checks.Add(message);
        GD.Print("E54 ", message);
    }
    private static IEnumerable<T> VisibleNodes<T>(Node root) where T : Control =>
        root.FindChildren("*", "", true, false).OfType<T>().Where(n => n.IsVisibleInTree());
    private T Find<T>(string key) where T : Control => VisibleNodes<T>(_game).FirstOrDefault(n => n.Name == key)
        ?? throw new InvalidOperationException("Missing visible " + key + " · " +
            string.Join(", ", VisibleNodes<Button>(_game).Select(b => b.Name + " " + b.Text)));
    private async Task Frames(int n = 3)
    {
        for (int i = 0; i < n; ++i) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }
    private async Task Shot(string name)
    {
        await Frames();
        RenderingServer.RenderLoopEnabled = true;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        RenderingServer.RenderLoopEnabled = false;
        using var image = GetViewport().GetTexture().GetImage();
        Check(image.SavePng(Path.Combine(_output, name + ".png")) == Error.Ok, "capture " + name);
    }
    private async Task SizeTo(int x, int y)
    {
        GetWindow().Size = new(x,y);
        GetWindow().ContentScaleSize = GetWindow().Size;
        await Frames(5);
    }
    private Task Click(string key) => Click(Find<Button>(key));
    private async Task Click(Button button)
    {
        UiNavigation.Reveal(button);
        await Frames();
        string key = button.Name;
        var point = button.GetGlobalRect().GetCenter();
        if (button.Disabled || !GetViewportRect().HasPoint(point))
            throw new InvalidOperationException($"Unavailable {key} {button.TooltipText} at {point}");
        int window = GetWindow().GetWindowId();
        GD.Print("click ", key, " ", button.Text);
        _pressed.Add(key);
        bool fired = false;
        void Observe() => fired = true;
        button.Pressed += Observe;
        bool touch = GetViewportRect().Size.Y < 480;
        if (!touch) Input.ParseInputEvent(new InputEventMouseMotion { WindowId=window, Position=point, GlobalPosition=point });
        foreach (bool down in new[] {true,false})
        {
            if (touch) Input.ParseInputEvent(new InputEventScreenTouch { WindowId=window, Position=point, Index=0, Pressed=down });
            else Input.ParseInputEvent(new InputEventMouseButton
                { WindowId=window,Position=point,GlobalPosition=point,ButtonIndex=MouseButton.Left,Pressed=down });
            await Frames(2);
        }
        if (!fired) await Frames(2);
        if (GodotObject.IsInstanceValid(button)) button.Pressed -= Observe;
        if (!fired) throw new InvalidOperationException("No signal at " + point + " for " + key);
        await Frames(1);
    }
    private async Task Context(string key)
    {
        string name = ContextActionsPanel.ButtonName(key);
        if (!VisibleNodes<Button>(_game).Any(n => n.Name == name)) await Click("ContextMore");
        await Click(name);
    }
    private void Step()
    {
        if (Session.Engine.WaitingForBallots && View.Elections.Voting is {} vote && vote.Awaiting.Contains(Human))
        {
            Session.Send(Human, PlayerDesk.Vote(vote.Election.Value,(vote.RequiredCandidate ?? Human).Value));
            Session.PumpVoting();
        }
        Session.Step();
    }
    private void Advance(Func<bool> done)
    {
        Session.SetPaused(false);
        int limit = 1500;
        while (!done() && limit-- > 0) Step();
        if (limit <= 0) throw new InvalidOperationException("Wait exceeded at t" + View.Tick);
        Session.SetPaused(true);
        Call("Refresh");
    }
    private void Accepted(string? id = null)
    {
        id ??= Field<string>("_trackedId");
        var command = Session.CommandTape.Last(c => c.Command.CommandId == id);
        Advance(() => Session.Engine.Result(id) != null && !View.Participant.Busy && View.Transfers.Length == 0);
        var result = Session.Engine.Result(id);
        Check(result?.Status == ResultStatus.Accepted, "Core " + command.Command.Action.Kind + " " + result?.ReasonCode);
    }
    private void Move(Cell cell)
    {
        if (View.Participant.Position != cell) Accepted(Session.Send(Human, PlayerDesk.Move(cell.X, cell.Z)));
        Check(View.Participant.Position == cell, "arrived " + cell);
    }
    private static bool Opening => OS.GetCmdlineUserArgs().Contains("opening");

    private async Task OpenStalls()
    {
        // Отдельный сеанс для двух операторов. Весь товар добыт и перевезён обычными командами.
        var scenario=Session.Engine.Configuration();
        var prepared=new GameSession(new SimulationEngine(scenario));
        void Set(string key,object value)=>typeof(Playfield).GetField(key,Flags)!.SetValue(_game,value);
        Set("_session",prepared);
        Set("_scheduler",new TickScheduler(prepared));
        prepared.SetPaused(true);
        Call("RebuildChrome");
        Call("Refresh");
        await Frames();
        var supplier=new ParticipantId(2);
        PlayerView Supplier()=>PlayerDesk.Read(Session.Engine,supplier);
        void Send(GameAction action)
        {
            var id=Session.Send(supplier,action);
            Advance(()=>Session.Engine.Result(id)!=null && !Supplier().Participant.Busy && !Supplier().Transfers.Any());
            var result=Session.Engine.Result(id);
            Check(result?.Status==ResultStatus.Accepted, "supplier "+action.Kind+" "+result?.ReasonCode);
        }
        var shop=Supplier().Buildings.Single(s=>s.Kind==BuildingKind.Shop);
        var own=View.Buildings.Single(s=>s.Kind==BuildingKind.Shop);
        var node=scenario.ResourceNodes.Where(n=>n.ItemId=="wood" && n.Rules!.Public)
            .OrderBy(n=>Math.Abs(n.Position.X-shop.Position.X)).First().Position;
        Send(PlayerDesk.Move(node.X,node.Z));
        Send(PlayerDesk.Harvest("wood",6));
        Send(PlayerDesk.Move(shop.Position.X,shop.Position.Z));
        Send(PlayerDesk.Transfer(Supplier().Participant.InventoryId.Value,shop.InputId.Value,"wood",6));
        Move(node);
        Accepted(Session.Send(Human,PlayerDesk.Harvest("wood",3)));
        Move(own.Position);
        Accepted(Session.Send(Human,PlayerDesk.Transfer(View.Participant.InventoryId.Value,own.InputId.Value,"wood",3)));
        Move(View.ProductionContent!.Terminal);
        Move(node);
        await Click("HudTablet");
        await Click("PlayerSell");
        await Frames();
        await Click("ExchangePage3");
        await Shot("stall");
        await Click("List");
        Accepted();
        Check(View.Retail!.Offers.Any(o=>o.Seller==Human.Value && o.Units==3),"stocked shelf");
        await Shot("listing");
        await Click("ExchangePage7");
        await Shot("guide");
        await Click("ExchangePage8");
        await Frames();
        Send(new(ActionKind.SetShelf,Building:shop.Id,ItemId:"wood",UnitPriceMinor:65,Enabled:true));
        await Click("ExchangePage1");
        var search=Find<LineEdit>("TradeSearch");
        search.Text="Древесина";
        search.EmitSignal(LineEdit.SignalName.TextChanged, search.Text);
        Find<SpinBox>("TradeQuantity").Value=4;
        await Frames();
        await Click(VisibleNodes<Button>(_game).Single(b=>b.Name=="Order" && !b.Disabled));
        await Shot("remote");
        await Click("Order");
        Accepted();
        await Click("ExchangePage2");
        Check(Find<Button>("Take").Disabled && View.Retail.Waiting.Single().Remaining==4,"paid but still on site");
        await Shot("reserved");
        Call("CloseTablet");
        Move(shop.Position);
        Call("OpenExchangeOrMap");
        await Frames();
        await Click("ExchangePage2");
        Find<SpinBox>("TradeQuantity").Value=4;
        await Shot("pickup");
        await Click("Take");
        Accepted();
        Check(View.Retail!.Waiting.IsEmpty,"full collection");
        var receipt=Session.Engine.LocalPrices().Single(p=>p.ItemId=="wood");
        Check(receipt.Lifetime==new LocalTurnover(4,260,1),"one local payment, four units");
        await Click("ExchangePage7");
        Check(VisibleNodes<Label>(_game).Any(l=>l.Text.Contains("Местная средняя") && l.Text.Contains("0,65")),"paused guide");
        await Shot("price");
        GD.Print("Opening t",View.Tick);
    }

    private async Task Start()
    {
        _game = GD.Load<PackedScene>("res://Playfield.tscn").Instantiate<Playfield>();
        AddChild(_game);
        await Frames(6);
        await Click("NewGameSetup");
        await Click(VisibleNodes<Button>(Find<Control>("AdvancedWorldOptions")).First());
        Find<LineEdit>("NewWorldSeed").Text = "42";
        await Click("StartGame");
        if (Opening)
        {
            await Shot("preliminary");
            await Click("Specialization_dairy");
            await Shot("choices");
            await Click("Specialization_woodworking");
            await Click("OpeningDetails");
            await Shot("support");
            await SizeTo(820,410);
            await Shot("compact");
            await SizeTo(1100,720);
        }
        else await Click("Specialization_woodworking");
        await Click("ConfirmSpecialization");
        _game.SetProcess(false);
        var cfg = Session.Engine.Configuration();
        Check(cfg.Seed == 42 && cfg.Participants.Length == 4 && cfg.Id == PlayMaps.LongTractV3ScenarioId &&
            cfg.EconomyProfileId == "real-economy-v1-8", "resolved " + cfg.EconomyProfileId);
        await Click("JoinProvincialProgram");
        await Click("JoinProvincialProgram");
        Accepted();
        await Click(VisibleNodes<Button>(Find<Control>("ProvincialProgram")).Single(b => b.Text == "Закрыть"));
    }
    private TutorialProgress Progress => Field<TutorialProgress>("_tutorial");

    private async Task Search(string term)
    {
        var search = Find<LineEdit>("HelpSearch");
        search.Text = term;
        search.EmitSignal(LineEdit.SignalName.TextChanged, term);
        await Frames();
    }

    private async Task ReadGuide()
    {
        Call("Refresh");
        Check(Progress.Done(Lesson.Support), "credit actual grant");
        await Click("StarterGoalMore");
        await Shot("goal");
        await Click("TutorialOpen");
        Check(Find<OptionButton>("TutorialChapter").ItemCount == 9, "nine chapters");
        await Shot("guide");
        var chapters=Find<OptionButton>("TutorialChapter");
        foreach(var pair in new[]{(Lesson.AutoOrder,"regular"),(Lesson.RoadUpgrade,"upgrade"),(Lesson.FoodAid,"aid")})
        {
            int chapter=TutorialProgress.Chapter(pair.Item1)-1;
            chapters.Select(chapter);
            chapters.EmitSignal(OptionButton.SignalName.ItemSelected,(long)chapter);
            await Frames();
            await Click("Lesson_"+(int)pair.Item1);
            Check(!Progress.Done(pair.Item1),"no preview credit "+pair.Item1);
            UiNavigation.Reveal(Find<Label>("TutorialDirections"));
            await Shot("lesson-"+pair.Item2);
        }
        chapters.Select(0);
        chapters.EmitSignal(OptionButton.SignalName.ItemSelected,0L);
        await Frames();
        await Click("TutorialHelp");
        Check(Session.Paused, "help pauses time");
        var topics = (OptionButton)_game.FindChild("HelpTopics", true, false);
        await Search("abcdef12345");
        Check(topics.ItemCount == 0, "no matching topics");
        await Search("");
        Check(topics.ItemCount >= 11, "reset search");
        await Search("Склады и перенос");
        Check(topics.ItemCount == 1, "find storage");
        await Shot("help");
        await SizeTo(800, 360);
        await Search("частые проблемы");
        Check(Find<ScrollContainer>("HelpArticle").Size.Y >= 120, "visible article at 800x360");
        await Shot("help-small");
        await Click("HelpClose");
        await Shot("guide-small");
        await Click("TutorialSkip");
        Check(Find<Label>("TutorialGoal").Text.Contains("камеру"), "tap Skip at 800x360");
        await SizeTo(1100, 720);
        Check(Progress.Skipped(Lesson.Move) && !Progress.Done(Lesson.Move), "skip differs from completion");
        await Click("TutorialToggle");
        Check(Progress.Disabled && !VisibleNodes<Button>(_game).Any(b => b.Name == "TutorialOpen"), "disable");
    }

    private async Task Reload()
    {
        await Click("HudMenu");
        await Click("SaveCurrentWorld");
        string id = Field<string>("_worldId");
        var hash = Session.Engine.ComputeStateHash();
        var previous = Progress;
        Call("OpenSavedWorld", id, false);
        await Frames(6);
        Check(!ReferenceEquals(previous, Progress) && Progress.Disabled && Progress.Done(Lesson.Support) &&
            Progress.Skipped(Lesson.Move), "reload progress from selected world");
        Check(hash == Session.Engine.ComputeStateHash(), "identical simulation after reload");
        await Click("HudMenu");
        await Click("PauseGuide");
        await Click("TutorialToggle");
        Check(!Progress.Disabled, "enable from pause menu");
        await Click("TutorialOpen");
        await Click("TutorialRestart");
        Check(Progress.Pending(Lesson.Move) && Progress.Done(Lesson.Support), "restart credits previous support");
        await Click("TabletClose");
        Check(hash == Session.Engine.ComputeStateHash(), "no economic effect from replay");
    }

    private async Task Learn()
    {
        await Click("StarterGoalWhere");
        Check(Progress.Done(Lesson.Map), "open map from hint");
        await Click("TabletClose");
        var point = new Vector2(560, 330);
        int window = GetWindow().GetWindowId();
        foreach (bool down in new[] {true,false})
        {
            Input.ParseInputEvent(new InputEventMouseButton { WindowId=window, Position=point,
                GlobalPosition=point, ButtonIndex=MouseButton.WheelUp, Pressed=down });
            await Frames(2);
        }
        Check(Progress.Done(Lesson.Camera), "camera zoom");
        float yaw = Field<PresentationStage>("_stage").CameraYaw;
        var end = point + new Vector2(70,0);
        Input.ParseInputEvent(new InputEventMouseButton { WindowId=window, Position=point,
            GlobalPosition=point, ButtonIndex=MouseButton.Right, Pressed=true });
        await Frames(2);
        Input.ParseInputEvent(new InputEventMouseMotion { WindowId=window, Position=end, GlobalPosition=end,
            Relative=end-point, ButtonMask=MouseButtonMask.Right });
        await Frames(2);
        Input.ParseInputEvent(new InputEventMouseButton { WindowId=window, Position=end,
            GlobalPosition=end, ButtonIndex=MouseButton.Right, Pressed=false });
        await Frames(2);
        Check(Field<PresentationStage>("_stage").CameraYaw != yaw, "camera rotation");
        var step = FriendlyGuidance.Read(View, Session.Engine.Configuration(), "ru");
        Move(new(step.X,step.Z));
        Check(Progress.Done(Lesson.Move) && Progress.Current(View) == Lesson.Parcel, "advance after actual motion");
        var buy = "buy:" + step.TargetId;
        Check(Find<Button>(ContextActionsPanel.ButtonName(buy)).HasThemeStyleboxOverride("normal"), "highlight local action");
        await Shot("plot");
        await Context(buy);
        Accepted();
        Check(Progress.Done(Lesson.Parcel), "credit actual purchase");
        await Click("StarterGoalWhere");
        await Shot("route");
        await Click("TutorialOpen");
        Check(Find<OptionButton>("TutorialChapter").Selected == 1, "resume chapter two after purchase");
        await Shot("business");
        await Click("TutorialGo");
        Check(Field<Cell?>("_guideCell") == View.ProductionContent!.Terminal, "Go keeps the route visible");
        var hash = Session.Engine.ComputeStateHash();
        _game._Notification((int)NotificationApplicationFocusOut);
        Check(Session.Paused, "background pause");
        _game._Notification((int)NotificationApplicationFocusIn);
        Call("OpenAppearanceSettings");
        await Frames(5);
        var dialog = Field<AcceptDialog>("_appearanceDialog");
        var pack = (OptionButton)dialog.FindChild("VisualPack",true,false);
        Check(pack.ItemCount > 1, "appearance options");
        long selected = pack.Selected == 0 ? 1 : 0;
        pack.Select((int)selected);
        pack.EmitSignal(OptionButton.SignalName.ItemSelected, selected);
        dialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Frames(5);
        Check(hash == Session.Engine.ComputeStateHash() && Progress.Current(View) == Lesson.Materials,
            "lesson unchanged after interruption and appearance switch");
        Call("ChangeLanguage");
        await Frames(6);
        await Click("TutorialOpen");
        var chapter = Find<OptionButton>("TutorialChapter");
        chapter.Select(2);
        chapter.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
        await Frames();
        Check(Find<Label>("TutorialDirections").Text.Contains(PlayerText.Item("en","plank")), "English recipe");
        await Shot("production-en");
        await Click("TabletClose");
        Move(View.ProductionContent!.Terminal);
        await Context("provincial:collect");
        Accepted();
        Check(Progress.Done(Lesson.Materials) && Progress.Current(View) == Lesson.Build, "credit grant delivery");
        var load = ContextActions.Read(Session.Engine, Human, Session.Engine.Configuration(), "en")
            .First(c => c.Key.StartsWith("grant-load:", StringComparison.Ordinal));
        await Context(load.Key);
        Accepted();
        Check(FriendlyGuidance.Read(View, Session.Engine.Configuration(), "en").Id == "program-drop", "physical pickup changes destination");
        await Shot("carrying-en");
    }

    public override async void _Ready()
    {
        try
        {
            // На llvmpipe отрисовываем только кадры захвата. Дерево и обработка ввода работают каждый кадр.
            RenderingServer.RenderLoopEnabled = false;
            MouseFilter = MouseFilterEnum.Ignore;
            var args = OS.GetCmdlineUserArgs();
            _output = args[Array.IndexOf(args, "--output") + 1];
            await Start();
            if (Opening) { await OpenStalls(); GetTree().Quit(); return; }
            await ReadGuide();
            await Reload();
            await Learn();
            var npc = Session.CommandTape.Where(c => c.Command.ActorId != Human).GroupBy(c => c.Command.ActorId)
                .Select(g => new { actor = g.Key.Value, commands = g.Count() }).ToArray();
            Check(npc.Length == 3, "three active NPC controllers");
            File.WriteAllText(Path.Combine(_output,"native.json"), JsonSerializer.Serialize(new
            {
                status = "succeeded", tick = View.Tick, npc, profile = Session.Engine.Configuration().EconomyProfileId,
                checks = _checks, pressed = _pressed
            }, new JsonSerializerOptions { WriteIndented = true }));
            GetTree().Quit();
        }
        catch (Exception ex) { GD.PushError(ex.ToString()); await Shot("failed"); GetTree().Quit(1); }
    }
}
