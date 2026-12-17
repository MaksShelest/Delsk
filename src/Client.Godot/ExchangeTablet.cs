using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Заказы жителей и казны используют ту же проверку доступа и общий канал команд, что и биржа.</summary>
public partial class ExchangeTablet : VBoxContainer
{
    private PlayerView? _snapshot;
    public ShopTablet? Shops { get; }
    public FleetPanel? Dealer { get; }
    private LocalPrice[] _prices=[];
    private bool _waiting;
    private readonly ProductDirectory? _directory;
    private readonly CurrentDealsPanel? _ordersPanel;
    public void ShowPrices(PlayerView view, LocalPrice[] prices)
    {
        _prices=prices;
        Market.Prices = prices;
        _directory?.UpdatePrices(view,prices);
    }
    public CapitalTablet Capital{get;}
    public ParticipantMarketTablet Market{get;}
    private readonly ImportPanel _imports;
    private readonly CityMarketPanel _demand;
    public int SelectedPage{get;private set;}
    private readonly Label _cash=new();
    private readonly List<Button> _tabs=[];
    private readonly string _language;
    private readonly bool _friendly;
    private readonly UiDisclosure? _more;
    public ExchangeTablet(ScenarioDefinition scenario,string language,CapitalTablePreferences capital,CapitalTablePreferences market,long shop,System.Action<GameAction> submit,bool atMarket,System.Func<GameAction,ActionAccess>? access=null,bool friendly=false)
    {
        Name="ExchangePages";_language=language;_friendly=friendly;Theme=CompactTabletDesign.ForPlayer(friendly);
        _cash.AddThemeFontSizeOverride("font_size",20);AddChild(_cash);var nav=TabletDesign.Flow();AddChild(nav);
        var extra=TabletDesign.Flow();
        if(friendly){_more=new UiDisclosure(PlayerText.Local(language,"Другие операции","More trading options"),extra){Name="ExchangeMore"};AddChild(_more);}
        var captions=friendly
            ? new[]{("Продать столице","Sell to the capital"),("Лавки игроков","Player shops"),("Забрать покупки","Collect purchases"),("Мои лоты","My listings"),("История","History"),("Импорт","Import")}
            : new[]{("Заказы столицы","Capital orders"),("Рынок","Market"),("Получить покупки","Collect purchases"),("Мои предложения","My offers"),("История","History"),("Импорт","Import")};
        bool opening = scenario.Economy?.StartingSpecializations?.Opening is not null;
        if (opening) captions[3] = ("Моя лавка","My stall");
        bool free = scenario.Economy?.FreeTrade == true;
        if(free)
        {
            captions[0]=("Экспорт","Export");
            captions[1]=("Все товары","All offers");
            captions[2]=("Забрать покупки","Collect purchases");
            captions[3]=("Моя лавочка","My shop");
        }
        var pages = captions.Append(("Городу","City orders"));
        if (opening) pages = pages.Append(("Справочник цен","Price guide")).Append(("Поставки","Supply contracts"));
        if(free)pages=pages.Take(8).Append(("Автосалон","Dealer")).Append(("Спрос","Demand")).Append(("Участки","Land"));
        if(scenario.Economy?.Industry!=null)
            pages=pages.Select((page,index)=>index==6?("Город","City"):page).Append(("Обслуживание","Maintenance"));
        foreach(var pair in pages)
        {
            int page=_tabs.Count;var b=new Button{Name="ExchangePage"+page,Text=PlayerText.Local(language,pair.Item1,pair.Item2),ToggleMode=true,FocusMode=FocusModeEnum.None,SizeFlagsHorizontal=SizeFlags.ExpandFill};b.Pressed+=()=>SelectPage(page);_tabs.Add(b);(friendly&&(page==4||page==3&&!opening)?extra:nav).AddChild(b);
        }
        if (opening)
        {
            _directory = new(scenario,language);
            AddChild(_directory);
            if (free && access != null)
            {
                Shops=new(scenario,language,submit);
                Shops.Navigate+=SelectPage;
                AddChild(Shops);
                Dealer=new(language,submit,access,scenario);
                AddChild(Dealer);
                Dealer.ShowCatalog();
            }
            else if (access is not null)
            {
                _ordersPanel = new(scenario,language,submit,access);
                AddChild(_ordersPanel);
            }
            else _tabs[8].Visible=false;
        }
        _tabs[6].Visible=false;
        _demand=new CityMarketPanel(language,submit,access);
        AddChild(_demand);
        Capital=new(scenario,language,capital,submit,access,friendly);Market=new(scenario,language,market,shop,submit,access,friendly);_imports=new(language,submit,scenario,access);AddChild(Capital);AddChild(Market);AddChild(_imports);SelectPage(atMarket?1:0);Resized+=()=>{if(Size.X>0)GameUi.FitControls(this,Size.X);};
    }
    public void SelectPage(int page)
    {
        SelectedPage=Math.Clamp(page,0,_tabs.Count-1);
        if (_directory is not null) _directory.Visible = SelectedPage == 7;
        if (SelectedPage == 7) _directory?.Refresh();
        if (_ordersPanel is not null)
        {
            _ordersPanel.Visible = SelectedPage == 8;
            if (_ordersPanel.Visible && _snapshot is not null) _ordersPanel.ShowData(_snapshot,_waiting);
        }
        _demand.Visible=SelectedPage==6&&_tabs.Count<12;for(int i=0;i<_tabs.Count;i++)_tabs[i].SetPressedNoSignal(i==SelectedPage);
        if(SelectedPage == 4 || SelectedPage == 3 && _directory is null)_more?.Open();
        Capital.Visible=SelectedPage is 0 or 4;Market.Visible=SelectedPage is >0 and <5;_imports.Visible=SelectedPage==5;
        if(Shops!=null)
        {
            Market.Visible=false;
            _imports.Visible=false;
            Shops.Page(SelectedPage);
            Dealer!.Visible=SelectedPage==8;
            if(Dealer.Visible && _snapshot!=null)Dealer.ShowData(_snapshot,_waiting);
            if(_snapshot!=null)Shops.ShowData(_snapshot,_prices,_waiting);
        }
        Capital.ShowPage(SelectedPage==4);Market.ShowPage(SelectedPage switch{1=>0,2=>1,3=>2,_=>3});
    }
    private string LVersion()=>_tabs.Count>=12?PlayerText.Local(_language," · Экономика 1.7"," · Economy 1.7"):PlayerText.Local(_language," · Экономика 1.6"," · Economy 1.6");
    public void ShowHeader(PlayerView view,bool pending=false)
    {
        _snapshot=view;
        _waiting=pending;
        _tabs[6].Visible=view.CityDemand is not null;
        if (_ordersPanel is { Visible:true }) _ordersPanel.ShowData(view,pending);
        _demand.ShowData(view,pending);
        if(Shops!=null)
        {
            Shops.ShowData(view,_prices,pending);
            if(SelectedPage==8)Dealer!.ShowData(view,pending);
        }
        else _imports.ShowView(view,pending);
        _cash.Text=PlayerText.Local(_language,"Доступно: ","Available: ")+PlayerText.Money(view.AvailableCashMinor, _language)+(Shops!=null?LVersion():_friendly?"":PlayerText.Local(_language," · баланс "," · balance ")+PlayerText.Money(view.CashMinor, _language));if(IsInsideTree()&&Size.X>0)GameUi.FitControls(this,Size.X);}
}

