using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Own development projection; every mutation uses the ordinary command path.</summary>
public partial class DevelopmentPanel : VBoxContainer
{
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly long _building;
    private readonly Action<GameAction> _submit;
    private readonly Func<GameAction,ActionAccess> _access;
    private readonly Label _status=new(){Name="DevelopmentStatus",AutowrapMode=TextServer.AutowrapMode.WordSmart};
    private readonly Label? _technical;
    private readonly VBoxContainer _actions=new();
    private readonly Dictionary<string,(Button Button,GameAction Action)> _buttons=[];
    private readonly HashSet<string> _shown=[];
    private UiDisclosure? _more;
    private bool _pending,_plain;
    public void UsePlain(bool plain)=>_plain=plain;
    public DevelopmentPanel(ScenarioDefinition scenario,string language,long building,Action<GameAction> submit,Func<GameAction,ActionAccess> access)
    {
        Name=building==0?"IndustryQuests":"EnterpriseDevelopment";_scenario=scenario;_language=language;_building=building;_submit=submit;_access=access;
        AddChild(TabletDesign.Heading(L(building==0?"Задания":"Развитие предприятия",building==0?"Quests":"Enterprise development")));
        AddChild(_status);
        if(building==0)
        {
            _technical=new(){Name="DevelopmentTechnical",AutowrapMode=TextServer.AutowrapMode.WordSmart};
            _more=new(L("Подробные показатели","Detailed figures"),_technical);
            AddChild(_more);
        }
        AddChild(_actions);
    }
    private string L(string ru,string en)=>_language=="ru"?ru:en;
    private void Button(string key,string text,GameAction action,bool enabled=true)
    {
        _shown.Add(key);
        if(!_buttons.TryGetValue(key,out var row))
        {
            var button=new Button{Name="Development_"+key.Replace(':','_'),FocusMode=FocusModeEnum.None,AutowrapMode=TextServer.AutowrapMode.WordSmart,SizeFlagsHorizontal=SizeFlags.ExpandFill};
            button.Pressed+=()=>{var live=_buttons[key];if(!live.Button.Disabled)_submit(live.Action);};_actions.AddChild(button);row=(button,action);
        }
        var access=_access(action);row.Button.Text=text;row.Button.Disabled=_pending||!enabled||!access.Allowed;row.Button.TooltipText=access.Allowed?"":TabletText.Reason(_language,access.ReasonCode);_buttons[key]=(row.Button,action);
    }
    public void ShowData(PlayerView view,bool pending)
    {
        var d=view.Development;Visible=d is not null;if(d is null)return;_pending=pending;_shown.Clear();
        if(_building==0)
        {
            int active=d.Quests.Count(q=>q.Status=="Active");
            var current=d.Quests.Where(q=>q.Status=="Active").ToArray();
            string technical=string.Join("\n",d.Experience.Select(e=>PlayerText.Enterprise(_language,e.Industry)+$": {e.Total} XP · "+L("технология ","technology ")+e.TechnologyLevel+L(" · выпуск/задания "," · production/quests ")+$"{e.ProductionXp}/{e.QuestXp}"))+"\n\n"+
                L("Задания по подписанным договорам с реальным спросом. Покупные товары подходят. Награда — после фактической поставки; исходный договор остаётся обязательным.","Quests follow signed contracts with real demand. Purchased goods qualify. Rewards require actual delivery; the source contract remains binding.")+"\n"+
                L("Занято заданий: ","Active quests: ")+$"{active}/{d.Rules.QuestSlots}"+L(" · обновление через "," · review in ")+(d.NextReviewTick-view.Tick)+L(" активных тиков."," active ticks.")+"\n"+
                string.Join("\n",current.Concat(d.Quests.Where(q=>q.Status!="Active").TakeLast(10)).Select(q=>$"#{q.Id} · {PlayerText.Item(_language,q.ItemId)} {q.Delivered}/{q.Quantity} · {q.Reward} XP · "+State(q.Status)+L(" · срок "," · deadline ")+q.DeadlineTick));
            if(_plain)
            {
                _status.Text=current.Length>0
                    ?string.Join("\n",current.Select(q=>PlayerText.ActionPhrase(_language,"deliver",q.ItemId,0)+" — "+q.Delivered+"/"+q.Quantity+L(" · награда "," · reward ")+q.Reward+L(" опыта"," XP")))
                    :d.Choices.Length>0?L("Выберите, что доставить.","Choose what to deliver.")
                    :L("Пока нет заданий. Они появляются после заключения договора со столицей.","Quests appear after you sign a contract with the capital.");
                _technical!.Text=technical;_more!.Visible=true;
            }
            else{_status.Text=technical;if(_more is not null)_more.Visible=false;}
            foreach(var q in current)Button("abandon:"+q.Id,_plain?L("Отказаться от задания: ","Abandon quest: ")+PlayerText.Item(_language,q.ItemId):L("Отказаться от задания #","Abandon quest #")+q.Id+L(" (договор сохраняется)"," (contract remains)"),new(ActionKind.AbandonIndustryQuest,OfferId:q.Id));
            foreach(var c in d.Choices)Button($"quest:{c.ContractId}:{c.Industry}:{c.Batches}",_plain
                ?L("Принять: ","Accept: ")+PlayerText.Item(_language,c.ItemId)+" ×"+c.Quantity+L(" · награда "," · reward ")+c.Reward+L(" опыта"," XP")
                :PlayerText.Enterprise(_language,c.Industry)+$" · #{c.ContractId} · {PlayerText.Item(_language,c.ItemId)} ×{c.Quantity} → {c.Reward} XP"+L(" · срок "," · deadline ")+c.DeadlineTick,
                new(ActionKind.AcceptIndustryQuest,ContractId:c.ContractId,BuildingTypeId:c.Industry,Quantity:c.Batches,OfferWindow:c.ReviewWindow),active<d.Rules.QuestSlots);
        }
        else
        {
            var b=view.Buildings.SingleOrDefault(b=>b.Id.Value==_building);Visible=b?.Kind==BuildingKind.Production;if(!Visible)return;
            var type=_scenario.BuildingTypes!.Single(t=>t.Id==b!.TypeId);var xp=d.Experience.Single(e=>e.Industry==b!.TypeId);var level=type.Levels.Single(l=>l.Level==b!.Level);var next=type.Levels.SingleOrDefault(l=>l.Level==b!.Level+1);
            var project=d.Projects.SingleOrDefault(p=>p.BuildingId==_building);var e=view.Enterprises.Single(x=>x.Id.Value==_building);bool preparing=d.Preparing.Contains(_building);
            string Layout(int cells, int slots, long input, long output) =>
                L(" · клеток "," · cells ") + cells + L(" · мест для цехов "," · workshop slots ") + slots +
                L(" · вход/выход "," · input/output ") + input + "/" + output;
            _status.Text=$"{xp.Total} XP · "+L("общая технология владельца ","owner's shared technology ")+xp.TechnologyLevel+"\n"+
                L("Текущий уровень ","Current level ")+b!.Level+Layout(b.Footprint.Length,level.WorkshopSlots,level.InputCapacity,level.OutputCapacity)+"\n"+
                (next is null?L("Максимальный корпус.","Maximum building size."):
                    L("Следующий уровень ","Next level ")+$"{next.Level} · {d.Rules.ExpansionThreshold(type.Id,next.Level)} XP"+
                    Layout(next.Footprint.Length,next.WorkshopSlots,next.InputCapacity,next.OutputCapacity)+"\n"+
                    PlayerText.Money(next.PriceMinor, _language)+" + "+string.Join(", ",next.Materials.Select(m=>PlayerText.Item(_language,m.ItemId)+" ×"+m.Quantity))+L(" · активных тиков "," · active ticks ")+next.ConstructionTicks+L(". Земля оплачивается отдельно. Материалы — со входа; новые места оснащаются отдельно.",". Land is paid separately. Materials come from input; new places need separate outfitting."))+"\n"+
                (project is null?preparing?L("Подготовка: завершаются начатые партии; новые не запускаются.","Preparing: current batches finish; new batches do not start."):"":L("Стройка: осталось ","Construction: remaining ")+(project.CompletesTick-view.Tick)+L(" активных тиков. Отмена — в разделе сноса с расчётом возврата."," active ticks. Cancel through the demolition preview and recovery calculation."));
            if (view.Economy?.Workshops is {IndustrialPace:>0} schedule)
            {
                _status.Text+="\n"+L("Опыт дают практика и продажи своей продукции.","Practice and selling your own output earn XP.");
                if (next!=null)
                {
                    var r=_scenario.Recipes.Single(x=>x.Id==e.RecipeId);
                    var products=next.UnlockedRecipes.Except(level.UnlockedRecipes).Select(id=>
                        PlayerText.Item(_language,_scenario.Recipes.Single(x=>x.Id==id).OutputItem)).Distinct();
                    _status.Text+="\n"+PlayerText.Item(_language,r.OutputItem)+L(" · полная бригада, тиков "," · ticks with full crew ")+
                        schedule.BatchTicks(r,b.Level)+" → "+schedule.BatchTicks(r,next.Level)+L(" · осталось XP "," · XP needed ")+
                        Math.Max(0,d.Rules.ExpansionThreshold(type.Id,next.Level)-xp.Total);
                    if(products.Any())_status.Text+="\n"+L("Новые рецепты при нужном оснащении · ","New recipes with required equipment · ")+string.Join(", ",products);
                }
            }
            if(next is not null&&project is null)
            {
                Button("prepare",preparing?L("Отменить подготовку (цеха останутся выключены)","Cancel preparation (workshops stay off)"):L("Подготовить к расширению","Prepare expansion"),new(preparing?ActionKind.CancelExpansionPreparation:ActionKind.PrepareEnterpriseExpansion,Building:b.Id));
                var offsets=MapLots.Offsets(type,next.Level);
                var owned=_scenario.Layout?.IndustrialLots.FirstOrDefault(l=>l.Cells.Contains(b.Position));
                var frame=owned is null||!IndustrialParcelRules.Applies(view.Economy)?null:IndustrialParcels.TryFrame(owned);
                var cells=frame is {} oriented && oriented.Anchor==b.Position
                    ?IndustrialParcels.MapFootprint(oriented,offsets)
                    :offsets.Select(c=>new Cell(b.Position.X+c.X,b.Position.Z+c.Z)).ToArray();
                if(owned is not null && !cells.All(owned.Cells.Contains))
                    _status.Text+="\n"+MapLots.TooSmall(_language,PlayerText.Building(_language,type.Id),offsets.Length,owned.Cells.Length);
                else
                {
                    var plots=cells.Select(c=>view.Plots.FirstOrDefault(p=>p.Position==c)).ToArray();
                    if(plots.Any(p=>p is null))
                        _status.Text+="\n"+MapLots.TooSmall(_language,PlayerText.Building(_language,type.Id),offsets.Length,owned?.Cells.Length??0);
                    else
                    {
                        foreach(var plot in plots.Where(p=>p!.OwnerId is null))Button("land:"+plot!.Id.Value,L("Купить землю ","Buy land ")+$"({plot.Position.X},{plot.Position.Z}) · "+PlayerText.Money(plot.PriceMinor, _language),new(ActionKind.BuyExpansionLand,Building:b.Id,Plot:plot.Id),view.AvailableCashMinor>=plot.PriceMinor);
                        var input=view.Inventories.Single(i=>i.Id==b.InputId);
                        var missing=new List<string>();
                        long threshold=d.Rules.ExpansionThreshold(type.Id,next.Level);
                        if(!d.Rules.CanConstructLevel(type.Id,next.Level,xp.Total))missing.Add((threshold-xp.Total)+" XP");
                        int land=plots.Count(p=>p!.OwnerId!=view.Participant.Id);
                        if(land>0)missing.Add(L("клеток земли ","land cells ")+land);
                        if(view.AvailableCashMinor<next.PriceMinor)missing.Add(PlayerText.Money(next.PriceMinor-view.AvailableCashMinor,_language));
                        foreach(var material in next.Materials)
                        {
                            long need=material.Quantity-input.Stock.Where(s=>s.ItemId==material.ItemId).Sum(s=>s.Quantity-s.Reserved);
                            if(need>0)missing.Add(PlayerText.Item(_language,material.ItemId)+" ×"+need);
                        }
                        if(missing.Count>0)_status.Text+="\n"+L("Не хватает для расширения · ","Still required · ")+string.Join(", ",missing);
                        bool idle=e.Workshops.All(w=>!w.Enabled&&w.BatchId==0)&&e.Installations.Length==0;
                        if(e.Workshops.Any(w=>w.Enabled||w.BatchId!=0)&&!preparing)
                            _status.Text+="\n"+L("Подготовка остановит цеха после текущих партий.","Preparation stops workshops after their current batches.");
                        if(e.Installations.Length>0)_status.Text+="\n"+L("Дождитесь окончания монтажа.","Wait for installations to finish.");
                        bool ready=missing.Count==0&&idle;
                        Button("expand",L("Оплатить расширение до ","Pay for expansion to ")+next.Level,new(ActionKind.UpgradeBuilding,Building:b.Id,Quantity:next.Level),ready);
                    }
                }
            }
        }
        foreach(string key in _buttons.Keys.Where(k=>!_shown.Contains(k)).ToArray()){var button=_buttons[key].Button;_actions.RemoveChild(button);button.QueueFree();_buttons.Remove(key);}
    }
    private string State(string status)=>status switch{"Active"=>L("В работе","Active"),"Completed"=>L("Выполнено","Completed"),"Expired"=>L("Истекло","Expired"),"Abandoned"=>L("Отменено","Abandoned"),_=>status};
}
