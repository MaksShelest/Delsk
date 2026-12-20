using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;

namespace Simulation.Tests;

public sealed class EnterpriseReviewTests
{
    private static readonly ControllerSettings Settings=new(1,"wood",CashReserveMinor:6000,
        BaseWageMinor:5,Difficulty:NpcDifficulty.Medium,CoherentEconomy:true);

    private static ControllerObservation Plant()
    {
        var d=FreeTradeTests.City(9);
        d=d with { Buildings=[..d.Buildings!.Select(b=>b.Id==8?b with {TypeId="woodworking"}:b)] };
        var o=new SimulationEngine(d).ObserveController(new(1),true);
        return o with {Tick=1000,Unemployed=40,
            CapitalOffers=[new(7,"plank",900,450,o.ProductionContent!.Terminal,null,0)],
            Development=o.Development! with {Experience=[..o.Development!.Experience.Select(x=>x with {ProductionXp=18000})]}};
    }

    [Fact]
    public void SameMissingIngredientDoesNotTriggerRepeatedRecipeChanges()
    {
        var d=FreeTradeTests.City(9);
        d=d with {Buildings=[..d.Buildings!.Select(b=>b.Id==8?b with {TypeId="dairy"}:b)]};
        var o=new SimulationEngine(d).ObserveController(new(1),true);
        var type=o.Buildings.Single(x=>x.Id.Value==8);
        o=o with {Tick=500,Buildings=[..o.Buildings.Select(x=>x==type ? x with {Level=2}:x)],
            CapitalOffers=[new(7,"curd",10,900,o.ProductionContent!.Terminal,null,0),new(8,"cheese",12,400,o.ProductionContent.Terminal,null,0)]};
        var b=new Business(o,Settings with {PreferredInput="milk"},new());
        Intent Select(Line l)
        {
            var opts=new Options(b,null);
            Recipes.Compare(b,opts,l);
            return opts.Select(505).Item1;
        }
        var line=b.Lines.Single() with {Stalled=500};
        Assert.Equal("cheese",line.Product);
        Assert.Empty(Select(line).Steps);
        var ready=line with {Input=line.Input with {Stock=[new("milk",6,0)]}};
        Assert.Contains(Select(ready).Steps,s=>s.Kind==ActionKind.SetRecipe && s.RecipeId=="make_curd");
        b.Memory.Update("recipe:"+line.Workshop.Id,498,0,498);
        Assert.Empty(Select(ready).Steps);
    }

    [Fact]
    public void MachineRequiresValueOfTimeSavedOverManualHarvest()
    {
        var o=Plant();
        var site=o.Resources.Single(r=>r.Position==new Cell(8,12));
        var ample=site with {Owner=new(1),Stock=4800,Capacity=4800};
        Proposal[] Purchases(int ticks)
        {
            var memory=new BusinessMemory();
            memory.Sales.Add(new("plank",3,300,135000));
            var observed=o with {Resources=[ample],Map=o.Map with {HarvestTicksPerUnit=ticks}};
            Strategy.Review(new(observed,Settings,memory));
            return [..memory.Proposals.Where(p=>p.Goal=="BuyMachine")];
        }
        Assert.Empty(Purchases(0));
        Assert.Equal(site.Position,Assert.Single(Purchases(40)).Site);
    }

    [Fact]
    public void ExpansionNeedsRealMarginAndResourcesDespiteHighExperience()
    {
        var o=Plant();
        var input=o.Enterprises.Single().InputId;
        var stock=o with { Inventories=[..o.Inventories.Select(x=>x.Id==input ?
            x with {Stock=[new("wood",64,0)],OccupiedVolume=128}:x)] };
        BusinessMemory Review(ControllerObservation view,long price)
        {
            var m=new BusinessMemory();
            m.Sales.Add(new("plank",3,300,price*300));
            Strategy.Review(new(view,Settings,m));
            return m;
        }
        var profitable=Review(stock,450);
        var expansion=Assert.Single(profitable.Proposals,p=>p.Goal=="ExpandEnterprise");
        Assert.True(expansion.Benefit*(100-expansion.Risk)>100*expansion.Cost);
        Assert.DoesNotContain(Review(o,450).Proposals,p=>p.Goal=="ExpandEnterprise");
        var cheap=stock with {CapitalOffers=[stock.CapitalOffers.Single() with {UnitPriceMinor=1}]};
        Assert.DoesNotContain(Review(cheap,1).Proposals,p=>p.Goal=="ExpandEnterprise");
    }

    [Fact]
    public void CancellationAfterSaveReleasesPreparedPlantInCore()
    {
        var s=ExpansionD2Tests.Initial();
        ExpansionD2Tests.Unlock(s);
        var plant=ExpansionD2Tests.Factory(s);
        ExpansionD2Tests.Step(s,new(ActionKind.PrepareEnterpriseExpansion,Building:plant.Id));
        var copy=CheckpointStore.Decode(CheckpointStore.Encode(s));
        var o=copy.Engine.ObserveController(new(1),true);
        var controller=new EntrepreneurController(Settings with {CashReserveMinor=1000000,TradeEnabled=false});
        var result=controller.Decide(o,[]);
        Assert.Equal("CancelExpansion",result.Goal);
        var command=Assert.Single(result.Actions);
        Assert.Equal(ActionKind.CancelExpansionPreparation,command.Kind);
        ExpansionD2Tests.Step(copy,command);
        Assert.DoesNotContain(plant.Id.Value,copy.Engine.ObserveController(new(1),true).Development!.Preparing);
        ExpansionD2Tests.Step(copy,new(ActionKind.SetProductionEnabled,Enterprise:new(plant.Id.Value),Enabled:true));
    }

