namespace Simulation.Core;

internal sealed class PlotState(PlotDefinition definition)
{
    public PlotDefinition Definition { get; } = definition;
    public long? Owner { get; set; } = definition.OwnerId;
    public long? ReservedBy { get; set; }
    public long? Until { get; set; }
    public long? Building { get; set; }
}
internal sealed class BuildingState(long id, long owner, Cell position, BuildingTypeDefinition type,
    int level, long input, long? output, Cell[] footprint)
{
    public long Id { get; } = id;
    public long Owner { get; } = owner;
    public Cell Position { get; } = position;
    public BuildingTypeDefinition Type { get; } = type;
    public int Level { get; set; } = level;
    public long Input { get; } = input;
    public long? Output { get; } = output;
    public Cell[] Footprint { get; set; } = footprint;
}

public sealed partial class SimulationEngine
{
    private readonly Dictionary<long, PlotState> _plots = [];
    private readonly Dictionary<Cell, PlotState> _plotsByCell = [];
    private readonly Dictionary<string, BuildingTypeDefinition> _buildingTypes = new(StringComparer.Ordinal);
    private readonly Dictionary<long, BuildingState> _buildings = [];

    private static bool IsManagement(ActionKind kind) => kind>=ActionKind.PackGoods || kind is ActionKind.CancelMunicipalShift or ActionKind.SetProductCard or ActionKind.PackDelivery or ActionKind.SetShelf or ActionKind.BuyGoods or ActionKind.PublishNeed or ActionKind.SetItinerary or ActionKind.StopDeliveryServiceHandling or ActionKind.NavigateDeliveryService or ActionKind.SetServiceAutomation or ActionKind.ForceCloseDeliveryService or ActionKind.SetDeliveryService or ActionKind.RequestDeliveryService or ActionKind.AcceptDeliveryService or ActionKind.RejectDeliveryService or ActionKind.ConfirmDeliveryService or ActionKind.CancelDeliveryService or ActionKind.ViewDeliveryService or ActionKind.PayInvoice or ActionKind.ViewInvoice or ActionKind.SetAutoPay or ActionKind.SetRoadCellEnabled or ActionKind.StartRoadCell or ActionKind.SetRoadWork or ActionKind.AcceptRoadOrder or ActionKind.TurnVehicle or ActionKind.BuyImport or ActionKind.ModernizeWorkshop or ActionKind.PrepareEnterpriseExpansion or ActionKind.CancelExpansionPreparation or ActionKind.AcceptIndustryQuest or ActionKind.AbandonIndustryQuest or ActionKind.BuyExpansionLand or ActionKind.OutfitWorkshop or ActionKind.AssignWorkshopWorkers or ActionKind.PrepareDemolition or ActionKind.CancelDemolitionPreparation or ActionKind.DemolishBuilding or ActionKind.CancelConstruction or ActionKind.ProposeTrade or ActionKind.CounterTrade or ActionKind.AcceptTrade or ActionKind.RejectTrade or ActionKind.BuyResource or ActionKind.LeaseResource or ActionKind.MoveEquipment or ActionKind.SetExtractionRoute or ActionKind.SetTransportRoute or ActionKind.StopTransfer or ActionKind.StopHarvest or ActionKind.ProposeSupport or ActionKind.AcceptSupport or ActionKind.RejectSupport or ActionKind.SetVoteChoice or ActionKind.ContinueAfterVictory or ActionKind.SetProductionEnabled or
        ActionKind.ReservePlot or ActionKind.BuyPlot or ActionKind.CancelPlotReservation or ActionKind.Build or
        ActionKind.UpgradeBuilding or ActionKind.SetRecipe or ActionKind.SetWage or ActionKind.BuyEquipment or
        ActionKind.UpgradeEquipment or ActionKind.SetEquipmentMode or ActionKind.CreateSellOffer or
        ActionKind.SubmitBuyRequest or ActionKind.RaiseBid or ActionKind.SetLogisticsContract or ActionKind.SetLogisticsStorage or ActionKind.SetLogisticsProduction or ActionKind.SetLogisticsInbound or ActionKind.QueueLogisticsJob or ActionKind.SetLogisticsEnabled or ActionKind.SetSupplyPolicy or ActionKind.CreateBuyOffer or ActionKind.AcceptDeliveryQuantity or ActionKind.WithdrawSupplyRequest or ActionKind.CancelBuyOffer or ActionKind.ChangeSellOffer or ActionKind.WithdrawBid or ActionKind.ChooseStartingSpecialization or ActionKind.BuyHandcart or ActionKind.AttachHandcart or ActionKind.ParkHandcart or ActionKind.AcceptProvincialSupport or ActionKind.CollectProvincialSupply or ActionKind.SellProvincialOutput;

