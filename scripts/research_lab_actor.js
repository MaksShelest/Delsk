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

function renderHealth(health){
 if(!health)return '';
 const list=rows=>rows.length?'<ul>'+rows.map(line=>'<li>'+esc(line)+'</li>').join('')+'</ul>':'';
 const detail=(label,rows)=>rows.length?'<details><summary>'+label+' · '+rows.length+'</summary>'+list(rows)+'</details>':'';
 const color={risk:'--bad',warning:'--accent',limited:'--muted',complete:'--text'}[health.quality]||'--text';
 return '<section id="simulation-health" aria-labelledby="health-title"><h3 id="health-title">Состояние симуляции</h3>'+
  '<strong style="color:var('+color+')">'+esc(health.title)+'</strong>'+list(health.alerts)+list(health.limits)+
  (health.overview?'<p>'+esc(health.overview)+'</p>':'')+detail('Самые долгие задержки и взаимные ожидания',health.delays)+
  detail('Незавершённые маршруты',health.routes)+detail('Простои и заполнение накопителей',health.downtime)+
  detail('Условия расширения',health.expansion)+'<p>'+esc(health.note)+'</p></section>';
}

const controllerNames={'utility-economy-v2':'Алгоритмический V1 · классический',
 'utility-modular-v3':'Алгоритмический V1 · классический','entrepreneur-v2':'Алгоритмический V2 · E6.3',
 'entrepreneur-v2-planning-631':'Алгоритмический V2 · планирование E6.3.1',
 'entrepreneur-v2-recovery-6311':'Алгоритмический V2 · коррекция E6.3.1.1',
 'hybrid-plan-v1':'Гибридный V1 · с языковой моделью'};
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
  (data.controller?'<p>'+esc(controllerNames[data.controller]??data.controller)+'</p>':'')+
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
 const rows=(d.enterprises??[]).flatMap(e=>{
  const lines=e.workshops?.length?e.workshops:[e];
  const output=lines.map(w=>{
   const staff=d.recipeStaff?.[w.recipeId];
   return [entityId(e.id),e.level,entityId(w.id),actorCell(w.recipeId),w.staff,actorCell(staff?.minimum),actorCell(staff?.full),
    actorCell(reasonLabels[w.reasonCode]??w.reasonCode),w.completedBatches];
  });
  if(lines.length>1)output.push([entityId(e.id),e.level,'Итого','',lines.reduce((n,w)=>n+w.staff,0),'','','',lines.reduce((n,w)=>n+w.completedBatches,0)]);
  return output;
 });
 return actorSection('Цехи на выбранном тике',actorRows(['Цех','Уровень','Линия','Рецепт','Рабочих','Минимум','Полный штат','Состояние','Партий'],rows))+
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
  actorRows(['Группа','Роль','Работники','Вместимость','Вакансии','Ставка за 100 тиков','Последняя оценка группы'],
   d.groups.map(g=>[entityId(g.id),actorCell(g.role),g.headcount,g.capacity,d.fundedOffers==null?'—':vacancies.get(entityId(g.id))??0,
    coins(g.wagePer100Minor??g.wageMinor*100),actorCell(reasonLabels[g.readinessReason]??g.readinessReason)+' · t'+g.assessedAtTick]))+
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
 return '<div class="actor-decision-history"></div><div class="toolbar">'+actorJournal('candidate-trace','Расширенный журнал альтернатив')+'</div>'+
  model+'<p>Личная занятость по agents.csv · '+s.activity.busy+' из '+s.activity.ticks+' записанных тиков. Цель сохраняется между решениями.</p>'+
  actorSection('Время по сохранённой цели',actorRows(['Цель','Тиков'],Object.entries(s.goalTicks).sort((a,b)=>b[1]-a[1]).map(([goal,n])=>[actorCell(goal),n])));
}

const decisionStages={Algorithmic:'Алгоритм',Requested:'Запрос модели зарегистрирован',
 ReplyObserved:'Ответ замечен контроллером',ModelResolved:'Рекомендация выбрана',FallbackResolved:'Рекомендация отклонена · fallback'};
const decisionStops={HttpTimeout:'Истёк таймаут HTTP',DecisionExpired:'Рекомендация просрочена',DecisionDeadline:'Ответ просрочен',
 ApplyTickMissed:'Срок применения истёк',Cancelled:'Запрос отменён',SessionRestored:'Запрос отменён при восстановлении',
 UserFallback:'Запрос отменён пользователем',QueueFull:'Очередь заполнена',ElectionBoundary:'Запрос отменён перед голосованием'};

