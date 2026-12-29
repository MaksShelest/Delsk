using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Rendering only. Fixed-step world positions are interpolated independently of FPS.</summary>
public partial class PresentationStage : Node3D
{
    public event System.Action<int, int>? CellChosen;
    private Camera3D _camera = null!;
    public Vector2? HumanScreenPosition()
    {
        var human=_actors.Values.FirstOrDefault(a=>a.Human);
        return human is null||_camera is null||_camera.IsPositionBehind(human.Node.GlobalPosition)?null:_camera.UnprojectPosition(human.Node.GlobalPosition+Vector3.Up*.5f);
    }
    public const float CloseView=1.5f;
    public const float DefaultDistance=4.2f;
    private float _cameraDistance=DefaultDistance,_cameraTarget=DefaultDistance,_mapSpan=20;
    private Label3D? _locator;
    public float CameraYaw {get;private set;}
    public float CameraZoom => _cameraTarget;
    public bool Aiming => _aim!=null;
    public void Orbit(float radians)
    {
        if(Aiming || !float.IsFinite(radians))return;
        CameraYaw=MathF.IEEERemainder(CameraYaw+radians,Mathf.Tau);
        FollowHuman();
    }
    public void RestoreView(float yaw=0,float zoom=DefaultDistance)
    {
        CameraYaw=float.IsFinite(yaw) ? MathF.IEEERemainder(yaw,Mathf.Tau) : 0;
        _cameraTarget=_cameraDistance=float.IsFinite(zoom)?Mathf.Max(CloseView,zoom):DefaultDistance;
        FollowHuman();
    }
    private Vector3 _mapCenter;
    private readonly Dictionary<long,Label3D> _buildingStates=[];
    private float MaxView => Mathf.Max(CloseView+1f,_mapSpan*1.3f);
    public void ZoomView(float factor)
    {
        if(!Aiming && float.IsFinite(factor) && factor>0)
            _cameraTarget=Mathf.Clamp(_cameraTarget*factor,CloseView,MaxView);
    }
    public void ShowBuildingStates(Simulation.Hosting.PlayerView own,string language)
    {
        foreach(var (id,label) in _buildingStates)
        {
            var unit=own.Enterprises.FirstOrDefault(e=>e.Id.Value==id);label.Visible=unit is not null&&_cameraDistance<14;
            if(_driveWheels.TryGetValue(id,out var wheel))
                wheel.SetMeta("turning",unit!=null && CityMap.ProductionState(unit)=="Working");
            if(unit is not null)label.Text=(_frozen?PlayerText.Local(language,"Пауза игры · ","Game paused · "):"")+Simulation.Hosting.TabletText.Reason(language,unit.ReasonCode)+(unit.BatchId>0?$" · {100*unit.WorkDone/Math.Max(1,unit.WorkRequired)}%":"");
        }
    }
    private MeshInstance3D _selection = null!;
    private sealed class Mover(Node3D node, Vector3 at)
    {
        public Node3D Node = node;
        public Vector3 From = at;
        public Vector3 To = at;
        public float Elapsed = 1;
        public float Duration = 0.1f;
        public bool Human;
        public bool Loaded;
        public bool Walker;
        public bool Towing;
        public float TurnSeconds=0.1f;
        public bool SnapWalk;
        public Vector3 Last;
        public bool LastSet;
        public float Stride;
        public float Gait;
        public long ShownTick = -1;
        public int ShownQuantum;
        public Node3D? LegL,LegR,ArmL,ArmR,Hips,Bob;
        public Vector3 LegLRest,LegRRest,ArmLRest,ArmRRest,HipsRest,HipsRestPos;
        public float AngleFrom,AngleTo,AngleElapsed=1;
        public bool OnRoute;
    }
    private readonly System.Collections.Generic.Dictionary<long, Mover> _actors = new();
    private readonly Dictionary<long,Label3D> _speechLabels=[];
    private readonly System.Collections.Generic.Dictionary<long, Mover> _trips = new();
    private readonly System.Collections.Generic.List<Node3D> _staticNodes = new();
    private string _staticKey = "";
    private int _appearanceRevision=-1;
    private readonly Dictionary<string,(string Key,Node3D Node)> _stocks=[];
    public int StaticBuildCount {get;private set;}
    public int StockBuildCount {get;private set;}
    private bool _frozen = true;
    private bool _follow;
    private long _riddenVehicle;
    private float _frameInset;
    private float _frameInsetTarget;
    private readonly System.Collections.Generic.Dictionary<long, Node3D> _parked = new();

    public override void _Ready()
    {
        _camera = new Camera3D { Current = true, Fov = 46, Near = 0.05f };
        AddChild(_camera);
        AddChild(_sky); AddChild(_sun); AddChild(_fill);
        _shadowDefaults=(_sun.DirectionalShadowMode,_sun.DirectionalShadowMaxDistance,_sun.DirectionalShadowSplit1);
        _selection = new MeshInstance3D { Mesh = new BoxMesh { Size = new Vector3(0.96f, 0.025f, 0.96f) }, Visible = false };
        _selection.MaterialOverride = new StandardMaterial3D { AlbedoColor = new Color("f2cd6a"), ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded };
        AddChild(_selection);
    }

