using Simulation.Core;
using Agents.Algorithmic;
using static Simulation.Tests.SupplyTests;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class IntegratedSupplyTests
{
    internal static ScenarioDefinition Prepared()
    {
        var profile=SupplyEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));
        return OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(9,Seed:42,CommerceVersion:1,PreparedSupply:true),vnextBalance:MapDesignTests.Balance()).Scenario;
    }

    [Fact]
    public void PreparedSupplyIsGenesisNotPurchases()
    {
        var d=Prepared();
        Assert.All(d.Participants,p=>Assert.Equal(30000,p.CashMinor));
        var s=new GameSession(new(d));
        Assert.Equal(11,d.Participants.Sum(p=>Line(s,p.Id).Workshops.Length));
        Assert.Equal(8,d.Buildings!.Where(b=>b.Id is >=101 and <=110).Select(b=>b.TypeId).Distinct().Count());
        Assert.Equal(12,d.Participants.Sum(p=>s.Engine.FleetOf(new(p.Id))!.Vehicles.Length));
        Assert.DoesNotContain(s.Engine.Ledger(),x=>x.Reason is "Construction" or "VehiclePurchase");
        s.AdvanceTo(12);
        var restored=Resume(s);
        restored.AdvanceTo(16);
        s.AdvanceTo(16);
        Assert.Equal(s.Engine.ComputeStateHash(),restored.Engine.ComputeStateHash());
    }

    [Fact]
    public void ActiveManufacturerMayPublishWithoutHandingOutReservedUnits()
    {
        var s=new GameSession(new(Start()));
        Produce(s,2,"grain",3,"mill_flour");
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:Line(s,2).Id,Enabled:true),2);
        Assert.True(Line(s,2).Enabled);
        var offer=Offer(s);
        Assert.True(Line(s,2).Enabled);
        Assert.Equal(3,s.Engine.RetailOf(new(1))!.Wholesale.Single().Available);
        Do(s,new(ActionKind.OfferWholesale,Building:new(102),ItemId:"flour",UnitPriceMinor:392,Quantity:5,
            Wholesale:new(2,1,100)),3,false);
        Move(s,offer.Position);
        Do(s,new(ActionKind.CollectWholesale,ContractId:offer.Id,Quantity:4),ok:false);
        Assert.Equal(3,Count(s,Line(s,2).OutputId,"flour"));
        Do(s,new(ActionKind.CollectWholesale,ContractId:offer.Id,Quantity:3));
        Assert.Equal(3,Count(s,Carrier(s),"flour"));
        Resume(s);
    }

    [Fact]
    public void ReturnHomeDoesNotBlockTerminalWhenBuyerWithdraws()
    {
        var d=Start();
        var rules=d.Economy!;
        var industry=rules.Industry!;
        var city=industry.City!;
        var policy=city.Policy!;
        var market=policy.Exchange!;
        var none=market with {Lines=[..market.Lines.Select(x=>x.Item=="bread"?x with {Limit=0,Special=0}:x)]};
        d=d with {Economy=rules with {Industry=industry with {City=city with {Policy=policy with {Exchange=none}}}}};
        var s=new GameSession(new(d));
        Move(s,new(97,6),3);
        Move(s,new(98,6),4);
        var origin=Line(s).OutputId;
        Import(s,origin,"bread",3);
        var truck=SupplyTransportTests.Truck(s);
        var p=new Itinerary("Возврат",[new([new(origin.Value,"bread",true,3)]),new([new(0,"bread",false)])],
            false,ReturnHome:true);
        Do(s,new(ActionKind.SetItinerary,VehicleId:truck.Id,Route:p));
        Until(s,()=>s.Engine.ActiveRoute(truck.Id)?.Homing==true);
        Assert.Equal(3,Count(s,truck.CargoInventory,"bread"));
        var copy=Resume(s);
        foreach(var game in new[]{s,copy})
        {
            Until(game,()=>game.Engine.ActiveRoute(truck.Id)==null);
            Assert.Equal(3,Count(game,origin,"bread"));
            Assert.Equal(0,Count(game,truck.CargoInventory,"bread"));
            Assert.Equal(Inventory(game,origin).Position,Inventory(game,truck.CargoInventory).Position);
            Assert.Contains(game.Engine.Ledger(),x=>x.Reason=="LogisticsWages");
            Assert.DoesNotContain(game.Engine.Ledger(),x=>x.Reason=="CapitalSettlement");
        }
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
    }

    [Fact]
    public void AutonomousRecoveryNeedsAnOpenOfficeAndAnActualShift()
    {
        var d=Prepared();
        var economy=d.Economy!;
        var sector=economy.Industry!;
        var city=sector.City!;
        var policy=city.Policy! with {Contracts=ContractAccess.Recovery};
        d=d with
        {
            Economy=economy with {Industry=sector with {City=city with {Policy=policy}}},
            Participants=[..d.Participants.Select(p=>p.Id==8?p with {CashMinor=0}:p)]
        };
        var s=new GameSession(new(d));
        var agent=new EntrepreneurController(new(8,"copper",Difficulty:NpcDifficulty.Medium),"V9E");
        CommandResult[] replies=[];
        for(int tick=0;tick<600 && !s.Engine.Ledger().Any(p=>p.Reason=="MunicipalShiftPay");tick++)
        {
            var decision=agent.Decide(s.Engine.ObserveController(agent.Actor,true),[..replies]);
            string? id=null;
            if(decision.Actions.FirstOrDefault() is {} a)
            {
                id=s.Send(agent.Actor,a);
                agent.CommandSubmitted(id);
                agent=EntrepreneurController.Restore(agent.Capture());
            }
            s.Step();
            replies=id==null?[]:[s.Engine.Result(id)!];
        }
        var pay=Assert.Single(s.Engine.Ledger(),p=>p.Reason=="MunicipalShiftPay");
        var start=Assert.Single(s.CommandTape,c=>c.Command.Action.Kind==ActionKind.StartMunicipalShift);
        Assert.Equal(policy.ShiftTicks,pay.Tick-start.Command.IssuedAtTick-1);
        Assert.Equal(policy.ShiftNetMinor,s.Engine.ObserveController(agent.Actor,true).Account.BalanceMinor);
        Write("recovery-v9e",new {s.Engine.Tick,pay,commands=s.CommandTape});
        Resume(s);
    }

    [Fact]
    public void FundedFlourOfferCanBeCollectedByBuyersPlanner()
    {
        var s=new GameSession(new(Start()));
        Produce(s,2,"grain",10,"mill_flour");
        Produce(s,1,"flour",1,"bake_bread");
        var truck=SupplyTransportTests.Truck(s);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:Line(s).Id,Enabled:true));
        var order=Offer(s,minimum:1);
        var settings=new ControllerSettings(1,"grain",Difficulty:NpcDifficulty.Medium);
        var agent=new EntrepreneurController(settings,"V9E");
        var b=new Business(s.Engine.ObserveController(agent.Actor,true),settings,agent.Memory);
        var l=Assert.Single(b.Lines);
        var options=new Options(b,null);
        Supply.Materials(b,options,l);
        var selected=options.Select(0).Item1;
        var job=Assert.Single(b.O.OwnLogistics);
        var unit=b.O.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==truck.Id);
        Assert.Null(Freight.Quote(b,unit.Position,order.Position,unit.Model,job.VehicleId));
        Assert.NotNull(Freight.Quote(b,unit.Position,order.Position,unit.Model,job.VehicleId,order.Position));
        Assert.True(selected.Goal=="DispatchPurchase",selected.Goal+" "+selected.Details.Constraint+
            " "+string.Join(',',options.Candidates.Select(p=>p.Goal))+" "+l.Recipe.Id+" "+l.Margin+" "+l.Buyers);
        var action=Assert.Single(selected.Steps);
        Assert.Equal(ActionKind.SetItinerary,action.Kind);
        Assert.Equal(truck.Id,action.VehicleId);
        Do(s,action);
        Until(s,()=>s.Engine.RetailOf(agent.Actor)!.Wholesale.Single().Order.History.Length>0,1000);
        var sale=s.Engine.RetailOf(agent.Actor)!.Wholesale.Single().Order;
        Assert.Equal(truck.Id,sale.History[0].Vehicle);
        Assert.Equal(order.Price*sale.History[0].Units,s.Engine.Ledger().Single(p=>p.Reason=="WholesalePayment").AmountMinor);
        Until(s,()=>s.Engine.EventsSince(0).Any(e=>e.Type=="RouteUnloaded" && e.ItemId=="flour"));
        Write("directed-purchase",new {s.Engine.Tick,sale,action});
        Resume(s);
    }

    [Theory]
    [InlineData(5,"make_box","plank",5)]
    [InlineData(2,"glass_box","glass",10)]
    [InlineData(6,"plastic_box","plastic",5)]
    public void BoxesFromOneRealBatch(long actor,string recipe,string input,int normal)
    {
        var initial=Prepared();
        foreach(int factor in new[]{1,2})
        {
            // Отдельное изменение профиля на границе сценария. Обновляем также
            // версии рецепта и справочник выпуска для проверки конфигурации.
            var dev=initial.Economy!.Development!;
            var products=dev with {Industries=[..dev.Industries.Select(i=>i with
            {Products=[..i.Products.Select(p=>p.ItemId=="box"?p with {Quantity=p.Quantity*factor}:p)]})]};
            var d=initial with
            {
                Recipes=[..initial.Recipes.Select(r=>r.OutputItem=="box"?r with {OutputQuantity=r.OutputQuantity*factor}:r)],
                Economy=initial.Economy with {Development=products}
            };
            var s=new GameSession(new(d));
            var e=Line(s,actor);
            Produce(s,actor,input,1,recipe);
            int n=normal*factor;
            Assert.Equal(0,Count(s,e.InputId,input));
            Assert.Equal(n,Count(s,e.OutputId,"box"));
            var money=s.Engine.Ledger().GroupBy(r=>r.Reason).ToDictionary(g=>g.Key,g=>g.Sum(r=>r.AmountMinor));
            long replacement=d.Items.Single(i=>i.Id==input).BasePriceMinor;
            long wages=money["Wages"],energy=money["Energy"],paid=money["ImportPurchase"];
            Write($"box-{recipe}-{factor}",new {actor,recipe,factor,n,input,replacement,wages,energy,paid,s.Engine.Tick,
                hash=s.Engine.ComputeStateHash(),commands=s.CommandTape});
            Assert.True(energy>0 && wages>0 && paid>0);
            Resume(s);
        }
    }
}
