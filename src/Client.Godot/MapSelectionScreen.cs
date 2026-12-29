using Godot;
using Agents.Algorithmic;
using Agents.Llm;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Single selected map; catalog selection does not create or replace a session.</summary>
public partial class MapSelectionScreen : ColorRect
{
    public event System.Action<string>? MapChosen;
    public event System.Action? Continued;
    public event System.Action? WorldsRequested;
    public event System.Action? QuitRequested;
    public event System.Action? MapEditorRequested;
    public event System.Action? TradeDemoRequested;
    public event System.Action<string>? UserMapChosen;
    public event System.Action<string>? UserMapEdit;
    public event System.Action? SettingsRequested;
    public string SelectedMap { get; private set; }
    public Func<string, ScenarioDefinition>? UserPreview { get; set; }
    public string? PreliminaryIndustry { get; private set; }
    public string? SelectedIndustry { get; private set; }
    public string WorldName => _worldName.Text.Trim();
    public string SeedText => _seed.Text.Trim();
    private readonly LineEdit _worldName = new() { Name = "NewWorldName", MaxLength = SavedWorldStore.MaximumNameLength };
    private readonly LineEdit _seed = new() { Name = "NewWorldSeed", MaxLength = 20, VirtualKeyboardType = LineEdit.VirtualKeyboardTypeEnum.Number };
    private SpecializationScreen? _specialization;
    public int NpcCount {get;private set;}=3;
    public NpcDifficulty Difficulty {get;private set;}=NpcDifficulty.Medium;
    public string NpcGeneration {get;private set;}="V1";
    private readonly OptionButton _generation=new(){Name="NpcGeneration",SizeFlagsHorizontal=SizeFlags.ExpandFill};
    private readonly string[] _generations=["V1","V2","V11","V12","V13","V14","V15","V15.1","V16"];
    private int _available=2;

    private void RefreshGenerations()
    {
        if (_generation.ItemCount<2) return;
        while (_generation.ItemCount>_available) _generation.RemoveItem(_generation.ItemCount-1);
        while (_generation.ItemCount<_available)
            _generation.AddItem(_generations[_generation.ItemCount] switch
            {
                "V11"=>L("V11 · автономные предприятия","V11 · autonomous plants"),
                "V12"=>L("V12 · промышленное развитие","V12 · industrial growth"),
                "V13"=>L("V13 · управление предприятиями","V13 · business portfolio"),
                "V18"=>L("V18 · развитие предприятий","V18 · business development"),
                "V17"=>L("V17 · устойчивый город","V17 · stable city"),
                "V16"=>L("V16 · производство и инвестиции","V16 · production and investment"),
                "V15.1"=>L("V15.1 · кооперация","V15.1 · cooperation"),
                "V15"=>L("V15 · время и доставка","V15 · time and delivery"),
                "V14"=>L("V14 · город и торговля","V14 · city and retail"),
                _=>throw new InvalidOperationException()
            });
        int selected=Array.IndexOf(_generations,NpcGeneration,0,_available);
        if (selected<0) {selected=0;NpcGeneration="V1";}
        _generation.Select(selected);
    }

