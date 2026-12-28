using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed partial class PortfolioTests
{
    private static void Evidence(string name,object result)
    {
        if(Environment.GetEnvironmentVariable("DELSK_E611") is not {Length:>0} path) return;
        Directory.CreateDirectory(path);
        File.WriteAllText(Path.Combine(path,name+".json"),JsonSerializer.Serialize(result,SimulationJson.Options));
    }

    private static EquipmentView Deploy(GameSession s,Cell site,string item="wood")
    {
        Do(s,new(ActionKind.BuyResource,ItemId:item,Target:site));
        var fleet=s.Engine.FleetOf(new(1))!;
        var type=fleet.EquipmentTypes.Single(t=>t.Accepts(item)).Id;
        var model=fleet.Models.Single(m=>m.EquipmentTypeId==type).Id;
        Until(s,()=>s.Engine.FleetOf(new(1))!.Stock.Any(x=>x.ModelId==model),3500);
        var v=EquipmentClassesI6C22Tests.Buy(s,item);
        FleetE1Tests.Board(s,v);
        Move(s,site);
        Do(s,new(ActionKind.PlaceEquipment,Equipment:new(v.Id),ItemId:item));
        Do(s,new(ActionKind.SetEquipmentMode,Equipment:new(v.Id),Mode:EquipmentMode.Automatic));
        return s.Engine.Observe(new(1)).OwnEquipment.Single(x=>x.Id.Value==v.Id);
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public void TwoPhysicalSourcesConserveStockAcrossRepeatedTours(bool balanced,bool stable)
    {
        var s=stable ? new GameSession(new(Start("woodworking",1,economy:CityDevelopmentTests.StableProfile()))) :
            balanced ? new GameSession(new(Start("woodworking",1,economy:
            BalancedCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()))))) : City();
        if (balanced || stable) Do(s,new(ActionKind.ParkHandcart));
        var sites=s.Engine.Configuration().ResourceNodes.Where(x=>x.ItemId=="wood"&&!x.Rules!.Public).ToArray();
        var first=Deploy(s,sites[0].Position);
        var second=Deploy(s,sites[1].Position);
        var truck=SupplyTransportTests.Truck(s);
        var line=Line(s);
        var route=new Itinerary("Два леса",[
            new([new(first.StorageId.Value,"wood",true,3,true)]),
            new([new(second.StorageId.Value,"wood",true,3,true)]),
            new([new(line.InputId.Value,"wood",false)])],true,LoadSplit.Equal,new(0,0,12));
        long initial=Count(s,line.InputId,"wood");
        long start=s.Engine.Tick;
        // Из одного состояния второй экземпляр мира отвозит те же объёмы порознь.
        var direct=Resume(s);
        var readings=new List<RouteReading>();
        s.Engine.RouteMeasured+=readings.Add;
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:route));
        long id=s.Engine.ActiveRoute(truck.Id)!.Id;
        Until(s,()=>s.Engine.EventsSince(0).Any(x=>x.Type=="RouteLoaded"&&x.EntityId==id),800);
        var copy=Resume(s);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)!.Cycles>=3,2500);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(copy.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
        var events=s.Engine.EventsSince(0).Where(x=>x.EntityId==id&&x.Type.StartsWith("Route")).ToArray();
        var operations=events.Where(x=>x.Type is "RouteLoaded" or "RouteUnloaded").ToArray();
        List<RouteReading> separate=[];
        direct.Engine.RouteMeasured+=separate.Add;
        for(int i=0;i<3;i++)
        foreach(var m in new[]{first,second})
        {
            var order=new Itinerary("Один лес",[
                new([new(m.StorageId.Value,"wood",true,3)]),
                new([new(line.InputId.Value,"wood",false)])],false,LoadSplit.Equal,new(0,0,12));
            Do(direct,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:order));
            Until(direct,()=>direct.Engine.ActiveRoute(truck.Id)==null,800);
        }
        Assert.Equal(Count(s,line.InputId,"wood"),Count(direct,line.InputId,"wood"));
        long Cost(GameSession city)=>city.Engine.EventsSince(0).Where(x=>x.Tick>start && x.Type=="RouteWages")
            .Sum(x=>x.AmountMinor);
        var combined=new {ticks=s.Engine.Tick-start,driverMinor=Cost(s),distance=readings[^1].Odometer-readings[0].Odometer};
        var single=new {ticks=direct.Engine.Tick-start,driverMinor=Cost(direct),distance=separate[^1].Odometer-separate[0].Odometer};
        Evidence(stable?"stable-tours":balanced?"p5-tours":"tours",new {start,id,truck=truck.Id,first,second,line.InputId,operations,events,readings,combined,single,separate});
        Assert.True(combined.ticks<single.ticks && combined.driverMinor<single.driverMinor);
        Assert.Equal(3,readings.Count(x=>x.Phase=="End"));
        Assert.True(readings[^1].Odometer>readings[0].Odometer);
        // Объём шести брёвен в P5 равен 36, на выгрузку уходит два тика.
        int actions=balanced ? 4 : 3;
        Assert.Equal(3*actions,operations.Length);
        foreach(var trip in operations.Chunk(actions))
        {
            Assert.Equal(new[]{first.StorageId,second.StorageId}.Select(x=>x.Value.ToString()),
                trip.Take(2).Select(x=>x.ReasonCode));
            Assert.All(trip.Take(2),x=>Assert.Equal("RouteLoaded",x.Type));
            Assert.All(trip.Skip(2),x=>
            {
                Assert.Equal("RouteUnloaded",x.Type);
                Assert.Equal(line.InputId.Value.ToString(),x.ReasonCode);
            });
            Assert.Equal(balanced ? new long[]{3,3,4,2} : new long[]{3,3,6},trip.Select(x=>x.Quantity));
            Assert.All(trip,x=>Assert.Equal("wood",x.ItemId));
            Assert.Equal(trip[0].Quantity+trip[1].Quantity,trip.Skip(2).Sum(x=>x.Quantity));
        }
        foreach(var m in s.Engine.Observe(new(1)).OwnEquipment)
        {
            var level=s.Engine.ObserveController(new(1),true).EquipmentTypes.Single(t=>t.Id==m.TypeId).Levels[0].ForResource("wood");
            Assert.Equal(m.CompletedCycles*level.CycleQuantity,Count(s,m.StorageId,"wood")+
                operations.Where(x=>x.ReasonCode==m.StorageId.Value.ToString()).Sum(x=>x.Quantity));
        }
        Assert.Equal(initial+operations.Where(x=>x.Type=="RouteUnloaded").Sum(x=>x.Quantity),Count(s,line.InputId,"wood"));
        Replay(s);
    }
}
