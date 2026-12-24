using System.Text.Json;
using Simulation.Core;
using Simulation.Developer;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.StorageC1Tests;

namespace Simulation.Tests;

// Контролируемый запуск. Мир и склады настоящие, изменены только условия старта и опыт.
public sealed class PreparedCommerceTests
{
    private static ScenarioDefinition Plants(int seed,params string[] sectors)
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

    private static EnterpriseView Line(GameSession s,int actor) => s.Engine.Observe(new(actor)).OwnEnterprises.Single();

    private static void Save(string name,object value)
    {
        if(Environment.GetEnvironmentVariable("DELSK_E6710") is {} path)
            File.WriteAllText(Path.Combine(path,name+".json"),JsonSerializer.Serialize(value,SimulationJson.Options)+"\n");
    }

    private static void Act(GameSession s,int actor,GameAction action)
    {
        var cmd=s.Send(new(actor),action);
        s.Step();
        var result=s.Engine.Result(cmd)!;
        Assert.True(result.Status==ResultStatus.Accepted,$"{action.Kind} {action.ItemId} {result.ReasonCode} t={s.Engine.Tick}");
        Idle(s,actor);
    }

    private static object Manufacture(GameSession s,int actor,string sector,string item,int batches)
    {
        var d=s.Engine.Configuration();
        var recipe=d.Recipes.Single(r=>r.OutputItem==item && !r.Id.Contains("_v",StringComparison.Ordinal));
        var target=Line(s,actor);
        var change=new GameAction(ActionKind.SetRecipe,Enterprise:target.Id,RecipeId:recipe.Id);
        if (item is "prochip" or "drive") Step(s,change,actor,false);
        using(var tools=new DeveloperTools(s,new(1))) tools.IndustryExperience(new(actor),sector,3000);
        Act(s,actor,change);
        var terminal=d.CapitalDemand!.Terminal;
        var home=Inventory(s,target.InputId).Position;
        long start=s.Engine.Tick;
        long waiting=0;
        foreach(var m in recipe.Ingredients)
        {
            long quantity=m.Quantity*batches;
            while(true)
            {
                var supply=s.Engine.ProductionContentOf(new(actor))!.Imports.Single(p=>p.ItemId==m.ItemId);
                if (supply.Remaining>=quantity && supply.NextRefreshTick>s.Engine.Tick+1) break;
                waiting+=supply.NextRefreshTick-s.Engine.Tick;
                Assert.InRange(waiting,1,3000);
                s.AdvanceTo(supply.NextRefreshTick);
            }
            Act(s,actor,new(ActionKind.BuyImport,ItemId:m.ItemId,Quantity:quantity));
            var pickup=s.Engine.ProductionContentOf(new(actor))!.Pickup!.Value;
            var bag=Inventory(s,Carrier(s,actor));
            long capacity=bag.Capacity/d.Items.Single(i=>i.Id==m.ItemId).UnitVolume;
            Assert.True(capacity>0);
            while(quantity>0)
            {
                long load=Math.Min(capacity,quantity);
                if (s.Engine.Observe(new(actor)).Participant.Position!=terminal)
                    Act(s,actor,new(ActionKind.MoveTo,Target:terminal));
                Act(s,actor,PlayerDesk.Transfer(pickup.Value,bag.Id.Value,m.ItemId,load));
                Act(s,actor,new(ActionKind.MoveTo,Target:home));
                Act(s,actor,PlayerDesk.Transfer(bag.Id.Value,target.InputId.Value,m.ItemId,load));
                quantity-=load;
            }
        }
        long ready=s.Engine.Tick;
        Act(s,actor,new(ActionKind.SetProductionEnabled,Enterprise:target.Id,Enabled:true));
        int maxCrew=0;
        var ticks=new Dictionary<string,int>();
        while (Line(s,actor).CompletedBatches<batches && s.Engine.Tick<ready+600)
        {
            var line=Line(s,actor);
            maxCrew=Math.Max(maxCrew,line.Staff);
            ticks[line.ReasonCode]=ticks.GetValueOrDefault(line.ReasonCode)+1;
            s.Step();
        }
        long end=s.Engine.Tick;
        var last=Line(s,actor);
        Assert.True(last.CompletedBatches==batches,$"{item} {last.ReasonCode} staff={maxCrew} t={end}");
        Act(s,actor,new(ActionKind.SetProductionEnabled,Enterprise:target.Id,Enabled:false));
        long output=recipe.OutputQuantity*batches;
        Act(s,actor,PlayerDesk.Transfer(target.OutputId.Value,Carrier(s,actor).Value,item,output));
        Act(s,actor,new(ActionKind.MoveTo,Target:terminal));
        long arrival=s.Engine.Tick;
        return new {actor,sector,item,batches,output,start,ready,end,arrival,waiting,maxCrew,ticks,last.EnergyPaidMinor,
            recipe.RequiredStaff,recipe.FullStaffTicks,home,terminal};
    }

