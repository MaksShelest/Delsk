using Agents.Algorithmic;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;
using System.Security.Cryptography;
using System.Text.Json;

// Никаких запросов к моделям. Единственное различие после загрузки — выбранный
// вариант из запроса первого участника. Его голос на выборах всегда за себя.
const int fork = 1440, duration = 760;
ParticipantId actor = new(1);
if (args.Length != 2) throw new ArgumentException("Укажите профиль real-v1-8.json и новый каталог.");
var output = args[1];
if (Directory.Exists(output)) throw new IOException("Нужен новый выходной каталог.");
Directory.CreateDirectory(output);
var profile = EconomyProfile.Load(args[0]);
var balance = VNextBalanceReader.Load("config/vnext/balance.b1.json");
if (profile.Id != RealEconomyV18.ProfileId || profile.VNext?.FullBalanceSha256 != balance.Sha256)
    throw new InvalidDataException("Проверьте экономику и баланс");
var map = RunArtifacts.LoadScenario("scenarios/vnext/long-tract-v3.json",profile);
var game = OrdinaryNewGame.Resolve(map,profile,new(5,"Medium",42),vnextBalance:balance.Balance);
var setup = new GameSession(new SimulationEngine(game.Scenario));
setup.UseCompactControllerHistory();
using var dormant = new ModelRuntime(new FixedChoice("Off"),[actor.Value],enabled:false);
AutonomousRun.Configure(setup,game.Scenario,"scenarios/baseline-controllers.json",
    c => c.Actor == actor ? new HybridController(c,dormant,new(ApplyDelayTicks:2,DecisionTtlTicks:15)) : c,
    economics:profile,ordinary:game,algorithmicHuman:true);

string Digest(object value) => Convert.ToHexStringLower(SHA256.HashData(
    JsonSerializer.SerializeToUtf8Bytes(value,SimulationJson.Options)));
object Hashes(GameSession s) => new {s.Engine.Tick,s.Engine.ConfigHash,world=s.Engine.ComputeStateHash(),
    controllers=s.ComputeControllerStateHash(),commands=Digest(s.CommandTape)};
void Write(string id,object row) => File.WriteAllText(Path.Combine(output,$"decision-{id}.json"),
    JsonSerializer.Serialize(row,new JsonSerializerOptions(SimulationJson.Options){WriteIndented=true})+"\n");
void Step(GameSession s,ModelRuntime runtime)
{
    s.Step();
    if (!SpinWait.SpinUntil(()=>runtime.ActiveRequests==0 && runtime.WaitingRequests==0,TimeSpan.FromSeconds(10)))
        throw new TimeoutException("Тестовый адаптер не закончил ответ");
    if (s.Engine.WaitingForBallots)
    {
        var voting = s.Engine.Observe(actor).Elections.Voting!;
        if (voting.Awaiting.Contains(actor))
            s.Send(actor,new(ActionKind.SetVoteChoice,Election:voting.Election,Candidate:voting.RequiredCandidate??actor));
        if (!s.PumpVoting()) throw new InvalidOperationException("Не завершено голосование");
    }
    if (s.Engine.PoliticalMode==ElectionMode.Victory) throw new InvalidOperationException("Выборы завершили эксперимент");
}
while (setup.Engine.Tick < fork) Step(setup,dormant);
setup.Engine.ValidateInvariants();
var startHash = Hashes(setup);
var start = setup.Engine.CapitalOf(actor);
var checkpoint = CheckpointStore.Encode(setup);
var initial = setup.Engine.ObserveController(actor,true);
var position = initial.Enterprises.First();
var recipe = initial.Map.Recipes.Single(r=>r.Id==position.RecipeId);
var product = recipe.OutputItem;
var before = setup.Engine.HistoryCounts;
long Balance(GameSession session)=>session.Engine.Inspect().Accounts.Single(a=>a.Id==initial.Account.Id).BalanceMinor;
var snapshot = setup.ControllerStates.Single(c=>c.Actor==actor);
var baselineState = ReadBaseline(snapshot);
var options = AlgorithmicController.Restore(baselineState).InvestmentOptions(initial,position);
Console.WriteLine($"Ветвление {fork} {position.RecipeId} {initial.Account.AvailableMinor} {string.Join(',',options.Select(v=>v.Id))}");
Write("prefix",new {id="D0",version=1,commit="071953af76c1c8d540c96cfa1a0f0615818d1134",
    map=game.Scenario.Id,game.Scenario.Seed,game.Scenario.EconomyProfileId,game.Scenario.NewGame,
    targets=options.Select(x=>new{x.Id,price=x.Utility}),actor=actor.Value,position.RecipeId,position.CompletedBatches,
    initial.Account,initial.Unemployed,initial.Participant.Busy,capital=start,initial=ReadState(baselineState),
    hashes=startHash,duration,settings=ReadHybrid(snapshot).Settings});
