using Simulation.Core;

namespace Agents.Algorithmic;

internal enum OperationKind { Move, Harvest, Collect, Load, Deliver, Produce, Haul, Sell, Settlement, Wait, Purchase, Freight }
internal enum Slot { Owner, Truck, Workshop }
internal enum Horizon { Operational, Production, Tactical, Investment }
internal readonly record struct Occupation(Slot Kind,long Id);
internal readonly record struct Goods(long Store,string Item,long Quantity,long Volume,bool ReservedSpace=false);
internal readonly record struct Payment(long At,long Revenue=0,long Expense=0,long Investment=0);
internal sealed record Operation(OperationKind Kind,long Start,long End,Occupation[] Uses,Goods[] Inputs,
    Goods[] Outputs,Payment[] Money,long? Deadline=null,string Confirmation="",string CancelIf="",
    bool Uncertain=false,long Order=0,long Offered=0);
internal readonly record struct Position(long Store,string Item,long Free,long UnitVolume,long Room,long ReservedSpace=0);
internal readonly record struct Balance(long Sales,long Spending,long Capital,long Available,long Minimum,long Pending)
{
    internal long Flow=>Sales-Spending;
    internal long Net=>Flow-Capital;
}

// Состояние относится к одному варианту. Дельты запасов применяются только на границах событий.
// Списания одной границы предшествуют её денежным поступлениям.
internal sealed class ResourceCalendar(long available,long reserve,long horizon,Position[] start)
{
    internal const int Limit=32;
    private readonly List<Operation> operations=[];
    private readonly Dictionary<(long,string),long> goods=[];
    private readonly Dictionary<long,long> room=[];
    private readonly Dictionary<long,long> reserved=[];
    internal string? Error { get; private set; }
    internal long Stock(long id,string item)=>goods.GetValueOrDefault((id,item));
    internal Balance Balance { get; private set; }
    private bool Fail(string reason) { Error=reason; return false; }

    internal bool Add(Operation op)
    {
        if (Error!=null) return false;
        if (operations.Count>=Limit) return Fail("Budget");
        if (!Enum.IsDefined(op.Kind)) return Fail("Unsupported");
        if (op.Start<0 || op.End<op.Start || op.End>horizon || op.Money.Any(x=>x.At<op.Start || x.At>op.End ||
            x.Expense<0 || x.Investment<0 || x.Revenue<0)) return Fail("Horizon");
        if (op.Deadline<op.End) return Fail("Expired");
        foreach (var existing in operations)
            if (existing.Start<op.End && op.Start<existing.End)
                foreach (var use in op.Uses)
                    if (existing.Uses.Contains(use)) return Fail("Busy"+use.Kind);
        if (op.Order!=0 && operations.Where(x=>x.Order==op.Order).Sum(x=>x.Inputs.Sum(g=>g.Quantity))+
            op.Inputs.Sum(x=>x.Quantity)>op.Offered) return Fail("Demand");
        operations.Add(op);
        return true;
    }

    private bool Apply(Goods g,bool receive)
    {
        if (g.Quantity<=0 || g.Volume<=0 || !room.ContainsKey(g.Store) ||
            start.Any(s=>s.Item==g.Item && s.UnitVolume!=g.Volume)) return Fail("UnknownStock");
        var key=(g.Store,g.Item);
        long volume=g.Volume*g.Quantity;
        if (receive)
        {
            goods[key]=Stock(g.Store,g.Item)+g.Quantity;
            if (g.ReservedSpace)
            {
                reserved[g.Store]-=volume;
                return reserved[g.Store]>=0 || Fail("UnconfirmedHold");
            }
            room[g.Store]-=volume;
            return room[g.Store]>=0 || Fail("Capacity");
        }
        if (Stock(g.Store,g.Item)<g.Quantity) return Fail("MissingInput");
        goods[key]-=g.Quantity;
        room[g.Store]+=volume;
        return true;
    }

    internal bool Evaluate()
    {
        if (Error!=null) return false;
        goods.Clear();
        foreach (var s in start)
        {
            goods[(s.Store,s.Item)]=s.Free;
            room[s.Store]=s.Room;
            reserved[s.Store]=s.ReservedSpace;
        }
        if (available<reserve) return Fail("Reserve");
        long cash=available, minimum=cash, sales=0, expenses=0, investments=0, pending=0;
        var times=new SortedSet<long>();
        foreach (var op in operations)
        {
            times.Add(op.Start);
            times.Add(op.End);
            foreach (var p in op.Money) times.Add(p.At);
        }
        foreach (long at in times)
        {
            long inflow=0;
            foreach (var op in operations)
            {
                if (op.End==at && op.Start!=at && op.Kind==OperationKind.Settlement) pending-=op.Offered;
                if (op.End==at && op.Start!=at)
                    foreach (var g in op.Outputs) if (!Apply(g,true)) return false;
                foreach (var p in op.Money)
                {
                    if (p.At!=at) continue;
                    cash-=p.Expense+p.Investment;
                    expenses+=p.Expense;
                    investments+=p.Investment;
                    inflow+=p.Revenue;
                }
            }
            foreach (var op in operations)
            {
                if (op.Start!=at) continue;
                foreach (var g in op.Inputs) if (!Apply(g,false)) return false;
                if (op.Kind==OperationKind.Produce && op.End>at)
                    foreach (var g in op.Outputs)
                    {
                        if (!g.ReservedSpace) continue;
                        if (op.Inputs.Length==0) continue; // начатая партия уже держит выход в Core
                        long volume=g.Volume*g.Quantity;
                        if ((room[g.Store]-=volume)<0) return Fail("Capacity");
                        reserved[g.Store]+=volume;
                    }
                if (op.Start==op.End)
                    foreach (var g in op.Outputs) if (!Apply(g,true)) return false;
                if (op.Kind==OperationKind.Sell) pending+=op.Inputs.Sum(x=>x.Quantity);
                if (op.Kind==OperationKind.Settlement && op.End==at) pending-=op.Offered;
            }
            if (pending<0) return Fail("UnconfirmedSale");
            minimum=Math.Min(minimum,cash);
            if (cash<reserve) return Fail("Reserve");
            cash+=inflow;
            sales+=inflow;
        }
        Balance=new(sales,expenses,investments,cash,minimum,pending);
        return true;
    }
}
