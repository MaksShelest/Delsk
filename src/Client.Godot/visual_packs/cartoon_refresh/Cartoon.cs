using Godot;
using Simulation.Core;
using Simulation.Hosting;

public static partial class WorldSkins
{
    static partial void Register(ref WorldLook? look) => look = new WorldArt.Cartoon();
}

public static partial class WorldArt
{
    private sealed partial class Pen
    {
        public void Panel(Vector3 a, Vector3 b, Vector3 c, Color color, Vector3 outside)
        {
            Vector3 n = (b-a).Cross(c-a).Normalized();
            if (n.Dot(outside)<0) n = -n;
            Tri(Shade.Lit,color,a,n,b,n,c,n);
        }
    }

    internal sealed partial class Cartoon : WorldLook
    {
        internal override string[] PreviewKeys { get; } = ["woodworking","metallurgy","materials","food","dairy","machinery","shop","warehouse","capital","terminal","dealership","truck","equipment","resource:wood","resource:grain","resource:beet","resource:milk","resource:stone","resource:sand","resource:iron_ore","resource:copper_ore"];
        internal override string RigDirectory => "res://visual_packs/cartoon_refresh/";
        internal override Vector3 PersonSize => new(.29f,.435f,.29f);
        private static readonly Color Cream=new("fff0cb"), Oak=new("875543"), Gold=new("efa744"),
            Pine=new("326358"), Glass=new("52949e"), Ink=new("314855"), Clay=new("d55e3c");
        private readonly Dictionary<string,ArrayMesh> _meshes = new();

        private static Node3D Root()
        {
            var root=new Node3D { Name="Appearance" };
            root.SetMeta("skin_set",WorldSkins.Preferences.VisualPackId);
            return root;
        }

        // Кэшируем конечные варианты, но не содержимое складов или произвольную карту.
        private MeshInstance3D Mesh(string key, Action<Pen> draw)
        {
            if (!_meshes.TryGetValue(key,out var ready))
            {
                var pen=new Pen(true);
                draw(pen);
                _meshes.Add(key,ready=pen.Build()!);
            }
            return Instance(ready,"Body");
        }

        internal override void Light(Godot.Environment sky, DirectionalLight3D sun, DirectionalLight3D fill)
        {
            sky.BackgroundColor=new("b6dadd");
            sky.AmbientLightColor=new("fff5ed");
            sky.AmbientLightEnergy=.39f;
            sun.RotationDegrees=new(-48,-34,0);
            sun.LightColor=new("fff1d9");
            sun.LightEnergy=.37f;
            fill.LightColor=new("d3e6ff");
            fill.LightEnergy=.115f;
        }

        internal override Color Road(int level) => new(level switch
        {
            -3=>WorldSkins.Nature==null?"b99b6a":"a58253", -2=>"de6337", -1=>"c09059", 0=>"e6b467",
            1=>WorldSkins.Nature==null?"d6a270":"bb905e", 2=>"999b95", _=>"5c707a"
        });

        private static void Shrub(Pen p,Vector3 at,float size)
        {
            p.Sphere(at+new Vector3(0,.09f,0)*size,new Vector3(.21f,.16f,.16f)*size,new("53844d"));
            p.Sphere(at+new Vector3(.12f,.135f,.04f)*size,new Vector3(.14f,.145f,.14f)*size,new("86aa4e"));
        }

