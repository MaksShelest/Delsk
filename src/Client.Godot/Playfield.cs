using System.Globalization;
using System.Text.Json;
using Agents.Algorithmic;
using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Минимальный клиент: человек шлёт те же команды, карточка делит работу, поставки и ставки.</summary>
public partial class Playfield : Control
{
    private GameSession _session = null!;
    private TickScheduler _scheduler = null!;
    private ScenarioDefinition _scenario = null!;
    private ParticipantId _human;
    private string _language = "ru";
    private string _feedback = "";
    private string _cardsSignature = "";
    private bool _suspended;
    private bool _unfocused;
    private bool _skipNextFrame;
    private bool _left;
    private bool _waitRelease = true;
    private TravelHeading _sent;
    private VirtualJoystick? _stick;
    private long _selectedEnterprise;
    private long _publicCursor;
    private GameAction? _pending;
    private string? _trackedId;
    private ActionKind? _trackedKind;
    private string _trackedItem = "";
    private string _gain = "";
    private int? _cellX;
    private int? _cellZ;
    private Surface _surface = Surface.Play;
    private SubViewportContainer? _view;
    private PresentationStage? _stage;
    private Control? _playChrome;
    private Control? _panel;
    private Control? _menu;
    private DebugBoard? _board;
    private Label _status = null!;
    private Label _feedbackLabel = null!;
    private Label? _inventoryLabel;
    private Label? _cellLabel;
    private Label? _playInventory;
    private Label? _playNotice;
    private Label? _tooltip;
    private Button? _openStorage;
    private Button? _openPlot;
    private bool _showOwnership;
    private string _holdingKind="";
    private long _holdingId;
    private long _plotId;
    private int _plotX,_plotZ;
    private VBoxContainer? _contextHost;
    private ContextActionsPanel? _contextActions;
    private ColorRect? _contextShield;
    private string? _contextCommandId;
    private string _contextMessage="";
    private void CloseContextActions()=>_contextActions?.SetExpanded(false);
    private ContextChoice[] CurrentContext(PlayerView view) => _surface == Surface.Play
        ? ContextActions.FromView(_session.Engine, view, _scenario, _language)
        : PlayContext.At(view, _scenario, _language);

    private VBoxContainer? _debugContext;
    private VBoxContainer _cards = null!;
    private ContextChoice[] _choices = [];
    private int _contextIndex;
    private string _contextKey = "";
    private int? _hoverX;
    private int? _hoverZ;
    private Label? _fpsLabel;
    private double _frameSampleSeconds;
    private int _frameSampleCount;
    private double _worstFrame;
    private int _contextFirst;
    private enum Surface { Play, Menu, Debug, Maps, Worlds }
    private string _mapKey = PlayMaps.First;
    private string _newMapKey = PlayMaps.Default;
    private bool _newEntrepreneur, _newLiving, _newIndustrial;
    private MapSelectionScreen? _mapSelection;
    private ResourceInventoryHud? _hudGoods;

    public override void _Ready()
    {
        if (OS.GetCmdlineUserArgs().Contains("--smoke"))
        {
            // _Ready ещё внутри add_child. Немедленный ChangeSceneToFile вызывает remove_child у занятого родителя.
            _left = true;
            GetTree().CallDeferred(SceneTree.MethodName.ChangeSceneToFile, "res://PlatformProbe.tscn");
            return;
        }
        InstallQuitHandling();
        _worlds = new SavedWorldStore(ProjectSettings.GlobalizePath("user://"));
        LoadResourcePreferences();
        InitializeAppearance();
        InitializeFeedback();
        Input.MouseMode = Input.MouseModeEnum.Visible;
        Engine.MaxFps = 60;
        Theme = PresentationTheme.Create();
        LoadInterface();
        CallDeferred(nameof(ConfigureDisplay));
        EnsureStage();
        if (OS.GetCmdlineUserArgs().Contains("--trip")) TryStart("trip", false);
        else ShowMaps();
#if DEBUG || DELSK_DEVELOPER
        CallDeferred(nameof(OpenInspectionFromArguments));
#endif
    }

    public override void _Input(InputEvent e)
    {
#if DEBUG || DELSK_DEVELOPER
        if (_researchViewer is not null || _inspectionLoading) return;
#endif
        CaptureCamera(e);
        // Before GUI focus and contextual Enter: available on maps, in help and in forms too.
        if (_left || _exitPending || e is not InputEventKey { AltPressed: true, Keycode: Key.Enter or Key.KpEnter } key) return;
        GetViewport().SetInputAsHandled();
        if (key.Pressed && !key.Echo) ToggleFullscreen();
    }

    public override void _UnhandledInput(InputEvent e)
    {
#if DEBUG || DELSK_DEVELOPER
        if (_researchViewer is not null || _inspectionLoading) return;
#endif
        if (_left || _exitPending || e is not InputEventKey key) return;
        if (_surface is Surface.Maps or Surface.Worlds)
        {
            if (key.Pressed && !key.Echo && key.Keycode == Key.Escape &&
                (_surface == Surface.Worlds || _session is not null))
            {
                if (_surface == Surface.Worlds) CloseWorlds();
                else { DismissMaps(); OpenMenu(); }
                GetViewport().SetInputAsHandled();
            }
            return;
        }
        if (_session is null) return;
        if (_helpOverlay is not null)
        {
            if (key.Pressed && !key.Echo && key.Keycode == Key.Escape) CloseHelp();
            GetViewport().SetInputAsHandled(); return;
        }
        if(_surface==Surface.Play&&_contextActions?.Expanded==true&&key.Pressed&&!key.Echo&&key.Keycode==Key.Escape)
        {CloseContextActions();GetViewport().SetInputAsHandled();return;}
        if(_roadWorkCard is not null&&key.Pressed&&!key.Echo&&key.Keycode==Key.Escape)
        {CloseRoadWork();GetViewport().SetInputAsHandled();return;}
        if(_roadWorkCard is not null&&key.Keycode is Key.Left or Key.Right or Key.Up or Key.Down or Key.Enter or Key.KpEnter or Key.Space)return;
        bool developerHandled = false;
        DeveloperInput(key, ref developerHandled);
        if (developerHandled) { GetViewport().SetInputAsHandled(); return; }
        if (!key.Pressed)
        {
            if (_waitRelease && !MovementHeld()) _waitRelease = false;
            return;
        }
        if (key.Echo) return;
        if(key.Keycode==Key.Home && CameraAllowed && GetViewport().GuiGetFocusOwner() is not (LineEdit or TextEdit))
        { ResetCamera(); GetViewport().SetInputAsHandled(); return; }
        if (_surface == Surface.Play && _tabletState.IsOpen && key.Keycode != Key.Escape) return;
        // A focused context button already processes its own keyboard activation/navigation.
        // Do not also dispatch the global selected command from the same key event.
        if(_surface==Surface.Play&&_contextActions is {} context&&GetViewport().GuiGetFocusOwner() is Control focused&&context.IsAncestorOf(focused)&&key.Keycode is Key.Enter or Key.KpEnter or Key.Space or Key.Left or Key.Right or Key.Up or Key.Down)
        {GetViewport().SetInputAsHandled();return;}
        if (_surface is Surface.Play or Surface.Debug && key.Keycode is Key.Left or Key.Right or Key.Up or Key.Down)
        {
            if(_surface==Surface.Play&&_contextActions is not null){_contextActions.Navigate(key.Keycode is Key.Right or Key.Down?1:-1);GetViewport().SetInputAsHandled();return;}
            if (_choices.Length > 0)
                _contextIndex = ( _contextIndex + (key.Keycode is Key.Right or Key.Down ? 1 : _choices.Length - 1)) % _choices.Length;
            _contextKey = "";
            Refresh();
            GetViewport().SetInputAsHandled();
            return;
        }
        if (_surface is Surface.Play or Surface.Debug && key.Keycode is Key.Enter or Key.KpEnter or Key.Space)
        {
            if(_surface==Surface.Play&&_contextActions is not null)_contextActions.ConfirmSelected();else ConfirmContext();
            GetViewport().SetInputAsHandled();
            return;
        }
        if(key.Keycode==Key.M&&_surface==Surface.Play&&!_tabletState.IsOpen){OpenCityMap();GetViewport().SetInputAsHandled();return;}
        if(key.Keycode==Key.Escape&&_surface==Surface.Play&&_tabletState.IsOpen){CloseTablet();GetViewport().SetInputAsHandled();return;}
        if (key.Keycode == Key.Escape)
        {
            if (_surface == Surface.Debug) OpenMenu();
            else if (_surface == Surface.Menu) ContinueGame();
            else OpenMenu();
            GetViewport().SetInputAsHandled();
            return;
        }
    }

