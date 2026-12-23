using Simulation.Core;

sealed partial class Study
{
    VehicleView Vehicle(string type)
    {
        while (!E.FleetOf(actor)!.Stock.Any(x => x.ModelId == type)) Step();
        var offer = E.FleetOf(actor)!.Stock.First(x => x.ModelId == type);
        Do(new(ActionKind.BuyVehicle, VehicleId: offer.Id));
        while (!E.FleetOf(actor)!.Vehicles.Any(x => x.Vehicle.Id == offer.Id)) Step();
        return E.FleetOf(actor)!.Vehicles.Single(x => x.Vehicle.Id == offer.Id);
    }

    void Route()
    {
        // Штатные права, установка, найм и оборотные рейсы. Первая точка
        // у живой машины, конечная у лавки. Оплата только при реальной продаже.
        bool field = name[0] == 'G';
        string item = field ? "grain" : "milk";
        int units = field ? 14 : 12;
        List(item, field ? 66 : 210);
        if (name.EndsWith('4'))
        {
            var site = E.ResourceSites().Where(r => r.ItemId == item && r.Owner == null)
                .MinBy(r => Distance(Shop.Position, r.Position))!;
            Do(new(ActionKind.BuyResource, ItemId: item, Target: site.Position));
            var rig = Vehicle(field ? "extractor_field_1" : "extractor_dairy_1");
            Go(rig.Position);
            Do(new(ActionKind.BoardVehicle, VehicleId: rig.Vehicle.Id));
            Go(site.Position);
            var id = new EquipmentId(rig.Vehicle.Id);
            Do(new(ActionKind.PlaceEquipment, Equipment: id, ItemId: item));
            Do(new(ActionKind.SetEquipmentMode, Equipment: id, Mode: EquipmentMode.Automatic));
            var truck = Vehicle("sputnik20").Vehicle.Id;
            Do(new(ActionKind.AssignVehicle, Enterprise: Plant.Id, VehicleId: truck));
            Go(Store(Plant.InputId).Position);
            var source = View.OwnEquipment.Single().StorageId;
            Do(new(ActionKind.SetItinerary, VehicleId: truck, Route: new(field ? "Зерно в лавку" : "Молоко в лавку",
                [new([new(source.Value, item, true)]), new([new(Shop.InputId.Value, item, false)])],
                Dispatch: new(48, 20, 2))));
            Mark("dispatch");
        }
        else Cart(1);
        Cart(2);
        while (T < 1800)
        {
            actor = new(1);
            if (name.EndsWith('3')) Gather(item, units, Shop.InputId);
            while (T < 2000 && Units(Shop.InputId, item) < units) Step();
            if (T >= 2000) break;
            Cart(2);
            Buy(1, item, units);
            Produce(field ? "mill_flour" : "make_cheese", field ? 1 : 2);
            string product = field ? "flour" : "cheese";
            Export(Plant.OutputId, product, field ? 14 : 8, T + 240);
            if (Units(Bag, product) > 0) break;
        }
        Until(2400);
        actor = new(1);
        trace.Add(new { equipment = View.OwnEquipment, routes = E.RetailOf(actor)!.Routes });
    }
}
