using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;

internal sealed class ModelStudyFailure(string kind, string code, string message) : InvalidOperationException(message)
{
    public string Kind { get; } = kind;
    public string Code { get; } = code;
}

internal sealed class ModelStudy(GameSession session, string directory, string policy, string provider)
{
    private readonly int _initialTurnCount = session.ControllerTurnCount;
    private readonly long _initialTick = session.Engine.Tick;
    private string? _fallback;

    public string? Availability { get; set; }
    public void Observe(ControllerTurn turn)
    {
        if (turn.Decision.ModelTrace is {} model)
        {
            Directory.CreateDirectory(directory);
            File.AppendAllText(Path.Combine(directory,"model-decisions.jsonl"),
                JsonSerializer.Serialize(new {turn.Tick,turn.Actor,Trace=model},SimulationJson.Options)+"\n");
        }
        if (turn.Decision.ModelTrace is { Resolution: "FallbackResolved" } trace)
            _fallback ??= trace.ReasonCode;
    }

    public void CheckFallback()
    {
        if (policy == "stop" && _fallback is not null)
            throw new ModelStudyFailure("model-policy", _fallback, "Model fallback: " + _fallback);
    }

    public void RequireAppliedDecision()
    {
        if (!session.ControllerTurnMetadata.Skip(_initialTurnCount).Any(t => (t.Decision.InvestmentId!=null||t.Decision.ModelTrace is {Resolution:"ModelResolved",ReasonCode:not "IntentAccepted"}) &&
            t.CommandIds.Any(id => session.Engine.Result(id)?.Status == ResultStatus.Accepted)))
            throw new ModelStudyFailure("model-policy", "NoModelCommandAccepted", "NoModelCommandAccepted");
    }

