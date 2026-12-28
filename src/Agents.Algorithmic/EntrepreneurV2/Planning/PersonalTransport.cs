using Simulation.Core;

namespace Agents.Algorithmic;

internal static class PersonalTransport
{
    // Гружёную тележку оставлять нельзя. При пересадке считаем и возврат
    // к ней. Уже порученное шофёру задание не прерываем ради личной поездки.
    internal static long Duration(long pickup,long driving,long park,long returnToCart) =>
        pickup+driving+park+returnToCart;

    internal static Intent Plan(Business b,Intent plan)
    {
        var o=b.O;
        if (plan.Steps.Length>18 || plan.Steps[0] is not { Kind:ActionKind.MoveTo } first ||
            plan.Project!=null || plan.Steps.Any(x=>x.Kind is ActionKind.BoardVehicle or ActionKind.ParkHandcart
                or ActionKind.LeaveVehicle or ActionKind.AttachHandcart) || o.Fleet is not {} fleet) return plan;
        long walking=b.Travel(o.Participant.Position,first.Target);
        long best=walking;
        bool attached=o.Economics?.Handcart?.Attached==true;
        VehicleView? selected=null;
        long? fastest=null;
        int delegated=0;
        // Если тележка занята, сохраняем её. Порожний переход до источника
        // можно заменить переездом только с учётом обратной дороги за тележкой.
        bool canPark=b.Bag.OccupiedVolume==0 && b.Bag.ReservedCapacity==0 &&
            plan.Steps.Skip(1).All(x=>x.Kind is not (ActionKind.Transfer or ActionKind.Harvest or
                ActionKind.CollectWholesale or ActionKind.CollectProvincialSupply or ActionKind.BuyGoods));
        if (walking>2*b.Settings.DecisionIntervalTicks && (!attached || canPark) &&
            !fleet.Vehicles.Any(v=>v.Vehicle.Driver==b.Actor))
        foreach (var v in fleet.Vehicles)
        {
            if (v.Model.EquipmentTypeId!=null || v.Model.MaterialsOnly || v.Vehicle.Driver!=0 ||
                v.Vehicle.Installation!=null || v.State=="ServiceReserved") continue;
            if (o.OwnLogistics.Any(l=>l.VehicleId==v.Vehicle.Id && (l.Enabled || l.InboundEnabled ||
                l.Trip!=null || !l.Queue.IsDefaultOrEmpty)) || o.Retail!.Routes.Any(r=>r.Vehicle==v.Vehicle.Id))
            {delegated++; continue;}
            long pickup=b.Travel(o.Participant.Position,v.Position);
            if (pickup>=best) continue;
            var after=o with { Fleet=fleet with {Vehicles=[..fleet.Vehicles.Select(x=>x==v ?
                v with {Vehicle=v.Vehicle with {Driver=b.Actor}} : x)]} };
            if (MovementTiming.TryPersonalTicks(after,v.Position,first.Target) is not {} drive) continue;
            long back=attached ? b.Travel(plan.Steps.Last(x=>x.Kind==ActionKind.MoveTo).Target,
                o.Participant.Position)+2*b.Settings.DecisionIntervalTicks : 0;
            long time=Duration(pickup,drive,2*b.Settings.DecisionIntervalTicks,back);
            fastest=Math.Min(fastest??long.MaxValue,time);
            if (time>=best) continue;
            selected=v;
            best=time;
        }
        b.Portfolio!.Report?.Invoke(new(b.Tick,b.Actor,"PersonalTravel","selected",
            selected!=null ? "Drive" : attached ? "Handcart" : fastest!=null ? "WalkFaster" : "Walk",
            plan.Details.Plant,plan.Details.Item,new {plan.Goal,Walk=walking,Car=fastest,Delegated=delegated,
                Vehicle=selected?.Vehicle.Id,Volume=b.Bag.OccupiedVolume,b.Bag.Capacity,Target=first.Target},true));
        if (selected==null) return plan;
        var board=new GameAction(ActionKind.BoardVehicle,VehicleId:selected.Vehicle.Id);
        GameAction[] park=attached ? [new(ActionKind.ParkHandcart)] : [];
        GameAction[] recover=[];
        if(attached && b.Portfolio.Dispatch)
        {
            var end=plan.Steps.Last(x=>x.Kind==ActionKind.MoveTo).Target;
            recover=Execution.At(end,o.Participant.Position,new(ActionKind.AttachHandcart));
        }
        return plan with { Steps=[..park,..Execution.At(o.Participant.Position,selected.Position,board),first,
            new(ActionKind.LeaveVehicle,VehicleId:selected.Vehicle.Id),..plan.Steps.Skip(1),..recover] };
    }
}
