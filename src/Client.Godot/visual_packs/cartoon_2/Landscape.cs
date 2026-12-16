using Godot;
using Simulation.Core;
using Simulation.Hosting;

internal sealed partial class Countryside
{
    internal override void Landscape(Node3D ground,PresentationFrame frame)
    {
        int w=frame.MapWidth,d=frame.MapHeight;
        var pasture=new HashSet<Cell>();
        var habitat=new Dictionary<Cell,Color>();
        var stalls=new HashSet<Cell>();
        var roads=frame.RoadCells.Select(r=>r.Cell).ToHashSet();
        var gardens=new HashSet<Cell>();
        var used=new HashSet<Cell>(roads);
        foreach(var m in frame.Markers)
        {
            if(m.Kind=="ground")continue;
            used.Add(new(m.X,m.Z));
            foreach(var c in m.Footprint)used.Add(new(m.X+c.X,m.Z+c.Z));
            if(m.Kind=="shop")stalls.Add(new(m.X,m.Z));
            if(m.Kind is "resource" or "resource-depleted")
            {
                if(m.Label=="milk")pasture.Add(new(m.X,m.Z));
                habitat[new(m.X,m.Z)]=new(m.Label switch
                {
                    "milk"=>"8aac57","wood"=>"487947","grain"=>"b17f45","beet"=>"935f3e",
                    "iron_ore"=>"8b6555","copper_ore"=>"ab7957","sand"=>"c39b58",_=>"968671"
                });
            }
        }
        if(frame.Layout is {} city)
        {
            foreach(var site in city.CivicObjects)
            {
                used.UnionWith(site.Footprint);
                // Тротуар и клумбы заканчиваются на окраине делового квартала.
                for(int x=site.Entry.X-6;x<=site.Entry.X+6;x++)
                for(int z=site.Entry.Z-8;z<=site.Entry.Z+5;z++)
                    gardens.Add(new(x,z));
            }
            foreach(var lot in city.IndustrialLots)used.UnionWith(lot.Cells);
            foreach(var stall in city.MarketStalls)used.Add(stall.Cell);
        }

        // Земля цельная, плавный переход цвета не выдаёт сетку. Группы мелочей
        // отсекаются по своим границам, дальние деревья и стерня остаются видны.
        var earth=new Shape();
        var dark=new Color("629453");
        var light=new Color("95ab65");
        for(int z=0;z<=d;z++)
        for(int x=0;x<=w;x++)
        {
            float mix=.5f+.21f*Mathf.Sin(x*.42f+z*.37f)+.23f*Mathf.Cos(z*.67f-x*.14f);
            float variation=Noise(x*997+z*13);
            var position=new Vector3(
                x==0?-.75f:x==w?w-.25f:x-.5f+variation*.29f,0,
                z==0?-.75f:z==d?d-.25f:z-.5f+Noise(x+z*197)*.26f);
            var grass=dark.Lerp(light,mix+variation*.073f);
            for(int i=0;i<4;i++)
            {
                Cell spot=new(x-i%2,z-i/2);
                if(habitat.TryGetValue(spot,out var soil))grass=grass.Lerp(soil,.466f);
                else if(roads.Contains(spot))grass=grass.Lerp(new("bda968"),.235f+.073f*variation);
            }
            int k=earth.Vertex(position,Up,grass);
            if(x==0||z==0)continue;
            int prev=k-w-1;
            earth.Connect(prev-1,prev,k);
            earth.Connect(prev-1,k,k-1);
        }

        var groups=new Dictionary<(int X,int Z,bool Near),Shape>();
        Shape Group(int x,int z,bool near=false)
        {
            var key=(x/8,z/8,near);
            if(!groups.TryGetValue(key,out var brush))groups[key]=brush=new();
            return brush;
        }

        int Seed(int x,int z)=> (int)(WorldArtScatter.Mix(WorldArt.MapKey,x,z,"verge",0)%10007);
        if(frame.Layout is {} layout)
        {
            foreach(var stall in layout.MarketStalls)
            {
                var cell=stall.Cell;
                Paving(Group(cell.X,cell.Z),new(cell.X,.018f,cell.Z),stalls.Contains(cell));
            }
            foreach(var cell in layout.TurnCells)
            {
                if(!roads.Contains(cell))continue;
                int seed=Seed(cell.X,cell.Z);
                if(seed%4==0)continue;
                // Внутренний угол вне обеих полос движения. Между столбом и
                // центрами всех клеток остаётся свободное место для прохода.
                for(int i=0;i<4;i++)
                {
                    int dx=i%2==0?-1:1;
                    int dz=i<2?1:-1;
                    Cell corner=new(cell.X+dx,cell.Z+dz);
                    if(corner.X<0||corner.X>=w||corner.Z<0||corner.Z>=d||used.Contains(corner))continue;
                    var post=new Vector3(cell.X+.668f*dx,0,cell.Z+.668f*dz);
                    Sign(Group(cell.X,cell.Z),post,seed);
                    used.Add(corner);
                    break;
                }
            }
        }
        if(frame.Layout?.SourceId is PlayMaps.LongTractScenarioId or PlayMaps.LongTractV2ScenarioId or PlayMaps.LongTractV3ScenarioId)
        {
            var reserved=new HashSet<Cell>(used);
            reserved.UnionWith(gardens);
            foreach(var (x,z,width,seed) in WorldArt.Hayfields(frame,reserved))
            {
                Mown(earth,Group(x,z),x,z,width,seed);
                for(int i=x;i<x+width;i++)
                for(int j=z;j<z+3;j++)used.Add(new(i,j));
            }
        }

        for(int z=0;z<d;z++)
        for(int x=0;x<w;x++)
        {
            var cell=new Cell(x,z);
            int seed=Seed(x,z);
            if(pasture.Contains(cell))Fence(Group(x,z),pasture,cell);
            if(used.Contains(cell))continue;
            var at=new Vector3(x,.002f,z);
            bool beside=roads.Contains(new(x,z-1))||roads.Contains(new(x,z+1))||
                roads.Contains(new(x-1,z))||roads.Contains(new(x+1,z));
            if(gardens.Contains(cell))
            {
                var towardRoad=roads.Contains(new(x-1,z))?Vector3.Left:roads.Contains(new(x+1,z))?Vector3.Right:
                    roads.Contains(new(x,z-1))?Vector3.Forward:roads.Contains(new(x,z+1))?Vector3.Back:Vector3.Zero;
                if(beside || seed%5<2)
                {
                    Garden(Group(x,z),at,towardRoad,seed);
                    continue;
                }
            }
            if(beside)
            {
                if(seed%4!=0)
                {
                    float horizontal=roads.Contains(new(x-1,z))?-.363f:roads.Contains(new(x+1,z))?.363f:.31f*Noise(seed);
                    float vertical=roads.Contains(new(x,z-1))?-.363f:roads.Contains(new(x,z+1))?.363f:.31f*Noise(seed+7);
                    Verge(Group(x,z,true),at+new Vector3(horizontal,0,vertical),seed);
                }
                continue;
            }
            if(seed%13==1 || seed%13==4)
            {
                var side=Radial(seed);
                var strip=at+new Vector3((seed%2==0?.351f:-.351f),.002f,(seed%3==0?.321f:-.321f));
                var group=Group(x,z);
                group.Patch(strip,.18f,.144f,new("67904b"),seed);
                Bush(group,strip,.114f,.116f,seed);
                Bush(group,strip+side*.104f,.069f,.081f,seed+1);
                continue;
            }
            if(seed%5>2)continue;
            var tuft=at+new Vector3(.26f*Noise(seed),0,.27f*Noise(seed+1));
            var p=Group(x,z,true);
            p.Patch(tuft,.10f+seed%7*.025f,.096f+seed%4*.019f,new(seed%3==0?"87a757":"759e52"),seed);
            if(seed%3==2)continue;
            for(int i=0;i<3;i++)
                Tuft(p,tuft+Radial(seed+i*2.15f)*.082f,.069f+Noise(seed+i+13)*.02f,seed+i,seed%2==0&&i!=1);
        }

        // Деревья и крупные кусты растут только на внешней кромке подставки.
        for(int n=0;n<2*(w+d);n++)
        {
            bool across=n<2*w;
            int k=across?n/2:n/2-w;
            var edge=across?new Vector3(k,0,n%2==0?-.67f:d-.33f):new Vector3(n%2==0?-.67f:w-.33f,0,k);
            int seed=Seed((int)edge.X+19,(int)edge.Z+47);
            var group=Group((int)edge.X,(int)edge.Z);
            var along=across?Vector3.Right:Vector3.Back;
            float cover=Mathf.Sin(k*.41f+1.6f*(n%2))+.73f*Noise(seed);
            if(cover>.84f || seed%17==0)Tree(group,edge,.917f+.23f*Noise(seed+3),seed,1+(seed%2));
            if(cover<-.81f && seed%4!=0)continue;
            for(int i=0;i<2;i++)
            {
                if((seed+i)%5==0)continue;
                float r=.209f+.063f*Noise(seed+i*27);
                Bush(group,edge+along*(i==0?-.21f:.21f),r,r*(.83f+.36f*Noise(seed+i)),seed+i);
            }
        }
        const GeometryInstance3D.ShadowCastingSetting off=GeometryInstance3D.ShadowCastingSetting.Off;
        ground.AddChild(new MeshInstance3D{Name="Meadows",Mesh=earth.Build(),CastShadow=off});
        foreach(var ((x,z,near),part) in groups)
        {
            if(part.Empty)continue;
            var mesh=new MeshInstance3D{Name=$"Verge_{x}_{z}_{near}",Mesh=part.Build()};
            if(near){mesh.CastShadow=off;mesh.VisibilityRangeEnd=15;}
            ground.AddChild(mesh);
        }
    }

