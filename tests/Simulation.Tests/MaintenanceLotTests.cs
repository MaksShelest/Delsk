using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;

namespace Simulation.Tests;

public sealed class MaintenanceLotTests
{
    [Fact]
    public void InputTransitCountsReservedCargoForOneRecipientAndExcludesReturns()
    {
        var freight=new FreightState(new(10),new(20),[],[],[],[],[],Loaded:7);
        var trip=new LogisticsTripView(1,0,"milk",10,"Loading",1,2,12,24,
            new(1,2),[],0,0,1,24,3,"s","r","w"){Freight=freight};
        Assert.Equal(7,InputTransit.Direct(trip,new(20),"milk"));
        Assert.Equal(0,InputTransit.Direct(trip,new(30),"milk"));
        Assert.Equal(0,InputTransit.Direct(trip,new(20),"cheese"));
        Assert.Equal(7,InputTransit.Direct(trip with { State="ReturningInput" },new(20),"milk"));
        Assert.Equal(4,InputTransit.Direct(trip with { State="Unloading",Freight=freight with {Received=3} },
            new(20),"milk"));
        Assert.Equal(0,InputTransit.Direct(trip with { State="ReturningCargo" },new(20),"milk"));
        Assert.Equal(0,InputTransit.Direct(trip with { State="UnloadingReturn" },new(20),"milk"));
    }

    [Fact]
    public void InputTransitSharesOnlyCurrentCargoAcrossRemainingStops()
    {
        var plan=new Itinerary("Снабжение",[
            new([new(10,"milk",true,10)]),
            new([new(19,"milk",false,2),new(20,"milk",false,5)]),
            new([new(30,"milk",false)])]);
        var route=new RouteRun(3,1,2,plan,Stop:1,Operation:1,Goal:5,Handled:2);
        Assert.Equal(0,InputTransit.Planned(route,new(19),"milk",6));
        Assert.Equal(3,InputTransit.Planned(route,new(20),"milk",6));
        Assert.Equal(3,InputTransit.Planned(route,new(30),"milk",6));
        Assert.Equal(0,InputTransit.Planned(route,new(30),"milk",2));
        Assert.Equal(0,InputTransit.Planned(route with { Paused=true },new(20),"milk",6));
        Assert.Equal(0,InputTransit.Planned(route with { Homing=true },new(20),"milk",6));
    }

    [Theory]
    [InlineData(true,"completed")]
    [InlineData(false,"interrupted")]
    public void HaulClosedCountsTheLastWageOnceWithoutDeliveringReturnedCargo(bool completed,string status)
    {
        var cycle=new MeasuredCycle(14045,2,10763,9802);
        Dictionary<long,MeasuredCycle> open=new(){{cycle.Route,cycle}};
        List<MeasuredCycle> history=[];
        void Observe(string type,long tick,long units=0,long money=0) =>
            cycle.Observe(new(0,tick,2,type,new(2),cycle.Route,"gravel",units,money),tick);
        Observe("RouteLoaded",9841,28);
        Observe("RouteSold",9857,10);
        Observe("RouteWages",9857,money:111);
        if (!completed) Observe("RouteTurnedBack",9858,18);
        Assert.False(MeasuredCycle.Close(open,history,cycle.Route,9858));
        Assert.Single(open);
        Observe(completed?"RouteUnloaded":"RouteReturned",9868,18);
        if (completed) Observe("RouteCompleted",9868,1,111);
        Observe("RouteWages",9868,money:5);
        Observe("HaulClosed",9868,money:116);
        Assert.Equal(completed,MeasuredCycle.Close(open,history,cycle.Route,9868));
        Assert.False(MeasuredCycle.Close(open,history,cycle.Route,9868));
        Assert.Empty(open);
        Assert.Equal(status,Assert.Single(history).Status);
        Assert.Equal(9868,cycle.End);
        Assert.Equal(116,cycle.Wages);
        Assert.Equal(28,cycle.Loaded);
        Assert.Equal(10,cycle.Sold);
        Assert.Equal(completed?18:0,cycle.Delivered);
    }