        internal override Node3D Ground(PresentationFrame frame)
        {
            var p=new Pen(true);
            // Границу и мелкий декор за камерой Godot отсекает целыми участками.
            bool original=WorldSkins.Nature==null;
            int w=frame.MapWidth,d=frame.MapHeight;
            var center=new Vector3((w-1)*.5f,0,(d-1)*.5f);
            p.Box(center+Vector3.Down*.23f,new(w+.4f,.36f,d+.4f),new("bc926b"));
            p.Box(center+Vector3.Down*(original?.055f:.073f),new(w+.5f,.106f,d+.5f),new("83ab68"));
            var occupied=frame.Markers.Where(m=>m.Kind is "warehouse" or "production" or "shop")
                .SelectMany(m=>m.Footprint.Select(c=>new Cell(m.X+c.X,m.Z+c.Z))).ToHashSet();
            var roads=frame.RoadCells.Select(r=>r.Cell).ToHashSet();
            var sections=new Dictionary<(int,int,bool),Pen>();
            if(original) Meadow(p,sections,frame,occupied,roads);
            if(frame.Layout is {} city)
            {
                var parcels=frame.Markers.Where(m=>m.Kind.StartsWith("plot-",StringComparison.Ordinal))
                    .ToLookup(m=>new Cell(m.X,m.Z));
                foreach(var lot in city.IndustrialLots)
                {
                    int x=lot.Cells.Min(c=>c.X),z=lot.Cells.Min(c=>c.Z);
                    float dx=lot.Cells.Max(c=>c.X)-x+1,dz=lot.Cells.Max(c=>c.Z)-z+1;
                    var at=new Vector3(x+(dx-1)/2,.004f,z+(dz-1)/2);
                    p.Box(at,new(dx-.08f,.006f,dz-.08f),new(original?"9db675":"7d9755"));
                    string? state=lot.Cells.SelectMany(c=>parcels[c]).FirstOrDefault()?.Kind;
                    var turf=new Color(state switch
                    {
                        "plot-reserved"=>"cfb770","plot-own"=>"98b776","plot-foreign"=>"bfaa7a",_=>"a6be7a"
                    });
                    p.Box(at+Vector3.Up*.003f,new(dx-.16f,.005f,dz-.16f),turf);
                    if(lot.Cells.Any(occupied.Contains) && roads.Contains(lot.Entry))
                    {
                        var entry=new Vector3(lot.Entry.X,0,lot.Entry.Z);
                        var near=lot.Cells.MinBy(c=>Math.Abs(c.X-lot.Entry.X)+Math.Abs(c.Z-lot.Entry.Z));
                        var towards=new Vector3(near.X-lot.Entry.X,0,near.Z-lot.Entry.Z);
                        p.Box(entry+towards*.72f+Vector3.Up*.022f,towards.X==0?new(.64f,.037f,.68f):new(.68f,.037f,.64f),new("d7b889"));
                    }
                    foreach(int a in Sides)foreach(int b in Sides)
                    {
                        var pin=at+new Vector3(a*(dx/2-.14f),.038f,b*(dz/2-.14f));
                        if(occupied.Contains(new(Mathf.RoundToInt(pin.X),Mathf.RoundToInt(pin.Z))))continue;
                        p.Box(pin,new(.055f,.092f,.055f),Oak);
                        p.Box(pin+Vector3.Up*.048f,new(.062f,.032f,.062f),Cream);
                    }
                }
                if(original)foreach(var stall in city.MarketStalls)
                    p.Box(new(stall.Cell.X,.008f,stall.Cell.Z),new(.86f,.022f,.86f),new("d6ae88"));
            }
            var ground=Instance(p.Build(),"Meadow");
            ground.CastShadow=GeometryInstance3D.ShadowCastingSetting.Off;
            foreach(var ((_,_,hedge),brush) in sections)
            {
                var part=Instance(brush.Build(),hedge?"Hedge":"Grass");
                if(!hedge)
                {
                    part.CastShadow=GeometryInstance3D.ShadowCastingSetting.Off;
                    part.VisibilityRangeEnd=18;
                }
                ground.AddChild(part);
            }
            WorldSkins.Nature?.Landscape(ground,frame);
            return ground;
        }

        private static void Meadow(Pen p, Dictionary<(int,int,bool),Pen> sections,
            PresentationFrame frame, HashSet<Cell> occupied, HashSet<Cell> roads)
        {
            int w=frame.MapWidth,d=frame.MapHeight;
            Pen Section(Vector3 at,bool hedge)
            {
                var key=(Mathf.FloorToInt(at.X/6),Mathf.FloorToInt(at.Z/6),hedge);
                if(!sections.TryGetValue(key,out var brush)) sections[key]=brush=new(true);
                return brush;
            }
            for(int i=0;i<2*(w+d);i++)
            {
                var edge=i<2*w ? new Vector3(i/2,0,i%2==0?-.63f:d-.37f) : new Vector3(i%2==0?-.63f:w-.37f,0,(i-2*w)/2);
                for(int j=-1;j<=1;j++)
                    Shrub(Section(edge,true),edge+(i<2*w?Vector3.Right:Vector3.Back)*(.32f*j),.65f+.13f*((i*17+j+1)%5));
            }
            var pasture=frame.Markers.Where(m=>m.Label=="milk" && m.Kind.StartsWith("resource",StringComparison.Ordinal))
                .Select(m=>new Cell(m.X,m.Z)).ToHashSet();
            foreach(var cell in pasture)
            foreach(int s in Sides)
            {
                foreach(bool side in new[]{false,true})
                {
                    if(pasture.Contains(new(cell.X+(side?s:0),cell.Z+(side?0:s))))continue;
                    var edge=new Vector3(cell.X+(side?s*.47f:0),.09f,cell.Z+(side?0:s*.47f));
                    p.Box(edge,side?new(.033f,.045f,.98f):new(.98f,.045f,.033f),new("bc844b"));
                    foreach(int end in Sides)
                        p.Box(edge+(side?Vector3.Back:Vector3.Right)*(.423f*end),new(.054f,.196f,.054f),Cream);
                }
            }
            for(int z=0;z<d;z++)
            for(int x=0;x<w;x++)
            {
                int n=(int)(WorldArtScatter.Mix(MapKey,x,z,"meadow",0)%47);
                if(n>16)continue;
                var at=new Vector3(x+.26f*Mathf.Sin(n),.001f,z+.31f*Mathf.Cos(n));
                var grass=Section(at,false);
                Vector3 Rim(float a)=>at+new Vector3((.108f+n*.014f)*Mathf.Cos(a),0,(.09f+n*.008f)*Mathf.Sin(a));
                var tint=new Color(n%3==0?"7ca262":"8cb16c");
                for(int k=0;k<8;k++)grass.Panel(at,Rim(k*Mathf.Tau/8),Rim((k+1)*Mathf.Tau/8),tint,Vector3.Up);
                if(n>5 || occupied.Contains(new(x,z)) || roads.Contains(new(x,z)) ||
                    frame.Markers.Any(m=>m.X==x && m.Z==z) || frame.Layout?.CivicObjects.Any(c=>c.Footprint.Contains(new(x,z)))==true)continue;
                for(int j=0;j<3;j++)
                    grass.Sphere(at+new Vector3(.057f*j,.009f,.06f*(j%2)),new(.027f,.032f,.024f),j==1?Cream:new("f6c64e"),5,3);
            }
        }
        private static readonly int[] Sides=[-1,1];
    }
}
