namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // Учитываем только подтверждённые списания этого предприятия за бюджетный
    // период. Погашение накопленного долга сразу за несколько замен не задаёт
    // темп потребления. Удлинение последнего интервала снижает прогноз.
    private (long Units,long Interval) MaintenanceOutlook(EnterpriseState e,string item,EnterpriseMandate policy)
    {
        if (ContinuousSupply?.AdaptiveMaintenance!=true || !policy.Planned || !policy.Maintenance ||
            policy.Stock==StockMode.Minimal || !Parts.Contains(item) || ProductionUses(e,item))
            return (1,0);
        var history=EventsOfType("MaintenanceUsed",e.Definition.Id);
        long first=0,last=0,previous=0,count=0;
        for (int i=history.Count-1;i>=0 && history[i].Tick>Tick-FundingPeriod;i--)
        {
            var use=history[i];
            if (use.ItemId!=item || use.ActorId?.Value!=e.Definition.OwnerId) continue;
            if (use.Quantity!=1) break;
            if (count==0) last=use.Tick;
            if (count==1) previous=use.Tick;
            first=use.Tick;
            count++;
        }
        if (count<2 || previous==last) return (1,0);
        long average=(last-first+count-2)/(count-1);
        long interval=Math.Max(average,Math.Max(last-previous,Tick-last));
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
