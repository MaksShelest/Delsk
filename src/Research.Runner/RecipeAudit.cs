using System.Globalization;
using Simulation.Core;
using Simulation.Hosting;

// Смета непрерывной серии на исправной линии. Спрос, путь и смена снабженцев —
// явные предпосылки, не источник средств, товаров или опыта в симуляции.
internal static class RecipeAudit
{
    private const int Horizon = 6000;
    private const int Leg = 12;
    private static long Ceil(long n, long d) => checked((n+d-1)/d);
    private static decimal Coins(decimal minor) => Math.Round(minor/100, 5);
    private static string Payback(long capital, decimal net) =>
        net <= 0 ? "" : Math.Ceiling(capital * Horizon/net).ToString(CultureInfo.InvariantCulture);

    private sealed record Market(long Units, long Minor, long Addressable, long Paid);

    internal static int Run(WorldEconomy w, string samples, string table)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        var sample = File.ReadLines(samples).Skip(1).Select(line => line.Split(','))
            .ToDictionary(x => x[0], x => new Market(long.Parse(x[1]), long.Parse(x[2]), long.Parse(x[3]), long.Parse(x[4])));
        var items = w.Items.ToDictionary(x => x.Id);
        long Base(string item) => items[item].BasePriceMinor;
        var industry = w.Rules.Industry!;
        var supply = industry.Supply!;
        var content = w.Rules.ProductionContent!;
        var shops = w.Rules.Workshops!;
        var porters = w.Logistics;
        var recipes = w.Recipes.ToDictionary(x => x.Id);
        var links = content.Versions.ToDictionary(x => x.RecipeId);
        var imports = content.Imports.ToDictionary(x => x.ItemId,
            x => content.Trade?.DeliveredPrice(Base(x.ItemId), x, 0) ?? x.UnitPriceMinor);
        long Parts(IEnumerable<MaterialCost> parts) => parts.Sum(x => x.Quantity * Base(x.ItemId));
        long Crew(long ticks, long wage) => WorkshopRules.CrewPayroll(ticks * wage, shops.WagePercent ?? 100);
        using var output = File.CreateText(table);
        output.WriteLine("sector,building,level,technology,version,recipe,inputs,item,units,ticks,staff,source,load," +
            "raw,ownAlternative,productionPay,energy,tax,serviceFixed,serviceVariable,transport,sourcing,automationCapex," +
            "batchCost,unitCost,revenue,net,economicNet,minute,ownerMinute,workingCapital,capex,paybackTicks," +
            "technical,supplied,addressable,saleable,paidCity,limitedMinute,ownerTicks,trips,porters,observedInputs,upgrade,modernize");
        var visited = new HashSet<string>();
        foreach (var b in w.BuildingTypes.Where(b => b.Kind == BuildingKind.Production))
        foreach (var l in b.Levels)
        foreach (string id in l.UnlockedRecipes)
        {
            var r = recipes[id];
            visited.Add(id);
            var v = links[id];
            long ticks = shops.BatchTicks(r,l.Level);
            long service = Parts(IndustrialRules.Upkeep(l.Level));
            long initial = b.Levels.Where(x => x.Level <= l.Level).Sum(x => x.PriceMinor + Parts(x.Materials));
            long tech = content.Modernizations.Where(x => x.Version <= v.Version).Sum(x=>x.PriceMinor+Parts(x.Materials));
            var market = sample[r.OutputItem];
            foreach (char source in "ABCDE")
            foreach (int load in new[] {15,30,50,55,60,75,100})
            {
                long n = Math.Max(1, Horizon*load/100/ticks);
                long work = n*ticks, units = n*r.OutputQuantity;
                long raw = 0, alternative = 0, owner = 0, runs = 0, freight = 0, extraction = 0, machines = 0;
                long attainable = n;
                int observed = 0;
                var acquired = new HashSet<string>();
                // Многократные полные рейсы отдельными грузами, без пустой обратной загрузки.
                void Haul(string item,long q)
                {
                    if (q==0) return;
                    long size = items[item].UnitVolume;
                    long per = porters.CargoCapacity/size;
                    if (per==0) { attainable=0; return; }
                    long trips = Ceil(q,per);
                    runs+=trips;
                    long handling = q/per*Ceil(per*size,w.Rules.Handling!.WorkerVolumePerTick)
                        + Ceil(q%per*size,w.Rules.Handling.WorkerVolumePerTick);
                    freight+=2*(trips*Leg*porters.MoveTicksPerCell+handling);
                }
                foreach (var x in r.Ingredients)
                {
                    string item=x.ItemId;
                    long q=x.Quantity*n;
                    var m=sample[item];
                    long local=m.Units>0 ? (m.Minor+m.Units/2)/m.Units : Base(item);
                    var eq=w.EquipmentTypes.FirstOrDefault(e=>e.Accepts(item));
                    if (source=='A' && eq!=null)
                    {
                        var e=eq.Levels[0].ForResource(item);
                        long harvest=Ceil(q,e.CycleQuantity)*e.CycleTicks;
                        if(acquired.Add(eq.Id)) machines+=e.PriceMinor;
                        long expense=Crew(harvest*e.MinimumCrew,e.WageMinor)
                            + Ceil((Base("lubricant")+Base("spare"))*harvest*industry.MineUse,industry.MachineTicks*100L);
                        extraction+=expense;
                        alternative+=Math.Max(0,q*Base(item)-expense);
                        attainable=Math.Min(attainable,Horizon/e.CycleTicks*e.CycleQuantity/x.Quantity);
                    }
                    else
                    {
                        long bought=source switch { 'D'=>q,'E'=>q/2,_=>0 };
                        raw+=bought*imports[item]+(q-bought)*(source is 'C' or 'E'?local:Base(item));
                        if(m.Units>0 && source is 'C' or 'E') observed++;
                        if(source=='D')
                        {
                            var s=content.Imports.Single(t=>t.ItemId==item);
                            attainable=Math.Min(attainable,Ceil(Horizon,s.RefreshTicks)*s.Package/x.Quantity);
                        }
                    }
                    Haul(item,q);
                }
                // Отгрузка со склада в лавку. В оценке времени хозяина один раз за
                // окно пересматриваются цены и поручения. Снабженец оплачивается за работу.
                Haul(r.OutputItem,units);
                owner=Ceil(Horizon,supply.Living!.StrategyTicks);
                long people=Ceil(freight,Horizon);
                long installed=Math.Min(people,supply.Living.MaxPorters);
                if (freight>installed*Horizon) attainable=Math.Min(attainable,n*installed*Horizon/freight);
                long investment=machines+installed*porters.PurchasePriceMinor;
                long delivery=Crew(freight*porters.MinimumCrew,porters.WageMinor);
                long payroll=shops.ProductionPayroll(l.WageMinor,work*r.RequiredStaff);
                long energy=n*r.EnergyPerBatchMinor;
                decimal idle=(decimal)service*Horizon*SupplyRules.ServiceLoad(0)/supply.ServiceDenominator();
                decimal variable=(decimal)service*work*(SupplyRules.ServiceLoad(1)-SupplyRules.ServiceLoad(0))/supply.ServiceDenominator();
                long gross=Base(r.OutputItem)*units;
                long tax=industry.TaxOn(gross).Tax;
                decimal cost=raw+payroll+energy+idle+variable+delivery+extraction;
                decimal net=gross-tax-cost;
                long sold=Math.Min(attainable*r.OutputQuantity,market.Addressable);
                long limited=sold*Base(r.OutputItem);
                decimal constrained=limited-industry.TaxOn(limited).Tax-idle-(cost-idle)*attainable/n;
                decimal Batch(decimal value)=>Coins(value/n);
                output.WriteLine(string.Join(',',new object[] {
                    b.Id,b.Id,l.Level,v.TechnologyLevel,v.Version,id,string.Join('+',r.Ingredients.Select(x=>$"{x.ItemId}*{x.Quantity}")),
                    r.OutputItem,r.OutputQuantity,ticks,r.RequiredStaff,source,load,
                    Batch(raw),Batch(alternative),Batch(payroll),Batch(energy),Batch(tax),Batch(idle),Batch(variable),
                    Batch(delivery),Batch(extraction),Coins(investment),Batch(cost),Coins(cost/units),Batch(gross),Batch(net),Batch(net-alternative),
                    Coins(net*60/Horizon),Coins(net*60/owner),Batch(cost),Coins(initial+tech+investment),
                    Payback(initial+tech+investment,net),Horizon/ticks*r.OutputQuantity,attainable*r.OutputQuantity,
                    market.Addressable,sold,market.Paid,Coins(constrained*60/Horizon),owner,runs,people,observed,
                    Coins(l.PriceMinor+Parts(l.Materials)),Coins(tech)
                }));
            }
        }
        if (visited.Count!=w.Recipes.Length) throw new InvalidDataException("Есть недоступные рецепты");
        return 0;
    }
}
