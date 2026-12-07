"""Local renderer. Only accepts data, never commands or paths from the web."""
import datetime as dt
import json, math, os, re, shutil, subprocess, sys, threading, time, wave
from html import escape
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]/'data'/'video-studio'
SKILL = Path.home()/'.codex/skills/mtl-video-production'
DEMO = Path('E:/Codex/EditVideo/mtl-video-production-demo')
os.environ.update(HF_HUB_OFFLINE='1',TRANSFORMERS_OFFLINE='1',PYTHONUTF8='1',
                  HF_HUB_DISABLE_TELEMETRY='1',NO_COLOR='1',NPM_CONFIG_OFFLINE='true',
                  PATH=str(Path.home()/'scoop/shims')+os.pathsep+os.environ['PATH'])
HF = ['npx.cmd','--offline','--yes','hyperframes@0.8.179']
SYMBOLS = {
 'education':('KIẾN THỨC','<rect x="216" y="100" width="188" height="176" rx="16"/><rect x="259" y="141" width="102" height="94" rx="4"/><path d="M254 75v25m56-25v25m56-25v25M254 276v25m56-25v25m56-25v25M192 142h24m-24 48h24m-24 48h24M404 142h24m-24 48h24m-24 48h24"/>'),
 'product':('TƯ VẤN CHỌN MÁY','<path d="M228 96h164v186H228zM262 151l13 14 26-33m-39 90 13 14 26-33m24-51h34m-34 70h34"/>'),
 'repair':('GÓC KỸ THUẬT','<path d="M394 101l-42 42-30-3-3-30 42-42a72 72 0 0 0-92 90l-78 78a28 28 0 0 0 40 40l78-78a72 72 0 0 0 85-97Z"/>')
}

def put(path, data):
    tmp=path.with_suffix('.tmp')
    tmp.write_text(json.dumps(data,ensure_ascii=False,indent=2),encoding='utf8')
    tmp.replace(path)

def read(path):
    return json.loads(path.read_text(encoding='utf-8-sig'))

def status(folder, state, note):
    put(folder/'status.json',dict(state=state,note=note))

def cmd(folder,*args,timeout=900):
    with (folder/'render.log').open('ab') as log:
        result=subprocess.run([str(x) for x in args],cwd=folder,stdout=subprocess.PIPE,stderr=log,
            timeout=timeout,creationflags=subprocess.CREATE_NO_WINDOW)
        log.write(result.stdout[-6000:])
        if result.returncode: raise RuntimeError(Path(args[0]).name+' · mã '+str(result.returncode))
        return result.stdout.decode('utf-8-sig',errors='replace')

def stamp(t):
    ms=round(t*1000)
    return f'{ms//3600000:02}:{ms//60000%60:02}:{ms//1000%60:02},{ms%1000:03}'

def compose(folder,job,cues,speech,total):
    project=folder/'project'
    shutil.copytree(SKILL/'assets/hyperframes-vertical',project,dirs_exist_ok=True)
    shutil.copyfile(DEMO/'node_modules/gsap/dist/gsap.min.js',project/'gsap.min.js')
    template=(HERE/'scene.html').read_text(encoding='utf8')
    tag,symbol=SYMBOLS[job['template']]
    caps=animation=srt=''
    for i,(a,b,line) in enumerate(cues):
        caps+=f'<div class="caption" style="visibility:hidden" id="s{i}"><span>{escape(line)}</span></div>'
        animation+=f'tl.set("#s{i}",{{autoAlpha:1}},{a}).set("#s{i}",{{autoAlpha:0}},{b});\n'
        srt+=f'{i+1}\n{stamp(a)} --> {stamp(b)}\n{line}\n\n'
    (folder/'video.srt').write_text(srt,encoding='utf8')
    end=''
    if job['mode']=='master':
        end='<div class="end" style="visibility:hidden"><div class="card"><img src="assets/brand/logo-mytho-laptop.png" alt="MỸ THO LAPTOP"><strong>www.mytholaptop.vn</strong><p>(KD) 0907.077.226 - (KT) 0918.73.82.81</p>46/7 Lê Thị Hồng Gấm, Phường Thới Sơn, Tỉnh Đồng Tháp.</div></div>'
        animation+=f'tl.set(".end",{{autoAlpha:1}},{speech}).from(".card",{{y:38,duration:.5}},{speech}).to(".card",{{scale:1.012,duration:6}},{speech+.6});'
    data=dict(tag=tag,symbol=symbol,title=escape(job['headline']),captions=caps,animation=animation,
              duration=str(total),speech=str(speech),end=end)
    html=re.sub(r'@(\w+)',lambda m:data[m[1]],template)
    (project/'index.html').write_text(html,encoding='utf8')
    status(folder,'rendering','Kiểm tra bố cục và dựng hoạt cảnh')
    cmd(project,*HF,'lint')
    cmd(project,*HF,'render','--fps','30','--workers','2','--output','../frames.mp4',timeout=3600)

