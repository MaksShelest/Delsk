using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class Industry17Tests
{
    internal static ScenarioDefinition Setup(long treasury=1000000,int share=20,IndustrialRules? settings=null)
    {
        var d=City(8);
        return d with {StartingTreasuryMinor=treasury,Population=114,
            Labor=d.Labor! with {GrowthPerPeriod=0,MaximumPopulation=114},
            Economy=d.Economy! with {Industry=settings??new(),CityDemand=d.Economy!.CityDemand! with {WagePercent=share}}};
    }

    [Theory]
    [InlineData("coal",51,11)]
    [InlineData("coal",24,11)]
    [InlineData("bauxite",52,16)]
    [InlineData("bauxite",28,16)]
    [InlineData("oil",13,11)]
    [InlineData("quartz",30,11)]
    public void MineralDistrictHasPhysicalAccess(string item,int x,int z)
    {
        var s=new GameSession(new(Setup()));
        var cell=new Cell(x,z);
        Step(s,new(ActionKind.BuyResource,Target:cell,ItemId:item));
        // Освобождаем физическое место поставки, обе площадки салона заняты на старте.
        var moved=EquipmentClassesI6C22Tests.Buy(s,"wood");
        FleetE1Tests.Board(s,moved);
        Move(s,s.Engine.Configuration().Layout!.InitialCityDirtCells[0]);
        Step(s,new(ActionKind.LeaveVehicle));
        Move(s,s.Engine.FleetOf(new(1))!.Dealer);
        Step(s,new(ActionKind.BuyVehicle,VehicleId:0,EquipmentTypeId:"extractor_mine_1"));
        s.AdvanceTo(s.Engine.InspectFleet()!.NextSupplyTick);
        var extractor=s.Engine.InspectFleet()!.Vehicles.Single(v=>v.ModelId=="extractor_mine_1");
        var id=new EquipmentId(extractor.Id);
        FleetE1Tests.Board(s,extractor);
        Move(s,cell);
        Step(s,new(ActionKind.PlaceEquipment,Equipment:id,ItemId:item));
        Step(s,new(ActionKind.SetEquipmentMode,Equipment:id,Mode:EquipmentMode.Automatic));
        for(int i=0;i<200&&FleetE1Tests.Stock(s,extractor.CargoInventory,item)==0;i++)s.Step();
        Assert.True(FleetE1Tests.Stock(s,extractor.CargoInventory,item)>0);
        Assert.Equal(0,Resume(s).Engine.Community()!.Error);
    }

    [Fact]
    public void PeopleTaxesAndMoney()
    {
        var p=new IndustrialRules();
        Assert.Equal([17,3,5,6,83],p.Split(114));
        foreach(long n in new long[]{0,1,3,14,1000000000})
        {
            Assert.Equal(n,p.Split(n).Sum());
            Assert.All(p.Split(n),v=>Assert.True(v>=0));
        }
        Assert.Equal((300L,0),p.TaxOn(10000));
        Assert.Equal([700,500,400,200,200],SimulationEngine.AllocateBudget(2000,35,25,20,10,10));
        var s=new GameSession(new(Setup()));
        s.AdvanceTo(103);
        s=Resume(s);
        s.AdvanceTo(200);
        var c=s.Engine.Community()!;
        Assert.Equal(0,c.Error);
        Assert.Equal(114,c.PrivateJobs+c.Unemployed+c.Data.Jobs.Sum());
        Assert.Equal([11900,2100,3000,4200],c.Data.Salary);
        Assert.Equal(c.Income/5,c.Funded);
        Assert.Equal(0,c.Data.Subsidy+c.Paid);
        Assert.True(c.Data.Wallet[4]>0);
        Capture(s,"community");
        Resume(s);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(47)]
    public void GrantCannotExceedLimit(int share)
    {
        var s=new GameSession(new(Setup(0,share,new(AidPerThousand:5000))));
        s.AdvanceTo(100);
        var c=Resume(s).Engine.Community()!;
        Assert.Equal(0,c.Error);
        Assert.Equal(c.Income*share/100,c.Funded);
        Assert.InRange(c.Data.Subsidy,1,500);
        Assert.True(c.Data.Shortfall>0);
        Assert.Equal(0,c.Data.Procurement.Sum());
    }

    [Fact]
    public void LocalSalesAndPickupTaxOnlyOnce()
    {
        var s=new GameSession(new(Setup()));
        var stall=Stock(s,2,"steel",4);
        Assert.Equal(0,s.Engine.Community()!.Tax);
        Step(s,Sale(stall,"steel",10000),2);
        Step(s,Buy(stall,1,price:10000));
        Assert.Equal(300,s.Engine.Community()!.Tax);
        Step(s,Sale(stall,"steel",17),2);
        Step(s,Buy(stall,1,price:17));
        var copy=Resume(s);
        foreach(var session in new[]{s,copy})
        {
            Step(session,Buy(stall,1,price:17));
            Move(session,stall.Position);
            var paid=session.Engine.RetailOf(new(1))!.Waiting.First();
            Step(session,PlayerDesk.Transfer(paid.Inventory,Carrier(session,1).Value,"steel",1));
            Idle(session);
            Assert.Equal(301,session.Engine.Community()!.Tax);
            Assert.Equal(2,session.Engine.SalesRemainder(new(2)));
        }
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
    }

    internal static void Import(GameSession s,InventoryId target,string item,long count,long actor=1)
    {
        var stock=s.Engine.ProductionContentOf(new(actor))!.Imports.Single(i=>i.ItemId==item);
        if(stock.Remaining<count)s.AdvanceTo(stock.NextRefreshTick);
        var command=s.Send(new(actor),new(ActionKind.BuyImport,ItemId:item,Quantity:count));
        s.Step();
        var result=s.Engine.Result(command)!;
        Assert.True(result.Status==ResultStatus.Accepted,item+" "+result.ReasonCode+" "+s.Engine.Tick);
        var terminal=s.Engine.ProductionContentOf(new(actor))!;
        Move(s,terminal.Terminal,actor);
        Step(s,PlayerDesk.Transfer(terminal.Pickup!.Value.Value,Carrier(s,actor).Value,item,count),actor);
        Idle(s,actor);
        Put(s,target,item,count,actor);
    }

    internal static ScenarioDefinition Plant(string industry,int level)
    {
        var d=Setup();
        var dev=d.Economy!.Development!;
        return d with
        {
            Participants=[..d.Participants.Select(p=>p with {InventoryCapacity=500})],
            Buildings=[..d.Buildings!.Select(b=>b.Id!=8?b:b with {TypeId=industry,Level=level,Enabled=false})],
            Labor=d.Labor! with {StepTicks=1,MobilityDenominator=1,MobilityNumerator=1},
            // В подготовленной конфигурации опыт первой реально выпущенной партии открывает технологии.
            Economy=d.Economy with {Development=dev with {Industries=[..dev.Industries.Select(i=>i.Id!=industry?i:
                i with {Products=[..i.Products.Select(p=>p with {XpPerUnit=40000})]})]}}
        };
    }

    [Theory]
    [InlineData("chemical",3,"make_coke make_lubricant make_bitumen make_plastic")]
    [InlineData("electronics",4,"make_chip make_board make_controller make_electronics")]
    [InlineData("metallurgy",2,"smelt_steel make_aluminum")]
    [InlineData("woodworking",2,"saw_planks make_box")]
    [InlineData("machinery",1,"assemble_motor make_spare")]
    public void ActualProductionUsingFiniteImports(string industry,int level,string sequence)
    {
        var d=Plant(industry,level);
        var s=new GameSession(new(d));
        EnterpriseView Line()=>s.Engine.Observe(new(1)).OwnEnterprises.Single();
        if(industry=="electronics")Import(s,Line().InputId,"box",3);
        foreach(var id in sequence.Split(' '))
        {
            var r=d.Recipes.Single(x=>x.Id==id);
            foreach(var m in r.Ingredients)Import(s,Line().InputId,m.ItemId,m.Quantity);
            if(id!=Line().RecipeId)Step(s,new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:id));
            Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
            long before=Line().CompletedBatches;
            s.AdvanceTo(s.Engine.Tick+2*r.FullStaffTicks+20);
            Assert.True(Line().CompletedBatches>before,id+" "+Line().ReasonCode);
            Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:false));
            foreach(var m in r.Ingredients)Assert.True(s.Engine.Inspect().Flows.Single(f=>f.ItemId==m.ItemId).RecipeInput>=m.Quantity);
            Assert.True(s.Engine.Inspect().Flows.Single(f=>f.ItemId==r.OutputItem).Produced>=r.OutputQuantity);
        }
        Assert.Equal(0,Resume(s).Engine.Community()!.Error);
        Capture(s,industry);
    }

    [Fact]
    public void PastryDurablesAndMunicipalOrder()
    {
        var s=new GameSession(new(Setup()));
        var stall=Stock(s,2,"pastry",10);
        Step(s,Sale(stall,"pastry",65),2);
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        Assert.True(s.Engine.Community()!.Data.Spend[2]>0);
        Step(s,Sale(stall,"pastry",100000),2);
        var durable=Stock(s,3,"electronics",3);
        Step(s,Sale(durable,"electronics",100),3);
        var source=Stock(s,1,"plank",5);
        Step(s,Sale(source,"plank",1));
        Step(s,Sale(stall,"pastry",100000),2);
        Step(s,Buy(stall,1,"pastry",100000));
        var previous=s.Engine.Community()!;
        long tax=previous.Tax;
        s.AdvanceTo((s.Engine.Tick/100+1)*100);
        var c=Resume(s).Engine.Community()!;
        Assert.True(c.Data.Procurement[1]>0);
        Assert.InRange(c.Data.Procurement.Sum(),1,c.Data.OrderLimit);
        Assert.Equal(tax+(c.Data.Spend[4]-previous.Data.Spend[4])*3/100,c.Tax);
        Assert.True(c.Data.Stock[1]>0);
        Assert.True(c.Data.Stock[1]<=3);
        Capture(s,"sales");
    }

    [Fact]
    public void MissingBoxesHoldBatchWhileServiceRecovers()
    {
        var d=Plant("food",2);
        var s=new GameSession(new(d));
        EnterpriseView Line()=>s.Engine.Observe(new(1)).OwnEnterprises.Single();
        var bay=new InventoryId(s.Engine.Conditions(new(1)).Single(x=>x.Kind=="plant").Inventory);
        Import(s,Line().InputId,"grain",16);
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
        s.AdvanceTo(s.Engine.Tick+50);
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:false));
        Import(s,Line().InputId,"flour",4);
        Step(s,new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:"bake_bread"));
        Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
        s.AdvanceTo(s.Engine.Tick+90);
        Assert.Equal("NoBoxes",Line().ReasonCode);
        Assert.Equal(0,s.Engine.Inspect().Flows.Single(f=>f.ItemId=="bread").Produced);
        s=Resume(s);
        Import(s,bay,"box",1);
        s.AdvanceTo(s.Engine.Tick+15);
        Assert.Equal(1,s.Engine.Inspect().Flows.Single(f=>f.ItemId=="box").RecipeInput);
        Assert.Equal(50,s.Engine.Inspect().Flows.Single(f=>f.ItemId=="bread").Produced);
        Resume(s);
    }

    [Fact]
    public void GradualWearStopsAtFloorAndCanBeRepaired()
    {
        var s=new GameSession(new(Setup(settings:new(PlantUse:1000,WarningTicks:2,WearTicks:10,RepairTicks:10))));
        ConditionView Read()=>s.Engine.Conditions(new(1)).Single(x=>x.Kind=="plant");
        s.AdvanceTo(499);
        Assert.Equal(10000,Read().Condition);
        s=Resume(s);
        s.AdvanceTo(510);
        Assert.InRange(Read().Condition,9000,9999);
        s.AdvanceTo(610);
        Assert.Equal(65,Read().Efficiency);
        Assert.Equal(0,Read().Parts.Single().Used);
        Import(s,new(Read().Inventory),"plank",6);
        s.AdvanceTo(s.Engine.Tick+15);
        Assert.True(Read().Efficiency>65);
        Assert.True(Read().Parts.Single().Used>0);
        Resume(s);
    }

    [Theory]
    [InlineData("woodworking","food","box",2)]
    [InlineData("chemical","metallurgy","coke",1)]
    [InlineData("metallurgy","machinery","steel",1)]
    [InlineData("metallurgy","electronics","copper",1)]
    [InlineData("chemical","electronics","plastic",3)]
    [InlineData("woodworking","materials","plank",1)]
    public void SupplierProducesSellsAndCustomerCollects(string supplier,string customer,string item,int level)
    {
        var d=Plant(supplier,level);
        var lot=d.Layout!.IndustrialLots[10];
        var s=new GameSession(new(d with
        {
            Plots=[..d.Plots!.Select(p=>lot.Cells.Contains(p.Position)?p with {OwnerId=2}:p)],
            Buildings=[..d.Buildings!,new(9,2,IndustrialParcels.TryFrame(lot)!.Value.Anchor,customer)]
        }));
        EnterpriseView Line()=>s.Engine.Observe(new(1)).OwnEnterprises.Single();
        var recipe=d.Recipes.First(r=>r.OutputItem==item);
        foreach(var id in new[]{Line().RecipeId,recipe.Id}.Distinct())
        {
            var r=d.Recipes.Single(r=>r.Id==id);
            foreach(var m in r.Ingredients)Import(s,Line().InputId,m.ItemId,m.Quantity);
            if(id!=Line().RecipeId)Step(s,new(ActionKind.SetRecipe,Enterprise:new(8),RecipeId:id));
            Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:true));
            s.AdvanceTo(s.Engine.Tick+2*r.FullStaffTicks+20);
            Step(s,new(ActionKind.SetProductionEnabled,Enterprise:new(8),Enabled:false));
        }
        var shop=s.Engine.Observe(new(1)).OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop);
        Step(s,PlayerDesk.Transfer(Line().OutputId.Value,Carrier(s).Value,item,2));
        Idle(s);
        Put(s,shop.InputId,item,2);
        long price=d.Items.Single(i=>i.Id==item).BasePriceMinor;
        Step(s,Sale(shop,item,price));
        Step(s,new(ActionKind.PublishNeed,ItemId:item,Quantity:2,MaximumPriceMinor:price-1,Enabled:true,WageMinor:5000),2);
        s.AdvanceTo(s.Engine.Tick+20);
        Assert.Empty(s.Engine.RetailOf(new(2))!.Waiting);
        Step(s,new(ActionKind.PublishNeed,ItemId:item,Quantity:2,MaximumPriceMinor:price,Enabled:true,WageMinor:5000),2);
        s.AdvanceTo(s.Engine.Tick+20);
        var receipt=Assert.Single(s.Engine.RetailOf(new(2))!.Waiting);
        Assert.Equal(2,receipt.Remaining);
        Move(s,shop.Position,2);
        Step(s,PlayerDesk.Transfer(receipt.Inventory,Carrier(s,2).Value,item,2),2);
        Idle(s,2);
        var input=s.Engine.Observe(new(2)).OwnEnterprises.Single().InputId;
        Put(s,input,item,2,2);
        Assert.Equal(2,FleetE1Tests.Stock(s,input,item));
        Assert.Empty(Resume(s).Engine.RetailOf(new(2))!.Waiting);
    }

    [Fact]
    public void UpgradeStockIsSeparateFromSalesAndUsesRealMaterials()
    {
        var s=new GameSession(new(Plant("woodworking",1)));
        var shop=s.Engine.Observe(new(1)).OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop);
        var stage=new InventoryId(s.Engine.Conditions(new(1)).Single(v=>v.Kind=="shop").Inventory);
        Import(s,stage,"wood",10);
        Step(s,new(ActionKind.UpgradeBuilding,Building:shop.Id));
        Assert.Equal(0,FleetE1Tests.Stock(s,stage,"wood"));
        var supplier=Stock(s,2,"plank",15);
        Move(s,supplier.Position);
        Step(s,Buy(supplier,15,"plank") with {Enabled=true});
        Idle(s);Put(s,stage,"plank",15);
        Import(s,stage,"gravel",8);
        Import(s,stage,"steel",4);
        Step(s,new(ActionKind.UpgradeBuilding,Building:shop.Id));
        Assert.Equal(3,Resume(s).Engine.Observe(new(1)).OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop).Level);
        Assert.Equal(0,FleetE1Tests.Stock(s,stage,"plank"));
        Assert.True(Agents.Algorithmic.AlgorithmicController.ShopPays(30000,1000,0,11000,15000,5000));
        Assert.False(Agents.Algorithmic.AlgorithmicController.ShopPays(30000,1000,0,11000,10000,5000));
    }

    [Fact]
    public void PlannerStagesLocalMaterialsAndReopensWithStockTarget()
    {
        var s=new GameSession(new(Plant("woodworking",1)));
        var planner=new AlgorithmicController(new(1,"wood"),42,[1,2,3,4]);
        var stand=Stock(s,1,"plank",10);
        Step(s,Sale(stand,"plank",1000));
        Step(s,Buy(stand,10,"plank",1000),2);
        var supplier=Stock(s,3,"wood",10);
        Step(s,Sale(supplier,"wood",60),3);
        ControllerObservation View()=>s.Engine.ObserveController(new(1));
        var goals=new List<ActionKind>();
        for(int i=0;i<5&&View().Buildings.Single(x=>x.Kind==BuildingKind.Shop).Level<2;i++)
        {
            var o=View();
            var proposal=planner.IndustrialDelivery(o,o.Enterprises.Single(),o.Retail!,o.Economics!.Industry!);
            Assert.NotNull(proposal);
            foreach(var step in proposal.Steps)
            {
                goals.Add(step.Action.Kind);
                Step(s,step.Action);
                Idle(s);
            }
        }
        Assert.Contains(ActionKind.BuyGoods,goals);
        Assert.DoesNotContain(ActionKind.BuyImport,goals);
        Assert.Contains(ActionKind.Transfer,goals);
        Assert.Contains(ActionKind.UpgradeBuilding,goals);
        var v=View();var e=v.Enterprises.Single();var market=v.Retail!;
        Assert.Empty(market.Waiting);
        var shop=v.Buildings.Single(x=>x.Kind==BuildingKind.Shop);
        Assert.Equal(2,shop.Level);
        var target=planner.LocalMarket(v,e,market,shop,[..market.Offers.Where(x=>x.Seller==1)],
            v.Map.Recipes.Single(r=>r.Id==e.RecipeId),v.Economics!.Industry!,30000,5000).First();
        Step(s,target.Steps.Single().Action);
        Assert.NotNull(Resume(s).Engine.RetailOf(new(1))!.Offers.Single(x=>x.Seller==1).Shelf.Target);
    }

    [Fact]
    public void SurplusExcludesTwoBatchesAndService()
    {
        var s=new GameSession(new(Plant("woodworking",1)));
        var planner=new AlgorithmicController(new(1,"wood"),42,[1,2,3,4]);
        var input=s.Engine.Observe(new(1)).OwnEnterprises.Single().InputId;
        Import(s,input,"wood",34);
        Import(s,input,"plank",1);
        var v=s.Engine.ObserveController(new(1));
        Assert.Equal(2,planner.Surplus(v,"wood").Sum(x=>x.Count));
        Assert.Empty(planner.Surplus(v,"plank"));
        Assert.True(AlgorithmicController.ProjectReturn(25,12,500,28000,8000,18)>0);
        Assert.True(AlgorithmicController.ProjectReturn(1,12,500,28000,8000,18)<0);
    }

    [Fact]
    public void MileageWearAndContinuedMovement()
    {
        var s=new GameSession(new(Setup(settings:new(TruckDistance:1,WarningTicks:0,WearTicks:8))));
        var model=s.Engine.FleetOf(new(1))!.Stock.First(v=>v.ModelId is "sputnik20" or "muravey70" or "eger70" or "vector200").ModelId;
        var truck=FleetE1Tests.Buy(s,model);
        FleetE1Tests.Board(s,truck);
        Move(s,new(90,6));
        ConditionView Read()=>s.Engine.Conditions(new(1)).Single(x=>x.Id==truck.Id&&x.Kind=="vehicle");
        Assert.True(Read().Distance>0);
        Assert.InRange(Read().Efficiency,65,97);
        long before=Read().Distance;
        s=Resume(s);
        Move(s,new(91,6));
        Assert.True(Read().Distance>before);
    }
}