    [Fact]
    public void TerminalLotCountsOnlyReachableResidualDemandAtEachActualBidPrice()
    {
        Cell terminal=new(10,12);
        CapitalOfferView[] bids=[
            new(1,"bread",20,500,terminal,null,0,ExpiresAtTick:49),
            new(2,"bread",20,400,new(1,1),null,0),
            new(3,"bread",10,300,terminal,48,10),
            new(4,"bread",5,200,terminal,49,3,ExpiresAtTick:60),
            new(5,"bread",3,150,terminal,null,0,ExpiresAtTick:55),
            new(6,"bread",3,100,terminal,null,0,ExpiresAtTick:56)];
        // Берём остаток из двух единиц за 200. Новое окно открывается
        // запросом в 50 и закрывается в 55. В 56 остаётся только цена 100.
        Assert.Equal((4L,600L),Sales.TerminalLot(bids,terminal,4,50,5));
        Assert.Equal((2L,400L),Sales.TerminalLot(bids,terminal,2,50,5));
        Assert.Equal((0L,0L),Sales.TerminalLot(bids,terminal,4,61,5));
        Assert.Equal((1L,500L),Sales.TerminalLot(bids,terminal,1,49,5));
    }

    // Ускоряем только расход деталей в опыте. Само снабжение проходит
    // через обычные покупку, резерв, рейс и списание на работавшей линии.
    private static ScenarioDefinition MaintenanceTrial(int batch,bool reuse=false,bool adaptive=false,
        bool revised=false,int serviceTicks=100)
    {
        var profile=DevelopmentEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var world=Start(level:1,economy:profile);
        var rules=world.Economy!;
        var industrial=rules.Industry!;
        var supply=rules.EnterpriseSupply!;
        return world with {Economy=rules with {
            Industry=industrial with { Supply=industrial.Supply! with {ServiceTicks=serviceTicks} },
            EnterpriseSupply=supply with {Continuous=supply.Continuous! with {
                MaintenanceBatch=batch,ReuseOutput=reuse,AdaptiveMaintenance=adaptive,AdaptiveMaintenanceV2=revised}}
        }};
    }

    [Fact]
    public void AdaptiveMaintenanceIsAnIndependentForecastOption()
    {
        var standard=new ContinuousSupplyRules {ForecastOrders=true};
        Assert.DoesNotContain("AdaptiveMaintenance",System.Text.Json.JsonSerializer.Serialize(standard));
        var adaptive=standard with {AdaptiveMaintenance=true};
        adaptive.Validate();
        Assert.DoesNotContain("AdaptiveMaintenanceV2",System.Text.Json.JsonSerializer.Serialize(adaptive));
        (adaptive with {AdaptiveMaintenanceV2=true}).Validate();
        Assert.Throws<ArgumentException>(()=>(standard with {AdaptiveMaintenanceV2=true}).Validate());
        Assert.Throws<ArgumentException>(()=>(adaptive with {ForecastOrders=false}).Validate());
        Assert.Throws<ArgumentException>(()=>(adaptive with {MaintenanceBatch=3}).Validate());
    }

    [Fact]
    public void AdaptiveMaintenanceDoesNotExtrapolateBacklogPaidInSuccessiveTrips()
    {
        SimulationEvent[] history=[
            new(1,7743,4,"MaintenanceUsed",new(2),1283,"steel",1),
            new(2,7776,4,"MaintenanceUsed",new(2),1283,"steel",1)];
        Assert.Equal((2L,33L),SimulationEngine.ReplacementDemand(history,7780,2,"steel",0));
        Assert.Equal((1L,0L),SimulationEngine.ReplacementDemand(history,7780,2,"steel",250));
        // Восстановившийся ритм снова даёт право на закупку сверх одной.
        Assert.Equal((2L,250L),SimulationEngine.ReplacementDemand(
            [..history,new(3,8026,4,"MaintenanceUsed",new(2),1283,"steel",1)],8030,2,"steel",250));
    }

