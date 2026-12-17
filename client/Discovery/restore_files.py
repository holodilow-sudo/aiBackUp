import os
from pathlib import Path
import re
import hashlib
from itertools import chain
from urllib.parse import unquote

from chat_catalog import ATTACHMENT_PATH_FIELDS, document_references
from links import restore as restore_links, clean, child, io_path
from restore_archive import under
from restore_images import FORMATS, IMAGE_TAG, ImageVersions, checked_images

PATH_FIELDS={field.lower() for field in ATTACHMENT_PATH_FIELDS} | {
    'cwd','rootpath','working_directory','output_directory','writableroots','rootpaths','rollout_path'}
ID_FIELDS={'id','session_id','sessionid','thread_id','threadid','parent_thread_id','child_thread_id','forked_from_id',
           'parentthreadid','childthreadid','project_id','projectid','receiver_thread_id','sender_thread_id'}
# Codex also stores a copy of the final response in the turn completion event.
MESSAGE_FIELDS={'text','message','content','last_agent_message','lastagentmessage'}


class Files:
    @staticmethod
    def thread_material(snap, chat_ids):
        """Index profile material once, including older layouts with nested thread IDs."""
        indexed = {}
        chat_ids = set(chat_ids)
        for stored in chain(snap.directories, snap.entries):
            parts = stored.relative_to(snap.root).parts
            if len(parts) < 3 or parts[0].casefold() != 'codex' or parts[1] not in ('attachments', 'generated_images', 'visualizations'):
                continue
            for tid in chat_ids.intersection(parts[1:]):
                indexed.setdefault(tid, []).append(stored)
        return indexed

    def __init__(self, snap, workspace, selected, projects, audit=False, material=None):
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
        self.images=ImageVersions(workspace)
        self.recovered_owners={}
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
        if material is None:
            material = self.thread_material(snap, selected.keys())
        for tid in selected:
            for stored in material.get(tid, ()):
                self.want(snap.original(stored))

    def working_directory(self,path,chat):
        # Old archives can lack a cwd. Never create an empty surrogate for user data.
        for value in [chat.get('CurrentCwd'),path,*self.projects.get(chat['Project'],{}).get('Roots',[]),*chat['Paths']]:
            if value and self.snap.saved(value) in self.snap.directories and Path(clean(str(value))) in self.wanted:
                return self.mapped(str(value))
        return str(self.workspace)

    def recover_chat_images(self,chats):
        project_roots={Path(clean(p)) for project in self.projects.values() for p in project['Roots']}
        needed={p for p in self.missing-project_roots if p.suffix.lower() in FORMATS}
        for p in self.attachments-needed:
            if p.suffix.lower() in FORMATS:
                entry=self.snap.entries.get(self.snap.saved(p))
                if entry:self.images.saved[p]=(entry['Sha256'],Path(self.mapped(str(p))))
        candidates=needed | self.images.saved.keys()
        if not candidates:return
        covered=checked_images(chats,candidates,self.snap.check,self.images.store,self.images.saved)
        unresolved_owners={}
        for tid,chat in chats.items():
            for value in chat['Paths']:
                path=Path(clean(value))
                if path in needed:
                    owners=self.recovered_owners if (tid,None,path) in self.images.by_scope else unresolved_owners
                    owners.setdefault(path,set()).add(chat['Title'])
        for path,titles in unresolved_owners.items():
            if path in self.recovered_owners:self.recovered_owners[path].difference_update(titles)
        for path in covered & needed:
            versions=self.images.by_path[path]
            self.embedded[path]=next(iter(versions.values())) if len(versions)==1 else None
        self.missing.difference_update(self.embedded)
        self.verified_files+=self.images.written

    def restore_omissions(self):
        required=((self.missing-self.attachment_owners.keys()) | (self.missing & self.required_roots))-self.skipped_paths.keys()
        if required:
            raise ValueError('В копии отсутствуют необходимые файлы или папки. Восстановление отменено.\n' +
                             '\n'.join(str(p) for p in sorted(required)))
        for path in self.skipped_paths:
            if path not in self.embedded and self.snap.saved(path) is None:
                self.missing.add(path)
        return ['«'+title+'» · '+str(path)+(' — '+self.skipped_paths[path][title] if title in self.skipped_paths.get(path,{}) else '') for path in sorted(self.missing)
                  for title in sorted((set(self.attachment_owners.get(path,())) | self.skipped_paths.get(path,{}).keys())
                                      - self.recovered_owners.get(path,set()))]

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
        if not isinstance(path,str) or not os.path.isabs(clean(path)):return path
        p=Path(clean(path))
        if p in self.embedded:return str(self.embedded[p] or p)
        for base in (p,*p.parents):
            if base in self.bases:
                mapped=self.bases[base]/p.relative_to(base)
                return child(str(self.workspace),str(mapped.relative_to(self.workspace)))
        return path

    def saved_reference(self,path,tid,scopes=(),overrides=None):
        if not os.path.isabs(clean(path)):return None
        original=Path(clean(path))
        target=(overrides or {}).get(original) or self.images.reference(tid,scopes,original)
        if target:return str(target)
        path=self.attachment_moves.get(tid,{}).get(Path(clean(path)),path)
        if Path(clean(path)) in self.missing:return None
        if self.snap.saved(path) or Path(clean(path)) in self.embedded:
            self.want(path,required=False)
            return self.mapped(path)
        return None

    def structured(self,value,ids,key='',tid=None,scopes=(),overrides=None):
        if isinstance(value,list):
            if key in ('local_images','localimages') and self.images.by_path:
                paths=self.images.local_paths(tid,scopes,value)
                if paths is not None:return paths
            matches=self.images.content_paths(value) if key=='content' and self.images.by_path else {}
            if matches:
                # The header and marker can both refer to an image. An adjacent marker
                # remains unambiguous even if one message uses the filename twice.
                paths={}
                for original,target in matches.values():
                    paths.setdefault(original,set()).add(target)
                overrides=dict(overrides or {})
                overrides.update({p:next(iter(dest)) for p,dest in paths.items() if len(dest)==1})
            result=[]
            for i,item in enumerate(value):
                refs=overrides
                if i in matches:
                    original,target=matches[i]
                    refs={**(overrides or {}),original:target}
                result.append(self.structured(item,ids,key,tid,scopes,refs))
            return result
        if isinstance(value,dict):return {k:self.structured(v,ids,k.lower(),tid,scopes,overrides) for k,v in value.items()}
        if not isinstance(value,str):return value
        if key in ID_FIELDS:return ids.get(value,value)
        if key in PATH_FIELDS or key in ('local_images','localimages'):
            if not os.path.isabs(clean(value)):return value
            # Paths inside historical tool inputs and events describe the machine at the time.
            # Durable project roots and attachment references are registered separately.
            return self.saved_reference(value,tid,scopes,overrides) or value
        if key=='text' and value.lstrip().startswith('<image '):
            marker=IMAGE_TAG.fullmatch(value)
            mapped=self.saved_reference(marker['path'],tid,scopes,overrides) if marker else None
            if mapped:return value[:marker.start('path')]+mapped+value[marker.end('path'):]
        if key in MESSAGE_FIELDS:
            references=list(document_references(value))
            ordered=self.images.header_paths(tid,scopes,references) if len(references)>1 and self.images.by_path else {}
            for i in reversed(range(len(references))):
                start,end,path=references[i]
                mapped=ordered.get(i) or self.saved_reference(path,tid,scopes,overrides)
                if mapped:value=value[:start]+mapped+value[end:]
        # Only change explicit local Markdown destinations; retain the original conversation prose.
        if key in MESSAGE_FIELDS and '](' in value:
            def link(match):
                dest=unquote(match[1].strip('<>'))
                mapped=self.saved_reference(dest,tid,scopes,overrides)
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
            if snap.original(src) in self.embedded:continue
            dst=destination(src)
            if dst:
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
