import {$,create,on,send,image,icon,ready,measure,syncRegion} from '../shared/bridge.js'

const icons={
 foldLeft:'M15 18l-6-6 6-6',
 foldRight:'M9 18l6-6-6-6',
 desktop:'M3 5h18v11H3zM9 19h6M12 16v3',
 close:'M7 7l10 10M17 7 7 17',
 single:'M5 5h14a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2V7a2 2 0 0 1 2-2Z',
 pair:'M3 5h18v14H3zM12 5v14',
 triple:'M3 5h18v14H3zM12 5v14M12 12h9'
}

let stageCfg={enabled:true,pinned:true,side:'left',width:252,railBounds:null}
let stageState={main:null,cards:[],overflowCount:0,page:0,pageCount:1}
let collapsed=false,hoverActive=false
const views=new Map()
const thumbMap=new Map()
const keyOf=c=>c.trayOnly?`tray:${c.source}`:`${c.id}:${c.instance}`
const edgePill=$('#edgePill')
const pillDot=$('#pillDot')
const stageShell=$('#stageShell')
const railHead=$('#railHead')
const cardsBox=$('#cards')
const pageBtn=$('#pageBtn')
const groupBtn=$('#groupBtn')
const deskBtn=$('#deskBtn')
const foldBtn=$('#foldBtn')
const stageTip=$('#stageTip')
let tipTimer,tipTarget,usedAt
let currentPair=null

function hideTip(){
 clearTimeout(tipTimer)
 tipTarget=null
 if(!stageTip.hidden){stageTip.hidden=true;scheduleRegion()}
 if(stageTip.firstChild)stageTip.replaceChildren()
}
function showTipFor(target){
 if(target===tipTarget)return
 hideTip()
 if(!target?.dataset.tip||drag||pillDrag)return
 if(target.classList.contains('cardTitle')&&target.scrollWidth<=target.clientWidth)return
 tipTarget=target
 tipTimer=setTimeout(()=>{
  const r=target.getBoundingClientRect()
  if(!target.isConnected||!r.width||!r.height)return
  if(target===groupBtn){
   const [label,...names]=target.dataset.tip.split('\n')
   const apps=create('div','tipApps')
   for(const name of names)apps.append(create('span','ell',name))
   stageTip.replaceChildren(create('strong','',label),apps)
  }else stageTip.textContent=target.dataset.tip
  stageTip.hidden=false
  const tw=stageTip.offsetWidth,th=stageTip.offsetHeight
  const rail=(collapsed?edgePill:stageShell).getBoundingClientRect()
  const anchor=stageCfg.side==='right'?rail.left-tw-8:rail.right+8
  const x=Math.max(8,Math.min(innerWidth-tw-8,anchor))
  // A native top bar or live thumbnail could cover hints above or below a card.
  const y=Math.max(42,Math.min(innerHeight-th-8,r.top+(r.height-th)/2))
  stageTip.style.left=`${Math.round(x)}px`
  stageTip.style.top=`${Math.round(y)}px`
  scheduleRegion()
 },350)
}
// Reordering cards under a stationary pointer after a click must not open
// a tooltip for the new occupant of the old control.
document.addEventListener('pointerover',e=>{
 if(usedAt&&Math.hypot(e.clientX-usedAt.x,e.clientY-usedAt.y)<4)return
 showTipFor(e.target.closest('[data-tip]'))
})
document.addEventListener('pointermove',e=>{
 if(usedAt&&Math.hypot(e.clientX-usedAt.x,e.clientY-usedAt.y)>=4){
  usedAt=null
  if(!e.buttons)showTipFor(e.target.closest('[data-tip]'))
 }
})
document.addEventListener('focusin',e=>{
 if(e.target.matches(':focus-visible'))showTipFor(e.target.closest('[data-tip]'))
})
document.addEventListener('focusout',hideTip)
document.addEventListener('pointerdown',e=>{
 usedAt={x:e.clientX,y:e.clientY}
 hideTip()
})
document.addEventListener('pointerleave',hideTip)
deskBtn.append(icon(icons.desktop,14))

