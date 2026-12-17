import datetime
import hashlib
import json
import os
if os.name == 'nt':
    import msvcrt
else:
    import fcntl
import shutil
import sqlite3
import sys
import tempfile
import time
import uuid
from pathlib import Path

from restore_archive import Snapshot, digest, under
from restore_images import MessageScope, checked_images
from links import clean, io_path, real_path
from restore_files import Files
from restore_records import Records
from restore_sidebar import Sidebar
from rollouts import open_rollout
from restore_conflicts import HistoryRows, history_sum, inspect_chats


def json_bytes(value):
    return json.dumps(value,ensure_ascii=False,separators=(',',':')).encode('utf-8')


def safe_target(root,relative):
    from links import child
    p=Path(child(str(root),relative))
    if p.resolve()!=p:
        raise ValueError('Путь назначения проходит через ссылку: '+p.name)
    return p


def replace_file(path,data):
    with tempfile.NamedTemporaryFile(dir=path.parent,delete=False) as f:
        tmp=Path(f.name)
        try:
            f.write(data)
            f.flush()
            os.fsync(f.fileno())
        except BaseException:
            f.close()
            tmp.unlink(missing_ok=True)
            raise
    try:os.replace(tmp,path)
    finally:tmp.unlink(missing_ok=True)


def recover_pending(home,pending,db):
    manifest=pending/'pending.json'
    if manifest.is_file():
        job=json.loads(manifest.read_bytes())
        if not db.execute('SELECT 1 FROM completed WHERE id=?',(job['id'],)).fetchone():
            for name,after,before in job['files']:
                if name not in ('.codex-global-state.json','session_index.jsonl') and not name.startswith(('sessions/','archived_sessions/')):
                    raise ValueError('Неверный путь в журнале восстановления.')
                dst=safe_target(home,name)
                current=digest(dst) if dst.is_file() else None
                if current==before:continue
                if current!=after:
                    raise ValueError('После прерывания восстановления файл изменился: '+str(dst)+'. Сохранена исходная версия в '+str(pending))
                if before is None:dst.unlink()
                else:
                    prior=pending/(dst.name+'.prior')
                    if digest(prior)!=before:raise ValueError('Повреждён журнал восстановления.')
                    replace_file(dst,prior.read_bytes())
    if pending.exists():shutil.rmtree(pending)


def merge_global(previous,chats,projects,ids,files,sidebar,desktop=None):
    saved=sidebar.saved
    obj=json.loads(previous) if previous is not None else {}
    now=int(datetime.datetime.now().timestamp()*1000)
    for key,p in projects.items():
        if key in sidebar.reused_projects:continue
        front=sidebar.ui_key(key)
        new=ids[front]
        base=dict((saved.get('local-projects') or {}).get(front) or {})
        roots=[files.mapped(v) for v in p['Roots']]
        base.update(id=new,name=p['Name'],rootPaths=roots)
        base.setdefault('updatedAt',now)
        base.setdefault('createdAt',now)
        obj.setdefault('local-projects',{})[new]=base
        obj.setdefault('project-order',[]).append(new)
    for tid,c in chats.items():
        new=ids[tid]
        if c['Project'] in projects:
            key=sidebar.ui_key(c['Project'])
            obj.setdefault('thread-project-assignments',{})[new]={'projectKind':'local','projectId':ids[key]}
        elif tid in (saved.get('projectless-thread-ids') or []):
            obj.setdefault('projectless-thread-ids',[]).append(new)
        if c['Pinned']:obj.setdefault('pinned-thread-ids',[]).append(new)
        for key,mapping in saved.items():
            if isinstance(mapping,dict) and tid in mapping and any(k in key.split(':') for k in
                    ('thread-workspace-root-hints','thread-writable-roots','thread-projectless-output-directories')):
                value=mapping[tid]
                def restored_root(path):
                    cwd=c.get('CurrentCwd')
                    if (cwd and isinstance(path,str) and Path(clean(path)) in Path(clean(cwd)).parents
                            and not files.snap.saved(path) and 'thread-projectless-output-directories' not in key.split(':')):
                        return files.working_directory(cwd,c)
                    return files.mapped(path)
                obj.setdefault(key,{})[new]=[restored_root(p) for p in value] if isinstance(value,list) else restored_root(value)
    sidebar.finish(obj,ids,files)
    if desktop is not None:
        import sidebar_spaces
        sidebar_spaces.merge_live(desktop,obj,sidebar,ids)
    return json_bytes(obj)


