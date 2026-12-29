using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using System.Text.Json;
using System.Text.Json.Serialization;

// Наблюдатель Runner. Ключ потока не заменяет проверку равенства всех расчётов.
// Записи упорядочены на диске по окончанию серии, в интерфейсе — по первому тику.
internal sealed partial class DecisionJournal : IDisposable
{
    internal sealed record Facts(string Category,string Action,string Status,string Reason,
        string? Item=null,long? Plant=null,long? Workshop=null,string? Recipe=null,string? Signal=null,
        long? Demand=null,long? Units=null,long? PriceMinor=null,long? ReferenceImportMinor=null,
        long? ExportMinor=null,long? ProductionMinor=null,long? TaxMinor=null,long? DeliveryMinor=null,
        long? OpportunityMinor=null,long? EstimateMinor=null,long? Duration=null,long? Confidence=null,
        long? CapitalMinor=null,string? Priority=null,long? Related=null,string? Link=null,
        long? AmountMinor=null,long? Entity=null,string? Command=null,object? Details=null,
        long? UnitMarginMinor=null,int? Level=null,long? Actual=null,long? Required=null);
    internal sealed record Row(long Id,long Actor,string Controller,long FirstTick,long LastTick,long Repeats,Facts Data)
    {
        public long GameSeconds=>FirstTick;
    }
    private readonly record struct StreamKey(long Actor,string Category,string Action,long? Plant,long? Workshop,
        string? Item,string? Recipe,string? Sector);
    private static StreamKey Key(long actor,Facts f)=>new(actor,f.Category,f.Action,f.Plant,f.Workshop,
        f.Item,f.Recipe,f.Category=="investment"?f.Signal:null);

