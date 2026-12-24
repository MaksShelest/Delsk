using Simulation.Core;

namespace Simulation.Hosting;

/// <summary>
/// Команды и проекция человека. Деньги меняет только ядро после принятой команды.
/// Чужая поддержка сюда не попадает: источник — Observe, не InspectSupport.
/// </summary>
public static class PlayerDesk
{
    public const long WageStepMinor = 5;

    /// <summary>Сотые доли монеты в minor. Исторический запасной шаг кнопок без экономики остаётся 5.</summary>
    public static long MinorFromCoins(double coins)
    {
        if (!double.IsFinite(coins) || coins < 0 || coins > 1_000_000_000d) throw new ArgumentOutOfRangeException(nameof(coins));
        return checked((long)(decimal.Round((decimal)coins, 2, MidpointRounding.AwayFromZero) * 100m));
    }
    // SetTravelHeading uses the existing authenticated travel-input path, not the command inbox.
    public static readonly ActionKind[] Allowed = Enum.GetValues<ActionKind>().Where(k => k != ActionKind.SetTravelHeading).ToArray();

    public static GameAction Check(GameAction action)
    {
        if (action is null || !Allowed.Contains(action.Kind))
            throw new ArgumentException("Player input cannot submit this command");
        return action;
    }

    public static GameAction Move(int x, int z) => Check(new(ActionKind.MoveTo, Target: new(x, z)));
    public static GameAction Harvest(string itemId, long quantity)
    {
        if (string.IsNullOrWhiteSpace(itemId) || quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        return Check(new(ActionKind.Harvest, ItemId: itemId, Quantity: quantity));
    }
    public static GameAction StartHarvesting(string itemId) => Check(new(ActionKind.StartHarvesting, ItemId: itemId, Quantity: 1));
    public static GameAction JoinKit(long id,bool cancel=false) =>
        Check(new(cancel ? ActionKind.CancelKit : ActionKind.AcceptKit,ContractId:id));
    public static GameAction DeliverKit(long id,string item,long quantity=1) =>
        Check(new(ActionKind.DeliverKit,ContractId:id,ItemId:item,Quantity:quantity));
    public static GameAction MunicipalShift(bool cancel = false) =>
        Check(new(cancel ? ActionKind.CancelMunicipalShift : ActionKind.StartMunicipalShift));
    public static GameAction StopHarvest() => Check(new(ActionKind.StopHarvest));
    public static GameAction Transfer(long source, long destination, string itemId, long quantity)
    {
        if (quantity <= 0) throw new ArgumentOutOfRangeException(nameof(quantity));
        return Check(new(ActionKind.Transfer, Source: new(source), Destination: new(destination), ItemId: itemId, Quantity: quantity));
    }
    public static GameAction Work(long enterprise, bool enabled)
        => Check(new(ActionKind.SetProductionEnabled, Enterprise: new(enterprise), Enabled: enabled));
    public static GameAction Wage(long group, long wageMinor)
    {
        if (wageMinor < 0) throw new ArgumentOutOfRangeException(nameof(wageMinor));
        return Check(new(ActionKind.SetWage, Group: new(group), WageMinor: wageMinor));
    }
    public static GameAction BuyLogistics(long enterprise) => Check(new(ActionKind.BuyLogistics, Enterprise: new(enterprise)));
    public static GameAction Supplies(long logistics, LogisticsDirection direction, bool enabled)
        => Check(new(ActionKind.SetLogisticsEnabled, Logistics: new(logistics), Direction: direction, Enabled: enabled));
    public static GameAction SendProduct(long logistics, long destination, bool enabled)
        => Check(new(ActionKind.SetLogisticsStorage, Logistics: new(logistics), Destination: new(destination), Enabled: enabled));
    public static GameAction FetchInput(long logistics, long source, bool enabled)
        => Check(new(ActionKind.SetLogisticsInbound, Logistics: new(logistics), Source: new(source), Enabled: enabled));
    public static GameAction AcceptSupport(long proposal) => Check(new(ActionKind.AcceptSupport, SupportProposalId: proposal));
    public static GameAction RejectSupport(long proposal) => Check(new(ActionKind.RejectSupport, SupportProposalId: proposal));
    public static GameAction Vote(long election, long candidate)
        => Check(new(ActionKind.SetVoteChoice, Election: new(election), Candidate: new(candidate)));
    public static GameAction ReservePlot(long plot) => Check(new(ActionKind.ReservePlot, Plot: new(plot)));
    public static GameAction BuyPlot(long plot) => Check(new(ActionKind.BuyPlot, Plot: new(plot)));
    public static GameAction Build(Cell cell, string type) => Check(new(ActionKind.Build, Target: cell, BuildingTypeId: type));
    public static GameAction Sell(long offer, string item, long quantity) => Check(new(ActionKind.SellAvailableToCapital,
        OfferId: offer, ItemId: item, Quantity: quantity));
    public static GameAction CancelSale(long offer) => Check(new(ActionKind.CancelCapitalSale, OfferId: offer));
    public static GameAction PublishLot(long shop, string item, long quantity, long price,long source=0) => Check(new(ActionKind.CreateSellOffer,
        Building: new(shop),Source:new(source), ItemId: item, Quantity: quantity, UnitPriceMinor: price));
    public static GameAction Bid(long offer, long quantity, long maximum) => Check(new(ActionKind.SubmitBuyRequest,
        MarketOfferId: offer, Quantity: quantity, MaximumPriceMinor: maximum));
    public static GameAction RaiseBid(long offer, int round, long price) => Check(new(ActionKind.RaiseBid,
        MarketOfferId: offer, MarketRound: round, UnitPriceMinor: price));
    public static GameAction WithdrawBid(long offer, int round = 0) => Check(new(ActionKind.WithdrawBid, MarketOfferId: offer, MarketRound: round));
    public static GameAction CollectPurchase(long purchase, long quantity) => Check(new(ActionKind.CollectPurchase,
        PurchaseId: purchase, Quantity: quantity));

    public static PlayerView Read(SimulationEngine engine, ParticipantId actor)
    {
        var seen = engine.Observe(actor);
        return new(seen.Tick, seen.Participant, seen.Account.BalanceMinor, seen.OwnInventories, seen.OwnEnterprises,
            seen.OwnBuildings, seen.OwnEmploymentGroups, seen.OwnLogistics, seen.LaborMarket, seen.Support, seen.Elections, seen.Plots,
            seen.CapitalOffers, seen.Account.AvailableMinor, engine.HarvestOf(actor), engine.EconomyRules,
            new(seen.MarketOffers, seen.OwnMarketBids, seen.OwnMarketAllocations, seen.MarketRules, engine.PublicShops()),
            seen.OwnEquipment, seen.OwnDeliveryContracts, seen.BuyOffers, seen.OwnSupplyRequests, seen.City)
            { Services=engine.ServicesOf(actor),PersonalAccount=engine.AccountOf(actor),Roads=engine.RoadsOf(actor),Fleet=engine.FleetOf(actor),ProductionContent=engine.ProductionContentOf(actor),Development=engine.DevelopmentOf(actor),Demolition=engine.DemolitionOf(actor),Storage=engine.HasGroundStorage?engine.StorageOf(actor):null,Resources=seen.Resources,Transfers=engine.TransfersOf(actor),Blocked=engine.BlockedCells(),Negotiations=seen.Negotiations,TradingParticipants=seen.TradingParticipants,PurchaseGuides=[..seen.OwnMarketAllocations.Where(a=>a.Buyer==actor && a.ClosedTick is null).Select(a=>engine.NavigatePurchase(actor,a.Id))],ProvincialProgram=engine.ProvincialProgramOf(actor),Handcart=engine.HandcartOf(actor),
                Community=engine.Community(),Retail=engine.RetailOf(actor),Performance=engine.ProductionOf(actor),CityDemand=seen.CityDemand,ProvincialPickup=engine.ProvincialPickupOf(actor),GoodsSalesMinor=engine.GoodsSalesMinor(actor) };
    }
}

public record PlayerView(long Tick, ParticipantView Participant, long CashMinor, InventoryView[] Inventories,
    EnterpriseView[] Enterprises, BuildingView[] Buildings, EmploymentView[] Employment, LogisticsView[] Logistics,
    PublicEmploymentView[] LaborMarket, SupportObservation Support, ElectionObservation Elections, PlotView[] Plots,
    CapitalOfferView[] CapitalOffers, long AvailableCashMinor, OwnHarvest? Harvest = null, EconomicRules? Economy = null, PlayerMarketView? Market = null, EquipmentView[]? Equipment = null, DeliveryContractView[]? Contracts = null,
    BuyOfferView[]? BuyOffers = null, SupplyRequest[]? SupplyRequests = null, CityEconomy? City = null)
{
    public RetailView? Retail { get; init; }
    public CommunityView? Community { get; init; }
    public ProductionFlow[] Performance { get; init; } = [];
    public DevelopmentObservation? Development {get;init;}
    public FleetObservation? Fleet {get;init;}
    public RoadObservation? Roads {get;init;}
    public PersonalAccount? PersonalAccount {get;init;}
    public ServiceObservation? Services {get;init;}
    public ProductionContentObservation? ProductionContent {get;init;}
    public DemolitionState? Demolition {get;init;}
    public StorageState? Storage {get;init;}
    public System.Collections.Immutable.ImmutableArray<ResourceSiteView> Resources {get;init;}=[];
    public System.Collections.Immutable.ImmutableArray<TransferOperation> Transfers {get;init;}=[];
    public System.Collections.Immutable.ImmutableArray<Cell> Blocked {get;init;}=[];
    public System.Collections.Immutable.ImmutableArray<TradeNegotiation> Negotiations {get;init;}=[];
    public System.Collections.Immutable.ImmutableArray<ParticipantId> TradingParticipants {get;init;}=[];
    public System.Collections.Immutable.ImmutableArray<PurchaseGuide> PurchaseGuides {get;init;}=[];
    public HandcartView? Handcart {get;init;}
    public InventoryId? ProvincialPickup {get;init;}
    public CityDemandView? CityDemand {get;init;}
    public long GoodsSalesMinor {get;init;}
    public ProvincialProgramView? ProvincialProgram {get;init;}
}

public sealed record PlayerMarketView(MarketOfferView[] Offers, MarketBidView[] Bids, MarketAllocationView[] Allocations,
    MarketSettings Rules, PublicShop[] Shops);

public static class PlayerText
{
    private static readonly Dictionary<string, Dictionary<string, string>> Table = new(StringComparer.Ordinal)
    {
        ["ru"] = Ru(),
        ["en"] = En()
    };

