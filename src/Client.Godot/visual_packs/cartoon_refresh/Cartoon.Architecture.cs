using Godot;
using Simulation.Core;
using Simulation.Hosting;

public static partial class WorldArt
{
    internal sealed partial class Cartoon
    {
        private static void Roof(Pen p,Vector3 at,float w,float d,float rise,Color tile)
        {
            float ridge=Mathf.Max(0,w-d*.72f)*.5f;
            p.Box(at,new(w,.066f,d),Oak);
            p.Box(at+Vector3.Up*.039f,new(w+.018f,.052f,d+.018f),tile);
            at.Y+=.06f;
            foreach(int s in Sides)
            {
                Vector3 a=at+new Vector3(-w/2,0,s*d/2), b=at+new Vector3(w/2,0,s*d/2);
                Vector3 l=at+new Vector3(-ridge,rise,0),r=at+new Vector3(ridge,rise,0);
                p.Panel(a,l,b,tile,Vector3.Up);
                if(ridge>0)p.Panel(l,r,b,tile,Vector3.Up);
                p.Panel(at+new Vector3(s*w/2,0,-d/2),at+new Vector3(s*w/2,0,d/2),s<0?l:r,tile.Darkened(.085f),Vector3.Up);
                foreach(int side in Sides)
                {
                    var corner=side<0?a:b;
                    var peak=side<0?l:r;
                    var axis=peak-corner;
                    p.Cylinder((peak+corner)*.5f,.024f,axis.Length(),tile.Lightened(.11f),axis,6);
                }
            }
            p.Cylinder(at+Vector3.Up*rise,.04f,2*ridge+.06f,tile.Lightened(.12f),Vector3.Right);
        }

        private static void Window(Pen p,Vector3 at,float w,float h,bool side=false)
        {
            Vector3 Size(float x,float y,float z)=>side?new(z,y,x):new(x,y,z);
            p.Box(at,Size(w+.07f,h+.065f,.045f),Cream);
            p.Box(at,Size(w,h,.06f),Glass);
            p.Box(at,Size(w,.025f,.075f),Cream);
            p.Box(at,Size(.023f,h,.075f),Cream);
            p.Box(at-Vector3.Up*(h*.5f+.036f),Size(w+.12f,.048f,.104f),Oak);
        }

        private static void Clock(Pen p, Vector3 at, Color roof)
        {
            p.Box(at,new(.56f,.68f,.56f),new("ffdc91"));
            foreach(int s in Sides)
            {
                p.Box(at+new Vector3(s*.253f,0,0),new(.048f,.68f,.57f),Cream);
                p.Cylinder(at+Vector3.Back*(s*.29f),.201f,.036f,Oak,Vector3.Back,16);
                p.Cylinder(at+Vector3.Back*(s*.31f),.174f,.026f,Cream,Vector3.Back,16);
                p.Box(at+new Vector3(0,.056f,s*.33f),new(.023f,.132f,.022f),Ink);
                p.Box(at+new Vector3(.045f*s,-.022f,s*.33f),new(.124f,.025f,.021f),Ink,new(0,0,-25*s));
                Window(p,at+new Vector3(s*.28f,.01f,0),.17f,.25f,true);
            }
            Roof(p,at+Vector3.Up*.33f,.71f,.71f,.34f,roof);
            p.Cylinder(at+Vector3.Up*.87f,.019f,.3f,Gold,Vector3.Up);
            p.Sphere(at+Vector3.Up*1.04f,new(.05f,.05f,.05f),Gold);
            p.Box(at+new Vector3(.15f,.91f,0),new(.28f,.14f,.02f),Clay);
        }

