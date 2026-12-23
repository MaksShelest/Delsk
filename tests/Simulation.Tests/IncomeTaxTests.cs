using Simulation.Core;
using Xunit;

namespace Simulation.Tests;

public sealed class IncomeTaxTests
{
    private static EconomyStore Ledger()
    {
        var store=new EconomyStore(new Dictionary<string,ItemDefinition>()){Industry=LivingCityTests.Policy,Treasury=1};
        store.Accounts[1]=new(1,"Treasury",10000);
        store.Accounts[2]=new(2,"Participant",10000);
        store.Accounts[3]=new(3,"Participant",0);
        store.Accounts[4]=new(4,"WagesSink",0);
        return store;
    }

    [Theory]
    [InlineData("CapitalSettlement",true)]
    [InlineData("ResidentPurchase",true)]
    [InlineData("MunicipalFood",true)]
    [InlineData("ShopPurchase",true)]
    [InlineData("DeliveryPayment",true)]
    [InlineData("PickupPayment",true)]
    [InlineData("ServicePayment:4",true)]
    [InlineData("RoadOrderReward",true)]
    [InlineData("RoadRevenue:7",true)]
    [InlineData("ProvincialOutputPurchase",true)]
    [InlineData("DeliveryBondReturn",false)]
    [InlineData("DeliveryRefund",false)]
    [InlineData("PickupRefund",false)]
    [InlineData("ServiceRefund:2",false)]
    [InlineData("DeliveryFine",false)]
    [InlineData("ProvincialOperatingReserve",false)]
    [InlineData("ProvincialConstructionGrant",false)]
    [InlineData("ProvincialParcelGrant",false)]
    [InlineData("ServiceFunding:1",false)]
    public void CommercialReceiptsAreRecognizedOnPayment(string reason,bool taxable)
    {
        var store=Ledger();
        var tx=store.Begin(1);
        tx.HoldMoney(2,"test",10000);
        tx.Pay(2,3,10000,reason,"test");
        Assert.Empty(store.Ledger);
        tx.Commit();
        Assert.Equal(0,store.Accounts[2].Balance);
        long due=taxable?500:0;
        Assert.Equal(10000-due,store.Accounts[3].Balance);
        Assert.Equal(10000+due,store.Accounts[1].Balance);
        Assert.Equal(due,store.CollectedTax);
        Assert.Equal(due,store.Entries("EnterpriseIncomeTax").Sum(e=>e.AmountMinor));
        Assert.Empty(store.Entries("SalesTax"));
        Assert.Equal(20000,store.Accounts.Values.Sum(x=>x.Balance));
    }

    [Theory]
    [InlineData("Wages",2)]
    [InlineData("LogisticsWages",2)]
    [InlineData("RoadWages",2)]
    [InlineData("EquipmentTravelWages",2)]
    [InlineData("HandlingWages",2)]
    [InlineData("ServiceDriverWages:9",2)]
    [InlineData("OfficePay",1)]
    [InlineData("UtilityPay",1)]
    [InlineData("SocialPay",1)]
    [InlineData("RemotePay",0)]
    public void WagesDeductFromGrossIncludingMunicipalPay(string reason,long payer)
    {
        var store=Ledger();
        var tx=store.Begin(1);
        if(payer==0)tx.CreditExternal(4,10000,reason);
        else tx.Pay(payer,4,10000,reason);
        tx.Commit();
        Assert.Equal(payer==1?500:10500,store.Accounts[1].Balance);
        Assert.Equal(payer==2?0:10000,store.Accounts[2].Balance);
        Assert.Equal(9500,store.Accounts[4].Balance);
        Assert.Equal(500,store.WageTax);
        Assert.Equal(500,store.CollectedTax);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(5)]
    public void MixedGoodsReceiptsUseActualEscrowBuyerAndOneRemainder(int percent)
    {
        var store=Ledger();
        var p=store.Industry! with { City=store.Industry!.City! with { BusinessTax=percent } };
        store.Industry=p;
        store.Accounts[5]=new(5,"ContractEscrow",0);
        store.Accounts[6]=new(6,"ContractEscrow",0);
        store.Accounts[7]=new(7,"ContractEscrow",0);
        var fund=store.Begin(0);
        fund.Pay(2,5,131,"DeliveryFunding");
        fund.Pay(1,6,131,"DeliveryFunding");
        fund.Pay(2,7,131,"MarketEscrow");
        fund.Commit();
        for(int i=1;i<=131;i++)
        {
            var tx=store.Begin(i);
            tx.Pay(2,3,1,"ShopPurchase");
            tx.Pay(5,3,1,"DeliveryPayment");
            tx.Pay(6,3,1,"DeliveryPayment");
            tx.Pay(7,3,1,"PickupPayment");
            tx.Pay(2,3,1,"ResidentPurchase");
            tx.Pay(2,3,1,"CapitalSettlement");
            tx.Pay(2,3,1,"DeliveryRefund");
            tx.Commit();
            long numerator=i*(3*percent+3*5);
            Assert.Equal(numerator/100,store.CollectedTax);
            Assert.Equal(numerator%100,store.Accounts[3].TaxCarry);
            Assert.Equal(i*7-numerator/100,store.Accounts[3].Balance);
        }
        Assert.Equal(20000,store.Accounts.Values.Sum(x=>x.Balance));
        for(int carry=0;carry<100;carry++)
        {
            long gross=p.GrossFor(151,carry,true);
            Assert.Equal(151,gross-p.TaxOn(gross,carry,true).Tax);
            Assert.True(gross-1-p.TaxOn(gross-1,carry,true).Tax<151);
        }
    }

    [Fact]
    public void FractionSurvivesSeparateTransactionsButNotAbandonedOnes()
    {
        var store=Ledger();
        for(int i=1;i<=39;i++)
        {
            var tx=store.Begin(i);
            tx.Pay(2,3,1,"DeliveryPayment");
            tx.Pay(2,4,1,"Wages");
            tx.Commit();
        }
        var cancel=store.Begin(40);
        cancel.Pay(2,3,1,"ShopPurchase");
        Assert.Equal(2,store.CollectedTax);
        Assert.Equal(95,store.Accounts[3].TaxCarry);
        var finish=store.Begin(41);
        finish.Pay(2,3,1,"PickupPayment");
        finish.Pay(2,4,1,"HandlingWages");
        finish.Commit();
        Assert.Equal(4,store.CollectedTax);
        Assert.Equal(0,store.Accounts[3].TaxCarry);
        Assert.Equal(0,store.Accounts[4].TaxCarry);
    }
}
