"""Сопоставление завершённых периодов O42 и G42 по исходным величинам."""
import argparse
import csv
from math import ceil
from pathlib import Path
from xml.sax.saxutils import escape


def draw(path, dest):
    with path.open(encoding='utf-8-sig') as source:
        rows=list(csv.DictReader(source))
    worlds=['O42','G42']
    colors=['#8c5534','#006d73']
    records={w:sorted((r for r in rows if r['world']==w),key=lambda r:int(r['end'])) for w in worlds}
    for group in records.values():
        assert [int(r['end']) for r in group]==list(range(10000,70001,10000))
    svg=['<svg xmlns="http://www.w3.org/2000/svg" width="1160" height="876" viewBox="0 0 1160 876" role="img">',
         '<title>V12 и V13 в семи последовательных периодах по 10 000 тиков</title>',
         '<rect width="1160" height="876" fill="#fafaf8"/>',
         '<g font-family="DejaVu Sans, Arial, sans-serif" fill="#192c38">']

    def label(x,y,s,size=14,color='#192c38',align='start',weight=400):
        svg.append(f'<text x="{x}" y="{y}" text-anchor="{align}" font-size="{size}" '
                   f'font-weight="{weight}" fill="{color}">{escape(str(s))}</text>')

    def line(x1,y1,x2,y2,stroke,width=1,dash=False):
        pattern=' stroke-dasharray="7 4"' if dash else ''
        svg.append(f'<line x1="{x1}" x2="{x2}" y1="{y1}" y2="{y2}" stroke="{stroke}" '
                   f'stroke-width="{width}"{pattern}/>')

    def fmt(value,precision=0):
        return f'{value:,.{precision}f}'.replace(',',' ').replace('.',',')

    label(26,42,'Городская экономика за 70 000 тиков',27,weight=700)
    label(26,71,'Seed 42  ·  11 предпринимателей  ·  220 жителей  ·  экономика 1.17 P4',16,'#52656e')
    for i,w in enumerate(worlds):
        x=789+177*i
        line(x,44,x+48,44,colors[i],4,i==0)
        label(x+59,49,['V12 · O42','V13 · G42'][i],16,colors[i],weight=700)

    plots=[('paid','Оплаченный оборот, монеты',10000),('b2b','Торговля B2B, монеты',1000),
           ('units','Выпуск, шт.',2000),('loadPct','Загрузка производств, %',5),
           ('travelPct','Время владельца в пути, %',20),('operating','Поток до вложений, монеты',3000)]
    for p,(key,title,step) in enumerate(plots):
        x,y=26+(p%2)*570,107+(p//2)*236
        label(x,y,title,17,weight=700)
        values=[[float(r[key]) for r in records[w]] for w in worlds]
        all_values=sum(values,[])
        assert min(all_values)>=0
        high=ceil(max(all_values)/step)*step
        for n in range(3):
            y1=y+28+70*n
            line(x+70,y1,x+425,y1,'#cbd5d6')
            label(x+62,y1+5,fmt(high*(2-n)/2,1 if high%2 else 0),13,'#52656e','end')
        for j in range(7):
            label(x+70+59*j,y+189,(j+1)*10,13,'#52656e','middle')
        for i,series in enumerate(values):
            pts=[(x+70+59*j,round(y+168-140*v/high,1)) for j,v in enumerate(series)]
            for a,b in zip(pts,pts[1:]):
                line(*a,*b,colors[i],3,i==0)
            for x1,y1 in pts:
                svg.append(f'<circle cx="{x1}" cy="{y1}" r="4" fill="{colors[i]}"/>')
            label(x+451,y+87+25*i,fmt(series[-1],1 if key.endswith('Pct') else 0),17,colors[i],weight=700)
        label(x+451,y+60,'60–70',13,'#52656e')
    line(26,797,1134,797,'#cbd5d6')
    label(26,824,'Точки показывают отдельные периоды по 10 000 тиков. На оси времени указан конец периода в тысячах тиков.',15)
    label(26,849,'Справа приведены значения за последний период. Источник данных — data/periods.csv.',15,'#52656e')
    dest.write_text('\n'.join(svg+['</g></svg>','']),encoding='utf-8')


if __name__=='__main__':
    p=argparse.ArgumentParser()
    p.add_argument('csv',type=Path)
    p.add_argument('svg',type=Path)
    a=p.parse_args()
    draw(a.csv,a.svg)
