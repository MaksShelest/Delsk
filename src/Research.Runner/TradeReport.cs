using Simulation.Core;

// Продажа привязана к событию расчёта. Публикации, заявки и зеркала выручки
// служат только для атрибуции и сверки. Все величины в расчёте целые.
internal static class TradeReport
{
    private sealed record Amount(long Units,long Minor)
    {
        public decimal Coins => Minor/100m;
    }

    internal static object Read(WorldView state,CommunityView city,SimulationEvent[] events,LedgerRecord[] ledger,bool supply)
    {
        var contracts=state.DeliveryContracts.ToDictionary(d=>d.Id);
        var allocations=state.MarketAllocations.ToDictionary(a=>a.Id);
        var settlements=state.Settlements.ToDictionary(s=>s.Id);
        var reasons=new Dictionary<string,string>
        {
            ["WholesaleSale"]="WholesalePayment", ["ShopPurchase"]="ShopPurchase", ["DeliveryReceived"]="DeliveryPayment",
            ["PurchaseCollected"]="PickupPayment", ["CapitalSaleSettled"]="CapitalSettlement",
            ["KitSale"]="KitPayment", ["MunicipalFood"]="MunicipalFood", ["InstitutionPurchase"]="InstitutionPurchase",
            ["ResidentPurchase"]="ResidentPurchase", ["DurablePurchase"]="DurablePurchase",
            ["ImportPurchased"]="ImportPurchase", ["ConsumerImport"]="ConsumerImport",
            ["DurableImport"]="DurableImport", ["InstitutionImport"]="InstitutionImport"
        };
        var paid=events.Where(e=>reasons.ContainsKey(e.Type) && e.AmountMinor>0).ToArray();
        var postings=ledger.Where(l=>reasons.ContainsValue(l.Reason)).ToLookup(l=>(l.Tick,l.Reason,l.AmountMinor));
        var receipts=paid.ToLookup(e=>(e.Tick,Reason:reasons[e.Type],e.AmountMinor));
        if (paid.Any(e=>e.Quantity<=0) || receipts.Count!=postings.Count ||
            receipts.Any(g=>postings[g.Key].Count()!=g.Count()))
            throw new InvalidDataException("Trade receipts disagree with journal");

