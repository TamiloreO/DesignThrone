import {clamp,duration,locate,offset,uid,type Project,type Clip} from './model'
export type Op='split'|'earlier'|'later'|'duplicate'|'delete'|'in'|'out'
export function edit(p:Project,op:Op,id:string,t:number){
 const clips=p.clips.slice();const index=op==='split'?locate(p,t)?.index??-1:clips.findIndex(c=>c.id===id)
 const c=clips[index];if(!c)return
 const start=offset(p,index),len=duration(c),at=t-start,point=c.start+at*c.speed
 let next=index,focus=t
 if(op==='split'||op==='in'||op==='out'){
  if(at<1/p.fps-1e-6||len-at<1/p.fps-1e-6)return
  if(op==='split'){clips.splice(index,1,{...c,end:point,fadeOut:0,audioOut:0},{...c,id:uid(),start:point,fadeIn:0,audioIn:0});next++}
  if(op==='in'){clips[index]={...c,start:point};focus=start}
  if(op==='out'){clips[index]={...c,end:point};focus=t-1/p.fps}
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
 return side==='start'?{...c,start:clamp(c.start+delta*c.speed,0,c.end-frame)}:{...c,end:clamp(c.end+delta*c.speed,c.start+frame,limit)}
}
