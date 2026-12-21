namespace Simulation.Core;

/// <summary>Параметры нового старта. Отсутствие блока сохраняет прежнюю экономику.</summary>
public sealed record OpeningRules(int Version = 1, string Mode = "economic", int MaximumPercent = 120,
    int Single = 120, int Pair = 110, int Triple = 105, int HistoryTicks = 2000, long StallVolume = 50)
{
    internal void Validate()
    {
        if (Version != 1 || Mode is not ("economic" or "balanced" or "random" or "manual")
            || MaximumPercent is < 100 or > 120 || Single is < 100 or > 120 || Pair < 100 || Pair > Single
            || Triple < 100 || Triple > Pair || HistoryTicks is < 1 or > 10000 || StallVolume is < 1 or > 1000)
            throw new ArgumentException("Неверные параметры стартовой программы");
    }

    public int Percent(int competitors, int people) => people <= 1 ? 100 :
        Math.Min(MaximumPercent, competitors switch { 0 => Single, 1 => Pair, 2 => Triple, _ => 100 });
}

public sealed record OpeningDecision(string Method, int Order, int RivalsAtChoice, int PercentAtChoice,
    int PossibleCustomers, int? Distance, long BatchCost, long BatchValue, int Score, int Nodes, bool Imports);
public sealed record StartingPackage(int Competitors, int Percent, string Item, long BaseUnits, long ExtraUnits,
    long BatchCount, long OperatingMinor, long ParcelMinor, long BuildingMinor, MaterialCost[] Construction);

public static partial class StartingSpecializations
{
    // Одинаковая смета для карточки до старта, поставки, проверки загрузки и отчёта.
    public static StartingPackage Package(ScenarioDefinition s, long actor, string industry)
    {
        var direction = ForProgram(industry) ?? throw new ArgumentException("Unknown industry");
        var level = s.BuildingTypes!.Single(t => t.Id == industry).Levels.Single(l => l.Level == 1);
        var recipe = s.Recipes.Single(r => r.Id == direction.RecipeId);
        long Volume(string item) => s.Items.Single(i => i.Id == item).UnitVolume;
        var rivals = (s.StartingSpecializationRoster ?? []).Count(a => a.ActorId != actor && a.IndustryId == industry);
        var percent = s.Economy?.StartingSpecializations?.Opening?.Percent(rivals, s.Participants.Length) ?? 100;
        checked
        {
            long volume = recipe.Ingredients.Sum(i => checked(i.Quantity * Volume(i.ItemId)));
            long batches = Math.Min(s.Economy?.EnterpriseSupply?.StartBatches ?? 1, level.InputCapacity / volume);
            if (batches < 1) throw new ArgumentException("Не хватает места для первой партии");
            long units = batches * recipe.Ingredients.Single(i => i.ItemId == direction.InputItem).Quantity;
            long extra = Math.Min((units * (percent - 100) + 50) / 100,
                (level.InputCapacity - batches * volume) / Volume(direction.InputItem));
            if (recipe.Ingredients.Length>1)
            {
                long parts=recipe.Ingredients.Select(i=>i.Quantity).Aggregate(Common);
                long fraction=Math.Min(parts*batches*(percent-100)/100,(level.InputCapacity-batches*volume)/(volume/parts));
                extra=fraction*(units/batches/parts);
            }
            long operating = batches * (WorkshopRules.Payroll(s.Economy?.Workshops, level.WageMinor, recipe.RequiredStaff * recipe.FullStaffTicks) + recipe.EnergyPerBatchMinor);
            return new(rivals, percent, direction.InputItem, units, extra, batches, operating,
                s.Economy?.IndustrialParcels?.ParcelCost() ?? IndustrialParcelRules.PriceMinor, level.PriceMinor, [.. level.Materials]);
        }
    }

    // Для комплекта из нескольких компонентов округляем вниз до общей доли партии.
    // Бонус никогда не превышает лимит программы или свободный объём одного склада.
    private static long Common(long a,long b)
    {
        while (b>0) (a,b)=(b,a%b);
        return a;
    }
    public static MaterialCost[] Bonus(RecipeDefinition recipe,StartingPackage package)
    {
        long primary=recipe.Ingredients.Single(i=>i.ItemId==package.Item).Quantity;
        return [..recipe.Ingredients.Select(i=>new MaterialCost(i.ItemId,checked(package.ExtraUnits*i.Quantity)/primary))];
    }

