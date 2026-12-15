using Godot;
using Simulation.Core;
using Simulation.Hosting;
using System.Diagnostics;
using System.Text.Json;

public partial class CartoonProbe
{
    // Только для изолированной копии в check_cartoon_orbit.py. Снимаем те же объекты,
    // которыми пользуется игра, в том числе с разной плотностью на соседних клетках.
    private sealed record Exhibit(string Id,PresentationFrame Frame,Vector3 Target,
        float Height,float Yaw=0,float Tilt=.7f);

    private static PresentationMarker Patch(string item,int x,int z,long stock=100,bool sparse=false) =>
        new(stock==0?"resource-depleted":"resource",x,z,item,0,0)
        { ResourceStock=stock,ResourceCapacity=100,ResourceSparse=sparse };

    private static IEnumerable<Exhibit> Exhibits()
    {
        PresentationFrame plot=new(1,17,13,[],[],[]);
        string[] items=["milk","grain","beet","wood","stone","iron_ore","copper_ore","sand"];
        foreach(string item in items)
        {
            var frame=plot with {Markers=[Patch(item,8,6)]};
            yield return item switch
            {
                "milk"=>new(item,frame,new(8,.146f,6),.32f,24,2.13f),
                "wood"=>new(item,frame,new(8,.49f,6),1.091f,21,1.3f),
                "grain" or "beet"=>new(item,frame,new(8,.125f,6),.46f,21,1.52f),
                "sand"=>new(item,frame,new(8,.117f,6),1.032f,21,1.1f),
                _=>new(item,frame,new(8,.162f,6),.949f,21,1.1f)
            };
            var batch=Enumerable.Range(0,8).Select(i=>Patch(item,7+i%4,5+i/4,100,i==3)).ToArray();
            yield return new(item+"-group",plot with {Markers=batch},new(8.5f,.14f,5.5f),2.52f,-16,1.09f);
        }
        yield return new("rye",plot with {Markers=[Patch("grain",8,5)]},new(8,.142f,5),.484f,21,1.52f);
        foreach(var (id,x) in new[]{("standing",7),("grazing",6),("turning",8)})
        {
            var animal=plot with {Markers=[Patch("milk",x,4,100,true)]};
            yield return new(id,animal,new(x-.073f,.161f,4.04f),.268f,21,2.13f);
        }
        foreach(bool fields in new[]{true,false})
        {
            var samples=items.Skip(fields?0:4).Take(4).SelectMany((item,z)=>
                new[]{100,100,45,19,0}.Select((stock,x)=>Patch(item,6+x,4+z,stock,x==1))).ToArray();
            yield return new(fields?"crops":"quarry",plot with {Markers=samples},new(8,0,5.45f),4.8f,-4,.64f);
        }
        var walker=new PresentationActor(1,true,8,6,false,500,500,0,1);
        yield return new("cart",plot with {Actors=[walker with {Handcart=new(new(1),new(8,6),true)}]},
            new(8,.224f,5.87f),.31f,-65,2.05f);
        var traffic=plot with
        {
            Actors=[walker with {OffsetX=740}],
            Vehicles=[new(7,1,"vector200",9,6,460,500,0,1,false)],
            RoadCells=[..Enumerable.Range(4,5).Select(z=>new RoadCell(new(9,z),1,[]))]
        };
        yield return new("driver",traffic,new(8.84f,.22f,6),.53f,28,2.23f);
        string[] machines=["sputnik20","muravey70","eger70","vector200","trakt_d1","wood","milk","grain","stone"];
        yield return new("transport",plot with
        {
            Vehicles=[..machines.Select((name,i)=>new PresentationVehicle(i+10,1,name,4+i,6,500,500,0,1,false,i>=5?name:null,2))],
            Actors=[..Enumerable.Range(1,10).Select(i=>walker with {Id=i,Human=i==1,X=2+i,Z=7})]
        },new(7.5f,.3f,6.6f),2.9f,-3,2.1f);
        yield return new("people",plot with {Actors=[..Enumerable.Range(1,10).Select(i=>
            walker with {Id=i,Human=i==1,X=6+(i-1)%5,Z=5+(i-1)/5})]},new(8,.274f,5.51f),1.951f,8,1.86f);
        yield return new("equipment",plot with {Vehicles=[..machines.Skip(5).Select((name,i)=>
            new PresentationVehicle(i+10,1,$"extractor_extract_{name}_2",6+i,6,500,500,0,1,true,name,2))]},
            new(7.5f,.18f,6),1.93f,19,1.5f);
        var sample=District(plot with {MapWidth=19});
        var district=sample with
        {
            Markers=[..sample.Markers.Where(m=>!m.Kind.StartsWith("resource",StringComparison.Ordinal)
                || m.Z>9 || m.X<13 || m.X>14)]
        };
        yield return new("workshops",district,new(8,.37f,5.14f),5.41f,17,.92f);
        yield return new("warehouses",district,new(12,.17f,8.35f),2.77f,-14,1.1f);
        yield return new("fields",district,new(5,.13f,9.95f),4.2f,-11);
        yield return new("roads",district,new(11,.06f,6),3.7f,-32);
        yield return new("verge",plot,new(2.4f,.12f,.17f),2.35f,19,1.21f);
    }

