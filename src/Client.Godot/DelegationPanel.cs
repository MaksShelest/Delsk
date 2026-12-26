using Godot;
using Simulation.Core;
using Simulation.Hosting;

// Форма не изменяет план, пока владелец не применит значения. Автообновление
// меняет поля только после подтверждения нового поручения движком.
public partial class DelegationPanel : VBoxContainer
{
    private readonly string _language;
    private readonly OptionButton _stock=new(), _crew=new(), _supplier=new(), _priority=new();
    private readonly SpinBox _budget=Amount(), _reserve=Amount(), _ceiling=Amount(), _keep=Amount(), _wage=Amount();
    private readonly Label _finances=GameUi.Text();
    private readonly Label _report=GameUi.Text(), _status=GameUi.Hint(""), _jobs=GameUi.Text();
    private readonly CheckButton _shop=new(), _buy=new(), _capital=new(), _parts=new(),
        _inputs=new(), _fleet=new(), _own=new(), _contracts=new(), _planned=new();
    private readonly List<(Button Control,Func<GameAction?> Read)> _actions=[];
    private readonly Func<GameAction,ActionAccess> _access;
    private readonly ScenarioDefinition _scenario;
    private readonly long[] _sellers;
    private readonly string[] _items;
    private LogisticsView[] _lines=[];
    private EnterpriseMandate _plan;
    private string? _last;
    private bool _pending;
    private string L(string ru,string en)=>GameUi.L(_language,ru,en);
    private string Money(long n)=>PlayerText.Money(n,_language);
    private static SpinBox Amount()=>new(){MinValue=0,MaxValue=1000000,Step=.01,CustomMinimumSize=new(126,40)};
    private static long Coins(SpinBox box)=>PlayerDesk.MinorFromCoins(box.Value);

