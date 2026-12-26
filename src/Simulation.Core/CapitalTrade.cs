namespace Simulation.Core;

public sealed partial class SimulationEngine
{
    // One deterministic schedule per item. No draws from demand, elections or movement.
    // The branch depends only on the current period. The player gets today's terms only.
    private (bool Closed, int VolumeChange, int PriceChange) ImportCycle(ImportSupply rule, long tick)
    {
        if (Content?.Trade is not { Enabled: true } trade) return default;
        long period = tick / rule.RefreshTicks;
        ulong phase = _config.Seed ^ 14695981039346656037UL;
        foreach (char c in rule.ItemId) phase = unchecked((phase ^ c) * 1099511628211UL);
        long position = (period + (long)(phase % (uint)trade.CyclePeriods)) % trade.CyclePeriods;
        // The opening package is always offered. A shortage cannot run past the configured window.
        bool closed = period > 0 && position < trade.ShortagePeriods;
        ulong draw = unchecked(phase + (ulong)period * 0x9E3779B97F4A7C15UL);
        draw = unchecked((draw ^ (draw >> 30)) * 0xBF58476D1CE4E5B9UL);
        draw = unchecked((draw ^ (draw >> 27)) * 0x94D049BB133111EBUL);
        draw ^= draw >> 31;
        // Scarcer shipments cost more. Separate volume and price amplitudes permit controls.
        int index = (int)(draw % 201) - 100;
        return (closed, index * trade.VolumeSwingPercent / 100, -index * trade.PriceSwingPercent / 100);
    }

    private long DeliveredPrice(ImportSupply rule, int change) =>
        Content?.Trade is { Enabled:true } trade
            ? trade.DeliveredPrice(_items[rule.ItemId].BasePriceMinor, rule, change)
            : rule.UnitPriceMinor;

    private long ImportPrice(ImportSupply rule, long tick)
    {
        int premium=Living is { ImportPercent:<100 } m && !Staple(rule.ItemId) ? (100-m.ImportPercent)/4 : 0;
        return DeliveredPrice(rule, ImportCycle(rule, tick).PriceChange+premium);
    }

    private static bool Staple(string item)=>item is "bread" or "milk" or "cheese" or "cream" or "curd" or "pastry";

    // Оценка потребления за 1000 тиков на 200 жителей. Для сервисных и
    // строительных товаров оставляем хотя бы одну единицу в каждой открытой поставке.
    private long ImportPackage(ImportSupply rule)
    {
        if (Living is not {ImportPercent:<100} m) return rule.Package;
        long forecast=rule.ItemId switch
        {
            "bread"=>240, "milk"=>70, "cheese" or "curd" or "cream" or "pastry"=>12,
            "wood" or "grain" or "stone" or "iron_ore" or "copper_ore" or "sand" or "beet" or
                "oil" or "coal" or "quartz" or "bauxite"=>100,
            "flour" or "sugar"=>120,
            "steel" or "plank" or "concrete" or "glass" or "cement"=>24,
            "lubricant" or "spare" or "plastic" or "wire"=>12,
            "electronics" or "furniture" or "window"=>6,
            "drive" or "prochip" or "controller" or "motor"=>3,
            _=>20
        };
        int percent=Staple(rule.ItemId)?Math.Max(75,m.ImportPercent):m.ImportPercent;
        return Math.Clamp((long)(((Int128)forecast*percent*rule.RefreshTicks*_config.Population+19999999)/20000000),1,rule.Package);
    }

    // Every outstanding bid, including bids carried over from an earlier period, stays below
    // the cheapest possible import. No origin tags or restrictions on local resale are needed.
    private long LimitCapitalBid(string item, long price)
    {
        if (Content?.Trade is not { } trade) return price;
        foreach (var supply in Content.Imports)
            if (supply.ItemId == item) return Math.Min(price, DeliveredPrice(supply, -trade.PriceSwingPercent) - 1);
        return price;
    }

