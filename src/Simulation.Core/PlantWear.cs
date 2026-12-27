namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Доли брака остаются за материалом здания даже при смене рецепта.
    private static (string Item,long Quantity,int Carry)[]? Defects(ServiceRecord row, RecipeDefinition recipe)
    {
        int percent=SupplyRules.Waste((int)(row.Damage/1000));
        if(percent==0)return null;
        return [..recipe.Ingredients.Select(x=>
        {
            long cost=checked(x.Quantity*percent+(row.Scrap?.GetValueOrDefault(x.ItemId)??0));
            return (x.ItemId,cost/100,(int)(cost%100));
        })];
    }

    // Владелец видит причину отказа уже выбранного цеха. Остатки дробного
    // брака и состояние соседних владельцев в наблюдение не попадают.
    private System.Collections.Immutable.ImmutableArray<WearRequirement> WearInputs(ServiceRecord row)
    {
        if (row.Kind!="plant" || SupplyProfile==null || SupplyRules.Waste((int)(row.Damage/1000))==0)
            return default;
        List<WearRequirement>? pending=null;
        foreach (var e in UnitsFor(row.Id))
        {
            if (e.Reason!="NoInputs" || !e.Enabled || e.Batch!=null) continue;
            if (MissingForWear(row,e.Recipe,_economy.Inventories[e.Input]) is {} part)
                (pending??=[]).Add(new(e.Definition.Id,e.Recipe.Id,part));
        }
        return pending==null ? default : [..pending.OrderBy(x=>x.Workshop)];
    }

    internal static MaterialCost? MissingForWear(ServiceRecord row,RecipeDefinition recipe,Inventory input)
    {
        var ingredients=recipe.Ingredients;
        if (ingredients.Any(x=>input.Free(x.ItemId)<x.Quantity) || Defects(row,recipe) is not {} losses) return null;
        for (int i=0;i<losses.Length;i++)
        {
            long required=checked(ingredients[i].Quantity+losses[i].Quantity);
            if (input.Free(losses[i].Item)<required) return new(losses[i].Item,required);
        }
        return null;
    }

    private void ServicePlant(BuildingState b,ServiceRecord row,IndustrialRules rules,long denominator)
    {
        // Один квант за здание и 199 за каждую фактически работавшую линию.
        // Замедление изношенного станка не уменьшает время его работы.
        int load=SupplyRules.ServiceLoad(row.Points/100);
        row.Load=load;
        row.Work+=row.Points;
        row.Points=0;
        bool overdue=false, warn=false;
        for(int i=0;i<Parts.Length;i++)
        {
            long rate=load*(long)ServiceUnits(i,b.Level);
            if(rate==0)continue;
            row.Meter[i]=checked(row.Meter[i]+rate);
            long due=row.Meter[i]/denominator;
            if(due>0)
            {
                long paid=Issue(row.Bay,b.Input,Parts[i],due,b.Owner,b.Id,"MaintenanceUsed");
                row.Meter[i]-=paid*denominator;
                row.Used[i]+=paid;
                overdue|=paid<due;
            }
            long stock=_economy.Inventories[row.Bay].Free(Parts[i])+_economy.Inventories[b.Input].Free(Parts[i]);
            warn|=row.Meter[i]+rate*rules.WarningTicks>=(stock+1)*denominator;
        }
        if(warn && !row.Warned)Emit("MaintenanceLow",b.Owner,b.Id);
        row.Warned=warn;
        if(overdue)
        {
            if(row.Warning++==0)Emit("MaintenanceDue",b.Owner,b.Id);
            long den=200L*rules.WearTicks;
            long delta=load*Scale+row.WearRemainder;
            row.Damage=Math.Min(Scale,row.Damage+delta/den);
            row.WearRemainder=row.Damage==Scale?0:delta%den;
            return;
        }
        if(row.Warning>0)Emit("MaintenanceSettled",b.Owner,b.Id);
        row.Warning=0;
        if(row.Damage==0) {row.Repair=0; row.WearRemainder=0; return;}
        // Новая задолженность приостанавливает ремонт. Восстановление возможно и при консервации.
        long recovery=Scale+row.Repair;
        row.Damage=Math.Max(0,row.Damage-recovery/rules.RepairTicks);
        row.Repair=recovery%rules.RepairTicks;
        if(row.Damage==0)
        {
            row.Repair=0;
            row.WearRemainder=0;
            Emit("PlantRestored",b.Owner,b.Id);
        }
    }
}