    private Exhibit[] _exhibits=[];
    private int _selected,_condition;
    private float _height,_angle,_slope;
    private bool _neutral,_interactive;

    private PanelContainer _toolbar=null!;
    private OptionButton _menu=null!;
    private Button _first=null!,_second=null!,_light=null!,_stock=null!;
    private static string Title(string id)
    {
        if(id.EndsWith("-group",StringComparison.Ordinal))return Title(id[..^6])+" · группа";
        return id switch
        {
            "milk"=>"Пастбище","wood"=>"Лес","grain"=>"Зерно","beet"=>"Свёкла","rye"=>"Ржаной колос",
            "stone"=>"Камень","iron_ore"=>"Железо","copper_ore"=>"Медь","sand"=>"Песок",
            "standing"=>"Корова стоит","grazing"=>"Корова пасётся","turning"=>"Поворот головы",
            "crops"=>"Растения и животные","quarry"=>"Запасы породы","cart"=>"Тележка",
            "driver"=>"Грузовик и водитель","transport"=>"Парк машин","people"=>"Персонажи",
            "equipment"=>"Добывающая техника","workshops"=>"Цеха","warehouses"=>"Склад и лавка",
            "fields"=>"Поля","roads"=>"Дороги","verge"=>"Опушка","center"=>"Город",
            "market"=>"Ратуша","transition"=>"Переход к городу","farms"=>"Западные земли",
            "village"=>"Производственная зона","valley"=>"Обочина","mine"=>"Рудник",
            "hay"=>"Сенокос","map"=>"Длинный тракт","old-map"=>"Первый тракт",_=>id
        };
    }

    private void Studio()
    {
        _interactive=true;
        MouseFilter=MouseFilterEnum.Ignore;
        var line=new HBoxContainer();
        _toolbar=TabletDesign.Wrap(line);
        _toolbar.Theme=TabletDesign.Theme;
        AddChild(_toolbar);
        _toolbar.SetAnchorsAndOffsetsPreset(LayoutPreset.TopWide);
        Button Command(string text,Key code,bool toggle=false)
        {
            var button=new Button{Text=text,ToggleMode=toggle,FocusMode=FocusModeEnum.None};
            button.Pressed+=()=>ApplyKey(code);
            line.AddChild(button);
            return button;
        }
        Command("←",Key.Left);
        _menu=new OptionButton{FocusMode=FocusModeEnum.None,SizeFlagsHorizontal=SizeFlags.ExpandFill};
        using var arrow=GD.Load<Texture2D>("res://tablets_v1/assets/icons/down.svg").GetImage();
        arrow.Resize(18,18,Image.Interpolation.Lanczos);
        _menu.AddThemeIconOverride("arrow",ImageTexture.CreateFromImage(arrow));
        foreach(var item in _exhibits)_menu.AddItem(Title(item.Id));
        _menu.ItemSelected+=index=>{_selected=(int)index;Display(true);};
        line.AddChild(_menu);
        Command("→",Key.Right);
        _first=Command("1.0",Key.Key1,true);
        _second=Command("2.0",Key.Key2,true);
        _stock=Command("",Key.R);
        _light=Command("",Key.L);
        Command("Масштаб игры",Key.Home);
        Command("Сброс",Key.Space);
        Command("Снимок",Key.F12);
        line.AddChild(new Label{Text="ПКМ · поворот   Колесо · зум"});
        Display(true);
    }

