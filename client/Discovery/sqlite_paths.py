import os
from pathlib import Path
from urllib.parse import quote

from links import clean, io_path


def readonly_uri(path, immutable=False):
    name = Path(clean(str(path))).as_posix()
    options = '?mode=ro' + ('&immutable=1' if immutable else '')
    if os.name == 'nt' and len(name) >= 248:
        name = Path(io_path(clean(str(path)))).as_posix()
        options += '&vfs=win32-longpath'
    prefix = 'file://' if name.startswith('//') else 'file:///' if os.name == 'nt' else 'file:'
    return prefix + quote(name, safe='/:') + options
