using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class ConsumerMarketTests
{
    private static readonly ConsumerRules Basic = new([new("bread", 4)], 3);

    private static GameSession Create(ConsumerRules? rules = null, int rate = 350, int share = 65)
    {
        var policy = LivingCityTests.Policy with
        {
            RemoteRate=rate, OfficeRate=0, UtilityRate=0, SocialRate=0,
            City = new(Food:share, Household:0, Health:0, Repair:0, Other:0) { Consumer = rules ?? Basic }
        };
        var d = Industry17Tests.Setup(share:share, settings:policy);
        d = d with { Economy = d.Economy! with { CityDemand = d.Economy.CityDemand! with { PricePercent=150 },
            ProductionContent = d.Economy.ProductionContent! with { Trade = null } } };
        return new(new(d), researchMode:ResearchMode.Fast);
    }

    private static ConsumerRules Delayed(int ticks = 20) => Basic with { Windows = new(Staples:ticks) };

    [Theory]
    [InlineData(5)]
    [InlineData(20)]
    [InlineData(100)]
    public void OpenDemandSurvivesRestoreWithoutSecondReservation(int wait)
    {
        var s = Create(Delayed(wait));
        s.AdvanceTo(100);
        var order = Assert.Single(s.Engine.RetailOf(new(1))!.ConsumerOrders);
        Assert.Equal(5,order.Remaining);
        Assert.Equal(5,order.Payable);
        Assert.Equal(order,Assert.Single(s.Engine.ObserveController(new(2)).Retail!.ConsumerOrders));
        Assert.Equal(5,Last(s).Pending);
        var copy = Resume(s);
        s.AdvanceTo(100+wait-1);
        Assert.Equal(0,Last(s).ImportUnits);
        s.AdvanceTo(100+wait);
        copy.AdvanceTo(100+wait);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Single(s.Engine.Ledger(),x=>x.Reason=="ConsumerImport");
        Assert.Equal(5,s.Engine.Community()!.Data.Consumers!.Imported);
        s.AdvanceTo(201);
        var next = Assert.Single(s.Engine.RetailOf(new(1))!.ConsumerOrders);
        Assert.NotEqual(order.Id,next.Id);
        Assert.Equal(10,Assert.Single(s.Engine.Community()!.Data.Consumers!.Totals).Demand);
        Assert.Equal(0,Resume(s).Engine.Community()!.Error);
    }

    [Fact]
    public void LateCompetitorsShareOnlyTheUnpaidBalance()
    {
        var s = Create(Delayed(100));
        var one = Stock(s,1,"bread",2);
        var two = Stock(s,2,"bread",2);
        long tick = (s.Engine.Tick/100+1)*100;
        s.AdvanceTo(tick);
        Assert.Equal(5,Last(s).Pending);
        Step(s,Sale(one,"bread",20));
        Assert.Equal(3,Last(s).Pending);
        Assert.Equal(2,Last(s).LocalUnits);
        Step(s,Sale(two,"bread",21),2);
        Assert.Equal(4,Last(s).LocalUnits);
        Assert.Equal(1,Last(s).Pending);
        var copy = Resume(s);
        copy.AdvanceTo(tick+100);
        var flow = copy.Engine.Community()!.Data.Consumers!.Recent[^2].Items[0];
        Assert.Equal(4,flow.LocalUnits);
        Assert.Equal(82,flow.LocalMinor);
        Assert.Equal(1,flow.ImportUnits);
        Assert.Equal(0,flow.Pending);
        Assert.Equal(0,copy.Engine.Community()!.Error);
    }

    [Fact]
    public void CompetingShelvesCannotSellTheSameNeedTwice()
    {
        var s = Create(Delayed(100));
        var first = Stock(s,1,"bread",7);
        var second = Stock(s,2,"bread",7);
        Step(s,Sale(first,"bread",20));
        Step(s,Sale(second,"bread",20),2);
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        Assert.Equal(5,Last(s).LocalUnits);
        Assert.True(Last(s).LocalDeals>1);
        Assert.Equal(0,Last(s).Pending);
        Assert.Equal(0,Last(s).ImportUnits);
    }

    [Fact]
    public void NoFundsCancelDemandWithoutTouchingSavings()
    {
        var s = Create(Delayed(),rate:0);
        s.AdvanceTo(199);
        Assert.Equal(5,Last(s).NoMoney);
        Assert.Equal(0,Last(s).Pending);
        Assert.Equal(0,s.Engine.Community()!.Paid);
        Assert.Single(s.Engine.EventsSince(0),x => x.Type=="ConsumerOrderClosed");
    }

    private static ConsumerFlow Last(GameSession s, string item = "bread") =>
        s.Engine.Community()!.Data.Consumers!.Recent[^1].Items.Single(x => x.Item == item);

    [Theory]
    [InlineData(9, 20, 5, 0)]
    [InlineData(2, 20, 2, 3)]
    [InlineData(9, 5000, 0, 5)]
    [InlineData(5, 20, 5, 0)]
    public void CheapPartialExpensiveAndExactStockArePaidOnce(int stock, int price, int local, int imported)
    {
        var s = Create();
        var stall = Stock(s, 1, "bread", stock);
        Step(s, Sale(stall,"bread",price));
        var before = s.Engine.Community()!;
        int cursor = s.Engine.HistoryCounts.Postings;
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        var row = Last(s);
        Assert.Equal(5, row.Demand);
        Assert.Equal(local, row.LocalUnits);
        Assert.Equal(imported, row.ImportUnits);
        Assert.Equal(local*price, row.LocalMinor);
        Assert.Equal(local > 0 ? 1 : 0, row.LocalDeals);
        Assert.Equal(imported > 0 ? 1 : 0, row.ImportDeals);
        Assert.Equal(stock-local,FleetE1Tests.Stock(s,stall.InputId,"bread"));
        var entries = s.Engine.LedgerSince(cursor);
        Assert.Equal(row.ImportMinor, entries.Where(l=>l.Reason=="ConsumerImport" && l.CreditAccount.Value==0).Sum(l=>l.AmountMinor));
        Assert.Equal(row.LocalMinor, entries.Where(l=>l.Reason=="ResidentPurchase").Sum(l=>l.AmountMinor));
        if (price > 1000) Assert.Equal(row.Demand,row.LocalTooDear);
        Assert.Equal(row.LocalMinor + row.ImportMinor, s.Engine.Community()!.Paid-before.Paid);
        Assert.Equal(0,Resume(s).Engine.Community()!.Error);
    }

    [Fact]
    public void TaxIsWithheldOnlyOnTheLocalReceipt()
    {
        var s=Create();
        var stall=Stock(s,1,"bread",2);
        Step(s,Sale(stall,"bread",20));
        int cursor=s.Engine.HistoryCounts.Postings;
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        var row=Last(s);
        Assert.Equal(2,row.LocalUnits);
        Assert.Equal(3,row.ImportUnits);
        var entries=s.Engine.LedgerSince(cursor);
        var tax=Assert.Single(entries,l=>l.Reason=="EnterpriseIncomeTax");
        Assert.Equal(2,tax.AmountMinor);
        Assert.DoesNotContain(entries,l=>l.Reason.Contains("SalesTax",StringComparison.Ordinal)
            || l.Reason.Contains("Tax:ConsumerImport",StringComparison.Ordinal));
    }

    [Fact]
    public void LocalMilkIsAWholePackageInTheDairyAccount()
    {
        var s=Create(new([new("milk",4)],3));
        var stall=Stock(s,1,"milk",5);
        Step(s,Sale(stall,"milk",25));
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        var row=Last(s,"milk");
        Assert.Equal(5,row.LocalUnits);
        var account=s.Engine.Community()!.Data.Living!;
        Assert.Equal(5,account.Covered[1]);
        Assert.Equal(5,account.Units[^1]);
        Assert.Equal(0,account.Units[1]);
        Assert.Equal(row,Last(Resume(s),"milk"));
    }

    [Fact]
    public void ExpensiveShelfWithImportClosedLeavesAVisiblePriceRefusal()
    {
        var s=Create(Basic with { Imports=false });
        var stall=Stock(s,1,"bread",3);
        Step(s,Sale(stall,"bread",1000));
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        var row=Last(s);
        Assert.Equal(3,row.TooDear);
        Assert.Equal(2,row.NoStock);
        Assert.Equal(row.Demand,row.Unmet);
        Assert.Equal(3,FleetE1Tests.Stock(s,stall.InputId,"bread"));
    }

    [Fact]
    public void MissingGoodsCanOnlyBeConsumedThroughPaidImport()
    {
        var s = Create();
        s.AdvanceTo(100);
        var row = Last(s);
        Assert.Equal(5,row.NoLocalStock);
        Assert.Equal(row.Demand,row.ImportUnits);
        Assert.Equal(0,row.LocalUnits);
        Assert.True(row.ImportMinor>0);
        Assert.Equal(0,s.Engine.Inspect().Flows.Sum(f=>f.FinalUse));
        Assert.DoesNotContain(s.Engine.EventsSince(0),e=>e.Type=="ImportPurchased");
        Assert.Equal(row.ImportMinor,s.Engine.Community()!.Paid);
        var signal = Assert.Single(s.Engine.ObserveController(new(1)).Retail!.ConsumerSignals);
        Assert.Equal(row,signal.Sales);
        Assert.Equal(10000,signal.ImportBasisPoints);
        Assert.Equal(row.ImportMinor/row.ImportUnits,signal.MeanImportMinor);
        Assert.Equal(5,Assert.Single(s.Engine.RetailOf(new(1))!.Residents).Quantity);
    }

    [Fact]
    public void NoSupplyDoesNotCreateGoodsOrAccumulateOrders()
    {
        var s=Create(Basic with { Imports=false });
        s.AdvanceTo(500);
        var city=s.Engine.Community()!;
        var flow=Assert.Single(city.Data.Consumers!.Totals);
        Assert.Equal(25,flow.NoStock);
        Assert.Equal(0,city.Paid);
        Assert.Equal(5,city.Data.Demand[0]);
        Assert.Equal(20,city.Data.Unmet[0]);
        Assert.Empty(s.Engine.RetailOf(new(1))!.Residents);
        Assert.Equal(3,city.Data.Consumers.Recent.Length);
        Assert.Equal(15,Assert.Single(s.Engine.RetailOf(new(1))!.ConsumerSignals).Unmet);
    }

    [Fact]
    public void BudgetDoesNotSpendSavingsOrDoubleTaxWages()
    {
        var s=Create();
        s.AdvanceTo(400);
        var c=s.Engine.Community()!;
        long tax=c.Income*5/100;
        var ledger=s.Engine.Ledger();
        Assert.Equal(tax,ledger.Where(l=>l.Reason.StartsWith("ResidentIncomeTax:",StringComparison.Ordinal)).Sum(l=>l.AmountMinor));
        Assert.DoesNotContain(ledger,l=>l.Reason is "SalesTax" or "EnterpriseIncomeTax");
        Assert.Equal((c.Income-tax)*65/100,c.Funded);
        Assert.Equal(c.Income-tax-c.Funded,c.Data.Living!.Savings);
        Assert.Equal(c.Income-tax-c.Paid,s.Engine.Inspect().Accounts.Single(x=>x.Kind=="WagesSink").BalanceMinor);
        Assert.Equal(c.Funded,c.Data.Expired+c.Data.Wallet.Sum()+c.Paid);
        s.AdvanceTo(499);
        Assert.Equal(c.Funded,s.Engine.Community()!.Funded);
        Assert.Equal(c.Paid,s.Engine.Community()!.Paid);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void NoMoneyOrLessThanOnePackageIsVisible(int rate)
    {
        var s=Create(rate:rate);
        s.AdvanceTo(100);
        Assert.Equal(5,Last(s).NoMoney);
        Assert.Equal(0,s.Engine.Community()!.Paid);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="ConsumerImport");
    }

    [Fact]
    public void FirstWholeStapleHasPriorityOverDessert()
    {
        var s=Create(new([new("bread",4),new("pastry",4)],2),rate:10);
        s.AdvanceTo(100);
        Assert.Equal(1,Last(s).ImportUnits);
        Assert.Equal(0,Last(s,"pastry").ImportUnits);
        Assert.True(s.Engine.Community()!.Data.Wallet.All(x=>x>=0));
    }

    [Fact]
    public void ParallelCategoriesHaveTheirOwnCadenceAndNoFutureSignals()
    {
        var s=Create(new([new("bread",1),new("milk",1),new("pastry",1,2)],2));
        s.AdvanceTo(99);
        Assert.Empty(s.Engine.RetailOf(new(1))!.ConsumerSignals);
        s.Step();
        Assert.Equal(0,Last(s,"pastry").Demand);
        s.AdvanceTo(200);
        Assert.All(s.Engine.Community()!.Data.Consumers!.Recent[^1].Items,x=>Assert.True(x.ImportUnits>0));
        Assert.Equal(2,s.Engine.RetailOf(new(1))!.ConsumerSignals.Single(x=>x.Sales.Item=="pastry").DemandChange);
        Assert.Equal(s.Engine.RetailOf(new(1))!.ConsumerSignals,s.Engine.RetailOf(new(2))!.ConsumerSignals);
    }

    [Fact]
    public void LocalRestockDisplacesImportsWithNoChangeToDemand()
    {
        var s=Create();
        s.AdvanceTo(100);
        Assert.Equal(5,Last(s).ImportUnits);
        var stall=Stock(s,1,"bread",5);
        Step(s,Sale(stall,"bread",30));
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        Assert.Equal(5,Last(s).LocalUnits);
        Assert.Equal(0,Last(s).ImportUnits);
        s.AdvanceTo(s.Engine.Tick+100);
        Assert.Equal(5,Last(s).ImportUnits);
        Assert.Equal(0,Last(s).LocalUnits);
    }

    [Fact]
    public void DeterministicSeedAndRestorationPreserveWindowAndLedger()
    {
        var a=Create();
        var b=Create();
        a.AdvanceTo(450);
        b.AdvanceTo(237);
        b=Resume(b);
        b.AdvanceTo(450);
        Assert.Equal(a.Engine.ComputeStateHash(),b.Engine.ComputeStateHash());
        Assert.Equal(a.Engine.Ledger(),b.Engine.Ledger());
        Assert.Equal(a.Engine.EventsSince(0),b.Engine.EventsSince(0));
        Assert.Equal(a.Engine.RetailOf(new(1))!.ConsumerSignals.ToArray(),b.Engine.RetailOf(new(1))!.ConsumerSignals.ToArray());
    }

    [Theory]
    [InlineData(100, 49, 51)]
    [InlineData(110, 66, 68)]
    [InlineData(115, 74, 76)]
    [InlineData(1000, 100, 100)]
    public void PriceChoiceIsSmoothAndIndependentOfId(long high,int lowPct,int highPct)
    {
        int direct=0, reverse=0;
        var rng=new DeterministicRandom(173);
        for(int i=0;i<100000;i++)
        {
            ulong sample=rng.Next();
            if(SellerChoice.DrawConsumer([100,high],sample)==0)direct++;
            if(SellerChoice.DrawConsumer([high,100],sample)==1)reverse++;
        }
        Assert.InRange(direct,lowPct*1000,highPct*1000);
        Assert.InRange(reverse,lowPct*1000,highPct*1000);
    }

    [Fact]
    public void ThreeEqualOffersCompeteAndExtremeOutlierNeverWins()
    {
        var counts=new int[4];
        var rng=new DeterministicRandom(917);
        for(int i=0;i<30000;i++)counts[SellerChoice.DrawConsumer([100,100,1000,100],rng.Next())]++;
        Assert.Equal(0,counts[2]);
        foreach(int k in new[]{0,1,3})Assert.InRange(counts[k],9600,10400);
    }

    [Theory]
    [InlineData("coke")]
    [InlineData("nonexistent")]
    public void UnsupportedBasketIsRejected(string item) =>
        Assert.Throws<ArgumentException>(()=>Create(new([new(item,1)],3)));

    [Fact]
    public void VersionsAndOrdinaryDefaultsAreIsolated()
    {
        var mobile=MobileEquipmentI4Tests.Profile();
        var basis=VNextI6C8DBalanceProfile.ForOrdinaryMap(mobile);
        var bytes=VNextSupportedProfile.Serialize(RealEconomyV112.Create(basis));
        var profile=RealEconomyV113.Create(basis);
        Assert.Equal(8,profile.World.Rules.Industry!.City!.Health);
        var p = profile.World.Rules.Industry!;
        Assert.NotNull(p.City!.Consumer);
        var allocation = p.City.Allocation(6500,p);
        Assert.Equal(0, allocation[4]);
        Assert.Equal(4800, allocation.Take(3).Sum());
        Assert.Equal(6500, allocation.Sum());
        Assert.Equal(bytes,VNextSupportedProfile.Serialize(RealEconomyV112.Create(basis)));
        Assert.Null(RealEconomyV112.Create(basis).World.Rules.Industry!.City!.Consumer);
        Assert.Equal(RealEconomyV18.ProfileId,EconomyCatalog.ForNewGame(mobile).Id);
    }
}
