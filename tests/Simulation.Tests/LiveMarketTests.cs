using System.Diagnostics;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class LiveMarketTests
{
    internal static GameSession World(int ttl=60)
    {
        var d=Definition(true);
        return new(new(d with { Economy=d.Economy! with {FreeTrade=true,CommerceVersion=1,Negotiations=new(ttl)},
            HarvestTicksPerUnit=1,MoveTicksPerCell=1 }));
    }
    internal static GameAction Card(GameSession s,string item="wood",long price=100,long limit=20) =>
        new(ActionKind.SetProductCard,Building:s.Engine.Observe(new(2)).OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop).Id,
            ItemId:item,Card:new(price,limit,120,OrderMode.Preorder));
    internal static GameAction Ask(GameSession s,long q=4,long price=100,int lead=90,string item="wood") =>
        new(ActionKind.ProposeTrade,Terms:new(TradeKind.Purchase,new(2),new(1),item,q,price,
            Destination:Warehouse(s),FulfillmentTicks:lead));
    internal static GameAction Answer(TradeNegotiation n,ActionKind kind=ActionKind.AcceptTrade) =>
        new(kind,NegotiationId:n.Id,NegotiationVersion:n.Current.Version);

    [Fact]
    public void ReservedDemandBecomesEscrowThenPhysicalCargoAndRevenue()
    {
        var s=World();
        Step(s,Card(s,price:0),2,false);
        Step(s,Card(s),2);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Offers);
        Assert.Single(s.Engine.RetailOf(new(1))!.Cards);
        Step(s,new(ActionKind.PublishNeed,ItemId:"wood",Quantity:4,MaximumPriceMinor:110,NeedUntilTick:120));
        Step(s,Ask(s));
        Step(s,Ask(s),1,false);
        var first=Assert.Single(s.Engine.Observe(new(2)).Negotiations);
        Assert.Equal(0,first.ShelfUnits);
        Step(s,Answer(first,ActionKind.CounterTrade) with {Terms=first.Current.Terms},2,false);
        Step(s,Answer(first,ActionKind.CounterTrade) with {Terms=first.Current.Terms with {Quantity=3,UnitPriceMinor=105}},2);
        s=Resume(s);
        Step(s,Answer(first),1,false);
        var accept=Answer(s.Engine.InspectNegotiations().Single());
        Step(s,accept);
        Step(s,accept,1,false);
        var d=Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal(999685,s.Engine.Observe(new(1)).Account.AvailableMinor);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Demand);
        Assert.Equal(0,d.PaidMinor);
        Assert.True(Inventory(s,Warehouse(s)).ReservedCapacity>0);
        var pack=new GameAction(ActionKind.PackDelivery,Quantity:3,ContractId:d.Id);
        Step(s,pack,2,false);
        Harvest(s,"wood",3,2);
        Step(s,pack,2);
        Step(s,pack,2,false);
        Step(s,new(ActionKind.Transfer,Source:Carrier(s,2),Destination:Warehouse(s,2),ItemId:"wood",Quantity:1),2,false);
        var unload=new GameAction(ActionKind.DeliverContract,Quantity:3,ContractId:d.Id);
        Step(s,unload,2,false);
        s=Resume(s);
        Step(s,new(ActionKind.MoveTo,Target:d.Position),2);
        s=Resume(s);
        Idle(s,2);
        Step(s,unload,2);
        Idle(s,2);
        Step(s,unload,2,false);
        s=Resume(s);
        var done=Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Equal("Fulfilled",done.Status);
        Assert.Equal(315,done.PaidMinor);
        Assert.Equal(3,Assert.Single(Inventory(s,Warehouse(s)).Stock).Quantity);
        Assert.Empty(Inventory(s,Carrier(s,2)).Stock);
        Assert.DoesNotContain(s.Engine.PublicEventsSince(0),e=>e.Type.StartsWith("Delivery"));
        Step(s,Ask(s));
        Assert.Equal(2,s.Engine.InspectNegotiations().Length);
    }

    [Fact]
    public void PartialDeliveryAndMissedDeadlineReturnOnlyUnspentFundsAndFreeParcel()
    {
        var s=World();
        Step(s,Card(s),2);
        Step(s,Ask(s));
        Step(s,Answer(s.Engine.InspectNegotiations().Single()),2);
        var d=s.Engine.Inspect().DeliveryContracts.Single();
        Harvest(s,"wood",4,2);
        Move(s,d.Position,2);
        Step(s,new(ActionKind.DeliverContract,Quantity:1,ContractId:d.Id),2);
        Idle(s,2);
        Step(s,new(ActionKind.PackDelivery,Quantity:3,ContractId:d.Id),2);
        s.AdvanceTo(d.DeadlineTick);
        var closed=Resume(s).Engine.Inspect().DeliveryContracts.Single();
        Assert.Equal(("Expired",100L,300L,15L),(closed.Status,closed.PaidMinor,closed.RefundedMinor,closed.FineMinor));
        Assert.Equal(0,Inventory(s,Warehouse(s)).ReservedCapacity);
        Assert.Equal(0,Inventory(s,Carrier(s,2)).Stock.Single().Reserved);
    }

    [Fact]
    public void WithdrawExpireAndRejectAreDistinctAndFailedAcceptanceIsAtomic()
    {
        var s=World(5);
        Step(s,Card(s,limit:10000),2);
        Step(s,Ask(s));
        Step(s,Answer(s.Engine.InspectNegotiations().Last(),ActionKind.RejectTrade));
        Assert.Equal(TradeReason.Withdrew,Resume(s).Engine.InspectNegotiations().Last().Reason);
        Step(s,Ask(s),1,false);
        s.AdvanceTo(s.Engine.Tick+5);
        Step(s,Ask(s,1000));
        Step(s,Answer(s.Engine.InspectNegotiations().Last()),2,false);
        Assert.Empty(s.Engine.Inspect().DeliveryContracts);
        s.AdvanceTo(s.Engine.Tick+10);
        Assert.Equal(NegotiationStatus.Expired,s.Engine.InspectNegotiations().Last().Status);
        Step(s,Ask(s,price:1000000));
        var last=s.Engine.InspectNegotiations().Last();
        Step(s,Answer(last),2,false);
        Step(s,Answer(last,ActionKind.RejectTrade),2);
        Assert.Empty(Resume(s).Engine.Inspect().DeliveryContracts);
        Assert.Equal(1000000,s.Engine.Observe(new(1)).Account.AvailableMinor);
    }

    [Fact]
    public void ClosedHistoryDoesNotExpandParticipantProjection()
    {
        var s=World(1);
        Step(s,Card(s),2);
        var path=Environment.GetEnvironmentVariable("DELSK_TALK_BENCH");
        var ask=Ask(s);
        for (int i=1;i<= (path==null?50:2000);i++)
        {
            Step(s,ask);
            s.Step();
            if (i is not (32 or 500 or 2000)) continue;
            Assert.Equal(CommerceV1.Recent,s.Engine.Observe(new(1)).Negotiations.Length);
            if (path==null) continue;
            long Measure(Action a,int count)
            {
                a();
                long start=Stopwatch.GetTimestamp();
                for(int j=0;j<count;j++) a();
                return (long)(Stopwatch.GetElapsedTime(start).TotalNanoseconds/count);
            }
            long view=Measure(()=>s.Engine.ObserveController(new(1)),500);
            long hash=Measure(()=>s.Engine.ComputeStateHash(),30);
            var probe=Resume(s).Engine;
            long step=Measure(probe.Step,250);
            File.AppendAllText(path,$"{i},{view},{hash},{step},{CheckpointStore.Encode(s).Length}\n");
        }
        Assert.Equal(s.Engine.InspectNegotiations().Length,Resume(s).Engine.InspectNegotiations().Length);
    }
}
