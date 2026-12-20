using System.Reflection;
using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;

internal static class GeneratorAudit
{
    // Локальная модификация того же снимка, что в пробе H05. Допуск одной линии,
    // без смены сметы, настроек, состояния складов или процедуры выбора.
    internal static void Check(string snapshot)
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(snapshot));
        var o=doc.RootElement.GetProperty("observation").Deserialize<ControllerObservation>(SimulationJson.Options)!;
        var cfg=doc.RootElement.GetProperty("settings").Deserialize<ControllerSettings>(SimulationJson.Options)!;
        var l=new Business(o,cfg,new()).Lines.Single();
        var w=l.Workshop;
        var blocked=w with {Id=w.Id+100000, ReasonCode="NoBoxes", BatchWageMinor=4};
        var plant=l.Plant with {Level=2,Workshops=[w,blocked]};
        var state=o with {Account=o.Account with {BalanceMinor=1000000},Equipment=[],OwnLogistics=[],
            Fleet=o.Fleet! with {Vehicles=[],OwnRequests=[],CatalogWaits=[]},
            Buildings=[..o.Buildings.Select(x=>x.Id.Value==l.Id?x with{Level=2}:x)],Enterprises=[plant]};
        var memory=new BusinessMemory();
        memory.Sales.Add(new(l.Product,o.Tick/250,45,33750));
        var b=new Business(state,cfg,memory);
        Strategy.Review(b);
        var baseline=memory.Proposals.ToArray();
        // Внешний инструмент не меняет видимость Strategy.Evaluate в игровом коде.
        typeof(Strategy).GetMethod("Evaluate",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[b,b.Lines[0]]);
        var added=memory.Proposals.Except(baseline).Single();
        if (baseline.Length!=0 || added.Goal!="BuyMachine") throw new InvalidDataException("H05");
        var options=new Options(b,null);
        Assets.Invest(b,options,added);
        var evaluated=options.Select(state.Tick).Item1;
        Console.WriteLine(JsonSerializer.Serialize(new {o.Tick,l.Product,lines=b.Lines.Select(x=>new{x.Blocker,x.Margin}),
            baseline,added,evaluated.Goal,evaluated.Details.Constraint},SimulationJson.Options));
    }
}
