using Simulation.Core;

namespace Simulation.Hosting;

public static class RealEconomyV14
{
    public const string ProfileId = "real-economy-v1-4";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = RealEconomyV13.Create(control);
        var opening = new OpeningRules();
        var world = basis.World;
        var rules = world.Rules with
        {
            StartingSpecializations = world.Rules.StartingSpecializations! with { Opening = opening }
        };
        var buildings = world.BuildingTypes.Select(t => t.Kind != BuildingKind.Shop ? t : t with
        {
            Levels = [.. t.Levels.Select(l => l.Level == 1 ? l with { InputCapacity = opening.StallVolume } : l)]
        }).ToArray();
        var profile = basis with { Id = ProfileId, World = world with { Rules = rules, BuildingTypes = buildings }, VNext = null };
        return profile with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities, ProfileId]
        } };
    }
}
