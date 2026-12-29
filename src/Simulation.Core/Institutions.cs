using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace Simulation.Core;

public sealed record PublicOrder(long Id, int Index, Institution Buyer, string Item, long Quantity, long Ceiling,
    long Created, long Deadline, long Allocated, long Held, long Local=0, long Imported=0, long Paid=0,
    long Reimbursed=0, string Status="Open")
{
    [JsonIgnore] public long Remaining => Quantity-Local-Imported;
    [JsonIgnore] public string Hold => $"institution:{Id}";
}
public sealed record Facility(Institution Buyer, long Published=0, long Filled=0, long Partial=0,
    long Expired=0, long Refused=0, long Demand=0, long Local=0, long Imported=0, long Allocated=0,
    long Paid=0, long Reimbursed=0, long Carry=0, int Coverage=100);
public sealed record ProcurementBook(ImmutableArray<long> Carry, ImmutableArray<Facility> Facilities,
    ImmutableArray<PublicOrder> Orders)
{
    internal static ProcurementBook New(ProcurementRules rules) =>
        new([..rules.Basket.Select(_=>0L)],[..Enum.GetValues<Institution>().Select(x=>new Facility(x))],[]);
}

public sealed partial class SimulationEngine
{
    private long InstitutionLimit(PublicNeed need,ProcurementRules rules)
    {
        int percent=rules.LocalPercent;
        if (Living is {SharedMarket:true} m && need.Essential)
            percent=Math.Min(rules.ImportLimit,percent+m.CriticalPremium);
        return Math.Max(1,Portion(_items[need.Item].BasePriceMinor,percent));
    }

    private ProcurementBook PublishInstitutions(ProcurementBook book,ProcurementRules policy)
    {
        long period=(Tick-1)/policy.Period;
        var orders=ImmutableArray.CreateBuilder<PublicOrder>();
        var facilities=book.Facilities;
        var carry=book.Carry.ToBuilder();
        var tx=_economy.Begin(Tick);
        long available=Math.Max(0,_economy.Accounts[_treasury].Available-EconomyRules.Industry!.ReserveMinor);
        long basis=Policy!.ReferencePopulation*10000L;
        // Обслуживание дополнительно масштабируется по завершённым этапам дорог.
        long roadFactor=10000+Math.Min(10000L,EventsOfType("RoadStageCompleted").Count*(long)policy.InfrastructureWeight);
        for (int j=0;j<policy.Basket.Length;j++)
        {
            int i=(int)((period+j)%policy.Basket.Length);
            var n=policy.Basket[i];
            if (period%n.Every!=n.Phase) continue;
            bool technical=n.Buyer==Institution.Utilities;
            long scale=checked(carry[i]+n.Quantity*_population*(technical ? roadFactor : 10000));
            long quantity=scale/basis;
            carry[i]=scale%basis;
            if (quantity==0) continue;
            int share=technical ? policy.TechnicalShare : policy.SocialShare;
            long price=_items[n.Item].BasePriceMinor;
            long ceiling=InstitutionLimit(n,policy);
            long gross=checked(quantity*(n.Essential ? Math.Max(ceiling,Portion(price,policy.ImportLimit)) : ceiling));
            long held=Math.Min(available,checked((gross*(100-share)+99)/100));
            var order=new PublicOrder(_nextId++,i,n.Buyer,n.Item,quantity,ceiling,Tick,Tick+policy.LocalTicks,held,held);
            if (held>0) tx.HoldMoney(_treasury,order.Hold,held);
            available-=held;
            var f=facilities[(int)n.Buyer];
            facilities=facilities.SetItem((int)n.Buyer,f with {Published=f.Published+1,
                Demand=f.Demand+quantity,Allocated=f.Allocated+held});
            orders.Add(order);
            Emit("InstitutionPublished",entity:order.Id,item:order.Item,quantity:quantity,money:held,reason:n.Buyer.ToString());
        }
        tx.Commit();
        return new(carry.ToImmutable(),facilities,orders.ToImmutable());
    }