    private void InitializeLandAndBuildings()
    {
        foreach (var type in _config.BuildingTypes ?? []) _buildingTypes.Add(type.Id, type);
        foreach (var definition in _config.Plots ?? [])
        {
            var plot = new PlotState(definition); _plots.Add(definition.Id, plot); _plotsByCell.Add(definition.Position, plot);
        }
        foreach (var definition in (_config.Buildings ?? []).OrderBy(b => b.Id))
        {
            var type = _buildingTypes[definition.TypeId];
            var level = type.Levels.Single(l => l.Level == definition.Level);
            long input = _nextId++; long? output = type.Kind == BuildingKind.Production ? _nextId++ : null;
            var tx = _economy.Begin(0);
            tx.CreateInventory(input, definition.OwnerId, definition.Position, level.InputCapacity);
            if (output.HasValue) tx.CreateInventory(output.Value, definition.OwnerId, definition.Position, level.OutputCapacity);
            tx.Commit();
            var footprint = BuildingFootprint(definition.Position, type,definition.Level);
            var building = new BuildingState(definition.Id, definition.OwnerId, definition.Position, type,
                definition.Level, input, output, footprint);
            _buildings.Add(building.Id, building);
            foreach (var cell in footprint) _plotsByCell[cell].Building = building.Id;
            if (output.HasValue) AddProductionBuilding(building, level, definition.Staff, definition.Enabled);
        }
        ApplyBuildingObstacles();
    }

    private void AddProductionBuilding(BuildingState b, BuildingLevelDefinition level, int staff, bool enabled)
    {
        var recipe = _config.Recipes.Single(r => r.Id == level.RecipeId);
        var definition = new EnterpriseDefinition(b.Id, b.Owner, b.Position, recipe.Id, level.InputCapacity,
            level.OutputCapacity, staff, level.StaffCapacity, level.WageMinor, enabled, b.Type.Id, b.Level, level.WorkRateMultiplier);
        _enterprises.Add(b.Id, new(definition, b.Input, b.Output!.Value, recipe));
    }

    private PlotState AccessiblePlot(ActorState actor, PlotId id,GameAction? accessAction=null)
    {
        RequireIdle(actor);
        if (!_plots.TryGetValue(id.Value, out var plot)) throw new RuleViolation("NotAvailable");
        if (plot.Definition.IsCorridor) throw new RuleViolation("ProtectedCorridor");
        if (plot.Definition.ShopParticipantId.HasValue && plot.Definition.ShopParticipantId != actor.Id)
            throw new RuleViolation("NotAvailable");
        RequireActionLocation(actor, accessAction??new(ActionKind.BuyPlot, Plot: id));
        if(ExpansionClaim(plot.Definition.Position) is {} claim&&claim.Owner!=actor.Id)throw new RuleViolation("ExpansionRightHeld");
        if (plot.Definition.IsShopSite && _plots.Values.Any(p => p.Definition.IsShopSite && p != plot && (p.Owner == actor.Id || p.ReservedBy == actor.Id)))
            throw new RuleViolation("ShopSiteLimit");
        return plot;
    }

    private void ReservePlot(ActorState actor, CommandEnvelope c)
    {
        var plot = AccessiblePlot(actor, c.Action.Plot,c.Action.Kind==ActionKind.BuyExpansionLand?c.Action:null);
        if (ParcelPolicy && _config.Layout?.IndustrialLots.FirstOrDefault(l => l.Cells.Contains(plot.Definition.Position)) is { } reservedLot
            && !plot.Definition.IsShopSite && plot.Definition.ShopParticipantId is null)
            throw new RuleViolation("ParcelNotReservable");
        if (plot.Owner.HasValue) throw new RuleViolation("PlotOwned");
        if (plot.ReservedBy.HasValue) throw new RuleViolation("PlotReserved");
        if (_plots.Values.Count(p => p.ReservedBy == actor.Id) >= _config.MaxActivePlotReservations)
            throw new RuleViolation("ReservationLimit");
        long until = checked(Tick + _config.LandReservationTicks);
        // Configured non-refundable fee; round fractional minor units upward without overflow.
        long fee = EconomyRules.ReservationFee(plot.Definition.PriceMinor);
        var tx = _economy.Begin(Tick); if (fee > 0) tx.Pay(actor.Account, _treasury, fee, "PlotReservation"); tx.Commit();
        plot.ReservedBy = actor.Id; plot.Until = until;
        Emit("PlotReserved", actor.Id, plot.Definition.Id, money: fee, reason: until.ToString(System.Globalization.CultureInfo.InvariantCulture), command: c.CommandId);
    }