def write_database_rollout(target,head,tid,chat,snap,ids,files):
    # The sidebar enumerator reads the source rollout for the first user event.
    # The full item/turn tables (including tool activity) are merged independently.
    with target.open('xb') as out:
        def emit(kind,payload,stamp):
            out.write(json_bytes({'timestamp':stamp,'type':kind,'payload':payload})+b'\n')
        emit('session_meta',head,head['timestamp'])
        for filename in chat['History']:
            db=snap.connect(Path(filename));db.row_factory=sqlite3.Row
            try:
                tables={r[0] for r in db.execute("select name from sqlite_master where type='table'")}
                if not {'thread_items','thread_turns'}<=tables:continue
                for turn in db.execute('select * from thread_turns where thread_id=? order by rollout_ordinal',(tid,)):
                    stamp=head['timestamp']
                    emit('event_msg',{'type':'task_started','turn_id':turn['turn_id']},stamp)
                    last=None
                    for row in db.execute('select item_json,created_at_ms from thread_items where thread_id=? and turn_id=? order by rollout_ordinal',(tid,turn['turn_id'])):
                        item=files.structured(json.loads(row[0]),ids,tid=tid,scopes=(turn['turn_id'],))
                        if row[1]:
                            stamp=datetime.datetime.fromtimestamp(row[1]/1000,datetime.timezone.utc).isoformat().replace('+00:00','Z')
                        if item.get('type')=='userMessage':
                            message='\n'.join(c['text'] for c in item['content'] if c.get('type')=='text')
                            emit('response_item',{'type':'message','role':'user','content':[{'type':'input_text','text':message}]},stamp)
                            emit('event_msg',{'type':'user_message','message':message,'images':[],'local_images':[],'text_elements':[]},stamp)
                        elif item.get('type')=='agentMessage':
                            last=item['text']
                            emit('response_item',{'type':'message','role':'assistant','content':[{'type':'output_text','text':last}]},stamp)
                            emit('event_msg',{'type':'agent_message','message':last},stamp)
                    if turn['status']=='completed':emit('event_msg',{'type':'task_complete','turn_id':turn['turn_id'],'last_agent_message':last},stamp)
            finally:db.close()


def prepare_rollouts(home,pending,snap,chats,ids,files,report):
    now=datetime.datetime.now(datetime.timezone.utc)
    folder=Path('sessions')/now.strftime('%Y/%m/%d')
    targets,offsets,metadata,staged={},{},{},{}
    for number,(tid,c) in enumerate(chats.items(),1):
        chat_count='Чат '+str(number)+' из '+str(len(chats))
        report('Читаем историю чатов',Detail=chat_count)
        archived=c['Archived']
        relative=(Path('archived_sessions') if archived else folder)/('rollout-'+now.strftime('%Y-%m-%dT%H-%M-%S')+'-'+ids[tid]+'.jsonl')
        dst=targets[tid]=safe_target(home,relative.as_posix())
        sources=[snap.check(Path(p)) for p in c['Files']]
        if not sources:
            # Paginated Codex history also needs a session header for discovery and lineage.
            # The turns and items themselves are imported verbatim from the history database.
            row={}
            for dbfile in c['Metadata']:
                db=snap.connect(Path(dbfile));db.row_factory=sqlite3.Row
                try:
                    found=db.execute('select * from threads where id=?',(tid,)).fetchone()
                    if found:row=dict(found);break
                finally:db.close()
            created=datetime.datetime.fromtimestamp(row.get('created_at') or c['Updated'] or now.timestamp(),datetime.timezone.utc)
            source=row.get('source') or 'cli'
            if source.startswith('{'):source=json.loads(source)
            cwd=row.get('cwd') or str(files.workspace)
            head=metadata[tid]=dict(id=ids[tid],session_id=ids[tid],timestamp=created.isoformat().replace('+00:00','Z'),
                cwd=files.working_directory(cwd,c),originator=row.get('originator') or 'codex_cli_rs',cli_version=row.get('cli_version') or '',
                model_provider=row.get('model_provider') or 'openai',source=source,history_mode='paginated')
            staged[relative.as_posix()]=temp=pending/(ids[tid]+'.jsonl')
            write_database_rollout(temp,head,tid,c,snap,ids,files)
            continue
        # Some older points contain the same rollout both before and after archival.
        sources.sort(key=lambda p:p.suffix=='.zst')
        if len({snap.entries[p]['Sha256'] for p in sources})>1:
            hashes=set()
            for p in sources:
                with open_rollout(p) as stream:hashes.add(hashlib.file_digest(stream,'sha256').digest())
            if len(hashes)>1:
                raise ValueError('В копии две разные версии истории «'+c['Title']+'». Выберите другую точку или извлеките обе версии в папку.')
        staged[relative.as_posix()]=temp=pending/(ids[tid]+'.jsonl')
        starts,deltas=[0],[0]
        read=0
        # A fork can contain its parent's original header after its own header.
        allowed_headers={tid}
        image_scope=MessageScope()
        with open_rollout(sources[0]) as src,temp.open('xb') as out:
            for line_number,raw in enumerate(src,1):
                if line_number%64==0:report('Читаем историю чатов',Detail=chat_count+' · записей: '+str(line_number))
                record=json.loads(raw)
                updated=files.structured(record,ids,tid=tid,scopes=image_scope.advance(record))
                if record.get('type')=='session_meta':
                    original=record['payload']
                    if original.get('id') not in allowed_headers:
                        raise ValueError('Идентификатор в файле истории не совпал с выбранным чатом «'+c['Title']+'».')
                    parent=original.get('forked_from_id')
                    if isinstance(parent,str) and parent:allowed_headers.add(parent)
                    if original['id']==tid:
                        meta=metadata[tid]=updated['payload']
                        if c.get('HistoricalCwds') and c.get('CurrentCwd'):
                            meta['cwd']=files.working_directory(c['CurrentCwd'],c)
                out.write(raw if record==updated else json_bytes(updated)+b'\n')
                read+=len(raw)
                delta=out.tell()-read
                if delta!=deltas[-1]:
                    starts.append(read)
                    deltas.append(delta)
        if tid not in metadata:raise ValueError('В файле истории нет заголовка чата «'+c['Title']+'».')
        offsets[tid]=starts,deltas
    return targets,offsets,metadata,staged


