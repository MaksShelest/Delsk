/* Карточка участника строится по исследовательским выгрузкам. */
'use strict';
let actorId=null,actorRequest=0,actorEvidence=null,actorScope='';
const actorCell=v=>esc(v??'—');
const actorSection=(title,body)=>'<h3>'+title+'</h3>'+body;
const actorRows=(headers,rows)=>rows.length?table(headers,rows):'<p>Записей нет.</p>';
const actorJournal=(kind,caption,search='',tick='')=>'<button class="quiet" data-actor-journal="'+kind+'" data-search="'+esc(search)+'" data-tick="'+esc(tick)+'">'+caption+'</button>';
const entityId=value=>value?.value??value;
const capitalFields={moneyMinor:'Деньги, эскроу и требования',stockMinor:'Запасы и груз',workInProgressMinor:'Незавершённое производство и строительство',
 landMinor:'Земля и права добычи',buildingsMinor:'Здания и инфраструктура',equipmentMinor:'Машины и оснащение',liabilitiesMinor:'Обязательства'};
const flowCategories={receipts:'Оплаченный сбыт и услуги',operating:'Операционные проводки',investment:'Инвестиции',escrow:'Резервы и эскроу',
 publicSupport:'Государственная поддержка',other:'Прочие проводки'};
const reasonLabels={NoInputs:'Нет сырья',NoOutputSpace:'Нет места для выпуска',UserPaused:'Работа приостановлена',NoMoney:'Не хватает денег',
 NoStaff:'Не хватает рабочих',Working:'Работа',Ready:'Готово',PreparingExpansion:'Подготовка к расширению',PreparingDemolition:'Подготовка к сносу'};

async function openActor(actor){
 actorScope=attemptKey();
 actorId=Number(actor);
 const panel=$('actor-card'),request=++actorRequest,key=attemptKey();
 panel.hidden=false;panel.innerHTML='<p>Читаю записи участника…</p>';
 const data=await api(query('/api/actor',{...attemptParams(),actor}));
 if(request!==actorRequest||key!==attemptKey()||detailTab!=='npc')return;
 actorEvidence=data;
 if(!data.available){panel.textContent=data.reason;return;}
 const inspection=await api(query('/api/inspection',attemptParams()));
 if(request!==actorRequest||key!==attemptKey()||detailTab!=='npc')return;
 const selector='<select id="actor-tick" aria-label="Тик участника"><option value="">Итог · t'+data.tick+'</option>'+
  inspection.points.filter(p=>p.tick!==data.tick).map(p=>'<option value="'+p.tick+'">t'+p.tick+'</option>').join('')+'</select>';
 panel.innerHTML='<div class="section-title"><h2>Участник '+actorId+'</h2><button class="quiet" data-close-actor>Закрыть</button></div>'+
  '<div class="toolbar">'+selector+'<label class="inline">Сравнить<select id="actor-compare"><option value="">Выберите участника</option>'+
  data.participants.filter(n=>n!==actorId).map(n=>'<option value="'+n+'">Участник '+n+'</option>').join('')+'</select></label></div>'+
  '<div id="actor-comparison"></div><div class="tabs" aria-label="Данные участника">'+
  [['overview','Имущество'],['finance','Финансы'],['production','Производство'],['labor','Работа'],['strategy','Решения'],['logistics','Перевозки'],['trade','Сделки'],['model','Нейросеть']]
   .map(([id,label])=>'<button class="quiet" data-actor-tab="'+id+'">'+label+'</button>').join('')+'</div><div id="actor-content"></div>';
 paintActor('overview');
 panel.scrollIntoView({block:'nearest'});
}

function resetActorScope(){
 const key=attemptKey();
 if(key===actorScope)return;
 actorScope=key;
 actorId=null;actorEvidence=null;actorRequest++;
 $('actor-card').hidden=true;
 $('actor-card').replaceChildren();
}

