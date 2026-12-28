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
    [InlineData("sputnik_mini",18)]
    [InlineData("sputnik20",50)]
    public void ProductionBalanceBuysMoreThanTwelveBatches(string model,int first)
    {
        var profile=BalancedCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var d=Start("food",3,economy:profile);
        var s=new GameSession(new(d));
        var plant=Line(s);
        Do(s,new(ActionKind.ParkHandcart));
        SupplyTransportTests.Truck(s,model);
        var order=new EnterpriseMandate(100000,5000,900,StockMode.Series,Capital:true,Maintenance:false,
            RefillShop:false){Planned=true,Target=new("bake_bread",50,10,s.Engine.Tick+500)};
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        Until(s,()=>Line(s).CompletedBatches>=18,1400);
        var actions=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1 && x.ItemId=="flour").ToArray();
        var purchases=actions.Where(x=>x.Type=="ImportPurchased").Select(x=>x.Quantity).ToArray();
        Assert.Equal(first,purchases[0]);
        Assert.Contains(actions,x=>x.Type=="LogisticsTripCompleted" && x.Quantity==first);
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
        Write("p5-"+model,new {first,purchases,s.Engine.Tick,paid=Line(s).Delegation!.SpentMinor,
            wages=s.Engine.EventsSince(0).Where(x=>x.Type=="LogisticsWagesPaid").Sum(x=>x.AmountMinor)});
    }
}
