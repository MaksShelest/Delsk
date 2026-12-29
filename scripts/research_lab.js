/* Research presentation only. Author: Шелестов Максим Евгеньевич. */
'use strict';
const $=id=>document.getElementById(id), clone=x=>JSON.parse(JSON.stringify(x));
const esc=x=>String(x??'').replace(/[&<>"']/g,c=>({'&':'&amp;','<':'&lt;','>':'&gt;','"':'&quot;',"'":'&#39;'}[c]));
const labels={queued:'Ожидает',running:'Выполняется',succeeded:'Успешно завершён',failed:'Ошибка',interrupted:'Прерван',cancelled:'Прерван пользователем',timeout:'Таймаут',paused:'Пауза',completed:'Готово',exporting:'Сохранение файлов','waiting-model':'Ожидание модели',voting:'Голосование',checkpointing:'Сохранение точки восстановления','model-preflight':'Проверка модели'};
const money=n=>Number(n/100).toLocaleString('ru-RU',{maximumFractionDigits:2});
const bytes=n=>n>1048576?(n/1048576).toFixed(1)+' МБ':n>1024?(n/1024).toFixed(1)+' КБ':n+' Б';
let catalog,state={series:[]},draft,economy,scenario,profiles=[],members=[],customMembers=false,page='overview',selectedId=null,selected=new Set(),detailTab='overview',runsPage=0,worldPlayback=null,filePath='',fileCursor=0,journalCursor=0,diagAt=0,economyKey='',lastReport=null;
function alertError(e){
 if(e.selection&&e.selection!==attemptKey())return;
 $('error').textContent=String(e.message??e);$('error').hidden=false;
}
function notice(text){$('notice').textContent=text;$('notice').hidden=false;setTimeout(()=>$('notice').hidden=true,7000);}
async function copyText(text){
 await navigator.clipboard.writeText(text);
 notice('Скопировано');
}
async function api(path,data){
 const selection=page==='detail'&&data===undefined&&path.includes('?')?attemptKey():null;
 try{
  const r=await fetch(path,{method:data===undefined?'GET':'POST',headers:{'X-Lab-Token':token,'Content-Type':'application/json'},body:data===undefined?undefined:JSON.stringify(data)});
  if(r.status===403&&path!=='/api/version')checkVersion();
  const result=await r.json();if(!r.ok)throw Object.assign(Error(result.error??r.status),{details:result.details});return result;
 }catch(error){error.selection=selection;throw error;}
}
const attemptParams=()=>({id:selectedId,job:$('job').value,attempt:$('attempt').value});
const query=(path,args)=>path+'?'+new URLSearchParams(args);
function currentSeries(){return state.series.find(s=>s.id===selectedId);}
function currentJob(){return currentSeries()?.jobs.find(j=>j.id===$('job').value);}
function prefix(){return 'runs/'+$('job').value+'/'+$('attempt').value+'/';}
function bind(id,fn){$(id).addEventListener('click',async e=>{try{$('error').hidden=true;await fn(e);}catch(error){alertError(error);}});}
function table(headers,rows){return '<div class="table-wrap"><table><thead><tr>'+headers.map(h=>'<th>'+esc(h)+'</th>').join('')+'</tr></thead><tbody>'+rows.map(r=>'<tr>'+r.map(v=>'<td>'+v+'</td>').join('')+'</tr>').join('')+'</tbody></table></div>';}
function selectNavigation(navPage){
 document.querySelectorAll('nav [data-page]').forEach(button=>{
  const active=button.dataset.page===navPage;
  button.classList.toggle('active',active);
  if(active)button.setAttribute('aria-current','page');else button.removeAttribute('aria-current');
 });
}
async function showPage(name){
 if(page==='detail'&&name!=='detail'){$('analysis').dataset.selection='';selectionEpoch++;}
 const changed=page!==name;page=name;document.querySelectorAll('.page').forEach(p=>p.hidden=p.id!=='page-'+name);
 const navPage={detail:'catalog',science:'new',hiring:'new',profiles:'models'}[name]??name;
 selectNavigation(navPage);
 window.quickLab?.navigate(name);
 $('breadcrumb').textContent=({overview:'Обзор',catalog:'Результаты',queue:'Очередь',new:'Новое исследование',detail:'Результаты / Исследование',science:'Сравнение условий',hiring:'Интеллект агентов / Найм',profiles:'Настройки / Экономика',resources:'Ресурсы',models:'Настройки'}[name]??name);
 if(name!=='detail')stopPlayback();
 if(name==='catalog')renderCatalog();
 if(name==='overview')renderOverview();
 if(name==='resources')renderResources(true);
 if(name==='queue')renderQueue();
 if(name==='new')syncPlan();
 if(name==='models'||name==='profiles')await loadProfiles();
 if(name==='detail'){renderDetail();await loadDetailTab();}
 if(name==='science'&&window.scienceShow)await window.scienceShow();
 if(changed)window.scrollTo(0,0);
}
document.addEventListener('click',e=>{
 const nav=e.target.closest('[data-page]');if(nav){
  e.preventDefault();
  if(nav.dataset.page==='new'){$('city-form').hidden=true;showAdvanced(false);}
  showPage(nav.dataset.page).catch(alertError);
 }
 const queue=e.target.closest('[data-queue]');if(queue)api('/api/'+queue.dataset.queue,{}).then(refresh).catch(alertError);
 const control=e.target.closest('[data-control]');if(control){
  if(control.dataset.control==='cancelled'&&!confirm(control.dataset.job?'Отменить только этот мир? Остальные продолжат работу.':'Остановить активные миры серии и приостановить очередь? Частичные файлы сохранятся. Этот прогон не войдёт в статистику.'))return;
  api('/api/control',{id:control.dataset.series??selectedId,action:control.dataset.control,job:control.dataset.job,attempt:control.dataset.attempt?Number(control.dataset.attempt):undefined}).then(refresh).catch(alertError);
 }
});
function tab(container,base,cls,name){
 document.querySelectorAll('#'+container+' button').forEach(b=>b.classList.toggle('active',b.dataset.tab===name));
 document.querySelectorAll('.'+cls).forEach(p=>p.hidden=p.id!==base+name);
}
$('setup-tabs').addEventListener('click',e=>{if(e.target.dataset.tab){tab('setup-tabs','setup-','setup-panel',e.target.dataset.tab);if(e.target.dataset.tab==='json')syncPlan();}});
function setDetailTab(name){detailTab=name;tab('detail-tabs','detail-','detail-panel',name);}
$('detail-tabs').addEventListener('click',e=>{if(e.target.dataset.tab){setDetailTab(e.target.dataset.tab);loadDetailTab().catch(alertError);}});
function integer(value,min,max,label){const n=Number(value);if(!/^[0-9]+$/.test(String(value))||!Number.isSafeInteger(n)||n<min||n>max)throw Error(label+': целое число '+min+'–'+max);return n;}
function parsePlan(text){
 const result=JSON.parse(text);let at=0;
 const whitespace=()=>{while(at<text.length&&/\s/.test(text[at]))at++;};
 function string(){
  const start=at++;while(text[at]!=='"'){if(text[at]==='\\')at+=2;else at++;}
  at++;return JSON.parse(text.slice(start,at));
 }
 function value(){
  whitespace();
  if(text[at]==='{'){
   at++;whitespace();const keys=new Set();
   while(text[at]!=='}'){
    const key=string();if(keys.has(key))throw Error('Повторяющийся ключ JSON: '+key);keys.add(key);
    whitespace();at++;value();whitespace();if(text[at]!==',')break;at++;whitespace();
   }at++;
  }else if(text[at]==='['){
   at++;whitespace();while(text[at]!==']'){value();whitespace();if(text[at]!==',')break;at++;}at++;
  }else if(text[at]==='"')string();
  else{
   const start=at;while(at<text.length&&!/[\s,}\]]/.test(text[at]))at++;
   const raw=text.slice(start,at),number=Number(raw);
   if(Number.isInteger(number)&&!Number.isSafeInteger(number))throw Error('JSON-число выходит за точность интерфейса: '+raw);
  }
 }
 value();return result;
}
function minor(value){
 if(!/^[0-9]+([.,][0-9]{1,2})?$/.test(value))throw Error('Деньги: не более двух знаков после запятой');
 const [whole,part='']=value.replace(',','.').split('.');const n=BigInt(whole)*100n+BigInt(part.padEnd(2,'0'));if(n>BigInt(Number.MAX_SAFE_INTEGER))throw Error('Слишком большая сумма');return Number(n);
}
function modeLabel(plan){
 if(plan.hiring)return 'Задача найма';
 return plan.researchMode==='fast'?'Быстрый · без потиковой проверки':'Научный · потиковая проверка';
}
function readMode(plan){
 const value=plan.researchMode===undefined?'scientific':plan.researchMode;
 if(!['fast','scientific'].includes(value))throw Error('Неизвестный режим исследования');
 return value;
}
const cityMode=()=>document.querySelector('[name="city-research-mode"]:checked').value;
function formPlan(){
 const result=clone(draft);
 result.id=$('experiment-name').value.trim();result.scenario=$('map').value;
 result.ticks=integer($('ticks').value,1,draft.ordinaryNpcCount?1000000:10000,'Тики');result.repetitions=integer($('repetitions').value,1,500,'Повторы');
 const seeds=$('seeds').value.split(',').map(s=>s.trim());if(seeds.some(s=>!s))throw Error('Укажите каждый seed без пустых значений');
 result.seeds=seeds.map(s=>integer(s,0,Number.MAX_SAFE_INTEGER,'Seed'));
 result.timeoutSeconds=$('timeout').value?integer($('timeout').value,1,14400,'Лимит времени'):null;
 result.mode=$('mode').value;result.researchMode=$('advanced-research-mode').value;
 if($('advanced-diary').value!=='strategic'||'decisionJournal' in result)result.decisionJournal=$('advanced-diary').value;
 const recording=$('recording').value;if(recording)result.recording=recording;else delete result.recording;
 if(economy&&!result.ordinaryNpcCount)result.economyData=clone(economy);
 if(customMembers)result.participants=clone(members);
 else delete result.participants;

 if(result.mode==='hybrid'&&!result.modelStudy&&!result.modelTiming){
  const bindings={};let timeout=1000;
  document.querySelectorAll('[data-member-model]').forEach(select=>{
   const id=select.dataset.memberModel,profile=profiles.find(p=>p.id===select.value);
   bindings[id]=profile?profile.value.ollama:null;timeout=Math.max(timeout,profile?.value.runtime?.timeoutMilliseconds??1000);
  });
  if(Object.values(bindings).some(Boolean)){delete result.modelConfig;result.modelData={ollama:{endpoint:'http://127.0.0.1:11434/',model:'qwen3.5:4b'},policy:{minimumIntervalTicks:30,applyDelayTicks:2,decisionTtlTicks:2,budgetPeriodTicks:120,maximumRequestsPerPeriod:2},runtime:{queueCapacity:3,timeoutMilliseconds:timeout},bindings};}
  else if(!result.modelData&&!result.modelConfig)throw Error('Выберите профиль хотя бы одной реальной модели во вкладке «Участники»');
 }else if(result.mode==='algorithmic'){delete result.modelData;delete result.modelConfig;delete result.modelProvider;delete result.modelStudy;delete result.modelTiming;}
 return result;
}
function syncPlan(){try{const p=formPlan();$('plan').value=JSON.stringify(p,null,2);let count=p.seeds.length*p.repetitions;for(const f of p.factors)count*=f.values?.length??1;$('estimate').textContent='Запланировано прогонов: '+count+' · '+p.ticks+' тиков · '+(p.mode==='algorithmic'?'алгоритмы':'гибрид');}catch(e){$('estimate').textContent=e.message;}}
async function setPlan(plan){
 const mapSelect=$('map');
 if(![...mapSelect.options].some(o=>o.value===plan.scenario)){
  const choice=catalog.city?.maps.find(m=>m.path===plan.scenario||m.historical?.path===plan.scenario);
  if(choice)mapSelect.add(new Option(choice.label,plan.scenario));
 }
 $('advanced-diary').value=plan.decisionJournal??'strategic';$('advanced-research-mode').value=readMode(plan);draft=clone(plan);$('experiment-name').value=plan.id;$('map').value=plan.scenario;$('ticks').value=plan.ticks;$('seeds').value=plan.seeds.join(', ');$('repetitions').value=plan.repetitions;$('timeout').value=plan.timeoutSeconds??'';$('mode').value=plan.mode;$('recording').value=['brief','normal','detailed'].includes(plan.recording)?plan.recording:'';
 $('ticks').max=plan.ordinaryNpcCount?1000000:10000;
 const c=await api(query('/api/config',{map:plan.scenario}));scenario=c.scenario;economy=clone(plan.economyData??c.economy);if(!plan.economyData&&!plan.ordinaryNpcCount)draft.economy=c.economyPath;
 customMembers=!!plan.participants;members=plan.participants?clone(plan.participants):scenario.participants.map((m,i)=>({id:m.id,cashMinor:economy.world.startingCashMinor,inventoryCapacity:economy.world.personalInventoryCapacity,position:m.position,preferredInput:m.publicPreferenceItem||(['grain','wood'][i%2]),difficulty:'Medium'}));
 $('npc-count').value=members.length-1;renderMembers();renderEconomy();renderFactors();syncPlan();
}
function renderMembers(){
 $('members').innerHTML=members.map((m,i)=>'<div class="member"><h3>'+(i?'NPC '+i:'Человек · пассивный слот')+'</h3><div class="member-grid">'+
 '<label>Деньги, монеты<input data-member="'+i+'" data-key="cashMinor" value="'+esc((m.cashMinor/100).toFixed(2))+'"></label>'+
 '<label>Вместимость<input type="number" data-member="'+i+'" data-key="inventoryCapacity" value="'+m.inventoryCapacity+'"></label>'+
 '<label>Старт X<input type="number" data-member="'+i+'" data-key="x" value="'+m.position.x+'"></label><label>Старт Z<input type="number" data-member="'+i+'" data-key="z" value="'+m.position.z+'"></label>'+
 '<label>Предпочтение<select data-member="'+i+'" data-key="preferredInput">'+[...new Set(scenario.resourceNodes.map(n=>n.itemId))].map(item=>'<option '+(item===m.preferredInput?'selected':'')+'>'+esc(item)+'</option>').join('')+'</select></label>'+
 '<label>Сложность<select data-member="'+i+'" data-key="difficulty">'+['Easy','Medium','Hard'].map(item=>'<option '+(item===(m.difficulty??'Medium')?'selected':'')+'>'+item+'</option>').join('')+'</select></label>'+
 (i?'<label>Управление<select data-member-model="'+m.id+'"><option value="">Алгоритм</option>'+profiles.filter(p=>p.kind==='model').map(p=>'<option value="'+p.id+'">'+esc(p.name)+'</option>').join('')+'</select></label>':'')+'</div></div>').join('');
}
$('members').addEventListener('change',e=>{try{if(e.target.dataset.memberModel){syncPlan();return;}if(e.target.dataset.member===undefined)return;
 const m=members[Number(e.target.dataset.member)],key=e.target.dataset.key,value=e.target.value;
 if(key==='cashMinor')m[key]=minor(value);
 else if(key==='x'||key==='z')m.position[key]=integer(value,0,(key==='x'?scenario.mapWidth:scenario.mapHeight)-1,'Старт');
 else if(key==='inventoryCapacity')m[key]=integer(value,1,1000000000,'Вместимость');else m[key]=value;
 customMembers=true;syncPlan();
 }catch(err){alertError(err);e.target.focus();}});
$('npc-count').addEventListener('change',()=>{
 try{
 const count=integer($('npc-count').value,1,15,'NPC')+1;if(count===members.length)return;const blocked=new Set(scenario.blockedCells.map(c=>c.x+','+c.z));
 while(members.length<count){
  const occupied=new Set(members.map(m=>m.position.x+','+m.position.z));let position;
  const base=scenario.capitalDemand?.terminal??members[0].position;
  const cells=[];for(let x=0;x<scenario.mapWidth;x++)for(let z=0;z<scenario.mapHeight;z++)if(!blocked.has(x+','+z)&&!occupied.has(x+','+z))cells.push({x,z});
  cells.sort((a,b)=>(Math.abs(a.x-base.x)+Math.abs(a.z-base.z))-(Math.abs(b.x-base.x)+Math.abs(b.z-base.z)));position=cells[0];
  if(!position)throw Error('Нет свободной стартовой клетки');members.push({id:members.length+1,cashMinor:economy.world.startingCashMinor,inventoryCapacity:economy.world.personalInventoryCapacity,position,preferredInput:members.length%2?'wood':'grain',difficulty:'Medium'});
 }
 members=members.slice(0,count);customMembers=true;renderMembers();syncPlan();
 }catch(e){alertError(e);}
});
function renderEconomy(){
 const needle=$('economy-search').value.toLowerCase();let output='';
 function fields(node,path){
  let html='';for(const [key,v] of Object.entries(node)){
   const full=path+'.'+key;if(Array.isArray(v)||v===null)continue;
   if(typeof v==='object'){html+=fields(v,full);continue;}
   if(!full.toLowerCase().includes(needle))continue;
   html+='<div class="economy-field"><label>'+esc(full)+(typeof v==='boolean'?'<select data-economy="'+esc(full)+'"><option value="true" '+(v?'selected':'')+'>true</option><option value="false" '+(!v?'selected':'')+'>false</option></select>':'<input data-economy="'+esc(full)+'" data-type="'+typeof v+'" value="'+esc(v)+'">')+'</label></div>';
  }return html;
 }
 for(const key of ['world','npc']){const html=fields(economy[key],key);if(html)output+='<details class="economy-section" open><summary>'+esc(key==='world'?'Мир и хозяйство':'Поведение NPC')+'</summary><div class="form-grid">'+html+'</div></details>';}
 $('economy-fields').innerHTML=output;
}
$('economy-search').addEventListener('input',renderEconomy);
$('economy-fields').addEventListener('change',e=>{try{if(!e.target.dataset.economy)return;let node=economy;const parts=e.target.dataset.economy.split('.'),key=parts.pop();for(const p of parts)node=node[p];
 node[key]=typeof node[key]==='boolean'?e.target.value==='true':typeof node[key]==='number'?integer(e.target.value,0,Number.MAX_SAFE_INTEGER,key):e.target.value;syncPlan();
 }catch(err){alertError(err);}});
function renderFactors(){
 $('factors').innerHTML=draft.factors.map((f,i)=>'<span class="factor-chip">'+esc(catalog.factorLabels[f.path]??f.path)+' · '+esc(JSON.stringify(f.values??f.range))+'<button data-remove-factor="'+i+'" aria-label="Убрать '+esc(catalog.factorLabels[f.path]??f.path)+'">×</button></span>').join('');
}
$('factors').addEventListener('click',e=>{if(e.target.dataset.removeFactor!==undefined){draft.factors.splice(Number(e.target.dataset.removeFactor),1);renderFactors();syncPlan();}});
bind('add-factor',()=>{
 const path=$('factor').value,kind=typeof catalog.factors[path][0];
 const values=$('factor-values').value.split(',').map(s=>{s=s.trim();if(kind==='boolean'){if(!['true','false'].includes(s))throw Error('Используйте true или false');return s==='true';}return kind==='number'?integer(s,0,1000000000,'Фактор'):s;});
 draft.factors=draft.factors.filter(f=>f.path!==path);draft.factors.push({path,values});renderFactors();syncPlan();
});
['experiment-name','ticks','seeds','repetitions','timeout','mode','recording','advanced-research-mode','advanced-diary'].forEach(id=>$(id).addEventListener('input',syncPlan));
$('map').addEventListener('change',()=>{const p=formPlan();delete p.participants;delete p.economyData;delete p.economyName;setPlan(p).catch(alertError);});
$('preset').addEventListener('change',()=>{const p=catalog.presets.find(p=>p.id===$('preset').value);$('preset-description').textContent=p.description;setPlan(p.plan).catch(alertError);});
bind('apply-json',()=>setPlan(parsePlan($('plan').value)));
async function queue(run){const plan=formPlan();
 if(plan.recording==='detailed'&&plan.ticks>=1000&&!confirm('Подробная запись хранит кадр мира на каждый тик. При '+plan.ticks+' тиках это может занять сотни мегабайт. Продолжить?'))return;
 $('run').disabled=$('queue').disabled=true;try{
 const r=await api('/api/queue',plan);if(run)await api('/api/start',{});await refresh();selectedId=r.id;runsPage=0;await showPage('detail');
 }finally{$('run').disabled=$('queue').disabled=false;}}
