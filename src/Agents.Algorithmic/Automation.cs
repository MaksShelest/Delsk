using Simulation.Core;

namespace Agents.Algorithmic;

// Храним только последние замеры и намерение. Остатки и полномочия всегда читаем заново.
public sealed record BusinessReview(long Tick=0,long Since=0,long Progress=0,string Milestone="",
    string Goal="",string Cause="",string[]? Samples=null,Cell? FailedSite=null,long AvoidUntil=0,
    long RetryRoute=0,string Preference="",long Until=0,long Enterprise=0,long LastProgress=0,long DriverReview=0);

public sealed partial class AlgorithmicController
{
    private static bool Automates(ControllerObservation o) => o.Economics?.Industry?.Automation == true;

    public System.Collections.Immutable.ImmutableArray<PolicyOption> InvestmentOptions(ControllerObservation o,EnterpriseView e)
    {
        List<PolicyOption> options=[new("Reserve","Reserve","Protect working capital",0,[],e.Id.Value.ToString())];
        long funds=o.Account.AvailableMinor-OperatingReserve(o);
        if(o.Fleet is {} fleet&&_state.Settings.LogisticsEnabled&&e.Enabled&&e.CompletedBatches>0&&
            fleet.OwnRequests.Length==0&&fleet.CatalogWaits.IsDefaultOrEmpty)
        {
            var recipe=o.Map.Recipes.Single(r=>r.Id==e.RecipeId);
            var types=o.EquipmentTypes.Where(t=>recipe.Ingredients.Any(i=>t.Accepts(i.ItemId))).Select(t=>t.Id).ToArray();
            if(_state.Settings.EquipmentWeight!=0&&!o.Equipment.Any(m=>types.Contains(m.TypeId))&&
                fleet.Models.Where(m=>types.Contains(m.EquipmentTypeId)&&m.EquipmentLevel==1).MinBy(m=>m.PriceMinor) is {} eq&&eq.PriceMinor<=funds)
                options.Add(new("Equipment","Equipment","Mechanize extraction",eq.PriceMinor,[],e.Id.Value.ToString()));
            if(_state.Settings.TransportWeight!=0&&!fleet.Vehicles.Any(v=>v.Model.EquipmentTypeId==null&&!v.Model.MaterialsOnly)&&
                fleet.Models.Where(m=>m.EquipmentTypeId==null&&!m.MaterialsOnly).MinBy(m=>m.PriceMinor) is {} truck&&truck.PriceMinor<=funds)
                options.Add(new("Freight","Freight","Automate freight",truck.PriceMinor,[],e.Id.Value.ToString()));
        }
        return [..options];
    }

    public string? InvestmentPriority => _state.Review?.Goal is "Reserve" or "Freight" or "Equipment" ? _state.Review.Goal : null;

    public void PreferInvestment(long enterprise,string preference,long until)
    {
        _state = _state with { Review=(_state.Review ?? new()) with
            { Enterprise=enterprise,Preference=preference,Until=until } };
    }

    private string Preference(ControllerObservation o, EnterpriseView e) =>
        _state.Review is {} r && r.Enterprise==e.Id.Value && o.Tick<r.Until ? r.Preference : "";

    private void ReviewBusiness(ControllerObservation o)
    {
        var old = _state.Review ?? new();
        if (old.Tick>0 && o.Tick-old.Tick<40) return;
        var e=o.Enterprises.FirstOrDefault();
        var route=o.Retail?.Routes.FirstOrDefault();
        long progress=(e?.CompletedBatches ?? 0)+(route?.Cycles ?? 0)+o.Equipment.Sum(m=>m.CompletedCycles);
        string milestone=$"{o.ProvincialProgram?.NextStep}/{o.Buildings.Length}/{o.Development?.Projects.Length}/{e?.Staff}/{o.Economics?.Handcart!=null}/{o.OwnLogistics.Length}";
        bool changed=progress!=old.Progress || milestone!=old.Milestone;
        long last=changed ? o.Tick : old.LastProgress;
        bool stalled=o.Tick-last>=320;
        string cause="Opening";
        if(e!=null)
        {
            var recipe=o.Map.Recipes.First(r=>r.Id==e.RecipeId);
            var input=Inventory(o,e.InputId);
            bool hungry=recipe.Ingredients.Any(i=>Free(input,i.ItemId)+FreightDue(o,input.Id,i.ItemId)<i.Quantity);
            var machine=o.Equipment.FirstOrDefault(m=>o.EquipmentTypes.Single(t=>t.Id==m.TypeId).Accepts(recipe.Ingredients[0].ItemId));
            cause=o.Account.AvailableMinor<OperatingReserve(o) ? "Reserve" :
                route?.State=="NoDriver" ? "NoDriver" :
                e.Staff<recipe.MinimumStaff ? "NoStaff" :
                FreeVolume(Inventory(o,e.OutputId))<recipe.OutputQuantity*Volume(o,recipe.OutputItem) ? "Sales" :
                !o.CapitalOffers.Any(x=>x.ItemId==recipe.OutputItem&&x.RemainingQuantity>0) ? "Demand" :
                machine?.ReasonCode is "ResourceDepleted" or "NoSupplies" or "WornOut" ? machine.ReasonCode :
                !hungry ? "Capacity" : machine?.ReasonCode=="NoOutputSpace" ?
                    route==null ? "Freight" : "Throughput" : machine==null ? "Equipment" : "Extraction";
        }
        string[] samples=[..(old.Samples ?? []).TakeLast(7),cause];
        bool review=old.Goal=="" || o.Tick-old.Since>=320 || stalled || cause is "Freight" or "Sales" or "NoDriver" && old.Cause!=cause;
        var dominant=review ? samples.GroupBy(x=>x).OrderByDescending(g=>g.Count()).ThenByDescending(g=>g.Key==cause).First().Key : old.Goal;
        if(cause is "Freight" or "Sales" or "NoDriver" or "Reserve")dominant=cause;
        if(review || changed && old.Tick-old.LastProgress>=280)
            ResearchObserver?.Invoke(new(o.Tick,Actor.Value,stalled?"Recovery":changed&&old.Tick-old.LastProgress>=280?"Recovered":"ReviewBusiness",
                dominant,stalled ? _state.Goal+"/"+_state.Reason : cause,Actual:progress,Required:o.Tick-last));
        if(stalled&&!o.Participant.Busy && !HasObligations(o))
            _state=_state with { Plan=[],NextStep=0,SuspendedPlan=[],BlockedGoal="",NextDecisionTick=o.Tick };
        _state=_state with { Review=old with { Tick=o.Tick,Since=review?o.Tick:old.Since,
            Progress=progress,Milestone=milestone,LastProgress=last,Goal=dominant,Cause=cause,Samples=samples } };
    }

