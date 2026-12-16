using Godot;
using Simulation.Core;
using Simulation.Hosting;
using System.Reflection;
using System.Text.Json;

/// <summary>Обычная партия с тремя NPC. Окна и кнопки настоящие, ход тиков под управлением теста.</summary>
public partial class E54ExperienceProbe : Control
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
        RenderingServer.RenderLoopEnabled=true;
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        RenderingServer.RenderLoopEnabled=false;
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
        Input.ParseInputEvent(new InputEventMouseMotion { WindowId=window,Position=point,GlobalPosition=point });
        foreach (bool down in new[] {true,false})
        {
            Input.ParseInputEvent(new InputEventMouseButton
                { WindowId=window,Position=point,GlobalPosition=point,ButtonIndex=MouseButton.Left,Pressed=down });
            Input.FlushBufferedEvents();
            await Frames(2);
        }
        if (!fired) await Frames(3);
        if (GodotObject.IsInstanceValid(button)) button.Pressed -= Observe;
        if (!fired) throw new InvalidOperationException("No signal at " + point + " for " + key);
        await Frames(2);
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
    private async Task Start(bool before,bool logistics)
    {
        _game = GD.Load<PackedScene>("res://Playfield.tscn").Instantiate<Playfield>();
        AddChild(_game);
        await Frames(6);
        await Shot("home");
        await Click("NewGameSetup");
        await Shot("setup");
        await Click("ChooseMap");
        await Shot("maps");
        await Click("SelectMap_" + PlayMaps.LongTractV2);
        await Click(VisibleNodes<Button>(Find<Control>("AdvancedWorldOptions")).First());
        Find<LineEdit>("NewWorldSeed").Text = "42";
        await Click("StartGame");
        await Click("Specialization_woodworking");
        await Shot("industry");
        await Click("ConfirmSpecialization");
        _game.SetProcess(false);
        var cfg = Session.Engine.Configuration();
        Check(cfg.Seed == 42 && cfg.Participants.Length == 4 && cfg.Id == PlayMaps.LongTractV2ScenarioId &&
            cfg.EconomyProfileId == (before ? "real-economy-v1-1" : "real-economy-v1-2"), "resolved " + cfg.EconomyProfileId);
        if(logistics)return;
        await Shot("grant");
        await Click("JoinProvincialProgram");
        await Click("JoinProvincialProgram");
        Accepted();
        await Click(VisibleNodes<Button>(Find<Control>("ProvincialProgram")).Single(b => b.Text == "Закрыть"));
        await Shot("world");
    }
    private async Task Build(bool before)
    {
        var step = FriendlyGuidance.Read(View, Session.Engine.Configuration(), "ru", false);
        var site = new Cell(step.X,step.Z);
        Move(site);
        await Context("buy:" + step.TargetId);
        Accepted();
        var terminal = View.ProductionContent!.Terminal;
        Move(terminal);
        await Context("provincial:collect");
        Accepted();
        await Shot("terminal");
        var pack = View.Participant.InventoryId;
        var grant = View.Inventories.Single(i => i.Position == terminal && i.Id != pack && i.Stock.Length > 0);
        while (View.Inventories.Single(i => i.Id == grant.Id).Stock.Any(s => s.Quantity > 0))
        {
            Move(terminal);
            if (!before)
            {
                var load = ContextActions.Read(Session.Engine,Human,Session.Engine.Configuration(),"ru")
                    .First(c=>c.Key.StartsWith("grant-load:",StringComparison.Ordinal));
                await Context(load.Key);
                Accepted();
                Move(site);
                await Context("grant-drop:"+load.Command!.ItemId);
                Accepted();
                continue;
            }
            await Context($"local-transfer:{grant.Id.Value}:{pack.Value}");
            await Click("BackpackTransferAll");
            Accepted();
            await Click("TabletClose");
            Move(site);
            await Context("object:ground:" + step.TargetId);
            await Click("StoragePutAll");
            Accepted();
            await Click("TabletClose");
        }
        await Context("object:ground:" + step.TargetId);
        await Click("StorageBuildOpen");
        await Shot("construction");
        var card = Find<Label>("BuildGap_woodworking").GetParent();
        await Click(VisibleNodes<Button>(card).Single(b => b.Text == "Построить"));
        Accepted();
        await Click("TabletClose");
        Advance(() => View.Enterprises.Length > 0);
        await Context("card:" + View.Enterprises.Single().Id.Value);
        await Shot("enterprise");
    }
    private async Task Production(bool before)
    {
        await Click("WoodworkingWork");
        Accepted();
        Advance(() => View.Enterprises.Single().Workshops[0].WorkDone > 0);
        await Shot("running");
        await Click("WoodworkingStaff");
        var line = View.Enterprises.Single().Workshops[0];
        await Click("Workshop_wage-plus_" + line.Id);
        Accepted();
        await Shot("workers");
        await Click("WoodworkingNav_development");
        await Shot("expansion");
        await Click("WoodworkingNav_delivery");
        await Shot("delivery");
        await Click("WoodworkingNav_production");
        Advance(() => View.Enterprises.Single().Workshops[0].CompletedBatches >= View.Economy!.EnterpriseSupply!.StartBatches);
        long end = View.Tick + 10;
        Advance(() => View.Tick == end);
        await Shot("stopped");
        if (!before)
        {
            await Click("EnterpriseSupply");
            Check(Find<Button>("TradePublish").Disabled, "no shop, procurement unavailable");
            await Shot("supply");
            Find<SpinBox>("TradeBatches").Value=2;
            await Click("TradeFill");
            Check(Find<SpinBox>("TradeQuantity").Value==2*Session.Engine.Configuration().Recipes
                .Single(r=>r.Id==View.Enterprises.Single().RecipeId).Ingredients.Single().Quantity,"two-batch estimate");
            await Click("TradeRoute");
            await Shot("restock-route");
            await Click("WoodworkingNav_production");
            await Click("EnterpriseSell");
            await Shot("sell");
            await Click("TradeBack");
            await Click(VisibleNodes<Button>(Find<Control>("ProductionInfo")).First());
            UiNavigation.Reveal(VisibleNodes<Label>(Find<Control>("ProductionInfo")).Last());
            await Frames(4);
            await Shot("tips");
            await Click(VisibleNodes<Button>(Find<Control>("ProductionInfo")).First());
            UiNavigation.Reveal(Find<Button>("WoodworkingWork"));
            await Frames(3);
        }
        await SizeTo(800,360);
        await Shot("compact");
        await SizeTo(1100,720);
        await Click("EnterpriseTakeAll");
        Accepted();
        await Click("TabletClose");
        Move(View.ProductionContent!.Terminal);
        await Context("exchange");
        await Shot("exchange");
        if(before)return;
        await Click("CapitalGoods_plank");
        await Shot("sale");
        var sell=VisibleNodes<Button>(_game).FirstOrDefault(b=>b.Name.ToString().StartsWith("CapitalSellAll_",StringComparison.Ordinal)&&!b.Disabled);
        if(sell!=null)
        {
            await Click(sell);
            Accepted();
            long until=View.Tick+Session.Engine.Configuration().TradeWindowTicks+2;
            Advance(()=>View.Tick>=until);
        }
        await Click("ExchangePage5");
        await Shot("imports");
        await Click("ImportBuy_steel");
        Accepted();
        await Click("ImportTakeAll_steel");
        Accepted();
        await Click("TabletClose");
        if(sell==null)
        {
            await Context("provincial:sell");
            Accepted();
        }
        Check(Sales>0,"settled sale "+Sales);
    }
    private long Sales=>(long)typeof(PlayerView).GetProperty("GoodsSalesMinor")!.GetValue(View)!;
    private async Task OldShop()
    {
        Move(View.Fleet!.Dealer);
        await Shot("dealer");
        await Click("HudTablet");
        await Click("PlayerNav_fleet");
        await Click("CartCommand");
        Accepted();
        await Shot("fleet");
        await Click("TabletClose");
        var forest=FriendlyGuidance.GatherSite(View,"ru","wood")!;
        Move(new(forest.X,forest.Z));
        await Shot("forest");
        await Context("harvest:wood");
        Accepted();
        var plot=View.Plots.First(p=>p.IsShopSite&&p.OwnerId is null&&p.ReservedBy is null);
        Move(plot.Position);
        await Context("buy:"+plot.Id.Value);
        Accepted();
        await Shot("shop");
        Check(PlayContext.At(View,Session.Engine.Configuration(),"ru",true).Any(c=>c.Key=="build:shop"&&c.Enabled)
            && !ContextActions.Read(Session.Engine,Human,Session.Engine.Configuration(),"ru").Any(c=>c.Key=="build:shop"),
            "before: shop action omitted despite buildable site");
    }
    private async Task Trade()
    {
        Move(View.Fleet!.Dealer);
        await Shot("dealer");
        await Context("cart:buy");
        Accepted();
        Check(View.Handcart?.Attached==true, "handcart attached");
        await Click("HudTablet");
        await Click("PlayerNav_fleet");
        await Shot("fleet");
        await Click("TabletClose");
        var forest=FriendlyGuidance.GatherSite(View,"ru","wood")!;
        Move(new(forest.X,forest.Z));
        await Shot("forest");
        await Context("harvest:wood");
        Accepted();
        var bag=View.Participant.InventoryId;
        Check(View.Inventories.Single(i=>i.Id==bag).Stock.Any(s=>s.ItemId=="wood"&&s.Quantity>=10),"harvest in cart");
        var plot=View.Plots.First(p=>p.IsShopSite&&p.OwnerId is null&&p.ReservedBy is null);
        Move(plot.Position);
        await Context("buy:"+plot.Id.Value);
        Accepted();
        await Shot("shop");
        await Context("build:shop");
        Accepted();
        Check(View.TradingParticipants.Contains(Human),"trading access through shop");
        var site=View.Buildings.Single(b=>b.Kind==BuildingKind.Production);
        Move(site.Position);
        await Context("card:"+site.Id.Value);
        await Click("EnterpriseSupply");
        Find<SpinBox>("TradePrice").Value=0.65;
        Find<SpinBox>("TradeReserve").Value=100000;
        Check(Find<Button>("TradePublish").Disabled,"respect user's cash floor");
        Find<SpinBox>("TradeReserve").Value=0;
        await Shot("order");
        long old=View.AvailableCashMinor;
        await Click("TradePublish");
        Accepted();
        var order=View.BuyOffers!.Single(o=>o.Buyer==Human && o.Status=="Open");
        Check(order.UnitPriceMinor==65 && order.DestinationInventory==site.InputId &&
            old-View.AvailableCashMinor==65*order.Quantity,"delivery to input, visible budget held");
        await Shot("ordered");
        await Click("TradeBack");
        await Click("EnterpriseSell");
        await Click("TradePublish");
        Accepted();
        Check(View.Market!.Offers.Any(o=>o.Seller==Human && o.SourceInventory==site.OutputId),"lot reserved at physical output");
        await Shot("listed");
        await Click("TabletClose");
        await Click("HudTablet");
        await Click("PlayerNav_holdings");
        await Shot("holdings");
        if(!VisibleNodes<Button>(_game).Any(b=>b.Name=="PlayerNav_account"))await Click("PlayerGroup_more");
        await Click("PlayerNav_account");
        await Shot("account");
        await Click("PlayerNav_city");
        await Click("CityNav_labor");
        await Shot("labour");
        await Click("TabletClose");
    }
    private async Task Equipment()
    {
        Move(View.Fleet!.Dealer);
        var fleet=View.Fleet!;
        var listing=fleet.Stock.First(s=>fleet.Models.Single(m=>m.Id==s.ModelId).EquipmentTypeId=="extract_forest");
        await Shot("dealer");
        await Context("dealer:buy:"+listing.Id);
        Accepted();
        Advance(()=>View.Fleet!.Vehicles.Any(v=>v.Vehicle.Id==listing.Id));
        var vehicle=View.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==listing.Id);
        Move(vehicle.Position);
        await Context("vehicle:"+listing.Id);
        Accepted();
        Check(View.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==listing.Id).Vehicle.Driver==Human.Value,"boarded extractor");
        await Shot("boarded");
        var site=FriendlyGuidance.GatherSite(View,"ru","wood")!;
        Move(new(site.X,site.Z));
        Check(View.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==listing.Id).Position==View.Participant.Position,"drove to resource");
        await Context("resource:buy:wood");
        Accepted();
        await Context("machine:place:"+listing.Id);
        Accepted();
        Check(View.Equipment!.Any(e=>e.Id.Value==listing.Id&&e.Deployed==true),"extractor deployed on owned resource");
        await Shot("deployed");
        await Context("machine:start:"+listing.Id);
        Accepted();
        var machine=View.Equipment!.Single(e=>e.Id.Value==listing.Id);
        Check(machine.CompletedCycles>0 || View.Inventories.Single(i=>i.Id==machine.StorageId).OccupiedVolume>0,"physical extraction");
        await Context("object:equipment:"+listing.Id);
        await Shot("equipment");
    }
    // Только для дополнительной проверки маршрута. Обычный сценарий не вызывает эту ветвь.
    private async Task<(Cell Saw, Cell Warehouse)> PrepareFactories()
    {
        var live=Session.Engine.Configuration();
        var lots=live.Layout!.IndustrialLots.Take(2).ToArray();
        static Cell Anchor(IndustrialLot lot)=>IndustrialParcels.TryFrame(lot)!.Value.Anchor;
        var saw=Anchor(lots[0]);
        var warehouse=Anchor(lots[1]);
        var prepared=live with
        {
            Participants=live.Participants.Select(p=>p.Id==1?p with {CashMinor=1000000}:p).ToArray(),
            Plots=live.Plots!.Select(p=>lots.Any(l=>l.Cells.Contains(p.Position))?p with {OwnerId=1}:p).ToArray(),
            Buildings=[new(8,1,saw,"woodworking"),new(9,1,warehouse,"warehouse")]
        };
        var controllers=new List<IController>();
        Session.VisitControllers(controllers.Add);
        var test=new GameSession(new SimulationEngine(prepared));
        test.AttachControllers(controllers);
        void Set(string key,object value)=>typeof(Playfield).GetField(key,Flags)!.SetValue(_game,value);
        Set("_scenario",prepared);
        Set("_session",test);
        Set("_scheduler",new TickScheduler(test));
        test.SetPaused(true);
        Call("RebuildChrome");
        Call("Refresh");
        await Frames();
        Check(View.Buildings.Length==2,"prepared before tick one: 10000 coins, sawmill and warehouse, two owned lots");

        return (saw,warehouse);
    }

    private async Task PaidExpansion()
    {
        var (saw, warehouse) = await PrepareFactories();
        var input=View.Enterprises.Single().InputId;
        var output=View.Enterprises.Single().OutputId;
        var store=View.Buildings.Single(b=>b.Id.Value==9).InputId;
        var bag=View.Participant.InventoryId;
        // Первое голосование выполняет кнопка, в следующих турах работает обычный Step пробы.
        Session.SetPaused(false);
        while (!Session.Engine.WaitingForBallots && View.Tick<650) Session.Step();
        Session.SetPaused(true);
        Call("Refresh");
        await Frames();
        Check(Session.Engine.WaitingForBallots && View.Elections.Voting!.Awaiting.Contains(Human),"ballot ready");
        await Shot("ballot");
        var panel=Field<VotingPanel>("_votingPanel");
        var button=VisibleNodes<Button>(panel).First(b=>!b.Disabled && b.Text.StartsWith("Отдать голос"));
        long votingTick=View.Tick;
        await Click(button);
        Session.PumpVoting();
        Call("Refresh");
        await Frames();
        Check(Session.CommandTape.Any(c=>c.Command.ActorId==Human && c.Command.Action.Kind==ActionKind.SetVoteChoice)
            && View.Tick==votingTick && (View.Elections.Voting is null || !View.Elections.Voting.Awaiting.Contains(Human)),
            "ballot accepted at frozen tick "+votingTick);
        await Shot("voted");
        Move(View.Fleet!.Dealer);
        Accepted(Session.Send(Human,new(ActionKind.BuyHandcart)));
        Walk(saw);
        Accepted(Session.Send(Human,new(ActionKind.SetProductionEnabled, Enterprise:View.Enterprises.Single().Id, Enabled:true)));
        // Во время выгрузки машина может временно занять вход терминала.
        void Walk(Cell cell)
        {
            for(int i=0; i<20 && View.Participant.Position!=cell; i++)
            {
                string id=Session.Send(Human,PlayerDesk.Move(cell.X,cell.Z));
                Advance(()=>Session.Engine.Result(id)!=null && !View.Participant.Busy);
                var result=Session.Engine.Result(id)!;
                if(result.Status==ResultStatus.Accepted) break;
                Check(result.ReasonCode=="NoPath", "busy route "+result.ReasonCode);
                long next=View.Tick+12;
                Advance(()=>View.Tick>=next);
            }
            Check(View.Participant.Position==cell,"reached "+cell);
        }
        long Quantity(InventoryId i,string item)=>View.Inventories.Single(x=>x.Id==i).Stock.Where(t=>t.ItemId==item).Sum(t=>t.Quantity-t.Reserved);
        long XP()=>View.Development!.Experience.Single(x=>x.Industry=="woodworking").Total;
        long target=View.Development!.Rules.ExpansionThreshold("woodworking",2);
        void Carry(InventoryId src, InventoryId dst,string item,long count)
        {
            Accepted(Session.Send(Human,PlayerDesk.Transfer(src.Value,dst.Value,item,count)));
        }
        int loop=0;
        while(XP()<target && loop++<75)
        {
            Walk(saw);
            if(Quantity(output,"plank")>=96)
            {
                for(int i=0;i<3;i++)
                {
                    Carry(output,bag,"plank",24);
                    Walk(warehouse);
                    Carry(bag,store,"plank",24);
                    Walk(saw);
                }
            }
            var forest=FriendlyGuidance.GatherSite(View,"ru","wood")!;
            Cell at=new(forest.X,forest.Z);
            Walk(at);
            var tree=View.Resources.Single(r=>r.Position==at && r.ItemId=="wood");
            long amount=Math.Min(24,tree.Stock-tree.Reserved);
            if(amount<1) continue;
            Accepted(Session.Send(Human,new(ActionKind.Harvest,ItemId:"wood",Quantity:amount)));
            Walk(saw);
            Carry(bag,input,"wood",amount);
            GD.Print("step ",View.Tick," XP ",XP(),"/",target, " In ",Quantity(input,"wood"), " out ",Quantity(output,"plank"));
        }
        Check(XP()>=target,"earned XP "+XP());
        while(Quantity(input,"plank")<30)
        {
            long take=Math.Min(24,30-Quantity(input,"plank"));
            long left=Quantity(output,"plank");
            if(left>=take)Carry(output,bag,"plank",take);
            else {Walk(warehouse);Carry(store,bag,"plank",take);Walk(saw);}
            Carry(bag,input,"plank",take);
        }
        Walk(View.ProductionContent!.Terminal);
        Accepted(Session.Send(Human,new(ActionKind.BuyImport,ItemId:"steel",Quantity:28)));
        for(int i=0;i<3;i++)
        {
            Walk(View.ProductionContent!.Terminal);
            long q=i<2?12:4;
            Carry(View.ProductionContent!.Pickup!.Value,bag,"steel",q);
            Walk(saw);
            Carry(bag,input,"steel",q);
        }
        await Context("card:8");
        await Click("WoodworkingNav_development");
        await Shot("before-expansion");
        if(View.Enterprises.Single().Enabled)
        {
           await Click("Development_prepare");
           Accepted();
           Advance(()=>!View.Enterprises.Single().Enabled);
        }
        GD.Print("Development ",Find<Label>("DevelopmentStatus").Text);
        long cash=View.CashMinor;
        Check(Quantity(input,"plank")==30 && Quantity(input,"steel")==28, "materials on site");
        await Shot("ready-expansion");
        await Click("Development_expand");
        Accepted();
        Check(View.CashMinor==cash-40000,"paid level 2 cost "+(cash-View.CashMinor));
        Check(Quantity(input,"plank")==0 && Quantity(input,"steel")==0,"construction materials consumed");
        Advance(()=>View.Enterprises.Single().Level==2);
        Check(View.Enterprises.Single().Level==2,"upgrade complete at t"+View.Tick);
        await Shot("upgraded");
    }

    private async Task Logistics()
    {
        var (saw, warehouse) = await PrepareFactories();
        var forest=FriendlyGuidance.GatherSite(View,"ru","wood")!;
        Move(new(forest.X,forest.Z));
        Accepted(Session.Send(Human,new(ActionKind.Harvest,ItemId:"wood",Quantity:8)));
        Move(warehouse);
        var store=View.Buildings.Single(b=>b.Id.Value==9).InputId;
        Accepted(Session.Send(Human,PlayerDesk.Transfer(View.Participant.InventoryId.Value,store.Value,"wood",8)));
        Move(View.Fleet!.Dealer);
        var car=View.Fleet!.Stock.First(s=>s.ModelId=="sputnik20");
        await Context("dealer:buy:"+car.Id);
        Accepted();
        Advance(()=>View.Fleet!.Vehicles.Any(v=>v.Vehicle.Id==car.Id));
        Move(View.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==car.Id).Position);
        await Context("vehicle:"+car.Id);
        Accepted();
        Move(saw);
        await Context("vehicle:"+car.Id);
        Accepted();
        await Click("HudTablet");
        await Click("PlayerNav_fleet");
        await Click(VisibleNodes<Button>(_game).Single(b=>b.Text.StartsWith("Настройки и оснащение",StringComparison.Ordinal)));
        await Shot("truck");
        await Click("FleetAssign_"+car.Id+"_8");
        Accepted();
        await Click("TabletClose");
        await Context("card:8");
        await SizeTo(800,360);
        await Shot("compact");
        await SizeTo(1100,720);
        await Click("WoodworkingNav_development");
        long xp=View.Development!.Rules.ExpansionThreshold("woodworking",2);
        Check(Find<Label>("DevelopmentStatus").Text.Contains(xp+" XP"),"profile expansion threshold "+xp);
        await Shot("expansion");
        await Click("Development_prepare");
        Accepted();
        Check(View.Development!.Preparing.Contains(8),"expansion preparation");
        await Shot("preparing");
        await Click("Development_prepare");
        Accepted();
        Check(!View.Development!.Preparing.Contains(8),"cancel expansion preparation");
        await Click("WoodworkingNav_production");
        await Click("EnterpriseSupply");
        await Click("TradeRoute");
        await Shot("ready");
        await Click("RouteApply");
        Accepted();
        var input=View.Buildings.Single(b=>b.Id.Value==8).InputId;
        Check(View.Logistics.Single().Queue.Any(j=>j.Enabled&&j.Source==store&&j.Destination==input&&j.ItemId=="wood"),
            "correct source, destination and item");
        await Shot("enabled");
        long wait=View.Tick+45;
        Advance(()=>View.Tick>=wait);
        await Shot("departure");
        // Пешеход находится у выезда. Освободить клетку, чтобы машина могла проехать.
        Move(View.ProductionContent!.Terminal);
        Advance(()=>
        {
            if(View.Tick%50==0)
                GD.Print("transport ",View.Tick," ",View.Logistics.Single().ReasonCode," ",
                    View.Roads?.OwnTraffic.FirstOrDefault(t=>t.VehicleId==car.Id)?.Reason);
            return View.Inventories.Single(i=>i.Id==input).Stock.Any(s=>s.ItemId=="wood"&&s.Quantity>=8);
        });
        Check(View.Inventories.Single(i=>i.Id==store).OccupiedVolume==0,"automated transport delivered all eight wood");
        Move(saw);
        if(VisibleNodes<Button>(_game).Any(b=>b.Name=="JoinProvincialProgram"))
            await Click(VisibleNodes<Button>(Find<Control>("ProvincialProgram")).Single(b=>b.Text=="Закрыть"));
        await Context("card:8");
        await Shot("delivered");
        await Click("WoodworkingNav_delivery");
        await Click("RouteStop");
        Accepted();
        Check(!View.Logistics.Single().Queue.Any(j=>j.Enabled&&j.Source==store),"route disabled");
        Session.Engine.ValidateInvariants();
    }
    private async Task Resume()
    {
        var before=Session.Engine.ComputeStateHash();
        var income=Sales;
        await Click("HudMenu");
        await Click("SaveCurrentWorld");
        await Shot("pause");
        await Click("PauseMainMenu");
        await Shot("saved");
        await Click("ContinueGame");
        Check(Session.Engine.ComputeStateHash()==before && Sales==income, "checkpoint hash and sales match");
        await Shot("restored");
    }
    public override async void _Ready()
    {
        var args = OS.GetCmdlineUserArgs();
        _output = args[Array.IndexOf(args, "--output") + 1];
        bool before = args.Contains("before")||args.Contains("screens");
        Directory.CreateDirectory(_output);
        try
        {
            // Пропускаем только промежуточную отрисовку software GL. Ввод проходит через обычную сцену.
            RenderingServer.RenderLoopEnabled=false;
            MouseFilter = MouseFilterEnum.Ignore;
            bool logistics=args.Contains("logistics"), expansion=args.Contains("expansion");
            await Start(before,logistics||expansion);
            bool equipment=args.Contains("equipment"), oldScreens=before&&args.Contains("screens");
            if(expansion)await PaidExpansion();
            else if(logistics)await Logistics();
            else if(equipment)await Equipment();
            else if(oldScreens)
            {
                Move(View.ProductionContent!.Terminal);
                await Context("exchange");
                await Click(VisibleNodes<Button>(Find<Control>("ExchangeMore")).First());
                await Click("ExchangePage5");
                await Shot("imports");
                await Click("TabletClose");
                await OldShop();
            }
            else
            {
                await Build(before);
                await Production(before);
                if(!before)await Trade();
            }
            var npc=Session.CommandTape.Where(c=>c.Command.ActorId!=Human).GroupBy(c=>c.Command.ActorId)
                .OrderBy(g=>g.Key.Value).Select(g=>new { actor=g.Key.Value,commands=g.Count(),
                    kinds=g.GroupBy(c=>c.Command.Action.Kind.ToString()).ToDictionary(k=>k.Key,k=>k.Count()) }).ToArray();
            Check(npc.Length==3,"three active NPCs in ordinary session");
            if(!before&&!equipment&&!logistics&&!expansion) await Resume();
            File.WriteAllText(Path.Combine(_output,"native.json"),JsonSerializer.Serialize(new
                { status="succeeded", ticks=View.Tick, hash=Session.Engine.ComputeStateHash(),npc,checks=_checks,pressed=_pressed }));
            _game.QueueFree();
            _game=null!;
            await Frames(5);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await Frames(3);
            GD.Print("E54 orphan nodes ",Node.GetOrphanNodeIds().Count);
            Node.PrintOrphanNodes();
            GetTree().Quit();
        }
        catch (Exception ex)
        {
            await Shot("failed");
            GD.PushError(ex.ToString());
            File.WriteAllText(Path.Combine(_output,"native.json"),JsonSerializer.Serialize(new {status="failed",error=ex.ToString()}));
            GetTree().Quit(1);
        }
    }
}
