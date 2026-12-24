using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class CommerceTests
{
    internal static EconomyProfile Trade() =>
        TradeEconomy.Create(VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile()));

    internal static ScenarioDefinition City(long seed=42)
    {
        var scenario=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),Trade(),
            new(9,Seed:(ulong)seed,StartingIndustry:"food"),vnextBalance:MapDesignTests.Balance()).Scenario;
        return scenario with
        {
            Elections=scenario.Elections! with {PauseForBallots=false},
            Participants=[..scenario.Participants.Select(p=>p with {CashMinor=800000,Position=scenario.CapitalDemand!.Terminal})]
        };
    }

    internal static ScenarioDefinition Plants(int seed,params string[] sectors)
    {
        var d=CommerceTests.City(seed);
        var sites=d.Layout!.IndustrialLots.Select(l=>(Lot:l,Home:IndustrialParcels.TryFrame(l)!.Value.Anchor))
            .OrderBy(x=>Math.Abs(x.Home.X-d.CapitalDemand!.Terminal.X)+Math.Abs(x.Home.Z-d.CapitalDemand!.Terminal.Z))
            .Take(sectors.Length).ToArray();
        for(int i=0;i<sites.Length;i++)
        {
            var (lot,home)=sites[i];
            d=d with
            {
                Plots=[..d.Plots!.Select(p=>lot.Cells.Contains(p.Position)?p with {OwnerId=i+1}:p)],
                Buildings=[..d.Buildings!,new(101+i,i+1,home,sectors[i],Level:3)]
            };
        }
        return d;
    }

    [Fact]
    public void UnlockBothLinesByManufacturingWithPurchasedInputs()
    {
        var d=Plants(42,"electronics","machinery");
        var s=new GameSession(new(d));
        var trace=new List<object>();
        foreach(var (actor,sector,first,advanced) in new[]{
            (1,"electronics","make_chip","make_prochip"),(2,"machinery","make_spare","assemble_drive")})
        {
            EnterpriseView Line()=>s.Engine.Observe(new(actor)).OwnEnterprises.Single();
            var line=Line();
            var change=new GameAction(ActionKind.SetRecipe,Enterprise:line.Id,RecipeId:advanced);
            Step(s,change,actor,false);
            var baseline=d.Recipes.Single(r=>r.Id==first);
            if(line.RecipeId!=first) Step(s,change with {RecipeId=first},actor);
            var bag=Inventory(s,Carrier(s,actor));
            long start=s.Engine.Tick;
            foreach(var m in baseline.Ingredients)
            {
                long count=m.Quantity*(actor==1 ? 84 : 68);
                long room=bag.Capacity/d.Items.Single(i=>i.Id==m.ItemId).UnitVolume;
                Assert.True(room>0);
                while(count>0)
                {
                    Assert.True(s.Engine.Tick<start+5000);
                    var supply=s.Engine.ProductionContentOf(new(actor))!.Imports.Single(p=>p.ItemId==m.ItemId);
                    if (supply.Remaining==0 || supply.NextRefreshTick<=s.Engine.Tick+1)
                    {
                        s.AdvanceTo(supply.NextRefreshTick);
                        continue;
                    }
                    long q=Math.Min(Math.Min(room,supply.Remaining),count);
                    Move(s,d.CapitalDemand!.Terminal,actor);
                    // Покупка проходит по фактическому остатку уже после поездки.
                    supply=s.Engine.ProductionContentOf(new(actor))!.Imports.Single(p=>p.ItemId==m.ItemId);
                    if(supply.Remaining<q || supply.NextRefreshTick<=s.Engine.Tick+1) continue;
                    Collect(s,m.ItemId,q,actor);
                    Put(s,line.InputId,m.ItemId,q,actor);
                    count-=q;
                }
            }
            long ready=s.Engine.Tick;
            Step(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:true),actor);
            long required=actor==1 ? 84 : 60;
            while(Line().CompletedBatches<required && s.Engine.Tick<ready+2000) s.Step();
            var xp=s.Engine.DevelopmentOf(new(actor))!.Experience.Single(x=>x.Industry==sector);
            Assert.True(xp.ProductionXp>=3000,$"{sector} {Line().CompletedBatches} {Line().ReasonCode}");
            Assert.Equal(0,xp.ResearchXp);
            Step(s,new(ActionKind.SetProductionEnabled,Enterprise:line.Id,Enabled:false),actor);
            Step(s,change,actor);
            Assert.Equal(advanced,Line().RecipeId);
            trace.Add(new {sector,first,advanced,start,ready,unlocked=s.Engine.Tick,xp.ProductionXp,xp.QuestXp,
                Line().CompletedBatches,spent=800000-s.Engine.Observe(new(actor)).Account.BalanceMinor});
        }
        Assert.Empty(s.Engine.ResearchModifications);
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
        if (Environment.GetEnvironmentVariable("DELSK_E6710") is {} path)
            File.WriteAllText(Path.Combine(path,"unlock.json"),System.Text.Json.JsonSerializer.Serialize(trace,SimulationJson.Options)+"\n");
    }

    private static PublicKit Kit(GameSession s) => s.Engine.RetailOf(new(1))!.Kit!;
    internal static void Collect(GameSession s,string item,long count,long actor)
    {
        Step(s,new(ActionKind.BuyImport,ItemId:item,Quantity:count),actor);
        var pickup=s.Engine.ProductionContentOf(new(actor))!.Pickup!.Value.Value;
        Step(s,PlayerDesk.Transfer(pickup,Carrier(s,actor).Value,item,count),actor);
        Idle(s,actor);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void CompleteKitHasOneSettlementAndNoProfitableReimport(int second)
    {
        var d=City();
        var s=new GameSession(new(d));
        var id=Kit(s).Id;
        Step(s,PlayerDesk.JoinKit(id));
        Step(s,PlayerDesk.JoinKit(id),accepted:false);
        if (second!=1) Step(s,PlayerDesk.JoinKit(id),second);
        Collect(s,"prochip",2,1);
        Step(s,PlayerDesk.DeliverKit(id,"prochip",2));
        Step(s,PlayerDesk.DeliverKit(id,"prochip"),second,false);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="KitPayment");
        s=Resume(s);
        Collect(s,"drive",2,second);
        Step(s,PlayerDesk.DeliverKit(id,"drive"),second);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="KitPayment");
        Step(s,PlayerDesk.DeliverKit(id,"drive"),second);
        var last=s.CommandTape[^1].Command;
        Assert.Equal(ResultStatus.Accepted,s.Engine.Enqueue(new(second),last)!.Status);
        Step(s,PlayerDesk.DeliverKit(id,"drive"),second,false);
        Step(s,PlayerDesk.JoinKit(id,true),accepted:false);
        Assert.Equal("Paid",Kit(s).Status);
        var ledger=Resume(s).Engine.Ledger();
        var pay=ledger.Where(l=>l.Reason=="KitPayment");
        Assert.Equal(300000,pay.Sum(l=>l.AmountMinor));
        Assert.Equal(second==1 ? 300000 : 176000,pay.Where(l=>l.CreditAccount==s.Engine.Observe(new(1)).Participant.AccountId).Sum(l=>l.AmountMinor));
        Assert.Equal(15000,ledger.Where(l=>l.Reason=="EnterpriseIncomeTax").Sum(l=>l.AmountMinor));
        Assert.True(ledger.Where(l=>l.Reason=="ImportPurchase").Sum(l=>l.AmountMinor)>300000);
        Assert.Equal(4,s.Engine.Inspect().Flows.Sum(f=>f.Exported));
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(d,s.CommandTape,s.Engine.Tick).Engine.ComputeStateHash());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void PartialKitRemainsAtTerminalWithoutPayment(bool cancel)
    {
        var s=new GameSession(new(City()));
        var id=Kit(s).Id;
        Step(s,PlayerDesk.JoinKit(id));
        Collect(s,"drive",1,1);
        Step(s,PlayerDesk.DeliverKit(id,"drive"));
        var pickup=s.Engine.ProductionContentOf(new(1))!.Pickup!.Value;
        Assert.Equal(1,Inventory(s,pickup).Stock.Single().Reserved);
        Step(s,PlayerDesk.Transfer(pickup.Value,Carrier(s).Value,"drive",1),accepted:false);
        s=Resume(s);
        if(cancel) Step(s,PlayerDesk.JoinKit(id,true));
        else s.AdvanceTo(1000);
        s=Resume(s);
        Assert.Equal(0,Inventory(s,pickup).Stock.Single().Reserved);
        Assert.Equal(1,Inventory(s,pickup).Stock.Single().Quantity);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="KitPayment");
        Assert.Equal(300000,s.Engine.Ledger().Single(l=>l.Reason=="KitBudgetReturned").AmountMinor);
        Step(s,PlayerDesk.Transfer(pickup.Value,Carrier(s).Value,"drive",1));
        Idle(s);
        Assert.Equal(1,Inventory(s,Carrier(s)).Stock.Single().Quantity);
    }

    [Fact]
    public void DisclosurePrecedesPurchasesAndAllPaymentsRespectSharedCaps()
    {
        var s=new GameSession(new(City()));
        s.Step();
        var retail=s.Engine.RetailOf(new(1))!;
        Assert.Contains(retail.InstitutionalOrders,x=>x.Item=="electronics" && x.Status=="Open");
        Assert.DoesNotContain(retail.InstitutionalOrders,x=>x.Item=="window");
        Assert.Contains(retail.Residents,x=>x.ItemId=="wire" && x.Municipal);
        s.AdvanceTo(400);
        Assert.DoesNotContain(s.Engine.Ledger(),x=>x.Reason=="InstitutionImport");
        var copy=Resume(s);
        foreach (var run in new[]{s,copy}) run.AdvanceTo(401);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        s=Resume(s);
        var book=s.Engine.Community()!.Data.Facts!.Procurement!;
        Assert.True(book.Facilities.Sum(r=>r.Imported)>0);
        Assert.All(book.Facilities,f=>Assert.Equal(f.Paid*(f.Buyer==Institution.Utilities?50:70)/100,f.Reimbursed));
        Assert.DoesNotContain(book.Orders,x=>x.Item=="electronics" && x.Imported>0);
        s.AdvanceTo(1001);
        var orders=Resume(s).Engine.RetailOf(new(1))!.InstitutionalOrders;
        Assert.Contains(orders,x=>x.Item=="window");
        Assert.DoesNotContain(orders,x=>x.Item=="electronics");
        var periods=s.Engine.Inspect().CapitalDemand!.Periods.Take(5).ToArray();
        Assert.Equal(300000,periods[0].Allowance!.ReservedKit);
        Assert.Equal(0,periods[1].Allowance!.ReservedKit);
        Assert.InRange(periods.Sum(x=>x.MonetaryBudgetMinor),1,440000);
        var exchange=s.Engine.EconomyRules.Industry!.City!.Policy!.Exchange!;
        foreach(var line in exchange.Lines)
        {
            var rows=periods.SelectMany(x=>x.Goods).Where(x=>x.ItemId==line.Item).ToArray();
            Assert.InRange(rows.Sum(x=>x.DemandQuantity),0,line.Limit);
            var profile=s.Engine.EconomyRules.ProductionContent!;
            var import=profile.Imports.Single(x=>x.ItemId==line.Item);
            var basis=s.Engine.Configuration().Items.Single(x=>x.Id==line.Item).BasePriceMinor;
            Assert.All(rows,x=>Assert.True(x.UnitPriceMinor<profile.Trade!.DeliveredPrice(basis,import,-profile.Trade.PriceSwingPercent)));
            if(line.Special!=0) Assert.All(rows,x=>Assert.Equal((basis*line.Special+50)/100,x.UnitPriceMinor));
        }
    }

    [Fact]
    public void CheaperExecutableOfferWinsAndTheOtherShopKeepsTheStock()
    {
        var d=City();
        var s=new GameSession(new(d));
        BuildingView Prepare(long actor)
        {
            var shop=s.Engine.Observe(new(actor)).OwnBuildings.Single(b=>b.Kind==BuildingKind.Shop);
            Collect(s,"electronics",1,actor);
            Put(s,shop.InputId,"electronics",1,actor);
            return shop;
        }
        var a=Prepare(1);
        var b=Prepare(2);
        Assert.True(s.Engine.Tick<400);
        s.Send(new(1),Sale(a,"electronics",8000));
        s.Send(new(2),Sale(b,"electronics",7000));
        s.Step();
        var purchase=Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="InstitutionPurchase");
        Assert.Equal(2,purchase.ActorId!.Value.Value);
        Assert.Equal(7000,purchase.AmountMinor);
        Assert.Equal(1,FleetE1Tests.Stock(s,a.InputId,"electronics"));
        Assert.Equal(0,FleetE1Tests.Stock(s,b.InputId,"electronics"));
        var journal=Resume(s).Engine.Ledger();
        Assert.Equal(350,journal.Single(x=>x.Reason=="EnterpriseIncomeTax").AmountMinor);
        Assert.Equal(4900,journal.Single(x=>x.Reason=="InstitutionGrant").AmountMinor);
        Assert.Equal(s.Engine.ComputeStateHash(),GameSession.Replay(d,s.CommandTape,s.Engine.Tick).Engine.ComputeStateHash());
    }

    [Fact]
    public void LeavingASharedKitReleasesOnlyTheDepartingOwnerAndAllowsReentry()
    {
        var d=City();
        var s=new GameSession(new(d));
        long id=Kit(s).Id;
        foreach(int i in new[]{1,2})
        {
            Step(s,PlayerDesk.JoinKit(id),i);
            Collect(s,"drive",1,i);
        }
        Step(s,PlayerDesk.DeliverKit(id,"drive"));
        Collect(s,"prochip",2,1);
        Assert.Contains(ContextActions.Read(s.Engine,new(1),d,"ru"),c=>c.Command?.Kind==ActionKind.DeliverKit);
        Step(s,PlayerDesk.DeliverKit(id,"prochip",2));
        Step(s,PlayerDesk.JoinKit(id,true),1);
        Assert.Empty(Resume(s).Engine.Community()!.Data.Facts!.Kit!.Deliveries);
        Assert.Single(Kit(s).Participants);
        Step(s,PlayerDesk.JoinKit(id));
        var port=s.Engine.ProductionContentOf(new(1))!.Pickup!.Value;
        Step(s,PlayerDesk.Transfer(port.Value,Carrier(s).Value,"drive",1));
        Idle(s);
        Step(s,PlayerDesk.DeliverKit(id,"drive"));
        // У второго владельца остался привод в руках, у первого — другая деталь.
        Step(s,PlayerDesk.Transfer(port.Value,Carrier(s).Value,"prochip",2));
        Idle(s);
        Step(s,PlayerDesk.DeliverKit(id,"prochip",2));
        Step(s,PlayerDesk.DeliverKit(id,"drive"),2);
        Assert.Equal(300000,Resume(s).Engine.Ledger().Where(l=>l.Reason=="KitPayment").Sum(l=>l.AmountMinor));
    }

    [Fact]
    public void DeliveryAtDeadlineCannotSettleAnExpiredOrder()
    {
        var s=new GameSession(new(City()));
        var id=Kit(s).Id;
        foreach(int actor in new[]{1,2}) Step(s,PlayerDesk.JoinKit(id),actor);
        Collect(s,"prochip",2,1);
        Step(s,PlayerDesk.DeliverKit(id,"prochip",2));
        Collect(s,"drive",1,1);
        Step(s,PlayerDesk.DeliverKit(id,"drive"));
        Collect(s,"drive",1,2);
        s.AdvanceTo(1000-1);
        // Проверка границы. Приход в тик закрытия уже просрочен.
        Step(s,PlayerDesk.DeliverKit(id,"drive"),2,false);
        Assert.DoesNotContain(Resume(s).Engine.Ledger(),l=>l.Reason=="KitPayment");
    }

    [Fact]
    public void SmallMarketCannotPublishAnUnfundedKit()
    {
        var d=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),Trade(),
            new(3,Seed:42,StartingIndustry:"food"),vnextBalance:MapDesignTests.Balance()).Scenario;
        var s=new GameSession(new(d));
        Assert.Null(s.Engine.RetailOf(new(1))!.Kit);
        var allowance=Assert.Single(s.Engine.Inspect().CapitalDemand!.Periods).Allowance!;
        Assert.Equal(176000,allowance.Limit);
        Assert.Equal(0,allowance.ReservedKit);
        Assert.DoesNotContain(s.Engine.Ledger(),l=>l.Reason=="KitBudget");
    }

    [Fact]
    public void EvenTheHighWaveOfEveryDurableFitsTheTradePriceCeiling()
    {
        var world=Trade().World;
        var rules=world.Rules;
        var market=rules.ProductionContent!;
        foreach(var d in rules.Industry!.City!.Policy!.Durables)
        {
            long basis=world.Items.Single(i=>i.Id==d.Item).BasePriceMinor;
            var supply=market.Imports.Single(i=>i.ItemId==d.Item);
            var bid=market.Trade!.DeliveredPrice(basis,supply,market.Trade.PriceSwingPercent);
            long delivered=(bid*(100+rules.Industry.LogisticsPercent)+99)/100;
            Assert.InRange(delivered,1,basis*rules.CityDemand!.PricePercent/100);
        }
    }

    [Fact]
    public void SavingWindowsRotatePrioritiesAfterPublicNotice()
    {
        var s=new GameSession(new(City()));
        var goods=new[]{"furniture","electronics","window"};
        for (int window=0;window<goods.Length;window++)
        {
            long due=1000*(window+1);
            s.AdvanceTo(due-201);
            string[] Notices()=>[..s.Engine.RetailOf(new(1))!.Residents
                .Where(o=>!o.Municipal && goods.Contains(o.ItemId)).Select(o=>o.ItemId)];
            Assert.Empty(Notices());
            s.Step();
            Assert.Equal(goods[window],Notices()[0]);
            s.AdvanceTo(due);
            Assert.Empty(Notices());
            var gaps=s.Engine.EventsSince(0).Where(e=>e.Type=="LocalSupplyGap" && e.Tick==due &&
                e.ReasonCode.StartsWith("durable|",StringComparison.Ordinal)).ToArray();
            Assert.Equal(goods[window],gaps[0].ItemId);
        }
        Assert.All(s.Engine.EventsSince(0).Where(e=>e.Type=="DurableImport"),e=>Assert.Equal(0,e.Tick%1000));
    }

    [Fact]
    public void UnfundedOrdersExpireWithoutGrantsOrDebt()
    {
        var s=new GameSession(new(City() with { StartingTreasuryMinor=0 }));
        s.AdvanceTo(401);
        var orders=Resume(s).Engine.Community()!.Data.Facts!.Procurement!.Orders;
        Assert.NotEmpty(orders);
        Assert.All(orders,o=>Assert.True(o.Status=="Refused" && o.Allocated==0 && o.Reimbursed==0));
        Assert.DoesNotContain(s.Engine.Ledger(),e=>e.Reason=="InstitutionGrant");
    }

    [Fact]
    public void LocalInstitutionPaysOnceAndReleasesUnneededReserve()
    {
        var d=City();
        var s=new GameSession(new(d));
        var shop=Stock(s,1,"plastic",1);
        Step(s,Sale(shop,"plastic",300));
        s.AdvanceTo(401);
        var ledger=Resume(s).Engine.Ledger();
        var entry=Assert.Single(ledger,x=>x.Reason=="InstitutionPurchase");
        Assert.True(entry.Tick<401);
        Assert.Contains(ledger,l=>l.Tick==entry.Tick && l.Reason=="InstitutionGrant" && l.AmountMinor==entry.AmountMinor*70/100);
        Assert.Equal(0,FleetE1Tests.Stock(s,shop.InputId,"plastic"));
        Assert.Equal(0,s.Engine.Community()!.Error);
        Assert.DoesNotContain(s.Engine.Inspect().Accounts,a=>a.AvailableMinor<0);
    }
}
