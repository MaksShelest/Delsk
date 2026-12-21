using System.Text.Json;
using System.Globalization;
using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;

if (args is ["rank",var sample]) { GeneratorAudit.Rank(sample); return; }
if (args is ["lines",var lines]) { GeneratorAudit.Lines(lines); return; }
if (args is ["audit",var snapshot]) { GeneratorAudit.Check(snapshot); return; }
bool recovery=args.Length==5 && args[4]=="--recovery";
Options.Recovery=recovery;
if (args.Length is not (4 or 5)) throw new ArgumentException("Profile, seed, length (1000/3000), new folder");
ulong seed=ulong.Parse(args[1],CultureInfo.InvariantCulture);
int length=int.Parse(args[2],CultureInfo.InvariantCulture);
if ((recovery ? length!=500 : length is not (1000 or 3000)) || Directory.Exists(args[3])) throw new ArgumentException("Length or destination");
string dir=Directory.CreateDirectory(args[3]).FullName;
void Save(string file,object x) => File.WriteAllText(Path.Combine(dir,file+".json"),JsonSerializer.Serialize(x,SimulationJson.Options));
var eco=EconomyProfile.Read(File.ReadAllText(args[0]));
var full=VNextBalanceReader.Load("config/vnext/balance.b1.json");
if (full.Sha256!=eco.VNext?.FullBalanceSha256) throw new InvalidDataException("Profile");
var map=RunArtifacts.LoadScenario("scenarios/vnext/long-tract-v3.json",eco);
var ordinary=OrdinaryNewGame.Resolve(map,eco,new(6,Seed:seed),vnextBalance:full.Balance);
var city=ordinary.Scenario;
var config=JsonSerializer.Deserialize<AutonomousConfiguration>(File.ReadAllText("scenarios/baseline-controllers.json"),
    SimulationJson.Options)! with { Generations=Enumerable.Range(1,7).ToDictionary(i=>(long)i,_=>recovery?"V2E6311":"V2") };
