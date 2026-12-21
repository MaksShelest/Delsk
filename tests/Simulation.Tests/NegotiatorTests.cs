using Agents.Algorithmic;
using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.LiveMarketTests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

public sealed class NegotiatorTests
{
    private static GameSession Town(int max=4,bool electronics=false)
    {
        var d=City(9);
        if (electronics) d=d with {Buildings=[..d.Buildings!.Select(b=>b.TypeId=="machinery"?b with {TypeId="electronics"}:b)]};
        return new(new(d with {Economy=d.Economy! with {CommerceVersion=1,Negotiations=new(MaxActivePerParticipant:max)}}));
    }
    private static EntrepreneurController Agent(long actor) =>
        new(new(actor,"grain",Difficulty:NpcDifficulty.Medium),"V6");

    private static Business View(GameSession s,long actor,BusinessMemory memory) =>
        new(s.Engine.ObserveController(new(actor),true),new(actor,"grain",Difficulty:NpcDifficulty.Medium),memory);

    private static Intent Select(Business b,string item="steel",bool urgent=false)
    {
        var l=Assert.Single(b.Lines);
        var options=new Options(b,null);
        MarketSourcing.Compare(b,options,l,l.Input,item,2,2,0,"ExpansionMaterials",urgent,
            b.Cash-b.Reserve,false,q=>q*50000);
        return options.Select(b.Tick+5).Item1;
    }

