using Simulation.Core;

namespace Simulation.Hosting;

public static class LivingEconomy
{
    public const string ProfileId = "real-economy-v1-16";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = SupplyEconomy.Create(control);
        var world = basis.World;
        var industry = world.Rules.Industry!;
        var supply = industry.Supply! with { Living = new LivingRules() };
        // Отдельное рабочее место с ручной кладью. Для автомобиля вместимость задаёт его модель.
        var labor = world.Logistics with
        {
            MinimumCrew = 1, CrewCapacity = 1, CargoCapacity = 16, PurchasePriceMinor = 500, Upgrade = null
        };
        var variant = basis with
        {
            Id = ProfileId, VNext = null,
            World = world with { Logistics = labor, Rules = world.Rules with { Industry = industry with { Supply = supply } } }
        };
        return variant with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities, ProfileId]
        }};
    }
}
