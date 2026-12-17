"""Shared snapshot format, Mac selection policy and verified restore transactions."""
import datetime as dt
import getpass
import hashlib
import json
import os
from pathlib import Path
import platform
import re
import shutil
import stat
import tempfile
import time
import uuid
from contextlib import contextmanager

from library_mac import catalog, select, sources, contents, profile_files, write_json
import chat_versions
import chatgpt_import
import import_codex
import point_archive
from links import child, restore as create_links
from restore_archive import digest

VERSION = '7.1.16'
BASE = Path.home()/'Library'/'Application Support'/'Ai BackUp'
HOME = Path(os.environ.get('CODEX_HOME') or Path.home()/'.codex').expanduser().resolve()
DEFAULT_DEST = Path.home()/'Documents'/'Восстановленные проекты Codex'
BLOCK = 1024**2
KINDS = {'full':'Полное','differential':'Разностное','incremental':'Инкрементное'}


def now():
    return dt.datetime.now(dt.timezone.utc).isoformat().replace('+00:00','Z')


def local_date(value):
    return dt.datetime.fromisoformat(value).astimezone().strftime('%d.%m.%Y %H:%M')


def due(config, time):
    stamp = time.strftime('%Y-%m-%d')+' '+config.get('time','23:00')
    if not config.get('enabled') or time.strftime('%Y-%m-%d %H:%M') < stamp:
        return
    if config.get('slot')==stamp or config.get('since','')>=stamp:
        return
    if config.get('bydate'):
        return stamp if stamp[:10] in config.get('dates',[]) else None
    if time.weekday() in config.get('days',[]):
        return stamp


def safe(name):
    return re.sub(r'[\\/:*?"<>|\x00-\x1f]','_',name).strip(' .')[:60] or 'Mac'


def require_store(root):
    if not root or not Path(root).is_dir():
        raise ValueError('Хранилище недоступно. Проверьте подключение и путь к папке.')
    return Path(root).resolve()


def speed(root):
    folder = require_store(root)
    block = os.urandom(BLOCK)
    with tempfile.TemporaryFile(dir=folder) as test:
        a=time.perf_counter()
        for i in range(16):
            test.write(block)
        test.flush()
        os.fsync(test.fileno())
        b=time.perf_counter()
        test.seek(0)
        for i in range(16):
            if test.read(BLOCK)!=block:
                raise ValueError('Записанные и прочитанные данные не совпадают.')
        return 16/(b-a),16/(time.perf_counter()-b)


def manifest(root):
    for name in ('complete.json','manifest.json'):
        if (root/name).is_symlink():
            raise ValueError('Недопустимая ссылка в копии.')
    sha = json.loads((root/'complete.json').read_bytes())['ManifestSha256']
    raw = (root/'manifest.json').read_bytes()
    if hashlib.sha256(raw).hexdigest()!=sha:
        raise ValueError('Проверка состава копии не пройдена.')
    obj=json.loads(raw)
    if obj['Format'] not in (1,2):
        raise ValueError('Этот формат копии пока не поддерживается.')
    return obj,sha


def points(root, errors=None):
    records=[]
    def problem(exc):
        if errors is not None:errors.append(str(exc))
        else:raise exc
    for base,dirs,files in os.walk(require_store(root),followlinks=False,onerror=problem):
        dirs[:]=[d for d in dirs if not d.startswith(('.ai-part-', '.Trash','@Recycle','@Recently'))]
        if 'complete.json' not in files or 'manifest.json' not in files:
            continue
        dirs.clear()
        path=Path(base)
        try:
            data,sha=manifest(path)
            stamp=local_date(data['CreatedUtc'])
            data['Titles']=data.get('Titles') or data.get('ChatTitles') or ([data['Title']] if data.get('Title') else [])
            records.append(dict(path=path,sha=sha,stamp=stamp,**{k:data.get(k) for k in (
                'CreatedUtc','Computer','User','Kind','Format','Titles','Versions','Skipped','Bytes')}))
        except (ValueError,TypeError,KeyError,OSError) as exc:
            if errors is not None:errors.append(str(path)+' · '+str(exc))
    return sorted(records,key=lambda item:item['CreatedUtc'],reverse=True)


def checked(entry, root):
    f=Path(child(root,entry['Path']))
    if f.resolve()!=f or not f.is_file() or f.stat().st_size!=entry['Bytes'] or digest(f)!=entry['Sha256']:
        raise ValueError('Файл не прошёл проверку SHA-256: '+f.name)
    return f


