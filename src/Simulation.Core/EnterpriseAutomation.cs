namespace Simulation.Core;

public sealed record LivingRules(int MaxPorters = 3, int ReviewTicks = 20, int StrategyTicks = 180,
    long PurchasingMinor = 20000, int BufferPercent = 125, bool DelegateFleet = true,
    bool DelegatePurchases = true, bool Invest = true, bool SharedMarket = false,
    int ImportPercent = 100, int RegionalMinor = 0, bool Components = false,
    long ProchipMinor = 70000, long DriveMinor = 50000, int CriticalPremium = 25)
{
    internal void Validate()
    {
        if (MaxPorters is <1 or >8 || ReviewTicks is <1 or >240 || StrategyTicks is <1 or >1000 ||
            RegionalMinor is <0 or >10000 || CriticalPremium is <0 or >50 ||
            ProchipMinor is <1 or >=88000 || DriveMinor is <1 or >=62000 ||
            ImportPercent is <1 or >100 || !SharedMarket && ImportPercent!=100 ||
            PurchasingMinor is <0 or >1000000000 || BufferPercent is <1 or >500)
            throw new ArgumentException("Invalid enterprise automation rules");
    }
}

public enum StockMode { Minimal, Standard, Extended, Series }

// Бюджет относится к закупкам за 1000 тиков. Обещанную плату за рейс резервирует Freight.
public sealed record EnterpriseMandate(long BudgetMinor, long ReserveMinor, long CeilingMinor,
    StockMode Stock = StockMode.Standard, bool Supply = true, bool RefillShop = true,
    bool Maintenance = true, bool Local = true, bool Capital = false, bool Own = true,
    long Supplier = 0, bool Paused = false, bool Fleet = true, string Priority = "",
    long Keep = 0, bool Contracts = true)
{
    // По разрешению владельца проверяем сбыт, рабочий капитал и физический вывоз перед оплатой.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool Planned { get; init; }

    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ProductionTarget? Target { get; init; }

    internal bool Valid => (Target==null || Target is {Recipe.Length:>0,Batches:>0,Reorder:>0,Until:>0} &&
        Target.Reorder<=Target.Batches) && BudgetMinor is >=0 and <=1000000000 && ReserveMinor is >=0 and <=1000000000 &&
        CeilingMinor is >0 and <=1000000000 && Enum.IsDefined(Stock) && Supplier>=0 &&
        Priority is {Length:<=64} && Keep is >=0 and <=1000000;
}

public sealed record DelegatedWork(EnterpriseMandate Policy, string Command, long Period, long SpentMinor, string Reason);

public sealed partial class SimulationEngine
{
    private LivingRules? Living => SupplyProfile?.Living;
    private bool ForecastSupply => EconomyRules.UsesOrderForecast();
    // Истечение срока серии возвращает владельцу обычный режим. Явный
    // выбор увеличенного запаса без срока остаётся действующим.
    private bool PlansSeries(EnterpriseMandate? policy) => ForecastSupply &&
        (ContinuousSupply?.ForecastOrders!=true || policy is not {Planned:true} ||
         (policy.Target is {} plan ? plan.Until>Tick : policy.Stock!=StockMode.Standard));
    private const int FundingPeriod = 1000;

    private void SetDelegation(ActorState actor, CommandEnvelope command, EnterpriseMandate policy)
    {
        long id=command.Action.Enterprise.Value;
        if (Living==null || !_enterprises.TryGetValue(id,out var e) || e.Definition.OwnerId!=actor.Id ||
            Demolished(id) || PreparingDemolition(id)) throw new RuleViolation("NotAvailable");
        if (!policy.Valid || policy.Target is {} plan && (!ForecastSupply || plan.Until<=Tick ||
            !UnitsFor(id).Any(u=>u.Recipe.Id==plan.Recipe)) || policy.Supplier==actor.Id || policy.Supplier!=0 && !_actors.ContainsKey(policy.Supplier) ||
            policy.Priority!="" && !_items.ContainsKey(policy.Priority)) throw new RuleViolation("InvalidSupplyPolicy");
        // Изменение лимитов и повторная активация не обновляют уже израсходованный бюджет.
        long period=Tick/FundingPeriod;
        long used=e.Delegation is {} old && old.Period==period ? old.SpentMinor : 0;
        e.Delegation=new(policy,command.CommandId,period,used,policy.Paused?"UserPaused":"Waiting");
        foreach (var line in _logistics.Values.Where(l=>l.Enterprise==id))
        {
            ClearDelegated(line);
            if (!line.Queue.Any(j=>!j.Delegated) && !_runs.ContainsKey(line.VehicleId))
                line.InboundEnabled=line.Enabled=!policy.Paused && (line.VehicleId==0 || policy.Fleet);
        }
        Emit("EnterprisePolicySet",actor.Id,id,reason:e.Delegation.Reason,command:command.CommandId);
    }

