import ctypes as ct
import io
from functools import lru_cache
from pathlib import Path


class Buffer(ct.Structure):
    _fields_=[('data',ct.c_void_p),('size',ct.c_size_t),('pos',ct.c_size_t)]


@lru_cache(maxsize=1)
def decoder():
    lib=ct.CDLL(str(Path(__file__).with_name('libzstd.dll')))
    for name,result,args in [
        ('ZSTD_createDStream',ct.c_void_p,[]),('ZSTD_freeDStream',ct.c_size_t,[ct.c_void_p]),
        ('ZSTD_initDStream',ct.c_size_t,[ct.c_void_p]),('ZSTD_isError',ct.c_uint,[ct.c_size_t]),
        ('ZSTD_decompressStream',ct.c_size_t,[ct.c_void_p,ct.POINTER(Buffer),ct.POINTER(Buffer)])]:
        f=getattr(lib,name);f.argtypes=args;f.restype=result
    return lib


class ZstdReader(io.RawIOBase):
    def __init__(self,path):
        super().__init__()
        self.source=None
        self.handle=None
        self.lib=decoder()
        try:
            self.source=path.open('rb')
            self.handle=self.lib.ZSTD_createDStream()
            if not self.handle:raise MemoryError()
            self.remaining=self.lib.ZSTD_initDStream(self.handle)
            self.input=Buffer()
        except BaseException:
            self.close();raise

    def readable(self):return True

    def readinto(self,data):
        if not len(data):return 0
        out=Buffer(ct.addressof((ct.c_char*len(data)).from_buffer(data)),len(data),0)
        while not out.pos:
            if self.input.pos==self.input.size:
                self.chunk=self.source.read(131072)
                if not self.chunk and self.remaining==0:return 0
                self.input=Buffer(ct.cast(ct.c_char_p(self.chunk),ct.c_void_p),len(self.chunk),0)
            self.remaining=self.lib.ZSTD_decompressStream(self.handle,ct.byref(out),ct.byref(self.input))
            if self.lib.ZSTD_isError(self.remaining) or (not self.chunk and not out.pos and self.remaining):
                raise OSError('Повреждён сжатый файл истории Codex.')
        return out.pos

    def close(self):
        if self.handle:self.lib.ZSTD_freeDStream(self.handle);self.handle=None
        if self.source:self.source.close()
        super().close()


def open_rollout(path):
    if path.suffix.lower()=='.zst' and __import__('os').name!='nt':
        import zstandard
        return zstandard.open(path, 'rb')
    return io.BufferedReader(ZstdReader(path),131072) if path.suffix.lower()=='.zst' else path.open('rb')
