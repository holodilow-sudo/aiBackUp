"""Capture Windows name-surrogate links without traversing their contents."""
import json
import os
from pathlib import PureWindowsPath
import stat
import sys
if os.name=='nt':
    import _winapi
import base64
import hashlib
import subprocess
import tempfile

def encoded(script):
    return base64.b64encode(script.encode("utf-16-le")).decode("ascii")

def elevate_links(root, pending):
    # Elevation creates numbered entries only. The original user moves each
    # entry into its final location, with normal permissions and no overwrite.
    system = os.path.join(os.environ["SystemRoot"], "System32")
    shell = os.path.join(system, "WindowsPowerShell", "v1.0", "powershell.exe")
    with tempfile.TemporaryDirectory(prefix=".restore-links-", dir=io_path(root)) as stage:
        task = os.path.join(stage, "request.json")
        raw = json.dumps({"links":[{"target":value,"directory":directory} for path,value,directory in pending]}).encode("ascii")
        with open(task,"xb") as stream:
            stream.write(raw)
        location = base64.b64encode(task.encode("utf-8")).decode("ascii")
        command = r"""
$ErrorActionPreference='Stop'
$file=[Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__LOCATION__'))
$bytes=[IO.File]::ReadAllBytes($file)
if([BitConverter]::ToString([Security.Cryptography.SHA256]::Create().ComputeHash($bytes)).Replace('-','') -ne '__HASH__'){exit 13}
$items=(ConvertFrom-Json -InputObject ([Text.Encoding]::UTF8.GetString($bytes))).links
Add-Type -Namespace Restore -Name Win32 -MemberDefinition '[System.Runtime.InteropServices.DllImport("kernel32.dll",CharSet=System.Runtime.InteropServices.CharSet.Unicode,SetLastError=true,ExactSpelling=true)] public static extern byte CreateSymbolicLinkW(string path,string target,uint flags);'
$stage=[IO.Path]::GetDirectoryName($file)
for($i=0;$i -lt $items.Count;$i++){
    $entry=$items[$i]
    $name=[IO.Path]::Combine($stage,("link-"+$i))
    if([Restore.Win32]::CreateSymbolicLinkW($name,[string]$entry.target,[uint32]$entry.directory) -eq 0){exit ([Runtime.InteropServices.Marshal]::GetLastWin32Error())}
}
exit 0
""".replace("__LOCATION__", location).replace("__HASH__", hashlib.sha256(raw).hexdigest())
        launcher = r"""
$ErrorActionPreference='Stop'
try{
 $stage=[IO.Path]::GetDirectoryName([Text.Encoding]::UTF8.GetString([Convert]::FromBase64String('__LOCATION__')))
 $acl=[IO.Directory]::GetAccessControl($stage)
 $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User
 $rule=New-Object Security.AccessControl.FileSystemAccessRule($sid,'FullControl','ContainerInherit,ObjectInherit','None','Allow')
 $acl.AddAccessRule($rule)
 [IO.Directory]::SetAccessControl($stage,$acl)
 $p=Start-Process -FilePath ([Diagnostics.Process]::GetCurrentProcess().MainModule.FileName) -Verb RunAs -WindowStyle Hidden -WorkingDirectory ([Environment]::SystemDirectory) -ArgumentList '-NoProfile','-NonInteractive','-EncodedCommand','__COMMAND__' -Wait -PassThru
 exit $p.ExitCode
}catch{
 $e=$_.Exception
 while($e){if($e -is [ComponentModel.Win32Exception]){exit $e.NativeErrorCode};$e=$e.InnerException}
 exit 1
}
""".replace("__COMMAND__",encoded(command)).replace("__LOCATION__",location)
        result=subprocess.run([shell,"-NoProfile","-NonInteractive","-EncodedCommand",encoded(launcher)],
                              cwd=system,creationflags=subprocess.CREATE_NO_WINDOW,stdout=subprocess.DEVNULL,stderr=subprocess.DEVNULL)
        if result.returncode==1223:
            raise OSError("Запрос администратора отменён. Файлы извлечены; символические ссылки не созданы.")
        if result.returncode:
            raise OSError("Windows не создала символические ссылки. Код "+str(result.returncode)+". Файлы уже извлечены.")
        for index,(dest,value,directory) in enumerate(pending):
            temp=os.path.join(stage,"link-"+str(index))
            if clean(os.readlink(temp))!=value or real_path(os.path.dirname(dest)).casefold()!=os.path.dirname(dest).casefold():
                raise ValueError("Не удалось проверить ссылку: "+dest)
            os.rename(temp,io_path(dest))
            if clean(os.readlink(io_path(dest)))!=value:
                raise ValueError("Проверка восстановленной ссылки не прошла: "+dest)