    // Для небольших кустов общий гребень с плавными нормалями. Не тратим
    // геометрию на скрытую часть кроны. Размер отличает их от деловой древесины.
    private static void Bush(Shape p,Vector3 at,float width,float height,int seed)
    {
        var shade=Foliage[seed%4];
        var baseRing=Ring(at,width,width*.91f,6,seed,.16f);
        var rim=Ring(at+Up*height*.61f,width*.79f,width*.7f,6,seed+1,.18f,height*.17f);
        int top=p.Vertex(at+Up*height+Radial(seed)*width*.19f,Up,shade.Lerp(Foliage[4],.46f));
        for(int i=0;i<6;i++)
        {
            var normal=(baseRing[i]-at).Normalized();
            p.Vertex(baseRing[i],normal,shade.Darkened(.16f));
            p.Vertex(rim[i],(normal+Up).Normalized(),shade);
        }
        for(int i=0;i<6;i++)
        {
            int a=top+1+i*2,b=top+1+(i+1)%6*2;
            p.Connect(a,b,a+1);
            p.Connect(b,b+1,a+1);
            p.Connect(a+1,b+1,top);
        }
    }

    private static void Garden(Shape p,Vector3 center,Vector3 road,int seed)
    {
        bool sidewalk=road!=Vector3.Zero;
        if(!sidewalk)road=seed%2==0?Vector3.Right:Vector3.Forward;
        var along=road.Cross(Up);
        if(sidewalk)
        {
            // Плашки в уровень обочины. Промежутки на стыках с переулком.
            for(int i=0;i<4;i++)
            {
                var a=center+road*.491f+along*(i*.25f-.488f);
                var b=a+along*.228f;
                var inner=road*(.103f+Noise(seed+i)*.013f);
                p.Quad(a,b,b-inner,a-inner,new(i%3==0?"ccb27d":"c2a876"),Up);
            }
            if(seed%4==0)return;
        }
        var corner=center+road*.308f+along*(seed%2==0?.33f:-.33f);
        p.Patch(corner+Up*.001f,.233f,.217f,new("648846"),seed);
        if(seed%3!=1)
        {
            float h=.396f+.102f*Noise(seed);
            var mid=corner+Up*h*.58f;
            p.Limb(corner,mid,.031f,.019f,Bark,5);
            Crown(p,mid,.126f,h*.46f,Foliage[2],seed,6);
            Crown(p,mid+Up*h*.22f,.093f,h*.39f,Foliage[1],seed+9,6);
        }
        Bush(p,corner-road*.105f,.122f,.132f,seed);
        Bush(p,corner+along*.117f,.074f,.11f,seed+2);
        p.Detail=true;
        for(int i=0;i<6;i++)
        {
            var at=corner+Radial(seed+i*2.39f)*.159f+Up*.002f;
            Tuft(p,at,.107f+.031f*Noise(seed+i*7),seed+i,i%3!=0);
        }
        p.Detail=false;
    }