    public static IReadOnlyCollection<string> Keys(string language) => Table[language].Keys;
    public static string Get(string language, string key) => Table[language][key];

    private static Dictionary<string, string> Ru() => new(StringComparer.Ordinal)
    {
        ["reason.PaverRequired"] = "Нужен собственный Тракт-Д1.",
        ["reason.BillingUnavailable"] = "Дорожные счета выключены в правилах этой партии.",
        ["reason.InvoiceUnavailable"] = "Счёт недоступен.",
        ["reason.InvoicePaid"] = "Счёт уже полностью оплачен.",
        ["reason.InvalidRoadRoute"] = "Нужен маршрут из соседних публичных клеток коридора, до 64.",
        ["reason.PreviousRoadStageRequired"] = "Сначала завершите предыдущую ступень дороги.",
        ["reason.PaverOperatorRequired"] = "Лично сядьте в Тракт; для автоматики выйдите и наймите группу.",
        ["reason.PaverPositioning"] = "Выравнивание укладчика по центру выбранной клетки…",
        ["reason.PaverPositioningNoStaff"] = "Ожидание работника для выравнивания укладчика.",
        ["reason.PaverPositioningNoMoney"] = "Недостаточно денег на оплату работников при выравнивании.",
        ["reason.PaverPositioningPaused"] = "Выравнивание приостановлено; материалы ещё не списаны.",
        ["reason.WorkSpaceOccupied"] = "Рабочее пространство занято. Освободите место для корпуса укладчика.",
        ["reason.RoadAlreadyComplete"] = "Магистраль II уже построена.",
        ["reason.RoadBatchInProgress"] = "Сначала завершите начатую клетку; пауза сохраняет работу.",
        ["reason.MovePaverToWork"] = "Подведите Тракт к следующей клетке маршрута.",
        ["reason.NoRoadMaterials"] = "Доставьте материалы в кузов Тракта.",
        ["reason.NoSafeBypass"] = "Нет безопасного обхода внутри публичного коридора.",
        ["reason.ProtectedRoadCell"] = "Клетка защищена или находится вне дорожного коридора.",
        ["reason.RoadCellBusy"] = "На клетке уже работают.",
        ["reason.VehicleMoving"] = "Дождитесь безопасной остановки в клетке.",
        ["reason.NoSafeVehiclePath"] = "Ждите освобождения законного пути.",
        ["reason.NoFreeTurn"] = "Для разворота нужен свободный карман или разрешённый поворот.",
        ["reason.VehicleTurning"] = "Разворот / поворот…",
        ["reason.TurnSpaceOccupied"] = "Ждём свободное место для поворота.",
        ["reason.TurnRequired"] = "Заднего хода нет. Развернитесь в свободном месте.",
        ["reason.RoadExitPending"] = "Съезд с дороги… удерживайте направление 1 тик.",
        ["reason.ObstacleBraking"] = "Торможение перед препятствием.",
        ["reason.TrafficWaiting"] = "Ожидание свободного проезда.",
        ["reason.PaverBypass"] = "Ожидание безопасного объезда укладчика.",
        ["reason.WaitingForSafePath"] = "Ожидание безопасного маршрута.",
        ["reason.YieldingInBay"] = "Уступаем в кармане.",
        ["reason.YieldingToBay"] = "Следуем в карман для разъезда.",
        ["reason.PassageWarning"] = "Освободите проезд; помощник попробует съехать после 60 тиков.",
        ["reason.ClearingPassage"] = "Освобождаем проезд законным маршрутом.",
        ["reason.ForwardTurn"] = "Разворот через свободный коридор.",
        ["reason.RoadOrderClosed"] = "Эта ступень уже завершена.",
        ["reason.Working"] = "Дорожные работы.",
        ["reason.Moving"] = "Движение по маршруту.",
        ["reason.Arrived"] = "Прибыли.",
        ["reason.Parked"] = "На стоянке.",
        ["reason.Resuming"] = "Возвращаемся к маршруту.",
        ["reason.Detour"] = "Объезд по коридору.",
        ["reason.IndustryTechnologyRequired"]="Недостаточно отраслевого опыта для этой ступени.",
        ["reason.StaleDevelopmentLevel"]="Ступень уже изменилась. Откройте актуальный расчёт.",
        ["reason.StaleQuestReview"]="Предложение задания устарело. Выберите его заново.",
        ["reason.QuestSlotsFull"]="Оба слота заданий заняты.",
        ["reason.QuestNotAvailable"]="Задание недоступно: проверьте договор, срок и оставшийся спрос.",
        ["reason.IndustrialContourRequired"]="Предприятие строится на промышленном контуре.",
        ["reason.BuildAtContourAnchor"]="Начните стройку с северо-западной клетки контура.",
        ["reason.InvalidDevelopmentContour"]="Контур пересекает дорогу или другой защищённый объект.",
        ["reason.DevelopmentContourUnavailable"]="В контуре есть чужая земля, бронь или другое предприятие.",
        ["reason.ExpansionRightHeld"]="Клетка закреплена за расширением другого корпуса.",
        ["reason.GroundNotEmpty"]="Сначала вывезите товар с новых клеток и завершите переносы.",
        ["reason.PreparingDevelopment"]="Предприятие готовится к расширению. Новые партии остановлены.",

        ["reason.ShopRequired"]="Для сделки обоим участникам нужна построенная лавочка.",
        ["reason.InvalidTradeTerms"]="Проверьте стороны, источник, получателя и числовые условия.",
        ["reason.StaleNegotiationVersion"]="Версия условий устарела. Откройте последнюю версию.",
        ["reason.NegotiationClosed"]="Переговоры уже завершены или срок истёк.",
        ["reason.AwaitingCounterparty"]="Ожидается ответ другой стороны.",
        ["reason.NegotiationRoundLimit"]="Достигнут предел встречных предложений.",
        ["reason.NoResourceRights"]="Нет права добычи: купите или арендуйте ресурсную клетку.",
        ["reason.ResourceDepleted"]="Ресурс исчерпан; дождитесь восстановления.",
        ["reason.ResourceUnavailable"]="Ресурсная клетка недоступна для покупки или аренды.",
        ["reason.ResourceBusy"]="Ресурс уже занят выполняемой работой.",
        ["reason.ResourceLeaseExpired"]="Срок аренды истёк; незавершённая добыча отменена.",
        ["reason.ResourceLeaseDisabled"]="Аренда ресурсной клетки в этой партии отключена. Ничейную клетку можно добывать или купить.",
        ["reason.SpecializationDisabled"]="В этой партии стартовая специализация не выбирается.",
        ["reason.UnknownSpecialization"]="Это направление не входит в стартовые специализации.",
        ["reason.SpecializationAlreadyChosen"]="Стартовая специализация уже выбрана и не меняется.",
        ["reason.AssortmentFull"] = "Освободите позицию или улучшите лавочку.",
        ["reason.InvalidShelf"] = "Проверьте цену, границы цены, уровень лавки и цель запаса.",
        ["reason.PickupFull"] = "Зона выдачи заполнена. Заберите предыдущую покупку или уменьшите количество.",
        ["reason.PickupOnly"] = "Зона выдачи предназначена только для получения покупок.",
        ["reason.PriceChanged"] = "Цена изменилась. Выберите предложение снова.",
        ["reason.InvalidShares"] = "Сумма долей до полной выгрузки должна составлять 100 %.",
        ["reason.InvalidCargoSize"] = "Партия превышает объём кузова.",
        ["reason.UnbalancedRoute"] = "Проверьте порядок и количество товара на загрузке и выгрузке.",
        ["reason.AssignVehicleFirst"] = "Сначала назначьте машину предприятию.",
        ["reason.UnloadFirst"] = "Перед изменением маршрута остановите и разгрузите машину.",
        ["reason.SalePending"] = "Машина ожидает расчёта за экспорт.",
        ["reason.NoDemand"] = "В столице сейчас нет заказов на этот товар.",
        ["reason.RetryPath"] = "Водитель ищет безопасный подъезд.",
        ["reason.SourceMoved"] = "Источник переместился. Машина уточняет маршрут.",
        ["reason.InvalidRoute"]="Проверьте остановки, источник, получателя и товар.",
        ["reason.RouteWouldBeBlocked"]="Стена пересекает действующий маршрут или занятый объект.",
        ["reason.AccessWouldBeBlocked"]="Стройка перекроет общий доступ.",
        ["reason.MovingEquipment"]="Техника переезжает.",
        ["reason.RouteCompleted"]="Однократный маршрут завершён.",
        ["reason.Unloading"]="Разгрузка.",
        ["reason.UnloadingReturn"]="Возврат груза в исходное хранилище.",

        ["reason.ElectionInProgress"]="Экономика остановлена до получения всех бюллетеней.",
        ["reason.CommittedVote"]="Подписанная поддержка обязывает голосовать за своего кандидата.",
        ["reason.BallotAlreadyCast"]="Бюллетень уже принят.",
        ["reason.ProductionNotSafe"] = "Остановите производство и дождитесь завершения начатой партии.",
        ["reason.EquipmentNotSafe"] = "Остановите технику; начатого цикла быть не должно.",
        ["reason.EquipmentBusy"] = "Техника занята; завершите текущую работу.",
        ["reason.BuyEquipmentAtDealer"] = "Покупайте мобильную технику в городском автосалоне.",
        ["reason.EquipmentNotPlaced"] = "Сначала разместите технику на своём подходящем участке.",
        ["reason.EquipmentAlreadyPlaced"] = "Техника размещена. Остановите добычу и заберите её перед поездкой.",
        ["reason.EquipmentPacked"] = "Готова к перевозке.",
        ["reason.WrongResourceSite"] = "Нужен участок с ресурсом этой машины.",
        ["reason.EquipmentSpaceBlocked"] = "Освободите стоянку или рабочую клетку.",
        ["reason.VehicleNotCentered"] = "Закончите движение и выровняйте корпус на участке.",
        ["reason.ExtractionVehicleOnly"] = "Это добывающая машина; назначение грузовиком недоступно.",
        ["reason.DriveEquipmentToSite"] = "Сядьте в технику и привезите её на свой участок.",

        ["reason.LogisticsNotSafe"] = "Выключите оба направления и дождитесь завершения рейса.",
        ["reason.IncompleteCompensation"] = "Компенсация доставлена не полностью.",
        ["reason.MaxLevel"] = "Достигнут максимальный уровень здания.",
        ["reason.MaxEquipmentLevel"] = "Достигнут максимальный уровень техники.",
        ["reason.RecipeLocked"] = "Этот рецепт ещё не открыт.",
        ["reason.WorkshopVersionLocked"] = "Сначала модернизируйте оснащение именно этого цеха.",
        ["reason.InvalidRecipeVersion"] = "Эта ступень модернизации сейчас недоступна.",
        ["reason.ImportStockUnavailable"] = "На терминале недостаточно импортного товара. Уменьшите количество или дождитесь пополнения.",
        ["reason.ImportPickupOnly"] = "Этот пункт предназначен только для вывоза оплаченного импорта.",
        ["reason.InventoryItemNotAllowed"] = "Этот товар не соответствует назначению входа или выхода предприятия.",
        ["reason.ContractClosed"] = "Договор уже закрыт или срок истёк.",
        ["reason.NotAtResourceNode"] = "Подойдите к выбранной ресурсной точке.",
        ["reason.NoBondMoney"] = "Недостаточно денег для залога.",
        ["title"] = "Delsk — партия",
        ["language"] = "EN",
        ["pause"] = "Пуск / пауза",
        ["step"] = "Один тик",
        ["save"] = "Сохранить",
        ["load"] = "Загрузить",
        ["economy"] = "Экономика",
        ["politics"] = "Политика",
        ["tick"] = "Тик",
        ["cash"] = "Деньги",
        ["position"] = "Место",
        ["busy"] = "Занят",
        ["yes"] = "да",
        ["no"] = "нет",
        ["move.north"] = "z−1",
        ["move.south"] = "z+1",
        ["move.east"] = "x+1",
        ["move.west"] = "x−1",
        ["harvest"] = "Добыть",
        ["transfer.input"] = "Положить 1 на вход",
        ["card.work"] = "Работа",
        ["card.supplies"] = "Поставки",
        ["card.wages"] = "Ставки",
        ["work.start"] = "Продолжить работу",
        ["work.stop"] = "Остановить работу",
        ["wage.raise"] = "Повысить ставку",
        ["wage.lower"] = "Понизить ставку",
        ["supplies.output.on"] = "Отправлять продукцию",
        ["supplies.output.off"] = "Остановить отправку",
        ["supplies.inbound.on"] = "Возобновить вход",
        ["supplies.inbound.off"] = "Заморозить вход",
        ["supplies.buy"] = "Купить доставку",
        ["supplies.send"] = "Вести на склад",
        ["supplies.fetch"] = "Везти со склада",
        ["support.title"] = "Свои предложения поддержки",
        ["support.accept"] = "Принять",
        ["support.reject"] = "Отклонить",
        ["support.none"] = "Нет предложений, в которых вы сторона.",
        ["vote.title"] = "Голос",
        ["vote.choose"] = "Голосовать за",
        ["npc.title"] = "Публичная занятость",
        ["feedback.sent"] = "Команда поставлена в очередь ядра.",
        ["no.enterprise"] = "Своего предприятия пока нет. Добыча и ход доступны.",
        ["paused"] = "Пауза",
        ["running"] = "Идёт",
        ["trip"] = "Рейс",
        ["you"] = "Вы",
        ["selected"] = "Выбрано",
        ["scene.hint"] = "WASD — ход. Наведение объясняет объект. Стрелки и Enter — действие на вашей клетке.",
        ["menu.title"] = "Меню",
        ["menu.continue"] = "Продолжить",
        ["menu.debug"] = "Debug-режим",
        ["menu.exit"] = "Выйти из игры",
        ["menu.settings"] = "Настройки",
        ["menu.escape"] = "Escape здесь означает «Продолжить», если окно в фокусе.",
        ["command.selected"] = "Выбрано, ещё не отправлено.",
        ["command.sent"] = "Отправлено, ждёт тик.",
        ["command.running"] = "Выполняется, осталось {0}",
        ["command.done"] = "Завершено.",
        ["command.rejected"] = "Отклонено:",
        ["inventory.title"] = "Личный инвентарь",
        ["inventory.empty"] = "пусто",
        ["inventory.capacity"] = "Место",
        ["received"] = "Получено: {0} ×{1}",
        ["harvest.left"] = "Добыча {0}: осталось {1}",
        ["reason.NoMoney"] = "Недостаточно денег.",
        ["reason.ProvincialSupportDisabled"] = "Программа провинции выключена.",
        ["reason.ProvincialSupportUsed"] = "Программа уже использована.",
        ["reason.ProvincialSupplyCollected"] = "Поставка программы уже получена.",
        ["reason.SubsidizedGoods"] = "Столица оплатила эту часть поставки. Используйте её для стройки или производства. Перепродажа запрещена.",
        ["reason.SpecializationRequired"] = "Сначала выберите отрасль.",
        ["reason.ParcelGeometry"] = "Это не целый промышленный участок.",
        ["reason.ParcelEntry"] = "У участка нет подъезда к городской дороге.",
        ["reason.ParcelOccupied"] = "Участок уже занят.",
        ["reason.ParcelReserved"] = "Участок нельзя купить, пока на нём есть бронь.",
        ["reason.ParcelPrice"] = "Цена клеток участка не сходится.",
        ["reason.ParcelNotReservable"] = "Стандартный участок бронируется только целиком и покупается сразу.",
        ["reason.NoStock"] = "Недостаточно свободных материалов.",
        ["reason.LandNotOwned"] = "Сначала купите все клетки участка.",
        ["reason.WrongBuildingSite"] = "Этот тип здания здесь недоступен.",
        ["reason.NoCapacity"] = "Инвентарь заполнен.",
        ["reason.ParticipantBusy"] = "Персонаж занят другим действием.",
        ["reason.NoResourceNode"] = "Подойдите к точке ресурса.",
        ["reason.NotAtLocation"] = "Подойдите к нужному месту.",
        ["reason.NoPath"] = "Сюда пройти нельзя.",
        ["reason.ServiceExecutionUnavailable"] = "Физическое исполнение недоступно в этом сохранённом профиле.",
        ["reason.ServiceDriverRequired"] = "Нужен владелец за рулём свободной машины или оплачиваемый числовой водитель.",
        ["reason.ServiceHandlingBusy"] = "Сначала остановите текущую погрузку или разгрузку.",
        ["reason.ServicePickupUnavailable"] = "Приедьте к источнику без груза для следующего рейса.",
        ["reason.ServiceUnloadUnavailable"] = "Приедьте с грузом в текущую точку разгрузки.",
        ["reason.ServiceForceCloseTooSoon"] = "Закрытие доступно после превышения срока больше чем на 1200 активных тиков.",
        ["reason.ServiceReturnPointRequired"] = "У заказчика нет доступного склада для возврата оплаченного груза.",
        ["reason.AwaitingDriver"] = "Ожидает водителя",
        ["reason.DriveToRecipient"] = "Груз погружен: следуйте к получателю",
        ["reason.DriveToSource"] = "Следуйте за следующей партией",
        ["reason.HandlingStopped"] = "Передача остановлена; фактический груз сохранён",
        ["reason.ServiceUnavailable"] = "Услуги доставки недоступны в этом мире.",
        ["reason.ServiceVehicleUnavailable"] = "Машина не свободна, снята с линии или не подходит для груза.",
        ["reason.ServicePointRequired"] = "Нужны допустимые запасы здания, стационарной техники или импорта и согласие получателя. Столица — только по договору. Пустая земля не подходит.",
        ["reason.ServiceCargoUnavailable"] = "Прав на свободное количество товара недостаточно.",
        ["reason.ServiceCargoDeadlineTooSoon"] = "До окончания права на груз не хватит времени на расчётную доставку.",
        ["reason.DestinationOverflow"] = "У получателя есть переполнение. Новую доставку оформить нельзя.",
        ["reason.StaleServiceQuote"] = "Условия изменились. Рассчитайте заказ ещё раз.",
        ["reason.ServiceOrderUnavailable"] = "Заявка недоступна для этого действия или срок ответа истёк.",
        ["reason.ServiceOrderClosed"] = "Заказ уже закрыт.",
        ["reason.ServiceOrderLimit"] = "Достигнут предел одновременно открытых заказов.",
        ["reason.DeliveryServiceCommitment"] = "Объект участвует в доставке. Сначала отмените заказ.",
        ["reason.WaitingCarrier"] = "Ожидается ответ перевозчика.",
        ["reason.CustomerReconfirmation"] = "Изменились цена или время. Требуется новое согласие заказчика.",
        ["reason.AcceptedAwaitingPickup"] = "Принят. Оплата в escrow, груз ещё у источника.",
        ["reason.CarrierRejected"] = "Перевозчик отказался. Резервы освобождены.",
        ["reason.ResponseExpired"] = "Время ответа истекло. Резервы освобождены.",
        ["reason.CancelledBeforePickup"] = "Отменён до погрузки. Оплата возвращена.",
        ["reason.CargoRightsExpired"] = "Срок права на товар истёк. Заказ отменён, оплата услуги возвращена.",
        ["reason.UnstartedServiceExpired"] = "Доставка не началась до срока. Оплата услуги возвращена.",
        ["reason.VehicleBusy"] = "Машина занята: завершите передачу, рейс или монтаж и остановите новые отправки.",
        ["reason.VehicleRequired"] = "Купите машину в автосалоне и назначьте её предприятию.",
        ["reason.VehicleLoaded"] = "В кузове есть груз. Разгрузите его перед автоматическим рейсом.",
        ["reason.VehiclePurchasePending"] = "Ваша заявка на покупку уже ожидает распределения.",
        ["reason.VehicleInStock"] = "Эта модель уже стоит на площадке. Купите выставленную машину.",
        ["reason.RoadVehicleOnly"] = "Тракт-Д1 перевозит дорожные материалы; обычные грузовые рейсы недоступны.",
        ["reason.LeaveVehicleFirst"] = "Сначала выйдите из машины.",
        ["reason.ParkHandcartFirst"] = "Перед посадкой разгрузите и оставьте тележку в разделе «Транспорт».",
        ["reason.UnloadHandcartFirst"] = "Выгрузите всё из тележки и дождитесь завершения передач.",
        ["reason.PlatformBusy"] = "Площадка занята передачей, рейсом или монтажом.",
        ["reason.PlatformRequired"] = "Сначала откройте ручную площадку I.",
        ["reason.UseVehicleKit"] = "Для этой машины установите погрузочный комплект в разделе «Автопарк».",
        ["reason.IncompatibleEquipment"] = "Этот комплект не подходит выбранной машине или уже установлен.",
        ["reason.NotAvailable"] = "Сейчас это действие недоступно.",
        ["reason.PlotOwned"] = "Участок уже куплен.",
        ["reason.PlotReserved"] = "Участок забронирован другим участником.",
        ["reason.ProtectedCorridor"] = "Проход нельзя купить или забронировать.",
        ["reason.ReservationLimit"] = "Слишком много действующих броней.",
        ["reason.ShopSiteLimit"] = "У вас уже есть купленное или забронированное место лавки.",
        ["reason.StaleMarketRound"] = "Раунд торгов изменился. Выберите действие ещё раз.",
        ["reason.BidLimitBelowPrice"] = "Цена изменилась или превышает ваш лимит. Проверьте сумму и подтвердите заново.",
        ["reason.BidLimitExceeded"] = "Цена выше вашего первоначального лимита заявки.",
        ["reason.RaiseTooSmall"] = "Повышение меньше минимального шага аукциона.",
        ["reason.PurchaseClosed"] = "Выдача закрыта или срок получения истёк.",
        ["money"] = "Деньги",
        ["item.wood"] = "древесина",
        ["item.grain"] = "зерно",
        ["item.plank"] = "доски",
        ["item.bread"] = "хлеб",
        ["item.milk"] = "молочное сырьё", ["item.beet"] = "свёкла", ["item.cheese"] = "сыр", ["item.sugar"] = "сахар", ["item.pastry"] = "выпечка",
        ["context.hint"] = "Подойдите к объекту. Стрелки выбирают действие, Enter подтверждает одно.",
        ["context.harvest"] = "Добыть",
        ["context.buy"] = "Купить участок за {0}",
        ["context.reserve"] = "Забронировать за {0}",
        ["context.card"] = "Открыть карточку предприятия",
        ["context.transfer"] = "Передать 1 {0}",
        ["context.approach"] = "Подойдите ближе: издалека действие недоступно.",
        ["plot.free"] = "Свободный участок",
        ["plot.own"] = "Ваш участок",
        ["plot.foreign"] = "Чужой участок",
        ["plot.reserved"] = "Забронирован до тика {0}",
        ["plot.price"] = "Покупка {0}, бронь {1} и не засчитывается в цену.",
        ["hover.resource"] = "Ресурс {0}. Добыча одной единицы занимает обычное время.",
        ["hover.capital"] = "Терминал столицы. Публичные предложения: {0}.",
        ["hover.blocked"] = "Непроходимая клетка.",
        ["hover.corridor"] = "Проход. Можно ходить; покупать и строить нельзя.",
        ["hover.building"] = "{0}. Владелец {1}.",
        ["hover.empty"] = "Пустая клетка.",
        ["new.session"] = "Новая партия:",
        ["legend.title"] = "Легенда",
        ["legend.player"] = "круг с номером — вы",
        ["legend.npc"] = "круг с номером — NPC",
        ["legend.wood"] = "круг — древесина",
        ["legend.grain"] = "ромб — зерно",
        ["legend.plot.free"] = "квадрат — свободный участок",
        ["legend.plot.own"] = "квадрат с рамкой — свой участок",
        ["legend.plot.foreign"] = "квадрат — чужой участок",
        ["legend.plot.reserved"] = "пунктир — забронированный участок",
        ["legend.corridor"] = "полосы — проход",
        ["legend.blocked"] = "крест — непроходимо",
        ["legend.production"] = "квадрат — предприятие",
        ["legend.warehouse"] = "широкий прямоугольник — склад",
        ["legend.shop"] = "треугольник — лавочка",
        ["legend.capital"] = "ромб — терминал столицы",
        ["legend.cargo"] = "ящик — груз в пути",
        ["cell.selected"] = "Клетка",
        ["debug.hint"] = "Выберите действие и нажмите «Один тик». Пока оно не подтверждено, время стоит."
    };