bind('run',()=>queue(true));bind('queue',()=>queue(false));
const retryStatuses=['failed','timeout','cancelled','interrupted'];
const typeLabels={city:'Экономика города',science:'Сравнение условий',hiring:'Скрытое правило найма',custom:'Свои условия'};
function seriesType(plan){return plan.hiring?'hiring':plan.science?'science':plan.id==='city-economy'?'city':'custom';}
function profileInfo(key){
 return catalog?.city?.profiles?.find(p=>p.key===key||p.id===key||key&&p.source===key);
}
function profileLabel(key){
 return profileInfo(key)?.name||key||'—';
}
function profileNote(status){
 return status==='historical'?'Историческая версия экономики':status==='current'&&!catalog.hostStale?'Актуальная':'';
}
function profileOptions(comparison=false){
 const options=catalog.city.profiles.filter(p=>p.choice!=null||p.industrialOpening||p.key==='historical'||
  !comparison&&(p.status==='custom'||p.status==='research'||p.status==='diagnostic'));
 return options.map(p=>{
  const extra=p.choice==null&&!p.industrialOpening&&p.status!=='custom';
  const suffix=p.labCurrent&&!catalog.hostStale?' — актуальная':'';
  return '<option value="'+esc(p.key)+'" '+(extra&&!comparison?'hidden ':'')+'title="'+esc(p.description+' · '+p.id)+'">'+esc(p.name+suffix)+'</option>';
 }).join('');
}
function archiveReason(p,map){
 if(p.key==='historical')return map?.historical?'':'Выберите карту «Малая долина» первой версии или «Лесной край».';
 if(p.choice!=null||p.status!=='historical')return '';
 if(p.key==='presentation'||p.key==='i4')return 'Используйте расширенные настройки и соответствующую исходную карту.';
 return p.source?'Исходный файл доступен в расширенных настройках. Для обычного старта эта версия не предназначена.':
  'Для этой архивной версии нет отдельного файла запуска. Она доступна в ранее сохранённых результатах.';
}
function extraProfiles(map){
 const target=$('extra-profiles');
 if(target.dataset.map===map.path)return;
 target.dataset.map=map.path;
 const groups={research:'Экспериментальные',diagnostic:'Диагностические',historical:'Исторические и архивные'};
 target.innerHTML=Object.entries(groups).map(([status,label])=>{
  const rows=catalog.city.profiles.filter(p=>p.choice==null&&!p.industrialOpening&&p.status===status);
  return '<details><summary>'+label+' · '+rows.length+'</summary>'+rows.map(p=>{
   const reason=archiveReason(p,map);
   return '<div><button type="button" class="quiet" data-base="'+esc(p.key)+'" '+(reason?'disabled':'')+'>'+esc(p.name)+'</button>'+
    '<small>'+esc(p.description)+'</small>'+(reason?'<small class="profile-reason">'+esc(reason)+'</small>':'')+'</div>';
  }).join('')+'</details>';
 }).join('');
}
$('extra-profiles').addEventListener('click',e=>{
 const button=e.target.closest('button[data-base]');
 if(!button||button.disabled)return;
 const select=$('city-profile');select.value=button.dataset.base;
 select.dispatchEvent(new Event('input',{bubbles:true}));
 select.dispatchEvent(new Event('change',{bubbles:true}));
 select.focus();
});
function cityBase(){
 const selected=$('city-profile').value;
 return selected==='custom'?catalog.city.plan.economy:selected;
}
function planEconomy(plan,job){
 const axis=job?.factors?.profile;
 const rebalance=job?.factors?.['world.rebalance'];
 const base=axis??(rebalance&&rebalance!=='control'?'ordinary-e2-'+rebalance:plan.economyData?.id??plan.economy);
 if(!job){
  const variants=plan.factors?.find(f=>f.path==='profile')?.values;
  if(variants?.length)return variants.map(profileLabel).join(' / ');
 }
 if(plan.economyName)return plan.economyName+' · '+profileLabel(base);
 if(Object.keys(plan.design?.economy??{}).length||plan.design&&Object.keys(job?.factors??{}).some(p=>p.startsWith('world.')))
  return profileLabel('custom')+' · '+profileLabel(base);
 return profileLabel(base);
}
function seriesMap(plan){
 return catalog?.city?.maps?.find(m=>m.path===plan.scenario||m.historical?.path===plan.scenario)?.label
  ??catalog?.maps?.find(m=>m.path===plan.scenario)?.label??plan.scenario;
}
function seriesModels(plan){
 if(plan.hiring?.ollama)return [plan.hiring.ollama.model];
 if(plan.mode!=='hybrid')return ['Алгоритмы'];
 const profiles=Object.values(plan.composition??{}).map(member=>member.model?.ollama?.model).filter(Boolean);
 const primary=plan.modelData?.openAi?.model??plan.modelData?.ollama?.model;
 return [...new Set([primary,...profiles].filter(Boolean))].concat(primary||profiles.length?[]:['Гибридный профиль']);
}
function openButton(s, job, label=s.name??s.plan.id){
 return '<button type="button" data-open="'+esc(s.id)+'"'+(job?' data-open-job="'+esc(job.id)+'"':'')+'>'+esc(label)+'</button>';
}
const renderedContent=new WeakMap();
function setContent(id,html){
 const element=$(id);
 if(renderedContent.get(element)===html)return;
 const opened=new Set([...element.querySelectorAll('.run-tech[open]')].map(panel=>panel.dataset.run));
 element.innerHTML=html;renderedContent.set(element,html);
 if(opened.size)element.querySelectorAll('.run-tech').forEach(panel=>panel.open=opened.has(panel.dataset.run));
}
function renderOverview(){
 const jobs=state.series.flatMap(s=>s.jobs);
 const waiting=jobs.filter(j=>j.status==='queued').length;
 const active=jobs.filter(j=>j.status==='running').length;
 $('overview-queue').textContent=waiting+' ожидают · '+active+' выполняется';
 const recent=state.series.findLast(s=>!s.archived&&s.jobs.length&&s.jobs.every(j=>j.status==='succeeded'));
 setContent('recent-result',recent?'<p>'+esc(typeLabels[seriesType(recent.plan)])+' · '+esc(seriesMap(recent.plan))+' · '+modeLabel(recent.plan)+'</p>'+openButton(recent):'<p>Здесь появится успешно завершённая серия.</p>');
}
const queuePageSize=50;
let queuePage=0;
function renderQueue(){
 const rows=state.series.filter(s=>!s.archived).flatMap(s=>s.jobs.map(j=>[s,j]));
 const active=rows.filter(([,j])=>j.status==='running');
 setContent('active-run',active.length?active.map(([s,j])=>{
  const p=j.progress;
  const target=' data-series="'+esc(s.id)+'" data-job="'+esc(j.id)+'" data-attempt="'+j.attempt+'"';
  const controls=s.plan.hiring?'':'<div class="button-row">'+[[p?.status==='paused'?'running':'paused',p?.status==='paused'?'Продолжить прогон':'Пауза прогона'],['cancelled','Отменить только мир']].map(([action,label])=>'<button data-control="'+action+'"'+target+'>'+label+'</button>').join('')+
    '<button data-control="cancelled" data-series="'+esc(s.id)+'">Остановить '+(active.length===1?'прогон':'миры серии')+' и приостановить очередь</button></div>';
  const speed=s.jobs.length>1?' · серия за 30 с '+seriesRate(s.jobs):'';
  return '<article class="panel"><div class="section-title"><h2>Активный прогон</h2>'+openButton(s,j,'Управление прогоном')+'</div><p>'+esc(s.name??s.plan.id)+' · '+modeLabel(s.plan)+' · '+esc(j.id)+' · seed '+j.seed+' · попытка '+j.attempt+' · готово '+s.jobs.filter(run=>run.status==='succeeded').length+' / '+s.jobs.length+speed+'</p>'+performanceFacts(p,s,j)+controls+'</article>';
 }).join(''):'<div class="panel"><h2>Активный прогон</h2><p>Сейчас ни один прогон не выполняется.</p></div>');
 window.DelskAutomation?.worlds(active);
 const waiting=rows.filter(([,j])=>j.status==='queued'||retryStatuses.includes(j.status));
 const pages=Math.max(1,Math.ceil(waiting.length/queuePageSize));
 queuePage=Math.min(queuePage,pages-1);
 const visible=waiting.slice(queuePage*queuePageSize,(queuePage+1)*queuePageSize);
 $('queue-pagination').hidden=pages===1;
 $('queue-page').textContent=(queuePage+1)+' / '+pages+' · заданий '+waiting.length;
 $('queue-prev').disabled=queuePage===0;$('queue-next').disabled=queuePage+1===pages;
 setContent('queue-list',visible.length?table(['Исследование','Прогон','Состояние','Причина'],visible.map(([s,j])=>[
  openButton(s,j),esc(j.id),esc(labels[j.status]??j.status),esc(j.error??'—')
 ])):'<p>Ожидающих или неуспешных прогонов нет.</p>');
 $('queue-retry').hidden=!waiting.some(([,j])=>retryStatuses.includes(j.status));
 const start=$('page-queue').querySelector('[data-queue=start]');
 start.textContent=state.paused?'Продолжить очередь':'Запустить очередь';
 start.disabled=!waiting.some(([,j])=>j.status==='queued')||state.running&&!state.paused;
 $('page-queue').querySelector('[data-queue=pause]').hidden=!state.running||state.paused;
}
bind('queue-prev',()=>{queuePage=Math.max(0,queuePage-1);renderQueue();});
bind('queue-next',()=>{queuePage++;renderQueue();});
function seriesStatus(s){
 const statuses=s.jobs.map(j=>j.status);
 return statuses.includes('running')?'running':statuses.every(x=>x==='succeeded')?'succeeded':
  retryStatuses.find(x=>statuses.includes(x))??'queued';
}
function renderCatalog(){
 const needle=$('search').value.toLowerCase(),archive=$('show-archive').checked;
 const map=$('filter-map'),model=$('filter-model');
 const populate=(select,values)=>{
  const old=select.value;
  setContent(select.id,'<option value="">Все</option>'+[...new Set(values)].filter(Boolean).sort().map(v=>'<option>'+esc(v)+'</option>').join(''));
  if([...select.options].some(o=>o.value===old))select.value=old;
 };
 populate(map,state.series.map(s=>seriesMap(s.plan)));
 populate(model,state.series.flatMap(s=>seriesModels(s.plan)));
 const type=$('filter-type').value, status=$('filter-status').value, date=$('filter-date').value;
 const rows=state.series.filter(s=>!!s.archived===archive&&((s.name??s.plan.id)+' '+s.id).toLowerCase().includes(needle)&&
  (!type||seriesType(s.plan)===type)&&(!status||seriesStatus(s)===status)&&(!map.value||seriesMap(s.plan)===map.value)&&
  (!model.value||seriesModels(s.plan).includes(model.value))&&(!date||samaraDate(s.createdSeconds)===date)).slice().reverse();
 const html=rows.length?rows.map(s=>{
  const completed=s.jobs.filter(j=>j.status==='succeeded').length,status=seriesStatus(s);
  return '<article class="card"><div class="card-top"><label class="inline"><input type="checkbox" name="series" value="'+esc(s.id)+'" aria-label="Выбрать '+esc(s.name??s.plan.id)+'">Сравнить</label><span class="pill '+status+'">'+esc(labels[status]??status)+'</span></div><h2>'+openButton(s)+'</h2><p>'+esc(typeLabels[seriesType(s.plan)])+' · '+esc(seriesMap(s.plan))+'</p><p>'+modeLabel(s.plan)+'</p><p>'+esc(planEconomy(s.plan))+' · ×'+Number(s.plan.movementSpeedMultiplier??1).toFixed(2)+'</p><p>'+s.plan.ticks+' тиков · '+s.plan.seeds.length+' seed · '+esc(seriesModels(s.plan).join(', '))+'</p><p>'+bytes(s.bytes??0)+' · Готово: '+completed+' / '+s.jobs.length+' · '+esc(samaraDate(s.createdSeconds)??'Дата не записана')+'</p></article>';
 }).join(''):'<div class="empty"><h2>Исследований по этим условиям нет</h2><button class="primary" data-page="new">Создать исследование</button></div>';
 setContent('catalog',html);
 $('catalog').querySelectorAll('input[name=series]').forEach(input=>input.checked=selected.has(input.value));
}
const dateFormat=new Intl.DateTimeFormat('sv-SE',{timeZone:'Europe/Samara',year:'numeric',month:'2-digit',day:'2-digit'});
function samaraDate(seconds){return seconds==null?null:dateFormat.format(seconds*1000);}
$('catalog').addEventListener('change',e=>{if(e.target.name==='series'){if(e.target.checked)selected.add(e.target.value);else selected.delete(e.target.value);}});
document.addEventListener('click',e=>{
 const button=e.target.closest('[data-open]');if(!button)return;
 const series=state.series.find(s=>s.id===button.dataset.open);if(!series)return;
 if(series.plan.science&&!button.dataset.openJob&&window.openScienceStudy){window.openScienceStudy(series.id).catch(alertError);return;}
 selectedId=series.id;runsPage=0;setDetailTab(button.dataset.openJob?'runs':'overview');
 $('detail-actions').open=false;
 $('job').replaceChildren();$('attempt').replaceChildren();
 if(button.dataset.openJob)$('job').add(new Option('',button.dataset.openJob));
 showPage('detail').catch(alertError);
});
for(const id of ['search','show-archive','filter-type','filter-status','filter-map','filter-model','filter-date'])$(id).addEventListener('input',renderCatalog);
async function refresh(){
 state=await api('/api/state');
 $('queue-status').textContent=state.paused?'Очередь на паузе':state.running?'Очередь работает':'Очередь свободна';
 if(page==='overview')renderOverview();
 if(page==='resources')renderResources();
 if(page==='new'&&$('machine-plan').open)previewResources();
 if(page==='queue')renderQueue();
 if(page==='catalog')renderCatalog();
 if(page==='detail')renderDetail();
 if(page==='science'&&window.scienceTick)await window.scienceTick();
}
let finalCardKey='';
let finalProgress=null;
function showFinalProgress(series,job){
 const key=attemptKey()+'/'+job.status;
 if(key===finalCardKey){
  if(finalProgress&&job.status==='timeout')setContent('live-progress',performanceFacts(finalProgress,series,job));
  return;
 }
 finalProgress=null;
 finalCardKey=key;
 $('live-progress').hidden=true;
 const path='runs/'+job.id+'/'+job.attempt+'/run-progress.json';
 api(query('/api/preview',{id:series.id,path})).then(file=>{
  if(finalCardKey!==key||key!==attemptKey()+'/'+currentJob()?.status)return;
  finalProgress=JSON.parse(file.text);
  setContent('live-progress',performanceFacts(finalProgress,series,job));
  $('live-progress').hidden=false;
 }).catch(()=>{ /* У ранних версий остаётся сводка попытки. */ });
}
function renderDetail(){
 const s=currentSeries();if(!s){showPage('catalog');return;}
 if($('detail-name').dataset.series!==s.id)$('attempt').replaceChildren();
 $('detail-name').textContent=s.name??s.plan.id;
 const sha=/^[0-9a-f]{40}$/.test(s.commit||'')?s.commit.slice(0,12):null;
 const verified=sha&&s.commitVerified&&s.build?.version===2&&s.build.reason==='verified'&&s.build.commit===s.commit;
 const build=verified?'Runner при постановке в очередь · Git '+sha:
  sha&&s.build?.version!==2?'Git репозитория '+sha+' · сборка Runner не подтверждена':'Коммит сборки Runner не подтверждён';
 $('detail-id').textContent=s.id+' · '+build;
 $('archive').textContent=s.archived?'Вернуть из архива':'В архив';
 const hiring=!!s.plan.hiring;
 const hiringTabs=['hiring','runs','files','diagnostics'];
 document.querySelectorAll('#detail-tabs [data-tab]').forEach(button=>{
  button.hidden=hiring?!hiringTabs.includes(button.dataset.tab):button.dataset.tab==='hiring';
 });
 $('world-inspection').hidden=$('inspect-world-3d').hidden=hiring;
 if(hiring&&($('detail-name').dataset.series!==s.id||!hiringTabs.includes(detailTab)))setDetailTab('hiring');
 if(!hiring&&detailTab==='hiring')setDetailTab('overview');
 $('detail-name').dataset.series=s.id;
 const active=s.jobs.find(j=>j.status==='running'&&j.id===$('job').value)||(!$('job').value?s.jobs.find(j=>j.status==='running'):null),p=active?.progress,completed=s.jobs.filter(j=>j.status==='succeeded').length;
 const old=$('job').value,html=s.jobs.map(j=>'<option value="'+esc(j.id)+'">'+esc(j.id)+' · '+labels[j.status]+'</option>').join('');
 if($('job').innerHTML!==html){$('job').innerHTML=html;if(s.jobs.some(j=>j.id===old))$('job').value=old;else $('job').value=(active??s.jobs[0]).id;updateAttempts();}
 const chosen=currentJob();
 if(chosen&&$('attempt').options.length!==chosen.attempt)updateAttempts();
 const latest=Number($('attempt').value)===chosen?.attempt;
 const selection=JSON.stringify(attemptParams());
 if($('analysis').dataset.selection!==selection){
  $('analysis').dataset.selection=selection;selectionEpoch++;
  $('analysis').open=false;$('analysis-text').hidden=true;$('analysis-text').value='';$('analysis-status').textContent='';
  filePath='';fileCursor=0;$('file-list').replaceChildren();clearPreview();
  window.DelskDiary?.reset();setContent('diagnostics','');$('journal').replaceChildren();$('metrics').replaceChildren();
  $('economy-report').replaceChildren();$('npc-report').replaceChildren();lastReport=null;economyKey='';
  $('error').hidden=true;
 }
 refreshStorage(latest?chosen?.status:'history');
 if(!active&&!hiring&&['overview','runs'].includes(detailTab)&&chosen?.attempt&&latest){
  showFinalProgress(s,chosen);
 }else{
  finalCardKey='';
  $('live-progress').hidden=!active||!latest;
  if(active&&latest)setContent('live-progress',performanceFacts(p,s,active));
 }
 $('analysis').hidden=!chosen?.attempt;
 const finalAttempt=chosen?.status==='succeeded'&&Number($('attempt').value)===chosen.attempt;
 $('series-bytes').textContent='Размер серии · '+(s.bytes!=null?bytes(s.bytes):'ещё не подсчитан')+
  ' · '+modeLabel(s.plan)+' · Перемещение ×'+Number(s.plan.movementSpeedMultiplier??1).toFixed(2);
 window.exportLab?.select();
 if(!hiring){
  const plan=s.plan,latest=Number($('attempt').value)===chosen?.attempt;
  const metrics=latest?chosen?.metrics:null;
  $('result-overview').innerHTML='<dl class="review-facts">'+[
   ['Серия',completed+' / '+s.jobs.length+' успешно'],['Карта',seriesMap(plan)],['Экономика',planEconomy(plan,chosen)],['Режим исследования',modeLabel(plan)],
   ['Перемещение','×'+Number(plan.movementSpeedMultiplier??1).toFixed(2)],
   ...(plan.cityTrial?citySwitches.map((k,i)=>[['Миграция','Дополнительная полка','Ротация','Стартовая тележка'][i],plan.cityTrial[k]===false?'Выкл.':'Вкл.']):[]),
   ...(plan.cityStrategy?[['Решения V14',plan.cityStrategy]]:[]),
   ...(plan.opening?.industrialTrial?[['Прогрессия 1.17',plan.opening.industrialTrial]]:[]),
   ...(plan.opening?.livingTrial?[['Экономика 1.16',plan.opening.livingTrial]]:[]),
   ...(plan.opening?.productionTrial?[['Производство',plan.opening.productionTrial]]:[]),['Источник решений',seriesModels(plan).join(', ')],['Горизонт',plan.ticks+' тиков'],
   ['Seed',chosen?.seed],['Попытка',$('attempt').value],['Состояние',latest?labels[chosen?.status]:'Историческая попытка'],
   ['Достигнутый тик',metrics?.ticks],['Капитал города',coins(metrics?.capitalMinor)],['Выпуск, единиц',metrics?.producedUnits],
   ['Момент измерения',plan.measurementTick==null?'Финал':'Тик '+plan.measurementTick]
  ].map(([label,value])=>'<dt>'+esc(label)+'</dt><dd>'+esc(value==null||value===''?'—':value)+'</dd>').join('')+'</dl>'+
  failureCard(chosen,Number($('attempt').value))+
  (s.publicationError?'<p>Сводка серии не опубликована · '+esc(s.publicationError)+'</p>':'')+
  (latest?'':'<p>Метрики этой попытки доступны в разделах экономики, диагностики и файлов.</p>');
 }
 $('world-context').textContent=chosen?'Прогон '+chosen.id+' · попытка '+($('attempt').value||'—')+' · seed '+chosen.seed:'Выберите прогон и попытку.';
 $('world-inspection').disabled=$('inspect-world-3d').disabled=!$('attempt').value;
 $('resume-checkpoint').hidden=!(currentJob()?.resumeAttempts||[]).includes(Number($('attempt').value));
 if(detailTab==='hiring')loadHiring().catch(alertError);
 if((detailTab==='analysis'||detailTab==='npc')&&$('attempt').value)loadEconomy().catch(alertError);
 if(detailTab==='analysis'&&$('attempt').value)chart().catch(alertError);
 if(detailTab==='diagnostics'&&Date.now()-diagAt>3000){diagAt=Date.now();loadDiagnostics().catch(alertError);}
 const jobs=s.jobs.slice(runsPage*50,runsPage*50+50);
 $('runs').innerHTML=table(['Прогон','Seed','Факторы','Состояние','Попыток','Результат'],jobs.map(j=>[
 '<button data-select-job="'+esc(j.id)+'">'+esc(j.id)+'</button>',esc(j.seed),esc(JSON.stringify(j.factors)), '<span data-status="'+j.status+'" class="pill '+j.status+'">'+labels[j.status]+'</span>',j.attempt,esc(j.error??(j.metrics?.strategy?.evidence==='NoAppliedModelDecision'?'Нет применённых решений модели':j.metrics?(hiring?'Сводка найма':'Капитал '+money(j.metrics.capitalMinor)+' мон.'):'—'))]));
 $('runs-page').textContent=(runsPage+1)+' / '+Math.max(1,Math.ceil(s.jobs.length/50));
 document.querySelectorAll('#page-detail [data-control]').forEach(b=>{
  if(active&&b.dataset.control!=='cancelled'){b.dataset.job=active.id;b.dataset.attempt=active.attempt;}
  if(b.dataset.control==='cancelled')b.textContent='Остановить серию и приостановить очередь';
  b.hidden=hiring||!active||(b.dataset.control==='running'&&p?.status!=='paused')||(b.dataset.control==='paused'&&p?.status==='paused');
 });
}
function updateAttempts(){
 const job=currentJob();if(!job)return;
 const select=$('attempt'),scope=JSON.stringify([selectedId,job.id]);
 const previous=select.dataset.scope===scope?Number(select.value):0;
 select.dataset.scope=scope;
 select.replaceChildren(...Array.from({length:job.attempt},(_,i)=>new Option(String(i+1))));
 select.value=String(previous&&previous<=job.attempt?previous:job.attempt);
 $('world-slider').max=job.progress?.tick??job.metrics?.ticks??job.ticks;
}
$('job').addEventListener('change',()=>{ $('attempt').value='';updateAttempts();renderDetail();loadDetailTab().catch(alertError);});
$('attempt').addEventListener('change',()=>{renderDetail();loadDetailTab().catch(alertError);});
bind('resume-checkpoint',async()=>{await api('/api/resume-attempt',attemptParams());$('attempt').value='';await refresh();});
$('runs').addEventListener('click',e=>{const b=e.target.closest('[data-select-job]');if(b){$('job').value=b.dataset.selectJob;$('job').dispatchEvent(new Event('change'));}});
bind('runs-prev',()=>{runsPage=Math.max(0,runsPage-1);renderDetail();});bind('runs-next',()=>{runsPage=Math.min(Math.ceil(currentSeries().jobs.length/50)-1,runsPage+1);renderDetail();});
async function manage(action,extra={}){return api('/api/manage',{action,id:selectedId,...extra});}
bind('rename',async()=>{const name=prompt('Новое название',currentSeries().name??currentSeries().plan.id);if(name){await manage('rename',{name});await refresh();}});
bind('archive',async()=>{await manage(currentSeries().archived?'restore':'archive');await refresh();await showPage('catalog');});
bind('duplicate',async()=>{const r=await manage('duplicate');
 if(r.plan.hiring){setHiringForm(r.plan);await showPage('hiring');return;}
 if(r.plan.id==='city-economy'&&setCityForm(r.plan)){await showPage('new');openCityForm();return;}
 await setPlan(r.plan);await showPage('new');showAdvanced(true);
});
bind('delete',async()=>{if(confirm('Удалить опыт и все его файлы с диска?')){await manage('delete');selected.delete(selectedId);await refresh();await showPage('catalog');}});
bind('bulk-delete',async()=>{if(!selected.size)throw Error('Выберите опыты');if(confirm('Удалить выбранные опыты и все их файлы с диска?')){await api('/api/manage',{action:'delete',selected:[...selected]});selected.clear();await refresh();}});
function saveBlob(blob,name){
 const link=document.createElement('a');link.href=URL.createObjectURL(blob);link.download=name;
 link.click();setTimeout(()=>URL.revokeObjectURL(link.href),30000);
}
async function download(url,name){
 const key=page==='detail'?attemptKey():null;
 const current=()=>!key||key===attemptKey();
 try{
  const r=await fetch(url,{headers:{'X-Lab-Token':token}});
  if(!r.ok){const e=await r.json();throw Object.assign(Error(e.error),{details:e.details});}
  const blob=await r.blob();
  if(current())saveBlob(blob,name);
 }catch(error){if(current())throw error;}
}
bind('inspect-world-3d',async()=>{
 const selection=attemptParams();
 if(!selection.attempt)throw Error('Выберите записанную попытку');
 const info=await api(query('/api/inspection',selection));
 $('inspection-details').textContent=info.series+' · '+info.job+' · попытка '+info.attempt+' · seed '+info.seed+' · достигнутый тик '+(info.horizon??'—');
 const select=$('inspection-tick');
 select.replaceChildren(...info.points.map(point=>new Option('t'+point.tick+(point.votingPending?' · открытое голосование':''),String(point.tick))));
 select.selectedIndex=select.options.length-1;
 $('inspection-download').disabled=!select.options.length;
 $('inspection-help').textContent=select.options.length?'В главном меню Delsk Debug или Developer откройте «Исследовательские инструменты» → «Исследовать мир в 3D» и выберите этот файл.':'Для этой попытки пока нет устойчивой контрольной точки.';
 const entered=$('inspection-explicit-tick');
 $('inspection-arbitrary').hidden=!info.canReconstruct;
 entered.value='';
 entered.max=info.horizon;
 $('inspection-download').onclick=async()=>{
  const tick=entered.value||select.value;
  $('inspection-download').disabled=true;
  $('inspection-help').textContent='Готовлю проверенное состояние…';
  try{
   await download(query('/api/inspection/download',{...selection,tick}),'world-t'+tick+'.delsk-inspection');
   $('inspection-help').textContent='В главном меню Delsk Debug или Developer откройте «Исследовательские инструменты» → «Исследовать мир в 3D» и выберите этот файл.';
  }catch(error){$('inspection-help').textContent=String(error.message??error);}
  finally{$('inspection-download').disabled=false;}
 };
 $('inspection-dialog').showModal();
});
bind('evidence-zip',()=>download('/evidence-zip/'+encodeURIComponent(selectedId)+'.zip','evidence.zip'));
bind('zip',()=>download('/archives/'+encodeURIComponent(selectedId)+'.zip',selectedId+'.zip'));
function humanPolicy(policy){return policy?.human==='algorithmic'?'Алгоритмическое управление':'Только голосование';}
function compareIndustry(data){
 const pairs=data.pairedRightMinusLeft.filter(p=>p.left[1]==='arm-0'&&p.left[0]===p.right[0]&&p.differences.advancePct?.n);
 if(!pairs.length)return '';
 const groups=new Map(data.groups.map(g=>[g.series+'/'+g.arm,g.factors??{}]));
 const fields=[['С грузом, тики','ownerLoadedTicks'],['Добыча, тики','ownerHarvestTicks'],['Мощность, п. п.','capacityPct'],
  ['Выпуск, ед.','producedUnits'],['Продажи продукции','productSalesMinor'],['Логистика','logisticsMinor'],
  ['Перевозчикам','servicePaidMinor'],['Инвестиции','investmentMinor'],['Операционный результат','operatingCashProfitMinor']];
 const rows=pairs.map(p=>{
  const control=groups.get(p.left.join('/')),variant=groups.get(p.right.join('/'));
  const label=window.designLab.contrast(control,variant);
  return [esc(p.right[0]+' / '+p.right[1])+'<br>'+esc(label),p.independentSeeds,...fields.map(([,key])=>{
   const v=p.differences[key]?.median;
   return v==null?'—':(v>0?'+':'')+(key.endsWith('Minor')?money(v):v.toLocaleString('ru-RU',{maximumFractionDigits:2}));
  })];
 });
 return '<h3>Эффект изменения условий</h3><p>Медиана парных разностей по совпавшим seed и повторам. Из варианта вычтен первый вариант серии (arm-0). Денежные суммы в монетах. Операционный результат не учитывает инвестиции. Сравнение нескольких изменений сразу показывает их совокупный эффект.</p>'+
  table(['Вариант','Seed',...fields.map(f=>f[0])],rows);
}
bind('compare',async()=>{
 if(!selected.size)throw Error('Выберите опыты');
 const data=await api('/api/compare',{selected:[...selected]});
 const fields=[['Капитал, монеты','capitalMinor',money],['Деньги, монеты','cashMinor',money],['Занятость','employment'],['Выпуск','producedUnits'],['Предприятия','productionBuildings'],['Техника','vehicles'],['XP','industrialXp']];
 $('comparison').innerHTML='<div class="panel"><h2>Сравнение выбранных серий</h2>'+table(['Опыт / вариант','Человеческий участник','Точка','Завершено',...fields.map(f=>f[0])],data.groups.map(g=>[esc(g.series+' / '+g.arm),humanPolicy(g.electionPolicy),g.measurementTick==null?'Итог':'t'+g.measurementTick,g.complete,...fields.map(([,key,format])=>{const value=g.metrics[key]?.median;return value==null?'—':esc(format?format(value):value);})]))+compareIndustry(data)+'<p class="muted">Парных сравнений '+data.pairedRightMinusLeft.length+'. Повторы одного seed не являются независимой выборкой.</p><details><summary>Все парные разности в JSON</summary><pre></pre></details></div>';
 $('comparison').querySelector('details').ontoggle=ev=>{
  if(ev.currentTarget.open)ev.currentTarget.querySelector('pre').textContent=JSON.stringify(data.pairedRightMinusLeft,null,2);
 };
});
async function loadDetailTab(){
 stopPlayback();if(detailTab==='hiring'){await loadHiring();return;}if(!$('attempt').value)return;
 if(detailTab==='talks')await window.DelskCommerce.read();
 if(detailTab==='neural')await window.DelskAutomation.read();
 if(detailTab==='world')await loadWorld();
 if(detailTab==='files')await loadFiles();
 if(detailTab==='diary')await window.DelskDiary.open();
 if(detailTab==='journal'){journalCursor=0;await loadJournal();}
 if(detailTab==='analysis'){renderMetrics();await Promise.all([chart(),loadEconomy()]);}
 if(detailTab==='npc'){resetActorScope();await loadEconomy();if(actorId)await openActor(actorId);}
 if(detailTab==='diagnostics')await loadDiagnostics();
}
function renderMetrics(){const job=currentJob(),m=job?.metrics;
 if(job&&Number($('attempt').value)!==job.attempt){$('metrics').textContent='Выбрана предыдущая попытка. Графики построены по её файлам.';return;}
 const study=m?.modelStudy??job?.modelStudyResult;
 const modelNote=study?'<p>'+esc(study.provider+' · '+study.status+' · запросов '+study.total.requests+' · принятых команд '+study.total.acceptedCommands+' · fallback '+study.total.fallbacks+(study.failure?' · '+study.failure:''))+'</p>'+involvement(study.total):'';
 if(!m){$('metrics').innerHTML=modelNote||'Результаты появятся после успешного завершения.';return;}
 $('metrics').innerHTML='<div class="metric-grid">'+[['Оценка капитала',money(m.capitalMinor)+' мон.'],['Стоимость выпуска',money(m.outputBaseMinor)+' мон.'],['Занятость',m.employment+' чел.'],['Просрочки',m.lateDeliveries+m.latePickups]].map(([a,b])=>'<div class="metric"><span>'+a+'</span><strong>'+b+'</strong></div>').join('')+'</div>'+modelNote+strategyFacts(m.strategy)+'<p>'+esc(m.profitDefinition)+'</p>';
}
let worldRequest=0;
let selectionEpoch=0;
const attemptKey=()=>JSON.stringify([selectionEpoch,attemptParams()]);
async function loadWorld(){
 const selection=attemptParams(),key=attemptKey(),frames=currentJob()?.recordWorld!==false;
 const info=await api(query('/api/inspection',selection));
 if(key!==attemptKey()||detailTab!=='world')return;
 const available=frames||info.points.length>0;
 $('world-frames').hidden=!available;$('world-no-frames').hidden=available;
 $('world-point-label').hidden=!info.points.length;
 $('world-point').replaceChildren(...info.points.map(p=>new Option('t'+p.tick,p.tick)));
 $('world-point').selectedIndex=info.points.length-1;
 for(const name of ['step-back','step-next','play-frames','world-slider'])$(name).hidden=!frames;
 $('world-tick').disabled=!frames&&!info.canReconstruct;
 $('open-tick').disabled=!frames&&!info.canReconstruct;
 if(available){
  $('world-tick').value=frames?0:info.points.at(-1).tick;
  await openWorld();
 }
}
async function openWorld(){
 const request=++worldRequest,key=attemptKey();
 const tick=integer($('world-tick').value,0,currentJob()?.ticks??10000,'Шаг');
 const data=await api(query('/api/world',{...attemptParams(),tick}));
 if(request!==worldRequest||key!==attemptKey()||detailTab!=='world')return;
 $('world-slider').value=tick;
 $('frame-hash').textContent='t'+data.tick+' · '+(data.stateHash??'без хеша')+(data.source==='checkpoint'?(data.recordedPoint?' · контрольная точка':data.researchMode==='fast'?' · хеш повтора FAST':' · подтверждено повтором'):' · записанный кадр');
 const canvas=$('world-canvas'),ctx=canvas.getContext('2d'),f=data.frame,size=Math.min((canvas.width-60)/f.mapWidth,(canvas.height-60)/f.mapHeight),ox=(canvas.width-size*f.mapWidth)/2,oy=(canvas.height-size*f.mapHeight)/2;
 ctx.clearRect(0,0,canvas.width,canvas.height);ctx.fillStyle='#1c1e1d';ctx.fillRect(0,0,canvas.width,canvas.height);
 for(let x=0;x<f.mapWidth;x++)for(let z=0;z<f.mapHeight;z++){ctx.fillStyle='#26312b';ctx.fillRect(ox+x*size,oy+z*size,size-1,size-1);}
 const colors={corridor:'#444744','plot-free':'#72654b','plot-own':'#aa9361','plot-foreign':'#9c8260','plot-reserved':'#80704a','shop-plot':'#6f5985',capital:'#78a69f',resource:'#5b8559','resource-depleted':'#424c3c',blocked:'#161918',production:'#b7a078',warehouse:'#98896e',shop:'#a48aba',equipment:'#9eaa87','truck-home':'#718487'};
 f.markers.forEach(m=>{ctx.fillStyle=colors[m.kind]??'#7e8a76';ctx.fillRect(ox+m.x*size+1,oy+m.z*size+1,size-3,size-3);if(m.kind.startsWith('resource')){ctx.fillStyle='#e4eadf';ctx.font=Math.max(9,size*.32)+'px sans-serif';ctx.fillText({wood:'Л',grain:'З',milk:'М',beet:'С'}[m.label]??m.label.slice(0,1),ox+m.x*size+size*.28,oy+m.z*size+size*.64);}});
 f.actors.forEach((a,i)=>{ctx.fillStyle=['#edf0e5','#dca789','#b5a6d8','#8eb5d5'][i%4];ctx.beginPath();ctx.arc(ox+(a.x+.5)*size,oy+(a.z+.5)*size,size*.29,0,Math.PI*2);ctx.fill();ctx.fillStyle='#18201a';ctx.font='bold '+Math.max(9,size*.37)+'px sans-serif';ctx.textAlign='center';ctx.fillText(a.id,ox+(a.x+.5)*size,oy+(a.z+.63)*size);ctx.textAlign='left';});
 f.trips.forEach(t=>{ctx.fillStyle=t.loaded?'#d4b371':'#8ca4ac';ctx.fillRect(ox+(t.x+.15)*size,oy+(t.z+.15)*size,size*.35,size*.25);});
 $('world-actors').innerHTML=table(['Участник','Клетка','Деньги, монеты','Занят','Рюкзак'],data.actors.map(a=>[a.id.value,a.position.x+', '+a.position.z,money(a.cashMinor),a.busy?'Да':'Нет',esc(a.inventory.stock.map(s=>s.itemId+': '+s.quantity).join(', ')||'Пусто')]));
}
function stopPlayback(){if(worldPlayback){clearInterval(worldPlayback);worldPlayback=null;}$('play-frames').textContent='Воспроизвести';}
bind('open-tick',openWorld);bind('step-back',()=>{ $('world-tick').value=Math.max(0,Number($('world-tick').value)-1);return openWorld();});
bind('step-next',()=>{ $('world-tick').value=Math.min(Number($('world-slider').max),Number($('world-tick').value)+1);return openWorld();});
$('world-slider').addEventListener('change',()=>{$('world-tick').value=$('world-slider').value;openWorld().catch(alertError);});
$('world-point').addEventListener('change',()=>{$('world-tick').value=$('world-point').value;openWorld().catch(alertError);});
bind('play-frames',()=>{if(worldPlayback){stopPlayback();return;}$('play-frames').textContent='Пауза просмотра';let busy=false;worldPlayback=setInterval(async()=>{if(busy)return;busy=true;try{if(Number($('world-tick').value)>=Number($('world-slider').max)){stopPlayback();return;}$('world-tick').value=Number($('world-tick').value)+1;await openWorld();}catch(e){stopPlayback();alertError(e);}finally{busy=false;}},350);});
async function loadFiles(){
 const key=attemptKey(),base=prefix(),checks='checks/'+$('job').value+'-a'+$('attempt').value+'.';
 try{
  const data=await api(query('/api/describe',{id:selectedId}));
  if(key!==attemptKey())return;
  $('file-list').innerHTML=data.files.filter(f=>f.path.startsWith('runs/')?f.path.startsWith(base):
    !f.path.startsWith('checks/')||f.path.startsWith(checks)).map(f=>'<button data-file="'+esc(f.path)+'">'+esc(f.path)+' <span class="muted">'+bytes(f.bytes)+'</span></button>').join('');
 }catch(error){if(key===attemptKey())throw error;}
}
function clearPreview(){
 $('file-name').textContent='Выберите файл';$('file-preview').textContent='';
 $('file-download').hidden=true;$('file-more').hidden=true;
}
$('file-list').addEventListener('click',e=>{const b=e.target.closest('[data-file]');if(b){clearPreview();filePath=b.dataset.file;fileCursor=0;previewFile().catch(alertError);}});
async function previewFile(){
 const key=attemptKey(),path=filePath,cursor=fileCursor;
 $('file-name').textContent=path;
 $('file-download').hidden=false;
 if(path.endsWith('/decisions.dag.zip')){
  $('file-preview').textContent='Индекс решений. В карточке участника можно выбрать тик и скачать решение с его наблюдением.';
  return;
 }
 if(path.endsWith('/decisions.jsonl.gz')){
  $('file-preview').textContent='Сжатый журнал решений. Скачайте исходный файл для просмотра.';
  return;
 }
 try{
  const r=await api(query('/api/preview',{id:selectedId,path,cursor}));
  if(key!==attemptKey()||path!==filePath||cursor!==fileCursor)return;
  $('file-preview').textContent=r.text;fileCursor=r.nextCursor;$('file-more').hidden=!r.hasMore;
 }catch(error){if(key===attemptKey()&&path===filePath)throw error;}
}
bind('file-more',previewFile);bind('file-download',()=>download('/files/'+encodeURIComponent(selectedId)+'/'+filePath.split('/').map(encodeURIComponent).join('/'),filePath.split('/').pop()));
async function loadJournal(){
 const key=attemptKey();
 const r=await api(query('/api/journal',{...attemptParams(),kind:$('journal-kind').value,actor:$('journal-actor').value,tick:$('journal-tick').value,search:$('journal-search').value,important:$('journal-important').checked,cursor:journalCursor}));
 if(key!==attemptKey())return;
 $('journal').innerHTML=r.rows.length?r.rows.map(row=>'<details class="journal-row"><summary>Шаг '+esc(row.tick)+' · участник '+esc(row.actorId?.value??row.actorId??row.actor?.value??row.actor??'—')+' · '+esc(row.type??row.stage??row.decision?.goal??row.reply?.outcome??'Запись')+'</summary><pre>'+esc(JSON.stringify(row,null,2))+'</pre></details>').join(''):'<p class="muted">На этой странице совпадений нет.</p>';journalCursor=r.nextCursor;$('journal-more').hidden=!r.hasMore;
}
bind('journal-load',()=>{journalCursor=0;return loadJournal();});bind('journal-more',loadJournal);
async function openActorJournal(actor,kind,search='',tick=''){
 setDetailTab('journal');
 $('journal-actor').value=actor;$('journal-kind').value=kind;$('journal-search').value=search;$('journal-tick').value=tick;
 $('journal-important').checked=false;
 await loadDetailTab();
}
const actorTimeMetrics={
 overview:[['cash_minor','Денежные средства','монеты'],['stock_base_value_minor','Товарные активы по базовым ценам','монеты'],
  ['capital_minor','Оценка капитала','монеты'],['property_minor','Стоимость имущества','монеты'],
  ['enterprises','Предприятия','объекты'],['equipment','Производственное оборудование','объекты'],['vehicles','Транспорт','машины']],
 finance:[['income_minor','Поступления на личный счёт','монеты',true],['expense_minor','Расходы с личного счёта','монеты',true],
  ['sales_minor','Оплаченный сбыт и услуги','монеты',true],['support_minor','Государственная поддержка','монеты',true],
  ['investment_minor','Инвестиции','монеты',true],['operation_net_minor','Операционный денежный результат','монеты',true]],
 production:[['participant_output','Выпуск участника','единицы',true],['working_productions','Работающие цеха','цеха'],
  ['no_input','Цеха без сырья','цеха'],['no_output_space','Цеха без места для выпуска','цеха'],
  ['industrial_xp','Промышленный опыт','XP'],['production_level','Максимальный уровень цеха','уровень']],
 labor:[['headcount','Нанятые работники','человек'],['worker_capacity','Вместимость рабочих групп','места'],
  ['funded_vacancies','Финансируемые вакансии','места'],['wage_rate_minor','Средняя ставка занятых','монеты/100 тиков'],
  ['wage_paid_minor','Выплаты труда с личного счёта','монеты',true]],
 strategy:[['actions','Отправленные команды','команды',true],['selected_goals','Решения с действиями','решения',true],
  ['rejected_commands','Отклонённые команды','команды',true],['alternatives','Записанные варианты (включая отсеянные)','варианты',true]],
 logistics:[['shipments','Завершённые логистические рейсы','рейсы',true],['cargo_units','Объём завершённых рейсов','единицы',true]],
 trade:[['paid_deals','Оплаченные продажи столице и поставки','события',true],['paid_deal_minor','Выручка от этих сделок','монеты',true]],
 model:[['model_requests','Запросы к модели','запросы',true],['model_latency_ms','Среднее время запроса за 60 тиков','мс'],
  ['model_queue_ms','Среднее ожидание в очереди за 60 тиков','мс'],['model_valid','Подтверждённые допустимые ответы','ответы',true],
  ['model_applied','Выбранные рекомендации','решения',true],['model_core_accepted','Команды модели, принятые Core','команды',true],
  ['model_fallback','Решения с fallback','решения',true],
  ['model_stale','Отклонённые по актуальности','решения',true]]
};
const cityChartGroups=[
 ['Торговля',[
 ['buy_orders','Заявки на покупку за окно','заявки'],['filled_orders','Исполненные заявки за окно','заявки'],
 ['trading_pairs','Торговые пары за окно','пары'],['savings_minor','Импорт минус местная цена за окно','монеты'],
 ['steel_price_minor','Импорт стали за единицу','монеты'],['plank_price_minor','Импорт доски за единицу','монеты'],
 ['cement_price_minor','Импорт цемента за единицу','монеты'],['shortage_ticks','Дефицит импорта за окно','товаро-тики'],
 ['resident_spent_minor','Покупки жителей за окно','монеты'],
 ['municipal_food_minor','Продовольственная помощь за окно','монеты'],['business_sales_minor','Между предприятиями за окно','монеты'],
 ['outside_sales_minor','Внешние продажи за окно','монеты'],['import_payments_minor','Платежи за импорт за окно','монеты'],
 ]],
 ['Деньги и потребности',[
 ['city_payroll_minor','Фонд оплаты труда за окно','монеты'],['resident_budget_minor','Бюджет жителей','монеты'],
 ['funded_income_minor','Направлено на покупки с начала','монеты'],['food_reserve','Запас помощи','порции'],
 ['food_unmet','Открытая потребность в еде','порции'],['city_stock_in_minor','Внешний приток с начала','монеты'],
 ['city_stock_out_minor','Внешний отток с начала','монеты'],
 ['all_money_minor','Все денежные счета','монеты'],['cash_error_minor','Расхождение счетов','монеты'],
 ['active_cash_minor','Доступно предпринимателям','монеты'],]],
 ['Производство и снабжение',[
 ['retained_staff','Ожидали работу, среднее','человек'],['actual_work','Работали за плату, среднее','человек'],
 ['line_use_pct','Загрузка линий за окно','%'],['line_capacity_pct','Использование мощности за окно','%'],
 ['starvation_pct','Остановки без сырья за окно','%'],['output_per_tick','Скорость выпуска','ед./тик'],
 ['units_per_worker','Выпуск на 1000 оплаченных человеко-тиков','единицы'],
 ['missing_output','Верхняя оценка потерь без сырья за окно','единицы'],
 ['fulfillment_pct','Исполнено договоров за окно','%'],['delivery_time','Срок полной поставки, среднее','тики'],
 ['incoming_ticks','Входящие рейсы за окно','тики'],['pickup_wait','До погрузки за окно','тики'],
 ['delivery_cost_minor','Расходы на логистику за окно','монеты'],
 ]],
 ['Транспорт и дороги',[
 ['owner_travel','Время владельцев в пути за окно','тики'],['vehicle_use_pct','Использование машин за окно','%'],
 ['manual_legs','Плечи лично за окно','плечи'],['delegated_legs','Плечи с водителем за окно','плечи'],
 ['empty_legs','Пустые плечи за окно','плечи'],['traffic_delays','Начало задержек за окно','случаи'],
 ['remote_units','Дальняя добыча за окно','единицы'],['road_stages','Завершённые этапы дороги за окно','этапы'],
 ['road_fees_minor','Плата за этапы дороги за окно','монеты'],['old_road_ticks','Время на старой дороге за окно','тики'],
 ['old_road_cells','Путь по старой дороге за окно','клетки'],['vehicle_speed','Скорость транспорта','клетки/тик'],
 ['payload_pct','Заполнение кузова','%'],['traffic_delay','Дольше всего в очереди','тики'],
 ]],
 ['Город',[
 ['city_capital_minor','Оценка капитала города','монеты'],['municipal_minor','Муниципальный капитал','монеты'],
 ['treasury_minor','Казна','монеты'],['city_cash_minor','Денежные средства участников, сумма','монеты'],
 ['population','Население','человек'],['employed','Занятые, включая общественный сектор','человек'],['unemployed','Безработные','человек'],['funded_jobs','Обеспеченные частные места','места'],['vacancies','Доступные вакансии','места'],
 ['potential_capacity','Вместимость групп','места'],['harvested','Добыча','единицы',true],['produced','Производство','единицы',true]
 ]]
];
function mountTimeChart(container, groups, { actor='', main=false, visible=()=>true }={}){
 const id=main?'chart':'actor-chart';
 container.innerHTML='<form class="toolbar time-chart-controls"><label>Показатель<select id="'+id+'-metric"></select></label>'+
  '<label>От тика<input id="'+id+'-first" type="number" min="0" max="1000000" value="0"></label>'+
  '<label>До тика<input id="'+id+'-last" type="number" min="0" max="1000000" placeholder="Итог"></label>'+
  '<label>Значения<select data-chart-view><option value="cumulative">С начала</option><option value="interval">За интервал</option></select></label>'+
  (main?'<label>Серия<select id="chart-actor"><option value="">Все участники</option></select></label>':'')+
  '<button type="submit" class="quiet" id="'+id+'-load">Применить</button><button type="button" class="quiet" data-chart-reset>Весь горизонт</button></form>'+
  (main?'<div id="economy-overview-charts"></div><h3>Дополнительный показатель</h3>':'')+
  '<canvas id="'+id+'" width="1050" height="340" aria-label="Временной график"></canvas>'+
  '<p id="'+id+'-note" class="muted"></p><p id="'+id+'-hover" role="status" class="mono"></p>';
 const form=container.querySelector('form'), metric=$(id+'-metric'), first=$(id+'-first'), last=$(id+'-last');
 const view=form.querySelector('[data-chart-view]'), selector=main?$('chart-actor'):null;
 const canvas=$(id), note=$(id+'-note'), hover=$(id+'-hover');
 const overview=main?mountOverviewCharts($('economy-overview-charts'),(from,to)=>{
  first.value=from;last.value=to;update();
 }):null;
 const options=new Map();
 for(const [title,entries] of groups){
  const group=document.createElement('optgroup');group.label=title;
  for(const entry of entries){options.set(entry[0],entry);group.append(new Option(entry[1],entry[0]));}
  metric.append(group);
 }
 const cities=new Set(cityChartGroups.flatMap(([,items])=>items.map(entry=>entry[0])));
 const colors=['#bcd1b6','#d5a48a','#b1a3d3','#8bb4d1','#ccb96f','#e393a0','#83c2b8'];
 let sequence=0, rendered='', pending='', scope='', points=[], actors=new Set();
 function fullRange(){first.value='0';last.value='';last.setCustomValidity('');}
 async function refresh(){
  if(!container.isConnected||!visible()||!$('attempt').value)return;
  const selection=attemptKey(), job=currentJob();
  if(scope!==selection){
   scope=selection;rendered='';pending='';sequence++;points=[];actors=new Set();fullRange();
   if(selector)selector.replaceChildren(new Option('Все участники',''));
   drawLines(canvas,[],'Тик','');
  }
  const [key,label,unit,interval]=options.get(metric.value), city=cities.has(key);
  view.disabled=!interval;
  if(selector)selector.disabled=city;
  const from=Number(first.value||0), to=Number(last.value||job?.ticks||10000);
  if(!Number.isInteger(from)||!Number.isInteger(to)||from<0||to<from||to>1000000){
   sequence++;pending='';note.textContent='Укажите целые тики. Начало должно быть не позже конца.';
   last.setCustomValidity(note.textContent);return;
  }
  last.setCustomValidity('');
  const args={...attemptParams(),metric:key,first:from,last:to,actor:city?'':(actor||selector?.value||''),
   view:interval?view.value:'cumulative'};
  overview?.({...attemptParams(),first:from,last:to},[job?.status,job?.progress?.tick]).catch(alertError);
  const signature=JSON.stringify([args,job?.status,job?.progress?.tick]);
  if(signature===rendered){if(pending&&pending!==signature){sequence++;pending='';}return;}
  if(signature===pending)return;
  const issued=++sequence;pending=signature;
  let data;
  try{data=await api(query('/api/chart',args));}
  catch(error){if(issued===sequence&&container.isConnected&&visible())throw error;return;}
  finally{if(issued===sequence)pending='';}
  if(issued!==sequence||!container.isConnected||selection!==attemptKey()||!visible())return;
  rendered=signature;
  const series=new Map(), divisor=key.endsWith('_minor')?100:1;
  for(const row of data.rows){
   const who=row.actor_id;
   if(!series.has(who))series.set(who,[]);
   series.get(who).push({x:Number(row.tick),y:Number(row[key])/divisor,actor:who,unit});
   if(!city)actors.add(who);
  }
  if(selector&&!city){
   const selected=selector.value;
   selector.replaceChildren(new Option('Все участники',''),...[...actors].sort((a,b)=>a-b).map(who=>new Option('Участник '+who,who)));
   selector.value=selected;
  }
  const lines=[...series].map(([who,values],i)=>({name:city?'Город':'Участник '+who,color:colors[i%colors.length],
   stepped:!key.endsWith('_ms')&&(interval||['человек','места','цеха','уровень','объекты','машины'].includes(unit)),points:values}));
  points=lines.flatMap(line=>line.points);hover.textContent='';
  drawLines(canvas,lines,'Тик',label+' · '+unit,key==='population');
  canvas.setAttribute('aria-label',label+' · '+unit+' · тики '+from+'–'+Math.min(to,data.horizon??to));
  const meaning=data.source==='economy-diagnostics.json'?' · точка в конце каждого окна до 1000 тиков':interval?(view.value==='interval'?(city?' · изменение между записанными точками':' · за интервал до 60 тиков'):' · накоплено с начала'):'';
  note.textContent=points.length?'Источник: '+data.source+meaning+' · показаны крайние точки и экстремумы.':
   'Для этого показателя и диапазона нет записанных данных.';
 }
 function nearest(event){
  if(!points.length)return null;
  const rect=canvas.getBoundingClientRect();
  const min=Math.min(...points.map(p=>p.x)),max=Math.max(min+1,...points.map(p=>p.x));
  const low=lowerBound(points,metric.value==='population'),high=Math.max(low+1,...points.map(p=>p.y));
  const x=(event.clientX-rect.left)*canvas.width/rect.width,y=(event.clientY-rect.top)*canvas.height/rect.height;
  const distance=p=>Math.hypot(58+(p.x-min)/(max-min)*(canvas.width-80)-x,28+(high-p.y)/(high-low)*(canvas.height-70)-y);
  return points.reduce((best,p)=>distance(p)<distance(best)?p:best);
 }
 function update(){refresh().catch(alertError);}
 form.addEventListener('submit',e=>{e.preventDefault();update();});
 for(const input of [first,last])input.addEventListener('input',()=>{
  if(pending){sequence++;pending='';}
  last.setCustomValidity('');
 });
 for(const input of [metric,view,selector])input?.addEventListener('change',update);
 form.querySelector('[data-chart-reset]').onclick=()=>{fullRange();update();};
 canvas.addEventListener('pointermove',e=>{
  const p=nearest(e);
  hover.textContent=p?'Тик '+p.x+' · '+(p.actor==='0'?'Город':'участник '+p.actor)+' · '+p.y.toLocaleString('ru-RU')+' '+p.unit:'';
 });
 canvas.addEventListener('pointerleave',()=>{hover.textContent='';});
 canvas.addEventListener('click',e=>{const p=nearest(e);if(p&&p.actor!=='0')openActorJournal(p.actor,'events','',p.x).catch(alertError);});
 return refresh;
}
const overviewPanels=[
 ['Казна и муниципальный капитал','монеты',[['treasury_minor','Казна'],['municipal_minor','Капитал муниципалитета']]],
 ['Денежные средства участников','монеты',[['cash_minor']]],
 ['Оценка капитала участников','монеты',[['capital_minor']]],
 ['Добыча и производство города','единицы',[['harvested','Добыча'],['produced','Производство']]],
 ['Население города','человек',[['population','Население']]],
 ['Рабочие места города','человек / места',[['employed','Заняты'],['unemployed','Безработные'],['potential_capacity','Вместимость групп'],['funded_jobs','Обеспеченные частные места'],['vacancies','Доступные вакансии']]]
];
function mountOverviewCharts(container,zoom){
 container.innerHTML='<div class="toolbar"><details class="overview-actors"><summary>Участники на графиках</summary><div></div></details>'+
  '<label>Добыча и производство<select><option value="cumulative">С начала</option><option value="interval">За интервал</option></select></label>'+
  '<p class="muted">Выделите участок графика, чтобы изменить общий диапазон тиков.</p></div>'+
  '<p class="muted">Вместимость групп показывает предельное число мест, включая простаивающие цеха. '+
  'Обеспеченные частные места учитывают готовность, рецепт и бюджет на последней оценке. '+
  'Вакансии показывают свободные места. В занятость входят также общественные работы. '+
  'Для миграции нужны устойчивый спрос и достаточная занятость. Причины по периодам см. в migration.csv экономического ZIP.</p>'+
  '<div class="overview-charts">'+overviewPanels.map(([name])=>'<section class="overview-chart"><h3>'+name+'</h3>'+
  '<canvas width="640" height="270" aria-label="'+name+'"></canvas><p class="chart-readout mono" role="status"></p></section>').join('')+'</div>';
 const chooser=container.querySelector('.overview-actors div'),select=container.querySelector('select');
 const canvases=[...container.querySelectorAll('canvas')];
 const colors=['#bcd1b6','#d5a48a','#b1a3d3','#8bb4d1','#ccb96f','#e393a0','#83c2b8','#f4be8d','#eb8cc9','#9ea2e6','#efe18f'];
 let basis,progress,data,scope='',request='',sequence=0,hidden=new Set(),display=[];
 function paint(){
  if(!data)return;
  for(const [i,[,unit,metrics]] of overviewPanels.entries()){
   const lines=[];
   for(const [metric,label] of metrics){
    const groups=new Map();
    for(const row of data.metrics[metric]?.rows??[]){
     const who=row.actor_id;
     if(who!=='0'&&hidden.has(who))continue;
     if(!groups.has(who))groups.set(who,[]);
     groups.get(who).push({x:Number(row.tick),y:Number(row[metric])/(metric.endsWith('_minor')?100:1)});
    }
    for(const [who,points] of groups)lines.push({name:label??'№ '+who,stepped:metric==='population',
     color:colors[who==='0'?lines.length:(Number(who)-1)%colors.length],points});
   }
   display[i]=lines;
   drawLines(canvases[i],lines,'Тик',unit,metrics[0][0]==='population');
   canvases[i].nextElementSibling.textContent=lines.length?'':'В выбранном диапазоне нет записанных данных';
  }
 }
 async function refresh(args,revision){
  basis=args;progress=revision;
  const identity=attemptKey();
  if(scope!==identity){scope=identity;select.value='cumulative';hidden=new Set();data=null;display=[];chooser.replaceChildren();}
  const params={...args,view:select.value},signature=JSON.stringify([params,revision]);
  if(signature===request)return;
  request=signature;
  const issued=++sequence;
  let result;
  try{result=await api(query('/api/overview-charts',params));}
  catch(error){if(issued===sequence){request='';if(identity===attemptKey()&&detailTab==='analysis')throw error;}return;}
  if(issued!==sequence||identity!==attemptKey()||detailTab!=='analysis'){if(issued===sequence)request='';return;}
  data=result;
  container.querySelector('.toolbar p').textContent='Выделите участок графика для изменения диапазона. Сбор сводки на сервере лаборатории '+result.aggregationMs.toFixed(1)+' мс.';
  chooser.innerHTML=data.actors.map(actor=>'<label class="inline"><input type="checkbox" value="'+esc(actor)+'" '+(hidden.has(actor)?'':'checked')+'> Участник '+esc(actor)+'</label>').join('');
  paint();
 }
 chooser.onchange=e=>{if(e.target.checked)hidden.delete(e.target.value);else hidden.add(e.target.value);paint();};
 select.onchange=()=>{if(basis)refresh(basis,progress).catch(alertError);};
 for(const [i,canvas] of canvases.entries()){
  let drag=null;
  function at(event){
   const points=(display[i]??[]).flatMap(line=>line.points);
   if(!points.length)return null;
   const min=Math.min(...points.map(p=>p.x)),max=Math.max(min+1,...points.map(p=>p.x));
   const box=canvas.getBoundingClientRect(),x=(event.clientX-box.left)*canvas.width/box.width;
   return Math.round(min+Math.min(1,Math.max(0,(x-58)/(canvas.width-80)))*(max-min));
  }
  canvas.onpointermove=e=>{
   const tick=at(e);if(tick==null)return;
   canvas.nextElementSibling.textContent=(drag==null?'t'+tick:'Диапазон t'+Math.min(drag,tick)+'–'+Math.max(drag,tick))+' · '+
    display[i].map(line=>{
     const point=line.points.reduce((best,p)=>line.stepped?(p.x<=tick?p:best):(Math.abs(p.x-tick)<Math.abs(best.x-tick)?p:best));
     return line.name+' '+point.y.toLocaleString('ru-RU')+' (t'+point.x+')';
    }).join(' · ');
  };
  canvas.onpointerdown=e=>{drag=at(e);if(drag!==null)canvas.setPointerCapture(e.pointerId);};
  canvas.onpointerup=e=>{const tick=at(e);if(drag!==null&&tick!==null&&tick!==drag)zoom(Math.min(drag,tick),Math.max(drag,tick));drag=null;};
  canvas.onpointercancel=()=>{drag=null;};
  canvas.onpointerleave=()=>{if(drag===null&&display[i]?.length)canvas.nextElementSibling.textContent='';};
 }
 return refresh;
}
const chart=mountTimeChart($('economy-time-chart'),[['Участники',actorTimeMetrics.overview.concat(actorTimeMetrics.labor.slice(0,1))],
 ...cityChartGroups],{main:true,visible:()=>detailTab==='analysis'});
