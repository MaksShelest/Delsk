using Simulation.Core;
using static Agents.Algorithmic.Business;

namespace Agents.Algorithmic;

// Память об опыте дополняет историю V5. Длительное отсутствие на полке
// само по себе не стирает отрицательный результат последнего опыта.
internal sealed class MarketEvidence(string item)
{
    public string Item {get;init;}=item;
    public long At {get;set;}
    public long Trials {get;set;}
    public long Misses {get;set;}
    public long Exposure {get;set;}
    public long Sold {get;set;}
    public long Price {get;set;}
    public long Profit {get;set;}
    public long RegularAt {get;set;}
    public long Competitors {get;set;}
    public long Buyer {get;set;}
    public long Offered {get;set;}
    public long LastLot {get;set;}
    public bool Valid() => Item.Length>0 && At>=0 && Trials>=0 && Misses>=0 && Exposure>=0 && Price>=0 && Sold>=0;

    internal static long Competition(RetailView m,long actor,string item) =>
        m.Offers.Count(x=>x.Seller!=actor && x.Shelf.Item==item && x.CanOrder>0);

    internal static void Learn(ControllerObservation o,EnterpriseMemory ops,Observation outcome)
    {
        var row=ops.Evidence.Find(x=>x.Item==outcome.Item);
        if (row==null)
        {
            row=new(outcome.Item);
            BusinessMemory.Keep(ops.Evidence,row,32);
        }
        row.At=o.Tick;
        if (outcome.Trial) row.Trials++;
        row.Misses=outcome.Failures==0?0:Math.Min(16,row.Misses+1);
        row.Exposure=outcome.Failures==0?0:row.Exposure+outcome.Duration;
        row.Price=outcome.Price;
        row.Sold=outcome.Sold;
        row.LastLot=outcome.Sent;
        row.Profit=outcome.Result;
        row.Competitors=Competition(o.Retail!,o.Participant.Id.Value,row.Item);
        if (outcome.Failures==0)
        {
            if (outcome.Trial)
            {
                ops.Stats.Promoted++;
                ops.Note(o.Tick,"Regular",row.Item,outcome.Sold,outcome.Duration);
            }
            row.RegularAt=o.Tick;
        }
    }

    internal string? Rationale(long tick,long ask,long buyer,long competitors,long funded,long window,long pause)
    {
        if (Misses==0) return "Paid";
        if (tick-At<Math.Min(window/4,pause/2)) return null;
        if (buyer!=0 && buyer!=Buyer || funded>0 && funded>Offered) return "NewDemand";
        // Если вся партия распродана, убыток может объясняться фиксированной
        // стоимостью поездки. Снижать цену в этой ситуации нет оснований.
        if (Sold>0 && Sold==LastLot && tick-At>=pause && Misses==1) return "LargerLot";
        if (competitors<Competitors && tick-At>=pause) return "SupplyChanged";
        if (ask<Price && (Price-ask)*20>=Price && tick-At>=pause) return "NewPrice";
        // Чем дольше товар действительно был доступен и чем больше безуспешная
        // партия, тем ниже ценность повторного измерения при тех же условиях.
        long penalty=Misses+Math.Min(16,Exposure/window)+Math.Max(0,LastLot-Sold);
        return tick-At>=pause*penalty*penalty?"Recheck":null;
    }
}

internal sealed record RetailCandidate(ControllerInventory Source,string Reason,long Units,long Price,long Interest);

internal static class Assortment
{
    internal static long FreeStock(Business b,ControllerInventory source,string item)
    {
        long free=Free(source,item);
        if (free<=0) return 0;
        if (b.Stage>0) free=LocalTrade.Surplus(b,source,item,free);
        bool counted=source.Id==b.Bag.Id || b.O.Enterprises.Any(x=>x.InputId==source.Id || x.OutputId==source.Id);
        var a=InventoryPolicy.Evaluate(b,item,counted?0:free);
        long local=RecipeMarket.Surplus(b,source,item);
        // Локальный минимум сохраняется даже при наличии запаса в другом месте.
        if (b.Lines.Any(x=>x.Input.Id==source.Id && x.Recipe.Uses(item)))
            local=Math.Min(local,Math.Max(0,free-a.Production-a.Safety));
        long available=Math.Min(free,Math.Min(local,a.Free));
        if (b.Portfolio?.ReviewRetail==true) available=ShopDevelopment.Surplus(b,item,available);
        return available;
    }