    public LocalGameModel? ModelConfiguration {get;private set;}
    private readonly VBoxContainer _preview = new();
    private bool _previewAvailable=true;
    private Button? _startButton;
    private SpinBox _npcCount=null!;
    private Label _participantCount=null!;
    private readonly System.Func<string,int,ScenarioDefinition>? _readSetup;
    private readonly string _language;
    private readonly bool _friendly;
    private readonly System.Func<string, ScenarioDefinition> _read;
    private Control? _catalog;
    private Control? _home;
    private Control? _setup;
    private Button? _openSetup;
    private VBoxContainer? _homeActions;
    private readonly Label _rosterNotice=new() { AutowrapMode=TextServer.AutowrapMode.WordSmart };
    private void CloseCatalog(){var catalog=_catalog;_catalog=null;catalog?.GetParent()?.RemoveChild(catalog);catalog?.QueueFree();}
    public override void _UnhandledKeyInput(InputEvent e)
    {
        if(e is not InputEventKey { Pressed:true, Echo:false, Keycode:Key.Escape })return;
        if(_catalog is not null)CloseCatalog();
        else if(_home is { Visible:false } && _specialization is null)ShowHome();
        else return;
        GetViewport().SetInputAsHandled();
    }
    private readonly Label _selected=new();
    public MapSelectionScreen(string language, bool canContinue, System.Func<string, ScenarioDefinition> read, string selected = PlayMaps.Default, NpcDifficulty difficulty=NpcDifficulty.Medium,LocalGameModel? model=null,int npcCount=3,System.Func<string,int,ScenarioDefinition>? readSetup=null,bool friendly=true,bool showHome=true,SavedWorld? recent=null, int? realEconomy=null, Action<int>? selectEconomy=null,string npcGeneration="V1")
    {
        new OrdinaryGameOptions(npcCount).Validate();NpcCount=npcCount;_readSetup=readSetup;
        SelectedMap=PlayMaps.UserCatalog.Contains(selected)?selected:PlayMaps.Default;_read=read;_language=language;_friendly=friendly;
        Theme=CompactTabletDesign.ForPlayer(friendly);Color=new Color("e8eee5");SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var margin=new MarginContainer();margin.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);AddChild(margin);
        var split=new BoxContainer{Name="MainMenuColumns"};_setup=margin;split.AddThemeConstantOverride("separation",20);margin.AddChild(split);
        var scroll=new ScrollContainer{FollowFocus=true,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled,SizeFlagsVertical=SizeFlags.ExpandFill};
        var setupColumn=new VBoxContainer {SizeFlagsVertical=SizeFlags.ExpandFill};
        split.AddChild(setupColumn);
        setupColumn.AddChild(scroll);
        var controls=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};controls.AddThemeConstantOverride("separation",8);scroll.AddChild(controls);
        controls.AddChild(TabletDesign.Heading(L("Новая игра","New game"),30));
        if(showHome)AddButton(controls,L("Главное меню","Main menu"),ShowHome).Name="NewGameBack";
        _selected.Name="SelectedMapName";_selected.AutowrapMode=TextServer.AutowrapMode.WordSmart;controls.AddChild(_selected);
        AddButton(controls,L("Выбрать карту","Choose map"),ShowCatalog).Name="ChooseMap";
        var gameOptions=new VBoxContainer();
        var roster=new HBoxContainer();gameOptions.AddChild(roster);roster.AddChild(new Label{Text=friendly?L("Соперники","Rivals"):"NPC",SizeFlagsVertical=SizeFlags.ShrinkCenter});
        var count=_npcCount=new SpinBox{Name="NpcCount",MinValue=3,MaxValue=10,Step=1,Rounded=true,Value=npcCount,CustomMinimumSize=new(90,40)};roster.AddChild(count);
        var total=_participantCount=new Label{Name="ParticipantCount",Text=L("Всего: ","Total: ")+(NpcCount+1),SizeFlagsVertical=SizeFlags.ShrinkCenter};roster.AddChild(total);
        count.ValueChanged+=value=>{NpcCount=checked((int)value);new OrdinaryGameOptions(NpcCount).Validate();total.Text=L("Всего: ","Total: ")+(NpcCount+1);ShowPreview();};
        Difficulty=difficulty;ModelConfiguration=model;
        var difficultyRow=new HBoxContainer();gameOptions.AddChild(difficultyRow);difficultyRow.AddChild(new Label{Text=L("Сложность","Difficulty"),SizeFlagsVertical=SizeFlags.ShrinkCenter});
        var choices=new OptionButton{Name="NpcDifficulty",SizeFlagsHorizontal=SizeFlags.ExpandFill};foreach(var text in new[]{L("Лёгкая","Easy"),L("Средняя","Medium"),L("Сложная","Hard")})choices.AddItem(text);
        choices.Selected=Math.Clamp((int)difficulty-1,0,2);difficultyRow.AddChild(choices);choices.ItemSelected+=i=>Difficulty=(NpcDifficulty)(i+1);
        if (selectEconomy is not null)
            AddEconomyChoices(controls, realEconomy ?? EconomyCatalog.CurrentChoice, selectEconomy);
        _worldName.PlaceholderText = L("Название мира (необязательно)", "World name (optional)");
        _seed.PlaceholderText = L("Seed карты (необязательно)", "Map seed (optional)");
        _worldName.AddThemeColorOverride("font_placeholder_color", new Color("607467"));
        _seed.AddThemeColorOverride("font_placeholder_color", new Color("607467"));
        controls.AddChild(_worldName);
        controls.AddChild(new UiDisclosure(L("Участники и сложность","Participants and difficulty"),gameOptions,true){Name="GameSettings"});
        controls.AddChild(_rosterNotice);
        _rosterNotice.Hide();
        _startButton=AddButton(setupColumn,L("Начать партию","Start game"),()=>BeginChosen(()=>MapChosen?.Invoke(SelectedMap)));
        _startButton.Name="StartGame";GameUi.Primary(_startButton);
        _startButton.CustomMinimumSize=new(0,48);
        var advanced=new VBoxContainer();
        advanced.AddChild(_seed);
        NpcGeneration=model==null ? npcGeneration : "V1";
        var modelSettings=new VBoxContainer();AddNpcSettings(modelSettings,difficulty,model);
        advanced.AddChild(new UiDisclosure(L("Управление NPC · алгоритмы и Ollama","NPC controllers · policies and Ollama"),modelSettings));
        controls.AddChild(new UiDisclosure(L("Больше настроек","More options"),advanced){Name="AdvancedWorldOptions"});
        var previewCard=new PanelContainer{Name="SelectedMapPreview",SizeFlagsHorizontal=SizeFlags.ExpandFill,SizeFlagsVertical=SizeFlags.ExpandFill};
        previewCard.AddThemeStyleboxOverride("panel",CompactTabletDesign.Surface("f7f8f1",16));split.AddChild(previewCard);previewCard.AddChild(_preview);_preview.AddThemeConstantOverride("separation",8);
        UiSafeArea.Track(margin,()=>
        {
            var safe=UiSafeArea.Read(this);bool compact=GetViewportRect().Size.Y<500;int gap=compact?12:24;
            margin.AddThemeConstantOverride("margin_left",gap+(int)safe.Left);margin.AddThemeConstantOverride("margin_right",gap+(int)safe.Right);
            margin.AddThemeConstantOverride("margin_top",gap+(int)safe.Top);margin.AddThemeConstantOverride("margin_bottom",gap+(int)safe.Bottom);
            var viewport=GetViewportRect().Size;
            split.Vertical=viewport.X<680&&viewport.Y>=520;
            setupColumn.CustomMinimumSize=split.Vertical?Vector2.Zero:new(Math.Clamp(viewport.X*.34f,270,360),0);
            previewCard.SizeFlagsVertical=split.Vertical?SizeFlags.Fill:SizeFlags.ExpandFill;
            previewCard.CustomMinimumSize=new(0,split.Vertical?Math.Min(260,viewport.Y*.34f):0);
            split.AddThemeConstantOverride("separation",compact?12:24);
        });
        ShowPreview();
        if(showHome)BuildHome(canContinue,recent);
    }

    private void AddEconomyChoices(VBoxContainer controls, int selected, Action<int> select)
    {
        var heading = new HBoxContainer();
        heading.AddChild(new Label { Text=L("Экономика","Economy"), SizeFlagsHorizontal=SizeFlags.ExpandFill });
        var current = new Label { Name="CurrentEconomy", Text=L("Актуальная","Current") };
        current.AddThemeColorOverride("font_color", new Color("38633d"));
        heading.AddChild(current);
        controls.AddChild(heading);

        var profile = new OptionButton
        {
            Name="NewGameEconomy", FitToLongestItem=false, ClipText=true, CustomMinimumSize=new(0,40)
        };
        UiSafeArea.Track(profile, () =>
            profile.AddThemeFontSizeOverride("font_size", GetViewportRect().Size.X < 900 ? 15 : 16));
        controls.AddChild(profile);
        var summary = new Label { Name="EconomySummary", AutowrapMode=TextServer.AutowrapMode.WordSmart };
        summary.AddThemeColorOverride("font_color",new Color("425448"));
        summary.AddThemeFontSizeOverride("font_size", 15);
        controls.AddChild(summary);
        foreach (var item in EconomyCatalog.Choices)
        {
            profile.AddItem(item.Title(_language), item.Choice!.Value);
            profile.GetPopup().SetItemTooltip(profile.ItemCount - 1, item.Summary(_language) + "\n" + item.Id);
        }
        void Describe(int index)
        {
            var item = EconomyCatalog.Choices[index];
            // У экономик 1.19–1.21 взаимоисключающие последние пункты.
            var latest=item.Id==DevelopmentEconomy.ProfileId?"V18":item.Id==StableCityEconomy.ProfileId?"V17":"V16";
            if (_generations[^1]!=latest)
            {
                if (_generation.ItemCount==_generations.Length) _generation.RemoveItem(_generations.Length-1);
                _generations[^1]=latest;
            }
            _available=item.Id switch
            {
                BalancedCityEconomy.ProfileId or StableCityEconomy.ProfileId or DevelopmentEconomy.ProfileId=>9, GrowingCityEconomy.ProfileId=>8, IndustrialEconomy.ProfileId=>5,
                LivingEconomy.ProfileId=>4, _=>2
            };
            RefreshGenerations();
            summary.Text = item.Summary(_language);
            current.Visible = item.IsCurrent;
            profile.TooltipText = item.Title(_language) + "\n" + item.Id;
        }
        profile.Select(profile.GetItemIndex(selected));
        Describe(profile.Selected);
        profile.ItemSelected += index =>
        {
            Describe((int)index);
            select(profile.GetItemId((int)index));
            ShowPreview();
        };
    }

    private void BuildHome(bool canContinue,SavedWorld? recent)
    {
        var scroll=new ScrollContainer{FollowFocus=true,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        scroll.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);AddChild(scroll);_home=scroll;
        var margin=new MarginContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};
        scroll.AddChild(margin);UiSafeArea.CenterColumn(scroll,margin,930);
        var column=new VBoxContainer();column.AddThemeConstantOverride("separation",16);margin.AddChild(column);
        column.AddChild(TabletDesign.Heading("Delsk",38));
        var columns=new TabletColumns{Breakpoint=650};column.AddChild(columns);
        var actions=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};
        _homeActions=actions;
        actions.AddThemeConstantOverride("separation",8);columns.AddChild(actions);
        if(canContinue)
        {
            var resume=AddButton(actions,L("Продолжить","Continue"),()=>Continued?.Invoke());
            resume.Name="ContinueGame";GameUi.Primary(resume);
        }
        _openSetup=AddButton(actions,L("Новая игра","New game"),OpenSetup);_openSetup.Name="NewGameSetup";
        if(!canContinue)GameUi.Primary(_openSetup);
        AddButton(actions,L("Мои миры","My worlds"),()=>WorldsRequested?.Invoke()).Name="OpenMyWorlds";
        AddButton(actions,L("Настройки","Settings"),()=>SettingsRequested?.Invoke()).Name="OpenGameSettings";
        AddButton(actions,L("Демонстрация сделки","Trade demonstration"),()=>TradeDemoRequested?.Invoke()).Name="OpenTradeDemo";
        var maps=new VBoxContainer();
        AddButton(maps,L("Редактор карт","Map editor"),()=>MapEditorRequested?.Invoke()).Name="OpenMapEditor";
        AddButton(maps,L("Мои карты","My maps"),ShowUserMaps).Name="OpenMyMaps";
        actions.AddChild(new UiDisclosure(L("Свои карты","Custom maps"),maps));
        AddButton(actions,L("Выйти из игры","Quit game"),()=>QuitRequested?.Invoke()).Name="QuitGame";

        var info=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};
        var card=GameUi.Card(info);card.SizeFlagsVertical=SizeFlags.ShrinkBegin;
        columns.AddChild(card);
        if(recent is null)
        {
            info.AddChild(TabletDesign.Heading(L("Сохранённые миры","Saved worlds"),22));
            info.AddChild(GameUi.Hint(L("После первой партии здесь появится мир, который можно продолжить.",
                "After your first game, you can resume your world here.")));
        }
        else
        {
            info.AddChild(GameUi.Hint(L("Последний мир","Last world")));
            info.AddChild(GameUi.Text(SavedWorldsScreen.DisplayName(recent,_language),24));
            if(SavedWorldsScreen.MapName(recent,_language) is { } map)info.AddChild(GameUi.Hint(map));
            if(recent.SavedAt is { } stamp)
            {
                var culture=System.Globalization.CultureInfo.GetCultureInfo(_language=="ru"?"ru-RU":"en-US");
                info.AddChild(GameUi.Hint(L("Сохранено · ","Saved · ")+stamp.ToLocalTime().ToString("g",culture)));
            }
            if(recent.Summary is { } summary)info.AddChild(GameUi.Hint(L($"Тик {summary.Tick} · Участники {summary.Participants}",
                $"Tick {summary.Tick} · Participants {summary.Participants}")));
        }
        _setup!.Hide();
        Ready+=()=>_openSetup?.GrabFocus();
    }

    public void AddHomeToolGroup(VBoxContainer tools)
    {
        if(_homeActions is not null && tools.GetChildCount()>0)
        {
            var group=new UiDisclosure(L("Исследовательские инструменты","Research tools"),tools){Name="HomeResearchTools"};
            _homeActions.AddChild(group);
            _homeActions.MoveChild(group,_homeActions.GetChildCount()-2);
        }
        else tools.QueueFree();
    }

    public void RestoreDraft(string worldName,string seed)
    {
        _worldName.Text=worldName;
        _seed.Text=seed;
    }

    public void OpenSetup()
    {
        if(_home is null || _setup is null)return;
        _home.Hide();_setup.Show();_startButton?.GrabFocus();
    }

    private void ShowHome()
    {
        if(_home is null || _setup is null)return;
        _setup.Hide();_home.Show();_openSetup?.GrabFocus();
    }

    private void AddNpcSettings(VBoxContainer column,NpcDifficulty difficulty,LocalGameModel? model)
    {
        Difficulty=difficulty;ModelConfiguration=model;
        var generation=_generation;
        generation.AddItem(L("Алгоритмический V1 · классический","Algorithmic V1 · classic"));
        generation.AddItem(L("Алгоритмический V2 · предприниматель","Algorithmic V2 · entrepreneur"));
        RefreshGenerations();
        generation.Disabled=model!=null;
        generation.ItemSelected+=index=>NpcGeneration=_generations[index];
        column.AddChild(generation);
        var hybrid=new CheckButton{Text=L("Гибрид · локальная модель","Hybrid · local model"),ButtonPressed=model is not null};column.AddChild(hybrid);
        var settings=new HFlowContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};column.AddChild(settings);
        var provider = new OptionButton();
        provider.AddItem("Ollama");
        provider.AddItem("OpenAI-compatible");
        provider.Selected = model?.OpenAi is null ? 0 : 1;
        settings.AddChild(provider);
        var name=new LineEdit{Text=model?.ModelName??LocalGameModel.Default.ModelName,CustomMinimumSize=new(210,0),
            TooltipText=L("Имя модели на локальном сервере","Model name on the local server")};settings.AddChild(name);
        var endpoint = new LineEdit { Text = model?.OpenAi?.Endpoint ?? "", PlaceholderText = "http://127.0.0.1:8080/",
            CustomMinimumSize = new(200, 0), TooltipText = L("Локальный адрес OpenAI-compatible API","Local OpenAI-compatible API URL") };
        settings.AddChild(endpoint);
        var timeout=new SpinBox{MinValue=1,MaxValue=120,Step=1,Value=(model?.Runtime.TimeoutMilliseconds??LocalGameModel.Default.Runtime.TimeoutMilliseconds)/1000d,TooltipText=L("Таймаут одного запроса, секунд","Per-request timeout, seconds")};settings.AddChild(timeout);settings.AddChild(new Label{Text=L("сек.","sec")});
        var budget=new SpinBox{MinValue=1,MaxValue=10,Step=1,Value=model?.Policy.MaximumRequestsPerPeriod??2,TooltipText=L("Запросов на NPC за 120 тиков","Requests per NPC per 120 ticks")};settings.AddChild(budget);settings.AddChild(new Label{Text=L("/120 тиков","/120 ticks")});
        var status=new Label{AutowrapMode=TextServer.AutowrapMode.WordSmart};column.AddChild(status);