    private readonly WorldEnvironment _sky = new();
    private readonly DirectionalLight3D _sun = new(), _fill = new();
    private (DirectionalLight3D.ShadowMode Mode,float Range,float Split) _shadowDefaults;
    private void SetLighting()
    {
        _sky.Environment=new Godot.Environment
        { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("96aeb2"), AmbientLightSource=Godot.Environment.AmbientSource.Color, AmbientLightColor=new("f1e7cd"), AmbientLightEnergy=.32f };
        _sun.RotationDegrees=new(-48,-35,0);
        _sun.LightColor=new("fff2d4");
        _sun.LightEnergy=.75f;
        _sun.ShadowEnabled=true;
        // На обзорной высоте тень стебля всё равно меньше пикселя.
        (_sun.DirectionalShadowMode,_sun.DirectionalShadowMaxDistance,_sun.DirectionalShadowSplit1)=
            WorldSkins.Nature==null?_shadowDefaults:(DirectionalLight3D.ShadowMode.Parallel2Splits,24f,.33f);
        _fill.RotationDegrees=new(-28,140,0);
        _fill.LightColor=new("dae5da");
        _fill.LightEnergy=.16f;
        WorldSkins.Look?.Light(_sky.Environment,_sun,_fill);
    }

    /// <summary>Доля ширины окна, которую закрывает боковая панель. Ноль возвращает обычный кадр.</summary>
    public void SetSidePanelInset(float coveredFraction)=>_frameInsetTarget=Mathf.Clamp(coveredFraction,0,.8f);
    public Vector2? FocusScreenPosition()
    {
        if(_camera is null)return null;
        var point=FocusPoint()+Vector3.Up*.5f;
        return _camera.IsPositionBehind(point)?null:_camera.UnprojectPosition(point);
    }
    public override void _Process(double delta)
    {
        _cameraDistance=Mathf.MoveToward(_cameraDistance,_cameraTarget,(float)delta*Mathf.Max(5,_cameraTarget*2));
        // Короткий шаг, чтобы редкий длинный кадр не перескакивал фокус.
        _frameInset=Mathf.MoveToward(_frameInset,_follow?_frameInsetTarget:0,Mathf.Min((float)delta,.05f)*1.8f);
        foreach (var mover in _actors.Values.Concat(_trips.Values).Concat(_fleet.Values).Concat(_roadEquipment.Values.Select(e=>e.Mover)))
        {
            if(!_frozen)
            {
                mover.Elapsed = Mathf.Min(mover.Duration, mover.Elapsed + (float)delta);
                float span=mover.Duration<=0f?1f:mover.Elapsed/mover.Duration;
                var next = mover.From.Lerp(mover.To, Mathf.Clamp(span, 0, 1));
                var displacement = next - mover.Node.Position;
                mover.Node.Position = next;
                float turn=Mathf.Max(.05f,mover.TurnSeconds);
                mover.AngleElapsed=Mathf.Min(turn,mover.AngleElapsed+(float)delta);
                // Угол ±π через Euler Y не меняет базис. Поворот задаётся базисом.
                if (mover.AngleFrom != mover.AngleTo)
                {
                    ApplyYaw(mover, Mathf.LerpAngle(mover.AngleFrom, mover.AngleTo, mover.AngleElapsed / turn));
                    if (mover.AngleElapsed >= turn) mover.AngleFrom = mover.AngleTo;
                }
                if (mover.Walker && displacement.LengthSquared() > 0.00000001f)
                    TargetRotation(mover, displacement.X, displacement.Z, true);
            }
            if(mover.Walker)StepWalk(mover,delta,!_frozen);
        }
        if(!_frozen)StepMechanisms((float)delta);
        FollowHuman();
    }

