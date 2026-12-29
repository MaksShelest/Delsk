using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class CapacityEconomyTests
{
    [Theory]
    [InlineData(0,65)]
    [InlineData(1,70)]
    [InlineData(2,75)]
    [InlineData(3,80)]
    [InlineData(20,80)]
    public void BudgetAppliesOnlyToNewIncomeAfterAnUnfundedNeed(int periods,int share)
    {
        var original=VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var rule=CapacityEconomy.Create(original,"23-buffer").World.Rules.Industry!.City!.Policy!;
        long savings=periods*rule.DurableBudgetMinor;
        Assert.Equal(share,rule.SpendingShare(65,savings,rule.ReferencePopulation,true));
        Assert.Equal(65,rule.SpendingShare(65,savings,rule.ReferencePopulation,false));
        Assert.Equal(65,(rule with {VariableSpending=false}).SpendingShare(65,savings,rule.ReferencePopulation,true));
        Assert.Equal(65,rule.SpendingShare(65,rule.DurableBudgetMinor-1,rule.ReferencePopulation,true));
    }

    [Theory]
    [InlineData("23",65,200,750,false,false)]
    [InlineData("23-light",65,125,625,true,false)]
    [InlineData("23-city",70,125,625,true,false)]
    [InlineData("23-even",65,150,650,false,false)]
    [InlineData("23-shift",65,200,750,true,false)]
    [InlineData("23-income70",70,100,500,false,false)]
    [InlineData("23-income75",75,100,500,false,false)]
    [InlineData("23-consumption",70,200,750,true,false)]
    [InlineData("23-adaptive",65,100,500,false,true)]
    [InlineData("23-service",65,100,500,false,false)]
    [InlineData("23-adaptive2",65,100,500,false,true)]
    [InlineData("23-trade-supply",70,100,500,false,true)]
    public void CapacityProjectionsAreIsolated(string code,int budget,int flour,int service,bool staffing,bool adaptive)
    {
        var original=VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var basis=DevelopmentEconomy.Create(original);
        var variant=CapacityEconomy.Create(original,code);
        var rules=variant.World.Rules;
        Assert.True(CapacityEconomy.Contains(variant.Id));
        Assert.False(CapacityEconomy.Contains(variant.Id+"-unknown"));
        Assert.NotEqual(basis.VNext!.ProjectionPayloadSha256,variant.VNext!.ProjectionPayloadSha256);
        Assert.Equal(65,basis.World.Rules.CityDemand!.WagePercent);
        Assert.Equal(budget,rules.CityDemand!.WagePercent);
        Assert.Equal(basis.World.Rules.Industry!.City!.Policy!.Shares,rules.Industry!.City!.Policy!.Shares);
        Assert.Equal(service,rules.Industry.Supply!.ServiceTicks);
        Assert.Equal(adaptive,rules.EnterpriseSupply!.Continuous!.AdaptiveMaintenance);
        Assert.Equal(code is "23-adaptive2" or "23-trade-supply",rules.EnterpriseSupply.Continuous.AdaptiveMaintenanceV2);
        Assert.Equal(code=="23-service",rules.EnterpriseSupply.Continuous.ServicePricing);
        Assert.False(rules.EnterpriseSupply.Continuous.ReuseOutput);
        Assert.False(basis.World.Rules.EnterpriseSupply!.Continuous!.AdaptiveMaintenance);
        Assert.Equal(staffing,variant.World.Recipes.Sum(r=>r.RequiredStaff)<basis.World.Recipes.Sum(r=>r.RequiredStaff));
        if (code is "23-light" or "23-city")
        {
            var steel=variant.World.Recipes.Single(r=>r.Id=="smelt_steel");
            Assert.Equal(5,steel.RequiredStaff);
            Assert.Equal(2,steel.MinimumStaff);
        }
        foreach (var id in new[]{"mill_flour","draw_wire","assemble_conveyor"})
        {
            var before=basis.World.Rules.Workshops!.Schedule.Single(s=>s.Id==id);
            var expected=(before.Ticks*(id=="mill_flour" ? flour : 100)+50)/100;
            Assert.Equal(expected,rules.Workshops!.Schedule.Single(s=>s.Id==id).Ticks);
        }
    }
}
