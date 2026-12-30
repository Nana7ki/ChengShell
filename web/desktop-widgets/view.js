import * as bridge from '../shared/bridge.js'
import {mount,syncTheme} from './sandbox.js'
import {workspace} from './workspace.js'
import {mountTimer} from '../shared/focus.js'
const {$,on,send,create,icon,ready,command}=bridge
let plugins=[],cfg,date={},track={},signature='',peaks=[],drag
const all=(s,f)=>document.querySelectorAll(s).forEach(f)
const menu=$('#widgetMenu')
const interactive='button,a,input,[data-interactive],iframe'
const measure=bridge.measure||(nodes=>nodes.map(n=>{
 const {x,y,width:w,height:h}=n.getBoundingClientRect()
 return [x,y,w,h,Math.min(parseFloat(getComputedStyle(n).borderTopLeftRadius)||0,w/2,h/2)]
}))
let lastBounds
function syncCanvasRegion(){
 if(drag)return
 const cards=[...document.querySelectorAll('article')].filter(n=>n.offsetWidth&&n.offsetHeight)
 const extra=menu.hidden?[]:[menu]
 const glass=measure([...cards,...extra])
 const controls=cfg?.widgetsLocked?cards.flatMap(card=>[...card.querySelectorAll(interactive)]):cards
 const visible=controls.filter(n=>n.offsetWidth&&n.offsetHeight)
 const hit=measure([...visible,...extra])
 const bounds=cfg?.widgetsLocked?measure([$('.pins')])[0]?.slice(0,4):null
 const key=JSON.stringify(bounds??[])
 if(key!==lastBounds){send('workspaceBounds',bounds??[]);lastBounds=key}
 if(bridge.syncRegion)bridge.syncRegion(hit,glass)
 else{
  // Older hosts only understand a single clip. Keep the complete backdrop.
  bridge.clip()
  send('region',{hit,glass})
 }
}
function closeMenu(){
 if(menu.hidden)return
 menu.hidden=true
 syncCanvasRegion()
}
function openMenu(x,y,entries){
 menu.replaceChildren()
 for(const [label,action] of entries||[
  [cfg.widgetsLocked?'解锁桌面组件':'锁定所有桌面组件',()=>send('settings',{key:'widgetsLocked',data:!cfg.widgetsLocked})],
  ['重置所有组件位置',()=>send('reset')],
  ['打开控制中心',()=>command('control')]
 ]){
  const b=create('button','',label)
  b.onclick=()=>{closeMenu();action()}
  menu.append(b)
 }
 menu.hidden=false
 menu.style.left=Math.max(0,Math.min(x,innerWidth-menu.offsetWidth))+'px'
 menu.style.top=Math.max(0,Math.min(y,innerHeight-menu.offsetHeight))+'px'
 syncCanvasRegion()
}
if(!bridge.syncRegion)menu.dataset.hit=''
document.addEventListener('pointerdown',e=>{if(!menu.contains(e.target))closeMenu()},true)
window.addEventListener('blur',closeMenu)
window.addEventListener('keydown',e=>{
 if(e.key==='Escape'&&!menu.hidden){e.stopImmediatePropagation();closeMenu()}
},true)

