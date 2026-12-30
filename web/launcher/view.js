import {$,send,create,icon,image,on,ready} from '../shared/bridge.js'
const input=$('input'),list=$('#results'),grid=$('#shortcuts'),cursor=create('div','')
const editor=$('#editor'),customizeBtn=$('#customize'),picked=$('#picked'),pickedCount=$('#pickedCount')
const pickFilter=$('#pickFilter'),catalogList=$('#catalogList'),editorNote=$('#editorNote')
cursor.id='cursor'
$('header').prepend(icon('M17 10a7 7 0 1 1-14 0a7 7 0 1 1 14 0M15 15l6 6',26))
customizeBtn.prepend(icon('M12 3v3m0 12v3M3 12h3m12 0h3M6 6l2 2m8 8 2 2m0-12-2 2M8 16l-2 2',14))
const paths={
 all:'M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z',
 windows:'M3 5h14v11H3zM3 9h14m4 0v11H8',
 folders:'M2 6q0-2 2-2h5l3 3h8q2 0 2 2v9q0 2-2 2H4q-2 0-2-2zM2 11h20',
 file:'M6 3h8l4 4v14H6zM14 3v4h4',
 star:'M12 3.5l2.6 5.3 5.9.8-4.3 4.1 1 5.8L12 16.7 6.8 19.5l1-5.8-4.3-4.1 5.9-.8z',
 control:'M3 7h4m5 0h9M3 17h9m5 0h4M7 7a2.5 2.5 0 1 0 5 0a2.5 2.5 0 1 0-5 0M12 17a2.5 2.5 0 1 0 5 0a2.5 2.5 0 1 0-5 0',
 dark:'M20.5 14A9 9 0 0 1 10 3.5a9 9 0 1 0 10.5 10.5Z',
 light:'M17 12a5 5 0 1 1-10 0 5 5 0 0 1 10 0M12 2v2m0 16v2M2 12h2m16 0h2M5 5l1.5 1.5m11 11L19 19M5 19l1.5-1.5m11-11L19 5',
 reload:'M4 10a8.5 8.5 0 1 1 1 7M4 4v6h6',
 restore:'M3 4h18v12H3zM12 16v4M8 20h8',
 launcher:'M4 4h6v6H4zM14 4h6v6h-6zM4 14h6v6H4zM14 14h6v6h-6z',
 command:'M8 9 11 12 8 15M14 15h3M3 5h18v14H3Z'
}
let selected=0,results=[],pins=[],buttons=[],panel='',pending=0
let editing=false,catalog={limit:12,items:[],apps:[],workspace:[]},noteTimer
const scopes=[...document.querySelectorAll('nav button[data-scope]')]
const placeholder=[input.placeholder,'搜索窗口标题或应用名','搜索快捷启动中的目录']
let requestId=0,offset=0,source=null,retain=null
let scope=0,indexLabel=$('#index').textContent,enterPending=false

function itemGraphic(item,size=20){
 if(item.icon)return image(item.icon,item.name)
 const mark=create('span','symbol')
 mark.append(icon(item.kind==='目录'?paths.folders:item.kind==='文件'?paths.file:paths.launcher,size))
 return mark
}
function canonical(t){
 if(!t)return ''
 const lower=t.toLowerCase()
 return lower.startsWith('shell:appsfolder\\')||lower==='explorer.exe'?lower:lower.replace(/[\\\/]+$/,'')
}
function showNote(text){
 clearTimeout(noteTimer)
 editorNote.textContent=text
 editorNote.hidden=!text
 if(text)noteTimer=setTimeout(()=>{editorNote.hidden=true},2800)
}
function setEditing(onEdit){
 editing=!!onEdit
 customizeBtn.ariaPressed=String(editing)
 editor.hidden=!editing
 list.hidden=editing
 if(editing){
  grid.hidden=true
  showNote('')
  send('launcherCatalog',true)
  renderEditor()
  pickFilter.value=''
  pickFilter.focus()
 }else{
  grid.hidden=!grid.children.length
  input.focus()
  query()
 }
}
customizeBtn.onclick=()=>setEditing(!editing)
$('#editorDone').onclick=()=>setEditing(false)
$('#pickFile').onclick=()=>send('launcherPick','file')
$('#pickFolder').onclick=()=>send('launcherPick','folder')
pickFilter.oninput=()=>renderCatalogList()
pickFilter.onkeydown=e=>{
 if(e.key==='Escape'){e.stopImmediatePropagation();e.preventDefault();setEditing(false)}
}
window.addEventListener('keydown',e=>{
 if(editing&&e.key==='Escape'){e.stopImmediatePropagation();e.preventDefault();setEditing(false)}
},true)

