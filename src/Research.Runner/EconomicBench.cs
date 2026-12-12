using Simulation.Core;
using Simulation.Hosting;
using System.Text.Json;

// Короткие подготовленные контроли. Вся бухгалтерия и физика выполняются движком.
internal sealed class EconomicBench
{
    private readonly GameSession session;
    private SimulationEngine Engine => session.Engine;
    private ParticipantObservation View => Engine.Observe(new(1));
    private InventoryId Carrier => View.Participant.InventoryId;
    private readonly List<int> staff = [];
    private readonly Dictionary<string,int> reasons = new();
    private readonly long rate;
    private long busy;
    private long start;
    private long balance;
    private int entries;

    private EconomicBench(string fixture, long timeValue)
    {
        rate = timeValue;
        session = new(new(RunArtifacts.LoadScenario($"scenarios/{fixture}.json", null)));
        session.TickCompleted += _ =>
        {
            var view = View;
            if (view.Participant.Busy) busy++;
            staff.Add(view.OwnEmploymentGroups.Sum(g => g.Headcount));
            foreach (var e in view.OwnEnterprises)
                reasons[e.ReasonCode] = reasons.GetValueOrDefault(e.ReasonCode) + 1;
        };
        Begin();
    }

    private void Begin()
    {
        start = Engine.Tick;
        balance = View.Account.BalanceMinor;
        entries = Engine.Ledger().Length;
        busy = 0;
        staff.Clear();
        reasons.Clear();
    }

    private void Until(Func<bool> done)
    {
        for (int i = 0; i < 2500 && !done(); i++) session.Step();
        if (!done()) throw new InvalidOperationException($"Нет прогресса на t{Engine.Tick}");
    }

    private void Send(GameAction action, long actor = 1)
    {
        string id = session.Send(new(actor), action);
        session.Step();
        var result = Engine.Result(id)!;
        if (result.Status != ResultStatus.Accepted) throw new InvalidOperationException($"{action.Kind}: {result.ReasonCode}");
        Until(() => !Engine.Observe(new(actor)).Participant.Busy);
    }

    private void Move(Cell cell, long actor = 1) => Send(new(ActionKind.MoveTo, Target:cell), actor);
    private InventoryView Inventory(InventoryId id) => Engine.Inspect().Inventories.Single(i => i.Id == id);
    private long Stock(InventoryId id, string item) => Inventory(id).Stock.Where(s => s.ItemId == item).Sum(s => s.Quantity);
    private void Transfer(InventoryId from, InventoryId to, long q, string item = "wood") =>
        Send(new(ActionKind.Transfer, Source:from, Destination:to, ItemId:item, Quantity:q));
    private void Supply(InventoryId to, string item, long quantity)
    {
        Move(Engine.Configuration().ResourceNodes.Single(n => n.ItemId == item).Position);
        Send(new(ActionKind.Harvest, ItemId:item, Quantity:quantity));
        Move(Inventory(to).Position);
        Transfer(Carrier, to, quantity, item);
    }

    private object Report(string name, long units, long? manual = null, long setupMinor = 0, long? workTicks = null)
    {
        var account = View.Account.Id;
        var flows = Engine.Ledger().Skip(entries).Where(l => l.CreditAccount == account || l.DebitAccount == account)
            .GroupBy(l => l.Reason).ToDictionary(g => g.Key, g => g.Sum(l => l.CreditAccount == account ? l.AmountMinor : -l.AmountMinor));
        long cash = View.Account.BalanceMinor - balance;
        if (flows.Values.Sum() != cash) throw new InvalidOperationException("Расхождение с журналом денег");
        long costs = -flows.Values.Where(v => v < 0).Sum();
        var sales = Engine.EventsSince(start).Where(e => e.ActorId == new ParticipantId(1) && e.Type is "CapitalSaleSettled" or "ProvincialOutputPurchased" && e.AmountMinor > 0).ToArray();
        long invested = setupMinor - flows.Where(p => p.Key is "EquipmentPurchase" or "VehiclePurchase").Sum(p => p.Value);
        return new { name, units, timeValueMinor = (manual - busy) * rate, invested,
            recovered = invested > 0 ? cash >= setupMinor : (bool?)null,
            cashAfterSetup = cash - setupMinor, ticks = Engine.Tick - start, workTicks, busy, savedTicks = manual - busy, cash, costs,
            setupMinor, unitCostMinor = units == 0 ? (decimal?)null : (decimal)costs / units,
            paid = sales.Sum(e => e.Quantity), revenue = sales.Sum(e => e.AmountMinor), flows,
            firstHire = staff.FindIndex(n => n > 0) is int index && index >= 0 ? index + 1 : (int?)null,
            workerTicks = staff.Sum(), peak = staff.Max(), retained = staff.Last(), reasons,
            stateHash = Engine.ComputeStateHash() };
    }

