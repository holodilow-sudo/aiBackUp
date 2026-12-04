"""Compare saved chats to the live profile before publishing a restore."""
import hashlib
import json
import sqlite3
from collections import defaultdict
from contextlib import ExitStack, closing
from pathlib import Path

from chat_versions import add
from links import io_path
from restore_records import database_home, ident
from rollouts import open_rollout
from sqlite_paths import readonly_uri


class HistoryRows:
    def __init__(self, db, schema='main'):
        self.db = db
        self.queries = []
        for table in ('thread_turns', 'thread_items', 'thread_realtime_items'):
            cols = list(db.execute('pragma '+schema+'.table_info('+table+')'))
            if not cols:
                continue
            # Byte offsets move when restoring absolute paths and session IDs.
            names = sorted(c[1] for c in cols if c[1] != 'thread_id' and not c[1].endswith('byte_offset'))
            order = [ident(c[1]) for c in sorted(cols, key=lambda c:c[5]) if c[5]]
            query = 'select '+','.join(map(ident,names))+' from '+schema+'.'+table+' where thread_id=? order by '+','.join(order)
            self.queries.append((table, names, query))

    def checksum(self, tid):
        h = hashlib.sha256()
        count = 0
        for table, names, query in self.queries:
            for row in self.db.execute(query,(tid,)):
                add(h,[table,dict(zip(names,row))])
                count += 1
        return h.hexdigest() if count else None


def history_sum(rollouts, databases):
    h = hashlib.sha256()
    add(h, ['rollouts',sorted(set(rollouts))])
    add(h, ['database',sorted(set(x for x in databases if x))])
    return h.hexdigest()


def rollout_sum(path):
    with open_rollout(path) as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()

def conversation_sum(path, tid):
    """Compare untracked copies under a different UUID without changing message text."""
    h=hashlib.sha256()
    events=0
    with open_rollout(path) as stream:
        for line in stream:
            if not line.strip():continue
            row=json.loads(line)
            if row.get('type')=='session_meta':
                head=row['payload']
                for field in ('id','session_id'):
                    if head.get(field)==tid:head[field]='@self'
            else:events+=1
            add(h,row)
    return h.hexdigest() if events else None


def inspect_chats(snap, home, chats, ledger, report):
    ledger.execute('CREATE TABLE IF NOT EXISTS restored_chats(source_id TEXT,live_id TEXT,source_sha TEXT,live_sha TEXT,PRIMARY KEY(source_id,live_id))')
    aliases = {tid:{tid} for tid in chats}
    receipts = {}
    titles=defaultdict(set)
    for tid,c in chats.items():titles[c['Title']].add(tid)
    by_title=defaultdict(set)
    for tid, live, source_sha, live_sha in ledger.execute('SELECT * FROM restored_chats'):
        if tid in chats:
            aliases[tid].add(live)
            receipts[tid,live] = (source_sha,live_sha)
    # Earlier clients recorded a map for the entire selection, without checksums.
    for row, in ledger.execute('SELECT result FROM full_restores'):
        for tid, live in json.loads(row).get('Ids',{}).items():
            if tid in aliases:
                aliases[tid].add(live)
    wanted = {k for group in aliases.values() for k in group}
    paths = defaultdict(set)
    present = set()
    base = database_home(home)
    fingerprints, conflicts = {}, []
    for folder in ('sessions','archived_sessions'):
        for path in snap.transcripts(folder):
            tid=path.name.removesuffix('.zst').removesuffix('.jsonl')[-36:]
            if tid in chats and str(path) not in chats[tid]['Files']:
                snap.check(path)
                raise ValueError('Не удалось прочитать файл истории «'+chats[tid]['Title']+'».')
    with ExitStack() as stack:
        def reader(path):
            return stack.enter_context(closing(sqlite3.connect(readonly_uri(path),uri=True)))
        for path in base.glob('state_*.sqlite'):
            db = reader(path)
            if not db.execute("select 1 from sqlite_master where name='threads'").fetchone():continue
            cols={r[1] for r in db.execute('pragma table_info(threads)')}
            fields=[name for name in ('name','title') if name in cols]
            for key, raw,*names in db.execute('select '+','.join(['id','rollout_path',*fields])+' from threads'):
                for name in names:
                    for tid in titles.get(name,()):
                        if key not in aliases[tid]:by_title[tid].add(key);wanted.add(key)
                if key not in wanted:continue
                present.add(key)
                if raw and Path(raw).is_absolute():
                    p = Path(io_path(raw))
                    for candidate in (p,Path(str(p)+'.zst')):
                        if candidate.is_file():paths[key].add(candidate)
        for directory in ('sessions','archived_sessions'):
            for p in (home/directory).rglob('*.jsonl*'):
                if not p.name.endswith(('.jsonl','.jsonl.zst')):continue
                key = p.name.removesuffix('.zst').removesuffix('.jsonl')[-36:]
                if key in wanted:paths[key].add(Path(io_path(p)))
        live_rows = [HistoryRows(reader(p)) for p in base.glob('thread_history_*.sqlite')]
        saved_rows = {p:HistoryRows(stack.enter_context(closing(snap.connect(p))))
                      for p in snap.dbfiles if p.name.startswith('thread_history_')}
        for number,(tid,chat) in enumerate(chats.items(),1):
            report('Сверяем SHA-256 истории чатов',Detail=str(number)+' из '+str(len(chats)))
            saved_files=[snap.check(Path(p)) for p in chat['Files']]
            src_files=[rollout_sum(p) if p.suffix=='.zst' else snap.entries[p]['Sha256'] for p in saved_files]
            src_rows = [r.checksum(tid) for r in saved_rows.values()]
            source = fingerprints[tid] = history_sum(src_files,src_rows)
            candidates = []
            matches = False
            unreadable = False
            source_events=None
            for key in sorted(aliases[tid]|by_title[tid]):
                if key not in present and not paths[key]:continue
                rows = [r.checksum(key) for r in live_rows]
                try:
                    current = history_sum([rollout_sum(p) for p in paths[key]],rows)
                except OSError:
                    if key not in aliases[tid]:continue
                    current = 'unreadable'
                    unreadable = True
                equivalent=source == current
                if key not in aliases[tid] and not equivalent:
                    if not saved_files or not paths[key] or set(filter(None,rows))!=set(filter(None,src_rows)):continue
                    if source_events is None:source_events={conversation_sum(p,tid) for p in saved_files}
                    try:equivalent=None not in source_events and source_events=={conversation_sum(p,key) for p in paths[key]}
                    except (OSError,ValueError):equivalent=False
                if key not in aliases[tid] and (not equivalent or not (src_files or any(src_rows))):continue
                candidates.append([key,current])
                if (src_files or any(src_rows)) and (equivalent or receipts.get((tid,key)) == (source,current)):
                    matches = True
            if candidates:
                token = hashlib.sha256()
                add(token,[tid,source,candidates])
                conflicts.append(dict(Id=tid,Title=chat['Title'],Match=matches,Unreadable=unreadable,HasHistory=bool(src_files or any(src_rows)),
                                      Token=token.hexdigest()))
    return fingerprints,conflicts