def restore_reporter(enabled):
    last_phase=None
    next_update=0
    counters={}
    def report(phase,**values):
        nonlocal last_phase,next_update
        if not enabled:return
        if phase!=last_phase:counters.pop('Detail',None)
        counters.update(values)
        now=time.monotonic()
        if phase==last_phase and now<next_update:return
        print('P '+json.dumps(dict(counters,Phase=phase),ensure_ascii=True),file=sys.stderr,flush=True)
        last_phase=phase
        next_update=now+.2
    return report


def apply(snap,req,report):
    home=Path(req['Home']).resolve()
    parent=Path(real_path(req['Parent']))
    storage=Path(req['Storage']).resolve()
    if under(parent,home) or under(parent,storage):
        raise ValueError('Выберите папку для файлов проекта вне профиля Codex и хранилища.')
    if not home.is_dir():raise ValueError('Сначала откройте Codex на этом компьютере и закройте его.')
    whole=req['Kind']=='all'
    if whole and snap.issues:raise ValueError('Не удалось прочитать часть каталога Codex. Выберите другую точку или извлеките файлы для проверки.')
    report('Определяем состав восстановления')
    sidebar=Sidebar(snap,home)
    if whole and sidebar.excluded_chats:
        if not sidebar.chats:raise ValueError('В этой точке нет полностью скопированных чатов. Доступные файлы можно извлечь отдельно.')
        sidebar.restrict('selection',{'Chats':list(sidebar.chats)})
        whole=False
    elif not whole:sidebar.restrict(req['Kind'],req['Key'])
    chats,projects=sidebar.chats,sidebar.projects
    restore_key=req['Hash']
    if not whole:
        selection=json_bytes([sorted(chats),sorted(projects)])
        restore_key+='/'+hashlib.sha256(selection).hexdigest()
    if whole and not (projects or chats or sidebar.index):raise ValueError('В этой копии нет сохранённых чатов или проектов Codex.')
    internal=safe_target(home,'.ai-backup-transfers')
    internal.mkdir(exist_ok=True)
    lock=safe_target(internal,'operation.lock')
    with lock.open('a+b') as guard:
        guard.seek(0)
        try:
            if os.name == 'nt':
                msvcrt.locking(guard.fileno(),msvcrt.LK_NBLCK,1)
            else:
                fcntl.flock(guard, fcntl.LOCK_EX | fcntl.LOCK_NB)
        except OSError:raise ValueError('На этом ПК уже идёт восстановление.')
        db=sqlite3.connect(safe_target(internal,'imports.sqlite'),isolation_level=None,timeout=4)
        records=None
        workspace=None
        pending=safe_target(internal,'pending')
        committed=False
        try:
            db.execute('PRAGMA synchronous=FULL')
            db.execute('PRAGMA foreign_keys=ON')
            db.execute('CREATE TABLE IF NOT EXISTS completed(id TEXT PRIMARY KEY)')
            recover_pending(home,pending,db)
            db.execute('CREATE TABLE IF NOT EXISTS full_restores(point TEXT PRIMARY KEY,result TEXT NOT NULL)')
            source_sums,conflicts=inspect_chats(snap,home,chats,db,report)
            decisions=req.get('Decisions') or {}
            unresolved=[c for c in conflicts if decisions.get(c['Id'],{}).get('Token')!=c['Token']
                        or type(decisions[c['Id']].get('Duplicate')) is not bool]
            if unresolved:return {'Conflicts':unresolved}
            skipped={c['Id'] for c in conflicts if not decisions[c['Id']]['Duplicate']}
            duplicated={c['Id'] for c in conflicts}-skipped
            summary={'Skipped':len(skipped),'Duplicates':len(duplicated),'CheckedChats':len(chats),
                     'DecisionsLog':[('Пропущен · ' if c['Id'] in skipped else 'Дубликат · ')+c['Title']+' · '+
                                     ('только метаданные' if not c['HasHistory'] else 'история подтверждена по SHA-256' if c['Match']
                                      else 'местная история не читается' if c['Unreadable'] else 'SHA-256 различается') for c in conflicts]}
            if skipped:
                sidebar.excluded_chats.update(skipped)
                sidebar.chats=chats={k:c for k,c in chats.items() if k not in skipped}
                if not chats:return dict(summary,Chats=0,Projects=0,Ids={})
                sidebar.keep_populated_projects()
                projects=sidebar.projects
                needed={c['Project'] for c in chats.values()}
                sidebar.file_projects={k:p for k,p in sidebar.file_projects.items() if k in needed}
                sidebar.index=[r for r in sidebar.index if r.get('id') not in skipped]
            for tid in duplicated:
                c=chats[tid]
                c['DuplicateTitle']=c['Title']=c['Title'].removesuffix(' (дубликат)')+' (дубликат)'
            previous={}
            for name in ('.codex-global-state.json','session_index.jsonl'):
                live=safe_target(home,name)
                previous[name]=live.read_bytes() if live.exists() else None
            ids=sidebar.identifiers(previous['.codex-global-state.json'])
            sidebar.reuse_restored_projects(previous['.codex-global-state.json'],db,ids)
            for tid in duplicated:ids[tid]=str(uuid.uuid4())
            pending.mkdir()
            Path(io_path(parent)).mkdir(parents=True,exist_ok=True)
            workspace=Path(clean(tempfile.mkdtemp(prefix='Codex — восстановлено ',dir=io_path(parent))))
            files=Files(snap,workspace,chats,sidebar.file_projects)
            report('Восстанавливаем историю и вложения')
            files.recover_chat_images(chats)
            targets,offsets,headers,staged=prepare_rollouts(home,pending,snap,chats,ids,files,report)
            for tid,path in targets.items():
                temp=staged.get(path.relative_to(home).as_posix())
                if temp and chats[tid]['Updated']>0:os.utime(temp,(chats[tid]['Updated'],)*2)
            if chats or projects:
                report('Открываем базы Codex')
                records=Records(db,snap,home,chats,projects,ids,files,targets,offsets,whole)
                records.reused_projects=sidebar.reused_projects
                records.attach()
            import sidebar_spaces
            desktop=sidebar_spaces.attach_live(db,home,sidebar.saved)
            db.execute('BEGIN IMMEDIATE')
            db.execute('PRAGMA defer_foreign_keys=ON')
            if records:
                selected_spaces=sidebar.selected_spaces()
                if selected_spaces:
                    prior_state=json.loads(previous['.codex-global-state.json'] or b'{}')
                    if desktop:
                        sidebar_spaces.read_attached(db,prior_state,selected_spaces)
                    records.sidebar_sections={s['hostSectionIds']['local'] for _,_,layout in sidebar_spaces.layouts(selected_spaces)
                                              for s in sidebar_spaces.sections(layout) if (s.get('hostSectionIds') or {}).get('local')}
                    records.existing_sections=dict(sidebar_spaces.existing_hosts(prior_state,selected_spaces))
                report('Возвращаем чаты в проекты')
                if projects:records.order_projects()
                records.merge(report)
                records.register_legacy(headers)
            files.materialize(report)
            omissions=files.restore_omissions()
            report('Сохраняем изменения в профиле')
            new_global=merge_global(previous['.codex-global-state.json'],chats,projects,ids,files,sidebar,db if desktop else None)
            old_index=previous['session_index.jsonl'] or b''
            rows=sidebar.index_rows(ids)
            additions=b''.join(json_bytes(row)+b'\n' for row in rows)
            new_index=old_index+(b'\n' if old_index and not old_index.endswith(b'\n') else b'')+additions
            for name,data in [('.codex-global-state.json',new_global),('session_index.jsonl',new_index)]:
                p=pending/(name+'.new')
                p.write_bytes(data)
                staged[name]=p
            nonce=uuid.uuid4().hex
            journal=[]
            for name,src in staged.items():
                dst=safe_target(home,name)
                prior=None
                if dst.exists():
                    if name.startswith(('sessions/','archived_sessions/')):raise FileExistsError(str(dst))
                    copy=pending/(dst.name+'.prior')
                    saved=previous.get(name)
                    if saved is None or digest(dst)!=hashlib.sha256(saved).hexdigest():
                        raise ValueError('Профиль изменился. Закройте Codex и повторите восстановление.')
                    replace_file(copy,saved)
                    prior=hashlib.sha256(saved).hexdigest()
                elif previous.get(name) is not None:
                    raise ValueError('Профиль изменился. Закройте Codex и повторите восстановление.')
                journal.append([name,digest(src),prior])
            replace_file(pending/'pending.json',json_bytes({'id':nonce,'files':journal}))
            for name,after,before in journal:
                src=staged[name]
                dst=safe_target(home,name)
                if (digest(dst) if dst.exists() else None)!=before:
                    raise ValueError('Профиль изменился во время восстановления: '+name)
                dst.parent.mkdir(parents=True,exist_ok=True)
                os.replace(src,dst)
            history=HistoryRows(db,'history') if records and 'history' in records.targets else None
            expected={name:after for name,after,_ in journal}
            for tid,dst in targets.items():
                actual=digest(dst)
                if actual!=expected[dst.relative_to(home).as_posix()]:
                    raise ValueError('Не совпала контрольная сумма восстановленной переписки «'+chats[tid]['Title']+'».')
                live_sha=history_sum([actual],[history.checksum(ids[tid])] if history else [])
                db.execute('INSERT OR REPLACE INTO restored_chats VALUES(?,?,?,?)',(tid,ids[tid],source_sums[tid],live_sha))
            db.execute('INSERT INTO completed VALUES (?)',(nonce,))
            result={'Folder':str(workspace),'Chats':len(chats),'Projects':len(projects),'Missing':len(files.missing),'MissingAttachments':omissions,'Ids':ids,
                    'VerifiedFiles':files.verified_files,'EmbeddedImages':files.images.written,
                    'MetadataOnly':sum(c['MetadataOnly'] for c in chats.values())}
            if whole:
                result['MetadataOnly']+=len({r['id'] for r in sidebar.index if r.get('id') not in chats and r.get('id')})
            result.update(summary)
            db.execute('INSERT OR IGNORE INTO full_restores VALUES (?,?)',(restore_key,json.dumps(result)))
            db.commit()
            committed=True
            return result
        finally:
            try:
                if db.in_transaction:db.rollback()
                recover_pending(home,pending,db)
                if records:records.reset_modes()
            finally:
                db.close()
                if workspace and not committed:shutil.rmtree(io_path(workspace),ignore_errors=True)


