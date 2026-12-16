using Simulation.Core;
using Simulation.Hosting;
using System.Text;
using System.Text.Json;
using Xunit;

namespace Simulation.Tests;

public class OldRoadTests
{
    private static readonly EconomyProfile Profile = RealEconomyV12.Create(
        VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
    private static ScenarioDefinition City(string map) => OrdinaryNewGame.Resolve(
        OrdinaryNewGameTests.Map(map), Profile, new(3, Seed:42, StartingIndustry:"woodworking"),
        vnextBalance:MapDesignTests.Balance()).Scenario;
    private static string? Store => Environment.GetEnvironmentVariable("DELSK_E55_ROAD_OUTPUT");
    private static void Save(GameSession session,string name)
    {
        if(Store is not {} folder)return;
        Directory.CreateDirectory(folder);
        CheckpointStore.Save(session,Path.Combine(folder,name+".save.json"));
    }

    [Theory, InlineData(PlayMaps.LongTractV3,116), InlineData(PlayMaps.CompactValleyV2,32)]
    public void OneConnectedSpineWithNoFusedStripsOrTightLoops(string map,int expected)
    {
        var world=City(map);
        var original=OrdinaryNewGameTests.Text(world.Id+".json");
        var design=MapDesignReader.Read(Encoding.UTF8.GetBytes(original), Profile);
        var layout=world.Layout!;
        Assert.Equal(design.Layout!.SourceSha256,layout.SourceSha256);
        Assert.Equal(design.Layout.MainRoadCells,layout.MainRoadCells);
        Assert.Equal(design.ResourceNodes,world.ResourceNodes);
        Assert.Equal("OldRoad",layout.MainRoadSurface);
        var initial=layout.InitialCityDirtCells.ToHashSet();
        var main=layout.MainRoadCells!.ToHashSet();
        Assert.Equal(expected,main.Count);
        Assert.True(main.IsProperSubsetOf(initial));
        int Degree(Cell c,HashSet<Cell> roads)=>Adjacent(c).Count(roads.Contains);
        Assert.Equal(2,main.Count(c=>Degree(c,main)==1));
        Assert.All(main,c=>Assert.InRange(Degree(c,main),1,2));
        Assert.Contains(initial,c=>Degree(c,initial)==4);
        if(map==PlayMaps.LongTractV3)
        {
            Assert.Contains(initial,c=>Degree(c,initial)==3);
            Assert.All(initial,c=>Assert.True(Degree(c,initial)>=2));
        }
        foreach(var p in initial)
        {
            Cell At(int dx,int dz)=>new(p.X+dx,p.Z+dz);
            Assert.False(initial.Contains(At(1,0))&&initial.Contains(At(0,1))&&initial.Contains(At(1,1)));
            Assert.False(Adjacent(At(1,1)).All(initial.Contains)&&initial.Contains(At(2,0))&&
                initial.Contains(At(2,2))&&initial.Contains(At(0,2)));
        }
        var nav=new ScenarioNavigation(world);
        foreach(var spawn in layout.SpawnCells)
        {
            var reach=nav.DistancesFrom(spawn);
            Assert.All(layout.IndustrialLots,x=>{Assert.Contains(x.Entry,initial);Assert.True(reach.ContainsKey(x.Entry));});
            Assert.All(layout.ResourceDistricts.SelectMany(d=>d.PublicCells),c=>Assert.True(reach.ContainsKey(c)));
            Assert.All(layout.CivicObjects,x=>Assert.True(reach.ContainsKey(x.Entry)));
            Assert.All(layout.MarketStalls,x=>Assert.True(reach.ContainsKey(x.Cell)));
        }
        var session=new GameSession(new(world));
        Save(session,map);
        session.AdvanceTo(100);
        Assert.All(session.Engine.InspectRoads()!.Cells,road=>{
            Assert.Equal(1,road.Level);Assert.Equal(main.Contains(road.Cell),road.OldRoad);
            Assert.Equal(0,Assert.Single(road.Contributions).Builder.Value);
        });
        Assert.DoesNotContain(session.Engine.EventsSince(0),e=>e.Type=="RoadStageCompleted");
        Assert.Equal(session.Engine.ComputeStateHash(),CheckpointStore.Decode(CheckpointStore.Encode(session)).Engine.ComputeStateHash());
    }

    private static Cell[] Adjacent(Cell p)=>[new(p.X-1,p.Z),new(p.X+1,p.Z),new(p.X,p.Z-1),new(p.X,p.Z+1)];

    [Fact]
    public void DraftAndLegacySnapshotsPreserveRoadIdentity()
    {
        var legacy=City(PlayMaps.LongTractV2);
        Assert.Null(legacy.Layout!.MainRoadCells);
        var previous=CheckpointStore.Encode(new GameSession(new(legacy)));
        Assert.DoesNotContain("mainRoad",previous);
        Assert.DoesNotContain("oldRoad",previous);
        var draft=MapDraft.Parse(OrdinaryNewGameTests.Text("long_tract_v3.json"));
        var c=draft.MainRoad[1];
        draft.PaintRoad(c);
        Assert.DoesNotContain(c,draft.MainRoad);
        Assert.Contains(c,draft.Roads);
        Assert.Contains(draft.Problems(),error=>error.Contains("Старая дорога"));
        draft.Undo();
        var saved=MapDesignReader.Read(Encoding.UTF8.GetBytes(draft.ToJson()),Profile);
        Assert.Equal("OldRoad",saved.Layout!.MainRoadSurface);
        Assert.Equal(116,saved.Layout.MainRoadCells!.Length);
        var invalid=saved with{ Layout=saved.Layout with{MainRoadCells=[new(12,13),new(14,13)]} };
        Assert.Throws<ArgumentException>(()=>ScenarioValidation.ValidateMapLayout(invalid));
    }

    [Fact]
    public void DistrictTemplateMayReuseAStreetButCannotSilentlyDoubleIt()
    {
        var existing=MapDraft.Create();
        var adjacent=MapDraft.Create();
        for(int x=5;x<13;x++)
        {
            existing.PaintRoad(new(x,5));
            adjacent.PaintRoad(new(x,4));
        }
        Assert.True(existing.PlaceStandardDistrict(new(5,6),"north"));
        Assert.Equal(24,existing.Roads.Count);
        string previous=adjacent.ToJson();
        Assert.False(adjacent.PlaceStandardDistrict(new(5,6),"north"));
        Assert.Equal(previous,adjacent.ToJson());
    }

    [Fact]
    public void ParticipantUpgradesDirectlyAndPaysEachStageOnce()
    {
        // Контролируемый источник материалов E2. Стоимость и состав стадий из действующего профиля.
        var f=RoadE2Tests.Prepared();
        var world=f with{ Layout=f.Layout! with{MainRoadCells=[..Enumerable.Range(0,40).Select(x=>new Cell(x,1))],MainRoadSurface="OldRoad"},
            Economy=f.Economy! with{Movement=MovementRules.Real,VehicleControl=VehicleControlRules.I2,Roads=Profile.World.Rules.Roads} };
        var s=new GameSession(new(world));
        var truck=RoadE2Tests.Paver(s);
        var at=new Cell(10,1);
        RoadCell Road()=>s.Engine.InspectRoads()!.Cells.Single(c=>c.Cell==at);
        Assert.True(Road().OldRoad);
        Save(s,"upgrade-ready");
        foreach(int stage in new[]{2,3})
        {
            var quote=I3Fixture.Quote(s,truck);
            Assert.True(quote.CanStart,quote.Reason);
            Assert.Equal(stage,quote.Next!.Level);
            var stock=quote.Next.Materials.ToDictionary(m=>m.ItemId,m=>FleetE1Tests.Stock(s,truck.CargoInventory,m.ItemId));
            var cash=s.Engine.Observe(new(1)).Account.BalanceMinor;
            I3Fixture.Begin(s,truck,at,stage);
            Assert.Equal(cash-quote.Next.PriceMinor,s.Engine.Observe(new(1)).Account.BalanceMinor);
            foreach(var m in quote.Next.Materials)Assert.Equal(stock[m.ItemId]-m.Quantity,FleetE1Tests.Stock(s,truck.CargoInventory,m.ItemId));
            s.AdvanceTo(s.Engine.Tick+2*quote.Next.Ticks+1);
            Assert.Equal(stage,Road().Level);
            Assert.False(Road().OldRoad);
            Assert.Equal(stage,Road().Contributions.Length);
            Assert.Equal(1,Road().Contributions.Last().Builder.Value);
            Save(s,"upgrade-"+stage);
            var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
            Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        }
        Assert.Equal(2,s.Engine.Ledger().Count(e=>e.Reason=="RoadConstruction"));
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(world,s.CommandTape,s.Engine.Tick).Engine.ComputeStateHash());
    }

