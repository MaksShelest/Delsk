using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class LivingScenarios
{
    internal static void Measure(string name,GameSession s,long start,params long[] owners)
    {
        var world=s.Engine.Inspect();
        var scenario=s.Engine.Configuration();
        var ledger=s.Engine.Ledger();
        var events=s.Engine.EventsSince(0);
        var accounts=owners.Select(actor=>
        {
            var id=world.Participants.Single(p=>p.Id.Value==actor).AccountId;
            var postings=ledger.Where(r=>r.Tick>start && (r.DebitAccount==id || r.CreditAccount==id)).ToArray();
            var payments=postings.GroupBy(r=>r.Reason).Select(g=>new {g.Key,entries=g.Count(),
                net=g.Sum(r=>r.CreditAccount==id?r.AmountMinor:-r.AmountMinor)}).ToArray();
            var balances=postings.GroupBy(r=>r.Tick).OrderBy(g=>g.Key).Select(g=>g.Sum(r=>r.CreditAccount==id?r.AmountMinor:-r.AmountMinor));
            long running=0;
            long minimum=balances.Select(v=>running+=v).DefaultIfEmpty().Min();
            var assets=world.Buildings.Where(b=>b.OwnerId.Value==actor&&b.Kind==BuildingKind.Production).Select(b=>
            {
                var levels=scenario.BuildingTypes!.Single(t=>t.Id==b.TypeId).Levels.Take(b.Level).ToArray();
                return new {b.TypeId,b.Level,price=levels.Sum(l=>l.PriceMinor),
                    material=levels.SelectMany(l=>l.Materials).Sum(m=>m.Quantity*scenario.Items.Single(i=>i.Id==m.ItemId).BasePriceMinor)};
            }).ToArray();
            var lines=world.Enterprises.Where(e=>e.OwnerId.Value==actor).Select(e=>new {e.RecipeId,e.CompletedBatches,e.ReasonCode});
            var trips=world.Logistics.Where(l=>l.OwnerId.Value==actor).Select(l=>new {l.VehicleId,l.CompletedTrips,l.ReasonCode,l.Trip});
            var flows=events.Where(e=>e.Tick>start && e.ActorId?.Value==actor && e.Type is "ProductionCompleted" or "MaintenanceUsed"
                or "MunicipalShiftCompleted" or "KitSale" or "ShelfSale" or "CapitalSaleSettled" or "ImportPurchased")
                .GroupBy(e=>(e.Type,e.ItemId)).Select(g=>new {g.Key.Type,g.Key.ItemId,n=g.Count(),units=g.Sum(e=>e.Quantity),gross=g.Sum(e=>e.AmountMinor)});
            return new {actor,assets,lines,trips,flows,payments,minimum,net=payments.Sum(p=>p.net)};
        }).ToArray();
        Write("scenario-"+name,new {start,end=world.Tick,accounts,hash=s.Engine.ComputeStateHash(),commands=s.CommandTape});
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData("manual")]
    [InlineData("porter")]
    [InlineData("truck")]
    [InlineData("upgraded")]
    public void AutonomousCost(string mode) => RunCost(mode);

    internal static void RunCost(string mode,bool industrial=false)
    {
        bool pair=mode is "independent" or "linked";
        var d=industrial?Start(level:1,economy:IndustrialProgressionTests.Profile()):LivingEconomyTests.City(pair);
        if(industrial)
        {
            var plot=d.Buildings!.Single(x=>x.Id==102).Position;
            var lot=d.Layout!.IndustrialLots.Single(x=>x.Cells.Contains(plot));
            d=d with
            {
                Plots=[..d.Plots!.Select(p=>pair && lot.Cells.Contains(p.Position)?p with {OwnerId=1}:p)],
                Buildings=[..d.Buildings!.Select(b=>pair && b.Id==102?b with {OwnerId=1}:
                    b.OwnerId==1 && b.TypeId=="shop"?b with {Level=2}:b)]
            };
        }
        if(mode=="independent") d=d with {Buildings=[..d.Buildings!.Select(b=>b.Id==102?b with {TypeId="dairy"}:b.OwnerId==1 && b.TypeId=="shop"?b with {Level=2}:b)]};
        if(mode=="upgraded") d=d with {Buildings=[..d.Buildings!.Select(b=>b.Id==101?b with {Level=2}:b)]};
        var s=new GameSession(new(d));
        var shop=Shop(s);
        if(mode=="truck") SupplyTransportTests.Truck(s);
        Do(s,new(ActionKind.SetShelf,Building:shop.Id,ItemId:"bread",Enabled:true,UnitPriceMinor:432));
        if(mode=="independent") Do(s,new(ActionKind.SetShelf,Building:shop.Id,ItemId:"cheese",Enabled:true,UnitPriceMinor:1554));
        if(mode=="linked") Do(s,new(ActionKind.SetRecipe,Enterprise:new(102),RecipeId:"mill_flour"));
        foreach(long id in pair?new long[]{102,101}:new long[]{101})
        {
            if(mode is not ("manual" or "truck")) Do(s,new(ActionKind.BuyLogistics,Enterprise:new(id)));
            if(mode!="manual")
                Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:new(id),Mandate:new(100000,10000,3000,StockMode.Extended,
                    Capital:id==102 || mode!="linked") {Planned=industrial}));
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:new(id),Enabled:true));
        }
        long start=s.Engine.Tick;
        if(mode=="manual")
        {
            var e=Line(s);
            while(s.Engine.Tick<start+2900)
            {
                if(Count(s,e.InputId,"flour")<4) Import(s,e.InputId,"flour",12);
                long quantity=Math.Min(12,Count(s,e.OutputId,"bread"));
                if(quantity>0 && Count(s,shop.InputId,"bread")<25)
                {
                    Move(s,Inventory(s,e.OutputId).Position);
                    Do(s,new(ActionKind.Transfer,Source:e.OutputId,Destination:Carrier(s),ItemId:"bread",Quantity:quantity));
                    Idle(s);
                    Put(s,shop.InputId,"bread",quantity);
                }
                else s.AdvanceTo(s.Engine.Tick+20);
            }
        }
        if(s.Engine.Tick<start+3000) s.AdvanceTo(start+3000);
        Measure(industrial?"17-"+mode:mode,s,start,1);
        Assert.All(s.Engine.Inspect().Enterprises.Where(e=>e.OwnerId.Value==1),e=>Assert.True(e.CompletedBatches>0));
        Assert.Contains(s.Engine.EventsSince(0),e=>e.Type=="ShelfSale" && e.ActorId?.Value==1);
    }

    [Fact]
    public void TwoVehiclesShareAPlantButNotAHold()
    {
        var s=new GameSession(new(LivingEconomyTests.City()));
        var first=SupplyTransportTests.Truck(s);
        Until(s,()=>s.Engine.FleetOf(new(1))!.Stock.Any(v=>v.ModelId=="sputnik20"),1500);
        var other=FleetE1Tests.Buy(s,"sputnik20");
        var plant=Line(s);
        Do(s,new(ActionKind.AssignVehicle,Enterprise:plant.Id,VehicleId:other.Id));
        Do(s,new(ActionKind.AssignVehicle,Enterprise:plant.Id,VehicleId:first.Id),1,false);
        Do(s,new(ActionKind.SetShelf,Building:Shop(s).Id,ItemId:"bread",Enabled:true,UnitPriceMinor:432));
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true));
        Do(s,new(ActionKind.SetSupplyPolicy,Enterprise:plant.Id,Mandate:new(100000,10000,3000,StockMode.Extended,Capital:true)));
        Until(s,()=>s.Engine.Inspect().Logistics.All(l=>l.CompletedTrips>0),2000);
        var lines=s.Engine.Inspect().Logistics;
        Assert.Equal(2,lines.Select(l=>l.VehicleId).Distinct().Count());
        Assert.Equal(2,lines.Select(l=>l.GroupId).Distinct().Count());
        Assert.Equal(2,lines.Select(l=>l.CargoInventory).Distinct().Count());
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
    }

    private static ScenarioDefinition Industrial()
    {
        var p=LivingEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        var d=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),p,
            new(9,Seed:42,CommerceVersion:1,PreparedSupply:true,MovementSpeedMultiplier:1.2m),vnextBalance:MapDesignTests.Balance()).Scenario;
        var economy=d.Economy!;
        var industry=economy.Industry!;
        var city=industry.City!;
        var supply=industry.Supply!;
        return d with {Elections=d.Elections! with {PauseForBallots=false},
            Economy=economy with {Industry=industry with
            {
                City=city with {Policy=city.Policy! with {Contracts=ContractAccess.Always}},
                Supply=supply with {Living=supply.Living! with {SharedMarket=true,Components=true,RegionalMinor=175}}
            }}};
    }

    internal static void RunSales(string mode)
    {
        var d=Industrial();
        var s=new GameSession(new(d));
        foreach(var (actor,shifts,recipe) in new[]{(4,3,"assemble_drive"),(8,6,"make_prochip")})
        {
            Move(s,s.Engine.RetailOf(new(actor))!.MunicipalOffice!.Value,actor);
            for(int i=0;i<shifts;i++)
            {
                Do(s,new(ActionKind.StartMunicipalShift),actor);
                Idle(s,actor);
            }
            if(mode=="office")continue;
            var plant=Line(s,actor);
            var r=d.Recipes.Single(x=>x.Id==recipe);
            Do(s,new(ActionKind.SetRecipe,Enterprise:plant.Id,RecipeId:recipe),actor);
            foreach(var m in r.Ingredients) Import(s,plant.InputId,m.ItemId,2*m.Quantity,actor);
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true),actor);
            Until(s,()=>Line(s,actor).CompletedBatches==2,1000);
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:false),actor);
            Move(s,Inventory(s,plant.OutputId).Position,actor);
            Do(s,new(ActionKind.Transfer,Source:plant.OutputId,Destination:Carrier(s,actor),ItemId:r.OutputItem,Quantity:2),actor);
            Idle(s,actor);
            Move(s,d.CapitalDemand!.Terminal,actor);
        }
        if(mode=="kit")
        {
            s.AdvanceTo((s.Engine.Tick/1000+1)*1000);
            var order=s.Engine.RetailOf(new(4))!.Kit!;
            Do(s,new(ActionKind.AcceptKit,ContractId:order.Id),4);
            Do(s,new(ActionKind.DeliverKit,ContractId:order.Id,ItemId:"drive",Quantity:2),4);
            Assert.DoesNotContain(s.Engine.Ledger(),p=>p.Reason=="KitPayment");
            Do(s,new(ActionKind.AcceptKit,ContractId:order.Id),8);
            Do(s,new(ActionKind.DeliverKit,ContractId:order.Id,ItemId:"prochip",Quantity:2),8);
            Assert.Equal(300000,s.Engine.Ledger().Where(p=>p.Reason=="KitPayment").Sum(p=>p.AmountMinor));
        }
        if(mode=="components")
        {
            for(int i=0;i<4;i++)
            {
                CapitalOfferView? Bid()=>s.Engine.Inspect().CapitalOffers.FirstOrDefault(b=>b.ItemId is "drive" or "prochip" &&
                    b.RemainingQuantity>b.RequestedQuantity && b.ExpiresAtTick>s.Engine.Tick+1);
                Until(s,()=>Bid()!=null,2100);
                var bid=Bid()!;
                long actor=bid.ItemId=="drive"?4:8;
                Assert.Equal(actor==4?50000:70000,bid.UnitPriceMinor);
                Do(s,new(ActionKind.SellAvailableToCapital,OfferId:bid.Id,ItemId:bid.ItemId,Quantity:1),actor);
                Until(s,()=>s.Engine.Ledger().Count(p=>p.Reason=="CapitalSettlement")==i+1,500);
            }
            Assert.Equal(240000,s.Engine.Ledger().Where(p=>p.Reason=="CapitalSettlement").Sum(p=>p.AmountMinor));
        }
        Measure(mode,s,0,4,8);
        var world=s.Engine.Inspect();
        Assert.Equal(175*s.Engine.EventsSince(0).Where(e=>e.Type=="RegionalGrant").Sum(e=>e.Quantity),
            s.Engine.Ledger().Where(p=>p.Reason=="RegionalGrant").Sum(p=>p.AmountMinor));
        Assert.True(world.EmploymentGroups.Sum(g=>g.Headcount)+world.Unemployed<=world.Population);
    }
}

public sealed class PairedPlantScenarios
{
    [Theory]
    [InlineData("independent")]
    [InlineData("linked")]
    public void AutonomousCost(string mode) => LivingScenarios.RunCost(mode);
}

public sealed class IndustrialSalesScenarios
{
    [Theory]
    [InlineData("kit")]
    [InlineData("office")]
    public void IndustrialSales(string mode) => LivingScenarios.RunSales(mode);
}

public sealed class ComponentSalesScenario
{
    [Fact]
    public void FourSuccessiveSales() => LivingScenarios.RunSales("components");
}
