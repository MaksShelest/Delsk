using Simulation.Core;
using static Agents.Algorithmic.Flow;

namespace Agents.Algorithmic;

internal sealed record SourcePlan(string Item,Cell Position,string Kind,long Units,long Trips,long? Supplier=null,long UnitMinor=0);
internal sealed record LocationPlan(long Plot,Cell Anchor,long LandMinor,SourcePlan[] Sources,Cell Sale,
    long Deliveries,long ManualTicks,long MixedTicks,long FreightTicks,long ExpenseMinor,long ScoreMinor);
internal sealed record LocationReview(string Sector,string Recipe,long Tick,long StartMinor,int Available,
    int Detailed,int AutomationPercent,string? Model,LocationPlan[] Choices);

internal sealed partial class PortfolioMemory
{
    public LocationReview? Location {get;set;}
    public int Option {get;set;}
    private bool SitesValid()=>Location==null ? Option==0 :
        Location is {Tick:>=0,Sector.Length:>0,Recipe.Length:>0,Choices.Length:>0 and <=3} &&
        Option>=0 && Option<Location.Choices.Length &&
        Location.Choices.All(p=>p is {Plot:>0,ScoreMinor:>=0,Sources.Length:>0} &&
            p.Sources.All(s=>s is {Item.Length:>0,Units:>0,Trips:>0}));

    private static long Distance(Cell a,Cell b)=>Math.Abs(a.X-b.X)+Math.Abs(a.Z-b.Z);
    private static bool ValidSource(Business b,SourcePlan s)=>s.Kind switch
    {
        "Harvest"=>b.O.Resources.Any(r=>r.Position==s.Position && r.ItemId==s.Item && Execution.Manual(b.O,r) &&
            (r.Stock>r.Reserved || r.RegenerationQuantity>0)),
        "Machine"=>b.O.Equipment.Any(m=>m.Deployed==true && m.Position==s.Position && m.ResourceItem==s.Item),
        "Supplier"=>b.O.Retail!.Offers.Any(x=>x.Seller==s.Supplier && x.Position==s.Position && x.CanOrder>0 && x.Shelf.Item==s.Item && x.Shelf.Price==s.UnitMinor),
        "Plant"=>b.Lines.Any(l=>l.Product==s.Item && l.Output.Position==s.Position),
        _=>b.O.ProductionContent?.Rules.Imports.Any(x=>x.ItemId==s.Item)==true
    };