    private void ValidateDelegation(EnterpriseState e, DelegatedWork work)
    {
        if (Living==null || work.Policy is not { Valid:true } || work.Policy.Target!=null && !ForecastSupply || work.Period<0 || work.Period>Tick/FundingPeriod ||
            work.SpentMinor is <0 or >1000000000 || !_seenCommands.TryGetValue(work.Command,out var c) ||
            c.ActorId.Value!=e.Definition.OwnerId || c.Action.Enterprise.Value!=e.Definition.Id ||
            c.Action.Kind!=ActionKind.SetSupplyPolicy || c.Action.Mandate!=work.Policy ||
            !_results.TryGetValue(work.Command,out var result) || result.Status!=ResultStatus.Accepted)
            throw new InvalidOperationException("Invalid enterprise mandate");
    }

    private static void ClearDelegated(LogisticsState line)
    {
        line.Queue.RemoveAll(j=>j.Delegated && j.Key!=line.Trip?.JobKey);
        for (int i=0;i<line.Queue.Count;i++)
            if (line.Queue[i].Delegated) line.Queue[i]=line.Queue[i] with {Enabled=false};
    }

    private void AdvanceDelegations()
    {
        if (Living is not {} rules || Tick%rules.ReviewTicks!=0) return;
        foreach (var e in _enterprises.Values.Where(x=>x.Delegation!=null).OrderBy(x=>x.Definition.Id))
        {
            var work=e.Delegation!;
            var policy=work.Policy;
            if (policy.Paused) continue;
            var lines=_logistics.Values.Where(l=>l.Enterprise==e.Definition.Id &&
                (l.VehicleId==0 || policy.Fleet && !_runs.ContainsKey(l.VehicleId)) &&
                (l.Group.PendingWage??l.Group.Wage)>0).OrderBy(l=>l.Id).ToArray();
            if (work.Period!=Tick/FundingPeriod)
                e.Delegation=work=work with {Period=Tick/FundingPeriod,SpentMinor=0};
            if (PreparingDevelopment(e.Definition.Id) || DemolitionInventory(e.Input) ||
                !lines.Any(l=>l.InboundEnabled || l.Enabled))
            {
                foreach (var line in lines) ClearDelegated(line);
                e.Delegation=work with { Reason=lines.Length==0?"NoCarrier":"UserPaused" };
                continue;
            }
            var owner=_actors[e.Definition.OwnerId];
            string reason="SupplyCovered";
            var jobs=new List<LogisticsJobView>();
            void Route(long from,long to,string item)
            {
                if (jobs.Count>=60 || from==to) return;
                string key=TransportKey(from,to,item);
                if (jobs.Any(j=>j.Key==key)) return;
                jobs.Add(new(key,0,default,default,true,0,new(from),new(to),item,Delegated:true));
                reason="Waiting";
            }
            var units=UnitsFor(e.Definition.Id).Where(x=>x.Enabled).ToArray();
            if (policy.RefillShop)
                foreach (var shelf in SortedShelves().Where(s=>s.Open && _buildings[s.Shop].Owner==owner.Id &&
                    !DemolitionInventory(_buildings[s.Shop].Input) && ProductionOutputs(e).Contains(s.Item)))
                    Route(e.Output,_buildings[shelf.Shop].Input,shelf.Item);

            var required=units.SelectMany(u=>u.Recipe.Ingredients.Select(i=>i.ItemId)).Distinct().ToList();
            if (!policy.Supply) required.Clear();
            if (policy.Maintenance && units.Length!=0 && _buildings.TryGetValue(e.Definition.Id,out var b))
                required.AddRange(Parts.Take(b.Level));
            long reserve=Math.Max(policy.ReserveMinor,ProductionReserve(owner.Id));
            foreach (string item in required.Distinct().OrderByDescending(i=>i==policy.Priority).ThenBy(i=>i,StringComparer.Ordinal))
            {
                long deficit=DelegatedDeficit(e,item,policy,rules);
                if (deficit<=0 || !lines.Any(l=>l.InboundEnabled && l.CargoCapacity>=_items[item].UnitVolume)) continue;
                // За оплаченной партией идём раньше новой покупки. В пути учитывается только оставшийся объём.
                var sources=Sources(e,owner.Id,policy,item).Distinct().Select(id=>_economy.Inventories[id])
                    .Where(i=>Spare(e,policy,i,item)>0).OrderBy(i=>Manhattan(i.Position,e.Definition.Position)).ThenBy(i=>i.Id);
                foreach (var source in sources)
                {
                    Route(source.Id,e.Input,item);
                    deficit-=Spare(e,policy,source,item);
                    if (deficit<=0) break;
                }
                // В первом опыте наличие части заказа мешало докупить остаток
                // до отправки. Вторая версия сохраняет обычное правило серии.
                if (deficit<=0 || (!PlansSeries(policy) || ContinuousSupply is {AdaptiveMaintenance:true,AdaptiveMaintenanceV2:false} &&
                    !ProductionUses(e,item)) && jobs.Any(j=>j.ItemId==item && j.Destination.Value==e.Input) ||
                    e.SupplyPlans.Any(p=>p.ItemId==item) || !rules.DelegatePurchases) continue;
                if (policy.Planned)
                {
                    long target=PlansSeries(policy) ? deficit : PurchaseLimit(e,owner,item,!ForecastSupply && policy.Stock==StockMode.Series);
                    if (ContinuousSupply?.ForecastOrders==true && !ProductionUses(e,item))
                        target=ContinuousSupply.MaintenanceBatch>0 || MaintenanceOutlook(e,item,policy).Units>1
                            ? deficit : Math.Min(1,target);
                    if (target<=0 || jobs.Count>=60 || _economy.Inventories[owner.Inventory].Free(item)>0)
                    {reason="SupplyCovered";continue;}
                    deficit=Math.Min(deficit,target);
                }
                long funds=Math.Min(policy.BudgetMinor-work.SpentMinor,_economy.Accounts[owner.Account].Available-reserve);
                if (funds<=0) {reason="NoMoney";continue;}
                try
                {
                    var purchase=DelegatePurchase(owner,e,work,item,deficit,funds,lines);
                    if (purchase==null) {reason="NoStock";continue;}
                    var (pickup,cost)=purchase.Value;
                    work=work with {SpentMinor=work.SpentMinor+cost};
                    Route(pickup,e.Input,item);
                }
                catch (RuleViolation ex) {reason=ex.ReasonCode;}
            }
            e.Delegation=work with {Reason=reason};
            foreach (var line in lines)
            {
                line.Queue.RemoveAll(j=>j.Delegated && line.Trip?.JobKey!=j.Key && !jobs.Any(x=>x.Key==j.Key));
                foreach (var j in jobs)
                {
                    int n=line.Queue.FindIndex(x=>x.Key==j.Key);
                    if (n<0 && line.Queue.Count<64) line.Queue.Add(j);
                    else if (n>=0 && line.Queue[n].Delegated) line.Queue[n]=line.Queue[n] with {Enabled=true};
                }
            }
        }
    }