    private static void Mown(Shape ground,Shape p,int x,int z,int width,int seed)
    {
        var tint=new Color((seed%3) switch {0=>"a7b65f",1=>"92a958",_=>"b5ad60"});
        Vector3 Edge(int i,int side)
        {
            float trim=i==0 || i==7?.327f:.077f;
            return new(x-.4f+(side==1?width-.14f:0)-side*(trim+.072f*Noise(seed+i*side)),
                .004f,z-.43f+i*.406f);
        }
        for(int i=0;i<7;i++)
            ground.Quad(Edge(i,-1),Edge(i,1),Edge(i+1,1),Edge(i+1,-1),i%2==0?tint:tint.Darkened(.063f),Up);
        for(int i=0;i<width-1;i++)
        {
            if((seed+i)%4==0)continue;
            var edge=new Vector3(x+i+.317f,.005f,z-.336f);
            Bush(p,edge,.147f,.139f,seed+i);
            Bush(p,edge+Vector3.Right*.235f,.124f,.118f,seed+i+2);
        }
        // Невысокие рулоны у углов, далеко от осей прохода. Торец с витком соломы.
        for(int i=0;i<2;i++)
        {
            var at=new Vector3(x+(i==0?.33f:width-1.33f),.103f,z+(i==0?.34f:1.67f));
            var axis=Radial(seed+i);
            var end=at+axis*.112f;
            p.Limb(at-axis*.112f,end,.101f,.101f,new("d99a43"),10,true);
            for(int j=0;j<2;j++)
            {
                var tie=at+axis*(j==0?.052f:-.052f);
                p.Limb(tie,tie+axis*.013f,.104f,.104f,Cream,10);
            }
            p.Limb(end,end+axis*.003f,.074f,.074f,new("ba7635"),10,true);
            p.Limb(end+axis*.003f,end+axis*.005f,.06f,.06f,new("ecb654"),10,true);
        }
    }

