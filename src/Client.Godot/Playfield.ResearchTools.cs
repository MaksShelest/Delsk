#if DEBUG || DELSK_DEVELOPER
using System.Diagnostics;
using System.Security.Cryptography;

using System.Text.Json;
using Godot;

public partial class Playfield
{
    private bool _labLaunching, _labHold;

    private void AddResearchLabButton(Container parent)
    {
        if (OS.GetName() is not ("Windows" or "Linux" or "macOS")) return;
        var button = new Button { Name = "ResearchLabButton", Text = L("Исследовательская лаборатория", "Research Lab") };
        button.Pressed += ShowLabChoices;
        parent.AddChild(button);
    }

    private void ShowLabChoices()
    {
        if (_labLaunching) return;
        if (_session is not null)
        {
            DeveloperReset();
            if (_surface != Surface.Maps) OpenMenu();
            _labHold = true;
        }
        var dialog = new ConfirmationDialog
        {
            Name = "ResearchLabChoices",
            Title = L("Исследовательская лаборатория", "Research Lab"),
            DialogText = _session is null?L("Лаборатория откроется в браузере.", "The lab opens in your browser."):
                L("Мир останется на паузе, пока вы работаете в лаборатории.", "The world stays paused while you use the lab."),
            OkButtonText = L("Открыть лабораторию", "Open Research Lab"),
            CancelButtonText = L("Отмена", "Cancel")
        };
        dialog.AddButton(L("Открыть лабораторию и закрыть игру", "Open Research Lab and close the game"), false, "exit");
        dialog.AddButton(L("Обновить…", "Update…"), false, "restart");
        void Launch(bool exitOnSuccess, bool restart = false)
        {
            dialog.Hide();
            dialog.QueueFree();
            Callable.From(() => LaunchResearchLab(exitOnSuccess, restart)).CallDeferred();
        }
        dialog.Confirmed += () => Launch(false);
        dialog.CustomAction += action =>
        {
            if (action == "exit") { Launch(true); return; }
            var confirm = new ConfirmationDialog
            {
                Title = L("Перезапустить и обновить лабораторию", "Restart and update the lab"),
                DialogText = L("Активная попытка остановится с сохранением доступных данных. Очередь останется на паузе.",
                    "The active run will stop and save available data. The queue will stay paused."),
                OkButtonText = L("Перезапустить", "Restart"),
                CancelButtonText = L("Отмена", "Cancel")
            };
            confirm.Confirmed += () => { confirm.QueueFree(); Launch(false, true); };
            confirm.Canceled += confirm.QueueFree;
            AddChild(confirm);
            UiSafeArea.Popup(confirm, this, new(580, 160));
        };
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        UiSafeArea.Popup(dialog, this, new(620, 150));
    }

