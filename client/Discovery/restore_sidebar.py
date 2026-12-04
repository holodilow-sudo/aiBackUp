"""Reconstruct the local Codex sidebar while retaining unrelated destination data."""
import datetime
import json
import sqlite3
import uuid
from pathlib import Path
from contextlib import closing

from restore_records import database_home
from links import clean
from sqlite_paths import readonly_uri
import sidebar_spaces


def append_unique(dest, values):
    known=set(dest)
    for value in values:
        if value not in known:
            dest.append(value)
            known.add(value)


class Sidebar:
    def __init__(self,snap,home,include_incomplete=False):
        self.home=home
        path=snap.profile/'.codex-global-state.json'
        self.saved=json.loads(snap.check(path).read_bytes()) if path in snap.entries else {}
        attachments={tid:{Path(clean(p)) for p in c.get('Attachments',[])} for tid,c in snap.chats.items()}
        self.excluded_chats=set()
        if not include_incomplete:
            for issue in snap.manifest.get('Skipped') or []:
                tid=issue.get('ChatId')
                if tid and (not issue.get('Path') or Path(clean(issue['Path'])) not in attachments.get(tid,())
                            or snap.chats[tid].get('MissingRollout') or snap.chats[tid]['MetadataOnly']):
                    self.excluded_chats.add(tid)
        self.chats={k:dict(v) for k,v in snap.chats.items() if k not in self.excluded_chats}
        self.projects=dict(snap.projects)
        self.front={}
        self.sections=set()
        self.reused_projects=set()
        assignments=self.saved.get('thread-project-assignments') or {}
        for tid in self.saved.get('projectless-thread-ids') or []:
            if tid in self.chats and not (assignments.get(tid) or {}).get('projectId'):
                self.chats[tid]['Project']=''
        for path in snap.dbfiles:
            if path.name.startswith('state_'):
                with closing(snap.connect(path)) as db:
                    if db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='thread_sections'").fetchone():
                        self.sections.update(r[0] for r in db.execute('SELECT id FROM thread_sections'))
        # The desktop uses a legacy project ID, while app-server uses a second ID
        # for the same project. Only migrate the mapping for this local profile.
        source_home=snap.original(snap.profile)
        maps=self.saved.get('app-server-project-id-by-legacy-project-id-by-host') or {}
        for host,mapping in maps.items():
            if not host.startswith('local:') or Path(clean(host[6:]))!=source_home:continue
            for legacy,server in mapping.items():
                if legacy==server or legacy not in self.projects or not isinstance(server,str):continue
                old=self.projects.pop(legacy)
                roots=list(old['Roots'])
                append_unique(roots,self.projects.get(server,{}).get('Roots',[]))
                self.projects[server]=dict(old,Id=server,Roots=roots,AliasOf=None)
                self.front[server]=legacy
                for c in self.chats.values():
                    if c['Project']==legacy:c['Project']=server
        aliases={front:server for server,front in self.front.items()}
        for tid,assignment in assignments.items():
            if tid not in self.chats or not isinstance(assignment,dict):continue
            key=assignment.get('projectId')
            key=aliases.get(key,key)
            if key in self.projects:self.chats[tid]['Project']=key
        self.index=[]
        index=snap.profile/'session_index.jsonl'
        if index in snap.entries:
            with snap.check(index).open(encoding='utf-8-sig') as stream:
                self.index=[row for line in stream if line.strip() for row in [json.loads(line)] if row.get('id') not in self.excluded_chats]
            for row in self.index:
                chat=self.chats.get(row.get('id'))
                if chat and not chat['Metadata'] and isinstance(row.get('updated_at'),str):
                    try:chat['Updated']=int(datetime.datetime.fromisoformat(row['updated_at']).timestamp())
                    except (ValueError,OverflowError,OSError):pass
        order={key:i for i,key in enumerate(self.saved.get('project-order') or [])}
        self.projects=dict(sorted(self.projects.items(),key=lambda pair:order.get(self.ui_key(pair[0]),len(order))))
        referenced={c['Project'] for c in self.chats.values()}
        self.file_projects={k:p for k,p in self.projects.items() if k in referenced}
        self.keep_populated_projects()

    def keep_populated_projects(self):
        # An archived chat still belongs to its project when opened or unarchived.
        populated={c['Project'] for c in self.chats.values() if not c['Guardian']}
        self.projects={k:p for k,p in self.projects.items() if k in populated}
        self.front={k:v for k,v in self.front.items() if k in self.projects}

    def identifiers(self,previous):
        state=json.loads(previous or b'{}')
        used=set()
        for key in ('local-projects','thread-project-assignments','pinned-thread-ids','projectless-thread-ids','project-order','project-appearances'):
            used.update(state.get(key) or [])
        for path in database_home(self.home).glob('state_*.sqlite'):
            with closing(sqlite3.connect(path.as_uri()+'?mode=ro',uri=True)) as db:
                tables={r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}
                for table in ('threads','projects','thread_sections'):
                    if table in tables:used.update(r[0] for r in db.execute('SELECT id FROM '+table))
        # A deleted sidebar entry can still own rows in the paginated history DB.
        for path in database_home(self.home).glob('thread_history_*.sqlite'):
            with closing(sqlite3.connect(readonly_uri(path),uri=True)) as db:
                tables={r[0] for r in db.execute("SELECT name FROM sqlite_master WHERE type='table'")}
                for table in ('thread_turns','thread_items','thread_realtime_items','thread_history_projection_state'):
                    if table in tables:used.update(r[0] for r in db.execute('SELECT DISTINCT thread_id FROM '+table))
        index=self.home/'session_index.jsonl'
        if index.is_file():
            with index.open(encoding='utf-8-sig') as stream:
                for line in stream:
                    if line.strip():used.add(json.loads(line).get('id'))
        for folder in ('sessions','archived_sessions'):
            for path in (self.home/folder).rglob('*.jsonl*'):
                used.add(path.name.removesuffix('.zst').removesuffix('.jsonl')[-36:])
        keys=dict.fromkeys([*self.chats,*self.projects,*self.front.values(),*self.sections,
                            *(r['id'] for r in self.index if r.get('id'))])
        result={}
        for key in keys:
            try:canonical=str(uuid.UUID(key))
            except ValueError:canonical=None
            new=key if canonical==key and key not in used else str(uuid.uuid4())
            result[key]=new
            used.add(new)
        return result

    def ui_key(self,project):
        return self.front.get(project,project)

    def selected_spaces(self):
        projects=set(self.projects) | {self.ui_key(k) for k in self.projects}
        return sidebar_spaces.subset(self.saved,self.chats,projects)

    def reuse_restored_projects(self,previous,ledger,ids):
        state=json.loads(previous or b'{}')
        live=state.get('local-projects') or {}
        hosts=state.get('app-server-project-id-by-legacy-project-id-by-host') or {}
        server_ids=hosts.get('local:'+str(self.home)) or {}
        pending=set(self.projects)
        if not live or not pending:return
        for row, in ledger.execute('SELECT result FROM full_restores ORDER BY rowid DESC'):
            mapping=json.loads(row).get('Ids',{})
            for key in pending.copy():
                front=self.ui_key(key)
                old_front,old_server=mapping.get(front),mapping.get(key)
                if old_front in live and old_server and server_ids.get(old_front)==old_server:
                    ids[front],ids[key]=old_front,old_server
                    self.reused_projects.add(key)
                    pending.remove(key)
            if not pending:break

    def restrict(self,kind,key):
        if kind=='selection' and isinstance(key,dict):
            projects=set(key.get('Projects') or [])
            chats=set(key.get('Chats') or [])
        elif kind in ('project','chat'):
            projects={key} if kind=='project' else set()
            chats={key} if kind=='chat' else set()
        else:
            raise ValueError('Отметьте чат или проект для восстановления.')
        aliases={front:server for server,front in self.front.items()}
        projects={aliases.get(p,p) for p in projects}
        if not (projects or chats) or projects-self.projects.keys() or chats-self.chats.keys():
            raise ValueError('Выбранный чат или проект отсутствует в этой копии.')
        chats.update(k for k,c in self.chats.items() if c['Project'] in projects)
        for relation in ('Children','Parents'):
            pending=list(chats)
            while pending:
                for tid in self.chats[pending.pop()][relation]:
                    if tid in self.chats and tid not in chats:
                        chats.add(tid)
                        pending.append(tid)
        self.excluded_chats.update(self.chats.keys()-chats)
        self.chats={k:c for k,c in self.chats.items() if k in chats}
        projects.update(c['Project'] for c in self.chats.values())
        self.file_projects={k:p for k,p in self.file_projects.items() if k in projects}
        self.projects={k:p for k,p in self.projects.items() if k in projects}
        self.keep_populated_projects()
        self.index=[r for r in self.index if r.get('id') in chats]
        self.sections.clear()  # Records imports the sections of the selected threads.

    def finish(self,obj,ids,files):
        saved=self.saved
        ui_ids={self.ui_key(k) for k in self.projects}
        sidebar_spaces.merge(obj, saved, self.chats, set(self.projects) | ui_ids, ids)
        # merge_global installed these new entries. Reorder just the additions.
        def restore_order(name,originals):
            incoming={ids[k] for k in originals}
            order=[x for x in obj.get(name,[]) if x not in incoming]
            append_unique(order,(ids[k] for k in saved.get(name,[]) if k in originals))
            append_unique(order,(ids[k] for k in originals))
            obj[name]=order
        ui={self.ui_key(k):p for k,p in self.projects.items()}
        reused_ui={self.ui_key(p) for p in self.reused_projects}
        restore_order('project-order',[k for k in ui if k not in reused_ui])
        restore_order('pinned-thread-ids',[k for k,c in self.chats.items() if c['Pinned']])
        if self.projects:
            mapping=obj.setdefault('app-server-project-id-by-legacy-project-id-by-host',{}).setdefault('local:'+str(self.home),{})
            for key in self.projects:mapping[ids[self.ui_key(key)]]=ids[key]
        for name in ('project-appearances','sidebar-project-thread-orders'):
            for key,value in (saved.get(name) or {}).items():
                if key not in ui and key not in self.projects:continue
                if name=='sidebar-project-thread-orders':
                    def remap(order):
                        if isinstance(order,str):return ids.get(order,order)
                        if isinstance(order,list):return [remap(i) for i in order if not isinstance(i,str) or i not in self.excluded_chats]
                        if isinstance(order,dict):return {ids.get(k,k):remap(v) for k,v in order.items() if k not in self.excluded_chats}
                        return order
                    value=remap(value)
                dest=obj.setdefault(name,{})
                if ids[key] in dest and (key in self.reused_projects or key in reused_ui):
                    if name=='sidebar-project-thread-orders' and isinstance(dest[ids[key]],list) and isinstance(value,list):
                        append_unique(dest[ids[key]],value)
                    continue
                dest[ids[key]]=value
        for tid in self.chats:
            if (saved.get('thread-project-membership-host-ids') or {}).get(tid)=='local':
                obj.setdefault('thread-project-membership-host-ids',{})[ids[tid]]='local'
        roots={Path(root) for key,p in self.projects.items() if key not in self.reused_projects for root in p['Roots']}
        for name in ('electron-saved-workspace-roots','active-workspace-roots'):
            if name in saved:
                append_unique(obj.setdefault(name,[]),(files.mapped(p) for p in saved[name] if Path(p) in roots))
        for root,label in (saved.get('electron-workspace-root-labels') or {}).items():
            if Path(root) in roots:obj.setdefault('electron-workspace-root-labels',{})[files.mapped(root)]=label
        read_state=saved.get('electron-thread-read-state-v1') or {}
        for identity,by_chat in (read_state.get('unreadByIdentity') or {}).items():
            if isinstance(by_chat,dict):
                restored={ids[k]:v for k,v in by_chat.items() if k in self.chats}
                if restored:
                    live=obj.setdefault('electron-thread-read-state-v1',{'version':read_state.get('version',1)})
                    live.setdefault('unreadByIdentity',{}).setdefault(identity,{}).update(restored)

    def index_rows(self,ids):
        present=set()
        for row in self.index:
            key=row.get('id')
            if key in ids:
                updated=dict(row,id=ids[key])
                if self.chats.get(key,{}).get('DuplicateTitle'):updated['thread_name']=self.chats[key]['DuplicateTitle']
                yield updated
                present.add(key)
        for key,c in self.chats.items():
            if key not in present:
                date=datetime.datetime.fromtimestamp(c['Updated'],datetime.timezone.utc)
                yield {'id':ids[key],'thread_name':c['Title'],'updated_at':date.isoformat().replace('+00:00','Z')}