async function loadProfiles(){
 profiles=await api('/api/profiles');for(const p of profiles)p.value=await api(query('/api/profile',{id:p.id}));
 const personal=profiles.filter(p=>p.kind==='balance');
 $('personal-profiles').innerHTML=personal.length?'<span>Мои профили</span>'+personal.map(p=>'<button type="button" data-personal="'+esc(p.id)+'">'+esc(p.name)+'</button>').join(''):'';
 $('personal-profiles').onclick=async e=>{
  const saved=personal.find(p=>p.id===e.target.dataset.personal);
  if(saved)try{await window.designLab.loadBalance(saved);}catch(error){alertError(error);}
 };
 const selectedProfile=$('city-model-profile').value;
 $('city-model-profile').innerHTML='<option value="">Своё подключение</option>'+profiles.filter(p=>p.kind==='model').map(p=>'<option value="'+esc(p.id)+'">'+esc(p.name)+'</option>').join('');
 $('city-model-profile').value=[...$('city-model-profile').options].some(o=>o.value===selectedProfile)?selectedProfile:'';
 for(const [kind,id] of [['economy','profiles'],['model','model-profiles']])$(id).innerHTML=profiles.filter(p=>p.kind===kind).map(p=>'<article class="card"><span class="eyebrow">'+(kind==='economy'?'ЭКОНОМИКА':'OLLAMA')+'</span><h2>'+esc(p.name)+'</h2><p>'+esc(kind==='economy'?profileLabel(p.value.id):p.value.ollama.model)+'</p>'+(kind==='economy'?'<button data-load-profile="'+p.id+'">Использовать в новом опыте</button>':'<p>Доступен в выборе управления участником.</p>')+'</article>').join('')||'<p class="muted">Сохранённых профилей пока нет.</p>';
}
$('profiles').addEventListener('click',async e=>{
 const id=e.target.dataset.loadProfile;
 if(!id)return;
 try{
  const entry=profiles.find(p=>p.id===id);
  if(draft.ordinaryNpcCount)await setPlan(catalog.presets[0].plan);
  draft.economyName=entry.name;economy=clone(entry.value);renderEconomy();
  $('city-form').hidden=true;
  await showPage('new');showAdvanced(true);tab('setup-tabs','setup-','setup-panel','economy');
  notice('Профиль скопирован в новый опыт');
 }catch(error){alertError(error);}
});
bind('save-economy',async()=>{
 const name=prompt('Название профиля','Моя экономика')?.trim();
 if(!name)return;
 await api('/api/profiles',{kind:'economy',name,value:economy});
 if(!draft.ordinaryNpcCount){draft.economyName=name;syncPlan();}
 await loadProfiles();notice('Профиль сохранён');
});
bind('scan-models',async()=>{const r=await api('/api/models',{endpoint:$('model-endpoint').value});$('installed-models').innerHTML=(r.models??[]).map(m=>'<option value="'+esc(m.name)+'"></option>').join('');$('model-status').textContent='Найдено моделей: '+(r.models?.length??0)+'. Наличие в списке ещё не подтверждает скорость inference.';});
bind('save-model',async()=>{const value={ollama:{endpoint:$('model-endpoint').value,model:$('model-tag').value,contextTokens:4096,maximumOutputTokens:512,seed:42},runtime:{queueCapacity:3,timeoutMilliseconds:integer($('model-timeout').value,1,120,'Таймаут')*1000}};
 await api('/api/profiles',{kind:'model',name:$('model-name').value,value});await loadProfiles();renderMembers();notice('Профиль модели доступен участникам нового опыта');});
