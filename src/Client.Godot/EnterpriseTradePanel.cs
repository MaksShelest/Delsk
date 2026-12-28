using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Разовая сделка и явное разрешение возобновляемых заявок. Мир меняет только Core.</summary>
public partial class EnterpriseTradePanel : VBoxContainer
{
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly Action<GameAction> _submit;
    private readonly Func<GameAction,ActionAccess> _access;
    private readonly OptionButton _item = new(){ Name="TradeItem",CustomMinimumSize=new(130,38) };
    private readonly SpinBox _quantity = Number("TradeQuantity"), _price = Number("TradePrice",true),
        _reserve = Number("TradeReserve",true), _batches = Number("TradeBatches");
    private readonly Label _title=GameUi.Text("",20), _inventory=GameUi.Text(), _terms=GameUi.Hint(""),
        _total=GameUi.Text(), _status=GameUi.Hint(""), _lot=GameUi.Hint(""), _options=GameUi.Text(), _shopInfo=GameUi.Hint("");
    private readonly Button _publish, _bid, _shop, _terminal, _gather, _route, _fill, _load;
    private readonly Control _plan, _reserveField;
    private readonly UiDisclosure _auto;
    private readonly Button _enableAuto, _stopAuto;
    private readonly Label _currentPlan=GameUi.Text(), _allowance=GameUi.Hint(""), _autoReason=GameUi.Hint("");
    private readonly CheckButton _adaptive = new() { Name="TradeAdaptive", CustomMinimumSize=new(0,44) };
    private readonly Dictionary<Button,GameAction> _commands=[];
    private PlayerView? _view;
    private EnterpriseView _enterprise=null!;
    private RecipeDefinition _recipe=null!;
    private bool _sale, _pending, _editing;
    private long Quantity => (long)_quantity.Value;
    private long Price => PlayerDesk.MinorFromCoins(_price.Value);
    private string Item => _item.GetItemMetadata(_item.Selected).AsString();
    private EnterpriseTradePlan Plan => EnterpriseTradePlan.Read(_scenario,_view!,_enterprise,_recipe,Item,_sale);
    public event Action<string>? RouteRequested;

    private static SpinBox Number(string name,bool money=false) => new()
    {
        Name=name, MinValue=money?0:1, MaxValue=1_000_000, Step=money?0.01:1, Value=1,
        Rounded=!money, UpdateOnTextChanged=true, CustomMinimumSize=new(120,38)
    };
    private static Control Field(string title,Control control)
    {
        var box=new VBoxContainer();
        box.AddChild(GameUi.Hint(title));
        box.AddChild(control);
        return box;
    }
    private string L(string ru,string en)=>PlayerText.Local(_language,ru,en);
    private string Money(decimal value)=>PlayerText.Money(value,_language);
    private static string At(Cell position)=>$"({position.X}, {position.Z})";
    private Button Command(string name,string title,bool primary=false)
    {
        var button=GameUi.Button(name,title,()=>{},primary);
        GameAction? pressed=null;
        button.ButtonDown+=()=>pressed=_commands.GetValueOrDefault(button);
        button.Pressed+=()=>
        {
            var confirmed=pressed;
            pressed=null;
            if (_pending || button.Disabled || !_commands.TryGetValue(button,out var action) ||
                action!=confirmed || !_access(action).Allowed) return;
            _pending=true;
            Refresh();
            _submit(action);
        };
        return button;
    }