if (options.Length!=3) throw new InvalidOperationException("Для этого сравнения нужны все три варианта");
// Меняем только копии наблюдений. Ни одна имитация не попадает в Core.
var multi = position with {RecipeId="smelt_steel",Enabled=true};
Write("options",new {recipe=multi.RecipeId, ingredients=initial.Map.Recipes.Single(r=>r.Id==multi.RecipeId).Ingredients,
    offered=AlgorithmicController.Restore(baselineState).InvestmentOptions(initial with {Enterprises=[multi]},multi)});
var results = new List<object>();
foreach (var branch in new[]{"Off","Reserve","Equipment","Freight"})
{
    using var runtime=new ModelRuntime(new FixedChoice(branch),[actor.Value],enabled:branch!="Off");
    var s=CheckpointStore.Decode(checkpoint);
    HybridController? hybrid=null;
    var appraisals=new List<AlgorithmicController.ResearchDecision>();
    s.RestoreControllers(c=>
    {
        if (c.Actor!=actor) return AlgorithmicController.Restore(c);
        hybrid=HybridController.Restore(c,runtime);
        hybrid.ResearchObserver=e=> { if (e.Stage is "Appraise" or "Investment" or "ReviewBusiness" or "Recovery" or "Recovered")
            appraisals.Add(e); };
        return hybrid;
    });
    if (!startHash.Equals(Hashes(s))) throw new InvalidDataException("Миры или память разошлись до выбора");
    var traces=new List<object>();
    var choices=new List<object>();
    var amounts=new List<object>();
    var attempts=new List<(string command,long tick,string? linked,string model)>();
    var goals=new SortedDictionary<string,long>(StringComparer.Ordinal);
    var reasons=new SortedDictionary<string,long>(StringComparer.Ordinal);
    long busy=0,travel=0,manual=0;
    var previous=baselineState;
    var records=new List<object>();
    s.StateSampled+=w=>
    {
        var a=w.Participants.Single(p=>p.Id==actor);
        if (a.Busy) busy++;
        if (a.Busy&&a.Destination!=null) travel++;
        if (a.Busy&&s.Engine.HarvestOf(actor)!=null) manual++;
        foreach (var u in w.Enterprises.Where(e=>e.OwnerId==actor).SelectMany(e=>e.Workshops))
            reasons[u.ReasonCode]=reasons.GetValueOrDefault(u.ReasonCode)+1;
    };
    s.ControllerDecided+=t=>
    {
        if (t.Actor!=actor || t.Voting) return;
        var d=t.Decision;
        if (d.Actions.Length>0 || d.ModelTrace!=null)
            records.Add(new{t.Tick,d.Goal,d.Reason,actions=d.Actions.Select(a=>a.Kind.ToString()).ToArray(),
                ids=t.CommandIds,rejections=t.Feedback.Where(f=>f.Status==ResultStatus.Rejected).ToArray()});
        if (d.ModelTrace is {} trace)
        {
            var request=JsonSerializer.Deserialize<ModelRequest>(trace.RequestJson,SimulationJson.Options)!;
            traces.Add(new {t.Tick,trace.DecisionId,trace.ReasonCode,trace.Resolution,trace.Evidence,request.PromptHash,
                offered=request.Options.Select(v=>v.Id),trace.ApplyTick,trace.RequestedTick});
        }
        foreach(var a in d.Actions)
        {
            goals[d.Goal]=goals.GetValueOrDefault(d.Goal)+1;
            if (a.Kind!=ActionKind.BuyVehicle) continue;
            attempts.Add((t.CommandIds.Single(),t.Tick,d.InvestmentId,a.EquipmentTypeId));
            choices.Add(new {t.Tick,d.Goal,d.Reason,d.InvestmentId,a.VehicleId,a.EquipmentTypeId,
                variants=Variants(t,previous),observation=Moment(s,t.Observation,ReadState(ReadBaseline(hybrid!.Capture())) )});
        }
    };
    while (s.Engine.Tick < fork+duration)
    {
        previous=ReadBaseline(hybrid!.Capture());
        Step(s,runtime);
        if ((s.Engine.Tick-fork)%320==0 || s.Engine.Tick==fork+duration)
        {
            var events=s.Engine.EventsSince(before.Events).Where(e=>e.ActorId==actor).ToArray();
            var paid=Sales(events,product);
            var cap=s.Engine.CapitalOf(actor);
            amounts.Add(new {s.Engine.Tick,busy,travel,manual,
                output=events.Where(e=>e.Type=="ProductionCompleted"&&e.ItemId==product).Sum(e=>e.Quantity),
                sold=paid.Sum(e=>e.Quantity),revenue=paid.Sum(e=>e.AmountMinor),cashDelta=Balance(s)-initial.Account.BalanceMinor,
                totalDelta=cap.TotalMinor-start.TotalMinor,capital=cap,hashes=Hashes(s)});
        }
    }
    s.Engine.ValidateInvariants();
    var receipts=s.Engine.InspectFleet()!.Purchases.ToDictionary(p=>p.CommandId);
    var buys=attempts.Select(x=>new{x.command,x.tick,x.linked,x.model,result=s.Engine.Result(x.command),
        receipt=receipts.GetValueOrDefault(x.command)}).ToArray();
    if (branch=="Off")
    {
        var o=s.Engine.ObserveController(actor,true);
        if (!o.Equipment.IsEmpty) Write("progress",ProgressCheck(o,ReadBaseline(hybrid!.Capture())));
    }
    var endHash=Hashes(s);
    var entries=s.Engine.LedgerSince(before.Postings);
    var cash=entries.Where(p=>p.DebitAccount==initial.Account.Id||p.CreditAccount==initial.Account.Id)
        .GroupBy(p=>p.Reason).OrderBy(g=>g.Key).ToDictionary(g=>g.Key,g=>g.Sum(p=>p.CreditAccount==initial.Account.Id?p.AmountMinor:-p.AmountMinor));
    if(cash.Values.Sum()!=Balance(s)-initial.Account.BalanceMinor)
        throw new InvalidDataException("Денежный поток участника не сошёлся");
    Write(branch,new {branch,traces,buys,choices,goals,reasons,cash,amounts,hashes=endHash,records,
        assessments=appraisals.Select(a=>new {a.Tick,a.Stage,a.Goal,a.Reason,a.Actual,a.Required})});
    results.Add(new {branch,hashes=endHash,issued=attempts.Count,purchased=buys.Count(x=>x.receipt!=null)});
    Console.WriteLine($"{branch} {s.Engine.Tick} {s.Engine.ComputeStateHash()}");
}
Write("study",new {fork,duration,ticks=fork+duration*results.Count,results});