    private void BuyPlot(ActorState actor, CommandEnvelope c)
    {
        var plot = AccessiblePlot(actor, c.Action.Plot,c.Action.Kind==ActionKind.BuyExpansionLand?c.Action:null);
        if (ParcelPolicy && _config.Layout?.IndustrialLots.FirstOrDefault(l => l.Cells.Contains(plot.Definition.Position)) is { } parcel
            && !plot.Definition.IsShopSite && plot.Definition.ShopParticipantId is null)
        { BuyParcel(actor, c, parcel); return; }
        if (plot.Owner.HasValue) throw new RuleViolation("PlotOwned");
        if (plot.ReservedBy.HasValue && plot.ReservedBy != actor.Id) throw new RuleViolation("PlotReserved");
        long groundId=_nextId,next=!HasGroundStorage?_nextId:checked(_nextId+1);
        var tx = _economy.Begin(Tick); tx.Pay(actor.Account, _treasury, plot.Definition.PriceMinor, "PlotPurchase");
        if(HasGroundStorage)tx.CreateInventory(groundId,actor.Id,plot.Definition.Position,GroundRules.GroundCapacity);
        tx.Commit();
        plot.Owner = actor.Id; plot.ReservedBy = null; plot.Until = null;
        if(HasGroundStorage){_groundStorage.Add(plot.Definition.Id,groundId);_nextId=next;}
        Emit("PlotPurchased", actor.Id, plot.Definition.Id, money: plot.Definition.PriceMinor, command: c.CommandId);
    }

    private void CancelPlotReservation(ActorState actor, CommandEnvelope c)
    {
        // A setting cancellation needs no physical trip; there is no refund or transfer of ownership.
        if (!_plots.TryGetValue(c.Action.Plot.Value, out var plot) || plot.ReservedBy != actor.Id)
            throw new RuleViolation("NotAvailable");
        plot.ReservedBy = null; plot.Until = null;
        Emit("PlotReservationCancelled", actor.Id, plot.Definition.Id, command: c.CommandId);
    }

    private void ExpirePlotReservations()
    {
        foreach (var plot in _plots.Values.OrderBy(p => p.Definition.Id))
            if (plot.Until.HasValue && plot.Until <= Tick)
            {
                long actor = plot.ReservedBy!.Value; plot.ReservedBy = null; plot.Until = null;
                Emit("PlotReservationExpired", actor, plot.Definition.Id);
            }
    }

