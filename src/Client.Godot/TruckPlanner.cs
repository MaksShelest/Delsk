using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class TruckPlanner : VBoxContainer
{
    private sealed record Choice(Cell Position,string Caption,CargoAction Action);
    private readonly List<Choice> _choices=[];
    private readonly List<FreightStop> _stops=[];
    private readonly RouteMiniMap _map;
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly long _id;
    private readonly LineEdit _title=new(){Text="Мой маршрут",MaxLength=60};
    private readonly OptionButton _picker=new(){FitToLongestItem=false,ClipText=true};
    private readonly OptionButton _split=new(){Name="LoadSplit"};
    private readonly VBoxContainer _points=new();
    private readonly SpinBox _units=new(){MinValue=0,MaxValue=10000,Step=1,CustomMinimumSize=new(128,42)};
    private readonly CheckBox _repeat=new(){ButtonPressed=true};
    private readonly Label _estimate=GameUi.Text(),_status=GameUi.Text();
    private readonly Button _save,_pause,_cancel;
    private bool _initialized;
    private CheckBox? _home;
    private SpinBox? _low,_target,_reserve;
    private Button? _finish;
    private readonly Dictionary<(long,long),Cell> _sites=[];
    private readonly SpinBox _minimum=new(){Value=50,MaxValue=100,Suffix="%"};
    private readonly SpinBox _delay=new(){Value=45,MaxValue=10000};
    private readonly SpinBox _batches=new(){MinValue=1,MaxValue=100,Value=6};
    private readonly CheckBox _optional=new();
    private readonly CheckBox _urgent=new(){ButtonPressed=true};
    private readonly SpinBox _pay=new(){MinValue=0,MaxValue=1000000,Step=.01};
    private readonly HFlowContainer _hire=TabletDesign.Flow();
    private bool Automatic=>_scenario.Economy?.Industry?.Automation==true;
    private PlayerView? _view;
    private RouteRun? _run;
    private long _capacity;
    private string L(string ru,string en)=>PlayerText.Local(_language,ru,en);
    private string Describe(CargoAction a)=>(a.Load?L("Забрать ","Load "):L("Выгрузить ","Unload "))+
        PlayerText.Item(_language,a.Item)+(a.Units==0?"":" ×"+a.Units)+(a.Optional?L(" (если есть)"," (if available)"):"")+
        (a.Purchase is {} p ? L(" · закупка "," · purchase ")+(p.Contract>0?"№"+p.Contract:PlayerText.Money(p.Ceiling,_language))+
            (p.Target is {} t?$" · {t.ReorderAt} → {t.Units}":""):"");
    public TruckPlanner(ScenarioDefinition scenario,string language,long vehicle,Action<GameAction> submit)
    {
        Name="TruckPlanner";
        _scenario=scenario;_language=language;_id=vehicle;
        _map=new(scenario){CustomMinimumSize=new(0,164),Letters=true};
        _map.Chosen+=cell=>{
            if(_choices.Count==0)return;
            var at=_choices.MinBy(c=>Math.Abs(c.Position.X-cell.X)+Math.Abs(c.Position.Z-cell.Z))!.Position;
            var i=_choices.FindIndex(c=>c.Position==at);
            if(i>=0)_picker.Select(i);
        };
        AddChild(_status);
        if(Automatic)
        {
            AddChild(_hire);
            void Wage(long? value)
            {
                if(_view?.Logistics.FirstOrDefault(l=>l.VehicleId==vehicle) is {} l)
                    submit(new(ActionKind.SetWage,Group:l.GroupId,WageMinor:value??PlayerDesk.MinorFromCoins(_pay.Value)));
            }
            _hire.AddChild(_pay);
            _hire.AddChild(GameUi.Button("HireDriver",L("Нанять / ставка","Hire / rate"),()=>Wage(null)));
            _hire.AddChild(GameUi.Button("ReleaseDriver",L("Уволить","Release"),()=>Wage(0)));
            AddChild(GameUi.Hint(L("Ставка за рабочий тик. Набор идёт через рынок труда. Без маршрута машина остаётся личной.","Pay per working tick. Hiring uses the labor market. Without a route the vehicle stays personal.")));
            var modes=TabletDesign.Flow();AddChild(modes);
            modes.AddChild(GameUi.Button("SupplyPreset",L("Снабжение","Supply"),()=>Preset(false)));
            modes.AddChild(GameUi.Button("SalePreset",L("Сбыт","Distribution"),()=>Preset(true)));
            modes.AddChild(GameUi.Button("CustomPreset",L("Свой маршрут","Custom route"),()=>{_stops.Clear();Render();}));
        }
        else {foreach(Node node in new Node[]{_pay,_hire,_minimum,_delay,_batches,_urgent})node.Free();}
        AddChild(_title);AddChild(_map);
        AddChild(GameUi.Hint(L("Нажмите на карту или выберите операцию из списка. Ноль означает доступную партию.","Pick a point on the map or choose an operation. Zero means available stock.")));
        AddChild(_picker);
        if(scenario.Economy?.Industry?.Supply!=null)
        {
            _home=new(){Text=L("Вернуться на предприятие","Return to plant")};
            AddChild(_home);
            AddChild(GameUi.Hint(L("Для закупки задайте порог и цель. При нулевой цели действует размер партии. Цена лавки при выборе служит пределом.",
                "Choose a reorder point and target. Zero uses batch size. The selected shop price is a ceiling.")));
            var limits=TabletDesign.Flow();AddChild(limits);
            SpinBox Field(string caption,double step=1)
            {
                var cell=new VBoxContainer();limits.AddChild(cell);cell.AddChild(GameUi.Text(caption));
                var field=new SpinBox{MinValue=0,MaxValue=1000000,Step=step,CustomMinimumSize=new(130,42)};
                cell.AddChild(field);return field;
            }
            _low=Field(L("Ниже, шт.","Below, units"));
            _target=Field(L("До, шт.","Target, units"));
            _reserve=Field(L("Не тратить","Keep cash"),.01);
            _finish=GameUi.Button("FinishTrip",L("Завершить рейс с грузом","Finish current trip"),
                ()=>submit(new(ActionKind.FinishItinerary,VehicleId:vehicle)));
            AddChild(_finish);
        }
        var add=TabletDesign.Flow();AddChild(add);
        add.AddChild(_units);
        if(Automatic)
        {
            _optional.Text=L("Можно пропустить","Optional pickup");add.AddChild(_optional);
        }
        else _optional.Free();
        add.AddChild(GameUi.Button("AddStop",L("+ Остановка","+ Stop"),()=>Append(false)));
        add.AddChild(GameUi.Button("AddWork",L("+ Операция","+ Operation"),()=>Append(true)));
        AddChild(_points);
        var mode=TabletDesign.Flow();AddChild(mode);
        foreach(var name in new[]{L("Поровну","Equal"),L("Вручную, %","Manual, %"),L("По потребностям","By demand")})_split.AddItem(name);
        _split.CustomMinimumSize = new(204,42);mode.AddChild(_split);_split.ItemSelected+=_=>Render();
        _repeat.Text=L("Повторять","Repeat");mode.AddChild(_repeat);
        if(Automatic)
        {
            var fields=TabletDesign.Flow();AddChild(fields);
            foreach(var pair in new[]{(L("Мин. загрузка","Min. load"),_minimum),(L("Ждать тиков","Wait ticks"),_delay),(L("Запас партий","Batches"),_batches)})
            {
                var cell=new VBoxContainer();fields.AddChild(cell);
                cell.AddChild(GameUi.Text(pair.Item1));pair.Item2.CustomMinimumSize=new(128,42);cell.AddChild(pair.Item2);
            }
            _urgent.Text=L("Срочно при остановке цеха","Urgent on shortage");fields.AddChild(_urgent);
        }
        AddChild(_estimate);
        var controls=TabletDesign.Flow();AddChild(controls);
        _save=GameUi.Button("Run",L("Сохранить и запустить","Save and start"),()=>submit(new(ActionKind.SetItinerary,
            VehicleId:vehicle,Route:new(_title.Text,[.._stops],_repeat.ButtonPressed,(LoadSplit)_split.Selected,
                Automatic?new((int)_minimum.Value,(int)_delay.Value,(int)_batches.Value,_urgent.ButtonPressed):null,_home?.ButtonPressed==true))),true);
        _pause=GameUi.Button("PauseRoute","",()=>submit(new(ActionKind.SetItinerary,VehicleId:vehicle,Enabled:_run?.Paused==true)));
        _cancel=GameUi.Button("StopRoute",Automatic?L("В личный режим","Personal mode"):L("Отменить","Cancel"),()=>submit(new(ActionKind.SetItinerary,VehicleId:vehicle,Repeat:true)));
        controls.AddChild(_save);controls.AddChild(_pause);controls.AddChild(_cancel);
    }

    private void Preset(bool sale)
    {
        if(_view?.Logistics.FirstOrDefault(l=>l.VehicleId==_id) is not {} line)return;
        var plant=_view.Enterprises.Single(e=>e.Id==line.EnterpriseId);
        var recipe=_scenario.Recipes.Single(r=>r.Id==plant.RecipeId);
        _stops.Clear();
        if(sale)
        {
            var item=recipe.OutputItem;
            var shelf=_view.Retail!.Offers.FirstOrDefault(x=>x.Seller==_view.Participant.Id.Value&&
                x.Shelf.Open&&x.Shelf.Item==item&&_view.Buildings.Any(b=>b.Id.Value==x.Shelf.Shop&&b.Level>=2));
            long target=shelf==null?0:_view.Buildings.Single(b=>b.Id.Value==shelf.Shelf.Shop).InputId.Value;
            _stops.Add(new([new(plant.OutputId.Value,item,true)],100));
            _stops.Add(new([new(target,item,false)]));
        }
        else
        {
            List<CargoAction> unload=[];
            foreach(var part in recipe.Ingredients.Take(2))
            {
                var source=_choices.FirstOrDefault(c=>c.Action.Load&&c.Action.Item==part.ItemId);
                if(source==null)continue;
                _stops.Add(new([source.Action],50));
                unload.Add(new(plant.InputId.Value,part.ItemId,false));
            }
            if(unload.Count>0)_stops.Add(new([..unload]));
        }
        _title.Text=sale?L("Сбыт","Distribution"):L("Снабжение","Supply");
        _split.Select(0);_repeat.ButtonPressed=true;Render();
        if(_stops.Count==0)_estimate.Text=L("Нужен накопитель добычи или оплаченный товар.","Set up extraction or purchase goods first.");
    }

    private Cell StopAt(CargoAction action)=>action.Purchase is {} p?_sites.GetValueOrDefault((p.Contract,p.Shop),_map.Current):action.Inventory==0?_view!.ProductionContent!.Terminal:
        _view!.Inventories.Single(i=>i.Id.Value==action.Inventory).Position;

    public void ShowData(PlayerView view,bool pending)
    {
        _view=view;
        _run=view.Retail!.Routes.FirstOrDefault(x=>x.Vehicle==_id);
        var line=view.Logistics.FirstOrDefault(l=>l.VehicleId==_id);
        var vehicle=view.Fleet!.Vehicles.Single(v=>v.Vehicle.Id==_id);
        _capacity=vehicle.Model.CapacityVolume;
        if(_finish!=null)
        {
            _finish.Visible=_run!=null;
            _finish.Disabled=pending||_run?.Finishing==true;
            foreach(var w in view.Retail.Wholesale)_sites[(w.Order.Id,0)]=w.Order.Position;
            foreach(var offer in view.Retail.Offers)_sites[(0,offer.Shelf.Shop)]=offer.Position;
        }
        _batches.MaxValue=view.Economy?.Workshops?.IndustrialPace==5?Math.Max(100,vehicle.Model.CapacityVolume):100;
        _map.Current=vehicle.Position;
        _map.QueueRedraw();
        _pause.Visible=_cancel.Visible=_run!=null;
        _pause.Text=_run?.Paused==true?L("Продолжить","Resume"):L("Пауза","Pause");
        _cancel.Disabled=_pause.Disabled=pending;
        _status.Text=Status(view,_id,_language);
        if(Automatic)
        {
            _hire.Visible=line!=null;
            foreach(var button in _hire.GetChildren().OfType<Button>())button.Disabled=pending;
            _pay.Editable=!pending;
            if(!_initialized&&line!=null)_pay.Value=view.Employment.Single(g=>g.Id==line.GroupId).WageMinor/100d;
        }
        if(!_initialized)
        {
            _initialized=true;
            if(_run!=null)
            {
                _title.Text=_run.Plan.Name;_split.Select((int)_run.Plan.Split);
                _repeat.ButtonPressed=_run.Plan.Repeat;
                if(_home!=null)_home.ButtonPressed=_run.Plan.ReturnHome;
                _stops.AddRange(_run.Plan.Stops);
                if(_run.Plan.Dispatch is {} p)
                {
                    _minimum.Value=p.MinimumPercent;_delay.Value=p.WaitTicks;_batches.Value=p.StockBatches;_urgent.ButtonPressed=p.Urgent;
                }
            }
            Render();
        }
        if(!IsVisibleInTree()&&_choices.Count>0)return;
        var choices=new List<Choice>();
        void Add(long id,string title,string item,bool load)
        {
            var a=new CargoAction(id,item,load);
            var p=StopAt(a);
            choices.Add(new(p,$"({p.X}, {p.Z})  {title}  ·  "+Describe(a),a));
        }
        if(_home!=null)
        {
            foreach(var row in view.Retail.Wholesale.Where(x=>(x.Order.Buyer==view.Participant.Id.Value||x.Order.Buyer==0&&x.Order.Seller!=view.Participant.Id.Value)&&x.Order.Status=="Active"))
            {
                var w=row.Order;
                var op=new CargoAction(0,w.Item,true,Purchase:new(Contract:w.Id));
                choices.Add(new(w.Position,L("Опт ","Wholesale ")+Describe(op)+L(" · доступно "," · available ")+row.Available,op));
            }
            foreach(var row in view.Retail.Offers.Where(x=>x.Seller!=view.Participant.Id.Value&&x.Shelf.Open))
            {
                var op=new CargoAction(0,row.Shelf.Item,true,Purchase:new(Shop:row.Shelf.Shop,Ceiling:row.Shelf.Price));
                choices.Add(new(row.Position,L("Лавка ","Shop ")+row.Shelf.Shop+" · "+Describe(op),op));
            }
        }
        foreach(var receipt in view.Retail.Waiting.DistinctBy(x=>(x.Inventory,x.Item)))
            Add(receipt.Inventory,L("Оплачено","Paid"),receipt.Item,true);
        if(view.ProductionContent?.Pickup is {} source)
            foreach(var s in view.Inventories.Single(i=>i.Id==source).Stock)Add(source.Value,L("Импорт","Import"),s.ItemId,true);
        foreach(var m in view.Equipment!.Where(m=>m.Deployed==true))
            Add(m.StorageId.Value,L("Добыча","Extraction"),m.ResourceItem??_scenario.EquipmentTypes!.Single(t=>t.Id==m.TypeId).ItemId,true);
        foreach(var e in view.Enterprises)
        {
            var recipe=_scenario.Recipes.Single(r=>r.Id==e.RecipeId);
            foreach(var m in recipe.Ingredients)Add(e.InputId.Value,L("Цех","Workshop"),m.ItemId,false);
            Add(e.OutputId.Value,L("Цех","Workshop"),recipe.OutputItem,true);
        }
        if(Automatic)
            foreach(var asset in view.Retail.Service.Where(s=>s.Inventory!=0))
                foreach(var part in asset.Parts)
                    Add(asset.Inventory,L("Обслуживание","Maintenance"),part.Item,false);
        foreach(var b in view.Buildings.Where(b=>b.Kind!=BuildingKind.Production))
        {
            string label=b.Kind==BuildingKind.Shop?L("Лавка","Shop"):L("Склад","Warehouse");
            foreach(var s in view.Inventories.Single(i=>i.Id==b.InputId).Stock)Add(b.InputId.Value,label,s.ItemId,true);
            foreach(var item in _scenario.Items.Where(i=>i.UnitVolume<=_capacity&&(!Automatic||b.Kind!=BuildingKind.Shop||
                (b.Level>=2||_home!=null)&&view.Retail.Offers.Any(s=>s.Shelf.Shop==b.Id.Value&&s.Shelf.Item==i.Id&&s.Shelf.Open))))Add(b.InputId.Value,label,item.Id,false);
        }
        foreach(var item in view.CapitalOffers.Where(x=>x.RemainingQuantity>0).DistinctBy(x=>x.ItemId))
            Add(0,L("Экспорт","Export"),item.ItemId,false);
        if(!_choices.SequenceEqual(choices))
        {
            var prior=_choices.ElementAtOrDefault(_picker.Selected);
            _picker.Clear();_choices.Clear();_choices.AddRange(choices);
            foreach(var c in _choices)_picker.AddItem(c.Caption);
            if(prior!=null&&_choices.Contains(prior))_picker.Select(_choices.IndexOf(prior));
            _map.Allowed=_choices.Select(c=>c.Position).ToHashSet();
            _map.Blocked=[..view.Blocked];
        }
        _save.Disabled=pending||line==null||!Valid();
    }

    public static string Status(PlayerView view,long id,string language)
    {
        string L(string ru,string en)=>PlayerText.Local(language,ru,en);
        var line=view.Logistics.SingleOrDefault(x=>x.VehicleId==id);
        string detail="";
        if(view.Economy?.Industry?.Automation==true)
        {
            detail=L("Владелец № ","Owner #")+view.Participant.Id.Value;
            if(view.Retail!.Service.FirstOrDefault(x=>x.Kind=="vehicle"&&x.Id==id) is {} asset)
                detail+=L("  ·  Износ ","  ·  Wear ")+$"{100-asset.Condition/100m:0.#}%";
            detail+="\n";
        }
        if(line==null)return detail+L("Личный режим. ","Personal mode. ")+L("Назначьте машину предприятию для найма водителя.","Assign this vehicle to a plant to hire a driver.");
        var group=view.Employment.Single(g=>g.Id==line.GroupId);
        string info=detail+L("Водитель ","Driver ")+group.Headcount+"/1 · "+PlayerText.Pay(group.WageMinor,language);
        if(view.Retail!.Routes.FirstOrDefault(x=>x.Vehicle==id) is not {} run)
            return info+L(" · задайте остановки, товар и доли кузова"," · choose stops, goods and load shares");
        var work=run.Plan.Stops[run.Stop].Actions[run.Operation];
        if(view.Economy?.Industry?.Automation==true)
            info+="\n"+L("Рейсы ","Trips ")+run.Cycles+L(" · доставлено "," · volume ")+run.DeliveredVolume+
                L(" · зарплата "," · pay ")+PlayerText.Money(run.TotalPay,language)+
                L(" · дороги "," · roads ")+PlayerText.Money(run.RoadUnits/SimulationEngine.RoadAccrualScale,language)+
                L("\nДалее ","\nNext ")+(run.Stop+1==run.Plan.Stops.Length&&!run.Plan.Repeat?"—":"АБВГДЕ"[(run.Stop+1)%run.Plan.Stops.Length].ToString());
        if(run.Paused&&run.State=="ReviewRoute")
            info+=L("\nПроверьте доступ к точке и спрос на груз.","\nCheck access to the stop and demand for the cargo.");
        if(run.Paused&&run.State=="ReviewDestination")
            info+=L("\nОсвободите место у получателя.","\nFree space at the destination.");
        return info+"  ·  "+run.Plan.Name+"  →  "+"АБВГДЕ"[run.Stop]+"  ·  "+PlayerText.Item(language,work.Item)+"\n"+
            ((run.Paused?"UserPaused":run.State) switch{
                "TargetReached"=>L("Целевой запас обеспечен","Target stock covered"),
                "ContractExpired"=>L("Договор истёк или закрыт","Contract expired or closed"),
                "IncompatibleRecipe"=>L("Изменился рецепт цеха","Workshop recipe changed"),
                "NoStock"=>L("Поставщик снял товар","Item no longer listed"),
                "NoPath" or "NoSafeVehiclePath"=>L("Нет доступного пути","No safe path"),
                "AwaitingLot"=>L("Ожидает партию","Waiting for a lot"),
                "ReturningHome"=>L("Возвращается на предприятие","Returning to plant"),
                "ProductionPaused"=>L("Линия остановлена или выход заполнен","Line stopped or output full"),
                "PriceChanged"=>L("Цена выше предела","Above price ceiling"),
                "AwaitingStock"=>L("Ожидает товар или место на складе","Awaiting stock or space"),
                "NoMoney"=>L("Не хватает денег","Insufficient funds"),
                "SalePending"=>L("Ожидает расчёта за груз","Waiting for settlement"),
                "MovingToTarget" or "Handling"=>L("Подъезд к точке","Approaching stop"),
                "NoDemand"=>L("Нет спроса","No demand"),
                "Departure" or "GroupingCargo"=>L("Ожидает накопления партии","Waiting for batch"),
                "Moving"=>L("В пути","En route"),
                "Loading"=>L("Загружает товар","Loading"),
                "Unloading"=>L("Выгружает товар","Unloading"),
                "Collecting"=>L("Получает оплаченный товар","Collecting purchase"),
                "Queue"=>L("В очереди, позиция ","In queue, position ")+run.Place,
                "NoDestinationSpace"=>L("Ожидает освобождения склада","Destination full"),
                "UserPaused"=>L("Маршрут приостановлен","Paused"),
                "NoDriver"=>L("Нет водителя","No driver"),
                _=>GameUi.Reason(language,run.State)});
    }

    private void Append(bool join)
    {
        if(_picker.Selected<0)return;
        var a=_choices[_picker.Selected].Action with { Units=(long)_units.Value,Optional=Automatic&&_optional.ButtonPressed&&_choices[_picker.Selected].Action.Load };
        if(a.Purchase is {} purchase)
        {
            if(_target!.Value>0 && _low!.Value>=_target.Value)
            { _estimate.Text=L("Порог должен быть меньше цели.","Reorder point must be less than target.");return; }
            a=a with {Purchase=purchase with {Target=_target.Value>0?new((long)_target.Value,(long)_low!.Value):null,
                Reserve=PlayerDesk.MinorFromCoins(_reserve!.Value)}};
        }
        if(join&&_stops.Count>0&&StopAt(_stops[^1].Actions[0])==StopAt(a))
        {
            var last=_stops[^1];
            if(!last.Actions.Any(x=>x.Item==a.Item&&x.Inventory==a.Inventory&&x.Load==a.Load))
                _stops[^1]=last with { Actions=[..last.Actions.Add(a).OrderBy(x=>x.Load)] };
        }
        else if(!join&&_stops.Count<6)_stops.Add(new([a],a.Load?50:0));
        Render();
    }

    private bool Valid()
    {
        var items=new HashSet<string>();
        foreach(var stop in _stops)
            foreach(var a in stop.Actions)
                if(a.Load)items.Add(a.Item);
                else if(!items.Contains(a.Item))return false;
                else if(a.Units==0)items.Remove(a.Item);
        return _stops.Count>=2&&_stops.SelectMany(s=>s.Actions).Where(x=>x.Load).All(x=>
            _stops.SelectMany(s=>s.Actions).Any(y=>y.Item==x.Item&&!y.Load));
    }

    private void Render()
    {
        foreach(var n in _points.GetChildren()){_points.RemoveChild(n);n.QueueFree();}
        _map.Stops=_stops.Select(s=>StopAt(s.Actions[0])).ToArray();_map.Path=_map.Stops;
        _map.QueueRedraw();
        long distance=0;
        for(int i=0;i<_stops.Count;i++)
        {
            int index=i;
            var stop=_stops[i];var p=_map.Stops[i];
            var prior=i==0?_map.Current:_map.Stops[i-1];
            distance+=Math.Abs(p.X-prior.X)+Math.Abs(p.Z-prior.Z);
            var row=TabletDesign.Flow();_points.AddChild(row);
            var title = GameUi.Text("АБВГДЕ"[i]+$"  ({p.X}, {p.Z})   "+string.Join("  ·  ",stop.Actions.Select(Describe)));
            title.CustomMinimumSize = new(238,40);
            title.VerticalAlignment = VerticalAlignment.Center;
            row.AddChild(title);
            if(_split.Selected==1&&stop.Actions.Any(a=>a.Load))
            {
                var field=new SpinBox{MinValue=1,MaxValue=100,Step=1,Value=stop.Share,Suffix="%",CustomMinimumSize=new(105,40)};
                field.ValueChanged+=value=>_stops[index]=_stops[index] with { Share=(int)value };row.AddChild(field);
            }
            void Shift(int offset){int other=index+offset;if(other<0||other>=_stops.Count)return;
                (_stops[index],_stops[other])=(_stops[other],_stops[index]);Render();}
            row.AddChild(GameUi.Button("Earlier","↑",()=>Shift(-1)));
            row.AddChild(GameUi.Button("Later","↓",()=>Shift(1)));
            row.AddChild(GameUi.Button("Delete","×",()=>{_stops.RemoveAt(index);Render();}));
        }
        var movement=_scenario.Economy!.Movement!;
        long time=movement.WholeTicks(distance*movement.EdgeTime(movement.OffroadVehicleSpeed()));
        _estimate.Text=Valid()?L("Оценка без объездов и погрузки · ","Estimate without detours or handling · ")+
            distance+L(" клеток · "," cells · ")+time+L(" тиков · кузов "," ticks · cargo ")+_capacity:
            L("Добавьте 2–6 остановок. Каждой загрузке нужна последующая выгрузка.","Add 2–6 stops. Unload every item after loading it.");
        _save.Disabled=!Valid()||_view!.Logistics.All(l=>l.VehicleId!=_id);
    }
}
