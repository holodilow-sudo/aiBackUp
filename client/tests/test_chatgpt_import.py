import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
import zipfile

sys.path.insert(0,str(Path(__file__).resolve().parents[1]/'Discovery'))
from chatgpt_import import run
from chatgpt_export import short_name


def row(parent,role,text,**metadata):
    return {'parent':parent,'message':{'author':{'role':role},'create_time':1700000000,
        'content':{'parts':[text]},'metadata':metadata}}


class ExportTest(unittest.TestCase):
    def setUp(self):
        tmp=tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root=Path(tmp.name)
        self.src=self.root/'ChatGPT.zip'
        self.point=self.root/'point'
        self.nodes={
            'root':{'parent':None,'message':None},
            's':row('root','system','not user text'),
            'h':row('s','assistant','hidden message',is_visually_hidden_from_conversation=True),
            'u':row('h','user','запрос',attachments=[{'id':'file-111','name':'счёт.pdf'}]),
            'a':row('u','assistant','первый ответ'),
            'b':row('u','assistant','иной ответ')}
        self.first={'id':'one','title':'План','mapping':self.nodes,'current_node':'a'}
        self.second={'id':'two','title':'Другой','mapping':{'1':row(None,'user','unselected text')}}
        self.write()

    def write(self,add_file=True):
        with zipfile.ZipFile(self.src,'w') as archive:
            for i,data in enumerate((self.first,self.second)):
                archive.writestr('folder/conversations-'+str(i)+'.json',json.dumps([data]))
            if add_file:archive.writestr('files/file-111-счёт.pdf',b'content')
            archive.writestr('extra',b'not selected')

    def index(self):
        return run(dict(Mode='list',Zip=str(self.src)))

    def prepare(self,catalog=None):
        data=catalog or self.index()
        return run(dict(Mode='prepare',Zip=str(self.src),Digest=data['Digest'],
                        Keys=[data['Chats'][0]['Key']],Point=str(self.point)))

    def test_selected_chat_preserves_both_branches_and_one_document(self):
        old=self.src.read_bytes()
        listing=self.index()
        self.assertEqual(len(listing['Chats']),2)
        chat=listing['Chats'][0]
        self.assertEqual((chat['Messages'],chat['Files'],chat['Branches']),(3,1,2))
        info=self.prepare(listing)
        self.assertEqual(info['Warnings'],[])
        self.assertEqual(self.src.read_bytes(),old)
        self.assertEqual(info['Digest'],hashlib.sha256((self.point/'manifest.json').read_bytes()).hexdigest())
        target=list((self.point/'work_01').rglob('*.pdf'))
        self.assertEqual(len(target),1)
        self.assertEqual(target[0].read_bytes(),b'content')
        answers=[]
        for path in (self.point/'codex/sessions').glob('*.jsonl'):
            text=path.read_text(encoding='utf8')
            for forbidden in ('not user text','unselected text','hidden message'):
                self.assertNotIn(forbidden,text)
            events=[json.loads(line)['payload'] for line in text.splitlines()]
            self.assertTrue(events[0]['cli_version'])
            self.assertIn('запрос',events[3]['message'])
            answers.append(events[-1]['last_agent_message'])
        self.assertCountEqual(answers,['первый ответ','иной ответ'])

    def test_missing_attachment_keeps_text(self):
        self.write(False)
        self.assertEqual(self.index()['Chats'][0]['Missing'],1)
        self.assertIn('счёт.pdf',self.prepare()['Warnings'][0])
        self.assertEqual(len(list((self.point/'codex/sessions').glob('*.jsonl'))),2)

    def test_bad_index_or_changed_export_never_imported(self):
        before=self.index()
        self.write(False)
        with self.assertRaisesRegex(ValueError,'изменился'):self.prepare(before)
        self.assertFalse(self.point.exists())
        with zipfile.ZipFile(self.src,'w') as z:z.writestr('conversations.json','[{}')
        with self.assertRaises(ValueError):self.index()
        with zipfile.ZipFile(self.src,'w') as z:z.writestr('chat.html','text')
        with self.assertRaisesRegex(ValueError,'conversations'):self.index()

    def test_different_id_does_not_substitute_same_name(self):
        self.write(False)
        with zipfile.ZipFile(self.src,'a') as z:
            z.writestr('folder/file-222-счёт.pdf',b'other')
            z.writestr('счёт.pdf',b'other')
        self.assertEqual(self.index()['Chats'][0]['Missing'],1)
        self.assertIn('счёт.pdf',self.prepare()['Warnings'][0])
        self.assertFalse(list((self.point/'work_01').rglob('*.pdf')))

    def test_generated_image_in_tool_result(self):
        self.nodes['image']=row('a','tool',{'content_type':'image_asset_pointer',
            'asset_pointer':'sediment://file_abc','name':'фото.png'})
        self.first['current_node']='image'
        self.write()
        with zipfile.ZipFile(self.src,'a') as z:z.writestr('images/file_abc.png',b'image')
        self.assertEqual(self.index()['Chats'][0]['Files'],2)
        self.assertEqual(self.prepare()['Warnings'],[])
        self.assertEqual([x.read_bytes() for x in (self.point/'work_01').rglob('*.png')],[b'image'])

    def test_cycles_are_rejected(self):
        self.nodes['u']['parent']='b'
        self.write()
        with self.assertRaises(ValueError):self.index()

    def test_filenames_are_local_to_the_point(self):
        self.assertEqual(short_name('../dir/folder/item.pdf'),'item.pdf')
        self.assertNotIn(':',short_name('abc:bad'))
        self.assertNotEqual(short_name('CON.txt').upper(),'CON.TXT')
        self.nodes['u']['message']['metadata']['attachments'][0]['name']='../../outside.pdf'
        self.write()
        self.prepare()
        self.assertEqual(len(list((self.point/'work_01').rglob('outside.pdf'))),1)
        self.assertFalse((self.root/'outside.pdf').exists())
