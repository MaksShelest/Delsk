using Simulation.Core;
using Simulation.Developer;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

// Направленный стенд. Меняем только начальную квалификацию владельца.
// Уровни, оснастку и компоненты оплачиваем обычными командами из тестовой кассы.
public sealed class IndustrialTrial
{
    [Fact]
    public void PaidUpgradeAndOutput()
    {
        string mode=Environment.GetEnvironmentVariable("DELSK_PROGRESS_CASE")??"woodworking:2:1:assemble_furniture";
        if(mode is "independent" or "linked" or "porter" or "upgraded" or "manual")
        {
            LivingScenarios.RunCost(mode,true);
            return;
        }
        if(mode=="partner")
        {
            IntegratedKitTests.Partner(IntegratedSupplyTests.Prepared(IndustrialProgressionTests.Profile()),"V12","kit-17");
            return;
        }
        if(mode=="local")
        {
            var city=new GameSession(new(Start(level:1,economy:IndustrialProgressionTests.Profile())));
            Produce(city,2,"grain",8,"mill_flour");
            Do(city,new(ActionKind.OfferWholesale,Building:new(102),ItemId:"flour",UnitPriceMinor:200,
                Quantity:8,Wholesale:new(0,1,1000)),2);
            Do(city,new(ActionKind.BuyLogistics,Enterprise:new(101)));
            Do(city,new(ActionKind.SetSupplyPolicy,Enterprise:new(101),Mandate:new(100000,10000,3000,Capital:true){Planned=true}));
            Do(city,new(ActionKind.SetProductionEnabled,Enterprise:new(101),Enabled:true));
            Until(city,()=>Line(city).CompletedBatches>0);
            Assert.Contains(city.Engine.Ledger(),x=>x.Reason=="WholesalePayment");
            Assert.DoesNotContain(city.Engine.EventsSince(0),x=>x.Type=="ImportPurchased" && x.ActorId?.Value==1 && x.ItemId=="flour");
            LivingScenarios.Measure("17-local",city,0,1,2);
            return;
        }
        var args=mode.Split(':');
        string sector=args[0];
        int goal=int.Parse(args[1]), technology=int.Parse(args[2]);
        var profile=IndustrialProgressionTests.Profile(args.Length>4?int.Parse(args[4]):4);
        var d=Start(sector,1,economy:profile);
        var session=new GameSession(new(d));
        using(var setup=new DeveloperTools(session,new(1))) setup.IndustryExperience(new(1),sector,40000);
        var s=Resume(session);
        Assert.Equal(session.Engine.ComputeStateHash(),s.Engine.ComputeStateHash());
        var e=Line(s);
        var home=Inventory(s,e.InputId).Position;
        long Cash()=>s.Engine.Observe(new(1)).Account.BalanceMinor;
        var stages=new List<object>();
        long start=Cash();
        var type=d.BuildingTypes!.First(t=>t.Id==sector);
        foreach(var l in type.Levels.Where(x=>x.Level>1 && x.Level<=goal))
        {
            long payment=Cash();
            foreach(var x in l.Materials) Import(s,e.InputId,x.ItemId,x.Quantity);
            Move(s,home);
            long previous=Cash();
            Do(s,new(ActionKind.UpgradeBuilding,Building:new(e.Id.Value),Quantity:l.Level));
            Assert.Equal(previous-l.PriceMinor,Cash());
            Until(s,()=>Line(s).Level==l.Level);
            stages.Add(new {l.Level,l.Materials,l.PriceMinor,paid=payment-Cash(),s.Engine.Tick});
        }
        foreach(var tech in d.Economy!.ProductionContent!.Modernizations.Where(x=>x.Version<=technology))
        {
            long payment=Cash();
            foreach(var x in tech.Materials) Import(s,e.InputId,x.ItemId,x.Quantity);
            Move(s,home);
            long previous=Cash();
            Do(s,new(ActionKind.ModernizeWorkshop,Enterprise:e.Id,Quantity:tech.Version));
            Assert.Equal(previous-tech.PriceMinor,Cash());
            Until(s,()=>s.Engine.ProductionContentOf(new(1))!.Projects.Length==0);
            stages.Add(new {tech.Version,tech.Materials,tech.PriceMinor,paid=payment-Cash(),s.Engine.Tick});
        }
        long setupCost=start-Cash();
        var stagesStart=s.Engine.Tick;
        foreach(var id in args[3].Split('+'))
        {
            var r=d.Recipes.First(x=>x.Id==id);
            if(Line(s).RecipeId!=id)Do(s,new(ActionKind.SetRecipe,Enterprise:e.Id,RecipeId:id));
            long before=Cash();
            long time=s.Engine.Tick;
            foreach(var x in r.Ingredients)
            {
                long own=Math.Min(Count(s,e.OutputId,x.ItemId),x.Quantity);
                if(own>0)
                {
                    Move(s,home);
                    Do(s,new(ActionKind.Transfer,Source:e.OutputId,Destination:Carrier(s),ItemId:x.ItemId,Quantity:own));
                    Idle(s);
                    Put(s,e.InputId,x.ItemId,own);
                }
                Import(s,e.InputId,x.ItemId,x.Quantity-own);
            }
            long ready=s.Engine.Tick, raw=before-Cash(), completed=Line(s).CompletedBatches;
            long old=Count(s,e.OutputId,r.OutputItem);
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:true));
            Until(s,()=>Line(s).CompletedBatches>completed,1200);
            long finish=s.Engine.Tick;
            Assert.Equal(old+r.OutputQuantity,Count(s,e.OutputId,r.OutputItem));
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:false));
            stages.Add(new {id,time,ready,finish,raw,paid=before-Cash(),r.OutputItem,r.OutputQuantity,
                full=d.Economy.Workshops!.BatchTicks(r,Line(s).Level)});
        }
        var last=d.Recipes.First(x=>x.Id==Line(s).RecipeId);
        long operation=start-setupCost-Cash();
        var sale=Shop(s);
        bool tender=args.Length>5 && args[5]=="capital";
        if(!tender)Do(s,new(ActionKind.SetShelf,Building:sale.Id,ItemId:last.OutputItem,Enabled:true,
            UnitPriceMinor:d.Items.First(x=>x.Id==last.OutputItem).BasePriceMinor));
        Move(s,home);
        Do(s,new(ActionKind.Transfer,Source:e.OutputId,Destination:Carrier(s),ItemId:last.OutputItem,Quantity:last.OutputQuantity));
        Idle(s);
        long placed=0;
        if(tender)
        {
            Move(s,d.CapitalDemand!.Terminal);
            long? Offer()=>s.Engine.Observe(new(1)).CapitalOffers
                .FirstOrDefault(o=>o.ItemId==last.OutputItem && o.RemainingQuantity>0)?.Id;
            Until(s,()=>Offer()!=null,2400);
            long before=Cash();
            Do(s,new(ActionKind.SellAvailableToCapital,OfferId:Offer()!.Value,ItemId:last.OutputItem,Quantity:1));
            Until(s,()=>Cash()>before);
        }
        else
        {
            var store=Inventory(s,sale.InputId);
            placed=Math.Min(last.OutputQuantity,(store.Capacity-store.OccupiedVolume)/d.Items.Single(i=>i.Id==last.OutputItem).UnitVolume);
            Assert.True(placed>0);
            Put(s,sale.InputId,last.OutputItem,placed);
            s.AdvanceTo(s.Engine.Tick+1200);
        }
        var paidEvents=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1 &&
            x.Type==(tender?"CapitalSaleSettled":"ShelfSale") && x.Quantity>0).ToArray();
        if(tender)Assert.Equal(1,Assert.Single(paidEvents).Quantity);
        var copy=Resume(s);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Write("plant-"+mode.Replace(':','-'),new {mode,initial=session.Engine.ComputeStateHash(),start,stagesStart,
            setupCost,operation,stages,placed,paidEvents,end=Cash(),s.Engine.Tick,hash=s.Engine.ComputeStateHash(),commands=s.CommandTape});
    }
}