        private static void House(Pen p,string type,int level,float door=0)
        {
            bool hall=type=="town_hall", mill=type is "sawmill" or "woodworking";
            Color roof=type switch
            {
                "town_hall"=>new("317779"), "materials"=>new("bd7738"), "dairy"=>new("528ca5"),
                "machinery"=>new("3b7286"), "metallurgy"=>new("574959"), "confectionery"=>new("b6546f"),
                "sugar-factory"=>new("789493"), "shop"=>new("ba4655"), _=>mill?new("467656"):Clay
            };
            Color wall=hall?new("ffda96"):mill?new("d18a52"):new("ffce88");
            if(type is "terminal" or "dealership")
            {
                bool freight=type=="terminal";
                wall=freight?new("b97048"):new("f2b74e");
                p.Box(new(0,.35f,0),new(1.48f,.7f,1.10f),wall);
                p.Box(new(0,.07f,0),new(1.53f,.14f,1.14f),Ink);
                p.Box(new(0,.68f,0),new(1.63f,.12f,1.24f),Ink);
                p.Box(new(0,.778f,0),new(1.58f,.077f,1.18f),freight?Clay:Gold);
                foreach(int side in Sides)
                {
                    Window(p,new(.74f*side,.36f,0),.7f,.36f,true);
                    Window(p,new(.38f*side,.36f,-.55f),.42f,.34f);
                    if(!freight)Window(p,new(.37f*side,.36f,.55f),.61f,.48f);
                    else
                    {
                        p.Box(new(.37f*side,.315f,.565f),new(.6f,.63f,.05f),Ink);
                        for(int i=1;i<=5;i++)
                            p.Box(new(.37f*side,.1f*i,.598f),new(.55f,.08f,.026f),new("899f9b"));
                    }
                }
                if(freight)
                {
                    for(int i=0;i<3;i++)
                        p.Box(new(-.47f+i*.47f,.865f,0),new(.25f,.095f,.83f),Glass,new(0,0,9));
                    p.Box(new(door,.62f,.686f),new(.64f,.064f,.35f),Gold,new(9,0,0));
                }
                else
                {
                    p.Box(new(door,.27f,.61f),new(.28f,.54f,.05f),Pine);
                    p.Box(new(0,.92f,0),new(.85f,.18f,.24f),Clay);
                    p.Box(new(-.03f,1.08f,0),new(.49f,.16f,.215f),Glass);
                    foreach(int side in Sides)
                    {
                        p.Cylinder(new(.27f*side,.87f,0),.102f,.3f,Ink,Vector3.Back);
                        p.Cylinder(new(.27f*side,.87f,0),.046f,.32f,Cream,Vector3.Back);
                    }
                }
                return;
            }
            if(type=="shop")
            {
                p.Box(new(0,.23f,-.27f),new(1.31f,.43f,.55f),Oak);
                foreach(int side in Sides)p.Box(new(.61f*side,.51f,0),new(.08f,1,.08f),Oak);
                p.Box(new(0,.27f,.24f),new(1.42f,.38f,.37f),new("ba7b43"));
                for(int i=-4;i<=4;i++)
                {
                    p.Box(new(i*.17f,.96f,0),new(.17f,.067f,1.1f),i%2==0?Cream:roof,new(10,0,0));
                    p.Cylinder(new(i*.17f,.86f,.55f),.084f,.075f,i%2==0?Cream:roof,Vector3.Back);
                    p.Sphere(new(i*.145f,.5f,.28f),new(.087f,.09f,.099f),i<0?Gold:Pine);
                }
                return;
            }
            float h=hall?1.12f:.68f;
            p.Box(new(0,h/2,0),new(1.46f,h,1.04f),wall);
            p.Box(new(0,.064f,0),new(1.54f,.128f,1.12f),new("9b7761"));
            foreach(int side in Sides)
            {
                foreach(int z in Sides)
                    p.Box(new(.699f*side,h/2,.5f*z),new(.086f,h,.078f),mill?Oak:Cream);
                Window(p,new(.73f*side,.36f,0),.34f,.266f,true);
                Window(p,new(.36f*side,.36f,-.52f),.32f,.25f);
                if((hall || side>0) && Mathf.Abs(.44f*side-door)>.39f)Window(p,new(.44f*side,.36f,.52f),.27f,.25f);
                if(hall)
                {
                    Window(p,new(.73f*side,.87f,0),.34f,.29f,true);
                    foreach(int z in Sides)Window(p,new(.42f*side,.87f,.52f*z),.31f,.29f);
                }
            }
            p.Box(new(door,.28f,.543f),new(.36f,.55f,.08f),Cream);
            p.Box(new(door,.254f,.582f),new(.29f,.49f,.04f),Pine);
            p.Box(new(door,.358f,.605f),new(.21f,.164f,.018f),Glass);
            p.Sphere(new(door+.091f,.216f,.619f),new(.025f,.025f,.02f),Gold);
            p.Box(new(door,.038f,.622f),new(.456f,.076f,.19f),new("e6c399"));
            for(int i=-3;i<=3;i++)
            {
                Color stripe=i%2==0?Cream:roof;
                p.Box(new(door+i*.09f,.555f,.644f),new(.09f,.04f,.29f),stripe,new(12,0,0));
                p.Box(new(door+i*.09f,.499f,.778f),new(.09f,.066f,.032f),stripe);
            }
            Roof(p,new(0,h,0),1.65f,1.22f,hall?.39f:.34f,roof);
            if(hall)
            {
                p.Box(new(0,.62f,0),new(1.51f,.056f,1.09f),Cream);
                Clock(p,new(0,1.66f,.02f),roof);
            }
            else if(type is "dairy" or "materials" or "sugar-factory")
            {
                foreach(int s in Sides)
                {
                    var at=new Vector3(s*.47f,1,-.13f);
                    p.Cylinder(at,.161f,.52f,Cream,Vector3.Up,12);
                    p.Sphere(at+Vector3.Up*.255f,new(.16f,.103f,.16f),roof,12);
                    p.Cylinder(at+Vector3.Up*.145f,.166f,.06f,roof,Vector3.Up,12);
                    if(type=="materials")p.Box(at+Vector3.Up*.39f,new(.18f,.13f,.19f),Oak);
                }
            }
            else if(type=="machinery")
            {
                for(int i=-1;i<=1;i++)
                    p.Box(new(.37f*i,1.077f,0),new(.31f,.17f,.44f),Glass,new(0,0,18));
            }
            else
            {
                p.Box(new(-.48f,1,-.16f),new(.186f,.58f,.185f),new("b65439"));
                p.Box(new(-.48f,1.276f,-.16f),new(.246f,.084f,.245f),Cream);
                p.Box(new(-.48f,1.32f,-.16f),new(.148f,.009f,.148f),Ink);
            }
            if(type=="metallurgy")
            {
                foreach(int s in Sides)
                {
                    p.Cylinder(new(.29f*s,1.23f,.075f),.119f,.79f,Ink,Vector3.Up);
                    for(int i=0;i<2;i++)p.Cylinder(new(.29f*s,1.39f+i*.168f,.075f),.13f,.077f,Clay,Vector3.Up);
                }
            }
            if(type is "bakery" or "food" or "confectionery")
            {
                var bread=new Vector3(.08f,1.159f,.08f);
                p.Sphere(bread,new(.392f,.171f,.21f),type=="confectionery"?new("e8888b"):Gold,12,6);
                for(int i=-1;i<=1;i++)
                    p.Box(bread+new Vector3(i*.153f,.142f,0),new(.04f,.039f,.19f),Cream,new(0,22,0));
            }
            if(level>1 && !hall)
            {
                p.Box(new(0,.808f,.46f),new(.68f,.19f,.13f),Ink);
                for(int n=0;n<level;n++)
                    p.Box(new(.11f*(n-(level-1)/2f),.808f,.531f),new(.056f,.124f,.027f),Gold);
            }
            if(mill)
                foreach(int i in new[]{0,1,2})
                {
                    Vector3 log=new(.51f+(i-1)*.142f,.088f,.674f);
                    p.Cylinder(log,.071f,.26f,Oak,Vector3.Back);
                    p.Cylinder(log+Vector3.Back*.132f,.057f,.012f,Gold,Vector3.Back);
                }
        }

