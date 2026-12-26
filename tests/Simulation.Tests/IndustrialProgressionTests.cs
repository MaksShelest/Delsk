using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class IndustrialProgressionTests
{
    internal static EconomyProfile Profile(int pace=4) =>
        IndustrialEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()),pace);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void EveryLevelRetainsItsEarlierRecipesAndNeverSlows(int pace)
    {
        var p=Profile(pace);
        var world=p.World;
        var rules=world.Rules.Workshops!;
        Assert.Equal(110,world.Recipes.Length);
        Assert.Equal(IndustrialEconomy.ProfileId,EconomyProfile.Read(
            System.Text.Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(p))).Id);
        int combinations=0;
        foreach(var type in world.BuildingTypes.Where(b=>b.Kind==BuildingKind.Production))
        foreach(var l in type.Levels)
        foreach(string id in l.UnlockedRecipes)
        {
            combinations++;
            var r=world.Recipes.Single(r=>r.Id==id);
            Assert.InRange(r.RequiredStaff,r.MinimumStaff,l.StaffCapacity);
            long ticks=rules.BatchTicks(r,l.Level);
            Assert.InRange(ticks,1,r.FullStaffTicks);
            if(l.Level==5)continue;
            Assert.Contains(id,type.Levels[l.Level].UnlockedRecipes);
            Assert.True(rules.BatchTicks(r,l.Level+1)<=ticks);
        }
        Assert.Equal(254,combinations);
        Assert.NotEqual(IndustrialEconomy.ProfileId,EconomyCatalog.Choices.Single(c=>c.IsCurrent).Id);
        _=new SimulationEngine(Start(level:1,economy:p));
    }

    [Fact]
    public void ActiveCycleRestoresAndOnlyOwnPaidProductsCreditExperience()
    {
        var s=new GameSession(new(Start("food",1,economy:Profile())));
        var line=Line(s);
        var shop=Shop(s);
        Do(s,new(ActionKind.SetShelf,Building:shop.Id,ItemId:"bread",Enabled:true,UnitPriceMinor:400));
        Import(s,shop.InputId,"bread",3);
        s.AdvanceTo(s.Engine.Tick+160);
        Assert.DoesNotContain(s.Engine.InspectDevelopment()!.Grants,g=>g.Source=="Paid");
        Import(s,line.InputId,"flour",4);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
        Until(s,()=>Line(s).BatchId!=0);
        var copy=Resume(s);
        s.AdvanceTo(s.Engine.Tick+100); copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(4,Line(s).CompletedBatches);
        long q=Count(s,line.OutputId,"bread");
        Assert.Equal(12,q);
        Move(s,Inventory(s,line.OutputId).Position);
        Do(s,new(ActionKind.Transfer,Source:line.OutputId,Destination:Carrier(s),ItemId:"bread",Quantity:q));
        Idle(s);
        Put(s,shop.InputId,"bread",q);
        s.AdvanceTo(s.Engine.Tick+350);
        var paid=s.Engine.InspectDevelopment()!.Grants.Where(g=>g.Source=="Paid").ToArray();
        Assert.InRange(paid.Sum(g=>g.Quantity),1,q);
        Assert.Equal(paid.Length,paid.DistinctBy(g=>g.SourceId).Count());
        var events=s.Engine.EventsSince(0);
        foreach(var g in paid)
            Assert.Contains(events,x=>x.Type=="IndustryExperienceEarned" && x.ReasonCode=="Paid" &&
                x.EntityId==events[(int)g.SourceId-1].EntityId && g.Tick==x.Tick);
        Replay(s);
    }
}