        string? Channel(SimulationEvent e) => e.Type switch
        {
            "ResidentPurchase" or "DurablePurchase"=>"residents",
            "MunicipalFood" or "InstitutionPurchase"=>"municipality",
            "ShopPurchase" or "WholesaleSale"=>"b2b",
            "DeliveryReceived"=>contracts[e.EntityId] switch
            {
                {Buyer:null}=>"ordinary",
                var c when c.Buyer!=c.Supplier=>"b2b",
                _=>null
            },
            "PurchaseCollected"=>allocations[e.EntityId] is var a && a.Seller!=a.Buyer ? "b2b" : null,
            "CapitalSaleSettled"=>"ordinary",
            "KitSale"=>"technology",
            "ConsumerImport" or "DurableImport"=>"residentImports",
            "InstitutionImport"=>"municipalImports",
            "ImportPurchased"=>"ownerImports",
            _=>null
        };
        static Amount Total(IEnumerable<SimulationEvent> rows) => new(rows.Sum(e=>e.Quantity),rows.Sum(e=>e.AmountMinor));
        static decimal? Share(long n,long d)=>d==0 ? null : decimal.Round(100m*n/d,4);
        var channels=paid.ToLookup(Channel);
        var totals=new Dictionary<string,Amount>();
        foreach(string name in new[]{"residents","municipality","b2b","ordinary","technology","residentImports","municipalImports","ownerImports"})
            totals[name]=Total(channels[name]);
        var local=channels["residents"].Concat(channels["municipality"]).Concat(channels["b2b"]);
        var exports=channels["ordinary"].Concat(channels["technology"]);
        totals["internal"]=Total(local);
        totals["exports"]=Total(exports);
        totals["npc"]=Total(local.Concat(exports));
        var high=Total(exports.Where(e=>e.ItemId is "chip" or "board" or "motor" or "electronics" or
            "controller" or "conveyor" or "prochip" or "drive"));
        var market=state.CapitalDemand;
        var capital=channels["ordinary"].ToLookup(e=>e.Type=="DeliveryReceived" ?
            contracts[e.EntityId].CapitalOfferId : settlements[e.EntityId].OfferId);
        var orders=market?.Orders.Select(o=>
        {
            var item=o.Definition;
            var sales=capital[item.Id];
            var sold=Total(sales);
            return new
            {
                item.Id, item.ItemId, o.CreatedTick, o.ExpiresAtTick, item.Quantity, item.UnitPriceMinor,
                o.ReleasedQuantity, Sold=sold.Units, Paid=sold.Minor, FirstSale=sales.Min(e=>(long?)e.Tick),
                Status=sold.Units==item.Quantity ? "Filled" : o.ExpiresAtTick>state.Tick ? "Open" :
                    sold.Units>0 ? "Partial" : "Expired"
            };
        }).ToArray();
        var kitEvents=events.Where(e=>e.Type.StartsWith("Kit",StringComparison.Ordinal)).ToLookup(e=>e.EntityId);
        var kits=events.Where(e=>e.Type=="KitPublished").Select(p=>
        {
            var rows=kitEvents[p.EntityId];
            var end=rows.SingleOrDefault(e=>e.Type is "KitCompleted" or "KitExpired" or "KitCancelled");
            var participants=rows.Where(e=>e.Type=="KitAccepted").Select(e=>e.ActorId!.Value.Value).Distinct().ToArray();
            var payments=rows.Where(e=>e.Type=="KitSale");
            return new
            {
                Id=p.EntityId,Opened=p.Tick,Expires=p.Quantity,Limit=p.AmountMinor,Participants=participants,
                Closed=end?.Tick,Status=end?.Type ?? "Open",Paid=payments.Sum(e=>e.AmountMinor),
                Reason=end?.Type=="KitExpired" ? participants.Length==0 ? "NoParticipants" : "Incomplete" : end?.Type=="KitCancelled" ? "Withdrawn" : "",
                Actions=rows.Where(e=>e.ActorId!=null).Select(e=>new {e.Tick,e.Type,Actor=e.ActorId!.Value.Value,e.ItemId,e.Quantity,e.AmountMinor})
            };
        }).ToArray();
        var windows=market?.Periods.Where(p=>p.Allowance!=null).GroupBy(p=>p.Allowance!.Starts).Select(g=>
        {
            var a=g.First().Allowance!;
            var rows=orders!.Where(o=>o.CreatedTick>=g.Key && o.CreatedTick<=g.Last().Tick).ToArray();
            long regular=g.Sum(p=>p.MonetaryBudgetMinor);
            var kit=kits.SingleOrDefault(k=>k.Opened==g.Key);
            long locked=kit?.Status is "Open" or "KitCompleted" ? kit.Limit : 0;
            long settled=rows.Sum(o=>o.Paid)+(kit?.Paid ?? 0);
            if (regular+locked>a.Limit || settled>regular+locked)
                throw new InvalidDataException("Excess export commitments");
            return new {a.Starts,a.Population,a.Limit,Ordinary=regular,Kit=locked,Paid=settled,Use=Share(settled,a.Limit)};
        });
        var procurement=events.Where(e=>e.Type.StartsWith("Institution",StringComparison.Ordinal)).ToLookup(e=>e.EntityId);
        var institutions=events.Where(e=>e.Type=="InstitutionPublished").Select(p=>
        {
            var rows=procurement[p.EntityId];
            var end=rows.SingleOrDefault(e=>e.Type=="InstitutionClosed");
            var localSale=Total(rows.Where(e=>e.Type=="InstitutionPurchase"));
            var foreign=Total(rows.Where(e=>e.Type=="InstitutionImport"));
            long grant=rows.Where(e=>e.Type=="InstitutionGrant").Sum(e=>e.AmountMinor);
            return new
            {
                Id=p.EntityId,Opened=p.Tick,Buyer=p.ReasonCode,p.ItemId,p.Quantity,Allocated=p.AmountMinor,
                Closed=end?.Tick,Status=end?.ReasonCode ?? "Open",Local=localSale.Units,Imported=foreign.Units,
                Paid=localSale.Minor+foreign.Minor,Grant=grant,Own=localSale.Minor+foreign.Minor-grant,
                Missing=p.Quantity-localSale.Units-foreign.Units
            };
        });
        var gaps=events.Where(e=>e.Type=="LocalSupplyGap").SelectMany(e=>
        {
            var codes=e.ReasonCode.Split('|');
            return codes.Skip(1).Select(c=>new {Channel=codes[0],e.ItemId,Code=c.TrimStart('?'),
                Evidence=c.StartsWith('?') ? "Hypothesis" : "Observed",e.Quantity});
        }).GroupBy(e=>new { e.Channel,e.ItemId,e.Code,e.Evidence }).Select(g=>new
            {g.Key.Channel,g.Key.ItemId,g.Key.Code,g.Key.Evidence,Cases=g.Count(),Units=g.Sum(e=>e.Quantity)});
        return new
        {
            Turnover=totals, InternalShare=Share(totals["internal"].Minor,totals["npc"].Minor),
            InternalToExports=Share(totals["internal"].Minor,totals["exports"].Minor),
            HighTech=high,HighTechShare=Share(high.Minor,totals["exports"].Minor),
            ByItem=channels.Where(g=>g.Key!=null).SelectMany(g=>g.GroupBy(e=>e.ItemId)
                .Select(items=>new {Channel=g.Key,Item=items.Key,Sales=Total(items),First=items.Min(e=>e.Tick)})),
            Facilities=city.Data.Facts?.Procurement?.Facilities,Institutions=institutions,Kits=kits,Windows=windows,
            Orders=orders,Gaps=gaps,
            Supply=supply?new[]{"WholesaleOffered","WholesaleAccepted","WholesaleSale","WholesaleCancelled",
                "WholesaleExpired","PickupOverdue","BoxesUsed","GoodsPacked","GoodsUnpacked","MaintenanceLow",
                "MaintenanceDue","MaintenanceSettled","DefectMaterial","PlantRestored","RouteFinishing","HaulClosed"}
                .Select(kind=>
                {
                    var rows=events.Where(e=>e.Type==kind).ToArray();
                    return new {Kind=kind,Cases=rows.Length,Units=rows.Sum(e=>e.Quantity),
                        Minor=kind is "WholesaleSale" or "HaulClosed"?rows.Sum(e=>e.AmountMinor):0};
                }):null
        };
    }
}