    private object Extraction(bool machine, long? manual)
    {
        if (machine)
        {
            Send(new(ActionKind.BuyEquipment, Target:new(0,0), EquipmentTypeId:"wood-extractor"));
            var equipment = View.OwnEquipment.Single();
            Send(new(ActionKind.SetEquipmentMode, Equipment:equipment.Id, Mode:EquipmentMode.Automatic));
            Until(() => Stock(equipment.StorageId, "wood") >= 6);
            Send(new(ActionKind.SetEquipmentMode, Equipment:equipment.Id, Mode:EquipmentMode.Off));
            Transfer(equipment.StorageId, Carrier, 6);
        }
        else Send(new(ActionKind.Harvest, ItemId:"wood", Quantity:6));
        long work = Engine.Tick;
        var sale = Engine.Configuration().CapitalOffers.Single(o => o.ItemId == "wood");
        Move(sale.Position);
        Send(new(ActionKind.SellAvailableToCapital, OfferId:sale.Id, ItemId:"wood", Quantity:6));
        Until(() => Stock(Carrier, "wood") == 0);
        return Report(machine ? "Автодобыча" : "Ручная добыча", 6, manual, workTicks:work);
    }

    private object Freight(int mode, long? manual)
    {
        var from = View.OwnBuildings.Single(b => b.Id.Value == 9).InputId;
        var to = View.OwnBuildings.Single(b => b.Id.Value == 10).InputId;
        Supply(from,"wood",30);
        Begin();
        if (mode == 0)
        {
            Transfer(from, Carrier, 30);
            Move(Inventory(to).Position);
            Transfer(Carrier, to, 30);
        }
        else
        {
            long actor = mode;
            var fleet = Engine.FleetOf(new(actor))!;
            Move(fleet.Dealer, actor);
            var id = fleet.Stock.First(m => m.ModelId == "muravey70").Id;
            Send(new(ActionKind.BuyVehicle, VehicleId:id), actor);
            session.AdvanceTo(Engine.Tick + 5);
            var v = Engine.FleetOf(new(actor))!.Vehicles.Single();
            if (mode == 2)
            {
                Send(new(ActionKind.SetDeliveryService, VehicleId:id, Enabled:true), actor);
                var quote = Engine.QuoteDeliveryService(new(1), new(id, from, to, "wood", 30)).Quote!;
                Send(new(ActionKind.RequestDeliveryService, VehicleId:id, Source:from, Destination:to, ItemId:"wood", Quantity:30, ServiceQuote:quote.Token));
                long order = Engine.InspectServices()!.Orders.Single().Id;
                Send(new(ActionKind.AcceptDeliveryService, ServiceId:order), actor);
                Move(v.Position, actor);
                Send(new(ActionKind.BoardVehicle, VehicleId:id), actor);
                Send(new(ActionKind.NavigateDeliveryService, ServiceId:order), actor);
                Send(new(ActionKind.PickupDeliveryService, ServiceId:order), actor);
                Until(() => Engine.InspectServices()!.Execution!.Runs.Single().Stage == "ToDestination");
                Send(new(ActionKind.NavigateDeliveryService, ServiceId:order), actor);
                Send(new(ActionKind.UnloadDeliveryService, ServiceId:order), actor);
                Until(() => Engine.InspectServices()!.Orders.Single().State == "Completed");
            }
            else
            {
                Move(v.Position);
                Send(new(ActionKind.BoardVehicle, VehicleId:id));
                Move(Inventory(from).Position);
                Transfer(from, v.Vehicle.CargoInventory, 30);
                Move(Inventory(to).Position);
                Transfer(v.Vehicle.CargoInventory, to, 30);
            }
        }
        if (Stock(to, "wood") != 30 || Stock(from, "wood") != 0) throw new InvalidOperationException("Груз не доставлен");
        return Report(mode switch { 0 => "Пешком", 1 => "Свой транспорт", _ => "Услуга перевозки" }, 30, manual);
    }

