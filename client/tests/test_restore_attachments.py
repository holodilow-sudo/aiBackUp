import sys
import tempfile
import unittest
from pathlib import Path
from types import SimpleNamespace

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Discovery'))
from restore_files import Files
from restore_sidebar import Sidebar
from restore_archive import digest


class AttachmentRestore(unittest.TestCase):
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
            chats = {tid: dict(Title=tid, Attachments=[doc], Project='', Guardian=False, MetadataOnly=False)
                     for tid in ('readable', 'broken')}
            skips = [dict(ChatId='readable', Path=doc), dict(ChatId='broken', Path=str(root/'rollout.jsonl'))]
            snap = SimpleNamespace(profile=root/'codex', entries={}, dbfiles=[], projects={}, chats=chats,
                                   manifest={'Skipped': skips}, original=lambda p: p)
            sidebar = Sidebar(snap, root/'profile')
            self.assertEqual(list(sidebar.chats), ['readable'])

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
