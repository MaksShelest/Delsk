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
    public void ProductionBalanceAndDiscountAreOptIn()
    {
        var agent=new EntrepreneurController(Settings,"V16");
        var save=agent.Capture();
        Assert.Equal(EntrepreneurController.BalancedKind,save.Kind);
        Assert.Equal(save.StateJson,AlgorithmPolicies.Restore(save).Capture().StateJson);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(save with {Kind=EntrepreneurController.CooperativeKind}));
        var forecast=StockForecast.Calculate(6,40,20,StockMode.Series,50,100,100);
        Assert.Equal(50,forecast.Target);
        Assert.True(forecast.Reorder<forecast.Target);
        Assert.Equal(175,StockForecast.Calculate(6,40,20,StockMode.Series,50,200,200,175).Target);
        Assert.Equal(15,StockForecast.Calculate(6,40,20,StockMode.Series,50,200,15,175).Target);
        Assert.Equal(475,WholesalePlanning.BulkPrice(500,475,450,50,1,1250));
        Assert.Equal(0,WholesalePlanning.BulkPrice(500,475,490,50,1,1250));
        Assert.Equal(0,WholesalePlanning.BulkPrice(500,475,450,50,1,100));
    }

    [Theory]
    [InlineData("sputnik_mini",50,18,false)]
    [InlineData("sputnik20",50,50,false)]
    [InlineData("sputnik20",1,1,false)]
    [InlineData("sputnik_mini",50,18,true)]
    [InlineData("sputnik20",50,50,true)]
    [InlineData("sputnik20",1,1,true)]
    public void ProductionBalanceStockReducesRepeatedTrips(string model,int goal,int first,bool stable)
    {
        var profile=stable?StableProfile():BalancedCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var d=Start("food",3,economy:profile);
        var s=new GameSession(new(d));
        var plant=Line(s);
        Do(s,new(ActionKind.ParkHandcart));
        SupplyTransportTests.Truck(s,model);
        var order=new EnterpriseMandate(100000,5000,900,StockMode.Series,Capital:true,Maintenance:false,
            RefillShop:false){Planned=true,Target=new("bake_bread",goal,Math.Min(10,goal),s.Engine.Tick+1800)};
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        // Начальное ожидание поставки одинаково допустимо для обоих поручений.
        int starved=0;
        while (Line(s).CompletedBatches<18 && s.Engine.Tick<1800)
        {
            if (Line(s) is {CompletedBatches:>0,ReasonCode:"NoInputs"}) starved++;
            s.Step();
        }
        Assert.Equal(18,Line(s).CompletedBatches);
        if (goal==1) Assert.True(starved>0);
        else Assert.Equal(0,starved);
        var actions=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1 && x.ItemId=="flour").ToArray();
        var purchases=actions.Where(x=>x.Type=="ImportPurchased").Select(x=>x.Quantity).ToArray();
        Assert.Equal(first,purchases[0]);
        Assert.Contains(actions,x=>x.Type=="LogisticsTripCompleted" && x.Quantity==first);
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
        Write((stable?"stable-":"p5-")+model+(goal==1?"-single":""),new {goal,first,purchases,starved,s.Engine.Tick,paid=actions.Where(x=>x.Type=="ImportPurchased").Sum(x=>x.AmountMinor),
            wages=s.Engine.EventsSince(0).Where(x=>x.Type=="LogisticsWagesPaid").Sum(x=>x.AmountMinor)});
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProductionBalancePaysForDiscountedLotBeforeCollection(bool stable)
    {
        var profile=stable?StableProfile():BalancedCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var s=new GameSession(new(Start("food",3,economy:profile)));
        var producer=Line(s,2);
        Import(s,producer.OutputId,"flour",52,2);
        Move(s,Inventory(s,producer.OutputId).Position,2);
        long price=WholesalePlanning.BulkPrice(500,475,450,50,1,1250);
        Do(s,new(ActionKind.OfferWholesale,Building:new(producer.Id.Value),ItemId:"flour",UnitPriceMinor:price,
            Quantity:50,Wholesale:new(1,10,2000,Keep:2)),2);
        var order=s.Engine.RetailOf(new(1))!.Wholesale.Single().Order;
        Do(s,new(ActionKind.AcceptWholesale,ContractId:order.Id));
        var take=new GameAction(ActionKind.CollectWholesale,ContractId:order.Id,Quantity:50,Enabled:true);
        Do(s,take with {Quantity=9},ok:false);
        Assert.DoesNotContain(s.Engine.Ledger(),x=>x.Reason=="WholesalePayment");
        Do(s,take);
        Assert.Equal(23750,s.Engine.Ledger().Single(x=>x.Reason=="WholesalePayment").AmountMinor);
        Assert.Equal(2,Count(s,producer.OutputId,"flour"));
        var paid=s.Engine.RetailOf(new(1))!.Waiting.Single();
        Assert.Equal(50,paid.Remaining);
        Assert.Equal(0,Count(s,Line(s).InputId,"flour"));
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
        while(s.Engine.RetailOf(new(1))!.Waiting.FirstOrDefault() is {} pickup)
        {
            Move(s,pickup.Position);
            long count=Math.Min(pickup.Remaining,Inventory(s,Carrier(s)).Capacity/2);
            Do(s,new(ActionKind.Transfer,Source:new(pickup.Inventory),Destination:Carrier(s),ItemId:"flour",Quantity:count));
            Idle(s);
            Put(s,Line(s).InputId,"flour",count);
        }
        Assert.Equal(50,Count(s,Line(s).InputId,"flour"));
        Assert.Single(s.Engine.Ledger(),x=>x.Reason=="WholesalePayment");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProductionBalanceWaitsForMinimumThenImportsOnlyShortfall(bool stable)
    {
        var profile=stable?StableProfile():BalancedCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var s=new GameSession(new(Start("food",3,economy:profile)));
        var producer=Line(s,2);
        var consumer=Line(s);
        Do(s,new(ActionKind.ParkHandcart));
        SupplyTransportTests.Truck(s,"sputnik20");
        Import(s,producer.OutputId,"flour",12,2);
        Move(s,Inventory(s,producer.OutputId).Position,2);
        var sale=Offer(s,minimum:15,limit:15);
        var policy=new EnterpriseMandate(100000,5000,900,StockMode.Series,Capital:false,
            Maintenance:false,RefillShop:false){Planned=true,Target=new("bake_bread",20,20,s.Engine.Tick+1500)};
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:consumer.Id,Mandate:policy));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:consumer.Id,Enabled:true));
        s.AdvanceTo(s.Engine.Tick+60);
        Assert.Equal(0,Line(s).Delegation!.SpentMinor);
        Assert.Equal(12,Count(s,producer.OutputId,"flour"));
        Import(s,producer.OutputId,"flour",3,2);
        Until(s,()=>Line(s).Delegation!.SpentMinor>0);
        Assert.Equal(15*sale.Price,Line(s).Delegation!.SpentMinor);
        Assert.Equal(0,Count(s,producer.OutputId,"flour"));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:consumer.Id,Mandate:policy with {Capital=true}));
        Until(s,()=>Line(s).Delegation!.SpentMinor>15*sale.Price);
        var events=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1).ToArray();
        var purchase=events.Single(x=>x.Type=="ImportPurchased" && x.ItemId=="flour");
        long used=events.Count(x=>x.Sequence<purchase.Sequence && x.Type=="ProductionBatchStarted");
        Assert.Equal(20-15+used,purchase.Quantity);
        Assert.Equal(15*sale.Price+purchase.AmountMinor,Line(s).Delegation!.SpentMinor);
        Assert.Single(s.Engine.Ledger(),x=>x.Reason=="WholesalePayment");
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
        Write(stable?"stable-shortfall":"p5-shortfall",new {local=15,used,imported=purchase.Quantity,paid=Line(s).Delegation!.SpentMinor});
    }
}
