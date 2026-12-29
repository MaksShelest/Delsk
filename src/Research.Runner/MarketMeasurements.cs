using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;

// Окно от первого доступного измерения. Публичный остаток полки и частный запас цеха — разные показатели.
// Замеры после команд принадлежат только отчёту и никогда не передаются контроллерам.
internal sealed class MarketMeasurements : IDisposable
{
    private readonly GameSession _session;
    private readonly long _start;
    private long _sequence;
    private const int Interval=50, Limit=8192;
    private long _omitted;
    private readonly Dictionary<(long Actor,string Goal,string Item,string Stage),long> _counts=[];

    private readonly Dictionary<(long,string,string),OpportunitySample> _examples=[];
    private void Opportunity(OpportunitySample e)
    {
        Count(e.Participant,"Decision."+e.CandidateAction,e.Item,e.RejectionReason);
        lock (_examples)
        {
            var key=(e.Participant,e.CandidateAction,e.RejectionReason);
            if (_examples.Count<512 || _examples.ContainsKey(key)) _examples[key]=e;
        }
    }

    internal sealed record Counter(long Actor,string Goal,string Item,string Stage,long Count);
    internal sealed record Snapshot(long FromExclusive,long Omitted,Counter[] Counts,OpportunitySample[] Opportunities);

    internal Snapshot Capture()=>new(_start,_omitted,[.._counts.Select(x=>new Counter(x.Key.Actor,
        x.Key.Goal,x.Key.Item,x.Key.Stage,x.Value))],[.._examples.Values]);

    internal MarketMeasurements(GameSession session,Snapshot? saved=null)
    {
        _session=session;
        _start=saved?.FromExclusive??session.Engine.Tick;
        if (saved!=null)
        {
            if (_start<0 || _start>session.Engine.Tick || saved.Omitted<0 ||
                saved.Counts is not {Length:<=Limit} || saved.Opportunities is not {Length:<=512})
                throw new InvalidDataException("RecoveryMarketMismatch");
            _omitted=saved.Omitted;
            foreach (var c in saved.Counts)
                if (c is null || c.Count<=0 || c.Goal==null || c.Item==null || c.Stage==null ||
                    !_counts.TryAdd((c.Actor,c.Goal,c.Item,c.Stage),c.Count))
                    throw new InvalidDataException("RecoveryMarketCounter");
            foreach (var e in saved.Opportunities)
                if (e.Tick<_start || e.Tick>session.Engine.Tick || e.CandidateAction==null || e.RejectionReason==null ||
                    !_examples.TryAdd((e.Participant,e.CandidateAction,e.RejectionReason),e))
                    throw new InvalidDataException("RecoveryMarketExample");
        }
        _sequence=session.Engine.HistoryCounts.Events;
        session.VisitControllers(c=>{ if (c is EntrepreneurController v)
        {
            v.MarketObserver=v.Memory.Audit=Count;
            v.Memory.OpportunityObserver=Opportunity;
        } });
    }

    private void Count(long actor,string goal,string item,string stage)
    {
        lock (_counts)
        {
            var key=(actor,goal,item,stage);
            if (_counts.Count>=Limit && !_counts.ContainsKey(key)) { _omitted++; return; }
            _counts[key]=_counts.GetValueOrDefault(key)+1;
        }
    }

    internal SimulationEvent[] Sample(WorldView state)
    {
        var engine=_session.Engine;
        var events=engine.EventsSince(_sequence);
        if (events.Length>0) _sequence=events[^1].Sequence;
        foreach (var e in events)
        {
            if (e.Type!="ImportPurchased" || e.ActorId is not {} buyer) continue;
            bool stock=state.Enterprises.Any(p=>p.OwnerId!=buyer &&
                state.Inventories.Any(i=>i.Id==p.OutputId && i.Stock.Any(s=>s.ItemId==e.ItemId && s.Quantity>s.Reserved)));
            Count(buyer.Value,"ImportPaid",e.ItemId,stock?"OtherOutput":"NoOtherOutput");
            var view=engine.RetailOf(buyer);
            Count(buyer.Value,"AtImport",e.ItemId,view?.Offers.Any(x=>x.Seller!=buyer.Value &&
                x.Shelf.Item==e.ItemId && x.CanOrder>0)==true?"Orderable":"Unavailable");
        }
        if (state.Tick%Interval==0 && state.Participants.Length>0 && engine.RetailOf(state.Participants[0].Id) is {} market)
        {
            foreach (var l in market.Offers.Where(l=>l.Shelf.Open))
                Count(l.Seller,"ShelfSample",l.Shelf.Item,l.Units>0?"Stock":"Empty");
            foreach (var n in market.Demand)
                Count(n.Buyer,"NeedSample",n.Item,n.Funded>0?"Funded":"Unfunded");
            if (!market.Residents.IsDefault)
                foreach (var r in market.Residents.Where(r=>r.Quantity>0))
                    Count(0,"CitySample",r.ItemId,"Positive");
        }
        return events;
    }

    private object[] Traders()
    {
        List<object> rows=[];
        _session.VisitControllers(c=>
        {
            if (c is EntrepreneurController v && v.Memory.Market is {} m)
                rows.Add(new {Actor=v.Actor.Value,m.Style,m.Stats,m.History,m.Active,m.Companion,v.Memory.Production,Operations=v.Memory.Enterprise,Adaptive=v.Memory.Trade?.Stats,Examples=v.Memory.Trade?.Examples});
        });
        return [..rows];
    }

    internal object Report() => new
    {
        Opportunities=_examples.Values.OrderBy(x=>x.Tick).ThenBy(x=>x.Participant)
            .ThenBy(x=>x.CandidateAction,StringComparer.Ordinal).ThenBy(x=>x.RejectionReason,StringComparer.Ordinal).ToArray(),
        Traders=Traders(),FromExclusive=_start,Interval,Omitted=_omitted,
        Counts=_counts.OrderBy(x=>x.Key.Actor).ThenBy(x=>x.Key.Goal,StringComparer.Ordinal)
            .ThenBy(x=>x.Key.Item,StringComparer.Ordinal).ThenBy(x=>x.Key.Stage,StringComparer.Ordinal)
            .Select(x=>new{x.Key.Actor,x.Key.Goal,x.Key.Item,x.Key.Stage,Count=x.Value}).ToArray()
    };

    public void Dispose() => _session.VisitControllers(c=>{ if (c is EntrepreneurController v)
    {
        v.MarketObserver=v.Memory.Audit=null;
        v.Memory.OpportunityObserver=null;
    } });
}
