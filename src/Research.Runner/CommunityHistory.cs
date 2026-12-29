using Simulation.Core;

internal sealed record CommunitySample(long Tick,CommunityView City,AssetSample[] Assets,SupplySample[] Market);
internal sealed record AssetSample(long Actor,ConditionView Asset,int Level,long Staff,long Capacity,long Batches);
internal sealed record SupplySample(long Actor,string Item,long Quantity,long Funded,long Limit,long Units,long Available,
    long MinimumPrice,string Constraint,long Waiting,long Vehicles);
internal sealed record InputSample(long Tick,long Actor,long Enterprise,string Item,long Input,long OutputFreeVolume,
    long Machines,long InTransit,long Waiting,long LocalUnits,long Orderable,long? ImportUnits,long OwnFree,
    InputContext? Context=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    long? DirectInTransit=null);
internal sealed record InputContext(long Required,long InHand,long InVehicle,long Reserved,long Harvestable,
    long InputRoom,bool Busy,int IdleVehicles,long Demand,long Price,long Funds);
internal sealed record PaymentSample(long Start,long End,string From,string To,string Reason,long Minor,int Entries);

// Состояние на правой границе окна. Обороты только за прошедший интервал.
// Курсор журнала и неполное окно восстанавливаются вместе с транспортной диагностикой.
internal sealed class CommunityHistory
{
    public List<CommunitySample> Samples {get;init;}=[];
    public List<PaymentSample> Payments {get;init;}=[];
    public List<InputSample> Inputs {get;init;}=[];
    private Dictionary<string,RecipeDefinition>? _recipes;
    public int Cursor {get;set;}

