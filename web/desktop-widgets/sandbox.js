import {create} from '../shared/bridge.js'

const origin='https://plugins.chengshell.local'
const inlineMarkup=new WeakMap()

function theme(){
 const root=document.documentElement
 const tokens={}
 for(const key of getComputedStyle(root)){
  if(key.startsWith('--cs-'))tokens[key]=root.style.getPropertyValue(key)||getComputedStyle(root).getPropertyValue(key)
 }
 return {tokens,mode:root.dataset.mode||'dark'}
}
function sync(frame,value){
 const markup=inlineMarkup.get(frame)
 if(markup==null){
  // A sandbox without allow-same-origin has an opaque origin.
  frame.contentWindow?.postMessage({type:'theme',value},'*')
  return
 }
 const root=document.createElement('html')
 root.dataset.mode=value.mode;root.style.colorScheme=value.mode
 for(const [name,token] of Object.entries(value.tokens))root.style.setProperty(name,token)
 root.innerHTML='<head><meta http-equiv="Content-Security-Policy" content="default-src &apos;none&apos;; style-src &apos;unsafe-inline&apos;; img-src data:; base-uri &apos;none&apos;; form-action &apos;none&apos;"><style>body{margin:0;padding:18px 20px;color:var(--cs-text);font:13px/1.45 system-ui}</style></head><body></body>'
 root.lastElementChild.append(markup.cloneNode(true))
 const doc='<!doctype html>'+root.outerHTML
 if(frame.srcdoc!==doc)frame.srcdoc=doc
}
export function syncTheme(){
 const frames=document.querySelectorAll('iframe[data-theme]')
 if(!frames.length)return
 const value=theme()
 for(const frame of frames)sync(frame,value)
}
export function mount(el,plugin,onFrameChange){
 // The host broker also mounts frames and supplies its own unclassed grip.
 const observer=new MutationObserver(onFrameChange)
 observer.observe(el,{childList:true})
 // A host with a plugin permission broker mounts its entry synchronously.
 // Give it priority so it keeps ownership of grants, messages and failures.
 setTimeout(()=>{
  if(!el.isConnected||el.childElementCount)return
  const frame=create('iframe',''),grip=create('div','grip')
  frame.title=plugin.name;frame.referrerPolicy='no-referrer';frame.dataset.theme=''
  grip.title='拖动组件'
  const html=plugin.widget.html??plugin.html
  if(typeof html==='string'){
   // Inline previews are inert. Only the dedicated host origin may run code.
   frame.setAttribute('sandbox','')
   const template=document.createElement('template')
   template.innerHTML=html
   template.content.querySelectorAll('meta,base,link,script,iframe,object,embed,form,template').forEach(n=>n.remove())
   for(const node of template.content.querySelectorAll('*')){
    for(const a of [...node.attributes]){
     if(/^on|href$|^target$|^srcdoc$/i.test(a.name))node.removeAttribute(a.name)
    }
   }
   inlineMarkup.set(frame,template.content)
   sync(frame,theme())
  }else{
   let url
   try{url=new URL(plugin.customHtmlUrl)}catch{}
   if(!url||url.origin!==origin||url.username||url.password||!url.pathname.startsWith('/'+plugin.id+'/')){
    el.textContent='组件入口不可用'
    return
   }
   frame.setAttribute('sandbox','allow-scripts')
   frame.onload=()=>sync(frame,theme())
   frame.src=url.href
  }
  el.replaceChildren(frame,grip)
 },0)
}
