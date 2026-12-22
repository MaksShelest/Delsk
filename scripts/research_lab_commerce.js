'use strict';
window.DelskCommerce=(()=>{
 const control=k=>$('talk-'+k);
 let offset=0,sequence=0,attempt='',last=null;
 const item=k=>window.designLab.title(k);
 function select(name,values){
  const node=control(name),before=node.value;
  const html='<option value="">Все</option>'+values.map(([k,v])=>'<option value="'+esc(k)+'">'+esc(v)+'</option>').join('');
  if(node.dataset.options!==html){
   node.dataset.options=html;node.innerHTML=html;
   node.value=values.some(([k])=>k===before)?before:'';
  }
 }
 function render(data){
  last=data;
  const s=data.summary;
  control('summary').innerHTML=[['Запросы',s.requests],['Встречные',s.counters],['Отказы',s.refusals],
    ['Исполнено договоров',s.fulfilled+' / '+s.contracts],['Принято, ед.',s.delivered],['Оплата, мон.',money(s.paidMinor)]]
    .map(([k,v])=>'<div class="metric"><span>'+esc(k)+'</span><strong>'+esc(v)+'</strong></div>').join('');
  const maximum=Math.max(1,...data.links.map(r=>r.minor));
  const amount=r=>'<meter aria-label="Доля от максимальной оплаты" max="'+maximum+'" value="'+r.minor+'"></meter> '+money(r.minor);
  control('links').innerHTML=data.links.length?
    (data.linkCount>data.links.length?'<p>Первые 24 связи по сумме оплаты. Полная таблица есть в экономическом ZIP.</p>':'')+
    table(['Поставщик → покупатель','Товар','Принято','Оплата','Договоры','Повторы'],
    data.links.map(r=>['№'+esc(r.seller)+' → №'+esc(r.buyer),esc(item(r.item)),esc(r.units),amount(r),esc(r.contracts),esc(r.repeats)])):
    '<p class="muted">Поставок по договору пока нет.</p>';
  select('industry',Object.entries(data.industries));
  select('item',data.items.map(k=>[k,item(k)]));
  control('count').textContent=data.total?(offset+1)+'–'+(offset+data.rows.length)+' из '+data.total:'Совпадений нет';
  control('prev').disabled=!offset;
  control('next').disabled=offset+data.rows.length>=data.total;
  const raw=control('view').value==='raw';
  control('rows').innerHTML=data.rows.map(t=>{
   const name=id=>'№'+esc(id)+' · '+esc(data.industries[id===t.seller?t.source:t.destinationIndustry]??'');
   const head='<div class="section-title"><strong>'+esc(item(t.item))+' · '+name(t.buyer)+' → '+name(t.seller)+'</strong>'+
      '<span>'+esc(t.label)+(t.repeat?' · повторная поставка':'')+'</span></div>';
   const messages=t.dialogue.map(m=>'<div class="talk-line"><small>т. '+esc(m.tick)+'</small><b>'+
      (m.actor?'№'+esc(m.actor):'Мир')+'</b><span>'+esc(m.text)+'</span></div>').join('');
   const {dialogue,...details}=t;
   return '<article class="talk">'+head+(raw?'<pre>'+esc(JSON.stringify(details,null,2))+'</pre>':messages+
     '<small>На полке при запросе '+esc(t.shelf)+' ед. · Получено '+esc(t.delivered)+' из '+esc(t.units)+
     ' · Оплачено '+money(t.paidMinor)+' мон.</small>')+'</article>';
  }).join('')||'<p class="muted">В выборке нет записей. Для новых миров выберите V6, V7 или V8 и обычную или подробную запись.</p>';
 }
 const keys=['actor','peer','from','to','status','item','industry'];
 async function read(){
  const params=attemptParams(),key=JSON.stringify(params);
  if(key!==attempt){
   attempt=key;offset=0;last=null;
   keys.forEach(k=>control(k).value='');
   control('rows').replaceChildren();control('links').replaceChildren();control('summary').replaceChildren();
  }
  const queryId=++sequence;
  const filters=Object.fromEntries(keys.map(k=>[k,control(k).value]));
  const data=await api(query('/api/commerce',{...params,...filters,offset}));
  if(queryId===sequence&&key===JSON.stringify(attemptParams()))render(data);
 }
 bind('talk-prev',()=>{offset=Math.max(0,offset-12);return read();});
 bind('talk-next',()=>{offset+=12;return read();});
 bind('talk-search',()=>{offset=0;return read();});
 control('view').onchange=()=>{if(last)render(last);};
 setInterval(()=>{
  if(!document.hidden&&page==='detail'&&detailTab==='talks'&&$('attempt').value&&
     control('follow').checked&&!offset&&currentJob()?.status==='running')read().catch(alertError);
 },5000);
 return {read};
})();
