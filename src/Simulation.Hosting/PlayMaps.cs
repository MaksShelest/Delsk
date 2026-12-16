using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Prepared maps only. Reading this catalog does not start a world.</summary>
public static class PlayMaps
{
    public static readonly string[] UserCatalog=[Default,CompactValleyV2,Second,LongTractV2,CompactValley,LongTract];
    public const string Default=LongTractV3;
    public const string LongTractV3="long-tract-v3";
    public const string LongTractV3ScenarioId="long_tract_v3";
    public const string CompactValleyV2="compact-valley-v2";
    public const string CompactValleyV2ScenarioId="compact_valley_v2";
    public const string LongTractV2="long-tract-v2";
    public const string LongTractV2ScenarioId="long_tract_v2";
    public const string LongTract="long-tract";
    public const string LongTractScenarioId="long_tract_v1";
    public const string SmallRiver="small-river";
    public const string LargeDistricts="large-districts";
    public const string CompactValley="compact-valley";
    public static bool IsDesigned(string key)=>key is SmallRiver or LargeDistricts or CompactValley or Second or LongTract or LongTractV2 or LongTractV3 or CompactValleyV2;
    public const string CompactValleyScenarioId="compact_valley_i6c21";
    public const string CompactValleyI6C8CScenarioId="compact_valley_i6c8c";
    public const string CompactValleyI6C2ScenarioId="compact_valley_i6c2";
    public const string WoodlandScenarioId="woodland_region_i6c2";
    public const string WoodlandI6C4ScenarioId="woodland_region_i6c4";
    public const string WoodlandI6C8CScenarioId="woodland_region_i6c8c";
    public const string FourQuarters="four-quarters";
    public const string CityCorridor="city-corridor";
    public static readonly string[] All=[First,Second,Third,FourQuarters,CityCorridor,SmallRiver,LargeDistricts,CompactValley,LongTract,LongTractV2,LongTractV3,CompactValleyV2];
    public const string First = "first";
    public const string FirstScenarioId="presentation-map-one-v3";
    public const string CurrentSecondScenarioId="presentation-map-two-v3";
    public const string Third = "third";
    public const string ThirdScenarioId = "presentation-map-three-v2";
    public const string Second = "second";
    public const string SecondScenarioId = "presentation-map-two-v1";
    // Versioned new starts. Resource retains the historical snapshots for explicit legacy callers.
    public static string NewGameResource(string key)=>key switch
    {
        CompactValley=>"Play.compact-valley-i6c8c.json",
        Second=>"Play.woodland-region-i6c8c.json",
        _=>Resource(key)
    };
    public static string Resource(string key) => key switch
    {
        LongTractV3 => "Play.long-tract-v3.json",
        CompactValleyV2 => "Play.compact-valley-v2.json",
        LongTractV2 => "Play.long-tract-v2.json",
        LongTract => "Play.long-tract-v1.json",
        SmallRiver => "Play.small-river.json",
        LargeDistricts => "Play.large-districts.json",
        CompactValley => "Play.compact-valley.json",
        FourQuarters => "Play.four-corners-v1.json",
        CityCorridor => "Play.city-corridor-v1.json",
        Third => "Play.presentation-map-three-v2.json",
        First => "Play.presentation-map-one-v3.json",
        Second => "Play.presentation-map-two-v3.json",
        _ => throw new ArgumentOutOfRangeException(nameof(key))
    };
    public static string KeyForScenario(string id) => id switch
    {
        LongTractV3ScenarioId => LongTractV3,
        CompactValleyV2ScenarioId => CompactValleyV2,
        LongTractV2ScenarioId => LongTractV2,
        LongTractScenarioId => LongTract,
        "compact_valley" or CompactValleyScenarioId or CompactValleyI6C2ScenarioId or CompactValleyI6C8CScenarioId => CompactValley,
        "small_river" => SmallRiver,
        "large_districts" => LargeDistricts,
        "four-corners-v1" => FourQuarters,
        "city-corridor-v1" => CityCorridor,
        ThirdScenarioId or "presentation-map-three-v1" => Third,
        SecondScenarioId or CurrentSecondScenarioId or WoodlandScenarioId or WoodlandI6C4ScenarioId or
            WoodlandI6C8CScenarioId or "presentation-map-two-v2" => Second,
        _ => First
    };

    // Снимки первого тракта оставляем без изменений. Отличаем версии по идентификатору.
    public static string Name(ScenarioDefinition scenario, string language)
    {
        string key = KeyForScenario(scenario.Id);
        return key == First && scenario.Layout is { } layout ? layout.SourceName : Name(key, language);
    }

    public static string Name(string key, string language) => key switch
    {
        LongTractV3 => PlayerText.Local(language, "Длинный тракт", "Long Tract"),
        CompactValleyV2 => PlayerText.Local(language, "Малая долина · Старая дорога", "Small valley · Old road"),
        LongTractV2 => PlayerText.Local(language, "Длинный тракт · Вторая версия", "Long Tract · Second edition"),
        LongTract => PlayerText.Local(language, "Длинный тракт · Первая версия", "Long Tract · First edition"),
        CompactValley => PlayerText.Local(language, "Малая долина", "Small valley"),
        SmallRiver => PlayerText.Local(language, "Речные кварталы · E2", "River quarters · E2"),
        LargeDistricts => PlayerText.Local(language, "Большой округ · E2", "Large district · E2"),
        FourQuarters => PlayerText.Local(language, "Четыре квартала", "Four quarters"),
        CityCorridor => PlayerText.Local(language, "Городской тракт", "City corridor"),
        Third => PlayerText.Local(language, "Третья карта", "Third map"),
        Second => PlayerText.Local(language, "Лесной край", "Woodland Region"),
        _ => PlayerText.Local(language, "Первая карта", "First map")
    };

    public static string Description(string key, string language) => key switch
    {
        LongTractV3 => PlayerText.Local(language,
            "Третья версия. Старая дорога связывает западные месторождения, заводы и восточный рынок. На подъездах грунт.",
            "Third edition. The old road links western deposits, factories and the eastern market. Access roads are dirt."),
        CompactValleyV2 => PlayerText.Local(language,
            "Старая дорога пересекает небольшую долину между ресурсами и городом. Два грунтовых подъезда.",
            "An old road spans the valley between resources and the town. Two dirt access roads."),
        LongTractV2 => PlayerText.Local(language,
            "Торговый центр на востоке, промышленные кварталы в центре, крупные месторождения на западе. Два пути для дальних перевозок.",
            "An eastern market town, central industrial districts and large western deposits. Two long-distance routes."),
        LongTract => PlayerText.Local(language,
            "Дальние месторождения на западе, 37 промышленных участков и торговый центр на востоке.",
            "Remote deposits in the west, 37 industrial parcels and a market in the east."),
        CompactValley => PlayerText.Local(language,
            "Ресурсы на западе, город на востоке. Участки под стройку вдоль дороги.",
            "Resources to the west, town to the east. Build along the road between them."),
        Second => PlayerText.Local(language,
            "Промышленные районы среди лесов. Подъезды к участкам показаны на карте.",
            "Industrial districts among the woods. The map shows access roads to the plots."),
        _ => ""
    };
}