    private ProductionContentRules? _currentTerms;
    private ProductionContentRules CurrentTerms()
    {
        if (Content!.Trade is not { Enabled: true }) return Content;
        return _currentTerms ??= Content with
        {
            Imports = [.. Content.Imports.Select(r => r with { UnitPriceMinor = ImportPrice(r, Tick) })]
        };
    }

    private readonly record struct Refill(bool Shortage, long Added);
    private Refill ImportRefill(ImportSupply rule, long remaining, long tick)
    {
        // Old saves stop importing asphalt after local technology IV. E5.5 still has finite
        // emergency supply, e.g. after the sole supplier closes down.
        if (Content!.Trade is null && rule.ItemId == "asphalt" && AsphaltBootstrapEnded(tick)) return default;
        var cycle = ImportCycle(rule, tick);
        if (cycle.Closed) return new(true, 0);
        long package=ImportPackage(rule);
        long shipment = Math.Max(1L, (package * (100 + cycle.VolumeChange) + 50) / 100);
        return new(false, Math.Min(shipment, package * 2 - remaining));
    }

    private void RefillImport(ImportSupply rule, ImportStock stock)
    {
        var refill = ImportRefill(rule, stock.Remaining, Tick);
        // Only unsold, externally owned stock leaves the terminal, never paid pickup inventory.
        if (refill.Shortage && stock.Remaining > 0)
            Emit("ImportStockRecalled", item: rule.ItemId, quantity: stock.Remaining);
        _imports[rule.ItemId] = stock with
        {
            Remaining = refill.Shortage ? 0 : stock.Remaining + refill.Added,
            NextRefreshTick = checked(stock.NextRefreshTick + rule.RefreshTicks)
        };
        _currentTerms = null;
        Emit("ImportRestocked", item: rule.ItemId, quantity: refill.Added,
            reason: refill.Shortage ? "ImportShortage" : "");
    }

    // Чеки и проведённые команды неизменяемы. Сверяем новые строки по порядку,
    // остатки — все на каждом шаге. Вне Step (включая загрузку) полный проход.
    private int _checkedImports;
    private int _checkedImportPayments;
    private long _importReceiptSum, _importPaymentSum;
    private readonly Dictionary<string,ImportStock> _expectedImports = new(StringComparer.Ordinal);
    private readonly HashSet<string> _importReceipts = new(StringComparer.Ordinal);

