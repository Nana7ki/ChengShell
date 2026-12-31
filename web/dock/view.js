import {retreat as createRetreat} from '../shared/retreat.js'
import {$,create,send,command,image,icon,on,measure,syncRegion,ready} from '../shared/bridge.js'
import {driver,Spring,gaussian,frameProbe} from '../shared/spring.js'

import {badgeAnchor} from './badge.js'

const shelf=$('#shelf'),plate=$('#plate'),rail=$('#rail'),preview=$('#preview')
const favorites=new Set()
let privateCapture=false
on('privateCapture',enabled=>{
 if(enabled!==true)return
 privateCapture=true
 if(hot&&!preview.hidden)details(hot,menuOpen)
})
const PIN_ICON='M8 3H16M9 3v6l-4 5h14l-4-5V3M12 14v7'
const STAR_ICON='M12 3.5l2.6 5.3 5.9.8-4.3 4.1 1 5.8L12 16.7 6.8 19.5l1-5.8-4.3-4.1 5.9-.8z'
let windows=[],pins=[],launcherItems=[],tiles=[],cfg={size:48,zoom:1.55},unread=[],size=48
let mouse=null,hoverTimer,hideTimer,hot,drag=-1,menuOpen=false,baseWidth=0
let aimPending=false,expandedHit=false
function canonical(t){
 if(!t)return ''
 const lower=String(t).toLowerCase()
 return lower.startsWith('shell:appsfolder\\')||lower==='explorer.exe'?lower:lower.replace(/[\\\/]+$/,'')
}
function isInLauncher(target){
 const key=canonical(target)
 return !!key&&launcherItems.some(x=>canonical(x)===key)
}
function groupKey(w){return canonical(w.target)||w.name.toLowerCase()}

