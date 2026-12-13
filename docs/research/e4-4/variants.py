from pathlib import Path
import shutil

here = Path(__file__).resolve().parent

def diagnostic(core, runner, change):
    shutil.copy(here/"Probe.cs",core)
    main = runner/"Program.cs"
    change(main,'Window.At("warm",session.Measurements);','{ Probe.Begin(); Window.At("warm",session.Measurements); }')
    change(main,'Window.At("steady",session.Measurements);','Window.At("steady",session.Measurements); Probe.Finish();')
    change(main,'var stepMark = session.Measurements.Start();','''
        var mark44=new Dictionary<long,SessionMeasurements.Mark>();
        session.Engine.ObservationBoundary+=(name,id)=>{
            if(name=="begin")mark44[id]=session.Measurements.Start();
            if(name is "projection" or "catalog" or "opportunities" or "extensions" or "inspect" or "public-economy" or "navigation" or "parcels" or "prices-resources")
            {
                session.Measurements.End($"obs-{id}-{name}",mark44[id]);
                mark44[id]=session.Measurements.Start();
            }
        };
        var stepMark = session.Measurements.Start();''')
    engine = core/"SimulationEngine.cs"
    anchor="AdvanceCityStage(); RefreshTimedMoveEstimates(); ValidateInvariants();"
    change(engine,anchor," ".join('using(new Probe.Span("'+name+'")) '+name+"();" for name in
           ("AdvanceCityStage","RefreshTimedMoveEstimates","ValidateInvariants")))
    for file, method, extra in [
        ("SimulationEngine","public WorldView Inspect()","Probe.Count(\"offerViews\",_offers.Count);"),
        ("SimulationEngine","public ParticipantObservation Observe(",""),
        ("PublicEconomy","public CityEconomy PublicEconomy()", 'Probe.Count("reversedEvents",2L*_events.Count);'),
        ("PublicEconomy","public CapitalBreakdown CapitalOf(", 'Probe.Count("capitalContracts",_deliveryContracts.Count);Probe.Count("capitalAllocations",_marketAllocations.Count);'),
        ("Billing","public PersonalAccount AccountOf(", 'Probe.Count("ledgerAccount",4L*_economy.Ledger.Count);'),
        ("Billing","private AccountOperation AccountOperationOf(",""),
        ("CapitalDemandValidation","private void ValidateCapitalDemandInvariants()", 'Probe.Count("periods",_demandPeriods.Count);Probe.Count("goods",_demandPeriods.Count*_items.Count);Probe.Count("ledgerDemand",2L*_economy.Ledger.Count);'),
        ("NegotiationValidation","private void ValidateNegotiations()", 'Probe.Count("negotiations",_negotiations.Count);Probe.Count("commands",_seenCommands.Count);')]:
        path = core/(file+".cs")
        s=path.read_text()
        pos=s.index("{",s.index(method))+1
        path.write_text(s[:pos]+'\n        using var time44=new Probe.Span("'+method.split("(")[0].split()[-1]+'");'+extra+s[pos:])
    neg=core/"NegotiationValidation.cs"
    for start,end in [("c.ActorId==r.ProposedBy","result.AppliedTick==r.Tick"), ("c.Action.Kind==kind && c.Action.NegotiationId","r.AppliedTick==n.ClosedTick")]:
        s=neg.read_text()
        i=s.index(start)
        j=s.index(end,i)+len(end)
        change(neg,s[i:j],"Probe.Command("+s[i:j]+")")
    batch=core/"ControllerObservationBatch.cs"
    change(batch,'ObservationBoundary?.Invoke("end", 0);','ObservationBoundary?.Invoke("end", 0); Probe.World(_controllerBatchView);')
    for start,end,name in [('_offers.Values.OrderBy(o => o.Definition.Id).Select(o => new CapitalOfferView','o.ReleasedQuantity)).ToArray()', 'offerView'),
                            ('view.MarketOffers.Where(o =>','RemainingQuantity > 0)).ToArray()', 'marketFilter')]:
        s=engine.read_text()
        i=s.index(start)
        j=s.index(end,i)+len(end)
        change(engine,s[i:j],f'Probe.Time("{name}",()=>'+s[i:j]+')')
    test='a.OfferId == o.Id && a.Buyer == actorId && a.RemainingQuantity > 0'
    change(engine,test,'Probe.Match('+test+')')
    for expr in ('CopyBuildingCatalog()', 'CopyEquipmentCatalog()'):
        change(engine,expr+',',f'Probe.Time("{expr[:-2]}",()=>{expr}),')
    c=core/"ControllerContracts.cs"
    change(c,'var result = new ControllerObservation','var start44=new Probe.Span("copiesAndExtensions"); var result = new ControllerObservation')
    change(c,'TradingParticipants=o.TradingParticipants };','TradingParticipants=o.TradingParticipants }; start44.Dispose();')
    for start,end,key in [('o.BuildingTypes.Select','t.WorkshopOutfit)).ToImmutableArray()', 'buildingTypes'),
                          ('o.EquipmentTypes.Select','t.Items)).ToImmutableArray()', 'equipmentTypes')]:
        s=c.read_text()
        i=s.index(start)
        j=s.index(end,i)+len(end)
        change(c,s[i:j],f'Probe.Time("{key}",()=>'+s[i:j]+')')
    change(c,'[.. o.CapitalOffers]', 'Probe.Time<ImmutableArray<CapitalOfferView>>("capitalCopy",()=>[.. o.CapitalOffers])')
    for expr in ['BlockedCells()', 'DevelopmentOf(actor)', 'FleetOf(actor)', 'RoadsOf(actor)', 'ProductionContentOf(actor)']:
        change(c,expr,'Probe.Time("'+expr.split("(")[0]+'",()=>'+expr+')')
    delivery=core/"DeliveryValidation.cs"
    change(delivery,"var debits =", 'Probe.Count("ledgerDelivery",2L*_economy.Ledger.Count); var indexes44=new Probe.Span("deliveryIndex"); var debits =')
    change(delivery,'entry.CreditAccount);','entry.CreditAccount); indexes44.Dispose();')
    change(core/"MarketValidation.cs","var incoming =", 'Probe.Count("ledgerMarket",2L*_economy.Ledger.Count); var incoming =')
    for method in ["ExpireDelivery","ExpirePurchases","CloseCapitalWindows","ExpireCapitalOrders","AdvanceMarketWindows","CloseBuyWindows"]:
        change(engine,method+"();",'using(new Probe.Span("'+method+'")) '+method+"();")
    for file,anchor,key in [("Market","long demand = o.Bids.Values.Sum", "dueMarket"),
          ("Delivery","foreach(var t in _transfers.Values.Where(t=>t.Kind==\"Delivery\"", "dueDelivery"),
          ("ProductionAndTrade","var requests = offer.Requests.Values.OrderBy", "dueCapital")]:
        change(core/(file+".cs"),anchor,'Probe.Count("'+key+'",1); '+anchor)
    change(core/"BillingValidation.cs","var invoiceEvents =", 'Probe.Count("invoiceEvents",_events.Count);Probe.Count("invoices",_roadInvoices.Count); var invoiceEvents =')
    change(core/"PublicEconomy.cs","long delivered =", 'var reverse44=new Probe.Span("publicReceipts"); long delivered =')
    change(core/"PublicEconomy.cs",'return new("capital-reference-v1", participants','reverse44.Dispose();return new("capital-reference-v1", participants')
    change(core/"CapitalDemandValidation.cs","long smooth = 0;",'var prices44=new Probe.Span("demandPrefix"); long smooth = 0;')
    change(core/"CapitalDemandValidation.cs","if (random.State !=", 'prices44.Dispose();if (random.State !=')
    change(core/"LogisticsValidation.cs","long expectedBudget=",
        'Probe.Count("trips",1); Probe.Count("fullTripScans",_events.Count*(4L+(Roads is not null&&l.VehicleId!=0?2:0)+(t.State is "ReturningCargo" or "UnloadingReturn" || f.Returned>0?1:0))); long expectedBudget=')
    change(core/"ProductionAndTrade.cs",'InvariantBoundary?.Invoke("$begin");',
           'Probe.Delta(_events.Count,_economy.Ledger.Count,_demandPeriods.Count);Probe.Count("supportScans",_events.Count*(1L+_supportProposals.Count+2*_politicalCommitments.Count));Probe.Count("events",_events.Count);Probe.Count("ledger",_economy.Ledger.Count);InvariantBoundary?.Invoke("$begin");')

