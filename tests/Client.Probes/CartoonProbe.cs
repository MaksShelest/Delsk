using Godot;
using Simulation.Core;
using Simulation.Hosting;
using System.Diagnostics;
using System.Text.Json;

public partial class CartoonProbe : Control
{
    string output="";
    PresentationStage stage=null!;
    Camera3D cam=null!;
    static string Text(string name)
    {
        using var s=typeof(Playfield).Assembly.GetManifestResourceStream("Play."+name+".json")!;
        return new System.IO.StreamReader(s).ReadToEnd();
    }
    static ScenarioDefinition Map(string map)
    {
        var profile=VNextProvincialSupportProfile.ForOrdinaryMap(EconomyProfile.Read(Text("i4-mobile-equipment")));
        var source=MapDesignReader.Read(System.Text.Encoding.UTF8.GetBytes(Text(map+"-i6c8c-design")),profile);
        var balance=VNextBalanceReader.Read(System.Text.Encoding.UTF8.GetBytes(Text("vnext-balance")));
        return OrdinaryNewGame.Resolve(source,profile,new(3,StartingIndustry:"woodworking"),vnextBalance:balance.Balance).Scenario;
    }
    static PresentationFrame District(PresentationFrame plain)
    {
        var markers=new List<PresentationMarker>();
        foreach(var (id,x) in new[]{("sawmill",3),("bakery",6),("dairy",9),("sugar-factory",12),("confectionery",15)})
            markers.Add(new("production",x,5,id,x,1){Level=x/3,FacingZ=1,Footprint=[new(-1,-1),new(0,-1),new(1,-1),new(-1,0),new(0,0),new(1,0)]});
        markers.Add(new("shop",10,8,"shop",22,2){FacingZ=-1});
        markers.Add(new("warehouse",13,8,"warehouse",31,1){Footprint=[new(0,0),new(1,0),new(0,1),new(1,1)],Walls=[new(1,1)],Warehouse=new(true,200,[new("wood",80),new("grain",120)])});
        foreach(string item in new[]{"wood","grain","beet","milk","stone","sand","iron_ore","copper_ore"})
        {
            int x=2+2*System.Array.IndexOf(new[]{"wood","grain","beet","milk","stone","sand","iron_ore","copper_ore"},item);
            for(int i=0;i<6;i++)markers.Add(new("resource",x+i%2,9+i/2,item,0,0){ResourceSparse=i%2==1,ResourceStock=i<2?100:i<4?30:0,ResourceCapacity=100});
        }
        var roads=new List<RoadCell>();
        for(int x=1;x<18;x++)roads.Add(new(new(x,6),x<9?1:x<14?2:3,[]));
        for(int z=2;z<9;z++)if(z!=6)roads.Add(new(new(1,z),1,[]));
        for(int z=7;z<9;z++)roads.Add(new(new(9,z),2,[]));
        return plain with {Markers=[..markers],RoadCells=[..roads],Actors=[new(1,true,7,7,false,500,500,0,1),new(2,false,8,7,false,500,500,-1,1)],Vehicles=[new(80,1,"trakt_d1",11,6,500,500,1,0,false)],Trips=[new(88,1,"grain","",5,6,true)]};
    }
    void NewStage()
    {
        // У разных миров на паузе может совпасть номер такта.
        stage?.Free();
        stage=new();
        AddChild(stage);
        cam=stage.GetChildren().OfType<Camera3D>().Single();
    }
    async Task Wait(int n=3){for(int i=0;i<n;i++)await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);}
    async Task Shot(string name)
    {
        await Wait();
        using var image=GetViewport().GetTexture().GetImage();
        if(image.SavePng(output+"/"+name+".png")!=Error.Ok)throw new Exception(name);
        GD.Print("SHOT ",name);
    }
    void View(Vector3 target,float height,float yaw,float tilt=.78f)
    {
        cam.Near=Mathf.Max(.05f,height*.025f);
        cam.Position=target+new Vector3(0,height,height*tilt).Rotated(Vector3.Up,Mathf.DegToRad(yaw));
        cam.LookAt(target);
    }
    static void Check(bool success,string detail)
    {
        if(!success)throw new InvalidOperationException(detail);
    }
    static double Count(Performance.Monitor m)=>Performance.GetMonitor(m);
    static string Stats()
    {
        using var process=System.Diagnostics.Process.GetCurrentProcess();
        return $"nodes={Count(Performance.Monitor.ObjectNodeCount)} resources={Count(Performance.Monitor.ObjectResourceCount)} calls={Count(Performance.Monitor.RenderTotalDrawCallsInFrame)} rssMiB={process.WorkingSet64/1048576.0:F1}";
    }
    async Task Measure(PresentationFrame district)
    {
        stage.Show(district,true,0,"Вы",false);
        View(new(7,0,6),5.4f,15);
        await Wait(12);
        var times=new List<double>();
        var timer=Stopwatch.StartNew();
        for(int i=0;i<48;i++)
        {
            await Wait(1);
            times.Add(timer.Elapsed.TotalMilliseconds);
            timer.Restart();
        }
        times.Sort();
        GD.Print($"BENCH mean={times.Average():F2} median={(times[23]+times[24])*.5:F2} p95={times[45]:F2} ",Stats());
    }
    async Task Film(PresentationFrame district)
    {
        stage.SetProcess(false);
        stage.Show(district,false,0,"Вы",true);
        stage.RestoreView(-.57f,2.1f);
        await Wait();
        for(int i=0;i<120;i++)
        {
            int dx=Math.Min(i,89)*37;
            var actor=district.Actors[0] with {X=7-dx/1000,OffsetX=500-dx%1000,FacingX=-1,FacingZ=0};
            stage.Show(district with {Tick=i+1,Actors=[actor,district.Actors[1]]},false,0,"Вы",true);
            stage.Orbit(Mathf.Tau/120);
            stage._Process(1/24d);
            await Wait(1);
            using var image=GetViewport().GetTexture().GetImage();
            Check(image.SavePng(output+"/"+i.ToString("000")+".png")==Error.Ok,"frame");
        }
        GD.Print("FILM 120");
    }
    async Task Gallery(PresentationFrame plain)
    {
        var markers=new List<PresentationMarker>();
        string[] types=["woodworking","metallurgy","materials","food","dairy","machinery"];
        for(int i=0;i<6;i++)
        {
            for(int j=0;j<5;j++)
            {
                Cell[] cells=[new(0,0),new(1,0),new(0,-1),new(1,-1),new(0,-2),new(1,-2)];
                markers.Add(new("production",3+3*i,4+4*j,types[i],100+i+6*j,1)
                    {Level=j+1,FacingZ=1,Footprint=cells.Take(j==0?1:j+2).ToArray()});
            }
        }
        var vehicles=new List<PresentationVehicle>();
        foreach(string name in new[]{"sputnik20","muravey70","eger70","vector200","trakt_d1","wood","milk","grain","stone"})
            vehicles.Add(new(100+vehicles.Count,1,name,4+vehicles.Count,6,500,500,0,-1,false,vehicles.Count>=5?name:null,2));
        var actors=Enumerable.Range(1,10).Select(i=>new PresentationActor(i,i==1,3+i,7,false,500,500,0,1)).ToArray();
        var production=plain with {Tick=5,Actors=actors,Markers=[..markers],Vehicles=[..vehicles],RoadCells=[],Trips=[]};
        stage.Show(production,true,0,"Вы",false);
        View(new(11,0,11),23.5f,0,.38f);await Shot("industries");
        View(new(8,0,6),4.3f,0,1.52f);await Shot("fleet");
        stage.Show(production with {Markers=[],Vehicles=[]},true,0,"Вы",false);
        View(new(8.5f,.14f,7),1.68f,0,4.14f);await Shot("people");
        stage.Show(production,true,0,"Вы",false);
        foreach(int yaw in new[]{0,90,180,270})
        {
            View(new(9.5f,.2f,15),3.7f,yaw,1.1f);
            await Shot("side"+yaw);
        }
        var sample=District(plain);
        var road=sample with {Markers=[],Vehicles=[],Trips=[],Actors=[],
            RoadCells=[new(new(7,6),1,[]),new(new(8,6),1,[]),new(new(9,6),1,[]),new(new(10,6),2,[]),
                new(new(11,6),2,[]),new(new(12,6),3,[]),new(new(13,6),3,[]),new(new(13,5),3,[]),
                new(new(13,4),3,[]),new(new(8,5),1,[]),new(new(8,7),1,[]),new(new(8,8),1,[]),new(new(7,8),1,[])],
            Bypasses=[new(7,new(10,6),[new(9,6),new(9,7),new(10,7),new(11,7),new(11,6)],false,[])]};
        stage.Show(road,true,0,"Вы",false);
        View(new(10,0,6),4.3f,-9);await Shot("roads");
        var stores=new List<PresentationMarker>();
        foreach(int n in new[]{1,2,3})
        {
            Cell[] cells=Enumerable.Range(0,n*n).Select(i=>new Cell(i%n,i/n)).ToArray();
            stores.Add(new("warehouse",5+(n-1)*3,5,"warehouse",n,1)
                {Level=n,Footprint=cells,Walls=cells.Skip(1).ToArray(),Warehouse=new(true,400,[new("wood",120),new("milk",130),new("grain",130)])});
        }
        stage.Show(road with {RoadCells=[],Bypasses=[],Markers=[..stores]},true,0,"Вы",false);
        View(new(9,0,6),4.6f,12,1.26f);await Shot("yards");
        sample=sample with {Markers=sample.Markers.Select(m=>m.Kind=="resource"?m with {Z=m.Z+2}:m).ToArray()};
        stage.Show(sample,true,0,"Вы",false);
        View(new(12,0,9),5.2f,2);await Shot("stock");
        View(new(11,0,12),11f,0,.66f);await Shot("resources");
        NewStage();
        var wood=Map("woodland-region");
        var frame=Presentation.Read(wood,new GameSession(new(wood)).Engine,1);
        stage.Show(frame,true,0,"Вы",true);await Shot("woodland");
        stage.Show(frame,true,0,"Вы",false);
        View(new(frame.MapWidth/2,0,frame.MapHeight/2),frame.MapHeight*.86f,0);await Shot("woodland-map");
    }

    async Task Verify(ScenarioDefinition map,PresentationFrame district)
    {
        var run=new GameSession(new(map));
        var id=new ParticipantId(1);
        run.SetTravelHeading(id,-1,0);
        run.AdvanceTravelQuantum();
        run.SetTravelHeading(id,0,0);
        run.Send(id,new(ActionKind.MoveTo,Target:new(25,3)));
        run.Step();
        Check(run.Engine.Observe(id).Participant.Busy,"active route");
        run.SetPaused(true);
        var hash=run.Engine.ComputeStateHash();
        var tape=run.CommandTape;
        var moving=Presentation.Read(map,run.Engine,1);
        stage.Show(moving,true,0,"Вы",true);
        string[] styles=WorldSkins.HasCartoon2?["",AppearancePreferences.Refresh,AppearancePreferences.Cartoon2]:
            ["",AppearancePreferences.Refresh];
        foreach(string pack in styles)
        {
            WorldSkins.Configure(new(){VisualPackId=pack});
            stage.Show(moving,true,0,"Вы",true);
            stage.Orbit(.55f);stage.ZoomView(.97f);
            Check(run.Engine.ComputeStateHash()==hash && run.Paused && run.CommandTape.Length==tape.Length,"pause");
            var replay=GameSession.Replay(map,tape,run.Engine.Tick);
            GD.Print("REPLAY ",pack," commands=",tape.Length," ",replay.Engine.ComputeStateHash());
            Check(hash==replay.Engine.ComputeStateHash(),"journal");
        }
        var app=new Playfield();
        foreach(string key in WorldSkins.Look!.PreviewKeys)
        {
            var model=WorldSkins.Preview(key);
            Check(WorldProportions.Bounds(model).Size.LengthSquared()>.025f,key);
            model.Free();
        }
        var stick=new TravelStick();
        Check(stick.Sample(540,0)==default && stick.Sample(560,0).X==1 && stick.Sample(360,0).X==1 && stick.Sample(340,0)==default,"stick");
        stage.SetProcess(false);
        (int X,int Z) selected=default;
        stage.CellChosen+=(x,z)=>selected=(x,z);
        foreach(bool ride in new[]{false,true,false})
        {
            var frame=district with {Actors=[district.Actors[0] with {VehicleId=ride?80:0},district.Actors[1]]};
            stage.Show(frame,true,0,"Вы",true);
            Check(stage.GetNode<Node3D>("Actor_1").Visible!=ride,"boarding");
            foreach(int degrees in new[]{0,90,180,270,37})
            {
                stage.RestoreView(Mathf.DegToRad(degrees),3.6f);
                stage.SetSidePanelInset(.4f);
                for(int n=0;n<6;n++)stage._Process(.05);
                var focus=stage.FocusScreenPosition()!.Value;
                Check(Math.Abs(focus.X-896)<6,"inset "+focus);
                var world=ride?new Vector3(11,0,6):new Vector3(7,0,7);
                stage.Pick(cam.UnprojectPosition(world));
                Check(selected==((int)world.X,(int)world.Z),"pick "+selected);
                foreach(var movement in new TravelHeading[]{new(0,-1),new(1,0),new(0,1),new(-1,0),new(1,-1),new(-1,-1),new(-1,1),new(1,1)})
                {
                    var forward=app.WorldHeading(movement,stage.CameraYaw);
                    var projected=cam.UnprojectPosition(world+new Vector3(forward.X,0,forward.Z))-cam.UnprojectPosition(world);
                    Check(projected.Normalized().Dot(new Vector2(movement.X,movement.Z).Normalized())>.80f,"sector "+degrees+" "+movement);
                    Check(forward==app.WorldHeading(stick.Sample(movement.X*700,movement.Z*700),stage.CameraYaw),"stick sector");
                }
                var rotation=cam.Transform;
                stage.AimAt(world+Vector3.Left);
                stage._Process(.05);
                stage.Orbit(.5f);stage.ZoomView(.5f);stage.ClearAim();
                Check(cam.Transform.IsEqualApprox(rotation),"restore aim");
            }
        }
        app.WorldHeading(default,0);
        Check(app.WorldHeading(new(0,-1),Mathf.DegToRad(22))==new TravelHeading(0,-1) &&
            app.WorldHeading(new(0,-1),Mathf.DegToRad(24))==new TravelHeading(0,-1) &&
            app.WorldHeading(new(0,-1),Mathf.DegToRad(26))==new TravelHeading(-1,-1),"edge");
        app.Free();
        stage.SetSidePanelInset(0);
        int[] nodes=new int[styles.Length];
        for(int i=0;i<36;i++)
        {
            int index=i%styles.Length;
            string pack=styles[index];
            WorldSkins.Configure(new(){VisualPackId=pack});
            stage.Show(district,true,0,"Вы",false);
            int builds=stage.StaticBuildCount;
            stage.Show(district,true,0,"Вы",false);
            Check(stage.StaticBuildCount==builds,"static cache");
            View(new(7,0,6),5.4f,15);
            await Wait(3);
            int count=(int)Count(Performance.Monitor.ObjectNodeCount);
            if(i<styles.Length)nodes[i]=count;
            GD.Print("SWITCH ",i," ",Stats());
            Check(count==nodes[index],"node growth");
            var skin=stage.GetNode<Node3D>("Actor_1/Appearance").GetMeta("skin_set").AsString();
            Check(skin==(index==0?AppearancePreferences.Cozy:pack),"person cache");
            Check((stage.FindChild("Meadow",true,false)!=null)==(index!=0),"ground cache");
            Check((stage.FindChild("Meadows",true,false)!=null)==(pack==AppearancePreferences.Cartoon2),"meadow cache");
            Check((stage.FindChild("DriveWheel",true,false)!=null)==(index!=0),"building cache");
            Check((stage.FindChild("Stock",true,false)!=null)==(index!=0),"stock cache");
        }
        GD.Print("VERIFY OK");
    }
    const System.Reflection.BindingFlags FieldFlags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
    static T Field<T>(Playfield app,string name)=>(T)typeof(Playfield).GetField(name,FieldFlags)!.GetValue(app)!;
    static void Invoke(Playfield app,string name,params object[] args)=>typeof(Playfield).GetMethod(name,FieldFlags)!.Invoke(app,args);

    async Task UserInterface(bool missing, bool restart)
    {
        string path=ProjectSettings.GlobalizePath("user://appearance.json");
        Check(OS.GetEnvironment("DELSK_VIS_PROBE_DATA")==System.IO.Path.GetDirectoryName(path),"use isolated user data");
        const string old="""{"WorldSet":"classic","PeopleSet":"cozy","ActorSkins":{"1":4},"ModelSets":{"shop":"cozy","truck":"classic"}}""";
        var personal=JsonSerializer.Deserialize<AppearancePreferences>(old)!;
        if(!restart)System.IO.File.WriteAllText(path,missing?JsonSerializer.Serialize(personal with {VisualPackId=AppearancePreferences.Refresh}):old);
        var app=GD.Load<PackedScene>("res://Playfield.tscn").Instantiate<Playfield>();
        AddChild(app);
        await Wait(5);
        app.SetProcess(false);
        var saved=Field<SavedWorldStore>(app,"_worlds");
        Check(WorldSkins.Look==null && WorldSkins.Preferences.ForActor(1)==4 &&
            WorldSkins.Preferences.ForModel("shop")=="cozy" && WorldSkins.Preferences.WorldSet=="classic","startup preferences");
        if(restart)
        {
            Invoke(app,"OpenSavedWorld",saved.LastActive()!,false);
            await Wait(6);
            stage=Field<PresentationStage>(app,"_stage");
            Check(Mathf.Abs(stage.CameraYaw-.73f)<.001f && Mathf.Abs(stage.CameraZoom-2.7f)<.001f,"resume camera");
            GD.Print("RESTART OK");
            return;
        }
        var setup=Field<MapSelectionScreen>(app,"_mapSelection");
        GetWindow().Size=new(800,360);GetWindow().ContentScaleSize=new(800,360);
        setup.OpenSetup();await Shot("setup");
        var start=(Button)app.FindChild("StartGame",true,false);
        Check(start.IsVisibleInTree() && start.GetGlobalRect().End.Y<=360,"short setup");
        GetWindow().Size=new(1280,720);GetWindow().ContentScaleSize=new(1280,720);
        var game=new GameSession(new(Map("compact-valley")));
        var world=saved.Create(game);
        Invoke(app,"OpenSavedWorld",world,false);
        await Wait(7);
        stage=Field<PresentationStage>(app,"_stage");
        Check(stage.CameraYaw==0 && stage.CameraZoom==4.2f,"new world");
        var session=Field<GameSession>(app,"_session");
        Field<Control>(app,"_provincial")?.Hide();
        session.SetPaused(true);
        Invoke(app,"Refresh");
        await Wait();
        string hash=session.Engine.ComputeStateHash();
        var stick=Field<VirtualJoystick>(app,"_stick");
        stick.Show();
        var point=new Vector2(868,353);
        int picks=0;
        stage.CellChosen+=(x,z)=>picks++;
        void Send(InputEvent input)=>GetViewport().PushInput(input,true);
        void Touch(int index,Vector2 at,bool down)=>Send(new InputEventScreenTouch{Index=index,Position=at,Pressed=down});
        void Drag(int index,Vector2 at)=>Send(new InputEventScreenDrag{Index=index,Position=at});
        void Right(Vector2 at,bool down)=>Send(new InputEventMouseButton{Position=at,GlobalPosition=at,ButtonIndex=MouseButton.Right,Pressed=down});
        void Motion(Vector2 at)=>Send(new InputEventMouseMotion{Position=at,GlobalPosition=at,Relative=new(90,0),ButtonMask=MouseButtonMask.Right});
        var mark=stick.GetGlobalRect().GetCenter()+new Vector2(47,0);
        Touch(0,mark,true);
        Check(stick.Held && stick.Heading.X==1,"joystick");
        Touch(1,point,true);
        Drag(1,point+new Vector2(80,0));
        Touch(1,point+new Vector2(80,0),false);
        Check(stick.Held && stage.CameraYaw!=0 && picks==0,"walk + drag");
        Touch(0,mark,false);
        Check(!stick.Held,"stick release");
        float zoom=stage.CameraZoom;
        Touch(1,point,true);
        Touch(2,point+new Vector2(100,0),true);
        Drag(2,point+new Vector2(156,0));
        Touch(2,point,false);Touch(1,point,false);
        Check(zoom>stage.CameraZoom && picks==0,"pinch");
        Touch(1,point,true);Touch(1,point,false);
        Send(new InputEventMouseButton{Device=-1,Position=point,GlobalPosition=point,ButtonIndex=MouseButton.Left,Pressed=true});
        Send(new InputEventMouseButton{Device=-1,Position=point,GlobalPosition=point,ButtonIndex=MouseButton.Left,Pressed=false});
        Check(picks==1,"tap + emulated mouse "+picks);
        float angle=stage.CameraYaw;
        Touch(3,new(1000,15),true);Drag(3,point);Touch(3,point,false);
        Check(stage.CameraYaw==angle,"GUI start");
        Right(point,true);Motion(point);Right(new(-50,-50),false);
        Check(stage.CameraYaw!=angle,"right drag");
        angle=stage.CameraYaw;Motion(point);
        Check(stage.CameraYaw==angle,"outside release");
        Right(point,true);
        app._Notification((int)NotificationApplicationFocusOut);
        app._Notification((int)NotificationApplicationFocusIn);
        Motion(point);Right(point,false);
        Check(stage.CameraYaw==angle,"focus");
        Check(session.Engine.ComputeStateHash()==hash,"camera changed simulation");
        Invoke(app,"ResetCamera");
        Check(stage.CameraYaw==0 && stage.CameraZoom==4.2f,"reset");
        GD.Print("GESTURES OK");
        if(missing)
        {
            Check(!WorldSkins.HasRefresh && WorldSkins.Look==null,"absent");
            await Shot("fallback");GD.Print("FALLBACK OK");return;
        }
        session.SetPaused(true);
        Invoke(app,"Refresh");
        string paused=session.Engine.ComputeStateHash();
        Right(point,true);
        Invoke(app,"OpenAppearanceSettings");
        await Wait();
        app._Input(new InputEventMouseMotion{Position=point,Relative=new(100,0),ButtonMask=MouseButtonMask.Right});
        Check(!Field<bool>(app,"_rightDrag") && stage.CameraYaw==0,"modal did not cancel drag");
        Right(point,false);
        var dialog=Field<AcceptDialog>(app,"_appearanceDialog");
        var selector=(OptionButton)dialog.FindChild("VisualPack",true,false);
        selector.EmitSignal(OptionButton.SignalName.ItemSelected,1L);
        Check(WorldSkins.Look!=null && WorldSkins.Preferences.ForActor(1)==4,"live refresh");
        await Shot("settings");
        dialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Wait();
        Check(session.Engine.ComputeStateHash()==paused,"visual change affected Core");
        stage.Orbit(.43f);
        await Shot("wide");
        GetWindow().Size=new(800,360);GetWindow().ContentScaleSize=new(800,360);
        await Wait(5);
        session.SetPaused(false);
        session.Send(new(1),new(ActionKind.AcceptProvincialSupport));
        session.Step();
        Invoke(app,"Refresh");
        await Wait(5);
        await Shot("goal");
        var goal=Field<Control>(app,"_goalBar");
        GD.Print("GOAL ",goal.Visible," ",goal.GetGlobalRect()," stick ",stick.GetGlobalRect()," ",Field<Label>(app,"_goalTitle").Text);
        Check(goal.IsVisibleInTree() && goal.Size.Y<=72 && !goal.GetGlobalRect().Intersects(stick.GetGlobalRect()),"goal");

        var marker=Presentation.Read(session.Engine.Configuration(),session.Engine,1).Markers.First(m=>m.Kind=="plot-free");
        Invoke(app,"OnCell",marker.X,marker.Z);
        await Shot("short");
        var card=Field<Control>(app,"_selectionCard");
        Check(card.Visible && !stick.GetGlobalRect().Intersects(card.GetGlobalRect()),"selection card overlaps joystick");
        Check(!goal.GetGlobalRect().Intersects(card.GetGlobalRect()),"selection overlaps goal");
        foreach(var size in new Vector2I[]{new(640,360),new(960,440),new(360,640),new(800,360)})
        {
            GetWindow().Size=size; GetWindow().ContentScaleSize=size;
            await Wait(5);
            Invoke(app,"OnCell",marker.X,marker.Z);
            await Wait(3);
            if(size.X==360 || size.X==640)await Shot("hud-"+size.X);
            var action=Field<Button>(app,"_openPlot");
            Check(action.IsVisibleInTree() && card.GetGlobalRect().Grow(1).Encloses(action.GetGlobalRect()),"clipped plot action "+size);
            GD.Print("HUD ",size," ",goal.GetGlobalRect()," ",card.GetGlobalRect()," ",stick.GetGlobalRect());
            Check(goal.IsVisibleInTree() && goal.Size.Y<=72 && card.IsVisibleInTree() &&
                !goal.GetGlobalRect().Intersects(card.GetGlobalRect()) &&
                !stick.GetGlobalRect().Intersects(card.GetGlobalRect()) &&
                !stick.GetGlobalRect().Intersects(goal.GetGlobalRect()),"HUD "+size);
        }
        Invoke(app,"OpenAppearanceSettings");
        await Wait();
        dialog=Field<AcceptDialog>(app,"_appearanceDialog");
        ((OptionButton)dialog.FindChild("VisualPack",true,false)).EmitSignal(OptionButton.SignalName.ItemSelected,0L);
        dialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Wait();
        var restored=JsonSerializer.Deserialize<AppearancePreferences>(System.IO.File.ReadAllText(path))!;
        Check(JsonSerializer.Serialize(restored)==JsonSerializer.Serialize(personal),"old preferences lost");
        Invoke(app,"RotateCamera",55f);
        stage.RestoreView(.73f,2.7f);
        Invoke(app,"SaveCamera");
        GD.Print("UI OK");
    }
    public override async void _Ready()
    {
        try
        {
            var args=OS.GetCmdlineUserArgs();output=args[System.Array.IndexOf(args,"--output")+1];
            GetWindow().Size=new(1280,720);GetWindow().ContentScaleSize=new(1280,720);
            if(args.Contains("--study")||args.Contains("--studio")){await Study(args);return;}
            if(args.Contains("--ui"))
            {
                await UserInterface(args.Contains("--missing"),args.Contains("--restart"));
                GetTree().Quit();
                return;
            }
            WorldSkins.Configure(new(){VisualPackId=args.Contains("--refresh")?AppearancePreferences.Refresh:""});GD.Print("PACK ",WorldSkins.Preferences.VisualPackId);
            NewStage();
            var map=Map("compact-valley");var game=new GameSession(new(map));
            var plain=Presentation.Read(map,game.Engine,1);
            GD.Print("MAP ",plain.MapWidth,"x",plain.MapHeight," ",string.Join(" ",plain.Layout!.CivicObjects.Select(c=>c.Kind+":"+c.Entry))," ",plain.Actors[0]);
            var district=District(plain);
            if(args.Contains("--bench")){await Measure(district);GetTree().Quit();return;}
            if(args.Contains("--verify")){await Verify(map,district);GetTree().Quit();return;}
            if(args.Contains("--film")){await Film(district);GetTree().Quit();return;}
            if(args.Contains("--gallery")){await Gallery(plain);GetTree().Quit();return;}
            stage.Show(district,true,0,"Вы",false);
            View(new(7,0,6),5.4f,15);await Shot("district");
            View(new(3,0,6),4,-18,1.15f);await Shot("mill");
            View(new(7,.12f,7),1.6f,19,1.4f);await Shot("close");
            View(new(6,0,9),4.6f,-14);await Shot("nature");
            NewStage();
            var site=plain.Layout.CivicObjects.First(c=>c.Kind=="town_hall");
            stage.Show(plain,true,0,"Вы",false);
            View(new(site.Entry.X,0,site.Entry.Z),5,27);await Shot("hall");
            View(new(plain.MapWidth/2,0,plain.MapHeight/2),plain.MapHeight*.85f,0);await Shot("map");
            stage.Show(plain,true,0,"Вы",true);await Shot("start");
            GetTree().Quit();
        }
        catch(Exception ex){GD.PrintErr(ex);GetTree().Quit(1);}
    }
}