    public override void _Process(double delta)
    {
#if DEBUG || DELSK_DEVELOPER
        if (_researchViewer is not null || _inspectionLoading || _labHold) return;
#endif
        UpdateCameraInput((float)delta);
        if (_left || _exitPending || _session is null || _surface is Surface.Maps or Surface.Worlds) return;
        try
        {
            long frameNow=System.Diagnostics.Stopwatch.GetTimestamp();
            if (_priorFrame!=0) _frames.Add(System.Diagnostics.Stopwatch.GetElapsedTime(_priorFrame,frameNow).TotalMilliseconds);
            _priorFrame=frameNow;
            _frameSampleSeconds += delta;
            _frameSampleCount++;
            _worstFrame = Math.Max(_worstFrame, delta);
            if (_frameSampleSeconds >= 1)
            {
                if (_fpsLabel is not null) _fpsLabel.Text = $"{_frameSampleCount / _frameSampleSeconds:0} FPS · max {_worstFrame * 1000:0.0} ms";
                if (OS.GetCmdlineUserArgs().Contains("--profile-frames"))
                    GD.Print(FormattableString.Invariant($"DELSK_FRAME fps={_frameSampleCount / _frameSampleSeconds:0.0} max_ms={_worstFrame * 1000:0.0} surface={_surface}"));
                _frameSampleSeconds = 0; _frameSampleCount = 0; _worstFrame = 0;
            }
            if (_skipNextFrame) { _skipNextFrame = false; return; }
            if (_waitRelease && !MovementHeld()) _waitRelease = false;
            bool modelWaiting=ModelFrame();AdvanceFeedback(delta);
            if(modelWaiting){DeveloperFrame();AnimateInterface(delta);return;}
            var priorTravel = _session.Engine.TravelOf(_human);
            SampleHeading();
            DeveloperFrame();
            if(_session.Engine.WaitingForBallots)
            {
                bool developer = false, advancing = false;
                DeveloperOwnsClock(ref developer, ref advancing);
                if (!advancing) { _session.PumpVoting(); Refresh(); }
                return;
            }
            long prior = _session.Engine.Tick;
            int priorQuantum = _session.Engine.TravelQuantum;
            long startStep=System.Diagnostics.Stopwatch.GetTimestamp();
            _scheduler.AdvanceElapsed(TimeSpan.FromSeconds(Math.Min(delta, 0.25)));
            if (_session.Engine.Tick!=prior) _ticks.Add(System.Diagnostics.Stopwatch.GetElapsedTime(startStep).TotalMilliseconds);
            var travel = _session.Engine.TravelOf(_human);
            if (_session.Engine.Tick != prior || _session.Engine.TravelQuantum != priorQuantum || travel != priorTravel) Refresh();
            AnimateInterface(delta);
        }
        catch (Exception failure) { _feedback = failure.Message; Refresh(); }
    }

    public override void _Notification(int what)
    {
        if (_left || _exitPending) return;
        if (_quitHandling && (what is (int)NotificationWMCloseRequest or (int)NotificationWMGoBackRequest))
        {
            ExitGame();
            return;
        }
        if (what is (int)NotificationApplicationPaused or (int)NotificationApplicationFocusOut or (int)NotificationWMMouseExit)
            CancelCamera();
        if (what == NotificationApplicationPaused) _suspended = true;
        else if (what == NotificationApplicationFocusOut) _unfocused = true;
        else if (what == NotificationApplicationResumed) { _suspended = false; _skipNextFrame = true; }
        else if (what == NotificationApplicationFocusIn) { _unfocused = false; _skipNextFrame = true; }
        else return;

        if (_session is null) return;
        if (what is (int)NotificationApplicationPaused or (int)NotificationApplicationFocusOut)
        {
            _waitRelease = true;
            CloseContextActions();
            bool developer = false, advancing = false;
            DeveloperOwnsClock(ref developer, ref advancing);
            if (!advancing || _suspended) TrySaveCurrent();
        }
        ApplyPause();
        Refresh();
    }

