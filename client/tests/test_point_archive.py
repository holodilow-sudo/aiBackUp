import hashlib
import contextlib
import io
import json
from pathlib import Path
import tempfile
import unittest
import sys
import zipfile

sys.path.insert(0, str(Path(__file__).resolve().parents[1] / 'Discovery'))
from point_archive import run


class PointArchiveTest(unittest.TestCase):
    def setUp(self):
        self.temp = tempfile.TemporaryDirectory()
        self.addCleanup(self.temp.cleanup)
        root = Path(self.temp.name)
        self.raw, self.point, self.target = (root / n for n in ('raw', 'point', 'target'))
        for p in (self.raw, self.point, self.target):
            p.mkdir()
        self.data = 'Тест проекта\n'.encode('utf-8') * 24000
        self.name = 'work_01/Проект/файл.txt'
        source = self.raw / self.name
        source.parent.mkdir(parents=True)
        source.write_bytes(self.data)
        self.manifest = dict(Directories=['work_01/Проект/Пустая'], Files=[dict(
            Path=self.name, Bytes=len(self.data), Sha256=hashlib.sha256(self.data).hexdigest())])
        self.save_manifest()
        self.size = run(dict(Mode='pack', Root=self.raw, Target=self.point))
        self.volume = next((self.point / 'archives').glob('*.zip'))

    def save_manifest(self):
        for folder in (self.raw, self.point):
            (folder/'manifest.json').write_text(json.dumps(self.manifest), encoding='utf-8')

    def test_roundtrip(self):
        self.assertLess(self.size, len(self.data))
        run(dict(Mode='unpack', Root=self.point, Target=self.target))
        self.assertEqual((self.target/self.name).read_bytes(), self.data)
        self.assertTrue((self.target/'work_01/Проект/Пустая').is_dir())

    def test_verified_progress_for_new_and_reused_volumes(self):
        for previous in (None, self.point):
            folder=self.target/('new' if previous is None else 'reused')
            folder.mkdir()
            status=io.StringIO()
            with contextlib.redirect_stderr(status):
                run(dict(Mode='pack', Root=self.raw, Target=folder, Previous=previous, Progress=True))
            samples=[json.loads(line[2:]) for line in status.getvalue().splitlines()]
            self.assertEqual(samples[0]['WrittenBytes'],0)
            self.assertEqual(samples[-1]['WrittenBytes'],len(self.data))
            self.assertEqual(samples[-1]['WrittenFiles'],1)
            (folder/'manifest.json').write_bytes((self.raw/'manifest.json').read_bytes())
            self.assertGreater(run(dict(Mode='verify', Root=folder)),0)

    def test_corruption_rejected_and_damaged_baseline_rebuilt(self):
        with zipfile.ZipFile(self.volume, 'w') as archive:
            archive.writestr(self.name, b'?' * len(self.data))
        with self.assertRaisesRegex(ValueError, 'SHA-256'):
            run(dict(Mode='verify', Root=self.point))
        new = self.target/'new'
        new.mkdir()
        run(dict(Mode='pack', Root=self.raw, Target=new, Previous=self.point))
        (new/'manifest.json').write_bytes((self.raw/'manifest.json').read_bytes())
        self.assertGreater(run(dict(Mode='verify', Root=new)), 0)

    def test_unrelated_zip_member_cannot_escape(self):
        with zipfile.ZipFile(self.volume, 'w') as archive:
            archive.writestr('../outside', self.data)
        with self.assertRaises(ValueError):
            run(dict(Mode='unpack', Root=self.point, Target=self.target))
        self.assertFalse((self.target.parent/'outside').exists())

    def test_manifest_cannot_escape(self):
        self.manifest['Directories'] = ['work_01/../../outside']
        self.save_manifest()
        with self.assertRaises(ValueError):
            run(dict(Mode='unpack', Root=self.point, Target=self.target))
        self.assertFalse((self.target.parent/'outside').exists())


if __name__ == '__main__':
    unittest.main()
