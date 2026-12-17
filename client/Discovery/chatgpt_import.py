"""Convert only the selected exported chats to an isolated, verified restore point."""
from datetime import datetime, timezone
from pathlib import Path
import hashlib
import json
import os
import sys
import uuid
import zipfile

from chatgpt_export import Export
from links import io_path


def ident(*parts):
    return str(uuid.uuid5(uuid.NAMESPACE_URL, 'https://chatgpt.com/c/'+json.dumps(parts)))


def timestamp(value=None):
    if value:
        try:
            return datetime.fromtimestamp(float(value),timezone.utc).isoformat().replace('+00:00','Z')
        except (ValueError,TypeError,OverflowError,OSError):
            pass
    return datetime.now(timezone.utc).isoformat().replace('+00:00','Z')


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f,'sha256').hexdigest()


def write(path,obj):
    path.write_text(json.dumps(obj),encoding='utf-8')


class Point:
    def __init__(self,path):
        self.root = Path(io_path(path))
        self.profile = self.root/'codex'
        (self.profile/'sessions').mkdir(parents=True)
        self.work = self.root/'work_01'
        self.work.mkdir()
        # Stable virtual source names for matching chat links, never read from the PC.
        self.original = Path('C:/AiBackUp-ChatGPT' if os.name=='nt' else '/AiBackUp-ChatGPT')
        self.project = ident('local-project')
        self.index = []
        self.assignments = {}
        self.warnings = []
        self.copied = {}

    def attachments(self,export,chat):
        paths = {}
        for label,(name,member) in chat.assets.items():
            if member is None:
                self.warnings.append(chat.title+' — нет файла в экспорте: '+name)
                continue
            if member not in self.copied:
                rel = Path('Вложения')/str(len(self.copied)+1).zfill(4)/name
                target = self.work/rel
                target.parent.mkdir(parents=True)
                checksum = hashlib.sha256()
                try:
                    with export.zip.open(member) as src, target.open('xb') as dst:
                        while block:=src.read(1024*1024):
                            dst.write(block)
                            checksum.update(block)
                except (zipfile.BadZipFile,RuntimeError,NotImplementedError):
                    target.unlink(missing_ok=True)
                    self.warnings.append(chat.title+' — не удалось прочитать вложение: '+name)
                    continue
                if digest(target)!=checksum.hexdigest():
                    raise ValueError('Не удалось проверить сохранённое вложение '+name)
                self.copied[member] = self.original/'ChatGPT'/rel
            paths[label] = self.copied[member]
        return paths

    def add(self,export,chat):
        assets = self.attachments(export,chat)
        for i,branch in enumerate(chat.branches):
            tid = ident(chat.original,'main' if not i else branch[-1])
            if tid in self.assignments:
                raise ValueError('В экспорте повторяется идентификатор чата. Выберите один экземпляр.')
            title = chat.title+(' · ветка '+str(i+1) if i else '')
            start = timestamp(chat.created or chat.messages[branch[0]][3])
            path = self.profile/'sessions'/('rollout-'+start[:19].replace(':','-')+'-'+tid+'.jsonl')
            with path.open('x',encoding='utf8',newline='\n') as stream:
                def emit(t,kind,**payload):
                    stream.write(json.dumps(dict(timestamp=t,type=kind,payload=payload))+'\n')
                emit(start,'session_meta',id=tid,timestamp=start,cwd=str(self.original/'ChatGPT'),
                     source='cli',model_provider='openai',originator='Ai BackUp',cli_version='0.0.0')
                turn = None
                for node in branch:
                    role,text,refs,when = chat.messages[node]
                    t = timestamp(when or chat.created) if when or chat.created else start
                    images = []
                    for key in refs:
                        if key not in assets:
                            text+='\n[Вложение недоступно: '+chat.assets[key][0]+']'
                            continue
                        file = assets[key]
                        name = file.name.replace('[','(').replace(']',')')
                        text += '\n['+name+'](<'+file.as_posix()+'>)'
                        if file.suffix.lower() in ('.png','.jpg','.jpeg','.webp','.gif'):
                            images.append(str(file))
                    if role=='user' or not turn:
                        if turn:
                            emit(t,'event_msg',type='task_complete',turn_id=turn)
                        turn=ident(tid,node)
                        emit(t,'event_msg',type='task_started',turn_id=turn)
                    if role=='user':
                        emit(t,'response_item',type='message',role=role,content=[dict(type='input_text',text=text)])
                        emit(t,'event_msg',type='user_message',message=text,images=[],local_images=images,text_elements=[])
                    else:
                        emit(t,'response_item',type='message',role=role,content=[dict(type='output_text',text=text)])
                        emit(t,'event_msg',type='agent_message',message=text)
                        emit(t,'event_msg',type='task_complete',turn_id=turn,last_agent_message=text)
                        turn=None
                if turn:
                    emit(t,'event_msg',type='task_complete',turn_id=turn)
            self.index.append(dict(id=tid,thread_name=title,updated_at=t))
            self.assignments[tid]=dict(projectKind='local',projectId=self.project)

    def complete(self):
        (self.profile/'session_index.jsonl').write_text(''.join(json.dumps(item)+'\n' for item in self.index),encoding='utf8')
        write(self.profile/'.codex-global-state.json',{'local-projects':{self.project:dict(
            id=self.project,rootPaths=[str(self.original/'ChatGPT')],name='ChatGPT')},
            'thread-project-assignments':self.assignments})
        files=[]
        directories=[]
        for path in self.root.rglob('*'):
            rel=str(path.relative_to(self.root))
            if path.is_file():
                files.append(dict(Path=rel,Bytes=path.stat().st_size,Sha256=digest(path)))
            elif path.is_dir():
                directories.append(rel)
        manifest=self.root/'manifest.json'
        write(manifest,dict(Format=1,Computer='ChatGPT',User='ChatGPT',CreatedUtc=timestamp(),
              Files=files,Directories=directories,Bytes=sum(f['Bytes'] for f in files),
              Sources=[dict(Label='codex',Original=str(self.original/'.codex'),IsFile=False),
                       dict(Label='work_01',Original=str(self.original/'ChatGPT'),IsFile=False)]))
        sha=digest(manifest)
        write(self.root/'complete.json',dict(ManifestSha256=sha,CompletedUtc=timestamp()))
        return dict(Digest=sha,Warnings=self.warnings)


