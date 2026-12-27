using Godot;
using Simulation.Core;
using Simulation.Hosting;

public partial class ShopTablet
{
    public event Action<int>? Navigate;
    private static long Stock(InventoryView store,string item)=>store.Stock.Where(x=>x.ItemId==item).Sum(x=>x.Quantity-x.Reserved);

    private VBoxContainer Section(string heading)
    {
        var card=new VBoxContainer();
        _body.AddChild(GameUi.Card(card));
        card.AddChild(TabletDesign.Heading(heading,19));
        return card;
    }

    private bool _budget;
    private void City(CommunityView city)
    {
        var d=city.Data;
        var tabs=TabletDesign.Flow();
        _body.AddChild(tabs);
        void Page(string title,bool budget)=>tabs.AddChild(GameUi.Button(budget?"Budget":"Employment",title,
            ()=>{_budget=budget;Refresh(true);},_budget==budget));
        Page(L("Жители","People"),false);
        Page(L("Казна","Treasury"),true);
        if(_budget)
        {
            var cash=Section(L("Казна города","Municipal accounts")+"   ·   "+Money(city.Treasury));
            cash.AddChild(GameUi.Text(L("Доступно ","Available ")+Money(city.Available)+
                L("   ·   резерв ","   ·   reserve ")+Money(_scenario.Economy!.Industry!.ReserveMinor)));
            string tax=_scenario.Economy.Industry.City is {} policy
                ? L($"С выручки {city.TaxPercent}%, с заработка {policy.IncomeTax}%",
                    $"Revenue {city.TaxPercent}%, wages {policy.IncomeTax}%")
                : L("Налог с продаж ","Sales tax ")+city.TaxPercent+"%";
            cash.AddChild(GameUi.Text(tax+"   ·   "+Money(city.Tax)));
            cash.AddChild(GameUi.Text(L("Целевая субсидия ","Targeted grant ")+Money(d.Subsidy)+
                L("   ·   дефицит зарплат ","   ·   wage gap ")+Money(d.Shortfall)));
            cash.AddChild(GameUi.Text(L("Общественные зарплаты ","Public payroll ")+Money(d.Salary.Skip(1).Sum())));
            var orders=Section(L("Закупки города","City procurement")+"   ·   "+Money(d.Procurement.Sum()));
            string[] names=[L("Продовольствие","Food"),L("Стройматериалы","Materials"),L("Оснащение","Equipment")];
            for(int i=0;i<3;i++)orders.AddChild(GameUi.Text(names[i]+"   "+Money(d.Procurement[i])+
                L("   ·   доступно сейчас ","   ·   available now ")+Money(d.Order[i])));
            orders.AddChild(GameUi.Hint(d.Living!=null?
                L("Город заказывает товары на часть налогов прошлого периода. Выручка продавца облагается налогом.",
                    "Orders use part of the previous period's taxes. The seller pays tax on revenue."):
                L("Новые заказы ограничены долей налогов за прошлый период. На продажи городу налог не начисляется.",
                "New orders use a share of the preceding period's tax receipts. Municipal purchases are tax-free.")));
            var ledger=Section(L("Деньги в мире","Money supply")+"   ·   "+Money(city.Total));
            ledger.AddChild(GameUi.Text($"{Money(city.Initial)}  +  {Money(city.ExternalIn)}  −  {Money(city.ExternalOut)}"));
            ledger.AddChild(GameUi.Hint(L("Расхождение баланса ","Balance error ")+Money(city.Error)));
            return;
        }
        var people=Section(L("Население","Residents")+"   ·   "+city.Residents);
        people.AddChild(GameUi.Text(L("Частные предприятия ","Private jobs ")+city.PrivateJobs+
            L("   ·   без работы ","   ·   unemployed ")+city.Unemployed));
        if(city.Migration is {} m)
        {
            people.AddChild(GameUi.Text(L("На старте ","Initial ")+m.Initial+L("   ·   предел ","   ·   limit ")+m.Maximum+
                L("   ·   прибыло ","   ·   arrivals ")+m.Arrivals+L("   ·   выбыло ","   ·   departures ")+m.Departures));
            var check=m.Last;
            string reason=!m.Enabled ? L("Миграция отключена","Migration disabled") : check?.Reason switch
            {
                "Growth"=>L("Приток","Inflow"),
                "Crisis"=>L("Длительный кризис","Prolonged crisis"),
                "ShortCrisis"=>L("Краткий спад","Short downturn"),
                "Fraction"=>L("Копится доля жителя","Fractional change accumulating"),
                "PopulationCap"=>L("Достигнут предел","Population limit reached"),
                "NoFreeResidents"=>L("Все жители заняты","All residents employed"),
                "BelowEmployment"=>L("Мало рабочих мест","Low employment"),
                "Food"=>L("Недостаточно еды","Food shortage"),
                "Treasury"=>L("Нет свободных средств казны","No treasury surplus"),
                "Welfare"=>L("Недостаточное благополучие","Welfare below growth threshold"),
                _=>L("Ожидание проверки","Waiting for assessment")
            };
            people.AddChild(GameUi.Text(reason+"   ·   "+(d.Facts?.Rate??0)+L(" ‰ за 1000 тиков"," ‰ per 1000 ticks")));
            if(d.Facts?.Factors is {Length:6} factors)
                people.AddChild(GameUi.Hint(L("Занятость, покупки, еда, прочие товары, бюджет, дороги и службы",
                    "Employment, spending, food, goods, budget, roads and services")+"   ·   "+string.Join(" / ",factors)));
        }
        string[] labels=[L("Удалённая работа","Remote work"),L("Администрация","Town hall"),
            L("Коммунальные службы","Utilities"),L("Образование и медицина","Education and healthcare")];
        for(int i=0;i<4;i++)people.AddChild(GameUi.Text(labels[i]+"   "+d.Jobs[i]+"   ·   "+Money(d.Salary[i])));
        var basket=Section(L("Доходы с начала игры","Income since start")+"   ·   "+Money(city.Income));
        basket.AddChild(GameUi.Text(L("На покупки ","Allocated ")+Money(city.Funded)+L("   ·   потрачено ","   ·   spent ")+Money(city.Paid)));
        string[] items=d.Living==null?[Item("bread"),L("Молочные продукты","Dairy"),Item("pastry"),Item("furniture"),Item("electronics")]:
            [Item("bread"),L("Молочные продукты","Dairy"),Item("pastry"),L("Бытовые","Household"),
             L("Здоровье","Health"),L("Ремонт","Repair"),L("Прочее","Other")];
        if(d.Living is {} a)basket.AddChild(GameUi.Text(L("Резерв ","Reserve ")+Money(a.Reserve)+
            L("   ·   накопления ","   ·   savings ")+Money(a.Savings)));
        for(int i=0;i<items.Length;i++)basket.AddChild(GameUi.Hint(items[i]+
            "   "+Money(d.Spend[i])+L("   ·   остаток ","   ·   budget left ")+Money(d.Wallet[i])+
            L("   ·   требуется ","   ·   needed ")+d.Demand[i]));
        basket.AddChild(GameUi.Hint(L("Жители покупают с полок лавочек. Для продажи привезите товар и установите цену.",
            "Residents buy from shop shelves. Deliver the goods and set a price.")));
    }

