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
        m.Proposals.Clear();
        if (b.Lines.Length==0) return;
        m.Review="SaveForWorkingCapital";
        foreach (var l in b.Lines.GroupBy(l=>l.Id).Select(g=>g.MaxBy(l=>l.Margin)!))
        {
            if (m.Proposals.Count>26) break;
            Evaluate(b,l);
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
        long runway=b.Reserve+2*b.Lines.Sum(x=>x.BatchCost);
        long funds=b.Cash-runway;
        long lines=b.Lines.Count(x=>x.Product==l.Product);
        long paid=l.Paid/lines;
        long observed=Math.Min(Math.Max(250,b.Tick),b.Tick%250+750);
        long batches=paid*horizon/(observed*r.OutputQuantity);
        long margin=l.Margin;
        int risk=b.Settings.Difficulty==NpcDifficulty.Easy ? 35 : 20;
        if (m.Investments.Any(p=>p.Plant==l.Id && p.Status=="BelowBaseline")) risk+=20;
        void Consider(string goal,long cost,long gain,string model="",Cell? site=null)
        {
            if (funds<cost) { m.Review=goal+":Reserve"; return; }
            if (gain*(100-risk)<=100*cost) { m.Review=goal+":Payback"; return; }
            if (m.Proposals.Count<32) m.Proposals.Add(new(l.Id,goal,l.Product,model,site,cost,gain,horizon,risk));
        }
        // Подготовка расширения сама по себе не доказывает его выгоду.
        // Снова проверяем сбыт и снабжение даже после остановки мастерских.
        if (l.Full || l.Blocker=="NoBoxes" || paid<r.OutputQuantity*2 || margin<=0 || l.Buyers<=0 || l.Held>l.Buyers)
        { m.Review="DemandOrBlocker"; return; }
        if (funds<=0) return;
        if (b.Settings.TradeEnabled && o.Retail is {} market && o.Economics?.Industry is {} rules)
        foreach (var shop in o.Buildings.Where(x=>x.Kind==BuildingKind.Shop))
        {
            var next=o.BuildingTypes.First(t=>t.Id==shop.TypeId).Levels.FirstOrDefault(x=>x.Level==shop.Level+1);
            if (m.Proposals.Count>=28) break;
            if (next==null) continue;
            var shelves=market.Offers.Where(x=>x.Shelf.Shop==shop.Id.Value).ToArray();
            if (shelves.Length<TradeRules.Slots(shop.Level) || shelves.Any(x=>x.Shelf.Item==l.Product)) continue;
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

        if (b.Settings.LogisticsEnabled && o.Fleet is {} fleet && o.Economics?.EnterpriseSupply?.Mechanization==true &&
            fleet.OwnRequests.IsEmpty && fleet.CatalogWaits.IsDefaultOrEmpty)
        {
            // При отсутствии собственного сырьевого рейса можно автоматизировать сбыт.
            if (o.Economics.Industry?.Automation==true && o.ProductionContent is {} terminal &&
                !o.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id) &&
                !fleet.Vehicles.Any(v=>v.Model.EquipmentTypeId==null && !v.Model.MaterialsOnly && v.Logistics.Value==0))
            {
                long time=b.Travel(l.Output.Position,terminal.Terminal);
                long volume=r.OutputQuantity*b.Volume(l.Product);
                long load=Math.Max(1,Math.Min(b.Bag.Capacity,volume*2));
                long availableTime=2*time*((batches*volume+load-1)/load);
                long achievable=Math.Min(batches/2,Math.Max(0,l.Buyers-l.Held)*horizon/(300*r.OutputQuantity));
                var truck=fleet.Models.Where(v=>v.EquipmentTypeId==null && !v.MaterialsOnly && v.PriceMinor<=funds)
                    .MinBy(v=>v.PriceMinor);
                if (truck!=null && time is >0 and <1000000 &&
                    MovementTiming.TryFreightTicks(o,l.Output.Position,terminal.Terminal,truck) is {} road)
                {
                    long cap=Math.Max(1,Math.Min(truck.CapacityVolume,l.Output.Capacity));
                    long trips=(batches*volume+cap-1)/cap;
                    long operating=2*trips*(road+cap/Math.Max(1,fleet.LoadingRate(truck,0)))*o.LogisticsRules.WageMinor;
                    long value=availableTime*Math.Max(b.Settings.BaseWageMinor,margin*paid/(observed*r.OutputQuantity));
                    Consider("BuyTruck",truck.PriceMinor,Math.Min(achievable*margin,value)-operating,truck.Id,terminal.Terminal);
                }
            }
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
                    long yield=Resources.Yield(access.Site,b.Tick,setup,horizon,level.CycleQuantity,level.CycleTicks);
                    long useful=Math.Min(yield/part.Quantity,batches);
                    // Стоимость часа владельца ограничена наблюдаемым сбытом.
                    long ownerRate=Math.Max(b.Settings.BaseWageMinor,margin*paid/(observed*r.OutputQuantity));
                    long freed=part.Quantity*o.Map.HarvestTicksPerUnit;
                    long saved=freed*ownerRate;
                    long wages=level.CycleTicks*level.CrewCapacity*level.WageMinor*part.Quantity/level.CycleQuantity;
                    long upkeep=o.Economics.Industry is {MachineTicks:>0} industry ?
                        (b.Base("lubricant")+b.Base("spare"))*level.CycleTicks*part.Quantity/(level.CycleQuantity*industry.MachineTicks) : 0;
                    // Высвобождённое время позволяет обслужить дополнительный спрос.
                    long growth=Math.Min((l.Buyers-l.Held)*horizon/(300*r.OutputQuantity),useful*freed/
                        Math.Max(1,r.FullStaffTicks+2*b.Travel(l.Input.Position,access.Site.Position)));
                    long gain=Math.Max(useful*Math.Min(margin,saved),growth*margin)-useful*(wages+upkeep);
                    Consider("BuyMachine",model.PriceMinor+access.Purchase,gain,model.Id,access.Site.Position);
                }
                if (machine is not { Deployed:true, CompletedCycles:>0 } || o.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id) ||
                    fleet.Vehicles.Any(v=>v.Model.EquipmentTypeId==null && !v.Model.MaterialsOnly && v.Logistics.Value==0)) continue;
                foreach (var truck in fleet.Models.Where(v=>v.EquipmentTypeId==null && !v.MaterialsOnly && v.PriceMinor<=funds).Take(b.Depth))
                {
                    if (MovementTiming.TryFreightTicks(o,l.Input.Position,machine.Position,truck) is not {} road) continue;
                    long volume=part.Quantity*b.Volume(part.ItemId);
                    long trips=(batches*volume+truck.CapacityVolume-1)/truck.CapacityVolume;
                    long manual=2*b.Travel(l.Input.Position,machine.Position)*((batches*volume+b.Bag.Capacity-1)/b.Bag.Capacity);
                    long operating=2*trips*(road+truck.CapacityVolume/Math.Max(1,fleet.LoadingRate(truck,0)))*o.LogisticsRules.WageMinor;
                    if (o.Economics.Industry is { TruckDistance:>0 } transport)
                        operating+=trips*2*AlgorithmicController.Distance(o.Map,l.Input.Position,machine.Position)*
                            (b.Base("lubricant")+b.Base("spare"))/transport.TruckDistance;
                    Consider("BuyTruck",truck.PriceMinor,Math.Min(batches*margin/2,manual*Math.Max(b.Settings.BaseWageMinor,margin*paid/(observed*r.OutputQuantity)))-operating,truck.Id,machine.Position);
                }
            }
        }

        bool buffered=r.Ingredients.All(i=>Business.Free(l.Input,i.ItemId)>=i.Quantity*2 &&
            o.Equipment.Any(m=>m.Deployed==true && m.CompletedCycles>0 && o.Resources.Any(x=>x.Position==m.Position && x.ItemId==i.ItemId)));
        long capacity=horizon/Math.Max(1,r.FullStaffTicks);
        bool bottleneck=buffered && batches*2>=capacity && o.Unemployed>=r.MinimumStaff && l.Buyers>l.Held+r.OutputQuantity;
        if (!bottleneck) { if(m.Proposals.Count==0 && m.Review=="SaveForWorkingCapital") m.Review="Expansion:SupplyOrDemand"; return; }
        long extra=Math.Min(capacity/2,Math.Min(batches/2,(l.Buyers-l.Held)*horizon/(300*r.OutputQuantity)));
        long net=margin-r.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
        long materials(IEnumerable<MaterialCost> parts)=>parts.Sum(i=>i.Quantity*(o.ProductionContent?.Rules.Imports
            .FirstOrDefault(p=>p.ItemId==i.ItemId)?.UnitPriceMinor ?? b.Base(i.ItemId)));
        if (type.WorkshopOutfit is {} outfit && l.Plant.Workshops.Length+l.Plant.Installations.Length<
            type.Levels.First(x=>x.Level==building.Level).WorkshopSlots)
            Consider("OutfitWorkshop",outfit.PriceMinor+materials(outfit.Materials),extra*net);
        else if (type.Levels.FirstOrDefault(x=>x.Level==building.Level+1) is {} upgrade && type.WorkshopOutfit is {} kit &&
            o.Development.Rules.CanConstructLevel(type.Id,upgrade.Level,o.Development.Experience.First(x=>x.Industry==type.Id).Total))
            Consider("ExpandEnterprise",upgrade.PriceMinor+materials(upgrade.Materials)+kit.PriceMinor+materials(kit.Materials),extra*net);
    }
}
