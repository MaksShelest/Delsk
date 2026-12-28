using System.Text;
using System.Text.Json;
using Simulation.Core;

namespace Simulation.Hosting;

public sealed record WorldEconomy(long StartingCashMinor, long PersonalInventoryCapacity, long Population,
    long PlotPriceMinor, long ShopSitePriceMinor, int HarvestTicksPerUnit, int MoveTicksPerCell, int TradeWindowTicks,
    int LandReservationTicks, int MaxActivePlotReservations, long MaxTicks, ItemDefinition[] Items,
    RecipeDefinition[] Recipes, BuildingTypeDefinition[] BuildingTypes, EquipmentTypeDefinition[] EquipmentTypes,
    LaborSettings Labor, MarketSettings Market, DeliverySettings Delivery, LogisticsSettings Logistics,
    CapitalDemandSettings CapitalDemand, ElectionSettings Elections, SupportSettings Support, EconomicRules Rules,
    ResourceTypeBalance[]? Resources = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] long StartingTreasuryMinor=0);

public sealed record ResourceTypeBalance(string ItemId, ResourceSiteRules Private, ResourceSiteRules Public);

/// <summary>One editable balance source; geometry remains in the scenario. Resolved values are saved by Core.</summary>
public sealed record EconomyProfile(int Version, string Id, WorldEconomy World, JsonElement Npc,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] VNextProjectionMetadata? VNext = null)
{
    public static EconomyProfile Read(string json)
    {
        if (json.Length > 1024 * 1024) throw new ArgumentException("Economy profile too large");
        using var document = JsonDocument.Parse(json);
        CheckUnique(document.RootElement);
        var p = JsonSerializer.Deserialize<EconomyProfile>(json, SimulationJson.Options) ?? throw new ArgumentException("Empty economy profile");
        if (p.Version != 1 || string.IsNullOrWhiteSpace(p.Id) || p.Id.Length > 80 || p.World is null || p.Npc.ValueKind != JsonValueKind.Object)
            throw new ArgumentException("Invalid economy profile version/id/world/npc");
        if (p.World.StartingCashMinor < 0 || p.World.PersonalInventoryCapacity <= 0 || p.World.PlotPriceMinor <= 0 || p.World.ShopSitePriceMinor <= 0 ||
            p.World.Rules is null || p.World.Labor is null || p.World.Market is null || p.World.Delivery is null || p.World.Logistics is null ||
            p.World.CapitalDemand is null || p.World.Elections is null || p.World.Support is null)
            throw new ArgumentException("Economy profile: missing/invalid economic section");
        p.World.Rules.Validate();
        if((VNextLabEconomyProfile.Contains(p.Id) || p.Id is VNextSupportedProfile.ProfileId or VNextStorageProfile.ProfileId or VNextWorkshopProfile.ProfileId or VNextDevelopmentProfile.ProfileId or VNextProductionProfile.ProfileId or VNextFleetProfile.ProfileId or VNextRoadProfile.ProfileId or VNextBillingProfile.ProfileId or VNextServiceProfile.ProfileId or VNextServiceRunProfile.ProfileId or VNextNpcEconomyProfile.ProfileId or VNextMobileEquipmentProfile.ProfileId or VNextEquipmentClassesProfile.ProfileId or VNextWageScheduleProfile.ProfileId or VNextResourceRightsProfile.ProfileId or VNextIndustrialParcelProfile.ProfileId or VNextStartingSpecializationProfile.ProfileId or VNextProvincialSupportProfile.ProfileId or VNextI6C8DBalanceProfile.ProfileId) && p.VNext is null)throw new ArgumentException("Supported projection requires its provenance metadata.");
        if(p.VNext is { } provenance)
        {
            bool isI6C8D = p.Id == VNextI6C8DBalanceProfile.ProfileId || VNextLabEconomyProfile.Contains(p.Id);
            if (isI6C8D != (provenance.ProjectionVersion == VNextI6C8DBalanceProfile.ProjectionVersion) ||
                (isI6C8D && (p.World.CapitalDemand.Allocation is null || p.World.Rules.ProvincialSupport is not { Applies: true } ||
                    p.World.Rules.StartingSpecializations is not { Applies: true } || p.World.Rules.IndustrialParcels?.Version != 1 ||
                    p.World.Rules.Workshops is not { FillSingleIngredientInboundCargo: true })))
                throw new ArgumentException("Invalid I6-C8D projection metadata or rules.");
            if((p.Id==VNextMobileEquipmentProfile.ProfileId)!=(provenance.ProjectionVersion=="mobile-equipment-projection-1") || (p.Id==VNextMobileEquipmentProfile.ProfileId && p.World.Rules.Fleet?.EquipmentDealerVersion!=1) || (p.Id==VNextEquipmentClassesProfile.ProfileId)!=(provenance.ProjectionVersion=="equipment-classes-projection-1") || (p.Id==VNextEquipmentClassesProfile.ProfileId && p.World.Rules.Fleet?.EquipmentDealerVersion!=2) || (p.Id==VNextWageScheduleProfile.ProfileId)!=(provenance.ProjectionVersion=="wage-schedule-projection-1") || (p.Id==VNextWageScheduleProfile.ProfileId && (p.World.Rules.PlayerWageStepMinor!=VNextWageScheduleProfile.WageStepMinor || p.World.Rules.Fleet?.WageMinor!=VNextWageScheduleProfile.StartingWageMinor || p.World.Rules.Services?.DriverWageMinor!=20)) || (p.Id==VNextResourceRightsProfile.ProfileId)!=(provenance.ProjectionVersion=="resource-rights-projection-1") || (p.Id==VNextResourceRightsProfile.ProfileId && (p.World.Rules.ResourceRights?.Version!=1 || p.World.Rules.PlayerWageStepMinor!=VNextWageScheduleProfile.WageStepMinor || p.World.Rules.Fleet?.WageMinor!=VNextWageScheduleProfile.StartingWageMinor || p.World.PlotPriceMinor!=10_000 || p.World.Rules.Services?.DriverWageMinor!=20 || p.World.Rules.IndustrialParcels is not null)) || (p.Id==VNextIndustrialParcelProfile.ProfileId)!=(provenance.ProjectionVersion=="industrial-parcels-projection-1") || (p.Id==VNextIndustrialParcelProfile.ProfileId && (p.World.Rules.IndustrialParcels?.Version!=1 || p.World.Rules.ResourceRights?.Version!=1 || p.World.Rules.PlayerWageStepMinor!=VNextWageScheduleProfile.WageStepMinor || p.World.PlotPriceMinor!=10_000)) || (p.Id==VNextStartingSpecializationProfile.ProfileId)!=(provenance.ProjectionVersion=="starting-specializations-projection-1") || (p.Id==VNextStartingSpecializationProfile.ProfileId && (p.World.Rules.StartingSpecializations is not {Version:1,Enabled:true} || p.World.Rules.ResourceRights?.Version!=1 || p.World.Rules.IndustrialParcels is not null || p.World.Rules.PlayerWageStepMinor!=VNextWageScheduleProfile.WageStepMinor || p.World.Rules.Fleet?.WageMinor!=VNextWageScheduleProfile.StartingWageMinor || p.World.PlotPriceMinor!=10_000 || p.World.Rules.Services?.DriverWageMinor!=20)) || (p.Id==VNextProvincialSupportProfile.ProfileId)!=(provenance.ProjectionVersion=="provincial-support-projection-1") || (p.Id==VNextProvincialSupportProfile.ProfileId && (p.World.Rules.ProvincialSupport is not {Version:1,Enabled:true} || p.World.Rules.StartingSpecializations is not {Version:1,Enabled:true} || p.World.Rules.IndustrialParcels?.Version!=1 || p.World.Rules.ResourceRights?.Version!=1 || p.World.Rules.PlayerWageStepMinor!=VNextWageScheduleProfile.WageStepMinor || p.World.Rules.Fleet?.WageMinor!=VNextWageScheduleProfile.StartingWageMinor || p.World.PlotPriceMinor!=10_000 || p.World.Rules.Services?.DriverWageMinor!=20)) || (p.Id==VNextNpcEconomyProfile.ProfileId)!=(provenance.ProjectionVersion=="npc-economy-projection-1") || (p.Id==VNextNpcEconomyProfile.ProfileId&&p.World.Rules.ServiceExecution is null) || (p.Id==VNextServiceRunProfile.ProfileId)!=(provenance.ProjectionVersion=="service-runs-projection-1") || (p.Id==VNextServiceRunProfile.ProfileId&&p.World.Rules.ServiceExecution is null) || (p.Id==VNextServiceProfile.ProfileId)!=(provenance.ProjectionVersion=="services-projection-1") || (p.Id==VNextServiceProfile.ProfileId&&p.World.Rules.Services is null) || (p.Id==VNextBillingProfile.ProfileId)!=(provenance.ProjectionVersion=="billing-projection-1") || (p.Id==VNextBillingProfile.ProfileId&&p.World.Rules.Billing is null) || (p.Id==VNextRoadProfile.ProfileId)!=(provenance.ProjectionVersion=="roads-projection-1") || (p.Id==VNextRoadProfile.ProfileId&&p.World.Rules.Roads is null) || (p.Id==VNextFleetProfile.ProfileId)!=(provenance.ProjectionVersion=="fleet-projection-1") || (p.Id==VNextFleetProfile.ProfileId&&p.World.Rules.Fleet is null) || (p.Id==VNextProductionProfile.ProfileId)!=(provenance.ProjectionVersion=="production-projection-1") || (p.Id==VNextProductionProfile.ProfileId&&p.World.Rules.ProductionContent is null) || (p.Id==VNextStorageProfile.ProfileId)!=(provenance.ProjectionVersion=="storage-projection-1") || (p.Id==VNextWorkshopProfile.ProfileId)!=(provenance.ProjectionVersion=="workshops-projection-1") || (p.Id==VNextDevelopmentProfile.ProfileId)!=(provenance.ProjectionVersion=="development-projection-1") || (p.Id==VNextDevelopmentProfile.ProfileId&&p.World.Rules.Development is null) || (p.Id==VNextWorkshopProfile.ProfileId && (p.World.Rules.Workshops is null || p.World.Rules.Storage is null)) || (p.Id==VNextStorageProfile.ProfileId&&p.World.Rules.Storage is null) || provenance.ProjectionVersion is not ("supported-projection-1" or "storage-projection-1" or "workshops-projection-1" or "development-projection-1" or "production-projection-1" or "fleet-projection-1" or "roads-projection-1" or "billing-projection-1" or "services-projection-1" or "service-runs-projection-1" or "npc-economy-projection-1" or "mobile-equipment-projection-1" or "equipment-classes-projection-1" or "wage-schedule-projection-1" or "resource-rights-projection-1" or "industrial-parcels-projection-1" or "starting-specializations-projection-1" or "provincial-support-projection-1" or VNextI6C8DBalanceProfile.ProjectionVersion) || provenance.FixedParticipants!=4 ||
                provenance.ActiveCapabilities is not {Length:>0} || provenance.Limitations is not {Length:>0} ||
                new[]{provenance.SourceSha256,provenance.FullBalanceSha256,provenance.CatalogSha256,provenance.BaselineProfileSha256,provenance.ProjectionPayloadSha256}.Any(h=>h is null || !System.Text.RegularExpressions.Regex.IsMatch(h,"\\A[0-9a-f]{64}\\z",System.Text.RegularExpressions.RegexOptions.CultureInvariant)) ||
                provenance.ProjectionPayloadSha256!=VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(p with {VNext=null})))
                throw new ArgumentException("Invalid/stale supported projection metadata. Regenerate it; edited research profiles must remove vNext metadata and choose their own id.");
        }
        return p;
    }
    private static void CheckUnique(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in node.EnumerateObject())
            { if (!names.Add(field.Name)) throw new ArgumentException("Duplicate economy field: " + field.Name); CheckUnique(field.Value); }
        }
        else if (node.ValueKind == JsonValueKind.Array) foreach (var item in node.EnumerateArray()) CheckUnique(item);
    }
    public static EconomyProfile Load(string path)
    {
        if (new FileInfo(path).Length > 1024 * 1024) throw new ArgumentException("Economy profile too large");
        return Read(File.ReadAllText(path));
    }
    public ScenarioDefinition Apply(ScenarioDefinition map)
    {
        var w = World;
        if(w.Rules.Industry!=null)map=RealEconomyV17.Minerals(map,w.Resources!);
        if(map.Layout is not null && map.ResourceNodes.Any(n=>!(w.Resources??[]).Any(r=>r.ItemId==n.ItemId)))throw new ArgumentException("Designed map needs compatible resource rules; select the A2 supported profile");
        if(VNext is {} projection && map.Participants.Length!=projection.FixedParticipants)
            throw new ArgumentException("This supported projection is fixed to four participants; variable composition belongs to B1.");
        var resolved = map with {
            EconomyProfileId = Id, Economy = w.Rules, Items = w.Items, Recipes = w.Recipes,
            BuildingTypes = w.BuildingTypes, EquipmentTypes = w.EquipmentTypes, Population = w.Population, StartingTreasuryMinor=w.StartingTreasuryMinor,
            Participants = map.Participants.Select(p => p with { CashMinor = w.StartingCashMinor, InventoryCapacity = w.PersonalInventoryCapacity }).ToArray(),
            Plots = map.Plots?.Select(p => p.IsCorridor ? p : p with { PriceMinor = p.IsShopSite || p.ShopParticipantId.HasValue ? w.ShopSitePriceMinor : w.PlotPriceMinor }).ToArray(),
            HarvestTicksPerUnit = w.HarvestTicksPerUnit, MoveTicksPerCell = w.MoveTicksPerCell, TradeWindowTicks = w.TradeWindowTicks,
            LandReservationTicks = w.LandReservationTicks, MaxActivePlotReservations = w.MaxActivePlotReservations, MaxTicks = w.MaxTicks,
            Labor = w.Labor, Market = w.Market, Delivery = w.Delivery, Logistics = w.Logistics, Elections = w.Elections,
            CapitalDemand = map.CapitalDemand is { } d ? w.CapitalDemand with { Terminal = d.Terminal } : null,
            Support = map.Support is { } s ? w.Support with { TradingPoint = s.TradingPoint } : null
        };
        if (w.Resources is { } resources)
        {
            if (resources.Select(r=>r.ItemId).Distinct().Count()!=resources.Length ||
                resources.Any(r=>r.Private.Public || !r.Public.Public || r.Private.InitialOwner.HasValue || r.Public.InitialOwner.HasValue || !w.Items.Any(i=>i.Id==r.ItemId)))
                throw new ArgumentException("Invalid resource balance");
            var nodes=map.ResourceNodes.Select(n=>n with {
                Rules=((n.Rules??new()).Public?resources.Single(r=>r.ItemId==n.ItemId).Public:resources.Single(r=>r.ItemId==n.ItemId).Private)
                    with {InitialOwner=n.Rules?.InitialOwner}
            }).ToArray();
            resolved=resolved with { ResourceNodes=MapDesignReader.DistributeDeposits(map.Layout,nodes) };
        }
        resolved=MobileEquipmentYard.Prepare(resolved);
        ScenarioValidation.Validate(resolved); return resolved;
    }

    /// <summary>
    /// Пересчитывает projectionPayloadSha256 уже разобранного профиля.
    /// Игровые правила не меняет: runner по-прежнему отвергает чужой id и несовместимые поля.
    /// Нужен исследовательской копии, где изменён существующий параметр, например npc.baseWageMinor.
    /// </summary>
    public static string RefreshProjectionPayload(string json)
    {
        if (string.IsNullOrWhiteSpace(json) || json.Length > 1024 * 1024)
            throw new ArgumentException("Economy profile too large");
        var profile = JsonSerializer.Deserialize<EconomyProfile>(json, SimulationJson.Options)
            ?? throw new ArgumentException("Empty economy profile");
        if (profile.VNext is null)
            return json.EndsWith('\n') ? json : json + "\n";
        if (profile.Id is VNextLabEconomyProfile.CustomId or RealEconomyV115.ProfileId or TradeEconomy.ProfileId or SupplyEconomy.ProfileId or LivingEconomy.ProfileId or BalancedCityEconomy.ProfileId or GrowingCityEconomy.ProfileId or IndustrialEconomy.ProfileId)
            profile = VNextLabEconomyProfile.ResolveCustom(profile);
        string hash = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile with { VNext = null }));
        var updated = profile with { VNext = profile.VNext! with { ProjectionPayloadSha256 = hash } };
        string text = Encoding.UTF8.GetString(VNextSupportedProfile.Serialize(updated));
        if (!text.EndsWith('\n')) text += "\n";
        var check = Read(text);
        if (check.VNext is null || check.VNext.ProjectionPayloadSha256 != hash)
            throw new ArgumentException("Projection hash did not round-trip");
        return text;
    }
}