def verify(root):
    data,_=manifest(root)
    if data['Format']==2:
        point_archive.run(dict(Root=str(root),Mode='verify'))
    else:
        for entry in data['Files']:checked(entry,root)


def versions(chats, paths, databases, store):
    rows=[]
    for c in chats:
        rows.append(dict(Id=c['Id'],Identity=c,Paths=[str(p) for p,owners in paths.items() if c['Id'] in owners]))
    return chat_versions.versions(dict(Chats=rows,Databases=databases,ExcludedChildren=[str(store)],
                                      Other=[str(p) for p,o in paths.items() if '@other' in o]))


def archive_copy(source,target,events):
    checksum=hashlib.sha256()
    if not stat.S_ISREG(source.lstat().st_mode):
        raise PermissionError('Файл недоступен: '+source.name)
    original=source.stat()
    target.parent.mkdir(parents=True,exist_ok=True)
    with source.open('rb') as src, target.open('xb') as dst:
        while block:=src.read(BLOCK):
            dst.write(block)
            checksum.update(block)
            events(len(block))
    after=source.stat()
    if (original.st_size,original.st_mtime_ns)!=(after.st_size,after.st_mtime_ns):
        raise OSError('Файл изменился во время копирования: '+source.name)
    shutil.copystat(source,target)
    return checksum.hexdigest()


