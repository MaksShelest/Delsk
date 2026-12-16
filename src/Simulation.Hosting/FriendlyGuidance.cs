using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>
/// Подсказка текущего шага и понятный список нехватки.
/// Только чтение PlayerView и каталога сценария: мир, цены и команды не меняются.
/// </summary>
public sealed record RequirementGap(string Kind, string ItemId, long Have, long Need, string NoteRu = "", string NoteEn = "");

public sealed record StarterStep(
    string Id,
    string TitleRu, string TitleEn,
    string DetailRu, string DetailEn,
    int X, int Z,
    string Focus,
    long Have, long Need,
    string ItemId,
    bool Count,
    string TargetKind,
    long TargetId,
    RequirementGap[] Gaps);

public static class FriendlyGuidance
{
    public const string Simple = "simple";
    public const string Advanced = "advanced";

    public static string Normalize(string? mode) => string.Equals(mode, Advanced, StringComparison.Ordinal) ? Advanced : Simple;

    public static IReadOnlyList<(string Group, string TitleRu, string TitleEn, string[] Keys)> Navigation(bool friendly) => friendly
        ? [
            ("home", "МОЁ ХОЗЯЙСТВО", "MY BUSINESS", ["overview", "holdings", "inventory", "fleet"]),
            ("actions", "ДЕЙСТВИЯ", "ACTIONS", ["quests", "purchases", "roads"]),
            ("more", "ДОПОЛНИТЕЛЬНО", "MORE", ["account", "negotiations", "services", "participants", "city", "map", "notices", "tutorial"])
        ]
        : [
            ("holdings", "ХОЗЯЙСТВО", "HOLDINGS", ["overview", "holdings", "inventory", "fleet", "services", "roads"]),
            ("economy", "ЭКОНОМИКА", "ECONOMY", ["account", "quests", "negotiations", "purchases"]),
            ("city", "ГОРОД", "CITY", ["participants", "city"]),
            ("information", "ИНФОРМАЦИЯ", "INFORMATION", ["map", "notices", "tutorial"])
        ];

    public static int Rank(ContextChoice choice)
    {
        if (choice.Command?.Kind is ActionKind.StopHarvest or ActionKind.StopTransfer) return 0;
        if (choice.Key.StartsWith("machine:stop:", StringComparison.Ordinal)) return 1;
        if (choice.Command?.Kind is ActionKind.StartHarvesting or ActionKind.Harvest) return 2;
        if (choice.Key.StartsWith("grant-", StringComparison.Ordinal)) return 1;
        if (choice.Command?.Kind is ActionKind.Build or ActionKind.BuyHandcart or ActionKind.AttachHandcart) return 3;
        if (choice.Key == "provincial") return 30;
        if (choice.Key.StartsWith("provincial:", StringComparison.Ordinal) || choice.Command?.Kind is ActionKind.AcceptProvincialSupport or ActionKind.CollectProvincialSupply) return 3;
        if (choice.Key.StartsWith("card:", StringComparison.Ordinal)) return 3;
        if (choice.Command?.Kind is ActionKind.BuyPlot) return 3;
        if (choice.Command?.Kind is ActionKind.BuyResource) return 4;
        if (choice.Key == "exchange") return 4;
        if (choice.Key.StartsWith("market:", StringComparison.Ordinal)) return 5;
        if (choice.Key.StartsWith("object:equipment:", StringComparison.Ordinal) || choice.Command?.Kind is ActionKind.BoardVehicle or ActionKind.LeaveVehicle) return 6;
        if (choice.Key.StartsWith("local-transfer:", StringComparison.Ordinal)) return 7;
        if (choice.Key.StartsWith("card:", StringComparison.Ordinal) || choice.Key.StartsWith("object:", StringComparison.Ordinal) || choice.Key.StartsWith("road-work:", StringComparison.Ordinal)) return 8;
        if (choice.Command?.Kind is ActionKind.BuyVehicle) return 9;
        return 80;
    }

    public static bool ShowDisabled(ContextChoice choice) => Rank(choice) <= 4;

