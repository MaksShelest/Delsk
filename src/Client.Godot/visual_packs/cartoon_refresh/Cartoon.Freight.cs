using Godot;
using Simulation.Core;
using Simulation.Hosting;

public static partial class WorldArt
{
    internal sealed partial class Cartoon
    {
        private static Node3D RollingStock(Node3D body, Vector3 size, float clearance)
        {
            var fit=WorldProportions.Fit(body,size);
            fit.Name="Appearance";
            fit.SetMeta("skin_set",WorldSkins.Preferences.VisualPackId);
            // Высота узла движения включает запас на старые плиты площадки.
            body.Position-=Vector3.Up*clearance;
            return fit;
        }

        internal override Node3D Vehicle(string model,bool loaded=false)
        {
            bool detailed=WorldSkins.Nature!=null;
            var body=Mesh($"car:{model}:{loaded}:{detailed}",p=>{
                switch(model)
                {
                    case "sputnik20":
                        Car(p,new("3788ac"),.62f,.95f,.16f,.22f);
                        p.Box(new(0,.485f,.014f),new(.48f,.045f,.433f),Cream);
                        break;
                    case "sputnik_mini" or "muravey70":
                        Van(p,new("e89435"));
                        p.Box(new(0,.463f,.05f),new(.596f,.044f,.722f),Cream);
                        break;
                    case "eger70":
                        Jeep(p,new("558861"));
                        p.Box(new(0,.612f,-.04f),new(.52f,.046f,.71f),Cream);
                        break;
                    case "trakt_d1":
                        Paver(p,Gold);
                        p.Box(new(0,.304f,0),new(.62f,.055f,.19f),Ink);
                        break;
                    default:
                        Truck(p,model=="delivery"?Pine:Clay,detailed);
                        p.Box(new(0,.666f,-.476f),new(.685f,.066f,.445f),Cream);
                        foreach(int s in Sides)
                        {
                            p.Box(new(.339f*s,.48f,.28f),new(.03f,.084f,.776f),Gold);
                            if(loaded)
                            {
                                p.Box(new(.15f*s,.74f,.28f),new(.276f,.285f,.65f),new("c98c4a"));
                                p.Box(new(.15f*s,.745f,.28f),new(.291f,.294f,.085f),Cream);
                            }
                        }
                        break;
                }
                if(detailed)FinishFreight(p,model);
            });
            return RollingStock(body,model=="trakt_d1"?new(.76f,.55f,.86f):new(.45f,.46f,.76f),model=="delivery"?.05f:.04f);
        }

        internal override Node3D Machine(string equipmentClass,int level)
        {
            bool detailed=WorldSkins.Nature!=null;
            var body=Mesh($"{equipmentClass}:{level}:{detailed}",p=>{
                switch(equipmentClass)
                {
                    case "extract_forest": Forestry(p,p,level,true);break;
                    case "extract_dairy": Dairy(p,p,level,true);break;
                    case "extract_mine": Mine(p,p,level,true);break;
                    default: Combine(p,p,level,true);break;
                }
                if(detailed)FinishFreight(p,equipmentClass);
                p.Cylinder(new(.19f,.56f,0),.043f,.24f,Ink,Vector3.Up);
                p.Cylinder(new(.19f,.702f,0),.061f,.081f,Gold,Vector3.Up);
            });
            var model=RollingStock(body,new(.61f,.58f,.68f),.044f);
            model.SetMeta("equipment_class",equipmentClass);
            return model;
        }

        internal override Node3D Warehouse(PresentationMarker m,StockPile[]? stock)
        {
            var root=Root();
            var p=new Pen(true);
            if(stock==null)
            {
                foreach(var c in m.Footprint)
                {
                    p.Box(new(c.X,-.011f,c.Z),new(.999f,.068f,.999f),new("cbad84"));
                    if(!m.Walls.Contains(c))continue;
                    foreach(int s in Sides)
                    {
                        foreach(int t in Sides)
                            p.Box(new(c.X+s*.44f,.23f,c.Z+t*.44f),new(.06f,.46f,.06f),Oak);
                        if(!m.Walls.Contains(new(c.X+s,c.Z)))
                            p.Box(new(c.X+s*.44f,.22f,c.Z),new(.04f,.226f,.92f),new("bf804c"));
                        if(!m.Walls.Contains(new(c.X,c.Z+s)))
                            p.Box(new(c.X,.22f,c.Z+s*.44f),new(.92f,.226f,.04f),new("bf804c"));
                    }
                }
                foreach(int s in Sides)
                {
                    p.Box(new(.41f*s,.33f,-.29f),new(.071f,.66f,.077f),Oak);
                    p.Box(new(.41f*s,.53f,-.29f),new(.094f,.114f,.089f),Gold);
                }
                Roof(p,new(0,.63f,-.291f),.949f,.371f,.13f,m.Level>=3?Clay:m.Level==2?Pine:Ink);
                if(m.Warehouse is {Known:false})
                    root.AddChild(new Label3D{Text="?",Position=new(0,.44f,0),FontSize=24,Billboard=BaseMaterial3D.BillboardModeEnum.Enabled});
            }
            else
            {
                var cells=m.Footprint.Where(c=>c!=new Cell(0,0)).ToArray();
                foreach(var pile in stock)
                {
                    int slot=pile.Slot/Math.Max(1,cells.Length);
                    var cell=cells.Length==0?default:cells[pile.Slot%cells.Length];
                    float across=(slot%8-3.5f)*.1f;
                    Vector3 at=cells.Length>0?new(cell.X+(slot%4-1.5f)*.202f,.071f,cell.Z+(slot/4-2.5f)*.14f):
                        slot<8?new(-.34f,.074f,across):slot<16?new(across,.074f,-.352f):new(.34f,.074f,across);
                    var tint=new Color(pile.ItemId switch
                    {
                        "wood"=>"865239","grain"=>"e3b24d","milk"=>"cce4dd","beet"=>"a74662","sugar"=>"ffedca",
                        "iron" or "steel" or "stone"=>"7d8587","copper"=>"cd7750","cheese"=>"eaa843",
                        "sand"=>"d5b076","bread"=>"b07443","pastry"=>"dc8072",_=>"c88947"
                    });
                    for(int i=0;i<pile.Layers;i++)
                    {
                        var center=at+Vector3.Up*(.081f*i);
                        if(pile.ItemId=="wood")p.Cylinder(center,.041f,.131f,tint,Vector3.Right);
                        else if(pile.ItemId=="milk")p.Cylinder(center,.042f,.08f,tint,Vector3.Up);
                        else if(pile.ItemId is "grain" or "beet" or "bread")p.Sphere(center,new(.054f,.046f,.049f),tint,6,3);
                        else p.Box(center,new(.103f,.073f,.091f),tint);
                        p.Box(center,new(.019f,.084f,.098f),Cream);
                    }
                }
            }
            root.AddChild(Instance(p.Build(),stock==null?"Yard":"Stock"));
            return root;
        }
    }
}
