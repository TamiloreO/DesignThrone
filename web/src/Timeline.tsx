import {useEffect,useRef,useState,type PointerEvent} from 'react'
import {Film,AudioLines,ChevronLeft,ChevronRight,Copy,Minus,Plus,Redo2,Scissors,Trash2,Undo2,Scan,BetweenVerticalStart,BetweenVerticalEnd,Captions,Blend,Sticker,SquareSplitHorizontal} from 'lucide-react'
import {clamp,duration,offset,total,time,type Clip,type Project} from './model'
import {trimmed,type Op} from './edits'
import {peaks} from './media'
type Props={p:Project;id:string;t:number;running:boolean;seek:(t:number)=>void;select:(i:number,t?:number)=>void;op:(action:Op)=>void;history:(redo:boolean)=>void;undo:boolean;redo:boolean;change:(p:Project,id?:string,t?:number)=>void;panel:(s:string)=>void;add:()=>void}
export function Timeline({p,id,t,running,seek,select,op,history,undo,redo,change,panel,add}:Props){
 const [zoom,setZoom]=useState(1),[data,setData]=useState<number[]>([]),[drag,setDrag]=useState<Clip>(),[width,setWidth]=useState(900)
 const roll=useRef<HTMLDivElement>(null),track=useRef<HTMLDivElement>(null),index=p.clips.findIndex(c=>c.id===id), len=total(p), span=len||10
 const music=p.assets.find(a=>a.id===p.musicId),at=t/span*100
 useEffect(()=>{let active=true;setData([]);if(music)peaks(music).then(v=>{if(active)setData(v)}).catch(()=>{});return()=>{active=false}},[music])
 useEffect(()=>{const o=new ResizeObserver(()=>setWidth(roll.current!.clientWidth));o.observe(roll.current!);return()=>o.disconnect()},[])
 useEffect(()=>{const el=roll.current!;const x=at/100*width*zoom;if(x<el.scrollLeft||x>el.scrollLeft+width-1)el.scrollLeft=Math.max(0,x-width*.28)},[t,zoom,running,width,at])
 const tick=[.1,.25,.5,1,2,5,10,15,30,60,120,300,600,1800,3600,7200].find(n=>n*width*zoom/span>=68)||Math.max(1,span/10)
 function seconds(x:number){const rect=track.current!.getBoundingClientRect();return clamp((x-rect.left)/rect.width*span,0,len)}
 function scrub(e:PointerEvent<HTMLDivElement>){e.preventDefault();e.currentTarget.setPointerCapture(e.pointerId);seek(seconds(e.clientX))}
 function handle(e:PointerEvent,c:Clip,side:'start'|'end'){
  e.stopPropagation();e.preventDefault();const x=e.clientX,i=p.clips.indexOf(c),scale=span/track.current!.getBoundingClientRect().width
  select(i);let value=c
  const move=(ev:globalThis.PointerEvent)=>{const delta=Math.round((ev.clientX-x)*scale*p.fps)/p.fps;value=trimmed(p,c,side,delta);setDrag(value)}
  const cancel=()=>{setDrag(undefined);window.removeEventListener('pointermove',move);window.removeEventListener('pointerup',done);window.removeEventListener('pointercancel',cancel)}
  const done=()=>{cancel();if(value.start!==c.start||value.end!==c.end)change({...p,clips:p.clips.map(a=>a.id===c.id?value:a)},c.id,offset(p,i)+(side==='start'?0:Math.max(0,duration(value)-1/p.fps)))}
  window.addEventListener('pointermove',move);window.addEventListener('pointerup',done);window.addEventListener('pointercancel',cancel)
 }
 function drop(from:string,to:number){const arr=p.clips.slice(),i=arr.findIndex(c=>c.id===from);if(i<0||to===i)return;arr.splice(to,0,arr.splice(i,1)[0]);const next={...p,clips:arr};change(next,from,offset(next,to))}
 const any=index>=0,inside=any&&t-offset(p,index)>=1/p.fps-1e-5&&offset(p,index+1)-t>=1/p.fps-1e-5
 return <section className="timeline"><div className="tools">
  <div className="toolgroup"><button title="Undo (Ctrl+Z)" disabled={!undo} onClick={()=>history(false)}><Undo2/></button><button title="Redo (Ctrl+Y)" disabled={!redo} onClick={()=>history(true)}><Redo2/></button></div>
  <div className="toolgroup"><button title="Split at playhead (S)" disabled={!len} onClick={()=>op('split')}><Scissors/><span>Split</span></button><button title="Trim in (I)" disabled={!inside} onClick={()=>op('in')}><BetweenVerticalStart/><span>Trim in</span></button><button title="Trim out (O)" disabled={!inside} onClick={()=>op('out')}><BetweenVerticalEnd/><span>Trim out</span></button></div>
  <div className="toolgroup extra-tools"><button disabled={!any} title="Cut range (X)" onClick={()=>panel('Cut range')}><SquareSplitHorizontal/><span>Cut range</span></button><button disabled={!any} title="Transitions" onClick={()=>panel('Transitions')}><Blend/><span>Transitions</span></button><button disabled={!any} title="Stickers" onClick={()=>panel('Stickers')}><Sticker/><span>Stickers</span></button></div>
  <div className="toolgroup"><button title="Move earlier" disabled={index<=0} onClick={()=>op('earlier')}><ChevronLeft/></button><button title="Move later" disabled={!any||index===p.clips.length-1} onClick={()=>op('later')}><ChevronRight/></button><button title="Duplicate (Ctrl+D)" disabled={!any} onClick={()=>op('duplicate')}><Copy/></button><button title="Delete clip" disabled={!any} onClick={()=>op('delete')}><Trash2/></button></div>
  <div className="zoom"><button title="Zoom out" onClick={()=>setZoom(Math.max(1,zoom/1.5))}><Minus/></button><input aria-label="Timeline zoom" type="range" min="1" max="12" step="0.1" value={zoom} onChange={e=>setZoom(+e.target.value)}/><button title="Zoom in" onClick={()=>setZoom(Math.min(12,zoom*1.5))}><Plus/></button><button title="Fit timeline" onClick={()=>setZoom(1)}><Scan/></button></div>
 </div>
 <div className={'sequence '+(p.captions.length?'has-cues':'')}>
  <div className="legend"><div className="mini">Timeline</div><div><Film/> Video</div><button onClick={()=>panel('Audio')}><AudioLines/> Audio</button>{p.captions.length>0&&<button onClick={()=>panel('Text')}><Captions/> Text</button>}</div>
  <div className="roll" ref={roll} onWheel={e=>{if(e.shiftKey)roll.current!.scrollLeft+=e.deltaY}}><div className="tracks" ref={track} style={{width:`${zoom*100}%`}}>
   <div className="ruler" onPointerDown={scrub} onPointerMove={e=>{if(e.currentTarget.hasPointerCapture(e.pointerId))seek(seconds(e.clientX))}}>{Array.from({length:Math.ceil(span/tick)},(_,i)=><span key={i} style={{left:`${i*tick/span*100}%`,width:`${tick/span*100}%`}}>{tick<1?(i*tick).toFixed(2):time(i*tick)}</span>)}</div>
   <div className="filmtrack">{!len&&<button className="addempty" onClick={add}>+ Add video or photos</button>}{p.clips.map((orig,i)=>{const c=orig.id===drag?.id?drag:orig,a=p.assets.find(a=>a.id===c.assetId)!;return <div key={c.id} className={'strip '+(c.id===id?'selected':'')} draggable onDragStart={e=>e.dataTransfer.setData('text/cut',c.id)} onDragOver={e=>e.preventDefault()} onDrop={e=>drop(e.dataTransfer.getData('text/cut'),i)} style={{width:`${duration(c)/span*100}%`}}>
   <button className="film" aria-label={'Select '+a.name} style={{backgroundImage:`url("${a.thumb}")`}} onClick={e=>select(i,e.detail?seconds(e.clientX):undefined)}><span>{a.name} <small>{duration(c).toFixed(1)}s</small></span></button>
   {i>0&&<button className={'fx-join '+(c.transition&&c.transition!=='Cut'?'on':'')} title={'Transition into '+a.name} onClick={()=>{select(i,offset(p,i)+Math.min(duration(c),c.transitionSeconds??.5)*.5);panel('Transitions')}}><Blend/><span>{c.transition||'Cut'}</span></button>}
   {!!c.stickers?.length&&<button className="fx-stickers" title={'Stickers on '+a.name} onClick={()=>{select(i,offset(p,i)+(c.stickers![0].start+c.stickers![0].end)/2);panel('Stickers')}}><Sticker/>{c.stickers.length}</button>}
   {c.id===id&&<><i className="edge left" title="Trim start" onPointerDown={e=>handle(e,c,'start')} draggable onDragStart={e=>{e.preventDefault();e.stopPropagation()}}/><i className="edge right" title="Trim end" onPointerDown={e=>handle(e,c,'end')} draggable onDragStart={e=>{e.preventDefault();e.stopPropagation()}}/></>}</div>})}</div>
   <button className={'soundtrack '+(music?'loaded':'')} onClick={()=>panel('Audio')}><span>{music?.name||'+  Add a soundtrack'}</span>{music&&data.length>0&&<svg preserveAspectRatio="none" viewBox="0 0 640 40" aria-hidden="true">{Array.from({length:320},(_,i)=>{const amp=Math.max(.04,data[Math.floor(((i/320*span)%music.duration)/music.duration*data.length)]||0)*19;return <path key={i} d={`M${i*2} ${20-amp}v${amp*2}`}/>})}</svg>}</button>
   {p.captions.length>0&&<div className="cues">{p.captions.map(c=><button key={c.id} style={{left:`${100*c.start/span}%`,width:`${100*(c.end-c.start)/span}%`}} onClick={()=>{seek(c.start);panel('Text')}}>{c.text}</button>)}</div>}
   <div className="needle" style={{left:`min(calc(100% - 2px), ${at}%)`}}/>
  </div></div>
 </div></section>
}