/// <summary>Остатки заказов обновляются во время просмотра. Нажатие не меняет покупателя или минимальную цену.</summary>
public partial class CityMarketPanel : VBoxContainer
{
    private readonly string _language;
    private readonly Action<GameAction> _submit;
    private readonly Func<GameAction,ActionAccess>? _access;
    private readonly Label _summary=GameUi.Text();
    private readonly VBoxContainer _orders=new();
    private readonly Dictionary<(bool Municipal,string Item), (Control Card,Label Stock,Button Sell,Label Hint)> _rows=[];
    private readonly Dictionary<Button,GameAction> _actions=[];
    private readonly SpinBox _quantity=new(){ Name="CitySaleAmount", MinValue=1, MaxValue=1_000_000, Step=1,
        Rounded=true, Value=1, CustomMinimumSize=new(128,44), UpdateOnTextChanged=true };
    private PlayerView? _view;
    private bool _pending;
    private string L(string ru,string en)=>PlayerText.Local(_language,ru,en);
    public CityMarketPanel(string language,Action<GameAction> submit,Func<GameAction,ActionAccess>? access)
    {
        Name="CityMarket";
        _language=language;
        _submit=submit;
        _access=access;
        AddChild(GameUi.Card(_summary));
        var amount=TabletDesign.Flow();
        AddChild(amount);
        amount.AddChild(TabletDesign.Heading(L("Сколько продать, до","Sell up to"),18));
        amount.AddChild(_quantity);
        _quantity.ValueChanged+=_=>{if(_view is not null)ShowData(_view,_pending);};
        AddChild(GameUi.Hint(L("Из рюкзака на терминале. Расчёт при приёмке. Если спрос упадёт, остаток останется у вас.",
            "From your pack at the terminal. Paid on receipt. If demand falls, you keep any surplus.")));
        AddChild(_orders);
    }

