/* Работа с данными только выбранной попытки. В DOM попадает текст, без интерпретации ответа. */
(()=>{
'use strict';
const nn=k=>$('nn-'+k), missing='Нет данных',json=x=>JSON.stringify(x,null,2);
const terms={Acquired:'Покупка подтверждена',OrderAccepted:'Команда принята, квитанции пока нет',
 OrderUnconfirmed:'Принятие команды не подтверждено',IntentOnly:'Намерение без подтверждённой команды',Reserve:'Оборотный резерв',Freight:'Автоматизация перевозок',Equipment:'Добывающая техника',
 'Protect working capital':'Сохранить оборотный резерв','Mechanize extraction':'Механизировать добычу',
 'Automate freight':'Перейти на автоматические рейсы',Requested:'Запрошено',Dispatched:'Отправлено',
 ReplyObserved:'Получен ответ',Completed:'Получено',ModelResolved:'Выбрано',FallbackResolved:'Замена алгоритмом',
 IntentAccepted:'Стратегическое намерение принято',StaleRelevantState:'Изменились условия решения',
 DecisionExpired:'Истёк срок решения',QueueFull:'Очередь заполнена',DecisionDeadline:'Время ожидания истекло',
 ModelUnavailable:'Модель недоступна',InvalidIntent:'Ошибка формата ответа',Accepted:'Принято',Rejected:'Отклонено',
 EnterpriseGone:'Предприятие недоступно',BuyVehicle:'Купить машину',SetItinerary:'Настроить маршрут',
 AssignVehicle:'Назначить машину',SetWage:'Назначить ставку',MoveTo:'Перемещение',Transfer:'Перенос',
 wood:'Древесина',plank:'Доски',steel:'Сталь',gravel:'Щебень',grain:'Зерно',milk:'Молоко',bread:'Хлеб',
 box:'Ящик',spare:'Запчасти',lubricant:'Смазка',Production:'Производство',Logistics:'Водитель',
 decisionId:'Идентификатор решения',actorId:'Участник',observationVersion:'Тик наблюдения',
 sessionEpoch:'Эпоха сессии',options:'Варианты',optionId:'Выбранный вариант',reasonSummary:'Краткое обоснование модели',
 enterprise:'Предприятие',recipeId:'Рецепт',completedBatches:'Готовые партии',staff:'Персонал',reasonCode:'Причина',
 availableMinor:'Свободные деньги (мин. ед.)',drivers:'Назначенные машины',equipment:'Техника',stock:'Остатки',
 itemId:'Товар',quantity:'Количество',reserved:'В резерве',id:'Код',reason:'Основание',priceMinor:'Цена (мин. ед.)',
 apiOutcome:'Результат запроса',parsed:'Разбор',selectedOption:'Выбор',baselineGoal:'Цель алгоритма',
 sameAsBaseline:'Совпадает с алгоритмом',status:'Статус',result:'Проверка',kind:'Команда',tick:'Тик',
 appliedTick:'Тик принятия',commandId:'ID команды',cashMinor:'Деньги (мин. ед.)',capitalMinor:'Капитал (мин. ед.)',
 workingProductions:'Работает предприятий',vehicles:'Транспорт',NoInputs:'Нет сырья',NoOutputSpace:'Склад заполнен',
 purchase:'Квитанция покупки',vehicleId:'Автомобиль',modelId:'Модель',owner:'Владелец',Working:'Работает',NoDriver:'Нет водителя',api:'Провайдер',ModelDisabled:'Модель выключена',UnknownOption:'Неизвестный вариант'};
const ru=x=>Object.hasOwn(terms,x)?terms[x]:x??missing;
function local(x){
 if(x==null)return missing;
 if(Array.isArray(x))return x.map(local);
 if(typeof x==='object')return Object.fromEntries(Object.entries(x).map(([k,v])=>[ru(k),/^(id|optionId|decisionId|commandId|selectedOption)$/i.test(k)?v:local(v)]));
 if(typeof x==='boolean')return x?'Да':'Нет';
 return ru(x);
}
function decode(x){
 if(!x)return [null,null];
 const at=x.indexOf('{');
 if(at>=0)try{return [x.slice(0,at).trim(),JSON.parse(x.slice(at))];}catch{}
 return [x,null];
}
const translations=new Map();
const cacheKey=text=>JSON.stringify([nn('translator').value,nn('port').value,text]);
function fields(row){
 const [prefix,data]=decode(row.prompt),[answer,reply]=decode(row.response);
 const strategy=row.category==='strategy'&&prefix?.startsWith('Select a business investment priority');
 const free=(text)=>translations.get(cacheKey(text))??text;
 const intro=strategy?'Выберите приоритет на 320 тиков с учётом дефицита, денег и риска сбыта. Верните JSON с идентификаторами, выбранным вариантом и кратким обоснованием.':free(prefix);
 const translated=local(reply);
 if(reply?.reasonSummary&&typeof reply.reasonSummary==='string')translated[ru('reasonSummary')]=free(reply.reasonSummary);
 return {texts:[strategy?'':prefix,answer,reply?.reasonSummary].filter(x=>typeof x==='string'&&x.trim()),
  original:{system:row.system??missing,request:row.prompt??missing,response:row.response??missing},
  russian:{system:row.system??missing,request:[intro,data&&json(local(data))].filter(Boolean).join('\n')||missing,
  response:reply?json(translated):free(answer)||missing}};
}
function report(row,brief=false,mode=nn('view').value){
 const {original,russian}=fields(row);
 const summary={study:attemptParams(),id:row.id,tick:row.tick,actor:row.actor,model:row.model,category:row.category,
  status:row.status,reason:row.reason,latencyMs:row.latency,selected:row.evidence?.selectedOption,coreAccepted:row.coreAccepted};
 if(brief)return summary;
 return {...summary,provider:row.provider,generation:row.generation,trigger:row.trigger,expires:row.expires,
  sent:row.sent,observed:row.observed,inputTokens:row.inputTokens,outputTokens:row.outputTokens,
  resolved:row.resolved,timing:row.timing,evidence:row.evidence,goal:row.goal,commands:row.commands,execution:row.execution,
  observedBefore:row.before,observedAfter:row.after,options:row.options,
  ...(mode!=='ru'?{original}:{}),...(mode!=='original'?{russian}:{})};
}
function markdown(r,brief=false,mode){
 const data=report(r,brief,mode);
 return '## NPC '+Number(r.actor)+' · тик '+Number(r.tick)+'\n\n'+json(data).split('\n').map(l=>'    '+l).join('\n')+'\n';
}
let rows=[],cursor=0,index=0,total=0,key='',revision=0,stopping=false,translating=false;
const current=()=>rows[index];
const params=()=>({...attemptParams(),...Object.fromEntries(['actor','category','status','first','last','model','search'].map(k=>[k,nn(k).value]))});
const load=(args,offset,tail=false)=>api(query('/api/automation/log',{...args,cursor:offset,tail:tail?'1':'0'}));
const block=(title,value)=>'<section><h4>'+esc(title)+'</h4><pre>'+esc(typeof value==='string'?value:json(value??missing))+'</pre></section>';
function render(){
 const r=current(),mode=nn('view').value;
 nn('count').textContent=(r?cursor+index+1:0)+' / '+total;
 nn('prev').disabled=!r||cursor+index===0;nn('next').disabled=!r||cursor+index+1>=total;
 nn('list').innerHTML=rows.map((entry,i)=>'<button data-row="'+i+'" class="'+(i===index?'selected ':'')+(entry.status==='FallbackResolved'?'rejected':'')+'">'+
 '<b>NPC '+esc(entry.actor)+' · t'+esc(entry.tick)+'</b><small>'+esc(entry.model??missing)+'</small>'+esc(ru(entry.status))+' · '+esc(entry.latency??'—')+' мс</button>').join('');
 if(!r){nn('card').textContent='Нет данных для выбранной попытки и фильтров.';return;}
 const {original,russian,texts}=fields(r);
 const column=(title,x)=>'<div><h3>'+title+'</h3>'+block('Системное сообщение',x.system)+block('Запрос',x.request)+block('Ответ модели',x.response)+'</div>';
 nn('card').innerHTML='<div class="section-title"><h3>NPC '+esc(r.actor)+' · t'+esc(r.tick)+'</h3><span>'+esc(r.provider??missing)+' / '+esc(r.model??missing)+'</span></div>'+
 '<p>'+esc(r.id)+' · '+esc(r.category==='strategy'?'Инвестиции':r.trigger??missing)+' · '+esc(ru(r.reason))+'</p>'+
 '<details><summary>Контекст, параметры и варианты</summary>'+block('Параметры',r.generation)+block('Варианты',r.options)+block('Токены и время',{input:r.inputTokens??missing,output:r.outputTokens??missing,ms:r.latency??missing,sent:r.sent??missing,observed:r.observed??missing,...r.timing})+'</details>'+
 '<div class="nn-columns '+mode+'">'+(mode!=='ru'?column('Оригинал',original):'')+(mode!=='original'?column('Русский · словарь и перевод',russian):'')+'</div>'+
 (mode!=='original'&&texts.some(t=>!translations.has(cacheKey(t)))?'<p class="muted">Свободный текст без перевода показан в оригинале.</p>':'')+
 '<div class="nn-columns both">'+block('Решение контроллера · '+ru(r.status),local(r.evidence))+block('Проверка Core',local(r.commands??r.coreAccepted))+'</div>'+
 (r.execution?block('Исполнение · '+ru(r.goal??r.evidence?.selectedOption),local(r.execution)):'')+
 '<details><summary>Наблюдения до и после</summary><p>Ближайшие замеры. Изменение показателей не доказывает влияние решения.</p>'+block('До',local(r.before))+block('После',local(r.after))+'</details>';
}
async function read(offset=0,position=0,follow=nn('follow').checked){
 const version=++revision,args=params(),scope=JSON.stringify(args);
 nn('source').textContent='Исследование '+args.id+' · мир '+args.job+' · попытка '+args.attempt;
 if(scope!==key){key=scope;rows=[];total=0;render();}
 const data=await load(args,offset,follow);
 if(version!==revision||scope!==JSON.stringify(params()))return;
 rows=data.rows;total=data.total;cursor=data.cursor;index=follow||position<0?Math.max(0,rows.length-1):Math.min(position,Math.max(0,rows.length-1));
 render();if(follow)nn('list').scrollTop=nn('list').scrollHeight;
 if(current())await lookup(current());
}
function bind(name,fn){nn(name).onclick=()=>Promise.resolve().then(fn).catch(e=>nn('note').textContent=e.message);}
function change(i){
 nn('follow').checked=false;
 if(i<0)return read(Math.max(0,cursor-40),-1,false);
 if(i>=rows.length)return read(cursor+rows.length,0,false);
 index=i;render();nn('list').querySelector('.selected')?.scrollIntoView({block:'nearest'});
 return lookup(current());
}
bind('prev',()=>change(index-1));bind('next',()=>change(index+1));
nn('list').onclick=e=>{const b=e.target.closest('button[data-row]');if(b)change(Number(b.dataset.row)).catch(alertError);};
bind('read',()=>read());bind('pin',()=>{nn('actor').value=nn('actor').value?'':current()?.actor??'';return read();});
nn('view').onchange=render;
for(const k of ['actor','category','status','first','last','model','search','follow'])nn(k).onchange=()=>read().catch(alertError);
async function translate(text,lookup=false,refresh=false){
 const model=nn('translator').value;if(!model&&lookup)return;
 const key=cacheKey(text);
 if(!refresh&&translations.has(key))return;
 const result=await api('/api/automation/translate',{text,lookup,refresh,model,port:Number(nn('port').value),
  enabled:nn('enabled').checked,separate:nn('separate').checked});
 if(result.text)translations.set(key,result.text);
}
async function lookup(r){
 if(!r||!nn('translator').value)return;
 for(const t of fields(r).texts)await translate(t,true);
 if(current()===r)render();
}
async function* selection(){
 const args=params(),scope=JSON.stringify(args);
 for(let offset=0;offset<total;offset+=40){
  const next=await load(args,offset);
  if(scope!==JSON.stringify(params()))throw Error('Выборка изменилась');
  for(const item of next.rows)yield item;
 }
}
async function request(range,redo){
 if(translating||!current())return;
 if(!nn('enabled').checked||!nn('translator').value)throw Error('Включите Ollama и укажите модель перевода.');
 stopping=false;translating=true;let done=0;
 try{
  for await(const r of range?selection():[current()]){
   for(const t of fields(r).texts){if(stopping)return;await translate(t,false,redo);}
   nn('note').textContent='Обработано решений · '+(++done);render();
  }
 }finally{translating=false;}
}
bind('translate',()=>request(false,false));bind('redo',()=>request(false,true));bind('range',()=>request(true,false));
bind('stop',()=>{stopping=true;});
bind('clear',async()=>{await api('/api/automation/translate',{clear:true});translations.clear();render();});
for(const k of ['translator','port'])nn(k).onchange=()=>{render();lookup(current()).catch(alertError);};
for(const [k,fn] of Object.entries({'copy-q':r=>r.prompt,'copy-a':r=>r.response,'copy-both':r=>[r.prompt,r.response].join('\n\n'),copy:r=>markdown(r)}))
 bind(k,()=>current()&&copyText(fn(current())??missing));
async function download(ext){
 const parts=[],brief=nn('brief').checked,mode=nn('view').value;
 for await(const r of selection()){
  if(!brief&&mode!=='original')await lookup(r);
  parts.push(ext==='md'?markdown(r,brief,mode)+'\n':JSON.stringify(report(r,brief,mode))+'\n');
 }
 const url=URL.createObjectURL(new Blob(parts,{type:'text/plain;charset=utf-8'}));
 const a=document.createElement('a');a.href=url;a.download='Delsk-LLM.'+ext;a.click();setTimeout(()=>URL.revokeObjectURL(url),2000);
}
bind('md',()=>download('md'));bind('json',()=>download('jsonl'));
setInterval(()=>{if(!document.hidden&&page==='detail'&&detailTab==='neural'&&nn('follow').checked&&!translating)read().catch(alertError);},5000);
const colors=['#76d4b0','#ebb36e','#86b7f5','#ee928e','#bfa6f3'];
const metrics=[['cityCapitalMinor','Капитал города'],['municipalMinor','Муниципалитет'],['participantCashMinor','Деньги участников'],
 ['capital','Капитал участников'],['harvested','Добыча, ед.'],['produced','Выпуск, ед.'],['working','Работает предприятий, %'],
 ['tradeTurnoverMinor','Внутренний оборот'],['speed','Тиков в секунду']];
function plot(list,field,title){
 const amount=['cityCapitalMinor','municipalMinor','participantCashMinor','capital','tradeTurnoverMinor'].includes(field);
 const sets=list.map(item=>({item,values:(field==='speed'?item.data.speed:item.data.samples)
  .map(s=>[s.tick,field==='working'?(s.productionBuildings?s.working*100/s.productionBuildings:null):s[field]])
  .filter(pair=>pair.every(Number.isFinite)).map(([t,n])=>[t,amount?n/100:n])}));
 const points=sets.flatMap(s=>s.values),x=Math.max(1,...points.map(p=>p[0])),y=Math.max(1,...points.map(p=>p[1])),lo=Math.min(0,...points.map(p=>p[1]));
 const fmt=n=>n.toLocaleString('ru-RU',{maximumFractionDigits:2});
 const body=sets.filter(s=>s.values.length).map(s=>{
  const coords=s.values.map(([t,n])=>[2+296*t/x,74-70*(n-lo)/(y-lo)]);
  const last=coords.at(-1);
  return '<polyline fill="none" stroke="'+s.item.color+'" stroke-width="2" points="'+coords.join(' ')+'"/><circle fill="'+s.item.color+'" cx="'+last[0]+'" cy="'+last[1]+'" r="3"/>';
 }).join('');
 return '<section><small>'+title+(amount?', мон.':'')+'</small><div>'+sets.map(s=>'<strong style="color:'+s.item.color+'">'+(sets.length>1?'№'+s.item.n+' · ':'')+(s.values.length?fmt(s.values.at(-1)[1]):'—')+'</strong>').join(' ')+'</div>'+
 (body?'<svg viewBox="0 0 300 78" role="img" aria-label="'+title+'"><path stroke="#454b56" d="M2 4H298 M2 39H298 M2 74H298"/>'+body+'</svg><small>'+fmt(lo)+' … '+fmt(y)+' · до t'+x+'</small>':'<p>Ожидание замера</p>')+'</section>';
}
let busy=false,lastAt=0,worldKey='',panels=[],choice=new Set(),opened=new Set();
function draw(){
 const mode=$('parallel-mode').value;
 const selected=panels.filter(p=>choice.has(p.id));
 const list=mode==='all'?panels:mode==='one'?selected.slice(0,1):selected;
 const plots=series=>'<div class="world-lines">'+metrics.map(([field,title])=>plot(series,field,title)).join('')+'</div>';
 $('parallel-choices').innerHTML=panels.map((p,i)=>'<label style="color:'+p.color+'"><input data-pick="'+i+'" type="'+(mode==='one'?'radio':'checkbox')+'" name="world-pick" '+(mode==='all'?'checked disabled':list.includes(p)?'checked':'')+'>№'+p.n+' · '+esc(p.name)+'</label>').join('');
 $('parallel-plots').innerHTML=(mode==='compare'?list.length?plots(list):'Отметьте миры для сравнения':list.map(p=>{
  const show=opened.has(p.id);
  return '<details data-key="'+esc(p.id)+'" '+(show?'open':'')+'><summary><span style="color:'+p.color+'">Мир №'+p.n+'</span> · '+esc(p.name)+' · '+esc(p.label)+'</summary>'+(show?plots([p]):'')+'</details>';
 }).join(''))+'<small>Точки по тикам. Загрузка на срезе показывает долю работающих предприятий среди построенных. Итог по тикам линий доступен в отчёте.</small>';
 for(const d of $('parallel-plots').querySelectorAll('details'))d.ontoggle=()=>{
  if(!d.isConnected||opened.has(d.dataset.key)===d.open)return;
  if(d.open)opened.add(d.dataset.key);else opened.delete(d.dataset.key);draw();
 };
}
$('parallel-mode').onchange=draw;
$('parallel-choices').onchange=e=>{
 const id=panels[Number(e.target.dataset.pick)].id;
 if(e.target.type==='radio')choice.clear();
 if(e.target.checked)choice.add(id);else choice.delete(id);draw();
};
async function worlds(active){
 if(page!=='queue'||document.hidden)return;
 const key=JSON.stringify(active.map(([s,j])=>[s.id,j.id,j.attempt]));
 $('parallel').hidden=!active.length;
 if(!active.length){worldKey='';return;}
 if(busy||worldKey===key&&Date.now()-lastAt<5000)return;
 busy=true;lastAt=Date.now();
 try{
  panels=await Promise.all(active.map(async([s,j],i)=>{
   const args={id:s.id,job:j.id,attempt:j.attempt},id=JSON.stringify(args);
   const name=(s.name??s.plan.id)+' / '+j.id+' · seed '+j.seed;
   const label=planEconomy(s.plan,j)+' · '+((j.mode??s.plan.mode)==='hybrid'?'гибридный':'алгоритмический')+' · t'+(j.progress?.tick??'—');
   const data=await api(query('/api/automation/world',args)).catch(()=>({samples:[],speed:[]}));
   return {id,n:i+1,name,label,color:colors[i%colors.length],data};
  }));
  if(worldKey!==key){choice=new Set(panels.map(p=>p.id));opened=new Set(panels.slice(0,4).map(p=>p.id));worldKey=key;}
  draw();
 }finally{busy=false;}
}
window.DelskAutomation={read,worlds};
})();