    private void Display(bool reset)
    {
        var entry=_exhibits[_selected];
        if(reset)
        {
            (_height,_angle,_slope)=(entry.Height,entry.Yaw,entry.Tilt);
            _condition=0;
        }
        NewStage();
        var frame=entry.Frame;
        if(_condition!=0)
            frame=frame with {Markers=frame.Markers.Select(m=>m.Kind.StartsWith("resource",StringComparison.Ordinal)
                ? Patch(m.Label,m.X,m.Z,_condition switch {1=>100,2=>100,3=>45,4=>19,_=>0},_condition==2) : m).ToArray()};
        stage.Show(frame,true,0,"Вы",false);
        if(_neutral)
        {
            var sky=stage.GetChildren().OfType<WorldEnvironment>().Single().Environment;
            sky.BackgroundColor=new("c8c8c8");
            sky.AmbientLightColor=Colors.White;
            foreach(var light in stage.GetChildren().OfType<DirectionalLight3D>()) light.LightColor=Colors.White;
        }
        View(entry.Target,_height,_angle,_slope);
        if(!_interactive)return;
        GetWindow().Title="Delsk · Галерея    ← →  Объект   1/2  Стиль   R  Запас   L  Свет   Home  Камера   F12  Снимок";
        _menu.Select(_selected);
        _first.SetPressedNoSignal(WorldSkins.Nature==null);
        _second.SetPressedNoSignal(WorldSkins.Nature!=null);
        _light.Text=_neutral?"Белый свет":"Солнце";
        _stock.Text=_condition switch
        {
            0=>"Как в сцене",1=>"Полный",2=>"Редкий",3=>"45 %",4=>"19 %",_=>"Собрано"
        };
    }

    public override void _UnhandledInput(InputEvent input)
    {
        if(!_interactive)return;
        switch(input)
        {
            case InputEventMouseMotion mouse when (mouse.ButtonMask&MouseButtonMask.Right)!=0:
                _angle-=mouse.Relative.X*.55f;
                _slope=Mathf.Clamp(_slope+mouse.Relative.Y*.008f,.025f,4f);
                break;
            case InputEventMouseButton {Pressed:true} wheel when wheel.ButtonIndex is MouseButton.WheelDown or MouseButton.WheelUp:
                _height=Mathf.Clamp(_height*(wheel.ButtonIndex==MouseButton.WheelUp?.87f:1.15f),.14f,140);
                break;
            case InputEventKey {Pressed:true,Echo:false} key:ApplyKey(key.Keycode);return;
            default:return;
        }
        View(_exhibits[_selected].Target,_height,_angle,_slope);
    }

    private async void ApplyKey(Key code)
    {
        switch(code)
        {
            case Key.Right:case Key.Left:
                _selected=(_selected+_exhibits.Length+(code==Key.Right?1:-1))%_exhibits.Length;
                Display(true);
                return;
            case Key.Key1:case Key.Key2:
                WorldSkins.Configure(new(){VisualPackId=code==Key.Key2?AppearancePreferences.Cartoon2:AppearancePreferences.Refresh});
                Display(false);return;
            case Key.L:_neutral=!_neutral;Display(false);return;
            case Key.R:_condition=(_condition+1)%6;Display(false);return;
            case Key.Home:
                (_height,_angle,_slope)=(PresentationStage.DefaultDistance,0,.7f);
                View(_exhibits[_selected].Target,_height,_angle,_slope);
                return;
            case Key.Space:Display(true);return;
            case Key.Tab:_toolbar.Visible=!_toolbar.Visible;return;
            case Key.F12:
                bool visible=_toolbar.Visible;
                _toolbar.Hide();
                try{await Shot($"{_exhibits[_selected].Id}-{WorldSkins.Preferences.VisualPackId}-{Time.GetTicksMsec()}");}
                finally{_toolbar.Visible=visible;}
                return;
            case Key.Escape:GetTree().Quit();return;
        }
    }

