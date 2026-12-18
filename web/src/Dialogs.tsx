import {useEffect,useRef,useState,type ReactNode} from 'react'
import {X,Download,FolderOpen,Trash2,FilePlus2,Clapperboard,Save} from 'lucide-react'
import {Choice,download} from './Inspector'
import {deleteProject,listProjects,loadProject} from './media'
import {formats,exportVideo} from './player'
import {blank,dimensions,time,total,type Project} from './model'
import {sample} from './sample'
export function Dialog({title,close,children}:{title:string;close:()=>void;children:ReactNode}){
 const ref=useRef<HTMLDialogElement>(null)
 useEffect(()=>{const d=ref.current!;d.showModal();return()=>d.close()},[])
 return <dialog ref={ref} onCancel={e=>{e.preventDefault();close()}} onClick={e=>{if(e.target===ref.current)close()}}><div className="sheet"><div className="heading"><h2>{title}</h2><button title="Close" onClick={close}><X/></button></div><div className="sheetbody">{children}</div></div></dialog>
}
export function Projects({close,swap,save,current}:{close:()=>void;swap:(p:Project)=>void;save:()=>void;current:string}){
 const [items,set]=useState<Awaited<ReturnType<typeof listProjects>>>([]),[issue,error]=useState('')
 const refresh=()=>listProjects().then(set).catch(e=>error(e.message));useEffect(()=>{void refresh()},[])
 return <Dialog title="Projects" close={close}><div className="row"><button className="key" onClick={()=>swap(blank())}><FilePlus2/>New project</button><button className="key" onClick={()=>swap(sample())}><Clapperboard/>Load sample</button><button className="key" onClick={save}><Save/>Save</button></div><h3>Saved in this browser</h3>{issue&&<p role="alert">{issue}</p>}{!items.length&&!issue&&<p className="note">No saved projects yet. Save a project to reopen its media and edits on this device.</p>}
 {items.map(i=><div className="row fileline" key={i.id}><button onClick={()=>loadProject(i.id).then(swap).catch(e=>error(e.message))}><FolderOpen/><span className="truncate">{i.name}</span><small>{new Date(i.updated).toLocaleDateString()}</small></button><button title="Delete saved project" disabled={i.id===current} onClick={()=>{if(confirm('Delete the saved copy of '+i.name+'?'))deleteProject(i.id).then(refresh).catch(e=>error(e.message))}}><Trash2/></button></div>)}<p className="note">Local storage is specific to this browser and site. Clearing site data removes saved projects. Keep your original files.</p></Dialog>
}
export function Output({p,close,patch,settings}:{p:Project;close:()=>void;patch:(d:Partial<Project>)=>void;settings:boolean}){
 const choices=formats(),[format,choose]=useState(choices[0]),[progress,set]=useState(-1),[issue,error]=useState(''),[result,ready]=useState<Blob>(),controller=useRef<AbortController|null>(null)
 const busy=progress>=0&&!result,[w,h]=dimensions(p)
 function cancel(){controller.current?.abort();controller.current=null;set(-1)}
 async function run(){const ctrl=controller.current=new AbortController();set(0);error('');try{const blob=await exportVideo(p,format,v=>{if(!ctrl.signal.aborted)set(v)},ctrl.signal);if(!ctrl.signal.aborted)ready(blob)}catch(e){if(!ctrl.signal.aborted){error((e as Error).message);set(-1)}}}
 const name=(p.name||'DesignThrone').replace(/[^\w .-]/g,'_')+'.'+format?.toLowerCase()
 return <Dialog title={settings?'Canvas settings':'Export video'} close={()=>{cancel();close()}}><div className="summary">{w} × {h} <span>{p.fps} fps</span> {time(total(p))}</div>
 {result?<><p>Your video is ready. Save it to your device before you close this window.</p><button className="primary full" onClick={()=>download(result,name)}><Download/>Download {format} · {(result.size/1048576).toFixed(1)} MB</button></>:busy?<><h3>Recording · {Math.round(progress*100)}%</h3><progress value={progress} max={1}/><p>Keep this tab active while the sequence plays through.</p><button className="key full" onClick={cancel}>Cancel export</button></>:<>
 <Choice label="Canvas" options={['16:9','9:16','1:1','4:5','4:3','21:9']} value={p.aspect} set={aspect=>patch({aspect})}/><Choice label="Resolution" options={['480p','720p','1080p']} value={p.resolution+'p'} set={s=>patch({resolution:parseInt(s)})}/><Choice label="Frame rate" options={[24,25,30,60]} value={p.fps} set={s=>patch({fps:+s})}/>
 {settings?<button className="primary full" onClick={close}>Done</button>:<>{choices.length?<><Choice label="File type" options={choices} value={format} set={choose}/><p className="note">Recording happens on this device in real time. Available formats and frame rates depend on the browser and hardware.</p><button className="primary full" disabled={!p.clips.length} onClick={run}>Export {format}</button></>:<p>This browser cannot record video. Try a recent version of Chrome or Edge.</p>}</>}
 {issue&&<p role="alert">{issue}</p>}</>}
 </Dialog>
}
export function Help({close}:{close:()=>void}){return <Dialog title="Editing guide" close={close}><p>Open Projects to start fresh. Import files to append them, or use the plus on a library item to reuse it. Drag a clip to reorder it. Drag its highlighted edges to trim.</p><p>Use the inspector to adjust the selected clip. Add subtitles under Text. Use Transitions on the incoming clip. Add a sticker, then drag it in the preview. Cut range removes the marked middle of one clip and closes the gap. Audio files become the looping soundtrack. Changes apply immediately.</p>{[['Play or pause','Space'],['Step a frame','←  /  →'],['Split','S'],['Cut range','X'],['Trim in / out','I  /  O'],['Undo / redo','Ctrl Z  /  Ctrl Y'],['Duplicate clip','Ctrl D'],['Save / export','Ctrl S  /  Ctrl E'],['Workspace theme','Ctrl 1 / 2 / 3']].map(([a,b])=><div className="field" key={a}>{a}<code>{b}</code></div>)}<p className="note">Stickers: Twemoji, CC BY 4.0. Sample images and audio: NASA, Bill Anders and Robert Markowitz. <a target="_blank" rel="noreferrer" href="./credits.txt">Credits and references</a></p></Dialog>}
