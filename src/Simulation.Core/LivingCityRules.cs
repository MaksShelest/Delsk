namespace Simulation.Core;

// Доли повседневных расходов заданы в процентах чистого заработка.
public sealed record LivingCityRules(int EnterpriseTax=5,int IncomeTax=5,int Food=35,int Household=10,
    int Health=8,int Repair=5,int Other=7,int Substitution=50,int HouseholdPeriod=5,int RepairPeriod=10,int OtherPeriod=20)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ConsumerRules? Consumer { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public int? BusinessTax { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public CityPolicy? Policy { get; init; }

    internal void Validate(IndustrialRules p,CityDemandRules? d)
    {
        Policy?.Validate(Consumer, d);
        if (Policy != null && EnterpriseTax >= 100)
            throw new ArgumentException("Для выплаты подряда налог должен быть меньше 100%");
        Consumer?.Validate();
        Consumer?.Windows?.Validate(d?.PeriodTicks ?? 0);
        if(BusinessTax is <0 or >100 || p.SalesTax!=0 || p.Bread+p.Dairy+p.Pastry!=100 ||
           new[]{EnterpriseTax,IncomeTax,Food,Household,Health,Repair,Other,Substitution}.Any(x=>x is <0 or >100) ||
           Food+Household+Health+Repair+Other!=d?.WagePercent || d.WagePercent==0 ||
           new[]{HouseholdPeriod,RepairPeriod,OtherPeriod}.Any(x=>x is <1 or >10000))
            throw new ArgumentException("Проверьте налоги, периоды и доли расходов города");
    }
    internal const int Groups=7;
    // Категории потребности, товар и число порций. В каталоге нет лекарств.
    internal static readonly (int Category,string Item,int Portions)[] Goods=[
        (0,"bread",1),(1,"cheese",4),(1,"curd",2),(1,"cream",2),(2,"pastry",1),
        (3,"furniture",1),(3,"box",1),(5,"plank",1),(5,"wood",1),(5,"cement",1),
        (5,"glass",1),(5,"window",1),(6,"electronics",1),(6,"spare",1)];

    // Полные циклы считаются сразу. Остатки распределяем в порядке
    // наибольшего отставания от цели, одинаковом для всех периодов.
    internal static long[] Split(long total,params int[] weights)
    {
        int cycle=weights.Sum();
        long[] result=new long[weights.Length];
        for(int i=1;i<=total%cycle;i++)
        {
            int best=0;
            for(int j=1;j<weights.Length;j++)
                if(i*weights[j]-result[j]*cycle>i*weights[best]-result[best]*cycle)best=j;
            result[best]++;
        }
        for(int i=0;i<weights.Length;i++)result[i]+=total/cycle*weights[i];
        return result;
    }
    public long[] Allocation(long funded,IndustrialRules p)
    {
        // Если в каталоге нет ни одного медицинского товара, доля здоровья
        // доступна для питания. Смена конкретной выкладки доли не меняет.
        if (Policy is { } policy) return Split(funded, [..policy.Shares]);
        bool medical = Consumer == null || Consumer.Basket.Any(g =>
            ConsumerRules.Items.Any(x => x.Item == g.Item && x.Category == 4));
        var all=Split(funded,Food+(medical?0:Health),Household,medical?Health:0,Repair,Other);
        return [..Split(all[0],p.Bread,p.Dairy,p.Pastry),all[1],all[2],all[3],all[4]];
    }
}

public static class SellerChoice
{
    // Узлы кривой в базисных пунктах. У минимума вес 10^6,
    // отношение весов равно отношению вероятностей в паре.
    public static long Weight(long price,long minimum) => Weight(price, minimum, false);
    private static long Weight(long price,long minimum,bool consumer)
    {
        if(minimum<=0||price<minimum)throw new ArgumentOutOfRangeException(nameof(minimum));
        if((Int128)price>=2*(Int128)minimum)return 0;
        ReadOnlySpan<int> premium=[0,300,500,1000,1500,2000,3000,5000,10000];
        ReadOnlySpan<int> share = consumer ? [5000,4500,4100,3300,2500,1700,800,200,0]
                                           : [5000,4000,3400,2200,1500,1000,400,100,0];
        int delta=(int)((Int128)(price-minimum)*10000/minimum);
        int i=1;
        while(premium[i]<delta)i++;
        int prob=share[i-1]-(share[i-1]-share[i])*(delta-premium[i-1])/(premium[i]-premium[i-1]);
        return 1_000_000L*prob/(10000-prob);
    }
    public static int Draw(ReadOnlySpan<long> prices,ulong sample) => Draw(prices, sample, false);
    public static int DrawConsumer(ReadOnlySpan<long> prices,ulong sample) => Draw(prices, sample, true);
    private static int Draw(ReadOnlySpan<long> prices,ulong sample,bool consumer)
    {
        if(prices.IsEmpty)throw new ArgumentException("Нет продавцов");
        long best=long.MaxValue;
        foreach(long price in prices)best=Math.Min(best,price);
        long total=0;
        foreach(long price in prices)total+=Weight(price,best,consumer);
        long pick=(long)(((UInt128)sample*(ulong)total)>>64);
        for(int i=0;i<prices.Length;i++)
            if((pick-=Weight(prices[i],best,consumer))<0)return i;
        throw new InvalidOperationException("Неверная сумма весов");
    }
}