    internal static void Generate(Business b,Options options)
    {
        var ops=b.Memory.Enterprise!;
        var memory=b.Memory.Market!;
        if (!b.Settings.TradeEnabled || b.O.Retail is not {} market ||
            b.O.Buildings.FirstOrDefault(x=>x.Kind==BuildingKind.Shop) is not {} shop ||
            memory.Active!=null && (b.Forecast==null || memory.Active.Stocked==0) || memory.Companion!=null || b.Tick<ops.LastRetail ||
            b.O.OwnDeliveryContracts.Any(d=>d.Supplier.Value==b.Actor && d.ClosedTick==null)) return;
        ops.LastRetail=b.Tick+b.Settings.DecisionIntervalTicks;
        if (b.Forecast!=null && memory.Active==null && memory.Style!="off" && b.Tick>=memory.NextTrial &&
            b.Bag.OccupiedVolume==0 && b.Lines.Length>0 && !b.O.Participant.Busy)
            OpportunityPolicy.Gather(b,options,shop);
        var warehouses=b.O.Buildings.Where(x=>x.Kind==BuildingKind.Warehouse).Select(x=>b.Store(x.InputId));
        var bins=b.O.Equipment.Where(x=>x.Deployed==true && x.Motion==null).Select(x=>b.Store(x.StorageId));
        bool review=b.Portfolio?.ReviewRetail==true;
        var sources=b.Lines.SelectMany(x=>new[]{x.Output,x.Input}).Concat(warehouses).Concat(bins).DistinctBy(x=>x.Id)
            .SelectMany(s=>s.Stock.Where(x=>x.Quantity>x.Reserved).Select(x=>(Store:s,Item:x.ItemId)))
            .Where(x=>review || x.Item is not ("box" or "spare" or "lubricant"))
            .OrderByDescending(x=>b.Memory.Trade!.Find(x.Item)?.LastDemand??0).ThenBy(x=>x.Item,StringComparer.Ordinal)
            .AsEnumerable();
        // Приоритет у готового выпуска, включая ранее выбранные рецепты.
        // Остальные источники просматриваем со сдвигом, без вечного хвоста.
        if (review)
        {
            var batch=sources.ToArray();
            int first=(int)(b.Tick/b.Settings.DecisionIntervalTicks%Math.Max(1,batch.Length));
            var shifted=batch.Skip(first).Concat(batch.Take(first));
            // Каждый третий пересмотр без приоритета выпуска, включая редкие остатки.
            sources=b.Tick/b.Settings.DecisionIntervalTicks%3==0 ? shifted : shifted.OrderByDescending(x=>
                b.Lines.Any(l=>l.Output.Id==x.Store.Id) && b.Outlook(x.Item).Volume(b.Tick)>0);
            ShopDevelopment.Relist(b,options,shop);
        }
        foreach (var (source,item) in sources.Take(2*b.Depth))
        {
            var l=b.Lines.FirstOrDefault(x=>x.Output.Id==source.Id || x.Input.Id==source.Id) ??
                b.Lines.FirstOrDefault(x=>x.Recipe.Uses(item)) ?? b.Lines[0];
            long free=FreeStock(b,source,item);
            if (free<=0) options.Assess(l,"StockShelf",item,"ProductionReserve");
            if (free<=0 || options.Candidates.Any(x=>x.Goal=="StockAhead" && x.Details.Item==item)) continue;
            if (b.Forecast!=null)
            {
                if (memory.Active==null || review && memory.Active.Stocked>0 && memory.Active.Item!=item ||
                    memory.Active.Item==item && market.Offers.Any(x=>x.Seller==b.Actor && x.Shelf.Item==item && x.Units>0))
                    OpportunityPolicy.Offer(b,options,l,source,item,free,shop);
                continue;
            }
            LegacyOffer(b,options,l,source,item,free,shop);
        }
    }

