import {create,send,icon} from '../shared/bridge.js'

const paths={
 desktop:'M3 4h18v13H3z M8 21h8 M12 17v4',
 downloads:'M12 3v12 M7 10l5 5 5-5 M4 16v4h16v-4',
 documents:'M6 3h8l4 4v14H6z M9 12h6 M9 16h6',
 explorer:'M4 4h16v11H4zM4 15l-2 5h20l-2-5M10 18h4',
 folder:'M2 6Q2 4 4 4h5l3 3h8q2 0 2 2v9q0 2-2 2H4q-2 0-2-2z M2 10h20',
 app:'M3 4h18v16H3z M3 9h18 M7 6.5h.1 M10 6.5h.1',
 plus:'M5 12h14M12 5v14',prev:'M15 5l-7 7 7 7',next:'M9 5l7 7-7 7'
}
const action=(action,path)=>send('workspace',{action,path})
function button(label,mark,title,click){
 const el=create('button','')
 if(mark)el.append(icon(paths[mark],15))
 if(label)el.append(create('span','ell',label))
 el.title=title;el.ariaLabel=title;el.onclick=click
 return el
}
export function workspace(el,p,entries,menu,sync){
 const head=create('div','workHead'),places=create('div','places'),items=create('div','workItems')
 const pageSize=4,pages=Math.max(1,Math.ceil(entries.length/pageSize))
 let page=0
 function add(e){
  const r=e.currentTarget.getBoundingClientRect()
  menu(r.right-150,r.bottom+4,[
   ['添加文件夹',()=>action('folder')],
   ['添加应用或文件',()=>action('file')]
  ])
 }
 function paint(){
  head.replaceChildren(create('strong','flex','快捷启动'))
  if(pages>1){
   head.append(button('','prev','上一页',()=>turn(-1)),create('span','page',(page+1)+' / '+pages),
    button('','next','下一页',()=>turn(1)))
  }
  head.append(button('添加','plus','添加文件夹、应用或文件',add))
  items.replaceChildren()
  for(const {path,folder} of entries.slice(page*pageSize,(page+1)*pageSize)){
   const app=!folder&&/\.(exe|lnk)$/i.test(path)
   const file=path.split('\\').filter(Boolean).at(-1)||path
   const b=button(app?file.slice(0,-4):file,folder?'folder':app?'app':'documents',
    path+' · 右键管理',()=>action('open',path))
   b.dataset.kind=folder?'folder':app?'app':'file'
   b.oncontextmenu=e=>{
    e.stopPropagation()
    menu(e.clientX,e.clientY,[
     ['移到最前',()=>action('first',path)],
     ['打开所在位置',()=>action('locate',path)],
     ['从快捷启动移除',()=>action('remove',path)]
    ])
   }
   items.append(b)
  }
  if(!entries.length){
   const b=button('拖入文件夹、应用或常用文件','folder','点击添加，也可直接拖入',add)
   b.className='dropHint';items.append(b)
  }
 }
 function turn(delta){page=(page+delta+pages)%pages;paint();sync()}
 for(const {label,target} of p.shortcuts||[]){
  const b=button(label,target,label,()=>send('place',{id:p.id,generation:p.generation,target}))
  b.dataset.place=target
  places.append(b)
 }
 el.replaceChildren(head,places,items)
 paint()
 el.ondragover=e=>{
  if(!e.dataTransfer.types.includes('Files'))return
  e.preventDefault();e.dataTransfer.dropEffect='link'
  el.classList.add('dropping')
 }
 el.ondragleave=e=>{if(!el.contains(e.relatedTarget))el.classList.remove('dropping')}
 el.ondrop=e=>{
  e.preventDefault();el.classList.remove('dropping')
  const files=[...e.dataTransfer.files]
  if(files.length)chrome.webview.postMessageWithAdditionalObjects({type:'drop'},files)
 }
}
