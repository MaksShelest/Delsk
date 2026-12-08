using Godot;
using Simulation.Core;
using Simulation.Developer;
using Simulation.Hosting;

public partial class DeveloperPanel : PanelContainer
{
    public event System.Action? Closed;
    private readonly DeveloperTools _tools;
    private readonly GameSession _session;
    private readonly string _language;
    private readonly System.Action _refresh;
    private readonly OptionButton _actor = new() { Name = "GodActor", FocusMode = FocusModeEnum.All };
    private readonly OptionButton _inventory = new() { Name = "GodInventory", FocusMode = FocusModeEnum.All };
    private readonly OptionButton _item = new() { Name = "GodItem", FocusMode = FocusModeEnum.All };
    private readonly SpinBox _money = new() { Name = "GodMoneyTarget", MinValue = 0, MaxValue = 10000000000, Step = 0.01, UpdateOnTextChanged = true, CustomMinimumSize = new(180, 0) };
    private readonly OptionButton? _industry;
    private readonly Label? _experienceCurrent;
    private readonly SpinBox _stock = new() { Name = "GodStockTarget", MinValue = 0, MaxValue = 1000000000000, Step = 1, UpdateOnTextChanged = true, CustomMinimumSize = new(150, 0) };
    private readonly SpinBox _exponent = new() { MinValue = 1, MaxValue = 5, Step = 1 };
    private readonly SpinBox _target = new() { Name = "AdvanceTarget", MinValue = 1, Step = 1 };
    private readonly SpinBox _count = new() { Name = "AdvanceCount", MinValue = 1, Step = 1 };
    private readonly CheckButton _automatic = new() { Name = "AdvanceAutoBallot", FocusMode = FocusModeEnum.All };
    private readonly OptionButton _candidate = new() { Name = "AdvanceCandidate" };
    private readonly CheckButton _continue = new() { Name = "AdvanceContinueVictory", FocusMode = FocusModeEnum.All };
    private readonly ProgressBar _progress = new() { Name = "AdvanceProgress", ShowPercentage = true };
    private readonly Button _cancel = new() { Name = "AdvanceCancel" };
    private readonly Label _worldContext = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _interventionResult = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _rulesCurrent = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _diagnostics = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly OptionButton _timeMode = new() { Name = "AdvanceMode" };
    private readonly OptionButton _journalActor = new() { Name = "DeveloperJournalActor" };
    private readonly OptionButton _journalSource = new() { Name = "DeveloperJournalSource" };
    private readonly List<Button> _advanceStarts = [];
    private DecisionLogEntry[] _shownEntries = [];
    private readonly VBoxContainer _advance;
    private readonly ParticipantId _human;
    private VotingPanel? _manualBallot;
    private bool _wasAdvancing;
    private readonly Label _status = new() { Name = "DeveloperStatus", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _moneyCurrent = new() { Name = "GodMoneyCurrent", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _stockCurrent = new() { Name = "GodStockCurrent", AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly ItemList _log = new() { CustomMinimumSize = new(0, 130) };
    private readonly TextEdit _detail = new() { Editable = false, CustomMinimumSize = new(0, 260), WrapMode = TextEdit.LineWrappingMode.Boundary };
    private DecisionLogEntry[] _entries = [];
    private InventoryId[] _inventories = [];
    private string _inventoryKey = "", _journalKey = "", _notice = "";
    private bool _loadMoney = true, _loadStock = true;

    public DeveloperPanel(DeveloperTools tools, GameSession session, ParticipantId human, string language, System.Action refresh)
    {
        _tools = tools; _session = session; _human = human; _language = language; _refresh = refresh;
        AddThemeStyleboxOverride("panel", new StyleBoxFlat { BgColor = new Color("243a3e"), ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 12, ContentMarginBottom = 12 });
        _detail.AddThemeColorOverride("font_readonly_color", new Color("e8eee8"));
        SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        UiSafeArea.Track(this,()=>{
            var safe=UiSafeArea.Read(this);float gap=GetViewportRect().Size.Y<520?8:20;
            OffsetLeft=gap+(float)safe.Left;OffsetRight=-gap-(float)safe.Right;
            OffsetTop=gap+(float)safe.Top;OffsetBottom=-gap-(float)safe.Bottom;
        });
        var box = new VBoxContainer(); AddChild(box);
        var header = new HBoxContainer(); box.AddChild(header);
        header.AddChild(new Label { Text = L("Инструменты разработчика", "Developer tools"), SizeFlagsHorizontal = SizeFlags.ExpandFill });
        Button(header, L("Закрыть", "Close"), () => Closed?.Invoke(), "DeveloperClose");
        box.AddChild(_worldContext);
        var tabs = new TabContainer { SizeFlagsVertical = SizeFlags.ExpandFill }; box.AddChild(tabs);
        var edit = Tab(tabs, L("Режим бога", "God mode"));
        edit.AddChild(_interventionResult);
        var actorRow = new HBoxContainer(); edit.AddChild(actorRow);
        actorRow.AddChild(new Label { Text = L("Участник", "Participant") }); actorRow.AddChild(_actor);
        int humanIndex = 0, index = 0;
        foreach (var p in session.Engine.Inspect().Participants)
        {
            _actor.AddItem((p.Id == human ? L("Вы", "You") : "NPC") + " #" + p.Id.Value, checked((int)p.Id.Value));
            if (p.Id == human) humanIndex = index;
            index++;
        }
        _actor.Select(humanIndex);
        _journalActor.AddItem(L("Все NPC", "All NPCs"),0);
        foreach (var actor in session.Engine.Configuration().Participants.Where(actor=>actor.Id!=human.Value))
            _journalActor.AddItem(WorldSkins.ActorName(actor.Id,language)+" #"+actor.Id,checked((int)actor.Id));
        _actor.ItemSelected += _ => { _inventoryKey = ""; _loadMoney = _loadStock = true; RefreshData(); };
        var finance=Group(edit,L("Финансы участника","Participant finances"));
        finance.AddChild(_moneyCurrent);
        Row(finance, L("Деньги, монет", "Money, coins"), _money,
            () => _tools.Money(Actor, checked((long)decimal.Round((decimal)_money.Value * 100m, 0, MidpointRounding.AwayFromZero))), "GodMoneyApply");
        var storage=Group(edit,L("Запасы участника","Participant stock"));
        var goods = new HFlowContainer(); storage.AddChild(goods);
        goods.AddChild(new Label { Text = L("Хранилище", "Storage") }); goods.AddChild(_inventory);
        goods.AddChild(new Label { Text = L("Ресурс", "Resource") }); goods.AddChild(_item);
        foreach (var item in session.Engine.Configuration().Items) _item.AddItem(PlayerText.Item(language, item.Id));
        _inventory.ItemSelected += _ => { _loadStock = true; RefreshData(); };
        _item.ItemSelected += _ => { _loadStock = true; RefreshData(); };
        storage.AddChild(_stockCurrent);
        Row(storage, L("Количество, шт.", "Quantity, units"), _stock,
            () => _tools.Stock(Actor, _inventories[_inventory.Selected], SelectedItem, (long)_stock.Value), "GodStockApply");
        if(session.Engine.Configuration().Economy?.Development is {} development)
        {
            var growth=Group(edit,L("Отраслевой опыт участника","Participant industry experience"));
            _industry=new(){Name="GodIndustry"};_experienceCurrent=new(){AutowrapMode=TextServer.AutowrapMode.WordSmart};
            var experienceInput=new SpinBox{Name="GodExperienceTarget",MinValue=0,MaxValue=1000000000000,Step=1,CustomMinimumSize=new(150,0)};
            growth.AddChild(_industry);foreach(var industry in development.Industries)_industry.AddItem(PlayerText.Building(language,industry.Id));growth.AddChild(_experienceCurrent);_industry.ItemSelected+=_=>RefreshData();
            Row(growth,L("Опыт отрасли, всего","Industry experience, total"),experienceInput,()=>_tools.IndustryExperience(Actor,development.Industries[_industry.Selected].Id,(long)experienceInput.Value),"GodExperienceApply");
            Button(growth,L("Прибавить указанное количество XP","Add the entered XP amount"),()=>Guard(()=>
            {
                string industry=development.Industries[_industry.Selected].Id;long current=_session.Engine.DevelopmentOf(Actor)!.Experience.Single(e=>e.Industry==industry).Total;
                return _tools.IndustryExperience(Actor,industry,checked(current+(long)experienceInput.Value));
            }),"GodExperienceAdd");
        }
        var rules=Group(edit,L("Глобальные правила мира","Global world rules"));
        rules.AddChild(_rulesCurrent);
        _exponent.Value = session.Engine.EconomyRules.WageAttractionExponent;
        Row(rules, L("Привлекательность зарплаты (степень 1–5)", "Wage attraction (exponent 1–5)"), _exponent, () => _tools.WageExponent((int)_exponent.Value));
        edit.AddChild(new Label { Text = L(
            "Мир остаётся на паузе. Изменения записываются в аудит. Зарезервированные деньги и товары защищены, вместимость не увеличивается. Применение не продвигает время. Во время голосования изменения недоступны.",
            "The world stays paused. Changes are audited. Reserved money and stock remain protected; capacity is unchanged. Applying does not advance time. Edits are unavailable during voting."), AutowrapMode = TextServer.AutowrapMode.WordSmart });

        _advance = Tab(tabs, L("Время", "Time"));
        _advance.AddChild(_status);
        _advance.AddChild(_timeMode);
        _timeMode.AddItem(L("На заданное число тиков","By a number of ticks"));
        _timeMode.AddItem(L("До заданного тика","To a target tick"));
        _target.MaxValue = _count.MaxValue = session.Engine.Configuration().MaxTicks;
        _target.Value = session.Engine.Tick + 1000;
        _count.Value = 1000;
        var by=AdvanceRow(L("На N тиков","By N ticks"),_count,()=>checked(session.Engine.Tick+(long)_count.Value),"AdvanceStartBy");
        var to=AdvanceRow(L("До тика","To tick"),_target,()=>(long)_target.Value,"AdvanceStartTo");
        void UpdateTimeMode(){by.Visible=_timeMode.Selected==0;to.Visible=!by.Visible;}
        _timeMode.ItemSelected+=_=>UpdateTimeMode();UpdateTimeMode();
        var horizons = new HFlowContainer(); _advance.AddChild(horizons);
        foreach (int ticks in new[] { 1, 1000, 3000, 10_000, 50_000 })
            Button(horizons, ticks.ToString("N0", System.Globalization.CultureInfo.GetCultureInfo(language)), () => { _count.Value=ticks; _timeMode.Select(0); UpdateTimeMode(); });
        _automatic.Text = L("Автоматическое голосование", "Automatic voting");
        var voting=new VBoxContainer();
        voting.AddChild(_automatic);
        foreach (var person in session.Engine.Configuration().Participants)
            _candidate.AddItem((person.Id == human.Value ? L("За себя · ", "For yourself · ") : "") +
                WorldSkins.ActorName(person.Id, language), checked((int)person.Id));
        _candidate.Select(_candidate.GetItemIndex(checked((int)human.Value)));
        voting.AddChild(_candidate);
        _automatic.Toggled += _ => RefreshAdvance();
        voting.AddChild(new Label { Text = L("Обязательный политический договор имеет приоритет над выбранным кандидатом.",
            "A binding political agreement takes priority over the selected candidate."), AutowrapMode = TextServer.AutowrapMode.WordSmart });
        _continue.Text = L("Продолжать симуляцию после победы на выборах", "Continue simulation after an election victory");
        voting.AddChild(_continue);
        _advance.AddChild(new UiDisclosure(L("Голосование и победа","Voting and victory"),voting));
        _advance.AddChild(_progress);
        _cancel.Text = L("Остановить перемотку", "Cancel advance");
        _cancel.Pressed += () => { _tools.CancelAdvance(); RefreshData(); };
        _advance.AddChild(_cancel);

        var journal=Tab(tabs,L("Решения NPC","NPC decisions"));
        _journalSource.AddItem(L("Все записи","All entries"),0);
        _journalSource.AddItem(L("Есть запрос модели","With model request"),1);
        _journalSource.AddItem(L("Fallback","Fallback"),2);
        var filters=new HFlowContainer();journal.AddChild(filters);
        filters.AddChild(_journalActor);filters.AddChild(_journalSource);
        var journalColumns=new TabletColumns{Breakpoint=770};journal.AddChild(journalColumns);
        journalColumns.AddChild(_log);journalColumns.AddChild(_detail);
        _log.SizeFlagsHorizontal=_detail.SizeFlagsHorizontal=SizeFlags.ExpandFill;
        _log.Name="DeveloperJournal";_detail.Name="DeveloperJournalDetail";
        _log.ItemSelected+=selected=>ShowEntry((int)selected);
        _journalActor.ItemSelected+=_=>RenderJournal();_journalSource.ItemSelected+=_=>RenderJournal();

        var diagnostics=Tab(tabs,L("Диагностика","Diagnostics"));
        diagnostics.AddChild(_diagnostics);
    }

    private HFlowContainer AdvanceRow(string label, Control input, Func<long> target, string name)
    {
        var row = new HFlowContainer(); _advance.AddChild(row);
        row.AddChild(new Label { Text = label }); row.AddChild(input);
        _advanceStarts.Add(Button(row, L("Начать", "Start"), () =>
        {
            try
            {
                _tools.StartAdvance(target(), _automatic.ButtonPressed ? new ParticipantId(_candidate.GetSelectedId()) : null,
                    _continue.ButtonPressed);
                _notice = "";
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or OverflowException)
            { _notice = L("Перемотка не запущена · ", "Advance did not start · ") + e.Message; }
            RefreshAdvance();
        }, name));
        return row;
    }

    public void RefreshAdvance()
    {
        bool active = _tools.AdvanceTarget.HasValue;
        if (_wasAdvancing && !active) _automatic.SetPressedNoSignal(false);
        _wasAdvancing = active;
        _automatic.Disabled = _continue.Disabled = active || _session.Engine.TickLimitReached;
        _candidate.Disabled = active || !_automatic.ButtonPressed;
        _cancel.Visible = active;
        _timeMode.Disabled=active;
        _target.Editable=_count.Editable=!active;
        foreach(var button in _advanceStarts)button.Disabled=active||_session.Engine.TickLimitReached;
        long tick = _session.Engine.Tick;
        long advanced = Math.Max(0, tick - (_tools.AdvanceStart ?? tick));
        long span = Math.Max(0, (_tools.AdvanceGoal ?? tick) - (_tools.AdvanceStart ?? tick));
        double speed = _tools.AdvanceElapsedSeconds > 0 ? advanced / _tools.AdvanceElapsedSeconds : 0;
        _progress.Value = span > 0 ? advanced * 100.0 / span : 0;
        string eta = active && speed > 0 && _tools.AdvanceStatus == "Running"
            ? TimeSpan.FromSeconds(Math.Min(TimeSpan.MaxValue.TotalSeconds - 1, Math.Max(0, span - advanced) / speed)).ToString(@"d\.hh\:mm\:ss") : "—";
        string status = _tools.AdvanceStatus switch
        {
            "Running" => L("Идёт", "Running"), "Completed" => L("Цель достигнута", "Target reached"),
            "WaitingForBallot" => L("Ожидается ваш голос", "Waiting for your ballot"),
            "WaitingForModel" => L("Ожидается решение модели", "Waiting for the model"),
            "Victory" => L("Остановлено на победе", "Stopped at victory"),
            "Cancelled" => L("Остановлено", "Cancelled"), "Failed" => L("Прервано", "Failed"),
            _ => L("Готово к запуску", "Ready")
        };
        var time=TimeSpan.FromSeconds(tick);
        string clock=$"{(long)time.TotalHours:00}:{time.Minutes:00}:{time.Seconds:00}";
        var config=_session.Engine.Configuration();
        int audits=_session.Engine.ResearchModifications.Length;
        _worldContext.Text=(config.Layout?.SourceName??PlayMaps.Name(PlayMaps.KeyForScenario(config.Id),_language))+
            L($" · тик {tick} · {clock}",$" · tick {tick} · {clock}")+
            (audits>0?L(" · есть исследовательские вмешательства"," · research interventions recorded"):"");
        _status.Text = L("Старт ", "Start ") + (_tools.AdvanceStart?.ToString() ?? "—") + L(" · Тик ", " · Tick ") + tick +
            L(" · Цель ", " · Target ") + (_tools.AdvanceGoal?.ToString() ?? "—") + " · " + status + L(" · до цели ", " · to go ") + Math.Max(0,span-advanced) + "\n" +
            $"{speed:0.0} " + L("тик/с · Осталось ", "ticks/s · Remaining ") + eta +
            L(" · Выборов ", " · Elections ") + _tools.AdvanceElections +
            (_tools.AdvanceError is { } reason ? "\n" + reason : "") + (_notice.Length > 0 ? "\n" + _notice : "");
        _diagnostics.Text=_worldContext.Text+"\n"+
            L("Профиль ","Profile ")+(config.EconomyProfileId??"—")+"\n"+
            L("Ожидание модели ","Waiting for model ")+(_session.WaitingForModel?L("да","yes"):L("нет","no"))+"\n"+
            L("Записей аудита ","Audit entries ")+audits+"\n"+_status.Text;
        if (active && _tools.AdvanceStatus == "WaitingForBallot")
        {
            var election = _session.Engine.Observe(_human).Elections;
            if (_manualBallot is null)
            {
                _manualBallot = new VotingPanel(_language, election, candidate =>
                {
                    var voting = _session.Engine.Observe(_human).Elections.Voting!;
                    _session.Send(_human, new(ActionKind.SetVoteChoice, Election: voting.Election, Candidate: candidate));
                }, overlay: false) { CustomMinimumSize = new(0, 280) };
                _advance.AddChild(_manualBallot);
            }
            _manualBallot.ShowData(_human, election);
        }
        else if (_manualBallot is not null)
        { _advance.RemoveChild(_manualBallot); _manualBallot.QueueFree(); _manualBallot = null; }
    }

    private ParticipantId Actor => new(_actor.GetSelectedId());
    private string SelectedItem => _session.Engine.Configuration().Items[_item.Selected].Id;
    private static VBoxContainer Tab(TabContainer tabs, string name)
    {
        var scroll = new ScrollContainer { Name = name, FollowFocus=true, HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled }; tabs.AddChild(scroll);
        var body = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill }; scroll.AddChild(body); return body;
    }
    private void Row(Container parent, string label, Control input, System.Func<ResearchModification?> action, string name = "")
    {
        var row = new HFlowContainer(); parent.AddChild(row); row.AddChild(new Label { Text = label }); row.AddChild(input);
        Button(row, L("Установить", "Set"), () => Guard(() => action()), name);
    }
    private VBoxContainer Group(Container parent,string title)
    {
        parent.AddChild(new HSeparator());
        var group=new VBoxContainer();parent.AddChild(group);
        group.AddChild(new Label{Text=title});return group;
    }

    private void Guard(Func<ResearchModification?> action)
    {
        try
        {
            var entry=action();
            _interventionResult.Text=entry is null?L("Значение уже установлено.","Value already set."):
                L($"Записано в аудит на тике {entry.Tick}.",$"Recorded in the audit at tick {entry.Tick}.");
            _loadMoney=_loadStock=true;
            _refresh();
        }
        catch (Exception e) when(e is ArgumentException or InvalidOperationException or OverflowException)
        {
            _interventionResult.Text=e.Message=="UnsafeInterventionBoundary"
                ? L("Изменение отклонено. Дождитесь завершения операции ядра или голосования.",
                    "Change rejected. Wait for the engine operation or vote to finish.")
                : L("Изменение отклонено · ", "Change rejected · ")+e.Message;
        }
        RefreshData();
    }
    private static Button Button(Container parent, string title, System.Action action, string name = "")
    {
        var button = new Button { Text = title };
        if (name.Length > 0) button.Name = name;
        button.Pressed += action; parent.AddChild(button);return button;
    }
    public void RefreshData(bool updateStatus = true)
    {
        if (updateStatus) RefreshAdvance();
        var world = _session.Engine.Inspect();
        var person = world.Participants.Single(p => p.Id == Actor);
        var account = world.Accounts.Single(a => a.Id == person.AccountId);
        _moneyCurrent.Text = L("Сейчас: ", "Current: ") + PlayerText.Money(account.BalanceMinor) +
            " · " + L("зарезервировано: ", "reserved: ") + PlayerText.Money(account.ReservedMinor);
        if (_loadMoney) { _money.Value = account.BalanceMinor / 100.0; _loadMoney = false; }
        var stocks = world.Inventories.Where(i => i.OwnerId == Actor).ToArray();
        string key = Actor.Value + "|" + string.Join(";", stocks.Select(i => i.Id.Value));
        if (key != _inventoryKey)
        {
            _inventoryKey = key; _inventories = stocks.Select(i => i.Id).ToArray(); _inventory.Clear();
            foreach (var inventory in stocks)
                _inventory.AddItem((inventory.Id == person.InventoryId ? L("Рюкзак", "Backpack") : L("Хранилище", "Storage")) +
                    " #" + inventory.Id.Value + " · (" + inventory.Position.X + ", " + inventory.Position.Z + ")");
            int backpack = Array.FindIndex(_inventories, id => id == person.InventoryId);
            if (_inventories.Length > 0) _inventory.Select(Math.Max(0, backpack));
            _loadStock = true;
        }
        if (_inventory.Selected >= 0 && _item.Selected >= 0)
        {
            var inventory = stocks.Single(i => i.Id == _inventories[_inventory.Selected]);
            long quantity = inventory.Stock.Where(s => s.ItemId == SelectedItem).Sum(s => s.Quantity);
            long reserved = inventory.Stock.Where(s => s.ItemId == SelectedItem).Sum(s => s.Reserved);
            _stockCurrent.Text = PlayerText.Item(_language, SelectedItem) + ": " + quantity + " · " + L("зарезервировано: ", "reserved: ") + reserved +
                " · " + L("объём хранилища: ", "storage volume: ") + inventory.OccupiedVolume + "/" + inventory.Capacity;
            if (_loadStock) { _stock.Value = quantity; _loadStock = false; }
        }
        if(_session.Engine.DevelopmentOf(Actor) is {} development&&_industry is {Selected:>=0}&&_experienceCurrent is not null)
        {
            string industry=_session.Engine.Configuration().Economy!.Development!.Industries[_industry.Selected].Id;
            var xp=development.Experience.Single(e=>e.Industry==industry);_experienceCurrent.Text=PlayerText.Building(_language,industry)+$": {xp.Total} XP · "+L("технология ","technology ")+xp.TechnologyLevel;
        }
        _rulesCurrent.Text=L("Текущая степень у всех вакансий · ","Current exponent for all vacancies · ")+_session.Engine.EconomyRules.WageAttractionExponent;
        var entries = _tools.Journal;
        string journalKey = entries.Length + ":" + (entries.LastOrDefault()?.Tick ?? -1) + ":" + (entries.LastOrDefault()?.Actions ?? "");
        if (journalKey != _journalKey)
        {
            _journalKey=journalKey;_entries=entries;RenderJournal();
        }
    }

    private void RenderJournal()
    {
        var previous=_log.GetSelectedItems();
        var entry=previous.Length==0?null:_shownEntries[previous[0]];
        long actor=_journalActor.GetSelectedId();
        int source=_journalSource.GetSelectedId();
        _shownEntries=_entries.Where(e=>(actor==0||actor==e.Actor)&&(source switch
        {1=>e.ModelRequest is not null,2=>e.Fallback is not null,_=>true})).ToArray();
        _log.Clear();
        foreach(var e in _shownEntries)_log.AddItem($"t{e.Tick} · NPC {e.Actor} · {e.Goal}");
        if(_shownEntries.Length==0){_detail.Text=L("Нет записей по этим условиям.","No matching records.");return;}
        int index=entry is null?-1:Array.IndexOf(_shownEntries,entry);
        index=index<0?_shownEntries.Length-1:index;
        _log.Select(index);ShowEntry(index);
    }
    private void ShowEntry(int index)
    {
        if(index<0||index>=_shownEntries.Length)return;
        var e=_shownEntries[index];
        _detail.Text=L($"Тик {e.Tick} · NPC {e.Actor}",$"Tick {e.Tick} · NPC {e.Actor}")+"\n"+
            L("Цель","Goal")+$" · {e.Goal} · "+L("Шаг плана","Plan step")+$" {e.PlanStep}\n{e.Reason}\n\n"+
            L("Команды и результаты","Commands and results")+$"\n{e.Actions}\n{e.Results}\n\n"+
            L("Кандидаты и оценки","Candidates and scores")+$"\n{e.Candidates}\n\n"+
            L("Наблюдение","Observation")+$"\n{e.Observation}";
        if(e.Fallback is not null)_detail.Text+=$"\n\nFallback · {e.Fallback}";
        if(e.ModelRequest is not null||e.ModelReply is not null)_detail.Text+="\n\n"+
            L("Запрос и ответ модели","Model request and response")+$"\n{e.ModelRequest}\n{e.ModelReply}\n"+
            (e.Latency is long latency?latency+L(" мс"," ms"):"");
    }
    private string L(string ru, string en) => PlayerText.Local(_language, ru, en);
}