    public DelegationPanel(ScenarioDefinition scenario,string language,long enterprise,Action<GameAction> submit,
        Func<GameAction,ActionAccess> access,LivingRules rules)
    {
        _scenario=scenario;_language=language;_access=access;
        _plan=new(rules.PurchasingMinor,5000,3000,Fleet:rules.DelegateFleet);
        void Field(Container group,string name,Control element)
        {
            var col=new VBoxContainer();
            col.AddChild(GameUi.Hint(name));col.AddChild(element);group.AddChild(col);
        }
        void Toggle(Container group,CheckButton toggle,string title)
        {
            toggle.Text=title;group.AddChild(toggle);
        }
        void Button(Container group,string key,string title,Func<GameAction?> read)
        {
            var button=GameUi.Button(key,title,()=>
            {
                if(!_pending && read() is {} a && access(a).Allowed) submit(a);
            });
            group.AddChild(button);
            _actions.Add((button,read));
        }
        AddChild(_report);
        AddChild(_status);
        AddChild(new UiDisclosure(L("Финансы и загрузка","Finances and utilization"),_finances));
        var terms=TabletDesign.Flow();AddChild(terms);
        _ceiling.MinValue=.01;_keep.Step=1;
        Field(terms,L("Закупки / 1000 тиков","Purchases / 1000 ticks"),_budget);
        Field(terms,L("Резерв денег","Cash reserve"),_reserve);
        Field(terms,L("Потолок цены","Unit price cap"),_ceiling);
        Field(terms,L("Оставить на выходе, шт.","Keep at output, units"),_keep);
        _stock.AddItem(L("Минимум","Minimum"));_stock.AddItem(L("Расчётный запас","Adaptive stock"));_stock.AddItem(L("Расширенный","Extended"));
        Field(terms,L("Запас","Stock"),_stock);
        _sellers=[0,..scenario.Participants.Select(p=>p.Id)];
        foreach(var id in _sellers)_supplier.AddItem(id==0?L("Все продавцы","All sellers"):WorldSkins.ActorName(id,language));
        Field(terms,L("Местный поставщик","Local supplier"),_supplier);
        _items=["",..scenario.Items.Select(i=>i.Id)];
        foreach(string item in _items)_priority.AddItem(item==""?L("Обычный порядок","Default order"):PlayerText.Item(language,item));
        Field(terms,L("В первую очередь","Priority"),_priority);
        var flags=TabletDesign.Flow();AddChild(flags);
        Toggle(flags,_inputs,L("Подвоз сырья","Supply"));
        Toggle(flags,_own,L("Свои склады и техника","Own stock and equipment"));
        Toggle(flags,_buy,L("Местные покупки","Buy locally"));
        Toggle(flags,_capital,L("Импорт","Imports"));
        _planned.Name="CheckBeforePayment";
        Toggle(flags,_planned,L("Проверять сбыт, запас и вывоз до оплаты","Check sales, stocks and collection before payment"));
        Toggle(flags,_contracts,L("Опт и договоры","Wholesale and contracts"));
        Toggle(flags,_shop,L("Пополнять лавку","Restock shop"));
        Toggle(flags,_parts,L("Обслуживание","Maintenance"));
        Toggle(flags,_fleet,L("Включить машины","Include trucks"));
        var apply=TabletDesign.Flow();AddChild(apply);
        GameAction Save(bool pause)=>new(ActionKind.SetSupplyPolicy,Enterprise:new(enterprise),Mandate:pause?
            _plan with {Paused=true} : new(Coins(_budget),Coins(_reserve),Coins(_ceiling),(StockMode)_stock.Selected,
                _inputs.ButtonPressed,_shop.ButtonPressed,_parts.ButtonPressed,_buy.ButtonPressed,_capital.ButtonPressed,
                _own.ButtonPressed,_sellers[_supplier.Selected],false,_fleet.ButtonPressed,_items[_priority.Selected],
                (long)_keep.Value,_contracts.ButtonPressed) {Planned=_planned.ButtonPressed});
        Button(apply,"ApplyPlan",L("Применить и запустить","Apply and start"),()=>Save(false));
        Button(apply,"StopPlan",L("Пауза после рейса","Pause after trip"),()=>_last==""||_plan.Paused?null:Save(true));
        Button(apply,"HirePorter",L("Место снабженца · ","Porter position · ")+Money(scenario.Logistics!.PurchasePriceMinor),
            ()=>_lines.Count(l=>l.VehicleId==0)>=rules.MaxPorters?null:new(ActionKind.BuyLogistics,Enterprise:new(enterprise)));
        AddChild(GameUi.Hint(L("Нужен свободный житель. Оплата за рабочие тики сверх бюджета закупок. Для увольнения установите ставку 0. Назначайте машины в транспортном разделе.",
            "Needs a free resident. Wages are separate from purchases. Set pay to 0 to release the crew. Assign trucks in Fleet.")));
        var team=TabletDesign.Flow();AddChild(team);
        _wage.Step=1;_wage.Value=scenario.Logistics.WageMinor;
        Field(team,L("Сотрудники и машины","Staff and vehicles"),_crew);
        Field(team,L("Ставка, сотые","Pay, minor units"),_wage);
        Button(team,"SetCrewPay",L("Изменить ставку","Change pay"),()=>_crew.Selected<0?null:
            new(ActionKind.SetWage,Group:_lines[_crew.Selected].GroupId,WageMinor:(long)_wage.Value));
        AddChild(_jobs);
    }