#if DEBUG || DELSK_DEVELOPER
        var dedicated = new CheckButton { Text = L("Сервер выделен для Delsk", "Server dedicated to Delsk"),
            ButtonPressed = (model?.OpenAi?.Lifecycle ?? model?.Adapter.Lifecycle)?.DedicatedRuntime == true };
        var unload = new CheckButton { Text = L("Выгружать модель после завершения работы", "Unload the model when finished"),
            ButtonPressed = (model?.OpenAi?.Lifecycle ?? model?.Adapter.Lifecycle)?.UnloadOnExit == true,
            TooltipText = L("Только на выделенном сервере, когда Delsk больше его не использует.", "On a dedicated server after Delsk stops using it.") };
        settings.AddChild(dedicated);settings.AddChild(unload);
        var keepAlive = new SpinBox { MinValue = 15, MaxValue = 3600, Value = model?.Adapter.KeepAliveSeconds is > 0 ? model.Adapter.KeepAliveSeconds : 300,
            TooltipText = L("Хранение на сервере после запроса, секунд", "Server keep-alive after a request, seconds") };
        settings.AddChild(new Label { Text = "keep_alive" });settings.AddChild(keepAlive);
        dedicated.Toggled += _ => Update();unload.Toggled += _ => Update();keepAlive.ValueChanged += _ => Update();
