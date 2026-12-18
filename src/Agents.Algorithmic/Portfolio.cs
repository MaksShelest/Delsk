using Simulation.Core;

namespace Agents.Algorithmic;

public sealed partial class AlgorithmicController
{
    // Оценка по открытым заказам и собственным затратам, без доступа к складам соперников.
    internal static long ProjectReturn(long recurringUnits,long batch,long margin,long fixedCost,long horizon,long cycle)
        => Math.Min(recurringUnits*horizon/100/batch,horizon/cycle)*margin-fixedCost;

    private Candidate? Portfolio(ControllerObservation o,EnterpriseView primary,long funds,IndustrialRules policy)
    {
        if(o.Retail is not {} market||o.ProductionContent is not {} terminal||funds<=0||
            o.Development!.Projects.Length!=0||HasObligations(o)||!_state.Settings.TradeEnabled)return null;
        var carrier=Carrier(o);
        var second=o.Enterprises.FirstOrDefault(e=>e.Id!=primary.Id);
        if(second!=null)
        {
            var line=o.Map.Recipes.Single(r=>r.Id==second.RecipeId);
            var input=Inventory(o,second.InputId);
            var output=Inventory(o,second.OutputId);
            var offer=BestOffer(o,line.OutputItem,1,output.Position);
            long carried=Free(carrier,line.OutputItem);
            if(carried>0&&offer!=null)
                return At(o,offer.Position,"SellCarried",line.OutputItem,new(ActionKind.SellAvailableToCapital,
                    OfferId:offer.Id,ItemId:line.OutputItem,Quantity:Math.Min(offer.RemainingQuantity,carried)));
            if(carrier.OccupiedVolume!=0||primary.CompletedBatches<1)return null;
            if(offer!=null&&Free(output,line.OutputItem)>0)
            {
                long q=Math.Min(offer.RemainingQuantity,Math.Min(Free(output,line.OutputItem),carrier.Capacity/Volume(o,line.OutputItem)));
                if(q>0)return At(o,output.Position,"SellOutput",line.OutputItem,StockTransfer(output,carrier,line.OutputItem,q).Action);
            }
            if(!second.Enabled)return One("ResumeProduction",line.Id,1,new(ActionKind.SetProductionEnabled,Enterprise:second.Id,Enabled:true));
            long localUnits=market.Demand.Where(n=>n.Buyer!=Actor.Value&&n.Item==line.OutputItem&&
                n.Ceiling>=BasePrice(o,line.OutputItem)).Sum(n=>n.Funded);
            long gross=line.OutputQuantity*BasePrice(o,line.OutputItem);
            long sale=localUnits>=line.OutputQuantity?gross:gross*policy.Terms(line.OutputItem).Bid/100;
            long margin=sale-FullBatchCost(o,line,second.Level,_state.Settings.BaseWageMinor);
            if(margin<=0||FreeVolume(output)<line.OutputQuantity*Volume(o,line.OutputItem))return null;
            foreach(var part in line.Ingredients)
            {
                long missing=part.Quantity-Free(input,part.ItemId);
                if(missing<=0)continue;
                string item=part.ItemId;
                long amount=Math.Min(missing,Math.Min(FreeVolume(input),carrier.Capacity)/Volume(o,item));
                if(amount<=0)continue;
                var source=o.Inventories.Where(i=>i.Id!=input.Id&&Free(i,item)>0&&
                    (terminal.Pickup==i.Id||market.Waiting.Any(w=>w.Inventory==i.Id.Value)||
                    i.Id==primary.OutputId&&Free(i,item)>Safety(o,item)+amount)).OrderBy(i=>i.Id.Value).FirstOrDefault();
                if(source!=null)
                {
                    long q=Math.Min(amount,Free(source,item));
                    var steps=new List<PlanStep>();
                    Move(steps,o.Participant.Position,source.Position);
                    steps.Add(StockTransfer(source,carrier,item,q));
                    Move(steps,source.Position,input.Position);
                    steps.Add(StockTransfer(carrier,input,item,q));
                    return new("SupplyProduction","Second:"+item,1,steps.ToArray());
                }
                var ext=terminal.Rules.Imports.Single(i=>i.ItemId==item);
                var local=market.Offers.Where(x=>x.Seller!=Actor.Value&&x.Shelf.Item==item&&x.CanOrder>0&&x.Shelf.Price<ext.UnitPriceMinor)
                    .OrderBy(x=>x.Shelf.Price).FirstOrDefault();
                long price=local?.Shelf.Price??ext.UnitPriceMinor;
                var site=o.Resources.Where(r=>r.ItemId==item&&r.Stock-r.Reserved>=amount&&
                        ResourceRightsRules.Manual(Open(o),r.Public,r.Owner?.Value,r.Tenant?.Value,r.LeaseUntil,Actor.Value,o.Tick)&&
                        Reachable(o,r.Position)&&Distance(o.Map,r.Position,input.Position)>=0)
                    .OrderBy(r=>TravelTicks(o,o.Participant.Position,r.Position)+TravelTicks(o,r.Position,input.Position)).FirstOrDefault();
                if(site!=null)
                {
                    long work=amount*o.Map.HarvestTicksPerUnit+TravelTicks(o,o.Participant.Position,site.Position)+
                        TravelTicks(o,site.Position,input.Position);
                    if(work*_state.Settings.BaseWageMinor<=price*amount)
                    {
                        var steps=new List<PlanStep>();
                        Move(steps,o.Participant.Position,site.Position);
                        steps.Add(new(new(ActionKind.Harvest,ItemId:item,Quantity:amount)));
                        Move(steps,site.Position,input.Position);
                        steps.Add(StockTransfer(carrier,input,item,amount));
                        return new("SupplyProduction","SecondHarvest:"+item,1,steps.ToArray());
                    }
                }
                if(price*amount>funds||(price-BasePrice(o,item))*part.Quantity>=margin)continue;
                if(local!=null)return One("BuyGoods",item,1,new(ActionKind.BuyGoods,Building:new(local.Shelf.Shop),
                    ItemId:item,Quantity:Math.Min(amount,local.CanOrder),UnitPriceMinor:price));
                if(terminal.Imports.Single(x=>x.ItemId==item).Remaining>=amount)
                    return One("SupplyProduction","Import:"+item,1,new(ActionKind.BuyImport,ItemId:item,
                        Quantity:amount,MaximumPriceMinor:price));
            }
            return null;
        }
        if(primary.CompletedBatches<8||o.Unemployed<2||funds<20000||!_state.Settings.LogisticsEnabled||
            _state.Settings.ExpansionWeight==0||carrier.OccupiedVolume>0)return null;
        long best=0;
        string? sector=null;
        foreach(var type in o.BuildingTypes.Where(b=>b.Kind==BuildingKind.Production&&o.Buildings.All(x=>x.TypeId!=b.Id)))
        {
            var level=type.Levels[0];
            var recipe=o.Map.Recipes.Single(r=>r.Id==level.RecipeId);
            if(o.Unemployed<recipe.MinimumStaff)continue;
            string item=recipe.OutputItem;
            long local=market.Demand.Where(n=>n.Item==item&&n.Ceiling>=BasePrice(o,item)).Sum(n=>n.Funded);
            long units=Math.Max(0,local-market.Offers.Where(x=>x.Shelf.Item==item).Sum(x=>x.Units));
            if(units==0)continue;
            long price=BasePrice(o,item);
            long cost=FullBatchCost(o,recipe,1,level.WageMinor);
            long fixedCost=level.PriceMinor+6*o.Economics!.IndustrialParcels!.CellCost()+
                level.Materials.Sum(m=>m.Quantity*BasePrice(o,m.ItemId));
            foreach(var part in recipe.Ingredients)
                if(!o.Map.ResourceNodes.Any(r=>r.ItemId==part.ItemId)&&!market.Offers.Any(x=>x.Shelf.Item==part.ItemId&&x.Units>=part.Quantity))
                    cost+=part.Quantity*(terminal.Rules.Imports.Single(i=>i.ItemId==part.ItemId).UnitPriceMinor-BasePrice(o,part.ItemId));
            long gain=ProjectReturn(units,recipe.OutputQuantity,price*recipe.OutputQuantity-cost,
                fixedCost,o.Economics.EnterpriseSupply?.InvestmentHorizonTicks??24000,recipe.FullStaffTicks);
            if(gain>best&&funds>=fixedCost+cost*3){best=gain;sector=type.Id;}
        }
        return sector==null?null:DevelopmentCandidates(o,sector).FirstOrDefault(c=>c.Goal=="BuildProduction");
    }
}
