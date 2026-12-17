using Godot;
using Simulation.Hosting;
using Simulation.Core;

/// <summary>One contextual handbook. Pause belongs to Playfield and is restored when this closes.</summary>
public partial class HelpOverlay : ColorRect
{
    public event System.Action? Closed;
    private readonly string _language;
    private readonly MovementRules? _movement;
    private readonly bool _freeControl;
    private readonly EconomicRules? _economy;
    private readonly RichTextLabel _body;
    private readonly OptionButton _topics;
    private readonly VBoxContainer _brief=new();
    private readonly List<Button> _navigation=[];
    private readonly PanelContainer _sidebar;
    private readonly Button _rules;
    private bool _full;
    private Control? _articleTitle;
    private static readonly string[] Keys = ["basics", "harvest", "land", "exchange", "market", "production", "workers", "logistics", "politics", "holdings", "city", "dealership", "map", "services", "account", "overflow", "journey", "storage", "expansion", "problems"];
    public HelpOverlay(string language, string topic,MovementRules? movement=null,bool freeControl=false,EconomicRules? economy=null)
    {
        Name="HelpTablet";_economy=economy;_language=language;_movement=movement;_freeControl=freeControl;Theme=TabletDesign.Theme;
        Color=new Color(.12f,.25f,.20f,.94f);MouseFilter=MouseFilterEnum.Stop;SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var panel=new PanelContainer();panel.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);panel.OffsetTop=16;panel.OffsetBottom=-16;panel.OffsetLeft=16;panel.OffsetRight=-16;
        panel.AddThemeStyleboxOverride("panel",TabletDesign.Box("f7f8f3",12,10));AddChild(panel);UiSafeArea.Panel(panel);Ready+=()=>UiSafeArea.Keyboard(this);
        var column=new VBoxContainer();panel.AddChild(column);var header=new HBoxContainer();column.AddChild(header);
        header.AddChild(TabletDesign.Art("book",new(40,40)));var title=TabletDesign.Heading(L("Справка","Help"),28);title.SizeFlagsHorizontal=SizeFlags.ExpandFill;header.AddChild(title);
        var close=new Button{Name="HelpClose",Text="×",CustomMinimumSize=new(44,44),FocusMode=FocusModeEnum.None};close.Pressed+=()=>Closed?.Invoke();header.AddChild(close);column.AddChild(new HSeparator());
        var search = new LineEdit { Name="HelpSearch", ClearButtonEnabled=true,
            PlaceholderText=L("Поиск по справке", "Search help"), CustomMinimumSize=new(128,40),
            SizeFlagsHorizontal=SizeFlags.ExpandFill };
        var filters = new HBoxContainer { Theme=CompactTabletDesign.Theme };
        filters.AddChild(search);
        _topics=new OptionButton{Name="HelpTopics", FocusMode=FocusModeEnum.None, FitToLongestItem=false,
            ClipText=true, CustomMinimumSize=new(120,40), SizeFlagsHorizontal=SizeFlags.ExpandFill};
        for (int i=0; i<Keys.Length; i++) _topics.AddItem(Title(Keys[i]), i);
        _topics.Selected=Math.Max(0,Array.IndexOf(Keys,topic));_topics.ItemSelected+=_=>ShowTopic();
        filters.AddChild(_topics);
        column.AddChild(filters);
        var empty = GameUi.Text(L("Нет подходящих статей. Попробуйте другое слово.", "No articles found. Try another word."),18);
        empty.Visible=false;
        column.AddChild(empty);
        var columns=new HBoxContainer{SizeFlagsVertical=SizeFlags.ExpandFill};column.AddChild(columns);
        var nav=new VBoxContainer();var navScroll=new ScrollContainer{CustomMinimumSize=new(240,0),HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled,SizeFlagsVertical=SizeFlags.ExpandFill};navScroll.AddChild(nav);
        _sidebar=TabletDesign.Wrap(navScroll,true);_sidebar.SizeFlagsHorizontal=SizeFlags.ShrinkBegin;columns.AddChild(_sidebar);
        for(int i=0;i<Keys.Length;i++)
        {
            int index=i;var b=new Button{Text=Title(Keys[i]),ToggleMode=true,FocusMode=FocusModeEnum.None,CustomMinimumSize=new(230,44)};
            b.AddThemeFontSizeOverride("font_size",16);b.Pressed+=()=>{_topics.Select(_topics.GetItemIndex(index));ShowTopic();};nav.AddChild(b);_navigation.Add(b);
        }
        var content=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill,SizeFlagsVertical=SizeFlags.ExpandFill};columns.AddChild(content);
        var scroll=new ScrollContainer{Name="HelpArticle", SizeFlagsVertical=SizeFlags.ExpandFill,HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};content.AddChild(scroll);_brief.SizeFlagsHorizontal=SizeFlags.ExpandFill;scroll.AddChild(_brief);
        _body=new RichTextLabel{Name="HelpFullText",BbcodeEnabled=true,ScrollActive=true,SizeFlagsVertical=SizeFlags.ExpandFill,Visible=false};_body.AddThemeFontSizeOverride("normal_font_size",18);content.AddChild(_body);
        _rules=new Button{Name="HelpRules",Text=L("Полные правила ›","Full rules ›"),FocusMode=FocusModeEnum.None};_rules.Pressed+=()=>{_full=!_full;ShowTopic();};content.AddChild(_rules);
        var footer = new VBoxContainer();
        footer.AddChild(new HSeparator());
        footer.AddChild(new Label{Text=L("Справка останавливает мир. Закройте её, чтобы вернуться к прежнему режиму времени.","Help pauses the world. Close it to return to the previous time mode."),AutowrapMode=TextServer.AutowrapMode.WordSmart});
        column.AddChild(footer);
        search.TextChanged += query =>
        {
            int id=_topics.GetSelectedId();
            _topics.Clear();
            string term=query.Trim();
            for(int i=0; i<Keys.Length; i++)
            {
                string key=Keys[i];
                bool match=term.Length==0 || Title(key).Contains(term,StringComparison.OrdinalIgnoreCase) ||
                    Steps(key).Any(t=>t.Contains(term,StringComparison.OrdinalIgnoreCase)) ||
                    Text(key).Contains(term,StringComparison.OrdinalIgnoreCase);
                _navigation[i].Visible=match;
                if(match)_topics.AddItem(Title(key),i);
            }
            empty.Visible=_topics.ItemCount==0;
            columns.Visible=!empty.Visible;
            _topics.Disabled=empty.Visible;
            if(empty.Visible)return;
            _topics.Select(id < 0 ? 0 : Math.Max(0,_topics.GetItemIndex(id)));
            _full=false;
            ShowTopic();
        };
        UiSafeArea.Track(this, () =>
        {
            var size = GetViewportRect().Size;
            bool small = size.Y < 540;
            bool wide = size.X >= 1080 && !small;
            var safe = UiSafeArea.Read(this);
            panel.OffsetTop = (small ? 6 : 66) + (float)safe.Top;
            panel.OffsetBottom = -(small ? 6 : 18) - (float)safe.Bottom;
            _sidebar.Visible = wide;
            _topics.Visible = !wide;
            footer.Visible = !small;
            if (_articleTitle is not null) _articleTitle.Visible = !small;
            column.AddThemeConstantOverride("separation", small ? 3 : 8);
        });
        ShowTopic();
    }
    private void ShowTopic()
    {
        int selected=_topics.GetSelectedId();
        if (selected<0 || selected>=Keys.Length) return;
        ((ScrollContainer)_brief.GetParent()).ScrollVertical=0;
        string key=Keys[selected];_body.Text="[b]"+Title(key)+"[/b]\n\n"+Text(key);
        foreach(var pair in _navigation.Select((b,i)=>(b,i)))pair.b.SetPressedNoSignal(pair.i==selected);
        _body.Visible=_full;((Control)_brief.GetParent()).Visible=!_full;
        _rules.Visible = key is not ("map" or "services" or "account" or "overflow" or "journey" or "storage" or "expansion" or "problems");
        if (!_rules.Visible && _full) { _full=false; _body.Visible=false; ((Control)_brief.GetParent()).Visible=true; }
        _rules.Text=_full?L("Краткие шаги ‹","Quick steps ‹"):L("Полные правила ›","Full rules ›");
        foreach(Node n in _brief.GetChildren()){_brief.RemoveChild(n);n.QueueFree();}
        var heading=new HBoxContainer();heading.AddChild(TabletDesign.Art(Icon(key),new(62,62)));var text=TabletDesign.Heading(Title(key),25);text.SizeFlagsHorizontal=SizeFlags.ExpandFill;heading.AddChild(text);
        _articleTitle = TabletDesign.Wrap(heading,true);
        _articleTitle.Visible = !IsInsideTree() || GetViewportRect().Size.Y >= 540;
        _brief.AddChild(_articleTitle);
        string[] steps=Steps(key);
        for(int i=0;i<steps.Length;i++)
        {
            var row=new HBoxContainer();row.AddChild(TabletDesign.Art(i==1?"check":Icon(key),new(38,38)));
            var label=new Label{Text=(i+1)+". "+steps[i],AutowrapMode=TextServer.AutowrapMode.WordSmart,SizeFlagsHorizontal=SizeFlags.ExpandFill};row.AddChild(label);_brief.AddChild(TabletDesign.Wrap(row));
        }
    }
    private static string Icon(string key)=>key switch{"storage"=>"warehouse","expansion"=>"home","problems"=>"book","harvest"=>"bag","land"=>"home","exchange" or "market"=>"market","production"=>"warehouse","workers"=>"people","logistics" or "dealership"=>"truck","politics"=>"vote","city"=>"city","holdings"=>"home",_=>"clock"};
    private string[] Steps(string key)
    {
        var extra=key switch
        {
            "logistics" when _economy?.EnterpriseSupply?.Continuous?.LocalOrders==true =>
                L("Для повторных местных заявок откройте «Пополнить сырьё» → «Регулярное снабжение». Укажите цену с доставкой и остаток денег. Снятие заявки сохраняет действующие договоры.",
                    "For repeat local orders open Restock inputs → Recurring supply. Set the delivered price and cash to keep. Existing contracts survive cancellation."),
            "market" when _economy?.ProductionContent?.Trade is not null =>
                L("Если у столицы дефицит, сравните местный лот и заявку с доставкой. Пересмотр запасов может изменить цену, но не гарантирует поступления.",
                    "When the capital is out of stock, compare a local listing and a delivered request. A stock review may change prices without restocking."),
            "city" or "exchange" when _economy?.CityDemand is not null =>
                L("В разделе «Город» видны бюджет жителей и помощь из казны. На терминале выберите «Биржа → Городу». Покупатели платят за фактически принятый товар из рюкзака.",
                    "City shows household funds and treasury aid. Select Exchange → City orders at the terminal. Buyers pay for accepted goods from your pack."),
            "map" when _economy?.Roads is not null =>
                L("Выберите клетку дороги для проверки цены и материалов. Если на карте есть старая дорога, она быстрее грунтовки. Для улучшения загрузите Тракт-Д1 и откройте «Строить дорогу» в автопарке.",
                    "Select a road cell for costs and materials. On maps with old roads, they are faster than dirt. Load a Trakt-D1 and choose Build road in your fleet to upgrade."),
            _ => ""
        };
        return extra.Length==0?BasicSteps(key):[..BasicSteps(key),extra];
    }
    private string[] BasicSteps(string key)=>key switch
    {
        "storage"=>[L("Откройте «Мои объекты» и выберите склад или предприятие. На входе хранится сырьё, на выходе — продукция.", "Choose a warehouse or workshop in My objects. Inputs hold materials and outputs hold products."),
            L("Подойдите к объекту. Для переноса выберите откуда, куда, товар и количество. Проверьте объём свободного места.", "Visit the object. Select source, destination, item and amount, then check free volume."),
            L("Дождитесь погрузки. Товар и место в резерве уже обещаны другим операциям. Для новой партии освободите выход.", "Wait for loading. Reserved goods and space belong to other operations. Free output space for the next batch.")],
        "expansion"=>[L("Выпуск и выполненные задания дают опыт отрасли. На странице развития проверьте доступный уровень.", "Production and completed quests grant industry XP. Check the available level in Development."),
            L("Доставьте материалы, завершите рейсы и оплачиваемые работы. Проверьте, хватит ли места и денег после стройки.", "Deliver materials, complete trips and finish jobs. Check space and cash after construction."),
            L("Оснастите новую линию отдельно. Для более сложного рецепта проверьте уровень технологии и модернизацию цеха.", "Equip the new line separately. For more complex recipes, check technology requirements and workshop upgrades.")],
        "problems"=>[L("Команда не сработала? Включите ход времени. Проверьте сообщение внизу и подойдите к месту действия.", "Action still pending? Resume time, check the message below and walk to the location."),
            L("Цех простаивает? Проверьте сырьё на входе, место на выходе, минимальный штат и свободные деньги на работу.", "Workshop idle? Check inputs, output space, minimum staffing and available payroll funds."),
            L("Не пришла покупка? Откройте «Покупки», проверьте срок и место выдачи. Для доставки нужен договор и свободное место.", "Missing purchase? Check the deadline and pickup point in Purchases. Delivery requires a contract and free space.")],
        "map"=>[L("Откройте карту кнопкой или клавишей M; весь город доступен без перемещения персонажа.","Open the map button or press M; inspect the whole city without moving your character."),L("Колесо или два пальца меняют масштаб; перетаскивание и стрелки сдвигают вид. Фильтры и выбор сохраняются.","Wheel or two fingers zoom; drag and arrows pan. Filters and selection are retained."),L("Нажмите на объект: вход, ступени дороги, свои карточки и законный маршрут. Чужие закрытые данные скрыты.","Select an object for its entrance, road stages, your cards and a legal route. Foreign private data stays hidden.")],
        "services"=>[L("Откройте «Хозяйство → Доставка». Укажите склады, товар и количество. Выберите перевозчика, рассчитайте стоимость, проверьте остаток денег и закажите доставку.", "Open My business → Delivery. Set warehouses, goods and amount. Choose a carrier and calculate the price. Check remaining funds and request delivery."),
            L("Проверьте срок ответа перевозчика. Пауза останавливает отсчёт.", "Check the carrier response deadline. Pausing stops the clock."),
            L("Плата начисляется за каждую разгруженную часть. Опоздание уменьшает её.", "Each unloaded part earns a payment. Late arrivals earn less.")],
        "account"=>[L("Откройте счёт и проверьте сумму. Просмотр не списывает деньги.", "Open the invoice and check the amount. Viewing leaves funds untouched."),
            L("Следите за сроком оплаты. Частичный платёж сначала гасит основной долг.", "Check the due date. Partial payments cover principal first."),
            L("Автоплата использует свободные деньги. Долг не мешает зарабатывать.", "Auto pay uses available funds. You can earn money while in debt.")],
        "overflow"=>[L("Излишек — настоящий товар под риском, а не новая вместимость.","Overflow is actual cargo at risk, not extra capacity."),L("У каждой партии свой срок: перенесите её либо освободите нормальное место.","Each lot has its own expiry: move it or free normal storage room."),L("Просмотр предупреждения не продлевает срок и не удаляет товар.","Viewing a warning does not extend expiry or remove goods.")],
        "journey"=>CityJourney.Steps.Select(x=>L(x.TitleRu+": "+x.BodyRu,x.TitleEn+": "+x.BodyEn)).ToArray(),
        "dealership"=>[L("Выберите машину в автосалоне: цена, вместимость и назначение указаны в карточке.","Choose a vehicle at the dealer: each card shows price, capacity and purpose."),L("Грузовики перевозят товары, добывающая техника работает на ресурсах, Тракт строит дороги.","Trucks carry goods, extraction machines work resource sites, and Trakt builds roads."),L("Без топлива. Тракт работает на дорогах; грузовые услуги доступны остальным подходящим моделям.","No fuel. Trakt works on roads; other suitable models can offer cargo delivery.")],
        "harvest"=>[L("Подойдите к ресурсу и начните добычу.","Visit a resource and start harvesting."),L("Товар появится после полного цикла; уход отменяет незавершённую работу.","Goods arrive after a complete cycle; leaving cancels unfinished work."),L("Следите за объёмом рюкзака и доступностью источника.","Watch backpack volume and resource availability.")],
        "land"=>[L("Выберите отмеченный свободный участок.","Select a designated available plot."),L("Бронь оплачивается отдельно; для стройки нужна собственная земля.","Reservation costs extra; building requires owned land."),L("Принесите материалы и проверьте проходы, прежде чем строить.","Bring materials and check access before building.")],
        "exchange"=>[L("Принесите свободный товар к столице.","Bring available goods to the capital."),L("Продажа подаёт заявку; расчёт происходит после торгов.","Selling submits a request; settlement follows the trading window."),L("При общем дефиците принят может быть только остаток спроса.","When demand is scarce, only part of your request may settle.")],
        "market"=>[L("На бирже откройте лавки участников. Для ставки нужна своя лавка.", "Open player shops on the exchange. Build your own shop to bid."),
            L("Выберите лот, количество и предел цены. Уточните место выдачи.", "Choose a lot, quantity and limit price. Check where to collect it."),
            L("Заберите покупку до истечения срока. Импорт выдаётся на терминале.", "Collect your purchase in time. Collect imports at the terminal.")],
        "production"=>[L("Проверьте все входы рецепта и свободный выходной склад.","Check every recipe input and output space."),L("Держите работников и деньги для фактической работы.","Provide workers and funds for actual work."),L("Производство, подвоз и отправка включаются независимо.","Production, inbound and outbound operate independently.")],
        "workers"=>[L("Численность меняется постепенно по рынку труда.","Headcount changes gradually through the labor market."),L("Новая ставка начинает действовать с задержкой.","New wage rates take effect after a delay."),L("Во время простоя зарплата не списывается, люди постепенно уходят.","Idle work is unpaid; workers gradually leave.")],
        "logistics"=>[L("Купите транспорт и настройте источники и получателей.","Buy transport and configure sources and destinations."),L("Проверьте груз, экипаж, свободное место и срок.","Check cargo, crew, capacity and deadline."),L("Остановка направления сохраняет активный рейс и его груз.","Disabling a direction preserves its active trip and cargo.")],
        "politics"=>[L("Для победы нужно строго больше половины голосов.","Victory requires strictly more than half the votes."),L("Вес блока зависит от текущей численности на выборах.","Voting weight depends on current workforce at the election."),L("Поддержка связывает голос только после полной передачи компенсации.","Support binds a vote only after full physical compensation.")],
        "holdings"=>[L("Откройте своё хозяйство в планшете игрока.","Open My holdings in the player tablet."),L("Сведения доступны дистанционно; местные действия требуют подхода.","View remotely; local actions require visiting the object."),L("Подробности содержат перенос, маршруты и действующие обязательства.","Details contain transfers, routes and active obligations.")],
        "city"=>[L("Рейтинг использует фиксированную справочную оценку.","Rankings use fixed reference valuations."),L("Чужие запасы и приватные условия не раскрываются.","Foreign stock and private terms remain hidden."),L("Оплата занятых, вакансии и объявленные ставки — разные показатели.","Current pay, vacancies and announced rates are distinct measures.")],
        _=>[L("Двигайтесь с помощью WASD или экранного стика.","Move with WASD or the on-screen joystick."),L("Подтверждайте действие кнопкой, Enter или Space.","Confirm actions with a button, Enter or Space."),L("Для выполнения команды на паузе включите ход времени.","Tablets open paused; run time to execute queued commands.")]
    };
    private string Title(string key) => key switch
    {
        "storage"=>L("Склады и перенос","Storage and transfer"),
        "expansion"=>L("Развитие предприятия","Business expansion"),
        "problems"=>L("Частые проблемы","Common problems"),
        "map"=>L("Карта города","City map"),"services"=>L("Услуги доставки","Delivery services"),"account"=>L("Счета и оплата","Invoices and payment"),"overflow"=>L("Переполнение","Overflow"),"journey"=>L("Короткий путь","Quick guide"),
        "dealership"=>L("Автосалон и автопарк","Dealer and fleet"),
        "holdings" => L("Моё хозяйство", "My holdings"),
        "city" => L("Капитал и рынок труда", "Capital and labor market"),
        "harvest" => L("Добыча и инвентарь", "Harvest and inventory"),
        "land" => L("Земля и строительство", "Land and construction"),
        "exchange" => L("Биржа столицы", "Capital exchange"),
        "market" => L("Лавки участников", "Participant shops"),
        "production" => L("Производство и запасы", "Production and stock"),
        "workers" => L("Работники и зарплата", "Workers and wages"),
        "logistics" => L("Перевозки", "Transport"),
        "politics" => L("Выборы и поддержка", "Elections and support"),
        _ => L("Управление и время", "Controls and time")
    };
    private string MovementHelp()
    {
        string controls = _freeControl ? L("В машине выберите направление клавишами WASD или стиком. Для съезда с дороги удерживайте направление 0,5 с. На ответвлении поворачивайте сразу. Занятый проезд останавливает машину.\n\n",
            "In a vehicle, choose a direction with WASD or the joystick. Hold an exit direction for 0.5 s to leave a road. Turn immediately onto a branch. Occupied space stops the vehicle.\n\n") : "";
        if (_movement is null) return controls;
        return controls + L($"Скорость бега по дороге {_movement.RunningSpeed(true)} км/ч, вне дороги {_movement.RunningSpeed(false)} км/ч. Предел для машины вне дороги {_movement.OffroadVehicleSpeed()} км/ч. Учитывайте также скорость модели.\n\n",
            $"Run at {_movement.RunningSpeed(true)} km/h on roads and {_movement.RunningSpeed(false)} km/h off road. Vehicle off-road limit {_movement.OffroadVehicleSpeed()} km/h. Model speed limits also apply.\n\n");
    }
    private string Text(string key) => key switch
    {
        "map" or "services" or "account" or "overflow" or "journey" or "storage" or "expansion" or "problems"=>string.Join("\n\n",Steps(key)),
        "dealership"=>L("Откройте «Хозяйство → Транспорт» и выберите автосалон. Подойдите к нему для покупки. После распределения найдите машину на стоянке.\n\nДля автоматических рейсов привезите пустую машину к предприятию, выйдите и назначьте её. Производство, подвоз и отправка включаются отдельно. Чтобы снова сесть за руль, отключите новые рейсы и дождитесь окончания текущего.\n\nКомплект для погрузки требует денег, материалов и времени. Сравните скорость погрузки с вместимостью. Тракт-Д1 перевозит стройматериалы для дорожных работ.",
            "Open Business → Vehicles and choose the dealer. Visit the dealer to buy. After allocation, find your vehicle in the parking area.\n\nFor automatic trips drive an empty truck to the business, get out and assign it. Production, inbound and outbound can run independently. Stop new trips and finish the current trip before driving again.\n\nHandling kits require funds, materials and time. Compare handling speed with cargo capacity. Trakt-D1 moves construction materials for road work."),
        "holdings" => L("Планшет доступен из любой точки: хозяйство, участники, действующие предложения и город. При движении глобальный планшет остаётся открытым. Локальная карточка закрывается после ухода от объекта.\n\nВ карточках раскрывайте работу/улучшения, перенос, работников и доставку. Зарплата меняется только у базы своей группы; подойдите к объекту. Для покупки грузовика, улучшений и переноса тоже нужен личный визит. Удалённый просмотр не отменяет этих правил.\n\nПоставки, производство и отправка независимы; начатый рейс завершается после остановки. Команда на паузе ждёт обычного тика. ", "The tablet is available anywhere: holdings, participants, existing agreements and city. It remains open while moving; a local card closes when you leave its object.\n\nExpand work/upgrades, transfers, workforce and logistics in a card. Change wages only at the group's base. Truck purchases, upgrades and transfers also require a visit. Remote viewing does not waive these rules.\n\nProduction, inbound and outbound are independent; started trips finish after stopping. A queued command waits for a normal tick. NPC difficulty levels and counteroffers arrive later."),
        "city" => L("Капитал = деньги с однократным учётом резервов + запасы + сырьё в производстве + справочная стоимость земли, построек и техники − признанные долги. Товары оцениваются по базовым ценам сохранённого профиля, не по цене объявления. Работники не являются имуществом.\n\nДо физической выдачи товар оценивается у продавца, денежный резерв — у покупателя; после выдачи соответствующие части переходят одновременно. Груз и возвратное место не считаются вторым товаром. Арендная плата не становится собственностью; купленные ресурсные права учитываются по принятой конвенции.\n\nКапитал города включает участников и казну; внешний бюджет столицы и агрегированные расходы на зарплату не являются активами жителей. Стадия города подтверждается после устойчивого прохождения порогов профиля, бонусов нет.\n\nСредняя ставка занятых взвешена по численности и действующей оплате. Среднее вакансий — по доступным обеспеченным местам и действующей ставке привлечения. Будущие ставки видны отдельно. Простой не платится, хотя ставка группы остаётся известной.", "Capital = money with reserves counted once + stock + WIP material inputs + reference land, building and equipment values minus recognised debt. Goods use saved-profile base prices, not offer prices. Workers are not property.\n\nBefore physical collection, goods remain valued for the seller and escrow for the buyer; corresponding portions transfer on collection. Cargo and return capacity do not create extra stock. Lease payments are expenses; purchased resource rights follow the capital valuation convention.\n\nCity capital includes participants and treasury; the external capital budget and aggregated wage expenses are not citizens' assets. City stages require sustained profile thresholds, with no bonuses.\n\nEmployed wage is weighted by headcount and current pay. Vacancy wage is weighted by affordable ready vacancies and effective attraction wage. Pending rates are separate. Idle work is unpaid although its rate remains public."),
        "harvest" => L("Молочное сырьё забирают в фермерском приёмном пункте: это поставки, без симуляции животных и порчи. Свёклу собирают с поля. Сыроварня: молочное сырьё → сыр; сахарный завод: свёкла → сахар; кондитерская: зерно + сахар + молочное сырьё → выпечка.\n\nВстаньте на клетку ресурса и нажмите «Добывать». Добыча повторяется, пока вы не остановите её, не уйдёте или не заполните инвентарь.\n\nЗаполнение кнопки показывает текущий цикл. Товар появляется только после завершения цикла. При уходе незавершённая работа теряется, уже добытое остаётся.\n\nСверху показаны ваши ресурсы и занятый объём рюкзака. У разных товаров может быть разный объём.", "Dairy supplies come from farmer collection depots; livestock and spoilage are not simulated. Beet grows in fields. Dairy: milk → cheese; sugar factory: beet → sugar; confectionery: grain + sugar + milk → pastry.\n\nStand on a resource cell and press Harvest. Cycles repeat until stopped, you leave, or your inventory fills.\n\nThe button fill shows the current cycle. Goods are awarded only when it completes. Leaving discards unfinished work; collected goods remain.\n\nThe top bar shows resources and used backpack volume. Items may have different unit volumes."),
        "land" => L("Выбирайте отмеченную свободную землю рядом с дорогой. Бронь временно удерживает участок и оплачивается отдельно. Для строительства нужна собственная земля с проходом к входу.\n\nПроверьте условия программы провинции. После покупки участка заберите поставку на терминале, загрузите материалы и перевезите на стройку. Если груз не помещается, повторите рейс. Стоимость и недостающие материалы видны в карточке участка.\n\nПеред сносом завершите работы и доставки. Откройте расчёт возврата, проверьте цену и подтвердите снос удержанием кнопки. Запасы остаются на земле. Следите за сроками хранения излишков.",
            "Choose available land near a road. A reservation temporarily holds the plot for a fee. Construction requires owned land with access to the entrance.\n\nRead the provincial grant terms. After buying land, collect supplies at the terminal, load the materials and bring them to the site. Make extra trips as needed. Check construction cost and missing items on the plot card.\n\nBefore demolition, finish work and deliveries. Check cost and recovered materials, then hold the confirmation button. Stock remains on the plot. Watch overflow deadlines."),
        "exchange" => L("Столица покупает товары, которые вы принесли к бирже. Цена указана за одну единицу. «Доступно» — товар, которым вы сейчас можете распорядиться.\n\nНажатие «Продать» подаёт заявку. До завершения торгов товар удерживается для неё и не может быть обещан второй раз. Если спроса не хватает всем, принятый объём может оказаться меньше заявки.\n\nПеревод товара и денег происходит при закрытии торгового окна. На паузе можно подготовить действие, затем включить время. Результаты доступны на вкладке «История». Оставшийся срок заказа и время до расчёта — разные сроки.", "The capital buys goods brought to the exchange. Prices are per unit. Available stock excludes goods already committed.\n\nSell submits a request. Goods are held until the trading window closes and cannot be promised twice. If demand is insufficient, the accepted quantity may be lower than requested.\n\nGoods and money transfer at closing. You can prepare an action while paused, then run time. Results appear in History. Order expiry and time to settlement are separate deadlines."),
        "market" => L("Лавки продают реальные товары участников. Выберите лот, количество и предел цены. При конкуренции проводится аукцион. Деньги под заявку удерживаются.\n\nПокупка даёт право получить товар: его нужно забрать в лавке продавца до указанного срока. Следите за вместимостью рюкзака. Просрочка и частичное получение рассчитываются по правилам рынка.\n\nВ своей лавке можно передавать товары и публиковать лоты.", "Shops sell actual participant stock. Choose a lot, quantity and price limit. Competing requests enter an auction; request funds are held.\n\nA purchase grants a claim: collect it at the seller shop before the deadline. Check backpack capacity. Expiry and partial collection follow market rules.\n\nAt your shop you can transfer stock and publish lots."),
        "production" => L("В карточке выберите линию. Её рецепт показывает расход материалов и выход продукции за партию. Для работы нужны сырьё, свободное место на выходе, работники и деньги.\n\nЛинии пользуются общими запасами предприятия. У каждой свой рецепт и штат. При неполном штате партия идёт дольше. Ниже минимума работа останавливается.\n\nОстановка сохраняет начатую партию. Для новой линии сначала расширьте предприятие и подготовьте материалы для оснащения. Перевод работников между линиями меняет их загрузку.",
            "Select a line on the business card. Its recipe shows materials and output per batch. Production needs inputs, free output space, workers and funds.\n\nLines share storage, each with its own recipe and crew. Partial staffing takes longer. Below minimum staffing, work stops.\n\nStopping preserves the current batch. To add a line, expand and supply materials for installation. Moving staff between lines changes their utilization."),
        "workers" => L("В карточке цеха сравните фактический штат, минимум для запуска и полный состав. Неполная смена работает медленнее. Ниже минимума выпуск останавливается.\n\nНайм и переход между предприятиями занимают время. Сравните свою ставку с предложениями на рынке труда. Новая ставка действует с задержкой.\n\nСтавка указана за одного работника за 100 тиков работы. При простое зарплата не списывается. Проверьте подвоз и место для продукции, чтобы не потерять работников при затяжном простое.",
            "Compare current, minimum and full staffing on the workshop card. Partial crews work more slowly. Production stops below minimum staffing.\n\nHiring and changing employers take time. Compare your wage with job offers. A new wage takes effect after a delay.\n\nEach rate is for one worker per 100 working ticks. Idle time is unpaid. Check supply and free output space to avoid losing workers during a prolonged stop."),
        "logistics" => L("Грузовик предприятия может отвозить его продукцию на собственный склад или в лавку и подвозить сырьё оттуда. Выбирайте источник и получателя.\n\nРабота производства, подвоз сырья и отправка продукции включаются раздельно. Машине нужны товар, свободное место, экипаж и деньги на зарплату.\n\nВыключение направления не отменяет начатый рейс: машина заканчивает его. Нельзя менять маршрут уже выполняемого рейса.", "An enterprise truck can deliver its output to your warehouse or shop and collect inputs from there. Choose source and destination.\n\nProduction, inbound collection and outbound delivery are separate switches. Trucks need stock, destination space, crew and payroll funds.\n\nDisabling a direction does not cancel a trip in progress. An active trip route cannot be changed."),
        "politics" => L("Цель партии — победить на выборах. Голос участника и голоса его текущих работников образуют его блок. Для победы нужно строго больше половины голосов. Безработные в текущих правилах не голосуют.\n\nДоговор поддержки связывает голос после выполнения условий компенсации. Его подробности видят только стороны. Капитал и количество работников сами по себе не заменяют результат выборов.", "Win the election to win the game. Each participant controls their own vote and their current workers' votes. Victory requires strictly more than half. Unemployed citizens do not vote under current rules.\n\nSupport agreements bind votes after compensation conditions are fulfilled. Details are private to the parties. Capital and workforce alone do not replace the election result."),
        _ => MovementHelp()+L("WASD — движение. Стрелки выбирают контекстное действие, Enter или Space подтверждают. Мышью можно нажимать кнопки и узнавать сведения об объектах.\n\nEscape открывает меню и останавливает мир. Планшеты по умолчанию тоже открываются с паузой. Можно подготовить действие и включить время переключателем. Разрешённое движение возобновляет время; при выходе из области объекта планшет закрывается.\n\nСправка останавливает мир. После её закрытия сохраняется прежнее состояние паузы. В Debug действия выполняются по тикам.", "WASD moves. Arrows select a contextual action; Enter or Space confirms. Use the mouse for buttons and object information.\n\nEscape opens the menu and pauses the world. Tablets open paused by default. Prepare an action and run time with the switch. Allowed movement resumes time; leaving the object area closes its tablet.\n\nHelp pauses the world and preserves the previous pause state when closed. Debug executes actions one tick at a time.")
    };
    private string L(string ru, string en) => PlayerText.Local(_language, ru, en);
}
