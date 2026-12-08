"""Read a verified Ai BackUp point without resolving paths against the live profile."""
import fnmatch
import hashlib
import json
import os
import re
import sqlite3
from pathlib import Path
from sqlite_paths import readonly_uri

from chat_catalog import catalog
from links import child, clean, io_path


def under(path, root):
    return path == root or root in path.parents


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def readonly(path):
    return sqlite3.connect(readonly_uri(path,immutable=True), uri=True)


class DamagedBackup(Exception):
    pass


class Snapshot:
    def __init__(self, root, manifest_hash, archive_root=None):
        self.root = Path(io_path(root)) if os.name=='nt' else Path(root)
        self.archive_root = Path(io_path(archive_root)) if archive_root else None
        raw = (self.root/'manifest.json').read_bytes()
        if hashlib.sha256(raw).hexdigest() != manifest_hash:
            raise ValueError('Манифест копии изменился. Выберите точку повторно.')
        self.manifest = json.loads(raw)
        self.profile = self.root/'codex'
        self.entries = {Path(child(self.root,e['Path'])): e for e in self.manifest['Files']}
        self.directories = {Path(child(self.root,d)) for d in self.manifest['Directories']}
        self.links = {Path(child(self.root,l['Path'])): l for l in self.manifest.get('Links') or []}
        self.sources = {}
        for s in self.manifest['Sources']:
            label = s['Label']
            if not re.fullmatch(r'codex|chatgpt_exports|work_\d+',label):
                continue
            base = self.root/label
            original = Path(clean(s['Original']))
            if not original.is_absolute() or '..' in original.parts or str(original).startswith(('\\\\.\\','\\\\?\\')):
                raise DamagedBackup('Недопустимый путь источника в копии.')
            single = s.get('IsFile')
            if single is None and base/original.name in self.entries:
                single = not any(p.parent == base for p in self.directories) and sum(p.parent == base for p in self.entries)==1
            self.sources[original] = base/original.name if single else base
        self.originals = {v:k for k,v in self.sources.items()}
        self.verified = set()
        self.dbfiles = [p for p in self.entries
                        if re.fullmatch(r'(state|thread_history)_\d+\.sqlite',p.name,re.I)
                        and (p.parent == self.profile or p in self.originals or p.parent in self.originals)]

    def check(self, path):
        if path not in self.verified:
            entry = self.entries.get(path)
            if entry is None or path.stat().st_size != entry['Bytes'] or digest(path) != entry['Sha256']:
                raise DamagedBackup('Ошибка проверки файла в копии: '+str(path.name))
            self.verified.add(path)
        return path

    def connect(self,path):
        return readonly(self.check(path))

    def prepare_selected(self,paths):
        if self.archive_root:
            from point_archive import prepare_selected
            prepare_selected(self.archive_root,self.root,self.manifest['Files'],paths)

    def databases_named(self,root,pattern):
        return [f for f in self.dbfiles if f.parent==root and fnmatch.fnmatch(f.name,pattern)]

    def original(self, physical):
        for base in (physical,*physical.parents):
            if base in self.originals:
                return self.originals[base]/physical.relative_to(base)
        return None

    def saved(self, original):
        path=Path(clean(str(original)))
        for base in (path,*path.parents):
            if base in self.sources:
                target=self.sources[base]/path.relative_to(base)
                if target in self.entries or target in self.directories or target in self.links:
                    return target
        return None

    def transcripts(self,folder):
        return [p for p in self.entries if under(p,self.profile/folder) and p.name.lower().endswith(('.jsonl','.jsonl.zst'))]

    def read_catalog(self):
        for name in ('.codex-global-state.json','session_index.jsonl'):
            path=self.profile/name
            if path.exists():
                self.check(path)
        db_roots=[{'Role':'StateDB','Path':str(p.parent)} for p in self.dbfiles]
        projects,chats,_,issues,_=catalog(str(self.profile),db_roots,self)
        self.projects={p['Id']:p for p in projects}
        self.chats={c['Id']:c for c in chats}
        self.issues=issues

