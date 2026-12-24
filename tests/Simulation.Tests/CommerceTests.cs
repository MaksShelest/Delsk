using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class CommerceTests
{
    internal static EconomyProfile Trade() =>
        TradeEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    internal static ScenarioDefinition City(long seed=42)
    {
        var scenario=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),Trade(),
            new(9,Seed:(ulong)seed,StartingIndustry:"food"),vnextBalance:MapDesignTests.Balance()).Scenario;
        return scenario with
        {
            Elections=scenario.Elections! with {PauseForBallots=false},
            Participants=[..scenario.Participants.Select(p=>p with {CashMinor=800000,Position=scenario.CapitalDemand!.Terminal})]
        };
    }

    private static PublicKit Kit(GameSession s) => s.Engine.RetailOf(new(1))!.Kit!;
    internal static void Collect(GameSession s,string item,long count,long actor)
    {
        Step(s,new(ActionKind.BuyImport,ItemId:item,Quantity:count),actor);
        var pickup=s.Engine.ProductionContentOf(new(actor))!.Pickup!.Value.Value;
        Step(s,PlayerDesk.Transfer(pickup,Carrier(s,actor).Value,item,count),actor);
        Idle(s,actor);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void CompleteKitHasOneSettlementAndNoProfitableReimport(int second)
    {
        var d=City();
        var s=new GameSession(new(d));
        var id=Kit(s).Id;
        Step(s,PlayerDesk.JoinKit(id));
        Step(s,PlayerDesk.JoinKit(id),accepted:false);
        if (second!=1) Step(s,PlayerDesk.JoinKit(id),second);
        Collect(s,"prochip",2,1);
        Step(s,PlayerDesk.DeliverKit(id,"prochip",2));
        Step(s,PlayerDesk.DeliverKit(id,"prochip"),second,false);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="KitPayment");
        s=Resume(s);
        Collect(s,"drive",2,second);
        Step(s,PlayerDesk.DeliverKit(id,"drive"),second);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="KitPayment");
        Step(s,PlayerDesk.DeliverKit(id,"drive"),second);
        var last=s.CommandTape[^1].Command;
        Assert.Equal(ResultStatus.Accepted,s.Engine.Enqueue(new(second),last)!.Status);
        Step(s,PlayerDesk.DeliverKit(id,"drive"),second,false);
        Step(s,PlayerDesk.JoinKit(id,true),accepted:false);
        Assert.Equal("Paid",Kit(s).Status);
        var ledger=Resume(s).Engine.Ledger();
        var pay=ledger.Where(l=>l.Reason=="KitPayment");
        Assert.Equal(300000,pay.Sum(l=>l.AmountMinor));
        Assert.Equal(second==1 ? 300000 : 176000,pay.Where(l=>l.CreditAccount==s.Engine.Observe(new(1)).Participant.AccountId).Sum(l=>l.AmountMinor));
        Assert.Equal(15000,ledger.Where(l=>l.Reason=="EnterpriseIncomeTax").Sum(l=>l.AmountMinor));
        Assert.True(ledger.Where(l=>l.Reason=="ImportPurchase").Sum(l=>l.AmountMinor)>300000);
        Assert.Equal(4,s.Engine.Inspect().Flows.Sum(f=>f.Exported));
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(d,s.CommandTape,s.Engine.Tick).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartialKitRemainsAtTerminalWithoutPayment(bool cancel)
    {
        var s=new GameSession(new(City()));
        var id=Kit(s).Id;
        Step(s,PlayerDesk.JoinKit(id));
        Collect(s,"drive",1,1);
        Step(s,PlayerDesk.DeliverKit(id,"drive"));
        var pickup=s.Engine.ProductionContentOf(new(1))!.Pickup!.Value;
        Assert.Equal(1,Inventory(s,pickup).Stock.Single().Reserved);
        Step(s,PlayerDesk.Transfer(pickup.Value,Carrier(s).Value,"drive",1),accepted:false);
        s=Resume(s);
        if(cancel) Step(s,PlayerDesk.JoinKit(id,true));
        else s.AdvanceTo(1000);
        s=Resume(s);
        Assert.Equal(0,Inventory(s,pickup).Stock.Single().Reserved);
        Assert.Equal(1,Inventory(s,pickup).Stock.Single().Quantity);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="KitPayment");
        Assert.Equal(300000,s.Engine.Ledger().Single(l=>l.Reason=="KitBudgetReturned").AmountMinor);
        Step(s,PlayerDesk.Transfer(pickup.Value,Carrier(s).Value,"drive",1));
        Idle(s);
        Assert.Equal(1,Inventory(s,Carrier(s)).Stock.Single().Quantity);
    }

    [Fact]
    public void DisclosurePrecedesPurchasesAndAllPaymentsRespectSharedCaps()
    {
        var s=new GameSession(new(City()));
        s.Step();
        var retail=s.Engine.RetailOf(new(1))!;
        Assert.Contains(retail.InstitutionalOrders,x=>x.Item=="electronics" && x.Status=="Open");
        Assert.DoesNotContain(retail.InstitutionalOrders,x=>x.Item=="window");
        Assert.Contains(retail.Residents,x=>x.ItemId=="wire" && x.Municipal);
        s.AdvanceTo(400);
        Assert.DoesNotContain(s.Engine.Ledger(),x=>x.Reason=="InstitutionImport");
        var copy=Resume(s);
        foreach (var run in new[]{s,copy}) run.AdvanceTo(401);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        s=Resume(s);
        var book=s.Engine.Community()!.Data.Facts!.Procurement!;
        Assert.True(book.Facilities.Sum(r=>r.Imported)>0);
        Assert.All(book.Facilities,f=>Assert.Equal(f.Paid*(f.Buyer==Institution.Utilities?50:70)/100,f.Reimbursed));
        Assert.DoesNotContain(book.Orders,x=>x.Item=="electronics" && x.Imported>0);
        s.AdvanceTo(1001);
        var orders=Resume(s).Engine.RetailOf(new(1))!.InstitutionalOrders;
        Assert.Contains(orders,x=>x.Item=="window");
        Assert.DoesNotContain(orders,x=>x.Item=="electronics");
        var periods=s.Engine.Inspect().CapitalDemand!.Periods.Take(5).ToArray();
        Assert.Equal(300000,periods[0].Allowance!.ReservedKit);
        Assert.Equal(0,periods[1].Allowance!.ReservedKit);
        Assert.InRange(periods.Sum(x=>x.MonetaryBudgetMinor),1,440000);
        var exchange=s.Engine.EconomyRules.Industry!.City!.Policy!.Exchange!;
        foreach(var line in exchange.Lines)
        {
            var rows=periods.SelectMany(x=>x.Goods).Where(x=>x.ItemId==line.Item).ToArray();
            Assert.InRange(rows.Sum(x=>x.DemandQuantity),0,line.Limit);
            var profile=s.Engine.EconomyRules.ProductionContent!;
            var import=profile.Imports.Single(x=>x.ItemId==line.Item);
            var basis=s.Engine.Configuration().Items.Single(x=>x.Id==line.Item).BasePriceMinor;
            Assert.All(rows,x=>Assert.True(x.UnitPriceMinor<profile.Trade!.DeliveredPrice(basis,import,-profile.Trade.PriceSwingPercent)));
            if(line.Special!=0) Assert.All(rows,x=>Assert.Equal((basis*line.Special+50)/100,x.UnitPriceMinor));
        }
    }

    [Fact]
    public void SavingWindowsRotatePrioritiesAfterPublicNotice()
    {
        var s=new GameSession(new(City()));
        var goods=new[]{"furniture","electronics","window"};
        for (int window=0;window<goods.Length;window++)
        {
            long due=1000*(window+1);
            s.AdvanceTo(due-201);
            string[] Notices()=>[..s.Engine.RetailOf(new(1))!.Residents
                .Where(o=>!o.Municipal && goods.Contains(o.ItemId)).Select(o=>o.ItemId)];
            Assert.Empty(Notices());
            s.Step();
            Assert.Equal(goods[window],Notices()[0]);
            s.AdvanceTo(due);
            Assert.Empty(Notices());
            var gaps=s.Engine.EventsSince(0).Where(e=>e.Type=="LocalSupplyGap" && e.Tick==due &&
                e.ReasonCode.StartsWith("durable|",StringComparison.Ordinal)).ToArray();
            Assert.Equal(goods[window],gaps[0].ItemId);
        }
        Assert.All(s.Engine.EventsSince(0).Where(e=>e.Type=="DurableImport"),e=>Assert.Equal(0,e.Tick%1000));
    }

    [Fact]
    public void UnfundedOrdersExpireWithoutGrantsOrDebt()
    {
        var s=new GameSession(new(City() with { StartingTreasuryMinor=0 }));
        s.AdvanceTo(401);
        var orders=Resume(s).Engine.Community()!.Data.Facts!.Procurement!.Orders;
        Assert.NotEmpty(orders);
        Assert.All(orders,o=>Assert.True(o.Status=="Refused" && o.Allocated==0 && o.Reimbursed==0));
        Assert.DoesNotContain(s.Engine.Ledger(),e=>e.Reason=="InstitutionGrant");
    }

    [Fact]
    public void LocalInstitutionPaysOnceAndReleasesUnneededReserve()
    {
        var d=City();
        var s=new GameSession(new(d));
        var shop=Stock(s,1,"plastic",1);
        Step(s,Sale(shop,"plastic",300));
        s.AdvanceTo(401);
        var ledger=Resume(s).Engine.Ledger();
        var entry=Assert.Single(ledger,x=>x.Reason=="InstitutionPurchase");
        Assert.True(entry.Tick<401);
        Assert.Contains(ledger,l=>l.Tick==entry.Tick && l.Reason=="InstitutionGrant" && l.AmountMinor==entry.AmountMinor*70/100);
        Assert.Equal(0,FleetE1Tests.Stock(s,shop.InputId,"plastic"));
        Assert.Equal(0,s.Engine.Community()!.Error);
        Assert.DoesNotContain(s.Engine.Inspect().Accounts,a=>a.AvailableMinor<0);
    }
}
