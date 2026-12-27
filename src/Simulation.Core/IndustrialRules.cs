using System.Collections.Immutable;

namespace Simulation.Core;

// Параметры 1.7. Доли и коэффициенты задаются целыми процентами, деньги в сотых монеты.
public sealed record IndustrialRules(
    int RemotePercent=15, int OfficePercent=3, int UtilityPercent=4, int SocialPercent=5,
    int RemoteRate=350, int OfficeRate=350, int UtilityRate=300, int SocialRate=350,
    int SalesTax=3, int AidPerThousand=45000, int CityPurchases=10, int ReserveMinor=1000,
    int Bread=35, int Dairy=25, int Pastry=20, int Furniture=10, int Electronics=10,
    int FoodCarry=5, int DurableCarry=40, int RenewalTicks=4000,
    int FoodOrders=60, int MaterialOrders=25, int EquipmentOrders=15,
    int PlantUse=100, int VehicleUse=100, int MineUse=100, int WarningTicks=150,
    int WearTicks=4000, int RepairTicks=1200, int TruckDistance=500, int MachineTicks=1000,
    int RawBuy=80, int RawSell=140, int BuildingBuy=85, int BuildingSell=135,
    int FoodBuy=90, int FoodSell=125, int MetalBuy=90, int MetalSell=130,
    int PartsBuy=90, int PartsSell=125, int TechBuy=90, int TechSell=120,
    int ShopPaybackTicks=5000, int LogisticsPercent=4, bool Packaging=true, bool PilotFactories=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool Automation=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    LivingCityRules? City=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    SupplyRules? Supply=null)
{
    public (int Bid,int Ask) Terms(string item) =>
        City?.Policy?.Exchange?.Lines.FirstOrDefault(x=>x.Item==item) is {} quote ?
        (quote.Bid, quote.Ask) : item switch
    {
        "wood" or "milk" or "grain" or "beet" or "stone" or "sand" or "iron_ore" or "copper_ore" or
        "bauxite" or "quartz" or "coal" or "oil" or "limestone" =>(RawBuy,RawSell),
        "plank" or "gravel" or "glass" or "concrete" or "asphalt" or "window" or "cement" or "bitumen" =>(BuildingBuy,BuildingSell),
        "bread" or "curd" or "cheese" or "cream" or "pastry" or "sugar" or "flour" =>(FoodBuy,FoodSell),
        "copper" or "wire" or "steel" or "steel_sheet" or "beam" or "aluminum" =>(MetalBuy,MetalSell),
        "chip" or "board" or "controller" or "electronics" =>(TechBuy,TechSell),
        _=>(PartsBuy,PartsSell)
    };
    public int PerBox(string item,int level)=>!Packaging||level<2?0:item switch
    {
        "bread"=>50,"cheese" or "curd" or "cream" or "pastry" or "glass"=>20,
        "spare" or "chip"=>10,"board" or "controller" or "electronics"=>5,_=>0
    };
    public static IEnumerable<MaterialCost> Upkeep(int level)
    {
        yield return new("plank",level);
        if(level>1)yield return new("steel",level-1);
        if(level>2)yield return new("lubricant",level-2);
        if(level>3)yield return new("spare",level-3);
    }
    [System.Text.Json.Serialization.JsonIgnore]
    public int CommercialRate=>City?.EnterpriseTax??SalesTax;
    public (long Tax,int Carry) TaxOn(long amount,int carry=0,bool business=false) =>
        Withhold(amount,business ? City?.BusinessTax ?? CommercialRate : CommercialRate,carry);

    // Обратная котировка использует тот же остаток продавца, что и платёж.
    public long GrossFor(long net,int carry,bool business)
    {
        if (net<=0) return 0;
        int rate=business ? City?.BusinessTax ?? CommercialRate : CommercialRate;
        if (rate==100) return long.MaxValue;
        return checked((long)(((Int128)(net-1)*100+carry)/(100-rate)+1));
    }
    internal static (long Tax,int Carry) Withhold(long amount,int percent,int carry)
    {
        Int128 sum=(Int128)amount*percent+carry;
        return (checked((long)(sum/100)),(int)(sum%100));
    }
    public long[] Split(long population)
    {
        int[] shares=[RemotePercent,OfficePercent,UtilityPercent,SocialPercent];
        long[] counts=new long[5];
        for(int i=0;i<4;i++)counts[i]=Math.Min(population-counts.Sum(),checked((long)(((Int128)population*shares[i]+50)/100)));
        counts[4]=population-counts.Sum();
        return counts;
    }
    public void Validate(EconomicRules rules)
    {
        City?.Validate(this,rules.CityDemand);
        if (City?.Policy?.Development is {} growth &&
            (growth.StartingCart && rules.EnterpriseSupply is not {CartEnabled:true} ||
             growth.FlexibleRotation && Supply == null))
            throw new ArgumentException("Invalid city development rules");
        Supply?.Validate(this);
        int[] percentages=[RemotePercent,OfficePercent,UtilityPercent,SocialPercent,SalesTax,CityPurchases,
            Bread,Dairy,Pastry,Furniture,Electronics,FoodOrders,MaterialOrders,EquipmentOrders,LogisticsPercent];
        int[] rates=[RemoteRate,OfficeRate,UtilityRate,SocialRate,AidPerThousand,ReserveMinor];
        int[] periods=[FoodCarry,DurableCarry,RenewalTicks,WearTicks,RepairTicks,TruckDistance,MachineTicks,ShopPaybackTicks];
        if(!rules.FreeTrade||rules.CityDemand is not {DynamicShare:false}||rules.Workshops?.CyclePercent==null||
           percentages.Any(v=>v is <0 or >100)||RemotePercent+OfficePercent+UtilityPercent+SocialPercent>100||
           Bread+Dairy+Pastry+Furniture+Electronics!=100||FoodOrders+MaterialOrders+EquipmentOrders!=100||
           rates.Any(v=>v is <0 or >10000000)||periods.Any(v=>v is <1 or >1000000)||
           new[]{PlantUse,VehicleUse,MineUse}.Any(v=>v is <0 or >1000)||WarningTicks is <0 or >100000||
           new[]{RawBuy,BuildingBuy,FoodBuy,MetalBuy,PartsBuy,TechBuy}.Any(v=>v is <1 or >100)||
           new[]{RawSell,BuildingSell,FoodSell,MetalSell,PartsSell,TechSell}.Any(v=>v is <101 or >300))
            throw new ArgumentException("Проверьте доли занятости, суммы корзин, ставки, сроки и внешние цены 1.7");
    }
}
