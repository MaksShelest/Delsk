using Agents.Algorithmic;
using Simulation.Core;
using System.Collections.Immutable;

sealed partial class Bench
{
    // Вторая пара. Все четыре участника начинают обычную партию и действуют до конца.
    // Момент разветвления зависит только от уже наблюдаемого состояния.
    public string Natural(string id,ControllerSettings settings,IEnumerable<ControllerSettings> peers)
    {
        const int end = 1400;
        AlgorithmicController New(ControllerSettings p) =>
            new(p,AlgorithmicController.RuntimeSeed(d.Seed,p.ActorId),d.Participants.Select(x=>x.Id));
        var player = new Switcher(New(settings));
        s.AttachControllers([player,..peers.Select(New)]);
        var initial = Engine.CapitalOf(Owner);
        while(Tick<end)
        {
            s.AdvanceTo(Tick+5);
            var o = Engine.ObserveController(Owner,true);
            if (o.Enterprises is [{ Enabled:true, CompletedBatches:>=2, RecipeId:"saw_planks" }] &&
                o.Economics?.Handcart?.Attached==true && !o.Participant.Busy && o.Fleet!.Vehicles.IsEmpty &&
                o.Inventories.Single(x=>x.Id==o.Participant.InventoryId).OccupiedVolume==0)
                break;
        }
        var start=Tick;
        var opening=Engine.ComputeStateHash();
        var prefix=s.ComputeControllerStateHash();
        var before=Engine.CapitalOf(Owner);
        var position=Engine.Observe(Owner).Participant.Position;
        var at=Engine.Observe(Owner).OwnEnterprises.FirstOrDefault();
        if(id=="N2") player.ContinueManually();
        var reasons=new Dictionary<string,int>();
        long busy=0,loadedTravel=0;
        s.StateSampled+=w=>
        {
            var p=w.Participants.Single(x=>x.Id==Owner);
            if(p.Busy) busy++;
            if(p.Destination!=null && w.Inventories.Single(i=>i.Id==p.InventoryId).OccupiedVolume>0) loadedTravel++;
            var e=w.Enterprises.FirstOrDefault(x=>x.OwnerId==Owner);
            if(e!=null) reasons[e.ReasonCode]=reasons.GetValueOrDefault(e.ReasonCode)+1;
        };
        s.AdvanceTo(end);
        Engine.ValidateInvariants();
        var events=Engine.EventsSince(0).Where(x=>x.ActorId==Owner && x.Tick>start).ToArray();
        long Sum(string type,string item) => events.Where(e=>e.Type==type && e.ItemId==item).Sum(e=>e.Quantity);
        var turns=s.ControllerTurnMetadata.Where(t=>t.Actor==Owner && t.Tick>=start && t.CommandIds.Length>0).ToArray();
        Write(new { id,config=Digest(d),initial,ticks=Tick,start,opening,prefix,before,position,
            completedBefore=at?.CompletedBatches,recipe=at?.RecipeId,workBefore=at?.WorkDone,busy,loadedTravel,reasons,
            output=Sum("ProductionCompleted","plank"),exported=Sum("CapitalSaleSettled","plank"),
            gross=events.Where(x=>x.Type=="CapitalSaleSettled" && x.ItemId=="plank").Sum(x=>x.AmountMinor),
            decisions=turns.GroupBy(x=>x.Decision.Goal).ToDictionary(g=>g.Key,g=>g.Count()),
            failures=events.Where(x=>x.Type=="CommandRejected").GroupBy(x=>x.ReasonCode).ToDictionary(g=>g.Key,g=>g.Count()),
            cashBook=CashBook(start),cash=Cash,capital=Engine.CapitalOf(Owner),hash=Engine.ComputeStateHash(),
            controllers=s.ComputeControllerStateHash(),tape=Digest(s.CommandTape) });
        return opening+prefix;
    }
}

sealed class Switcher(AlgorithmicController medium) : IController
{
    IController active=medium;
    public void ContinueManually()=>active=new Reference("N2",medium){Active=true};
    public ParticipantId Actor=>active.Actor;
    public bool UsesEconomicPlanning=>true;
    public ControllerCheckpoint Capture()=>active.Capture();
    public void CommandSubmitted(string commandId)=>active.CommandSubmitted(commandId);
    public ControllerDecision Decide(ControllerObservation o, ImmutableArray<CommandResult> feedback)=>active.Decide(o,feedback);
}
