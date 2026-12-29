using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    private static EconomyProfile DevelopmentProfile() =>
        DevelopmentEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    [Fact]
    public void DevelopmentEconomyKeepsASeparateControllerAndBoundedPublicReports()
    {
        var c=new EntrepreneurController(Settings,"V18");
        var p=c.Memory.Production!;
        var book=c.Memory.Portfolio!;
        Assert.True(book.Development && book.Stable);
        Assert.False(book.Balanced || book.Cooperative);
        PublicKit kit=new(7,200,1000,300000,"Open",[1,2],[],[])
            {Intentions=[new(2,"prochip"),new(1,"drive")]};
        for(long tick=0;tick<1000;tick+=20) p.ObserveIntentions(tick,1,kit,1000);
        Assert.Equal(new AnnouncedPart(2,"prochip",3000),Assert.Single(p.Rivals!));
        book.Mandates=new(){{11,"id"}};
        var saved=c.Capture();
        Assert.Equal(EntrepreneurController.DevelopmentKind,saved.Kind);
        var copy=Assert.IsType<EntrepreneurController>(AlgorithmPolicies.Restore(saved));
        Assert.Equal(saved.StateJson,copy.Capture().StateJson);
        Assert.True(copy.Memory.Portfolio!.OwnOrder(11,"id"));
        Assert.False(copy.Memory.Portfolio!.OwnOrder(11,"other"));
        copy.Memory.Production!.ObserveIntentions(3000,1,null,1000);
        Assert.Empty(copy.Memory.Production!.Rivals!);
        Assert.Throws<CheckpointException>(()=>AlgorithmPolicies.Restore(saved with {Kind=EntrepreneurController.StableKind}));
        foreach(var prior in new[]{"V14","V15","V15.1","V16","V17"})
        {
            var old=new EntrepreneurController(Settings,prior).Capture();
            Assert.DoesNotContain("\"development\":true",old.StateJson);
            Assert.Equal(old.StateJson,AlgorithmPolicies.Restore(old).Capture().StateJson);
        }
    }

    [Theory]
    [InlineData(true,false,true)]
    [InlineData(false,false,false)]
    [InlineData(true,true,false)]
    public void DevelopmentEconomyRestoresOwnStalledSupplyOnly(bool known,bool paused,bool renew)
    {
        var s=new GameSession(new(Start(economy:DevelopmentProfile())));
        var c=new EntrepreneurController(Settings,"V18");
        var e=Line(s);
        var policy=new EnterpriseMandate(1,1000,1,Capital:false,Paused:paused){Planned=true};
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:e.Id,Mandate:policy));
        var b=View(s,c);
        var l=Assert.Single(b.Lines);
        if(known) b.Portfolio!.Mandates=new(){{l.Id,l.Plant.Delegation!.Command}};
        b.Lines[0]=l with {Price=5000,Buyers=20,Stalled=b.CrisisTicks,Blocker="NoInputs",
            Workshop=l.Workshop with {Enabled=true}};
        var options=new Options(b,null);
        LivingStrategy.Review(b,options,b.Living!);
        var change=options.Candidates.Where(x=>x.Goal=="SupplySeries").ToArray();
        if (!renew) { Assert.Empty(change);return; }
        var update=Assert.Single(Assert.Single(change).Steps);
        var revised=Assert.IsType<EnterpriseMandate>(update.Mandate);
        Assert.True(revised.Capital && revised.BudgetMinor>1 && revised.CeilingMinor>1);
        Assert.Equal(policy.ReserveMinor,revised.ReserveMinor);
        Do(s,update);
        Assert.False(c.Memory.Portfolio!.OwnOrder(l.Id,Line(s).Delegation!.Command));
        s.Engine.ValidateInvariants();
    }

    [Fact]
    public void DevelopmentEconomyProtectsPracticeAndPaidStock()
    {
        var s=new GameSession(new(Start("electronics",3,economy:DevelopmentProfile())));
        var c=new EntrepreneurController(Settings,"V18");
        var b=View(s,c);
        var l=Assert.Single(b.Lines);
        var batch=l.Recipe.OutputQuantity;
        Assert.False(GrowthMemory.Surplus(b,l with {Held=batch}));
        Assert.True(GrowthMemory.Surplus(b,l with {Held=10000}));
        b.Plan!.Component=l.Product;
        Assert.False(GrowthMemory.Surplus(b,l with {Held=10000}));
        b.Plan.KitUnits=2;
        var line=l with {Recipe=b.O.Map.Recipes.First(r=>r.Id=="make_prochip"),Held=1};
        b.Plan.Component=line.Product;
        b.Industry!.Technology=new("electronics",line.Product,1,100,10,70000,1,100,100,100,100,100,1000,100,l.Id);
        b.Industry.Focus=new(1,l.Id,"electronics","Product",line.Recipe.Id,line.Product,3,1,0,10,1,2,1,1,0,5,1000,3,2,200);
        Assert.Equal(1,b.Industry.PracticeBatches(b,line));
        b.Plan.Component=null;
        Assert.Equal(0,b.Industry.PracticeBatches(b,line));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DevelopmentEconomyRespectsExistingExternalBudget(bool signed)
    {
        var p=DevelopmentProfile();
        var exchange=p.World.Rules.Industry!.City!.Policy!.Exchange!;
        var old=StableProfile().World.Rules.Industry!.City!.Policy!.Exchange!;
        Assert.Equal(old.BudgetMinor,exchange.BudgetMinor);
        Assert.Equal(old.Parts.ToArray(),exchange.Parts.ToArray());
        Assert.False(old.SeparateComponents);
        Assert.True(exchange.SeparateComponents);
        var s=new GameSession(new(Start(economy:p,npcCount:10)));
        s.Step();
        var kit=Assert.IsType<PublicKit>(s.Engine.RetailOf(new(1))!.Kit);
        if(signed) Do(s,new(ActionKind.AcceptKit,ContractId:kit.Id,ItemId:"drive"));
        s.AdvanceTo(kit.AcceptUntil+1);
        var orders=s.Engine.Observe(new(1)).CapitalOffers
            .Where(x=>x.ItemId is "drive" or "prochip" && x.RemainingQuantity>0).ToArray();
        Assert.Equal(signed?1:2,orders.Length);
        Assert.All(orders,x=>Assert.Equal(1,x.RemainingQuantity));
        Assert.Equal(signed?"Open":"Expired",s.Engine.RetailOf(new(1))!.Kit!.Status);
        s.Engine.ValidateInvariants();
        Replay(s);
    }
}