    private void Build(ActorState actor, CommandEnvelope c)
    {
        RequireIdle(actor);
        if (!_buildingTypes.TryGetValue(c.Action.BuildingTypeId, out var type)) throw new RuleViolation("UnknownBuildingType");
        RequireActionLocation(actor, c.Action);
        if(ExpansionClaim(c.Action.Target) is not null)throw new RuleViolation("ExpansionRightHeld");
        if(Development is not null&&type.Kind==BuildingKind.Production){StartDevelopmentConstruction(actor,c);return;}
        if(Storage is not null&&type.Kind==BuildingKind.Warehouse){StartWarehouseConstruction(actor,c);return;}
        if(StorageWorkAt(c.Action.Target))throw new RuleViolation("ConstructionInProgress");
        var footprint = BuildingFootprint(c.Action.Target, type);
        foreach (var cell in footprint)
        {
            if (!_plotsByCell.TryGetValue(cell, out var plot) || plot.Definition.IsCorridor) throw new RuleViolation("InvalidFootprint");
            if (plot.Owner != actor.Id) throw new RuleViolation("LandNotOwned");
            if (plot.Building.HasValue) throw new RuleViolation("LandOccupied");
            if(_groundStorage.TryGetValue(plot.Definition.Id,out var ground)&&(_economy.Inventories[ground].Stock.Any(s=>s.Value>0)||_economy.Inventories[ground].Incoming>0||_economy.Inventories[ground].Overflow.Count>0))throw new RuleViolation("GroundNotEmpty");
            if (plot.Definition.IsShopSite && type.Kind != BuildingKind.Shop ||
                plot.Definition.ShopParticipantId.HasValue && (type.Kind != BuildingKind.Shop || plot.Definition.ShopParticipantId != actor.Id))
                throw new RuleViolation("WrongBuildingSite");
        }
        if (type.Kind == BuildingKind.Shop && !_plotsByCell[c.Action.Target].Definition.IsShopSite && _plotsByCell[c.Action.Target].Definition.ShopParticipantId != actor.Id)
            throw new RuleViolation("WrongBuildingSite");
        var level = type.Levels.Single(l => l.Level == 1);
        long id = _nextId, input = checked(id + 1);
        long? output = type.Kind == BuildingKind.Production ? checked(id + 2) : null;
        long next = checked(id + (output.HasValue ? 3 : 2));
        var consumed = PrepareMaterialFlows(level.Materials);
        var tx = _economy.Begin(Tick);
        foreach (var material in level.Materials) tx.RemoveFreeStock(actor.Inventory, material.ItemId, material.Quantity);
        if (level.PriceMinor > 0) tx.Pay(actor.Account, _treasury, level.PriceMinor, "Construction");
        tx.CreateInventory(input, actor.Id, c.Action.Target, level.InputCapacity);
        if (output.HasValue) tx.CreateInventory(output.Value, actor.Id, c.Action.Target, level.OutputCapacity);
        CheckBuildingAccess(c.Action.Target,type);
        var building = new BuildingState(id, actor.Id, c.Action.Target, type, 1, input, output, footprint);
        tx.Commit();
        _nextId = next; _buildings.Add(id, building); ApplyBuildingObstacles();
        foreach (var cell in footprint){_plotsByCell[cell].Building = id;if(_groundStorage.Remove(_plotsByCell[cell].Definition.Id,out var ground)){if(_buildings.Values.Any(b=>b.Input==ground||b.Output==ground)){var archive=_economy.Begin(Tick);archive.SetCapacity(ground,0);archive.Commit();}else _economy.Inventories.Remove(ground);}}
        foreach (var pair in consumed) _flows[pair.Key].ConstructionInput = pair.Value;
        if (output.HasValue) AddProductionBuilding(building, level, 0, false); // Buying capacity never creates workers.
        Emit("BuildingConstructed", actor.Id, id, money: level.PriceMinor, reason: type.Id, command: c.CommandId);
        EmitMaterialConsumption(actor.Id, id, level.Materials, c.CommandId);
    }

    private Dictionary<string, long> PrepareMaterialFlows(MaterialCost[] materials) => materials.ToDictionary(m => m.ItemId,
        m => checked(_flows[m.ItemId].ConstructionInput + m.Quantity), StringComparer.Ordinal);
    private void EmitMaterialConsumption(long actor, long building, MaterialCost[] materials, string command)
    {
        foreach (var material in materials)
            Emit("ConstructionMaterialConsumed", actor, building, material.ItemId, material.Quantity, command: command);
    }

    private BuildingState OwnBuilding(ActorState actor, BuildingId id)
    {
        if (!_buildings.TryGetValue(id.Value, out var b) || b.Owner != actor.Id || Demolished(b.Id)) throw new RuleViolation("NotAvailable");
        if (UnitsFor(b.Id).Any(e => e.Enabled || e.Batch is not null) || _workshopInstallations.Values.Any(w => w.Enterprise.Value == b.Id)) throw new RuleViolation("ProductionNotSafe");
        return b;
    }