    [Fact]
    public void CheapShelfWinsAndUrgentBuyerCanWithdrawBeforeImport()
    {
        var s=Town();
        var stall=Stock(s,2,"steel",4);
        var c=Agent(1);
        Step(s,Card(s,"steel",410),2);
        Assert.Equal("BuyLocal",Select(View(s,1,c.Memory)).Goal);
        Step(s,Sale(stall,"steel",1200),2);
        var request=Select(View(s,1,c.Memory));
        Assert.Equal("RequestDelivery",request.Goal);
        Step(s,request.Steps.Single());
        var n=s.Engine.InspectNegotiations().Single();
        Step(s,new(ActionKind.BuyImport,ItemId:"steel",Quantity:1),1,false);
        Step(s,Answer(n,ActionKind.RejectTrade) with {TradeReason=TradeReason.Withdrew},2,false);
        // В начале ожидания на входе была одна единица, теперь она израсходована.
        c.Memory.Commerce!.Bid=new("steel",2,410,150,1,100);
        var b=View(s,1,c.Memory);
        var cancel=Broker.Next(b.O,b.Settings,c.Memory,false);
        Assert.Equal(ActionKind.RejectTrade,cancel!.Kind);
        Assert.Equal(TradeReason.Deadline,cancel.TradeReason);
        Step(s,cancel);
        c.Memory.Commerce.Observe(s.Engine.ObserveController(new(1)));
        var fallback=Select(View(s,1,c.Memory),urgent:true);
        Assert.Equal("BuyImport",fallback.Goal);
        Step(s,fallback.Steps.Single());
        Step(s,Answer(n),2,false);
        Assert.Empty(s.Engine.Inspect().DeliveryContracts);
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="ImportPurchased" && e.ActorId==new ParticipantId(1));
    }

    [Fact]
    public void ExpensiveCounterLeadsToActualImportAndNoContract()
    {
        var s=Town();
        var c=Agent(1);
        Step(s,Card(s,"steel",410),2);
        var initial=Select(View(s,1,c.Memory)).Steps.Single();
        Assert.Equal(ActionKind.ProposeTrade,initial.Kind);
        Step(s,initial);
        var n=Assert.Single(s.Engine.InspectNegotiations());
        Step(s,Answer(n,ActionKind.CounterTrade) with {Terms=n.Current.Terms with {UnitPriceMinor=50000}},2);
        c.Memory.Commerce!.Bid=new("steel",2,410,n.Current.Terms.FulfillmentTicks,0,100);
        var reply=Broker.Consider(View(s,1,c.Memory),s.Engine.InspectNegotiations().Single());
        Assert.Equal(TradeReason.Price,reply.TradeReason);
        Step(s,reply);
        c.Memory.Commerce.Observe(s.Engine.ObserveController(new(1)));
        var fallback=Select(View(s,1,c.Memory),urgent:true);
        Assert.Equal("BuyImport",fallback.Goal);
        Step(s,fallback.Steps.Single());
        Assert.Empty(s.Engine.Inspect().DeliveryContracts);
        Assert.Single(s.Engine.EventsSince(0),e=>e.Type=="ImportPurchased");
    }

    [Fact]
    public void PrivateNegotiationDoesNotLeakAndTwoBuyersCannotGetOneLot()
    {
        var s=Town(electronics:true);
        Step(s,Card(s,"copper",900),2);
        var c=Agent(1);
        var b=View(s,1,c.Memory);
        var l=Assert.Single(b.Lines);
        var options=new Options(b,null);
        // Управляемый набор компонентов. Меняем только доступный контроллеру прогноз маржи.
        Assert.True(l.Recipe.Uses("copper") && l.Recipe.Ingredients.Length>1);
        var kit=l with {Price=50000};
        Assert.True(Broker.Request(b,options,kit,l.Input,"copper",2,2,0,"Buffer",false,1125,null,q=>q*2000));
        var request=options.Select(b.Tick+5).Item1.Steps.Single();
        Step(s,request);
        Assert.Empty(s.Engine.ObserveController(new(3)).Negotiations);
        var talk=s.Engine.InspectNegotiations().Single();
        Step(s,Answer(talk),3,false);
        var other=s.Engine.Observe(new(3)).OwnBuildings.Single(x=>x.Kind==BuildingKind.Shop);
        Step(s,request with {Terms=request.Terms! with {Buyer=new(3),Destination=other.InputId}},3);
        foreach (var n in s.Engine.InspectNegotiations())
            Step(s,Answer(n),2,n.Id==talk.Id);
        Assert.Single(s.Engine.Inspect().DeliveryContracts);
        Assert.Empty(s.Engine.ObserveController(new(4)).OwnDeliveryContracts);
        Assert.Empty(s.Engine.ObserveController(new(4)).Negotiations);
        Assert.DoesNotContain(s.Engine.LocalPrices(),p=>p.ItemId=="copper" && p.Lifetime.Units>0);
        Assert.Equal(0,Resume(s).Engine.Inspect().DeliveryContracts.Single().PaidMinor);
    }

    [Fact]
    public void TradeLimitsSelfDealingAndPausedCatalogAreEnforced()
    {
        var s=Town(1);
        var card=Card(s);
        Step(s,card,2);
        var shop=s.Engine.Observe(new(1)).OwnBuildings.Single(x=>x.Kind==BuildingKind.Shop);
        var t=new TradeTerms(TradeKind.Purchase,new(2),new(1),"wood",2,20,Destination:shop.InputId);
        Step(s,new(ActionKind.ProposeTrade,Terms:t with {Seller=new(1)}),1,false);
        Step(s,new(ActionKind.ProposeTrade,Terms:t));
        Step(s,Card(s,"steel"),2);
        Step(s,new(ActionKind.ProposeTrade,Terms:t with {ItemId="steel"}),1,false);
        Step(s,card with {Card=card.Card! with {Mode=OrderMode.Paused}},2);
        Step(s,Answer(s.Engine.InspectNegotiations().Single()),2,false);
        Step(s,Card(s,"grain"),2);
        Step(s,Card(s,"gravel"),2,false);
        Assert.Empty(s.Engine.Inspect().DeliveryContracts);
    }

    [Theory]
    [InlineData(2,100,true)]
    [InlineData(2,1,false)]
    public void SupplierCountersAndBuyerRechecksPrivateCeiling(long limit,long ceiling,bool agree)
    {
        var s=World();
        Step(s,Card(s,limit:limit),2);
        var buyer=Agent(1);
        var seller=Agent(2);
        Step(s,Ask(s,price:1));
        var n=s.Engine.InspectNegotiations().Single();
        var answer=Broker.Quote(View(s,2,seller.Memory),n,false);
        Assert.Equal(ActionKind.CounterTrade,answer.Kind);
        Assert.Equal(limit,answer.Terms!.Quantity);
        Assert.True(answer.Terms.UnitPriceMinor>1);
        Step(s,answer,2);
        buyer.Memory.Commerce!.Bid=new("wood",2,ceiling,150,0,100);
        var response=Broker.Consider(View(s,1,buyer.Memory),s.Engine.InspectNegotiations().Single());
        Assert.Equal(agree?ActionKind.AcceptTrade:ActionKind.RejectTrade,response.Kind);
        Step(s,response);
        Assert.Equal(agree?1:0,s.Engine.Inspect().DeliveryContracts.Length);
        Assert.Null(seller.Memory.Commerce!.Bid);
    }

    [Fact]
    public void NegativeReturnAndOwnProductionPreventSale()
    {
        var s=World();
        Step(s,Card(s,price:1),2);
        Step(s,Ask(s,price:1));
        var n=s.Engine.InspectNegotiations().Single();
        var b=View(s,2,Agent(2).Memory);
        Assert.Equal(TradeReason.Cost,Broker.Quote(b,n,false).TradeReason);
        var town=Town();
        var production=View(town,1,Agent(1).Memory);
        var own=production.Lines.Single();
        // Линия и предложение относятся к одной и той же стороне в подготовленном наблюдении.
        var o=production.O;
        var item=o.Resources.First(r=>r.Stock>0 && Execution.Manual(o,r)).ItemId;
        var shop=o.Buildings.Single(f=>f.Kind==BuildingKind.Shop);
        var self=new Business(o with {Retail=o.Retail! with {Cards=[new(1,shop.Id.Value,shop.Position,item,new(100,10,120,OrderMode.Preorder))]},
            ProvincialProgram=null},production.Settings,production.Memory);
        self.Lines[0]=own with {Recipe=own.Recipe with {Inputs=[new(item,3)]},Price=50000,Buyers=10,Held=0,
            Workshop=own.Workshop with {Enabled=true,BatchId=0}};
        var terms=n.Current.Terms with {Seller=new(1),Buyer=new(2),ItemId=item};
        Assert.Equal(TradeReason.OwnUse,Broker.Quote(self,n with {Revisions=[n.Current with {Terms=terms}]},false).TradeReason);
    }

    [Fact]
    public void ActualSupplierPacksDeliversAndRemembersAcrossControllerRestore()
    {
        var s=World();
        var seller=Agent(2);
        Step(s,Card(s),2);
        Step(s,Ask(s));
        var actions=new List<ActionKind>();
        CommandResult[] feedback=[];
        for (int tick=0;tick<80;tick++)
        {
            var decision=seller.Decide(s.Engine.ObserveController(new(2),true),[..feedback]);
            string? id=null;
            if (decision.Actions.FirstOrDefault() is {} a)
            {
                id=s.Send(new(2),a);
                actions.Add(a.Kind);
                seller.CommandSubmitted(id);
                seller=EntrepreneurController.Restore(seller.Capture());
            }
            s.Step();
            feedback=id==null?[]:[s.Engine.Result(id)!];
            if (s.Engine.Inspect().DeliveryContracts.Any(d=>d.ClosedTick!=null)) break;
        }
        seller.Memory.Commerce!.Observe(s.Engine.ObserveController(new(2)));
        Assert.Contains(ActionKind.Harvest,actions);
        Assert.Contains(ActionKind.PackDelivery,actions);
        Assert.Contains(ActionKind.DeliverContract,actions);
        var restored=EntrepreneurController.Restore(seller.Capture());
        Assert.Equal(400,restored.Memory.Commerce!.Contacts.Single(x=>x.Result=="Fulfilled").Paid);
        Assert.Empty(Agent(2).Memory.Commerce!.Contacts);
    }
}
