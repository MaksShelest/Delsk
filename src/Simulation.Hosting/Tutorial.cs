using Simulation.Core;

namespace Simulation.Hosting;

// Числа сохраняются рядом с настройками карты. Новые шаги добавляются с новыми номерами.
public enum Lesson
{
    Move = 10, Camera, Map,
    Support = 20, Parcel, Materials, Build, Card,
    Enable = 30, Staff, Batch,
    Cargo = 40, Exchange, Sale,
    Gather = 50, Refill, Cart,
    Offers = 60, Purchase, Order, Delivery,
    Fleet = 70, Machine, Place, Route, Trip,
    Experience = 80, Expansion, Line, Technology,
    City = 90, Vote
}

public sealed record TutorialMemory(Lesson[] Done, Lesson[] Skipped, bool Disabled, int Focus, long Tick);

/// <summary>Личная памятка. Не часть мира, не условие команды. Подтверждения и пропуски различаются.</summary>
public sealed class TutorialProgress
{
    private static readonly Lesson[] Lessons = Enum.GetValues<Lesson>();
    private readonly HashSet<Lesson> _done = [];
    private readonly HashSet<Lesson> _skipped = [];
    public bool Disabled { get; set; }
    public int Focus { get; private set; }
    public static int Chapter(Lesson step) => (int)step / 10;
    public static IEnumerable<Lesson> InChapter(int number) => Lessons.Where(s => Chapter(s) == number);
    public bool Done(Lesson step) => _done.Contains(step);
    public bool Skipped(Lesson step) => _skipped.Contains(step);
    public bool Pending(Lesson step) => !Done(step) && !Skipped(step);
    public bool Note(Lesson step)
    {
        if (!_done.Add(step)) return false;
        _skipped.Remove(step);
        if (Focus > 0 && !InChapter(Focus).Any(Pending)) Focus = 0;
        return true;
    }
    public void Skip(Lesson step)
    {
        if (!Done(step)) _skipped.Add(step);
        if (Focus > 0 && !InChapter(Focus).Any(Pending)) Focus = 0;
    }
    public void Follow(int chapter)
    {
        if (chapter is < 0 or > 9) throw new ArgumentOutOfRangeException(nameof(chapter));
        Focus = chapter;
        Disabled = false;
        if (chapter != 0) _skipped.RemoveWhere(s => Chapter(s) == chapter);
    }
    public void Restart()
    {
        _done.Clear();
        _skipped.Clear();
        Follow(0);
    }
    public TutorialMemory Capture(long tick) => new([.._done.Order()], [.._skipped.Order()], Disabled, Focus, tick);
    public static TutorialProgress Restore(TutorialMemory? memory, long tick)
    {
        if (memory is null || memory.Focus is < 0 or > 9 || memory.Tick < 0 ||
            memory.Done is null || memory.Skipped is null || memory.Done.Length > Lessons.Length ||
            memory.Skipped.Length > Lessons.Length || !memory.Done.All(Enum.IsDefined) ||
            !memory.Skipped.All(Enum.IsDefined) || memory.Done.Intersect(memory.Skipped).Any()) return new();
        var result = new TutorialProgress { Disabled = memory.Disabled, Focus = memory.Focus };
        result._skipped.UnionWith(memory.Skipped);
        // При восстановлении старой резервной копии экономические факты перечитываются из мира.
        if (memory.Tick <= tick) result._done.UnionWith(memory.Done);
        return result;
    }

    /// <summary>Читается тот же прирост публичных событий, что и у HUD, без повторного обхода истории.</summary>
    public bool Observe(PublicSimulationEvent e, PlayerView view, ScenarioDefinition scenario)
    {
        if (e.ActorId != view.Participant.Id) return false;
        switch (e.Type)
        {
            case "HarvestCompleted" or "PersonalEquipmentHarvestCompleted" when e.Quantity > 0:
                return Note(Lesson.Gather);
            case "ProductionCompleted" when e.Quantity > 0:
                return Note(Lesson.Batch);
            case "StockTransferred" when e.Quantity > 0:
                if (view.Enterprises.Any(x => x.InputId.Value == e.EntityId &&
                    scenario.Recipes.Any(r => r.Id == x.RecipeId && r.Uses(e.ItemId)))) return Note(Lesson.Refill);
                if (e.EntityId == view.Participant.InventoryId.Value && IsProduct(e.ItemId)) return Note(Lesson.Cargo);
                return false;
            case "LogisticsInputReceived" or "LogisticsProductionReceived" when e.Quantity > 0:
                return Note(Lesson.Refill);
            case "CapitalSaleSettled" when e.Quantity > 0 && e.AmountMinor > 0 && IsProduct(e.ItemId):
                return Note(Lesson.Sale);
            case "BuyOfferPublished": return Note(Lesson.Order);
            case "HandcartPurchased": return Note(Lesson.Cart);
            case "LogisticsTripCompleted": return Note(Lesson.Trip);
            default: return false;
        }

        bool IsProduct(string item) => Done(Lesson.Batch) && view.Enterprises.Any(x =>
            scenario.Recipes.Any(r => r.Id == x.RecipeId && r.OutputItem == item));
    }