        internal override Node3D Building(PresentationMarker m)
        {
            string id=m.Kind=="capital"?"town_hall":m.Kind=="shop"?"shop":m.Label;
            var root=Root();
            var cells=m.Footprint.Length==0?[new Cell(0,0)]:m.Footprint;
            var basePen=new Pen(true);
            foreach(var c in cells)
                basePen.Box(new(c.X,-.02f,c.Z),new(.999f,.068f,.999f),new("d7b889"));
            root.AddChild(Instance(basePen.Build(),"Apron"));
            var front=new Vector3(m.FacingX,0,m.FacingZ);
            if(front==Vector3.Zero)front=Vector3.Back;
            float yaw=Mathf.Atan2(front.X,front.Z);
            var side=Vector3.Right.Rotated(Vector3.Up,yaw);
            var local=cells.Select(c=>new Vector3(c.X,0,c.Z).Rotated(Vector3.Up,-yaw)).ToArray();
            // Неполные ряды II и IV уровней остаются вырезами, даже если въезд повёрнут.
            float left=local.Min(c=>c.X),right=local.Max(c=>c.X);
            float frontZ=local.Max(c=>c.Z);
            var rows=local.GroupBy(c=>Mathf.RoundToInt(frontZ-c.Z)).OrderBy(g=>g.Key).ToArray();
            int complete=rows.TakeWhile(r=>r.Count()==rows[0].Count()).Count();
            bool narrow=complete==1 || rows[0].Count()==1;
            float width=narrow?1:right-left+1;
            float scale=Mathf.Min(1.28f,Mathf.Min(width/1.76f,Math.Min(2,complete)/1.53f));
            var house=Mesh($"{id}:{m.Level}",p=>House(p,id,m.Level));
            float center=narrow?0:(left+right)*.5f;
            house.Position=new Vector3(0,.018f,0)+side*center+front*(frontZ-(narrow?.068f:.68f));
            house.Scale=Vector3.One*scale;
            house.RotateY(yaw);
            root.AddChild(house);
            if(m.Kind=="production")
            {
                var wheel=Mesh("drive",p=>{
                    p.Cylinder(Vector3.Zero,.132f,.028f,Ink,Vector3.Back,12);
                    foreach(int i in new[]{0,60,120})p.Box(new(0,0,.022f),new(.31f,.044f,.031f),Gold,new(0,0,i));
                    p.Cylinder(new(0,0,.044f),.046f,.038f,Oak,Vector3.Back);
                });
                wheel.Name="DriveWheel";
                wheel.Position=new(-.444f,.36f,.602f);
                house.AddChild(wheel);
                foreach(var c in local.Where(c=>frontZ-c.Z>=(narrow?.5f:1.5f)))
                {
                    var annex=Mesh($"annex:{m.Level}",p=>{
                        float h=m.Level>=4?1.12f:.49f;
                        p.Cylinder(new(0,h/2,0),.31f,h,new("cfa56f"),Vector3.Up,12);
                        foreach(float y in new[]{.12f,h-.09f})
                            p.Cylinder(new(0,y,0),.33f,.081f,Ink,Vector3.Up,12);
                        p.Sphere(new(0,h,0),new(.34f,.19f,.34f),m.Level>=5?Clay:Pine,12);
                        if(m.Level>=5)
                        {
                            p.Cylinder(new(0,h+.25f,0),.027f,.44f,Oak,Vector3.Up);
                            p.Box(new(.151f,h+.39f,0),new(.277f,.16f,.024f),Gold);
                        }
                    });
                    annex.Position=c.Rotated(Vector3.Up,yaw)+Vector3.Up*.016f;
                    root.AddChild(annex);
                }
            }
            return root;
        }