    private static bool Routed(ControllerObservation o,InventoryId inventory,string item,bool load) =>
        Automates(o)&&o.Retail?.Routes.Any(r=>!r.Paused&&r.State is not ("NoDriver" or "NoMoney")&&
            r.Plan.Stops.Any(s=>s.Actions.Any(a=>a.Inventory==inventory.Value&&a.Item==item&&a.Load==load)))==true;

    private Candidate? RecurringFreight(ControllerObservation o, EnterpriseView e, RecipeDefinition recipe,
        LogisticsView line,RetailView market,ControllerBuilding? shop,long funds)
    {
        if(o.Tick<(_state.Review?.RetryRoute ?? 0))return null;
        var driver=o.EmploymentGroups.Single(g=>g.Id==line.GroupId);
        if(funds<Math.Max(1,driver.WageMinor)*60)return null;
        var vehicle=o.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==line.VehicleId);
        long capacity=vehicle.Model.CapacityVolume, extraction=0, batchVolume=0;
        var input=Inventory(o,e.InputId);
        long travel=0;
        Cell at=input.Position;
        List<FreightStop> stops=[];
        List<CargoAction> plant=[];
        foreach(var part in recipe.Ingredients.Take(2))
        {
            var item=part.ItemId;
            var machine=o.Equipment.FirstOrDefault(m=>m.Deployed==true&&m.Motion==null&&
                o.Resources.Any(r=>r.Position==m.Position&&r.ItemId==item));
            var receipt=market.Waiting.FirstOrDefault(r=>r.Item==item);
            if(machine==null&&receipt==null)continue;
            long source=machine?.StorageId.Value ?? receipt!.Inventory;
            var store=Inventory(o,new(source));
            travel+=TravelTicks(o,at,store.Position);
            at=store.Position;
            batchVolume+=part.Quantity*Volume(o,item);
            if(machine!=null)
            {
                var level=o.EquipmentTypes.Single(t=>t.Id==machine.TypeId).Levels.Single(x=>x.Level==machine.Level).ForResource(item);
                extraction=Math.Max(extraction,LoadShare(level.CycleTicks,part.Quantity,level.CycleQuantity));
            }
            stops.Add(new([new(source,item,true,Optional:machine==null&&recipe.Ingredients.Length>1)]));
            plant.Add(new(e.InputId.Value,item,false));
        }
        string product=recipe.OutputItem;
        var shelf=market.Offers.FirstOrDefault(s=>s.Seller==Actor.Value&&s.Shelf.Item==product&&s.Shelf.Open&&s.Shelf.Target!=null);
        bool stock=shop is {Level:>=2} && shelf!=null && shelf.Revenue>0;
        bool sale=stock || stops.Count==0 && _state.Settings.FutureContractsEnabled &&
            o.CapitalOffers.Any(a=>a.ItemId==product&&a.RemainingQuantity>0);
        if(!sale&&stops.Count==0)return null;
        if(sale)plant.Add(new(e.OutputId.Value,product,true,Optional:stops.Count>0));
        stops.Add(new([..plant]));
        if(sale)stops.Add(new([new(stock?shop!.InputId.Value:0,product,false)]));
        travel+=TravelTicks(o,at,input.Position);
        if(sale)travel+=2*TravelTicks(o,input.Position,stock?Inventory(o,shop!.InputId).Position:o.ProductionContent!.Terminal);
        long rate=Math.Max(1,o.Fleet.LoadingRate(vehicle.Model,vehicle.Vehicle.HandlingLevel));
        long turn=travel+2*((capacity+rate-1)/rate);
        long cycle=Math.Max(1,recipe.FullStaffTicks);
        long batches=batchVolume==0?1:Math.Max(1,capacity/batchVolume);
        // Порог выше на длинном плече. Срочный выезд остаётся доступен при нехватке компонента.
        int minimum=turn>cycle*batches?70:50;
        int wait=(int)Math.Clamp(Math.Max(turn/2,extraction*batches/2),15,120);
        int target=(int)Math.Clamp(batches+(turn+cycle-1)/cycle,8,100);
        if(funds<driver.WageMinor*turn)return null;
        return One("TruckRoute",sale?"Distribution":"Supply",215000,new(ActionKind.SetItinerary,
            VehicleId:line.VehicleId,Route:new("Предприятие "+e.Id.Value,[..stops],true,LoadSplit.Equal,new(minimum,wait,target))));
    }
}
