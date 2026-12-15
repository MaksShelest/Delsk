using Godot;
using Simulation.Core;
using Simulation.Hosting;

public static partial class WorldArt
{
    // Низкие стриженые изгороди и скошенные полосы без стволов, колосьев и знаков добычи.
    // Один меш на участок поля. Все участки одного оттенка используют одну геометрию.
    internal static void TractFields(Node3D ground, bool refresh)
    {
        Color[] grass = refresh ? [new("adc46a"),new("91b867"),new("c9bc73")]
            : [new("98a95d"),new("81a060"),new("b4a667")];
        foreach (int i in Enumerable.Range(0, grass.Length))
        {
            var p = new Pen(true);
            for (int strip = 0; strip < 8; strip++)
                p.Box(new(0,-.026f,strip*.6f-2.1f),new(8,.06f,.6f),
                    strip%2 == 0 ? grass[i] : grass[i].Darkened(.055f));
            for (int j = 0; j < 17; j++)
            {
                float height = .16f + .024f*((j*7+i)%5);
                p.Sphere(new(j*.45f-3.6f,.06f,-2.62f),new(.38f,height,.24f),
                    j%3 == 0 ? new("548751") : new("447851"),6,3);
            }
            var mesh = p.Build();
            foreach (var (x,z,variant) in new (int,int,int)[]
            {
                (7,9,0),(13,17,2),(11,34,1),(23,7,2),(37,20,1),(37,28,2),(37,39,0),
                (46,13,0),(47,28,0),(47,36,1),(48,20,2),(63,9,1),(63,20,0),(64,30,2),
                (72,16,2),(72,28,1),(70,40,0),(105,7,2),(106,40,1),(115,39,0)
            })
                if (variant == i) ground.AddChild(new MeshInstance3D
                {
                    Mesh = mesh, Position = new(x,0,z), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                });
        }
    }

    // Второй тракт короче по оси Z. Полосы помещаются только на полностью
    // свободной земле, в том числе после прокладки новых дорог.
    internal static IEnumerable<(int X,int Z,int Width,int Seed)> Hayfields(
        PresentationFrame frame,HashSet<Cell> used)
    {
        int w=frame.MapWidth,d=frame.MapHeight;
        int Seed(int x,int z)=>(int)(WorldArtScatter.Mix(MapKey,x,z,"verge",0)%10007);
        for(int row=1;row+3<=d;row+=6)
        for(int x=1+row%5;x+4<w;x+=8+Seed(x,row)%4)
        {
            int seed=Seed(x,row);
            int z=Math.Clamp(row+seed%3-1,0,d-3);
            int width=Math.Min(4+(seed/7)%5,w-x-1);
            if(seed%5==1 && row+4<d)continue;
            var field=Enumerable.Range(x,width).SelectMany(a=>Enumerable.Range(z,3).Select(b=>new Cell(a,b))).ToArray();
            if(field.Any(used.Contains))continue;
            used.UnionWith(field);
            yield return (x,z,width,seed);
        }
    }

    internal static void TractMargins(Node3D ground,PresentationFrame frame,bool refresh)
    {
        var used=frame.RoadCells.Select(r=>r.Cell).ToHashSet();
        foreach(var m in frame.Markers)
        {
            if(m.Kind=="ground")continue;
            used.Add(new(m.X,m.Z));
            foreach(var c in m.Footprint)used.Add(new(m.X+c.X,m.Z+c.Z));
        }
        foreach(var lot in frame.Layout!.IndustrialLots)used.UnionWith(lot.Cells);
        foreach(var site in frame.Layout.CivicObjects)used.UnionWith(site.Footprint);
        foreach(var stall in frame.Layout.MarketStalls)used.Add(stall.Cell);
        var pen=new Pen(true);
        foreach(var (x,z,width,seed) in Hayfields(frame,used))
        {
            var field=new Color((seed%3) switch {0=>"98a953",1=>"81a060",_=>"b4a667"});
            for(int i=0;i<6;i++)pen.Box(new(x+(width-1)*.5f,-.027f,z-.14f+i*.46f),
                new(width-(i is 0 or 5?.46f:.16f),.061f,.46f),i%2==0?field:field.Darkened(.061f));
            for(int i=0;i<width-1;i++)
                pen.Sphere(new(x+i+.417f,.036f,z-.327f),new(.187f,.087f,.119f),new("518151"),6,3);
        }
        for(int z=0;z<frame.MapHeight;z++)
        for(int x=0;x<frame.MapWidth;x++)
        {
            if(used.Contains(new(x,z)))continue;
            uint key=WorldArtScatter.Mix(MapKey,x,z,"bush",0);
            if(key%9!=0)continue;
            var at=new Vector3(x+(key%2==0?.33f:-.33f),.011f,z+(key%5<2?.34f:-.34f));
            pen.Sphere(at,new(.129f,.126f,.113f),new("4f8357"),6,3);
            pen.Sphere(at+Vector3.Left*.092f,new(.097f,.089f,.091f),new("759b47"),6,3);
        }
        var mesh=pen.Build();
        if(mesh!=null)ground.AddChild(new MeshInstance3D
        {
            Mesh=mesh,Position=Vector3.Down*(refresh?0:.055f),CastShadow=GeometryInstance3D.ShadowCastingSetting.Off
        });
    }
}