def patch(variant, core, runner, change):
    if variant=="diag":
        diagnostic(core,runner,change)
    elif variant=="kits":
        path=core/"FleetHandling.cs"
        s=path.read_text()
        assert s.count('_events.Where(e=>e.Type=="VehicleKitStarted"')==2
        path.write_text(s.replace('_events.Where(e=>e.Type=="VehicleKitStarted"',
            'EventsOfType("VehicleKitStarted",vehicle).Where(e=>e.Type=="VehicleKitStarted"'))
        change(path,'_events.Where(e=>e.Type=="ConstructionMaterialConsumed"',
                    'EventsOfType("ConstructionMaterialConsumed").Where(e=>e.Type=="ConstructionMaterialConsumed"')
    elif variant=="events":
        import re
        path=core/"LogisticsValidation.cs"
        s,n=re.subn(r'_events\.(Single|Where|Any)\(e=>e.Type=="(\w+)"',
                    r'EventsOfType("\2",t.Id).\1(e=>e.Type=="\2"',path.read_text())
        assert n==8
        path.write_text(s)
    elif variant=="ledger":
        shutil.copy(here/"Ledger.cs",core)
        path=core/"DeliveryValidation.cs"
        change(path,"var debits = _economy.Ledger.ToLookup(entry => entry.DebitAccount);",
               "Refresh44(); var debits = _debits44;")
        change(path,"var credits = _economy.Ledger.ToLookup(entry => entry.CreditAccount);",
               "var credits = _credits44;")
        for key in ("debits","credits"):
            change(path,"ILookup<long, LedgerEntry> "+key,"PostingIndex "+key)
        change(core/"Checkpoint.cs","_economy.RestoreLedger(","Reset44(); _economy.RestoreLedger(")
    else:
        raise ValueError(variant)