    public void Take(SimulationEngine engine,WorldView world)
    {
        if(engine.Community(includeWindow:false) is not {} city||Samples.LastOrDefault()?.Tick==world.Tick)return;
        long start=Samples.LastOrDefault()?.Tick??0;
        var accounts=world.Accounts.ToDictionary(x=>x.Id,x=>x.Kind);
        List<AssetSample> assets=[];
        List<SupplySample> market=[];
        var sites=engine.ResourceSites();
        bool rights=ResourceRightsRules.Applies(engine.EconomyRules);
        foreach(var actor in world.Participants)
        {
            accounts[actor.AccountId]="actor-"+actor.Id.Value;
            var view=engine.RetailOf(actor.Id)!;
            foreach(var asset in view.Service)
            {
                var plant=world.Enterprises.FirstOrDefault(e=>asset.Kind=="plant"&&e.Id.Value==asset.Id);
                assets.Add(new(actor.Id.Value,asset,plant?.Level??world.Buildings.FirstOrDefault(b=>b.Id.Value==asset.Id)?.Level??1,
                    plant?.Staff??0,plant?.StaffCapacity??0,plant?.CompletedBatches??0));
            }
            // Наличие в разных местах может пересекаться. В пути учитываем только
            // маршрут к указанному приёмнику. Запасы и листинги не означают доступность по цене.
            _recipes??=engine.Configuration().Recipes.ToDictionary(x=>x.Id);
            var content=engine.ProductionContentOf(actor.Id);
            long Free(InventoryId id,string item)
            {
                var store=world.Inventories.First(x=>x.Id==id);
                return store.Stock.Where(v=>v.ItemId==item).Sum(v=>v.Quantity-v.Reserved);
            }
            foreach (var e in world.Enterprises.Where(e=>e.OwnerId==actor.Id))
            {
                var items=e.Workshops.IsDefaultOrEmpty ? new[]{e.RecipeId} : e.Workshops.Select(w=>w.RecipeId);
                var output=world.Inventories.First(i=>i.Id==e.OutputId);
                foreach(var item in items.SelectMany(id=>_recipes[id].Ingredients).Select(i=>i.ItemId).Append("box").Distinct())
                {
                    long direct=0, planned=0;
                    foreach (var l in world.Logistics)
                    {
                        if (l.OwnerId!=actor.Id) continue;
                        if (l.Trip is {} trip) direct+=InputTransit.Direct(trip,e.InputId,item);
                        else if (engine.ActiveRoute(l.VehicleId) is {} route)
                            planned+=InputTransit.Planned(route,e.InputId,item,Free(l.CargoInventory,item));
                    }
                    var listings=view.Offers.Where(x=>x.Seller!=actor.Id.Value && x.Shelf.Item==item).ToArray();
                    long pickup=content?.Pickup is { } id ? Free(id,item) : 0;
                    var input=world.Inventories.First(i=>i.Id==e.InputId);
                    var carriers=world.Logistics.Where(l=>l.OwnerId==actor.Id && l.VehicleId>0).ToArray();
                    long reserved=world.Inventories.Where(i=>i.OwnerId==actor.Id).SelectMany(i=>i.Stock)
                        .Where(x=>x.ItemId==item).Sum(x=>x.Reserved);
                    long harvestable=sites.Where(x=>x.ItemId==item && ResourceRightsRules.Manual(rights,x.Public,
                        x.Owner?.Value,x.Tenant?.Value,x.LeaseUntil,actor.Id.Value,world.Tick)).Sum(x=>x.Stock-x.Reserved);
                    long required=items.SelectMany(id=>_recipes[id].Ingredients).Where(i=>i.ItemId==item).Sum(i=>i.Quantity);
                    var context=new InputContext(required,Free(actor.InventoryId,item),carriers.Sum(l=>Free(l.CargoInventory,item)),
                        reserved,harvestable,input.Capacity-input.OccupiedVolume-input.ReservedCapacity,actor.Busy,
                        carriers.Count(l=>l.Trip==null && engine.ActiveRoute(l.VehicleId) is null or {Paused:true}),
                        view.Demand.Where(n=>n.Buyer==actor.Id.Value && n.Item==item).Sum(n=>n.Funded),
                        content?.Rules.Imports.FirstOrDefault(x=>x.ItemId==item)?.UnitPriceMinor??0,
                        world.Accounts.Single(a=>a.Id==actor.AccountId).AvailableMinor);
                    Inputs.Add(new(world.Tick,actor.Id.Value,e.Id.Value,item,Free(e.InputId,item),
                        output.Capacity-output.OccupiedVolume-output.ReservedCapacity,
                        world.Equipment.Where(x=>x.OwnerId==actor.Id).Sum(x=>Free(x.StorageId,item)),direct+planned,
                        pickup+view.Waiting.Where(x=>x.Buyer==actor.Id.Value&&x.Item==item).Sum(x=>x.Remaining),
                        listings.Sum(x=>x.Units),listings.Sum(x=>x.CanOrder),
                        content?.Imports.FirstOrDefault(x=>x.ItemId==item)?.Remaining,
                        world.Inventories.Where(i=>i.OwnerId==actor.Id).SelectMany(i=>i.Stock)
                            .Where(x=>x.ItemId==item).Sum(x=>x.Quantity-x.Reserved),context,direct));
                }
            }
            foreach(var need in view.Demand.Where(d=>d.Buyer==actor.Id.Value))
            {
                var offers=view.Offers.Where(x=>x.Seller!=actor.Id.Value&&x.Shelf.Item==need.Item).ToArray();
                var units=offers.Sum(x=>x.Units);
                var available=offers.Where(x=>x.Shelf.Price<=need.Ceiling).Sum(x=>x.CanOrder);
                var price=offers.Where(x=>x.Units>0).Select(x=>x.Shelf.Price).DefaultIfEmpty().Min();
                market.Add(new(actor.Id.Value,need.Item,need.Quantity,need.Funded,need.Ceiling,units,available,price,
                    need.Quantity==0?"Covered":need.Funded==0?"Reserve":offers.Length==0?"NoListing":units==0?"Empty":
                    price>need.Ceiling?"Price":available==0?"PickupSpace":"Available",
                    view.Waiting.Where(x=>x.Item==need.Item).Sum(x=>x.Remaining),view.Service.Count(s=>s.Kind=="vehicle")));
            }
        }
        Samples.Add(new(world.Tick,city,[..assets],[..market]));
        string Label(AccountId id)=>id.Value==0?"External":accounts.GetValueOrDefault(id,"Escrow");
        foreach(var g in engine.LedgerSince(Cursor).GroupBy(x=>(From:Label(x.DebitAccount),To:Label(x.CreditAccount),x.Reason)))
            Payments.Add(new(start,world.Tick,g.Key.From,g.Key.To,g.Key.Reason,g.Sum(x=>x.AmountMinor),g.Count()));
        Cursor=engine.HistoryCounts.Postings;
    }
}