function updateDirectionIcons(){
 const right=stageCfg.side==='right'
 $('#foldArrow').replaceChildren(icon(right?icons.foldRight:icons.foldLeft,12))
 $('#pillArrow').replaceChildren(icon(right?icons.foldLeft:icons.foldRight,11))
}

const reducedMotion=matchMedia('(prefers-reduced-motion: reduce)')
on('shortcuts',v=>{
 const suffix=v?.stage?' · '+v.stage:''
 edgePill.dataset.tip='展开侧栏'+suffix
 foldBtn.dataset.tip='收起侧栏并还原窗口'+suffix
})

function showJoinAction(view){
 if(!view.join)return
 const enabled=currentPair&&!currentPair.some(m=>m.id===view.card.id)
 if(!enabled&&tipTarget===view.join)hideTip()
 view.join.disabled=view.join.hidden=!enabled
}
function clearGroupDescription(){
 if(tipTarget===groupBtn)hideTip()
 groupBtn.hidden=true
 delete groupBtn.dataset.tip
 groupBtn.removeAttribute('aria-description')
 groupBtn.onclick=null
}
on('stageGroup',v=>{
 const count=v?.count
 currentPair=v?.active&&count===2&&Array.isArray(v.members)&&v.members.length===2?v.members:null
 for(const view of views.values())showJoinAction(view)
 if(count!==2&&count!==3){
  clearGroupDescription()
  return
 }
 const active=!!v.active
 const label=active?'回到单窗':'回到对照'
 const names=Array.isArray(v.names)?v.names.slice(0,count).filter(Boolean):[]
 const tip=label+'\n'+(names.join('\n')||`${count} 窗`)
 if(!groupBtn.hidden&&groupBtn.dataset.tip===tip&&groupBtn.dataset.count===String(count))return
 if(tipTarget===groupBtn)hideTip()
 groupBtn.hidden=false
 groupBtn.dataset.count=String(count)
 groupBtn.dataset.tip=tip
 groupBtn.ariaLabel=label
 groupBtn.setAttribute('aria-description',names.join('、'))
 groupBtn.replaceChildren(icon(active?icons.single:count===2?icons.pair:icons.triple,15),create('span','',label))
 groupBtn.onclick=()=>{
  if(!groupBtn.hidden)send('stageAction',{action:active?'single':'resumeGroup'})
 }
})

function formatCardTitle(card){
 const name=(card.name||'应用').trim()
 const rawTitle=card.previewBlocked?'':(card.title||'').trim()
 if(!rawTitle||rawTitle===name)return name
 // Strip trailing " - AppName" or leading "AppName - " so multi-window instances stay crisp and distinct.
 let detail=rawTitle
 const suffixEsc=name.replace(/[.*+?^${}()|[\]\\]/g,'\\$&')
 detail=detail.replace(new RegExp(`\\s*[-—·|]\\s*${suffixEsc}$`,'i'),'').trim()
 detail=detail.replace(new RegExp(`^${suffixEsc}\\s*[-—·|:]\\s*`,'i'),'').trim()
 if(!detail||detail===name)return name
 const shortName=name==='文件资源管理器'?'资源管理器':name
 return `${shortName} · ${detail}`
}

function applyRailBounds(){
 const root=document.documentElement.style
 const rb=stageCfg.railBounds
 if(rb&&Number.isFinite(rb.width)&&rb.width>100&&Number.isFinite(rb.height)&&rb.height>200){
  root.setProperty('--rail-left',`${rb.left}px`)
  root.setProperty('--rail-top',`${rb.top}px`)
  root.setProperty('--stage-w',`${rb.width}px`)
  root.setProperty('--rail-height',`${rb.height}px`)
 }else{
  const w=Number(stageCfg.width)||252
  root.setProperty('--stage-w',`${w}px`)
  root.setProperty('--rail-top','52px')
  root.setProperty('--rail-height','calc(100vh - 70px)')
  if(stageCfg.side==='right'){
   root.setProperty('--rail-left',`${Math.max(12,window.innerWidth-w-18)}px`)
  }else{
   root.setProperty('--rail-left','18px')
  }
 }
}