    private int _newNpcCount=3;
    private string? _userMapPath;
    private string? _startingIndustry, _preliminaryIndustry;
    private ulong? PreviewSeed => ulong.TryParse(_mapSelection?.SeedText, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : null;
    private OrdinaryGameResolution ResolveNewGame(string key,int count,bool allowUnassigned=false)
    {
        var map=ReadMap(key);
        var economy=ReadEconomy(key);
        VNextBalance? full=null;
        if(economy.VNext is {} provenance)
        {var read=VNextBalanceReader.Read(System.Text.Encoding.UTF8.GetBytes(Text("Play.vnext-balance.json")));if(!read.IsValid || read.Sha256!=provenance.FullBalanceSha256)throw new InvalidOperationException("Full balance/profile mismatch");full=read.Balance;}
        string? industry=allowUnassigned?null:_startingIndustry;
        return OrdinaryNewGame.Resolve(map,economy,new(count,_newDifficulty.ToString(),Seed:allowUnassigned?PreviewSeed:_newSeed,StartingIndustry:industry,PreliminaryIndustry:allowUnassigned?null:_preliminaryIndustry,AllowUnassigned:allowUnassigned&&industry is null),vnextBalance:full);
    }
    private OrdinaryGameResolution ResolveUserMap(string path,EconomyProfile economy, int? previewCount=null)
    {
        var draft=MapDraft.Parse(System.IO.File.ReadAllText(path));
        var problems=draft.Problems();
        if(problems.Count>0)throw new InvalidOperationException(string.Join('\n',problems));
        int npcs=Math.Clamp(previewCount??_newNpcCount,3,Math.Max(3,Math.Min(10,draft.MaxParticipants-1)));
        VNextBalance? full=null;
        if(economy.VNext is {} provenance)
        {var read=VNextBalanceReader.Read(System.Text.Encoding.UTF8.GetBytes(Text("Play.vnext-balance.json")));if(!read.IsValid || read.Sha256!=provenance.FullBalanceSha256)throw new InvalidOperationException("Full balance/profile mismatch");full=read.Balance;}
        return UserMaps.Start(draft,economy,new(npcs,_newDifficulty.ToString(),Seed:previewCount.HasValue?PreviewSeed:_newSeed,
            StartingIndustry:previewCount.HasValue?null:_startingIndustry,PreliminaryIndustry:previewCount.HasValue?null:_preliminaryIndustry,
            AllowUnassigned:previewCount.HasValue),full);
    }
    private ScenarioDefinition ReadMap(string key)
    {
        // An explicit pre-I4 research profile retains its historical map snapshot.
        // Ordinary starts without an override always use the current versioned worlds.
        bool legacy = false;
        if (key == PlayMaps.CompactValley && OS.GetCmdlineUserArgs().Contains("--economy"))
        {
            string id = ReadEconomy(key).Id;
            legacy = id is not (VNextMobileEquipmentProfile.ProfileId or VNextEquipmentClassesProfile.ProfileId
                or VNextWageScheduleProfile.ProfileId or VNextResourceRightsProfile.ProfileId
                or VNextStartingSpecializationProfile.ProfileId or VNextProvincialSupportProfile.ProfileId)
                && !EconomyCatalog.Choices.Any(entry => entry.Id == id);
        }
        return JsonSerializer.Deserialize<ScenarioDefinition>(Text(legacy?PlayMaps.Resource(key):PlayMaps.NewGameResource(key)),SimulationJson.Options)??throw new InvalidOperationException(key);
    }

    private void DismissMaps()
    {
        if (_mapSelection is not { } setup) return;
        _mapSelection = null;
        _newNpcCount = setup.NpcCount;
        _newMapKey = setup.SelectedMap;
        _newDifficulty = setup.Difficulty;
        _newModel = setup.ModelConfiguration;
        _newEntrepreneur = setup.EntrepreneurV2;
        _newLiving = setup.EntrepreneurV11;
        _newIndustrial = setup.EntrepreneurV12;
        _startingIndustry = setup.SelectedIndustry;
        _preliminaryIndustry = setup.PreliminaryIndustry;
        RemoveChild(setup);
        setup.QueueFree();
    }

    private void ShowMaps()
    {
        PauseForWorldSelection(Surface.Maps);
        DismissWorlds();
        DismissMaps();
        var (worlds, _) = FindSavedWorlds();
        var setup = new MapSelectionScreen(_language, _session is not null || _lastWorld is not null, ReadMap,
            _newMapKey, _newDifficulty, _newModel, _newNpcCount, (key,count)=>ResolveNewGame(key,count,allowUnassigned:true).Scenario, _friendly,
            showHome:true,recent:worlds.FirstOrDefault(world=>world.Id==(_worldId??_lastWorld)),
            realEconomy:_newRealEconomy, selectEconomy:OS.GetCmdlineUserArgs().Contains("--economy") ? null : real=>_newRealEconomy=real, entrepreneurV2:_newEntrepreneur, entrepreneurV11:_newLiving, entrepreneurV12:_newIndustrial);
        setup.UserPreview = path => ResolveUserMap(path,ReadEconomy(PlayMaps.CompactValley),
            MapHandoff.Play is not null ? MapHandoff.Npcs : setup.NpcCount).Scenario;
        _mapSelection = setup;
        setup.MapChosen += BeginMap;
        setup.Continued += ContinueLastWorld;
        setup.WorldsRequested += ShowWorlds;
        setup.SettingsRequested += OpenGameSettings;
        setup.QuitRequested += ExitGame;
        setup.MapEditorRequested += () => OpenMapEditor(null);
        setup.TradeDemoRequested += () => CallDeferred(nameof(OpenTradeDemo));
        setup.UserMapEdit += OpenMapEditor;
        setup.UserMapChosen += BeginUserMap;
        AddChild(setup);
#if DEBUG || DELSK_DEVELOPER
        var tools=new VBoxContainer();
        AddResearchLabButton(tools);
        AddInspectionButton(tools);
        setup.AddHomeToolGroup(tools);
#endif
        if (MapHandoff.Play is { } pending)
        {
            _userMapPath = pending;
            _newNpcCount = MapHandoff.Npcs;
            _newDifficulty = MapHandoff.Difficulty;
            CallDeferred(nameof(OfferPendingUserPlay));
        }
    }

    private void OpenTradeDemo()
    {
        if (!TrySaveCurrent()) return;
        GetTree().SetMeta("trade_demo_language", _language);
        GetTree().ChangeSceneToFile("res://TradeDemo.tscn");
    }

    private void OfferPendingUserPlay()
    {
        if (_userMapPath is not { } path || _mapSelection is null) return;
        _mapSelection.OpenSetup();
        _mapSelection.EnsureSpecialization(()=>BeginUserMap(path),()=>{_userMapPath=null;MapHandoff.ClearPlay();});
    }

    private void BeginUserMap(string path) => BeginConfiguredMap(PlayMaps.CompactValley, path);

    private void BeginMap(string key) => BeginConfiguredMap(key, null);

    private void BeginConfiguredMap(string key, string? path)
    {
        if (_mapSelection is not { } setup) return;
        ulong seed = 0;
        if (setup.SeedText.Length > 0 && !ulong.TryParse(setup.SeedText, NumberStyles.None, CultureInfo.InvariantCulture, out seed))
        {
            ShowSaveError(L("Введите целое неотрицательное число для seed карты.", "Enter a whole non-negative number for the map seed."));
            return;
        }

        try { setup.ModelConfiguration?.Validate(); }
        catch (ArgumentException)
        {
            ShowSaveError(L("Проверьте имя модели и настройки.", "Check the model name and settings."));
            return;
        }

        _newSeed = setup.SeedText.Length == 0 ? null : seed;
        _newWorldName = setup.WorldName.Length == 0 ? null : setup.WorldName;
        _newMapKey = key;
        _newNpcCount = MapHandoff.Play is not null ? MapHandoff.Npcs : setup.NpcCount;
        _newDifficulty = MapHandoff.Play is not null ? MapHandoff.Difficulty : setup.Difficulty;
        _newModel = setup.ModelConfiguration;
        _newEntrepreneur = setup.EntrepreneurV2;
        _newLiving = setup.EntrepreneurV11;
        _newIndustrial = setup.EntrepreneurV12;
        _startingIndustry = setup.SelectedIndustry;
        _preliminaryIndustry = setup.PreliminaryIndustry;
        _userMapPath = path;
        if (TryStart("economy", false, key))
        {
            MapHandoff.ClearPlay();
            // Закончили настройку конкретной партии. Следующая новая форма получит актуальные версии.
            _newMapKey = PlayMaps.Default;
            _newRealEconomy = EconomyCatalog.CurrentChoice;
        }
        _userMapPath = null;
        _newSeed = null;
        _newWorldName = null;
    }

    private void Start(string mode, bool hold) => StartOnMap(mode, hold, _mapKey);

    private void StartOnMap(string mode, bool hold, string mapKey)
    {
        GameControllerRuntime? controllers = null;
        try
        {
            ScenarioDefinition scenario;
            GameSession session;
            if (mode == "trip")
            {
                scenario = JsonSerializer.Deserialize<ScenarioDefinition>(Text("Play.logistics-cycle.json"), SimulationJson.Options)
                    ?? throw new InvalidOperationException("Play.logistics-cycle.json");
                session = new GameSession(new SimulationEngine(scenario));
                ScriptedScenarios.PrepareVisibleTrip(session, scenario);
                hold = true;
            }
            else
            {
                var controllerName = mode == "politics" ? "Play.baseline-politics-controllers.json" : "Play.baseline-controllers.json";
                var config = JsonSerializer.Deserialize<AutonomousConfiguration>(Text(controllerName), SimulationJson.Options)
                    ?? throw new InvalidOperationException(controllerName);
                if (mode == "economy")
                {
                    var economy = ReadEconomy(mapKey);
                    var resolved = _userMapPath is { } path ? ResolveUserMap(path, economy) : ResolveNewGame(mapKey, _newNpcCount);
                    scenario = resolved.Scenario;
                    config = config.ForOrdinary(scenario, resolved.HumanActorId, resolved.Controllers);
                    config = config with { Npcs = config.Npcs.Select(n => AlgorithmicController.WithEconomy(n, economy.Npc)).ToArray() };
                }
                else scenario = JsonSerializer.Deserialize<ScenarioDefinition>(Text("Play.baseline-politics.json"), SimulationJson.Options)
                    ?? throw new InvalidOperationException("Play.baseline-politics.json");
                session = new GameSession(new SimulationEngine(scenario));
                controllers = AttachGameControllers(session, scenario, config, mode == "economy");
            }
            string id = _worlds.Create(session, _newWorldName, mode);
            AdoptWorld(id, mode, session, scenario, controllers, hold, usedBackup: false);
        }
        catch
        {
            if (!ReferenceEquals(_controllers, controllers)) controllers?.Dispose();
            throw;
        }
    }

    private void RebuildChrome()
    {
        if (_left || _session is null) return;
        CloseRoadWork();DismissHelp();
        BuildChrome();
        Refresh();
    }

    private void ApplyPause()
    {
        if (_session is null) return;
        bool developer = false, advancing = false;
        DeveloperOwnsClock(ref developer, ref advancing);
        bool paused = _userPaused || developer || _tabletState.IsPaused(_surface != Surface.Play || _suspended || _unfocused || _helpOverlay is not null || _session.Engine.WaitingForBallots || ModelBarrier);
        if(_stick is not null)_stick.Visible=!paused&&_contextActions?.Expanded!=true&&_roadWorkCard is null&&!(_tabletState.Kind==TabletKind.Object&&_objectKind=="equipment"&&_scenario.Economy?.Fleet?.EquipmentDealerVersion is 1 or 2);
        if(!CameraAllowed)CancelCamera();
        if(paused&&!_session.Paused){StopHeading();_waitRelease=true;}
        if (_session.Paused != paused) _scheduler.SetPaused(paused);
        FeedbackPause();
    }

    private void StepOne()
    {
        if (_surface != Surface.Debug) return;
        try
        {
            if (_pending is { } action)
            {
                Track(_session.Send(_human, action), action);
                _pending = null;
            }
            _scheduler.SetPaused(false);
            _session.CompleteTravelTick();
        }
        catch (Exception failure) { _feedback = failure.Message; }
        ApplyPause();
        Refresh();
    }

    private void Select(GameAction action)
    {
        _pending = action;
        _feedback = T("command.selected");
        Refresh();
    }

    private void Offer(GameAction action)
    {
        if (_surface == Surface.Play) Submit(action);
        else Select(action);
    }

    private void ConfirmContext()
    {
        if (_choices.Length == 0) return;
        ConfirmContextChoice(_choices[Math.Clamp(_contextIndex,0,_choices.Length-1)]);
    }
    private void ConfirmContextChoice(ContextChoice choice)
    {
        var view = PlayerDesk.Read(_session.Engine, _human);
        var current = CurrentContext(view);
        if(_surface==Surface.Play&&_contextActions is {} panel)
        {
            string scope=ContextActions.Scope(view);
            if(scope!=panel.Selection.Scope){_contextMessage=L("Контекст изменился. Выберите действие заново.","Context changed. Select the action again.");Refresh();return;}
            panel.Selection.Update(scope,current);panel.Selection.Pending=WaitingCommand;
            if(!panel.Selection.TryChoose(choice,out _)){_contextMessage=WaitingCommand?T("command.sent"):choice.Enabled?L("Действие изменилось. Выберите его заново.","Action changed. Select it again."):choice.Details;Refresh();return;}
        }
        var valid = current.FirstOrDefault(c => c.Key == choice.Key);
        if(valid is null||valid.Command!=choice.Command){_contextMessage=L("Действие изменилось. Выберите его заново.","Action changed. Select it again.");Refresh();return;}
        if(choice.Command is not null&&WaitingCommand)return;
        _contextMessage="";
        choice = valid;
        if (!choice.Enabled) { _feedback = choice.Details; _gain = ""; _trackedId = null; Refresh(); return; }
        if(view.Retail is not null && choice.Command is { Kind: ActionKind.BuyPlot or ActionKind.BuyResource or ActionKind.LeaseResource } property)
        {
            OpenMarketTablet(0);
            _exchangeTablet?.Shops?.FocusProperty(view,property);
            _exchangeTablet?.SelectPage(10);
            return;
        }
        if(choice.Key.StartsWith("local-transfer:",StringComparison.Ordinal))
        {var parts=choice.Key.Split(':');OpenPlayerTablet();_playerTablet?.OpenTransfer(long.Parse(parts[1],CultureInfo.InvariantCulture),long.Parse(parts[2],CultureInfo.InvariantCulture));return;}
        if(choice.Key.StartsWith("section:",StringComparison.Ordinal)){OpenCitySection(choice.Key[8..]);return;}
        if(choice.Key.StartsWith("truck:",StringComparison.Ordinal)){OpenCitySection("fleet",long.Parse(choice.Key[6..],CultureInfo.InvariantCulture));return;}
        if(choice.Key.StartsWith("road-work:",StringComparison.Ordinal)){OpenRoadWork(long.Parse(choice.Key[10..],CultureInfo.InvariantCulture));return;}
        if (choice.Key.StartsWith("object:", StringComparison.Ordinal))
        {
            var parts = choice.Key.Split(':'); OpenObjectTablet(parts[1],long.Parse(parts[2],CultureInfo.InvariantCulture)); return;
        }
        if (choice.Key.StartsWith("card:", StringComparison.Ordinal))
        {
            _selectedEnterprise = long.Parse(choice.Key["card:".Length..], CultureInfo.InvariantCulture);
            if (_surface == Surface.Play) { OpenEnterpriseTablet(_selectedEnterprise); return; }
            _cardsSignature = "";
            Refresh();
            return;
        }
        if (choice.Key.StartsWith("market:", StringComparison.Ordinal))
        { OpenMarketTablet(long.Parse(choice.Key[7..], CultureInfo.InvariantCulture)); return; }
        if(choice.Key=="city"){_playerTab=3;OpenPlayerTablet();return;}
        if(choice.Key=="dealership"){if(_scenario.Economy?.FreeTrade==true){OpenDealer(false);}else if(_scenario.Economy?.Fleet is not null){OpenCitySection("dealer");}else OpenHelp("dealership");return;}
        if (choice.Key == "exchange") { OpenCapitalTablet(); return; }
        if (choice.Key == "provincial") { OpenProvincial(); return; }
        if (choice.Command is { } action)
        {string? prior=_trackedId;Offer(action);if(_surface==Surface.Play&&_trackedId!=prior)_contextCommandId=_trackedId;Refresh();}
    }

    private readonly List<ProgressBar> _harvestBars = [];

    private void RebuildContext()
    {
        _harvestBars.Clear();
        if (_contextHost is not null) FillPlayContext(_contextHost, PlayerDesk.Read(_session.Engine, _human));
        if (_debugContext is not null) FillContext(_debugContext);
    }

    private void FillContext(VBoxContainer host)
    {
        _harvestBars.Clear();
        foreach (Node child in host.GetChildren()) child.QueueFree();
        _contextFirst = Math.Clamp(_contextIndex - 1, 0, Math.Max(0, _choices.Length - 3));
        for (int i = _contextFirst; i < Math.Min(_choices.Length, _contextFirst + 3); i++)
        {
            int index = i;
            var button = new Button
            {
                Text = (i == _contextIndex ? "› " : "") + _choices[i].Label,
                TooltipText = _choices[i].Label + "\n" + _choices[i].Details,
                Disabled = !_choices[i].Enabled,
                FocusMode = FocusModeEnum.None,
                Alignment = HorizontalAlignment.Left,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis
            };
            button.Pressed += () =>
            {
                _contextIndex = index;
                ConfirmContext();
            };
            host.AddChild(button);
            if (_choices[i].Command?.Kind == ActionKind.StopHarvest)
            {
                button.CustomMinimumSize = new Vector2(0, 38);
                var bar = new ProgressBar { ShowPercentage = false, MinValue = 0, MaxValue = 100,
                    MouseFilter = MouseFilterEnum.Ignore, AnchorRight = 1, AnchorTop = 1, AnchorBottom = 1,
                    OffsetLeft = 6, OffsetRight = -6, OffsetTop = -7, OffsetBottom = -2 };
                bar.AddThemeStyleboxOverride("fill", new StyleBoxFlat { BgColor = new Color("77ba88"),
                    CornerRadiusTopLeft = 2, CornerRadiusTopRight = 2, CornerRadiusBottomLeft = 2, CornerRadiusBottomRight = 2 });
                button.AddChild(bar);
                _harvestBars.Add(bar);
            }
        }
            if (_choices.Length > 0)
            host.AddChild(new Label { Text = $"{_contextIndex + 1}/{_choices.Length} · " +
                (_surface == Surface.Debug
                    ? PlayerText.Local(_language, "↑↓ выбор · Enter / Space выбрать, затем Один тик · ", "↑↓ select · Enter / Space queue, then One tick · ")
                    : PlayerText.Local(_language, "↑↓ выбор · Enter / Space подтвердить · ", "↑↓ select · Enter / Space confirm · ")) + _choices[_contextIndex].Details,
                AutowrapMode = TextServer.AutowrapMode.WordSmart, MaxLinesVisible = 2,
                TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis });
    }

    private void Submit(GameAction action)
    {
        if (action.Kind is ActionKind.StartHarvesting or ActionKind.StopHarvest && WaitingCommand) return;
        if (_tabletState.IsOpen)
        {
            if (!_tabletState.ValidateLocation(PlayerDesk.Read(_session.Engine,_human),_scenario)) { CloseTablet(); return; }
            if (WaitingCommand) return;
        }
        _tabletError = "";
        try
        {
            Track(_session.Send(_human, PlayerDesk.Check(action)), action);
            if (_tabletState.IsOpen) _tabletCommand = _trackedId;
            _pending = null;
            _feedback = T("command.sent");
        }
        catch (Exception failure) { _feedback = failure.Message; if (_tabletState.IsOpen) _tabletError = failure.Message; }
        Refresh();
    }

    private void Track(string id, GameAction action)
    {
        _trackedId = id;
        _trackedKind = action.Kind;
        _trackedStopOrders = action.Kind == ActionKind.SetSupplyPolicy && !action.Enabled;
        _trackedItem = action.ItemId;
        _gain = "";
    }

    private void Refresh()
    {
        if (_status is null || _session is null || _surface is Surface.Maps or Surface.Worlds) return;
        var view = PlayerDesk.Read(_session.Engine, _human);
        if(_surface!=Surface.Play||_tabletState.IsOpen||_helpOverlay is not null||_roadWorkCard is not null)CloseContextActions();
        if(_bottomChrome is not null)_bottomChrome.Visible=_surface==Surface.Play&&!_tabletState.IsOpen&&_helpOverlay is null&&_roadWorkCard is null;
        RefreshVoting();
        var actor = view.Participant;
        var travelOffset = _session.Engine.TravelOf(_human);
        if (_tabletState.IsOpen && !_tabletState.ValidateLocation(view,_scenario))
        { DropTabletPanel(); ApplyPause(); ApplySurface(); }
        bool paused = _session.Paused;
        var frame = Presentation.Read(_scenario, _session.Engine, _human.Value);
        if (_surface == Surface.Play || paused) _stage?.Show(frame, paused, _selectedEnterprise, T("you"), _surface == Surface.Play, _language, _session.Engine.TravelQuantum, _showOwnership);
        _stage?.ShowBuildingStates(view,_language);
        _stage?.ShowActivity(view);
        _stage?.ShowRoadWorkEffects(view);
        if (_surface == Surface.Debug) _board?.Show(frame, _cellX, _cellZ);
        if (_surface == Surface.Play && view.ProvincialProgram is { Status: "Offered" } && !_provincialIntro)
        { _provincialIntro = true; OpenProvincial(view); }
        else if (_provincial is { Visible: true }) _provincial.Show(view, _language, WaitingCommand, Offer, _friendly);
        var pack = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        string stock = pack.Stock.Length == 0 ? T("inventory.empty")
            : string.Join(", ", pack.Stock.OrderBy(s => s.ItemId, StringComparer.Ordinal).Select(s => $"{PlayerText.Item(_language, s.ItemId)} ×{s.Quantity}"));
        string inventory = $"{T("inventory.title")}: {stock}\n{T("inventory.capacity")} {pack.OccupiedVolume}/{pack.Capacity}";
        if (_inventoryLabel is not null) _inventoryLabel.Text = inventory;
        if (_playInventory is not null) _playInventory.Text = _friendly ? (view.Handcart?.Attached == true ? L("Тележка ", "Cart ") : L("Рюкзак ", "Pack ")) + pack.OccupiedVolume + "/" + pack.Capacity : HudStock(view, pack);
        UpdateHudGoods(pack);
        var next = CurrentContext(view);
        _contextIndex = PlayContext.Keep(_contextIndex, _choices, next);
        if (WaitingCommand)
            next = next.Select(c => c.Command is not null
                ? c with { Enabled = false, Details = T("command.sent") } : c).ToArray();
        _choices = next;
        if(_previewKey.Length>0&&next.All(c=>c.Key!=_previewKey)){_previewKey="";_stage?.SetPreview([]);}
        string contextKey = _contextIndex.ToString(CultureInfo.InvariantCulture) + "|" + string.Join(",", next.Select(c => $"{c.Key}:{c.Label}:{c.Enabled}:{c.Details}"));
        if(_surface==Surface.Play&&_contextHost is not null)FillPlayContext(_contextHost, view);
        if (contextKey != _contextKey) { _contextKey = contextKey; if(_debugContext is not null)FillContext(_debugContext); }
        foreach (var bar in _harvestBars)
        {
            bar.Value = HarvestProgress.Percent(view.Harvest, view.Tick, _session.Engine.TravelQuantum);
            bar.TooltipText = PlayerText.Local(_language, "Текущий цикл", "Current cycle") + $": {bar.Value:0}%";
        }
        if (_tooltip is not null)
        {
            int hx = _hoverX ?? actor.Position.X, hz = _hoverZ ?? actor.Position.Z;
            _tooltip.Text = PlayContext.Hover(frame, view, hx, hz, _language);
            _tooltip.Visible = _hoverX.HasValue && _hoverZ.HasValue && !_tabletState.IsOpen && _helpOverlay is null && frame.Markers.Any(m => m.X == hx && m.Z == hz);
            var cell=new Cell(hx,hz);
            var ownPlot=view.Plots.FirstOrDefault(p=>p.Position==cell);
            bool ownGround=ownPlot?.OwnerId==view.Participant.Id && view.Storage?.Ground.Any(g=>g.PlotId==ownPlot.Id.Value)==true;
            var ownStore=view.Buildings.FirstOrDefault(b=>b.OwnerId==view.Participant.Id && b.Footprint.Contains(cell) && b.Kind is BuildingKind.Warehouse or BuildingKind.Shop);
            _holdingKind=ownGround?"ground":ownStore is not null?"building":"";
            _holdingId=ownGround?ownPlot!.Id.Value:ownStore?.Id.Value??0;
            _plotId=ownPlot?.Id.Value??0;_plotX=hx;_plotZ=hz;
            bool hover=_hoverX.HasValue && !_tabletState.IsOpen && _helpOverlay is null;
            if(_openStorage is not null)_openStorage.Visible=hover && _holdingKind.Length>0;
            if(_openPlot is not null)_openPlot.Visible=hover && _plotId>0;
        }
        RefreshRoadWork(view);
        PollHarvest(view);
        _feedback = Describe(view);
        _status.Text = $"{T(paused ? "paused" : "running")}  {T("tick")}: {_session.Engine.Tick}\n" +
            $"{T("position")}: ({actor.Position.X}, {actor.Position.Z}) +({travelOffset.OffsetX}, {travelOffset.OffsetZ})  {T("busy")}: {T(actor.Busy ? "yes" : "no")}\n" +
            $"{T("npc.title")}: " + string.Join("; ", view.LaborMarket.Where(g => g.OwnerId != _human).Select(g => $"{g.OwnerId.Value} {g.Role} {g.Headcount}/{g.Capacity}"));
        _feedbackLabel.Text = _feedback;
        UpdatePlayNotice();
        StorageNotice(view);UpdateCityExperience(view);
        int unread=_cityNotices.Count(n=>n.Unread);
        if(_hudNotices is not null){_hudNotices.Visible=unread>0;_hudNotices.Text="● "+unread;}
        if(_accountNotice is not null)
        {
            long debt=view.PersonalAccount?.DebtMinor??0;
            _accountNotice.Text=_friendly?PlayerText.Money(view.AvailableCashMinor, _language):L("Счёт","Account")+(view.PersonalAccount?.UnreadCount>0?" ●":"");
            _accountNotice.TooltipText=L("Свободно ","Available ")+PlayerText.Money(view.AvailableCashMinor, _language)+L(" · баланс "," · balance ")+PlayerText.Money(view.CashMinor, _language)+(debt>0?L(" · долг "," · debt ")+PlayerText.Money(debt, _language):"");
            var ink=debt>0?new Color("6a4a16"):new Color("24312d");
            foreach(string state in new[]{"font_color","font_hover_color","font_pressed_color","font_hover_pressed_color","font_focus_color"})
                _accountNotice.AddThemeColorOverride(state,ink);
            _accountNotice.Modulate=Colors.White;
        }
        if (_gameClock is not null)
        {
            string time=GameTime(view.Tick);
            bool narrowClock=GetViewportRect().Size.X<520&&_friendly;
            _gameClock.Text=(narrowClock?time[..5]:"◷ "+time)+(_session.Paused?"  Ⅱ":"  ▸");
            _gameClock.TooltipText=_userPaused?L("Продолжить","Resume"):L("Пауза","Pause");
        }
        UpdateGoal(view);
        SyncGuide(actor.Position);
        if (_cellLabel is not null) _cellLabel.Text = CellText(frame);
        string signature = _selectedEnterprise + "|" + CardSignature(view);
        if (signature != _cardsSignature)
        {
            _cardsSignature = signature;
            FillCards(view, _cards);
            if (_tabletPolitics is not null)
            { FillPolitics(view,_tabletPolitics); }
        }
        RefreshTablet(view);SyncSideFrame();
    }

    private string HudStock(PlayerView view, InventoryView pack) =>
        $"{PlayerText.Money(view.CashMinor, _language)} · {(view.Handcart?.Attached == true ? L("Тележка","Cart") : L("Рюкзак","Pack"))} {pack.OccupiedVolume}/{pack.Capacity}";

    private void UpdateHudGoods(InventoryView pack) => _hudGoods?.ShowInventory(pack, _language);

    private static string CardSignature(PlayerView view) =>
        string.Join(";", view.Enterprises.Select(e => $"{e.Id.Value}:{e.Enabled}:{e.ReasonCode}:{e.RecipeId}")) + "|" +
        string.Join(";", view.Employment.Select(g => $"{g.Id.Value}:{g.Role}:{g.Headcount}:{g.WageMinor}:{g.PendingWageMinor}")) + "|" +
        string.Join(";", view.Logistics.Select(l => $"{l.Id.Value}:{l.EnterpriseId.Value}:{l.Enabled}:{l.InboundEnabled}:{l.ReasonCode}")) + "|" +
        string.Join(";", view.Buildings.Select(b => b.Id.Value)) + "|" +
        string.Join(";", view.Inventories.Select(i => $"{i.Id}:{i.OccupiedVolume}:" + string.Join(",", i.Stock.Select(s => $"{s.ItemId}:{s.Quantity}:{s.Reserved}")))) + "|" +
        string.Join(";", view.Support.Proposals.Select(p => $"{p.Id}:{p.Status}")) + "|" +
        view.Elections.NextElectionId?.Value + ":" + view.Elections.OwnChoice?.Value;

    private void FillCards(PlayerView view, Container host)
    {
        foreach (Node child in host.GetChildren()) child.QueueFree();
        if (view.Enterprises.Length == 0) host.AddChild(new Label { Text = T("no.enterprise") });
        foreach (var enterprise in view.Enterprises)
        {
            var card = new VBoxContainer();
            host.AddChild(card);
            card.AddChild(new Label { Text = (enterprise.Id.Value == _selectedEnterprise ? T("selected") + " " : "") + $"#{enterprise.Id.Value}  {enterprise.RecipeId}" });
            var work = Section("card.work");
            card.AddChild(work);
            work.AddChild(new Label { Text = $"{enterprise.ReasonCode}  {enterprise.Staff}/{enterprise.StaffCapacity}" });
            foreach (var inventory in view.Inventories.Where(i => i.Id == enterprise.InputId || i.Id == enterprise.OutputId))
            {
                string goods = string.Join(", ", inventory.Stock.Select(s => PlayerText.Item(_language, s.ItemId) + $" ×{s.Quantity}"));
                work.AddChild(new Label { Text = PlayerText.Local(_language, inventory.Id == enterprise.InputId ? "Вход: " : "Выход: ", inventory.Id == enterprise.InputId ? "Input: " : "Output: ") +
                    (goods.Length == 0 ? T("inventory.empty") : goods) + $" · {inventory.OccupiedVolume}/{inventory.Capacity}", AutowrapMode = TextServer.AutowrapMode.WordSmart });
            }
            if (enterprise.Staff == 0) work.AddChild(new Label { Text = PlayerText.Local(_language, "Для найма включите работу, внесите сырьё и обеспечьте зарплату. Найм постепенный.", "Enable production, supply inputs and afford wages. Hiring is gradual."), AutowrapMode = TextServer.AutowrapMode.WordSmart });
            Button(work, enterprise.Enabled ? "work.stop" : "work.start", () => Offer(PlayerDesk.Work(enterprise.Id.Value, !enterprise.Enabled)));
            var recipe = _scenario.Recipes.Single(r => r.Id == enterprise.RecipeId);
            foreach(var ingredient in recipe.Ingredients)Button(work, "transfer.input", () => Offer(PlayerDesk.Transfer(view.Participant.InventoryId.Value, enterprise.InputId.Value, ingredient.ItemId, 1)));
            foreach (var stock in view.Inventories.Single(i => i.Id == enterprise.OutputId).Stock.Where(s => s.Quantity > s.Reserved))
            {
                var take = new Button { Text = PlayerText.Local(_language, "Забрать ", "Take ") + PlayerText.Item(_language, stock.ItemId) + " ×1", FocusMode = FocusModeEnum.None };
                string item = stock.ItemId;
                take.Pressed += () => Offer(PlayerDesk.Transfer(enterprise.OutputId.Value, view.Participant.InventoryId.Value, item, 1));
                work.AddChild(take);
            }
            var wages = Section("card.wages");
            card.AddChild(wages);
            var production = view.Employment.Single(g => g.Role == EmploymentRole.Production && g.Id.Value == enterprise.Id.Value);
            WageRow(wages, production);
            var supplies = Section("card.supplies");
            card.AddChild(supplies);
            var logistics = view.Logistics.OrderByDescending(x=>x.VehicleId>0).FirstOrDefault(l => l.EnterpriseId == enterprise.Id);
            if (logistics is null) Button(supplies, "supplies.buy", () => Offer(PlayerDesk.BuyLogistics(enterprise.Id.Value)));
            else
            {
                supplies.AddChild(new Label { Text = logistics.ReasonCode });
                Button(supplies, logistics.Enabled ? "supplies.output.off" : "supplies.output.on",
                    () => Offer(PlayerDesk.Supplies(logistics.Id.Value, LogisticsDirection.Output, !logistics.Enabled)));
                Button(supplies, logistics.InboundEnabled ? "supplies.inbound.off" : "supplies.inbound.on",
                    () => Offer(PlayerDesk.Supplies(logistics.Id.Value, LogisticsDirection.Inbound, !logistics.InboundEnabled)));
                var crew = view.Employment.Single(g => g.Id == logistics.GroupId);
                WageRow(wages, crew);
                foreach (var building in view.Buildings.Where(b => b.Kind is BuildingKind.Warehouse or BuildingKind.Shop))
                {
                    Button(supplies, "supplies.send", () => Offer(PlayerDesk.SendProduct(logistics.Id.Value, building.InputId.Value, true)));
                    Button(supplies, "supplies.fetch", () => Offer(PlayerDesk.FetchInput(logistics.Id.Value, building.InputId.Value, true)));
                }
            }
        }
        FillPolitics(view,host);
    }

    private void FillPolitics(PlayerView view,Container host)
    {
        var panel=host.GetChildren().OfType<CityPoliticsPanel>().FirstOrDefault();if(panel is null){panel=new(_language,action=>Offer(action));host.AddChild(panel);}panel.ShowData(view,WaitingCommand);
    }

    private void WageRow(Container parent, EmploymentView group)
    {
        long shown = group.PendingWageMinor ?? group.WageMinor;
        parent.AddChild(new Label { Text = $"{group.Role} {group.Headcount}/{group.Capacity} {PlayerText.Pay(shown, _language, group.Role, _scenario.Economy?.Workshops)}" });
        var row = new HBoxContainer();
        parent.AddChild(row);
        Button(row, "wage.raise", () => Offer(PlayerDesk.Wage(group.Id.Value, shown + (_scenario.Economy ?? new()).PlayerWageStepMinor)));
        Button(row, "wage.lower", () => Offer(PlayerDesk.Wage(group.Id.Value, Math.Max(0, shown - (_scenario.Economy ?? new()).PlayerWageStepMinor))));
    }

    private VBoxContainer Section(string key)
    {
        var box = new VBoxContainer();
        box.AddChild(new Label { Text = T(key) });
        return box;
    }

    private void EnsureStage()
    {
        if (_stage is not null) return;
        _view = new SubViewportContainer { Stretch = true, MouseFilter = MouseFilterEnum.Stop };
        _view.SetAnchorsPreset(LayoutPreset.FullRect);
        _view.OffsetTop = 54;
        _view.OffsetBottom = 0;
        var viewport = new SubViewport
        {
            Size = new Vector2I(1100, 720),
            OwnWorld3D = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
            HandleInputLocally = false,
            GuiDisableInput = true
        };
        _stage = new PresentationStage();
        LoadCamera();
        _stage.CellChosen += OnCell;
        viewport.AddChild(_stage);
        _view.AddChild(viewport);
        _view.GuiInput += OnViewInput;
        AddChild(_view);
        MoveChild(_view, 0);
    }

    private void OnCell(int x, int z)
    {
        if (_surface != Surface.Play || x < 0 || z < 0 || x >= _scenario.MapWidth || z >= _scenario.MapHeight) return;
        _hoverX = x;
        _hoverZ = z;
        Refresh();
    }

    private void BuildChrome()
    {
        DeveloperReset();
        if(_votingPanel is not null){RemoveChild(_votingPanel);_votingPanel.QueueFree();_votingPanel=null;}
        DropTabletPanel();
        _playChrome?.QueueFree();
        _panel?.QueueFree();
        _menu?.QueueFree();
        EnsureStage();
        _playChrome = new Control { MouseFilter = MouseFilterEnum.Ignore };
        _playChrome.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_playChrome);
        BuildPlayHud();

        _panel = new ColorRect { Color = new Color("26383d"), MouseFilter = MouseFilterEnum.Stop };
        _panel.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_panel);
        var split = new VSplitContainer { SplitOffsets = [425] };
        split.SetAnchorsPreset(LayoutPreset.FullRect);
        split.OffsetLeft = 10; split.OffsetRight = -10; split.OffsetTop = 8; split.OffsetBottom = -8;
        _panel.AddChild(split);
        var mapColumn = new VBoxContainer { CustomMinimumSize = new Vector2(0, 230), SizeFlagsVertical = SizeFlags.ExpandFill };
        split.AddChild(mapColumn);
#if DEBUG && !DELSK_DEVELOPER
        mapColumn.AddChild(new Label { Name = "DebugBuildHint", AutowrapMode = TextServer.AutowrapMode.WordSmart,
            Text = L("Для режима бога экспортируйте проект с галочкой «Экспорт с отладкой» (Export With Debug).",
                "For god mode, export the project with Export With Debug checked.") });
#endif
        var mapToolbar = new HBoxContainer();
        mapColumn.AddChild(mapToolbar);
        DeveloperDebug(mapToolbar);
#if DEBUG || DELSK_DEVELOPER
        AddResearchLabButton(mapToolbar);
        AddInspectionButton(mapToolbar);
#endif
        mapToolbar.AddChild(new Label { Text = PlayerText.Local(_language, "Карта · пошаговый режим · " + PlayMaps.Name(_scenario, _language), "Map · step mode · " + PlayMaps.Name(_scenario, _language)), SizeFlagsHorizontal = SizeFlags.ExpandFill });
        var legendToggle = new Button { Text = PlayerText.Local(_language, "Легенда ▸", "Legend ▸"), FocusMode = FocusModeEnum.None };
        mapToolbar.AddChild(legendToggle);
        var mapRow = new HBoxContainer { SizeFlagsVertical = SizeFlags.ExpandFill };
        mapColumn.AddChild(mapRow);
        _board = new DebugBoard { SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        _board.CellChosen += OnDebugCell;
        mapRow.AddChild(_board);
        var legendScroll = new ScrollContainer { Visible = false, CustomMinimumSize = new Vector2(290, 0), HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
        mapRow.AddChild(legendScroll);
        legendToggle.Pressed += () =>
        {
            legendScroll.Visible = !legendScroll.Visible;
            legendToggle.Text = PlayerText.Local(_language, "Легенда ", "Legend ") + (legendScroll.Visible ? "▾" : "▸");
        };
        var legend = new GridContainer { Columns = 2 };
        legendScroll.AddChild(legend);
        foreach (var entry in _scenario.Participants.Select(p=>(p.Id==_human.Value?"player":"npc",p.Id.ToString(),WorldSkins.ActorName(p.Id,"ru"),WorldSkins.ActorName(p.Id,"en"))).Concat(new[]
        {
            ("resource", "wood", "Древесина", "Wood"), ("resource", "grain", "Зерно", "Grain"),
            ("resource", "milk", "Приём молочного сырья", "Dairy collection"), ("resource", "beet", "Свёкла", "Beet"),
            ("plot-free", "", "Свободный участок", "Free plot"), ("plot-own", "", "Ваш участок", "Your plot"),
            ("plot-foreign", "", "Чужой участок", "Other participant's plot"), ("plot-reserved", "", "Бронь", "Reserved plot"),
            ("shop-plot", "", "Место лавочки", "Assigned shop site"), ("corridor", "", "Проход", "Protected passage"),
            ("blocked", "", "Непроходимо", "Blocked"), ("production", "", "Предприятие", "Production"),
            ("warehouse", "", "Склад", "Warehouse"), ("shop", "", "Лавочка", "Shop"),
            ("capital", "", "Терминал столицы", "Capital terminal"), ("cargo", "", "Груз в пути", "Cargo in transit"),
            ("truck-home", "", "Грузовик без груза", "Empty truck"), ("equipment", "", "Добывающая техника", "Extraction equipment")
        }))
        {
            legend.AddChild(new LegendIcon { Kind = entry.Item1, Item = entry.Item2, CustomMinimumSize = new Vector2(34, 32) });
            legend.AddChild(new Label { Text = PlayerText.Local(_language, entry.Item3, entry.Item4), VerticalAlignment = VerticalAlignment.Center });
        }

        var scroll = new ScrollContainer { HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled, CustomMinimumSize = new Vector2(0, 210), MouseFilter = MouseFilterEnum.Stop };
        split.AddChild(scroll);
        var column = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        scroll.AddChild(column);
        var controls = new HBoxContainer();
        column.AddChild(controls);
        _fpsLabel = new Label(); controls.AddChild(_fpsLabel);
        Button(controls, "step", StepOne);
        Button(controls, "save", () => { SaveGame(); _feedback = T("save"); Refresh(); });
        Button(controls, "load", Load);
        Button(controls, "language", ChangeLanguage);
        controls.AddChild(new VSeparator());
        controls.AddChild(new Label { Text = T("new.session"), VerticalAlignment = VerticalAlignment.Center });
        Button(controls, "economy", () => { ShowMaps(); _mapSelection?.OpenSetup(); });
        Button(controls, "politics", () => TryStart("politics", true));
        Button(controls, "trip", () => TryStart("trip", true));
        var stateRow = new HBoxContainer();
        column.AddChild(stateRow);
        _status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        stateRow.AddChild(_status);
        _inventoryLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, SizeFlagsHorizontal = SizeFlags.ExpandFill };
        stateRow.AddChild(_inventoryLabel);
        _cellLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        column.AddChild(_cellLabel);
        _feedbackLabel = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
        column.AddChild(_feedbackLabel);
        var moves = new HBoxContainer();
        column.AddChild(moves);
        Button(moves, "move.north", () => Move(0, -1));
        Button(moves, "move.south", () => Move(0, 1));
        Button(moves, "move.west", () => Move(-1, 0));
        Button(moves, "move.east", () => Move(1, 0));
        foreach (string item in _scenario.ResourceNodes.Select(n => n.ItemId).Distinct(StringComparer.Ordinal))
            Button(moves, "harvest", () => Select(PlayerDesk.Harvest(item, 1)), PlayerText.Item(_language, item));
        moves.AddChild(new Label { Text = PlayerText.Local(_language, "Выбор команды → Один тик", "Select action → One tick"), VerticalAlignment = VerticalAlignment.Center });
        _debugContext = new VBoxContainer();
        column.AddChild(_debugContext);
        _cards = new VBoxContainer();
        column.AddChild(_cards);
        _cardsSignature = "";

        _menu = new ColorRect { Theme=TabletDesign.Theme,Color = new Color("edf1eb"), MouseFilter = MouseFilterEnum.Stop, Visible=false };
        _menu.SetAnchorsPreset(LayoutPreset.FullRect);
        AddChild(_menu);
        var menuScroll=new ScrollContainer{HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};menuScroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);_menu.AddChild(menuScroll);
        var center=new MarginContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};
        menuScroll.AddChild(center);UiSafeArea.CenterColumn(menuScroll,center,880);
        var box=new VBoxContainer();box.AddThemeConstantOverride("separation",12);center.AddChild(box);
        box.AddChild(TabletDesign.Heading(L("Пауза","Paused"),30));
        _pauseWorldClock=GameUi.Text("",16);box.AddChild(_pauseWorldClock);
        if(_recoveredSaveTick is long tick)
            box.AddChild(new Label{Name="RecoveredSaveNotice",AutowrapMode=TextServer.AutowrapMode.WordSmart,
                Text=L($"Открыта резервная копия партии на тике {tick}.",$"Opened the game's backup at tick {tick}.")});
        box.AddChild(GameUi.Button("PauseResume",T("menu.continue"),ContinueGame,true));
        var columns=new TabletColumns{Breakpoint=650};box.AddChild(columns);
        var world=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};
        var game=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};
        columns.AddChild(GameUi.Card(world));columns.AddChild(GameUi.Card(game));
        world.AddChild(GameUi.Hint(L("Текущий мир","Current world")));
        _pauseWorldName=GameUi.Text("",21);world.AddChild(_pauseWorldName);
        var saved=GameUi.Hint("");world.AddChild(GameUi.Button("SaveCurrentWorld",L("Сохранить мир","Save world"),()=>{
            saved.Text=TrySaveCurrent()?L($"Сохранено на тике {_session.Engine.Tick}.",$"Saved at tick {_session.Engine.Tick}."):"";
        }));world.AddChild(saved);
        world.AddChild(GameUi.Button("OpenMyWorlds",L("Мои миры","My worlds"),ShowWorlds));
        world.AddChild(GameUi.Button("PauseNewGame",L("Новая игра","New game"),OpenNewGameSetup));
        world.AddChild(GameUi.Button("PauseMainMenu",L("Главное меню","Main menu"),()=>{if(TrySaveCurrent())ShowMaps();}));
        game.AddChild(GameUi.Hint(L("Игра","Game")));
        game.AddChild(GameUi.Button("OpenGameSettings",L("Настройки","Settings"),OpenGameSettings));
        game.AddChild(GameUi.Button("PauseGuide",L("Обучение","Tutorial"),()=>{ContinueGame();OpenCityJourney();}));
        game.AddChild(GameUi.Button("PauseHelp",L("Справка","Help"),()=>OpenHelp()));
        game.AddChild(GameUi.Button("PauseQuit",T("menu.exit"),ExitGame));
