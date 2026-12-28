using Simulation.Core;

namespace Agents.Algorithmic;

internal sealed record SitePlan(ResourceSiteView Site,long Purchase,long Walk,long Drive);

internal static class Resources
{
    // Покупка не меняет исходный снимок. Допускаем только право, которое даст эта сделка.
    internal static SitePlan? Access(ControllerObservation o,ResourceSiteView site,Cell source,VehicleModel model,long vehicle)
    {
        bool own=site.Owner==o.Participant.Id;
        if (!own && !ResourceRightsRules.Purchasable(ResourceRightsRules.Applies(o.Economics?.ResourceRights),
                site.Public,site.Owner?.Value,site.Tenant?.Value)) return null;
        long? walk=own ? 0 : MovementTiming.TryPersonalTicks(o,o.Participant.Position,site.Position);
        if (walk==null) return null;
        var future=own ? o : o with { Resources=[..o.Resources.Select(r=>r.Position==site.Position ?
            r with {Owner=o.Participant.Id} : r)] };
        long? drive=MovementTiming.TryFreightTicks(future,source,site.Position,model,vehicle);
        return drive==null ? null : new(site,own ? 0 : site.PurchasePriceMinor,walk.Value,drive.Value);
    }

    // Рост до запуска ограничен ёмкостью. После запуска считаются только календарные
    // пополнения, из которых ещё успевает завершиться полный цикл.
    internal static long Yield(ResourceSiteView site,long now,long preparation,long horizon,long quantity,long cycle)
    {
        if (cycle<=0 || quantity<=0 || preparation<0 || horizon-preparation<cycle || site.Capacity<quantity) return 0;
        long start=now+preparation, last=now+horizon-cycle;
        long pulses=start/site.RegenerationTicks-now/site.RegenerationTicks;
        long stock=Math.Max(0,Math.Min(site.Capacity,site.Stock+pulses*site.RegenerationQuantity)-site.Reserved);
        long active=last/site.RegenerationTicks-start/site.RegenerationTicks;
        long units=stock+active*Math.Min(site.RegenerationQuantity,site.Capacity);
        long cycles=Math.Min((horizon-preparation)/cycle,units/quantity);
        if (stock<quantity)
        {
            if (site.RegenerationQuantity==0) return 0;
            long pulsesNeeded=(quantity-stock+site.RegenerationQuantity-1)/site.RegenerationQuantity;
            long first=(start/site.RegenerationTicks+pulsesNeeded)*site.RegenerationTicks;
            cycles=Math.Min(cycles,Math.Max(0,(now+horizon-first)/cycle));
        }
        return cycles*quantity;
    }

    internal static SitePlan? Best(Business b,Line l,string item,VehicleModel model,EquipmentView? owned)
    {
        var o=b.O;
        var type=o.EquipmentTypes.First(t=>t.Id==model.EquipmentTypeId);
        var level=type.Levels.First(x=>x.Level==model.EquipmentLevel).ForResource(item);
        // Сравниваем доступный за окно объём на единицу времени подвоза.
        long Service(ResourceSiteView r)
        {
            long distance=AlgorithmicController.Distance(o.Map,l.Input.Position,r.Position);
            if (distance<0 || r.Stock<=r.Reserved && r.RegenerationTicks>1200) return 0;
            long units=Yield(r,b.Tick,0,1200,level.CycleQuantity,level.CycleTicks);
            long loads=1200*Math.Max(1,b.Bag.Capacity/b.Volume(item))/Math.Max(1,2*distance+10);
            return Math.Min(units,loads)*100/(10+distance);
        }
        var site=o.Resources.Where(r=>r.ItemId==item && !b.Memory.Avoid(Options.PathKey(r.Position),b.Tick) &&
            !b.Memory.Avoid("deploy:"+Options.PathKey(r.Position),b.Tick) &&
            !o.Equipment.Any(m=>m.Deployed==true && m.Position==r.Position) &&
            (r.Owner==o.Participant.Id || r.PurchasePriceMinor<=b.Cash-b.Reserve &&
                ResourceRightsRules.Purchasable(ResourceRightsRules.Applies(o.Economics?.ResourceRights),r.Public,r.Owner?.Value,r.Tenant?.Value)))
            .Where(r=>Service(r)>0)
            .OrderByDescending(r=>r.Owner==o.Participant.Id).ThenByDescending(Service)
            .ThenBy(r=>AlgorithmicController.Distance(o.Map,l.Input.Position,r.Position)).Take(b.Depth);
        foreach (var r in site)
        {
            if (Access(o,r,owned?.Position ?? o.Fleet!.Dealer,model,owned?.Id.Value ?? 0) is {} plan) return plan;
            b.Memory.Reject(Options.PathKey(r.Position),"Unreachable",b.Tick,b.Settings.BlockedRetryTicks);
        }
        return null;
    }
}