    public static string Summary(PlayerView view,string language,bool includeList)
    {
        if(view.CityDemand is not {} demand)return "";
        string L(string ru,string en)=>PlayerText.Local(language,ru,en);
        string Money(long value)=>PlayerText.Money(value,language);
        string text=L("Покупки жителей · бюджет ","Residents · budget ")+Money(demand.BudgetMinor)+
            L(" · траты за игру "," · spent to date ")+Money(demand.ResidentPaidMinor)+"\n"+
            L("Казна ","Treasury ")+Money(view.City?.MunicipalMinor??0)+L(" · на помощь "," · for aid ")+
            Money(demand.AidBudgetMinor)+L(" · траты за игру "," · spent to date ")+Money(demand.AidPaidMinor)+"\n"+
            L("Резерв еды ","Food reserve ")+demand.Reserve+L(" · нужно ещё порций "," · portions still needed ")+demand.Unmet;
        if(!demand.Offers.Any(o=>o.Quantity>0))
            return text+"\n"+L("Заявок сейчас нет. Проверьте столицу или местные лавки.",
                "No orders now. Check the capital or local shops.");
        text+="\n"+L("Одни продукты могут заменить другие. Пересмотр через ","Foods can substitute for each other. Review in ")+GameDuration.Format(Math.Max(0,demand.ExpiresAtTick-view.Tick),language);
        if(includeList)
            text+=L(" · Биржа → Городу. "," · Exchange → City orders. ")+
                string.Join(", ",demand.Offers.Where(o=>o.Quantity>0).Select(o=>o.ItemId)
                    .Distinct().Select(id=>PlayerText.Item(language,id)));
        return text;
    }

    private (Control Card,Label Stock,Button Sell,Label Hint) MakeRow(bool municipal,string item)
    {
        var box=new VBoxContainer();
        var caption=GameUi.Text("",18);
        var hint=GameUi.Hint("");
        var button=GameUi.Button((municipal?"CityAid_":"CityResident_")+item,"",()=>{},true);
        GameAction? held=null;
        button.ButtonDown+=()=>held=_actions.GetValueOrDefault(button);
        button.Pressed+=()=>
        {
            var sale=held;
            held=null;
            if(_pending || button.Disabled || sale is null || sale!=_actions.GetValueOrDefault(button) ||
                _access?.Invoke(sale).Allowed==false)return;
            _pending=true;
            if(_view is not null)ShowData(_view,true);
            _submit(sale);
        };
        box.AddChild(caption);
        box.AddChild(button);
        box.AddChild(hint);
        var card=GameUi.Card(box);
        _orders.AddChild(card);
        return (card,caption,button,hint);
    }

    public void ShowData(PlayerView view,bool pending)
    {
        _view=view;
        _pending=pending;
        if(view.CityDemand is not {} demand)return;
        _summary.Text=Summary(view,_language,false);
        _actions.Clear();
        var pack=view.Inventories.Single(i=>i.Id==view.Participant.InventoryId);
        foreach(var (key,row) in _rows)
            if(!demand.Offers.Any(o=>o.Municipal==key.Municipal && o.ItemId==key.Item && o.Quantity>0))
                row.Card.Visible=false;
        foreach(var order in demand.Offers.Where(o=>o.Quantity>0))
        {
            var key=(order.Municipal,order.ItemId);
            if(!_rows.TryGetValue(key,out var row))_rows[key]=row=MakeRow(order.Municipal,order.ItemId);
            row.Card.Visible=true;
            long carried=pack.Stock.Where(s=>s.ItemId==order.ItemId).Sum(s=>s.Quantity-s.Reserved);
            long amount=Math.Min(Math.Min(order.Quantity,carried),(long)_quantity.Value);
            row.Stock.Text=(order.Municipal?L("Помощь города","City food aid"):L("Жители","Residents"))+" · "+
                PlayerText.Item(_language,order.ItemId)+" ×"+order.Quantity+L(" по "," at ")+
                PlayerText.Money(order.UnitPriceMinor,_language)+L(" · с собой "," · carrying ")+carried;
            var action=new GameAction(ActionKind.SellCityGoods,OfferId:order.Municipal?2:1,ItemId:order.ItemId,
                Quantity:amount,UnitPriceMinor:order.UnitPriceMinor);
            string why=pending?L("Действие отправлено. Включите время.","Sent. Resume time."):
                amount==0?L("Привезите свободный товар к терминалу.","Bring unreserved goods to the terminal."):
                view.Participant.Position!=view.ProductionContent?.Terminal?L("Подойдите к терминалу.","Go to the terminal."):
                view.Participant.Busy?GameUi.Reason(_language,"ParticipantBusy"):
                _access?.Invoke(action) is {Allowed:false} access?GameUi.Reason(_language,access.ReasonCode):"";
            row.Sell.Disabled=why.Length!=0;
            row.Sell.Text=amount==0?L("Нет товара в рюкзаке","None in your pack"):L("Продать до ","Sell up to ")+amount+
                L(" · до "," · up to ")+PlayerText.Money((decimal)amount*order.UnitPriceMinor,_language);
            row.Hint.Text=why;
            row.Hint.Visible=row.Sell.Disabled;
            if(!row.Sell.Disabled)_actions[row.Sell]=action;
        }
    }
}
