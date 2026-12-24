using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class ProductionPlannerTests
{
    [Theory]
    [InlineData(150,6667)]
    [InlineData(150,8000)]
    [InlineData(150,10000)]
    [InlineData(170,5882)]
    [InlineData(170,7000)]
    [InlineData(170,10000)]
    public void ProductionOnlyWithCarriedFractions(int t,int w)
    {
        var old=IntegratedSupplyTests.Prepared().Economy!.Workshops!;
        var rules=old with {Trial=new(t,w)};
        rules.Validate();
        Assert.Equal(2*t,Enumerable.Range(0,100).Sum(i=>rules.BatchTicks(2,i)));
        if (t==170) Assert.Equal([3L,4,3,4,3],Enumerable.Range(0,5).Select(i=>rules.BatchTicks(2,i)));
        long paid=0;
        int carry=0;
        for(int i=0;i<10000;i++)
        {
            var a=rules.Accrue(25,7,carry);
            paid+=a.Paid;
            carry=a.Remainder;
        }
        Assert.Equal(1667L*105*7*w*10000,paid*100000000+carry);
        Assert.Equal(WorkshopRules.MarketRate(old,EmploymentRole.Logistics,25),
            WorkshopRules.MarketRate(rules,EmploymentRole.Logistics,25));
        Assert.Equal(WorkshopRules.Payroll(old,25,137),WorkshopRules.Payroll(rules,25,137));
        Assert.Throws<ArgumentException>(()=>new ProductionTrial(t,0).Validate());
    }

    [Fact]
    public void ProductionForecastAndLotThreshold()
    {
        Assert.Equal(8,ProductionMemory.Pace(8,16,48));
        Assert.True(ProductionMemory.Pace(8,8,8)>ProductionMemory.Pace(0,0,8));
        Assert.Equal(6,WholesalePlanning.Minimum(2,20,110,q=>100*q+50));
        Assert.Equal(0,WholesalePlanning.Minimum(2,5,110,q=>100*q+50));
        Assert.Equal(0,WholesalePlanning.Minimum(2,20,100,q=>100*q+50));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(110)]
    [InlineData(120)]
    public void MovementAndActiveWorkshopResume(int percent)
    {
        var d=IntegratedSupplyTests.Prepared();
        var economy=d.Economy!;
        var rules=economy.Workshops! with {Trial=new(170,7000)};
        var speed=economy.Movement!.At(1.1m).At(percent/100m);
        Assert.Equal(percent,speed.Percent);
        Assert.Equal(economy.Movement.NominalSpeeds,speed.NominalSpeeds);
        var s=new GameSession(new(d with {Economy=economy with {Workshops=rules,Movement=speed}}));
        var o=s.Engine.ObserveController(new(5),true);
        var to=d.CapitalDemand!.Terminal;
        long estimate=MovementTiming.PersonalTicks(o,o.Participant.Position,to);
        long start=s.Engine.Tick;
        Move(s,to,5);
        Assert.InRange(s.Engine.Tick-start,estimate,estimate+2);
        var plant=Line(s,5);
        var recipe=d.Recipes.Single(r=>r.Id=="make_box");
        Do(s,new(ActionKind.SetRecipe,Enterprise:plant.Id,RecipeId:recipe.Id),5);
        Import(s,plant.InputId,"plank",5*recipe.Ingredients.Single().Quantity,5);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true),5);
        Until(s,()=>Line(s,5).BatchId>0);
        Assert.Equal(rules.BatchTicks(recipe.FullStaffTicks,0)*100,Line(s,5).WorkRequired);
        var restored=Resume(s);
        Until(s,()=>Line(s,5).CompletedBatches>=5,1000);
        restored.AdvanceTo(s.Engine.Tick);
        Assert.Equal(s.Engine.ComputeStateHash(),restored.Engine.ComputeStateHash());
        Assert.Equal(5*recipe.EnergyPerBatchMinor,Line(s,5).Workshops.Single().ServicePaidMinor);
        Replay(s);
    }

    [Theory]
    [InlineData(100,10000)]
    [InlineData(150,8000)]
    [InlineData(170,7000)]
    public void TwoAutonomousManufacturers(int duration,int wages)
    {
        var d=IntegratedSupplyTests.Prepared();
        var economy=d.Economy!;
        var sector=economy.Industry!;
        var city=sector.City!;
        d=d with
        {
            Economy=economy with
            {
                Workshops=economy.Workshops! with {Trial=duration==100?null:new(duration,wages)},
                Industry=sector with {City=city with {Policy=city.Policy! with {Contracts=ContractAccess.Always}}}
            },
            Elections=d.Elections! with {PauseForBallots=false}
        };
        var s=new GameSession(new(d));
        // Только подготовка оборотных средств и сырья, без выбора рецепта, изготовления или сдачи.
        foreach(var (actor,recipe) in new[]{(4,"assemble_drive"),(8,"make_prochip")})
        {
            Move(s,s.Engine.RetailOf(new(actor))!.MunicipalOffice!.Value,actor);
            for (int i=0;i<10;i++)
            {
                Do(s,new(ActionKind.StartMunicipalShift),actor);
                Idle(s,actor);
            }
            var plant=Line(s,actor);
            var r=d.Recipes.Single(x=>x.Id==recipe);
            foreach(var material in r.Ingredients)
                Import(s,plant.InputId,material.ItemId,2*material.Quantity,actor);
            Assert.Equal(0,Line(s,actor).CompletedBatches);
            Assert.Equal(0,Count(s,plant.OutputId,r.OutputItem));
        }
        s.AdvanceTo((s.Engine.Tick/1000+1)*1000);
        var order=s.Engine.RetailOf(new(4))!.Kit!;
        long start=s.Engine.Tick;
        Assert.Empty(order.Participants);
        var agents=new[]{4,8}.Select(i=>new EntrepreneurController(new(i,"copper",Difficulty:NpcDifficulty.Medium),"V10")).ToArray();
        string?[] pending=new string?[2];
        while (s.Engine.Tick+1<order.Expires && s.Engine.RetailOf(new(4))!.Kit!.Status!="Paid")
        {
            for(int i=0;i<agents.Length;i++)
            {
                var a=agents[i];
                var decision=a.Decide(s.Engine.ObserveController(a.Actor,true),pending[i] is {} id?[s.Engine.Result(id)!]:[]);
                pending[i]=null;
                if (decision.Actions.FirstOrDefault() is not {} action) continue;
                a.CommandSubmitted(pending[i]=s.Send(a.Actor,action));
                agents[i]=EntrepreneurController.Restore(a.Capture());
            }
            s.Step();
            if(s.Engine.RetailOf(new(4))!.Kit!.Status!="Paid")
                Assert.DoesNotContain(s.Engine.Ledger(),p=>p.Reason=="KitPayment");
        }
        var pay=s.Engine.Ledger().Where(p=>p.Reason=="KitPayment").ToArray();
        var commands=s.CommandTape.Where(x=>x.Command.IssuedAtTick>=start).ToArray();
        Write("joint-"+duration,new {start,s.Engine.Tick,order,pay,commands,events=s.Engine.EventsSince(0)
            .Where(x=>x.Tick>=start && (x.Type.StartsWith("Kit",StringComparison.Ordinal) || x.Type.StartsWith("Production",StringComparison.Ordinal)))});
        Assert.True(pay.Sum(p=>p.AmountMinor)==order.Budget,string.Join(" ",commands.Take(24).Select(x=>x.Command.Action.Kind))
            +" "+string.Join(" ",agents.Select(a=>string.Join(",",a.Memory.Production!.Decisions))));
        Assert.Equal(2,pay.Select(p=>p.CreditAccount).Distinct().Count());
        Assert.Equal(2,commands.Count(x=>x.Command.Action.Kind==ActionKind.DeliverKit));
        Assert.Empty(s.Engine.ResearchModifications);
        Replay(s);
    }
}
