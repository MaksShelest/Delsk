using System.Collections.Immutable;

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private void StartRoadMove(ActorState actor,OwnedVehicle vehicle,CommandEnvelope c)
    {
        RequireIdle(actor);
        if(ServiceHandlingVehicle(vehicle.Id)||RoadVehicleWorking(vehicle.Id)||VehicleTransferring(vehicle.CargoInventory.Value)||vehicle.Installation is not null)throw new RuleViolation("VehicleBusy");
        var state=Traffic(vehicle.Id);if(HasRoadProgress(state)||IsSteering(state))throw new RuleViolation("VehicleMoving");
        var path=VehiclePath(vehicle,c.Action.Target);CancelTrafficRoute(vehicle.Id);
        actor.HeadingX=actor.HeadingZ=0;
        if(path.Length==1)return;
        actor.Job=new(_nextId++,"Move",Tick,checked(Tick+(UsesAcceleratedMovement?PathTicks(path,Model(vehicle.ModelId),new(vehicle.FacingX,vehicle.FacingZ)):path.Length*10L)),path,"",0,"",c.CommandId);
        Emit("MovementStarted",actor.Id,actor.Job.Id,command:c.CommandId);
    }
    private void AdvanceRoadMove(ActorState actor,OwnedVehicle vehicle,PersonalJob job)
    {
        bool arrived=false;
        try
        {
            arrived=ExecutingService(vehicle.Id) is not null
                ? ServiceTrafficTravel(vehicle,job.Path[^1]) : TrafficTravel(vehicle,job.Path[^1]);
        }
        catch (RuleViolation ex)
        {
            var t=Traffic(vehicle.Id);
            // Между приёмом MoveTo и первым шагом могло исчезнуть право въезда.
            // До первого построения нет WaitingSince, поэтому старый таймер не срабатывал.
            if (NonBlockingTraffic && ex.ReasonCode=="NoSafeVehiclePath" &&
                !HasRoadProgress(t) && !IsSteering(t) && ExecutingService(vehicle.Id) is null &&
                !ControlCellAllowed(Body(vehicle),job.Path[^1]))
            {
                CancelTrafficRoute(vehicle.Id);
                StopBlockedMovement(actor,job,ex.ReasonCode);
                return;
            }
            _traffic[vehicle.Id]=t with{Reason=ex.ReasonCode};
        }
        // The job is an intention; the persisted traffic trajectory is its actual physical progress.
        job.CompletionTick=checked(Tick+(UsesAcceleratedMovement?Math.Max(1,RoadRemainingTicks(Traffic(vehicle.Id),FindBody(vehicle.Id)!)):1));
        if (!arrived)
        {
            var traffic = Traffic(vehicle.Id);
            if (UsesFreeVehicleControl && traffic.WaitingSince > 0 && !HasRoadProgress(traffic) &&
                !IsSteering(traffic) && ExecutingService(vehicle.Id) is null &&
                traffic.Reason == "WaitingForSafePath" &&
                (!NonBlockingTraffic || !_roadWorks.Values.Any(w=>w.Batch!=null) && _bypasses.Count==0) &&
                Tick-traffic.WaitingSince >= RetryWindow(job.Path[^1],job.CompletionTick-Tick))
            {
                CancelTrafficRoute(vehicle.Id);
                StopBlockedMovement(actor,job,"NoSafeVehiclePath");
            }
            return;
        }
        _completedPersonalJobs.Add(job.Id);actor.Job=null;
        Emit("MovementArrived",actor.Id,job.Id,command:job.CommandId);
    }
    private long RoadRemainingTicks(TrafficVehicle t,RoadBody v)
    {
        long time=0;
        if(UsesFreeVehicleControl&&t.Path.Length>t.Index)
        {
            var heading=new Cell(v.FacingX,v.FacingZ);
            if(t.Steering is {TurnQuanta:>0} s)
            {var end=BearingVector(s.TurnFrom+s.TurnDelta);heading=new(Math.Sign(end.X),Math.Sign(end.Z));time=checked((s.TurnQuanta-s.TurnQuantum)*(long)MotionTimeScale/10);}
            time=checked(time+VehicleControlRules.PathTurnQuanta(t.Path.Skip(t.Index).ToArray(),c=>RoadLevel(c)>0,c=>RoadBodySpeed(c,c,v),heading,Movement.Percent)*MotionTimeScale/10);
        }
        for(int n=t.Index;n<t.Path.Length-1;n++)
        {
            long remaining=n==t.Index?(800L-t.Progress)*MotionTimeScale-t.ProgressFraction:(800L*MotionTimeScale);
            long rate=RoadMotionRate(RoadBodySpeed(t.Path[n],t.Path[n+1],v));time=checked(time+(remaining+rate-1)/rate);
        }
        return Movement.WholeTicks(time);
    }
    private static bool HasRoadProgress(TrafficVehicle t)=>t.Progress!=0||t.ProgressFraction!=0;
    private TrafficVehicle Traffic(long vehicle)
    {
        if(!_traffic.TryGetValue(vehicle,out var t))
        {
            t=new(vehicle,[],StoppedSince:Tick,Priority:(long)(_roadRandom!.Next()&long.MaxValue));_traffic.Add(vehicle,t);
            if(_equipment.TryGetValue(vehicle,out var equipment))Emit("EquipmentTrafficRegistered",equipment.Owner,equipment.Id,reason:equipment.Position.X+","+equipment.Position.Z);
        }
        return t;
    }
    private void CancelTrafficRoute(long vehicle)
    {
        var t=Traffic(vehicle);if(HasRoadProgress(t)||IsSteering(t))throw new RuleViolation("VehicleMoving");
        _traffic[vehicle]=t with{Path=[],Index=0,Progress=0,WaitingSince=0,Resume=null,YieldTo=0,Reason="Parked"};
    }
    private Cell[] PublicCorridorPath(Cell source,Cell target,Func<Cell,bool> allow)
        => FindRoadPath(source,target,c=>PublicRoadCell(c)&&allow(c),c=>1);
    private Cell[] FindRoadPath(Cell source,Cell target,Func<Cell,bool> allow,Func<Cell,int> cost)
    {
        var queue=new PriorityQueue<Cell,(long,int)>();var distances=new Dictionary<Cell,long>{{source,0}};
        var previous=new Dictionary<Cell,Cell>();int ordinal=0;queue.Enqueue(source,(0,ordinal++));
        while(queue.TryDequeue(out var cell,out var priority))
        {
            if(priority.Item1!=distances[cell])continue;
            if(cell==target){var path=new List<Cell>{cell};while(cell!=source){cell=previous[cell];path.Add(cell);}path.Reverse();return path.ToArray();}
            foreach(var next in RoadNeighbors(cell))
            {
                if(!allow(next))continue;long distance=checked(priority.Item1+cost(next));
                if(distances.TryGetValue(next,out var old)&&old<=distance)continue;
                distances[next]=distance;previous[next]=cell;queue.Enqueue(next,(distance,ordinal++));
            }
        }
        return [];
    }
    // Отсутствие поля в сохранённой конфигурации оставляет прежнюю физику.
    private bool NonBlockingTraffic => _config.Economy?.NonBlockingTraffic == true;
    private bool WorkBlocks(long vehicle,Cell cell)=>_roadWorks.Values.Any(w=>w.Vehicle!=vehicle&&w.Batch?.Cell==cell);
    private bool ReservedByOther(long vehicle,Cell cell)=>!NonBlockingTraffic&&(TurnReservedByOther(vehicle,cell)||UsesFreeVehicleControl&&PedestrianAt(cell,FindBody(vehicle)?.Driver??0)||RoadBodies().Any(v=>v.Id!=vehicle&&VehicleCargo(v).Position==cell&&!ShareRoadCell(vehicle,v.Id,cell))||
        _dealerStock.Any(v=>v.Position==cell)||_traffic.Values.Any(t=>t.VehicleId!=vehicle&&HasRoadProgress(t)&&t.Index<t.Path.Length-1&&t.Path[t.Index+1]==cell&&!ShareRoadCell(vehicle,t.VehicleId,cell)));
    private Cell[] VehiclePath(OwnedVehicle v,Cell target,bool avoidVehicles=false)=>VehiclePath(Body(v),target,avoidVehicles);
    private Cell[] VehiclePath(RoadBody v,Cell target,bool avoidVehicles=false,bool preview=false,Cell? blocked=null)
    {
        var source=VehicleCargo(v).Position;if(!preview)Traffic(v.Id);
        // Геометрия и права за время одного поиска не меняются. Маршрут не выдаёт бронь.
        bool corridorOnly = _corridorCells.Contains(source) && _corridorCells.Contains(target);
        var restricted = new HashSet<Cell>();
        if (UsesFreeVehicleControl)
        {
            foreach (var plot in _plots.Values)
                if (plot.Owner is {} owner && owner!=v.Owner.Value && !AuthorizedVehicleStop(v,plot.Definition.Position))
                    restricted.Add(plot.Definition.Position);
            foreach (var site in _resources.Values)
                if (!site.Rules.Public && site.Owner!=v.Owner.Value && !(site.Tenant==v.Owner.Value && Tick<site.LeaseUntil))
                    restricted.Add(site.Definition.Position);
            if (!NonBlockingTraffic)
            {
                foreach (var item in _dealerStock)
                    if (EquipmentStockAt(item.Position)) restricted.Add(item.Position);
                foreach (var other in _vehicles.Values)
                    if (other.Id!=v.Id && StationaryExtractor(other)) restricted.Add(VehicleCargo(other).Position);
            }
        }
        var allowed = new Dictionary<Cell,bool>();
        bool Allow(Cell c)
        {
            if (allowed.TryGetValue(c,out bool known)) return known;
            if (c==blocked || !_map.Walkable(c) || restricted.Contains(c) || WorkBlocks(v.Id,c) ||
                avoidVehicles && ReservedByOther(v.Id,c)) return allowed[c]=false;
            bool road = PublicRoadCell(c);
            return allowed[c]=(!corridorOnly || road) &&
                (road || c==source || c==target || !_roadWorks.Values.Any(w=>w.Batch is {} batch && Manhattan(c,batch.Cell)<=2)) &&
                !_bypasses.Any(b=>b.Closing && b.Path.Skip(1).SkipLast(1).Contains(c) && c!=source && !b.Users.Contains(v.Id));
        }
        int Cost(Cell c)=>RoadLevel(c)>0?80/SurfaceLimit(c)+1:12;
        var path=UsesAcceleratedMovement?RouteSearch.FindOriented(source,target,Allow,(a,b)=>Movement.EdgeTime(RoadBodySpeed(a,b,v)),c=>MayTurn(v,c),new(v.FacingX,v.FacingZ),UsesFreeVehicleControl?(c,old,direction)=>old!=new Cell(0,0)&&old!=direction?VehicleControlRules.TurnQuanta(RoadBodySpeed(c,c,v),RoadLevel(c)>0,direction.X==-old.X&&direction.Z==-old.Z,Movement.Percent)*MotionTimeScale/10:0:null):FindRoadPath(source,target,Allow,Cost);
        if(path.Length==0)throw new RuleViolation("NoSafeVehiclePath");
        return path;
    }
    private bool MayTurn(OwnedVehicle v,Cell cell)=>MayTurn(Body(v),cell);
    private bool MayTurn(RoadBody v,Cell cell)=>UsesFreeVehicleControl||!PublicRoadCell(cell)||_config.Layout!.TurnCells.Contains(cell)||
        !_config.Layout.RoadCenterCells.Contains(cell)||RoadNeighbors(cell).Count(c=>RoadLevel(c)>0)>=3;
    private void TurnVehicle(ActorState actor,CommandEnvelope c)
    {
        RequireIdle(actor);var v=OwnVehicle(actor,c.Action.VehicleId);RequireActionLocation(actor,c.Action);
        if(UsesFreeVehicleControl)
        {
            if(v.Driver!=actor.Id||HasRoadProgress(Traffic(v.Id))||IsSteering(Traffic(v.Id)))throw new RuleViolation("VehicleMoving");
            actor.HeadingX=-v.FacingX;actor.HeadingZ=-v.FacingZ;return;
        }
        if(Roads is null||v.Driver!=actor.Id||!MayTurn(v,actor.Position)||HasRoadProgress(Traffic(v.Id))||
            RoadNeighbors(actor.Position).All(c=>!_map.Walkable(c)||ReservedByOther(v.Id,c)))throw new RuleViolation("NoFreeTurn");
        actor.FacingX=-v.FacingX;actor.FacingZ=-v.FacingZ;actor.HeadingX=actor.HeadingZ=0;
        SyncDrivenVehicle(actor);Emit("VehicleTurned",actor.Id,v.Id,command:c.CommandId);
    }
    private bool TrafficTravel(OwnedVehicle vehicle,Cell target,int quanta=10,bool quotaAlreadyCounted=false,bool manual=false)=>TrafficTravel(Body(vehicle),target,quanta,quotaAlreadyCounted,manual);
    private bool TrafficTravel(RoadBody vehicle,Cell target,int quanta=10,bool quotaAlreadyCounted=false,bool manual=false)
    {
        var t=Traffic(vehicle.Id);var at=VehicleCargo(vehicle).Position;
        bool finishEdge = NonBlockingTraffic && HasRoadProgress(t) && t.Path[^1]!=target;
        if(at==target&&!HasRoadProgress(t)&&(!NonBlockingTraffic||!IsSteering(t))){_traffic[vehicle.Id]=t with{Path=[],Index=0,Reason="Arrived",WaitingSince=0};return true;}
        bool finishTurn = NonBlockingTraffic && IsSteering(t) && !t.Path.IsDefaultOrEmpty && t.Path[^1]!=target;
        if(!finishTurn && !finishEdge && (t.Path.IsDefaultOrEmpty||(t.Resume??t.Path[^1])!=target))
        {
            if(HasRoadProgress(t))return false;
            t=t with{Path=[..VehiclePath(vehicle,target)],Index=0,Reason="Moving",Resume=null,YieldTo=0};_traffic[vehicle.Id]=t;
        }
        for(int q=0;q<quanta;q++)
        {
            long timeLeft=MotionTimeScale/TravelQuantaPerTick;bool chargeQuota=true;int transitions=0;
            do
            {
            t=Traffic(vehicle.Id);at=VehicleCargo(vehicle).Position;
            long stamp=_stepping?Tick:Tick+1;
            if(!quotaAlreadyCounted&&chargeQuota)
            {
                if(t.AdvancedTick==stamp&&t.AdvancedQuanta>=TravelQuantaPerTick)return false;
                t=t with{AdvancedTick=stamp,AdvancedQuanta=t.AdvancedTick==stamp?t.AdvancedQuanta+1:1};_traffic[vehicle.Id]=t;
            }
            chargeQuota=false;
            if(t.Index>=t.Path.Length-1)
            {
                if(t.Resume is {} resume)
                {
                    var other=FindBody(t.YieldTo);
                    long since = t.WaitingSince == 0 ? Tick : t.WaitingSince;
                    bool passing = other is not null && _traffic.TryGetValue(other.Id,out var priority) &&
                        priority.Index < priority.Path.Length-1 &&
                        (Manhattan(VehicleCargo(other).Position,at)<3 || priority.Path.Skip(priority.Index).Contains(t.Path[0]));
                    if (passing && (Tick-since < Roads!.WarningTicks || !RetryAt(Tick-since)) ||
                        !passing && t.Reason=="WaitingForSafePath" && !RetryAt(Tick-since))
                    {
                        _traffic[vehicle.Id] = t with { Reason="YieldingInBay",WaitingSince=since };
                        return false;
                    }
                    _traffic[vehicle.Id] = t with { WaitingSince=since };
                    if (!Redirect(vehicle,resume,avoidTraffic:passing)) return false;
                    continue;
                }
                return at==target;
            }
            var next=t.Path[t.Index+1];int dx=next.X-at.X,dz=next.Z-at.Z;
            // The directed edge and the retained bearing identify a reverse even
            // after loading midway. No second route, position or speed is needed.
            bool reverse=UsesFreeVehicleControl && dx==-vehicle.FacingX && dz==-vehicle.FacingZ;
            if(UsesFreeVehicleControl&&!HasRoadProgress(t))
            {
                if (!ControlCellAllowed(vehicle,next))
                {
                    if (manual) _traffic[vehicle.Id]=t with{Reason="ObstacleBraking"};
                    else BlockedApproach(vehicle,target,next,"ObstacleBraking");
                    return false;
                }
                if((IsSteering(t)||dx!=vehicle.FacingX||dz!=vehicle.FacingZ))
                {
                    if(timeLeft<MotionTimeScale/TravelQuantaPerTick)break;
                    AdvanceSteering(vehicle,dx,dz);
                    if (finishTurn && !IsSteering(Traffic(vehicle.Id)))
                    {
                        CancelTrafficRoute(vehicle.Id);
                        Emit("MovementRecovered",vehicle.Owner.Value,vehicle.Id,reason:"TurnTargetChanged");
                        return false;
                    }
                    if (manual || Traffic(vehicle.Id).Reason!="TurnSpaceOccupied")
                    {
                        vehicle=FindBody(vehicle.Id)!;
                        break;
                    }
                    // A wide body can enter a private cul-de-sac nose first but
                    // cannot sweep through its neighbours. Only back out straight,
                    // centred, off the road, before a turn has begun. The ordinary
                    // checks below still reserve both cells and consume travel time.
                    if (!reverse || !WideBody(vehicle) || IsSteering(t) ||
                        RoadLevel(at)!=0 || RoadLevel(next)!=0 ||
                        Steering(vehicle,t) is not { LaneX:0,LaneZ:0 })
                    {
                        BlockedApproach(vehicle,target,next,"TurnSpaceOccupied");
                        return false;
                    }
                }
            }
            if(UsesFreeVehicleControl&&timeLeft==MotionTimeScale/TravelQuantaPerTick)
            {timeLeft=AlignLane(vehicle,timeLeft);t=Traffic(vehicle.Id);if(timeLeft==0)break;}
            if(!HasRoadProgress(t)&&_bypasses.Any(b=>b.Closing&&b.Path.Skip(1).SkipLast(1).Contains(next)&&!b.Users.Contains(vehicle.Id)))
            {TryReplan(vehicle,target);return false;}
            if(!HasRoadProgress(t)&&(WorkBlocks(vehicle.Id,next)||ReservedByOther(vehicle.Id,next)||!NonBlockingTraffic&&NarrowEntryBlocked(vehicle.Id,at,next)))
            {
                long since=t.WaitingSince==0?Tick:t.WaitingSince;
                _traffic[vehicle.Id]=t with{WaitingSince=since,Reason=WorkBlocks(vehicle.Id,next)?"PaverBypass":"TrafficWaiting"};
                if(!NonBlockingTraffic&&UsesFreeVehicleControl&&(manual||Tick-since<2)&&RoadBodies().Any(other=>other.Id!=vehicle.Id&&
                    (VehicleCargo(other).Position==next||_traffic.TryGetValue(other.Id,out var pending)&&HasRoadProgress(pending)&&pending.Index<pending.Path.Length-1&&pending.Path[pending.Index+1]==next)&&
                    OpposingLaneBodies(vehicle.Id,other.Id,next)&&(LaneReservation(other.Id)!=0||other.Driver!=0||
                    _traffic.TryGetValue(other.Id,out var aligning)&&(HasRoadProgress(aligning)||aligning.Index<aligning.Path.Length-1))))break;
                if(UsesFreeVehicleControl&&manual)return false;
                if(WorkBlocks(vehicle.Id,next))TryReplan(vehicle,target);
                else if (RetryAt(Tick-since) ||
                    Tick==since && (_dealerStock.Any(s=>s.Position==next) ||
                        RoadBodies().Any(v=>v.Id!=vehicle.Id && VehicleCargo(v).Position==next &&
                            (!_traffic.TryGetValue(v.Id,out var moving) ||
                            moving.Index>=moving.Path.Length-1 && moving.Resume is null))))
                {
                    if (!Redirect(vehicle,target,avoidTraffic:true))
                        TryTrafficYield(vehicle,target,next,NarrowBlockingVehicle(vehicle.Id,at,next));
                }
                else TryTrafficYield(vehicle,target,next,NarrowBlockingVehicle(vehicle.Id,at,next));
                return false;
            }
            if(!HasRoadProgress(t)&&dx==-vehicle.FacingX&&dz==-vehicle.FacingZ&&!MayTurn(vehicle,at))
            {if(!TryForwardTurn(vehicle,target)){_traffic[vehicle.Id]=t with{Reason="NoFreeTurn"};return false;}continue;}
            int speed=RoadBodySpeed(at,next,vehicle);int progress=checked(t.Progress+speed),fraction=0;
            if(UsesAcceleratedMovement)
            {
                long need=checked((800L-t.Progress)*MotionTimeScale-t.ProgressFraction),rate=RoadMotionRate(speed);
                long spent=Math.Min(timeLeft,(need+rate-1)/rate);timeLeft-=spent;
                long total=Math.Min((800L*MotionTimeScale),checked(t.Progress*(long)MotionTimeScale+t.ProgressFraction+spent*rate));
                progress=(int)(total/MotionTimeScale);fraction=(int)(total%MotionTimeScale);
            }
            AccrueRoadTravel(vehicle,at,Math.Min(progress,800)-t.Progress);
            for(int i=0;i<_bypasses.Count;i++)
            {
                var b=_bypasses[i];if(!b.Closing&&!b.Users.Contains(vehicle.Id)&&b.Path.Skip(1).SkipLast(1).Contains(next))
                    _bypasses[i]=b with{Users=[..b.Users.Append(vehicle.Id).Order()]};
            }
            if (!reverse)
            {
                vehicle=vehicle with{FacingX=dx,FacingZ=dz};
                SetBodyFacing(vehicle,dx,dz);
                t=Traffic(vehicle.Id);
            }
            if(progress>=800)
            {
                // Меняем положение только после полного физического прохождения ребра.
                progress-=800;VehicleCargo(vehicle).Position=next;
                if(_equipment.TryGetValue(vehicle.Id,out var equipment))equipment.Position=next;
                Emit("TrafficCellEntered",vehicle.Owner.Value,vehicle.Id,quantity:speed,reason:at.X+","+at.Z+">"+next.X+","+next.Z);
                if(vehicle.Driver!=0)
                {
                    var actor=_actors[vehicle.Driver];actor.Position=next;actor.OffsetX=actor.OffsetZ=TravelCenter;
                    actor.FacingX=vehicle.FacingX;actor.FacingZ=vehicle.FacingZ;_economy.Inventories[actor.Inventory].Position=next;
                    foreach(var transfer in _transfers.Values.Where(t=>t.Owner.Value==actor.Id).ToArray())CancelTransfer(transfer,"LeftTransferLocation");
                }
                t=t with{Index=t.Index+1,Progress=0,ProgressFraction=0,WaitingSince=0,StoppedSince=0,Reason="Moving"};
                if (finishEdge)
                {
                    // Устарел хвост траектории. Доводим машину до центра, оставляем
                    // груз и обязательства на месте. Следующий вызов заново ищет путь.
                    _traffic[vehicle.Id]=t with { Path=[],Index=0,Reason="RouteTargetChanged" };
                    Emit("MovementRecovered",vehicle.Owner.Value,vehicle.Id,reason:"RouteTargetChanged");
                    return next==target;
                }
                // The remaining time is carried to the next individually checked edge.
                if(t.Index==t.Path.Length-1)t=t with{Reason=t.Resume is null?"Arrived":"YieldingInBay",StoppedSince=Tick};
            }
            else t=t with{Progress=progress,ProgressFraction=fraction,WaitingSince=0,StoppedSince=0,Reason="Moving"};
            _traffic[vehicle.Id]=t;
            if(UsesAcceleratedMovement&&manual&&timeLeft>0&&t.Index==t.Path.Length-1&&t.Resume is null&&
                vehicle.Driver!=0&&NextManualRoadCell(_actors[vehicle.Driver],vehicle,t,out var following))
            {
                target=following;t=t with{Path=[next,following],Index=0,Reason="Moving"};_traffic[vehicle.Id]=t;
            }
            if(!UsesAcceleratedMovement||t.Index>=t.Path.Length-1)break;
            }while(UsesAcceleratedMovement&&timeLeft>0&&++transitions<32);
        }
        t=Traffic(vehicle.Id);return t.Resume is null&&t.Index==t.Path.Length-1&&VehicleCargo(vehicle).Position==target;
    }
    private void TryReplan(RoadBody v,Cell target) => Redirect(v,target,avoidTraffic:false);

    private bool Redirect(RoadBody v,Cell target,bool avoidTraffic,Cell? blocked=null)
    {
        var t=Traffic(v.Id);
        if (HasRoadProgress(t) || IsSteering(t)) return false;
        try
        {
            var path = VehiclePath(v,target,avoidTraffic,blocked:blocked);
            if (path.Length > 1 && t.Index+1<t.Path.Length && t.Path[t.Index+1]==path[1] && avoidTraffic)
            {
                MotionAttempt("Vehicle",v.Id,"SameApproach");
                return false;
            }
            _traffic[v.Id]=t with { Path=[..path],Index=0,Resume=null,YieldTo=0,Reason="Detour" };
            MotionAttempt("Vehicle",v.Id,"Detour");
            return true;
        }
        catch (RuleViolation)
        {
            _traffic[v.Id]=t with { Reason="WaitingForSafePath" };
            MotionAttempt("Vehicle",v.Id,"NoPath");
            return false;
        }
    }

    private void BlockedApproach(RoadBody v,Cell target,Cell next,string reason)
    {
        var t = Traffic(v.Id);
        long since = t.WaitingSince == 0 ? Tick : t.WaitingSince;
        _traffic[v.Id] = t with { WaitingSince=since,Reason=reason };
        if (RetryAt(Tick-since)) Redirect(v,target,avoidTraffic:true,blocked:next);
    }

    // Два тика для встречного манёвра. Сначала ищем чаще, при долгой очереди снижаем частоту.
    private static bool RetryAt(long elapsed) => elapsed>=2 && (elapsed-2) % (elapsed<22 ? 5 : 20)==0;

    private long RetryWindow(Cell next,long remaining) =>
        (Roads?.ReleaseTicks ?? 60) + Math.Min(120,remaining) +
        (NonBlockingTraffic ? 0 : 4L*_traffic.Values.Count(t=>t.Index+1<t.Path.Length && t.Path[t.Index+1]==next));

    private void StopBlockedMovement(ActorState actor,PersonalJob job,string reason)
    {
        // Отменяем только личное намерение. Ни завершения, ни разрыва договора, ни выдачи груза.
        actor.Job = null;
        Emit("MovementBlocked",actor.Id,job.Id,reason:reason,command:job.CommandId);
    }
    private bool NarrowEntryBlocked(long vehicle,Cell from,Cell next)
    {
        foreach(var b in _bypasses)
        {
            if(b.Path.Length<3)continue;
            Cell exit;
            if(from==b.Path[0]&&next==b.Path[1])exit=b.Path[^1];
            else if(from==b.Path[^1]&&next==b.Path[^2])exit=b.Path[0];
            else continue;
            var route=Traffic(vehicle);
            if(route.Path.Skip(route.Index+1).Contains(exit)&&ReservedByOther(vehicle,exit))return true;
            var inside=b.Path.Skip(1).SkipLast(1).ToHashSet();
            if(RoadBodies().Any(v=>v.Id!=vehicle&&inside.Contains(VehicleCargo(v).Position))||
                _traffic.Values.Any(t=>t.VehicleId!=vehicle&&HasRoadProgress(t)&&t.Index<t.Path.Length-1&&inside.Contains(t.Path[t.Index+1])))return true;
        }
        return false;
    }
    private long NarrowBlockingVehicle(long vehicle,Cell from,Cell next)
    {
        foreach(var b in _bypasses)
        {
            Cell exit;
            if(from==b.Path[0]&&next==b.Path[1])exit=b.Path[^1];
            else if(from==b.Path[^1]&&next==b.Path[^2])exit=b.Path[0];
            else continue;
            return RoadBodies().FirstOrDefault(v=>v.Id!=vehicle&&VehicleCargo(v).Position==exit)?.Id??0;
        }
        return 0;
    }
    private bool TryForwardTurn(RoadBody v,Cell target)
    {
        var at=VehicleCargo(v).Position;
        // Reach a free designated turn or lateral bay facing forward, turn there, then resume.
        foreach(var first in RoadNeighbors(at).Where(c=>PublicRoadCell(c)&&!ReservedByOther(v.Id,c)&&!WorkBlocks(v.Id,c)&&
            (c.X-at.X!=-v.FacingX||c.Z-at.Z!=-v.FacingZ)))
        {
            foreach(var turn in _config.Layout!.RoadCorridorCells.Where(c=>c!=at&&MayTurn(v,c)&&!ReservedByOther(v.Id,c)&&!WorkBlocks(v.Id,c)).OrderBy(c=>Manhattan(at,c)).Take(32))
            {
                var toTurn=PublicCorridorPath(first,turn,c=>c!=at&&!ReservedByOther(v.Id,c)&&!WorkBlocks(v.Id,c));
                if(toTurn.Length==0)continue;
                var onward=PublicCorridorPath(turn,target,c=>!ReservedByOther(v.Id,c)&&!WorkBlocks(v.Id,c));if(onward.Length==0)continue;
                var t=Traffic(v.Id);_traffic[v.Id]=t with{Path=[at,..toTurn,..onward.Skip(1)],Index=0,Reason="ForwardTurn"};return true;
            }
        }
        return false;
    }
    private void TryTrafficYield(RoadBody v,Cell target,Cell blocked,long blocker=0)
    {
        var t=Traffic(v.Id);var other=blocker!=0?FindBody(blocker):RoadBodies().FirstOrDefault(o=>o.Id!=v.Id&&VehicleCargo(o).Position==blocked);
        if(other is null || t.Resume is not null)return;
        var ot=Traffic(other.Id);var at=VehicleCargo(v).Position;
        if(ot.Resume is not null || ot.Index>=ot.Path.Length-1)return;
        bool opposing=ot.Index<ot.Path.Length-1&&(ot.Path[ot.Index+1]==at||blocker!=0&&ot.Path.Skip(ot.Index+1).Contains(at));
        if (!opposing)
        {
            if (RetryAt(Tick-t.WaitingSince)) YieldInCycle(t);
            return;
        }
        bool priority=t.WaitingSince<(ot.WaitingSince==0?Tick:ot.WaitingSince)||
            t.WaitingSince==(ot.WaitingSince==0?Tick:ot.WaitingSince)&&t.Priority<ot.Priority;
        if (priority && (HasRoadProgress(ot) || TryBay(other,ot.Path[^1],v.Id))) return;
        TryBay(v,target,other.Id);
    }
    // Обходим только очередь конкретной машины после неудачного объезда.
    // Первый освободивший клетку разрывает цикл. Остальные продолжают свои рейсы.
    private void YieldInCycle(TrafficVehicle start)
    {
        var queue = new List<TrafficVehicle>();
        var current = start;
        do
        {
            if (current.Resume is not null || current.WaitingSince==0 || current.Index+1>=current.Path.Length ||
                HasRoadProgress(current) || IsSteering(current) || queue.Count>=_traffic.Count) return;
            queue.Add(current);
            var cell = current.Path[current.Index+1];
            var other = RoadBodies().FirstOrDefault(b=>b.Id!=current.VehicleId &&
                VehicleCargo(b).Position==cell && !ShareRoadCell(current.VehicleId,b.Id,cell));
            if (other is null || !_traffic.TryGetValue(other.Id,out var next)) return;
            current = next;
        } while (current.VehicleId!=start.VehicleId);

        foreach (var t in queue.OrderByDescending(x=>x.WaitingSince).ThenByDescending(x=>x.Priority))
        {
            var following = queue[(queue.IndexOf(t)+queue.Count-1)%queue.Count];
            if (TryBay(FindBody(t.VehicleId)!,t.Path[^1],following.VehicleId)) break;
        }
    }

    private bool TryBay(OwnedVehicle v,Cell resume,long other)=>TryBay(Body(v),resume,other);
    private bool TryBay(RoadBody v,Cell resume,long other)
    {
        var t=Traffic(v.Id);if(HasRoadProgress(t)||IsSteering(t)||t.Resume is not null)return false;
        var at=VehicleCargo(v).Position;
        var assigned = _traffic.Values.Where(x=>x.VehicleId!=v.Id && x.Index+1<x.Path.Length)
            .Select(x=>x.Path[^1]).ToHashSet();
        var bays=_config.Layout!.RoadCorridorCells.Where(c=>!_config.Layout.RoadCenterCells.Contains(c)&&PublicRoadCell(c)&&
            !assigned.Contains(c)&&!_bypasses.Any(b=>b.Path.Contains(c))&&!ReservedByOther(v.Id,c)&&!WorkBlocks(v.Id,c)).OrderBy(c=>Manhattan(at,c)).ThenBy(c=>c.Z).ThenBy(c=>c.X);
        foreach(var bay in bays.Take(32))
        {
            var path=PublicCorridorPath(at,bay,c=>!ReservedByOther(v.Id,c)&&!WorkBlocks(v.Id,c));
            if(path.Length<2||path[1].X-at.X==-v.FacingX&&path[1].Z-at.Z==-v.FacingZ&&!MayTurn(v,at))continue;
            _traffic[v.Id]=t with{Path=[..path],Index=0,Resume=resume,YieldTo=other,Reason="YieldingToBay",WaitingSince=0};
            MotionAttempt("Vehicle",v.Id,"YieldingToBay");
            Emit("TrafficYielded",v.Owner.Value,v.Id,reason:bay.X+","+bay.Z);return true;
        }
        return false;
    }
    private void ManualRoadTravel(ActorState actor)
    {
        var v=DrivenVehicle(actor.Id)!;if(UsesFreeVehicleControl){FreeManualRoadTravel(actor,v);return;}var t=Traffic(v.Id);
        if(RoadVehicleWorking(v.Id)||VehicleTransferring(v.CargoInventory.Value)||v.Installation is not null)return;
        long stamp=_stepping?Tick:Tick+1;
        if(t.AdvancedTick==stamp&&t.AdvancedQuanta>=TravelQuantaPerTick)return;
        t=t with{AdvancedTick=stamp,AdvancedQuanta=t.AdvancedTick==stamp?t.AdvancedQuanta+1:1};_traffic[v.Id]=t;
        if(HasRoadProgress(t)||IsSteering(t)||t.Resume is not null||t.Index<t.Path.Length-1)
        {TrafficTravel(v,t.Resume??t.Path[^1],1,true,true);return;}
        int x=actor.HeadingX,z=actor.HeadingZ;
        if(x==0&&z==0)return;
        // Axis steering is deliberate. Diagonal input retains the current road axis.
        if(x!=0&&z!=0){if(v.FacingX!=0)z=0;else x=0;}
        var at=VehicleCargo(v).Position;var next=new Cell(at.X+x,at.Z+z);
        if(!_map.Walkable(next)){_traffic[v.Id]=t with{Reason="ObstacleBraking"};return;}
        if(x==-v.FacingX&&z==-v.FacingZ){_traffic[v.Id]=t with{Reason="TurnRequired"};return;}
        if(RoadLevel(at)>0&&RoadLevel(next)==0)
        {
            int held=t.ExitX==x&&t.ExitZ==z?t.ExitQuanta+1:1;
            t=t with{ExitX=x,ExitZ=z,ExitQuanta=held,Reason="RoadExitPending"};_traffic[v.Id]=t;
            if(held<=Roads!.ExitHoldTicks*TravelQuantaPerTick)return;
        }
        try{TrafficTravel(v,next,1,true,true);}catch(RuleViolation){_traffic[v.Id]=t with{Reason="ObstacleBraking"};}
    }
    private bool NextManualRoadCell(ActorState actor,RoadBody v,TrafficVehicle t,out Cell next)
    {
        if(UsesFreeVehicleControl)return FreeManualTarget(actor,v,t,out next);
        int x=actor.HeadingX,z=actor.HeadingZ;if(x!=0&&z!=0){if(v.FacingX!=0)z=0;else x=0;}
        var at=VehicleCargo(v).Position;next=new(at.X+x,at.Z+z);
        return (x!=0||z!=0)&&_map.Walkable(next)&&!(x==-v.FacingX&&z==-v.FacingZ)&&
            !(RoadLevel(at)>0&&RoadLevel(next)==0&&t.ExitQuanta<=Roads!.ExitHoldTicks*TravelQuantaPerTick)&&
            t.Resume is null&&!t.Assistance&&actor.Job is null;
    }
    private bool RoadVehicleWorking(long vehicle)=>_roadWorks.TryGetValue(vehicle,out var w)&&(w.Batch is not null||PaverPositioning(w));
    public TravelState VehicleTravelOf(long vehicle)
    {
        var v=FindBody(vehicle)??throw new ArgumentException("Unknown moving body");int x=TravelCenter,z=TravelCenter;
        if(_vehicles.TryGetValue(vehicle,out var owned)){x=owned.OffsetX;z=owned.OffsetZ;}
        if(Roads is not null&&_traffic.TryGetValue(vehicle,out var t)&&HasRoadProgress(t)&&t.Index<t.Path.Length-1)
        {
            var at=t.Path[t.Index];var next=t.Path[t.Index+1];x=TravelCenter+(next.X-at.X)*(int)((t.Progress*(long)MotionTimeScale+t.ProgressFraction)*TravelUnitsPerCell/(800L*MotionTimeScale));
            z=TravelCenter+(next.Z-at.Z)*(int)((t.Progress*(long)MotionTimeScale+t.ProgressFraction)*TravelUnitsPerCell/(800L*MotionTimeScale));
        }
        if(UsesFreeVehicleControl&&_traffic.TryGetValue(vehicle,out var control)&&control.Steering is {} steering)
        {var heading=BearingVector(steering.Bearing);return new(x+steering.LaneX,z+steering.LaneZ,0,0,heading.X,heading.Z);}
        return new(x,z,0,0,v.FacingX,v.FacingZ);
    }
    private bool RoadVehicleBusy(long vehicle)=>ServiceVehicleBusy(vehicle)||RoadVehicleBusyBase(vehicle);
    private bool RoadVehicleBusyBase(long vehicle)=>Roads is not null&&(RoadVehicleWorking(vehicle)||_roadWorks.TryGetValue(vehicle,out var w)&&w.Enabled||
        _traffic.TryGetValue(vehicle,out var t)&&(HasRoadProgress(t)||IsSteering(t)||t.Resume is not null||t.Index<t.Path.Length-1));
    private void AdvanceTrafficAssistance()
    {
        if(Roads is null)return;
        foreach(var v in _vehicles.Values.OrderBy(v=>v.Id).ToArray())
        {
            var t=Traffic(v.Id);var at=VehicleCargo(v).Position;
            if(_runs.ContainsKey(v.Id)||ExecutingService(v.Id) is not null||RoadVehicleWorking(v.Id)||VehicleLogistics(v.Id)?.Trip is not null||v.Driver!=0&&_actors[v.Driver].Job is not null)continue;
            if(v.Driver!=0)for(int q=0;q<TravelQuantaPerTick;q++)ManualRoadTravel(_actors[v.Driver]);
            if (NonBlockingTraffic) continue;
            t=Traffic(v.Id);at=VehicleCargo(v).Position;
            if(t.Resume is not null||t.Assistance)
            {
                // После прерывания личной поездки и высадки путь уже может быть очищен.
                // Без точки возврата и пути у автоматики нет цели для движения.
                if (v.Driver==0 && t.Resume is null && t.Path.IsDefaultOrEmpty)
                {
                    _traffic[v.Id]=t with {Assistance=false};
                    continue;
                }
                if(v.Driver==0)try{TrafficTravel(v,t.Resume??t.Path[^1]);}catch(RuleViolation){ }
                t=Traffic(v.Id);
                if(t.Resume is null&&t.Index==t.Path.Length-1&&!HasRoadProgress(t))_traffic[v.Id]=t with{Assistance=false};
                continue;
            }
            if(HasRoadProgress(t)||t.Index<t.Path.Length-1)continue;
            if(!_config.Layout!.RoadCenterCells.Contains(at)||v.Driver!=0&&(_actors[v.Driver].HeadingX!=0||_actors[v.Driver].HeadingZ!=0))continue;
            long since=t.StoppedSince==0?Tick:t.StoppedSince;_traffic[v.Id]=t=t with{StoppedSince=since};
            if(Tick-since==Roads!.WarningTicks){Emit("TrafficPassageWarning",v.Owner.Value,v.Id);_traffic[v.Id]=t with{Reason="PassageWarning"};}
            if(Tick-since>=Roads.ReleaseTicks&&TryBay(v,at,0))
            {var clearing=Traffic(v.Id);_traffic[v.Id]=clearing with{Resume=null,YieldTo=0,Assistance=true,Reason="ClearingPassage"};}
        }
    }
}
