using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using Simulation.Core;
using Agents.Algorithmic;
using Simulation.Hosting;
Console.OutputEncoding = new System.Text.UTF8Encoding(false);
if (args is ["--probe-v18"]) return await V18Strategy.Probe();
if (args is ["--recipe-audit", var economicProfile, var marketSamples, var table])
    return RecipeAudit.Run(EconomyProfile.Load(economicProfile).World, marketSamples, table);
if (args is ["--balance-input", var profilePath]) return BalanceInput.Export(profilePath);
if (args.FirstOrDefault() == "--investment-e54") return InvestmentStudy.Run(args);
if (args is ["--observe-wait",var checkpointFile,var length] && int.TryParse(length,out int duration))
    return EconomySeries.ObserveWait(checkpointFile,duration);
if (args.FirstOrDefault() is "--study-e52" or "--study-e53" or "--study-e55") return EconomySeries.Run(args);

if (args.FirstOrDefault() is "--export-i6c8-profiles" or "--study-i6c8d" or "--study-lab-economy") return I6C8DEconomyStudy.Run(args);
if (args is ["--resource-trial", var trialPath]) return ResourceTrial.Run(trialPath);
if (args.FirstOrDefault() == "--reconstruct-inspection") return InspectionCheckpoints.Reconstruct(args);
if (args.FirstOrDefault() == "--inspect-frame") return InspectionCheckpoints.RenderFrame(args);
if (args.FirstOrDefault() == "--hold-model-series") return await ModelServices.HoldSeries(args);
if (args.FirstOrDefault() == "--probe-model") return await ModelStudy.Probe(args);
if (args.FirstOrDefault() == "--hidden-hiring") return HiddenHiringStudy.Run(args);

if(args.Contains("--export-wage-schedule-profile",StringComparer.Ordinal)||args.Contains("--export-mobile-equipment-profile",StringComparer.Ordinal)||args.Contains("--export-npc-economy-profile",StringComparer.Ordinal)||args.Contains("--export-service-runs-profile",StringComparer.Ordinal)||args.Contains("--export-service-profile",StringComparer.Ordinal)||args.Contains("--export-billing-profile",StringComparer.Ordinal)||args.Contains("--export-road-profile",StringComparer.Ordinal)||args.Contains("--export-fleet-profile",StringComparer.Ordinal)||args.Contains("--export-production-profile",StringComparer.Ordinal)||args.Contains("--export-storage-profile",StringComparer.Ordinal)||args.Contains("--export-workshop-profile",StringComparer.Ordinal)||args.Contains("--export-development-profile",StringComparer.Ordinal))return StorageProfileCommand.Run(args);
if(args.Contains("--export-map-design",StringComparer.Ordinal))return MapDesignCommand.Run(args);

if(args.Contains("--measure-session",StringComparer.Ordinal))return H2PerformanceCommand.Run(args);

// Catalog-only commands must return before any model runtime, controller or world exists.
if (args.Contains("--refresh-projection-hash", StringComparer.Ordinal)) return ProjectionHashCommand.Run(args);
if (args.Contains("--validate-vnext-catalog", StringComparer.Ordinal)) return VNextCatalogCommand.Run(args);
if (args.Contains("--validate-vnext-balance", StringComparer.Ordinal)) return VNextBalanceCommand.Run(args);

