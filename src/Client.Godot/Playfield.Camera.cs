using Godot;
using Simulation.Hosting;

public partial class Playfield
{
    private const float DragThreshold=10;
    private readonly Dictionary<int,Vector2> _cameraFingers=[];
    private Vector2 _touchOrigin;
    private ulong _touchStart;
    private bool _rightDrag,_touchDrag;
    private float _saveViewDelay;
    private const string CameraPath="user://camera.cfg";

    private bool CameraAllowed => _stage!=null && _view!=null && _session!=null && _surface==Surface.Play &&
        !_suspended && !_unfocused && !_left && !_exitPending && !_stage.Aiming &&
        !_tabletState.IsOpen && _helpOverlay==null && _roadWorkCard==null && _contextActions?.Expanded!=true &&
        _appearanceDialog==null && _gameSettingsDialog==null && _votingPanel?.Visible!=true &&
        _provincial?.Visible!=true && Window.GetFocusedWindow() is not { Exclusive:true };

    private void CancelCamera()
    {
        _rightDrag=_touchDrag=false;
        _cameraFingers.Clear();
    }

    private void ResetCamera()
    {
        CancelCamera();
        _stage?.RestoreView();
        _saveViewDelay=.1f;
        SaveCamera();
    }

    private void LoadCamera()
    {
        _saveViewDelay=0;
        var cfg=new ConfigFile();
        if(_worldId is not {} id || cfg.Load(CameraPath)!=Error.Ok || !cfg.HasSection(id))return;
        _stage?.RestoreView(cfg.GetValue(id,"yaw",0f).AsSingle(),cfg.GetValue(id,"zoom",PresentationStage.DefaultDistance).AsSingle());
    }

    private void SaveCamera()
    {
        if(_saveViewDelay<=0 || _stage==null || _worldId is not {} id)return;
        var cfg=new ConfigFile();
        if(Godot.FileAccess.FileExists(CameraPath) && cfg.Load(CameraPath)!=Error.Ok)
            GD.PushWarning("Reset unreadable local camera settings");
        cfg.SetValue(id,"yaw",_stage.CameraYaw);
        cfg.SetValue(id,"zoom",_stage.CameraZoom);
        if(cfg.Save(CameraPath)!=Error.Ok)GD.PushWarning("Could not save local camera settings");
        _saveViewDelay=0;
    }

    private void UpdateCameraInput(float delta)
    {
        if((_rightDrag || _cameraFingers.Count>0) && !CameraAllowed)CancelCamera();
        if(_saveViewDelay>0)
        {
            if(delta>=_saveViewDelay)SaveCamera();
            else _saveViewDelay-=delta;
        }
    }

    // Захватываем только касания, начавшиеся на игровом поле. Пальцы на стике
    // и прокручиваемых панелях остаются у их элементов управления.
    private void OnViewInput(InputEvent e)
    {
        if(!CameraAllowed || _stage==null || _view==null || e is InputEventMouse {Device:-1})return;
        switch(e)
        {
            case InputEventScreenTouch {Pressed:true} touch:
                if(_cameraFingers.Count==0)
                {
                    _touchOrigin=touch.Position;
                    _touchStart=Time.GetTicksMsec();
                    _touchDrag=false;
                }
                else _touchDrag=true;
                _cameraFingers[touch.Index]=touch.Position;
                break;
            case InputEventMouseButton {Pressed:true,ButtonIndex:MouseButton.Right}:
                _rightDrag=true;
                break;
            case InputEventMouseButton {Pressed:true,ButtonIndex:MouseButton.WheelUp or MouseButton.WheelDown} wheel:
                _stage.ZoomView(wheel.ButtonIndex==MouseButton.WheelUp?.85f:1.18f);
                CameraChanged();
                break;
            case InputEventMagnifyGesture gesture when _cameraFingers.Count==0 && gesture.Factor>0:
                _stage.ZoomView(1/gesture.Factor);
                CameraChanged();
                break;
            case InputEventMouseButton {Pressed:true,ButtonIndex:MouseButton.Left} click when !_rightDrag:
                PickWorld(click.Position);
                break;
            case InputEventMouseMotion motion when !_rightDrag && motion.ButtonMask==0 && _cameraFingers.Count==0:
                PickWorld(motion.Position);
                return;
            default:return;
        }
        _view.AcceptEvent();
    }

