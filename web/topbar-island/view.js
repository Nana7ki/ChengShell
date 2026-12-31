import {retreat as createRetreat} from '../shared/retreat.js'
import {$,on,send,icon,create,ready,measure,syncRegion} from '../shared/bridge.js'
import {channel,sources,emblem,tint} from '../shared/channels.js'
import '../shared/focus.js'

const island=$('#island'),header=$('header'),strip=$('#strip')
const slide=createRetreat(strip,region)
const shapes=[[128,30,15],[386,122,26],[432,170,28]]
let state=0,bounds=0,backdrop=0,away=false,covered=false,over=false,retreat
function region(){
 if(slide.clipped)return syncRegion([],[])
 const parts=header.classList.contains('floating')?[...header.children]:[header]
 // The strip translates vertically during reveal. Its layout origin stays fixed.
 const y=header.offsetTop
 const bars=measure(parts).map(([x,,w,h,r])=>[x,y,w,h,r])
 const [w,h,r]=shapes[bounds]
 const rects=[...bars,[(innerWidth-w)/2,6,w,h,r],...measure([tray,volPop,$('output')])]
 const [gw,gh,gr]=shapes[backdrop]
 const glass=rects.slice()
 glass[bars.length]=[(innerWidth-gw)/2,6,gw,gh,gr]
 syncRegion(rects,away?[]:glass)
}
function visibility(){
 away=covered&&!over&&!hover&&!live&&tray.hidden&&volPop.hidden&&$('output').hidden&&!bounds
 slide.set(away)
 region()
}
function enter(){clearTimeout(retreat);over=true;visibility()}
function leave(){
 clearTimeout(retreat)
 retreat=setTimeout(()=>{over=false;visibility()},260)
}
for(const node of [...header.children,header,island]){
 node.addEventListener('mouseenter',enter)
 node.addEventListener('mouseleave',leave)
}
on('dodge',({top})=>{
 if(covered===(top===true))return
 covered=top===true;visibility()
})

