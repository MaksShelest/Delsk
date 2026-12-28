namespace Simulation.Core;

public sealed record RouteReading(long Tick,long Actor,long Route,long Vehicle,long Cycle,int Stop,
    string Phase,long Store,string Item,long Occupied,long Capacity,long? Odometer,long PayMinor,long RoadUnits);

public sealed partial class SimulationEngine
{
    // Только измеритель. Не входит в поток команд, событий мира и снимок.
    public event Action<RouteReading>? RouteMeasured;
    private void ReadRoute(RouteRun r,Inventory cargo,string phase)
    {
        if(RouteMeasured==null)return;
        var action=r.Plan.Stops[r.Stop].Actions[r.Operation];
        long? distance=_service.TryGetValue((true,r.Vehicle),out var m)?m.Distance+m.Travel:null;
        RouteMeasured(new(Tick,r.Owner,r.Id,r.Vehicle,r.Cycles+1,r.Stop+1,phase,action.Inventory,
            action.Item,cargo.Occupied(_items),cargo.Capacity,distance,r.TotalPay,r.RoadUnits));
    }

    // Доли пересчитываются только при начале операции. Свободный остаток
    // предыдущего источника можно использовать, место следующих защищено.
    private long RouteLimit(RouteRun r, Inventory cargo, CargoAction action)
    {
        var item = action.Item;
        long unit = _items[item].UnitVolume;
        if (!action.Load) return Math.Min(cargo.Free(item),action.Units > 0 ? action.Units : long.MaxValue);
        if(r.Finishing)return 0;
        long room = cargo.Capacity - cargo.Incoming - cargo.Occupied(_items);
        if(action.Purchase!=null)
        {
            var rest=r.Plan.Stops[r.Stop].Actions.Skip(r.Operation+1).Where(x=>x.Load)
                .Concat(r.Plan.Stops.Skip(r.Stop+1).TakeWhile(s=>s.Actions.All(x=>x.Load)).SelectMany(s=>s.Actions));
            long reserve=rest.Sum(x=>Math.Max(1,x.Units)*_items[x.Item].UnitVolume);
            return PurchaseLimit(r,cargo,action,Math.Max(0,room-reserve)).Count;
        }
        var origin=_economy.Inventories[action.Inventory];
        long amount = origin.Free(item);
        if (action.Units > 0) amount = Math.Min(amount,action.Units);
        long NeedVolume(CargoAction a)
        {
            long v = _items[a.Item].UnitVolume;
            var target = r.Plan.Stops.Skip(r.Stop+1).SelectMany(s => s.Actions).FirstOrDefault(t => !t.Load && t.Item == a.Item);
            if (target is null || target.Inventory == 0) return cargo.Capacity;
            var inv = _economy.Inventories[target.Inventory];
            long free = Math.Max(0,inv.Capacity - inv.Incoming - inv.Occupied(_items));
            if (_enterprises.Values.FirstOrDefault(e => e.Input == target.Inventory) is { } e && ContinuousSupply is { } rules &&
                UnitsFor(e.Definition.Id).Any(x => x.Enabled && x.Recipe.Uses(a.Item)))
            {
                var estimate = EstimateSupply(e,a.Item,e.SupplyPlans.FirstOrDefault(x => x.ItemId == a.Item)?.Policy.TargetBatches ?? 0,60,rules);
                free = Math.Min(free,Math.Max(0,estimate.Deficit - cargo.Count(a.Item))*v);
            }
            if (_shelves.Values.FirstOrDefault(s => _buildings[s.Shop].Input == inv.Id && s.Item == a.Item) is { Target: { } t } shelf)
            {
                long goal = Math.Max(t.Units,ListingFor(shelf,inv.Owner).Forecast);
                if (inv.Count(a.Item) > t.ReorderAt && r.Handled == 0) return 0;
                free = Math.Min(free,Math.Max(0,goal-inv.Count(a.Item))*v);
            }
            return free;
        }
        if(Automated)
        {
            var next=r.Plan.Stops.Skip(r.Stop+1).SelectMany(s=>s.Actions).FirstOrDefault(t=>!t.Load&&t.Item==item);
            if(next is {Inventory:>0} unloading)
            {
                var store=_economy.Inventories[unloading.Inventory];
                var free=ProductionInputRoom(store.Id,item,Math.Max(0,store.Capacity-store.Incoming-store.Occupied(_items)));
                long space=origin.Fits(item,amount,unit,free-cargo.Shipment(item,cargo.Count(item),unit));
                if(_enterprises.Values.FirstOrDefault(e=>e.Input==store.Id) is {} plant && r.Plan.Dispatch is {} policy)
                {
                    long batch=UnitsFor(plant.Definition.Id).Where(u=>u.Enabled)
                        .Sum(u=>u.Recipe.Ingredients.Where(i=>i.ItemId==item).Sum(i=>i.Quantity));
                    if(batch>0)space=(long)Int128.Min(space,Int128.Max(0,(Int128)policy.StockBatches*batch-store.Count(item)-cargo.Count(item)));
                }
                if(_shelves.Values.FirstOrDefault(s=>s.Item==item&&_buildings[s.Shop].Input==store.Id)?.Target is {} target)
                {
                    if(store.Count(item)>target.ReorderAt)return 0;
                    space=Math.Min(space,target.Units-store.Count(item)-cargo.Count(item));
                    amount=Math.Min(amount,_economy.Inventories[action.Inventory].Free(item)-target.Keep);
                }
                amount=Math.Max(0,Math.Min(space,amount));
            }
        }
        var stop = r.Plan.Stops[r.Stop];
        var remaining = stop.Actions.Skip(r.Operation).Where(x => x.Load).ToArray();
        var later = r.Plan.Stops.Skip(r.Stop+1).TakeWhile(s => s.Actions.All(a => a.Load)).ToArray();
        if (r.Plan.Split == LoadSplit.Demand)
        {
            long need = NeedVolume(action);
            long all = remaining.Sum(NeedVolume) + later.Sum(s => s.Actions.Sum(NeedVolume));
            room = all == 0 ? 0 : Math.Min(need,Math.Max(unit,room * need / all));
        }
        else
        {
            room = Itinerary.Space(r.Plan.Split,cargo.Capacity,room,later,remaining.Length);
        }
        if(Automated)
        {
            long reserve=remaining.Skip(1).Concat(later.SelectMany(s=>s.Actions)).Sum(a=>
                Math.Min(cargo.Capacity,Math.Max(1,a.Units)*_items[a.Item].UnitVolume));
            room=Math.Min(room,Math.Max(0,cargo.Capacity-cargo.Incoming-cargo.Occupied(_items)-reserve));
        }
        return origin.Fits(item,amount,unit,room);
    }

