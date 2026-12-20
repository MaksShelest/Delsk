using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed class FreeTradeTests
{
    internal static ScenarioDefinition City(int choice=7)
    {
        var profile = EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile(),choice);
        var d = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(3,Seed:42,StartingIndustry:"food"),vnextBalance:MapDesignTests.Balance()).Scenario;
        var lot = d.Layout!.IndustrialLots[8];
        var home = IndustrialParcels.TryFrame(lot)!.Value.Anchor;
        return d with
        {
            Elections = d.Elections! with { PauseForBallots = false },
            Participants = [..d.Participants.Select((p,n) => p with { CashMinor = n==3 ? 0 : 500000, Position = new(100+n,6) })],
            Plots = [..d.Plots!.Select(p => lot.Cells.Contains(p.Position) ? p with { OwnerId = 1 } : p)],
            Buildings = [..d.Buildings!,new(8,1,home,"machinery",Enabled:true)]
        };
    }

    [Fact]
    public async Task PublishedRecoveryIsTheCapturedTickAndFailureKeepsThePreviousFile()
    {
        var dir=Directory.CreateTempSubdirectory();
        try
        {
            var path=Path.Combine(dir.FullName,"world.save");
            var s=new GameSession(new(City(9)));
            var hash=s.Engine.ComputeStateHash();
            var first=CheckpointStore.SaveRecoveryAsync(s,path);
            s.AdvanceTo(12);
            Assert.True(await first>0);
            var saved=CheckpointStore.Load(path).Session;
            Assert.Equal(hash,saved.Engine.ComputeStateHash());
            saved.AdvanceTo(12);
            Assert.Equal(s.Engine.ComputeStateHash(),saved.Engine.ComputeStateHash());
            await CheckpointStore.SaveRecoveryAsync(s,path);
            Assert.Equal(hash,CheckpointStore.Load(path+".bak").Session.Engine.ComputeStateHash());
            await Assert.ThrowsAnyAsync<IOException>(()=>CheckpointStore.SaveRecoveryAsync(s,Path.Combine(path,"invalid")));
            Assert.Equal(s.Engine.ComputeStateHash(),CheckpointStore.Load(path).Session.Engine.ComputeStateHash());
        }
        finally {dir.Delete(true);}
    }

    internal static GameSession Resume(GameSession s)
    {
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        return copy;
    }

    internal static void Capture(GameSession s,string name)
    {
        if (Environment.GetEnvironmentVariable("DELSK_TRADE_OUTPUT") is {} path)
            File.WriteAllText(Path.Combine(path,name+".save"),CheckpointStore.Encode(s));
    }

    internal static GameAction Sale(BuildingView b,string item="steel",long price=200)=>
        new(ActionKind.SetShelf,Building:b.Id,ItemId:item,UnitPriceMinor:price,Enabled:true);
    internal static GameAction Buy(BuildingView b,long amount,string item="steel",long price=200)=>
        new(ActionKind.BuyGoods,Building:b.Id,ItemId:item,Quantity:amount,UnitPriceMinor:price);

    internal static BuildingView Stock(GameSession s,long actor,string item,long quantity)
    {
        var shop = Assert.Single(s.Engine.Observe(new(actor)).OwnBuildings,b=>b.Kind==BuildingKind.Shop);
        Assert.Equal(1,shop.Level);
        Assert.Equal(50,Inventory(s,shop.InputId).Capacity);
        Step(s,new(ActionKind.BuyImport,ItemId:item,Quantity:quantity),actor);
        var terminal = s.Engine.ProductionContentOf(new(actor))!;
        var bag = Carrier(s,actor);
        while (quantity > 0)
        {
            long q = Math.Min(quantity,Inventory(s,bag).Capacity/s.Engine.Configuration().Items.Single(x=>x.Id==item).UnitVolume);
            Move(s,terminal.Terminal,actor);
            Step(s,PlayerDesk.Transfer(terminal.Pickup!.Value.Value,bag.Value,item,q),actor);
            Idle(s,actor);
            Put(s,shop.InputId,item,q,actor);
            quantity -= q;
        }
        Move(s,new(100+(int)actor,6),actor);
        Step(s,Sale(shop,item),actor);
        return shop;
    }

    [Fact]
    public void DealerOpensOneCatalogWithoutOfferingDirectPurchasesOnTheStreet()
    {
        var d=City();
        var s=new GameSession(new(d));
        var fleet=s.Engine.FleetOf(new(1))!;
        ContextChoice[] Here()=>ContextActions.Read(s.Engine,new(1),d,"ru");
        Assert.True(s.Engine.AccessFor(new(1),new(ActionKind.BuyVehicle,VehicleId:fleet.Stock.First().Id)).Allowed);
        Assert.DoesNotContain(Here(),c=>c.Key=="dealership"||c.Command?.Kind is ActionKind.BuyVehicle or ActionKind.BuyHandcart);
        Move(s,fleet.Dealer);
        Assert.Single(Here(),c=>c.Key=="dealership" && c.Command==null);
        Assert.DoesNotContain(Here(),c=>c.Command?.Kind is ActionKind.BuyVehicle or ActionKind.BuyHandcart);
        var view=PlayerDesk.Read(s.Engine,new(1));
        var tablet=new TabletState();
        Assert.True(tablet.OpenMarket(view,d));
        var other=Stock(s,2,"steel",1);
        Move(s,other.Position);
        Assert.Single(Here(),c=>c.Key=="market:"+other.Id.Value && c.Command==null);
        Assert.True(tablet.OpenMarket(PlayerDesk.Read(s.Engine,new(1)),d,other.Id.Value));
        Step(s,Buy(other,1));
        Assert.Equal(1,Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Remaining);
        Assert.Equal(200,s.Engine.ShopTurnoverMinor);
    }

    [Fact]
    public void FivePhysicalTrucksCollectSeparateLoadsAtOneCounter()
    {
        var d=City();
        var lots=d.Layout!.IndustrialLots.Take(4).ToArray();
        var plant=d.Buildings!.Single(b=>b.Id==8);
        var s=new GameSession(new(d with
        {
            Population=32,
            Labor=d.Labor! with { StepTicks=1, MobilityNumerator=1, MobilityDenominator=1 },
            Economy=d.Economy! with {Fleet=d.Economy!.Fleet! with { SupplyTicks=45 }},
            Plots=[..d.Plots!.Select(p=>lots.Any(l=>l.Cells.Contains(p.Position))?p with {OwnerId=1}:p)],
            Buildings=[..d.Buildings!,..lots.Select((l,i)=>plant with {Id=i+9,Position=IndustrialParcels.TryFrame(l)!.Value.Anchor})]
        }));
        var stall=Stock(s,2,"steel",5);
        Step(s,Buy(stall,5));
        long counter=Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Inventory;
        var routes=new List<GameAction>();
        Cell[] starts=[new(112,8),new(110,9),new(109,4),new(107,8),new(110,4)];
        for(int i=0;i<5;i++)
        {
            bool Truck(DealerVehicle v)=>v.ModelId is "sputnik20" or "muravey70" or "eger70" or "vector200";
            for(int j=0;j<4 && !s.Engine.FleetOf(new(1))!.Stock.Any(Truck);j++)
                s.AdvanceTo(s.Engine.InspectFleet()!.NextSupplyTick);
            var model=s.Engine.FleetOf(new(1))!.Stock.First(Truck).ModelId;
            var truck=FleetE1Tests.Buy(s,model);
            FleetE1Tests.Board(s,truck);
            Move(s,starts[i]);
            Step(s,new(ActionKind.LeaveVehicle));
            Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8+i),VehicleId:truck.Id));
            long dest=s.Engine.Observe(new(1)).OwnEnterprises.Single(e=>e.Id.Value==8+i).InputId.Value;
            routes.Add(new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:new("Выдача "+i,
                [new([new(counter,"steel",true,1)]),new([new(dest,"steel",false)])],false)));
        }
        Move(s,new(99,6));
        var commands=routes.Select(a=>s.Send(new(1),a)).ToArray();
        s.Step();
        Assert.All(commands,id=>Assert.Equal(ResultStatus.Accepted,s.Engine.Result(id)!.Status));
        GameSession? saved=null;
        for(int i=0;i<500 && s.Engine.RetailOf(new(1))!.Routes.Length>0;i++)
        {
            var runs=s.Engine.RetailOf(new(1))!.Routes;
            if(saved==null && runs.Count(r=>r.Stop==0 && r.Queued>0)==5)
            {
                Assert.Equal([1,2,3,4,5],runs.Select(r=>r.Place).Order());
                saved=Resume(s);
                Capture(s,"queue-five");
            }
            s.Step();
        }
        Assert.NotNull(saved);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Routes);
        saved.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),saved.Engine.ComputeStateHash());
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(5,s.Engine.EventsSince(0).Where(x=>x.Type=="RouteUnloaded").Sum(x=>x.Quantity));
    }

    [Fact]
    public void TruckIsPersonalUntilConfiguredAndCanExportWithoutTheOwner()
    {
        var d=City(9);
        d=d with {Buildings=[..d.Buildings!.Select(b=>b.Id==8?b with {TypeId="woodworking"}:b)]};
        var s=new GameSession(new(d));
        EnterpriseView Line()=>s.Engine.Observe(new(1)).OwnEnterprises.Single();
        Industry17Tests.Import(s,Line().InputId,"wood",10);
        Industry17Tests.Import(s,Line().InputId,"wood",6);
        var truck=FleetE1Tests.Buy(s,"sputnik20");
        var id=truck.Id;
        Assert.Empty(s.Engine.RetailOf(new(1))!.Routes);
        Assert.DoesNotContain(s.Engine.Inspect().EmploymentGroups,g=>g.Role==EmploymentRole.Logistics);
        Move(s,Inventory(s,truck.CargoInventory).Position);
        Assert.Contains(ContextActions.Read(s.Engine,new(1),d,"ru"),c=>c.Key=="truck:"+id);
        Capture(s,"personal");
        FleetE1Tests.Board(s,truck);
        Step(s,new(ActionKind.LeaveVehicle,VehicleId:id));
        Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:id));
        Move(s,new(99,6));
        var job=s.Engine.Inspect().Logistics.Single();
        var group=s.Engine.Inspect().EmploymentGroups.Single(g=>g.Id==job.GroupId);
        Step(s,new(ActionKind.SetWage,Group:group.Id,WageMinor:0));
        var output=Line().OutputId;
        var shop=s.Engine.Observe(new(1)).OwnBuildings.First(b=>b.Kind==BuildingKind.Shop);
        GameAction Route(long target)=>new(ActionKind.SetItinerary,VehicleId:id,
            Route:new("Сбыт",[new([new(output.Value,"plank",true)]),
                new([new(target,"plank",false)])],Dispatch:new(40,5)));
        Step(s,Route(shop.InputId.Value),accepted:false);
        Step(s,Route(0));
        s.AdvanceTo(s.Engine.Tick+20);
        Assert.Equal("NoDriver",s.Engine.ActiveRoute(id)!.State);
        Assert.DoesNotContain(s.Engine.EventsSince(0),x=>x.Type=="RouteWages");
        Step(s,new(ActionKind.SetWage,Group:group.Id,WageMinor:group.WageMinor));
        bool reserved=false;
        for(int i=0;i<650&&s.Engine.ActiveRoute(id)!.Cycles==0;i++)
        {
            s.Step();
            if(s.Engine.ActiveRoute(id)!.State!="SalePending"||reserved)continue;
            reserved=true;
            Resume(s);
            Assert.NotEqual(s.Engine.ProductionContentOf(new(1))!.Terminal,s.Engine.Observe(new(1)).Participant.Position);
        }
        Assert.True(reserved,s.Engine.ActiveRoute(id)!.State+" "+Line().ReasonCode);
        Assert.True(s.Engine.ActiveRoute(id)!.DeliveredVolume>0);
        Assert.Contains(s.Engine.EventsSince(0),x=>x.Type=="RouteSold"&&x.Quantity>0);
        Step(s,new(ActionKind.SetItinerary,VehicleId:id,Repeat:true));
        FleetE1Tests.Board(s,truck);
        Resume(s);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    public void AutomaticExtractorDeliversToLineAndBackhaulsOutputToLevelTwoShop(int version)
    {
        var d=City(version);
        d=d with { Buildings=[..d.Buildings!.Select(b=>b.Id==8?b with {TypeId="woodworking"}:b)] };
        var s=new GameSession(new(d));
        var site=new Cell(8,12);
        var shop=s.Engine.Observe(new(1)).OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop);
        Step(s,new(ActionKind.BuyResource,Target:site,ItemId:"wood"));
        var extractor=EquipmentClassesI6C22Tests.Buy(s,"wood");
        FleetE1Tests.Board(s,extractor);
        Move(s,site);
        Step(s,new(ActionKind.PlaceEquipment,Equipment:new(extractor.Id),ItemId:"wood"));
        Step(s,new(ActionKind.SetEquipmentMode,Equipment:new(extractor.Id),Mode:EquipmentMode.Automatic));
        var bin=Assert.Single(s.Engine.Observe(new(1)).OwnEquipment).StorageId;
        for(int i=0;i<200 && Fixtures.Count(s,bin,"wood")<4;i++)s.Step();
        Move(s,site);
        Step(s,PlayerDesk.Transfer(bin.Value,Carrier(s).Value,"wood",4));
        Idle(s);
        if(version==9)
        {
            var stage=new InventoryId(s.Engine.Conditions(new(1)).Single(v=>v.Kind=="shop").Inventory);
            Put(s,stage,"wood",4);
            Industry17Tests.Import(s,stage,"wood",6);
        }
        else Put(s,shop.InputId,"wood",4);
        Step(s,new(ActionKind.UpgradeBuilding,Building:shop.Id));
        Step(s,Sale(shop,"plank",210) with {StockTarget=new(12,4)});
        var truck=FleetE1Tests.Buy(s,"sputnik20");
        Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck.Id));
        Move(s,new(99,6));
        var plant=Assert.Single(s.Engine.Observe(new(1)).OwnEnterprises);
        var route=new Itinerary("Лес — цех — прилавок",[
            new([new(bin.Value,"wood",true)]),
            new([new(plant.InputId.Value,"wood",false),new(plant.OutputId.Value,"plank",true,0,true)]),
            new([new(shop.InputId.Value,"plank",false)])],true,LoadSplit.Demand);
        if(version==9)
        {
            Assert.Null(s.Engine.ActiveRoute(truck.Id));
            route=route with {Dispatch=new(40,25,5)};
        }
        Step(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:route));
        if(version==9)
        {
            Step(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Enabled:false));
            var paused=Resume(s).Engine.ActiveRoute(truck.Id)!;
            Assert.True(paused.Paused);
            Assert.Equal(0,paused.Cycles);
            Step(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Enabled:true));
        }
        for(int i=0;i<1100 && Fixtures.Count(s,shop.InputId,"plank")==0;i++)s.Step();
        var run=s.Engine.ActiveRoute(truck.Id)!;
        Assert.True(Fixtures.Count(s,shop.InputId,"plank")>0,
            $"{run.State} {run.Stop} cycles {run.Cycles}, wood {Fixtures.Count(s,bin,"wood")}, line {Fixtures.Count(s,plant.InputId,"wood")}, output {Fixtures.Count(s,plant.OutputId,"plank")}");
        Assert.True(run.Cycles>0);
        Assert.True(run.Plan.Repeat);
        if(version==9)
        {
            Capture(s,"auto");
            for(int i=0;i<700&&s.Engine.ActiveRoute(truck.Id)!.Cycles<2;i++)s.Step();
            var active=s.Engine.ActiveRoute(truck.Id)!;
            Assert.True(active.Cycles>=2,$"{active.State} · {active.Stop}");
            Assert.True(active.TotalPay>0&&active.DeliveredVolume>0);
            Assert.Single(s.Engine.EventsSince(0),x=>x.Type=="RouteConfigured");
            var copy=Resume(s);
            copy.AdvanceTo(s.Engine.Tick+50);
            var replay=Resume(s);
            replay.AdvanceTo(copy.Engine.Tick);
            Assert.Equal(replay.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
            Step(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Repeat:true));
            Assert.Null(s.Engine.ActiveRoute(truck.Id));
        }
        Assert.Contains(s.Engine.EventsSince(0),e=>e.Type=="ShelfReplenished" && e.ItemId=="plank");
        Resume(s);
    }

    [Theory]
    [InlineData(7)]
    [InlineData(9)]
    public void TwoVehiclesShareOneCounterWithSaveAndSafeDeparture(int version)
    {
        var d=City(version);
        var lot=d.Layout!.IndustrialLots[9];
        var home=IndustrialParcels.TryFrame(lot)!.Value.Anchor;
        var s=new GameSession(new(d with
        {
            Plots=[..d.Plots!.Select(p=>lot.Cells.Contains(p.Position)?p with {OwnerId=1}:p)],
            Buildings=[..d.Buildings!,new(9,1,home,"machinery",Enabled:true)]
        }));
        var stall=Stock(s,2,"steel",6);
        Step(s,Buy(stall,6));
        long counter=Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Inventory;
        var chosen=s.Engine.FleetOf(new(1))!.Stock.Where(row=>row.ModelId is "sputnik20" or "muravey70" or "eger70" or "vector200").Take(2).ToArray();
        Assert.Equal(2,chosen.Length);
        var routes=new List<GameAction>();
        for(int i=0;i<2;i++)
        {
            var id=chosen[i].Id;
            Step(s,new(ActionKind.BuyVehicle,VehicleId:id));
            s.AdvanceTo(s.Engine.Tick+6);
            Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8+i),VehicleId:id));
            long dest=s.Engine.Observe(new(1)).OwnEnterprises.Single(e=>e.Id.Value==8+i).InputId.Value;
            routes.Add(new(ActionKind.SetItinerary,VehicleId:id,Route:new("Выдача "+i,
                [new([new(counter,"steel",true,3)]),new([new(dest,"steel",false)])],false)));
        }
        Move(s,new(99,6));
        foreach(var a in routes)Step(s,a);
        GameSession? saved=null;
        for(int i=0;i<400 && s.Engine.RetailOf(new(1))!.Routes.Length>0;i++)
        {
            if(saved==null && s.Engine.RetailOf(new(1))!.Routes.Any(r=>r.State=="Queue"))
            {
                saved=Resume(s);
                Capture(s,"queue");
            }
            s.Step();
        }
        Assert.Empty(s.Engine.RetailOf(new(1))!.Routes.Select(r=>(r.Vehicle,r.Stop,r.State,r.Place)));
        Assert.NotNull(saved);
        saved.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),saved.Engine.ComputeStateHash());
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(6,s.Engine.EventsSince(0).Where(x=>x.Type=="RouteUnloaded").Sum(x=>x.Quantity));
    }

    [Fact]
    public void ShopUpgradeKeepsPaidGoodsAndBoundsAutomaticPrices()
    {
        var d = Definition(true);
        var shopType = City().BuildingTypes!.Single(b => b.Kind == BuildingKind.Shop);
        var s = new GameSession(new(d with {
            Economy = d.Economy! with { FreeTrade=true },
            BuildingTypes = [.. d.BuildingTypes!.Select(b => b.Kind == BuildingKind.Shop ? shopType : b)]
        }));
        var shop = Assert.Single(s.Engine.Observe(new(2)).OwnBuildings,b=>b.Kind==BuildingKind.Shop);
        Harvest(s,"wood",20,2);
        Put(s,shop.InputId,"wood",20,2);
        Step(s,Sale(shop,"wood"),2);
        Step(s,Buy(shop,12,"wood"));
        Step(s,Buy(shop,1,"wood"),accepted:false);
        Move(s,shop.Position);
        Step(s,Buy(shop,1,"wood") with {Enabled=true});
        Assert.Equal(1,Fixtures.Count(s,Carrier(s),"wood"));
        Step(s,Sale(shop,"wood") with {StockTarget=new(20,5)},2,false);
        Step(s,new(ActionKind.UpgradeBuilding,Building:shop.Id),2);
        Assert.Equal(150,Inventory(s,shop.InputId).Capacity);
        Step(s,Sale(shop,"wood") with {StockTarget=new(20,5)},2);
        Step(s,Sale(shop,"grain") with {Pricing=new(150,201)},2,false);
        Harvest(s,"plank",20,2);
        Put(s,shop.InputId,"plank",20,2);
        Step(s,new(ActionKind.UpgradeBuilding,Building:shop.Id),2);
        Assert.Equal(400,Inventory(s,shop.InputId).Capacity);
        Step(s,Sale(shop,"grain") with {Pricing=new(150,201)},2);
        s.AdvanceTo(s.Engine.Tick+240);
        Assert.Equal(201,Assert.Single(s.Engine.RetailOf(new(1))!.Offers,x=>x.Shelf.Item=="grain").Shelf.Price);
        Harvest(s,"concrete",4,2);
        Put(s,shop.InputId,"concrete",4,2);
        Step(s,new(ActionKind.UpgradeBuilding,Building:shop.Id),2);
        s=Resume(s);
        Assert.Equal(1000,Inventory(s,shop.InputId).Capacity);
        Assert.Equal(12,Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Remaining);
        Assert.Equal(2600,s.Engine.ShopTurnoverMinor);
        Assert.Equal(5,TradeRules.Slots(4));
        Assert.Equal(400,TradeRules.Pickup(4));
    }

    [Fact]
    public void SharesProtectLaterStopsAndSmallUrgentTripsNeedPositiveMargin()
    {
        FreightStop later = new([new(1,"wire",true)],30);
        Assert.Equal(50,Itinerary.Space(LoadSplit.Equal,100,100,[later],1));
        Assert.Equal(70,Itinerary.Space(LoadSplit.Manual,100,100,[later],1));
        Assert.Equal(80,Itinerary.Space(LoadSplit.Manual,100,80,[],1));
        Assert.Equal(25,Itinerary.Space(LoadSplit.Equal,100,100,[later],2));
        Assert.False(Agents.Algorithmic.AlgorithmicController.WorthTrip(10,100,50,20,10,1,false));
        Assert.True(Agents.Algorithmic.AlgorithmicController.WorthTrip(10,100,50,20,10,1,true));
        Assert.False(Agents.Algorithmic.AlgorithmicController.WorthTrip(10,100,19,20,10,1,true));
    }

    [Fact]
    public void PaidCargoSurvivesPauseAndCancellationWithoutPayingAgain()
    {
        var s = new GameSession(new(City()));
        var stall = Stock(s,2,"steel",4);
        Step(s,Buy(stall,4));
        var truck = FleetE1Tests.Buy(s,"sputnik20");
        Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck.Id));
        Move(s,new(99,6));
        long source = Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Inventory;
        long dest = s.Engine.Observe(new(1)).OwnEnterprises.Single().InputId.Value;
        FreightStop load = new([new(source,"steel",true)]);
        FreightStop unload = new([new(dest,"steel",false)]);
        var plan = new Itinerary("Выдача",[load,unload],false);
        var command = new GameAction(ActionKind.SetItinerary,VehicleId:truck.Id);
        Step(s,command with { Route=plan with { Stops=[load,unload,unload] } },accepted:false);
        Step(s,command with { Route=plan });
        for(int i=0;i<500 && s.Engine.ActiveRoute(truck.Id)?.Stop==0;i++) s.Step();
        Assert.Equal(4,Fixtures.Count(s,truck.CargoInventory,"steel"));
        Step(s,command with {Enabled=false});
        s=Resume(s);
        Assert.True(s.Engine.ActiveRoute(truck.Id)!.Paused);
        Step(s,command with {Repeat=true});
        Assert.Null(s.Engine.ActiveRoute(truck.Id));
        Assert.Equal(4,Fixtures.Count(s,truck.CargoInventory,"steel"));
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(800,s.Engine.ShopTurnoverMinor);
        Resume(s);
    }

    [Fact]
    public void RemotePaymentSurvivesClosurePartialCollectionAndSave()
    {
        var s = new GameSession(new(City()));
        var stall = Stock(s,2,"steel",7);
        Step(s,Sale(stall,"wire"),2,false);
        Step(s,Buy(stall,1),4,false);
        Step(s,Buy(stall,7),1,false);
        Step(s,Buy(stall,1,price:199),1,false);
        var before = s.Engine.Observe(new(1)).Account.BalanceMinor;
        Step(s,Buy(stall,6));
        Assert.Equal(before-1200,s.Engine.Observe(new(1)).Account.BalanceMinor);
        Assert.Equal(1,Fixtures.Count(s,stall.InputId,"steel"));
        Assert.Equal(0,Fixtures.Count(s,Carrier(s),"steel"));
        s = Resume(s);
        Step(s,Sale(stall,price:500) with { Enabled=false },2);
        var r = Assert.Single(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(stall.Position,r.Position);
        Step(s,PlayerDesk.Transfer(r.Inventory,Carrier(s,2).Value,"steel",1),2,false);
        Move(s,stall.Position);
        Step(s,PlayerDesk.Transfer(r.Inventory,Carrier(s).Value,"steel",2));
        Idle(s);
        s = Resume(s);
        Assert.Equal(4,Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Remaining);
        Assert.Equal(before-1200,s.Engine.Observe(new(1)).Account.BalanceMinor);
        Assert.Equal(1200,s.Engine.ShopTurnoverMinor);
        Assert.Equal(200,s.Engine.LocalPrices().Single(x=>x.ItemId=="steel").Recent.MeanMinor);
        Step(s,new(ActionKind.CreateBuyOffer,ItemId:"wire",Quantity:1),1,false);
        Step(s,new(ActionKind.AcceptDeliveryQuantity,Quantity:1),1,false);
        Assert.True(TradeRules.Available(false,ActionKind.AcceptDeliveryQuantity));
    }

    [Fact]
    public void LastUnitAndAutomaticDemandUseIdenticalSettlement()
    {
        var s = new GameSession(new(City()));
        var stall = Stock(s,2,"wire",4);
        Step(s,new(ActionKind.PublishNeed,ItemId:"wire",MaximumPriceMinor:200,Quantity:3,Enabled:true));
        s.AdvanceTo(s.Engine.Tick+50);
        Assert.Equal(3,Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Quantity);
        var a = s.Send(new(1),Buy(stall,1,"wire"));
        var b = s.Send(new(3),Buy(stall,1,"wire"));
        s.Step();
        Assert.Single(new[]{a,b},id=>s.Engine.Result(id)!.Status==ResultStatus.Accepted);
        Assert.Equal(800,s.Engine.ShopTurnoverMinor);
        Assert.Equal(0,Fixtures.Count(s,stall.InputId,"wire"));
        s.Engine.ValidateInvariants();
    }

    [Fact]
    public void FiveArrivalsHaveStableOrderAndReleasePausedOrCancelledPlaces()
    {
        var route = new Itinerary("Выдача",[new([new(1,"wood",true)]),new([new(2,"wood",false)])]);
        RouteRun[] queue = [..new long[]{5,2,1,4,3}.Select(id=>new RouteRun(id,1,id,route,Queued:id==5?1:2))];
        Assert.Equal([1,3,2,5,4],queue.Select(r=>SimulationEngine.QueuePosition(r,queue.Reverse())));
        queue[0]=queue[0] with {Paused=true};
        Assert.Equal(1,SimulationEngine.QueuePosition(queue[2],queue));
        Assert.Equal(1,SimulationEngine.QueuePosition(queue[1],queue.Where(r=>r.Vehicle!=1)));
        for(int i=1;i<=4;i++)
            Assert.Equal(1,SimulationEngine.QueuePosition(queue.Single(r=>r.Vehicle==i),queue.Where(r=>r.Vehicle>=i)));
    }

    [Fact]
    public void FourStopsSplitSteelAndReloadWireAtTheShop()
    {
        var s = new GameSession(new(City()));
        var source = Stock(s,2,"steel",3);
        var middle = Stock(s,1,"wire",2);
        Step(s,Buy(source,3));
        Step(s,new(ActionKind.BuyImport,ItemId:"steel",Quantity:2));
        long pickup = s.Engine.ProductionContentOf(new(1))!.Pickup!.Value.Value;
        var listing = s.Engine.FleetOf(new(1))!.Stock.First(v=>v.ModelId=="sputnik20");
        var here = s.Engine.Observe(new(1)).Participant.Position;
        Step(s,new(ActionKind.BuyVehicle,VehicleId:listing.Id));
        s.AdvanceTo(s.Engine.Tick+6);
        Assert.Equal(here,s.Engine.Observe(new(1)).Participant.Position);
        var truck = s.Engine.InspectFleet()!.Vehicles.Single(v=>v.Id==listing.Id);
        Assert.Equal(listing.Position,Inventory(s,truck.CargoInventory).Position);
        Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck.Id));
        Move(s,new(99,6));
        long paid = Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Inventory;
        long dest = s.Engine.Observe(new(1)).OwnEnterprises.Single().InputId.Value;
        var plan = new Itinerary("Смешанный рейс",[
            new([new(pickup,"steel",true,2)]),
            new([new(middle.InputId.Value,"steel",false,1),new(middle.InputId.Value,"wire",true,2)]),
            new([new(paid,"steel",true,3)]),
            new([new(dest,"steel",false),new(dest,"wire",false)])],false);
        Step(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:plan));
        for(int i=0;i<600 && s.Engine.ActiveRoute(truck.Id)!=null;i++) s.Step();
        Assert.Null(s.Engine.ActiveRoute(truck.Id));
        Assert.Equal(1,Fixtures.Count(s,middle.InputId,"steel"));
        Assert.Equal(0,Fixtures.Count(s,middle.InputId,"wire"));
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(7,s.Engine.EventsSince(0).Where(x=>x.Type=="RouteUnloaded").Sum(x=>x.Quantity));
        Resume(s);
    }

    [Fact]
    public void ReplenishmentCountsPaidGoodsAndCargoAndRespectsFreightAndCash()
    {
        var s=new GameSession(new(City(9)));
        var stall=Stock(s,2,"steel",6);
        long cash=s.Engine.Observe(new(1)).Account.BalanceMinor;
        var need=new GameAction(ActionKind.PublishNeed,ItemId:"steel",Quantity:4,StockTarget:new(4,2),
            UnitPriceMinor:10,MaximumPriceMinor:209,Enabled:true);
        Step(s,need);
        s.AdvanceTo(s.Engine.Tick+40);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Step(s,need with {MaximumPriceMinor=210,WageMinor=cash});
        s.AdvanceTo(s.Engine.Tick+40);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Step(s,need with {MaximumPriceMinor=210});
        s.AdvanceTo(s.Engine.Tick+60);
        var receipt=Assert.Single(Resume(s).Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(4,receipt.Quantity);
        Move(s,stall.Position);
        Step(s,PlayerDesk.Transfer(receipt.Inventory,Carrier(s).Value,"steel",2));
        Idle(s);
        s.AdvanceTo(s.Engine.Tick+40);
        Assert.Equal(2,Assert.Single(s.Engine.RetailOf(new(1))!.Waiting).Remaining);
        Assert.Equal(2,Fixtures.Count(s,Carrier(s),"steel"));
        Assert.Equal(800,s.Engine.ShopTurnoverMinor);
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="SupplyReordered");
    }

    [Fact]
    public void TwoPaidSourcesShareSpaceOnOnePermanentRouteAndWaitForAnotherPurchase()
    {
        var s = new GameSession(new(City(9)));
        var first = Stock(s,2,"steel",5);
        var second = Stock(s,3,"steel",2);
        Step(s,Buy(first,4));
        Step(s,Buy(second,2));
        var truck = FleetE1Tests.Buy(s,"sputnik20");
        Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck.Id));
        Move(s,new(99,6));
        var receipts = s.Engine.RetailOf(new(1))!.Waiting;
        long dest = s.Engine.Observe(new(1)).OwnEnterprises.Single().InputId.Value;
        var route = new Itinerary("Две выдачи",[
            new([new(receipts[0].Inventory,"steel",true,4)],65),
            new([new(receipts[1].Inventory,"steel",true,2)],35),
            new([new(dest,"steel",false)])],true,LoadSplit.Manual,new(85,10,8,false));
        var command = new GameAction(ActionKind.SetItinerary,VehicleId:truck.Id,Route:route);
        Step(s,command with { Route=route with { Dispatch=new(101) } },accepted:false);
        Step(s,command);
        for(int i=0;i<500&&s.Engine.ActiveRoute(truck.Id)!.Cycles==0;i++)s.Step();
        s.AdvanceTo(s.Engine.Tick+50);
        var active=Resume(s).Engine.ActiveRoute(truck.Id)!;
        Assert.Equal(1,active.Cycles);
        Assert.Equal("AwaitingStock",active.State);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(6,s.Engine.EventsSince(0).Where(x=>x.Type=="RouteUnloaded").Sum(x=>x.Quantity));
        Assert.Equal(2,s.Engine.EventsSince(0).Where(x=>x.Type=="RouteLoaded").Select(x=>x.ReasonCode).Distinct().Count());
        Assert.Equal(1,Assert.Single(s.Engine.Observe(new(1)).OwnEmploymentGroups,g=>g.Role==EmploymentRole.Logistics).Headcount);
        long cash=s.Engine.Observe(new(1)).Account.AvailableMinor;
        Step(s,Sale(first,price:cash),2);
        Step(s,Buy(first,1,price:cash));
        s.Step();
        Assert.Equal("NoMoney",s.Engine.ActiveRoute(truck.Id)!.State);
        Assert.Equal(1,Assert.Single(Resume(s).Engine.RetailOf(new(1))!.Waiting).Remaining);
        Assert.Equal(1,s.Engine.ActiveRoute(truck.Id)!.Cycles);
    }

    [Fact]
    public void TwoShopsOneDriverAndRealHandlingRoundTrip()
    {
        var s = new GameSession(new(City()));
        var one = Stock(s,2,"steel",4);
        var two = Stock(s,3,"wire",2);
        Capture(s,"browse");
        Step(s,Buy(one,4));
        Step(s,Buy(two,2,"wire"));
        var truck = FleetE1Tests.Buy(s,"sputnik20");
        Step(s,new(ActionKind.AssignVehicle,Enterprise:new(8),VehicleId:truck.Id));
        Move(s,new(99,6));
        var paid = s.Engine.RetailOf(new(1))!.Waiting;
        long dest = s.Engine.Observe(new(1)).OwnEnterprises.Single().InputId.Value;
        FreightStop steel = new([new(paid[0].Inventory,"steel",true)],70);
        FreightStop wire = new([new(paid[1].Inventory,"wire",true)],30);
        FreightStop delivery = new([new(dest,"steel",false),new(dest,"wire",false)]);
        var plan = new Itinerary("Снабжение завода",[steel,wire,delivery],false,LoadSplit.Manual);
        var action = new GameAction(ActionKind.SetItinerary,VehicleId:truck.Id,Route:plan);
        Step(s,action with { Route=plan with { Stops=[steel,delivery] } },accepted:false);
        Capture(s,"paid");
        var meters = new IndustrialMeasurements(s.Engine, s.Engine.Inspect());
        s.StateSampled += state => meters.Sample(state);
        Step(s,action);
        Capture(s,"route");
        var copies = new List<GameSession>();
        var seen = new HashSet<(int,string)>();
        for(int i=0;i<500 && s.Engine.ActiveRoute(truck.Id) is {} r;i++)
        {
            if (seen.Add((r.Stop,r.State)) && r.State is "Moving" or "Handling" or "Unloading" or "Collecting")
                copies.Add(Resume(s));
            s.Step();
        }
        Assert.Null(s.Engine.ActiveRoute(truck.Id));
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(1200,s.Engine.ShopTurnoverMinor);
        Assert.Equal(6,s.Engine.EventsSince(0).Where(x=>x.Type=="RouteUnloaded").Sum(x=>x.Quantity));
        foreach (var item in new[]{"steel","wire"})
        {
            var flows=meters.History.Windows.SelectMany(w=>w.Production.Values).Select(p=>p.Inputs[item]).ToArray();
            var unloads=s.Engine.EventsSince(0).Where(e=>e.Type=="RouteUnloaded" && e.ItemId==item).ToArray();
            Assert.Equal(unloads.Length,flows.Sum(f=>f.UnloadEvents));
            Assert.Equal(unloads.Sum(e=>e.Quantity),flows.Sum(f=>f.Delivered));
            Assert.Equal(1,flows.Sum(f=>f.ItineraryTrips));
        }
        Assert.NotEmpty(copies);
        foreach (var copy in copies)
        {
            copy.AdvanceTo(s.Engine.Tick);
            Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        }
    }
}
