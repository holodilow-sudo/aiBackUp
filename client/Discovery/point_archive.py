"""Version 2 points contain independently verified, self-contained ZIP volumes."""
import hashlib
import json
import os
from pathlib import Path, PureWindowsPath
import re
import stat
import sys
import time
import zipfile
from contextlib import nullcontext

from links import child, io_path

BLOCK = 1024 * 1024
SOURCE = re.compile(r'codex|chatgpt_exports|work_\d+')


def relative(name):
    parts = PureWindowsPath(name).parts
    if not parts or not SOURCE.fullmatch(parts[0]):
        raise ValueError('Недопустимый источник в архиве.')
    child('.', name)
    return '/'.join(parts)


def volumes(entries):
    # Bound a changed volume's size. An unchanged volume can be hard-linked on NTFS/SMB.
    group = []
    size = 0
    source = None
    seen = set()
    for entry in sorted(entries, key=lambda e: e['Path']):
        name = relative(entry['Path'])
        top = name.split('/')[0]
        if '/' not in name or name.casefold() in seen or entry['Bytes'] < 0:
            raise ValueError('Некорректная запись файла в архиве.')
        seen.add(name.casefold())
        if group and (top != source or len(group) >= 512 or size + entry['Bytes'] > 32 * BLOCK):
            yield group
            group, size = [], 0
        group.append((name, entry))
        source = top
        size += entry['Bytes']
    if group:
        yield group


def volume_name(group):
    keys = [(name, e['Bytes'], e['Sha256']) for name, e in group]
    digest = hashlib.sha256(json.dumps(keys, separators=(',', ':')).encode()).hexdigest()
    return group[0][0].split('/')[0] + '-' + digest + '.zip'


def regular(path):
    if path.lstat().st_file_attributes & stat.FILE_ATTRIBUTE_REPARSE_POINT:
        raise ValueError('В копии обнаружена ссылка: ' + path.name)


def catalog_file(name):
    return (name in ('codex/.codex-global-state.json', 'codex/session_index.jsonl')
            or re.fullmatch(r'codex/(?:archived_sessions|sessions)/.+\.jsonl(?:\.zst)?', name, re.I)
            or re.fullmatch(r'(?:state|thread_history)_\d+\.sqlite', name.split('/')[-1], re.I))


def read_volume(path, group, target=None, wanted=None):
    regular(path)
    with zipfile.ZipFile(path) as archive:
        members = archive.infolist()
        if len(members) != len(group):
            raise ValueError('Неверный состав архива: ' + path.name)
        for member, (name, entry) in zip(members, group):
            if member.filename != name or member.file_size != entry['Bytes']:
                raise ValueError('Неверная запись архива: ' + name)
            if wanted is not None and name not in wanted:
                continue
            dest = target / name if target is not None else None
            if dest is not None:
                dest.parent.mkdir(parents=True, exist_ok=True)
            checksum = hashlib.sha256()
            with archive.open(member) as stream, (dest.open('xb') if dest else nullcontext()) as out:
                while data := stream.read(BLOCK):
                    checksum.update(data)
                    if out is not None:
                        out.write(data)
            if checksum.hexdigest() != entry['Sha256']:
                raise ValueError('Ошибка проверки SHA-256: ' + name)
            if dest is not None:
                stamp = time.mktime(member.date_time + (0, 0, -1))
                os.utime(dest, (stamp, stamp))


def run(req):
    root = Path(io_path(req['Root']))
    manifest = json.loads((root / 'manifest.json').read_bytes())
    mode = req['Mode']
    target = Path(io_path(req['Target'])) if req.get('Target') else None
    previous = Path(io_path(req['Previous'])) if req.get('Previous') else None
    if mode == 'pack':
        package = target / 'archives'
        package.mkdir()
    elif mode in ('verify', 'unpack', 'catalog'):
        package = root / 'archives'
        regular(package)
        if target is not None:
            for d in manifest['Directories']:
                if mode != 'catalog' or relative(d).split('/')[0] == 'codex':
                    (target / relative(d)).mkdir(parents=True, exist_ok=True)
    else:
        raise ValueError('Неизвестная операция с архивом.')
    total = 0
    wanted = {relative(e['Path']) for e in manifest['Files'] if catalog_file(relative(e['Path']))} if mode == 'catalog' else None
    for group in volumes(manifest['Files']):
        if wanted is not None and not any(name in wanted for name, _ in group):
            continue
        path = package / volume_name(group)
        if mode == 'pack':
            reused = False
            if previous is not None:
                try:
                    old = previous / 'archives' / path.name
                    regular(old.parent)
                    regular(old)
                    os.link(old, path)
                    reused = True
                except OSError:
                    pass
            if reused:
                try:
                    read_volume(path, group)
                except (ValueError, zipfile.BadZipFile, EOFError, OSError):
                    path.unlink()
                else:
                    total += path.stat().st_size
                    continue
            with zipfile.ZipFile(path, 'x', compression=zipfile.ZIP_DEFLATED, compresslevel=6, strict_timestamps=False) as archive:
                for name, entry in group:
                    archive.write(root / name, name)
        read_volume(path, group, target if mode in ('unpack','catalog') else None, wanted)
        total += path.stat().st_size
    return total


def prepare_selected(root, stage, entries, paths):
    wanted = {p.relative_to(stage).as_posix() for p in paths if not p.is_file()}
    if not wanted:
        return
    package = root / 'archives'
    regular(package)
    for group in volumes(entries):
        if any(name in wanted for name, _ in group):
            read_volume(package / volume_name(group), group, stage, wanted)


if __name__ == '__main__':
    try:
        print(json.dumps(run(json.load(sys.stdin))))
    except Exception as error:
        print(json.dumps(str(error)))
        sys.exit(1)
