using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed partial class CityDevelopmentTests
{
    private static readonly ControllerSettings Settings=new(1,"wood",Difficulty:NpcDifficulty.Medium,
        NegotiationsEnabled:true,FutureContractsEnabled:true);
    private static Business View(GameSession s,EntrepreneurController agent) =>
        new(s.Engine.ObserveController(agent.Actor,true),Settings,agent.Memory);

    [Fact]
    public void TemporaryCrisisAndRecoveryByHiring()
    {
        var d=Prepared();
        var r=d.Economy!;
        var industry=r.Industry!;
        var city=industry.City!;
        // Для управляемого шока вес имеет только занятость. 4 рабочих места в
        // городе из 80 жителей позволяют перейти через границу в пять процентов.
        var policy=city.Policy! with {Weights=[100,0,0,0,0,0],Thresholds=[7,6,5,4,3,0],
            SmoothingTicks=100,MinimumEmployment=4,MinimumSupply=0,CrisisTicks=600};
        var world=d with {Economy=r with {Industry=industry with {RemoteRate=0,OfficeRate=0,UtilityRate=0,
            SocialRate=0,City=city with {Policy=policy}}}};
        var s=new GameSession(new(world));
        s.AdvanceTo(400);
        Assert.Equal("ShortCrisis",s.Engine.ResearchMigration!.Reason);
        Assert.Equal(d.Population,s.Engine.Community()!.Residents);
        Import(s,Line(s).InputId,"flour",21);
        s.AdvanceTo(800);
        Assert.True(s.Engine.ResearchMigration!.Rate<0);
        var prolonged=Resume(s);
        prolonged.AdvanceTo(3700);
        var stressed=prolonged.Engine.Community()!;
        Assert.True(stressed.Residents<d.Population);
        Assert.Equal(d.Population-stressed.Residents,stressed.Migration!.Departures);
        Assert.Equal(0,stressed.Error);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:Line(s).Id,Enabled:true));
        s.AdvanceTo(900);
        Assert.True(s.Engine.ResearchMigration!.Rate>0,s.Engine.ResearchMigration!.ToString());
        Assert.Equal(0,s.Engine.Community()!.Error);
        Assert.Equal(0,s.Engine.Community()!.Data.Facts!.Crisis);
    }

    [Theory]
    [InlineData("V14")]
    [InlineData("V15")]
    [InlineData("V15.1")]
    public void OwnerComparesWalkCartCarAndDriver(string generation)
    {
        var s=new GameSession(new(Prepared()));
        var agent=new EntrepreneurController(Settings,generation);
        var vehicle=FleetE1Tests.Buy(s,"sputnik20");
        var pos=s.Engine.FleetOf(new(1))!.Vehicles.Single(v=>v.Vehicle.Id==vehicle.Id).Position;
        Move(s,pos);
        var target=new Cell(20,12);
        Intent Trip(Cell to)=>new("Travel","test",[new(ActionKind.MoveTo,Target:to)],
            new(0,0,"","",0,0,0,0,0,0,0,"","",0,0,[]),null);
        Intent Route(Cell to)=>PersonalTransport.Plan(View(s,agent),Trip(to));
        Assert.Single(Route(target).Steps);
        Do(s,new(ActionKind.ParkHandcart));
        Assert.Single(Route(new(pos.X+1,pos.Z)).Steps);
        var drive=Route(target);
        Assert.Contains(drive.Steps,x=>x.Kind==ActionKind.BoardVehicle);
        foreach(var step in drive.Steps){Do(s,step); Idle(s);}
        Assert.Equal(target,s.Engine.Observe(new(1)).Participant.Position);
        Do(s,new(ActionKind.AssignVehicle,Enterprise:Line(s).Id,VehicleId:vehicle.Id));
        var job=s.Engine.Inspect().Logistics.Single();
        Do(s,new(ActionKind.SetWage,Group:job.GroupId,WageMinor:s.Engine.Inspect().EmploymentGroups.Single(g=>g.Id==job.GroupId).WageMinor));
        Do(s,Sale(Shop(s),"bread",1500));
        Do(s,new(ActionKind.SetItinerary,VehicleId:vehicle.Id,Route:new("Развоз",
            [new([new(Line(s).OutputId.Value,"bread",true,3)]),new([new(Shop(s).InputId.Value,"bread",false)])])));
        Assert.Single(Route(pos).Steps);
    }

    [Fact]
    public void SurplusLubricantLeavesServiceReserveAfterRealSale()
    {
        var s=new GameSession(new(Prepared("chemical",3)));
        Produce(s,1,"oil",8,"make_lubricant");
        var b=View(s,new(Settings,"V14"));
        var l=b.Lines[0];
        long free=Assortment.FreeStock(b,l.Output,"lubricant");
        long count=Count(s,l.Output.Id,"lubricant");
        Assert.InRange(free,1,count-1);
        Do(s,new(ActionKind.OfferWholesale,Building:new(l.Id),ItemId:"lubricant",Quantity:free,UnitPriceMinor:300,
            Wholesale:new(2,1,1000)));
        var order=s.Engine.RetailOf(new(2))!.Wholesale.Single().Order;
        Do(s,new(ActionKind.AcceptWholesale,ContractId:order.Id),2);
        Move(s,order.Position,2);
        Do(s,new(ActionKind.CollectWholesale,ContractId:order.Id,Quantity:free),2);
        Assert.Equal(count-free,Count(s,l.Output.Id,"lubricant"));
        Assert.Equal(free,Count(s,Carrier(s,2),"lubricant"));
        Assert.Equal(free*300,s.Engine.Ledger().Single(x=>x.Reason=="WholesalePayment").AmountMinor);
        Replay(s);
    }

    [Fact]
    public void IndependentTrialFindsPastryOutsideActiveRecipeAndEarnsPayment()
    {
        var s=new GameSession(new(Prepared(level:3)));
        var line=Line(s);
        // Исследователь кладёт готовый запас через оплаченный импорт.
        // Решения о цене, выкладке, переносе и сроке продажи принадлежат V14.
        Import(s,line.OutputId,"pastry",12);
        s.AdvanceTo(Math.Max(1100,s.Engine.Tick+50));
        Assert.Contains(s.Engine.EventsSince(0),x=>x.Type=="ConsumerImport" && x.ItemId=="pastry");
        Assert.Equal(12,Count(s,line.OutputId,"pastry"));
        var agent=new EntrepreneurController(Settings,"V14");
        var start=s.Engine.Tick;
        List<string> sent=[],goals=[];
        long cursor=s.Engine.EventsSince(0).Last().Sequence;
        while(s.Engine.Tick<start+1800 && !s.Engine.EventsSince(cursor).Any(x=>x.Type=="ResidentPurchase" &&
              x.ItemId=="pastry" && x.AmountMinor>0))
        {
            cursor=s.Engine.EventsSince(cursor).LastOrDefault()?.Sequence??cursor;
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
                goals.Add(d.Goal+"-"+cmd.Kind+"-"+cmd.ItemId);
            }
            s.Step();
        }
        var events=s.Engine.EventsSince(0).Where(x=>x.Tick>start && x.ItemId=="pastry").ToArray();
        Assert.True(events.Any(e=>e.Type=="ShelfChanged"),string.Join(",",goals.Distinct()));
        Assert.Contains(events,e=>e.Type=="StockTransferred");
        Assert.Contains(events,e=>e.Type=="ResidentPurchase" && e.AmountMinor>0);
        Replay(s);
    }
}
