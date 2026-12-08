import os
from pathlib import Path
import re
import hashlib
from urllib.parse import unquote

from chat_catalog import ATTACHMENT_PATH_FIELDS, document_references
from links import restore as restore_links, clean, child, io_path
from restore_archive import under
from restore_images import IMAGE_TAG, recover_images

PATH_FIELDS={field.lower() for field in ATTACHMENT_PATH_FIELDS} | {
    'cwd','rootpath','working_directory','output_directory','writableroots','rootpaths','rollout_path'}
ID_FIELDS={'id','session_id','sessionid','thread_id','threadid','parent_thread_id','child_thread_id','forked_from_id',
           'parentthreadid','childthreadid','project_id','projectid','receiver_thread_id','sender_thread_id'}


class Files:
    def __init__(self, snap, workspace, selected, projects, audit=False):
        self.snap=snap
        self.workspace=workspace
        self.wanted=set()
        self.missing=set()
        self.attachment_owners={}
        self.skipped_paths={}
        for issue in getattr(snap,'manifest',{}).get('Skipped') or []:
            owner=selected.get(issue.get('ChatId'))
            if owner and issue.get('Path'):
                path=Path(clean(issue['Path']))
                self.skipped_paths.setdefault(path,{})[owner['Title']]=issue.get('Reason') or 'Пропущено при копировании'
        self.attachments=self.attachment_owners.keys()
        self.required_roots={Path(clean(p)) for project in projects.values() for p in project['Roots']}
        self.required_roots.update(Path(clean(c['CurrentCwd'])) for c in selected.values() if c.get('CurrentCwd'))
        self.attachment_moves={tid:{Path(clean(old)):new for old,new in c.get('AttachmentMoves',{}).items()}
                               for tid,c in selected.items()}
        self.embedded={}
        self.verified_files=0
        self.projects=projects
        self.bases={}
        for orig,stored in snap.sources.items():
            category=stored.relative_to(snap.root).parts[0]
            if category.startswith('work_'):
                self.bases[orig]=workspace/category/(orig.name or category)
            elif category=='codex':
                self.bases[orig]=workspace/'Материалы Codex'
        for p in projects.values():
            for root in p['Roots']:
                self.want(root)
            if not audit:
                # Keep the project and its chats even if a recorded root was unavailable.
                p['Roots']=[r for r in p['Roots'] if Path(clean(r)) not in self.skipped_paths
                            or snap.saved(r) in snap.directories or snap.saved(r) in snap.links]
        for c in selected.values():
            if c.get('MissingRollout'):
                if audit:self.missing.add(Path(clean(c['MissingRollout'])))
                else:raise ValueError('Недоступен файл истории «'+c['Title']+'»: '+c['MissingRollout'])
            if not c['MetadataOnly']:
                for value in c.get('Attachments',[]):
                    attachment=Path(clean(value))
                    self.attachment_owners.setdefault(attachment,[]).append(c['Title'])
                    stored=snap.saved(attachment)
                    if stored in snap.entries and not getattr(snap,'archive_root',None) and not stored.is_file():
                        self.missing.add(attachment)
                current=c.get('CurrentCwd')
                if current in c['Paths']:
                    stored=snap.saved(current)
                    if stored not in snap.directories and stored not in snap.links:
                        if audit or Path(clean(current)) in self.skipped_paths:self.missing.add(Path(clean(current)))
                        else:raise ValueError('В копии отсутствует актуальная рабочая папка «'+c['Title']+'»: '+current)
                for path in c['Paths']:
                    self.want(path)
        # Include per-thread material, even when the app stored only a relative attachment reference.
        for stored in {*snap.directories,*snap.entries}:
            if under(stored,snap.profile) and any(part in selected for part in stored.relative_to(snap.profile).parts):
                if stored.relative_to(snap.profile).parts[0] in ('attachments','generated_images','visualizations'):
                    self.want(snap.original(stored))

    def working_directory(self,path,chat):
        # Old archives can lack a cwd. Never create an empty surrogate for user data.
        for value in [chat.get('CurrentCwd'),path,*self.projects.get(chat['Project'],{}).get('Roots',[]),*chat['Paths']]:
            if value and self.snap.saved(value) in self.snap.directories and Path(clean(str(value))) in self.wanted:
                return self.mapped(str(value))
        return str(self.workspace)

    def recover_chat_images(self,chats):
        if not self.missing:return
        project_roots={Path(clean(p)) for project in self.projects.values() for p in project['Roots']}
        self.embedded=recover_images(self.snap,self.workspace,chats,self.missing-project_roots)
        self.missing.difference_update(self.embedded)
        self.verified_files+=len(self.embedded)

    def restore_omissions(self):
        required=((self.missing-self.attachment_owners.keys()) | (self.missing & self.required_roots))-self.skipped_paths.keys()
        if required:
            raise ValueError('В копии отсутствуют необходимые файлы или папки. Восстановление отменено.\n' +
                             '\n'.join(str(p) for p in sorted(required)))
        for path in self.skipped_paths:
            if path not in self.embedded and self.snap.saved(path) is None:
                self.missing.add(path)
        return ['«'+title+'» · '+str(path)+(' — '+self.skipped_paths[path][title] if title in self.skipped_paths.get(path,{}) else '') for path in sorted(self.missing)
                for title in sorted(set(self.attachment_owners.get(path,())) | self.skipped_paths.get(path,{}).keys())]

    def missing_paths(self):
        return '\n'.join(('Вложение: ' if p in self.attachments else '')+str(p) for p in sorted(self.missing))

    def want(self,path,required=True):
        if not path:return
        p=Path(clean(str(path)))
        if p in self.embedded:return
        if not p.is_absolute():return
        src=self.snap.saved(p)
        if src and under(src,self.snap.profile):
            rel=src.relative_to(self.snap.profile)
            if not rel.parts or (p not in self.attachments and rel.parts[0] not in ('attachments','generated_images','visualizations')):
                return
        if src:self.wanted.add(p)
        elif required:self.missing.add(p)

    def mapped(self,path):
        if not isinstance(path,str) or not os.path.isabs(path):return path
        p=Path(clean(path))
        if p in self.embedded:return str(self.embedded[p])
        for base in (p,*p.parents):
            if base in self.bases:
                mapped=self.bases[base]/p.relative_to(base)
                return child(str(self.workspace),str(mapped.relative_to(self.workspace)))
        return path

    def saved_reference(self,path,tid):
        if not os.path.isabs(path):return None
        path=self.attachment_moves.get(tid,{}).get(Path(clean(path)),path)
        if Path(clean(path)) in self.missing:return None
        if self.snap.saved(path) or Path(clean(path)) in self.embedded:
            self.want(path,required=False)
            return self.mapped(path)
        return None

    def structured(self,value,ids,key='',tid=None):
        if isinstance(value,list):return [self.structured(e,ids,key,tid) for e in value]
        if isinstance(value,dict):return {k:self.structured(v,ids,k.lower(),tid) for k,v in value.items()}
        if not isinstance(value,str):return value
        if key in ID_FIELDS:return ids.get(value,value)
        if key in PATH_FIELDS or key in ('local_images','localimages'):
            if not os.path.isabs(value):return value
            # Paths inside historical tool inputs and events describe the machine at the time.
            # Durable project roots and attachment references are registered separately.
            return self.saved_reference(value,tid) or value
        if key=='text' and value.lstrip().startswith('<image '):
            marker=IMAGE_TAG.fullmatch(value)
            mapped=self.saved_reference(marker['path'],tid) if marker else None
            if mapped:return value[:marker.start('path')]+mapped+value[marker.end('path'):]
        if key in ('text','message','content'):
            for start,end,path in reversed(list(document_references(value))):
                mapped=self.saved_reference(path,tid)
                if mapped:value=value[:start]+mapped+value[end:]
        # Only change explicit local Markdown destinations; retain the original conversation prose.
        if key in ('text','message','content') and '](' in value:
            def link(match):
                dest=unquote(match[1].strip('<>'))
                mapped=self.saved_reference(dest,tid)
                return '](<'+mapped.replace('\\','/')+'>)' if mapped else match[0]
            return re.sub(r'\]\((<[^>]+>|[^)\n]+)\)',link,value)
        return value

    def selected_sources(self):
        snap=self.snap
        deps=[(Path(e['From']),Path(e['To'])) for e in snap.manifest.get('Dependencies') or []]
        for stored,link in snap.links.items():
            if link.get('Target'):
                target=snap.original(snap.root/link['Target'])
                owner=snap.original(stored)
                if target and owner:deps.append((owner,target))
        # Older manifests did not record inherited instruction and Git roots.
        for p in tuple(self.wanted):
            for ancestor in (p,*p.parents):
                for name in ('AGENTS.md','AGENTS.override.md','.codex/config.toml'):
                    if snap.saved(ancestor/name):self.want(ancestor/name)
                if snap.saved(ancestor/'.git'):
                    self.want(ancestor)
                    break
        pending=list(self.wanted)
        while pending:
            root=pending.pop()
            for owner,target in deps:
                if under(owner,root) and target not in self.wanted:
                    self.want(target)
                    if target in self.wanted:pending.append(target)
        return {snap.saved(p) for p in self.wanted}

    def materialize(self,report):
        snap=self.snap
        selected=self.selected_sources()
        physical_workspace=Path(io_path(self.workspace))
        def destination(p):
            # Manifest-derived destinations must always stay in the new, private project directory.
            original=snap.original(p)
            if original is None or not any(parent in selected for parent in (p,*p.parents)):return None
            target=Path(self.mapped(str(original)))
            if not under(target,self.workspace) or target==self.workspace:
                raise ValueError('Не удалось сопоставить путь проекта: '+p.name)
            # Use extended Windows paths for I/O only. Codex keeps ordinary paths in its metadata.
            return physical_workspace/target.relative_to(self.workspace)
        report('Готовим папки проекта')
        for src in snap.directories:
            dst=destination(src)
            if dst:dst.mkdir(parents=True,exist_ok=True)
        plan=[]
        for src,entry in snap.entries.items():
            dst=destination(src)
            if dst and snap.original(src) not in self.embedded:
                plan.append((src,entry,dst))
        total=sum(entry['Bytes'] for src,entry,dst in plan)
        written=verified=done=0
        def publish(phase):
            fraction=(written+verified)/(2*total) if total else done/max(1,len(plan))
            if plan:report(phase,Percent=min(99,int(100*fraction)),Files=done,Total=len(plan),Written=written)
        phase='Восстанавливаем и проверяем файлы'
        if getattr(snap,'archive_root',None):
            report('Распаковываем файлы выбранных чатов')
            snap.prepare_selected(src for src,entry,dst in plan)
        publish(phase)
        for src,entry,dst in plan:
            dst.parent.mkdir(parents=True,exist_ok=True)
            try:
                source=src.open('rb')
            except FileNotFoundError:
                original=snap.original(src)
                if original not in self.attachment_owners:raise
                self.missing.add(original)
                continue
            with source,dst.open('wb') as output:
                while chunk:=source.read(1024*1024):
                    output.write(chunk)
                    written+=len(chunk)
                    publish(phase)
            checksum=hashlib.sha256()
            with dst.open('rb') as saved:
                while chunk:=saved.read(1024*1024):
                    checksum.update(chunk)
                    verified+=len(chunk)
                    publish(phase)
            self.missing.discard(snap.original(src))
            if checksum.hexdigest()!=entry['Sha256']:raise ValueError('Ошибка проверки файла проекта: '+dst.name)
            done+=1
            self.verified_files+=1
            publish(phase)
        links=[]
        for src,item in snap.links.items():
            dst=destination(src)
            if not dst:continue
            dest=destination(snap.root/item['Target']) if item.get('Target') else None
            if dest is None:
                self.missing.add(snap.original(src) or src.relative_to(snap.root))
                continue
            dst.parent.mkdir(parents=True,exist_ok=True)
            links.append(dict(item,Path=str(dst.relative_to(physical_workspace)),Target=str(dest.relative_to(physical_workspace))))
        if links:
            publish('Восстанавливаем ссылки')
            restore_links({'Root':str(self.workspace),'Items':links,'External':False})
