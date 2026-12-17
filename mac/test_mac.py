"""An empty Codex installation, two temporary profiles, no account and no model."""
import datetime
import json
import os
from pathlib import Path
import queue
import shutil
import subprocess
import sys
import tempfile
import threading
import unittest
import zipfile

import engine_mac as e
import library_mac as lib
import chatgpt_import
import import_codex


def rpc(home, method='thread/list', params=None):
    home.mkdir(exist_ok=True)
    env={k:v for k,v in os.environ.items() if not k.startswith(('CODEX_', 'OPENAI_', 'AZURE_', 'ANTHROPIC_'))}
    env.update(CODEX_HOME=str(home), CODEX_SQLITE_HOME=str(home), HOME=str(home.parent),
               HTTPS_PROXY='http://127.0.0.1:9', HTTP_PROXY='http://127.0.0.1:9')
    (home/'config.toml').write_text('[analytics]\nenabled=false\n')
    child=subprocess.Popen([shutil.which('codex'),'app-server','--listen','stdio://'],cwd=home.parent,
                           env=env,stdin=subprocess.PIPE,stdout=subprocess.PIPE,stderr=subprocess.DEVNULL)
    messages=queue.Queue()
    def receive():
        for line in child.stdout:messages.put(json.loads(line))
        messages.put(None)
    t=threading.Thread(target=receive,daemon=True)
    t.start()
    def call(n,name,args):
        obj={'jsonrpc':'2.0','method':name,'params':args}
        if n:obj['id']=n
        child.stdin.write((json.dumps(obj)+'\n').encode())
        child.stdin.flush()
        while n:
            msg=messages.get(timeout=30)
            if msg is None:raise RuntimeError('Codex terminated')
            if msg.get('id')==n:
                if 'error' in msg:raise ValueError(msg['error'])
                return msg['result']
    try:
        call(1,'initialize',dict(clientInfo=dict(name='aibackup_test',title='test',version='1.0'),capabilities=dict(experimentalApi=True)))
        call(None,'initialized',{})
        return call(2,method,params or {})
    finally:
        child.stdin.close()
        try:child.wait(timeout=6)
        except subprocess.TimeoutExpired:
            child.kill()
            child.wait()
        t.join(timeout=3)
        child.stdout.close()


def silent(*args):pass


