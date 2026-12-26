using Godot;
using Simulation.Core;
using Simulation.Hosting;

/// <summary>Own objects only. Commands and access come from Core, not a client economy.</summary>
public partial class HouseholdObjectCard : VBoxContainer
{
    public event System.Action<bool>? ArtworkHeaderChanged;
    public event System.Action? HelpRequested;
    public event System.Action? MapRequested;
    public event System.Action? FleetRequested;
    public event System.Action<long>? EquipmentFocusRequested;
    public event System.Action? CloseRequested;
    private readonly ScenarioDefinition _scenario;
    private readonly string _language;
    private readonly string _kind;
    private readonly long _id;
    private readonly System.Action<GameAction> _submit;
    private readonly System.Func<GameAction, ActionAccess> _access;
    private readonly WorkshopPanel? _workshopPanel;
    private readonly DevelopmentPanel? _developmentPanel;
    private readonly StoragePanel? _storagePanel;private readonly DemolitionPanel? _demolitionPanel;
    private readonly Label _heading = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _stock = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _workers = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly Label _delivery = new() { AutowrapMode = TextServer.AutowrapMode.WordSmart };
    private readonly ProgressBar _progress = new() { CustomMinimumSize = new(0, 18), ShowPercentage = true };
    private readonly SpinBox _quantity = new() { Name="HouseholdTransferQuantity", MinValue = 1, MaxValue = 1000000, Value = 1, Step = 1, CustomMinimumSize = new(125, 0) };
    private readonly VBoxContainer _actions = new();
    private readonly Dictionary<string, (Button Button, GameAction Action)> _buttons = [];
    private readonly RouteEditor _routes;
    private readonly VBoxContainer _details=new();
    private ProductionTabletPresenter? _productionTablet;
    private readonly VBoxContainer _recipeCards=new(){Visible=false};
    private readonly List<(Button Button,string Recipe,int Level)> _recipeButtons=[];
    private string _recipeCardType="";
    private Button? _detailsToggle;
    private bool _expanded;
    private PlayerView? _lastView;
    private bool _pending;
    private bool _paused;
    private string? _activeTransferKey;
    private readonly Dictionary<string, Container> _actionGroups = [];
    private readonly TabletColumns _quickTransfers=new(){Name="EnterpriseQuickTransfers",Breakpoint=760,Visible=false};
    private readonly QuickStockTransfer _quickPut,_quickTake;
    private readonly WoodworkingTabletPresenter? _woodworking;
    private readonly ExtractionTabletPresenter? _extraction;
    private readonly bool _storeObject;

    public HouseholdObjectCard(ScenarioDefinition scenario, string language, string kind, long id,
        System.Action<GameAction> submit, System.Func<GameAction, ActionAccess> access,System.Func<long,bool,DemolitionQuote?>? demolitionQuote=null,bool woodworkingPrototype=false,string productionType="woodworking")
    {
        _quickPut=new(scenario,language,"EnterprisePut",PlayerText.Local(language,"Положить всё","Store all"),submit,access);
        _quickTake=new(scenario,language,"EnterpriseTake",PlayerText.Local(language,"Забрать всё","Take all"),submit,access);
        _quickTransfers.AddChild(_quickPut);_quickTransfers.AddChild(_quickTake);AddChild(_quickTransfers);
        _scenario = scenario; _language = language; _kind = kind; _id = id; _submit = submit; _access = access;_storeObject=kind=="building"&&(productionType is "warehouse" or "shop");
        if(scenario.Economy?.Storage is not null&&kind=="building"){_storagePanel=new(scenario,language,kind,id,submit,access,!_storeObject,_storeObject?demolitionQuote:null);AddChild(_storagePanel);}
        if(demolitionQuote is not null&&kind=="building"&&!_storeObject){_demolitionPanel=new(language,submit,demolitionQuote,access);AddChild(_demolitionPanel);}
        if(scenario.Economy?.Workshops is not null&&kind=="building"){_workshopPanel=new(scenario,language,id,submit,access);AddChild(_workshopPanel);}
        if(scenario.Economy?.Development is not null&&kind=="building"){_developmentPanel=new(scenario,language,id,submit,access);AddChild(_developmentPanel);}
        AddChild(_details);AddChild(_recipeCards);_details.AddChild(_heading);_details.AddChild(_progress);_details.AddChild(_stock);_details.AddChild(_workers);_details.AddChild(_delivery);
        var amount = new TabletColumns{Breakpoint=650}; _details.AddChild(amount);
        amount.AddChild(new Label { Text = L("Количество для переноса", "Transfer quantity") }); amount.AddChild(_quantity);
        _details.AddChild(_actions);
        var routeToggle=new Button{Name="HouseholdRoutes",Text=L("Маршруты ▸","Routes ▸"),FocusMode=FocusModeEnum.None};_details.AddChild(routeToggle);
        _routes=new(scenario,language,kind,id,submit){Visible=false};_routes.FleetRequested+=()=>FleetRequested?.Invoke();_details.AddChild(_routes);routeToggle.Pressed+=()=>_routes.Visible=!_routes.Visible;
        TabletDesign.CompactInputs(this);Resized+=LayoutCard;
        _quantity.ValueChanged += _ => { if (_lastView is not null) ShowData(_lastView,_pending,_paused); };
        if(_storeObject){_details.Visible=false;if(_workshopPanel is not null)_workshopPanel.Visible=false;if(_developmentPanel is not null)_developmentPanel.Visible=false;}
        if(woodworkingPrototype)
        {
            SizeFlagsVertical=SizeFlags.ExpandFill;_woodworking=new(scenario,language,id,submit,access,_quickPut,_quickTake,productionType);_woodworking.MapRequested+=()=>MapRequested?.Invoke();
            _woodworking.RouteRequested+=_routes.SuggestInbound;
            void Move(Control? control,string page){if(control is null)return;RemoveChild(control);_woodworking.Page(page).AddChild(control);}
            Move(_workshopPanel,"workers");Move(_developmentPanel,"development");RemoveChild(_details);_details.RemoveChild(_routes);routeToggle.Visible=false;_routes.Visible=true;_woodworking.Page("delivery").AddChild(_routes);_woodworking.Page("delivery").AddChild(new UiDisclosure(L("Запасы и расширенные настройки","Stocks & advanced settings"),_details));Move(_storagePanel,"delivery");
            if(_demolitionPanel is not null){RemoveChild(_demolitionPanel);_woodworking.Management.AddChild(_demolitionPanel);}
            _recipeCards.Visible=false;AddChild(_woodworking);
        }
        else if(kind=="equipment"&&scenario.Economy?.Fleet?.EquipmentDealerVersion is 1 or 2)
        {
            SizeFlagsVertical=SizeFlags.ExpandFill;RemoveChild(_details);_heading.Visible=_stock.Visible=_workers.Visible=_delivery.Visible=_progress.Visible=false;
            _extraction=new(scenario,language,id,submit,access,_details){SizeFlagsVertical=SizeFlags.ExpandFill};_extraction.MapRequested+=()=>MapRequested?.Invoke();
            _extraction.FocusRequested+=target=>EquipmentFocusRequested?.Invoke(target);AddChild(_extraction);
        }
    }

