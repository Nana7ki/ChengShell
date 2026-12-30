import {$,create,icon,on,send} from '../shared/bridge.js'

const refresh=$('#refreshWireless'),note=$('#radioNote'),paired=$('#paired')
const labels={On:'已开启',Off:'已关闭',Restricted:'权限受限',Missing:'未检测到设备',Unknown:'状态未知',Mixed:'部分已开启'}
const symbols={
 WiFi:'M2 8a15 15 0 0 1 20 0M5 12a11 11 0 0 1 14 0M8 16a7 7 0 0 1 8 0M12 20h.01',
 Bluetooth:'M5 6l14 11-7 5V2l7 5L5 18'
}
let pending=false
const cards=[...document.querySelectorAll('.radio')]
function message(text){
 note.hidden=!text;note.textContent=text||''
}
function busy(value){
 pending=value
 refresh.disabled=value
 for(const card of cards)card.querySelector('.switch').disabled=value||!['On','Off','Mixed'].includes(card.dataset.state)
}
export function refreshWireless(){
 if(pending)return
 busy(true);message('正在读取设备…')
 send('readWireless')
}
refresh.prepend(icon('M20 5v5h-5M20 10a8 8 0 1 0-.8 6',14))
refresh.onclick=refreshWireless
for(const card of cards){
 const kind=card.dataset.kind
 card.querySelector('strong').prepend(icon(symbols[kind],18))
 const manage=card.querySelector('.manageRadio')
 manage.append(icon('M6 18 18 6M7 6h11v11',13))
 manage.onclick=()=>send('connectionSettings',kind)
 card.querySelector('.switch').onclick=()=>{
  if(pending)return
  const enabled=card.dataset.state!=='On'
  busy(true)
  message((enabled?'正在开启':'正在关闭')+(kind==='WiFi'?' Wi-Fi…':'蓝牙…'))
  send('changeRadio',{kind,enabled})
 }
}
function networkLabel(power,n){
 if(n.wireless&&power!=='Off')return n.ssid?'已连接 · '+n.ssid:'已连接 Wi-Fi'
 if(n.ethernet)return power==='Off'?'有线网络 · Wi-Fi 已关':'已连接以太网'
 return power==='On'?(n.available===false?'连接状态未知':'未连接'):labels[power]
}
on('wireless',({state,error})=>{
 const devices=state?.devices
 const connected=devices?.filter(d=>d.connected).length||0
 for(const card of cards){
  const wifi=card.dataset.kind==='WiFi'
  const power=(wifi?state?.wiFi:state?.bluetooth)||'Unknown'
  card.dataset.state=power
  const toggle=card.querySelector('.switch'),status=card.querySelector('.radioState')
  if(['On','Off','Mixed'].includes(power))toggle.ariaPressed=power==='Mixed'?'mixed':String(power==='On')
  else toggle.removeAttribute('aria-pressed')
  toggle.title=labels[power]
  status.textContent=wifi?networkLabel(power,state?.network||{}):
   power==='On'&&connected?connected+' 台已连接':labels[power]
  status.title=status.textContent+' · '+labels[power]
 }
 paired.replaceChildren()
 paired.hidden=state?.bluetooth!=='On'&&state?.bluetooth!=='Mixed'
 if(!paired.hidden){
  if(!devices?.length)paired.textContent=devices?'暂无已配对设备':'无法读取设备，请打开蓝牙设置'
  for(const device of devices||[]){
   const row=create('div','row'),name=create('span','ell flex',device.name)
   name.title=device.name
   row.dataset.connected=device.connected===true
   row.append(name,create('span','',device.connected?'已连接':'已配对'))
   paired.append(row)
  }
 }
 message(error)
 busy(false)
})
