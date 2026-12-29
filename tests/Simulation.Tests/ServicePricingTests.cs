using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;

namespace Simulation.Tests;

public sealed class ServicePricingTests
{
    [Fact]
    public void ServicePricingRequiresForecastAndLeavesOldTermsUnchanged()
    {
        var old=new ContinuousSupplyRules {ForecastOrders=true};
        Assert.DoesNotContain("ServicePricing",JsonSerializer.Serialize(old));
        (old with {ServicePricing=true}).Validate();
        Assert.Throws<ArgumentException>(()=>(new ContinuousSupplyRules {ServicePricing=true}).Validate());
    }

    [Fact]
    public void ServicePricingCountsOnlyLostWorkAndWasteWithinTheHorizon()
    {
        long Loss(int condition,long work,long profit=1000,long inputs=200) =>
            ServicePurchase.AvoidedLoss(condition,work,10,profit,inputs,4000,1200);
        Assert.Equal(0,Loss(10000,350));
        Assert.Equal(0,Loss(8000,9));
        Assert.Equal(0,Loss(1000,500,0));
        // На сороковом такте без устранения долга начинается падение
        // выпуска на 5%. Остаётся 60 тактов из 100, т.е. 0,3 партии.
        Assert.Equal(300,Loss(9100,100));
        Assert.True(Loss(5000,100)>Loss(5000,100,inputs:0));
    }

    private static GameSession City()
    {
        var profile=CapacityEconomy.Create(
            VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()),"23-service");
        var world=Start(level:2,economy:profile);
        var rules=world.Economy!;
        var industry=rules.Industry!;
        // Ускорены износ и восстановление для короткого опыта.
        var scenario=world with {Economy=rules with {Industry=industry with {
            WearTicks=28,RepairTicks=40,Supply=industry.Supply! with {ServiceTicks=56} }}};
        var s=new GameSession(new(scenario),researchMode:ResearchMode.Fast);
        var plant=Line(s);
        Import(s,plant.InputId,"plank",12);
        Import(s,plant.InputId,"flour",30);
        Do(s,new(ActionKind.BuyLogistics,Enterprise:plant.Id));
        var order=new EnterpriseMandate(20000,6000,1236,Capital:true,Supply:false,RefillShop:false){Planned=true};
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:order));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        Until(s,()=>s.Engine.Conditions(new(1)).Single(x=>x.Kind=="plant").Warning>=20);
        return s;
    }

    private static Intent[] Proposals(ControllerObservation o,bool own=true,long price=3000)
    {
        var e=o.Enterprises.Single();
        var w=e.Workshops.Single();
        var product=o.Map.Recipes.Single(x=>x.Id==w.RecipeId).OutputItem;
        // Задана только память об оплаченных продажах и частоте работы.
        // Долг, условия, деньги и выдачу читаем из наблюдения Core.
        var memory=new BusinessMemory {Integration=8,Portfolio=new(){Development=true,Stable=true,
            Mandates=new(){{e.Id.Value,own ? e.Delegation!.Command : "other"}},
            History=[new(){Id=w.Id,Recipe=w.RecipeId,Samples=80,Running=45,Completed=12}]}};
        memory.Sales.Add(new(product,o.Tick/250,200,200*price));
        var business=new Business(o,new(1,"flour",BaseWageMinor:5),memory);
        var options=new Options(business,null);
        Supply.Consumables(business,options,business.Lines.Single());
        return options.Candidates.Where(i=>i.Details.Constraint=="ServiceDebt").ToArray();
    }

    [Fact]
    public void ServicePricingRequiresOwnMandateAndBuysOnlyUncoveredDebt()
    {
        var s=City();
        ControllerObservation View()=>s.Engine.ObserveController(new(1),true);
        var o=View();
        var e=o.Enterprises.Single();
        var original=e.Delegation!;
        var p=o.Retail!.Service.Single(x=>x.Kind=="plant").Parts.Single(x=>x.Item=="steel");
        Assert.Equal(1,p.Due);
        Assert.Equal(0,p.Stock);
        Assert.Empty(Proposals(o,own:false));
        Assert.Empty(Proposals(o,price:1));
        var terms=o.Economics!.EnterpriseSupply!;
        Assert.Empty(Proposals(o with {Economics=o.Economics with {EnterpriseSupply=terms with {
            Continuous=terms.Continuous! with {ServicePricing=false} }}}));
        var raised=original with {Policy=original.Policy with {CeilingMinor=3000}};
        Assert.Empty(Proposals(o with {Enterprises=[e with {Delegation=raised}]}));
        var locked=original with {Policy=original.Policy with {ReserveMinor=o.Account.AvailableMinor}};
        Assert.Empty(Proposals(o with {Enterprises=[e with {Delegation=locked}]}));
        var choice=Assert.Single(Proposals(o));
        var buy=Assert.Single(choice.Steps);
        Assert.Equal(ActionKind.BuyImport,buy.Kind);
        Assert.Equal(p.Due,buy.Quantity);
        Assert.True(buy.MaximumPriceMinor>original.Policy.CeilingMinor);
        Assert.True(choice.Details.Benefit>choice.Details.Cost);
        Do(s,buy);
        Assert.Empty(Proposals(View()));
        Until(s,()=>s.Engine.EventsSince(0).Any(x=>x.Type=="MaintenanceUsed" &&
            x.EntityId==e.Id.Value && x.ItemId=="steel"));
        var paid=Assert.Single(s.Engine.EventsSince(0),x=>x.Type=="ImportPurchased" && x.ItemId=="steel");
        Assert.Equal(1,paid.Phase);
        Assert.Equal(buy.Quantity*buy.MaximumPriceMinor,paid.AmountMinor);
        Assert.Equal(original.Policy,Line(s).Delegation!.Policy);
        Assert.Equal(original.SpentMinor,Line(s).Delegation!.SpentMinor);
        Assert.Contains(s.Engine.EventsSince(0),x=>x.Type=="FreightUnitsReceived" && x.ItemId=="steel");
        s.Engine.ValidateInvariants();
        var restored=FreeTradeTests.Resume(s);
        Assert.Equal(s.Engine.ComputeStateHash(),restored.Engine.ComputeStateHash());
    }
}
