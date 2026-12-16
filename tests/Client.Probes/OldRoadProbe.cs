using Godot;
using Simulation.Core;
using Simulation.Hosting;
using System.Text;
using System.Text.Json;

// Изолированная галерея из настоящих игровых кадров, без подстановки дорожных клеток.
public partial class OldRoadProbe : Control
{
    private PresentationStage? _stage;
    private readonly List<string> _images=[];
    private string _output="";
    private static string Text(string key)
    {
        using var resource=typeof(OldRoadProbe).Assembly.GetManifestResourceStream("Play."+key+".json")!;
        using var reader=new StreamReader(resource);
        return reader.ReadToEnd();
    }
    private static GameSession Start(string map)
    {
        var scenario=JsonSerializer.Deserialize<ScenarioDefinition>(Text(map),SimulationJson.Options)!;
        var control=VNextI6C8DBalanceProfile.ForOrdinaryMap(EconomyProfile.Read(Text("i4-mobile-equipment")));
        var balance=VNextBalanceReader.Read(Encoding.UTF8.GetBytes(Text("vnext-balance")));
        var game=OrdinaryNewGame.Resolve(scenario,RealEconomyV12.Create(control),new(3,Seed:42,StartingIndustry:"woodworking"),
            vnextBalance:balance.Balance);
        return new GameSession(new(game.Scenario));
    }
    private void Show(GameSession session,AppearancePreferences look)
    {
        _stage?.Free();
        WorldSkins.Configure(look);
        _stage=new PresentationStage();
        AddChild(_stage);
        var frame=Presentation.Read(session.Engine.Configuration(),session.Engine,1);
        _stage.Show(frame,true,0,"Вы",false);
    }
    private async Task Shot(string name,float x,float z,float height,float angle=0,float slope=.72f)
    {
        var camera=_stage!.GetChildren().OfType<Camera3D>().Single();
        camera.Near=Mathf.Max(.05f,height*.025f);
        var target=new Vector3(x,0,z);
        camera.Position=target+new Vector3(0,height,height*slope).Rotated(Vector3.Up,Mathf.DegToRad(angle));
        camera.LookAt(target);
        for(int i=0;i<4;i++)await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
        using var image=GetViewport().GetTexture().GetImage();
        if(image.SaveJpg(Path.Combine(_output,name+".jpg"),.94f)!=Error.Ok)throw new IOException(name);
        GD.Print("ROAD ",name);
        _images.Add(name);
    }
    public override async void _Ready()
    {
        try
        {
            var args=OS.GetCmdlineUserArgs();
            string Arg(string key)=>args[Array.IndexOf(args,key)+1];
            _output=Arg("--output");
            Directory.CreateDirectory(_output);
            var modern=new AppearancePreferences{VisualPackId=AppearancePreferences.Cartoon2};
            var current=Start(PlayMaps.LongTractV3);
            var previous=Start(PlayMaps.LongTractV2);
            Show(previous,modern);
            await Shot("before",59.5f,13.5f,95,0,.03f);
            await Shot("passing-before",109,13.5f,8.2f,0,.03f);
            Show(current,modern);
            await Shot("after",59.5f,13.5f,95,0,.03f);
            await Shot("passing-after",109,13.5f,8.2f,0,.03f);
            await Shot("market",110,13,9.3f,13);
            await Shot("old-road",99,13,3.8f,-12);
            await Shot("turn",9.6f,9.3f,4.7f,25);
            await Shot("junction",12,13,5.4f,10);
            await Shot("crossing",106,13,5.6f,-11);
            await Shot("industry",88,13,10.6f,-16);
            await Shot("resources",15,13,9.6f,14);
            foreach(var (name,look) in new (string,AppearancePreferences)[]{
                ("classic",new(){WorldSet=AppearancePreferences.Classic,PeopleSet=AppearancePreferences.Classic}),
                ("cozy",new()),("refresh",new(){VisualPackId=AppearancePreferences.Refresh})})
            {
                Show(current,look);
                await Shot(name,99,13,3.8f,-12);
            }
            Show(Start(PlayMaps.CompactValleyV2),modern);
            await Shot("valley",15.5f,12,31,0,.03f);
            foreach(var suffix in new[]{"ready","2","3"})
            {
                var world=CheckpointStore.Decode(File.ReadAllText(Path.Combine(Arg("--fixture"),"upgrade-"+suffix+".save.json")));
                var cell=world.Engine.InspectRoads()!.Cells.Single(c=>c.Cell==new Cell(10,1));
                if(suffix=="ready"?!cell.OldRoad:cell.Level!=int.Parse(suffix)||cell.Contributions.Last().Builder.Value!=1)
                    throw new InvalidOperationException("Unexpected surface "+suffix);
                // Освободить покрытие обычным действием водителя, не убирая объект с кадра вручную.
                var id=world.Send(new(1),new(ActionKind.MoveTo,Target:new Cell(12,1)));
                world.Step();
                if(world.Engine.Result(id)?.Status!=ResultStatus.Accepted)throw new InvalidOperationException("Move paver");
                world.AdvanceTo(world.Engine.Tick+9);
                if(world.Engine.Observe(new(1)).Participant.Position!=new Cell(12,1))throw new InvalidOperationException("Paver stopped");
                Show(world,modern);
                await Shot("upgrade-"+suffix,10.4f,1.1f,3.8f,-9);
            }
            File.WriteAllText(Path.Combine(_output,"native.json"),JsonSerializer.Serialize(new{status="succeeded",images=_images}));
            GetTree().Quit();
        }
        catch(Exception ex){GD.PushError(ex.ToString());GetTree().Quit(1);}
    }
}