function renderEditor(){
 pickedCount.textContent=catalog.items.length+' / '+catalog.limit
 picked.replaceChildren()
 catalog.items.forEach((item,i)=>{
  const chip=create('div','chip')
  chip.title=item.name+' · '+item.target
  chip.append(itemGraphic(item,14),create('span','ell flex',item.name))
  if(i>0){
   const left=create('button','','←')
   left.title='前移';left.onclick=()=>send('launcherMove',{target:item.target,delta:-1})
   chip.append(left)
  }
  if(i<catalog.items.length-1){
   const right=create('button','','→')
   right.title='后移';right.onclick=()=>send('launcherMove',{target:item.target,delta:1})
   chip.append(right)
  }
  const del=create('button','','×')
  del.title='从首页移出';del.onclick=()=>send('launcherToggle',item.target)
  chip.append(del)
  picked.append(chip)
 })
 renderCatalogList()
}
function renderCatalogList(){
 const q=pickFilter.value.trim().toLowerCase()
 catalogList.replaceChildren()
 const entries=[
  ...catalog.workspace.map(w=>({target:w.target,name:w.name,detail:w.detail,kind:w.kind,icon:'',inLauncher:w.inLauncher,search:(w.name+' '+w.detail).toLowerCase()})),
  ...catalog.apps.map(a=>({target:a.target,name:a.name,detail:a.pinned?'已固定在 Dock':'本机应用',kind:'应用',icon:a.icon,inLauncher:a.inLauncher,search:a.search}))
 ].filter(e=>!q||e.search.includes(q))
 for(const entry of entries.slice(0,80)){
  const row=create('div','catRow')
  const meta=create('div','meta')
  meta.append(create('strong','ell',entry.name),create('small','ell',entry.detail))
  const btn=create('button',entry.inLauncher?'primary':'',entry.inLauncher?'已在首页 ✓':'+ 放上首页')
  btn.onclick=()=>send('launcherToggle',entry.target)
  row.append(itemGraphic(entry,16),meta,btn)
  catalogList.append(row)
 }
}

