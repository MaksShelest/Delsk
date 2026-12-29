'use strict';
let frozenIndustries=[], lastOpening=null, manual={}, selectedIndustries=[];
const industrial=()=>!!profileInfo(cityBase())?.industrialOpening;
const basicSupport=()=>!!profileInfo(cityBase())?.basicSupport;
const fullSupport=()=>basicSupport()&&!(/^real-economy-v1-(?:1[5-9]|2[01])(?:-|$)/.test(cityBase()))&&$('support-all').checked;
const permitted=i=>!basicSupport()||fullSupport()||!i.advanced;
const enabledIndustries=()=>catalog.city.industries.filter(i=>industrial()?permitted(i)&&selectedIndustries.includes(i.industryId):i.legacy);
const industryLabel=id=>catalog.city.industries.find(i=>i.industryId===id)?.name??id;
const kitText=kit=>(kit??[]).map(x=>x.quantity+' × '+(window.designLab.title(x.itemId))).join(', ');
function openingSettings(){
 const explicit=$('opening-mode').value==='manual';
 const frozen=explicit?[...$('manual-roster').querySelectorAll('select')].map(e=>e.value):frozenIndustries;
 const ids=enabledIndustries().map(i=>i.industryId);
 const price=$('advanced-price').value;
 if(industrial()&&!ids.length)throw Error('Выберите хотя бы одну стартовую отрасль');
 return {mode:$('opening-mode').value,maximumPercent:integer($('opening-cap').value,100,120,'Предел помощи'),
  bonus:$('opening-bonus').checked,pinFirst:!explicit&&$('opening-pin').checked,
  ...(!$('industrial-mode').hidden?{industrialTrial:$('industrial-trial').value}:{}),
  ...(!$('living-mode').hidden?{livingTrial:$('living-trial').value}:{}),
  ...(!$('production-mode').hidden&&$('production-trial').value?{productionTrial:$('production-trial').value}:{}),
  ...($('prepared-supply').checked?{preparedSupply:true}:{}),
  ...(fullSupport()?{experimentalFullStart:true}:{}),
  ...(basicSupport()&&price?{advancedBuildingPriceMinor:integer(Math.round(Number(price)*100),100,1000000,'Цена здания')}:{}),
  ...(industrial()&&ids.length!==catalog.city.industries.filter(permitted).length?{industries:ids}:{}),
  ...(frozen.length?{frozen}:{})};
}
function selectIndustries(ids){
 selectedIndustries=catalog.city.industries.filter(i=>ids.includes(i.industryId)).map(i=>i.industryId);
 for(const box of $('industry-list').querySelectorAll('input'))box.checked=selectedIndustries.includes(box.value);
}
function refreshIndustries(){
 const enabled=enabledIndustries(), allowed=enabled.map(i=>i.industryId);
 $('industry-options').hidden=!industrial();
 $('living-mode').hidden=cityBase()!=='real-economy-v1-16';
 $('industrial-mode').hidden=cityBase()!=='real-economy-v1-17'||profileInfo($('city-profile').value)?.status==='custom';
 $('prepared-city').hidden=$('living-mode').hidden&&$('industrial-mode').hidden&&cityBase()!=='real-economy-v1-15-supply';
 $('production-mode').hidden=$('prepared-city').hidden;
 if($('prepared-city').hidden){$('prepared-supply').checked=false;$('production-trial').value='';}
 $('support-110').hidden=!basicSupport();
 $('support-all').disabled=(/^real-economy-v1-(?:1[5-9]|2[01])(?:-|$)/.test(cityBase()));
 if($('support-all').disabled)$('support-all').checked=false;
 $('industry-count').textContent=allowed.length+' из '+catalog.city.industries.length+
  (basicSupport()?(fullSupport()?' · экспериментальная поддержка':' · 6 базовых и 2 развитых'):'');
 for(const box of $('industry-list').querySelectorAll('input')){
  box.disabled=!permitted(catalog.city.industries.find(i=>i.industryId===box.value));
  box.checked=!box.disabled&&selectedIndustries.includes(box.value);
 }
 const explicit=$('opening-mode').value==='manual';
 const count=Number($('city-npcs').value)+1;
 const invalid=!allowed.length?'Нужна хотя бы одна стартовая отрасль.':
  !explicit&&frozenIndustries.length&&(frozenIndustries.length!==count||frozenIndustries.some(id=>!allowed.includes(id)))?
  'Закреплённый состав несовместим с выбранными отраслями или числом участников. Снимите фиксацию.':'';
 $('industry-error').textContent=invalid;
 const choices=enabled.map(i=>'<option value="'+esc(i.industryId)+'">'+esc(i.name)+'</option>').join('');
 const first=$('city-industry'), prev=first.value;
 if(first.dataset.choices!==choices){
  first.innerHTML=choices;first.dataset.choices=choices;
  if(allowed.includes(prev))first.value=prev;
 }
 const list=$('manual-roster');
 list.hidden=!explicit;$('opening-pin').disabled=explicit;
 const signature=JSON.stringify([allowed,count,explicit]);
 if(list.dataset.signature!==signature){
  list.dataset.signature=signature;list.replaceChildren();
  if(explicit)for(let id=1;id<=Math.min(count,12);id++){
   const label=document.createElement('label'),select=document.createElement('select');
   label.textContent='№'+id;select.dataset.assignment=id;select.innerHTML=choices;
   const current=manual[id]??frozenIndustries[id-1];
   select.value=allowed.includes(current)?current:allowed[(id-1)%allowed.length]??'';
   label.append(select);list.append(label);
  }
 }
 return invalid;
}
function initIndustries(){
 $('industry-list').innerHTML=catalog.city.industries.map(i=>
  '<div><label class="inline"><input type="checkbox" value="'+esc(i.industryId)+'"><strong>'+esc(i.name)+'</strong></label>'+
  '<small>'+esc(i.description)+'</small><div class="muted">'+esc(kitText(i.inputs)+(i.quantity?' → '+i.quantity+' × ':'')+
  (window.designLab.title(i.outputItem)))+'</div></div>').join('');
 function apply(ids){selectIndustries(ids);clearOpening();refreshCity();}
 $('prepared-supply').oninput=clearOpening;
 $('industrial-trial').oninput=clearOpening;
 $('living-trial').oninput=clearOpening;
 $('production-trial').oninput=clearOpening;
 $('support-all').oninput=()=>apply(catalog.city.industries.filter(permitted).map(i=>i.industryId));
 $('industry-all').onclick=()=>apply(catalog.city.industries.map(i=>i.industryId));
 $('industry-base').onclick=()=>apply(catalog.city.industries.filter(i=>i.legacy).map(i=>i.industryId));
 $('industry-list').oninput=()=>selectIndustries([...$('industry-list').querySelectorAll('input:checked')].map(e=>e.value));
 $('manual-roster').oninput=e=>{manual[e.target.dataset.assignment]=e.target.value;};
}
function hasOpening(){
 return industrial()||['real-economy-v1-4','real-economy-v1-5','real-economy-v1-6','real-economy-v1-7','real-economy-v1-8'].includes(cityBase());
}
function refreshOpening(){
 const active=hasOpening();
 $('opening-options').hidden=!active;
 $('opening-cap').disabled=!$('opening-bonus').checked;
 $('opening-status').textContent=frozenIndustries.length&&$('opening-mode').value!=='manual'?' · состав закреплён':'';
 $('opening-freeze').textContent=frozenIndustries.length?'Снять фиксацию':'Зафиксировать состав';
 $('opening-freeze').disabled=!lastOpening&&!frozenIndustries.length;
 const manualMode=$('opening-mode').value==='manual';
 $('opening-freeze').hidden=manualMode;
 return active&&(manualMode||!$('opening-pin').checked);
}
function clearOpening(){
 lastOpening=null;
 $('opening-rows').replaceChildren();
}
$('opening-preview').onclick=async()=>{
 let plan;
 try{plan=buildCityPlan();}catch(e){alertError(e);return;}
 clearOpening();
 $('opening-preview').disabled=true;
 try{
  const rows=await api('/api/opening',{plan});
  if(JSON.stringify(plan)!==JSON.stringify(buildCityPlan()))return;
  lastOpening=rows.map(r=>r.industryId);
  const grid=document.createElement('table');
  for(const cells of [['№','Отрасль','Соперники','Помощь','Материалы и сырьё','Порядок'],...rows.map(r=>[
   r.actorId,industryLabel(r.industryId),r.competitors,r.percent+'%',kitText(r.kit)||'+'+r.extraUnits+' '+r.item,
   r.decision?.order??'вручную'])]){
   const tr=grid.insertRow();
   for(const v of cells)tr.insertCell().textContent=v;
  }
  $('opening-rows').replaceChildren(grid);
 }catch(e){alertError(e);}
 finally{$('opening-preview').disabled=false;refreshOpening();}
};
$('opening-freeze').onclick=()=>{
 frozenIndustries=frozenIndustries.length?[]:[...lastOpening];
 clearOpening();refreshCity();
 if(frozenIndustries.length)$('opening-preview').click();
};
