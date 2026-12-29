'use strict';
let generations={}, marketStyles={}, generationDefault;
const strategyEconomies=['real-economy-v1-21','real-economy-v1-22','real-economy-v1-23',
 'real-economy-v1-23-income70','real-economy-v1-23-city'];
const strategyGeneration=id=>['V18','V19','V20'].includes(id);
const policy=id=>catalog.city.policies.find(p=>p.id===id);
const policyName=p=>p.number+(p.current&&!catalog.hostStale?' — актуальная':'')+' · '+p.name;
const generationOptions=version=>catalog.city.policies.map(p=>
 '<option value="'+esc(p.id)+'" title="'+esc(p.description)+'" '+(p.id===version?'selected':'')+'>'+esc(policyName(p))+'</option>').join('');
const pairValues=()=>{const p=catalog.city.policies.find(p=>p.pair===$('generation-arms').value);return [p.control,p.id];};
function applyGeneration(value){
 generationDefault=value;generations={};$('generation-pair').checked=false;clearOpening();refreshCity();
}
function initPolicies(){
 $('generation-main').innerHTML='<option disabled value="">Смешанный набор</option>'+generationOptions();
 $('generation-main').oninput=e=>applyGeneration(e.target.value);
 for(const p of catalog.city.policies){
  const button=document.createElement('button');
  button.id=p.button;button.type='button';button.className='quiet';button.textContent='Всем '+p.number;button.title=p.description;
  button.onclick=()=>applyGeneration(p.id);$('generation-buttons').append(button);
  if(p.control)$('generation-arms').add(new Option(policy(p.control).number+' и '+p.number,p.pair));
 }
}
function generationRoster(npcs){
 const hybrid=$('city-management').value==='hybrid';
 const pair=$('generation-pair');
 pair.disabled=hybrid;
 if(hybrid)pair.checked=false;
 const selections={};
 const rows=[];
 for(let id=$('city-human').value==='algorithmic'?1:2;id<=npcs+1;id++){
  const bound=hybrid&&$('city-roster').querySelector('input[value="'+id+'"]:checked');
  const version=bound?'V1':generations[id]??generationDefault;
  if(!bound)selections[id]=version;
  rows.push('<label>'+(id===1?'Персонаж №1':'NPC '+id)+(bound?'<span>Гибридный V1 · с языковой моделью</span>':
   '<select data-generation="'+id+'">'+generationOptions(version)+'</select>')+'</label>');
  if(['V5','V6','V7','V8','V9','V9E','V10','V11','V12','V13','V14','V15','V15.1','V16','V17','V18','V19','V20'].includes(version))rows.push('<label>Торговля №'+id+'<select data-market="'+id+'">'+
   Object.entries({standard:'Стандартная',off:'Без пробных партий',conservative:'Осторожная',active:'Активная'}).map(([v,t])=>
    '<option value="'+v+'" '+(marketStyles[id]===v?'selected':'')+'>'+t+'</option>').join('')+'</select></label>');
 }
 const ids=Object.values(selections), unique=[...new Set(ids)];
 $('commerce-settings').hidden=!(pair.checked?pairValues():unique).some(x=>x==='V6'||x==='V7'||x==='V8'||x==='V9'||x==='V9E'||x==='V10'||x==='V11'||x==='V12'||x==='V13'||x==='V14'||x==='V15'||x==='V15.1'||x==='V16'||x==='V17'||strategyGeneration(x));
 $('announced-retail-setting').hidden=$('specialize-setting').hidden=$('surplus-setting').hidden=!(pair.checked?pairValues():unique).some(x=>x==='V12'||x==='V13'||x==='V14'||x==='V15'||x==='V15.1'||x==='V16'||x==='V17'||strategyGeneration(x));
 $('forecast-settings').hidden=!(pair.checked?pairValues():unique).some(x=>x==='V9'||x==='V9E'||x==='V10'||x==='V11'||x==='V12'||x==='V13'||x==='V14'||x==='V15'||x==='V15.1'||x==='V16'||x==='V17'||strategyGeneration(x));
 $('city-strategy-setting').hidden=pair.checked||!unique.includes('V14');
 const counts=unique.map(id=>policy(id).number+' × '+ids.filter(x=>x===id).length);
 const main=$('generation-main');
 main.value=unique.length===1&&!pair.checked?unique[0]:'';
 main.disabled=!ids.length;
 main.options[0].textContent=pair.checked?'Парное сравнение':ids.length?'Смешанный набор':'Нет алгоритмических участников';
 const pairLabel=pair.checked?'Сравнение '+pairValues().map(id=>policy(id).number).join(' и '):counts.join(', ');
 $('generation-summary').textContent=[pairLabel,hybrid?'Гибридные участники сохраняют модель и V1':'',policy(main.value)?.description].filter(Boolean).join(' · ');
 const host=$('generation-actors'),html=rows.join('');
 host.hidden=pair.checked;
 if(host.dataset.roster!==html){host.innerHTML=html;host.dataset.roster=html;}
 return selections;
}
$('generation-actors').addEventListener('change',e=>{
 if(e.target.dataset.market){marketStyles[e.target.dataset.market]=e.target.value;refreshCity();}
 if(e.target.dataset.generation){generations[e.target.dataset.generation]=e.target.value;refreshCity();}
});
$('generation-pair').onchange=refreshCity;
$('generation-arms').onchange=refreshCity;