    private async Task CheckStudio()
    {
        Studio();
        await Wait();
        void Send(InputEvent input)=>GetViewport().PushInput(input,true);
        void KeyDown(Key key)=>Send(new InputEventKey{Keycode=key,Pressed=true});
        KeyDown(Key.Right);
        Check(_selected==1 && _menu.Selected==1,"gallery navigation");
        KeyDown(Key.Key1);
        Check(WorldSkins.Nature==null && _first.ButtonPressed,"1.0");
        _second.EmitSignal(BaseButton.SignalName.Pressed);
        KeyDown(Key.L);KeyDown(Key.R);
        Check(WorldSkins.Nature!=null && _neutral && _condition==1,"gallery switches");
        KeyDown(Key.Home);
        Check(_height==PresentationStage.DefaultDistance,"play view");
        var point=new Vector2(620,450);
        Send(new InputEventMouseButton{Position=point,ButtonIndex=MouseButton.WheelUp,Pressed=true});
        Send(new InputEventMouseMotion{Position=point,Relative=new(30,0),ButtonMask=MouseButtonMask.Right});
        Check(_height<PresentationStage.DefaultDistance && _angle!=0,"gallery orbit");
        KeyDown(Key.L);KeyDown(Key.Left);
        Check(_toolbar.GetCombinedMinimumSize().X<=GetViewportRect().Size.X,"toolbar width");
        KeyDown(Key.Tab);
        Check(!_toolbar.Visible,"hide toolbar");
        KeyDown(Key.Tab);
        KeyDown(Key.F12);
        Check(!_toolbar.Visible,"photograph without toolbar");
        await Wait(5);
        Check(_toolbar.Visible && System.IO.Directory.EnumerateFiles(output,"milk-cartoon_2-*.png").Any(),"photograph");
        await Shot("gallery");
        GD.Print("STUDIO OK");
    }

    private static ScenarioDefinition Tract(string version="long-tract-v2")
    {
        var map=JsonSerializer.Deserialize<ScenarioDefinition>(Text(version),SimulationJson.Options)!;
        var control=VNextI6C8DBalanceProfile.ForOrdinaryMap(EconomyProfile.Read(Text("i4-mobile-equipment")));
        var economy=RealEconomyV11.Create(control);
        var balance=VNextBalanceReader.Read(System.Text.Encoding.UTF8.GetBytes(Text("vnext-balance")));
        return OrdinaryNewGame.Resolve(map,economy,new(3,Seed:42,StartingIndustry:"woodworking"),
            vnextBalance:balance.Balance).Scenario;
    }

    private static IEnumerable<Exhibit> WorldViews()
    {
        var scenario=Tract();
        var frame=Presentation.Read(scenario,new GameSession(new(scenario)).Engine,1);
        yield return new("center",frame,new(111,0,13),10.4f,11);
        yield return new("market",frame,new(109,0,11),5.7f,25,.92f);
        yield return new("transition",frame,new(65,0,12),11.7f,-19,.93f);
        yield return new("farms",frame,new(15,0,10),8.9f,-8,.85f);
        yield return new("village",frame,new(89,0,9),9.2f,11,.77f);
        yield return new("valley",frame,new(81,.1f,6),4.2f,19);
        yield return new("mine",frame,new(17,.1f,4),4.2f,-16);
        yield return new("hay",frame,new(61.5f,.12f,1.35f),3.51f,-8,.77f);
        yield return new("map",frame,new(59.5f,0,13.5f),84f,0,.1f);
        var old=Tract("long-tract-v1");
        var first=Presentation.Read(old,new GameSession(new(old)).Engine,1);
        yield return new("old-map",first,new((first.MapWidth-1)*.5f,0,(first.MapHeight-1)*.5f),first.MapWidth*.7f,0,.1f);
    }

