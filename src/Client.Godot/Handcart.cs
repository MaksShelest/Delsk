using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class FleetPanel
{
    private Label? _cartHint;
    private Button? _cartCommand;
    private Button? _cartMap;
    private Cell _cartPosition;
    private GameAction _cartAction = new(ActionKind.BuyHandcart);

    private void BuildCartControls()
    {
        var box = new VBoxContainer { Name="CartControls" };
        AddChild(GameUi.Card(box));
        MoveChild(box.GetParent(),0);
        _cartHint = GameUi.Hint("");
        box.AddChild(_cartHint);
        var row = TabletDesign.Flow();
        box.AddChild(row);
        _cartCommand = GameUi.Button("CartCommand","",()=>{});
        GameUi.Command(_cartCommand,() =>
        {
            if (_openDealer!=null && _cartAction.Kind==ActionKind.BuyHandcart){ShowCatalog();return;}
            if (_pending || !_access(_cartAction).Allowed) return;
            _pending = true;
            _submit(_cartAction);
        });
        row.AddChild(_cartCommand);
        _cartMap = GameUi.Button("CartLocation",L("На карте","Locate"),()=>ShowOnMap?.Invoke(_cartPosition));
        row.AddChild(_cartMap);
    }

    private void RefreshCart(PlayerView view,bool pending,Cell dealer)
    {
        if (_cartHint is null || view.Economy?.EnterpriseSupply is not { } rules) return;
        var bag = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        bool buy = view.Handcart is null, park = view.Handcart?.Attached == true;
        _cartPosition = view.Handcart?.Position ?? dealer;
        _cartAction = new(buy ? ActionKind.BuyHandcart : park ? ActionKind.ParkHandcart : ActionKind.AttachHandcart);
        string why = view.Fleet!.Vehicles.Any(v => v.Vehicle.Driver == view.Participant.Id.Value) ? L("Выйдите из машины.","Leave the vehicle.") :
            park && bag.OccupiedVolume + bag.ReservedCapacity > 0 ? L("Сначала разгрузите тележку.","Unload the cart first.") :
            buy && view.AvailableCashMinor < rules.CartPriceMinor ? L("Не хватает денег.","Insufficient funds.") :
            !_access(_cartAction).Allowed ? buy ? L("Подойдите к входу в автосалон.","Visit the dealer entrance.") :
                L("Подойдите к тележке.","Walk up to the cart.") :
            view.Participant.Busy ? L("Дождитесь конца действия.","Wait until the current action ends.") : "";
        _cartHint.Text = L("Ручная тележка","Handcart") + " · " +
            (park ? bag.OccupiedVolume + "/" : L("общая вместимость ","total capacity ")) + rules.CartCapacity +
            "  " + (why.Length > 0 ? why : L("Пешком, без сборов. Перед посадкой оставьте тележку.","On foot, toll free. Park before boarding."));
        _cartCommand!.Text = buy ? L("Купить · ","Buy · ") + PlayerText.Money(rules.CartPriceMinor,_language) :
            park ? L("Оставить тележку","Park cart") : L("Взять тележку","Attach cart");
        _cartCommand.Disabled = pending || why.Length > 0;
        if(buy && _openDealer!=null)
        {
            _cartCommand.Text=L("Тележки в автосалоне","Handcarts at dealer");
            _cartCommand.Disabled=pending;
        }
        _cartMap!.Visible = !park;
    }
}

public partial class PresentationStage
{
    private readonly Dictionary<long,Node3D> _handcarts = [];

    private void DropHandcart(long owner)
    {
        if (!_handcarts.Remove(owner,out var node)) return;
        node.GetParent().RemoveChild(node);
        node.QueueFree();
    }

    private void ShowHandcart(Mover mover,PresentationActor actor)
    {
        bool attached=WorldSkins.Nature!=null && actor.Handcart is {Attached:true};
        if(mover.Towing!=attached)
        {
            mover.Towing=attached;
            ResetLimbs(mover);
        }
        var walker=mover.Node;
        if (actor.Handcart is not { } cart) { DropHandcart(actor.Id); return; }
        var parent = cart.Attached ? walker : this;
        if (!_handcarts.TryGetValue(actor.Id,out var model))
        {
            model = WorldSkins.Nature?.Handcart() ?? WorldModels.Handcart();
            parent.AddChild(model);
            _handcarts[actor.Id] = model;
        }
        else if (model.GetParent() != parent) model.Reparent(parent,false);
        model.Position = cart.Attached ? new(0,0,.32f) : new(cart.Position.X+.2f,0,cart.Position.Z+.14f);
    }
}

public static partial class WorldModels
{
    // Лёгкая двухколёсная тележка. Локальная ось -Z совпадает с направлением шага.
    public static Node3D Handcart()
    {
        var cart = new Node3D { Name="Handcart" };
        var wood = new Color("d89243");
        var rim = new Color("ffcb73");
        var frame = new Color("355e60");
        Box(cart,new(.22f,.035f,.255f),wood,new(0,.098f,0));
        foreach (float side in new[] { -1f, 1f })
        {
            Box(cart,new(.018f,.072f,.25f),wood,new(side*.1f,.143f,0));
            Box(cart,new(.022f,.016f,.255f),rim,new(side*.1f,.185f,0));
            Box(cart,new(.185f,.073f,.018f),wood,new(0,.143f,side*.117f));
            Cylinder(cart,.077f,.033f,new("303b43"),new(side*.125f,.078f,.02f)).RotationDegrees = new(0,0,90);
            Cylinder(cart,.049f,.035f,frame,new(side*.128f,.078f,.02f)).RotationDegrees = new(0,0,90);
            Cylinder(cart,.021f,.043f,rim,new(side*.128f,.078f,.02f)).RotationDegrees = new(0,0,90);
            Part(cart,new BoxMesh { Size = new(.016f,.018f,.21f) },frame,new(side*.073f,.136f,-.176f)).RotationDegrees = new(21,0,0);
        }
        Box(cart,new(.196f,.023f,.021f),frame,new(0,.174f,-.272f));
        return cart;
    }
}
