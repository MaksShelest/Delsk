using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    private IEnumerable<Candidate> RecipeCandidates(ControllerObservation o)
    {
        if(HasObligations(o))yield break;
        if(o.ProductionContent is {} content)
        {
            foreach(var parent in o.Enterprises)
            foreach(var line in ProductionWorkplaces(parent))
            {
                var unit=line.Unit;if(unit.BatchId!=0||content.Projects.Any(p=>p.Workshop==line.Workshop)||o.Development!.Preparing.Contains(parent.Id.Value))continue;
                var b=o.Buildings.Single(b=>b.Id.Value==parent.Id.Value);var type=o.BuildingTypes.Single(t=>t.Id==b.TypeId);
                int tech=o.Development.Experience.Single(x=>x.Industry==b.TypeId).TechnologyLevel,version=content.Technologies.SingleOrDefault(t=>t.Workshop==line.Workshop)?.Version??1;
                var input=Inventory(o,parent.InputId);var output=Inventory(o,parent.OutputId);var group=o.EmploymentGroups.Single(g=>g.Id==line.Group);
                long Net(RecipeDefinition r)
                {
                    var offer=BestOffer(o,r.OutputItem,r.OutputQuantity,b.Position);long price=offer?.UnitPriceMinor??(UsesEconomicPlanning?o.CapitalPrices.Where(p=>p.ItemId==r.OutputItem).Select(p=>p.UnitPriceMinor).DefaultIfEmpty(0).Max():0);if(price<=0)return long.MinValue/1000000;
                    return checked(r.OutputQuantity*price-RecipeInputValue(o,r)-r.EnergyPerBatchMinor-WorkshopRules.Payroll(o.Economics?.Workshops,group.WageMinor,Crew(o,r)*r.FullStaffTicks));
                }
                var current=o.Map.Recipes.Single(r=>r.Id==unit.RecipeId);RecipeDefinition? best=null;
                foreach(var id in type.Levels.Where(l=>l.Level<=tech).SelectMany(l=>l.UnlockedRecipes).Distinct(StringComparer.Ordinal))
                {
                    var r=o.Map.Recipes.Single(r=>r.Id==id);if(content.Rules.Versions.Single(v=>v.RecipeId==id).Version>version||Net(r)<=0||
                        r.Ingredients.Sum(i=>i.Quantity*Volume(o,i.ItemId))>input.Capacity||r.OutputQuantity*Volume(o,r.OutputItem)>output.Capacity)continue;
                    if(!r.Ingredients.All(m=>o.Inventories.Any(i=>Free(i,m.ItemId)>=m.Quantity)||o.Map.ResourceNodes.Any(n=>n.ItemId==m.ItemId&&AvailableResource(o,n))||content.Imports.Any(i=>i.ItemId==m.ItemId&&i.Remaining>=m.Quantity)))continue;
                    if(best is null||(Int128)Net(r)*best.FullStaffTicks>(Int128)Net(best)*r.FullStaffTicks)best=r;
                }
                var directed=DirectedRecipe(o,b.TypeId,type,tech,input,output);if(directed is not null)best=directed;
                if(best is null||best.Id==current.Id)continue;var plan=new List<PlanStep>();if(unit.Enabled)plan.Add(new(new(ActionKind.SetProductionEnabled,Enterprise:parent.Id,WorkshopId:line.Workshop,Enabled:false)));
                plan.Add(new(new(ActionKind.SetRecipe,Enterprise:parent.Id,WorkshopId:line.Workshop,RecipeId:best.Id)));plan.Add(new(new(ActionKind.SetProductionEnabled,Enterprise:parent.Id,WorkshopId:line.Workshop,Enabled:true)));
                yield return new("SelectRecipe",best.Id,135000*_state.Settings.ProductionWeight/100,plan.ToArray());
            }
            yield break;
        }
        foreach(var e in o.Enterprises.Where(e=>e.BatchId==0 && e.ReasonCode!="NoOutputSpace"))
        {
            var b=o.Buildings.SingleOrDefault(b=>b.Id.Value==e.Id.Value);if(b is null)continue;
            var current=o.Map.Recipes.Single(r=>r.Id==e.RecipeId);
            var offer=BestOffer(o,current.OutputItem,current.OutputQuantity,Inventory(o,e.OutputId).Position);if(offer is null)continue;
            var group=o.EmploymentGroups.Single(g=>g.Id.Value==e.Id.Value);
            long Duration(RecipeDefinition r)=>checked((r.FullStaffTicks+e.WorkRateMultiplier-1)/e.WorkRateMultiplier);
            long Net(RecipeDefinition r)=>checked(r.OutputQuantity*offer.UnitPriceMinor-RecipeInputValue(o,r)-r.EnergyPerBatchMinor-
                WorkshopRules.Payroll(o.Economics?.Workshops,group.WageMinor,Crew(o,r,e.StaffCapacity)*Duration(r)));
            var best=current;
            foreach(string id in o.BuildingTypes.Single(t=>t.Id==b.TypeId).Levels.Where(l=>l.Level<=(o.Development?.Experience.Single(x=>x.Industry==b.TypeId).TechnologyLevel??b.Level)).SelectMany(l=>l.UnlockedRecipes).Distinct(StringComparer.Ordinal))
            {
                var r=o.Map.Recipes.Single(r=>r.Id==id);if(r.OutputItem!=current.OutputItem || Net(r)<=0)continue;
                if((Int128)Net(r)*Duration(best)>(Int128)Net(best)*Duration(r))best=r;
            }
            if(best.Id==current.Id)continue;
            var steps=new List<PlanStep>();
            if(e.Enabled)steps.Add(new(new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:false)));
            steps.Add(new(new(ActionKind.SetRecipe,Enterprise:e.Id,RecipeId:best.Id)));
            if(e.Enabled)steps.Add(new(new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:true)));
            yield return new("SelectRecipe",best.Id,135000*_state.Settings.ProductionWeight/100,steps.ToArray());
        }
    }
    /// <summary>Программа уже привезла сырьё конкретного рецепта. Его и нужно поставить, даже если другой рецепт дороже.</summary>
    private RecipeDefinition? DirectedRecipe(ControllerObservation o,string industry,ControllerBuildingType type,int tech,ControllerInventory input,ControllerInventory output)
    {
        if(o.ProvincialProgram is not {} program||program.IndustryId!=industry)return null;
        var direction=StartingSpecializations.ForProgram(program.IndustryId);if(direction is null)return null;
        if(!type.Levels.Where(l=>l.Level<=tech).SelectMany(l=>l.UnlockedRecipes).Contains(direction.RecipeId))return null;
        var recipe=o.Map.Recipes.Single(r=>r.Id==direction.RecipeId);
        if(recipe.Ingredients.Sum(i=>i.Quantity*Volume(o,i.ItemId))>input.Capacity||recipe.OutputQuantity*Volume(o,recipe.OutputItem)>output.Capacity)return null;
        return recipe;
    }
}