    public void Show(PresentationFrame frame, bool frozen, long selectedBuilding, string you, bool followHuman, string language="ru", int quantum=0, bool ownership=false)
    {
        bool snap = frozen || _frozen || _follow != followHuman;
        _frozen = frozen;
        _follow = followHuman;_mapSpan=Mathf.Max(frame.MapWidth,frame.MapHeight);_mapCenter=new(frame.MapWidth/2f-.5f,0,frame.MapHeight/2f-.5f);
        _cameraDistance=Mathf.Min(_cameraDistance,MaxView);
        _cameraTarget=Mathf.Min(_cameraTarget,MaxView);
        bool appearanceChanged=_appearanceRevision!=WorldSkins.Revision;
        if (appearanceChanged)
        {
            SetLighting();
            foreach(long owner in _handcarts.Keys.ToArray()) DropHandcart(owner);
            foreach (var tile in _roadSurfaces.Values.Concat(_roadDetours.Values))
            {
                RemoveChild(tile.Mesh);
                tile.Mesh.QueueFree();
            }
            foreach(var group in _roadGroups.Values)
            {
                RemoveChild(group.Mesh);
                group.Mesh.QueueFree();
            }
            _roadGroups.Clear();
            _paved=[];
            _roadSurfaces.Clear();
            _roadDetours.Clear();
        }
        _appearanceRevision=WorldSkins.Revision;
        WorldArt.MapKey=frame.Layout?.SourceId ?? frame.MapWidth+"x"+frame.MapHeight;
        string staticKey = (WorldSkins.Look==null ? "" : string.Join(",",frame.RoadCells.Select(r=>r.Cell)))+"|"+frame.Layout?.SourceSha256+"|"+WorldSkins.Revision+"|"+WorldArt.MapKey+"|"+frame.MapWidth + "x" + frame.MapHeight + "|" + string.Join(",", frame.Markers.Where(m=>m.Kind!="ground").Select(m =>
            WorldSkins.Nature!=null && m.Kind is "resource" or "resource-depleted"
                ? $"patch:{m.X}:{m.Z}:{m.Label}"
                : $"{m.Kind}:{m.X}:{m.Z}:{(m.Kind == "capital" ? "" : m.Label)}:{(m.Kind == "capital" ? 0 : m.EntityId)}:{m.OwnerId}:{m.Level}:{m.ResourceSparse}:{m.FacingX}:{m.FacingZ}:{m.Warehouse?.Known}:{(m.Kind.StartsWith("resource",StringComparison.Ordinal)?WorldArt.StateOf(m):"")}:{string.Join(";",m.Footprint)}:{string.Join(";",m.Walls)}"));
        // У Classic и Cozy на новом тракте тоже есть сенокос. Освобождаем
        // площадку при изменении маршрута дороги, но не её уровня.
        bool changedMargins=WorldSkins.Look==null && frame.Layout?.SourceId==PlayMaps.LongTractV2ScenarioId &&
            (frame.RoadCells.Length!=_roadSurfaces.Count || frame.RoadCells.Any(r=>!_roadSurfaces.ContainsKey(r.Cell)));
        if (_staticKey != staticKey || changedMargins)
        {
            _staticKey = staticKey;
            RebuildStatic(frame);
        }
        if (WorldSkins.Nature is {} nature) ShowResources(frame,nature);
        _shown=frame;_ownership=ownership;
        ShowWarehouseStock(frame);ShowLand(frame,ownership);ShowRoads(frame);ShowFleet(frame,snap,appearanceChanged,language);ShowRoadEquipment(frame,snap,appearanceChanged);
        var liveActors = new System.Collections.Generic.HashSet<long>();
        foreach (var actor in frame.Actors)
        {
            liveActors.Add(actor.Id);
            var at = new Vector3(actor.X + (actor.OffsetX - 500) / 1000f, 0f, actor.Z + (actor.OffsetZ - 500) / 1000f);
            if (!_actors.TryGetValue(actor.Id, out var mover))
            {
                var body = new Node3D {Name="Actor_"+actor.Id};
                body.AddChild(WorldSkins.Person(actor.Id,actor.Human,you,language));
                body.Position = at;
                AddChild(body);
                mover = new Mover(body, at) { Human = actor.Human, Walker = true, TurnSeconds = 0.12f };
                BindLimbs(mover);
                _actors[actor.Id] = mover;
            }
            if(appearanceChanged && mover.ShownTick >= 0)
            {
                var prior=mover.Node.GetNodeOrNull<Node3D>("Appearance");
                if(prior is not null){mover.Node.RemoveChild(prior);prior.QueueFree();}
                mover.Node.AddChild(WorldSkins.Person(actor.Id,actor.Human,you,language));
                BindLimbs(mover);
            }
            mover.Node.Visible=actor.VehicleId==0;
            ShowHandcart(mover,actor);
            if(!mover.Node.Visible)ResetLimbs(mover);
            if(actor.Human)_riddenVehicle=actor.VehicleId;
            var facing = new Vector2(actor.FacingX, actor.FacingZ);
            bool sameTime = mover.ShownTick == frame.Tick && mover.ShownQuantum == quantum;
            bool snapWalker = mover.ShownTick < 0 || (frozen && !sameTime);
            if (frozen && sameTime)
            {
                // Pausing between quanta keeps the position already rendered.
                mover.From = mover.To = mover.Node.Position;
                mover.Elapsed = mover.Duration;
            }
            else if(actor.Motion.Active)
            {
                float shown = (float)quantum / SimulationEngine.TravelQuantaPerTick;
                float toward = (float)(quantum + 1) / SimulationEngine.TravelQuantaPerTick;
                var pose = PedestrianPoseMath.At(actor.Motion, snapWalker ? shown : toward);
                Target(mover, new Vector3(pose.X, 0f, pose.Z), 0.1f, snapWalker);
                if (snapWalker && (pose.FaceX != 0 || pose.FaceZ != 0))
                    TargetRotation(mover, pose.FaceX, pose.FaceZ, true);
            }
            else
            {
                if (snapWalker && facing != Vector2.Zero && !mover.OnRoute)
                    TargetRotation(mover, facing.X, facing.Y, true);
                Target(mover, at, 0.1f, snapWalker);
            }
            // During a routed walk Core keeps the initial heading. Preserve the final visual heading on arrival.
            mover.OnRoute = actor.Motion.Active;
            mover.ShownTick = frame.Tick;
            mover.ShownQuantum = quantum;
            int labelRow = frame.Actors.Count(other => other.X == actor.X && other.Z == actor.Z && other.Id < actor.Id);
            var caption=mover.Node.GetNodeOrNull<Label3D>("Appearance/Caption");
            if(caption is not null)
            {
                caption.Position=new(0,WorldProportions.CaptionHeight+(WorldSkins.Look!=null?.10f:0)+labelRow*.18f,0);
                caption.Visible=_cameraDistance<(actor.Human?15f:7f);
                caption.PixelSize=Mathf.Clamp(.00074f*_cameraDistance,.0021f,.005f);
                caption.Text=(actor.Human?you+" · ":"")+WorldSkins.ActorName(actor.Id,language);
            }
        }
        foreach (long id in _actors.Keys.Where(id => !liveActors.Contains(id)).ToArray())
        { DropHandcart(id); _actors[id].Node.QueueFree(); _actors.Remove(id);_speechLabels.Remove(id); }
        var live = new System.Collections.Generic.HashSet<long>();
        Node3D Courier(PresentationTrip job)
        {
            if (!job.Porter) return WorldSkins.Truck(job.Loaded);
            var worker=WorldSkins.Person(job.OwnerId,false,you,language);
            var caption=worker.GetNode<Label3D>("Caption");
            caption.Text=PlayerText.Local(language,"Снабжение","Supply")+" #"+job.OwnerId+
                (job.Loaded?" · "+PlayerText.Item(language,job.ItemId):"");
            caption.Modulate=new Color("ffcd76");
            WorldModels.Part(worker,new BoxMesh{Size=new(.24f,.27f,.12f)},new("cc7028"),new(0,.35f,.13f));
            WorldModels.Part(worker,new BoxMesh{Size=new(.25f,.045f,.13f)},new("ffe4a3"),new(0,.39f,.13f));
            if(job.Loaded)
            {
                WorldModels.Part(worker,new BoxMesh{Size=new(.32f,.22f,.24f)},new("b37843"),new(0,.28f,-.21f));
                WorldModels.Part(worker,new BoxMesh{Size=new(.05f,.23f,.25f)},new("ffe3a1"),new(0,.28f,-.21f));
            }
            return worker;
        }
        foreach (var trip in frame.Trips)
        {
            live.Add(trip.LogisticsId);
            // Draw beside the loading door so a cart on the building's cell is not hidden by its roof.
            float offset=trip.Porter ? (trip.LogisticsId%3-1)*.25f : .28f;
            var at = new Vector3(trip.X + offset, trip.Porter ? 0f : .08f, trip.Z + 0.42f);
            if (!_trips.TryGetValue(trip.LogisticsId, out var mover))
            {
                var body = new Node3D();
                body.Position = at;
                AddChild(body);
                body.AddChild(Courier(trip));
                mover = new Mover(body, at) { Loaded = trip.Loaded, Walker=trip.Porter };
                if (trip.Porter) BindLimbs(mover);
                _trips[trip.LogisticsId] = mover;
            }
            if (mover.Loaded != trip.Loaded || appearanceChanged)
            {
                foreach (Node child in mover.Node.GetChildren()) {mover.Node.RemoveChild(child);child.QueueFree();}
                mover.Node.AddChild(Courier(trip));
                mover.Loaded = trip.Loaded;
                if (trip.Porter) BindLimbs(mover);
            }
            var heading = at - mover.To;
            if (heading.LengthSquared() > 0.001f) TargetRotation(mover,heading.X,heading.Z,snap);
            Target(mover, at, 1, snap, !trip.Porter);
        }
        foreach (long id in _trips.Keys.Where(id => !live.Contains(id)).ToArray())
        { _trips[id].Node.QueueFree(); _trips.Remove(id); }
        foreach (var parked in _parked) parked.Value.Visible = !live.Contains(parked.Key);
        var selected = frame.Markers.FirstOrDefault(m => m.Kind == "production" && m.EntityId == selectedBuilding);
        _selection.Visible = selected is not null;
        if (selected is not null) _selection.Position = new Vector3(selected.X, 0.075f, selected.Z);
        if (_follow) FollowHuman();
        else
        {
            float span = Mathf.Max(frame.MapWidth, frame.MapHeight);
            var center = new Vector3(frame.MapWidth / 2f - 0.5f, 0, frame.MapHeight / 2f - 0.5f);
            _camera.Position = center + new Vector3(0, span * 0.8f, span * 0.7f);
            _camera.LookAt(center, Vector3.Up);
        }
    }

