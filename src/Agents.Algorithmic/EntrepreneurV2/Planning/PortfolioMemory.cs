using Simulation.Core;
using static Agents.Algorithmic.Business;
using System.Text.Json.Serialization;

namespace Agents.Algorithmic;

internal sealed record PortfolioSample(long Tick,long Actor,string Action,string Status,string Reason,
    long Plant,string? Item,object Details,bool Group=false);

// Одна категория на барьер. Цель поездки — дополнительный разрез, а не ещё одна
// затрата. Неизвестный перерыв при загрузке не приписывается владельцу.
internal sealed class OwnerWindow
{
    public long Period {get;init;}
    public long Travel {get;set;}
    public long Handling {get;set;}
    public long Harvest {get;set;}
    public long Service {get;set;}
    public long Sales {get;set;}
    public long Building {get;set;}
    public long Contract {get;set;}
    public long Other {get;set;}
    public long Blocked {get;set;}
    public long Available {get;set;}
    public long SupplyTrips {get;set;}
    public long Interventions {get;set;}
    public long Paid {get;set;}
    public long BalanceChange {get;set;}
    [JsonIgnore] public long Count => Travel+Handling+Harvest+Service+Sales+Building+Contract+Other+Blocked+Available;
    internal bool Valid()=> Period>=0 && Count is >=0 and <=250 && Travel>=SupplyTrips && SupplyTrips>=0 &&
        Handling>=0 && Harvest>=0 && Service>=0 && Sales>=0 && Building>=0 && Contract>=0 &&
        Other>=0 && Blocked>=0 && Available>=0 && Paid>=0 && Interventions>=0;

    internal void Record(ControllerObservation o,EntrepreneurState state)
    {
        var active=state.Active;
        var step=active==null ? null : active.Steps[Math.Clamp(state.Step-(state.Pending==null?1:0),0,active.Steps.Length-1)];
        var goal=active?.Goal;
        if(o.Participant.Destination!=null)
        {
            Travel++;
            if(goal is "Harvest" or "OwnSupply" or "CollectPaid" or "DeliverInput" or "WholesalePickup" or "Procure" or "BuyImport")
                SupplyTrips++;
        }
        else if(o.Participant.Busy || active!=null || state.Pending!=null)
        {
            if(step?.Kind==ActionKind.Harvest) Harvest++;
            else if(goal is "BuildProduction" or "NewIndustry" or "ExpandEnterprise" or "ModernizeWorkshop") Building++;
            else if(active?.Details.Constraint is "FleetService" or "Maintenance" || goal is "Service" or "Maintenance") Service++;
            else if(goal is "WholesalePickup" or "CollectPaid" or "DeliverKit" or "SupplyContract") Contract++;
            else if(goal is "SellCapital" or "SellCityGoods" or "HaulOutput" or "StockShelf" or "OpenShelf") Sales++;
            else if(step?.Kind==ActionKind.Transfer) Handling++;
            else Other++;
        }
        else if(state.LastWait!="" || state.Memory.Failures.Any(x=>x.Until>o.Tick)) Blocked++;
        else Available++;
        if(o.Economics is {Receipts.IsDefaultOrEmpty:false} money)
            foreach(var payment in money.Receipts) Paid+=payment.Minor;
    }
}

internal sealed record TimeBudget(long Horizon,long Ticks,long Travel,long Handling,long Harvest,long Sales,
    long Service,long Construction,long Contracts,long Other,long Blocked,long Available,long SupplyTravel,
    long Interventions,long PaidMinor,long CashDeltaMinor)
{
    internal long PerPeriod(long n)=>n*1000/Math.Max(1,Ticks);
}

internal sealed class CapacityHistory
{
    public long Id {get;init;}
    public string Recipe {get;set;}="";
    public long Since {get;set;}
    public long Last {get;set;}
    public long Cycles {get;set;}
    public long Samples {get;set;}
    public long Starved {get;set;}
    public long Full {get;set;}
    public long Staff {get;set;}
    public long Running {get;set;}
    public long Completed {get;set;}
    internal CapacityHistory Reading() => (CapacityHistory)MemberwiseClone();
    internal bool Valid()=>Id>0 && Since>=0 && Last>=Since && Recipe is {Length:>0} &&
        Samples>=0 && Starved>=0 && Full>=0 && Staff>=0 && Running>=0 && Completed>=0 &&
        Starved+Full+Staff+Running<=Samples && Cycles>=0;
}