internal static class Strategy
{
    internal static void Review(Business b)
    {
        var m=b.Memory;
        m.Reviews++;
        m.Plants=b.O.Enterprises.Length;
        m.Assess(b.O);
        bool stuck=b.Lines.Any(l=>l.Stalled>=b.CrisisTicks);
        m.Strategy=b.Lines.Length==0 ? "Start" : stuck ? "Recover" : b.Cash<b.Reserve ? "Liquidity" : "Operate";
        m.StrategyAt=b.Tick+(stuck ? 60 : 180);
        var ongoing=m.Proposals.Where(p=>p.Goal=="ExpandEnterprise" &&
            b.O.Development?.Preparing.Contains(p.Plant)==true).ToArray();
        m.Proposals.Clear();
        if (b.Lines.Length==0) return;
        m.Review="SaveForWorkingCapital";
        foreach (var l in b.Lines.GroupBy(l=>l.Id).Select(g=>g.MaxBy(l=>l.Margin)!))
        {
            if (m.Proposals.Count>26) break;
            var prior=ongoing.FirstOrDefault(p=>p.Plant==l.Id);
            if (prior!=null && b.Cash>=b.Reserve+prior.Cost && l.Stalled<6*b.CrisisTicks &&
                (l.Buyers>l.Held || l.Paid>0) && !l.Full)
            {
                m.Proposals.Add(prior);
                m.Review="Expansion:Preparing";
            }
            else Evaluate(b,l);
        }
        if (b.Industry is {} growth)
        {
            // Отдельно оцениваем открытие ассортимента и дублирование линии.
            m.Proposals.RemoveAll(p=>p.Goal=="ExpandEnterprise");
            if (b.Portfolio?.ReviewRetail==true) ShopDevelopment.Review(b);
            b.Portfolio?.Review(b);
            growth.Review(b);
        }
        // Один и тот же поток нельзя приписать двум покупкам. На площадку
        // оставляем лучшую смету после покупки и расходов на рейсы.
        if (b.Balanced || b.Stable)
        {
            var winners=m.Proposals.Where(p=>p.Goal=="BuyTruck").GroupBy(p=>p.Plant)
                .Select(g=>g.OrderByDescending(p=>p.Benefit-p.Cost).ThenBy(p=>p.Cost).First()).ToHashSet();
            m.Proposals.RemoveAll(p=>p.Goal=="BuyTruck" && !winners.Contains(p));
        }
        if (m.Proposals.Count>0 && m.Strategy=="Operate") m.Strategy="Invest";
    }

