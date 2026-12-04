"""Local Codex items in user-defined sidebar sections, scoped to their owner."""
import json
from contextlib import closing
from pathlib import Path
import sqlite3

from sqlite_paths import readonly_uri


ATOM = 'sidebar-custom-sections-v3'
GLOBAL = 'electron-persisted-atom-state'
OWNER = 'electron-owner-atoms:'
THREAD = 'codex:thread:local:'
PROJECT = 'codex:project:'


def scopes(state):
    owner = state.get('electron-renderer-content-owner')
    if isinstance(owner, str) and OWNER + owner in state:
        yield OWNER + owner
    elif not owner:
        yield from (k for k in state if k.startswith(OWNER))
    yield GLOBAL


def layouts(state):
    seen = set()
    for scope in scopes(state):
        atom = state.get(scope)
        values = atom.get(ATOM) if isinstance(atom, dict) else None
        if isinstance(values, dict):
            for account, layout in values.items():
                if account not in seen and isinstance(layout, dict) and isinstance(layout.get('sections'), list):
                    seen.add(account)
                    yield scope, account, layout


def read_live(state, home):
    """New desktop builds mirror persisted atoms in a scoped SQLite settings table."""
    path = Path(home) / '.codex-global-state.sqlite'
    if not path.is_file():
        return
    with closing(sqlite3.connect(readonly_uri(path), uri=True)) as db:
        if not db.execute("SELECT 1 FROM sqlite_master WHERE type='table' AND name='settings'").fetchone():
            return
        for scope, raw in db.execute('SELECT scope,value FROM settings WHERE key=?', (ATOM,)):
            if scope == GLOBAL or scope.startswith(OWNER):
                bucket = state.setdefault(scope, {})
                if isinstance(bucket, dict):
                    bucket[ATOM] = json.loads(raw)


def sections(layout):
    return (s for s in layout['sections'] if isinstance(s, dict) and isinstance(s.get('id'), str)
            and isinstance(s.get('name'), str) and isinstance(s.get('itemKeys'), list))


def annotate(state, projects, chats):
    """Project membership is explicit. A directly grouped chat never brings in its siblings."""
    host_sections = {}
    for scope, account, layout in layouts(state):
        for s in sections(layout):
            space = dict(Id=json.dumps([account, s['id']], separators=(',', ':')), Name=s['name'])
            host = (s.get('hostSectionIds') or {}).get('local')
            if host:
                space['LocalSectionId'] = host
                host_sections[host] = space
            for key in s['itemKeys']:
                if not isinstance(key, str):
                    continue
                entry = (projects.get(key[len(PROJECT):]) if key.startswith(PROJECT) else
                         chats.get(key[len(THREAD):]) if key.startswith(THREAD) else None)
                if entry is not None and space not in entry.setdefault('Spaces', []):
                    entry['Spaces'].append(space)
    for chat in chats.values():
        sid, name = chat.get('SectionId'), chat.get('SectionName')
        if sid and name and not chat.get('Spaces') and name.casefold() not in ('pinned', 'закреплённые'):
            chat['Spaces'] = [host_sections.get(sid, dict(Id='section:' + sid, Name=name))]


def subset(state, chats, projects):
    result = {}
    keep = {THREAD + k for k in chats} | {PROJECT + k for k in projects}
    for scope, account, layout in layouts(state):
        chosen = []
        for s in sections(layout):
            keys = [k for k in s['itemKeys'] if isinstance(k, str) and k in keep]
            if keys:
                record = dict(id=s['id'], name=s['name'], itemKeys=keys)
                if isinstance(s.get('hostSectionIds'), dict) and 'local' in s['hostSectionIds']:
                    record['hostSectionIds'] = {'local': s['hostSectionIds']['local']}
                chosen.append(record)
        if chosen:
            ids = {s['id'] for s in chosen}
            custom = {'custom:' + k for k in ids}
            result.setdefault(scope, {ATOM: {}})[ATOM][account] = dict(
                sections=chosen, collapsedSectionIds=[x for x in layout.get('collapsedSectionIds', []) if x in ids],
                sectionOrder=[x for x in layout.get('sectionOrder', []) if x in custom])
    return result


def merge(dest, saved, chats, projects, ids):
    for scope, account, layout in layouts(subset(saved, chats, projects)):
        live = dest.setdefault(scope, {}).setdefault(ATOM, {}).setdefault(account, {
            'sections': [], 'collapsedSectionIds': [], 'sectionOrder': []})
        existing = {s['id']: s for s in sections(live)}
        for incoming in sections(layout):
            sid = incoming['id']
            target = existing.get(sid)
            if target is None:
                target = dict(id=sid, name=incoming['name'], itemKeys=[])
                live['sections'].append(target)
                existing[sid] = target
                if sid in layout['collapsedSectionIds']:
                    live.setdefault('collapsedSectionIds', []).append(sid)
            local = incoming.get('hostSectionIds', {}).get('local')
            if local in ids:
                target.setdefault('hostSectionIds', {})['local'] = ids[local]
            for k in incoming['itemKeys']:
                prefix = PROJECT if k.startswith(PROJECT) else THREAD
                value = prefix + ids[k[len(prefix):]]
                if value not in target['itemKeys']:
                    target['itemKeys'].append(value)
        order = live.setdefault('sectionOrder', [])
        order.extend(k for k in layout['sectionOrder'] if k not in order)


def attach_live(db, home, saved):
    path = Path(home) / '.codex-global-state.sqlite'
    if not path.is_file() or not any(layouts(saved)):
        return False
    db.execute('ATTACH DATABASE ? AS desktop', (str(path),))
    return bool(db.execute("SELECT 1 FROM desktop.sqlite_master WHERE type='table' AND name='settings'").fetchone())


def existing_hosts(state, selected):
    dest = {(account, s['id']): (s.get('hostSectionIds') or {}).get('local')
            for _, account, layout in layouts(state) for s in sections(layout)}
    for _, account, layout in layouts(selected):
        for s in sections(layout):
            source = (s.get('hostSectionIds') or {}).get('local')
            target = dest.get((account, s['id']))
            if source and target:
                yield source, target


def read_attached(db, obj, scopes):
    for scope in scopes:
        row = db.execute('SELECT value FROM desktop.settings WHERE scope=? AND key=?', (scope, ATOM)).fetchone()
        if row:
            obj.setdefault(scope, {})[ATOM] = json.loads(row[0])


def merge_live(db, obj, sidebar, ids):
    chosen = set(sidebar.projects) | {sidebar.ui_key(k) for k in sidebar.projects}
    incoming = sidebar.selected_spaces()
    read_attached(db, obj, incoming)
    merge(obj, incoming, sidebar.chats, chosen, ids)
    for scope in incoming:
        db.execute('INSERT OR REPLACE INTO desktop.settings(scope,key,value) VALUES(?,?,?)',
                   (scope, ATOM, json.dumps(obj[scope][ATOM], ensure_ascii=False)))