// Invert the settled rail, not the moving DOM. At either end, a stationary
// pointer must see the same Gaussian weights throughout the spring motion.
function aim(){
 aimPending=false
 if(mouse==null){
  for(const t of tiles)t.spring.target=1
  return
 }
 let low=-baseWidth/2,high=baseWidth/2
 const gain=cfg.zoom-1,sigma=(size+7)*1.05,target=mouse-innerWidth/2
 for(let pass=0;pass<12;pass++){
  const x=(low+high)/2
  let projected=x
  for(const t of tiles){
   const d=x-t.center,extra=gain*gaussian(d,sigma)
   t.spring.target=1+extra
   projected+=extra*Math.max(-size/2,Math.min(size/2,d))
  }
  if(projected<target)low=x
  else high=x
 }
}
function anchor(){
 if(preview.hidden||!hot)return
 const r=hot.el.getBoundingClientRect()
 const middle=r.x+r.width/2
 const width=preview.offsetWidth
 preview.style.left=Math.max(24,Math.min(innerWidth-width-24,middle-width/2))+'px'
 // Reserve the tallest possible neighbour even if a context menu opens
 // mid-spring. The pointer can cross the gap during the leave grace period.
 const bottom=24+size*(1+1.14*(cfg.zoom-1))+9
 preview.style.bottom=bottom+'px'
 preview.style.maxHeight=Math.min(220,innerHeight-bottom-6)+'px'
}
const sample=frameProbe('__dockPerf')
const slide=createRetreat(shelf,region)
let sep,covered=false,over=false,away=false,envelope
function paint(dt,now){
 const start=performance.now()
 // Coalesce pointer bursts into the upcoming frame. Include the complete
 // projection in the work probe, even on high-polling-rate mice.
 if(aimPending)aim()
 let total=0,moving=false
 for(const t of tiles){
  t.scale=Math.min(cfg.zoom,Math.max(1,t.spring.moving?t.spring.step(dt):t.spring.x))
  t.extra=(t.scale-1)*size
  total+=t.extra
  moving ||= t.spring.moving
 }
 let shift=-total/2
 const maxZoom=Math.max(1,cfg.zoom||1)
 // The native backdrop stays on the resting shelf. Only the translucent
 // WebView surface grows to keep both end tiles supported.
 plate.style.transform='scaleX('+(1+total/(baseWidth+24))+')'
 for(const t of tiles){
  if(sep&&t===tiles[pins.length+1])sep.style.transform='translate3d('+shift+'px,0,0)'
  const tx=shift+t.extra/2,ty=-t.extra*.14
  const x=Math.round(tx*100),y=Math.round(ty*100),scale=Math.round((t.scale/maxZoom)*10000)
  if(x!==t.x||y!==t.y||scale!==t.zoom){
   // Render each tile at maxZoom layout size and downscale so peak fisheye stays <= 1:1 raster sharp.
   t.el.style.transform='translate3d('+x/100+'px,'+y/100+'px,0) scale('+scale/10000+')'
   t.x=x;t.y=y;t.zoom=scale
  }
  shift+=t.extra
 }
 if(!moving&&!over&&mouse==null&&expandedHit&&preview.hidden){
  expandedHit=false;region()
 }
 if(now!=null)sample(now,start,moving)
 return moving
}
const frame=driver(paint)
function region(){
 if(slide.clipped)return syncRegion([],[])
 const card=measure([preview])
 // Use the destination even during the reveal transition.
 const w=baseWidth+24,h=size+25
 const radius=parseFloat(getComputedStyle(shelf).borderTopLeftRadius)||0
 const rest=[(innerWidth-w)/2,innerHeight-h-9,w,h,radius]
 syncRegion([expandedHit?envelope:rest,...card],away?[]:[rest,...card])
}
function auto(){
 const next=!!cfg.autoHide&&covered&&!over&&preview.hidden&&drag<0
 if(away===next)return
 away=next
 slide.set(away)
}
on('dodge',({bottom})=>{covered=bottom===true;auto()})
function cancel(){clearTimeout(hideTimer)}
function enter(){
 cancel();over=true
 const expand=!expandedHit
 expandedHit=true
 auto()
 if(expand)region()
}
function hide(refresh=true){
 clearTimeout(hoverTimer);hot=null;menuOpen=false
 if(!preview.hidden){preview.hidden=true;if(refresh)region()}
}
function leave(){
 clearTimeout(hoverTimer);cancel()
 hideTimer=setTimeout(()=>{over=false;mouse=null;hide(false);aim();frame();auto();if(!away)region()},260)
}
shelf.onmouseenter=enter
shelf.onmousemove=e=>{
 enter()
 if(mouse!==e.clientX){mouse=e.clientX;aimPending=true;frame()}
}
shelf.onmouseleave=leave
preview.onmouseenter=enter
preview.onmouseleave=leave
function action({id,instance},action='focus',pin){send('window',{id,instance,action,pin});hide();leave()}
function tool(title,path,click){
 const b=create('button','')
 b.title=b.ariaLabel=title;b.append(icon(path,15));b.onclick=click
 return b
}
function toggleDockPin(t){
 if(t.pin>=0){send('pin',{index:t.pin,to:-1});hide();leave();return}
 if(t.group.length){action(t.group[0],'pin');return}
 if(t.target){send('togglePin',t.target);hide();leave()}
}
function toggleLauncherPin(t){
 if(t.target){send('launcherToggle',t.target);hide();leave();return}
 if(t.group.length){action(t.group[0],'launcher')}
}
function details(t,menu=false){
 if(!t.el.isConnected)return
 cancel();clearTimeout(hoverTimer);hot=t;menuOpen=menu
 const head=create('div','head')
 head.append(create('h3','ell',t.label+(t.group.length>1?' · '+t.group.length:'')))
 if(t!==tiles[0]){
  const pinned=t.pin>=0
  const pinBtn=tool(pinned?'已固定到任务栏 · 点击取消':'固定到任务栏（关闭窗口后保留）',PIN_ICON,()=>toggleDockPin(t))
  pinBtn.classList.add('pin-toggle')
  pinBtn.dataset.action='head-pin'
  pinBtn.setAttribute('aria-pressed',String(pinned))
  head.append(pinBtn)
 }
 preview.replaceChildren(head)
 const sorted=[...t.group].sort((a,b)=>Number(favorites.has(b.id))-Number(favorites.has(a.id)))
 for(const w of sorted){
  const row=create('div','between'),open=create('button','row flex')
  open.append(dockIcon(w.icon,w.name),create('span','ell',privateCapture?'已隐藏标题':w.title))
  if(!privateCapture)open.title='切换到 '+w.title
  open.onclick=()=>action(w)
  row.append(open)
  if(t.group.length>1){
   const favored=favorites.has(w.id)
   const promote=tool(favored?'取消靠前显示':'在预览列表中靠前显示','M12 19V5M5 12l7-7 7 7',()=>{
    if(favored)favorites.delete(w.id);else favorites.add(w.id)
    details(t,menu);preview.scrollTop=0
   })
   promote.setAttribute('aria-pressed',String(favored))
   row.append(promote)
  }
  const min=tool('最小化','M5 12h14',()=>action(w,'min'))
  const close=tool('关闭窗口','M6 6l12 12M18 6 6 18',()=>action(w,'close'))
  close.classList.add('close')
  row.append(min,close);preview.append(row)
 }
 if(menu){
  if(t===tiles[0]){
   const b=create('button','manage','管理固定应用')
   b.onclick=()=>{send('managePins');hide();leave()}
   preview.append(b)
  }else{
   const actions=create('div','menu-actions')
   const dockPinned=t.pin>=0
   const dockBtn=create('button','manage menu-btn'+(dockPinned?' active-item':''))
   dockBtn.dataset.action='dock-pin'
   dockBtn.setAttribute('aria-pressed',String(dockPinned))
   dockBtn.append(icon(PIN_ICON,14),create('span','',dockPinned?'取消固定任务栏':'固定到任务栏'))
   dockBtn.onclick=()=>toggleDockPin(t)
   actions.append(dockBtn)

   const inLauncher=isInLauncher(t.target)
   const launcherBtn=create('button','manage menu-btn'+(inLauncher?' active-item':''))
   launcherBtn.dataset.action='launcher-pin'
   launcherBtn.setAttribute('aria-pressed',String(inLauncher))
   launcherBtn.append(icon(STAR_ICON,14),create('span','',inLauncher?'移出启动台首页':'置顶到启动台'))
   launcherBtn.onclick=()=>toggleLauncherPin(t)
   actions.append(launcherBtn)

   preview.append(actions)
  }
 }
 preview.hidden=false;anchor();region()
}
// Flat, transparent system glyphs can vanish against a matching shelf.
// Inspect a tiny alpha-weighted thumbnail on decode, never in the spring.
const sampleIcon=document.createElement('canvas')
sampleIcon.width=sampleIcon.height=16
const context=sampleIcon.getContext('2d',{willReadFrequently:true})
function dockIcon(url,label){
 const node=image(url,label)
 if(node instanceof HTMLImageElement && context && url.startsWith('data:image/'))node.onload=()=>{
  context.clearRect(0,0,16,16)
  context.drawImage(node,0,0,16,16)
  const pixels=context.getImageData(0,0,16,16).data
  if(node.parentElement?.classList.contains('glyph')){
   const [x,y]=badgeAnchor(pixels,16)
   node.parentElement.style.setProperty('--badge-x',x*100+'%')
   node.parentElement.style.setProperty('--badge-y',y*100+'%')
  }
  let weight=0,dark=0,light=0
  for(let i=0;i<pixels.length;i+=4){
   const alpha=pixels[i+3]
   weight+=alpha
   if(Math.max(pixels[i],pixels[i+1],pixels[i+2])<85)dark+=alpha
   if(Math.min(pixels[i],pixels[i+1],pixels[i+2])>190)light+=alpha
  }
  if(dark>weight*.9)node.classList.add('ink-dark')
  if(light>weight*.9)node.classList.add('ink-light')
 }
 return node
}
function add(label,url,group,pin=-1,source=null,target='',key=''){
 const el=create('button','tile'),glyph=create('span','glyph')
 const t={el,label,group,pin,url,target:target||group[0]?.target||'',key:key||label.toLowerCase(),source:source||group[0]?.source,spring:new Spring(1,5,.81)}
 if(!tiles.length){
  el.classList.add('start')
  glyph.append(icon('M4 4h6v6H4z M14 4h6v6h-6z M4 14h6v6H4z M14 14h6v6h-6z',28))
 }else glyph.append(dockIcon(url,label))
 el.append(glyph);el.setAttribute('aria-label',label)
 el.onclick=()=>{
  if(t.group.length>1)return details(t)
  if(t.group.length)return action(t.group[0],t.group[0].active?'min':'focus',pins[pin]?.target)
  if(pin>=0)send('openPin',pins[pin].target);else command('launcher')
 }
 el.oncontextmenu=()=>details(t,true)
 el.onmouseenter=()=>{
  if(hot!==t||preview.hidden){
   hide();hot=t;hoverTimer=setTimeout(()=>details(t),310)
  }
 }
 el.onmouseleave=()=>{if(hot===t&&preview.hidden)clearTimeout(hoverTimer)}
 if(pin>=0){
  el.draggable=true
  el.ondragstart=e=>{hide();drag=pin;e.dataTransfer.setData('text/plain',String(pin))}
  el.ondragend=()=>{drag=-1;shelf.classList.remove('drop');auto()}
  el.ondrop=e=>{if(drag>=0){send('pin',{index:drag,to:pin});e.preventDefault();e.stopPropagation();drag=-1}}
 }
 rail.append(el);tiles.push(t)
}
function badges(){
 for(const t of tiles){
  t.el.classList.toggle('unread',!!t.source&&unread.includes(t.source))
  t.el.classList.toggle('running',!!t.group.length)
  t.el.classList.toggle('active',t.group.some(w=>w.active))
 }
}
function draw(reset=false){
 const groups=new Map()
 for(const w of windows){
  const key=groupKey(w)
  if(!groups.has(key))groups.set(key,[])
  groups.get(key).push(w)
 }
 for(const id of favorites)if(!windows.some(w=>w.id===id))favorites.delete(id)
 const fixed=pins.map(p=>{
  const targetKey=canonical(p.target)
  let matchKey=targetKey&&groups.has(targetKey)?targetKey:null
  if(!matchKey){
   const nameKey=p.name.toLowerCase()
   for(const [k,g] of groups){
    if(k===nameKey||g[0].name.toLowerCase()===nameKey){matchKey=k;break}
   }
  }
  const group=matchKey?groups.get(matchKey):[]
  if(matchKey)groups.delete(matchKey)
  return group
 })
 // Z-order and title changes shouldn't restart the animation or dismiss the card.
 const running=tiles.slice(pins.length+1)
 if(tiles.length&&!reset&&groups.size===running.length&&running.every(t=>groups.has(t.key))){
  let refreshCard=false
  for(const t of tiles.slice(1)){
   const group=t.pin>=0?fixed[t.pin]:groups.get(t.key)
   const url=group[0]?.icon||pins[t.pin]?.icon
   if(hot===t&&!preview.hidden){
    refreshCard=group.length!==t.group.length||group.some((w,i)=>
     w.instance!==t.group[i].instance||w.id!==t.group[i].id||w.title!==t.group[i].title||w.icon!==t.group[i].icon)
   }
   if(t.url!==url){
    t.el.firstChild.removeAttribute('style')
    t.el.firstChild.replaceChildren(dockIcon(url,t.label));t.url=url
   }
   t.group=group;t.target=pins[t.pin]?.target||group[0]?.target||t.target;t.source=pins[t.pin]?.source||group[0]?.source
  }
  badges()
  if(refreshCard)details(hot,menuOpen)
  return
 }
 hide(false);rail.replaceChildren();tiles=[]
 add('启动台',null,[])
 pins.forEach((p,i)=>add(p.name,fixed[i][0]?.icon||p.icon,fixed[i],i,p.source,p.target,canonical(p.target)||p.name.toLowerCase()))
 if(groups.size)rail.append(create('div','sep'))
 for(const [key,group] of groups.entries())add(group[0].name,group[0].icon,group,-1,group[0].source,group[0].target||'',key)
 resize();badges();auto()
}
function resize(){
 sep=$('.sep')
 const gaps=(tiles.length-1)*7+(sep?14:0)
 size=Math.min(cfg.size,Math.max(1,(innerWidth-72-gaps)/(tiles.length+4*(cfg.zoom-1))))
 baseWidth=tiles.length*size+gaps
 send('shelfWidth',baseWidth+24)
 shelf.style.width=(baseWidth+24)+'px'
 rail.style.setProperty('--tile',size+'px')
 rail.style.setProperty('--max-zoom',String(Math.max(1,cfg.zoom||1)))
 const w=Math.min(innerWidth-48,baseWidth+24+4*size*(cfg.zoom-1))
 const h=size*cfg.zoom+32+.14*size*(cfg.zoom-1)
 envelope=[(innerWidth-w)/2,innerHeight-h,w,h,0]
 shelf.style.height=(size+25)+'px'
 if(sep)sep.style.height=(size*.8)+'px'
 let x=-baseWidth/2
 for(const [i,t] of tiles.entries()){
  if(sep&&i===pins.length+1)x+=14
  t.center=x+size/2;t.zoom=-1;x+=size+7
 }
 aim()
 if(paint(0))frame()
 anchor();region()
}
on('pins',v=>{pins=v;draw(true)})
on('launcherItems',v=>{launcherItems=Array.isArray(v)?v:[];if(!preview.hidden&&hot)details(hot,menuOpen)})
on('windows',v=>{windows=v;draw()})
on('unread',v=>{unread=v;badges()})
on('material',({config:c})=>{
 const changed=c.size!==cfg.size||c.zoom!==cfg.zoom
 cfg={...cfg,...c}
 if(changed)resize()
})
on('style',({config:c})=>{
 const geometry=c.size!==cfg.size||c.zoom!==cfg.zoom
 cfg=c
 if(geometry)resize()
 auto()
})
shelf.ondragover=e=>{e.preventDefault();shelf.classList.add('drop')}
shelf.ondragleave=()=>shelf.classList.remove('drop')
shelf.ondrop=e=>{
 e.preventDefault();shelf.classList.remove('drop')
 if(e.dataTransfer.files.length)chrome.webview.postMessageWithAdditionalObjects({type:'drop'},[...e.dataTransfer.files])
}
window.onresize=resize;draw();ready(region)
