using System.Collections.Immutable;
using System.Runtime.CompilerServices;
namespace Simulation.Core;

/// <summary>Saved, authoritative nominal speeds and distance conversion per economic second.</summary>
public sealed record MovementNominalSpeeds(int RunningRoad,int RunningOffroad,int VehicleOffroad);
public sealed record MovementRules(int Version=1,int SpeedDivisor=32,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int SpeedMultiplier=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] MovementNominalSpeeds? NominalSpeeds=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    int MovementPercent=0)
{
    public static MovementRules H2 {get;}=new();
    public static MovementRules I1 {get;}=new(2,40,3,new(10,8,10));
    public static MovementRules Real {get;}=new(2,40,3,new(10,8,8));
    // Ноль в старом контракте и отсутствие поля означают исходный масштаб.
    [System.Text.Json.Serialization.JsonIgnore] public int Percent=>MovementPercent==0?100:MovementPercent;
    [System.Text.Json.Serialization.JsonIgnore] public bool RealScale=>this with {MovementPercent=0}==Real;
    public MovementRules At(decimal multiplier)
    {
        if (multiplier<0.9m || multiplier>1.2m || multiplier*100%5!=0)
            throw new ArgumentException("Коэффициент движения от 0,90 до 1,20 с шагом 0,05");
        var result=this with { MovementPercent=multiplier==1m?0:(int)(multiplier*100) };
        result.Validate();
        return result;
    }
    public void Validate()
    {
        if(this!=H2&&this!=I1&&(!RealScale || Percent is <90 or >120 || Percent%5!=0))throw new ArgumentException("Unsupported movement conversion");
    }
    // 596700 = 100 * lcm(3, 9, 27, 39, 51). Every I1 pedestrian/model/road
    // edge and every quantum is integral; no repeated ceil loss at cell centres.
    [System.Text.Json.Serialization.JsonIgnore] public int TimeScale=>Version==2?596_700:MovementTiming.TimeUnitsPerTick;
    [System.Text.Json.Serialization.JsonIgnore] public int Multiplier=>SpeedMultiplier==0?1:SpeedMultiplier;
    public int RunningSpeed(bool road)=>road?NominalSpeeds?.RunningRoad??20:NominalSpeeds?.RunningOffroad??16;
    public int OffroadVehicleSpeed()=>NominalSpeeds?.VehicleOffroad??8;
    // Стоимость ребра для прогноза и темп продвижения для дорожного исполнителя
    // выражены в одних долях тика. На дороге 800 единиц на клетку.
    public long EdgeTime(int speed)
    {
        long rate=checked((long)speed*Multiplier*Percent);
        return checked(((long)SpeedDivisor*TimeScale*100+rate-1)/rate);
    }
    internal long RoadRate(int speed)=>checked(speed*800L*Multiplier*Percent/(100*SpeedDivisor));
    public long WholeTicks(long time)=>checked((time+TimeScale-1)/TimeScale);
    public long UnmodelledEdgeTime(int legacyTicks)=>checked((long)legacyTicks*TimeScale*2/5);
}
public static class MovementTiming
{
    public const int TimeUnitsPerTick=1_000_000;
    public const int LegacySpeedDivisor=80;
    public static long EdgeTimeUnits(int speed,int divisor)=>checked(((long)divisor*TimeUnitsPerTick+speed-1)/speed);
    public static long WholeTicks(long time)=>checked((time+TimeUnitsPerTick-1)/TimeUnitsPerTick);
    // Только геометрия публичной неизменяемой карты. GridMap сохраняет до 512
    // направленных пеших путей и отдаёт их копии. Права и объезды машины
    // пересчитываем для каждого прогноза по текущему наблюдению.
    private sealed class ForecastMap
    {
        public readonly GridMap Grid;
        public readonly HashSet<Cell> Corridor, Public, Restricted;
        private sealed record Surfaces(RoadRules Rules, ImmutableArray<RoadCell> Cells, Dictionary<Cell,int> Limits);
        private volatile Surfaces? _last;

