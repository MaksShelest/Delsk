namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private void CheckInstitutions(CityAccounts state, bool restoring)
    {
        if (Policy?.Institutions is not {} rules)
        {
            if (state.Procurement!=null) throw new CheckpointException("UnexpectedInstitutions");
            return;
        }
        var book=state.Procurement ?? throw new CheckpointException("MissingInstitutions");
        if (book.Orders.IsDefault || book.Facilities.IsDefault || book.Carry.IsDefault ||
            book.Orders.DistinctBy(o=>o.Id).Count()!=book.Orders.Length || book.Carry.Length!=rules.Basket.Length ||
            book.Carry.Any(c=>c<0 || c>=Policy.ReferencePopulation*10000L) ||
            !book.Facilities.Select(f=>f.Buyer).SequenceEqual(Enum.GetValues<Institution>()) ||
            book.Orders.DistinctBy(o=>o.Index).Count()!=book.Orders.Length)
            throw new CheckpointException("InvalidProcurementBook");
        foreach (var o in book.Orders)
        {
            if (o.Index<0 || o.Index>=rules.Basket.Length || o.Buyer!=rules.Basket[o.Index].Buyer ||
                o.Item!=rules.Basket[o.Index].Item || o.Created!=Tick-(Tick-1)%rules.Period ||
                o.Ceiling!=Math.Max(1,Portion(_items[o.Item].BasePriceMinor,rules.LocalPercent)) ||
                o.Deadline!=o.Created+rules.LocalTicks || o.Quantity<1 || o.Local<0 || o.Imported<0 || o.Remaining<0 ||
                o.Imported>0 && (Tick<o.Deadline || !rules.Basket[o.Index].Essential) ||
                o.Held<0 || o.Paid<o.Reimbursed || o.Reimbursed<0 || o.Paid-o.Reimbursed+o.Held>o.Allocated ||
                _economy.Accounts[_treasury].Holds.GetValueOrDefault(o.Hold)!=o.Held ||
                o.Status=="Open" && (Tick>=o.Deadline || o.Remaining==0) || o.Status!="Open" && o.Held!=0 ||
                o.Status=="Filled" && o.Remaining!=0 ||
                o.Status=="Partial" && (o.Remaining==0 || o.Remaining==o.Quantity) ||
                o.Status is "Expired" or "Refused" && o.Remaining!=o.Quantity ||
                o.Status is not ("Open" or "Filled" or "Refused" or "Partial" or "Expired"))
                throw new CheckpointException("InvalidInstitutionOrder");
        }
        foreach (var f in book.Facilities)
        {
            int share=f.Buyer==Institution.Utilities ? rules.TechnicalShare : rules.SocialShare;
            if (f.Paid*share!=f.Reimbursed*100+f.Carry || f.Carry is <0 or >99 ||
                f.Local+f.Imported>f.Demand || f.Coverage is <0 or >100 ||
                f.Published!=f.Filled+f.Partial+f.Expired+f.Refused+book.Orders.Count(o=>o.Buyer==f.Buyer && o.Status=="Open"))
                throw new CheckpointException("InvalidInstitutionTotals");
        }
        if (!restoring) return;
        var receipts=_events.Where(e=>e.Type is "InstitutionPurchase" or "InstitutionImport" or "InstitutionGrant").ToArray();
        var published=EventsOfType("InstitutionPublished").ToDictionary(e=>e.EntityId);
        if (receipts.Any(e=>!published.TryGetValue(e.EntityId,out var p) || p.ItemId!=e.ItemId ||
            e.Tick<=p.Tick || e.Tick>p.Tick+rules.LocalTicks || e.Quantity<=0 || e.AmountMinor<=0 ||
            e.Type=="InstitutionImport" && e.Tick!=p.Tick+rules.LocalTicks) ||
            !receipts.Select(e=>(e.Tick,e.Type,e.AmountMinor)).SequenceEqual(_economy.Ledger
                .Where(l=>l.Reason is "InstitutionPurchase" or "InstitutionImport" or "InstitutionGrant")
                .Select(l=>(l.Tick,l.Reason,l.AmountMinor))))
            throw new CheckpointException("InvalidInstitutionReceipts");
        var closed=EventsOfType("InstitutionClosed").ToDictionary(e=>e.EntityId);
        long first=Tick-(Tick-1)%rules.Period;
        if (published.Values.Count(e=>e.Tick==first)!=book.Orders.Length ||
            published.Count!=closed.Count+book.Orders.Count(o=>o.Status=="Open"))
            throw new CheckpointException("InvalidPublicationCount");
        foreach(var o in book.Orders)
        {
            var rows=receipts.Where(e=>e.EntityId==o.Id).ToArray();
            if (!published.TryGetValue(o.Id,out var p) || p.Tick!=o.Created || p.AmountMinor!=o.Allocated ||
                p.Quantity!=o.Quantity || p.ReasonCode!=o.Buyer.ToString() || p.ItemId!=o.Item ||
                o.Local!=rows.Where(e=>e.Type=="InstitutionPurchase").Sum(e=>e.Quantity) ||
                o.Imported!=rows.Where(e=>e.Type=="InstitutionImport").Sum(e=>e.Quantity) ||
                o.Reimbursed!=rows.Where(e=>e.Type=="InstitutionGrant").Sum(e=>e.AmountMinor) ||
                o.Paid!=rows.Where(e=>e.Type!="InstitutionGrant").Sum(e=>e.AmountMinor) ||
                closed.TryGetValue(o.Id,out var end)!=(o.Status!="Open") ||
                end!=null && (end.ReasonCode!=o.Status || end.Quantity!=o.Remaining || end.AmountMinor!=o.Paid))
                throw new CheckpointException("InvalidInstitutionReceipt");
        }
        foreach (var f in book.Facilities)
        {
            var history=published.Values.Where(e=>e.ReasonCode==f.Buyer.ToString()).ToArray();
            if (f.Published!=history.Length || f.Allocated!=history.Sum(e=>e.AmountMinor))
                throw new CheckpointException("InvalidInstitutionFunding");
            var paid=receipts.Where(e=>published[e.EntityId].ReasonCode==f.Buyer.ToString()).ToArray();
            if (f.Demand!=published.Values.Where(e=>e.ReasonCode==f.Buyer.ToString()).Sum(e=>e.Quantity) ||
                f.Local!=paid.Where(e=>e.Type=="InstitutionPurchase").Sum(e=>e.Quantity) ||
                f.Imported!=paid.Where(e=>e.Type=="InstitutionImport").Sum(e=>e.Quantity) ||
                f.Paid!=paid.Where(e=>e.Type!="InstitutionGrant").Sum(e=>e.AmountMinor) ||
                f.Reimbursed!=paid.Where(e=>e.Type=="InstitutionGrant").Sum(e=>e.AmountMinor))
                throw new CheckpointException("InvalidInstitutionHistory");
        }
    }
}
