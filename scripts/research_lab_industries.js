'use strict';
let frozenIndustries=[], lastOpening=null, manual={}, selectedIndustries=[];
const industrial=()=>!!profileInfo(cityBase())?.industrialOpening;
const enabledIndustries=()=>catalog.city.industries.filter(i=>industrial()?selectedIndustries.includes(i.industryId):i.legacy);
const industryLabel=id=>catalog.city.industries.find(i=>i.industryId===id)?.name??id;
const kitText=kit=>(kit??[]).map(x=>x.quantity+' × '+(window.designLab.title(x.itemId))).join(', ');
function openingSettings(){
 const explicit=$('opening-mode').value==='manual';
 const frozen=explicit?[...$('manual-roster').querySelectorAll('select')].map(e=>e.value):frozenIndustries;
 if(industrial()&&!selectedIndustries.length)throw Error('Выберите хотя бы одну стартовую отрасль');
 return {mode:$('opening-mode').value,maximumPercent:integer($('opening-cap').value,100,120,'Предел помощи'),
  bonus:$('opening-bonus').checked,pinFirst:!explicit&&$('opening-pin').checked,
  ...(industrial()&&selectedIndustries.length!==catalog.city.industries.length?{industries:selectedIndustries}:{}),
  ...(frozen.length?{frozen}:{})};
}
function selectIndustries(ids){
 selectedIndustries=catalog.city.industries.filter(i=>ids.includes(i.industryId)).map(i=>i.industryId);
 for(const box of $('industry-list').querySelectorAll('input'))box.checked=selectedIndustries.includes(box.value);
}
function refreshIndustries(){
 const enabled=enabledIndustries(), allowed=enabled.map(i=>i.industryId);
 $('industry-options').hidden=!industrial();
 $('industry-count').textContent=allowed.length+' из '+catalog.city.industries.length;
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
