using System.Reflection;
using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;

// Воспроизводимый опыт на двух независимых загрузках. Только в инструменте допускаем
// замену контроллера на границе без ожидающих команд. Обе ветви проходят обычный Step.
if (args.Length != 1) throw new ArgumentException("Expected M1 recovery checkpoint at t12500");
foreach (bool replace in new[]{false,true})
{
    var session=CheckpointStore.Load(args[0]).Session;
    session.RestoreControllers(AlgorithmPolicies.Restore);
    var engine=session.Engine;
    ParticipantId actor=new(1);
    var controllers=(IController[])typeof(GameSession).GetField("_controllers",BindingFlags.NonPublic|BindingFlags.Instance)!.GetValue(session)!;
    int index=Array.FindIndex(controllers,c=>c.Actor==actor);
    var saved=controllers[index].Capture();
    var settings=JsonSerializer.Deserialize<AlgorithmState>(saved.StateJson,SimulationJson.Options)!.Settings;
    if (saved.PendingCommandIds.Length!=0) throw new InvalidOperationException("Not a clean barrier");
    if (replace) controllers[index]=new EntrepreneurController(settings);
    var before=engine.ObserveController(actor,true);
    var plant=before.Enterprises.Single();
    if (plant.Workshops.Length!=2 || plant.Workshops.Any(w=>w.ReasonCode!="NoBoxes"))
        throw new InvalidOperationException("Expected two stalled workshops");
    var service=before.Retail!.Service.Single(s=>s.Id==plant.Id.Value && s.Kind=="plant");
    var box=before.ProductionContent!.Rules.Imports.Single(i=>i.ItemId=="box");
    var bag=before.Inventories.Single(i=>i.Id==before.Participant.InventoryId);
    var bay=before.Inventories.Single(i=>i.Id.Value==service.Inventory);
    var helper=typeof(AlgorithmicController).GetMethod("IndustrialDelivery",BindingFlags.Instance|BindingFlags.NonPublic)!;
    // Только диагностический вызов V1 на копии наблюдения, без отправки команд.
    string? Delivery(bool clearBag,bool clearPreparation)
    {
        var view=before with
        {
            Inventories=[..before.Inventories.Select(i=>clearBag && i.Id==bag.Id ? i with { OccupiedVolume=0,Stock=[] } : i)],
            Development=clearPreparation ? before.Development! with {Preparing=[]} : before.Development
        };
        var job=helper.Invoke(AlgorithmicController.Restore(saved),[view,plant,view.Retail,view.Economics!.Industry]);
        return job?.GetType().GetProperty("Reason")!.GetValue(job)?.ToString();
    }
    var interventions=new { actual=Delivery(false,false),empty=Delivery(true,false),released=Delivery(false,true),both=Delivery(true,true) };
    var hash=engine.ComputeStateHash();
    var actions=new List<object>();
    session.ControllerDecided+=t=>
    {
        if (t.Actor!=actor || t.Decision.Actions.IsEmpty) return;
        var a=t.Decision.Actions[0];
        actions.Add(new{t.Tick,t.Decision.Goal,t.Decision.Reason,a.Kind,a.ItemId,a.Quantity,a.Source,a.Destination,a.Target});
    };
    int last=engine.HistoryCounts.Events;
    for (int i=0;i<180;i++) { session.Step(); if (engine.WaitingForBallots) session.PumpVoting(); }
    var events=engine.EventsSince(last).Where(e=>e.ActorId==actor && (e.ItemId=="box" ||
        e.Type is "ProductionCompleted" or "CommandRejected" or "BoxesUsed")).ToArray();
    var after=engine.ObserveController(actor,true).Enterprises.Single();
    Console.WriteLine(JsonSerializer.Serialize(new{replace,hash,before.Tick,before.Account.AvailableMinor,settings.CashReserveMinor,
        bag,bay,before.Development!.Preparing,box,stock=before.ProductionContent.Imports.Single(i=>i.ItemId=="box"),
        input=before.Inventories.Single(i=>i.Id==plant.InputId),interventions,actions,events,
        start=plant.Workshops,end=after.Workshops},SimulationJson.Options));
    if (replace && (!events.Any(e=>e.Type=="BoxesUsed") ||
        after.Workshops.Zip(plant.Workshops).Any(pair=>pair.First.CompletedBatches<=pair.Second.CompletedBatches)))
        throw new InvalidOperationException("Recovery not demonstrated");
}