    private async void LaunchResearchLab(bool exitOnSuccess, bool restart = false)
    {
        if (_labLaunching) return;
        _labLaunching = true;
        var progress = new AcceptDialog
        {
            Name = "ResearchLabLaunchStatus",
            Title = L("Исследовательская лаборатория", "Research Lab"),
            DialogText = L("Запускаю лабораторию. При первой сборке Runner это может занять несколько минут.",
                "Starting the lab. Building Runner for the first time may take a few minutes.")
        };
        AddChild(progress);
        UiSafeArea.Popup(progress, this, new(520, 135));
        progress.Confirmed += progress.Hide;
        progress.Canceled += progress.Hide;

        string? receipt = null;
        try
        {
            var (root, installed) = FindLab();
            string output = installed
                ? ProjectSettings.GlobalizePath("user://research-lab")
                : Path.Combine(root, "artifacts", "lab");
            string requests = ProjectSettings.GlobalizePath("user://lab-launch");
            Directory.CreateDirectory(requests);
            receipt = Path.Combine(requests, Guid.NewGuid().ToString("N") + ".json");
            using var child = StartLab(root, output, receipt, installed, restart);
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(restart ? 990 : 425));
            while (!File.Exists(receipt))
            {
                if (child.HasExited && !File.Exists(receipt))
                    throw new InvalidOperationException(L("Лаборатория завершилась при запуске. Проверьте Python 3.10+ и журналы в ",
                        "The lab exited during startup. Check Python 3.10+ and the logs in ") + Path.Combine(output, "startup"));
                await Task.Delay(150, deadline.Token);
            }
            using var result = JsonDocument.Parse(File.ReadAllText(receipt));
            var json = result.RootElement;
            string? status = json.GetProperty("status").GetString();
            if (status is not ("ready" or "existing"))
                throw new InvalidOperationException(json.GetProperty("message").GetString());
            string url = await VerifyLab(json);
            if (!IsInsideTree() || _left) return;
            bool opened = json.GetProperty("browserOpened").GetBoolean();
            bool stale = json.GetProperty("stale").GetBoolean();
            progress.DialogText = (stale
                ? json.TryGetProperty("message", out var message) && !string.IsNullOrEmpty(message.GetString())
                    ? message.GetString()
                    : L("Доступно обновление. Дождитесь окончания операций и откройте лабораторию снова.",
                        "Update available. Reopen the lab when active operations finish.")
                : status == "existing" ? L("Лаборатория уже работает.", "The lab is already running.")
                : L("Лаборатория запущена.", "Research Lab is running.")) + "\n" + url;
            if (!opened)
            {
                progress.DialogText += L("\nБраузер не подтвердил открытие.", "\nThe browser did not confirm opening.");
                progress.AddButton(L("Открыть ещё раз", "Try opening again"), false, "retry");
                progress.CustomAction += _ => { progress.Hide(); LaunchResearchLab(exitOnSuccess); };
            }
            if (!exitOnSuccess || !opened || stale) UiSafeArea.Popup(progress, this, new(620, 180));
            else { progress.QueueFree(); ExitGame(); }
        }
        catch (Exception error)
        {
            if (!GodotObject.IsInstanceValid(progress) || !IsInsideTree()) return;
            progress.DialogText = L("Не удалось открыть лабораторию. ", "Could not open the lab. ") + error.Message;
            UiSafeArea.Popup(progress, this, new(640, 185));
        }
        finally
        {
            if (GodotObject.IsInstanceValid(progress))
            {
                progress.VisibilityChanged += () => { if (!progress.Visible) progress.QueueFree(); };
                if (!progress.Visible) progress.QueueFree();
            }
            _labLaunching = false;
            if (receipt is not null)
                try { File.Delete(receipt); }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { GD.PushWarning(ex.Message); }
        }
    }

    private static (string Root, bool Installed) FindLab()
    {
        // В редакторе используем проект res://. Рядом с общим Godot может лежать чужой комплект.
        string packaged;
        if (!OS.HasFeature("editor"))
        {
            packaged = Path.Combine(Path.GetDirectoryName(OS.GetExecutablePath())!, "ResearchLab");
            if (File.Exists(Path.Combine(packaged, "scripts", "research_lab.py"))) return (packaged, true);
        }
        for (var item = new DirectoryInfo(ProjectSettings.GlobalizePath("res://")); item is not null; item = item.Parent)
        {
            if (File.Exists(Path.Combine(item.FullName, "ResearchLab.cmd")) &&
                File.Exists(Path.Combine(item.FullName, "src", "Research.Runner", "Research.Runner.csproj")))
                return (item.FullName, false);
            packaged = Path.Combine(item.FullName, "ResearchLab");
            if (File.Exists(Path.Combine(packaged, "scripts", "research_lab.py"))) return (packaged, true);
        }
        throw new FileNotFoundException("Компоненты ResearchLab не найдены рядом с Developer-клиентом или в исходниках.");
    }

    private static Process StartLab(string root, string output, string receipt, bool installed, bool restart)
    {
        using var catalog = typeof(Simulation.Hosting.EconomyCatalog).Assembly
            .GetManifestResourceStream("Delsk.economy-catalog.json") ?? throw new InvalidOperationException("Не найден каталог клиента.");
        string catalogHash = Convert.ToHexString(SHA256.HashData(catalog)).ToLowerInvariant();
        string build = typeof(Playfield).Assembly.ManifestModule.ModuleVersionId.ToString("N");
        string[] names = OperatingSystem.IsWindows() ? ["py", "python"] : ["python3", "python"];
        foreach (string executable in names)
        {
            var start = new ProcessStartInfo(executable) { WorkingDirectory = root, UseShellExecute = false, CreateNoWindow = true };
            if (executable == "py") start.ArgumentList.Add("-3");
            foreach (var argument in new[] { Path.Combine(root, "scripts", "research_lab.py"), installed ? "--installed" : "--prepare",
                "--open-browser", "--port", "0", "--output", output, "--launch-receipt", receipt,
                "--client-build", build, "--client-catalog", catalogHash })
                start.ArgumentList.Add(argument);
            if (restart) start.ArgumentList.Add("--restart");
            try { if (Process.Start(start) is { } running) return running; }
            catch (System.ComponentModel.Win32Exception) { }
        }
        throw new FileNotFoundException("Python 3.10+ не найден в PATH.");
    }

    private static async Task<string> VerifyLab(JsonElement json)
    {
        var url = new Uri(json.GetProperty("url").GetString()!);
        if (url.Scheme != "http" || url.Host != "127.0.0.1" || url.UserInfo.Length != 0 ||
            url.PathAndQuery != "/" || url.Fragment.Length != 0)
            throw new InvalidOperationException("Некорректный адрес исследовательской лаборатории.");
        string? instance = json.GetProperty("instance").GetString();
        using var http = new System.Net.Http.HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false })
            { Timeout = TimeSpan.FromSeconds(3), MaxResponseContentBufferSize = 4096 };
        using var health = JsonDocument.Parse(await http.GetStringAsync(new Uri(url, "api/health")));
        if (instance is null || health.RootElement.GetProperty("application").GetString() != "Delsk Research Lab" ||
            health.RootElement.GetProperty("instance").GetString() != instance)
            throw new InvalidOperationException("Локальный host не подтвердил запуск Delsk Research Lab.");
        return url.AbsoluteUri;
    }
}
#endif
