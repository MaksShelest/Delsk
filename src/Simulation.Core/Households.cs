namespace Simulation.Core;

// Остатки подкреплены счётом выплаченной зарплаты. Счётчики накопительные,
// размер состояния зависит только от справочника, а не от времени и населения.
public sealed record LivingAccounts
{
    public long Savings {get;set;}
    public long Reserve {get;set;}
    public long FromReserve {get;set;}
    public long ExtraPortions {get;set;}
    public long FoodNeed {get;set;}
    public long[] Allocated {get;init;}=new long[LivingCityRules.Groups];
    public long[] Needs {get;init;}=new long[LivingCityRules.Groups];
    public long[] Covered {get;init;}=new long[LivingCityRules.Groups];
    public long[] Public {get;init;}=new long[LivingCityRules.Groups];
    public long[] Substituted {get;init;}=new long[3];
    public long[] Units {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] Portions {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] Purchases {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] Cost {get;init;}=new long[LivingCityRules.Goods.Length];
    // Нет полки, нет свободного остатка, завышенная цена, не хватает средств, нет товара в справочнике.
    // Закрытая лавка и отсутствие производителя также считаются раздельно.
    public long[] Misses {get;init;}=new long[LivingCityRules.Groups*7];
    public long[] Low {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] High {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] Listed {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] PriceSum {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] Pairs {get;init;}=new long[10];
    public long[] Dear {get;init;}=new long[10];
    public long SoldOut {get;set;}
    public long Sole {get;set;}
    public long Contested {get;set;}
    public long Cheapest {get;set;}
    public long Tied {get;set;}
    public long Premium {get;set;}
    public long Sellers {get;set;}
    public long PriceRejected {get;set;}
    public long Empty {get;set;}
    public long[] Offered {get;init;}=new long[LivingCityRules.Goods.Length];
    public long[] Stocked {get;init;}=new long[LivingCityRules.Goods.Length];
    internal static LivingAccounts Create(ConsumerRules? market)
    {
        if (market is null) return new();
        int n = ConsumerRules.Items.Length;
        return new() { Units=new long[n], Portions=new long[n], Purchases=new long[n], Cost=new long[n],
            Low=new long[n], High=new long[n], Listed=new long[n], PriceSum=new long[n],
            Offered=new long[n], Stocked=new long[n] };
    }

    internal LivingAccounts Copy()=>this with
    {
        Public=[..Public],Allocated=[..Allocated],Needs=[..Needs],Covered=[..Covered],Substituted=[..Substituted],
        Units=[..Units],Portions=[..Portions],Purchases=[..Purchases],Cost=[..Cost],Misses=[..Misses],
        Low=[..Low],High=[..High],Listed=[..Listed],PriceSum=[..PriceSum],Pairs=[..Pairs],Dear=[..Dear],
        Offered=[..Offered],Stocked=[..Stocked]
    };
}

public sealed partial class SimulationEngine
{
    private long[] RenewLiving(CommunityData t,IndustrialRules p,CityDemandRules rules,long earned,long funded,long portions)
    {
        if (p.City!.Consumer is { } market) return RenewConsumerBudget(t, p, rules, earned, funded, market);
        if(Tick==0)portions=0;
        var a=t.Living!;
        var policy=p.City!;
        var allocation=policy.Allocation(funded,p);
        a.Savings=earned-funded;
        long period=Tick/rules.PeriodTicks;
        var food=LivingCityRules.Split(checked(a.FoodNeed+portions),p.Bread,p.Dairy,p.Pastry);
        a.FoodNeed+=portions;
        long households=(_population+3)/4;
        long[] demand=[food[0]-a.Needs[0],food[1]-a.Needs[1],food[2]-a.Needs[2],
            Periodic(policy.HouseholdPeriod,20),0,Periodic(policy.RepairPeriod,30),Periodic(policy.OtherPeriod,50)];
        long Periodic(int interval,int group)=>period>0&&period%interval==0?(households+group-1)/group:0;
        for(int i=0;i<demand.Length;i++)
        {
            t.Unmet[i]+=t.Demand[i];
            t.Demand[i]=demand[i];
            a.Needs[i]+=demand[i];
            long share=allocation[i]-a.Allocated[i];
            a.Allocated[i]=allocation[i];
            long available=checked(t.Wallet[i]+share);
            long price=LivingCityRules.Goods.Where(x=>x.Category==i).Select(x=>_items[x.Item].BasePriceMinor).DefaultIfEmpty().Max();
            long cap=i==4?0:Math.Max(Portion(price,rules.PricePercent),share*(i<3?p.FoodCarry:p.DurableCarry));
            t.Wallet[i]=Math.Min(available,cap);
            a.Reserve+=available-t.Wallet[i];
        }
        return demand;
    }

    private IEnumerable<CityOrder> LivingOrders(CommunityData t)
    {
        var rules=EconomyRules.CityDemand!;
        foreach(var (k,item,portions) in LivingCityRules.Goods)
        {
            // Публичный сигнал представляет текущую платёжеспособную потребность.
            // Товары одной группы конкурируют за один и тот же бюджет.
            if(t.Demand[k]==0)continue;
            long price=Portion(_items[item].BasePriceMinor,rules.PricePercent);
            long funds=AvailableFor(t,k);
            long ceiling=Math.Min(price,funds);
            if(ceiling>0)yield return new(item,Math.Min((t.Demand[k]+portions-1)/portions,funds/ceiling),ceiling,false);
        }
    }
}
