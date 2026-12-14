using Godot;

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
                (7,9,0),(13,17,2),(11,34,1),(32,7,2),(32,20,1),(32,28,2),(33,39,0),
                (42,15,0),(42,28,0),(42,35,1),(48,20,2),(63,9,1),(63,20,0),(64,30,2),
                (72,16,2),(72,28,1),(70,40,0),(105,7,2),(106,40,1),(115,39,0)
            })
                if (variant == i) ground.AddChild(new MeshInstance3D
                {
                    Mesh = mesh, Position = new(x,0,z), CastShadow = GeometryInstance3D.ShadowCastingSetting.Off
                });
        }
    }
}