#endif
        void Update()
        {
            bool openAi = provider.Selected == 1;
            settings.Visible = hybrid.ButtonPressed;
            endpoint.Visible = openAi;
            var defaults = LocalGameModel.Default;
            ModelConfiguration = !hybrid.ButtonPressed ? null : defaults with
            {
                Adapter = openAi ? defaults.Adapter : defaults.Adapter with { Model = name.Text.Trim() },
                Runtime = new(3, (int)timeout.Value * 1000),
                Policy = defaults.Policy with { MaximumRequestsPerPeriod = (int)budget.Value },
                RuntimeName = openAi ? "openai-http" : "ollama-http",
                OpenAi = openAi ? new(endpoint.Text.Trim() is { Length: > 0 } address ? address : endpoint.PlaceholderText,
                    name.Text.Trim(), MaximumOutputTokens: 192) : null
            };
#if DEBUG || DELSK_DEVELOPER
            unload.Disabled = !dedicated.ButtonPressed;
            keepAlive.Editable = !openAi;
            if (ModelConfiguration is { } config)
            {
                var lifecycle = dedicated.ButtonPressed ? new ModelLifecycleSettings(true, unload.ButtonPressed) : null;
                ModelConfiguration = config.OpenAi is { } local ? config with { OpenAi = local with { Lifecycle = lifecycle } } :
                    config with { Adapter = config.Adapter with
                    {
                        KeepAliveSeconds = keepAlive.Value == 300 ? 0 : (int)keepAlive.Value,
                        Lifecycle = lifecycle
                    } };
            }
#endif
            status.Text=L("NPC действуют по алгоритму. Модель может предложить следующий план, пока мир продолжает работу.",
                "NPCs keep acting algorithmically. The model can suggest a future plan while the world runs.");
        }
        hybrid.Toggled+=enabled=>{
            generation.Disabled=enabled;
            if(enabled){generation.Selected=0;NpcGeneration="V1";}
            Update();
        };name.TextChanged+=_=>Update();timeout.ValueChanged+=_=>Update();budget.ValueChanged+=_=>Update();
        provider.ItemSelected += _ => Update(); endpoint.TextChanged += _ => Update(); Update();
        var probe=new Button{Text=L("Проверить runtime и модель","Check runtime and model")};column.AddChild(probe);
        probe.Pressed+=async()=>
        {
            probe.Disabled=true;status.Text=L("Проверяю…","Checking…");
            try{var config=ModelConfiguration??LocalGameModel.Default;config.Validate();using var adapter=config.CreateProvider();using var cancel=new System.Threading.CancellationTokenSource(3000);
                string result=await adapter.CheckAvailabilityAsync(cancel.Token);if(GodotObject.IsInstanceValid(status))status.Text=result=="Available"?L("Модель найдена. Скорость подтвердится только реальным запросом.","Model found. Speed requires a measured inference."):L("Модель недоступна: ","Model unavailable: ")+result;
            }catch(ArgumentException){if(GodotObject.IsInstanceValid(status))status.Text=L("Проверьте имя модели и настройки.","Check model name and settings.");}
            finally{if(GodotObject.IsInstanceValid(probe))probe.Disabled=false;}
        };
    }
    private int MaximumNpcs(string key)=>Math.Min(10,(_read(key).Layout?.MaxParticipants??11)-1);
    private ScenarioDefinition PreviewScenario(string key)=>_readSetup?.Invoke(key,Math.Min(NpcCount,MaximumNpcs(key)))??_read(key);
    private bool TrySetup(string key,out string reason,out ScenarioDefinition scenario)
    {
        try
        {
            scenario=PreviewScenario(key);
            if(scenario.Id is PlayMaps.LongTractV3ScenarioId or PlayMaps.CompactValleyV2ScenarioId or PlayMaps.LongTractV2ScenarioId or PlayMaps.LongTractScenarioId or PlayMaps.CompactValleyScenarioId or PlayMaps.CompactValleyI6C2ScenarioId or PlayMaps.CompactValleyI6C8CScenarioId or PlayMaps.WoodlandScenarioId or PlayMaps.WoodlandI6C4ScenarioId or PlayMaps.WoodlandI6C8CScenarioId&&scenario.Economy is not {Storage:not null,ProductionContent:not null,Fleet:{EquipmentDealerVersion:1 or 2}})
                throw new InvalidOperationException("Modern economy required");
            reason="";return true;
        }
        catch(Exception error)when(error is ArgumentException or InvalidOperationException)
        {scenario=_read(key);reason=L("Недоступна с текущим профилем","Unavailable with the current profile");return false;}
    }
    private void ShowPreview()
    {
        int maximum=MaximumNpcs(SelectedMap);
        if(NpcCount>maximum)
        {
            _rosterNotice.Text=L($"Число соперников уменьшено до {maximum}.",$"Rivals reduced to {maximum}.");
            _rosterNotice.Show();
        }
        else _rosterNotice.Hide();
        NpcCount=Math.Min(NpcCount,maximum);
        _npcCount.MaxValue=maximum;_npcCount.SetValueNoSignal(NpcCount);
        _participantCount.Text=L("Всего: ","Total: ")+(NpcCount+1);
        foreach(Node child in _preview.GetChildren()){_preview.RemoveChild(child);child.QueueFree();}
        _selected.Text=(_friendly?L("Карта: ","Map: "):"")+PlayMaps.Name(SelectedMap,_language);
        _previewAvailable = TrySetup(SelectedMap, out string reason, out var scenario);
        _startButton!.Disabled = !_previewAvailable;
        _startButton.TooltipText = reason;

        var heading = TabletDesign.Heading(PlayMaps.Name(SelectedMap, _language), 26);
        heading.AutowrapMode = TextServer.AutowrapMode.WordSmart;
        _preview.AddChild(heading);
        var status = GameUi.Text(MapFacts(scenario) + (_previewAvailable ? "" : " · " + reason), 17);
        status.Name = "MapAvailability";
        status.AddThemeColorOverride("font_color", new Color(_previewAvailable ? "38633d" : "83552c"));
        _preview.AddChild(status);
        var map = new MapPreview(scenario)
        {
            Name = "MainMapPreview", SizeFlagsVertical = SizeFlags.ExpandFill, SizeFlagsHorizontal = SizeFlags.ExpandFill
        };
        _preview.AddChild(map);
        var figures = new HBoxContainer();
        if (scenario.Layout is { } layout)
        {
            void Figure(string label, int value)
            {
                var metric = new UiMetric(label) { SizeFlagsHorizontal = SizeFlags.ExpandFill };
                metric.Value.Text = value.ToString();
                figures.AddChild(metric);
            }
            Figure(L("Участки", "Industrial plots"), layout.IndustrialLots.Length);
            Figure(L("Районы добычи", "Resource districts"), layout.ResourceDistricts.Length);
            Figure(L("Виды сырья", "Raw materials"), scenario.ResourceNodes.Select(n => n.ItemId).Distinct().Count());
            Figure(L("Места лавок", "Shop sites"), layout.MarketStalls.Length);
        }
        _preview.AddChild(figures);
        var description = GameUi.Text(PlayMaps.Description(SelectedMap, _language));
        _preview.AddChild(description);
        UiSafeArea.Track(map, () =>
        {
            Vector2 size = GetViewportRect().Size;
            bool small = size.Y < 500 || size.X < 680;
            heading.Visible = !small;
            figures.Visible = size.X >= 850 && size.Y >= 560;
            map.CustomMinimumSize = new(160, small ? 60 : 100);
            description.AddThemeFontSizeOverride("font_size", small ? 14 : 16);
        });
    }
    private string MapFacts(ScenarioDefinition scenario)
    {
        int count = Math.Min(11, scenario.Layout?.MaxParticipants ?? 11);
        return $"{scenario.MapWidth} × {scenario.MapHeight} · " + L($"до {count} участников", $"up to {count} participants");
    }
    private void ShowCatalog()
    {
        var overlay=new ColorRect{Name="MapCatalog",Color=new Color(0.08f,.13f,.11f,.65f),MouseFilter=MouseFilterEnum.Stop};overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);CloseCatalog();AddChild(overlay);_catalog=overlay;
        var panel=new PanelContainer{Theme=CompactTabletDesign.ForPlayer(_friendly)};panel.AddThemeStyleboxOverride("panel",CompactTabletDesign.Surface("e8eee5",12));
        panel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);overlay.AddChild(panel);UiSafeArea.Panel(panel,12,12,12,100);
        var body=new VBoxContainer();panel.AddChild(body);var header=new HBoxContainer();body.AddChild(header);
        header.AddChild(new Label{Text=L("Каталог карт","Map catalog"),SizeFlagsHorizontal=SizeFlags.ExpandFill});
        var close=AddButton(header,L("Закрыть","Close"),CloseCatalog);close.Name="CloseMapCatalog";
        var scroll=new ScrollContainer{HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled,SizeFlagsVertical=SizeFlags.ExpandFill};body.AddChild(scroll);
        var list=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};list.AddThemeConstantOverride("separation",8);scroll.AddChild(list);
        foreach(string key in PlayMaps.UserCatalog)
        {
            string choice=key;bool available=TrySetup(key,out string reason,out var scenario);
            var card=new PanelContainer{Name="MapCard_"+key};card.AddThemeStyleboxOverride("panel",CompactTabletDesign.Surface("f7f8f1",10));list.AddChild(card);
            var row=new BoxContainer();row.AddThemeConstantOverride("separation",16);card.AddChild(row);
            var text=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};row.AddChild(text);
            var title=TabletDesign.Heading(PlayMaps.Name(key,_language),20);title.AddThemeColorOverride("font_color",new Color("243c30"));text.AddChild(title);
            var description=new Label{Text=PlayMaps.Description(key, _language),AutowrapMode=TextServer.AutowrapMode.WordSmart};description.AddThemeColorOverride("font_color",new Color("425448"));description.AddThemeFontSizeOverride("font_size",_friendly?17:14);text.AddChild(description);
            text.AddChild(GameUi.Hint(MapFacts(scenario)));
            var select=AddButton(text,L("Выбрать","Select"),()=>{SelectedMap=choice;ShowPreview();CloseCatalog();});select.Name="SelectMap_"+key;
            // A future map can be previewed; Start remains disabled when the profile rejects it.
            if(!available){select.TooltipText=reason;var status=new Label{Text=reason,AutowrapMode=TextServer.AutowrapMode.WordSmart};status.AddThemeColorOverride("font_color",new Color("83552c"));status.AddThemeFontSizeOverride("font_size",13);text.AddChild(status);}
            var map=new MapPreview(scenario){Name="CatalogPreview_"+key,CustomMinimumSize=new(200,125),SizeFlagsVertical=SizeFlags.ExpandFill};row.AddChild(map);
            UiSafeArea.Track(map,()=>
            {
                var size = GetViewportRect().Size;
                row.Vertical = size.X < 600;
                map.CustomMinimumSize = new(Math.Clamp(size.X * .30f, 200, 380), row.Vertical || size.Y < 500 ? 110 : 180);
            });
        }
        close.GrabFocus();
    }
    private void ShowUserMaps()
    {
        var overlay=new ColorRect{Name="UserMapCatalog",Color=new Color(0.08f,.13f,.11f,.65f),MouseFilter=MouseFilterEnum.Stop};overlay.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);CloseCatalog();AddChild(overlay);_catalog=overlay;
        var panel=new PanelContainer{Theme=CompactTabletDesign.ForPlayer(_friendly)};panel.AddThemeStyleboxOverride("panel",CompactTabletDesign.Surface("e8eee5",12));
        panel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);overlay.AddChild(panel);UiSafeArea.Panel(panel,12,12,12,100);
        var body=new VBoxContainer();panel.AddChild(body);var header=new HBoxContainer();body.AddChild(header);
        header.AddChild(new Label{Text=L("Мои карты","My maps"),SizeFlagsHorizontal=SizeFlags.ExpandFill});
        var close=AddButton(header,L("Закрыть","Close"),CloseCatalog);close.Name="CloseUserMaps";
        var scroll=new ScrollContainer{HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled,SizeFlagsVertical=SizeFlags.ExpandFill};body.AddChild(scroll);
        var list=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};list.AddThemeConstantOverride("separation",8);scroll.AddChild(list);
        string directory=ProjectSettings.GlobalizePath("user://maps");
        var files=System.IO.Directory.Exists(directory)?System.IO.Directory.EnumerateFiles(directory,"*.json").OrderBy(System.IO.Path.GetFileName).ToArray():[];
        if(files.Length==0)list.AddChild(new Label{Text=L("Пока нет сохранённых карт. Создайте карту в редакторе и нажмите «Сохранить».","No saved maps yet. Create one in the editor and press Save."),AutowrapMode=TextServer.AutowrapMode.WordSmart});
        foreach(var file in files)
        {
            MapDraft? draft=null;try{draft=MapDraft.Parse(System.IO.File.ReadAllText(file));}catch(Exception){continue;}
            if(draft is null)continue;
            var notes=draft.Notes(_language);int errors=notes.Count(n=>!n.Warning);string id=draft.Id;string path=file;
            var card=new PanelContainer{Name="UserMap_"+id};card.AddThemeStyleboxOverride("panel",CompactTabletDesign.Surface("f7f8f1",10));list.AddChild(card);
            var row=new HBoxContainer();row.AddThemeConstantOverride("separation",12);card.AddChild(row);
            var text=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};row.AddChild(text);
            text.AddChild(TabletDesign.Heading(draft.Name,20));
            text.AddChild(new Label{Text=$"{draft.Width} × {draft.Height}"+L(" клеток · участников: "," cells · participants: ")+draft.MaxParticipants,AutowrapMode=TextServer.AutowrapMode.WordSmart});
            var status=new Label{Name="UserMapStatus_"+id,Text=errors==0?L("Проверена","Checked"):L("Ошибок: ","Errors: ")+errors,AutowrapMode=TextServer.AutowrapMode.WordSmart};
            status.AddThemeColorOverride("font_color",new Color(errors==0?"38633d":"83552c"));text.AddChild(status);
            var actions=new HBoxContainer();text.AddChild(actions);
            var play=AddButton(actions,L("Играть","Play"),()=>BeginUserMap(path));play.Name="PlayUser_"+id;play.Disabled=errors>0;if(errors==0)GameUi.Primary(play);
            var edit=AddButton(actions,L("Редактировать","Edit"),()=>UserMapEdit?.Invoke(path));edit.Name="EditUser_"+id;
            row.AddChild(new UserMapSketch(draft){Name="UserMapSketch_"+id,CustomMinimumSize=new(180,110)});
        }
        close.GrabFocus();
    }
    public void EnsureSpecialization(System.Action next, System.Action cancel)
    {
        if (SelectedIndustry is { Length: > 0 } || !UserMapsNeedSpecialization()) { next(); return; }
        ShowSpecialization(next, cancel, PlayMaps.CompactValley,MapHandoff.Play);
    }
    private void BeginChosen(System.Action next)
    {
        if (!_previewAvailable) return;
        if (!SpecializationFor(SelectedMap)) { PreliminaryIndustry = SelectedIndustry = null; next(); return; }
        ShowSpecialization(next, null, SelectedMap);
    }
    private void BeginUserMap(string path)
    {
        if (UserMapsNeedSpecialization()) ShowSpecialization(() => UserMapChosen?.Invoke(path), null, PlayMaps.CompactValley,path);
        else { PreliminaryIndustry = SelectedIndustry = null; UserMapChosen?.Invoke(path); }
    }
    private bool SpecializationFor(string key) => TrySetup(key, out _, out var scenario) && scenario.Economy?.StartingSpecializations is { Version: 1, Enabled: true };
    private bool UserMapsNeedSpecialization() => SpecializationFor(PlayMaps.CompactValley);
    private void ShowSpecialization(System.Action next, System.Action? cancel, string map, string? userPath=null)
    {
        CloseCatalog();
        CloseSpecialization();
        var preview = userPath is not null && UserPreview is not null ? UserPreview(userPath) : PreviewScenario(map);
        bool grants=preview.Economy?.ProvincialSupport is { Applies: true };
        var screen = new SpecializationScreen(_language,_friendly,grants,preview);
        _specialization = screen;
        screen.Confirmed += industry => { SelectedIndustry = industry; PreliminaryIndustry = screen.Preliminary; CloseSpecialization(); next(); };
        screen.Cancelled += () => { PreliminaryIndustry = SelectedIndustry = null; CloseSpecialization(); cancel?.Invoke(); };
        AddChild(screen);
    }
    private void CloseSpecialization()
    {
        _specialization?.QueueFree();
        _specialization = null;
    }
    private static Button AddButton(Container parent, string text, System.Action action)
    { var button = new Button { Text = text, FocusMode = FocusModeEnum.All, CustomMinimumSize=new(80,40),AutowrapMode=TextServer.AutowrapMode.Off }; button.Pressed += action; parent.AddChild(button);return button; }
    private string L(string ru, string en) => PlayerText.Local(_language, ru, en);
}