    private IEnumerable<long> Sources(EnterpriseState e,long owner,EnterpriseMandate policy,string item)
    {
        if (_importPickups.TryGetValue(owner,out var terminal)) yield return terminal.Value;
        foreach (var c in _counters.Values.Where(c=>c.Buyer==owner)) yield return c.Inventory;
        if (!policy.Own) yield break;
        foreach (var m in _equipment.Values.Where(m=>m.Owner==owner && m.Motion==null)) yield return m.Storage;
        foreach (var b in _buildings.Values.Where(b=>b.Owner==owner && !DemolitionInventory(b.Input)))
        {
            if (policy.Planned && b.Type.Kind==BuildingKind.Production && b.Input!=e.Input &&
                !PreparingDevelopment(b.Id)) yield return b.Input;
            if (b.Type.Kind==BuildingKind.Warehouse) yield return b.Input;
            if (b.Output is {} output && (output!=e.Output || Parts.Contains(item) ||
                ContinuousSupply?.ReuseOutput==true && policy.Supply && ProductionUses(e,item)))
                yield return output;
        }
    }

    private long Spare(EnterpriseState receiver, EnterpriseMandate p, Inventory source, string item)
    {
        long free=source.Free(item);
        // Свой выход после смены рецепта — обычный источник. Бронь уже
        // вычтена в Free. Сохраняем также остаток владельца и обещанный
        // по договорам товар, ещё не упакованный для доставки.
        if (free>0 && source.Id==receiver.Output && ContinuousSupply?.ReuseOutput==true)
        {
            long owed=_deliveryContracts.Where(c=>c.Supplier.Value==receiver.Definition.OwnerId &&
                c.ClosedTick==null && c.ItemId==item).Sum(c=>c.UnprovidedQuantity);
            return Math.Max(0, free-p.Keep-owed);
        }
        if (!p.Planned || free==0) return free;
        var donor=_enterprises.Values.FirstOrDefault(x=>x.Input==source.Id);
        if (donor==null || donor==receiver) return free;
        if (PreparingDevelopment(donor.Definition.Id)) return 0;
        long keep=UnitsFor(donor.Definition.Id).Where(x=>x.Enabled).Sum(x=>
            x.Recipe.Ingredients.Where(i=>i.ItemId==item).Sum(i=>i.Quantity));
        if (Parts.Contains(item))
        {
            // Соседний делегат не должен тут же вывезти заказанный запас обратно.
            long batch=ContinuousSupply?.MaintenanceBatch??0;
            if (ContinuousSupply?.AdaptiveMaintenance==true && donor.Delegation is {} work)
                batch=MaintenanceOutlook(donor,item,work.Policy).Units;
            bool protectedStock=batch>0 && donor.Delegation?.Policy is {Paused:false,Maintenance:true} &&
                ServiceUnits(Array.IndexOf(Parts,item),_buildings[donor.Definition.Id].Level)>0;
            keep+=protectedStock ? batch : 1;
        }
        return Math.Max(0,free-keep);
    }