let regionFrame=0
let lastPorts
function stableBoxRect(view){
 const r=view.box.getBoundingClientRect()
 const t=getComputedStyle(view.slot).transform
 if(!t||t==='none')return r
 const m=new DOMMatrixReadOnly(t)
 return {x:r.x-m.m41,y:r.y-m.m42,width:r.width,height:r.height}
}
function publishPorts(){
 const ports=[]
 if(stageCfg.enabled&&!collapsed){
  for(const slot of cardsBox.children){
   const view=views.get(slot.dataset.key)
   if(!view||view.card.trayOnly||view.card.previewBlocked)continue
   const {x,y,width,height}=stableBoxRect(view)
   const {id,instance}=view.card
   if(width>0&&height>0&&id&&instance!=null)ports.push({id,instance,x,y,width,height})
  }
 }
 const json=JSON.stringify(ports)
 if(json===lastPorts)return
 lastPorts=json
 send('stagePorts',ports)
}
function applyRegion(){
 publishPorts()
 if(!stageCfg.enabled){syncRegion([],[]);return}
 // Keep all animations inside the fixed native clip, including drag feedback.
 const glass=measure(collapsed?[edgePill]:[railHead,...cardsBox.querySelectorAll('.atomCard')])
 syncRegion(stageTip.hidden?glass:[...glass,...measure([stageTip])],glass)
}
function scheduleRegion(){
 if(!regionFrame)regionFrame=requestAnimationFrame(()=>{regionFrame=0;applyRegion()})
}
function syncVisualMode(){
 document.body.dataset.side=stageCfg.side==='right'?'right':'left'
 document.body.dataset.mode=stageCfg.pinned?'pinned':'reveal'
 applyRailBounds()
 updateDirectionIcons()
 document.body.classList.toggle('collapsed',collapsed)
 stageShell.inert=collapsed
 edgePill.hidden=!collapsed
 if(!stageCfg.enabled||collapsed){
  clearHover()
  // A source can withdraw permission while this WebView is hidden.
  // Drop all pixels and document labels before the next paint.
  hideTip()
  clearGroupDescription()
  thumbMap.clear()
  for(const view of views.values()){
   view.live=false
   view.box.classList.remove('nativeLive')
   updateView(view,{...view.card,title:''})
  }
  publishPorts()
 }
 for(const view of views.values())if(view!==drag?.view)resetSplitLabel(view)
 scheduleRegion()
}

function makeView(card){
 const slot=create('div','atomSlot')
 slot.setAttribute('role','listitem')
 slot.dataset.key=keyOf(card)
 const el=create('div','atomCard')
 el.tabIndex=0
 const bar=create('div','cardBar')
 const left=create('div','cardBarLeft')
 const title=create('span','cardTitle ell')
 left.append(image(card.icon,card.name),title)
 const right=create('div','cardBarRight')
 const badge=create('span','unreadBadge')
 right.append(badge)
 bar.append(left,right)
 const box=create('div','thumbBox')
 const view={slot,el,box,left,title,badge,card}
 if(!card.trayOnly){
  const close=create('button','closeChip')
  close.type='button'
  close.ariaLabel=close.dataset.tip='关闭此窗口'
  close.append(icon(icons.close,11))
  close.onclick=()=>dispatch(view,'close')
  right.append(close)

  const join=view.join=create('button','joinChip','加入')
  join.type='button'
  join.ariaLabel=join.dataset.tip='加入当前对照，右侧上下排列'
  join.onclick=()=>{
   join.blur()
   if(currentPair&&!join.hidden)dispatch(view,'joinGroup')
  }
  showJoinAction(view)
  right.insertBefore(join,close)

  const split=view.split=create('button','splitChip')
  split.type='button'
  split.ariaLabel='与当前主窗左右并排分屏'
  split.onclick=()=>{split.blur();dispatch(view,'split')}
  resetSplitLabel(view)
  right.insertBefore(split,close)
 }
 el.append(bar,box)
 slot.append(el)
 attachCardInteraction(view)
 return view
}
function resetSplitLabel(view){
 if(!view.split)return
 view.split.textContent='并排'
 view.split.dataset.tip=stageCfg.side==='right'?'点击或向左拖动卡片并排':'点击或向右拖动卡片并排'
}