static HybridState ReadHybrid(ControllerCheckpoint c)=>JsonSerializer.Deserialize<HybridState>(c.StateJson,SimulationJson.Options)!;
static ControllerCheckpoint ReadBaseline(ControllerCheckpoint c)=>ReadHybrid(c).Baseline;
static AlgorithmState ReadState(ControllerCheckpoint c)=>JsonSerializer.Deserialize<AlgorithmState>(c.StateJson,SimulationJson.Options)!;
static SimulationEvent[] Sales(IEnumerable<SimulationEvent> events,string? item)=>events.Where(e=>
    (item==null||e.ItemId==item)&&e.AmountMinor>0&&e.Type is "ShopRevenue" or "ResidentPurchase" or "MunicipalFood" or
        "CapitalSaleSettled" or "ProvincialOutputPurchased" or "DeliveryReceived").ToArray();

// Теневая проверка одной развилки на независимых копиях. Ни одна команда отсюда не уходит в сессию.
static object[] Variants(ControllerTurn t,ControllerCheckpoint previous)
{
    var state=ReadState(previous);
    var settings=state.Settings;
    var alternatives=new Dictionary<string,ControllerSettings>
    {
        ["same"]=settings,["easy"]=settings with {Difficulty=NpcDifficulty.Easy},
        ["hard"]=settings with {Difficulty=NpcDifficulty.Hard},
        ["min"]=settings with {EquipmentWeight=1,TransportWeight=1},
        ["max"]=settings with {EquipmentWeight=1000,TransportWeight=1000},
        ["noEquipment"]=settings with {EquipmentWeight=0},
        ["noTransport"]=settings with {TransportWeight=0},
        ["noExpansion"]=settings with {ExpansionWeight=0},
        ["noLogistics"]=settings with {LogisticsEnabled=false}
    };
    return alternatives.Select(pair=>
    {
        var profile=new AlgorithmicController(pair.Value,0,[]).Profile;
        var copy=state with {Settings=pair.Value,Profile=profile};
        var c=AlgorithmicController.Restore(previous with {StateJson=JsonSerializer.Serialize(copy,SimulationJson.Options)});
        var d=c.Decide(t.Observation,t.Feedback);
        return (object)new {variant=pair.Key,d.Goal,action=d.Actions.FirstOrDefault()?.Kind.ToString()};
    }).ToArray();
}
static object Moment(GameSession s,ControllerObservation o,AlgorithmState state)
{
    var e=o.Enterprises.First();
    var recipe=o.Map.Recipes.Single(r=>r.Id==e.RecipeId);
    var item=recipe.OutputItem;
    var product=o.Map.Items.Single(i=>i.Id==item);
    var finished=o.Inventories.Single(i=>i.Id==e.OutputId);
    var raw=recipe.Ingredients.Single();
    long inputBase=raw.Quantity*o.Map.Items.Single(i=>i.Id==raw.ItemId).BasePriceMinor;
    long wage=o.EmploymentGroups.Single(g=>g.Id.Value==e.Id.Value).WageMinor;
    var rules=o.Economics!.Workshops!;
    long payroll=WorkshopRules.Payroll(rules,wage,recipe.RequiredStaff*recipe.FullStaffTicks);
    var orders=o.CapitalOffers.Where(a=>a.ItemId==item&&a.RemainingQuantity>0).ToArray();
    long price=Math.Min(product.BasePriceMinor,orders.Select(a=>a.UnitPriceMinor).DefaultIfEmpty().Max());
    var free=finished.Stock.Where(x=>x.ItemId==item).Sum(x=>x.Quantity-x.Reserved);
    long proxy=Math.Max(0,e.CompletedBatches*recipe.OutputQuantity-free);
    var paid=Sales(s.Engine.EventsSince(0).Where(x=>x.ActorId==o.Participant.Id),item);
    var income=paid.Sum(x=>x.AmountMinor);
    long margin=price*proxy/Math.Max(1,e.CompletedBatches)-payroll-recipe.EnergyPerBatchMinor;
    long tax=s.Engine.Ledger().Where(x=>x.DebitAccount==o.Account.Id&&x.Reason=="SalesTax").Sum(x=>x.AmountMinor);
    long otherGross=Sales(s.Engine.EventsSince(0).Where(x=>x.ActorId==o.Participant.Id),null)
        .Where(x=>x.ItemId!=item).Sum(x=>x.AmountMinor);
    return new {o.Account.AvailableMinor,o.Unemployed,e.RecipeId,e.CompletedBatches,e.ReasonCode,
        recipe.OutputQuantity,free,proxy,paidUnits=paid.Sum(x=>x.Quantity),income,otherGross,tax,price,
        demand=orders.Sum(x=>x.RemainingQuantity),payroll,wage,inputBase,recipe.EnergyPerBatchMinor,margin,
        realizedBeforeRawAndTransport=(income-tax)/Math.Max(1,e.CompletedBatches)-payroll-recipe.EnergyPerBatchMinor,
        state.Business,state.Review};
}