    public bool Observe(PlayerView view, ScenarioDefinition scenario)
    {
        int initial = _done.Count;
        var me = view.Participant;
        if (Pending(Lesson.Move) && scenario.Participants.Any(p => p.Id == me.Id.Value && p.Position != me.Position)) Note(Lesson.Move);
        if (view.ProvincialProgram is { Status: not "Offered" } program)
        {
            Note(Lesson.Support);
            if (program.ParcelRemaining == 0) Note(Lesson.Parcel);
            if (program.SupplyCollected) Note(Lesson.Materials);
        }
        if (view.Enterprises.Length > 0)
        {
            Note(Lesson.Build);
            if (view.Enterprises.Any(e => e.Enabled)) Note(Lesson.Enable);
            if (view.Enterprises.Any(e => e.Staff > 0)) Note(Lesson.Staff);
            if (view.Enterprises.Any(e => e.CompletedBatches > 0)) Note(Lesson.Batch);
            if (Done(Lesson.Batch))
            {
                Note(Lesson.Enable);
                Note(Lesson.Staff);
                if (Pending(Lesson.Cargo) && view.Inventories.Any(i => i.Id == me.InventoryId && i.Stock.Any(s =>
                    s.Quantity > 0 && view.Enterprises.Any(e => scenario.Recipes.Any(r => r.Id == e.RecipeId && r.OutputItem == s.ItemId)))))
                    Note(Lesson.Cargo);
            }
            if (view.Enterprises.Any(e => e.Level > 1)) Note(Lesson.Expansion);
            if (view.Enterprises.Any(e => !e.Workshops.IsDefault && e.Workshops.Length > 1)) Note(Lesson.Line);
        }
        if (view.Handcart is not null) Note(Lesson.Cart);
        if (view.ProductionContent?.Pickup is not null || view.Market?.Allocations.Any(a => a.Buyer == me.Id) == true)
            Note(Lesson.Purchase);
        if (view.Market?.Allocations.Any(a => a.Buyer == me.Id && a.CollectedQuantity > 0) == true ||
            view.Contracts?.Any(c => c.Buyer == me.Id && c.DeliveredQuantity > 0) == true)
        {
            Note(Lesson.Purchase);
            Note(Lesson.Delivery);
        }
        if (view.BuyOffers?.Any(o => o.Buyer == me.Id) == true) Note(Lesson.Order);
        if (view.Equipment?.Length > 0 || view.Fleet?.Vehicles.Any() == true) Note(Lesson.Machine);
        if (view.Equipment?.Any(e => e.Deployed == true || e.CompletedCycles > 0) == true) Note(Lesson.Place);
        if (view.Logistics.Any(l => l.Enabled || l.InboundEnabled || l.CompletedTrips > 0 || l.Queue.Any(q => q.Enabled))) Note(Lesson.Route);
        if (view.Logistics.Any(l => l.CompletedTrips > 0)) Note(Lesson.Trip);
        if (view.Development?.Experience.Any(e => e.Owner == me.Id && e.Total > 0) == true) Note(Lesson.Experience);
        if (view.ProductionContent?.Technologies.Any(t => t.Version > 1) == true) Note(Lesson.Technology);
        if (view.Elections.OwnChoice.HasValue || view.Elections.Results.LastOrDefault()?.Ballots.Any(b => b.Voter == me.Id) == true)
            Note(Lesson.Vote);
        return initial != _done.Count;
    }

    /// <summary>Автоподбор не требует необязательной покупки, роста уровня или ожидания выборов.</summary>
    public Lesson? Current(PlayerView view)
    {
        if (Disabled) return null;
        if (Focus > 0)
            foreach (var lesson in InChapter(Focus)) if (Pending(lesson)) return lesson;
        foreach (var step in Lessons)
        {
            if (!Pending(step)) continue;
            bool available = step switch
            {
                Lesson.Support or Lesson.Materials => view.ProvincialProgram is not null && !Done(Lesson.Build),
                Lesson.Parcel => !Done(Lesson.Build),
                Lesson.Card or Lesson.Enable or Lesson.Staff or Lesson.Batch => view.Enterprises.Length > 0,
                Lesson.Cargo or Lesson.Exchange or Lesson.Sale => Done(Lesson.Batch) && !Done(Lesson.Sale),
                Lesson.Gather or Lesson.Refill => view.Enterprises.Length > 0,
                Lesson.Cart or Lesson.Order or Lesson.Purchase or Lesson.Machine or Lesson.Technology => false,
                Lesson.Delivery => view.PurchaseGuides.Length > 0 || view.Contracts?.Any(c =>
                    c.Buyer == view.Participant.Id && c.RemainingQuantity > 0) == true,
                Lesson.Fleet => view.Fleet is not null,
                Lesson.Place => view.Equipment?.Length > 0,
                Lesson.Route => view.Fleet?.Vehicles.Any(v => v.Model.EquipmentTypeId is null && !v.Model.MaterialsOnly) == true,
                Lesson.Trip => view.Logistics.Any(l => l.Trip is not null),
                Lesson.Experience => view.Enterprises.Length > 0 && view.Development is not null,
                Lesson.Expansion => view.Development is { } development && view.Buildings.Any(b =>
                    b.Kind == BuildingKind.Production && development.Experience.Any(e => e.Industry == b.TypeId &&
                    e.Owner == view.Participant.Id && development.Rules.CanConstructLevel(b.TypeId, 2, e.Total))),
                Lesson.Line => Done(Lesson.Expansion),
                Lesson.Vote => view.Elections.Voting is not null,
                _ => true
            };
            if (available) return step;
        }
        return null;
    }
}
