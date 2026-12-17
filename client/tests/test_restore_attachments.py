import sys
import json
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Discovery'))
from restore_files import Files
from restore_sidebar import Sidebar
from restore_archive import digest
import import_codex
from import_codex import prepare_rollouts


class AttachmentRestore(unittest.TestCase):
    def test_links_in_every_copy_of_the_final_answer_follow_the_restored_file(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            origin = root/'old'
            work = root/'archive'/'work_01'
            doc = origin/'Счёт за июнь.pdf'
            snap = SimpleNamespace(root=work.parent, profile=work.parent/'codex', sources={origin:work},
                directories=set(), entries={work/doc.name:{}}, links={},
                saved=lambda p: work/doc.name if Path(p)==doc else None)
            files = Files(snap,root/'new',{}, {})
            text = 'Сумма [в счёте](<'+doc.as_posix()+'>). [Справка](https://example.org/a%20b)'
            expected = text.replace(doc.as_posix(),Path(files.mapped(str(doc))).as_posix())
            for key in ('text','message','last_agent_message','lastAgentMessage'):
                actual = files.structured({'payload':{key:text}}, {}, tid='chat')
                self.assertEqual(actual['payload'][key],expected,key)
            self.assertEqual(files.structured({'description':text},{}),{'description':text})
            self.assertEqual(files.wanted,{doc})

    def test_partial_audit_indexes_material_once_and_preserves_chat_owners(self):
        root=Path('C:/backup-test')
        media=root/'codex'/'attachments'/'a'/'b'/'example.jpg'
        chats={tid:dict(Title=tid, Files=[], History=[], Project=None, MetadataOnly=False,
                        Paths=[str(root/('missing-'+tid+'.txt'))]) for tid in ('a','b')}
        class CountIterations(dict):
            passes=0
            def __iter__(self):
                self.passes+=1
                return super().__iter__()
        entries=CountIterations({media:{}})
        snap=SimpleNamespace(root=root,profile=root/'codex',sources={},links={},entries=entries,
                             directories=set(),issues=[],manifest={},saved=lambda p:None,
                             original=lambda p:None,check=lambda p:p)
        indexed=Files.thread_material(snap,chats.keys())
        self.assertEqual(indexed,{'a':[media],'b':[media]})
        entries.passes=0
        self.addCleanup(setattr,import_codex,'Sidebar',import_codex.Sidebar)
        import_codex.Sidebar=lambda *args,**kwargs: SimpleNamespace(chats=chats,file_projects={})
        result=import_codex.audit_backup(snap,{})
        self.assertEqual(entries.passes,1)
        self.assertEqual({(i['ChatId'],Path(i['Path']).name) for i in result['Skipped']},
                         {('a','missing-a.txt'),('b','missing-b.txt')})

    def test_fork_keeps_its_own_header_and_checks_inherited_headers(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp).resolve()
            source = root/'source.jsonl'
            snap = SimpleNamespace(entries={source:{'Sha256':'verified'}}, check=lambda path: path)
            files = SimpleNamespace(structured=lambda obj, ids, **kwargs: obj.copy())
            chats = {'child':dict(Archived=False, Files=[str(source)], Title='Ветка')}
            child = {'type':'session_meta','payload':{'id':'child','forked_from_id':'parent'}}
            for other in ('parent','unrelated'):
                pending = root/other
                pending.mkdir()
                lines = [child, {'type':'session_meta','payload':{'id':other}}]
                source.write_text(''.join(json.dumps(obj)+'\n' for obj in lines),encoding='utf-8')
                args = (root,pending,snap,chats,{'child':'child'},files,lambda *a, **k: None)
                if other=='unrelated':
                    with self.assertRaisesRegex(ValueError,'Идентификатор'):
                        prepare_rollouts(*args)
                else:
                    _, _, headers, staged = prepare_rollouts(*args)
                    self.assertEqual(headers['child'],child['payload'])
                    self.assertEqual(next(iter(staged.values())).read_bytes(),source.read_bytes())

    def test_missing_document_is_reported_with_its_chat(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            missing = str(root / 'documents' / 'договор.docx')
            snap = SimpleNamespace(root=root, profile=root/'codex', sources={}, directories=set(),
                                   entries={}, links={}, manifest={}, saved=lambda path: None, check=None)
            chat = dict(Title='Договор', Paths=[missing], Attachments=[missing], MetadataOnly=False, Files=[])
            files = Files(snap, root/'restored', {'abc': chat}, {})
            files.recover_chat_images({'abc': chat})
            files.materialize(lambda *args, **kwargs: None)
            self.assertEqual(files.restore_omissions(), ['«Договор» · ' + missing])

    def test_pick_chat_when_only_attachment_was_skipped_during_backup(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            doc = str(root/'Downloads'/'утерянный.pdf')
            chats = {tid: dict(Title=tid, Attachments=[doc], Project='', Guardian=False, MetadataOnly=False,
                               Files=[str(root/(tid+'.jsonl'))]) for tid in ('readable', 'partial', 'broken')}
            chats['broken'].update(Files=[], MissingRollout=str(root/'rollout.jsonl'))
            skips = [dict(ChatId='readable', Path=doc), dict(ChatId='partial', Path=str(root/'project'/'deps')),
                     dict(ChatId='broken', Path=str(root/'rollout.jsonl'))]
            snap = SimpleNamespace(profile=root/'codex', entries={}, dbfiles=[], projects={}, chats=chats,
                                   manifest={'Skipped': skips}, original=lambda p: p)
            sidebar = Sidebar(snap, root/'profile')
            self.assertEqual(list(sidebar.chats), ['readable', 'partial'])

    def test_attachment_listed_in_manifest_but_absent_from_storage(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            base = root/'archive'/'work_01'
            base.mkdir(parents=True)
            original = root/'Downloads'
            missing = original/'отсутствует.pdf'
            saved = original/'сохранено.pdf'
            (base/saved.name).write_bytes(b'checked contents')
            entries = {base/missing.name: {'Bytes': 1, 'Sha256': '0'*64},
                       base/saved.name: {'Bytes': 16, 'Sha256': digest(base/saved.name)}}
            def saved_path(p):
                target = base/Path(p).name
                return target if target in entries else None
            snap = SimpleNamespace(root=base.parent, profile=base.parent/'codex', sources={original:base},
                                   directories=set(), entries=entries, links={}, manifest={}, saved=saved_path,
                                   original=lambda p: original/p.name, check=None)
            chat = dict(Title='Аудит', Paths=[str(missing), str(saved)], Attachments=[str(missing),str(saved)],
                        MetadataOnly=False, Files=[])
            files = Files(snap, root/'restored', {'abc': chat}, {})
            files.recover_chat_images({'abc': chat})
            files.materialize(lambda *args, **kwargs: None)
            self.assertEqual(files.restore_omissions(), ['«Аудит» · ' + str(missing)])
            self.assertEqual(Path(files.mapped(str(saved))).read_bytes(), b'checked contents')
            self.assertEqual(files.verified_files, 1)
            (base/saved.name).write_bytes(b'corrupt')
            with self.assertRaisesRegex(ValueError, 'проверки файла'):
                files.materialize(lambda *args, **kwargs: None)

    def test_missing_working_directory_still_stops_restore(self):
        with tempfile.TemporaryDirectory() as temp:
            root = Path(temp)
            missing = str(root/'workspace')
            snap = SimpleNamespace(root=root, profile=root/'codex', sources={}, directories=set(),
                                   entries={}, links={}, saved=lambda path: None)
            chat = dict(Title='Договор', Paths=[missing], CurrentCwd=missing, MetadataOnly=False)
            with self.assertRaisesRegex(ValueError, 'рабочая папка'):
                Files(snap, root/'restored', {'abc': chat}, {})


if __name__ == '__main__':
    unittest.main()
