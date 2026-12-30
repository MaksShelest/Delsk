"""Подмножество экспорта, используемое при сверке производства и кошельков."""
import json


def read_diagnostics(run, end):
    # На длинных горизонтах списки маршрутов, сделок и снимков доступности
    # велики. Пропускаем их записи в процессе разбора, не меняя исходные файлы.
    def keep(row):
        if 'outputFreeVolume' in row and 'machines' in row and 'directInTransit' in row:
            return None
        if 'driverShortage' in row and 'emptyCapacityDistance' in row:
            return None
        if 'from' in row and 'to' in row and 'minor' in row and 'entries' in row:
            return None
        if 'tick' in row and 'city' in row and 'assets' in row and 'market' in row:
            city = row['city']
            if row['tick'] % 10000 and row['tick'] != end:
                data = city['data']
                # Внутри интервала нужны только баланс и движения кошельков.
                city['data'] = dict(expired=data['expired'], wallet=data['wallet'],
                                    spend=data['spend'], facts=dict(durablePaid=data['facts']['durablePaid']),
                                    living={k: data['living'][k] for k in ('savings', 'allocated')})
            return dict(tick=row['tick'], city=city)
        return row

    with (run / 'economy-diagnostics.json').open(encoding='utf-8-sig') as source:
        diag = json.load(source, object_hook=keep)
    assert diag['tick'] == end
    return dict(tick=end, stateHash=diag['stateHash'], industrial=dict(windows=diag['industrial']['windows']),
                experiment={k: diag['experiment'][k] for k in ('owners', 'production')},
                community=diag['community'], units=diag['units'])
