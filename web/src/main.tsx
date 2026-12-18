import {useEffect,useRef,useState} from 'react'
import {createRoot} from 'react-dom/client'
import {FolderOpen,Save,ChevronDown,ArrowUpRight,Plus,PanelsTopLeft,Clapperboard,Play,Pause,StepBack,StepForward,Volume2,VolumeX,Maximize,Image as ImageIcon,Music2,Video,Keyboard,LockKeyhole,Upload,Check,Folder,Monitor,SlidersHorizontal,FilePlus2,PanelTop,AudioLines,RotateCcw} from 'lucide-react'
import {blank,clamp,clock,dimensions,duration,locate,makeClip,offset,time,total,type Asset,type Project} from './model'
import {edit,type Op} from './edits'
import {sample} from './sample'
import {importFile,saveProject} from './media'
import {Player} from './player'
import {Timeline} from './Timeline'
import Inspector from './Inspector'
import {Help,Output,Projects} from './Dialogs'
import './style.css'
import './effects.css'
import {StickerHandles} from './Effects'

const themes=['Mission Control','Rams / Braun','Dark Deco']
function preference(){try{return clamp(Number(localStorage.getItem('dt-theme'))||0,0,2)}catch{return 0}}
function App(){
 const [p,setP]=useState(sample),[saved,setSaved]=useState<Project|null>(p),[id,setId]=useState(p.clips[0]?.id||''),[t,setTime]=useState(1.5),[running,setRunning]=useState(false),[mute,setMute]=useState(false)
 const [theme,choose]=useState(preference),[menu,setMenu]=useState(false),[tab,setTab]=useState('Clip'),[modal,setModal]=useState(''),[note,setNote]=useState(''),[mobile,setMobile]=useState('Timeline'),[loading,loadingNow]=useState(false),[drag,over]=useState(false),[full,setFull]=useState(false)
 const [stickerId,pickSticker]=useState('')
 const [filter,setFilter]=useState('All'),[saving,setSaving]=useState(false)
 const back=useRef<Project[]>([]),forward=useRef<Project[]>([]),group=useRef({tag:'',at:0}),timer=useRef(0),epoch=useRef(0),canvas=useRef<HTMLCanvasElement>(null),player=useRef<Player|null>(null),picker=useRef<HTMLInputElement>(null),music=useRef<HTMLInputElement>(null),themeBox=useRef<HTMLDivElement>(null),objects=useRef(new Set<string>())
 const len=total(p),index=p.clips.findIndex(x=>x.id===id),c=p.clips[index],dirty=saved!==p,asset=p.assets.find(x=>x.id===c?.assetId),[w,h]=dimensions(p)
 function notify(s:string){clearTimeout(timer.current);setNote(s);timer.current=window.setTimeout(()=>setNote(''),4200)}
 function report(e:unknown){notify(e instanceof Error?e.message:String(e))}
 function stop(){epoch.current++;player.current?.stop();setRunning(false)}
 function seek(s:number){stop();setTime(clamp(s,0,len))}
 function select(i:number,s?:number){const clip=p.clips[i];if(!clip)return;setId(clip.id);const at=offset(p,i);seek(s===undefined?at:clamp(s,at,at+Math.max(0,duration(clip)-.001)))}
 function change(next:Project,sel=id,pos=t,tag=''){
  stop();const now=Date.now();if(!tag||tag!==group.current.tag||now-group.current.at>650)back.current=[...back.current.slice(-79),p]
  group.current={tag,at:now};forward.current=[];setP(next);setId(next.clips.some(x=>x.id===sel)?sel:next.clips[0]?.id||'');setTime(clamp(pos,0,total(next)))
 }
 function patch(d:Partial<Project>,tag=''){
  const next={...p,...d};let pos=t
  if(d.clips&&c&&d.clips[index]&&locate(p,t)?.clip.id===id){const at=offset(p,index);pos=at+Math.min((t-at)*c.speed/d.clips[index].speed,Math.max(0,duration(d.clips[index])-1/p.fps))}
  change(next,id,pos,tag)
 }
 function history(redo:boolean){const to=redo?forward:back,dest=redo?back:forward,n=to.current.pop();if(!n)return;stop();group.current.tag='';dest.current.push(p);setP(n);setId(n.clips.some(x=>x.id===id)?id:locate(n,t)?.clip.id||'');setTime(Math.min(t,total(n)))}
 function op(o:Op){const res=edit(p,o,id,t);if(res)change(res.project,res.id,res.time);else if(o==='split'||o==='in'||o==='out')notify('Move the playhead inside the clip first.')}
 function open(s:string){stop();setModal(s);setMenu(false)}
 function panel(s:string){setTab(s);setMobile('Inspector')}
 function swap(next:Project){if(dirty&&!confirm('Discard unsaved changes to '+p.name+'?'))return;stop();player.current?.destroy();if(canvas.current)player.current=new Player(canvas.current);objects.current.forEach(u=>URL.revokeObjectURL(u));objects.current.clear();for(const a of next.assets)if(a.url.startsWith('blob:'))objects.current.add(a.url);back.current=[];forward.current=[];setP(next);setSaved(next);setId(next.clips[0]?.id||'');setTime(0);setModal('');setFilter('All');setTab('Clip');setMobile('Timeline');group.current.tag=''}
 async function save(){if(saving)return;setSaving(true);setModal('');try{await saveProject(p);setSaved(p);notify('Project saved in this browser.')}catch(e){report(e)}finally{setSaving(false)}}
 function add(items:Asset[],fresh=false){const visuals=items.filter(a=>a.kind!=='audio').map(makeClip),sound=items.filter(a=>a.kind==='audio').at(-1);let next={...p,assets:fresh?[...p.assets,...items]:p.assets,clips:[...p.clips,...visuals],musicId:sound?.id||p.musicId};change(next,visuals[0]?.id||id,visuals.length?len:t);setFilter('All');if(visuals.length){setMobile('Timeline');setTab('Clip')}else if(sound)panel('Audio')}
 async function receive(files:File[]){if(!files.length||loading||modal)return;stop();loadingNow(true);const items:Asset[]=[],failures:string[]=[];try{for(const file of files){try{const a=await importFile(file);items.push(a);objects.current.add(a.url)}catch(e){failures.push(file.name+': '+(e as Error).message)}}if(items.length)add(items,true);if(failures.length)notify(failures[0]);else notify(`${items.length} file${items.length===1?'':'s'} added`)}finally{loadingNow(false);over(false)}}
 async function preview(from:number,to:number){
  stop(); if(!player.current)return
  const run=++epoch.current;setRunning(true);setTime(from)
  try{await player.current.play(p,from,mute,pos=>{
    if(run!==epoch.current)return
    setTime(Math.min(pos,to));if(pos>=to)stop()
  })}catch(e){if(run===epoch.current)report(e)}finally{if(run===epoch.current)setRunning(false)}
 }
 async function play(silent=mute){if(running){stop();return}if(!len||!player.current)return;const run=++epoch.current;setRunning(true);try{await player.current.play(p,t>=len-.001?0:t,silent,setTime)}catch(e){if(run===epoch.current)report(e)}finally{if(run===epoch.current)setRunning(false)}}
 function sound(){setMute(!mute);if(running){stop();const run=++epoch.current;setRunning(true);player.current!.play(p,t,!mute,setTime).catch(report).finally(()=>{if(run===epoch.current)setRunning(false)})}}
 function setTheme(i:number){choose(i);setMenu(false);try{localStorage.setItem('dt-theme',String(i))}catch{}}
 useEffect(()=>{player.current=new Player(canvas.current!);return()=>player.current?.destroy()},[])
 useEffect(()=>{if(!running&&player.current)player.current.seek(p,t).catch(report)},[p,t,running])
 useEffect(()=>{const outside=(e:Event)=>{if(!themeBox.current?.contains(e.target as Node))setMenu(false)};document.addEventListener('pointerdown',outside);return()=>document.removeEventListener('pointerdown',outside)},[])
 useEffect(()=>{const leave=(e:BeforeUnloadEvent)=>{if(dirty){e.preventDefault();e.returnValue=true}};window.addEventListener('beforeunload',leave);return()=>window.removeEventListener('beforeunload',leave)},[dirty])
 useEffect(()=>{
  const key=(e:KeyboardEvent)=>{if(modal||loading)return;if(e.key==='Escape'){setMenu(false);setFull(false);return}const el=e.target as HTMLElement;if(el.matches('input,select,textarea')||el.isContentEditable)return
   const k=e.key.toLowerCase(),modifier=e.ctrlKey||e.metaKey
   const keys:Record<string,()=>void>=modifier?{'s':save,'e':()=>len&&open('export'),'d':()=>op('duplicate'),'z':()=>history(e.shiftKey),'y':()=>history(true),'i':()=>picker.current?.click(),'o':()=>open('projects'),'1':()=>setTheme(0),'2':()=>setTheme(1),'3':()=>setTheme(2)}:{' ':()=>play(),'s':()=>op('split'),'x':()=>{if(c){stop();panel('Cut range')}},'i':()=>op('in'),'o':()=>op('out'),'delete':()=>op('delete'),'backspace':()=>op('delete'),'arrowleft':()=>e.altKey?op('earlier'):seek(t-1/p.fps),'arrowright':()=>e.altKey?op('later'):seek(t+1/p.fps),'home':()=>seek(0),'end':()=>seek(len),'?':()=>open('help')}
   if(keys[k]){e.preventDefault();keys[k]()}}
  window.addEventListener('keydown',key);return()=>window.removeEventListener('keydown',key)
 })
 const shown=p.assets.filter(a=>filter==='All'||a.kind===filter.toLowerCase())
 const input=(audio:boolean)=><input hidden ref={audio?music:picker} multiple={!audio} type="file" aria-label={audio?'Import music':'Import files'} accept={audio?'audio/*':'image/*,audio/*,video/*'} onChange={e=>{void receive([...e.target.files||[]]);e.target.value=''}}/>
 return <main data-theme={theme} data-mobile={mobile} onDragOver={e=>{e.preventDefault();if(e.dataTransfer.types.includes('Files')&&!modal)over(true)}} onDragLeave={e=>{if(!e.currentTarget.contains(e.relatedTarget as Node))over(false)}} onDrop={e=>{e.preventDefault();over(false);void receive([...e.dataTransfer.files])}}>
 {input(false)}{input(true)}
 <header><div className="brand"><b className="mark"><i/><i/><i/></b>DesignThrone</div><div className="project"><button title="Projects" onClick={()=>open('projects')}><FolderOpen/><span>Projects</span><ChevronDown size={13}/></button><span className="vline"/><input aria-label="Project name" maxLength={64} value={p.name} onChange={e=>patch({name:e.target.value},'name')} onBlur={()=>{if(!p.name.trim())patch({name:'Untitled project'})}} onKeyDown={e=>{if(e.key==='Enter')e.currentTarget.blur()}}/>{dirty&&<i className="dirty" title="Unsaved changes"/>}<button title="Save project (Ctrl+S)" disabled={saving} onClick={save}><Save/></button></div>
 <div className="actions"><button className="help" title="Editing guide and shortcuts" onClick={()=>open('help')}><Keyboard/></button><div ref={themeBox} className="theme"><button className="themebutton key" aria-expanded={menu} title="Workspace theme" onClick={()=>setMenu(!menu)}><span className="swatches"><i/><i/><i/></span><span>{themes[theme]}</span><ChevronDown/></button>{menu&&<div className="popup"><h3>Workspace theme</h3>{themes.map((s,i)=><button key={s} onClick={()=>setTheme(i)}><span className="swatches" data-theme={i}><i/><i/><i/></span>{s}{theme===i&&<Check/>}</button>)}</div>}</div><button className="primary export" disabled={!len} onClick={()=>open('export')}>Export <ArrowUpRight/></button></div></header>
 <div className="bench">
 <aside className="library pane"><div className="heading"><h2><Folder/>Media</h2><code>{String(p.assets.length).padStart(2,'0')}</code></div><div className="librarybody"><button className="key full import" onClick={()=>picker.current?.click()}><Upload/>Import media</button>
 <div className="libraryfilter"><select aria-label="Filter media" value={filter} onChange={e=>setFilter(e.target.value)}>{['All','Video','Image','Audio'].map(v=><option key={v} value={v}>{v==='All'?'All media':v}</option>)}</select><span className="mini">Duration</span></div>
 <div className="assets">{shown.map(a=><div key={a.id} className={'asset '+(a.id===asset?.id?'active':'')}><button className="mediaitem" title={a.name} onClick={()=>{const ix=p.clips.findIndex(x=>x.assetId===a.id);if(a.kind==='audio'){if(a.id!==p.musicId)add([a]);panel('Audio')}else if(ix>=0){select(ix);setMobile('Timeline')}else add([a])}}><div className="thumb">{a.kind==='audio'?<AudioLines/>:<img alt="" src={a.thumb}/>}</div><div><strong>{a.name}</strong><small>{a.kind==='audio'?<Music2/>:a.kind==='image'?<ImageIcon/>:<Video/>}{time(a.duration)}</small></div></button><button className="reuse" title={'Add '+a.name+' to timeline'} onClick={()=>add([a])}><Plus/></button></div>)}{!shown.length&&<p className="note">{p.assets.length?'No matching media.':'Drop local video, images or audio here.'}</p>}</div>
 <button className="fresh" onClick={()=>swap(blank())}><FilePlus2/>New project</button></div></aside>
 <section className={'viewer pane '+(full?'fullview':'')}><div className="heading"><h2><Monitor/>Preview</h2><button className="canvaschoice" title="Canvas settings" onClick={()=>open('settings')}>{p.aspect}<span>/</span>{p.resolution}p<span>/</span>{p.fps} fps <ChevronDown/></button></div>
 <div className="viewarea" onClick={()=>len?play():picker.current?.click()}><canvas ref={canvas} aria-label="Composition preview" style={{aspectRatio:`${w}/${h}`,display:len?'block':'none'}}/>{c&&!running&&tab==='Stickers'&&!!c.stickers?.length&&<StickerHandles c={c} aspect={w/h} local={t-offset(p,index)} id={stickerId} pick={pickSticker} drag={(s,x,y)=>change({...p,clips:p.clips.map(v=>v===c?{...c,stickers:c.stickers!.map(layer=>layer===s?{...s,x,y}:layer)}:v)},c.id,t,'drag'+s.id)}/>}{!len&&<div className="empty"><Clapperboard/><h2>Start a new cut</h2><button className="primary">Import media</button></div>}</div>
 <div className="transport"><input className="scrub" aria-label="Playhead" type="range" min={0} max={len||1} step="0.001" value={t} onChange={e=>seek(+e.target.value)} style={{background:`linear-gradient(to right,var(--accent) ${len?t/len*100:0}%,var(--line) 0)`}}/><div className="times"><code>{clock(t,p.fps)}</code><small> / {clock(len,p.fps)}</small></div><div className="transportkeys"><button title="Previous frame" onClick={()=>seek(t-1/p.fps)}><StepBack/></button><button className="play primary" disabled={!len} title={running?'Pause':'Play'} onClick={()=>play()}>{running?<Pause/>:<Play/>}</button><button title="Next frame" onClick={()=>seek(t+1/p.fps)}><StepForward/></button></div><div className="right"><button title={mute?'Unmute':'Mute preview'} onClick={sound}>{mute?<VolumeX/>:<Volume2/>}</button><button title={full?'Exit expanded preview':'Expand preview'} onClick={()=>setFull(!full)}><Maximize/></button></div></div>
 </section>
 <Inspector key={p.id} {...{p,c,t,patch,tab,setTab,notify,seek,change,select,preview,stickerId,pickSticker}} music={()=>music.current?.click()}/></div>
 <Timeline {...{p,id,t,running,seek,select,op,history,change,panel}} undo={!!back.current.length} redo={!!forward.current.length} add={()=>picker.current?.click()}/>
 <footer><span><LockKeyhole/>Local editing</span><span>{p.clips.length} clips <i/> {w} × {h} <i/> {p.fps} fps</span><button onClick={()=>open('help')}>Shortcuts <kbd>?</kbd></button></footer>
 <nav>{[['Media',PanelsTopLeft],['Timeline',PanelTop],['Inspector',SlidersHorizontal]] .map(([name,Icon])=><button key={String(name)} aria-pressed={mobile===name} onClick={()=>setMobile(String(name))}><Icon/>{String(name)}</button>)}<button title="Undo" disabled={!back.current.length} onClick={()=>history(false)}><RotateCcw/></button><button title="Import media" onClick={()=>picker.current?.click()}><Plus/></button></nav>
 {modal==='projects'&&<Projects close={()=>setModal('')} swap={swap} save={save} current={p.id}/>}{(modal==='export'||modal==='settings')&&<Output p={p} close={()=>setModal('')} patch={patch} settings={modal==='settings'}/>}{modal==='help'&&<Help close={()=>setModal('')}/>}
 {note&&<div role="status" className="toast" onClick={()=>setNote('')}>{note}</div>}{(drag||loading)&&<div className="drop"><Upload/>{loading?'Reading local media…':'Drop files to import'}</div>}
 </main>
}
createRoot(document.getElementById('root')!).render(<App/>)