def audit_backup(snap,req):
    if snap.issues:raise ValueError('Не удалось прочитать сохранённый каталог Codex.')
    sidebar=Sidebar(snap,snap.profile,include_incomplete=True)
    material=Files.thread_material(snap,sidebar.chats.keys())
    report=restore_reporter(req.get('Progress'))
    names=req.get('Names') or {}
    skipped=[]
    def missing(chats,projects):
        files=Files(snap,snap.root,chats,projects,audit=True,material=material)
        # Traversing dependencies can discover missing targets. Without edges the
        # workspace and attachment checks in Files already cover required paths.
        sources=files.selected_sources() if snap.links or snap.manifest.get('Dependencies') else set()
        if files.missing:
            roots={Path(clean(p)) for project in projects.values() for p in project['Roots']}
            files.missing.difference_update(checked_images(chats,files.missing-roots,snap.check))
        for path,link in snap.links.items():
            if any(base in sources for base in (path,*path.parents)) and (
                    not link.get('Target') or not snap.original(snap.root/link['Target'])):
                files.missing.add(snap.original(path) or path.relative_to(snap.root))
        return files.missing
    resolved=[]
    flagged={}
    for s in snap.manifest.get('Skipped') or []:
        if s.get('ChatId'):flagged.setdefault(s['ChatId'],[]).append(s)
    broken=set()
    for tid,issues in flagged.items():
        chat=sidebar.chats.get(tid)
        paths={Path(clean(s['Path'])) for s in issues if s.get('Path') and Path(s['Path']).suffix.lower() in ('.png','.jpg','.jpeg')}
        recovered=checked_images({tid:chat},paths,snap.check) if chat and paths else {}
        for issue in issues:
            if issue.get('Path') and Path(clean(issue['Path'])) in recovered:resolved.append(issue)
            else:broken.add(tid)
    for tid in names.keys()-sidebar.chats.keys()-broken:
        skipped.append(dict(ChatId=tid,ChatTitle=names[tid],Path='',Reason='История чата не найдена в копии'))
        broken.add(tid)
    chats=sidebar.chats
    project_ids={c['Project'] for c in chats.values()}
    projects={k:p for k,p in sidebar.file_projects.items() if k in project_ids}
    if missing(chats,projects):
        for i,(tid,c) in enumerate(chats.items()):
            report('Проверяем состав чатов',Detail='Проверено чатов: '+str(i)+' из '+str(len(chats)))
            project=c['Project']
            for path in sorted(missing({tid:c},{project:projects[project]} if project in projects else {})):
                skipped.append(dict(ChatId=tid,ChatTitle=c['Title'],Path=str(path),Reason='Источник отсутствует в копии'))
                broken.add(tid)
    order=dict.fromkeys([*(req.get('Preferred') or []),*chats])
    return dict(Skipped=skipped,Resolved=resolved,Titles=[chats[k]['Title'] for k in order if k in chats and k not in broken],
                SavedTitles=[chats[k]['Title'] for k in order if k in chats and not chats[k].get('MissingRollout')
                             and not chats[k]['MetadataOnly'] and (chats[k]['Files'] or chats[k]['History'])])