#if DEBUG || DELSK_DEVELOPER
        var diagnostics=new VBoxContainer();
#if DEBUG
        Button(diagnostics,"menu.debug",OpenDebug);
#endif
        DeveloperMenu(diagnostics);
        AddResearchLabButton(diagnostics);
        AddInspectionButton(diagnostics);
        diagnostics.AddChild(GameUi.Button("DeveloperLeaveWorld",L("Выгрузить текущий мир","Unload current world"),LeaveWorld));
        box.AddChild(new UiDisclosure(L("Инструменты разработчика","Developer tools"),diagnostics){Name="DeveloperToolsGroup"});
#endif
        RebuildTablet();
        ApplySurface();
    }

    private void ApplySurface()
    {
        if (_view is not null) { _view.Visible = _surface == Surface.Play; _view.OffsetBottom = 0; }
        if(_surface!=Surface.Play||_tabletState.IsOpen||_roadWorkCard is not null||_helpOverlay is not null)CloseContextActions();
        if (_bottomChrome is not null) _bottomChrome.Visible = !_tabletState.IsOpen&&_helpOverlay is null&&_roadWorkCard is null;
        if (_tabletPanel is not null) _tabletPanel.Visible = _surface == Surface.Play && _tabletState.IsOpen;
        if (_stage?.GetParent() is SubViewport viewport)
            viewport.RenderTargetUpdateMode = _surface == Surface.Play ? SubViewport.UpdateMode.Always : SubViewport.UpdateMode.Disabled;
        if (_playChrome is not null) _playChrome.Visible = _surface == Surface.Play;
        if (_surface != Surface.Play && _provincial is not null) _provincial.Hide();
        if (_panel is not null) _panel.Visible = _surface == Surface.Debug;
        if (_menu is not null)
        {
            if (_surface == Surface.Menu && !_menu.Visible) RefreshPauseSummary();
            _menu.Visible = _surface == Surface.Menu;
        }
    }

    private Label? _pauseWorldClock;
    private Label? _pauseWorldName;
    private void RefreshPauseSummary()
    {
        long tick=_session.Engine.Tick;
        if(_pauseWorldClock is not null)_pauseWorldClock.Text=L($"Тик {tick} · {GameTime(tick)}",$"Tick {tick} · {GameTime(tick)}");
        if(_pauseWorldName is null)return;
        _pauseWorldName.Text=PlayMaps.Name(_scenario,_language);
        try
        {
            var info=_worlds.List().FirstOrDefault(world=>world.Id==_worldId);
            if(info is not null)_pauseWorldName.Text=SavedWorldsScreen.DisplayName(info,_language);
        }
        catch(Exception failure) when(failure is IOException or UnauthorizedAccessException)
        { GD.PushWarning(failure.Message); }
    }

    private void OpenMenu()
    {
        _surface = Surface.Menu;
        _waitRelease = true;
        StopHeading();
        ApplyPause();
        ApplySurface();
        Refresh();
    }

