using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class Supply
{
    // У двух поставок может совпадать разгрузка. Привязываем отказ к первому
    // складу, сохраняя исходный ключ сортировки и порядок при одинаковой оценке.
    internal static string RetryKey(BusinessMemory memory,Intent plan) =>
        memory.Economy?.Recovery!=null && plan.Goal is "CollectPaid" or "OwnSupply" &&
        plan.Steps.FirstOrDefault(x=>x.Kind==ActionKind.Transfer) is {} pickup ?
            plan.Key+":"+pickup.Source.Value : plan.Key;

    internal static void Consumables(Business b, Options options, Line l)
    {
        var o=b.O;
        if (l.Service is not {} service || o.Retail is not {} retail) return;
        var bay=b.Store(new(service.Inventory));
        long trip=o.ProductionContent is {} port ? 2*b.Travel(l.Input.Position,port.Terminal) : b.CrisisTicks;
        long batches=Math.Max(1,Math.Min(Flow.Ceil(l.Buyers+l.Paid,l.Recipe.OutputQuantity),
            Flow.Ceil(trip+b.Settings.DecisionIntervalTicks,Flow.Cycle(l))+1));
        long value=Math.Max(l.InProcess ? Math.Max(l.Price,b.Base(l.Product))*l.Recipe.OutputQuantity : 0, l.Margin*batches);
        void Need(string item,long target,string why,bool critical)
        {
            long have=Free(bay,item)+Free(l.Input,item);
            if (have>=target) return;
            var dest=b.Room(bay,item)>0 ? bay : l.Input;
            Source(b,options,l,dest,item,target-have,why,critical?value:value/3,critical,have);
        }
        int per=o.Economics?.Industry?.PerBox(l.Product,l.Plant.Level) ?? 0;
        if (per>0 && (l.Blocker=="NoBoxes" || !l.Full && !b.Preparing(l)))
        {
            var peers=b.Lines.Where(x=>x.Id==l.Id && x.Product==l.Product);
            long required=(peers.Sum(x=>x.Recipe.OutputQuantity)*batches+per-1)/per;
            Need("box",Math.Max(1,required+1),l.Blocker=="NoBoxes"?"NoBoxes":"PackagingBuffer",l.Blocker=="NoBoxes");
        }
        if (b.Living!=null && l.Plant.Delegation?.Policy is {Maintenance:true,Paused:false,Capital:true})
        {
            if (o.Economics?.EnterpriseSupply?.Continuous?.ServicePricing==true)
                ServicePurchase.Review(b,options,l);
            if (!b.Balanced && !b.Stable) return;
        }
        else if (b.Stage>=3) StockControl.Maintain(b,options,l,bay,trip);
        else foreach (var part in service.Parts.Where(p=>p.Due>0 || p.Ticks>=0 && p.Ticks<trip+b.Settings.WageReviewTicks+(b.Memory.Market!=null?200:0)))
            if (l.Blocker!="NoBoxes" && !b.Preparing(l))
                Need(part.Item,Math.Min(4,part.Due+1),"PlantService",part.Due>0);
        foreach (var g in retail.Service.Where(s=>s.Kind is "machine" or "vehicle" && (s.Kind=="vehicle" || s.Efficiency<100))
                     .SelectMany(s=>s.Parts).Where(p=>p.Due>0 || p.Ticks>=0 && p.Ticks<trip).GroupBy(p=>p.Item))
        {
            if (b.Stable && g.Key!="spare" && l.Plant.Delegation?.Policy is {Maintenance:true,Paused:false,Capital:true}) continue;
            Need(g.Key,Math.Min(3,1+g.Sum(p=>p.Due)),"FleetService",g.Any(p=>p.Due>0));
        }
    }

    internal static void Materials(Business b, Options options,Line l)
    {
        var lines=b.Lines.Where(x=>x.Input.Id==l.Input.Id).ToArray();
        if (lines[0]!=l) return;
        var needs=Flow.Needs(b,lines).OrderBy(n=>n.Deadline-n.Lead).ToArray();
        if (needs.Length==0)
            options.Exclude("Restock",l.Full || b.Preparing(l) || l.Blocker=="NoBoxes" ? l.Blocker :
                l.Buyers<=l.Held ? "UnsoldStock" : l.Margin<=0 ? "NegativeMargin":"CoveredOrIncompleteKit",l);
        foreach (var n in needs)
        {
            if (b.Living!=null && l.Plant.Delegation?.Policy is {Supply:true,Paused:false} &&
                Free(b.Bag,n.Item)==0 && (b.O.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id &&
                    x.Trip is {} t && t.ItemId==n.Item && t.OwnDestination==l.Input.Id) ||
                    !n.Urgent && b.O.Equipment.Any(m=>m.Deployed==true && Free(b.Store(m.StorageId),n.Item)>0))) continue;
            if (b.Memory.Enterprise!=null && n.Line.Recipe.Ingredients.Length>1 && n.Stock>=n.Batch &&
                needs.Any(x=>x.Line==n.Line && x.Stock<x.Batch))
            {
                b.Memory.Enterprise.Stats.Constrained++;
                options.Exclude("Restock","CompleteKitFirst",n.Line);
                continue;
            }
            Source(b,options,n.Line,l.Input,n.Item,n.Missing,n.Urgent?"MissingInput":"Buffer",
                n.Urgent?n.Value:Math.Max(1,n.Value*2/3),n.Urgent,n.Stock,n.Deadline);
        }
    }

    // Покупка даёт право забрать товар. Следующее решение использует только реальную выдачу.
    internal static void Source(Business b,Options options,Line l,ControllerInventory dest,string item,
        long missing,string why,long value,bool urgent,long have,long deadline=0)
    {
        var o=b.O;
        var bag=b.Bag;
        var here=o.Participant.Position;
        bool pending=b.Memory.Commerce!=null && Broker.Pending(o,item);
        if (pending && b.Memory.Enterprise==null)
        {
            options.Exclude("Restock","NegotiatedSupply",l);
            return;
        }
        long amount=Math.Min(missing,b.Room(dest,item));
        long held=Math.Min(amount,Free(bag,item));
        if (b.Memory.Enterprise!=null) held=Math.Min(held,Provision.Dispatchable(b,bag,item,Free(bag,item)));
        long Benefit(long q) => Math.Max(1,value*Math.Min(missing,q)/Math.Max(1,missing));
        long Handling(long q)=>Flow.Handling(b,q*b.Volume(item));
        int weight=b.Settings.ProductionWeight;
        if (b.Forecast!=null && why is "MissingInput" or "Buffer")
        {
            long margin=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
            long loss=Math.Max(0,margin)*Math.Max(0,Flow.Cycle(l)-deadline)/Flow.Cycle(l);
            weight+=(int)Math.Min(weight,weight*loss/Math.Max(1,value));
        }
        if (amount<=0) { options.Exclude("Restock","NoStorage",l); return; }
        if (held>0)
        {
            options.Add(l,"DeliverInput",why,item,missing,have,Benefit(held),0,b.Travel(here,dest.Position)+Handling(held),0,
                At(here,dest.Position,Transfer(bag,dest,item,held)),weight:weight);
            return;
        }
        long load=Math.Min(amount,b.Room(bag,item));
        if (load<=0) { options.Exclude("Restock","CarrierFull",l); return; }
        long Trip(Cell source) => b.Travel(here,source)+b.Travel(source,dest.Position);
        bool projectMaterial=why is "WorkshopMaterials" or "ExpansionMaterials" or "ShopMaterials" ||
            (b.Balanced || b.Development) && why=="TrialMaterial";
        bool inStock=false;
        long bestOwn=long.MaxValue;
        // Выдача оплачена. Свободный запас на складе можно продать или
        // использовать в следующем комплекте. Эта оценка не требует денег в кассе.
        long replacement=b.Cooperative && why is "MissingInput" or "Buffer" &&
            b.Lines.Any(x=>x.Product==item && Free(x.Output,item)>0) ?
            b.Orders(item).Select(x=>x.UnitPriceMinor-Economics.Tax(b,x.UnitPriceMinor))
                .DefaultIfEmpty(b.Base(item)).Max() : 0;
        foreach (var source in o.Inventories.Where(i=>i.Id!=bag.Id && i.Id!=dest.Id && Free(i,item)>0)
                     .OrderBy(i=>AlgorithmicController.Distance(o.Map,here,i.Position)).ThenBy(i=>i.Id.Value).Take(b.Depth))
        {
            // Не изъять обратно запас с той же площадки или последнюю партию соседнего цеха.
            if (source.Id==l.Input.Id || source.Id.Value==l.Service?.Inventory ||
                o.OwnLogistics.Any(t=>t.CargoInventory==source.Id)) continue;
            long safety=b.Lines.Where(x=>x.Input.Id==source.Id).Sum(x=>x.Recipe.Ingredients.Where(m=>m.ItemId==item).Sum(m=>m.Quantity));
            if (b.Lines.Any(x=>x.Service?.Inventory==source.Id.Value)) safety++;
            long spare=Free(source,item)-safety;
            // У V12 потребность парка общая для площадок. Нельзя пополнить одну,
            // создав ровно тот же дефицит на соседней. Вход и сервисный склад
            // обслуживают машины вместе, строки цехов не умножают их запас.
            if (b.Memory.Integration==8 && why=="FleetService" && spare>0 &&
                b.Lines.FirstOrDefault(x=>x.Service!=null &&
                    (x.Input.Id==source.Id || x.Service.Inventory==source.Id.Value)) is {} donor)
            {
                long stock=Free(donor.Input,item)+Free(b.Store(new(donor.Service!.Inventory)),item);
                long target=missing+have;
                if (stock<=target)
                {
                    options.Exclude("OwnSupply","FleetBuffer",donor,stock,target);
                    continue;
                }
                spare=Math.Min(spare,stock-target);
            }
            // Передача на стройку не должна тут же запустить обратный рейс ТО.
            // PartView уже суммирует свободные детали на входе и в сервисном складе.
            if (projectMaterial && b.Memory.Integration==8 && spare>0 &&
                b.Lines.FirstOrDefault(x=>x.Service!=null &&
                    (x.Input.Id==source.Id || x.Service.Inventory==source.Id.Value)) is {} site &&
                site.Plant.Delegation?.Policy is {Paused:false,Planned:true,Own:true,Maintenance:true} policy &&
                site.Service!.Parts.FirstOrDefault(p=>p.Item==item) is {} part &&
                o.OwnLogistics.Any(t=>t.EnterpriseId==site.Plant.Id && t.InboundEnabled && (t.VehicleId==0 || policy.Fleet)))
            {
                if (part.Stock<=part.Due+1)
                {
                    options.Exclude("OwnSupply","MaintenanceBuffer",site,part.Stock,part.Due+1);
                    continue;
                }
                spare=Math.Min(spare,part.Stock-part.Due-1);
            }
            if (b.Memory.Enterprise!=null) spare=Provision.Dispatchable(b,source,item,spare);
            long q=Math.Min(load,spare);
            if (q<=0 || b.Memory.Avoid(Options.PathKey(source.Position),b.Tick)) continue;
            if (o.Retail?.Routes.Any(r=>!r.Paused && deadline>0 && r.State is not ("NoDriver" or "NoMoney") &&
                r.DeliveredVolume>0 && b.Memory.Stalled("delivery:"+r.Vehicle,b.Tick)<b.CrisisTicks &&
                r.Started>0 && deadline>Trip(source.Position) &&
                r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Load && a.Inventory==source.Id.Value && a.Item==item)))==true && !urgent)
            { options.Exclude("OwnSupply","LoadingInTime",l); continue; }
            bool paid=o.ProductionContent?.Pickup==source.Id || o.Retail?.Waiting.Any(r=>r.Inventory==source.Id.Value && r.Item==item)==true;
            long time=Trip(source.Position)+2*Handling(q);
            if (time is <0 or >1000000) continue;
            string key=$"{(paid?"CollectPaid":"OwnSupply")}:{l.Id}:{item}:{bag.Id.Value}:{dest.Id.Value}";
            if (b.Memory.Avoid(b.Recovery==null ? key : key+":"+source.Id.Value,b.Tick)) continue;
            if (q==load) bestOwn=Math.Min(bestOwn,time);
            inStock=true;
            if(paid && b.Portfolio?.Dispatch==true && dest.Id==l.Input.Id && l.Recipe.Uses(item) &&
                PickupRoutes.Paid(b,options,l,source,dest,item,q,time,Benefit(q))) return;
            options.Add(l,paid?"CollectPaid":"OwnSupply",why,item,missing,have,Benefit(q)-(paid?0:q*replacement),0,time,0,
                [..At(here,source.Position,Transfer(source,bag,item,q)),
                 ..At(source.Position,dest.Position,Transfer(bag,dest,item,q))],weight:weight);
        }
        // У своей добычи нет кассовой цены. Упущенный оборот отражает
        // одинаковый для всех альтернатив знаменатель времени владельца.
        if (b.Memory.Enterprise==null ? inStock && (item=="box" || !urgent) :
            bestOwn<=deadline && replacement==0 || projectMaterial && inStock || pending && inStock || b.Plan!=null && inStock && b.Portfolio?.ComparePrices!=true) return;
        if(b.Stage>0 && b.Settings.TradeEnabled && !inStock && !pending &&
            LocalTrade.Source(b,options,l,dest,item,load,missing,have,why,urgent,deadline,Benefit)) return;
        bool possible=false;
        foreach (var site in o.Resources.Where(r=>r.ItemId==item && r.Stock>r.Reserved && Manual(o,r))
                     .OrderBy(r=>AlgorithmicController.Distance(o.Map,here,r.Position)+AlgorithmicController.Distance(o.Map,dest.Position,r.Position))
                     .Take(b.Depth))
        {
            long q=Math.Min(load,site.Stock-site.Reserved);
            long duration=Trip(site.Position)+q*o.Map.HarvestTicksPerUnit+Handling(q);
            if (duration is <0 or >1000000) continue;
            possible=true;
            options.Add(l,"Harvest",why,item,missing,have,Benefit(q),0,duration,3,
                [..At(here,site.Position,new(ActionKind.Harvest,ItemId:item,Quantity:q)),
                 ..At(site.Position,dest.Position,Transfer(bag,dest,item,q))],
                $"harvest:{l.Id}:{site.Position.X},{site.Position.Z}",weight);
        }
        if (!b.Settings.TradeEnabled || pending) return;
        // Даже при недоступном пути нельзя покупать повторно ожидающую на выдаче партию.
        if (o.ProductionContent?.Pickup is {} paidStore && Free(b.Store(paidStore),item)>0 ||
            o.Retail?.Waiting.Any(r=>r.Item==item && r.Remaining>0)==true)
        { options.Exclude("Buy","PaidStockAwaitingPickup",l); return; }
        long budget=Math.Max(0,b.Cash-(urgent?Math.Min(b.Reserve,l.InProcess?1:l.BatchCost):b.Reserve));
        if (b.Memory.Market!=null && o.Retail!=null && o.ProductionContent!=null)
        {
            MarketSourcing.Compare(b,options,l,dest,item,load,missing,have,why,urgent,budget,inStock || possible,Benefit,inStock,bestOwn,replacement,deadline);
            return;
        }
        void Buy(string goal,long price,long stock,Cell pickup,long seller)
        {
            if (price<=0 || stock<=0 || b.Memory.Avoid(Options.PathKey(pickup),b.Tick))
            { options.Market(goal,item,stock<=0?"NoStock":"Unavailable"); return; }
            long q=Math.Min(load,Math.Min(stock,budget/price));
            if (q<=0) { options.Market(goal,item,"Reserve"); options.Exclude(goal,"Reserve",l,budget,price); return; }
            long expense=q*price;
            if (b.Recovery!=null && why is "MissingInput" or "Buffer" && !RecipeMarket.Affordable(b,l,item,price))
            { options.Market(goal,item,"DeliveredCost"); options.Exclude(goal,"DeliveredCost",l); return; }
            bool project=why is "WorkshopMaterials" or "ExpansionMaterials" or "ShopMaterials";
            bool maintenance=why is "PlantService" or "FleetService" or "PackagingBuffer" or "NoBoxes";
            if (!project && !(maintenance && Benefit(q)>expense*2) &&
                price*10000>b.Base(item)*b.Settings.MaximumBuyPriceBasisPoints &&
                (!urgent || item!="box" && (possible || inStock || Benefit(q)<=expense)))
            { options.Market(goal,item,"AboveCeiling"); options.Exclude(goal,"AboveCeiling",l,price,b.Base(item)); return; }
            possible=true;
            var action=seller==0 ? new GameAction(ActionKind.BuyImport,ItemId:item,Quantity:q,MaximumPriceMinor:price)
                : new GameAction(ActionKind.BuyGoods,Building:new(seller),ItemId:item,Quantity:q,UnitPriceMinor:price);
            var steps=seller==0 && o.Retail==null ? At(here,pickup,action) : [action];
            // В оценку проекта уже вошла смета материалов, заменяем оценку
            // конкретной закупки её фактической стоимостью.
            long allowance=project?q*(o.ProductionContent?.Rules.Imports.FirstOrDefault(i=>i.ItemId==item)?.UnitPriceMinor??b.Base(item)):0;
            options.Add(l,goal,why,item,missing,have,Benefit(q)+allowance,expense,Trip(pickup)+2*Handling(q)+b.Settings.DecisionIntervalTicks,4,
                steps,$"{goal}:{l.Id}:{item}:{seller}",weight);
        }
        if (o.Retail is {} market)
        {
            if (options.MarketObserver!=null)
                options.Market("BuyLocal",item,
                    market.Offers.Any(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>0)?"Available":
                    market.Offers.Any(x=>x.Seller!=b.Actor && x.Shelf.Item==item)?"CannotOrder":"NoOffer");
            foreach (var offer in market.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>0)
                         .OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Shelf.Shop).Take(b.Depth))
                Buy("BuyLocal",offer.Shelf.Price,offer.CanOrder,offer.Position,offer.Shelf.Shop);
        }
        if (o.ProductionContent is {} terminal && terminal.Rules.Imports.FirstOrDefault(r=>r.ItemId==item) is {} rule)
            Buy("BuyImport",rule.UnitPriceMinor,terminal.Imports.FirstOrDefault(i=>i.ItemId==item)?.Remaining ?? 0,terminal.Terminal,0);
        if (!possible && !inStock)
        {
            var next=o.Resources.Where(r=>r.ItemId==item && r.RegenerationQuantity>0 && Manual(o,r))
                .Select(r=>r.RegenerationTicks-b.Tick%r.RegenerationTicks).DefaultIfEmpty(-1).Min();
            options.Exclude("Supply",next<0?"NoAvailableSource:"+item:"Regeneration:"+item,l,next,deadline);
        }
    }
}
