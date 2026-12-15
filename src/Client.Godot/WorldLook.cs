using Godot;
using Simulation.Core;
using Simulation.Hosting;

// Необязательный слой представления. При удалении каталога компилятор убирает вызов Register.
internal abstract class WorldLook
{
    internal abstract string RigDirectory { get; }
    internal abstract Vector3 PersonSize { get; }
    internal abstract string[] PreviewKeys { get; }
    internal abstract Node3D Ground(PresentationFrame frame);
    internal abstract Node3D Civic(CivicSite site);
    internal abstract Node3D Building(PresentationMarker marker);
    internal abstract Node3D Warehouse(PresentationMarker marker, StockPile[]? stock);
    internal abstract Node3D Resource(PresentationMarker marker);
    internal abstract Node3D Vehicle(string model, bool loaded = false);
    internal abstract Node3D Machine(string equipmentClass, int level);
    internal abstract Color Road(int level);
    internal abstract void Light(Godot.Environment sky, DirectionalLight3D sun, DirectionalLight3D fill);
}

// Второе оформление заменяет природу и мелкие объекты поверх архитектуры первого.
// Удаление любого из пакетов не требует заглушек или изменения проекта.
internal abstract class WorldNature
{
    internal abstract void Landscape(Node3D ground, PresentationFrame frame);
    internal abstract int State(PresentationMarker marker);
    internal abstract Node3D Resource(PresentationMarker marker);
    internal abstract Node3D Handcart();
}

public static partial class WorldSkins
{
    private static readonly WorldLook? Available = Discover();
    internal static WorldLook? Look { get; private set; }
    internal static bool HasRefresh => Available != null;

    private static readonly WorldNature? AvailableNature = DiscoverNature();
    internal static WorldNature? Nature { get; private set; }
    internal static bool HasCartoon2 => AvailableNature != null;

    static partial void Register(ref WorldLook? look);
    static partial void RegisterNature(ref WorldNature? nature);

    private static WorldNature? DiscoverNature()
    {
        WorldNature? nature = null;
        if (HasRefresh) RegisterNature(ref nature);
        return nature;
    }

    private static WorldLook? Discover()
    {
        WorldLook? candidate = null;
        Register(ref candidate);
        if (candidate == null) return null;
        foreach (var person in AppearanceCatalog.People)
            if (!ResourceLoader.Exists(candidate.RigDirectory + person.Asset + ".res", "PackedScene"))
                return null;
        return candidate;
    }

    public static void Configure(AppearancePreferences preferences)
    {
        var normalized = preferences.Normalize();
        Nature = normalized.VisualPackId == AppearancePreferences.Cartoon2 ? AvailableNature : null;
        Look = normalized.VisualPackId == AppearancePreferences.Refresh || Nature != null ? Available : null;
        Preferences = Look == null ? normalized with { VisualPackId = "" } : normalized;
        Revision++;
    }

    internal static Node3D Vehicle(string model) =>
        Look?.Vehicle(model) ?? WorldModels.Vehicle(model, Preferences.ForModel("truck") == AppearancePreferences.Cozy);
}