    private void AdvanceInstitutions()
    {
        if (Policy?.Institutions is not {} rules) return;
        var state=_town!.Facts!;
        var book=state.Procurement!;
        if ((Tick-1)%rules.Period==0) book=PublishInstitutions(book,rules);
        if (book.Orders.Any(o=>o.Status=="Open") && book.Orders[0].Created!=Tick)
        {
            var facilities=book.Facilities;
            var orders=book.Orders.ToBuilder();
            var shelves=SortedShelves().Where(s=>s.Open).ToLookup(s=>s.Item);
            for (int i=0;i<orders.Count;i++)
            {
                var o=orders[i];
                if (o.Status!="Open") continue;
                int index=(int)o.Buyer;
                var f=facilities[index];
                var need=rules.Basket[o.Index];
                int share=o.Buyer==Institution.Utilities ? rules.TechnicalShare : rules.SocialShare;
                long Capacity(long price)=>share==100 ? o.Remaining :
                    Math.Min(o.Remaining,(o.Held*100+f.Carry)/((100-share)*price));
                void Purchase(long amount,long price,Shelf? shelf)
                {
                    if (amount<=0) return;
                    long gross=checked(price*amount);
                    long numerator=checked(gross*share+f.Carry);
                    long grant=numerator/100;
                    long held=o.Held-(gross-grant);
                    var tx=_economy.Begin(Tick);
                    if (o.Held>0) tx.ReleaseMoney(_treasury,o.Hold);
                    if (grant>0) tx.CreditExternal(_treasury,grant,"InstitutionGrant");
                    long? owner=null;
                    if (shelf!=null)
                    {
                        var shop=_buildings[shelf.Shop];
                        owner=shop.Owner;
                        tx.RemoveFreeStock(shop.Input,o.Item,amount);
                        tx.Pay(_treasury,_actors[shop.Owner].Account,gross,"InstitutionPurchase");
                    }
                    else tx.DebitExternal(_treasury,gross,"InstitutionImport");
                    if (held>0) tx.HoldMoney(_treasury,o.Hold,held);
                    tx.Commit();
                    if (shelf!=null) ShelfSale(shelf,amount,gross);
                    else
                    {
                        var port=_imports[o.Item];
                        _imports[o.Item]=port with { Remaining=port.Remaining-amount };
                        _importTotals[o.Item]=checked(ImportQuantity(o.Item)+amount);
                    }
                    // Материалы списываются в исполненную работу, активы — в замену
                    // изношенной доли фонда учреждения без появления продаваемого запаса.
                    _flows[o.Item].FinalUse+=amount;
                    long local=shelf==null ? 0 : amount;
                    o=o with {Held=held,Local=o.Local+local,Imported=o.Imported+amount-local,
                        Paid=o.Paid+gross,Reimbursed=o.Reimbursed+grant};
                    f=f with {Local=f.Local+local,Imported=f.Imported+amount-local,
                        Paid=f.Paid+gross,Reimbursed=f.Reimbursed+grant,Carry=numerator%100};
                    if (grant>0) Emit("InstitutionGrant",entity:o.Id,item:o.Item,quantity:amount,money:grant,reason:o.Buyer.ToString());
                    Emit(shelf==null ? "InstitutionImport" : "InstitutionPurchase",owner,o.Id,o.Item,amount,gross,need.Use.ToString());
                }
                // Только свободный товар в открытой лавке. Готовность сейчас важнее
                // будущей заявки, при равных ценах порядок детерминированно меняется.
                var random=new DeterministicRandom(unchecked(_config.Seed^(ulong)(o.Id*65537+Tick)));
                foreach (var choice in shelves[o.Item].Where(s=>s.Price<=o.Ceiling)
                    .Select(s=>(Shelf:s,Units:ListingFor(s,0).Units,Draw:random.Next()))
                    .Where(x=>x.Units>0).OrderBy(x=>x.Shelf.Price).ThenBy(x=>x.Draw))
                {
                    Purchase(Math.Min(choice.Units,Capacity(choice.Shelf.Price)),choice.Shelf.Price,choice.Shelf);
                    if (o.Remaining==0) break;
                }
                bool poor=Capacity(1)==0 && o.Remaining>0;
                if (o.Remaining>0 && Tick>=o.Deadline)
                {
                    ObserveLocal("municipal",o.Item,o.Remaining,o.Ceiling,
                        share==100 ? o.Ceiling*o.Remaining : (o.Held*100+f.Carry)/(100-share),o.Id);
                    long? price=ConsumerImportPrice(o.Item,Tick);
                    if (need.Essential && price is {} p && p<=Portion(_items[o.Item].BasePriceMinor,rules.ImportLimit) &&
                        _imports.TryGetValue(o.Item,out var stock))
                    {
                        poor=Capacity(p)==0;
                        Purchase(Math.Min(stock.Remaining,Capacity(p)),p,null);
                    }
                }
                if (o.Remaining==0 || Tick>=o.Deadline)
                {
                    if (o.Held>0)
                    {
                        var tx=_economy.Begin(Tick);
                        tx.ReleaseMoney(_treasury,o.Hold);
                        tx.Commit();
                    }
                    string status=o.Remaining==0 ? "Filled" : o.Remaining<o.Quantity ? "Partial" : poor ? "Refused" : "Expired";
                    o=o with {Held=0,Status=status};
                    f=f with {Filled=f.Filled+(status=="Filled"?1:0),Partial=f.Partial+(status=="Partial"?1:0),
                        Refused=f.Refused+(status=="Refused"?1:0),Expired=f.Expired+(status=="Expired"?1:0)};
                    Emit("InstitutionClosed",entity:o.Id,item:o.Item,quantity:o.Remaining,money:o.Paid,reason:status);
                }
                orders[i]=o;
                facilities=facilities.SetItem(index,f);
            }
            if (Tick==orders[0].Deadline || orders.All(o=>o.Status!="Open"))
                foreach (var group in orders.GroupBy(o=>o.Buyer))
                {
                    var f=facilities[(int)group.Key];
                    facilities=facilities.SetItem((int)group.Key,f with
                        {Coverage=(int)(group.Sum(o=>o.Local+o.Imported)*100/group.Sum(o=>o.Quantity))});
                }
            book=book with {Orders=orders.ToImmutable(),Facilities=facilities};
        }
        state.Procurement=book;
    }

