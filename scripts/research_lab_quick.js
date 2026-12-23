'use strict';
// Закрепление хранит адрес и подпись. Значения всегда принадлежат форме или её схеме.
window.quickLab=(()=>{
 const city=$('city-form'),advanced=$('advanced-setup'),dialog=$('quick-dialog'),search=$('quick-search');
 let pins=[],registry=new Map(),saving=Promise.resolve(),scheduled=false,loaded=false;
 const icons=new WeakMap(),hiring=$('page-hiring'),science=$('science-root');
 function navigate(name){
  const box=$('quick');
  if(name==='hiring')hiring.querySelector('.page-title').after(box);
  else if(name==='science')science.before(box);
  else if(name==='new')city.before(box);
  schedule();
 }
 const pinned=key=>pins.some(p=>p.key===key);
 const button=(text,label,click)=>{
  const b=document.createElement('button');b.type='button';b.textContent=text;b.title=label;b.setAttribute('aria-label',label);
  b.onclick=e=>{e.preventDefault();e.stopPropagation();click();};
  return b;
 };
 function update(next){
  pins=next;sync();
  saving=saving.then(()=>api('/api/preferences',{pins:next})).then(()=>{$('quick-error').textContent='';})
   .catch(()=>{$('quick-error').textContent='Не удалось сохранить закрепления. Проверьте доступ к каталогу лаборатории.';});
 }
 function toggle(entry){
  if(dialog.open)dialog.close();
  if(pinned(entry.key)){update(pins.filter(p=>p.key!==entry.key));return;}
  const item={key:entry.key,label:entry.label};
  if(pins.length<3){update([...pins,item]);return;}
  $('quick-heading').textContent='Что заменить на «'+entry.label+'»?';
  search.hidden=true;
  $('quick-list').replaceChildren(...pins.map((p,i)=>button(p.label,'Заменить '+p.label,()=>{
   dialog.close();update(pins.map((old,j)=>j===i?item:old));
  })));
  dialog.showModal();
 }
 function attach(el,entry){
  if(!el)return;
  let b=icons.get(el);
  if(!b?.isConnected){
   // Внутри label второй элемент формы нарушил бы привязку подписи к полю.
   b=document.createElement('span');b.setAttribute('role','button');b.tabIndex=0;
   b.onkeydown=e=>{if(e.key===' '||e.key==='Enter'){e.preventDefault();b.click();}};
   b.className='pin-button';
   b.innerHTML='<svg viewBox="0 0 24 24" width="15" height="15" aria-hidden="true"><path d="M14 3l7 7-3 1-4 4-1 5-9-9 5-1 4-4zM8 16l-6 6" stroke="currentColor" stroke-width="1.8" stroke-linejoin="round"/></svg>';
   const parent=el.closest('label')||el.closest('.setting')?.firstElementChild||el.parentElement;
   parent.append(b);icons.set(el,b);
  }
  b.onclick=e=>{e.preventDefault();e.stopPropagation();if(loaded)toggle(entry);};
  b.dataset.pin=entry.key;
  b.title=(pinned(entry.key)?'Открепить ':'Закрепить ')+entry.label;
  b.setAttribute('aria-label',b.title);b.setAttribute('aria-pressed',String(pinned(entry.key)));
  b.setAttribute('aria-disabled',String(!loaded));
 }
 function identify(el){
  const d=el.dataset;
  if(el.id)return 'id:'+el.id;
  if('metric' in d)return 'metric:'+d.metric;
  if('group' in d&&el.closest('#science-root'))return 'comparison:'+el.closest('#science-root').dataset.factor+':'+d.group;
  for(const name of ['generation','market','assignment','memberModel','economy'])if(name in d)return name+':'+d[name];
  if('member' in d&&d.key)return 'member:'+members[d.member]?.id+':'+d.key;
  const list=el.closest('#city-roster,#industry-list');
  if(list)return list.id+':'+el.value;
  const axis=el.closest('#axes [data-i]');
  if(axis)return 'axis:'+axis.dataset.axis+':'+(el.type==='checkbox'?el.value:'values');
 }
 function register(el){
  if(el.closest('#quick,.research-mode')||el.id.endsWith('-research-mode')||el.id==='economy-search'||el.matches('[type=file],[type=hidden],[type=search],[type=password],[readonly],[data-value]')||
     el.closest('#actor-editor,#balance-editor,#city-json,.setting,#setup-json'))return;
  const key=identify(el);if(!key)return;
  const label=el.closest('label');
  const words=n=>[...(n?.childNodes??[])].filter(c=>c.nodeType===3||c.tagName==='STRONG').map(c=>c.textContent.trim()).join(' ').trim();
  const group=words(el.closest('details')?.querySelector('summary'))||
   el.closest('.setup-panel')?.querySelector('h2')?.textContent||'Основные параметры';
  const prefix=el.closest('.member')?.querySelector('h3')?.textContent;
  const title=el.getAttribute('aria-label')||words(label)||el.placeholder||el.id||key;
  const hidden=!!el.closest('[hidden]:not(.setup-panel):not(.page)');
  const entry={key,label:(prefix?prefix+' · ':'')+title,group,control:()=>el,disabled:hidden||el.disabled,
   unit:el.id==='city-speed'?'Множитель ×'+(el.value||'1.00'):el.id==='city-ticks'?'тики':'',
   source:()=>el,jump:()=>{
    const panel=el.closest('.setup-panel');
    if(panel)$('setup-tabs').querySelector('[data-tab="'+panel.id.slice(6)+'"]').click();
    return el;
   },write(input,event){
    if(el.disabled||!el.isConnected||hidden)return;
    if(['checkbox','radio'].includes(el.type))el.checked=input.checked;else el.value=input.value;
    el.dispatchEvent(new Event(event,{bubbles:true}));
   }};
  registry.set(key,entry);attach(el,entry);
 }
 function fields(all){
  registry=new Map();
  const roots=page==='science'?[science]:page==='hiring'?[hiring]:[city,advanced];
  for(const root of roots)if(!root.hidden)root.querySelectorAll('input,select').forEach(register);
  if(page==='new'&&!city.hidden){
   const drawn=new Set(pins.map(p=>p.key));
   city.querySelectorAll('[data-path] [data-value],[data-template]').forEach(el=>{
    const actor=el.closest('[data-member]'),path=el.closest('[data-path]')?.dataset.path||'@template';
    drawn.add((actor?'npc:'+(2+Number(actor.dataset.member)):'balance')+':'+path);
   });
   window.designLab?.quickFields(entry=>{
    if(all||drawn.has(entry.key)){
     registry.set(entry.key,entry);
     if(drawn.has(entry.key))attach(entry.source(),entry);
    }
   });
  }
 }
 function jump(key){
  const el=registry.get(key)?.jump();
  if(!el)return;
  for(let parent=el.parentElement;parent;parent=parent.parentElement)if(parent.tagName==='DETAILS')parent.open=true;
  el.focus({preventScroll:true});el.scrollIntoView({block:'center'});
 }
 function row(pin,index,old){
  const item=registry.get(pin.key),unavailable=!item||item.disabled;
  const node=old||document.createElement('div');node.className='quick-row';node.dataset.quick=pin.key;
  const source=item?.control(),title=item?.label||pin.label;
  const edit=source?.cloneNode(true);
  if(edit){
   for(const {name} of [...edit.attributes])if(name.startsWith('data-')||['id','name','form'].includes(name))edit.removeAttribute(name);
   edit.value=source.value;edit.checked=source.checked;edit.disabled=!!unavailable;
   edit.setAttribute('aria-label',title);
   for(const type of ['input','change'])edit.addEventListener(type,()=>{
    const field=registry.get(pin.key);
    if(field&&!field.disabled)field.write(edit,type);
    schedule();
   });
  }
  const jumpButton=button(title,'Перейти к настройке '+title,()=>jump(pin.key));
  jumpButton.className='quick-link';jumpButton.disabled=!item||!!unavailable;
  const tools=document.createElement('div');tools.className='quick-tools';
  for(const [delta,text,name] of [[-1,'↑','Выше'],[1,'↓','Ниже']]){
   const b=button(text,name+' · '+title,()=>{
    const next=[...pins];[next[index],next[index+delta]]=[next[index+delta],next[index]];update(next);
   });
   b.disabled=!pins[index+delta];tools.append(b);
  }
  tools.append(button('×','Открепить '+title,()=>toggle(pin)));
  const note=document.createElement('small');
  const invalid=item?.invalid||source?.getAttribute('aria-invalid')==='true'||source?.validity?.valid===false;
  note.textContent=unavailable?'Недоступно для выбранного режима, профиля или состава участников':
   invalid?(source.validationMessage||'Проверьте значение и диапазон'):item.unit;
  node.classList.toggle('edited',!!item?.changed);
  note.className=invalid?'issue':'';
  const oldInput=node.querySelector('input,select');
  const keep=oldInput&&oldInput===document.activeElement&&edit&&!unavailable&&oldInput.type===edit.type&&
   oldInput.value===edit.value&&oldInput.checked===edit.checked&&oldInput.innerHTML===edit.innerHTML;
  if(keep){
   node.querySelector('small').replaceWith(note);
  }else node.replaceChildren(jumpButton,edit||document.createElement('span'),tools,note);
  return node;
 }
 function sync(){
  scheduled=false;
  const box=$('quick');
  box.hidden=page==='science'?!science.querySelector('input,select'):page!=='hiring'&&
    (page!=='new'||city.hidden&&advanced.hidden);
  if(box.hidden&&dialog.open)dialog.close();
  if(box.hidden)return;
  fields(dialog.open&&!search.hidden);
  $('quick-count').textContent=pins.length+' / 3';
  const rows=$('quick-rows');
  for(const [index,pin] of pins.entries()){
   const old=rows.children[index];
   if(old?.dataset.quick===pin.key)row(pin,index,old);
   else if(old)old.replaceWith(row(pin,index));else rows.append(row(pin,index));
  }
  while(rows.childElementCount>pins.length)rows.lastElementChild.remove();
  if(dialog.open&&!search.hidden)list();
 }
 function schedule(){
  if(!scheduled){scheduled=true;requestAnimationFrame(sync);}
 }
 function list(){
  const groups=new Map(),q=search.value.trim().toLowerCase();
  for(const entry of registry.values()){
   if(!(entry.group+' '+entry.label+' '+entry.key).toLowerCase().includes(q))continue;
   if(!groups.has(entry.group))groups.set(entry.group,[]);
   groups.get(entry.group).push(entry);
  }
  const fragment=document.createDocumentFragment();
  for(const [group,items] of groups){
   const heading=document.createElement('h3');heading.textContent=group;fragment.append(heading);
   for(const item of items)fragment.append(button((pinned(item.key)?'✓ ':'')+item.label,item.label,()=>toggle(item)));
  }
  $('quick-list').replaceChildren(fragment.childNodes.length?fragment:'Совпадений нет');
 }
 bind('quick-add',()=>{
  $('quick-heading').textContent='Выбрать параметр';search.hidden=false;search.value='';
  fields(true);list();dialog.showModal();search.focus();
 });
 bind('quick-close',()=>dialog.close());search.oninput=list;
 function preview(){
  schedule();
  const out=$('launch-actual');
  try{
   const p=buildCityPlan(),speed=Number(p.movementSpeedMultiplier??1).toFixed(2);
   const comparison=p.factors.find(f=>f.path==='npc.generation');
   const versions=Object.values(p.generations||{});
   const names=comparison?.values.join(' / ')||[...new Set(versions)].map(v=>v+' × '+versions.filter(x=>x===v).length).join(', ')||'V1';
   const forecast=p.commerce?.forecast;
   const modified=Object.keys(p.design?.economy||{}).length;
   out.innerHTML='<strong'+(speed!=='1.00'?' class="edited"':'')+'>Перемещение ×'+speed+'</strong> · '+
    modeLabel(p)+' · '+esc(names)+(p.mode==='hybrid'?' + участники с моделью':'')+' · миров '+window.designLab.runs()+
    esc(window.designLab.marketSummary())+
    (forecast?' · прогноз V9 '+forecast.horizonPeriods+' пер. · доверие '+forecast.confidencePercent+'%'+
     (forecast.capAtBase?' · лимит цены включён':' · без базового лимита'):'')+
    (modified?' · изменено в экономике '+modified:'');
  }catch(error){out.textContent='Проверьте план · '+error.message;}
 }
 for(const root of [city,advanced,hiring,science]){
  for(const event of ['input','change'])root.addEventListener(event,schedule,true);
  new MutationObserver(records=>{
   if(records.some(r=>!r.target.closest?.('#quick')&&(r.type==='attributes'||[...r.addedNodes,...r.removedNodes].some(n=>
    n.nodeType===1&&(n.matches('select,input,option')||n.querySelector('select,input'))))))schedule();
  }).observe(root,{childList:true,subtree:true,attributes:true,attributeFilter:['disabled','hidden']});
 }
 api('/api/storage').then(data=>{pins=data.pins;loaded=true;$('quick-add').disabled=false;schedule();}).catch(alertError);
 $('quick-add').disabled=true;
 return {preview,navigate};
})();
