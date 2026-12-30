import {icon,create} from './bridge.js'

// The control center and the island share a WebView2 profile. Never send
// notification bodies or window IDs across views, or save the queue to disk.
export const channel=new BroadcastChannel('chengshell-island')
export const sources={
 Weixin:{name:'微信',light:'#16804c',dark:'#57efab',
  lines:['M9 16 5 18l.7-3.8A6.2 6.2 0 0 1 2 9c0-3.6 3.4-6.4 7.6-6.4 4 0 7.2 2.4 7.5 5.7M20.8 18.4l.6 3-3.3-1.6a8 8 0 0 1-2.3.3c-3.6 0-6.5-2.4-6.5-5.4s2.9-5.4 6.5-5.4 6.5 2.4 6.5 5.4c0 1.4-.6 2.7-1.5 3.7Z','M6.8 7.8h.2m4.6 0h.2M13.6 14h.2m4 0h.2']},
 QQ:{name:'QQ',light:'#00739f',dark:'#64d9ff',
  lines:['M6.2 10.4C6.1 5.3 8.2 2 12 2s5.9 3.3 5.8 8.4c2 2.9 3.2 7.4 2.2 7.4-.6 0-1.4-.7-2-1.7-.2 1.2-.8 2.1-1.4 2.8 2.9 1.8 1 3.7-4.6 2.3-5.6 1.4-7.5-.5-4.6-2.3-.6-.7-1.2-1.6-1.4-2.8-2.9 4.3-3-.6.2-5.7Z','M10 7v.6m4-.6v.6M10.4 10q1.6-1 3.2 0M6.2 11.5q5.8 2.6 11.6 0M9.5 13v2.7']},
 Antigravity:{name:'AGY',light:'#8045c7',dark:'#d3a3ff',
  lines:['M2 19.5C8 15 7.4 3.7 12 3.7S16 15 22 19.5C17 19 14.4 10.6 12 10.6S7 19 2 19.5Z','M12 15q.6 3 3.4 3.4-2.8.5-3.4 3.3-.4-2.8-3.3-3.3Q11.6 18 12 15Z']},
 Codex:{name:'Codex',light:'#06766f',dark:'#61efdc',
  lines:['M7 4h10q5 0 5 5v6q0 5-5 5H7q-5 0-5-5V9q0-5 5-5Z','M7 9l3.3 3L7 15m6 .2h4']}
}
export function emblem(source,size=25){
 const brand=sources[source]||sources.Codex
 const mark=create('span','emblem')
 const svg=icon(brand.lines[0],size)
 const detail=icon(brand.lines[1]).firstChild
 if(source==='Antigravity'){detail.style.fill=detail.style.stroke='var(--gold)'}
 if(source==='Weixin')detail.style.strokeWidth=2.4
 svg.append(detail);mark.append(svg)
 return mark
}
export function tint(el,key){
 const source=sources[key]||sources.Codex
 el.style.setProperty('--glow',source.dark)
 el.style.setProperty('--tone',source.light)
}