    private const int Limit=4096;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web)
        {DefaultIgnoreCondition=JsonIgnoreCondition.WhenWritingNull};
    private readonly Dictionary<StreamKey,Row> open=[];
    private readonly Dictionary<long,string> versions=[];
    private readonly Dictionary<long,long> latest=[];
    private readonly Dictionary<string,long> commands=[];
    private readonly Queue<string> commandOrder=[];
    private readonly Dictionary<long,Row> batches=[];
    private readonly Dictionary<long,Row> holds=[];
    private readonly Dictionary<string,long> products=[];
    private readonly GameSession session;
    private readonly EconomyDiagnostics? diagnostics;
    private readonly bool extended;
    private readonly FileStream output;
    private readonly string filename;
    private long next,sequence,from;
    private bool changed;

    internal static string Mode(Dictionary<string,string> options)
    {
        string mode=options.GetValueOrDefault("--decision-journal","off");
        return mode is "off" or "strategic" or "extended" ? mode :
            throw new ArgumentException("Expected --decision-journal off|strategic|extended");
    }

    internal DecisionJournal(GameSession s,string directory,string mode,EconomyDiagnostics? diagnostics,string? load)
    {
        session=s;
        this.diagnostics=diagnostics;
        extended=mode=="extended";
        from=s.Engine.Tick;
        sequence=s.Engine.HistoryCounts.Events;
        Directory.CreateDirectory(directory);
        filename=Path.Combine(directory,"decision-journal");
        output=new(filename+".jsonl",FileMode.Create,FileAccess.ReadWrite,FileShare.Read,65536);
        if(load!=null) Restore(load);
        bool measure=false;
        s.VisitControllers(c=>
        {
            if(c is not EntrepreneurController v) return;
            var checkpoint=c.Capture();
            versions[c.Actor.Value]=checkpoint.Kind+"@"+checkpoint.Version;
            v.Memory.OpportunityObserver+=Opportunity;
            v.Memory.GrowthObserver+=Growth;
            if(v.Memory.Portfolio is {} portfolio) { portfolio.Report+=Portfolio; measure=true; }
            v.Memory.Interruption+=Interrupted;
            if(extended) v.ResearchObserver+=Candidate;
        });
        if(diagnostics!=null) diagnostics.WorkshopSample=Workshop;
        if(measure) s.Engine.RouteMeasured+=Route;
        s.ControllerDecided+=Decided;
        s.StateSampled+=State;
        Live();
    }

    private static long? Nonzero(long n)=>n==0?null:n;
    private static string? Value(string s)=>s.Length==0?null:s;
    private Row Start(long tick,long actor,Facts data)=>new(++next,actor,versions.GetValueOrDefault(actor,"core"),tick,tick,1,data);
    private void Write(Row row)
    {
        JsonSerializer.Serialize(output,row,Json);
        output.WriteByte(10);
    }

    private long Emit(long tick,long actor,Facts data,bool group=false)
    {
        if(!group)
        {
            var row=Start(tick,actor,data);
            Write(row);
            return row.Id;
        }
        var key=Key(actor,data);
        changed=true;
        if(open.TryGetValue(key,out var old))
        {
            // После чтения JSON вложенные расчёты представлены JsonElement.
            if(old.Data==data || old.Data.Details!=null && data.Details!=null &&
               old.Data with { Details=null }==data with { Details=null } &&
               JsonSerializer.Serialize(old.Data.Details,Json)==JsonSerializer.Serialize(data.Details,Json))
            {
                open[key]=old with {LastTick=tick,Repeats=old.Repeats+1};
                return old.Id;
            }
            Write(old);
        }
        else if(open.Count>=Limit)
        {
            var first=open.MinBy(x=>x.Value.LastTick);
            Write(first.Value);
            open.Remove(first.Key);
        }
        var current=Start(tick,actor,data);
        open[key]=current;
        return current.Id;
    }

    private void Opportunity(OpportunitySample e)
    {
        // Chosen — совпадение цели и товара в Options.Report. Реальный приказ идёт отдельно.
        bool priced=e.ExpectedSales>0;
        bool forecast=priced && e.EstimatedDuration>0;
        string status=e.RejectionReason switch
        { "Chosen"=>"matched","CurrentRecipe"=>"current",_=>"declined" };
        Emit(e.Tick,e.Participant,new("market",e.CandidateAction,status,e.RejectionReason,e.Item,
            e.Plant,e.Workshop,e.Recipe,Value(e.SourceOfDemand),
            e.SourceOfDemand!=""||e.RejectionReason=="NoDemand"?e.AvailableDemand:Nonzero(e.AvailableDemand),
            Nonzero(e.ExpectedSales),Nonzero(e.ExpectedPrice),Nonzero(e.ImportPrice),Nonzero(e.ExportAlternative),
            Nonzero(e.ProductionCost),forecast?e.Tax:Nonzero(e.Tax),Nonzero(e.DeliveryCost),
            Nonzero(e.OpportunityCost),forecast?e.ExpectedProfit:Nonzero(e.ExpectedProfit),Nonzero(e.EstimatedDuration),
            Nonzero(e.Confidence),Nonzero(e.RequiredCapital),e.SelectedAction),true);
    }

    private void Route(RouteReading r) =>
        Emit(r.Tick,r.Actor,new("business","Tour","observed",r.Phase,r.Item,Entity:r.Route,Details:r));

    private void Portfolio(PortfolioSample p) =>
        Emit(p.Tick,p.Actor,new("business",p.Action,p.Status,p.Reason,p.Item,Nonzero(p.Plant),
            Details:p.Details),p.Group);

    private void Growth(GrowthSample g)
    {
        Emit(g.Tick,g.Actor,new("investment",g.Kind,g.Focus==null?"declined":"focus",g.Reason,
            g.Item,Nonzero(g.Plant),Recipe:g.Recipe,Signal:g.Sector,Demand:g.Demand,CapitalMinor:g.Cost,
            Details:g.Focus,UnitMarginMinor:g.Demand>0?Nonzero(g.UnitMargin):null,Level:g.Level),g.Focus==null);
    }

    private void Candidate(AlgorithmicController.ResearchDecision c)
    {
        if(c.Stage=="NotGenerated")
            Emit(c.Tick,c.Actor,new("constraint",c.Goal,"excluded",c.Reason,Plant:c.Building,
                Actual:c.Actual,Required:c.Required),true);
    }

    private void Interrupted(long tick,long actor,string reason)=>
        Emit(tick,actor,new("problem","Plan","failed",reason,Related:Nonzero(latest.GetValueOrDefault(actor)),Link:"plan"));

    private static string Category(string goal)=>goal switch
    {
        "Idle" or "WaitForBatch"=>"idle",
        "SelectRecipe" or "Recipe" or "ChangeRecipe"=>"recipe",
        "DeclineWholesale" or "OfferWholesale" or "AcceptWholesale" or "DispatchPurchase" or "WholesalePickup" or "RequestWholesale"=>"wholesale",
        "PublishNeed" or "BuyLocal" or "BuyImport" or "CollectPaid" or "StockAhead" or "OwnSupply" or "DeliverInput" or "SupplyKit" or "SupplySignal" or "DispatchPaid"=>"supply",
        "Harvest" or "Extract" or "Gather"=>"extraction",
        "NewIndustry" or "Upgrade" or "Modernize" or "Expand" or "Construction" or "Vehicle" or "BuildShop" or
        "UpgradeShop" or "BuyHandcart" or "PrepareGrowth" or "ExpandEnterprise" or "BuyTruck" or "BuyMachine" or
        "ModernizeWorkshop" or "EquipWorkshop" or "AcquireSite" or "BuildProduction"=>"investment",
        "StockShelf" or "OpenShelf" or "ShelfTarget" or "InstitutionPrice" or "ComponentShelf" or "Withdraw" or "Trial" or "Reprice"=>"assortment",
        "SellCapital" or "SellCity" or "HaulOutput" or "SellCityGoods" or "SellProvincialOutput" or "FulfilNeed"=>"sales",
        "Hire" or "Wage" or "HireDriver" or "AdjustWage" or "AssignWorkers"=>"labor",
        "Automation" or "Delegate" or "Automate" or "AssignTruck" or "TruckRoute"=>"automation",
        "ResumeProduction" or "JoinProduction" or "ProduceKit"=>"production",
        "RecoveryShift" or "Relocate" or "YieldAccess"=>"recovery",
        "AcceptProvincialSupport" or "CollectProvincialSupply"=>"specialization",
        _=>"plan"
    };

    internal void Strategy(long tick,long actor,string status,string model,object details)=>
        Emit(tick,actor,new("strategy",status,"observed",model,Details:details));

    private void Decided(ControllerTurn t)
    {
        long actor=t.Actor.Value;
        if(!versions.ContainsKey(actor)||t.Voting) return;
        foreach(var f in t.Feedback)
        {
            // Принятие приказа не закрывает связь. Строительство и покупка
            // могут завершиться существенно позже обратной связи.
            if(!commands.TryGetValue(f.CommandId,out long parent)) continue;
            bool failed=f.Status==ResultStatus.Rejected;
            if(failed||extended)
                Emit(f.AppliedTick,actor,new(failed?"problem":"result","Command",failed?"failed":"accepted",
                    f.ReasonCode,Related:parent,Link:"command",Command:f.CommandId));
        }
        var d=t.Decision;
        if(!d.Record) return;
        if(d.PlanStep==0 && (d.Business!=null || d.Actions.Any(a=>a.Kind!=ActionKind.MoveTo)))
        {
            var b=d.Business;
            bool wait=d.Goal=="Idle";
            if(!wait)
                foreach(var k in open.Keys.Where(k=>k.Actor==actor&&k.Category=="idle").ToArray())
                    if(open.Remove(k,out var row)) Write(row);
            var alternatives=d.Candidates?.Take(4).ToArray();
            var quote=d.Actions.FirstOrDefault(x=>x.Wholesale?.Buyer>0);
            var bid=quote==null ? null : t.Observation.Retail?.Demand
                .Where(n=>n.Buyer==quote.Wholesale!.Buyer && n.Item==quote.ItemId && n.Funded>0)
                .OrderByDescending(n=>n.Funded).FirstOrDefault();
            object? details=wait&&!extended?null:new {Business=b,Alternatives=alternatives,d.InvestmentId,
                Bid=bid==null?null:new {bid.Buyer,bid.Ceiling,bid.Quantity,bid.Funded,bid.Automatic},
                Commands=t.CommandIds,Actions=d.Actions.Where(a=>a.Kind!=ActionKind.MoveTo).Select(a=>
                    new {Kind=a.Kind.ToString(),a.ItemId,a.Quantity,a.UnitPriceMinor,a.Wholesale,
                        Contract=Nonzero(a.ContractId),Ceiling=Nonzero(a.MaximumPriceMinor)}).ToArray()};
            long id=Emit(t.Tick,actor,new(Category(d.Goal),d.Goal,wait?"waiting":"selected",d.Reason,
                b==null?null:Value(b.Item),Nonzero(b?.Plant??0),Nonzero(b?.Workshop??0),Signal:b?.Strategy,
                Duration:Nonzero(b?.Duration??0),Details:details),wait);
            if(!wait) latest[actor]=id;
        }
        if(!latest.TryGetValue(actor,out long link)) return;
        foreach(string id in t.CommandIds)
        {
            if(commands.Count>=Limit) commands.Remove(commandOrder.Dequeue());
            commandOrder.Enqueue(id);
            commands[id]=link;
        }
    }
