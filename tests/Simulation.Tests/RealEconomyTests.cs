using System.Text;
using System.Text.Json;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class RealEconomyTests
{
    private static EconomyProfile Control() => VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());

    [Theory]
    [InlineData(PlayMaps.CompactValley,3)]
    [InlineData(PlayMaps.Second,3)]
    [InlineData(PlayMaps.LongTract,10)]
    public void IndependentResolvedProfilesAndReplay(string key,int count)
    {
        var control = Control();
        var before = VNextSupportedProfile.Serialize(control);
        var real = EconomyProfile.Read(Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(RealEconomyV1.Create(control))));
        Assert.Equal(before,VNextSupportedProfile.Serialize(control));
        var map = JsonSerializer.Deserialize<ScenarioDefinition>(
            OrdinaryNewGameTests.Text(PlayMaps.NewGameResource(key)[5..]),SimulationJson.Options)!;
        ScenarioDefinition Resolve(EconomyProfile p) => OrdinaryNewGame.Resolve(map,p,new(count,Seed:42,
            StartingIndustry:"woodworking"),vnextBalance:MapDesignTests.Balance()).Scenario;
        var legacy = Resolve(control);
        var world = Resolve(real);
        Assert.Equal(MovementRules.I1,legacy.Economy!.Movement);
        Assert.Equal(20000,legacy.Participants[0].CashMinor);
        Assert.Equal(RealEconomyV1.ProfileId,world.EconomyProfileId);
        Assert.All(world.Participants,p=>Assert.Equal(30000,p.CashMinor));
        Assert.Equal(MovementRules.Real,world.Economy!.Movement);
        Assert.Equal(new[]{30,45,60},world.Economy.Roads!.Stages.Select(s=>s.Speed));
        var s = new GameSession(new SimulationEngine(world));
        StorageC1Tests.Step(s,new(ActionKind.AcceptProvincialSupport));
        StorageC1Tests.Step(s,new(ActionKind.AcceptProvincialSupport),accepted:false);
        var support = s.Engine.ProvincialProgramOf(new(1))!;
        Assert.Equal(36000,support.ParcelReserved);
        Assert.Equal(20000,support.ConstructionReserved);
        var copy = CheckpointStore.Decode(CheckpointStore.Encode(s));
        s.AdvanceTo(5);
        copy.AdvanceTo(5);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(world,s.CommandTape,5).Engine.ComputeStateHash());
    }

    [Fact]
    public void ReachableThreeBeltsInBothEconomies()
    {
        foreach (var profile in new[]{Control(),RealEconomyV1.Create(Control())})
        {
            var map = MapDesignReader.Read(Encoding.UTF8.GetBytes(OrdinaryNewGameTests.Text("long_tract_v1.json")),profile);
            Assert.Equal(PlayMaps.LongTract,PlayMaps.KeyForScenario(map.Id));
            var reach = new ScenarioNavigation(map).DistancesFrom(map.CapitalDemand!.Terminal);
            Assert.All(map.Layout!.IndustrialLots,l=>Assert.True(reach.ContainsKey(l.Entry)));
            var sources = map.ResourceNodes.GroupBy(n=>n.ItemId).ToArray();
            Assert.Equal(8,sources.Length);
            foreach (var group in sources)
            {
                Assert.All(group,n=>Assert.True(reach.ContainsKey(n.Position)));
                long local = group.Where(n=>n.Position.X>=80).Sum(n=>n.Rules!.Capacity);
                Assert.Equal(2*local,group.Where(n=>n.Position.X is >=50 and <80).Sum(n=>n.Rules!.Capacity));
                Assert.Equal(7*local,group.Where(n=>n.Position.X<50).Sum(n=>n.Rules!.Capacity));
                Assert.InRange(group.Where(n=>n.Position.X<50).Min(n=>reach[n.Position]),80,115);
            }
        }
    }

    [Fact]
    public void AllBatchesAndProjectsFitAndShareEnergyAndExperienceRules()
    {
        var w = RealEconomyV1.Create(Control()).World;
        long Volume(IEnumerable<MaterialCost> m) => m.Sum(x=>x.Quantity*w.Items.Single(i=>i.Id==x.ItemId).UnitVolume);
        var rules = w.Rules;
        Assert.Equal(new long[]{60,180,240,500},rules.Fleet!.Models.Take(4).Select(m=>m.CapacityVolume));
        Assert.Equal(new long[]{4000,10000,22000,40000},rules.Development!.ExpansionXp);
        Assert.Equal(69,w.Recipes.Length);
        foreach (var version in rules.ProductionContent!.Versions)
        {
            var r = w.Recipes.Single(x=>x.Id==version.RecipeId);
            Assert.Equal(2*r.FullStaffTicks,r.EnergyPerBatchMinor);
            var expected = ScenarioValidation.RecipeVariant(w.Recipes.Single(x=>x.Id==version.BaseRecipe),version.Version);
            Assert.Equal(expected.OutputQuantity,r.OutputQuantity);
            Assert.Equal(expected.Ingredients.ToArray(),r.Ingredients.ToArray());
            long limit = version.Version == 1 ? 240 : 600;
            Assert.InRange(Volume(r.Ingredients),1,limit);
            Assert.InRange(Volume([new(r.OutputItem,r.OutputQuantity)]),1,limit);
            var product = rules.Development.Industries.SelectMany(i=>i.Products).Single(p=>p.RecipeId==r.Id);
            if(version.Version==1) Assert.InRange(product.XpPerUnit*product.Quantity,96,104);
        }
        foreach(var b in w.BuildingTypes)
        {
            long room=rules.Storage!.GroundCapacity;
            foreach(var l in b.Levels)
            {
                Assert.InRange(Volume(l.Materials),1,room);
                if(b.Kind==BuildingKind.Production)
                {
                    Assert.Equal(l.Level,l.WorkshopSlots);
                    Assert.Equal(l.InputCapacity,l.OutputCapacity);
                    Assert.Equal(new[]{240,600,1200,2400,4000}[l.Level-1],l.InputCapacity);
                }
                room=l.InputCapacity;
            }
        }
    }

    [Fact]
    public void PreparedMillHiresThreeReservesOutputAndPaysOnlyForWork()
    {
        var w=RealEconomyV1.Create(Control()).World;
        var recipe=w.Recipes.Single(r=>r.Id=="saw_planks") with { Id="d1-plank" };
        var fixture=WorkshopD1Tests.Definition(staff:0,output:240);
        var scenario=fixture with
        {
            Items=fixture.Items.Select(i=>w.Items.SingleOrDefault(x=>x.Id==i.Id)??i).ToArray(),
            Recipes=fixture.Recipes.Select(r=>r.Id==recipe.Id?recipe:r).ToArray(),
            Economy=fixture.Economy! with { Workshops=w.Rules.Workshops },
            Labor=w.Labor,
            BuildingTypes=fixture.BuildingTypes!.Select(t=>t.Id=="d1-prepared"
                ? t with { Levels=t.Levels.Select(l=>l with { InputCapacity=240,WageMinor=15 }).ToArray() } : t).ToArray()
        };
        var s=new GameSession(new SimulationEngine(scenario));
        WorkshopD1Tests.Supply(s,wood:48,grain:0);
        WorkshopD1Tests.Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
        s.AdvanceTo((s.Engine.Tick/10+3)*10);
        var line=WorkshopD1Tests.Lines(s).Single();
        Assert.Equal(3,line.Staff);
        Assert.Equal(100,line.ProductivityPercent);
        Assert.Equal(36,StorageC1Tests.Inventory(s,WorkshopD1Tests.Enterprise(s).OutputId).ReservedCapacity);
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
        s.AdvanceTo(s.Engine.Tick+90);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        var idle=WorkshopD1Tests.Lines(s).Single();
        Assert.Equal(3,idle.CompletedBatches);
        Assert.Equal(0,idle.Staff);
        Assert.Equal(72,idle.ServicePaidMinor);
        Assert.Equal(48,s.Engine.Inspect().Flows.Single(f=>f.ItemId=="wood").RecipeInput);
    }
}