let versionCheck=false,updating=false,versionSeen=false;
const header=document.querySelector('main>header');
new ResizeObserver(()=>document.documentElement.style.setProperty('--lab-header',header.offsetHeight+'px')).observe(header);
function displayVersion(check){
 const city=catalog?.city;
 const base=city?.profiles?.find(p=>p.labCurrent);
 const map=city?.maps?.find(m=>m.path===city.plan?.scenario);
 const coherent=Boolean(base&&map&&base.key===city.plan?.economy&&check?.instance===serverInstance&&check?.build===catalog.hostVersion);
 const current=coherent&&check.current===true;
 const issues=coherent?check.issues:['Версии интерфейса и каталога не подтверждены. Откройте лабораторию из игры или через ResearchLab.cmd.'];
 const before=catalog.hostStale;
 catalog.hostStale=!current;
 $('lab-state').dataset.ok=String(current);
 $('host-version').textContent='Лаборатория · '+(current?'Актуальная':'Требуется проверка')+' · '+(check?.build?.slice(0,8)??'без версии');
 $('lab-defaults').textContent='По умолчанию · '+(base?.name??'Профиль неизвестен');
 $('lab-technical').textContent=[check?.root, check?.client?'Игра '+check.client.slice(0,10):'', 'Runner '+(check?.runner?.slice(0,10)??'не проверен')].filter(Boolean).join(' · ');
 $('lab-warning').hidden=current&&!check?.busy;
 $('lab-warning').textContent=issues.join(' ')+(check?.busy?' Работа продолжается. Обновите лабораторию после завершения операций.':'');
 $('restart').disabled=updating||Boolean(check?.busy);
 $('restart').title=check?.busy?'Дождитесь окончания исследования или передачи файлов.':'Перечитать локальные файлы и проверить Runner';
 if(!current&&!updating&&(!before||!versionSeen))$('lab-state').open=true;
 versionSeen=true;
 for(const entry of document.querySelectorAll('[data-city-form],[data-science-form]'))entry.disabled=!current;
 $('city-update').hidden=current;
 if(before!==catalog.hostStale&&$('city-profile').options.length){
  const key=$('city-profile').value;
  $('city-profile').innerHTML=profileOptions();$('city-profile').value=key;
  refreshCity();
 }
}
async function checkVersion(){
 if(versionCheck||!catalog)return;
 versionCheck=true;
 try{
  const health=await fetch('/api/health',{cache:'no-store'}).then(r=>r.json());
  if(health.application!=='Delsk Research Lab')throw Error('Сервер не подтверждён');
  if(health.instance!==serverInstance){
   if(health.protocol===2&&health.project===catalog.verification?.project&&health.workspace===catalog.verification?.workspace){
    location.reload();return;
   }
   throw Error('Адрес лаборатории изменился');
  }
  displayVersion(await api('/api/version'));
 }catch{
  displayVersion(null);
  $('lab-warning').textContent=updating?'Подготовка лаборатории. Вкладка обновится автоматически.':
   'Нет подтверждения версии. При восстановлении связи вкладка обновится автоматически. Если сервер остановлен, откройте лабораторию из игры.';
 }finally{versionCheck=false;}
}
async function updateLab(){
 const info=catalog?.verification;
 if(!info)throw Error('Откройте лабораторию через ResearchLab.cmd или из игры, чтобы проверить прежний сервер.');
 const result=await api('/api/update',{project:info.project,instance:serverInstance});
 if(!result.stopping){await checkVersion();return;}
 updating=true;
 clearInterval(poll);
 $('restart').disabled=true;
 $('lab-warning').hidden=false;
 $('lab-warning').textContent='Лаборатория обновляется из локальных файлов. Эта вкладка перезагрузится автоматически.';
 setInterval(checkVersion,2000);
}
setInterval(checkVersion,15000);
window.addEventListener('focus',checkVersion);

bind('restart',updateLab);
bind('shutdown',async()=>{
 if(!confirm('Завершить работу лаборатории? Активная попытка остановится с сохранением доступных данных. Очередь останется на паузе.'))return;
 await api('/api/shutdown',{instance:serverInstance});
 clearInterval(poll);
 $('restart').disabled=$('shutdown').disabled=true;
 $('notice').hidden=false;
 $('notice').textContent='Лаборатория завершает работу. Вкладку можно закрыть.';
});
bind('city-reset',()=>{
 if(!confirm('Сбросить только параметры нового исследования? Сохранённые опыты и подключения останутся.'))return;
 newCity();
 notice('Возвращены начальные параметры исследования.');
});
function involvement(m){
 if(!m?.resolved)return '';
 const ratio=n=>n==null?'нет данных':n+'/'+m.resolved+' ('+(100*n/m.resolved).toFixed(1)+'%)';
 const reasons=Object.entries(m.fallbackReasons??{}).map(([k,v])=>k+' × '+v).join(', ');
 return '<p>'+esc('Из разрешённых решений применено моделью '+ratio(m.appliedDecisions)+' · заменено алгоритмом '+ratio(m.fallbacks)+(reasons?' · '+reasons:''))+'</p>';
}
function rate(x){return x==null?'—':Number(x).toFixed(2).replace('.',',')+' тик/с';}
function diagnosis(p){
 if(!p)return 'Runner готовит мир. Первый heartbeat ещё не получен.';
 const beat=Date.parse(p.heartbeatAt),age=Number.isFinite(beat)?(Date.now()-beat)/1000:null,status=p.status||p.phase;
 if(status==='paused')return 'Прогон на паузе.';
 if(status==='model-preflight')return 'Runner проверяет доступность модели.';
 if(status==='waiting-model'||p.waitingForModel)return 'Ожидание модели. Экономические тики в это время не идут.';
 if(status==='voting'||p.waitingForBallots)return 'Голосование.';
 if(status==='checkpointing')return 'Runner записывает точку восстановления.';
 if(status==='exporting')return 'Сохранение результатов.';
 if(status==='failed')return 'Причина завершения доступна на вкладке «Диагностика».';
 if(status==='cancelled')return 'Запрошена остановка между тиками.';
 if(age!=null&&age>45)return 'Heartbeat старше 45 с. Возможна блокировка: откройте журнал процесса.';
 const advanced=Date.parse(p.lastAdvancedAt),stall=(Date.now()-advanced)/1000;
 if(stall>30)return 'Без продвижения '+Math.round(stall)+' с. Runner продолжает присылать heartbeat.';
 return 'Последний завершённый тик '+p.tick+'.';
}
function coins(n){return n==null||n===''?'—':money(n)+' мон.';}
function lowerBound(points,population){
 const min=Math.min(...points.map(p=>p.y));
 if(!population)return Math.min(0,min);
 const span=Math.max(...points.map(p=>p.y))-min;
 return Math.max(0,min-Math.max(1,Math.ceil(span*.05)));
}
function drawLines(canvas,lines,xTitle,yTitle,population=false){
 const ctx=canvas.getContext('2d'),w=canvas.width,h=canvas.height;ctx.clearRect(0,0,w,h);ctx.fillStyle='#171a21';ctx.fillRect(0,0,w,h);
 const pts=lines.flatMap(l=>l.points);if(!pts.length){ctx.fillStyle='#a39e94';ctx.font='14px sans-serif';ctx.fillText('Нет точек для графика',24,40);return;}
 const minX=Math.min(...pts.map(p=>p.x)),maxX=Math.max(minX+1,...pts.map(p=>p.x));
 const low=lowerBound(pts,population),high=Math.max(low+1,...pts.map(p=>p.y));
 ctx.font='12px sans-serif';ctx.fillStyle='#a39e94';ctx.strokeStyle='#343844';
 for(let i=0;i<=4;i++){const y=28+i*((h-70)/4);ctx.beginPath();ctx.moveTo(58,y);ctx.lineTo(w-16,y);ctx.stroke();ctx.fillText((high-(high-low)*i/4).toLocaleString('ru-RU',{maximumFractionDigits:2}),8,y+4);}
 lines.forEach(line=>{
  ctx.strokeStyle=line.color;ctx.beginPath();
  let previousY;
  line.points.forEach((p,n)=>{
   const x=58+(p.x-minX)/(maxX-minX)*(w-80),y=28+(high-p.y)/(high-low)*(h-70);
   if(!n)ctx.moveTo(x,y);
   else{if(line.stepped)ctx.lineTo(x,previousY);ctx.lineTo(x,y);}
   if(line.points.length===1){ctx.fillStyle=line.color;ctx.fillRect(x-2,y-2,4,4);}
   previousY=y;
  });
  ctx.stroke();
 });
 let legendX=62,legendY=h-24;
 for(const line of lines){
  const width=ctx.measureText(line.name).width+18;
  if(legendX+width>w-12){legendX=62;legendY+=14;}
  ctx.fillStyle=line.color;ctx.fillText(line.name,legendX,legendY);legendX+=width;
 }
 ctx.fillStyle='#a39e94';ctx.fillText(xTitle+'  '+minX+'–'+maxX,58,16);ctx.fillText(yTitle,w-220,16);
}
// По одному предприятию и компоненту. Показатели окон доступны и в компактном отчёте.
function measuredTime(p){
 const n=x=>Number.isFinite(x)?x.toLocaleString('ru-RU',{maximumFractionDigits:2}):'—';
 const parts=[['Симуляция','simulationSeconds'],['Обслуживание','serviceSeconds'],['Ожидание модели','modelWaitSeconds'],
  ['Сохранение','checkpointSeconds'],['Экспорт','exportSeconds'],['Пауза','pauseSeconds']];
 const names=[['Шаг мира','core-step'],['Наблюдения','observations'],['Решения и обратная связь','policy-and-feedback'],['Вызовы контроллера','policy'],['Контрольные суммы','state-hash'],['Ожидание SHA-256','hash-wait'],['Экспорт решений','export-decisions'],
  ['История','history-record'],['Подготовка сохранения','save-encode'],['JSON и сжатие','save-gzip'],['Запись и сброс','save-write-flush'],['Проверка','save-verify-new']];
 const phases=names.filter(([,k])=>p.phases?.[k]).map(([title,k])=>title+' '+n(p.phases[k].milliseconds/1000));
 const scale=p.scale, cache=scale?.cache;
 const facts=parts.map(([title,k])=>title+' '+n(p[k])).join(' · ');
 const history=scale?'События '+n(scale.events)+' · команды '+n(scale.commands)+' · проводки '+n(scale.postings)+
  ' · кэш проводок, МиБ '+n(cache?.ledgerBytes/1048576)+' · строк вне кэша '+n(cache?.ledgerUncachedRows):'';
 const memory='Память, МиБ '+n(p.workingSetBytes/1048576)+' · пик '+n(p.peakWorkingSetBytes/1048576)+' · паузы GC, с '+n(p.gc?.pauseMs/1000);
 return '<p>С начала попытки, с. '+esc(facts)+'</p><p>'+esc(phases.length?phases.join(' · '):'Детальный профиль не записан. Причина замедления неизвестна.')+
  '</p><p>'+esc(history)+'</p><p>'+esc(memory)+'</p><p>Фазы могут пересекаться. Время подготовки архива учитывается отдельно в его манифесте.</p>';
}
function showPerformance(root,windows){
 if(!windows?.length)return;
 const plants=new Map(),num=x=>x==null?'—':Number(x).toLocaleString('ru-RU',{maximumFractionDigits:1});
 const cash=n=>n==null?'—':money(n);
 const names={wood:'Древесина',milk:'Молоко',stone:'Камень',grain:'Зерно',flour:'Мука',iron_ore:'Железная руда',plank:'Доски',gravel:'Щебень'};
 const causes={NoBoxes:'Нет коробок',NoInputs:'Нет сырья',NoStaff:'Нехватка работников',NoMoney:'Нехватка денег',NoOutputSpace:'Склад заполнен',
  UserPaused:'Остановлено вручную',ResourceDepleted:'Ресурс истощён',Transport:'Машина не успевает',Extraction:'Добыча ниже потребности',
  BufferFull:'Ожидание вывоза',AwaitingDelivery:'Ожидание поставки',InsufficientData:'Мало наблюдений',Working:'Работа',ConstructionInProgress:'Строительство'};
 for(const w of windows){
  const key='№'+w.actor+' · предприятие '+w.enterprise;
  if(!plants.has(key))plants.set(key,[]);
  plants.get(key).push(w);
 }
 const block=document.createElement('details');
 block.className='production-flow';
 block.innerHTML='<summary>Эффективность производства и снабжения</summary><div class="button-row"></div><div class="flow-report"></div>';
 root.append(block);
 const report=block.lastElementChild;
 function picker(label,items){
  const box=document.createElement('label'),select=document.createElement('select');
  box.textContent=label+' ';box.append(select);
  block.querySelector('.button-row').append(box);
  for(const name of items)select.add(new Option(name,name));
  return select;
 }
 const plant=picker('Владелец',[...plants.keys()].sort()),component=picker('Сырьё',[]);
 const metrics=picker('Показатель',['Потребность и поступление','Загрузка, %','Добыча и доставка','Причины остановки, тики','Транспорт, %','Оборот машины, тики']);
 const colors=['#d4b483','#6bd6ba','#8cb7fa','#ef9f95','#b8a1e2','#93c5d3'];
 function draw(){
  const records=plants.get(plant.value),rows=records.map(w=>({...w,...w.inputs[component.value]}));
  const stops=[...new Set(rows.flatMap(r=>Object.keys(r.stops)))];
  const series=[
   [['required100','Потребность'],['received100','Поступление'],['consumed100','Расход']],
   [['load','Все линии'],['technical','Номинальная работа']],
   [['potentialExtraction100','Возможная добыча'],['extracted100','Фактическая добыча'],['delivered100','Автоподвоз']],
   stops.map(s=>[s,causes[s]??s]),[['payloadPct','Заполнение машины'],['fillPct','Заполнение накопителя']],
   [['turnover','Средний полный рейс']]
  ][metrics.selectedIndex];
  const value=(r,k)=>metrics.selectedIndex===3?r.stops[k]??0:r[k];
  const max=rows.reduce((m,r)=>Math.max(m,...series.map(([k])=>value(r,k)??0)),1);
  const recent=rows.slice(-60);
  const chart=recent.map(r=>'<div class="flow-period"><strong>До тика '+esc(r.end)+'</strong>'+series.map(([k,label],i)=>{
   const v=value(r,k);
   return '<div title="'+esc(label)+'"><i style="background:'+colors[i%colors.length]+';width:'+((v??0)*100/max)+'%"></i><b>'+num(v)+'</b></div>';
  }).join('')+'</div>').join('');
  const legend=series.map(([,label],i)=>'<span style="color:'+colors[i%colors.length]+'">● '+esc(label)+'</span>').join('　');
  const note=['Штук за 100 тиков предприятия при полном штате и по факту.','Доля тиков с работой и выполненная доля полного объёма работы.',
   'Штук за 100 тиков. Подвоз учитывается при фактической выгрузке на вход. Добыча относится к владельцу.','По одной непосредственной причине на тик цеха.',
   'По принятым грузам и занятости накопителя во времени.','От отправки до завершения, включая пустой подход и обработку.'][metrics.selectedIndex];
  report.innerHTML='<p>'+note+' Последние '+recent.length+' окн. Прочерк означает отсутствие измерения.</p><p>'+legend+
   '</p><div class="flow-plot">'+chart+'</div>'+
   table(['До тика','Ограничение','Все линии, %','Номинал, %','Выпуск','Изм. / 100 т.','Циклы с товаром','Доставлено, ед.','Объём','Оборот','Кузов, %','Полный бункер, т.'],
    recent.map(r=>[r.end,esc(causes[r.constraint]??r.constraint),num(r.load),num(r.technical),r.output,num(r.outputChange100),
     num(r.trips),num(r.delivered),num(r.deliveredVolume),num(r.turnover),num(r.payloadPct),num(r.fullTicks)]))+
   '<details><summary>Партия, затраты и оплаченный сбыт</summary><p>Монеты. Труд и энергия в среднем за полностью наблюдавшуюся партию. Инвестиции, логистика и продажи относятся к владельцу. Изменение выпуска между окнами не доказывает эффект покупки.</p>'+
   table(['До тика','Цикл, т.','Ставка / 100 т.','Труд','Энергия','Инвестиции','Логистика','Сбыт'],recent.map(r=>[r.end,
    esc(Object.entries(r.cycles).map(([k,v])=>k+' · '+v).join(', ')),num(r.wage100),cash(r.batchLaborMinor),
    cash(r.batchEnergyMinor),cash(r.ownerInvestmentMinor),cash(r.ownerLogisticsMinor),cash(r.ownerSalesMinor)]))+'</details>';
 }
 function choose(){
  component.replaceChildren();
  for(const key of new Set(plants.get(plant.value).flatMap(w=>Object.keys(w.inputs))))component.add(new Option(names[key]??key,key));
  draw();
 }
 plant.onchange=choose;component.onchange=metrics.onchange=draw;
 block.ontoggle=()=>{if(block.open&&!component.options.length)choose();};
}

