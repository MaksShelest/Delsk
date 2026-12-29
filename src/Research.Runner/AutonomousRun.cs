using System.Text.Json;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;

internal static class AutonomousRun
{
    public static long Configure(GameSession session, ScenarioDefinition scenario, string path, Func<AlgorithmicController, IController>? decorate = null, EconomyProfile? economics = null, bool selfBallots = false, OrdinaryGameResolution? ordinary = null, bool algorithmicHuman = false)
    {
        var config = ReadConfiguration(scenario, path, ordinary);
        if (algorithmicHuman)
        {
            var assignment = scenario.StartingSpecializationRoster?.FirstOrDefault(p => p.ActorId == config.HumanActorId);
            var settings = config.Npcs[0] with { ActorId = config.HumanActorId, ProductionPolicy = null,
                PreferredInput = StartingSpecializations.ForProgram(assignment?.IndustryId)?.InputItem ?? config.Npcs[0].PreferredInput };
            config = config with { Npcs = [..config.Npcs, settings] };
        }
        if (economics is not null) config = config with { Npcs = config.Npcs.Select(n => AlgorithmicController.WithEconomy(n, economics.Npc)).ToArray() };
        if (config.ResearchActors is { } actors)
        {
            if (decorate is null && actors.Any(a => a.Template == "Medium+LLM"))
                throw new ArgumentException("Medium + LLM требует гибридного режима");
            if (ordinary is null || !actors.Select(a => a.ActorId).Order().SequenceEqual(ordinary.Controllers.Select(a => a.ActorId).Order()))
                throw new ArgumentException("Research actors must cover every NPC exactly once");
            config = config with { Npcs = config.Npcs.Select(n => n.ActorId == config.HumanActorId ? n :
                actors.Single(a => a.ActorId == n.ActorId).Resolve(n)).ToArray() };
            if (config.Npcs.Any(n => !AutonomousConfiguration.HasInput(scenario,n)))
                throw new ArgumentException("Preferred input unavailable on map");
        }
        if (!algorithmicHuman && EntrepreneurController.IsEntrepreneur(config.Generations?.GetValueOrDefault(config.HumanActorId)))
            throw new ArgumentException("V2 requires an algorithmic player");
        IController Create(ControllerSettings settings)
        {
            var n = settings with { HumanActorId = config.HumanActorId };
            var generation=config.Generations?.GetValueOrDefault(n.ActorId);
            if (config.Commerce?.PickupPolicy is {} pickup &&
                (pickup!="bid-v1" || generation is not ("V18" or "V19" or "V20") || !config.Commerce.Direct || !config.Commerce.Preorders))
                throw new ArgumentException("Для переговоров о самовывозе нужны V18, V19 или V20, прямые сделки и предварительные заказы");
            if (EntrepreneurController.IsEntrepreneur(generation))
            {
                if (config.ResearchActors?.Any(a => a.ActorId == n.ActorId && a.Template == "Medium+LLM") == true)
                    throw new ArgumentException("Hybrid V1 requires the classic controller");
                if (generation is "V18" or "V19" or "V20" && !CapacityEconomy.Contains(scenario.EconomyProfileId) && scenario.EconomyProfileId is not (DevelopmentEconomy.ProfileId or SupplyBufferEconomy.ProfileId))
                    throw new ArgumentException($"Для {generation} выберите экономику 1.21, 1.22 или 1.23");
                if (generation=="V17" && scenario.EconomyProfileId!=StableCityEconomy.ProfileId)
                    throw new ArgumentException("Для V17 выберите экономику 1.20");
                if (generation=="V16" && scenario.Economy?.Workshops?.IndustrialPace!=5)
                    throw new ArgumentException("Для V16 выберите экономику 1.19");
                if (generation is "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20" && scenario.Economy?.Industry?.City?.Policy?.Development==null)
                    throw new ArgumentException($"Для {generation} выберите экономику 1.18");
                if (generation is "V11" or "V12" or "V13" && scenario.Economy?.Industry?.Supply?.Living==null)
                    throw new ArgumentException("Для V11, V12 и V13 выберите экономику 1.16–1.18");
                if (generation=="V10Plan" && scenario.NewGame?.PreparedSupply!=true)
                    throw new ArgumentException("Согласованный план требует подготовленного города");
                if (EntrepreneurController.Integrated(generation) && scenario.Economy?.Industry?.Supply==null)
                    throw new ArgumentException("Варианты снабжения V9 требуют профиля 1.15 с оптом");
                if (EntrepreneurController.Integrated(generation) || generation is "V6" or "V7" or "V8" or "V9")
                {
                    if (scenario.Economy?.CommerceVersion!=1) throw new ArgumentException("Для V6–V9 включите commerceVersion=1");
                    if (config.Commerce is {} market)
                        n=n with {NegotiationsEnabled=market.Direct,FutureContractsEnabled=market.Preorders};
                }
                var controller=new EntrepreneurController(n,generation!,config.MarketStyles?.GetValueOrDefault(n.ActorId),config.Commerce?.Forecast);
                if (controller.Memory.Portfolio is {} portfolio)
                {
                    portfolio.PickupPolicy=config.Commerce?.PickupPolicy;
                    if (generation=="V14") portfolio.CityStrategy=config.CityStrategy??"H";
                    else if (generation=="V15") portfolio.EfficiencyStage=config.EfficiencyStage??"G";
                    else portfolio.Stage=config.BusinessStage??"G";
                }
                if (controller.Memory.Trade is {} adaptive)
                {
                    adaptive.SeparateTrips=config.Commerce?.SeparateTrips==true;
                    adaptive.Specialize=generation is "V12" or "V13" or "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20" && config.Commerce?.Specialize==true;
                    adaptive.AnnouncedRetail=generation is "V12" or "V13" or "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20" && config.Commerce?.AnnouncedRetail==true;
                    adaptive.LimitSurplus=generation is "V12" or "V13" or "V14" or "V15" or "V15.1" or "V16" or "V17" or "V18" or "V19" or "V20" && config.Commerce?.LimitSurplus==true;
                }
                return controller;
            }
            var classic = new AlgorithmicController(n, AlgorithmicController.RuntimeSeed(scenario.Seed, n.ActorId),
                scenario.Participants.Select(p => p.Id));
            return decorate is null ? classic : decorate(classic);
        }
        session.AttachControllers(config.Npcs.Select(Create)
            .Concat(selfBallots ? [new SelfBallotController(new(config.HumanActorId))] : Array.Empty<IController>()));
        return config.FinalTick;
    }
    public static AutonomousConfiguration ReadConfiguration(ScenarioDefinition scenario, string path, OrdinaryGameResolution? ordinary=null)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new ArgumentException("Controller configuration too large");
        var config = JsonSerializer.Deserialize<AutonomousConfiguration>(File.ReadAllText(path), SimulationJson.Options)
            ?? throw new ArgumentException("Empty controller configuration");
        if (ordinary is not null)
        {
            config = config.ForOrdinary(scenario,ordinary.HumanActorId,ordinary.Controllers);
            if (ordinary.NpcProductionPolicy is { } policy)
                config = config with { Npcs = config.Npcs.Select(n => n with { ProductionPolicy = policy }).ToArray() };
        }
        config.Validate(scenario);
        return config;

    }
}