function setLiveViews(list){
 const active=new Set()
 if(!collapsed&&stageCfg.enabled&&Array.isArray(list)){
  for(const item of list)if(item?.id&&item.instance!=null)active.add(keyOf(item))
 }
 for(const [key,view] of views){
  const live=active.has(key)&&!view.card.trayOnly&&!view.card.previewBlocked
  if(!!view.live===live)continue
  view.live=live
  view.box.classList.toggle('nativeLive',live)
  updatePreview(view)
 }
}
on('stageLive',setLiveViews)

function updatePreview(view){
 const {card,box,el}=view
 if(card.previewBlocked){
  view.live=false
  box.classList.remove('nativeLive')
  thumbMap.delete(keyOf(card))
 }
 const cached=thumbMap.get(keyOf(card))
 if(!cached&&view.img){
  view.img.removeAttribute('src')
  view.img.remove()
  view.img=null
 }
 el.dataset.live=String(!!(view.live||cached?.live)&&!card.minimized)
 if(!cached){
  if(!view.fallback){
   const fallback=view.fallback=create('div','liveMiniStage')
   fallback.append(image(card.icon,card.name),create('span','miniSubtitle ell'))
   box.prepend(fallback)
  }
  view.fallback.lastElementChild.textContent=card.previewBlocked?'预览受保护':card.title||card.name
  return
 }
 if(!view.img){
  view.fallback?.remove()
  view.fallback=null
  const img=view.img=create('img','thumbImg')
  img.draggable=false
  img.alt=''
  img.onerror=()=>{
   if(view.img!==img||!img.isConnected)return
   thumbMap.delete(keyOf(view.card))
   img.remove()
   view.img=null
   updatePreview(view)
  }
  box.prepend(img)
 }
 if(view.img.getAttribute('src')!==cached.dataUrl)view.img.src=cached.dataUrl
}

function updateView(view,card){
 const {left,title,el,badge}=view
 if(view.card.name!==card.name||view.card.icon!==card.icon){
  left.firstElementChild.replaceWith(image(card.icon,card.name))
  if(view.fallback)view.fallback.firstElementChild.replaceWith(image(card.icon,card.name))
 }
 view.card=card
 const label=formatCardTitle(card)
 if(title.textContent!==label)title.textContent=title.dataset.tip=label
 el.ariaLabel=(card.trayOnly?'唤醒':'切换到')+label
 badge.hidden=!(card.unreadCount>0)
 if(!badge.hidden)badge.textContent=card.unreadCount>99?'99+':String(card.unreadCount)
 if(card.minimized){
  const cached=thumbMap.get(keyOf(card))
  if(cached)cached.live=false
 }
 updatePreview(view)
}