    public EnterpriseTradePanel(ScenarioDefinition scenario,string language,Action<GameAction> submit,
        Func<GameAction,ActionAccess> access,Action close)
    {
        _scenario=scenario; _language=language; _submit=submit; _access=access;
        Name="EnterpriseTrade"; Visible=false;
        _price.MinValue=.01; _reserve.Value=0; _batches.MaxValue=1000;
        var header=new HBoxContainer(); AddChild(header);
        header.AddChild(GameUi.Button("TradeBack",L("‹ К производству","‹ Production"),close));
        header.AddChild(_item);
        header.AddChild(_title);
        var columns=new TabletColumns{Breakpoint=705}; AddChild(columns);
        var order=new VBoxContainer(); columns.AddChild(GameUi.Card(order)); order.AddChild(_inventory);
        var plan=TabletDesign.Flow(); _plan=plan; order.AddChild(plan);
        plan.AddChild(Field(L("Цель в партиях","Batches to cover"),_batches));
        _fill=GameUi.Button("TradeFill","",()=>_quantity.Value=Plan.Shortage((int)_batches.Value));
        plan.AddChild(_fill);
        var fields=TabletDesign.Flow(); order.AddChild(fields);
        fields.AddChild(Field(L("Количество","Quantity"),_quantity));
        fields.AddChild(Field(L("Цена за 1","Price per unit"),_price));
        _reserveField=Field(L("Оставить денег","Keep available"),_reserve); fields.AddChild(_reserveField);
        GameUi.Price(_total); order.AddChild(_total); order.AddChild(_status); order.AddChild(_terms);
        _publish=Command("TradePublish","",true); order.AddChild(_publish);
        _currentPlan.Name="TradeActivePolicy";
        order.AddChild(_currentPlan);
        var recurring=new VBoxContainer();
        _auto=new UiDisclosure(L("Регулярное снабжение","Recurring supply"),recurring){ Name="TradeRecurring" };
        _auto.GetChild<Button>(0).Name="TradeRecurringToggle";
        order.AddChild(_auto);
        _adaptive.Text=L("Автоподбор запаса","Adaptive stock");
        _adaptive.Toggled+=_=>Refresh();
        recurring.AddChild(_adaptive);
        recurring.AddChild(_allowance);
        recurring.AddChild(_autoReason);
        _enableAuto=Command("TradeEnableAuto","",true);
        _stopAuto=Command("TradeStopAuto",L("Отключить и снять заявку","Disable and withdraw request"));
        recurring.AddChild(_enableAuto);
        order.AddChild(_stopAuto);
        _status.AddThemeColorOverride("font_color",new Color("854518"));
        var other=new VBoxContainer(); columns.AddChild(GameUi.Card(other));
        other.AddChild(TabletDesign.Heading(L("Другие варианты","Other options"),18));
        other.AddChild(_options);
        var links=TabletDesign.Flow(); other.AddChild(links);
        _load=Command("TradeLoad","");
        _terminal=Command("TradeTerminal",L("Идти на терминал","Walk to terminal"));
        _gather=Command("TradeGather",L("Идти за сырьём","Walk to resource"));
        _route=GameUi.Button("TradeRoute",L("Настроить доставку","Set up delivery"),()=>RouteRequested?.Invoke(Item));
        links.AddChild(_load); links.AddChild(_terminal); links.AddChild(_gather); links.AddChild(_route);
        _bid=Command("TradeBid",""); other.AddChild(_lot); other.AddChild(_bid);
        other.AddChild(_shopInfo);
        _shop=Command("TradeShop",L("Идти на участок лавки","Walk to shop site")); other.AddChild(_shop);
        _item.ItemSelected+=_=>Suggest();
        foreach(var field in new[]{_quantity,_price,_reserve,_batches})field.ValueChanged+=_=>Refresh();
    }