    private RouteRun NextOperation(RouteRun r, LogisticsState l)
    {
        r = r with { Work = 0, Handled = 0, Goal = 0 };
        if (r.Operation + 1 < r.Plan.Stops[r.Stop].Actions.Length)
            return r with { Operation = r.Operation + 1, State = "Handling" };
        Emit("RouteStop",r.Owner,r.Id,quantity:r.Stop+1);
        r = r with { Stop = r.Stop + 1, Operation = 0, Queued = 0, Place = 0, State = "Departure", Berth = null };
        if (r.Stop < r.Plan.Stops.Length) return r;
        if (_economy.Inventories[l.Cargo].Stock.Count != 0)
            return r with { Stop = r.Stop-1, State = "UnloadFirst", Paused = true };
        if(r.Plan.ReturnHome && r.Started!=0 && _economy.Inventories[l.Cargo].Position!=_economy.Inventories[l.Source].Position)
            return r with {Stop=r.Stop-1,State="ReturningHome",Homing=true};
        return EndTrip(r,l);
    }

    private RouteRun EndTrip(RouteRun r,LogisticsState l)
    {
        ++l.DispatchCount;
        ++l.Completed;
        CloseObservedRoute(r,true);
        Emit("RouteCompleted",r.Owner,r.Id,quantity:r.Cycles+1,money:r.Wages);
        return r with { Homing=false,Stop = 0, Cycles = r.Cycles+1, Wages = 0, Started = 0,
            State = r.Plan.Repeat && !r.Finishing ? "Departure" : "Completed" };
    }

    private RouteRun Blocked(RouteRun r, string reason) =>
        r with { Queued = 0, Place = 0, State = reason, Retry = Tick + 10, Berth = null };

    private bool RouteMove(RouteRun r, OwnedVehicle vehicle, Cell to)
    {
        var t = Traffic(vehicle.Id);
        if (!NonBlockingTraffic && HasRoadProgress(t) && !t.Path.IsDefaultOrEmpty && (t.Resume ?? t.Path[^1]) != to)
        {
            TrafficTravel(vehicle,t.Resume ?? t.Path[^1],1);
            return false;
        }
        return TrafficTravel(vehicle,to);
    }

