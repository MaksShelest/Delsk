"""Как интерпретировать уже измеренные состояния Core в карточке и в Markdown."""
from collections import Counter

# Десять обычных интервалов между экономическими срезами. Только фильтр длинного списка.
IDLE_WINDOW = 300

REASONS = {
    'Moving': 'в пути', 'Starting': 'начало движения', 'Idle': 'без активного маршрута',
    'TrafficWaiting': 'занят следующий участок', 'MutualWait': 'взаимное ожидание',
    'Blocked': 'нет продвижения', 'Yielding': 'уступает дорогу', 'RepeatedReplan': 'повторный поиск пути',
    'NoPath': 'нет безопасного пути', 'Parked': 'стоянка', 'Ready': 'готовность к работе',
    'NoBoxes': 'нет коробок', 'NoInputs': 'не хватает сырья', 'NoStock': 'не хватает материалов',
    'NoOutputSpace': 'нет места для выпуска', 'DestinationOverflow': 'склад переполнен',
    'NoStaff': 'нет персонала', 'BelowMinimumCrew': 'не хватает рабочих',
    'NoMoney': 'не хватает денег', 'UserPaused': 'работа приостановлена владельцем',
    'Working': 'идёт работа', 'NoDestination': 'нет назначения', 'ResourceDepleted': 'истощено сырьё',
    'EquipmentPacked': 'техника в транспортном положении', 'PersonalMode': 'ручное управление',
    'IndustryTechnologyRequired': 'не хватает опыта отрасли', 'LandNotOwned': 'не вся земля куплена',
    'ProductionNotSafe': 'сначала остановить цехи и завершить работы',
    'ConstructionInProgress': 'идёт строительство', 'StorageBusy': 'занят склад',
    'GroundNotEmpty': 'занята площадка', 'PreparingDemolition': 'подготовка к сносу',
    'DeliveryServiceCommitment': 'есть обязательство по перевозке',
    'Pedestrian': 'пешеход', 'Vehicle': 'машина', 'Terrain': 'препятствие', 'RoadWorks': 'дорожные работы',
    'Dealer': 'техника автосалона',
    'InputInTransit': 'сырьё уже в пути', 'CarrierMissing': 'для подвоза нет персонала',
    'CarrierBlocked': 'перевозчик задержан', 'MachineFull': 'накопитель машины заполнен',
    'OwnerHarvesting': 'владелец добывает сырьё', 'OwnerOccupied': 'владелец занят другой задачей',
    'InputsElsewhere': 'сырьё в другом хранилище', 'InputUnavailable': 'сырьё недоступно',
    'NoCapitalOrder': 'склад заполнен, нет заказа столицы или договора',
    'WageBelowMarket': 'другой наниматель предлагает больше', 'AwaitingPickup': 'товар ожидает вывоза',
    'NoPaidOffer': 'нет оплачиваемой работы',
}


def reason(code):
    return REASONS.get(code, code or 'причина не записана')


def participant(actor):
    return 'Участник 1' if actor == 1 else f'NPC №{actor}'


def subject(item):
    owner = participant(item['owner'])
    return owner if item['kind'] == 'Pedestrian' else owner + ' · машина №' + str(item['id'])


def cell(position):
    return f"({position['x']}, {position['z']})"


def motion_text(item):
    if not item:
        return None
    label = reason(item.get('reason'))
    if item.get('target'):
        label += f" · {cell(item['position'])} → {cell(item['target'])}"
    if item.get('waitTicks'):
        label += f" · ожидает {item['waitTicks']} тиков"
        if item.get('threshold'):
            label += f" (порог {item['threshold']})"
        stalled = item.get('waitSinceProgress')
        if type(stalled) is int and stalled > item['waitTicks']:
            label += f" · суммарное ожидание без продвижения {stalled} тиков"
        if item.get('lastProgress'):
            label += f" · последнее продвижение t{item['lastProgress']}"
        if item.get('blockerKind'):
            label += ' · впереди ' + reason(item['blockerKind'])
            if item.get('blockerId'):
                label += ' №' + str(item['blockerId'])
        if item.get('episodeAttempts') is not None:
            label += f" · попыток перестроения за эпизод {item['episodeAttempts']}"
    return label


def expansion_text(quote):
    blockers = ', '.join(map(reason, quote['blockers'])) or 'Core не выявил препятствий'
    return f"{quote['currentLevel']} → {quote['targetLevel']} · {blockers}"


def matching_diagnostics(summary, diagnostic):
    if (not isinstance(diagnostic, dict) or diagnostic.get('version') != 1 or not summary.get('stateHash')
            or diagnostic.get('tick') != summary.get('tick') or diagnostic.get('stateHash') != summary['stateHash']):
        return {}
    movement = diagnostic.get('movement')
    if movement is not None and (not isinstance(movement, dict) or movement.get('tick') != summary.get('tick')
                                 or not isinstance(movement.get('objects'), list)):
        return {}
    for row in (movement or {}).get('objects', []):
        counts = ('id', 'owner', 'maxWait', 'conflicts', 'cycles', 'resolved', 'longWait')
        if (not isinstance(row, dict) or row.get('kind') not in ('Pedestrian', 'Vehicle')
                or not all(type(row.get(key)) is int for key in counts)):
            return {}
        if row.get('target') and not all(isinstance(row.get(key), dict) and {'x', 'z'} <= row[key].keys()
                                         for key in ('position', 'target')):
            return {}
        if row['maxWait'] and not {'worstTick', 'worstReason'} <= row.keys():
            return {}
    return diagnostic


