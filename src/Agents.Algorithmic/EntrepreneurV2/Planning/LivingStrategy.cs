using Simulation.Core;

namespace Agents.Algorithmic;

internal static class LivingStrategy
{
    internal static void Review(Business b,Options options,LivingRules rules)
    {
        if (!b.Settings.LogisticsEnabled || b.O.Retail is not {} market) return;
        var plan=b.Plan!;
        if(b.Stable) plan.Repairs?.Request(b,options);
        if (b.Portfolio?.StockReview==true && b.Settings.TradeEnabled) PreviousStock.Review(b,options,rules);
        foreach (var l in b.Lines.DistinctBy(x=>(x.Id,x.Product)))
        {
            if (b.Preparing(l) || market.Wholesale.Any(w=>w.Order.Seller==b.Actor && w.Order.Item==l.Product &&
                (w.Order.Status is "Active" or "Offered" || b.Tick-w.Order.Start<rules.StrategyTicks))) continue;
            long stock=Business.Free(l.Output,l.Product);
            long free=LocalTrade.Surplus(b,l.Output,l.Product,stock);
            long batch=l.Recipe.OutputQuantity;
            bool pickup=b.Development && l.Product=="spare" && b.Settings.TradeEnabled;
            if (pickup) free=Math.Min(free,InventoryPolicy.Evaluate(b,l.Product).Free);
            if (free<(pickup?1:2*batch) || !pickup && !l.Full && b.Outlook(l.Product).Business==0) continue;
            long floor=Economics.Ask(b,LocalTrade.Cost(b,l),1);
            long price=Math.Max(b.Orders(l.Product).FirstOrDefault()?.UnitPriceMinor??0,b.Base(l.Product)*95/100);
            if (price<=floor) continue;
            options.Add(l,"OfferWholesale","OpenStock",l.Product,free,stock,(price-floor)*free,0,1,1,
                [new(ActionKind.OfferWholesale,Building:new(l.Id),ItemId:l.Product,Quantity:free,UnitPriceMinor:price,
                    Wholesale:new(0,Math.Max(1,batch/2),Math.Min(3*rules.StrategyTicks,market.Supply!.MaxTerm),stock-free))],
                key:$"public:{l.Id}:{l.Product}");
        }
        foreach (var l in b.Lines.DistinctBy(x=>x.Id))
        {
            var goal=Series.Instruction(b,l);
            if (b.Development && l.Plant.Delegation is {} assignment)
            {
                if (!b.Portfolio!.OwnOrder(l.Id,assignment.Command)) continue;
                if (Restore(b,l,rules,options,assignment.Policy,goal)) continue;
            }
            if (goal!=null && l.Plant.Delegation?.Policy is {Planned:true,Supply:true,Paused:false} current &&
                !b.Preparing(l) && !Series.Pressure(b,l) &&
                (current.Target==null || current.Target.Until<=b.Tick || current.Target.Recipe!=goal.Recipe) &&
                l.Margin>0 && l.Paid>0)
            {
                options.Add(l,"SupplySeries","ConsumptionRate",l.Product,goal.Batches,goal.Reorder,l.Margin,0,1,0,
                    [new(ActionKind.SetSupplyPolicy,Enterprise:l.Plant.Id,Mandate:current with
                    {
                        Target=goal, Stock=Series.Repeated(b,l)?StockMode.Series:StockMode.Standard,
                        BudgetMinor=b.Stable ? current.BudgetMinor : rules.DelegatePurchases ?
                            Math.Clamp((b.Cash-Investment.WorkingCapital(b))/2,0,rules.PurchasingMinor) : 0,
                        Capital=b.Stable ? current.Capital : rules.DelegatePurchases && !b.O.Equipment.Any(m=>m.Deployed==true &&
                            l.Recipe.Uses(m.ResourceItem??"")),
                        CeilingMinor=b.Stable ? current.CeilingMinor : Ceiling(b,l,rules)
                    })]);
            }
            if (!b.Balanced && b.Cooperative && l.Plant.Delegation?.Policy is
                {Planned:true,Supply:true,Paused:false,Fleet:true,Stock:StockMode.Standard} existing &&
                !b.Preparing(l) && !Series.Pressure(b,l) && b.Industry?.Focus==null &&
                b.Cash-Investment.WorkingCapital(b)>=existing.BudgetMinor &&
                l.Paid>=l.Recipe.OutputQuantity*6 && b.Batches.GetValueOrDefault(l.Workshop.Id)>
                    Math.Clamp(1+rules.ReviewTicks*2/Flow.Cycle(l),2,6) &&
                Series.Repeated(b,l) &&
                b.O.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id && x.VehicleId>0 && x.Enabled && x.InboundEnabled &&
                    x.Trip==null && x.Queue.All(j=>j.Delegated) && !market.Routes.Any(r=>r.Vehicle==x.VehicleId)))
            {
                long marginPerKit=l.Margin-l.Recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
                if(marginPerKit>0)
                    options.Add(l,"SupplySeries","PaidDemand",l.Product,b.Batches[l.Workshop.Id],l.Held,
                        marginPerKit,0,1,0,[new(ActionKind.SetSupplyPolicy,Enterprise:l.Plant.Id,
                            Mandate:existing with {Stock=StockMode.Series})]);
            }
            if (l.Plant.Delegation!=null || b.Preparing(l) || l.Margin<=0 || l.Workshop.CompletedBatches==0) continue;
            bool mine=b.O.Equipment.Any(m=>m.Deployed==true && l.Recipe.Uses(m.ResourceItem??""));
            bool shop=market.Offers.Any(s=>s.Seller==b.Actor && s.Shelf.Open && s.Shelf.Item==l.Product);
            bool truck=rules.DelegateFleet && b.O.OwnLogistics.Any(x=>x.EnterpriseId==l.Plant.Id && x.VehicleId!=0 &&
                !market.Routes.Any(r=>r.Vehicle==x.VehicleId));
            long cost=truck ? 0 : b.O.LogisticsRules.PurchasePriceMinor;
            long spare=b.Cash-Investment.WorkingCapital(b)-cost;
            string? mode=b.Stable && b.Industry?.Focus is {Kind:"Product"} focus && focus.Plant==l.Id &&
                focus.Recipe==l.Recipe.Id ? focus.Transport : null;
            if (mode=="Owner" && (!b.Development || l.Stalled<b.CrisisTicks)) continue;
            if (mode=="Owner") mode=null;
            if (mode!=null && mode is not ("Supply" or "Both") && !truck && b.O.Fleet is {} fleet)
            {
                if (fleet.Models.FirstOrDefault(x=>x.Id==mode) is {} vehicle && fleet.OwnRequests.IsEmpty &&
                    fleet.CatalogWaits.IsDefaultOrEmpty && !fleet.Vehicles.Any(v=>v.Vehicle.Driver==0 &&
                        v.Logistics.Value==0 && v.Model.EquipmentTypeId==null) && fleet.Stock.Any(s=>s.ModelId==mode))
                    Assets.Invest(b,options,new(l.Id,"BuyTruck",l.Product,mode,l.Input.Position,vehicle.PriceMinor,
                        b.Industry!.Focus!.Increment*b.Industry.Focus.Horizon/1000,b.Industry.Focus.Horizon,20));
                continue;
            }
            bool terminal=(b.Balanced || mode!=null || b.Development && b.Lines.Length>1 && l.Stalled>=b.CrisisTicks) && !mine && l.Recipe.Ingredients.All(i=>b.O.ProductionContent!.Imports
                .Any(x=>x.ItemId==i.ItemId && x.Remaining>=i.Quantity));
            if (spare<=0 || !mine && !shop && !truck && !terminal) continue;
            long saleable=Math.Max(l.Buyers,l.Paid)/l.Recipe.OutputQuantity;
            long trips=Math.Max(1,Flow.Ceil(l.Recipe.OutputQuantity*b.Volume(l.Product),b.O.LogisticsRules.CargoCapacity));
            long time=2*trips*(Flow.Handling(b,b.O.LogisticsRules.CargoCapacity)+
                b.Travel(l.Output.Position,b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop)?.Position??l.Output.Position));
            long margin=l.Margin-Economics.TransportPay(b,b.O.LogisticsRules.WageMinor,1,time);
            if(mode!=null) margin=Math.Min(l.Margin,b.Industry!.Focus!.Increment);
            if (margin<=0 || saleable<=0) continue;
            long budget=rules.DelegatePurchases ? Math.Min(rules.PurchasingMinor,spare/2) : 0;
            long ceiling=Ceiling(b,l,rules);
            var policy=new EnterpriseMandate(budget,b.Reserve,ceiling,Capital:!mine && rules.DelegatePurchases,
                Fleet:rules.DelegateFleet,RefillShop:mode!="Supply") {Planned=b.Industry!=null,Target=goal};
            var order=new GameAction(ActionKind.SetSupplyPolicy,Enterprise:l.Plant.Id,Mandate:policy);
            options.Add(l,"Delegate",mine?"MachineStock":"PaidDemand",l.Product,saleable,spare,
                margin*saleable,cost,2,10,truck ? [order] : [new(ActionKind.BuyLogistics,Enterprise:l.Plant.Id),order]);
        }
        if (!rules.Invest || b.O.Development is not { Projects.Length:0 } dev ||
            b.O.Economics?.IndustrialParcels is not {} parcels || b.O.ProvincialProgram is {Status:"Open"} ||
            b.Settings.ExpansionWeight==0 || b.Lines.Any(b.Preparing)) return;
        if (plan.Sector!=null && b.O.Buildings.Count(x=>x.TypeId==plan.Sector)>(b.Industry?.Existing??0))
            plan.Sector=null;
        if (plan.Sector==null && (b.Industry!=null || b.Tick<plan.InvestAt)) return;
        long funds=b.Cash-Investment.WorkingCapital(b);
        long horizon=b.O.Economics.EnterpriseSupply?.InvestmentHorizonTicks??24000;
        if (plan.Sector==null)
        {
            plan.InvestAt=b.Tick+rules.StrategyTicks;
            if (funds<=0 || !b.Lines.Any(l=>l.Paid>0)) return;
            long best=0;
            foreach (var type in b.O.BuildingTypes.Where(t=>t.Kind==BuildingKind.Production &&
                !b.O.Buildings.Any(x=>x.TypeId==t.Id)))
            {
                var level=type.Levels[0];
                long Price(string item)=>b.O.ProductionContent!.Rules.Imports.FirstOrDefault(i=>i.ItemId==item)?.UnitPriceMinor??b.Base(item);
                long fixedCost=level.PriceMinor+parcels.ParcelCost()+
                    level.Materials.Sum(i=>i.Quantity*Price(i.ItemId))+b.O.LogisticsRules.PurchasePriceMinor;
                var products=dev.Rules.Industries.Single(x=>x.Id==type.Id).Products;
                foreach (var recipe in b.O.Map.Recipes.Where(r=>r.Id==level.RecipeId ||
                    level.UnlockedRecipes.Contains(r.Id) && products.Any(p=>p.RecipeId==r.Id && p.TechnologyLevel==1)))
                {
                    string item=recipe.OutputItem;
                    long own=b.Lines.Where(l=>l.Recipe.Uses(item)).Sum(l=>
                        l.Recipe.Ingredients.First(i=>i.ItemId==item).Quantity*l.Paid/l.Recipe.OutputQuantity);
                    var marketView=b.Outlook(item);
                    var bid=b.Orders(item).FirstOrDefault();
                    long demand=own+marketView.Business+marketView.City*marketView.Confidence/100+
                        (bid==null ? 0 : Math.Max(0,bid.RemainingQuantity-bid.RequestedQuantity));
                    long unit=Math.Max(own>0 ? Price(item) : 0,
                        Math.Max(Math.Min(b.Base(item),marketView.Ceiling),bid?.UnitPriceMinor??0));
                    long inputs=recipe.Ingredients.Sum(i=>i.Quantity*(ExecutionSource(b,i.ItemId)?b.Base(i.ItemId):Price(i.ItemId)));
                    long trips=Flow.Ceil(recipe.OutputQuantity*b.Volume(item)+recipe.Ingredients.Sum(i=>i.Quantity*b.Volume(i.ItemId)),
                        b.O.LogisticsRules.CargoCapacity);
                    long haul=2*trips*(b.Travel(b.Lines[0].Input.Position,b.O.ProductionContent!.Terminal)+Flow.Handling(b,b.O.LogisticsRules.CargoCapacity));
                    var quote=Economics.Quote(b,recipe,level.WageMinor,1,unit*recipe.OutputQuantity,inputs,
                        Economics.TransportPay(b,b.O.LogisticsRules.WageMinor,1,haul),haul);
                    long batches=Math.Min((horizon-level.ConstructionTicks)/quote.Duration,
                        demand*horizon/(1000*recipe.OutputQuantity));
                    // Дополнительное направление делит время владельца с работающим. Для
                    // самовывоза ограничиваем выпуск пропускной способностью одного работника.
                    long deliverable=(horizon-level.ConstructionTicks)/Math.Max(1,haul);
                    batches=Math.Min(batches,deliverable);
                    long gain=quote.Margin*batches-fixedCost;
                    string reason=demand==0 ? "NoDemand" : gain<=0 ? "Return" :
                        funds<fixedCost+6*quote.Cost+Investment.WorkingCapital(b) ? "WorkingCapital" : b.O.Unemployed<recipe.MinimumStaff ? "Staff" :
                        !recipe.Ingredients.All(i=>Flow.CanObtain(b,i.ItemId)) ? "Inputs" : "";
                    options.Assess(b.Lines[0],"NewIndustry",item,reason,type.Id,demand,batches*recipe.OutputQuantity,
                        unit,production:quote.Cost,duration:quote.Duration,profit:gain,capital:fixedCost,delivery:quote.Transport);
                    if (reason!="" || gain<=best) continue;
                    best=gain;
                    plan.Sector=type.Id;
                    plan.FixedCost=fixedCost;
                    plan.ProjectValue=gain;
                }
            }
        }
        if (plan.Sector==null) return;
        if (funds<=0 || b.Tick>plan.InvestAt+4*rules.StrategyTicks)
        { plan.Note("ProjectDeferred");plan.Sector=null;return; }
        var next=Operations.Builder(b).DevelopmentCandidates(b.O,plan.Sector,b).FirstOrDefault(c=>c.Goal=="BuildProduction");
        if (next==null)
        {
            // Старый Fetch умеет брать готовый запас и добывать, но не покупать
            // отсутствующую сталь. Не оставляем уже оплаченную площадку пустой.
            if (!StageMaterials(b,options,plan)) plan.Note("ProjectUnavailable");
            return;
        }
        var steps=next.Steps.Select(x=>x.Action).ToArray();
        long duration=steps.Length*b.Settings.DecisionIntervalTicks+steps.Where(x=>x.Kind==ActionKind.MoveTo)
            .Sum(x=>b.Travel(b.O.Participant.Position,x.Target));
        options.Add(null,"NewIndustry",next.Reason,plan.Sector,1,0,plan.ProjectValue,0,duration,20,steps,
            key:"sector:"+plan.Sector+":"+next.Reason,weight:b.Settings.ExpansionWeight);
    }

    private static bool Restore(Business b,Line l,LivingRules rules,Options options,EnterpriseMandate policy,ProductionTarget? goal)
    {
        if (!rules.DelegatePurchases || policy is not {Planned:true,Supply:true,Paused:false} ||
            b.Preparing(l) || !l.Workshop.Enabled || l.Blocker!="NoInputs" || l.Stalled<b.CrisisTicks ||
            l.Held>=Math.Max(l.Buyers,l.Recipe.OutputQuantity*2) || b.O.ProvincialProgram is {Status:"Open"}) return false;
        long cost=l.Recipe.Ingredients.Sum(i=>i.Quantity*GrowthMemory.SupplyPrice(b,i.ItemId));
        long available=Math.Min(rules.PurchasingMinor,(b.Cash-Investment.WorkingCapital(b))/2);
        if (available<=cost || l.Margin<=cost) return false;
        long ceiling=Ceiling(b,l,rules);
        bool import=l.Recipe.Ingredients.Any(i=>Business.Free(l.Input,i.ItemId)<i.Quantity &&
            !b.O.Equipment.Any(m=>m.Deployed==true && i.ItemId==m.ResourceItem && Business.Free(b.Store(m.StorageId),i.ItemId)>=i.Quantity) &&
            b.O.ProductionContent!.Imports.Any(x=>x.ItemId==i.ItemId && x.Remaining>=i.Quantity));
        long budget=policy.BudgetMinor;
        if (budget<available/2 || budget<cost) budget=available;
        if ((policy.Capital || !import) && policy.BudgetMinor==budget && policy.CeilingMinor>=ceiling) return false;
        var renewed=policy with {Capital=policy.Capital || import,BudgetMinor=budget,
            CeilingMinor=Math.Max(policy.CeilingMinor,ceiling),Target=goal,Stock=goal==null?StockMode.Standard:StockMode.Series};
        options.Add(l,"SupplySeries","RestoreInputs",l.Product,cost,available,l.Margin-cost,0,1,0,
            [new(ActionKind.SetSupplyPolicy,Enterprise:l.Plant.Id,Mandate:renewed)]);
        return true;
    }

    private static long Ceiling(Business b,Line l,LivingRules rules)
    {
        long ceiling=l.Recipe.Ingredients.Select(i=>b.Base(i.ItemId)).Append(b.Base("plank")).Max()*2;
        if (b.Balanced || b.Development && (l.Stalled>=b.CrisisTicks || b.Industry?.Technology?.Plant==l.Id))
            ceiling=Math.Max(ceiling,l.Recipe.Ingredients.Select(i=>b.O.ProductionContent!.Rules.Imports
                .FirstOrDefault(x=>x.ItemId==i.ItemId)?.UnitPriceMinor??0).DefaultIfEmpty().Max()*rules.BufferPercent/100);
        return ceiling;
    }

    private static bool StageMaterials(Business b,Options options,ProductionMemory plan)
    {
        var o=b.O;
        if (o.ProductionContent is not {} port || o.Development is not {} development) return false;
        long selected=b.Portfolio is {Location:{} loc} memory && loc.Sector==plan.Sector
            ? loc.Choices[memory.Option].Plot : 0;
        var site=o.Plots.FirstOrDefault(p=>(selected==0 || p.Id.Value==selected) && p.OwnerId==o.Participant.Id && p.BuildingId==null &&
            p.ExpansionFor==null && development.BuildAnchors.Contains(p.Position));
        if (site==null) return false;
        var ground=AlgorithmicController.BuildSiteInventory(o,site.Position);
        if (ground==null) return false;
        var level=o.BuildingTypes.Single(t=>t.Id==plan.Sector).Levels[0];
        foreach (var m in level.Materials)
        {
            string item=m.ItemId;
            long deficit=m.Quantity-Business.Free(ground,item);
            if (deficit<=0 || Business.Free(b.Bag,item)>0) continue;
            long q=Math.Min(deficit,Math.Min(b.Room(b.Bag,item),b.Room(ground,item)));
            if (q<=0) return false;
            if (port.Pickup is {} pickup && Business.Free(b.Store(pickup),item)>0)
            {
                q=Math.Min(q,Business.Free(b.Store(pickup),item));
                options.Add(null,"NewIndustry","ImportPickup",item,q,0,plan.ProjectValue,0,
                    b.Travel(o.Participant.Position,port.Terminal)+b.Travel(port.Terminal,site.Position),20,
                    [..Execution.At(o.Participant.Position,port.Terminal,Execution.Transfer(b.Store(pickup),b.Bag,item,q)),
                     ..Execution.At(port.Terminal,site.Position,Execution.Transfer(b.Bag,ground,item,q))],
                    weight:b.Settings.ExpansionWeight);
                return true;
            }
            if (port.Rules.Imports.FirstOrDefault(i=>i.ItemId==item) is not {} ask) continue;
            q=Math.Min(q,port.Imports.First(i=>i.ItemId==item).Remaining);
            long cost=q*ask.UnitPriceMinor;
            if (q<=0 || b.Cash-Investment.WorkingCapital(b)<cost+level.PriceMinor) continue;
            options.Add(null,"NewIndustry","ConstructionPurchase",item,q,0,plan.ProjectValue,cost,1,20,
                [new(ActionKind.BuyImport,ItemId:item,Quantity:q,MaximumPriceMinor:ask.UnitPriceMinor)],
                weight:b.Settings.ExpansionWeight);
            return true;
        }
        return false;
    }

    private static bool ExecutionSource(Business b,string item) =>
        b.O.Resources.Any(r=>r.ItemId==item && Execution.Manual(b.O,r));
}
