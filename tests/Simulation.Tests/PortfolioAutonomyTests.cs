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

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void InvestmentToCombinedCollectionUsesControllerCommands(bool paid)
    {
        var s=City();
        var agent=new EntrepreneurController(Settings,"V13");
        long observedFrom=0;
        long contract=0;
        if(paid)
        {
            // Реальный оплаченный заказ подготовленного покупателя.
            Produce(s,1,"wood",90,"saw_planks");
            Do(s,new(ActionKind.OfferWholesale,Building:new(101),ItemId:"plank",Quantity:90,UnitPriceMinor:618,
                Wholesale:new(2,1,1000)));
            var order=s.Engine.RetailOf(new(2))!.Wholesale.Single().Order;
            Do(s,new(ActionKind.AcceptWholesale,ContractId:order.Id),2);
            contract=order.Id;
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:Line(s).Id,Enabled:true));
        }
        var truck=SupplyTransportTests.Truck(s);
        if(paid)
            Do(s,new(ActionKind.MoveTo,Target:s.Engine.RetailOf(new(2))!.Wholesale.Single().Order.Position),2);
        var site=s.Engine.Configuration().ResourceNodes.Where(x=>x.ItemId=="wood"&&!x.Rules!.Public)
            .MinBy(x=>Math.Abs(x.Position.X-103)+Math.Abs(x.Position.Z-6))!;
        var first=Deploy(s,site.Position);
        var line=Line(s);
        var state=new EntrepreneurState(Settings,agent.Memory);
        if(paid)
        {
            // До первого вывоза оборудование часть времени недоступно.
            // Наблюдения предшествуют добыче, без записи искусственных объёмов.
            Do(s,new(ActionKind.SetEquipmentMode,Equipment:first.Id,Mode:EquipmentMode.Off));
            for(int i=0;i<165;i++)
            {
                if(s.Engine.Tick%20==0)
                    agent.Memory.Portfolio!.Observe(s.Engine.ObserveController(agent.Actor,true),state);
                s.Step();
            }
            Do(s,new(ActionKind.SetEquipmentMode,Equipment:first.Id,Mode:EquipmentMode.Automatic));
        }
        if(!paid) Do(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true));
        Until(s,()=>Count(s,first.StorageId,"wood")>=8);
        Do(s,new(ActionKind.SetEquipmentMode,Equipment:first.Id,Mode:EquipmentMode.Off));
        var original=new Itinerary("Первый источник",[
            new([new(first.StorageId.Value,"wood",true,4)]),
            new([new(line.InputId.Value,"wood",false)])],true,LoadSplit.Equal,new(50,20,10));
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:original));
        Until(s,()=>{
            if(paid && s.Engine.Tick%20==0)
                agent.Memory.Portfolio!.Observe(s.Engine.ObserveController(agent.Actor,true),state);
            return s.Engine.ActiveRoute(truck.Id)!.Cycles>=2 && Count(s,first.StorageId,"wood")==0 &&
                Count(s,line.InputId,"wood")==0;
        },1500);
        Do(s,new(ActionKind.SetEquipmentMode,Equipment:first.Id,Mode:EquipmentMode.Automatic));
        if(paid)
        {
            Do(s,new(ActionKind.CollectWholesale,ContractId:contract,Quantity:90),2);
            observedFrom=s.Engine.Tick;
            var view=s.Engine.ObserveController(agent.Actor,true);
            agent.Memory.Observe(view with {Economics=view.Economics! with {Receipts=s.Engine.SalesAtBarrier(agent.Actor)}});
            Assert.Equal(90,agent.Memory.Paid("plank",s.Engine.Tick).Units);
        }
        else agent=WithHistory(s);
        var b=View(s,agent);
        var p=b.Portfolio!;
        long start=b.Tick;
        if(!paid)
        {
            p.Mines.Add(new(observedFrom,first.Id.Value,0,site.Position,0,90));
            p.Fleet.Add(new(observedFrom,truck.Id,s.Engine.ActiveRoute(truck.Id)!.Id,0,0));
        }
        List<PortfolioSample> reports=[];
        p.Report=x=>{if(x.Action is "ExtraMachine" or "Collection" or "Bottleneck")reports.Add(x);};
        List<string> sent=[];
        List<object> choices=[];
        List<RouteReading> readings=[];
        s.Engine.RouteMeasured+=readings.Add;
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
            if(delivered>0 && s.Engine.Tick-delivered>80 && r?.Cycles>=3)break;
        }
        var events=s.Engine.EventsSince(0).Where(x=>x.Tick>start && (x.Type=="VehiclePurchased" ||
            x.EntityId==tour && x.Tick>=assigned && x.Type.StartsWith("Route"))).ToArray();
        var equipment=s.Engine.Observe(agent.Actor).OwnEquipment;
        Evidence(paid?"paid":"autonomy",new {observedFrom,receipt=s.Engine.EventsSince(0).Where(x=>x.Type=="WholesaleSale"),start,finish=s.Engine.Tick,before,after=Line(s).CompletedBatches,truck=truck.Id,
            equipment,choices,reports,events,assigned,delivered,tour,readings});
        Assert.Contains(reports,x=>x.Action=="ExtraMachine" && x.Status=="candidate");
        Assert.True(equipment.Count(m=>m.Deployed==true)>=2);
        Assert.True(tour>0 && delivered>0);
        var completed=events.Where(x=>x.Type=="RouteCompleted").ToArray();
        Assert.True(completed.Length>=3);
        long previous=assigned-1;
        foreach(var cycle in completed)
        {
            var trip=events.Where(x=>x.Tick>previous && x.Tick<=cycle.Tick).ToArray();
            var loads=trip.Where(x=>x.Type=="RouteLoaded" && x.Quantity>0 && x.ItemId=="wood").ToArray();
            Assert.Equal(2,loads.Select(x=>x.ReasonCode).Distinct().Count());
            Assert.Equal(loads.Sum(x=>x.Quantity),
                trip.Where(x=>x.Type=="RouteUnloaded" && x.ItemId=="wood" &&
                    x.ReasonCode==line.InputId.Value.ToString()).Sum(x=>x.Quantity));
            previous=cycle.Tick;
        }
        Assert.True(Line(s).CompletedBatches>before);
    }
}
