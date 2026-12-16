"""Диаграммы для отчёта. Вход — проверенные таблицы, зависимости — только Python."""
from pathlib import Path
from statistics import mean
from xml.sax.saxutils import escape
import csv

HERE = Path(__file__).resolve().parent
INK='#152f40'
SUB='#476272'
MUTED='#dae4e9'
BLUE='#216c91'
TEAL='#137557'
OCHRE='#b05a1d'
PAPER='#fafcfd'


def number(val, decimals=1):
    return ('{:,.%df}' % decimals).format(val).replace(',',' ').replace('.',',')


class Figure:
    def __init__(self,title,subtitle,height):
        self.items=[f'<svg xmlns="http://www.w3.org/2000/svg" width="1040" height="{height}" viewBox="0 0 1040 {height}">',
                    '<title>'+escape(title)+'</title>','<desc>'+escape(subtitle)+'</desc>']
        self.bar(0,0,1040,height,PAPER)
        self.text(38,48,title,30,INK,bold=True)
        self.text(39,81,subtitle,18,SUB)

    def bar(self,x,y,w,h,fill):
        self.items.append(f'<rect x="{x:.2f}" y="{y:.2f}" width="{w:.2f}" height="{h:.2f}" fill="{fill}"/>')

    def text(self,x,y,t,size=17,color=INK,anchor='start',bold=False):
        self.items.append(f'<text x="{x:.2f}" y="{y:.2f}" font-family="DejaVu Sans, sans-serif" font-size="{size}" '
                          f'font-weight="{700 if bold else 400}" text-anchor="{anchor}" fill="{color}">{escape(str(t))}</text>')

    def write(self,name):
        (HERE/(name+'.svg')).write_text('\n'.join(self.items+['</svg>'])+'\n',encoding='utf-8')


def cities(rows):
    groups=[[r for r in rows if r['run'].startswith(k) and r['run'][1:].isdigit()] for k in ('D','V')]
    if not all(groups):
        return
    f=Figure('Загрузка линий и фактическая занятость','Длинный тракт v3  ·  3 Medium  ·  первые 10 000 тиков  ·  доли в процентах',
             278+35*sum(map(len,groups)))
    y=128
    for i,group in enumerate(groups):
        f.text(38,y,['Основные','Проверка'][i],18,INK,bold=True)
        for x,key,label,goal,color in [(190,'busy','Линии',30,BLUE),(624,'employment','Работники',25,TEAL)]:
            f.text(x,y,label+'   '+number(mean(float(r[key]) for r in group))+'%',17,color,bold=True)
            f.text(x+goal*10,y,number(goal,0)+'%',15,SUB,'middle')
            for n,row in enumerate(sorted(group,key=lambda r:-float(r['busy']))):
                at=y+31+35*n
                if key=='busy':
                    f.text(39,at+5,'№ '+row['seed'],17,INK)
                w=float(row[key])*10
                f.bar(x,at-8,320,16,MUTED)
                f.bar(x,at-8,w,16,color)
                f.text(x+377,at+6,number(w/10),17,INK,'end')
            f.bar(x+goal*10-1,y+15,2,len(group)*35-3,OCHRE)
        y+=35*len(group)+52
    f.text(39,y-4,'Вертикальные отметки показывают цель. Рядом с заголовками — средние по группе.',16,SUB)
    f.write('cities')


def growth(rows):
    series=sorted([r for r in rows if r['run']=='D42' or r['run'].startswith('D42-')],key=lambda r:int(r['ticks']))
    f=Figure('Выпуск и загрузка предприятий города','Город № 42  ·  3 Medium  ·  последовательные окна по 10 000 тиков',458)
    prior={}
    values=[]
    for row in series:
        def diff(k):
            return int(row[k])-int(prior.get(k,'0'))
        values.append([diff('batches'),diff('lineTicks')/10000,100*diff('advancedTicks')/diff('lineTicks'),
                       diff('internalSalesMinor')/100])
        prior=row
    for i,(label,color) in enumerate([('Выпущено партий',BLUE),('Линий в среднем',SUB),
                                     ('Загрузка линий, %',TEAL),('B2B, монеты',OCHRE)]):
        y=127+i*64
        f.text(38,y+16,label,17,INK,bold=True)
        for j,point in enumerate(values):
            x=265+j*149
            f.text(x,y+15,number(point[i],0 if i==0 else 2),19,color,bold=True)
            f.bar(x,y+25,118,9,MUTED)
            f.bar(x,y+25,118*point[i]/max(1,max(v[i] for v in values)),9,color)
            if i==3:
                f.text(x,y+70,str(j*10)+'–'+str((j+1)*10)+' тыс.',16,SUB)
    f.text(38,430,'Длина полосы сопоставима внутри одной строки. Учитываются все оснащённые линии.',16,SUB)
    f.write('growth')



def differences(rows):
    by_id={r['run']:r for r in rows}
    pairs=[]
    for r in sorted(rows,key=lambda a:int(a['seed'])):
        if r['run'][0] not in 'DV' or not r['run'][1:].isdigit():
            continue
        old='P'+r['seed']
        new=('repeat' if r['seed']=='42' else 'Z'+r['seed']) if r['run'][0]=='D' else r['run']
        if old in by_id and new in by_id:
            pairs.append((r['run'],by_id[old],by_id[new]))
    if not pairs:
        return
    f=Figure('Что изменилось на тех же стартах','1.3 относительно 1.2  ·  Длинный тракт v3  ·  3 Medium  ·  10 000 тиков',235+33*len(pairs))
    f.text(38,134,'Город',17,INK,bold=True)
    for x,label,key,scale in [(317,'Загрузка, п. п.','busy',46),(790,'Продажи продукции, монеты','productSalesMinor',0.00087)]:
        f.text(x,134,label,17,INK,'middle',True)
        f.bar(x-1,151,2,33*len(pairs)+14,SUB)
        for i,(name,old,new) in enumerate(pairs):
            y=169+i*33+(14 if name.startswith('V') else 0)
            if x==317:
                f.text(38,y+5,name,17,INK)
                if i and pairs[i-1][0][0]!=name[0]:
                    f.bar(38,y-24,963,1,MUTED)
            value=float(new[key])-float(old[key])
            w=value*scale
            mark=TEAL if value>=0 else OCHRE
            f.bar(min(x,x+w),y-7,abs(w),14,mark)
            if key.endswith('Minor'):
                value/=100
            f.text(x+w-10 if w<0 else x+w+10,y+5,('+' if w>=0 else '−')+number(abs(value),0 if key.endswith('Minor') else 2),
                   16,mark,'end' if w<0 else 'start')
    f.text(38,207+33*len(pairs),'D — основные города. V — независимая проверка. В каждой колонке своя шкала, в центре ноль.',16,SUB)
    f.write('pairs')

if __name__=='__main__':
    with (HERE/'worlds.csv').open(encoding='utf-8') as file:
        data=list(csv.DictReader(file))
    cities(data)
    growth(data)
    differences(data)