    private async Task PlayTract()
    {
        string path=ProjectSettings.GlobalizePath("user://appearance.json");
        Check(OS.GetEnvironment("DELSK_VIS_PROBE_DATA")==System.IO.Path.GetDirectoryName(path),"isolated UI only");
        var mixed=new AppearancePreferences{VisualPackId=AppearancePreferences.Refresh,PeopleSet=AppearancePreferences.Classic};
        System.IO.File.WriteAllText(path,JsonSerializer.Serialize(mixed));
        var app=GD.Load<PackedScene>("res://Playfield.tscn").Instantiate<Playfield>();
        AddChild(app);
        await Wait(4);
        app.SetProcess(false);
        var saved=Field<SavedWorldStore>(app,"_worlds");
        string world=saved.Create(new(new(Tract())));
        Invoke(app,"OpenSavedWorld",world,false);
        await Wait(6);
        stage=Field<PresentationStage>(app,"_stage");
        var session=Field<GameSession>(app,"_session");
        Field<Control>(app,"_provincial")?.Hide();
        await Shot("previous");
        var clock=Field<Button>(app,"_gameClock");
        clock.EmitSignal(BaseButton.SignalName.Pressed);
        Check(session.Paused,"pause via HUD");
        string hash=session.Engine.ComputeStateHash();
        Invoke(app,"OpenAppearanceSettings");
        await Wait();
        var dialog=Field<AcceptDialog>(app,"_appearanceDialog");
        var selector=(OptionButton)dialog.FindChild("VisualPack",true,false);
        Check(selector.Selected==1,"saved preference ignored");
        foreach(int next in new[]{2,0,1,2})
        {
            selector.EmitSignal(OptionButton.SignalName.ItemSelected,(long)next);
            await Wait(2);
            Check(selector.Selected==next,"selection "+next);
            Check(session.Paused,"pause lost");
            Check(hash==session.Engine.ComputeStateHash(),"switch changed simulation");
            Check((WorldSkins.Nature!=null)==(next==2),"wrong pack");
        }
        var model=(OptionButton)dialog.FindChild("ModelType",true,false);
        int pasture=System.Array.IndexOf(WorldSkins.Look!.PreviewKeys,"resource:milk");
        model.Select(pasture);
        model.EmitSignal(OptionButton.SignalName.ItemSelected,(long)pasture);
        await Shot("settings");
        dialog.EmitSignal(AcceptDialog.SignalName.Confirmed);
        await Wait();
        var expected=mixed with {VisualPackId=AppearancePreferences.Cartoon2};
        Check(JsonSerializer.Serialize(expected)==System.IO.File.ReadAllText(path),"selection and saved sets");
        clock.EmitSignal(BaseButton.SignalName.Pressed);
        await Shot("start");
        stage.Orbit(.92f);
        await Shot("rotated");
        Check(hash==session.Engine.ComputeStateHash(),"camera changed simulation");
        WorldSkins.Configure(new());
        Invoke(app,"InitializeAppearance");
        Check(WorldSkins.Nature!=null && WorldSkins.Preferences.PeopleSet==AppearancePreferences.Classic,
            "reload saved appearance");
        GD.Print("TRACT UI OK ",hash);
    }