class RoundTrip(unittest.TestCase):
    def setUp(self):
        os.environ.pop('CODEX_SQLITE_HOME',None)
        temp=tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.base=Path(temp.name).resolve()
        self.src=self.base/'Исходник'
        self.dst=self.base/'Второй профиль'
        self.store=self.base/'Папка для копий'
        self.store.mkdir()
        self.docs=self.base/'Документы'
        self.docs.mkdir()
        self.config=dict(changed=True,kind='incremental')

    def test_schedule(self):
        t=datetime.datetime(2026,12,17,12,0)
        conf=dict(enabled=True,time='11:59',days=[3])
        self.assertTrue(e.due(conf,t))
        conf['slot']=e.due(conf,t)
        self.assertIsNone(e.due(conf,t))
        conf.update(slot='',bydate=True,dates=['2026-12-17'])
        self.assertTrue(e.due(conf,t))
        self.assertIsNone(e.due(conf,t.replace(day=18)))

    def test_archives(self):
        self.src.mkdir()
        self.assertEqual(e.points(self.store),[])
        self.assertGreater(min(e.speed(self.store)),0)
        deep=self.docs/('папка'*9)/('ветка'*9)/('данные'*10)/('уровень'*9)/('тест'*12)
        if os.name=='nt':deep=self.docs/'папка'/'ветка'
        deep.mkdir(parents=True)
        doc=deep/'чек.txt'
        doc.write_bytes(b'abc'*90000)
        if os.name=='posix':(deep/'alias').symlink_to(doc)
        for zipped in [True,False]:
            out=e.backup(self.src,self.store,dict(extras=[str(self.docs)]),dict(zip=zipped),silent,True)
            point=e.points(self.store)[0]
            self.assertEqual(point['Format'],2 if zipped else 1)
            r=e.extract(point,self.base,False,silent)
            self.assertEqual(next(Path(r['folder']).rglob(doc.name)).read_bytes(),doc.read_bytes())
            if zipped:self.assertLess(out['archive'],out['size'])
            if os.name=='posix':self.assertEqual(next(Path(r['folder']).rglob('alias')).resolve().read_bytes(),doc.read_bytes())
            payload=next(point['path'].rglob('*.zip' if zipped else doc.name))
            payload.write_bytes(b'broken')
            with self.assertRaises(Exception):e.verify(point['path'])

    def test_chat(self):
        rpc(self.src)
        rpc(self.dst)
        def row(parent,role,text,**info):
            return dict(parent=parent,message=dict(author=dict(role=role),create_time=1700000000,
                        content=dict(parts=[text]),metadata=info))
        z=self.base/'ChatGPT.zip'
        with zipfile.ZipFile(z,'w') as archive:
            chat=dict(id='one',title='История для проверки',current_node='a',mapping={
                'u':row(None,'user','Проверочный запрос',attachments=[dict(id='file-111',name='счёт.pdf')]),
                'a':row('u','assistant','Проверочный ответ')})
            archive.writestr('conversations.json',json.dumps([chat]))
            archive.writestr('files/file-111-счёт.pdf',b'content')
        listing=chatgpt_import.run(dict(Zip=str(z),Mode='list'))
        keys=[listing['Chats'][0]['Key']]
        r=e.transfer(z,listing['Digest'],keys,self.src,self.docs,silent,silent)
        self.assertEqual(r['result']['Chats'],1)
        self.assertEqual(r['warnings'],[])
        library=lib.catalog(self.src)
        chat=library['Chats'][0]
        self.assertIn('История',chat['Title'])
        self.assertTrue(chat['Project'])
        chosen=dict(chats=[chat['Id']])
        def copy():return e.backup(self.src,self.store,chosen,self.config,silent,True)
        saved=copy()
        self.assertFalse(saved['warnings'],saved)
        self.assertEqual(copy()['status'],'Изменений нет')
        point=e.points(self.store)[0]
        with e.stage(point,silent) as (root,data):
            self.assertEqual(len(list(root.rglob('*.pdf'))),1)
            key=dict(Chats=[chat['Id']],Projects=[])
            def restore(duplicate):return e.apply(root,self.dst,self.docs,point['path'],key,lambda c:duplicate,silent)
            result=restore(False)
            self.assertEqual(result['warnings'],[])
            self.assertEqual(result['result']['Chats'],1)
            self.assertEqual(next(Path(result['folder']).rglob('*.pdf')).read_bytes(),b'content')
            self.assertEqual(restore(False)['result']['Chats'],0)
            self.assertEqual(restore(True)['result']['Chats'],1)
        other=lib.catalog(self.dst)['Chats']
        self.assertEqual(len(other),2)
        for c in other:
            self.assertTrue(c['Project'])
            raw=rpc(self.dst,'thread/read',dict(threadId=c['Id'],includeTurns=True))['thread']
            self.assertTrue(Path(raw['cwd']).is_dir())
            for phrase in ['Проверочный запрос','Проверочный ответ']:
                self.assertIn(phrase,json.dumps(raw['turns'],ensure_ascii=False))
        next(Path(r['folder']).rglob('*.pdf')).write_bytes(b'changed')
        self.assertEqual(copy()['kind'],'incremental')
        # Windows-style absolute paths must resolve into the new project, never the old drive.
        if os.name=='posix':
            point=self.base/'windows'
            chatgpt_import.run(dict(Zip=str(z),Digest=listing['Digest'],Keys=keys,Point=str(point),Mode='prepare'))
            def windows_path(p):
                return 'C:'+p.replace('/','\\')
            def rewrite(path):
                path.write_bytes(path.read_bytes().replace(b'/AiBackUp-ChatGPT/',br'C:\\AiBackUp-ChatGPT\\'))
            m=json.loads((point/'manifest.json').read_bytes())
            for entry in m['Sources']:entry['Original']=windows_path(entry['Original'])
            for entry in m['Files']:
                f=point/entry['Path']
                if f.suffix in ('.json','.jsonl'):
                    rewrite(f)
                    entry.update(Sha256=e.digest(f),Bytes=f.stat().st_size)
                entry['Path']=entry['Path'].replace('/','\\')
            lib.write_json(point/'manifest.json',m)
            win=self.base/'перенос'
            rpc(win)
            imported=e.apply(point,win,self.docs,point,None,silent,silent)
            self.assertFalse(imported['warnings'])
            chat=lib.catalog(win)['Chats'][0]
            self.assertTrue(chat['Project'])
            self.assertTrue(next(Path(chat['CurrentCwd']).rglob('*.pdf')).read_bytes()==b'content')


if __name__=='__main__':unittest.main(verbosity=2)
