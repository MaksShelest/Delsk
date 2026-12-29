using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Simulation.Core;

namespace Simulation.Hosting;

public sealed record OrdinaryGameOptions(int NpcCount=3,string Difficulty="Medium",ulong? Seed=null,long HumanActorId=1,int MovementVersion=2,
    string? StartingIndustry=null,bool DisableStartingSpecializations=false,StartingSpecializationAssignment[]? SpecializationRoster=null,bool AllowUnassigned=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? NpcProductionPolicy=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? SpecializationMode=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? MaximumSupportPercent=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string? PreliminaryIndustry=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] string[]? AvailableIndustries=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool ExperimentalFullStart=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] long? AdvancedBuildingPriceMinor=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] int CommerceVersion=0,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] decimal? MovementSpeedMultiplier=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)] bool PreparedSupply=false,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] ProductionTrial? ProductionTrial=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] int? ResearchPopulation=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] bool? DynamicCollisions=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] CityTrial? CityTrial=null)
{
    public const string ContinuousProduction = "continuous-production-v1";
    public const string LiquidityProduction = "demand-liquidity-v2";

    public const string StrategicMedium = "strategic-medium-v1";

    public static OrdinaryGameOptions Read(string json)
    {
        if(json.Length>8192)throw new ArgumentException("New-game options too large");
        using var d=JsonDocument.Parse(json,new JsonDocumentOptions{MaxDepth=8});
        if(d.RootElement.ValueKind!=JsonValueKind.Object)throw new ArgumentException("Expected options object");
        var seen=new HashSet<string>(StringComparer.Ordinal);
        foreach(var p in d.RootElement.EnumerateObject())if(!seen.Add(p.Name) || p.Value.ValueKind==JsonValueKind.Null)throw new ArgumentException("Duplicate/null new-game option");
        var result=JsonSerializer.Deserialize<OrdinaryGameOptions>(json,new JsonSerializerOptions(SimulationJson.Options){UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow})??throw new ArgumentException("Empty options");
        result.Validate();return result;
    }
    public void Validate()
    {
        ProductionTrial?.Validate();
        if (MovementSpeedMultiplier is {} speed) MovementRules.Real.At(speed);
        bool invalid=ResearchPopulation is {} n
            ? NpcCount is not (2 or 4 or 9 or 14) || n!=200 && n!=20*(NpcCount+1)
            : NpcCount is <3 or >10;
        if (invalid || Difficulty is not ("Easy" or "Medium" or "Hard") || HumanActorId<=0 ||
            MovementVersion is not (1 or 2) || NpcProductionPolicy is not (null or ContinuousProduction or LiquidityProduction or StrategicMedium) ||
            NpcProductionPolicy is (LiquidityProduction or StrategicMedium) && Difficulty != "Medium")
            throw new ArgumentException("Ordinary game requires 3..10 NPCs, a known policy, and Medium for liquidity or strategic policy");
    }
}
public sealed record OrdinaryGameResolution(ScenarioDefinition Scenario,long HumanActorId,ImmutableArray<ControllerAssignment> Controllers, string? NpcProductionPolicy=null);

