"""Реплики формирует тот же код, что и журнал лаборатории."""
from pathlib import Path
import json
import sys
from study import DOC
sys.path.insert(0,'scripts')
from research_commerce import dialogue, project, summarize, coin, INDUSTRY

root=Path(sys.argv[1])
examples = [('C42',1005000000001,'Мука с пересмотром цены'),
            ('C42',1001000000001,'Отказ в продаже камня'),
            ('D42',1002000000001,'Первая поставка медной руды'),
            ('D42',1002000000004,'Повторная поставка тем же партнёрам'),
            ('D41719',1001000000013,'Часть заказа к сроку')]
lines=['# Пять обсуждений в сравнительной серии','',
       'Реплики восстановлены из структурированных действий и событий. Источник — commerce.jsonl соответствующего мира. '
       'Номера участников локальны для мира. Отрасль взята по стартовой специализации. '
       'Остаток относится к открытой полке в момент подачи заявки. Монеты приведены с двумя знаками после запятой.']
for key,number,title in examples:
    with (root/key/'run/commerce.jsonl').open() as f:
        data=summarize(map(project,map(json.loads,f)))
    t=next(t for t in data['talks'] if t['id']==number)
    lines+=['','## '+title,'',
        f"{key}, запрос {number}. Покупатель №{t['buyer']} ({INDUSTRY[t['destinationIndustry']]}), "
        f"поставщик №{t['seller']} ({INDUSTRY[t['source']]}). На полке {t['shelf']} ед.",'']
    for p in dialogue(t):
        speaker='№'+str(p['actor']) if p['actor'] else 'Мир'
        lines.append(f"* t{p['tick']} · {speaker} · {p['text']}")
    if t['contract']:
        lines+=['',f"Договор {t['contract']}. Передано {t['delivered']} из {t['units']}. "
                f"Оплата {coin(t['paidMinor'])}, налог {coin(t['taxMinor'])}, штраф {coin(t['fineMinor'])}. "
                f"У продавца до вычета затрат на товар и рейс осталось {coin(t['resultMinor'])} мон."]
    else:
        lines+=['','Договора, передачи и оплаты нет.']
(DOC/'NEGOTIATION_EXAMPLES.md').write_text('\n'.join(lines)+'\n')
