using Simulation.Core;

namespace Simulation.Hosting;

public static class RealEconomyV16
{
    public const string ProfileId = "real-economy-v1-6";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = RealEconomyV15.Create(control);
        var world = basis.World;
        var buildings = world.BuildingTypes.Select(type =>
        {
            if (type.Kind != BuildingKind.Shop) return type;
            var stall = type.Levels.Single();
            return type with { Levels = [
                stall,
                stall with { Level = 2, InputCapacity = 150, PriceMinor = 1200, Materials = [new("wood", 4)] },
                stall with { Level = 3, InputCapacity = 400, PriceMinor = 4000, Materials = [new("plank", 8)] },
                stall with { Level = 4, InputCapacity = 1000, PriceMinor = 9000, Materials = [new("plank", 12), new("concrete", 4)] }
            ] };
        }).ToArray();
        var profile = VNextLabEconomyProfile.ResolveCustom(basis with
        {
            Id = ProfileId, VNext = null,
            World = world with { Rules = world.Rules with { FreeTrade = true }, BuildingTypes = buildings }
        });
        return profile with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities, ProfileId]
        } };
    }
}
