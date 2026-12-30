export class Spring {
 constructor(value,frequency=4.4,damping=.73) {
  this.x=this.target=value;this.v=0;this.omega=2*Math.PI*frequency;this.zeta=damping
 }
 // Exact solution for an underdamped spring. Stable across variable refresh rates.
 step(dt){
  const w=this.omega,a=this.zeta*w,b=Math.sqrt(w*w-a*a),e=Math.exp(-a*dt)
  const s=Math.sin(b*dt)/b,c=Math.cos(b*dt),d=this.x-this.target
  this.x=this.target+e*(d*(c+a*s)+this.v*s)
  this.v=e*(this.v*(c-a*s)-d*w*w*s)
  if(Math.abs(this.x-this.target)<.001&&Math.abs(this.v)<.02){this.x=this.target;this.v=0}
  return this.x
 }
 get moving(){return this.v!==0||this.x!==this.target}
}
export const gaussian=(d,s)=>Math.exp(-(d*d)/(2*s*s))
export function driver(draw){
 let frame=0,last=0
 function run(now){
  const dt=last?Math.min(.05,(now-last)/1000):.008
  last=now;frame=0
  if(draw(dt,now)) frame=requestAnimationFrame(run);else last=0
 }
 return ()=>{if(!frame)frame=requestAnimationFrame(run)}
}

// Separate rAF cadence from JS work. Read and sort only when inspected.
export function frameProbe(name){
 const intervals=[],costs=[]
 let previous
 Object.defineProperty(window,name,{get(){
  const p95=a=>a.slice().sort((a,b)=>a-b)[Math.ceil(a.length*.95)-1]??0
  const elapsed=intervals.reduce((a,b)=>a+b,0)
  return Object.freeze({frames:costs.length,fps:elapsed?1000*intervals.length/elapsed:0,
   p95Ms:p95(intervals),paintP95Ms:p95(costs),samples:Object.freeze(intervals.slice())})
 }})
 return (now,start,moving)=>{
  if(previous==null){intervals.length=0;costs.length=0}
  else intervals.push(now-previous)
  costs.push(performance.now()-start)
  if(costs.length>240){costs.shift();intervals.shift()}
  previous=moving?now:null
 }
}
