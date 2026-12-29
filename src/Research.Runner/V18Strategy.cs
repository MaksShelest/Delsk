using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agents.Algorithmic;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;

internal sealed record StrategyBinding(string Role,string Profile,OpenAiSettings Api,int ContextBytes,
    int TimeoutMilliseconds,int Parallelism);
internal sealed record StrategySettings(string Version,string Timing,string OnError,int IntervalTicks,int TtlTicks,
    Dictionary<long,StrategyBinding> Actors);

// Один запрос на участника, один клиент на профиль. Поток мира единственный,
// кто читает наблюдения и применяет выбор. Фоновые задачи видят только ModelRequest.
internal sealed class V18Strategy
{
    private sealed record Work(ModelRequest Request,Task<ModelReply> Response);
    private sealed class Seat(EntrepreneurController controller,StrategyBinding binding,OpenAiAdapter provider,SemaphoreSlim gate)
    {
        internal readonly EntrepreneurController Controller=controller;
        internal readonly StrategyBinding Binding=binding;
        internal readonly OpenAiAdapter Provider=provider;
        internal readonly SemaphoreSlim Gate=gate;
        internal long Id=>Controller.Actor.Value;
        internal Work? Pending;
        internal ModelRequest? Reviewing;
        internal string? Selected,Command,LastError,Reported;
        internal int Sent,Success,Errors,Applied,Chosen,Changed,Rejected,Fallback,Skipped;
        internal readonly Dictionary<string,int> Reasons=[];
        internal long Latency,Tokens;
        internal int Active;
        internal object Metrics()=>new { ActorId=Id,Binding.Role,Binding.Profile,Binding.Api.Model,Reported,
            Sent,Success,Errors,Applied,Chosen,Changed,Rejected,Fallback,Skipped,LastError,Latency,Tokens,Reasons };
    }
    private readonly List<Seat> seats=[];
    private readonly GameSession game;
    private readonly StrategySettings settings;
    private readonly CancellationTokenSource stop=new();
    private readonly StreamWriter? log;
    private readonly string directory;
    private bool closed;
    private long Tick=>game.Engine.Tick;
    private static string Json(object value)=>JsonSerializer.Serialize(value,SimulationJson.Options);
    private static string Digest(string value)=>Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(value)));
    private static bool Sensitive(string? value)=>value!=null &&
        System.Text.RegularExpressions.Regex.IsMatch(value,
            @"(?i)authorization|bearer\s+|api[-_ ]?key|password|secret|\bsk-[a-zA-Z0-9_-]{12,}|://[^/\s]+@");
    internal string Timing=>"V18-"+settings.Timing+"-1";
    private static string Generation(Seat seat) => seat.Controller.Memory.Portfolio switch
    {
        {CapacityReview:true} => "V20",
        {StockReview:true} => "V19",
        _ => "V18"
    };
    private string Policy => seats.Select(Generation).Distinct().Order(StringComparer.Ordinal).ToArray() switch
    {
        ["V20"] => EntrepreneurController.CapacityKind,
        ["V19"] => EntrepreneurController.StockKind,
        ["V18"] => EntrepreneurController.DevelopmentKind,
        var mixed => "mixed-"+string.Join("-",mixed).ToLowerInvariant()
    };
    internal object Metadata=>new {Provider="openai",Policy,
        PromptVersion=settings.Version,Configuration=settings,ModelDigest=(string?)null};
    internal object Decisions=>new { Requests=seats.Sum(s=>s.Sent),Resolved=seats.Sum(s=>s.Success+s.Errors),
        ValidIntents=seats.Sum(s=>s.Success),RevalidatedSelections=seats.Sum(s=>s.Chosen),
        AppliedDecisions=seats.Sum(s=>s.Applied),Fallbacks=seats.Sum(s=>s.Fallback),
        FallbackReasons=seats.SelectMany(s=>s.Reasons).GroupBy(p=>p.Key).ToDictionary(g=>g.Key,g=>g.Sum(p=>p.Value)) };
    internal object Status=>new {settings.Timing,Active=seats.Sum(s=>Volatile.Read(ref s.Active)),
        Waiting=seats.Count(s=>s.Pending is {Response.IsCompleted:false} && s.Active==0),
        Ready=seats.Count(s=>s.Pending?.Response.IsCompleted==true),Capacity=seats.Count,
        Evidence=seats.Sum(s=>s.Applied)==0?"NoAppliedModelDecision":
            seats.Any(s=>s.Fallback>0 || s.Applied==0 || s.Applied<s.Sent)?"Partial":"Applied",
        Actors=seats.Select(s=>s.Metrics()).ToArray()};

    internal V18Strategy(GameSession session,StrategySettings cfg,Dictionary<string,string> options,bool restoring)
    {
        game=session;
        settings=cfg;
        if (cfg is not {Version:"v18-choice-1",Timing:"strict" or "async",OnError:"stop" or "continue",
            IntervalTicks:>=1 and <=100000,TtlTicks:>=1 and <=100000,Actors.Count:>=1 and <=11} ||
            options.ContainsKey("--model-study") || options.GetValueOrDefault("--model-wait")=="true" ||
            options.GetValueOrDefault("--model-mode")!="openai")
            throw new ArgumentException("Неверный протокол исследования V18");
        var identity=Digest(Json(settings with {Actors=cfg.Actors.OrderBy(pair=>pair.Key).ToDictionary()}));
        var providers=new Dictionary<OpenAiSettings,OpenAiAdapter>();
        var gates=new Dictionary<int,(int Slots,SemaphoreSlim Gate)>();
        session.VisitControllers(c=>
        {
            if (!settings.Actors.TryGetValue(c.Actor.Value,out var binding))
            {
                if (c is EntrepreneurController {Clock:not null}) throw new ArgumentException("Пропущен участник исследования");
                return;
            }
            if (c is not EntrepreneurController {Memory.Portfolio.Development:true} e ||
                (restoring ? e.Clock?.Configuration!=identity : e.Clock!=null))
                throw new ArgumentException("Состав V18/V19/V20 или профиль не совпадает с сохранением");
            if (binding is not {Role:"strategy" or "consultant",Profile.Length:>0 and <=64,
                    Api:{ Lifecycle:null, Model.Length:>0 },ContextBytes:>=1024 and <=65536,TimeoutMilliseconds:>=100 and <=120000,
                    Parallelism:>=1 and <=8} || binding.Profile.Any(char.IsControl) ||
                cfg.Timing=="async" && binding.Role!="consultant" || Sensitive(binding.Api.Model) ||
                Sensitive(binding.Profile))
                throw new ArgumentException("Неверная привязка модели V18");
            if (!providers.TryGetValue(binding.Api,out var provider))
                providers[binding.Api]=provider=new(binding.Api,trackUse:true);
            int port=new Uri(binding.Api.Endpoint).Port;
            if (!gates.TryGetValue(port,out var gate))
                gates[port]=gate=(binding.Parallelism,new(binding.Parallelism));
            if (gate.Slots!=binding.Parallelism) throw new ArgumentException("Один порт требует общего лимита запросов");
            e.Clock??=new(identity);
            seats.Add(new(e,binding,provider,gate.Gate));
        });
        if (seats.Count!=cfg.Actors.Count) throw new ArgumentException("Назначение за пределами состава V18/V19/V20");
        directory=options.GetValueOrDefault("--output","artifacts/cycle");
        if (options.ContainsKey("--validate-only")) return;
        Directory.CreateDirectory(directory);
        log=new(Path.Combine(directory,"strategy.jsonl"),false,new UTF8Encoding(false)) {AutoFlush=true};
        game.ControllerDecided+=Submitted;
        foreach (var s in seats)
        {
            if (s.Controller.Clock!.WaitingSince is not {} tick) continue;
            s.Controller.Clock=s.Controller.Clock with {WaitingSince=null};
            CountFallback(s,"RestoredWithoutPending");
            Write(s,"RestoredWithoutPending",new {Requested=tick});
        }
    }

    internal DecisionJournal? Journal {get;set;}
    private void Write(Seat s,string status,object details)
    {
        if(log==null)return;
        var row=new { Tick,ActorId=s.Id,s.Binding.Role,s.Binding.Profile,s.Binding.Api.Model,settings.Timing,Status=status,Details=details };
        log.WriteLine(Json(row));
        Journal?.Strategy(Tick,s.Id,status,s.Binding.Api.Model,row);
    }

    private static string Key(StrategicOption o)=>Digest(Json(new {o.Plan.Key,o.Plan.Steps,o.Plan.Details.Cost,
        o.Plan.Details.Need,o.Plan.Details.Available,o.Plan.Details.Constraint}));
    private static object Terms(Intent plan,Business b)
    {
        var a=plan.Steps.FirstOrDefault(x=>x.Wholesale!=null || x.ContractId>0 || x.MaximumPriceMinor>0)??plan.Steps[^1];
        var order=a.ContractId>0 ? b.O.Retail?.Wholesale.FirstOrDefault(w=>w.Order.Id==a.ContractId)?.Order : null;
        return new {Action=a.Kind,a.Quantity,a.UnitPriceMinor,a.MaximumPriceMinor,a.Wholesale,
            Quote=order==null?null:new {order.Id,order.Seller,order.Price,order.Minimum,order.Remaining,order.End}};
    }
    private ModelRequest? Request(Seat s,Business b,StrategicOption[] menu)
    {
        var options=menu.Select((o,i)=>new PolicyOption("p"+i,o.Plan.Goal,o.Plan.Details.Constraint,o.Score,
            [..o.Plan.Steps],Key(o))).ToImmutableArray();
        var clock=s.Controller.Clock!;
        var signature=Digest(Json(options.Select(o=>o.RelevantVersion)));
        if (clock.Previous==signature) { s.Skipped++;return null; }
        string id=$"v18-{s.Id}-{Tick}-{game.SessionEpoch}";
        var context=new
        {
            DecisionId=id,ActorId=s.Id,ObservationVersion=Tick,game.SessionEpoch,s.Binding.Role,
            b.Cash,b.Reserve,b.O.Population,b.Memory.Strategy,
            Lines=b.Lines.Take(5).Select(l=>new {l.Id,l.Product,l.Held,l.Buyers,l.Paid,l.Blocker,l.Margin,
                Market=b.Forecast==null?null:new {b.Outlook(l.Product).Competitors,b.Outlook(l.Product).Confidence}}),
            Demand=b.O.Retail?.Demand.Where(n=>n.Funded>0 && b.Lines.Any(l=>l.Product==n.Item)).Take(5)
                .Select(n=>new {n.Buyer,n.Item,n.Ceiling,n.Funded}),
            Options=menu.Select((o,i)=>new {Id=options[i].Id,o.Plan.Goal,o.Plan.Details.Item,o.Plan.Details.Plant,
                o.Plan.Details.Constraint,o.Plan.Details.Cost,o.Plan.Details.Benefit,o.Plan.Details.Duration,
                o.Plan.Details.RiskPercent,o.Plan.Details.Need,o.Plan.Details.Available,Terms=Terms(o.Plan,b),
                Project=o.Plan.Project is {} p?new {p.Forecast,p.Horizon,p.Cost,p.Model}:null})
        };
        const string instruction="Choose one business strategy for sustainable profit. Money in minor units. "+
            "Benefit and cost are estimates. p0 is V18's choice. Do not output steps or private reasoning. "+
            "Return only JSON with exactly decisionId, actorId, observationVersion, sessionEpoch (copy these), "+
            "optionId (one listed id), reasonSummary (brief economic justification, max 256 chars).\n";
        // Строка V18 и формат выбора остаются побайтово прежними.
        string prompt=instruction.Replace("V18",Generation(s),StringComparison.Ordinal)+Json(context);
        s.Controller.Clock=clock with {Previous=signature,Next=Tick+settings.IntervalTicks,WaitingSince=Tick};
        return new(id,s.Id,Tick,game.SessionEpoch,Tick,Tick,Tick+settings.TtlTicks,game.SessionId,
            menu[0].Plan.Goal,options,prompt,Digest(prompt));
    }

    private async Task<ModelReply> Send(Seat seat,ModelRequest request)
    {
        if (Encoding.UTF8.GetByteCount(request.Prompt)>seat.Binding.ContextBytes) return new(null,"ContextLimit");
        var watch=Stopwatch.StartNew();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop.Token);
        limit.CancelAfter(seat.Binding.TimeoutMilliseconds);
        var token=limit.Token;
        try
        {
            await seat.Gate.WaitAsync(token);
            try
            {
                using var slot=Environment.GetEnvironmentVariable("DELSK_SLOTS")==null?null:
                    await ExecutorSlot.Acquire(request,null,seat.Binding.Api,token,seat.Binding.Parallelism);
                if (slot!=null && new Uri(slot.Endpoint).Port!=new Uri(seat.Binding.Api.Endpoint).Port)
                    return new(null,"ProfileMismatch");
                long queued=watch.ElapsedMilliseconds;
                Interlocked.Exchange(ref seat.Active,1);
                var result=await seat.Provider.CompleteAsync(request,token);
                if (slot!=null) await slot.Complete(result.Outcome,token);
                return token.IsCancellationRequested ? new(null,"Timeout",watch.ElapsedMilliseconds) : result with {QueueMilliseconds=queued};
            }
            finally { Interlocked.Exchange(ref seat.Active,0); seat.Gate.Release(); }
        }
        catch (OperationCanceledException) { return new(null,stop.IsCancellationRequested?"Cancelled":"Timeout",watch.ElapsedMilliseconds); }
        catch (Exception ex) when (ex is IOException or System.Net.Sockets.SocketException)
        { return new(null,"ExecutorUnavailable",watch.ElapsedMilliseconds); }
    }

    internal async Task BeforeStep(Action heartbeat)
    {
        foreach (var s in seats)
        {
            RecordResult(s);
            if (s.Reviewing==null) s.Controller.SelectStrategy=null;
            if (s.Pending is {} prior && prior.Response.IsCompleted)
                Resolve(s);
        }
        var due=seats.Where(s=>s.Reviewing==null && s.Pending==null && Tick>=s.Controller.Clock!.Next &&
            s.Controller.CanReview(Tick)).ToArray();
        if (due.Length==0) return;
        // Пробное решение строится на копии памяти. Все наблюдения заморожены
        // до первой отправки, повторная проверка выполняется уже на живом V18.
        var views=game.Engine.ObserveControllers(due.Select(s=>(s.Controller.Actor,true)));
        var batch=new List<(Seat Seat,ModelRequest Request)>();
        for (int i=0;i<due.Length;i++)
        {
            var s=due[i];
            var view=views[i];
            if (view.Participant.Busy) continue;
            var sales=game.Engine.SalesAtBarrier(s.Controller.Actor);
            if (!sales.IsDefaultOrEmpty && view.Economics is {} economic)
                view=view with {Economics=economic with {Receipts=sales}};
            var saved=s.Controller.Capture();
            var copy=EntrepreneurController.Restore(saved);
            copy.SelectStrategy=(b,menu)=>
            {
                if (Request(s,b,menu) is {} request) batch.Add((s,request));
                return 0;
            };
            copy.Decide(view,[..saved.PendingCommandIds.Select(game.Engine.Result).OfType<CommandResult>()]);
        }
        foreach (var (s,r) in batch)
        {
            Write(s,"Requested",new {r.DecisionId,r.Prompt,r.PromptHash,r.ExpiresTick,Baseline=r.Options[0].Goal});
            s.Sent++;
            s.Pending=new(r,Send(s,r));
        }
        if (settings.Timing!="strict" || batch.Count==0) return;
        var all=Task.WhenAll(batch.Select(x=>x.Seat.Pending!.Response));
        while (!all.IsCompleted)
        {
            if (await Task.WhenAny(all,Task.Delay(300))!=all) heartbeat();
        }
        await all;
        foreach (var (s,_) in batch) Resolve(s);
    }

    private void Resolve(Seat s)
    {
        var (r,task)=s.Pending!;
        s.Pending=null;
        var reply=task.IsCompletedSuccessfully?task.Result:new ModelReply(null,"Expired");
        s.Latency=reply.LatencyMilliseconds;
        s.Tokens+=reply.CompletionTokens??0;
        s.Reported=Sensitive(reply.ReportedModel)?null:reply.ReportedModel;
        string reason=reply.Outcome;
        ModelIntent? choice=null;
        if (Tick>r.ExpiresTick) reason="Expired";
        else if (reason=="Completed" && StrictIntentParser.TryParse(reply.Text,r,out choice,out reason) &&
            string.IsNullOrWhiteSpace(choice!.ReasonSummary)) reason="MissingReason";
        if (Sensitive(choice?.ReasonSummary)) { choice=null;reason="UnsafeExplanation"; }
        Write(s,"Response",new {r.DecisionId,reason,choice,ReportedModel=s.Reported,reply.LatencyMilliseconds,
            reply.PromptTokens,reply.CompletionTokens,reply.QueueMilliseconds,reply.ServerTiming});
        if (choice==null || reason!="Accepted")
        {
            s.Errors++;
            s.LastError=reason;
            // После сбоя допустима повторная попытка по интервалу даже без изменения рынка.
            s.Controller.Clock=s.Controller.Clock! with {WaitingSince=null,Previous=""};
            if (settings.OnError=="stop" && reason!="Expired") throw new ModelStudyFailure("model-unavailable",reason,"V18: "+reason);
            Fallback(s,r,reason);
            return;
        }
        s.Success++;
        var pick=r.Options.Single(o=>o.Id==choice!.OptionId);
        s.Reviewing=r;
        s.Controller.SelectStrategy=(b,menu)=>
        {
            int index=Array.FindIndex(menu,x=>Key(x)==pick.RelevantVersion);
            if (index<0 || settings.Timing=="strict" && Key(menu[0])!=r.Options[0].RelevantVersion)
            { Fallback(s,r,"ChangedConditions");return 0; }
            var proposed=menu[index].Plan.Details;
            var baseline=menu[0].Plan.Details;
            if (s.Binding.Role=="consultant" && index>0 && menu[index].Score<menu[0].Score &&
                (proposed.Benefit-proposed.Cost<=baseline.Benefit-baseline.Cost ||
                 proposed.Cost>b.Cash-b.Reserve || proposed.RiskPercent>baseline.RiskPercent))
            { Fallback(s,r,Generation(s)+"PrefersHigherUtility");return 0; }
            s.Controller.Clock=s.Controller.Clock! with {WaitingSince=null};
            s.Chosen++;
            s.Selected=r.DecisionId;
            s.Reviewing=null;
            if (index>0) s.Changed++;
            Write(s,"Selected",new {r.DecisionId,pick.Id,pick.Goal,Baseline=menu[0].Plan.Goal,Changed=index>0});
            return index;
        };
    }

    private static void CountFallback(Seat s,string reason)
    {
        s.Fallback++;
        s.Reasons[reason]=s.Reasons.GetValueOrDefault(reason)+1;
    }
    private void Fallback(Seat s,ModelRequest r,string reason)
    {
        CountFallback(s,reason);
        s.Controller.Clock=s.Controller.Clock! with {WaitingSince=null};
        s.Reviewing=null;
        s.Selected=null;
        Write(s,"Fallback",new {r.DecisionId,reason});
    }
    private void Submitted(ControllerTurn turn)
    {
        if (turn.Voting || seats.FirstOrDefault(x=>x.Id==turn.Actor.Value) is not {} s ||
            s.Selected==null || s.Command!=null || s.Controller.SelectStrategy==null) return;
        s.Command=turn.CommandIds.FirstOrDefault();
        Write(s,"Submitted",new {DecisionId=s.Selected,turn.Decision.Goal,turn.CommandIds,turn.Decision.InvestmentId});
    }
    private void RecordResult(Seat s)
    {
        if (s.Reviewing is {} missed && (closed || settings.Timing=="strict" || Tick>missed.ExpiresTick))
            Fallback(s,missed,"NoLongerActionable");
        if (s.Selected==null) return;
        var result=s.Command==null?null:game.Engine.Result(s.Command);
        if (result?.Status==ResultStatus.Accepted) s.Applied++;
        else {s.Rejected++;CountFallback(s,result==null?"Stale":"CommandRejected");}
        Write(s,result==null?"Stale":"Execution",new {DecisionId=s.Selected,Result=result});
        s.Selected=s.Command=null;
    }
    internal static async Task<int> Probe()
    {
        try
        {
            var profile=JsonSerializer.Deserialize<StrategyBinding>(Console.ReadLine()!,SimulationJson.Options)!;
            using var provider=new OpenAiAdapter(profile.Api,trackUse:true);
            using var limit=new CancellationTokenSource(profile.TimeoutMilliseconds);
            const string text="Select one option. Return JSON with decisionId, actorId, observationVersion, sessionEpoch, optionId, reasonSummary.\n"+
                """{"decisionId":"probe","actorId":1,"observationVersion":0,"sessionEpoch":1,"options":[{"id":"p0","goal":"Keep cash"},{"id":"p1","goal":"Invest"}]}""";
            var request=new ModelRequest("probe",1,0,1,0,0,1,"probe","test",
                [new("p0","Keep cash","",0,[],""),new("p1","Invest","",0,[],"")],text,Digest(text));
            var reply=await provider.CompleteAsync(request,limit.Token);
            var reason=reply.Outcome;
            bool valid=reply.Outcome=="Completed" && StrictIntentParser.TryParse(reply.Text,request,out var intent,out reason)
                && !String.IsNullOrWhiteSpace(intent!.ReasonSummary);
            Console.WriteLine(Json(new {Generated=reply.Outcome=="Completed",Valid=valid,Reason=reason,reply.Model,
                ReportedModel=Sensitive(reply.ReportedModel)?null:reply.ReportedModel,reply.LatencyMilliseconds,reply.PromptTokens,reply.CompletionTokens,reply.ServerTiming}));
            return 0;
        }
        catch (Exception ex) when (ex is ArgumentException or JsonException or InvalidOperationException)
        { return 1; }
    }

    internal async Task Stop()
    {
        if (closed) return;
        closed=true;
        game.ControllerDecided-=Submitted;
        stop.Cancel();
        foreach (var s in seats)
        {
            RecordResult(s);
            if (s.Pending is {} pending)
            {
                var reply=await pending.Response;
                Write(s,"UnappliedAtEnd",new {pending.Request.DecisionId,reply.Outcome,reply.LatencyMilliseconds,
                    reply.PromptTokens,reply.CompletionTokens,ReportedModel=Sensitive(reply.ReportedModel)?null:reply.ReportedModel});
                s.Skipped++;
                s.Pending=null;
            }
        }
        foreach (var provider in seats.Select(s=>s.Provider).Distinct()) provider.Dispose();
        foreach (var gate in seats.Select(s=>s.Gate).Distinct()) gate.Dispose();
        stop.Dispose();
        log?.Dispose();
        if (log!=null) File.WriteAllText(Path.Combine(directory,"strategy-summary.json"),Json(Status));
    }
}