function decisionDetails(row){
 const model=row.model,info=model?.evidence,timing=model?.adviceTiming;
 const facts=(fields)=>'<dl class="review-facts">'+fields.filter(([,v])=>v!=null&&v!=='').map(([k,v])=>'<dt>'+esc(k)+'</dt><dd>'+esc(v)+'</dd>').join('')+'</dl>';
 const commands=row.commands.map((command,i)=>[esc(command.id),esc(row.actionDetails[i]?.kind),
  esc(command.result?.status==='Accepted'?'Принята':command.result?.status==='Rejected'?'Отклонена':'Результат отсутствует'),
  esc(command.result?.reason),command.result?actorJournal('events','Событие #'+command.result.sequence,command.id,command.result.tick):'—']);
 let modelHtml='';
 if(model){
  const sent=model.transport.filter(r=>r.sentAt),responses=model.transport.filter(r=>r.reply);
  const transport=responses.at(-1),selectedName=model.model||sent.at(-1)?.model||transport?.reply?.model;
  const text=(label,value)=>value==null?'':'<section><h4>'+label+'</h4><button type="button" class="quiet" data-decision-copy>Копировать</button><pre>'+esc(value)+'</pre></section>';
  modelHtml='<button type="button" class="quiet" data-linked-decision="'+esc(model.decisionId)+'">Все записи этого запроса</button>'+facts([
   ['ID запроса',model.decisionId],['Модель',selectedName],['Тик регистрации',model.requestedTick],['Тик применения по протоколу',model.applyTick],
   ['Срок действия, тик',model.expiresTick],['Тик наблюдения ответа',timing?.replyObservedTick],
   ['Отправка HTTP',sent.map(r=>samaraClock(r.sentAt)).join(', ')],['Результат транспорта',transport?.observedAt?samaraClock(transport.observedAt):null],
   ['Ожидание в очереди, мс',timing?.queueMilliseconds],['Задержка HTTP, мс',transport?.reply?.latencyMilliseconds??model.latencyMilliseconds],
   ['Токены входа / выхода',(model.promptTokens??transport?.reply?.promptTokens??'—')+' / '+(model.completionTokens??transport?.reply?.completionTokens??'—')],
   ['Ответ API',info?.apiOutcome??transport?.reply?.outcome],['Проверка формата',info?.parsed===true?'Валиден':info?.parsed===false?'Ошибка формата':null],
   ['Предложенная цель',model.proposedGoal],['Алгоритмическая альтернатива',info?.baselineGoal],
   ['Совпадение с алгоритмом',info?.sameAsBaseline===true?'Да':info?.sameAsBaseline===false?'Нет':null],
   ['Причина результата',model.reasonCode],['Краткое объяснение модели',model.explanation]
  ])+actorSection('Варианты для модели',actorRows(['ID','Цель','Оценка'],model.options.map(o=>[esc(o.id),esc(o.goal),esc(o.utility)])))+
  '<div class="decision-transcript">'+text(sent.length||model.response!=null?'Текст запроса':'Подготовленный текст запроса',model.prompt)+
  text('Ответ модели',model.response)+'</div>';
 }
 return facts([['Тик',row.tick],['Участник',actorId],['Выбранная цель',row.goal],['Основание контроллера',row.reason]])+
  (row.business?actorSection('Оценка предпринимателя V2',facts([
   ['Стратегия',row.business.strategy],['Пересмотр',row.business.review],['Предприятие',row.business.plant],
   ['Линия',row.business.workshop],['Ограничение',row.business.constraint],['Товар',row.business.item],
   ['Необходимо',row.business.need],['Доступно',row.business.available],['Простой, тики',row.business.stalled],
   ['Затраты, мон.',coins(row.business.cost)],['Ожидаемый эффект до затрат, мон.',coins(row.business.benefit)],
   ['Риск, %',row.business.riskPercent],['Вариантов',row.business.options],['Следующая проверка',row.business.reviewAt],
   ['Исключено',row.business.excluded.join(' · ')]])):'')+
  (commands.length?actorSection('Команды и результат Core',table(['ID','Действие','Результат','Причина','События'],commands)):'')+
  (row.alternatives?.length?actorSection('Оценки алгоритма',table(['Цель','Причина','Балл','Шагов'],row.alternatives.map(a=>[esc(a.goal),esc(a.reason),esc(a.score),esc(a.steps)]))):'')+
  (row.candidateTrace?.length?actorSection('Проверки кандидатов в этом тике',table(['Этап','Цель','Причина','Балл'],row.candidateTrace.map(a=>[esc(a.stage),esc(a.goal),esc(a.reason),esc(a.score)]))):'')+
  (row.actionDetails.length?'<details><summary>Параметры выбранных действий</summary><pre>'+esc(JSON.stringify(row.actionDetails,null,2))+'</pre></details>':'')+modelHtml;
}