        public ForecastMap(ControllerMap map)
        {
            Grid = new(map.Width, map.Height, map.BlockedCells);
            Corridor = map.MovementCorridor.IsDefault ? [] : map.MovementCorridor.ToHashSet();
            Public = map.MovementPublicRoad.IsDefault ? Corridor : map.MovementPublicRoad.ToHashSet();
            Restricted = map.MovementRestrictedTurns.IsDefault ? [] : map.MovementRestrictedTurns.ToHashSet();
        }

        public Dictionary<Cell,int> SpeedLimits(RoadObservation roads)
        {
            // Один последний снимок на карту. При одновременных запросах
            // используем локальную ссылку и публикуем только готовый словарь.
            var last = _last;
            if (last != null && last.Cells == roads.Cells && ReferenceEquals(last.Rules, roads.Rules))
                return last.Limits;
            var limits = roads.Cells.ToDictionary(c => c.Cell, roads.Rules.SurfaceSpeed);
            _last = new(roads.Rules, roads.Cells, limits);
            return limits;
        }
    }

    private static readonly ConditionalWeakTable<ControllerMap,ForecastMap> Maps = new();
    private static ForecastMap Forecast(ControllerMap map) => Maps.GetValue(map, static m => new(m));

    public static Cell[] Path(ControllerMap map,Cell source,Cell destination)
        => Forecast(map).Grid.FindPath(source,destination);
    public static long? TryPersonalTicks(ControllerObservation o,Cell source,Cell target)
    {try{return PersonalTicks(o,source,target);}catch(RuleViolation){return null;}}
    public static long? TryFreightTicks(ControllerObservation o,Cell source,Cell target,VehicleModel? model=null,long vehicle=0)
    {try{return FreightTicks(o,source,target,model,vehicle);}catch(RuleViolation){return null;}}
    public static long PersonalTicks(ControllerObservation o,Cell source,Cell destination)
    {
        if(o.Map.MovementSpeedDivisor==0)return checked((Path(o.Map,source,destination).Length-1L)*o.Map.MoveTicksPerCell);
        long units=0;
        var rules=o.Map.Movement??MovementRules.H2;
        var driven=o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Driver==o.Participant.Id.Value);
        var model=driven?.Model;
        var path=model is null?Path(o.Map,source,destination):VehiclePath(o,source,destination,model,driven!.Vehicle.Id);
        var limits=o.Roads is { } roads ? Forecast(o.Map).SpeedLimits(roads) : null;
        for(int n=0;n<path.Length-1;n++)
        {
            if(o.Fleet is null&&rules.Version!=2){units=checked(units+rules.UnmodelledEdgeTime(o.Map.MoveTicksPerCell));continue;}
            int a=limits?.GetValueOrDefault(path[n])??0,b=limits?.GetValueOrDefault(path[n+1])??0;
            int speed=model is null?rules.RunningSpeed(a>0&&b>0):Math.Min(model.Speed,a>0&&b>0?Math.Min(a,b):rules.OffroadVehicleSpeed());
            units=checked(units+rules.EdgeTime(speed));
        }
        if(model is not null&&o.Map.VehicleControl is not null)
            units=checked(units+ControlTurnTime(o,path,model,new(driven!.Vehicle.FacingX,driven.Vehicle.FacingZ)));
        return rules.WholeTicks(units);
    }
    public static Cell[] VehiclePath(ControllerObservation o,Cell source,Cell target,VehicleModel model,long vehicle=0,Cell? facing=null,Cell? pickup=null,bool purchaseLeg=false)
    {
        if(o.Roads is null)return Path(o.Map,source,target);
        var rules=o.Map.Movement??MovementRules.H2;
        var map = Forecast(o.Map);
        var grid = map.Grid;
        var limits = map.SpeedLimits(o.Roads);
        var bypass=o.Roads.Bypasses;bool publicCell(Cell c)=>map.Public.Contains(c);
        bool corridorOnly=map.Corridor.Contains(source)&&map.Corridor.Contains(target);
        // На большом тракте поиск проверяет тысячи соседей. Права неизменны внутри одного прогноза.
        var forbidden = new HashSet<Cell>();
        if (o.Map.VehicleControl is not null)
        {
            foreach (var plot in o.Plots)
                if (plot.OwnerId is { } owner && owner != o.Participant.Id) forbidden.Add(plot.Position);
            if (o.Services is { } services)
                foreach (var order in services.OwnOrders)
                    if (order.State == "Accepted" && order.Quote.Terms.VehicleId == vehicle)
                    {
                        forbidden.Remove(order.Quote.SourcePosition);
                        forbidden.Remove(order.Quote.DestinationPosition);
                        if (order.Quote.ReturnPosition is { } back) forbidden.Remove(back);
                    }
            // Прогноз права на остановку по AuthorizedStops. Соседние участки
            // остаются закрыты. Само право выдаёт только исполнение поручения в Core.
            bool Point(Cell at) => o.Retail is {Supply:not null} market &&
                (market.Waiting.Any(w=>w.Buyer==o.Participant.Id.Value && w.Position==at && w.Remaining>0) ||
                 market.Offers.Any(x=>x.Position==at && x.Shelf.Open && x.Units>0) ||
                 market.Wholesale.Any(w=>w.Order.Buyer==o.Participant.Id.Value &&
                    (w.Order.Status=="Active" || purchaseLeg && w.Order.Status=="Offered") &&
                    w.Order.Position==at && w.Order.End>o.Tick));
            if (pickup is {} at && (at==source || at==target) && Point(at)) forbidden.Remove(at);
            // Участок между двумя выдачами. Условная смета после подписания
            // снимает запрет только с этих двух адресов, без прав на проезд сейчас.
            if (purchaseLeg)
            {
                if (forbidden.Contains(source) && Point(source)) forbidden.Remove(source);
                if (forbidden.Contains(target) && Point(target)) forbidden.Remove(target);
            }
            foreach (var site in o.Resources)
                if (!site.Public && site.Owner != o.Participant.Id &&
                    !(site.Tenant == o.Participant.Id && o.Tick < site.LeaseUntil)) forbidden.Add(site.Position);
        }
        bool Allow(Cell c)=>grid.Walkable(c)&&!forbidden.Contains(c)&&!bypass.Any(b=>b.VehicleId!=vehicle&&b.WorkCell==c)&&(!corridorOnly||publicCell(c))&&
            (publicCell(c)||c==source||c==target||!bypass.Any(b=>Math.Abs(c.X-b.WorkCell.X)+Math.Abs(c.Z-b.WorkCell.Z)<=2))&&
            !bypass.Any(b=>b.Closing&&!b.Users.Contains(vehicle)&&b.Path.Skip(1).SkipLast(1).Contains(c)&&c!=source);
        int Speed(Cell a,Cell b)=>Math.Min(model.Speed,limits.GetValueOrDefault(a)>0&&limits.GetValueOrDefault(b)>0?Math.Min(limits[a],limits[b]):rules.OffroadVehicleSpeed());
        var body=o.Fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Id==vehicle)?.Vehicle;
        var heading=facing??(body is null?new Cell(0,0):new Cell(body.FacingX,body.FacingZ));
        var path=RouteSearch.FindOriented(source,target,Allow,(a,b)=>rules.EdgeTime(Speed(a,b)),c=>!map.Restricted.Contains(c),heading,o.Map.VehicleControl is null?null:(c,old,direction)=>
            old==new Cell(0,0)||old==direction?0:VehicleControlRules.TurnQuanta(Math.Min(model.Speed,limits.GetValueOrDefault(c)>0?limits[c]:rules.OffroadVehicleSpeed()),limits.GetValueOrDefault(c)>0,direction.X==-old.X&&direction.Z==-old.Z,rules.Percent)*rules.TimeScale/10);
        if(path.Length==0)throw new RuleViolation("NoSafeVehiclePath");return path;
    }
    private static long ControlTurnTime(ControllerObservation o,Cell[] path,VehicleModel model,Cell? facing)
    {
        var rules=o.Map.Movement!;var limits=Forecast(o.Map).SpeedLimits(o.Roads!);
        int Speed(Cell c)=>Math.Min(model.Speed,limits.GetValueOrDefault(c)>0?limits[c]:rules.OffroadVehicleSpeed());
        return VehicleControlRules.PathTurnQuanta(path,c=>limits.GetValueOrDefault(c)>0,Speed,facing,rules.Percent)*rules.TimeScale/10;
    }
    public static long FreightTicks(ControllerObservation o,Cell source,Cell target,VehicleModel? model=null,long vehicle=0)
    {
        var path=model is null?Path(o.Map,source,target):VehiclePath(o,source,target,model,vehicle);
        return FreightDuration(o,path,model);
    }
    public static (Cell[] Path,long Ticks)? QuoteVehicle(ControllerObservation o,Cell source,Cell target,
        VehicleModel model,long vehicle,Cell? pickup,bool purchaseLeg=false)
    {
        try
        {
            var path=VehiclePath(o,source,target,model,vehicle,pickup:pickup,purchaseLeg:purchaseLeg);
            return (path,FreightDuration(o,path,model));
        }
        catch(RuleViolation){return null;}
    }
    private static long FreightDuration(ControllerObservation o,Cell[] path,VehicleModel? model)
    {
        var rules=o.Map.Movement??MovementRules.H2;
        var limits=o.Roads is { } roads ? Forecast(o.Map).SpeedLimits(roads) : null;long total=0;
        for(int n=0;n<path.Length-1;n++)
        {
            int a=limits?.GetValueOrDefault(path[n])??0,b=limits?.GetValueOrDefault(path[n+1])??0;
            long edge;
            if(model is null&&rules.Version!=2)edge=rules.UnmodelledEdgeTime(o.LogisticsRules.MoveTicksPerCell);
            else
            {
                int maximum=model?.Speed??Math.Max(1,80/o.LogisticsRules.MoveTicksPerCell);
                int limit=a>0&&b>0?Math.Min(a,b):rules.OffroadVehicleSpeed();
                edge=rules.EdgeTime(Math.Min(maximum,limit));
            }
            total=checked(total+edge);
        }
        if(model is not null&&o.Map.VehicleControl is not null)total=checked(total+ControlTurnTime(o,path,model,null));
        return rules.WholeTicks(total);
    }

}
public sealed partial class SimulationEngine
{
    public bool UsesAcceleratedMovement=>_config.Economy?.Movement is not null;
    private MovementRules Movement=>_config.Economy?.Movement??MovementRules.H2;
    private int MotionTimeScale=>Movement.TimeScale;
    private long RoadMotionRate(int speed)=>Movement.RoadRate(speed);
    private long PersonalEdgeTimeUnits(ActorState actor,Cell from,Cell to)
        =>Fleet is null&&Movement.Version!=2?Movement.UnmodelledEdgeTime(_config.MoveTicksPerCell):Movement.EdgeTime(FleetSpeed(from,to,DrivenVehicle(actor.Id) is {} v?Model(v.ModelId):null));
    private long PersonalPathTicks(ActorState actor,Cell[] path)
        =>UsesAcceleratedMovement?Movement.WholeTicks(path.Zip(path.Skip(1)).Sum(p=>PersonalEdgeTimeUnits(actor,p.First,p.Second))):path.Zip(path.Skip(1)).Sum(p=>(long)PersonalMoveTicks(actor,p.First,p.Second));
    private long FreightEdgeUnits(LogisticsState l,Cell a,Cell b)
    {
        if(l.Vehicle is null && Living!=null) return Movement.EdgeTime(FleetSpeed(a,b));
        if(l.Vehicle is null&&Movement.Version!=2)return Movement.UnmodelledEdgeTime(Logistics.MoveTicksPerCell);
        int maximum=l.Vehicle?.Speed??Math.Max(1,80/Logistics.MoveTicksPerCell);
        return Movement.EdgeTime(VehicleSurfaceSpeed(a,b,maximum));
    }
    private long EquipmentEdgeTime(Cell a,Cell b)=>Movement.Version==2?Movement.EdgeTime(VehicleSurfaceSpeed(a,b,Math.Max(1,80/_config.MoveTicksPerCell))):Movement.UnmodelledEdgeTime(_config.MoveTicksPerCell);
    private (int Index,int Segment) AdvanceTimedPath(IReadOnlyList<Cell> path,int index,int segment,Func<Cell,Cell,long> duration)
    {
        long budget=MotionTimeScale;
        while(index<path.Count-1&&budget>0)
        {
            if(!_map.Walkable(path[index+1]))break;
            long required=duration(path[index],path[index+1]),spent=Math.Min(budget,required-segment);
            budget-=spent;segment=checked(segment+(int)spent);if(segment<required)break;
            segment=0;++index;
        }
        return(index,segment);
    }
    private PersonalJob WalkAgain(ActorState actor,PersonalJob job,Cell[] path,long start)
        => new(job.Id,"Move",start,checked(start+PersonalPathTicks(actor,path)),path,
            "",0,"",job.CommandId) { TimedEdges = new long[path.Length-1] };

