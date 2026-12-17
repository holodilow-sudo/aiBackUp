"""Content versions for scheduled, independently restorable chat selections."""
import hashlib
import json
import os
from pathlib import Path
import sqlite3
import stat
import sys
from contextlib import closing
from links import io_path


def add(digest, value):
    data = json.dumps(value, ensure_ascii=True, sort_keys=True, separators=(',', ':'),
                      default=lambda blob: {'bytes': blob.hex()}).encode('ascii')
    digest.update(len(data).to_bytes(8, 'big'))
    digest.update(data)


def versions(request):
    cache = {}
    excluded = {os.path.normcase(p) for p in request.get('ExcludedChildren', [])}

    def content(path):
        key = os.path.normcase(path)
        if key in cache:
            return cache[key]
        physical = io_path(path)
        info = os.lstat(physical)
        h = hashlib.sha256()
        if stat.S_ISLNK(info.st_mode) or (os.name=='nt' and info.st_reparse_tag in (stat.IO_REPARSE_TAG_SYMLINK,stat.IO_REPARSE_TAG_MOUNT_POINT)):
            add(h, ['link', os.readlink(physical)])
        elif getattr(info,'st_reparse_tag',0) & 0x20000000:
            raise ValueError('Неподдерживаемый тип ссылки: '+path)
        elif stat.S_ISDIR(info.st_mode):
            add(h, 'directory')
            for name in sorted(os.listdir(physical), key=str.casefold):
                child = os.path.join(path, name)
                if os.path.normcase(child) not in excluded:
                    add(h, [name, content(child)])
        elif not stat.S_ISREG(info.st_mode):
            raise PermissionError('Неподдерживаемый тип файла: '+str(path))
        else:
            add(h, 'file')
            with open(physical, 'rb') as stream:
                for block in iter(lambda: stream.read(1024*1024), b''):
                    h.update(block)
        cache[key] = h.hexdigest()
        return cache[key]

    hashes = {}
    unreadable=set()
    def hash_paths(key,h,paths):
        try:
            for path in sorted(set(paths),key=str.casefold):add(h,[path,content(path)])
        except (FileNotFoundError,NotADirectoryError,PermissionError):
            unreadable.add(key)
        except OSError as error:
            if getattr(error,'winerror',None) not in (32,33):raise
            unreadable.add(key)
    for selected in request['Chats']:
        h = hashes[selected['Id']] = hashlib.sha256()
        add(h, selected['Identity'])
        hash_paths(selected['Id'],h,selected['Paths'])
    def hash_database(path):
        with closing(sqlite3.connect(Path(path).as_uri()+'?mode=ro', uri=True, timeout=5)) as db:
            db.execute('begin')
            for table in ('threads','thread_items','thread_turns','thread_realtime_items','thread_attachments',
                          'thread_dynamic_tools','guardian_review_feedback'):
                columns = list(db.execute('pragma table_info('+table+')'))
                key = 'id' if table == 'threads' else 'thread_id'
                if key not in [col[1] for col in columns]:
                    continue
                pk = [c[1] for c in sorted(columns,key=lambda c:c[5]) if c[5]]
                order = ','.join('"'+col+'"' for col in pk) or 'rowid'
                ids = sorted(hashes)
                for offset in range(0,len(ids),300):
                    batch=ids[offset:offset+300]
                    sql='select '+key+',* from '+table+' where '+key+' in ('+','.join('?'*len(batch))+') order by '+order
                    for row in db.execute(sql,batch):
                        add(hashes[row[0]], [path,table,row[1:]])
    for path in sorted(request['Databases'], key=str.casefold):
        try:hash_database(path)
        except sqlite3.OperationalError as error:
            if getattr(error,'sqlite_errorcode',0)&255 not in (sqlite3.SQLITE_BUSY,sqlite3.SQLITE_LOCKED,sqlite3.SQLITE_CANTOPEN):raise
            unreadable.update(hashes)
    result = {tid: h.hexdigest() for tid,h in hashes.items()}
    if request['Other']:
        h = hashlib.sha256()
        hash_paths('@other',h,request['Other'])
        result['@other'] = h.hexdigest()
    for key in unreadable:result[key]=None
    return result


if __name__ == '__main__':
    try:
        print(json.dumps({'Versions':versions(json.load(sys.stdin.buffer))}))
    except Exception as error:
        print(json.dumps(str(error)))
        sys.exit(1)