    private ImmutableArray<CityOrder> AdvertisedNeeds()
    {
        var result=_consumerOrders;
        if (_town?.Facts is not {} state) return result;
        if (state.Procurement is {} book)
            foreach (var o in book.Orders.Where(o=>o.Status=="Open"))
            {
                var rules=Policy!.Institutions!;
                int share=o.Buyer==Institution.Utilities ? rules.TechnicalShare : rules.SocialShare;
                long units=share==100 ? o.Remaining : Math.Min(o.Remaining,o.Held*100/((100-share)*o.Ceiling));
                if (units>0) result=result.Add(new(o.Item,units,o.Ceiling,true));
            }
        if (Policy is {DurableWait:>0} p && Tick%p.DurablePeriod>=p.DurablePeriod-p.DurableWait)
            for (int j=0;j<p.Durables.Length;j++)
            {
                int i=(int)((Tick/p.DurablePeriod+j)%p.Durables.Length);
                var d=p.Durables[i];
                long price=Portion(_items[d.Item].BasePriceMinor,EconomyRules.CityDemand!.PricePercent);
                price=Math.Min(price,ConsumerImportPrice(d.Item,Tick) ?? long.MaxValue);
                long quantity=(d.Quantity*_population+state.DurableCarry[i])/p.ReferencePopulation;
                if (quantity>0) result=result.Add(new(d.Item,quantity,price,false));
            }
        return result;
    }
}