    private long PurchaseLimit(EnterpriseState e, ActorState owner, string item, bool series)
    {
        var input=_economy.Inventories[e.Input];
        var output=_economy.Inventories[e.Output];
        // Не складываем прогнозируемый выпуск и запас материалов. Оплачиваем
        // короткую серию за вычетом уже находящихся в цехе и в пути.
        // У серии порог заказа остаётся прежним. Допускаем более редкий
        // подвоз, только пока выход и витрины не покрывают этот горизонт.
        long target=0;
        foreach (var u in UnitsFor(e.Definition.Id).Where(u=>u.Enabled && u.Recipe.Uses(item)))
        {
            var r=u.Recipe;
            long batch=r.OutputQuantity;
            if ((u.Group.PendingWage??u.Group.Wage)<=0 || u.Reason is "NoOutputSpace" or "NoMoney" ||
                output.Capacity-output.Occupied(_items)-output.Incoming<batch*_items[r.OutputItem].UnitVolume) continue;
            long unsold=output.Free(r.OutputItem);
            foreach (var b in _buildings.Values)
                if (b.Owner==owner.Id && b.Type.Kind==BuildingKind.Shop)
                    unsold+=_economy.Inventories[b.Input].Free(r.OutputItem);
            long cycle=EconomyRules.Workshops!.BatchTicks(r,u.Definition.Level,u.Completed);
            long limit=Math.Clamp(1+Living!.ReviewTicks*2/cycle,2,6);
            if (series)
            {
                long horizon=Math.Clamp(2L*Living.StrategyTicks+Living.ReviewTicks,100,500);
                limit=Math.Clamp(1+horizon/cycle,1,12);
                long room=(output.Capacity-output.Occupied(_items)-output.Incoming)/_items[r.OutputItem].UnitVolume;
                limit=Math.Min(limit,room/batch);
            }
            target+=Math.Max(0,limit-unsold/batch)*r.Ingredients.Single(i=>i.ItemId==item).Quantity;
        }
        if (!ProductionUses(e,item) && Parts.Contains(item)) return series ? long.MaxValue : 1;
        return target-input.Free(item)-IncomingIngredient(e.Input,item);
    }

