using Simulation.Core;

namespace Simulation.Hosting;

public static class RealEconomyV113
{
    public const string ProfileId = TradeRules.ConsumerProfile;

    public static EconomyProfile Create(EconomyProfile control)
    {
        var baseline = RealEconomyV112.Create(control);
        var world = baseline.World;
        var industry = world.Rules.Industry!;
        var city = industry.City! with
        {
            Food = 40, Household = 9, Health = 8, Repair = 5, Other = 3,
            Consumer = new([
                new("bread", 33), new("milk", 16), new("cheese", 2, 2), new("curd", 1, 3),
                new("cream", 1, 3), new("pastry", 14),
                new("furniture", 1, 5), new("box", 5, 3), new("plank", 3, 5),
                new("wood", 3, 5), new("cement", 4, 5), new("glass", 2, 10),
                new("window", 1, 20), new("electronics", 1, 20), new("spare", 1, 10)
            ], WindowPeriods: 10)
        };
        var policy = industry with { City = city, Bread = 37, Dairy = 41, Pastry = 22,
            FoodCarry = 2, DurableCarry = 10 };
        var profile = VNextLabEconomyProfile.ResolveCustom(baseline with
        {
            Id = ProfileId, VNext = null, World = world with { Rules = world.Rules with { Industry = policy } }
        });
        return profile with { VNext = baseline.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(profile)),
            ActiveCapabilities = [..baseline.VNext.ActiveCapabilities, ProfileId]
        }};
    }
}
