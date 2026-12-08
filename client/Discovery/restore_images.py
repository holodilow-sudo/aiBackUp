"""Recover named local images from the saved user messages that carried them."""
import base64
import binascii
import hashlib
import json
from pathlib import Path
import re

from links import child, clean, io_path
from restore_archive import digest
from rollouts import open_rollout


IMAGE_TAG = re.compile(r'\s*<image\s+(?:[^<>]*?\s)?path="(?P<path>[^"<>]+)"\s*>\s*')
FORMATS = {'.png': 'image/png', '.jpg': 'image/jpeg', '.jpeg': 'image/jpeg'}


def decode_image(path, url):
    header, _, encoded = url.partition(',')
    if header != 'data:' + FORMATS[path.suffix.lower()] + ';base64':
        raise ValueError('Формат встроенного изображения не совпадает с именем: ' + path.name)
    try:
        data = base64.b64decode(encoded, validate=True)
    except (ValueError, binascii.Error) as exc:
        raise ValueError('Повреждены данные встроенного изображения: ' + path.name) from exc
    signature = b'\x89PNG\r\n\x1a\n' if path.suffix.lower() == '.png' else b'\xff\xd8\xff'
    if not data.startswith(signature):
        raise ValueError('Повреждено встроенное изображение: ' + path.name)
    return data


def image_parts(parts, needed, saved=()):
    if not isinstance(parts, list):
        return
    for index, (marker, image) in enumerate(zip(parts, parts[1:])):
        if not isinstance(marker, dict) or not isinstance(image, dict):
            continue
        if marker.get('type') not in ('input_text','text') or image.get('type') not in ('input_image','image'):
            continue
        text = marker.get('text')
        match = IMAGE_TAG.fullmatch(text) if isinstance(text, str) else None
        if not match:
            continue
        path = Path(clean(match['path']))
        if path not in needed:
            continue
        url = image.get('image_url') or image.get('url')
        if not isinstance(url, str) or not url.startswith('data:'):
            continue
        try:
            data = decode_image(path, url)
        except ValueError:
            if path in saved:
                continue
            raise
        yield index, path, data


class MessageScope:
    """Associate the transcript's parallel user_message event with its input."""
    def __init__(self):
        self.turn = None
        self.message = 0

    def advance(self, record):
        payload = record.get('payload') or {}
        if not isinstance(payload, dict):
            return (self.turn,)
        if record.get('type') == 'turn_context' or payload.get('type') == 'task_started':
            turn = payload.get('turn_id')
            if turn and turn != self.turn:
                self.turn, self.message = turn, 0
        if record.get('type') == 'response_item' and payload.get('role') == 'user':
            self.message += 1
        return ((self.turn, self.message), self.turn) if self.message else (self.turn,)


def checked_images(chats, missing, checked_file, store=None, saved=()):
    """A missing path is covered only when each referring chat contains image data."""
    covered = set()
    unresolved = set()
    for tid, chat in chats.items():
        needed = {p for value in chat['Paths'] if (p := Path(clean(value))) in missing and p.suffix.lower() in FORMATS}
        if not needed:
            continue
        found = set()
        for log in chat['Files']:
            scope = MessageScope()
            with open_rollout(checked_file(Path(log))) as stream:
                for line in stream:
                    record = json.loads(line)
                    if not isinstance(record, dict):
                        raise ValueError('Повреждена запись в истории чата.')
                    scopes = scope.advance(record)
                    message = record.get('payload') or {}
                    if record.get('type') != 'response_item' or not isinstance(message,dict) or message.get('role') != 'user':
                        continue
                    for index, original, data in image_parts(message.get('content'), needed, saved):
                        found.add(original)
                        if store is not None:
                            store(tid, scopes, index, original, data)
        covered.update(found)
        unresolved.update(needed - found)
    return covered - unresolved


class ImageVersions:
    def __init__(self, workspace):
        self.workspace = workspace
        self.by_path = {}
        self.by_scope = {}
        self.message_parts = {}
        self.written = 0
        self.saved = {}

    def store(self, tid, scopes, index, original, data):
        fingerprint = hashlib.sha256(data).hexdigest()
        versions = self.by_path.setdefault(original, {})
        current = self.saved.get(original)
        if current and current[0] == fingerprint:
            versions[fingerprint] = current[1]
        if fingerprint not in versions:
            identity = str(original).casefold() + '\0' + fingerprint
            key = hashlib.sha256(identity.encode('utf-8')).hexdigest()
            target = Path(child(self.workspace, str(Path('Изображения из чатов') / key / original.name)))
            physical = Path(io_path(target))
            physical.parent.mkdir(parents=True, exist_ok=True)
            with physical.open('xb') as out:
                out.write(data)
            if digest(physical) != fingerprint:
                raise ValueError('Ошибка проверки встроенного изображения: ' + original.name)
            versions[fingerprint] = target
            self.written += 1
        for scope in (*scopes, None):
            self.by_scope.setdefault((tid,scope,original), set()).add(versions[fingerprint])
        self.message_parts.setdefault((tid,scopes[0]),{})[index]=(original,versions[fingerprint])

    def local_paths(self, tid, scopes, values):
        if not scopes or not all(isinstance(value,str) for value in values):
            return None
        parts=self.message_parts.get((tid,scopes[0]),{})
        ordered=[parts[i] for i in sorted(parts)]
        if [p for p,_ in ordered]==[Path(clean(value)) for value in values]:
            return [str(target) for _,target in ordered]
        return None

    def reference(self, tid, scopes, original):
        for scope in (*scopes, None):
            candidates = self.by_scope.get((tid,scope,original))
            if candidates:
                return next(iter(candidates)) if len(candidates) == 1 else None
        return None

    def header_paths(self, tid, scopes, references):
        """Pair repeated entries in the desktop file list with images in message order."""
        parts = self.message_parts.get((tid, scopes[0]), {}) if scopes else {}
        positions = {}
        for i, (_, _, name) in enumerate(references):
            positions.setdefault(Path(clean(name)), []).append(i)
        replacements = {}
        for path, indices in positions.items():
            if len(indices) < 2:
                continue
            targets = [parts[i][1] for i in sorted(parts) if parts[i][0] == path]
            if len(indices) == len(targets):
                replacements.update(zip(indices, map(str, targets)))
        return replacements

    def content_paths(self, parts):
        matches = {}
        for index, original, data in image_parts(parts, self.by_path, self.saved):
            target = self.by_path[original].get(hashlib.sha256(data).hexdigest())
            if target:
                matches[index] = (original, target)
        return matches
