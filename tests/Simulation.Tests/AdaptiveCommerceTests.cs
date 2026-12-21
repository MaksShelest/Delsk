using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.LiveMarketTests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class AdaptiveCommerceTests
{
    private static EntrepreneurController Agent(long actor=2,string version="V7") =>
        new(new(actor,"grain",Difficulty:NpcDifficulty.Medium),version);

    private static Business View(GameSession s,EntrepreneurController agent) =>
        new(s.Engine.ObserveController(agent.Actor,true),new(agent.Actor.Value,"grain",Difficulty:NpcDifficulty.Medium),agent.Memory);

    private static GameSession Town()
    {
        var d=City(9);
        return new(new(d with {Economy=d.Economy! with {CommerceVersion=1}}));
    }

    [Theory]
    [InlineData(100,10,5,35,15,35)]
    [InlineData(45,10,5,35,15,0)]
    [InlineData(7,10,5,35,15,0)]
    [InlineData(0,0,0,0,0,0)]
    public void SeparateReservesUseEachUnitOnce(long stock,long signed,long project,long own,long buffer,long free)
    {
        var a=InventoryPolicy.Split(stock,signed,project,own,buffer);
        Assert.Equal(stock,a.Production+a.Safety+a.Development+a.Contract+a.Free);
        Assert.Equal(free,a.Free);
        Assert.Equal(Math.Min(stock,signed),a.Contract);
        Assert.Equal(free,a.Liquid(200,150,50));
        Assert.Equal(free+a.Safety,a.Liquid(201,150,50));
    }

    [Fact]
    public void OnlyRepeatedPaidDemandGrowsTargetAndStorageTimeReducesIt()
    {
        var row=new DemandTrace("wood"){Requests=100,Funded=5,Missing=80};
        Assert.Equal(0,row.Target(800,20));
        row.Sold(90,5,200);
        Assert.Equal(0,row.Target(800,20));
        row.Sold(160,6,240);
        long lot=row.Target(800,20);
        Assert.InRange(lot,1,20);
        row.Empty=900;
        Assert.Equal(lot,row.Target(800,20));
        row.Offered=400;
        Assert.InRange(row.Target(800,20),1,lot-1);
        row.Offered=800;
        Assert.Equal(0,row.Target(800,20));
    }

    [Fact]
    public void MarketMemoryBoundedAndOldItemsForgotten()
    {
        var m=Agent().Memory.Trade!;
        for (int i=0;i<1000;i++)
        {
            m.Track("item"+i,i);
            m.Example(i,"test"+i,"item",1,2);
        }
        Assert.Equal(TradeMemory.Limit,m.Goods.Count);
        Assert.Equal(24,m.Examples.Count);
        Assert.True(m.Valid());
        m.Observe(World().Engine.ObserveController(new(2)) with {Tick=5000},800);
        Assert.Empty(m.Goods);
    }

    [Theory]
    [InlineData("V5")]
    [InlineData("V6")]
    [InlineData("V7")]
    public void GenerationAndChecksSurviveLoad(string version)
    {
        var a=Agent(2,version);
        var checkpoint=a.Capture();
        var copy=(EntrepreneurController)AlgorithmPolicies.Restore(checkpoint);
        Assert.Equal(version=="V7",copy.Memory.Trade!=null);
        Assert.Equal(checkpoint.StateJson,copy.Capture().StateJson);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(checkpoint with
            {Kind=version=="V7"?EntrepreneurController.NegotiatorKind:EntrepreneurController.CommerceKind}));
    }

    [Fact]
    public void RejectsExcessiveOrCorruptItinerary()
    {
        var a=Agent();
        a.Memory.Trade!.Route=new("x",Enumerable.Repeat(new Stop(new(),new(ActionKind.Harvest)),13).ToArray(),50);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(a.Capture()));
        a.Memory.Trade.Route=new("x",[new(new(),new(ActionKind.AcceptTrade))],50);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(a.Capture()));
    }

    [Theory]
    [InlineData(200,true)]
    [InlineData(3,false)]
    public void CounterForMoreTimeIsIndividuallyEvaluated(long limit,bool ok)
    {
        var s=World();
        Step(s,Card(s),2);
        Step(s,Ask(s,lead:2));
        var n=Assert.Single(s.Engine.InspectNegotiations());
        var seller=Agent();
        var counter=Broker.Quote(View(s,seller),n,false);
        Assert.Equal(TradeReason.Deadline,counter.TradeReason);
        Assert.True(counter.Terms!.FulfillmentTicks>2);
        Step(s,counter,2);
        var buyer=Agent(1);
        buyer.Memory.Commerce!.Bid=new("wood",2,100,limit,0,99);
        var answer=Broker.Consider(View(s,buyer),s.Engine.InspectNegotiations().Single());
        Assert.Equal(ok?ActionKind.AcceptTrade:ActionKind.RejectTrade,answer.Kind);
        Step(s,answer);
        if (!ok) Assert.Empty(s.Engine.Inspect().DeliveryContracts);
        else
        {
            var signed=Assert.Single(s.Engine.Inspect().DeliveryContracts);
            Assert.Equal(signed.CreatedTick+counter.Terms.FulfillmentTicks,signed.DeadlineTick);
            Step(s,counter,2,false);
        }
    }

    [Fact]
    public void FutureLoadPreventsAcceptingOrderThatWouldRequireRepeatedTrips()
    {
        var s=World();
        Step(s,Card(s),2);
        Step(s,Ask(s));
        var b=View(s,Agent());
        var plan=new Intent("HaulOutput","haul",[new(ActionKind.Transfer,Destination:b.Bag.Id,ItemId:"grain",
            Quantity:b.Bag.Capacity/b.Volume("grain"))],new(1,1,"grain","",1,0,0,1,30,0,1,"","",0,0,[]),null);
        var n=Assert.Single(s.Engine.InspectNegotiations());
        Assert.Equal(TradeReason.Busy,Broker.Quote(b,n,true,plan).TradeReason);
        Assert.Equal(ActionKind.AcceptTrade,Broker.Quote(b,n,false).Kind);
    }

    [Fact]
    public void OpportunityCostRejectsCheapTaskButRushPriceIsPaidByBuyerOnly()
    {
        var s=Town();
        var b=View(s,Agent(1));
        var line=b.Lines.Single();
        b.Lines[0]=line with {Price=100000,Buyers=20,Full=true,Workshop=line.Workshop with {Enabled=true}};
        Assert.True(OwnerCost.Estimate(b,40)>0);
        var other=World();
        Step(other,Card(other),2);
        Step(other,Ask(other,price:1,lead:40));
        var talk=other.Engine.InspectNegotiations().Single();
        Assert.Equal(TradeReason.Cost,Broker.Terms(b,talk,1,40,0,1,0).TradeReason);
        long cash=b.Cash;
        var offer=Broker.Terms(b,talk,4,50,0,100000000,20);
        Assert.Equal(ActionKind.CounterTrade,offer.Kind);
        Assert.True(offer.Terms!.UnitPriceMinor>1);
        Assert.Equal(40,offer.Terms.FulfillmentTicks);
        Assert.Equal(cash,b.Cash);
        Assert.Equal(1,b.Memory.Trade!.Stats.UrgentOffers);
    }

    [Fact]
    public void NegotiationsArePrivateAndRepeatedObservationIsNotAnotherRequest()
    {
        var s=Town();
        Step(s,Card(s,"steel",410),2);
        var buyer=Agent(1);
        var b=View(s,buyer);
        Step(s,new(ActionKind.ProposeTrade,Terms:new(TradeKind.Purchase,new(2),new(1),"steel",1,400,
            Destination:b.Lines[0].Input.Id)));
        var seller=Agent();
        var trace=seller.Memory.Trade!;
        trace.Observe(View(s,seller).O,800);
        trace.Observe(View(s,seller).O,800);
        Assert.Equal(1,trace.Find("steel")!.Requests);
        Step(s,Answer(s.Engine.InspectNegotiations().Single(),ActionKind.CounterTrade) with
            {Terms=s.Engine.InspectNegotiations()[0].Current.Terms with {UnitPriceMinor=410}},2);
        trace.Observe(View(s,seller).O,800);
        Assert.Equal(1,trace.Find("steel")!.Requests);
        var outsider=View(s,Agent(3));
        Assert.Empty(outsider.O.Negotiations);
        outsider.Memory.Trade!.Observe(outsider.O,800);
        Assert.DoesNotContain(outsider.Memory.Trade.Goods,g=>g.Requests>0);
        Assert.DoesNotContain(outsider.O.Inventories,x=>x.Id==b.Bag.Id);
    }

    private static (GameSession Session,EntrepreneurController Agent,List<ActionKind> Actions) Execute(
        GameSession s,EntrepreneurController agent,bool restore,Func<GameSession,EntrepreneurController,bool> done)
    {
        List<ActionKind> kinds=[];
        CommandResult[] feedback=[];
        for (int i=0;i<180;i++)
        {
            var next=agent.Decide(s.Engine.ObserveController(agent.Actor,true),[..feedback]);
            string? id=null;
            if (next.Actions.FirstOrDefault() is {} a)
            {
                kinds.Add(a.Kind);
                id=s.Send(agent.Actor,a);
                agent.CommandSubmitted(id);
                if (restore) agent=EntrepreneurController.Restore(agent.Capture());
            }
            s.Step();
            if (restore && i%5==2) s=Resume(s);
            feedback=id==null?[]:[s.Engine.Result(id)!];
            Assert.All(feedback,x=>Assert.Equal(ResultStatus.Accepted,x.Status));
            var inventory=Inventory(s,Carrier(s,agent.Actor.Value));
            Assert.True(inventory.OccupiedVolume+inventory.ReservedCapacity<=inventory.Capacity);
            if (done(s,agent)) return (s,agent,kinds);
        }
        throw new TimeoutException(string.Join(',',kinds));
    }

    private static GameSession Orders(bool two)
    {
        var d=Definition(true);
        var shop=City().BuildingTypes!.Single(x=>x.Kind==BuildingKind.Shop);
        var s=new GameSession(new(d with {Economy=d.Economy! with {FreeTrade=true,CommerceVersion=1},
            BuildingTypes=[..d.BuildingTypes!.Select(b=>b.Kind==BuildingKind.Shop?shop:b)],
            Buildings=[..d.Buildings!.Select(b=>b.Id==4?b with {Level=2}:b)],MoveTicksPerCell=1,HarvestTicksPerUnit=1}));
        if (two) { Harvest(s,"wood",4,2); Harvest(s,"grain",3,2); }
        foreach (string item in two?new[]{"wood","grain"}:["wood"])
        {
            Step(s,Card(s,item),2);
            Step(s,Ask(s,item=="wood"?4:3,item:item));
            Step(s,Answer(s.Engine.InspectNegotiations().Single(n=>n.Status==NegotiationStatus.Proposed)),2);
        }
        return s;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContractsPhysicallyDeliveredWithDeterministicMidTripResume(bool two)
    {
        var start=Orders(two);
        var fresh=Resume(start);
        bool Done(GameSession s,EntrepreneurController a)=>s.Engine.Inspect().DeliveryContracts.All(x=>x.Status=="Fulfilled");
        var first=Execute(start,Agent(),false,Done);
        var copy=Execute(fresh,Agent(),true,Done);
        Assert.Equal(first.Session.Engine.ComputeStateHash(),copy.Session.Engine.ComputeStateHash());
        Assert.Equal(first.Agent.Capture().StateJson,copy.Agent.Capture().StateJson);
        Assert.Equal(first.Actions,copy.Actions);
        Assert.Equal(two?2:1,copy.Actions.Count(x=>x==ActionKind.PackDelivery));
        if (two) Assert.Equal(1,copy.Actions.Count(x=>x==ActionKind.MoveTo));
        var world=copy.Session.Engine.Inspect();
        Assert.Equal(two?700:400,world.DeliveryContracts.Sum(x=>x.PaidMinor));
        Assert.Equal(world.InitialMoneyMinor+world.ExternalMoneyInMinor-world.ExternalMoneyOutMinor,world.Accounts.Sum(a=>a.BalanceMinor));
        Assert.Equal(two?7:4,Inventory(copy.Session,Warehouse(copy.Session)).Stock.Sum(x=>x.Quantity));
        Assert.Empty(Inventory(copy.Session,Carrier(copy.Session,2)).Stock);
    }

    [Fact]
    public void ContractAndSpeculativeRestockShareOneHarvestButNotOneHold()
    {
        var s=Orders(false);
        var a=Agent();
        var trace=a.Memory.Trade!.Track("wood",s.Engine.Tick);
        trace.Sold(1,3,300);
        trace.Sold(2,3,300);
        bool Done(GameSession town,EntrepreneurController owner) =>
            !town.Engine.Observe(owner.Actor).Participant.Busy &&
            town.Engine.RetailOf(owner.Actor)!.Offers.Any(x=>x.Shelf.Item=="wood" && x.Units>0);
        var result=Execute(s,a,true,Done);
        Assert.Single(result.Actions,k=>k==ActionKind.Harvest);
        Assert.Single(result.Actions,k=>k==ActionKind.PackDelivery);
        Assert.Equal(4,result.Session.Engine.Inspect().DeliveryContracts.Single().DeliveredQuantity);
        var listing=Assert.Single(result.Session.Engine.RetailOf(a.Actor)!.Offers);
        long total=result.Session.Engine.EventsSince(0).Single(e=>e.Type=="HarvestCompleted").Quantity;
        Assert.Equal(total-4,listing.Units);
        Assert.True(listing.Units>0);
        var trader=result.Agent.Memory.Trade!;
        var after=View(result.Session,result.Agent);
        trader.Observe(after.O with {Tick=after.Tick+20},800);
        Assert.Equal(1,trader.Stats.Refilled);
        var shop=result.Session.Engine.Observe(a.Actor).OwnBuildings.Single(x=>x.Kind==BuildingKind.Shop);
        Step(result.Session,Buy(shop,1,"wood",listing.Shelf.Price));
        trader.Observe(View(result.Session,result.Agent).O with {Tick=after.Tick+40},800);
        Assert.Equal(1,trader.Stats.SoldAfter);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DisappearingOptionalPurchaseDoesNotCancelMainUnload(bool disappear)
    {
        var s=World();
        var shop=s.Engine.Observe(new(2)).OwnBuildings.Single(x=>x.Kind==BuildingKind.Shop);
        Harvest(s,"wood",4,2);
        Put(s,shop.InputId,"wood",4,2);
        Step(s,Sale(shop,"wood",50),2);
        Harvest(s,"grain",2);
        var a=Agent(1);
        var b=View(s,a);
        var dest=b.Store(Warehouse(s));
        a.Memory.Trade!.Route=new("test",[
            new(shop.Position,Buy(shop,4,"wood",50) with {Enabled=true},1),
            new(dest.Position,Execution.Transfer(b.Bag,dest,"grain",2)),
            new(dest.Position,Execution.Transfer(b.Bag,dest,"wood",4),1)],s.Engine.Tick+100);
        if (disappear) Step(s,new(ActionKind.SetShelf,Building:shop.Id,ItemId:"wood"),2);
        var result=Execute(s,a,true,(world,agent)=>Inventory(world,dest.Id).Stock.Sum(x=>x.Quantity)==(disappear?2:6));
        Assert.Equal(disappear?1:0,result.Agent.Memory.Trade!.Stats.Skipped);
        Assert.Equal(!disappear,result.Actions.Contains(ActionKind.BuyGoods));
        Assert.Equal(disappear?0:200,result.Session.Engine.ShopTurnoverMinor);
        Assert.Empty(Inventory(result.Session,b.Bag.Id).Stock);
    }

    [Fact]
    public void MixedHarvestRespectsRoomAndSavesMainDeliveryWhenSideRoadFails()
    {
        var s=World();
        var a=Agent();
        var b=View(s,a);
        var dest=b.Store(Warehouse(s,2));
        var timber=b.O.Resources.First(r=>r.ItemId=="wood").Position;
        var grain=b.O.Resources.First(r=>r.ItemId=="grain").Position;
        a.Memory.Trade!.Route=new("bundle",[
            new(timber,new(ActionKind.Harvest,ItemId:"wood",Quantity:3)),
            new(grain,new(ActionKind.Harvest,ItemId:"grain",Quantity:2),1),
            new(dest.Position,Execution.Transfer(b.Bag,dest,"wood",3)),
            new(dest.Position,Execution.Transfer(b.Bag,dest,"grain",2),1)],100);
        var copy=EntrepreneurController.Restore(a.Capture());
        var ok=Execute(Resume(s),copy,true,(world,agent)=>Inventory(world,dest.Id).Stock.Sum(x=>x.Quantity)==5);
        Assert.Equal(2,Inventory(ok.Session,dest.Id).Stock.Length);
        Assert.Equal(2,ok.Actions.Count(x=>x==ActionKind.Harvest));
        a.Memory.Reject(Options.PathKey(grain),"NoPath",b.Tick,120);
        Assert.Equal(long.MaxValue,Routing.Detour(b,timber,grain,dest.Position));
        var fallback=Execute(s,a,false,(world,agent)=>Inventory(world,dest.Id).Stock.Sum(x=>x.Quantity)==3);
        Assert.Single(fallback.Actions,k=>k==ActionKind.Harvest);
        Assert.Equal(1,a.Memory.Trade.Stats.Skipped);
        Assert.False(a.Memory.Avoid(Options.PathKey(grain),1000));
    }

    [Fact]
    public void NoPathAfterSubmissionHasOneRetryBarrier()
    {
        var s=World();
        var a=Agent();
        var b=View(s,a);
        var site=b.O.Resources.First(r=>r.ItemId=="wood").Position;
        var trade=a.Memory.Trade!;
        trade.Route=new("haul",[new(site,new(ActionKind.Harvest,ItemId:"wood",Quantity:1))],200);
        var next=trade.Route.Next(b.O,a.Memory,b.Settings)!;
        Assert.Equal(ActionKind.MoveTo,next.Kind);
        Assert.Null(trade.Route.Next(b.O,a.Memory,b.Settings));
        string id=s.Send(a.Actor,next with {Target=new(-1,-1)});
        s.Step();
        var result=s.Engine.Result(id)!;
        Assert.Equal(ResultStatus.Rejected,result.Status);
        trade.Route.Feedback(b.O,a.Memory,next,result,b.Settings);
        Assert.Null(trade.Route);
        Assert.True(a.Memory.Avoid(Options.PathKey(site),b.Tick));
        Assert.Equal(1,trade.Stats.Replanned);
        Assert.True(trade.NextDispatch>b.Tick);
    }
    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(false, false, true, false)]
    public void InsertionAccountsForCapacityDetourAndAblation(bool full,bool blocked,bool separate,bool combine)
    {
        // Изолированная оценка маршрута. Реальное исполнение двух погрузок проверяется выше.
        var s=Town();
        var a=Agent(1);
        a.Memory.Trade!.SeparateTrips=separate;
        var b=View(s,a);
        var l=Assert.Single(b.Lines);
        var home=l.Input;
        var pickup=b.O.Resources.First(r=>r.Position!=home.Position && b.Travel(home.Position,r.Position)<100000);
        var second=b.O.Map.Items.Where(i=>i.Id!=pickup.ItemId).MinBy(i=>i.UnitVolume)!;
        Intent Load(string item,long q,Cell at) => new("Harvest",item,
            [new(ActionKind.MoveTo,Target:at),new(ActionKind.Harvest,ItemId:item,Quantity:q),
             new(ActionKind.MoveTo,Target:home.Position),Execution.Transfer(b.Bag,home,item,q)],
             new(l.Id,1,item,"MissingInput",q,0,0,100000,100,0,1,"","",0,0,[]),null);
        var first=b.O.Map.Items.Where(i=>i.Id!=second.Id).MinBy(i=>i.UnitVolume)!;
        long units=full?Flow.Ceil(b.Bag.Capacity,first.UnitVolume):1;
        var main=Load(first.Id,units,pickup.Position);
        var extra=Load(second.Id,1,pickup.Position);
        if (blocked) b.Memory.Reject(Options.PathKey(pickup.Position),"NoPath",b.Tick,120);
        var plan=Routing.Combine(b,main,[main,extra]);
        Assert.Equal(combine,plan!=null);
        if (plan==null) return;
        Assert.Equal(new[]{0,1,0,1},plan.Stops.Select(x=>x.Group));
        Assert.True(a.Memory.Trade.Stats.SavedEstimate>0);
        Assert.True(plan.Valid());
    }

    [Fact]
    public void UnaffordableDetourCannotDisplaceFirstDeadline()
    {
        var s=Orders(true);
        var a=Agent();
        var b=View(s,a);
        var first=b.O.OwnDeliveryContracts[0] with {DeadlineTick=b.Tick+2};
        var second=b.O.OwnDeliveryContracts[1];
        var urgent=new Business(b.O with {OwnDeliveryContracts=[first,second]},b.Settings,b.Memory);
        var action=Routing.Dispatch(urgent,first);
        Assert.Equal(ActionKind.PackDelivery,action!.Kind);
        Assert.Equal(first.Id,action.ContractId);
        Assert.All(a.Memory.Trade!.Route!.Stops,x=>Assert.Equal(first.Id,x.Order));
    }

    [Fact]
    public void ReturnLoadUsesOnlyCapacityThatHasActuallyBeenReleased()
    {
        var s=World();
        Harvest(s,"wood",1,2);
        var a=Agent();
        var b=View(s,a);
        var home=b.Store(Warehouse(s,2));
        var site=b.O.Resources.Single(r=>r.ItemId=="grain").Position;
        var tour=new Tour("return",[
            new(home.Position,Execution.Transfer(b.Bag,home,"wood",1)),
            new(site,new(ActionKind.Harvest,ItemId:"grain",Quantity:2),1),
            new(home.Position,Execution.Transfer(b.Bag,home,"grain",2),1)],b.Tick+90);
        a.Memory.Trade!.Route=tour;
        var result=Execute(s,a,true,(world,agent)=>Inventory(world,home.Id).Stock.Sum(x=>x.Quantity)==3);
        Assert.Equal(new[]{ActionKind.Transfer,ActionKind.Harvest,ActionKind.Transfer},
            result.Actions.Where(x=>x!=ActionKind.MoveTo));
        Assert.Empty(Inventory(result.Session,b.Bag.Id).Stock);
    }

    [Fact]
    public void WhenCarrierIsReservedProposalWaitsForReleaseAndIsAcceptedOnce()
    {
        var s=World();
        Step(s,Card(s),2);
        Step(s,Ask(s));
        var agent=Agent();
        var b=View(s,agent);
        var plan=new Intent("HaulOutput","haul",[new(ActionKind.Transfer,Destination:b.Bag.Id,ItemId:"grain",
            Quantity:b.Bag.Capacity/b.Volume("grain"))],new(1,1,"grain","",1,0,0,1,30,0,1,"","",0,0,[]),null);
        Assert.Null(Broker.Next(b.O,b.Settings,b.Memory,true,plan));
        Assert.Empty(s.Engine.Inspect().DeliveryContracts);
        s.AdvanceTo(b.Tick+b.Settings.DecisionIntervalTicks);
        var free=View(s,agent);
        var action=Broker.Next(free.O,free.Settings,agent.Memory,false);
        Assert.Equal(ActionKind.AcceptTrade,action!.Kind);
        Step(s,action,2);
        Assert.Single(s.Engine.Inspect().DeliveryContracts);
    }

    [Fact]
    public void ActiveWorkshopKeepsOneKitAndIgnoresPhysicallyReservedItems()
    {
        var b=View(Town(),Agent(1));
        var line=b.Lines.Single();
        var part=line.Recipe.Ingredients.First();
        var item=part.ItemId;
        // Проверяем проекцию склада. Три уже оплаченные единицы недоступны.
        long quantity=part.Quantity+5;
        var store=line.Input with { Stock=[new(item,quantity,3)],OccupiedVolume=quantity*b.Volume(item) };
        var view=b.O with {Inventories=[..b.O.Inventories.Select(x=>x.Id==store.Id?store:x)]};
        var trader=new Business(view,b.Settings,b.Memory);
        trader.Lines[0]=trader.Lines[0] with {Workshop=line.Workshop with {Enabled=true},Buyers=0,Paid=0};
        var allocated=InventoryPolicy.Evaluate(trader,item);
        Assert.Equal(part.Quantity,allocated.Production);
        Assert.Equal(2,allocated.Free);
        Assert.Equal(0,allocated.Contract);
        Assert.Equal(part.Quantity,Business.Free(store,item)-allocated.Free);
    }

    [Fact]
    public void EmptyShopWithPaidHistoryCanReceiveNewStockButAnUnsoldLotExpires()
    {
        var s=World();
        var b=View(s,Agent());
        var t=b.Memory.Trade!.Track("wood",b.Tick);
        t.Sold(1,3,300);
        Assert.Null(Replenishment.Lot(b,"wood",8,b.Bag.Capacity,0,0));
        t.Sold(50,3,300);
        var lot=Replenishment.Lot(b,"wood",8,b.Bag.Capacity,0,0);
        Assert.NotNull(lot);
        Assert.True(lot.Quantity>0);
        Assert.Equal(ActionKind.SetShelf,lot.Publish!.Kind);
        t.Offered=b.Memory.Market!.Window;
        Assert.Null(Replenishment.Lot(b,"wood",8,b.Bag.Capacity,0,0));
    }

    [Fact]
    public void ContractAgreedWhileTravellingPreemptsUnsentShelfTransfer()
    {
        var s=Orders(false);
        Harvest(s,"wood",4,2);
        var a=Agent();
        var b=View(s,a);
        var shop=b.Store(b.O.Buildings.First(x=>x.Kind==BuildingKind.Shop).InputId);
        var plan=new Intent("StockShelf","sale",[Execution.Transfer(b.Bag,shop,"wood",4)],
            new(1,1,"wood","",4,0,0,1,30,0,1,"","",0,0,[]),null);
        var checkpoint=a.Capture();
        var state=System.Text.Json.JsonSerializer.Deserialize<EntrepreneurState>(checkpoint.StateJson,SimulationJson.Options)!;
        state.Active=plan;
        a=EntrepreneurController.Restore(checkpoint with
            {StateJson=System.Text.Json.JsonSerializer.Serialize(state,SimulationJson.Options)});
        var completed=Execute(s,a,true,(world,_)=>world.Engine.Inspect().DeliveryContracts.Single().Status=="Fulfilled");
        Assert.Equal(ActionKind.PackDelivery,completed.Actions[0]);
        Assert.Empty(Inventory(completed.Session,shop.Id).Stock);
        Assert.Equal(4,Inventory(completed.Session,Warehouse(completed.Session)).Stock.Sum(x=>x.Quantity));
        Assert.Single(completed.Agent.Memory.Trade!.Examples,e=>e.Event=="ProtectOrder");
    }
}
