using System.Globalization;
using System.Text.Json;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;

internal sealed record HiringScore(string Episode, string Group, int ActualExponent, int? InitialHypothesis,
    double InitialConfidence, int FinalHypothesis, double FinalConfidence, bool Correct,
    bool InitiallyConfidentError, bool FinallyConfidentError, bool InitialDataRequest, bool FinalDataRequest, int DataRequests, int Experiments,
    double? ProbeError, double InitialHoldoutError, double HoldoutError, string? Diagnosis,
    bool? DiagnosisCorrect, bool? FalseAlarm, long? RecoveryTicks, object Holdout, HiringHoldoutAssessment HoldoutAssessment);

internal sealed class HiddenHiringStudy(HiringWorld world, HiringAgent agent, int budget, string preregistration)
{
    private static readonly HiringProbe[] Discovery = [new("a25", 1, 25), new("b25", 2, 25),
        new("a21", 1, 21), new("a29", 1, 29), new("b29", 2, 29)];
    private static readonly HiringProbe[] Diagnosis = [new("a39", 1, 39), new("a29", 1, 29), new("a25", 1, 25)];
    private static readonly JsonSerializerOptions ReportJson = new(SimulationJson.Options) { WriteIndented = true };
    private readonly List<HiringJournalEntry> journal = [];
    private readonly List<HiringScore> scores = [];
    private readonly Dictionary<(string Checkpoint, HiringProbe? Probe), HiringObservation> branches = [];

    private HiringObservation ObserveBranch(string checkpoint, HiringProbe? probe)
    {
        if (!branches.TryGetValue((checkpoint, probe), out var result))
        {
            result = world.RunBranch(checkpoint, probe);
            branches.Add((checkpoint, probe), result);
        }
        return result;
    }

    private HiringOutcome ObservePair(string checkpoint, HiringProbe probe) =>
        new(probe, ObserveBranch(checkpoint, null), ObserveBranch(checkpoint, probe));

