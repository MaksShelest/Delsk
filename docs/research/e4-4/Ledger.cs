namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Только ссылки на опубликованные строки. Порядок совпадает с ToLookup.
    private sealed class PostingIndex
    {
        private readonly Dictionary<long,List<LedgerEntry>> groups=[];
        public IEnumerable<LedgerEntry> this[long id] => groups.TryGetValue(id,out var rows)?rows:[];
        public void Add(long id,LedgerEntry row)
        {
            if(!groups.TryGetValue(id,out var rows))groups.Add(id,rows=[]);
            rows.Add(row);
        }
    }
    private PostingIndex _debits44=new(), _credits44=new();
    private int _posted44;
    private void Reset44()
    {
        _debits44=new(); _credits44=new(); _posted44=0;
    }
    private void Refresh44()
    {
        var rows=_economy.Ledger;
        while(_posted44<rows.Count)
        {
            var row=rows[_posted44];
            _debits44.Add(row.DebitAccount,row);
            _credits44.Add(row.CreditAccount,row);
            _posted44++;
        }
    }
}
