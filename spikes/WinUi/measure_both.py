"""Runs the published trial and today's published app one after the other on the same catalog and
engine, and takes the same measurements of each (see Measure.cs for the trial's half).

    python measure_both.py <trial.exe> <today's NeonSift.exe> <engine.exe> <data folder> [rounds]

The data folder must be a copy made for this. Needs: pip install websockets"""
import asyncio, ctypes, json, os, random, subprocess, sys, time, urllib.request
from ctypes import wintypes as w
import websockets

trial, today, engine, data = sys.argv[1:5]
rounds = int(sys.argv[5]) if len(sys.argv) > 5 else 1
user = ctypes.windll.user32
user.SetProcessDpiAwarenessContext(ctypes.c_void_p(-4))
env = dict(os.environ, Engine__Backend='cpu', Engine__DataDirectory=data, WEBVIEW2_ADDITIONAL_BROWSER_ARGUMENTS='--remote-debugging-port=9377')

def window(pid):
    found = []
    @ctypes.WINFUNCTYPE(w.BOOL, w.HWND, w.LPARAM)
    def each(h, _):
        p = w.DWORD(); user.GetWindowThreadProcessId(h, ctypes.byref(p))
        if p.value == pid and user.IsWindowVisible(h) and user.GetWindowTextLengthW(h): found.append(h)
        return True
    user.EnumWindows(each, 0)
    return found[0] if found else None

def memory(pid, label):
    rows = json.loads(subprocess.run(['powershell', '-NoProfile', '-c',
        'Get-CimInstance Win32_Process | select ProcessId,ParentProcessId,Name,PrivatePageCount | ConvertTo-Json -Compress'], capture_output=True, text=True).stdout)
    family = {pid}; parts = {}
    for _ in range(4): family |= {r['ProcessId'] for r in rows if r['ParentProcessId'] in family}
    for r in rows:
        if r['ProcessId'] in family and 'Engine' not in r['Name'] and 'conhost' not in r['Name']:
            a, n = parts.get(r['Name'], (0, 0)); parts[r['Name']] = (a + int(r['PrivatePageCount']), n + 1)
    gpu = subprocess.run(['powershell', '-NoProfile', '-c', "(Get-Counter '\\GPU Process Memory(*)\\Total Committed').CounterSamples | %{ $_.InstanceName + ' ' + $_.CookedValue }"], capture_output=True, text=True).stdout.split('\n')
    graphics = sum(float(l.split()[1]) for l in gpu if l.startswith('pid_') and int(l.split('_')[1]) in family)
    print(f'  memory {label}: ' + ', '.join(f'{k} x{n} {a/1e6:.0f} MB' for k, (a, n) in parts.items()) + f'; all {sum(v[0] for v in parts.values())/1e6:.0f} MB private; graphics {graphics/1e6:.0f} MB', flush=True)

def close(p):
    h = window(p.pid)
    if h: user.PostMessageW(h, 0x10, 0, 0)          # as if the X was pressed, so the engine finishes its writes
    p.wait(20)
    time.sleep(2)

def run_trial():
    print('trial', flush=True)
    out = os.path.join(data, 'trial.txt')
    if os.path.exists(out): os.remove(out)
    p = subprocess.Popen([trial, '--data', data, '--engine', engine, '--measure', out], env=env)
    time.sleep(4); memory(p.pid, 'after launch')
    end = time.time() + 120
    while not os.path.exists(out) and time.time() < end: time.sleep(.5)
    time.sleep(1); text = open(out).read(); print('  ' + text.replace('\n', '\n  '), flush=True)
    memory(p.pid, 'after scrolling'); close(p)
    return [l for l in text.splitlines() if l.startswith('view')][0].split()[1]

