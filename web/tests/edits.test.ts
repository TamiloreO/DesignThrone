import test from 'node:test'
import assert from 'node:assert/strict'
import {blank,makeClip,locate,total,dimensions,offset, type Asset} from '../src/model'
import {edit,trimmed} from '../src/edits'
const a:Asset={id:'a',kind:'video',name:'One',url:'',thumb:'',duration:8,width:1920,height:1080}
const p={...blank(),clips:[{...makeClip(a),speed:2},makeClip(a)],assets:[a]}
const c=p.clips[0]
test('split retains exact source bounds through speed; original stays untouched',()=>{
 const result=edit(p,'split',c.id,1.5)!;assert.equal(total(result.project),12);assert.equal(p.clips.length,2);assert.equal(result.project.clips[0].end,3);assert.equal(result.project.clips[1].start,3);assert.equal(locate(result.project,1.5)?.clip.id,result.id);assert.equal(edit(p,'split',c.id,4),undefined)
})
test('trim, order, duplicate and delete use timeline positions',()=>{
 assert.equal(trimmed(p,c,'end',99).end,8);assert.equal(trimmed(p,c,'start',-9).start,0);assert.equal(total(edit(p,'in',c.id,1)!.project),11);assert.equal(total(edit(p,'out',c.id,1)!.project),9)
 const moved=edit(p,'later',c.id,0)!;assert.equal(moved.time,8);assert.equal(offset(moved.project,1),8);const dup=edit(p,'duplicate',c.id,0)!;assert.notEqual(dup.id,c.id);assert.equal(total(dup.project),16);assert.deepEqual(edit(dup.project,'delete',dup.id,4)!.project,p)
})
test('presets deliver even dimensions',()=>{assert.deepEqual(dimensions(p),[1280,720]);assert.deepEqual(dimensions({...p,aspect:'9:16',resolution:1080}),[1080,1920])})
