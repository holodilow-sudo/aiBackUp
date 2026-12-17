"""Read local ChatGPT data exports. Only explicitly referenced ZIP members are eligible."""
from collections import defaultdict
from pathlib import PureWindowsPath
import hashlib
import io
import json
import re
import zipfile

from links import io_path

INDEX = re.compile(r'conversations(?:[-_]\d+)?\.json', re.I)
FILE_ID = re.compile(r'(file[-_][a-zA-Z0-9]+)(?:[-_. ]|$)', re.I)
IMAGE = re.compile(r'^(?:file-service|sediment)://([^/?#]+)', re.I)


def short_name(value):
    name = PureWindowsPath(str(value or '')).name
    name = re.sub(r'[<>:"/\\|?*\x00-\x1f]', '_', name).strip(' .')
    if not name or PureWindowsPath(name).is_reserved():
        name = 'Вложение_' + name
    # Leave room for the staging path and suffix, including non-BMP names.
    if len(name.encode('utf-16-le')) > 320:
        name = name[:80] + PureWindowsPath(name).suffix[:16]
    return name


def asset_id(pointer):
    match = IMAGE.match(str(pointer or ''))
    return match[1] if match else ''


def message_data(row):
    msg = row.get('message') or {}
    role = (msg.get('author') or {}).get('role')
    meta = msg.get('metadata') or {}
    content = msg.get('content') or {}
    if role not in ('user', 'assistant', 'tool') or meta.get('is_visually_hidden_from_conversation'):
        return
    if role == 'assistant' and msg.get('recipient') not in (None, '', 'all'):
        return
    if content.get('content_type') in ('thoughts','reasoning_recap','model_editable_context','user_editable_context'):
        return
    refs = {}
    for item in meta.get('attachments') or []:
        if isinstance(item,dict):
            key = item.get('id') or item.get('file_id') or asset_id(item.get('asset_pointer'))
            if key or item.get('name'):
                refs[str(key or item['name'])] = (str(key or ''),item.get('name') or item.get('filename'))
    texts = []
    for part in content.get('parts') or [content]:
        if isinstance(part,str):
            texts.append(part)
        elif isinstance(part,dict):
            if isinstance(part.get('text'),str):
                texts.append(part['text'])
            key = asset_id(part.get('asset_pointer'))
            if key:
                refs.setdefault(key,(key,part.get('name')))
    if role=='tool':
        # A generated image can be exported as a tool result. Never replay a tool call.
        if refs:
            return 'assistant','',list(refs.values()),msg.get('create_time')
        return
    if any(texts) or refs:
        return role, '\n'.join(texts), list(refs.values()), msg.get('create_time')


def conversations(archive, index):
    # Stream one conversation at a time even when the export spans multiple large files.
    with archive.open(index) as raw, io.TextIOWrapper(raw,encoding='utf-8-sig') as source:
        decoder = json.JSONDecoder()
        buf = ''
        def more():
            nonlocal buf
            chunk = source.read(256 * 1024)
            buf += chunk
            return bool(chunk)
        def first():
            nonlocal buf
            while not buf.lstrip():
                buf = ''
                if not more():
                    return ''
            buf = buf.lstrip()
            return buf[0]
        if first()!='[':
            raise ValueError('Ожидался список чатов в conversations.json.')
        buf = buf[1:]
        if first()!=']':
            while True:
                if first()!='{':
                    raise ValueError('Некорректная запись чата в экспорте.')
                while True:
                    try:
                        obj,pos = decoder.raw_decode(buf)
                        break
                    except json.JSONDecodeError:
                        if len(buf)>128*1024*1024 or not more():
                            raise ValueError('Запись чата слишком велика или файл истории повреждён.') from None
                buf = buf[pos:]
                yield obj
                if first()==']':
                    break
                if first()!=',':
                    raise ValueError('Не удалось прочитать список чатов.')
                buf = buf[1:]
        buf = buf[1:]
        if first():
            raise ValueError('Лишние данные в конце списка чатов.')


