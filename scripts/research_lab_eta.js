'use strict';
// Прогноз очереди только для серии с известным темпом и доступными слотами.
// Активные миры завершаются параллельно, следующий ждёт ближайший свободный слот.
function seriesEta(series,queue=state){
 const rows=queue.series.filter(s=>!s.archived);
 const active=rows.flatMap(s=>s.jobs.filter(j=>j.status==='running'));
 const queued=rows.flatMap(s=>s.jobs.filter(j=>j.status==='queued').map(j=>({s,j})));
 const last=queued.findLastIndex(x=>x.s.id===series.id);
 if(!active.length||last>=0&&queue.paused||series.jobs.some(j=>j.status==='paused'))return null;
 const slots=[],baseline=[];
 let finish=0;
 for(const j of active){
  const p=j.progress;
  if(!p||!Number.isFinite(p.estimatedRemainingSeconds)||p.estimatedRemainingSeconds<0||
     !(Date.now()-Date.parse(p.heartbeatAt)<=6000)||p.status==='paused'||p.stalledSeconds>=5)return null;
  const left=p.estimatedRemainingSeconds;
  slots.push(left);
  if(series.jobs.includes(j)){
   finish=Math.max(finish,left);
   if(!p.startTick&&p.activeSeconds>0)baseline.push(p.activeSeconds+left);
  }
 }
 if(last<0)return finish||null;
 if(!baseline.length||queued.slice(0,last+1).some(x=>x.s.id!==series.id))return null;
 baseline.sort((a,b)=>a-b);
 const duration=baseline[Math.floor(baseline.length/2)];
 const capacity=Math.min(queue.resources?.limits?.worlds??1,active.length);
 if(!capacity)return null;
 slots.sort((a,b)=>a-b);
 slots.splice(0,slots.length-capacity);
 for(let i=0;i<=last;i++){
  const k=slots.indexOf(Math.min(...slots));
  slots[k]+=duration;
  finish=Math.max(finish,slots[k]);
 }
 return finish;
}
function etaText(p){
 if(p?.status==='paused')return 'пауза';
 if(p?.status==='exporting')return 'идёт финальная запись';
 if(!p||p.version!==3)return 'нет интервальных данных';
 if(['failed','cancelled','completed'].includes(p.status))return labels[p.status];
 if(Date.now()-Date.parse(p.heartbeatAt)>6000)return 'нет свежих данных';
 if(p.stalledSeconds>=5)return 'нет продвижения';
 if(!Number.isFinite(p.estimatedRemainingSeconds)||p.estimatedRemainingSeconds<0)return 'Уточнение прогноза';
 const left=p.estimatedRemainingSeconds;
 return '≈ '+durationText(left);
}
