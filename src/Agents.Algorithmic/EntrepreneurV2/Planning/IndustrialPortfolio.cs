using Simulation.Core;
using static Agents.Algorithmic.Business;
using static Agents.Algorithmic.Flow;
using static Agents.Algorithmic.Execution;

namespace Agents.Algorithmic;

internal static class IndustrialPortfolio
{
    // Покупка площадки, подвоз стройматериалов и оплата строительства —
    // отдельные команды. На каждом шаге проверяем остаток денег действующих цехов.
    internal static void Develop(Business b,Options options)
    {
        var o=b.O;
        var plan=b.Plan!;
        if (o.Development is not { Projects.Length:0 } || o.Economics?.IndustrialParcels is not {} parcels ||
            o.ProvincialProgram is {Status:"Open"} || !b.Settings.LogisticsEnabled || b.Settings.ExpansionWeight==0 ||
            b.Lines.Length==0 || b.Lines.Any(x=>b.Preparing(x)) || o.Unemployed==0) return;
        if (plan.Sector!=null && o.Buildings.Any(x=>x.TypeId==plan.Sector)) plan.Sector=null;
        if (b.Tick<plan.InvestAt && plan.Sector==null) return;
        long funds=b.Cash-Investment.WorkingCapital(b);
        long horizon=o.Economics.EnterpriseSupply?.InvestmentHorizonTicks??24000;
        if (plan.Sector==null)
        {
            plan.InvestAt=b.Tick+b.CrisisTicks;
            if (b.Bag.OccupiedVolume!=0 || !b.Lines.Any(x=>x.Paid>0 && x.Workshop.CompletedBatches>1)) return;
            long best=0;
            foreach (var t in o.BuildingTypes.Where(x=>x.Kind==BuildingKind.Production && !o.Buildings.Any(y=>y.TypeId==x.Id)))
            {
                var level=t.Levels[0];
                var recipe=o.Map.Recipes.First(r=>r.Id==level.RecipeId);
                long fixedCost=level.PriceMinor+level.Footprint.Length*parcels.CellCost()+
                    level.Materials.Sum(i=>i.Quantity*(o.ProductionContent?.Rules.Imports.FirstOrDefault(x=>x.ItemId==i.ItemId)?.UnitPriceMinor??b.Base(i.ItemId)));
                if (funds<fixedCost || o.Unemployed<recipe.MinimumStaff || !recipe.Ingredients.All(i=>Flow.CanObtain(b,i.ItemId))) continue;
                string product=recipe.OutputItem;
                long own=b.Lines.Where(l=>l.Recipe.Uses(product)).Sum(l=>
                    l.Recipe.Ingredients.First(i=>i.ItemId==product).Quantity*l.Paid/l.Recipe.OutputQuantity);
                var outlook=b.Outlook(product);
                long supported=outlook.City*outlook.Confidence/100;
                long buyers=outlook.Business+supported+own;
                if (buyers==0 || own==0 && !plan.Observations.Any(x=>x.Item==product && x.Components>0)) continue;
                long unit=own>0?b.Base(product):Math.Min(outlook.Ceiling,b.Base(product));
                long inputs=recipe.Ingredients.Sum(i=>i.Quantity*b.Base(i.ItemId));
                long trips=Ceil(recipe.OutputQuantity*b.Volume(product),b.Bag.Capacity);
                long delay=2*trips*(b.Travel(b.Lines[0].Input.Position,o.ProductionContent!.Terminal)+Handling(b,b.Bag.Capacity));
                var quote=Economics.Quote(b,recipe,level.WageMinor,1,unit*recipe.OutputQuantity,inputs,LocalTrade.TimeCost(delay),delay);
                long batches=Math.Min((horizon-level.ConstructionTicks)/quote.Duration,
                    buyers*horizon/(1000*recipe.OutputQuantity));
                long gain=quote.Margin*batches-fixedCost;
                if (gain<=best || funds<fixedCost+3*quote.Cost) continue;
                best=gain;
                plan.Sector=t.Id;
                plan.FixedCost=fixedCost;
                plan.ProjectValue=gain;
            }
        }
        if (plan.Sector==null) return;
        if (funds<plan.FixedCost || b.Tick>plan.InvestAt+2*b.CrisisTicks)
        { plan.Note("ProjectDeferred"); plan.Sector=null; return; }
        var next=Operations.Builder(b).DevelopmentCandidates(o,plan.Sector).FirstOrDefault(c=>c.Goal=="BuildProduction");
        if (next==null) { plan.Note("ProjectUnavailable"); plan.Sector=null; return; }
        var steps=next.Steps.Select(x=>x.Action).ToArray();
        long duration=steps.Length*b.Settings.DecisionIntervalTicks+steps.Where(x=>x.Kind==ActionKind.MoveTo)
            .Sum(x=>b.Travel(o.Participant.Position,x.Target));
        options.Add(null,"NewIndustry",next.Reason,plan.Sector,1,0,plan.ProjectValue,0,duration,20,steps,
            key:"sector:"+plan.Sector+":"+next.Reason,weight:b.Settings.ExpansionWeight);
    }

