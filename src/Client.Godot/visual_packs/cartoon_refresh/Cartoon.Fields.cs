using Godot;
using Simulation.Hosting;

public static partial class WorldArt
{
    internal sealed partial class Cartoon
    {
        internal override Node3D Resource(PresentationMarker marker)
        {
            var root=Root();
            string item=marker.Label,state=StateOf(marker);
            bool empty=marker.Kind=="resource-depleted" || marker.ResourceStock<=0;
            bool sparse=marker.ResourceSparse;
            bool young=state.Contains("Young",StringComparison.Ordinal);
            int variant=(int)(WorldArtScatter.Mix(MapKey,marker.X,marker.Z,item,0)%4);
            var model=Mesh($"{item}:{state}:{empty}:{sparse}:{variant}",p=>{
                if(item is "grain" or "beet")
                {
                    p.Box(new(0,0,0),new(.994f,.026f,.994f),new("a97447"));
                    for(int i=-2;i<=2;i++)
                    {
                        float x=i*.187f;
                        p.Box(new(x,.019f,0),new(.159f,.023f,.947f),new("bd8a55"));
                        if(empty || sparse && i%2!=0)continue;
                        for(int j=-2;j<=2;j++)
                        {
                            float z=.176f*j;
                            int n=(i+2+3*(j+2)+variant)%4;
                            if(item=="grain")
                            {
                                float h=.16f+n*.023f;
                                p.Box(new(x,h*.5f,z),new(.082f,h,.086f),new("c48636"),new(0,4*n,4-n*3));
                                p.Sphere(new(x,h,z),new(.089f,.106f,.1f),n%2==0?Gold:new("f7ce57"),5,3);
                            }
                            else
                            {
                                p.Sphere(new(x,.053f,z),new(.081f,.077f,.081f),new("b54266"),6,3);
                                foreach(int s in Sides)
                                    p.Sphere(new(x+.044f*s,.135f,z),new(.05f,.062f+n*.009f,.056f),s<0?Pine:new("7db24d"),5,3);
                            }
                        }
                    }
                }
                else if(item=="milk")
                {
                    p.Box(new(0,0,0),new(.992f,.022f,.992f),new("99bf60"));
                    if(!empty)
                    {
                        Cow(p,new(-.14f,.02f,90+variant*21,.76f,0,0,0),true);
                        if(!sparse)Cow(p,new(.21f,-.15f,-20,.67f,0,1,1),true);
                    }
                    Shrub(p,new(-.34f,.01f,.37f),.51f);
                }
                else if(item=="wood")
                {
                    for(int n=0;n<(sparse?2:4);n++)
                    {
                        float angle=(n*1.63f+variant*.64f);
                        var at=new Vector3(Mathf.Cos(angle),0,Mathf.Sin(angle))*.312f;
                        float size=(young?.58f:1)*(.84f+.084f*((variant+n)%4));
                        p.Sphere(at,new(.205f,.022f,.18f),new("658846"));
                        p.Cylinder(at+Vector3.Up*(empty?.056f:.212f*size),.061f,empty?.112f:.42f*size,Oak,Vector3.Up);
                        if(empty)
                        {
                            p.Cylinder(at+Vector3.Up*.114f,.049f,.009f,new("dba767"),Vector3.Up);
                            continue;
                        }
                        var top=at+Vector3.Up*(.54f*size);
                        p.Sphere(top,new Vector3(.247f,.325f,.238f)*size,n%2==0?new("367457"):new("589449"),8,5);
                        p.Sphere(top+new Vector3(.093f,.184f,0)*size,new Vector3(.18f,.218f,.171f)*size,n%2==0?new("539252"):new("84b048"));
                        p.Sphere(top+new Vector3(-.133f,.02f,.069f)*size,new Vector3(.175f,.184f,.183f)*size,new("69a34e"));
                    }
                }
                else
                {
                    bool sand=item=="sand";
                    Color vein=new(item switch {"iron_ore"=>"817174","copper_ore"=>"c96f42","sand"=>"e8bd70",_=>"959c99"});
                    p.Sphere(new(0,-.013f,0),new(.501f,.066f,.459f),sand?new("ce9a5c"):new("a18f77"),10);
                    for(int i=0;i<(state=="thin"?3:6);i++)
                    {
                        float a=i*2.39f+variant;
                        var at=new Vector3(Mathf.Cos(a),0,Mathf.Sin(a))*(i==0?0:.299f);
                        float h=empty?.031f:i==0?.291f:.146f+(i%3)*.035f;
                        p.Sphere(at+Vector3.Up*h*.42f,new(i==0?.244f:.192f,h,.18f),
                            i%2==0?vein:vein.Lightened(.146f),sand?8:5,sand?5:3);
                        if(!empty && item is "iron_ore" or "copper_ore")
                            p.Box(at+Vector3.Up*(h*1.21f),new(.128f,.081f,.131f),item=="iron_ore"?Ink:new("5b9e8a"),new(20,a*54,25));
                    }
                }
            });
            model.Position=Vector3.Up*.061f;
            root.SetMeta("resource_item",item);
            root.SetMeta("resource_state",state);
            root.AddChild(model);
            return root;
        }
    }
}