    private static void Evaluate(Business b,Line l)
    {
        var o=b.O;
        var m=b.Memory;
        var r=l.Recipe;
        var building=o.Buildings.FirstOrDefault(x=>x.Id.Value==l.Id);
        if (building==null || o.Development==null || o.Development.Projects.Any(p=>p.BuildingId==l.Id)) return;
        var type=o.BuildingTypes.First(t=>t.Id==building.TypeId);
        long horizon=o.Economics?.EnterpriseSupply?.InvestmentHorizonTicks ?? 24000;
        long runway=Investment.WorkingCapital(b);
        long funds=b.Cash-runway;
        long lines=b.Lines.Count(x=>x.Product==l.Product);
        long paid=l.Paid/lines;
        long observed=Math.Min(Math.Max(250,b.Tick),b.Tick%250+750);
        if (m.Economy is {} ledger) observed=Math.Max(1,ledger.Exposure(b.Tick));
        long batches=paid*horizon/(observed*r.OutputQuantity);
        // Публичный остаток — одна волна. Продолжение подтверждает лишь собственный темп.
        long Demand(long units) => m.Economy==null ? units*horizon/(300*r.OutputQuantity)
            : units/r.OutputQuantity+(m.Economy.Markets.Count(x=>x.Item==l.Product && x.Offered>0 && x.Units>0 && x.Period>=b.Tick/250-3 && x.Period<b.Tick/250)>=2 ? batches : 0);
        if (b.Forecast!=null && paid>0)
        {
            var forecast=b.Outlook(l.Product);
            long volume=forecast.City*horizon/Math.Max(1,b.Forecast.Interval*b.Forecast.Settings.HorizonPeriods);
            long expected=volume*forecast.Confidence/(100*r.OutputQuantity*lines);
            // Даже устойчивый городской рынок не снимает ограничение собственной пропускной способности.
            batches=Math.Max(batches,Math.Min(2*batches,Math.Min(expected,horizon/Flow.Cycle(l))));
        }
        long margin=l.Margin;
        if (m.Trade?.Find(l.Product) is {Proven:true} paidDemand && paidDemand.Offered<m.Market!.Window)
        {
            // Реальный темп ограничивает расширение. Одиночные заявки не капитализируем.
            long confirmed=paidDemand.Units*horizon/(Math.Max(m.Market.Window,observed)*r.OutputQuantity*lines);
            batches=Math.Max(batches,Math.Min(confirmed,horizon/Flow.Cycle(l)));
        }
        if (m.Economy!=null && l.Paid>0)
        {
            long price=Math.Min(l.Price,m.Paid(l.Product,b.Tick).Minor/l.Paid);
            margin=price*r.OutputQuantity-b.Expense(r,l.Group?.WageMinor??b.Settings.BaseWageMinor,l.Plant.Level,price);
        }
        int risk=b.Settings.Difficulty==NpcDifficulty.Easy ? 35 : 20;
        if (b.Recovery==null && m.Investments.Any(p=>p.Plant==l.Id && p.Status=="BelowBaseline")) risk+=20;
        void Consider(string goal,long cost,long gain,string model="",Cell? site=null,Commission? entry=null)
        {
            if (funds<cost) { m.Review=goal+":Reserve"; return; }
            if (gain*(100-risk)<=100*cost) { m.Review=goal+":Payback"; return; }
            if (m.Proposals.Count<32) m.Proposals.Add(new(l.Id,goal,l.Product,model,site,cost,gain,horizon,risk){Entry=entry});
        }
        if (b.Forecast!=null && paid>0 && funds>0 && !b.Preparing(l) && l.Plant.Installations.IsDefaultOrEmpty &&
            type.Levels.FirstOrDefault(x=>x.Level==building.Level+1) is {} nextLevel &&
            o.Development.Rules.CanConstructLevel(type.Id,nextLevel.Level,o.Development.Experience.First(x=>x.Industry==type.Id).Total))
        {
            long cost=nextLevel.PriceMinor+nextLevel.Materials.Sum(i=>i.Quantity*(o.ProductionContent?.Rules.Imports
                .FirstOrDefault(p=>p.ItemId==i.ItemId)?.UnitPriceMinor??b.Base(i.ItemId)));
            long gain=OpportunityPolicy.Extension(b,l,type,nextLevel,horizon,funds-cost);
            if (gain>0) Consider("ExpandEnterprise",cost,gain);
        }
        // Подготовка расширения сама по себе не доказывает его выгоду.
        // Снова проверяем сбыт и снабжение даже после остановки мастерских.
        bool haulPressure=m.Enterprise!=null && l.Blocker=="NoInputs" && paid>=r.OutputQuantity &&
            m.Supplies.Any(s=>s.Plant==l.Id && r.Uses(s.Item) && s.Trips>=2 && s.MeanTicks>=Flow.Cycle(l)) &&
            l.Buyers>l.Held && m.Economy!.Markets.Any(x=>x.Item==l.Product && x.Offered>0 && x.Units>0);
        if (l.Full || l.Blocker=="NoBoxes" || paid<r.OutputQuantity*2 && !haulPressure || margin<=0 || l.Buyers<=0 || l.Held>l.Buyers)
        { m.Review="DemandOrBlocker"; return; }
        if (funds<=0) return;
        if (b.Portfolio?.ReviewRetail!=true && b.Settings.TradeEnabled && o.Retail is {} market && o.Economics?.Industry is {} rules)
        foreach (var shop in o.Buildings.Where(x=>x.Kind==BuildingKind.Shop))
        {
            var next=o.BuildingTypes.First(t=>t.Id==shop.TypeId).Levels.FirstOrDefault(x=>x.Level==shop.Level+1);
            if (m.Proposals.Count>=28) break;
            if (next==null) continue;
            var shelves=market.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
            if (shelves.Length<market.Slots(shop.Level) || shelves.Any(x=>x.Shelf.Item==l.Product)) continue;
            long ask=b.Base(l.Product)*b.Settings.SellPriceBasisPoints/10000;
            long demand=market.Demand.Where(d=>d.Buyer!=b.Actor && d.Item==l.Product && d.Ceiling>=ask).Sum(d=>d.Funded)
                +(market.Residents.IsDefault ? 0 : market.Residents.Where(x=>x.ItemId==l.Product && x.UnitPriceMinor>=ask).Sum(x=>x.Quantity));
            // Одна подтверждённая волна спроса. Прирост ограничен фактическим оборотом точки.
            long sales=Math.Min(demand,Business.Free(l.Output,l.Product));
            long cost=next.PriceMinor+next.Materials.Sum(i=>i.Quantity*(o.ProductionContent?.Rules.Imports
                .FirstOrDefault(p=>p.ItemId==i.ItemId)?.UnitPriceMinor ?? b.Base(i.ItemId)));
            long shopBenefit=Math.Min(sales*Math.Max(0,ask-l.BatchCost/r.OutputQuantity),
                shelves.Sum(x=>x.Revenue)*rules.ShopPaybackTicks/Math.Max(b.Tick,1));
            if (shopBenefit*(100-risk)>100*cost && funds>=cost)
                m.Proposals.Add(new(l.Id,"UpgradeShop",l.Product,"",shop.Position,cost,shopBenefit,rules.ShopPaybackTicks,risk));
            else m.Review="UpgradeShop:DemandOrPayback";
        }

        if (b.Plan!=null && m.Proposals.Count<32 &&
            Circuit.FleetProject(b,l,funds,horizon,batches,margin) is {} carrier)
            m.Proposals.Add(carrier);
        if (b.Settings.LogisticsEnabled && o.Fleet is {} fleet && o.Economics?.EnterpriseSupply?.Mechanization==true &&
            fleet.OwnRequests.IsEmpty && fleet.CatalogWaits.IsDefaultOrEmpty)
        {
            // Не подменяем снабжение регулярными поездками к общему терминалу.
            // Продажи остаются задачей владельца, пока вывоз не стал ограничением.
            foreach (var part in r.Ingredients)
            {
                var t=o.EquipmentTypes.FirstOrDefault(t=>t.Accepts(part.ItemId));
                if (t==null) continue;
                var model=fleet.Models.FirstOrDefault(v=>v.EquipmentTypeId==t.Id && v.EquipmentLevel==1);
                var machine=o.Equipment.FirstOrDefault(v=>v.TypeId==t.Id);
                if (machine==null && model!=null && model.PriceMinor<=funds &&
                    Resources.Best(b,l,part.ItemId,model,null) is {} access)
                {
                    var level=t.Levels.First(x=>x.Level==1).ForResource(part.ItemId);
                    long setup=access.Walk+access.Drive+b.Travel(access.Site.Position,fleet.Dealer)+
                        (fleet.Stock.Any(x=>x.ModelId==model.Id)?5:Math.Max(0,fleet.NextSupplyTick-b.Tick))+o.Economics.Labor.StepTicks;
                    if (b.Recovery!=null)
                    {
                        if (level.MinimumCrew>o.Population || level.StorageCapacity<level.CycleQuantity ||
                            !r.Ingredients.Where(i=>i.ItemId!=part.ItemId).All(i=>Flow.CanObtain(b,i.ItemId))) continue;
                        if (o.Unemployed<level.MinimumCrew) setup+=o.Economics.Labor.StepTicks;
                    }
                    long yield=Resources.Yield(access.Site,b.Tick,setup,horizon,level.CycleQuantity,level.CycleTicks);
                    long cart=Math.Max(1,b.Bag.Capacity/b.Volume(part.ItemId));
                    long transit=2*b.Travel(l.Input.Position,access.Site.Position)+2*Flow.Handling(b,cart*b.Volume(part.ItemId));
                    long sale=o.ProductionContent is {} port ? 2*b.Travel(l.Output.Position,port.Terminal)+o.Map.TradeWindowTicks : 0;
                    long haul=Flow.Ceil(transit*part.Quantity,cart);
                    long sell=Flow.Ceil(sale*r.OutputQuantity*b.Volume(l.Product),b.Bag.Capacity);
                    long freed=part.Quantity*o.Map.HarvestTicksPerUnit;
                    long attainable=Math.Min(yield/part.Quantity,(horizon-setup)/Math.Max(r.FullStaffTicks,haul+sell));
                    long demand=Demand(Math.Max(0,l.Buyers-l.Held));
                    long useful=Math.Max(0,Math.Min(attainable,batches+demand));
                    long wages=Flow.Ceil(level.CycleTicks*level.CrewCapacity*level.WageMinor*part.Quantity,level.CycleQuantity);
                    long upkeep=o.Economics.Industry is {MachineTicks:>0} industry ?
                        Flow.Ceil((b.Base("lubricant")+b.Base("spare"))*level.CycleTicks*part.Quantity*industry.MineUse,
                            level.CycleQuantity*industry.MachineTicks*100L) : 0;
                    // Освободившееся время ценно лишь при наличии покупателей.
                    long growth=Math.Min(demand,useful*freed/Math.Max(r.FullStaffTicks,haul+sell+freed));
                    long gain=growth*margin-useful*(wages+upkeep);
                    // Если первым ограничением станет запас, проверяем ещё один
                    // доступный участок с учётом покупки и времени переезда.
                    if (useful>0 && useful==yield/part.Quantity && useful<batches+demand)
                    {
                        var reserve=o.Resources.Where(x=>x.ItemId==part.ItemId && x.Position!=access.Site.Position &&
                            x.Stock-x.Reserved>=part.Quantity &&
                            (x.Owner==o.Participant.Id || ResourceRightsRules.Purchasable(ResourceRightsRules.Applies(o.Economics.ResourceRights),
                                x.Public,x.Owner?.Value,x.Tenant?.Value)))
                            .MinBy(x=>AlgorithmicController.Distance(o.Map,access.Site.Position,x.Position));
                        if (reserve!=null)
                        {
                            long left=horizon-setup-useful*(haul+sell)-2*b.Travel(access.Site.Position,reserve.Position);
                            long extraUnits=Math.Min(Math.Max(0,left/Math.Max(r.FullStaffTicks,haul+sell)),
                                Math.Min((reserve.Stock-reserve.Reserved)/part.Quantity,batches+demand-useful));
                            long price=reserve.Owner==o.Participant.Id?0:reserve.PurchasePriceMinor;
                            gain+=Math.Max(0,extraUnits*freed*margin/Math.Max(r.FullStaffTicks,haul+sell+freed)
                                -extraUnits*(wages+upkeep)-price);
                        }
                    }
                    Consider("BuyMachine",model.PriceMinor+access.Purchase,gain,model.Id,access.Site.Position,
                        b.Recovery==null?null:new(setup,access.Walk+access.Drive+b.Travel(access.Site.Position,fleet.Dealer)+
                            b.Settings.DecisionIntervalTicks,setup+level.CycleTicks,
                            Math.Max(0,useful-growth),growth,useful*(wages+upkeep)));
                }
                if (machine is not { Deployed:true } || o.Economics.Industry?.Automation!=true ||
                    o.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id && (b.Living==null || x.VehicleId>0)) ||
                    fleet.Vehicles.Any(v=>v.Model.EquipmentTypeId==null && !v.Model.MaterialsOnly && v.Logistics.Value==0)) continue;
                var source=o.Resources.FirstOrDefault(x=>x.Position==machine.Position && x.ItemId==part.ItemId);
                if (source==null) continue;
                var spec=t.Levels.First(x=>x.Level==machine.Level).ForResource(part.ItemId);
                long available=Resources.Yield(source,b.Tick,0,horizon,spec.CycleQuantity,spec.CycleTicks)+
                    Business.Free(b.Store(machine.StorageId),part.ItemId);
                long volume=part.Quantity*b.Volume(part.ItemId);
                long manualTime=2*b.Travel(l.Input.Position,machine.Position)+2*Flow.Handling(b,b.Bag.Capacity);
                long manualPerBatch=Flow.Ceil(manualTime*volume,b.Bag.Capacity);
                long saleTime=o.ProductionContent is {} terminal ?
                    Flow.Ceil((2*b.Travel(l.Output.Position,terminal.Terminal)+o.Map.TradeWindowTicks)*
                        r.OutputQuantity*b.Volume(l.Product),b.Bag.Capacity) : 0;
                long marketBatches=Math.Min(available/part.Quantity,batches+Demand(Math.Max(0,l.Buyers-l.Held)));
                // Время по факту содержит погрузку, очереди, подход и обход.
                var history=m.Supplies.FirstOrDefault(x=>x.Item==part.ItemId && x.Plant==l.Id);
                if (history is {Trips:>0})
                    manualPerBatch=Math.Max(manualPerBatch,Flow.Ceil(history.MeanTicks*volume,b.Bag.Capacity));
                long current=Math.Min(batches,Math.Min(marketBatches,horizon/Math.Max(r.FullStaffTicks,manualPerBatch+saleTime)));
                // При дефиците основной площадки владелец может дополнить
                // машину ручной добычей. Не приписываем этот объём автомату.
                long manualExtra=Math.Min(Math.Max(0,batches-current+Math.Max(0,l.Buyers-l.Held)/r.OutputQuantity),
                    current*manualPerBatch/Math.Max(1,manualPerBatch+part.Quantity*o.Map.HarvestTicksPerUnit+saleTime));
                foreach (var truck in fleet.Models.Where(v=>v.EquipmentTypeId==null && !v.MaterialsOnly && v.PriceMinor<=funds)
                             .OrderBy(v=>v.PriceMinor).Take(b.Depth))
                {
                    if (Freight.Quote(b,machine.Position,l.Input.Position,truck) is not {} leg) continue;
                    long cap=Math.Min(truck.CapacityVolume,Math.Min(spec.StorageCapacity,l.Input.Capacity));
                    if (b.Balanced || b.Stable) cap=cap/b.Volume(part.ItemId)*b.Volume(part.ItemId);
                    if (cap<=0) continue;
                    long trip=2*(leg.Ticks+Flow.Ceil(cap,fleet.LoadingRate(truck,0)));
                    long possible=Math.Min(marketBatches,Math.Min(horizon/Math.Max(r.FullStaffTicks,saleTime),horizon*cap/(volume*Math.Max(1,trip))));
                    long trips=Flow.Ceil(possible*volume,cap);
                    long operating=trips*((b.Plan==null?trip*o.LogisticsRules.WageMinor:
                        Economics.TransportPay(b,o.LogisticsRules.WageMinor,1,trip))+2*(leg.RoadMinor+leg.WearMinor));
                    long extraMargin=margin-Flow.Ceil(spec.CycleTicks*spec.CrewCapacity*spec.WageMinor*part.Quantity,spec.CycleQuantity);
                    long freed=Math.Min(horizon,current*manualPerBatch);
                    long increment=Math.Min(possible-current,freed/Math.Max(r.FullStaffTicks,saleTime));
                    long additional=Math.Min(manualExtra,Math.Max(0,freed-increment*Math.Max(r.FullStaffTicks,saleTime))/
                        Math.Max(1,manualPerBatch+part.Quantity*o.Map.HarvestTicksPerUnit+saleTime));
                    long gain=increment*extraMargin+additional*margin-operating;
                    long order=fleet.Stock.Any(x=>x.ModelId==truck.Id) ?
                        b.Settings.DecisionIntervalTicks : Math.Max(0,fleet.NextSupplyTick-b.Tick);
                    long ready=order+o.Economics.Labor.StepTicks+2*b.Settings.DecisionIntervalTicks;
                    Consider("BuyTruck",truck.PriceMinor,gain,truck.Id,machine.Position,
                        b.Recovery==null?null:new(ready,3*b.Settings.DecisionIntervalTicks,ready+trip,
                            current,increment+additional,operating));
                }
            }
        }