class Export:
    def __init__(self,path):
        self.path = io_path(path)

    def __enter__(self):
        self.zip = zipfile.ZipFile(self.path)
        try:
            self.by_id = defaultdict(list)
            self.by_name = defaultdict(list)
            self.indices = []
            fingerprint = hashlib.sha256()
            for item in self.zip.infolist():
                if item.is_dir():
                    continue
                name = PureWindowsPath(item.filename).name
                fingerprint.update(json.dumps([item.filename,item.CRC,item.file_size]).encode())
                if INDEX.fullmatch(name):
                    self.indices.append(item)
                    continue
                match = FILE_ID.match(name)
                if match:
                    self.by_id[match[1].casefold()].append(item)
                self.by_name[name.casefold()].append(item)
            if not self.indices:
                raise ValueError('В ZIP нет файла conversations.json. Выберите экспорт данных ChatGPT.')
            self.digest = fingerprint.hexdigest()
            return self
        except Exception:
            self.zip.close()
            raise

    def __exit__(self,*args):
        self.zip.close()

    def find(self,key,name):
        matches = self.by_id.get(key.casefold(),[]) if key else []
        if not matches and key:
            matches = self.by_name.get((key+'-'+str(name or '')).casefold(),[])
        if not matches and not key and name:
            matches = self.by_name.get(PureWindowsPath(name).name.casefold(),[])
        if len(matches)>1 and name:
            matches = [m for m in matches if PureWindowsPath(m.filename).name.casefold()==(key+'-'+name).casefold()]
        return matches[0] if len(matches)==1 else None

    def chats(self,keys=None):
        for part,index in enumerate(self.indices):
            for number,record in enumerate(conversations(self.zip,index)):
                key = str(part)+'-'+str(number)
                if keys is not None and key not in keys:
                    continue
                if not isinstance(record,dict) or not record.get('mapping'):
                    continue
                chat = Chat(record,key,self)
                if chat.branches:
                    yield chat


class Chat:
    def __init__(self,record,key,export):
        self.key = key
        self.title = ' '.join(str(record.get('title') or 'Без названия').split())[:500] or 'Без названия'
        self.created = record.get('create_time') or record.get('update_time')
        self.original = str(record.get('conversation_id') or record.get('id') or export.digest+key)
        mapping = record['mapping']
        self.messages = {}
        self.assets = {}
        parents = {}
        for node,row in mapping.items():
            parent = row.get('parent')
            parents[node] = parent
            parsed = message_data(row)
            if parsed is None:
                continue
            role,text,refs,when = parsed
            attached = []
            for token,name in refs:
                label = token or name
                if label not in self.assets:
                    member = export.find(token,name)
                    if not name and member:
                        name = PureWindowsPath(member.filename).name.removeprefix(token+'-')
                    self.assets[label] = (short_name(name or token),member)
                attached.append(label)
            self.messages[node] = (role,text,attached,when)
        self.branches = []
        current = record.get('current_node')
        non_leaves = set(parents.values())
        ends = [node for node in parents if node not in non_leaves]
        if current in parents:
            ends = [current]+[node for node in ends if node!=current]
        seen = set()
        covered = set()
        for end in ends:
            chain = []
            visited = set()
            while end is not None:
                if end in visited or end not in parents:
                    raise ValueError('Нарушена последовательность сообщений в чате «'+self.title+'».')
                visited.add(end)
                if end in self.messages:
                    chain.append(end)
                end = parents[end]
            covered.update(visited)
            if chain and chain[0] not in seen:
                self.branches.append(chain[::-1])
                seen.add(chain[0])
        if covered!=parents.keys():
            raise ValueError('Не все сообщения удалось связать в чате «'+self.title+'».')

    def summary(self):
        missing = sum(item is None for name,item in self.assets.values())
        return dict(Key=self.key,Title=self.title,Messages=len(self.messages),Files=len(self.assets)-missing,
                    Missing=missing,Branches=len(self.branches))