    public void ShowData(PlayerView view, bool pending, bool paused)
    {
        if(_storagePanel is not null){_storagePanel.Visible=view.Buildings.Any(b=>b.Id.Value==_id);if(_storagePanel.Visible)_storagePanel.ShowData(view,pending);}
        if(_storeObject)return;
        var buildingWork=view.Storage?.Construction.FirstOrDefault(c=>c.BuildingId==_id);_demolitionPanel?.ShowData(view,pending,buildingWork?.Id??_id,buildingWork is not null);
        _workshopPanel?.ShowData(view,pending);_developmentPanel?.ShowData(view,pending);
        _lastView = view; _pending = pending; _paused = paused;_routes.ShowData(view,pending);
        var actions = new List<(string Key, string Text, GameAction Action, bool Enabled)>();
        long quantity = (long)_quantity.Value;
        void Add(string key, string text, GameAction action, bool enabled = true) => actions.Add((key, text, action, enabled));
        var pack = view.Inventories.Single(i => i.Id == view.Participant.InventoryId);
        EnterpriseView? enterprise = null; EquipmentView? machine = null; BuildingView? building = null;
        InventoryView[] stocks;
        if (_kind == "equipment")
        {
            machine = view.Equipment!.Single(e => e.Id.Value == _id);
            var type = _scenario.EquipmentTypes!.Single(t => t.Id == machine.TypeId);
            var level = type.Levels.Single(l => l.Level == machine.Level).ForResource(machine.ResourceItem ?? type.ItemId);
            stocks = [view.Inventories.Single(i => i.Id == machine.StorageId)];
            bool classes=_scenario.Economy?.Fleet?.EquipmentDealerVersion==2;
            string resources=string.Join(", ",type.CompatibleItems().Select(item=>PlayerText.Item(_language,item)));
            string current=machine.ResourceItem??type.ItemId;
            _heading.Text = (classes?ClassTitle(type):L("Добывающая техника", "Extraction equipment") + " #" + _id) + L(" — уровень ", " — level ") + machine.Level + "\n" +
                (classes?L("Подходит для ","Works with ")+resources+"\n"+L("Сейчас: ","Current: ")+PlayerText.Item(_language,current):PlayerText.Item(_language, type.ItemId)) + $" ×{level.CycleQuantity} / {level.CycleTicks}" + L(" рабочих тиков · ", " working ticks · ") + TabletText.Reason(_language, machine.ReasonCode);
            _progress.MaxValue = Math.Max(1, machine.WorkRequired); _progress.Value = machine.WorkDone;
            if(!classes)foreach (var mode in Enum.GetValues<EquipmentMode>())
                Add("mode:" + mode, mode switch { EquipmentMode.Off => L("Остановить", "Stop"), EquipmentMode.Personal => L("Личный режим", "Personal mode"), _ => L("Автоматическая добыча", "Automatic extraction") },
                    new(ActionKind.SetEquipmentMode, Equipment: machine.Id, Mode: mode), mode != machine.Mode);
            if(machine.Deployed is null)Add("harvest", L("Добыть лично ×", "Harvest personally ×") + quantity, new(ActionKind.Harvest, ItemId: type.ItemId, Quantity: quantity, Equipment: machine.Id), machine.Mode == EquipmentMode.Personal);
            if(machine.Deployed is not null)
            {
                _heading.Text+="\n"+(machine.Deployed==true?L("Рабочий участок","Work site"):L("Готова к перевозке","Packed for transport"))+$" · ({machine.Position.X},{machine.Position.Z})";
                var owned=view.Fleet?.Vehicles.SingleOrDefault(v=>v.Vehicle.Id==machine.Id.Value);
                if(classes&&machine.Deployed!=true&&owned?.Vehicle.Driver==0)Add("board",L("Сесть","Sit"),new(ActionKind.BoardVehicle,VehicleId:machine.Id.Value));
                var siteItem=_scenario.ResourceNodes.Where(n=>n.Position==machine.Position&&type.Accepts(n.ItemId)).Select(n=>n.ItemId).Distinct().ToArray();
                if(machine.Deployed!=true)Add("place",L("Разместить","Place"),new(ActionKind.PlaceEquipment,Equipment:machine.Id,ItemId:siteItem.Length==1?siteItem[0]:machine.ResourceItem??""),siteItem.Length>0);
                if(machine.Deployed==true)foreach(var item in siteItem.DefaultIfEmpty(current))
                    Add("start:"+item,siteItem.Length>1?L("Начать: ","Start: ")+PlayerText.Item(_language,item):L("Начать добычу","Start harvest"),new(ActionKind.StartHarvesting,Equipment:machine.Id,ItemId:item,Quantity:level.ForResource(item).CycleQuantity),machine.Mode!=EquipmentMode.Automatic&&machine.PersonalJobId==0&&machine.CycleId==0);
                if(classes&&machine.Deployed==true)
                {
                    bool idle=machine.PersonalJobId==0&&machine.CycleId==0&&machine.Motion is null;
                    Add("mode:Personal",L("Личный","Personal"),new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Personal),idle&&machine.Mode!=EquipmentMode.Personal);
                    Add("mode:Automatic",L("Авто","Automatic"),new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Automatic),idle&&machine.Mode!=EquipmentMode.Automatic);
                }
                if(classes&&(machine.Mode!=EquipmentMode.Off||machine.PersonalJobId!=0||machine.CycleId!=0))Add("stop",L("Остановить","Stop"),new(ActionKind.SetEquipmentMode,Equipment:machine.Id,Mode:EquipmentMode.Off));
                if(machine.Deployed==true)Add("pack",L("Забрать технику","Pick up equipment"),new(ActionKind.PackEquipment,Equipment:machine.Id),machine.Mode==EquipmentMode.Off&&machine.PersonalJobId==0&&machine.CycleId==0);
            }
            if ((classes||machine.Deployed is null) && type.Levels.FirstOrDefault(l => l.Level == machine.Level + 1) is { } next)
                Add("upgrade", L("Улучшить", "Upgrade"), new(ActionKind.UpgradeEquipment, Equipment: machine.Id), machine.Mode == EquipmentMode.Off && machine.CycleId == 0 && machine.PersonalJobId == 0 && machine.Motion is null);
        }
        else
        {
            building = view.Buildings.SingleOrDefault(b => b.Id.Value == _id);
            enterprise = view.Enterprises.SingleOrDefault(e => e.Id.Value == _id);
            stocks = building is null ? view.Inventories.Where(i => i.Id == enterprise!.InputId || i.Id == enterprise.OutputId).ToArray()
                : view.Inventories.Where(i => i.Id == building.InputId || i.Id == building.OutputId).ToArray();
            _heading.Text = (building is null ? L("Производство", "Production") : PlayerText.Building(_language, building.TypeId)) + " #" + _id + L(" · уровень ", " · level ") + (building?.Level ?? enterprise!.Level);
            _progress.Visible = enterprise is not null;
            if (enterprise is not null)
            {
                var recipe = _scenario.Recipes.Single(r => r.Id == enterprise.RecipeId);
                _heading.Text += "\n" + string.Join(" + ",recipe.Ingredients.Select(i=>PlayerText.Item(_language,i.ItemId)+" ×"+i.Quantity))+" → "+PlayerText.Item(_language,recipe.OutputItem)+" ×"+recipe.OutputQuantity +
                    L(" · энергия/партия ", " · energy/batch ") + PlayerText.Money(_scenario.Economy?.Workshops is { CyclePercent:null } rules ? rules.ServiceMinorPerFullTick*recipe.FullStaffTicks : recipe.EnergyPerBatchMinor, _language) + "\n" + TabletText.Reason(_language, enterprise.ReasonCode);
                var progress = TabletProgress.Production(enterprise); _progress.MaxValue = progress.Total; _progress.Value = progress.Done;
                if(enterprise.Workshops.IsDefault)Add("work", enterprise.Enabled ? L("Остановить производство", "Stop production") : L("Включить производство", "Start production"), PlayerDesk.Work(_id, !enterprise.Enabled));
                if (building is not null && enterprise.Workshops.IsDefault)
                    foreach (var recipeId in _scenario.BuildingTypes!.Single(t => t.Id == building.TypeId).Levels.Where(l => l.Level <= building.Level)
                        .SelectMany(l=>l.UnlockedRecipes).Distinct(StringComparer.Ordinal).Where(id=>id!=enterprise.RecipeId))
                        Add("recipe:" + recipeId, L("Рецепт: ", "Recipe: ") + Recipe(recipeId), new(ActionKind.SetRecipe, Enterprise: new(building.Id.Value), RecipeId: recipeId), !enterprise.Enabled && enterprise.BatchId == 0);
            }
            if (_scenario.Economy?.Workshops is null && building is not null && _scenario.BuildingTypes!.Single(t => t.Id == building.TypeId).Levels.FirstOrDefault(l => l.Level == building.Level + 1) is { } upgrade)
                Add("upgrade", L("Улучшить здание — ", "Upgrade building — ") + PlayerText.Money(upgrade.PriceMinor, _language) + " + " + string.Join(", ", upgrade.Materials.Select(m => PlayerText.Item(_language, m.ItemId) + " ×" + m.Quantity)),
                    new(ActionKind.UpgradeBuilding, Building: building.Id,Quantity:building.Level+1), enterprise is null || !enterprise.Enabled && enterprise.BatchId == 0);
        }
        _quickTransfers.Visible=_woodworking is null&&enterprise is not null&&building?.Kind==BuildingKind.Production;
        if(_quickTransfers.Visible)
        {
            var input=view.Inventories.Single(i=>i.Id==enterprise!.InputId);var output=view.Inventories.Single(i=>i.Id==enterprise!.OutputId);
            var recipes=enterprise!.Workshops.IsDefault?new[]{enterprise.RecipeId}:enterprise.Workshops.Select(w=>w.RecipeId).ToArray();
            _quickPut.ShowData(view,pack.Id,input.Id,recipes.SelectMany(id=>_scenario.Recipes.Single(r=>r.Id==id).Ingredients.Select(i=>i.ItemId)).Concat(pack.Stock.Select(i=>i.ItemId)).Concat(input.Stock.Select(i=>i.ItemId)),pending,"input");
            _quickTake.ShowData(view,output.Id,pack.Id,recipes.Select(id=>_scenario.Recipes.Single(r=>r.Id==id).OutputItem).Concat(output.Stock.Select(i=>i.ItemId)),pending,"output");
        }
        _stock.Text = string.Join("\n", stocks.Select(i => Stock(view, i))) + "\n" + L("Рюкзак: ", "Backpack: ") + string.Join(", ", pack.Stock.Select(s => PlayerText.Item(_language, s.ItemId) + $" ×{s.Quantity - s.Reserved}"));
        foreach (var inventory in stocks)
            foreach (var item in _scenario.Items)
            {
                string name = PlayerText.Item(_language, item.Id), destination = InventoryName(view, inventory.Id);
                void TransferChoice(string direction,InventoryView from,InventoryView to,long wanted,string suffix)
                {
                    long possible=ManualTransferChoice.MaximumQuantity(from,to,item.Id,item.UnitVolume);
                    long q=Math.Min(wanted,possible);
                    string amount=suffix=="one"?L("1 ед.: ","1 unit: "):suffix=="all"?L("Всё: ","All: "):L("Выбранное: ","Selected: ");
                    Add($"{direction}:{inventory.Id.Value}:{item.Id}:{suffix}",amount+(direction=="put"?L("Передать ","Supply "):L("Забрать ","Take "))+name+$" ×{q} "+(direction=="put"?"→ ":"← ")+destination,
                        PlayerDesk.Transfer(from.Id.Value,to.Id.Value,item.Id,Math.Max(1,q)),q>0);
                }
                TransferChoice("put",pack,inventory,quantity,"selected");TransferChoice("take",inventory,pack,quantity,"selected");
                TransferChoice("put",pack,inventory,1,"one");TransferChoice("take",inventory,pack,1,"one");
                TransferChoice("put",pack,inventory,long.MaxValue,"all");TransferChoice("take",inventory,pack,long.MaxValue,"all");
            }
        var groups = view.Employment.Where(g => machine is null ? g.Role == EmploymentRole.Production && (g.Id.Value == _id || enterprise is not null && !enterprise.Workshops.IsDefault && enterprise.Workshops.Any(w=>w.GroupId==g.Id)) ||
            view.Logistics.Any(l => l.EnterpriseId.Value == _id && l.GroupId == g.Id) : g.Id == machine.GroupId).ToArray();
        _workers.Text = string.Join("\n", groups.Select(g => Role(g.Role) + L(": на вас работают ", ": working for you ") + $"{g.Headcount}/{g.Capacity}" + L(" · ставка ", " · wage ") + PlayerText.Pay(g.WageMinor, _language, g.Role, view.Economy?.Workshops) +
            (g.PendingWageMinor is long pay ? L(" · новая ", " · pending ") + PlayerText.Pay(pay, _language, g.Role, view.Economy?.Workshops) + L(" с тика ", " from tick ") + g.PayEffectiveTick : "")));
        foreach (var group in groups)
        {
            long wage = group.PendingWageMinor ?? group.WageMinor, step = view.Economy!.PlayerWageStepMinor;
            Add("wage+:" + group.Id.Value, Role(group.Role) + L(" ↑ ", " ↑ ") + PlayerText.Pay(wage>long.MaxValue-step?wage:wage+step, _language, group.Role, view.Economy.Workshops), PlayerDesk.Wage(group.Id.Value, wage > long.MaxValue-step ? wage : wage + step), wage <= long.MaxValue-step);
            Add("wage-:" + group.Id.Value, Role(group.Role) + L(" ↓ ", " ↓ ") + PlayerText.Pay(Math.Max(0,wage-step), _language, group.Role, view.Economy.Workshops), PlayerDesk.Wage(group.Id.Value, Math.Max(0, wage - step)), wage > 0);
        }
        _delivery.Text = "";
        if (enterprise is not null) LogisticsActions(view, enterprise, Add);
        if(view.Transfers.Length>0)Add("transfer-stop",L("Остановить передачу","Stop transfer"),new(ActionKind.StopTransfer));
        UpdateActions(actions, pending);
        var artworkRecipe=enterprise is null?null:_scenario.Recipes.Single(r=>r.Id==enterprise.RecipeId);
        _showProductionTablet=_scenario.Economy?.Workshops is null && artworkRecipe is not null && building is not null && ProductionTabletPresenter.Supports(building.TypeId,artworkRecipe);
        if(_woodworking is null && _showProductionTablet && _productionTablet is null)
        {
            _productionTablet=new(_scenario,_language,_id,RevealLogistics,building!.TypeId);
            _productionTablet.RecipesRequested+=()=>{_recipeCards.Visible=!_recipeCards.Visible;};
            _productionTablet.HelpRequested+=()=>HelpRequested?.Invoke();_productionTablet.CloseRequested+=()=>CloseRequested?.Invoke();AddChild(_productionTablet);MoveChild(_productionTablet,0);
            _detailsToggle=new Button{Text=L("Подробности · перенос, маршруты, транспорт","Details · transfers, routes, transport"),FocusMode=FocusModeEnum.None};AddChild(_detailsToggle);MoveChild(_detailsToggle,1);MoveChild(_recipeCards,1);
            _detailsToggle.Pressed+=()=>{_expanded=!_expanded;LayoutCard();};
        }
        if(_woodworking is not null)_woodworking.ShowData(view,pending);
        else if(_extraction is not null)_extraction.ShowData(view,pending);
        else if(_showProductionTablet){_productionTablet!.ShowData(view,paused,_buttons);ShowRecipeCards(building!,enterprise!);}LayoutCard();
        if(view.Transfers.Length==0 && !pending)_activeTransferKey=null;
        foreach(var (key,pair) in _buttons)
            if(pair.Button is ContextActionButton button)
            {
                var action=pair.Action;var process=view.Transfers.FirstOrDefault(t=>t.Source==action.Source.Value && t.Destination==action.Destination.Value && t.ItemId==action.ItemId);
                long volume=_scenario.Items.Single(i=>i.Id==action.ItemId).UnitVolume;
                if(process is not null && _activeTransferKey is null && key.EndsWith(":selected",StringComparison.Ordinal))_activeTransferKey=key;
                bool active=process is not null && _activeTransferKey==key;
                button.ShowProgress(!active?0:100d*(double)((Int128)process!.Completed*volume+process.WorkRemainder)/(double)((Int128)process.Quantity*volume));
                if(active)button.ShowCaption(L("Передано ","Transferred ")+process!.Completed+"/"+process.Quantity+" · "+PlayerText.Item(_language,process.ItemId));
            }
    }

    private void ShowRecipeCards(BuildingView building,EnterpriseView enterprise)
    {
        if(_recipeCardType!=building.TypeId+building.Level)
        {
            _recipeCardType=building.TypeId+building.Level;
            _recipeCards.AddChild(TabletDesign.Heading(L("Рецепты и уровни","Recipes and levels")));
            var levels=_scenario.BuildingTypes!.Single(t=>t.Id==building.TypeId).Levels;
            foreach(var group in levels.SelectMany(l=>l.UnlockedRecipes.Select(id=>(Id:id,Level:l.Level))).GroupBy(x=>x.Id))
            {
                var entry=group.OrderBy(x=>x.Level).First();var r=_scenario.Recipes.Single(r=>r.Id==entry.Id);
                var box=new VBoxContainer();box.AddChild(TabletDesign.Heading(L("Уровень ","Level ")+entry.Level,21));
                box.AddChild(new Label{Text=Recipe(r.Id)+"\n"+L("Полный штат: ","Full crew: ")+r.RequiredStaff+L(" · рабочих тиков: "," · work ticks: ")+(_scenario.Economy?.Workshops?.BatchTicks(r,Math.Max(building.Level,entry.Level))??r.FullStaffTicks)+L(" · энергия: "," · energy: ")+PlayerText.Money(r.EnergyPerBatchMinor, _language),AutowrapMode=TextServer.AutowrapMode.WordSmart});
                var choose=new Button{FocusMode=FocusModeEnum.None};string key="recipe:"+r.Id;choose.Pressed+=()=>{if(_buttons.TryGetValue(key,out var original) && !original.Button.Disabled)original.Button.EmitSignal(BaseButton.SignalName.Pressed);};box.AddChild(choose);
                _recipeButtons.Add((choose,r.Id,entry.Level));_recipeCards.AddChild(TabletDesign.Wrap(box));
            }
        }
        foreach(var entry in _recipeButtons)
        {
            bool current=entry.Recipe==enterprise.RecipeId;
            entry.Button.Text=current?L("Текущий рецепт","Current recipe"):entry.Level>building.Level?L("Откроется после улучшения","Unlocks after upgrade"):L("Выбрать рецепт","Choose recipe");
            entry.Button.Disabled=current || entry.Level>building.Level || !_buttons.TryGetValue("recipe:"+entry.Recipe,out var target) || target.Button.Disabled;
            entry.Button.TooltipText=L("Смена только после остановки, без незавершённой партии.","Change only while stopped, with no batch in progress.");
        }
    }

    private void RevealLogistics()
    {
        _expanded=true;_routes.Visible=true;
        if(_actionGroups.TryGetValue(L("Доставка","Logistics"),out var group))group.Visible=true;
        LayoutCard();
    }
    private bool _showProductionTablet;
    private void LayoutCard()
    {
        if(_woodworking is not null||_extraction is not null||_storeObject)return;
        bool artwork=_showProductionTablet && Size.X>=980;
        if(_productionTablet is not null)_productionTablet.Visible=artwork;
        if(_detailsToggle is not null)_detailsToggle.Visible=artwork;
        _details.Visible=!artwork || _expanded;ArtworkHeaderChanged?.Invoke(artwork);
    }

    private void LogisticsActions(PlayerView view, EnterpriseView enterprise, System.Action<string, string, GameAction, bool> add)
    {
        var system = view.Logistics.OrderByDescending(x=>x.VehicleId>0).FirstOrDefault(l => l.EnterpriseId == enterprise.Id);
        if (system is null)
        {
            if(view.Fleet is not null){_delivery.Text=L("Купите машину в автосалоне, привезите сюда и назначьте её в разделе «Автопарк» планшета игрока.","Buy a vehicle at the dealer, drive it here and assign it in the player tablet Fleet section.");return;}
            add("truck", L("Купить грузовик — ", "Buy truck — ") + PlayerText.Money((_scenario.Logistics ?? new()).PurchasePriceMinor, _language), PlayerDesk.BuyLogistics(_id), true); return;
        }
        _delivery.Text = L("Доставка · уровень ", "Logistics · level ") + system.Level + L(" · вместимость ", " · capacity ") + view.Inventories.Single(i=>i.Id==system.CargoInventory).Capacity + "\n" + (system.Trip is { } trip
            ? TabletText.Reason(_language, system.ReasonCode) + " · " + PlayerText.Item(_language, trip.ItemId) + $" ×{trip.Quantity}" +
                (trip.Freight is {} freight ? L(" · загружено "," · loaded ")+freight.Loaded+L(", передано ",", delivered ")+freight.Received:"")+
                L(" · ориентир без ожиданий: ", " · estimate without waits: ") + Math.Max(0, trip.EndTick - view.Tick) + L(" тиков", " ticks")
            : TabletText.Reason(_language, system.ReasonCode)) + "\n" + string.Join("\n", system.Queue.Select(j => (j.Enabled ? "✓ " : "— ") + Route(view, j)));
        add("output", system.Enabled ? L("Остановить отправку", "Stop outbound") : L("Включить отправку", "Enable outbound"), PlayerDesk.Supplies(system.Id.Value, LogisticsDirection.Output, !system.Enabled), true);
        add("inbound", system.InboundEnabled ? L("Остановить подвоз", "Stop inbound") : L("Включить подвоз", "Enable inbound"), PlayerDesk.Supplies(system.Id.Value, LogisticsDirection.Inbound, !system.InboundEnabled), true);
        if (system.VehicleId==0 && system.Level == 1 && _scenario.Logistics?.Upgrade is { } upgrade)
            add("truck-upgrade", L("Улучшить грузовик — ", "Upgrade truck — ") + PlayerText.Money(upgrade.PriceMinor, _language), new(ActionKind.UpgradeLogistics, Logistics: system.Id), system.Trip is null && !system.Enabled && !system.InboundEnabled);
        foreach (var b in view.Buildings.Where(b => b.Id.Value != _id))
        {
            bool production = b.Kind == BuildingKind.Production;
            var receiver=view.Enterprises.SingleOrDefault(e=>e.Id.Value==b.Id.Value);
            var incomingRecipes=receiver is null?System.Array.Empty<string>():receiver.Workshops.IsDefault?new[]{receiver.RecipeId}:receiver.Workshops.Select(w=>w.RecipeId).ToArray();
            var sourceBuilding=view.Buildings.SingleOrDefault(source=>source.Id.Value==enterprise.Id.Value);
            var sourceRecipes=enterprise.Workshops.IsDefault||sourceBuilding is null?new[]{enterprise.RecipeId}:_scenario.BuildingTypes!.Single(t=>t.Id==sourceBuilding.TypeId).Levels.Where(l=>l.Level<=sourceBuilding.Level).SelectMany(l=>l.UnlockedRecipes).ToArray();
            bool compatible=incomingRecipes.Any(id=>sourceRecipes.Any(source=>_scenario.Recipes.Single(r=>r.Id==id).Uses(_scenario.Recipes.Single(r=>r.Id==source).OutputItem)));
            if (!production || compatible)
                add("route-out:" + b.Id.Value, L("Отправлять → ", "Deliver → ") + InventoryName(view, b.InputId), new(production ? ActionKind.SetLogisticsProduction : ActionKind.SetLogisticsStorage, Logistics: system.Id, Destination: b.InputId, Enabled: true), system.Trip is null);
            if (!production) add("route-in:" + b.Id.Value, L("Подвозить ← ", "Collect ← ") + InventoryName(view, b.InputId), PlayerDesk.FetchInput(system.Id.Value, b.InputId.Value, true), system.Trip is null);
        }
        foreach (var contract in view.Contracts!.Where(c => c.Supplier == view.Participant.Id && c.ClosedTick is null))
            add("contract:" + contract.Id, L("Отправлять по договору #", "Deliver contract #") + contract.Id + L(" · осталось ", " · remaining ") + contract.RemainingQuantity,
                new(ActionKind.SetLogisticsContract, Logistics: system.Id, ContractId: contract.Id, Enabled: true), system.Trip is null);
        foreach (var job in system.Queue)
            add("queue:" + job.Key, (job.Enabled ? L("Убрать задание: ", "Disable job: ") : L("Добавить задание: ", "Enable job: ")) + Route(view, job),
                job.Source.Value!=0?new(ActionKind.SetTransportRoute,Logistics:system.Id,Source:job.Source,Destination:job.Destination,ItemId:job.ItemId,Enabled:!job.Enabled):new(ActionKind.QueueLogisticsJob, Logistics: system.Id, ContractId: job.ContractId, Destination: job.OwnDestination, Source: job.InboundSource, Enabled: !job.Enabled), true);
        // Queue additional work independently of the primary route, using Core's normal priorities.
        foreach (var b in view.Buildings.Where(b => b.Kind is BuildingKind.Warehouse or BuildingKind.Shop))
            add("queue-out:" + b.Id.Value, L("В очередь отправки → ", "Queue outbound → ") + InventoryName(view, b.InputId),
                new(ActionKind.QueueLogisticsJob, Logistics: system.Id, Destination: b.InputId, Enabled: true), true);
    }

    private void UpdateActions(List<(string Key, string Text, GameAction Action, bool Enabled)> actions, bool pending)
    {
        foreach (var key in _buttons.Keys.Except(actions.Select(a => a.Key)).ToArray())
        { var button = _buttons[key].Button; button.GetParent().RemoveChild(button); button.QueueFree(); _buttons.Remove(key); }
        foreach (var row in actions)
        {
            if (!_buttons.TryGetValue(row.Key, out var old))
            {
                Button button = row.Action.Kind==ActionKind.Transfer ? new ContextActionButton(row.Text) : new Button { FocusMode = FocusModeEnum.None, Alignment = HorizontalAlignment.Left, AutowrapMode = TextServer.AutowrapMode.WordSmart };
                if(row.Action.Kind==ActionKind.Transfer)button.Name="HouseholdTransfer_"+row.Key.Replace(':','_');
                if(_kind=="equipment"&&_scenario.Economy?.Fleet?.EquipmentDealerVersion is 1 or 2)
                {
                    if(row.Action.Kind!=ActionKind.Transfer){button.AutowrapMode=TextServer.AutowrapMode.Off;button.SizeFlagsHorizontal=SizeFlags.ShrinkBegin;}
                    button.Name="I4Object_"+row.Key.Replace(':','_')+"_"+_id;
                }
                string key = row.Key; button.Pressed += () => {if(_pending||!_buttons.TryGetValue(key,out var current)||current.Button.Disabled)return;var action=current.Action;if(action.Kind==ActionKind.Transfer)_activeTransferKey=key;_pending=true;current.Button.Disabled=true;_submit(action);};
                string section = row.Action.Kind switch
                {
                    ActionKind.Transfer => L("Запасы и перенос", "Stock and transfers"),
                    ActionKind.SetWage => L("Работники и зарплата", "Workers and wages"),
                    ActionKind.BuyLogistics or ActionKind.UpgradeLogistics or ActionKind.QueueLogisticsJob or ActionKind.SetLogisticsContract or ActionKind.SetLogisticsInbound or ActionKind.SetLogisticsStorage or ActionKind.SetLogisticsProduction or ActionKind.SetLogisticsEnabled => L("Доставка", "Logistics"),
                    _ => L("Работа и улучшения", "Work and upgrades")
                };
                if (!_actionGroups.TryGetValue(section,out var group))
                {
                    var toggle = new Button {Name="HouseholdGroup_"+(row.Action.Kind==ActionKind.Transfer?"Transfer":row.Action.Kind.ToString()),Text = section + " ▸",FocusMode=FocusModeEnum.None,Alignment=HorizontalAlignment.Left};
                    var host=_extraction is null?_actions:section==L("Работа и улучшения","Work and upgrades")?_extraction.WorkActions:section==L("Работники и зарплата","Workers and wages")?_extraction.TeamActions:_extraction.ExtraActions;
                    group=_kind=="equipment"&&_scenario.Economy?.Fleet?.EquipmentDealerVersion is 1 or 2&&row.Action.Kind!=ActionKind.Transfer?TabletDesign.Flow():new VBoxContainer();
                    bool primary=_extraction is not null&&row.Action.Kind!=ActionKind.Transfer;group.Visible=primary||section==L("Работа и улучшения","Work and upgrades");
                    if(!primary)host.AddChild(toggle);else toggle.QueueFree();host.AddChild(group);
                    var target=group;if(!primary)toggle.Pressed+=()=>{target.Visible=!target.Visible;toggle.Text=section+(target.Visible?" ▾":" ▸");};_actionGroups.Add(section,group);
                }
                group.AddChild(button); old = (button, row.Action);
            }
            var access = _access(row.Action);var transfer=row.Action.Kind==ActionKind.Transfer?ManualTransferChoice.Read(_scenario,_lastView!,row.Action.Source,row.Action.Destination,row.Action.ItemId,_access,pending,row.Action.Quantity):(ManualTransferChoice?)null; if(old.Button is ContextActionButton transferButton)transferButton.ShowCaption(row.Text);else old.Button.Text = row.Text;
            old.Button.Disabled = pending || !row.Enabled || !access.Allowed || transfer is {Enabled:false};
            old.Button.TooltipText = access.Allowed ? row.Enabled ? "" : L("Проверьте запас, место и безопасное состояние объекта.", "Check stock, capacity and the object's safe state.") : PlayerText.Reason(_language, access.ReasonCode) + " " + string.Join(", ", access.Locations.Select(c => $"({c.X},{c.Z})"));
            if(transfer is {Enabled:false} denied)old.Button.TooltipText=denied.Explain(_language);
            _buttons[row.Key] = (old.Button, row.Action);
        }
    }
    private string Stock(PlayerView view, InventoryView stock) => InventoryName(view, stock.Id) + $" · {stock.OccupiedVolume}+{stock.ReservedCapacity}/{stock.Capacity}\n" +
        string.Join(", ", stock.Stock.Select(s => PlayerText.Item(_language, s.ItemId) + L(": свободно ", ": free ") + (s.Quantity - s.Reserved) + L(", резерв ", ", reserved ") + s.Reserved));
    private string InventoryName(PlayerView view, InventoryId id)
    {
        var building = view.Buildings.SingleOrDefault(b => b.InputId == id || b.OutputId == id);
        return building is null ? L("Запас #", "Storage #") + id.Value : PlayerText.Building(_language, building.TypeId) + " #" + building.Id.Value + (building.OutputId == id ? L(" · выход", " · output") : L(" · вход", " · input"));
    }
    private string Route(PlayerView view, LogisticsJobView job) => job.Source.Value!=0?InventoryName(view,job.Source)+" → "+InventoryName(view,job.Destination)+" · "+PlayerText.Item(_language,job.ItemId):job.ContractId > 0 ? L("Договор #", "Contract #") + job.ContractId : job.InboundSource.Value > 0 ? L("Подвоз из ", "Collect from ") + InventoryName(view, job.InboundSource) : L("Отправка в ", "Deliver to ") + InventoryName(view, job.OwnDestination);
    private string Recipe(string id) { var recipe = _scenario.Recipes.Single(r => r.Id == id); return string.Join(" + ",recipe.Ingredients.Select(i=>PlayerText.Item(_language,i.ItemId)+" ×"+i.Quantity))+" → "+PlayerText.Item(_language,recipe.OutputItem)+" ×"+recipe.OutputQuantity; }
    private string Role(EmploymentRole role) => role switch { EmploymentRole.Production => L("Производство", "Production"), EmploymentRole.Extraction => L("Добыча", "Extraction"), _ => L("Доставка", "Logistics") };
    private static long Free(InventoryView stock, string item) => stock.Stock.Where(s => s.ItemId == item).Sum(s => s.Quantity - s.Reserved);
    private static bool Room(InventoryView stock, ItemDefinition item, long q) => (Int128)stock.OccupiedVolume + stock.ReservedCapacity + (Int128)q * item.UnitVolume <= stock.Capacity;
    private string ClassTitle(EquipmentTypeDefinition type) => type.Id switch
    {
        "extract_field" => L("Полевой комбайн", "Field harvester"),
        "extract_forest" => L("Лесозаготовительная машина", "Forestry machine"),
        "extract_dairy" => L("Молочная машина", "Dairy machine"),
        "extract_mine" => L("Горная машина", "Mining machine"),
        _ => type.Id
    };
    private string L(string ru, string en) => PlayerText.Local(_language, ru, en);
}
