"""Insert scoped rows into existing Codex schemas. The caller owns the transaction."""
import bisect
import datetime
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import time
import tempfile
import tomllib
import uuid

from restore_archive import readonly
from links import clean
from chat_versions import add


def database_home(home):
    configured=os.environ.get('CODEX_SQLITE_HOME')
    if not configured and (home/'config.toml').exists():
        configured=tomllib.loads((home/'config.toml').read_text(encoding='utf-8-sig')).get('sqlite_home')
    return Path(os.path.expandvars(os.path.expanduser(configured))) if configured else home


def ident(name):
    return '"'+name.replace('"','""')+'"'


def initialize_history(snap,source,target):
    # Codex initializes this database lazily. Seed a new database using the
    # bundled empty schema, never by installing SQL definitions from a backup.
    with tempfile.NamedTemporaryFile(dir=target.parent,delete=False) as file:
        staged=Path(file.name)
    try:
        original=snap.connect(source)
        try:
            db=sqlite3.connect(staged)
            try:
                db.executescript(Path(__file__).with_name('history-template.sql').read_text(encoding='utf-8'))
                query='SELECT version,checksum FROM _sqlx_migrations WHERE success=1 ORDER BY version'
                expected=list(db.execute(query))
                archived=list(original.execute(query))
                if not archived or archived!=expected[:len(archived)]:
                    raise ValueError('Версия базы истории не поддерживается. Откройте Codex для её инициализации.')
                db.commit()
            finally:db.close()
        finally:
            original.close()
        os.rename(staged,target)
    finally:
        staged.unlink(missing_ok=True)