Save("controllers",config);
var policy=new ResearchElectionPolicy(true,"self",true);
var voter=policy.Voter(city);
var s=new GameSession(new SimulationEngine(city));
AutonomousRun.Configure(s,city,Path.Combine(dir,"controllers.json"),economics:eco,ordinary:ordinary,algorithmicHuman:true);
s.UseCompactControllerHistory();
var initial=Digest(s);
long cost=0;
void Advance(GameSession session)
{
    long tick=session.Engine.Tick;
    cost++;
    session.Step();
    if (session.Engine.Tick!=tick+1 || !policy.ResolveBoundary(session,voter,4001,false))
        throw new InvalidDataException("Interrupted");
}
static State Digest(GameSession session) => new(session.Engine.ComputeStateHash(),session.ComputeControllerStateHash());
static GameSession Restore(string data)
{
    var session=CheckpointStore.Decode(data);
    session.RestoreControllers(AlgorithmPolicies.Restore);
    session.UseCompactControllerHistory();
    return session;
}
try
{
    Prediction? found=null;
    Options.Record=x=>{ found=x; Save("prediction",x); };
    if (!recovery && args.Length==5)
    {
        var original=JsonSerializer.Deserialize<Prediction>(File.ReadAllText(args[4]),SimulationJson.Options)!;
        s.AggregateOnly=_=>{};
        while (found==null && s.Engine.Tick<=original.Tick) Advance(s);
        if (found==null || original with {Comparison=found.Comparison,Planner=found.Planner}!=found)
            throw new InvalidDataException("Reassessment on different inputs");
        Save("checked",new {seed,found.Tick,found.Observation});
        return;
    }
    string checkpoint="";
    while (found==null && s.Engine.Tick<(recovery?900:1000))
    {
        if (s.Engine.Tick%100==0) checkpoint=CheckpointStore.Encode(s);
        Advance(s);
    }
    if (found==null) { Save("result",new {seed,initial,missing=true,cost}); return; }
    var prediction=found;
    var uninterrupted=Digest(s);
    s=Restore(checkpoint);
    while (s.Engine.Tick<prediction.Tick) Advance(s);
    var common=Digest(s);
    checkpoint=CheckpointStore.Encode(s);
    var pid=new ParticipantId(prediction.Actor);
    var industry=city.StartingSpecializationRoster!.Single(x=>x.ActorId==pid.Value).IndustryId;
    var products=city.Recipes.Select(x=>x.OutputItem).ToHashSet();
    object Run(bool supply)
    {
        var run=Restore(checkpoint);
        if (Digest(run)!=common) throw new InvalidDataException("Prefix changed");
        Options.SupplyFirst=supply;
        Options.Record=x=>{ if (x!=prediction) throw new InvalidDataException("Pair changed"); };
        var engine=run.Engine;
        var start=engine.Inspect();
        var counts=engine.HistoryCounts;
        var account=start.Participants.Single(x=>x.Id==pid).AccountId;
        var others=start.Participants.Where(x=>x.Id!=pid).Select(x=>x.AccountId).ToHashSet();
        long OtherCash(WorldView w)=>w.Accounts.Where(a=>others.Contains(a.Id)).Sum(a=>a.BalanceMinor);
        long OtherCapital()=>start.Participants.Where(x=>x.Id!=pid).Sum(x=>engine.CapitalOf(x.Id).TotalMinor);
        var capital=engine.CapitalOf(pid);
        long peers=OtherCapital();
        long min=start.Accounts.Single(x=>x.Id==account).AvailableMinor, idle=0,travel=0, missing=0,lines=0;
        run.AggregateOnly=w=>
        {
            min=Math.Min(min,w.Accounts.Single(x=>x.Id==account).AvailableMinor);
            if (w.Participants.Single(x=>x.Id==pid).Destination!=null) travel++;
            foreach (var e in w.Enterprises.Where(e=>e.OwnerId==pid))
                foreach (var l in e.Workshops)
                {
                    lines++;
                    if (l.ReasonCode!="Working") idle++;
                    if (l.ReasonCode is "NoInputs" or "InputsElsewhere") missing++;
                }
        };
        Advance(run);
        if (Options.Record!=null) throw new InvalidDataException("No intervention");
        var first=Digest(run);
        if (!supply && first!=uninterrupted) throw new InvalidDataException("Control mismatch");
        var windows=new List<object>();
        foreach (long at in new long[]{300,1000,length,prediction.Comparison.Horizon}.Where(x=>x<=length).Distinct().Order())
        {
            while (engine.Tick<prediction.Tick+at) Advance(run);
            var view=engine.Inspect();
            var cap=engine.CapitalOf(pid);
            var events=engine.EventsSince(counts.Events);
            var sales=events.Where(e=>e.AmountMinor>0 && products.Contains(e.ItemId) &&
                e.Type is "ShopRevenue" or "ResidentPurchase" or "MunicipalFood" or "CapitalSaleSettled" or
                    "ProvincialOutputPurchased" or "DeliveryReceived" or "PurchaseCollected")
                .Where(e=>e.Type=="PurchaseCollected"?view.MarketAllocations.Single(x=>x.Id==e.EntityId).Seller==pid:e.ActorId==pid).ToArray();
            var posts=engine.LedgerSince(counts.Postings);
            long Net(AccountId a)=>posts.Where(p=>p.DebitAccount==a && Investment(p.Reason.Split(':')[0])).Sum(p=>p.AmountMinor)
                -posts.Where(p=>p.CreditAccount==a && p.Reason.Split(':')[0] is "ProvincialOperatingReserve" or
                    "ProvincialParcelGrant" or "ProvincialConstructionGrant").Sum(p=>p.AmountMinor);
            long cash=cap.MoneyMinor-capital.MoneyMinor;
            var settlements=view.Settlements.Where(x=>x.Tick>start.Tick && x.Seller==pid).ToArray();
            var own=events.Where(e=>e.ActorId==pid).ToArray();
            long? First(string kind)=>own.FirstOrDefault(e=>e.Type==kind &&
                e.ItemId==prediction.Comparison.Item)?.Tick-start.Tick;
            var firstRequest=First("CapitalSaleRequested");
            var product=sales.Where(x=>x.ItemId==prediction.Comparison.Item).ToArray();
            var arrival=own.LastOrDefault(x=>x.Type=="MovementArrived" && x.Tick-start.Tick<firstRequest);
            var arrivalTick=arrival?.Tick-start.Tick;
            windows.Add(new {at,firstRequest,arrivalTick,batch=First("ProductionCompleted"),
                lastPaid=product.LastOrDefault()?.Tick-start.Tick,
                nextWave=events.FirstOrDefault(x=>x.Type=="CapitalDemandPublished")?.Tick-start.Tick,
                firstAllocation=settlements.FirstOrDefault(x=>x.ItemId==prediction.Comparison.Item)?.Tick-start.Tick,
                firstQuantity=product.FirstOrDefault()?.Quantity,cash,ocf=cash+Net(account),capital=cap.TotalMinor-capital.TotalMinor,
                stock=cap.StockMinor-capital.StockMinor,travel,min,idle,lines,missing,
                paid=sales.Sum(x=>x.AmountMinor),units=sales.Sum(x=>x.Quantity),
                productSales=sales.Where(x=>x.ItemId==prediction.Comparison.Item).Sum(x=>x.AmountMinor),
                firstPaid=sales.FirstOrDefault(x=>x.ItemId==prediction.Comparison.Item)?.Tick-start.Tick,
                lost=settlements.Sum(x=>x.Requested-x.Accepted),lostOrders=settlements.Count(x=>x.Accepted<x.Requested),
                rejections=events.Count(e=>e.ActorId==pid && e.Type=="CommandRejected"),
                othersOcf=OtherCash(view)-OtherCash(start)+others.Sum(Net), othersCapital=OtherCapital()-peers});
        }
        return new {first,windows,last=Digest(run)};
    }
    var haul=Run(false);
    var supply=Run(true);
    Save("result",new {seed,industry,initial,common,uninterrupted,haul,supply,cost});
}
finally { Save("cost",new {seed,cost}); }

static bool Investment(string reason)=>reason is "PlotPurchase" or "ParcelPurchase" or "Construction" or
    "BuildingUpgrade" or "WorkshopOutfit" or "WorkshopModernization" or "VehiclePurchase" or "EquipmentPurchase" or
    "EquipmentUpgrade" or "LogisticsPurchase" or "LogisticsUpgrade" or "VehicleHandlingKit" or "LoadingPlatformUpgrade" or
    "HandcartPurchase" or "ResourcePurchase" or "RoadConstruction";
internal sealed record State(string World,string Controllers);
