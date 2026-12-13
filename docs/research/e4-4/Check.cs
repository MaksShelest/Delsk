using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using System.Security.Cryptography;
using System.Reflection;
using System.Text.Json;

static byte[] Bytes<T>(T value)=>JsonSerializer.SerializeToUtf8Bytes(value,SimulationJson.Options);
static string Digest<T>(T value)=>Convert.ToHexStringLower(SHA256.HashData(Bytes(value)));
static void Require(bool ok,string detail) { if(!ok)throw new Exception(detail); }
static GameSession Active(GameSession s)
{
    s.RestoreControllers(AlgorithmicController.Restore);
    s.SetPaused(false);
    return s;
}
static object Snapshot(GameSession s)
{
    var e=s.Engine;
    return new {
        e.Tick,state=e.ComputeStateHash(),controllers=s.ComputeControllerStateHash(),
        events=Digest(e.EventsSince(0)),ledger=Digest(e.Ledger()),commands=Digest(s.CommandTape),
        results=Digest(s.CommandTape.Select(r=>e.Result(r.Command.CommandId)).ToArray()),
        samples=Digest(s.Samples)
    };
}
static object Corrupt(SimulationEngine engine)
{
    var world=JsonSerializer.Deserialize<WorldCheckpoint>(engine.CreateCheckpointJson(),SimulationJson.Options)!;
    var failures=new Dictionary<string,string>();
    // Адресный вызов до сверки хеша, поверх восстановленных первичных данных.
    void Reject(string key,WorldCheckpoint damaged,string method)
    {
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var copy=new SimulationEngine(world.Config);
        typeof(SimulationEngine).GetMethod("RestoreWorld",flags)!.Invoke(copy,[damaged]);
        try { typeof(SimulationEngine).GetMethod(method,flags)!.Invoke(copy,null); }
        catch(TargetInvocationException ex) when(ex.InnerException is InvalidOperationException or OverflowException)
        { failures[key]=ex.InnerException.Message;return; }
        throw new Exception(key);
    }
    var trip=world.Logistics.FirstOrDefault(l=>l.View.VehicleId!=0&&l.View.Trip!=null)?.View.Trip;
    if(trip!=null)
    {
        var row=world.Events.Single(e=>e.EntityId==trip.Id&&e.Type=="LogisticsTripPrepared");
        const string method="ValidateLogisticsInvariants";
        Reject("duplicate",world with{Events=[..world.Events,row]},method);
        Reject("missing",world with{Events=world.Events.Where(e=>e!=row).ToArray()},method);
        Reject("overflow",world with{Events=[..world.Events,row with{Type="FreightBudgetExtended",AmountMinor=long.MaxValue}]},method);
        Reject("wrongQuantity",world with{Events=[..world.Events,row with{Type="FreightUnitsReceived",Quantity=1}]},method);
    }
    if(world.DeliveryContracts.Length>0)
    {
        var row=world.Ledger.First(l=>l.Reason=="DeliveryFunding");
        const string method="ValidateDeliveryInvariants";
        Reject("extraFunding",world with{Ledger=[..world.Ledger,row]},method);
        Reject("wrongReason",world with{Ledger=world.Ledger.Select(l=>l==row?l with{Reason="Invalid"}:l).ToArray()},method);
        const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
        var copy=SimulationEngine.FromCheckpointJson(engine.CreateCheckpointJson());
        var store=(EconomyStore)typeof(SimulationEngine).GetField("_economy",flags)!.GetValue(copy)!;
        var validate=typeof(SimulationEngine).GetMethod(method,flags)!.CreateDelegate<Action>(copy);
        var account=world.DeliveryContracts[0].EscrowAccount.Value;
        int count=store.Ledger.Count;
        var rejected=store.Begin(copy.Tick);
        rejected.CreditExternal(account,1,"Invalid");
        try { rejected.DebitExternal(account,long.MaxValue,"Invalid"); throw new Exception("expected rejection"); }
        catch(RuleViolation){ Require(store.Ledger.Count==count,"uncommitted posting"); }
        validate();
        var tx=store.Begin(copy.Tick);
        tx.CreditExternal(account,1,"Invalid");tx.DebitExternal(account,1,"Invalid");
        validate();
        tx.Commit();
        Require(store.Ledger.Count==count+2,"publication");
        try { validate(); throw new Exception("missed committed postings"); }
        catch(InvalidOperationException ex) when(ex.Message=="Delivery ledger mismatch")
        { failures["afterCommit"]=ex.Message; }
    }
    return failures;
}
static object KitCases(SimulationEngine engine)
{
    const BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
    var e=SimulationEngine.FromCheckpointJson(engine.CreateCheckpointJson());
    var journal=(List<SimulationEvent>)typeof(SimulationEngine).GetField("_events",flags)!.GetValue(e)!;
    var cost=typeof(SimulationEngine).GetMethod("VehicleKitInvestment",flags)!.CreateDelegate<Func<long,long>>(e);
    const long id=long.MaxValue-5;
    var item=e.Configuration().Items.First(x=>x.BasePriceMinor>0);
    void Append(string type,long entity,string command,long price=0,long quantity=0)
        =>journal.Add(new(journal.Count+1,e.Tick,3,type,EntityId:entity,CommandId:command,
                           ItemId:item.Id,Quantity:quantity,AmountMinor:price));
    Require(cost(id)==0,"empty kit");
    Append("ConstructionMaterialConsumed",id+1,"same",quantity:2);
    Append("ConstructionMaterialConsumed",id,"foreign",quantity:7);
    Append("VehicleKitStarted",id+1,"foreign",19);
    Require(cost(id)==0,"foreign kit");
    Append("VehicleKitStarted",id,"same",17);
    Append("VehicleKitStarted",id,"same",13);
    long both=cost(id);
    Require(both==30+2*item.BasePriceMinor,"join by command, not material entity");
    Append("VehicleKitStarted",id,"last",long.MaxValue);
    try { cost(id); }
    catch(OverflowException){ return new{both,overflow=true}; }
    throw new Exception("missing overflow");
}
var input=args[0];
var s=Active(CheckpointStore.Load(input).Session);
var other=Active(CheckpointStore.Load(args[1]).Session);
var isolation=Digest(Snapshot(other));
var actors=new List<(ParticipantId Actor,bool UsesEconomicPlanning)>();
s.VisitControllers(c=>actors.Add((c.Actor,c.UsesEconomicPlanning)));
Require(actors.Count==3,"roster");
var hashes=actors.Select(_=>IncrementalHash.CreateHash(HashAlgorithmName.SHA256)).ToArray();
var retained=s.Engine.ObserveControllers(actors);
var first=Digest(retained);
var broken=Corrupt(s.Engine);
var kits=KitCases(s.Engine);
int n=int.Parse(args[2]);
for(int i=0;i<n;i++)
{
    if(i==n/2)s=Active(CheckpointStore.Decode(CheckpointStore.Encode(s)));
    var batch=s.Engine.ObserveControllers(actors);
    for(int j=0;j<batch.Length;j++)
    {
        hashes[j].AppendData(Bytes(batch[j]));
        if(i%10==0)
            Require(Digest(batch[j])==Digest(s.Engine.ObserveController(actors[j].Actor,actors[j].UsesEconomicPlanning)),"allowlist");
    }
    if(i%10==0)other.Engine.ObserveControllers(actors);
    Require(!s.Engine.WaitingForBallots,"choose window without ballots");
    s.Step();
}
Require(first==Digest(retained)&&isolation==Digest(Snapshot(other)),"snapshot/isolation");
var replay=CheckpointStore.Load(input).Session;
replay.PrepareInspectionPlayback(s.CommandTape,s.Engine.ResearchModifications.ToArray(),s.Engine.Tick);
replay.AdvanceTo(s.Engine.Tick);
Require(replay.Engine.ComputeStateHash()==s.Engine.ComputeStateHash()&&replay.Samples.SequenceEqual(s.Samples),"replay");
File.WriteAllText(args[3],JsonSerializer.Serialize(new{n,broken,kits,first,final=Snapshot(s),replay=replay.Engine.ComputeStateHash(),
    observations=hashes.Select(h=>Convert.ToHexStringLower(h.GetHashAndReset())).ToArray()}));
