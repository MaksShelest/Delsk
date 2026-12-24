using Simulation.Core;

// Независимый пересчёт из начальных условий и проводок. Не опирается на счётчики окон.
internal static class CityLedgerReview
{
    internal static object Review(ScenarioDefinition scenario, SimulationEngine engine, WorldView world, LedgerRecord[] journal)
    {
        var balances = world.Accounts.ToDictionary(a=>a.Id, _=>0L);
        var wages = world.Accounts.Single(a=>a.Kind=="WagesSink").Id;
        var treasury = world.Accounts.Single(a=>a.Kind=="Treasury").Id;
        var owners = world.Participants.ToDictionary(p=>p.Id,p=>p.AccountId);
        foreach (var p in scenario.Participants) balances[owners[new(p.Id)]] = p.CashMinor;
        balances[treasury] = scenario.StartingTreasuryMinor;
        long externalIn = 0, externalOut = 0, earned = 0, residents = 0, city = 0;
        var purchases = new List<LedgerRecord>();
        var reasons = new SortedDictionary<string,long>(StringComparer.Ordinal);
        LedgerRecord? firstWage = null;
        checked
        {
            foreach (var l in journal)
            {
                if (l.AmountMinor<=0 || l.DebitAccount==l.CreditAccount) throw new InvalidDataException("Invalid posting");
                if (l.DebitAccount.Value == 0) externalIn += l.AmountMinor;
                else if ((balances[l.DebitAccount] -= l.AmountMinor) < 0) throw new InvalidDataException("Negative balance");
                if (l.CreditAccount.Value == 0) externalOut += l.AmountMinor;
                else balances[l.CreditAccount] += l.AmountMinor;
                if (l.CreditAccount == wages) { earned += l.AmountMinor; firstWage ??= l; }
                if (l.Reason is "ResidentPurchase" or "DurablePurchase" or "MunicipalFood" or "InstitutionPurchase")
                {
                    bool food = l.Reason is "MunicipalFood" or "InstitutionPurchase";
                    if (l.DebitAccount != (food ? treasury : wages)) throw new InvalidDataException("Invalid buyer");
                    if (food) city += l.AmountMinor;
                    else residents += l.AmountMinor;
                    purchases.Add(l);
                }
                string k = l.Reason.Split(':')[0];
                reasons[k] = reasons.GetValueOrDefault(k) + l.AmountMinor;
            }
        }
        var imports = engine.EventsSince(0).Where(e => e.Type is "ConsumerImport" or "DurableImport").ToArray();
        if (!imports.Select(e => (e.Tick,e.AmountMinor)).SequenceEqual(journal.Where(l => l.Reason is "ConsumerImport" or "DurableImport" &&
                l.DebitAccount == wages && l.CreditAccount.Value == 0).Select(l => (l.Tick,l.AmountMinor))))
            throw new InvalidDataException("Consumer import mismatch");
        residents += imports.Sum(e => e.AmountMinor);
        var events = engine.EventsSince(0).Where(e=>e.Type is "MunicipalFood" or "DurablePurchase" or "ResidentPurchase" or "InstitutionPurchase").ToArray();
        var finalUse=events.Concat(engine.EventsSince(0).Where(e=>e.Type=="InstitutionImport")).ToArray();
        if (events.Length != purchases.Count || world.Accounts.Any(a=>a.BalanceMinor!=balances[a.Id] ||
            a.AvailableMinor<0 || a.ReservedMinor<0) || world.ExternalMoneyInMinor!=externalIn ||
            world.ExternalMoneyOutMinor!=externalOut || balances[wages]!=earned-residents-reasons.GetValueOrDefault("ResidentIncomeTax") ||
            world.Flows.Any(f=>f.FinalUse != finalUse.Where(e=>e.ItemId==f.ItemId).Sum(e=>e.Quantity)))
            throw new InvalidDataException("Settlement mismatch");
        for (int i=0;i<events.Length;i++)
        {
            var e=events[i]; var l=purchases[i];
            if (e.ActorId is not {} id || owners[id]!=l.CreditAccount || e.Tick!=l.Tick ||
                e.AmountMinor!=l.AmountMinor || e.Quantity<=0 || e.Type!=l.Reason)
                throw new InvalidDataException("Inconsistent seller receipt");
        }
        return new { journal.Length, accounts=balances.Count, earned, residents, city, externalIn, externalOut,
            reasons, firstWage, paidEvents=events.Length, examples=events.GroupBy(e=>e.Type).SelectMany(g=>g.Take(3)) };
    }
}
