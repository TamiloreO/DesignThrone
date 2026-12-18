import test from 'node:test'
import assert from 'node:assert/strict'
import {blank, makeClip, duration, total, stickerNames, stickerUrl, type Asset} from '../src/model'
import {cutRange, edit, retime, trimmed} from '../src/edits'
import {existsSync} from 'node:fs'
const source:Asset={id:'1',name:'Camera',width:800,height:600,kind:'video',url:'',thumb:'',duration:12}
const layer={id:'a',kind:'Rocket',start:.5,end:4,x:.5,y:.5,size:.2,opacity:1}
const c={...makeClip(source),speed:2,transition:'Dissolve',stickers:[layer,{...layer,id:'b',start:2.2,end:2.6}]}
const p={...blank(),assets:[source],clips:[makeClip(source),c],fps:24}
test('one cut removes a source interval at speed and does not disturb neighbors',()=>{
  const r=cutRange(p,c.id,2,3)!
  assert.equal(r.time,14);assert.equal(total(r.project),17);assert.equal(total(p),18)
  const [a,b,d]=r.project.clips
  assert.equal(a,p.clips[0]);assert.equal(b.end,4);assert.equal(d.start,6);assert.equal(r.id,d.id)
  assert.equal(b.transition,'Dissolve');assert.equal(d.transition,'Cut');assert.equal(b.stickers!.length,1)
  assert.deepEqual(d.stickers,[{...layer,start:0,end:1}]);assert.equal(b.stickers![0].end,2)
})
test('range requires a frame on both sides and cannot cross boundaries',()=>{
  for(const [from,to] of [[0,1],[.1,.105],[.1,6],[1,10],[4,3],[1,NaN],[-1,3]])assert.equal(cutRange(p,c.id,from,to),undefined)
  const one=cutRange(p,c.id,1/24,2/24)!;assert.ok(Math.abs(total(p)-total(one.project)-1/24)<1e-6)
})
test('split does not copy the incoming transition to the right',()=>{
  const split=edit(p,'split',c.id,14)!.project.clips
  assert.equal(split[1].transition,'Dissolve');assert.equal(split[2].transition,'Cut')
  assert.equal(split[2].stickers![0].start,0);assert.equal(split[2].stickers![0].end,2)
})
test('source-aligned sticker timing follows a change in speed and trim',()=>{
  const slower=retime(c,{...c,speed:1});assert.equal(slower.stickers![0].start,1);assert.equal(slower.stickers![0].end,8)
  const cut=trimmed(p,c,'start',1);assert.equal(cut.stickers![0].end,3);assert.equal(cut.stickers![0].start,0)
  assert.equal(trimmed(p,c,'end',-5).stickers!.length,1);assert.equal(duration(c),6)
})
test('legacy projects and local art: old clips remain editable and all PNGs are present',()=>{
  assert.equal(cutRange(p,p.clips[0].id,1,2)!.project.clips[0].stickers,undefined)
  assert.equal(stickerNames.length,20);for(const name of stickerNames)assert.ok(existsSync('public/'+stickerUrl(name)))
  assert.equal(stickerUrl('unknown'),stickerUrl('Rocket'))
})