    public void ShowData(PlayerView view,EnterpriseView plant,bool pending)
    {
        _pending=pending;
        var work=plant.Delegation;
        if(_last!=(work?.Command??""))
        {
            _last=work?.Command??"";
            var p=_plan=work?.Policy??_plan;
            _budget.Value=p.BudgetMinor/100d;_reserve.Value=p.ReserveMinor/100d;_ceiling.Value=p.CeilingMinor/100d;
            _keep.Value=p.Keep;_supplier.Select(Math.Max(0,Array.IndexOf(_sellers,p.Supplier)));
            _priority.Select(Math.Max(0,Array.IndexOf(_items,p.Priority)));_stock.Select((int)p.Stock);
            _inputs.ButtonPressed=p.Supply;_shop.ButtonPressed=p.RefillShop;_parts.ButtonPressed=p.Maintenance;
            _buy.ButtonPressed=p.Local;_capital.ButtonPressed=p.Capital;_own.ButtonPressed=p.Own;
            _fleet.ButtonPressed=p.Fleet;_contracts.ButtonPressed=p.Contracts;_planned.ButtonPressed=p.Planned;
        }
        for(int i=1;i<_sellers.Length;i++)_supplier.SetItemDisabled(i,_sellers[i]==view.Participant.Id.Value);
        var lines=view.Logistics.Where(x=>x.EnterpriseId==plant.Id).OrderBy(l=>l.Id.Value).ToArray();
        string NameOf(LogisticsView l)=>l.VehicleId>0?L("Машина ","Truck ")+l.VehicleId:L("Снабженец ","Porter ")+l.Id.Value;
        if(!lines.Select(x=>x.Id).SequenceEqual(_lines.Select(x=>x.Id)))
        {
            _crew.Clear();
            foreach(var l in lines)_crew.AddItem(NameOf(l));
        }
        _lines=lines;
        var input=view.Inventories.Single(i=>i.Id==plant.InputId);
        var output=view.Inventories.Single(i=>i.Id==plant.OutputId);
        var recipe=_scenario.Recipes.Single(r=>r.Id==plant.RecipeId);
        long batches=recipe.Ingredients.Select(x=>input.Stock.Where(i=>i.ItemId==x.ItemId)
            .Sum(s=>s.Quantity-s.Reserved)/x.Quantity).DefaultIfEmpty().Min();
        _report.Text=L("Сырья на партий основного рецепта · ","Main recipe batches in stock · ")+batches+
            L(" · вход "," · input ")+$"{input.OccupiedVolume}/{input.Capacity}"+L(" · выход "," · output ")+$"{output.OccupiedVolume}/{output.Capacity}";
        _status.Text=work==null?L("Поручение не задано","No mandate"):
            (work.Reason switch {
                "NoCarrier"=>L("Нужен снабженец или машина","Hire a porter or assign a truck"),
                "SupplyCovered"=>L("Запас достаточен","Stock covered"),
                "Waiting"=>L("План действует","Plan active"),
                _=>GameUi.Reason(_language,work.Reason)})+
            L(" · закупки "," · purchases ")+Money(work.Period==view.Tick/1000?work.SpentMinor:0)+" / "+Money(work.Policy.BudgetMinor);
        // При общей полке выручка относится ко всему хозяйству. Затраты цехов
        // доступны отдельно за период наблюдения, включая незаконченные партии.
        var cash=view.PersonalAccount;
        var flow=view.Performance.FirstOrDefault(p=>p.Enterprise==plant.Id.Value);
        var summary=new List<string>{
            L("Всё хозяйство с начала игры · продажи ","Business since start · sales ")+Money(view.GoodsSalesMinor),
            L("Доступные деньги · ","Available cash · ")+Money(view.AvailableCashMinor)
        };
        if (cash!=null)
            summary.Add(L("Все поступления / списания / итог · ","All credits / debits / net · ")+
                Money(cash.IncomeMinor)+" / "+Money(cash.ExpensesMinor)+" / "+Money(cash.IncomeMinor-cash.ExpensesMinor));
        if (flow is { LineTicks: >0 })
        {
            summary.Add(L("Это предприятие с тика ","This plant since tick ")+flow.Start+
                L(" · выпуск "," · output ")+flow.Output+L(" · загрузка "," · utilization ")+$"{100m*flow.Advanced/flow.LineTicks:0.#}%");
            summary.Add(L("Оплата цехов / энергия · ","Production payroll / energy · ")+
                Money(flow.LaborMinor)+" / "+Money(flow.EnergyMinor));
            summary.Add(L("Ограничение · ","Constraint · ")+GameUi.Reason(_language,flow.Constraint));
        }
        _finances.Text=string.Join("\n",summary);
        _jobs.Text=string.Join("\n",lines.Select(l=>
        {
            var g=view.Employment.Single(g=>g.Id==l.GroupId);
            return NameOf(l)+$" · {g.Headcount}/{g.Capacity} · "+PlayerText.Pay(g.WageMinor,_language)+
                L(" · рейсов "," · trips ")+l.CompletedTrips+" · "+GameUi.Reason(_language,l.ReasonCode)+
                (l.Trip is {} t?" · "+PlayerText.Item(_language,t.ItemId)+$" ×{t.Quantity} ({t.Position.X}, {t.Position.Z})":"");
        }));
        foreach(var (button,read) in _actions) button.Disabled=_pending||read() is not {} a||!_access(a).Allowed;
    }
}