def render(folder,job):
    status(folder,'voice','Tạo giọng Hải Đăng và căn thời gian phụ đề')
    preview=job['mode']=='preview'
    lines=job['lines'][:4] if preview else job['lines']
    put(folder/'speech.json',[x['spoken'] for x in lines])
    if not preview:
        approved=folder.parent/job['approvedPreview'].replace('-','')
        if approved.parent != folder.parent or not re.fullmatch('[0-9a-f]{32}',approved.name):
            raise ValueError('preview')
        for audio in approved.glob('part*.wav'):
            shutil.copyfile(audio,folder/audio.name)
    if not all((folder/f'part{i}.wav').exists() for i in range(len(lines))):
        cmd(folder,DEMO/'.venv-tts/Scripts/python.exe',HERE/'voice.py')
    cues=[]
    with wave.open(str(folder/'track.wav'),'wb') as out:
        for i,line in enumerate(lines):
            with wave.open(str(folder/f'part{i}.wav'),'rb') as part:
                if not i: out.setparams(part.getparams())
                rate=part.getframerate()
                a=out.tell()/rate
                b=a+part.getnframes()/rate
                if b-a<.2 or b-a>25: raise RuntimeError('Kiểm tra độ dài lời đọc câu '+str(i+1))
                if preview and b>15 and i: break
                out.writeframes(part.readframes(part.getnframes()))
                cues.append((a,b,line['display']))
                out.writeframes(bytes(round(rate*.18)*part.getsampwidth()*part.getnchannels()))
                if preview and b>=8: break
        speech=math.ceil(out.tell()/rate)
    total=max(8,speech) if preview else speech+7
    if total>180: raise RuntimeError('Lời đọc vượt 173 giây. Hãy rút ngắn kịch bản.')
    compose(folder,job,cues,speech,total)
    status(folder,'checking','Ghép tiếng và kiểm tra video')
    ff=['ffmpeg','-hide_banner','-loglevel','error','-y']
    cmd(folder,*ff,'-i','frames.mp4','-i','track.wav','-map','0:v','-map','1:a',
        '-vf','scale=1080:1920:out_color_matrix=bt709,format=yuv420p','-r','30','-c:v','libx264','-preset','veryfast','-crf','18',
        '-colorspace','bt709','-color_primaries','bt709','-color_trc','bt709','-af','loudnorm=I=-16:TP=-2:LRA=9,apad',
        '-ar','48000','-c:a','aac','-b:a','192k','-t',total,'-movflags','+faststart','video.mp4')
    cmd(folder,*ff,'-ss','1','-i','video.mp4','-frames:v',1,'thumbnail.jpg')
    result=json.loads(cmd(folder,'powershell.exe','-ExecutionPolicy','RemoteSigned','-NoProfile','-File',SKILL/'scripts/verify_export.ps1','-Video','video.mp4','-Duration',total))
    info=json.loads(cmd(folder,'ffprobe','-v','error','-show_streams','-of','json','video.mp4'))['streams']
    if not result['passed'] or info[0]['codec_name']!='h264' or info[0]['pix_fmt']!='yuv420p' or info[0]['color_space']!='bt709' or info[1]['codec_name']!='aac' or info[1]['sample_rate']!='48000':
        raise RuntimeError('Sai chuẩn hình hoặc tiếng')
    cmd(folder,*ff,'-xerror','-i','video.mp4','-f','null','-')
    with (folder/'loudness.log').open('wb') as log:
        subprocess.run(['ffmpeg','-hide_banner','-i','video.mp4','-af','ebur128=peak=true','-f','null','-'],
            cwd=folder,stderr=log,check=True,creationflags=subprocess.CREATE_NO_WINDOW,timeout=180)
    peaks=re.findall(r'Peak:\s+([-\d.]+) dBFS',(folder/'loudness.log').read_text(errors='replace'))
    if not peaks or float(peaks[-1]) > -1:
        raise RuntimeError('Kiểm tra mức đỉnh âm thanh')
    result['checks'].append(dict(component='true-peak',status='PASS',detail=peaks[-1]+' dBTP'))
    result.pop('file',None)
    put(folder/'report.json',dict(status='REVIEW_REQUIRED',seconds=total,checks=result['checks'],
        review='Nghe phát âm, kiểm tra phụ đề, hình ảnh, mức âm và thông tin trước khi duyệt.'))
    (folder/'social.txt').write_text(job.get('social',''),encoding='utf8')
    status(folder,'review',f'{total} giây · Chờ kiểm tra hình và tiếng')

def execute(folder):
    try:
        render(folder,read(folder/'request.json'))
    except Exception as exc:
        with (folder/'render.log').open('a',encoding='utf8') as log: log.write('\n'+repr(exc))
        status(folder,'failed',str(exc)[:140] if isinstance(exc,RuntimeError) else 'Kiểm tra máy dựng và render.log')

def serve():
    import msvcrt
    ROOT.mkdir(parents=True,exist_ok=True)
    lock=(ROOT/'worker.lock').open('a+b')
    lock.seek(0)
    msvcrt.locking(lock.fileno(),msvcrt.LK_NBLCK,1)
    def pulse():
        while True:
            (ROOT/'heartbeat').touch()
            time.sleep(5)
    threading.Thread(target=pulse,daemon=True).start()
    while True:
        for req in sorted(ROOT.glob('*/*/request.json'),key=lambda x:x.stat().st_mtime):
            folder=req.parent
            if not all(re.fullmatch('[0-9a-f]{32}',s) for s in [folder.name,folder.parent.name]):continue
            if (folder/'status.json').exists():
                if read(folder/'status.json')['state'] not in ('review','failed'):
                    status(folder,'failed','Máy dựng bị gián đoạn. Tạo phiên bản mới để thử lại.')
                continue
            execute(folder)
        time.sleep(2)

if __name__=='__main__':
    if sys.argv[1:]==['--smoke']:
        folder=ROOT.parent/'video-smoke'
        put(folder/'request.json',dict(mode='preview',template='education',headline='Chọn máy tính để học tập',
            lines=[dict(display=x.replace("láp tóp","Laptop"),spoken=x) for x in read(folder/'speech.json')]))
        execute(folder)
        print(read(folder/'status.json'))
    else: serve()