    private void UpgradeBuilding(ActorState actor, CommandEnvelope c)
    {
        var b = OwnBuilding(actor, c.Action.Building);
        if(Development is not null&&b.Type.Kind==BuildingKind.Production){StartDevelopmentConstruction(actor,c,b);return;}
        if (ParallelWorkshops && b.Type.Kind == BuildingKind.Production) throw new RuleViolation("WorkshopExpansionNotAvailable");
        if(Storage is not null&&b.Type.Kind==BuildingKind.Warehouse){StartWarehouseConstruction(actor,c,b);return;}
        RequireActionLocation(actor, c.Action);
        var level = b.Type.Levels.SingleOrDefault(l => l.Level == checked(b.Level + 1)) ?? throw new RuleViolation("MaxLevel");
        var consumed = PrepareMaterialFlows(level.Materials);
        var tx = _economy.Begin(Tick);
        foreach (var material in level.Materials)
        {
            long fromBay=_service.TryGetValue((false,b.Id),out var bay)?Math.Min(material.Quantity,_economy.Inventories[bay.Bay].Free(material.ItemId)):0;
            if(fromBay>0)tx.RemoveFreeStock(bay!.Bay,material.ItemId,fromBay);
            long fromInput = Math.Min(material.Quantity-fromBay, _economy.Inventories[b.Input].Free(material.ItemId));
            if (fromInput > 0) tx.RemoveFreeStock(b.Input, material.ItemId, fromInput);
            long remainder = checked(material.Quantity - fromInput - fromBay);
            if (remainder > 0)
            {
                if (!b.Output.HasValue) throw new RuleViolation("NoStock");
                tx.RemoveFreeStock(b.Output.Value, material.ItemId, remainder);
            }
        }
        if (level.PriceMinor > 0) tx.Pay(actor.Account, _treasury, level.PriceMinor, "BuildingUpgrade");
        if (_enterprises.TryGetValue(b.Id, out var upgrading))
        {
            var recipe = _config.Recipes.Single(r => r.Id == level.RecipeId);
            _ = checked(level.StaffCapacity * upgrading.Group.Wage + recipe.EnergyPerBatchMinor);
            if (upgrading.Group.PendingWage is { } pending)
                _ = checked(level.StaffCapacity * pending + recipe.EnergyPerBatchMinor);
        }
        tx.SetCapacity(b.Input, level.InputCapacity);
        if (b.Output.HasValue) tx.SetCapacity(b.Output.Value, level.OutputCapacity);
        tx.Commit();
        b.Level = level.Level;
        foreach (var pair in consumed) _flows[pair.Key].ConstructionInput = pair.Value;
        if (_enterprises.TryGetValue(b.Id, out var e))
        {
            e.Recipe = _config.Recipes.Single(r => r.Id == level.RecipeId);
            e.Definition = e.Definition with { Level = b.Level, RecipeId = level.RecipeId,
                InputCapacity = level.InputCapacity, OutputCapacity = level.OutputCapacity,
                Capacity = level.StaffCapacity, WorkRateMultiplier = level.WorkRateMultiplier };
            e.Group.Capacity = level.StaffCapacity;
        }
        Emit("BuildingUpgraded", actor.Id, b.Id, money: level.PriceMinor, reason: b.Level.ToString(System.Globalization.CultureInfo.InvariantCulture), command: c.CommandId);
        EmitMaterialConsumption(actor.Id, b.Id, level.Materials, c.CommandId);
    }

    private void SetRecipe(ActorState actor, CommandEnvelope c)
    {
        var e = OwnProductionUnit(actor, c.Action);
        if (e.Enabled || e.Batch is not null) throw new RuleViolation("ProductionNotSafe");
        bool unlocked = _buildings.TryGetValue(ProductionParent(e.Definition.Id), out var b)
            ? Development is not null ? IndustryRecipeAvailable(b.Type.Id,c.Action.RecipeId,AvailableTechnology(b)) : b.Type.Levels.Any(l => l.Level <= b.Level && l.UnlockedRecipes.Contains(c.Action.RecipeId,StringComparer.Ordinal))
            : c.Action.RecipeId == e.Recipe.Id;
        if (Modernizing(e.Definition.Id))throw new RuleViolation("ConstructionInProgress");
        if (RecipeVersion(c.Action.RecipeId)>WorkshopVersion(e.Definition.Id))throw new RuleViolation("WorkshopVersionLocked");
        if (!unlocked) throw new RuleViolation("RecipeLocked");
        var recipe = _config.Recipes.Single(r => r.Id == c.Action.RecipeId);
        _ = checked(e.Group.Capacity * e.Group.Wage + recipe.EnergyPerBatchMinor);
        if (e.Group.PendingWage is { } pending)
            _ = checked(e.Group.Capacity * pending + recipe.EnergyPerBatchMinor);
        e.Recipe = recipe; e.Definition = e.Definition with { RecipeId = recipe.Id };
        Emit("RecipeChanged", actor.Id, e.Definition.Id, reason: recipe.Id, command: c.CommandId);
    }

