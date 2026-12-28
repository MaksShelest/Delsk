using Godot;
using Simulation.Hosting;

public partial class PresentationStage
{
    private readonly Dictionary<long,Mover> _fleet=[];
    private static Node3D FleetVisual(PresentationVehicle v)=>v.EquipmentItem is {} item?WorldSkins.Equipment(item,v.EquipmentLevel):WorldSkins.Vehicle(v.ModelId);
    private static string Caption(PresentationVehicle vehicle,string language)
    {
        string label=vehicle.ModelId switch
        {
            "sputnik_mini"=>PlayerText.Local(language,"Спутник Мини","Sputnik Mini"),
            "sputnik20"=>PlayerText.Local(language,"Спутник","Sputnik"),
            "muravey70"=>PlayerText.Local(language,"Муравей","Muravey"),
            "eger70"=>PlayerText.Local(language,"Егерь","Eger"),
            "vector200"=>PlayerText.Local(language,"Вектор","Vector"),
            "trakt_d1"=>PlayerText.Local(language,"Асфальтоукладчик","Paver"),
            _=>vehicle.EquipmentItem is {} item
                ?PlayerText.Local(language,"Добыча · ","Extracting · ")+PlayerText.Item(language,item)
                :PlayerText.Local(language,"Машина","Vehicle")
        };
        return label+" №"+vehicle.Id;
    }

    private void ShowFleet(PresentationFrame frame,bool snap,bool appearanceChanged,string language)
    {
        foreach(var v in frame.Vehicles)
        {
            if(!_fleet.TryGetValue(v.Id,out var mover))
            {
                var body=new Node3D{Name="Vehicle_"+v.Id};body.AddChild(FleetVisual(v));
                var caption=new Label3D{Position=new(0,.72f,0),FontSize=22,PixelSize=.0028f,Billboard=BaseMaterial3D.BillboardModeEnum.Enabled};body.AddChild(caption);AddChild(body);mover=new(body,Vector3.Zero);_fleet.Add(v.Id,mover);
            }
            if(appearanceChanged)
            {
                var previous=mover.Node.GetChild<Node3D>(0);mover.Node.RemoveChild(previous);previous.QueueFree();
                var visual=FleetVisual(v);mover.Node.AddChild(visual);mover.Node.MoveChild(visual,0);
            }
            var label=mover.Node.GetChild<Label3D>(1);
            label.Visible=!v.ForSale&&_cameraDistance<10;
            if(label.Visible)label.Text=Caption(v,language);
            int slot=frame.Vehicles.Count(other=>other.X==v.X&&other.Z==v.Z&&other.Id<v.Id);
            bool onDisplay=v.ForSale || frame.Layout?.CivicObjects.Any(site=>site.Kind=="dealership" && (site.Parking?.Contains(new(v.X,v.Z))??false))==true && v.OffsetX==500 && v.OffsetZ==500;
            float side=onDisplay&&v.EquipmentItem is null&&v.ModelId!="trakt_d1"?(slot%2==0?-.23f:.23f):0;
            var at=new Vector3(v.X+(v.OffsetX-500)/1000f+side,.07f,v.Z+(v.OffsetZ-500)/1000f);
            Target(mover,at,.1f,snap||mover.From==Vector3.Zero);
            if(v.FacingX!=0||v.FacingZ!=0)TargetRotation(mover,v.FacingX,v.FacingZ,snap);
        }
        foreach(long id in _fleet.Keys.Where(id=>!frame.Vehicles.Any(v=>v.Id==id)).ToArray()){_fleet[id].Node.QueueFree();_fleet.Remove(id);}
    }
}
