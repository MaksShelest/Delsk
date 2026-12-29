using static Simulation.Tests.SupplyTests;
using Simulation.Core;
using Simulation.Hosting;
using System.Text.Json;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class SupplyTests
{
    internal static ScenarioDefinition Start(string industry="food",int level=3,ulong seed=42, EconomyProfile? economy=null,CityTrial? cityTrial=null,int npcCount=3)
    {
        var profile=economy ?? SupplyEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var d=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(npcCount,Seed:seed,StartingIndustry:"food",CommerceVersion:1,CityTrial:cityTrial),vnextBalance:MapDesignTests.Balance()).Scenario;
        var sites=d.Layout!.IndustrialLots.Select(l=>(Lot:l,Home:IndustrialParcels.TryFrame(l)!.Value.Anchor))
            .OrderBy(x=>Math.Abs(x.Home.X-d.CapitalDemand!.Terminal.X)+Math.Abs(x.Home.Z-d.CapitalDemand!.Terminal.Z))
            .Take(2).ToArray();
        for(int i=0;i<2;i++)
        {
            var (lot,home)=sites[i];
            d=d with
            {
                Plots=[..d.Plots!.Select(p=>lot.Cells.Contains(p.Position)?p with {OwnerId=i+1}:p)],
                Buildings=[..d.Buildings!,new(101+i,i+1,home,i==0?industry:"food",Level:level)]
            };
        }
        return d with {Elections=d.Elections! with {PauseForBallots=false},
            Participants=[..d.Participants.Select(p=>p with {CashMinor=2500000,InventoryCapacity=220,Position=d.CapitalDemand!.Terminal})]};
    }

    internal static void Do(GameSession s,GameAction a,long actor=1,bool ok=true)
    {
        var id=s.Send(new(actor),a);
        s.Step();
        var result=s.Engine.Result(id)!;
        Assert.True(result.Status==(ok?ResultStatus.Accepted:ResultStatus.Rejected),
            $"{s.Engine.Tick} #{actor} {a.Kind} {a.ItemId} {a.Quantity} {result}");
    }
    internal static void Until(GameSession s,Func<bool> done,int bound=700)
    {
        while(!done()&&bound-->0)s.Step();
        Assert.True(done(),$"Tick {s.Engine.Tick} "+string.Join(" ",s.Engine.RetailOf(new(1))!.Routes.Select(r=>
            $"{r.State} stop {r.Stop} work {r.Work} cycles {r.Cycles} home {r.Homing} truck {s.Engine.FleetOf(new(1))!.Vehicles.Single(v=>v.Vehicle.Id==r.Vehicle).Position}"))+" "+Line(s).ReasonCode+" "+string.Join(",",s.Engine.EventsSince(0).Where(e=>e.Type=="RouteReview").Select(x=>x.ReasonCode)));
    }
    internal static EnterpriseView Line(GameSession s,long actor=1)=>s.Engine.Observe(new(actor)).OwnEnterprises.Single();
    internal static BuildingView Shop(GameSession s,long actor=1)=>s.Engine.Observe(new(actor)).OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop);
    internal static long Count(GameSession s,InventoryId where,string item)=>Fixtures.Count(s,where,item);
    internal static void Import(GameSession s,InventoryId dest,string item,long count,long actor=1)
    {
        var cfg=s.Engine.Configuration();
        long capacity=Inventory(s,Carrier(s,actor)).Capacity/cfg.Items.Single(i=>i.Id==item).UnitVolume;
        while(count>0)
        {
            Move(s,cfg.CapitalDemand!.Terminal,actor);
            var view=s.Engine.ProductionContentOf(new(actor))!;
            var stock=view.Imports.Single(i=>i.ItemId==item);
            if(stock.Remaining<=0||stock.NextRefreshTick<=s.Engine.Tick+1)
            {s.AdvanceTo(stock.NextRefreshTick);continue;}
            long n=Math.Min(Math.Min(capacity,count),stock.Remaining);
            Do(s,new(ActionKind.BuyImport,ItemId:item,Quantity:n),actor);
            var at=s.Engine.ProductionContentOf(new(actor))!.Pickup!.Value;
            Do(s,new(ActionKind.Transfer,Source:at,Destination:Carrier(s,actor),ItemId:item,Quantity:n),actor);
            Idle(s,actor);
            if(dest!=Carrier(s,actor))Put(s,dest,item,n,actor);
            count-=n;
        }
    }
    internal static void Write(string name,object result)
    {
        if(Environment.GetEnvironmentVariable("DELSK_E6711") is {} path)
            File.WriteAllText(Path.Combine(path,name+".json"),JsonSerializer.Serialize(result,SimulationJson.Options));
    }
    internal static void Replay(GameSession s,[System.Runtime.CompilerServices.CallerMemberName] string test="")
    {
        var restore=Resume(s);
        var replay=GameSession.Replay(s.Engine.Configuration(),s.CommandTape,s.Engine.Tick);
        var hash=restore.Engine.ComputeStateHash();
        Assert.Equal(hash,replay.Engine.ComputeStateHash());
        Write("replay-"+hash[..12],new {test,s.Engine.Tick,hash,commands=s.CommandTape});
    }
    internal static void Produce(GameSession s,long actor,string input,int n,string recipe)
    {
        var e=Line(s,actor);
        if(e.RecipeId!=recipe)Do(s,new(ActionKind.SetRecipe,Enterprise:e.Id,RecipeId:recipe),actor);
        Import(s,e.InputId,input,n,actor);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:true),actor);
        Until(s,()=>Line(s,actor).CompletedBatches>=n,1600);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:false),actor);
    }
    internal static WholesaleOrder Offer(GameSession s,long buyer=1,int duration=5000,int minimum=2,int limit=10)
    {
        Do(s,new(ActionKind.OfferWholesale,Building:new(102),ItemId:"flour",UnitPriceMinor:392,Quantity:limit,
            Wholesale:new(buyer,minimum,duration)),2);
        var w=s.Engine.RetailOf(new(buyer))!.Wholesale.Last().Order;
        Do(s,new(ActionKind.AcceptWholesale,ContractId:w.Id),buyer);
        return w;
    }
    [Fact]
    public void ServiceRatesUseOneBuildingAndExactLowerBoundaries()
    {
        int[][] parts=[[1,0,0,0],[2,1,0,0],[3,2,1,0],[4,3,2,1],[5,4,3,2]];
        for(int level=1;level<=5;level++)
            Assert.Equal(parts[level-1],Enumerable.Range(0,4).Select(i=>SimulationEngine.ServiceUnits(i,level)));
        foreach(var (damage,efficiency,waste) in new[]{(0,100,0),(999,100,0),(1000,95,0),(2499,95,0),(2500,80,0),
            (4999,80,0),(5000,60,10),(7499,60,10),(7500,40,25),(8999,40,25),(9000,20,50),(10000,20,50)})
            Assert.Equal((efficiency,waste),(SupplyRules.Efficiency(damage),SupplyRules.Waste(damage)));
        var s=new GameSession(new(Start("food",1)));
        s.AdvanceTo(500);
        var plant=s.Engine.Conditions(new(1)).Single(c=>c.Kind=="plant");
        var idle=Assert.Single(plant.Parts);
        Assert.Equal(99500,idle.Ticks);
        Assert.Equal(0,plant.Work);
        Write("idle",new {plant,tick=s.Engine.Tick});
    }

    [Fact]
    public void PaidFlourProtectsReorderThresholdAndReserveStopsNewPurchase()
    {
        var world=Start();
        var s=new GameSession(new(world with {Buildings=[..world.Buildings!.Select(b=>b.OwnerId==2&&b.TypeId=="shop"?b with {Level=2}:b)]}));
        var stall=Shop(s,2);
        Import(s,stall.InputId,"flour",25,2);
        Do(s,Sale(stall,"flour",392),2);
        Do(s,Buy(stall,15,"flour",392));
        var truck=SupplyTransportTests.Truck(s);
        var plant=Line(s);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        GameAction Plan(long reserve)=>new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:new("Мука",[
            new([new(0,"flour",true,10,Purchase:new(Shop:stall.Id.Value,Ceiling:392,Target:new(60,15),Reserve:reserve))]),
            new([new(plant.InputId.Value,"flour",false)])]));
        Do(s,Plan(0));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)?.State=="TargetReached");
        Assert.Equal(0,s.Engine.ActiveRoute(truck.Id)!.Cycles);
        var receipt=s.Engine.RetailOf(new(1))!.Waiting.Single();
        Assert.Equal(50,s.Engine.RetailOf(new(1))!.Supply!.PerBox("bread"));
        Do(s,new(ActionKind.FinishItinerary,VehicleId:truck.Id));
        Move(s,receipt.Position);
        Do(s,PlayerDesk.Transfer(receipt.Inventory,Carrier(s).Value,"flour",1));Idle(s);
        Move(s,new(99,6));
        Do(s,Plan(10000000));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)?.State=="NoMoney");
        var blocked=s.Engine.ActiveRoute(truck.Id)!;
        Assert.Equal(0,blocked.TotalPay);
        Do(s,Plan(0));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)!.Cycles>0);
        Assert.Equal(2,s.Engine.EventsSince(0).Count(e=>e.Type=="ShopPurchase"));
        Assert.Equal(14,s.Engine.RetailOf(new(1))!.Waiting.Single().Remaining);
        Replay(s);
        Write("orders",new {paid=15,trigger=15,target=60,blocked.State,blocked.TotalPay,
            purchases=s.Engine.EventsSince(0).Where(e=>e.Type=="ShopPurchase")});
    }

    [Fact]
    public void TightPickupKeepsTheWholeGroupUntilItCanBeTaken()
    {
        var s=new GameSession(new(Start()));
        var stall=Shop(s,2);
        Import(s,stall.InputId,"flour",15,2);
        Import(s,stall.InputId,"box",1,2);
        Do(s,new(ActionKind.PackGoods,Source:stall.InputId,ItemId:"flour",Quantity:15,Enabled:true),2);
        Do(s,Sale(stall,"flour",392),2);
        Do(s,Buy(stall,15,"flour",392));
        var paid=s.Engine.RetailOf(new(1))!.Waiting.Single();
        Move(s,paid.Position);
        Do(s,PlayerDesk.Transfer(paid.Inventory,Carrier(s).Value,"flour",1),ok:false);
        Assert.Equal(18,Inventory(s,new(paid.Inventory)).OccupiedVolume);
        Resume(s);
        Do(s,PlayerDesk.Transfer(paid.Inventory,Carrier(s).Value,"flour",15));Idle(s);
        Assert.Equal(15,Inventory(s,Carrier(s)).Stock.Single().Packed);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Replay(s);
        Write("packed-counter",new {paid,end=Inventory(s,Carrier(s))});
    }

    [Fact]
    public void CompetingWholesaleBuyersCollectOnlyFreeUnitsAndSeeOnlyTheirTerms()
    {
        var s=new GameSession(new(Start()));
        var w=Offer(s);
        Assert.Equal(0,s.Engine.RetailOf(new(1))!.Wholesale.Single().Available);
        Assert.Empty(s.Engine.RetailOf(new(3))!.Wholesale);
        Do(s,new(ActionKind.ProposeTrade),ok:false);
        Produce(s,2,"grain",6,"mill_flour");
        var other=Offer(s,3);
        Move(s,w.Position);
        Move(s,w.Position,3);
        var take=new GameAction(ActionKind.CollectWholesale,ContractId:w.Id,Quantity:2);
        Do(s,take with {Quantity=1},ok:false);
        Do(s,take with {ContractId=other.Id},ok:false);
        Do(s,take);
        Assert.Equal(2,Count(s,Carrier(s),"flour"));
        var copy=Resume(s);
        void Compete(GameSession game)
        {
            var ids=new[]{game.Send(new(1),take with {Quantity=4}),game.Send(new(3),take with {ContractId=other.Id,Quantity=4})};
            game.Step();
            Assert.Single(ids,id=>game.Engine.Result(id)!.Status==ResultStatus.Accepted);
            Assert.Equal(0,Count(game,Line(game,2).OutputId,"flour"));
        }
        Compete(s);Compete(copy);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(6*392,s.Engine.Ledger().Where(x=>x.Reason=="WholesalePayment").Sum(x=>x.AmountMinor));
        Do(s,new(ActionKind.EndWholesale,ContractId:w.Id));
        Do(s,take,ok:false);
        Assert.DoesNotContain(s.Engine.PublicEventsSince(0),x=>x.Type.StartsWith("Wholesale"));
        Replay(s);
        Write("wholesale",s.Engine.RetailOf(new(2))!.Wholesale);
    }

    [Fact]
    public void PaidCounterSurvivesDeadlineAndPartialOwnerPickup()
    {
        var s=new GameSession(new(Start()));
        var shop=Shop(s,2);
        Import(s,shop.InputId,"steel",4,2);
        Do(s,Sale(shop,"steel",2500),2);
        Do(s,Buy(shop,4,"steel",2499),ok:false);
        Do(s,Buy(shop,4,"steel",2500));
        Do(s,Buy(shop,1,"steel",2500),ok:false);
        var paid=s.Engine.RetailOf(new(1))!.Waiting.Single();
        Move(s,paid.Position);
        var grab=new GameAction(ActionKind.Transfer,Source:new(paid.Inventory),Destination:Carrier(s),ItemId:"steel",Quantity:2);
        Do(s,grab);Idle(s);
        Assert.Equal(2,s.Engine.RetailOf(new(1))!.Waiting.Single().Remaining);
        s.AdvanceTo(paid.Tick+1001);
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="PickupOverdue");
        Do(s,grab);Idle(s);
        Do(s,grab,ok:false);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(10000,s.Engine.ShopTurnoverMinor);
        Replay(s);
        Write("counter",s.Engine.EventsSince(0).Where(x=>x.Type is "ShopPurchase" or "GoodsCollected" or "PickupOverdue"));
    }

    [Theory]
    [InlineData(1)] [InlineData(50)] [InlineData(51)] [InlineData(83)] [InlineData(84)] [InlineData(100)] [InlineData(101)]
    public void BreadUsesSealedBoxesOnceAndSurvivesPhysicalTransfer(int n)
    {
        var s=new GameSession(new(Start()));
        var output=Line(s).OutputId;
        Import(s,output,"bread",n);
        Import(s,Line(s).InputId,"box",4);
        var pack=new GameAction(ActionKind.PackGoods,Source:output,ItemId:"bread",Quantity:n,Enabled:true);
        Do(s,pack);
        Do(s,pack,ok:false);
        long volume=(n*3+4)/5;
        Assert.Equal(volume,Inventory(s,output).OccupiedVolume);
        Assert.Equal(4-(n+49)/50,Count(s,Line(s).InputId,"box"));
        Do(s,new(ActionKind.Transfer,Source:output,Destination:Carrier(s),ItemId:"bread",Quantity:n));
        var saved=Resume(s);
        Idle(s);Idle(saved);
        Assert.Equal(s.Engine.ComputeStateHash(),saved.Engine.ComputeStateHash());
        Assert.Equal(volume,Inventory(s,Carrier(s)).OccupiedVolume);
        var shop=Shop(s);
        if(volume<=50)
        {
            Put(s,shop.InputId,"bread",n);
            Assert.Equal(volume,Inventory(s,shop.InputId).OccupiedVolume);
            if(n>50)Do(s,pack with {Enabled=false,Source=shop.InputId},ok:false);
            Do(s,Sale(shop,"bread",1200));
            Do(s,Buy(shop,1,"bread",1200),2);
            Assert.Equal(n-1,Count(s,shop.InputId,"bread"));
            if(n==51)Assert.Equal(1,Inventory(s,shop.InputId).Stock.Single().Packed);
        }
        else Do(s,pack with {Enabled=false,Source=Carrier(s)});
        Replay(s);
        Write("bread-"+n,new {n,volume,boxes=(n+49)/50,capacity50=volume<=50,capacity100=volume<=100});
    }

}

