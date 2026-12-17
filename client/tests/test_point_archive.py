import hashlib
import contextlib
import errno
import io
import json
from pathlib import Path
import tempfile
import unittest
import sys
import zipfile
import zlib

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
        with zipfile.ZipFile(self.volume) as archive:
            self.assertEqual(archive.getinfo(self.name).compress_type,zipfile.ZIP_DEFLATED)
        run(dict(Mode='unpack', Root=self.point, Target=self.target))
        self.assertEqual((self.target/self.name).read_bytes(), self.data)
        self.assertTrue((self.target/'work_01/Проект/Пустая').is_dir())

    def test_stored_volume_is_readable_but_recompressed_in_next_backup(self):
        with zipfile.ZipFile(self.volume, 'w', compression=zipfile.ZIP_STORED) as archive:
            archive.writestr(self.name,self.data)
        run(dict(Mode='verify', Root=self.point))
        new = self.target/'new'
        new.mkdir()
        run(dict(Mode='pack', Root=self.raw, Target=new, Previous=self.point))
        with zipfile.ZipFile(new/'archives'/self.volume.name) as archive:
            entry=archive.getinfo(self.name)
            self.assertEqual(entry.compress_type,zipfile.ZIP_DEFLATED)
            self.assertLess(entry.compress_size,entry.file_size)
            self.assertEqual(archive.read(entry),self.data)
        with zipfile.ZipFile(self.volume) as archive:
            self.assertEqual(archive.getinfo(self.name).compress_type,zipfile.ZIP_STORED)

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

    def test_deflate_damage_is_not_reused(self):
        with zipfile.ZipFile(self.volume) as archive:
            member = archive.infolist()[0]
            start = member.header_offset + 30 + len(member.filename.encode('utf-8')) + len(member.extra)
        data = bytearray(self.volume.read_bytes())
        data[start] |= 6  # Invalid DEFLATE block, with the ZIP directory and length intact.
        self.volume.write_bytes(data)
        with self.assertRaises((zlib.error, zipfile.BadZipFile)):
            run(dict(Mode='verify', Root=self.point))
        with contextlib.redirect_stderr(io.StringIO()):
            run(dict(Mode='pack', Root=self.raw, Target=self.target, Previous=self.point, Progress=True))
        (self.target/'manifest.json').write_bytes((self.raw/'manifest.json').read_bytes())
        self.assertGreater(run(dict(Mode='verify', Root=self.target)), 0)
        self.assertEqual(self.volume.read_bytes(), data)

    def test_out_of_space_during_streaming_write(self):
        original = zipfile._ZipWriteFile.write

        def fail_after_write(stream, data):
            original(stream, data)
            raise OSError(errno.ENOSPC, 'disk full')

        try:
            zipfile._ZipWriteFile.write = fail_after_write
            with contextlib.redirect_stderr(io.StringIO()), self.assertRaises(OSError) as exc:
                run(dict(Mode='pack', Root=self.raw, Target=self.target, Progress=True, Inventory=True))
            self.assertEqual(exc.exception.errno, errno.ENOSPC)
        finally:
            zipfile._ZipWriteFile.write = original
        self.assertGreater(run(dict(Mode='verify', Root=self.point)), 0)
        retry = self.target/'retry'
        retry.mkdir()
        with contextlib.redirect_stderr(io.StringIO()):
            index = run(dict(Mode='pack', Root=self.raw, Target=retry, Progress=True, Inventory=True))
        volume = next((retry/'archives').glob('*.zip'))
        info = volume.stat()
        self.assertEqual(index, {volume.name: [info.st_size, info.st_mtime_ns // 100]})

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