// Идентичные истощённые входы. Изменяем лишь счётчик завершений добывающей машины.
static object[] ProgressCheck(ControllerObservation o,ControllerCheckpoint copy)
{
    var e=o.Enterprises.First() with {ReasonCode="NoInputs", BatchId=0};
    var prior=ReadState(copy);
    var review=new BusinessReview(Tick:o.Tick-40,Since:o.Tick-280,Progress:e.CompletedBatches,
        Milestone:$"{o.ProvincialProgram?.NextStep}/{o.Buildings.Length}/{o.Development?.Projects.Length}/{e.Staff}/{o.Economics?.Handcart!=null}/{o.OwnLogistics.Length}",
        Goal:"Extraction",LastProgress:o.Tick-360);
    var state=prior with {Review=review,Plan=[],PendingCommandId=null,NextStep=0,SuspendedPlan=[],SuspendedNextStep=0};
    var saved=copy with {StateJson=JsonSerializer.Serialize(state,SimulationJson.Options),PendingCommandIds=[]};
    return new[]{0,1}.Select(completed=>
    {
        var c=AlgorithmicController.Restore(saved);
        var probe=o with {Participant=o.Participant with {Busy=true},Enterprises=[e],
            Inventories=[..o.Inventories.Select(i=>i.Id==e.InputId?i with {Stock=[],OccupiedVolume=0}:i)],
            Equipment=[o.Equipment.First() with {CompletedCycles=completed}]};
        List<string> stages=[];
        c.ResearchObserver=a=>stages.Add(a.Stage);
        c.Decide(probe,[]);
        var next=ReadState(c.Capture()).Review!;
        return (object)new {probe.Tick,e.CompletedBatches,e.ReasonCode,completed,stages,next.LastProgress,next.Progress};
    }).ToArray();
}

sealed class FixedChoice(string desired): ILocalModelAdapter
{
    public Task<ModelReply> CompleteAsync(ModelRequest r,CancellationToken cancel)
    {
        cancel.ThrowIfCancellationRequested();
        if (!r.Options.Any(x=>x.Id==desired)) return Task.FromResult(new ModelReply(null,"ModelUnavailable"));
        return Task.FromResult(new ModelReply(JsonSerializer.Serialize(new ModelIntent(
            r.DecisionId,r.ActorId,r.ObservationVersion,r.SessionEpoch,desired,"audit"),SimulationJson.Options)));
    }
}
