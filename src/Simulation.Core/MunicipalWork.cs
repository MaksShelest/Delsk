namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private const string MunicipalJob = "MunicipalShift";
    private Cell? TownHall => _config.Layout?.CivicObjects.Single(c => c.Kind=="town_hall").Entry;

    private ActionAccess ShiftAccess(ActorState actor, bool cancel)
    {
        if (Policy is not { Contracts: not ContractAccess.Disabled } p || TownHall is not {} hall)
            return new(ActionReach.AtLocation,[],"NotAvailable");
        string reason = actor.Position != hall ? "NotAtLocation" :
            cancel ? actor.Job?.Kind == MunicipalJob ? "Allowed" : "NotAvailable" :
            actor.Job != null || HasSale(actor.Id) || HasTransfer(actor.Id) || DrivenVehicle(actor.Id) != null ? "ParticipantBusy" :
            p.Contracts == ContractAccess.Recovery && _economy.Accounts[actor.Account].Balance >= p.RecoveryMinor ?
                "RecoveryOnly" : "Allowed";
        return new(ActionReach.AtLocation,[hall],reason);
    }

    private void MunicipalShift(ActorState actor, CommandEnvelope command)
    {
        RequireActionLocation(actor,command.Action);
        if (command.Action.Kind == ActionKind.CancelMunicipalShift)
        {
            long id = actor.Job!.Id;
            actor.Job = null;
            Emit("MunicipalShiftCancelled",actor.Id,id,command:command.CommandId);
            return;
        }
        RequireIdle(actor);
        long end = Tick + Policy!.ShiftTicks;
        actor.HeadingX = actor.HeadingZ = 0;
        actor.Job = new(_nextId++,MunicipalJob,Tick,end,[],"",0,"",command.CommandId);
        Emit("MunicipalShiftStarted",actor.Id,actor.Job.Id,quantity:end,command:command.CommandId);
    }

    private void CompleteShift(ActorState actor, PersonalJob job)
    {
        var policy = Policy!;
        var industry = EconomyRules.Industry!;
        long gross = industry.GrossFor(policy.ShiftNetMinor,SalesRemainder(new(actor.Id)),false);
        var tx = _economy.Begin(Tick);
        tx.CreditExternal(_treasury,gross,"MunicipalShiftGrant");
        // Pay удерживает обычный налог с общим остатком получателя.
        tx.Pay(_treasury,actor.Account,gross,"MunicipalShiftPay");
        tx.Commit();
        _completedPersonalJobs.Add(job.Id);
        actor.Job = null;
        Emit("MunicipalShiftCompleted",actor.Id,job.Id,quantity:policy.ShiftTicks,
            money:gross,command:job.CommandId);
    }

    private void ValidateShift(ActorState actor, PersonalJob job)
    {
        var command = _seenCommands[job.CommandId];
        if (Policy is not { Contracts: not ContractAccess.Disabled } p || actor.Position != TownHall ||
            actor.HeadingX != 0 || actor.HeadingZ != 0 || DrivenVehicle(actor.Id) != null ||
            job.CompletionTick != job.StartTick+p.ShiftTicks || job.Path.Length != 0 || job.Quantity != 0 ||
            job.EquipmentId != 0 || job.CapacityHold != "" || job.Item != "" ||
            command.ActorId.Value != actor.Id || command.Action.Kind != ActionKind.StartMunicipalShift ||
            !_results.TryGetValue(job.CommandId,out var start) || start.Status != ResultStatus.Accepted ||
            start.AppliedTick != job.StartTick || !_events.Any(e => e.Type == "MunicipalShiftStarted" &&
                e.CommandId == job.CommandId && e.EntityId == job.Id && e.Quantity == job.CompletionTick))
            throw new CheckpointException("InvalidMunicipalShift");
    }
}
