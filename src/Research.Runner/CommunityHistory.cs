using Simulation.Core;

internal sealed record CommunitySample(long Tick,CommunityView City,AssetSample[] Assets,SupplySample[] Market);
internal sealed record AssetSample(long Actor,ConditionView Asset,int Level,long Staff,long Capacity,long Batches);
internal sealed record SupplySample(long Actor,string Item,long Quantity,long Funded,long Limit,long Units,long Available,
    long MinimumPrice,string Constraint,long Waiting,long Vehicles);
internal sealed record PaymentSample(long Start,long End,string From,string To,string Reason,long Minor,int Entries);

// Состояние на правой границе окна. Обороты только за прошедший интервал.
// Курсор журнала и неполное окно восстанавливаются вместе с транспортной диагностикой.
internal sealed class CommunityHistory
{
    public List<CommunitySample> Samples {get;init;}=[];
    public List<PaymentSample> Payments {get;init;}=[];
    public int Cursor {get;set;}

    public void Take(SimulationEngine engine,WorldView world)
    {
        if(engine.Community() is not {} city||Samples.LastOrDefault()?.Tick==world.Tick)return;
        long start=Samples.LastOrDefault()?.Tick??0;
        var accounts=world.Accounts.ToDictionary(x=>x.Id,x=>x.Kind);
        List<AssetSample> assets=[];
        List<SupplySample> market=[];
        foreach(var actor in world.Participants)
        {
            accounts[actor.AccountId]="actor-"+actor.Id.Value;
            var view=engine.RetailOf(actor.Id)!;
            foreach(var asset in view.Service)
            {
                var plant=world.Enterprises.FirstOrDefault(e=>asset.Kind=="plant"&&e.Id.Value==asset.Id);
                assets.Add(new(actor.Id.Value,asset,plant?.Level??world.Buildings.FirstOrDefault(b=>b.Id.Value==asset.Id)?.Level??1,
                    plant?.Staff??0,plant?.StaffCapacity??0,plant?.CompletedBatches??0));
            }
            foreach(var need in view.Demand.Where(d=>d.Buyer==actor.Id.Value))
            {
                var offers=view.Offers.Where(x=>x.Seller!=actor.Id.Value&&x.Shelf.Item==need.Item).ToArray();
                var units=offers.Sum(x=>x.Units);
                var available=offers.Where(x=>x.Shelf.Price<=need.Ceiling).Sum(x=>x.CanOrder);
                var price=offers.Where(x=>x.Units>0).Select(x=>x.Shelf.Price).DefaultIfEmpty().Min();
                market.Add(new(actor.Id.Value,need.Item,need.Quantity,need.Funded,need.Ceiling,units,available,price,
                    need.Quantity==0?"Covered":need.Funded==0?"Reserve":offers.Length==0?"NoListing":units==0?"Empty":
                    price>need.Ceiling?"Price":available==0?"PickupSpace":"Available",
                    view.Waiting.Where(x=>x.Item==need.Item).Sum(x=>x.Remaining),view.Service.Count(s=>s.Kind=="vehicle")));
            }
        }
        Samples.Add(new(world.Tick,city,[..assets],[..market]));
        string Label(AccountId id)=>id.Value==0?"External":accounts.GetValueOrDefault(id,"Escrow");
        foreach(var g in engine.LedgerSince(Cursor).GroupBy(x=>(From:Label(x.DebitAccount),To:Label(x.CreditAccount),x.Reason)))
            Payments.Add(new(start,world.Tick,g.Key.From,g.Key.To,g.Key.Reason,g.Sum(x=>x.AmountMinor),g.Count()));
        Cursor=engine.HistoryCounts.Postings;
    }
}