    public void ShowSpeech(IReadOnlyList<SpeechCue> cues,string language,bool visible)
    {
        foreach(var pair in _speechLabels)pair.Value.Visible=false;
        if(!visible)return;
        int row=0;
        foreach(var cue in cues)
        {
            if(!_actors.TryGetValue(cue.Actor,out var actor))continue;
            if(!_speechLabels.TryGetValue(cue.Actor,out var label))
            {label=new Label3D{FontSize=28,PixelSize=.006f,Position=new(0,WorldProportions.CaptionHeight+.34f,0),Billboard=BaseMaterial3D.BillboardModeEnum.Enabled,OutlineSize=5,Modulate=new("fff4ce"),NoDepthTest=true};actor.Node.AddChild(label);_speechLabels[cue.Actor]=label;}
            label.Position=new(0,WorldProportions.CaptionHeight+.34f+.22f*row++,0);
            label.Text=PresentationEffects.Text(cue,language);label.Visible=true;
        }
    }

    private void ShowWarehouseStock(PresentationFrame frame)
    {
        var live=new HashSet<string>();
        foreach(var marker in frame.Markers)
        {
            if(marker.Warehouse is not {Known:true} visual||visual.Goods.All(g=>g.Volume<=0))continue;
            var piles=WarehouseVisuals.Layout(visual);if(piles.Length==0)continue;
            string id=marker.Kind+":"+marker.EntityId+":"+marker.X+":"+marker.Z;live.Add(id);
            string key=string.Join(";",piles.Select(p=>$"{p.ItemId}:{p.Slot}:{p.Layers}"));
            if(_stocks.TryGetValue(id,out var old)&&old.Key==key)continue;
            if(old.Node is not null){RemoveChild(old.Node);old.Node.QueueFree();}
            var node=WorldSkins.Look?.Warehouse(marker,piles) ?? WorldModels.WarehouseStock(marker,piles);node.Position=new(marker.X,.045f,marker.Z);AddChild(node);_stocks[id]=(key,node);StockBuildCount++;
        }
        foreach(var id in _stocks.Keys.Where(k=>!live.Contains(k)).ToArray()){RemoveChild(_stocks[id].Node);_stocks[id].Node.QueueFree();_stocks.Remove(id);}
    }