    private long DelegatedDeficit(EnterpriseState e,string item,EnterpriseMandate policy,LivingRules rules)
    {
        if (policy.Supply && ProductionUses(e,item))
        {
            if (ForecastSupply)
            {
                var plan=EstimateSupply(e,item,0,rules.ReviewTicks*2,ContinuousSupply!,mandate:policy);
                return plan.Reorder ? plan.Deficit : 0;
            }
            int target=policy.Stock switch { StockMode.Minimal=>1, StockMode.Extended=>6, StockMode.Series=>12, _=>0 };
            var estimate=EstimateSupply(e,item,target,rules.ReviewTicks*2,ContinuousSupply!);
            return estimate.Reorder ? estimate.Deficit : 0;
        }
        int index=Array.IndexOf(Parts,item);
        if (!policy.Maintenance || index<0 || !_service.TryGetValue((false,e.Definition.Id),out var service) ||
            ServiceUnits(index,_buildings[e.Definition.Id].Level)==0) return 0;
        var input=_economy.Inventories[e.Input];
        long period=Denominator(service,EconomyRules.Industry!);
        long missing=1+service.Meter[index]/period-
            _economy.Inventories[service.Bay].Free(item)-input.Free(item)-IncomingIngredient(e.Input,item);
        // До первого расхода достаточно одной детали. Затем довозим до
        // заданного остатка лишь когда осталось не более одной замены.
        // Долг оплачивается теми же закупками, место и бюджет проверяются ниже.
        if (ContinuousSupply is {MaintenanceBatch:>0} settings && missing>=0 &&
            (service.Used[index]>0 || service.Meter[index]>=period))
            missing+=settings.MaintenanceBatch-1;
        // Адаптивная партия меняет размер нужного рейса, но не вызывает
        // новый, когда на месте и в пути уже есть следующая замена.
        if (missing>0 && ContinuousSupply?.AdaptiveMaintenance==true)
            missing+=MaintenanceOutlook(e,item,policy).Units-1;
        // В P4 делегат покрывает долг и одну следующую замену. Скорость
        // последнего рабочего тика не переносится на весь горизонт ремонта.
        if (ContinuousSupply?.ForecastOrders!=true && (ForecastSupply || policy.Stock==StockMode.Series && missing>0))
        {
            long rate=service.Load*(long)ServiceUnits(index,_buildings[e.Definition.Id].Level);
            long horizon=Math.Clamp(2L*rules.StrategyTicks+rules.ReviewTicks,100,500);
            long future=(service.Meter[index]%period+rate*horizon)/period;
            if (ForecastSupply && missing+(service.Meter[index]%period+rate*2*rules.ReviewTicks)/period<=0)
                return 0;
            missing+=ForecastSupply ? future : Math.Min(11,future);
        }
        long space=ProductionInputRoom(e.Input,item,input.Capacity-input.Occupied(_items)-input.Incoming);
        return Math.Max(0,Math.Min(missing,space/_items[item].UnitVolume));
    }