function render(){
 const {cards,pageCount,page,overflowCount}=stageState
 pageBtn.hidden=!(pageCount>1)
 if(!pageBtn.hidden){
  pageBtn.textContent=`${page+1}/${pageCount}`
  pageBtn.dataset.tip=`还有 ${overflowCount} 个后台窗 · 点击或滚轮翻页`
  pageBtn.ariaLabel=`翻页，当前第 ${page+1} 页，共 ${pageCount} 页`
 }
 pillDot.hidden=!cards.some(c=>c.unreadCount>0)
 // A title or unread update must not detach the element holding pointer capture.
 const keys=new Set(cards.map(keyOf))
 if(drag&&keys.has(drag.view.slot.dataset.key)){
  drag.pending=true
  return
 }
 if(drag){
  drag.pending=false
  endCardDrag(false)
 }
 const prevTops=new Map()
 const hadExisting=views.size>0
 for(const [key,view] of views){
  if(view.slot.isConnected)prevTops.set(key,view.slot.offsetTop)
 }
 for(const [key,view] of views){
  if(keys.has(key))continue
  if(view.slot.contains(tipTarget))hideTip()
  view.img?.removeAttribute('src')
  const cached=thumbMap.get(key)
  if(cached)cached.live=false
  view.slot.remove()
  views.delete(key)
 }
 if(!cards.length)thumbMap.clear()
 cardsBox.dataset.count=String(cards.length)
 const entering=[]
 for(const [index,card] of cards.entries()){
  const key=keyOf(card)
  const existed=views.has(key)
  const view=views.get(key)||makeView(card)
  views.set(key,view)
  updateView(view,card)
  const current=cardsBox.children[index]
  if(current!==view.slot)cardsBox.insertBefore(view.slot,current||null)
  if(!existed)entering.push(view)
 }
 if(!collapsed&&stageCfg.enabled&&hadExisting&&!reducedMotion.matches){
  const enterX=stageCfg.side==='right'?-16:16
  for(const [key,view] of views){
   const oldTop=prevTops.get(key)
   if(oldTop==null)continue
   const dy=oldTop-view.slot.offsetTop
   if(Math.abs(dy)<2)continue
   for(const a of view.slot.getAnimations())a.cancel()
   view.slot.animate(
    [{transform:`translate3d(0,${dy}px,0)`},{transform:'translate3d(0,0,0)'}],
    {duration:210,easing:'cubic-bezier(.22,1,.36,1)'}
   )
  }
  for(const view of entering){
   view.el.animate([{opacity:.36},{opacity:1}],{duration:210,easing:'cubic-bezier(.22,1,.36,1)'})
   const bar=view.el.querySelector('.cardBar')
   if(bar)bar.animate(
    [{transform:`translate3d(${enterX}px,0,0)`,opacity:.5},{transform:'translate3d(0,0,0)',opacity:1}],
    {duration:210,easing:'cubic-bezier(.22,1,.36,1)'}
   )
   const inner=view.box.firstElementChild
   if(inner)inner.animate(
    [{transform:`translate3d(${enterX}px,0,0) scale(.96)`,opacity:.45},{transform:'translate3d(0,0,0) scale(1)',opacity:1}],
    {duration:210,easing:'cubic-bezier(.22,1,.36,1)'}
   )
  }
 }
 scheduleRegion()
}

function dispatch(view,action){
 if(collapsed||!stageCfg.enabled||!view.slot.isConnected)return
 hideTip()
 const {id,instance,source,trayOnly}=view.card
 const pair=action==='joinGroup'?currentPair:undefined
 let rect
 if(action==='swap'){
  const r=view.el.getBoundingClientRect()
  if(r.width>0&&r.height>0)rect={x:r.x,y:r.y,width:r.width,height:r.height}
  if(!reducedMotion.matches){
   const nudge=stageCfg.side==='right'?-5:5
   view.el.animate(
    [{opacity:1,boxShadow:'0 0 0 0 color-mix(in srgb,var(--cs-accent) 0%,transparent)'},
     {opacity:.82,boxShadow:'0 0 0 2px color-mix(in srgb,var(--cs-accent) 85%,transparent)'},
     {opacity:1,boxShadow:'0 0 0 0 color-mix(in srgb,var(--cs-accent) 0%,transparent)'}],
    {duration:190,easing:'cubic-bezier(.22,1,.36,1)'}
   )
   const bar=view.el.querySelector('.cardBar')
   if(bar)bar.animate(
    [{transform:'translate3d(0,0,0)'},{transform:`translate3d(${nudge}px,0,0)`},{transform:'translate3d(0,0,0)'}],
    {duration:180,easing:'cubic-bezier(.22,1,.36,1)'}
   )
  }
 }
 send('stageAction',{action,id,instance,source,trayOnly,pair,rect})
}

