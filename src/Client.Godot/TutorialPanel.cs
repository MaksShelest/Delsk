using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Переход между главами не отмечает действия выполненными.</summary>
public partial class TutorialPanel : VBoxContainer
{
    private readonly TutorialProgress _progress;
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly OptionButton _chapters = new() { Name = "TutorialChapter", FitToLongestItem = false };
    private readonly Label _counter = GameUi.Hint(""), _title = GameUi.Text("", 21), _text = GameUi.Text("", 17);
    private readonly ProgressBar _bar = new() { ShowPercentage = false, CustomMinimumSize = new(0, 7) };
    private readonly Button _go, _skip, _enable;
    private readonly VBoxContainer _steps = new();
    private readonly List<Button> _rows = [];
    private PlayerView _view;
    private Lesson _selected;
    private int _chapter;
    public string HelpTopic { get; private set; } = "basics";
    public event Action<string>? HelpRequested;
    public event Action<Lesson?>? Go;
    public event Action? Changed;

    public TutorialPanel(TutorialProgress progress, PlayerView view, ScenarioDefinition scenario, string language)
    {
        Name = "InteractiveTutorial";
        _progress = progress;
        _view = view;
        _scenario = scenario;
        _language = language;
        var line = new HBoxContainer();
        _chapters.SizeFlagsHorizontal = SizeFlags.ExpandFill;
        for (int chapter = 1; chapter <= 9; ++chapter)
            _chapters.AddItem(chapter + ". " + TutorialGuide.Chapter(chapter, _language));
        _chapters.ItemSelected += index => SelectChapter((int)index + 1);
        line.AddChild(_chapters);
        _counter.SizeFlagsHorizontal = SizeFlags.ShrinkEnd;
        _counter.SizeFlagsVertical = SizeFlags.ShrinkCenter;
        _counter.AutowrapMode = TextServer.AutowrapMode.Off;
        line.AddChild(_counter);
        AddChild(line);
        AddChild(_bar);
        var content = new VBoxContainer();
        _title.Name = "TutorialGoal";
        _text.Name = "TutorialDirections";
        content.AddChild(_title);
        content.AddChild(_text);
        var actions = TabletDesign.Flow();
        _go = GameUi.Button("TutorialGo", L("К цели", "Go to goal"), Follow, true);
        actions.AddChild(_go);
        actions.AddChild(GameUi.Button("TutorialHelp", L("Справка по шагу", "Step help"), () => HelpRequested?.Invoke(HelpTopic)));
        _skip = GameUi.Button("TutorialSkip", L("Пропустить шаг", "Skip step"), Skip);
        actions.AddChild(_skip);
        content.AddChild(actions);
        var layout = new TabletColumns { Breakpoint = 900 };
        var detail = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill, SizeFlagsStretchRatio = 1.65f };
        var list = new VBoxContainer { SizeFlagsHorizontal = SizeFlags.ExpandFill };
        layout.AddChild(detail);
        layout.AddChild(list);
        AddChild(layout);
        detail.AddChild(GameUi.Card(content));
        var settings = TabletDesign.Flow();
        _enable = GameUi.Button("TutorialToggle", "", Toggle);
        settings.AddChild(_enable);
        settings.AddChild(GameUi.Button("TutorialRestart", L("Начать обучение заново", "Restart tutorial"), Restart));
        list.AddChild(GameUi.Hint(L("Шаги главы", "Chapter steps")));
        list.AddChild(_steps);
        detail.AddChild(GameUi.Hint(L("Выполненные действия засчитываются сами. Покупки, развитие и выборы можно отложить.",
            "Completed actions count automatically. Purchases, upgrades and elections can wait.")));
        AddChild(settings);
        Resized += () =>
        {
            bool small = GetViewportRect().Size.Y < 480;
            _bar.Visible = !small;
            AddThemeConstantOverride("separation", small ? 3 : 8);
            content.AddThemeConstantOverride("separation", small ? 3 : 8);
            _title.AddThemeFontSizeOverride("font_size", small ? 18 : 21);
        };
        SelectChapter(progress.Current(view) is { } current ? TutorialProgress.Chapter(current) : 1);
    }

    private string L(string ru, string en) => PlayerText.Local(_language, ru, en);

    public void ShowView(PlayerView view, bool changed)
    {
        bool update = changed || view.Tick != _view.Tick;
        _view = view;
        if (update) ShowStep();
    }

    private void SelectChapter(int chapter)
    {
        _chapter = chapter;
        _chapters.Select(chapter - 1);
        foreach (var row in _rows) { _steps.RemoveChild(row); row.QueueFree(); }
        _rows.Clear();
        var lessons = TutorialProgress.InChapter(chapter, _view).ToArray();
        _selected = _progress.Current(_view) is { } current && lessons.Contains(current)
            ? current : lessons.FirstOrDefault(_progress.Pending, lessons[0]);
        foreach (var step in lessons)
        {
            var button = GameUi.Button("Lesson_" + (int)step, "", () => { _selected = step; ShowStep(); });
            button.ToggleMode = true;
            _steps.AddChild(button);
            _rows.Add(button);
        }
        ShowStep();
    }

    private void ShowStep()
    {
        int done = 0, index = 0;
        foreach (var step in TutorialProgress.InChapter(_chapter, _view))
        {
            var card = TutorialGuide.Explain(step, _view, _scenario, _language);
            var row = _rows[index++];
            bool completed = _progress.Done(step);
            if (completed) done++;
            string status = completed ? "✓  " : _progress.Skipped(step) ? L("Пропущено • ", "Skipped • ") : index + ". ";
            row.Text = status + card.Title;
            row.SetPressedNoSignal(_selected == step);
            if (_selected != step) continue;
            HelpTopic = card.Topic;
            _title.Text = status + card.Title;
            _text.Text = card.Body;
            _skip.Visible = _progress.Pending(step);
            _go.Text = completed ? L("Показать снова", "Show again") :
                _progress.Skipped(step) ? L("Вернуть шаг", "Restore step") : L("К цели", "Go to goal");
        }
        _enable.Text = _progress.Disabled ? L("Включить обучение", "Enable tutorial") : L("Отключить обучение", "Disable tutorial");
        _counter.Text = L($"Пройдено {done} из {_rows.Count}", $"Done {done} of {_rows.Count}");
        _bar.MaxValue = _rows.Count;
        _bar.Value = done;
    }

    private void Follow()
    {
        if (!_progress.Done(_selected)) _progress.Follow(_selected);
        Changed?.Invoke();
        Go?.Invoke(_selected);
    }

    private void Skip()
    {
        _progress.Skip(_selected);
        Changed?.Invoke();
        if (TutorialProgress.InChapter(_chapter, _view).Any(_progress.Pending)) SelectChapter(_chapter);
        else if (_progress.Current(_view) is { } pending) SelectChapter(TutorialProgress.Chapter(pending));
        else ShowStep();
    }

    private void Toggle()
    {
        _progress.Disabled = !_progress.Disabled;
        Changed?.Invoke();
        Go?.Invoke(null);
    }

    private void Restart()
    {
        _progress.Restart(_view.Participant.Position);
        _progress.Observe(_view, _scenario);
        Changed?.Invoke();
        SelectChapter(1);
    }
}