/// <summary>Initial data preparation only. No world, concrete policies, HTTP, or runtime PRNG.</summary>
public static class OrdinaryNewGame
{
    // Active seconds: over 277 hours, including sandbox after victory. Saved games
    // keep their resolved horizon; research profiles retain their bounded horizon.
    public const long PlayHorizonTicks=1_000_000;
    public static OrdinaryGameResolution Resolve(ScenarioDefinition map,EconomyProfile economy,OrdinaryGameOptions options,IReadOnlyList<Cell>? spawnPool=null,VNextBalance? vnextBalance=null)
    {
        if (options.CityTrial is {} trialCity) economy = GrowingCityEconomy.Trial(economy,trialCity);
        if (CapacityEconomy.Contains(economy.Id) || economy.Id is LivingEconomy.ProfileId or IndustrialEconomy.ProfileId or StableCityEconomy.ProfileId or DevelopmentEconomy.ProfileId or SupplyBufferEconomy.ProfileId or BalancedCityEconomy.ProfileId or GrowingCityEconomy.ProfileId) options=options with {CommerceVersion=1};
        options.Validate();
        if (options.ResearchPopulation!=null)
        {
            if (!CapacityEconomy.Contains(economy.Id) && economy.Id is not (IndustrialEconomy.ProfileId or StableCityEconomy.ProfileId or DevelopmentEconomy.ProfileId or SupplyBufferEconomy.ProfileId or BalancedCityEconomy.ProfileId or GrowingCityEconomy.ProfileId) || map.Id!="long_tract_v3" || map.Layout is not {} geometry ||
                spawnPool!=null && !spawnPool.SequenceEqual(geometry.SpawnCells))
                throw new ArgumentException("Competition requires Long Tract v3 and industry 1.17/1.18");
            // Вариант на 15 участников. Пул стартов расширяется на существующей
            // дороге. Дополнительные торговые места выделяются у рынка.
            int needed=options.NpcCount+1;
            if (needed>geometry.MaxParticipants)
            {
                var cells=geometry.SpawnCells.ToList();
                var usable=geometry.RoadCorridorCells.Except(map.BlockedCells)
                    .Except(geometry.CivicObjects.SelectMany(x=>x.Footprint)).Except(cells).ToArray();
                while (cells.Count<needed)
                    cells.Add(usable.Except(cells).OrderByDescending(c=>cells.Min(p=>Math.Abs(c.X-p.X)+Math.Abs(c.Z-p.Z)))
                        .ThenBy(c=>c.Z).ThenBy(c=>c.X).First());
                map=map with {Layout=geometry with {SpawnCells=[..cells], MaxParticipants=needed}};
                spawnPool=cells;
            }
        }
        spawnPool??=map.Layout?.SpawnCells;
        if(map.Layout is not null && !VNextStorageProfile.MapCompatible(economy))throw new ArgumentException("Designed maps require the explicit A2 supported profile");
        if(!map.Participants.Any(p=>p.Id==options.HumanActorId))throw new ArgumentException("Unknown human actor");
        // A2's exact fixed-four projection is applied once, then only the named aggregates are scaled.
        var baseScenario=economy.Apply(map);int count=checked(options.NpcCount+1);ulong seed=options.Seed??map.Seed;
        if(map.Layout is {} layout && count>layout.MaxParticipants)throw new ArgumentException("Map participant capacity exceeded");
        if(options.HumanActorId>count)throw new ArgumentException("Human actor outside resolved roster");
        var navigation=new ScenarioNavigation(baseScenario);
        var origin=map.Participants.Single(p=>p.Id==options.HumanActorId).Position;
        var distances=navigation.DistancesFrom(origin);
        var forbidden=new HashSet<Cell>((baseScenario.Plots??[]).Where(p=>p.OwnerId.HasValue).Select(p=>p.Position));
        foreach(var node in baseScenario.ResourceNodes.Where(n=>n.Rules?.InitialOwner is not null))forbidden.Add(node.Position);
        foreach(var b in baseScenario.Buildings??[])foreach(var c in baseScenario.BuildingTypes!.Single(t=>t.Id==b.TypeId).Footprint)forbidden.Add(new(b.Position.X+c.X,b.Position.Z+c.Z));
        var pool=(spawnPool??map.Participants.Select(p=>p.Position).ToArray()).ToList();
        if(pool.Distinct().Count()!=pool.Count || pool.Any(c=>!distances.ContainsKey(c)||forbidden.Contains(c)))throw new ArgumentException("Invalid spawn pool");
        if(spawnPool is null)
            foreach(var c in distances.Keys.Where(c=>!forbidden.Contains(c)).OrderBy(c=>distances[c]).ThenBy(c=>c.Z).ThenBy(c=>c.X))
                if(!pool.Contains(c)) {pool.Add(c);if(pool.Count>=11)break;}
        if(pool.Count<count)throw new ArgumentException("Not enough reachable unique spawn cells");
        bool legacy=spawnPool is null && options.NpcCount==3 && seed==map.Seed && map.Participants.Length==4;
        int offset=legacy?0:(int)(StartupSeed(seed,map.Id)%(ulong)pool.Count);
        var inputs=baseScenario.ResourceNodes.Select(r=>r.ItemId).Distinct(StringComparer.Ordinal).ToArray();
        if(inputs.Length==0)throw new ArgumentException("Map has no resource input");
        var actors=Enumerable.Range(1,count).Select(id=>
        {
            var old=map.Participants.FirstOrDefault(p=>p.Id==id);
            string preference=id==options.HumanActorId?"":old is not null&&inputs.Contains(old.PublicPreferenceItem,StringComparer.Ordinal)?old.PublicPreferenceItem:inputs[(id-2+inputs.Length)%inputs.Length];
            return new ParticipantDefinition(id,economy.World.StartingCashMinor,pool[(id-1+offset)%pool.Count],economy.World.PersonalInventoryCapacity,preference);
        }).ToArray();
        var plots=(baseScenario.Plots??[]).ToList();
        if(plots.Any(p=>p.IsShopSite) && plots.Count(p=>p.IsShopSite)<count)
        {
            var used=plots.Select(p=>p.Position).Concat(baseScenario.ResourceNodes.Select(r=>r.Position)).Concat(baseScenario.CapitalDemand is {} d?[d.Terminal]:[]).ToHashSet();
            if (options.ResearchPopulation!=null && map.Layout is {} contest)
            {
                used.UnionWith(contest.RoadCorridorCells);
                used.UnionWith(contest.CivicObjects.SelectMany(x=>x.Footprint.Concat(x.Body)));
                used.UnionWith(contest.ResourceDistricts.SelectMany(x=>x.Cells));
            }
            Cell center=plots.First(p=>p.IsShopSite).Position;long next=plots.Max(p=>p.Id)+1;
            foreach(var c in distances.Keys.Where(c=>!used.Contains(c)&&!forbidden.Contains(c)).OrderBy(c=>Math.Abs(c.X-center.X)+Math.Abs(c.Z-center.Z)).ThenBy(c=>c.Z).ThenBy(c=>c.X))
            {plots.Add(new(next++,c,economy.World.ShopSitePriceMinor,IsShopSite:true));if(plots.Count(p=>p.IsShopSite)>=count)break;}
            if(plots.Count(p=>p.IsShopSite)<count)throw new ArgumentException("Not enough market space");
        }
        if (options.ResearchPopulation!=null && baseScenario.Layout is {} original)
        {
            var extra=plots.Skip(baseScenario.Plots!.Length).Select(p=>new MarketStall("extra-"+p.Id,p.Position));
            baseScenario=baseScenario with { Layout=original with {MarketStalls=[..original.MarketStalls,..extra]} };
        }
        bool vnext=economy.VNext is not null;
        if(vnext && (vnextBalance is null || vnextBalance.SourceSha256!=economy.VNext!.SourceSha256))throw new ArgumentException("A2 projection requires its verified full balance for new-game aggregates");
        var globals=vnextBalance?.EconomyGlobals;
        // В промышленных и лабораторных профилях население задаётся на участника.
        // Старые карты без проекции по-прежнему задают базу на четверых.
        bool custom = economy.Id == VNextLabEconomyProfile.CustomId || economy.World.Labor.Industrial is not null;
        long perActor = custom ? economy.World.Population : globals?.StartPopulationPerParticipant ?? 0;
        long? limit = custom ? economy.World.Labor.MaximumPopulation ?? globals?.MaxPopulationPerParticipant : globals?.MaxPopulationPerParticipant;
        long basePopulation = vnext || custom ? checked(perActor * 4) : baseScenario.Population;
        long? baseMaximum = vnext || custom ? checked(limit * 4) : baseScenario.Labor?.MaximumPopulation;
        long population = options.ResearchPopulation ?? Scale(basePopulation, count);
        long? maximum = baseMaximum is { } max ? Scale(max, count) : null;
        if (options.ResearchPopulation!=null && maximum<population) maximum=population;
        if (options.ResearchPopulation!=null && (CapacityEconomy.Contains(economy.Id) || economy.Id is GrowingCityEconomy.ProfileId or BalancedCityEconomy.ProfileId or StableCityEconomy.ProfileId or DevelopmentEconomy.ProfileId or SupplyBufferEconomy.ProfileId) && limit is {} ceiling)
            maximum=Math.Max(population,checked(population*ceiling/perActor));
        long treasury=Scale(vnext?globals!.StartTreasuryMinorPer4Participants:baseScenario.StartingTreasuryMinor,count);
        long OpeningBudget(CapitalDemandSettings demand)
        {
            long scaled=Scale(demand.BootstrapBaseBudgetMinor,count);
            if (options.ResearchPopulation==null) return scaled;
            var raw=baseScenario.ResourceNodes.Select(n=>n.ItemId).ToHashSet(StringComparer.Ordinal);
            return Math.Max(scaled,ScenarioValidation.MinimumBootstrap(baseScenario.Items,raw,demand));
        }
        var scenario=baseScenario with {Seed=seed,MaxTicks=PlayHorizonTicks,Participants=actors,Plots=baseScenario.Plots is null?null:plots.ToArray(),
            Economy=baseScenario.Economy?.ProductionContent is {} content?baseScenario.Economy with{ProductionContent=content with{Imports=[..content.Imports.Select(i=>i with{Package=checked(i.Package*((count+3)/4))})]}}:baseScenario.Economy,
            Population=population,Labor=(baseScenario.Labor??new()) with {MaximumPopulation=maximum},StartingTreasuryMinor=treasury,
            CapitalDemand=baseScenario.CapitalDemand is {} demand?demand with {BootstrapBaseBudgetMinor=OpeningBudget(demand)}:null,
            NewGame=new("ordinary-setup-1",options.HumanActorId,options.Difficulty,map.Id,VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(economy)),legacy?"legacy-default":"startup-rotation-1",
                basePopulation,baseMaximum,vnext?globals!.StartTreasuryMinorPer4Participants:baseScenario.StartingTreasuryMinor,baseScenario.CapitalDemand?.BootstrapBaseBudgetMinor,ResearchPopulation:options.ResearchPopulation)};
        bool realMovement = scenario.Economy?.Movement?.RealScale == true;
        if(!realMovement && options.MovementSpeedMultiplier is not (null or 1m))
            throw new ArgumentException("Для изменения скорости требуется Real Economy");
        if (realMovement && options.MovementVersion != 2) throw new ArgumentException("Real Economy requires Movement2");
        scenario=scenario with{Economy=(scenario.Economy??new()) with{Movement=realMovement?scenario.Economy!.Movement!.At(options.MovementSpeedMultiplier??1m):options.MovementVersion==1?MovementRules.H2:MovementRules.I1,
            NonBlockingTraffic=options.DynamicCollisions!=true,
            VehicleControl=options.MovementVersion==2 && scenario.Economy is {Roads:not null,Fleet:not null}?VehicleControlRules.I2:null}};
        scenario=ApplySpecializations(scenario,options);
        if (options.CommerceVersion!=0)
        {
            if (scenario.Economy?.Industry?.City==null &&
                scenario.EconomyProfileId is not (TradeRules.DomesticMarketProfile or TradeRules.BalancedMarketProfile or TradeRules.LivingCityProfile or TradeRules.ConsumerProfile))
                throw new ArgumentException("Переговоры в лавках требуют экономики 1.10–1.13");
            scenario=scenario with {Economy=scenario.Economy! with {CommerceVersion=options.CommerceVersion}};
        }
        if(scenario.Economy?.Industry?.PilotFactories==true)
            scenario=RealEconomyV17.Pilot(scenario);
        if (options.PreparedSupply) scenario=PreparedIndustry.Create(scenario);
        if (options.ProductionTrial is {} trial)
        {
            if (scenario.Economy is not { Industry.Supply: not null, Workshops: {} workshops })
                throw new ArgumentException("Production experiment requires 1.15 supply");
            scenario=scenario with { Economy=scenario.Economy with { Workshops=workshops with { Trial=trial } } };
        }
        ScenarioValidation.Validate(scenario);
        return new(scenario,options.HumanActorId,[..actors.Where(p=>p.Id!=options.HumanActorId).Select(p=>new ControllerAssignment(p.Id,
            scenario.Economy?.StartingSpecializations?.Opening is null || scenario.StartingSpecializationRoster is null ? p.PublicPreferenceItem :
                StartingSpecializations.ForProgram(scenario.StartingSpecializationRoster!.Single(r => r.ActorId == p.Id).IndustryId)!.InputItem,
            options.Difficulty))],options.NpcProductionPolicy);
    }
    private static ScenarioDefinition ApplySpecializations(ScenarioDefinition scenario,OrdinaryGameOptions options)
    {
        var rules=scenario.Economy?.StartingSpecializations;
        if (options.ExperimentalFullStart && scenario.Economy?.Industry?.City?.Policy is not null)
            throw new ArgumentException($"Профиль {scenario.EconomyProfileId} поддерживает шесть базовых отраслей на старте. Отключите расширенную стартовую поддержку.");
        if (options.ExperimentalFullStart || options.AdvancedBuildingPriceMinor.HasValue)
        {
            if (rules is not { BasicSupport:true } || options.ExperimentalFullStart && options.DisableStartingSpecializations)
                throw new ArgumentException("Параметры развитой промышленности требуют профиль 1.10");
            rules=rules with {BasicSupport=!options.ExperimentalFullStart};
            scenario=scenario with {Economy=scenario.Economy! with {StartingSpecializations=rules}};
            if (options.AdvancedBuildingPriceMinor is long price)
            {
                if (price is < 100 or > 1000000) throw new ArgumentException("Цена здания вне диапазона");
                scenario=scenario with {BuildingTypes=[..scenario.BuildingTypes!.Select(t=>
                    StartingSpecializations.ForProgram(t.Id)?.Advanced!=true ? t : t with
                    { Levels=[..t.Levels.Select(l=>l.Level==1 ? l with {PriceMinor=price} : l)] })]};
            }
        }
        if (options.AvailableIndustries is {} allowed)
        {
            if (rules is not {IndustrialOpening:true,Enabled:true,Opening:not null} || options.DisableStartingSpecializations)
                throw new ArgumentException("Ограничение начального выбора требует промышленный профиль");
            rules=rules with {Available=[..allowed.Order(StringComparer.Ordinal)]};
            rules.Validate();
            scenario=scenario with {Economy=scenario.Economy! with {StartingSpecializations=rules}};
            if (allowed.Any(id=>!StartingSpecializations.ChainReady(scenario,id)))
                throw new ArgumentException("Стартовая цепочка недоступна на карте");
        }
        bool requested=options.StartingIndustry is not null||options.DisableStartingSpecializations||options.SpecializationRoster is not null;
        if (rules?.Opening is null && (options.SpecializationMode is not null || options.MaximumSupportPercent is not null ||
            options.PreliminaryIndustry is not null)) throw new ArgumentException("Для настроек старта нужна экономика 1.4");
        if(rules is null)
        {
            if(requested)throw new ArgumentException("This profile has no starting specializations");
            return scenario;
        }
        if(options.DisableStartingSpecializations)
        {
            if(options.StartingIndustry is not null||options.SpecializationRoster is not null)throw new ArgumentException("Disabled specializations cannot assign a direction");
            return scenario with{Economy=scenario.Economy! with{StartingSpecializations=rules with{Enabled=false,Opening=null}}};
        }
        if(!rules.Enabled)
        {
            if(requested)throw new ArgumentException("Starting specializations are turned off");
            return scenario;
        }
        if (rules.Opening is { } opening)
        {
            opening = opening with { Mode = options.SpecializationMode ?? opening.Mode,
                MaximumPercent = options.MaximumSupportPercent ?? opening.MaximumPercent };
            var fixedChoices = (options.SpecializationRoster ?? []).ToList();
            if (options.StartingIndustry is { } chosen)
            {
                var assigned = fixedChoices.FirstOrDefault(a => a.ActorId == options.HumanActorId);
                if (assigned is null) fixedChoices.Add(new(options.HumanActorId,chosen));
                else if (assigned.IndustryId != chosen) throw new ArgumentException("Противоречащие назначения участника");
            }
            var roster = StartingSpecializations.Select(scenario, opening, fixedChoices, options.HumanActorId, options.PreliminaryIndustry);
            var plots = scenario.Plots!.ToArray();
            var buildings = (scenario.Buildings ?? []).ToList();
            var sites = plots.Where(p => p.IsShopSite && p.OwnerId is null).OrderBy(p => p.Id).ToArray();
            var shop = scenario.BuildingTypes!.Single(t => t.Kind == BuildingKind.Shop);
            if (sites.Length < roster.Length || shop.Levels[0].InputCapacity != opening.StallVolume)
                throw new ArgumentException("Недостаточно площадок для стартовых лавок или неверная вместимость");
            int id = 1;
            for (int i = 0; i < roster.Length; i++)
            {
                long owner = roster[i].ActorId;
                plots[Array.FindIndex(plots, p => p.Id == sites[i].Id)] = sites[i] with { OwnerId = owner };
                while (buildings.Any(b => b.Id == id) || scenario.Enterprises.Any(e => e.Id == id)) id++;
                buildings.Add(new(id++,owner,sites[i].Position,shop.Id));
            }
            return scenario with { Plots = plots, Buildings = buildings.ToArray(), StartingSpecializationRoster = roster,
                Economy = scenario.Economy! with { StartingSpecializations = rules with { Opening = opening } } };
        }
        if(options.SpecializationRoster is not null)
        {
            if(options.StartingIndustry is not null&&options.SpecializationRoster.FirstOrDefault(r=>r.ActorId==options.HumanActorId)?.IndustryId!=options.StartingIndustry)
                throw new ArgumentException("The human specialization does not match the roster");
            return scenario with{StartingSpecializationRoster=options.SpecializationRoster};
        }
        if(options.StartingIndustry is null)
        {
            if(options.AllowUnassigned)return scenario;
            throw new ArgumentException("Choose a starting specialization");
        }
        if(!StartingSpecializations.ChainReady(scenario,options.StartingIndustry))throw new ArgumentException("Unknown starting specialization");
        var rows=new List<StartingSpecializationAssignment>();
        foreach(var actor in scenario.Participants.OrderBy(p=>p.Id))
        {
            if(actor.Id==options.HumanActorId)rows.Add(new(actor.Id,options.StartingIndustry));
            else if(StartingSpecializations.ChooseNpc(scenario,actor.Id) is { } industry)rows.Add(new(actor.Id,industry));
        }
        return scenario with{StartingSpecializationRoster=rows.ToArray()};
    }
    public static long Scale(long baseValue,int participants)
    {if(baseValue<0 || participants<1)throw new ArgumentException("Nonnegative base and positive roster required");return checked((long)(((Int128)baseValue*participants+3)/4));}
    private static ulong StartupSeed(ulong seed,string map)=>System.Buffers.Binary.BinaryPrimitives.ReadUInt64LittleEndian(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(FormattableString.Invariant($"ordinary-startup-1:{map}:{seed}"))));
}