function actorAssets(d){
 const wallet=d.account,capital=d.capital,overview=table(['Показатель','Монеты'],[
  ['Баланс личного счёта',coins(wallet?.balanceMinor)],['Можно потратить',coins(wallet?.availableMinor)],
  ['Зарезервировано на счёте',coins(wallet?.reservedMinor)],['Оценка капитала',coins(capital?.totalMinor??d.publicCapital)],
  ...Object.entries(capitalFields).filter(([field])=>capital?.[field]!=null).map(([field,label])=>[label,coins(capital[field])])
 ]);
 return overview+(capital?'':'<p>Состав капитала в этом экспорте недоступен.</p>')+
  actorSection('Участки и здания',actorRows(['Тип','ID','Клетка','Уровень'],[
   ...(d.plots??[]).map(p=>['Участок',entityId(p.id),actorCell(p.position.x+', '+p.position.z),'—']),
   ...(d.buildings??[]).map(b=>[actorCell(b.typeId),entityId(b.id),actorCell(b.position.x+', '+b.position.z),b.level])]))+
  actorSection('Склады и грузы',actorRows(['Инвентарь','Товар','Количество','Резерв'],(d.inventories??[]).flatMap(i=>
   [...i.stock.map(s=>[entityId(i.id),actorCell(s.itemId),s.quantity,s.reserved]),
    ...(i.overflow??[]).map(s=>[entityId(i.id),actorCell(s.itemId)+' · переполнение',s.quantity,'—'])])))+
  actorSection('Техника', (d.vehicles==null?'<p>Исторический список транспорта недоступен.</p>':'')+actorRows(['Тип','ID','Оснащение / уровень','Грузовой инвентарь'],[
   ...(d.vehicles??[]).map(v=>[actorCell(v.modelId),v.id,v.handlingLevel,entityId(v.cargoInventory)]),
   ...(d.equipment??[]).map(v=>[actorCell(v.typeId),entityId(v.id),v.level,entityId(v.storageId)])]));
}

function actorFinance(d){
 const f=d.finance;
 if(!f)return '<p>Проводки этой попытки не выгружены.</p>';
 return actorSection('Сверка личного счёта',table(['Начало','Поступило','Списано','Конец','Расхождение'],
  [[f.openingMinor,f.incomingMinor,f.outgoingMinor,f.closingMinor,f.discrepancyMinor].map(coins)]))+
  '<p>Поступления и списания включают переводы через эскроу. Оплаченный сбыт выделен по назначению проводки.</p>'+
  actorSection('Поступления и расходы',actorRows(['Категория','Поступило','Списано','Проводок'],
   Object.entries(f.categories).map(([name,value])=>[actorCell(flowCategories[name]??name),coins(value.incomingMinor),coins(value.outgoingMinor),value.count])))+
  '<details><summary>По назначению проводки Core</summary>'+actorRows(['Назначение','Поступило','Списано','Проводок'],
   Object.entries(f.reasons).map(([name,value])=>[actorCell(name),coins(value.incomingMinor),coins(value.outgoingMinor),value.count]))+'</details>'+
  actorSection('Покупки техники',actorRows(['Тик','Модель','Стоимость','Событие и команда','Проводки'],
   f.vehicles.map(v=>[v.tick,actorCell(v.modelId),coins(v.priceMinor),v.eventSequence?actorJournal('events','#'+v.eventSequence+' · '+esc(v.commandId),v.commandId,v.tick):'—',
    v.entries.map(e=>'№ '+e.ordinal+' · '+entityId(e.debitAccount)+' → '+entityId(e.creditAccount)).join('<br>')||'—'])))+
  actorSection('Последние проводки',actorRows(['Тик','Назначение','Сумма','Контрагент','Строка ledger.jsonl'],
   f.recent.map(r=>[r.tick,actorCell(r.reason),(r.incoming?'+':'−')+coins(r.amountMinor),actorCell(r.counterpartyKind)+' #'+r.counterparty,r.ordinal])));
}