    public void Open(PlayerView view,EnterpriseView enterprise,RecipeDefinition recipe,bool sale,bool pending)
    {
        _sale=sale; _view=view; _enterprise=enterprise; _recipe=recipe; _pending=pending;
        Visible=true;
        _item.Clear();
        foreach(string item in sale ? [recipe.OutputItem] : recipe.Ingredients.Select(i=>i.ItemId))
        {
            _item.AddItem(PlayerText.Item(_language,item));
            _item.SetItemMetadata(_item.ItemCount-1,item);
        }
        if(!sale)
        {
            var input=view.Inventories.Single(i=>i.Id==enterprise.InputId);
            int missing=Array.FindIndex(recipe.Ingredients.ToArray(),i=>
                input.Stock.Where(s=>s.ItemId==i.ItemId).Sum(s=>s.Quantity-s.Reserved)<i.Quantity);
            _item.Select(Math.Max(0,missing));
        }
        _item.Visible=_item.ItemCount>1;
        _reserveField.Visible=_plan.Visible=!sale;
        Suggest();
    }
    private void Suggest()
    {
        _editing=true;
        var plan=Plan;
        var policy=ActivePolicy();
        _adaptive.SetPressedNoSignal(policy is {TargetBatches:0});
        _price.Value=(policy?.CeilingMinor??plan.DefaultPriceMinor)/100d;
        _reserve.Value=(policy?.ReserveMinor??0)/100d;
        _batches.Value=policy is {TargetBatches:>0}?policy.TargetBatches:1;
        _quantity.Value=Math.Max(1,_sale?plan.Available:plan.Shortage((int)_batches.Value));
        _editing=false;
        Refresh();
    }
    public void ShowData(PlayerView view,EnterpriseView enterprise,RecipeDefinition recipe,bool pending)
    {
        if(!Visible)return;
        if(_recipe.Id!=recipe.Id){ Open(view,enterprise,recipe,_sale,pending); return; }
        _view=view; _enterprise=enterprise; _pending=pending;
        Refresh();
    }
    private string Set(Button button,GameAction? action,string why="")
    {
        _commands.Remove(button);
        if(_pending)why=L("Действие отправлено. Включите время.","Command sent. Run time to apply.");
        else if(why=="" && action is not null && _access(action) is {Allowed:false} access)
            why=GameUi.Reason(_language,access.ReasonCode);
        button.TooltipText=why;
        button.Disabled=why.Length!=0 || action is null;
        if(!button.Disabled)_commands[button]=action!;
        return why;
    }
    private void Walk(Button button,Cell? to)
    {
        button.Visible=to is {} target && target!=_view!.Participant.Position;
        if(button.Visible)Set(button,PlayerDesk.Move(to!.Value.X,to.Value.Z),
            _view!.Participant.Busy?GameUi.Reason(_language,"ParticipantBusy"):"");
    }
    private SupplyPolicy? ActivePolicy() => _sale || _enterprise.SupplyPlans.IsDefaultOrEmpty ? null :
        _enterprise.SupplyPlans.FirstOrDefault(p=>p.ItemId==Item)?.Policy;