    private PlotView[] LandViews()
    {
        // Один индекс для всего среза. Порядок приоритета совпадает с ExpansionClaim.
        var claimed=new Dictionary<Cell,long?>();
        if (Development!=null)
        {
            foreach(var b in _developmentBuildings.Values.Where(b=>b.Claimed&&!Demolished(b.Id)).OrderBy(b=>b.Id))
                foreach(var cell in b.Contour) claimed.TryAdd(cell,b.Id);
            foreach(var c in _storageConstruction.Values.Where(c=>c.Development!=null).OrderBy(c=>c.Id))
                foreach(var cell in c.Development!.Contour) claimed.TryAdd(cell,c.BuildingId==0?c.Id:c.BuildingId);
        }
        return _plots.Values.OrderBy(p => p.Definition.Id).Select(p => new PlotView(
        new(p.Definition.Id), p.Definition.Position, p.Definition.PriceMinor, p.Definition.IsCorridor,
        p.Owner.HasValue ? new ParticipantId(p.Owner.Value) : null, p.ReservedBy.HasValue ? new ParticipantId(p.ReservedBy.Value) : null,
        p.Until, p.Building.HasValue ? new BuildingId(p.Building.Value) : null,
        p.Definition.ShopParticipantId.HasValue ? new ParticipantId(p.Definition.ShopParticipantId.Value) : null, p.Definition.IsShopSite,claimed.GetValueOrDefault(p.Definition.Position))).ToArray();
    }
    private BuildingView[] BuildingViews(bool all=false) => _buildings.Values.Where(b=>all||!Demolished(b.Id)).OrderBy(b => b.Id).Select(b => new BuildingView(
        new(b.Id), new(b.Owner), b.Type.Id, b.Type.Kind, b.Level, b.Position, b.Footprint.ToArray(), new(b.Input),
        b.Output.HasValue ? new InventoryId(b.Output.Value) : null)).ToArray();
    private BuildingTypeDefinition[] CopyBuildingCatalog() => _buildingTypes.Values.OrderBy(t => t.Id, StringComparer.Ordinal)
        .Select(t => t with { Walls=t.Walls?.ToArray(), Footprint = t.Footprint.ToArray(), Levels = t.Levels.Select(l => l with { Materials = l.Materials.ToArray() }).ToArray() }).ToArray();

    private void ValidateLandInvariants()
    {
        foreach (var plot in _plots.Values)
            if ((plot.ReservedBy.HasValue != plot.Until.HasValue) ||
                (plot.ReservedBy.HasValue && (plot.Owner.HasValue || plot.Until <= Tick || !_actors.ContainsKey(plot.ReservedBy.Value))) ||
                (plot.Owner.HasValue && !_actors.ContainsKey(plot.Owner.Value)) ||
                (plot.Definition.IsCorridor && (plot.Owner.HasValue || plot.ReservedBy.HasValue || plot.Building.HasValue)))
                throw new InvalidOperationException("I17: invalid plot ownership/reservation");
        foreach (var b in _buildings.Values.Where(b=>!Demolished(b.Id)))
        {
            if (b.Footprint.Any(c => !_plotsByCell.TryGetValue(c, out var p) || p.Owner != b.Owner || p.Building != b.Id))
                throw new InvalidOperationException("I17: building footprint lost");
            var level = b.Type.Levels.Single(l => l.Level == b.Level);
            if (_economy.Inventories[b.Input].Owner != b.Owner || _economy.Inventories[b.Input].Position != b.Position ||
                _economy.Inventories[b.Input].Capacity != level.InputCapacity ||
                (b.Output.HasValue && (_economy.Inventories[b.Output.Value].Owner != b.Owner ||
                    _economy.Inventories[b.Output.Value].Position != b.Position ||
                    _economy.Inventories[b.Output.Value].Capacity != level.OutputCapacity ||
                    !_enterprises.TryGetValue(b.Id, out var e) || e.Definition.Level != b.Level || e.Group.Headcount > level.StaffCapacity)))
                throw new InvalidOperationException("Invalid building inventory/level");
        }
        foreach (var p in _plots.Values.Where(p => p.Building.HasValue))
            if (!_buildings.TryGetValue(p.Building!.Value, out var b) || !b.Footprint.Contains(p.Definition.Position))
                throw new InvalidOperationException("Orphan building footprint");
    }
}
