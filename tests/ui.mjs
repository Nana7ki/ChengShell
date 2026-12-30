// Run with Node 24 on Windows. Only a temporary, headless browser receives
// the fixture messages. No Shell process, global input, user profile or network.
import assert from 'node:assert/strict'
import {existsSync,readFileSync,readdirSync,mkdirSync,mkdtempSync,writeFileSync,rmSync} from 'node:fs'
import {spawn} from 'node:child_process'
import {once} from 'node:events'
import {join,resolve} from 'node:path'
import {setTimeout as wait} from 'node:timers/promises'
import {badgeAnchor} from '../web/dock/badge.js'

const root=resolve(import.meta.dirname,'..')
const source=file=>readFileSync(join(root,file),'utf8')
const manifests=readdirSync(join(root,'plugins'),{withFileTypes:true}).filter(d=>d.isDirectory())
 .map(d=>({...JSON.parse(source('plugins/'+d.name+'/manifest.json')),generation:1}))
for(const p of manifests)if(p.entry)p.customHtmlUrl='https://plugins.chengshell.local/'+p.id+'/'+p.entry
assert.equal(manifests.length,5)
const thumb=new Uint8Array(16*16*4)
thumb.fill(255)
assert.deepEqual(badgeAnchor(thumb,16),[.84375,.15625])
thumb.fill(0)
for(let y=1;y<15;y++)for(let x=7;x<=8+y/2;x++)thumb[4*(16*y+x)+3]=255
const [u,v]=badgeAnchor(thumb,16)
assert.ok(u<.8&&v>.12&&thumb[4*(16*Math.floor(16*v)+Math.floor(16*u))+3]===255)
console.log('PASS badge anchor on opaque and transparent icons')

const local=join(root,'.local')
mkdirSync(local,{recursive:true})
const profile=mkdtempSync(join(local,'ui-profile-'))
const edge=process.env.EDGE_PATH||[process.env['ProgramFiles(x86)'],process.env.ProgramFiles,process.env.LOCALAPPDATA]
 .filter(Boolean).map(dir=>join(dir,'Microsoft','Edge','Application','msedge.exe')).find(p=>existsSync(p))||'msedge.exe'
const child=spawn(edge,['--headless=new','--no-first-run','--no-default-browser-check','--disable-extensions',
 '--disable-background-networking','--disable-sync','--disable-component-update','--disable-gpu',
 '--host-resolver-rules=MAP * ~NOTFOUND','--user-data-dir='+profile,'--remote-debugging-port=0',
 'about:blank'],{windowsHide:true,stdio:'ignore'})
