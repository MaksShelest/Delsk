using Godot;
using Simulation.Hosting;

public static partial class WorldSkins
{
    static partial void RegisterNature(ref WorldNature? nature)
    {
        if(Farm.Ready)nature=new Countryside();
    }
}

internal sealed partial class Countryside : WorldNature
{
    private readonly Dictionary<(string Item,int State,int Variant),Mesh> _tiles=[];

    // Это только ступени видимого остатка. В мире нет возраста растений,
    // отдельных стадий вегетации, сорта ржи или поголовья животных.
    internal override int State(PresentationMarker marker)
    {
        bool empty=marker.Kind=="resource-depleted"||marker.ResourceStock<=0;
        double share=empty?0:marker.ResourceStock/(double)Math.Max(1,marker.ResourceCapacity);
        bool thin=marker.ResourceSparse;
        return marker.Label switch
        {
            "wood" => (empty?0:share<.5?2:4)+(thin?1:0),
            "grain" or "beet" => empty?0:share<.25?1:share<.5?2:thin||share<.75?4:3,
            _ => empty?0:thin||share<.5?1:2
        };
    }

    internal override Node3D Resource(PresentationMarker marker)
    {
        int state=State(marker);
        string item=marker.Label;
        uint key=WorldArtScatter.Mix(WorldArt.MapKey,marker.X,marker.Z,item,0);
        int variant=(int)(key%4);
        if(item is "beet" or "grain")variant=(int)(key%3);
        if(!_tiles.TryGetValue((item,state,variant),out var mesh))
        {
            mesh=Build(item,state,variant);
            _tiles.Add((item,state,variant),mesh);
        }
        var root=new Node3D{Name="Appearance"};
        root.SetMeta("skin_set",AppearancePreferences.Cartoon2);
        root.SetMeta("resource_item",item);
        root.SetMeta("resource_state",state.ToString());
        var tile=new MeshInstance3D{Name="Body",Mesh=mesh,Position=Up*.061f};
        root.AddChild(tile);
        if(item=="milk")
        {
            for(int i=0;i<state;i++)
            {
                // Две неперекрывающиеся полосы по Z. Даже при повороте на 15°
                // полуглубина габарита коровы меньше 0,21, включая уши и хвост.
                float sign=i==0?1:-1;
                float angle=-15f+6f*((variant+i)%3)+(i==1?180:0);
                if(variant==3)angle+=180;
                var cow=new MeshInstance3D
                {
                    Name="Cow"+i,Mesh=Farm.Cow((variant+i)%3),RotationDegrees=new(0,angle,0),
                    Position=new(-.076f*sign,.0025f,state==1?.04f:.215f*sign),
                    Scale=Vector3.One*(i==0?1:.934f)
                };
                tile.AddChild(cow);
            }
        }
        return root;
    }

    private static Mesh Build(string item,int state,int variant)
    {
        if(item is "grain" or "beet")return Farm.Crop(item,state,variant);
        var p=new Shape();
        switch(item)
        {
            case "wood":Grove(p,state,variant);break;
            case "milk":Pasture(p,state,variant);break;
            case "sand":Sand(p,state,variant);break;
            default:Quarry(p,item,state,variant);break;
        }
        return p.Build();
    }

    private static void Pasture(Shape p,int cows,int variant)
    {
        var field=new Color("8aac57");
        p.Quad(new(-.5f,0,-.5f),new(.5f,0,-.5f),new(.5f,0,.5f),new(-.5f,0,.5f),field,Up);
        p.Patch(new(-.082f,.001f,.23f),.28f,.18f,new("a9af55"),variant+1);
        p.Patch(new(.17f,.001f,-.21f),.23f,.16f,new("799c4b"),variant+3);
        for(int i=0;i<cows;i++)
        {
            float sign=i==0?1:-1;
            p.Patch(new(-.076f*sign,.003f,cows==1?.04f:.215f*sign),.188f,.093f,new("738f44"),i+7);
        }
        p.Detail=true;
        for(int i=0;i<13;i++)
        {
            var edge=Radial(i*2.39f+.17f*variant);
            edge*=.412f/Mathf.Max(Mathf.Abs(edge.X),Mathf.Abs(edge.Z));
            Tuft(p,edge,.048f+.017f*Noise(i+12),variant+i,i%4==0);
        }
    }

    private ArrayMesh? _cart;
    internal override Node3D Handcart()=>new MeshInstance3D
    {
        Name="Handcart",Mesh=_cart??=WorldArt.CartoonHandcart()
    };
}

public static partial class WorldArt
{
    // Короб из досок, стянутый накладками. Рукоять проходит позади спины.
    internal static ArrayMesh CartoonHandcart()
    {
        var p=new Pen(true);
        var timber=new Color("c27a3c");
        var trim=new Color("e6ad60");
        var steel=new Color("36565a");
        p.Box(new(0,.085f,0),new(.178f,.031f,.249f),steel);
        p.Cylinder(new(0,.078f,.02f),.017f,.286f,steel,Vector3.Right);
        for(int slat=-2;slat<=2;slat++)
            p.Box(new(slat*.042f,.104f,0),new(.041f,.016f,.255f),timber);
        foreach(int s in new[]{-1,1})
        {
            for(int i=0;i<2;i++)
            {
                p.Box(new(s*.1f,.128f+i*.039f,0),new(.014f,.037f,.247f),i==0?timber:trim);
                p.Box(new(0,.128f+i*.039f,s*.117f),new(.19f,.037f,.014f),i==0?timber:trim);
            }
            foreach(int end in new[]{-1,1})
                p.Box(new(s*.101f,.143f,end*.108f),new(.023f,.093f,.021f),steel);
            p.Box(new(s*.101f,.189f,0),new(.024f,.013f,.257f),timber);
            var axle=new Vector3(s*.129f,.078f,.02f);
            p.Cylinder(axle,.078f,.028f,new("293439"),Vector3.Right,14);
            p.Cylinder(axle,.061f,.029f,trim,Vector3.Right,14);
            p.Cylinder(axle,.052f,.03f,steel,Vector3.Right,14);
            for(int n=0;n<4;n++)p.Box(axle,new(.032f,.009f,.112f),trim,new(n*45,0,0));
            p.Cylinder(axle,.02f,.041f,timber,Vector3.Right);
            p.Box(new(s*.073f,.133f,-.149f),new(.015f,.014f,.203f),steel,new(26,0,0));
        }
        p.Cylinder(new(0,.177f,-.241f),.013f,.211f,trim,Vector3.Right);
        return p.Build()!;
    }
}
