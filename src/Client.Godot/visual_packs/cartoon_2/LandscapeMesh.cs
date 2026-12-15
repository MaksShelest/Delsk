using Godot;

internal sealed partial class Countryside
{
    private static readonly Vector3 Up = Vector3.Up;
    private static readonly Color Bark = new("80513a"), Cream = new("f7e3b2");
    internal static readonly StandardMaterial3D Paint = new()
    {
        VertexColorUseAsAlbedo = true, Roughness = .94f, MetallicSpecular = .1f
    };

    private static Vector3 Radial(float angle) => new(Mathf.Cos(angle),0,Mathf.Sin(angle));

    // Варьируем форму внутри конечного набора мешей, независимо от порядка их создания.
    internal static float Noise(int index)
    {
        uint n=unchecked((uint)index*2654435761U);
        n=unchecked((n^(n>>15))*2246822519U);
        return (n&65535)/32767.5f-1;
    }

    private static Vector3[] Ring(Vector3 center,float rx,float rz,int count,int seed,
        float irregularity=.12f,float uneven=0)
    {
        var rim=new Vector3[count];
        for(int i=0;i<count;i++)
        {
            float angle=Mathf.Tau*i/count+seed*.267f;
            float radius=1+Noise(seed+i*3)*irregularity;
            rim[i]=center+new Vector3(Mathf.Cos(angle)*rx*radius,Noise(seed+i*3+1)*uneven,Mathf.Sin(angle)*rz*radius);
        }
        return rim;
    }

    // Два набора индексов на общей поверхности и одном материале.
    // Detail передаёт грани только на ближний план, Distant — только на дальний.
    // Оба выключены — треугольник нужен всегда.
    internal sealed class Shape
    {
        private readonly List<Vector3> _points=[], _normals=[];
        private readonly List<Color> _colors=[];
        private readonly List<int> _all=[], _far=[];
        public bool Detail { get; set; }
        public bool Distant { get; set; }
        public bool Empty => _points.Count==0;

        public ArrayMesh Build()
        {
            using var arrays=new Godot.Collections.Array();
            arrays.Resize((int)Mesh.ArrayType.Max);
            arrays[(int)Mesh.ArrayType.Vertex]=_points.ToArray();
            arrays[(int)Mesh.ArrayType.Normal]=_normals.ToArray();
            arrays[(int)Mesh.ArrayType.Color]=_colors.ToArray();
            arrays[(int)Mesh.ArrayType.Index]=_all.ToArray();
            using var lods=new Godot.Collections.Dictionary();
            if(_far.Count>0 && _far.Count<_all.Count)lods[.011f]=_far.ToArray();
            var mesh=new ArrayMesh();
            mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,null,lods);
            mesh.SurfaceSetMaterial(0,Paint);
            return mesh;
        }

        public int Vertex(Vector3 point,Vector3 normal,Color color)
        {
            _points.Add(point);
            _normals.Add(normal);
            _colors.Add(color);
            return _points.Count-1;
        }

        public void Connect(int a,int b,int c)
        {
            var n=(_points[b]-_points[a]).Cross(_points[c]-_points[a]);
            if(n.LengthSquared()<1e-16f)return;
            if(n.Dot(_normals[a]+_normals[b]+_normals[c])>0)(b,c)=(c,b);
            if(!Distant){_all.Add(a);_all.Add(b);_all.Add(c);}
            if(!Detail){_far.Add(a);_far.Add(b);_far.Add(c);}
        }

        public void Face(Vector3 a,Vector3 b,Vector3 c,Color color,Vector3 outside)
        {
            var normal=(b-a).Cross(c-a).Normalized();
            if(normal.Dot(outside)<0)normal=-normal;
            Connect(Vertex(a,normal,color),Vertex(b,normal,color),Vertex(c,normal,color));
        }

        public void Quad(Vector3 a,Vector3 b,Vector3 c,Vector3 d,Color color,Vector3 outside)
        {
            var n=(c-a).Cross(d-b).Normalized();
            if(n.Dot(outside)<0)n=-n;
            int first=Vertex(a,n,color);
            Vertex(b,n,color);Vertex(c,n,color);Vertex(d,n,color);
            Connect(first,first+1,first+2);
            Connect(first,first+2,first+3);
        }

        public void Cap(Vector3[] rim,Vector3 center,Color color,Vector3 outside)
        {
            for(int i=0;i<rim.Length;i++)
                Face(center,rim[i],rim[(i+1)%rim.Length],color,outside);
        }

        public void Patch(Vector3 center,float rx,float rz,Color color,int seed)
        {
            var rim=Ring(center,rx,rz,8,seed,.19f);
            int start=Vertex(center,Up,color);
            foreach(var p in rim)Vertex(p,Up,color);
            for(int i=0;i<rim.Length;i++)Connect(start,start+1+i,start+1+(i+1)%rim.Length);
        }

        public void Band(Vector3[] low,Vector3[] high,Vector3 center,Color color,float texture=.06f)
        {
            for(int i=0;i<low.Length;i++)
            {
                int j=(i+1)%low.Length;
                var outward=(low[i]+low[j]+high[i]+high[j])*.25f-center;
                Quad(low[i],low[j],high[j],high[i],color.Darkened(texture*Mathf.Abs(Noise(i+12))),outward);
            }
        }

        // Изменяющееся сечение для веток, комлей и брусков. Ось лежит между центрами срезов.
        public void Limb(Vector3 from,Vector3 to,float start,float end,Color color,int sides=5,bool caps=false)
        {
            var axis=(to-from).Normalized();
            var tangent=axis.Cross(Mathf.Abs(axis.Y)>.95f?Vector3.Right:Up).Normalized();
            var side=axis.Cross(tangent);
            var low=new Vector3[sides];
            var high=new Vector3[sides];
            for(int i=0;i<sides;i++)
            {
                float a=Mathf.Tau*(i+.5f)/sides;
                var r=tangent*Mathf.Cos(a)+side*Mathf.Sin(a);
                low[i]=from+r*start;
                high[i]=to+r*end;
            }
            Band(low,high,(from+to)/2,color);
            if(!caps)return;
            Cap(high,to,color.Lightened(.11f),axis);
            Cap(low,from,color,-axis);
        }
    }
}