    private static string Geometry(Node root)
    {
        var nodes=root.FindChildren("*","MeshInstance3D",true,false).OfType<MeshInstance3D>()
            .Where(n=>n.Mesh!=null).ToArray();
        var unique=nodes.Select(n=>n.Mesh).DistinctBy(m=>m.GetInstanceId()).ToArray();
        var paints=new HashSet<ulong>();
        long vertices=0;
        foreach(var mesh in unique)
        for(int i=0;i<mesh.GetSurfaceCount();i++)
        {
            if(mesh is ArrayMesh array)vertices+=array.SurfaceGetArrayLen(i);
            else
            {
                using var data=mesh.SurfaceGetArrays(i);
                vertices+=data[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
            }
        }
        foreach(var node in nodes)
        for(int i=0;i<node.Mesh.GetSurfaceCount();i++)
            if(node.GetActiveMaterial(i) is {} material)paints.Add(material.GetInstanceId());
        return $"instances={nodes.Length} meshes={unique.Length} materials={paints.Count} vertices={vertices}";
    }

    private async Task Benchmark()
    {
        var scenario=Tract();
        var frame=Presentation.Read(scenario,new GameSession(new(scenario)).Engine,1);
        var viewport=GetViewport().GetViewportRid();
        RenderingServer.ViewportSetMeasureRenderTime(viewport,true);
        var watch=Stopwatch.StartNew();
        NewStage();
        stage.Show(frame,true,0,"Вы",false);
        GD.Print($"SETUP {WorldSkins.Preferences.VisualPackId} ms={watch.Elapsed.TotalMilliseconds:F2} ",Geometry(stage));
        foreach(var (id,target,height) in new (string,Vector3,float)[]
        {
            ("valley",new(81,.1f,6),4.2f),("center",new(111,0,13),10.4f),("map",new(59.5f,0,13.5f),84f)
        })
        {
            View(target,height,id=="map"?0:19,id=="map"?.1f:.7f);
            await Wait(6);
            const int samples=24;
            var times=new double[samples];
            double cpu=0,gpu=0;
            watch.Restart();
            for(int i=0;i<samples;i++)
            {
                await Wait(1);
                times[i]=watch.Elapsed.TotalMilliseconds;
                watch.Restart();
                cpu+=RenderingServer.ViewportGetMeasuredRenderTimeCpu(viewport)+RenderingServer.GetFrameSetupTimeCpu();
                gpu+=RenderingServer.ViewportGetMeasuredRenderTimeGpu(viewport);
            }
            System.Array.Sort(times);
            GD.Print($"BENCH {id} mean={times.Average():F2} median={(times[11]+times[12])*.5:F2} p95={times[22]:F2} cpu={cpu/samples:F2} gpu={gpu/samples:F2} primitives={Count(Performance.Monitor.RenderTotalPrimitivesInFrame)} ",Stats());
        }
    }

    private void CheckPatches()
    {
        var frame=new PresentationFrame(0,8,7,[],[Patch("grain",2,3),Patch("milk",3,3)],[]);
        NewStage();
        stage.Show(frame,true,0,"Вы",false);
        int builds=stage.StaticBuildCount;
        Node Tile(string item)=>stage.GetChildren().First(n=>n.HasMeta("resource_item") && n.GetMeta("resource_item").AsString()==item);
        var farm=Tile("milk");
        ulong grain=Tile("grain").GetInstanceId();
        foreach(var (stock,expected) in new[]{(98,3),(66,4),(43,2),(22,1),(0,0),(100,3)})
        {
            stage.Show(frame with {Markers=[Patch("grain",2,3,stock),frame.Markers[1]]},true,0,"Вы",false);
            Check(stage.StaticBuildCount==builds && Tile("milk")==farm,"unrelated rebuild");
            var tile=Tile("grain");
            Check(tile.GetMeta("resource_state").AsString()==expected.ToString(),"wrong growth stage");
            Check((tile.GetInstanceId()==grain)==(stock==98),"patch reuse");
            grain=tile.GetInstanceId();
        }
        Check(farm.GetNode("Body").GetChildCount()==2,"herd");
        stage.Show(frame with {Markers=[frame.Markers[0],Patch("milk",3,3,0)]},true,0,"Вы",false);
        Check(Tile("milk").GetNode("Body").GetChildCount()==0,"empty pasture");
        // Рендерер Compatibility должен получить сокращённые наборы индексов.
        static void CheckLod(Mesh mesh)
        {
            Check(mesh.GetSurfaceCount()==1,"mesh surfaces");
            using var data=RenderingServer.MeshGetSurface(mesh.GetRid(),0);
            Check(data.ContainsKey("lods") && data["lods"].AsGodotArray().Count>0,"missing LOD");
        }
        frame=frame with
        {
            MapWidth=18,Markers=[..frame.Markers,Patch("beet",5,3)],
            RoadCells=[new(new(7,4),1,[]),new(new(8,4),1,[]),new(new(9,4),1,[])]
        };
        stage.Show(frame,true,0,"Вы",false);
        CheckLod(Tile("grain").GetNode<MeshInstance3D>("Body").Mesh);
        CheckLod(Tile("beet").GetNode<MeshInstance3D>("Body").Mesh);
        CheckLod(Tile("milk").GetNode<MeshInstance3D>("Body/Cow0").Mesh);
        var left=stage.GetNode("Roads_0_0");
        var right=stage.GetNode("Roads_1_0");
        var upgrade=frame with {RoadCells=frame.RoadCells.SetItem(2,new(new(9,4),2,[]))};
        stage.Show(upgrade,true,0,"Вы",false);
        Check(stage.GetNode("Roads_0_0")==left && stage.GetNode("Roads_1_0")!=right,"local paving");
        stage.Show(frame with {RoadCells=frame.RoadCells.RemoveAt(1)},true,0,"Вы",false);
        Check(stage.GetNode("Roads_0_0")!=left,"adjacent road connection");
        GD.Print("PATCHES OK");
    }

    private async Task Study(string[] args)
    {
        string pack=args.Contains("--legacy")?"":args.Contains("--refresh")?AppearancePreferences.Refresh:AppearancePreferences.Cartoon2;
        WorldSkins.Configure(new(){VisualPackId=pack});
        if(args.Contains("--fallback"))
        {
            Check(!WorldSkins.HasCartoon2 && WorldSkins.Look==null && WorldSkins.Nature==null,"missing 2.0");
            WorldSkins.Configure(new(){VisualPackId=AppearancePreferences.Refresh});
            Check(WorldSkins.Look!=null,"1.0 dependency");
            var sample=Exhibits().First();
            NewStage();
            stage.Show(sample.Frame,true,0,"Вы",false);
            View(sample.Target,sample.Height,sample.Yaw,sample.Tilt);
            await Shot("fallback");
            GD.Print("1.0 OK");
            GetTree().Quit();
            return;
        }
        Check(WorldSkins.Preferences.VisualPackId==pack,"Нет комплекта "+pack);
        if(args.Contains("--bench")){await Benchmark();GetTree().Quit();return;}
        if(args.Contains("--play")){await PlayTract();GetTree().Quit();return;}
        if(WorldSkins.Nature!=null)CheckPatches();
        _exhibits=Exhibits().Concat(WorldViews()).ToArray();
        if(args.Contains("--legacy"))
        {
            var frame=_exhibits.Single(e=>e.Id=="map").Frame;
            NewStage();
            stage.Show(frame,true,0,"Вы",false);
            int builds=stage.StaticBuildCount;
            stage.Show(frame with {RoadCells=frame.RoadCells.Add(new(new(0,0),1,[]))},true,0,"Вы",false);
            Check(stage.StaticBuildCount==builds+1,"legacy road added");
            stage.Show(frame,true,0,"Вы",false);
            Check(stage.StaticBuildCount==builds+2,"legacy road removed");
        }
        if(args.Contains("--studio")){Studio();return;}
        if(args.Contains("--controls")){await CheckStudio();GetTree().Quit();return;}
        string? only=args.FirstOrDefault(x=>x.StartsWith("--views=",StringComparison.Ordinal));
        var selected=only?[8..].Split(',');
        PresentationFrame? shown=null;
        for(_selected=0;_selected<_exhibits.Length;_selected++)
        {
            var entry=_exhibits[_selected];
            if(selected!=null && !selected.Contains(entry.Id))continue;
            if(ReferenceEquals(shown,entry.Frame))
                View(entry.Target,entry.Height,entry.Yaw,entry.Tilt);
            else Display(true);
            shown=entry.Frame;
            await Shot(entry.Id);
        }
        GD.Print("GALLERY OK");
        GetTree().Quit();
    }
}