    // Более длинная исследовательская часть запускается при запросе выгрузки.
    private static void OtherSectors(int seed)
    {
        string[] sectors=["food","woodworking","dairy","metallurgy","materials","chemical"];
        string[] items=["bread","plank","cheese","steel","glass","plastic"];
        var s=new GameSession(new(Plants(seed,sectors)));
        var lines=sectors.Select((sector,i)=>Manufacture(s,i+1,sector,items[i],1)).ToArray();
        long open=s.Engine.Tick;
        // К одной дате все шесть продавцов привезли товар. Продажа только по открытой заявке.
        for(int window=0;window<6;window++)
        {
            if (window!=0) s.AdvanceTo((s.Engine.Tick/200+1)*200);
            for (int i=0;i<items.Length;i++)
            {
                long n=Inventory(s,Carrier(s,i+1)).Stock.SingleOrDefault(x=>x.ItemId==items[i])?.Quantity ?? 0;
                if (n==0) continue;
                var order=s.Engine.Observe(new(i+1)).CapitalOffers.FirstOrDefault(o=>o.ItemId==items[i] &&
                    o.RemainingQuantity>0 && o.ExpiresAtTick>s.Engine.Tick+1);
                if(order!=null) Act(s,i+1,PlayerDesk.Sell(order.Id,items[i],n));
            }
        }
        s.AdvanceTo(s.Engine.Tick+50);
        var journal=s.Engine.Ledger();
        var actors=items.Select((item,i)=>
        {
            var owner=s.Engine.Observe(new(i+1));
            var account=owner.Participant.AccountId;
            var sales=s.Engine.Inspect().Settlements.Where(r=>r.ItemId==item && r.Accepted>0);
            return new {item,Final=owner.Account.BalanceMinor,
                Expenses=journal.Where(l=>l.DebitAccount==account).GroupBy(l=>l.Reason).ToDictionary(g=>g.Key,g=>g.Sum(l=>l.AmountMinor)),
                Income=journal.Where(l=>l.CreditAccount==account).GroupBy(l=>l.Reason).ToDictionary(g=>g.Key,g=>g.Sum(l=>l.AmountMinor)),
                Sold=sales.Sum(r=>r.Accepted),First=sales.Min(r=>(long?)r.Tick),
                Orders=s.Engine.Inspect().CapitalDemand!.Orders.Count(r=>r.Definition.ItemId==item && r.ExpiresAtTick>open)};
        });
        Save($"sectors-{seed}",new {seed,open,lines,actors,Tick=s.Engine.Tick,Hash=s.Engine.ComputeStateHash()});
    }

    [Theory]
    [InlineData(42)]
    [InlineData(100)]
    [InlineData(101)]
    public void TwoPreparedProducersSupplyTheSameKit(int seed)
    {
        var d=Plants(seed,"electronics","machinery");
        var s=new GameSession(new(d));
        var lines=new[]{Manufacture(s,1,"electronics","prochip",2),Manufacture(s,2,"machinery","drive",2)};
        s.AdvanceTo((s.Engine.Tick/1000+1)*1000);
        long id=s.Engine.RetailOf(new(1))!.Kit!.Id;
        foreach(int i in new[]{1,2}) Act(s,i,PlayerDesk.JoinKit(id));
        Act(s,1,PlayerDesk.DeliverKit(id,"prochip",2));
        var partial=CheckpointStore.Decode(CheckpointStore.Encode(s));
        Act(s,2,PlayerDesk.DeliverKit(id,"drive",2));
        Assert.Equal(300000,s.Engine.Ledger().Where(l=>l.Reason=="KitPayment").Sum(l=>l.AmountMinor));
        Act(partial,1,PlayerDesk.JoinKit(id,true));
        Act(partial,2,PlayerDesk.JoinKit(id,true));
        Assert.DoesNotContain(partial.Engine.Ledger(),l=>l.Reason=="KitPayment");
        Assert.All(s.Engine.ResearchModifications,m=>Assert.DoesNotContain(m.Kind,new[]{"Money","Stock"}));
        var journal=s.Engine.Ledger();
        var actors=new[]{1,2}.Select(i=>
        {
            var account=s.Engine.Observe(new(i)).Participant.AccountId;
            var expenses=journal.Where(l=>l.DebitAccount==account).GroupBy(l=>l.Reason).ToDictionary(g=>g.Key,g=>g.Sum(l=>l.AmountMinor));
            var income=journal.Where(l=>l.CreditAccount==account).GroupBy(l=>l.Reason).ToDictionary(g=>g.Key,g=>g.Sum(l=>l.AmountMinor));
            return new { Actor=i,expenses,income,Final=s.Engine.Observe(new(i)).Account.BalanceMinor,
                Partial=partial.Engine.Observe(new(i)).Account.BalanceMinor };
        });
        if (Environment.GetEnvironmentVariable("DELSK_E6710")!=null) OtherSectors(seed);
        Save($"kit-{seed}",new {seed,lines,actors,Tick=s.Engine.Tick,Hash=s.Engine.ComputeStateHash(),
            PartialHash=partial.Engine.ComputeStateHash(),Changes=s.Engine.ResearchModifications,
            Imports=s.Engine.EventsSince(0).Where(e=>e.Type=="ImportPurchased").Select(e=>new {e.Tick,e.ItemId,e.Quantity,e.AmountMinor})});
    }
}
