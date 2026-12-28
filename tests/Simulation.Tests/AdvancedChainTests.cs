using Simulation.Core;
using Simulation.Hosting;
using Xunit;
using static Simulation.Tests.SupplyTests;
using static Simulation.Tests.StorageC1Tests;
using static Simulation.Tests.FreeTradeTests;

namespace Simulation.Tests;

// Цены, запасы терминала и спрос из мира. Подготовлены только участок,
// корпус I, кошелёк и вместимость носильщика из SupplyTests.Start.
public sealed class AdvancedChainTests
{
    [Theory]
    [InlineData("electronics",false,false,false)]
    [InlineData("electronics",true,true,false)]
    [InlineData("electronics",true,false,false)]
    [InlineData("machinery",false,false,false)]
    [InlineData("machinery",false,true,false)]
    [InlineData("electronics",true,false,true)]
    [InlineData("machinery",false,false,true)]
    public void PracticeAndPaidSalesAreDifferentSourcesOfExperience(string sector,bool trial,bool balanced,bool stable)
    {
        var control=VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var profile=stable?StableCityEconomy.Create(control):balanced?BalancedCityEconomy.Create(control):GrowingCityEconomy.Create(control);
        var d=Start(sector,1,economy:profile,cityTrial:new(){ElectronicPractice=trial && !stable},npcCount:10);
        var s=new GameSession(new(d));
        var e=Line(s);
        var home=Inventory(s,e.InputId).Position;
        var stages=new List<object>();
        long Cash()=>s.Engine.Observe(new(1)).Account.BalanceMinor;
        long Xp()=>s.Engine.DevelopmentOf(new(1))!.Experience.Single(x=>x.Industry==sector).Total;
        Assert.Equal(0,Xp());
        long first=Cash();
        void Mark(string step)=>stages.Add(new {step,s.Engine.Tick,cash=Cash(),experience=Xp(),level=Line(s).Level});
        void Carry(string item,long q)
        {
            Move(s,home);
            Do(s,new(ActionKind.Transfer,Source:e.OutputId,Destination:Carrier(s),ItemId:item,Quantity:q));
            Idle(s);
        }
        void Upgrade(int level)
        {
            var next=d.BuildingTypes!.Single(t=>t.Id==sector).Levels.Single(x=>x.Level==level);
            foreach(var x in next.Materials) Import(s,e.InputId,x.ItemId,x.Quantity);
            Move(s,home);
            Do(s,new(ActionKind.UpgradeBuilding,Building:new(e.Id.Value),Quantity:level));
            Until(s,()=>Line(s).Level==level);
            Mark("level"+level);
        }
        void Run(string recipe,int n)
        {
            var r=d.Recipes.Single(x=>x.Id==recipe);
            if(Line(s).RecipeId!=recipe)Do(s,new(ActionKind.SetRecipe,Enterprise:e.Id,RecipeId:recipe));
            foreach(var x in r.Ingredients)
            {
                long q=x.Quantity*n;
                if(x.ItemId is "motor" or "board" or "chip" or "spare" or "controller")
                {
                    long limit=Inventory(s,Carrier(s)).Capacity/d.Items.Single(i=>i.Id==x.ItemId).UnitVolume;
                    Assert.True(limit>0);
                    while(q>0)
                    {
                        long carried=Math.Min(q,limit);
                        Carry(x.ItemId,carried);
                        Put(s,e.InputId,x.ItemId,carried);
                        q-=carried;
                    }
                }
                else Import(s,e.InputId,x.ItemId,q);
            }
            long target=Line(s).CompletedBatches+n;
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:true));
            Until(s,()=>Line(s).CompletedBatches>=target,16000);
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:e.Id,Enabled:false));
            Mark(recipe);
        }
        void Sell(string item,int n)
        {
            Carry(item,n);
            Move(s,d.CapitalDemand!.Terminal);
            for(int j=0;j<n;j++)
            {
                long? Offer()=>s.Engine.Observe(new(1)).CapitalOffers.FirstOrDefault(o=>o.ItemId==item &&
                    o.RemainingQuantity>o.RequestedQuantity && (o.CutoffTick??long.MaxValue)>s.Engine.Tick+2)?.Id;
                Until(s,()=>Offer()!=null,4500);
                long before=Cash();
                Do(s,new(ActionKind.SellAvailableToCapital,OfferId:Offer()!.Value,ItemId:item,Quantity:1));
                Until(s,()=>Cash()>before);
            }
            Mark("sale-"+item);
        }
        Import(s,e.InputId,"box",8);
        Import(s,e.InputId,"plank",8);
        bool practice=balanced || stable;
        if(sector=="electronics")
        {
            Run("make_chip",practice?5:17);
            Assert.Equal(trial?1000:600,Xp());
            if(!trial)
            {
                Assert.False(d.Economy!.Development!.CanConstructLevel(sector,2,Xp()));
                Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
                return;
            }
            Upgrade(2);
            // Материал для обслуживания II уровня расходуется до следующей стройки.
            Import(s,e.InputId,"steel",6);
            Import(s,e.InputId,"plank",8);
            Run("make_board",practice?3:25);
            Assert.Equal(4000,Xp());
            Upgrade(3);
            // Из 100 плат оставляем семь, две пойдут в конечное изделие.
            foreach(string item in new[]{"plank","steel","lubricant","box"})
                Import(s,e.InputId,item,24);
            Run("make_controller",practice?5:93);
            Assert.Equal(14000,Xp());
            Assert.DoesNotContain(s.Engine.InspectDevelopment()!.Grants,g=>g.Source=="Paid" && g.Owner==1);
            Upgrade(4);
            Run("make_electronics",1);
            Sell("electronics",1);
        }
        else if(practice)
        {
            Run("assemble_motor",3);
            Assert.Equal(1000,Xp());
            Upgrade(2);
            Import(s,e.InputId,"plank",8);
            Import(s,e.InputId,"steel",6);
            Run("assemble_conveyor",2);
            Assert.Equal(4000,Xp());
            Upgrade(3);
            Run("make_spare",1);
            Run("assemble_drive",1);
            Sell("drive",1);
        }
        else
        {
            Run("assemble_motor",4);
            Assert.Equal(600,Xp());
            Assert.False(d.Economy!.Development!.CanConstructLevel(sector,2,Xp()));
            Sell("motor",2);
            Assert.True(d.Economy.Development.CanConstructLevel(sector,2,Xp()));
            Upgrade(2);
            Run("assemble_conveyor",1);
            Sell("conveyor",1);
            // Дальняя часть стенда нужна только при пересчёте экономики.
            if(Environment.GetEnvironmentVariable("DELSK_CHAIN_DRIVE")=="1")
            {
                Import(s,e.InputId,"plank",12);
                Import(s,e.InputId,"steel",10);
                Run("assemble_motor",5);
                Run("assemble_conveyor",6);
                for(int sale=0;sale<6;sale++) Sell("conveyor",1);
                Assert.True(Xp()>=4000);
                Upgrade(3);
                Import(s,e.InputId,"steel",5);
                Import(s,e.InputId,"lubricant",5);
                Run("make_spare",1);
                Run("assemble_drive",1);
                Sell("drive",1);
            }
        }
        var sales=s.Engine.EventsSince(0).Where(x=>x.ActorId?.Value==1 && x.Type=="CapitalSaleSettled").ToArray();
        Assert.NotEmpty(sales);
        Assert.True(sales.All(x=>x.AmountMinor>0));
        s.Engine.ValidateInvariants();
        var copy=Resume(s);
        Assert.Equal(s.Engine.ComputeStateHash(),copy.Engine.ComputeStateHash());
        Assert.Empty(s.Engine.ResearchModifications);
        Write((stable?"stable-":balanced?"p5-":"chain-")+sector,new {first,stages,sales,end=Cash(),s.Engine.Tick,hash=s.Engine.ComputeStateHash()});
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    public void TwoMatureLinesReceiveMoneyOnlyForCompletedKit(bool balanced,bool stable)
    {
        var control=VNextI6C8DBalanceProfile.ForOrdinaryMap(MobileEquipmentI4Tests.Profile());
        var profile=stable?StableCityEconomy.Create(control):balanced?BalancedCityEconomy.Create(control):GrowingCityEconomy.Create(control);
        var d=OrdinaryNewGame.Resolve(OrdinaryNewGameTests.Map(PlayMaps.LongTractV3),profile,
            new(9,Seed:42,CommerceVersion:1,PreparedSupply:true),vnextBalance:MapDesignTests.Balance()).Scenario;
        d=d with {Elections=d.Elections! with {PauseForBallots=false},
            Participants=[..d.Participants.Select(p=>p with {CashMinor=2500000})]};
        var s=new GameSession(new(d));
        long[] Money()=>[s.Engine.Observe(new(8)).Account.BalanceMinor,s.Engine.Observe(new(4)).Account.BalanceMinor];
        long[] first=Money();
        int drives=balanced?3:2;
        void Run(int actor,string recipe,int n)
        {
            var plant=Line(s,actor);
            var r=d.Recipes.Single(x=>x.Id==recipe);
            Do(s,new(ActionKind.SetRecipe,Enterprise:plant.Id,RecipeId:recipe),actor);
            foreach(var m in r.Ingredients)
                if(m.ItemId!="spare") Import(s,plant.InputId,m.ItemId,n*m.Quantity,actor);
            long start=Line(s,actor).CompletedBatches;
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:true),actor);
            Until(s,()=>Line(s,actor).CompletedBatches==start+n,1000);
            Do(s,new(ActionKind.SetProductionEnabled,Enterprise:plant.Id,Enabled:false),actor);
            Move(s,Inventory(s,plant.OutputId).Position,actor);
            Do(s,new(ActionKind.Transfer,Source:plant.OutputId,Destination:Carrier(s,actor),ItemId:r.OutputItem,Quantity:2),actor);
            Idle(s,actor);
            if(r.OutputItem=="spare")
            {
                Put(s,plant.InputId,"spare",2,actor);
                if (balanced)
                {
                    Do(s,new(ActionKind.Transfer,Source:plant.OutputId,Destination:Carrier(s,actor),ItemId:"spare",Quantity:1),actor);
                    Idle(s,actor);
                    Put(s,plant.InputId,"spare",1,actor);
                }
            }
            else Move(s,d.CapitalDemand!.Terminal,actor);
        }
        Run(8,"make_prochip",2);
        Run(4,"make_spare",1);
        Run(4,"assemble_drive",drives);
        long ready=s.Engine.Tick;
        s.AdvanceTo((ready/1000+1)*1000);
        long[] before=Money();
        var kit=s.Engine.RetailOf(new(8))!.Kit!;
        Do(s,new(ActionKind.AcceptKit,ContractId:kit.Id),8);
        Do(s,new(ActionKind.DeliverKit,ContractId:kit.Id,ItemId:"prochip",Quantity:2),8);
        Assert.Equal(before,Money());
        Do(s,new(ActionKind.AcceptKit,ContractId:kit.Id),4);
        Do(s,new(ActionKind.DeliverKit,ContractId:kit.Id,ItemId:"drive",Quantity:2),4);
        if (balanced)
        {
            Assert.Equal(before,Money());
            var plant=Line(s,4);
            Move(s,Inventory(s,plant.OutputId).Position,4);
            Do(s,new(ActionKind.Transfer,Source:plant.OutputId,Destination:Carrier(s,4),ItemId:"drive",Quantity:1),4);
            Idle(s,4);
            Move(s,d.CapitalDemand!.Terminal,4);
            Do(s,new(ActionKind.DeliverKit,ContractId:kit.Id,ItemId:"drive",Quantity:1),4);
        }
        Assert.Equal(balanced?430000:300000,s.Engine.Ledger().Where(x=>x.Reason=="KitPayment").Sum(x=>x.AmountMinor));
        Assert.Equal(balanced?3:2,s.Engine.EventsSince(0).Count(x=>x.Type=="KitSale"));
        s.Engine.ValidateInvariants();
        Assert.Equal(s.Engine.ComputeStateHash(),Resume(s).Engine.ComputeStateHash());
        Write(stable?"stable-kit":balanced?"p5-kit":"chain-kit",new {first,ready,before,end=Money(),s.Engine.Tick,hash=s.Engine.ComputeStateHash()});
    }
}
