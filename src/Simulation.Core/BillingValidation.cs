namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    private void RestoreBilling(BillingState? state)
    {
        InvalidateInvoices();
        _billingProof = null;
        _roadAccruals.Clear();_roadInvoices.Clear();_roadAutoPay.Clear();_roadClearing=0;
        if(Billing is null){if(state is not null)throw new CheckpointException("UnexpectedBilling");return;}
        if(state is null)throw new CheckpointException("MissingBilling");
        _roadClearing=state.ClearingAccount;
        foreach(var a in state.Accruals)_roadAccruals.Add((a.Payer.Value,a.Recipient.Value),a.Units);
        foreach(var i in state.Invoices)_roadInvoices.Add(i.Id,i);
        foreach(var p in state.Preferences)_roadAutoPay.Add(p.Actor.Value,p.AutoPay);
    }
    private bool BillingRecipient(long id)=>id==0||_actors.ContainsKey(id);
    // The only new journal writes allowed between ticks are physical traffic witnesses.
    private bool IsBillingTravelEvent(SimulationEvent e)
    {
        if(UsesFreeVehicleControl&&e.Type=="TrafficLaneState")
        {
            if(e.Tick!=Tick||e.Phase!=9||e.ActorId is not {} laneOwner||FindBody(e.EntityId) is not {} laneBody||
                laneBody.Owner!=laneOwner||!LaneBody(laneBody)||e.Quantity is <0 or >4||e.AmountMinor!=0||e.CommandId is not null||
                !string.IsNullOrEmpty(e.ItemId)||e.ReasonCode is null||e.ReasonCode.Length>32)return false;
            var coordinates=e.ReasonCode.Split(',');
            return coordinates.Length==2&&int.TryParse(coordinates[0],out int lx)&&int.TryParse(coordinates[1],out int lz)&&
                _map.Walkable(new(lx,lz))&&(e.Quantity==0||RoadLevel(new(lx,lz))>0);
        }
        bool newUnbilledTraffic=UsesAcceleratedMovement&&Roads is not null&&e.Type=="TrafficCellEntered";
        if(Billing is null&&!newUnbilledTraffic||e.Tick!=Tick||e.Phase!=9||e.ActorId is not {} owner||
            FindBody(e.EntityId) is not {} body||body.Owner!=owner||e.Quantity<=0||e.AmountMinor!=0||e.CommandId is not null||
            e.Type is not ("BillingDistance" or "TrafficCellEntered"))return false;
        if(!UsesAcceleratedMovement||e.Type=="TrafficCellEntered")return e.Quantity<=80;
        if(e.ReasonCode is null||e.ReasonCode.Length>32)return false;
        var parts=e.ReasonCode.Split(',');
        if(parts.Length!=2||!int.TryParse(parts[0],out int x)||!int.TryParse(parts[1],out int z))return false;
        int level=RoadLevel(new(x,z));if(level is <1 or >3)return false;
        int speed=Math.Min(body.Speed,SurfaceLimit(new(x,z)));
        return e.Quantity<=(Movement.Version==2?speed*6:(speed*5+1)/2);
    }
    // Опубликованные проводки и события только дописываются. Сами счета и
    // доли неизменяемы, при любой правке меняется ссылка на запись.
    private sealed record BillingProof(RoadInvoice[] Invoices, long Tick, long NextId,
        long NextPenalty, int Created, int Penalties, int Postings);
    private BillingProof? _billingProof;

    private bool BillingProofStillValid(int created, int penalties)
    {
        if (!_stepping || _phase != 9 || _billingProof is not { } proof ||
            Tick < proof.Tick || _nextId < proof.NextId || Tick >= proof.NextPenalty ||
            created != proof.Created || penalties != proof.Penalties ||
            _economy.Ledger.Count < proof.Postings ||
            !proof.Invoices.SequenceEqual(_roadInvoices.Values, ReferenceEqualityComparer.Instance))
            return false;
        for (int i = proof.Postings; i < _economy.Ledger.Count; i++)
            if (_economy.Ledger[i].Reason?.StartsWith("Road", StringComparison.Ordinal) == true)
                return false;
        _billingProof = proof with { Postings = _economy.Ledger.Count };
        return true;
    }

    private void ValidateBilling()
    {
        if(Billing is null)return;
        void Require(bool valid){if(!valid)throw new InvalidOperationException("Invalid billing state");}
        Require(_economy.Accounts.TryGetValue(_roadClearing,out var clearing)&&clearing.Kind=="RoadClearing"&&clearing.Balance==0&&clearing.Reserved==0);
        Require(_roadAutoPay.Keys.Order().SequenceEqual(_actors.Keys.Order()));
        foreach(var entry in _roadAccruals)Require(_actors.ContainsKey(entry.Key.Payer)&&BillingRecipient(entry.Key.Recipient));
        foreach(long payer in _actors.Keys)Require(_roadAccruals.Where(x=>x.Key.Payer==payer).Sum(x=>x.Value)>=0);
        if (_roadInvoices.Count == 0) return;
        // Сверку клиринга и начислений выше выполняем безусловно. Для истории
        // обязательна полная проверка также при загрузке, сохранении и явном аудите.
        int issued = EventsOfType("BillingInvoiceCreated").Count;
        int charged = EventsOfType("BillingPenaltyAccrued").Count;
        if (BillingProofStillValid(issued, charged)) return;
        _billingProof = null;
        long nextPenalty = long.MaxValue;
        var recipients=new HashSet<long>();
        foreach(var invoice in _roadInvoices.Values)
        {
            Require(invoice.Id>=1000&&invoice.Id<_nextId&&_actors.ContainsKey(invoice.Payer.Value)&&invoice.CreatedTick>0&&invoice.CreatedTick<=Tick&&
                invoice.CreatedTick%Billing.InvoicePeriod==0&&invoice.DueTick==checked(invoice.CreatedTick+Billing.GraceTicks)&&
                invoice.NextPenaltyTick>=invoice.DueTick+1&&(invoice.NextPenaltyTick-invoice.DueTick-1)%Billing.PenaltyPeriod==0&&
                invoice.PenaltyRemainder is >=0 and <10000&&
                invoice.PenaltyMinor>=invoice.PenaltyPaidMinor&&invoice.PenaltyPaidMinor>=0&&!invoice.Claims.IsDefaultOrEmpty);
            recipients.Clear();
            long principal=0,paid=0;
            string id=invoice.Id.ToString();
            var revenue=_economy.Entries("RoadRevenue:"+id);
            foreach(var claim in invoice.Claims)
            {
                long recipient=claim.Recipient.Value;
                Require(recipients.Add(recipient)&&BillingRecipient(recipient)&&claim.PrincipalMinor>0&&
                    claim.PaidMinor>=0&&claim.PaidMinor<=claim.PrincipalMinor);
                principal=checked(principal+claim.PrincipalMinor);
                paid=checked(paid+claim.PaidMinor);
                long account=recipient==0?_treasury:_actors[recipient].Account;
                Require(SumEntries(revenue,account)==claim.PaidMinor);
            }
            Require(principal==paid||invoice.NextPenaltyTick>Tick);
            if (principal != paid) nextPenalty = Math.Min(nextPenalty, invoice.NextPenaltyTick);
            var created=EventsOfType("BillingInvoiceCreated",invoice.Id);
            int matches=0;
            for(int i=0;i<created.Count;i++)
            {
                var e=created[i];
                if(e.ActorId==invoice.Payer&&e.Tick==invoice.CreatedTick&&e.AmountMinor==principal) matches++;
            }
            Require(matches==1);
            Require(SumEntries(_economy.Entries("RoadPrincipal:"+id))==paid);
            Require(SumEntries(_economy.Entries("RoadPenalty:"+id))==invoice.PenaltyPaidMinor);
            var penalties=EventsOfType("BillingPenaltyAccrued",invoice.Id);
            long accrued=0;
            for(int i=0;i<penalties.Count;i++) accrued=checked(accrued+penalties[i].AmountMinor);
            Require(accrued==invoice.PenaltyMinor);
        }

        _billingProof = new([.._roadInvoices.Values], Tick, _nextId, nextPenalty, issued, charged, _economy.Ledger.Count);

        static long SumEntries(IReadOnlyList<LedgerEntry> rows,long? credit=null)
        {
            long amount=0;
            for(int i=0;i<rows.Count;i++)
            {
                var row=rows[i];
                if(credit==null||credit==row.CreditAccount) amount=checked(amount+row.AmountMinor);
            }
            return amount;
        }
    }
}