    private void TransferRow(PlayerView v,InventoryView store,string item)
    {
        var controls=TabletDesign.Flow();
        _body.AddChild(controls);
        long bag=v.Participant.InventoryId.Value;
        controls.AddChild(GameUi.Button("Load"+item,L("Внести · ","Deposit · ")+Item(item),
            ()=>Send(PlayerDesk.Transfer(bag,store.Id.Value,item,Quantity))));
        if(Stock(store,item)>0)controls.AddChild(GameUi.Button("Take"+item,L("Забрать · ","Collect · ")+Item(item),
            ()=>Send(PlayerDesk.Transfer(store.Id.Value,bag,item,Quantity))));
    }

    private void Maintenance(PlayerView view,RetailView market)
    {
        var policy=_scenario.Economy!.Industry!;
        foreach(var asset in market.Service.Where(a=>a.Kind!="shop"))
        {
            var building=view.Buildings.FirstOrDefault(b=>b.Id.Value==asset.Id&&asset.Kind=="plant");
            string title=building!=null?PlayerText.Enterprise(_language,building.TypeId,building.Level):
                asset.Kind=="machine"?L("Добывающая техника","Extractor"):L("Автомобиль","Vehicle");
            var card=Section(title+"   ·   № "+asset.Id);
            card.AddChild(GameUi.Text(L("Состояние ","Condition ")+$"{asset.Condition/100m:0.#}%"+
                L("   ·   эффективность ","   ·   efficiency ")+asset.Efficiency+"%"));
            var bay=view.Inventories.FirstOrDefault(i=>i.Id.Value==asset.Inventory);
            if(building!=null)
            {
                var line=view.Enterprises.Single(e=>e.Id.Value==asset.Id);
                var input=view.Inventories.Single(i=>i.Id==line.InputId);
                var recipe=_scenario.Recipes.Single(r=>r.Id==line.RecipeId);
                if (_scenario.Economy?.Workshops is {IndustrialPace:>0} schedule)
                    recipe=recipe with {FullStaffTicks=schedule.BatchTicks(recipe,building.Level)};
                var usage=view.Performance.FirstOrDefault(x=>x.Enterprise==asset.Id);
                long Price(string key)=>_scenario.Items.Single(i=>i.Id==key).BasePriceMinor;
                var wage=view.Employment.First(g=>g.Id.Value==asset.Id).WageMinor;
                var pay=WorkshopRules.Payroll(_scenario.Economy!.Workshops,wage,recipe.FullStaffTicks*recipe.RequiredStaff);
                long cost=pay+recipe.EnergyPerBatchMinor+recipe.Ingredients.Sum(m=>Price(m.ItemId)*m.Quantity);
                var supplies=string.Join(" + ",recipe.Ingredients.Select(i=>Item(i.ItemId)+" "+Stock(input,i.ItemId)+"/"+i.Quantity));
                card.AddChild(GameUi.Text(supplies+"   →   "+Item(recipe.OutputItem)+" ×"+recipe.OutputQuantity));
                card.AddChild(GameUi.Hint(recipe.FullStaffTicks+L(" тиков   ·   штат "," ticks   ·   staff ")+line.Staff+"/"+recipe.RequiredStaff+
                    L("   ·   сырьё, оплата и энергия ≈ ","   ·   inputs, wages and energy ≈ ")+Money(cost)));
                string state=line.ReasonCode switch {"NoInputs"=>L("Нет сырья","No inputs"),"NoBoxes"=>L("Нужны коробки","Needs boxes"),
                    "NoStaff"=>L("Нет персонала","No staff"),"NoOutputSpace"=>L("Заполнен выпуск","Output full"),
                    "NoMoney"=>L("Нет средств","Insufficient cash"),"Working"=>L("В работе","Working"),_=>line.Enabled?line.ReasonCode:L("Пауза","Paused")};
                card.AddChild(GameUi.Hint(state+(usage?.LineTicks>0?L("   ·   загрузка ","   ·   utilization ")+usage.WorkPoints/usage.LineTicks+"%":"")));
                var next=_scenario.BuildingTypes!.Single(b=>b.Id==building.TypeId).Levels.FirstOrDefault(l=>l.Level==building.Level+1);
                if(next!=null)card.AddChild(GameUi.Hint(L("Улучшение · ","Upgrade · ")+Money(next.PriceMinor)+" + "+
                    string.Join(", ",next.Materials.Select(m=>Item(m.ItemId)+" ×"+m.Quantity))));
            }
            else card.AddChild(GameUi.Hint(L("Для ремонта подведите технику к своему складу или предприятию с маслом и запчастями.",
                "Bring the vehicle to an owned warehouse or plant stocked with lubricant and spares.")));
            var parts=asset.Parts.ToList();
            if(bay!=null&&building!.Level>1&&policy.Packaging)parts.Add(new("box",Stock(bay,"box"),0,0,-1));
            foreach(var part in parts)
            {
                string key=part.Item;
                string unit=asset.Kind=="vehicle"?L(" клеток"," cells"):L(" тиков"," ticks");
                card.AddChild(GameUi.Text(Item(key)+"   ×"+part.Stock+(part.Ticks>=0?"   ·   ≈ "+part.Ticks+unit:"")+
                    (part.Due>0?L("   ·   нужно ","   ·   due ")+part.Due:"")));
                var controls=TabletDesign.Flow();card.AddChild(controls);
                controls.AddChild(GameUi.Button("Find"+key,L("Купить недостающее","Find supplies"),()=>
                    {_shop=0;_seller.Select(0);_category.Select(0);_search.Text=Item(key);Navigate?.Invoke(1);}));
                controls.AddChild(GameUi.Button("Need"+key,L("Настроить пополнение","Restock settings"),()=>
                    {_item=key;Navigate?.Invoke(9);}));
                if(bay!=null&&view.Participant.Position==bay.Position)TransferRow(view,bay,key);
            }
            card.AddChild(GameUi.Hint(asset.Warning>0?L("Не хватает материалов. Без пополнения эффективность постепенно упадёт до 65%.",
                "Supplies overdue. Efficiency will gradually fall to 65%."):L("Запас рассчитан при средней загрузке. Заказ нужно забрать и доставить.",
                "Estimated at medium load. Collect and deliver paid orders.")));
        }
        if(!market.Service.Any(a=>a.Kind!="shop"))_body.AddChild(GameUi.Hint(L("Здесь появятся ваши заводы и техника.",
            "Your plants and vehicles will appear here.")));
    }
}
