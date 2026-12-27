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
    private static ScenarioDefinition Prepared(string industry="food",int level=1,int shop=1,bool migration=true)
    {
        var profile=GrowingCityEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var d=Start(industry,level,economy:profile);
        var r=d.Economy!;
        var p=r.Industry!.City!.Policy!;
        return d with
        {
            Economy=r with {Industry=r.Industry with {City=r.Industry.City with {Policy=p with {Migration=migration}}}},
            Participants=[..d.Participants.Select(x=>x with {InventoryCapacity=20})],
            Buildings=[..d.Buildings!.Select(x=>x.TypeId=="shop"?x with {Level=shop}:x)]
        };
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void OrdinaryOptionsReachTheWorldWithoutChangingCash(bool active)
    {
        var control=VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var profile=GrowingCityEconomy.Create(control);
        var map=OrdinaryNewGameTests.Map(PlayMaps.LongTractV3);
        var options=new OrdinaryGameOptions(10,Seed:42,SpecializationMode:"economic",CommerceVersion:1,
            CityTrial:active?null:new(false,false,false,false));
        var world=OrdinaryNewGame.Resolve(map,profile,options,vnextBalance:MapDesignTests.Balance()).Scenario;
        var s=new GameSession(new(world));
        Assert.Equal(220,world.Population);
        Assert.True(world.Economy!.NonBlockingTraffic);
        Assert.Equal(active,s.Engine.Community()!.Migration!.Enabled);
        Assert.Equal(440,s.Engine.Community()!.Migration!.Maximum);
        Assert.Equal(active?2:1,s.Engine.RetailOf(new(1))!.Slots(1));
        foreach(var p in world.Participants)
        {
            Assert.Equal(30000,p.CashMinor);
            Assert.Equal(active,s.Engine.HandcartOf(new(p.Id))!=null);
        }
        Assert.DoesNotContain(s.Engine.Ledger(),x=>x.Reason=="HandcartPurchase");
        if (active)
        {
            var view=PlayerDesk.Read(s.Engine,new(1));
            Assert.Contains("уже у вас",TutorialGuide.Explain(Lesson.Cart,view,world,"ru").Body);
            Assert.Contains("2 listing slots",TutorialGuide.Explain(Lesson.Offers,view,world,"en").Body);
        }
        var copy=Resume(s);
        Assert.Equal(active,copy.Engine.Community()!.Migration!.Enabled);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GrowthUsesRealFundedJobsAndStopsAtCap(bool migration)
    {
        var d=Prepared(migration:migration);
        var r=d.Economy!;
        var s=new GameSession(new(d with
        {
            Labor=d.Labor! with {MaximumPopulation=d.Population+2},
            Economy=r with {Industry=r.Industry! with {RemotePercent=90,RemoteRate=2000}}
        }));
        s.AdvanceTo(850);
        var copy=Resume(s);
        s.AdvanceTo(2600);
        copy.AdvanceTo(2600);
        var city=s.Engine.Community()!;
        Assert.Equal(d.Population+(migration?2:0),city.Residents);
        Assert.Equal(migration?"PopulationCap":"Disabled",s.Engine.ResearchMigration!.Reason);
        Assert.Equal(0,city.Error);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(1,2)]
    [InlineData(2,3)]
    [InlineData(3,4)]
    [InlineData(4,6)]
    public void SameShelfLimitForBothOwners(int level,int slots)
    {
        var s=new GameSession(new(Prepared(shop:level)));
        string[] goods=["steel","plank","bread","cheese","pastry","lubricant","flour"];
        foreach(long a in new long[]{1,2})
        {
            var shop=Shop(s,a);
            Assert.Equal(level,shop.Level);
            foreach(string item in goods.Take(slots))Do(s,Sale(shop,item),a);
            Do(s,Sale(shop,goods[slots]),a,false);
            Assert.Equal(slots,s.Engine.RetailOf(new(a))!.Offers.Count(x=>x.Shelf.Shop==shop.Id.Value));
        }
        Replay(s);
    }

    [Fact]
    public void ClosingLeavesStockAndPaidPickupWithoutFreeBagSpace()
    {
        var s=new GameSession(new(Prepared()));
        var shop=Shop(s);
        Import(s,shop.InputId,"steel",6);
        Import(s,Carrier(s),"flour",50/s.Engine.Configuration().Items.Single(x=>x.Id=="flour").UnitVolume);
        Do(s,Sale(shop,"steel",9000));
        Do(s,Sale(shop,"grain"));
        Do(s,Buy(shop,2,price:9000),2);
        long held=Count(s,Carrier(s),"flour");
        Do(s,Sale(shop,"steel",9000) with {Enabled=false,Building=new(Line(s).Id.Value)},1,false);
        Do(s,Sale(shop,"absent") with {Enabled=false},1,false);
        Do(s,Sale(shop,"steel",9000) with {Enabled=false},2,false);
        Do(s,Sale(shop,"steel",9000) with {Enabled=false});
        Do(s,Sale(shop,"pastry"));
        Do(s,Buy(shop,1,price:9000),2,false);
        var waiting=s.Engine.RetailOf(new(2))!.Waiting.Single();
        Assert.Equal(4,Count(s,shop.InputId,"steel"));
        Assert.Equal(2,Count(s,new(waiting.Inventory),"steel"));
        Assert.Equal(held,Count(s,Carrier(s),"flour"));
        Assert.DoesNotContain(s.Engine.RetailOf(new(2))!.Offers,x=>x.Shelf.Item=="steel");
        Replay(s);
    }

    [Fact]
    public void LoadedRouteFinishesOnceAfterDelistingAndCanBeRestored()
    {
        var s=new GameSession(new(Prepared(level:3,shop:2)));
        var shop=Shop(s);
        Do(s,Sale(shop,"bread",9000));
        Do(s,new(ActionKind.ParkHandcart));
        var truck=SupplyTransportTests.Truck(s);
        var from=Line(s).OutputId;
        Produce(s,1,"flour",2,"bake_bread");
        var route=new Itinerary("Лавка",[new([new(from.Value,"bread",true,3)]),
            new([new(shop.InputId.Value,"bread",false)])]);
        var plan=new GameAction(ActionKind.SetItinerary,VehicleId:truck.Id,Route:route);
        Do(s,plan);
        Until(s,()=>Count(s,truck.CargoInventory,"bread")==3);
        Do(s,Sale(shop,"bread",0) with {Enabled=false});
        Assert.True(s.Engine.ActiveRoute(truck.Id)!.Finishing);
        Do(s,Sale(shop,"plank"));
        var copy=Resume(s);
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)==null,1500);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Equal(3,Count(s,from,"bread"));
        Assert.Equal(3,Count(s,shop.InputId,"bread"));
        Do(s,plan,ok:false);
        Replay(s);
    }

    [Fact]
    public void ClosingStopsNamedQueueAfterReservedDelivery()
    {
        var s=new GameSession(new(Prepared(level:3,shop:3)));
        var shop=Shop(s);
        var plant=Line(s);
        Do(s,Sale(shop,"bread",9000));
        Import(s,plant.OutputId,"bread",6);
        Do(s,new(ActionKind.ParkHandcart));
        SupplyTransportTests.Truck(s);
        var job=s.Engine.Inspect().Logistics.Single();
        Do(s,new(ActionKind.SetTransportRoute,Logistics:job.Id,Source:plant.OutputId,
            Destination:shop.InputId,ItemId:"bread",Enabled:true));
        Until(s,()=>Inventory(s,shop.InputId).ReservedCapacity>0);
        Do(s,Sale(shop,"bread",0) with {Enabled=false});
        Assert.Contains(s.Engine.Inspect().Logistics.Single().Queue,x=>x.ItemId=="bread" && !x.Enabled);
        var copy=Resume(s);
        Until(s,()=>Count(s,shop.InputId,"bread")==6);
        copy.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
    }

    [Fact]
    public void CartMovesOnlyWithOwnerAndParksEmpty()
    {
        var s=new GameSession(new(Prepared()));
        Assert.All(s.Engine.Configuration().Participants,p=>Assert.True(s.Engine.HandcartOf(new(p.Id))!.Attached));
        var bag=Carrier(s);
        Assert.Equal(50,Inventory(s,bag).Capacity);
        Do(s,new(ActionKind.BuyHandcart),ok:false);
        Import(s,bag,"flour",12);
        Do(s,new(ActionKind.ParkHandcart),ok:false);
        var destination=Line(s).InputId;
        Put(s,destination,"flour",12);
        Assert.Equal(12,Count(s,destination,"flour"));
        Do(s,new(ActionKind.ParkHandcart));
        var pos=s.Engine.HandcartOf(new(1))!.Position;
        Assert.Equal(20,Inventory(s,bag).Capacity);
        Move(s,Shop(s).Position);
        Do(s,new(ActionKind.AttachHandcart),ok:false);
        s=Resume(s);
        Assert.Equal(pos,s.Engine.HandcartOf(new(1))!.Position);
        Move(s,pos);
        Do(s,new(ActionKind.AttachHandcart));
        Assert.Equal(50,Inventory(s,bag).Capacity);
        Replay(s);
    }

    [Fact]
    public void SupplyBottleneckAndProfitableShortageAreDifferent()
    {
        Assert.Equal("SupplyFirst",PortfolioMemory.CapacityReason(100,15,85,0,true,true,150,100,true));
        Assert.Equal("Shortage",PortfolioMemory.CapacityReason(100,95,5,0,true,true,150,100,true));
        Assert.Equal("ReuseCapacity",PortfolioMemory.CapacityReason(100,95,5,0,true,true,80,100,true));
        Assert.Equal("NoRepeat",PortfolioMemory.CapacityReason(100,95,5,0,true,true,150,100,false));
        Assert.Equal("Parallel",PortfolioMemory.CapacityReason(100,95,5,0,false,true,60,100,true));
    }
}