PAGE = r"""
window.m={
 // The part of the page between what sticks to the top and the bar at the bottom, and how much of it pictures cover.
 room(){const h=Math.max(0,...[...document.querySelectorAll('.ns-header,.ns-search')].map(e=>e.getBoundingClientRect().bottom));
  const b=document.querySelector('.ns-statusbar')?.getBoundingClientRect().top??innerHeight;return [h,b]},
 covered(){const [t,b]=this.room();let d=0;for(const c of document.querySelectorAll('.ns-cell')){const r=c.getBoundingClientRect(),h=Math.min(r.bottom,b)-Math.max(r.top,t),i=c.querySelector('img');if(h>0&&(i?i.complete&&i.naturalWidth:c.querySelector('.ns-blank')))d+=h*r.width}   // .ns-blank: an unreadable photo, with nothing to draw
  return d},
 // What pictures cover when none is missing, worked out from the layout as Measure.cs does.
 full(){const [t,b]=this.room(),c=[...document.querySelectorAll('.ns-cell')].map(e=>e.getBoundingClientRect()).filter(r=>r.height);if(!c.length)return 0;
  const row=c.filter(r=>Math.abs(r.top-c[0].top)<1),next=c.find(r=>r.top>c[0].top+1);const pitch=next?next.top-c[0].top:c[0].height;return row.reduce((s,r)=>s+r.width,0)*c[0].height/pitch*(b-t)},
 frame:()=>new Promise(r=>requestAnimationFrame(r)),
 async pictures(){while(!this.full()||this.covered()<.98*this.full())await this.frame()},
 async jump(y){const s=performance.now();scrollTo(0,y);await this.frame();await this.frame();await this.pictures();return performance.now()-s},
 async scroll(v){scrollTo(0,100000);await this.frame();await this.frame();await this.pictures();const f=[],s=performance.now(),from=scrollY;const full=this.full();let l=s,a=0,b=0;
  while(performance.now()-s<5000){scrollTo(0,from+(performance.now()-s)/1000*v);await this.frame();const n=performance.now();f.push(n-l);l=n;a+=full;b+=Math.max(0,full-this.covered())}
  f.sort((x,y)=>x-y);return `scroll ${v} frames/s ${(f.length/5).toFixed(0)} median ${f[f.length>>1].toFixed(1)} p99 ${f[Math.floor(f.length*.99)].toFixed(1)} worst ${f[f.length-1].toFixed(1)} blank ${(100*b/a).toFixed(1)}%`}};1"""

async def run_today(view):
    print('today', flush=True)
    born = time.time(); p = subprocess.Popen([today], env=env)
    page = None
    while not page:
        try: page = next((x for x in json.load(urllib.request.urlopen('http://127.0.0.1:9377/json', timeout=1)) if x['type'] == 'page'), None)
        except OSError: time.sleep(.02)
    async with websockets.connect(page['webSocketDebuggerUrl'], max_size=None) as s:
        n = 0
        async def js(e):
            nonlocal n; n += 1
            await s.send(json.dumps(dict(id=n, method='Runtime.evaluate', params=dict(expression=e, awaitPromise=True, returnByValue=True))))
            while True:
                r = json.loads(await asyncio.wait_for(s.recv(), 60))
                if r.get('id') == n: return r['result'].get('result', {}).get('value', r)
        while await js("!!document.querySelector('.ns-cell img')") is not True: await asyncio.sleep(.02)
        await js(PAGE); await js('m.pictures()')
        print(f'  launch {(time.time() - born) * 1000:.0f}', flush=True)
        time.sleep(2.5); memory(p.pid, 'after launch')
        # The same room for photos as the trial had, once scrolled: what is above the photos has gone by then.
        await js('scrollTo(0,100000)'); await asyncio.sleep(1)
        want = [int(x) for x in view.split('x')]; h = window(p.pid); r = w.RECT(); user.GetWindowRect(h, ctypes.byref(r))
        have = await js('[document.documentElement.clientWidth,m.room()[1]-m.room()[0],devicePixelRatio]')
        user.SetWindowPos(h, 0, 0, 0, int(r.right - r.left + (want[0] - have[0]) * have[2]), int(r.bottom - r.top + (want[1] - have[1]) * have[2]), 0x16)
        await asyncio.sleep(1.5)
        print('  view', await js('innerWidth+"x"+innerHeight+" height "+document.documentElement.scrollHeight+" covered at rest "+(100*m.covered()/m.full()).toFixed(1)+"%"'), flush=True)
        rnd = random.Random(7); tall = await js('document.documentElement.scrollHeight-innerHeight'); jumps = []
        for _ in range(30): jumps.append(await js(f'm.jump({rnd.random() * tall})')); await asyncio.sleep(.1)
        jumps.sort(); print(f'  jump median {jumps[15]:.0f} p90 {jumps[26]:.0f} worst {jumps[-1]:.0f}', flush=True)
        for v in (1500, 6000, 20000): print('  ' + str(await js(f'm.scroll({v})')), flush=True)
        await js('scrollTo(0,0)'); time.sleep(1); memory(p.pid, 'after scrolling')
    close(p)

for _ in range(rounds):
    view = run_trial(); asyncio.run(run_today(view))