public sealed class SupplyTransportTests
{
    internal static OwnedVehicle Truck(GameSession s,string model="sputnik20")
    {
        Move(s,new(103,6),2);
        Until(s,()=>s.Engine.FleetOf(new(1))!.Stock.Any(v=>v.ModelId==model),1500);
        var truck=FleetE1Tests.Buy(s,model);
        FleetE1Tests.Board(s,truck);
        Move(s,Inventory(s,Line(s).OutputId).Position);
        Do(s,new(ActionKind.LeaveVehicle,VehicleId:truck.Id));
        Do(s,new(ActionKind.AssignVehicle,Enterprise:Line(s).Id,VehicleId:truck.Id));
        var job=s.Engine.Inspect().Logistics.Single();
        Do(s,new(ActionKind.SetWage,Group:job.GroupId,WageMinor:s.Engine.Inspect().EmploymentGroups.Single(g=>g.Id==job.GroupId).WageMinor));
        Move(s,new(99,6));
        return truck;
    }
    private static GameAction Trip(OwnedVehicle truck,params FreightStop[] stops)=>
        new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:new("Снабжение",[..stops],false,ReturnHome:true));

    private sealed record TripData(long Start,long Ticks,long Distance,long Wage,long Road,long Units,long Volume,long Trips);
    private static TripData Measure(GameSession s,OwnedVehicle truck,params GameAction[] trips)
    {
        long start=s.Engine.Tick;
        long Distance()=>s.Engine.Conditions(new(1)).Single(r=>r.Kind=="vehicle"&&r.Id==truck.Id).Distance;
        long before=Distance();
        foreach(var trip in trips)
        {
            Do(s,trip);
            Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null,1500);
            Assert.Empty(Inventory(s,truck.CargoInventory).Stock);
            Assert.Equal(Inventory(s,Line(s).OutputId).Position,Inventory(s,truck.CargoInventory).Position);
        }
        var events=s.Engine.EventsSince(0).Where(e=>e.Tick>start).ToArray();
        var closed=events.Where(e=>e.Type=="HaulClosed").ToArray();
        long wage=events.Where(e=>e.Type=="RouteWages").Sum(e=>e.AmountMinor);
        Assert.Equal(wage,closed.Sum(e=>e.AmountMinor));
        Assert.True(wage>0);
        return new(start,s.Engine.Tick-start,Distance()-before,wage,closed.Sum(e=>long.Parse(e.ReasonCode)),
            events.Where(e=>e.Type=="RouteUnloaded").Sum(e=>e.Quantity),closed.Sum(e=>e.Quantity),closed.Length);
    }

    [Theory]
    [InlineData(2,false)]
    [InlineData(4,false)]
    [InlineData(4,true)]
    public void PaidPickupRechecksRemainingGoodsOnTheWay(int taken,bool combined)
    {
        var s=new GameSession(new(Start()));
        var seller=Shop(s,2);
        if(combined)
        {
            Produce(s,1,"flour",6,"bake_bread");
            Do(s,Sale(Shop(s),"bread",1500));
        }
        Import(s,seller.InputId,"steel",4,2);
        Do(s,Sale(seller,"steel",2200),2);
        Do(s,Buy(seller,4,"steel",2200));
        var paid=s.Engine.RetailOf(new(1))!.Waiting.Single();
        var truck=Truck(s);
        long bay=s.Engine.Conditions(new(1)).Single(x=>x.Kind=="plant").Inventory;
        Move(s,paid.Position);
        FreightStop counter=new([new(paid.Inventory,"steel",true,4)]);
        FreightStop home=new([new(bay,"steel",false)]);
        Do(s,combined?Trip(truck,new([new(Line(s).OutputId.Value,"bread",true,12)]),counter,
            new([new(Shop(s).InputId.Value,"bread",false)]),home):Trip(truck,counter,home));
        Until(s,()=>s.Engine.EventsSince(0).Any(e=>e.Type=="RouteDeparture"&&(!combined||e.Quantity>0)));
        Do(s,new(ActionKind.Transfer,Source:new(paid.Inventory),Destination:Carrier(s),ItemId:"steel",Quantity:taken));
        Idle(s);
        var copy=Resume(s);
        foreach(var game in new[]{s,copy})
        {
            Until(game,()=>game.Engine.ActiveRoute(truck.Id)==null);
            Assert.Equal(taken,Count(game,Carrier(game),"steel"));
            Assert.Equal(4-taken,Count(game,new(bay),"steel"));
            if(combined)Assert.Equal(12,game.Engine.EventsSince(0)
                .Where(e=>e.Type=="RouteUnloaded"&&e.ItemId=="bread").Sum(e=>e.Quantity));
            Assert.Empty(game.Engine.RetailOf(new(1))!.Waiting);
            Assert.Empty(Inventory(game,truck.CargoInventory).Stock);
            Assert.Equal(Inventory(game,Line(game).OutputId).Position,Inventory(game,truck.CargoInventory).Position);
            Assert.Equal(taken==4?1:0,game.Engine.EventsSince(0).Count(e=>e.Type=="MovementRecovered"&&
                e.EntityId==truck.Id&&e.ReasonCode=="PickupExhausted"));
        }
        Replay(s);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public void IndependentAndCombinedTripsHaveSameLoadsAndEndpoints(bool balanced,bool stable)
    {
        var p=stable ? CityDevelopmentTests.StableProfile() : balanced ? BalancedCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile())) : null;
        var s=new GameSession(new(Start(economy:p)));
        if (balanced || stable) Do(s,new(ActionKind.ParkHandcart));
        var stall=Shop(s);
        var seller=Shop(s,2);
        Produce(s,1,"flour",6,"bake_bread");
        Do(s,Sale(stall,"bread",1500));
        Import(s,seller.InputId,"steel",4,2);
        Do(s,Sale(seller,"steel",2200),2);
        Do(s,Buy(seller,4,"steel",2200));
        var pickup=s.Engine.RetailOf(new(1))!.Waiting.Single().Inventory;
        var truck=Truck(s);
        long bay=s.Engine.Conditions(new(1)).Single(x=>x.Kind=="plant").Inventory;
        FreightStop output=new([new(Line(s).OutputId.Value,"bread",true,12)]);
        FreightStop shop=new([new(stall.InputId.Value,"bread",false)]);
        FreightStop counter=new([new(pickup,"steel",true,4)]);
        FreightStop home=new([new(bay,"steel",false)]);
        var copy=Resume(s);
        var separate=Measure(s,truck,Trip(truck,output,shop),Trip(truck,counter,home));
        var combined=Measure(copy,truck,Trip(truck,output,shop,counter,home));
        Assert.Equal(16,combined.Units);
        Assert.Equal(separate.Units,combined.Units);
        Assert.Equal(separate.Volume,combined.Volume);
        Assert.Equal(4,Count(copy,new(bay),"steel"));
        Assert.Empty(copy.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(2,separate.Trips);
        Assert.Equal(1,combined.Trips);
        Replay(copy);
        Write(stable?"stable-backhaul":balanced?"p5-backhaul":"backhaul",new {separate,combined});
    }

    [Theory]
    [InlineData(false,false,"plank")]
    [InlineData(true,false,"lubricant")]
    [InlineData(false,true,"lubricant")]
    public void MaintenanceRefillStopsAtTargetAndDispatchCanEndWithCargo(bool balanced,bool stable,string item)
    {
        var p=stable ? CityDevelopmentTests.StableProfile() : balanced ? BalancedCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile())) : null;
        var s=new GameSession(new(Start(economy:p)));
        if (balanced || stable) Do(s,new(ActionKind.ParkHandcart));
        var shop=Shop(s,2);
        Import(s,shop.InputId,item,16,2);
        Do(s,Sale(shop,item,1200),2);
        var truck=Truck(s);
        long bay=s.Engine.Conditions(new(1)).Single(x=>x.Kind=="plant").Inventory;
        var plan=new Itinerary("ТО",[new([new(0,item,true,4,Purchase:new(Shop:shop.Id.Value,Ceiling:1200,Target:new(10,3)))]),
            new([new(bay,item,false)])]);
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:plan));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)?.State=="TargetReached",1600);
        Assert.Equal(10,Count(s,new(bay),item));
        var run=s.Engine.ActiveRoute(truck.Id)!;
        Assert.Equal(3,run.Cycles);
        s.AdvanceTo(s.Engine.Tick+50);
        Assert.Equal(run.TotalPay,s.Engine.ActiveRoute(truck.Id)!.TotalPay);
        Do(s,new(ActionKind.FinishItinerary,VehicleId:truck.Id));
        Move(s,Inventory(s,new(bay)).Position);
        Do(s,PlayerDesk.Transfer(bay,Carrier(s).Value,item,8));Idle(s);Move(s,new(99,6));
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:plan));
        Until(s,()=>Count(s,truck.CargoInventory,item)==4);
        Do(s,new(ActionKind.BoardVehicle,VehicleId:truck.Id),ok:false);
        Do(s,new(ActionKind.FinishItinerary,VehicleId:truck.Id));
        var restored=Resume(s);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null);
        restored.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),restored.Engine.ComputeStateHash());
        Assert.Equal(6,Count(s,new(bay),item));
        Assert.Empty(Inventory(s,truck.CargoInventory).Stock);
        FleetE1Tests.Board(s,truck);
        Do(s,new(ActionKind.LeaveVehicle));
        Replay(s);
        Write(stable?"stable-refill":balanced?"p5-refill":"refill",new {run.Cycles,run.TotalPay,run.DeliveredVolume,stock=Count(s,new(bay),item),
            events=s.Engine.EventsSince(0).Where(e=>e.Type is "RouteFinishing" or "ShopPurchase" or "HaulClosed")});
    }

    [Theory]
    [InlineData(true)] [InlineData(false)]
    public void TruckPaysWholesaleOnlyAtTheWarehouse(bool expire)
    {
        var s=new GameSession(new(Start()));
        Produce(s,2,"grain",10,"mill_flour");
        var truck=Truck(s);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:Line(s).Id,Enabled:true));
        long Distance()=>s.Engine.Conditions(new(1)).Single(r=>r.Kind=="vehicle"&&r.Id==truck.Id).Distance;
        long before=Distance();
        var w=Offer(s,duration:expire?44:2000,minimum:5);
        var plan=Trip(truck,new FreightStop([new(0,"flour",true,10,Purchase:new(Contract:w.Id,Target:new(10,2)))]),
            new FreightStop([new(Line(s).InputId.Value,"flour",false)]));
        Do(s,plan);
        if(!expire && Environment.GetEnvironmentVariable("DELSK_E6711_PROBE") is {} path)
            File.WriteAllText(path,CheckpointStore.Encode(s));
        s.AdvanceTo(w.Start+43);
        var position=Inventory(s,truck.CargoInventory).Position;
        long travel=Distance()-before;
        Assert.True(travel>0 && position!=w.Position,$"distance={travel} position={position}");
        var mid=Resume(s);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null || s.Engine.ActiveRoute(truck.Id)!.State=="ContractExpired");
        Assert.Equal(expire?10:0,Count(s,Line(s,2).OutputId,"flour"));
        Assert.Equal(expire?0:3920,s.Engine.Ledger().Where(x=>x.Reason=="WholesalePayment").Sum(x=>x.AmountMinor));
        mid.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),mid.Engine.ComputeStateHash());
        var result=s.Engine.RetailOf(new(1))!.Wholesale.Single().Order;
        Assert.Equal(expire?"Expired":"Completed",result.Status);
        Replay(s);
        Write(expire?"expired":"delivered",new {result,position,travel,checkpoint=w.Start+43,finish=s.Engine.Tick});
    }

    [Theory]
    [InlineData(50)] [InlineData(101)]
    public void SameTruckSameShipmentWithAndWithoutBoxes(int units)
    {
        var world=Start();
        var s=new GameSession(new(world with {Buildings=[..world.Buildings!.Select(b=>b.OwnerId==1&&b.TypeId=="shop"?b with {Level=3}:b)]}));
        var plant=Line(s);
        var shop=Shop(s);
        Import(s,plant.OutputId,"bread",units);
        Import(s,plant.InputId,"box",3);
        Do(s,Sale(shop,"bread",1500));
        var truck=Truck(s);
        var copy=Resume(s);
        var load=new FreightStop([new(plant.OutputId.Value,"bread",true)]);
        var unload=new FreightStop([new(shop.InputId.Value,"bread",false)]);
        var trip=Trip(truck,load,unload);
        s.Step();
        var plain=Measure(s,truck,units>100?[trip,trip]:[trip]);
        Do(copy,new(ActionKind.PackGoods,Source:plant.OutputId,ItemId:"bread",Quantity:units,Enabled:true));
        var boxed=Measure(copy,truck,trip);
        Assert.Equal(units,plain.Units);
        Assert.Equal(plain.Units,boxed.Units);
        Assert.Equal(units,Inventory(copy,shop.InputId).Stock.Single().Packed);
        Assert.Equal(units>100?2:1,plain.Trips);
        Assert.Equal(1,boxed.Trips);
        var price=s.Engine.EventsSince(0).Single(x=>x.Type=="ImportPurchased"&&x.ItemId=="box").AmountMinor/3;
        Replay(copy);
        Write("travel-"+units,new {plain,boxed,boxCost=price*((units+49)/50)});
    }

    [Fact]
    public void ExtractorWorkshopAndShopRunAfterOwnerLeaves()
    {
        var s=new GameSession(new(Start("woodworking",1)));
        var site=s.Engine.Configuration().ResourceNodes.First(x=>x.ItemId=="wood"&&!x.Rules!.Public).Position;
        Do(s,new(ActionKind.BuyResource,ItemId:"wood",Target:site));
        var model=s.Engine.FleetOf(new(1))!.EquipmentTypes.Single(t=>t.Accepts("wood")).Id;
        Until(s,()=>s.Engine.FleetOf(new(1))!.Stock.Any(x=>x.ModelId==s.Engine.FleetOf(new(1))!.Models.Single(m=>m.EquipmentTypeId==model).Id),1500);
        var extractor=EquipmentClassesI6C22Tests.Buy(s,"wood");
        FleetE1Tests.Board(s,extractor);
        Move(s,site);
        Do(s,new(ActionKind.PlaceEquipment,Equipment:new(extractor.Id),ItemId:"wood"));
        Do(s,new(ActionKind.SetEquipmentMode,Equipment:new(extractor.Id),Mode:EquipmentMode.Automatic));
        var bin=Assert.Single(s.Engine.Observe(new(1)).OwnEquipment).StorageId;
        var shop=Shop(s);
        var line=Line(s);
        Do(s,Sale(shop,"plank",1600));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
        var truck=Truck(s);
        var route=new Itinerary("Лес — цех — прилавок",[
            new([new(bin.Value,"wood",true)]),
            new([new(line.InputId.Value,"wood",false),new(line.OutputId.Value,"plank",true,0,true)]),
            new([new(shop.InputId.Value,"plank",false)])],true,LoadSplit.Demand,new(20,15,12));
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:route));
        long start=s.Engine.Tick;
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)!.Cycles>=2&&Count(s,shop.InputId,"plank")>0,2000);
        var run=s.Engine.ActiveRoute(truck.Id)!;
        Replay(s);
        Write("extraction",new {start,finish=s.Engine.Tick,site,run.Cycles,run.TotalPay,run.DeliveredVolume,
            stockAtShelf=Count(s,shop.InputId,"plank"),produced=Line(s).CompletedBatches,assets=s.Engine.Conditions(new(1))});
    }

    [Fact]
    public void ExistingTransportQueueKeepsSealedGroupsAndReservesActualSpace()
    {
        var world=Start();
        var s=new GameSession(new(world with {Buildings=[..world.Buildings!.Select(b=>b.OwnerId==1&&b.TypeId=="shop"?b with {Level=3}:b)]}));
        var plant=Line(s);
        var shop=Shop(s);
        Import(s,plant.OutputId,"bread",101);
        Import(s,plant.InputId,"box",3);
        Do(s,new(ActionKind.PackGoods,Source:plant.OutputId,ItemId:"bread",Quantity:101,Enabled:true));
        Do(s,Sale(shop,"bread",1500));
        var truck=Truck(s);
        var job=s.Engine.Inspect().Logistics.Single();
        Do(s,new(ActionKind.SetTransportRoute,Logistics:job.Id,Source:plant.OutputId,Destination:shop.InputId,ItemId:"bread",Enabled:true));
        Until(s,()=>Inventory(s,shop.InputId).ReservedCapacity>0);
        Assert.Equal(61,Inventory(s,shop.InputId).ReservedCapacity);
        var copy=Resume(s);
        Until(s,()=>Count(s,truck.CargoInventory,"bread")>0);
        var cargo=Inventory(s,truck.CargoInventory);
        Assert.Equal(101,cargo.Stock.Single().Packed);
        Assert.Equal(61,cargo.OccupiedVolume);
        Resume(s);
        Until(s,()=>Count(s,shop.InputId,"bread")==101);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(copy.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
        Assert.Equal(101,Inventory(s,shop.InputId).Stock.Single().Packed);
        Replay(s);
        Write("queue",new {cargo,end=Inventory(s,shop.InputId)});
    }

    [Fact]
    public void LooseAndSealedGoodsFillOneBodyExactly()
    {
        var world=Start();
        var s=new GameSession(new(world with {Buildings=[..world.Buildings!.Select(b=>b.OwnerId==1&&b.TypeId=="shop"?b with {Level=3}:b)]}));
        var plant=Line(s);
        var shop=Shop(s);
        long flour=70/world.Items.Single(x=>x.Id=="flour").UnitVolume;
        Import(s,plant.OutputId,"bread",50);
        Import(s,plant.InputId,"box",1);
        Import(s,plant.OutputId,"flour",flour);
        Do(s,new(ActionKind.PackGoods,Source:plant.OutputId,ItemId:"bread",Quantity:50,Enabled:true));
        Do(s,Sale(shop,"bread",1500));
        Do(s,Sale(shop,"flour",1500));
        var truck=Truck(s);
        Do(s,Trip(truck,new FreightStop([new(plant.OutputId.Value,"bread",true,50),new(plant.OutputId.Value,"flour",true,flour)]),
            new FreightStop([new(shop.InputId.Value,"bread",false),new(shop.InputId.Value,"flour",false)])));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)!.Work>1);
        var mid=Resume(s);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)!.Stop==1);
        var cargo=Inventory(s,truck.CargoInventory);
        Assert.Equal(cargo.Capacity,cargo.OccupiedVolume);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null);
        mid.AdvanceTo(s.Engine.Tick);
        Assert.Equal(mid.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
        Assert.Equal(50,Count(s,shop.InputId,"bread"));
        Assert.Equal(flour,Count(s,shop.InputId,"flour"));
        Replay(s);
        Write("mixed",new {cargo,end=Inventory(s,shop.InputId)});
    }
}

