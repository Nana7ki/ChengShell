import {$,create,on,send,image,icon,ready} from '../shared/bridge.js'
import {channel,sources,emblem,tint} from '../shared/channels.js'
import {refreshWireless} from './wireless.js'
import {mountTimer} from '../shared/focus.js'
const defaults={widgetsLocked:false,floating:true,autoHide:true,reserveTopBar:false,hideDesktopIcons:true,suppressNativeToasts:true,stageEnabled:true,stagePinned:true,stageSide:'left',stageWidth:252}
let cfg=defaults,plugins=[],installedApps=[],pinnedList=[]
const moon='M20.5 14A9 9 0 0 1 10 3.5a9 9 0 1 0 10.5 10.5Z'
const sun='M17 12a5 5 0 1 1-10 0 5 5 0 0 1 10 0M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5'
$('header [data-send]').append(icon('M6 6l12 12M18 6 6 18',16))
function fill(input){
 const min=Number(input.min),max=Number(input.max||100)
 input.style.setProperty('--fill',100*(input.valueAsNumber-min)/(max-min)+'%')
}
const setting=(key,data)=>send('settings',{key,data})
const marks={
 wall:'M3 5h18v14H3zM3 16l5-5 4 4 3-3 6 6M15 9h.1',
 glass:'M12 3 2 8l10 5 10-5-10-5ZM2 12l10 5 10-5M2 16l10 5 10-5',
 layout:'M3 4h18v16H3zM3 10h18M10 10v10',
 audio:'M11 5 6 9H3v6h3l5 4ZM15.5 8.5a5 5 0 0 1 0 7M18.5 6a8.5 8.5 0 0 1 0 12',
 desktop:'M3 4h18v12H3zM12 16v4M8 20h8',
 pins:'M8 3H16M9 3v6l-4 5h14l-4-5V3M12 14v7',
 inbox:'M6 8a6 6 0 1 1 12 0c0 7 3 9 3 9H3s3-2 3-9M10 21a2 2 0 0 0 4 0',

 stage:'M3.5 5.5h5v13h-5zM11.5 5.5h9v13h-9z',

}
document.querySelectorAll('section h2').forEach(h=>{
 const path=marks[h.dataset.icon]
 if(path)h.prepend(icon(path,17))
})
function toggle(node,key){
 const b=create('button','switch');b.ariaLabel=node.textContent
 b.onclick=()=>setting(key,!cfg[key]);node.append(b)
}
document.querySelectorAll('[data-toggle]').forEach(n=>toggle(n,n.dataset.toggle))
const sliders=[
 ['blur','玻璃柔光',0,56,1,'px'],['opacity','不透明度',40,100,1,'%'],['radius','圆角',8,36,1,'px'],
 ['warmth','暖色滤镜',0,100,1,'%'],['size','图标尺寸',32,64,1,'px'],['zoom','鱼眼倍率',1,2,.01,'×'],
 ['stageWidth','轨道宽度',176,272,4,'px']
]
const queuedSliders=new Set()
sliders.forEach(([key,label,min,max,step,suffix],i)=>{
 const row=create('label',''),slider=create('input','flex'),out=create('span','')
 Object.assign(slider,{type:'range',min,max,step,id:key})
 let frame=0,value,last=-Infinity
 function flush(){
  if(!queuedSliders.delete(key))return
  if(frame)cancelAnimationFrame(frame)
  frame=0;last=performance.now()
  setting(key,value)
 }
 slider.oninput=()=>{
  fill(slider);out.textContent=slider.value+suffix
  // Commit isolated inputs immediately. A host echo must not replace a queued drag sample.
  value=slider.valueAsNumber;queuedSliders.add(key)
  if(performance.now()-last>=16)flush()
  else if(!frame)frame=requestAnimationFrame(flush)
 }
 slider.onchange=flush
 row.append(create('span','',label),slider,out);$(i<4?'#material':i<6?'#geometry':'#stageGeo').append(row)
})
function selectTab(idx){
 document.querySelectorAll('nav button').forEach((b,i)=>b.setAttribute('aria-pressed',i===idx))
 document.querySelectorAll('section').forEach((s,i)=>s.hidden=i!==idx)
 $('.scroll').scrollTop=0
 if(idx===1){$('#systemScroll').scrollTop=0;refreshWireless()}
}
document.querySelectorAll('nav button').forEach((b,i)=>b.onclick=()=>selectTab(i));selectTab(0)
on('showFocus',()=>selectTab(2))

