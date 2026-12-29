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
    [InlineData("sputnik20")]
    [InlineData("muravey70")]
    [InlineData("eger70")]
    [InlineData("vector200")]
    [InlineData("trakt_d1")]
    public void NominalFleetSpeedAndBillingSurviveMovementTrial(string model)
    {
        // Контролируемая прямая без очереди. Время подготовки и покупки исключено.
        var d=I1Fixture.Definition(3);
        var road=d.Economy!.Roads!;
        var start=new Cell(6,1);
        var target=new Cell(126,1);
        int actor=model=="trakt_d1"?1:2;
        long previous=long.MaxValue;
        long? charge=null;
        foreach (int percent in new[]{100,110,120})
        {
            var rules=MovementRules.Real.At(percent/100m);
            var e=d.Economy with {Movement=rules,Roads=road with
                {Stages=[..road.Stages.Select(r=>r with {Speed=new[]{30,45,60}[r.Level-1]})]}};
            var s=new GameSession(new(d with {Economy=e}));
            var car=I1Fixture.Car(s,model,actor,new Cell(5,1));
            // Выравнивание на полосе и разворот входят в собственный пробег.
            I1Fixture.Move(s,start,actor);
            var observation=s.Engine.ObserveController(new(actor),true);
            long before=BillingE3Tests.TotalUnits(s,actor);
            long eta=MovementTiming.PersonalTicks(observation,start,target);
            I1Fixture.Step(s,new(ActionKind.MoveTo,Target:target),actor);
            long begin=s.Engine.Tick;
            s.Engine.Step();
            var copy=SimulationEngine.FromCheckpointJson(s.Engine.CreateCheckpointJson());
            while(s.Engine.Observe(new(actor)).Participant.Busy && s.Engine.Tick-begin<=300)
            { s.Engine.Step(); copy.Step(); }
            long actual=s.Engine.Tick-begin;
            long fees=BillingE3Tests.TotalUnits(s,actor)-before;
            var speed=observation.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==car.Id).Model.Speed;
            long distance=s.Engine.EventsSince(0).Where(x=>x.Tick>begin && x.Type=="BillingDistance" && x.EntityId==car.Id).Sum(x=>x.Quantity);
            Write("drive-"+model+"-"+percent,new {speed,eta,actual,fees,distance});
            Assert.Equal(120L*800,distance);
            Assert.Equal(120L*(model is "trakt_d1" or "vector200"?2:1)*SimulationEngine.RoadAccrualScale,fees);
            Assert.Equal(target,s.Engine.Observe(new(actor)).Participant.Position);
            Assert.Equal(s.Engine.ComputeStateHash(),copy.ComputeStateHash());
            Assert.Equal(eta,actual);
            Assert.True(actual<previous);
            if (charge.HasValue) Assert.Equal(charge.Value,fees);
            charge=fees;
            previous=actual;
        }
    }

    [Fact]
    public void KitIntentIsPublicAndSurvivesOnlyWhileParticipating()
    {
        var s=new GameSession(new(IntegratedSupplyTests.Prepared()));
        var order=PlayerDesk.Read(s.Engine,new(4)).Retail!.Kit!;
        var enter=PlayerDesk.JoinKit(order.Id);
        Do(s,enter with {ItemId="bread"},4,false);
        Do(s,enter with {ItemId="drive"},4);
        var person=PlayerDesk.Read(s.Engine,new(8)).Retail!.Kit!;
        var business=s.Engine.ObserveController(new(8),true).Retail!.Kit!;
        Assert.Equal(new KitIntent(4,"drive"),Assert.Single(person.Intentions));
        Assert.Equal(person.Intentions.ToArray(),business.Intentions.ToArray());
        Assert.All(person.Delivered,d=>Assert.Equal(0,d.Quantity));
        var loaded=Resume(s);
        Assert.Equal(person.Intentions.ToArray(),PlayerDesk.Read(loaded.Engine,new(8)).Retail!.Kit!.Intentions.ToArray());
        Do(s,PlayerDesk.JoinKit(order.Id,true),4);
        Assert.True(PlayerDesk.Read(s.Engine,new(8)).Retail!.Kit!.Intentions.IsDefaultOrEmpty);
        Replay(s);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DistributionPlannerCanReturnWithPaidInputs(bool legacy)
    {
        var d=IntegratedSupplyTests.Prepared();
        if (legacy) d=d with {Economy=d.Economy! with {NonBlockingTraffic=false}};
        var s=new GameSession(new(d with {Elections=d.Elections! with {PauseForBallots=false}}));
        Produce(s,9,"flour",3,"bake_bread");
        Produce(s,7,"grain",8,"mill_flour");
        var factory=Line(s,9);
        var mill=Line(s,7);
        Move(s,Inventory(s,mill.OutputId).Position,7);
        Do(s,new(ActionKind.Transfer,Source:mill.OutputId,Destination:Carrier(s,7),ItemId:"flour",Quantity:8),7);
        Idle(s,7);
        Put(s,Shop(s,7).InputId,"flour",8,7);
        Move(s,new(103,6),7);
        Import(s,factory.InputId,"flour",8,9);
        Do(s,Sale(Shop(s,7),"flour",392),7);
        Do(s,Buy(Shop(s,7),8,"flour",392),9);
        Do(s,Sale(Shop(s,9),"bread",600),9);
        var truck=s.Engine.FleetOf(new(9))!.Vehicles.First(x=>x.Model.Id=="sputnik20").Vehicle;
        Do(s,new(ActionKind.AssignVehicle,Enterprise:factory.Id,VehicleId:truck.Id),9);
        var job=s.Engine.ObserveController(new(9),true).OwnLogistics.Single(x=>x.VehicleId==truck.Id);
        var crew=s.Engine.Inspect().EmploymentGroups.Single(x=>x.Id==job.GroupId);
        Do(s,new(ActionKind.SetWage,Group:job.GroupId,WageMinor:crew.WageMinor),9);
        Do(s,new(ActionKind.SetProductionEnabled,Enterprise:factory.Id,Enabled:true),9);
        var settings=new ControllerSettings(9,"grain",Difficulty:NpcDifficulty.Medium);
        var agent=new EntrepreneurController(settings,"V10");
        GameAction? planned=null;
        long start=s.Engine.Tick;
        // Архивный сценарий опрашивал на последнем тике пятёрки. Маршрут подготовки в
        // новом режиме сдвигает фазу на тик. При t515 задержка сырья дороже второго
        // рейса, к t519 картина меняется, в t520 истекает заявка покупателя.
        if (!legacy)
            while ((s.Engine.Tick+1)%settings.DecisionIntervalTicks!=0) s.Step();
        bool declinedPair=false;
        while (planned==null && s.Engine.Tick<start+220)
        {
            var b=new Business(s.Engine.ObserveController(agent.Actor,true),settings,agent.Memory);
            var options=new Options(b,null);
            Circuit.Review(b,options);
            var selected=options.Select(0).Item1;
            if (selected.Details.Constraint=="Backhaul") planned=Assert.Single(selected.Steps);
            else
            {
                if (selected.Details.Constraint=="Shelf") declinedPair=true;
                s.AdvanceTo(s.Engine.Tick+settings.DecisionIntervalTicks);
            }
        }
        Assert.True(declinedPair);
        Assert.NotNull(planned);
        var action=planned;
        Do(s,action,9);
        Move(s,new(99,6),9);
        s.AdvanceTo(s.Engine.Tick+160);
        var route=s.Engine.EventsSince(0).Where(e=>e.Type.StartsWith("Route",StringComparison.Ordinal)).ToArray();
        Write(legacy?"distribution-legacy":"distribution",new {s.Engine.Tick,start,action,route,run=s.Engine.RetailOf(agent.Actor)!.Routes});
        Assert.Contains(route,e=>e.Type=="RouteUnloaded" && e.ItemId=="bread");
        Assert.Contains(route,e=>e.Type=="RouteUnloaded" && e.ItemId=="flour");
        Assert.Contains(route,e=>e.Type=="RouteCompleted");
        Replay(s);
    }

    [Fact]
    public void TwoAutonomousManufacturers() => JointProduction(100,10000,2);

    internal static void JointProduction(int duration,int wages,int preparedBatches)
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
                Import(s,plant.InputId,material.ItemId,preparedBatches*material.Quantity,actor);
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
        // Для пробы с неполным запасом фиксируем также закрытие по сроку.
        if (preparedBatches==1 && s.Engine.Tick+1==order.Expires) s.Step();
        var pay=s.Engine.Ledger().Where(p=>p.Reason=="KitPayment").ToArray();
        var commands=s.CommandTape.Where(x=>x.Command.IssuedAtTick>=start).ToArray();
        // Даже подготовительные покупки оплачены. Оставляем их в смете обеих фирм.
        var accounts=s.Engine.Inspect().Participants.Where(x=>x.Id.Value is 4 or 8).Select(x=>new
        {
            actor=x.Id.Value,x.AccountId,initial=d.Participants.Single(p=>p.Id==x.Id.Value).CashMinor,
            final=s.Engine.ObserveController(x.Id,true).Account.BalanceMinor,
            flows=s.Engine.Ledger().Where(e=>e.DebitAccount==x.AccountId || e.CreditAccount==x.AccountId)
                .GroupBy(e=>new {preparation=e.Tick<=start,e.Reason})
                .Select(g=>new {g.Key.preparation,g.Key.Reason,delta=g.Sum(e=>e.CreditAccount==x.AccountId?e.AmountMinor:-e.AmountMinor)}).ToArray()
        }).ToArray();
        Assert.All(accounts,a=>Assert.Equal(a.final,a.initial+a.flows.Sum(x=>x.delta)));
        Write((preparedBatches==1?"partial-":"joint-")+duration,new {start,s.Engine.Tick,order,pay,accounts,commands,
            decisions=agents.Select(a=>a.Memory.Production!.Decisions),events=s.Engine.EventsSince(0)
            .Where(x=>x.Tick>=start && (x.Type.StartsWith("Kit",StringComparison.Ordinal) || x.Type.StartsWith("Production",StringComparison.Ordinal)))});
        Assert.Empty(s.Engine.ResearchModifications);
        if (preparedBatches==1)
        {
            var events=s.Engine.EventsSince(0).Where(e=>e.EntityId==order.Id).ToArray();
            Assert.Contains(events,e=>e.Type=="KitAccepted");
            if (pay.Length==0)
            {
                Assert.Equal(order.Expires,s.Engine.Tick);
                Assert.Contains(events,e=>e.Type=="KitExpired");
                Assert.DoesNotContain(events,e=>e.Type=="KitCompleted");
                Replay(s,nameof(IndustrialBoundaryTests.OneBatchStartPaysOnlyForACompleteKit));
                return;
            }
            Assert.Contains(events,e=>e.Type=="KitCompleted");
        }
        Assert.True(pay.Sum(p=>p.AmountMinor)==order.Budget,string.Join(" ",commands.Take(24).Select(x=>x.Command.Action.Kind))
            +" "+string.Join(" ",agents.Select(a=>string.Join(",",a.Memory.Production!.Decisions))));
        Assert.Equal(2,pay.Select(p=>p.CreditAccount).Distinct().Count());
        Assert.Equal(2,commands.Count(x=>x.Command.Action.Kind==ActionKind.DeliverKit));
        Replay(s,preparedBatches==1?nameof(IndustrialBoundaryTests.OneBatchStartPaysOnlyForACompleteKit):nameof(TwoAutonomousManufacturers));
    }
}

