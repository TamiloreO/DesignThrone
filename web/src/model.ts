export type Asset = {id:string; name:string; kind:'video'|'image'|'audio'; url:string; thumb:string; duration:number; width:number; height:number; file?:Blob}
export const transitions = ['Cut','Dissolve','Wipe left','Wipe right','Slide left','Dip black','Flash white']
export const stickerNames = ['Rocket','Fire','Heart','Star','Sparkles','Bolt','Party','Crown','Laugh','Cool','Eyes','Clap','Check','Hundred','Camera','Clapper','Headphones','Music','Globe','Moon']
export const stickerUrl=(kind:string)=>`./stickers/${stickerNames.includes(kind)?kind:'Rocket'}.png`
export type Sticker = {id:string;kind:string;x:number;y:number;size:number;opacity:number;start:number;end:number}
export type Clip = {transition?:string;transitionSeconds?:number;stickers?:Sticker[];id:string; assetId:string; start:number; end:number; speed:number; rotation:number; mirror:boolean; fill:boolean; zoom:number; brightness:number; contrast:number; saturation:number; filter:string; fadeIn:number; fadeOut:number; title:string; titlePosition:'Top'|'Center'|'Bottom'; volume:number; audioIn:number; audioOut:number}
export type Cue = {id:string; start:number; end:number; text:string}
export type Project = {id:string; name:string; assets:Asset[]; clips:Clip[]; musicId:string; musicVolume:number; musicIn:number; musicOut:number; captions:Cue[]; aspect:string; resolution:number; fps:number}
export const uid=()=>crypto.randomUUID()
export const clamp=(x:number,min:number,max:number)=>Math.min(max,Math.max(min,x))
export const duration=(c:Clip)=>(c.end-c.start)/c.speed
export const total=(p:Project)=>p.clips.reduce((a,c)=>a+duration(c),0)
export const offset=(p:Project,i:number)=>p.clips.slice(0,i).reduce((a,c)=>a+duration(c),0)
export function locate(p:Project,t:number){let at=0;for(let i=0;i<p.clips.length;i++){const clip=p.clips[i],len=duration(clip);if(t<at+len-1e-7||i===p.clips.length-1)return {clip,local:clamp(t-at,0,len),index:i,at};at+=len}}
export function dimensions(p:Project){const [w,h]=p.aspect.split(':').map(Number),scale=p.resolution/Math.min(w,h);return [Math.round(w*scale/2)*2,Math.round(h*scale/2)*2] as const}
export function makeClip(asset:Asset):Clip{return {id:uid(),assetId:asset.id,start:0,end:asset.kind==='image'?5:asset.duration,speed:1,rotation:0,mirror:false,fill:true,zoom:1,brightness:1,contrast:1,saturation:1,filter:'Original',fadeIn:0,fadeOut:0,title:'',titlePosition:'Bottom',volume:1,audioIn:0,audioOut:0}}
export function blank():Project{return {id:uid(),name:'Untitled project',assets:[],clips:[],musicId:'',musicVolume:0.35,musicIn:0,musicOut:0,captions:[],aspect:'16:9',resolution:720,fps:30}}
export const time=(s:number)=>{s=Math.max(0,s);return [Math.floor(s/60),Math.floor(s%60)].map(v=>String(v).padStart(2,'0')).join(':')}
export const clock=(s:number,fps:number)=>time(s)+':'+String(Math.floor((s%1)*fps+1e-6)).padStart(2,'0')
