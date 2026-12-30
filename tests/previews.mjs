// Only synthetic inputs enter the screenshots. No desktop capture or external requests.
import {writeFileSync,mkdirSync} from 'node:fs'
import {join} from 'node:path'
import {setTimeout as wait} from 'node:timers/promises'
import assert from 'node:assert/strict'

const apps=[
 ['文件','53b9fe','2564df','M4 6h6l2 2h8v11H4z M4 11h16'],
 ['画板','ffab72','f04d88','M6 18l2-5L17 4l3 3-9 9z M14 7l3 3'],
 ['终端','54627f','181c38','M5 7l5 5-5 5m8 0h6'],
 ['浏览器','47e3cf','0b74ce','M12 4a8 8 0 1 1 0 16 8 8 0 1 1 0-16M4 12h16M12 4q-6 8 0 16 6-8 0-16'],
 ['笔记','fdd06a','ff8645','M6 4h12v16H6z M10 9h5m-5 4h4'],
 ['聊天','69e998','11b99d','M12 5Q3 5 4 12q0 4 4 5v3l4-2q8 0 8-6 0-7-8-7M9 12h.1m5 0h.1'],
 ['音乐','ff89b5','e53e65','M9 17V6l10-2v11M9 16a2.5 2.5 0 1 1-5 1 2.5 2.5 0 1 1 5-1M19 14a2.5 2.5 0 1 1-5 1 2.5 2.5 0 1 1 5-1'],
 ['相册','c392ff','6255eb','M4 5h16v14H4z M4 16l6-6 4 4 2-2 4 4M15 9h.1'],
 ['邮件','79d3ff','446af5','M4 6h16v12H4z M4 7l8 6 8-6'],
 ['设置','9cacbf','505d78','M5 8h3m4 0h7M5 16h7m4 0h3M8 8a2 2 0 1 1 4 0 2 2 0 1 1-4 0M12 16a2 2 0 1 1 4 0 2 2 0 1 1-4 0']
].map(([name,a,b,path],i)=>({name,target:'demo-'+i,icon:'data:image/svg+xml;base64,'+Buffer.from(
 '<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 24 24"><linearGradient id="g" x2=".4" y2="1"><stop stop-color="#'+a+'"/><stop offset="1" stop-color="#'+b+'"/></linearGradient><rect x=".4" y=".4" width="23.2" height="23.2" rx="6" fill="url(#g)"/><path d="'+path+'" stroke="white" fill="none" stroke-width="1.6" stroke-linejoin="round" stroke-linecap="round"/></svg>').toString('base64')}))

function landscape(dark){
 const c=document.createElement('canvas')
 c.width=1600;c.height=960
 const g=c.getContext('2d')
 const gradient=(x,y,u,v,colors)=>{
  const f=g.createLinearGradient(x,y,u,v)
  colors.forEach((col,i)=>f.addColorStop(i/(colors.length-1),col))
  return f
 }
 g.fillStyle=gradient(0,0,300,650,dark?['#080e32','#342b72','#b066ac','#ffaf93']:['#75bdf4','#c3e4ff','#ffecde','#ffb594'])
 g.fillRect(0,0,c.width,c.height)
 const glow=g.createRadialGradient(935,357,20,935,357,560)
 glow.addColorStop(0,dark?'#ffb2a9ac':'#ffe7bbff');glow.addColorStop(1,'#ff97c300')
 g.fillStyle=glow;g.fillRect(0,0,c.width,c.height)
 let seed=78
 const rand=()=>((seed=seed*16807%2147483647)/2147483647)
 if(dark)for(let i=0;i<430;i++){
  const x=rand()*1600,y=rand()*410,r=rand()**3*1.55+.3
  g.fillStyle='rgba(255,255,255,'+rand()*(1-y/450)+')'
  g.beginPath();g.arc(x,y,r,0,7);g.fill()
 }
 g.fillStyle=gradient(0,245,0,477,dark?['#fff8da','#ffd3aa','#ff998b']:['#fff','#fff5b9'])
 g.beginPath();g.arc(935,357,116,0,7);g.fill()
 const waves=[
  'M0 340 C365 232 600 640 980 400 S1450 190 1600 300',
  'M0 205 C480 238 671 655 1180 485 S1540 275 1600 304',
  'M0 560 C432 852 726 450 1120 547 S1440 624 1600 500',
  'M0 660 C400 497 731 895 1160 602 S1470 410 1600 365',
  'M0 349 C455 565 512 822 1010 717 S1465 611 1600 746',
  'M0 490 C285 654 494 1030 1060 741 S1458 566 1600 512',
  'M0 789 C539 511 741 1111 1397 731 Q1552 660 1600 655'
 ]
 const shades=dark?
 [['#ef8b97','#854fad','#483189'],['#8b4eaf','#693dad','#352b81'],['#7565ec','#3c48b7','#333185'],['#a882ff','#4a4fcb','#1a2b71'],['#495ede','#273688','#18174d'],['#499bd8','#24458b','#101840'],['#2679af','#192e66','#0a1339']]:
 [['#ffc2b2','#ef99b5','#d787b1'],['#c9adff','#938ee5','#6b78c2'],['#b4caff','#8791de','#685ab6'],['#bff2ff','#62b6e9','#516aca'],['#9be4ea','#4da4cf','#396eac'],['#9be6fb','#497ed6','#4146a9'],['#78b7f1','#406ab6','#374494']]
 waves.forEach((d,i)=>{
  const path=new Path2D(d+' L1600 960 H0Z')
  g.fillStyle=gradient(750,275+i*72,825,585+i*76,shades[i])
  g.fill(path);g.strokeStyle='#ffffff38';g.stroke(path)
 })
 const pixels=g.getImageData(0,0,1600,960)
 for(let i=0;i<pixels.data.length;i+=4){
  const n=(rand()-.5)*3
  for(let k=0;k<3;k++)pixels.data[i+k]+=n
 }
 g.putImageData(pixels,0,0)
 document.body.style.background='url('+c.toDataURL()+')'
}

