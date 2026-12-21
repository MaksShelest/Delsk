using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text.Json;

namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Производные индексы. Полная история остаётся в checkpoint и доступна исследователю.
    private readonly Dictionary<ParticipantId,long> _proposalCounts=[];
    private readonly Dictionary<ParticipantId,HashSet<long>> _activeByParty=[];
    private readonly Dictionary<ParticipantId,Queue<TradeNegotiation>> _recentByParty=[];
    private readonly HashSet<long> _openTalks=[];
    private readonly List<TradeNegotiation> _finished=[];
    private string _archiveDigest="";

    private IEnumerable<TradeNegotiation> ActiveTalks(ParticipantId id) =>
        _activeByParty.TryGetValue(id,out var ids) ? ids.Select(key=>_negotiations[key]) : [];
    private IEnumerable<TradeNegotiation> RecentTalks(ParticipantId id) =>
        _recentByParty.TryGetValue(id,out var recent) ? recent : [];
    private ImmutableArray<TradeNegotiation> ObserveNegotiations(ParticipantId actor) => LiveMarket ?
        [..ActiveTalks(actor).Concat(RecentTalks(actor)).OrderBy(n=>n.Id)] :
        [.._negotiations.Values.Where(n=>n.Current.Terms.Buyer==actor || n.Current.Terms.Seller==actor).OrderBy(n=>n.Id)];

    private void AddTalk(TradeNegotiation n)
    {
        _negotiations.Add(n.Id,n);
        var author=n.Revisions[0].ProposedBy;
        _proposalCounts[author]=_proposalCounts.GetValueOrDefault(author)+1;
        if (n.Status!=NegotiationStatus.Proposed) { if (LiveMarket) _finished.Add(n); return; }
        _openTalks.Add(n.Id);
        foreach (var party in new[]{n.Current.Terms.Buyer,n.Current.Terms.Seller})
        {
            if (!_activeByParty.TryGetValue(party,out var ids)) _activeByParty.Add(party,ids=[]);
            ids.Add(n.Id);
        }
    }

    private void CloseTalk(TradeNegotiation n,CommandEnvelope? c=null)
    {
        _negotiations[n.Id]=n;
        _openTalks.Remove(n.Id);
        _activeByParty[n.Current.Terms.Buyer].Remove(n.Id);
        _activeByParty[n.Current.Terms.Seller].Remove(n.Id);
        if (LiveMarket) _finished.Add(n);
        EmitNegotiation(n,c);
    }

    // Неизменные записи сворачиваем один раз в каноническом порядке закрытия.
    // При загрузке повторяем из самих записей, без доверия сохранённому индексу.
    private void ArchiveTalks()
    {
        if (_finished.Count==0) return;
        foreach (var n in _finished.OrderBy(n=>n.ClosedTick).ThenBy(n=>n.Id))
        {
            _archiveDigest=Convert.ToHexStringLower(SHA256.HashData(
                JsonSerializer.SerializeToUtf8Bytes(new {Previous=_archiveDigest,Talk=n},SimulationJson.Options)));
            foreach (var party in new[]{n.Current.Terms.Buyer,n.Current.Terms.Seller})
            {
                if (!_recentByParty.TryGetValue(party,out var q)) _recentByParty.Add(party,q=new());
                q.Enqueue(n);
                if (q.Count>CommerceV1.Recent) q.Dequeue();
            }
        }
        _finished.Clear();
    }

    private object NegotiationState() => LiveMarket
        ? new { Archive=_archiveDigest, Active=_openTalks.Order().Select(id=>_negotiations[id]).ToArray() }
        : InspectNegotiations();
}
