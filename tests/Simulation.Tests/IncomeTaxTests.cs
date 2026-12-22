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
