using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.FreeTradeTests;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    [Fact]
    public void CooperationIsExplicitAndSurvivesRestore()
    {
        var c=new EntrepreneurController(Settings,"V15.1").Capture();
        Assert.Equal(EntrepreneurController.CooperativeKind,c.Kind);
        var agent=Assert.IsType<EntrepreneurController>(AlgorithmPolicies.Restore(c));
        Assert.True(agent.Memory.Portfolio!.Cooperative);
        Assert.True(agent.Memory.Portfolio.Dispatch);
        Assert.Equal(c.StateJson,agent.Capture().StateJson);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(c with {Kind=EntrepreneurController.EfficiencyKind}));
        foreach(string name in new[]{"V14","V15"})
            Assert.False(new EntrepreneurController(Settings,name).Memory.Portfolio!.Cooperative);
    }

    [Fact]
    public void PassiveSalesDoNotPayForPersonalTravel()
    {
        var s=new GameSession(new(Prepared()));
        var agent=new EntrepreneurController(Settings,"V15.1");
        for(int i=0;i<12;i++)
            agent.Memory.Portfolio!.Windows.Add(new(){Period=i,Travel=250,Interventions=2,Paid=90000,BalanceChange=50000});
        Assert.Equal(0,View(s,agent).TimeCost(30));
        var job=new OwnerValue(OwnerValue.Personal(1200,100,1),1200,100,1,1,4);
        Assert.Equal(400,job.Cost(30)-200);
        Assert.Equal(0,OwnerValue.Personal(1200,0,0));
    }

    [Fact]
    public void DemandAndReservationsBoundTheSeries()
    {
        long horizon=Series.Horizon(30,15,80,100);
        Assert.Equal(300,horizon);
        Assert.Equal(45,5*Series.Cycles(30,horizon,80,100,9,20,20,1));
        Assert.Equal(3,Series.Cycles(30,horizon,80,100,9,3,20,1));
        Assert.Equal(2,Series.Cycles(30,horizon,80,100,9,20,2,1));
        Assert.Equal(0,Series.Cycles(30,horizon,80,100,0,20,20,1));
        Assert.Equal(9,Series.Cycles(30,horizon,0,100,9,20,20,1,ordered:9));
        Assert.Equal(2,Series.Cycles(30,horizon,0,100,9,20,2,1,ordered:9));
        Assert.Equal(1,Series.Cycles(30,horizon,0,100,1,20,20,1,ordered:9));
        Assert.Equal(10,Series.Cycles(30,horizon,0,100,20,20,20,1,ordered:15));
        Assert.Equal(500,Series.Horizon(15,400,80,100));
        Assert.Equal(100,Series.Horizon(10,4,0,100));
        Assert.False(Series.Wait(1,5,4,10,20,5));
        Assert.True(Series.Wait(1,5,20,80,20,5));
        var need=new Shortage(null!,"steel",5,15,100,10,45,20,2000);
        Assert.Equal(10,need.Missing);
    }

    [Fact]
    public void ReplacingSalesWithInternalUseKeepsAllBatchCosts()
    {
        // Из выручки 120 и расходов 90. Покупка за 8 выгоднее, за 11 дороже.
        Assert.Equal(-10,PortfolioMemory.InternalReturn(30,120,10,10,8));
        Assert.Equal(20,PortfolioMemory.InternalReturn(30,120,10,10,11));
        Assert.Equal(10,PortfolioMemory.InternalReturn(30,120,10,5,8));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PublicWholesaleCanBeTakenInPartsWithoutPromisingFutureSteel(bool balanced)
    {
        var control=VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var profile=balanced?BalancedCityEconomy.Create(control):GrowingCityEconomy.Create(control);
        var s=new GameSession(new(Start("metallurgy",4,economy:profile)));
        var producer=Line(s);
        var customer=Line(s,2);
        Import(s,producer.OutputId,"steel",170);
        Import(s,producer.InputId,"steel",30);
        Move(s,Inventory(s,producer.OutputId).Position);
        Do(s,new(ActionKind.OfferWholesale,Building:new(producer.Id.Value),ItemId:"steel",
            UnitPriceMinor:1200,Quantity:200,Wholesale:new(0,1,5000)));
        WholesaleView Lot()=>s.Engine.RetailOf(new(2))!.Wholesale.Single(w=>w.Order.Item=="steel");
        var lot=Lot();
        Assert.Equal(170,lot.Available);
        long capacity=Inventory(s,Carrier(s,2)).Capacity/s.Engine.Configuration().Items.Single(x=>x.Id=="steel").UnitVolume;
        Assert.InRange(capacity,1,169);
        void Collect(long n)
        {
            Move(s,lot.Order.Position,2);
            Do(s,new(ActionKind.CollectWholesale,ContractId:lot.Order.Id,Quantity:n),2);
            Put(s,customer.InputId,"steel",n,2);
        }
        while(Lot().Available>0) Collect(Math.Min(Lot().Available,capacity));
        Assert.Equal(30,Lot().Order.Remaining);
        Assert.Equal(170,Count(s,customer.InputId,"steel"));
        s.AdvanceTo(s.Engine.Tick+50);
        Assert.Equal(0,Lot().Available);
        long rest=30;
        while(rest>0)
        {
            long q=Math.Min(rest,capacity);
            Do(s,new(ActionKind.Transfer,Source:producer.InputId,Destination:Carrier(s),ItemId:"steel",Quantity:q));
            Idle(s);
            Put(s,producer.OutputId,"steel",q);
            rest-=q;
        }
        while(rest<30)
        {
            long q=Math.Min(30-rest,capacity);
            Collect(q);
            rest+=q;
        }
        Assert.Equal(200,Count(s,customer.InputId,"steel"));
        Assert.Equal(240000,s.Engine.Ledger().Where(x=>x.Reason=="WholesalePayment").Sum(x=>x.AmountMinor));
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }

    [Fact]
    public void DelegatedSeriesHonoursBudgetAndRestores()
    {
        var s=new GameSession(new(Prepared()));
        var line=Line(s);
        Do(s,new(ActionKind.BuyLogistics,Enterprise:line.Id));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:line.Id,
            Mandate:new(50000,5000,3000,StockMode.Series,Capital:true){Planned=true}));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
        for(int i=0;i<400;i++) s.Step();
        var e=s.Engine.Observe(new(1)).OwnEnterprises.Single(x=>x.Id==line.Id);
        Assert.InRange(e.Delegation!.SpentMinor,1,50000);
        Assert.Contains(s.Engine.EventsSince(0),x=>x.Type=="ImportPurchased" && x.Quantity>1);
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }

    [Fact]
    public void EmptyOneOffCanRetireWithoutTouchingRepeatedOrLoadedTrip()
    {
        var route=new Itinerary("Выдача", [new([new(1,"flour",true,6)]),new([new(2,"flour",false)])],
            false,ReturnHome:true);
        var run=new RouteRun(3,1,7,route,State:"AwaitingStock");
        Assert.True(Circuit.EmptyPickup(run,0));
        Assert.False(Circuit.EmptyPickup(run,1));
        Assert.False(Circuit.EmptyPickup(run with {Started=1},0));
        Assert.False(Circuit.EmptyPickup(run with {Paused=true},0));
        Assert.False(Circuit.EmptyPickup(run with {Plan=route with {Repeat=true}},0));
        Assert.False(Circuit.EmptyPickup(run with {State="Queue"},0));
        var review=run with {Paused=true,State="ReviewRoute",Plan=route with {Repeat=true}};
        Assert.True(Circuit.EmptyReview(review,0));
        Assert.False(Circuit.EmptyReview(review,1));
        Assert.False(Circuit.EmptyReview(review with {State="UserPaused"},0));
        Assert.False(Circuit.EmptyReview(review with {Paused=false},0));
    }

    [Fact]
    public void ReplenishTheSamePaidMilkInFewerTrips()
    {
        object[] records=new object[2];
        (int Trips,long Wages) Run(StockMode mode,int index)
        {
            var s=new GameSession(new(Prepared("dairy")));
            var line=Line(s);
            Do(s,new(ActionKind.ParkHandcart));
            SupplyTransportTests.Truck(s);
            Move(s,s.Engine.Configuration().CapitalDemand!.Terminal);
            Do(s,new(ActionKind.BuyImport,ItemId:"milk",Quantity:48));
            long start=s.Engine.Tick;
            Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:line.Id,
                Mandate:new(0,0,500,mode,RefillShop:false,Maintenance:false){Planned=true}));
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
            Until(s,()=>Line(s).CompletedBatches==24,1600);
            var events=s.Engine.EventsSince(0).Where(x=>x.Tick>start && x.ActorId?.Value==1).ToArray();
            var loads=events.Where(x=>x.Type=="LogisticsTripCompleted" && x.ItemId=="milk")
                .Select(x=>x.Quantity).ToArray();
            long wages=events.Where(x=>x.Type=="LogisticsWagesPaid").Sum(x=>x.AmountMinor);
            Assert.Equal(48,loads.Sum());
            Assert.Equal(24,Count(s,line.OutputId,"cheese"));
            Assert.DoesNotContain(events,x=>x.Type=="ImportPurchased");
            s.Engine.ValidateInvariants();
            records[index]=new {mode=mode.ToString(),start,end=s.Engine.Tick,loads,wages};
            return (loads.Length,wages);
        }
        var normal=Run(StockMode.Standard,0);
        var series=Run(StockMode.Series,1);
        Write("milk",records);
        Assert.True(series.Trips<normal.Trips);
        Assert.InRange(series.Wages,1,normal.Wages-1);
    }
}
