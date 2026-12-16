using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Only own ledger and invoices; all writes use ordinary remote commands.</summary>
public partial class PersonalAccountPanel : VBoxContainer
{
    private readonly string _language;
    private readonly Action<GameAction> _submit;
    private readonly Func<int,int,PersonalAccount>? _query;
    private readonly Label _summary=Wrap(),_invoice=Wrap(),_history=Wrap();
    private readonly CheckButton _auto=new(){Name="AccountAutoPay"};
    private readonly OptionButton _invoices=new(){Name="AccountInvoice"};
    private readonly Button _view=new(){Name="AccountViewInvoice"},_pay=new(){Name="AccountPayInvoice"};
    private readonly SpinBox _amount=new(){Name="AccountAmount",MinValue=0,MaxValue=1000000000000,Step=0.01,Value=0,CustomMinimumSize=new(160,0)};
    private readonly Button _older=new(){Name="AccountOlder"},_newer=new(){Name="AccountNewer"},_billOlder=new(){Name="AccountOlderBills"},_billNewer=new(){Name="AccountNewerBills"};
    private readonly UiMetric _available,_debt,_receivable;private readonly UiSections _sections=new("AccountNav_");
    private PersonalAccount? _data;private bool _pending,_refreshing;private int _offset,_billOffset,_knownBillCount;private long[] _ids=[];
    public PersonalAccountPanel(string language,Action<GameAction> submit,Func<int,int,PersonalAccount>? query=null)
    {
        Name="PersonalAccount";_language=language;_submit=submit;_query=query;AddChild(GameUi.Intro(L("Личный счёт","Personal account"),L("Свободные деньги доступны для работы. Просмотр счёта и его оплата — отдельные действия.","Available funds can finance your work. Viewing an invoice and paying it are separate actions."),"market",64));
        var metrics=new TabletColumns{Breakpoint=600};_available=new(L("Свободно","Available"));_debt=new(L("К оплате","To pay"));_receivable=new(L("К получению","Receivable"));foreach(var metric in new[]{_available,_debt,_receivable})metrics.AddChild(GameUi.Card(metric));AddChild(metrics);
        AddChild(new UiDisclosure(L("Баланс, резервы и итог операций","Balance, holds & totals"),_summary));foreach(string color in new[]{"font_color","font_hover_color","font_pressed_color","font_hover_pressed_color"})_auto.AddThemeColorOverride(color,TabletDesign.Ink);_auto.Text=L("Автоплата из свободных денег","Auto pay from available funds");AddChild(_auto);
        _auto.Toggled+=enabled=>{if(!_refreshing&&!_pending)Send(new(ActionKind.SetAutoPay,Enabled:enabled));};
        AddChild(_sections);var invoicePage=_sections.Add("invoices",L("Счета","Invoices"));var historyPage=_sections.Add("history",L("История операций","Operation history"));
        var bills=TabletDesign.Flow();bills.AddChild(_invoices);bills.AddChild(_billNewer);bills.AddChild(_billOlder);invoicePage.AddChild(bills);
        _billNewer.Text=L("‹ Новее","‹ Newer");_billOlder.Text=L("Старее ›","Older ›");
        _billNewer.Pressed+=()=>{_billOffset=Math.Max(0,_billOffset-20);Reload();};_billOlder.Pressed+=()=>{_billOffset+=20;Reload();};
        _invoices.ItemSelected+=_=>RenderInvoice();invoicePage.AddChild(GameUi.Card(_invoice));
        var buttons=TabletDesign.Flow();_view.Text=L("Отметить просмотренным","Mark as viewed");_pay.Text=L("Оплатить","Pay");
        buttons.AddChild(_view);buttons.AddChild(_amount);buttons.AddChild(_pay);invoicePage.AddChild(buttons);GameUi.Primary(_pay);
        _view.Pressed+=()=>{if(!_view.Disabled&&Selected>0)Send(new(ActionKind.ViewInvoice,OfferId:Selected));};
        _pay.Pressed+=()=>{if(!_pay.Disabled&&Selected>0)Send(new(ActionKind.PayInvoice,OfferId:Selected,Quantity:checked((long)Math.Round((decimal)_amount.Value*100,MidpointRounding.AwayFromZero))));};
        string help=L("Сумма платежа. Ноль списывает доступную часть счёта. Сначала основной долг, затем пени. Просмотр не означает оплату. Резервы и escrow защищены. Долг не запрещает работать.",
            "Payment amount. Zero pays as much as available. Principal first, then penalties. Viewing does not pay. Holds and escrow stay protected. Debt does not block work.");invoicePage.AddChild(GameUi.Hint(help));
        historyPage.AddChild(TabletDesign.Heading(L("Доходы и расходы","Income & expenses"),20));historyPage.AddChild(GameUi.Card(_history));
        var pages=TabletDesign.Flow();_newer.Text=L("‹ Новые операции","‹ Newer operations");_older.Text=L("Ранние операции ›","Older operations ›");pages.AddChild(_newer);pages.AddChild(_older);historyPage.AddChild(pages);
        _newer.Pressed+=()=>{_offset=Math.Max(0,_offset-20);Reload();};_older.Pressed+=()=>{_offset+=20;Reload();};
    }
    private void Send(GameAction action){if(_pending)return;_pending=true;RenderInvoice();_auto.Disabled=true;_submit(action);}
    private string L(string ru,string en)=>PlayerText.Local(_language,ru,en);
    private static Label Wrap()=>new(){AutowrapMode=TextServer.AutowrapMode.WordSmart};
    private long Selected=>_invoices.Selected>=0&&_invoices.Selected<_ids.Length?_ids[_invoices.Selected]:0;
    public void FocusInvoice(long id)
    {_sections.Select("invoices");_billOffset=0;Reload();int index=Array.IndexOf(_ids,id);if(index>=0){_invoices.Select(index);RenderInvoice();}}
    public void ShowData(PersonalAccount data,bool pending)
    {_data=data;_pending=pending;Reload();}
    private void Reload()
    {
        if(_data is null)return;var data=_query?.Invoke(_offset,_billOffset)??_data;_data=data;
        _available.Value.Text=PlayerText.Money(data.Account.AvailableMinor, _language);_debt.Value.Text=PlayerText.Money(data.DebtMinor, _language);_receivable.Value.Text=PlayerText.Money(data.ReceivableMinor, _language);
        _summary.Text=L("Баланс / свободно / резерв: ","Balance / available / reserved: ")+string.Join(" / ",new[]{data.Account.BalanceMinor,data.Account.AvailableMinor,data.Account.ReservedMinor}.Select(value => PlayerText.Money(value, _language)))+"\n"+
            L("Деньги в расчётах по договорам: ","Funds in contract escrow: ")+PlayerText.Money(data.EscrowMinor, _language)+"\n"+
            L("Поступления / списания · ","Account credits / debits · ")+PlayerText.Money(data.IncomeMinor, _language)+" / "+PlayerText.Money(data.ExpensesMinor, _language)+"\n"+
            L("Долг / ещё не выставлено / к получению: ","Debt / unbilled / receivable: ")+PlayerText.Money(data.DebtMinor, _language)+" / "+PlayerText.Money(data.AccruedMinor, _language)+" / "+PlayerText.Money(data.ReceivableMinor, _language)+"\n"+
            L("Доступные деньги можно потратить сейчас. Резерв уже обещан по заявкам. Средства в расчётах удерживаются до исполнения договора или возврата. Поступления включают возвраты.",
                "Available funds can be spent now. Holds back open orders. Escrow remains locked until delivery or refund. Credits include refunds.");
        _refreshing=true;_auto.SetPressedNoSignal(data.AutoPay);_auto.Disabled=_pending||data.Rules is null;_refreshing=false;
        long selected=Selected;
        if(selected>0&&_query is not null&&_knownBillCount>0&&data.InvoiceCount>_knownBillCount&&!data.Invoices.Take(20).Any(i=>i.Id==selected))
        {_billOffset+=data.InvoiceCount-_knownBillCount;data=_query(_offset,_billOffset);_data=data;}
        _knownBillCount=data.InvoiceCount;var invoices=data.Invoices.Take(20).ToArray();var ids=invoices.Select(i=>i.Id).ToArray();
        // Keep selection and page during live updates; never rebuild the surrounding scroll.
        if(!_ids.SequenceEqual(ids)){_ids=ids;_invoices.Clear();foreach(var i in invoices)_invoices.AddItem((i.Remaining==0?L("Оплачен","Paid"):PlayerText.Money(i.Remaining, _language)+L(" к оплате"," due"))+" · "+(i.Viewed?"":"● ")+"#"+i.Id);if(_ids.Length>0)_invoices.Select(Math.Max(0,Array.IndexOf(_ids,selected)));}
        _newer.Disabled=_offset==0;_older.Disabled=_query is null||_offset+20>=data.OperationCount;
        _billNewer.Disabled=_billOffset==0;_billOlder.Disabled=_query is null||_billOffset+20>=data.InvoiceCount;
        _history.Text=string.Join('\n',data.Operations.Take(20).Select(o=>$"t{o.Tick} · {(o.AmountMinor>0?"+":"−")}{PlayerText.Money(Math.Abs(o.AmountMinor), _language)} · {Kind(o.Kind)} · {Party(o.Counterparty,o.CounterpartyKind)}"));
        if(data.Operations.IsEmpty)_history.Text=L("Операций пока нет.","No operations yet.");RenderInvoice();if(IsInsideTree()&&Size.X>0)GameUi.FitControls(this,Size.X);
    }
    private string Party(ParticipantId? actor,string kind)=>actor?.Value==0?(kind=="Capital"?L("Столица","Capital"):L("Город","City")):actor is {} id?WorldSkins.ActorName(id.Value,_language):kind switch
    {"Treasury"=>L("Город","City"),"WagesSink"=>L("Работники","Staff"),"CapitalBudget" or "Capital"=>L("Столица","Capital"),"External"=>L("Внешний рынок","External market"),"RoadClearing"=>L("Получатели дорожной платы","Road recipients"),_=>L("Расчёты по договору","Contract settlement")};
    private string Kind(string kind)
    {
        if(kind.StartsWith("ServiceFunding:",StringComparison.Ordinal))return L("Резерв оплаты доставки","Delivery escrow funding");
        if(kind.StartsWith("ServicePayment:",StringComparison.Ordinal))return L("Оплата доставленной части","Delivered part payment");
        if(kind.StartsWith("ServiceLateRefund:",StringComparison.Ordinal))return L("Возврат за просроченную часть","Late delivery refund");
        if(kind.StartsWith("ServiceDriverWages:",StringComparison.Ordinal))return L("Зарплата водителя доставки","Delivery driver wages");
        if(kind.StartsWith("ServiceRefund:",StringComparison.Ordinal))return L("Возврат оплаты доставки","Delivery refund");
        if(kind.StartsWith("RoadPrincipal:",StringComparison.Ordinal))return L("Оплата дороги","Road payment");
        if(kind.StartsWith("RoadRevenue:",StringComparison.Ordinal))return L("Доход дороги","Road income");
        if(kind.StartsWith("RoadPenalty:",StringComparison.Ordinal))return L("Пени","Penalty");
        return kind switch
        {"Wages" or "EquipmentTravelWages" or "LogisticsWages" or "RoadWages" or "HandlingWages"=>L("Зарплата","Wages"),"VehiclePurchase"=>L("Покупка машины","Vehicle purchase"),"RoadConstruction"=>L("Запуск дорожных работ","Starting road works"),"RoadOrderReward"=>L("Городское дорожное задание","City road task"),"Energy"=>L("Производственная услуга","Production service"),"Import" or "ImportPurchase"=>L("Импорт","Import"),"PlotPurchase"=>L("Покупка земли","Land purchase"),"PlotReservation"=>L("Бронь земли","Land reservation"),"Construction"=>L("Строительство","Construction"),"BuildingUpgrade"=>L("Улучшение здания","Building upgrade"),"Demolition"=>L("Снос","Demolition"),
        "ResourcePurchase"=>L("Покупка месторождения","Resource purchase"),"ResourceLease"=>L("Аренда месторождения","Resource lease"),"EquipmentPurchase"=>L("Покупка добывающей техники","Equipment purchase"),"EquipmentUpgrade"=>L("Улучшение техники","Equipment upgrade"),"LogisticsPurchase"=>L("Оснащение логистики","Logistics purchase"),"LogisticsUpgrade"=>L("Улучшение логистики","Logistics upgrade"),
        "CapitalSettlement" or "DeliveryPayment" or "PickupPayment"=>L("Расчёт за товар","Goods settlement"),"CapitalEscrow" or "MarketEscrow" or "DeliveryFunding"=>L("Финансирование договора","Contract funding"),"DeliveryBond"=>L("Залог поставки","Delivery bond"),"DeliveryBondReturn"=>L("Возврат залога","Bond return"),"DeliveryRefund" or "PickupRefund"=>L("Возврат оплаты","Payment refund"),"DeliveryFine" or "PickupFine"=>L("Штраф договора","Contract fine"),
        "HandlingService"=>L("Услуга погрузки","Handling service"),"WorkshopOutfit"=>L("Оснащение цеха","Workshop outfit"),"WorkshopModernization"=>L("Модернизация цеха","Workshop modernization"),_=>L("Операция по счёту","Account operation")};
    }
    private void RenderInvoice()
    {
        var bill=_data?.Invoices.FirstOrDefault(i=>i.Id==Selected);_view.Disabled=_pending||bill is null||bill.Viewed;_pay.Disabled=_pending||bill is null||bill.Remaining==0||_data!.Account.AvailableMinor==0;
        if(bill is null){_invoice.Text=L("Счетов пока нет.","No invoices yet.");return;}
        _invoice.Text=$"#{bill.Id} · t{bill.CreatedTick} · "+(bill.Viewed?L("Просмотрен","Viewed"):L("● Новый","● New"))+" · "+(bill.Remaining==0?L("Оплачен","Paid"):L("Не погашен","Unpaid"))+"\n"+
            L("Основной долг / пени: ","Principal / penalties: ")+PlayerText.Money(bill.PrincipalRemaining, _language)+" / "+PlayerText.Money(bill.PenaltyRemaining, _language)+"\n"+
            L("До конца льготного срока: ","Grace remaining: ")+Math.Max(0,bill.DueTick-_data!.Tick)+L(" с активного времени. "," active seconds. ")+L("Без пеней до t","Penalty-free through t")+bill.DueTick+L(" включительно. "," inclusive. ")+(bill.PrincipalRemaining>0?L("Следующая пеня t","Next penalty t")+bill.NextPenaltyTick:L("Новые пени не начисляются.","No new penalties accrue."))+"\n"+
            string.Join(" · ",bill.Claims.Select(c=>(c.Recipient.Value==0?L("Город","City"):L("Участник #","Participant #")+c.Recipient.Value)+": "+PlayerText.Money(c.PrincipalMinor-c.PaidMinor, _language)));
        _invoice.AddThemeColorOverride("font_color",bill.Viewed?TabletDesign.Ink:new Color("bb3030"));
    }
}