def run(req):
    report=restore_reporter(req.get('Progress'))
    report('Читаем каталог резервной копии')
    snap=Snapshot(req['Root'],req['Hash'],req.get('ArchiveRoot'))
    if req['Mode']=='apply':
        for path in snap.dbfiles:snap.check(path)
    snap.read_catalog()
    if req['Mode']=='audit_backup':return audit_backup(snap,req)
    if req['Mode']=='audit':
        if snap.issues:raise ValueError('Не удалось прочитать часть сохранённых данных Codex. Проверьте источники перед повторным копированием.')
        sidebar=Sidebar(snap,snap.profile)
        files=Files(snap,snap.root,sidebar.chats,sidebar.file_projects)
        selected=files.selected_sources()
        if files.missing:
            roots={Path(clean(p)) for project in sidebar.file_projects.values() for p in project['Roots']}
            files.missing.difference_update(checked_images(sidebar.chats,files.missing-roots,snap.check))
        for path,link in snap.links.items():
            if not any(base in selected for base in (path,*path.parents)):continue
            if not link.get('Target') or not snap.original(snap.root/link['Target']):
                files.missing.add(snap.original(path) or path.relative_to(snap.root))
        if files.missing:
            raise ValueError('В состав копии не попали необходимые пути. Откройте «Что копировать» и проверьте их доступность:\n'+files.missing_paths())
        preferred=req.get('Preferred') or []
        if any(k not in sidebar.chats for k in preferred):
            raise ValueError('Выбранный чат отсутствует в сохранённом каталоге Codex. Повторите поиск чатов.')
        order=list(dict.fromkeys([*preferred,*sidebar.chats]))
        return [sidebar.chats[k]['Title'] for k in order if k in sidebar.chats and sidebar.chats[k]['Title']]
    if req['Mode']=='list':
        sidebar=Sidebar(snap,Path(req['Home']))
        return {'Projects':list(sidebar.projects.values()),'Chats':list(sidebar.chats.values()),'Issues':snap.issues}
    if req['Mode']=='apply':
        return apply(snap,req,report)
    raise ValueError('Неизвестная операция восстановления.')


if __name__=='__main__':
    try:
        print(json.dumps(run(json.load(sys.stdin.buffer)),ensure_ascii=True))
    except Exception as exc:
        print(json.dumps(str(exc),ensure_ascii=True))
        sys.exit(1)