public partial class UserMapSketch(MapDraft draft) : Control
{
    public override void _Ready(){MouseFilter=MouseFilterEnum.Ignore;Resized+=QueueRedraw;}
    public override void _Draw()
    {
        float cell=Mathf.Min(Size.X/Math.Max(1,draft.Width),Size.Y/Math.Max(1,draft.Height));
        var offset=(Size-new Vector2(draft.Width,draft.Height)*cell)/2;
        Rect2 Area(Cell c)=>new(offset+new Vector2(c.X,c.Z)*cell,Vector2.One*Mathf.Max(1,cell-1));
        DrawRect(new Rect2(offset,new Vector2(draft.Width,draft.Height)*cell),new Color("729365"));
        foreach(var c in draft.Roads)DrawRect(Area(c),new Color("a39578"));
        foreach(var c in draft.MainRoad)DrawRect(Area(c),new Color("635e59"));
        foreach(var district in draft.Districts)foreach(var c in district.Cells)DrawRect(Area(c),new Color("3f7950"));
        foreach(var lot in draft.Lots)foreach(var c in lot.Cells){var area=Area(c);DrawRect(area,new Color("d9d3b2"));DrawRect(area,new Color("5c5344"),false,Mathf.Max(1,cell*.08f));}
        foreach(var civic in draft.Civics)foreach(var c in civic.Footprint)DrawRect(Area(c),new Color("c6bda2"));
        foreach(var stall in draft.Stalls)DrawRect(Area(stall.Cell),new Color("c7a3b4"));
    }
}

