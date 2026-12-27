using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

public sealed partial class PortfolioTests
{
    private static EntrepreneurController WithHistory(GameSession s)
    {
        var agent=new EntrepreneurController(Settings,"V13");
        var l=View(s,agent).Lines[0];
        agent.Memory.Sales.Add(new(l.Product,s.Engine.Tick/250,165,165*618));
        agent.Memory.Portfolio!.History.Add(new(){Id=l.Workshop.Id,Recipe=l.Recipe.Id,Samples=50,Starved=35});
        return agent;
    }

    [Fact]
    public void FullSourceCallsForCollectionInsteadOfASecondMachine()
    {
        var s=City();
        var site=s.Engine.Configuration().ResourceNodes.First(x=>x.ItemId=="wood"&&!x.Rules!.Public);
        var m=Deploy(s,site.Position);
        var truck=SupplyTransportTests.Truck(s);
        var agent=WithHistory(s);
        var b=View(s,agent);
        var p=b.Portfolio!;
        p.ReviewSupply(b);
        var c=Assert.Single(p.Limits);
        Assert.Equal("MineFull",c.Reason);
        Assert.DoesNotContain(b.Memory.Proposals,x=>x.Goal=="BuyMachine");
        var options=new Options(b,null);
        Assets.Operate(b,options,b.Lines[0]);
        var choice=options.Select(b.Tick+5).Item1;
        Assert.Equal("TruckRoute",choice.Goal);
        Do(s,Assert.Single(choice.Steps));
        Until(s,()=>Count(s,b.Lines[0].Input.Id,"wood")>0,600);
        Evidence("full",new {c,m.Id,truck=truck.Id,choice.Goal,choice.Details,
            delivered=s.Engine.EventsSince(0).Where(x=>x.Type=="RouteUnloaded")});
    }

    private static ControllerDecision Barrier(GameSession s,EntrepreneurController agent,List<string> sent)
    {
        var o=s.Engine.ObserveController(agent.Actor,true);
        var sales=s.Engine.SalesAtBarrier(agent.Actor);
        if(!sales.IsDefaultOrEmpty)o=o with {Economics=o.Economics! with {Receipts=sales}};
        var d=agent.Decide(o,[..sent.Select(id=>s.Engine.Result(id)).OfType<CommandResult>()]);
        sent.RemoveAll(id=>s.Engine.Result(id)!=null);
        foreach(var cmd in d.Actions)
        {
            var id=s.Send(agent.Actor,cmd);
            agent.CommandSubmitted(id);
            sent.Add(id);
        }
        s.Step();
        return d;
    }

    [Fact]
    public void InvestmentToCombinedCollectionUsesControllerCommands()
    {
        var s=City();
        var truck=SupplyTransportTests.Truck(s);
        var site=s.Engine.Configuration().ResourceNodes.Where(x=>x.ItemId=="wood"&&!x.Rules!.Public)
            .MinBy(x=>Math.Abs(x.Position.X-103)+Math.Abs(x.Position.Z-6))!;
        var first=Deploy(s,site.Position);
        var line=Line(s);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
        Until(s,()=>Count(s,first.StorageId,"wood")>=8);
        Do(s,new(ActionKind.SetEquipmentMode,Equipment:first.Id,Mode:EquipmentMode.Off));
        var original=new Itinerary("Первый источник",[
            new([new(first.StorageId.Value,"wood",true,4)]),
            new([new(line.InputId.Value,"wood",false)])],true,LoadSplit.Equal,new(50,20,10));
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:original));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)!.Cycles>=2 && Count(s,first.StorageId,"wood")==0 &&
            Count(s,line.InputId,"wood")==0,1500);
        Do(s,new(ActionKind.SetEquipmentMode,Equipment:first.Id,Mode:EquipmentMode.Automatic));
        // Задана предыстория сбыта и нехватки сырья. Команд и проектов в памяти нет.
        var agent=WithHistory(s);
        var b=View(s,agent);
        var p=b.Portfolio!;
        long start=b.Tick;
        p.Mines.Add(new(Math.Max(0,start-1000),first.Id.Value,0,site.Position,0,90));
        p.Fleet.Add(new(Math.Max(0,start-1000),truck.Id,s.Engine.ActiveRoute(truck.Id)!.Id,0,0));
        List<PortfolioSample> reports=[];
        p.Report=x=>{if(x.Action is "ExtraMachine" or "Collection" or "Bottleneck")reports.Add(x);};
        List<string> sent=[];
        List<object> choices=[];
        long tour=0,delivered=0,assigned=0;
        long before=Line(s).CompletedBatches;
        for(int i=0;i<1800;i++)
        {
            var d=Barrier(s,agent,sent);
            if(!d.Actions.IsEmpty)
                choices.Add(new {s.Engine.Tick,d.Goal,d.Reason,actions=d.Actions.Select(x=>new{x.Kind,x.VehicleId,x.Target,x.Route}),
                    result=sent.Select(x=>s.Engine.Result(x)?.ReasonCode).ToArray()});
            var r=s.Engine.ActiveRoute(truck.Id);
            if(r?.Plan.Stops.Length==3 && r.Plan.Stops.Take(2).All(x=>x.Actions[0] is {Load:true,Item:"wood"}))
            {
                if(assigned==0)assigned=s.Engine.Tick;
                tour=r.Id;
                if(r.DeliveredVolume>0 && delivered==0)delivered=s.Engine.Tick;
            }
            if(delivered>0 && s.Engine.Tick-delivered>80 || i==260 && s.Engine.Observe(agent.Actor).OwnEquipment.Length==1)break;
        }
        var events=s.Engine.EventsSince(0).Where(x=>x.Tick>start && (x.Type=="VehiclePurchased" ||
            x.EntityId==tour && x.Tick>=assigned && x.Type.StartsWith("Route"))).ToArray();
        var equipment=s.Engine.Observe(agent.Actor).OwnEquipment;
        Evidence("autonomy",new {start,finish=s.Engine.Tick,before,after=Line(s).CompletedBatches,truck=truck.Id,
            equipment,choices,reports,events,assigned,delivered,tour});
        Assert.Contains(reports,x=>x.Action=="ExtraMachine" && x.Status=="candidate");
        Assert.True(equipment.Count(m=>m.Deployed==true)>=2);
        Assert.True(tour>0 && delivered>0);
        Assert.True(events.Where(x=>x.Type=="RouteLoaded"&&x.Tick<delivered).Select(x=>x.ReasonCode).Distinct().Count()>=2);
        var trip=events.TakeWhile(x=>x.Type!="RouteCompleted").ToArray();
        Assert.Equal(trip.Where(x=>x.Type=="RouteLoaded").Sum(x=>x.Quantity),
            trip.Where(x=>x.Type=="RouteUnloaded" && x.ReasonCode==line.InputId.Value.ToString()).Sum(x=>x.Quantity));
        Assert.True(Line(s).CompletedBatches>before);
    }
}