    private static Dictionary<string, string> En() => new(StringComparer.Ordinal)
    {
        ["reason.PaverRequired"] = "An owned Trakt-D1 is required.",
        ["reason.BillingUnavailable"] = "Road invoices are disabled in this game.",
        ["reason.InvoiceUnavailable"] = "Invoice unavailable.",
        ["reason.InvoicePaid"] = "The invoice is already paid in full.",
        ["reason.InvalidRoadRoute"] = "Use up to 64 adjacent public corridor cells.",
        ["reason.PreviousRoadStageRequired"] = "Complete the previous road stage first.",
        ["reason.PaverOperatorRequired"] = "Board for personal work; leave and hire the crew for automatic work.",
        ["reason.PaverPositioning"] = "Aligning the paver with the selected cell centre…",
        ["reason.PaverPositioningNoStaff"] = "Waiting for a worker to align the paver.",
        ["reason.PaverPositioningNoMoney"] = "Not enough money to pay the crew for alignment.",
        ["reason.PaverPositioningPaused"] = "Alignment paused; materials have not been consumed.",
        ["reason.WorkSpaceOccupied"] = "Working space occupied. Clear room for the paver body.",
        ["reason.RoadAlreadyComplete"] = "Highway II is already complete.",
        ["reason.RoadBatchInProgress"] = "Finish the current cell first; pausing preserves progress.",
        ["reason.MovePaverToWork"] = "Drive the Trakt to the next route cell.",
        ["reason.NoRoadMaterials"] = "Deliver the required materials to the Trakt cargo.",
        ["reason.NoSafeBypass"] = "No safe bypass exists within the public corridor.",
        ["reason.ProtectedRoadCell"] = "The cell is protected or outside the road corridor.",
        ["reason.RoadCellBusy"] = "Another paver is working on this cell.",
        ["reason.VehicleMoving"] = "Wait until the vehicle safely reaches a cell centre.",
        ["reason.NoSafeVehiclePath"] = "Wait for a legal path to become available.",
        ["reason.NoFreeTurn"] = "Turning requires a free bay or designated turning place.",
        ["reason.VehicleTurning"] = "Turning…",
        ["reason.TurnSpaceOccupied"] = "Waiting for safe turning space.",
        ["reason.TurnRequired"] = "No reverse gear. Turn around in a free place.",
        ["reason.RoadExitPending"] = "Leaving the road… hold the direction for 1 tick.",
        ["reason.ObstacleBraking"] = "Braking before an obstacle.",
        ["reason.TrafficWaiting"] = "Waiting for a free passage.",
        ["reason.PaverBypass"] = "Waiting for a safe paver bypass.",
        ["reason.WaitingForSafePath"] = "Waiting for a safe route.",
        ["reason.YieldingInBay"] = "Yielding in a passing bay.",
        ["reason.YieldingToBay"] = "Moving forward into a passing bay.",
        ["reason.PassageWarning"] = "Clear the passage; the assistant will try after 60 ticks.",
        ["reason.ClearingPassage"] = "Clearing the passage using a legal route.",
        ["reason.ForwardTurn"] = "Forward turn through the free corridor.",
        ["reason.RoadOrderClosed"] = "This stage has already been completed.",
        ["reason.Working"] = "Road work in progress.",
        ["reason.Moving"] = "Following the route.",
        ["reason.Arrived"] = "Arrived.",
        ["reason.Parked"] = "Parked.",
        ["reason.Resuming"] = "Resuming the route.",
        ["reason.Detour"] = "Detour through the corridor.",
        ["reason.IndustryTechnologyRequired"]="More industry experience is required for this tier.",
        ["reason.StaleDevelopmentLevel"]="The tier has changed. Open the current development preview.",
        ["reason.StaleQuestReview"]="The quest offer is stale. Select a current offer.",
        ["reason.QuestSlotsFull"]="Both quest slots are occupied.",
        ["reason.QuestNotAvailable"]="Quest unavailable: check the contract, deadline and remaining demand.",
        ["reason.IndustrialContourRequired"]="A factory requires an industrial contour.",
        ["reason.BuildAtContourAnchor"]="Start construction at the northwest cell of the contour.",
        ["reason.InvalidDevelopmentContour"]="The contour crosses a road or another protected site.",
        ["reason.DevelopmentContourUnavailable"]="The contour contains foreign land, a reservation or another building.",
        ["reason.ExpansionRightHeld"]="This cell is held for another building’s expansion.",
        ["reason.GroundNotEmpty"]="Empty the new cells and finish their transfers first.",
        ["reason.PreparingDevelopment"]="The factory is preparing for expansion. New batches are stopped.",

        ["reason.ShopRequired"]="Both parties need a built shop to trade.",
        ["reason.InvalidTradeTerms"]="Check parties, source, destination and numeric terms.",
        ["reason.StaleNegotiationVersion"]="Terms are stale. Open the latest version.",
        ["reason.NegotiationClosed"]="Negotiation is closed or expired.",
        ["reason.AwaitingCounterparty"]="Awaiting the other party.",
        ["reason.NegotiationRoundLimit"]="Counteroffer limit reached.",
        ["reason.NoResourceRights"]="No extraction rights: buy or lease this resource site.",
        ["reason.ResourceDepleted"]="Resource depleted; wait for regeneration.",
        ["reason.ResourceUnavailable"]="Resource site unavailable for purchase or lease.",
        ["reason.ResourceBusy"]="Resource reserved by work in progress.",
        ["reason.ResourceLeaseExpired"]="Lease expired; unfinished extraction cancelled.",
        ["reason.ResourceLeaseDisabled"]="Resource lease is disabled in this game. An unowned cell can be harvested or bought.",
        ["reason.SpecializationDisabled"]="This game does not choose a starting specialization.",
        ["reason.UnknownSpecialization"]="This direction is not a starting specialization.",
        ["reason.SpecializationAlreadyChosen"]="The starting specialization is already chosen and stays fixed.",
        ["reason.AssortmentFull"] = "Remove a listing or upgrade the shop.",
        ["reason.InvalidShelf"] = "Check price bounds, stock target and shop level.",
        ["reason.PickupFull"] = "Collect earlier orders or reduce the quantity.",
        ["reason.PickupOnly"] = "Purchases can only be collected here.",
        ["reason.PriceChanged"] = "The price has changed. Choose the offer again.",
        ["reason.InvalidShares"] = "Load shares before a full unload must add up to 100%.",
        ["reason.InvalidCargoSize"] = "The cargo exceeds the capacity of this truck.",
        ["reason.UnbalancedRoute"] = "Check the loading sequence and quantities.",
        ["reason.AssignVehicleFirst"] = "Assign this truck to a plant first.",
        ["reason.UnloadFirst"] = "Stop and unload the vehicle before editing the route.",
        ["reason.SalePending"] = "Waiting for export payment.",
        ["reason.NoDemand"] = "No active capital order for this item.",
        ["reason.RetryPath"] = "Looking for a safe approach.",
        ["reason.SourceMoved"] = "The pickup point moved. Replanning.",
        ["reason.InvalidRoute"]="Check stops, source, destination and item.",
        ["reason.RouteWouldBeBlocked"]="A wall would intersect an active route or occupied object.",
        ["reason.AccessWouldBeBlocked"]="Construction would block shared access.",
        ["reason.MovingEquipment"]="Equipment moving.",
        ["reason.RouteCompleted"]="One-way route completed.",
        ["reason.Unloading"]="Unloading.",
        ["reason.UnloadingReturn"]="Unloading returned cargo.",

        ["reason.ElectionInProgress"]="The economy is stopped until every ballot is received.",
        ["reason.CommittedVote"]="Signed support binds your ballot to its candidate.",
        ["reason.BallotAlreadyCast"]="Your ballot has already been accepted.",
        ["reason.ProductionNotSafe"] = "Stop production and finish the batch in progress.",
        ["reason.EquipmentNotSafe"] = "Stop equipment; no cycle may be in progress.",
        ["reason.EquipmentBusy"] = "Equipment is busy; finish its current work.",
        ["reason.BuyEquipmentAtDealer"] = "Buy mobile equipment at the city dealer.",
        ["reason.EquipmentNotPlaced"] = "Place the equipment on a compatible owned site first.",
        ["reason.EquipmentAlreadyPlaced"] = "Equipment is deployed. Stop mining and pick it up before driving.",
        ["reason.EquipmentPacked"] = "Packed for transport.",
        ["reason.WrongResourceSite"] = "This machine needs a site with its matching resource.",
        ["reason.EquipmentSpaceBlocked"] = "Clear the parking bay or work cell.",
        ["reason.VehicleNotCentered"] = "Finish moving and center the body on the site.",
        ["reason.ExtractionVehicleOnly"] = "Extraction equipment cannot be assigned as a delivery truck.",
        ["reason.DriveEquipmentToSite"] = "Board the equipment and drive it to your owned site.",

        ["reason.LogisticsNotSafe"] = "Disable both directions and wait for the trip to finish.",
        ["reason.IncompleteCompensation"] = "Compensation has not been delivered in full.",
        ["reason.MaxLevel"] = "The building is at its maximum level.",
        ["reason.MaxEquipmentLevel"] = "Equipment is at its maximum level.",
        ["reason.RecipeLocked"] = "This recipe is not unlocked.",
        ["reason.WorkshopVersionLocked"] = "Modernize this workshop's own equipment first.",
        ["reason.InvalidRecipeVersion"] = "This modernization tier is unavailable.",
        ["reason.ImportStockUnavailable"] = "Not enough import stock at the terminal. Reduce the quantity or wait for replenishment.",
        ["reason.ImportPickupOnly"] = "This section is only for collecting paid imports.",
        ["reason.InventoryItemNotAllowed"] = "This item is not allowed in this factory input or output.",
        ["reason.ContractClosed"] = "The contract is closed or its deadline has expired.",
        ["reason.NotAtResourceNode"] = "Walk to the selected resource node.",
        ["reason.NoBondMoney"] = "Not enough money for the collateral.",
        ["title"] = "Delsk — session",
        ["language"] = "RU",
        ["pause"] = "Run / pause",
        ["step"] = "One tick",
        ["save"] = "Save",
        ["load"] = "Load",
        ["economy"] = "Economy",
        ["politics"] = "Politics",
        ["tick"] = "Tick",
        ["cash"] = "Money",
        ["position"] = "Place",
        ["busy"] = "Busy",
        ["yes"] = "yes",
        ["no"] = "no",
        ["move.north"] = "z−1",
        ["move.south"] = "z+1",
        ["move.east"] = "x+1",
        ["move.west"] = "x−1",
        ["harvest"] = "Harvest",
        ["transfer.input"] = "Place 1 on input",
        ["card.work"] = "Work",
        ["card.supplies"] = "Supplies",
        ["card.wages"] = "Wages",
        ["work.start"] = "Resume work",
        ["work.stop"] = "Stop work",
        ["wage.raise"] = "Raise wage",
        ["wage.lower"] = "Lower wage",
        ["supplies.output.on"] = "Send output",
        ["supplies.output.off"] = "Stop sending",
        ["supplies.inbound.on"] = "Resume inbound",
        ["supplies.inbound.off"] = "Freeze inbound",
        ["supplies.buy"] = "Buy logistics",
        ["supplies.send"] = "Send to storage",
        ["supplies.fetch"] = "Fetch from storage",
        ["support.title"] = "Your support proposals",
        ["support.accept"] = "Accept",
        ["support.reject"] = "Reject",
        ["support.none"] = "No proposal where you are a party.",
        ["vote.title"] = "Vote",
        ["vote.choose"] = "Vote for",
        ["npc.title"] = "Public employment",
        ["feedback.sent"] = "Command queued for the core.",
        ["no.enterprise"] = "No enterprise yet. Harvest and movement are available.",
        ["paused"] = "Paused",
        ["running"] = "Running",
        ["trip"] = "Trip",
        ["you"] = "You",
        ["selected"] = "Selected",
        ["scene.hint"] = "WASD moves. Hover explains an object. Arrows and Enter act on your cell.",
        ["menu.title"] = "Menu",
        ["menu.continue"] = "Continue",
        ["menu.debug"] = "Debug mode",
        ["menu.exit"] = "Exit game",
        ["menu.settings"] = "Settings",
        ["menu.escape"] = "Escape here means Continue while the window is focused.",
        ["command.selected"] = "Selected, not sent yet.",
        ["command.sent"] = "Sent, waiting for a tick.",
        ["command.running"] = "Running, {0} left",
        ["command.done"] = "Finished.",
        ["command.rejected"] = "Rejected:",
        ["inventory.title"] = "Personal inventory",
        ["inventory.empty"] = "empty",
        ["inventory.capacity"] = "Space",
        ["received"] = "Received: {0} ×{1}",
        ["harvest.left"] = "Harvest {0}: {1} left",
        ["reason.NoMoney"] = "Not enough money.",
        ["reason.ProvincialSupportDisabled"] = "The provincial program is off.",
        ["reason.ProvincialSupportUsed"] = "The program has already been used.",
        ["reason.ProvincialSupplyCollected"] = "The program supply has already been collected.",
        ["reason.SubsidizedGoods"] = "The capital funded this supply for construction or production. It cannot be resold.",
        ["reason.SpecializationRequired"] = "Choose an industry first.",
        ["reason.ParcelGeometry"] = "This is not a whole industrial parcel.",
        ["reason.ParcelEntry"] = "The parcel has no entrance to the city road.",
        ["reason.ParcelOccupied"] = "The parcel is already taken.",
        ["reason.ParcelReserved"] = "The parcel cannot be bought while any cell is reserved.",
        ["reason.ParcelPrice"] = "The parcel cell prices do not add up.",
        ["reason.ParcelNotReservable"] = "A standard parcel is bought whole, without a reservation.",
        ["reason.NoStock"] = "Not enough unreserved materials.",
        ["reason.LandNotOwned"] = "Buy all footprint cells first.",
        ["reason.WrongBuildingSite"] = "This building does not fit this site.",
        ["reason.NoCapacity"] = "Inventory is full.",
        ["reason.ParticipantBusy"] = "The character is busy with another action.",
        ["reason.NoResourceNode"] = "Move to the resource.",
        ["reason.NotAtLocation"] = "Move to the right place.",
        ["reason.NoPath"] = "That cell cannot be reached.",
        ["reason.ServiceExecutionUnavailable"] = "Physical service execution is unavailable in this saved profile.",
        ["reason.ServiceDriverRequired"] = "The owner must drive an idle vehicle, or assign a paid numeric driver.",
        ["reason.ServiceHandlingBusy"] = "Stop the current loading or unloading first.",
        ["reason.ServicePickupUnavailable"] = "Arrive at the source empty for the next trip.",
        ["reason.ServiceUnloadUnavailable"] = "Arrive with cargo at the current unloading point.",
        ["reason.ServiceForceCloseTooSoon"] = "Closure is available more than 1200 active ticks after the deadline.",
        ["reason.ServiceReturnPointRequired"] = "The customer needs a reachable return inventory for paid cargo.",
        ["reason.AwaitingDriver"] = "Awaiting driver",
        ["reason.DriveToRecipient"] = "Loaded: drive to recipient",
        ["reason.DriveToSource"] = "Return for next cargo",
        ["reason.HandlingStopped"] = "Handling stopped; actual cargo retained",
        ["reason.ServiceUnavailable"] = "Delivery services are unavailable in this world.",
        ["reason.ServiceVehicleUnavailable"] = "The vehicle is busy, offline or unsuitable for the cargo.",
        ["reason.ServicePointRequired"] = "Use active building stock, stationary equipment or import pickup with recipient consent. Capital requires a goods contract. Empty land is not a service point.",
        ["reason.ServiceCargoUnavailable"] = "Insufficient uncommitted cargo rights.",
        ["reason.ServiceCargoDeadlineTooSoon"] = "Cargo rights expire before the estimated delivery can finish.",
        ["reason.DestinationOverflow"] = "The recipient has overflow. A new service cannot be ordered.",
        ["reason.StaleServiceQuote"] = "The terms changed. Calculate the order again.",
        ["reason.ServiceOrderUnavailable"] = "The request is unavailable for this action or its response time expired.",
        ["reason.ServiceOrderClosed"] = "The order is already closed.",
        ["reason.ServiceOrderLimit"] = "The limit of active service orders has been reached.",
        ["reason.DeliveryServiceCommitment"] = "The building is committed to a service. Cancel the order first.",
        ["reason.WaitingCarrier"] = "Awaiting carrier response.",
        ["reason.CustomerReconfirmation"] = "Price or time increased. Customer reconfirmation is required.",
        ["reason.AcceptedAwaitingPickup"] = "Accepted. The fee is in escrow; cargo remains at the source.",
        ["reason.CarrierRejected"] = "The carrier declined. Reservations were released.",
        ["reason.ResponseExpired"] = "The response expired. Reservations were released.",
        ["reason.CancelledBeforePickup"] = "Cancelled before pickup. The fee was refunded.",
        ["reason.CargoRightsExpired"] = "Cargo rights expired. The service was cancelled and its fee refunded.",
        ["reason.UnstartedServiceExpired"] = "The service did not start before its deadline. The fee was refunded.",
        ["reason.VehicleBusy"] = "Vehicle busy: finish the transfer, trip or installation and stop new dispatches.",
        ["reason.VehicleRequired"] = "Buy a vehicle at the dealer and assign it to the enterprise.",
        ["reason.VehicleLoaded"] = "Unload the cargo before starting an automatic trip.",
        ["reason.VehiclePurchasePending"] = "Your purchase request is already awaiting allocation.",
        ["reason.VehicleInStock"] = "This model is already on the lot. Buy the displayed vehicle.",
        ["reason.RoadVehicleOnly"] = "Trakt-D1 carries road materials; ordinary freight trips are unavailable.",
        ["reason.LeaveVehicleFirst"] = "Leave the vehicle first.",
        ["reason.ParkHandcartFirst"] = "Unload and park your handcart in Transport before boarding.",
        ["reason.UnloadHandcartFirst"] = "Empty your handcart and finish any incoming transfers.",
        ["reason.PlatformBusy"] = "The platform has an active transfer, trip or installation.",
        ["reason.PlatformRequired"] = "Open a manual level I platform first.",
        ["reason.UseVehicleKit"] = "Install a handling kit for this vehicle in Fleet.",
        ["reason.IncompatibleEquipment"] = "This kit is incompatible or already installed.",
        ["reason.NotAvailable"] = "That action is not available now.",
        ["reason.PlotOwned"] = "The plot is already owned.",
        ["reason.PlotReserved"] = "Another participant has reserved the plot.",
        ["reason.ProtectedCorridor"] = "A passage cannot be bought or reserved.",
        ["reason.ReservationLimit"] = "Too many active reservations.",
        ["reason.ShopSiteLimit"] = "You already own or reserve a shop site.",
        ["reason.StaleMarketRound"] = "The auction round changed. Select the action again.",
        ["reason.BidLimitBelowPrice"] = "The price changed or exceeds your limit. Review the amount and confirm again.",
        ["reason.BidLimitExceeded"] = "The price exceeds your original request limit.",
        ["reason.RaiseTooSmall"] = "The increase is smaller than the minimum auction step.",
        ["reason.PurchaseClosed"] = "Pickup is closed or its deadline has expired.",
        ["money"] = "Money",
        ["item.wood"] = "wood",
        ["item.grain"] = "grain",
        ["item.plank"] = "planks",
        ["item.bread"] = "bread",
        ["item.milk"] = "dairy supplies", ["item.beet"] = "beet", ["item.cheese"] = "cheese", ["item.sugar"] = "sugar", ["item.pastry"] = "pastry",
        ["context.hint"] = "Walk up to an object. Arrows choose an action, Enter confirms one.",
        ["context.harvest"] = "Harvest",
        ["context.buy"] = "Buy plot for {0}",
        ["context.reserve"] = "Reserve for {0}",
        ["context.card"] = "Open the enterprise card",
        ["context.transfer"] = "Transfer 1 {0}",
        ["context.approach"] = "Move closer: distance does not grant the action.",
        ["plot.free"] = "Free plot",
        ["plot.own"] = "Your plot",
        ["plot.foreign"] = "Someone else's plot",
        ["plot.reserved"] = "Reserved until tick {0}",
        ["plot.price"] = "Purchase {0}, reservation {1} and it is not credited toward the price.",
        ["hover.resource"] = "Resource {0}. Harvesting one unit takes the normal time.",
        ["hover.capital"] = "Capital terminal. Public offers: {0}.",
        ["hover.blocked"] = "Blocked cell.",
        ["hover.corridor"] = "Passage. Walk here; purchase and building are not allowed.",
        ["hover.building"] = "{0}. Owner {1}.",
        ["hover.empty"] = "Empty cell.",
        ["new.session"] = "New session:",
        ["legend.title"] = "Legend",
        ["legend.player"] = "numbered circle — you",
        ["legend.npc"] = "numbered circle — NPC",
        ["legend.wood"] = "circle — wood",
        ["legend.grain"] = "diamond — grain",
        ["legend.plot.free"] = "square — free plot",
        ["legend.plot.own"] = "framed square — your plot",
        ["legend.plot.foreign"] = "square — someone else's plot",
        ["legend.plot.reserved"] = "dashed square — reserved plot",
        ["legend.corridor"] = "stripes — passage",
        ["legend.blocked"] = "cross — blocked",
        ["legend.production"] = "square — enterprise",
        ["legend.warehouse"] = "wide rectangle — warehouse",
        ["legend.shop"] = "triangle — shop",
        ["legend.capital"] = "diamond — capital terminal",
        ["legend.cargo"] = "box — cargo on a trip",
        ["cell.selected"] = "Cell",
        ["debug.hint"] = "Choose an action, then press One tick. Time stays stopped until you confirm it."
    };