function switchScope(i,filter=null){
 if(editing)setEditing(false)
 source=filter
 scope=(i+scopes.length)%scopes.length
 scopes.forEach((b,j)=>b.ariaPressed=String(j===scope))
 input.placeholder=placeholder[scope]
 input.focus();query()
}
scopes.forEach((b,i)=>{
 b.prepend(icon(paths[b.dataset.scope],15))
 b.onclick=()=>switchScope(i)
})
const commands=new Map()
function run(item){
 if(!pending)send('run',{key:item.key,requestId})
}
function shortcut(item){
 const b=create('button',item.custom?'custom':item.pinned?'pinned':'')
 b.title=item.custom?item.name+' · 右键从启动台首页移出':item.name+' · '+item.detail
 b.append(itemGraphic(item,18),create('span','ell',item.name))
 if(!item.custom&&item.detail)b.append(create('small','',item.detail))
 if(!item.pinned&&!item.custom)b.dataset.result=item.key
 b.oncontextmenu=e=>{
  e.preventDefault()
  if(item.custom)send('launcherToggle',item.homeTarget||item.target)
  else if(item.target)send('togglePin',item.target)
 }
 grid.append(b)
 return b
}
function select(i){
 if(!results.length)return
 buttons[selected]?.classList.remove('sel')
 selected=((i%results.length)+results.length)%results.length
 const row=buttons[selected]
 const kind=results[selected].kind
 $('#verb').textContent=results[selected].destination==='window'?'切换':kind==='复制计算结果'?'复制':'打开'
 row.classList.add('sel')
 cursor.hidden=row.parentElement===grid
 if(cursor.hidden)return
 cursor.style.height=row.offsetHeight+'px'
 cursor.style.transform='translateY('+row.offsetTop+'px)'
 if(row.offsetTop<list.scrollTop+22)list.scrollTop=Math.max(0,row.offsetTop-22)
 else row.scrollIntoView({block:'nearest'})
}
function query(keep=null){
 if(editing)return
 retain=keep
 enterPending=false;offset=0
 pending=++requestId
 list.ariaBusy='true'
 grid.hidden=true
 list.replaceChildren();buttons=[];results=[]
 send('search',{requestId,query:input.value,scope:scopes[scope].dataset.scope,source})
}
input.oninput=()=>{if(editing)setEditing(false);else query()}
input.onkeydown=e=>{
 if(e.isComposing||editing)return
 if(e.key==='Tab'&&!e.ctrlKey&&!e.altKey){e.preventDefault();switchScope(scope+(e.shiftKey?-1:1));return}
 if(pending){
  if(e.key==='Enter'&&!e.repeat){e.preventDefault();enterPending=true}
  if(e.key==='ArrowDown'||e.key==='ArrowUp'){
   e.preventDefault()
   if(!enterPending)offset+=e.key==='ArrowDown'?1:-1
  }
  return
 }
 if(e.key==='ArrowDown'||e.key==='ArrowUp'){e.preventDefault();select(selected+(e.key==='ArrowDown'?1:-1))}
 if((e.key==='ArrowLeft'||e.key==='ArrowRight')&&buttons[selected]?.parentElement===grid&&!input.value){
  e.preventDefault();select(selected+(e.key==='ArrowRight'?1:-1))
 }
 if(e.key==='Enter'&&results[selected])run(results[selected])
}
on('plugins',plugins=>{
 commands.clear()
 for(const p of plugins)for(const c of p.commands||[])commands.set(c.label,c.action)
})
on('shortcuts',v=>{panel=v.panel})
on('indexed',n=>{indexLabel='本机应用 · '+n;if(!scope&&!editing)query()})
on('windowsChanged',()=>{
 if(pending||scope===2||editing)return
 const row=results[selected]
 if(row?.destination==='window')query(row.instance)
})
on('unavailable',()=>{$('#index').textContent='目标暂不可用，请重新搜索'})
on('chooseWindow',value=>{if(editing)setEditing(false);input.value='';switchScope(1,value)})
on('show',()=>{
 if(editing){editing=false;customizeBtn.ariaPressed='false';editor.hidden=true;list.hidden=false}
 input.value='';switchScope(0)
 $('main').animate([{scale:'.97',opacity:.3},{}],{duration:210})
})
on('catalogNote',text=>showNote(text))
on('launcherCatalog',data=>{
 catalog=data
 if(editing){renderEditor();return}
 if(!scope&&!input.value.trim()&&!pending)query(results[selected]?.instance)
 else syncHomeButtons()
})
on('pins',v=>{
 pins=v
 if(!scope&&!input.value&&!pending&&!editing&&results.length)query(results[selected]?.instance)
 else syncLauncherPins()
})
function syncHomeButtons(){
 const set=new Set(catalog.items.map(x=>canonical(x.target)))
 buttons.forEach((b,i)=>{
  const r=results[i],act=b.querySelector('.home-act')
  if(!r?.homeTarget||!act)return
  const active=set.has(canonical(r.homeTarget))
  r.inLauncher=active
  act.classList.toggle('active',active)
  act.title=active?'已在启动台首页 · 点击移出':'放上启动台首页'
 })
}
function syncLauncherPins(){
 const set=new Set(pins.map(p=>p.target.toLowerCase()))
 buttons.forEach((b,i)=>{
  const r=results[i],act=b.querySelector('.pin-act')
  if(!r?.target||!act)return
  const pinned=set.has(r.target.toLowerCase())
  r.pinned=pinned
  act.classList.toggle('pinned',pinned)
  act.title=pinned?'已固定到 Dock · 点击取消':'固定到 Dock'
 })
}
function homeButton(r){
 const btn=create('span','home-act'+(r.inLauncher?' active':''))
 btn.title=r.inLauncher?'已在启动台首页 · 点击移出':'放上启动台首页'
 btn.append(icon(paths.star,14))
 btn.onclick=e=>{e.stopPropagation();send('launcherToggle',r.homeTarget)}
 return btn
}
on('results',packet=>{
 if(!pending||packet.requestId!==pending)return
 const v=packet.rows
 pending=0
 list.ariaBusy='false'
 list.dataset.empty=!input.value&&scope===2?'还没有快捷目录\n可在桌面「快捷启动」中添加':'没有匹配项'
 $('#index').textContent=scope?(scope===1?'打开的窗口':'快捷目录')+' · '+v.length:indexLabel
 $('#verb').textContent='打开'
 results=v;buttons=[];list.replaceChildren();grid.replaceChildren()
 const home=!input.value.trim()&&!scope
 if(home)$('#index').textContent=packet.customized?'我的启动台首页 · 右键移出，或点右上角自定义':'点右上角「自定义首页」选择你想放上来的应用或目录'
 if(!v.length)return
 list.append(cursor)
 let section
 function bind(b,r,i){
  b.onmousemove=()=>{if(selected!==i)select(i)}
  b.onclick=()=>run(r)
  buttons.push(b)
 }
 v.forEach((r,i)=>{
  if(home&&(r.custom||r.group==='常用应用')){
   bind(shortcut(r),r,i)
   return
  }
  if(home&&section!==r.group){
   section=r.group
   list.append(create('h3','',section))
  }
  const calc=r.kind==='复制计算结果'
  const b=create('button',calc?'answer':'')
  if(calc){
   b.append(icon('M5 5h14v14H5ZM8 9h3m-1.5-1.5v3M14 9h2m-8 5h3m3-1h2m-2 2h2',20),
    create('span','',r.kind),create('kbd','','Enter'),create('span','flex',r.name))
  }else if(r.destination){
   const win=r.destination==='window'
   b.className='destination'
   b.dataset.kind=r.destination
   const mark=create('span','app-icon symbol'),label=create('span','flex'),verb=create('span','kind')
   mark.append(icon(paths.folders,21))
   const secondary=win&&r.name===r.detail?(r.minimized?'已最小化':'已打开'):r.detail+(r.minimized?' · 已最小化':'')
   label.append(create('strong','ell',r.name),create('span','small ell',secondary))
   verb.append(icon(win?paths.windows:'M5 12h14m-6-6 6 6-6 6',15),win?'切换窗口':'打开目录')
   b.title=r.name+' · '+secondary
   b.append(win?image(r.icon,r.detail):mark,label,verb)
   if(!win&&r.homeTarget)b.append(homeButton(r))
  }else{
   const app=r.kind==='应用',action=commands.get(r.name)||r.kind
   const symbol=create('span','app-icon symbol')
   symbol.append(icon(paths[action]||paths.command,19))
   const label=create('span','flex ell',r.name)
   label.title=r.name
   b.append(app?image(r.icon,r.name):symbol,label,create('span','small ell',r.kind))
   if(app&&r.target){
    if(r.homeTarget)b.append(homeButton(r))
    const pinBtn=create('span','pin-act'+(r.pinned?' pinned':''))
    pinBtn.title=r.pinned?'已固定到 Dock · 点击取消':'固定到 Dock'
    pinBtn.append(icon('M8 3H16M9 3v6l-4 5h14l-4-5V3M12 14v7',14))
    pinBtn.onclick=e=>{e.stopPropagation();send('togglePin',r.target)}
    b.append(pinBtn)
    b.oncontextmenu=e=>{e.preventDefault();send('togglePin',r.target)}
   }else if(!app){
    const key=action==='control'&&panel.startsWith('Alt')?panel:action==='restore'?'Ctrl + Alt + R':'Enter'
    b.append(create('kbd','',key))
   }
  }
  bind(b,r,i)
  list.append(b)
 })
 grid.hidden=editing||!grid.children.length
 const initial=home?Math.max(0,results.findIndex(r=>r.destination==='window')):0
 const prior=retain==null?initial:results.findIndex(r=>r.instance===retain)
 select(Math.max(0,prior)+offset)
 if(prior<0){enterPending=false;$('#index').textContent='原窗口已关闭，请重新选择'}
 if(enterPending){enterPending=false;run(results[selected])}
})
ready()