    private void RefreshSupply(PlayerView view,EnterpriseTradePlan plan,string needShop)
    {
        _auto.Visible=!_sale && view.Economy?.EnterpriseSupply?.Continuous?.LocalOrders==true;
        var active=ActivePolicy();
        _currentPlan.Visible=_stopAuto.Visible=_auto.Visible && active is not null;
        if(!_auto.Visible)return;
        long keep=PlayerDesk.MinorFromCoins(_reserve.Value);
        bool flexible=view.Economy?.Workshops?.IndustrialPace==5;
        int target=_adaptive.ButtonPressed?0:(int)_batches.Value;
        string Goal(int n)=>n==0?L("автоподбор","adaptive"):L("партий ","batches ")+n;
        if(active is not null)
        {
            _currentPlan.Text=L("Снабжение включено · ","Supply on · ")+Goal(active.TargetBatches)+
                L(" · за 1 до "," · per unit up to ")+Money(active.CeilingMinor)+L(" · остаток от "," · keep ")+Money(active.ReserveMinor)+
                L(". Договоры в силе и после отключения.",". Existing contracts survive cancellation.");
            long posted=_enterprise.SupplyPlans.Single(p=>p.ItemId==Item).OfferId;
            var order=view.BuyOffers?.FirstOrDefault(o=>o.Id==posted && o.Status=="Open");
            _currentPlan.Text+="\n"+(order is not null?
                L("Заявка на ","Request for ")+order.RemainingQuantity+L(" шт. · резерв "," units · held ")+
                Money((decimal)order.RemainingQuantity*order.UnitPriceMinor)+
                L(" · на отклик "," · reply within ")+GameDuration.Format(Math.Max(0,order.ExpiresAtTick-view.Tick),_language):
                L("Открытой заявки нет. Проверьте запуск цеха, запас, место и деньги на работу.",
                    "No open request. Check that the workshop is on and review stock, space and operating funds."));
            string stopReason=Set(_stopAuto,new(ActionKind.SetSupplyPolicy,Enterprise:_enterprise.Id,ItemId:Item,Enabled:false));
            if(stopReason.Length>0)_currentPlan.Text+=" "+stopReason;
        }
        var policy=new SupplyPolicy(target,Price,keep);
        _allowance.Text=L("Только местные поставщики. Повторять заявку при нехватке. В цену входит доставка.",
            "Local suppliers only. Repeat requests when stock runs low. Delivery included.")+"\n"+
            PlayerText.Item(_language,Item)+" · "+Goal(target)+L(" · за 1 до "," · per unit up to ")+Money(Price)+
            L(" · оставлять "," · keep ")+Money(keep)+". "+
            ((flexible?target>0:target<=12)?L("Выбранный цех · запас до ","Selected workshop · stock up to ")+
                Money((decimal)plan.PerBatch*(target==0?12:target)*Price)+". ":"")+
            (target==0?flexible?L("По расходу и сроку доставки. ","Based on consumption and lead time. "):L("До 12 партий по скорости работы и сроку прошлой поставки. ",
                "Up to 12 batches based on production speed and the last delivery time. "):"")+
            L("По всем включённым цехам, без общего лимита. Импорт и ставки вручную.",
                "All active workshops. No lifetime cap. Import and bids remain manual.");
        _enableAuto.Text=active is null?L("Разрешить регулярные заявки","Allow recurring requests"):
            L("Подтвердить изменения","Confirm changes");
        string blocker=needShop.Length>0?needShop:!flexible && target>12?L("Выберите от 1 до 12 партий или автоподбор.","Choose 1 to 12 batches or adaptive stock."):
            active==policy?L("Действующие условия совпадают.","These terms are already active."):"";
        _autoReason.Text=Set(_enableAuto,new(ActionKind.SetSupplyPolicy,Enterprise:_enterprise.Id,ItemId:Item,Enabled:true,Supply:policy),blocker);
        _autoReason.Visible=_autoReason.Text.Length>0;
    }
    private void Refresh()
    {
        if(_editing || _view is not {} v || _item.Selected<0)return;
        var plan=Plan;
        var settings=_scenario.Delivery??new DeliverySettings();
        var market=_scenario.Market??new MarketSettings();
        string item=PlayerText.Item(_language,Item);
        long shortage=plan.Shortage((int)_batches.Value);
        var total=(decimal)Quantity*Price;
        bool shop=plan.Shop is not null && v.TradingParticipants.Contains(v.Participant.Id);
        string needShop=shop?"":L("Сначала постройте лавку для торговли с участниками.","Build a shop before trading with participants.");
        _title.Text=(_sale?L("Продажа · ","Sell · "):L("Снабжение · ","Supply · "))+item+" · "+
            GameUi.InventoryName(v,plan.Stock.Id.Value,_language);
        _inventory.Text=L("Свободно ","Available ")+plan.Available+(_sale?"":
            L(" · на партию "," · per batch ")+plan.PerBatch+L(" · заказано "," · requested ")+plan.Ordered+
            L(" · по договорам "," · contracted ")+plan.InTransit);
        _fill.Disabled=shortage==0;
        _fill.Text=shortage>0?L("Вписать недостающее · ","Set amount to ")+shortage:L("Уже есть или заказано","Already covered");
        _total.Text=(_sale?L("За весь лот от ","Whole lot from "):L("В резерв ","Hold "))+Money(total)+
            L(" · доступно "," · available ")+Money(v.AvailableCashMinor);
        if(!_sale && total<=v.AvailableCashMinor)
            _total.Text+=L(" · останется "," · left ")+Money(v.AvailableCashMinor-total);
        RefreshSupply(v,plan,needShop);
        _terms.Text=_sale?L("Покупатель заберёт товар со склада. Лот резервирует товар, доход появится после выдачи.",
            "Buyer collects at the warehouse. Stock is held. You receive payment on collection."):
            L("Одна заявка с доставкой. На отклик ","One request including delivery. Open for ")+
            GameDuration.Format(settings.OfferTtlTicks,_language)+L(", на доставку сюда после сделки ",", delivery here after agreement within ")+
            GameDuration.Format(settings.ContractTtlTicks,_language)+L(". Нет откликов — резерв вернётся.",". If no supplier agrees, the hold is released.");
        _publish.Text=_sale?L("Выставить лот","List for sale"):L("Разместить заявку с доставкой","Request delivery");
        string blocker=needShop;
        if(blocker.Length==0)
            blocker=_sale?Quantity>plan.Available?L("Уменьшите количество до свободного остатка.","Reduce quantity to available stock."):"":
                plan.Stock.Overflow?.Length>0?GameUi.Reason(_language,"DestinationOverflow"):
                total+PlayerDesk.MinorFromCoins(_reserve.Value)>v.AvailableCashMinor?L("После резерва не хватит свободных денег. Уменьшите объём или цену.","Insufficient free funds. Reduce volume or price."):"";
        _status.Text=Set(_publish,plan.Publish(_sale,Quantity,Price),blocker);
        _status.Visible=_status.Text.Length>0;

        _bid.Visible=!_sale && plan.Lot is not null; _lot.Visible=!_sale;
        _lot.Text=L("Сейчас нет открытых лотов для новой ставки.","No open lots for a new bid now.");
        if(!_sale && plan.Lot is {} lot)
        {
            _lot.Text=WorldSkins.ActorName(lot.Seller.Value,_language)+L(" · самовывоз "," · collect at ")+At(lot.Position)+" · "+lot.Quantity+L(" шт. от "," units from ")+Money(lot.BasePriceMinor)+
                L(". Всего от ",". Total from ")+Money((decimal)Math.Min(Quantity,lot.Quantity)*lot.BasePriceMinor)+
                L(" за "," for ")+Math.Min(Quantity,lot.Quantity)+L(" шт. Без перевозки. Приём ставок ещё "," units, excluding transport. Bid within ")+
                GameDuration.Format(lot.CutoffTick-v.Tick,_language)+
                L(". После торгов заберите за ",". After the auction collect within ")+GameDuration.Format(market.PickupTtlTicks,_language)+
                L(". За просрочку штраф ",". Late fine ")+(market.PickupFineBasisPoints/100m)+"%.";
            _lot.Text+=L(" Резерв "," Hold ")+Money((decimal)Quantity*lot.BasePriceMinor)+
                L(" · останется "," · left ")+Money(v.AvailableCashMinor-(decimal)Quantity*lot.BasePriceMinor)+".";
            _bid.Text=L("Ставка за ","Bid for ")+Quantity+L(" шт. до "," units, up to ")+Money(total);
            string why=Set(_bid,PlayerDesk.Bid(lot.Id,Quantity,Price),!shop?needShop:
                Price<lot.BasePriceMinor?L("Повысьте цену до начальной.","Raise the limit to the starting price."):
                Quantity>lot.Quantity?L("Уменьшите количество до объёма лота.","Reduce quantity to the lot size."):
                total+PlayerDesk.MinorFromCoins(_reserve.Value)>v.AvailableCashMinor?GameUi.Reason(_language,"NoMoney"):"");
            if(why!="" && why!=needShop)_lot.Text+=" "+why;
        }
        _route.Visible=!_sale;
        var gather=_sale?null:FriendlyGuidance.GatherSite(v,_language,Item);
        Walk(_gather,gather is null?null:new Cell(gather.X,gather.Z));
        Cell? terminal=null;
        _load.Visible=false;
        _terminal.Text=L("Идти на терминал","Walk to terminal");
        if(_sale)
        {
            _options.Text=plan.Capital is {} offer ?
                L("Столица покупает до ","Capital wants up to ")+offer.RemainingQuantity+L(" шт. по "," at ")+Money(offer.UnitPriceMinor)+
                L(". Заберите продукцию с предприятия. На месте откройте биржу.",". Carry goods from the plant and open the exchange there."):
                L("Столичных заказов на этот товар сейчас нет.","No current capital orders for these goods.");
            var buyers=v.CityDemand?.Offers.Where(o=>o.ItemId==Item && o.Quantity>0).ToArray()??[];
            foreach(var buyer in buyers)
                _options.Text+="\n"+(buyer.Municipal?L("Помощь города","City food aid"):L("Жители","Residents"))+
                    L(" · до "," · up to ")+buyer.Quantity+L(" шт. по "," units at ")+Money(buyer.UnitPriceMinor)+
                    L(" · на терминале «Биржа → Городу»."," · at terminal under Exchange → City orders.");
            terminal=plan.Capital?.Position??(buyers.Length>0?v.ProductionContent?.Terminal:null);
            if(terminal is not null)
            {
                var pack=v.Inventories.Single(i=>i.Id==v.Participant.InventoryId);
                long carrying=pack.Stock.Where(s=>s.ItemId==Item).Sum(s=>s.Quantity-s.Reserved);
                var take=ManualTransferChoice.Read(_scenario,v,plan.Stock.Id,pack.Id,Item,_access,_pending);
                if(carrying==0)
                {
                    if(take.Enabled)
                    {
                        long qty=Math.Min(take.Maximum,Math.Max(plan.Capital?.RemainingQuantity??0,
                            buyers.Select(o=>o.Quantity).DefaultIfEmpty().Max()));
                        _load.Visible=true;
                        _load.Text=L("Забрать для продажи · ","Take for sale · ")+qty;
                        Set(_load,take.Action with { Quantity=qty });
                        terminal=null;
                    }
                    else if(plan.Available>0 && plan.Stock.Position!=v.Participant.Position)
                    {
                        _terminal.Text=L("Идти к предприятию","Walk to plant");
                        terminal=plan.Stock.Position;
                    }
                    else
                    {
                        terminal=null;
                        _options.Text+=" "+take.Explain(_language);
                    }
                }
                else _options.Text+=L(" С собой · "," Carrying · ")+carrying;
            }
        }
        else
        {
            _options.Text=gather is null?L("Нет доступной точки добычи.","No accessible gathering site."):
                L("Добыча ","Harvest ")+At(new(gather.X,gather.Z))+L(". Заберите сырьё и привезите в цех.",". Bring the materials to the workshop.");
            if(v.ProductionContent is {} content && content.Imports.FirstOrDefault(i=>i.ItemId==Item) is {} imported)
            {
                var price=content.Rules.Imports.Single(i=>i.ItemId==Item).UnitPriceMinor;
                long amount=Math.Min(Quantity,imported.Remaining);
                _options.Text+="\n"+(amount==0 ? L("В столице временно нет товара. Проверьте лавки или разместите заявку.",
                    "Out of stock in the capital. Check shops or request delivery."):
                    L("Импорт на терминале · ","Terminal import · ")+imported.Remaining+L(" шт. по "," units at ")+Money(price)+
                    L(". Самовывоз · ",". Self pickup · ")+Money((decimal)amount*price)+L(" за "," for ")+amount+L(" шт. без перевозки."," units excluding transport."))+
                    L(" Проверка запасов через "," Supply review in ")+GameDuration.Format(Math.Max(0,imported.NextRefreshTick-v.Tick),_language)+".";
                if(amount>0)terminal=content.Terminal;
            }
        }
        Walk(_terminal,terminal);
        var plot=shop?null:v.Plots.Where(p=>(p.IsShopSite || p.ShopParticipantId==v.Participant.Id) &&
            (p.OwnerId is null || p.OwnerId==v.Participant.Id) && (p.ReservedBy is null || p.ReservedBy==v.Participant.Id) &&
            p.BuildingId is null).OrderByDescending(p=>p.OwnerId is not null).ThenBy(p=>
                Math.Abs(p.Position.X-v.Participant.Position.X)+Math.Abs(p.Position.Z-v.Participant.Position.Z)).FirstOrDefault();
        _shopInfo.Visible=!shop;
        _shopInfo.Text=plot is null?L("Свободных мест под лавку пока нет.","No shop sites available."):
            L("Место для лавки ","Shop site ")+At(plot.Position)+(plot.OwnerId is null?L(" · участок "," · land ")+Money(plot.PriceMinor):"");
        if(plot is not null && _scenario.BuildingTypes?.FirstOrDefault(t=>t.Kind==BuildingKind.Shop)?.Levels.FirstOrDefault(l=>l.Level==1) is {} level)
            _shopInfo.Text+=L(" · стройка "," · construction ")+Money(level.PriceMinor)+" + "+
                string.Join(", ",level.Materials.Select(m=>PlayerText.Item(_language,m.ItemId)+" ×"+m.Quantity));
        Walk(_shop,plot?.Position);
    }
}