    private void YieldBerth(RouteRun r, OwnedVehicle vehicle, Cell at)
    {
        if (NonBlockingTraffic) return;
        var current = VehicleCargo(vehicle).Position;
        if (Manhattan(at,current) >= 5 || !PublicRoadCell(current) && current != at) return;
        var safe = RoadNeighbors(current).Where(c => _map.Walkable(c) && !PublicRoadCell(c) &&
            !ReservedByOther(vehicle.Id,c) && Manhattan(c,at) > Manhattan(current,at) &&
            !_buildings.Values.Any(b => b.Position == c) && ControlCellAllowed(Body(vehicle),c))
            .OrderBy(c => c.Z).ThenBy(c => c.X).ToArray();
        if (safe.Length != 0) RouteMove(r,vehicle,safe[0]);
    }

    internal static int QueuePosition(RouteRun self,IEnumerable<RouteRun> here) =>
        1 + here.Count(x => !x.Paused && x.Queued != 0 &&
            (x.Queued < self.Queued || x.Queued == self.Queued && x.Vehicle < self.Vehicle));

    private void AdvanceItineraries()
    {
        if (_runs.Count == 0) return;
        foreach (var run in _runs.Values.OrderBy(r => r.Vehicle).ToArray())
        {
            var l = VehicleLogistics(run.Vehicle)!;
            var v = _vehicles[run.Vehicle];
            var cargo = VehicleCargo(v);
            var r = run;
            if (r.Paused) continue;
            try
            {
                long wage = CrewCost(l.Group,1);
                var account = _actors[r.Owner].Account;
                if (l.Group.Headcount < 1 || wage <= 0) r = Blocked(r,"NoDriver");
                else if (_economy.Accounts[account].Available < wage) r = Blocked(r,"NoMoney");
                else if (Tick >= r.Retry)
                {
                    var before = Traffic(v.Id);
                    var pos = cargo.Position;
                    r = RouteStep(r,l,v,cargo);
                    var after = Traffic(v.Id);
                    if (before.Progress != after.Progress || before.ProgressFraction != after.ProgressFraction ||
                        before.Steering != after.Steering || pos != VehicleCargo(v).Position ||
                        r.Work != run.Work || r.Handled != run.Handled || cargo.Occupied(_items) != VehicleCargo(v).Occupied(_items))
                    {
                        var tx = _economy.Begin(Tick);
                        tx.Pay(account,_wages,wage,"LogisticsWages");
                        tx.Commit();
                        RecordCrew(l.Group,1);
                        Emit("RouteWages",r.Owner,r.Id,money:wage);
                        r = r with { Wages = r.Wages + wage, TotalPay=Automated?r.TotalPay+wage:0 };
                    }
                }
            }
            catch (RuleViolation ex) { r = Blocked(r,ex.ReasonCode); }
            if(_town!=null)
            {
                // На повторном подъезде очередь может меняться. Срок сбрасывает только полезная работа.
                if(r.Handled!=run.Handled||r.Operation!=run.Operation||r.Stop!=run.Stop||
                    NonBlockingTraffic && r.State!="NoDestinationSpace")
                    r=r with {BlockedAt=0};
                if(r.State=="NoDestinationSpace" && r.BlockedAt==0)r=r with {BlockedAt=Tick};
                if(r.BlockedAt>0&&Tick-r.BlockedAt>=120&&!HasRoadProgress(Traffic(v.Id))&&r.State!="Completed")
                {
                    r=r with {State="ReviewDestination",Paused=true,Queued=0,Place=0,Berth=null};
                    Emit("RouteReview",r.Owner,r.Id,quantity:cargo.Occupied(_items),reason:"NoDestinationSpace");
                }
            }
            if(Automated)
            {
                r=r with {RoadUnits=_runs[v.Id].RoadUnits};
                // При частичном расчёте порт не превращается в стоянку.
                // Забираем остаток только по явно заданному возврату на базу.
                if(r.Plan.ReturnHome && r.State=="NoDemand" && cargo.Reservations.Count==0 &&
                    cargo.Stock.Count>0 && cargo.Position==ImportTerminal)
                {
                    r=r with {Homing=true,State="ReturningHome",Queued=0,Place=0,Berth=null,Retry=0,
                        Handled=0,Goal=0,Work=0};
                    Emit("RouteTurnedBack",r.Owner,r.Id,quantity:cargo.Occupied(_items));
                }
                bool stalled=r.State is "Queue" or "RetryPath" or "NoPath" or "NoDemand" or "SourceMoved" or "NotAvailable" or "NoSafeVehiclePath";
                if (NonBlockingTraffic)
                {
                    // Очередь на действующей операции может законно идти дольше 240 тиков.
                    // Основанием для пересмотра служит отказ построителя пути.
                    if (r.State=="Queue") stalled=false;
                    if (r.State=="WaitingForSafePath" && _bypasses.Count==0 &&
                        !_roadWorks.Values.Any(w=>w.Batch!=null)) stalled=true;
                }
                long since=stalled ? run.IdleSince==0?Tick:run.IdleSince : 0;
                r=r with { IdleSince=since };
                if(since>0&&Tick-since>=240&&!HasRoadProgress(Traffic(v.Id))&&
                    (!NonBlockingTraffic || !IsSteering(Traffic(v.Id))))
                {
                    if (NonBlockingTraffic) CancelTrafficRoute(v.Id);
                    r=r with {Paused=true,State="ReviewRoute",Queued=0,Place=0,Berth=null};
                    Emit("RouteReview",r.Owner,r.Id,reason:run.State);
                }
            }
            if(RouteMeasured!=null)
            {
                if(r.State=="Handling" && run.State!="Handling")ReadRoute(r,VehicleCargo(v),"Arrival");
                if(r.Paused || run.Cycles!=r.Cycles || r.State=="Completed")
                    ReadRoute(run with { TotalPay=r.TotalPay,RoadUnits=r.RoadUnits },VehicleCargo(v),
                        r.Paused?r.State:run.Cycles!=r.Cycles?"End":"Returned");
            }
            l.Reason = r.State;
            if (r.State == "Completed")
            {
                if(SupplyProfile!=null)Emit("HaulClosed",r.Owner,r.Id,quantity:r.DeliveredVolume,money:r.TotalPay,
                    reason:r.RoadUnits.ToString(System.Globalization.CultureInfo.InvariantCulture));
                l.Enabled = false;
                _runs.Remove(v.Id);
            }
            else _runs[v.Id] = r;
        }
    }