// Change layout only at the two endpoints. Animate the rounded mask, never
// the text or icons. CSS reverses from the current interpolated inset.
const reduced=matchMedia('(prefers-reduced-motion: reduce)')
const detail=$('#detail'),quiet=$('#quiet'),tools=$('#tools')
let changeId=0
function transition(next){
 if(next===state)return visibility()
 const id=++changeId
 state=next
 bounds=Math.max(bounds,state)
 backdrop=Math.min(backdrop,state)
 island.classList.toggle('live',state>0)
 island.classList.toggle('expanded',state===2)
 quiet.inert=state!==0
 detail.inert=!state
 tools.inert=state!==2
 if(state)detail.hidden=false
 if(state===2)tools.hidden=false
 visibility()
 const finish=()=>{
  if(id!==changeId)return
  detail.hidden=!state
  tools.hidden=state!==2
  if(bounds!==state||backdrop!==state){bounds=backdrop=state;visibility()}
 }
 if(reduced.matches)finish()
 else Promise.allSettled(island.getAnimations().map(a=>a.finished)).then(finish)
}
const duration=9000
let policy={dnd:false,sources:{}}
const timerVisible=()=>!$('#focusRemaining').hidden
let items=[],keys=[],index=0,hover=false,live=false,clock,reading,fold,down,swiped=false,tip
function now(){
 const d=new Date()
 const time=d.toLocaleTimeString('zh-CN',{hour:'2-digit',minute:'2-digit',hour12:false})
 const date=d.toLocaleDateString('zh-CN',{month:'long',day:'numeric'})+' '+d.toLocaleDateString('zh-CN',{weekday:'short'})
 if($('time').textContent!==time)$('time').textContent=time
 if($('#date').textContent!==date)$('#date').textContent=date
}
now();setInterval(now,1000)
function syncReading(){
 if(!live){
  clock?.cancel()
  clock=reading=null
  return
 }
 const key=keys[index]
 if(!clock||reading!==key){
  clock?.cancel()
  reading=key
  clock=$('#progress').animate([{transform:'scaleX(1)'},{transform:'scaleX(0)'}],
   {duration,delay:reduced.matches?0:450,fill:'both'})
  clock.onfinish=e=>{if(e.target===clock&&!hover)dismiss()}
 }
 if(hover)clock.pause()
 else if(clock.playState==='paused'){
  // When the reader leaves at the very end, give them time to come back.
  clock.currentTime=Math.min(clock.currentTime,duration-1800)
  clock.play()
 }
}
function layout(){
 const n=items[index]
 live=live&&!!n
 if(live){
  tint(island,n.source)
  if(reading!==keys[index]||$('#title').textContent!==n.title||$('#body').textContent!==n.body){
   $('#brand').textContent=sources[n.source]?.name||n.source
   $('#mark').replaceChildren(emblem(n.source))
   $('#title').textContent=n.title;$('#body').textContent=n.body
   if(reading!=null&&!reduced.matches)
    for(const el of [$('#detail>.row'),$('#body')])
     el.animate([{opacity:.18,translate:'0 4px'},{}],{duration:240,easing:'ease-out'})
  }
  $('#count').textContent=(index+1)+' / '+items.length
 }
 $('#clearAll').hidden=!items.length
 $('#quiet b').textContent=items.length||''
 $('#unread').disabled=!items.length
 transition(live?(hover?2:1):0)
 syncReading()
}
function move(delta){
 if(items.length){index=(index+items.length+delta)%items.length;live=true;layout()}
}
function dismiss(){live=false;layout()}
function counts(){
 const value={}
 for(const {source} of items)value[source]=(value[source]||0)+1
 channel.postMessage({type:'counts',value})
}
channel.onmessage=e=>{if(e.data?.type==='request')counts()}
on('policy',v=>{
 policy=v
 const mode=v.sources[items[index]?.source]
 if(live&&['Blocked','Silent','DoNotDisturb'].includes(mode))dismiss()
})
on('inbox',v=>{
 const current=keys[index]
 items=v.items;keys=v.keys||[]
 const retained=keys.indexOf(current)
 index=retained>=0?retained:Math.min(index,Math.max(0,items.length-1))
 // Do not replace a notification while its controls are under the pointer.
 if(retained<0&&live)live=false
 if(v.reveal&&!(hover&&live&&retained>=0)){
  const next=Math.max(0,keys.indexOf(v.updated))
  live=true;index=next
 }
 counts();layout()
})
island.onmouseenter=()=>{
 clearTimeout(fold)
 hover=true
 if(items.length&&!timerVisible())live=true
 layout()
}
island.onmouseleave=()=>{
 clearTimeout(fold)
 fold=setTimeout(()=>{hover=false;layout()},360)
}
island.oncontextmenu=dismiss
island.onwheel=e=>{if(live||!timerVisible())move(Math.sign(e.deltaY))}
island.onpointerdown=e=>{
 if(e.button!==0)return
 swiped=false;down=e.clientX
 e.target.setPointerCapture(e.pointerId)
}
island.onpointermove=e=>{
 if(down==null||!live)return
 const dx=e.clientX-down
 if(Math.abs(dx)>44){
  swiped=true;down=null
  if(!reduced.matches)island.animate([{translate:Math.sign(dx)*14+'px 0'}, {translate:'0 0'}],{duration:245})
  dismiss()
 }
}
island.onpointercancel=island.onpointerup=()=>{down=null}
island.onclick=e=>{
 if(swiped){swiped=false;return}
 const id=e.target.closest('button')?.id
 if(!live){
  if(timerVisible()&&id!=='unread')send('showFocus')
  else if(items.length){live=true;layout()}
  else send('command','launcher')
  return
 }
 closeVol()
 if(id==='clearAll'){
  send('notice',{action:'clearAll'})
  dismiss()
  return
 }
 if(id==='prev'||id==='next')return move(id==='next'?1:-1)
 if(id==='mute'){
  send('alerts',{source:items[index].source,allow:false})
  dismiss()
  return
 }
 send('notice',{index,key:keys[index],action:id||'open'})
}
for(const [id,path] of Object.entries({
 prev:'M15 5l-7 7 7 7',next:'M9 5l7 7-7 7',open:'M6 18 18 6M8 6h10v10',
 read:'m4 12 5 5L20 6',mute:'M5 4l15 16M6 10v4l-2 3h11M9 6a6 6 0 0 1 9 4v4M10 20q2 2 4 0'
}))$('#'+id).prepend(icon(path,15))
on('shortcuts',v=>{
 $('#home').title='启动台 · '+v.search
 $('#controls').title='控制中心 · '+v.panel
 if($('#stageBtn'))$('#stageBtn').title=v.stage?'窗口侧栏 · '+v.stage:'切换窗口侧栏'
})
const stageBtn=$('#stageBtn'),wideBtn=$('#wideStage'),topGroup=$('#topGroup')
let groupState,canWiden=false,wideMode=false
function renderGroup(){
 const {members,active,offer}=groupState||{}
 const count=Array.isArray(members)?members.length:0
 const show=canWiden&&(wideMode||offer)&&[2,3].includes(count)
 const label=show?(active?'回到单窗':count===3?'回到三窗':'回到双窗'):''
 if(topGroup.dataset.label===label)return
 topGroup.dataset.label=label
 topGroup.hidden=!show
 topGroup.ariaLabel=topGroup.title=label
 if(show){
  const path='M3 5h18v14H3Z'+(active?'':count===3?'M13 5v14m0-7h8':'M12 5v14')
  topGroup.replaceChildren(icon(path,15),create('span','',label))
 }
 region()
}
topGroup.onclick=()=>{
 if(!topGroup.hidden&&groupState)send('topGroup',{active:!!groupState.active,members:groupState.members})
}
on('stageGroup',v=>{groupState=v;renderGroup()})
if(stageBtn){
 stageBtn.append(icon('M3.5 5.5h5v13h-5zM11.5 5.5h9v13h-9z',14))
 stageBtn.setAttribute('aria-pressed','false')
}
on('stageToggle',v=>{
 if(!stageBtn||!v)return
 stageBtn.hidden=!v.enabled
 stageBtn.setAttribute('aria-pressed',String(!!v.expanded))
 const wide=wideMode=!!v.wide
 canWiden=!!v.enabled&&!!v.canWiden
 wideBtn.hidden=!canWiden
 renderGroup()
 wideBtn.setAttribute('aria-pressed',String(wide))
 wideBtn.ariaLabel=wideBtn.title=wide?'恢复侧栏预览':'扩宽主区，暂时收起预览'
 wideBtn.replaceChildren(icon(wide?'M3 8l4 4-4 4m18-8-4 4 4 4M7 12H1m16 0h6M12 5v14':'M7 7l-5 5 5 5m10-10 5 5-5 5M2 12h20',15))
 region()
})
on('focus',v=>{
 const label=$('#focus')
 if(label.textContent!==v){label.textContent=v;label.title=v;region()}
})
on('style',({config:c})=>{
 const floating=c.floating!==false
 header.classList.toggle('floating',floating)
 header.classList.toggle('glass',!floating)
 for(const n of header.children)n.classList.toggle('glass',floating)
 region()
})
const paths={
 wifi:'M2 8a15 15 0 0 1 20 0M5 11.5a10.5 10.5 0 0 1 14 0M8 15a6 6 0 0 1 8 0M11.5 18.5a.5.5 0 1 0 1 0 .5.5 0 1 0-1 0',
 ethernet:'M3 4h18v12H3zM8 20h8M12 16v4M7 8v3m4-3v3m4-3v3',
 offline:'M2 8a14 14 0 0 1 3-2m4-1a15 15 0 0 1 13 3M5 12q2-2 4-2m5-.4q3 .4 5 2.4M8 16q2-2 5-1.5M12 19h.1M3 3l18 18',
 speaker:'M3 9h4l5-4v14l-5-4H3Z',
 mute:'M16 10l5 5m0-5-5 5'
}
const power=$('#power'),sound=$('#sound'),trayBtn=$('#trayBtn'),tray=$('#tray')
const volPop=$('#volPop'),volMute=$('#volMute'),volRange=$('#volRange'),volPct=$('#volPct')
for(const pop of [tray,volPop]){
 pop.addEventListener('mouseenter',enter)
 pop.addEventListener('mouseleave',leave)
}
const batt=create('span','batt'),cell=create('span','cell'),fill=create('i','')
const bolt=icon('M13 2 4 14h6l-1 8 9-12h-6Z',11)
bolt.classList.add('bolt');bolt.hidden=true
const pct=create('span','pct','')
cell.append(fill)
batt.append(icon('M3 6h14a2 2 0 0 1 2 2v8a2 2 0 0 1-2 2H3a2 2 0 0 1-2-2V8a2 2 0 0 1 2-2ZM21.5 10v4',22),cell)
power.append(batt,bolt,pct)
power.hidden=true
const upRate=$('#speed span'),downRate=$('#speed span:last-child')
upRate.append(icon('M12 21V3M5 10l7-7 7 7',11),document.createTextNode(''))
downRate.append(icon('M12 3v18m-7-7 7 7 7-7',11),document.createTextNode(''))
$('#network').append(icon(paths.offline,19))
$('#network').onclick=()=>{closeTray();closeVol();send('showConnections')}
$('#controls').addEventListener('click',()=>{closeTray();closeVol()})
$('#home').addEventListener('click',()=>{closeTray();closeVol()})
function renderInput(raw){
 const el=$('#input')
 const text=typeof raw==='string'?raw:''
 if(el.textContent!==text)el.textContent=text
 if(text==='中'){
  el.dataset.lang='zh'
  el.title='输入法：中文（按 Shift 切换中/英）'
 }else if(text==='英'||text==='EN'){
  el.dataset.lang='en'
  el.title='输入法：英文（按 Shift 切换中/英）'
 }else if(text){
  el.dataset.lang='other'
  el.title='当前输入法：'+text
 }else{
  delete el.dataset.lang
  el.title=''
 }
}
on('input',v=>{renderInput(v);region()})
let connection,soundKey,soundState=null,volExit,volWheelClose,volDragging=false,volHover=false
function soundSvgPath(s){
 const arcs=['','M15 9a5 5 0 0 1 0 6','M18 6.5a8 8 0 0 1 0 11','M20.5 4a12 12 0 0 1 0 16']
 const level=Math.min(3,Math.ceil((s?.volume||0)/34))
 const waves=arcs.slice(0,level+1).join('')||arcs[1]
 return paths.speaker+(!s||s.muted||!level?paths.mute:waves)
}
function fillVolRange(val){
 volRange.value=String(val)
 volRange.style.setProperty('--fill',val+'%')
 volPct.textContent=val+'%'
}
function renderSound(s,fromInput=false){
 soundState=s?{volume:Math.max(0,Math.min(100,Math.round(s.volume||0))),muted:!!s.muted}:null
 const key=soundState?soundState.volume+':'+soundState.muted:'off'
 sound.disabled=!soundState
 if(!soundState){
  soundKey='off'
  sound.title='音频不可用'
  sound.replaceChildren(icon(paths.speaker+paths.mute,19))
  closeVol()
  return
 }
 const changed=key!==soundKey
 soundKey=key
 const muted=soundState.muted||soundState.volume===0
 sound.title=soundState.muted?`已静音（${soundState.volume}%） · 点击调音或滚动滚轮`:`音量 ${soundState.volume}% · 点击调音或滚动滚轮`
 if(changed||fromInput){
  const p=soundSvgPath(soundState)
  sound.replaceChildren(icon(p,19))
  volMute.replaceChildren(icon(p,17))
 }
 volMute.setAttribute('aria-pressed',String(muted))
 volMute.title=soundState.muted?'取消静音':'静音'
 if(!fromInput&&!volDragging&&!volRange.matches(':active'))fillVolRange(soundState.volume)
}
function positionVolPop(){
 if(volPop.hidden)return
 const sr=sound.getBoundingClientRect()
 const pw=volPop.offsetWidth||232
 const ir=island.getBoundingClientRect()
 const islandRight=state>0?ir.right:(innerWidth+shapes[0][0])/2
 let left=Math.round(sr.left+sr.width/2-pw/2)
 left=Math.min(innerWidth-pw-8,Math.max(8,left))
 if(left<islandRight+8&&innerWidth-pw-8>=islandRight+8)left=Math.min(innerWidth-pw-8,Math.round(islandRight+8))
 volPop.style.left=left+'px'
 volPop.style.right='auto'
}
function closeVol(){
 clearTimeout(volExit);clearTimeout(volWheelClose)
 if(volPop.hidden)return
 volPop.hidden=true;sound.setAttribute('aria-expanded','false');visibility()
}
function openVol(autoCloseMs=0){
 if(!soundState)return
 closeTray()
 clearTimeout(volExit);clearTimeout(volWheelClose)
 volPop.hidden=false;sound.setAttribute('aria-expanded','true')
 fillVolRange(soundState.volume)
 positionVolPop()
 visibility()
 if(autoCloseMs>0){
  volWheelClose=setTimeout(()=>{if(!volHover&&!volDragging)closeVol()},autoCloseMs)
 }
}
function stepVolume(deltaY){
 if(!soundState||!deltaY)return
 const step=5
 const base=soundState.volume
 const next=Math.max(0,Math.min(100,base+(deltaY<0?step:-step)))
 const muted=next===0?soundState.muted:false
 renderSound({volume:next,muted},true)
 fillVolRange(next)
 send('volume',next)
 if(volPop.hidden)openVol(1500)
 else{
  clearTimeout(volWheelClose)
  if(!volHover&&!volDragging)volWheelClose=setTimeout(()=>{if(!volHover&&!volDragging)closeVol()},1500)
 }
}
sound.onclick=()=>{if(volPop.hidden)openVol();else closeVol()}
sound.addEventListener('wheel',e=>{if(!soundState)return;e.preventDefault();stepVolume(e.deltaY)},{passive:false})
volPop.addEventListener('wheel',e=>{if(!soundState)return;e.preventDefault();stepVolume(e.deltaY)},{passive:false})
volPop.addEventListener('mouseenter',()=>{volHover=true;clearTimeout(volExit);clearTimeout(volWheelClose)})
volPop.addEventListener('mouseleave',()=>{volHover=false;if(!volDragging)volExit=setTimeout(closeVol,420)})
sound.addEventListener('mouseenter',()=>{clearTimeout(volExit)})
sound.addEventListener('mouseleave',()=>{if(!volPop.hidden&&!volDragging)volExit=setTimeout(closeVol,680)})
volMute.onclick=()=>{if(soundState)send('mute')}
volRange.onpointerdown=()=>{volDragging=true;clearTimeout(volExit);clearTimeout(volWheelClose)}
window.addEventListener('pointerup',()=>{
 if(!volDragging)return
 volDragging=false
 if(!volHover&&!volPop.hidden)volExit=setTimeout(closeVol,500)
})
volRange.oninput=()=>{
 const val=Math.max(0,Math.min(100,Math.round(volRange.valueAsNumber)))
 fillVolRange(val)
 renderSound({volume:val,muted:val>0?false:!!soundState?.muted},true)
 send('volume',val)
}
window.addEventListener('blur',()=>{closeVol();closeTray()})
window.addEventListener('keydown',e=>{if(e.key==='Escape'){closeVol();closeTray()}})
window.addEventListener('resize',()=>{if(!volPop.hidden){positionVolPop();region()}})
on('stats',s=>{
 const speed=b=>b>=1073741824?(b/1073741824).toFixed(1)+' GB/s':
  b>=1048576?(b/1048576).toFixed(1)+' MB/s':Math.round((b||0)/1024)+' KB/s'
 const state=s.wifi?'wifi':s.online?'ethernet':'offline'
 if(connection!==state){
  connection=state
  $('#network').title=(s.wifi?'Wi-Fi':s.online?'以太网':'离线')+' · 网络与蓝牙设置'
  $('#network').replaceChildren(icon(paths[state],19))
 }
 upRate.lastChild.data=speed(s.up);downRate.lastChild.data=speed(s.down)
 renderInput(s.input)
 const hasBatt=s.battery!=null
 power.hidden=!hasBatt
 if(hasBatt){
  const level=Math.max(0,Math.min(100,Math.round(s.battery)))
  const plugged=!!s.charging||!!s.ac
  power.dataset.state=s.charging?'charging':s.ac?'ac':level<=20?'low':'normal'
  power.title=s.charging?`充电中 · ${level}%`:s.ac?`已接通电源 · ${level}%`:`电量 ${level}%`
  power.setAttribute('aria-label',power.title)
  fill.style.transform='scaleX('+(level/100)+')'
  bolt.hidden=!plugged
  const label=level+'%'
  if(pct.textContent!==label)pct.textContent=label
 }
})
on('sound',s=>renderSound(s))
$('#controls').append(icon('M3 7h4m5 0h9M3 17h9m5 0h4M7 7a2.5 2.5 0 1 0 5 0a2.5 2.5 0 1 0-5 0M12 17a2.5 2.5 0 1 0 5 0a2.5 2.5 0 1 0-5 0'))
trayBtn.append(icon('M5 14l7-7 7 7M8 18h.2M12 18h.2M16 18h.2'))
let trayExit,preferOverflow=false
function closeTray(){
 clearTimeout(trayExit)
 preferOverflow=false;tray.hidden=true;trayBtn.setAttribute('aria-expanded',false);visibility()
}
function requestTray(){
 closeVol()
 tray.hidden=false;trayBtn.setAttribute('aria-expanded',true)
 tray.textContent='正在读取托盘…';send('tray');visibility()
}
trayBtn.onclick=()=>tray.hidden?requestTray():closeTray()
tray.onmouseenter=trayBtn.onmouseenter=()=>clearTimeout(trayExit)
tray.onmouseleave=()=>{trayExit=setTimeout(closeTray,380)}
trayBtn.onmouseleave=()=>{if(!tray.hidden)trayExit=setTimeout(closeTray,850)}
on('tray',({items,canExpand})=>{
 if(tray.hidden)return
 tray.replaceChildren()
 const head=create('div','between'),reload=create('button','trayLink','刷新')
 reload.onclick=requestTray
 const list=create('div','trayList'),tabs=create('div','trayTabs')
 tabs.role='group';tabs.ariaLabel='系统托盘'
 const pinned=items.filter(item=>!item.hidden),overflow=items.filter(item=>item.hidden)
 function show(hidden){
  preferOverflow=hidden
  const group=hidden?overflow:pinned
  for(const b of tabs.children)b.ariaPressed=String(b.dataset.hidden===String(hidden))
  list.replaceChildren()
  list.scrollTop=0
  for(const item of group){
   const b=create('button','trayApp'),text=create('span','flex')
   const label=create('strong','ell',item.title)
   text.append(label)
   if(item.status)text.append(create('span','ell',item.status))
   if(item.source&&sources[item.source]){
    tint(b,item.source);b.append(emblem(item.source,18))
   }else b.append(create('span','trayInitial',Array.from(item.title)[0].toUpperCase()))
   b.append(text)
   b.title=item.tip
   b.ariaLabel=[item.title,item.status].filter(Boolean).join('，')
   b.onclick=()=>{
    if(!item.canOpen)return hint('此图标无法直接打开')
    send('trayItem',{key:item.key,menu:false});closeTray()
   }
   b.oncontextmenu=e=>{
    e.preventDefault()
    if(!item.canMenu)return hint(item.canOpen?'此图标不支持右键菜单，可左键打开应用':'此图标不支持右键菜单')
    send('trayItem',{key:item.key,menu:true});closeTray()
   }
   list.append(b)
  }
 }
 for(const [hidden,label,entries] of [[false,'任务栏',pinned],[true,'隐藏',overflow]]){
  const b=create('button','',label+' '+entries.length)
  b.disabled=!entries.length
  b.dataset.hidden=hidden
  b.onclick=()=>{show(hidden);visibility()}
  tabs.append(b)
 }
 head.append(tabs,reload)
 show(!pinned.length||preferOverflow&&overflow.length>0)
 if(!items.length)list.append(create('p','trayLabel',canExpand?'暂无图标，可展开系统隐藏图标后刷新。':'暂无图标，可在任务栏设置中管理。'))
 const footer=create('div','between')
 if(canExpand){
  const more=create('button','trayLink','展开系统隐藏图标')
  more.onclick=()=>{preferOverflow=true;more.disabled=true;more.textContent='正在读取…';send('expandTray')}
  footer.append(more)
 }
 const settings=create('button','trayLink','任务栏设置 ↗')
 settings.onclick=()=>{closeTray();send('traySettings')}
 footer.append(settings)
 tray.append(head,list,footer);visibility()
})
function clearHint(){
 clearTimeout(tip);$('output').hidden=true;visibility()
}
function hint(text){
 clearTimeout(tip);$('output').textContent=text;$('output').hidden=false;visibility()
 tip=setTimeout(clearHint,2400)
}
on('hint',hint)
on('clearHint',clearHint)
on('focusState',({phase,minutes})=>{
 if(phase==='Running'&&!hover&&!(items[index]?.priority>0))dismiss()
 if(phase==='Finished'&&!policy.dnd)hint(minutes+' 分钟专注完成'+(items.length?' · '+items.length+' 条未读':''))
})
const bars=new ResizeObserver(region)
bars.observe($('#left'));bars.observe($('#right'))
ready(region)
