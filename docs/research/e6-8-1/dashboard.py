"""Автономная сводка. Читает только опубликованные таблицы, сеть не требуется."""
from pathlib import Path
import json,sys
from tables import DATA, LABELS, read_csv

PAGE="""<!doctype html>
<html lang="ru"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<title>DELSK · Исследование V10</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#f4f3ec;color:#162d2c;font:16px/1.5 system-ui,sans-serif;font-variant-numeric:tabular-nums}
main{width:min(1200px,96%);margin:0 auto 60px}header{background:#123a38;color:#fcf9eb;padding:30px max(3%,calc(50vw - 600px)) 36px}
header b,small{font:600 12px/1.3 ui-monospace,monospace;text-transform:uppercase;letter-spacing:1.6px}
header b{color:#abd9ca}h1{font-size:clamp(28px,5vw,53px);letter-spacing:-.04em;line-height:1.08;margin:22px 0 16px}
h2{font-size:23px;margin:0 0 15px;line-height:1.2}p{margin:7px 0 12px;max-width:90ch}section{border:1px solid #d5dad3;background:#fffefa;border-radius:12px;padding:22px;margin-top:18px}
select{font:inherit;border:1px solid #93ada8;padding:8px 12px;border-radius:6px;color:inherit;background:white}
label{display:flex;flex-direction:column;gap:4px}aside{display:flex;flex-wrap:wrap;gap:12px;margin:20px 0;align-items:end}
.metrics{display:grid;grid-template-columns:repeat(auto-fit,minmax(170px,1fr));gap:10px}.metrics div{background:#dcece3;padding:18px 15px;border-radius:9px}
.metrics b{display:block;font-size:26px;margin:7px 0}.metrics span, .note{font-size:14px;color:#405f5a}
.flex{display:flex;flex-wrap:wrap;gap:15px;align-items:center;margin-bottom:12px}.flex i{display:inline-block;width:11px;height:11px;margin-right:5px;border-radius:2px}
figure{margin:15px 0}.bar{display:grid;grid-template-columns:158px 1fr 85px;gap:12px;align-items:center;margin:8px 0;font-size:14px}
.bar>div{height:25px;display:flex;background:#f3f4f0;border-radius:4px;overflow:hidden}.bar>span{text-align:right}
.bar:hover,.sel{background:#e8efeb}table{width:100%;border-spacing:0;border-collapse:collapse;white-space:nowrap;font-size:14px}
th,td{text-align:right;padding:8px 10px;border-bottom:1px solid #d4dfd9}td:first-child,th:first-child{text-align:left;position:sticky;left:0;background:#fffefa}
th{font-size:12px;color:#416562;background:#e8efeb}tr:hover td{background:#e6f4eb}.scroll{overflow:auto}article{margin-top:22px}
a{color:#126253}summary{cursor:pointer;padding:9px 0;font-weight:600}
@media(max-width:650px){section{padding:14px}.bar{grid-template-columns:110px 1fr 60px;gap:6px;font-size:12px}.metrics{grid-template-columns:1fr 1fr}.metrics b{font-size:21px}}
</style></head>
<body><header><b>DELSK · E6.8.1 · Long Tract v3</b><h1>Городская экономика V10</h1>
<p>200 жителей, 10 предпринимателей, по 300 монет. Первый экран сравнивает только первые 6000 тиков. Для длинных миров ниже показан каждый интервал отдельно.</p></header>
<main><aside>
<label>Выборка<select id="cohort"><option value="all">Основные · 5 seed</option><option value="wages">Срок и оплата · 5 seed</option><option value="ready">Подготовленные · 5 seed</option></select></label>
<label>Seed<select id="seed"></select></label><label>Первая группа<select id="base"></select></label><label>Вторая группа<select id="trial"></select></label>
</aside>
<div id="delta" class="metrics"></div>
<section><h2>Кто оплатил продукцию</h2><div class="flex" id="legend"></div>
<figure id="chart"></figure><p class="note" id="notes"></p>
<div class="scroll" id="comparison"></div></section>
<section><h2>Местные продажи и импорт</h2><div class="scroll" id="markets"></div>
<p class="note">Продажи указаны в монетах. Импорт трёх групп покупателей не включён в оборот NPC. Регулярный баланс казны исключает разовые поступления.</p></section>
<section><h2>Что изменилось на предприятиях</h2><div class="scroll" id="supply"></div>
<p class="note">Загрузка считается по времени существования линий. Затраты на обслуживание выражены в базовых ценах фактически списанных деталей.</p></section>
<section><h2>Где теряются оптовые заявки</h2><div class="scroll" id="trade"></div>
<p class="note">Здесь показаны суммы по выбранным мирам. Один договор допускает несколько оплаченных закупок. В отдельную колонку вынесены завершённые рейсы с погрузкой и разгрузкой разных товаров.</p></section>
<section><h2>Длинные миры · C</h2>
<label>Непрерывный эксперимент<select id="long"></select></label>
<figure id="timeline"></figure><div class="scroll" id="periods"></div>
<p class="note">«Первый платёж» считает договоры с первой оплатой в этом интервале. Остаток казны дан на конец интервала. Последние 2000 тиков показаны без экстраполяции.</p></section>
<section><h2>Стоимость одной и той же партии</h2><aside><label>Промышленный рецепт<select id="recipe"></select></label><label>Уровень предприятия<select id="level"></select></label></aside>
<div class="scroll" id="costs"></div><p class="note">Расчёт при полном штате и непрерывной работе одной линии. Сырьё и расход деталей оценены по базе. Маржа учитывает 5% налога с продажи в базовых ценах. Доставка и инвестиции не включены. Это проверка условий производства, а не наблюдавшаяся прибыль.</p></section>
<article class="note">Данные получены из команд, событий, проводок и снимков Research.Runner. Средние берутся по выбранным seed. Показатель «после» исключает денежные гранты. <a href="https://github.com/MaksShelest/Delsk/pull/172">PR #172 с полным протоколом</a></article></main>
<script>
const data=__DATA__, el=id=>document.getElementById(id), num=(v,d=2)=>Number(v).toLocaleString('ru-RU',{minimumFractionDigits:d,maximumFractionDigits:d});
const choices=(id,items,recommended)=>{let x=el(id);x.replaceChildren(...items.map(([v,t])=>new Option(t,v)));if(recommended!=null)x.value=recommended};
const table=(id,fields,rows)=>el(id).innerHTML='<table><thead><tr>'+fields.map(t=>'<th>'+t+'</th>').join('')+'</tr></thead><tbody>'+rows.map(r=>'<tr>'+r.map(t=>'<td>'+t+'</td>').join('')+'</tr>').join('')+'</tbody></table>';
const groups=[['residents','Жители','#087c67'],['municipality','Город','#7aab6b'],['b2b','B2B','#b78627'],['ordinary','Экспорт','#65869f'],['technology','Комплект','#886292']];
const bars=(id,groups,rows)=>{
 let scale=Math.max(...rows.map(x=>+x.npc),1);
 el(id).innerHTML=rows.map(row=>'<div class="bar"><strong>'+row.label+'</strong><div>'+groups.map(([k,title,color])=>'<i title="'+title+' · '+num(row[k])+'" style="background:'+color+';width:'+row[k]*100/scale+'%"></i>').join('')+'</div><span>'+num(row.npc,0)+'</span></div>').join('');
};
let keys;
function setup(){
 let c=el('cohort').value;
 keys=Array.from(c==='all'?'ABCDE':c==='wages'?'CJKDFEG':'HI');
 let pairs=keys.map(k=>[k,k+' · '+data.names[k]]);
 choices('base',pairs,keys[0]);choices('trial',pairs,c==='all'?'C':c==='wages'?'E':'I');
 choices('seed',[['','Среднее'],...[42,100,101,137,211].map(n=>[n,n])]);
 update();
}
function update(){
 let seed=el('seed').value;
 let rows=keys.map(arm=>{
   let x=data.worlds.filter(r=>r.arm===arm&&(!seed||seed===r.seed));
   let r={};for(let k of Object.keys(x[0]))r[k]=x.reduce((s,t)=>s+(+t[k]||0),0)/x.length;
   return {...r,label:arm+' · '+data.names[arm],arm,n:x.length};
 });
 let a=rows.find(x=>x.arm===el('base').value),b=rows.find(x=>x.arm===el('trial').value);
 el('delta').innerHTML=[['npc','Оборот',''],['b2b','B2B',''],['coverage','Корзина','%'],['load','Загрузка','%'],['beforeInvestment','Операционный',''],['recurring','Рег. баланс','']].map(([k,t,u])=>'<div><small>'+b.arm+' · '+t+'</small><b>'+num(b[k])+u+'</b><span>к '+a.arm+' '+(b[k]>a[k]?'+':'')+num(b[k]-a[k])+(u?' п. п.':'')+'</span></div>').join('');
 el('legend').innerHTML=groups.map(([,title,col])=>'<span><i style="background:'+col+'"></i>'+title+'</span>').join('');
 el('notes').textContent=el('cohort').value==='ready'?'H и I начинают с заводами, техникой и участками. Стартовые активы отдельно от заработанного капитала.':'Варианты T150 и T170 используют V10 и движение ×1,2. Внутренний оборот включает жителей, учреждения и B2B.';
 bars('chart',groups,rows);
 const fill=(id,titles,fields,n=1)=>table(id,['Опыт',...titles],rows.map(r=>[r.label,...fields.map(k=>num(r[k]*(n?r.n:1),n?0:2))]));
 fill('comparison',['Оборот','По базе','Внутри','B2B','Экспорт','Доля, %','Корзина, %','Местное, %','Рег. баланс'],['npc','fixed','internal','b2b','exports','domesticShare','coverage','local','recurring'],0);
 fill('markets',['Жителям','Городу','B2B','Экспорт обычный','Комплекты','Импорт жителей','Импорт города','Импорт бизнеса'],['residents','municipality','b2b','ordinary','technology','residentImports','municipalImports','ownerImports'],0);
 fill('supply',['Выпуск','Работа, %','Нет сырья, %','Зарплаты','Сервис','До вложений','После','Капитал','Пустой, %'],['output','load','noInputs','wages','maintenance','beforeInvestment','afterInvestment','comparableCapital','emptyPct'],0);
 fill('trade',['Заявки','Предложения','Принято','С платежом','Оплаты','Опт машиной','Повтор','Два груза','Пополнения'],['published','WholesaleOffered','WholesaleAccepted','deliveredContracts','WholesaleSale','truckContracts','repeatSales','differentGoods','ShelfReplenished']);
}
function trajectory(){
 let t=data.periods.filter(x=>x.world===el('long').value).map(r=>({...r,label:(+r.end-r.span)+' – '+r.end}));
 bars('timeline',[['internal','Внутри','#087c67'],['exports','Экспорт','#65869f']],t);
 table('periods',['Тики','Оборот','Внутри','Экспорт','B2B','Первый платёж','Выпуск','Работа, %','Корзина, %','Казна'],t.map(r=>[r.label,...['npc','internal','exports','b2b','firstPaid','units','load','coverage','treasury'].map(k=>num(r[k],['firstPaid','units'].includes(k)?0:2))]));
}
function recipes(){
 let levels=[...new Set(data.costs.filter(x=>x.recipe===el('recipe').value).map(x=>x.level))];
 choices('level',levels.map(i=>[i,i]));prices();
}
function prices(){
 let x=data.costs.filter(x=>x.recipe===el('recipe').value&&x.level===el('level').value);
 table('costs',['Режим','Шт.','Тиков','Сырьё','Труд','Энергия','Сервис','Партия','Δ к T100, %','Маржа/мин'],x.map(r=>[r.arm==='C'?'T100':data.names[r.arm],r.output,...['ticks','material','wages','energy','upkeep','cost','changePct','perMinute'].map(k=>num(r[k],k==='upkeep'?4:2))]));
}
el('cohort').onchange=setup;
for(let id of ['seed','base','trial'])el(id).onchange=update;
choices('long',[...new Set(data.periods.map(x=>x.world))].sort((a,b)=>+b.split('-')[2]-a.split('-')[2]).map(k=>[k,'Seed '+k.split('-')[1]+' · '+k.split('-')[2]+' тиков']));
choices('recipe',[...new Set(data.costs.map(r=>r.recipe))].sort().map(k=>[k,k]),'bake_bread');
el('long').onchange=trajectory;el('recipe').onchange=recipes;el('level').onchange=prices;
setup();trajectory();recipes();
</script></body></html>"""

def render(path,source=DATA):
    def get(file):return read_csv(source/(file+'.csv'))
    short=[r for r in get('worlds') if r['ticks']=='6000']
    periods=[r for r in get('periods') if r['world'].split('-')[2]!='6000']
    keys='arm recipe level output ticks material wages energy upkeep cost changePct perMinute'.split()
    costs=[{k:x[k] for k in keys} for x in get('recipe_cost')]
    data=dict(worlds=short,periods=periods,names=LABELS,costs=costs)
    content=json.dumps(data,ensure_ascii=False,separators=(',',':')).replace('<','\\u003c')
    path.write_text(PAGE.replace('__DATA__',content),encoding='utf-8')

if __name__=='__main__':render(*map(Path,sys.argv[1:]))
