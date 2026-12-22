using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class SellerChoiceTests
{
    [Theory]
    [InlineData(0,50)]
    [InlineData(3,40)]
    [InlineData(5,34)]
    [InlineData(10,22)]
    [InlineData(15,15)]
    [InlineData(20,10)]
    [InlineData(30,4)]
    [InlineData(50,1)]
    [InlineData(100,0)]
    [InlineData(900,0)]
    public void PairAtArbitraryScaleFollowsCurve(int premium,int target)
    {
        var random=new DeterministicRandom(42);
        long[] prices=[3700,37*(100+premium)];
        int dear=0;
        for(int i=0;i<100000;i++)dear+=SellerChoice.Draw(prices,random.Next());
        Assert.InRange(Math.Abs(dear-target*1000),0,target==0?0:500);
        if(Environment.GetEnvironmentVariable("DELSK_SELLER_EVIDENCE") is {} path)
            File.WriteAllText(Path.Combine(path,premium+".txt"),dear.ToString());
    }

    [Fact]
    public void MoreThanTwoAndTiedMinimaHaveNoIndexPreference()
    {
        long[] prices=[130,100,115,100,110,1000];
        var random=new DeterministicRandom(73129);
        var same=new DeterministicRandom(73129);
        int[] counts=new int[prices.Length];
        for(int i=0;i<100000;i++)
        {
            int k=SellerChoice.Draw(prices,random.Next());
            Assert.Equal(k,SellerChoice.Draw(prices,same.Next()));
            counts[k]++;
        }
        Assert.InRange(Math.Abs(counts[1]-counts[3]),0,1000);
        Assert.True(counts[1]>counts[4]&&counts[4]>counts[2]&&counts[2]>counts[0]&&counts[0]>0);
        Assert.Equal(0,counts[5]);
    }

    [Theory]
    [InlineData(50,51)]
    [InlineData(50,50)]
    [InlineData(30,65)]
    public void RealStockRunsOutThenRemainingDemandMovesToAnotherSeller(long first,long second)
    {
        var s=new GameSession(new(LivingCityTests.World()));
        var low=Stock(s,1,"bread",2);
        Step(s,Sale(low,"bread",500));
        var high=Stock(s,2,"bread",12);
        Step(s,Sale(high,"bread",500),2);
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        Assert.Equal(0,s.Engine.Community()!.Paid);
        Step(s,Sale(low,"bread",first));
        Step(s,Sale(high,"bread",second),2);
        var copy=Resume(s);
        long end=(s.Engine.Tick/100+1)*100;
        s.AdvanceTo(end);
        copy.AdvanceTo(end);
        var c=s.Engine.Community()!;
        var a=c.Data.Living!;
        Assert.Equal(2*first+(a.Units[0]-2)*second,c.Paid);
        Assert.True(a.Contested>0&&a.Sole>0&&a.SoldOut==1);
        Assert.True(a.Units[0]>2);
        Assert.Equal(c.Paid,s.Engine.Ledger().Where(x=>x.Reason=="ResidentPurchase").Sum(x=>x.AmountMinor));
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(0,Resume(s).Engine.Community()!.Error);
    }
}
