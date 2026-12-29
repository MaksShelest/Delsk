namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Учитываем только подтверждённые списания этого предприятия за бюджетный
    // период. Погашение накопленного долга сразу за несколько замен не задаёт
    // темп потребления. Удлинение последнего интервала снижает прогноз.
    private (long Units,long Interval) MaintenanceOutlook(EnterpriseState e,string item,EnterpriseMandate policy)
    {
        if (ContinuousSupply is not {AdaptiveMaintenance:true} options || !policy.Planned || !policy.Maintenance ||
            policy.Stock==StockMode.Minimal || !Parts.Contains(item) || ProductionUses(e,item))
            return (1,0);
        long minimumGap=0;
        if (options.AdaptiveMaintenanceV2)
        {
            long units=ServiceUnits(Array.IndexOf(Parts,item),_buildings[e.Definition.Id].Level);
            if (units==0) return (1,0);
            // Два погашения долга в разные тики могут идти чаще, чем расход
            // при работе всех линий. Дробный остаток допускает округление вниз.
            long rate=SupplyRules.ServiceLoad(UnitsFor(e.Definition.Id).Count())*units;
            minimumGap=SupplyProfile!.ServiceDenominator()/rate;
        }
        return ReplacementDemand(EventsOfType("MaintenanceUsed",e.Definition.Id),Tick,e.Definition.OwnerId,item,minimumGap);
    }

    internal static (long Units,long Interval) ReplacementDemand(IReadOnlyList<SimulationEvent> history,
        long tick,long owner,string item,long minimumGap)
    {
        long first=0,last=0,previous=0,count=0;
        for (int i=history.Count-1;i>=0 && history[i].Tick>tick-FundingPeriod;i--)
        {
            var use=history[i];
            if (use.ItemId!=item || use.ActorId?.Value!=owner) continue;
            if (use.Quantity!=1 || count>0 && first-use.Tick<minimumGap) break;
            if (count==0) last=use.Tick;
            if (count==1) previous=use.Tick;
            first=use.Tick;
            count++;
        }
        if (count<2 || previous==last) return (1,0);
        long average=(last-first+count-2)/(count-1);
        long interval=Math.Max(average,Math.Max(last-previous,tick-last));
        long demand=Math.Min(count,FundingPeriod/interval);
        return demand>1 ? (Math.Min(ContinuousSupplyRules.MaximumMaintenanceBatch,demand),interval) : (1,0);
    }

    // Сравниваем поставщиков по затратам на одну замену. К цене и доле
    // оплаты рейса добавляем оценку риска: среднее время хранения до
    // использования в долях бюджетного периода, умноженное на цену.
    // Это только оценка при выборе, дополнительных платежей в мире нет.
    internal static (decimal Price,long Count) MaintenanceQuote(long unit,long capacity,long minimum,long funds,
        long interval,long road,long volume,long handling,long crewWage,int wageFactor)
    {
        decimal best=decimal.MaxValue;
        long count=0;
        long limit=Math.Min(capacity,ContinuousSupplyRules.MaximumMaintenanceBatch);
        for (long n=Math.Max(1,minimum);n<=limit;n++)
        {
            long duration=checked(road+2*(1+(n*volume-1)/handling));
            long fare=WorkshopRules.CrewPayroll(checked(crewWage*duration),wageFactor,99);
            if (fare>funds-n*unit) break;
            decimal tied=(decimal)unit*(n-1)*interval/(2*FundingPeriod);
            decimal cost=unit+(decimal)fare/n+tied;
            if (cost<best) (best,count)=(cost,n);
        }
        return (best,count);
    }
}