class Records:
    def __init__(self,db,snap,home,chats,projects,ids,files,rollouts,offsets,whole=False):
        self.db=db
        self.snap=snap
        self.home=home
        self.chats=chats
        self.projects=projects
        self.ids=ids
        self.files=files
        self.rollouts=rollouts
        self.offsets=offsets
        self.now=int(time.time()*1000)
        self.targets={}
        self.old_modes={}
        self.registered=set()
        self.whole=whole
        self.project_positions={}
        self.reused_projects=set()
        self.sidebar_sections=set()
        self.existing_sections={}

    def order_projects(self):
        if not self.db.execute("SELECT 1 FROM state.sqlite_master WHERE type='table' AND name='projects'").fetchone():return
        if not any(r[1]=='position' for r in self.db.execute('PRAGMA state.table_info(projects)')):return
        first=self.db.execute('SELECT coalesce(max(position)+1,0) FROM state.projects').fetchone()[0]
        self.project_positions={k:first+n for n,k in enumerate(self.projects)}

    def attach(self):
        # The on-disk main DB and attached DBs use SQLite's multi-file commit journal.
        base=database_home(self.home)
        relevant={Path(p) for c in self.chats.values() for p in c['Metadata']+c['History']}
        if self.chats:relevant.update(p for p in self.snap.dbfiles if p.name.startswith('thread_history_'))
        if self.projects:
            relevant.update(p for p in self.snap.dbfiles if p.name.startswith('state_'))
        for src in sorted(relevant):
            family='history' if src.name.startswith('thread_history_') else 'state'
            if family in self.targets:
                raise ValueError('В копии несколько версий базы '+src.name+'. Для этой точки доступно извлечение в папку.')
            dest=base/src.name
            if not dest.is_file():
                pattern='thread_history_*.sqlite' if family=='history' else 'state_*.sqlite'
                available=list(base.glob(pattern))
                if not available and family=='history' and src.name=='thread_history_1.sqlite':
                    initialize_history(self.snap,src,dest)
                elif len(available)!=1:
                    raise ValueError('Откройте Codex один раз, затем закройте его. Нужна база '+src.name+'.')
                else:dest=available[0]
            self.db.execute('ATTACH DATABASE ? AS '+family,(str(dest),))
            previous=self.db.execute('PRAGMA '+family+'.journal_mode').fetchone()[0]
            self.old_modes[family]=previous
            if self.db.execute('PRAGMA '+family+'.journal_mode=DELETE').fetchone()[0]!='delete':
                raise ValueError('Закройте Codex для записи в профиль.')
            self.db.execute('PRAGMA '+family+'.synchronous=FULL')
            self.targets[family]=src
        if (self.chats or self.projects) and 'state' not in self.targets:
            states=sorted(base.glob('state_*.sqlite'))
            if len(states)!=1:raise ValueError('Откройте и закройте Codex для создания базы списка чатов.')
            self.db.execute('ATTACH DATABASE ? AS state',(str(states[0]),))
            self.old_modes['state']=self.db.execute('PRAGMA state.journal_mode').fetchone()[0]
            if self.db.execute('PRAGMA state.journal_mode=DELETE').fetchone()[0]!='delete':
                raise ValueError('Закройте Codex для записи в профиль.')
            self.db.execute('PRAGMA state.synchronous=FULL')

    def ensure_projects(self):
        columns={r[1] for r in self.db.execute('PRAGMA state.table_info(projects)')}
        if not columns:return
        for position,(key,project) in enumerate(self.projects.items()):
            new=self.ids[key]
            if key in self.reused_projects and self.db.execute('SELECT 1 FROM state.projects WHERE id=?',(new,)).fetchone():continue
            if not self.db.execute('SELECT 1 FROM state.projects WHERE id=?',(new,)).fetchone():
                fields={'id':new,'name':project['Name'],'position':self.project_positions.get(key,position),'created_at_ms':self.now,'updated_at_ms':self.now,'metadata':'{}'}
                keys=[k for k in fields if k in columns]
                self.db.execute('INSERT INTO state.projects ('+','.join(keys)+') VALUES ('+','.join('?' for _ in keys)+')',[fields[k] for k in keys])
            if self.db.execute("SELECT 1 FROM state.sqlite_master WHERE name='project_roots'").fetchone():
                roots=dict(self.db.execute('SELECT path,position FROM state.project_roots WHERE project_id=?',(new,)))
                pos=max(roots.values(),default=-1)+1
                for root in project['Roots']:
                    mapped=self.files.mapped(root)
                    if mapped not in roots:
                        self.db.execute('INSERT INTO state.project_roots(project_id,position,path) VALUES (?,?,?)',(new,pos,mapped))
                        roots[mapped]=pos
                        pos+=1

    def register_legacy(self,headers):
        self.ensure_projects()
        cols={r[1] for r in self.db.execute('PRAGMA state.table_info(threads)')}
        for tid,c in self.chats.items():
            if tid in self.registered:continue
            meta=headers.get(tid,{})
            if not meta and not c['History']:raise ValueError('Не найдены метаданные сеанса «'+c['Title']+'».')
            cwd=meta.get('cwd') or str(self.files.workspace)
            updated=int(c['Updated']) if c['Updated'] else self.now//1000
            created=updated
            if isinstance(meta.get('timestamp'),str):
                try:created=int(datetime.datetime.fromisoformat(meta['timestamp']).timestamp())
                except (ValueError,OSError,OverflowError):pass
            values=dict(id=self.ids[tid],rollout_path=str(self.rollouts[tid]),created_at=created,
                        updated_at=updated,source=meta.get('source') or 'cli',model_provider=meta.get('model_provider') or 'openai',
                        cwd=self.files.working_directory(cwd,c),title=c['Title'],name=c['Title'],preview=c['Title'],has_user_event=1,
                        sandbox_policy='{"type":"read-only"}',approval_mode='on-request',project_id=self.ids.get(c['Project']),
                        history_mode='paginated' if c['History'] else 'legacy',archived=int(c['Archived']),recency_at_ms=updated*1000,
                        is_pinned=int(c['Pinned']))
            if isinstance(values['source'],dict):values['source']=json.dumps(values['source'])
            keys=[k for k in values if k in cols]
            self.db.execute('INSERT INTO state.threads ('+','.join(keys)+') VALUES ('+','.join('?' for _ in keys)+')',[values[k] for k in keys])

    def reset_modes(self):
        for family,original in self.old_modes.items():
            if original=='wal':
                self.db.execute('PRAGMA '+family+'.journal_mode=WAL')

    def merge(self,report):
        for family,src in self.targets.items():
            source=self.snap.connect(src)
            source.row_factory=sqlite3.Row
            try:
                self.merge_database(source,family,report)
            finally:
                source.close()

    def merge_database(self,source,family,report):
        tables={r[0] for r in source.execute("SELECT name FROM sqlite_master WHERE type='table'")}
        def rows(table,column,keys):
            if table not in tables:return
            for key in keys:
                yield from source.execute('SELECT * FROM '+ident(table)+' WHERE '+ident(column)+'=?',(key,))

        def copy(table,records,expected=None):
            cols=None
            for record in records:
                if cols is None:
                    target={r[1] for r in self.db.execute('pragma '+family+'.table_info('+ident(table)+')')}
                    absent=set(record.keys())-target
                    if absent or not target:
                        raise ValueError('Версия Codex не поддерживает поля из копии: '+table+'. Обновите Codex.')
                    cols=list(record.keys())
                    sql='INSERT INTO '+family+'.'+ident(table)+' ('+','.join(map(ident,cols))+') VALUES ('+','.join('?' for _ in cols)+')'
                values=dict(record)
                self.translate(table,values)
                row=[values[k] for k in cols]
                if expected is not None:add(expected,row)
                self.db.execute(sql,row)
                if self.db.total_changes%128==0:
                    report('Возвращаем чаты в проекты',Detail='Записей базы: '+str(self.db.total_changes))
            return cols

        if family=='state':
            metadata=list(rows('threads','id',self.chats))
            sections={r['thread_section_id'] for r in metadata if 'thread_section_id' in r.keys() and r['thread_section_id']}
            if self.sidebar_sections:
                sections.update(r['id'] for r in rows('thread_sections','id',self.sidebar_sections))
            if self.whole and 'thread_sections' in tables:
                sections.update(r[0] for r in source.execute('SELECT id FROM thread_sections'))
            reused=set()
            for sid in sections:
                existing=self.existing_sections.get(sid)
                if existing and self.db.execute('SELECT 1 FROM state.thread_sections WHERE id=?',(existing,)).fetchone():
                    self.ids[sid]=existing
                    reused.add(sid)
                else:self.ids.setdefault(sid,str(uuid.uuid4()))
            new_projects=self.projects.keys()-self.reused_projects
            copy('projects',rows('projects','id',new_projects))
            roots={key:{Path(clean(root)) for root in self.projects[key]['Roots']} for key in new_projects}
            copy('project_roots',(r for r in rows('project_roots','project_id',new_projects)
                                  if Path(clean(r['path'])) in roots[r['project_id']]))
            self.ensure_projects()
            copy('thread_sections',rows('thread_sections','id',sections-reused))
            copy('threads',metadata)
            for table in ('thread_dynamic_tools','thread_attachments','thread_read_receipts','guardian_review_feedback'):
                copy(table,rows(table,'thread_id',self.chats))
            copy('thread_spawn_edges',(r for r in rows('thread_spawn_edges','parent_thread_id',self.chats) if r['child_thread_id'] in self.chats))
        else:
            for table in ('thread_turns','thread_items','thread_realtime_items','thread_history_projection_state'):
                if table not in tables:continue
                schema=list(source.execute('pragma table_info('+table+')'))
                order=','.join(ident(col[1]) for col in sorted(schema,key=lambda c:c[5]) if col[5]) or 'rowid'
                where=' where thread_id=? order by '+order
                for tid,chat in self.chats.items():
                    expected=hashlib.sha256()
                    cols=copy(table,source.execute('select * from '+table+where,(tid,)),expected)
                    if not cols:continue
                    actual=hashlib.sha256()
                    query='select '+','.join(map(ident,cols))+' from history.'+table+where
                    for row in self.db.execute(query,(self.ids[tid],)):add(actual,list(row))
                    if actual.digest()!=expected.digest():
                        raise ValueError('Не совпала контрольная сумма записей истории «'+chat['Title']+'».')

    def translate(self,table,row):
        ids=self.ids
        tid=row.get('thread_id',row.get('id'))
        for key in ('thread_id','project_id','attached_thread_parent_id','parent_thread_id','child_thread_id','thread_section_id'):
            if row.get(key):row[key]=ids.get(row[key])
        if table=='projects' and row['id'] in self.project_positions:row['position']=self.project_positions[row['id']]
        if table in ('threads','projects','thread_sections'):row['id']=ids[row['id']]
        if table=='threads':
            c=self.chats[tid]
            if c.get('DuplicateTitle'):
                for field in ('name','title'):
                    if field in row:row[field]=c['DuplicateTitle']
            self.registered.add(tid)
            if 'project_id' in row:row['project_id']=ids.get(c['Project'])
            if 'rollout_path' in row:row['rollout_path']=str(self.rollouts[tid])
            if row.get('cwd'):
                row['cwd']=self.files.working_directory(row['cwd'],c)
            if 'archived' in row:row['archived']=int(c['Archived'])
            if 'is_pinned' in row:row['is_pinned']=int(c['Pinned'])
        if table=='project_roots':row['path']=self.files.mapped(row['path'])
        if table in ('guardian_review_feedback','thread_attachments') and 'id' in row:
            if not self.whole or self.db.execute('SELECT 1 FROM state.'+ident(table)+' WHERE id=?',(row['id'],)).fetchone():
                row['id']=None if isinstance(row['id'],int) else str(uuid.uuid4())
        for key in ('item_json','payload','source','metadata'):
            raw=row.get(key)
            if not isinstance(raw,str) or not raw.startswith(('{','[')):continue
            obj=json.loads(raw)
            updated=self.files.structured(obj,ids,tid=tid,scopes=(row.get('turn_id'),))
            if updated!=obj:row[key]=json.dumps(updated,ensure_ascii=False,separators=(',',':'))
        if tid in self.offsets:
            starts,deltas=self.offsets[tid]
            for key in ('rollout_byte_offset','rollout_end_byte_offset','next_rollout_byte_offset'):
                if isinstance(row.get(key),int):
                    at=bisect.bisect_right(starts,row[key])-1
                    if at>=0:row[key]+=deltas[at]
