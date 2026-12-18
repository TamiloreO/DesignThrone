import {useLayoutEffect, useRef, useState, type PointerEvent} from 'react'
import {ArrowRight, ChevronRight, Play, Scissors, Trash2, Move, Check} from 'lucide-react'
import {clamp, duration, offset, stickerNames, stickerUrl, transitions, uid, type Clip, type Project, type Sticker} from './model'
import {cutRange} from './edits'
import {Range} from './Inspector'

export type EffectProps = {
  change:(p:Project, id?:string, pos?:number, tag?:string)=>void
  select:(index:number, pos?:number)=>void
  stickerId:string
  pickSticker:(id:string)=>void
  preview:(from:number,to:number)=>void
}
type Props=EffectProps & {p:Project;c:Clip;t:number;tab:string;seek:(t:number)=>void;notify:(msg:string)=>void}
const round=(v:number)=>+v.toFixed(3)
const instructions:Record<string,string>={
  Cut:'Switch immediately to this clip.', Dissolve:'Blend from the previous frame.',
  'Wipe left':'Reveal this clip from the right edge.', 'Wipe right':'Reveal this clip from the left edge.',
  'Slide left':'Push the previous frame off to the left.', 'Dip black':'Pass through black between shots.',
  'Flash white':'Pass through white between shots.'
}
export function Effects(props:Props){
  const {p,c,t,change,tab,select,preview}=props
  const index=p.clips.indexOf(c), base=offset(p,index), len=duration(c)
  const patch=(d:Partial<Clip>,at=t,tag='')=>change({...p,clips:p.clips.map(x=>x===c?{...x,...d}:x)},c.id,at,tag)
  if(tab==='Cut range')return <CutPanel {...props}/>
  if(tab==='Stickers')return <StickerPanel {...props} patch={patch}/>
  if(index===0)return <div className="fx-empty"><p className="note">A transition starts on the incoming clip. {p.clips.length<2?'Add another clip to create a join.':'Choose the next clip or select a join on the timeline.'}</p>{p.clips.length>1&&<button className="key full" onClick={()=>select(1)}>Edit first join <ArrowRight/></button>}</div>
  const mode=c.transition||'Cut', secs=c.transitionSeconds??.5
  return <div className="fx"><div className="join-title mini">Clip {index} <ArrowRight/> Clip {index+1}</div>
    <div className="transition-grid">{transitions.map((name,i)=><button key={name} title={instructions[name]} aria-pressed={mode===name} onClick={()=>patch({transition:name},base+Math.min(len,secs)*.5)}><i className={'join-swatch fx'+i}/>{name}</button>)}</div>
    {mode!=='Cut'&&<Range label="Duration" value={secs} min={.1} max={2} step={.05} unit="s" set={transitionSeconds=>patch({transitionSeconds},base+Math.min(len,transitionSeconds)*.5,'transition'+c.id)}/>}
    <button className="key full" onClick={()=>preview(Math.max(0,base-.6),base+Math.min(len,(mode==='Cut'?0:secs)+.6))}><Play/>Preview join</button>
    <p className="note">{instructions[mode]} {mode!=='Cut'&&(secs>len?'Limited to the clip length. ':'The outgoing frame holds during the effect. ')}Audio timing stays fixed.</p>
  </div>
}
function StickerPanel({p,c,t,pickSticker,stickerId,seek,patch}:Props & {patch:(v:Partial<Clip>,at?:number,tag?:string)=>void}){
  const list=c.stickers||[], current=list.find(s=>s.id===stickerId)??list.at(-1)
  const base=offset(p,p.clips.indexOf(c)),len=duration(c),frame=Math.min(1/p.fps,len)
  const add=(kind:string)=>{
    const start=t>=base&&t<base+len-frame?t-base:0
    const s:Sticker={kind,id:uid(),x:.5+(list.length%3)*.1,y:.5-(list.length%3)*.1,size:.24,opacity:1,start,end:Math.min(len,start+2)}
    pickSticker(s.id);patch({stickers:[...list,s]},base+start+Math.min(.12,(s.end-s.start)/2))
  }
  const update=(d:Partial<Sticker>)=>{
    if(!current)return
    const s={...current,...d}
    const local=clamp(t-base,s.start,Math.max(s.start,s.end-frame/2))
    patch({stickers:list.map(x=>x===current?s:x)},base+local,'sticker'+s.id+Object.keys(d)[0])
  }
  return <div className="fx">
    <div className="mini tray-title"><span>Add sticker</span><span>{list.length} / 8</span></div>
    <div className="sticker-tray">{stickerNames.map(n=><button key={n} disabled={list.length>=8} title={'Add '+n+' sticker'} aria-label={'Add '+n+' sticker'} onClick={()=>add(n)}><img src={stickerUrl(n)} alt="" draggable={false}/></button>)}</div>
    {!current?<p className="note">Choose a sticker to place it at the playhead. Drag it on the preview to reposition it.</p>:<>
      <div className="layer-select"><select aria-label="Sticker layer" value={current.id} onChange={e=>{const s=list.find(x=>x.id===e.target.value)!;pickSticker(s.id);seek(base+(s.start+s.end)/2)}}>{list.map((s,i)=><option key={s.id} value={s.id}>{i+1} · {s.kind}</option>)}</select><button title="Remove sticker" onClick={()=>patch({stickers:list.filter(s=>s!==current)})}><Trash2/></button></div>
      <div className="drag-hint"><Move/>Drag on the preview to move</div>
      <Range label="Size" value={current.size} min={.05} max={.8} set={size=>update({size})}/>
      <Range label="Opacity" value={current.opacity} min={.05} max={1} set={opacity=>update({opacity})}/>
      <Range label="Sticker start" value={current.start} min={0} max={Math.max(0,current.end-frame)} step={.01} unit="s" set={start=>update({start:Math.max(0,Math.min(start,current.end-frame))})}/>
      <Range label="Sticker end" value={current.end} min={Math.min(len,current.start+frame)} max={len} step={.01} unit="s" set={end=>update({end:Math.min(len,end)})}/>
      <div className="row"><button className="key" onClick={()=>update({start:0,end:len})}>Full clip</button><button className="key" onClick={()=>update({x:.5,y:.5})}>Center</button></div>
      <Range label="Horizontal" value={current.x} min={0} max={1} set={x=>update({x})}/>
      <Range label="Vertical" value={current.y} min={0} max={1} set={y=>update({y})}/>
    </>}
    <p className="note">Graphics: <a href="./credits.txt" target="_blank" rel="noreferrer">Twemoji · CC BY 4.0</a></p>
  </div>
}
function CutPanel({p,c,t,seek,change,notify}:Props){
  const base=offset(p,p.clips.indexOf(c)),len=duration(c),frame=1/p.fps
  const local=clamp(t-base,0,len)
  const first=local>=frame&&local<=len-2*frame?local:len/3
  const [start,setStart]=useState(String(round(first)))
  const [end,setEnd]=useState(String(round(Math.min(first+Math.min(1,len/3),len-frame))))
  const snap=(s:string)=>Math.round(Number(s)*p.fps)/p.fps
  const a=snap(start),b=snap(end),valid=!!start&&!!end&&a>=frame-1e-7&&b-a>=frame-1e-7&&len-b>=frame-1e-7&&Number(end)<=len&&Number(end)-Number(start)>=frame-.001
  function remove(){
    const result=cutRange(p,c.id,Number(start),Number(end))
    if(!result)return notify('Keep at least one frame on either side of the cut.')
    change(result.project,result.id,result.time);notify('Removed '+round(b-a)+'s. Undo restores the entire section.')
  }
  if(len<3*frame-1e-7)return <p className="note">Choose a clip at least three frames long.</p>
  const fields=[['Start',start,setStart],['End',end,setEnd]] as const
  return <div className="fx cut-panel"><h3>Remove a section</h3><div className="range-bar">{valid&&<i style={{left:a/len*100+'%',width:(b-a)/len*100+'%'}}/>}<b style={{left:local/len*100+'%'}}/></div>
    <div className="mini endpoints"><span>0s</span><span>{round(len)}s</span></div>
    {fields.map(([label,value,set])=><div key={label} className="cut-field"><label>{label}<input type="number" aria-label={'Cut '+label.toLowerCase()} min={0} max={len} step={.01} value={value} onChange={e=>set(e.target.value)}/></label><button title={'Use playhead for '+label.toLowerCase()} className="key" onClick={()=>set(String(round(local)))}>Mark</button><button title={'Go to cut '+label.toLowerCase()} onClick={()=>seek(base+clamp(snap(value),0,len))}><ChevronRight/></button></div>)}
    <button className="primary full" disabled={!valid} onClick={remove}><Scissors/>{valid?'Cut out '+round(b-a)+'s':'Cut out range'}</button>
    <p className="note">{valid?'Times are in seconds from the selected clip’s start. The gap closes automatically. Music and captions stay at their project times.':'Keep at least one frame before, inside and after the cut. To remove an edge, use Trim in or Trim out.'}</p>
  </div>
}

