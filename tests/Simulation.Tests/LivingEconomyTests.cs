using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class LivingEconomyTests
{
    internal static ScenarioDefinition City(bool linked=false)
    {
        var profile=LivingEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var d=Start(level:1);
        var world=profile.World;
        var scenario=d with { EconomyProfileId=profile.Id, Logistics=world.Logistics,
            Economy=world.Rules with {Movement=d.Economy!.Movement!.At(1.2m), VehicleControl=d.Economy.VehicleControl} };
        if (!linked) return scenario;
        var lot=d.Layout!.IndustrialLots.Single(x=>x.Cells.Contains(d.Buildings!.Single(b=>b.Id==102).Position));
        return scenario with {
            Buildings=[..d.Buildings!.Select(b=>b.Id==102?b with {OwnerId=1}:b)],
            Plots=[..d.Plots!.Select(p=>lot.Cells.Contains(p.Position)?p with {OwnerId=1}:p)]
        };
    }

    private static EnterpriseMandate Plan(long budget=100000) => new(budget,10000,3000,StockMode.Extended,Capital:true);

    private static void StartLine(GameSession session,EnterpriseId plant,EnterpriseMandate settings)
    {
        Do(session,new(ActionKind.BuyLogistics,Enterprise:plant));
        Do(session,new(ActionKind.SetSupplyPolicy,Enterprise:plant,Mandate:settings));
        Do(session,new(ActionKind.SetProductionEnabled,Enterprise:plant,Enabled:true));
    }

    [Fact]
    public void PausedPairFinishesPaidCargoAndRetainsBudget()
    {
        var s=new GameSession(new(City()));
        var e=Line(s);
        var plan=Plan(5000);
        Do(s,new(ActionKind.BuyLogistics,Enterprise:e.Id));
        StartLine(s,e.Id,plan);
        Do(s,new(ActionKind.BuyLogistics,Enterprise:e.Id),2,false);
        Until(s,()=>s.Engine.Inspect().Logistics.Any(l=>l.Trip?.Freight?.Cargo>0));
        var snapshot=Resume(s);
        s.Step(); snapshot.Step();
        Assert.Equal(s.Engine.ComputeStateHash(),snapshot.Engine.ComputeStateHash());
        long used=Line(s).Delegation!.SpentMinor;
        Assert.InRange(used,1,plan.BudgetMinor);
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:e.Id,Mandate:plan with {Paused=true}));
        Until(s,()=>s.Engine.Inspect().Logistics.All(l=>l.Trip==null));
        var world=s.Engine.Inspect();
        Assert.True(world.Logistics.Sum(l=>l.CompletedTrips)>0);
        Assert.Equal(used,Line(s).Delegation!.SpentMinor);
        Assert.Contains(s.Engine.Ledger(),x=>x.Reason=="LogisticsWages" && x.AmountMinor>0);
        Assert.All(world.Logistics,l=>Assert.Empty(world.Inventories.Single(i=>i.Id==l.CargoInventory).Stock));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:e.Id,Mandate:plan));
        Assert.Equal(used,Line(s).Delegation!.SpentMinor);
        Replay(s);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void DelegateProductionWithoutOwner(bool linked)
    {
        var s=new GameSession(new(City(linked)));
        var shop=Shop(s);
        Do(s,new(ActionKind.SetShelf,Building:shop.Id,ItemId:"bread",Enabled:true,UnitPriceMinor:432));
        if (linked)
        {
            Do(s,new(ActionKind.SetRecipe,Enterprise:new(102),RecipeId:"mill_flour"));
            StartLine(s,new(102),Plan());
        }
        StartLine(s,new(101),Plan() with { Capital=!linked });
        var before=s.Engine.Inspect();
        long tick=before.Tick;
        s.AdvanceTo(tick+3000);
        var after=s.Engine.Inspect();
        var events=s.Engine.EventsSince(0).Where(x=>x.Tick>tick && x.ActorId?.Value==1).ToArray();
        long Cash(WorldView w)=>w.Accounts.Single(x=>x.Id==w.Participants.Single(p=>p.Id.Value==1).AccountId).BalanceMinor;
        var rows=after.Enterprises.Where(e=>e.OwnerId.Value==1).Select(e=>new {e.Id,e.CompletedBatches,e.ReasonCode,e.Delegation}).ToArray();
        Write(linked?"linked":"single",new {start=tick,end=after.Tick,delta=Cash(after)-Cash(before),rows,
            receipts=events.GroupBy(x=>(x.Type,x.ItemId)).Select(x=>new {x.Key.Type,x.Key.ItemId,n=x.Count(),units=x.Sum(e=>e.Quantity),paid=x.Sum(e=>e.AmountMinor)})});
        Assert.Equal(linked?2:1,rows.Length);
        Assert.All(rows,e=>Assert.True(e.CompletedBatches>0,e.ToString()));
        Assert.Contains(events,x=>x.Type=="ShelfSale" && x.AmountMinor>0);
        Assert.All(after.Logistics,l=>Assert.True(l.CompletedTrips>0));
        Assert.Equal(before.Population,after.Population);
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }
}
