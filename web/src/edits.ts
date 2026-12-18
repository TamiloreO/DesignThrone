import {clamp,duration,locate,offset,uid,type Project,type Clip} from './model'
export type Op='split'|'earlier'|'later'|'duplicate'|'delete'|'in'|'out'

// Transform clip-local overlay times through source space so the same source
// frames keep their stickers at a new trim point or playback rate.
export function retime(c:Clip, next:Clip): Clip {
  if (!c.stickers?.length) return next
  const map=(v:number)=>clamp((c.start+c.speed*v-next.start)/next.speed,0,duration(next))
  return {...next,stickers:c.stickers.map(s=>({...s,start:map(s.start),end:map(s.end)})).filter(s=>s.end-s.start>1e-7)}
}
function halves(c:Clip,from:number,to:number){
  const left=retime(c,{...c,end:c.start+from*c.speed,fadeOut:0,audioOut:0})
  const right=retime(c,{...c,id:uid(),start:c.start+to*c.speed,fadeIn:0,audioIn:0,transition:'Cut'})
  return [left,right]
}

/** Remove a clip-local interval and snap the two remaining pieces together. */
export function cutRange(p:Project,id:string,from:number,to:number){
  const i=p.clips.findIndex(c=>c.id===id),c=p.clips[i]
  if(!c||![from,to].every(Number.isFinite)||from<0||to>duration(c)||to-from<1/p.fps-.001)return
  const left=Math.round(from*p.fps)/p.fps,right=Math.round(to*p.fps)/p.fps
  if(left<1/p.fps-1e-7||right-left<1/p.fps-1e-7||duration(c)-right<1/p.fps-1e-7)return
  const clips=p.clips.slice()
  clips.splice(i,1,...halves(c,left,right))
  return {project:{...p,clips},id:clips[i+1].id,time:offset(p,i)+left}
}
export function edit(p:Project,op:Op,id:string,t:number){
 const clips=p.clips.slice();const index=op==='split'?locate(p,t)?.index??-1:clips.findIndex(c=>c.id===id)
 const c=clips[index];if(!c)return
 const start=offset(p,index),len=duration(c),at=t-start,point=c.start+at*c.speed
 let next=index,focus=t
 if(op==='split'||op==='in'||op==='out'){
  if(at<1/p.fps-1e-6||len-at<1/p.fps-1e-6)return
  if(op==='split'){clips.splice(index,1,...halves(c,at,at));next++}
  if(op==='in'){clips[index]=retime(c,{...c,start:point});focus=start}
  if(op==='out'){clips[index]=retime(c,{...c,end:point});focus=t-1/p.fps}
 }else{
  if(op==='delete'){clips.splice(index,1);next=Math.min(index,clips.length-1)}
  if(op==='duplicate'){next++;clips.splice(next,0,{...c,id:uid()})}
  if(op==='earlier'||op==='later'){next+=op==='earlier'?-1:1;if(next<0||next>=clips.length)return;clips.splice(index,1);clips.splice(next,0,c)}
  focus=offset({...p,clips},Math.max(0,next))
 }
 return {project:{...p,clips},id:clips[next]?.id??'',time:Math.max(0,focus)}
}
export function trimmed(p:Project,c:Clip,side:'start'|'end',delta:number){
 const a=p.assets.find(a=>a.id===c.assetId);if(!a)return c
 const limit=a.kind==='image'?Math.max(3600,c.end):a.duration
 const frame=c.speed/p.fps
 return retime(c,side==='start'?{...c,start:clamp(c.start+delta*c.speed,0,c.end-frame)}:{...c,end:clamp(c.end+delta*c.speed,c.start+frame,limit)})
}