const triggerDist=72
let drag=null
function endCardDrag(submit){
 if(!drag)return
 const {view,id,moved,ready,pending}=drag
 drag=null
 if(view.el.hasPointerCapture(id))view.el.releasePointerCapture(id)
 view.slot.classList.remove('dragging','splitReady')
 view.slot.style.removeProperty('--progress')
 resetSplitLabel(view)
 if(submit){
  if(!moved)dispatch(view,'swap')
  else if(ready)dispatch(view,'split')
 }
 if(pending)render()
}
function attachCardInteraction(view){
 const {el,slot,split}=view
 el.onkeydown=e=>{
  if(e.target===el&&!e.repeat&&(e.key==='Enter'||e.key===' ')){
   e.preventDefault()
   dispatch(view,'swap')
  }
 }
 el.onpointerdown=e=>{
  if(e.button!==0||drag||e.target.closest('button'))return
  el.setPointerCapture(e.pointerId)
  drag={view,id:e.pointerId,x:e.clientX,y:e.clientY}
 }
 const held=e=>drag?.view===view&&drag.id===e.pointerId
 el.onpointermove=e=>{
  if(!held(e))return
  const dx=e.clientX-drag.x
  if(!drag.moved&&Math.hypot(dx,e.clientY-drag.y)<8)return
  drag.moved=true
  if(!split)return
  const inward=stageCfg.side==='right'?-dx:dx
  drag.ready=inward>=triggerDist
  slot.classList.add('dragging')
  slot.classList.toggle('splitReady',drag.ready)
  slot.style.setProperty('--progress',String(Math.max(0,Math.min(1,inward/triggerDist))))
  split.textContent=drag.ready?'松开并排':stageCfg.side==='right'?'向左拖动':'向右拖动'
 }
 el.onpointerup=e=>{if(held(e))endCardDrag(true)}
 el.onpointercancel=el.onlostpointercapture=e=>{if(held(e))endCardDrag(false)}
}

// Header & Pill actions (with vertical drag positioning on #edgePill to avoid third-party sidebars)
deskBtn.onclick=()=>send('stageAction',{action:'showDesktop'})
foldBtn.onclick=()=>send('stageAction',{action:'fold'})
try{
 const savedPill=parseFloat(localStorage.getItem('chengshell.stage.pillTopPct')||'')
 if(Number.isFinite(savedPill)&&savedPill>=14&&savedPill<=88)
  document.documentElement.style.setProperty('--pill-top',`${savedPill}%`)
}catch{}

let pillDrag=null
const pillStyle=document.documentElement.style
edgePill.onpointerdown=e=>{
 if(e.button!==0||pillDrag)return
 edgePill.setPointerCapture(e.pointerId)
 pillDrag={id:e.pointerId,startY:e.clientY,original:pillStyle.getPropertyValue('--pill-top')}
}
edgePill.onpointermove=e=>{
 if(e.pointerId!==pillDrag?.id)return
 if(!pillDrag.moved&&Math.abs(e.clientY-pillDrag.startY)<6)return
 pillDrag.moved=true
 const pct=Math.max(14,Math.min(88,e.clientY/Math.max(200,innerHeight)*100))
 pillStyle.setProperty('--pill-top',`${pct.toFixed(1)}%`)
 scheduleRegion()
}
function endPillDrag(submit){
 if(!pillDrag)return
 const {moved,id,original}=pillDrag
 pillDrag=null
 if(edgePill.hasPointerCapture(id))edgePill.releasePointerCapture(id)
 if(moved){
  if(submit){
   try{localStorage.setItem('chengshell.stage.pillTopPct',pillStyle.getPropertyValue('--pill-top'))}catch{}
  }else pillStyle.setProperty('--pill-top',original)
  scheduleRegion()
 }else if(submit)send('stageAction',{action:'unfold'})
}
edgePill.onpointerup=e=>{if(e.pointerId===pillDrag?.id)endPillDrag(true)}
edgePill.onpointercancel=edgePill.onlostpointercapture=e=>{if(e.pointerId===pillDrag?.id)endPillDrag(false)}
edgePill.onclick=e=>{if(e.detail===0)send('stageAction',{action:'unfold'})}
pageBtn.onclick=()=>send('stageAction',{action:'nextPage'})

