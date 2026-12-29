using Simulation.Core;

namespace Simulation.Hosting;

// Отдельная проекция P4. Обычная партия использует все три изменения.
// Контрольные варианты разрешаются до создания мира и сохраняются в его правилах.
public sealed record CityTrial(bool Migration = true, bool ExtraShelf = true,
    bool FlexibleRotation = true, bool StartingCart = true)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public bool ElectronicPractice {get;init;}
}

public static class GrowingCityEconomy
{
    public const string ProfileId = "real-economy-v1-18";

    public static EconomyProfile Create(EconomyProfile control)
    {
        var basis = IndustrialEconomy.Create(control);
        var variant = Configure(basis,new()) with { Id = ProfileId, VNext = null };
        return variant with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant)),
            ActiveCapabilities = [..basis.VNext.ActiveCapabilities, ProfileId]
        }};
    }

    private static EconomyProfile Configure(EconomyProfile basis, CityTrial trial)
    {
        var rules = basis.World.Rules;
        var industry = rules.Industry!;
        var city = industry.City!;
        // 41% исходных рабочих мест вне частного сектора. Требуем также занятости
        // у предпринимателей. Темпы заданы в промилле за тысячу тиков.
        var policy = city.Policy! with
        {
            Migration = trial.Migration, MinimumEmployment = 45, MinimumSupply = 60,
            Thresholds = [85,75,65,55,35,0], MigrationPerMille = [14,12,10,7,0,-5],
            Development = new(trial.ExtraShelf,trial.FlexibleRotation,trial.StartingCart)
        };
        if(trial.ElectronicPractice && rules.Development is {} dev)
            rules=rules with {Development=dev with {Industries=[..dev.Industries.Select(i=>
                i.Id=="electronics" ? i with {PracticeThroughLevel=4} : i)]}};
        return basis with { World = basis.World with
        {
            Rules = rules with { Industry = industry with { City = city with { Policy = policy } } }
        }};
    }

    internal static EconomyProfile Trial(EconomyProfile basis, CityTrial trial)
    {
        if (!CapacityEconomy.Contains(basis.Id) && basis.Id is not (ProfileId or BalancedCityEconomy.ProfileId or StableCityEconomy.ProfileId or DevelopmentEconomy.ProfileId or SupplyBufferEconomy.ProfileId)) throw new ArgumentException("Для вариантов города нужна экономика 1.18–1.23");
        var variant = Configure(basis,trial);
        return variant with { VNext = basis.VNext! with
        {
            ProjectionPayloadSha256 = VNextBalanceReader.Digest(VNextSupportedProfile.Serialize(variant with { VNext=null }))
        }};
    }
}
