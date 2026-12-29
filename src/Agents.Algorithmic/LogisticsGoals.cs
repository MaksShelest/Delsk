using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    private Candidate? ClearFreightStop(ControllerObservation o)
    {
        // Только своя телеметрия. Владелец пешком освобождает точку обычной командой.
        if (o.Map.NonBlockingTraffic || o.Roads is not {} roads || o.Map.VehicleControl is null || o.Fleet is not {} fleet ||
            fleet.Vehicles.Any(v=>v.Vehicle.Driver==o.Participant.Id.Value)) return null;
        var at=o.Participant.Position;
        foreach (var t in roads.OwnTraffic)
        {
            if (t.WaitingSince==0 || o.Tick-t.WaitingSince<roads.Rules.WarningTicks ||
                t.Index+1>=t.Path.Length ||
                !o.OwnLogistics.Any(l=>l.VehicleId==t.VehicleId && l.Trip is not null) && o.Retail?.Routes.Any(r=>r.Vehicle==t.VehicleId)!=true) continue;
            // После погрузки человек может остаться ВНУТРИ зоны поворота, хотя
            // следующая клетка уже свободна. Объезд через другой выезд не поможет.
            bool turn = o.Economics?.EnterpriseSupply is { IndustrialPlanning:true } &&
                t.Path[t.Index] == at && t.Reason is "TurnSpaceOccupied" or "Detour";
            // При объезде маршрут проверяется до конца. Стоящий на складе
            // владелец закрывает путь своей машине даже вдали от склада.
            // Сначала даём обычному разъезду время освободить дорогу.
            bool destination = o.Economics?.EnterpriseSupply is { CityPlanning:true } &&
                t.Path[^1]==at && o.Tick-t.WaitingSince>=roads.Rules.WarningTicks+roads.Rules.ReleaseTicks &&
                t.Reason is "TrafficWaiting" or "WaitingForSafePath";
            if (!turn && !destination && t.Path[t.Index+1]!=at) continue;
            Cell[] exits=[new(at.X+1,at.Z),new(at.X,at.Z+1),new(at.X-1,at.Z),new(at.X,at.Z-1)];
            foreach (var exit in exits.Where(c=>c.X>=0 && c.Z>=0 && c.X<o.Map.Width && c.Z<o.Map.Height &&
                !o.Map.BlockedCells.Contains(c) && !t.Path.Skip(t.Index).Contains(c) &&
                !fleet.Vehicles.Any(v=>v.Position==c)).OrderBy(c=>roads.Cells.Any(r=>r.Cell==c)))
                return new("ClearFreightStop","OwnVehicleWaiting",1,[new(new(ActionKind.MoveTo,Target:exit))]);
        }
        return null;
    }

    private Candidate? ExtractionRoute(ControllerObservation o, LogisticsView system, EnterpriseView e,
        ControllerInventory input, RecipeDefinition recipe)
    {
        if (o.Retail != null) return null;
        if (system.VehicleId == 0 || !e.Enabled || o.Equipment.IsEmpty ||
            o.Development?.Preparing.Contains(e.Id.Value) == true ||
            o.Economics?.EnterpriseSupply is { IndustrialPlanning:true,UseLegacyInvestment:false } &&
            _state.Business is { Goal:"Expansion" } plan && plan.Level == e.Level &&
            o.Account.AvailableMinor >= plan.Saving + OperatingReserve(o) ||
            o.Development?.Projects.Any(p => p.BuildingId == e.Id.Value) == true) return null;

        // В 1.5 компоненты одной линии обслуживаются последовательно.
        bool regular = o.Economics?.Workshops?.CyclePercent is not null;
        var assigned = system.Queue.FirstOrDefault(j => j.Enabled && j.Source.Value != 0);
        if (!regular && assigned is not null && system.InboundEnabled) return null;
        foreach (var part in recipe.Ingredients)
        {
            string item = part.ItemId;
            if (regular)
            {
                assigned = system.Queue.FirstOrDefault(j => j.Enabled && j.Source.Value != 0 &&
                    j.Destination == input.Id && j.ItemId == item);
                if (assigned is not null && system.InboundEnabled) continue;
            }
            if (InputSpace(o,input,recipe,item) == 0 ||
                Free(input,item) + FreightDue(o,input.Id,item) >= InputTarget(o,input,recipe,part)) continue;
            var hopper = o.Equipment.Where(m => m.Deployed == true && m.Motion is null &&
                    (assigned is null || assigned.Source == m.StorageId && assigned.Destination == input.Id && assigned.ItemId == item) &&
                    Free(Inventory(o,m.StorageId),item) > 0)
                .OrderByDescending(m => m.ReasonCode == "NoOutputSpace")
                .ThenBy(m => Distance(o.Map,input.Position,m.Position)).ThenBy(m => m.Id.Value).FirstOrDefault();
            if (hopper is null) continue;
            if (assigned is null)
                return One("ConfigureInbound","Extraction:"+item,210000,new(ActionKind.SetTransportRoute,
                    Logistics:system.Id,Source:hopper.StorageId,Destination:input.Id,ItemId:item,Enabled:true));
            if (!system.InboundEnabled)
                return One("ConfigureInbound","ResumeExtraction:"+item,205000,new(ActionKind.SetLogisticsEnabled,
                    Logistics:system.Id,Direction:LogisticsDirection.Inbound,Enabled:true));
        }
        return null;
    }

    private IEnumerable<Candidate> LogisticsCandidates(ControllerObservation o)
    {
        if(!_state.Settings.LogisticsEnabled)yield break;
        bool industrial = o.Economics?.EnterpriseSupply is { IndustrialPlanning:true,UseLegacyInvestment:false };
        foreach(var e in o.Enterprises)
        {
            var r=o.Map.Recipes.Single(r=>r.Id==e.RecipeId);var output=Inventory(o,e.OutputId);var input=Inventory(o,e.InputId);
            var system=o.OwnLogistics.FirstOrDefault(l=>l.EnterpriseId==e.Id);
            var contract=o.OwnDeliveryContracts.Where(c=>c.Supplier==Actor && c.ClosedTick is null && c.UnprovidedQuantity>0 && c.ItemId==r.OutputItem &&
                Distance(o.Map,output.Position,c.Position)>=0 && checked(FreightTicks(o,system,output.Position,c.Position)+4)<=c.DeadlineTick-o.Tick)
                .OrderBy(c=>c.DeadlineTick).ThenBy(c=>c.Id).FirstOrDefault();
            var destination=o.Buildings.Where(b=>b.Kind is BuildingKind.Warehouse or BuildingKind.Shop && FreeVolume(Inventory(o,b.InputId))>=Volume(o,r.OutputItem))
                .OrderBy(b=>Distance(o.Map,output.Position,b.Position)).ThenBy(b=>b.Id.Value).FirstOrDefault();
            if(system is null)
            {
                if(!industrial && !UsesStrategicMedium && o.Account.AvailableMinor>=checked(o.LogisticsRules.PurchasePriceMinor+_state.Settings.CashReserveMinor) &&
                    (Free(output,r.OutputItem)>=r.OutputQuantity || e.CompletedBatches>0) && (contract is not null || destination is not null))
                {
                    if(o.Fleet is not null){var fleet=AcquireFleetLogistics(o,e,output.Position);if(fleet is not null)yield return fleet;continue;}
                    var steps=new List<PlanStep>();Move(steps,o.Participant.Position,output.Position);steps.Add(new(new(ActionKind.BuyLogistics,Enterprise:e.Id)));
                    yield return new("BuyLogistics",e.Id.Value.ToString(System.Globalization.CultureInfo.InvariantCulture),240000*_state.Settings.ExpansionWeight/100,steps.ToArray());
                }
                continue;
            }
            if(contract is not null)
            {
                if(!system.Queue.Any(j=>j.ContractId==contract.Id && j.Enabled))
                {
                    if (industrial && system.Trip is { InboundSource.Value:0 }) continue;
                    yield return One("ConfigureContract",contract.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),800000,
                        new(industrial ? ActionKind.SetLogisticsContract : ActionKind.QueueLogisticsJob,
                            Logistics:system.Id,ContractId:contract.Id,Enabled:true));
                }
                else if(!system.Enabled)yield return One("ConfigureContract","EnableOutput",790000,new(ActionKind.SetLogisticsEnabled,Logistics:system.Id,Direction:LogisticsDirection.Output,Enabled:true));
            }
            if(contract is not null)continue;
            if(o.Account.AvailableMinor<(UsesStrategicMedium ? OperatingReserve(o) : _state.Settings.CashReserveMinor))
            {
                if (system.Trip is not null) continue;
                if(system.Enabled)yield return One("PauseLogistics","CashReserve",250000,new(ActionKind.SetLogisticsEnabled,Logistics:system.Id,Direction:LogisticsDirection.Output,Enabled:false));
                if(system.InboundEnabled)yield return One("PauseLogistics","InboundCashReserve",250000,new(ActionKind.SetLogisticsEnabled,Logistics:system.Id,Direction:LogisticsDirection.Inbound,Enabled:false));
                continue;
            }
            if (ExtractionRoute(o,system,e,input,r) is { } supply) yield return supply;
            if(!industrial && !UsesStrategicMedium && destination is not null && Free(output,r.OutputItem)>0)
            {
                if(!system.Queue.Any(j=>j.OwnDestination==destination.InputId && j.Enabled))
                    yield return One("ConfigureOutput",destination.Id.ToString(),200000,new(ActionKind.QueueLogisticsJob,Logistics:system.Id,Destination:destination.InputId,Enabled:true));
                else if(!system.Enabled)yield return One("ConfigureOutput","Enable",190000,new(ActionKind.SetLogisticsEnabled,Logistics:system.Id,Direction:LogisticsDirection.Output,Enabled:true));
            }
            // Не занимаем место для строительства новой поставкой. Уже принятый
            // рейс сохраняет груз и обязательства даже после выключения направления.
            if (o.Development?.Preparing.Contains(e.Id.Value)==true)
            {
                if (system.InboundEnabled && system.Queue.Any(q=>q.Enabled && (q.Destination==input.Id || q.InboundSource.Value!=0)))
                    yield return One("PauseLogistics","ExpansionMaterials",250000,new(ActionKind.SetLogisticsEnabled,
                        Logistics:system.Id,Direction:LogisticsDirection.Inbound,Enabled:false));
                continue;
            }
            foreach(var ingredient in r.Ingredients)
            {
            if(Free(input,ingredient.ItemId)>=InputTarget(o,input,r,ingredient))continue;
            var source=o.Buildings.Where(b=>b.Kind is BuildingKind.Warehouse or BuildingKind.Shop && Free(Inventory(o,b.InputId),ingredient.ItemId)>0 &&
                Distance(o.Map,input.Position,b.Position)>=0).OrderBy(b=>Distance(o.Map,input.Position,b.Position)).ThenBy(b=>b.Id.Value).FirstOrDefault();
            if(source is null)continue;
            if(!system.Queue.Any(j=>j.InboundSource==source.InputId && j.Enabled))
                yield return One("ConfigureInbound",source.Id.ToString(),210000,new(ActionKind.QueueLogisticsJob,Logistics:system.Id,Source:source.InputId,Enabled:true));
            else if(!system.InboundEnabled)yield return One("ConfigureInbound","Enable",205000,new(ActionKind.SetLogisticsEnabled,Logistics:system.Id,Direction:LogisticsDirection.Inbound,Enabled:true));
            }
        }
    }
}