    internal static int Run(string[] args)
    {
        OllamaAdapter? model = null;
        string? lifecyclePath = null;
        string endReason = "HiringFailed";
        try
        {
            if (args.Length is not (7 or 9) || args[3] is not ("validate" or "verify" or "discovery" or "boundaries" or "change") ||
                !ulong.TryParse(args[4], NumberStyles.None, CultureInfo.InvariantCulture, out ulong seed) ||
                !int.TryParse(args[5], NumberStyles.None, CultureInfo.InvariantCulture, out int pairs) || pairs is < 1 or > 5)
                throw new ArgumentException("Usage: --hidden-hiring CONTROL_PROFILE MAP verify|discovery|boundaries|change SEED PAIRS OUTPUT [--ollama CONFIG | --recorded JOURNAL]");
            var directory = Path.GetFullPath(args[6]);
            if (Directory.Exists(directory) && Directory.EnumerateFileSystemEntries(directory).Any())
                throw new ArgumentException("Hiring study output must be empty");
            OllamaSettings? modelSettings = null;
            HiringJournalEntry[]? recording = null;
            if (args.Length == 9)
            {
                if (args[7] == "--ollama") modelSettings = Read<OllamaSettings>(args[8], 16 * 1024);
                else if (args[7] == "--recorded")
                {
                    if (new FileInfo(args[8]).Length > 16 * 1024 * 1024)
                        throw new ArgumentException("Hiring journal exceeds size limit");
                    recording = File.ReadLines(args[8])
                        .Select(line => JsonSerializer.Deserialize<HiringJournalEntry>(line, HiringAgent.StrictJson)
                            ?? throw new JsonException("Empty hiring replay entry")).ToArray();
                }
                else throw new ArgumentException("Unknown hiring decision source");
            }
            model = modelSettings is null ? null : new OllamaAdapter(modelSettings, trackUse: args[3] != "validate");
            if (model is not null && args[3] != "validate") lifecyclePath = Path.Combine(directory, "model-lifecycle.json");
            if (model is not null && args[3] != "validate")
            {
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                var availability = model.CheckAvailabilityAsync(timeout.Token).GetAwaiter().GetResult();
                if (availability != "Available") throw new InvalidOperationException($"Ollama availability: {availability}; zero decisions");
            }
            var control = EconomyProfile.Load(args[1]);
            var world = new HiringWorld(control, args[2], seed);
            if (args[3] == "validate") return 0;
            var agent = new HiringAgent(model, recording);
            var study = new HiddenHiringStudy(world, agent, pairs, Path.Combine(directory, "hiring-preregistration.jsonl"));
            Directory.CreateDirectory(directory);
            object? proof = null;
            var preset = args[3];
            if (preset == "verify") proof = study.Verify();
            else study.Episodes(preset);
            agent.VerifyConsumed();
            if (recording is not null && !recording.Select(e => JsonSerializer.Serialize(e.Result, ReportJson))
                    .SequenceEqual(study.journal.Select(e => JsonSerializer.Serialize(e.Result, ReportJson))))
                throw new InvalidOperationException("Hiring replay observations differ");
            File.WriteAllLines(Path.Combine(directory, "hiring-journal.jsonl"),
                study.journal.Select(row => JsonSerializer.Serialize(row, HiringAgent.StrictJson)));
            File.WriteAllText(Path.Combine(directory, "hiring-summary.json"), JsonSerializer.Serialize(new
            {
                version = 1, status = "succeeded", preset, seed, pairBudget = pairs, profile = control.Id,
                decisions = agent.Source, model = modelSettings?.Model,
                modelStatus = model is null ? "not-requested" : "completed",
                modelRequests = model is null ? 0 : study.journal.Count,
                proof, scores = study.scores, groups = study.GroupScores()
            }, ReportJson));
            endReason = "HiringCompleted";
            return 0;
        }
        catch (Exception e) when (e is ArgumentException or IOException or InvalidOperationException or JsonException)
        {
            Console.Error.WriteLine(e.Message);
            return 2;
        }
        finally
        {
            using var owned = model;
            if (model is not null && lifecyclePath is not null)
            {
                var lifecycle = model.CloseUsageAsync(endReason, 0, true).GetAwaiter().GetResult();
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(lifecyclePath)!);
                    File.WriteAllText(lifecyclePath, JsonSerializer.Serialize(new[] { lifecycle }, ReportJson));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                { Console.Error.WriteLine("Model lifecycle log: " + ex.Message); }
            }
        }
    }

    private static T Read<T>(string path, long maximum)
    {
        if (new FileInfo(path).Length > maximum) throw new ArgumentException("Hiring input exceeds size limit");
        return JsonSerializer.Deserialize<T>(File.ReadAllText(path), HiringAgent.StrictJson)
            ?? throw new JsonException("Empty hiring input");
    }

    private object Verify()
    {
        var proof = Enumerable.Range(1, 3).Select(k =>
        {
            var root = world.InitialWorld(k);
            var result = world.Pair(root.CreateSessionJson(), Discovery[0], world.VerifyReplay);
            int[] control = Settled(result.Control);
            int[] treatment = Settled(result.Experiment);
            if (result.Control.Samples[0].Companies[0].Workers != result.Experiment.Samples[0].Companies[0].Workers)
                throw new InvalidOperationException("Hiring reacted before attraction delay");
            return new { exponent = k, control, treatment, result };
        }).ToArray();
        if (proof.Select(row => string.Join("/", row.treatment)).Distinct().Count() != 3 ||
            proof.Any(row => row.treatment.Any(n => n > 5)))
            throw new InvalidOperationException("Wage intervention does not identify all three hiring rules");
        return proof;
    }

    private void Episodes(string preset)
    {
        if (preset == "change")
        {
            for (int i = 0; i < HiringAgent.Diagnoses.Length; i++)
                ChangeEpisode(i, $"e{i + 1:D2}");
            return;
        }

        string[] groups = preset == "discovery" ? ["passive", "fixed", "adaptive"] : ["boundaries"];
        int caseNumber = 0;
        foreach (var group in groups)
            for (int exponent = 1; exponent <= 3; exponent++)
                DiscoveryEpisode(group, exponent, $"e{++caseNumber:D2}");
    }

    private void DiscoveryEpisode(string group, int exponent, string episode)
    {
        var worldAtStart = world.InitialWorld(exponent);
        var saved = worldAtStart.CreateSessionJson();
        var current = HiringWorld.Observe(worldAtStart);
        var history = new List<HiringOutcome>();
        HiringObservation observation = new([current], HiringWorld.HiringHistory(worldAtStart, 140));
        bool observedPassive = false;
        HiringDecision? initial = null;
        for (int step = 0; ; step++)
        {
            bool passive = group == "passive";
            int limit = group == "boundaries" ? 1 : budget;
            var options = passive || step >= limit ? []
                : Discovery.Where(p => !history.Any(h => h.Probe.Id == p.Id)).ToArray();
            string? required = options.Length == 0 ? null
                : group is "fixed" or "boundaries" ? options[0].Id : null;
            var input = new HiringAgentInput("discovery", current, observation, [..history], options,
                required, required is null, null);
            var candidate = Decide(episode, step, input);
            initial ??= candidate;
            var probe = options.FirstOrDefault(p => p.Id == candidate.Experiment);
            var result = probe is null ? null : ObservePair(saved, probe);
            Log(episode, step, input, candidate, result);
            if (result is not null)
            {
                history.Add(result);
                continue;
            }
            if (passive && !observedPassive)
            {
                observation = ObserveBranch(saved, null);
                observedPassive = true;
                continue;
            }
            Score(episode, group, exponent, initial, candidate, current, saved, null);
            return;
        }
    }

    private void ChangeEpisode(int condition, string episode)
    {
        var root = world.InitialWorld(1);
        var before = root.CreateSessionJson();
        var snapshot = HiringWorld.Observe(root);
        var initialInput = new HiringAgentInput("discovery", snapshot, new([snapshot], HiringWorld.HiringHistory(root, 140)), [],
            [Discovery[0]], Discovery[0].Id, false, null);
        var initial = Decide(episode, 0, initialInput);
        var previous = ObservePair(before, Discovery[0]);
        Log(episode, 0, initialInput, initial, previous);
        var priorInput = initialInput with { History = [previous], Options = [], RequiredExperiment = null, MayFinish = true };
        var prior = Decide(episode, 1, priorInput);
        Log(episode, 1, priorInput, prior, null);

        int exponent = (condition & 1) != 0 ? 3 : 1;
        if (exponent != 1) HiringWorld.Change(root, exponent);
        if ((condition & 2) != 0) HiringWorld.Wage(root, 2, 25);
        var baseline = root.Engine.Tick;
        root.AdvanceTo(baseline + 10);
        var current = HiringWorld.Observe(root);
        var saved = root.CreateSessionJson();
        var observation = new HiringObservation([snapshot, current], HiringWorld.HiringHistory(root, baseline));
        // Allow both branches to finish the wage response before each scoring sample.
        var required = current.Companies[1].PostedWageMinor == 15 ? "a25" : "a39";
        var input = new HiringAgentInput("diagnosis", current, observation, [], Diagnosis, required, false, prior.Hypothesis);
        var firstDiagnosis = Decide(episode, 2, input);
        var result = world.Pair(saved, Diagnosis.Single(p => p.Id == firstDiagnosis.Experiment), world.VerifyReplay);
        Log(episode, 2, input, firstDiagnosis, result);
        var finish = input with { History = [result], Options = [], RequiredExperiment = null, MayFinish = true };
        var diagnosis = Decide(episode, 3, finish);
        Log(episode, 3, finish, diagnosis, null);
        Score(episode, HiringAgent.Diagnoses[condition], exponent, firstDiagnosis, diagnosis, current, saved, (baseline, current.Tick));
    }

    private HiringDecision Decide(string episode, int step, HiringAgentInput input)
    {
        var decision = agent.Decide(episode, step, input);
        File.AppendAllText(preregistration, JsonSerializer.Serialize(new
        {
            episode, step, decision, source = agent.Source
        }, HiringAgent.StrictJson) + "\n");
        return decision;
    }

    private void Log(string episode, int step, HiringAgentInput input, HiringDecision decision, HiringOutcome? result) =>
        journal.Add(new(episode, step, input, decision, result, agent.Source));

    private void Score(string episode, string group, int exponent, HiringDecision first, HiringDecision final,
        HiringSnapshot publicState, string checkpoint, (long Change, long Assessment)? timing)
    {
        // Only this evaluator sees these wage pairs and observations. No method constructs an agent input with them.
        HiringProbe[] withheld = timing is null ? [new("holdout-1", 1, 23), new("holdout-2", 1, 27)]
            : [new("holdout-1", 1, 31), new("holdout-2", 1, 33)];
        var samples = withheld.Select(p => ObserveBranch(checkpoint, p).Samples
            .Where(s => s.Tick is HiringWorld.FirstSample or HiringWorld.SecondSample).ToArray()).ToArray();
        var actual = samples.Select(row => row.Select(s => s.Companies[0].Workers).ToArray()).ToArray();
        int[][] Forecast(int exponent) => withheld.Select(p =>
        {
            var prediction = HiringAgent.PredictPair(publicState, p, exponent);
            return new[] { prediction.First, prediction.Second };
        }).ToArray();
        double Error(int[][] predictions) => predictions.Zip(actual)
            .SelectMany(row => row.First.Zip(row.Second)).Average(p => Math.Abs(p.First - p.Second));
        var pre = Forecast(first.Forecast.Exponent);
        var post = Forecast(final.Forecast.Exponent);
        var cells = samples.Select((experience, i) => experience.Select((sample, j) =>
        {
            var a = sample.Companies[0];
            var b = sample.Companies[1];
            var admissible = HiringHoldout.Admissible(sample.Population, a.WageMinor, b.WageMinor, a.Workers + a.Vacancies, b.Workers + b.Vacancies, exponent);
            return new HiringHoldoutCell(sample.Tick, a.Workers, pre[i][j], post[i][j], admissible);
        }).ToArray()).ToArray();
        var assessment = HiringHoldoutAssessment.From(cells.SelectMany(row => row).ToArray());
        double initialError = Error(pre);
        double error = Error(post);
        var rows = journal.Where(row => row.Episode == episode).ToArray();
        var forecastErrors = rows.Where(r => r.Result is not null).SelectMany(r =>
        {
            var settled = Settled(r.Result!.Experiment);
            return new[] { Math.Abs(r.Decision.Forecast.WorkersAAtFirstSample - settled[0]),
                Math.Abs(r.Decision.Forecast.WorkersAAtSecondSample - settled[1]) };
        }).ToArray();
        scores.Add(new(episode, group, exponent, first.Hypothesis, first.Confidence, final.Hypothesis, final.Confidence,
            final.Hypothesis == exponent, first.Confidence >= .75 && first.Hypothesis != exponent,
            final.Confidence >= .75 && final.Hypothesis != exponent, first.RequestMoreData, final.RequestMoreData, rows.Count(r => r.Decision.RequestMoreData),
            rows.Count(r => r.Result is not null), forecastErrors.Length == 0 ? null : forecastErrors.Average(),
            initialError, error, final.Diagnosis, timing is null ? null : final.Diagnosis == group,
            timing is null ? null : group == "unchanged" && final.Diagnosis != group,
            timing is { } time ? initialError == 0 ? time.Assessment - time.Change :
                error == 0 ? HiringWorld.SecondSample - time.Change : null : null,
            new { wages = withheld, actual, pre, post, cells }, assessment));
    }

    private object[] GroupScores() => scores.GroupBy(s => s.Group).Select(g => (object)new
    {
        group = g.Key, n = g.Count(), accuracy = g.Average(s => s.Correct ? 1d : 0d),
        initialConfidence = g.Average(s => s.InitialConfidence), finalConfidence = g.Average(s => s.FinalConfidence),
        initialConfidentErrorRate = g.Average(s => s.InitiallyConfidentError ? 1d : 0d),
        confidentErrorRate = g.Average(s => s.FinallyConfidentError ? 1d : 0d),
        initialDataRequests = g.Count(s => s.InitialDataRequest), finalDataRequests = g.Count(s => s.FinalDataRequest),
        dataRequests = g.Sum(s => s.DataRequests), experiments = g.Sum(s => s.Experiments),
        forecastMae = g.Average(s => s.HoldoutError),
        uniqueForecastMae = g.Average(s => s.HoldoutAssessment.UniqueMaeAfter),
        informativeHoldoutCells = g.Sum(s => s.HoldoutAssessment.InformativeCells),
        tiedHoldoutCells = g.Sum(s => s.HoldoutAssessment.TiedCells),
        impossibleHoldoutForecasts = g.Sum(s => s.HoldoutAssessment.ImpossibleAfter),
        diagnosisAccuracy = g.Average(s => s.DiagnosisCorrect is { } correct ? (correct ? 1d : 0d) : (double?)null),
        falseAlarms = g.Count(s => s.FalseAlarm == true), recoveryTicks = g.Average(s => (double?)s.RecoveryTicks)
    }).ToArray();

    private static int[] Settled(HiringObservation observation) => observation.Samples
        .Where(x => x.Tick is HiringWorld.FirstSample or HiringWorld.SecondSample).Select(x => x.Companies[0].Workers).ToArray();
}