    private static void Target(Mover mover, Vector3 at, float duration, bool snap, bool grid = false)
    {
        if(grid && !snap && !mover.To.IsEqualApprox(at))
        {
            var next=at-mover.To;
            if(Mathf.Abs(next.X)>.01f && Mathf.Abs(next.Z)>.01f || Mathf.Abs(next.X)+Mathf.Abs(next.Z)>1.01f)snap=true;
            else if(!mover.Node.Position.IsEqualApprox(mover.To))mover.Node.Position=mover.To;
        }
        if (snap)
        {
            mover.From = mover.To = mover.Node.Position = at;
            mover.Elapsed = mover.Duration;
            mover.SnapWalk=true;
            return;
        }
        if (mover.To.IsEqualApprox(at)) return;
        mover.From = mover.Node.Position;
        mover.To = at;
        mover.Elapsed = 0;
        mover.Duration = duration;
    }

    private void ApplyYaw(Mover mover,float angle)
    {
        // Базис записывается столбцами. Ровно ±π остаётся настоящим разворотом и не требует сдвига Эйлера.
        float s=Mathf.Sin(angle),c=Mathf.Cos(angle);
        var basis=new Basis(new Vector3(c,0,-s),Vector3.Up,new Vector3(s,0,c)).Orthonormalized();
        mover.Node.Transform=new Transform3D(basis,mover.Node.Position);
    }
    private static float YawOf(Mover mover){var forward=-mover.Node.Basis.Z;return Mathf.Atan2(-forward.X,-forward.Z);}
    private void TargetRotation(Mover mover,float x,float z,bool snap)
    {
        float angle=Mathf.Atan2(-x,-z);
        if(snap)
        {
            mover.AngleFrom=mover.AngleTo=angle;
            mover.AngleElapsed=1;
            if (Mathf.Abs(Mathf.AngleDifference(YawOf(mover), angle)) > 0.001f) ApplyYaw(mover, angle);
            return;
        }
        if(Mathf.Abs(Mathf.AngleDifference(mover.AngleTo,angle))<0.001f)return;
        mover.AngleFrom=YawOf(mover);mover.AngleTo=angle;mover.AngleElapsed=0;
    }

    public void ResetMotion()
    {
        foreach (var mover in _actors.Values.Concat(_trips.Values).Concat(_fleet.Values).Concat(_roadEquipment.Values.Select(e=>e.Mover)))
        { mover.From = mover.To = mover.Node.Position; mover.Elapsed = mover.Duration; }
        _frozen = true;
    }

