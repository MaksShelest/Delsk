using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class EconomicPlanningTests
{
    private static readonly ControllerSettings Settings=new(1,"wood",CashReserveMinor:6000,
        BaseWageMinor:5,Difficulty:NpcDifficulty.Medium,CoherentEconomy:true);
    private static ControllerObservation View()
    {
        var city=FreeTradeTests.City(9);
        city=city with {Buildings=[..city.Buildings!.Select(x=>x.Id==8?x with {TypeId="woodworking"}:x)]};
        return new SimulationEngine(city).ObserveController(new(1),true);
    }

    [Fact]
    public void T01CapitalUsesHorizonAndCommissioningNotWageClock()
    {
        var o=View();
        var model=o.Fleet!.Models.First(x=>x.EquipmentTypeId==null && !x.MaterialsOnly);
        long Score(int period,long price)
        {
            var b=new Business(o,Settings with {WageReviewTicks=period},new(){Economy=new()});
            var opt=new Options(b,null);
            var l=b.Lines.Single() with {Full=false};
            b.Lines[0]=l;
            Assets.Invest(b,opt,new(l.Id,"BuyTruck",l.Product,model.Id,null,price,60000,24000,20));
            return Assert.Single(opt.Select(0).Item2).Score;
        }
        Assert.Single(new[]{30,60,120}.Select(p=>Score(p,35000)).Distinct());
        Assert.True(Score(60,35000)>Score(60,43000));
    }

    [Fact]
    public void T02T03NormalizeExposureAndInsufficientHistory()
    {
        Assert.Equal("BelowBaseline",ProjectEvidence.Compare(12,750,8,600));
        Assert.Equal("AtBaseline",ProjectEvidence.Compare(12,750,16,1000));
        Assert.Equal("InsufficientData",ProjectEvidence.Compare(0,750,8,600));
        Assert.Equal("InsufficientData",ProjectEvidence.Compare(12,0,8,600));
        Assert.Equal(150,new EconomicHistory{FirstTick=851}.Exposure(1000));
        Assert.Equal(751,new EconomicHistory{FirstTick=0}.Exposure(1000));
    }

    [Fact]
    public void T04IdenticalPaymentsCountOncePerBarrierAcrossProjects()
    {
        var o=View();
        var policy=new EntrepreneurController(Settings,"V2C631");
        var m=policy.Memory;
        foreach (var name in new[]{"BuyTruck","BuyMachine"})
            m.Investments.Add(new(8,name,"plank",100,500,500,1,1,500,Useful:10)
                {Evidence=new(){BeforeTicks=100,BeforeUnits=5}});
        var pay=new PaidSale("plank",3,2000,"ShopRevenue");
        var next=o with {Tick=11,Economics=o.Economics! with {Receipts=[pay,pay]}};
        m.Observe(next);
        policy=EntrepreneurController.Restore(policy.Capture());
        m=policy.Memory;
        m.Observe(next);
        Assert.Equal(4000,m.Economy!.Receipts);
        Assert.Equal(2,m.Economy.SharedPayments);
        Assert.Equal((6L,4000L),m.Paid("plank",11));
        Assert.All(m.Investments,p=>
        {
            Assert.Equal(0,p.Receipts);
            Assert.Equal(6,p.Evidence!.ObservedUnits);
            Assert.Equal("SharedObservation",p.Evidence.Attribution);
            Assert.Equal("InsufficientData",p.Status);
        });
    }

    [Fact]
    public void T05T06ShopMustUseOwnAdditionalShelfAndReportRealRevenue()
    {
        var o=View();
        var controller=new EntrepreneurController(Settings,"V2P631");
        var shop=o.Buildings.First() with {Kind=BuildingKind.Shop,Id=new(90),Level=1};
        var other=shop with {Id=new(91),Level=3};
        var p=new Project(8,"UpgradeShop","plank",200,300,10,1,0,500,InitialLevel:1)
            {Evidence=new(){Shop=90}};
        controller.Memory.Investments.Add(p);
        Listing Shelf(string item,long paid)=>new(new(90,item,100,true,null,null),1,shop.Position,2,2,2,0,0,paid,0);
        Project At(int tick,int level,bool extra,long paid=0)
        {
            controller.Memory.Observe(o with {Tick=tick,Buildings=[shop with {Level=level},other],
                Retail=o.Retail! with {Offers=extra?[Shelf("wood",0),Shelf("plank",paid)]:[Shelf("wood",0)]}});
            return controller.Memory.Investments.Single();
        }
        Assert.Equal(0,At(2,1,false).Deployed);
        Assert.Equal(0,At(3,2,false).Useful);
        Assert.Equal(4,At(4,2,true).Useful);
        controller=EntrepreneurController.Restore(controller.Capture());
        var used=At(5,2,true,400);
        Assert.Equal(3,used.Deployed);
        Assert.Equal(5,used.PaidAfterUse);
        Assert.Equal(400,used.Evidence!.ShelfReceipts);
        Assert.Equal(0,used.Receipts);
    }

    [Fact]
    public void T07T25QuoteUsesComponentsAndFreightOnceWithoutRecipeIdDispatch()
    {
        var b=new Business(View(),Settings,new(){Economy=new()});
        var r=b.Lines.Single().Recipe with {Id="new",Inputs=[new("wood",3),new("stone",2)]};
        var plain=Economics.Quote(b,r,5,1,2500,0,0,0);
        var full=Economics.Quote(b,r,5,1,2500,600,200,7);
        Assert.Equal(800,plain.Margin-full.Margin);
        Assert.Equal(7,full.Duration-plain.Duration);
        Assert.Equal(2,r.Ingredients.Length);
        Assert.Equal(b.O.Economics!.Industry!.TaxOn(2500,b.O.Retail!.TaxCarry).Tax,full.Tax);
    }

    private static ResourceCalendar Calendar(long cash=1000,long reserve=200) =>
        new(cash,reserve,100,[new(1,"part",10,1,0),new(2,"part",0,1,10),new(3,"other",1,1,2)]);
    private static Operation Ship(long end=10) =>
        new(OperationKind.Freight,1,end,[new(Slot.Truck,7)],[new(1,"part",10,1)],[new(2,"part",10,1)],[]);
    private static Operation Make(long start=10,long line=1) =>
        new(OperationKind.Produce,start,start+4,[new(Slot.Workshop,line)],[new(2,"part",10,1),new(3,"other",1,1)],
            [new(3,"new",3,1,true)],[new(start,Expense:200)]);

    [Theory]
    [InlineData(9,false)]
    [InlineData(10,true)]
    public void T08T09T19T20PaymentAndCargoAreNotStockUntilDelivery(int start,bool enough)
    {
        var c=Calendar();
        Assert.True(c.Add(new(OperationKind.Purchase,0,1,[],[],[],[new(0,Expense:100)])));
        Assert.True(c.Add(Ship()));
        Assert.True(c.Add(Make(start)));
        Assert.Equal(enough,c.Evaluate());
        if (enough)
        {
            Assert.Equal(3,c.Stock(3,"new"));
            Assert.Equal(-300,c.Balance.Net);
        }
        else Assert.Equal("MissingInput",c.Error);
    }

    [Fact]
    public void T10T13CannotShareKitOrCapacity()
    {
        var c=Calendar();
        Assert.True(c.Add(Ship()) && c.Add(Make()) && c.Add(Make(11,2)));
        Assert.False(c.Evaluate());
        Assert.Equal("MissingInput",c.Error);
        var full=Calendar();
        Assert.True(full.Add(Ship()) && full.Add(Make() with {Outputs=[new(3,"new",4,1,true)]}));
        Assert.False(full.Evaluate());
        Assert.Equal("Capacity",full.Error);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void T11T12ExclusiveResourcesUseHalfOpenIntervals(bool owner)
    {
        var c=Calendar();
        var op=Ship() with {Uses=[new(owner?Slot.Owner:Slot.Truck,1)]};
        Assert.True(c.Add(op));
        Assert.True(c.Add(op with {Start=10,End=15}));
        Assert.False(c.Add(op with {Start=8}));
    }

    [Fact]
    public void T14FutureSettlementDoesNotFinanceAnEarlierPurchase()
    {
        var c=Calendar();
        Assert.True(c.Add(new(OperationKind.Settlement,2,40,[],[],[],[new(40,Revenue:900)])));
        Assert.True(c.Add(new(OperationKind.Purchase,10,12,[],[],[],[new(10,Expense:500)])));
        Assert.True(c.Add(new(OperationKind.Purchase,14,16,[],[],[],[new(14,Investment:301)])));
        Assert.False(c.Evaluate());
        Assert.Equal("Reserve",c.Error);
    }

    [Fact]
    public void T15T26UnsupportedAndExpiredOperationsFailClosed()
    {
        Assert.False(Calendar().Add(Ship() with {Deadline=9}));
        Assert.False(Calendar().Add(Ship() with {Kind=(OperationKind)999}));
        var c=Calendar();
        var sale=Ship() with {Order=3, Offered=10};
        Assert.True(c.Add(sale));
        Assert.False(c.Add(sale with {Start=11,End=12}));
        Assert.Equal("Demand",c.Error);
    }

    [Theory]
    [InlineData(false,300,"P2")]
    [InlineData(false,15,"P1")]
    [InlineData(true,15,"P3")]
    public void T16T17T18ScheduleRespectsClosingTimeAndCurrentBatch(bool active,long ttl,string expected)
    {
        var o=View();
        var e=o.Enterprises.Single();
        var w=e.Workshops.Single();
        var r=o.Map.Recipes.Single(x=>x.Id==w.RecipeId);
        var input=r.Ingredients.Single();
        var site=o.ProductionContent!.Terminal;
        long output=r.OutputQuantity;
        var source=new ControllerInventory(new(90000),site,500,40,0,[new(input.ItemId,input.Quantity,0)]);
        var c=o with
        {
            Tick=50,Participant=o.Participant with {Position=site},
            CapitalOffers=[new(99,r.OutputItem,output*3,220,site,null,0,CreatedTick:50,ExpiresAtTick:50+ttl)],
            Inventories=[..o.Inventories.Select(x=>x with {Position=site,Capacity=500, OccupiedVolume=x.Id==e.OutputId?output:0,
                Stock=x.Id==e.OutputId?[new(r.OutputItem,output,0)]:[],
                ReservedCapacity=active && x.Id==e.OutputId?output*o.Map.Items.Single(y=>y.Id==r.OutputItem).UnitVolume:0}),source],
            Enterprises=[e with {Workshops=[w with {Enabled=true,Staff=r.RequiredStaff,ReasonCode="Working",
                BatchId=active?1:0,ProductivityPercent=100,WorkDone=100,WorkRequired=200}]}]
        };
        var b=new Business(c,Settings,new(){Economy=new(){Planning=true}});
        var l=b.Lines.Single();
        var d=new BusinessDecision(l.Id,w.Id,r.OutputItem,"FundedDemand",output,output,0,100,6,0,2,"Operate","",0,100,[]);
        var haul=new Intent("HaulOutput","haul",[Execution.Transfer(l.Output,b.Bag,l.Product,output)],d,null);
        var supply=new Intent("OwnSupply","supply",[Execution.Transfer(source,b.Bag,input.ItemId,input.Quantity),
            Execution.Transfer(b.Bag,l.Input,input.ItemId,input.Quantity)],d with {Constraint="MissingInput",Item=input.ItemId},null);
        var result=OrderPlanner.Compare(b,haul,supply,true);
        Assert.True(result.Selected==expected,JsonSerializer.Serialize(result));
        Assert.True(result.Chosen.Minimum>=b.Reserve);
        Assert.Equal(0,result.Chosen.Unsettled);
        Assert.Equal(0,OrderPlanner.Compare(b,haul,supply,false).Wait?.Units??0);
        if (!active && ttl==300)
        {
            long close=c.Tick+result.First.End-c.Map.TradeWindowTicks-1;
            var narrow=new Business(c with {CapitalOffers=[c.CapitalOffers[0] with {ExpiresAtTick=close}]},
                Settings,new(){Economy=new(){Planning=true}});
            var two=OrderPlanner.Compare(narrow,haul,supply,false);
            Assert.Null(two.First.Excluded);
            Assert.Equal(output*220,two.First.Gross);
            Assert.Equal(output,two.First.Stock);

            // F разрешает снабжение. При двух оплачиваемых вывозах терять второй нельзя.
            Assert.True(DispatchChoice.Rule(b,l));
            var guarded=DispatchChoice.Compare(b,l,haul,supply);
            Assert.Equal("P1",guarded.Selected);
            Assert.True(guarded.First.Gross>guarded.Second.Gross);
            Assert.Equal(guarded.First.FirstArrival+1+c.Map.TradeWindowTicks,guarded.First.FirstPaidAt);
            // При равном времени владельца не переключаемся только ради раннего пуска.
            Assert.Equal("P1",DispatchChoice.Compare(narrow,narrow.Lines.Single(),haul,supply).Selected);
            // Владелец уже у склада. Ранний подвоз устраняет обратный рейс без потери оплаты.
            var neighbor=new[]{new Cell(site.X-1,site.Z),new Cell(site.X+1,site.Z),
                new Cell(site.X,site.Z-1),new Cell(site.X,site.Z+1)}.First(p=>b.Travel(p,site) is >0 and <10);
            var nearby=source with {Position=neighbor};
            var atSource=new Business(narrow.O with {Participant=o.Participant with {Position=neighbor},
                Inventories=[..c.Inventories.Where(i=>i.Id!=source.Id),nearby],
                CapitalOffers=[c.CapitalOffers[0] with {ExpiresAtTick=close+b.Travel(nearby.Position,site)+1}]},
                Settings,new(){Economy=new(){Recovery=new("V2R6311")}});
            var move=new GameAction(ActionKind.MoveTo,Target:site);
            var combined=DispatchChoice.Compare(atSource,atSource.Lines.Single(),
                haul with {Steps=[move,..haul.Steps]},supply with {Steps=[supply.Steps[0],move,supply.Steps[1]]});
            Assert.True(combined.Selected=="P2",JsonSerializer.Serialize(combined));
            Assert.Equal("SupplyAndSell",combined.Reason);
            Assert.Equal(combined.First.Gross,combined.Second.Gross);
        }
    }

    [Fact]
    public void T16T17T24KeepSaleUnlessSupplyHasEvidence()
    {
        var first=new PlanEstimate("P1",null,100,70,2000,500,4000,45,OwnerTicks:60);
        var second=first with { Order="P2", End=80,Idle=15,OwnerTicks=35 };
        Assert.Equal("P2",OrderPlanner.Prefer(first,second));
        Assert.Equal("P1",OrderPlanner.Prefer(first,second with {Contested=1000}));
        Assert.Equal("P1",OrderPlanner.Prefer(first,first));
        Assert.Equal("P0",OrderPlanner.Prefer(first,second with {Excluded="Capacity"}));
    }

    [Fact]
    public void T21T22T23T27RestorePendingAndCancelOnChangedObservationOrRefusal()
    {
        var o=View();
        var transfer=new GameAction(ActionKind.Transfer,ItemId:"wood",Quantity:99999);
        var state=new EntrepreneurState(Settings,new(){Economy=new(){Planning=true}})
        {
            Active=new("OwnSupply","supply",[new(ActionKind.MoveTo,Target:o.Participant.Position),transfer],
                new(8,8,"wood","MissingInput",1,0,0,50,5,0,1,"Recover","",0,120,[]),null),
            Pending="move",NextDecision=40
        };
        var stats=state.Memory.Economy!.Stats;
        stats.Calls=stats.Conflicts=1;
        stats.Active=new(8,8,"plank","P2",0,5,6000,0,true);
        var checkpoint=new ControllerCheckpoint(EntrepreneurController.PlanningKind,1,new(1),
            JsonSerializer.Serialize(state,SimulationJson.Options),["move"]);
        foreach (var result in new[]{ResultStatus.Accepted,ResultStatus.Rejected})
        {
            var copy=EntrepreneurController.Restore(checkpoint);
            Assert.Equal("AwaitingValidation",copy.Decide(o,[]).Reason);
            copy.Decide(o with {Tick=1},[new("move",result,"NoPath",1)]);
            Assert.Equal(1,copy.Memory.Economy!.Stats.Cancelled);
            Assert.Empty(copy.Capture().PendingCommandIds);
            Assert.Equal(result==ResultStatus.Rejected?1:0,copy.Memory.Rejected);
        }
        Assert.Throws<CheckpointException>(()=>EntrepreneurController.Restore(checkpoint with {Kind=EntrepreneurController.Kind}));
    }

    [Fact]
    public void T28T29T30T31T34MixedWorldReplayAndLegacyState()
    {
        var profile=EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile(),9);
        var city=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(3,Seed:42),vnextBalance:MapDesignTests.Balance()).Scenario;
        var s=new GameSession(new(city));
        var settings=AlgorithmicController.WithEconomy(Settings,profile.Npc);
        var p=new EntrepreneurController(settings,"V2P631");
        var b=new EntrepreneurController(settings with {ActorId=2});
        var classic=new AlgorithmicController(settings with {ActorId=3},42,[1,2,3,4]);
        var old=new EntrepreneurController(settings with {ActorId=2},"V2");
        Assert.Equal(old.Capture().StateJson,b.Capture().StateJson);
        Assert.DoesNotContain("\"economy\":",b.Capture().StateJson);
        s.AttachControllers([p,b,classic,new EntrepreneurController(settings with {ActorId=4})]);
        var own=s.Engine.ObserveController(new(1),true);
        var digest=s.Engine.ComputeStateHash();
        var preview=new EntrepreneurController(settings,"V2P631");
        _=preview.Decide(own,[]);
        Assert.Equal(digest,s.Engine.ComputeStateHash());
        Assert.DoesNotContain(own.Inventories,x=>x.Id==s.Engine.Observe(new(2)).Participant.InventoryId);
        s.AdvanceTo(120);
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
        copy.RestoreControllers(AlgorithmPolicies.Restore);
        s.AdvanceTo(650);
        copy.AdvanceTo(650);
        Assert.Equal(s.ComputeControllerStateHash(),copy.ComputeControllerStateHash());
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(city,s.CommandTape,650).Engine.ComputeStateHash());
        Assert.Contains(s.ControllerStates,x=>x.Kind==EntrepreneurController.PlanningKind);
        Assert.True(p.Memory.Economy!.Stats.Calls>0);
        Assert.Contains(s.Engine.EventsSince(0),x=>x.Type=="ProductionCompleted");
    }

    [Fact]
    public void T32BoundedMemoryDoesNotGrowWithHistory()
    {
        var o=View();
        var m=new BusinessMemory{Economy=new(){Planning=true}};
        for (int i=0;i<200;i++)
        {
            var view=o with {Tick=i*250,Economics=o.Economics! with {Receipts=[new("plank",1,100,"ShopRevenue")]}};
            m.Observe(view);
            m.Economy.Sample(new(view,Settings,m));
        }
        Assert.Equal(64,m.Economy.Markets.Count);
        Assert.Equal(128,m.Sales.Count);
        Assert.Equal(200,m.Economy.Payments);
    }
}