public sealed class PlantWearTests
{
    [Fact]
    public void SimultaneousServiceKeepsEventOrderAfterReorderingTheCheckpoint()
    {
        var s=new GameSession(new(Start("food",4)));
        foreach(long owner in new long[]{1,2}) Import(s,Line(s,owner).InputId,"flour",800,owner);
        foreach(long owner in new long[]{1,2})
            s.Send(new(owner),new(ActionKind.SetProductionEnabled,Enterprise:Line(s,owner).Id,Enabled:true));
        s.Step();
        var saved=s.Engine.CaptureWorld();
        var industry=saved.Industry!;
        var a=SimulationEngine.RestoreCheckpoint(saved);
        var b=SimulationEngine.RestoreCheckpoint(saved with {
            Industry=industry with {Equipment=[..industry.Equipment.Reverse()]}});
        var first=a.HistoryCounts.Events;
        for (int i=0;i<500;i++)
        {
            a.Step();
            b.Step();
        }
        var events=a.EventsSince(first);
        Assert.Contains(events.Where(e=>e.Type=="MaintenanceLow").GroupBy(e=>e.Tick),g=>g.Count()>1);
        Assert.Equal(events.Select(x=>(x.Tick,x.Sequence,x.Type,x.EntityId)),
            b.EventsSince(first).Select(x=>(x.Tick,x.Sequence,x.Type,x.EntityId)));
        Assert.Equal(a.ComputeStateHash(),b.ComputeStateHash());
    }

