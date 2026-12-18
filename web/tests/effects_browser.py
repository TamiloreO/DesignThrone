"""Run after pnpm build with Chromium, Python Playwright and FFmpeg on PATH."""
from http.server import SimpleHTTPRequestHandler,ThreadingHTTPServer
from threading import Thread
from pathlib import Path
import tempfile, subprocess, os, shutil, json
from playwright.sync_api import sync_playwright
root=Path(__file__).resolve().parents[1]
work=Path(tempfile.mkdtemp()); (work/'DesignThrone').symlink_to(root/'dist',target_is_directory=True)
class Host(SimpleHTTPRequestHandler):
 def __init__(self,*a,**kw): super().__init__(*a,directory=str(work),**kw)
 def log_message(self,*a):pass
server=ThreadingHTTPServer(('127.0.0.1',0),Host); Thread(target=server.serve_forever,daemon=True).start()
url=f'http://127.0.0.1:{server.server_port}/DesignThrone/'
for color in ('red','blue'):
 subprocess.run(['ffmpeg','-loglevel','error','-f','lavfi','-i',f'color=c={color}:s=640x360:r=30:d=3','-f','lavfi','-i','sine=frequency=440:duration=3','-c:v','libx264','-pix_fmt','yuv420p','-c:a','aac',work/(color+'.mp4')],check=True)
with sync_playwright() as pw:
 b=pw.chromium.launch(executable_path=shutil.which('chromium'),args=['--no-sandbox','--disable-dev-shm-usage','--autoplay-policy=no-user-gesture-required'])
 page=b.new_page(viewport={'width':1440,'height':900},accept_downloads=True);page.set_default_timeout(7000)
 errors=[];page.on('pageerror',lambda e:errors.append(str(e)));page.on('response',lambda r:errors.append((r.status,r.url)) if r.status>=400 else None)
 page.on('dialog',lambda d:d.accept());page.goto(url);page.wait_for_selector('canvas');page.wait_for_timeout(850)
 def title(s):page.get_by_title(s,exact=True).first.click()
 def tab(s):page.locator('.fx-tabs button').get_by_text(s,exact=True).click()
 def shot(n):page.wait_for_timeout(450);page.screenshot(path=str(work/(n+'.png')))
 def fx(s):page.locator('.transition-grid button').filter(has_text=s).first.click();page.wait_for_timeout(260)
 def pixel(x,y):return page.locator('canvas').evaluate('(c,[x,y])=>Array.from(c.getContext("2d").getImageData(x*c.width,y*c.height,1,1).data)',[x,y])[:3]
 def add_and_drag():
  title('Add Rocket sticker');el=page.get_by_label('Move Rocket');el.wait_for();page.wait_for_timeout(150);rect=el.bounding_box();x=rect['x']+rect['width']/2;y=rect['y']+rect['height']/2
  page.mouse.move(x,y);page.mouse.down();page.mouse.move(x-120,y-65,steps=12);page.mouse.up();page.wait_for_timeout(300)
  assert el.bounding_box()['x']<rect['x']-90
 print('Proof folder',work,flush=True)
 try:
  tab('Stickers');add_and_drag();shot('editor');page.set_viewport_size({'width':390,'height':844});page.locator('nav button').nth(2).click();shot('phone');assert page.locator('.inspector').is_visible()
  page.set_viewport_size({'width':1440,'height':900});title('Transition into Houston.webp');shot('joins');page.get_by_text('Preview join',exact=True).click();page.wait_for_timeout(2600);assert float(page.locator('.scrub').input_value())>6.8
  page.locator('.fresh').click();page.locator('input[aria-label="Import files"]').set_input_files([str(work/'red.mp4'),str(work/'blue.mp4')]);page.wait_for_selector('.strip');assert page.locator('.strip').count()==2
  tab('Cut range');page.get_by_label('Cut start').fill('0.8');page.get_by_label('Cut end').fill('1.8');page.locator('.cut-panel .primary').click();assert page.locator('.strip').count()==3
  assert abs(float(page.locator('.scrub').get_attribute('max'))-5)<.02
  title('Undo (Ctrl+Z)');assert page.locator('.strip').count()==2;title('Redo (Ctrl+Y)');assert page.locator('.strip').count()==3
  title('Transition into blue.mp4');fx('Dissolve');page.get_by_label('Duration',exact=True).evaluate("e=>{Object.getOwnPropertyDescriptor(HTMLInputElement.prototype,'value').set.call(e,1);e.dispatchEvent(new Event('input',{bubbles:true}))}")
  for mode in ['Wipe left','Wipe right','Slide left','Dip black','Flash white','Dissolve']:
   fx(mode);l=pixel(.25,.5);r=pixel(.75,.5);print(mode,l,r,flush=True)
   if mode in ['Wipe left','Slide left']:assert l[0]>190 and r[2]>190
   if mode=='Wipe right':assert l[2]>190 and r[0]>190
   if mode=='Dip black':assert max(l)<20
   if mode=='Flash white':assert min(l)>230
   if mode=='Dissolve':assert l[0]>85 and l[2]>85
  page.locator('.film').first.click();tab('Stickers');add_and_drag();page.get_by_text('Full clip',exact=True).click()
  page.locator('.project input').fill('Edit 1.1');title('Save project (Ctrl+S)');page.get_by_text('Project saved in this browser.',exact=True).wait_for();page.reload();title('Projects');page.locator('.fileline button').filter(has_text='Edit 1.1').click();page.locator('.fx-stickers').wait_for();assert page.locator('.strip').count()==3
  assert page.locator('.fx-join.on').inner_text()=='Dissolve';page.locator('.export').click();page.locator('dialog select').nth(1).select_option('480p');page.locator('dialog select').last.select_option(os.environ.get('TEST_FORMAT','WebM'));page.locator('dialog .primary').click();page.wait_for_selector('dialog button:has-text("Download")',timeout=25000)
  with page.expect_download() as d:page.locator('dialog .primary').click()
  out=work/d.value.suggested_filename;d.value.save_as(out);print('export',out,flush=True)
  meta=json.loads(subprocess.check_output(['ffprobe','-v','error','-show_entries','stream=codec_type:packet=pts_time','-of','json',out]));assert {s['codec_type'] for s in meta['streams']}=={'video','audio'}
  end=max(float(q['pts_time']) for q in meta['packets']);assert 4.7<end<5.4,end
  def frame(t):return subprocess.check_output(['ffmpeg','-v','error','-i',out,'-ss',str(t),'-vf','scale=160:90','-frames:v','1','-pix_fmt','rgb24','-f','rawvideo','-'])
  def avg(buf):return [sum(buf[k::3])//len(buf[k::3]) for k in range(3)]
  sticker=frame(.35);plain=frame(1.5);blend=avg(frame(2.5));last=avg(frame(4.3));print('export results',end,avg(sticker),avg(plain),blend,last)
  assert sum(1 for px in sticker[2::3] if px>100)>70 and sum(1 for px in plain[2::3] if px>100)<10
  assert avg(plain)[0]>225 and min(blend[0],blend[2])>65 and last[2]>225
  pcm=subprocess.check_output(['ffmpeg','-v','error','-i',out,'-vn','-ac','1','-f','s16le','-']);assert max(map(abs,memoryview(pcm).cast('h')))>200
  assert not errors,errors;print('PASS',flush=True)
 except Exception:
  print('errors:',errors,'status:',page.locator('.toast').all_inner_texts());shot('failure');raise
 finally:b.close();server.shutdown()