public partial class MapPreview(ScenarioDefinition scenario) : Control
{
    public override void _Ready(){MouseFilter=MouseFilterEnum.Ignore;Resized+=QueueRedraw;}
    public override void _Draw()
    {
        float cell = Mathf.Min(Size.X / scenario.MapWidth, Size.Y / scenario.MapHeight);
        var offset = (Size - new Vector2(scenario.MapWidth, scenario.MapHeight) * cell) / 2;
        const float padding=0;
        Rect2 Area(int x, int z) => new(offset + new Vector2(x, z) * cell + Vector2.One*padding, Vector2.One * (cell - 2*padding));
        DrawRect(new Rect2(offset,new Vector2(scenario.MapWidth,scenario.MapHeight)*cell),new Color("729365"));
        if(scenario.Layout is {} layout)
        {foreach(var c in layout.RoadCorridorCells)DrawRect(Area(c.X,c.Z),new Color("88947c"));foreach(var c in layout.InitialCityDirtCells)DrawRect(Area(c.X,c.Z),new Color("a39578"));foreach(var c in layout.MainRoadCells??[])DrawRect(Area(c.X,c.Z),new Color("635e59"));foreach(var site in layout.CivicObjects)foreach(var c in site.Footprint)DrawRect(Area(c.X,c.Z),new Color(site.Kind=="dealership"?"947b6c":"c6bda2"));}
        foreach(var blocked in scenario.BlockedCells)DrawRect(Area(blocked.X,blocked.Z),new Color("566b55"));
        foreach(var plot in scenario.Plots??[])
            DrawRect(Area(plot.Position.X,plot.Position.Z),new Color(plot.IsCorridor?"88947c":plot.IsShopSite||plot.ShopParticipantId.HasValue?"a795b0":"bdac80"));
        if(scenario.Layout is {} designed)
        foreach(var lot in designed.IndustrialLots)
        {
            var cells=lot.Cells.ToHashSet();
            foreach(var c in cells)
            {
                var r=Area(c.X,c.Z);var color=new Color("8b7955");float line=Math.Max(.5f,cell*.06f);
                if(!cells.Contains(new(c.X-1,c.Z)))DrawLine(r.Position,new(r.Position.X,r.End.Y),color,line);
                if(!cells.Contains(new(c.X+1,c.Z)))DrawLine(new(r.End.X,r.Position.Y),r.End,color,line);
                if(!cells.Contains(new(c.X,c.Z-1)))DrawLine(r.Position,new(r.End.X,r.Position.Y),color,line);
                if(!cells.Contains(new(c.X,c.Z+1)))DrawLine(new(r.Position.X,r.End.Y),r.End,color,line);
            }
        }
        foreach(var building in scenario.Buildings??[])
        foreach(var relative in scenario.BuildingTypes!.Single(t=>t.Id==building.TypeId).Footprint)
            DrawRect(Area(building.Position.X+relative.X,building.Position.Z+relative.Z),new Color("886d57"));
        foreach (var node in scenario.ResourceNodes)
            MapSymbols.Draw(this, "resource", Area(node.Position.X,node.Position.Z), node.ItemId);
        if (scenario.CapitalDemand is { } demand)
            MapSymbols.Draw(this, "capital", Area(demand.Terminal.X,demand.Terminal.Z));
    }
}
