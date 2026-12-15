using System.Reflection;
using System.Text.Json;
using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Изолированная проверка формы новой игры и двух настоящих сохранений.</summary>
public partial class MapDefaultsProbe : Control
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private Playfield _game = null!;

    public override void _Ready() => _ = Run();

    private async Task Run()
    {
        string[] args = OS.GetCmdlineUserArgs();
        string output = args[Array.IndexOf(args, "--output") + 1];
        Directory.CreateDirectory(output);
        try
        {
            var view = new SubViewport { Size = new(1100, 720), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(view);
            _game = GD.Load<PackedScene>("res://Playfield.tscn").Instantiate<Playfield>();
            view.AddChild(_game);
            await Frames(5);
            await Click("NewGameSetup");
            CheckDefaults();
            foreach (var size in new[] { new Vector2I(1100,720), new(640,360), new(405,720) })
            {
                view.Size = size;
                await Frames(6);
                await Shot(view, Path.Combine(output, $"setup-{size.X}x{size.Y}.png"));
                foreach (string key in new[] { "StartGame", "SelectedMapPreview", "MapAvailability" })
                {
                    var item = Find<Control>(key);
                    Check(item.IsVisibleInTree() && new Rect2(Vector2.Zero, size).Encloses(item.GetGlobalRect()),
                        $"{key} outside {size} at {item.GetGlobalRect()}");
                }
            }
            await Click("ChooseMap");
            await Shot(view, Path.Combine(output, "catalog-portrait.png"));
            view.Size = new(1100,720);
            await Frames(6);
            await Shot(view, Path.Combine(output, "catalog.png"));
            foreach (string key in PlayMaps.UserCatalog)
                Check(!Find<Button>("SelectMap_" + key).Disabled, "Missing map " + key);
            await Click("SelectMap_" + PlayMaps.LongTract);
            var economy = Find<OptionButton>("NewGameEconomy");
            int classic = economy.GetItemIndex(EconomyCatalog.Choices.Single(e => e.Id == VNextI6C8DBalanceProfile.ProfileId).Choice!.Value);
            economy.Select(classic);
            economy.EmitSignal(OptionButton.SignalName.ItemSelected, (long)classic);
            await Frames(5);
            Check(!Find<Label>("CurrentEconomy").Visible, "Historical profile marked current");
            Check(Find<Label>("SelectedMapName").Text.Contains("Первая версия"), "Old map title ambiguous");
            await Shot(view, Path.Combine(output, "classic.png"));
            await CreateWorld(PlayMaps.LongTractScenarioId, VNextI6C8DBalanceProfile.ProfileId);
            string historical = Field<string>("_worldId");
            InvokePrivate("ShowMaps");
            await Frames(4);
            await Click("NewGameSetup");
            CheckDefaults();
            await CreateWorld(PlayMaps.LongTractV2ScenarioId, RealEconomyV11.ProfileId);
            Check(Field<string>("_worldId") != historical, "Reused the historical world");
            InvokePrivate("OpenSavedWorld", historical, true);
            await Frames(5);
            var reloaded = Field<GameSession>("_session").Engine.Configuration();
            Check(reloaded.Id == PlayMaps.LongTractScenarioId && reloaded.EconomyProfileId == VNextI6C8DBalanceProfile.ProfileId,
                "Loading changed the historical rules");
            File.WriteAllText(Path.Combine(output, "native.json"), JsonSerializer.Serialize(new { status = "succeeded", worlds = 2 }));
            GD.Print("MAP_DEFAULTS_PASS legacy, new, reload");
            GetTree().Quit();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            File.WriteAllText(Path.Combine(output, "native.json"), JsonSerializer.Serialize(new { status = "failed", error = error.ToString() }));
            GetTree().Quit(1);
        }
    }

    private void CheckDefaults()
    {
        Check(Field<MapSelectionScreen>("_mapSelection").SelectedMap == PlayMaps.LongTractV2, "Unexpected default map");
        Check(Find<Label>("MapAvailability").Text.Contains("120 × 28"), "Missing dimensions");
        var choice = Find<OptionButton>("NewGameEconomy");
        Check(choice.GetSelectedId() == EconomyCatalog.CurrentChoice && Find<Label>("CurrentEconomy").Visible,
            "Unexpected default economy");
    }

    private async Task CreateWorld(string map, string profile)
    {
        Find<LineEdit>("NewWorldSeed").Text = "42";
        await Click("StartGame");
        await Click("Specialization_woodworking");
        await Click("ConfirmSpecialization");
        await Frames(6);
        var config = Field<GameSession>("_session").Engine.Configuration();
        Check(config.Id == map && config.EconomyProfileId == profile && config.Seed == 42, "Unexpected resolved world");
    }

    private async Task Click(string key)
    {
        var button = Find<Button>(key);
        Check(!button.Disabled, "Disabled " + key);
        button.EmitSignal(Button.SignalName.Pressed);
        await Frames(4);
    }

    private static void Check(bool value, string error) { if (!value) throw new InvalidOperationException(error); }
    private T Find<T>(string name) where T : Node => _game.FindChild(name, true, false) as T ?? throw new InvalidOperationException(name);
    private T Field<T>(string name) => (T)typeof(Playfield).GetField(name, Private)!.GetValue(_game)!;
    private void InvokePrivate(string method, params object[] args) => typeof(Playfield).GetMethod(method, Private)!.Invoke(_game, args);

    private async Task Frames(int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async Task Shot(SubViewport view, string path)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = view.GetTexture().GetImage();
        Check(image.SavePng(path) == Error.Ok, path);
    }
}