    public static string Item(string language, string itemId)
    {
        if(itemId is "stone" or "iron_ore" or "copper_ore" or "sand")return itemId switch {"stone"=>Local(language,"Камень","Stone"),"iron_ore"=>Local(language,"Железная руда","Iron ore"),"copper_ore"=>Local(language,"Медная руда","Copper ore"),_=>Local(language,"Песок","Sand")};
        var additional = itemId switch {
            "oil"=>("Нефть","Oil"),"coal"=>("Уголь","Coal"),"quartz"=>("Кварц","Quartz"),
            "bauxite"=>("Бокситы","Bauxite"),"lubricant"=>("Машинное масло","Machine oil"),
            "box"=>("Коробка","Box"),"aluminum"=>("Алюминий","Aluminum"),"plastic"=>("Пластик","Plastic"),
            "prochip"=>("Промышленная микросхема","Industrial microchip"),
            "drive"=>("Высокоточный привод","Precision drive"),
            "spare"=>("Запчасть","Spare part"),"chip"=>("Микросхема","Microchip"),"board"=>("Электронная плата","Circuit board"),
            "controller"=>("Блок управления","Control unit"),"electronics"=>("Бытовая электроника","Consumer electronics"),
            "coke"=>("Кокс","Coke"), "soda"=>("Сода","Soda"), "limestone"=>("Известняк","Limestone"),
            "cement"=>("Цемент","Cement"), "bitumen"=>("Битум","Bitumen"), "steel"=>("Сталь","Steel"),
            "copper"=>("Медь","Copper"), "gravel"=>("Щебень","Gravel"), "curd"=>("Творог","Curd"), "flour"=>("Мука","Flour"),
            "cream"=>("Сметана","Sour cream"), "wire"=>("Медная проволока","Copper wire"), "beam"=>("Балки","Beams"),
            "steel_sheet"=>("Стальной лист","Steel sheet"), "glass"=>("Стекло","Glass"), "concrete"=>("Бетон","Concrete"),
            "asphalt"=>("Асфальтовая смесь","Asphalt mix"), "furniture"=>("Мебель","Furniture"), "window"=>("Окна","Windows"),
            "motor"=>("Электродвигатель","Electric motor"), "conveyor"=>("Конвейер","Conveyor"), _=>("","") };
        if(additional.Item1.Length>0)return Local(language,additional.Item1,additional.Item2);
        string key = "item." + itemId;
        return Keys(language).Contains(key) ? Get(language, key) : itemId;
    }

