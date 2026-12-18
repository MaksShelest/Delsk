namespace Simulation.Core;

public sealed record CommunityData
{
    // Столица, администрация, коммунальные службы, образование и медицина.
    public long[] Jobs {get;init;}=new long[4];
    public long[] Salary {get;init;}=new long[4];
    public long[] Fraction {get;init;}=new long[4];
    public long[] Accrued {get;init;}=new long[4];
    public long Subsidy {get;set;}
    public long Shortfall {get;set;}
    public long LimitNumerator {get;set;}
    public long UsedLimit {get;set;}
    public long TaxAtClose {get;set;}
    public long LastTax {get;set;}
    public long OrderLimit {get;set;}
    public long Expired {get;set;}
    // Хлеб, молочные, выпечка, мебель и бытовая электроника.
    public long[] Wallet {get;init;}=new long[5];
    public long[] Spend {get;init;}=new long[5];
    public long[] Unmet {get;init;}=new long[5];
    public long[] Demand {get;init;}=new long[5];
    public long[] Stock {get;init;}=new long[2];
    public long[] Aging {get;init;}=new long[2];
    public long[] Procurement {get;init;}=new long[3];
    public long[] Order {get;init;}=new long[3];
    internal CommunityData Copy()=>this with {Jobs=[..Jobs],Salary=[..Salary],Fraction=[..Fraction],
        Accrued=[..Accrued],Wallet=[..Wallet],Spend=[..Spend],Unmet=[..Unmet],Demand=[..Demand],
        Stock=[..Stock],Aging=[..Aging],Procurement=[..Procurement],Order=[..Order]};
}
public sealed record CommunityView(long Residents,long PrivateJobs,long Unemployed,long Income,long Funded,long Paid,
    long Treasury,long Available,long Tax,int TaxPercent,long Initial,long ExternalIn,long ExternalOut,long Total,
    long Error,CommunityData Data);
internal sealed record SellerCarry(long Actor,int Carry);
internal sealed record IndustrySave(CommunityData City,SellerCarry[] Taxes,ServiceRecord[] Equipment);

public sealed partial class SimulationEngine
{
    private CommunityData? _town;
    private static readonly string[] CivicIncome=["RemotePay","OfficePay","UtilityPay","SocialPay"];
    private long FreeResidents=>_unemployed-(_town?.Jobs.Sum()??0);
    private long PrivateWorkforce(long population)=>EconomyRules.Industry?.Split(population)[4]??population;
    public int SalesRemainder(ParticipantId id)=>_economy.Accounts[_actors[id.Value].Account].TaxCarry;
    public CommunityView? Community()
    {
        if(_town==null||_basket==null)return null;
        var city=_economy.Accounts[_treasury];
        long total=_economy.Accounts.Values.Sum(x=>x.Balance);
        return new(_population,_population-_unemployed,FreeResidents,Earned(_basket),_basket.Funded,_basket.Paid,
            city.Balance,city.Available,_economy.CollectedTax,EconomyRules.Industry!.SalesTax,_economy.InitialMoney,
            _economy.ExternalIn,_economy.ExternalOut,total,total-_economy.InitialMoney-_economy.ExternalIn+_economy.ExternalOut,_town.Copy());
    }
    private IndustrySave? SaveIndustry()=>_town==null?null:new(_town.Copy(),
        [.._actors.Keys.Order().Select(id=>new SellerCarry(id,SalesRemainder(new(id))))],SaveService());
    private void RestoreIndustry(IndustrySave? save)
    {
        if((save==null)!=(_town==null))throw new CheckpointException("InvalidIndustryProfile");
        if(save==null)return;
        _town=save.City.Copy();
        if(!save.Taxes.Select(x=>x.Actor).SequenceEqual(_actors.Keys.Order()))throw new CheckpointException("InvalidTaxAccounts");
        foreach(var entry in save.Taxes)
        {
            var account=_economy.Accounts[_actors[entry.Actor].Account];
            long gross=_economy.Ledger.Where(l=>l.CreditAccount==account.Id&&EconomyTransaction.Taxable(l.Reason)).Sum(l=>l.AmountMinor);
            var (tax,carry)=EconomyRules.Industry!.TaxOn(gross);
            if(carry!=entry.Carry||tax!=_economy.Entries("SalesTax").Where(l=>l.DebitAccount==account.Id&&l.CreditAccount==_treasury).Sum(l=>l.AmountMinor))
                throw new CheckpointException("InvalidSalesTax");
            account.TaxCarry=carry;
        }
        for(int i=0;i<4;i++)
            if(_town.Salary[i]!=_economy.Entries(CivicIncome[i]).Sum(l=>l.AmountMinor))throw new CheckpointException("InvalidPublicPay");
        if(_town.Subsidy!=_economy.Entries("PublicGrant").Sum(l=>l.AmountMinor))throw new CheckpointException("InvalidPublicGrant");
        RestoreService(save.Equipment);
    }
    private void CheckCommunity(CommunityData t)
    {
        if(FreeResidents<0||t.Jobs.Length!=4||t.Jobs.Any(x=>x<0)||t.Wallet.Length!=5||t.Order.Length!=3||
           t.Fraction.Any(x=>x is <0 or >=100)||t.Wallet.Any(x=>x<0)||t.Order.Any(x=>x<0)||t.Expired<0||
           t.Stock.Any(x=>x<0)||t.UsedLimit>t.LimitNumerator/114000||t.TaxAtClose>_economy.CollectedTax||
           t.Spend.Sum()!=_basket!.Paid||t.Procurement.Sum()!=_basket.AidPaid||t.Order.Sum()!=_basket.AidBudget||
           t.Wallet.Sum()+t.Expired+t.Spend.Sum()!=_basket.Funded)
            throw new InvalidOperationException("Unbalanced community accounts");
    }

