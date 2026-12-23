using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.LiveMarketTests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class EnterpriseTests
{
    private static EntrepreneurController Agent(string version="V8",long id=1) =>
        new(new(id,"wood",Difficulty:NpcDifficulty.Medium),version);

    private static Business View(GameSession s,EntrepreneurController a) =>
        new(s.Engine.ObserveController(a.Actor,true),new(a.Actor.Value,"wood",Difficulty:NpcDifficulty.Medium),a.Memory);

    private static GameSession Mill(bool small=false,int level=1)
    {
        var d=City(9);
        return new(new(d with
        {
            Economy=d.Economy! with {CommerceVersion=1},
            BuildingTypes=[..d.BuildingTypes!.Select(t=>t.Id=="woodworking" && small ?
                t with {Levels=[..t.Levels.Select(x=>x.Level==1?x with {OutputCapacity=24}:x)]}:t)],
            Buildings=[..d.Buildings!.Select(b=>b.Id==8?b with {TypeId="woodworking"}:
                b.OwnerId==1 && b.TypeId=="shop"?b with {Level=level}:b)]
        }));
    }

    private static (GameSession Session,EntrepreneurController Agent,List<GameAction> Sent) Execute(
        GameSession s,EntrepreneurController a,int ticks,bool restore=false,
        Func<GameSession,EntrepreneurController,bool>? done=null)
    {
        List<GameAction> sent=[];
        CommandResult[] replies=[];
        for (int i=0;i<ticks;i++)
        {
            var decision=a.Decide(s.Engine.ObserveController(a.Actor,true),[..replies]);
            string? id=null;
            if (decision.Actions.FirstOrDefault() is {} action)
            {
                sent.Add(action);
                id=s.Send(a.Actor,action);
                a.CommandSubmitted(id);
                if (restore) a=EntrepreneurController.Restore(a.Capture());
            }
            s.Step();
            if (restore && i==3) s=Resume(s);
            replies=id==null?[]:[s.Engine.Result(id)!];
            if (done?.Invoke(s,a)==true) break;
        }
        return (s,a,sent);
    }

    private static GameSession Blocked(bool waiting)
    {
        var s=Mill(true);
        var l=View(s,Agent()).Lines.Single();
        for (int n=0;n<2;n++) Industry17Tests.Import(s,l.Output.Id,"plank",6);
        var supplier=Stock(s,2,"plank",1);
        if (waiting) Step(s,Buy(supplier,1,"plank"));
        var desk=View(s,Agent());
        for (int i=0;i<180 && !desk.Orders("plank").Any();i++) { s.Step(); desk=View(s,Agent()); }
        Assert.True(desk.Lines.Single().Full);
        Assert.NotEmpty(desk.Orders("plank"));
        return s;
    }

    [Fact]
    public void ForecastUsesRepeatedPaymentsNotRepeatedReadsOrUnfundedNeed()
    {
        var a=Agent("V9");
        var b=View(Mill(),a);
        var forecast=a.Memory.Forecast!;
        var sales=new ConsumerFlow("plank",Demand:11,ImportUnits:8,ImportDeals:1,NoMoney:3);
        RetailView Read(long t,int periods,long paid) => b.O.Retail! with
        {
            ConsumerSignals=[new(t,periods,sales with {ImportDeals=paid,ImportUnits=8*paid},0,null,null,220,null,null,0)]
        };
        var first=Read(100,1,1);
        forecast.Observe(first);
        var signal=forecast.Estimate(b,"plank");
        forecast.Observe(first);
        Assert.Equal(1,Assert.Single(forecast.Windows).Evidence);
        for (int i=2;i<=5;i++) forecast.Observe(Read(100*i,i,i));
        var stable=forecast.Estimate(b,"plank");
        Assert.True(stable.Confidence>signal.Confidence);
        Assert.True(signal.Confidence<forecast.Settings.ConfidencePercent);
        Assert.True(stable.Confidence>=forecast.Settings.ConfidencePercent);
        Assert.Equal(800,Assert.Single(forecast.Windows).Rate100);
        Assert.Equal(a.Capture().StateJson,EntrepreneurController.Restore(a.Capture()).Capture().StateJson);
        forecast.Observe(Read(600,1,0));
        Assert.Equal(0,Assert.Single(forecast.Windows).Evidence);
    }

    [Fact]
    public void ForecastDeduplicatesSpotAndAddsAnotherBuyerUntilDeadline()
    {
        var b=View(Mill(),Agent("V9"));
        var retail=b.O.Retail! with {ConsumerOrders=[new(17,0,"plank",12,11,1000,100,1,90)]};
        var spot=new Business(b.O with {Retail=retail},b.Settings,b.Memory).Outlook("plank");
        Assert.Equal(10,spot.Volume(90));
        Assert.Equal(0,spot.Volume(91));
        var sustained=spot with {City=7,Business=2,OwnRate=3};
        Assert.Equal(12,sustained.Volume(89));
        Assert.Equal(9,sustained.Volume(91));
        Assert.Equal(6,sustained.Target(91,100,100,20,3));
        Assert.Equal(0,sustained.Target(91,100,100,20,9));
    }

    [Fact]
    public void MarginAfterDeliveryCanFavorEitherChannel()
    {
        var rules=View(Mill(),Agent("V9")).O.Economics!.Industry;
        SaleComparison Sale(long price,long travel,long export) =>
            OpportunityPolicy.Compare(rules,0,false,10,price,export,10,travel,100,25,24000,95);
        Assert.True(Sale(160,20,1000).Gain>0);
        Assert.True(Sale(100,20,1600).Gain<0);
        Assert.True(Sale(110,1200,0).Gain<0);
        Assert.InRange(OpportunityPolicy.Ask(100,200,90,0,0,0,0),101,200);
        Assert.True(OpportunityPolicy.Ask(100,200,90,1,150,1,2)<150);
        Assert.Equal(52,OpportunityPolicy.Ask(100,52,90,0,0,0,0));
    }

    [Fact]
    public void ReserveAndDeliveredCostLimitTrade()
    {
        var stock=InventoryPolicy.Split(20,2,3,7,5);
        Assert.Equal(3,stock.Free);
        Assert.Equal(8,stock.Liquid(300,100,50));
        var terminal=new SourceOffer(0,10,100,20,70,0);
        var nearby=new SourceOffer(3,10,102,5,0,0);
        Assert.True(nearby.Beats(terminal));
        Assert.False((nearby with {Price=130}).Beats(terminal));
        Assert.False((nearby with {Penalty=250}).Beats(terminal));
        Assert.Throws<ArgumentException>(()=>new ForecastSettings(0).Validate());
        Assert.Throws<ArgumentException>(()=>new ForecastSettings(3,96).Validate());
    }

    [Fact]
    public void OpportunityControllerSurvivesMidCommandRestore()
    {
        var first=Execute(Mill(),Agent("V9"),75);
        var resumed=Execute(Mill(),Agent("V9"),75,true);
        Assert.NotEmpty(first.Sent);
        Assert.Equal(first.Sent,resumed.Sent);
        Assert.Equal(first.Session.Engine.ComputeStateHash(),resumed.Session.Engine.ComputeStateHash());
        Assert.Equal(first.Agent.Capture().StateJson,resumed.Agent.Capture().StateJson);
    }

    [Theory]
    [InlineData(true,"V7",false)]
    [InlineData(false,"V7",true)]
    [InlineData(true,"V8",true)]
    [InlineData(false,"V8",true)]
    public void FullOutputAndOpenReceiptAreIndependent(bool waiting,string version,bool canSell)
    {
        var s=Blocked(waiting);
        var b=View(s,Agent(version));
        var options=new Options(b,null);
        Sales.Generate(b,options,b.Lines.Single(),"plank");
        Assert.Equal(canSell,options.Candidates.Any(x=>x.Goal=="HaulOutput"));
    }

    [Fact]
    public void FullMillReleasesSpaceAndCollectsPaidBoardAfterReplanning()
    {
        var s=Blocked(true);
        var a=Agent();
        var output=View(s,a).Lines.Single().Output;
        var receipt=Assert.Single(s.Engine.RetailOf(a.Actor)!.Waiting);
        a.Memory.Reject(Options.PathKey(receipt.Position),"NoPath",s.Engine.Tick,30);
        var run=Execute(s,a,500,true,(world,agent)=>world.Engine.RetailOf(agent.Actor)!.Waiting.Length==0 &&
            Inventory(world,output.Id).OccupiedVolume<output.OccupiedVolume);
        Assert.Empty(run.Session.Engine.RetailOf(a.Actor)!.Waiting);
        Assert.True(Inventory(run.Session,output.Id).OccupiedVolume<output.OccupiedVolume);
        Assert.Contains(run.Sent,x=>x.Kind==ActionKind.Transfer && x.Source.Value==receipt.Inventory);
        Assert.DoesNotContain(run.Sent,x=>x.Kind==ActionKind.BuyGoods && x.ItemId==receipt.Item);
    }

    private static GameSession Purchased()
    {
        var s=World();
        Harvest(s,"plank",4,2);
        var shop=s.Engine.Observe(new(2)).OwnBuildings.First(b=>b.Kind==BuildingKind.Shop);
        Put(s,shop.InputId,"plank",4,2);
        Step(s,Sale(shop,"plank"),2);
        Step(s,Buy(shop,4,"plank"));
        return s;
    }

    [Fact]
    public void PaidPickupSurvivesCheckpointWithoutNewPayment()
    {
        var s=Purchased();
        var money=s.Engine.Inspect().Accounts.Select(x=>x.BalanceMinor).ToArray();
        var result=Execute(s,Agent(),28,true);
        Assert.Empty(result.Session.Engine.RetailOf(new(1))!.Waiting);
        Assert.Equal(4,Fixtures.Count(result.Session,Warehouse(s),"plank"));
        Assert.Equal(money,result.Session.Engine.Inspect().Accounts.Select(x=>x.BalanceMinor));
        Assert.DoesNotContain(result.Sent,x=>x.Kind==ActionKind.BuyGoods);
        Assert.Equal(4,result.Agent.Memory.Enterprise!.Stats.Collected);
    }

    [Fact]
    public void PickupTaskReturnsWhenRetryBarrierEnds()
    {
        var s=Purchased();
        var a=Agent();
        var r=s.Engine.RetailOf(a.Actor)!.Waiting.Single();
        a.Memory.Reject(Options.PathKey(r.Position),"NoPath",s.Engine.Tick,40);
        var delayed=Execute(s,a,9);
        Assert.Empty(delayed.Sent);
        Assert.Equal("Route",a.Memory.Enterprise!.PickupDelay);
        var run=Execute(Resume(s),EntrepreneurController.Restore(a.Capture()),35,true);
        Assert.Empty(run.Session.Engine.RetailOf(a.Actor)!.Waiting);
        Assert.Single(run.Sent,x=>x.Kind==ActionKind.MoveTo && x.Target==r.Position);
    }

    [Fact]
    public void SameReceiptCommandsAndBalancesWithResume()
    {
        var s=Purchased();
        var copy=Resume(s);
        var first=Execute(s,Agent(),31);
        var second=Execute(copy,Agent(),31,true);
        Assert.Equal(first.Sent,second.Sent);
        Assert.Equal(first.Session.Engine.ComputeStateHash(),second.Session.Engine.ComputeStateHash());
        Assert.Equal(first.Agent.Capture().StateJson,second.Agent.Capture().StateJson);
    }

    [Fact]
    public void OwnStockIsCollectedAndPhysicallyUnloadedWithoutRepurchase()
    {
        var s=Mill();
        var agent=Agent();
        var view=View(s,agent);
        var shop=view.O.Buildings.First(x=>x.Kind==BuildingKind.Shop);
        Industry17Tests.Import(s,shop.InputId,"wood",6);
        view=View(s,agent);
        var l=view.Lines.Single();
        var options=new Options(view,null);
        Supply.Source(view,options,l,l.Input,"wood",6,"Buffer",10000,false,0,500);
        var plan=Assert.Single(options.Candidates,x=>x.Goal=="OwnSupply");
        Assert.DoesNotContain(options.Candidates,x=>x.Goal is "BuyImport" or "BuyLocal");
        foreach (var step in plan.Steps) { Step(s,step); Idle(s); }
        Assert.Equal(0,Fixtures.Count(s,shop.InputId,"wood"));
        Assert.Equal(6,Fixtures.Count(s,l.Input.Id,"wood"));
        Assert.Equal(0,Fixtures.Count(s,view.Bag.Id,"wood"));
    }

    [Fact]
    public void SupplyConsidersTripBeforeLastKitIsExhausted()
    {
        var s=Mill();
        var view=View(s,Agent());
        var l=view.Lines.Single();
        var qty=l.Recipe.Ingredients.Single().Quantity;
        var input=l.Input with {Stock=[new("wood",qty,0)],OccupiedVolume=qty*view.Volume("wood")};
        var demand=l with {Input=input,Buyers=144,Full=false,Price=1000,BatchCost=10,Blocker="Working"};
        var n=Assert.Single(Flow.Needs(view,[demand]));
        Assert.True(n.Deadline>0 && n.Deadline<=n.Lead);
        Assert.True(n.Missing>0);
        Assert.Equal(1,Assert.Single(view.Memory.Enterprise!.Supply).Kits);
    }

    [Theory]
    [InlineData(0,0)]
    [InlineData(5,1)]
    [InlineData(10,2)]
    public void ForecastUsesRecipeQuantitiesNotFixedDurations(int stock,int covered)
    {
        long due=Flow.Deadline([(7,31,5)],stock);
        Assert.Equal(7+covered*31,due);
    }

    [Theory]
    [InlineData(0,1)]
    [InlineData(1,2)]
    [InlineData(3,4)]
    public void ComplexKitDoesNotAccumulateOneIngredient(int coke,long kits)
    {
        var b=View(Mill(),Agent());
        var l=b.Lines.Single();
        var r=b.O.Map.Recipes.First(x=>x.Id=="smelt_steel");
        long units=coke*r.Ingredients.Single(x=>x.ItemId=="coke").Quantity;
        l=l with {Recipe=r,Input=l.Input with {Stock=[new("coke",units,0)]}};
        long expected=coke==0 && !Flow.CanObtain(b,"coke")?0:kits;
        Assert.Equal(expected,Provision.Balanced(b,l,"iron_ore",10));
    }

    [Fact]
    public void ReserveAndProductionKitCannotBeTestedOnShelf()
    {
        var b=View(Mill(),Agent());
        var l=b.Lines.Single();
        var input=l.Input with {Stock=[new("wood",18,4)],OccupiedVolume=36};
        var view=new Business(b.O with {Inventories=[..b.O.Inventories.Select(x=>x.Id==input.Id?input:x)]},
            b.Settings,b.Memory);
        Assert.Equal(0,Assortment.FreeStock(view,input,"wood"));
        Assert.Equal(14,Business.Free(input,"wood"));
    }

    [Fact]
    public void RepeatedNoSalesNeedNewEvidenceEvenAfterShortHistoryExpires()
    {
        var row=new MarketEvidence("coke"){At=5000,Misses=5,LastLot=4,Exposure=3900,Price=100,Competitors=1};
        Assert.Null(row.Rationale(11000,100,0,1,0,800,700));
        Assert.Equal("NewPrice",row.Rationale(11000,90,0,1,0,800,700));
        Assert.Equal("NewDemand",row.Rationale(11000,100,2,1,1,800,700));
        Assert.Equal("SupplyChanged",row.Rationale(11000,100,0,0,0,800,700));
    }

    [Theory]
    [InlineData(1,true)]
    [InlineData(4,false)]
    public void LongerFailureSeriesLowersPriority(int failures,bool permit)
    {
        var row=new MarketEvidence("grain"){At=100,Misses=failures,LastLot=1,Price=100,Exposure=800*failures};
        Assert.Equal(permit,row.Rationale(9000,100,0,0,0,800,700)!=null);
    }

    [Fact]
    public void SuccessfulTrialIsPromotedOnActualBuyerPayment()
    {
        var s=World();
        Harvest(s,"grain",3,2);
        var a=Agent(id:2);
        var shop=s.Engine.Observe(a.Actor).OwnBuildings.Single(x=>x.Kind==BuildingKind.Shop);
        Step(s,Sale(shop,"grain",200),2);
        a.Memory.Market!.Active=new(shop.Id.Value,"grain",3,200,0,0,s.Engine.Tick,50,1000,true);
        Put(s,shop.InputId,"grain",3,2);
        a.Memory.Observe(s.Engine.ObserveController(a.Actor,true));
        Step(s,Buy(shop,3,"grain",200));
        a.Memory.Observe(s.Engine.ObserveController(a.Actor,true));
        Assert.Equal(1,a.Memory.Enterprise!.Stats.Promoted);
        Assert.Equal(1,a.Memory.Market.Stats.Success);
        var row=Assert.Single(a.Memory.Enterprise.Evidence);
        Assert.Equal(3,row.Sold);
        Assert.True(row.Profit>0);
        Assert.Equal("Paid",row.Rationale(s.Engine.Tick,200,0,0,0,800,700));
    }

    [Fact]
    public void ProvenGoodIsRefilledAndOnlyActualReceiptsCount()
    {
        var b=View(World(),Agent(id:2));
        var trace=b.Memory.Trade!.Track("grain",b.Tick);
        trace.Sold(1,4,400);
        trace.Sold(21,4,400);
        var lot=Replenishment.Lot(b,"grain",9,20,0,0);
        Assert.NotNull(lot);
        Assert.InRange(lot.Quantity,1,9);
        Assert.Null(Replenishment.Lot(b,"grain",9,20,0,200));
        trace.Offered=800;
        Assert.Null(Replenishment.Lot(b,"grain",9,20,0,0));
    }

    [Fact]
    public void DeferredQuoteExcludesPreviouslyCommittedTimeFromNewCost()
    {
        var s=World();
        Step(s,Card(s),2);
        Step(s,Ask(s));
        var b=View(s,Agent(id:2));
        var n=s.Engine.InspectNegotiations().Single();
        var plan=new Intent("OwnSupply","haul",[new(ActionKind.MoveTo,Target:new(3,0))],
            new(1,1,"grain","",1,0,0,1,180,0,1,"","",0,0,[]),null);
        var offer=Broker.Quote(b,n,true,plan);
        Assert.Equal(ActionKind.CounterTrade,offer.Kind);
        Assert.True(offer.Terms!.FulfillmentTicks>=180);
        Assert.Equal(1,b.Memory.Enterprise!.Stats.Delayed);
        Step(s,offer,2);
        Assert.Empty(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal(2,s.Engine.InspectNegotiations().Single().Revisions.Length);
    }

    [Fact]
    public void ImpossibleContractIsDeclined()
    {
        var s=World();
        Step(s,Card(s),2);
        Step(s,Ask(s));
        var b=View(s,Agent(id:2));
        var n=s.Engine.InspectNegotiations().Single();
        var plan=new Intent("OwnSupply","haul",[new(ActionKind.MoveTo,Target:new(4,0))],
            new(1,1,"grain","",1,0,0,1,CommerceV1.MaxLead,0,1,"","",0,0,[]),null);
        var action=Broker.Quote(b,n,true,plan);
        Assert.Equal(ActionKind.RejectTrade,action.Kind);
        Step(s,action,2);
        Assert.Empty(s.Engine.Inspect().DeliveryContracts);
    }

    [Theory]
    [InlineData("V5")]
    [InlineData("V6")]
    [InlineData("V7")]
    [InlineData("V8")]
    public void VersionedStateAndBoundedRecovery(string version)
    {
        var a=Agent(version);
        var captured=a.Capture();
        Assert.Equal(captured.StateJson,EntrepreneurController.Restore(captured).Capture().StateJson);
        Assert.Equal(version=="V8",captured.StateJson.Contains("\"enterprise\":",StringComparison.Ordinal));
        if (version!="V8") return;
        var ops=a.Memory.Enterprise!;
        for (int i=0;i<500;i++)
        {
            ops.Note(i,i.ToString(),"wood",1,1);
            a.Memory.Reject(i.ToString(),"NoPath",i,30);
        }
        Assert.Equal(24,ops.Examples.Count);
        Assert.Equal(32,a.Memory.Failures.Count);
        Assert.True(a.Capture().StateJson.Length<15000);
        ops.Examples.Add(new(1,"Extra","",1,0,""));
        Assert.Throws<CheckpointException>(()=>EntrepreneurController.Restore(a.Capture()));
    }

    [Fact]
    public void ContractAndFreeLotShareTripWithoutSharingReserves()
    {
        var s=World();
        Step(s,Card(s),2);
        Step(s,Ask(s));
        Step(s,Answer(s.Engine.InspectNegotiations().Single()),2);
        var a=Agent(id:2);
        var trace=a.Memory.Trade!.Track("wood",s.Engine.Tick);
        trace.Sold(1,3,300);
        trace.Sold(2,3,300);
        var result=Execute(s,a,100,true,(town,owner)=>!town.Engine.Observe(owner.Actor).Participant.Busy && town.Engine.RetailOf(owner.Actor)!.Offers.Any(x=>x.Units>0));
        Assert.Single(result.Sent,x=>x.Kind==ActionKind.PackDelivery);
        long q=Assert.Single(result.Sent,x=>x.Kind==ActionKind.Harvest).Quantity;
        Assert.True(q>4);
        Assert.Equal(4,result.Session.Engine.Inspect().DeliveryContracts.Single().DeliveredQuantity);
        Assert.Equal(q-4,result.Session.Engine.RetailOf(a.Actor)!.Offers.Single().Units);
        Assert.Equal(4,Fixtures.Count(result.Session,Warehouse(s),"wood"));
    }

    private static Intent Lot(Business b,ControllerInventory source,string item)
    {
        var building=b.O.Buildings.First(x=>x.Kind==BuildingKind.Shop);
        var store=b.Store(building.InputId);
        return new("Trial","test-"+item,[
            new(ActionKind.SetShelf,Building:building.Id,ItemId:item,Enabled:true,UnitPriceMinor:200),
            ..Execution.At(b.O.Participant.Position,source.Position,Execution.Transfer(source,b.Bag,item,2)),
            ..Execution.At(source.Position,store.Position,Execution.Transfer(b.Bag,store,item,2))],
            new(1,1,item,"Explore",2,10000,100,400,40,0,1,"","",0,0,[]),null);
    }

    [Fact]
    public void TwoPhysicalLotsOneShopVisitAndTwoObservedTrials()
    {
        var d=Definition(true);
        var shop=City().BuildingTypes!.Single(x=>x.Kind==BuildingKind.Shop);
        var s=new GameSession(new(d with {Economy=d.Economy! with {FreeTrade=true,CommerceVersion=1},
            BuildingTypes=[..d.BuildingTypes!.Select(b=>b.Kind==BuildingKind.Shop?shop:b)],
            Buildings=[..d.Buildings!.Select(b=>b.Id==4?b with {Level=2}:b)],MoveTicksPerCell=1,HarvestTicksPerUnit=1}));
        var store=Warehouse(s,2);
        foreach (var item in new[]{"wood","grain"})
        {
            Harvest(s,item,2,2);
            Put(s,store,item,2,2);
        }
        var a=Agent(id:2);
        var state=JsonSerializer.Deserialize<EntrepreneurState>(a.Capture().StateJson,SimulationJson.Options)!;
        var b=new Business(s.Engine.ObserveController(a.Actor,true),state.Settings,state.Memory);
        var first=Lot(b,b.Store(store),"wood");
        var second=Lot(b,b.Store(store),"grain");
        b.Memory.Market!.Selected(b,first);
        state.Active=Assortment.Pair(b,first,[first,second]);
        Assert.NotNull(b.Memory.Market.Companion);
        var restored=EntrepreneurController.Restore(a.Capture() with
            {StateJson=JsonSerializer.Serialize(state,SimulationJson.Options)});
        var run=Execute(s,restored,45,true);
        Assert.Equal(2,run.Agent.Memory.Market!.Stats.Started);
        Assert.Equal(1,run.Agent.Memory.Enterprise!.Stats.JointLots);
        var offers=run.Session.Engine.RetailOf(a.Actor)!.Offers;
        Assert.Equal(2,offers.Length);
        Assert.All(offers,x=>Assert.Equal(2,x.Units));
        Assert.Single(run.Sent,x=>x.Kind==ActionKind.MoveTo && x.Target==offers[0].Position);
        Assert.Empty(Inventory(run.Session,store).Stock);
    }

    [Fact]
    public void RotatingExpiredSlotActuallyReturnsStock()
    {
        var s=World();
        var shop=s.Engine.Observe(new(2)).OwnBuildings.First(x=>x.Kind==BuildingKind.Shop);
        Harvest(s,"grain",2,2);
        Put(s,shop.InputId,"grain",2,2);
        Step(s,Sale(shop,"grain"),2);
        var b=View(s,Agent(id:2));
        b.Memory.Trade!.Track("grain",b.Tick).Offered=b.Memory.Market!.Window;
        var options=new Options(b,null);
        Assortment.Rotate(b,options,shop.Id.Value,"wood",4);
        foreach (var step in Assert.Single(options.Candidates).Steps) { Step(s,step,2); Idle(s,2); }
        Step(s,Sale(shop,"wood"),2);
        Assert.Equal("wood",Assert.Single(s.Engine.RetailOf(new(2))!.Offers).Shelf.Item);
        Assert.Equal(2,Fixtures.Count(s,Carrier(s,2),"grain"));
    }

    [Fact]
    public void LongWaitTriggersReviewWithoutForcingAnAction()
    {
        var b=View(Mill(),Agent());
        var ops=b.Memory.Enterprise!;
        ops.ProgressAt=b.Tick;
        ops.Since=900;
        ops.Begin(b);
        var result=new Options(b,null).Select(b.Tick+5);
        Assert.Empty(result.Item1.Steps);
        Assert.Equal(1,ops.Stats.Episodes);
        Assert.Equal(1,ops.Stats.Waiting);
        Assert.Equal(0,ops.Stats.Recovered);
        Assert.False(string.IsNullOrEmpty(Assert.Single(ops.Stalls).Reason));
        ops.Begin(b);
        Assert.False(ops.Reviewing);
    }

    [Fact]
    public void FailedRouteUsesLongerBackoffWithoutPermanentBan()
    {
        var m=Agent().Memory;
        var key=Options.PathKey(new(2,0));
        m.Reject(key,"NoPath",10,40);
        long first=m.Failures[0].Until-10;
        m.Reject(key,"NoPath",100,40);
        Assert.True(m.Avoid(key,100+first));
        Assert.False(m.Avoid(key,1000));
    }

    [Fact]
    public void DiscoveryGeneratesPhysicalTrialWithoutHistory()
    {
        var s=Mill();
        var a=Agent();
        var l=View(s,a).Lines.Single();
        Industry17Tests.Import(s,l.Output.Id,"plank",6);
        var original=View(s,a);
        // В этой развилке у продавца нет конкурирующей заявки столицы.
        var b=new Business(original.O with {CapitalOffers=[],ProvincialProgram=null},original.Settings,a.Memory);
        var options=new Options(b,null);
        Assert.Empty(a.Memory.Enterprise!.Evidence);
        Assert.Empty(a.Memory.Market!.History);
        Assortment.Generate(b,options);
        var plan=Assert.Single(options.Candidates,x=>x.Goal=="Trial" && x.Details.Item=="plank");
        Assert.Equal("Explore",plan.Details.Constraint);
        b.Memory.Market!.Selected(b,plan);
        foreach (var step in plan.Steps)
        {
            Step(s,step);
            Idle(s);
            a.Memory.Observe(s.Engine.ObserveController(a.Actor,true));
        }
        var offer=Assert.Single(s.Engine.RetailOf(a.Actor)!.Offers,x=>x.Seller==1 && x.Shelf.Item=="plank");
        Assert.Equal(plan.Steps[^1].Quantity,offer.Units);
        Assert.Equal(1,b.Memory.Market.Stats.Started);
    }

    [Fact]
    public void SoldOutLossJustifiesChangingLotInsteadOfCuttingPrice()
    {
        var row=new MarketEvidence("wood"){At=100,Misses=1,LastLot=1,Sold=1,Price=100,Profit=-15};
        Assert.Equal("LargerLot",row.Rationale(1100,90,0,1,0,800,700));
        row.Misses=5;
        Assert.Null(row.Rationale(1100,100,0,1,0,800,700));
    }

    [Fact]
    public void PaidPickupCountsAsProgressOnlyWhenGoodsActuallyLeaveTheSeller()
    {
        var s=Blocked(true);
        var a=Agent();
        var b=View(s,a);
        var ops=a.Memory.Enterprise!;
        ops.Observe(b.O,b.Memory);
        Assert.Equal(1,ops.Stats.Pending);
        ops.Since=900;
        ops.Begin(b);
        var options=new Options(b,null);
        Provision.Collect(b,options);
        var (plan,_)=options.Select(b.Tick+5);
        Assert.Equal("CollectPaid",plan.Goal);
        Assert.Equal(0,ops.Stats.Recovered);
        foreach (var step in plan.Steps)
        {
            Step(s,step);
            Idle(s);
            ops.Observe(s.Engine.ObserveController(a.Actor,true),b.Memory);
            if (ops.Stats.Pending==0) break;
            Assert.Equal(0,ops.Stats.Recovered);
        }
        Assert.Equal(1,ops.Stats.Collected);
        Assert.Equal(1,ops.Stats.Recovered);
        Assert.Equal(0,ops.Since);
        Assert.Contains(ops.Examples,x=>x.Event=="Progress");
    }
}