    private Vector3 FocusPoint()
    {
        var human=_actors.Values.FirstOrDefault(m=>m.Human);
        if(human is null)return _mapCenter;
        return _riddenVehicle!=0&&_fleet.TryGetValue(_riddenVehicle,out var ridden)?ridden.Node.Position:human.Node.Position;
    }
    private Vector3? _aim;
    private float _aimDistance=3.4f;
    public void AimAt(Vector3 point,float distance=3.4f){_aim=point;_aimDistance=Mathf.Clamp(distance,1.6f,14f);}
    public void ClearAim() { _aim=null; FollowHuman(); }
#if DEBUG || DELSK_DEVELOPER
    public void ObserveFrom(Vector3 position, Vector2 pitchYaw)
    {
        _camera.Position = position;
        _camera.Rotation = new(pitchYaw.X, pitchYaw.Y, 0);
    }
#endif
    private void FollowHuman()
    {
        if(_locator!=null)_locator.Visible=_follow&&!Aiming;
        if(_follow || Aiming)
        {
            // На общем плане слишком близкая отсечка съедает точность буфера глубины.
            float near=Mathf.Max(.05f,(_aim!=null?_aimDistance:_cameraDistance)*.025f);
            if(!Mathf.IsEqualApprox(_camera.Near,near))_camera.Near=near;
        }
        if(_aim is {} point)
        {
            _camera.Position=point+new Vector3(_aimDistance*.45f,_aimDistance,_aimDistance*.72f);
            _camera.LookAt(point+Vector3.Up*.35f,Vector3.Up);
            return;
        }
        if (!_follow) return;
        var human = _actors.Values.FirstOrDefault(m => m.Human);
        if (human is null) return;
        if(_locator==null)
        {
            _locator=new Label3D{Name="PlayerLocator",Text="▼",NoDepthTest=true,FontSize=30,OutlineSize=9,
                Modulate=new("ffcf55"),OutlineModulate=new("3b3830"),Billboard=BaseMaterial3D.BillboardModeEnum.Enabled};
            AddChild(_locator);
        }
        _locator.PixelSize=.00069f*_cameraDistance;
        _locator.Position=FocusPoint()+Vector3.Up*(_riddenVehicle!=0?1.00f:.88f);
        _camera.Rotation = new Vector3(Mathf.DegToRad(-55), CameraYaw, 0);
        float overview=Mathf.Clamp((_cameraDistance-_mapSpan*.45f)/Mathf.Max(1,_mapSpan*.85f),0,1);
        var center=FocusPoint().Lerp(_mapCenter,overview);
        var rest=center + new Vector3(0, _cameraDistance, _cameraDistance*.7f).Rotated(Vector3.Up,CameraYaw);
        _camera.Position = rest;
        if(_frameInset<=.001f)return;
        var viewport=_camera.GetViewport();if(viewport is null)return;
        float width=viewport.GetVisibleRect().Size.X;
        var subject=FocusPoint()+Vector3.Up*.5f;
        if(width<2||_camera.IsPositionBehind(subject))return;
        // Сдвиг той же камеры: персонаж или управляемая машина оказывается в центре свободной правой области.
        float desired=width*(.5f+_frameInset*.5f);
        var screen=_camera.UnprojectPosition(subject);
        float depth=-_camera.ToLocal(subject).Z;
        var projected=_camera.ProjectPosition(new(desired,screen.Y),depth);
        _camera.Position=rest+subject-projected;
    }

    public void Pick(Vector2 viewportPosition)
    {
        var origin = _camera.ProjectRayOrigin(viewportPosition);
        var direction = _camera.ProjectRayNormal(viewportPosition);
        if (Mathf.Abs(direction.Y) < 0.0001f) return;
        float distance = -origin.Y / direction.Y;
        if (distance < 0) return;
        var hit = origin + direction * distance;
        CellChosen?.Invoke(Mathf.RoundToInt(hit.X), Mathf.RoundToInt(hit.Z));
    }

    private void AddStatic(Node3D node)
    { AddChild(node); _staticNodes.Add(node); }

    // Для декоративного слоя важны только место и тип ресурса. При переходе между
    // стадиями заменяем ровно одну делянку, не пересоздавая город и поверхность.
    private readonly Dictionary<(int X,int Z,string Item),(int State, Node3D Model)> _resources = [];
    private void ShowResources(PresentationFrame frame, WorldNature nature)
    {
        foreach(var marker in frame.Markers)
        {
            if(marker.Kind is not ("resource" or "resource-depleted")) continue;
            var key=(marker.X,marker.Z,marker.Label);
            int state=nature.State(marker);
            if(_resources.TryGetValue(key,out var old))
            {
                if(old.State==state) continue;
                RemoveChild(old.Model);
                old.Model.QueueFree();
            }
            var model=nature.Resource(marker);
            model.Position=new(marker.X,-.055f,marker.Z);
            AddChild(model);
            _resources[key]=(state,model);
        }
    }

