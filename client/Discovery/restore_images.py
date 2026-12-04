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


def user_images(record, needed):
    if not isinstance(record,dict):
        raise ValueError('Повреждена запись в истории чата.')
    message = record.get('payload')
    if record.get('type') != 'response_item' or not isinstance(message, dict) or message.get('role') != 'user':
        return
    parts = message.get('content')
    if not isinstance(parts, list):
        return
    for marker, image in zip(parts, parts[1:]):
        if not isinstance(marker, dict) or not isinstance(image, dict):
            continue
        if marker.get('type') != 'input_text' or image.get('type') != 'input_image':
            continue
        text = marker.get('text')
        match = IMAGE_TAG.fullmatch(text) if isinstance(text, str) else None
        if not match:
            continue
        path = Path(clean(match['path']))
        if path not in needed:
            continue
        url = image.get('image_url')
        if not isinstance(url, str) or not url.startswith('data:'):
            continue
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
        yield path, data


def checked_images(chats, missing, checked_file, store=None):
    """Prove that each referring chat carries the same named image, even in a subset backup."""
    hashes = {}
    unresolved = set()
    for chat in chats.values():
        needed = {p for value in chat['Paths'] if (p := Path(clean(value))) in missing and p.suffix.lower() in FORMATS}
        if not needed:
            continue
        found = set()
        for log in chat['Files']:
            with open_rollout(checked_file(Path(log))) as stream:
                for line in stream:
                    for original, data in user_images(json.loads(line), needed):
                        fingerprint = hashlib.sha256(data).hexdigest()
                        found.add(original)
                        if original in hashes:
                            if hashes[original] != fingerprint:
                                raise ValueError('В истории есть разные изображения для одного пути: ' + str(original))
                            continue
                        if store is not None:
                            store(original, data, fingerprint)
                        hashes[original] = fingerprint
        unresolved.update(needed - found)
    return hashes.keys() - unresolved


def recover_images(snap, workspace, chats, missing):
    targets = {}
    def store(original, data, fingerprint):
        key = hashlib.sha256(str(original).casefold().encode('utf-8')).hexdigest()[:20]
        target = Path(child(workspace, str(Path('Изображения из чатов') / key / original.name)))
        physical = Path(io_path(target))
        physical.parent.mkdir(parents=True, exist_ok=True)
        with physical.open('xb') as out:
            out.write(data)
        if digest(physical) != fingerprint:
            raise ValueError('Ошибка проверки встроенного изображения: ' + original.name)
        targets[original] = target
    verified = checked_images(chats, missing, snap.check, store)
    return {p:targets[p] for p in verified}