    private object Production(bool upgrade)
    {
        var ground = new InventoryId(Engine.StorageOf(new(1)).Ground.Single(g => g.PlotId == 50).InventoryId);
        var type = Engine.Configuration().BuildingTypes!.Single(t => t.Id == "woodworking");
        foreach (var m in type.Levels[0].Materials) Supply(ground,m.ItemId,m.Quantity);
        Send(new(ActionKind.Build, BuildingTypeId:type.Id, Target:new(8,2)));
        Until(() => Engine.StorageOf(new(1)).Construction.Length == 0);
        var b = View.OwnBuildings.Single(x => x.TypeId == type.Id);
        var id = new EnterpriseId(b.Id.Value);
        Supply(b.InputId,"wood",1);
        Send(new(ActionKind.SetProductionEnabled, Enterprise:id, Enabled:true));
        Until(() => View.OwnEnterprises.Single().CompletedBatches > 0);
        Send(new(ActionKind.SetProductionEnabled, Enterprise:id, Enabled:false));
        long before = View.Account.BalanceMinor;
        if (upgrade)
        {
            var quote = Engine.QuoteExpansion(new(1), b.Id)!;
            foreach (var plot in quote.Land.Where(l => l.Owner is null))
                Send(new(ActionKind.BuyExpansionLand, Building:b.Id, Plot:plot.Plot));
            foreach (var m in quote.Materials) Supply(b.InputId,m.ItemId,m.Quantity);
            Send(new(ActionKind.UpgradeBuilding, Building:b.Id, Quantity:2));
            Until(() => Engine.StorageOf(new(1)).Construction.Length == 0);
            foreach (var m in type.WorkshopOutfit!.Materials) Supply(b.InputId,m.ItemId,m.Quantity);
            Send(new(ActionKind.OutfitWorkshop, Enterprise:id));
            Until(() => View.OwnEnterprises.Single().Installations.Length == 0);
        }
        long setup = before - View.Account.BalanceMinor;
        Supply(b.InputId,"wood",20);
        long old = Stock(b.OutputId!.Value,"plank");
        Begin();
        Send(new(ActionKind.SetProductionEnabled, Enterprise:id, Enabled:true));
        if (upgrade) Send(new(ActionKind.SetProductionEnabled, Enterprise:id, WorkshopId:View.OwnEnterprises.Single().Workshops.Last().Id, Enabled:true));
        session.AdvanceTo(start + 12);
        return Report(upgrade ? "Предприятие II" : "Предприятие I", Stock(b.OutputId!.Value,"plank") - old, setupMinor:setup);
    }

    public static int Run(long rate)
    {
        if (rate is < 0 or > 1000000) throw new ArgumentException("Недопустимая стоимость тика");
        var hand = new EconomicBench("equipment-cycle", rate);
        var walk = new EconomicBench("e4-freight", rate);
        var labor = new EconomicBench("labor-dynamics", rate);
        ScriptedScenarios.LaborDynamics(labor.session, labor.Engine.Configuration());
        object[] rows = [hand.Extraction(false,null), new EconomicBench("equipment-cycle", rate).Extraction(true,hand.busy),
            walk.Freight(0,null), new EconomicBench("e4-freight", rate).Freight(1,walk.busy), new EconomicBench("e4-freight", rate).Freight(2,walk.busy),
            new EconomicBench("e4-expansion", rate).Production(false), new EconomicBench("e4-expansion", rate).Production(true),
            labor.Report("Рынок труда", labor.View.OwnEnterprises.Sum(e => e.CompletedBatches))];
        Console.WriteLine(JsonSerializer.Serialize(rows, SimulationJson.Options));
        return 0;
    }
}