    public static string? Caption(ContextChoice choice, string language)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        if (choice.Key == "exchange") return L("Биржа", "Exchange");
        if (choice.Key == "market:0") return L("Посмотреть заказы", "View orders");
        if (choice.Key.StartsWith("object:equipment:", StringComparison.Ordinal)) return L("Управлять", "Control");
        if (choice.Command?.Kind is ActionKind.StopHarvest) return L("Остановить добычу", "Stop harvesting");
        if (choice.Key.StartsWith("single:",StringComparison.Ordinal))return choice.Label;
        if (choice.Command is { Kind:ActionKind.StartHarvesting,Equipment.Value:0 })
            return PlayerText.ActionPhrase(language, Verb(choice.Command.ItemId), choice.Command.ItemId, 0) +
                L(" до заполнения", " until full");
        if (choice.Command?.Kind is ActionKind.StartHarvesting or ActionKind.Harvest)
            return PlayerText.ActionPhrase(language, Verb(choice.Command.ItemId), choice.Command.ItemId ?? "", 0);
        if (choice.Key.StartsWith("resource:info:", StringComparison.Ordinal)) return L("Посмотреть ресурс", "View resource");
        return null;
    }

    public static StarterStep Read(PlayerView view, ScenarioDefinition scenario, string language, bool sold = false)
    {
        var me = view.Participant;
        var pack = view.Inventories.Single(i => i.Id == me.InventoryId);
        var supply = view.Economy?.EnterpriseSupply;
        if (view.ProvincialProgram is { Status: "Offered" } offered)
            return Step("program", PlayerText.Local(language, "Программа провинции", "Provincial program"),
                PlayerText.Local(language, "Столица оплатит первый участок 2×3, первое предприятие отрасли «", "The capital pays for the first 2×3 parcel, the first ") + PlayerText.Enterprise(language, offered.IndustryId, 1) +
                (supply is null
                    ? PlayerText.Local(language, "», материалы и сырьё первой партии. Стартовые деньги останутся у вас.", " of the chosen industry, its materials and the first batch of input. You keep your starting money.")
                    : PlayerText.Local(language, $"» и стройматериалы. В готовый цех поступит сырьё. Число стартовых партий — {supply.StartBatches}.",
                        $" and building materials. Inputs for {supply.StartBatches} batches arrive when construction finishes.")),
                -1, -1, "program", 0, 0, offered.IndustryId, false, "program", 0, []);
        if (view.ProvincialProgram is { Status: "Open", NextStep: "buy-parcel" })
        {
            var parcel = PreferredPlot(view, scenario);
            if (parcel is null) return Step("program-land-unavailable",
                PlayerText.Local(language, "Нет свободного участка 2×3", "No free 2×3 parcel"),
                PlayerText.Local(language, "Для программы нужны шесть свободных клеток с подъездом к дороге.", "The program requires six available cells with road access."),
                -1, -1, "property", 0, 0, "", false, "", 0, []);
            return Step("program-land", PlayerText.Local(language, "Купите участок 2×3 по программе", "Buy the 2×3 parcel with the grant"),
                PlayerText.Local(language, "Встаньте на отмеченную клетку и купите весь участок одним действием. Шесть клеток оплачивает столица.",
                    "Walk to the marked cell and buy the whole parcel in one action. The capital pays for all six cells."),
                parcel.Position.X, parcel.Position.Z, "property", view.AvailableCashMinor, 0, "", false, "ground", parcel.Id.Value, []);
        }
        if (view.ProvincialProgram is { Status: "Open", NextStep: "collect-supply" } && view.ProductionContent is { } content)
            return Step("program-supply", PlayerText.Local(language, "Заберите поставку на терминале", "Collect the supply at the terminal"),
                supply is null
                    ? PlayerText.Local(language, "Там строительные материалы и сырьё первой партии.", "Construction materials and the first batch of input are there.")
                    : PlayerText.Local(language, "Перевезите стройматериалы на участок. Сырьё поступит прямо в готовый цех.",
                        "Take the building materials to the plot. Ingredients arrive at the finished plant."),
                content.Terminal.X, content.Terminal.Z, "terminal", 0, 0, "", false, "terminal", 0, []);
        var produced = view.Buildings.Where(b => b.OwnerId == me.Id && b.Kind == BuildingKind.Production).OrderBy(b => b.Id.Value).ToArray();
        if (produced.Length > 0) return Production(view, scenario, language, produced, pack);
        var anchors = view.Development?.BuildAnchors;
        var owned = view.Plots.Where(p => p.OwnerId == me.Id && p.BuildingId is null && !p.IsCorridor && !p.IsShopSite && p.ShopParticipantId is null && p.ExpansionFor is null
            && (anchors is not { IsDefaultOrEmpty: false } || anchors.Value.Contains(p.Position)))
            .OrderBy(p => Distance(me.Position, p.Position)).ThenBy(p => p.Id.Value).FirstOrDefault();
        if (owned is not null)
        {
            if (view.Storage?.Construction.FirstOrDefault(c => c.Position == owned.Position && c.BuildingId == 0) is { } construction)
                return Step("wait-construction", PlayerText.Local(language, "Дождитесь окончания строительства", "Wait for construction to finish"),
                    "", owned.Position.X, owned.Position.Z, "property", 0, 0, construction.TypeId, false, "ground", owned.Id.Value, []);
            return Build(view, scenario, language, owned, pack);
        }
        // Подтверждённая продажа двигает шаг даже если в рюкзаке ещё лежит товар. Одна кнопка «продать» этого не делает.
        if (sold && PreferredPlot(view, scenario) is { } plot) return BuyPlot(view, scenario, language, plot);
        var goods = Sellable(view, pack).FirstOrDefault();
        if (goods.Offer is not null) return Sell(language, goods.Item, goods.Have, goods.Offer, "sell");
        var pending = pack.Stock.Where(s => s.Reserved > 0 && s.Quantity <= s.Reserved)
            .Select(s => (s.ItemId, s.Reserved, Offer: Live(view, s.ItemId).OrderBy(o => Distance(me.Position, o.Position)).ThenBy(o => o.Id).FirstOrDefault()))
            .Where(s => s.Offer is not null).OrderByDescending(s => s.Reserved).ThenBy(s => s.ItemId, StringComparer.Ordinal).FirstOrDefault();
        if (pending.Offer is not null) return Sell(language, pending.ItemId, pending.Reserved, pending.Offer, "sell", waiting: true);
        var held = pack.Stock.Where(s => s.Quantity > s.Reserved).OrderByDescending(s => s.Quantity - s.Reserved).ThenBy(s => s.ItemId, StringComparer.Ordinal).FirstOrDefault();
        if (held is not null) return WaitingOffer(view, scenario, language, held.ItemId, held.Quantity - held.Reserved);
        if (view.Harvest is { } job) return Harvesting(language, job, Free(pack, job.ItemId), me.Position);
        return Find(view, scenario, language, pack);
    }

    public static string Attention(PlayerView view, string language)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        var lines = new List<string>();
        if (view.PersonalAccount is { DebtMinor: > 0 } account)
            lines.Add(L("Долг: ", "Debt: ") + PlayerText.Money(account.DebtMinor, language));
        var pack = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        if (pack.Capacity > 0 && pack.OccupiedVolume + pack.ReservedCapacity >= pack.Capacity)
            lines.Add(L("Рюкзак заполнен.", "Backpack is full."));
        foreach (var enterprise in view.Enterprises.OrderBy(e => e.Id.Value))
        {
            if (enterprise.Enabled && enterprise.ReasonCode is "" or "Ready" or "Working") continue;
            var building = view.Buildings.FirstOrDefault(b => b.Id.Value == enterprise.Id.Value);
            string name = building is null ? "#" + enterprise.Id.Value : PlayerText.Enterprise(language, building.TypeId, building.Level);
            lines.Add(name + ": " + Reason(language, enterprise.ReasonCode.Length == 0 ? "UserPaused" : enterprise.ReasonCode));
        }
        int overflow = view.Inventories.Sum(i => i.Overflow?.Length ?? 0);
        if (overflow > 0) lines.Add(L("Партий под риском потери: ", "Lots at risk: ") + overflow);
        return lines.Count == 0 ? L("Срочных проблем нет.", "No urgent problems.") : string.Join("\n", lines);
    }

    public static string ConstructionText(PlayerView view, ScenarioDefinition scenario, BuildingTypeDefinition type, BuildingLevelDefinition level, InventoryView materials, string language)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        long cover = type.Kind == BuildingKind.Production && view.ProvincialProgram is { Status: "Open", IndustryId: var industry, ConstructionRemaining: var left } && industry == type.Id ? left : 0;
        var gaps = new List<RequirementGap>
        {
            new("money", "", view.AvailableCashMinor + cover, level.PriceMinor)
        };
        foreach (var cost in level.Materials)
            gaps.Add(new("material", cost.ItemId, Free(materials, cost.ItemId), cost.Quantity));
        var cell = materials.Position;
        var plot = view.Plots.FirstOrDefault(p => p.Position == cell);
        if (type.Kind == BuildingKind.Production && view.Development is { } development && !development.BuildAnchors.IsDefaultOrEmpty && !development.BuildAnchors.Contains(cell))
            gaps.Add(new("note", "", 0, 0, Reason(language, "BuildAtContourAnchor"), Reason(language, "BuildAtContourAnchor")));
        var offsets = MapLots.Offsets(type, level.Level);
        var lot = scenario.Layout?.IndustrialLots.FirstOrDefault(l => l.Cells.Contains(cell));
        if (lot is not null && !(IndustrialParcelRules.Applies(view.Economy) && IndustrialParcels.TryFrame(lot) is { } frame && frame.Anchor == cell
            ? IndustrialParcels.MapFootprint(frame, offsets).All(lot.Cells.Contains)
            : MapLots.Covers(lot.Cells, cell, offsets)))
        {
            string note = MapLots.TooSmall(language, PlayerText.Building(language, type.Id), offsets.Length, lot.Cells.Length);
            gaps.Add(new("note", "", 0, 0, note, note));
        }
        bool ready = gaps.All(g => g.Kind != "note" && g.Have >= g.Need);
        string prefix = L("Цена каталога · ", "Catalog price · ") + PlayerText.Money(level.PriceMinor,language);
        if (cover>0)
        {
            long granted=Math.Min(cover,level.PriceMinor);
            prefix+=L(" · оплатит программа ", " · program pays ")+PlayerText.Money(granted,language)+
                L(" · из ваших денег ", " · you pay ")+PlayerText.Money(level.PriceMinor-granted,language);
            gaps.RemoveAt(0);
        }
        if (plot?.OwnerId != view.Participant.Id)
            prefix += L(". Нужен свой участок.", ". You need your own plot.");
        else if(ready)prefix+=L(". Можно строить.",". Ready to build.");
        return prefix + "\n" + Describe(gaps, language);
    }

    public static string Describe(IReadOnlyList<RequirementGap> gaps, string language, bool missingOnly = false)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        var lines = new List<string>();
        foreach (var gap in gaps)
        {
            long missing = Math.Max(0, gap.Need - gap.Have);
            if (missingOnly && gap.Kind is "money" or "material" or "staff" && missing == 0) continue;
            lines.Add(gap.Kind switch
            {
                "money" when gap.ItemId == "energy" => L("Энергия партии: ", "Recipe batch energy: ") + PlayerText.Money(gap.Have, language) + " / " + PlayerText.Money(gap.Need, language) + (missing > 0 ? L(", не хватает ", ", short ") + PlayerText.Money(missing, language) : ""),
                "money" => L("Деньги: ", "Money: ") + PlayerText.Money(gap.Have, language) + " / " + PlayerText.Money(gap.Need, language) + (missing > 0 ? L(", не хватает ", ", short ") + PlayerText.Money(missing, language) : ""),
                "material" => PlayerText.Item(language, gap.ItemId) + ": " + gap.Have + " / " + gap.Need + (missing > 0 ? L(", не хватает ", ", short ") + missing : ""),
                "staff" => L("Работники: ", "Workers: ") + gap.Have + " / " + gap.Need,
                "space" => L(gap.NoteRu, gap.NoteEn),
                _ => L(gap.NoteRu, gap.NoteEn)
            });
        }
        return string.Join("\n", lines.Where(l => l.Length > 0));
    }

    private static StarterStep Production(PlayerView view, ScenarioDefinition scenario, string language, BuildingView[] buildings, InventoryView pack)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        BuildingView building = buildings.FirstOrDefault(b => view.Enterprises.Any(e => e.Id.Value == b.Id.Value && (!e.Enabled || e.ReasonCode is not ("" or "Ready" or "Working")))) ?? buildings[0];
        var enterprise = view.Enterprises.FirstOrDefault(e => e.Id.Value == building.Id.Value);
        var recipe = enterprise is null ? null : scenario.Recipes.FirstOrDefault(r => r.Id == enterprise.RecipeId);
        var output = enterprise is null ? null : view.Inventories.FirstOrDefault(i => i.Id == enterprise.OutputId);
        if (recipe is not null && output is not null)
        {
            long have = Free(output, recipe.OutputItem);
            var offer = Live(view, recipe.OutputItem).OrderBy(o => Distance(view.Participant.Position, o.Position)).ThenBy(o => o.Id).FirstOrDefault();
            if (have > 0 && offer is not null) return Sell(language, recipe.OutputItem, have, offer, "sell-output") with { TargetKind = "building", TargetId = building.Id.Value };
        }
        var gaps = new List<RequirementGap>();
        if (recipe is not null && enterprise is not null)
        {
            var input = view.Inventories.FirstOrDefault(i => i.Id == enterprise.InputId) ?? pack;
            foreach (var ingredient in recipe.Ingredients.Where(i => i.ItemId.Length > 0 && i.Quantity > 0))
                gaps.Add(new("material", ingredient.ItemId, Free(input, ingredient.ItemId), ingredient.Quantity));
            if (recipe.EnergyPerBatchMinor > 0) gaps.Add(new("money", "energy", view.AvailableCashMinor, recipe.EnergyPerBatchMinor));
            if (enterprise.Staff < recipe.MinimumStaff) gaps.Add(new("staff", "", enterprise.Staff, recipe.MinimumStaff));
            var outInv = view.Inventories.FirstOrDefault(i => i.Id == enterprise.OutputId);
            if (outInv is not null && outInv.Capacity > 0 && outInv.OccupiedVolume + outInv.ReservedCapacity >= outInv.Capacity)
                gaps.Add(new("space", "", outInv.OccupiedVolume, outInv.Capacity, L("На складе продукции нет места.", "Finished-goods storage is full."), L("На складе продукции нет места.", "Finished-goods storage is full.")));
        }
        string reason = enterprise is null ? "" : Reason(language, enterprise.ReasonCode);
        if (enterprise is { BatchId: > 0, WorkRequired: > 0 })
            return Step("running", L("Партия уже идёт", "A batch is running"), reason, building.Position.X, building.Position.Z, "production", enterprise.WorkDone, enterprise.WorkRequired, "", true, "building", building.Id.Value, [..gaps]);
        if (enterprise is { Enabled: false } || (enterprise is not null && enterprise.ReasonCode is not ("" or "Ready" or "Working")))
            return Step("produce", L("Запустите производство", "Start production"), reason.Length == 0 ? L("Откройте предприятие и включите работу.", "Open the enterprise and start work.") : reason, building.Position.X, building.Position.Z, "production", 0, 1, "", false, "building", building.Id.Value, [..gaps]);
        if (enterprise is { CompletedBatches: 0 })
            return Step("produce", L("Запустите первую партию", "Start the first batch"), L("Сырьё, деньги и место берутся из текущего предприятия.", "Inputs, money and space come from this enterprise."), building.Position.X, building.Position.Z, "production", 0, 1, "", false, "building", building.Id.Value, [..gaps]);
        return Step("steady", L("Хозяйство работает", "The business is running"), L("Новая цель появится, когда производство остановится или появится продукция.", "A new goal appears when production stops or goods are ready."), building.Position.X, building.Position.Z, "production", enterprise?.CompletedBatches ?? 0, 0, "", false, "building", building.Id.Value, [..gaps]);
    }

    private static StarterStep Build(PlayerView view, ScenarioDefinition scenario, string language, PlotView plot, InventoryView pack)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        var program = view.ProvincialProgram is { NextStep: "build" } support ? support : null;
        var type = program is null ? CheapestFactory(scenario) : scenario.BuildingTypes?.SingleOrDefault(t => t.Id == program.IndustryId);
        var materials = MaterialsOf(view, plot, pack);
        var level = type is null ? null : Level(type);
        var gaps = new List<RequirementGap>();
        if (level is not null)
        {
            gaps.Add(new("money", "", view.AvailableCashMinor + (program?.ConstructionRemaining ?? 0), level.PriceMinor));
            foreach (var cost in level.Materials) gaps.Add(new("material", cost.ItemId, Free(materials, cost.ItemId), cost.Quantity));
        }
        string name = type is null ? L("предприятие", "an enterprise") : PlayerText.Enterprise(language, type.Id, 1);
        string detail = type is null
            ? L("В каталоге этой партии нет предприятия.", "This game has no enterprise in the catalog.")
            : L("Цена каталога здания, не рыночная оценка материалов. Игра проверяет команду отдельно.", "Catalog building price, not a market estimate of the materials. The game still checks the command.");
        bool ready = level is not null && gaps.All(g => g.Have >= g.Need);
        if (program is not null && view.Economy?.EnterpriseSupply is not null && !ready &&
            view.Inventories.FirstOrDefault(i=>i.Id==view.ProvincialPickup) is {} pickup)
        {
            var needed = gaps.Where(g=>g.Kind=="material" && g.Have<g.Need).ToArray();
            if (needed.Any(g=>Free(pack,g.ItemId)>0))
                return Step("program-drop", L("Доставьте материалы на участок", "Bring materials to the plot"),
                    L("На месте выберите «На стройку». Повторите рейс, если материалы ещё остались.", "Choose To site on the plot. Repeat until all materials arrive."),
                    plot.Position.X, plot.Position.Z, "property", 0, 0, program.IndustryId, false, "ground", plot.Id.Value, [..gaps]);
            if (needed.Any(g=>Free(pickup,g.ItemId)>0))
                return Step("program-load", L("Загрузите материалы на терминале", "Load supplies at the terminal"),
                    L("Выберите «Забрать». Для большого груза купите тележку у дилера.", "Choose Take. Buy a handcart at the dealer for a larger load."),
                    pickup.Position.X, pickup.Position.Z, "terminal", 0, 0, program.IndustryId, false, "terminal", 0, [..gaps]);
        }
        return Step(ready ? "build" : "materials", ready ? L("Постройте: ", "Build: ") + name : name, detail, plot.Position.X, plot.Position.Z, "property", 0, 0, type?.Id ?? "", false, "ground", plot.Id.Value, [..gaps]);
    }

    private static StarterStep BuyPlot(PlayerView view, ScenarioDefinition scenario, string language, PlotView plot)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        string name = CheapestFactory(scenario) is { } type ? PlayerText.Enterprise(language, type.Id, 1) : L("предприятия", "a factory");
        bool parcel = IndustrialParcelRules.Applies(view.Economy);
        long price = parcel ? view.Economy!.IndustrialParcels!.ParcelCost() : plot.PriceMinor;
        string detail = parcel
            ? L("Первая продажа уже подтверждена. Следующий шаг — весь участок 2×3 под ", "The first sale is confirmed. The next step is the whole 2×3 parcel for ") + name + L(". Шесть клеток, подъезд и место для полного развития стоят ", ". Six cells, the entrance and room to develop fully cost ") + PlayerText.Money(price, language) + L(".", ".")
            : L("Первая продажа уже подтверждена. Следующий шаг — свой участок под ", "The first sale is confirmed. The next step is your own plot for ") + name + L(". Цена участка ", ". Plot price ") + PlayerText.Money(plot.PriceMinor, language) + L(". Это цена земли, не цена здания.", ". This is the land price, not the building price.");
        return Step("plot", parcel ? L("Купите участок за 600,00", "Buy the parcel for 600.00") : L("Купите участок", "Buy a plot"), detail, plot.Position.X, plot.Position.Z, "property", view.AvailableCashMinor, price, "", false, "ground", plot.Id.Value, []);
    }

    private static StarterStep Find(PlayerView view, ScenarioDefinition scenario, string language, InventoryView pack)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        var site = NearestOpen(view);
        if (site is null)
            return Step("find", L("Найдите доступный ресурс", "Find an available resource"), ResourceRightsRules.Applies(view.Economy) ? L("Сейчас нет ничейного ресурса с запасом.", "No unowned resource currently has stock.") : L("Сейчас нет видимого общего ресурса с запасом.", "No visible public resource currently has stock."), -1, -1, "resources", 0, 1, "", true, "", 0, []);
        long have = Free(pack, site.ItemId);
        string found = site.Owner == view.Participant.Id
            ? L("Ваш ресурс. Единица появится в рюкзаке только после завершения цикла.", "Your resource. The unit reaches your backpack only when the cycle finishes.")
            : ResourceRightsRules.Applies(view.Economy) && !site.Public
                ? L("Ничейный ресурс. Единица появится в рюкзаке только после завершения цикла.", "An unowned resource. The unit reaches your backpack only when the cycle finishes.")
                : L("Общий ресурс на карте. Единица появится в рюкзаке только после завершения цикла.", "A public resource on the map. The unit reaches your backpack only when the cycle finishes.");
        if (have > 0) found += L($" В рюкзаке остаток {have}.", $" Backpack remainder {have}.");
        return Step("find", PlayerText.ActionPhrase(language, Verb(site.ItemId), site.ItemId, 1), found, site.Position.X, site.Position.Z, "resources", 0, 1, site.ItemId, true, "", 0, []);
    }

    private static StarterStep WaitingOffer(PlayerView view, ScenarioDefinition scenario, string language, string item, long have)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        var terminal = scenario.Layout?.CivicObjects.FirstOrDefault(c => c.Kind == "terminal")?.Entry ?? scenario.CapitalDemand?.Terminal ?? view.Participant.Position;
        bool known = scenario.Layout?.CivicObjects.Any(c => c.Kind == "terminal") == true || scenario.CapitalDemand?.Terminal is not null;
        return Step("wait-order", PlayerText.ActionPhrase(language, "sell", item, 1), L("В рюкзаке есть товар, но действующего заказа столицы сейчас нет. Цель не отмечается выполненной, пока заказ не появится.", "The backpack holds goods, but there is no live capital order. The goal stays open until an order exists."), known ? terminal.X : -1, known ? terminal.Z : -1, "orders", have, 0, item, false, "", 0, []);
    }

    private static StarterStep Harvesting(string language, OwnHarvest job, long have, Cell position)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        string cycle = L("Цикл ещё не завершён. Остановка не засчитывает товар.", "The cycle is not finished. Stopping does not grant the goods.");
        if (have > 0) cycle += L($" В рюкзаке остаток {have}. Он не входит в этот цикл.", $" Backpack remainder {have}. It is not part of this cycle.");
        return Step("harvest", PlayerText.ActionPhrase(language, Verb(job.ItemId), job.ItemId, Math.Max(1, job.Quantity)), cycle, position.X, position.Z, "resources", 0, Math.Max(1, job.Quantity), job.ItemId, true, "", 0, []);
    }

    private static StarterStep Sell(string language, string item, long remainder, CapitalOfferView offer, string id, bool waiting = false)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        string price = PlayerText.Money(offer.UnitPriceMinor, language);
        string detail = waiting
            ? L($"Продажа ещё не подтверждена. В резерве {remainder}. Заказ принимает до {offer.RemainingQuantity} по {price}.", $"The sale is not confirmed yet. Reserved {remainder}. The order accepts up to {offer.RemainingQuantity} at {price}.")
            : L($"Остаток {remainder}. Заказ принимает до {offer.RemainingQuantity} по {price}. В счёт цели идёт только подтверждённая продажа.", $"Remainder {remainder}. The order accepts up to {offer.RemainingQuantity} at {price}. Only a confirmed sale counts.");
        return Step(id, PlayerText.ActionPhrase(language, "sell", item, 1), detail, offer.Position.X, offer.Position.Z, "orders", 0, 1, item, true, "", offer.Id, []);
    }

    public static StarterStep? GatherSite(PlayerView view, string language, string item)
    {
        var site = NearestOpen(view, r => r.ItemId == item);
        if (site is null) return null;
        var pack = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        return Step("find", PlayerText.ActionPhrase(language, Verb(item), item, 1), PlayerText.Local(language, "Открытый ресурс с запасом.", "An open resource that still has stock."), site.Position.X, site.Position.Z, "resources", Free(pack, item), 1, item, true, "", 0, []);
    }

    public static StarterStep? MoneySource(PlayerView view, string language)
    {
        var pack = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        var goods = Sellable(view, pack).FirstOrDefault();
        if (goods.Offer is not null) return Sell(language, goods.Item, goods.Have, goods.Offer, "sell");
        var site = NearestOpen(view, r => Live(view, r.ItemId).Any());
        return site is null ? null : GatherSite(view, language, site.ItemId);
    }

    public static string PredictedKey(StarterStep step) => step.Focus switch
    {
        "resources" when step.ItemId.Length > 0 && step.X >= 0 => $"resource:{step.X}:{step.Z}:{step.ItemId}",
        "property" when step.TargetId > 0 => $"plot:{step.TargetId}",
        "orders" when step.X >= 0 => $"capital:{step.X}:{step.Z}",
        _ => ""
    };

    public static string Marker(StarterStep step, CityMapFrame map)
    {
        string predicted = PredictedKey(step);
        if (predicted.Length > 0 && map.Objects.Any(o => o.Key == predicted)) return predicted;
        if (step.Focus == "resources")
        {
            var site = map.Objects.FirstOrDefault(o => o.Layer == CityLayer.Resources && o.Entry.X == step.X && o.Entry.Z == step.Z && (step.ItemId.Length == 0 || o.Label == step.ItemId));
            if (site is not null) return site.Key;
        }
        if (step.Focus == "orders")
        {
            var capital = map.Objects.FirstOrDefault(o => o.Kind == "capital" && (step.X < 0 || (o.Entry.X == step.X && o.Entry.Z == step.Z)))
                ?? map.Objects.FirstOrDefault(o => o.Kind == "capital")
                ?? map.Objects.FirstOrDefault(o => o.Kind == "civic" && o.Label is "capital_terminal" or "terminal");
            if (capital is not null) return capital.Key;
        }
        if (step.Focus == "production" && step.TargetId > 0)
        {
            var building = map.Objects.FirstOrDefault(o => o.Kind == "production" && o.Id == step.TargetId);
            if (building is not null) return building.Key;
        }
        if (step.Focus == "property" && step.TargetId > 0)
        {
            var plot = map.Objects.FirstOrDefault(o => o.Key == "plot:" + step.TargetId || (o.Layer == CityLayer.Property && o.Id == step.TargetId));
            if (plot is not null) return plot.Key;
        }
        return "";
    }

    private static StarterStep Step(string id, string title, string detail, int x, int z, string focus, long have, long need, string item, bool count, string kind, long target, RequirementGap[] gaps) =>
        new(id, title, title, detail, detail, x, z, focus, have, need, item, count, kind, target, gaps);

    private static IEnumerable<CapitalOfferView> Live(PlayerView view, string item) => view.CapitalOffers.Where(o => o.ItemId == item && o.RemainingQuantity > 0 && (o.ExpiresAtTick is null || o.ExpiresAtTick >= view.Tick));

    private static IEnumerable<(string Item, long Have, CapitalOfferView Offer)> Sellable(PlayerView view, InventoryView pack) =>
        pack.Stock.Where(s => s.Quantity > s.Reserved).Select(s => (s.ItemId, s.Quantity - s.Reserved, Live(view, s.ItemId).OrderBy(o => Distance(view.Participant.Position, o.Position)).ThenBy(o => o.Id).FirstOrDefault()))
            .Where(s => s.Item3 is not null).Select(s => (s.ItemId, s.Item2, s.Item3!)).OrderByDescending(s => s.Item2).ThenBy(s => s.ItemId, StringComparer.Ordinal);

    private static PlotView? PreferredPlot(PlayerView view, ScenarioDefinition scenario)
    {
        if (IndustrialParcelRules.Applies(view.Economy) && scenario.Layout is { } layout)
        {
            var freeCells = view.Plots.Where(p => PlayContext.ParcelCellFree(p, view.Economy!.IndustrialParcels!.CellCost())).ToDictionary(p => p.Position);
            return layout.IndustrialLots
                .Where(lot => lot.Cells.All(freeCells.ContainsKey))
                .Select(lot => (Lot: lot, Frame: IndustrialParcels.TryFrame(lot)))
                .Where(row => row.Frame.HasValue && !view.Blocked.Contains(row.Frame.Value.Anchor))
                .OrderBy(row => Distance(view.Participant.Position, row.Frame!.Value.Anchor))
                .ThenBy(row => freeCells[row.Frame!.Value.Anchor].Id.Value)
                .Where(row => IndustrialParcels.ReachesNetwork(layout, row.Lot.Entry))
                .Select(row => freeCells[row.Frame!.Value.Anchor]).FirstOrDefault();
        }
        var free = view.Plots.Where(p => p.OwnerId is null && p.ReservedBy is null && !p.IsCorridor && !p.IsShopSite && p.ShopParticipantId is null && p.ExpansionFor is null).ToArray();
        if (free.Length == 0) return null;
        var anchors = (scenario.Layout?.IndustrialLots ?? []).Select(l => l.Cells.OrderBy(c => c.Z).ThenBy(c => c.X).First()).ToHashSet();
        return free.Where(p => anchors.Contains(p.Position)).OrderBy(p => p.PriceMinor).ThenBy(p => p.Id.Value).FirstOrDefault()
            ?? free.OrderBy(p => p.PriceMinor).ThenBy(p => p.Id.Value).First();
    }

    private static BuildingTypeDefinition? CheapestFactory(ScenarioDefinition scenario)
    {
        var types = (scenario.BuildingTypes ?? []).Where(t => t.Kind == BuildingKind.Production).ToArray();
        if (types.Length == 0) return null;
        long price = types.Min(t => Level(t).PriceMinor);
        return types.First(t => Level(t).PriceMinor == price);
    }

    private static string Verb(string item) => item is "wood" or "iron_ore" or "copper_ore" or "stone" or "sand" ? "extract" : "gather";

    private static InventoryView MaterialsOf(PlayerView view, PlotView plot, InventoryView pack)
    {
        var ground = view.Storage?.Ground.FirstOrDefault(g => g.PlotId == plot.Id.Value);
        return ground is null ? pack : view.Inventories.FirstOrDefault(i => i.Id.Value == ground.InventoryId) ?? pack;
    }

    private static BuildingLevelDefinition Level(BuildingTypeDefinition type) => type.Levels.Single(l => l.Level == 1);

    private static long Free(InventoryView inventory, string item) => inventory.Stock.Where(s => s.ItemId == item).Sum(s => s.Quantity - s.Reserved);

    private static int Distance(Cell a, Cell b) => Math.Abs(a.X - b.X) + Math.Abs(a.Z - b.Z);

    /// <summary>Источник для новичка: при новой политике любой доступный ничейный ресурс, иначе только Public.</summary>
    private static bool OpenToStarter(PlayerView view, ResourceSiteView site)
    {
        if (site.Stock <= site.Reserved) return false;
        if (!ResourceRightsRules.Applies(view.Economy)) return site.Public;
        return site.Owner is null && site.Tenant is null || site.Owner == view.Participant.Id;
    }

    private static ResourceSiteView? NearestOpen(PlayerView view, Func<ResourceSiteView, bool>? extra = null) =>
        view.Resources.Where(site => OpenToStarter(view, site) && (extra is null || extra(site)))
            .OrderBy(site => site.Owner is null ? 0 : 1)
            .ThenBy(site => Distance(view.Participant.Position, site.Position))
            .ThenBy(site => site.ItemId, StringComparer.Ordinal)
            .ThenBy(site => site.Position.X).ThenBy(site => site.Position.Z)
            .FirstOrDefault();

    public static Cell[] Cells(GameAction? action, ScenarioDefinition scenario)
    {
        if (action is null) return [];
        if (action.Kind is ActionKind.BuyPlot or ActionKind.ReservePlot or ActionKind.CancelPlotReservation or ActionKind.Build)
        {
            // Покупка участка несёт идентификатор, а не клетку. Цель (0, 0) здесь не участок.
            var at = action.Target;
            if (action.Plot is { } plot && scenario.Plots?.FirstOrDefault(p => p.Id == plot.Value) is { } defined) at = defined.Position;
            var lot = scenario.Layout?.IndustrialLots.FirstOrDefault(l => l.Cells.Contains(at));
            return lot is null ? [at] : lot.Cells;
        }
        if (action.Kind is ActionKind.BuyResource or ActionKind.LeaseResource or ActionKind.Harvest or ActionKind.StartHarvesting or ActionKind.StopHarvest
            or ActionKind.BuyVehicle or ActionKind.PlaceEquipment or ActionKind.PackEquipment or ActionKind.BoardVehicle)
            return [action.Target];
        return [];
    }

    public readonly record struct LandPreview(Cell[] Cells, Cell? Entry, Cell? Anchor);

    public static LandPreview Preview(GameAction? action, ScenarioDefinition scenario)
    {
        var cells = Cells(action, scenario);
        if (action is null || cells.Length == 0 || scenario.Layout is not { } layout) return new(cells, null, null);
        Cell at = action.Target;
        if (action.Plot is { } plot && scenario.Plots?.FirstOrDefault(p => p.Id == plot.Value) is { } defined) at = defined.Position;
        var lot = layout.IndustrialLots.FirstOrDefault(l => l.Cells.Contains(at));
        var frame = lot is null ? null : IndustrialParcels.TryFrame(lot);
        return new(cells, lot?.Entry, frame?.Anchor);
    }

    private static string Reason(string language, string code)
    {
        string tablet = TabletText.Reason(language, code);
        if (tablet != code) return tablet;
        return PlayerText.Reason(language, code);
    }
}