function mountDecisionHistory(container, actor, key){
 container.innerHTML='<h3>Хронология решений</h3><form class="toolbar decision-filters">'+
  '<label>От тика<input name="first" type="number" min="0" max="1000000" placeholder="0"></label>'+
  '<label>До тика<input name="last" type="number" min="0" max="1000000" placeholder="Итог"></label>'+
  '<label>Источник и результат<select name="mode"><option value="">Все записи</option><option value="algorithmic">Алгоритм</option><option value="model">Модель</option><option value="selected">Выбранные рекомендации</option><option value="applied">Рекомендации с принятой командой</option><option value="errors">Ошибки и fallback</option></select></label>'+
  '<label>Найти<input name="search" type="search" maxlength="200" placeholder="Цель, запрос или команда"></label>'+
  '<button type="submit" class="quiet">Применить</button></form>'+
  '<p class="muted" role="status"></p><div class="decision-rows"></div><div class="toolbar"><button type="button" class="quiet" data-decision-page="back">Назад</button><button type="button" class="quiet" data-decision-page="next">Далее</button></div>';
 const form=container.querySelector('form'),status=container.querySelector('[role=status]'),list=container.querySelector('.decision-rows');
 const back=container.querySelector('[data-decision-page=back]'),next=container.querySelector('[data-decision-page=next]');
 const active=()=>container.isConnected&&actor===actorId&&key===attemptKey();
 let filters={},pages=[0],page=0,nextCursor=0,sequence=0;
 async function load(){
  const issued=++sequence;
  back.disabled=next.disabled=true;
  list.replaceChildren();status.textContent='Загрузка решений…';
  const result=await api(query('/api/decisions',{...attemptParams(),actor,...filters,cursor:pages[page]}));
  if(issued!==sequence||!active())return;
  nextCursor=result.nextCursor;
  back.disabled=!page;next.disabled=!result.hasMore;
  status.textContent=(result.source?'Только зарегистрированные решения · страница '+(page+1):'Журнал решений для этой попытки отсутствует')+
   (result.trace?.omittedRows?' · в расширенной записи пропущено строк '+result.trace.omittedRows:'')+
   (result.source&&!result.rows.length?' · в этом участке журнала нет совпадений':'');
  list.innerHTML=result.rows.map(row=>'<details class="journal-row" data-decision-offset="'+row.offset+'"><summary>'+
    '<strong>t'+esc(row.tick)+'</strong> · '+esc((row.stage==='FallbackResolved'?decisionStops[row.modelReason]:null)??decisionStages[row.stage]??row.stage)+' · '+esc(row.goal??row.modelReason??'')+
    (row.actions.length&&row.actions.join(', ')!==row.goal?' · '+esc(row.actions.join(', ')):'')+'</summary><div class="decision-details"></div></details>').join('');
 }
 form.onsubmit=e=>{
  e.preventDefault();
  filters=Object.fromEntries([...new FormData(form)].filter(([,v])=>v!==''));
  pages=[0];page=0;load().catch(alertError);
 };
 back.onclick=()=>{page--;load().catch(alertError);};
 next.onclick=()=>{pages[++page]=nextCursor;load().catch(alertError);};
 list.addEventListener('toggle',async e=>{
  const row=e.target,detail=row.querySelector?.('.decision-details');
  if(!row.open||!detail||detail.textContent)return;
  detail.textContent='Загрузка подробностей…';
  try{
   const data=await api(query('/api/decisions',{...attemptParams(),actor,cursor:row.dataset.decisionOffset,detail:true}));
   if(active()&&detail.isConnected){
    detail.innerHTML=decisionDetails(data);
    if(data.indexed){
     const save=document.createElement('button');
     save.className='quiet';
     save.textContent='Скачать решение с исходным наблюдением';
     const args={...attemptParams(),actor,cursor:row.dataset.decisionOffset};
     save.onclick=()=>download(query('/api/decision-export',args),'decision-'+actor+'-t'+data.tick+'.jsonl');
     detail.append(save);
    }
   }
  }catch(error){detail.textContent=error.message;}
 },true);
 container.addEventListener('click',e=>{
  const button=e.target.closest('[data-decision-copy]');
  if(button)copyText(button.nextElementSibling.textContent).catch(alertError);
  const linked=e.target.closest('[data-linked-decision]');
  if(linked){
   form.elements.search.value=linked.dataset.linkedDecision;
   form.elements.first.value=form.elements.last.value='';
   form.elements.mode.value='model';
   form.requestSubmit();
  }
 });
 load().catch(alertError);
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
 if(tab==='strategy')mountDecisionHistory(target.querySelector('.actor-decision-history'),actor,key);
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