    private void PickWorld(Vector2 position)
    {
        if(_stage?.GetParent() is not SubViewport viewport || _view==null ||
            !new Rect2(Vector2.Zero,_view.Size).HasPoint(position))return;
        _stage.Pick(position/_view.Size*(Vector2)viewport.Size);
    }

    private void CameraChanged()
    {
        _saveViewDelay=.4f;
        if (_tutorial.Note(Lesson.Camera)) { SaveCityExperience(); Refresh(); }
    }

    private void RotateCamera(float pixels)
    {
        _stage!.Orbit(-pixels*Mathf.Tau/Mathf.Max(480,_view!.Size.X));
        CameraChanged();
    }

    private void CaptureCamera(InputEvent e)
    {
        if(!_rightDrag && _cameraFingers.Count==0)return;
        if(!CameraAllowed || _view==null || _stage==null){CancelCamera();return;}
        switch(e)
        {
            case InputEventMouse {Device:-1}:return;
            case InputEventMouseButton {ButtonIndex:MouseButton.Right,Pressed:false}:
                _rightDrag=false;
                break;
            case InputEventMouseMotion mouse when _rightDrag:
                if((mouse.ButtonMask & MouseButtonMask.Right)==0){_rightDrag=false;return;}
                RotateCamera(mouse.Relative.X);
                break;
            case InputEventScreenTouch {Pressed:false} up when _cameraFingers.Remove(up.Index):
                var point=_view.GetGlobalTransform().AffineInverse()*up.Position;
                if(!up.Canceled && !_touchDrag && Time.GetTicksMsec()-_touchStart<=420 &&
                    point.DistanceTo(_touchOrigin)<DragThreshold)PickWorld(point);
                break;
            case InputEventScreenDrag drag when _cameraFingers.TryGetValue(drag.Index,out var prior):
                var current=_view.GetGlobalTransform().AffineInverse()*drag.Position;
                _cameraFingers[drag.Index]=current;
                if(_cameraFingers.Count==1)
                {
                    if(!_touchDrag && current.DistanceTo(_touchOrigin)<DragThreshold)return;
                    RotateCamera(current.X-(_touchDrag?prior.X:_touchOrigin.X));
                    _touchDrag=true;
                }
                else if(_cameraFingers.Count==2)
                {
                    var other=_cameraFingers.First(f=>f.Key!=drag.Index).Value;
                    float before=prior.DistanceTo(other),after=current.DistanceTo(other);
                    if(Mathf.Min(before,after)>12)
                    {
                        _stage.ZoomView(before/after);
                        CameraChanged();
                    }
                }
                break;
        }
    }

    // TravelStick и FromKeys уже выбрали одно из восьми направлений. Гистерезис
    // удерживает сектор при вращении с зажатой клавишей или отклонённым стиком.
    private TravelHeading _screenIntent,_worldIntent;
    internal TravelHeading WorldHeading(TravelHeading screen,float yaw)
    {
        if(screen==default)return _screenIntent=_worldIntent=default;
        float angle=Mathf.Atan2(screen.Z,screen.X)-yaw;
        if(_screenIntent==screen && Mathf.Abs(Mathf.AngleDifference(Mathf.Atan2(_worldIntent.Z,_worldIntent.X),angle))<Mathf.DegToRad(25))
            return _worldIntent;
        _screenIntent=screen;
        float sector=Mathf.Round(angle/(Mathf.Pi/4))*(Mathf.Pi/4);
        return _worldIntent=new(Mathf.RoundToInt(Mathf.Cos(sector)),Mathf.RoundToInt(Mathf.Sin(sector)));
    }
}