internal sealed partial class PortfolioMemory
{
    public string Stage {get;set;}="G";
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? CityStrategy {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? EfficiencyStage {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Stable {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool Development {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool StockReview {get;set;}
    // Проверка окупаемости V20. Базовая проверка дублирования ReviewCapacity
    // включается отдельно стратегией города и остаётся доступна V18.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public bool CapacityReview {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public string? PickupPolicy {get;set;}
    // Пересмотр допустим только пока последнее поручение принадлежит этому контроллеру.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public Dictionary<long,string>? Mandates {get;set;}
    internal bool OwnOrder(long plant,string command)=>Mandates?.GetValueOrDefault(plant)==command;
    internal bool Balanced => EfficiencyStage=="L";
    internal bool Cooperative => Balanced || EfficiencyStage=="K";
    // Для изменения размера закупки и оценки личной альтернативы нужна
    // та же полная выборка бюджета, из которой оценивается загрузка.
    internal bool Measured => Cooperative && Windows.Count>=12 && Windows.Count(w=>w.Count==250)>=12;
    internal bool Dispatch => Stable || Cooperative || EfficiencyStage is "D" or "G";
    internal bool ShopForecast => EfficiencyStage is "E" or "G";
    internal bool InvestmentReview => EfficiencyStage is "F" or "G";
    internal bool ReviewRetail => CityStrategy is "E" or "H";
    internal bool ReviewMobility => CityStrategy is "F" or "H";
    internal bool ReviewCapacity => CityStrategy is "G" or "H";
    internal bool ComparePrices=>Stage is "F" or "G";
    public List<OwnerWindow> Windows {get;init;}=[];
    public List<CapacityHistory> History {get;init;}=[];
    public long LastTick {get;set;}=-1;
    public long Balance {get;set;}
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long NextDiscount {get;set;}
    public long NextReport {get;set;}
    [JsonIgnore] internal Action<PortfolioSample>? Report {get;set;}
    internal bool Valid()=>(PickupPolicy==null || Development && PickupPolicy=="bid-v1") && (!Development || Stable) && (!StockReview || Development) &&
        (!CapacityReview || Development && !StockReview) &&
        (Mandates==null || Development && Mandates.Count<=64 && Mandates.All(p=>p.Key>0 && !string.IsNullOrEmpty(p.Value))) && (!Stable || CityStrategy=="H" && EfficiencyStage==null) &&
        (EfficiencyStage==null || CityStrategy=="H" && EfficiencyStage is "C" or "D" or "E" or "F" or "G" or "K" or "L") &&
        CityStrategy is null or "E" or "F" or "G" or "H" && Stage is "B" or "C" or "D" or "E" or "F" or "G" && LastTick>=-1 &&
        Windows is {Count:<=21} && Windows.All(w=>w!=null && w.Valid() && w.Period<=LastTick/250) &&
        Windows.Zip(Windows.Skip(1)).All(x=>x.First.Period<x.Second.Period) &&
        History is {Count:<=128} && History.All(h=>h!=null && h.Valid()) && NextReport>=0 && NextDiscount>=0 &&
        SitesValid() && SupplyValid();

    internal void Observe(ControllerObservation o,EntrepreneurState state)
    {
        if(o.Tick<=LastTick) return;
        long period=o.Tick/250;
        if(Windows.Count==0 || Windows[^1].Period!=period)
        {
            Windows.RemoveAll(w=>w.Period<period-20);
            Windows.Add(new(){Period=period});
        }
        var w=Windows[^1];
        w.Record(o,state);
        if(LastTick>=0) w.BalanceChange+=o.Account.BalanceMinor-Balance;
        Balance=o.Account.BalanceMinor;
        LastTick=o.Tick;
        if(o.Tick%20!=0) return;
        foreach(var plant in o.Enterprises)
        {
            if(plant.Workshops.IsDefault) continue;
            foreach(var unit in plant.Workshops)
            {
                var h=History.Find(x=>x.Id==unit.Id);
                // За длинный период старые наблюдения получают половинный вес.
                if(h==null || h.Recipe!=unit.RecipeId)
                {
                    if(h!=null) History.Remove(h);
                    if(History.Count>=128) History.RemoveAt(0);
                    History.Add(h=new(){Id=unit.Id,Recipe=unit.RecipeId,Since=o.Tick,Cycles=unit.CompletedBatches});
                }
                if(h.Samples>=150)
                {
                    h.Samples/=2; h.Starved/=2; h.Staff/=2; h.Running/=2; h.Full/=2; h.Completed/=2;
                }
                h.Samples++;
                h.Last=o.Tick;
                h.Completed+=Math.Max(0,unit.CompletedBatches-h.Cycles);
                h.Cycles=unit.CompletedBatches;
                if(unit.ReasonCode=="NoInputs") h.Starved++;
                else if(unit.ReasonCode=="NoOutputSpace") h.Full++;
                else if(unit.Enabled && unit.Staff==0) h.Staff++;
                else if(unit.BatchId!=0) h.Running++;
            }
        }
        if(Stage is "D" or "E" or "F" or "G") ObserveSupply(o);
    }

    // Для оценки берём полные корзины и хвост до текущего решения.
    internal TimeBudget Budget(long horizon=3000)
    {
        var a=Windows.Where(w=>w.Period*250>LastTick-horizon).ToArray();
        return new(horizon,a.Sum(w=>w.Count),a.Sum(w=>w.Travel),a.Sum(w=>w.Handling),
            a.Sum(w=>w.Harvest),a.Sum(w=>w.Sales),a.Sum(w=>w.Service),a.Sum(w=>w.Building),
            a.Sum(w=>w.Contract),a.Sum(w=>w.Other),a.Sum(w=>w.Blocked),a.Sum(w=>w.Available),
            a.Sum(w=>w.SupplyTrips),a.Sum(w=>w.Interventions),a.Sum(w=>w.Paid),a.Sum(w=>w.BalanceChange));
    }

    internal void Selected(Business b,Intent choice)
    {
        if(Windows.Count>0 && choice.Steps.Any(a=>a.Kind is ActionKind.MoveTo or ActionKind.Transfer or ActionKind.Harvest))
            Windows[^1].Interventions++;
        if(choice.Goal=="BuyMachine" && choice.Project is {} p)
            RememberSite(b,p);
    }

    internal void Review(Business b)
    {
        if(b.Tick>=NextReport)
        {
            NextReport=b.Tick+250;
            if(Report!=null)
            {
                if (ReviewCapacity) FollowUp(b);
                if (EfficiencyStage!=null)
                    Report(new(b.Tick,b.Actor,"OwnerValue","measured","Window",0,null,b.Opportunity));
                if(b.O.Retail is {} market)
                {
                    var lines=b.Lines.GroupBy(l=>l.Id).Select(x=>new
                    {
                        Plant=x.Key,x.First().Plant.Level,Product=x.First().Product,
                        Batches=x.Sum(l=>l.Workshop.CompletedBatches),Running=x.Count(l=>l.InProcess)
                    }).ToArray();
                    var mines=b.O.Equipment.Select(m=>new
                    {
                        Machine=m.Id.Value,m.Deployed,m.ResourceItem,m.Mode,m.ReasonCode,m.Level,m.CompletedCycles,
                        m.Position,Store=m.StorageId.Value,Stock=m.ResourceItem==null ? 0 : Free(b.Store(m.StorageId),m.ResourceItem)
                    }).ToArray();
                    var routes=market.Routes.Select(r=>new {r.Id,r.Vehicle,r.State,r.Cycles,r.DeliveredVolume,r.TotalPay}).ToArray();
                    Report(new(b.Tick,b.Actor,"Assets","measured","Window",0,null,new
                    {
                        Lines=lines,Mines=mines,Routes=routes,Trucks=b.O.OwnLogistics.Count(t=>t.VehicleId>0)
                    }));
                }
                foreach(long horizon in new[]{1000,3000,5000})
                    Report(new(b.Tick,b.Actor,"OwnerTime","measured","Window",0,null,Budget(horizon)));
            }
        }
        if(Stage is "D" or "E" or "F" or "G") ReviewSupply(b);
    }
}
