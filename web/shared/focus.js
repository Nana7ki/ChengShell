import {on,send,create,icon} from './bridge.js'

// The host owns the deadline. This clock just interpolates the most recent
// snapshot, including when the view was hidden for part of a session.
let state,received,tick
function refresh(){
 clearTimeout(tick)
 if(!state)return
 const {phase,minutes,remainingMs}=state
 const running=phase==='Running',paused=phase==='Paused',finished=phase==='Finished'
 const left=Math.max(0,remainingMs-(running?performance.now()-received:0))
 const seconds=Math.ceil(left/1000)
 const pad=n=>String(n).padStart(2,'0')
 const value=pad(Math.floor(seconds/60))+':'+pad(seconds%60)
 for(const el of document.querySelectorAll('.focusTimer')){
  if(el.dataset.phase!==phase||el.dataset.minutes!==String(minutes)){
   el.dataset.phase=phase;el.dataset.minutes=minutes
   const start=el.querySelector('.timerActions .primary')
   start.textContent=running?'暂停':paused?'继续':finished?'再来':'开始'
   start.dataset.action=running?'pause':'start'
   start.disabled=false
   el.querySelectorAll('button[data-minutes]').forEach(b=>{
    b.ariaPressed=String(Number(b.dataset.minutes)===minutes)
    b.disabled=running
   })
   el.querySelector('[data-action=reset]').disabled=phase==='Ready'
   el.querySelector('.timerLabel').textContent=running?'专注中':paused?'已暂停':finished?'专注完成':'专注计时'
  }
  el.querySelector('output').textContent=value
  el.querySelector('.timerArc').style.strokeDashoffset=100*(1-left/(minutes*60000))
 }
 const badge=document.querySelector('#focusRemaining')
 if(badge){
  badge.hidden=!running&&!finished
  badge.dataset.phase=phase
  badge.textContent=finished?'专注完成':running?'专注 '+value:''
  badge.title=finished?minutes+' 分钟专注完成 · 点击查看':'管理专注计时'
 }
 if(running&&left>0)tick=setTimeout(refresh,(left%1000||1000)+8)
}
on('focusState',v=>{state=v;received=performance.now();refresh()})
on('show',refresh)
export function mountTimer(panel){
 panel.classList.add('focusTimer')
 const face=create('div','timerFace'),actions=create('div','timerActions')
 const ring=icon('M12 3a9 9 0 1 0 .01 0',21)
 const arc=ring.firstChild.cloneNode()
 arc.setAttribute('class','timerArc');arc.setAttribute('pathLength','100')
 ring.append(arc)
 face.append(ring,create('strong','timerLabel','专注计时'),create('output','','—'))
 for(const minutes of [15,25,45]){
  const b=create('button','',minutes+' 分')
  b.dataset.minutes=minutes
  b.onclick=()=>send('focusTimer',{action:'select',minutes})
  actions.append(b)
 }
 for(const action of ['start','reset']){
  const b=create('button',action==='start'?'primary':'',action==='start'?'开始':'重置')
  b.dataset.action=action;b.disabled=true
  b.onclick=()=>send('focusTimer',{action:b.dataset.action})
  actions.append(b)
 }
 panel.append(face,actions)
 refresh()
}