    private void AdvanceFastPersonalMove(ActorState actor,PersonalJob job)
    {
        long budget=MotionTimeScale;
        while(job.PathIndex<job.Path.Length-1&&budget>0)
        {
            var at=job.Path[job.PathIndex];var next=job.Path[job.PathIndex+1];
            if(!_map.Walkable(next)){job.CompletionTick=checked(Tick+1);return;}
            if(UsesFreeVehicleControl&&PedestrianTrafficBlocked(next,actor.Id))
            {
                job.TrafficWaitTime = checked(job.TrafficWaitTime + budget);
                job.CompletionTick = TimedMoveForecast(actor,job);
                // Не покидаем оплаченное ребро. Водители видят его в PedestrianAt.
                long wait = job.TrafficWaitTime / MotionTimeScale;
                if (job.SegmentTicks == 0 && wait >= 1 && wait % 4 == 1)
                {
                    try
                    {
                        var path = PersonalMovementPath(actor,job.Path[^1]);
                        if (path.Length > 1 && path[1] != next)
                        {
                            actor.Job = WalkAgain(actor,job,path,Tick);
                            MotionAttempt("Pedestrian",actor.Id,"Detour");
                            Emit("PedestrianDetour",actor.Id,job.Id,command:job.CommandId);
                        }
                    }
                    catch (RuleViolation ex)
                    {
                        MotionAttempt("Pedestrian",actor.Id,"NoPath");
                        if (wait >= RetryWindow(next,job.CompletionTick-Tick))
                            StopBlockedMovement(actor,job,ex.ReasonCode);
                    }
                }
                return;
            }
            // После очереди отсчёт следующего ребра начинается с фактического входа.
            // Это сохраняет время смены покрытия и отделяет новую пробку от старой.
            if (job.TrafficWaitTime > 0 && job.SegmentTicks == 0)
                actor.Job = job = WalkAgain(actor,job,job.Path[job.PathIndex..],Tick-1);
            long required=job.TimedEdges is {} timing?(timing[job.PathIndex]==0?timing[job.PathIndex]=PersonalEdgeTimeUnits(actor,at,next):timing[job.PathIndex]):PersonalEdgeTimeUnits(actor,at,next),spent=Math.Min(budget,required-job.SegmentTicks);budget-=spent;job.SegmentTicks=checked(job.SegmentTicks+(int)spent);
            if(job.SegmentTicks<required)break;
            job.SegmentTicks=0;++job.PathIndex;actor.Position=next;actor.OffsetX=actor.OffsetZ=TravelCenter;_economy.Inventories[actor.Inventory].Position=next;SyncDrivenVehicle(actor);
        }
        if(job.PathIndex==job.Path.Length-1){job.CompletionTick=Tick;CompleteMovement(actor.Id,job.Id);}
    }
}
