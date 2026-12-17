"""Selection, isolated profile snapshots and payload discovery for Ai BackUp."""
from contextlib import closing
from pathlib import Path
import json
import os
import sqlite3

import chat_catalog
import sidebar_spaces
import subset_sidebar
import snapshot_history
from restore_records import database_home
from sqlite_paths import readonly_uri

PROFILE = '.codex-global-state.json'
INDEX = 'session_index.jsonl'


def write_json(path, obj):
    path.write_text(json.dumps(obj, ensure_ascii=False, separators=(',', ':')), encoding='utf8')


def read_profile(home):
    path = home / PROFILE
    state = json.loads(path.read_bytes()) if path.is_file() else {}
    sidebar_spaces.read_live(state, home)
    return state


def catalog(home):
    db = database_home(home)
    projects, chats, files, problems, unavailable = chat_catalog.catalog(
        str(home), [{'Path': str(db), 'Role': 'StateDB'}])
    return dict(Projects=projects, Chats=chats, Databases=files, Issues=problems, Unavailable=unavailable)


def select(lib, choice):
    projects = {p['Id']: p for p in lib['Projects']}
    chats = {c['Id']: c for c in lib['Chats']}
    wanted = set(choice.get('chats', []))
    roots = set(choice.get('projects', []))
    spaces = set(choice.get('spaces', []))
    if choice.get('all'):
        wanted.update(chats)
        roots.update(projects)
    for group, items in [(roots, projects), (wanted, chats)]:
        group.update(k for k, i in items.items() if any(s['Id'] in spaces for s in i.get('Spaces', [])))
    wanted.update(k for k, c in chats.items() if c['Project'] in roots)
    missing = (wanted - chats.keys()) | (roots - projects.keys())
    wanted.intersection_update(chats)
    roots.intersection_update(projects)
    for relation in ('Children', 'Parents'):
        pending = list(wanted)
        while pending:
            for tid in chats[pending.pop()].get(relation, []):
                if tid not in wanted and tid in chats:
                    pending.append(tid)
                    wanted.add(tid)
    picked = [c for k, c in chats.items() if k in wanted]
    related = roots | {c['Project'] for c in picked}
    return picked, [p for k, p in projects.items() if k in related], sorted(missing)


def subset_db(src, dst, ids, projects, sections):
    if src.name.startswith('thread_history_'):
        if snapshot_history.snapshot(dict(Source=str(src),Destination=str(dst),Ids=sorted(ids))):
            return
        dst.unlink(missing_ok=True)
    with closing(sqlite3.connect(readonly_uri(src), uri=True, timeout=4)) as original, \
            closing(sqlite3.connect(dst)) as db:
        original.backup(db)
        db.execute('PRAGMA journal_mode=delete')
        db.execute('PRAGMA secure_delete=ON')
        db.execute('CREATE TEMP TABLE chosen(id TEXT PRIMARY KEY)')
        db.executemany('INSERT INTO chosen VALUES (?)', [(i,) for i in ids])
        db.execute('CREATE TEMP TABLE wanted_projects(id TEXT PRIMARY KEY)')
        db.executemany('INSERT INTO wanted_projects VALUES (?)', [(i,) for i in projects])
        db.execute('CREATE TEMP TABLE wanted_sections(id TEXT PRIMARY KEY)')
        db.executemany('INSERT INTO wanted_sections VALUES (?)', [(i,) for i in sections])

        def columns(t):
            return {r[1] for r in db.execute('PRAGMA table_info('+t+')')}

        for t in ('thread_items','thread_turns','thread_realtime_items','thread_history_projection_state',
                  'thread_dynamic_tools','thread_attachments','thread_read_receipts','guardian_review_feedback',
                  'session_model_ids','threads'):
            col = {'threads':'id','session_model_ids':'session_id'}.get(t,'thread_id')
            if col in columns(t):
                db.execute('DELETE FROM '+t+' WHERE '+col+' NOT IN (SELECT id FROM chosen)')
        if {'parent_thread_id','child_thread_id'} <= columns('thread_spawn_edges'):
            db.execute('DELETE FROM thread_spawn_edges WHERE parent_thread_id NOT IN (SELECT id FROM chosen) '
                       'OR child_thread_id NOT IN (SELECT id FROM chosen)')
        for col, table in [('project_id','wanted_projects'), ('thread_section_id','wanted_sections')]:
            if col in columns('threads'):
                db.execute('INSERT OR IGNORE INTO '+table+' SELECT '+col+' FROM threads WHERE '+col+' IS NOT NULL')
        for t, col, group in [('project_roots','project_id','wanted_projects'),('projects','id','wanted_projects'),
                              ('thread_sections','id','wanted_sections')]:
            if col in columns(t):
                db.execute('DELETE FROM '+t+' WHERE '+col+' NOT IN (SELECT id FROM '+group+')')
        db.commit()
        db.execute('VACUUM')
        if db.execute('PRAGMA quick_check').fetchone()[0] != 'ok':
            raise ValueError('Не прошла проверка базы '+src.name)