function showCommunity(root,samples){
 if(!samples?.length){
  root.insertAdjacentHTML('beforeend','<p>Занятость и муниципальные счета 1.7 · нет измерений на этой границе</p>');
  return;
 }
 const pane=document.createElement('details');
 pane.open=true;
 pane.innerHTML='<summary>Занятость и муниципальные счета</summary><label>Снимок на тике <select></select></label><div></div>';
 const selector=pane.querySelector('select');
 for(const s of samples)selector.add(new Option(s.tick,s.tick));
 selector.selectedIndex=samples.length-1;
 function display(){
  const {city:c,assets,market}=samples[selector.selectedIndex],d=c.data;
  const cards=[['Жителей',c.residents],['В бизнесе',c.privateJobs],['Свободно',c.unemployed],['Доходы',money(c.income)],
   ['Потребительский бюджет',money(c.funded)],['Покупки',money(c.paid)],['Налог '+c.taxPercent+'%',money(c.tax)],
   ['Казна',money(c.treasury)],['Помощь',money(d.subsidy)],['Дефицит зарплат',money(d.shortfall)],
   ['Деньги в мире',money(c.total)],['Расхождение',money(c.error)]];
  if(d.facts){
   const paid=[...d.facts.civicTicks,...d.facts.privateTicks].reduce((a,b)=>a+b,0);
   const tick=samples[selector.selectedIndex].tick;
   cards.push(['Оплачено, человеко-тиков',paid],['Полная занятость',tick?(paid/tick).toFixed(2):'—'],
    ['Сбережения',money(d.living.savings)],['Из сбережений',money(d.facts.durablePaid)]);
  }
  if(c.migration){
   const m=c.migration;
   const reasons={Disabled:'Отключена',PopulationCap:'Достигнут предел',BelowEmployment:'Низкая занятость',Food:'Мало еды',
    Treasury:'Нет свободных средств казны',Welfare:'Низкое благополучие',Growth:'Приток',Fraction:'Копится доля жителя',
    Crisis:'Длительный кризис',ShortCrisis:'Короткий спад',NoFreeResidents:'Все заняты',Pending:'До первого расчёта'};
   cards.push(['Жителей на старте',m.initial],['Предел населения',m.maximum],['Прибыло',m.arrivals],['Выбыло',m.departures],
    ['Миграция',m.enabled?'Включена':'Отключена'],['Темп за 1000 тиков',m.rate+' ‰'],['Причина',reasons[m.reason]??m.reason],
    ['Благополучие, среднее',m.smoothed??'—']);
   if(m.factors)cards.push(...['Занятость','Покупательная способность','Питание','Прочие товары','Бюджет','Дороги и службы'].map((k,i)=>[k,m.factors[i]+'%']));
  }
  const rows=['Столица','Администрация','Коммунальные службы','Образование и медицина'].map((name,i)=>
   '<tr><td>'+name+'</td><td>'+esc(d.jobs[i])+'</td><td>'+money(d.salary[i])+'</td></tr>');
  pane.querySelector('div').innerHTML='<div class="metric-grid">'+cards.map(([k,v])=>'<div class="metric"><span>'+esc(k)+'</span><b>'+esc(v)+'</b></div>').join('')+
   '</div><table><thead><tr><th>Источник</th><th>Занято</th><th>Выплачено</th></tr></thead><tbody>'+rows.join('')+
   '</tbody></table><p>'+(d.living?'Хлеб, молочные, выпечка, быт, здоровье, ремонт, прочие · ':'Хлеб, молочные, выпечка, мебель и электроника · ')+d.spend.map(money).join(' / ')+
   '</p><p>Закупки города · '+d.procurement.map(money).join(' / ')+' · свободно в казне '+money(c.available)+
   '</p><p>Требуют обслуживания · '+assets.filter(a=>a.asset.warning>0).length+'   ·   заявок без предложения по лимиту · '+
   market.filter(x=>x.funded>0&&!x.available).length+'</p><p>Начальные средства '+money(c.initial)+' + поступления '+money(c.externalIn)+' − отток '+money(c.externalOut)+'</p>';
 }
 selector.onchange=display;display();root.appendChild(pane);
}
function showMeasurements(root,m){
 if(!m)return;
 const t=m.treasury,c=m.cycles,rows=m.inputs??[];
 if(!rows.length&&t?.net==null&&c?.completed==null)return;
 const block=document.createElement('details');
 block.className='production-flow';
 const coins=v=>v==null?'—':money(v);
 block.innerHTML='<summary>Сырьё, оплата рейсов и казна</summary>'+
  (m.legacyThrough?'<p>До t'+esc(m.legacyThrough)+' часть измерений недоступна.</p>':'')+
  (rows.length?'<p>Штуки на конец наблюдения. Каналы пересекаются. Наличие не гарантирует покупку по доступной цене.</p>'+
    table(['Участник','Предприятие','Товар','Вход','На технике','В пути','К выдаче','Рынок','Заказ','Импорт'],
    rows.map(r=>['actor','enterprise','item','input','machines','inTransit','waiting','localUnits','orderable','importUnits'].map(k=>esc(r[k]??'—')))):'')+
  (c?.completed==null?'':'<p>Учтены полностью наблюдавшиеся циклы автопланов, включая оплату последнего тика.</p>'+
   table(['Циклы','С выгрузкой','Выгружено, ед.','Оплачено','Открыто','Прервано','Неполные данные'],[[c.completed,c.productive,c.unloaded,coins(c.paid),c.opened,c.interrupted,c.partial??'—']]))+
  (t?.net==null?'':'<p>Казна за наблюдаемый период, монеты. Расходы указаны положительными суммами.</p>'+
   table(['Налоги','Регулярные без налогов','Активы','Поддержка','Прочие поступления','Зарплаты','Социальные','Региональные','Прочие расходы','Сальдо','Расхождение'],
    [['tax','regularExTax','assets','support','otherIn','salary','social','provincial','otherOut','net','residual'].map(k=>coins(t[k]))]));
 root.append(block);
}
function showTransport(root,windows,shops){
 if(!windows?.length&&!shops?.length)return;
 const block=document.createElement('details');
 block.className='production-flow';
 block.innerHTML='<summary>Перевозки и местная торговля</summary><div class="button-row"></div><div class="flow-report"></div>';
 root.append(block);
 const report=block.lastElementChild,filters=[];
 for(const [key,name] of [['actor','Участник'],['vehicle','Машина'],['route','Маршрут'],['start','Тики']]){
  const label=document.createElement('label'),select=document.createElement('select');
  label.textContent=name+' ';label.append(select);block.children[1].append(label);
  filters.push([key,select]);select.onchange=draw;
 }
 function draw(){
  let rows=windows||[];
  for(const [key,picker] of filters){
   const old=picker.value;
   picker.replaceChildren(new Option('Все',''));
   const ends=new Map();
   for(const r of rows)ends.set(r[key],Math.max(ends.get(r[key])||0,r.end));
   for(const id of [...ends.keys()].sort((a,b)=>a-b)){
    const label=key==='start'?(id+1)+'–'+ends.get(id):
      (key==='route'&&!id?'Вне маршрута':'№'+id);
    picker.add(new Option(label,id));
   }
   picker.value=old;
   if(picker.selectedIndex<0)picker.selectedIndex=0;
   if(picker.value)rows=rows.filter(r=>String(r[key])===picker.value);
  }
  const total=k=>rows.reduce((s,r)=>s+r[k],0),pct=(a,b)=>b?(a*100/b).toFixed(1)+' %':'—';
  const reasons={Empty:'Порожняк',MultiStop:'Между точками',Outbound:'Вывоз',FetchingEmpty:'За сырьём',
   ReturningInput:'Доставка сырья',ReturningEmpty:'Возврат'};
  const counts={};
  for(const row of rows)for(const [k,v] of Object.entries(row.reasons||{}))counts[k]=(counts[k]||0)+v;
  report.innerHTML=rows.length?
   table(['Пробег, кл.','Порожняком','Загрузка по пробегу','С грузом','При отправке','Циклы','Срочно','Остановки','Оплата водителей'],
    [[total('distance'),total('empty')+' · '+pct(total('empty'),total('distance')),pct(total('work'),total('potential')),
     pct(total('work'),total('potential')-total('emptyCapacityDistance')),
     pct(total('departureVolume'),total('departureCapacity')),total('cycles'),rows.every(r=>r.urgentTrips!=null)?total('urgentTrips'):'—',total('stops'),money(total('payroll'))]])+
   table(['Отправления','< 10 %','< 20 %','< 50 %','< 70 %','Погружено / выгружено, объём','Очередь, т.','Задержка движения, т.','Вручную, т.'],
    [[total('legs'),total('below10'),total('below20'),total('below50'),total('below70'),total('loaded')+' / '+total('delivered'),
     total('queue'),total('wait'),total('manualTicks')]])+
   (rows.every(r=>r.replans!=null)?table(['Ждали товар, т.','Ждали место, т.','Без водителя, т.','Без оплаты, т.','Поиск пути','Погрузка, т.','Разгрузка, т.'],
    [[total('awaitingStock'),total('awaitingSpace'),total('driverShortage'),total('budgetShortage'),total('replans'),total('loadingTicks'),total('unloadingTicks')]]):'')+
   '<p>Загрузка взвешена по вместимости и пройденным клеткам. Пороги вложенные, включая пустые отправления. Остановки учитываются для многоточечных маршрутов.</p>'+
   (total('below70')?'<p>Отправления с загрузкой ниже 70 % · '+Object.entries(counts).map(([k,v])=>esc(reasons[k]||k)+' '+v).join(' · ')+'</p>':'')
   :'<p>Нет наблюдений транспорта.</p>';
  const owner=filters[0][1].value;
  const stalls=(shops||[]).filter(s=>!owner||String(s.actor)===owner);
  if(stalls.length)report.innerHTML+='<h4>Лавочки на конец снимка</h4>'+table(['Участник','Лавка','Уровень','Товаров на витрине','К выдаче, партий','Заявки','Продано, ед.','Выручка'],
   stalls.map(s=>[s.actor,s.shop,s.level,s.shelves.filter(r=>r.shelf.open).length,s.waiting.length,s.demand.length,
    s.shelves.reduce((n,x)=>n+x.sold,0),money(s.shelves.reduce((n,x)=>n+x.revenue,0))]));
 }
 draw();
}
function paintEconomy(){
 const data=lastReport;if(!data)return;
 const samples=data.samples||[],live=samples.length?samples[samples.length-1]:{},pick=(a,b)=>a!=null?a:b;
 const treasuryNow=pick(data.treasuryBalanceMinor,live.treasuryBalanceMinor),municipalNow=pick(data.municipalMinor,live.municipalMinor),budgetNow=pick(data.orderBudgetMinor,live.orderBudgetMinor);
 const populationNow=pick(data.population,live.population),employedNow=pick(data.employed,live.employed),unemployedNow=pick(data.unemployed,live.unemployed);
 const builtNow=pick(data.buildings?.constructed,live.constructedBuildings),existingNow=pick(data.buildings?.existing,live.existingBuildings),activeNow=pick(data.activeProductions,live.activeProductions);
 const harvestedNow=pick(data.flows?.harvested,live.harvested),producedNow=pick(data.flows?.produced,live.produced);
 const cards=[['Касса казны',coins(treasuryNow)],['Муниципальный капитал',coins(municipalNow)],['Бюджет заказов',coins(budgetNow)],['Население',populationNow==null?'—':populationNow+' чел.'],['Заняты',employedNow==null?'—':employedNow+' чел.'],['Без работы',unemployedNow==null?'—':unemployedNow+' чел.'],['Построено',builtNow??'—'],['Существует зданий',existingNow??'—'],['Действующие производства',activeNow??'—'],['Добыто',harvestedNow??'—'],['Произведено',producedNow??'—']];
 const people=(data.participants&&data.participants.length?data.participants:(live.participants||[])).map(p=>({...p,human:p.human||p.actor===1}));
 const policy=currentSeries()?.plan?.electionPolicy;
 const human=policy?.human==='algorithmic'?'Участник 1 · алгоритм':'Участник 1 · голосование';
 const npc=table(['Участник','Деньги','Капитал','Производства','Уровень','XP','Техника','Состояния производств'],people.map(p=>[
  '<button class="quiet" data-actor-card="'+esc(p.actor)+'">'+esc(p.human?human:'NPC '+p.actor)+'</button>',
  coins(p.cashMinor),coins(p.capitalMinor),p.productionBuildings??'—',p.maximumProductionLevel??'—',p.industrialXp??'—',p.vehicles??'—',esc(p.productionReasons?.join(', ')||'—')]));
 const politics=data.elections;
 const elections=politics?'<h3>Выборы</h3><p>Режим: '+esc(({Sandbox:'песочница',Victory:'победа',Competitive:'соревнование'})[politics.mode]??politics.mode)+(politics.sandboxStartedAtTick!=null?' · песочница с t'+politics.sandboxStartedAtTick:'')+'</p>'+table(['Выборы','Тик','Победитель','Голоса кандидатов'],politics.results.map(e=>['#'+e.id.value,e.votingTick,e.winner?.value??'Нет большинства',esc(e.tally.map(v=>'#'+v.candidate.value+' — '+v.weight).join(', '))])):'';
 const contractSource=Object.keys(data.contracts||{}).length?data.contracts:(live.contracts||{});
 const contracts=Object.entries(contractSource).map(([k,v])=>k+': '+v).join(', ')||'нет';
 const limits=(data.limitations||[]).map(x=>'<li>'+esc(x)+'</li>').join('');
 const body=renderHealth(data.health)+'<div class="metric-grid">'+cards.map(([a,b])=>'<div class="metric"><span>'+esc(a)+'</span><strong style="font-size:18px">'+esc(b)+'</strong></div>').join('')+'</div><p>'+(['real-economy-v1-6','real-economy-v1-7','real-economy-v1-8','real-economy-v1-9','real-economy-v1-10','real-economy-v1-11'].includes(data.identity?.economyProfileId)?'':'Договоры поставки: '+esc(contracts)+'. ')+'Статус прогона: '+esc(labels[data.status]||data.status||'идёт')+(data.elapsedMilliseconds==null?'':', '+Math.round(data.elapsedMilliseconds/1000)+' с')+'.</p>'+(data.identity?.economyProfileId?'<p>'+esc(currentSeries()?.plan?.economyName||profileLabel(data.identity.economyProfileId))+' · '+esc(seriesMap(currentSeries().plan))+' · seed '+esc(data.identity.seed??'')+(data.identity.commit?' · Git '+esc(data.identity.commit.slice(0,12)):'')+'</p><details><summary>Идентификаторы мира</summary>'+esc(data.identity.economyProfileId)+' · '+esc(data.identity.scenarioId)+'</details>':'')+(data.identity?.commitNote?'<p>'+esc(data.identity.commitNote)+'</p>':'')+'<ul>'+limits+'</ul>';
 const recent=data.events?.recent?.length?data.events.recent:(live.recentEvents||[]);
 const industry=(data.industrial??[]).map((s,i)=>'<details '+(i===0||i===2?'open':'')+'><summary>'+esc(s.title)+'</summary><p>'+esc(s.note)+'</p>'+
  table(s.headers,s.rows.map(row=>row.map(v=>esc(v??'—'))))+'</details>').join('');
 $('economy-report').innerHTML=body+'<div id="production-report"></div>'+industry+elections;
 showPerformance($('production-report'),data.performance);
 showCommunity($('production-report'),data.community);
 showMeasurements($('production-report'),data.measurements);
 showTransport($('production-report'),data.transport,data.shops);
 $('npc-report').innerHTML=npc+(recent.length?'<h3>Последние события</h3>'+recent.map(e=>'<p>Тик '+esc(e.tick)+' · '+esc(e.type)+' · участник '+esc(e.actor??'—')+' · '+esc(e.reason||e.item||'')+'</p>').join(''):'');

}
async function loadEconomy(){
 if(!$('attempt').value)return;
 const job=currentJob();if(!job)return;
 const attempt=attemptKey(),key=attempt+'/'+(job.progress?.tick??'')+'/'+job.status;
 if(key===economyKey&&lastReport)return;
 economyKey=key;
 try{
  const report=await api(query('/api/economy',attemptParams()));
  if(key!==economyKey||attempt!==attemptKey())return;
  lastReport=report;paintEconomy();
 }catch(error){if(key===economyKey&&attempt===attemptKey()){economyKey='';throw error;}}
}
function samaraClock(iso){
 const t=Date.parse(iso);if(!Number.isFinite(t))return '—';
 return new Date(t).toLocaleString('ru-RU',{timeZone:'Europe/Samara',hour:'2-digit',minute:'2-digit',second:'2-digit'})+' (Самара)';
}
function durationText(x){
 if(x==null)return '—';
 const n=Math.max(0,Math.round(x)),h=Math.floor(n/3600),m=Math.floor(n%3600/60);
 return [h&&h+' ч',m&&m+' мин',(n%60||!n)&&n%60+' с'].filter(Boolean).join(' ');
}
function speedGraph(history){
 const rows=(history??[]).filter(r=>Number.isFinite(r[0])&&Number.isFinite(r[1]));
 if(rows.length<2)return '';
 const start=rows[0][0],span=Math.max(.1,rows.at(-1)[0]-start);
 const max=Math.max(.1,...rows.map(r=>r[1]));
 const x=t=>Math.round((t-start)/span*560);
 let bars='',line='',move=true;
 rows.forEach(([t,v,phase],i)=>{
  const left=x(t),right=x(rows[i+1]?.[0]??t);
  if(['checkpointing','exporting','paused','preparing'].includes(phase)){
   bars+='<rect x="'+left+'" width="'+Math.max(2,right-left)+'" height="60" opacity=".23" fill="'+
    ({checkpointing:'#efc081',exporting:'#8ebae5',paused:'#899196',preparing:'#8ebae5'})[phase]+'"/>';
   move=true;
  }else{
   line+=(move?'M':'L')+left+' '+(57-54*v/max).toFixed(1)+' ';move=false;
  }
 });
 return '<figure class="speed-graph"><figcaption>Скорость, тик/с · до '+max.toFixed(1).replace('.',',')+' · последние '+durationText(span)+'</figcaption>'+
  '<svg viewBox="0 0 560 60" preserveAspectRatio="none" aria-label="Скорость моделирования во времени" role="img">'+bars+
  '<path d="'+line+'" fill="none" stroke="currentColor" stroke-width="2" vector-effect="non-scaling-stroke"/></svg>'+
  (bars?'<small>Золотой · сохранение　 Голубой · выгрузка　 Серый · пауза</small>':'')+'</figure>';
}
function gpuFacts(g){
 const value=(n,unit)=>n==null?'нет данных':Number(n).toLocaleString('ru-RU')+unit;
 return '<b>'+esc(g.name)+'</b> · '+esc(g.uuid)+' · загрузка '+value(g.utilization,'%')+
  '<br>VRAM занято '+value(g.usedMiB,' МиБ')+' · свободно '+value(g.freeMiB,' МиБ')+' · всего '+value(g.totalMiB,' МиБ')+
  ' · '+value(g.temperatureC,' °C')+' · '+value(g.powerW,' Вт')+
  (g.processes?.length?'<br>Вычисления · '+g.processes.map(p=>esc(p.name)+' #'+esc(p.pid)+' '+value(p.usedMiB,' МиБ')).join(', '):'')+
  (g.sampledAt?' · '+esc(new Date(g.sampledAt*1000).toLocaleTimeString()):'');
}
function strategyFacts(q){
 if(!q?.actors)return '';
 return '<h3>Локальная модель · '+(q.timing==='strict'?'Строгий режим':'Асинхронный совет')+'</h3>'+
 '<p>Ожидают '+q.waiting+' · в работе '+q.active+' · готовы '+q.ready+'</p>'+
 q.actors.map(a=>'<p><b>№'+a.actorId+' · '+esc(a.profile)+'</b> · '+esc(a.reported??a.model)+
  (a.reported?'':' (запрошена)')+' · запросов '+a.sent+' · валидных '+a.success+' · ошибок '+a.errors+
  ' · выбрано иначе '+a.changed+' · принятых первых команд '+a.applied+' · возвратов к алгоритму '+a.fallback+
  ' · '+a.latency+' мс'+(a.tokens?' · токенов ответа '+a.tokens:'')+(a.lastError?' · '+esc(a.lastError):'')+'</p>').join('')+
  (q.evidence!=='Applied'?'<p class="run-warning">Часть участников не применила ответ модели или использовала резервное управление.</p>':'');
}
function liveResources(p,job){
 const r=state.resources;
 if(!r)return '';
 const fmt=n=>n==null?'нет данных':Number(n).toLocaleString('ru-RU',{maximumFractionDigits:2});
 const h=r.hardware;
 const gpu=h.gpus.map(gpuFacts).join('<br>');
 return strategyFacts(p.modelQueue)+'<div class="live-machine"><b>Ресурсы компьютера</b> · активных миров '+r.active.length+' · работников в этом мире до '+fmt(p.workerLimit)+
 '<br>CPU системы '+(h.systemCpu==null?'нет данных счётчика ОС':fmt(h.systemCpu)+'%')+
 ' · Runner '+fmt(p.cpuLoad??p.cpuAverage)+' с CPU/с · RAM '+(p.workingSetBytes?bytes(p.workingSetBytes):'нет данных')+
 ' · пик '+(p.peakWorkingSetBytes?bytes(p.peakWorkingSetBytes):'нет данных')+
 '<br>'+(gpu||'GPU · нет данных от драйвера NVIDIA')+(job?.mode==='hybrid'?' · размещение модели смотрите в ресурсах':' · расчёт на CPU')+'</div>';
}
function performanceFacts(p,series,job){
 const plan=series.plan;
 const world='<div class="run-world">'+esc(seriesMap(plan))+' · '+esc(planEconomy(plan,job))+' · '+modeLabel(plan)+' · Перемещение ×'+Number(plan.movementSpeedMultiplier??1).toFixed(2)+'</div>';
 const ending={succeeded:'Завершён',completed:'Завершён',failed:'Ошибка',cancelled:'Остановлен',timeout:'Истёк лимит',interrupted:'Прерван'};
 if(!p)return world+'<p>'+esc(ending[job?.status]?ending[job.status]+'. Измерения Runner недоступны.':'Подготовка мира. Ожидаем первое измерение.')+'</p>';
 const paused=p.status==='paused';
 const finished=ending[job?.status]??ending[p.status];
 const phase={preparing:'Подготовка результатов',stopping:'Остановка',running:'Моделирование',paused:'Пауза',checkpointing:'Сохранение',exporting:'Экспорт','waiting-model':'Ожидание модели',voting:'Голосование','model-preflight':'Подготовка модели'}[p.status];
 const status=finished??phase??labels[p.status]??'Подготовка';
 const counter=n=>n==null?'—':String(n).replace(/\B(?=(\d{3})+(?!\d))/g,' ');
 const pct=p.percent??(p.target?100*p.tick/p.target:0);
 const total=counter(p.tick)+' / '+counter(p.target)+' тиков · '+Number(pct).toFixed(1).replace('.',',')+'%';
 // Старый heartbeat продвигал окна во время экспорта. Не выдаём их за скорость моделирования.
 const legacy=p.simulationSeconds==null&&(p.status==='exporting'||p.exportMilliseconds!=null);
 const rates=legacy?null:paused?p.beforePause:p;
 const hint=legacy?'В старой записи время расчёта и экспорта не разделено.':
  paused?rates?'Перед паузой, последнее измерение t'+rates.tick:'Полного окна до паузы нет.':
  p.status==='exporting'?'Скорость зафиксирована до начала экспорта.':
  !finished&&rates?.ticksPerSecond60==null?'Для каждого окна нужен непрерывный интервал работы.':'';
 const budget=p.budget;
 const mayTimeout=!finished&&p.status==='running'&&budget?.remainingSeconds!=null&&
  p.estimatedRemainingSeconds>budget.remainingSeconds&&Date.now()-Date.parse(p.heartbeatAt)<=6000;
 const timeout=job?.status==='timeout'?job.diagnostics?.[job.attempt]:null;
 const time=['Активно в попытке '+durationText(timeout?.activeSeconds??p.activeSeconds)];
 if(!finished&&Number.isFinite(p.estimatedRemainingSeconds)&&etaText(p).startsWith('≈')){
  const forecast=new Date(Date.now()+1000*p.estimatedRemainingSeconds);
  const trend={slowing:'замедление',faster:'ускорение',stable:'стабильно'}[p.etaTrend];
  time.push('До цели мира ≈ '+durationText(p.estimatedRemainingSeconds)+(trend?' · '+trend:' · предварительно'));
  if(Number.isFinite(forecast.getTime()))time.push('Окончание расчёта около '+forecast.toLocaleTimeString('ru-RU',{hour:'2-digit',minute:'2-digit'}));
  if(series.jobs?.length>1){
   const seriesLeft=seriesEta(series);
   time.push('Вся серия '+(seriesLeft==null?'· уточнение прогноза':'≈ '+durationText(seriesLeft)));
  }
 }
 if(p.simulationSeconds!=null)time.push('Моделирование '+durationText(p.simulationSeconds));
 if(p.modelWaitSeconds)time.push('из них ожидание модели '+durationText(p.modelWaitSeconds));
 if(p.checkpointSeconds)time.push('Сохранение '+durationText(p.checkpointSeconds));
 if(p.pauseSeconds)time.push('Пауза '+durationText(p.pauseSeconds));
 if(timeout?.cleanupSeconds!=null)time.push('Завершение '+durationText(timeout.cleanupSeconds));
 const exporting=p.status==='exporting'||finished&&p.exportMilliseconds!=null;
 const exportTime=p.exportSeconds??(p.exportMilliseconds!=null?p.exportMilliseconds/1000:null);
 const estimate=exporting?['Экспорт',exportTime==null?'идёт запись':exportTime.toLocaleString('ru-RU',{maximumFractionDigits:1})+' с']:
  finished?['Прошло',durationText(p.elapsedSeconds)]:['Осталось',p.status==='checkpointing'?'сохранение':etaText(p)];
 const age=Date.parse(p.heartbeatAt);
 const stale=Number.isFinite(age)?' · последний сигнал '+durationText((Date.now()-age)/1000)+' назад':'';
 const limit=finished?(finished==='Истёк лимит'?'Последний подтверждённый тик '+(p.lastCompletedTick??p.tick)+stale+(job?.timeoutSeconds?' · предел '+durationText(job.timeoutSeconds):''):''):
  budget?.reason==='active-limit'?'Лимит исчерпан. Сохраняем результат, до '+durationText(budget.cleanupRemainingSeconds):
  (budget?.limitSeconds===null||job?.timeoutSeconds===null||!budget&&plan.timeoutSeconds===null)?'Ограничение времени: выключено':
  budget?'Ограничение времени: '+durationText(budget.limitSeconds)+' · осталось '+durationText(budget.remainingSeconds):
  job?.timeoutSeconds?'Ограничение времени: '+durationText(job.timeoutSeconds)+' · остаток недоступен':'';
 const tech=[(finished?'Последняя фаза Runner ':'Фаза ')+(p.phase??p.status),'heartbeat '+samaraClock(p.heartbeatAt),'последнее продвижение '+samaraClock(p.lastAdvancedAt),
  'пик памяти '+(p.peakWorkingSetBytes?bytes(p.peakWorkingSetBytes):'—'),'checkpoint '+(p.checkpointBytes==null?'—':bytes(p.checkpointBytes)),
  'запись файлов '+(p.exportMilliseconds==null?'—':Math.round(p.exportMilliseconds)+' мс'),'серия '+(series?.bytes?bytes(series.bytes):'—')];
 const mode=({brief:'Краткая',normal:'Обычная',detailed:'Подробная'})[job?.recording??plan.recording];
 if(mode)tech.push('запись '+mode+(p.indexedHistory?' · индекс решений':''));
 if(p.checkpointMs!=null)tech.push('последняя точка '+durationText(p.checkpointMs/1000));
 if(p.dataBytes?.decisions!=null)tech.push('решения на диске '+bytes(p.dataBytes.decisions));
 if(p.indexedHistory&&!p.dataBytes?.decisions)tech.push('журнал решений формируется при экспорте');
 if(p.scale)tech.push('решения '+counter(p.scale.turns));
 const history=['decisions','commands','events','ledger','samples','frames'].map(k=>p.dataBytes?.[k]).filter(Number.isFinite);
 if(history.length)tech.push('измеренные журналы и срезы на диске '+bytes(history.reduce((a,b)=>a+b,0)));
 if(p.etaWindowSeconds)tech.push('окно скорости '+p.etaWindowSeconds+' с');
 if(p.etaBlocks!=null)tech.push('блоков прогноза '+p.etaBlocks+' · без финального экспорта');
 if(p.modelQueue)tech.push('в очереди '+p.modelQueue.waiting+' · выполняется '+p.modelQueue.active);
 const from=p.startTick?' · от t'+p.startTick:'';
 const stats=[['За 30 с',rate(rates?.ticksPerSecond30)],['За 60 с',rate(rates?.ticksPerSecond60)],
  [p.simulationSeconds!=null?'Средняя':'Средняя за активное время',rate(legacy?null:p.ticksPerSecond)],estimate];
 return '<div class="run-facts">'+world+'<div class="run-heading"><strong>'+esc(total+from)+'</strong><span>'+esc(status)+'</span></div>'+
  '<progress aria-label="Ход прогона" max="100" value="'+esc(pct)+'"></progress>'+
  '<div class="run-rates">'+stats.map(([label,value])=>'<div>'+esc(label)+'<strong>'+esc(value)+'</strong></div>').join('')+'</div>'+
  speedGraph(p.speedHistory??job?.progress?.speedHistory)+(!finished?liveResources(p,job):'')+
  (p.inspectionWarning?'<p class="run-warning">Ошибка точки 3D · '+esc(p.inspectionWarning)+'</p>':'')+
  (p.checkpointWarning?'<p class="run-warning">Не удалось записать точку восстановления · '+esc(p.checkpointWarning)+
   (p.checkpointTick!=null?' · последняя проверенная точка t'+esc(p.checkpointTick):' · в этой попытке ещё нет точки')+'</p>':
   p.checkpointTick!=null?'<p>Последняя проверенная точка · t'+esc(p.checkpointTick)+'</p>':'')+
  (!finished&&p.status==='running'&&rates?.ticksPerSecond60>0&&rates.ticksPerSecond60<p.ticksPerSecond*.7?'<p class="run-warning">Скорость ниже средней более чем на 30%. Расчёт продолжается.</p>':'')+
  (hint?'<p class="run-hint">'+esc(hint)+'</p>':'')+'<p>'+esc(time.join(' · '))+'</p>'+
  (limit?'<p>'+esc(limit)+'</p>':'')+
  (mayTimeout?'<p class="run-warning">При такой скорости лимит Runner может закончиться до достижения цели.</p>':'')+
  '<details class="run-tech" data-run="'+esc([series.id,job?.id,job?.attempt].join('/'))+'"><summary>Диагностика прогона</summary><p>'+esc(tech.join(' · '))+'</p>'+
  measuredTime(p)+(!finished?'<p>'+esc(diagnosis(p))+'</p>':'')+involvement(p.decisions)+'</details></div>';
}
function failureFacts(job,number){
 const result=job?.diagnostics?.[number];
 if(!result)return [];
 const kind={simulation:'Ошибка симуляции','model-unavailable':'Модель недоступна','model-policy':'Остановка по протоколу модели',
  cancelled:'Отмена пользователем',timeout:'Истёк лимит всего прогона',export:'Ошибка выгрузки или расчёта метрик',
  runner:'Остановка процесса Runner',interrupted:'Потеря связи с очередью',configuration:'Ошибка подготовки'};
 const actions={'tick-committed':'Завершён тик','recovery-checkpoint-written':'Сохранена точка восстановления','artifacts-exported':'Выгружены файлы Runner'};
 const queue=result.modelQueue;
 const checkpoint=result.checkpointFiles?.length?(result.checkpointTick!=null?'t'+result.checkpointTick+' · ':'')+result.checkpointFiles.join(', '):'—';
 return [['Завершение',kind[result.kind]??result.kind],['Код',result.code],['Причина',result.message],
  ['Тик / цель',(result.tick??'—')+' / '+result.target],['Последний этап',labels[result.phase]??result.phase],
  ['Последнее успешное действие',actions[result.lastSuccessfulAction]??result.lastSuccessfulAction],
  ['Потрачено',result.elapsedSeconds==null?null:Math.round(result.elapsedSeconds)+' с'],
  ['Heartbeat',samaraClock(result.heartbeatAt)],['Продвижение',samaraClock(result.lastAdvancedAt)],
  ['Пиковая память Runner',result.peakWorkingSetBytes==null?null:bytes(result.peakWorkingSetBytes)],
  ['Очередь модели',queue?'в работе '+queue.active+', ожидают '+queue.waiting+' / '+queue.capacity+', готовы '+queue.ready:null],
  ['Точка восстановления',checkpoint],['Ограничение восстановления',result.checkpointWarning],
  ['Продолжение',job.resumeAttempts?.includes(number)?'Продолжить с точки или повторить с начала':'Повторить с начала']];
}
function failureCard(job,number){
 const facts=failureFacts(job,number),origin=job?.attemptOrigins?.[number];
 return (facts.length?'<h3>Завершение прогона</h3><dl class="review-facts">'+facts.filter(([,v])=>v!=null).map(([k,v])=>'<dt>'+esc(k)+'</dt><dd>'+esc(v)+'</dd>').join('')+
  '</dl><button type="button" class="quiet" data-copy-diagnostic>Копировать диагностику</button>':'')+
  (origin?'<p>Продолжение попытки № '+esc(origin)+(job.mode==='hybrid'?'. Результат доступен для просмотра, научные пары используют непрерывные прогоны.':'. Прерывание записано в истории исследования.')+'</p>':'');
}
$('page-detail').addEventListener('click',e=>{
 if(!e.target.closest('[data-copy-diagnostic]'))return;
 const params=attemptParams();
 const report=['Delsk Research Lab · '+params.id+' · '+params.job+' · попытка '+params.attempt,
  ...failureFacts(currentJob(),Number(params.attempt)).filter(([,v])=>v!=null).map(([k,v])=>k+' — '+v)].join('\n');
 copyText(report).catch(alertError);
});
async function loadDiagnostics(){
 const key=attemptKey();
 const job=currentJob();if(!job||!$('attempt').value){$('diagnostics').textContent='Прогон ещё не начат.';return;}
 let progress=Number($('attempt').value)===job.attempt?job.progress:null;
 if(!progress){
  try{const file=await api(query('/api/preview',{id:selectedId,path:'runs/'+job.id+'/'+$('attempt').value+'/run-progress.json'}));progress=JSON.parse(file.text);}
  catch(e){progress=null;}
 }
 if(key!==attemptKey())return;
 const latest=Number($('attempt').value)===job.attempt;
 const facts=latest&&job.status==='running'?'':performanceFacts(progress,currentSeries(),latest?job:null);
 const names=[...new Set(['checks/'+job.id+'-a'+$('attempt').value+'.stdout.log','checks/'+job.id+'-a'+$('attempt').value+'.stderr.log',...(latest&&job.logs||[]).map(path=>String(path).replace(/\\/g,'/').replace(selectedId+'/',''))])];
 const blocks=[];
 for(const path of names){
  if(key!==attemptKey())return;
  try{const r=await api(query('/api/preview',{id:selectedId,path,tail:'1'}));blocks.push('<h3>'+esc(path)+'</h3><p class="muted">'+bytes(r.size)+(r.cursor?' · показан конец, не весь файл':'')+'</p><pre>'+esc(r.text||'Журнал пуст')+'</pre>');}
  catch(e){blocks.push('<p class="muted">'+esc(path)+': '+esc(e.message)+'</p>');}
 }
 if(key===attemptKey())setContent('diagnostics',failureCard(job,Number($('attempt').value))+facts+(blocks.join('')||'<p>Журналов попытки пока нет.</p>'));
}
function ballotOptions(count, selected='self'){
 const options=[['self','За себя'],...Array.from({length:count},(_,i)=>[String(i+2),'NPC '+(i+2)])];
 return options.map(([value,label])=>'<option value="'+value+'" '+(value===String(selected)?'selected':'')+'>'+label+'</option>').join('');
}
let citySubmitting=false,cityModelCopy=null;
function drawCityMap(map){
 const canvas=$('city-projection');
 if(canvas.dataset.map===map.id)return;
 const cell=10,ctx=canvas.getContext('2d');
 canvas.dataset.map=map.id;
 $('map-main').hidden=!map.preview.main;
 canvas.width=map.width*cell;
 canvas.height=map.height*cell;
 canvas.setAttribute('aria-label',map.label+' · '+map.width+' × '+map.height+' · схема дорог, участков, ресурсов и города');
 ctx.fillStyle='#213934';ctx.fillRect(0,0,canvas.width,canvas.height);
 for(const [layer,cells] of Object.entries(map.preview)){
  ctx.fillStyle=getComputedStyle(canvas).getPropertyValue('--map-'+layer).trim();
  const gap=layer==='roads'||layer==='main'?0:1;
  for(const index of cells){
   const x=(index%map.width)*cell,z=Math.floor(index/map.width)*cell;
   ctx.fillRect(x+gap,z+gap,cell-gap*2,cell-gap*2);
  }
 }
}
function cityConnection(){
 const provider=$('city-provider').value;
 if(!provider)return 'Подключение не выбрано';
 const name=$('city-model-profile').selectedOptions[0]?.value?$('city-model-profile').selectedOptions[0].textContent:'';
 const model=$('city-model').value.trim(),parts=[provider==='openai'?'OpenAI-compatible':'Ollama'];
 // Адрес с учётными данными, путём или параметрами в сводку не попадает.
 try{
  const url=new URL(cityModelEndpoint(provider));
  if(['127.0.0.1','localhost','[::1]'].includes(url.hostname)&&url.port)parts.push('порт '+url.port);
 }catch{ /* Проверку подключения выполняет сервер. */ }
 const safe=s=>s&&!/(?:sk-|bearer |token|key=|@|:\/\/|\?)/i.test(s);
 if(safe(name))parts.push(name);
 if(safe(model))parts.push(model);
 if(!model)parts.push('укажите модель');
 return parts.join(' · ');
}
function cityOverview(map,count,ticks,hybrid){
 const strategic=window.v18lab?.active();
 const design=window.designLab?.details();
 const base=profileInfo(cityBase());
 const custom=design?.name||design?.changed||$('city-profile').value==='custom';
 const compared=design?.profiles;
 const profile=compared?.length?compared.map(profileLabel).join(' / '):
  custom?(design.name||profileLabel('custom'))+' · '+base.name:base.name;
 const historical=compared?.length?compared.some(k=>profileInfo(k)?.status==='historical'):base.status==='historical';
 const current=!custom&&!compared?.length&&base.labCurrent;
 const note=profileNote(historical?'historical':current?'current':'');
 const seed=$('city-seed').value,n=Number($('city-seed-count').value);
 const selected=strategic?window.v18lab.selected():[...$('city-roster').querySelectorAll('input:checked')].map(i=>i.value);
 const passive=$('city-human').value==='algorithmic'?0:1;
 const counts=design?.counts?.length?design.counts:[count];
 const totals=fn=>counts.map(n=>fn(Number(n))).join(' / ');
 const llm=n=>hybrid||strategic?selected.filter(a=>Number(a)<=n+1).length:0;
 const control=strategic?'Локальная модель · '+$('v18-timing').selectedOptions[0].textContent+' · № '+selected.join(', '):hybrid?'Гибридные · NPC '+(selected.join(', ')||'не выбраны'):'Алгоритмические';
 const actors=design?.templates?.join(', ')||$('city-difficulty').value;
 const facts=[
  ['Карта',map.label+' · '+map.width+' × '+map.height],
  ['Экономика',profile,note],
  ['Режим исследования',modeLabel({researchMode:cityMode()})],
  ['Горизонт',ticks?ticks.toLocaleString('ru-RU')+' тиков':'—'],
  ['Всего участников',totals(n=>n+1)+' ('+counts.join(' / ')+' NPC и №1)'],
  ['Активных предпринимателей',totals(n=>n+1-passive)],
  ['Алгоритмических',totals(n=>n+1-passive-llm(n))],
  ['С LLM',totals(llm)],['Пассивных',passive],
  ['Шаблоны NPC',actors],
  ['Контроллеры',control],
  ...(hybrid?[['Подключение',cityConnection()]]:[]),
  ['Seed',n>1?seed+'–'+(Number(seed)+n-1):seed||'—']
 ];
 $('city-summary').innerHTML='<strong>'+esc($('city-title').value||'Экономика города')+'</strong><dl class="review-facts">'+
  facts.map(([key,value,tag])=>'<dt>'+key+'</dt><dd>'+esc(value)+(tag?'<small class="'+(current?'current':'previous')+'">'+tag+'</small>':'')+'</dd>').join('')+'</dl>';
}
const citySwitches=['migration','extraShelf','flexibleRotation','startingCart'];
function refreshCity(){
 if(!catalog?.city)return;
 const map=catalog.city.maps.find(m=>m.path===$('city-map').value);
 const ticks=Number($('city-ticks').value)||0,recording=$('city-recording').value;
 $('city-npcs').max=map.maxNpcs;
 $('city-trial').hidden=!['real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'].includes(cityBase())||profileInfo($('city-profile').value)?.status==='custom';
 $('city-npcs').min=$('city-trial').hidden?3:2;
 if(Number($('city-npcs').value)>map.maxNpcs){
  $('city-npcs').value=map.maxNpcs;notice('На этой карте доступно до '+map.maxNpcs+' NPC. Число участников скорректировано.');
 }
 const count=Math.max(+$('city-npcs').min,Math.min(map.maxNpcs,Number($('city-npcs').value)||3));
 const candidate=$('city-candidate'), selected=candidate.value;
 candidate.innerHTML=ballotOptions(count,selected);
 candidate.disabled=!$('city-auto').checked;
 const previous=$('city-profile').querySelector('[value="historical"]');
 extraProfiles(map);
 previous.disabled=!map.historical;
 previous.title=archiveReason(profileInfo('historical'),map)||profileInfo('historical').description;
 if(previous.disabled&&previous.selected){
  $('city-profile').value=map.economy;
  notice('Для этой карты недоступна архивная экономика. Выбрана '+profileLabel(map.economy)+'.');
  window.designLab?.open();
 }
 const historical=$('city-profile').value==='historical';
 const world=historical?map.historical:map;
 const invalidStart=refreshIndustries();
 $('city-industry').disabled=refreshOpening()||historical;
 $('city-geography').textContent=world.width+' × '+world.height+' · до '+(world.maxNpcs+1)+' участников (№1 и '+world.maxNpcs+' NPC). '+map.note;
 drawCityMap(world);
 const profile=profileInfo($('city-profile').value);
 $('lab-selected').textContent='Выбрано · '+profile.name;
 $('city-motion').hidden=historical||!cityBase().startsWith('real-economy-');
 $('city-motion-summary').textContent='×'+($('city-speed').value||'1.00');
 $('city-consumption-rules').textContent=['real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'].includes(cityBase())
  ?'База P4. На миграцию влияют работа, снабжение, доходы и состояние города. Для сравнения отключите миграцию в основных настройках.'
  :cityBase()==='real-economy-v1-17'
  ?'Уровень здания ускоряет партии. Для роста нужны оплаченные продажи. V12 оценивает окупаемость нового ассортимента и снабжение. V13 дополнительно сравнивает участки, нагрузку владельца, добычу и доставку.'
  :cityBase()==='real-economy-v1-16'
  ?'Снабженцы и машины получают плату за работу. Для расширения бизнеса выберите V11. Режимы E–H изменяют рыночные условия.'
  :cityBase()==='real-economy-v1-15-supply'
  ?'Самовывоз покупателем и опт с оплатой при получении. Обслуживание за 500 рабочих тиков. Упаковка добровольная, объём в таре 60%.'
  :cityBase()==='real-economy-v1-15-trade'
  ?'Профиль 1.15 с учреждениями и экспортом. Базовые сроки местной поставки для учреждений и крупных покупок составляют 400 и 200 тиков. Комплект входит в общий внешний лимит.'
  :cityBase()==='real-economy-v1-15'
  ?'Базовый профиль 1.15. По 20 жителей на участника, 35% внешних мест, 6% муниципальных. К базовым ставкам жителей прибавлено 5%. Регулярные покупки до 65% чистого дохода. Крупные покупки отдельно из сбережений.'
  :cityBase()==='real-economy-v1-14'
  ?'Базовый профиль 1.14. Продажи предпринимателям облагаются по ставке 1%, другие продажи и заработок — по 5%. Жители ждут местной поставки до срока заявки.'
  :cityBase()==='real-economy-v1-13'
  ?'Базовый профиль 1.13. Налоги на заработок и выручку по 5%. Из чистого дохода 65% доступны для покупок, 35% идут в накопления. При отсутствии лекарств их 8% доступны для питания. Дефицит можно оплатить в столице.'
  :cityBase()==='real-economy-v1-12'
  ?'Базовый профиль 1.12. Налог на заработок и на выручку по 5%. Из чистого дохода 65% идут на покупки и резерв, 35% в накопления. Порции хлеба, молочных и выпечки распределены в пропорции 45 / 35 / 20.'
  :profile.basicSupport?'Базовый профиль. Налог с продаж 3%. На покупки отводится 20% заработка.':'';
 $('city-profile-description').textContent=profile.description+(profile.status==='custom'?' Основа — '+profileLabel(cityBase())+'. Измените параметры ниже или загрузите свою копию.':'');
 $('city-profile').title=profile.name+' · '+profile.id;
 $('city-note').textContent=candidate.disabled&&$('city-human').value==='ballot-only'?'При первом ожидающем голосовании прогон остановится с указанием причины.':'Подписанная политическая договорённость имеет приоритет над автоматическим голосом.';
 const hybrid=$('city-management').value==='hybrid';
 const advisory=$('city-model-timing').value==='advisory';
 $('city-model-settings').hidden=!hybrid;
 listCityModels();
 $('city-fallback').disabled=advisory;
 const selectedActors=new Set($('city-hybrid-actors').value.split(',').filter(Boolean).map(Number));
 if($('city-roster').children.length!==count)syncCityRoster(count,selectedActors);
 const selectedGenerations=generationRoster(count);
 window.v18lab?.refresh(selectedGenerations);
 const proposed=$('generation-pair').checked?pairValues():Object.values(selectedGenerations);
 $('start-city').disabled=$('queue-city').disabled=!!invalidStart||catalog.hostStale||citySubmitting||!Number.isSafeInteger(ticks)||ticks<1||ticks>catalog.limits.ordinaryTicks||
  hybrid&&(!$('city-roster').querySelector('input:checked')||!$('city-model').value.trim());
 const measurement=$('city-measurement').value;
 const interval=Number($('city-inspection-interval').value);
 const recordingLabel=$('city-recording').selectedOptions[0].textContent.split(' — ')[0];
 cityOverview(world,count,ticks,hybrid);
 $('participant-total').textContent=(count+1)+' · №1 и '+count+' NPC';
 $('city-budget').hidden=!$('limit-enabled').checked;
 try{
  const limit=activeLimit();
  $('city-budget-label').textContent=limit==null?'Выключено':durationText(limit);
 }catch{
  $('city-budget-label').textContent='Проверьте время';
  $('start-city').disabled=$('queue-city').disabled=true;
 }
 $('city-details').innerHTML=[
  ['Лимит Runner',$('city-budget-label').textContent],
  ['Точка измерения',measurement===''?'Финал':'Тик '+measurement],
  ['Запись',recordingLabel],['Точки 3D',interval>0?'Каждые '+interval+' тиков и финал':'Финал'],
  ['Участник №1',humanPolicy({human:$('city-human').value})],['После победы',$('city-continue').checked?'Продолжить в песочнице':'Завершить'],
  ...(hybrid?[['Режим модели',$('city-model-timing').selectedOptions[0].textContent],
   ['При сбое',advisory?'Продолжить с отметкой':$('city-fallback').selectedOptions[0].textContent]]:[]),
  ['Голосование',candidate.disabled?'Без автовыбора':candidate.selectedOptions[0]?.textContent??'—']
 ].map(([label,value])=>'<dt>'+esc(label)+'</dt><dd>'+esc(value)+'</dd>').join('');
 $('city-risk').textContent=recording==='detailed'?'Кадр на каждый тик увеличивает объём записи.':
  hybrid?'Время зависит от локальной модели и доступности сервера.':'';
 if(proposed.some(strategyGeneration)&&!['real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'].includes(cityBase())){
  $('city-risk').textContent='Для V18–V20 выберите экономику 1.21, 1.22 или 1.23.';
  $('start-city').disabled=$('queue-city').disabled=true;
 }else if(proposed.includes('V17')&&cityBase()!=='real-economy-v1-20'){
  $('city-risk').textContent='Для V17 выберите экономику 1.20.';
  $('start-city').disabled=$('queue-city').disabled=true;
 }else if(proposed.includes('V16')&&cityBase()!=='real-economy-v1-19'){
  $('city-risk').textContent='Для V16 выберите экономику 1.19.';
  $('start-city').disabled=$('queue-city').disabled=true;
 }else if(proposed.some(g=>['V15','V15.1'].includes(g))&&!['real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'].includes(cityBase())){
  $('city-risk').textContent='Для V15 и V15.1 выберите экономику 1.18–1.23.';
  $('start-city').disabled=$('queue-city').disabled=true;
 }else if(proposed.some(g=>['V11','V12','V13','V14'].includes(g))&&cityBase().startsWith('real-economy-')&&!['real-economy-v1-16','real-economy-v1-17','real-economy-v1-18','real-economy-v1-19','real-economy-v1-20','real-economy-v1-21','real-economy-v1-22','real-economy-v1-23'].includes(cityBase())){
  $('city-risk').textContent='Для V11–V14 выберите экономику 1.16–1.23.';
  $('start-city').disabled=$('queue-city').disabled=true;
 }else if(!$('commerce-settings').hidden&&!['10','11','12','13','14','15','15-trade','15-supply','16','17','18','19','20','21','22'].some(n=>cityBase()==='real-economy-v1-'+n)){
  $('city-risk').textContent='Для V6–V14 выберите совместимую экономику 1.10–1.23 или смените поколение участников на V1–V5.';
  $('start-city').disabled=$('queue-city').disabled=true;
 }
 if($('city-continue').checked&&measurement!=='')$('city-risk').textContent+=' При ранней победе измерение может попасть в песочницу.';
 if(window.v18lab?.active()){
  try{window.v18lab.configure({generations:selectedGenerations});}
  catch(e){$('city-risk').textContent=e.message;$('start-city').disabled=$('queue-city').disabled=true;}
 }
 const strict=hybrid&&!advisory&&$('city-fallback').value==='stop';
 const recovery=$('city-recovery-interval');
 recovery.disabled=recording==='detailed'||strict;
 $('city-timeout').textContent='Без ограничения мир идёт до цели в тиках. Явный предел от 1 с до 4 ч включает запуск, ожидание модели, сохранение и экспорт. Ручная пауза исключается. '+({
  detailed:'Кадр мира на каждый тик может занять гигабайты.',
  normal:'Экономические срезы каждые 30 тиков, журнал Core и наблюдения участников. Без покадровой записи.',
  brief:'Итоги, решения и журнал Core. Нет регулярных экономических срезов и покадровой записи.'
 })[recording];
 if(recording!=='detailed'&&ticks>=3000)$('city-timeout').textContent+=' Индекс решений сохраняет исходные наблюдения. При переносе восстановления нужен каталог .parts.';
 if(recovery.disabled)$('city-timeout').textContent+=' Возобновление этого режима через Runner недоступно.';
 else if(ticks>=3000&&!recovery.value)$('city-timeout').textContent+=' Точка восстановления каждые 1000 тиков.';
 $('city-game-time').textContent='1 тик = 1 игровая секунда. '+(ticks?'В мире пройдёт '+durationText(ticks)+'. ':'')+'Реальное время зависит от скорости моделирования.';
 window.designLab?.summary();
 updatePlanSummary();
 window.quickLab?.preview();
 previewResources();
 if($('city-json').open)renderCityJson();
 document.querySelectorAll('#city-chips button').forEach(b=>{
  const selected=Number(b.dataset.ticks)===ticks;
  b.classList.toggle('active',selected);b.setAttribute('aria-pressed',String(selected));
 });
}
async function init(){catalog=await api('/api/catalog');
 displayVersion(catalog.verification);
 $('preset').innerHTML=catalog.presets.map(p=>'<option value="'+p.id+'">'+esc(p.label)+'</option>').join('');$('map').innerHTML=catalog.maps.map(m=>'<option value="'+esc(m.path)+'">'+esc(m.label)+'</option>').join('');$('factor').innerHTML=Object.keys(catalog.factors).map(k=>'<option value="'+k+'">'+esc(catalog.factorLabels[k]??k)+'</option>').join('');
 if(catalog.city?.profiles?.some(p=>p.labCurrent&&p.key===catalog.city.plan?.economy))initCity();
 $('preset-description').textContent=catalog.presets[0].description;
 await loadProfiles();await setPlan({...catalog.presets[0].plan,researchMode:'fast'});await refresh();
}
function initCity(){
 initPolicies();initIndustries();
 $('city-map').innerHTML=catalog.city.maps.map(m=>'<option value="'+esc(m.path)+'">'+esc(m.label)+'</option>').join('');
 $('city-profile').innerHTML=profileOptions();
 $('city-chips').innerHTML=catalog.city.ticks.map(n=>'<button type="button" data-ticks="'+n+'">'+n.toLocaleString('ru-RU')+'</button>').join('');
 for(const plan of catalog.city.comparisons)$('city-comparison').add(new Option(plan.title, plan.id));
 $('city-comparison').onchange=pickPlan;
 bind('apply-plan',applyChoice);
 setCityForm(catalog.city.plan);
}
function showAdvanced(visible){
 const box=$('advanced-setup');box.hidden=!visible;
 $('show-advanced').textContent=visible?'Скрыть расширенные настройки':'Расширенные настройки, серии и JSON';
 $('show-advanced').setAttribute('aria-expanded',String(visible));
 if(visible)syncPlan();
}
$('show-advanced').addEventListener('click',()=>showAdvanced($('advanced-setup').hidden));
function openCityForm(){
 $('city-form').hidden=false;
 $('group-general').open=true;
 $('city-heading').focus({preventScroll:true});
 window.designLab.open();
 refreshCity();
}
function newCity(){
 if(!catalog?.city||catalog.hostStale)return;
 delete $('extra-profiles').dataset.map;
 $('city-duration-unit').value='1';
 setCityForm(catalog.city.plan);
 openCityForm();
}
document.querySelector('[data-city-form]').addEventListener('click',newCity);
document.querySelector('[data-science-form]').addEventListener('click',async()=>{
 try{await showPage('science');window.newScienceStudy();}catch(e){alertError(e);}
});
$('city-chips').addEventListener('click',e=>{
 const ticks=e.target.dataset.ticks;if(!ticks)return;
 $('city-ticks').value=ticks;$('city-ticks').dispatchEvent(new Event('input',{bubbles:true}));
});
function cityUnitScale(){return $('city-duration-unit').value==='seconds'?1:Number($('city-duration-unit').value);}
function displayCityHorizon(){
 const scale=cityUnitScale(),exact=$('city-duration-unit').value==='1';
 $('city-tick-field').hidden=!exact;$('city-unit-field').hidden=exact;
 $('city-duration').min=1/scale;
 $('city-duration').max=catalog.limits.ordinaryTicks/scale;
 const ticks=Number($('city-ticks').value);
 // На границах диапазона округление десятичной дроби может нарушить min или max поля.
 const value=ticks===1||ticks===catalog.limits.ordinaryTicks?ticks/scale:Number((ticks/scale).toPrecision(12));
 $('city-duration').value=$('city-ticks').value===''?'':String(value);
}
function syncCityRoster(count,selectedActors){
 const actors=Array.from({length:count},(_,index)=>index+2);
 const enabled=actors.filter(actor=>selectedActors.has(actor));
 $('city-hybrid-actors').value=enabled.length&&enabled.length!==actors.length?enabled.join(','):'';
 $('city-roster').innerHTML=actors.map(actor=>'<label class="inline"><input type="checkbox" value="'+actor+'" '+(!enabled.length||enabled.includes(actor)?'checked':'')+'>NPC '+actor+'</label>').join('');
}
$('city-roster').addEventListener('change',()=>{
 const actors=[...$('city-roster').querySelectorAll('input')],enabled=actors.filter(field=>field.checked);
 $('city-hybrid-actors').value=enabled.length===actors.length?'':enabled.map(field=>field.value).join(',');
 refreshCity();
});
$('city-model-profile').addEventListener('change',()=>{
 const profile=profiles.find(p=>p.id===$('city-model-profile').value)?.value;if(!profile)return;
 cityModelCopy=null;
 $('city-provider').value='ollama';$('city-endpoint').value=profile.ollama.endpoint;
 $('city-model').value=profile.ollama.model;$('city-model-timeout').value=profile.runtime.timeoutMilliseconds/1000;
 $('city-management').value='hybrid';refreshCity();modelListStatus();
});
for(const id of ['city-provider','city-endpoint','city-model','city-model-timeout'])$(id).addEventListener('input',()=>{
 $('city-model-profile').value='';cityModelCopy=null;
 if(id==='city-provider'&&$('city-provider').value)$('city-management').value='hybrid';
});
$('city-management').addEventListener('change',()=>{
 if($('city-management').value==='hybrid'&&!$('city-provider').value)$('city-provider').value='ollama';
 refreshCity();
});
$('city-form').addEventListener('input',e=>{
 clearOpening();
 const id=e.target.id;
 if(id==='city-duration'){
  const value=$('city-duration').value;
  $('city-ticks').value=value===''?'':String(Math.round(Number(value)*cityUnitScale()));
 }
 if(id==='city-ticks'||id==='city-duration-unit')displayCityHorizon();
 if(e.target.closest('#city-roster'))return;
 refreshCity();
});
$('world-inspection').addEventListener('click',()=>$('inspect-world-3d').click());
function cityModelEndpoint(provider){
 return $('city-endpoint').value.trim()||(provider==='openai'?'http://127.0.0.1:8080/':'http://127.0.0.1:11434/');
}
let listGeneration=0,modelAddress='',modelTimer,knownModels=null;
function modelListStatus(){
 if(!knownModels)return;
 const id=$('city-model').value.trim(),n=knownModels.length;
 $('city-model-status').textContent=!n?'Список пуст. Можно ввести ID вручную.':
  !id?'На сервере моделей '+n+'. Выберите ID или введите свой.':
  knownModels.includes(id)?'ID есть на сервере. Всего моделей '+n+'.':'Такого ID нет в списке. Ручной ввод сохранён.';
}
function listCityModels(force=false){
 const provider=$('city-provider').value,endpoint=cityModelEndpoint(provider);
 const key=provider&&$('city-management').value==='hybrid'?JSON.stringify([provider,endpoint]):'';
 if(!force&&key===modelAddress)return;
 modelAddress=key;
 const request=++listGeneration,status=$('city-model-status');
 clearTimeout(modelTimer);
 knownModels=null;$('city-ids').replaceChildren();status.textContent='';
 if(!key)return;
 status.textContent='Получаю список моделей…';
 modelTimer=setTimeout(async()=>{
  try{
   const result=await api('/api/models',{provider,endpoint});
   if(request!==listGeneration)return;
   knownModels=[...new Set((result.models??[]).map(model=>model.name).filter(id=>typeof id==='string'&&id))];
   $('city-ids').replaceChildren(...knownModels.map(id=>new Option(id,id)));
   modelListStatus();
  }catch(error){
   if(request===listGeneration)status.textContent='Сервер недоступен или список не прочитан. ID сохранён. '+error.message;
  }
 },force?0:350);
}
bind('city-check-model',()=>listCityModels(true));
$('city-model').addEventListener('input',modelListStatus);
function buildCityPlan(){
 const ticks=integer($('city-ticks').value,1,catalog.limits.ordinaryTicks,'Тики');
 const choice=catalog.city.maps.find(m=>m.path===$('city-map').value);
 const npcs=integer($('city-npcs').value,+$('city-npcs').min,choice.maxNpcs,'NPC');
 const seedCount=integer($('city-seed-count').value,1,500,'Число seed');
 const seed=integer($('city-seed').value,0,Number.MAX_SAFE_INTEGER-seedCount+1,'Seed');
 const repetitions=integer($('city-repeats').value,1,20,'Повторы');
 const recording=$('city-recording').value,title=($('city-title').value||'Экономика города').trim();
 if(!title||title.length>80)throw Error('Название исследования: от 1 до 80 символов');
 const historical=$('city-profile').value==='historical', profile=historical?choice.historical:choice;
 const candidate=$('city-candidate').value;
 const plan={version:1,id:'city-economy',researchMode:cityMode(),title,scenario:profile.path,economy:historical?profile.economy:cityBase(),ordinaryNpcCount:npcs,ticks,
  seeds:Array.from({length:seedCount},(_,i)=>seed+i),repetitions,mode:'algorithmic',factors:[],recording,
  ordinaryDifficulty:$('city-difficulty').value,
  electionPolicy:{human:$('city-human').value,ballot:$('city-auto').checked?(candidate==='self'?'self':Number(candidate)):'off',continueAfterVictory:$('city-continue').checked}};
 if($('city-diary').value!=='strategic'||$('city-diary').dataset.explicit==='true')plan.decisionJournal=$('city-diary').value;
 plan.timeoutSeconds=activeLimit();
 if($('city-profile').value==='custom')plan.economyName=profileLabel('custom');
 if(!historical)plan.startingIndustry=$('city-industry').value;
 if(!historical&&hasOpening())plan.opening=openingSettings();
 if(!$('city-motion').hidden&&$('city-speed').value)plan.movementSpeedMultiplier=Number($('city-speed').value);
 const interval=$('city-inspection-interval').value;
 if(interval!=='')plan.inspectionInterval=integer(interval,1,ticks,'Интервал точек 3D');
 const recovery=$('city-recovery-interval');
 if(!recovery.disabled&&recovery.value)plan.checkpointInterval=integer(recovery.value,1,ticks,'Интервал восстановления');
 const tick=$('city-measurement').value;
 if(tick!=='')plan.measurementTick=integer(tick,0,ticks,'Точка измерения');
 if($('city-trace').checked){
  const first=integer($('city-trace-from').value||0,0,ticks,'Начало журнала решений');
  plan.candidateTrace={from:first,to:integer($('city-trace-to').value||ticks,first,ticks,'Конец журнала решений')};
  if($('city-trace-actor').value)plan.candidateTrace.actor=integer($('city-trace-actor').value,1,npcs+1,'Участник журнала решений');
 }
 const provider=$('city-provider').value;
 if($('city-management').value==='hybrid'){
  if(!provider)throw Error('Выберите провайдер локальной модели');
  if(!$('city-roster').querySelector('input:checked'))throw Error('Выберите хотя бы одного гибридного NPC');
  const model=$('city-model').value.trim();
  if(!model)throw Error('Укажите имя локальной модели');
  const endpoint=cityModelEndpoint(provider);
  const roster=$('city-hybrid-actors').value.trim();
  const timeout=integer($('city-model-timeout').value,1,120,'Таймаут модели')*1000;
  plan.mode='hybrid';plan.modelProvider=provider;
  if($('city-model-timing').value==='advisory')plan.modelTiming='advisory';
  else plan.modelStudy=$('city-fallback').value;
  const saved=profiles.find(p=>p.id===$('city-model-profile').value)?.value;
  plan.modelData=saved||cityModelCopy?clone(saved??cityModelCopy):{[provider==='openai'?'openAi':'ollama']:{endpoint,model},runtime:{queueCapacity:3,timeoutMilliseconds:timeout}};
  delete plan.modelData.timingPolicy;
  plan.modelData.runtime={...plan.modelData.runtime,timeoutMilliseconds:timeout};
  delete plan.modelData.hybridActors;
  if(roster)plan.modelData.hybridActors=roster.split(',').map(s=>integer(s.trim(),2,npcs+1,'ID NPC'));
 }
 const prepared=window.designLab?.apply(plan)??plan;
 const versions=generationRoster(npcs);
 if($('generation-pair').checked)prepared.factors.push({path:'npc.generation',values:pairValues()});
 else if(Object.values(versions).some(v=>v!=='V1')||Object.keys(generations).length)prepared.generations=versions;
 if(!$('city-trial').hidden){
  prepared.cityTrial=Object.fromEntries(citySwitches.map(k=>[k,$('city-'+k).checked]));
  if(!$('city-strategy-setting').hidden)prepared.cityStrategy=$('city-strategy').value;
 }
 const styles=Object.fromEntries(Object.entries(marketStyles).filter(([id])=>['V5','V6','V7','V8','V9','V9E','V10','V11','V12','V13','V14','V15','V15.1','V16','V17','V18','V19','V20'].includes(prepared.generations?.[id])));
 if(Object.keys(styles).length)prepared.marketStyles=styles;
 if(!$('commerce-settings').hidden)prepared.commerce={direct:$('commerce-direct').checked,preorders:$('commerce-preorders').checked};
 if(!$('specialize-setting').hidden&&$('commerce-specialize').checked)prepared.commerce.specialize=true;
 if(!$('announced-retail-setting').hidden&&$('commerce-announced-retail').checked)prepared.commerce.announcedRetail=true;
 if(!$('surplus-setting').hidden&&$('commerce-surplus').checked)prepared.commerce.limitSurplus=true;
 if(!$('forecast-settings').hidden)prepared.commerce.forecast={
  horizonPeriods:integer($('forecast-horizon').value,1,8,'Горизонт прогноза'),
  confidencePercent:integer($('forecast-confidence').value,1,95,'Порог доверия'),
  capAtBase:$('forecast-cap').checked};
 return window.v18lab?.configure(prepared)??prepared;
}
function renderCityJson(){
 try{$('city-plan').textContent=JSON.stringify(buildCityPlan(),null,2);}
 catch(error){$('city-plan').textContent=String(error.message??error);}
}
$('city-json').addEventListener('toggle',()=>{if($('city-json').open)renderCityJson();});
async function submitCity(start){
 const plan=buildCityPlan();
 const size=window.designLab.runs();
 if((size>50||size*plan.ticks>1000000)&&!confirm('Запустить большую серию из '+size+' прогонов?'))return;
 if(plan.recording==='detailed'&&plan.ticks>=1000&&!confirm('Подробная запись сохраняет кадр на каждый тик. Продолжить?'))return;
 citySubmitting=true;refreshCity();
 try{
  const result=await api('/api/queue',plan);
  if(start)await api('/api/start',{});
  await refresh();
  if(start){selectedId=result.id;runsPage=0;setDetailTab('runs');await showPage('detail');}
  else await showPage('queue');
 }catch(e){$('design-error').dataset.runner=e.message;throw e;}finally{citySubmitting=false;refreshCity();}
}
$('city-import').addEventListener('change',async e=>{
 const file=e.target.files[0];
 if(!file)return;
 const status=$('city-import-status');
 status.textContent='Чтение плана…';
 const error='Расширенный план можно открыть в разделе «Расширенные настройки, серии и JSON».';
 let previous;
 try{
  if(file.size>1024*1024)throw Error('Размер плана превышает 1 МБ.');
  const plan=parsePlan(await file.text());
  if(plan?.version!==1||!plan.ordinaryNpcCount||((plan.mode!=='algorithmic'||plan.modelData)&&!plan.modelData?.strategy))throw Error(error);
  if(plan.movementSpeedMultiplier!=null&&![.9,.95,1,1.05,1.1,1.15,1.2].includes(plan.movementSpeedMultiplier))
   throw Error('Недопустимый коэффициент движения.');
  // Снимок для возврата нельзя строить по каталогу предыдущего профиля.
  await window.designLab.ready;
  previous=buildCityPlan();
  if(!setCityForm(plan))throw Error(error);
  await window.designLab.open();
  const actual=buildCityPlan();
  const same=(a,b)=>a===b||!!a&&!!b&&typeof a==='object'&&typeof b==='object'&&
   Object.keys(a).length===Object.keys(b).length&&Object.keys(a).every(k=>Object.hasOwn(b,k)&&same(a[k],b[k]));
  if(!same({...plan,researchMode:readMode(plan),id:actual.id},actual))throw Error(error);
  status.textContent='Загружен '+file.name+'. Проверьте параметры перед запуском.';
 }catch(err){
  if(previous&&setCityForm(previous))await window.designLab.open();
  status.textContent=err.message;
 }finally{e.target.value='';}
});
bind('start-city',()=>submitCity(true));
bind('queue-city',()=>submitCity(false));
let appliedPlan=null,previewTimer,previewGeneration=0;
function activeLimit(){
 if(!$('limit-enabled').checked)return null;
 const h=integer($('limit-hours').value,0,4,'Часы');
 const m=integer($('limit-minutes').value,0,59,'Минуты');
 const s=integer($('city-limit').value,0,59,'Секунды');
 return integer(3600*h+60*m+s,1,catalog.limits.timeoutSeconds,'Ограничение времени, с');
}
function pickPlan(){
 const select=$('city-comparison');
 const plan=catalog.city.comparisons.find(p=>p.id===select.value)??catalog.city.plan;
 $('apply-plan').hidden=!select.value&&!appliedPlan;
 $('apply-plan').textContent=select.value?'Применить план':'Вернуть обычные настройки';
 showCityGuide(plan.id);
}
async function applyChoice(){
 const plan=catalog.city.comparisons.find(p=>p.id===$('city-comparison').value)??catalog.city.plan;
 if(!setCityForm(plan))return;
 if(plan.factors.length)$('group-factors').open=true;
 await window.designLab.open();
 if(plan!==catalog.city.plan)appliedPlan={title:plan.title,baseline:JSON.stringify(buildCityPlan())};
 updatePlanSummary();
}
function updatePlanSummary(){
 const label=$('applied-plan');
 label.hidden=!appliedPlan;
 if(!appliedPlan)return;
 let changed=true;
 try{changed=JSON.stringify(buildCityPlan())!==appliedPlan.baseline;}catch{}
 label.textContent=appliedPlan.title+(changed?' · изменено вручную':' · по плану');
}
function showCityGuide(id,applied=false){
 const plan=catalog.city.comparisons.find(p=>p.id===id);
 const panel=$('city-guide');
 panel.hidden=!plan;
 panel.replaceChildren();
 if(!plan)return;
 const guide=catalog.city.guides?.[id]??catalog.city.background?.[id]??{};
 const axes=plan.factors??[],one=plan.design?.oneAtATime;
 const variants=axes.reduce((n,a)=>one?n+a.values.length-1:n*a.values.length,1);
 const worlds=variants*plan.seeds.length*plan.repetitions;
 const map=catalog.city.maps.find(m=>m.path===plan.scenario)?.label??plan.scenario;
 const rosters=axes.find(a=>a.path==='ordinary.npcCount')?.values??[plan.ordinaryNpcCount];
 const actors=rosters.map(n=>n+1).join(' / ');
 const rows=[
  ['План',guide.description??plan.title],['Режим исследования',modeLabel(plan)],['Гипотеза',guide.hypothesis],
  ['Почему так',guide.reason??(axes.length?(one?'Каждый вариант отличается от контроля одним фактором.':'Все сочетания проверяются на одних и тех же seed.'):'Одинаковые начальные условия позволяют повторить исходный опыт.')],
  ['Параметры',map+' · '+profileLabel(plan.economy)+' · '+plan.ticks.toLocaleString('ru-RU')+' тиков · участников '+actors+' · №1 '+humanPolicy(plan.electionPolicy)+' · миров '+worlds],
  ['Показатели',guide.metrics],['Как читать результат',guide.interpretation]
 ];
 let now={};
 try{now=buildCityPlan();}catch{}
 const fields={title:'название',cityTrial:'правила города',cityStrategy:'решения V14',researchMode:'режим исследования',scenario:'карта',economy:'экономика',ticks:'длительность',seeds:'seed',repetitions:'повторы',ordinaryNpcCount:'число NPC',electionPolicy:'управление №1 и выборы',ordinaryDifficulty:'сложность',startingIndustry:'отрасль',design:'настройки участников и экономики',factors:'факторы',recording:'запись',timeoutSeconds:'лимит времени',mode:'контроллеры',checkpointInterval:'восстановление',inspectionInterval:'точки 3D',measurementTick:'замер',decisionJournal:'дневник решений',candidateTrace:'трассировка вариантов',modelData:'подключение',economyName:'свой профиль'};
 if(!applied)rows.push(['При применении изменятся',Object.keys(fields).filter(k=>JSON.stringify(now[k])!==JSON.stringify(plan[k])).map(k=>fields[k]).join(', ')||'параметры совпадают']);
 for(const [label,value] of rows){
  if(!value)continue;
  const row=document.createElement('p'),heading=document.createElement('strong');
  heading.textContent=label+' · ';row.append(heading,value);panel.append(row);
 }
 if(axes.length){
  const block=document.createElement('details');
  block.innerHTML='<summary>Значения факторов · '+axes.length+'</summary>';
  for(const a of axes){
   const item=document.createElement('p');
   item.textContent=({'ordinary.npcCount':'Число NPC',profile:'Экономика','map.mainRoadSurface':'Покрытие дороги'})[a.path]??a.path;
   item.textContent+=' · '+a.values.map(v=>a.path==='profile'?profileLabel(v):String(v)).join(' / ');block.append(item);
  }
  panel.append(block);
 }
}
function computerInfo(h){
 const display=v=>v==null?'нет данных':Number(v).toLocaleString('ru-RU');
 const gpu=h.gpus.map(gpuFacts).join('<br>');
 return '<strong>'+esc(h.name??'Нет данных о модели CPU')+'</strong><p>Физические ядра '+display(h.physical)+' · логические CPU '+display(h.logical)+' · доступно '+display(h.availableCpu)+
 (h.quota!=null?' · квота '+display(h.quota):'')+(h.affinity!=null?' · разрешено ОС '+display(h.affinity):'')+'</p>'+
 '<p>RAM свободно '+display(h.availableMiB)+' из '+display(h.totalMiB)+' МиБ'+(h.limitMiB?' · предел среды '+display(h.limitMiB)+' МиБ':'')+'</p>'+
 (gpu||'GPU · нет данных от драйвера NVIDIA');
}
function previewResources(){
 const run=++previewGeneration;
 clearTimeout(previewTimer);
 if(!$('machine-plan').open||$('city-form').hidden)return;
 previewTimer=setTimeout(async()=>{
  try{
   const plan=buildCityPlan(),r=state.resources;
   delete plan.modelData;
   const count=window.designLab.runs();
   const v=await api('/api/resource-plan',{plan,count});
   if(run!==previewGeneration)return;
   const modes={auto:'Сбалансированный',max:'Максимальный',manual:'Ручной',background:'Фоновый'};
   const countText=v.worlds+' из '+count;
   $('machine-estimate').innerHTML='<h3>Доступно</h3>'+computerInfo(r.hardware)+
    '<h3>План · '+modes[r.policy.mode]+'</h3>Одновременно миров до '+countText+' · работников на мир до '+v.workers+
    '<p>Бюджет CPU '+v.cpu+' · резерв моделей '+v.modelCpu+' · память '+v.memoryMiB+' МиБ. Оценка одного мира '+v.estimateMiB+' МиБ.</p>'+
    (v.legacyMiB!==v.estimateMiB?'<p>Индексированная история. Расчёт с запасом по замеру 70 000 тиков. Прежняя оценка '+v.legacyMiB+' МиБ.</p>':'')+
    (v.extrapolated||v.estimateMiB>v.memoryMiB?'<p class="run-warning">Память может закончиться. Длинный горизонт требует экстраполяции. Проверьте пики на коротком опыте.</p>':'')+
    (v.wait?'<p class="run-warning">'+esc(v.wait)+'</p>':'')+
    (plan.mode==='hybrid'?'Назначение GPU проверяется у исполнителя. Внешний сервер выбирает устройство сам.':'Алгоритмы работают на CPU. Видеокарта для этого прогона не нужна.');
  }catch(error){if(run===previewGeneration)$('machine-estimate').textContent='Оценка недоступна · '+error.message;}
 },220);
}
$('machine-plan').ontoggle=previewResources;
function setCityForm(plan){
 const arms=plan.factors?.find(f=>f.path==='npc.generation')?.values;
 const paired=arms?.length===2&&catalog.city.policies.find(p=>p.control===arms[0]&&p.id===arms[1]);
 if(paired)plan={...plan,factors:plan.factors.filter(f=>f.path!=='npc.generation')};
 appliedPlan=null;
 $('city-comparison').value=catalog.city.comparisons.some(p=>p.id===plan.id)?plan.id:'';
 $('apply-plan').hidden=!$('city-comparison').value;
 $('apply-plan').textContent='Вернуть параметры плана';
 showCityGuide(plan.id,true);
 if(!$('city-update').hidden)return false;
 const map=catalog.city.maps.find(m=>m.path===plan.scenario||m.historical?.path===plan.scenario);
 // Непредставимые в короткой форме параметры сохраняются в расширенной редакции JSON.
 if(!map||!plan.ordinaryNpcCount||!plan.seeds?.every((seed,index)=>seed===plan.seeds[0]+index)||(!plan.design&&plan.factors?.length)||
    !plan.electionPolicy||!plan.recording||plan.repetitions>20||plan.seeds.length>500||
    ['modelConfig','economyData','inspectionTicks','profile','recordWorld','science'].some(k=>Object.hasOwn(plan,k)))return false;
 const archive=map.historical?.path===plan.scenario;
 if(archive?plan.economy!==map.historical.economy:!plan.startingIndustry||![...$('city-profile').options].some(o=>o.value===plan.economy))return false;
 delete $('design-error').dataset.runner;
 const policy=plan.electionPolicy??{human:'ballot-only',ballot:'self',continueAfterVictory:true};
 document.querySelector('[name="city-research-mode"][value="'+readMode(plan)+'"]').checked=true;
 $('city-title').value=plan.title??'Экономика города';
 $('city-map').value=map.path;
 $('city-profile').value=archive?'historical':plan.economy;
 const limit=plan.timeoutSeconds??1800;
 $('limit-enabled').checked=plan.timeoutSeconds!=null;
 $('limit-hours').value=Math.floor(limit/3600);
 $('limit-minutes').value=Math.floor(limit%3600/60);
 $('city-limit').value=limit%60;
 $('city-npcs').value=plan.ordinaryNpcCount;
 $('city-ticks').value=plan.ticks;displayCityHorizon();
 $('city-difficulty').value=plan.ordinaryDifficulty??'Medium';
 $('city-seed-count').value=plan.seeds.length;$('city-seed').value=plan.seeds[0];$('city-repeats').value=plan.repetitions;
 $('city-measurement').value=plan.measurementTick??'';$('city-inspection-interval').value=plan.inspectionInterval??'';
 $('city-diary').value=plan.decisionJournal??'strategic';$('city-diary').dataset.explicit=String('decisionJournal' in plan);$('city-trace').checked=Boolean(plan.candidateTrace);$('city-trace-from').value=plan.candidateTrace?.from??'';
 $('city-trace-to').value=plan.candidateTrace?.to??'';$('city-trace-actor').value=plan.candidateTrace?.actor??'';
 clearOpening();
 frozenIndustries=[...(plan.opening?.frozen??[])];
 $('opening-mode').value=plan.opening?.mode??'economic';
 $('opening-cap').value=plan.opening?.maximumPercent??120;
 $('opening-bonus').checked=plan.opening?.bonus??true;
 $('opening-pin').checked=plan.opening?.pinFirst??false;
 manual={};delete $('manual-roster').dataset.signature;
 $('city-speed').value=plan.movementSpeedMultiplier==null?'':Number(plan.movementSpeedMultiplier).toFixed(2);
 $('prepared-supply').checked=!!plan.opening?.preparedSupply;
 for(const key of citySwitches)$('city-'+key).checked=plan.cityTrial?.[key]??true;
 $('city-strategy').value=plan.cityStrategy??'H';
 $('industrial-trial').value=plan.opening?.industrialTrial??'F';
 $('living-trial').value=plan.opening?.livingTrial??'D';
 $('production-trial').value=plan.opening?.productionTrial??'';
 $('support-all').checked=!!plan.opening?.experimentalFullStart;
 $('advanced-price').value=plan.opening?.advancedBuildingPriceMinor?plan.opening.advancedBuildingPriceMinor/100:'';
 selectIndustries(plan.opening?.industries??catalog.city.industries.map(i=>i.industryId));refreshIndustries();
 $('city-industry').value=plan.startingIndustry??'woodworking';$('city-recording').value=plan.recording??'normal';
 $('city-human').value=policy.human;$('city-auto').checked=policy.ballot!=='off';$('city-continue').checked=policy.continueAfterVictory;
 $('city-management').value=plan.mode;$('city-model-profile').value='';$('city-model-status').textContent='';
 cityModelCopy=plan.modelData??null;
 $('city-model-timing').value='controlled';$('city-fallback').value='continue';
 $('city-provider').value='';$('city-endpoint').value='';$('city-model').value='';$('city-model-timeout').value='30';
 if(plan.mode==='hybrid'&&!plan.modelData?.strategy){
  const model=plan.modelData?.openAi??plan.modelData?.ollama;
  $('city-provider').value=plan.modelProvider??'ollama';$('city-endpoint').value=model?.endpoint??'';
  $('city-model').value=model?.model??'';$('city-model-timeout').value=(plan.modelData?.runtime?.timeoutMilliseconds??30000)/1000;
  $('city-fallback').value=plan.modelStudy??'continue';
 $('city-model-timing').value=plan.modelTiming??'controlled';
 }
 $('city-recovery-interval').value=plan.checkpointInterval??'';
 marketStyles={...plan.marketStyles};
 $('commerce-direct').checked=plan.commerce?.direct??true;
 $('commerce-preorders').checked=plan.commerce?.preorders??true;
 $('commerce-specialize').checked=plan.commerce?.specialize??false;
 $('commerce-announced-retail').checked=plan.commerce?.announcedRetail??false;
 $('commerce-surplus').checked=plan.commerce?.limitSurplus??false;
 $('forecast-horizon').value=plan.commerce?.forecast?.horizonPeriods??3;
 $('forecast-confidence').value=plan.commerce?.forecast?.confidencePercent??55;
 $('forecast-cap').checked=plan.commerce?.forecast?.capAtBase??false;
 generations={...plan.generations};
 const loaded=Object.values(generations);
 generationDefault=loaded.length&&new Set(loaded).size===1&&loaded.length===plan.ordinaryNpcCount+(policy.human==='algorithmic'?1:0)?loaded[0]:'V1';
 $('generation-pair').checked=!!paired;
 $('generation-arms').value=paired?.pair??'classic';
 window.designLab?.restore(plan);
 window.v18lab?.restore(plan);
 modelAddress='';
 syncCityRoster(plan.ordinaryNpcCount,new Set(plan.modelData?.hybridActors??[]));
 $('city-candidate').innerHTML=ballotOptions(plan.ordinaryNpcCount,policy.ballot);
 refreshCity();
 return true;
}
window.openStudy=async function(id,job,section='analysis'){
 selectedId=id;runsPage=0;detailTab=section;
 $('job').replaceChildren();$('attempt').replaceChildren();
 await showPage('detail');
 if(job&&[...$('job').options].some(option=>option.value===job)){$('job').value=job;$('attempt').value='';updateAttempts();}
 setDetailTab(section);renderDetail();await loadDetailTab();
};
window.labLabels=labels;window.labEsc=esc;window.labBytes=bytes;window.labPage=()=>page;window.labState=()=>state;window.labCatalog=()=>catalog;
let refreshing=false;const poll=setInterval(async()=>{if(refreshing)return;refreshing=true;try{await refresh();}catch(e){alertError(e);}finally{refreshing=false;}},1000);window.addEventListener('DOMContentLoaded',()=>init().catch(alertError));