    private void ValidateImportHistory(ProductionContentRules rules)
    {
        var payments=_economy.Entries("ImportPurchase");
        if (!_stepping && !SameBallotHistory || _checkedImports>_events.Count || _checkedImportPayments>payments.Count)
        {
            _checkedImportPayments=0;
            _importReceiptSum=_importPaymentSum=0;
            _expectedImports.Clear();
            _importReceipts.Clear();
            _checkedImports=0;
        }
        var receipts=_importReceipts;
        var shared=Living is {SharedMarket:true};
        Dictionary<string,List<SimulationEvent>>? fresh=null;
        for(int i=_checkedImports;i<_events.Count;i++)
        {
            var e=_events[i];
            if (e.Type is not ("ImportPurchased" or "ImportRestocked" or "ImportStockRecalled" or "InstitutionImport") &&
                !(shared && e.Type is "ConsumerImport" or "DurableImport")) continue;
            if (e.Type=="ImportPurchased") _importReceiptSum=checked(_importReceiptSum+e.AmountMinor);
            if (!_imports.ContainsKey(e.ItemId)) throw new CheckpointException("UnknownImportReceipt");
            fresh??=new(StringComparer.Ordinal);
            if(!fresh.TryGetValue(e.ItemId,out var rows)) fresh.Add(e.ItemId,rows=[]);
            rows.Add(e);
        }
        foreach (var rule in rules.Imports)
        {
            var prior=_expectedImports.GetValueOrDefault(rule.ItemId);
            long remaining=prior?.Remaining ?? ImportPackage(rule), next=prior?.NextRefreshTick ?? rule.RefreshTicks;
            bool recalled = false;
            if (fresh!=null && fresh.TryGetValue(rule.ItemId,out var changes))
            foreach (var e in changes)
            {
                if (e.Type == "ImportStockRecalled")
                {
                    if (recalled || e.Tick != next || e.Phase != 0 || remaining <= 0 ||
                        e.Quantity != remaining || e.AmountMinor != 0 || !ImportCycle(rule, next).Closed)
                        throw new CheckpointException("InvalidImportRecall");
                    recalled = true;
                    continue;
                }
                if (e.Type == "ImportRestocked")
                {
                    var refill = ImportRefill(rule, remaining, next);
                    if (e.Tick != next || e.Phase != 0 || e.Quantity != refill.Added || e.AmountMinor != 0 ||
                        recalled != (refill.Shortage && remaining > 0) ||
                        e.ReasonCode != (refill.Shortage ? "ImportShortage" : ""))
                        throw new CheckpointException("InvalidImportRefresh");
                    remaining = refill.Shortage ? 0 : remaining + refill.Added;
                    recalled = false;
                    next = checked(next + rule.RefreshTicks);
                    continue;
                }
                if (e.Type is "ConsumerImport" or "DurableImport")
                {
                    if (e.Phase!=6 || e.Tick>=next || e.Quantity<=0 || e.Quantity>remaining ||
                        e.AmountMinor!=e.Quantity*ConsumerImportPrice(e.ItemId,e.Tick))
                        throw new CheckpointException("Invalid household import stock");
                    remaining-=e.Quantity;
                    continue;
                }
                if (e.Type=="InstitutionImport")
                {
                    if (Policy?.Institutions==null || e.Phase!=6 || e.Tick>=next || e.Quantity<=0 || e.Quantity>remaining ||
                        e.AmountMinor!=e.Quantity*ConsumerImportPrice(e.ItemId,e.Tick))
                        throw new CheckpointException("InvalidInstitutionImport");
                    remaining-=e.Quantity;
                    continue;
                }
                long price = ImportPrice(rule, e.Tick);
                bool delegated = Living!=null && e.Phase==5;
                if (!delegated && e.Phase != 1 || e.Tick >= next || e.Quantity <= 0 || e.Quantity > remaining ||
                    e.AmountMinor != checked(e.Quantity * price) || e.ActorId is not { } owner ||
                    !_importPickups.TryGetValue(owner.Value, out var pickup) || pickup.Value != e.EntityId ||
                    e.CommandId is not { } id || !delegated && !receipts.Add(id) || !_seenCommands.TryGetValue(id, out var command) ||
                    command.ActorId != owner || !_results.TryGetValue(id, out var result) || result.Status != ResultStatus.Accepted ||
                    (delegated ? command.Action.Kind!=ActionKind.SetSupplyPolicy || result.AppliedTick>e.Tick ||
                        command.Action.Mandate is not {Capital:true,Paused:false} mandate || mandate.CeilingMinor<price :
                    command.Action.Kind != ActionKind.BuyImport ||
                    command.Action.ItemId != rule.ItemId || command.Action.Quantity != e.Quantity ||
                    !MeetsImportLimit(command.Action, price) ||
                    result.AppliedTick != e.Tick))
                    throw new CheckpointException("InvalidImportReceipt");
                remaining -= e.Quantity;
            }
            if (recalled || !_imports.TryGetValue(rule.ItemId,out var actual) ||
                actual.ItemId!=rule.ItemId || actual.Remaining!=remaining || actual.NextRefreshTick!=next || next<=Tick)
                throw new CheckpointException("InvalidImportStock");
            _expectedImports[rule.ItemId]=actual;
        }
        // С обеих сторон учитываем все новые строки, даже если на другой стороне нет движения.
        for(int i=_checkedImportPayments;i<payments.Count;i++)
            _importPaymentSum=checked(_importPaymentSum+payments[i].AmountMinor);
        if(_importReceiptSum!=_importPaymentSum) throw new CheckpointException("ProductionContentReceiptMismatch");
        _checkedImportPayments=payments.Count;
        _checkedImports=_events.Count;
    }

    private bool MeetsImportLimit(GameAction action, long price) => Content!.Trade is null ||
        action.MaximumPriceMinor == 0 || action.MaximumPriceMinor >= price;
}