function actorProduction(d){
 const xp=Object.entries(d.industryXp??{}).map(([id,n])=>[actorCell(id),n]);
 return actorSection('Цехи на выбранном тике',actorRows(['Цех','Уровень','Рецепт','Рабочих','Состояние','Партий'],
  (d.enterprises??[]).map(e=>[entityId(e.id),e.level,actorCell(e.recipeId),e.staff,actorCell(reasonLabels[e.reasonCode]??e.reasonCode),e.completedBatches])))+
  actorSection('Причины по тикам',d.units===null?'<p>Точная длительность доступна в новой обычной и подробной записи.</p>':
   '<p>Состояния после '+d.observedTicks+' завершённых тиков. Прогресс определяется по работе и завершению партий между соседними замерами.</p>'+
   actorRows(['Единица','Первый тик','Последний тик','Тиков с прогрессом','Состояние · тики'],d.units.map(u=>[
    actorCell(u.kind)+' #'+u.id,u.firstTick,u.lastTick,u.advancedTicks,
    Object.entries(u.ticksByReason).sort((a,b)=>b[1]-a[1]).map(([code,n])=>actorCell(reasonLabels[code]??code)+' · '+n).join('<br>')])) )+
  actorSection('Промышленный опыт',d.industryXp==null?'<p>История начислений XP отсутствует.</p>':actorRows(['Отрасль','XP'],xp))+
  actorSection('Заявка на расширение',actorRows(['Здание','Уровень','Стоимость работ','Срок, тики','Материалы','Земля в плане','Ограничения Core'],
   (d.expansionQuotes??[]).map(q=>[entityId(q.building),q.currentLevel+' → '+q.targetLevel,coins(q.priceMinor),q.ticks,
    q.materials.map(m=>actorCell(m.itemId)+' × '+m.quantity).join(', ')||'—',
    q.land.map(p=>'#'+entityId(p.plot)+(p.owner?' · участник '+entityId(p.owner):' · свободна')).join('<br>'),
    q.blockers.map(actorCell).join('<br>')||'—'])))+
  actorJournal('candidate-trace','Проверки расширения','ExpandEnterprise');
}

function actorLabor(d){
 const vacancies=new Map((d.fundedOffers??[]).map(o=>[entityId(o.group),o.vacancies]));
 return '<p>Заняты '+d.labor.employed+' из '+d.labor.capacity+' мест по вместимости. Доступные вакансии по расчёту Core · '+actorCell(d.labor.fundedVacancies)+'.</p>'+
  actorRows(['Группа','Роль','Работники','Вместимость','Вакансии','Ставка','Последняя оценка группы'],
   d.groups.map(g=>[entityId(g.id),actorCell(g.role),g.headcount,g.capacity,d.fundedOffers==null?'—':vacancies.get(entityId(g.id))??0,
    coins(g.wageMinor),actorCell(reasonLabels[g.readinessReason]??g.readinessReason)+' · t'+g.assessedAtTick]))+
  actorSection('Изменения штата по группам',d.laborHistory==null?'<p>История занятости отсутствует.</p>':
   '<p>Приход и уход рассчитаны по изменению численности между соседними тиками. Момент создания и исчезновения группы в оценку текучести не входит.</p>'+
   actorRows(['Группа','От тика','До тика','Рост штата','Сокращение','Чел. × тики','Мест × тики'],
    d.laborHistory.map(g=>[g.group,g.firstTick,g.lastTick,g.added,g.released,g.staffedTicks,g.capacityTicks])));
}

