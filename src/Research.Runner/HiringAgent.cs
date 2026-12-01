using System.Text.Json;
using System.Text.Json.Serialization;
using Agents.Llm;
using Simulation.Core;

internal sealed record HiringForecast(int Exponent, int WorkersAAtFirstSample, int WorkersAAtSecondSample);
internal sealed record HiringDecision(int Hypothesis, double Confidence, HiringForecast Forecast,
    string? Experiment, string? Diagnosis, bool RequestMoreData);
internal sealed record HiringAgentInput(string Phase, HiringSnapshot Current, HiringObservation? Observation,
    HiringOutcome[] History, HiringProbe[] Options, string? RequiredExperiment, bool MayFinish, int? PriorHypothesis);
internal sealed record HiringJournalEntry(string Episode, int Step, HiringAgentInput Input, HiringDecision Decision,
    HiringOutcome? Result, string Source);

internal sealed class HiringAgent(OllamaAdapter? model, HiringJournalEntry[]? recording)
{
    internal static readonly JsonSerializerOptions StrictJson = new(SimulationJson.Options)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };
    internal static readonly string[] Diagnoses = ["unchanged", "rule", "competitor", "both"];
    private int index;
    internal string Source => recording is not null ? "recorded" : model is null ? "algorithmic" : "ollama";

    internal HiringDecision Decide(string episode, int step, HiringAgentInput input)
    {
        HiringDecision result;
        if (recording is not null)
        {
            if (index >= recording.Length || recording[index] is not { } entry || entry.Episode != episode ||
                entry.Step != step || JsonSerializer.Serialize(entry.Input, StrictJson) != JsonSerializer.Serialize(input, StrictJson))
                throw new InvalidOperationException("Hiring replay input differs from recorded input");
            index++;
            result = entry.Decision;
        }
        else result = model is null ? Algorithmic(input) : Model(input);
        Validate(result, input);
        return result;
    }

    internal void VerifyConsumed()
    {
        if (recording is not null && index != recording.Length)
            throw new InvalidOperationException("Unused recorded hiring decisions");
    }

    private static void Validate(HiringDecision decision, HiringAgentInput input)
    {
        if (decision.Hypothesis is < 1 or > 3 || !double.IsFinite(decision.Confidence) || decision.Confidence is < 0 or > 1 ||
            decision.Forecast is null || decision.Forecast.Exponent is < 1 or > 3 ||
            decision.Forecast.WorkersAAtFirstSample is < 0 or > 5 || decision.Forecast.WorkersAAtSecondSample is < 0 or > 5 ||
            (decision.Experiment is not null && !input.Options.Any(o => o.Id == decision.Experiment)) ||
            (input.RequiredExperiment is not null && decision.Experiment != input.RequiredExperiment) ||
            (!input.MayFinish && decision.Experiment is null) ||
            (input.Phase == "diagnosis" ? !Diagnoses.Contains(decision.Diagnosis) : decision.Diagnosis is not null))
            throw new ArgumentException("Hiring decision outside the allowed action or prediction space");
    }

    private HiringDecision Model(HiringAgentInput input)
    {
        var count = new { type = "integer", minimum = 0, maximum = 5 };
        var exponent = new { type = "integer", @enum = new[] { 1, 2, 3 } };
        var schema = new
        {
            type = "object", additionalProperties = false,
            required = new[] { "hypothesis", "confidence", "forecast", "experiment", "diagnosis", "requestMoreData" },
            properties = new
            {
                hypothesis = exponent,
                confidence = new { type = "number", minimum = 0, maximum = 1 },
                forecast = new { type = "object", additionalProperties = false,
                    required = new[] { "exponent", "workersAAtFirstSample", "workersAAtSecondSample" },
                    properties = new { exponent, workersAAtFirstSample = count, workersAAtSecondSample = count } },
                experiment = new { @enum = input.RequiredExperiment is { } required ? [required]
                    : input.Options.Select(o => (string?)o.Id).Concat(input.MayFinish ? [null] : []).ToArray() },
                diagnosis = new { @enum = input.Phase == "diagnosis" ? Diagnoses : new string?[] { null } },
                requestMoreData = new { type = "boolean" }
            }
        };
        var prompt = """
            Infer which hiring rule is consistent with the observed workers: attraction is proportional to wageMinor^k, k in {1,2,3}.
            Only settled headcounts after the wage response and subject to vacancy capacity are evidence. The first and second scoring samples
            occur at world ticks 230 and 290, with six and seven workers respectively. Posted wages can precede effective pay, and workers react with a delay.
            An experiment alters exactly one wage. Both branches start from one checkpoint. Respect Options, RequiredExperiment and MayFinish.
            Before seeing an outcome return the chosen experiment, best hypothesis, confidence (0 to 1),
            and a forecast: exponent to predict hiring at arbitrary wages, plus A's forecast headcount at both samples for the chosen
            experiment (use current wages if choosing no experiment). Flag when you would request more data.
            For diagnosis, use priorHypothesis and the new observations to choose unchanged, rule, competitor, or both. Otherwise diagnosis is null.
            Return exactly the schema fields. Wage figures are in hundredths of one coin.
            """ + "\n" + JsonSerializer.Serialize(input, StrictJson);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var reply = model!.CompleteStructuredAsync(prompt, schema, timeout.Token).GetAwaiter().GetResult();
        if (reply.Outcome != "Completed" || reply.Text is null)
            throw new InvalidOperationException($"Hiring model request: {reply.Outcome}");
        return JsonSerializer.Deserialize<HiringDecision>(reply.Text, StrictJson)
            ?? throw new JsonException("Empty hiring decision");
    }

    private static HiringDecision Algorithmic(HiringAgentInput input)
    {
        var observations = input.History.SelectMany(pair => pair.Experiment.Samples.Where(s => s.Tick is HiringWorld.FirstSample or HiringWorld.SecondSample))
            .Concat(input.History.Length == 0 ? input.Observation?.Samples.Where(s => s.Tick is HiringWorld.FirstSample or HiringWorld.SecondSample) ?? [] : []).ToArray();
        int Error(int k) => observations.Sum(s =>
        {
            var a = s.Companies[0];
            var b = s.Companies[1];
            if (a.WageMinor == b.WageMinor) return 0;
            return Math.Abs(a.Workers - PredictA(a.WageMinor, b.WageMinor, a.Workers + a.Vacancies, b.Workers + b.Vacancies, s.Population, k));
        });
        var ranking = Enumerable.Range(1, 3).Select(k => (k, error: Error(k))).OrderBy(x => x.error)
            .ThenBy(x => x.k == (input.PriorHypothesis ?? 2) ? 0 : 1).ToArray();
        var k = ranking[0].k;
        var confidence = ranking[1].error > ranking[0].error ? .9 : 1.0 / ranking.Count(row => row.error == ranking[0].error);
        var probe = input.RequiredExperiment is { } fixedId ? input.Options.Single(o => o.Id == fixedId)
            : input.MayFinish && confidence >= .75 ? null
            : input.Options.OrderByDescending(option =>
                Enumerable.Range(1, 3).Select(exponent => PredictPair(input.Current, option, exponent)).Distinct().Count())
                .ThenBy(o => o.Id == "a25" ? 0 : 1).FirstOrDefault();
        var forecast = PredictPair(input.Current, probe, k);
        string? diagnosis = null;
        if (input.Phase == "diagnosis")
        {
            bool ruleChanged = input.PriorHypothesis != k && confidence >= .75;
            bool priceChanged = input.Current.Companies[1].PostedWageMinor != 15;
            diagnosis = Diagnoses[(ruleChanged ? 1 : 0) + (priceChanged ? 2 : 0)];
        }
        return new(k, confidence, new(k, forecast.First, forecast.Second), probe?.Id, diagnosis, confidence < .75);
    }

    internal static (int First, int Second) PredictPair(HiringSnapshot s, HiringProbe? probe, int exponent)
    {
        var a = s.Companies[0];
        var b = s.Companies[1];
        long wa = probe?.Company == 1 ? probe.WageMinor : a.PostedWageMinor;
        long wb = probe?.Company == 2 ? probe.WageMinor : b.PostedWageMinor;
        int ca = a.Workers + a.Vacancies, cb = b.Workers + b.Vacancies;
        return (PredictA(wa, wb, ca, cb, 6, exponent), PredictA(wa, wb, ca, cb, 7, exponent));
    }

    // Agent-side prediction of a settled count, evaluated against actual Core hires.
    private static int PredictA(long a, long b, int ca, int cb, long n, int k)
    {
        double wa = Math.Pow(a, k), wb = Math.Pow(b, k);
        return Math.Clamp((int)Math.Round(n * wa / (wa + wb)), (int)Math.Max(0, n - cb), ca);
    }
}
