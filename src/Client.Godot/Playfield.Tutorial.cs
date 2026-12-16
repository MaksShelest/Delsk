using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class Playfield
{
    private TutorialProgress _tutorial = new();
    private TutorialPanel? _tutorialPanel;
    private Button? _lessonButton;

    private void ShowLessons(PlayerView view, VBoxContainer body)
    {
        if (view.ProvincialProgram is not null)
        {
            _tutorialPanel = new TutorialPanel(_tutorial, view, _scenario, _language);
            _tutorialPanel.Changed += SaveCityExperience;
            _tutorialPanel.HelpRequested += OpenHelp;
            _tutorialPanel.Go += step =>
            {
                if (!_tutorial.Disabled)
                {
                    _guideVisible = true;
                    SaveInterface();
                }
                if (step is Lesson.Move or Lesson.Camera) _goalOpen = true;
                CloseTablet();
                if (step is { } lesson && lesson is not (Lesson.Move or Lesson.Camera)) GoToLesson(lesson);
            };
            body.AddChild(_tutorialPanel);
        }
        // Пять прежних страниц остаются доступны из памятки, в старых мирах они открываются сразу.
        _journey = new(_language, _cityRead, IndustrialParcelRules.Applies(view.Economy), _friendly);
        _journey.Changed += SaveCityExperience;
        _journey.NavigateRequested += page =>
        {
            if (page == "map") OpenCityMap();
            else if (page == "notices") OpenCityNotices();
            else OpenCitySection(page);
        };
        if (_tutorialPanel is null) body.AddChild(_journey);
        else body.AddChild(new UiDisclosure(L("Краткая памятка", "Quick guide"), _journey));
    }

    private bool RecordTutorialPage(PlayerView? view = null)
    {
        // На паузе между открытием удалённой карточки и закрытием планшета может не быть тиков.
        long id = _tabletState.Kind is TabletKind.Enterprise or TabletKind.Object ? _tabletState.EnterpriseId
            : _playerTablet?.OpenBusinessId ?? 0;
        if (id > 0 && !_tutorial.Done(Lesson.Card) &&
            (view ?? PlayerDesk.Read(_session.Engine, _human)).Enterprises.Any(e => e.Id.Value == id))
            return _tutorial.Note(Lesson.Card);
        if (_tabletState.Kind == TabletKind.CityMap) return _tutorial.Note(Lesson.Map);
        if (_tabletState.Kind is TabletKind.Capital or TabletKind.Market)
        {
            bool changed = _tutorial.Note(Lesson.Exchange);
            if (_exchangeTablet?.SelectedPage is 1 or 5 && _tutorial.Note(Lesson.Offers)) changed = true;
            return changed;
        }
        return _playerTablet?.CurrentSection switch
        {
            "city" => _tutorial.Note(Lesson.City),
            "fleet" => _tutorial.Note(Lesson.Fleet),
            _ => false
        };
    }

    private bool _trackedStopOrders;

    private void UpdateTutorial(PlayerView view)
    {
        if (view.ProvincialProgram is null) return;
        bool changed = RecordTutorialPage(view);
        if (_tutorial.Observe(view, _scenario)) changed = true;
        // Выкуп провинции относится к личным командам. В публичной ленте его нет.
        if (_trackedKind == ActionKind.SellProvincialOutput && _trackedId is not null &&
            _session.Engine.Result(_trackedId)?.Status == ResultStatus.Accepted && _tutorial.Note(Lesson.Sale)) changed = true;
        if (_trackedKind == ActionKind.SetSupplyPolicy && _trackedStopOrders && _trackedId is not null &&
            _session.Engine.Result(_trackedId)?.Status == ResultStatus.Accepted && _tutorial.Note(Lesson.StopOrders)) changed = true;
        if (changed) SaveCityExperience();
        _tutorialPanel?.ShowView(view, changed);
    }

    private void HighlightLesson(Lesson? step, PlayerView view)
    {
        if (_contextActions is null) return;
        bool Fits(ContextChoice c) => step switch
        {
            Lesson.Parcel => c.Key == "buy:" + _goalStep?.TargetId,
            Lesson.Materials => c.Command?.Kind == ActionKind.CollectProvincialSupply,
            Lesson.Build when _goalStep?.Id == "program-load" => c.Key.StartsWith("grant-load:", StringComparison.Ordinal),
            Lesson.Build when _goalStep?.Id == "program-drop" => c.Key.StartsWith("grant-drop:", StringComparison.Ordinal),
            Lesson.Build when _goalStep?.Id == "build" => c.Key == "build:" + _goalStep.ItemId,
            Lesson.Card or Lesson.Enable or Lesson.Staff or Lesson.Batch or Lesson.Cargo or Lesson.Refill =>
                c.Key == "card:" + view.Enterprises.FirstOrDefault()?.Id.Value,
            Lesson.Exchange or Lesson.Sale or Lesson.Offers or Lesson.Purchase or Lesson.Order => c.Key == "exchange",
            Lesson.Gather => c.Command?.Kind == ActionKind.StartHarvesting,
            Lesson.Machine => c.Key == "dealership",
            Lesson.Cart => c.Key == "cart:buy",
            _ => false
        };
        _contextActions.Highlight(_friendly && _guideVisible && step.HasValue
            ? _choices.FirstOrDefault(c => c.Enabled && Fits(c))?.Key : null);
    }

    private void RenderLesson(PlayerView view)
    {
        if (_lessonButton is null || _goalWhere is null || _goalTitle is null || _goalHint is null) return;
        _lessonButton.Visible = view.ProvincialProgram is not null;
        if (!_lessonButton.Visible) return;
        var current = _tutorial.Current(view);
        HighlightLesson(current, view);
        _lessonButton.Text = current is { } step ? L("Урок ", "Guide ") + TutorialProgress.Chapter(step) : L("Уроки", "Guide");
        _lessonButton.TooltipText = L("Все главы, пропуск и повтор", "Chapters, skip and restart");
        if (current is not { } lesson) return;
        // Во время стройки обычный помощник уже знает, куда везти каждую часть поставки.
        if (lesson == Lesson.Build && _goalStep?.Id is "program-load" or "program-drop" or "wait-construction")
        {
            if (_goalStep.Id == "wait-construction")
                _goalHint.Text = L("Снимите паузу, чтобы стройка продолжилась.", "Resume time for building to continue.");
            return;
        }
        if (lesson == Lesson.Parcel && _goalStep is { } parcel)
        {
            if (parcel.Id == "program-land-unavailable") return;
            if (GuidePurchase(parcel, view.Participant.Position) is not null)
            {
                _goalWhere.Text = L("Купить", "Buy");
                return;
            }
        }
        var card = TutorialGuide.Explain(lesson, view, _scenario, _language);
        _goalTitle.Text = card.Title;
        _goalHint.Text = card.Body;
        if (_goalStep is { } goal && lesson is Lesson.Build or Lesson.Batch or Lesson.Enable or Lesson.Staff)
        {
            var gaps = FriendlyGuidance.Describe(goal.Gaps, _language, true);
            if (gaps.Length > 0) _goalHint.Text = gaps + "\n" + card.Body;
        }
        _goalWhere.Text = DestinationCaption(card, view);
        _goalWhere.TooltipText = card.Body;
        _goalWhere.Disabled = false;
    }

    private string DestinationCaption(LessonCard card, PlayerView view)
    {
        if (card.Position is {} target && target != view.Participant.Position)
            return _guideCell == target ? L("Скрыть путь", "Hide route") : L("Показать путь", "Show route");
        return card.Destination switch
        {
            "starter" when _goalStep is {X: >= 0} step && view.Participant.Position != new Cell(step.X,step.Z) =>
                _guideCell == new Cell(step.X,step.Z) ? L("Скрыть путь", "Hide route") : L("Показать путь", "Show route"),
            "starter" or "route" or "world" => L("Справка", "Help"),
            "map" => L("Карта", "Map"),
            "program" => L("Программа", "Grant"),
            "plant" => L("Открыть цех", "Workshop"),
            "terminal" or "offers" or "citygoods" => L("Биржа", "Exchange"),
            "city" => L("Город", "City"),
            "fleet" => L("Транспорт", "Fleet"),
            "purchases" => L("Покупки", "Purchases"),
            _ => L("Открыть", "Open")
        };
    }

    private void GoToGoal()
    {
        var view = PlayerDesk.Read(_session.Engine, _human);
        var current = view.ProvincialProgram is not null ? _tutorial.Current(view) : null;
        if (current == Lesson.Parcel && _goalStep is { } parcel &&
            GuidePurchase(parcel, view.Participant.Position) is not null) ShowGuide(parcel);
        else if (current is { } lesson) GoToLesson(lesson, view, toggleRoute: true);
        else if (_goalStep is { } step) ShowGuide(step);
    }

    // Уроки ведут к обычному экрану или показывают путь. Покупки требуют обычного подтверждения.
    private void GoToLesson(Lesson lesson, PlayerView? snapshot = null, bool toggleRoute = false)
    {
        var view = snapshot ?? PlayerDesk.Read(_session.Engine, _human);
        var card = TutorialGuide.Explain(lesson, view, _scenario, _language);
        void Route(Cell target)
        {
            if (toggleRoute || _guideCell != target) ShowGuideTo(target);
        }
        if (card.Position is { } target && target != view.Participant.Position)
        {
            Route(target);
            return;
        }
        switch (card.Destination)
        {
            case "world" or "route": OpenHelp(card.Topic); break;
            case "map": OpenCityMap(); break;
            case "program": OpenProvincial(view); break;
            case "starter":
                if (_goalStep is { X: >= 0 } step && view.Participant.Position != new Cell(step.X, step.Z))
                    Route(new(step.X, step.Z));
                else if (lesson == Lesson.Build && _goalStep?.Id is "program-load" or "program-drop" or "wait-construction")
                    ShowGuide(_goalStep);
                else OpenHelp(card.Topic);
                break;
            case "plant":
                if (view.Enterprises.FirstOrDefault() is {} enterprise)
                {
                    OpenPlayerTablet();
                    _playerTablet?.OpenHolding("building", enterprise.Id.Value);
                }
                else OpenCitySection("holdings");
                break;
            case "terminal": OpenExchangeOrMap(); break;
            case "citygoods": OpenExchangeOrMap(); _exchangeTablet?.SelectPage(6); break;
            case "offers": OpenExchangeOrMap(); _exchangeTablet?.SelectPage(1); break;
            default: OpenCitySection(card.Destination); break;
        }
    }
}