    private static void Verge(Shape p,Vector3 at,int seed)
    {
        p.Patch(at,.11f+Noise(seed)*.035f,.09f+Noise(seed+7)*.043f,new("899950"),seed);
        if(seed%9==0)
        {
            p.Limb(at,at+Up*.101f,.024f,.021f,Bark,4);
            p.Limb(at+Up*.087f,at+Up*.139f,.022f,.022f,Cream,4,true);
            p.Limb(at+Up*.093f,at+Up*.109f,.023f,.023f,new("d36030"),4);
        }
        for(int j=0;j<3;j++)
        {
            var point=at+Radial(seed+2*j)*.065f;
            if(j==0)Tuft(p,point,.07f,seed,seed%4==1);
            else Pebble(p,point,.033f+Noise(seed+j)*.013f,new("ac956e"),seed+j);
        }
    }

    private static void Sign(Shape p,Vector3 at,int seed)
    {
        p.Patch(at+Up*.003f,.169f,.147f,new("70944b"),seed);
        p.Limb(at,at+Up*.356f,.025f,.019f,Bark,5,true);
        var sign=at+Up*.28f;
        p.Limb(sign-Vector3.Right*.13f,sign+Vector3.Right*.13f,.051f,.051f,new("2f756b"),4,true);
        foreach(int s in new[]{-1,1})
        {
            var mark=sign+Vector3.Back*s*.0375f;
            p.Limb(mark-Vector3.Right*.081f,mark+Vector3.Right*.049f,.007f,.007f,Cream,4);
            p.Face(mark+Vector3.Right*.036f+Up*.022f,mark+Vector3.Right*.093f,
                mark+Vector3.Right*.036f-Up*.022f,Cream,Vector3.Back*s);
        }
        Crown(p,at+Vector3.Left*.113f+Up*.03f,.105f,.122f,Foliage[seed%4],seed,6);
        Tuft(p,at+Vector3.Right*.081f,.083f,seed,true);
    }

    private static void Paving(Shape p,Vector3 center,bool occupied)
    {
        Vector3[] border=[new(-.37f,0,-.43f),new(.37f,0,-.43f),new(.43f,0,-.37f),new(.43f,0,.37f),
            new(.37f,0,.43f),new(-.37f,0,.43f),new(-.43f,0,.37f),new(-.43f,0,-.37f)];
        var edge=border.Select(x=>center+x).ToArray();
        var inset=border.Select(x=>center+x*.88f+Up*.003f).ToArray();
        p.Band(edge.Select(x=>x-Up*.02f).ToArray(),edge,center,new("9f7657"));
        p.Band(edge,inset,center,new("b38963"));
        p.Cap(inset,center+Up*.003f,new("ccb184"),Up);
        if(occupied)return;
        foreach(int sx in new[]{-1,1})
        foreach(int sz in new[]{-1,1})
        {
            var corner=center+new Vector3(sx*.278f,.014f,sz*.278f);
            p.Limb(corner,corner-Vector3.Right*sx*.137f,.021f,.021f,Cream,4,true);
            p.Limb(corner,corner-Vector3.Back*sz*.137f,.021f,.021f,Cream,4,true);
        }
    }

    private static void Fence(Shape p,HashSet<Cell> pasture,Cell cell)
    {
        var center=new Vector3(cell.X,0,cell.Z);
        foreach(int sx in new[]{-1,1})
        foreach(int sz in new[]{-1,1})
        {
            bool vertical=!pasture.Contains(new(cell.X+sx,cell.Z));
            bool horizontal=!pasture.Contains(new(cell.X,cell.Z+sz));
            if(!vertical&&!horizontal)continue;
            var post=center+new Vector3(.453f*sx,0,.453f*sz);
            p.Limb(post,post+Up*.16f,.034f,.032f,Bark,4);
            p.Limb(post+Up*.152f,post+Up*.184f,.036f,.029f,Cream,4,true);
            // Середина стороны остаётся проходом к ресурсу.
            foreach(float h in new[]{.066f,.123f})
            {
                var rail=post+Up*h;
                if(vertical)p.Limb(rail,rail-Vector3.Back*sz*.239f,.018f,.018f,new("b27a43"),4,true);
                if(horizontal)p.Limb(rail,rail-Vector3.Right*sx*.239f,.018f,.018f,new("b27a43"),4,true);
            }
        }
    }
}
