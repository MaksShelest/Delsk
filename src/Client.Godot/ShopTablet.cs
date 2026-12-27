using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class ShopTablet : VBoxContainer
{
    private sealed record Product(long Shop,long Seller,string Item,long Price,long Stock,long Limit,Cell Where);
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly Action<GameAction> _submit;
    private readonly HFlowContainer _filters=TabletDesign.Flow();
    private readonly VBoxContainer _body=new();
    private readonly LineEdit _search=new(){PlaceholderText="Поиск товара",CustomMinimumSize=new(170,42),ClearButtonEnabled=true};
    private readonly OptionButton _sort=new(),_category=new(),_seller=new();
    private readonly SpinBox _quantity=Amount(1);
    private PlayerView? _view;
    private LocalPrice[] _prices=[];
    private string _last="";
    private int _page=1;
    private bool _pending;
    private long _shop;
    private Product? _selected;
    private GameAction? _property;
    private string _item="wood";
    private int _offset;
    public event Action<Cell>? Guide;
    public event Action? Fleet;
    private string L(string ru,string en)=>PlayerText.Local(_language,ru,en);
    private string Item(string item)=>PlayerText.Item(_language,item);
    private string Money(decimal amount)=>PlayerText.Money(amount,_language);
    private string SellerName(long owner)=>owner==0?L("Столица","Capital"):WorldSkins.ActorName(owner,_language);
    private static SpinBox Amount(double value,double min=1,double step=1)=>new(){MinValue=min,MaxValue=1000000,Step=step,
        Value=value,UpdateOnTextChanged=true,CustomMinimumSize=new(126,42)};
    private static string Place(Cell c)=>$"({c.X}, {c.Z})";
    private long Distance(Cell c)=>Math.Abs(c.X-_view!.Participant.Position.X)+Math.Abs(c.Z-_view.Participant.Position.Z);

    public ShopTablet(ScenarioDefinition scenario,string language,Action<GameAction> submit)
    {
        Name="ShopTablet";_quantity.Name="TradeQuantity";_search.Name="TradeSearch";_scenario=scenario;_language=language;_submit=submit;
        _search.PlaceholderText=L("Поиск товара","Find an item");
        foreach(var caption in new[]{L("По цене","Price"),L("По расстоянию","Distance"),L("По наличию","Stock")})_sort.AddItem(caption);
        foreach(var caption in new[]{L("Все товары","All items"),L("Сырьё","Materials"),L("Продукция","Products")})_category.AddItem(caption);
        _filters.AddChild(_search);_filters.AddChild(_seller);_filters.AddChild(_category);_filters.AddChild(_sort);
        _search.TextChanged+=_=>Filter();_sort.ItemSelected+=_=>Filter();_category.ItemSelected+=_=>Filter();
        _seller.ItemSelected+=i=>{_shop=_seller.GetItemMetadata((int)i).AsInt64();Filter();};
        AddChild(_filters);
        var row=TabletDesign.Flow();row.AddChild(GameUi.Text(L("Количество","Quantity")));row.AddChild(_quantity);
        _quantity.ValueChanged+=_=>Refresh(true);
        AddChild(row);AddChild(_body);
    }

    private void Filter(){_offset=0;_selected=null;Refresh(true);}
    public void FocusProperty(PlayerView view,GameAction action)
    {
        if(action.Kind==ActionKind.BuyPlot && view.Plots.FirstOrDefault(p=>p.Id==action.Plot) is {} plot &&
           _scenario.Layout?.IndustrialLots.FirstOrDefault(l=>l.Cells.Contains(plot.Position)) is {} lot &&
           IndustrialParcels.TryFrame(lot) is {} frame)
            action=PlayerDesk.BuyPlot(view.Plots.Single(p=>p.Position==frame.Anchor).Id.Value);
        _property=action;
        Refresh(true);
    }
    public void FocusShop(long shop){_shop=shop;_seller.Clear();Filter();}
    public void Page(int page){_page=page;Visible=page is 1 or 2 or 3 or 5 or 9 or 10 or 11||page==6&&_scenario.Economy?.Industry!=null;Filter();}
    public void ShowData(PlayerView view, LocalPrice[] prices,bool pending)
    {
        _view=view;_prices=prices;_pending=pending;
        if(!Visible)return;
        if(_seller.ItemCount!=view.Market!.Shops.Length+2)
        {
            _seller.Clear();
            void Option(string caption,long id){_seller.AddItem(caption);_seller.SetItemMetadata(_seller.ItemCount-1,id);if(id==_shop)_seller.Select(_seller.ItemCount-1);}
            Option(L("Все продавцы","All sellers"),0);Option(SellerName(0),-1);
            foreach(var shop in view.Market.Shops)Option(SellerName(shop.Owner.Value),shop.Id.Value);
        }
        Refresh(false);
    }
    private long Quantity=>(long)_quantity.Value;
    private void Send(GameAction action){if(_pending)return;_pending=true;_submit(action);}
    private static void Clear(Container box){foreach(var c in box.GetChildren()){box.RemoveChild(c);c.QueueFree();}}
    private void Refresh(bool force)
    {
        if(!Visible||_view?.Retail is not {} market)return;
        var view=_view;
        var signature=_page is 6 or 11?$"{view.Tick/10}|{_page}|{_pending}|{view.Participant.Position}|{view.AvailableCashMinor}":
            _page==10?
            $"{_pending}|{view.AvailableCashMinor}|{view.Participant.Busy}|{view.Participant.Position}|"+
            string.Join('|',view.Plots.Select(p=>(p.OwnerId,p.ReservedBy)))+
            string.Join('|',view.Resources.Select(r=>(r.Owner,r.Tenant,r.Reserved))) :
            _page is 3 or 9 ?
            $"{_page}|{_pending}|{view.Participant.Position}|"+string.Join('|',view.Buildings.Where(x=>x.Kind==BuildingKind.Shop))+
            string.Join('|',market.Offers.Where(x=>x.Seller==view.Participant.Id.Value))+
            string.Join('|',view.Buildings.Where(x=>x.Kind==BuildingKind.Shop && x.OwnerId==view.Participant.Id)
                .SelectMany(x=>view.Inventories.Where(i=>i.Id==x.InputId).SelectMany(i=>i.Stock)))+
            (_page==9?string.Join('|',market.Demand):"") :
            $"{_page}|{_pending}|{view.AvailableCashMinor}|{view.Participant.Position}|{view.Participant.Busy}|"+
            string.Join('|',market.Offers.Select(x=>x.ToString()))+string.Join('|',market.Waiting)+
            string.Join('|',_prices.Select(x=>(x.AvailableImports,x.CapitalSells,x.Recent)))+
            string.Join('|',view.Inventories.Select(i=>i.OccupiedVolume));
        if(!force&&_last==signature)return;
        _last=signature;
        Clear(_body);_filters.Visible=_page==1;
        _quantity.GetParent<Control>().Visible=_page is not (10 or 6);
        if(_page==6&&view.Community is {} city){City(city);return;}
        if(_page==11){Maintenance(view,market);return;}
        if(_page==10){Property(view);return;}
        if(_page==2){Waiting(view,market);return;}
        if(_page is 3 or 9){Manage(view,market);return;}
        var all=market.Offers.Where(x=>x.Shelf.Open).Select(x=>new Product(x.Shelf.Shop,x.Seller,x.Shelf.Item,
            x.Shelf.Price,x.Units,x.CanOrder,x.Position));
        if(view.ProductionContent is {} terminal)
            all=all.Concat(terminal.Rules.Imports.Select(i=>{
                long stock=terminal.Imports.First(x=>x.ItemId==i.ItemId).Remaining;
                return new Product(-1,0,i.ItemId,_prices.FirstOrDefault(p=>p.ItemId==i.ItemId)?.CapitalSells??i.UnitPriceMinor,stock,stock,terminal.Terminal);
            }));
        var rows=all.Where(x=>_page==5?x.Shop==-1:(_shop==0||x.Shop==_shop)&&
            Item(x.Item).Contains(_search.Text,StringComparison.OrdinalIgnoreCase)&&
            (_category.Selected==0||_scenario.Recipes.Any(r=>r.OutputItem==x.Item)==(_category.Selected==2)));
        var products=rows.OrderBy(x=>_sort.Selected switch{1=>Distance(x.Where),2=>-x.Stock,_=>x.Price})
            .ThenBy(x=>x.Item,StringComparer.Ordinal).ThenBy(x=>x.Shop).ToArray();
        if(_selected is {} chosen)
        {
            _body.AddChild(GameUi.Button("BackToOffers",L("‹ Все предложения","‹ Back"),()=>Filter()));
            var current=products.FirstOrDefault(x=>x.Shop==chosen.Shop&&x.Item==chosen.Item);
            if(current==null||current.Price!=chosen.Price)
                _body.AddChild(GameUi.Hint(L("Цена или наличие изменились. Выберите предложение заново.","Listing changed. Select again.")));
            else Card(view,current,true);
            return;
        }
        string title=_page==5?L("Импорт · терминал столицы","Imports · terminal"):
            _shop>0?L("Лавочка · ","Stall · ")+SellerName(view.Market!.Shops.First(x=>x.Id.Value==_shop).Owner.Value):L("Биржа · все предложения","Exchange · all offers");
        _body.AddChild(TabletDesign.Heading(title,21));
        _body.AddChild(GameUi.Hint(L("Покупайте из любой точки. После оплаты заберите товар у продавца. Расстояние указано в клетках без учёта объездов.",
            "Buy anywhere. Collect paid goods at the seller. Distance in cells excludes detours.")));
        if(products.Length==0)_body.AddChild(GameUi.Hint(L("Нет подходящих предложений.","No matching offers.")));
        _offset=Math.Min(_offset,Math.Max(0,products.Length-1));
        foreach(var p in products.Skip(_offset).Take(5))Card(view,p,false);
        if(products.Length>5)
        {
            var nav=TabletDesign.Flow();_body.AddChild(nav);
            nav.AddChild(GameUi.Button("Prev","‹",()=>{_offset=Math.Max(0,_offset-5);Refresh(true);}));
            nav.AddChild(GameUi.Text($"{_offset+1}–{Math.Min(products.Length,_offset+5)} / {products.Length}"));
            nav.AddChild(GameUi.Button("Next","›",()=>{if(_offset+5<products.Length)_offset+=5;Refresh(true);}));
        }
    }

    private string History(string item)
    {
        var p=_prices.FirstOrDefault(x=>x.ItemId==item);
        if(p==null)return "";
        string range=p.Recent.MeanMinor is {} mean?Money(mean)+$" · {Money(p.Low!.Value)}–{Money(p.High!.Value)} · {p.Recent.Units} шт.":L("нет покупок","no purchases");
        return L("Оплачено за ","Paid over ")+p.Window+L(" тиков · средняя "," ticks · mean ")+range+
            L("\nОриентир ","\nReference ")+Money(p.Reference)+(p.CapitalSells is {} cap?L(" · импорт "," · import ")+Money(cap):"");
    }

    private void Card(PlayerView v,Product p,bool confirm)
    {
        var body=new VBoxContainer();_body.AddChild(GameUi.Card(body));
        var row=new HBoxContainer();body.AddChild(row);row.AddChild(TabletDesign.Art(p.Item,new(54,54)));
        var info=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};row.AddChild(info);
        info.AddChild(TabletDesign.Heading(Item(p.Item)+"  ·  "+Money(p.Price),18));
        info.AddChild(GameUi.Text(SellerName(p.Seller)+L("  ·  в наличии "," · stock ")+p.Stock+
            $"  ·  {Place(p.Where)}  ·  {Distance(p.Where)} "+L("кл.","cells")));
        body.AddChild(GameUi.Hint(History(p.Item)));
        bool own=p.Seller==v.Participant.Id.Value;
        bool direct=confirm&&!own&&p.Shop>0&&p.Where==v.Participant.Position&&!v.Participant.Busy;
        string why=own?L("Ваша лавка","Your stall"):Quantity>p.Stock?L("Недостаточно товара","Insufficient stock"):
            Quantity*p.Price>v.AvailableCashMinor?L("Недостаточно денег","Insufficient funds"):
            Quantity>p.Limit?L("Недостаточно места для выдачи","Pickup space full"):"";
        var controls=TabletDesign.Flow();body.AddChild(controls);
        controls.AddChild(GameUi.Button("Locate",L("На карте","Locate"),()=>Guide?.Invoke(p.Where)));
        if(p.Shop>0&&!confirm&&_shop==0)controls.AddChild(GameUi.Button("Shop",L("В лавочку","Visit shop"),()=>FocusShop(p.Shop)));
        if(why.Length>0)body.AddChild(GameUi.Hint(why));
        if(confirm)
        {
            body.AddChild(GameUi.Text(L("После оплаты товар останется здесь · ","After payment collect here · ")+Place(p.Where)));
            body.AddChild(GameUi.Text($"{Quantity} × {Money(p.Price)} = {Money(p.Price*Quantity)}",20));
        }
        void Buy(bool collect)=>Send(p.Shop<0?new(ActionKind.BuyImport,ItemId:p.Item,Quantity:Quantity,MaximumPriceMinor:p.Price):
            new(ActionKind.BuyGoods,Building:new(p.Shop),ItemId:p.Item,Quantity:Quantity,UnitPriceMinor:p.Price,Enabled:collect));
        var buy=GameUi.Button("Order",confirm?L("Подтвердить оплату","Confirm payment"):L("Купить · ","Buy · ")+Money(p.Price*Quantity),
            ()=>{if(confirm)Buy(false);else{_selected=p;Refresh(true);}},true);
        buy.Disabled=_pending||own||Quantity>p.Stock||Quantity*p.Price>v.AvailableCashMinor||confirm&&Quantity>p.Limit;
        controls.AddChild(buy);
        if(direct)controls.AddChild(GameUi.Button("CollectNow",L("Купить и забрать","Buy & take"),()=>Buy(true)));
    }

    private void Waiting(PlayerView v,RetailView market)
    {
        _body.AddChild(TabletDesign.Heading(L("Оплачено · ожидает вывоза","Paid · awaiting collection"),20));
        var bag=v.Inventories.Single(i=>i.Id==v.Participant.InventoryId);
        void Pickup(long source,string item,long seller,long left,long taken,Cell position)
        {
            var box=new VBoxContainer();_body.AddChild(GameUi.Card(box));
            box.AddChild(TabletDesign.Heading(Item(item)+"  × "+left+"  ·  "+SellerName(seller),18));
            box.AddChild(GameUi.Text(Place(position)+L("  ·  осталось ","  ·  remaining ")+left+
                (seller==0?"":L("  ·  вывезено "," · collected ")+taken)));
            var actions=TabletDesign.Flow();box.AddChild(actions);
            actions.AddChild(GameUi.Button("Locate",L("На карте","Locate"),()=>Guide?.Invoke(position)));
            actions.AddChild(GameUi.Button("Truck",L("Мой транспорт","My vehicles"),()=>Fleet?.Invoke()));
            long amount=Math.Min(Quantity,Math.Min(left,(bag.Capacity-bag.OccupiedVolume-bag.ReservedCapacity)/_scenario.Items.Single(i=>i.Id==item).UnitVolume));
            var take=GameUi.Button("Take",L("Забрать ×","Collect ×")+amount,()=>Send(PlayerDesk.Transfer(source,bag.Id.Value,item,amount)),true);
            take.Disabled=position!=v.Participant.Position||amount==0||v.Participant.Busy||_pending;
            actions.AddChild(take);
        }
        foreach(var r in market.Waiting)Pickup(r.Inventory,r.Item,r.Seller,r.Remaining,r.Quantity-r.Remaining,r.Position);
        if(v.ProductionContent?.Pickup is {} source)
        {
            var warehouse=v.Inventories.Single(i=>i.Id==source);
            foreach(var s in warehouse.Stock)Pickup(source.Value,s.ItemId,0,s.Quantity,0,warehouse.Position);
        }
        if(_body.GetChildCount()==1)_body.AddChild(GameUi.Hint(L("Все покупки получены.","All purchases collected.")));
    }

    // Список содержит только открытые права. После выбора ядро заново
    // проверяет занятость всех клеток и условия программы первого завода.
    private void Property(PlayerView view)
    {
        _body.AddChild(TabletDesign.Heading(L("Участки и права на добычу","Land and resource rights"),21));
        var offers=new List<(string Name,Cell At,GameAction Action,long Cost,long Grant)>();
        if(view.Economy?.IndustrialParcels is {} policy && _scenario.Layout is {} layout)
        {
            var plots=view.Plots.ToDictionary(p=>p.Position);
            long grant=view.ProvincialProgram is {Status:"Open"} program?program.ParcelRemaining:0;
            foreach(var lot in layout.IndustrialLots)
            {
                if(IndustrialParcels.TryFrame(lot) is not {} frame ||
                    !lot.Cells.All(c=>plots.TryGetValue(c,out var p)&&PlayContext.ParcelCellFree(p,policy.CellCost())) ||
                    !IndustrialParcels.ReachesNetwork(layout,lot.Entry)) continue;
                offers.Add((L("Участок 2×3","Industrial lot 2×3"),frame.Anchor,
                    PlayerDesk.BuyPlot(plots[frame.Anchor].Id.Value),policy.ParcelCost(),grant));
            }
        }
        var parcels=_scenario.Layout?.IndustrialLots.SelectMany(l=>l.Cells).ToHashSet();
        foreach(var plot in view.Plots.Where(p=>!p.IsCorridor && p.OwnerId==null && p.ExpansionFor==null &&
                    (p.ReservedBy==null||p.ReservedBy==view.Participant.Id) &&
                    (p.ShopParticipantId==null||p.ShopParticipantId==view.Participant.Id) &&
                    (p.IsShopSite||parcels?.Contains(p.Position)!=true)))
        {
            if(plot.IsShopSite && view.Plots.Any(p=>p.IsShopSite && p.Id!=plot.Id &&
                (p.OwnerId==view.Participant.Id||p.ReservedBy==view.Participant.Id)))continue;
            offers.Add((plot.IsShopSite?L("Место для лавки","Shop site"):L("Участок","Land"),
                plot.Position,PlayerDesk.BuyPlot(plot.Id.Value),plot.PriceMinor,0));
        }
        bool open=ResourceRightsRules.Applies(view.Economy);
        foreach(var site in view.Resources.Where(s=>s.Reserved==0))
        {
            if(ResourceRightsRules.Purchasable(open,site.Public,site.Owner?.Value,site.Tenant?.Value))
                offers.Add((Item(site.ItemId)+L(" · право добычи"," · extraction rights"),site.Position,
                    new(ActionKind.BuyResource,ItemId:site.ItemId,Target:site.Position),site.PurchasePriceMinor,0));
            if(ResourceRightsRules.Leasable(open,site.Public,site.Owner?.Value,site.Tenant?.Value))
                offers.Add((Item(site.ItemId)+L(" · аренда"," · lease"),site.Position,
                    new(ActionKind.LeaseResource,ItemId:site.ItemId,Target:site.Position),site.LeasePriceMinor,0));
        }
        if(offers.Count==0){_body.AddChild(GameUi.Text(L("Нет свободных участков","No lots available")));return;}
        var picker=new OptionButton{FitToLongestItem=false,ClipText=true};
        var info=GameUi.Text();
        var controls=TabletDesign.Flow();
        var sorted=offers.OrderBy(x=>Distance(x.At)).ThenBy(x=>x.At.Z).ThenBy(x=>x.At.X).ToArray();
        foreach(var x in sorted)picker.AddItem(x.Name+" · "+Place(x.At)+" · "+Money(x.Cost));
        var buy=GameUi.Button("Acquire",L("Подтвердить покупку","Confirm purchase"),()=>Send(sorted[picker.Selected].Action),true);
        void Select(int i)
        {
            var option=sorted[i];
            _property=option.Action;
            info.Text=option.Name+" · "+Place(option.At)+" · "+Distance(option.At)+L(" кл."," cells")+
                L(" · цена "," · price ")+Money(option.Cost)+
                (option.Grant>0?L(" · покроет программа "," · grant ")+Money(Math.Min(option.Grant,option.Cost)):"");
            buy.Disabled=_pending||view.Participant.Busy||option.Cost-option.Grant>view.AvailableCashMinor;
            if(buy.Disabled)info.Text+=view.Participant.Busy?L(" · дождитесь остановки"," · finish current task"):L(" · проверьте баланс"," · check balance");
        }
        picker.ItemSelected+=index=>Select((int)index);
        int chosen=Array.FindIndex(sorted,o=>o.Action==_property);
        if(chosen<0 && _property!=null)
        {
            info.Text=L("Выбранное право уже недоступно. Выберите другое.","No longer available. Choose another listing.");
            picker.Select(-1);
            buy.Disabled=true;
        }
        else
        {
            picker.Select(Math.Max(0,chosen));
            Select(picker.Selected);
        }
        controls.AddChild(GameUi.Button("Locate",L("На карте","Locate"),()=>{if(picker.Selected>=0)Guide?.Invoke(sorted[picker.Selected].At);}));
        controls.AddChild(buy);
        _body.AddChild(picker);_body.AddChild(info);_body.AddChild(controls);
    }

    private void Manage(PlayerView v,RetailView market)
    {
        var stall=v.Buildings.FirstOrDefault(b=>b.Kind==BuildingKind.Shop);
        if(stall==null)return;
        var stock=v.Inventories.Single(i=>i.Id==stall.InputId);
        var shelves=market.Offers.Where(s=>s.Seller==v.Participant.Id.Value).ToArray();
        var offer=shelves.FirstOrDefault(s=>s.Shelf.Item==_item);
        var item=_scenario.Items.Single(i=>i.Id==_item);
        bool need=_page==9;
        _body.AddChild(TabletDesign.Heading(need?L("Спрос · без обязательств","Demand · non-binding"):
            L("Моя лавочка · уровень ","My shop · level ")+stall.Level,21));
        if(!need)
        {
            _body.AddChild(GameUi.Text(L("Склад ","Stock ")+$"{stock.OccupiedVolume}/{stock.Capacity}   ·   "+
                L("Выдача ","Pickup ")+$"{shelves.FirstOrDefault()?.PaidVolume??0}/{TradeRules.Pickup(stall.Level)}   ·   "+
                L("Товары ","Items ")+$"{shelves.Length}/{market.Slots(stall.Level)}"));
            foreach(var s in shelves)_body.AddChild(GameUi.Text(Item(s.Shelf.Item)+$" ×{s.Units} · "+Money(s.Shelf.Price)+
                L(" · продано "," · sold ")+s.Sold+" · "+Money(s.Revenue)+(stall.Level==4?L(" · прогноз на 120 тиков "," · 120 tick forecast ")+s.Forecast:"")));
        }
        var card=new VBoxContainer();_body.AddChild(GameUi.Card(card));
        var choices=new OptionButton();
        foreach(var i in _scenario.Items){choices.AddItem(Item(i.Id));if(i.Id==_item)choices.Select(choices.ItemCount-1);}
        choices.ItemSelected+=i=>{_item=_scenario.Items[i].Id;Refresh(true);};card.AddChild(choices);
        card.AddChild(GameUi.Hint(History(_item)));
        SpinBox Field(string text,double value,double min=0,double step=1){
            var row=TabletDesign.Flow();card.AddChild(row);row.AddChild(GameUi.Text(text));var field=Amount(value,min,step);row.AddChild(field);return field;}
        var price=Field(need?L("Максимальная цена","Maximum price"):L("Цена за единицу","Unit price"),(offer?.Shelf.Price??item.BasePriceMinor)/100.0,.01,.01);
        long Price()=>PlayerDesk.MinorFromCoins(price.Value);
        if(need)
        {
            var reserve=Field(L("Оставить на счёте","Keep in cash"),50,0,.01);
            var auto=new CheckBox{Text=L("Покупать до заданного запаса","Auto-buy to target")};card.AddChild(auto);
            var lower=_scenario.Economy?.Industry?.Automation==true?Field(L("Закупать при остатке до","Buy at or below"),0):null;
            var freight=lower!=null?Field(L("Перевозка за единицу в пределах цены","Freight per unit within ceiling"),0,0,.01):null;
            if(lower!=null)card.AddChild(GameUi.Hint(L("Количество сверху задаёт целевой запас. Оплаченный товар ожидает вывоза у продавца.","Quantity sets the target. Collect paid goods at the seller.")));
            void Post(long q)=>Send(new(ActionKind.PublishNeed,ItemId:_item,Quantity:q,Enabled:auto.ButtonPressed,MaximumPriceMinor:Price(),
                StockTarget:q>0&&lower!=null&&auto.ButtonPressed?new(q,(long)lower.Value):null,
                UnitPriceMinor:q>0&&freight!=null&&auto.ButtonPressed?PlayerDesk.MinorFromCoins(freight.Value):0,WageMinor:PlayerDesk.MinorFromCoins(reserve.Value)));
            card.AddChild(GameUi.Button("Post",L("Опубликовать","Post demand"),()=>Post(Quantity),true));
            card.AddChild(GameUi.Button("Remove",L("Снять","Remove"),()=>Post(0)));
            foreach(var n in market.Demand)_body.AddChild(GameUi.Text(SellerName(n.Buyer)+" · "+Item(n.Item)+$" ×{n.Quantity} · "+Money(n.Ceiling)+L(" · обеспечено "," · funded ")+n.Funded));
            return;
        }
        if(_scenario.Economy?.Industry is {} policy)
        {
            var net=GameUi.Hint("");
            void ShowNet()
            {
                long gross=checked(Price()*Quantity);
                long tax=policy.TaxOn(gross,market.TaxCarry).Tax;
                net.Text=L("Продажа ","Sale ")+Money(gross)+L("  ·  налог ","  ·  tax ")+Money(tax)+
                    L("  ·  поступит ","  ·  net ")+Money(gross-tax);
            }
            price.ValueChanged+=_=>ShowNet();
            card.AddChild(net);ShowNet();
        }
        var target=stall.Level>=2?Field(L("Цель пополнения","Restock target"),offer?.Shelf.Target?.Units??0):null;
        var keep=stall.Level>=2&&_scenario.Economy?.Industry?.Automation==true?
            Field(L("Оставлять у источника","Leave at source"),offer?.Shelf.Target?.Keep??0):null;
        var reorder=stall.Level>=2?Field(L("Порог пополнения","Reorder at"),offer?.Shelf.Target?.ReorderAt??0):null;
        var low=stall.Level>=3?Field(L("Автоцена от","Floor"),(offer?.Shelf.Pricing?.Minimum??0)/100d,0,.01):null;
        var high=stall.Level>=3?Field(L("До","Ceiling"),(offer?.Shelf.Pricing?.Maximum??0)/100d,0,.01):null;
        var controls=TabletDesign.Flow();card.AddChild(controls);
        void Set(bool open,bool remove=false)=>Send(new(ActionKind.SetShelf,Building:stall.Id,ItemId:_item,Enabled:open,UnitPriceMinor:remove?0:Price(),
            StockTarget:target?.Value>0?new((long)target.Value,(long)reorder!.Value,(long)(keep?.Value??0)):null,
            Pricing:low?.Value>0?new(PlayerDesk.MinorFromCoins(low.Value),PlayerDesk.MinorFromCoins(high!.Value)):null));
        controls.AddChild(GameUi.Button("List",L("Выставить","List"),()=>Set(true),true));
        if (market.Development?.FlexibleRotation==true)
        {
            card.AddChild(GameUi.Hint(L("Снятие освобождает позицию. Товар остаётся на складе, пополнение завершит текущий рейс.",
                "Delisting frees a slot. Stock stays here and restocking ends after the current trip.")));
            var stored=stock.Stock.Where(x=>x.Quantity>0 && shelves.All(s=>s.Shelf.Item!=x.ItemId))
                .Select(x=>Item(x.ItemId)+" ×"+x.Quantity).ToArray();
            if (stored.Length>0) card.AddChild(GameUi.Text(L("Вне продажи · ","Off sale · ")+string.Join(", ",stored)));
        }
        else controls.AddChild(GameUi.Button("Pause",L("Приостановить","Pause"),()=>Set(false)));
        controls.AddChild(GameUi.Button("Remove",L("Снять","Remove"),()=>Set(false,true)));
        controls.AddChild(GameUi.Button("Map",L("На карте","Locate"),()=>Guide?.Invoke(stock.Position)));
        if(v.Participant.Position==stock.Position)
        {
            long bag=v.Participant.InventoryId.Value;
            controls.AddChild(GameUi.Button("Deposit",L("Пополнить","Deposit"),()=>Send(PlayerDesk.Transfer(bag,stock.Id.Value,_item,Quantity))));
            controls.AddChild(GameUi.Button("Withdraw",L("В рюкзак","To pack"),()=>Send(PlayerDesk.Transfer(stock.Id.Value,bag,_item,Quantity))));
        }
        _body.AddChild(GameUi.Hint(L("Привезите товар в лавку. Оплата поступит при покупке. Со II уровня задайте порог и цель для маршрута пополнения.",
            "Bring goods to your stall. Payment arrives on purchase. From level II use a restocking route with stock targets.")));
        if(_scenario.BuildingTypes!.Single(b=>b.Kind==BuildingKind.Shop).Levels.FirstOrDefault(x=>x.Level==stall.Level+1) is {} next)
        {
            if(_scenario.Economy?.Industry!=null)
            {
                var stage=v.Inventories.Single(i=>i.Id.Value==market.Service.Single(s=>s.Id==stall.Id.Value&&s.Kind=="shop").Inventory);
                _body.AddChild(GameUi.Hint(L("Резерв стройки · ","Upgrade stock · ")+
                    string.Join("  /  ",next.Materials.Select(m=>Item(m.ItemId)+" "+Stock(stage,m.ItemId)+"/"+m.Quantity))));
                if(v.Participant.Position==stock.Position)
                    foreach(var material in next.Materials)
                        TransferRow(v,stage,material.ItemId);
            }
            _body.AddChild(GameUi.Button("Upgrade",L("Улучшить · ","Upgrade · ")+Money(next.PriceMinor)+" + "+
                string.Join(", ",next.Materials.Select(m=>Item(m.ItemId)+" ×"+m.Quantity)),()=>Send(new(ActionKind.UpgradeBuilding,Building:stall.Id))));
        }
    }
}
