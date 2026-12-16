using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>Стоимость внешней доставки включена в цену терминала. Внутренний рейс оплачивается отдельно.</summary>
public static class CapitalTradeProfile
{
    public static ProductionContentRules Create(ProductionContentRules basis, ItemDefinition[] items)
    {
        var prices = items.ToDictionary(i => i.Id, i => i.BasePriceMinor, StringComparer.Ordinal);
        ImportSupply Supply(string id, long package, long ticks, int markup)
            => new(id, package, ticks, checked((prices[id] * (100 + markup) + 99) / 100));
        return basis with
        {
            Trade = new(),
            Imports = [
                // Добавки без местной добычи. Быстрое пополнение даже в городе без поставщиков.
                ..basis.Imports.Where(i => i.ItemId is "coke" or "soda" or "limestone" or "cement" or "bitumen")
                    .Select(i => Supply(i.ItemId, i.Package, 240, 25)),
                Supply("steel", 48, 360, 40), Supply("glass", 12, 360, 45),
                Supply("plank", 48, 360, 55), Supply("gravel", 48, 360, 70),
                Supply("asphalt", 32, 480, 65), Supply("concrete", 48, 480, 60),
                Supply("wire", 12, 600, 35), Supply("beam", 12, 600, 50),
                Supply("steel_sheet", 12, 600, 40), Supply("window", 4, 600, 45),
                Supply("motor", 2, 720, 40), Supply("conveyor", 1, 960, 50)
            ]
        };
    }
}