    // Повторная проверка в момент выдачи. Второй работник уже видит резерв первого.
    private long DelegatedQuantity(LogisticsState line,LogisticsJobView job,Inventory source,Inventory destination,long available)
    {
        var e=_enterprises[line.Enterprise];
        if (e.Delegation?.Policy is not {Paused:false} p || DemolitionInventory(destination.Id) ||
            PreparingDevelopment(line.Enterprise) || DemolitionInventory(source.Id)) throw new RuleViolation("UserPaused");
        if (destination.Id==e.Input)
            return Math.Min(Math.Min(available,Spare(e,p,source,job.ItemId)),DelegatedDeficit(e,job.ItemId,p,Living!));
        var shop=_buildings.Values.FirstOrDefault(b=>b.Input==destination.Id && b.Owner==line.Owner);
        if (shop==null || !p.RefillShop || !_shelves.TryGetValue((shop.Id,job.ItemId),out var s) || !s.Open)
            throw new RuleViolation("UserPaused");
        long target=s.Target?.Units ?? destination.Capacity/Math.Max(1,_shelves.Values.Count(x=>x.Shop==shop.Id && x.Open))/_items[job.ItemId].UnitVolume;
        long stock=destination.Free(job.ItemId)+IncomingIngredient(destination.Id,job.ItemId);
        if (stock>(s.Target?.ReorderAt??target/2)) throw new RuleViolation("SupplyCovered");
        return Math.Min(available,Math.Min(target-stock,source.Free(job.ItemId)-Math.Max(p.Keep,s.Target?.Keep??0)));
    }

