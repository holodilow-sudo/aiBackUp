import base64
import hashlib
import json
from pathlib import Path
import sys
import tempfile
from types import SimpleNamespace
import unittest

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Discovery'))
from restore_files import Files
from restore_images import MessageScope, checked_images


class ImageVersionsTest(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name).resolve()
        self.original = self.root / 'Downloads' / 'Instagram.jpg'
        self.first = bytes.fromhex('ffd8ff') + b'first'
        self.second = bytes.fromhex('ffd8ff') + b'second'
        self.chats = {}
        self.snapshot = SimpleNamespace(root=self.root, profile=self.root/'codex', sources={},
            directories=set(), entries={}, links={}, manifest={}, check=lambda path: path, saved=lambda path: None)

    def record(self, *images):
        parts = []
        for data in images:
            parts += [dict(type='input_text',text=f'<image path="{self.original}">'),
                      dict(type='input_image',image_url='data:image/jpeg;base64,' + base64.b64encode(data).decode())]
        return dict(type='response_item',payload=dict(role='user',content=parts))

    def chat(self, name, records):
        log = self.root / (name + '.jsonl')
        log.write_text(''.join(json.dumps(record)+'\n' for record in records),encoding='utf-8')
        self.chats[name] = dict(Title=name,Paths=[str(self.original)],Attachments=[str(self.original)],
                                Files=[str(log)],MetadataOnly=False)

    def restore(self):
        files = Files(self.snapshot, self.root/'restored', self.chats, {})
        files.recover_chat_images(self.chats)
        return files

    def test_multiple_versions_in_one_message_and_local_images(self):
        record = self.record(self.first,self.second,self.first)
        self.chat('selected',[record])
        files = self.restore()
        self.assertEqual(files.verified_files,2)
        scopes = MessageScope().advance(record)
        rewritten = files.structured(record, {}, tid='selected', scopes=scopes)
        locals_event = {'local_images':[str(self.original)]*3}
        paths = files.structured(locals_event,{},tid='selected',scopes=scopes)['local_images']
        for idx,(path,data) in enumerate(zip(paths,(self.first,self.second,self.first),strict=True)):
            self.assertEqual(Path(path).read_bytes(),data)
            self.assertIn(path,rewritten['payload']['content'][2*idx]['text'])

    def test_repeated_desktop_file_headers_keep_the_order_of_images(self):
        record = self.record(self.first, self.second)
        row = f'## Instagram.jpg: {self.original}\nImage attachment: true\n\n'
        header = '# Files mentioned by the user:\n\n' + row * 2 + '## My request:\nTest'
        record['payload']['content'].insert(0, dict(type='input_text', text=header))
        self.chat('selected', [record])
        files = self.restore()
        scopes = MessageScope().advance(record)
        event = files.structured({'message': header}, {}, tid='selected', scopes=scopes)
        rewritten = files.structured(record, {}, tid='selected', scopes=scopes)
        saved = rewritten['payload']['content'][0]['text']
        self.assertEqual(event['message'], saved)
        filenames = [Path(line.split(': ', 1)[1]) for line in saved.splitlines() if line.startswith('## Instagram.jpg:')]
        self.assertEqual([path.read_bytes() for path in filenames], [self.first, self.second])

    def test_turn_scoped_sqlite_reference_and_chat_scoped_versions(self):
        def turn(name):return dict(type='event_msg',payload=dict(type='task_started',turn_id=name))
        self.chat('a',[turn('one'),self.record(self.first),turn('two'),self.record(self.second)])
        self.chat('b',[self.record(self.second)])
        files=self.restore()
        for tid,scopes,data in [('a',('one',),self.first),('a',('two',),self.second),('b',(),self.second)]:
            obj=files.structured({'type':'localImage','path':str(self.original)},{},tid=tid,scopes=scopes)
            self.assertEqual(Path(obj['path']).read_bytes(),data)
        self.assertFalse(files.restore_omissions())

    def test_embedded_image_in_another_chat_does_not_cover_missing_owner(self):
        self.chat('есть',[self.record(self.first)])
        self.chat('нет',[])
        files=self.restore()
        self.assertEqual(files.restore_omissions(),['«нет» · '+str(self.original)])
        self.assertFalse(checked_images(self.chats,{self.original},self.snapshot.check))

    def test_available_file_keeps_current_version_and_older_message(self):
        self.chat('a',[self.record(self.first),self.record(self.second)])
        stored=self.root/'work_01'/'Instagram.jpg'
        stored.parent.mkdir()
        stored.write_bytes(self.second)
        self.snapshot.sources[self.original]=stored
        self.snapshot.entries[stored]={'Bytes':len(self.second),'Sha256':hashlib.sha256(self.second).hexdigest()}
        self.snapshot.saved=lambda path:stored if Path(path)==self.original else None
        self.snapshot.original=lambda path:self.original if path==stored else None
        files=self.restore()
        files.materialize(lambda *args,**kwargs:None)
        self.assertEqual(files.images.written,1)
        current=Path(files.mapped(str(self.original)))
        self.assertEqual(current.read_bytes(),self.second)
        for n,data in enumerate((self.first,self.second),1):
            recovered=files.saved_reference(str(self.original),'a',((None,n),))
            self.assertEqual(Path(recovered).read_bytes(),data)

    def test_damaged_embedded_bytes_do_not_count_as_recovered(self):
        record=self.record(b'not a JPEG')
        self.chat('a',[record])
        with self.assertRaisesRegex(ValueError,'Повреждено встроенное изображение'):
            self.restore()


if __name__ == '__main__':
    unittest.main()