def clean(path):
    if path.startswith("\\\\?\\UNC\\"):
        path = "\\\\" + path[8:]
    path = path.removeprefix("\\\\?\\")
    # Foreign paths are lookup keys for the archive, never destinations on this Mac.
    if os.name != 'nt' and (path.startswith('\\\\') or path[1:3] in (':\\', ':/')):
        parsed=PureWindowsPath(path)
        if parsed.is_absolute():
            return '/.aibackup-originals/'+parsed.as_posix().replace(':','').lstrip('/')
    return path

def io_path(path):
    path = os.path.abspath(path)
    if os.name!='nt':
        return path
    if path.startswith("\\\\?\\"):
        return path
    return "\\\\?\\UNC\\" + path[2:] if path.startswith("\\\\") else "\\\\?\\" + path

def real_path(path):
    return clean(os.path.realpath(io_path(path)))

def capture(data,skipped=None):
    roots = sorted(data["Roots"], key=lambda row: -len(row["Original"]))
    links = []
    for item in data["Items"]:
        original = item["Original"]
        try:
            info = os.lstat(io_path(original))
            if info.st_reparse_tag not in (stat.IO_REPARSE_TAG_SYMLINK, stat.IO_REPARSE_TAG_MOUNT_POINT):
                raise ValueError('Тип ссылки изменился во время копирования: '+original)
            raw = clean(os.readlink(io_path(original)))
        except OSError as error:
            if skipped is None or not (isinstance(error,(FileNotFoundError,PermissionError,NotADirectoryError)) or getattr(error,'winerror',None) in (32,33)):raise
            skipped.append(dict(Path=original,Reason='Не удалось прочитать ссылку: '+str(error)))
            continue
        absolute = os.path.normpath(os.path.join(os.path.dirname(original), raw))
        record = dict(Path=item["Path"], External=absolute, Target=None,
                      Kind="junction" if info.st_reparse_tag == stat.IO_REPARSE_TAG_MOUNT_POINT
                      else "directory" if info.st_file_attributes & stat.FILE_ATTRIBUTE_DIRECTORY else "file")
        for root in roots:
            base = root["Original"]
            try:
                rel = os.path.relpath(absolute, base)
            except ValueError:
                continue
            if rel == ".." or rel.startswith("..\\"):
                continue
            label = root["Label"]
            if os.path.isfile(io_path(base)):
                label = os.path.join(label, os.path.basename(base))
            record["Target"] = label if rel == "." else os.path.join(label, rel)
            break
        links.append(record)
    return links

def child(root, name):
    if os.name!='nt':
        parts=os.fspath(name).replace(chr(92),'/').split('/')
        if any(p in ('','.', '..') or ':' in p or chr(0) in p for p in parts):
            raise ValueError('Недопустимый путь в архиве: '+str(name))
        return os.path.join(root,*parts)
    path = PureWindowsPath(name)
    if path.anchor or not path.parts or any(
        p in (".", "..") or p.endswith((" ", ".")) or PureWindowsPath(p).is_reserved()
        or any(c in '<>:"|?*' or ord(c)<32 for c in p) for p in path.parts
    ):
        raise ValueError("Недопустимый путь ссылки: " + name)
    return os.path.join(root, *path.parts)

