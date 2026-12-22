'use strict';
// Подготовкой владеет сервер. Карточка может отсоединиться в любой момент.
window.exportLab=(()=>{
 const status=$('analysis-status'),bar=$('export-progress'),cancel=$('export-cancel'),retry=$('export-retry');
 let selection='',waiting=null,active=null,last=[],polling=false,nextPoll=0,lastAction='';
 const running=t=>t&&['queued','working'].includes(t.state);
 const current=key=>page==='detail'&&key===attemptKey();
 const selected=()=>page==='detail'&&attemptParams().attempt;
 const seconds=n=>Number(n).toFixed(1)+' с';
 const label=t=>t.kind==='full'?'Полный архив':'Экономический ZIP';

 async function request(url,body){
  const r=await fetch(url,{method:body?'POST':'GET',headers:{'X-Lab-Token':token,'Content-Type':'application/json'},
   body:body?JSON.stringify(body):undefined,signal:AbortSignal.timeout(15000)});
  if(r.status===403)checkVersion();
  const data=await r.json();
  if(!r.ok)throw Error(data.error||'Ошибка сервера');
  return data;
 }
 function error(e){
  status.textContent=(e.name==='TimeoutError'||e instanceof TypeError?
   'Связь с лабораторией прервана. Статус будет проверен повторно.':e.message)+' Повторите попытку.';
  retry.hidden=!lastAction;waiting=null;bar.hidden=cancel.hidden=true;
 }
 function select(){
  if(selection===attemptKey())return;
  selection=attemptKey();waiting=null;last=[];lastAction='';nextPoll=0;
  $('export-hint').textContent='';$('export-jobs').replaceChildren();bar.hidden=cancel.hidden=retry.hidden=true;
  if(selected())poll();
 }
 const describe=t=>{
  const parts=[label(t),t.stage,t.tick!=null?'t'+t.tick:'',seconds(t.elapsed)];
  if(t.rows)parts.push('прочитано ≥ '+t.rows.toLocaleString('ru-RU')+' строк');
  if(t.files)parts.push('таблиц или файлов · '+t.files);
  if(t.materials.zip)parts.push(bytes(t.materials.zip));
  if(t.totalPlain&&running(t))parts.push(Math.floor(100*t.verified/t.totalPlain)+'% проверено');
  if(t.hits)parts.push('из кэша · '+t.hits);
  if(t.incomplete)parts.push('частичные данные');
  if(t.idle>=60)parts.push('Нет нового прогресса '+seconds(t.idle)+'. Можно подождать или отменить.');
  return parts.concat(t.error,t.reason).filter(Boolean).join(' · ');
 };
 function render(jobs,warning){
  last=jobs;
  const economy=jobs.find(t=>t.kind==='economy'),full=jobs.find(t=>t.kind==='full');
  const ready=k=>[economy,full].some(t=>t?.materials[k])?'готово':running(economy)?'подготовка':'по запросу';
  $('export-hint').textContent=economy?' · '+economy.stage+(economy.tick!=null?' · t'+economy.tick:'')+(economy.materials.zip?' · '+bytes(economy.materials.zip):''):'';
  const lines=['Показатели · '+ready('summary')+'    /    Markdown · '+ready('md'),
   economy?describe(economy):'Экономический ZIP · по запросу',full?describe(full):'Полный архив · по запросу',warning];
  $('export-jobs').replaceChildren(...lines.filter(Boolean).map(s=>{const p=document.createElement('p');p.textContent=s;return p;}));
  if(ready('md')==='готово'&&storageDetails.reportState!=='ready')showStorage({reportState:'ready'});
  const work=jobs.find(running);
  if(!work&&!waiting&&status.textContent==='Подготовка запрошена')status.textContent='';
  cancel.hidden=!work&&!active;
  if(!active){
   bar.hidden=!work;
   bar.removeAttribute('value');
   if(work?.totalPlain)bar.value=100*work.verified/work.totalPlain;
   if(work)bar.setAttribute('aria-label',work.stage);
  }
  if(!waiting&&['failed','cancelled'].includes(jobs[0]?.state)){
   lastAction=jobs[0].kind==='full'?'pack':'economy';
   retry.hidden=false;
  }
 }
 async function poll(){
  if(!selected()||polling||Date.now()<nextPoll)return;
  polling=true;
  const key=attemptKey();
  try{
   const {jobs,warning}=await request(query('/api/exports',attemptParams()));
   if(!current(key))return;
   render(jobs,warning);
   nextPoll=Date.now()+(jobs.some(running)||waiting?450:5000);
   if(waiting?.uid){
    const t=jobs.find(j=>j.uid===waiting.uid);
    if(!t)throw Error('Снимок удалён или истёк срок хранения.');
    if(!running(t)&&t.state!=='ready')throw Error(t.error||t.reason);
    if(t.materials[waiting.material])await receive(t,waiting);
    else if(t.state==='ready')throw Error('Материал отсутствует. Проверьте диагностику.');
   }
  }catch(e){if(current(key))error(e);}
  finally{polling=false;}
 }

 async function receive(t,op){
  if(op!==waiting||!current(op.key))return;
  waiting=null;
  const material=op.material,size=t.materials[material],archive=material==='zip';
  const name='Delsk-'+Object.values(op.params).join('-')+(archive?(t.kind==='economy'?'-economy':'')+
    (t.incomplete?'-partial':'')+'.zip':material==='md'?'.md':'.json');
  const large=archive&&size>=32*1024*1024;
  if(large&&window.showSaveFilePicker&&!navigator.userActivation.isActive){
   status.textContent='Архив готов. Нажмите скачать ещё раз для выбора файла.';
   return;
  }
  const controller=new AbortController();
  active=controller;cancel.hidden=bar.hidden=false;bar.value=0;
  bar.setAttribute('aria-label','Передача файла');
  let writable,timeout;
  const reset=()=>{clearTimeout(timeout);timeout=setTimeout(()=>controller.abort(),60000);};
  try{
   if(large&&window.showSaveFilePicker){
    const file=await window.showSaveFilePicker({suggestedName:name});
    writable=await file.createWritable();
   }
   reset();
   status.textContent='Ожидание файла · '+bytes(size);
   const r=await fetch(query('/api/exports/file',{...op.params,uid:t.uid,material}),
    {headers:{'X-Lab-Token':token},signal:controller.signal});
   if(!r.ok)throw Error((await r.json()).error);
   const reader=r.body.getReader(),start=performance.now(),parts=[];
   let done=0;
   while(true){
    const {value,done:end}=await reader.read();
    if(end)break;
    reset();
    if(!current(op.key)){controller.abort();break;}
    if(writable)await writable.write(value);else parts.push(value);
    done+=value.byteLength;bar.value=100*done/size;
    const elapsed=(performance.now()-start)/1000,rate=done/Math.max(.001,elapsed);
    status.textContent='Передача · '+bytes(done)+' из '+bytes(size)+' · '+Math.floor(bar.value)+'% · '+seconds(elapsed)+
     (elapsed>=.3?' · '+bytes(Math.round(rate))+'/с · осталось ≈ '+seconds((size-done)/rate):'');
   }
   if(done!==size||controller.signal.aborted||!current(op.key))throw Error('Передача прервана.');
   if(writable){await writable.close();writable=null;}
   else{
    const blob=new Blob(parts,{type:r.headers.get('Content-Type')});
    if(op.action==='copy'){
     const text=await blob.text();
     try{await navigator.clipboard.writeText(text);status.textContent='Отчёт скопирован · тик '+t.tick;}
     catch{const out=$('analysis-text');out.value=text;out.hidden=false;out.select();status.textContent='Выделенный текст можно скопировать вручную.';}
     return;
    }
    saveBlob(blob,name);
   }
   const duration=(performance.now()-start)/1000;
   status.textContent='Передано · '+bytes(done)+' · '+seconds(duration)+(duration>.1?' · '+bytes(Math.round(done/duration))+'/с':'')+
    (t.incomplete?' · неполный снимок':'');
  }finally{
   clearTimeout(timeout);
   if(writable)await writable.abort().catch(()=>{});
   active=null;
   if(current(op.key)){bar.hidden=cancel.hidden=true;nextPoll=0;}
  }
 }
 async function prepare(action){
  if(!selected())throw Error('Выберите начатую попытку');
  if(active){notice('Дождитесь передачи или отмените её');return;}
  if(waiting?.action===action&&waiting.key===attemptKey())return;
  const key=attemptKey(),params=attemptParams(),kind=action==='pack'?'full':'economy';
  const material=action==='summary'?'summary':['save','copy'].includes(action)?'md':'zip';
  const op={key,params,material,action};
  waiting=op;lastAction=action;retry.hidden=$('analysis-text').hidden=true;
  status.textContent='Запрашиваю материалы…';exportRequest++;
  try{
   const ready=last.find(t=>t.kind===kind&&t.state==='ready');
   if(material==='zip'&&!ready?.live&&ready?.materials.zip>=32*1024*1024&&action!=='rebuild'&&window.showSaveFilePicker){
    await receive(ready,op);return;
   }
   const t=await request('/api/exports',{...params,kind,force:action==='rebuild'});
   if(!current(key)||waiting!==op)return;
   op.uid=t.uid;nextPoll=0;
   status.textContent=running(t)?'Идёт подготовка. Можно перейти в другой раздел.':'';
   if(action==='rebuild'){waiting=null;status.textContent='Подготовка запрошена';}
   else if(t.materials[material])await receive(t,op);
   poll();
  }catch(e){if(current(key))error(e);}
 }
 for(const action of ['copy','save','economy','pack','summary','rebuild'])bind(action+'-analysis',()=>prepare(action));
 bind('export-retry',()=>prepare(lastAction));
 bind('export-cancel',async()=>{
  if(active){active.abort();return;}
  const t=last.find(j=>j.uid===waiting?.uid)||last.find(running);
  waiting=null;
  if(t)await request('/api/exports/cancel',{...attemptParams(),uid:t.uid});
  status.textContent='Подготовка отменена';nextPoll=0;retry.hidden=!lastAction;poll();
 });
 bind('export-diagnostic',async()=>{
  const diagnostic=await request(query('/api/exports/diagnostic',attemptParams()));
  saveBlob(new Blob([JSON.stringify(diagnostic,null,2)],{type:'application/json'}),'Delsk-export.json');
 });
 const show=d=>{
  $('warehouse-path').textContent=d.path;$('automatic-analysis').checked=d.automatic;
  $('warehouse-size').textContent='Кэш · '+bytes(d.cacheBytes)+' · хранение '+d.ttl/3600+' ч после использования'+
   (d.free==null?'':' · свободно '+(d.free/1024**3).toFixed(1)+' ГиБ')+(d.warning?' · '+d.warning:'');
 };
 $('warehouse').ontoggle=()=>{if($('warehouse').open)request('/api/storage').then(show).catch(alertError);};
 bind('copy-root',()=>copyText($('warehouse-path').textContent));
 bind('cache-clear',async()=>{if(confirm('Очистить кэш и отменить подготовку?'))show(await request('/api/exports/clear',{}));});
 $('automatic-analysis').onchange=async e=>{
  try{await request('/api/preferences',{automatic:e.target.checked});}
  catch(error){e.target.checked=!e.target.checked;alertError(error);}
 };
 setInterval(poll,550);
 return {select};
})();
