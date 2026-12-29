using Simulation.Core;

namespace Simulation.Hosting;

public sealed record LessonCard(string Title, string Body, string Topic, string Destination, Cell? Position = null);

/// <summary>Тексты справки и короткой цели берут числа только из выбранной партии.</summary>
public static class TutorialGuide
{
    public static string Chapter(int number, string language)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        return number switch
        {
            1 => L("Знакомство с городом", "Getting around"),
            2 => L("Первое предприятие", "First business"),
            3 => L("Производство", "Production"),
            4 => L("Первая продажа", "First sale"),
            5 => L("Снабжение", "Restocking"),
            6 => L("Торговля", "Trading"),
            7 => L("Механизация", "Mechanization"),
            8 => L("Развитие", "Expansion"),
            9 => L("Город и политика", "City and politics"),
            _ => throw new ArgumentOutOfRangeException(nameof(number))
        };
    }

    public static LessonCard Explain(Lesson lesson, PlayerView view, ScenarioDefinition scenario, string language)
    {
        string L(string ru, string en) => PlayerText.Local(language, ru, en);
        string Item(string item) => PlayerText.Item(language, item);
        string Money(long value) => PlayerText.Money(value, language);
        var grant = view.ProvincialProgram;
        var enterprise = view.Enterprises.FirstOrDefault();
        var building = view.Buildings.FirstOrDefault(b => b.Id.Value == enterprise?.Id.Value);
        var industry = building?.TypeId ?? grant?.IndustryId ?? "";
        // Если первая линия остановлена, объясняем рецепт той, которая действительно работает.
        var line = enterprise is not null && !enterprise.Workshops.IsDefaultOrEmpty
            ? enterprise.Workshops.FirstOrDefault(w => w.Enabled) : null;
        var workshop = line?.RecipeId ?? enterprise?.RecipeId ?? StartingSpecializations.Direction(industry)?.RecipeId;
        var recipe = scenario.Recipes.FirstOrDefault(r => r.Id == workshop);
        var terminal = scenario.CapitalDemand?.Terminal ?? view.ProductionContent?.Terminal;
        string business = industry.Length == 0 ? L("Цех", "Workshop") : PlayerText.Enterprise(language, industry, building?.Level ?? 1);
        string Recipe()
        {
            if (recipe is null) return "";
            string formula = string.Join(" + ", recipe.Ingredients.Select(i => Item(i.ItemId) + " ×" + i.Quantity)) +
                " → " + Item(recipe.OutputItem) + " ×" + recipe.OutputQuantity + ". ";
            if (enterprise is null || view.Inventories.FirstOrDefault(i => i.Id == enterprise.InputId) is not { } input)
                return formula;
            long batches = recipe.Ingredients.Min(ingredient =>
            {
                var stock = input.Stock.FirstOrDefault(s => s.ItemId == ingredient.ItemId);
                return stock is null ? 0 : (stock.Quantity - stock.Reserved) / ingredient.Quantity;
            });
            return formula + L($"Запас сырья в партиях — {batches}. ", $"Input stock covers {batches} more batches. ");
        }
        string Staff()
        {
            if (recipe is null || enterprise is null) return "";
            var groupId = line?.GroupId.Value ?? enterprise.Id.Value;
            int staff = line?.Staff ?? enterprise.Staff;
            var group = view.Employment.FirstOrDefault(g => g.Id.Value == groupId && g.Role == EmploymentRole.Production);
            var cost = group is null ? "" : L(" Ставка ", " Wage ") + Money((long)PlayerText.Wage100(group.WageMinor,group.Role,view.Economy?.Workshops)) + L(" за 100 тиков.", " per 100 ticks.");
            return L($"Штат {staff} из {recipe.RequiredStaff}, минимум {recipe.MinimumStaff}.",
                $"Staff {staff} of {recipe.RequiredStaff}, minimum {recipe.MinimumStaff}.") + cost + " ";
        }
        LessonCard Gather()
        {
            if (recipe is not null)
                foreach (var ingredient in recipe.Ingredients)
                    if (FriendlyGuidance.GatherSite(view, language, ingredient.ItemId) is { } site)
                        return new(site.TitleRu, L("Встаньте на отмеченное место. Начните добычу и дождитесь появления товара в рюкзаке. Вместимость измеряется объёмом.",
                            "Go to the marked site. Start gathering and wait for goods to reach your pack. Capacity is measured by volume."), "harvest", "route", new(site.X, site.Z));
            return new(L("Найдите источник сырья", "Find a source"), Recipe() +
                L("Для этого рецепта сейчас нет доступного места добычи. Проверьте лавки и импорт или пропустите шаг.",
                    "No gathering site is available for this recipe. Check shops and imports or skip this step."), "market", "purchases");
        }
        string Experience()
        {
            if (view.Development is not { } d || industry.Length == 0) return "";
            long xp = d.Experience.FirstOrDefault(e => e.Industry == industry && e.Owner == view.Participant.Id)?.Total ?? 0;
            return business + L($" · опыт {xp}. Для уровня II нужно {d.Rules.ExpansionThreshold(industry, 2)}. ",
                $" · XP {xp}. Level II requires {d.Rules.ExpansionThreshold(industry, 2)}. ");
        }

        if (scenario.Economy?.StartingSpecializations?.Opening is not null)
        {
            if (lesson == Lesson.Support && StartingSpecializations.IsDirection(industry))
            {
                var pack = StartingSpecializations.Package(scenario,view.Participant.Id.Value,industry);
                return new(L("Ваша специализация","Your specialty"), business+" · "+pack.Percent+"%. "+
                    L("Меньше соперников — больше стартового сырья. Участок, стройка и запуск оплачиваются один раз. ",
                        "Fewer rivals mean more inputs. One grant covers the parcel, construction and start-up. ")+
                    Item(pack.Item)+" ×"+pack.BaseUnits+" + "+pack.ExtraUnits+". "+
                    L("Ваша лавка уже открыта. Найдите её через «Хозяйство → Биржа и моя лавка».",
                        "Your stall is open. Find it under Business → Exchange and my stall."),"land","program");
            }
            if (scenario.Economy.FreeTrade)
            {
                if (lesson==Lesson.Cart && view.Handcart is {} owned)
                    return new(L("Ваша тележка","Your handcart"),
                        L("Тележка уже у вас. Разгрузите её перед парковкой. Чтобы снова присоединить, вернитесь к ней пешком.",
                          "You already own a handcart. Unload before parking. Walk back to the parked cart to attach it again."),"truck","fleet",owned.Position);
                if (lesson==Lesson.Offers && view.Retail is {Development.FlexibleRotation:true} shop)
                    return new(L("Товары в лавочке","Your shop"),
                        L($"На первом уровне доступно позиций — {shop.Slots(1)}. Привезите товар и выставьте цену через планшет. Снятый товар остаётся в лавочке и занимает место на складе.",
                          $"Level I has {shop.Slots(1)} listing slots. Deliver the goods and set the price from the tablet. Delisted goods still take up space in the shop."),"market","offers");
                if(scenario.Economy.Industry is {} policy&&lesson is Lesson.Offers or Lesson.Order or Lesson.AutoOrder or Lesson.StopOrders)
                    return new(L("Продажа и спрос","Selling and demand"),
                        L($"Привезите товар в лавочку. Жители покупают с полок. Налог {policy.CommercialRate}% удерживается при оплате. Во вкладке «Спрос» задайте предел цены и запас, в «Обслуживании» проверьте остаток досок.",
                          $"Stock your shop. Residents buy from shelves. Sales tax is {policy.CommercialRate}% at payment. Use Demand for price limits and stock targets. Check planks in Maintenance."),"market","offers");
                if (lesson is Lesson.Offers or Lesson.Order or Lesson.AutoOrder or Lesson.StopOrders)
                    return new(L("Продажа и спрос","Selling and demand"),
                        L("Планшет работает везде. Привезите товар в лавочку и выставьте цену. Выручка поступит при оплате. На вкладке «Спрос» укажите желаемый запас и предел цены. Автозакупка оставит товар у продавца.",
                          "Trade from anywhere. Bring stock to your shop and set a price. Payment is immediate. Under Demand set target and price. Auto-purchases await collection."),"market","offers");
                if (lesson is Lesson.Purchase or Lesson.Delivery or Lesson.Exchange or Lesson.Cart)
                    return new(L("Покупайте из любой точки","Buy anywhere"),
                        L("Откройте «Хозяйство → Покупки». Оплатите товар и откройте «Забрать покупки». Получите его у продавца и доставьте на склад. Тележку или машину после оплаты заберите в автосалоне.",
                          "Open Business → Purchases. Pay and choose Collect purchases. Pick up at the seller and deliver to storage. Collect your cart or vehicle at the dealer."),"market","offers");
                if (lesson is Lesson.Route or Lesson.Trip)
                    return new(L("Настройте маршрут","Plan a route"),
                        L("Назначьте грузовик предприятию. Выберите точки погрузки и выгрузки. Для регулярного пополнения задайте цель в лавочке II уровня и включите повтор по потребностям.",
                          "Assign a truck. Select loading and delivery stops. To restock regularly set a target at a level II shop and repeat by demand."),"truck","fleet");
            }
            if (lesson == Lesson.Offers)
                return new(L("Проверьте цену и выставьте лот","Check the price and list goods"),
                    L("В «Хозяйстве» откройте биржу и справочник цен. Выберите «Моя лавка → Показать на карте». Привезите товар, положите его из рюкзака, укажите количество и цену. Оплата поступит после выдачи.",
                        "Open the exchange and price guide under Business. Choose My stall → Show on map. Bring and deposit goods, set quantity and price, then publish. Payment arrives on collection."),"market","offers");
            if (lesson == Lesson.Purchase)
                return new(L("Купите товар поблизости","Buy locally"),
                    L("В «Лавках игроков» выберите лот, количество и предел цены. После торгов откройте «Забрать покупки». Посмотрите место на карте и заберите товар до срока. Для поставки на склад откройте «Поставки».",
                        "Pick a listing in Player shops and set amount and price limit. After bidding open Collect purchases, locate the stall and collect before the deadline. For incoming stock use Supply contracts."),"market","offers");
        }
        return lesson switch
        {
            Lesson.Move => new(L("Сделайте шаг • WASD или стик", "Move • WASD or joystick"),
                L("Перейдите на соседнюю клетку. Вверху видны деньги и часы. Нажмите на часы для паузы.",
                    "Move to a nearby cell. Your cash and clock are at the top. Tap the clock to pause."), "basics", "map"),
            Lesson.Camera => new(L("Поверните камеру или приблизьте вид", "Zoom or turn the camera"),
                L("Измените масштаб колесом или двумя пальцами. Поверните камеру правой кнопкой мыши или проведите пальцем по миру.",
                    "Zoom using the wheel or pinch. Turn the camera by dragging with the right mouse button or swiping on the world."), "basics", "world"),
            Lesson.Map => new(L("Откройте карту города", "Open the city map"),
                L("Нажмите на здание, чтобы найти вход. На терминале торгуют, в ратуше видны выборы, у автосалона продают технику. Вернитесь крестиком.",
                    "Tap a building to locate its entrance. Trade at the terminal, check elections at town hall and buy vehicles at the dealer. Close with ×."), "map", "map"),
            Lesson.Support => new(L("Посмотрите условия помощи", "Check the grant"),
                business + ". " + L("Специализацию вы выбрали при создании мира. Программа оплатит первый участок и стройку по этой отрасли. Участие добровольное.",
                    "You chose a specialty when creating this world. The grant funds your first parcel and construction in that industry. It is optional."), "land", "program"),
            Lesson.Parcel => new(L("Купите первый участок", "Buy your first parcel"),
                L("Следуйте по пути до отмеченной клетки. Проверьте границы и цену, затем подтвердите покупку. Бронь лишь временно удерживает землю.",
                    "Follow the route to the marked cell. Check the boundary and price before buying. A reservation only holds the land temporarily."), "land", "starter"),
            Lesson.Materials => new(L("Получите материалы", "Collect your materials"),
                L("На терминале заберите поставку программы. Затем откройте перенос и загрузите стройматериалы в рюкзак. Повторите рейс, если всё не помещается.",
                    "Claim your grant supplies at the terminal. Open transfer and load building materials into your pack. Make several trips if needed."), "storage", "route", terminal),
            Lesson.Build => new(L("Постройте предприятие", "Build your business"),
                business + ". " + L("Выгрузите стройматериалы на строительную клетку. Откройте участок и начните стройку. Снимите паузу, чтобы работы шли.",
                    "Unload building materials onto the construction cell. Open the plot and start building. Resume time for construction to proceed."), "land", "starter"),
            Lesson.Card => new(L("Откройте предприятие", "Open your business"),
                business + ". " + L("В карточке проверьте рецепт, запасы и расходы. Подойдите к зданию для действий на месте.",
                    "Check the recipe, stock and costs on the business card. Walk up to the building for local actions."), "holdings", "plant", building?.Position),
            Lesson.Enable => new(L("Включите производство", "Enable production"), Recipe() +
                L("Проверьте входной склад и место на выходе. Подтвердите запуск и включите ход времени.",
                    "Check inputs and output space. Confirm the start and run time."), "production", "plant", building?.Position),
            Lesson.Staff => new(L("Дождитесь найма", "Wait for hiring"), Staff() +
                L("Найм идёт постепенно. Работников привлекает ставка за 100 рабочих тиков. Если поднять её, расходы вырастут после задержки.",
                    "Hiring takes time. Pay per 100 working ticks attracts workers. A raise adds costs after a delay."), "workers", "plant", building?.Position),
            Lesson.Batch => new(L("Выпустите первую партию", "Complete a batch"), Recipe() + Staff() +
                L("До окончания работы продукция недоступна. При простое проверьте сырьё, оплату и место для готовых товаров.",
                    "Goods are unavailable until the batch finishes. If idle, check inputs, payroll and free space for goods."), "problems", "plant", building?.Position),
            Lesson.Cargo => new(L("Заберите продукцию", "Collect finished goods"), Recipe() +
                L("У цеха откройте перенос. Загрузите готовый товар с выхода в рюкзак. Подождите окончания погрузки.",
                    "Open transfer at the workshop. Move products from output storage into your pack. Wait until loading finishes."), "storage", "plant", building?.Position),
            Lesson.Exchange => new(L("Найдите покупателя", "Find a buyer"),
                L("На терминале откройте биржу. Сверьте товар, остаток заказа, цену за единицу и срок.",
                    "Open the exchange at the terminal. Check the item, remaining demand, unit price and deadline."), "exchange", "terminal", terminal),
            Lesson.Sale => new(L("Продайте продукцию", "Sell your goods"),
                L("Подайте заявку и дождитесь расчёта. Если заказа нет, проверьте выкуп программы или дождитесь спроса. Из выручки вычтите сырьё, оплату труда, энергию и доставку, чтобы оценить прибыль.",
                    "Submit a sale and await settlement. If there is no order, check the grant buyback or wait for demand. Deduct inputs, pay, energy and delivery from revenue to estimate profit."), "exchange", "terminal", terminal),
            Lesson.Gather => Gather(),
            Lesson.Refill => new(L("Пополните входной склад", "Refill input storage"), Recipe() +
                L("В «Пополнить сырьё» укажите число партий. Кнопка «Вписать недостающее» учитывает склад, заявки и договоры. Перенесите сырьё на вход до следующего выпуска.",
                    "Choose batches in Restock inputs. Set amount accounts for stock, orders and contracts. Move materials to input storage before the next batch."), "storage", "plant", building?.Position),
            Lesson.Cart => new(L("Попробуйте тележку", "Try a handcart"), view.Economy?.EnterpriseSupply is { CartEnabled: true } cart
                ? L($"Цена {Money(cart.CartPriceMinor)}, объём {cart.CartCapacity}. Купите её у автосалона только при частых рейсах. Для парковки разгрузите всё.",
                    $"Price {Money(cart.CartPriceMinor)}, volume {cart.CartCapacity}. Buy at the dealer only for frequent trips. Unload before parking.")
                : L("Тележки недоступны в этой партии.", "Handcarts are unavailable in this world."), "dealership", "dealer", view.Fleet?.Dealer),
            Lesson.AutoOrder => new(L("Настройте регулярные заявки", "Set up recurring requests"), Recipe() +
                L("Проверьте, что лавка открыта. В карточке цеха откройте «Пополнить сырьё». Выберите товар, запас в партиях, цену с доставкой и сумму, которую нужно оставить. В разделе «Регулярное снабжение» проверьте расходы и подтвердите. Для заявок нужен включённый цех.",
                    "Check that your shop is open. Open Restock inputs at the workshop. Choose inputs, batches, delivered price and cash to keep. Review spending and confirm under Recurring supply. Requests require an enabled workshop."), "logistics", "plant", building?.Position),
            Lesson.StopOrders => new(L("Отключите регулярные заявки", "Turn off recurring requests"),
                L("Откройте «Пополнить сырьё» и выберите товар с автозаказом. Для изменения условий подтвердите новые лимиты. Чтобы остановить повтор, нажмите «Отключить и снять заявку». Договорённости с поставщиками останутся в силе.",
                    "Open Restock inputs and select a recurring item. To edit, confirm new limits. To stop repeat orders, press Disable and withdraw request. Existing contracts stay in effect."), "logistics", "plant", building?.Position),
            Lesson.Offers => new(L("Сравните предложения", "Compare offers"),
                L("Сравните «Лавки игроков» и «Импорт» на бирже. Учитывайте доступное количество и стоимость самовывоза. Если у столицы пусто, найдите местный лот или закажите доставку из карточки цеха. Пересмотр запасов не гарантирует поставку.",
                    "Compare Player shops with Import on the exchange. Include quantity and collection costs. If the capital is out of stock, bid locally or request delivery at the workshop. A stock review does not promise a shipment."), "market", "offers", terminal),
            Lesson.Purchase => new(L("Купите материалы", "Buy materials"),
                L("Для участия в торгах нужна лавка. Укажите количество и предельную цену. На терминале можно купить импорт по действующей цене. Купленное заберите там, где указано в сделке.",
                    "Build a shop to bid. Set the quantity and price limit. Buy imports at the current price at the terminal. Collect purchases at the location shown."), "market", "terminal", terminal),
            Lesson.Order => new(L("Создайте заявку", "Post a buy order"),
                L("В переговорах откройте «Договоры и поддержка» → «Опубликовать закупку». Проверьте цену, количество, склад и резерв денег. Поставка зависит от продавца.",
                    "In Negotiations, open Contracts & support → Publish a buy offer. Check price, quantity, destination and held funds. Delivery depends on finding a supplier."), "market", "negotiations"),
            Lesson.Delivery => new(L("Проверьте получение", "Check receipt"),
                L("Заберите оплаченную покупку в лавке до срока или проверьте приём поставки по договору. Для платной перевозки в «Хозяйство → Доставка» выберите машину и склады. Рассчитайте стоимость, проверьте остаток денег и подтвердите заказ.",
                    "Collect your purchase at the shop in time or check receipt of contract goods. For a paid carrier, select a vehicle and warehouses under My business → Delivery. Calculate the price, check remaining funds and confirm the request."), "services", "purchases"),
            Lesson.Fleet => new(L("Сравните технику", "Compare vehicles"),
                L("Откройте автопарк. Сравните цену и вместимость с числом ваших рейсов. Оставьте деньги на зарплаты и сборы.",
                    "Open your fleet. Compare price and capacity with your trip count. Leave money for payroll and tolls."), "dealership", "fleet"),
            Lesson.Machine => new(L("Выберите технику", "Choose equipment"),
                L("Грузовик перевозит товар, добывающая машина освобождает время владельца. Покупайте только при устойчивом спросе.",
                    "A truck moves goods. An extractor frees your time. Buy only if demand is steady."), "dealership", "dealer", view.Fleet?.Dealer),
            Lesson.Place => new(L("Разместите машину", "Deploy machinery"),
                L("Подведите добывающую машину к совместимому ресурсу, разверните и включите. Проверьте права, работников и место на складе.",
                    "Move an extractor to a compatible resource, deploy it and enable work. Check access rights, staff and storage."), "harvest", "fleet"),
            Lesson.Route => new(L("Назначьте маршрут", "Assign a route"),
                L("Для своего маршрута привезите пустой грузовик к цеху и выйдите. Назначьте машину, груз, источник и получателя. Включите нужное направление.",
                    "Drive an empty truck to your workshop and get out. Assign truck, cargo, source and destination. Enable the direction you need."), "logistics", "plant", building?.Position),
            Lesson.Trip => new(L("Проверьте рейс", "Check the trip"),
                L("Убедитесь в фактической выгрузке. Сравните оплату экипажа, погрузку и сборы с ценой перевезённого товара.",
                    "Confirm unloading. Compare crew pay, handling and tolls with the value of the cargo."), "logistics", "fleet"),
            Lesson.RoadUpgrade => new(L("Улучшите дорогу", "Upgrade a road"),
                L("Выберите клетку на карте. Грунтовку и старую дорогу можно улучшить до дороги I. Старая дорога быстрее грунтовки. Сравните лимит с машиной. На частых дальних рейсах экономия времени растёт. Загрузите указанные материалы в Тракт-Д1. В автопарке выберите «Строить дорогу», укажите участок и завершите улучшение.",
                    "Select a map cell. Old road is faster than dirt. Both can upgrade to Road I. Compare the limit with your truck. Frequent long trips save more time. Load the listed materials into a Trakt-D1 and choose Build road in your fleet. Select a cell and finish an upgrade."), "map", "map"),
            Lesson.Experience => new(L("Получите опыт отрасли", "Earn industry XP"), Experience() +
                L("Выпускайте товары и выполняйте задания. Опыт открывает возможности всей отрасли.", "Produce goods and complete quests to unlock options across your industry."), "expansion", "quests"),
            Lesson.Expansion => new(L("Расширьте предприятие", "Expand a business"), Experience() +
                L("Перед оплатой оцените прибыль от дополнительных партий. Если цех ждёт сырьё, сначала наладьте подвоз. Привезите материалы и завершите работы для расширения.", "Estimate the margin on extra batches before you pay. Fix any material shortage first. Bring the required goods and finish active jobs to expand."), "expansion", "plant", building?.Position),
            Lesson.Line => new(L("Оснастите вторую линию", "Equip a second line"),
                L("Расширение даёт место. Для нового цеха нужны отдельное оснащение и работники. Контролируйте общий запас сырья.",
                    "Expansion opens space. A new line needs separate equipment and workers. Watch shared inputs."), "expansion", "plant", building?.Position),
            Lesson.Technology => new(L("Обновите технологию", "Upgrade technology"),
                L("Сравните версии рецепта. Завершите партию, выключите цех и подготовьте материалы для модернизации.",
                    "Compare recipe versions. Finish the batch, disable the workshop and gather upgrade materials."), "expansion", "plant", building?.Position),
            Lesson.City => new(L("Откройте раздел города", "Open the city section"),
                (view.City is { } city ? L($"Жителей {city.Population}, без работы {city.Unemployed}, в казне {Money(city.MunicipalMinor)}. ",
                    $"Population {city.Population}, unemployed {city.Unemployed}, treasury {Money(city.MunicipalMinor)}. ") : "") +
                L("Сравните ставки конкурентов и потребности жителей. Для победы в игре нужно выиграть выборы.", "Compare competitors’ pay and residents’ needs. Win the election to win the game."), "city", "city"),
            Lesson.ResidentSale => new(L("Продайте товар жителям", "Sell to residents"),
                L("Проверьте спрос и бюджет в разделе «Город». Привезите на терминал товар из списка. Откройте на бирже «Городу» и продайте жителям. Похожая еда заменяет другую, поэтому количество может уменьшиться до расчёта.",
                    "Check demand and budget under City. Bring listed goods to the terminal. Open City orders at the exchange and sell to residents. Similar foods can substitute for each other. Demand can shrink before payment."), "city", "citygoods", terminal),
            Lesson.FoodAid => new(L("Выполните заказ продовольствия", "Fill a food aid order"),
                L("На терминале откройте «Биржа → Городу». Для строки «Помощь города» нужны продовольствие в рюкзаке и действующая заявка. Выберите количество и подтвердите продажу. Если спрос закрыт или деньги закончились, вернитесь позже. Шаг засчитывается после оплаты из казны.",
                    "At the terminal open Exchange → City orders. City food aid requires a live order and food in your pack. Choose an amount and confirm. If demand is covered or funds run out, return later. This step requires an actual treasury payment."), "city", "citygoods", terminal),
            Lesson.Vote => new(L("Примите участие в выборах", "Take part in elections"),
                L("При голосовании выберите кандидата. Учитывается ваш блок с работниками и исполненные договоры поддержки. Для победы нужно больше половины голосов.",
                    "Choose a candidate when voting opens. Your block includes employees and honors fulfilled support agreements. Winning requires more than half of the vote."), "politics", "city"),
            _ => throw new ArgumentOutOfRangeException(nameof(lesson))
        };
    }
}
