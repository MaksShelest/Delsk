using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class PresentationStage
{
    private MeshInstance3D? _roadSelection;
    private readonly Dictionary<long,MeshInstance3D> _workSignals=[];
    public void ShowRoadWorkEffects(PlayerView view)
    {
        var works=view.Roads?.OwnWorks.Where(w=>w.Batch is not null).ToArray()??[];
        foreach(var w in works)
        {
            var batch=w.Batch!;
            if(!_workSignals.TryGetValue(w.VehicleId,out var signal))
            {
                signal=new(){Name="RoadWorkSignal_"+w.VehicleId,Mesh=new CylinderMesh{TopRadius=.04f,BottomRadius=.14f,Height=.35f},MaterialOverride=new StandardMaterial3D{AlbedoColor=new("eea52a")}};
                AddChild(signal);_workSignals.Add(w.VehicleId,signal);
            }
            // Animation advances only with actual accumulated Core work; pauses freeze it.
            signal.Position=new(batch.Cell.X+.34f,.22f+(batch.Work%3)*.035f,batch.Cell.Z+.34f);
            signal.Rotation=new(0,(float)(batch.Work%16)*Mathf.Pi/8,0);
        }
        foreach(var id in _workSignals.Keys.Where(id=>!works.Any(w=>w.VehicleId==id)).ToArray())
        {_workSignals[id].QueueFree();_workSignals.Remove(id);}
    }
    public void ShowRoadSelection(Cell? cell)
    {
        if(cell is null){if(_roadSelection is not null){_roadSelection.QueueFree();_roadSelection=null;}return;}
        if(_roadSelection is null){_roadSelection=RoadTile(cell.Value,new(.30f,.88f,.55f,.65f),.96f,.09f);_roadSelection.Name="SelectedRoadWorkCell";}
        _roadSelection.Position=new(cell.Value.X,.09f,cell.Value.Z);
    }
    private readonly Dictionary<Cell,(int Signature,MeshInstance3D Mesh)> _roadSurfaces=[];
    private readonly Dictionary<string,(int Signature,MeshInstance3D Mesh)> _roadDetours=[];
    private static readonly Cell[] RoadDirections=[new(1,0),new(0,1),new(-1,0),new(0,-1)];
    private static int ConnectionMask(Cell c,HashSet<Cell> cells)
    {int mask=0;for(int n=0;n<4;n++)if(cells.Contains(new(c.X+RoadDirections[n].X,c.Z+RoadDirections[n].Z)))mask|=1<<n;return mask;}
    // Четыре смежные дорожные клетки образуют общую площадку, например
    // карман разъезда. Заполняем углы только внутри фактического полотна.
    private static int SharedCorners(Cell cell,int mask,HashSet<Cell> roads)
    {
        int corners=0;
        for(int i=0;i<4;i++)
        {
            int j=(i+1)%4;
            if((mask&(1<<i))==0 || (mask&(1<<j))==0)continue;
            var a=RoadDirections[i];
            var b=RoadDirections[j];
            if(roads.Contains(new(cell.X+a.X+b.X,cell.Z+a.Z+b.Z)))corners|=1<<i;
        }
        return corners;
    }
    private void ShowIndividualRoads(PresentationFrame frame)
    {
        var cells=frame.RoadCells.Select(c=>c.Cell).ToHashSet();
        foreach(var cell in _roadSurfaces.Keys.Where(c=>!cells.Contains(c)).ToArray()){_roadSurfaces[cell].Mesh.QueueFree();_roadSurfaces.Remove(cell);}
        // На новой карте в исходном оформлении те же широкие разъезды.
        // В старых картах и в 1.0 остаётся прежняя форма дорожных клеток.
        bool bays=WorldSkins.Look==null && frame.Layout?.SourceId==PlayMaps.LongTractV2ScenarioId;
        foreach(var road in frame.RoadCells)
        {
            int mask=ConnectionMask(road.Cell,cells);
            int shared=bays?SharedCorners(road.Cell,mask,cells):0;
            int signature=road.Level*16+mask+shared*256+(road.OldRoad?4096:0);
            if(_roadSurfaces.TryGetValue(road.Cell,out var old)&&old.Signature==signature)continue;
            old.Mesh?.QueueFree();
            var color=WorldSkins.Look?.Road(road.Level) ?? road.Level switch{1=>new Color(.46f,.35f,.22f),2=>new Color(.29f,.30f,.30f),_=>new Color(.16f,.19f,.23f)};
            var mesh=ConnectedRoad(road.Cell,mask,color,.45f,.026f,road.Level==1&&!road.OldRoad,shared,road.OldRoad);
            mesh.Name=$"Road_{road.Cell.X}_{road.Cell.Z}_{road.Level}";_roadSurfaces[road.Cell]=(signature,mesh);
        }
    }

    private readonly record struct RoadPart(Cell Cell,int Level,int Mask,int Shared,bool OldRoad);
    private readonly Dictionary<Cell,(RoadPart[] Parts,MeshInstance3D Mesh)> _roadGroups=[];
    private (Cell Cell,int Level,bool OldRoad)[] _paved=[];

    // На длинном тракте несколько сотен клеток. На одном материале рисуем
    // сразу весь видимый фрагмент, при ремонте меняется его часть и стыки.
    private void ShowRoadGroups(PresentationFrame frame,WorldLook look)
    {
        bool changed=_paved.Length!=frame.RoadCells.Length;
        for(int i=0;!changed&&i<_paved.Length;i++)
        {
            var road=frame.RoadCells[i];
            changed=_paved[i]!=(road.Cell,road.Level,road.OldRoad);
        }
        if(!changed)return;
        _paved=frame.RoadCells.Select(r=>(r.Cell,r.Level,r.OldRoad)).ToArray();
        var cells=_paved.Select(r=>r.Cell).ToHashSet();
        var obsolete=_roadGroups.Keys.ToHashSet();
        foreach(var group in _paved.GroupBy(r=>new Cell(r.Cell.X/8,r.Cell.Z/8)))
        {
            var key=group.Key;
            obsolete.Remove(key);
            var parts=group.Select(r=>
            {
                int mask=ConnectionMask(r.Cell,cells);
                return new RoadPart(r.Cell,r.Level,mask,SharedCorners(r.Cell,mask,cells),r.OldRoad);
            }).ToArray();
            if(_roadGroups.TryGetValue(key,out var old))
            {
                if(parts.AsSpan().SequenceEqual(old.Parts))continue;
                RemoveChild(old.Mesh);
                old.Mesh.QueueFree();
            }
            using var batch=new SurfaceTool();
            batch.Begin(Mesh.PrimitiveType.Triangles);
            foreach(var r in parts)
                PaintRoad(batch,new(r.Cell.X,0,r.Cell.Z),r.Cell,r.Mask,look.Road(r.Level),.45f,r.Level==1&&!r.OldRoad,r.Shared,r.OldRoad);
            var surface=new MeshInstance3D
            {
                Name=$"Roads_{key.X}_{key.Z}",Position=new(0,.026f,0),Mesh=batch.Commit(),
                MaterialOverride=_roadMaterial,CastShadow=GeometryInstance3D.ShadowCastingSetting.Off
            };
            AddChild(surface);
            _roadGroups[key]=(parts,surface);
        }
        foreach(var key in obsolete)
        {
            var mesh=_roadGroups[key].Mesh;
            RemoveChild(mesh);
            mesh.QueueFree();
            _roadGroups.Remove(key);
        }
    }

    private void ShowRoads(PresentationFrame frame)
    {
        if(WorldSkins.Nature!=null && WorldSkins.Look is {} look)ShowRoadGroups(frame,look);
        else ShowIndividualRoads(frame);
        var active=new HashSet<string>();
        foreach(var bypass in frame.Bypasses)
        {
            for(int n=0;n<bypass.Path.Length;n++)
            {
                var cell=bypass.Path[n];int mask=0;
                // Only the declared path connects: nearby unrelated roads cannot invent a shortcut.
                foreach(int neighbor in new[]{n-1,n+1})if(neighbor>=0&&neighbor<bypass.Path.Length)
                {var other=bypass.Path[neighbor];int direction=Array.IndexOf(RoadDirections,new Cell(other.X-cell.X,other.Z-cell.Z));if(direction>=0)mask|=1<<direction;}
                string key=$"{bypass.VehicleId}_{cell.X}_{cell.Z}";active.Add(key);int signature=mask+(bypass.Closing?16:0);
                if(_roadDetours.TryGetValue(key,out var old)&&old.Signature==signature)continue;old.Mesh?.QueueFree();
                _roadDetours[key]=(signature,ConnectedRoad(cell,mask,WorldSkins.Look?.Road(bypass.Closing?-1:0) ?? (bypass.Closing?new(.55f,.38f,.17f):new Color(.67f,.46f,.22f)),.35f,.05f,true));
            }
            string work=$"work_{bypass.VehicleId}";active.Add(work);
            if(!_roadDetours.ContainsKey(work))_roadDetours[work]=(0,RoadTile(bypass.WorkCell,WorldSkins.Look?.Road(-2) ?? new(.75f,.19f,.07f),.9f,.06f));
        }
        foreach(var key in _roadDetours.Keys.Where(k=>!active.Contains(k)).ToArray()){_roadDetours[key].Mesh.QueueFree();_roadDetours.Remove(key);}
    }
    private readonly StandardMaterial3D _roadMaterial=new(){VertexColorUseAsAlbedo=true,Roughness=1,CullMode=BaseMaterial3D.CullModeEnum.Disabled};
    private MeshInstance3D ConnectedRoad(Cell cell,int mask,Color earth,float halfWidth,float y,bool ruts,int shared=0,bool oldRoad=false)
    {
        using var mesh=new SurfaceTool();mesh.Begin(Mesh.PrimitiveType.Triangles);
        PaintRoad(mesh,Vector3.Zero,cell,mask,earth,halfWidth,ruts,shared,oldRoad);
        var node=new MeshInstance3D{Position=new(cell.X,y,cell.Z),Mesh=mesh.Commit(),MaterialOverride=_roadMaterial};
        AddChild(node);return node;
    }

    private static void PaintRoad(SurfaceTool mesh,Vector3 offset,Cell cell,int mask,Color earth,float halfWidth,bool ruts,int shared,bool oldRoad)
    {
        // Серый заполнитель, сквозь который местами проступает цвет грунта конкретного набора.
        int variant=(cell.X*37+cell.Z*17)%11;
        if(oldRoad)earth=new Color("a29a8c").Lerp(earth,.12f).Darkened(.012f*(variant%3));
        void Triangle(Vector3 a,Vector3 b,Vector3 c,Color color,bool fade=false)
        {foreach(var v in WorldSkins.Look==null ? new[]{a,c,b} : new[]{a,b,c}){var tone=fade?earth.Lerp(color,Mathf.SmoothStep(0,1,Mathf.Clamp((new Vector2(v.X,v.Z).Length()-.22f)/.25f,0,1))):color;mesh.SetColor(tone);mesh.SetNormal(Vector3.Up);mesh.AddVertex(v+offset);}}
        Vector3 Normal(Vector3[] points,int n)
        {
            var p=points[n];var axis=(points[Math.Min(n+1,points.Length-1)]-points[Math.Max(0,n-1)]).Normalized();
            if(Mathf.Abs(Mathf.Abs(p.X)-.5f)<.0001f&&Mathf.Abs(p.Z)<.001f)axis=new(Mathf.Sign(axis.X),0,0);
            if(Mathf.Abs(Mathf.Abs(p.Z)-.5f)<.0001f&&Mathf.Abs(p.X)<.001f)axis=new(0,0,Mathf.Sign(axis.Z));
            return new(-axis.Z,0,axis.X);
        }
        void Ribbon(Vector3[] points,float width,Color color,bool rough=false,bool fade=false)
        {
            for(int i=0;i<points.Length-1;i++)
            {
                var p=points[i];var q=points[i+1];var normal=Normal(points,i);var nextNormal=Normal(points,i+1);
                float Edge(Vector3 v)=>rough?.016f*Mathf.Sin((v.X+cell.X)*7.13f+(v.Z+cell.Z)*5.37f):0;
                var a=p+normal*(width+Edge(p));var b=p-normal*(width+Edge(p));var c=q+nextNormal*(width+Edge(q));var d=q-nextNormal*(width+Edge(q));
                Triangle(a,b,c,color,fade);Triangle(b,d,c,color,fade);
            }
        }
        var paths=new List<Vector3[]>();int[] directions=Enumerable.Range(0,4).Where(n=>(mask&(1<<n))!=0).ToArray();
        Vector3 Edge(int n)=>new(RoadDirections[n].X*.5f,0,RoadDirections[n].Z*.5f);
        for(int i=0;i<4;i++)
        {
            if((shared&(1<<i))==0)continue;
            var shift=Vector3.Up*.001f;
            var a=Edge(i);
            var b=Edge((i+1)%4);
            Triangle(shift,shift+a,shift+a+b,earth);
            Triangle(shift,shift+a+b,shift+b,earth);
        }
        if(directions.Length==2&&(directions[0]+2)%4!=directions[1])
        {
            var a=Edge(directions[0]);var b=Edge(directions[1]);var center=a+b;var points=new Vector3[13];
            float angle=Mathf.Atan2(a.Z-center.Z,a.X-center.X),end=Mathf.Atan2(b.Z-center.Z,b.X-center.X),delta=Mathf.Wrap(end-angle,-Mathf.Pi,Mathf.Pi);
            for(int n=0;n<points.Length;n++){float t=angle+delta*n/(points.Length-1);points[n]=center+new Vector3(Mathf.Cos(t)*.5f,0,Mathf.Sin(t)*.5f);}
            paths.Add(points);
        }
        else
        {
            if(directions.Length==0)directions=[0,2];
            if(directions.Contains(0)&&directions.Contains(2))paths.Add([Edge(2),Vector3.Zero,Edge(0)]);
            if(directions.Contains(1)&&directions.Contains(3))paths.Add([Edge(3),Vector3.Zero,Edge(1)]);
            foreach(int n in directions)if(!directions.Contains((n+2)%4))paths.Add([Vector3.Zero,Edge(n)]);
        }
        // Continuous shoulders and surface share exact neighbour endpoints; no per-cell border mesh.
        foreach(var path in paths)Ribbon(path,halfWidth+.025f,WorldSkins.Look?.Road(-3) ?? earth.Darkened(.09f),true);
        foreach(var path in paths)Ribbon(path.Select(p=>p+new Vector3(0,.002f,0)).ToArray(),halfWidth,earth,true);
        if(oldRoad)
        {
            // Следы колёс сходят на нет на развилках. Латка и трещина остаются внутри полотна даже на повороте.
            foreach(var path in paths)
            {
                for(int side=-1;side<=1;side+=2)
                {
                    var wear=path.Select((p,i)=>p+Normal(path,i)*(.18f*side)+Vector3.Up*.003f).ToArray();
                    Ribbon(wear,.052f,earth.Lightened(.11f),fade:directions.Length>=3);
                }
            }
            if(variant%4==0)
            {
                var repair=earth.Darkened(.16f);
                var a=new Vector3(-.26f,.005f,-.08f);var b=new Vector3(.13f,.005f,-.12f);
                var c=new Vector3(-.19f,.005f,.17f);var d=new Vector3(.16f,.005f,.12f);
                Triangle(a,b,c,repair);Triangle(b,d,c,repair);
            }
            if(variant is 1 or 5 or 7)
            {
                float side=variant==7?-1:1;
                Vector3 At(float x,float z)=>new(x*side,.006f,z);
                Ribbon([At(-.21f,-.24f),At(-.12f,-.03f),At(.03f,-.06f),At(.11f,.22f)],.011f,earth.Darkened(.35f));
                Ribbon([At(-.12f,-.03f),At(-.25f,.10f)],.007f,earth.Darkened(.22f));
            }
        }
        if(ruts)foreach(var path in paths)
        {
            if(shared!=0 && path.Length!=3)continue;
            // Junction tracks fade into a common worn centre, rather than changing direction at a tile seam.
            for(int side=-1;side<=1;side+=2)
            {
                var track=new Vector3[path.Length];
                for(int n=0;n<path.Length;n++)
                {track[n]=path[n]+Normal(path,n)*(side*.16f)+new Vector3(0,.005f,0);}
                Ribbon(track,.038f,earth.Darkened(WorldSkins.Look==null?.24f:.095f),fade:directions.Length>=3);
            }
        }
    }
    private MeshInstance3D RoadTile(Cell cell,Color color,float width,float height)
    {
        var node=new MeshInstance3D{Position=new(cell.X,height,cell.Z),Mesh=new BoxMesh{Size=new(width,.018f,width)},MaterialOverride=new StandardMaterial3D{AlbedoColor=color,Roughness=1}};AddChild(node);return node;
    }
}
