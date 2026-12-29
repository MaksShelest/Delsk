'use strict';
window.v18lab=(()=>{
 const active=()=>$('city-management').value==='strategy';
 const saved=()=>profiles.filter(p=>p.kind==='strategy');
 const records=()=>[...saved(),...imported];
 const byId=id=>records().find(p=>p.id===id);
 let seats={},imported=[],devices=[];
 const address=()=>{
  const text=$('v18-url').value.trim().replace(/\/+$/,'')+'/';
  const u=new URL(text);
  if(!['http:','https:'].includes(u.protocol)||!['127.0.0.1','[::1]','localhost'].includes(u.hostname)||
     u.username||u.password||u.search||u.hash||!['/','/v1/'].includes(u.pathname))throw Error('Нужен локальный HTTP(S) адрес с портом без ключей и параметров');
  return u.href;
 };
 function current(){
  const model=$('v18-model').value.trim(),temperature=Number($('v18-temp').value);
  if(!model||!Number.isFinite(temperature)||temperature<0||temperature>2)throw Error('Укажите модель и температуру 0–2');
  const seed=$('v18-seed').value;
  return {api:{endpoint:address(),model,temperature,responseFormat:$('v18-format').value,
    seed:seed===''?null:integer(seed,0,2147483647,'Seed модели'),
    maximumOutputTokens:integer($('v18-tokens').value,16,4096,'Токены')},
    contextBytes:integer($('v18-context').value,1024,65536,'Контекст'),
    timeoutMilliseconds:integer($('v18-timeout').value,1,120,'Таймаут')*1000,
    parallelism:integer($('v18-slots').value,1,8,'Слоты'),devices};
 }
 function renderDevices(){
  const gpus=state.resources?.hardware?.gpus??[];
  $('v18-devices').innerHTML=gpus.map(g=>'<label class="inline"><input type="checkbox" value="'+esc(g.uuid)+'" '+(devices.includes(g.uuid)?'checked':'')+'>'+esc(g.name)+' · '+esc(g.uuid)+'</label>').join('')||'Размещение неизвестно. Для подключения GPU не требуется.';
 }
 function setProfile(p){
  if(!p)return;
  const v=p.value;
  for(const [key,value] of Object.entries({name:p.name,url:v.api.endpoint,model:v.api.model,
   timeout:v.timeoutMilliseconds/1000,slots:v.parallelism,tokens:v.api.maximumOutputTokens??512,
   context:v.contextBytes,temp:v.api.temperature??0,seed:v.api.seed??'',format:v.api.responseFormat??'json-schema'}))
   $('v18-'+key).value=value;
  devices=v.devices??[];
  renderDevices();
  $('v18-connection').textContent='Выбран профиль «'+p.name+'». Проверьте генерацию перед исследованием.';
  refreshCity();
 }
 function listProfiles(){
  const select=$('v18-saved'),last=select.value;
  select.innerHTML='<option value="">Новое подключение</option>'+saved().map(p=>'<option value="'+esc(p.id)+'">'+esc(p.name)+' · '+esc(p.value.api.model)+'</option>').join('');
  select.value=last;
 }
 function status(msg){$('v18-connection').textContent=msg;}
 bind('v18-fetch',async()=>{
  status('Запрашиваю список…');
  try{
   const data=await api('/api/models',{provider:'openai',endpoint:new URL(address()).origin+'/'});
   $('v18-list').replaceChildren(...data.models.map(m=>new Option(m.name,m.name)));
   if(!$('v18-model').value&&data.models.length===1)$('v18-model').value=data.models[0].name;
   status('Сервер ответил. Найдено моделей '+data.models.length+'. Выберите ID и проверьте генерацию.');
   refreshCity();
  }catch{status('Список недоступен. Проверьте локальный адрес или введите ID вручную и проверьте генерацию.');}
 });
 bind('v18-test',async()=>{
  const data=current();
  $('v18-test').disabled=true;status('Ожидаю ответ модели…');
  try{
   const r=await api('/api/strategy/probe',data);
   const ms=r.serverTiming?.generationMilliseconds;
   status([r.listed==null?'Список недоступен':r.listed?'ID есть в списке':'ID отсутствует в списке',
    r.generated?'Ответ получен':'Нет генерации',r.valid?'Намерение проверено':r.reason,
    r.reportedModel??'Сервер не сообщил имя модели',r.latencyMilliseconds+' мс',
    r.completionTokens!=null?r.completionTokens+' токенов ответа':'',
    ms&&r.completionTokens!=null?(r.completionTokens*1000/ms).toFixed(1)+' ток/с':''].filter(Boolean).join(' · '));
  }catch(e){status(e.message);}finally{$('v18-test').disabled=false;}
 });
 bind('v18-save',async()=>{
  const name=$('v18-name').value.trim();
  if(!name)throw Error('Дайте профилю имя');
  await api('/api/profiles',{kind:'strategy',name,value:current()});
  await loadProfiles();listProfiles();$('v18-saved').value=saved().at(-1).id;
  status('Профиль сохранён локально. Его можно назначить нескольким участникам.');refreshCity();
 });
 bind('v18-auto',async()=>{
  const selected=await api('/api/strategy/choose',{profiles:saved().map(p=>p.id)});
  $('v18-saved').value=selected.id;setProfile(byId(selected.id));
  status('Выбран профиль «'+byId(selected.id).name+'» по последнему замеру известных GPU. При отсутствии данных выбор стабилен по ID. Проверьте генерацию. Назначение фиксируется в плане.');
 });
 $('v18-devices').onchange=()=>{devices=[...$('v18-devices').querySelectorAll('input:checked')].map(x=>x.value);};
 $('v18-saved').onchange=()=>setProfile(byId($('v18-saved').value));
 for(const id of ['url','model','timeout','temp','tokens','slots','context','seed','format']){
  $('v18-'+id).addEventListener('input',()=>{status('Настройки изменились. Проверьте генерацию.');$('v18-saved').value='';});
 }
 function refresh(versions){
  const enabled=active();
  $('v18-panel').hidden=!enabled;
  const eligible=Object.keys(versions).filter(id=>strategyGeneration(versions[id]));
  $('v18-bid-label').hidden=!eligible.length||eligible.length!==Object.keys(versions).length;
  if($('v18-bid-label').hidden)$('v18-bid').checked=false;
  if(!enabled)return;
  const asyncMode=$('v18-timing').value==='async';
  const rows=eligible.map(id=>{
   const row=seats[id]??{profile:'',role:'strategy'};
   const options=[{id:'',name:'Без модели'},{id:'current',name:'Текущее подключение'},...records()];
   return '<label>Участник №'+id+'<select data-v18-id="'+id+'">'+options.map(p=>'<option value="'+esc(p.id)+'" '+(p.id===row.profile?'selected':'')+'>'+esc(p.name)+'</option>').join('')+'</select></label>'+
    '<label>Роль №'+id+'<select data-v18-role="'+id+'" '+(!row.profile||asyncMode?'disabled':'')+'><option value="strategy">Стратег</option><option value="consultant" '+(asyncMode||row.role==='consultant'?'selected':'')+'>Консультант</option></select></label>';
  }).join('');
  const box=$('v18-roster');
  if(box.dataset.rows!==rows){box.innerHTML=rows;box.dataset.rows=rows;}
  $('v18-count').textContent='С моделью '+selected().length+' из '+eligible.length+' участников V18–V20';
  if(!eligible.length)box.textContent='Примените готовый план или выберите V18, V19 или V20 и экономику 1.21, 1.22 или 1.23.';
  listProfiles();renderDevices();
 }
 function selected(){
  return [...$('v18-roster').querySelectorAll('[data-v18-id]')].filter(s=>s.value).map(s=>s.dataset.v18Id);
 }
 $('v18-roster').onchange=e=>{
  const id=e.target.dataset.v18Id||e.target.dataset.v18Role;
  const row=seats[id]??={profile:'',role:'strategy'};
  row[e.target.dataset.v18Id?'profile':'role']=e.target.value;
  refreshCity();
 };
 function configure(plan){
  if($('v18-bid').checked&&!$('v18-bid-label').hidden&&plan.commerce)plan.commerce.pickupPolicy='bid-v1';
  if(!active())return plan;
  const actors={},timing=$('v18-timing').value;
  for(const id of selected()){
   const row=seats[id];
   const p=row.profile==='current'?{name:$('v18-name').value.trim()||'Локальный',value:current()}:byId(row.profile);
   if(!p||!strategyGeneration(plan.generations?.[id]))throw Error('Проверьте назначение модели участнику №'+id);
   const {devices,...params}=p.value;
   actors[id]={...params,profile:p.name,role:timing==='async'?'consultant':row.role};
  }
  if(!Object.keys(actors).length)throw Error('Назначьте модель хотя бы одному участнику V18, V19 или V20 либо выберите чистый контроль.');
  plan.mode='hybrid';plan.modelProvider='openai';
  plan.modelData={strategy:{version:'v18-choice-1',timing,onError:$('v18-error').value,
   intervalTicks:integer($('v18-interval').value,1,100000,'Интервал'),
   ttlTicks:integer($('v18-ttl').value,1,100000,'Срок ответа'),actors}};
  if($('v18-pair').checked)plan.strategyPair=true;
  return plan;
 }
 function restore(plan){
  const cfg=plan.modelData?.strategy;
  imported=[];seats={};
  $('v18-bid').checked=plan.commerce?.pickupPolicy==='bid-v1';
  $('v18-pair').checked=!!plan.strategyPair;
  if(!cfg)return;
  $('city-management').value='strategy';
  $('v18-timing').value=cfg.timing;$('v18-error').value=cfg.onError;
  $('v18-interval').value=cfg.intervalTicks;$('v18-ttl').value=cfg.ttlTicks;
  for(const [id,{role,profile,...value}] of Object.entries(cfg.actors)){
   let p=imported.find(p=>p.name===profile&&JSON.stringify(p.value)===JSON.stringify(value));
   if(!p){p={id:'import-'+id,name:profile,value};imported.push(p);}
   seats[id]={profile:p.id,role};
  }
 }
 bind('v18-apply',async()=>{
  const kind=$('v18-preset').value;
  const two=saved().find(p=>p.value.api.model!==$('v18-model').value.trim());
  if(kind==='different'&&(!two||!$('v18-model').value))throw Error('Укажите текущую модель и сохраните профиль другой модели.');
  const control=kind==='pure';
  const plan={version:1,id:'city-economy',title:'V18 · '+$('v18-preset').selectedOptions[0].textContent,
   scenario:'scenarios/vnext/long-tract-v3.json',economy:'real-economy-v1-21',researchMode:'fast',
   ordinaryNpcCount:10,ticks:1000,seeds:[42],repetitions:1,mode:'algorithmic',factors:[],recording:'normal',
   ordinaryDifficulty:'Medium',startingIndustry:'woodworking',movementSpeedMultiplier:1,
   opening:{mode:'economic',maximumPercent:120,bonus:true,pinFirst:false},timeoutSeconds:null,
   electionPolicy:{human:'algorithmic',ballot:'self',continueAfterVictory:true},
   generations:Object.fromEntries(Array.from({length:11},(_,i)=>[i+1,'V18']))};
  if(!setCityForm(plan))throw Error('Проверьте доступность 1.21 и Long Tract v3');
  await window.designLab.open();
  $('city-management').value=control?'algorithmic':'strategy';
  $('v18-pair').checked=kind==='pair';
  const count=kind==='custom'?4:['different','two'].includes(kind)?2:control?0:1;
  for(let i=0;i<count;i++)seats[[4,10,3,1][i]]={profile:kind==='different'&&i===1?two.id:'current',role:'strategy'};
  refreshCity();
  if(!control)status('План применён. Проверьте назначение и генерацию. Для длинного исследования задайте горизонт и интервал сохранений.');
 });
 return {refresh,restore,selected,configure,active};
})();