    // Сортировка не предоставляет никаких прав. Владелец получает участок
    // только после BuyPlot и повторной проверки всего контура в Core.
    internal IEnumerable<PlotView> Rank(Business b,ControllerBuildingType type,RecipeDefinition recipe,
        PlotView[] legal,long support,long? projectedCycles=null)
    {
        var o=b.O;
        var port=o.ProductionContent!;
        var level=type.Levels[0];
        long Land(PlotView p)=>p.OwnerId==o.Participant.Id ? 0 : AlgorithmicController.ParcelPrice(o,p);
        long price=level.PriceMinor+b.Reserve;
        bool Fits(PlotView p)=>price+Land(p)<=b.Cash+support && !b.Memory.Avoid(Options.PathKey(p.Position),b.Tick);
        var sites=legal.Where(Fits).ToArray();
        bool pinned=sites.Any(x=>x.OwnerId==o.Participant.Id);
        if(pinned) sites=sites.Where(x=>x.OwnerId==o.Participant.Id).ToArray();
        string reason="InitialPlan";
        long old=0;
        if(Location is {} prior && prior.Sector==type.Id)
        {
            old=prior.Choices[Option].Plot;
            reason="SiteUnavailable";
            if(prior.StartMinor!=price) reason="CostChanged";
            else if(!pinned && b.Tick-prior.Tick>=1000) reason="Review";
            else for(int i=Option;i<prior.Choices.Length;i++)
            {
                var choice=prior.Choices[i];
                var plot=sites.FirstOrDefault(x=>x.Id.Value==choice.Plot);
                if(plot==null)
                {
                    if(legal.Any(x=>x.Id.Value==choice.Plot)) reason="FundsOrAccess";
                    continue;
                }
                if(!pinned && (!choice.Sources.All(s=>ValidSource(b,s)) || Land(plot)!=choice.LandMinor))
                { reason="SourceOrCost"; continue; }
                if(i!=Option)
                    Report?.Invoke(new(b.Tick,b.Actor,"Location","changed",reason,0,recipe.OutputItem,
                        new {previous=old,option=i,selected=choice.Plot,deltaMinor=choice.ScoreMinor-prior.Choices[Option].ScoreMinor}));
                Option=i;
                return [plot];
            }
        }
        Option=0;
        Location=null;
        if(sites.Length==0) return [];
        const long horizon=5000;
        long cycles=Math.Max(1,Math.Min(horizon/Math.Max(1,recipe.FullStaffTicks),
            projectedCycles ?? (b.Industry?.Focus is {Plant:0} focus ? focus.Batches*5 : o.Economics?.EnterpriseSupply?.StartBatches??1)));
        long bag=Math.Max(1,b.Bag.Capacity);
        var shop=o.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop)?.Position ??
            o.Plots.FirstOrDefault(x=>x.ShopParticipantId==o.Participant.Id)?.Position;
        var own=b.Lines.FirstOrDefault(l=>l.Recipe.Uses(recipe.OutputItem));
        var sale=own?.Input.Position??shop??port.Terminal;
        long output=recipe.OutputQuantity*cycles*b.Volume(recipe.OutputItem);
        long deliveries=Ceil(output,bag);
        var origins=new List<SourcePlan[]>();
        foreach(var part in recipe.Ingredients)
        {
            var item=part.ItemId;
            long units=part.Quantity*cycles;
            long loads=Ceil(units*b.Volume(item),bag);
            var choices=new List<SourcePlan>();
            foreach(var x in b.Lines.Where(l=>l.Product==item))
                choices.Add(new(item,x.Output.Position,"Plant",units,loads));
            foreach(var m in o.Equipment.Where(x=>x.ResourceItem==item && x.Deployed==true))
                choices.Add(new(item,m.Position,"Machine",units,loads));
            foreach(var r in o.Resources.Where(r=>r.ItemId==item && Execution.Manual(o,r) &&
                r.Stock-r.Reserved+r.RegenerationQuantity*(horizon/r.RegenerationTicks)>=part.Quantity))
                choices.Add(new(item,r.Position,"Harvest",units,loads));
            foreach(var s in o.Retail!.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Item==item && x.CanOrder>=part.Quantity))
                choices.Add(new(item,s.Position,"Supplier",units,loads,s.Seller,s.Shelf.Price));
            if(choices.Count==0 || port.Rules.Imports.Any(x=>x.ItemId==item))
                choices.Add(new(item,port.Terminal,"Terminal",units,loads,UnitMinor:port.Rules.Imports.FirstOrDefault(x=>x.ItemId==item)?.UnitPriceMinor??b.Base(item)));
            origins.Add(choices.ToArray());
        }
        var owned=o.Fleet?.Vehicles.FirstOrDefault(x=>x.Model.EquipmentTypeId==null && !x.Model.MaterialsOnly);
        var model=owned?.Model??o.Fleet?.Models.Where(x=>x.EquipmentTypeId==null && !x.MaterialsOnly)
            .OrderBy(x=>x.PriceMinor).FirstOrDefault();
        int chance=model==null ? 0 : owned!=null ? 100 :
            (int)Math.Clamp(100*(b.Cash-price)/Math.Max(1,model.PriceMinor),0,80);
        // Линейный предварительный отбор, без построения путей по всей карте.
        long Rough(PlotView p)=>origins.Sum(list=>list.Min(s=>s.Trips*Distance(p.Position,s.Position)))+
            deliveries*Distance(p.Position,sale)+Distance(o.Participant.Position,p.Position)+Distance(p.Position,port.Terminal);
        var shortList=sites.OrderBy(Rough).ThenBy(p=>p.Id.Value).Take(10).ToArray();
        List<LocationPlan> evaluated=[];
        foreach(var p in shortList)
        {
            var at=p.Position;
            long arrival=b.Travel(o.Participant.Position,at);
            if(arrival>=1000000) continue;
            long first=arrival, partial=arrival, automated=arrival, cost=0, risk=0;
            bool feasible=true;
            List<SourcePlan> sources=[];
            void Leg(Cell to,long volume,bool input)
            {
                long trips=Ceil(volume,bag);
                long walk=b.Travel(at,to)+b.Travel(to,at);
                if(walk>=1000000) {feasible=false;return;}
                long hand=trips*walk+2*Handling(b,volume);
                first+=hand;
                long ticks=hand;
                if(chance>0 && model!=null &&
                    MovementTiming.TryFreightTicks(o,at,to,model,owned?.Vehicle.Id??0) is {} go &&
                    MovementTiming.TryFreightTicks(o,to,at,model,owned?.Vehicle.Id??0) is {} back)
                {
                    long count=Ceil(volume,model.CapacityVolume);
                    ticks=count*(go+back)+2*Ceil(volume,o.Fleet!.LoadingRate(model,owned?.Vehicle.HandlingLevel??0));
                    cost+=Economics.TransportPay(b,o.LogisticsRules.WageMinor,1,ticks);
                }
                automated+=ticks;
                partial+=input?ticks:hand;
            }
            foreach(var list in origins)
            {
                long Purchase(SourcePlan s)=>s.Units*(s.Kind switch
                {
                    "Harvest"=>LocalTrade.TimeCost(o.Map.HarvestTicksPerUnit),
                    "Plant"=>b.Base(s.Item),
                    "Machine"=>Extraction.UnitCost(b,s.Item,s.Position),
                    _=>s.UnitMinor
                });
                var source=list.GroupBy(s=>s.Kind).SelectMany(g=>g.OrderBy(s=>Distance(at,s.Position)).Take(2))
                    .MinBy(s=>Purchase(s)+LocalTrade.TimeCost(s.Trips*(b.Travel(at,s.Position)+b.Travel(s.Position,at))))!;
                risk+=Purchase(source);
                sources.Add(source);
                if(source.Kind=="Harvest" && o.Resources.First(r=>r.Position==source.Position) is {} resource)
                {
                    long stock=resource.Stock-resource.Reserved+resource.RegenerationQuantity*(horizon/resource.RegenerationTicks);
                    if(stock<source.Units) risk+=LocalTrade.TimeCost(b.Travel(at,port.Terminal)*2);
                    if(resource.Owner!=o.Participant.Id && !resource.Public) risk+=resource.PurchasePriceMinor;
                }
                Leg(source.Position,source.Units*b.Volume(source.Item),true);
            }
            Leg(sale,output,false);
            if(!feasible)continue;
            // Первые продажи в столицу и будущий сбыт не считаем дважды.
            if(sale!=port.Terminal && o.ProvincialProgram is {Status:"Open"})
                risk+=LocalTrade.TimeCost(b.Travel(at,port.Terminal));
            long score=Land(p)+risk+((100-chance)*LocalTrade.TimeCost(first)+
                chance*(LocalTrade.TimeCost(partial)+cost+LocalTrade.TimeCost(automated))/2)/100;
            evaluated.Add(new(p.Id.Value,at,Land(p),[..sources],sale,deliveries,first,partial,automated,cost,score));
        }
        var ranked=evaluated.OrderBy(x=>x.ScoreMinor).ThenBy(x=>x.Plot).Take(3).ToArray();
        if(ranked.Length==0) return [];
        Location=new(type.Id,recipe.Id,b.Tick,price,sites.Length,shortList.Length,chance,model?.Id,ranked);
        Report?.Invoke(new(b.Tick,b.Actor,"Location",old==0?"focus":"changed",reason,0,recipe.OutputItem,Location));
        return [sites.Single(p=>p.Id.Value==ranked[0].Plot)];
    }
}
