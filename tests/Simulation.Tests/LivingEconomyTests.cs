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

    [Theory]
    [InlineData(0,26)]
    [InlineData(1,16)]
    public void DelegatedRefillFitsTheLotAfterKeepingStock(long keep,long delivered)
    {
        var world=City();
        var s=new GameSession(new(world with {Buildings=[..world.Buildings!.Select(b=>b.Id==101?b with {Level=3}:b)]}));
        var plant=Line(s);
        var shop=Shop(s);
        Import(s,plant.OutputId,"bread",26);
        Import(s,plant.InputId,"box",1);
        Do(s,new(ActionKind.PackGoods,Source:plant.OutputId,ItemId:"bread",Quantity:26,Enabled:true));
        Do(s,Sale(shop,"bread",1500));
        Do(s,new(ActionKind.BuyLogistics,Enterprise:plant.Id));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:Plan() with {Supply=false,Maintenance=false,Keep=keep}));
        Until(s,()=>s.Engine.Inspect().Logistics.Single().Trip!=null);
        var trip=s.Engine.Inspect().Logistics.Single().Trip!;
        Assert.Equal(delivered,trip.Quantity);
        Assert.Equal(16,trip.Freight!.GroupVolume);
        Assert.Equal(16,StorageC1Tests.Inventory(s,shop.InputId).ReservedCapacity);
        var copy=Resume(s);
        Until(s,()=>Count(s,shop.InputId,"bread")==delivered);
        Assert.Equal(26-delivered,Count(s,plant.OutputId,"bread"));
        Assert.Equal(keep==0?26:0,StorageC1Tests.Inventory(s,shop.InputId).Stock.Single().Packed);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(copy.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
        Replay(s);
    }

    [Fact]
    public void LocalSupplyRecoversAfterShortageWithoutAnotherOwnerCommand()
    {
        var s=new GameSession(new(City()));
        var plant=Line(s).Id;
        var order=Plan() with {Capital=false,Stock=StockMode.Minimal};
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant,Mandate:order));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant,Enabled:true));
        s.AdvanceTo(40);
        Assert.Equal("NoCarrier",Line(s).Delegation!.Reason);
        Do(s,new(ActionKind.BuyLogistics,Enterprise:plant));
        long setup=s.Engine.Tick;
        s.AdvanceTo(120);
        Assert.Equal(0,Line(s).CompletedBatches);
        Assert.Equal(0,Line(s).Delegation!.SpentMinor);
        Produce(s,2,"grain",8,"mill_flour");
        Do(s,new(ActionKind.OfferWholesale,Building:new(102),ItemId:"flour",UnitPriceMinor:200,
            Quantity:8,Wholesale:new(0,1,1000)),2);
        Until(s,()=>Line(s).CompletedBatches>0);
        Assert.DoesNotContain(s.CommandTape,c=>c.SubmittedAtTick>=setup && c.AuthenticatedActor.Value==1);
        Assert.True(s.Engine.Inspect().Logistics.Single().CompletedTrips>0);
        Assert.Equal(Line(s).Delegation!.SpentMinor,s.Engine.Ledger()
            .Where(p=>p.Reason=="WholesalePayment").Sum(p=>p.AmountMinor));
        Replay(s);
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

    [Fact]
    public void PublicLotIsPaidOnceKeepsReserveAndExpires()
    {
        var s=new GameSession(new(City()));
        Produce(s,2,"grain",6,"mill_flour");
        long count=Count(s,Line(s,2).OutputId,"flour");
        Do(s,new(ActionKind.OfferWholesale,Building:new(102),ItemId:"flour",UnitPriceMinor:200,Quantity:count,
            Wholesale:new(0,2,60,count-2)),2);
        var w=s.Engine.RetailOf(new(1))!.Wholesale.Single();
        Assert.Equal(2,w.Available);
        var buy=new GameAction(ActionKind.CollectWholesale,ContractId:w.Order.Id,Quantity:2,Enabled:true);
        Do(s,buy,2,false);
        Do(s,buy);
        Do(s,buy,3,false);
        Assert.Empty(s.Engine.RetailOf(new(3))!.Wholesale.Single().Order.History);
        Assert.Equal(400,s.Engine.Ledger().Single(p=>p.Reason=="WholesalePayment").AmountMinor);
        Assert.Equal(count-2,Count(s,Line(s,2).OutputId,"flour"));
        var paid=s.Engine.RetailOf(new(1))!.Waiting.Single();
        Assert.Equal(w.Order.Position,paid.Position);
        Replay(s);
        s.AdvanceTo(w.Order.End);
        Do(s,buy,3,false);
        Assert.Equal("Expired",s.Engine.RetailOf(new(2))!.Wholesale.Single().Order.Status);
        StartLine(s,new(101),Plan(0) with {Capital=false});
        Until(s,()=>s.Engine.RetailOf(new(1))!.Waiting.Length==0);
        Until(s,()=>Line(s).CompletedBatches>0);
        Replay(s);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void RecurringWholesaleSelfCollectionAndFiring(bool open)
    {
        var s=new GameSession(new(City()));
        Produce(s,2,"grain",8,"mill_flour");
        Do(s,new(ActionKind.OfferWholesale,Building:new(102),ItemId:"flour",UnitPriceMinor:200,Quantity:8,
            Wholesale:new(open?0:1,1,1000)),2);
        var w=s.Engine.RetailOf(new(1))!.Wholesale.Single();
        if (!open) Do(s,new(ActionKind.AcceptWholesale,ContractId:w.Order.Id));
        StartLine(s,new(101),Plan() with {Capital=false,Stock=StockMode.Minimal});
        Until(s,()=>s.Engine.Ledger().Count(p=>p.Reason=="WholesalePayment")>=2,950);
        var line=s.Engine.Inspect().Logistics.Single();
        Do(s,new(ActionKind.SetWage,Group:line.GroupId,WageMinor:0));
        Until(s,()=>s.Engine.Inspect().Logistics.Single().Trip==null);
        long finished=s.Engine.Tick;
        s.AdvanceTo(finished+100);
        Assert.DoesNotContain(s.Engine.Ledger(),p=>p.Tick>finished && p.Reason=="LogisticsWages");
        Assert.Equal("NoCarrier",Line(s).Delegation!.Reason);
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