    // Диагностический план подготовленного города. Участники согласуют объёмы через
    // доступные всем заявки и витрины. Участник с меньшим временем подвоза может
    // предложить промежуточный продукт без обязательного назначения поставщика.
    internal static void Coordinate(Business b,Options options)
    {
        var o=b.O;
        if (!b.Coordinated || o.Retail is not {} market || o.ProductionContent is not {} port) return;
        foreach (var l in b.Lines.Where(l=>!b.Preparing(l) && l.Buyers>l.Held && l.Margin>0))
        {
            foreach (var i in l.Recipe.Ingredients)
            {
                if (market.Demand.Any(x=>x.Item==i.ItemId && x.Buyer==b.Actor) ||
                    !o.Map.Recipes.Any(r=>r.OutputItem==i.ItemId) ||
                    port.Rules.Imports.FirstOrDefault(x=>x.ItemId==i.ItemId) is not {} ask) continue;
                long need=b.Batches.GetValueOrDefault(l.Workshop.Id)*i.Quantity;
                long held=o.Inventories.Sum(x=>Free(x,i.ItemId));
                long limit=Math.Min(ask.UnitPriceMinor,(l.Margin-l.Recipe.Ingredients.Where(r=>r.ItemId!=i.ItemId)
                    .Sum(r=>r.Quantity*b.Base(r.ItemId)))/i.Quantity);
                long q=Math.Min(need-held,b.Room(l.Input,i.ItemId));
                if (q<=0 || limit<=0 || b.Cash<q*limit+Investment.WorkingCapital(b)) continue;
                options.Add(l,"SupplySignal","PlannedConsumption",i.ItemId,q,held,q*limit,0,1,0,
                    [new(ActionKind.PublishNeed,ItemId:i.ItemId,Quantity:held+q,MaximumPriceMinor:limit,
                        WageMinor:Investment.WorkingCapital(b))]);
            }
        }
        if (o.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop) return;
        foreach (var l in b.Lines.DistinctBy(x=>x.Product))
        {
            var need=market.Demand.Where(d=>d.Buyer!=b.Actor && d.Item==l.Product && d.Funded>0)
                .OrderByDescending(d=>d.Ceiling).FirstOrDefault();
            if (need==null) continue;
            var stall=b.Store(shop.InputId);
            var prior=market.Offers.FirstOrDefault(x=>x.Shelf.Shop==shop.Id.Value && x.Shelf.Item==l.Product);
            if (prior==null && market.Offers.Count(x=>x.Shelf.Shop==shop.Id.Value)>=TradeRules.Slots(shop.Level)) continue;
            long units=Math.Min(need.Funded-Free(stall,l.Product),Math.Min(b.Room(stall,l.Product),
                Math.Min(b.Room(b.Bag,l.Product),LocalTrade.Surplus(b,l.Output,l.Product,Free(l.Output,l.Product)))));
            if (units<=0) continue;
            long price=Math.Min(need.Ceiling,b.Base(l.Product));
            long gross=price*units;
            long expense=LocalTrade.Cost(b,l)*units+Economics.Tax(b,gross,true);
            long time=b.Travel(o.Participant.Position,l.Output.Position)+b.Travel(l.Output.Position,stall.Position)+
                2*Handling(b,units*b.Volume(l.Product));
            if (gross<=expense+LocalTrade.TimeCost(time)) continue;
            options.Add(l,"ComponentShelf","FundedInput",l.Product,units,0,gross,expense,time,0,
                [..At(o.Participant.Position,l.Output.Position,Transfer(l.Output,b.Bag,l.Product,units)),
                 ..At(l.Output.Position,stall.Position,Transfer(b.Bag,stall,l.Product,units)),
                 new(ActionKind.SetShelf,Building:shop.Id,ItemId:l.Product,Enabled:true,UnitPriceMinor:price)]);
        }
    }
}