const hiringDescriptions={
 discovery:'Пассивное наблюдение, фиксированные пары и самостоятельный выбор опыта на тех же исходных мирах.',
 boundaries:'Одна пара опытов. Сравнение уверенности, уверенных ошибок и запросов данных до и после опыта.',
 change:'Четыре условия: без изменений, смена правила, повышение ставки конкурента, оба события.'
};
function refreshHiringForm(){
 const preset=$('hiring-preset').value;
 $('hiring-pairs').disabled=preset!=='discovery';
 $('hiring-description').textContent=hiringDescriptions[preset];
 document.querySelectorAll('.hiring-model').forEach(label=>label.hidden=$('hiring-source').value!=='ollama');
}
function setHiringForm(plan){
 $('hiring-preset').value=plan.hiring.preset;$('hiring-pairs').value=plan.hiring.pairs;
 copiedHiringSeeds=plan.seeds;
 $('hiring-seed').value=plan.seeds[0];$('hiring-seed-count').value=plan.seeds.length;
 $('hiring-source').value=plan.hiring.ollama?'ollama':'algorithmic';
 if(plan.hiring.ollama){$('hiring-model').value=plan.hiring.ollama.model;$('hiring-endpoint').value=plan.hiring.ollama.endpoint;}
 refreshHiringForm();
}
$('hiring-preset').addEventListener('change',refreshHiringForm);
$('hiring-source').addEventListener('change',refreshHiringForm);
refreshHiringForm();
let copiedHiringSeeds=null;
$('hiring-seed').addEventListener('input',()=>{copiedHiringSeeds=null;});
$('hiring-seed-count').addEventListener('input',()=>{copiedHiringSeeds=null;});
bind('start-hiring',async()=>{
 const count=integer($('hiring-seed-count').value,1,20,'Число seed');
 const seed=integer($('hiring-seed').value,0,Number.MAX_SAFE_INTEGER-count+1,'Seed');
 const preset=$('hiring-preset').value;
 const hiring={preset,pairs:preset==='discovery'?integer($('hiring-pairs').value,1,5,'Пары опытов'):1};
 if($('hiring-source').value==='ollama')hiring.ollama={endpoint:$('hiring-endpoint').value.trim(),model:$('hiring-model').value.trim()};
 $('start-hiring').disabled=true;
 try{
  const result=await api('/api/hiring/start',{version:1,hiring,seeds:copiedHiringSeeds??Array.from({length:count},(_,i)=>seed+i)});
  selectedId=result.id;await refresh();await showPage('detail');
 }finally{$('start-hiring').disabled=false;}
});
let hiringReportKey='';
async function loadHiring(){
 const params=attemptParams(),job=currentJob(),key=JSON.stringify([params,job?.status,job?.attempt]);
 if(hiringReportKey===key)return;
 hiringReportKey=key;$('hiring-download').hidden=true;
 const target=$('hiring-report');
 if(!params.attempt||!job||(['queued','running'].includes(job.status)&&Number(params.attempt)===job.attempt)){
  target.textContent='Сводка появится после завершения эпизодов.';return;
 }
 try{
  const result=await api(query('/api/hiring',params));
  if(hiringReportKey!==key)return;
  const fraction=n=>n==null?'—':(100*n).toLocaleString('ru-RU',{maximumFractionDigits:1})+'%';
  const number=n=>n==null?'—':n.toLocaleString('ru-RU',{maximumFractionDigits:2});
  const names={passive:'Пассивное наблюдение',fixed:'Фиксированные опыты',adaptive:'Самостоятельный выбор',
   boundaries:'Границы знания',unchanged:'Без изменений',rule:'Смена правила',competitor:'Ставка конкурента',both:'Оба события'};
  const change=result.preset==='change';
  target.innerHTML='<h2>Сводка по seed '+esc(result.seed)+'</h2><p>Источник решений · '+esc(
   result.model?result.model+' · запросов '+result.modelRequests:result.decisions==='recorded'?'записанные решения':'алгоритм')+'</p>'+
   table(['Условие','Эпизоды','Точность k','Ошибка сырая, чел.','Ошибка без ничьих, чел.','Ничьи','Невозможные прогнозы','Уверенность до → после','Уверенные ошибки до → после',
    'Запросы данных до → после','Пар опытов',...(change?['Точность диагноза','Ложные тревоги','Восстановление, тики']:[])],result.groups.map(g=>[
    esc(names[g.group]??g.group),g.n,fraction(g.accuracy),number(g.forecastMae),number(g.uniqueForecastMae),number(g.tiedHoldoutCells),number(g.impossibleHoldoutForecasts),fraction(g.initialConfidence)+' → '+fraction(g.finalConfidence),
    fraction(g.initialConfidentErrorRate)+' → '+fraction(g.confidentErrorRate),g.initialDataRequests+' → '+g.finalDataRequests,g.experiments,
    ...(change?[fraction(g.diagnosisAccuracy),g.falseAlarms,number(g.recoveryTicks)]:[])]));
  $('hiring-download').hidden=false;
 }catch(error){
  if(hiringReportKey===key)target.textContent=job.error||String(error.message);
 }
}
bind('hiring-download',()=>download('/files/'+encodeURIComponent(selectedId)+'/'+prefix()+'hiring-journal.jsonl','hiring-journal.jsonl'));