    public void Write(string status, string? failure = null)
    {
        var turns = session.ControllerTurnMetadata.ToArray();
        var purchases=(session.Engine.InspectFleet()?.Purchases??[]).ToDictionary(p=>p.CommandId);
        var links=turns.Where(t=>t.Decision.InvestmentId!=null).ToLookup(t=>t.Decision.InvestmentId!);
        var rows = turns.Select((t, i) => (Turn: t, CurrentAttempt: i >= _initialTurnCount))
            .Where(item => item.Turn.Decision.ModelTrace is not null).Select(item =>
        {
            var t = item.Turn;
            var trace=t.Decision.ModelTrace!;
            IEnumerable<ControllerTurn> linked=trace.ReasonCode=="IntentAccepted"?links[trace.DecisionId]:[t];
            return new
            {
                item.CurrentAttempt, t.Tick, t.Actor, t.Voting, Trace = t.Decision.ModelTrace!, t.Decision.Goal,
                Commands = linked.SelectMany(turn=>turn.CommandIds.Select((id,i)=>new {Id=id,turn.Tick,
                    Kind=turn.Decision.Actions.ElementAtOrDefault(i)?.Kind.ToString(),Result=session.Engine.Result(id),
                    Purchase=purchases.GetValueOrDefault(id)})).ToArray()
            };
        }).ToArray();
        object Summarize(long? actor, bool currentAttempt = false)
        {
            var relevant = rows.Where(row => (actor is null || row.Actor.Value == actor) && (!currentAttempt || row.CurrentAttempt)).ToArray();
            var resolved = relevant.Where(row => row.Trace.Resolution is "ModelResolved" or "FallbackResolved").ToArray();
            var selected = resolved.Where(row => row.Trace.Resolution == "ModelResolved").ToArray();
            var fallback = resolved.Where(row => row.Trace.Resolution == "FallbackResolved").ToArray();
            var commands = selected.SelectMany(row => row.Commands).ToArray();
            var latency = resolved.Where(row => row.Trace.Evidence?.ApiOutcome != "QueueFull").Select(row => row.Trace.LatencyMilliseconds).OfType<long>().Order().ToArray();
            long? Percentile(double p) => latency.Length == 0 ? null : latency[(int)Math.Ceiling(p * latency.Length) - 1];
            static object Tokens(IEnumerable<long?> values)
            {
                var known = values.OfType<long>().ToArray();
                return new { Reported = known.Length, Total = known.Length == 0 ? (long?)null : known.Sum() };
            }
            return new
            {
                ActorId = actor,
                AlgorithmicTurns = turns.Skip(currentAttempt ? _initialTurnCount : 0).Count(t => (actor is null || t.Actor.Value == actor) && t.Decision.ModelTrace is null),
                Requests = relevant.Count(row => row.Trace.Resolution == "Requested"),
                Resolved = resolved.Length,
                ApiSuccesses = provider == "ranked-control" ? (int?)null : resolved.Count(row => row.Trace.Evidence?.ApiOutcome == "Completed"),
                SelectorReplies = provider == "ranked-control" ? resolved.Count(row => row.Trace.Evidence?.ApiOutcome == "Completed") : (int?)null,
                RuntimeErrors = resolved.Count(row => row.Trace.Evidence?.ApiOutcome is { } outcome && outcome is not ("Completed" or "QueueFull")),
                QueueFull = fallback.Count(row => row.Trace.ReasonCode == "QueueFull"),
                ValidIntents = resolved.Count(row => row.Trace.Evidence?.Parsed == true),
                ParseErrors = resolved.Count(row => row.Trace.Evidence?.Parsed == false),
                RevalidatedSelections = selected.Length,
                AcceptedIntentions = selected.Count(row=>row.Trace.ReasonCode=="IntentAccepted"),
                AcquiredInvestments = selected.Count(row=>row.Trace.ReasonCode=="IntentAccepted"&&row.Commands.Any(c=>c.Purchase!=null)),
                Stale = fallback.Count(row=>row.Trace.ReasonCode is "StaleRelevantState" or "DecisionExpired" or "EnterpriseGone"),
                WithCommands = selected.Count(row => row.Commands.Length > 0),
                AppliedDecisions = selected.Count(row => row.Commands.Any(c => c.Result?.Status == ResultStatus.Accepted)),
                GeneratedCommands = commands.Length,
                AcceptedCommands = commands.Count(c => c.Result?.Status == ResultStatus.Accepted),
                RejectedCommands = commands.Count(c => c.Result?.Status == ResultStatus.Rejected),
                PendingCommands = commands.Count(c => c.Result is null),
                Fallbacks = fallback.Length,
                FallbackRate = resolved.Length == 0 ? (double?)null : (double)fallback.Length / resolved.Length,
                FallbackReasons = fallback.GroupBy(row => row.Trace.ReasonCode).ToDictionary(g => g.Key, g => g.Count()),
                Comparable = selected.Count(row => row.Trace.Evidence?.SameAsBaseline is not null),
                SameAsBaseline = selected.Count(row => row.Trace.Evidence?.SameAsBaseline == true),
                DifferentFromBaseline = selected.Count(row => row.Trace.Evidence?.SameAsBaseline == false),
                Latency = new { Samples = latency.Length, P50Milliseconds = Percentile(.5), P95Milliseconds = Percentile(.95) },
                PromptTokens = Tokens(resolved.Select(row => row.Trace.PromptTokens)),
                CompletionTokens = Tokens(resolved.Select(row => row.Trace.CompletionTokens))
            };
        }
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "model-study.json"), JsonSerializer.Serialize(new
        {
            Version = 1, Provider = provider, Policy = policy, Availability, StartTick = _initialTick, Tick = session.Engine.Tick,
            Status = status == "completed" && (_fallback is not null || Availability is not (null or "Available")) ? "completed-with-fallback" : status,
            Failure = failure, Total = Summarize(null), CurrentAttempt = Summarize(null, true),
            Actors = session.ControllerStates.Select(c => c.Actor.Value).Order().Select(id => Summarize(id))
        }, new JsonSerializerOptions(SimulationJson.Options) { WriteIndented = true }));
        using var log = File.CreateText(Path.Combine(directory, "model-command-results.jsonl"));
        foreach (var row in rows.Where(row => row.Trace.Resolution != "Requested"))
            log.WriteLine(JsonSerializer.Serialize(new
            {
                row.CurrentAttempt, row.Tick, row.Actor, row.Voting, row.Trace.DecisionId, row.Trace.Resolution,
                Goal=row.Trace.ReasonCode=="IntentAccepted"?row.Trace.Evidence?.SelectedOption:row.Goal,
                row.Commands
            }, SimulationJson.Options));
    }

    public static async Task<int> Probe(string[] args)
    {
        try
        {
            if (args.Length != 3 || new FileInfo(args[2]).Length > 65536)
                throw new ArgumentException("Usage: --probe-model openai|ollama CONFIG");
            var config = JsonSerializer.Deserialize<ModelRunConfiguration>(File.ReadAllText(args[2]), SimulationJson.Options)
                ?? throw new ArgumentException("Missing model configuration");
            if (config.Bindings is not null) throw new ArgumentException("Probe requires a single provider configuration");
            using ILocalModelProvider provider = args[1] switch
            {
                "openai" when config.OpenAi is { } openAi && config.Ollama is null => new OpenAiAdapter(openAi, trackUse: true),
                "ollama" when config.Ollama is { } ollama && config.OpenAi is null => new OllamaAdapter(ollama, trackUse: true),
                _ => throw new ArgumentException("Choose the provider matching the configuration")
            };
            var runtime = config.Runtime ?? new();
            runtime.Validate();
            using var timeout = new CancellationTokenSource(runtime.TimeoutMilliseconds);
            string available = await provider.CheckAvailabilityAsync(timeout.Token);
            const string prompt = """
                Connectivity probe. Reply as a JSON object with exactly these fields and values:
                {"decisionId":"delsk-probe","actorId":2,"observationVersion":0,"sessionEpoch":1,"optionId":"hold","reasonSummary":"Probe"}
                """;
            var request = new ModelRequest("delsk-probe", 2, 0, 1, 0, 2, 2, "delsk-probe", "ConnectivityProbe",
                [new("hold", "Hold", "Probe", 0, [], "")], prompt, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(prompt))));
            if (available == "Available") timeout.CancelAfter(runtime.TimeoutMilliseconds);
            var reply = available == "Available" ? await provider.CompleteAsync(request, timeout.Token) : null;
            string reason = reply?.Outcome ?? available;
            bool valid = reason == "Completed" && StrictIntentParser.TryParse(reply!.Text, request, out _, out reason);
            Console.WriteLine(JsonSerializer.Serialize(new
            {
                Provider = args[1], Availability = available, StructuredIntentValid = valid, Reason = reason,
                LatencyMilliseconds = reply?.LatencyMilliseconds, PromptTokens = reply?.PromptTokens, CompletionTokens = reply?.CompletionTokens
            }, SimulationJson.Options));
            return valid ? 0 : 1;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex.Message); return 1; }
    }
}