// Отдельный раздел CI для подвижных препятствий и неполного снабжения.
public sealed class IndustrialBoundaryTests
{
    [Theory]
    [InlineData(42,100)]
    [InlineData(42,110)]
    [InlineData(42,120)]
    [InlineData(89,120)]
    public void RealMovementTrialResolvesOccupiedIntersectionAndResumes(ulong seed,int percent)
    {
        var d = I2Fixture.Definition(offroad:true);
        var roads=d.Economy!.Roads!;
        TrafficRecoveryTests.ExerciseIntersection(d with
        {
            Economy=d.Economy with
            {
                Movement=MovementRules.Real.At(percent/100m),
                Roads=roads with {Stages=[..roads.Stages.Select(r=>r with {Speed=new[]{30,45,60}[r.Level-1]})]}
            }
        },seed);
    }

    [Fact]
    public void OneBatchStartPaysOnlyForACompleteKit() => ProductionPlannerTests.JointProduction(100,10000,1);
}

// Удлинённые производственные циклы используют ту же проверку выпуска и полной оплаты.
public sealed class DelayedManufacturingTests
{
    [Fact]
    public void TwoAutonomousManufacturers() => ProductionPlannerTests.JointProduction(150,8000,2);
}

public sealed class SlowManufacturingTests
{
    [Fact]
    public void TwoAutonomousManufacturers() => ProductionPlannerTests.JointProduction(170,7000,2);
}
