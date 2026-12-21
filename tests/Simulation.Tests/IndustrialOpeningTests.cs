using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class IndustrialOpeningTests
{
    private static EconomyProfile Lab() => RealEconomyV19.Create(
        VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    private static ScenarioDefinition City(OrdinaryGameOptions options, EconomyProfile? profile=null) =>
        OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile??Lab(),options,
            vnextBalance:MapDesignTests.Balance()).Scenario;

    [Fact]
    public void ClassicRulesStaySeparateAndOpeningOnlyFiltersTheStart()
    {
        var old=EconomyCatalog.ForNewGame(MobileEquipmentI4Tests.Profile(),9);
        var options=new OrdinaryGameOptions(7,Seed:42);
        var control=City(options,old);
        var legacy=StartingSpecializations.Directions.Select(d=>d.IndustryId).ToArray();
        Assert.Equal(4,legacy.Length);
        Assert.Equal(4,StartingSpecializations.Eligible(control).Count());
        Assert.False(StartingSpecializations.ChainReady(control,"machinery"));
        Assert.False(StartingSpecializations.StarterProduct("motor",false));
        Assert.True(StartingSpecializations.StarterProduct("motor",true));
        Assert.Throws<ArgumentException>(()=>City(options with {AvailableIndustries=legacy},old));
        var limited=City(options with {AvailableIndustries=legacy});
        Assert.Equal(control.StartingSpecializationRoster,limited.StartingSpecializationRoster);
        Assert.Contains(limited.BuildingTypes!,t=>t.Id=="machinery");
        Assert.Contains(limited.Recipes,r=>r.Id=="assemble_motor");
        foreach (var bad in new string[][] { [], ["unknown"], ["dairy","dairy"] })
            Assert.Throws<ArgumentException>(()=>City(options with {AvailableIndustries=bad}));
        Assert.Throws<ArgumentException>(()=>City(options with {AvailableIndustries=legacy,StartingIndustry="machinery"}));
        Assert.Throws<ArgumentException>(()=>City(options with {SpecializationMode="manual"}));
        var random=options with {SpecializationMode="random",AvailableIndustries=["electronics","machinery"]};
        var chosen=City(random).StartingSpecializationRoster!;
        Assert.Equal(chosen,City(random).StartingSpecializationRoster);
        Assert.All(chosen,x=>Assert.Contains(x.IndustryId,random.AvailableIndustries!));
        var manual=City(options with {SpecializationMode="manual",SpecializationRoster=chosen});
        Assert.Equal(chosen.Select(x=>x.IndustryId),manual.StartingSpecializationRoster!.Select(x=>x.IndustryId));
    }

    [Fact]
    public void EightFundedStartsBuildProduceSettleAndRestore()
    {
        var profile=Lab();
        var city=City(new(7,Seed:42,SpecializationMode:"balanced"),profile);
        city=city with {Elections=city.Elections! with {PauseForBallots=false}};
        var roster=city.StartingSpecializationRoster!;
        Assert.Equal(8,roster.Select(a=>a.IndustryId).Distinct().Count());
        Assert.Equal(8,StartingSpecializations.Eligible(city).Count());
        var session=new GameSession(new(city));
        Assert.True(session.Engine.ObserveController(new(1),true).Economics!.IndustrialOpening);
        var agents=new List<IController>();
        foreach (var a in roster)
        {
            var d=StartingSpecializations.ForProgram(a.IndustryId)!;
            Assert.True(StartingSpecializations.ChainReady(city,a.IndustryId));
            var recipe=city.Recipes.Single(r=>r.Id==d.RecipeId);
            var kit=session.Engine.ProvincialProgramOf(new(a.ActorId))!.Restricted;
            var quote=StartingSpecializations.Package(city,a.ActorId,a.IndustryId);
            foreach (var i in recipe.Ingredients)
            {
                long n=kit.Single(k=>k.ItemId==i.ItemId).Quantity-quote.Construction.Where(k=>k.ItemId==i.ItemId).Sum(k=>k.Quantity);
                Assert.True(n>=i.Quantity*quote.BatchCount);
                Assert.Equal(n*quote.BaseUnits,(quote.BaseUnits+quote.ExtraUnits)*i.Quantity*quote.BatchCount);
            }
            var cfg=AlgorithmicController.WithEconomy(new(a.ActorId,d.InputItem,Difficulty:NpcDifficulty.Medium,
                CoherentEconomy:true,PoliticalBudgetMinor:5000),profile.Npc);
            Assert.True(AutonomousConfiguration.HasInput(city,cfg));
            Assert.False(AutonomousConfiguration.HasInput(city,cfg with {PreferredInput="nonexistent"}));
            agents.Add(new EntrepreneurController(cfg,"V2R6311"));
        }
        session.AttachControllers(agents);
        session.AdvanceTo(380);
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(session));
        copy.RestoreControllers(AlgorithmPolicies.Restore);
        session.AdvanceTo(1100);
        copy.AdvanceTo(1100);
        Assert.Equal(session.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(session.ComputeControllerStateHash(),copy.ComputeControllerStateHash());
        Assert.Equal(session.CommandTape,copy.CommandTape);
        var state=session.Engine.Inspect();
        Assert.Equal(state.InitialMoneyMinor+state.ExternalMoneyInMinor-state.ExternalMoneyOutMinor,
            state.Accounts.Sum(a=>a.BalanceMinor));
        Assert.All(state.Inventories.SelectMany(i=>i.Stock),x=>Assert.InRange(x.Reserved,0,x.Quantity));
        foreach (var a in roster)
        {
            var item=StartingSpecializations.ForProgram(a.IndustryId)!.OutputItem;
            var events=session.Engine.EventsSince(0).Where(e=>e.ActorId?.Value==a.ActorId).ToArray();
            Assert.Single(events,e=>e.Type=="ProvincialSupportAccepted");
            Assert.Contains(events,e=>e.Type=="BuildingConstructed" && e.ReasonCode==a.IndustryId);
            Assert.Contains(events,e=>e.Type=="ProductionCompleted" && e.ItemId==item);
            Assert.Contains(events,e=>e.Type is "CapitalSaleSettled" or "ProvincialOutputPurchased" or "ResidentPurchase" &&
                e.ItemId==item && e.AmountMinor>0);
        }
    }

    [Fact]
    public void SellerOnlyGeneratesListingForVisibleFundedDemand()
    {
        var city=FreeTradeTests.City(9);
        var o=new SimulationEngine(city).ObserveController(new(1),true);
        var inventory=o.Enterprises.Single().OutputId;
        var item=o.Map.Recipes.Single(r=>r.Id==o.Enterprises.Single().RecipeId).OutputItem;
        var settings=new ControllerSettings(1,"steel",Difficulty:NpcDifficulty.Medium);
        bool Listing(long funded)
        {
            var m=new BusinessMemory {Economy=new(){Recovery=new("V2R6311"),FirstTick=0}};
            var b=new Business(o with {
                Inventories=[..o.Inventories.Select(i=>i.Id==inventory?i with {Stock=[new(item,1,0)]}:i)],
                Retail=o.Retail! with {Demand=[new(2,item,1,10000,0,false,funded)],Residents=[]}
            },settings,m);
            var rows=new List<AlgorithmicController.ResearchDecision>();
            Sales.Generate(b,new Options(b,rows.Add),b.Lines[0],item);
            return rows.Any(x=>x.Stage=="Candidate" && x.Goal=="OpenShelf");
        }
        Assert.False(Listing(0));
        Assert.True(Listing(1));
    }
}
