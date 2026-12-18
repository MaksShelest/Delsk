using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    internal static long FullBatchCost(ControllerObservation o,RecipeDefinition recipe,int level,long wage)
    {
        var p=o.Economics!.Industry!;
        long raw=recipe.Ingredients.Sum(i=>i.Quantity*BasePrice(o,i.ItemId));
        long pay=WorkshopRules.Payroll(o.Economics.Workshops,wage,recipe.RequiredStaff*recipe.FullStaffTicks);
        long gross=BasePrice(o,recipe.OutputItem)*recipe.OutputQuantity;
        int per=p.PerBox(recipe.OutputItem,level);
        long boxes=per==0?0:(BasePrice(o,"box")*recipe.OutputQuantity+per-1)/per;
        long service=IndustrialRules.Upkeep(level).Sum(i=>BasePrice(o,i.ItemId)*i.Quantity);
        return raw+pay+recipe.EnergyPerBatchMinor+boxes+(raw+gross)*p.LogisticsPercent/100+
            service*recipe.FullStaffTicks*180*p.PlantUse/10000000+p.TaxOn(gross).Tax;
    }

    private static long Safety(ControllerObservation o,string item) =>
        o.Enterprises.Sum(e=>2*o.Map.Recipes.Single(r=>r.Id==e.RecipeId).Ingredients.Where(i=>i.ItemId==item).Sum(i=>i.Quantity)
            +IndustrialRules.Upkeep(e.Level).Where(i=>i.ItemId==item).Sum(i=>i.Quantity));

    internal IEnumerable<(ControllerInventory Store,long Count)> Surplus(ControllerObservation o,string item)
    {
        long keep=Safety(o,item);
        if(item=="box"&&o.Economics?.Industry is {} policy)
            foreach(var e in o.Enterprises)
            {
                var recipe=o.Map.Recipes.Single(r=>r.Id==e.RecipeId);
                int per=policy.PerBox(recipe.OutputItem,e.Level);
                if(per>0)keep+=(recipe.OutputQuantity*2+per-1)/per;
            }
        foreach(var inv in o.Inventories.Where(i=>o.Buildings.Any(b=>b.Kind!=BuildingKind.Shop&&
            (b.InputId==i.Id||b.OutputId==i.Id))||o.Equipment.Any(m=>m.StorageId==i.Id)))
        {
            long quantity=Free(inv,item);
            long safety=Math.Min(keep,quantity);
            keep-=safety;
            if(quantity>safety)yield return (inv,quantity-safety);
        }
    }

    internal IEnumerable<Candidate> LocalMarket(ControllerObservation o,EnterpriseView e,RetailView market,
        ControllerBuilding shop,Listing[] mine,RecipeDefinition recipe,IndustrialRules p,long funds,long reserve)
    {
        string product=recipe.OutputItem;
        long price=BasePrice(o,product);
        long value=recipe.OutputQuantity*price;
        long cost=FullBatchCost(o,recipe,e.Level,_state.Settings.BaseWageMinor);
        long floor=(cost+recipe.OutputQuantity-1)/recipe.OutputQuantity;
        var goods=Inventory(o,shop.InputId);
        Candidate Open(string item,long ask,long lot)
        {
            long target=Math.Min(goods.Capacity/Volume(o,item),lot);
            return One("SetShelf",item,165000,new(ActionKind.SetShelf,Building:shop.Id,ItemId:item,Enabled:true,
                UnitPriceMinor:ask,StockTarget:shop.Level<2?null:new(target,target/3)));
        }
        var shelf=mine.FirstOrDefault(x=>x.Shelf.Item==product);
        bool bakery=recipe.Id=="mill_flour"&&market.Residents.Any(x=>x.ItemId=="bread")&&
            !market.Demand.Any(n=>n.Item==product&&n.Funded>0&&n.Buyer!=Actor.Value);
        if(bakery&&mine.All(x=>x.Shelf.Item!="bread"))
        {
            if(shelf is {Units:0})yield return One("RotateShelf",product,170000,new(ActionKind.SetShelf,Building:shop.Id,ItemId:product));
            else if(mine.Length<TradeRules.Slots(shop.Level))yield return Open("bread",BasePrice(o,"bread"),50);
        }
        else if(shelf==null&&mine.Length<TradeRules.Slots(shop.Level)||shelf!=null&&shelf.Shelf.Target==null&&shop.Level>=2)
        {
            long rival=market.Offers.Where(x=>x.Seller!=Actor.Value&&x.Shelf.Item==product&&x.Units>0)
                .Select(x=>x.Shelf.Price).DefaultIfEmpty(price+1).Min();
            yield return Open(product,Math.Max(floor+1,Math.Max(price*95/100,Math.Min(price,rival-1))),recipe.OutputQuantity*3);
        }
        if(e.CompletedBatches==0||o.Development!.Preparing.Contains(e.Id.Value))yield break;
        foreach(var order in market.Demand.Where(n=>n.Buyer!=Actor.Value&&n.Funded>0&&n.Item!=product)
                    .OrderByDescending(n=>n.Funded*n.Ceiling))
        {
            if(mine.Any(x=>x.Shelf.Item==order.Item)||order.Item=="box")continue;
            long ask=BasePrice(o,order.Item);
            var (store,count)=Surplus(o,order.Item).FirstOrDefault();
            if(store==null||order.Ceiling<ask)continue;
            long q=Math.Min(order.Funded,count);
            if(q*(ask-p.TaxOn(ask).Tax-ask*p.Terms(order.Item).Bid/100)<=
                TravelTicks(o,store.Position,shop.Position)*_state.Settings.BaseWageMinor)continue;
            if(mine.Length<TradeRules.Slots(shop.Level))yield return Open(order.Item,ask,q);
            else if(shelf is {Units:0,Revenue:0}&&!market.Demand.Any(n=>n.Item==product&&n.Funded>0)&&
                !market.Residents.Any(n=>n.ItemId==product))
                yield return One("RotateShelf",product,170000,new(ActionKind.SetShelf,Building:shop.Id,ItemId:product));
            break;
        }
        if(!e.Enabled||value<=cost)yield break;
        var components=recipe.Ingredients.Select(i=>(Item:i.ItemId,Quantity:2*i.Quantity,Supply:false)).ToList();
        if(p.PlantUse>0)
            components.AddRange(IndustrialRules.Upkeep(e.Level).Select(i=>(i.ItemId,Math.Max(3L,2*i.Quantity),true)));
        if(p.PerBox(product,e.Level)>0)components.Add(("box",Math.Max(3L,recipe.OutputQuantity*2/p.PerBox(product,e.Level)),true));
        foreach(var part in components.OrderByDescending(c=>c.Supply))
        {
            if(part.Item==product||market.Demand.Any(n=>n.Buyer==Actor.Value&&n.Item==part.Item)||
                e.SupplyPlans.Any(x=>x.ItemId==part.Item))continue;
            long local=BasePrice(o,part.Item);
            long import=o.ProductionContent!.Rules.Imports.Single(i=>i.ItemId==part.Item).UnitPriceMinor;
            long ceiling=Math.Min(import-1,local+Math.Min(local/6,(value-cost)/part.Quantity));
            if(funds<ceiling*part.Quantity||o.Inventories.Sum(i=>Free(i,part.Item))>=part.Quantity)continue;
            // Единственный конечный целевой запас. Core учитывает уже оплаченный товар на выдаче.
            yield return One("PublishNeed",part.Item,part.Supply?161000:145000,new(ActionKind.PublishNeed,ItemId:part.Item,
                Enabled:true,Quantity:part.Quantity,MaximumPriceMinor:ceiling,WageMinor:reserve));
        }
    }

    internal static bool ShopPays(long turnover,long ticks,long extra,long expense,long free,int horizon)
        => free>=expense&&turnover>0&&(turnover/10+extra)*horizon>=expense*Math.Max(200,ticks);

    internal Candidate? IndustrialDelivery(ControllerObservation o,EnterpriseView e,RetailView market,IndustrialRules p)
    {
        var carrier=Carrier(o);
        var shop=o.Buildings.FirstOrDefault(b=>b.Kind==BuildingKind.Shop);
        if(shop==null||o.Development!.Preparing.Contains(e.Id.Value))return null;
        var goods=Inventory(o,shop.InputId);
        var input=Inventory(o,e.InputId);
        var recipe=o.Map.Recipes.Single(r=>r.Id==e.RecipeId);
        var bay=Inventory(o,new(market.Service.Single(s=>s.Id==e.Id.Value&&s.Kind=="plant").Inventory));
        var staging=Inventory(o,new(market.Service.Single(s=>s.Id==shop.Id.Value&&s.Kind=="shop").Inventory));
        long cash=o.Account.AvailableMinor-OperatingReserve(o);
        var listings=market.Offers.Where(x=>x.Seller==Actor.Value).ToArray();
        Candidate? Haul(ControllerInventory from,ControllerInventory to,string item,long count)
        {
            long amount=Math.Min(count,Math.Min(Free(from,item),Math.Min(FreeVolume(to),FreeVolume(carrier))/Volume(o,item)));
            if(amount<=0)return null;
            List<PlanStep> steps=[];
            Move(steps,o.Participant.Position,from.Position);
            steps.Add(StockTransfer(from,carrier,item,amount));
            Move(steps,from.Position,to.Position);
            steps.Add(StockTransfer(carrier,to,item,amount));
            return new("ShopHaul",item,1,steps.ToArray());
        }
        var next=o.BuildingTypes.Single(b=>b.Id==shop.TypeId).Levels.FirstOrDefault(l=>l.Level==shop.Level+1);
        long turnover=listings.Sum(x=>x.Revenue);
        long extra=market.Demand.Where(n=>n.Buyer!=Actor.Value&&n.Funded>0&&listings.All(x=>x.Shelf.Item!=n.Item))
            .Sum(n=>Math.Min(n.Funded,Surplus(o,n.Item).Sum(x=>x.Count))*n.Ceiling/5);
        long expense=next==null?0:next.PriceMinor+next.Materials.Sum(m=>m.Quantity*
            o.ProductionContent!.Rules.Imports.Single(i=>i.ItemId==m.ItemId).UnitPriceMinor);
        bool expand=next!=null&&listings.Length==TradeRules.Slots(shop.Level)&&
            ShopPays(turnover,o.Tick,extra,expense,cash,p.ShopPaybackTicks);
        // Забираем оплаченные покупки в порядке давности. Группируем только близкие выдачи
        // с одним получателем и заранее делим место в тележке и на складе.
        ControllerInventory Destination(Receipt paid)=>expand&&next!.Materials.Any(m=>m.ItemId==paid.Item)?staging:
            recipe.Uses(paid.Item)?input:paid.Item is "plank" or "steel" or "box" or "lubricant" or "spare"?bay:input;
        var waiting=market.Waiting.Where(paid=>!market.Routes.Any(t=>!t.Paused&&
            t.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Inventory==paid.Inventory)))).OrderBy(x=>x.Tick).ThenBy(x=>x.Id).ToArray();
        foreach(var paid in waiting)
        {
            var dest=Destination(paid);
            long room=Math.Min(FreeVolume(carrier),FreeVolume(dest));
            List<PlanStep> steps=[];
            List<PlanStep> unload=[];
            var at=o.Participant.Position;
            foreach(var r in waiting.Where(r=>Destination(r).Id==dest.Id&&
                Math.Abs(r.Position.X-paid.Position.X)+Math.Abs(r.Position.Z-paid.Position.Z)<=6).Take(3))
            {
                var source=Inventory(o,new(r.Inventory));
                long q=Math.Min(room/Volume(o,r.Item),Math.Min(r.Remaining,Free(source,r.Item)));
                if(q<=0)continue;
                Move(steps,at,r.Position);
                steps.Add(StockTransfer(source,carrier,r.Item,q));
                unload.Add(StockTransfer(carrier,dest,r.Item,q));
                room-=q*Volume(o,r.Item);at=r.Position;
            }
            if(unload.Count==0)continue;
            Move(steps,at,dest.Position);
            return new("ShopHaul",paid.Item,1,[..steps,..unload]);
        }
        if(carrier.OccupiedVolume!=0)return null;
        // Полный накопитель без назначенного рейса. Владелец вывозит только полезный груз.
        foreach(var machine in o.Equipment.Where(m=>m.ReasonCode=="NoOutputSpace"&&m.Motion==null))
        {
            var origin=Inventory(o,machine.StorageId);
            if(market.Routes.Any(r=>!r.Paused&&r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Inventory==origin.Id.Value)))||
                o.OwnLogistics.Any(l=>l.InboundEnabled&&l.Queue.Any(j=>j.Enabled&&j.Source==origin.Id)))continue;
            foreach(var part in recipe.Ingredients)
            {
                long shortfall=part.Quantity*2-Free(input,part.ItemId)-FreightDue(o,input.Id,part.ItemId);
                if(shortfall>0&&Haul(origin,input,part.ItemId,shortfall) is {} load)return load;
            }
        }
        Candidate? Obtain(ControllerInventory dest,string item,long missing)
        {
            var terminal=o.ProductionContent!;
            if(terminal.Pickup is {} pickup&&Haul(Inventory(o,pickup),dest,item,missing) is {} leg)return leg;
            if(Surplus(o,item).FirstOrDefault() is {Store:{} store,Count:var count}&&store.Id!=dest.Id&&
                Haul(store,dest,item,Math.Min(missing,count)) is {} own)return own;
            var rule=terminal.Rules.Imports.Single(i=>i.ItemId==item);
            var offer=market.Offers.Where(x=>x.Seller!=Actor.Value&&x.CanOrder>0&&x.Shelf.Item==item&&x.Shelf.Price<rule.UnitPriceMinor)
                .OrderBy(x=>x.Shelf.Price).FirstOrDefault();
            if(offer!=null&&cash>=offer.Shelf.Price*missing)
                return One("BuyGoods",item,1,new(ActionKind.BuyGoods,Building:new(offer.Shelf.Shop),
                    ItemId:item,Quantity:Math.Min(offer.CanOrder,missing),UnitPriceMinor:offer.Shelf.Price));
            long q=Math.Min(missing,terminal.Imports.Single(i=>i.ItemId==item).Remaining);
            return q>0&&cash>=rule.UnitPriceMinor*q?One("RestockMaterials",item,1,new(ActionKind.BuyImport,
                ItemId:item,Quantity:q,MaximumPriceMinor:rule.UnitPriceMinor)):null;
        }
        foreach(var part in market.Service.Single(s=>s.Id==e.Id.Value&&s.Kind=="plant").Parts)
            if(part.Due>0&&Obtain(bay,part.Item,Math.Min(3,part.Due+1)) is {} repair)return repair;
        if(e.ReasonCode=="NoBoxes"&&Obtain(bay,"box",Math.Max(3,recipe.OutputQuantity/5)) is {} boxes)return boxes;
        foreach(var part in market.Service.Where(s=>s.Kind is "vehicle" or "machine").SelectMany(s=>s.Parts)
            .Where(s=>s.Due>0).GroupBy(s=>s.Item))
        {
            long missing=Math.Min(3,part.Sum(x=>x.Due))-Free(input,part.Key)-Free(bay,part.Key);
            if(missing>0&&Obtain(bay,part.Key,missing) is {} service)return service;
        }
        if(expand)
        {
            foreach(var m in next!.Materials)
            {
                long missing=m.Quantity-Free(staging,m.ItemId);
                if(missing>0)return Obtain(staging,m.ItemId,missing);
            }
            return At(o,shop.Position,"UpgradeShop","Payback",new(ActionKind.UpgradeBuilding,Building:shop.Id));
        }
        foreach(var x in listings)
        {
            string item=x.Shelf.Item;
            long units=market.Demand.Where(n=>n.Buyer!=Actor.Value&&n.Item==item&&n.Ceiling>=x.Shelf.Price).Sum(n=>n.Funded);
            long publicDemand=market.Residents.Where(r=>r.ItemId==item&&r.UnitPriceMinor>=x.Shelf.Price).Sum(r=>r.Quantity);
            if(publicDemand>0)units+=Math.Min((item=="bread"?8:2)*publicDemand,recipe.OutputQuantity*2);
            if(x.Shelf.Target is {} t&&x.Units<=t.ReorderAt&&x.Revenue>0)units=Math.Max(units,t.Units);
            if(units<=x.Units)continue;
            foreach(var (store,count) in Surplus(o,item))
            {
                long q=Math.Min(count,units-x.Units);
                long travel=TravelTicks(o,store.Position,shop.Position);
                long net=x.Shelf.Price*q-p.TaxOn(x.Shelf.Price*q).Tax;
                long alternative=BasePrice(o,item)*p.Terms(item).Bid*q/100;
                long detour=Math.Max(0,travel-TravelTicks(o,store.Position,o.ProductionContent!.Terminal));
                if(net>alternative+detour*_state.Settings.BaseWageMinor&&Haul(store,goods,item,q) is {} delivery)return delivery;
            }
        }
        return null;
    }
}