    private (long Pickup,long Cost)? DelegatePurchase(ActorState owner,EnterpriseState e,DelegatedWork work,
        string item,long quantity,long funds, LogisticsState[] lines)
    {
        var policy=work.Policy;
        var ask=Content!.Imports.FirstOrDefault(i=>i.ItemId==item);
        long price=ask==null ? long.MaxValue : ImportPrice(ask,Tick);
        long ceiling=Math.Min(policy.CeilingMinor,ask==null ? policy.CeilingMinor : price*Living!.BufferPercent/100);
        long interval=quantity>1 ? MaintenanceOutlook(e,item,policy).Interval : 0;
        (decimal Price,long Count) Quote(long unit,long available,Cell from,long minimum)
        {
            if (!policy.Planned)
                return (unit+2m*Manhattan(from,e.Definition.Position)*Logistics.WageMinor/Math.Max(1,Math.Min(available,quantity)),Math.Min(available,quantity));
            decimal bestCost=decimal.MaxValue;
            long count=0;
            foreach (var line in lines.Where(l=>l.InboundEnabled && l.Queue.Count<64))
            {
                long n=Math.Min(Math.Min(quantity,available),Math.Min(funds/unit,line.CargoCapacity/_items[item].UnitVolume));
                if (n<=0) continue;
                try
                {
                    var home=_economy.Inventories[line.Source].Position;
                    var dest=_economy.Inventories[e.Input].Position;
                    // Три плеча сравниваются в одном расчёте без изменения прав и дорог.
                    var routes=UsesAcceleratedMovement && Roads!=null && line.VehicleId!=0
                        ? ValidatedRoutes(line.VehicleId) : null;
                    long Leg(Cell a, Cell b) => FreightTravelTicks(line,line.VehicleId==0 ?
                        _map.FindPath(a,b):ServicePath(a,b,line.VehicleId,verified:routes),routes);
                    long road=Leg(home,from)+Leg(from,dest)+Leg(dest,home);
                    if (interval>0)
                    {
                        var option=MaintenanceQuote(unit,n,minimum,funds,interval,road,_items[item].UnitVolume,
                            MinimumFreightHandling(line),checked(line.CrewCapacity*(line.Group.PendingWage??line.Group.Wage)),
                            WageFactor);
                        if (option.Price<bestCost) (bestCost,count)=option;
                        continue;
                    }
                    if (PlansSeries(policy))
                    {
                        // Резервируем плату за оба плеча до выбора числа единиц.
                        long maximum=CrewBudget(checked(line.CrewCapacity*(line.Group.PendingWage??line.Group.Wage)*
                            (road+2*(1+(n*_items[item].UnitVolume-1)/MinimumFreightHandling(line)))));
                        n=Math.Min(n,(funds-maximum)/unit);
                        if (n<=0) continue;
                    }
                    long duration=road+
                        2*(1+(n*_items[item].UnitVolume-1)/MinimumFreightHandling(line));
                    long fare=CrewBudget(checked(line.CrewCapacity*(line.Group.PendingWage??line.Group.Wage)*duration));
                    if (fare+n*unit<=funds && unit+(decimal)fare/n<bestCost)
                    {
                        bestCost=unit+(decimal)fare/n;
                        count=n;
                    }
                }
                catch (RuleViolation) { /* Другой собственный перевозчик может иметь доступ. */ }
            }
            return (bestCost,count);
        }
        // Каждый вариант оценивается по одной и той же доступной машине, партии и зарплате.
        var quotes=new Dictionary<(long Price,long Available,Cell From,long Minimum),(decimal Price,long Count)>();
        (decimal Price,long Count) Price(long unit,long available,Cell from,long minimum=1)
        {
            var key=(unit,available,from,minimum);
            if (!quotes.TryGetValue(key,out var result)) quotes[key]=result=Quote(unit,available,from,minimum);
            return result;
        }
        decimal Delivered(long unit,long available,Cell from,long minimum=1) => Price(unit,available,from,minimum).Price;
        long Load(long units,long unit,Cell from,long minimum=1) => policy.Planned ? Price(unit,units,from,minimum).Count : units;
        var best=policy.Local ? _shelves.Values.Where(s=>s.Open && s.Item==item && s.Price<=ceiling)
            .Select(s=>ListingFor(s,owner.Id)).Where(x=>x.CanOrder>0 && Delivered(x.Shelf.Price,x.CanOrder,x.Position)<decimal.MaxValue && (policy.Supplier==0 || x.Seller==policy.Supplier))
            .OrderBy(x=>Delivered(x.Shelf.Price,x.CanOrder,x.Position))
            .ThenBy(x=>x.Shelf.Shop).FirstOrDefault() : null;
        decimal imported=policy.Capital && ask!=null && price<=ceiling && _imports[item].Remaining>0 ?
            Delivered(price,_imports[item].Remaining,ImportTerminal) : decimal.MaxValue;
        decimal local=best==null ? decimal.MaxValue : Delivered(best.Shelf.Price,best.CanOrder,best.Position);
        if (policy.Contracts && policy.Local)
        {
            var deal=_wholesale.Values.Where(w=>w.Item==item && w.Seller!=owner.Id &&
                    (w.Buyer==owner.Id || w.Buyer==0) && w.Price<=ceiling &&
                    (policy.Supplier==0 || policy.Supplier==w.Seller))
                .Select(w=>(Order:w,Qty:Load(Math.Min(AvailableLot(w),Math.Min(quantity,funds/w.Price)),w.Price,w.Position,
                    interval>0 ? Math.Min(w.Minimum,w.Remaining) : 1)))
                .Where(x=>x.Qty>0 && x.Qty>=Math.Min(x.Order.Minimum,x.Order.Remaining) &&
                    Delivered(x.Order.Price,x.Qty,x.Order.Position,interval>0 ? x.Qty : 1)<=Math.Min(local,imported))
                .OrderBy(x=>Delivered(x.Order.Price,x.Qty,x.Order.Position,interval>0 ? x.Qty : 1)).ThenBy(x=>x.Order.Id).FirstOrDefault();
            if (deal.Order is {} order)
                return (PayAndHold(order,owner.Id,deal.Qty,work.Command),deal.Qty*order.Price);
        }
        if (best!=null && local<=imported)
        {
            long q=Load(Math.Min(Math.Min(quantity,best.CanOrder),funds/best.Shelf.Price),best.Shelf.Price,best.Position);
            if (q<=0) throw new RuleViolation("NoMoney");
            BuyGoods(owner,new(ActionKind.BuyGoods,Building:new(best.Shelf.Shop),ItemId:item,Quantity:q,
                UnitPriceMinor:best.Shelf.Price),null);
            return (_counters.Values.Single(c=>c.Buyer==owner.Id && c.Shop==best.Shelf.Shop).Inventory,q*best.Shelf.Price);
        }
        if (!policy.Capital || price>ceiling || ask==null) return null;
        long count=Load(Math.Min(Math.Min(quantity,_imports[item].Remaining),funds/price),price,ImportTerminal);
        if (count<=0) return null;
        PurchaseImport(owner,new(ActionKind.BuyImport,ItemId:item,Quantity:count,MaximumPriceMinor:ceiling),work.Command);
        return (_importPickups[owner.Id].Value,count*price);
    }
}