        internal override Node3D Civic(CivicSite site)
        {
            var root=Root();
            var p=new Pen(true);
            float x=(site.Body.Min(c=>c.X)+site.Body.Max(c=>c.X))*.5f;
            float z=(site.Body.Min(c=>c.Z)+site.Body.Max(c=>c.Z))*.5f;
            root.Position=new(x,.014f,z);
            float entry=site.Entry.X-x;
            foreach(var c in site.Footprint)
            {
                bool parking=site.Parking?.Contains(c)==true;
                var at=new Vector3(c.X-x,0,c.Z-z);
                p.Box(at,new(.997f,.032f,.997f),parking?new("8d9996"):new("debd91"));
                if(parking)foreach(int s in Sides)
                    p.Box(at+new Vector3(s*.46f,.02f,0),new(.025f,.01f,.88f),Cream);
            }
            p.Box(new(entry,.022f,site.Entry.Z-z),new(.6f,.016f,.96f),new("f0d7aa"));
            if(site.Kind=="town_hall")
            {
                foreach(int s in Sides)
                {
                    float edge=(s<0?site.Footprint.Min(c=>c.X)-.28f:site.Footprint.Max(c=>c.X)+.28f)-x;
                    var at=new Vector3(edge,0,site.Entry.Z-z);
                    Shrub(p,at+Vector3.Forward*.23f,.84f);
                    p.Cylinder(at+Vector3.Up*.333f,.021f,.65f,Ink,Vector3.Up);
                    p.Sphere(at+Vector3.Up*.704f,new(.077f,.095f,.077f),new("ffdb79"));
                    p.Box(at+new Vector3(0,.107f,.276f),new(.32f,.17f,.175f),Oak);
                    p.Box(at+new Vector3(0,.23f,.35f),new(.32f,.17f,.04f),Oak);
                }
            }
            root.AddChild(Instance(p.Build(),"Plaza"));
            var house=Mesh($"{site.Kind}:{entry}",pen=>House(pen,site.Kind,1,entry/1.15f));
            house.Scale=new(1.15f,site.Kind=="town_hall"?.87f:1,1.53f);
            house.Position=Vector3.Up*.016f;
            root.AddChild(house);
            return root;
        }
    }
}
