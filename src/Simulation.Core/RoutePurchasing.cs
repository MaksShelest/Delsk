namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private bool PermittedPurchase(long owner,CargoAction a,bool restoring)
    {
        if(SupplyProfile==null || !a.Load || a.Inventory!=0 || a.Purchase is not {} p ||
            p.Target is {Valid:false} || p.Reserve is <0 or >1000000000 ||
            p.Target?.Units>1000000|| p.Ceiling is <0 or >1000000000)return false;
        if(p.Shop>0 && p.Contract==0 && p.Ceiling>0)
            return _buildings.TryGetValue(p.Shop,out var b) && b.Owner!=owner && b.Type.Kind==BuildingKind.Shop &&
                (restoring || !Demolished(b.Id) && _shelves.TryGetValue((b.Id,a.Item),out var s) && s.Open);
        return p.Shop==0 && _wholesale.TryGetValue(p.Contract,out var w) && w.Item==a.Item && (w.Buyer==owner || w.Buyer==0 && w.Seller!=owner) &&
            (restoring || w.Status=="Active" && Tick<w.End);
    }

    private Inventory LoadSource(CargoAction a) => _economy.Inventories[a.Purchase switch
    {
        {Contract:>0} p=>_buildings[_wholesale[p.Contract].Plant].Output!.Value,
        {Shop:>0} p=>_buildings[p.Shop].Input,
        _=>a.Inventory
    }];

    private long CargoLimit(CargoAction a,long unit)
    {
        if(a.Units is <0 or >1000000)return long.MaxValue;
        return SupplyProfile?.PerBox(a.Item)>0 ? SupplyRules.PackedVolume(a.Units,unit) : checked(a.Units*unit);
    }

    private void FinishItinerary(ActorState actor,long vehicle)
    {
        if(!_runs.TryGetValue(vehicle,out var run)||run.Owner!=actor.Id)throw new RuleViolation("NotAvailable");
        if(run.Started==0 && !HasRoadProgress(Traffic(vehicle)) && VehicleCargo(_vehicles[vehicle]).Stock.Count==0)
            ChangeItinerary(actor,new(ActionKind.SetItinerary,VehicleId:vehicle,Repeat:true));
        else _runs[vehicle]=run with {Finishing=true,Paused=false,Retry=0};
        Emit("RouteFinishing",actor.Id,run.Id);
    }

    private static long OrderFlag(RouteRun r)=>1L<<(10*r.Stop+r.Operation);
    private static CargoAction? Drop(RouteRun r,string item)=>r.Plan.Stops.Skip(r.Stop+1)
        .SelectMany(s=>s.Actions).FirstOrDefault(t=>!t.Load&&t.Item==item);

    private long Pipeline(RouteRun r,Inventory dest,string item,bool estimated)
    {
        // EstimateSupply уже включает очередь Freight, переносы, договоры и услуги.
        long incoming=estimated?0:IncomingIngredient(dest.Id,item);
        foreach(var t in _transfers.Values)
        {
            if(t.ItemId!=item||t.Destination!=dest.Id||t.Kind=="Delivery")continue;
            bool paid=_counters.ContainsKey(t.Source)||t.Source==_importPickups.GetValueOrDefault(r.Owner).Value;
            if(estimated && paid)incoming-=t.Remaining;
            if(!estimated && !paid)incoming+=t.Remaining;
        }
        foreach(var other in _runs.Values)
            if(other.Owner==r.Owner && other.Vehicle!=r.Vehicle &&
                other.Plan.Stops.Skip(other.Stop).Any(s=>s.Actions.Any(a=>!a.Load&&a.Inventory==dest.Id&&a.Item==item)))
            {
                var body=VehicleCargo(_vehicles[other.Vehicle]);
                long loaded=body.Count(item);
                incoming+=loaded;
                if(loaded>0||other.Started==0||other.Paused||other.Finishing||other.Homing)continue;
                // Один первичный выезд. Два уже начатых рейса уступают по номеру машины.
                if(r.Started!=0 && r.Vehicle<other.Vehicle)continue;
                var planned=other.Plan.Stops.Skip(other.Stop).SelectMany((s,i)=>s.Actions.Skip(i==0?other.Operation:0))
                    .FirstOrDefault(a=>a.Load && a.Item==item && a.Purchase!=null);
                if(planned!=null)incoming+=Math.Min(planned.Units==0?long.MaxValue:planned.Units,body.Capacity/_items[item].UnitVolume);
            }
        incoming+=_waiting.Values.Where(x=>x.Buyer==r.Owner&&x.Item==item).Sum(x=>x.Remaining);
        if(_importPickups.TryGetValue(r.Owner,out var port))incoming+=_economy.Inventories[port.Value].Count(item);
        if(estimated)return incoming;
        foreach(var d in _deliveryContracts)
            if(d.ClosedTick==null && d.DestinationInventory?.Value==dest.Id && d.ItemId==item)incoming+=d.RemainingQuantity;
        foreach(var o in _serviceOrders.Values)
            if(o.Active&&o.Quote.Terms.ContractId==0 && o.Quote.Terms.Destination.Value==dest.Id&&o.Quote.Terms.ItemId==item)
                incoming+=SourceRemaining(o)+(_serviceRuns.GetValueOrDefault(o.Id)?.Cargo??0);
        return incoming;
    }

    // Договор не удерживает будущий выпуск. Наличие, приёмку и деньги перепроверяем на погрузке.
    private (long Count,string Reason) PurchaseLimit(RouteRun r,Inventory cargo,CargoAction a,long room)
    {
        var p=a.Purchase!;
        var item=a.Item;
        if(r.Finishing)return (0,"Finishing");
        long quantity,price,minimum=1;
        if(p.Contract>0)
        {
            var w=_wholesale[p.Contract];
            if(w.Status!="Active"||Tick>=w.End)return (0,"ContractExpired");
            quantity=AvailableLot(w);
            price=w.Price;
            minimum=Math.Min(w.Minimum,w.Remaining);
        }
        else
        {
            var shop=_buildings[p.Shop];
            if(Demolished(shop.Id)||DemolitionInventory(shop.Input)||!_shelves.TryGetValue((shop.Id,item),out var s)||!s.Open)
                return (0,"NoStock");
            quantity=ListingFor(s,r.Owner).Units;
            price=s.Price;
        }
        if(p.Ceiling!=0&&price>p.Ceiling)return (0,"PriceChanged");
        if(quantity<minimum)return (0,"AwaitingLot");
        if(Drop(r,item) is not {Inventory:>0} target)return (0,"NoDestinationSpace");
        var dest=_economy.Inventories[target.Inventory];
        if(!PermittedStop(r.Owner,target))return (0,"IncompatibleRecipe");
        long unit=_items[item].UnitVolume;
        var plant=_enterprises.Values.FirstOrDefault(e=>e.Input==dest.Id);
        bool auto=plant!=null && ProductionUses(plant,item) && p.Target==null && ContinuousSupply!=null;
        long other=Pipeline(r,dest,item,auto)+cargo.Count(item);
        long held=dest.Free(item)+other;
        long space=ProductionInputRoom(dest.Id,item,Math.Max(0,dest.Capacity-dest.Occupied(_items)-dest.Incoming));
        if(plant!=null && ProductionUses(plant,item))
        {
            var output=_economy.Inventories[plant.Output];
            if(UnitsFor(plant.Definition.Id).Where(x=>x.Recipe.Uses(item)).All(x=>!x.Enabled ||
                output.Capacity-output.Occupied(_items)-output.Incoming<x.Recipe.OutputQuantity*_items[x.Recipe.OutputItem].UnitVolume))
                return (0,"ProductionPaused");
            if(p.Target==null&&ContinuousSupply is {} rules)
            {
                long travel=Math.Max(1,Manhattan(StopCell(a),dest.Position)*2);
                var estimate=EstimateSupply(plant,item,r.Plan.Dispatch?.StockBatches??0,travel,rules);
                if(!estimate.Reorder)return (0,"TargetReached");
                quantity=Math.Min(quantity,estimate.Deficit-other);
            }
        }
        if(p.Target is {} stock)
        {
            if(held>=stock.Units || (r.Refilling&OrderFlag(r))==0 && held>=Math.Max(1,stock.ReorderAt))
                return (0,"TargetReached");
            quantity=Math.Min(quantity,stock.Units-held);
        }
        else if(plant==null)
            quantity=Math.Min(quantity,Math.Max(0,(a.Units==0?cargo.Capacity/unit:a.Units)-other));
        if(a.Units>0)quantity=Math.Min(quantity,a.Units);
        if(quantity<minimum)return (0,"TargetReached");
        long floor=Math.Max(p.Reserve,ProductionReserve(r.Owner));
        var l=VehicleLogistics(r.Vehicle)!;
        var source=LoadSource(a);
        long capacity=Math.Min(room,space-cargo.Shipment(item,cargo.Count(item),unit));
        quantity=source.Fits(item,quantity,unit,capacity);
        if(quantity<minimum)return (0,"NoDestinationSpace");
        long available=_economy.Accounts[_actors[r.Owner].Account].Available-floor;
        long wage=Math.Max(1,CrewCost(l.Group,1));
        if(available<minimum*price+wage)return (0,"NoMoney");
        // Смета кратчайших плеч. Фактические начисления остаются у движения и бригады.
        if(r.Started==0 || cargo.Position==source.Position)
        {
            var model=Model(_vehicles[r.Vehicle].ModelId);
            var approach=ServicePath(cargo.Position,source.Position,r.Vehicle);
            var loaded=ServicePath(source.Position,dest.Position,r.Vehicle);
            long road=PathRoadUnits(approach,model.Id)+PathRoadUnits(loaded,model.Id);
            long ticks=PathTicks(approach,model)+PathTicks(loaded,model);
            available-=ticks*wage+(road+RoadAccrualScale-1)/RoadAccrualScale;
            long handling=MinimumFreightHandling(l);
            long low=0,high=quantity;
            while(low<high)
            {
                long n=(low+high+1)/2;
                long work=(source.Shipment(item,n,unit)+handling-1)/handling;
                if(n*price+2*work*wage<=available)low=n;
                else high=n-1;
            }
            quantity=source.Fits(item,low,unit,capacity);
            if(quantity<minimum)return (0,"NoMoney");
        }
        return (quantity,"Ready");
    }

    private RouteRun PurchaseOrLoadGroup(RouteRun r,LogisticsState l,Inventory cargo,CargoAction a,long limit)
    {
        var source=a.Load?LoadSource(a):cargo;
        var dest=a.Load?cargo:_economy.Inventories[a.Inventory];
        long unit=_items[a.Item].UnitVolume;
        long space=dest.Capacity-dest.Occupied(_items)-dest.Incoming;
        if(!a.Load)space=ProductionInputRoom(dest.Id,a.Item,space);
        limit=source.Fits(a.Item,limit,unit,space);
        if(r.Goal>0)limit=Math.Min(limit,r.Goal);
        if(limit<=0)return a.Load?NextOperation(r,l):Blocked(r,"NoDestinationSpace");
        long volume=source.Shipment(a.Item,limit,unit);
        long work=r.Work+MinimumFreightHandling(l);
        if(work<volume)return r with {Goal=limit,Work=work,State=a.Load?"Loading":"Unloading"};
        if(a.Purchase is {Contract:>0} p)
            TakeLot(_wholesale[p.Contract],r.Owner,cargo.Id,limit,r.Vehicle,null);
        else if(a.Purchase is {} order)
        {
            var shelf=_shelves[(order.Shop,a.Item)];
            BuyGoods(_actors[r.Owner],new(ActionKind.BuyGoods,Building:new(order.Shop),ItemId:a.Item,
                Quantity:limit,UnitPriceMinor:shelf.Price,Enabled:true),null,cargo);
        }
        else
        {
            var tx=_economy.Begin(Tick);
            tx.MoveStock(source.Id,dest.Id,a.Item,limit,retainRemainder:_counters.ContainsKey(source.Id));
            tx.Commit();
            RecordCollection(source.Id,a.Item,limit);
        }
        Emit(a.Load?"RouteLoaded":"RouteUnloaded",r.Owner,r.Id,a.Item,limit,reason:a.Purchase!=null?"Purchased":(a.Load?source.Id:dest.Id).ToString());
        if(!a.Load)
        {
            ObserveUnload(r,dest.Id,a.Item,limit);
            if(_shelves.Values.Any(s=>s.Item==a.Item&&_buildings[s.Shop].Input==dest.Id))
                Emit("ShelfReplenished",r.Owner,dest.Id,a.Item,limit);
            r=r with {DeliveredVolume=r.DeliveredVolume+volume};
        }
        else if(a.Purchase?.Target is {} target && Drop(r,a.Item) is {} drop)
        {
            bool more=_economy.Inventories[drop.Inventory].Free(a.Item)+limit<target.Units;
            r=r with {Refilling=more?r.Refilling|OrderFlag(r):r.Refilling&~OrderFlag(r)};
        }
        return NextOperation(r,l);
    }
}