#if DEBUG
    private void OpenDebug()
    {
        _surface = Surface.Debug;
        ResetTablet();
        _waitRelease = true;
        StopHeading();
        ApplyPause();
        ApplySurface();
        Refresh();
    }
#endif

    private void ContinueGame()
    {
#if DEBUG || DELSK_DEVELOPER
        _labHold = false;
#endif
        _surface = Surface.Play;
        _waitRelease = true;
        StopHeading();
        ApplyPause();
        ApplySurface();
        Refresh();
    }

    private void OnDebugCell(int x, int z)
    {
        _cellX = x;
        _cellZ = z;
        Refresh();
    }

    private void Move(int dx, int dz)
    {
        var actor = PlayerDesk.Read(_session.Engine, _human).Participant;
        int x = Math.Clamp(actor.Position.X + dx, 0, _scenario.MapWidth - 1);
        int z = Math.Clamp(actor.Position.Z + dz, 0, _scenario.MapHeight - 1);
        var action = PlayerDesk.Move(x, z);
        if (_surface == Surface.Debug) Select(action);
        else Submit(action);
    }

    private void ShowSaveError(string message)
    {
        var dialog = new AcceptDialog { Name = "SaveError", Title = L("Сохранение партии", "Saved game"), DialogText = message };
        AddChild(dialog);
        dialog.Confirmed += dialog.QueueFree;
        dialog.Canceled += dialog.QueueFree;
        UiSafeArea.Popup(dialog, this, new(430, 140));
    }

    private void CatchPublicCursor()
    {
        var events = _session.Engine.PublicEventsSince(0);
        NoteMilestones(events,PlayerDesk.Read(_session.Engine,_human));
        _publicCursor = events.Length == 0 ? 0 : events[^1].Sequence;
        _effects.Reset(_publicCursor);_effects.Advance(0,true);
    }

    private void PollHarvest(PlayerView view)
    {
        var events = _session.Engine.PublicEventsSince(_publicCursor);
        _effects.ObserveLabor(view.LaborMarket,_human.Value,_feedbackPreferences);
        _effects.Consume(events,_human.Value,_feedbackPreferences);
        if (events.Length == 0) return;
        NoteMilestones(events,view);
        _publicCursor = events[^1].Sequence;
        if (PlayerText.OwnHarvest(events, _human.Value, _language) is { } gain) _gain = gain;
        foreach (var done in events.Where(e => e.ActorId?.Value == _human.Value))
        {
            if (done.Type is "HarvestCancelled" or "HarvestLoopStopped")
                _gain = done.ReasonCode == "NoCapacity"
                    ? PlayerText.Local(_language, "Добыча остановлена: инвентарь заполнен.", "Harvesting stopped: inventory full.")
                    : PlayerText.Local(_language, "Добыча остановлена. Незавершённый прогресс сброшен.", "Harvesting stopped. Unfinished progress discarded.");
            if (done.Type == "CapitalSaleSettled")
                _gain = PlayerText.Local(_language, "Продано: ", "Sold: ") + PlayerText.Item(_language, done.ItemId) + $" ×{done.Quantity} · +{PlayerText.Money(done.AmountMinor, _language)}";
            if (done.Type == "BuildingConstructed")
            {
                var materials = _scenario.BuildingTypes?.FirstOrDefault(t => t.Id == done.ReasonCode)?.Levels.Single(l => l.Level == 1).Materials;
                _gain = PlayerText.Local(_language, "Построено: ", "Built: ") + PlayerText.Building(_language, done.ReasonCode) +
                    $" · -{PlayerText.Money(done.AmountMinor, _language)}" +
                    (materials is null ? "" : " · " + string.Join(", ", materials.Select(m => "-" + PlayerText.Item(_language, m.ItemId) + " ×" + m.Quantity)));
            }
        }
    }

    private void NoteMilestones(IEnumerable<PublicSimulationEvent> events, PlayerView view)
    {
        bool changed = false;
        foreach (var done in events)
        {
            if (done.ActorId != _human) continue;
            if (done.Type == "CapitalSaleSettled" && _cityRead.Note("sale")) changed = true;
            if (_tutorial.Observe(done, view, _scenario)) changed = true;
        }
        if (changed) SaveCityExperience();
    }

    private string Describe(PlayerView view)
    {
        if(_session.Engine.UsesFreeVehicleControl&&_session.Engine.TravelOf(_human) is {HeadingX:var hx,HeadingZ:var hz}&&(hx!=0||hz!=0))
        {
            var fleet=_session.Engine.FleetOf(_human);long vehicle=fleet?.Vehicles.FirstOrDefault(v=>v.Vehicle.Driver==_human.Value)?.Vehicle.Id??0;
            var traffic=_session.Engine.RoadsOf(_human)?.OwnTraffic.FirstOrDefault(t=>t.VehicleId==vehicle);
            var reason=traffic is {ExitQuanta:>0}&&traffic.Steering is not {TurnQuanta:>0}?"RoadExitPending":traffic?.Reason;
            if(reason is "RoadExitPending" or "VehicleTurning" or "TurnSpaceOccupied" or "TrafficWaiting" or "ObstacleBraking")return reason=="RoadExitPending"?L("Съезд с дороги… удерживайте направление 0,5 с.","Leaving the road… hold the direction for 0.5 s."):PlayerText.Reason(_language,reason);
        }
        if (_pending is not null) return T("command.selected");
        if (_trackedId is null) return _gain.Length == 0 ? _feedback : _gain;
        var result = _session.Engine.Result(_trackedId);
        if (result is null) return T("command.sent");
        if (result.Status == ResultStatus.Rejected) return T("command.rejected") + " " + PlayerText.Reason(_language, result.ReasonCode);
        if (result.Status == ResultStatus.Accepted && _trackedKind == ActionKind.AcceptProvincialSupport)
            return L("Столица открыла программу. Первый участок, предприятие, материалы и сырьё первой партии будут оплачены.", "The capital opened the program. The first parcel, enterprise, materials and the first batch of input will be paid.");
        if (result.Status == ResultStatus.Accepted && _trackedKind == ActionKind.CollectProvincialSupply)
            return L("Поставка программы получена на терминале. Отнесите её на участок.", "The program supply is at the terminal. Carry it to the parcel.");
        if (result.Status == ResultStatus.Accepted && _trackedKind == ActionKind.SellProvincialOutput)
            return L("Провинция купила первую партию.", "The province bought the first batch.");
        if (_trackedKind == ActionKind.SellAvailableToCapital && view.Participant.Busy)
            return PlayerText.Local(_language, "Заявка на продажу принята. Ожидаем закрытия торгового окна.", "Sale request accepted. Waiting for the trading window to close.");
        if (view.Harvest is { Repeating: true } harvest)
            return PlayerText.Local(_language, "Добываем: ", "Harvesting: ") + PlayerText.Item(_language, harvest.ItemId) +
                PlayerText.Local(_language, " · по 1 за цикл", " · 1 per cycle") + (_gain.Length == 0 ? "" : " · " + _gain);
        if (view.Participant.Busy && view.Participant.ArrivalTick is long end)
        {
            long left = Math.Max(0, end - _session.Engine.Tick);
            return _trackedKind == ActionKind.Harvest
                ? PlayerText.HarvestLeft(_language, _trackedItem, left)
                : string.Format(CultureInfo.InvariantCulture, T("command.running"), left);
        }
        return _gain.Length == 0 ? T("command.done") : _gain;
    }

    private string CellText(PresentationFrame frame)
    {
        if (_cellX is not int x || _cellZ is not int z) return "";
        var markers = frame.Markers.Where(m => m.X == x && m.Z == z).Select(m => m.Label.Length == 0 ? m.Kind : $"{m.Kind}: {m.Label}");
        var actors = frame.Actors.Where(a => a.X == x && a.Z == z).Select(a => a.Human ? T("you") : a.Id.ToString(CultureInfo.InvariantCulture));
        return $"{T("cell.selected")} ({x}, {z}): " + string.Join("; ", actors.Concat(markers));
    }

    private void SampleHeading()
    {
        if (_surface != Surface.Play || _contextActions?.Expanded==true || _roadWorkCard is not null || _waitRelease || _suspended || _unfocused || _helpOverlay is not null || _session.Engine.WaitingForBallots) return;
        if(_tabletState.Kind is TabletKind.CityMap or TabletKind.Notices or TabletKind.Tutorial||GetViewport().GuiGetFocusOwner() is LineEdit or TextEdit)
        {StopHeading();_waitRelease=true;return;}
        var heading = TravelHeading.FromKeys(
            Input.IsPhysicalKeyPressed(Key.D), Input.IsPhysicalKeyPressed(Key.A),
            Input.IsPhysicalKeyPressed(Key.S), Input.IsPhysicalKeyPressed(Key.W));
        if(heading==default&&_stick is not null)heading=_stick.Heading;
        heading=WorldHeading(heading,_stage?.CameraYaw??0);
        bool canMove = _session.Engine.CanTravel(_human,heading.X,heading.Z);
        if (!canMove) heading = default;
        if (_tabletState.ResumeForMovement(canMove)) { ApplyPause(); Refresh(); }
        if (heading == _sent) return;
        _sent = heading;
        _session.SetTravelHeading(_human, heading.X, heading.Z);
    }

    private void StopHeading()
    {
        _stick?.Clear();
        _screenIntent=_worldIntent=default;
        _sent = default;
        if (_session is null) return;
        var travel = _session.Engine.TravelOf(_human);
        if (travel.HeadingX == 0 && travel.HeadingZ == 0) return;
        _session.SetTravelHeading(_human, 0, 0);
    }

    private bool MovementHeld() =>_stick?.Held==true||
        Input.IsPhysicalKeyPressed(Key.W) || Input.IsPhysicalKeyPressed(Key.A) || Input.IsPhysicalKeyPressed(Key.S) || Input.IsPhysicalKeyPressed(Key.D);

    private void Button(Container parent, string key, Action action, string suffix = "")
    {
        var button = new Button { Text = suffix.Length == 0 ? T(key) : $"{T(key)} {suffix}" };
        button.SizeFlagsHorizontal = SizeFlags.ShrinkBegin;
        button.FocusMode = FocusModeEnum.None;
        button.Pressed += () => { try { action(); } catch (Exception failure) { _feedback = failure.Message; Refresh(); } };
        parent.AddChild(button);
    }

    private void ChangeLanguage()
    {
        _language = _language == "ru" ? "en" : "ru";
        _feedback = _gain = "";
        CallDeferred(nameof(RebuildChrome));
    }

    private string T(string key) => PlayerText.Get(_language, key);

    private static string Text(string name)
    {
        using var stream = typeof(Playfield).Assembly.GetManifestResourceStream(name) ?? throw new InvalidOperationException(name);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
