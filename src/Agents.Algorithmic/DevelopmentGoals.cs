using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    private IEnumerable<Candidate> IndustryQuestCandidates(ControllerObservation o)
    {
        var d=o.Development;if(d is null)yield break;
        if(d.Quests.Count(q=>q.Status=="Active")<d.Rules.QuestSlots)
        foreach(var c in d.Choices.GroupBy(c=>c.ContractId).Select(g=>g.OrderBy(c=>c.Quantity).First()))
            yield return One("AcceptIndustryQuest","FundedDemand:"+c.ContractId,400000,new(ActionKind.AcceptIndustryQuest,ContractId:c.ContractId,BuildingTypeId:c.Industry,Quantity:c.Batches,OfferWindow:c.ReviewWindow));
    }
    // На свободном участке рядом с наземным складом может стоять транспорт.
    // При неоднозначном наблюдении нельзя адресовать стройматериалы наугад.
    internal static ControllerInventory? BuildSiteInventory(ControllerObservation o, Cell position)
    {
        ControllerInventory? ground = null;
        foreach (var i in o.Inventories)
        {
            if (i.Position != position || i.Id == o.Participant.InventoryId || i.Id == o.ProductionContent?.Pickup ||
                o.Buildings.Any(b => b.InputId == i.Id || b.OutputId == i.Id) ||
                o.Enterprises.Any(e => e.InputId == i.Id || e.OutputId == i.Id) ||
                o.Equipment.Any(m => m.StorageId == i.Id) ||
                o.OwnLogistics.Any(l => l.CargoInventory == i.Id) ||
                o.Fleet?.Vehicles.Any(v => v.Vehicle.CargoInventory == i.Id) == true) continue;
            if (ground is not null) return null;
            ground = i;
        }
        return ground;
    }

    internal IEnumerable<Candidate> DevelopmentCandidates(ControllerObservation o,string? second=null,Business? business=null)
    {
        // Та же программа, что у человека: сначала участие, затем поставка на терминал.
        if(o.ProvincialProgram is { Status: "Offered" } offered)
            yield return One("AcceptProvincialSupport",offered.IndustryId,500000,new(ActionKind.AcceptProvincialSupport));
        if(o.ProvincialProgram is { Status: "Open", SupplyCollected: false } open && o.ProductionContent is { } content)
        {
            var collect=new List<PlanStep>();
            Move(collect,o.Participant.Position,content.Terminal);
            collect.Add(new(new(ActionKind.CollectProvincialSupply)));
            yield return new("CollectProvincialSupply",open.IndustryId,480000,collect.ToArray());
        }
        if(o.ProvincialProgram is { NextStep: "sell" } selling && o.ProductionContent is { } market)
        {
            var made=o.Enterprises.FirstOrDefault(e=>e.CompletedBatches>0);
            if(made is not null)
            {
                var recipe=o.Map.Recipes.Single(r=>r.Id==made.RecipeId);
                var output=Inventory(o,made.OutputId);var pack=Carrier(o);
                long carried=Free(pack,recipe.OutputItem);
                long held=Free(output,recipe.OutputItem)+carried;
                if (RecipeStaffing(o)) held=Math.Min(held,carried+FreeVolume(pack)/Volume(o,recipe.OutputItem));
                var offer=BestOffer(o,recipe.OutputItem,Math.Max(1,Math.Min(held,recipe.OutputQuantity)),output.Position);
                var steps=new List<PlanStep>();
                if(offer is not null && held>0)
                {
                    long q=Math.Min(Math.Min(held,recipe.OutputQuantity),offer.RemainingQuantity);
                    long fromOutput=RecipeStaffing(o)?Math.Max(0,q-carried):Math.Min(q,Free(output,recipe.OutputItem));
                    if(fromOutput>0){Move(steps,o.Participant.Position,output.Position);steps.Add(new(new(ActionKind.Transfer,Source:output.Id,Destination:pack.Id,ItemId:recipe.OutputItem,Quantity:fromOutput)));}
                    Move(steps,fromOutput>0?output.Position:o.Participant.Position,offer.Position);
                    steps.Add(new(new(ActionKind.SellAvailableToCapital,ItemId:recipe.OutputItem,Quantity:q,OfferId:offer.Id)));
                    yield return new("SellProvincialOutput",selling.IndustryId,470000,steps.ToArray());
                }
                else if((!RecipeStaffing(o)||held>=recipe.OutputQuantity) && (carried>=recipe.OutputQuantity||Free(output,recipe.OutputItem)>=recipe.OutputQuantity))
                {
                    if(Free(pack,recipe.OutputItem)<recipe.OutputQuantity)
                    {Move(steps,o.Participant.Position,output.Position);steps.Add(new(new(ActionKind.Transfer,Source:output.Id,Destination:pack.Id,ItemId:recipe.OutputItem,Quantity:RecipeStaffing(o)?recipe.OutputQuantity-carried:recipe.OutputQuantity)));}
                    Move(steps,Free(pack,recipe.OutputItem)<recipe.OutputQuantity?output.Position:o.Participant.Position,market.Terminal);
                    steps.Add(new(new(ActionKind.SellProvincialOutput,ItemId:recipe.OutputItem,Quantity:recipe.OutputQuantity)));
                    yield return new("SellProvincialOutput",selling.IndustryId,470000,steps.ToArray());
                }
            }
        }
        var d=o.Development;if(d is null)yield break;var carrier=Carrier(o);var settings=_state.Settings;
        if(HasObligations(o)||o.Account.AvailableMinor<settings.CashReserveMinor||settings.ExpansionWeight==0)
        {
            if(ResearchObserver is not null)
                foreach(var building in o.Buildings.Where(b=>b.Kind==BuildingKind.Production))
                    Gate(building,HasObligations(o)?"OutstandingObligation":settings.ExpansionWeight==0?"ExpansionDisabled":"OperatingReserve",
                        o.Account.AvailableMinor,settings.CashReserveMinor);
            yield break;
        }

        void Gate(ControllerBuilding building,string reason,long? actual=null,long? required=null) =>
            ResearchObserver?.Invoke(new(o.Tick,Actor.Value,"NotGenerated","ExpandEnterprise",reason,Building:building.Id.Value,Actual:actual,Required:required));
        // Each plan stages one real backpack load and replans after receipt. No promised inventory IDs.
        Candidate? Supply(ControllerInventory destination,MaterialCost[] materials,string goal,string reason)
        {
            var missing=materials.FirstOrDefault(m=>Free(destination,m.ItemId)<m.Quantity);if(missing is null)return null;
            long q=Math.Min(missing.Quantity-Free(destination,missing.ItemId),Math.Min(FreeVolume(destination),FreeVolume(carrier))/Volume(o,missing.ItemId));
            long held=Math.Min(missing.Quantity-Free(destination,missing.ItemId),Free(carrier,missing.ItemId));
            List<PlanStep>? steps;Cell last;
            if(held>0){q=Math.Min(held,FreeVolume(destination)/Volume(o,missing.ItemId));steps=[];last=o.Participant.Position;}
            else{steps=Fetch(o with{Inventories=[..o.Inventories.Where(i=>i.Id!=destination.Id)]},missing.ItemId,q,out last);}
            if(steps is null||q<=0||Distance(o.Map,last,destination.Position)<0)return null;
            Move(steps,last,destination.Position);steps.Add(new(new(ActionKind.Transfer,Source:carrier.Id,Destination:destination.Id,ItemId:missing.ItemId,Quantity:q)));
            return new(goal,reason+":"+missing.ItemId,150000*settings.ExpansionWeight/100,steps.ToArray());
        }
        foreach(var b in o.Buildings.Where(b=>!UsesStrategicMedium&&b.Kind==BuildingKind.Production))
        {
            if(d.Projects.Any(p=>p.BuildingId==b.Id.Value)||o.Enterprises.Single(e=>e.Id.Value==b.Id.Value).ReasonCode=="PreparingDemolition")
            {Gate(b,"ExistingProjectOrDemolition");continue;}
            var type=o.BuildingTypes.Single(t=>t.Id==b.TypeId);var next=type.Levels.SingleOrDefault(l=>l.Level==b.Level+1);
            if(next is null){Gate(b,"NoNextLevel");continue;}
            long xp=d.Experience.Single(x=>x.Industry==b.TypeId).Total;
            if(!d.Rules.CanConstructLevel(b.TypeId,next.Level,xp))
            {Gate(b,"IndustryExperience",xp,d.Rules.ExpansionThreshold(b.TypeId,next.Level));continue;}
            var input=Inventory(o,b.InputId);var enterprise=o.Enterprises.Single(e=>e.Id.Value==b.Id.Value);
            var face=FacingOf(d,b.Position);
            var cells=next.Footprint.Select(c=>IndustrialParcels.Place(b.Position,face.X,face.Z,c.X,c.Z)).ToArray();var plots=cells.Select(c=>o.Plots.SingleOrDefault(p=>p.Position==c)).ToArray();
            if(plots.Any(p=>p is null||p.OwnerId is {} owner&&owner!=Actor||p.ReservedBy is {} reservation&&reservation!=Actor||p.BuildingId is {} occupied&&occupied!=b.Id))
            {Gate(b,"UnusableFootprint");continue;}
            if(o.Economics?.IndustrialParcels is { Version: 1 } && plots.Any(p=>p!.OwnerId is null))
            {Gate(b,"UnownedExpansionLand");continue;}
            long land=plots.Where(p=>p!.OwnerId is null).Sum(p=>ParcelPrice(o,p!));
            if(o.Account.AvailableMinor<next.PriceMinor+land+settings.CashReserveMinor)
            {Gate(b,"InsufficientAvailableBalance",o.Account.AvailableMinor,next.PriceMinor+land+settings.CashReserveMinor);continue;}
            // После подготовки цех не расходует сырьё. Полный вход (в том числе
            // бронь входящего рейса) тогда не освободится для стройматериалов.
            long required = next.Materials.Sum(m => Math.Max(0,m.Quantity-Free(input,m.ItemId))*Volume(o,m.ItemId));
            if (required > FreeVolume(input))
            {
                Gate(b,"ExpansionInputFull",FreeVolume(input),required);
                if (d.Preparing.Contains(b.Id.Value))
                    yield return One("ReleaseExpansion","FreeProductionInput",410000,
                        new(ActionKind.CancelExpansionPreparation,Building:b.Id));
                continue;
            }
            // До остановки действующего цеха нужен достижимый источник материалов.
            bool materialsPossible=next.Materials.All(m=>Free(input,m.ItemId)+Free(carrier,m.ItemId)>=m.Quantity||o.Inventories.Any(i=>i.Id!=input.Id&&Free(i,m.ItemId)>0)||o.Map.ResourceNodes.Any(n=>n.ItemId==m.ItemId&&AvailableResource(o,n))||o.ProductionContent?.Imports.Any(i=>i.ItemId==m.ItemId&&i.Remaining>0)==true);
            if (!materialsPossible)
            {
                Gate(b,"NoMaterialSource");
                if (d.Preparing.Contains(b.Id.Value))
                    yield return One("ReleaseExpansion","RecoverMissingMaterial",410000,
                        new(ActionKind.CancelExpansionPreparation,Building:b.Id));
                continue;
            }
            if(!d.Preparing.Contains(b.Id.Value)&&(enterprise.Workshops.Any(w=>w.Enabled||w.BatchId!=0)))
            {yield return One("ExpandEnterprise","Prepare:"+b.Id.Value,155000,new(ActionKind.PrepareEnterpriseExpansion,Building:b.Id));continue;}
            var plot=plots.FirstOrDefault(p=>p!.OwnerId is null);
            if(plot is not null){var steps=new List<PlanStep>();Move(steps,o.Participant.Position,b.Position);steps.Add(new(new(ActionKind.BuyExpansionLand,Building:b.Id,Plot:plot.Id)));yield return new("ExpandEnterprise","Land:"+plot.Id.Value,150000,steps.ToArray());continue;}
            if(Supply(input,next.Materials.ToArray(),"ExpandEnterprise","Materials:"+b.Id.Value) is {} supply){yield return supply;continue;}
            if(next.Materials.Any(m=>Free(input,m.ItemId)<m.Quantity)||enterprise.Workshops.Any(w=>w.Enabled||w.BatchId!=0)||enterprise.Installations.Length>0)
            {Gate(b,"MaterialsOrWorkshopNotReady");continue;}
            var build=new List<PlanStep>();Move(build,o.Participant.Position,b.Position);build.Add(new(new(ActionKind.UpgradeBuilding,Building:b.Id,Quantity:next.Level)));yield return new("ExpandEnterprise","PaidTier:"+next.Level,150000,build.ToArray());
        }
        if(second==null&&o.Enterprises.Length>0&&!UsesEconomicPlanning||d.Projects.Length>0)yield break;
        foreach(var type in o.BuildingTypes.Where(t=>t.Kind==BuildingKind.Production))
        {
            var level=type.Levels.Single(l=>l.Level==1);var recipe=o.Map.Recipes.Single(r=>r.Id==level.RecipeId);
            bool preferred=o.ProductionContent is null?recipe.Uses(settings.PreferredInput):level.UnlockedRecipes.Any(id=>o.Map.Recipes.Single(r=>r.Id==id).Uses(settings.PreferredInput));
            if(second!=null?second!=type.Id:o.Economics?.EnterpriseSupply is not null ? o.Economics.StartingIndustry!=type.Id :
                UsesEconomicPlanning?StartupIndustry(o)?.Id!=type.Id:!preferred||BestOffer(o,recipe.OutputItem,recipe.OutputQuantity,o.Participant.Position) is null)continue;
            bool provincial = NeedsProvincialParcel(o);
            var sites = o.Plots.Where(p=>p.BuildingId is null&&p.ExpansionFor is null&&!p.IsCorridor&&!p.IsShopSite&&p.ShopParticipantId is null&&(p.OwnerId is null||p.OwnerId==Actor)&&(p.ReservedBy is null||p.ReservedBy==Actor)&&
                (d.BuildAnchors.IsEmpty||d.BuildAnchors.Contains(p.Position)));
            bool Contour(PlotView candidate)
            {
                var facing=FacingOf(d,candidate.Position);
                return type.Levels.MaxBy(l=>l.Level)!.Footprint
                    .Select(c=>IndustrialParcels.Place(candidate.Position,facing.X,facing.Z,c.X,c.Z))
                    .All(c=>o.Plots.Any(p=>p.Position==c && p.BuildingId is null && p.ExpansionFor is null &&
                        (p.OwnerId is null || p.OwnerId==Actor) && (p.ReservedBy is null || p.ReservedBy==Actor)));
            }
            if(business?.Portfolio is {Stage:not "B"} planning && o.ProductionContent!=null && o.Retail!=null)
            {
                long subsidy=o.ProvincialProgram is {Status:"Open"} opening && opening.IndustryId==type.Id
                    ? opening.ParcelRemaining+opening.ConstructionRemaining : 0;
                var legal=sites.Where(p=>Contour(p) && (p.OwnerId!=null || !provincial || FreeProvincialParcel(o,p.Id))).ToArray();
                var planned=business.Industry?.Focus is {Plant:0} focus && focus.Sector==type.Id ?
                    o.Map.Recipes.FirstOrDefault(r=>r.Id==focus.Recipe)??recipe : recipe;
                sites=planning.Rank(business,type,planned,legal,subsidy);
            }
            foreach (var plot in sites.Select(p => (Plot: p, Distance: provincial
                         ? Distance(o.Map, o.Participant.Position, p.Position) : 0))
                     .Where(p => p.Distance >= 0).OrderBy(p => p.Plot.OwnerId == Actor ? 0 : 1)
                     .ThenBy(p => p.Distance).ThenBy(p => p.Plot.Id.Value).Select(p => p.Plot))
            {
                if(!Contour(plot))continue;
                long grant=o.ProvincialProgram is { Status: "Open", IndustryId: var funded } && funded==type.Id ? o.ProvincialProgram.ParcelRemaining+o.ProvincialProgram.ConstructionRemaining : 0;
                if(o.Account.AvailableMinor+grant<level.PriceMinor+ParcelPrice(o,plot)+settings.CashReserveMinor)continue;
                if (plot.OwnerId is null)
                {
                    if (provincial && !FreeProvincialParcel(o, plot.Id)) continue;
                    var steps = new List<PlanStep>();
                    Move(steps, o.Participant.Position, plot.Position);
                    steps.Add(new(new(ActionKind.BuyPlot, Plot: plot.Id)));
                    var purchase = new Candidate("BuildProduction", "Anchor:" + plot.Id.Value, 145000, steps.ToArray());
                    if (provincial && !Feasible(purchase, o)) continue;
                    yield return purchase;
                    break;
                }
                var ground=BuildSiteInventory(o,plot.Position);if(ground is null)continue;
                if(Supply(ground,level.Materials.ToArray(),"BuildProduction","Stage:"+plot.Id.Value) is {} supply){yield return supply;break;}
                if(level.Materials.Any(m=>Free(ground,m.ItemId)<m.Quantity))break;
                var build=new List<PlanStep>();Move(build,o.Participant.Position,plot.Position);build.Add(new(new(ActionKind.Build,Target:plot.Position,BuildingTypeId:type.Id)));yield return new("BuildProduction","Timed:"+plot.Id.Value,150000,build.ToArray());break;
            }
        }
    }

    private static bool NeedsProvincialParcel(ControllerObservation observation) =>
        observation.ProvincialProgram is { Status: "Open", ParcelRemaining: > 0 } &&
        observation.Economics?.IndustrialParcels is { Version: 1 };

    private static bool FreeProvincialParcel(ControllerObservation observation, PlotId id)
    {
        var anchor = observation.Plots.FirstOrDefault(p => p.Id == id);
        var development = observation.Development;
        if (anchor is null || development is null || !development.BuildAnchors.Contains(anchor.Position)) return false;
        var facing = FacingOf(development, anchor.Position);
        for (int depth = 0; depth < 3; depth++)
        for (int across = 0; across < 2; across++)
        {
            var cell = IndustrialParcels.Place(anchor.Position, facing.X, facing.Z, across, depth);
            if (!observation.Plots.Any(p => p.Position == cell && p.OwnerId is null && p.ReservedBy is null &&
                p.BuildingId is null && p.ExpansionFor is null && !p.IsCorridor && !p.IsShopSite && p.ShopParticipantId is null))
                return false;
        }
        return true;
    }

    private static Cell FacingOf(DevelopmentObservation development, Cell anchor)
    {
        if (development.BuildFacing.IsDefaultOrEmpty) return default;
        int index = development.BuildAnchors.IndexOf(anchor);
        return index < 0 || index >= development.BuildFacing.Length ? default : development.BuildFacing[index];
    }

    internal static long ParcelPrice(ControllerObservation observation, PlotView plot) =>
        IndustrialParcels.QuotedMinor(observation.Economics?.IndustrialParcels is { } rules ? new EconomicRules(IndustrialParcels: rules) : null,
            plot.IsShopSite, plot.ShopParticipantId is not null, plot.PriceMinor, plot.OwnerId is not null);
}
