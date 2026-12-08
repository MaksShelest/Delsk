#if DEBUG || DELSK_DEVELOPER
using Godot;
using System.Text.Json;

public partial class Playfield
{
    private ResearchWorldViewer? _researchViewer;
    private bool _inspectionLoading;

    private void AddInspectionButton(Container container)
    {
        if (OS.GetName() is not ("Windows" or "Linux" or "macOS")) return;
        var button = new Button { Name = "OpenResearchInspection", Text = L("Исследовать мир в 3D", "Inspect world in 3D") };
        button.Pressed += ChooseInspection;
        container.AddChild(button);
    }

    private void ChooseInspection()
    {
        var dialog = new FileDialog
        {
            Title = L("Открыть исследовательское состояние", "Open research state"),
            Access = FileDialog.AccessEnum.Filesystem,
            FileMode = FileDialog.FileModeEnum.OpenFile,
            Filters = ["*.delsk-inspection ; Delsk research state"]
        };
        dialog.FileSelected += path => { dialog.QueueFree(); ConfirmInspection(path); };
        dialog.Canceled += dialog.QueueFree;
        AddChild(dialog);
        UiSafeArea.Popup(dialog, this, new(685, 450));
    }

    private void OpenInspectionFromArguments()
    {
        var args = OS.GetCmdlineUserArgs();
        int at = Array.IndexOf(args, "--inspect-research");
        if (at >= 0 && at + 1 < args.Length) ConfirmInspection(args[at + 1]);
    }

    private void ConfirmInspection(string path)
    {
        if (_session is null || _researchViewer is not null) { LoadInspection(path); return; }
        var consent = new ConfirmationDialog
        {
            Title = L("Сохранить текущий мир?", "Save the current world?"),
            DialogText = L("Игра сохранит текущую партию и откроет исследовательское состояние для просмотра.",
                "The game saves your current world, then opens the research state for inspection."),
            OkButtonText = L("Сохранить и открыть", "Save and open"),
            CancelButtonText = L("Отмена", "Cancel")
        };
        consent.Confirmed += () =>
        {
            consent.QueueFree();
            DeveloperReset();
            OpenMenu();
            if (TrySaveCurrent()) LoadInspection(path);
        };
        consent.Canceled += consent.QueueFree;
        AddChild(consent);
        UiSafeArea.Popup(consent, this, new(540, 160));
    }

    private async void LoadInspection(string path)
    {
        if (_inspectionLoading || _exitPending) return;
        _inspectionLoading = true;
        var shade = new ColorRect { Color = new Color(0.06f, 0.1f, 0.11f, 0.78f), MouseFilter = MouseFilterEnum.Stop, ZIndex = 145 };
        shade.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        var label = new Label { Text = L("Открываю контрольную точку и сверяю хеш…", "Opening the checkpoint and verifying its hash…"),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
        label.SetAnchorsAndOffsetsPreset(LayoutPreset.FullRect);
        shade.AddChild(label);
        AddChild(shade);
        try
        {
            var data = await Task.Run(() => InspectionWorld.Read(path));
            if (!IsInsideTree() || _left) return;
            CloseInspection();
            var viewer = new ResearchWorldViewer();
            viewer.Initialize(data, _language);
            viewer.ChooseAnother = ChooseInspection;
            viewer.CloseViewer = CloseInspection;
            viewer.ReturnToLab = () => ReturnFromInspection(data.Description.Lab);
            _researchViewer = viewer;
            AddChild(viewer);
        }
        catch (Exception ex)
        {
            if (IsInsideTree())
                ShowSaveError(L("Состояние не открыто. Проверьте файл и версию Delsk. ",
                    "Could not open this state. Check the file and Delsk version. ") + ex.Message);
            GD.PushWarning(ex.Message);
        }
        finally
        {
            if (GodotObject.IsInstanceValid(shade)) shade.QueueFree();
            _inspectionLoading = false;
        }
    }

    private void CloseInspection()
    {
        if (_researchViewer is not { } viewer) return;
        RemoveChild(viewer);
        viewer.QueueFree();
        _researchViewer = null;
    }

    private async void ReturnFromInspection(InspectionHost? host)
    {
        if (host is not null)
        {
            try
            {
                var ready = JsonSerializer.SerializeToElement(new { url = host.Url, instance = host.Instance });
                var address = await VerifyLab(ready);
                if (OS.ShellOpen(address) == Error.Ok) return;
            }
            catch (Exception ex) { GD.PushWarning(ex.Message); }
        }
        LaunchResearchLab(false);
    }
}
#endif