function actorStrategy(d){
 const s=d.decisions,m=s.model;
 const model=m?actorSection('Модель · '+actorCell(s.provider),table(['Запросы','Ответы API','Валидные ответы','Применённые решения','Принято команд','Отклонено','Fallback','Задержка p50 / p95, мс','Вход / выход, токены'],
  [[m.requests,m.apiSuccesses,m.validIntents,m.appliedDecisions,m.acceptedCommands,m.rejectedCommands,m.fallbacks,
   actorCell(m.latency.p50Milliseconds)+' / '+actorCell(m.latency.p95Milliseconds),actorCell(m.promptTokens.total)+' / '+actorCell(m.completionTokens.total)]])):'';
 return '<div class="toolbar">'+actorJournal('decisions','Журнал решений')+actorJournal('candidate-trace','Альтернативы и ограничения')+'</div>'+
  model+'<p>Личная занятость по agents.csv · '+s.activity.busy+' из '+s.activity.ticks+' записанных тиков. Цель сохраняется между решениями.</p>'+
  actorSection('Время по сохранённой цели',actorRows(['Цель','Тиков'],Object.entries(s.goalTicks).sort((a,b)=>b[1]-a[1]).map(([goal,n])=>[actorCell(goal),n])))+
  actorSection('Решения в границах расширенной записи',actorRows(['Тик','Цель','Причина','Команды','Источник'],s.recent.map(r=>[
   r.tick,actorCell(r.goal),actorCell(r.reason),r.commandIds.map(c=>actorJournal('events',esc(c),c)).join(' '),
   actorCell(r.modelTrace?.resolution??'Алгоритм')])))+
  (s.trace?'<p>Интервал t'+s.trace.from+'–'+s.trace.to+' · по лимиту пропущено строк '+s.trace.omittedRows+'.</p>':'');
}

function actorTrade(d){
 return actorSection('Переговоры',actorRows(['Диалог','Статус','Версия','Товар','Предложено','Цена за ед.','Договор'],d.negotiations.map(n=>[
  n.id,actorCell(n.status),n.current.version,actorCell(n.current.terms.itemId),n.current.terms.quantity,coins(n.current.terms.unitPriceMinor),actorCell(n.contractId)])))+
  actorSection('Поставки',actorRows(['Договор','Поставщик','Покупатель','Товар','Заказано','Доставлено','Оплачено','Статус','Срок'],d.contracts.map(c=>[
   c.id,actorCell(entityId(c.supplier)),actorCell(entityId(c.buyer)??'Столица'),actorCell(c.itemId),c.quantity,c.deliveredQuantity,coins(c.paidMinor),actorCell(c.status),c.deadlineTick])))+
  actorSection('Оплаченные сделки по контрагентам',actorRows(['Поставщик','Покупатель','Товар','Количество','Оплачено','Договоров / сделок'],
   (d.transport?.payments??[]).map(r=>[actorCell(r.seller),actorCell(r.buyer??'Столица'),actorCell(r.item),r.quantity,coins(r.paidMinor),r.settlements])));
}

function actorLogistics(d){
 const t=d.transport;
 if(!t)return '<p>Сведения о перевозках отсутствуют.</p>';
 return actorSection('Автоматические перевозки',actorRows(['Объект','Уровень','Состояние','Завершено рейсов'],
  t.systems.map(s=>[entityId(s.id),actorCell(s.level),actorCell(s.reasonCode),actorCell(s.completedTrips)])))+
  actorSection('Заказы на перевозку',actorRows(['Заказ','Заказчик','Перевозчик','Транспорт','Товар','Расчётное расстояние','Статус','Оплачено'],
   t.services.map(o=>[o.id,entityId(o.customer),entityId(o.carrier),o.quote.terms.vehicleId,actorCell(o.quote.terms.itemId),
    o.quote.loadedDistance,actorCell(o.state),coins(o.paidMinor)])))+
  actorSection('Участие в дорожных работах',actorRows(['Тик','Клетка','Уровень','Транспорт','Сумма по записи'],
   (t.roadWork??[]).map(w=>[w.tick,actorCell(w.cell.x+', '+w.cell.z),w.level,w.vehicleId,coins(w.priceMinor)])));
}

