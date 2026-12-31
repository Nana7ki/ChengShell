// Browser input is routed to the isolated Edge target. No input is sent to the desktop.
export async function verifyStageInteractions({run,send,check,wait,screenshot}){
 const input=(type,x,y)=>send('Input.dispatchMouseEvent',{type,x,y,button:'left',buttons:type==='mouseReleased'?0:1,clickCount:1})
 const press=async selector=>{
  const [x,y]=await run(`(()=>{
   const el=q('${selector}'),r=el.getBoundingClientRect()
   window.actionStart=messages.length
   el.addEventListener('pointerdown',e=>window.pointer=e.pointerId,{once:true})
   return [r.x+r.width/2,r.y+r.height/2]
  })()`)
  await input('mousePressed',x,y)
  return [x,y]
 }
 const cancel=async (selector,[x,y])=>{
  await run(`q('${selector}').dispatchEvent(new PointerEvent('pointercancel',{pointerId:pointer,bubbles:true}))`)
  await input('mouseReleased',x,y)
 }
 await run(`window.actions=()=>messages.slice(actionStart).filter(m=>m.type==='stageAction').map(m=>m.value)`)
 await cancel('#edgePill',await press('#edgePill'))
 await check('cancelled pill presses never reopen the stage',`actions().length===0`)
 await check('folded rail withdraws native thumbnails',`last('stagePorts')?.length===0`)
 await run(`host('shortcuts',{stage:'Ctrl + Alt + A'})
  host('stageReveal',true);host('stageState',initialStage);host('stageThumbs',initialThumbs)
  host('stageGroup',{active:true,count:2,names:['Edge','微信'],members:[{id:104,instance:4},{id:103,instance:3}]})`)
 await wait(320)
 await run(`window.portsMatch=()=>{
  const slots=all('.atomSlot:not([data-key^="tray:"])')
  const ports=last('stagePorts')
  return ports.length===slots.length&&ports.every((p,i)=>{
   const rect=slots[i].querySelector('.thumbBox').getBoundingClientRect()
   return slots[i].dataset.key===p.id+':'+p.instance&&['x','y','width','height'].every(k=>p[k]===rect[k])
  })
 }
 window.portBatches=()=>messages.filter(m=>m.type==='stagePorts').length
 window.portStart=portBatches()`)
 await check('native thumbnail targets use exact viewport coordinates','portsMatch()&&last("stagePorts").length===4')
 await run(`window.visiblePreview=el=>getComputedStyle(el).visibility==='visible'&&el.offsetHeight>0
  host('stageLive',[{id:102,instance:2},{id:103,instance:16}])`)
 await check('live layer only replaces matched images, never headers or card input',`!visiblePreview(q('.thumbImg'))&&
  all('.thumbImg').slice(1).every(visiblePreview)&&all('.cardBar').every(visiblePreview)&&all('.atomCard').every(clickable)&&portsMatch()`)
 await run(`host('stageLive',[])`)
 await check('image fallback returns when live layer is unavailable',`all('.thumbImg').length===4&&all('.thumbImg').every(visiblePreview)`)
 await check('rail tips reflect the registered shortcut',`['#edgePill','#foldBtn'].every(s=>q(s).dataset.tip.includes('Ctrl + Alt + A'))`)
 await check('a third pane can only be added from outside the current pair',
  `all('.joinChip:not([hidden])').map(b=>b.closest('.atomSlot').dataset.key).join(',')==='102:2,105:5'`)
 const firstAt=await run(`(()=>{const r=q('.atomCard').getBoundingClientRect();return {x:r.x+35,y:r.y+38}})()`)
 await send('Input.dispatchMouseEvent',{type:'mouseMoved',...firstAt})
 await wait(180)
 await check('join stays in the header and leaves the live preview and close button available',
  `['.joinChip','.splitChip','.closeChip'].every(s=>clickable(q(s))&&q(s).getBoundingClientRect().bottom<=q('.thumbBox').getBoundingClientRect().top+1)&&portsMatch()`)
 const joinAt=await press('.joinChip')
 await input('mouseReleased',...joinAt)
 await wait(420)
 await check('joining uses the selected third identity without swapping or leaving a tooltip',
  `actions().length===1&&actions()[0].action==='joinGroup'&&actions()[0].id===102&&actions()[0].instance===2&&q('#stageTip').hidden`)
 await run(`host('stageGroup',{active:true,count:2,names:['Edge','微信'],members:[{id:102,instance:2},{id:103,instance:3}]})`)
 await check('membership refresh is independent of equal application labels',
  `q('.joinChip').hidden&&!all('.joinChip')[2].hidden`)
 await check('active pair has a single-window action',`(()=>{
  const b=q('#groupBtn')
  if(!b||b.hidden||!clickable(b)||b.ariaLabel!=='回到单窗')return false
  b.click()
  return last('stageAction').action==='single'
 })()`)
 await run(`host('stageGroup',{active:false,count:3,names:['Edge','微信','文件资源管理器']});q('#groupBtn').click()`)
 await check('previous split can be restored with its app context',`q('#groupBtn').ariaLabel==='回到对照'&&
  q('#groupBtn').dataset.tip.includes('文件资源管理器')&&last('stageAction').action==='resumeGroup'`)
 await check('suspended layouts never expose a third-pane action',`all('.joinChip').length===4&&all('.joinChip').every(el=>el.hidden)`)
 await screenshot('stage-resume')
 const groupAt=await run(`(()=>{const r=q('#groupBtn').getBoundingClientRect();return {x:r.x+r.width/2,y:r.y+r.height/2}})()`)
 await send('Input.dispatchMouseEvent',{type:'mouseMoved',...groupAt})
 await wait(420)
 await check('compare tooltip clears the top bar and all preview images',`(()=>{
  const tip=q('#stageTip'),r=tip.getBoundingClientRect()
  return !tip.hidden&&tip.textContent.includes('回到对照')&&r.top>=42&&r.right<=innerWidth&&
   all('.thumbBox').every(box=>{const b=box.getBoundingClientRect();return r.right<=b.left||r.left>=b.right||r.bottom<=b.top||r.top>=b.bottom})
 })()`)
 await screenshot('stage-tip')
 await check('window names stay together in the compare tooltip',`(()=>{
  const names=all('#stageTip .tipApps span')
  return names.length===3&&names.at(-1).textContent==='文件资源管理器'&&
   names.every(el=>el.offsetHeight>0&&el.offsetHeight<19&&el.scrollWidth<=el.clientWidth+1)
 })()`)
 await cancel('.atomCard',await press('.atomCard'))
 await check('cancelled card presses never activate a window','actions().length===0')
 const [x,y]=await press('.atomCard')
 await input('mouseMoved',x+94,y)
 await run(`window.firstCard=q('.atomCard');window.firstImage=q('.thumbImg')
  window.updated={...initialStage,cards:initialStage.cards.map(c=>({...c,title:'新标题',unreadCount:0}))}
  host('stageState',updated)`)
 await check('drag survives title refresh without leaving its native hit area',`(()=>{
  const card=q('.atomCard'),r=card.getBoundingClientRect(),a=last('region').hit[1]
  return card===firstCard&&card.hasPointerCapture(pointer)&&firstImage===q('.thumbImg')&&
   Math.abs(r.left-a[0])<.4&&Math.abs(r.right-a[0]-a[2])<.4&&q('.splitChip').textContent.includes('松开')
 })()`)
 await screenshot('stage-drag')
 await input('mouseReleased',x+94,y)
 await check('one inward drag sends one split with the original window identity',`actions().length===1&&
  actions()[0].action==='split'&&actions()[0].id===102&&actions()[0].instance===2&&
  firstCard===q('.atomCard')&&q('.cardTitle').textContent.includes('新标题')&&!q('.unreadBadge:not([hidden])')`)
 await check('split and close stay outside the native thumbnails',`all('.closeChip,.splitChip').every(el=>
  el.closest('.cardBar')!==null&&el.getBoundingClientRect().bottom<=el.closest('.atomCard').querySelector('.thumbBox').getBoundingClientRect().top)`)
 const clickAt=await press('.atomCard')
 await input('mouseReleased',...clickAt)
 await check('one normal click requests a single swap with origin card bounds',`actions().length===1&&actions()[0].action==='swap'&&actions()[0].instance===2&&actions()[0].rect?.width>100&&actions()[0].rect?.height>60`)
 await check('metadata refresh does not rebind native thumbnails','portBatches()===portStart')
 await run(`host('stageState',{...initialStage,cards:[initialStage.cards[1],initialStage.cards[0],initialStage.cards[2],initialStage.cards[3]]})`)
 await check('reordering cards animates displaced slots smoothly',`all('.atomSlot').slice(0,2).every(s=>s.getAnimations().length>0)`)
 await wait(260)
 await check('reordered slots settle with exact native thumbnail targets','portsMatch()')
 await run(`host('stageState',initialStage)`)
 await wait(260)
 await run(`window.wheel=(dy,dx=0)=>q('#cards').dispatchEvent(new WheelEvent('wheel',{deltaY:dy,deltaX:dx,cancelable:true}))
  actionStart=messages.length;wheel(0,120);wheel(1);wheel(35);wheel(80);wheel(92)`)
 await check('touchpad inertia turns just one page',`actions().length===1&&actions()[0].action==='nextPage'`)
 await wait(280)
 await run(`wheel(-120)`)
 await check('new scroll gesture can turn back',`actions().length===2&&actions()[1].action==='prevPage'`)
 await run(`host('stageState',initialStage);styleView({dark:true})
  window.setRail=(width,side)=>host('stageConfig',{width,side,railBounds:{
   left:side==='right'?innerWidth-width-18.4:18.4,top:52,width,height:889.6}})
  window.fitsRail=(expected=5)=>{
   const r=q('#railHead').getBoundingClientRect()
   const controls=all('#railHead .headLabel,#railHead button:not([hidden])')
   let edge=r.left
   for(const el of controls){
    const b=el.getBoundingClientRect()
    if(b.left<edge-.1||b.right>r.right+.1||b.width<16||b.height<14||el.scrollWidth>el.clientWidth+1)return false
    edge=b.right
   }
   return controls.length===expected&&all('.atomCard').every(el=>{
    const b=el.getBoundingClientRect()
    return Math.abs(b.width-r.width)<.1&&Math.abs(b.left-r.left)<.1
   })
  }`)
 await check('all headers fit with pagination, compare and fold on either side',`(()=>{
  for(const side of ['left','right'])for(let w=176;w<=272;w+=4){
   setRail(w-.8,side)
   if(!fitsRail())return false
  }
  return true
 })()`)
 await check('a two-digit page count keeps both edges clickable',`(()=>{
  host('stageState',{...initialStage,page:9,pageCount:10,overflowCount:36})
  for(let w=176;w<=272;w+=4){
   setRail(w-.8,'left')
   if(!fitsRail())return false
  }
  return true
 })()`)
 await check('unpaged compare button and title stay inside the shell',`(()=>{
  host('stageState',{...initialStage,pageCount:1})
  for(let w=176;w<=272;w+=4){
   setRail(w-.8,'left')
   if(!fitsRail(4))return false
  }
  host('stageState',initialStage)
  return true
 })()`)
 await run(`setRail(175.2,'right')`)
 await wait(300)
 await check('right-side fractional rail updates native ports','portsMatch()&&last("stagePorts")[0].x>200')
 await screenshot('stage-narrow-right')
 const [rx,ry]=await press('.atomCard')
 await input('mouseMoved',rx-94,ry)
 await input('mouseReleased',rx-94,ry)
 await check('right rail splits on leftward drag',`actions().length===1&&actions()[0].action==='split'`)
 await run(`host('stageGroup',{count:0,active:false,names:[]});setRail(251.2,'left')
  window.reused={...initialStage.cards[0],instance:21}
  host('stageState',{cards:[reused],main:initialStage.main})
  host('stageThumbs',initialThumbs)`)
 await wait(80)
 await check('a new page replaces the entire native thumbnail list',`portsMatch()&&last('stagePorts').length===1&&last('stagePorts')[0].instance===21`)
 await check('late image cannot follow a recycled window handle',`q('#groupBtn').hidden&&!q('.thumbImg')&&
  !firstImage.isConnected&&!firstImage.hasAttribute('src')&&q('.atomCard').dataset.live==='false'`)
 await run(`host('stageLive',[{id:102,instance:2}])`)
 await check('stale native reply leaves replacement window visible',`visiblePreview(q('.liveMiniStage'))`)
 await run(`host('stageLive',[{id:102,instance:21}])`)
 await check('live frame covers only its own icon fallback',`!visiblePreview(q('.liveMiniStage'))&&q('.atomCard').dataset.live==='true'`)
 await run(`host('stageReveal',false);host('stageReveal',true)`)
 await check('reopening starts with visible fallback pending a new live reply',`visiblePreview(q('.liveMiniStage'))`)
 await run(`host('stageThumbs',[{...initialThumbs[0],instance:21}]);host('stageState',{cards:[{...reused,minimized:true}]})`)
 await check('last frame stays visible without claiming a live minimized window',`!!q('.thumbImg')&&
  q('.atomCard').dataset.live==='false'&&getComputedStyle(q('.thumbImg')).objectFit==='contain'`)
 await run(`window.beforeBlock=q('.thumbImg')
  host('stageState',{cards:[{...reused,title:'retired frame',previewBlocked:true}]})
  host('stageLive',[{id:102,instance:21}])
  host('stageThumbs',[{...initialThumbs[0],instance:21}])`)
 await wait(80)
 await check('protected cards discard cached and late frames, ports and document names',`
  !beforeBlock.isConnected&&!beforeBlock.hasAttribute('src')&&!q('.thumbImg')&&
  visiblePreview(q('.liveMiniStage'))&&q('.miniSubtitle').textContent==='预览受保护'&&
  !q('.atomCard').textContent.includes('retired frame')&&q('.atomCard').dataset.live==='false'&&
  last('stagePorts').length===0`)
 await run(`host('stageState',{cards:[reused]})`)
 await wait(70)
 await check('lifting protection waits for a fresh frame and restores the port',`
  !q('.thumbImg')&&last('stagePorts').length===1&&last('stagePorts')[0].instance===21`)
 await run(`host('stageThumbs',[{...initialThumbs[0],instance:21}])`)
 await check('fresh frames can return after protection is lifted',`!!q('.thumbImg')&&q('.atomCard').dataset.live==='true'`)
 await run(`window.cachedBeforeFold=q('.thumbImg')
  host('stageGroup',{count:2,active:false,names:['private-title-A','private-title-B']})
  host('stageReveal',false)
  host('stageThumbs',[{...initialThumbs[0],instance:21}])
  host('stageReveal',true)`)
 await check('a folded rail discards cached and in-flight frames before revealing again',
  `!cachedBeforeFold.isConnected&&!cachedBeforeFold.hasAttribute('src')&&!q('.thumbImg')&&
   visiblePreview(q('.liveMiniStage'))&&q('.atomCard').dataset.live==='false'`)
 await check('a stale comparison title cannot be exposed by reopening the rail',
  `!q('#groupBtn').outerHTML.includes('private-title')&&!q('#stageTip').textContent.includes('private-title')`)
 await run(`host('stageGroup',{count:2,active:true,names:['private-title-A','private-title-B']})
  host('stageGroup',{count:0,active:false,names:[]})`)
 await check('discarded comparison descriptions are removed even from hidden controls',
  `q('#groupBtn').hidden&&!q('#groupBtn').outerHTML.includes('private-title')`)
 await run(`host('stageState',{cards:[reused]})
  host('stageThumbs',[{...initialThumbs[0],instance:21}])`)
 await check('a new preview can be published after a fold',`!!q('.thumbImg')&&q('.atomCard').dataset.live==='true'`)
 await run(`host('stageState',{cards:[{id:0,instance:0,trayOnly:true,source:'QQ',name:'QQ',unreadCount:3}]})`)
 await wait(80)
 await check('tray-only cards have no native targets','portsMatch()&&last("stagePorts").length===0')
 await check('tray-only shortcut has no unusable split or close controls',`!!q('.atomCard')&&!q('.splitChip,.closeChip')`)
 await run(`host('stageState',{main:initialStage.main,cards:[]})`)
 await wait(80)
 await check('single window leaves just the header in the native region',`!q('#cards').childElementCount&&
  last('region').hit.length===1&&last('region').glass.length===1&&clickable(q('#railHead'))`)
 await screenshot('stage-solo')
 await run(`host('stageState',initialStage);host('stageThumbs',initialThumbs)`)
 await wait(80)
 await check('ports rebind after the single-window view','portsMatch()&&last("stagePorts").length===4')
 await send('Emulation.setDeviceMetricsOverride',{width:448,height:960,deviceScaleFactor:1.25,mobile:false})
 await run(`setRail(251.2,'left')
  host('stageGroup',{count:2,active:false,names:['Edge','微信']})`)
 await wait(150)
 await check('125% rail aligns to the physical main slot without scaling the live previews',`(()=>{
  const px=n=>Math.round(n*devicePixelRatio)
  const header=q('#railHead').getBoundingClientRect(),lastCard=all('.atomCard').at(-1).getBoundingClientRect()
  return devicePixelRatio===1.25&&px(header.left)===23&&px(header.right)===337&&px(header.top)===65&&px(lastCard.bottom)===1177&&
   portsMatch()&&last('stagePorts').every(p=>px(p.x)===23&&px(p.width)===314)
 })()`)
 await screenshot('stage-125-dark')
 await run(`host('stageState',{...initialStage,pageCount:1,cards:initialStage.cards.slice(0,2)});styleView({dark:false})`)
 await wait(480)
 await check('two-card comparison is labelled and uses real preview bounds',`q('#groupBtn span').offsetWidth>0&&
  q('#groupBtn span').textContent==='回到对照'&&fitsRail(4)&&portsMatch()&&last('stagePorts').length===2`)
 await screenshot('stage-125-light-pair')
 await run(`host('stageConfig',{enabled:false})`)
 await wait(80)
 await check('turning off workbench releases every hit and thumbnail',`last('stagePorts').length===0&&!last('region').hit.length&&!last('region').glass.length`)
}