    [Fact]
    public void FullArrearsAndMaterialRepairUseRealWorkTime()
    {
        var s=new GameSession(new(Start("food",4)));
        var line=Line(s);
        Import(s,line.InputId,"flour",800);
        ConditionView Health()=>s.Engine.Conditions(new(1)).Single(x=>x.Kind=="plant");
        var enabled=new GameAction(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true);
        Denote();
        void Denote()
        {
            Assert.Equal(10000,Health().Condition);
            Assert.All(Health().Parts,x=>Assert.Equal(0,x.Due));
        }
        Do(s,enabled);
        var rows=new List<object>();
        void Mark(string phase)
        {
            var h=Health();
            rows.Add(new {phase,tick=s.Engine.Tick,h.Work,h.Condition,h.Efficiency,h.Warning,h.Parts,
                flour=Count(s,line.InputId,"flour"),bread=Count(s,line.OutputId,"bread"),
                scrap=s.Engine.EventsSince(0).Where(x=>x.Type=="DefectMaterial").Sum(e=>e.Quantity)});
        }
        Until(s,()=>Health().Warning>0,550);
        long due=s.Engine.Tick;
        Mark("firstDebt");
        long warned=s.Engine.EventsSince(0).First(x=>x.Type=="MaintenanceLow").Tick;
        Assert.InRange(due-warned,110,150);
        foreach(var tick in new[]{400,1000,2000,3000,3600,4000})
        {
            s.AdvanceTo(due+tick-1);
            Mark("work-"+tick);
            Assert.Equal(10000-tick*10000/4000,Health().Condition);
        }
        Assert.Equal(20,Health().Efficiency);
        Assert.Contains(s.Engine.EventsSince(0),e=>e.Type=="DefectMaterial");
        Do(s,enabled with {Enabled=false});
        var bay=new InventoryId(Health().Inventory);
        Mark("paused");
        s.AdvanceTo(s.Engine.Tick+200);
        Assert.Equal(0,Health().Condition);
        var debt=Health().Parts.ToArray();
        foreach(var item in debt.Where(p=>p.Due>0))
            Import(s,bay,item.Item,item.Due+1);
        long settled=s.Engine.EventsSince(0).Last(x=>x.Type=="MaintenanceSettled").Tick;
        Mark("supplied");
        var copy=Resume(s);
        s.AdvanceTo(settled+1198);
        Assert.True(Health().Condition<10000);
        s.Step();
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(10000,Health().Condition);
        Mark("restored");
        Do(s,enabled);
        long produced=Line(s).CompletedBatches;
        Until(s,()=>Line(s).CompletedBatches>produced);
        Mark("restart");
        Write("wear",new {warned,due,settled,rows});
        Replay(s);
    }
}