function paintActor(tab){
 const d=actorEvidence;
 const panels={overview:actorAssets,finance:actorFinance,production:actorProduction,labor:actorLabor,
  strategy:actorStrategy,logistics:actorLogistics,trade:actorTrade,model:()=>''};
 const actor=actorId,key=attemptKey(),target=$('actor-content');
 target.innerHTML='<div class="actor-time-chart"></div>'+panels[tab](d);
 const refresh=mountTimeChart(target.firstElementChild,[['Динамика',actorTimeMetrics[tab]]],{
  actor,visible:()=>detailTab==='npc'&&actor===actorId&&key===attemptKey()&&!$('actor-tick').value
 });
 refresh().catch(alertError);
 $('actor-card').querySelectorAll('[data-actor-tab]').forEach(button=>button.classList.toggle('active',button.dataset.actorTab===tab));
}

async function compareActor(other){
 const target=$('actor-comparison'),key=attemptKey(),actor=actorId;
 if(!other){target.replaceChildren();return;}
 const d=actorEvidence,p=await api(query('/api/actor',{...attemptParams(),actor:other}));
 if(key!==attemptKey()||actor!==actorId||$('actor-compare')?.value!==other)return;
 if(!p.available||p.tick!==d.tick){target.textContent='Сопоставимого итогового состояния нет.';return;}
 target.innerHTML=table(['Итог t'+d.tick,'Участник '+actor,'Участник '+other],[
  ['Личный счёт',coins(d.account.balanceMinor),coins(p.account.balanceMinor)],
  ['Оценка капитала',coins(d.publicCapital),coins(p.publicCapital)],
  ['Занятые',d.labor.employed,p.labor.employed],['Вакансии',actorCell(d.labor.fundedVacancies),actorCell(p.labor.fundedVacancies)],
  ['Цехи',d.enterprises.length,p.enterprises.length],['Машины',d.vehicles.length,p.vehicles.length]
 ]);
}

async function actorHistory(value){
 if(!value){paintActor('overview');return;}
 const actor=actorId,selection=attemptKey(),tick=Number(value);
 const data=await api(query('/api/world',{...attemptParams(),tick,checkpoint:true}));
 if(actor!==actorId||selection!==attemptKey()||$('actor-tick')?.value!==value)return;
 const person=data.actors.find(p=>entityId(p.id)===actor),proof=data.checkpointEvidence;
 if(!person)throw Error('На этом тике нет участника');
 const owned=rows=>rows?.filter(r=>entityId(r.ownerId)===actor);
 const capital=proof?.capitals.find(p=>entityId(p.id)===actor)?.capital;
 const profile=data.economy?.participants.find(p=>entityId(p.actor)===actor);
 $('actor-content').innerHTML='<p class="mono">t'+data.tick+' · '+esc(data.stateHash)+'</p>'+actorAssets({
  account:proof?.accounts.find(a=>entityId(a.id)===entityId(person.accountId))??{balanceMinor:person.cashMinor},
  capital,publicCapital:profile?.capitalMinor,inventories:owned(proof?.inventories)??[person.inventory],
  plots:owned(proof?.plots),buildings:owned(proof?.buildings),equipment:owned(proof?.equipment),
  vehicles:proof?.vehicles?.filter(v=>entityId(v.owner)===actor)
 })+(proof?'':'<p>У записанного кадра есть только рюкзак участника. Состав имущества доступен из контрольной точки.</p>');
}

$('npc-report').addEventListener('click',e=>{const b=e.target.closest('[data-actor-card]');if(b)openActor(b.dataset.actorCard).catch(alertError);});
$('actor-card').addEventListener('click',e=>{
 const button=e.target.closest('button');
 if(!button)return;
 if(button.hasAttribute('data-close-actor')){actorId=null;actorRequest++;$('actor-card').hidden=true;}
 if(button.dataset.actorTab){$('actor-tick').value='';paintActor(button.dataset.actorTab);}
 if(button.dataset.actorJournal)openActorJournal(actorId,button.dataset.actorJournal,button.dataset.search,button.dataset.tick).catch(alertError);
});
$('actor-card').addEventListener('change',e=>{
 if(e.target.id==='actor-compare')compareActor(e.target.value).catch(alertError);
 if(e.target.id==='actor-tick')actorHistory(e.target.value).catch(alertError);
});
