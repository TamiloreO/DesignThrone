"""Run after pnpm build with Python Playwright and a system Chromium installation."""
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
with sync_playwright() as pw:
 b=pw.chromium.launch(executable_path=shutil.which('chromium'),args=['--no-sandbox','--disable-dev-shm-usage','--autoplay-policy=no-user-gesture-required'])
 page=b.new_page(viewport={'width':1440,'height':900},accept_downloads=True);page.set_default_timeout(8000)
 errors=[];page.on('pageerror',lambda e:errors.append(str(e)));page.on('response',lambda r:errors.append((r.status,r.url)) if r.status>=400 else None)
 page.on('dialog',lambda d:d.accept());page.goto(url);page.wait_for_selector('canvas');page.wait_for_timeout(1100)
 def click(title):page.get_by_title(title,exact=True).first.click()
 def shot(name):page.screenshot(path='/tmp/'+name+'.png')
 print('initial status:',errors,page.locator('.toast').all_inner_texts(),flush=True);shot('dtweb');assert page.evaluate('document.querySelector("canvas").getContext("2d").getImageData(450,250,1,1).data[3]')>0
 assert page.locator('.strip').count()==3
 for i in [1,2,0]:
  click('Workspace theme');page.locator('.popup button').nth(i).click();page.wait_for_timeout(270);assert page.locator('main').get_attribute('data-theme')==str(i);shot('dt-style'+str(i))
 page.set_viewport_size({'width':390,'height':844});page.wait_for_timeout(300);shot('dtphone');page.locator('nav button').nth(2).click();shot('dtphone-inspector');page.locator('nav button').nth(0).click();shot('dtphone-library');page.locator('nav button').nth(1).click()
 page.set_viewport_size({'width':1280,'height':730});page.wait_for_timeout(200);shot('dtlaptop')
 click('Play');page.wait_for_timeout(1200);click('Pause');print('playhead:',page.locator('.times code').inner_text(),flush=True);assert float(page.locator('.scrub').input_value())>2
 click('Split at playhead (S)');assert page.locator('.strip').count()==4;click('Undo (Ctrl+Z)');assert page.locator('.strip').count()==3
 click('Redo (Ctrl+Y)');click('Duplicate (Ctrl+D)');assert page.locator('.strip').count()==5;click('Delete clip');assert page.locator('.strip').count()==4
 page.locator('.project input').fill('Actual test edit');click('Save project (Ctrl+S)');page.get_by_text('Project saved in this browser.',exact=True).wait_for();click('Projects');page.get_by_text('New project',exact=True).last.click();page.get_by_text('Start a new cut', exact=True).wait_for();assert page.locator('.strip').count()==0;assert not errors,errors
 page.locator('input[aria-label="Import files"]').set_input_files([str(root/'public/media/liftoff.mp4'),str(root/'public/media/nasa-graphics.webp'),str(root/'public/media/countdown.mp3')]);page.wait_for_selector('.strip');assert page.locator('.strip').count()==2
 page.locator('.tabs button').nth(3).click();page.get_by_label('Title text').fill('Apollo');page.locator('input[aria-label="Import SRT"]').set_input_files({'name':'test.srt','mimeType':'text/plain','buffer':b'1\n00:00:00,100 --> 00:00:01,500\nHello from the Moon\n'});page.locator('.cue').get_by_text('Hello from the Moon',exact=True).wait_for();page.locator('.project input').fill('Import proof');click('Save project (Ctrl+S)');page.wait_for_timeout(450);page.reload();click('Projects');page.locator('.fileline button').filter(has_text='Import proof').click();page.locator('.tabs button').nth(3).click();assert page.get_by_label('Title text').input_value()=='Apollo';page.locator('.cue').get_by_text('Hello from the Moon',exact=True).wait_for();assert page.locator('.strip').count()==2
 page.locator('.export').click();print('export formats:',page.locator('dialog select').last.inner_text(),flush=True);page.locator('dialog select').nth(1).select_option('480p');page.locator('dialog select').last.select_option(os.environ.get('TEST_FORMAT','WebM'));page.locator('dialog .primary').click();page.wait_for_selector('progress');page.wait_for_timeout(650);page.get_by_text('Cancel export',exact=True).click();page.wait_for_selector('progress',state='detached');page.locator('dialog .primary').click();page.wait_for_selector('dialog button:has-text("Download")',timeout=35000)
 with page.expect_download() as download:page.locator('dialog .primary').click()
 out=work/download.value.suggested_filename;download.value.save_as(out);print('video:',out,out.stat().st_size,flush=True)
 streams=json.loads(subprocess.check_output(['ffprobe','-v','error','-show_streams','-of','json',out]))['streams'];print([(s['codec_name'],s.get('width'),s.get('height')) for s in streams]);assert set(s['codec_type'] for s in streams)=={'video','audio'}
 # Keep millisecond timing when decoding variable-frame-rate recordings.
 subprocess.run(['ffmpeg','-v','error','-xerror','-i',out,'-fps_mode','passthrough','-enc_time_base:v','1:1000','-f','null','-'],check=True)
 packets=json.loads(subprocess.check_output(['ffprobe','-v','error','-show_packets','-show_entries','packet=stream_index,dts_time','-of','json',out]))['packets']
 for stream in streams:
  times=[float(pkt['dts_time']) for pkt in packets if pkt['stream_index']==stream['index'] and 'dts_time' in pkt]
  assert all(x<y for x,y in zip(times,times[1:])) and 10.5<times[-1]-times[0]<12, stream['codec_name']
 audio=subprocess.check_output(['ffmpeg','-v','error','-i',out,'-vn','-ac','1','-f','s16le','-'])
 assert max(map(abs,memoryview(audio).cast('h')))>200,'Soundtrack is silent'
 print('Errors:',errors);assert not errors;b.close()
server.shutdown()