    // Поколения без рыночного прогноза сохраняют прежнюю оценку пробы.
    private static void LegacyOffer(Business b,Options options,Line l,ControllerInventory source,
        string item,long free,ControllerBuilding shop)
    {
        var ops=b.Memory.Enterprise!;
        var memory=b.Memory.Market!;
        var market=b.O.Retail!;
        var (demand,ceiling)=ShopPolicy.Demand(b,item);
        var prior=ops.Evidence.Find(x=>x.Item==item);
        var trace=b.Memory.Trade!.Find(item);
        long buyer=trace!=null && trace.LastDemand>(prior?.At??0)?trace.LastBuyer:0;
        long sellers=MarketEvidence.Competition(market,b.Actor,item);
        long basis=b.Base(item);
        long ask=prior is {Misses:>0}?Math.Max(basis*9/10,prior.Price*9/10):basis;
        bool regular=prior is {RegularAt:>0,Misses:0} && b.Tick-prior.RegularAt<2*memory.Window;
        string? why=prior?.Rationale(b.Tick,ask,buyer,sellers,demand,memory.Window,memory.Pause);
        if (prior!=null && why==null)
        {
            options.Assess(l,"Trial",item,"NoNewEvidence");
            ops.Stats.AvoidedRepeat++;
            ops.Note(b.Tick,"SkipTrial",item,prior.Misses,b.Tick-prior.At,"NoNewEvidence");
            options.Exclude("Trial","NoNewEvidence",l);
            return;
        }
        long export=b.Orders(item).FirstOrDefault()?.UnitPriceMinor??0;
        long interest=demand+Math.Min(b.Settings.BatchQuantity,trace?.Missing??0);
        if (regular || prior is {Sold:>0} && prior.Sold==prior.LastLot) ask=prior!.Price;
        if (why=="LargerLot") interest=Math.Max(interest,2*prior!.Sold);
        if (prior==null && demand==0) ask=basis*110/100;
        if (ceiling>0) ask=Math.Min(ceiling,Math.Max(ask,(basis+ceiling)/2));
        if (b.O.Economics?.Industry?.City!=null && !market.Residents.IsDefault &&
            market.Residents.Any(x=>x.ItemId==item && x.Quantity>0))
        {
            // На повторной пробе сохраняем уценку. Сопоставляем цену с
            // открытыми полками, где ещё есть физический остаток.
            long cheapest=market.Offers.Where(x=>x.Seller!=b.Actor && x.Shelf.Open &&
                x.Shelf.Item==item && x.Units>0).Select(x=>x.Shelf.Price).DefaultIfEmpty(ask).Min();
            ask=Math.Min(ask,cheapest+cheapest/20);
            if (prior is {Misses:>0} && why=="NewPrice") ask=Math.Min(ask,prior.Price*9/10);
        }
        if (prior is {Misses:>0} && why=="NewPrice" && ask*20>prior.Price*19) return;
        if (market.Offers.Count(x=>x.Shelf.Shop==shop.Id.Value)>=b.O.Retail!.Slots(shop.Level) &&
            !market.Offers.Any(x=>x.Shelf.Shop==shop.Id.Value && x.Shelf.Item==item) && interest>0)
            Rotate(b,options,shop.Id.Value,item,interest);
        ShopPolicy.Offer(b,options,l,item,free,export,new(source,regular?"RepeatSales":why??"Explore",demand,ask,interest));
    }

