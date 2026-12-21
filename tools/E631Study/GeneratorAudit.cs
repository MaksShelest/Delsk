using System.Reflection;
using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;

internal static class GeneratorAudit
{
    internal static void Lines(string snapshot)
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(snapshot));
        var root=doc.RootElement;
        var o=root.GetProperty("observation").Deserialize<ControllerObservation>(SimulationJson.Options)!;
        var cfg=root.GetProperty("settings").Deserialize<ControllerSettings>(SimulationJson.Options)!;
        var m=new BusinessMemory {Sales=root.GetProperty("sales").Deserialize<List<SalesBucket>>(SimulationJson.Options)!};
        var b=new Business(o,cfg,m);
        var primary=b.Lines.MaxBy(x=>x.Margin)!;
        var second=b.Lines.Where(x=>x.Id==primary.Id && x!=primary).MaxBy(x=>x.Margin)!;
        Strategy.Review(b);
        var original=m.Proposals.ToArray();
        typeof(Strategy).GetMethod("Evaluate",BindingFlags.NonPublic|BindingFlags.Static)!.Invoke(null,[b,second]);
        Console.WriteLine(JsonSerializer.Serialize(new {primary=primary.Workshop.Id,other=second.Workshop.Id,
            lines=b.Lines.Select(x=>new{x.Product,x.Margin,x.Blocker,x.Paid}),original,
            extra=m.Proposals.Except(original).ToArray()},SimulationJson.Options));
    }

    internal static void Rank(string snapshot)
    {
        using var doc=JsonDocument.Parse(File.ReadAllBytes(snapshot));
        var o=doc.RootElement.GetProperty("observation").Deserialize<ControllerObservation>(SimulationJson.Options)!;
        var cfg=doc.RootElement.GetProperty("settings").Deserialize<ControllerSettings>(SimulationJson.Options)!;
        var fleet=o.Fleet!;
        var truck=fleet.Vehicles.First(x=>x.Model.EquipmentTypeId==null && !x.Model.MaterialsOnly).Model;
        var other=fleet.Models.First(x=>x.Id!=truck.Id && x.EquipmentTypeId==null && !x.MaterialsOnly).Id;
        // Повтор фиксированной цены и одной короткой альтернативы E6.A2.
        // Изменяем только период пересмотра зарплаты, затем только механизм оценки.
        var data=new List<object>();
        foreach (var mode in new[]{"Start","Operate","Recover","Liquidity","Invest"})
        foreach (var version in new[]{"B","C","P"})
        {
            var scores=new HashSet<long>();
            foreach (int period in new[]{30,60,120})
            {
                var mem=new BusinessMemory{Strategy=mode,Economy=version=="B"?null:new(){Planning=version=="P"}};
                var b=new Business(o,cfg with {WageReviewTicks=period},mem);
                var options=new Options(b,null);
                var line=b.Lines.Single();
                Assets.Invest(b,options,new(line.Id,"BuyTruck",line.Product,other,null,truck.PriceMinor,60000,24000,20));
                options.Add(line,"Now","Control",line.Product,1,1,400,0,10,0,[new(ActionKind.MoveTo,Target:line.Input.Position)]);
                var (best,rank)=options.Select(o.Tick+5);
                long score=rank.Single(x=>x.Goal=="BuyTruck").Score;
                scores.Add(score);
                data.Add(new {version,mode,period,best.Goal,capitalScore=score,nowScore=rank.Single(x=>x.Goal=="Now").Score,
                    model=other,cost=truck.PriceMinor,benefit=60000,horizon=24000,risk=20});
            }
            if ((version=="B")== (scores.Count==1)) throw new InvalidDataException("Wage clock");
        }
        Console.WriteLine(JsonSerializer.Serialize(data,SimulationJson.Options));
    }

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
