// Find the opaque shoulder nearest the optical top-right corner. The
// thumbnail is already decoded for contrast sampling. Ignore faint shadows.
export function badgeAnchor(pixels,side){
 let best=Infinity,x=.86,y=.14
 for(let row=0;row<side;row++)for(let col=0;col<side;col++){
  if(pixels[4*(row*side+col)+3]<144)continue
  const u=(col+.5)/side,v=(row+.5)/side
  const cost=(u-.86)**2+(v-.14)**2
  if(cost<best){best=cost;x=u;y=v}
 }
 return [x,y]
}