    // Человеко-тиковый учёт до расчёта. Проводки раз в 10 тиков и на границе потребительского периода.
    private void PayCommunity()
    {
        if(_town is not {} t || EconomyRules.Industry is not {} p)return;
        var people=p.Split(_population);
        long open=_unemployed;
        if(Tick%1000==1){t.LimitNumerator=0;t.UsedLimit=0;}
        if(Tick>0)t.LimitNumerator=checked(t.LimitNumerator+_population*p.AidPerThousand);
        long own=Math.Max(0,_economy.Accounts[_treasury].Available-p.ReserveMinor);
        long grant=t.LimitNumerator/114000-t.UsedLimit;
        Span<int> rates=[p.RemoteRate,p.OfficeRate,p.UtilityRate,p.SocialRate];
        bool pay=Tick>0&&(Tick%10==0||Tick%EconomyRules.CityDemand!.PeriodTicks==0);
        var tx=pay?_economy.Begin(Tick):null;
        for(int i=0;i<4;i++)
        {
            long jobs=rates[i]>0?Math.Min(open,people[i]):0;
            open-=jobs;
            if(Tick>0)t.Accrued[i]=checked(t.Accrued[i]+jobs*rates[i]);
            t.Jobs[i]=Tick==0||pay?jobs:Math.Min(t.Jobs[i],jobs);
            if(tx==null)continue;
            long sum=t.Accrued[i]+t.Fraction[i],amount=sum/100;
            t.Accrued[i]=0;
            t.Fraction[i]=sum%100;
            if(i==0)
            {
                if(amount>0)tx.CreditExternal(_wages,amount,CivicIncome[i]);
            }
            else
            {
                long paid=Math.Min(amount,own+grant);
                long aid=Math.Max(0,paid-own);
                if(aid>0)
                {
                    tx.CreditExternal(_treasury,aid,"PublicGrant");
                    grant-=aid;t.UsedLimit+=aid;t.Subsidy+=aid;
                }
                if(paid<amount)
                {
                    t.Shortfall+=amount-paid;
                    t.Jobs[i]=jobs*paid/amount;
                }
                if(paid>0)tx.Pay(_treasury,_wages,paid,CivicIncome[i]);
                own-=paid-aid;
                amount=paid;
            }
            t.Salary[i]+=amount;
        }
        tx?.Commit();
    }
    public static long[] AllocateBudget(long budget,params int[] percentages)
    {
        long[] shares=new long[percentages.Length];
        int cumulative=0;
        long allocated=0;
        for(int i=0;i<shares.Length;i++)
        {
            long total=Portion(budget,cumulative+=percentages[i]);
            shares[i]=total-allocated;allocated=total;
        }
        return shares;
    }
    private void RenewBudgets(CommunityData t,CityDemandRules rules)
    {
        var p=EconomyRules.Industry!;
        var b=_basket??new();
        var tx=_economy.Begin(Tick);
        if(t.Wallet.Sum()>0)tx.ReleaseMoney(_wages,BasketHold);
        if(b.AidBudget>0)tx.ReleaseMoney(_treasury,FoodHold);
        long earned=Earned(b);
        Int128 allocation=(Int128)(earned-b.Earned)*rules.WagePercent+b.Remainder;
        long added=checked((long)(allocation/100));
        var shares=AllocateBudget(added,p.Bread,p.Dairy,p.Pastry,p.Furniture,p.Electronics);
        long portions=(_population+rules.PeoplePerPortion-1)/rules.PeoplePerPortion;
        var demand=AllocateBudget(portions,p.Bread,p.Dairy,p.Pastry,p.Furniture,p.Electronics);
        for(int i=0;i<5;i++)
        {
            t.Unmet[i]+=t.Demand[i];
            long cap=shares[i]*p.FoodCarry;
            if(i>=3)
            {
                int j=i-3;
                long price=_items[i==3?"furniture":"electronics"].BasePriceMinor;
                cap=Math.Max(Portion(price,rules.PricePercent),shares[i]*p.DurableCarry);
                t.Aging[j]+=t.Stock[j]*rules.PeriodTicks;
                t.Stock[j]-=Math.Min(t.Stock[j],t.Aging[j]/p.RenewalTicks);
                t.Aging[j]%=p.RenewalTicks;
                demand[i]=Math.Min(Math.Max(0,(_population+3)/4-t.Stock[j]),1+_population/100);
            }
            t.Demand[i]=demand[i];
            long available=t.Wallet[i]+shares[i];
            t.Wallet[i]=Math.Min(available,cap);
            t.Expired+=available-t.Wallet[i];
        }
        t.LastTax=_economy.CollectedTax-t.TaxAtClose;
        t.TaxAtClose=_economy.CollectedTax;
        t.OrderLimit=Math.Min(Portion(t.LastTax,p.CityPurchases),
            Math.Max(0,_economy.Accounts[_treasury].Available+b.AidBudget-p.ReserveMinor));
        AllocateBudget(t.OrderLimit,p.FoodOrders,p.MaterialOrders,p.EquipmentOrders).CopyTo(t.Order,0);
        if(t.Wallet.Sum()>0)tx.HoldMoney(_wages,BasketHold,t.Wallet.Sum());
        if(t.OrderLimit>0)tx.HoldMoney(_treasury,FoodHold,t.OrderLimit);
        tx.Commit();
        long need=demand.Sum();
        _basket=b with {Earned=earned,Funded=b.Funded+added,Remainder=(long)(allocation%100),AidBudget=t.OrderLimit,
            Missed=b.Missed+b.Unmet,Unmet=need,Need=b.Need+need};
        if(Tick>0)Emit("CityDemandRenewed",quantity:need,money:added);
    }
    private static int ConsumerClass(string item)=>item switch
    {
        "bread"=>0,"cheese" or "cream" or "curd"=>1,"pastry"=>2,"furniture"=>3,"electronics"=>4,_=>-1
    };
    private IEnumerable<CityOrder> ResidentOrders(CommunityData t)
    {
        foreach(string item in CityItems.Append("electronics"))
        {
            int k=ConsumerClass(item);
            long price=_items[item].BasePriceMinor;
            long q=Math.Min(t.Demand[k],t.Wallet[k]/price);
            if(q>0)yield return new(item,q,price,false);
        }
    }
    private void ShopForCity(CommunityData t)
    {
        var r=EconomyRules.CityDemand!;
        if(Tick==0||Tick%r.PeriodTicks!=0)return;
        long materials=(_population+24)/25;
        foreach(bool municipal in new[]{false,true})
        foreach(var s in _shelves.Values.Where(x=>x.Open).OrderBy(x=>x.Price).ThenBy(x=>x.Shop).ThenBy(x=>x.Item,StringComparer.Ordinal))
        {
            int category=ConsumerClass(s.Item);
            int kind=category switch {>=3=>2,>=0=>0,_=>s.Item is "plank" or "gravel" or "steel" or "glass" or "concrete"?1:-1};
            if(kind<0||(!municipal&&category<0))continue;
            if(s.Price>Portion(_items[s.Item].BasePriceMinor,municipal?r.AidPricePercent:r.PricePercent))continue;
            long budget=municipal?t.Order[kind]:t.Wallet[category];
            long need=category<0?materials:t.Demand[category];
            long q=Math.Min(Math.Min(budget/s.Price,need),ListingFor(s,0).Units);
            if(q<=0)continue;
            var shop=_buildings[s.Shop];
            long amount=checked(q*s.Price);
            string reason=municipal?"MunicipalFood":"ResidentPurchase";
            var tx=_economy.Begin(Tick);
            tx.RemoveFreeStock(shop.Input,s.Item,q);
            tx.Pay(municipal?_treasury:_wages,_actors[shop.Owner].Account,amount,reason,municipal?FoodHold:BasketHold);
            tx.Commit();
            if(municipal){t.Order[kind]-=amount;t.Procurement[kind]+=amount;}
            else {t.Wallet[category]-=amount;t.Spend[category]+=amount;}
            if(category>=0)t.Demand[category]-=q;else materials-=q;
            if(category>=3)t.Stock[category-3]+=q;
            _flows[s.Item].FinalUse+=q;
            var old=_basket!;
            _basket=old with {Paid=old.Paid+(municipal?0:amount),AidPaid=old.AidPaid+(municipal?amount:0),
                AidBudget=t.Order.Sum(),ResidentConsumed=old.ResidentConsumed+(municipal?0:q),
                AidConsumed=old.AidConsumed+(municipal?q:0),Unmet=old.Unmet-(category>=0?q:0),Need=old.Need+(category<0?q:0)};
            Emit(reason,shop.Owner,s.Shop,s.Item,q,amount,reason:municipal?"MunicipalOrder":"Stall");
            ShelfSale(s,q,amount);
        }
    }
}
