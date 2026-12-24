namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только журнал исследователя. Снимок перед импортом или окончательным
    // отказом. Наблюдения могут пересекаться и не прибавляются к дефициту.
    private void ObserveLocal(string channel,string item,long missing,long ceiling,long available,long entity=0)
    {
        if (missing<=0 || Policy?.Institutions==null && Exchange==null && Policy?.DurableWait is not >0) return;
        var evidence=new List<string>();
        var recipes=_config.Recipes.Where(r=>r.OutputItem==item).Select(r=>r.Id).ToHashSet();
        var industries=Development!.Industries.Where(ind=>ind.Products.Any(p=>p.ItemId==item)).Select(ind=>ind.Id).ToHashSet();
        var plants=_buildings.Values.Where(b=>industries.Contains(b.Type.Id) && !Demolished(b.Id)).ToArray();
        var lines=ProductionUnits().Where(e=>recipes.Contains(e.Recipe.Id)).ToArray();
        if (plants.Length==0 && lines.Length==0 && !_config.ResourceNodes.Any(r=>r.ItemId==item)) evidence.Add("NoProducer");
        if (plants.Length>0 && lines.Length==0) evidence.Add("OtherRecipe");
        if (lines.Length>0 && lines.All(e=>e.Batch==null && e.Reason!="Working")) evidence.Add("Idle");
        if (lines.Any(e=>e.Batch==null && e.Recipe.Ingredients.Any(x=>_economy.Inventories[e.Input].Free(x.ItemId)<x.Quantity)))
            evidence.Add("NoInputs");
        if (lines.Any(e=>e.Group.Headcount<ProductionMinimum(e))) evidence.Add("NoStaff");
        var offers=_shelves.Values.Where(s=>s.Open && s.Item==item).Select(s=>ListingFor(s,0)).ToArray();
        long posted=offers.Sum(o=>o.Units);
        var shelves=_buildings.Values.Where(b=>b.Type.Kind==BuildingKind.Shop).Select(b=>b.Input).ToHashSet();
        if (offers.Length==0) evidence.Add("NoListing");
        if (posted<missing) evidence.Add("Volume");
        if (offers.Any(o=>o.Units>0 && o.Shelf.Price>ceiling)) evidence.Add("Price");
        if (_economy.Inventories.Values.Any(i=>i.Reservations.Values.Any(r=>r.Item==item))) evidence.Add("Reserved");
        bool stored=_economy.Inventories.Values.Any(i=>!shelves.Contains(i.Id) && i.Free(item)>0);
        if (stored && posted==0) evidence.Add("StockOffShelf");
        if (available<offers.Where(o=>o.Units>0 && o.Shelf.Price<=ceiling)
            .Select(o=>o.Shelf.Price).DefaultIfEmpty(Math.Min(ceiling,_items[item].BasePriceMinor)).Min()*missing)
            evidence.Add("BudgetAtQuote");
        if (_vehicles.Values.Any(v=>VehicleCargo(v).Count(item)>0)) evidence.Add("VehicleCargo");
        if (stored && posted<missing) evidence.Add("?Transport");
        if (evidence.Count==0) evidence.Add("Unresolved");
        Emit("LocalSupplyGap",entity:entity,item:item,quantity:missing,money:available,
            reason:channel+"|"+string.Join('|',evidence));
    }
}