    private void RebuildStatic(PresentationFrame frame)
    {
        StaticBuildCount++;
        foreach(var patch in _resources.Values) { RemoveChild(patch.Model);patch.Model.QueueFree(); }
        _resources.Clear();
        foreach(var stock in _stocks.Values)stock.Node.QueueFree();_stocks.Clear();
        foreach (var node in _staticNodes) {RemoveChild(node);node.QueueFree();}
        _staticNodes.Clear();
        _parked.Clear();
        Node3D ground;
        if (WorldSkins.Look is {} look) ground=look.Ground(frame);
        else { ground=new Node3D(); BuildOriginalGround(frame,ground); }
        if(frame.Layout is {} city)
            foreach(var site in city.CivicObjects)AddStatic(WorldSkins.Civic(site));
        if (frame.Layout?.SourceId == PlayMaps.LongTractScenarioId && WorldSkins.Nature == null)
            WorldArt.TractFields(ground, WorldSkins.Look is not null);
        if (frame.Layout?.SourceId == PlayMaps.LongTractV2ScenarioId && WorldSkins.Nature == null)
            WorldArt.TractMargins(ground,frame,WorldSkins.Look is not null);
        AddStatic(ground);
        _buildingStates.Clear();
        _driveWheels.Clear();
        var yardCells=frame.Markers.Where(m=>m.Kind=="warehouse").SelectMany(m=>m.Walls.Select(w=>new Simulation.Core.Cell(m.X+w.X,m.Z+w.Z))).ToHashSet();
        var civicBodies=frame.Layout?.CivicObjects.SelectMany(s=>s.Body).ToHashSet();
        foreach (var marker in frame.Markers)
        {
            if(marker.Kind=="ground")continue;
            if(WorldSkins.Nature!=null && marker.Kind is "resource" or "resource-depleted")continue;
            if(frame.Layout is not null && (marker.Kind.StartsWith("plot",StringComparison.Ordinal) || marker.Kind is "shop-plot" or "capital" or "civic" || marker.Kind=="blocked" && civicBodies!.Contains(new(marker.X,marker.Z))))continue;
            if(marker.Kind=="blocked" && yardCells.Contains(new(marker.X,marker.Z)))continue;
            Node3D? node = null;
            if (marker.Kind == "equipment") node = WorldSkins.Equipment(marker.Label,marker.Level);
            else if (marker.Kind == "truck-home") { node = WorldSkins.Truck(false); _parked[marker.EntityId] = node; }
            else if (marker.Kind is "resource" or "resource-depleted") node = WorldSkins.Resource(marker);
            else if(marker.Kind=="warehouse")node=WorldSkins.Look?.Warehouse(marker,null) ?? WorldModels.Warehouse(marker);
            else if (marker.Kind is "production" or "shop" or "capital") node = WorldSkins.Building(marker);
            else
            {
                var tile = new Node3D();
                Color color = marker.Kind switch
                {
                    "blocked" => new("596970"), "corridor" => new("78858a"), "shop-plot" => new("a294ba"),
                    "plot-own" => new("88b47a"), "plot-foreign" => new("be9285"), "plot-reserved" => new("dbbb70"),
                    _ => new("bfa17c")
                };
                WorldModels.Part(tile, new BoxMesh { Size = new Vector3(marker.Kind == "corridor" ? 1 : 0.91f, marker.Kind=="blocked"?0.8f:0.035f, marker.Kind == "corridor" ? 1 : 0.91f) }, color, new Vector3(0, 0.025f, 0));
                if (marker.Kind == "corridor")
                {
                    bool horizontal = frame.Markers.Any(m => m.Kind == "corridor" && m.Z == marker.Z && Math.Abs(m.X - marker.X) == 1);
                    for (int n = -1; n <= 1; n++)
                        WorldModels.Part(tile, new BoxMesh { Size = horizontal ? new Vector3(0.17f, 0.018f, 0.04f) : new Vector3(0.04f, 0.018f, 0.17f) },
                            new Color("e6ddba"), horizontal ? new Vector3(n * 0.29f, 0.055f, 0) : new Vector3(0, 0.055f, n * 0.29f));
                }
                if (marker.Kind.StartsWith("plot", System.StringComparison.Ordinal) || marker.Kind == "shop-plot")
                    foreach (float x in new[] { -0.39f, 0.39f }) foreach (float z in new[] { -0.39f, 0.39f })
                        WorldModels.Part(tile, new BoxMesh { Size = new Vector3(0.055f, 0.18f, 0.055f) }, new Color("e4d8b3"), new Vector3(x, 0.1f, z));
                node = tile;
            }
            if(node is not null&&marker.Kind is "production" or "warehouse" or "shop")
            {
                if(node.FindChild("DriveWheel",true,false) is Node3D drive)_driveWheels[marker.EntityId]=drive;
                var front=marker.FacingX!=0||marker.FacingZ!=0?new Vector3(marker.FacingX*.36f,.04f,marker.FacingZ*.36f):new Vector3(0,.04f,-.36f);
                WorldModels.Part(node,new BoxMesh{Size=marker.FacingX!=0 ? new(.12f,.015f,.38f) : new(.38f,.015f,.12f)},MapSymbols.ActorColor(marker.OwnerId,frame.Actors.Any(a=>a.Human&&a.Id==marker.OwnerId)),front);
                var gate=new Label3D{Text="▽ #"+marker.EntityId+" · "+marker.Level,FontSize=22,PixelSize=.0035f,Position=new(0,.46f,-.32f),Billboard=BaseMaterial3D.BillboardModeEnum.Enabled,OutlineSize=4,Modulate=new("fff7df")};node.AddChild(gate);
                var state=new Label3D{FontSize=18,PixelSize=.0035f,Position=new(0,1.25f,0),Billboard=BaseMaterial3D.BillboardModeEnum.Enabled,OutlineSize=3,Visible=false};node.AddChild(state);_buildingStates[marker.EntityId]=state;
            }
            if (node is not null) { node.Position = marker.Kind is "truck-home" or "equipment" ? new Vector3(marker.X + 0.28f, 0.08f, marker.Z + 0.42f) : new Vector3(marker.X, marker.Kind.StartsWith("resource",StringComparison.Ordinal) ? -0.055f : 0.045f, marker.Z); AddStatic(node); }
        }
    }

