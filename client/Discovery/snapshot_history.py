"""Copy the selected history rows from a single read-only SQLite transaction."""
from contextlib import closing
import json
from pathlib import Path
import re
import sqlite3
import sys

from links import io_path
from sqlite_paths import readonly_uri


def schema(db, name):
    rows = db.execute('SELECT name,sql FROM '+name+'.sqlite_schema ORDER BY name')
    return [(key, re.findall(r"'(?:''|[^'])*'|\w+|[^\s]", sql or '')) for key, sql in rows]


def snapshot(request):
    with closing(sqlite3.connect(io_path(request['Destination']), uri=True)) as db:
        db.execute('PRAGMA main.journal_mode=MEMORY')
        db.executescript(Path(__file__).with_name('history-template.sql').read_text(encoding='utf-8'))
        db.execute('ATTACH DATABASE ? AS source', (readonly_uri(request['Source']),))
        db.execute('BEGIN')
        if schema(db, 'main') != schema(db, 'source'):
            return False  # The native SQLite backup preserves other schema versions.
        db.execute('CREATE TEMP TABLE chosen(id TEXT PRIMARY KEY)')
        db.executemany('INSERT INTO chosen VALUES (?)', ((tid,) for tid in request['Ids']))
        db.execute('DELETE FROM main._sqlx_migrations')
        db.execute('INSERT INTO main._sqlx_migrations(rowid,version,description,installed_on,success,checksum,execution_time) '
                   'SELECT rowid,* FROM source._sqlx_migrations')
        for table in ('thread_turns','thread_items','thread_history_projection_state','thread_realtime_items'):
            columns = ','.join(row[1] for row in db.execute('PRAGMA main.table_info('+table+')'))
            db.execute('INSERT INTO main.'+table+'(rowid,'+columns+') SELECT rowid,'+columns+
                       ' FROM source.'+table+' WHERE thread_id IN (SELECT id FROM chosen)')
        for setting in ('application_id','user_version'):
            value = db.execute('PRAGMA source.'+setting).fetchone()[0]
            db.execute('PRAGMA main.'+setting+'='+str(int(value)))
        db.commit()
        return True


if __name__ == '__main__':
    try:
        print(json.dumps(snapshot(json.load(sys.stdin.buffer))))
    except sqlite3.OperationalError as error:
        if (getattr(error,'sqlite_errorcode',0)&255) in (sqlite3.SQLITE_BUSY,sqlite3.SQLITE_LOCKED,sqlite3.SQLITE_CANTOPEN):
            print('false')  # The native snapshot distinguishes its input and output failures.
        else:
            print(json.dumps(str(error)))
            sys.exit(1)
    except Exception as error:
        print(json.dumps(str(error)))
        sys.exit(1)