    [Theory]
    [InlineData(false,0)]
    [InlineData(true,1)]
    public void AdaptiveMaintenanceCanCompleteAnOrderBeforeDispatch(bool revised,int extra)
    {
        var s=new GameSession(new(MaintenanceTrial(0,adaptive:true,revised:revised,serviceTicks:1)),
            researchMode:ResearchMode.Fast);
        var plant=Line(s);
        // Один квант за тик на законсервированном предприятии. В t200
        // нужна одна деталь в счёт долга и ещё одна для следующей замены.
        s.AdvanceTo(200);
        Assert.Contains(s.Engine.EventsSince(0),x=>x.Type=="MaintenanceDue" && x.EntityId==plant.Id.Value);
        Do(s,new(ActionKind.BuyImport,ItemId:"plank",Quantity:1));
        Do(s,new(ActionKind.BuyLogistics,Enterprise:plant.Id));
        var order=new EnterpriseMandate(100000,5000,3000,StockMode.Series,Capital:true,
            Supply:false,RefillShop:false){Planned=true,Target=new("bake_bread",60,20,1800)};
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        s.AdvanceTo(220);
        var orders=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1 && x.ItemId=="plank"
            && x.Type=="ImportPurchased" && x.Tick==220);
        Assert.Equal(extra,orders.Sum(x=>x.Quantity));
        ReplayTrial(s);
    }

    [Theory]
    [InlineData(0,100,200,10000,8,1,1)]     // Только обработка на месте.
    [InlineData(20,100,200,10000,8,1,3)]    // Дальний рейс.
    [InlineData(20,500,200,10000,8,1,2)]    // Дорогая деталь.
    [InlineData(20,100,500,10000,8,1,2)]    // Редкая замена.
    [InlineData(20,100,200,310,8,1,2)]      // С учётом оплаты бригады.
    [InlineData(20,100,200,209,8,1,0)]
    [InlineData(20,100,200,10000,1,1,1)]    // Единственная доступная деталь.
    [InlineData(20,100,200,10000,8,4,4)]    // Оптовый минимум.
    [InlineData(20,100,200,10000,3,4,0)]
    public void AdaptiveMaintenancePricesDeliveryAndTiedCash(long road,long price,long interval,long funds,
        long available,long minimum,long expected)
    {
        var quote=SimulationEngine.MaintenanceQuote(price,available,minimum,funds,interval,road,1,10,5,100);
        Assert.Equal(expected,quote.Count);
        Assert.Equal(expected==0,quote.Price==decimal.MaxValue);
    }

    [Fact]
    public void AdaptiveMaintenanceRequiresSeparateReplacementsAndShipsAnEconomicLot()
    {
        var s=new GameSession(new(MaintenanceTrial(0,adaptive:true)),researchMode:ResearchMode.Fast);
        var plant=Line(s);
        var order=new EnterpriseMandate(100000,5000,3000,StockMode.Series,Capital:true,
            RefillShop:false){Planned=true,Target=new("bake_bread",60,20,1800)};
        Do(s,new(ActionKind.BuyLogistics,Enterprise:plant.Id));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        s.AdvanceTo(900);
        var events=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1 && x.ItemId=="plank").ToArray();
        var payments=events.Where(x=>x.Type=="ImportPurchased").ToArray();
        var trips=events.Where(x=>x.Type=="LogisticsTripCompleted").ToArray();
        var used=events.Where(x=>x.Type=="MaintenanceUsed").ToArray();
        Write("maintenance-adaptive",new {used=used.Sum(x=>x.Quantity),orders=payments.Select(x=>x.Quantity),
            loads=trips.Select(x=>x.Quantity),production=Line(s).CompletedBatches,spent=Line(s).Delegation!.SpentMinor});
        Assert.True(used.Length>=3);
        Assert.Contains(trips,x=>x.Quantity>1);
        Assert.Equal(1,payments[0].Quantity);
        Assert.All(payments.Where(x=>x.Quantity>1),x=>
            Assert.True(used.Where(y=>y.Tick<=x.Tick).Select(y=>y.Tick).Distinct().Count()>=2));
        Assert.InRange(Line(s).Delegation!.SpentMinor,1,order.BudgetMinor);
        ReplayTrial(s);
    }

    // Как в Runner fast, команды Core проходят все фазы, а полный хеш
    // сравнивается на границе сценария, после чтения сохранения и повтора.
    private static void ReplayTrial(GameSession s)
    {
        s.Engine.ValidateInvariants();
        var copy=FreeTradeTests.Resume(s);
        var replay=new GameSession(new(s.Engine.Configuration()),researchMode:ResearchMode.Fast);
        replay.ConfigurePlayback(s.CommandTape,s.Engine.Tick);
        replay.AdvanceTo(s.Engine.Tick);
        Assert.Equal(copy.Engine.ComputeStateHash(),replay.Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(false,true,0)]
    [InlineData(true,false,0)]
    [InlineData(true,true,6)]
    public void MaintenanceLotSelfSupplyHonoursKeepAndPermission(bool reuse,bool own,long delivered)
    {
        var s=new GameSession(new(MaintenanceTrial(0,reuse)),researchMode:ResearchMode.Fast);
        var plant=Line(s);
        Import(s,plant.OutputId,"flour",8);
        long start=s.Engine.Tick;
        var order=new EnterpriseMandate(0,5000,3000,StockMode.Series,Own:own,Keep:2,
            Local:false,Maintenance:false,RefillShop:false){Planned=true,Target=new("bake_bread",20,10,start+600)};
        Do(s,new(ActionKind.BuyLogistics,Enterprise:plant.Id));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        s.AdvanceTo(start+150);
        var events=s.Engine.EventsSince(0).Where(x=>x.Tick>start && x.ActorId?.Value==1).ToArray();
        Assert.DoesNotContain(events,x=>x.Type=="ImportPurchased");
        Assert.Equal(delivered,events.Where(x=>x.Type=="LogisticsTripCompleted" && x.ItemId=="flour").Sum(x=>x.Quantity));
        Assert.Equal(8-delivered,Count(s,plant.OutputId,"flour"));
        Assert.Equal(delivered>0,Line(s).CompletedBatches>0);
        if (delivered>0) Assert.Contains(events,x=>x.Type=="LogisticsWagesPaid");
        ReplayTrial(s);
    }

    [Fact]
    public void MaintenanceLotNeedsUseAndShipsTheWholeReorder()
    {
        int Run(int batch)
        {
            var s=new GameSession(new(MaintenanceTrial(batch)),researchMode:ResearchMode.Fast);
            var plant=Line(s);
            var order=new EnterpriseMandate(100000,5000,3000,StockMode.Series,Capital:true,
                RefillShop:false){Planned=true,Target=new("bake_bread",60,20,1800)};
            Do(s,new(ActionKind.BuyLogistics,Enterprise:plant.Id));
            Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
            s.AdvanceTo(900);
            var events=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1 && x.ItemId=="plank").ToArray();
            var payments=events.Where(x=>x.Type=="ImportPurchased").ToArray();
            var trips=events.Where(x=>x.Type=="LogisticsTripCompleted").ToArray();
            var used=events.Where(x=>x.Type=="MaintenanceUsed").Sum(x=>x.Quantity);
            Write("maintenance-"+batch,new {used,orders=payments.Select(x=>x.Quantity),loads=trips.Select(x=>x.Quantity),
                production=Line(s).CompletedBatches,spent=Line(s).Delegation!.SpentMinor});
            Assert.True(used>=3);
            Assert.Equal(1,payments[0].Quantity);
            if (batch>0)
            {
                Assert.Contains(events,x=>x.Type=="MaintenanceUsed" && x.Tick<=payments[1].Tick);
                Assert.Contains(trips,x=>x.Quantity==batch);
            }
            else Assert.All(payments,x=>Assert.Equal(1,x.Quantity));
            Assert.InRange(Line(s).Delegation!.SpentMinor,1,order.BudgetMinor);
            ReplayTrial(s);
            return trips.Length;
        }

        Assert.True(Run(0)>Run(3));
    }

    [Theory]
    [InlineData(0,1)]
    [InlineData(3,0)]
    public void MaintenanceLotIsProtectedAtOtherDelegatedPlants(int batch,int moved)
    {
        var d=MaintenanceTrial(batch);
        var lot=d.Layout!.IndustrialLots.Single(x=>x.Cells.Contains(d.Buildings!.Single(b=>b.Id==102).Position));
        var s=new GameSession(new(d with {
            Buildings=[..d.Buildings!.Select(b=>b.Id==102?b with {OwnerId=1}:b)],
            Plots=[..d.Plots!.Select(p=>lot.Cells.Contains(p.Position)?p with {OwnerId=1}:p)]
        }),researchMode:ResearchMode.Fast);
        var sites=s.Engine.Observe(new(1)).OwnEnterprises.OrderBy(p=>p.Id.Value).ToArray();
        Import(s,sites[0].InputId,"plank",3);
        foreach (var plant in sites)
        {
            var order=new EnterpriseMandate(0,5000,3000,Supply:false,RefillShop:false){Planned=true};
            Do(s,new(ActionKind.BuyLogistics,Enterprise:plant.Id));
            Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        }
        s.AdvanceTo(s.Engine.Tick+120);
        Assert.Equal(3-moved,Count(s,sites[0].InputId,"plank"));
        Assert.Equal(moved,Count(s,sites[1].InputId,"plank"));
        ReplayTrial(s);
    }
}