let storageKey='',storageDetails={},exportRequest=0;
function showStorage(details,message=''){
 storageDetails={...storageDetails,...details};
 const d=storageDetails,path=d.directory||'';
 $('storage-path').textContent=path;
 $('copy-path').disabled=!path;
 const source={saved:'Исходные данные сохранены',partial:'Доступна часть исходных данных',
  missing:'Исходных файлов нет',noDirectory:'Каталог попытки отсутствует'};
 const report={pending:'Отчёт ещё не запрошен',working:'Готовлю отчёт…',ready:'Отчёт доступен',
  failed:'Не удалось сформировать отчёт'};
 const absent=['missing','noDirectory'].includes(d.dataState);
 $('storage-state').textContent=[source[d.dataState]||(message?'Проверить исходные данные не удалось':'Проверяю исходные данные…'),
  d.tick!=null?'тик '+d.tick:'',absent?'Отчёт недоступен':report[d.reportState],
  d.incomplete?'Неполный ZIP':''].filter(Boolean).join(' · ');
 $('storage').dataset.warning=String(!!(message||d.incomplete||d.reportState==='failed'||d.dataState&&d.dataState!=='saved'));
 const notes=[];
 if(message)notes.push(message);
 if(d.missing?.length)notes.push('Отсутствуют или ещё записываются файлы '+d.missing.join(', ')+'.');
 if(d.optionalMissing?.length)notes.push('Нет дополнительных файлов '+d.optionalMissing.join(', ')+'.');
 const stages={selection:'Выбор попытки',missing:'Нет данных',read:'Ошибка чтения',format:'Ошибка формата или целостности',
  report:'Подготовка Markdown',package:'Упаковка',filtered:'Фильтр чувствительных данных'};
 for(const issue of (d.issues||[]).slice(0,3)){
  notes.push([stages[issue.stage],issue.file,issue.reason,issue.exception].filter(Boolean).join(' · '));
 }
 if(d.diagnosticFile)notes.push('Откройте локальный файл диагностики — '+d.diagnosticFile);
 else if(d.diagnosticFile===null)notes.push('Не удалось записать диагностику на диск.');
 if(d.incomplete)notes.push('Проверьте разделы issues и excluded в manifest.json пакета.');
 $('storage-notes').replaceChildren(...notes.map(line=>{const p=document.createElement('p');p.textContent=line;return p;}));
}
async function refreshStorage(status){
 const key=attemptKey(),revision=key+status;
 if(storageKey===revision)return;
 storageKey=revision;
 const params=attemptParams(),request=exportRequest;
 $('storage').hidden=!params.attempt;
 if(!params.attempt)return;
 $('storage-identity').textContent='Серия '+params.id+' · задание '+params.job+' · попытка '+params.attempt;
 storageDetails={};showStorage({});
 const current=()=>key===attemptKey()&&storageKey===revision;
 try{
  const {details}=await api(query('/api/analysis/status',params));
  if(!current())return;
  // Карточка может загрузиться позже ответа на нажатие кнопки.
  showStorage(request===exportRequest?details:{...details,...storageDetails});
 }catch(error){
  if(current()&&request===exportRequest)showStorage(error.details,error.message);
 }
}
bind('copy-path',async()=>{
 const key=attemptKey();
 try{await navigator.clipboard.writeText($('storage-path').textContent);if(key===attemptKey())notice('Путь скопирован');}
 catch{if(key===attemptKey())notice('Буфер недоступен. Выделите путь и скопируйте вручную.');}
});
const rsKeys=['worlds','workers','cpu','memoryMiB','modelCpu','queue'];
const known=v=>esc(v??'нет данных');
function modeHint(){
 const mode=$('rs-mode').value;
 for(const k of rsKeys.slice(0,4))$('rs-'+k).disabled=mode!=='manual';
 $('rs-hint').textContent=({auto:'Один работник на мир до подтверждённого ускорения. Для серии учитывается запас CPU и RAM. Подбор запускается по запросу.',
  background:'Один последовательный мир. Остальные ресурсы свободны для других задач.',
  max:'Больше независимых миров в пределах CPU и памяти. Ограничения компьютера сохраняются.',
  manual:'Основной поток входит в лимит мира. Дополнительные работники проверяют длинную историю. Уровни 1, 2 и 4.'})[mode];
}
$('rs-mode').onchange=modeHint;
function addExecutor(e){
 const block=document.createElement('fieldset');
 const gpu=state.resources.hardware.gpus;
 const options=gpu.map(g=>'<option value="'+esc(g.uuid)+'">'+esc(g.name)+' · '+esc(g.uuid)+'</option>').join('');
 block.innerHTML='<legend>Локальный сервер</legend><div class="form-grid">'+
  '<label>ID<input name="id" placeholder="gpu1"></label><label>Адрес<input name="url" placeholder="http://127.0.0.1:11435/"></label>'+
  '<label>Адаптер<select name="provider"><option value="ollama">Ollama</option><option value="openai">OpenAI / llama.cpp</option></select></label>'+
  '<label>Модель с тегом<input name="model"></label><label>Слоты<input name="slots" type="number" min="1" max="8"></label>'+
  '<label>Измеренный пик VRAM, МиБ<input name="testedMiB" type="number" min="1"></label>'+
  '<label>Собственный процесс<select name="gpu"><option value="">Внешний сервер</option>'+options+'</select></label>'+
  '<label>Контекст предзагрузки<input name="context" type="number" min="256" max="4096"></label>'+
  '<label><input name="preload" type="checkbox">Предзагрузить и удерживать</label></div><button>Убрать из списка</button>';
 for(const input of block.querySelectorAll('[name]')){
  if(input.type==='checkbox')input.checked=!!e[input.name];
  else if(e[input.name]!=null)input.value=e[input.name];
 }
 block.querySelector('button').onclick=()=>block.remove();
 $('rs-items').append(block);
}
function seriesRate(jobs){
 const rates=jobs.filter(j=>j.status==='running'&&['running','voting','waiting-model'].includes(j.progress?.status)).map(j=>j.progress?.ticksPerSecond30);
 return rates.length&&rates.every(Number.isFinite)?rate(rates.reduce((a,b)=>a+b,0)):'нет данных';
}
function renderResources(reset=false){
 const r=state.resources;if(!r)return;
 const h=r.hardware,p=r.policy,l=r.limits,x=r.executors;
 if(reset){
  for(const k of [...rsKeys,'mode'])$('rs-'+k).value=p[k];
  $('rs-sticky').checked=p.sticky;
  $('rs-pins').value=Object.entries(p.pins).map(([k,v])=>k+'='+v).join(', ');
  $('rs-items').replaceChildren();p.endpoints.forEach(addExecutor);modeHint();
 }
 const jobs=state.series.filter(s=>!s.archived).flatMap(s=>s.jobs);
 setContent('resource-device','<strong>'+known(h.name)+'</strong><p>'+known(h.os)+' · '+known(h.arch)+' · логических CPU '+h.logical+
  ' · доступно '+h.availableCpu+' · физических '+known(h.physical)+' · квота '+known(h.quota)+'</p><p>Классы ядер '+known(h.efficiency?JSON.stringify(h.efficiency):null)+
  '</p><p>Свободно '+known(h.availableMiB)+' из '+known(h.totalMiB)+' МиБ · лимит '+known(h.limitMiB)+'</p>'+
  (h.gpus.map(g=>'<p>'+gpuFacts(g)+'</p>').join('')||'Нет данных GPU. Драйвер NVIDIA не передал показатели.'));
 setContent('resource-now','<p>CPU системы · '+(h.systemCpu==null?'нет данных счётчика ОС':h.systemCpu+'%')+'</p><strong>В работе '+r.active.length+' · ожидают '+jobs.filter(j=>j.status==='queued').length+'</strong><p>Разрешено '+l.worlds+' × '+l.workers+' · всего CPU '+l.cpu+' · резерв LLM '+l.modelCpu+' · '+l.memoryMiB+' МиБ</p><p>Сумма за 30 с · '+seriesRate(jobs)+'</p>'+esc(r.error||r.waiting)+
  table(['Мир','Выдано','Нагрузка CPU¹','МиБ'],r.active.map(a=>{
   const m=state.series.find(s=>s.id===a.series)?.jobs.find(j=>j.id===a.job)?.progress;
   return [esc(a.job),a.workers,known(m?.cpuLoad?.toFixed(2)),known(m?.workingSetBytes==null?null:Math.round(m.workingSetBytes/1048576))];
  }))+'<p>¹ Секунды CPU за секунду, включая служебные потоки процесса.</p>');
 $('rs-result').textContent=r.tuning?.message??(r.calibration?'Профиль сохранён · '+(r.calibration.late?'с поздней пробой':'только ранняя проба'):'Нет подходящего профиля');
 $('rs-cancel').hidden=!r.tuning?.running;$('rs-calibrate').disabled=!!r.tuning?.running||state.running;
 setContent('rs-diagnostics','<p>Ожидают слота · '+x.waiting+' '+esc(Object.entries(x.rejections||{}).map(([k,v])=>k+' · '+v).join(', '))+'</p>'+table(['ID','Подтверждённая GPU','Модели','Занято','Мир / NPC','мс','Диагностика'],x.items.map(e=>{
  const active=x.active.filter(a=>a.executor===e.id);
  const who=a=>a.job+' / '+a.actor+' · '+a.model;
  const assignment=active.length?active.map(who).join(', '):e.lastAssignment?'Последний · '+who(e.lastAssignment):'—';
  const gpu=e.confirmed?esc(e.confirmed.uuid)+' · PID '+esc(e.confirmed.pid)+' · '+known(e.confirmed.vramMiB)+' МиБ':'нет данных';
  return [esc(e.id),gpu,esc(e.model||Object.keys(e.models).join(', ')||'—'),active.length+' / '+e.slots,
    esc(assignment),known(e.latencyMs?.toFixed(1)),esc(e.error||e.lastError||(e.stopped?'Остановлен':'—'))];
 })));
}
bind('rs-add',()=>addExecutor({slots:1}));
bind('rs-save',async()=>{
 const p={mode:$('rs-mode').value,sticky:$('rs-sticky').checked,pins:{},endpoints:[]};
 for(const k of rsKeys)p[k]=Number($('rs-'+k).value);
 for(const pair of $('rs-pins').value.split(',').filter(s=>s.trim())){
  const parts=pair.split('=').map(s=>s.trim());
  if(parts.length!==2||!parts[0])throw Error('Закрепление задаётся в виде ID=исполнитель');
  p.pins[parts[0]]=parts[1];
 }
 for(const block of $('rs-items').children){
  const item={};
  for(const input of block.querySelectorAll('[name]')){
   if(input.type==='checkbox')item[input.name]=input.checked;
   else if(input.value.trim())item[input.name]=input.type==='number'?Number(input.value):input.value.trim();
  }
  item.managed=!!item.gpu;p.endpoints.push(item);
 }
 state.resources=await api('/api/resources',p);renderResources(true);notice('Настройки применены к новым запускам');
});
bind('rs-scan',async()=>{await api('/api/executors',{});await refresh();});
for(const k of ['calibrate','cancel'])bind('rs-'+k,async()=>{await api('/api/calibrate',{cancel:k==='cancel'});await refresh();});