    // Порядок и разброс используют отдельный хеш. Потоки случайных событий мира не расходуются.
    public static StartingSpecializationAssignment[] Select(ScenarioDefinition s, OpeningRules rules,
        IReadOnlyList<StartingSpecializationAssignment> pinned, long human, string? preliminary)
    {
        rules.Validate();
        s.Economy?.StartingSpecializations?.Validate();
        if (pinned.Any(r => r is null)) throw new ArgumentException("Пустое назначение отрасли");
        var rows = new List<StartingSpecializationAssignment>();
        var candidates = Eligible(s).Where(d => ChainReady(s,d.IndustryId)).ToArray();
        if (candidates.Length == 0) throw new ArgumentException("Нет доступных направлений");
        foreach (var row in pinned.OrderBy(r => r.ActorId))
        {
            if (rows.Any(r => r.ActorId == row.ActorId) || !s.Participants.Any(p => p.Id == row.ActorId) ||
                !candidates.Any(d => d.IndustryId == row.IndustryId)) throw new ArgumentException("Неверное назначение отрасли");
            rows.Add(new(row.ActorId, row.ActorId == human ? preliminary ?? row.IndustryId : row.IndustryId));
        }
        if (rules.Mode == "manual" && rows.Count != s.Participants.Length)
            throw new ArgumentException("Задайте отрасль каждому участнику");
        if (preliminary is not null && (!rows.Any(r => r.ActorId == human) || !ChainReady(s, preliminary)))
            throw new ArgumentException("Некорректный предварительный выбор");
        var navigation = new ScenarioNavigation(s);
        int order = 0;
        foreach (var actor in s.Participants.OrderBy(p => Rank(s.Seed, s.Id, p.Id, "order")).ThenBy(p => p.Id))
        {
            if (rows.Any(a => a.ActorId == actor.Id)) continue;
            var distances = navigation.DistancesFrom(actor.Position);
            var alternatives = candidates.Select(d =>
            {
                var tie = Rank(s.Seed,s.Id,actor.Id,d.IndustryId);
                int rivals = rows.Count(a => a.IndustryId == d.IndustryId);
                int percent = rules.Percent(rivals, s.Participants.Length);
                var recipe = s.Recipes.Single(r => r.Id == d.RecipeId);
                var level = s.BuildingTypes!.Single(t => t.Id == d.IndustryId).Levels.Single(l => l.Level == 1);
                var nodes = s.ResourceNodes.Where(n => n.ItemId == d.InputItem && distances.ContainsKey(n.Position)).ToArray();
                int? distance = nodes.Select(n => (int?)distances[n.Position]).Min();
                var imports = s.Economy?.ProductionContent?.Imports.FirstOrDefault(i => i.ItemId == d.InputItem);
                long Price(string item) => s.Items.Single(i => i.Id == item).BasePriceMinor;
                long cost = checked(recipe.Ingredients.Sum(i => checked(i.Quantity *
                    (distance is null && i.ItemId == d.InputItem ? imports?.UnitPriceMinor ?? Price(i.ItemId) : Price(i.ItemId))))
                    + WorkshopRules.Payroll(s.Economy?.Workshops, level.WageMinor, recipe.RequiredStaff * recipe.FullStaffTicks) + recipe.EnergyPerBatchMinor);
                // Для новых цепочек учитываем способ получения каждого входа, включая второй.
                if (!d.Legacy)
                {
                    long Delivered(MaterialCost part)
                    {
                        if (s.ResourceNodes.Any(n=>n.ItemId==part.ItemId && distances.ContainsKey(n.Position)))
                            return Price(part.ItemId);
                        return s.Economy!.ProductionContent!.Imports.Single(i=>i.ItemId==part.ItemId).UnitPriceMinor;
                    }
                    cost=checked(recipe.Ingredients.Sum(i=>checked(i.Quantity*Delivered(i)))+
                        WorkshopRules.Payroll(s.Economy?.Workshops,level.WageMinor,recipe.RequiredStaff*recipe.FullStaffTicks)+recipe.EnergyPerBatchMinor);
                }
                long value = checked(recipe.OutputQuantity * Price(recipe.OutputItem));
                if(s.Economy?.Industry is {} policy)
                {
                    long raw=recipe.Ingredients.Sum(i=>i.Quantity*Price(i.ItemId));
                    cost+=(raw+value)*policy.LogisticsPercent/100+Price("plank")*recipe.FullStaffTicks*18/10000;
                    value-=policy.TaxOn(value).Tax;
                }
                bool Customer(string id) => s.BuildingTypes!.Single(t => t.Id == id).Levels.Any(l =>
                    l.Materials.Any(m => m.ItemId == d.OutputItem) ||
                    l.UnlockedRecipes.Any(k => s.Recipes.Any(r => r.Id == k && r.Uses(d.OutputItem))));
                int buyers = rows.Count(a => a.IndustryId != d.IndustryId && Customer(a.IndustryId));
                // Оценка, не прогноз прибыли. Считаем только открытые условия и уже сделанные выборы.
                int city = s.Economy?.CityDemand is { } demand && demand.WagePercent > 0 && s.Population > 0
                    ? d.OutputItem switch { "cheese" => demand.DairyPercent / 3, "flour" => 10, _ => 0 } : 0;
                int margin = (int)Math.Clamp(100 * (value - cost) / Math.Max(1L,cost), -40, 40);
                int haul = distance.HasValue ? Math.Min(50, distance.Value / 2) : imports is null ? 200 : 65;
                int score = margin + city + Math.Min(20, 6 * buyers) + Math.Min(12,nodes.Length)
                    + percent - 100 - haul - 180 * rivals / s.Participants.Length
                    + (actor.PublicPreferenceItem == d.InputItem ? 6 : 0) + (int)(tie % 25);
                return (d.IndustryId, tie, decision:new OpeningDecision(rules.Mode, order + 1, rivals, percent, buyers,
                    distance, cost, value, score, nodes.Length, imports is not null));
            }).ToArray();
            var pick = alternatives.OrderBy(a => rules.Mode switch
            {
                "balanced" => a.decision.RivalsAtChoice, "random" => 0, _ => -a.decision.Score
            }).ThenBy(a => a.tie).ThenBy(a => a.IndustryId,StringComparer.Ordinal).First();
            rows.Add(new(actor.Id, pick.IndustryId, pick.decision));
            order++;
        }
        if (preliminary is not null) rows[rows.FindIndex(a => a.ActorId == human)] = new(human,pinned.Single(a => a.ActorId == human).IndustryId);
        return rows.OrderBy(r => r.ActorId).ToArray();
    }
}