    private RouteRun RouteStep(RouteRun r, LogisticsState l, OwnedVehicle vehicle, Inventory cargo)
    {
        var stop = r.Plan.Stops[r.Stop];
        var action = stop.Actions[r.Operation];
        if(r.Homing)
        {
            var home=_economy.Inventories[l.Source].Position;
            if(cargo.Position!=home || HasRoadProgress(Traffic(vehicle.Id)))
                if(!RouteMove(r,vehicle,home))return r with {State="ReturningHome"};
            if(cargo.Stock.Count==0)return EndTrip(r,l);
            // Уплаченные клиентом товары и груз из иных точек не смешиваем
            // с выпуском завода. На обратной разгрузке действуют обычные нормы.
            var origin=_economy.Inventories[l.Source];
            string item=action.Item;
            if(action.Inventory!=0 || action.Load || cargo.Stock.Count!=1 || cargo.Free(item)==0 ||
                !r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Load && a.Item==item && a.Inventory==origin.Id)))
                return r with {Paused=true,State="UnloadFirst",Homing=false};
            long size=_items[item].UnitVolume;
            long room=origin.Capacity-origin.Occupied(_items)-origin.Incoming;
            long amount=cargo.Fits(item,cargo.Free(item),size,room);
            if(amount==0)return r with {Paused=true,State="UnloadFirst",Homing=false};
            var unloading=VolumeWork.Advance(r.Work,MinimumFreightHandling(l),size,amount);
            if(unloading.Units>0)
            {
                var tx=_economy.Begin(Tick);
                tx.MoveStock(cargo.Id,origin.Id,item,unloading.Units);
                tx.Commit();
                Emit("RouteReturned",r.Owner,r.Id,item,unloading.Units);
            }
            if(VehicleCargo(vehicle).Stock.Count!=0)return r with {State="ReturningHome",Work=unloading.Remainder};
            CloseObservedRoute(r,false);
            return r with {State="Completed",Homing=false,Work=0};
        }
        long unit = _items[action.Item].UnitVolume;
        if (r.Finishing && Policy?.Development?.FlexibleRotation == true && !r.Homing &&
            !HasRoadProgress(Traffic(vehicle.Id)) && cargo.Stock.Count==0)
        {
            CancelTrafficRoute(vehicle.Id);
            CloseObservedRoute(r,false);
            return r with {State="Completed"};
        }
        if (r.Finishing && Policy?.Development?.FlexibleRotation == true && !action.Load &&
            cargo.Count(action.Item)==0 && !HasRoadProgress(Traffic(vehicle.Id))) return NextOperation(r,l);
        if (action.Purchase==null && !PermittedStop(r.Owner,action))
        {
            // Адрес уже оплаченного входящего груза сохраняется после смены рецепта.
            // Чужое помещение или демонтируемый объект по-прежнему недоступны.
            if(SupplyProfile==null || action.Load || cargo.Free(action.Item)==0 ||
                !PermittedStop(r.Owner,action,l,r.Plan))return Blocked(r,"NotAvailable");
        }
        if (cargo.Reservations.Count > 0) return r with { State = "SalePending" };
        if (r.State == "SalePending")
        {
            if(Automated&&cargo.Free(action.Item)>0)return Blocked(r,"NoDemand");
            return NextOperation(r,l);
        }
        if(SupplyProfile!=null && r.Started==0 && r.Stop==0 && cargo.Stock.Count==0 && !r.Finishing)
        {
            string reason="AwaitingStock";
            bool any=false;
            for(int i=0;i<r.Plan.Stops.Length && !any;i++)
                for(int j=0;j<r.Plan.Stops[i].Actions.Length && !any;j++)
                {
                    var candidate=r.Plan.Stops[i].Actions[j];
                    if(!candidate.Load)continue;
                    var point=r with {Stop=i,Operation=j};
                    if(candidate.Purchase!=null)
                    {
                        var test=PurchaseLimit(point,cargo,candidate,cargo.Capacity);
                        reason=test.Reason;
                        if(reason=="TargetReached")r=r with {Refilling=r.Refilling&~OrderFlag(point)};
                    }
                    any=RouteLimit(point,cargo,candidate)>0;
                }
            if(!any)return r with {State=reason,Retry=Tick+5,WaitingSince=0};
        }
        if(r.Started==0&&r.Stop==0&&!(r.Finishing && Policy?.Development?.FlexibleRotation==true)&&r.Plan.Dispatch is {} policy&&cargo.Occupied(_items)==0)
        {
            long available=0;
            bool urgent=false;
            bool missingRequired=false;
            for(int i=0;i<r.Plan.Stops.Length;i++)
            {
                var actions=r.Plan.Stops[i].Actions;
                if(actions.Any(a=>!a.Load))break;
                for(int j=0;j<actions.Length;j++)
                {
                    var a=actions[j];
                    long load=RouteLimit(r with {Stop=i,Operation=j},cargo,a);
                    if(load<=0)
                    {
                        if(!a.Optional)missingRequired=true;
                        continue;
                    }
                    available+=load*_items[a.Item].UnitVolume;
                    if(policy.Urgent&&r.Plan.Stops.Skip(i+1).SelectMany(s=>s.Actions).Any(t=>!t.Load&&t.Item==a.Item&&
                        _enterprises.Values.Any(e=>e.Input==t.Inventory&&e.Enabled&&e.Recipe.Ingredients.Any(m=>
                            m.ItemId==a.Item&&_economy.Inventories[e.Input].Free(a.Item)<m.Quantity))))urgent=true;
                }
            }
            long start=r.WaitingSince==0?Tick:r.WaitingSince;
            bool small=available*100<cargo.Capacity*policy.MinimumPercent;
            if(available==0 && SupplyProfile==null || (missingRequired||small)&&!urgent&&Tick-start<policy.WaitTicks)
            {
                if(r.Cycles>0&&r.Plan.Stops[^1].Actions[0].Inventory==0&&
                    (cargo.Position==ImportTerminal||HasRoadProgress(Traffic(vehicle.Id))))
                    RouteMove(r,vehicle,StopCell(r));
                return r with {State=available==0?"AwaitingStock":"GroupingCargo",WaitingSince=available==0 && SupplyProfile==null?0:start,Retry=Tick+5};
            }
            if(small&&urgent)Emit("UrgentDispatch",r.Owner,r.Id,quantity:available);
            r=r with {WaitingSince=0,EmergencyTrips=r.EmergencyTrips+(small&&urgent?1:0)};
        }
        if (r.State == "Departure" || r.Started == 0)
        {
            // Не отправляем пустую машину на выгрузку пропущенного обратного груза.
            bool useful = stop.Actions.Select((a,i) => RouteLimit(r with { Operation = i },cargo,a)).Any(q => q > 0);
            if (!useful)
            {
                if(SupplyProfile!=null)return NextOperation(r with {Operation=stop.Actions.Length-1},l);
                if (r.Stop == 0 && !r.Plan.Stops.Skip(1).TakeWhile(s => s.Actions.All(a => a.Load))
                    .SelectMany(s => s.Actions).Any(a => _economy.Inventories[a.Inventory].Free(a.Item) > 0))
                    return r with { State = "GroupingCargo", Retry = Tick+10 };
                if (r.Stop == 0 || stop.Actions.All(a => !a.Load || a.Optional ||
                    _counters.ContainsKey(a.Inventory) || _economy.Inventories[a.Inventory].Free(a.Item) == 0))
                    return NextOperation(r with { Operation = stop.Actions.Length-1 },l);
            }
            if(RouteMeasured!=null)ReadRoute(r,cargo,"Departure");
            Emit("RouteDeparture",r.Owner,r.Id,quantity:cargo.Occupied(_items),money:cargo.Capacity,reason:vehicle.Id.ToString());
            r = r with { State = "Moving", Started = r.Started == 0 ? Tick : r.Started };
        }
        // Собственник мог забрать оплаченную партию лично после выезда машины.
        // Пустой пункт больше не даёт пропуска на чужой участок. Завершаем
        // начатый манёвр и пропускаем только эту погрузку, сохраняя остальной рейс.
        if (NonBlockingTraffic && SupplyProfile!=null && action.Load && action.Purchase==null &&
            r.Handled==0 && _counters.ContainsKey(action.Inventory) &&
            _economy.Inventories[action.Inventory].Count(action.Item)==0 &&
            !HasRoadProgress(Traffic(vehicle.Id)) && !IsSteering(Traffic(vehicle.Id)))
        {
            CancelTrafficRoute(vehicle.Id);
            Emit("MovementRecovered",r.Owner,vehicle.Id,action.Item,reason:"PickupExhausted");
            return NextOperation(r,l);
        }
        if(SupplyProfile!=null && !HasRoadProgress(Traffic(vehicle.Id)) && action.Load &&
            (r.Finishing || action.Purchase!=null && RouteLimit(r,cargo,action)==0))
            return NextOperation(r,l);
        if (_equipment.Values.Any(m => m.Storage == action.Inventory && m.Motion != null)) return Blocked(r,"EquipmentBusy");
        var at = StopCell(action);
        var target = r.Berth ?? (action.Inventory != 0 && SideLoading(vehicle.Id,action.Inventory) ?
            FreightPickup(l,_economy.Inventories[action.Inventory],cargo.Position) : at);
        if (Manhattan(target,at) > 1) return Blocked(r,"SourceMoved");
        if (Manhattan(cargo.Position,at) <= 4)
        {
            if (r.Queued == 0) r = r with { Queued = Tick };
            int place = QueuePosition(r,_runs.Values.Where(x => x.Queued != 0 && StopCell(x) == at));
            if (place > 1)
            {
                YieldBerth(r,vehicle,at);
                return r with { Place = place, State = "Queue" };
            }
            if (r.State != "Queue" && Tick - r.Queued > 120 && cargo.Position != target)
                return Blocked(r,"RetryPath");
            r = r with { Place = 1 };
        }
        if (cargo.Position != target || HasRoadProgress(Traffic(vehicle.Id)))
        {
            bool arrived = RouteMove(r,vehicle,target);
            return r with { Berth = target, State = arrived ? "Handling" : Traffic(vehicle.Id).Reason };
        }
        long limit = r.Goal == 0 || action.Purchase!=null ? RouteLimit(r,cargo,action) : r.Goal - r.Handled;
        if(SupplyProfile!=null && (action.Purchase!=null || action.Inventory!=0 &&
            (r.Work>=unit || (action.Load?LoadSource(action):cargo).Packed(action.Item,"")>0)))
            return PurchaseOrLoadGroup(r,l,cargo,action,limit);
        if (action.Load)
        {
            long available=_economy.Inventories[action.Inventory].Free(action.Item);
            // Между квантами погрузки владелец мог взять товар или изменить неснижаемый остаток.
            if(Automated&&r.Goal!=0&&r.Plan.Stops.Skip(r.Stop+1).SelectMany(s=>s.Actions)
                .FirstOrDefault(a=>!a.Load&&a.Item==action.Item) is {} next &&
                _shelves.Values.FirstOrDefault(s=>s.Item==action.Item&&_buildings[s.Shop].Input==next.Inventory)?.Target is {} targetStock)
                available=Math.Max(0,available-targetStock.Keep);
            limit=Math.Min(limit,available);
        }
        else limit = Math.Min(limit,cargo.Free(action.Item));
        if (limit == 0)
        {
            if (SupplyProfile==null && action.Load && r.Handled == 0 && !action.Optional && stop.Actions.Length == 1 &&
                r.Plan.Stops.Count(s => s.Actions.Any(a => a.Load)) == 1)
            {
                YieldBerth(r,vehicle,at);
                return Blocked(r,"GroupingCargo");
            }
            return NextOperation(r,l);
        }
        if (action.Inventory == 0) return RouteExport(r,cargo,action,limit);
        var store = _economy.Inventories[action.Inventory];
        var destination = action.Load ? cargo : store;
        var source = action.Load ? store : cargo;
        long space = destination.Capacity - destination.Occupied(_items) - destination.Incoming;
        // Для уже принятого рейса разрешён старый адрес после смены рецепта.
        // Сохраняем место для нового комплекта. Погрузка и новые планы льготы не получают.
        if (!action.Load) space = ProductionInputRoom(store.Id,action.Item,space,
            r.Finishing && SupplyProfile?.FinishAcceptedLoads==true);
        if (space < unit)
        {
            YieldBerth(r,vehicle,at);
            return Blocked(r,"NoDestinationSpace");
        }
        long goal = r.Goal == 0 ? limit : r.Goal;
        var work = VolumeWork.Advance(r.Work,MinimumFreightHandling(l),unit,Math.Min(limit,space/unit));
        if (work.Units > 0)
        {
            var tx = _economy.Begin(Tick);
            tx.MoveStock(source.Id,destination.Id,action.Item,work.Units);
            tx.Commit();
            RecordCollection(source.Id,action.Item,work.Units);
            Emit(action.Load ? "RouteLoaded" : "RouteUnloaded",r.Owner,r.Id,action.Item,work.Units,reason:store.Id.ToString());
            if (!action.Load) ObserveUnload(r,store.Id,action.Item,work.Units);
            if(Automated&&!action.Load)r=r with {DeliveredVolume=r.DeliveredVolume+work.Units*unit};
            if (!action.Load && _shelves.Values.Any(s => _buildings[s.Shop].Input == store.Id && s.Item == action.Item))
                Emit("ShelfReplenished",r.Owner,store.Id,action.Item,work.Units);
        }
        r = r with { Handled = r.Handled+work.Units, Work = work.Remainder, Goal = goal,
            State = action.Load ? _counters.ContainsKey(store.Id) ? "Collecting" : "Loading" : "Unloading" };
        return r.Handled == goal ? NextOperation(r,l) : r;
    }

    private RouteRun RouteExport(RouteRun r, Inventory cargo,CargoAction action,long limit)
    {
        var offer = CurrentOrders().Where(o => o.Definition.ItemId == action.Item && o.CreatedTick < Tick &&
            o.Remaining > 0 && !o.Requests.ContainsKey(r.Owner)&&(!Automated||!o.SupplyRequests.ContainsKey(r.Owner))).OrderByDescending(o => o.Definition.UnitPriceMinor)
            .ThenBy(o => o.Definition.Id).FirstOrDefault();
        if (offer == null) return Blocked(r,"NoDemand");
        long quantity = Math.Min(limit,offer.Remaining);
        RequireProvincialSale(r.Owner,action.Item,quantity);
        string id = $"route-sale-{r.Id}-{Tick}";
        var tx = _economy.Begin(Tick);
        tx.ReserveStock(cargo.Id,id,action.Item,quantity);
        tx.Commit();
        offer.Requests.Add(r.Owner,new(r.Owner,cargo.Id,quantity,id,id));
        offer.Cutoff ??= Math.Min(offer.ExpiresAtTick ?? long.MaxValue,Tick+_config.TradeWindowTicks);
        Emit("CapitalSaleRequested",r.Owner,offer.Definition.Id,action.Item,quantity,command:id);
        return r with { State = "SalePending" };
    }
}