def simulation_health(summary, diagnostic, progress, *, status=None, roads=None):
    """Циклы считаются по объектам. Участники одного цикла не являются независимыми пробками."""
    status = status or summary.get('status') or progress.get('status')
    alerts, limits, routes, delays, downtime, expansion = [], [], [], [], [], []
    diag = matching_diagnostics(summary, diagnostic)
    movement = diag.get('movement') or {}
    tick = summary.get('tick')
    measured = movement.get('tick') == tick and isinstance(movement.get('objects'), list)
    objects = movement['objects'] if measured else []
    pending = status in ('running', 'paused', 'exporting', 'checkpointing', 'waiting-model', 'model-preflight')
    if not measured:
        limits.append('Итоговые счётчики будут доступны после выгрузки при обычной и подробной записи.'
                      if pending else 'Нет сопоставимой записи движения. Длительность и разрешение конфликтов не оценены.')
        for item in (roads or {}).get('traffic') or []:
            if item.get('reason') == 'TrafficWaiting' and item.get('waitingSince') is not None:
                delays.append(f"Машина №{item['vehicleId']} · в итоговом снимке ожидание с t{item['waitingSince']}.")
    if diag.get('motionStart'):
        limits.append(f"Прогресс движения измерен только после t{diag['motionStart']}.")
    if progress.get('checkpointWarning'):
        limits.append('Предупреждение при восстановлении или сохранении · ' + str(progress['checkpointWarning']))
    if not pending and status not in ('completed', 'succeeded'):
        limits.append('Успешное завершение попытки не подтверждено.')
    counts = None
    warning = risk = False
    if measured:
        counts = {key: sum(item[key] for item in objects) for key in ('conflicts', 'cycles', 'resolved', 'longWait')}
        counts['unfinished'] = sum(bool(item.get('target')) for item in objects)
        for item in sorted(objects, key=lambda x: -x['maxWait']):
            title = subject(item)
            if item.get('target'):
                routes.append(title + ' · ' + motion_text(item))
            if item.get('warning'):
                risk = True
                alerts.append(title + ' · длительное ожидание · ' + motion_text(item))
            elif item['longWait']:
                warning = True
                alerts.append(f"{title} · длительных ожиданий за прогон {item['longWait']}. Сейчас · {motion_text(item)}.")
            if item['maxWait'] and (len(delays) < 3 or item['cycles']):
                delays.append(f"{title} · до {item['maxWait']} тиков к t{item['worstTick']} "
                              f"({reason(item['worstReason'])}) · участий во взаимном ожидании {item['cycles']} "
                              f"· возобновлений движения {item['resolved']}.")
    for unit in diag.get('units', []):
        idle = unit.get('idle') or {}
        machine = unit.get('kind') == 'equipment'
        label = 'машина' if machine else 'цех'
        title = f"{participant(unit['actor'])} · {label} №{unit['id']}"
        if machine and idle.get('longestNoSpace', 0) >= IDLE_WINDOW:
            downtime.append(f"{title} · нет места в накопителе до {idle['longestNoSpace']} тиков подряд "
                            f"· сейчас {idle['noSpace']} тиков.")
        elif idle.get('longest', 0) >= IDLE_WINDOW:
            downtime.append(f"{title} · без продвижения до {idle['longest']} тиков подряд "
                            f"· сейчас {idle['current']} тиков · {reason(unit.get('reason'))}.")
        causes = Counter(idle.get('byReason') or {}).most_common(2)
        if causes:
            downtime.append(title + ' · основные причины простоя, тиков за прогон · ' +
                            ', '.join(f'{reason(code)} {value}' for code, value in causes) + '.')
    for row in diag.get('expansionQuotes') or []:
        quote = row['quote']
        expansion.append(f"{participant(row['actor'])} · предприятие №{quote['building']['value']} · " + expansion_text(quote))
    quality = 'risk' if risk else 'warning' if warning else 'pending' if pending else 'limited' if limits else 'complete'
    title = dict(risk='Есть риск искажения экономических результатов', warning='Есть предупреждения о движении',
                 limited='Есть технические ограничения', complete='Завершено штатно', pending='Промежуточный снимок')[quality]
    overview = None
    if counts:
        overview = (f"Эпизодов ожидания по объектам {counts['conflicts']}, из них длительных {counts['longWait']}. "
                    f"Возобновлений движения после задержки {counts['resolved']}. Участий во взаимном ожидании "
                    f"{counts['cycles']}. Незавершённых маршрутов {counts['unfinished']}.")
    return dict(quality=quality, title=title, counts=counts, overview=overview, alerts=alerts, limits=limits,
                delays=delays, routes=routes, downtime=downtime, expansion=expansion,
                note='Незаконченный маршрут и хозяйственный простой сами по себе не доказывают зависание.' +
                     (' Условия расширения проверены на последнем тике.' if expansion else ''))