on('showConnections',()=>{
 selectTab(1)
 const area=$('#connections')
 if(!matchMedia('(prefers-reduced-motion: reduce)').matches)
  area.animate([{boxShadow:'0 0 0 2px var(--cs-accent)'},{boxShadow:'0 0 0 2px transparent'}],{duration:850})
})
$('#mode').onclick=()=>setting('dark',!cfg.dark)
document.querySelectorAll('#stageSide button').forEach(b=>b.onclick=()=>setting('stageSide',b.dataset.side))
function list(){
 $('#plugins').replaceChildren()
 for(const p of plugins){
  const row=create('div','plugin'),b=create('button','switch')
  b.setAttribute('aria-pressed',!cfg.disabled?.includes(p.id));b.disabled=!cfg.plugins
  b.onclick=()=>send('toggle',p.id);b.ariaLabel=p.name
  const name=create('div','');name.append(create('h3','',p.name),create('span','small',p.id))
  row.append(name,b);$('#plugins').append(row)
 }
}
on('plugins',v=>{plugins=v;list()})
function material({config:c,palette:p,armed}){
 const prev=cfg
 cfg=armed==null?{...prev,...c}:{...defaults,...c}
 if(prev.dark!==c.dark)$('#mode').replaceChildren(icon(c.dark?sun:moon,16),c.dark?'浅色':'深色')
 $('#color').textContent=p.accent+'  ·  实际不透明度 '+Math.round(p.opacity*100)+'%'
 $('#color').title='为保证正文对比度，自动提升玻璃底色不透明度'
 syncSliders(c)
 if(armed==null)return
 $('#guard').dataset.armed=armed
 $('#guard').textContent=armed?'独立守护已连接 · Ctrl + Alt + R 紧急还原':'独立守护未连接，以上接管偏好未生效'
 document.querySelectorAll('[data-toggle]').forEach(n=>n.lastChild.setAttribute('aria-pressed',!!cfg[n.dataset.toggle]))
 $('[data-toggle=replace] button').disabled=!armed
 document.querySelectorAll('#stageSide button').forEach(b=>b.setAttribute('aria-pressed',String(b.dataset.side===(cfg.stageSide||'left'))))
 if(prev.plugins!==c.plugins||JSON.stringify(prev.disabled)!==JSON.stringify(c.disabled))list()
 if(JSON.stringify(prev.pins)!==JSON.stringify(c.pins))renderPinApps()

}
on('material',material)
on('style',material)
function syncSliders(c){
 sliders.forEach(([key,,,,,suffix])=>{
  const s=$('#'+key)
  if(!queuedSliders.has(key)&&!s.matches(':active')){s.value=c[key];fill(s);s.nextSibling.textContent=c[key]+suffix}
 })
}
on('wallpaper',({thumb})=>{
 for(const img of [$('#wallThumb'),$('#wash')]){
  if(thumb&&img.getAttribute('src')!==thumb)img.src=thumb
  img.hidden=!thumb
 }
 $('#wallCard strong').textContent=thumb?'跟随当前壁纸':'未读取到壁纸'
})
function renderPinApps(){
 const box=$('#pinApps')
 if(!box)return
 const q=($('#pinSearch')?.value||'').trim().toLowerCase()
 const pinnedSet=new Set((cfg.pins||[]).map(p=>p.toLowerCase()))
 const merged=[]
 const seen=new Set()
 for(const p of pinnedList){
  const key=p.target.toLowerCase()
  if(seen.has(key))continue
  seen.add(key)
  merged.push({target:p.target,name:p.name,icon:p.icon,search:(p.name+' '+p.target).toLowerCase(),pinned:true})
 }
 for(const a of installedApps){
  const key=a.target.toLowerCase()
  if(seen.has(key))continue
  seen.add(key)
  merged.push({...a,pinned:pinnedSet.has(key)})
 }
 const filtered=(q?merged.filter(a=>a.search.includes(q)||a.name.toLowerCase().includes(q)):merged).slice(0,q?40:28)
 box.replaceChildren()
 for(const app of filtered){
  const row=create('div','pinRow')
  const act=create('button',app.pinned?'primary':'',app.pinned?'已固定':'＋ 固定')
  act.setAttribute('aria-pressed',!!app.pinned)
  act.title=app.pinned?'点击从 Dock 取消固定':'点击固定到 Dock'
  act.onclick=()=>send('togglePin',app.target)
  row.append(image(app.icon,app.name),create('span','flex ell',app.name),act)
  box.append(row)
 }
}
$('#pinSearch').oninput=renderPinApps
on('apps',v=>{installedApps=v||[];renderPinApps()})
on('pins',v=>{pinnedList=v||[];renderPinApps()})
on('openPinManager',()=>{
 selectTab(1)
 requestAnimationFrame(()=>{
  $('#pinSearch')?.scrollIntoView({block:'center'})
  $('#pinSearch')?.focus()
 })
})
let endpoints=''
on('mixer',m=>{
 const key=JSON.stringify(m.devices)
 if(endpoints!==key){endpoints=key;$('#output').replaceChildren(...m.devices.map(d=>new Option(d.label,d.id)))}
 $('#output').value=m.current;$('#mute').textContent=m.muted?'取消静音':'静音'
 if(!$('#volume').matches(':active')){$('#volume').value=m.volume;fill($('#volume'));$('#vol').textContent=m.volume+'%'}
})
$('#output').onchange=e=>send('output',e.target.value)
on('brightness',b=>{
 const slider=$('#brightness')
 slider.disabled=b==null;slider.value=b??0;fill(slider)
 $('#bright').textContent=b==null?'不可用':b+'%'
})
for(const [key,out] of [['volume','vol'],['brightness','bright']]){
 const n=$('#'+key)
 n.oninput=()=>{fill(n);$('#'+out).textContent=n.value+'%';if(key==='volume')send(key,+n.value)}
 if(key==='brightness')n.onchange=()=>send(key,+n.value)
}
let counts={},policy={global:'Allow',sources:{},preferences:{}}
const controls=new Map()
mountTimer($('#session'))
function options(card,key,name){
 const group=create('div','modes')
 group.role='group';group.ariaLabel=name;card.dataset.source=key
 for(const [mode,label] of Object.entries({Allow:key==='all'?'按来源':'提醒',Silent:'仅未读',Blocked:'屏蔽'})){
  const b=create('button','',label)
  b.dataset.mode=mode
  b.onclick=()=>send('delivery',{source:key,mode})
  group.append(b)
 }
 card.append(group)
 return mode=>{for(const b of group.children)b.ariaPressed=String(b.dataset.mode===mode)}
}
const globalMode=options($('#quiet'),'all','全局免打扰')
$('#quiet span').prepend(icon(moon,16))
for(const [key,{name}] of Object.entries(sources)){
 const card=create('div','source row'),info=create('div','flex'),status=create('span','small')
 const count=create('span','count')
 tint(card,key);info.append(create('strong','',name),status)
 card.append(emblem(key,20),info,count);$('#channels').append(card)
 controls.set(key,{status,count,select:options(card,key,name)})
}
function updateChannels(){
 globalMode(policy.global)
 $('.policyHelp').textContent={
  Allow:'按下面的设置接收。专注时只弹出确认和异常提醒。',
  Silent:'全局静音中，已允许的消息只记未读。',
  Blocked:'已暂停接收所有新消息，原有未读保留。'
 }[policy.global]
 let total=0
 for(const [key,{status,count,select}] of controls){
  const number=counts[key]||0
  total+=number;count.textContent=number||'';count.title=number+' 条未读'
  count.classList.toggle('busy',number>0)
  select(policy.preferences[key]||'Allow')
  status.textContent=({Allow:'弹出提醒',PriorityOnly:'仅重要提醒',Silent:'只记未读',DoNotDisturb:'全局静音',Blocked:'已屏蔽'})[policy.sources[key]||'Allow']
 }
 $('#queued').textContent=total+' 条未读'
}
on('policy',v=>{policy=v;updateChannels()})
channel.onmessage=e=>{if(e.data?.type==='counts'){counts=e.data.value;updateChannels()}}
channel.postMessage({type:'request'})
updateChannels()
on('shortcuts',v=>{
 $('footer span:last-child').textContent=v.panel
 $('#stageShortcut').textContent=v.stage?'（'+v.stage+' 切换）':''
 const stageToggle=$('[data-toggle=stageEnabled]')
 stageToggle.querySelector('button').ariaLabel=stageToggle.textContent
})

on('show',()=>{
 if(!$('.system').hidden)refreshWireless()
 channel.postMessage({type:'request'})
 $('main').animate([{transform:'translateX(22px)',opacity:.5},{}],{duration:280,easing:'cubic-bezier(.16,1,.3,1)'})
})
ready()
