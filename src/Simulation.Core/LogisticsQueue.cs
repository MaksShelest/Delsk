namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private static string JobKey(long contract, long destination, long source) => contract != 0 ? $"contract:{contract}" :
        source != 0 ? $"input:{source}" : $"output:{destination}";
    private static void UpsertLogisticsJob(LogisticsState l, long contract, long destination, long source, bool enabled)
    {
        string key = JobKey(contract, destination, source);
        int index = l.Queue.FindIndex(j => j.Key == key);
        if (index < 0)
        {
            if (l.Queue.Count >= 64) throw new RuleViolation("LogisticsQueueFull");
            l.Queue.Add(new(key, contract, new(destination), new(source), enabled, 0));
        }
        else l.Queue[index] = l.Queue[index] with { Enabled = enabled };
    }
    private static void ReplacePrimaryOutput(LogisticsState l, long contract, long destination, bool enabled)
    {
        string key = JobKey(contract, destination, 0);
        if ((l.Contract != 0 || l.Destination != 0) && JobKey(l.Contract, l.Destination, 0) != key)
            l.Queue.RemoveAll(j => j.Key == JobKey(l.Contract, l.Destination, 0));
        UpsertLogisticsJob(l, contract, destination, 0, enabled);
    }
    private void QueueLogisticsJob(ActorState actor, CommandEnvelope c)
    {
        if (!_logistics.TryGetValue(c.Action.Logistics.Value, out var l) || l.Owner != actor.Id)
            throw new RuleViolation("NotAvailable");
        var a = c.Action;
        if (a.Quantity != 0) throw new RuleViolation("QuantityFromCapacity");
        if (a.ItemId != "") throw new RuleViolation("ItemFromProduction");
        if (a.ContractId < 0 || a.Source.Value < 0 || a.Destination.Value < 0 ||
            (a.ContractId > 0 ? 1 : 0) + (a.Source.Value > 0 ? 1 : 0) + (a.Destination.Value > 0 ? 1 : 0) != 1)
            throw new RuleViolation("InvalidLogisticsJob");
        if (a.ContractId != 0 && !_deliveryContracts.Any(d => d.Id == a.ContractId && d.Supplier.Value == actor.Id &&
                (!a.Enabled || d.ClosedTick is null)) ||
            a.Source.Value != 0 && !IsOwnLogisticsStorage(actor.Id, a.Source.Value) ||
            a.Destination.Value != 0 && !IsOwnLogisticsDestination(l, a.Destination.Value))
            throw new RuleViolation("NotAvailable");
        if (a.Enabled && OwnProductionDestination(l, a.Destination.Value) is { } production &&
            !ProductionOutputs(_enterprises[l.Enterprise]).Any(item=>ProductionUses(production,item)))
            throw new RuleViolation("IncompatibleRecipe");
        UpsertLogisticsJob(l, a.ContractId, a.Destination.Value, a.Source.Value, a.Enabled);
        Emit("LogisticsJobQueued", actor.Id, l.Id, reason: JobKey(a.ContractId, a.Destination.Value, a.Source.Value), command: c.CommandId);
    }
    private void SetLogisticsEnabled(ActorState actor, CommandEnvelope c)
    {
        if (!_logistics.TryGetValue(c.Action.Logistics.Value, out var l) || l.Owner != actor.Id)
            throw new RuleViolation("NotAvailable");
        if (!Enum.IsDefined(c.Action.Direction)) throw new RuleViolation("InvalidLogisticsDirection");
        if (c.Action.Direction == LogisticsDirection.Inbound) l.InboundEnabled = c.Action.Enabled;
        else l.Enabled = c.Action.Enabled;
        Emit("LogisticsDirectionSet", actor.Id, l.Id, reason: $"{c.Action.Direction}:{c.Action.Enabled}", command: c.CommandId);
    }
    private LogisticsPlanData LogisticsPlan(LogisticsState l)
    {
        var candidates = new List<(LogisticsJobView Job, LogisticsPlanData Plan, int Priority, long Deadline)>();
        string reason = "UserPaused";
        var enterprise = _enterprises[l.Enterprise];
        bool shortage = UnitsFor(l.Enterprise).Any(e=>e.Enabled && e.Recipe.Ingredients.Any(i=>_economy.Inventories[e.Input].Free(i.ItemId)<i.Quantity));
        foreach (var job in l.Queue.OrderBy(j => j.Key, StringComparer.Ordinal))
        {
            bool input = job.InboundSource.Value != 0 || job.Source.Value!=0 && job.Destination.Value==enterprise.Input;
            if (!job.Enabled || !(input ? l.InboundEnabled : l.Enabled)) continue;
            try
            {
                var plan = job.Source.Value!=0 ? TransportPlan(l,job) : input ? InboundLogisticsPlan(l, job.InboundSource.Value) :
                    OutputLogisticsPlan(l, job.ContractId, job.OwnDestination.Value) with { OwnDestination = job.OwnDestination.Value, GoodsSource = l.Source };
                bool urgent = shortage;
                long slack = long.MaxValue;
                if (!job.Delegated && ContinuousSupply is { } rules && plan.OwnDestination != 0 &&
                    _enterprises.Values.FirstOrDefault(e => e.Input == plan.OwnDestination) is { } receiver)
                {
                    (plan, urgent, slack) = BufferedRoute(l, job, plan, receiver, rules);
                }
                if (job.Delegated)
                {
                    var policy=enterprise.Delegation!.Policy;
                    if (FreightCost(l,plan)>_economy.Accounts[_actors[l.Owner].Account].Available-policy.ReserveMinor)
                        throw new RuleViolation("NoMoney");
                    urgent=input && _economy.Inventories[enterprise.Input].Free(job.ItemId)==0;
                    slack=job.LastServed;
                    if (PlansSeries(policy) && input && ContinuousSupply is {} supply && ProductionUses(enterprise,job.ItemId))
                    {
                        long volume=_items[job.ItemId].UnitVolume;
                        long load=MinimumFreightHandling(l)*l.MinimumCrew;
                        long lead=plan.LegTicks+2*((plan.Quantity*volume-1)/load+1);
                        var at=_economy.Inventories[l.VehicleId==0 ? l.Source : l.Cargo].Position;
                        lead+=FreightTravelTicks(l,_map.FindPath(at,plan.Path[0]));
                        var stock=EstimateSupply(enterprise,job.ItemId,0,lead,supply,mandate:policy);
                        slack=stock.CoverageTicks-lead;
                        urgent=slack<=Living!.ReviewTicks;
                        // Не ждать уже оплаченную выдачу или остановившийся карьер.
                        long fill=(l.CargoCapacity/volume*supply.DispatchLoadPercent+99)/100;
                        if (!urgent && plan.Quantity<Math.Min(fill,stock.Deficit) &&
                            _equipment.Values.Any(m=>m.Storage==plan.GoodsSource &&
                                m is {Mode:EquipmentMode.Automatic,Batch:not null} &&
                                m.Group.Headcount>=m.Characteristics.MinimumCrew && !EquipmentFull(m)))
                            throw new RuleViolation("GroupingCargo");
                    }
                }
                int priority = job.ContractId != 0 ? 0 : input ? (urgent ? 1 : 3) : 2;
                long deadline = job.ContractId != 0 ? _deliveryContracts[plan.Index].DeadlineTick : slack;
                candidates.Add((job, plan with { JobKey = job.Key }, priority, deadline));
            }
            catch (RuleViolation ex) { reason = ex.ReasonCode; }
        }
        if (candidates.Count == 0) throw new RuleViolation(reason);
        int bestPriority = candidates.Min(c => c.Priority);
        long bestDeadline = candidates.Where(c => c.Priority == bestPriority).Min(c => c.Deadline);
        var equal = candidates.Where(c => c.Priority == bestPriority && c.Deadline == bestDeadline)
            .OrderBy(c => c.Job.LastServed).ThenBy(c => c.Job.Key, StringComparer.Ordinal).ToArray();
        long oldest = equal[0].Job.LastServed;
        var ties = equal.Where(c => c.Job.LastServed == oldest).ToArray();
        // Pure selection: vacancy/cost reads consume no PRNG and cannot change the winner.
        // Initial equal jobs use a seed-derived offset; successful dispatches rotate oldest first.
        int offset = (int)((_config.Seed ^ (ulong)l.Id) % (ulong)ties.Length);
        return ties[offset].Plan;
    }
    private void ValidateLogisticsQueue(LogisticsState l)
    {
        if (l.Queue.Count > 64 || l.DispatchCount < 0 || l.DispatchCount > Tick || l.Completed > l.DispatchCount ||
            l.Queue.Select(j => j.Key).Distinct(StringComparer.Ordinal).Count() != l.Queue.Count ||
            l.Queue.Where(j => j.LastServed > 0).Select(j => j.LastServed).Distinct().Count() != l.Queue.Count(j => j.LastServed > 0))
            throw new InvalidOperationException("Invalid logistics queue");
        foreach (var j in l.Queue)
        {
            if (j.Delegated && (Living==null || _enterprises[l.Enterprise].Delegation==null ||
                j.Source.Value==0 || !_items.ContainsKey(j.ItemId)))
                throw new InvalidOperationException("Invalid delegated route");
            if (j.StockTarget is { } target && (!target.Valid || EconomyRules.Workshops?.CyclePercent is null ||
                j.Source.Value == 0 || j.Destination.Value != _enterprises[l.Enterprise].Input))
                throw new InvalidOperationException("Invalid route stock target");
            long contract = j.ContractId, destination = j.OwnDestination.Value, source = j.InboundSource.Value;
            if(j.Source.Value!=0)
            {if(!TransportSource(l.Owner,j.Source.Value) || !_buildings.Values.Any(b=>b.Owner==l.Owner && b.Input==j.Destination.Value) || j.Key!=TransportKey(j.Source.Value,j.Destination.Value,j.ItemId) || j.LastServed<0 || j.LastServed>l.DispatchCount)throw new InvalidOperationException("Invalid transport job");continue;}
            if (contract < 0 || destination < 0 || source < 0 || (contract > 0 ? 1 : 0) + (destination > 0 ? 1 : 0) + (source > 0 ? 1 : 0) != 1 ||
                j.Key != JobKey(contract, destination, source) || j.LastServed < 0 || j.LastServed > l.DispatchCount ||
                contract != 0 && !_deliveryContracts.Any(d => d.Id == contract && d.Supplier.Value == l.Owner) ||
                source != 0 && !IsOwnLogisticsStorage(l.Owner, source) || destination != 0 && !IsOwnLogisticsDestination(l, destination))
                throw new InvalidOperationException("Invalid queued logistics job");
        }
        if (l.Trip is { } t && !l.Queue.Any(j => j.Key == t.JobKey && j.ContractId == t.ContractId &&
                (j.Source.Value!=0 || j.InboundSource == t.InboundSource && (t.InboundSource.Value != 0 || j.OwnDestination == t.OwnDestination)) && j.LastServed == l.DispatchCount))
            throw new InvalidOperationException("Logistics trip has no dispatched queue job");
    }
}