    public static string Local(string language, string ru, string en) => language == "ru" ? ru : en;
    public static decimal Wage100(long wage, EmploymentRole role, WorkshopRules? rules) =>
        role == EmploymentRole.Production && rules?.CyclePercent is not null ? rules.Rate100(wage) : (decimal)wage * 100;
    public static string Pay(long wage, string language, EmploymentRole role = EmploymentRole.Logistics, WorkshopRules? rules = null) =>
        Money(Wage100(wage, role, rules), language) + Local(language, " / 100 тиков", " / 100 ticks");

    public static string Money(long minor, string language = "en") => Money((decimal)minor, language);
    public static string Money(decimal minor, string language) => (minor / 100m).ToString("0.00",
        language == "ru" ? System.Globalization.CultureInfo.GetCultureInfo("ru-RU") : System.Globalization.CultureInfo.InvariantCulture);
    /// <summary>Именительный падеж. Для фраз «добудьте/продайте» есть <see cref="ActionPhrase"/>.</summary>
    public static string Accusative(string language, string itemId)
    {
        if (language != "ru") return Item(language, itemId);
        return itemId switch
        {
            "wood" => "древесину", "beet" => "свёклу", "grain" => "зерно", "stone" => "камень", "sand" => "песок",
            "iron_ore" => "железную руду", "copper_ore" => "медную руду", "milk" => "молочное сырьё",
            "plank" => "доски", "bread" => "хлеб", "cheese" => "сыр", "sugar" => "сахар", "pastry" => "выпечку",
            "steel" => "сталь", _ => ""
        };
    }

