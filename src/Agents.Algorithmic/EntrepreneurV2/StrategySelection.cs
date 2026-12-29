using Simulation.Core;

namespace Agents.Algorithmic;

// В checkpoint остаются только идентичность эксперимента и часы участника.
// Транспорт, тексты и незавершённые HTTP-запросы в симуляцию не попадают.
internal sealed record StrategyClock(string Configuration,long Next=0,string Previous="",long? WaitingSince=null);
internal sealed record StrategicOption(Intent Plan,long Score);

internal sealed partial class Options
{
    private static bool Strategic(Intent p) => p.Project!=null || p.Goal is
        "NewIndustry" or "ModernizeWorkshop" or "ExpandEnterprise" or "PrepareGrowth" or
        "UpgradeShop" or "OpenShelf" or "Trial" or "StockShelf" or "Reprice" or "Delegate" or
        "OfferWholesale" or "RequestWholesale" or "AcceptWholesale" or "DeclineWholesale" or
        "WholesalePickup" or "ShopPickup" or "BuyImport" or "PublishNeed" or "AcceptKit" or
        "ChooseIndustry" or "ChooseSpecialization" or "BuyTruck" or "Automation";

    private Choice[] SelectStrategy(Choice[] ranked,Func<Business,StrategicOption[],int> select)
    {
        // Не прерываем исполнение ранее принятых обязательств. Проекты проходят
        // штатную проверку окупаемости в Projects, включая защиту оборотных средств.
        var first=ranked[0];
        if (first.Plan.Steps.Length==0 || first.Plan.Goal is "CollectPaid" or "DispatchPaid" or
            "DeliverKit" or "CombinedTrip" or "ResumeFreight") return ranked;
        var candidates=ranked.Skip(1).Where(c=>Strategic(c.Plan) || Strategic(first.Plan))
            .Concat(choices.Where(c=>c.Plan.Project==null && Strategic(c.Plan))
                .OrderByDescending(c=>c.Score).ThenBy(c=>c.Plan.Key,StringComparer.Ordinal));
        var menu=candidates.Prepend(first).Where(c=>c.Plan.Steps.Length>0)
            .DistinctBy(c=>c.Plan.Key).Take(6).ToArray();
        if (menu.Length<2) return ranked;
        int picked=select(b,menu.Select(c=>new StrategicOption(c.Plan,c.Score)).ToArray());
        if (picked<=0 || picked>=menu.Length) return ranked;
        var chosen=menu[picked];
        return [chosen,..ranked.Where(x=>x!=chosen).Take(3)];
    }
}