def profile_files(home, dest, chats, projects, databases):
    dest.mkdir()
    ids = {c['Id'] for c in chats}
    pids = {p['Id'] for p in projects}
    secs = {s['LocalSectionId'] for c in chats+projects for s in c.get('Spaces',[]) if s.get('LocalSectionId')}
    side = subset_sidebar.select(read_profile(home), ids, pids, home)
    write_json(dest/PROFILE, side)
    idx = home/INDEX
    if idx.is_file():
        with idx.open(encoding='utf-8-sig') as source, (dest/INDEX).open('x',encoding='utf8') as out:
            for line in source:
                if line.strip() and json.loads(line).get('id') in ids:
                    out.write(line.rstrip()+'\n')
    for src in set(databases) | {f for c in chats for f in c['History']+c['Metadata']}:
        path = Path(src)
        if path.name.startswith(('state_', 'thread_history_')) and path.suffix=='.sqlite':
            subset_db(path, dest/path.name, ids, pids, secs)


def sources(chats, projects, extras, home):
    roots = {p['Id']:p['Roots'] for p in projects}
    result = {}
    owners = {}
    def add(raw, tid):
        path = Path(raw)
        if not path.is_absolute() or '..' in path.parts or path in (home,Path.home(),Path(path.anchor)):
            return
        if path in home.parents or path in (Path.home()/'Library', Path.home()/'Documents', Path.home()/'Downloads'):
            return
        if home in path.parents and path.relative_to(home).parts[0] not in (
                'sessions','archived_sessions','attachments','generated_images','visualizations','worktrees'):
            return
        owners.setdefault(path,set()).add(tid)
    for chat in chats:
        files = set(chat['Files'] + chat['Attachments'] + chat['Paths'])
        if chat.get('CurrentCwd'):
            files.add(chat['CurrentCwd'])
        for name in files:
            add(name,chat['Id'])
        for name in roots.get(chat['Project'], []):
            here = chat.get('CurrentCwd')
            if not here or Path(name) not in Path(here).parents:
                add(name,chat['Id'])
        for folder in ('attachments','generated_images','visualizations'):
            location=home/folder/chat['Id']
            if location.exists():
                add(location,chat['Id'])
    for p in projects:
        if p.get('whole'):
            for name in p['Roots']:
                add(name,'@other')
    for name in extras:
        add(name,'@other')
    for p in sorted(owners,key=lambda f:(len(f.parts), str(f))):
        ancestor = next((base for base in p.parents if base in result and not base.is_symlink()),None)
        result.setdefault(ancestor or p,set()).update(owners[p])
    return result


def contents(path, storage, home):
    if path == storage or storage in path.parents or path == home:
        return
    if path.is_symlink() or not path.is_dir():
        yield path
        return
    for folder, dirs, names in os.walk(path,followlinks=False,onerror=lambda e: (_ for _ in ()).throw(e)):
        base = Path(folder)
        yield base
        for d in list(dirs):
            entry = base/d
            if entry in (storage,home) or d in ('.Trash','.ai-backup-transfers'):
                dirs.remove(d)
            elif entry.is_symlink():
                yield entry
                dirs.remove(d)
        for name in names:
            if name not in ('.DS_Store','.localized'):
                yield base/name
