namespace Simulation.Core;

/// <summary>Balance knobs. Integers, minor currency units and basis points (10000 = 100%).</summary>
public sealed record EconomicRules(long PlayerWageStepMinor = 100, int ReservationFeeBasisPoints = 1000,
    int WageAttractionExponent = 3, int CommonPriceMinimumBasisPoints = 9000, int CommonPriceMaximumBasisPoints = 11000,
    int ItemPriceMinimumBasisPoints = 8000, int ItemPriceMaximumBasisPoints = 12000,
    int NoiseMinimumBasisPoints = 9800, int NoiseMaximumBasisPoints = 10200,
    int DemandWeightMinimumBasisPoints = 5000, int DemandWeightMaximumBasisPoints = 15000, CityProgression? City = null, HandlingRules? Handling = null,NegotiationSettings? Negotiations=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] StorageRules? Storage=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DemolitionRules? Demolition=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] WorkshopRules? Workshops=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] DevelopmentRules? Development=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ProductionContentRules? ProductionContent=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FleetRules? Fleet=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] RoadRules? Roads=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] BillingRules? Billing=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ServiceRules? Services=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ServiceExecutionRules? ServiceExecution=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] MovementRules? Movement=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] VehicleControlRules? VehicleControl=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ResourceRightsRules? ResourceRights=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IndustrialParcelRules? IndustrialParcels=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] StartingSpecializationRules? StartingSpecializations=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] ProvincialSupportRules? ProvincialSupport=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] EnterpriseSupplyRules? EnterpriseSupply=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] CityDemandRules? CityDemand=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool FreeTrade=false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] IndustrialRules? Industry=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] int CommerceVersion=0,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)] bool NonBlockingTraffic=false)
{
    public long ReservationFee(long price) => checked((long)(((Int128)price * ReservationFeeBasisPoints + 9999) / 10000));
    public bool UsesOrderForecast() => Workshops?.IndustrialPace==5 ||
        EnterpriseSupply?.Continuous?.ForecastOrders==true;

    public void Validate()
    {
        IndustrialParcels?.Validate();StartingSpecializations?.Validate();ProvincialSupport?.Validate();
        EnterpriseSupply?.Validate(this);
        CityDemand?.Validate(Industry?.City?.Policy?.Exchange!=null);
        Industry?.Validate(this);
        ResourceRights?.Validate();
        Movement?.Validate();
        VehicleControl?.Validate();if(VehicleControl is not null&&((Movement!=MovementRules.I1&&Movement?.RealScale!=true)||Roads is null||Fleet is null))throw new ArgumentException("Vehicle control requires Movement2 and roads");
        ServiceExecution?.Validate();if(ServiceExecution is not null&&Services is null)throw new ArgumentException("Service execution requires offers");
        Services?.Validate();if(Services is not null&&(Billing is null||Fleet is null||Roads is null||Storage is null))throw new ArgumentException("Services require fleet/roads/billing/storage");
        Billing?.Validate();if(Billing is not null&&(Roads is null||Fleet is null||!Fleet.Models.All(m=>Billing.ClassFactors.ContainsKey(m.Id))))throw new ArgumentException("Billing requires roads");
        Storage?.Validate();Demolition?.Validate();Workshops?.Validate();Development?.Validate();
        (Negotiations??new()).Validate();
        if (CommerceVersion is <0 or >1 || CommerceVersion!=0 && !FreeTrade) throw new ArgumentException("Invalid commerce version");
        (City ?? new()).Validate(); (Handling ?? new()).Validate();
        if (PlayerWageStepMinor is < 1 or > 10000 || ReservationFeeBasisPoints is < 0 or > 10000 || WageAttractionExponent is < 1 or > 5)
            throw new ArgumentException("Invalid economy wage step, reservation fee or attraction exponent");
        foreach (var (min, max) in new[] { (CommonPriceMinimumBasisPoints, CommonPriceMaximumBasisPoints),
            (ItemPriceMinimumBasisPoints, ItemPriceMaximumBasisPoints), (NoiseMinimumBasisPoints, NoiseMaximumBasisPoints),
            (DemandWeightMinimumBasisPoints, DemandWeightMaximumBasisPoints) })
            if (min < 1 || max < min || max > 30000) throw new ArgumentException("Invalid economy wave range (1..30000 basis points)");
    }
}

public sealed partial class SimulationEngine
{
    public EconomicRules EconomyRules => ResearchWageExponent is { } exponent ? (_config.Economy??new()) with {WageAttractionExponent=exponent} : _config.Economy ?? new();
}