    [Fact]
    public void FullOutputReturnsToPaidBuyerAfterTemporaryTerminalFailure()
    {
        var o=Plant();
        var b=new Business(o,Settings,new());
        var l=b.Lines.Single();
        var full=l with { Full=true, Output=l.Output with {Stock=[new("plank",48,0)]} };
        string path=Options.PathKey(o.ProductionContent!.Terminal);
        b.Memory.Reject(path,"NoPath",o.Tick,30);
        Intent Select(Business view)
        {
            var opts=new Options(view,null);
            Sales.Generate(view,opts,full,full.Product);
            return opts.Select(view.Tick+5).Item1;
        }
        Assert.Empty(Select(b).Steps);
        var next=Select(new(o with {Tick=o.Tick+120},Settings,b.Memory));
        Assert.Equal("HaulOutput",next.Goal);
        Assert.Contains(next.Steps,x=>x.Kind==ActionKind.Transfer && x.Source==full.Output.Id && x.Quantity>0);
        Assert.Equal(o.ProductionContent.Terminal,next.Steps.Last().Target);
    }

    [Fact]
    public void DeliveryClockSurvivesRestoreAndAwaitsPhysicalUnloading()
    {
        var o=Plant();
        var bag=o.Participant.InventoryId;
        var loaded=o with {Inventories=[..o.Inventories.Select(i=>i.Id==bag ? i with {Stock=[new("wood",4,0)],OccupiedVolume=8}:i)]};
        var c=new EntrepreneurController(Settings);
        var b=new Business(loaded,Settings,c.Memory);
        var l=b.Lines.Single();
        var opts=new Options(b,null);
        Supply.Source(b,opts,l,l.Input,"wood",8,"MissingInput",1000,true,0);
        var plan=opts.Select(o.Tick+5).Item1;
        Assert.Equal("DeliverInput",plan.Goal);
        c.Memory.Started(plan,b);
        c.Memory.Accepted(plan);
        c.Memory.ConfirmDelivery(loaded with {Tick=o.Tick+2,Participant=o.Participant with {Busy=true}});
        Assert.Equal(0,c.Memory.Supplies.Single().Trips);
        var restored=EntrepreneurController.Restore(c.Capture());
        restored.Memory.ConfirmDelivery(o with {Tick=o.Tick+101});
        var h=Assert.Single(restored.Memory.Supplies);
        Assert.Equal(101,h.TotalTicks);
        Assert.Equal(1,h.Trips);
        Assert.Equal(Math.Abs(101-plan.Details.Duration),h.AbsoluteError);
        c.Memory.ConfirmDelivery(loaded with {Tick=o.Tick+101});
        Assert.Equal(0,c.Memory.Supplies.Single().Trips);
    }

    [Fact]
    public void DepletedOwnedSiteIsNotPreferredToAnAccessibleProductiveSite()
    {
        var o=Plant();
        var chosen=o.Resources.Single(r=>r.Position==new Cell(8,12));
        var exhausted=o.Resources.First(r=>r.ItemId=="wood" && r!=chosen);
        var empty=exhausted with {Owner=new(1),Stock=0,Reserved=0,RegenerationQuantity=0};
        var view=o with {Resources=[empty,chosen with {Owner=new(1)}]};
        var b=new Business(view,Settings,new());
        var type=o.EquipmentTypes.First(x=>x.Accepts("wood"));
        var model=o.Fleet!.Models.First(x=>x.EquipmentTypeId==type.Id);
        var plan=Resources.Best(b,b.Lines.Single(),"wood",model,null);
        Assert.Equal(chosen.Position,plan!.Site.Position);
        Assert.Equal(0,Resources.Yield(empty,1000,0,1200,2,20));
    }

    [Fact]
    public void LongStopAndRestoredInvestmentRequireCompletionBeforeReceiptCredit()
    {
        var o=Plant();
        var e=o.Enterprises.Single();
        var w=e.Workshops.Single();
        var c=new EntrepreneurController(Settings);
        var m=c.Memory;
        m.Observe(o);
        m.Attempt(w.Id);
        m.Investments.Add(new(8,"ExpandEnterprise","plank",35000,60000,24000,1000,0,500000,
            InitialLevel:1,InitialLines:1));
        var idle=o with {Tick=1900,Enterprises=[e with { Level=2,Workshops=[w,w with {Id=901}]}],
            Economics=o.Economics! with {Receipts=[new("plank",4,1000,"ShopRevenue")]}};
        m.Observe(idle);
        Assert.Equal(900,m.Stalled("line:"+w.Id,idle.Tick));
        Assert.Equal("Deployed",m.Investments.Single().Status);
        Assert.Equal(0,m.Investments.Single().Receipts);
        var restored=EntrepreneurController.Restore(c.Capture()).Memory;
        var productive=idle with {Tick=1910,Enterprises=[idle.Enterprises.Single() with {
            Workshops=[w with {CompletedBatches=1},w with {Id=901,CompletedBatches=1}]}]};
        foreach (var memory in new[]{m,restored})
        {
            memory.Observe(productive);
            Assert.Equal(0,memory.Investments.Single().Receipts);
            memory.Observe(productive with {Tick=1920});
            Assert.Equal(1,memory.History.Single(h=>h.Workshop==w.Id).Recoveries);
            Assert.Equal(1910,memory.Investments.Single().Useful);
            Assert.Equal(1000,memory.Investments.Single().Receipts);
        }
        Assert.Equal(m.Investments,restored.Investments);
    }
}
