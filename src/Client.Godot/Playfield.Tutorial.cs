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
                CloseTablet();
                if (step is { } lesson) GoToLesson(lesson);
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

    private bool RecordTutorialPage()
    {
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

    private void UpdateTutorial(PlayerView view)
    {
        if (view.ProvincialProgram is null) return;
        bool changed = RecordTutorialPage();
        if (_tutorial.Observe(view, _scenario)) changed = true;
        long id = _tabletState.Kind is TabletKind.Enterprise or TabletKind.Object ? _tabletState.EnterpriseId
            : _playerTablet?.OpenBusinessId ?? 0;
        if (id > 0 && view.Enterprises.Any(e => e.Id.Value == id) && _tutorial.Note(Lesson.Card)) changed = true;
        // Выкуп провинции относится к личным командам. В публичной ленте его нет.
        if (_trackedKind == ActionKind.SellProvincialOutput && _trackedId is not null &&
            _session.Engine.Result(_trackedId)?.Status == ResultStatus.Accepted && _tutorial.Note(Lesson.Sale)) changed = true;
        if (changed) SaveCityExperience();
        _tutorialPanel?.ShowView(view, changed);
    }

    private void RenderLesson(PlayerView view)
    {
        if (_lessonButton is null || _goalWhere is null || _goalTitle is null || _goalHint is null) return;
        _lessonButton.Visible = view.ProvincialProgram is not null;
        if (!_lessonButton.Visible) return;
        var current = _tutorial.Current(view);
        _lessonButton.Text = current is { } step ? L("Урок ", "Guide ") + TutorialProgress.Chapter(step) : L("Уроки", "Guide");
        _lessonButton.TooltipText = L("Все главы, пропуск и повтор", "Chapters, skip and restart");
        if (current is not { } lesson) return;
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
            "starter" or "route" or "world" => L("Подробнее", "Details"),
            "map" => L("Карта", "Map"),
            "program" => L("Программа", "Grant"),
            "plant" => L("Открыть цех", "Workshop"),
            "terminal" or "offers" => L("Биржа", "Exchange"),
            "city" => L("Город", "City"),
            "fleet" => L("Транспорт", "Fleet"),
            "purchases" => L("Покупки", "Purchases"),
            _ => L("Открыть", "Open")
        };
    }

    private void GoToGoal()
    {
        var view = PlayerDesk.Read(_session.Engine, _human);
        if (view.ProvincialProgram is not null && _tutorial.Current(view) is { } lesson) GoToLesson(lesson);
        else if (_goalStep is { } step) ShowGuide(step);
    }

    // Уроки ведут к обычному экрану или показывают путь. Покупки требуют обычного подтверждения.
    private void GoToLesson(Lesson lesson)
    {
        var view = PlayerDesk.Read(_session.Engine, _human);
        var card = TutorialGuide.Explain(lesson, view, _scenario, _language);
        if (card.Position is { } target && target != view.Participant.Position)
        {
            ShowGuideTo(target);
            return;
        }
        switch (card.Destination)
        {
            case "world" or "route": _goalOpen = true; Refresh(); break;
            case "map": OpenCityMap(); break;
            case "program": OpenProvincial(view); break;
            case "starter":
                if (_goalStep is { X: >= 0 } step && view.Participant.Position != new Cell(step.X, step.Z))
                    ShowGuideTo(new(step.X, step.Z));
                else { _goalOpen = true; Refresh(); }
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
            case "offers": OpenExchangeOrMap(); _exchangeTablet?.SelectPage(1); break;
            default: OpenCitySection(card.Destination); break;
        }
    }
}