        long capacity=horizon/Math.Max(1,r.FullStaffTicks);
        bool slot=l.Plant.Workshops.Length+l.Plant.Installations.Length<type.Levels.First(x=>x.Level==building.Level).WorkshopSlots;
        if (!slot && !o.Development.Rules.CanConstructLevel(type.Id,building.Level+1,
            o.Development.Experience.First(x=>x.Industry==type.Id).Total))
        { m.Review="Expansion:Experience"; return; }
        if (haulPressure && paid<r.OutputQuantity*2) return;
        if (b.Plan!=null && !b.Plan.CanReplicate(b,l))
        { m.Review="Expansion:IdleCapacity"; return; }
        bool supplied=r.Ingredients.All(i=>Business.Free(l.Input,i.ItemId)>=i.Quantity ||
            o.Equipment.Any(a=>a.Deployed==true && a.CompletedCycles>0 && o.Resources.Any(x=>x.Position==a.Position && x.ItemId==i.ItemId)
                && (Business.Free(b.Store(a.StorageId),i.ItemId)>=i.Quantity || a.ReasonCode=="Working")) ||
            m.Supplies.Any(h=>h.Item==i.ItemId && h.Plant==l.Id && h.Trips>=2 && b.Tick-h.Delivered<b.CrisisTicks));
        if (!supplied || o.Unemployed<r.MinimumStaff || l.Buyers<=l.Held+r.OutputQuantity)
        { m.Review=!supplied?"Expansion:Supply":o.Unemployed<r.MinimumStaff?"Expansion:Labor":"Expansion:Demand"; return; }
        // При подвозе крупными партиями ограничение проявляется во время
        // разгрузки. Учитываем и подтверждённый запас, и оборот за окно.
        long covered=r.Ingredients.Min(i=>Business.Free(l.Input,i.ItemId)/i.Quantity);
        long extra=Math.Min(Math.Min(capacity/2,batches/2),Demand(l.Buyers-l.Held));
        extra=Math.Min(extra,Math.Max(0,batches*2-capacity/2)+covered*horizon/observed);
        long Ingredient(MaterialCost part)
        {
            var machine=o.Equipment.FirstOrDefault(x=>x.Deployed==true && x.CompletedCycles>0 &&
                o.Resources.Any(site=>site.Position==x.Position && site.ItemId==part.ItemId));
            if (machine==null) return part.Quantity*b.Base(part.ItemId);
            var spec=o.EquipmentTypes.First(t=>t.Id==machine.TypeId).Levels.First(x=>x.Level==machine.Level).ForResource(part.ItemId);
            long production=Flow.Ceil(spec.WageMinor*spec.CrewCapacity*part.Quantity*spec.CycleTicks,spec.CycleQuantity);
            long transport=Flow.Ceil(2*b.Travel(machine.Position,l.Input.Position)*b.Settings.BaseWageMinor*
                part.Quantity*b.Volume(part.ItemId),b.Bag.Capacity);
            return production+transport;
        }
        long net=l.Price*r.OutputQuantity-b.Expense(r,l.Group?.WageMinor??b.Settings.BaseWageMinor,
            building.Level+(slot?0:1),l.Price)-r.Ingredients.Sum(Ingredient);
        long materials(IEnumerable<MaterialCost> parts)=>parts.Sum(i=>i.Quantity*(o.ProductionContent?.Rules.Imports
            .FirstOrDefault(p=>p.ItemId==i.ItemId)?.UnitPriceMinor ?? b.Base(i.ItemId)));
        if (!l.Plant.Installations.IsDefaultOrEmpty || b.Preparing(l) && l.Stalled>=6*b.CrisisTicks)
        { m.Review="Expansion:ReviewOrCancel"; return; }
        if (type.WorkshopOutfit is {} outfit && l.Plant.Workshops.Length+l.Plant.Installations.Length<
            type.Levels.First(x=>x.Level==building.Level).WorkshopSlots)
            Consider("OutfitWorkshop",outfit.PriceMinor+materials(outfit.Materials),extra*net);
        else if (type.Levels.FirstOrDefault(x=>x.Level==building.Level+1) is {} upgrade && type.WorkshopOutfit is {} kit &&
            o.Development.Rules.CanConstructLevel(type.Id,upgrade.Level,o.Development.Experience.First(x=>x.Industry==type.Id).Total))
            Consider("ExpandEnterprise",upgrade.PriceMinor+materials(upgrade.Materials)+kit.PriceMinor+materials(kit.Materials),extra*net);
    }
}
