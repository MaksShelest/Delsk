using Simulation.Core;

namespace Agents.Algorithmic;

internal readonly record struct BatchQuote(long Revenue,long Inputs,long Processing,long Packing,long Service,
    long Tax,long Transport,long Duration)
{
    internal long Cost => Inputs+Processing+Packing+Service+Tax+Transport;
    internal long Margin => Revenue-Cost;
}

// Смета в сотых. Оценка потребления своего запаса не создаёт списания денег.
internal static class Economics
{
    internal static long Tax(Business b,long gross,bool business=false) =>
        b.O.Economics?.Industry?.TaxOn(gross,b.O.Retail?.TaxCarry??0,business).Tax??0;

    internal static long Ask(Business b,long net,long quantity)
    {
        var policy=b.O.Economics?.Industry;
        if (policy?.City?.BusinessTax==null)
            return Flow.Ceil(Flow.Ceil(net*100,100-(policy?.CommercialRate??0)),quantity);
        long gross=policy.GrossFor(net,b.O.Retail?.TaxCarry??0,true);
        return gross==long.MaxValue ? 1000000001 : Flow.Ceil(gross,quantity);
    }

    internal static long Payroll(Business b,long wage,long staff,long ticks) =>
        b.Plan!=null && b.O.Economics?.Workshops is { CyclePercent:not null } rules
            ? rules.ProductionPayroll(Math.Max(1,wage),staff*ticks)
            : WorkshopRules.Payroll(b.O.Economics?.Workshops,Math.Max(1,wage),staff*ticks);

    internal static long TransportPay(Business b,long wage,long staff,long ticks) =>
        b.Plan!=null && b.O.Economics?.Workshops is { CyclePercent:not null } rules
            ? Flow.Ceil(WorkshopRules.MarketRate(rules,EmploymentRole.Logistics,Math.Max(1,wage))*staff*ticks,100)
            : WorkshopRules.Payroll(b.O.Economics?.Workshops,Math.Max(1,wage),staff*ticks);

    internal static BatchQuote Quote(Business b,RecipeDefinition r,long wage,int level,long revenue,
        long inputs,long transport,long ownerTicks)
    {
        long processing=Payroll(b,wage,r.RequiredStaff,r.FullStaffTicks)+r.EnergyPerBatchMinor;
        var rules=b.O.Economics?.Industry;
        int per=rules?.PerBox(r.OutputItem,level)??0;
        long packing=per>0?Flow.Ceil(r.OutputQuantity*b.Base("box"),per):0;
        long service=rules==null?0:checked((long)((Int128)IndustrialRules.Upkeep(level)
            .Sum(i=>b.Base(i.ItemId)*i.Quantity)*r.FullStaffTicks*180*rules.PlantUse/10000000));
        if (b.Stage>0 && rules?.Supply is {} supply)
            service=Flow.Ceil(IndustrialRules.Upkeep(level).Sum(i=>b.Base(i.ItemId)*i.Quantity)*r.FullStaffTicks,supply.ServiceTicks);
        return new(revenue,inputs,processing,packing,service,Tax(b,revenue),transport,r.FullStaffTicks+ownerTicks);
    }

    // Одна реализуемая партия. Комплект со своего склада имеет альтернативную стоимость.
    // Ручная добыча отнимает время, но не требует вымышленного платежа.
    internal static BatchQuote? Recipe(Business b,Line l,RecipeDefinition r,long price,CapitalOfferView? bid)
    {
        long inputs=0, time=0;
        foreach (var part in r.Ingredients)
        {
            long q=part.Quantity;
            long here=Math.Min(q,Business.Free(l.Input,part.ItemId));
            inputs+=here*b.Base(part.ItemId);
            q-=here;
            if (q==0) continue;
            var store=b.O.Inventories.Where(i=>i.Id!=l.Input.Id && Business.Free(i,part.ItemId)>=q &&
                !b.O.OwnLogistics.Any(s=>s.CargoInventory==i.Id))
                .OrderBy(x=>x.Id.Value).MinBy(x=>b.Travel(l.Input.Position,x.Position));
            long volume=q*b.Volume(part.ItemId);
            if (volume>b.Bag.Capacity) return null;
            if (store!=null)
            {
                inputs+=q*b.Base(part.ItemId);
                time+=2*b.Travel(l.Input.Position,store.Position)+2*Flow.Handling(b,volume);
            }
            else
            {
                var site=b.O.Resources.Where(x=>x.ItemId==part.ItemId && x.Stock-x.Reserved>=q && Execution.Manual(b.O,x))
                    .MinBy(x=>b.Travel(l.Input.Position,x.Position));
                if (site==null) return null;
                time+=2*b.Travel(l.Input.Position,site.Position)+q*b.O.Map.HarvestTicksPerUnit+Flow.Handling(b,volume);
            }
        }
        if (bid!=null)
        {
            time+=b.Travel(l.Output.Position,bid.Position)+Flow.Handling(b,r.OutputQuantity*b.Volume(r.OutputItem));
            if (time>=1000000 || bid.ExpiresAtTick<=b.Tick+time+r.FullStaffTicks) return null;
            price=bid.UnitPriceMinor;
        }
        long confirmed=bid?.RemainingQuantity??(b.O.ProvincialProgram is {Status:"Open"} ? r.OutputQuantity : 0);
        long units=Math.Min(r.OutputQuantity,confirmed);
        return Quote(b,r,b.Settings.BaseWageMinor,l.Plant.Level,units*price,inputs,0,time);
    }

    internal static long Commissioning(Business b,Proposal p,GameAction[] steps,long setup)
    {
        // Для добывающей машины Resources.Yield уже сократил число циклов на ввод.
        if (p.Goal=="BuyMachine") return 0;
        if (p.Model!="" && b.O.Fleet is {} f && !f.Stock.Any(v=>v.ModelId==p.Model))
            return setup+Math.Max(0,f.NextSupplyTick-b.Tick);
        long id=p.Goal=="UpgradeShop"?steps[^1].Building.Value:p.Plant;
        var building=b.O.Buildings.FirstOrDefault(x=>x.Id.Value==id);
        if (building==null) return setup;
        var type=b.O.BuildingTypes.First(t=>t.Id==building.TypeId);
        return setup+(p.Goal switch
        {
            "ExpandEnterprise" or "UpgradeShop"=>type.Levels.FirstOrDefault(x=>x.Level==building.Level+1)?.ConstructionTicks??0,
            "OutfitWorkshop"=>type.WorkshopOutfit?.Ticks??0,
            _=>0
        });
    }

    // Смета входа и эксплуатации уже включена в предложение. Цена покупки и риск
    // списываются в Options один раз. Не кредитуем проект за свободные тики.
    internal static long InvestmentBenefit(Proposal p,long delay) =>
        p.Horizon<=delay ? 0 : checked((long)((Int128)p.Benefit*(p.Horizon-delay)/p.Horizon));
}