function cancelInput(){
 hideTip()
 endCardDrag(false)
 endPillDrag(false)
}
function clearHover(){
 if(hoverActive){hoverActive=false;send('stageHover',false)}
}
window.addEventListener('blur',cancelInput)
window.addEventListener('keydown',e=>{if(e.key==='Escape')cancelInput()})
document.addEventListener('visibilitychange',()=>{
 if(document.hidden){cancelInput();clearHover()}
})
document.addEventListener('pointerenter',()=>{
 if(!hoverActive){hoverActive=true;send('stageHover',true)}
})
document.addEventListener('pointerleave',clearHover)

// A high-resolution touchpad sends a long tail of deltas for a single gesture.
let wheelAt=-Infinity,wheelDistance=0,turned=false
cardsBox.addEventListener('wheel',e=>{
 if(collapsed||drag||stageState.pageCount<=1||!e.deltaY||Math.abs(e.deltaX)>Math.abs(e.deltaY))return
 e.preventDefault()
 const now=performance.now()
 if(now-wheelAt>180||Math.sign(wheelDistance)!==Math.sign(e.deltaY)){
  wheelDistance=0
  turned=false
 }
 wheelAt=now
 wheelDistance+=e.deltaY
 if(turned||(!e.deltaMode&&Math.abs(wheelDistance)<30))return
 turned=true
 send('stageAction',{action:e.deltaY>0?'nextPage':'prevPage'})
},{passive:false})

on('stageConfig',v=>{
 if(!v)return
 const next={...stageCfg,...v}
 if(!next.enabled||next.collapsed!==stageCfg.collapsed||next.side!==stageCfg.side)cancelInput()
 stageCfg=next
 if(typeof v.collapsed==='boolean')collapsed=v.collapsed
 syncVisualMode()
})
on('stageState',v=>{
 if(!v)return
 const cards=Array.isArray(v.cards)?v.cards.filter(c=>c&&(c.trayOnly||c.id)).slice(0,4):[]
 // Dragging defers a normal re-render, never a privacy change.
 for(const card of cards)if(card.previewBlocked){
  const key=keyOf(card)
  thumbMap.delete(key)
  const view=views.get(key)
  if(view){
   if(view.slot.contains(tipTarget))hideTip()
   updateView(view,card)
  }
 }
 stageState={...v,cards}
 render()
})
on('stageThumbs',list=>{
 if(collapsed||!stageCfg.enabled||!Array.isArray(list))return
 for(const item of list){
  if(!item?.id||typeof item.dataUrl!=='string'||!item.dataUrl.startsWith('data:image/'))continue
  const key=keyOf(item)
  const view=views.get(key)
  // Drop late frames for closed, replaced or paged-out windows. Keep a small
  // recent-page cache for instant returns while the native capture catches up.
  if(!view||view.card.previewBlocked)continue
  thumbMap.delete(key)
  thumbMap.set(key,{dataUrl:item.dataUrl,live:item.live&&!view.card.minimized})
  if(thumbMap.size>16)thumbMap.delete(thumbMap.keys().next().value)
  updatePreview(view)
 }
})
on('stageReveal',visible=>{
 cancelInput()
 collapsed=!visible
 syncVisualMode()
})
window.addEventListener('resize',()=>{
 applyRailBounds()
 scheduleRegion()
})
syncVisualMode()
new ResizeObserver(scheduleRegion).observe(stageShell)
ready(applyRegion)
