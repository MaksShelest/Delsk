using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class SupplyPanel : VBoxContainer
{
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly Func<GameAction,ActionAccess> _access;
    private readonly OptionButton _product=Picker(),_buyer=Picker(),_order=Picker(),_goods=Picker();
    private readonly SpinBox _limit=Number(100),_minimum=Number(10),_duration=Number(5000),
        _keep=Number(0),_price=Number(1),_collect=Number(10),_units=Number(1);
    private readonly Label _terms=GameUi.Text(),_packing=GameUi.Text(),_service=GameUi.Text(),_receipts=GameUi.Text();
    private readonly List<(Button Button,Func<GameAction?> Action)> _actions=[];
    private (long Plant,string Item)[] _products=[];
    private (InventoryId Id,StockView Stock)[] _stock=[];
    private WholesaleView[] _orders=[];
    private long[] _buyers=[];
    private PlayerView? _view;
    private bool _pending;
    private string L(string ru,string en)=>PlayerText.Local(_language,ru,en);
    private string Item(string item)=>PlayerText.Item(_language,item);
    private static OptionButton Picker()=>new(){FitToLongestItem=false,ClipText=true,SizeFlagsHorizontal=SizeFlags.ExpandFill};
    private static SpinBox Number(int value)=>new(){MinValue=1,MaxValue=1000000,Step=1,Value=value,CustomMinimumSize=new(128,42)};
    private static void Choices(OptionButton picker,string[] rows)
    {
        if(picker.ItemCount==rows.Length&&rows.Select((r,i)=>picker.GetItemText(i)==r).All(b=>b))return;
        var old=picker.Selected<0?"":picker.GetItemText(picker.Selected);
        picker.Clear();
        foreach(var row in rows)picker.AddItem(row);
        if(rows.Length>0)picker.Select(Math.Max(0,Array.IndexOf(rows,old)));
    }

    public SupplyPanel(ScenarioDefinition scenario,string language,Action<GameAction> submit,Func<GameAction,ActionAccess> access)
    {
        _scenario=scenario;
        _language=language;
        _access=access;
        void Act(Container row,ActionKind kind,string title,Func<GameAction?> read)
        {
            var button=GameUi.Button(kind.ToString()+_actions.Count,title,()=>
            {
                if(!_pending&&read() is {} a&&access(a).Allowed)submit(a);
            });
            row.AddChild(button);
            _actions.Add((button,read));
        }
        void Field(Container row,string name,SpinBox input)
        {
            row.AddChild(GameUi.Hint(name));
            row.AddChild(input);
            input.ValueChanged+=_=>Refresh();
        }
        AddChild(GameUi.Text(L("Оптовое предложение","Wholesale offer"),20));
        AddChild(GameUi.Hint(L("Товар с выхода цеха и покупатель. Оплата при получении. Выпуск остаётся свободным до выдачи.",
            "Select a workshop product and a buyer. Payment on collection. No stock held before pickup.")));
        bool living=scenario.Economy?.Industry?.Supply?.Living!=null;
        if(living) AddChild(GameUi.Hint(L("Открытый лот доступен всем. Можно заранее оплатить партию и вывезти её позже.",
            "Public lots are open to everyone. Pay first and collect the goods later.")));
        AddChild(_product);
        AddChild(_buyer);
        var terms=TabletDesign.Flow();
        AddChild(terms);
        _price.MinValue=.01;
        _price.Step=.01;
        _duration.MaxValue=scenario.Economy!.Industry!.Supply!.MaxTerm;
        _duration.MinValue=2;
        _keep.MinValue=0;
        _keep.Value=0;
        if(living) Field(terms,L("Оставить на складе","Keep in stock"),_keep);
        else _keep.Free();
        Field(terms,L("Цена за штуку","Unit price"),_price);
        Field(terms,L("Всего","Limit"),_limit);
        Field(terms,L("Мин. партия","Minimum"),_minimum);
        Field(terms,L("Тиков","Ticks"),_duration);
        Act(terms,ActionKind.OfferWholesale,L("Предложить","Offer"),()=>_buyer.Selected<0||_product.Selected<0?null:
            new(ActionKind.OfferWholesale,Building:new(_products[_product.Selected].Plant),ItemId:_products[_product.Selected].Item,
                UnitPriceMinor:PlayerDesk.MinorFromCoins(_price.Value),Quantity:(long)_limit.Value,
                Wholesale:new(_buyers[_buyer.Selected],(long)_minimum.Value,(int)_duration.Value,living?(long)_keep.Value:0)));
        AddChild(_order);
        AddChild(_terms);
        var actions=TabletDesign.Flow();
        AddChild(actions);
        GameAction? Order(ActionKind kind)=>_order.Selected<0?null:new(kind,ContractId:_orders[_order.Selected].Order.Id,
            Quantity:kind==ActionKind.CollectWholesale?(long)_collect.Value:0);
        Act(actions,ActionKind.AcceptWholesale,L("Принять","Accept"),()=>Order(ActionKind.AcceptWholesale));
        Act(actions,ActionKind.EndWholesale,L("Прекратить","End"),()=>Order(ActionKind.EndWholesale));
        Field(actions,L("Штук","Units"),_collect);
        Act(actions,ActionKind.CollectWholesale,L("Оплатить и забрать на месте","Pay and collect here"),()=>Order(ActionKind.CollectWholesale));
        if(living) Act(actions,ActionKind.CollectWholesale,L("Оплатить под самовывоз","Pay for later pickup"),
            ()=>Order(ActionKind.CollectWholesale) is {} a ? a with {Enabled=true} : null);
        AddChild(_receipts);
        AddChild(GameUi.Text(L("Упаковка на складе","Stock packaging"),20));
        AddChild(_goods);
        AddChild(_packing);
        var boxes=TabletDesign.Flow();
        AddChild(boxes);
        Field(boxes,L("Штук","Units"),_units);
        GameAction? Pack(bool seal)=>_goods.Selected<0?null:new(ActionKind.PackGoods,Source:_stock[_goods.Selected].Id,
            ItemId:_stock[_goods.Selected].Stock.ItemId,Quantity:(long)_units.Value,Enabled:seal);
        Act(boxes,ActionKind.PackGoods,L("Упаковать","Pack"),()=>Pack(true));
        Act(boxes,ActionKind.PackGoods,L("Вскрыть группы","Open groups"),()=>Pack(false));
        AddChild(GameUi.Hint(L("Тара со входа или из сервисного отсека. Вскрытие целой коробки требует свободного места. Тара одноразовая.",
            "Boxes come from input or service stock. Opening a whole box requires space. Boxes are single use.")));
        AddChild(GameUi.Text(L("Обслуживание предприятий","Workshop maintenance"),20));
        AddChild(_service);
        foreach(var p in new[]{_product,_buyer,_order,_goods})p.ItemSelected+=_=>Refresh();
    }
public void ShowData(PlayerView view,bool pending)
    {
        if(view.Retail is not {} retail)return;
        _view=view;
        _pending=pending;
        var supply=_scenario.Economy!.Industry!.Supply!;
        _buyers=[.._scenario.Participants.Select(p=>p.Id).Where(id=>id!=view.Participant.Id.Value)];
        if (supply.Living!=null) _buyers=[0,.._buyers];
        string Buyer(long id)=>id==0?L("Открытый лот","Public lot"):WorldSkins.ActorName(id,_language);
        Choices(_buyer,[.._buyers.Select(Buyer)]);
        _products=[..view.Buildings.Where(b=>b.Kind==BuildingKind.Production).SelectMany(b=>
            _scenario.Economy.Development!.Industries.Single(i=>i.Id==b.TypeId).Products.Select(p=>(b.Id.Value,p.ItemId)))];
        Choices(_product,[.._products.Select(p=>$"№{p.Plant} · {Item(p.Item)}")]);
        _orders=[..retail.Wholesale];
        Choices(_order,[.._orders.Select(p=>$"№{p.Order.Id} · {Item(p.Order.Item)} · {WorldSkins.ActorName(p.Order.Seller,_language)} → {Buyer(p.Order.Buyer)}")]);
        _stock=[..view.Inventories.Where(i=>i.Id==view.Participant.InventoryId||view.Buildings.Any(b=>b.InputId==i.Id||b.OutputId==i.Id))
            .SelectMany(i=>i.Stock.Where(s=>supply.PerBox(s.ItemId)>0).Select(s=>(i.Id,s)))];
        Choices(_goods,[.._stock.Select(p=>$"№{p.Id.Value} · {Item(p.Stock.ItemId)}")]);
        _receipts.Text=string.Join("\n",retail.Waiting.Select(r=>L("К выдаче ","Paid pickup ")+Item(r.Item)+" ×"+r.Remaining+
            $" ({r.Position.X}, {r.Position.Z}) · "+(view.Tick-r.Tick>=supply.ReceiptTicks?
            L("Пора забрать. Право сохранено.","Ready for pickup. Still yours."):
            L("до напоминания ","reminder in ")+(supply.ReceiptTicks-view.Tick+r.Tick))));
        _service.Text=string.Join("\n",retail.Service.Where(c=>c.Kind=="plant").Select(c=>
            $"№{c.Id} · {c.Condition/100.0:0.##}% · "+L("выработка ","production ")+c.Efficiency+"%\n"+
            string.Join(" · ",c.Parts.Select(p=>Item(p.Item)+" ×"+p.Stock+(p.Due>0?L(" · долг "," · owed ")+p.Due:
                L(" · тиков "," · ticks ")+p.Ticks)))));
        Refresh();
    }

    private void Refresh()
    {
        if(_view==null)return;
        var pick=_order.Selected<0?null:_orders[_order.Selected];
        var w=pick?.Order;
        string status=w?.Status switch
        {
            "Active"=>L("Действует","Active"),"Expired"=>L("Истёк","Expired"),
            "Offered"=>L("Предложен","Offered"),"Completed"=>L("Выполнен","Completed"),
            "Cancelled"=>L("Прекращён","Cancelled"),_=>""
        };
        _terms.Text=w==null?L("Пока нет договоров","No orders yet"):status+
            $" · ({w.Position.X}, {w.Position.Z}) · {PlayerText.Money(w.Price,_language)} × {w.Remaining}/{w.Limit}"+
            L(" · минимум "," · min ")+w.Minimum+L(" · доступно "," · ready ")+pick!.Available+
            L(" · тики "," · ticks ")+w.Start+"–"+w.End+"\n"+
            string.Join(" · ",w.History.Select(h=>$"t{h.Tick} ×{h.Units}"+(h.Vehicle>0?$" №{h.Vehicle}":"")));
        _packing.Text=L("Нет подходящего товара","No compatible stock");
        if(_goods.Selected>=0)
        {
            var s=_stock[_goods.Selected].Stock;
            int n=_scenario.Economy!.Industry!.Supply!.PerBox(s.ItemId);
            long v=_scenario.Items.Single(i=>i.Id==s.ItemId).UnitVolume, count=(long)_units.Value;
            _packing.Text=L("В коробках ","Packed ")+s.Packed+"/"+s.Quantity+
                L(" · штук на коробку "," · per box ")+n+L(" · нужно коробок "," · boxes needed ")+((count+n-1)/n)+
                L(" · объём партии "," · lot volume ")+$"{v*count} → {SupplyRules.PackedVolume(count,v)}";
        }
        foreach(var (button,read) in _actions)
            button.Disabled=_pending||read() is not {} a||!_access(a).Allowed||a.Kind switch
            {
                ActionKind.AcceptWholesale=>w?.Status!="Offered"||w.Buyer!=_view.Participant.Id.Value,
                ActionKind.EndWholesale=>w?.Status is not ("Offered" or "Active") ||
                    w.Seller!=_view.Participant.Id.Value && w.Buyer!=_view.Participant.Id.Value,
                ActionKind.CollectWholesale=>w?.Status!="Active"||w.Seller==_view.Participant.Id.Value||a.Quantity<Math.Min(w.Minimum,w.Remaining)||pick!.Available<a.Quantity,
                ActionKind.OfferWholesale=>_minimum.Value>_limit.Value,
                _=>false
            };
    }
}
