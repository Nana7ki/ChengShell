// SetWindowRgn clips the WebView too. Retain the old silhouette until the
// outgoing transition settles. A reversal cancels cleanup, not the transition.
export function retreat(node,region){
 const reduced=matchMedia('(prefers-reduced-motion: reduce)')
 let away=false,clipped=false,ticket=0
 return {
  get clipped(){return clipped},
  set(next){
   if(next===away)return
   away=next
   const id=++ticket
   clipped=false
   node.classList.toggle('away',away)
   region()
   if(!away)return
   const finish=()=>{
    if(id!==ticket)return
    clipped=true
    region()
   }
   if(reduced.matches)finish()
   else Promise.allSettled(node.getAnimations().map(a=>a.finished)).then(finish)
  }
 }
}
