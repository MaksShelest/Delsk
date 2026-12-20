#if DEBUG || DELSK_DEVELOPER
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Godot;
using Simulation.Core;
using Simulation.Hosting;

internal sealed record InspectionHost(string Url, string Instance);
internal sealed record InspectionDescription(int Version, string Series, string Job, int Attempt,
    long Tick, string Seed, string StateHash, InspectionHost? Lab, int? HybridNpcCount = null, string? EconomyName = null);
internal sealed record InspectionWorld(InspectionDescription Description, GameSession Session)
{
    public static InspectionWorld Read(string path)
    {
        using var file = File.OpenRead(path);
        if (file.Length > CheckpointStore.MaximumPortableBytes + 32768) throw new CheckpointException("InspectionPackageTooLarge");
        using var archive = new ZipArchive(file, ZipArchiveMode.Read);
        if (archive.Entries.Count != 2) throw new CheckpointException("InvalidInspectionPackage");

        string ReadEntry(string name, int maximum)
        {
            var entry = archive.GetEntry(name) ?? throw new CheckpointException("MissingInspectionEntry");
            if (entry.Length < 1 || entry.Length > maximum) throw new CheckpointException("InspectionPackageTooLarge");
            using var input = entry.Open();
            using var buffer = new MemoryStream((int)entry.Length);
            var bytes = new byte[8192];
            int count;
            while ((count = input.Read(bytes)) > 0)
            {
                if (buffer.Length + count > maximum) throw new CheckpointException("InspectionPackageTooLarge");
                buffer.Write(bytes, 0, count);
            }
            return new UTF8Encoding(false, true).GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }

        var descriptor = JsonSerializer.Deserialize<InspectionDescription>(ReadEntry("inspection.json", 16384), SimulationJson.Options)
                         ?? throw new CheckpointException("InvalidInspectionDescription");
        if (descriptor.Version != 1 || string.IsNullOrWhiteSpace(descriptor.Series) || descriptor.Series.Length > 120 ||
            descriptor.Attempt < 1 || descriptor.Tick < 0 ||
            !ulong.TryParse(descriptor.Seed, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out ulong seed))
            throw new CheckpointException("InvalidInspectionDescription");
        var session = CheckpointStore.Decode(ReadEntry("checkpoint.json", CheckpointStore.MaximumPortableBytes));
        if (session.Engine.Tick != descriptor.Tick || session.Engine.Configuration().Seed != seed ||
            session.Engine.ComputeStateHash() != descriptor.StateHash)
            throw new CheckpointException("InspectionStateHashMismatch");
        // Сессия здесь только источник данных. Контроллеры остаются неактивными.
        return new(descriptor, session);
    }
}

public partial class ResearchWorldViewer : Control
{
    private InspectionWorld _world = null!;
    private PresentationStage _stage = null!;
    private SubViewportContainer _viewport = null!;
    private Label _selection = null!;
    private PresentationFrame _frame = null!;
    private Vector3 _position;
    private Vector2 _rotation = new(-0.88f, 0);
    private string _language = "ru";
    private AcceptDialog? _map;
    public Action? ChooseAnother { get; set; }
    public Action? ReturnToLab { get; set; }
    public Action? CloseViewer { get; set; }

    internal void Initialize(InspectionWorld world, string language)
    {
        _world = world;
        _language = language;
    }

    private string L(string ru, string en) => PlayerText.Local(_language, ru, en);