def create_junction(target, path):
    if max(len(target), len(path)) < 248:
        _winapi.CreateJunction(target, path)
        return
    # CPython's junction helper normalizes both names through legacy Win32
    # paths. Address the new empty directory directly for long names.
    import ctypes
    from ctypes import wintypes as w
    import struct
    api = ctypes.WinDLL("kernel32", use_last_error=True)
    api.CreateFileW.argtypes = (w.LPCWSTR,w.DWORD,w.DWORD,w.LPVOID,w.DWORD,w.DWORD,w.HANDLE)
    api.CreateFileW.restype = w.HANDLE
    api.DeviceIoControl.argtypes = (w.HANDLE,w.DWORD,w.LPVOID,w.DWORD,w.LPVOID,w.DWORD,ctypes.POINTER(w.DWORD),w.LPVOID)
    api.CloseHandle.argtypes = (w.HANDLE,)
    name = os.path.abspath(target)
    substitute = ("\\??\\" + ("UNC\\" + name[2:] if name.startswith("\\\\") else name)).encode("utf-16-le")
    display = name.encode("utf-16-le")
    names = substitute + b"\0\0" + display + b"\0\0"
    data = struct.pack("<HHHH",0,len(substitute),len(substitute)+2,len(display)) + names
    if len(data)+8 > 16384:
        raise ValueError("Цель превышает предел Windows для junction.")
    buffer = struct.pack("<IHH",0xA0000003,len(data),0) + data
    dest = io_path(path)
    os.mkdir(dest)
    try:
        handle = api.CreateFileW(dest,0x40000000,0,None,3,0x02200000,None)
        if handle == w.HANDLE(-1).value:
            raise ctypes.WinError(ctypes.get_last_error())
        try:
            count = w.DWORD()
            if not api.DeviceIoControl(handle,0x000900A4,buffer,len(buffer),None,0,ctypes.byref(count),None):
                raise ctypes.WinError(ctypes.get_last_error())
        finally:
            api.CloseHandle(handle)
    except OSError:
        os.rmdir(dest)
        raise

def restore(data):
    root = real_path(data["Root"])
    if os.name!='nt':
        for item in data["Items"]:
            path=child(root,item["Path"])
            if os.path.realpath(os.path.dirname(path))!=os.path.dirname(path):
                raise ValueError('Недопустимый каталог ссылки')
            if item.get('Target'):
                target=child(root,item['Target'])
                if os.path.commonpath([root,os.path.realpath(target)])!=root:
                    raise ValueError('Цель ссылки выходит за пределы копии')
                os.symlink(os.path.relpath(target,os.path.dirname(path)),path)
            elif data.get('External') and os.path.isabs(item.get('ExternalTarget','')):
                os.symlink(item['ExternalTarget'],path)
        return []
    warnings = []
    pending = []
    for item in data["Items"]:
        path = child(root, item["Path"])
        parent = os.path.dirname(path)
        if parent == root or os.path.normcase(real_path(parent)) != os.path.normcase(parent):
            raise ValueError("Недопустимый родитель ссылки: " + path)
        if not os.path.isdir(io_path(parent)) or os.path.lexists(io_path(path)):
            raise ValueError("Место для ссылки недоступно: " + path)
        if item["Target"]:
            target = child(root, item["Target"])
        elif data["External"]:
            target = item["External"]
            if not PureWindowsPath(target).is_absolute() or target.startswith(("\\\\?\\","\\\\.\\")):
                raise ValueError("Недопустимая внешняя цель")
        else:
            warnings.append(item["Path"]+" → "+item["External"])
            continue
        if item["Kind"] == "junction":
            create_junction(target, path)
        elif item["Kind"] in ("file","directory"):
            value = os.path.relpath(target,parent) if item["Target"] else target
            try:
                os.symlink(value,io_path(path),target_is_directory=item["Kind"]=="directory")
            except OSError as exc:
                if getattr(exc,"winerror",None)==1314:
                    pending.append((path,value,item["Kind"]=="directory"))
                    continue
                raise
        else:
            raise ValueError("Неизвестный тип ссылки")
        if os.path.normcase(os.path.normpath(os.path.join(parent,clean(os.readlink(io_path(path)))))) != os.path.normcase(os.path.normpath(target)):
            raise OSError("Проверка ссылки не прошла: "+path)
    if pending:
        elevate_links(root,pending)
    return warnings

if __name__ == "__main__":
    try:
        data=json.load(sys.stdin.buffer)
        if sys.argv[1]=='capture_available':
            skipped=[]
            print(json.dumps(dict(Links=capture(data,skipped),Skipped=skipped)))
        else:print(json.dumps(capture(data) if sys.argv[1]=="capture" else restore(data)))
    except Exception as exc:
        print(json.dumps(str(exc)))
        sys.exit(1)