def backup(home,store,choice,config,progress,scheduled=False):
    store=require_store(store)
    if store==home or home in store.parents:
        raise ValueError('Папка копий должна находиться вне профиля Codex.')
    machine=safe(platform.node())
    user=safe(getpass.getuser())
    folder=store/machine/'users'/user
    if folder.resolve()!=folder:
        raise ValueError('Папка копий не должна быть символической ссылкой.')
    kind=config.get('kind','full') if scheduled else 'full'
    zipped=not scheduled or config.get('zip',True)
    prior=points(folder) if scheduled and folder.exists() else []
    previous=next((x for x in prior if x['Kind']=='full' or kind=='incremental'),None) if kind!='full' else None
    if not previous:kind='full'
    progress('Ищем чаты и проекты',2)
    lib=catalog(home)
    chats,projects,lost=select(lib,choice)
    for project in projects:
        project['whole']=choice.get('all') or project['Id'] in choice.get('projects',[]) or any(
            s['Id'] in choice.get('spaces',[]) for s in project.get('Spaces',[]))
    extras=choice.get('extras',[])
    paths=sources(chats,projects,extras,home)
    for path in paths:
        if path==store or store in path.parents or path in store.parents:
            raise ValueError('Выберите хранилище вне копируемой папки.')
    skipped=[dict(ChatId=key,Reason='Не найден выбранный чат или проект',Path='') for key in lost]
    if not chats and not paths:
        raise ValueError('Не найдены выбранные чаты, проекты или файлы.')
    if lib.get('Issues'):skipped.append(dict(ChatId='',Reason='Замечаний при поиске: '+str(lib['Issues']),Path=''))
    fingerprints={}
    if scheduled and config.get('changed'):
        progress('Сверяем чаты и рабочие файлы',6)
        fingerprints=versions(chats,paths,lib['Databases'],store)
        pending=set(fingerprints)
        changed=set()
        for point in prior:
            saved=point.get('Versions') or {}
            matches=pending.intersection(saved)
            pending-=matches
            same={k for k in matches if saved[k] and saved[k]==fingerprints[k] and not point['Skipped']}
            if same:
                try:verify(point['path'])
                except Exception:same.clear()
            changed.update(matches-same)
            if not pending:break
        changed.update(pending)
        if not changed:return dict(status='Изменений нет',warnings=[e['Reason'] for e in skipped])
        chats,subset,_=select(lib,dict(chats=list(changed-{'@other'})))
        projects=[p for p in projects if p in subset or (p.get('whole') and '@other' in changed)]
        paths=sources(chats,projects,extras if '@other' in changed else [],home)
        fingerprints={k:v for k,v in fingerprints.items() if k in changed}
    titles=[c['Title'] for c in chats] or [p['Name'] for p in projects] or ['Файлы']
    stamp=now()
    key=dt.datetime.now(dt.timezone.utc).strftime('%Y%m%dT%H%M%SZ')+'_'+safe(titles[0])+'_'+uuid.uuid4().hex[:8]
    folder.mkdir(parents=True,exist_ok=True)
    target=folder/key
    with tempfile.TemporaryDirectory() as working, tempfile.TemporaryDirectory(dir=folder,prefix='.ai-part-') as tmp:
        # Publish one directory only after all payloads and the completion marker have been checked.
        temp=Path(tmp).resolve()
        pending=temp/'new'
        pending.mkdir()
        root=Path(working).resolve() if zipped else pending
        srcs=[]
        if chats or projects:
            profile_files(home,root/'codex',chats,projects,lib['Databases'])
            srcs.append(dict(Label='codex',Original=str(home),IsFile=False))
        plan={}
        total=0
        def issue(owners,p,e):
            for tid in owners:
                skipped.append(dict(ChatId=tid,Path=str(p),Reason=str(e)))
        for n,(p,owners) in enumerate(paths.items(),1):
            try:
                progress('Подсчёт объёма · '+p.name,9)
                rel=p.relative_to(home) if home in p.parents else None
                if rel is not None:base=root/'codex'/rel
                else:
                    label=f'work_{n:02}'
                    single=not p.is_dir() or p.is_symlink()
                    base=root/label/p.name if single else root/label
                    srcs.append(dict(Label=label,Original=str(p),IsFile=single))
                for path in contents(p,store,home):
                    location=base/path.relative_to(p)
                    try:
                        size=path.lstat().st_size if not path.is_dir() else 0
                        plan[path]=(location,owners)
                        total+=size
                    except OSError as e:issue(owners,path,e)
            except OSError as e:issue(owners,p,e)
        written=0
        def advance(n):
            nonlocal written
            written+=n
            progress(f'Скопировано {written/BLOCK:.1f} из {total/BLOCK:.1f} МБ',10+int(55*written/max(total,1)))
        links=[]
        sums={}
        for path,(dst,owners) in plan.items():
            try:
                if path.is_symlink():
                    link=path.resolve()
                    local=plan.get(link)
                    links.append(dict(Path=dst.relative_to(root).as_posix(),Target=local[0].relative_to(root).as_posix() if local else None,
                                      ExternalTarget=None if local else str(link),Directory=link.is_dir(),Kind='symlink'))
                elif path.is_dir():dst.mkdir(parents=True,exist_ok=True)
                else:sums[dst]=archive_copy(path,dst,advance)
            except InterruptedError:
                raise
            except (OSError,RuntimeError) as e:
                if isinstance(e,OSError) and e.errno in (28,30,122):raise
                if dst.is_file():dst.unlink()
                issue(owners,path,e)
        dirs=[]
        files=[]
        progress('Проверяем состав копии',68)
        for path in sorted(root.rglob('*')):
            rel=path.relative_to(root).as_posix()
            if path.is_dir():dirs.append(rel)
            else:files.append(dict(Path=rel,Bytes=path.stat().st_size,Sha256=sums.get(path) or digest(path)))
        if not files:raise ValueError('Нет доступных файлов для копирования.')
        m=dict(Format=2 if zipped else 1, Computer=machine,User=user,CreatedUtc=stamp,Kind=kind,Titles=titles,
               Files=files,Directories=dirs,Bytes=sum(e['Bytes'] for e in files),Links=links,Sources=srcs,
               Skipped=skipped,Versions=fingerprints)
        write_json(root/'manifest.json',m)
        if chats:
            restored=import_codex.run(dict(Root=str(root),Hash=digest(root/'manifest.json'),Mode='list',Home=str(home)))
            visible={c['Id'] for c in restored['Chats'] if not c.get('MetadataOnly')}
            for c in chats:
                if c['Id'] not in visible:issue([c['Id']],c.get('MissingRollout',''),'История чата не найдена в копии')
            if not visible:raise ValueError('В копии нет доступной истории выбранных чатов. Проверьте профиль и права чтения.')
        if zipped:
            progress('Сжимаем файлы и сверяем SHA-256',75)
            m['ArchiveBytes']=point_archive.run(dict(Root=str(root),Target=str(pending),Mode='pack',
                Previous=str(previous['path']) if previous and previous['Format']==2 else None))
        elif previous and previous['Format']==1:
            old,_=manifest(previous['path'])
            same={e['Path']:e for e in old['Files']}
            for entry in files:
                if entry==same.get(entry['Path']):
                    link=pending/'.reuse'
                    try:
                        os.link(checked(entry,previous['path']),link)
                        os.replace(link,child(pending,entry['Path']))
                    except (OSError,ValueError):link.unlink(missing_ok=True)
        write_json(pending/'manifest.json',m)
        write_json(pending/'complete.json',dict(ManifestSha256=digest(pending/'manifest.json'),CompletedUtc=now()))
        progress('Проверяем сохранённую копию',90)
        verify(pending)
        progress('Завершаем копирование',99)
        pending.rename(target)
    names={c['Id']:c['Title'] for c in chats}
    return dict(status='Скопировано с замечаниями' if skipped else 'Скопировано без ошибок',
        titles=titles,folder=str(target),size=m['Bytes'],archive=m.get('ArchiveBytes'),kind=kind,
        warnings=[names.get(e['ChatId'],'Источник')+' · '+e['Reason']+' '+e['Path'] for e in skipped])