const calendars=new Map()
const pad=n=>String(n).padStart(2,'0')
function button(parent,label,action,title=label){
 const b=create('button','',label)
 b.title=title;b.ariaLabel=title;b.onclick=action;parent.append(b)
 return b
}
function renderMonth(panel,state,now){
 const first=state.month||new Date(now.getFullYear(),now.getMonth(),1)
 const y=first.getFullYear(),m=first.getMonth()
 panel.replaceChildren()
 const bar=create('div','monthBar'),grid=create('div','days')
 bar.append(create('strong','flex',y+' 年 '+(m+1)+' 月'))
 function change(delta){
  state.month=delta?new Date(y,m+delta,1):null
  renderMonth(panel,state,new Date())
  syncCanvasRegion()
 }
 button(bar,'‹',()=>change(-1),'上月')
 button(bar,'今天',()=>change(0))
 button(bar,'›',()=>change(1),'下月')
 for(const day of '一二三四五六日')grid.append(create('b','',day))
 const count=new Date(y,m+1,0).getDate()
 for(let i=1;i<=count;i++){
  const today=y===now.getFullYear()&&m===now.getMonth()&&i===now.getDate()
  const cell=create('span',today?'today':'',i)
  if(i===1)cell.style.gridColumnStart=(first.getDay()+6)%7+1
  grid.append(cell)
 }
 panel.append(bar,grid)
}
function clock(){
 const now=Date.now(),d=new Date(now)
 all('.calendar',el=>{
  const s=calendars.get(el.dataset.id),panel=el.lastChild
  el.querySelector('.stamp').textContent=(d.getMonth()+1)+'月'+d.getDate()+'日'
  el.querySelector('.weekday').textContent='周'+'日一二三四五六'[d.getDay()]
  if(s.page===1){
   if(panel.dataset.day!==d.toDateString()){
    renderMonth(panel,s,d)
    panel.dataset.day=d.toDateString()
   }
   return
  }
  if(s.page===2)return
  panel.querySelector('time').textContent=pad(d.getHours())+':'+pad(d.getMinutes())
  const seconds=panel.querySelector('.seconds'),value=pad(d.getSeconds())
  if(seconds.textContent!==value){
   seconds.textContent=value
   if(!document.body.classList.contains('sleep'))seconds.animate([{translate:'0 2px'},{}],{duration:240})
  }
  panel.querySelector('.lunar span').textContent=date.lunar?'农历  '+date.lunar:''
  panel.querySelector('.term').textContent=[date.term,date.festival].filter(Boolean).join(' · ')
 })
}
function calendar(el){
 const id=el.dataset.id
 if(!calendars.has(id))calendars.set(id,{page:0})
 const s=calendars.get(id)
 el.innerHTML='<div class="pageBar"><span class="stamp"></span><b class="weekday"></b></div>'
 const bar=el.firstChild
 function show(delta){
  s.page=(s.page+delta+3)%3
  tabs.forEach((b,i)=>b.ariaPressed=String(i===s.page))
  const panel=create('div','sheet')
  if(el.lastChild!==bar)el.lastChild.remove()
  el.append(panel)
  if(!s.page)panel.innerHTML='<div class="digits"><time></time><span class="seconds"></span></div><div class="lunar"><span></span><b class="term ell"></b></div>'
  if(s.page===2)mountTimer(panel)
  if(delta){
   clock();syncCanvasRegion()
   panel.animate([{opacity:0,transform:'translate3d('+Math.sign(delta)*12+'px,0,0)'},{opacity:1,transform:'translate3d(0,0,0)'}],{duration:180,easing:'ease-out'})
  }
 }
 button(bar,'‹',()=>show(-1),'上一页')
 const tabs=['时钟','月历','专注'].map((name,i)=>button(bar,name,()=>{if(i!==s.page)show(i-s.page)}))
 button(bar,'›',()=>show(1),'下一页')
 show(0)
 let last=-Infinity
 el.onwheel=e=>{
  e.preventDefault()
  const delta=Math.abs(e.deltaX)>Math.abs(e.deltaY)?e.deltaX:e.deltaY
  if(delta&&e.timeStamp-last>240)show(Math.sign(delta))
  last=e.timeStamp
 }
 // Touch swipes on controls also work when only buttons receive native hits.
 let start
 el.addEventListener('pointerdown',e=>{
  if(e.isPrimary&&e.button===0)start={id:e.pointerId,x:e.clientX,y:e.clientY,t:e.timeStamp}
 })
 el.addEventListener('pointerup',e=>{
  if(start?.id!==e.pointerId)return
  const dx=e.clientX-start.x,dy=e.clientY-start.y
  const swipe=Math.abs(dx)>=36&&Math.abs(dx)>2*Math.abs(dy)&&
   (e.pointerType!=='mouse'||e.timeStamp-start.t<350)
  start=null
  if(!swipe)return
  cancelDrag()
  show(dx<0?1:-1)
  const suppress=ev=>{ev.preventDefault();ev.stopImmediatePropagation()}
  el.addEventListener('click',suppress,{capture:true,once:true})
  setTimeout(()=>el.removeEventListener('click',suppress,true),0)
 })
}
function media(){
 all('.media',el=>{
  el.querySelector('h2').textContent=track.title||'暂无播放'
  el.querySelector('.artist').textContent=track.artist||(track.title?'':'等待播放器')
  el.classList.toggle('playing',!!track.playing)
  el.querySelector('.disc b').style.backgroundImage=track.cover?'url('+track.cover+')':'none'
  el.style.setProperty('--cover',track.color||'var(--cs-accent)')
  const actions=el.querySelector('.controls');actions.replaceChildren()
  for(const [cmd,title,path] of [['prev','上一曲','M5 5v14M19 5 8 12l11 7z'],['toggle','播放或暂停',track.playing?'M8 5v14M16 5v14':'M7 4v16l12-8z'],['next','下一曲','M19 5v14M5 5l11 7-11 7z']]){
   const b=create('button','');b.append(icon(path));b.title=title;b.disabled=!track.title;b.onclick=()=>send('media',cmd)
   actions.append(b)
  }
  if(!track.playing){
   peaks=[]
   el.querySelectorAll('.bars i').forEach(n=>n.style.removeProperty('transform'))
  }
 })
}
// Only if the normal nearest-free placement fails. Keep the largest common
// scale which fits all rows between the bars. Never write projected positions.
function compact(cards,gap){
 const sorted=cards.map(el=>({el,w:el.offsetWidth,h:el.offsetHeight,x:el.offsetLeft}))
  .sort((a,b)=>b.h-a.h)
 let best=0,layout
 for(let cols=1;cols<=sorted.length;cols++){
  const rows=[]
  let height=0,scale=1
  for(let i=0;i<sorted.length;i+=cols){
   const row=sorted.slice(i,i+cols)
   height+=row[0].h
   scale=Math.min(scale,(innerWidth-16-gap*(row.length-1))/row.reduce((sum,c)=>sum+c.w,0))
   rows.push(row)
  }
  scale=Math.min(scale,(innerHeight-126-gap*(rows.length-1))/height)
  if(scale>best){best=scale;layout=rows}
 }
 if(!layout)return
 let y=42
 for(const row of layout){
  const height=row[0].h*best
  let x=8
  for(const {el,w} of row.sort((a,b)=>a.x-b.x)){
   Object.assign(el.style,{left:x+'px',top:y+'px',scale:String(best),transformOrigin:'top left'})
   x+=w*best+gap
  }
  y+=height+gap
 }
}
function place(el,x,y){
 el.style.left=Math.max(0,Math.min(innerWidth-el.offsetWidth,Math.round(x/8)*8))+'px'
 el.style.top=Math.max(40,Math.min(innerHeight-el.offsetHeight-82,Math.round(y/8)*8))+'px'
}
// Project stored coordinates into this viewport. Never persist a transient reflow.
function fitCards(){
 const occupied=[],gap=12
 const cards=[...document.querySelectorAll('article')]
 const manual=el=>!!cfg.positions?.[el.dataset.id]
 cards.sort((a,b)=>Number(manual(b))-Number(manual(a)))
 for(const el of cards){
  const x0=el.offsetLeft,y0=el.offsetTop,w=el.offsetWidth,h=el.offsetHeight
  const xMax=innerWidth-w,yMax=innerHeight-82-h
  const preferredX=!manual(el)&&x0===xMax?Math.max(0,xMax-56):x0
  const fits=(x,y)=>x>=0&&y>=40&&x<=xMax&&y<=yMax&&occupied.every(r=>
   x+w+gap<=r.x||y+h+gap<=r.y||x>=r.right+gap||y>=r.bottom+gap)
  let x=preferredX,y=y0
  if(x!==x0)el.style.left=x+'px'
  if(!fits(x,y)){
   const xs=[x0,0,xMax],ys=[y0,40,yMax]
   for(const r of occupied){
    xs.push(r.x-w-gap,r.right+gap)
    ys.push(r.y-h-gap,r.bottom+gap)
   }
   let best=Infinity
   for(const a of xs)for(const b of ys){
    const cost=(a-x0)**2+(b-y0)**2
    if(cost<best&&fits(a,b)){x=a;y=b;best=cost}
   }
   if(!Number.isFinite(best))return compact(cards,gap)
   el.style.left=x+'px';el.style.top=y+'px'
  }
  occupied.push({x,y,right:x+w,bottom:y+h})
 }
}
function draw(){
 if(!cfg)return
 const key=JSON.stringify([plugins,cfg.plugins,cfg.disabled,cfg.positions,innerWidth,innerHeight])
 if(signature===key)return
 cancelDrag();closeMenu()
 signature=key
 $('main').replaceChildren()
 for(const p of plugins){
  const w=p.widget
  if(!cfg.plugins||cfg.disabled?.includes(p.id)||!w)continue
  const custom=p.mode==='custom_html'||w.mode==='custom_html'||w.kind==='custom_html'
  const el=create('article','glass '+(custom?'custom_html':w.kind))
  el.dataset.id=p.id
  if(!bridge.syncRegion)el.dataset.hit=''
  el.style.width=w.width+'px';el.style.height=w.height+'px'
  $('main').append(el)
  const pos=cfg.positions?.[p.id]||w;place(el,pos.x,pos.y)
  if(custom)mount(el,p,syncCanvasRegion)
  else if(w.kind==='calendar')calendar(el)
  else if(w.kind==='media'){
   el.innerHTML='<div class="turntable"><div class="disc"><b></b></div><div class="arm"></div></div><div><h2 class="ell"></h2><div class="ell artist"></div><div class="row controls"></div></div><div class="bars"></div>'
   for(let i=0;i<48;i++){
    const bar=create('i','')
    bar.style.setProperty('--phase',(-i*.27)+'s')
    el.querySelector('.bars').append(bar)
   }
  }else if(w.kind==='pins'){
   workspace(el,p,cfg.workspace||[],openMenu,syncCanvasRegion)
  }else if(w.kind==='text')el.append(create('h2','',p.name),create('p','',w.text))
  el.oncontextmenu=e=>openMenu(e.clientX,e.clientY)
  el.onpointerdown=e=>{
   if(cfg?.widgetsLocked||drag||!e.isPrimary||e.button!==0||e.target.closest(interactive))return
   el.setPointerCapture(e.pointerId)
   drag={el,id:e.pointerId,x:e.clientX,y:e.clientY,left:el.offsetLeft,top:el.offsetTop}
  }
  el.onpointermove=e=>{
   if(drag?.el!==el||drag.id!==e.pointerId)return
   el.style.translate=(e.clientX-drag.x)+'px '+(e.clientY-drag.y)+'px'
  }
  el.onpointerup=e=>{
   if(drag?.el!==el||drag.id!==e.pointerId)return
   const {left,top,x,y}=drag
   cancelDrag()
   if(!cfg.widgetsLocked&&(x!==e.clientX||y!==e.clientY)){
    place(el,left+e.clientX-x,top+e.clientY-y)
    send('move',{id:p.id,x:el.offsetLeft,y:el.offsetTop})
   }
   syncCanvasRegion()
  }
  el.onlostpointercapture=el.onpointercancel=e=>{
   if(drag?.el===el&&drag.id===e.pointerId){cancelDrag();syncCanvasRegion()}
  }
 }
 fitCards()
 clock();media();syncCanvasRegion()
 return true
}
function cancelDrag(){
 if(!drag)return
 const {el,id}=drag
 drag=null
 el.style.translate=''
 if(el.hasPointerCapture(id))el.releasePointerCapture(id)
}
on('style',v=>{
 const changed=cfg?.widgetsLocked!==v.config.widgetsLocked
 const links=JSON.stringify(cfg?.workspace)!==JSON.stringify(v.config.workspace)
 cfg=v.config
 document.body.classList.toggle('locked',!!cfg.widgetsLocked)
 if(changed){cancelDrag();closeMenu()}
 const redrawn=draw()
 if(links&&!redrawn){
  closeMenu()
  all('.pins',el=>workspace(el,plugins.find(p=>p.id===el.dataset.id),cfg.workspace||[],openMenu,syncCanvasRegion))
 }
 if(changed||links)syncCanvasRegion()
 syncTheme()
})
on('plugins',v=>{plugins=v;draw();queueMicrotask(syncCanvasRegion)})
on('date',v=>{date=v;clock()})
on('track',v=>{track=v||{};media()})
on('peak',v=>{
 if(!track.playing)return
 peaks.unshift(Math.min(1,Math.max(0,Number(v)||0)));peaks.length=Math.min(24,peaks.length)
 all('.bars',bar=>Array.from(bar.children).forEach((el,i)=>{
  const distance=Math.floor(Math.abs(i-(bar.children.length-1)/2))
  const energy=.75*(peaks[distance]||0)+.25*peaks[0]
  el.style.transform='scaleY('+(1+Math.sqrt(energy)*(27-distance*.42)/4)+')'
 }))
})
window.onresize=draw;setInterval(clock,1000);ready(syncCanvasRegion)
