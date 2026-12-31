const transport=chrome.webview, bus=new EventTarget()
export const $=s=>document.querySelector(s)
export const send=(type,value)=>transport.postMessage({type,value})
export const on=(type,fn)=>bus.addEventListener(type,e=>fn(e.detail))
export const command=value=>send("command",value)
export const create=(tag,cls,text)=>{const n=document.createElement(tag);n.className=cls;if(text!=null)n.textContent=text;return n}
export function icon(path,size=18){
 const svg=document.createElementNS('http://www.w3.org/2000/svg','svg')
 svg.setAttribute('viewBox','0 0 24 24')
 svg.setAttribute('aria-hidden','true')
 svg.setAttribute('width',size);svg.setAttribute('height',size)
 const p=document.createElementNS(svg.namespaceURI,'path')
 p.setAttribute('d',path);svg.append(p);return svg
}
// A catalog can contain megabytes of PNGs. Keep metadata light and ask the
// owning view for each visible icon only once. No filesystem or network URL.
const catalogImages=new Map(),requestedImages=new Map()
let catalogObserver
function watchImage(node,id,apply){
 const cached=catalogImages.get(id)
 if(cached){apply(cached);return}
 node.style.visibility='hidden'
 const fetchIcon=()=>{
  if(catalogImages.has(id)){apply(catalogImages.get(id));return}
  const waiting=requestedImages.get(id)
  if(waiting){waiting.push(apply);return}
  requestedImages.set(id,[apply])
  send('catalogIcon',id)
 }
 catalogObserver??=new IntersectionObserver(entries=>{
  for(const entry of entries){
   const el=entry.target
   if(!entry.isIntersecting&&el.isConnected)continue
   catalogObserver.unobserve(el)
   if(el.isConnected)el.loadCatalogImage()
   delete el.loadCatalogImage
  }
 },{rootMargin:'48px'})
 node.loadCatalogImage=fetchIcon
 catalogObserver.observe(node)
}
on('catalogImage',v=>{
 const waiting=requestedImages.get(v?.id)
 if(!waiting)return
 requestedImages.delete(v.id)
 const png=typeof v.png==='string'&&v.png.startsWith('data:image/png;base64,')?v.png:null
 if(png)catalogImages.set(v.id,png)
 for(const apply of waiting)apply(png)
})
export function image(url,label,cls='app-icon'){
 function fallback(){
  const n=create('span',cls+' fallback')
  n.setAttribute('aria-label',label)
  n.append(icon('M5 3.5h14A2.5 2.5 0 0 1 21.5 6v12a2.5 2.5 0 0 1-2.5 2.5H5A2.5 2.5 0 0 1 2.5 18V6A2.5 2.5 0 0 1 5 3.5ZM3 9h18M6 6.3h.1M9 6.3h.1M8 9v11'))
  return n
 }
 if(!url)return fallback()
 const n=create('img',cls);n.onerror=()=>n.replaceWith(fallback())
 n.alt=label;n.draggable=false
 if(/^icon:[1-9]\d*$/.test(url)){
  watchImage(n,Number(url.slice(5)),png=>{
   if(!png){n.replaceWith(fallback());return}
   n.src=png
   n.style.removeProperty('visibility')
  })
 }else n.src=url
 return n
}
export function bind(){
 document.querySelectorAll('[data-command]').forEach(b=>b.onclick=()=>command(b.dataset.command))
 document.querySelectorAll('[data-send]').forEach(b=>b.onclick=()=>send(b.dataset.send))
}
const quarter=x=>Math.round(x*4)/4
export function measure(nodes){
 return [...nodes].filter(n=>n&&n.offsetWidth&&!n.hidden).map(n=>{
  const {x,y,width,height}=n.getBoundingClientRect()
  const r=Math.min(parseFloat(getComputedStyle(n).borderTopLeftRadius)||0,height/2,width/2)
  return [x,y,width,height,r].map(quarter)
 })
}
function normalize(rects){
 return Array.from(rects,([x,y,w,h,r=0])=>[x,y,w,h,Math.max(0,Math.min(r,w/2,h/2))].map(quarter))
  .filter(a=>a.every(Number.isFinite)&&a[2]>0&&a[3]>0)
}
let hitJson,glassJson,customRegion
export function syncRegion(hit,glass=hit){
 const same=hit===glass
 hit=normalize(hit);glass=same?hit:normalize(glass)
 const h=JSON.stringify(hit),g=same?h:JSON.stringify(glass)
 if(h===hitJson&&g===glassJson)return
 send('region',{hit,glass})
 hitJson=h;glassJson=g
}
export function clip(){
 // Theme changes also request a clip. Respect the view's stable animation bounds.
 if(customRegion)return customRegion()
 const hit=measure(document.querySelectorAll('[data-hit]'))
 const nodes=document.querySelectorAll('[data-glass]')
 syncRegion(hit,nodes.length?measure(nodes):hit)
}
export function ready(region){
 customRegion=region
 bind();clip();send('ready')
 window.addEventListener('resize',clip)
 window.addEventListener('keydown',e=>{if(e.key==='Escape')send('hide')})
}
transport.addEventListener('message',({data:{type,value}})=>bus.dispatchEvent(new CustomEvent(type,{detail:value})))
window.addEventListener('error',e=>send('error',e.message+' '+e.lineno))
window.addEventListener('contextmenu',e=>e.preventDefault())
on('sleep',v=>document.body.classList.toggle('sleep',v))
window.chengShell=Object.freeze({on,send,command})