    /// <summary>
    /// Короткая фраза с известной формой. Неизвестный товар не склоняется: «Начать добычу: кокс».
    /// </summary>
    public static string ActionPhrase(string language, string kind, string itemId, long count)
    {
        string noun = Item(language, itemId);
        string amount = count > 0 ? " " + count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";
        if (language != "ru")
        {
            if (Accusative("ru", itemId).Length == 0 && kind != "sell") return "Start harvesting: " + noun;
            string verb = kind switch { "sell" => "Sell", "extract" => "Harvest", "deliver" => "Deliver", _ => "Gather" };
            return verb + amount + " " + noun;
        }
        string form = Accusative(language, itemId);
        if (form.Length == 0) return (kind == "sell" ? "Продать: " : kind == "deliver" ? "Доставить: " : "Начать добычу: ") + noun;
        string ru = kind switch { "sell" => "Продайте", "extract" => "Добудьте", "deliver" => "Доставьте", _ => "Соберите" };
        return ru + amount + " " + form;
    }

    /// <summary>Имя предприятия для игрока. Совпадает с прежним Industry и не меняет экономический тип.</summary>
    public static string Enterprise(string language, string type, int level = 1) => type switch
    {
        "woodworking" => Local(language, level == 1 ? "Лесопилка" : "Деревообрабатывающий комбинат", level == 1 ? "Sawmill" : "Woodworks"),
        "food" => Local(language, level == 1 ? "Пекарня" : "Пищевой комбинат", level == 1 ? "Bakery" : "Food works"),
        "chemical" => Local(language,"Химический завод","Chemical plant"),
        "electronics" => Local(language,"Завод электроники","Electronics factory"),
        "metallurgy" => Local(language, "Металлургический цех", "Metal works"),
        "materials" => Local(language, "Стройматериалы", "Building materials"),
        "dairy" => Local(language, "Молочное производство", "Dairy"),
        "machinery" => Local(language, "Механическая мастерская", "Machine workshop"),
        _ => Building(language, type)
    };

