using System.Collections.Immutable;
using System.Text.Json;

namespace Simulation.Hosting;

public sealed record EconomyEntry(string Id, string Version, string Status, string Name, string Description,
    int? Choice = null, string? NameEn = null, string? DescriptionEn = null)
{
    public bool IsCurrent => Status == "current";
    public string Title(string language) => PlayerText.Local(language, Name, NameEn ?? Id);
    public string Summary(string language) => PlayerText.Local(language, Description, DescriptionEn ?? NameEn ?? Id);
}

/// <summary>Общий с лабораторией каталог. В сохранение попадает уже выбранный профиль.</summary>
public static class EconomyCatalog
{
    private static readonly ImmutableArray<EconomyEntry> Entries = Read();
    public static readonly ImmutableArray<EconomyEntry> Choices = [.. Entries.Where(e => e.Choice.HasValue).OrderBy(e => e.Choice)];
    public static readonly int CurrentChoice = Choices.Single(e => e.IsCurrent).Choice!.Value;

    private static ImmutableArray<EconomyEntry> Read()
    {
        using var data = typeof(EconomyCatalog).Assembly.GetManifestResourceStream("Delsk.economy-catalog.json")
            ?? throw new InvalidOperationException("Missing economy catalog");
        var entries = JsonSerializer.Deserialize<EconomyEntry[]>(data,
            new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        return Validate(entries ?? throw new InvalidOperationException("Empty economy catalog"));
    }

    internal static ImmutableArray<EconomyEntry> Validate(EconomyEntry[] entries)
    {
        var playable = entries.Where(e => e.Choice.HasValue).ToArray();
        if (entries.Count(e => e.IsCurrent) != 1 || !playable.Any(e => e.IsCurrent) ||
            entries.Select(e => e.Id).Distinct().Count() != entries.Length ||
            playable.Select(e => e.Choice).Distinct().Count() != playable.Length ||
            playable.Any(e => e.Choice < 0 || e.Status is not ("current" or "historical") &&
                !(e.Status=="research" && e.Id is LivingEconomy.ProfileId or StableCityEconomy.ProfileId or DevelopmentEconomy.ProfileId or BalancedCityEconomy.ProfileId or GrowingCityEconomy.ProfileId or IndustrialEconomy.ProfileId) ||
                string.IsNullOrWhiteSpace(e.Name) || string.IsNullOrWhiteSpace(e.NameEn) ||
                string.IsNullOrWhiteSpace(e.Description) || string.IsNullOrWhiteSpace(e.DescriptionEn)))
            throw new InvalidOperationException("Invalid ordinary economy catalog");
        return [..entries];
    }

    public static string Title(string? id, string language) => Entries.FirstOrDefault(e => e.Id == id)?.Title(language) ?? id ?? "—";

    public static EconomyProfile ForNewGame(EconomyProfile mobile, int? choice = null)
    {
        var selected = Choices.Single(e => e.Choice == (choice ?? CurrentChoice));
        var control = VNextI6C8DBalanceProfile.ForOrdinaryMap(mobile);
        return selected.Id switch
        {
            VNextI6C8DBalanceProfile.ProfileId => control,
            DevelopmentEconomy.ProfileId => DevelopmentEconomy.Create(control),
            StableCityEconomy.ProfileId => StableCityEconomy.Create(control),
            BalancedCityEconomy.ProfileId => BalancedCityEconomy.Create(control),
            GrowingCityEconomy.ProfileId => GrowingCityEconomy.Create(control),
            IndustrialEconomy.ProfileId => IndustrialEconomy.Create(control),
            LivingEconomy.ProfileId => LivingEconomy.Create(control),
            RealEconomyV1.ProfileId => RealEconomyV1.Create(control),
            RealEconomyV12.ProfileId => RealEconomyV12.Create(control),
            RealEconomyV18.ProfileId => RealEconomyV18.Create(control),
            RealEconomyV17.ProfileId => RealEconomyV17.Create(control),
            RealEconomyV16.ProfileId => RealEconomyV16.Create(control),
            RealEconomyV15.ProfileId => RealEconomyV15.Create(control),
            RealEconomyV14.ProfileId => RealEconomyV14.Create(control),
            RealEconomyV13.ProfileId => RealEconomyV13.Create(control),
            RealEconomyV11.ProfileId => RealEconomyV11.Create(control),
            _ => throw new InvalidOperationException("Unsupported ordinary economy " + selected.Id)
        };
    }
}