private void Workshop(long tick,long actor,long plant,long id,string? recipe,string reason,bool advanced)
    {
        if(holds.TryGetValue(id,out var prior))
        {
            if(!advanced && prior.LastTick+1==tick && prior.Data.Reason==reason && prior.Data.Recipe==recipe &&
               prior.Data.Plant==plant && prior.Actor==actor)
            {
                holds[id]=prior with {LastTick=tick,Repeats=prior.Repeats+1};
                return;
            }
            if(prior.Repeats>=60||extended) Write(prior);
            holds.Remove(id);
        }
        if(!advanced)
            holds[id]=Start(tick,actor,new("downtime","Workshop","observed",reason,Plant:plant,Workshop:id,Recipe:recipe));
    }

    private void State(WorldView state)
    {
        var mark=session.Measurements?.Start()??default;
        if (session.Engine.ResearchMigration is {} check && check.Tick==state.Tick)
            Emit(state.Tick,0,new("city","Migration","measured",check.Reason,Details:check));
        foreach(var e in session.Engine.EventsSince(sequence))
        {
            sequence=e.Sequence;
            if(e.ActorId is not {} id || !versions.ContainsKey(id.Value)) continue;
            long actor=id.Value;
            string ItemKey()=>actor+"/"+e.ItemId;
            if(e.Type=="WorkshopBatchStarted")
            {
                long.TryParse(e.ReasonCode,out long unit);
                var row=Start(e.Tick,actor,new("production",e.Type,"started","",Workshop:Nonzero(unit),
                    Recipe:e.ItemId,Entity:e.EntityId));
                if(batches.Count>=Limit) batches.Remove(batches.Keys.First());
                batches[e.EntityId]=row;
                Write(row);
                continue;
            }
            if(e.Type=="ProductionCompleted")
            {
                batches.Remove(e.EntityId,out var start);
                long result=Emit(e.Tick,actor,new("result",e.Type,"completed","",e.ItemId,
                    Workshop:start?.Data.Workshop,Recipe:start?.Data.Recipe,Units:e.Quantity,Related:start?.Id,
                    Link:"batch",Entity:e.EntityId));
                if(products.Count>=Limit) products.Remove(products.Keys.First());
                products[ItemKey()]=result;
                continue;
            }
            bool issue=e.Type is "MovementBlocked" or "MovementRecovered" or "RouteReview" or "RouteTurnedBack";
            bool shop=e.Type is "ShelfSale" or "ShelfChanged" or "ShelfReplenished" or "CapitalSaleSettled" or "KitSale"
                or "WholesaleSale" or "ProvincialOutputPurchased";
            if(!issue&&!shop&&e.Type is not ("ImportPurchased" or "BuildingConstructed" or "BuildingUpgraded" or
                "WorkshopModernizationStarted" or "WorkshopModernizationCompleted" or "VehiclePurchased" or "RouteConfigured" or
                "HandcartPurchased" or "HandcartParked" or "HandcartAttached" or "VehicleBoarded" or "VehicleLeft" or
                "StorageConstructionStarted" or "ParcelPurchased" or "EquipmentPurchased" or
                "ResourcePurchased" or "LogisticsPurchased" or "WorkshopOutfitted"))
                continue;
            bool cmd=e.CommandId!=null&&commands.ContainsKey(e.CommandId);
            long? link=cmd?commands[e.CommandId!]:shop?Nonzero(products.GetValueOrDefault(ItemKey())):null;
            bool sale=shop && e.Type is not ("ShelfReplenished" or "ShelfChanged");
            Emit(e.Tick,actor,new(issue?"recovery":"result",e.Type,issue?"observed":"executed",e.ReasonCode,
                Value(e.ItemId),Units:shop||e.Type=="ImportPurchased"?Nonzero(e.Quantity):null,
                PriceMinor:e.Type=="ShelfChanged"?Nonzero(e.AmountMinor):sale&&e.Quantity>0?e.AmountMinor/e.Quantity:null,
                Related:link,Link:link==null?null:cmd?"command":"lastOutputSameItem",
                AmountMinor:e.Type=="ShelfChanged"?null:Nonzero(e.AmountMinor),Entity:e.EntityId,
                Command:e.CommandId));
        }
        if(state.Tick%250==0) Live();
        session.Measurements?.End("decision-journal",mark);
    }

    private IEnumerable<Row> Pending()=>open.Values.Concat(holds.Values.Where(x=>x.Repeats>=60||extended)).OrderBy(x=>x.Id);
    private void Live()
    {
        output.Flush();
        string path=filename+".open.jsonl";
        if(!changed&&holds.Count==0&&File.Exists(path)&&new FileInfo(path).Length==0) return;
        File.WriteAllLines(path+".tmp",Pending().Select(row=>JsonSerializer.Serialize(row,Json)));
        File.Move(path+".tmp",path,true);
        changed=false;
    }

    public void Dispose()
    {
        session.Engine.RouteMeasured-=Route;
        session.ControllerDecided-=Decided;
        session.StateSampled-=State;
        if(diagnostics!=null) diagnostics.WorkshopSample=null;
        session.VisitControllers(c=>
        {
            if(c is not EntrepreneurController v) return;
            v.Memory.OpportunityObserver-=Opportunity;
            v.Memory.GrowthObserver-=Growth;
            if(v.Memory.Portfolio is {} portfolio) portfolio.Report-=Portfolio;
            v.Memory.Interruption-=Interrupted;
            v.ResearchObserver-=Candidate;
        });
        using(output)
        {
            foreach(var row in Pending()) Write(row);
        }
        File.Delete(filename+".open.jsonl");
        File.WriteAllText(filename+".meta.json",JsonSerializer.Serialize(new
        {
            version=1,from,through=session.Engine.Tick,mode=extended?"extended":"strategic",
            controllers=versions,groupLimit=Limit,minimumIdleTicks=extended?1:60
        },Json));
    }
}
