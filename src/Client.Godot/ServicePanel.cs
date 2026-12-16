using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Own and bilateral orders only. Merely arriving notifications never open a modal or pause time.</summary>
public partial class ServicePanel : VBoxContainer
{
    private readonly string _language;private readonly ScenarioDefinition _scenario;private readonly Action<GameAction> _submit;
    private readonly Func<ServiceTerms,ServiceQuoteResult>? _query;
    private readonly Func<GameAction,ActionAccess>? _access;
    private PlayerView? _lastView;private bool _lastPending;private int _orderOffset;
    private readonly Button _newerOrders=new(){Name="ServiceOrdersNewer"},_olderOrders=new(){Name="ServiceOrdersOlder"};
    private readonly OptionButton _vehicle=new(){Name="ServiceVehicle"},_source=new(){Name="ServiceSource"},_dest=new(){Name="ServiceDestination"},_item=new(){Name="ServiceItem"},_purchase=new(){Name="ServicePurchase"},_contract=new(){Name="ServiceContract"};
    private readonly SpinBox _quantity=new(){Name="ServiceQuantity",MinValue=1,MaxValue=1000000,Value=1};
    private readonly GridContainer _formGrid=new(){Columns=3,SizeFlagsHorizontal=SizeFlags.ExpandFill};
    private readonly VBoxContainer _rights=new();private readonly Label _quoteSummary=GameUi.Hint("");
    private readonly Label _quoteText=new(){Name="ServiceQuote",AutowrapMode=TextServer.AutowrapMode.WordSmart};
    private readonly Button _calculate=new(){Name="ServiceCalculate"},_request=new(){Name="ServiceRequest"};
    private readonly VBoxContainer _owned=new(),_orders=new();private readonly Label _catalog=new(){AutowrapMode=TextServer.AutowrapMode.WordSmart};
    private readonly Dictionary<long,(Label Label,ProgressBar Bar)> _responses=[];private ServiceQuote? _quote;private string _key="";private readonly List<(Button Button,GameAction Action)> _buttons=[];
    public ServicePanel(ScenarioDefinition scenario,string language,Action<GameAction> submit,Func<ServiceTerms,ServiceQuoteResult>? query,Func<GameAction,ActionAccess>? access=null)
    {
        _scenario=scenario;_language=language;_submit=submit;_query=query;_access=access;
        AddChild(GameUi.Intro(L("Доставка и заказы","Delivery & orders"),L("Следите за принятыми заказами или рассчитайте новую перевозку. Груз движется физически; оплата — по доставленной части.","Track accepted orders or quote a new delivery. Cargo moves physically; payment follows delivered quantities."),"truck",64));
        var pages=TabletDesign.Flow();_newerOrders.Text=L("‹ Новые заказы","‹ Newer orders");_olderOrders.Text=L("Ранние заказы ›","Older orders ›");pages.AddChild(_newerOrders);pages.AddChild(_olderOrders);AddChild(pages);AddChild(_orders);
        var request=new VBoxContainer();request.AddChild(TabletDesign.Heading(L("Заказать перевозку","Request delivery"),20));request.AddChild(_formGrid);AddChild(GameUi.Card(request));
        Field(L("Источник","Source"),_source);Field(L("Товар","Goods"),_item);Field(L("Получатель","Recipient"),_dest);Field(L("Перевозчик и машина","Carrier & vehicle"),_vehicle);Field(L("Количество","Quantity"),_quantity);
        Field(L("Право на оплаченную покупку","Paid purchase right"),_purchase,true);Field(L("Договор получателя","Recipient contract"),_contract,true);request.AddChild(new UiDisclosure(L("Чужой источник или получатель","Foreign source or recipient"),_rights));
        foreach(var i in scenario.Items)_item.AddItem(PlayerText.Item(language,i.Id));
        _calculate.Text=L("Рассчитать","Calculate");_calculate.Pressed+=Calculate;request.AddChild(_calculate);request.AddChild(_quoteSummary);
        _request.Text=L("Заказать доставку","Request delivery");GameUi.Primary(_request);_request.Disabled=true;_request.Pressed+=()=>{if(_quote is {} q)_submit(new(ActionKind.RequestDeliveryService,VehicleId:q.Terms.VehicleId,Source:q.Terms.Source,Destination:q.Terms.Destination,ItemId:q.Terms.ItemId,Quantity:q.Terms.Quantity,PurchaseId:q.Terms.PurchaseId,ContractId:q.Terms.ContractId,ServiceQuote:q.Token));};request.AddChild(_request);request.AddChild(new UiDisclosure(L("Подробности расчёта","Quote details"),_quoteText));
        var own=new VBoxContainer();own.AddChild(_owned);own.AddChild(_catalog);var ownFold=new UiDisclosure(L("Предлагать перевозку и каталог машин","Offer delivery & vehicle catalog"),own);ownFold.GetChild<Button>(0).Name="ServiceOwnServicesToggle";AddChild(ownFold);
        Resized+=()=>_formGrid.Columns=Size.X>=680?3:1;
        void Page(int delta){_orderOffset=Math.Max(0,_orderOffset+delta);_key="";if(_lastView is {} view)ShowData(view,_lastPending);}
        _newerOrders.Pressed+=()=>Page(-20);_olderOrders.Pressed+=()=>Page(20);
        foreach(var select in new[]{_vehicle,_source,_dest,_item,_purchase,_contract})select.ItemSelected+=_=>Invalidate();_quantity.ValueChanged+=_=>Invalidate();
    }
    private string L(string ru,string en)=>PlayerText.Local(_language,ru,en);
    private void Field(string name,Control control,bool advanced=false){var box=new VBoxContainer{SizeFlagsHorizontal=SizeFlags.ExpandFill};box.AddChild(GameUi.Hint(name));box.AddChild(control);if(advanced)_rights.AddChild(box);else _formGrid.AddChild(box);}
    private void Invalidate(){_quote=null;_request.Disabled=true;_quoteText.Text=_quoteSummary.Text=L("Нажмите «Рассчитать» для текущих условий.","Calculate the current terms.");}
    private static long Id(OptionButton b)=>b.Selected<0?0:b.GetItemMetadata(b.Selected).AsInt64();
    private void Fill(OptionButton b,IEnumerable<(long Id,string Text)> rows)
    {if(b.GetPopup().Visible)return;long old=Id(b);b.Clear();int n=0;foreach(var row in rows){b.AddItem(row.Text);b.SetItemMetadata(n,row.Id);if(row.Id==old)b.Select(n);n++;}if(n==0){b.AddItem(L("Нет доступных вариантов","No available options"));b.SetItemMetadata(0,0L);b.SetItemDisabled(0,true);}}
    private static string Coordinates(Cell c)=>$"({c.X},{c.Z})";
    private void Calculate()
    {
        if(_query is null||_item.Selected<0)return;
        var result=_query(new(Id(_vehicle),new(Id(_source)),new(Id(_dest)),_scenario.Items[_item.Selected].Id,(long)_quantity.Value,Id(_purchase),Id(_contract)));
        _quote=result.Quote;_request.Disabled=_quote is null;
        if(_quote is not {} q){_quoteText.Text=_quoteSummary.Text=GameUi.Reason(_language,result.Reason);return;}
        UpdateQuote(q);
        _quoteText.Text=L("Рейсов: ","Trips: ")+q.Trips+L(" · за рейс до "," · up to ")+q.QuantityPerTrip+L(" шт.\nСтоимость: "," units/trip\nFee: ")+PlayerText.Money(q.FeeMinor, _language)+L(" · время ≈ "," · ETA ≈ ")+q.EtaTicks+L(" тиков (погрузка/разгрузка "," ticks (handling ")+q.HandlingTicks+").\n"+
            L("Срок: тик принятия + ","Due: acceptance tick + ")+(q.EtaTicks+q.BufferTicks)+L(". Порожних возвратов: ",". Empty return legs: ")+(q.Trips-1)+".\n"+
            L("Склад: занято ","Storage: occupied ")+q.DestinationOccupiedVolume+" / "+q.DestinationCapacity+L("; ожидается ещё ","; expected inbound ")+q.ExpectedIncomingVolume+L(" + этот заказ "," + this order ")+q.Volume+L(". Прогноз не резервирует вместимость; новые заказы при переполнении недоступны.",". Forecast does not reserve capacity; overflow prevents new orders.")+"\n"+
            (q.CargoRightsDeadline>0?L("Право на груз до t","Cargo rights through t")+q.CargoRightsDeadline+"\n":"")+L("Маршрут: ","Route: ")+Coordinates(q.VehiclePosition)+" → "+Coordinates(q.SourcePosition)+" → "+Coordinates(q.DestinationPosition)+L(". Оценка предполагает свободный путь и текущие средства погрузки. Выплата — после доставки.",". Estimate assumes clear roads and current handling resources. Payout follows actual delivery.")+(q.ReturnInventory is {} ret?"\n"+L("Возврат при отмене: склад #","Cancellation return: inventory #")+ret.Value:"");
    }
    private void UpdateQuote(ServiceQuote q)
    {
        if(_lastView is not {} view)return;
        long remaining=view.AvailableCashMinor-q.FeeMinor;
        _request.Disabled=_lastPending || remaining<0;
        _quoteSummary.Text=L("Резерв за перевозку ","Delivery hold ")+PlayerText.Money(q.FeeMinor,_language)+
            (remaining<0 ? L(" · не хватает "," · short "):L(" · останется "," · left "))+PlayerText.Money(Math.Abs(remaining),_language)+
            "\n"+L("Рейсов ","Trips ")+q.Trips+L(" · ориентировочно "," · estimated ")+GameDuration.Format(q.EtaTicks,_language)+
            L(" · срок после принятия "," · due after acceptance within ")+GameDuration.Format(q.EtaTicks+q.BufferTicks,_language)+
            L(". Перевозчик может отказаться.",". The carrier may decline.");
    }
    private static void Clear(Container host){foreach(Node n in host.GetChildren()){host.RemoveChild(n);n.QueueFree();}}
    private void Button(Container host,string name,string text,GameAction action){var b=new Button{Name=name,Text=text,FocusMode=FocusModeEnum.None};b.SizeFlagsHorizontal=SizeFlags.ShrinkBegin;b.CustomMinimumSize=new(40,40);b.Pressed+=()=>{if(b.Disabled)return;b.Disabled=true;_submit(action);};host.AddChild(b);_buttons.Add((b,action));}
    public void FocusOrder(long id)
    {
        if(id<=0||_lastView?.Services is not {} data)return;
        var orders=data.OwnOrders.Reverse().ToArray();int index=Array.FindIndex(orders,o=>o.Id==id);if(index<0)return;_orderOffset=index/20*20;_key="";ShowData(_lastView,_lastPending);
        if(_orders.FindChild("ServiceOrder_"+id,true,false) is Control row)UiNavigation.Reveal(row);
    }
    public void FocusVehicle(long id)
    {
        for(int i=0;i<_vehicle.ItemCount;i++)if(_vehicle.GetItemMetadata(i).AsInt64()==id){_vehicle.Select(i);Invalidate();UiNavigation.Reveal(_vehicle);return;}
        if(_owned.FindChild("ServiceOffer_"+id,true,false) is Control offer)UiNavigation.Reveal(offer);
    }
    public void ShowData(PlayerView view,bool pending)
    {
        if(view.Services is not {} data)return;_lastView=view;_lastPending=pending;
        var allOrders=data.OwnOrders.Reverse().ToArray();_orderOffset=Math.Clamp(_orderOffset,0,Math.Max(0,(allOrders.Length-1)/20*20));var shownOrders=allOrders.Skip(_orderOffset).Take(20).ToArray();
        _newerOrders.Disabled=pending||_orderOffset==0;_olderOrders.Disabled=pending||_orderOffset+20>=allOrders.Length;
        string key=_orderOffset+"|"+view.Participant.Busy+"|"+view.Participant.Position+"|"+string.Join(',',shownOrders.Select(o=>view.Tick>o.DeadlineTick+(data.Execution?.Rules.ForceCloseAfterTicks??1200)))+"|"+string.Join('|',data.Execution?.Runs.Select(r=>$"{r.Run.Order}:{r.Run.Stage}:{r.Run.Cancellation}:{r.Automatic}:{r.AtTarget}:{r.Headcount}:{r.Run.Reason}:{r.Run.ReturnInventory.Value}")??[])+"|"+string.Join('|',data.Execution?.Crews.Select(c=>$"{c.Vehicle}:{c.Group.Headcount}:{c.Group.WageMinor}:{c.Group.PendingWageMinor}:{c.Group.ReadinessReason}")??[])+"|"+string.Join(';',data.Catalog.Select(c=>$"{c.VehicleId}:{c.Available}"))+"|"+string.Join(',',data.OwnListings)+"|"+string.Join(';',shownOrders.Select(o=>$"{o.Id}:{o.State}:{o.CustomerViewed}:{o.CarrierViewed}"))+"|"+string.Join(',',data.OwnPoints.Select(p=>p.Inventory.Value))+"|"+string.Join(',',view.Fleet?.Vehicles.Select(v=>$"{v.Vehicle.Id}:{v.Vehicle.Driver}")??[])+"|"+string.Join(',',view.Market?.Allocations.Select(a=>$"{a.Id}:{a.ClosedTick}")??[]);
        if(key!=_key)
        {
            var restoreScroll=UiNavigation.KeepScroll(this);var restoreFocus=UiNavigation.KeepFocus(this);_key=key;_buttons.Clear();_responses.Clear();_runDisplays.Clear();Clear(_owned);Clear(_orders);
            foreach(var car in view.Fleet?.Vehicles??[])
            {var v=car.Vehicle;var model=view.Fleet!.Models.Single(m=>m.Id==v.ModelId);if(model.MaterialsOnly)continue;bool listed=data.OwnListings.Contains(v.Id);Button(_owned,"ServiceOffer_"+v.Id,(model.EquipmentTypeId is null?model.Name:L("Добывающая техника","Extraction machine"))+" · "+(listed?L("Снять с линии","Stop accepting"):L("Принимать заказы доставки","Accept delivery orders")),new(ActionKind.SetDeliveryService,VehicleId:v.Id,Enabled:!listed));}
            Fill(_vehicle,data.Catalog.Where(c=>c.Carrier!=view.Participant.Id).Select(c=>(c.VehicleId,WorldSkins.ActorName(c.Carrier.Value,_language)+" · "+(view.Fleet?.Models.FirstOrDefault(m=>m.Id==c.ModelId)?.Name??L("Машина","Vehicle"))+" · "+c.CapacityVolume+" · "+(c.Available?L("Свободна","Available"):L("Занята","Busy")))));
            Fill(_source,data.OwnPoints.Where(p=>p.CanSource).Select(p=>(p.Inventory.Value,$"{PointName(p)} · {Coordinates(p.Position)}")));
            Fill(_dest,data.OwnPoints.Where(p=>p.CanReceive||view.Contracts?.Any(d=>d.Supplier==view.Participant.Id&&d.DestinationInventory==p.Inventory&&d.ClosedTick is null)==true).Select(p=>(p.Inventory.Value,$"{PointName(p)} · {Coordinates(p.Position)}")));
            Fill(_purchase,new[]{(0L,L("Свой груз","Own goods"))}.Concat((view.Market?.Allocations??[]).Where(a=>a.Buyer==view.Participant.Id&&a.ClosedTick is null).Select(a=>(a.Id,$"#{a.Id} · {PlayerText.Item(_language,a.ItemId)} ×{a.RemainingQuantity} · t{a.DeadlineTick}"))));
            Fill(_contract,new[]{(0L,L("Свой получатель","Own recipient"))}.Concat((view.Contracts??[]).Where(d=>d.Supplier==view.Participant.Id&&d.ClosedTick is null).Select(d=>(d.Id,$"#{d.Id} · {PlayerText.Item(_language,d.ItemId)} · t{d.DeadlineTick}"))));
            foreach(var order in shownOrders)
            {
                var row=new VBoxContainer{Name="ServiceOrder_"+order.Id};_orders.AddChild(TabletDesign.Wrap(row));bool carrier=order.Carrier==view.Participant.Id;bool seen=carrier?order.CarrierViewed:order.CustomerViewed;
                var receipt=order.Quote;
                string due=order.DeadlineTick>0 ?
                    L(" · доставить до "," · due by ")+GameDuration.Format(order.DeadlineTick,_language):
                    L(" · срок после принятия "," · due after acceptance within ")+GameDuration.Format(receipt.EtaTicks+receipt.BufferTicks,_language);
                row.AddChild(new Label
                {
                    Text=(seen?"":"● ")+State(order.State)+" · "+WorldSkins.ActorName(order.Customer.Value,_language)+
                        " → "+WorldSkins.ActorName(order.Carrier.Value,_language)+" · "+PlayerText.Item(_language,receipt.Terms.ItemId)+
                        " ×"+receipt.Terms.Quantity+" · "+PlayerText.Money(receipt.FeeMinor,_language)+
                        L(" · рейсов "," · trips ")+receipt.Trips+" · ≈"+GameDuration.Format(receipt.EtaTicks,_language)+"\n"+
                        Coordinates(receipt.SourcePosition)+" → "+Coordinates(receipt.DestinationPosition)+due+
                        (receipt.CargoRightsDeadline>0?L(" · право на груз до "," · cargo rights until ")+
                            GameDuration.Format(receipt.CargoRightsDeadline,_language):"")+"\n"+
                        (data.Execution?.Runs.Any(r=>r.Run.Order==order.Id)==true ?
                            L("Фактическое исполнение ниже. Оплата по разгрузке.","Actual execution below. Payment follows unloading.") :
                            TabletText.Reason(_language,order.Reason)),
                    AutowrapMode=TextServer.AutowrapMode.WordSmart
                });
                if(order.State is "Pending" or "Requote"){var time=new Label();var bar=new ProgressBar{Name="ServiceResponse_"+order.Id,MaxValue=data.Rules.ResponseTicks,ShowPercentage=false,CustomMinimumSize=new(0,12)};row.AddChild(time);row.AddChild(bar);_responses.Add(order.Id,(time,bar));}
                if(!seen)Button(row,"ServiceView_"+order.Id,L("Отметить просмотренным","Mark viewed"),new(ActionKind.ViewDeliveryService,ServiceId:order.Id));
                if(carrier&&order.State=="Pending")Button(row,"ServiceAccept_"+order.Id,L("Принять","Accept"),new(ActionKind.AcceptDeliveryService,ServiceId:order.Id));
                if(carrier&&order.State is "Pending" or "Requote")Button(row,"ServiceReject_"+order.Id,L("Отклонить","Reject"),new(ActionKind.RejectDeliveryService,ServiceId:order.Id));
                if(!carrier&&order.State=="Requote"&&order.ProposedQuote is {} revised){row.AddChild(new Label{Text=L("Новый расчёт · ","Revised terms · ")+PlayerText.Money(revised.FeeMinor, _language)+" · ≈"+GameDuration.Format(revised.EtaTicks,_language)+L(" · срок после принятия "," · due after acceptance within ")+GameDuration.Format(revised.EtaTicks+revised.BufferTicks,_language),AutowrapMode=TextServer.AutowrapMode.WordSmart});Button(row,"ServiceConfirm_"+order.Id,L("Подтвердить новые условия","Confirm revised terms"),new(ActionKind.ConfirmDeliveryService,ServiceId:order.Id,ServiceQuote:revised.Token));}
                if(data.Execution is {} execution&&execution.Runs.SingleOrDefault(r=>r.Run.Order==order.Id) is {} run)ShowRun(row,view,order,run,execution);
                else if(order.Active)Button(row,"ServiceCancel_"+order.Id,L("Отменить до погрузки","Cancel before pickup"),new(ActionKind.CancelDeliveryService,ServiceId:order.Id));
            }
            Callable.From(()=>{restoreScroll();restoreFocus();}).CallDeferred();
        }
        foreach(var run in data.Execution?.Runs??[]){var order=data.OwnOrders.FirstOrDefault(o=>o.Id==run.Run.Order);if(order is not null)UpdateRunDisplay(order,run);}
        if(_quote is {} quote&&_query is not null&&_query(quote.Terms).Quote?.Token!=quote.Token){Invalidate();_quoteSummary.Text=_quoteText.Text=L("Условия изменились. Рассчитайте заново перед подтверждением.","Conditions changed. Recalculate before confirming.");}
        foreach(var order in data.OwnOrders.Where(o=>o.State is "Pending" or "Requote")){if(_responses.TryGetValue(order.Id,out var response)){long left=Math.Max(0,order.RespondByTick-view.Tick);response.Label.Text=L("На ответ осталось ","Reply within ")+GameDuration.Format(left,_language);response.Bar.Value=left;}}
        _catalog.Text=L("Каталог: ","Catalog: ")+string.Join(" · ",data.Catalog.Select(c=>WorldSkins.ActorName(c.Carrier.Value,_language)+" · "+(view.Fleet?.Models.FirstOrDefault(m=>m.Id==c.ModelId)?.Name??L("Машина","Vehicle"))+" · "+L("объём ","volume ")+c.CapacityVolume+" · "+Coordinates(c.Position)+" · "+(c.Available?L("Свободна","Available"):L("Занята","Busy"))));
        if(IsInsideTree()&&Size.X>0)GameUi.FitControls(this,Size.X);
        foreach(var (button,action) in _buttons){var permission=_access?.Invoke(action);button.Disabled=pending||permission?.Allowed==false;button.TooltipText=permission?.Allowed==false?PlayerText.Reason(_language,permission.ReasonCode):"";}_calculate.Disabled=pending||Id(_vehicle)==0||Id(_source)==0||(_dest.Selected<0||_dest.IsItemDisabled(_dest.Selected));_request.Disabled=pending||_quote is null;
        if(_quote is {} current)UpdateQuote(current);
        if(_quote is null&&_calculate.Disabled)_quoteSummary.Text=pending?L("Действие ожидает выполнения.","Action queued."):L("Выберите доступного перевозчика, источник и получателя. Для своей машины используйте маршрут предприятия.","Choose an available carrier, source and recipient. For your own vehicle, use an enterprise route.");
    }
    private string PointName(ServicePoint p)=>p.PointType switch{"Capital"=>L("Столица","Capital"),"ImportPickup"=>L("Выдача импорта","Import pickup"),"Extraction"=>L("Добывающая техника","Extraction equipment"),_=>p.Kind==BuildingKind.Warehouse?L("Склад","Warehouse"):p.Kind==BuildingKind.Shop?L("Лавочка","Shop"):L("Предприятие","Enterprise")};
    private string State(string state)=>state switch{"Pending"=>L("Ожидает перевозчика","Awaiting carrier"),"Requote"=>L("Нужно подтверждение новых условий","Reconfirmation required"),"Accepted"=>L("Принят","Accepted"),"Completed"=>L("Доставлен","Completed"),"Rejected"=>L("Отклонён","Rejected"),"Expired"=>L("Время ответа истекло","Response expired"),_=>L("Отменён","Cancelled")};
}
