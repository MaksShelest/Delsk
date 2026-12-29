'use strict';
window.DelskDiary=(()=>{
 const form=$('diary-filters'),feed=$('diary-feed'),status=$('diary-status'),back=$('diary-back'),more=$('diary-more');
 let request=0,history=[],params={},next=null,records=[],key=null;
 function reset(){
  ++request;history=[];records=[];params={};next=null;key=null;
  form.elements.actor.length=1;
  feed.replaceChildren();status.textContent=$('diary-model').textContent='';
  back.disabled=more.disabled=true;
 }
 function fill(el,values){
  const current=el.value;
  el.length=1;
  for(const [id,label] of values)el.add(new Option(label,id));
  el.value=current;
  if(el.selectedIndex<0)el.selectedIndex=0;
 }
 function card(row,i){
  const d=row.data;
  const title='Тик '+row.firstTick+' · '+(row.actor?'NPC №'+row.actor:'Город')+' · '+row.title;
  const link=d.related?'<button data-previous="'+esc(d.related)+'">'+(d.link==='lastOutputSameItem'?'Последний выпуск':'Связанная запись')+'</button>':'';
  const results=['selected','started','completed'].includes(d.status)?'<button data-linked="'+esc(row.id)+'">Связанные события</button>':'';
  return '<article class="diary-entry '+(d.status==='observed'?'observed':'')+'">'+
   '<header><strong>'+esc(title)+'</strong><time>'+esc(row.time)+'</time><span>'+esc(row.status)+'</span></header>'+
   '<p>'+esc(row.text)+'</p><details><summary>Подробнее</summary><ul>'+
   row.calculations.map(x=>'<li>'+esc(x)+'</li>').join('')+'</ul>'+
   '<p class="muted">Если оценки нет в записи, она неизвестна. Приём команды не подтверждает исполнение.</p>'+
   '<details><summary>Исходные данные</summary><pre>'+esc(JSON.stringify({id:row.id,controller:row.controller,...d},null,2))+
   '</pre></details></details><div class="toolbar">'+link+results+'<button data-copy="'+i+'">Скопировать</button></div></article>';
 }
 async function load(args,remember=false){
  const id=++request,k=attemptKey();
  if(remember)history.push(params);
  params=args;feed.replaceChildren();
  status.textContent='Читаем записи…';back.disabled=more.disabled=true;
  const result=await api(query('/api/diary',{...attemptParams(),...args}));
  if(id!==request||k!==attemptKey()||detailTab!=='diary')return;
  key=k;
  const s=result.settings,model={nonblocking:'Без взаимных коллизий',dynamic:'С взаимными коллизиями'};
  const mode={strategic:'Стратегические решения',extended:'Расширенная диагностика',off:'Выключен'};
  $('diary-model').textContent=[model[s.movementModel]||'Модель движения не указана',s.movementSpeedMultiplier?'Скорость ×'+s.movementSpeedMultiplier:'',
    mode[s.decisionJournal],s.migration==null?'':s.migration?'Миграция включена':'Миграция отключена'].filter(Boolean).join(' · ');
  fill(form.elements.actor,result.actors.map(x=>[x,x?'NPC №'+x:'Город']));
  fill(form.elements.category,Object.entries(result.categories));
  records=result.records;
  next=result.next;
  status.textContent=!result.available?'Файл дневника этой попытки недоступен.':!records.length?'Подходящих записей нет.':
   (args.target||args.linked?'Связанные записи · ':'')+'На странице '+records.length+(next?' · есть продолжение':'');
  feed.innerHTML=records.map(card).join('');
  back.disabled=!history.length;more.disabled=!next;
 }
 const open=()=>{history=[];return load(Object.fromEntries(new FormData(form)));};
 function navigate(args,remember=true){
  load(args,remember).then(()=>status.scrollIntoView({block:'nearest'})).catch(alertError);
 }
 form.addEventListener('submit',e=>{e.preventDefault();open().catch(alertError);});
 form.addEventListener('reset',()=>setTimeout(()=>open().catch(alertError),0));
 $('diary-refresh').onclick=()=>open().catch(alertError);
 back.onclick=()=>navigate(history.pop(),false);
 more.onclick=()=>navigate({...params,cursor:next});
 feed.addEventListener('click',async e=>{
  if(key!==attemptKey())return;
  const d=e.target.dataset;
  if(d.previous)navigate({target:d.previous});
  if(d.linked)navigate({linked:d.linked});
  if(d.copy!==undefined){
   const r=records[Number(d.copy)];
   const text=['Тик '+r.firstTick+' · '+(r.actor?'NPC №'+r.actor:'Город')+' · '+r.title,r.status,r.text,...r.calculations,JSON.stringify(r.data)].join('\n');
   try{await navigator.clipboard.writeText(text);e.target.textContent='Скопировано';}
   catch{const box=document.createElement('textarea');box.value=text;e.target.after(box);box.select();}
  }
 });
 return {open,reset};
})();