    [Theory, InlineData("Legacy",30), InlineData("Dirt",30), InlineData("OldRoad",38), InlineData("Improved",45), InlineData("Highway",60)]
    public void PhysicalTripsMatchTheNominalLimitsAndForecast(string surface,int cap)
    {
        // Один и тот же незанятый прямой участок настоящей карты. Капитал для независимой покупки каждой машины.
        var world=City(surface=="Legacy"?PlayMaps.LongTractV2:PlayMaps.LongTractV3);
        if(surface!="Legacy")world=world with{Layout=world.Layout! with{MainRoadSurface=surface}};
        world=world with{Participants=[..world.Participants.Select((p,n)=>p with{CashMinor=2_000_000,Position=new(100+n,6)})]};
        var from=new Cell(115,13);
        var to=new Cell(15,13);
        foreach(string mode in new[]{"foot","cart","sputnik20","vector200"})
        {
            var s=new GameSession(new(world));
            var session=s.Engine;
            VehicleModel? car=null;
            if(mode is "foot" or "cart")
            {
                if(mode=="cart")
                {
                    I1Fixture.Move(s,session.FleetOf(new(1))!.Dealer);
                    I1Fixture.Step(s,new(ActionKind.BuyHandcart));
                    Assert.True(session.HandcartOf(new(1))!.Attached);
                }
                I1Fixture.Move(s,from);
            }
            else
            {
                if(!session.FleetOf(new(1))!.Stock.Any(v=>v.ModelId==mode))
                {
                    // Витрина занята. Второй участник покупает машину и освобождает одно место для заказа.
                    I1Fixture.Car(s,"sputnik20",2,new(106,18));
                    I1Fixture.Move(s,session.FleetOf(new(1))!.Dealer);
                    I1Fixture.Step(s,new(ActionKind.BuyVehicle,EquipmentTypeId:mode));
                    s.AdvanceTo(world.Economy!.Fleet!.SupplyTicks);
                    Assert.Contains(session.InspectFleet()!.Vehicles,v=>v.ModelId==mode);
                }
                I1Fixture.Car(s,mode,start:from);
                car=session.FleetOf(new(1))!.Models.Single(v=>v.Id==mode);
            }
            var o=session.ObserveController(new(1),true);
            Assert.Equal(cap,o.Roads!.Rules.SurfaceSpeed(o.Roads.Cells.Single(r=>r.Cell==from)));
            long eta=MovementTiming.PersonalTicks(o,from,to);
            long start=session.Tick;
            int cursor=session.HistoryCounts.Events;
            long fees=BillingE3Tests.TotalUnits(s);
            I1Fixture.Move(s,to);
            long elapsed=session.Tick-start-1;
            long nominal=car is null?10:Math.Min(cap,car.Speed);
            long charged=BillingE3Tests.TotalUnits(s)-fees;
            long tier=o.Roads.Cells.Single(r=>r.Cell==from).Level;
            long tariff=mode switch{"vector200"=>2,"sputnik20"=>1,_=>0};
            long distance=session.EventsSince(cursor).Where(e=>e.Type=="BillingDistance" && e.ActorId==new ParticipantId(1)).Sum(e=>e.Quantity);
            Assert.Equal(checked(distance * tier * tariff * SimulationEngine.RoadAccrualScale / 800),charged);
            if(car is null)Assert.Equal(0,charged);else Assert.True(charged>=100*tier*tariff*SimulationEngine.RoadAccrualScale);
            if(Store is {} folder)
            {
                Directory.CreateDirectory(folder);
                File.AppendAllText(Path.Combine(folder,"trips-"+surface+".csv"),$"{surface},{mode},100,{nominal},{eta},{elapsed},{distance},{charged},{session.ComputeStateHash()}\n");
            }
            Assert.Equal(eta,elapsed);
            Assert.InRange(elapsed,(4000+3*nominal-1)/(3*nominal),(4000+3*nominal-1)/(3*nominal)+3);
            var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
            Assert.Equal(session.ComputeStateHash(),copy.Engine.ComputeStateHash());
            if(surface=="OldRoad"&&mode=="sputnik20")
            {
                var branch=new Cell(12,21);
                long entered=session.Tick;
                cursor=session.HistoryCounts.Events;
                long paid=BillingE3Tests.TotalUnits(s);
                long expected=MovementTiming.PersonalTicks(session.ObserveController(new(1),true),to,branch);
                I1Fixture.Move(s,branch);
                var events=session.EventsSince(cursor).Where(e=>e.ActorId==new ParticipantId(1)).ToArray();
                var changes=events.Where(e=>e.Type=="TrafficCellEntered").ToArray();
                long turnDistance=events.Where(e=>e.Type=="BillingDistance").Sum(e=>e.Quantity);
                Assert.Equal(checked(turnDistance * SimulationEngine.RoadAccrualScale / 800),BillingE3Tests.TotalUnits(s)-paid);
                Assert.Contains(changes,e=>e.Quantity==38);
                Assert.Contains(changes,e=>e.Quantity==30 && e.ReasonCode=="12,13>12,14");
                Assert.Equal(expected,session.Tick-entered-1);
                if(Store is {} path)
                    File.WriteAllText(Path.Combine(path,"turn.json"),JsonSerializer.Serialize(new
                    {
                        expected,elapsed=session.Tick-entered-1,turnDistance,units=BillingE3Tests.TotalUnits(s)-paid,
                        scale=SimulationEngine.RoadAccrualScale,edges=changes.Select(e=>new{e.Tick,e.Quantity,e.ReasonCode})
                    },new JsonSerializerOptions{WriteIndented=true})+"\n");
            }
        }
    }

    [Fact]
    public void ALongerPavedDetourBeatsTheShorterDirtRoute()
    {
        var w=I1Fixture.Definition();
        var fast=Enumerable.Range(0,128).Select(x=>new Cell(x,2)).ToArray();
        var lanes=w.Layout!.InitialCityDirtCells.Concat(fast).ToArray();
        w=w with{Economy=w.Economy! with{Movement=MovementRules.Real,Roads=Profile.World.Rules.Roads},
            Layout=w.Layout with{RoadCenterCells=lanes,InitialCityDirtCells=lanes,MainRoadCells=fast,MainRoadSurface="OldRoad"}};
        var s=new GameSession(new(w));
        var o=s.Engine.ObserveController(new(1),true);
        var route=MovementTiming.VehiclePath(o,new(5,1),new(125,1),o.Fleet!.Models.Single(v=>v.Id=="sputnik20"));
        Assert.Equal(123,route.Length);
        Assert.Equal(121,route.Count(c=>c.Z==2));
    }
}
