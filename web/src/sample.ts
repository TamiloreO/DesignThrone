import {blank,makeClip,type Asset,type Project} from './model'
export function sample():Project {
 const files:Asset[]=[
  {id:'flight',name:'Liftoff.mp4',url:'./media/liftoff.mp4',thumb:'./media/liftoff.jpg',kind:'video',duration:6,width:1280,height:720},
  {id:'control',name:'Houston.webp',url:'./media/mission-control.webp',thumb:'./media/mission-control.webp',kind:'image',duration:5,width:1400,height:933},
  {id:'earth',name:'Earthrise.webp',url:'./media/nasa-graphics.webp',thumb:'./media/nasa-graphics.webp',kind:'image',duration:5,width:1041,height:1000},
  {id:'voice',name:'Countdown.mp3',url:'./media/countdown.mp3',thumb:'',kind:'audio',duration:24.759,width:0,height:0}
 ]
 const clips=files.slice(0,3).map(makeClip);clips[2].fadeOut=.6
 clips[1].transition='Dissolve';clips[1].transitionSeconds=.7
 clips[2].transition='Wipe left';clips[2].transitionSeconds=.65
 return {...blank(),name:'Apollo / First light',fps:24,assets:files,clips,musicId:'voice',musicVolume:.8,musicOut:.8}
}
