namespace Simulation.Core;

/// <summary>Опциональные правила снабжения. Отсутствие секции оставляет прежнюю экономику.</summary>
public sealed record EnterpriseSupplyRules(long CartPriceMinor, long CartCapacity, int StartBatches,
    bool CartEnabled = true, bool Replenish = true, bool Invest = true, bool Mechanization = true,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool IndustrialPlanning = false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool UseLegacyInvestment = false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? InvestmentHorizonTicks = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? StrategicHorizonTicks = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ContinuousSupplyRules? Continuous = null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool CityPlanning = false,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    bool CurbsideDelivery = false)
{
    internal void Validate(EconomicRules rules)
    {
        Continuous?.Validate(rules.Workshops?.IndustrialPace==5);
        if (Continuous is not null && rules.Workshops is not { RecipeStaffing: true } ||
            CartPriceMinor <= 0 || CartCapacity <= 0 || StartBatches is < 1 or > 3 ||
            InvestmentHorizonTicks is < 1 or > 1000000 || StrategicHorizonTicks is < 1 or > 1000000 ||
            rules.ProvincialSupport is not { Applies: true } || rules.Fleet is null || rules.Development is null)
            throw new ArgumentException("Invalid enterprise supply rules");
    }
}

// Груз находится в единственном инвентаре владельца. Отцепить можно только пустую тележку.
// При движении координата берётся от владельца, при парковке фиксируется в мире.
public sealed record HandcartView(ParticipantId Owner, Cell Position, bool Attached);

public sealed partial class SimulationEngine
{
    private readonly Dictionary<long, HandcartView> _handcarts = [];
    public HandcartView? HandcartOf(ParticipantId id) => _handcarts.GetValueOrDefault(id.Value) is { } cart
        ? cart.Attached ? cart with { Position = _actors[id.Value].Position } : cart
        : null;

    private bool AttachedCart(long id) => _handcarts.GetValueOrDefault(id)?.Attached == true;
    private long PersonalCapacity(long id) => AttachedCart(id) ? EconomyRules.EnterpriseSupply!.CartCapacity
        : _config.Participants.Single(p => p.Id == id).InventoryCapacity;

    private void ChangeHandcart(ActorState actor, CommandEnvelope command)
    {
        if (EconomyRules.EnterpriseSupply is not { CartEnabled:true } rules) throw new RuleViolation("NotAvailable");
        if (EconomyRules.FreeTrade && command.Action.Kind == ActionKind.BuyHandcart)
        {
            if (_handcarts.ContainsKey(actor.Id)) throw new RuleViolation("NotAvailable");
            var payment = _economy.Begin(Tick);
            payment.DebitExternal(actor.Account,rules.CartPriceMinor,"HandcartPurchase");
            payment.Commit();
            _handcarts.Add(actor.Id,new(new(actor.Id),Dealer.Entry,false));
            Emit("HandcartPurchased",actor.Id,actor.Inventory,money:rules.CartPriceMinor,command:command.CommandId);
            return;
        }
        RequireIdle(actor);
        RequireActionLocation(actor,command.Action);
        if (DrivenVehicle(actor.Id) is not null) throw new RuleViolation("VehicleBusy");
        bool buy = command.Action.Kind == ActionKind.BuyHandcart;
        bool park = command.Action.Kind == ActionKind.ParkHandcart;
        var bag = _economy.Inventories[actor.Inventory];
        if (park && (bag.Stock.Count != 0 || bag.Incoming > 0)) throw new RuleViolation("UnloadHandcartFirst");
        var tx = _economy.Begin(Tick);
        if (buy) tx.DebitExternal(actor.Account,rules.CartPriceMinor,"HandcartPurchase");
        tx.SetCapacity(actor.Inventory,park ? _config.Participants.Single(p => p.Id == actor.Id).InventoryCapacity : rules.CartCapacity);
        tx.Commit();
        _handcarts[actor.Id] = new(new(actor.Id),actor.Position,!park);
        Emit(buy ? "HandcartPurchased" : park ? "HandcartParked" : "HandcartAttached",
            actor.Id,actor.Inventory,money:buy ? rules.CartPriceMinor : 0,command:command.CommandId);
    }

    private HandcartView[]? CaptureHandcarts() => _handcarts.Count == 0 ? null
        : _handcarts.Keys.Order().Select(id => HandcartOf(new(id))!).ToArray();

    private void RestoreHandcarts(HandcartView[]? carts)
    {
        bool initial = Policy?.Development?.StartingCart == true;
        _handcarts.Clear();
        foreach (var cart in carts ?? [])
        {
            if (cart is null || EconomyRules.EnterpriseSupply is not { CartEnabled:true } rules ||
                !_actors.TryGetValue(cart.Owner.Value,out var actor) || !_map.Walkable(cart.Position) ||
                cart.Attached && (DrivenVehicle(actor.Id) is not null || actor.Position != cart.Position) ||
                !_handcarts.TryAdd(actor.Id,cart) || _events.Count(e => e.Type == "HandcartPurchased" &&
                    e.ActorId == cart.Owner && e.AmountMinor == rules.CartPriceMinor && e.EntityId == actor.Inventory) != (initial ? 0 : 1))
                throw new CheckpointException("InvalidHandcart");
        }
        if (initial && _handcarts.Count != _actors.Count ||
            _events.Count(e => e.Type == "HandcartPurchased") != (initial ? 0 : _handcarts.Count))
            throw new CheckpointException("InvalidHandcartCount");
    }
}