    public override void _Ready()
    {
        Name = "ResearchWorldViewer";
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        ZIndex = 140;
        var engine = _world.Session.Engine;
        var config = engine.Configuration();
        long human = config.NewGame?.HumanActorId ?? config.Participants[0].Id;
        var state = engine.Inspect();
        _frame = Presentation.Read(config, engine, human);
        var backdrop = new ColorRect { Color = new("24363a"), MouseFilter = MouseFilterEnum.Ignore };
        backdrop.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        AddChild(backdrop);
        var main = new VBoxContainer { MouseFilter = MouseFilterEnum.Stop };
        main.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        main.AddThemeConstantOverride("separation", 0);
        AddChild(main);

        var header = new PanelContainer();
        header.AddThemeStyleboxOverride("panel", CompactTabletDesign.Surface("24363a", 0));
        var toolbar = new HFlowContainer();
        var headerMargin = Padding(10);
        headerMargin.AddChild(toolbar);
        header.AddChild(headerMargin);
        main.AddChild(header);
        var clock=TimeSpan.FromSeconds(state.Tick);
        string time=$"{(long)clock.TotalHours:D2}:{clock.Minutes:D2}:{clock.Seconds:D2}";
        toolbar.AddChild(new Label { Text=L("Только осмотр","Inspection only")+$" · t{state.Tick} · {time}" });
        AddButton(toolbar, "InspectionMap", L("Карта", "Map"), () => ShowMap(human));
        AddButton(toolbar, "InspectionChooseAnother", L("Другой тик из файла", "Open another tick from file"), () => ChooseAnother?.Invoke());
        AddButton(toolbar, "InspectionReturn", L("В лабораторию", "Return to Lab"), () => ReturnToLab?.Invoke());
        AddButton(toolbar, "InspectionClose", L("Закрыть просмотр", "Close inspection"), () => CloseViewer?.Invoke());

        var body = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        body.AddThemeConstantOverride("separation", 0);
        main.AddChild(body);
        _viewport = new SubViewportContainer { Stretch = true, SizeFlagsHorizontal = SizeFlags.ExpandFill, MouseFilter = MouseFilterEnum.Ignore };
        var worldView = new SubViewport { OwnWorld3D = true, GuiDisableInput = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        body.AddChild(_viewport);
        _viewport.AddChild(worldView);
        _stage = new PresentationStage();
        worldView.AddChild(_stage);
        _stage.CellChosen += ShowCell;
        _stage.Show(_frame, true, 0, L("Участник", "Participant"), false, _language, engine.TravelQuantum, ownership: true);

        var panel = new PanelContainer { CustomMinimumSize = new(286,0), Visible=GetViewportRect().Size.X>=900 };
        AddButton(toolbar,"InspectionDetails",L("Сведения о мире","World details"),()=>panel.Visible=!panel.Visible);
        panel.AddThemeStyleboxOverride("panel", CompactTabletDesign.Surface("24363a", 0));
        body.AddChild(panel);
        var padding = Padding(14);
        var content = new VBoxContainer();
        var scroll=new ScrollContainer{FollowFocus=true,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled,
            SizeFlagsVertical=SizeFlags.ExpandFill};
        content.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        scroll.AddChild(content);padding.AddChild(scroll);panel.AddChild(padding);
        var identity = _world.Description;
        int maximum = state.Buildings.Where(b => b.Kind == BuildingKind.Production).Select(b => b.Level).DefaultIfEmpty(0).Max();
        var controllers = _world.Session.ControllerStates;
        int? hybrids = identity.HybridNpcCount ?? (controllers.Length == 0 ? null : controllers.Count(c => c.Kind == Agents.Llm.HybridController.PolicyKind));
        string mode = state.Elections.Mode switch
        {
            ElectionMode.Competitive => L("Конкуренция", "Competitive"),
            ElectionMode.Victory => L("Победа", "Victory"),
            _ => L("Песочница", "Sandbox")
        };
        content.AddChild(Wrapped(identity.Series));
        content.AddChild(Wrapped(identity.Job+L(" · попытка "," · attempt ")+identity.Attempt));
        content.AddChild(Wrapped(PlayMaps.Name(config, _language)));
        content.AddChild(Wrapped($"Seed {config.Seed} · t{state.Tick} · {time}"));
        var profile = Wrapped(identity.EconomyName is { Length: > 0 } name && name.EnumerateRunes().Count() <= 120
            ? name : EconomyCatalog.Title(config.EconomyProfileId, _language));
        profile.TooltipText = config.EconomyProfileId ?? "";
        content.AddChild(profile);
        content.AddChild(Wrapped($"NPC {_frame.Actors.Count(a => !a.Human)} · {L("гибридных", "hybrid")} {hybrids?.ToString() ?? "—"}"));
        content.AddChild(Wrapped(mode + (state.Elections.Voting is null ? "" : L(" · открытое голосование", " · voting open"))));
        if (state.Elections.FirstVictory is { } win) content.AddChild(Wrapped(L("Победитель ", "Winner ") + $"#{win.Winner.Value} · t{win.Tick}"));
        content.AddChild(Wrapped(L("Капитал города ", "City capital ") + PlayerText.Money(engine.PublicEconomy().CapitalMinor,_language)));
        content.AddChild(Wrapped(L("Выпуск ", "Output ") + state.Flows.Sum(f => f.Produced)));
        content.AddChild(Wrapped(L("Предприятия ", "Enterprises ") + $"{state.Enterprises.Length} · " +
                                 L("макс. уровень ", "max. level ") + maximum));
        content.AddChild(Wrapped(L("WASD · перемещение. Q/E · высота. Правая кнопка мыши · поворот.",
            "WASD · movement. Q/E · height. Right mouse button · look around.")));
        _selection = Wrapped(L("Нажмите на клетку для осмотра.", "Select a cell to inspect."));
        content.AddChild(_selection);

        float span = Mathf.Max(_frame.MapWidth, _frame.MapHeight);
        _position = new(_frame.MapWidth / 2f, Mathf.Max(8, span * .81f), _frame.MapHeight / 2f + span * .67f);
        _stage.ObserveFrom(_position, _rotation);
        GD.Print($"DELSK_INSPECTION_OPEN tick={state.Tick} hash={identity.StateHash} npc={_frame.Actors.Count(a => !a.Human)} buildings={state.Buildings.Length} vehicles={_frame.Vehicles.Length} roads={_frame.RoadCells.Length} hybrid={hybrids}");
    }

    public override void _ExitTree()
    {
        var engine = _world.Session.Engine;
        GD.Print($"DELSK_INSPECTION_CLOSE tick={engine.Tick} hash={engine.ComputeStateHash()}");
    }

    private static void AddButton(Container row, string name, string text, Action action)
    {
        var button = new Button { Name = name, Text = text };
        button.Pressed += action;
        row.AddChild(button);
    }

    private static MarginContainer Padding(int pixels)
    {
        var margin = new MarginContainer();
        foreach (var side in new[] { "left", "right", "top", "bottom" })
            margin.AddThemeConstantOverride("margin_" + side, pixels);
        return margin;
    }

    private static Label Wrapped(string text) => new() { Text = text, AutowrapMode = TextServer.AutowrapMode.WordSmart };

    private void ShowMap(long human)
    {
        if (_map is not null) { _map.PopupCentered(); return; }
        _map = new AcceptDialog { Title = L("Карта исследования", "Research map") };
        var map = new CityMapCanvas(new()) { Language = _language, CustomMinimumSize = new(500, 350) };
        map.ShowData(CityMap.Read(_frame, PlayerDesk.Read(_world.Session.Engine, new(human))));
        map.CellChosen += cell =>
        {
            _position.X = cell.X;
            _position.Z = cell.Z + _position.Y * .7f;
            ShowCell(cell.X, cell.Z);
        };
        _map.AddChild(map);
        AddChild(_map);
        _map.PopupCentered();
    }

    private void ShowCell(int x, int z)
    {
        var markers = _frame.Markers.Where(m => m.X == x && m.Z == z || m.Footprint.Contains(new Cell(x, z)));
        var rows = markers.Where(m => m.Label.Length != 0).Select(m => $"{m.Label} · {L("уровень", "level")} {m.Level}").Distinct().Take(5).ToList();
        rows.AddRange(_frame.Actors.Where(a => a.X == x && a.Z == z).Select(a => $"{L("Участник", "Participant")} #{a.Id}"));
        rows.AddRange(_frame.Vehicles.Where(v => v.X == x && v.Z == z && !v.ForSale).Select(v => v.ModelId));
        _selection.Text = $"{x}, {z}" + (rows.Count > 0 ? "\n" + string.Join("\n", rows) : "");
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if(input is InputEventKey{Pressed:true,Echo:false,Keycode:Key.Escape} && _map is not {Visible:true})
        {
            GetViewport().SetInputAsHandled();
            CloseViewer?.Invoke();
        }
        else if (input is InputEventMouseMotion move && (move.ButtonMask & MouseButtonMask.Right) != 0)
        {
            _rotation.X = Mathf.Clamp(_rotation.X - move.Relative.Y * .006f, -1.5f, -.06f);
            _rotation.Y -= move.Relative.X * .006f;
            GetViewport().SetInputAsHandled();
        }
        else if (input is InputEventMouseButton { Pressed: true, ButtonIndex: MouseButton.Left } mouse &&
                 _viewport.GetGlobalRect().HasPoint(mouse.Position))
        {
            _stage.Pick(mouse.Position - _viewport.GetGlobalRect().Position);
            GetViewport().SetInputAsHandled();
        }
    }

    public override void _Process(double delta)
    {
        if (_map is { Visible: true } || !GetWindow().HasFocus()) return;
        static int Held(Key key) => Input.IsPhysicalKeyPressed(key) ? 1 : 0;
        var direction = new Vector3(Held(Key.D) - Held(Key.A), Held(Key.E) - Held(Key.Q), Held(Key.S) - Held(Key.W));
        var movement = direction.Normalized().Rotated(Vector3.Up, _rotation.Y);
        _position += movement * (float)Math.Min(delta, .1) * Mathf.Clamp(_position.Y * .7f, 2.5f, 35);
        _position.Y = Mathf.Clamp(_position.Y, .4f, 512f);
        _stage.ObserveFrom(_position, _rotation);
    }
}
#endif
