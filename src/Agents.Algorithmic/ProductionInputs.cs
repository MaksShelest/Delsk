using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    private static bool RecipeStaffing(ControllerObservation o) => o.Economics?.Workshops?.RecipeStaffing == true;
    private static int Crew(ControllerObservation o, RecipeDefinition r, int? capacity = null) =>
        RecipeStaffing(o) ? Math.Min(capacity ?? r.RequiredStaff, r.RequiredStaff) : capacity ?? 5;

    // Запас, уже лежащий на входе, нельзя предлагать как источник очередной поставки туда же.
    private static ControllerObservation SupplySources(ControllerObservation o, ControllerInventory input) =>
        o with { Inventories = [..o.Inventories.Where(i => i.Id != input.Id)] };

    // У развёрнутой мобильной машины бункер и кузов имеют один ID.
    // Бункер доступен владельцу пешком. В пути и в управляемом кузове товар
    // забирать нельзя. Фактический свободный остаток дополнительно учитывает бронь.
    private static bool PersonalSupplyStore(ControllerObservation o, InventoryId id)
    {
        if (o.OwnLogistics.Any(l => l.CargoInventory == id &&
            (l.VehicleId == 0 || l.Trip is not null || l.Enabled || l.InboundEnabled))) return false;
        if (o.Equipment.FirstOrDefault(e => e.StorageId == id) is { } machine)
            return machine.Deployed != false && machine.Motion is null;
        return o.Fleet is null || o.Fleet.Vehicles.All(v => v.Vehicle.CargoInventory != id || v.State == "Parked");
    }

    private static bool BlockedHopper(ControllerObservation o, InventoryId id) =>
        o.Equipment.Any(m => m.StorageId == id && m.Deployed != false && m.ReasonCode == "NoOutputSpace");

    private long InputTarget(ControllerObservation o,ControllerInventory input,RecipeDefinition recipe,MaterialCost ingredient)
    {
        if(recipe.Ingredients.Length==1)return RecipeStaffing(o)
            ? Math.Max(ingredient.Quantity, _state.Settings.BatchQuantity) : _state.Settings.BatchQuantity;
        long volume=recipe.Ingredients.Sum(i=>checked(i.Quantity*Volume(o,i.ItemId)));
        long batches=Math.Max(1,Math.Min(input.Capacity/volume,_state.Settings.BatchQuantity/recipe.Ingredients.Sum(i=>i.Quantity)));
        return checked(batches*ingredient.Quantity);
    }
    private long InputSpace(ControllerObservation o,ControllerInventory input,RecipeDefinition recipe,string item)
    {
        long protectedVolume=recipe.Ingredients.Where(i=>i.ItemId!=item).Sum(i=>checked(Math.Max(0,i.Quantity-Free(input,i.ItemId))*Volume(o,i.ItemId)));
        return Math.Max(0,FreeVolume(input)-protectedVolume)/Volume(o,item);
    }
    private static long RecipeInputValue(ControllerObservation o,RecipeDefinition recipe)=>recipe.Ingredients.Sum(i=>checked(i.Quantity*BasePrice(o,i.ItemId)));
}