try
{
    if (args is ["--economic-bench", var rate]) return EconomicBench.Run(long.Parse(rate, CultureInfo.InvariantCulture));
    await using var models = new ModelServices();
    var options = new Dictionary<string, string>(StringComparer.Ordinal);
    for (int i = 0; i < args.Length; i += 2)
    {
        if (i + 1 >= args.Length || args[i] is not ("--scenario" or "--output" or "--script" or "--mode" or "--seed" or
            "--research-mode" or "--replay" or "--ticks" or "--checkpoint" or "--checkpoint-at" or "--load" or "--recover-backup" or "--recovery-config" or "--recovery-seed" or "--controllers" or "--model-mode" or "--model-config" or "--economy" or "--new-game" or "--validate-only" or "--profile" or "--human-ballot" or "--research" or "--research-setup" or "--model-wait" or "--progress" or "--economy-sample" or "--indexed-history" or "--compress-controller-turns" or "--host-profile"
            or "--research-modifications" or "--research-human" or "--research-ballot" or "--research-continue-after-victory" or "--checkpoint-on-cancel" or "--checkpoint-interval" or "--model-study" or "--matched-choice" or "--ranked-choice" or "--measurement-tick" or "--series-model-lease" or "--inspection-checkpoints" or "--inspection-interval" or "--inspection-ticks" or "--economy-diagnostics" or "--candidate-trace" or "--trace-actor" or "--trace-from" or "--trace-to" or "--decision-journal"
            ))
            throw new ArgumentException("Usage: --scenario PATH --output DIRECTORY [--economy config/economy.json] [--new-game OPTIONS_JSON (new baseline/hybrid only)] [--validate-only true] [--profile true] [--script cycle|recovery|development|labor|equipment|autonomous|market|pickup|delivery|capital-delivery|logistics|logistics-upgrade|own-storage|inbound|own-production|logistics-queue|capital-demand|elections|stopped-elections|physical-automation|participant-trade|food-chain|support|baseline|hybrid|model-safety] [--mode headless|paced] [--research-mode scientific|fast] [--model-mode off|ollama|openai --model-config PATH] [--seed N] [--replay COMMANDS --ticks N] [--checkpoint FILE --checkpoint-at T] [--load FILE --ticks FINAL_TICK --recover-backup true] [--compress-controller-turns true] [--indexed-history true]");
        if (!options.TryAdd(args[i], args[i + 1])) throw new ArgumentException("Duplicate argument");
    }
    foreach (string flag in new[] { "--profile", "--validate-only", "--research", "--model-wait", "--recover-backup", "--progress", "--economy-sample", "--indexed-history","--compress-controller-turns", "--host-profile", "--checkpoint-on-cancel", "--series-model-lease", "--inspection-checkpoints", "--economy-diagnostics", "--candidate-trace" })
        if (options.TryGetValue(flag,out var value) && !bool.TryParse(value,out _)) throw new ArgumentException(flag + " requires true or false");
    foreach(string flag in new[]{"--profile","--validate-only","--research","--model-wait","--recover-backup","--progress","--economy-sample","--indexed-history","--compress-controller-turns","--host-profile","--checkpoint-on-cancel","--series-model-lease","--inspection-checkpoints","--economy-diagnostics","--candidate-trace"})
        if(options.ContainsKey(flag))options[flag]=bool.Parse(options[flag]).ToString().ToLowerInvariant();
    if ((options.ContainsKey("--load") || options.ContainsKey("--replay")) &&
        (options.GetValueOrDefault("--profile","false") == "true" || options.GetValueOrDefault("--validate-only","false") == "true"))
        throw new ArgumentException("Profile/validate-only require a new run");
    if(options.ContainsKey("--research-setup") && (options.ContainsKey("--load") || options.ContainsKey("--replay")))throw new ArgumentException("Research setup applies only to new runs");
    bool compressControllerTurns=options.GetValueOrDefault("--compress-controller-turns")=="true";
    ResearchMode? requestedMode = options.GetValueOrDefault("--research-mode") switch
    {
        null => null, "scientific" => ResearchMode.Scientific, "fast" => ResearchMode.Fast,
        _ => throw new ArgumentException("--research-mode must be scientific or fast")
    };
    bool indexed = options.GetValueOrDefault("--indexed-history") == "true";
    if (indexed && !compressControllerTurns) throw new ArgumentException("--indexed-history requires --compress-controller-turns true");
    bool hostProfile=options.GetValueOrDefault("--host-profile")=="true";
    byte[]? economyBytes = options.TryGetValue("--economy", out var economyPath) ? VNextBalanceReader.ReadBounded(economyPath) : null;
    EconomyProfile? economics = economyBytes is null ? null : EconomyProfile.Read(System.Text.Encoding.UTF8.GetString(economyBytes));
    if (economics is not null && (options.ContainsKey("--load") || options.ContainsKey("--replay")))
        throw new ArgumentException("--economy only applies to a new run; load/replay use the saved resolved configuration");
    string directory = options.GetValueOrDefault("--output", "artifacts/cycle");
    RunArtifacts.ValidateExportDestination(directory,compressControllerTurns);
    string script = options.GetValueOrDefault("--script", "cycle");
    string mode = options.GetValueOrDefault("--mode", "headless");
    if(options.ContainsKey("--new-game") && (options.ContainsKey("--load") || options.ContainsKey("--replay") || options.ContainsKey("--seed") || options.ContainsKey("--research-setup") ||
        script is not ("baseline" or "hybrid") || economics is null))throw new ArgumentException("--new-game OPTIONS requires new baseline/hybrid with --economy; no load/replay/seed/research-setup overrides");
    if (script is not ("cycle" or "recovery" or "development" or "labor" or "equipment" or "autonomous" or "market" or "pickup" or "delivery" or "capital-delivery" or "logistics" or "logistics-upgrade" or "own-storage" or "inbound" or "own-production" or "logistics-queue" or "capital-demand" or "elections" or "stopped-elections" or "physical-automation" or "participant-trade" or "food-chain" or "support" or "baseline" or "hybrid" or "model-safety" or "vnext-supported-fixture" or "storage-c1" or "demolition-c2" or "workshops-d1") || mode is not ("headless" or "paced"))
        throw new ArgumentException("Invalid script or mode");
    if (options.ContainsKey("--controllers") && (script is not ("autonomous" or "baseline" or "hybrid" or "model-safety") || options.ContainsKey("--load") || options.ContainsKey("--replay")))
        throw new ArgumentException("--controllers applies only to a new autonomous run");
    if ((options.ContainsKey("--model-config") || options.ContainsKey("--model-mode")) &&
        (options.ContainsKey("--replay") || !options.ContainsKey("--load") && script != "hybrid"))
        throw new ArgumentException("Model options require a live hybrid session; replay never creates a model runtime");
    string? modelStudyPolicy = options.GetValueOrDefault("--model-study");
    bool matchedChoice = options.ContainsKey("--matched-choice");
    bool rankedChoice = options.ContainsKey("--ranked-choice");
    if (rankedChoice && (!matchedChoice || options["--ranked-choice"] != "true") ||
        matchedChoice && (options["--matched-choice"] != "true" || modelStudyPolicy is null ||
        options.ContainsKey("--load") || !options.ContainsKey("--new-game") || options.ContainsKey("--checkpoint-interval")))
        throw new ArgumentException("Matched choice requires a continuous ordinary controlled model study");
    if (modelStudyPolicy is not null && (modelStudyPolicy is not ("stop" or "continue") || mode != "headless" ||
        options.GetValueOrDefault("--model-wait") != "true" || options.GetValueOrDefault("--model-mode") is not ("openai" or "ollama") ||
        options.ContainsKey("--replay") || !options.ContainsKey("--load") && script != "hybrid"))
        throw new ArgumentException("Model study requires a live headless hybrid run with --model-wait true, a provider and stop/continue policy");
    if (options.ContainsKey("--checkpoint-at") && !options.ContainsKey("--checkpoint"))
        throw new ArgumentException("--checkpoint-at requires --checkpoint");
    bool cancelCheckpoint = options.GetValueOrDefault("--checkpoint-on-cancel") == "true";
    if (cancelCheckpoint && !options.ContainsKey("--checkpoint")) throw new ArgumentException("--checkpoint-on-cancel requires --checkpoint");
    long? saveTick = options.TryGetValue("--checkpoint-at", out string? saveAt) ? long.Parse(saveAt, CultureInfo.InvariantCulture) : null;
    if (saveTick < 0) throw new ArgumentException("Checkpoint tick must be nonnegative");
    long? checkpointInterval = options.TryGetValue("--checkpoint-interval", out var interval)
        ? long.Parse(interval, NumberStyles.None, CultureInfo.InvariantCulture) : null;
    if (checkpointInterval is not null && (checkpointInterval is < 1 or > 1_000_000 ||
        saveTick.HasValue || !options.ContainsKey("--checkpoint") ||
        options.GetValueOrDefault("--profile") == "true" || options.ContainsKey("--replay") ||
        script is not ("autonomous" or "baseline" or "hybrid")))
        throw new ArgumentException("Periodic recovery requires a checkpoint path and an autonomous run without checkpoint-at, replay or profiling");
    long nextDue = Stopwatch.GetTimestamp();
    void Pace()
    {
        nextDue = checked(nextDue + Stopwatch.Frequency);
        long remaining = nextDue - Stopwatch.GetTimestamp();
        if (remaining > 0) Thread.Sleep(TimeSpan.FromSeconds((double)remaining / Stopwatch.Frequency));
    }
    var watch = Stopwatch.StartNew();
    OrdinaryGameResolution? ordinary=null;
    GameSession session;
    ScenarioDefinition definition;
    long? target = options.TryGetValue("--ticks", out string? ticks) ? long.Parse(ticks, CultureInfo.InvariantCulture) : null;
    RecordedCommand[]? tape = options.TryGetValue("--replay", out string? replayPath) ?
        File.ReadLines(replayPath).Select(line => JsonSerializer.Deserialize<RecordedCommand>(line, SimulationJson.Options)
            ?? throw new ArgumentException("Invalid command tape")).ToArray() : null;
    if(options.TryGetValue("--human-ballot",out var humanBallot) && humanBallot!="self")throw new ArgumentException("Only --human-ballot self is supported");
    var electionPolicy = ResearchElectionPolicy.Read(options, script);
    bool saved = false;
    string? recoveredPrimaryPath = null;
    if (!options.ContainsKey("--load") && (options.ContainsKey("--recovery-config") || options.ContainsKey("--recovery-seed")))
        throw new ArgumentException("Expected recovery identity requires --load");
    if (options.TryGetValue("--load", out string? loadPath))
    {
        if (options.ContainsKey("--seed") || options.ContainsKey("--scenario"))
            throw new ArgumentException("Loaded configuration/seed cannot be replaced; start a new scenario instead");
        bool recover = options.TryGetValue("--recover-backup", out string? recovery) && bool.Parse(recovery);
        var loaded = CheckpointStore.Load(loadPath, recover, mode == "paced" ? Pace : null);
        session = loaded.Session; definition = session.Engine.Configuration();
        if (requestedMode.HasValue && requestedMode != session.ResearchMode)
            throw new CheckpointException("ResearchModeMismatch");
        if (options.TryGetValue("--recovery-seed", out var recoverySeed) &&
            definition.Seed != ulong.Parse(recoverySeed, NumberStyles.None, CultureInfo.InvariantCulture))
            throw new CheckpointException("RecoverySeedMismatch");
        if (options.TryGetValue("--recovery-config", out var recoveryConfig) &&
            !string.Equals(recoveryConfig, session.Engine.ConfigHash, StringComparison.Ordinal))
            throw new CheckpointException("RecoveryConfigurationMismatch");
        models.Restore(session, options);
        if (loaded.UsedBackup)
        {
            recoveredPrimaryPath = Path.GetFullPath(loadPath);
            Console.WriteLine($"Recovered backup: {loaded.LoadedPath}; tick={session.Engine.Tick}");
        }
        target ??= session.PlaybackFinalTick ?? throw new ArgumentException("Load without a recorded plan requires --ticks FINAL_TICK");
        if (tape is not null)
        {
            if (session.PlaybackFinalTick.HasValue) throw new ArgumentException("Checkpoint already contains its recorded plan");
            var submitted = session.CommandTape.ToHashSet();
            session.ConfigurePlayback(tape.Where(c => c.SubmittedAtTick >= session.Engine.Tick && !submitted.Contains(c)).ToArray(), target.Value);
        }
        script = session.HasControllers ? "autonomous" : session.PlaybackLabel ?? "loaded-state";
        session.SetPaused(false); mode = "loaded-" + mode;
    }
    else
    {
        definition = RunArtifacts.LoadScenario(options.GetValueOrDefault("--scenario", script == "model-safety" ? "scenarios/model-safety.json" : script is "baseline" or "hybrid" ? "scenarios/baseline-economy.json" : script == "autonomous" ? "scenarios/autonomous-economy.json" : "scenarios/economic-cycle.json"),economics);
        if(options.TryGetValue("--new-game",out var newGamePath))
        {
            if(new FileInfo(newGamePath).Length>8192)throw new ArgumentException("New-game options too large");
            var gameOptions=OrdinaryGameOptions.Read(File.ReadAllText(newGamePath));
            VNextBalance? full=null;
            if(economics!.VNext is not null)
            { var read=VNextBalanceReader.Load(Path.Combine(Path.GetDirectoryName(economyPath!)!,"balance.b1.json"));if(!read.IsValid || read.Sha256!=economics.VNext.FullBalanceSha256)throw new ArgumentException("Full balance/profile mismatch");full=read.Balance; }
            var template = definition;
            ordinary=OrdinaryNewGame.Resolve(definition,economics!,gameOptions,vnextBalance:full);definition=ordinary.Scenario;
            if (options.TryGetValue("--controllers", out var path) &&
                AutonomousRun.ReadConfiguration(definition, path, ordinary).ResearchActors is { } actors)
            {
                bool opening = definition.Economy?.StartingSpecializations?.Opening is not null;
                var roster = ((opening ? gameOptions.SpecializationRoster : definition.StartingSpecializationRoster) ?? [])
                    .ToDictionary(r => r.ActorId);
                foreach (var a in actors.Where(a => a.Industry is not null))
                    roster[a.ActorId] = new(a.ActorId, a.Industry!);
                var assignments = roster.Values.OrderBy(r => r.ActorId).ToArray();
                definition = opening ? OrdinaryNewGame.Resolve(template, economics!,
                    gameOptions with { SpecializationRoster = assignments }, vnextBalance: full).Scenario :
                    definition with { StartingSpecializationRoster = assignments };
                ScenarioValidation.Validate(definition);
                ordinary = ordinary with { Scenario = definition };
            }
        }
        else if (economics is not null) definition = economics.Apply(definition);
        if(options.TryGetValue("--research-setup",out var setupPath))definition=ResearchObservation.ApplySetup(definition,setupPath);
        if (options.GetValueOrDefault("--validate-only", "false") == "true")
        {
            var validationSession = new GameSession(new SimulationEngine(definition));
            if (script == "hybrid") models.Configure(validationSession, definition, options.GetValueOrDefault("--controllers", "scenarios/baseline-controllers.json"), options, false, economics,ordinary,algorithmicHuman:electionPolicy?.AlgorithmicHuman == true);
            else AutonomousRun.Configure(validationSession, definition, options.GetValueOrDefault("--controllers", "scenarios/baseline-controllers.json"), economics: economics,ordinary:ordinary,algorithmicHuman:electionPolicy?.AlgorithmicHuman == true);
            electionPolicy?.Voter(definition);
            if (definition.Economy?.StartingSpecializations?.Opening is not null)
            {
                var preview = definition.StartingSpecializationRoster!.Select(a =>
                {
                    var pack = StartingSpecializations.Package(definition, a.ActorId, a.IndustryId);
                    return new { a.ActorId, a.IndustryId, pack.Competitors, pack.Percent, pack.ExtraUnits, pack.Item, a.Decision, kit = validationSession.Engine.ProvincialProgramOf(new(a.ActorId))?.Restricted };
                });
                Console.WriteLine("OPENING " + JsonSerializer.Serialize(preview, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            }
            Console.WriteLine($"Economy/scenario valid: {economics?.Id ?? definition.Id}"); return 0;
        }
        if (options.TryGetValue("--seed", out string? seed)) definition = definition with { Seed = ulong.Parse(seed, CultureInfo.InvariantCulture) };
        if (target.HasValue && tape is null && !saveTick.HasValue && script is not ("autonomous" or "baseline" or "hybrid" or "model-safety"))
            throw new ArgumentException("--ticks requires --load, --replay or checkpointed fixture playback");
        session = new(new SimulationEngine(definition), beforeStep: mode == "paced" ? Pace : null,
            researchMode: requestedMode ?? ResearchMode.Scientific);
        if (script is ("autonomous" or "baseline" or "hybrid" or "model-safety") && tape is null)
        {
            string controllers = options.GetValueOrDefault("--controllers", script == "autonomous" ? "scenarios/autonomous-controllers.json" : "scenarios/baseline-controllers.json");
            long horizon = script is "hybrid" or "model-safety" ? models.Configure(session, definition, controllers, options, script == "model-safety", economics,ordinary,algorithmicHuman:electionPolicy?.AlgorithmicHuman == true)
                : AutonomousRun.Configure(session, definition, controllers, economics: economics, selfBallots: options.GetValueOrDefault("--human-ballot")=="self",ordinary:ordinary,algorithmicHuman:electionPolicy?.AlgorithmicHuman == true);
            if(definition.Elections?.PauseForBallots==true && options.GetValueOrDefault("--human-ballot")!="self" && electionPolicy is null)
                throw new ArgumentException("Frozen elections require an explicit --human-ballot self policy in headless runs");
            target ??= horizon;
            if (script == "model-safety") { target = options.ContainsKey("--ticks") ? target : 60; mode = "ControlledFakeS7"; }
            // Выключенная модель остаётся тем же headless/paced, что и baseline.
            // LiveHeadlessStress и Realtime обозначают только включённый runtime.
            if (script == "hybrid" && options.GetValueOrDefault("--model-mode", "off") != "off")
                mode = mode == "paced" ? "Realtime" : "LiveHeadlessStress";
        }
        else if (tape is not null || saveTick.HasValue)
        {
            if (tape is null)
            {
                // Existing fixture scripts are synchronous. Record their complete plan before checkpointed playback.
                var recording = new GameSession(new SimulationEngine(definition));
                RunScript(recording, definition, script); tape = recording.CommandTape; target ??= recording.Engine.Tick;
            }
            if (!target.HasValue) throw new ArgumentException("Replay requires --ticks FINAL_TICK");
            session.ConfigurePlayback(tape, target.Value, script); mode = "recorded-" + mode;
        }
    }
    if(options.TryGetValue("--research-modifications",out var researchPath))
    {
        if(tape is null || options.ContainsKey("--load") || new FileInfo(researchPath).Length>1024*1024)throw new ArgumentException("Research modifications require a fresh replay and at most 1MiB of audit data");
        session.ConfigureElectionAuditPlayback(JsonSerializer.Deserialize<ResearchModification[]>(File.ReadAllText(researchPath),SimulationJson.Options)??throw new ArgumentException("InvalidResearchReplay"));
    }
    var researchVoter = electionPolicy?.Voter(definition);
    session.IndexedHistory = indexed;
    if (compressControllerTurns) session.UseCompactControllerHistory();
    if (options.ContainsKey("--load") && researchVoter is { } restoredVoter &&
        session.ControllerStates.Any(c => c.Actor == restoredVoter) != electionPolicy!.AlgorithmicHuman)
        throw new ArgumentException("The research human policy does not match the checkpoint controllers");
    session.Engine.ValidationWorkers = ExecutionBudget.Workers(
        int.TryParse(Environment.GetEnvironmentVariable("DELSK_WORKERS"),out var requestedWorkers) ? requestedWorkers : 1);
    // Один рабочий слот отводим чтению готовых байтов, остальные остаются Core.
    int workers = session.Engine.ValidationWorkers;
    session.PipelineHashes = session.PerTickHashes && workers >= 2 && indexed;
    if (session.PipelineHashes) session.Engine.ValidationWorkers = ExecutionBudget.Workers(workers - 1);
    double startupMilliseconds=watch.Elapsed.TotalMilliseconds;
    long profileWindowStart = session.Engine.Tick;
    long profileWindowTimestamp = Stopwatch.GetTimestamp();
    var phaseSamples = new List<object>();
    var minAvailable = new Dictionary<long,long>();
    var profileWindows = new List<(long From, long To, double Milliseconds)>();
    var observationProfile = hostProfile ? new ObservationProfile(session.Engine) : null;
    if(hostProfile)
    {
        session.Measurements=new SessionMeasurements { Detailed = true };
        void Liquidity(WorldView w)
        {
            foreach (var actor in w.Participants)
                foreach (var account in w.Accounts)
                    if (account.Id==actor.AccountId)
                    {
                        long id=actor.Id.Value;
                        minAvailable[id]=Math.Min(minAvailable.GetValueOrDefault(id,long.MaxValue),account.AvailableMinor);
                        break;
                    }
        }
        Liquidity(session.Engine.Inspect());
        session.StateSampled+=Liquidity;
        session.VisitControllers(c =>
        {
            if (c is not EntrepreneurController entrepreneur) return;
            var marks = new Stack<SessionMeasurements.Mark>();
            entrepreneur.Phase = (phase, start) =>
            {
                if (start) marks.Push(session.Measurements.Start());
                else session.Measurements.End("v2-"+phase, marks.Pop());
            };
        });
        var stepMark = session.Measurements.Start();
        session.Engine.StepPhaseBoundary += phase =>
        {
            if (phase >= 0) session.Measurements.End("step-" + phase, stepMark);
            stepMark = session.Measurements.Start();
        };
        var invariantMark=session.Measurements.Start();var invariantOpen=false;
        session.Engine.InvariantBoundary+=name=>
        {
            if(name=="$begin")
            {
                invariantMark=session.Measurements.Start();invariantOpen=true;return;
            }
            if(!invariantOpen)return;
            session.Measurements.End("invariant-"+name,invariantMark);
            invariantMark=session.Measurements.Start();
        };
    }
    else if (indexed) session.Measurements = new SessionMeasurements();
    bool observe=options.GetValueOrDefault("--research")=="true";
    bool waitForModel=options.GetValueOrDefault("--model-wait")=="true";
    long? measurementTick = options.TryGetValue("--measurement-tick", out var rawMeasurement)
        ? long.Parse(rawMeasurement, CultureInfo.InvariantCulture) : null;
    if (measurementTick is { } point && (target is null || point < 0 || point > target))
        throw new ArgumentException("Measurement tick must be within the declared horizon");
    bool economySample=options.GetValueOrDefault("--economy-sample")=="true" || measurementTick.HasValue;
    string journalMode=DecisionJournal.Mode(options);
    bool economyDiagnostics = options.GetValueOrDefault("--economy-diagnostics") == "true";
    if((observe || economySample || economyDiagnostics) && (target is null || options.GetValueOrDefault("--profile")=="true"))throw new ArgumentException("Research recording requires --ticks and no --profile");
    bool resumedResearch=loadPath is not null && (economyDiagnostics || journalMode!="off");
    if (ordinary is not null || resumedResearch)
    {
        // При загрузке профиль с диска не подмешивается. Показываем правила из
        // сохранённого мира и настройки, без архива приватной памяти контроллера.
        object PublicSettings(ControllerCheckpoint c)
        {
            var state=JsonSerializer.Deserialize<JsonElement>(c.StateJson);
            if (!resumedResearch) return state;
            return state.ValueKind==JsonValueKind.Object && state.TryGetProperty("settings",out var settings)
                ? new {Settings=settings} : new {};
        }
        var applied = new List<ControllerCheckpoint>();
        var entrepreneurFlags=new Dictionary<long,object>();
        session.VisitControllers(c =>
        {
            applied.Add(c.Capture());
            if(c is EntrepreneurController v)
            {
                var m=v.Memory;
                entrepreneurFlags.Add(c.Actor.Value,new
                {
                    AnnouncedRetail=m.Trade?.AnnouncedRetail??false,LimitSurplus=m.Trade?.LimitSurplus??false,
                    Specialize=m.Trade?.Specialize??false,SeparateTrips=m.Trade?.SeparateTrips??false,
                    PickupPolicy=m.Portfolio?.PickupPolicy,m.Integration,CityStrategy=m.Portfolio?.CityStrategy,EfficiencyStage=m.Portfolio?.EfficiencyStage,
                    MarketStyle=m.Market?.Style,Forecast=m.Forecast?.Settings
                });
            }
        });
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory, "resolved-settings.json"), JsonSerializer.Serialize(new
        {
            ResearchMode = session.ModeId, session.PerTickHashes,
            definition.Seed, Horizon = target, definition.StartingSpecializationRoster, definition.Population,
            definition.Labor, MovementSpeedMultiplier = (definition.Economy?.Movement?.Percent??100)/100m,
            MovementModel=session.Engine.EconomyRules.NonBlockingTraffic?"nonblocking":"dynamic",
            Migration=session.Engine.EconomyRules.Industry?.City?.Policy?.Migration??false,
            CityPolicy=session.Engine.EconomyRules.Industry?.City?.Policy,
            StartingCartMinor=session.Engine.EconomyRules.Industry?.City?.Policy?.Development?.StartingCart==true
                ? session.Engine.EconomyRules.EnterpriseSupply!.CartPriceMinor : 0,
            DecisionJournal=journalMode,EntrepreneurFlags=entrepreneurFlags,
            Economy = economics, definition.EconomyProfileId,
            EffectiveEconomy=resumedResearch?definition.Economy:null,
            Controllers = applied.Select(c => new
            {
                c.Kind, c.Version, ActorId=c.Actor.Value, State = PublicSettings(c)
            })
        }, SimulationJson.Options));
    }
    using var diagnostics = economyDiagnostics ? new EconomyDiagnostics(session, directory, options.GetValueOrDefault("--load")) : null;
    using var candidateTrace = CandidateTrace.Configure(options,session,directory,target);
    using var journal=journalMode=="off"?null:new DecisionJournal(session,directory,journalMode,diagnostics,options.GetValueOrDefault("--load"));
    models.Observe(journal);
    using var observer=observe?new ResearchObservation(directory,session,definition,target!.Value):null;
    using var progress=options.GetValueOrDefault("--progress")=="true"?new RunProgress(directory,session,target??definition.MaxTicks,definition.Seed,()=>models.QueueStatus,checkpointInterval ?? 0) {StrategyDecisions=()=>models.StrategyDecisions}:null;
    if (progress is not null && models.AppliedConfiguration is { } configuration)
        File.WriteAllText(Path.Combine(directory, "resolved-model.json"), JsonSerializer.Serialize(configuration, SimulationJson.Options));
    var samples=economySample?new EconomySamples(directory,session,measurementTick,session.Engine.EconomyRules.FreeTrade?diagnostics?.Owners:null,diagnostics):null;
    bool observeHybrid=!models.Strategic&&script=="hybrid"&&progress!=null&&definition.Economy?.Industry?.Automation==true;
    var modelStudy = modelStudyPolicy is null && !observeHybrid ? null :
        new ModelStudy(session, directory, modelStudyPolicy??"continue",
            rankedChoice ? "ranked-control" : options.GetValueOrDefault("--model-mode","unknown"));
    if (modelStudy is not null) session.ControllerDecided += modelStudy.Observe;
    var inspection = InspectionCheckpoints.Configure(options, session, target, directory);
    if (inspection is not null) inspection.Progress = progress;
    if(models.Strategic)mode=models.Timing;
    if(waitForModel)mode="ResearchWaitAtDecision-v1";
    string failureKind = "simulation";
    long? lastCheckpointTick = null;
    Task<int>? pendingSave=null;
    long pendingTick=0;
    int skipped=0;
    Stopwatch? saving=null;
    int failures=0;
    string stage="simulation";
    long committed=session.Engine.Tick;
    void Warn(Exception ex,long tick,string operation)
    {
        string code=ex is CheckpointException c?c.ReasonCode:ex.GetType().Name;
        if (++failures>=3 || code is "CheckpointTooLarge" or "CheckpointValueTooLarge") checkpointInterval=null;
        progress?.NoteFault(RunFault.Describe(ex,operation,tick,checkpointInterval is null));
        progress?.NoteCheckpointWarning(code);
        Console.Error.WriteLine($"Periodic recovery failed at t{tick} ({operation}): {code}, disabled={checkpointInterval is null}");
    }
    void FinishRecovery(bool wait)
    {
        if(pendingSave==null||!wait&&!pendingSave.IsCompleted)return;
        var task=pendingSave;
        pendingSave=null;
        string previousStage=stage;
        stage="publish";
        string path=Path.GetFullPath(options["--checkpoint"]);
        try
        {
            int bytes=task.GetAwaiter().GetResult();
            saved=true;
            progress?.NoteCheckpoint(pendingTick,path,saving!.ElapsedMilliseconds);
            diagnostics?.PruneRecovery(path,pendingTick,lastCheckpointTick);
            if(journal!=null) DecisionJournal.Prune(path,pendingTick,lastCheckpointTick);
            lastCheckpointTick=pendingTick;
            failures=0;
            File.AppendAllText(Path.Combine(directory,"recovery-times.jsonl"),
                JsonSerializer.Serialize(new{tick=pendingTick,bytes,elapsedMs=saving!.ElapsedMilliseconds,skipped})+"\n");
        }
        catch(Exception ex) when(RunFault.IsStorageFault(ex)) { Warn(ex,pendingTick,"publish"); }
        stage=previousStage;
    }
    try
    {
        if (modelStudy is not null && modelStudyPolicy!=null)
        {
            progress?.Write(true, "model-preflight");
            modelStudy.Availability = await models.Availability();
            if (modelStudy.Availability != "Available" && (modelStudyPolicy == "stop" || matchedChoice))
                throw new ModelStudyFailure("model-unavailable", modelStudy.Availability, "Model preflight: " + modelStudy.Availability);
        }
        inspection?.Capture();
        if (saveTick.HasValue)
        {
            if (saveTick.Value < session.Engine.Tick) throw new ArgumentException("Checkpoint tick precedes loaded tick");
            if (saveTick.Value == session.Engine.Tick) Save(session);
            session.TickCompleted += s =>
            {
                if (s.Engine.Tick != saveTick.Value) return;
                if (!s.Engine.WaitingForBallots) committed=s.Engine.Tick;
                Save(s);
            };
        }
        if (script == "model-safety" && session.HasControllers) await models.RunSafety(session, target!.Value);
        else if (options.GetValueOrDefault("--profile", "false") == "true")
        {
            if (mode != "headless" || script is not ("baseline" or "autonomous") || target is null || saveTick.HasValue)
                throw new ArgumentException("--profile true requires a new headless baseline/autonomous run without checkpoint-at");
            var profile = SessionProfiler.Run(session,target.Value,c=>c.Kind==SelfBallotController.Kind ? SelfBallotController.Restore(c) : AlgorithmPolicies.Restore(c));
            Directory.CreateDirectory(directory);
            File.WriteAllText(Path.Combine(directory,"profile.json"),JsonSerializer.Serialize(profile,new JsonSerializerOptions(SimulationJson.Options) {WriteIndented=true}));
        }
        else if (target.HasValue)
        {
            while(session.Engine.Tick<target.Value)
            {
                FinishRecovery(false);
                Boundary("running");
                while(waitForModel && session.WaitingForModel)
                {
                    Boundary("waiting-model");
                    models.ProgressWaiting();observer?.Progress("waiting-model");progress?.Write(true,"waiting-model");await Task.Delay(20);
                }
                progress?.Write(false,"running");
                if (researchVoter is { } voter) await ResolveElection(voter);
                if (models.Strategic && !session.Engine.WaitingForBallots)
                {
                    stage="strategy";
                    await models.BeforeStep(() => { Boundary("waiting-model"); progress?.Write(true,"waiting-model"); });
                }
                stage="step";
                long prior=session.Engine.Tick;session.Step();progress?.Commit();
                stage="sample";
                if (!session.Engine.WaitingForBallots) committed=session.Engine.Tick;
                if (researchVoter is null && !measurementTick.HasValue) samples?.Maybe();
                progress?.Write(false,session.Engine.WaitingForBallots?"voting":"running");
                modelStudy?.CheckFallback();
                if (researchVoter is { } currentVoter) await ResolveElection(currentVoter);
                else if(session.Engine.WaitingForBallots)
                {
                    if(!session.HasControllers && (session.PlaybackFinalTick is null || prior==session.Engine.Tick))throw new InvalidOperationException("ElectionWaitingForBallots");
                    if(session.HasControllers) {session.PumpVoting();if(session.Engine.WaitingForBallots)Thread.Sleep(1);}
                }
                if (!session.Engine.WaitingForBallots) committed=session.Engine.Tick;
                if (researchVoter is not null || measurementTick.HasValue) samples?.Maybe();
                if (checkpointInterval is { } every && session.Engine.Tick > prior && session.Engine.Tick < target.Value &&
                    session.Engine.Tick % every == 0 && !session.Engine.WaitingForBallots)
                {
                    try
                    {
                        stage="checkpoint";
                        if(pendingSave!=null)skipped++;
                        else if(definition.Economy?.Industry?.Automation==true&&!saveTick.HasValue)
                        {
                            string path=Path.GetFullPath(options["--checkpoint"]);
                            saving=Stopwatch.StartNew();
                            progress?.Write(true,"checkpointing");
                            Measure("save-diagnostics",()=>diagnostics?.CaptureRecovery(path));
                            if(journal!=null) Measure("save-journal",()=>journal.Capture(path));
                            pendingTick=session.Engine.Tick;
                            pendingSave=CheckpointStore.SaveRecoveryAsync(session,path,
                                string.Equals(path,recoveredPrimaryPath,OperatingSystem.IsWindows()?StringComparison.OrdinalIgnoreCase:StringComparison.Ordinal));
                        }
                        else Save(session);
                    }
                    catch (Exception ex) when (RunFault.IsStorageFault(ex)) { Warn(ex,session.Engine.Tick,"prepare"); }
                }
                stage="recording";
                if(observer is not null && !session.Engine.WaitingForBallots && session.Engine.Tick<target.Value)Measure("recording", observer.Capture);
                if (inspection is not null) Measure("inspection-checkpoint", () => inspection.Capture());
                string phase=session.Engine.WaitingForBallots?"voting":"running";
                observer?.Progress(phase);progress?.Write(false,phase);
                // Короткое окно детализации без истории на каждый тик.
                if (hostProfile && session.Engine.Tick > prior && phaseSamples.Count < 100 && session.Engine.Tick % 10 == 0)
                    phaseSamples.Add(new { session.Engine.Tick, Totals = session.Measurements!.Capture()
                        .Where(x => !x.Key.StartsWith("field-", StringComparison.Ordinal))
                        .ToDictionary(x => x.Key, x => Math.Round(x.Value.Milliseconds, 3)) });
                if (hostProfile && session.Engine.Tick - profileWindowStart >= 100) FinishProfileWindow();
            }
            session.CompleteSample();
            session.AdvanceTo(target.Value); // Submit replay inputs at the final voting boundary first.
            while(session.Engine.WaitingForBallots)
            {
                if(!session.HasControllers)throw new InvalidOperationException("ElectionWaitingForBallots");
                Boundary("voting");models.ProgressWaiting();session.PumpVoting();observer?.Progress("voting");Thread.Sleep(10);
            }
            if (observer is not null) Measure("recording", observer.CaptureFinal); // Include recorded inputs at the final barrier.
        }
        else RunScript(session, definition, script);
        FinishRecovery(true);
        // Research profiles may deliberately eliminate profitable production. Fixed fixture targets are not economic rules.
        if (definition.EconomyProfileId is null) BaselineValidation.Check(session,definition);
        modelStudy?.CheckFallback();
        if (modelStudyPolicy == "stop" || matchedChoice) modelStudy?.RequireAppliedDecision();
        if (saveTick.HasValue && !saved) throw new ArgumentException("Checkpoint tick was not reached");
        if (!saveTick.HasValue && !cancelCheckpoint && !options.ContainsKey("--checkpoint-interval") && options.ContainsKey("--checkpoint")) Save(session);
        stage=failureKind = "export";
        progress?.Commit();
        progress?.Write(true,"preparing");
        samples?.Finish();
        await models.Stop("RunCompleted");
        if (inspection is not null) Measure("inspection-checkpoint", () => inspection.Capture(final: true));
        progress?.Write(true,"exporting");
        observer?.Progress("exporting");
        if (modelStudy is not null) Measure("model-journal", () => modelStudy.Write("completed"));
        watch.Stop(); var exportWatch=Stopwatch.StartNew(); RunArtifacts.Export(session, definition, directory, mode, script, watch.Elapsed.TotalMilliseconds, modelMetadata: models.Metadata, economyProvenance: economics?.VNext is { } provenance ? new { Metadata=provenance, ProfileFileSha256=VNextBalanceReader.Digest(economyBytes!), ResolvedConfigHash=session.Engine.ConfigHash } : null,startupMilliseconds:startupMilliseconds,compressControllerTurns:compressControllerTurns,strategic:models.Strategic);
        exportWatch.Stop(); progress?.NoteExport(exportWatch.Elapsed.TotalMilliseconds); WriteHostProfile(exportWatch.Elapsed.TotalMilliseconds);
        diagnostics?.Write("succeeded");
        if (economics is not null)
            File.WriteAllText(Path.Combine(directory,"economy-profile.json"),JsonSerializer.Serialize(economics,new JsonSerializerOptions(SimulationJson.Options) {WriteIndented = true}));
    }
    catch (ResearchCancelledException stop)
    {
        FinishRecovery(true);
        string status = stop.Limit ? "timeout" : "cancelled";
        string code = stop.Limit ? "RunTimeLimit" : "ResearcherCancelled";
        string reason = stop.Limit ? "Active time limit reached" : "Researcher cancelled between steps";
        progress?.Finish("stopping", status, code, reason);
        await models.Stop("RunCancelled");
        if (inspection is not null) Measure("inspection-checkpoint", () => inspection.Capture(final: true));
        if (cancelCheckpoint)
        {
            try { Save(session); }
            catch (Exception ex) when (RunFault.IsStorageFault(ex))
            {
                progress?.NoteFault(RunFault.Describe(ex,"cancel",session.Engine.Tick,false));
                progress?.NoteCheckpointWarning(ex is CheckpointException failure ? failure.ReasonCode : ex.GetType().Name);
                Console.Error.WriteLine("Checkpoint was not updated on cancellation: " + ex.GetType().Name);
            }
        }
        watch.Stop();samples?.Finish();Measure("recording", () => observer?.CaptureFinal());observer?.Progress("exporting");progress?.Write(true,"exporting");
        WriteHostProfile();modelStudy?.Write(status);
        var partialExport = Stopwatch.StartNew();
        RunArtifacts.Export(session,definition,directory,mode,script,watch.Elapsed.TotalMilliseconds,status,reason,models.Metadata,compressControllerTurns:compressControllerTurns,strategic:models.Strategic);
        progress?.NoteExport(partialExport.Elapsed.TotalMilliseconds);
        diagnostics?.Write(status);
        observer?.Progress(status);
        progress?.Finish(status, status, code, reason);
        return stop.Limit ? 124 : 2;
    }
    catch (Exception ex)
    {
        // Даже при повторной ошибке записываем первичную причину.
        string failedStage=stage;
        try { FinishRecovery(true); }
        catch (Exception secondary) { Console.Error.WriteLine("Secondary recovery: "+secondary.GetType().Name); }
        var studyFailure = ex as ModelStudyFailure;
        string kind = studyFailure?.Kind ?? failureKind;
        string code = studyFailure?.Code ?? (ex is CheckpointException checkpoint ? checkpoint.ReasonCode : ex.GetType().Name);
        void Partial(Action action)
        {
            try { action(); }
            catch (Exception secondary) { Console.Error.WriteLine("Secondary export: "+secondary.GetType().Name); }
        }
        bool completeBoundary=committed==session.Engine.Tick && !session.Engine.WaitingForBallots && failedStage!="step";
        if (completeBoundary) Partial(()=>samples?.Finish());
        var fault=RunFault.Describe(ex,failedStage,session.Engine.Tick,false);
        long? verified=progress is null ? lastCheckpointTick : progress.VerifiedTick;
        Partial(()=>progress?.Finish("failed", kind, code, studyFailure?.Message ?? code));
        Partial(()=>File.WriteAllText(Path.Combine(directory,"run-failure.json"), JsonSerializer.Serialize(new
        {
            ResearchMode = session.ModeId, session.PerTickHashes, FinalHashStatus = SampleHashStatus.Unavailable,
            Fault=fault, Executed=session.Engine.Tick, Confirmed=committed, EconomyTick=samples?.LastTick,
            DiagnosticsTick=diagnostics?.ObservedThrough, RecoveryTick=verified,
            CanResume=verified is not null, Target=target
        },SimulationJson.Options)));
        try { await models.Stop("RunFailed"); }
        catch (Exception secondary) { Console.Error.WriteLine("Secondary shutdown: "+secondary.GetType().Name); }
        Partial(()=>observer?.Progress("failed"));
        watch.Stop();
        Partial(()=>modelStudy?.Write("failed",studyFailure?.Message ?? code));
        Partial(()=>WriteHostProfile());
        if (completeBoundary)
        {
            Partial(()=>diagnostics?.Write("failed"));
            if (failureKind!="export")
                Partial(()=>RunArtifacts.Export(session, definition, directory, mode, script,
                    watch.Elapsed.TotalMilliseconds,"failed",code,models.Metadata,compressControllerTurns:compressControllerTurns,strategic:models.Strategic));
        }
        throw;
    }
    observer?.Progress("completed");progress?.Write(true,"completed");
    progress?.Close();
    Console.WriteLine(JsonSerializer.Serialize(new { Status = "succeeded", Tick = session.Engine.Tick,
        StateHash = session.Engine.ComputeStateHash(), Output = Path.GetFullPath(directory), CheckpointSaved = saved }, SimulationJson.Options));
    return 0;
    void Boundary(string phase)
    {
        bool paused = false;
        void Pause() { paused = true; progress?.Write(true, "paused"); }
        if (observer is not null) observer.Boundary(Pause);
        else HostControl.Boundary(directory, Pause);
        if (paused) progress?.Write(true, phase);
    }
    void Measure(string name, Action action)
    {
        var mark = session.Measurements?.Start() ?? default;
        try { action(); }
        finally { session.Measurements?.End(name, mark); }
    }
    async Task ResolveElection(ParticipantId voter)
    {
        while (!electionPolicy!.ResolveBoundary(session, voter, target!.Value, waitForModel))
        {
            modelStudy?.CheckFallback();
            Boundary("waiting-model");
            models.ProgressWaiting();
            observer?.Progress("waiting-model");
            progress?.Write(true, "waiting-model");
            await Task.Delay(20);
        }
        progress?.Commit();
        progress?.Write(false, "running");
        modelStudy?.CheckFallback();
    }
    void Save(GameSession s)
    {
        string previousStage=stage;
        stage="checkpoint";
        string path = Path.GetFullPath(options["--checkpoint"]);
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        progress?.Write(true, "checkpointing");
        var mark = session.Measurements?.Start() ?? default;
        var elapsed = Stopwatch.StartNew();
        diagnostics?.CaptureRecovery(path);
        journal?.Capture(path);
        bool damaged = string.Equals(path, recoveredPrimaryPath, comparison);
        if (indexed && !saveTick.HasValue) CheckpointStore.SaveRecoveryAsync(s,path,damaged).GetAwaiter().GetResult();
        else CheckpointStore.Save(s, path, preserveDamagedMain:damaged);
        saved = true;
        session.Measurements?.End("checkpoint", mark);
        progress?.NoteCheckpoint(s.Engine.Tick, path,elapsed.ElapsedMilliseconds);
        diagnostics?.PruneRecovery(path, s.Engine.Tick, lastCheckpointTick);
        lastCheckpointTick = s.Engine.Tick;
        failures=0;
        stage=previousStage;
    }
    void WriteHostProfile(double? exportMilliseconds=null)
    {
        if(!hostProfile || session.Measurements is not {} measured)return;
        FinishProfileWindow();
        using var process = Process.GetCurrentProcess();
        if (session.PerTickHashes) session.ProfileHashSections();
        var phases=measured.Capture().OrderByDescending(pair=>pair.Value.Milliseconds).Select(pair=>new
        {
            Phase=pair.Key,pair.Value.Calls,Milliseconds=Math.Round(pair.Value.Milliseconds,3),pair.Value.AllocatedBytes
        });
        Directory.CreateDirectory(directory);
        File.WriteAllText(Path.Combine(directory,"host-profile.json"),JsonSerializer.Serialize(new
        {
            ResearchMode = session.ModeId, session.PerTickHashes,
            Scope="Host timings around Step and invariant sections. Absent from the world hash and from economic totals.",
            Tick=session.Engine.Tick,ExportMilliseconds=exportMilliseconds,Phases=phases, Distributions=measured.Distribution(), MinAvailable=minAvailable,
            Observations = observationProfile?.Capture(), Counters = measured.Counters, PhaseSamples = phaseSamples,
            PeakWorkingSetBytes = process.PeakWorkingSet64,
            Windows = profileWindows.Select(w => new { w.From, w.To, w.Milliseconds,
                TicksPerSecond = (w.To - w.From) * 1000 / w.Milliseconds })
        },new JsonSerializerOptions(SimulationJson.Options){WriteIndented=true}));
    }
    void FinishProfileWindow()
    {
        long to = session.Engine.Tick;
        if (to == profileWindowStart) return;
        long now = Stopwatch.GetTimestamp();
        profileWindows.Add((profileWindowStart, to, Stopwatch.GetElapsedTime(profileWindowTimestamp, now).TotalMilliseconds));
        profileWindowStart = to;
        profileWindowTimestamp = now;
    }
    static void RunScript(GameSession s, ScenarioDefinition d, string script)
    {
        if(script=="workshops-d1") ScriptedScenarios.WorkshopsD1(s,d);
        else if(script=="demolition-c2") ScriptedScenarios.DemolitionC2(s,d);
        else if(script=="storage-c1")ScriptedScenarios.StorageC1(s,d);
        else if (script == "vnext-supported-fixture") ScriptedScenarios.VNextSupportedProduction(s,d);
        else if (script == "cycle") ScriptedScenarios.EconomicCycle(s, d);
        else if (script == "recovery") ScriptedScenarios.ZeroCashRecovery(s, d);
        else if (script == "development") ScriptedScenarios.Development(s, d);
        else if (script == "labor") ScriptedScenarios.LaborDynamics(s, d);
        else if (script == "logistics") ScriptedScenarios.LogisticsCycle(s, d);
        else if (script == "own-storage") ScriptedScenarios.OwnStorageCycle(s, d);
        else if (script == "own-production") ScriptedScenarios.OwnProductionCycle(s, d);
        else if (script == "logistics-queue") ScriptedScenarios.LogisticsQueueCycle(s, d);
        else if (script == "support") ScriptedScenarios.SupportCycle(s, d);
        else if(script=="food-chain")ScriptedScenarios.FoodChain(s,d);
        else if(script=="participant-trade")ScriptedScenarios.ParticipantTrade(s,d);
        else if(script=="physical-automation")ScriptedScenarios.PhysicalAutomation(s,d);
        else if (script == "stopped-elections") ScriptedScenarios.StoppedElections(s,d);
        else if (script == "elections") ScriptedScenarios.ElectionsCycle(s, d);
        else if (script == "capital-demand") ScriptedScenarios.CapitalDemandCycle(s, d);
        else if (script == "inbound") ScriptedScenarios.InboundCycle(s, d);
        else if (script == "logistics-upgrade") ScriptedScenarios.LogisticsUpgradeCycle(s, d);
        else if (script is "delivery" or "capital-delivery" or "logistics") ScriptedScenarios.DeliveryLifecycle(s, d, script == "capital-delivery");
        else if (script == "pickup") ScriptedScenarios.PickupLifecycle(s, d);
        else if (script == "market") ScriptedScenarios.MarketWindow(s, d);
        else ScriptedScenarios.EquipmentCycle(s, d);
    }
}
catch (Exception ex) { Console.Error.WriteLine($"{ex.GetType().Name}: {ex.Message}"); return 1; }