export async function renderPreviews({root,send,run,open,source,manifests}){
 const output=join(root,'docs','assets')
 mkdirSync(output,{recursive:true})
 await send('Emulation.setDefaultBackgroundColorOverride',{color:{r:0,g:0,b:0,a:0}})
 for(const dark of [true,false]){
  const setup=`const OriginalDate=Date;window.Date=class extends OriginalDate{
   static now(){return new OriginalDate(2026,0,1,18,26,35).getTime()}
   constructor(...a){super(...(a.length?a:[Date.now()]))}
  };styleView({dark:`+dark+`,widgetsLocked:true,size:54})
  window.apps=`+JSON.stringify(apps)
  const layers=[]
  // Leave the widget document before resizing so its cross-origin frames do not remount during navigation.
  await send('Page.navigate',{url:'about:blank'})
  await wait(240)
  async function capture(x,y){
   await wait(650)
   assert.deepEqual(await run("messages.filter(m=>m.type==='error')"),[])
   const {data}=await send('Page.captureScreenshot',{format:'png'})
   layers.push({x,y,data})
  }
  await open('dock',1600,260)
  await run(setup+`;host('pins',apps);host('dodge',{bottom:false});mouse('#shelf','mouseenter')
   q('#shelf').dispatchEvent(new MouseEvent('mousemove',{clientX:841}))`)
  await capture(0,700)
  await open('topbar-island',1600,300)
  await run(setup+`;host('stats',{wifi:true,online:true,input:'ZH',up:18700,down:809000,battery:83});host('sound',{volume:56})`)
  if(dark)await run(`host('inbox',{items:[{source:'Weixin',title:'设计小组',body:'两套配色都准备好了。你喜欢日落，还是晨光？'}],keys:[1],updated:1,reveal:true})`)
  await wait(1050)
  assert.equal(await run("q('time').textContent"),'18:26')
  await capture(0,0)
  if(!dark){
   await open('launcher',710,522)
   await run(setup+`;host('show',true)
   host('results',{requestId:last('search').requestId,customized:true,rows:[
    ...apps.slice(0,6).map(a=>({...a,custom:true,group:'我的常用'})),
    {name:'海岸线 · 配色草稿',destination:'window',icon:apps[1].icon,detail:'画板',group:'切换窗口'},
    {name:'春日摄影计划',destination:'window',icon:apps[4].icon,detail:'笔记',group:'切换窗口'},
    {name:'插画素材',destination:'folder',detail:'快捷启动',group:'工作目录'},
    {name:'镜头脚本',destination:'folder',detail:'快捷启动',group:'工作目录'}
   ].map((r,i)=>({...r,key:String(i)}))})`)
   await capture(445,164)
  }
  await open('desktop-widgets',1600,960)
  await run(source('src/ChengShell.Host/Slots.js'))
  await run(setup+`;styleView({positions:{'ai-quota':{x:1200,y:88},'system-vitals':{x:1200,y:384}},
   workspace:['灵感','素材','脚本','海报'].map(path=>({path,folder:true}))})
   host('plugins',`+JSON.stringify(manifests)+`)
   host('track',{title:'潮汐来信',artist:'海岸电台 · 示例',playing:true,color:'#ffa586',cover:apps[7].icon})
   host('date',{lunar:'冬月十三',festival:'元旦'})
   host('metrics',{cpu:16,memory:42,up:18700,down:809000})
   host('quota',{updatedAt:Date.now(),items:['Atlas','Echo','Nova','Orbit'].map((name,i)=>({
    name,id:name,details:[{label:'演示额度',value:'· 剩余'}],primary:{value:[82,56,73,38][i],unit:'%'},progress:[.82,.56,.73,.38][i]}))})
   ;(`+landscape.toString()+')('+dark+')')
  await wait(800)
  assert.equal(await run("all('iframe[data-ready]').length"),2)
  await run(`for(let i=0;i<44;i++){
    host('metrics',{cpu:16,memory:42,up:170000+95000*Math.sin(i),down:490000+220000*Math.sin(i*.48)+110000*Math.sin(i*1.5)})
    host('peak',.28+.24*Math.sin(i*2)+.18*Math.sin(i*.7))
   }
   host('metrics',{cpu:16,memory:42,up:18700,down:809000})`)
  const wallpaper=await run("document.body.style.backgroundImage.split(',')[1].split(String.fromCharCode(34))[0]")
  writeFileSync(join(root,'.local',dark?'sunset.png':'dawn.png'),Buffer.from(wallpaper,'base64'))
  await run(`Promise.all(`+JSON.stringify(layers)+`.map(async ({x,y,data})=>{
   const im=new Image();im.src='data:image/png;base64,'+data;await im.decode()
   im.style.cssText='position:absolute;left:'+x+'px;top:'+y+'px;z-index:99'
   document.body.append(im)
  }))`)
  await wait(350)
  const result=await send('Page.captureScreenshot',{format:'png'})
  writeFileSync(join(output,dark?'dark.png':'light.png'),Buffer.from(result.data,'base64'))
  console.log('Rendered synthetic preview',dark?'dark':'light')
 }
}