def run(req):
    with Export(req['Zip']) as archive:
        if req['Mode']=='list':
            chats=[chat.summary() for chat in archive.chats()]
            if not chats:
                raise ValueError('В экспорте нет чатов с доступными сообщениями.')
            return dict(Digest=archive.digest,Chats=chats)
        if req['Mode']!='prepare' or not req.get('Keys'):
            raise ValueError('Выберите чаты для переноса.')
        if req['Digest']!=archive.digest:
            raise ValueError('ZIP изменился. Откройте его заново и повторите выбор.')
        point=Point(req['Point'])
        keys=set(req['Keys'])
        for chat in archive.chats(keys):
            point.add(archive,chat)
            keys.remove(chat.key)
        if keys or not point.index:
            raise ValueError('Выбранный чат не найден. Повторите выбор.')
        return point.complete()


if __name__=='__main__':
    try:
        print(json.dumps(run(json.load(sys.stdin.buffer))))
    except Exception as error:
        if isinstance(error,(zipfile.BadZipFile,EOFError,RuntimeError)):
            message='Не удалось прочитать ZIP. Скачайте экспорт заново и проверьте, что он не защищён паролем.'
        elif isinstance(error,(KeyError,AttributeError,TypeError,UnicodeError)):
            message='Не удалось разобрать сообщения. Выберите ZIP с экспортом ChatGPT.'
        else:
            message=str(error)
        print(json.dumps(message))
        sys.exit(1)