@contextmanager
def stage(point, progress):
    root=point['path'].resolve()
    data,sha=manifest(root)
    if point['sha']!=sha:raise ValueError('Копия изменилась. Выберите её ещё раз.')
    progress('Проверяем SHA-256 и готовим файлы',12)
    with tempfile.TemporaryDirectory() as temp:
        dest=Path(temp).resolve()
        if data['Format']==2:
            point_archive.run(dict(Root=str(root),Mode='unpack',Target=str(dest)))
        else:
            for d in data['Directories']:Path(child(dest,d)).mkdir(parents=True,exist_ok=True)
            for entry in data['Files']:
                src=checked(entry,root)
                path=Path(child(dest,entry['Path']))
                path.parent.mkdir(parents=True,exist_ok=True)
                with src.open('rb') as f, path.open('xb') as out:shutil.copyfileobj(f,out,BLOCK)
                checked(entry,dest)
        raw=(root/'manifest.json').read_bytes()
        if hashlib.sha256(raw).hexdigest()!=sha:raise ValueError('Копия изменилась.')
        (dest/'manifest.json').write_bytes(raw)
        yield dest, data


def apply(root, home, parent, storage, key, decide, progress):
    req=dict(Mode='apply',Root=str(root),Hash=digest(root/'manifest.json'),Home=str(home),
             Parent=str(parent),Storage=str(storage),Kind='selection' if key else 'all',Key=key,Decisions={})
    progress('Проверяем историю и файлы проекта',57)
    for _ in range(3):
        result=import_codex.run(req)
        if 'Conflicts' not in result:
            return dict(status='Восстановлено' if result.get('Chats') else 'Пропущено',result=result,
                        folder=result.get('Folder',''),warnings=result.get('MissingAttachments') or [])
        for conflict in result['Conflicts']:
            choice=decide(conflict)
            if choice is None:raise InterruptedError('Восстановление отменено')
            req['Decisions'][conflict['Id']]=dict(Token=conflict['Token'],Duplicate=bool(choice))
    raise ValueError('Профиль изменяется. Закройте Codex и повторите восстановление.')


def transfer(zipfile, sha, keys, home, parent, decide, progress):
    with tempfile.TemporaryDirectory() as tmp:
        root=Path(tmp).resolve()/'point'
        progress('Готовим чаты ChatGPT',10)
        catalog=chatgpt_import.run(dict(Zip=str(zipfile),Digest=sha,Keys=keys,Point=str(root),Mode='prepare'))
        result=apply(root,home,parent,root,None,decide,progress)
        result['warnings']+=catalog['Warnings']
        if result.get('result',{}).get('Chats'):
            result['status']='Перенесено из ChatGPT' if not result['warnings'] else 'Перенесено с замечаниями'
        return result


def extract(point, parent, external, progress):
    with stage(point,progress) as (source, data):
        child_dir=Path(tempfile.mkdtemp(prefix='Восстановлено ',dir=parent))
        try:
            for p in source.iterdir():
                if p.name!='manifest.json':shutil.copytree(p,child_dir/p.name)
            for entry in data['Files']:checked(entry,child_dir)
            create_links(dict(Root=str(child_dir),Items=data.get('Links') or [],External=external))
        except Exception:
            shutil.rmtree(child_dir)
            raise
        return dict(status='Файлы извлечены',folder=str(child_dir),warnings=[])
