using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;

using var doc=JsonDocument.Parse(File.ReadAllBytes(args.Single()));
var o=doc.RootElement.GetProperty("observation").Deserialize<ControllerObservation>(SimulationJson.Options)!;
var cfg=doc.RootElement.GetProperty("settings").Deserialize<ControllerSettings>(SimulationJson.Options)!;
var line=new Business(o,cfg,new()).Lines.Single();
var item=line.Product;
var fleet=o.Fleet!;
var truck=fleet.Vehicles.First(x=>x.Model.EquipmentTypeId==null && !x.Model.MaterialsOnly).Model;
var same=truck.Id;
var other=fleet.Models.First(x=>x.Id!=same && x.EquipmentTypeId==null && !x.MaterialsOnly).Id;
var m=new BusinessMemory();
var before=o.Tick-100;
var p=new Project(line.Id,"BuyMachine",item,1000,2000,24000,before,10,20000,Useful:before);
m.Investments.Add(p);
m.Investments.Add(p with { Goal="BuyTruck" });
m.Investments.Add(p with { Goal="UpgradeShop",Useful=0,InitialLevel=1 });
var upgraded=o with {
    Buildings=[..o.Buildings.Select(b=>b.Kind==BuildingKind.Shop ? b with {Level=2}:b)],
    Economics=o.Economics! with { Receipts=[new(item,3,2000,"probe")] }
};
m.Observe(upgraded);
m.Observe(upgraded);
var ledger=m.Paid(item,o.Tick);
var projects=m.Investments.Select(x=>new{x.Goal,x.Receipts,x.Deployed,x.Useful}).ToArray();
if(ledger.Minor!=2000 || projects.Sum(x=>x.Receipts)!=4000 ||
    projects[2].Deployed==0 || projects[2].Useful!=0) throw new Exception("Учёт проектов");
// В день смены корзины четыре корзины охватывают 750 завершённых тиков и текущий.
// Падение с 12/750 до 8/600 ошибочно принимается за успех при знаменателе 1000.
var metrics=new BusinessMemory();
metrics.Investments.Add(p with {BaselineUnits=12,Units=8,Useful=o.Tick-600});
metrics.Assess(o);
var status=metrics.Investments[0].Status;
// Искусственно одинаковая смета изолирует единственное условие по идентификатору.
// Это не заявка на покупку более дорогой модели.
object Rank(string model,int wagePeriod,string mode)
{
    var b=new Business(o,cfg with { WageReviewTicks=wagePeriod },new(){Strategy=mode});
    var options=new Options(b,null);
    var l=b.Lines.Single();
    Assets.Invest(b,options,new(l.Id,"BuyTruck",item,model,null,truck.PriceMinor,60000,24000,20));
    options.Add(l,"Now","Control",item,1,1,400,0,10,0,[new(ActionKind.MoveTo,Target:l.Input.Position)]);
    var (best,scores)=options.Select(o.Tick+5);
    return new{model,wagePeriod,mode,best.Goal,capitalScore=scores.FirstOrDefault(x=>x.Goal=="BuyTruck")?.Score,
        nowScore=scores.First(x=>x.Goal=="Now").Score};
}
var ranks=(from period in new[]{30,60,120}
           from mode in new[]{"Start","Operate","Recover","Liquidity","Invest"}
           select Rank(other,period,mode)).ToArray();
var retry=new BusinessMemory();
var pauses=Enumerable.Range(0,7).Select(j=>{
    retry.Reject("path","NoPath",o.Tick+j*200,cfg.BlockedRetryTicks);
    return retry.Failures.Single().Until-o.Tick-j*200;
}).ToArray();
var deadline=Flow.Deadline([(0,18,16),(9,18,16)],32);
var depleted=Resources.Yield(o.Resources.First() with {Stock=0,Reserved=0,Capacity=100,
    RegenerationQuantity=1,RegenerationTicks=240},0,0,120,2,4);
if(deadline!=18 || depleted!=0) throw new Exception("Ограничения");
// Повтор выбора с общей памятью до команды и восстановление при pending.
var live=new EntrepreneurController(cfg);
var decision=live.Decide(o,[]);
var again=new EntrepreneurController(cfg).Decide(o,[]);
string Encode<T>(T x)=>JsonSerializer.Serialize(x,SimulationJson.Options);
if(Encode(decision)!=Encode(again) || decision.Actions.Length!=1) throw new Exception("Решение");
live.CommandSubmitted("pending");
var copy=EntrepreneurController.Restore(live.Capture());
var wait=copy.Decide(o,[]);
if(wait.Reason!="AwaitingValidation" || wait.Actions.Length!=0)throw new Exception("Восстановление");
// Тест стратегии. Две линии одного здания, выгоднее на бумаге та, где нет коробок.
// Локальная подстановка полей не утверждает достижимость всего снимка в игре.
object Review(bool includeBlocked,bool boostBlocked)
{
    var w=line.Workshop;
    var blocked=w with {Id=w.Id+100000, ReasonCode="NoBoxes", BatchWageMinor=boostBlocked?4:6};
    var e=line.Plant with {Level=2,Workshops=includeBlocked?[w,blocked]:[w]};
    var state=o with {Account=o.Account with {BalanceMinor=1000000},Equipment=[],OwnLogistics=[],
        Fleet=fleet with {Vehicles=[],OwnRequests=[],CatalogWaits=[]},
        Buildings=[..o.Buildings.Select(x=>x.Id.Value==line.Id?x with{Level=2}:x)],Enterprises=[e]};
    var mem=new BusinessMemory();
    mem.Sales.Add(new(item,o.Tick/250,45,33750));
    var business=new Business(state,cfg,mem);
    Strategy.Review(business);
    return new{includeBlocked,boostBlocked,lines=business.Lines.Select(x=>new{x.Blocker,x.Margin}),
        offers=mem.Proposals.Select(x=>x.Goal),mem.Review};
}
var comparison=new[]{Review(false,false),Review(true,false),Review(true,true)};
Console.WriteLine(JsonSerializer.Serialize(new{comparison,tick=o.Tick,line.Id,item,ledger=ledger.Minor,projects,
    status,ranks,duplicate=Rank(same,60,"Invest"),pauses,deadline,depleted,decision.Goal,wait.Reason},
    new JsonSerializerOptions{WriteIndented=true}));