    // При занятой полке возврат дешёвого остатка конкурирует с продажами.
    // Учитываем готовый к выкладке товар с наблюдаемым спросом и собственный
    // недостающий ингредиент. Выручка появляется только при реальной продаже.
    internal static long Release(Business b,Listing current)
    {
        long value=0;
        foreach (var line in b.Lines)
        {
            if (line.Recipe.Uses(current.Shelf.Item) && line.Margin>0 && line.Buyers>line.Held &&
                line.Recipe.Ingredients.Any(i=>i.ItemId==current.Shelf.Item && Free(line.Input,i.ItemId)<i.Quantity))
                value=Math.Max(value,line.Margin);
            if (line.Product==current.Shelf.Item || line.Margin<=0 || b.Preparing(line)) continue;
            var (demand,ceiling)=ShopPolicy.Demand(b,line.Product);
            long available=Math.Min(demand,b.Settings.BatchQuantity);
            if (available==0 || ceiling==0) continue;
            long q=Math.Min(available,FreeStock(b,line.Output,line.Product));
            long gross=q*(b.Forecast==null ? Math.Min(b.Base(line.Product),ceiling) : ceiling);
            value=Math.Max(value,gross-Economics.Tax(b,gross));
        }
        return value;
    }

    internal static void Rotate(Business b,Options options,long shop,string alternative,long demand)
    {
        var m=b.Memory.Market!;
        foreach (var x in b.O.Retail!.Offers.Where(x=>x.Shelf.Shop==shop).OrderBy(x=>x.Sold))
        {
            var trace=b.Memory.Trade!.Find(x.Shelf.Item);
            if (b.Portfolio?.ReviewRetail==true && !ShopDevelopment.Replaceable(b,x)) continue;
            if (b.Portfolio?.ReviewRetail!=true && (trace==null || trace.Offered<m.Window/2 && x.Units>0 ||
                trace.LastSold>0 && b.Tick-trace.LastSold<m.Window || b.O.Retail.Development?.FlexibleRotation!=true && x.Units>b.Room(b.Bag,x.Shelf.Item))) continue;
            ShopPolicy.Withdraw(b,options,x,"Rotate",demand*b.Base(alternative));
            break;
        }
    }

    // Две выкладки по одному адресу, без нового географического плеча.
    internal static Intent Pair(Business b,Intent main,IEnumerable<Intent> pool)
    {
        if (main.Goal is not ("Trial" or "StockShelf") || b.Memory.Trade!.SeparateTrips ||
            b.Portfolio?.ReviewRetail==true && b.Memory.Market!.Companion!=null) return main;
        var market=b.Memory.Market!;
        var store=b.Store(main.Steps[^1].Destination);
        var shop=b.O.Buildings.First(x=>x.InputId==store.Id);
        long occupied=b.O.Retail!.Offers.Count(x=>x.Shelf.Shop==shop.Id.Value);
        if (b.O.Retail!.Slots(shop.Level)-occupied<2) return main;
        var load=main.Steps.First(x=>x.Kind==ActionKind.Transfer);
        var source=b.Store(load.Source);
        foreach (var other in pool.Where(x=>x.Goal=="Trial" && x.Details.Item!=main.Details.Item).Take(b.Depth))
        {
            var extra=other.Steps.First(x=>x.Kind==ActionKind.Transfer);
            if (b.Store(extra.Source).Position!=source.Position || other.Steps[^1].Destination!=store.Id) continue;
            long volume=load.Quantity*b.Volume(load.ItemId)+extra.Quantity*b.Volume(extra.ItemId);
            long work=2*Flow.Handling(b,extra.Quantity*b.Volume(extra.ItemId))+1;
            long risk=other.Steps[^1].Quantity*b.Base(extra.ItemId)+work;
            if (volume>b.Bag.Capacity-b.Bag.OccupiedVolume-b.Bag.ReservedCapacity ||
                volume>store.Capacity-store.OccupiedVolume-store.ReservedCapacity ||
                risk+main.Details.Cost>ShopPolicy.Budget(b) ||
                other.Details.Benefit-other.Details.Cost<=OwnerCost.Marginal(b,main.Details.Duration,work)) continue;
            market.Companion=MarketMemory.PlacementFor(b,other);
            var steps=main.Steps.ToList();
            steps.InsertRange(0,other.Steps.Where(x=>x.Kind==ActionKind.SetShelf));
            steps.Insert(steps.IndexOf(load)+1,extra);
            steps.Add(other.Steps[^1]);
            return main with {Steps=[..steps],Details=main.Details with {Duration=main.Details.Duration+work}};
        }
        return main;
    }
}