const closed=once(child,'exit')
let socket,id=0
const pending=new Map(),errors=[]
function send(method,params={},sessionId){
 const key=++id
 return new Promise((resolve,reject)=>{
  pending.set(key,{resolve,reject})
  socket.send(JSON.stringify({id:key,method,params,sessionId}))
 })
}
async function run(code){
 const {result,exceptionDetails}=await send('Runtime.evaluate',{expression:code,returnByValue:true,awaitPromise:true})
 if(exceptionDetails)throw Error(exceptionDetails.exception?.description||exceptionDetails.text)
 return result.value
}
const check=async(name,test)=>{
 const ok=await run(test)
 if(!ok){
  await screenshot('failure')
  console.log(await run(`[all('.meta,.meta span,.val,.name,.card,.notices button,.scroll').map(el=>[el.className,el.tagName,el.scrollWidth-el.clientWidth,el.scrollHeight-el.clientHeight,el.offsetTop-el.parentElement.offsetTop]),messages.filter(m=>m.type==='error')]`))
 }
 assert.equal(ok,true,name)
 assert.deepEqual(errors,[])
 console.log('PASS '+name)
}
const size=(width,height)=>send('Emulation.setDeviceMetricsOverride',{width,height,deviceScaleFactor:1,mobile:false})
const screenshot=async name=>{
 if(!process.argv.includes('--screens'))return
 const result=await send('Page.captureScreenshot',{format:'png'})
 writeFileSync(join(local,name+'.png'),Buffer.from(result.data,'base64'))
}
async function open(path,width,height){
 if(id>0)assert.deepEqual(await run("window.messages?.filter(m=>m.type==='error')||[]"),[])
 await size(width,height)
 const url='https://chengshell.local/'+path+'/index.html'
 await send('Page.navigate',{url})
 for(let i=0;i<80;i++){
  await wait(40)
  if(await run('location.href==='+JSON.stringify(url)+' && document.readyState==="complete" && (window.messages?.some(m=>m.type==="ready")||!!document.querySelector("#grid .card"))'))return
 }
 throw Error(path+' failed to load '+JSON.stringify(errors)+' '+await run('JSON.stringify(window.messages)'))
}
try{
 let port
 for(let i=0;i<120&&!port;i++){
  await wait(75)
  try{port=Number(readFileSync(join(profile,'DevToolsActivePort'),'utf8').split('\n')[0])}catch{}
 }
 assert.ok(port,'headless Edge did not start')
 const pages=await (await fetch('http://127.0.0.1:'+port+'/json/list')).json()
 socket=new WebSocket(pages.find(p=>p.type==='page').webSocketDebuggerUrl)
 await once(socket,'open')
 socket.onmessage=({data})=>{
  const m=JSON.parse(data)
  if(m.method==='Runtime.exceptionThrown')errors.push(m.params.exceptionDetails.exception?.description)
  if(m.method==='Target.attachedToTarget'){
   const {sessionId}=m.params
   void send('Fetch.enable',{patterns:[{urlPattern:'https://*'}]},sessionId)
   void send('Runtime.enable',{},sessionId)
   void send('Runtime.runIfWaitingForDebugger',{},sessionId)
  }
  if(m.method==='Fetch.requestPaused'){
   const {requestId,request}=m.params
   const url=new URL(request.url)
   const plugin=url.hostname==='plugins.chengshell.local'
   const file=(plugin?'plugins/':'')+url.pathname.slice(1)
   const type={js:'text/javascript',css:'text/css',svg:'image/svg+xml',html:'text/html'}[file.split('.').at(-1)]
   if(!type||!plugin&&url.hostname!=='chengshell.local'||!/^((desktop-widgets|dock|launcher|control-center|topbar-island|shared)|plugins\/(ai-quota|system-vitals))\/[\w.-]+$/.test(file)){
    void send('Fetch.failRequest',{requestId,errorReason:'BlockedByClient'},m.sessionId)
   }else{
    const api=plugin&&file.endsWith('.html')?'<!doctype html><meta charset=utf-8><script>'+source('src/ChengShell.Host/WidgetApi.js')+'</script>':''
    const body=Buffer.from(api+source(file.startsWith('plugins/')?file:'web/'+file)).toString('base64')
    void send('Fetch.fulfillRequest',{requestId,responseCode:200,body,responseHeaders:[{name:'Content-Type',value:type+';charset=utf-8'}]},m.sessionId)
   }
  }
  const request=pending.get(m.id)
  if(!request)return
  pending.delete(m.id)
  if(m.error)request.reject(Error(m.error.message))
  else request.resolve(m.result)
 }
 await send('Target.setAutoAttach',{autoAttach:true,waitForDebuggerOnStart:true,flatten:true})
 await send('Runtime.enable')
 await send('Page.enable')
 await send('Emulation.setDefaultBackgroundColorOverride',{color:{r:42,g:37,b:49,a:1}})
 await send('Fetch.enable',{patterns:[{urlPattern:'https://*'}]})
 await send('Page.addScriptToEvaluateOnNewDocument',{source: '('+function(){
  if(window!==top)return
  const transport=new EventTarget()
  window.messages=[]
  window.chrome??={}
  chrome.webview=transport
  transport.postMessage=m=>messages.push(m)
  transport.postMessageWithAdditionalObjects=(m,files)=>messages.push({...m,count:files.length})
  window.host=(type,value)=>transport.dispatchEvent(new MessageEvent('message',{data:{type,value}}))
  window.q=s=>document.querySelector(s)
  window.all=s=>[...document.querySelectorAll(s)]
  window.last=type=>messages.findLast(m=>m.type===type)?.value
  window.config={dark:true,blur:24,opacity:84,radius:24,size:48,zoom:1.55,warmth:0,floating:true,
   autoHide:true,plugins:true,disabled:[],pins:[],workspace:[],positions:{}}
  window.styleView=(next={})=>{
   Object.assign(config,next)
   const palette=config.dark?{base:'#212133',accent:'#cab8ff',ink:'#19162b',text:'#faf9ff'}:
    {base:'#f4f6ff',accent:'#52409f',ink:'#ffffff',text:'#16203b'}
   host('style',{config:structuredClone(config),palette:{...palette,opacity:.94},armed:true})
  }
  window.inside=(r,x,y)=>x>=r[0]&&x<r[0]+r[2]&&y>=r[1]&&y<r[1]+r[3]
  window.clickable=el=>{
   const b=el.getBoundingClientRect()
   return last('region').hit.some(r=>inside(r,b.x+b.width/2,b.y+b.height/2))
  }
  window.mouse=(s,type)=>q(s).dispatchEvent(new MouseEvent(type,{bubbles:false}))
 }.toString()+')()'})

 await open('plugins/ai-quota',344,272)
 await check('no source has a private-data-free empty state',"q('#grid').textContent==='未接入外部额度源'&&!q('#updated').textContent")
 const fixture=[
  ['gemini',85,'01-02 23:30',[['5h','100%'],['Claude','100%']]],
  ['gpt',11,'02-01 09:00',[['已用','89%']]],
  ['minimax',98,'02-01 15:00',[['5h 剩余','100%']]],
  ['deepseek',12.34,null,[['充值','¥12.34'],['赠送','¥0.00']]]
 ].map(([id,value,renewal,details])=>({id,primary:{value,unit:renewal?'%':'¥'},progress:renewal?value/100:null,
  details:details.map(([label,value])=>({label,value})),renewal}))
 await run("window.data={items:"+JSON.stringify(fixture)+",updatedAt:Date.now()};window.quota=()=>dispatchEvent(new CustomEvent('cs-quota',{detail:data}));quota()")
 await check('quota data and common baselines',String.raw`q('.meta').textContent.includes('周刷新 01-02 23:30')&&
  all('.meta span,.val,.name,.card').every(el=>el.scrollWidth<=el.clientWidth&&el.scrollHeight<=el.clientHeight+1)&&
  new Set(all('.meta').map(el=>el.offsetTop-el.closest('section').offsetTop)).size===1&&
  q('.card:last-child .bar').hidden`)
 await screenshot('quota')
 await run("mouse('.card:first-child','mouseenter')")
 await wait(400)
 await check('quota hover expands single provider across full grid',`(()=>{
  const s=q('#stage').getBoundingClientRect(),d=q('#detail').getBoundingClientRect()
  return q('#stage').classList.contains('expanded')&&Math.abs(d.width-s.width)<2&&Math.abs(d.height-s.height)<2&&
   q('#detail .d-name').textContent==='Gemini'&&q('#detail').textContent.includes('Claude')&&
   q('#detail').scrollHeight<=q('#detail').clientHeight+1&&q('#detail').scrollWidth<=q('#detail').clientWidth+1&&
   all('.d-tab span').every(el=>el.scrollWidth<=el.clientWidth)
 })()`)
 await screenshot('quota-expanded')
 await run("document.documentElement.dataset.mode='light';document.documentElement.style.setProperty('--cs-text','#16203b');document.documentElement.style.setProperty('--cs-accent','#52409f')")
 await wait(60)
 await screenshot('quota-expanded-light')
 await run("mouse('.d-tab[data-id=deepseek]','mouseenter')")
 await wait(80)
 await check('quota expanded switcher hops to currency provider without bar',`q('#detail .d-name').textContent==='DeepSeek'&&q('#detail .d-bar').hidden&&q('#detail').textContent.includes('¥12.34')`)
 await screenshot('quota-expanded-light-deepseek')
 await run("delete document.documentElement.dataset.mode;document.documentElement.style.removeProperty('--cs-text');document.documentElement.style.removeProperty('--cs-accent');mouse('#stage','mouseleave')")
 await wait(300)
 await check('quota leaving grid restores 2x2 overview',`!q('#stage').classList.contains('expanded')`)
 await run("q('#refresh').click()")
 await wait(210)
 await check('refresh geometry while rotating',`(()=>{
  const r=q('#refresh').getBoundingClientRect(),s=q('#refresh svg').getBoundingClientRect()
  return Math.abs(r.x+r.width/2-s.x-s.width/2)<.01&&Math.abs(r.y+r.height/2-s.y-s.height/2)<.01&&
   q('#refresh svg').getAnimations().length===1
 })()`)
 await run("data.items[0].renewal='';data.items[0].details.push({label:'重置',value:'02-12 18:00'});quota()")
 await check('reset detail fallback',`q('.meta').textContent.includes('周刷新 02-12 18:00')&&!q('#refresh').disabled`)

 await open('control-center',408,652)
 await run(`styleView();host('focusState',{phase:'Ready',minutes:25,remainingMs:1500000});q('nav button:nth-child(3)').click()`)
 await wait(310)
 await check('panel fits with no diagnostic controls',`!q('#tests,#permission,#sessions')&&
  !/wpndatabase|WinRT|HSHELL_FLASH|发送测试通知|终态监听/.test(document.body.textContent)&&
  q('.scroll').scrollHeight<=q('.scroll').clientHeight&&all('.notices button').every(b=>b.offsetWidth&&b.scrollWidth<=b.clientWidth)`)
 await run(`q('[data-source=QQ] [data-mode=Blocked]').click()`)
 await check('source policy action',`last('delivery').source==='QQ'&&last('delivery').mode==='Blocked'`)
 await run(`host('policy',{global:'Allow',preferences:{QQ:'Blocked',Weixin:'Silent'},sources:{QQ:'Blocked',Weixin:'Silent'}})`)
 await check('controlled choices',`all('.modes [aria-pressed=true]').length===5&&q('[data-source=QQ] [data-mode=Blocked]').ariaPressed==='true'`)
 await wait(250)
 await screenshot('notifications')
 await run("q('#quiet [data-mode=Silent]').click()")
 await check('global silence sends independent preference', "last('delivery').source==='all'&&last('delivery').mode==='Silent'")
 await run("styleView({dark:false})")
 await wait(260)
 await screenshot('notifications-light')

 await run("q('nav button:nth-child(2)').click()")
 await check('system tab reads wireless state only',"messages.at(-1).type==='readWireless'&&!last('changeRadio')")
 await run(`window.radios={wiFi:'On',bluetooth:'On',network:{wireless:true,ssid:'示例网络 5G',ethernet:false},
  devices:[{name:'示例耳机',connected:true},{name:'示例鼠标',connected:true},{name:'示例手柄',connected:false}]}
 window.syncRadios=(state,error)=>host('wireless',{state,error})
 host('mixer',{current:'s',devices:[{id:'s',label:'扬声器 · 高清音频'}],volume:36,muted:false})
 host('brightness',68)
 syncRadios(radios);styleView({dark:true})`)
 await wait(370)
 const fitsSystem=`(()=>{
  const box=q('.scroll').getBoundingClientRect(),button=q('[data-command=restore]').getBoundingClientRect()
  return button.top>=box.top&&button.bottom<=box.bottom&&q('#systemScroll').scrollWidth<=q('#systemScroll').clientWidth&&
   all('.radios button').every(b=>b.offsetWidth>0&&b.scrollWidth<=b.clientWidth)&&
   ['#volume','#output','#brightness'].every(s=>q(s).offsetHeight)
 })()`
 await check('Wi-Fi, paired devices and audio coexist',`q('.radioState').textContent==='已连接 · 示例网络 5G'&&
  all('#paired [data-connected=true]').length===2&&all('#paired .row').length===3&&q('#paired').textContent.includes('已配对')`)
 await check('system fits including restore action',fitsSystem)
 await screenshot('wireless')
 await run("styleView({dark:false})")
 await wait(270)
 await screenshot('wireless-light')
 await run("q('.radio .switch').click()")
 await check('mock Wi-Fi pending keeps confirmed state',`last('changeRadio').kind==='WiFi'&&last('changeRadio').enabled===false&&
  q('.radio .switch').disabled&&q('.radio .switch').ariaPressed==='true'`)
 await run("syncRadios(radios,'Windows 未允许切换，请打开系统设置')")
 await check('radio denial restores true state',`q('#radioNote').textContent.includes('未允许')&&!q('.radio .switch').disabled&&q('.radio .switch').ariaPressed==='true'`)
 await run(`syncRadios({wiFi:'Off',bluetooth:'Off',network:{ethernet:true}})
 q('[data-kind=Bluetooth] .switch').click()`)
 await check('mock Bluetooth request and wired state',`last('changeRadio').kind==='Bluetooth'&&last('changeRadio').enabled&&q('#paired').hidden&&
  q('.radioState').textContent.includes('有线')&&q('[data-kind=Bluetooth] .switch').ariaPressed==='false'`)
 await run("syncRadios({wiFi:'Restricted',bluetooth:'Missing',network:{}});all('.manageRadio').forEach(b=>b.click())")
 await check('missing hardware keeps both settings links',`all('.radio .switch').every(b=>b.disabled)&&
  messages.filter(m=>m.type==='connectionSettings').map(m=>m.value).join(',')==='WiFi,Bluetooth'`)
 await run(`q('nav button').click();host('showConnections',true);syncRadios(radios)`)
 await check('direct route to network settings',"!q('.system').hidden&&q('#systemScroll').scrollTop===0")
 await size(408,808)
 await wait(310)
 await check('restore visible in normal system panel',fitsSystem)

 await open('topbar-island',1280,288)
 await run(`styleView();host('dodge',{top:true})`)
 await wait(450)
 await check('hidden header has no native hit or glass',`!last('region').hit.length&&!last('region').glass.length`)
 // The native sampler's six acquisition paths are covered by EdgeRevealTests.
 // Replay the same dodge packets here and traverse the gap in CSS pixels.
 await run("host('stats',{wifi:true,online:true,input:'ZH',up:1230,down:8074,battery:83});host('sound',{volume:55})")
 async function traverse(upper,position){
  const selector=upper?['#left','#island','#right'][position]:'#shelf'
  const surface=upper?'#strip':'#shelf'
  const packet=upper?'top':'bottom'
  const y=upper?0:399
  const move=(x,y)=>send('Input.dispatchMouseEvent',{type:'mouseMoved',x,y})
  const x=await run(`(()=>{
   const r=q('${selector}').getBoundingClientRect()
   return r.x+r.width*${upper?.5:[.12,.5,.88][position]}
  })()`)
  const title=(upper?'top':'bottom')+' '+['left','middle','right'][position]
  await move(x,y)
  await run(`host('dodge',{${packet}:false})`)
  await wait(120)
  await move(x,upper?4:394)
  await wait(210)
  await move(x,upper?20:365)
  await check(title+' revealed destination is clickable',`!q('${surface}').classList.contains('away')&&
   last('region').hit.some(r=>inside(r,${x},${upper?20:365}))&&
   !!document.elementFromPoint(${x},${upper?20:365}).closest('${selector}')`)
  if(position===2)await screenshot(upper?'top-edges':'dock-edges')
  await move(12,upper?215:42)
  await run(`host('dodge',{${packet}:true})`)
  await wait(950)
  await check(title+' hidden leaves no click interception',"last('region').hit.length===0")
 }
 for(const position of [0,1,2])await traverse(true,position)
 await run(`host('dodge',{top:false});window.packet={items:[{source:'Weixin',title:'项目进度',body:'评审材料已经整理好，可以一起看了。'}],reveal:true,keys:[1],updated:1};host('inbox',packet)`)
 await wait(230)
 await check('unscaled content during morph',`q('#island').getBoundingClientRect().width===432&&q('#detail').getBoundingClientRect().width===386`)
 await wait(340)
 await screenshot('toast')
 await run("mouse('#island','mouseenter')")
 await wait(440)
 await check('expanded hit, paused reading',`clickable(q('#read'))&&q('#progress').getAnimations()[0].playState==='paused'`)
 await screenshot('expanded')
 await run(`host('inbox',{items:[...packet.items,{source:'QQ',title:'next',body:'new'}],keys:[1,2],updated:2,reveal:true});mouse('#island','mouseleave')`)
 await wait(150)
 await check('hover grace retains original controls',`q('#island').classList.contains('expanded')&&q('#title').textContent==='项目进度'`)
 await wait(290)
 await check('progress resumes',`!q('#island').classList.contains('expanded')&&q('#progress').getAnimations()[0].playState==='running'`)
 await run("mouse('#island','contextmenu')")
 await wait(140)
 await run("host('inbox',packet)")
 await wait(560)
 await check('interrupted collapse stays live',`!q('#detail').hidden&&q('#island').classList.contains('live')`)
 await run("q('#progress').getAnimations()[0].finish()")
 await wait(600)
 await check('auto collapse restores hit bounds',`q('#detail').hidden&&last('region').hit.some(b=>b[2]===128&&b[3]===30)`)
 await send('Emulation.setEmulatedMedia',{features:[{name:'prefers-reduced-motion',value:'reduce'}]})
 await run("host('inbox',packet);mouse('#island','contextmenu')")
 await check('reduced motion settles immediately',`q('#detail').hidden&&!q('#island').getAnimations().length`)
 await send('Emulation.setEmulatedMedia',{features:[]})

 await run("host('focusState',{phase:'Running',minutes:15,remainingMs:890000});host('inbox',{...packet,reveal:false});mouse('#island','mouseenter')")
 await check('focus timer and unread route have distinct hit targets',`(()=>{
  const t=q('#focusRemaining'),u=q('#unread')
  const hit=el=>{const r=el.getBoundingClientRect();return el.contains(document.elementFromPoint(r.x+r.width/2,r.y+r.height/2))}
  t.click()
  return q('#detail').hidden&&hit(t)&&hit(u)&&messages.at(-1).type==='showFocus'
 })()`)
 await run("q('#unread').click()")
 await check('manual unread while focusing', "!q('#detail').hidden&&q('#island').classList.contains('expanded')")
 await run("q('#read').click();mouse('#island','mouseleave');host('inbox',{items:[],keys:[],reveal:false})")
 await wait(620)
 await check('read uses original key and returns to timer', "last('notice').key===1&&last('notice').action==='read'&&q('#detail').hidden&&!q('#focusRemaining').hidden")
 await run(`host('stats',{wifi:true,online:true,input:'ZH',up:1230,down:8074});q('#network').click()`)
 await check('network icon routes to wireless settings',"messages.at(-1).type==='showConnections'")
 await run(`q('#trayBtn').click()
 window.trayItems=[
 {key:20,title:'微信',tip:'微信',source:'Weixin',canOpen:true,hidden:false},
 {key:21,title:'QQ',status:'在线',tip:'QQ: 在线\\n声音: 关闭\\n消息提醒',source:'QQ',canOpen:true,hidden:false},
 {key:22,title:'云盘示例 - 个人',status:'已备份和同步',tip:'云盘示例 - 个人\\n已备份和同步',canOpen:true,hidden:false},
 {key:23,title:'设备助手',status:'已连接',tip:'设备助手\\n已连接',canOpen:true,canMenu:true,hidden:true}]
 host('tray',{items:trayItems,canExpand:true})`)
 await wait(260)
 await check('tray groups, multiline tooltip and native bounds',`(()=>{
  const r=q('#tray').getBoundingClientRect(),qq=all('.trayApp')[1]
  const counts=all('.trayTabs button').map(b=>b.textContent).join(',')
  return all('.trayApp').length===3&&counts==='任务栏 3,隐藏 1'&&qq.innerText.split('\\n').length<=2&&
   qq.title.split('\\n').length===3&&r.bottom<=innerHeight&&clickable(q('.trayApp'))&&q('#tray').scrollWidth<=q('#tray').clientWidth
 })()`)
 await screenshot('tray')
 await run("host('tray',{items:Array.from({length:24},(_,i)=>({...trayItems[1],key:i,hidden:false,title:'较长的应用程序名称 '+i})),canExpand:true})")
 await check('large tray scrolls inside screen',"q('.trayList').scrollHeight>q('.trayList').clientHeight&&q('#tray').getBoundingClientRect().bottom<=innerHeight&&all('.trayApp').length===24&&q('.trayList').clientWidth===q('.trayList').scrollWidth")
 await run("host('tray',{items:trayItems,canExpand:true})")
 await run("q('.trayApp:nth-of-type(2)').dispatchEvent(new MouseEvent('contextmenu'))")
 await check('unsupported right click cannot launch an app',"!last('trayItem')&&q('output').textContent.includes('右键')")
 await wait(3350)
 await check('unsupported menu hint expires without hiding app list',"q('output').hidden&&!q('#tray').hidden")
 await run("all('.trayApp')[1].click()")
 await check('tray action uses stable key',"last('trayItem').key===21&&!last('trayItem').menu&&q('#tray').hidden")
 await run("q('#trayBtn').click();host('tray',{items:trayItems,canExpand:true});styleView({dark:false});q('.trayTabs button:last-child').click()")
 await wait(310)
 await check('overflow tab keeps hidden icons separate',"all('.trayApp').length===1&&q('.trayApp').textContent.includes('设备助手')")
 await screenshot('tray-light')
 await run("all('.trayApp').at(-1).dispatchEvent(new MouseEvent('contextmenu'))")
 await check('supported menu route',"last('trayItem').key===23&&last('trayItem').menu")
 await run("q('#trayBtn').click();host('tray',{items:[],canExpand:true});q('#tray>.between:last-child button').click()")
 await check('overflow activation only on explicit action',"messages.filter(m=>m.type==='expandTray').length===1&&q('.trayList').textContent.includes('展开')")
 await run("q('#trayBtn').click();styleView({dark:true})")
 await run("host('focusState',{phase:'Ready',minutes:25,remainingMs:1500000});host('inbox',{items:[{source:'QQ',title:'设计讨论',body:'新版界面已整理好。',window:101}],keys:[305],updated:305,reveal:true});mouse('#island','mouseenter')")
 await wait(550)
 await screenshot('qq-notice')
 await run("q('#open').click()")
 await check('QQ direct route passes notification identity without consuming unread',"last('notice').key===305&&last('notice').action==='open'&&q('#quiet b').textContent==='1'")
 await open('dock',1000,400)
 await run(`styleView();host('pins',[{name:'QQ',source:'QQ',target:'QQ.exe'}]);host('unread',['QQ']);host('dodge',{bottom:true})`)
 await wait(460)
 await check('hidden Dock clicks pass through',`!last('region').hit.length`)
 for(const position of [0,1,2])await traverse(false,position)
 await run("host('dodge',{bottom:false})")
 await wait(290)
 await run("host('dodge',{bottom:true})")
 await wait(140)
 await run("host('dodge',{bottom:false});mouse('#shelf','mouseenter');q('#shelf').dispatchEvent(new MouseEvent('mousemove',{clientX:532}))")
 await wait(520)
 await check('Dock reversal, magnification, flat unread dot',`(()=>{
  const s=getComputedStyle(q('.unread .glyph'),'::after')
  return last('region').hit.length===1&&q('.unread').getBoundingClientRect().width>56&&s.borderWidth==='0px'&&s.backgroundImage==='none'
 })()`)
 await screenshot('dock')
 await run("q('.unread').click()")
 await check('Dock tray-only pin requests the configured target',"last('openPin')==='QQ.exe'")
 await run("host('windows',[{name:'QQ',source:'QQ',title:'会话',id:112,instance:123}]);q('.unread').click()")
 await check('Dock stale messenger fallback retains pin and window identity',"last('window').pin==='QQ.exe'&&last('window').id===112&&last('window').instance===123&&last('window').action==='focus'")
 await run("host('windows',[{name:'QQ',source:'QQ',title:'会话',id:112,instance:123,target:'QQ.exe'},{name:'Gemini',title:'Gemini',id:220,instance:221,target:'shell:AppsFolder\\\\Example.Gemini!App'}]);all('.tile')[2].dispatchEvent(new MouseEvent('contextmenu'))")
 await wait(120)
 await check('Dock running app menu offers real dock pin and launcher pin without fake preview pin',`(()=>{
  const headPin=q('#preview [data-action="head-pin"]')
  const dockPin=q('#preview [data-action="dock-pin"]')
  const launcherPin=q('#preview [data-action="launcher-pin"]')
  return !!headPin&&headPin.getAttribute('aria-pressed')==='false'&&
   !!dockPin&&dockPin.textContent.includes('固定到任务栏')&&
   !!launcherPin&&launcherPin.textContent.includes('置顶到启动台')&&
   all('#preview .between button').length===3
 })()`)
 await screenshot('dock-menu')
 await run("q('#preview [data-action=\"head-pin\"]').click()")
 await check('Dock header pin button pins app to taskbar for real',"last('window').id===220&&last('window').action==='pin'")
 await run("host('pins',[{name:'QQ',source:'QQ',target:'QQ.exe'},{name:'Gemini',target:'shell:AppsFolder\\\\Example.Gemini!App'}]);host('windows',[])")
 await wait(80)
 await check('Pinned app stays on Dock after closing all windows',"all('.tile').length===3&&all('.tile')[2].getAttribute('aria-label')==='Gemini'&&!all('.tile')[2].classList.contains('running')")
 await run("all('.tile')[2].dispatchEvent(new MouseEvent('contextmenu'))")
 await wait(100)
 await run("q('#preview [data-action=\"launcher-pin\"]').click()")
 await check('Dock context menu toggles launcher home pin',"last('launcherToggle')==='shell:AppsFolder\\\\Example.Gemini!App'")
 await run("host('launcherItems',['shell:AppsFolder\\\\Example.Gemini!App']);all('.tile')[2].dispatchEvent(new MouseEvent('contextmenu'))")
 await wait(100)
 await check('Dock context menu reflects launcher home pinned state',`q('#preview [data-action="launcher-pin"]').getAttribute('aria-pressed')==='true'&&q('#preview [data-action="launcher-pin"]').textContent.includes('移出启动台')&&q('#preview [data-action="dock-pin"]').textContent.includes('取消固定')`)

 await open('launcher',710,522)
 await run(`styleView();host('show',true)
 window.rows=[{name:'文件资源管理器',target:'explorer.exe',pinned:true,detail:'已固定'},
 {name:'终端',target:'wt.exe',detail:'常用工具'},{name:'笔记',target:'a.exe',detail:'最近使用'},
 {name:'项目窗口',destination:'window',instance:3,detail:'编辑器',group:'切换窗口'},
 {name:'下载',destination:'folder',detail:'快捷启动',group:'工作目录'}].map((r,i)=>({group:'常用应用',...r,key:String(i)}))
 window.key=k=>q('input').dispatchEvent(new KeyboardEvent('keydown',{key:k}))
 window.results=()=>host('results',{rows,requestId:last('search').requestId})
 results()`)
 await wait(300)
 await check('home sections and initial selection',`all('#results h3').length===2&&all('#shortcuts button').length===3&&q('button.sel').dataset.kind==='window'`)
 await screenshot('home')
 await run("key('ArrowUp');key('ArrowLeft');key('Enter')")
 await check('keyboard reaches real tile key',`last('run').key==='1'`)
 await run("key('Tab');key('ArrowDown');key('Enter');host('results',{rows:[],requestId:1});rows=[rows[3],{...rows[3],key:'target2'}];results()")
 await check('queued Tab Down Enter and stale response',`q('#shortcuts').hidden&&last('search').scope==='windows'&&last('run').key==='target2'`)

 await open('desktop-widgets',1280,720)
 await run(source('src/ChengShell.Host/Slots.js'))
 await run(`styleView();host('plugins',${JSON.stringify(manifests)});host('focusState',{phase:'Ready',minutes:25,remainingMs:1500000})`)
 await run("host('quota',{updatedAt:Date.now(),items:"+JSON.stringify(fixture)+"});host('metrics',{cpu:24,memory:48,up:20860,down:800860})")
 await wait(550)
 await check('both sandbox widgets ready',"all('iframe[data-ready]').length===2")
 const bounds=`(()=>{
  const boxes=all('article').map(e=>e.getBoundingClientRect())
  return boxes.length===5&&boxes.every((a,i)=>a.x>=0&&a.y>=40&&a.right<=innerWidth&&a.bottom<=innerHeight-82&&
   boxes.slice(i+1).every(b=>a.left>=b.right||a.right<=b.left||a.top>=b.bottom||a.bottom<=b.top))
 })()`
 await check('compact 1280x720 card layout',bounds)
 await check('four places without Dock duplication',`all('[data-place]').length===4&&!!q('.dropHint')`)
 await run("q('.workHead button').click();q('#widgetMenu button').click()")
 await check('folder picker action',`last('workspace').action==='folder'`)
 await run(`const drop=new DataTransfer()
 drop.items.add(new File(['example'],'brief.pdf'))
 q('.pins').dispatchEvent(new DragEvent('drop',{dataTransfer:drop}))`)
 await check('file objects, no text paths',`messages.some(m=>m.type==='drop'&&m.count===1)`)
 await run(`styleView({widgetsLocked:true,workspace:['清澄桌面','交付材料','项目清单.pdf','开发工具.exe','文档'].map((s,i)=>({path:${JSON.stringify(resolve('demo')+'\\')}+s,folder:i!==2&&i!==3}))})`)
 await wait(100)
 await check('locked buttons hit, blank area clear',`(()=>{
  const a=q('.pins').getBoundingClientRect()
  return all('.pins button').every(clickable)&&!last('region').hit.some(r=>inside(r,a.left+13,a.top+6))
 })()`)
 await screenshot('workspace')
 await run("mouse('.workItems button:nth-child(3)','contextmenu');q('#widgetMenu button:nth-child(2)').click()")
 await check('locate uses the original file path',"last('workspace').action==='locate'&&last('workspace').path===config.workspace[2].path")
 await run("mouse('.workItems button:nth-child(2)','contextmenu');q('#widgetMenu button').click()")
 await check('move to first uses selected identity',"last('workspace').action==='first'&&last('workspace').path===config.workspace[1].path")
 await run("mouse('.workItems button','contextmenu');q('#widgetMenu button:nth-child(3)').click()")
 await check('context menu remove targets selected path',`last('workspace').action==='remove'&&last('workspace').path===config.workspace[0].path`)
 await run("q('.workHead [title=下一页]').click()")
 await check('pagination updates native region',`all('.workItems button').length===1&&clickable(q('.workItems button'))`)
 await size(1366,768)
 await run('styleView({dark:false})')
 await wait(550)
 await check('compact 1366x768 light layout',bounds)
 await screenshot('workspace-light')

 await size(1024,600)
 await wait(550)
 await check('tight 1024x600 card layout',bounds)
 await check('compact locked buttons', "all('.pins button').every(clickable)")
 await screenshot('workspace-tight')

 assert.deepEqual(errors,[])
 assert.deepEqual(await run("messages.filter(m=>m.type==='error')"),[])
 if(process.argv.includes('--previews')){
  const {renderPreviews}=await import('./previews.mjs')
  await renderPreviews({root,send,run,open,source,manifests})
  assert.deepEqual(errors,[])
 }
}finally{
 if(socket?.readyState===1)socket.send(JSON.stringify({id:++id,method:'Browser.close'}))
 const ended=await Promise.race([closed.then(()=>true),wait(4000).then(()=>false)])
 if(ended)rmSync(profile,{recursive:true,force:true,maxRetries:5,retryDelay:300})
 else console.error('Temporary test profile retained at',profile)
}
