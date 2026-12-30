import {on,clip} from './bridge.js'
for(const event of ['style','material'])on(event,({config:c,palette:p})=>{
 const root=document.documentElement
 const mode=c.dark?'dark':'light'
 const switching=root.dataset.mode!==mode
 const geometry=root.style.getPropertyValue('--cs-radius')!==c.radius+'px'
 if(switching)root.classList.add('switching')
 root.dataset.mode=mode
 const tokens={...p,radius:c.radius+'px',blur:c.blur+'px',warm:c.warmth/700,size:c.size+'px'}
 for(const [k,v] of Object.entries(tokens))root.style.setProperty('--cs-'+k,v)
 if(geometry||switching)requestAnimationFrame(()=>{
  if(geometry)clip()
  if(switching)requestAnimationFrame(()=>root.classList.remove('switching'))
 })
})
