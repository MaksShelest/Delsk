using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

// Разделяем длинные рейсы по покрытиям, чтобы каждый набор укладывался в общий лимит тестов.
public class LegacyRoadLoads
{
    [Fact]
    public void ForestToMarket() => OldRoadLoads.Deliver("Legacy");
}

public class UpgradedRoadLoads
{
    [Theory]
    [InlineData("Improved")]
    [InlineData("Highway")]
    public void ForestToMarket(string surface) => OldRoadLoads.Deliver(surface);
}

public class OldRoadLoads
{
    [Theory]
    [InlineData("OldRoad")]
    [InlineData("Dirt")]
    public void ForestToMarket(string surface) => Deliver(surface);

    // Участники с капиталом, готовая лавка и участок общедоступного леса. Нет управляющих NPC.
    internal static void Deliver(string surface)
    {
        var profile = RealEconomyV12.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var map = surface=="Legacy" ? PlayMaps.LongTractV2 : PlayMaps.LongTractV3;
        var d = OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(map),profile,new(3,Seed:42,StartingIndustry:"woodworking"),
            vnextBalance:MapDesignTests.Balance()).Scenario;
        Cell wood = new(8,13), shop = new(107,15);
        var world = d with
        {
            // Сценарий без человека и контроллеров не отвечает на приглашение голосовать.
            Elections = d.Elections! with{PauseForBallots=false},
            Layout = surface=="Legacy" ? d.Layout : d.Layout! with {MainRoadSurface=surface},
            Participants = [..d.Participants.Select((p,n)=>p with{CashMinor=2_000_000,Position=new(100+n,6)})],
            Plots = [..d.Plots!.Select(p=>p.Position==shop ? p with{OwnerId=1} : p)],
            Buildings = [new(1,1,shop,"shop")]
        };
        foreach(string mode in new[]{"sputnik20","cart","vector200","foot"})
        {
            var s = new GameSession(new(world));
            var engine = s.Engine;
            void Move(Cell cell)
            {
                Run(new(ActionKind.MoveTo,Target:cell));
                Assert.Equal(cell,engine.Observe(new(1)).Participant.Position);
            }
            void Run(GameAction action)
            {
                int cursor = engine.HistoryCounts.Events;
                BillingE3Tests.Step(s,action);
                string? completed = action.Kind switch
                {
                    ActionKind.Harvest => "HarvestCompleted",
                    ActionKind.Transfer => "TransferCompleted",
                    ActionKind.MoveTo => "MovementArrived",
                    _ => null
                };
                if(completed is null)return;
                for(int attempts=0;attempts<500;attempts++)
                {
                    if(engine.EventsSince(cursor).Any(e=>e.Type==completed && e.ActorId==new ParticipantId(1))) return;
                    cursor=engine.HistoryCounts.Events;
                    engine.Step();
                }
                Assert.Fail($"No {completed} by tick {engine.Tick}");
            }
            var depot = engine.Observe(new(1)).OwnBuildings.Single().InputId;
            var bag = StorageC1Tests.Carrier(s);
            OwnedVehicle? car = null;
            if(mode=="cart")
            {
                Move(engine.FleetOf(new(1))!.Dealer);
                Run(new(ActionKind.BuyHandcart));
            }
            if(mode=="vector200")
            {
                I1Fixture.Car(s,"sputnik20",2,new(106,18));
                Move(engine.FleetOf(new(1))!.Dealer);
                Run(new(ActionKind.BuyVehicle,EquipmentTypeId:mode));
                s.AdvanceTo(world.Economy!.Fleet!.SupplyTicks);
            }
            if(mode is "vector200" or "sputnik20") car=I1Fixture.Car(s,mode,start:wood);
            else Move(wood);
            var cargo = car?.CargoInventory ?? bag;
            long capacity=StorageC1Tests.Inventory(s,cargo).Capacity;
            long before = engine.Tick, paid = BillingE3Tests.TotalUnits(s), loaded=0, empty=0, harvest=0;
            int trips=0, vehicleEdges=0, mainEdges=0;
            long roadUnits=0;
            var trunk=world.Layout!.MainRoadCells?.ToHashSet() ?? [];
            var unit=world.Items.Single(i=>i.Id=="wood").UnitVolume;
            Assert.Equal(2,unit);
            for(long remaining=50;remaining>0;)
            {
                if(car is not null) Run(new(ActionKind.LeaveVehicle));
                long quantity=Math.Min(capacity/unit,remaining);
                for(long rest=quantity;rest>0;)
                {
                    long part=Math.Min(rest, StorageC1Tests.Inventory(s,bag).Capacity/unit);
                    long tick=engine.Tick;
                    Run(new(ActionKind.Harvest,ItemId:"wood",Quantity:part));
                    harvest+=engine.Tick-tick;
                    if(car is not null) Run(new(ActionKind.Transfer,Source:bag,Destination:cargo,ItemId:"wood",Quantity:part));
                    rest-=part;
                }
                if(car is not null) Run(new(ActionKind.BoardVehicle,VehicleId:car.Id));
                Assert.Equal(quantity,FleetE1Tests.Stock(s,cargo,"wood"));
                long departure=engine.Tick;
                int cursor=engine.HistoryCounts.Events;
                Move(shop);
                loaded+=engine.Tick-departure;
                if(car is not null)
                {
                    var route=engine.EventsSince(cursor).Where(e=>e.ActorId==new ParticipantId(1)).ToArray();
                    var edges=route.Where(e=>e.Type=="TrafficCellEntered").ToArray();
                    Assert.NotEmpty(edges);
                    vehicleEdges+=edges.Length;
                    static Cell Parse(string position)
                    {
                        var parts=position.Split(',');
                        return new(int.Parse(parts[0]),int.Parse(parts[1]));
                    }
                    mainEdges+=edges.Count(e=>e.ReasonCode.Split('>').All(c=>trunk.Contains(Parse(c))));
                    roadUnits+=route.Where(e=>e.Type=="BillingDistance").Sum(e=>e.Quantity);
                }
                Run(new(ActionKind.Transfer,Source:cargo,Destination:depot,ItemId:"wood",Quantity:quantity));
                trips++;
                remaining-=quantity;
                if(remaining>0)
                {
                    long back=engine.Tick;
                    Move(wood);
                    empty+=engine.Tick-back;
                }
            }
            Assert.Equal(50,FleetE1Tests.Stock(s,depot,"wood"));
            Assert.Equal(mode switch{"foot"=>5,"cart"=>2,_=>1},trips);
            if(car is not null && surface!="Legacy")Assert.True(mainEdges>0);
            if(Environment.GetEnvironmentVariable("DELSK_E55_ROAD_OUTPUT") is {} path)
            {
                Directory.CreateDirectory(path);
                File.AppendAllText(Path.Combine(path,"loads-"+surface+".csv"),
                    $"{surface},{mode},50,{capacity},{trips},{loaded},{empty},{harvest},{engine.Tick-before},{BillingE3Tests.TotalUnits(s)-paid},"+
                    $"{engine.Tick},{vehicleEdges},{mainEdges},{roadUnits},{engine.ComputeStateHash()}\n");
            }
        }
    }
}
