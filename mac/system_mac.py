"""macOS integration. No passwords, conversations or file names go into network requests."""
import hashlib
import json
import os
from pathlib import Path
import platform
import plistlib
import re
import ssl
import certifi
import subprocess
import sys
import tempfile
import time
import urllib.request

from engine_mac import BASE, VERSION

TAG='mac-'+VERSION+'-beta.1'
REPO='holodilow-sudo/aiBackUp'
SITE='https://github.com/'+REPO
AGENT='io.github.holodilow-sudo.aibackup'
LOGIN=Path.home()/'Library'/'LaunchAgents'/(AGENT+'.plist')


def save(path,data):
    path.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.NamedTemporaryFile(dir=path.parent,delete=False) as t:
        t.write(data)
    try:os.replace(t.name,path)
    finally:Path(t.name).unlink(missing_ok=True)


def login(enable):
    if not enable:
        LOGIN.unlink(missing_ok=True)
        return
    bundle=Path(sys.executable).parents[2]
    if bundle.suffix!='.app' or bundle.parent not in (Path('/Applications'),Path.home()/'Applications'):
        raise ValueError('Переместите Ai BackUp в «Программы» и откройте его оттуда.')
    save(LOGIN,plistlib.dumps(dict(Label=AGENT,RunAtLoad=True,
        ProgramArguments=['/usr/bin/open','-gj',str(bundle),'--args','--tray'])))


def running(name):
    if sys.platform!='darwin':return False
    result=subprocess.run(['/usr/bin/pgrep','-u',str(os.getuid()),'-x',name],capture_output=True,timeout=4)
    if result.returncode not in (0,1):
        raise RuntimeError('Не удалось проверить, закрыт ли Codex.')
    return result.returncode==0


def closed(allow_quit=False):
    if running('ChatGPT'):return False
    if not running('Codex'):return True
    if allow_quit:
        subprocess.run(['/usr/bin/osascript','-e','tell application "Codex" to quit'],capture_output=True,timeout=35)
        for n in range(20):
            time.sleep(.5)
            if not running('Codex'):return True
    return False


def version(tag):
    m=re.fullmatch(r'mac-(\d+)\.(\d+)\.(\d+)(?:-beta\.(\d+))?',tag)
    if m:return tuple(int(n or '999999') for n in m.groups())
    return ()


def latest():
    with urllib.request.urlopen('https://api.github.com/repos/'+REPO+'/releases?per_page=50',timeout=12,
                                context=ssl.create_default_context(cafile=certifi.where())) as src:
        releases=json.load(src)
    name='AiBackUp-Mac-'+platform.machine()+'.zip'
    for r in sorted(releases,key=lambda x:version(x['tag_name']),reverse=True):
        tag=r['tag_name']
        if r['draft'] or version(tag)<=version(TAG):continue
        for a in r['assets']:
            sha=a.get('digest') or ''
            if a['name']==name and re.fullmatch('sha256:[0-9a-f]{64}',sha):
                return tag,name,sha[7:]
    return None


def update(release,progress):
    tag,name,sha=release
    target=Path.home()/'Downloads'
    h=hashlib.sha256()
    with tempfile.TemporaryDirectory(dir=target) as temp:
        file=Path(temp)/name
        with urllib.request.urlopen(f'{SITE}/releases/download/{tag}/{name}',timeout=35,
                                    context=ssl.create_default_context(cafile=certifi.where())) as data,file.open('xb') as f:
            length=int(data.headers.get('Content-Length',0))
            while chunk:=data.read(1024**2):
                f.write(chunk)
                h.update(chunk)
                progress('Загружаем обновление',min(99,round(100*f.tell()/length)) if length else 0)
        if sha!=h.hexdigest():raise ValueError('Контрольная сумма обновления не совпала.')
        folder=Path(tempfile.mkdtemp(dir=target,prefix='Ai BackUp '+tag+' '))
        os.replace(file,folder/name)
    return folder/name