// Position hit areas over the actual letterboxed canvas, never in the export.
export function StickerHandles({c,local,aspect,drag,pick,id}:{c:Clip;local:number;aspect:number;drag:(s:Sticker,x:number,y:number)=>void;pick:(id:string)=>void;id:string}){
  const ref=useRef<HTMLDivElement>(null)
  const [box,resize]=useState({width:0,height:0})
  useLayoutEffect(()=>{
    const observer=new ResizeObserver(([{contentRect:r}])=>{const width=Math.min(r.width,aspect*r.height);resize({width,height:width/aspect})})
    observer.observe(ref.current!.parentElement!);return()=>observer.disconnect()
  },[aspect])
  const current=c.stickers?.find(s=>s.id===id)??c.stickers?.at(-1)
  function down(e:PointerEvent<HTMLButtonElement>,s:Sticker){
    e.stopPropagation();e.preventDefault();pick(s.id)
    const el=e.currentTarget,x=e.clientX,y=e.clientY;el.setPointerCapture(e.pointerId)
    el.onpointermove=ev=>drag(s,clamp(s.x+(ev.clientX-x)/box.width,0,1),clamp(s.y+(ev.clientY-y)/box.height,0,1))
    el.onlostpointercapture=()=>{el.onpointermove=null}
  }
  return <div ref={ref} className="sticker-plane" style={box}>{c.stickers?.map(s=>{
    if(local<s.start-1e-7||local>=s.end)return null
    const size=Math.min(box.width,box.height)*s.size
    return <button className="sticker-target" key={s.id} aria-label={'Move '+s.kind} aria-pressed={current===s} style={{width:size,height:size,left:s.x*100+'%',top:s.y*100+'%'}} onClick={e=>{e.stopPropagation();pick(s.id)}} onPointerDown={e=>down(e,s)}>{current===s&&<Check/>}</button>
  })}</div>
}