    private static void BuildOriginalGround(PresentationFrame frame,Node3D ground)
    {
        WorldModels.Part(ground, new BoxMesh { Size = new Vector3(frame.MapWidth + 1, 0.15f, frame.MapHeight + 1) },
            new Color("729365"), new Vector3(frame.MapWidth / 2f - 0.5f, -0.13f, frame.MapHeight / 2f - 0.5f));
        if(frame.Layout is null)for (int x = 0; x < frame.MapWidth; x++) for (int z = 0; z < frame.MapHeight; z++)
        {
            float shade = ((x * 17 + z * 31) % 9) * 0.005f;
            WorldModels.Part(ground, new BoxMesh { Size = new Vector3(0.98f, 0.035f, 0.98f) },
                new Color(0.48f + shade, 0.62f + shade, 0.39f + shade), new Vector3(x, -0.005f, z));
        }
        if(frame.Layout is {} layout)
        {
            if(layout.SourceId is PlayMaps.LongTractV3ScenarioId or PlayMaps.CompactValleyV2ScenarioId or PlayMaps.LongTractV2ScenarioId or PlayMaps.LongTractScenarioId or PlayMaps.CompactValleyScenarioId or PlayMaps.CompactValleyI6C2ScenarioId or PlayMaps.CompactValleyI6C8CScenarioId or PlayMaps.WoodlandScenarioId or PlayMaps.WoodlandI6C4ScenarioId or PlayMaps.WoodlandI6C8CScenarioId)
            {
                // Трава остаётся цельной. Границы участка и контур действия появляются отдельно, не как постоянная сетка.
                foreach(var lot in layout.IndustrialLots)
                {
                    bool wide=layout.SourceId is PlayMaps.LongTractV3ScenarioId or PlayMaps.CompactValleyV2ScenarioId or PlayMaps.LongTractV2ScenarioId or PlayMaps.LongTractScenarioId or PlayMaps.CompactValleyI6C8CScenarioId or PlayMaps.WoodlandI6C8CScenarioId;
                    float x=wide?(lot.Cells.Min(c=>c.X)+lot.Cells.Max(c=>c.X))/2f:lot.Cells.Min(c=>c.X)+.5f;
                    float z=wide?(lot.Cells.Min(c=>c.Z)+lot.Cells.Max(c=>c.Z))/2f:lot.Cells.Min(c=>c.Z)+1;
                    if(layout.SourceId==PlayMaps.CompactValleyScenarioId)WorldModels.Part(ground,new BoxMesh{Size=new(1.98f,.01f,2.98f)},new Color("5c5344"),new(x,.008f,z));
                    if(wide)WorldModels.Part(ground,new BoxMesh{Size=new(2.94f,.01f,1.94f)},new Color("5c5344"),new(x,.008f,z));
                    WorldModels.Part(ground,new BoxMesh{Size=wide?new Vector3(2.8f,.018f,1.82f):new(1.86f,.018f,2.86f)},new Color("a8a386"),new(x,.015f,z));
                }
                foreach(var stall in layout.MarketStalls)
                    WorldModels.Part(ground,new BoxMesh{Size=new(.82f,.018f,.82f)},new Color("b5a3b1"),new(stall.Cell.X,.015f,stall.Cell.Z));
            }
            if(frame.RoadCells.Length==0)foreach(var row in layout.InitialCityDirtCells.GroupBy(c=>c.Z))
            {
                var cells=row.OrderBy(c=>c.X).ToArray();int begin=0;
                for(int i=1;i<=cells.Length;i++)if(i==cells.Length || cells[i].X!=cells[i-1].X+1)
                {int length=cells[i-1].X-cells[begin].X+1;WorldModels.Part(ground,new BoxMesh{Size=new(length,.025f,.98f)},new Color("a39578"),new(cells[begin].X+(length-1)/2f,.003f,row.Key));begin=i;}
            }
        }
    }
}