    public static string Building(string language, string type) => type switch
    {
        "sawmill" => Local(language, "Лесопилка", "Sawmill"),
        "woodworking" => Local(language,"Деревообрабатывающее предприятие","Woodworking factory"),
        "chemical" => Local(language,"Химический завод","Chemical plant"),
        "electronics" => Local(language,"Завод электроники","Electronics factory"),
        "metallurgy" => Local(language,"Металлургическое предприятие","Metallurgy factory"),
        "materials" => Local(language,"Предприятие стройматериалов","Building materials factory"),
        "food" => Local(language,"Пищевое предприятие","Food factory"),
        "machinery" => Local(language,"Механическая мастерская","Machinery workshop"),
        "bakery" => Local(language, "Пекарня", "Bakery"),
        "dairy" => Local(language, "Сыроварня", "Dairy"),
        "sugar-factory" => Local(language, "Сахарный завод", "Sugar factory"),
        "confectionery" => Local(language, "Кондитерская фабрика", "Confectionery"),
        "warehouse" => Local(language, "Склад", "Warehouse"),
        "shop" => Local(language, "Лавочка", "Shop"),
        _ => type
    };

    public static string Reason(string language, string code)
    {
        string key = "reason." + code;
        return Keys(language).Contains(key) ? Get(language, key) : code;
    }

    public static string Received(string language, string item, long quantity) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, Get(language, "received"), item, quantity);

    public static string HarvestLeft(string language, string item, long remaining) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture, Get(language, "harvest.left"), item, remaining);

    public static string? OwnHarvest(PublicSimulationEvent[] events, long actor, string language)
    {
        var done = events.LastOrDefault(e => e.Type == "HarvestCompleted" && e.ActorId?.Value == actor);
        return done is null ? null : Received(language, Item(language, done.ItemId), done.Quantity);
    }
}
