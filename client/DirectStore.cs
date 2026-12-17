using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.RegularExpressions;
using System.Threading;

namespace AIBackup {
public static partial class DirectStore {
    static readonly Regex SnapshotName=new Regex(@"^\d{8}T\d{6}Z_.+_[0-9a-f]{8}$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Regex CodexRecord=new Regex(@"^(?:codex[\\/](?:\.codex-global-state\.json|session_index\.jsonl|(?:archived_sessions|sessions)[\\/].*\.jsonl(?:\.zst)?)|(?:codex|work_\d+)[\\/](?:state|thread_history)_\d+\.sqlite)$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static string Root(Settings s){
        if(String.IsNullOrWhiteSpace(s.Share))throw new IOException("Выберите папку для копий.");
        return s.Share;
    }
    static string Sid(){using(var id=WindowsIdentity.GetCurrent()){return id.User.Value;}}
    internal static void NoLink(string path){
        if((File.GetAttributes(WindowsPath.Io(path))&FileAttributes.ReparsePoint)!=0)throw new IOException("В хранилище обнаружена ссылка. Доступ остановлен: "+path);
    }
    static string ChildFolder(string parent,string child,bool create){
        if(String.IsNullOrWhiteSpace(child)||child.IndexOfAny(new[]{'\\','/'})>=0)throw new InvalidDataException("Некорректное имя папки.");
        string folder=Engine.SafeChild(parent,child);
        if(!create){
            try{NoLink(folder);return folder;}
            catch(FileNotFoundException){return null;}
            catch(DirectoryNotFoundException){return null;}
        }
        if(!Directory.Exists(WindowsPath.Io(folder))){
            Directory.CreateDirectory(WindowsPath.Io(folder));
        }
        NoLink(folder);return folder;
    }
    static string PersonalFolder(string root,bool create,out bool complete){
        if(!Directory.Exists(WindowsPath.Io(root)))throw new DirectoryNotFoundException("Папка хранилища недоступна.");
        string parent=root;
        foreach(var name in new[]{Path.GetFileName(Engine.ComputerFolder(root)),"users",Sid()}){
            string folder=ChildFolder(parent,name,create);
            if(folder==null){complete=false;return parent;}
            if(!Directory.Exists(WindowsPath.Io(folder)))throw new IOException("Недоступна папка для копий: "+folder);
            parent=folder;
        }
        complete=true;return parent;
    }
    public static void Probe(Settings s){
        ProbeAvailability(Root(s));
    }
    internal static void ProbeAvailability(string root){
        bool complete;
        string folder=PersonalFolder(WriteRoot(root),false,out complete);
        if(complete){ProbeFolder(folder);return;}
        // Request FILE_ADD_SUBDIRECTORY on the existing parent without creating a directory.
        const uint addSubdirectory=4,shareReadWriteDelete=7,openExisting=3,directoryHandle=0x02000000;
        using(var handle=CreateFileW(WindowsPath.Io(folder),addSubdirectory,shareReadWriteDelete,IntPtr.Zero,openExisting,directoryHandle,IntPtr.Zero)){
            if(handle.IsInvalid)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
        }
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string path,uint access,uint share,IntPtr security,uint mode,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]static extern IntPtr VirtualAlloc(IntPtr address,UIntPtr size,uint type,uint protect);
    [DllImport("kernel32.dll")]static extern bool VirtualFree(IntPtr address,UIntPtr size,uint type);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool WriteFile(Microsoft.Win32.SafeHandles.SafeFileHandle file,IntPtr data,int size,out int written,IntPtr overlapped);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool ReadFile(Microsoft.Win32.SafeHandles.SafeFileHandle file,IntPtr data,int size,out int read,IntPtr overlapped);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool SetFilePointerEx(Microsoft.Win32.SafeHandles.SafeFileHandle file,long offset,out long position,uint origin);
    [DllImport("kernel32.dll",SetLastError=true)]static extern bool FlushFileBuffers(Microsoft.Win32.SafeHandles.SafeFileHandle file);
    static void CheckSpeedIO(bool ok){if(!ok)throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());}
    internal static double[] TestSpeed(string root,Action<int,double,double> report=null){
        const int mib=1024*1024,count=16;
        byte[] data=new byte[mib*count];
        using(var rng=RandomNumberGenerator.Create())rng.GetBytes(data);
        bool complete;
        string folder=PersonalFolder(WriteRoot(root),false,out complete);
        string path=Path.Combine(folder,".speed-"+Guid.NewGuid().ToString("N"));
        // Write-through, unbuffered IO and delete-on-close, with page-aligned buffers.
        using(var file=CreateFileW(WindowsPath.Io(path),0xC0010000,0,IntPtr.Zero,1,0xA4000080,IntPtr.Zero)){
            CheckSpeedIO(!file.IsInvalid);
            IntPtr buffer=VirtualAlloc(IntPtr.Zero,(UIntPtr)(uint)data.Length,0x3000,4);
            CheckSpeedIO(buffer!=IntPtr.Zero);
            try{
                Marshal.Copy(data,0,buffer,data.Length);
                int n;
                if(report!=null)report(1,0,0);
                var clock=System.Diagnostics.Stopwatch.StartNew();
                for(int i=0;i<count;i++){
                    CheckSpeedIO(WriteFile(file,IntPtr.Add(buffer,i*mib),mib,out n,IntPtr.Zero));
                    if(n!=mib)throw new IOException("Неполная запись.");
                    if(report!=null)report(1,(i+1d)/count,(i+1)/clock.Elapsed.TotalSeconds);
                }
                CheckSpeedIO(FlushFileBuffers(file));double write=count/clock.Elapsed.TotalSeconds;
                if(report!=null){report(1,1,write);report(2,0,0);}
                long position;CheckSpeedIO(SetFilePointerEx(file,0,out position,0));clock.Restart();
                for(int i=0;i<count;i++){
                    CheckSpeedIO(ReadFile(file,IntPtr.Add(buffer,i*mib),mib,out n,IntPtr.Zero));
                    if(n!=mib)throw new EndOfStreamException();
                    if(report!=null)report(2,(i+1d)/count,(i+1)/clock.Elapsed.TotalSeconds);
                }
                double read=count/clock.Elapsed.TotalSeconds;
                if(report!=null){report(2,1,read);report(3,0,0);}
                var actual=new byte[data.Length];Marshal.Copy(buffer,actual,0,actual.Length);
                if(!actual.SequenceEqual(data))throw new IOException("Контрольное чтение не совпало с записью.");
                return new[]{write,read};
            }finally{VirtualFree(buffer,UIntPtr.Zero,0x8000);}
        }
    }
    static void ProbeFolder(string own){
        string path=Path.Combine(own,".probe-"+Guid.NewGuid().ToString("N"));
        byte[] data=Guid.NewGuid().ToByteArray();
        using(var f=new FileStream(WindowsPath.Io(path),FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,4096,FileOptions.DeleteOnClose)){
            f.Write(data,0,data.Length);f.Flush(true);f.Position=0;
            foreach(byte b in data)if(f.ReadByte()!=b)throw new IOException("Ошибка контрольного чтения с NAS.");
        }
    }

    sealed class Candidate {
        public string Path;public Manifest Manifest;
        public bool? Verified;
    }
    static bool VerifyScheduledPoint(Candidate point,Action<string> progress,CancellationToken ct,Action<CopyProgress> report){
        if(point.Verified.HasValue)return point.Verified.Value;
        try{
            NoTreeLinks(point.Path);
            Engine.VerifyWithProgress(point.Path,point.Manifest,ct,report);
            point.Verified=true;
        }catch(InvalidDataException ex){
            progress("Предыдущая копия повреждена. Сохраняем данные заново. "+ex.Message);
            point.Verified=false;
        }catch(FileNotFoundException){
            point.Verified=false;
        }catch(DirectoryNotFoundException){
            point.Verified=false;
        }catch(IOException ex){
            if(point.Manifest.Format!=2)throw;
            progress("Не удалось проверить предыдущий архив. Сохраняем доступные данные заново. "+ex.Message);
            point.Verified=false;
        }
        return point.Verified.Value;
    }
    static bool Same(string a,string b){return String.Equals(a,b,StringComparison.OrdinalIgnoreCase);}
    sealed class Location {
        internal string Root,Pc,Snapshot;
        internal bool Personal,Legacy;
    }
    // Resolve a write destination back to the client’s own storage layout.
    static Location Locate(string value){
        string path=StorageLocation.Normalize(value);
        var dir=new DirectoryInfo(path);
        if(dir.Parent!=null)dir=new DirectoryInfo(dir.FullName.TrimEnd('\\'));
        var scope=new Location{Root=dir.FullName};
        for(var ancestor=dir.Parent;ancestor!=null;ancestor=ancestor.Parent){
            if(SnapshotName.IsMatch(ancestor.Name)||ancestor.Name.StartsWith(".partial_",StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Выберите папку с датой копии целиком: "+ancestor.FullName);
        }
        if(dir.Name.StartsWith(".partial_",StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Это незавершённая копия. Выберите другую дату.");
        if(SnapshotName.IsMatch(dir.Name)&&dir.Parent!=null){
            scope.Snapshot=dir.FullName;NoLink(scope.Snapshot);dir=dir.Parent;
            if(!File.Exists(WindowsPath.Io(Path.Combine(scope.Snapshot,"complete.json"))))throw new InvalidDataException("Не найден доступный признак завершённой копии.");
        }
        var parent=dir.Parent;
        if(parent!=null&&Same(parent.Name,"snapshots")&&parent.Parent!=null){
            scope.Root=parent.Parent.FullName;scope.Legacy=true;NoLink(parent.FullName);NoLink(dir.FullName);
            return scope;
        }
        if(Same(dir.Name,"snapshots")&&parent!=null&&scope.Snapshot==null){
            scope.Root=parent.FullName;scope.Legacy=true;NoLink(dir.FullName);return scope;
        }
        if(parent!=null&&Same(parent.Name,"users")&&dir.Name.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase)){
            if(!Same(dir.Name,Sid()))throw new UnauthorizedAccessException("Эта папка принадлежит другой учётной записи Windows.");
            NoLink(dir.FullName);dir=parent;
        }
        if(Same(dir.Name,"users")&&dir.Parent!=null){
            NoLink(dir.FullName);scope.Personal=true;dir=dir.Parent;
        }
        if(dir.Parent!=null&&(scope.Personal||scope.Snapshot!=null||
                Directory.Exists(WindowsPath.Io(Path.Combine(dir.FullName,"users")))||
                (Same(dir.Name,Environment.MachineName)&&Directory.Exists(WindowsPath.Io(dir.FullName))&&
                 WindowsPath.Directories(dir.FullName).Any(p=>SnapshotName.IsMatch(Path.GetFileName(p)))))){
            NoLink(dir.FullName);scope.Pc=dir.FullName;scope.Root=dir.Parent.FullName;
        }
        return scope;
    }
    static string WriteRoot(string path){
        var scope=Locate(path);
        if(scope.Legacy||scope.Snapshot!=null||(scope.Pc!=null&&!Same(scope.Pc,Engine.ComputerFolder(scope.Root))))
            throw new IOException("Для записи выберите корневую папку хранилища. Из выбранной папки можно восстановить копию.");
        return StorageLocation.WritableRoot(scope.Root);
    }
    static bool Owned(Manifest m){
        return m!=null&&Same(m.Computer,Environment.MachineName)&&String.Equals(m.OwnerSid,Sid(),StringComparison.Ordinal);
    }
    // Retention and incremental writes use only snapshots owned by the local account.
    static IEnumerable<Candidate> PreviousSnapshots(string folder){
        foreach(string snapshot in WindowsPath.Directories(folder)){
            if(!SnapshotName.IsMatch(Path.GetFileName(snapshot)))continue;
            Candidate found=null;
            try{
                if(!File.Exists(WindowsPath.Io(Path.Combine(snapshot,"complete.json"))))continue;
                NoLink(snapshot);
                NoLink(Path.Combine(snapshot,"manifest.json"));NoLink(Path.Combine(snapshot,"complete.json"));
                var m=Engine.ReadComplete(snapshot);
                DateTimeOffset when;
                if(Owned(m)&&m.Files!=null&&DateTimeOffset.TryParse(m.CreatedUtc,null,DateTimeStyles.RoundtripKind,out when))
                    found=new Candidate{Path=snapshot,Manifest=m};
            }catch(InvalidDataException){}catch(IOException){}catch(UnauthorizedAccessException){}
             catch(ArgumentException){}catch(InvalidOperationException){}
            if(found!=null)yield return found;
        }
    }
    internal sealed class SearchResult {
        internal PointInfo[] Points;
        internal int Unreadable,Invalid,Incomplete;
        internal string Summary(){
            string text=Points.Length==0?"Завершённых копий Ai BackUp в папке и подпапках не найдено.":"Найдено копий: "+Points.Length+".";
            if(Unreadable>0)text+=" Недоступно папок: "+Unreadable+".";
            if(Invalid>0)text+=" Повреждено копий: "+Invalid+".";
            if(Incomplete>0)text+=" Незавершённых: "+Incomplete+".";
            return text;
        }
    }
    static bool TemporaryPoint(string name){
        return name.StartsWith(".partial_",StringComparison.OrdinalIgnoreCase)||name.StartsWith(".expired_",StringComparison.OrdinalIgnoreCase);
    }
    static bool NasServiceFolder(string name){
        return Same(name,"@Recently-Snapshot")||Same(name,"@Recycle")||Same(name,"#recycle")||Same(name,".snapshot");
    }
    // Validate a typed or previously discovered location again before opening it.
    static void CheckSearchPath(string path){
        for(var dir=new DirectoryInfo(path);dir!=null;dir=dir.Parent){
            NoLink(dir.FullName);
            if(TemporaryPoint(dir.Name))throw new InvalidDataException("Выбрана незавершённая или удаляемая копия.");
        }
    }
    static PointInfo ReadPoint(string path,out Manifest m){
        NoLink(path);NoLink(Path.Combine(path,"manifest.json"));NoLink(Path.Combine(path,"complete.json"));
        string digest;m=Engine.ReadComplete(path,out digest);
        DateTimeOffset created;
        if(m.Files==null||m.Directories==null||String.IsNullOrWhiteSpace(m.Computer)||
           !DateTimeOffset.TryParse(m.CreatedUtc,null,DateTimeStyles.RoundtripKind,out created))
            throw new InvalidDataException("Некорректное описание резервной копии.");
        bool legacyCatalog=m.ChatTitles==null;
        bool hasChats=m.HasSavedChats??((m.ChatTitles!=null&&m.ChatTitles.Count>0)||
                m.Files.Any(f=>f!=null&&f.Bytes>0&&f.Path!=null&&CodexRecord.IsMatch(f.Path)&&
                    (legacyCatalog||f.Path.EndsWith(".sqlite",StringComparison.OrdinalIgnoreCase)||
                    f.Path.IndexOf("sessions",StringComparison.OrdinalIgnoreCase)>=0)));
        string title=m.Title;
        if(hasChats&&title=="Файлы и настройки · с пропусками")title="Чаты Codex · с пропусками";
        return new PointInfo{Id=digest,Title=title,SnapshotPath=path,Computer=m.Computer,Owner=m.OwnerSid,User=m.User,CreatedUtc=m.CreatedUtc,
            Bytes=m.Bytes,Files=m.Files.Count,HasCodexRecords=hasChats};
    }
    public static PointInfo[] OwnPoints(Settings s){
        return SearchPoints(s,CancellationToken.None,null).Points;
    }
    internal static SearchResult SearchPoints(Settings s,CancellationToken ct,Action<int,PointInfo[]> report){
        string start=StorageLocation.Normalize(Root(s));
        CheckSearchPath(start);
        var pending=new LinkedList<string>();pending.AddFirst(start);
        var result=new SearchResult();
        var found=new Dictionary<string,PointInfo>(StringComparer.OrdinalIgnoreCase);
        var batch=new List<PointInfo>();bool published=false;
        int visited=0;var clock=System.Diagnostics.Stopwatch.StartNew();
        while(pending.Count!=0){
            ct.ThrowIfCancellationRequested();
            string path=pending.First.Value;pending.RemoveFirst();
            try{
                var dir=new DirectoryInfo(WindowsPath.Io(path));
                if((dir.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                bool manifest=false,complete=false;
                var children=new List<string>();
                foreach(var item in dir.EnumerateFileSystemInfos()){
                    ct.ThrowIfCancellationRequested();
                    if((item.Attributes&FileAttributes.Directory)!=0){
                        if(item.Name.StartsWith(".partial_",StringComparison.OrdinalIgnoreCase))result.Incomplete++;
                        if((item.Attributes&FileAttributes.ReparsePoint)==0&&!TemporaryPoint(item.Name)&&!NasServiceFolder(item.Name))
                            children.Add(WindowsPath.Display(item.FullName));
                    }else if(Same(item.Name,"manifest.json"))manifest=true;
                    else if(Same(item.Name,"complete.json"))complete=true;
                }
                if(manifest&&complete){
                    try{
                        Manifest data;var point=ReadPoint(path,out data);
                        if(!found.ContainsKey(point.Id)){
                            found.Add(point.Id,point);
                            if(report!=null)batch.Add(point);
                        }
                    }catch(InvalidDataException){result.Invalid++;}
                     catch(ArgumentException){result.Invalid++;}
                     catch(InvalidOperationException){result.Invalid++;}
                     catch(FormatException){result.Invalid++;}
                     catch(OverflowException){result.Invalid++;}
                }else if(SnapshotName.IsMatch(dir.Name))result.Incomplete++;
                foreach(var child in children){
                    string name=Path.GetFileName(child);
                    if(Same(name,"users")||name.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase)||SnapshotName.IsMatch(name))pending.AddFirst(child);
                    else pending.AddLast(child);
                }
            }catch(UnauthorizedAccessException){if(Same(path,start))throw;result.Unreadable++;}
             catch(IOException){if(Same(path,start))throw;result.Unreadable++;}
            visited++;
            if(report!=null&&(clock.ElapsedMilliseconds>=400||(!published&&batch.Count!=0))){
                report(visited,batch.ToArray());published|=batch.Count!=0;batch.Clear();clock.Restart();
            }
        }
        result.Points=found.Values.OrderByDescending(p=>DateTimeOffset.Parse(p.CreatedUtc)).ThenBy(p=>p.Computer).ThenBy(p=>p.User).ToArray();
        return result;
    }
    static void NoTreeLinks(string root,Action<RestoreProgress> report=null){
        int scanned=0;
        var clock=System.Diagnostics.Stopwatch.StartNew();
        var todo=new Stack<string>();todo.Push(root);
        while(todo.Count>0){
            var dir=new DirectoryInfo(WindowsPath.Io(todo.Pop()));NoLink(dir.FullName);
            foreach(var child in dir.EnumerateFileSystemInfos()){
                scanned++;
                if(report!=null&&clock.ElapsedMilliseconds>=250){
                    report(new RestoreProgress{Phase="Проверяем структуру копии",Files=scanned});
                    clock.Restart();
                }
                if((child.Attributes&FileAttributes.ReparsePoint)!=0)throw new InvalidDataException("В копии обнаружена ссылка: "+child.Name);
                if((child.Attributes&FileAttributes.Directory)!=0)todo.Push(child.FullName);
            }
        }
    }
    public static void Recover(Settings s,PointInfo point,string target,Action<string> progress,CancellationToken ct,bool verifyOnly=false,bool externalLinks=false){
        Recover(s,point,target,progress,ct,verifyOnly,externalLinks,false);
    }
    internal static string Recover(Settings s,PointInfo point,string target,Action<string> progress,CancellationToken ct,bool verifyOnly,bool externalLinks,bool allowSubfolder,Action<RestoreProgress> report=null){
        return WithPoint(s,point,(path,manifest,storage)=>{
            if(verifyOnly){Engine.Verify(path,manifest,ct);return null;}
            return Engine.Restore(path,target,progress,ct,externalLinks,storage,allowSubfolder,report);
        },true,report);
    }
    static string RestoreStorage(string path,Manifest manifest){
        var dir=new DirectoryInfo(path);
        var parent=dir.Parent;
        if(parent==null)return path;
        if(parent.Parent!=null&&Same(parent.Parent.Name,"users")&&parent.Name.StartsWith("S-1-",StringComparison.OrdinalIgnoreCase))
            parent=parent.Parent.Parent;
        else if(parent.Parent!=null&&Same(parent.Parent.Name,"snapshots"))parent=parent.Parent;
        else if(!Same(parent.Name,manifest.Computer))return path;
        if(parent==null)return path;
        return parent.Parent==null?parent.FullName:parent.Parent.FullName;
    }
    internal static T WithPoint<T>(Settings s,PointInfo point,Func<string,Manifest,string,T> action,bool checkTree=true,Action<RestoreProgress> report=null){
        if(point==null)throw new ArgumentNullException("point");
        string root=StorageLocation.Normalize(Root(s)),path=point.SnapshotPath;
        if(String.IsNullOrEmpty(path)||!Engine.Inside(path,root))throw new InvalidDataException("Копия находится вне выбранной папки. Повторите поиск.");
        CheckSearchPath(path);
        var parent=Directory.GetParent(path);
        string guard=parent==null?null:Path.Combine(parent.FullName,".backup.lock");
        if(guard!=null&&File.Exists(WindowsPath.Io(guard)))NoLink(guard);
        using(var locked=guard!=null&&File.Exists(WindowsPath.Io(guard))?new FileStream(WindowsPath.Io(guard),FileMode.Open,FileAccess.Read,FileShare.Read):null){
            Manifest manifest;var actual=ReadPoint(path,out manifest);
            if(!Same(actual.Id,point.Id))throw new InvalidDataException("Выбранная копия изменилась. Повторите поиск.");
            if(checkTree)NoTreeLinks(path,report);
            return action(path,manifest,RestoreStorage(path,manifest));
        }
    }
    internal sealed class PreviousFiles {
        [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
        static extern bool CreateHardLink(string file,string existing,IntPtr reserved);
        readonly Dictionary<string,Entry> files;
        readonly string root;
        internal readonly string ArchiveRoot;
        internal string Name {get{return Path.GetFileName(root);}}
        internal PreviousFiles(string path,Manifest previous){
            root=path;ArchiveRoot=previous.Format==2?path:null;files=new Dictionary<string,Entry>(StringComparer.OrdinalIgnoreCase);
            foreach(var entry in previous.Files)files[entry.Path]=entry;
        }
        internal bool TryLink(FileStream input,string target,string relative,long length,CancellationToken ct,out string sha){
            sha=null;Entry prev;
            if(ArchiveRoot!=null||!files.TryGetValue(relative,out prev)||prev.Bytes!=length)return false;
            var from=Engine.SafeChild(root,relative);
            if(!File.Exists(WindowsPath.Io(from)))return false;
            sha=Engine.StreamHash(input,new byte[65536],ct,null,WindowsPath.Display(input.Name));
            return sha==prev.Sha256&&CreateHardLink(WindowsPath.Io(target),WindowsPath.Io(from),IntPtr.Zero);
        }
    }
    public static Manifest Backup(Settings s,Action<string> progress,CancellationToken ct,out string final,Action<CopyProgress> report,BackupPolicy policy){
        s.Share=StorageLocation.Normalize(Root(s));
        return BackupChecked(s,progress,ct,out final,report,policy);
    }
    internal static Manifest BackupChecked(Settings s,Action<string> progress,CancellationToken ct,out string final,Action<CopyProgress> report,BackupPolicy policy){
        if(policy==null)throw new ArgumentNullException("policy");policy.Validate();
        if(s.WorkFolders!=null)s.WorkFolders=s.WorkFolders.Where(p=>!ProjectSearch.StoreInstallation(p)).ToList();
        bool changesOnly=ScheduledChats.Enabled(s);
        if(!changesOnly)Engine.CheckApps(s);
        ct.ThrowIfCancellationRequested();
        string root=WriteRoot(Root(s));s.Share=root;
        bool complete;
        string folder=PersonalFolder(root,true,out complete),guard=Path.Combine(folder,".backup.lock");
        if(File.Exists(WindowsPath.Io(guard)))NoLink(guard);
        using(var locked=new FileStream(WindowsPath.Io(guard),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None)){
            var old=PreviousSnapshots(folder).OrderByDescending(x=>x.Manifest.CreatedUtc,StringComparer.Ordinal).ToList();
            var cutoff=policy.Days>0?DateTimeOffset.UtcNow.AddDays(-policy.Days):DateTimeOffset.MinValue;
            PreviousFiles previous=null;
            if(s.ScheduledSlot!=null){
                var existing=old.FirstOrDefault(x=>x.Manifest.ScheduledSlot==s.ScheduledSlot&&Same(x.Manifest.ClientId,s.ClientId));
                if(existing!=null&&VerifyScheduledPoint(existing,progress,ct,report)){final=existing.Path;return existing.Manifest;}
                var catalog=ScheduledChats.RefreshLegacySelection(ref s,ct);
                if(changesOnly){
                    if(report!=null)report(new CopyProgress{Phase="Проверяем сохранённые копии · SHA-256"});
                    var saved=new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
                    var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    foreach(var point in old.Where(x=>Same(x.Manifest.ClientId,s.ClientId)&&x.Manifest.ScheduledVersions!=null&&
                            DateTimeOffset.Parse(x.Manifest.CreatedUtc)>=cutoff)){
                        foreach(var skip in point.Manifest.Skipped??new List<BackupSkip>())seen.Add(skip.ChatId??"@other");
                        var newest=point.Manifest.ScheduledVersions.Where(pair=>seen.Add(pair.Key)).ToArray();
                        if(newest.Length>0&&VerifyScheduledPoint(point,progress,ct,report))
                            foreach(var pair in newest)saved.Add(pair.Key,pair.Value);
                    }
                    if(report!=null)report(new CopyProgress{Phase="Сверяем историю и файлы чатов"});
                    var selected=ScheduledChats.Select(s,saved,ct,catalog);
                    if(Engine.ShouldCloseForSchedule(selected)){
                        bool closed=false;
                        Engine.CloseScheduledCodex(ct,()=>{
                            closed=true;if(report!=null)report(new CopyProgress{Phase="Закрываем Codex по расписанию"});
                        });
                        if(closed)selected=ScheduledChats.Select(s,saved,ct);
                    }
                    s=selected;
                }
            }
            var baseline=policy.Kind=="incremental"?old.FirstOrDefault():
                policy.Kind=="differential"?old.FirstOrDefault(x=>x.Manifest.BackupKind=="full"):null;
            if(baseline!=null&&baseline.Verified!=false){NoTreeLinks(baseline.Path);previous=new PreviousFiles(baseline.Path,baseline.Manifest);}
            Manifest m;
            try{m=Engine.BackupCore(s,progress,ct,out final,!root.StartsWith(@"\\"),report,folder,previous,Sid(),policy.Kind);}
            catch(InvalidDataException){
                if(previous==null)throw;
                progress("Проверка предыдущих данных не прошла. Выполняется полная копия.");
                m=Engine.BackupCore(s,progress,ct,out final,!root.StartsWith(@"\\"),report,folder,null,Sid());
            }
            if(policy.Days>0&&m.Skipped.Count==0){
                foreach(var expired in old.Where(c=>DateTimeOffset.Parse(c.Manifest.CreatedUtc)<cutoff)){
                    try{
                        if(!Same(Path.GetDirectoryName(expired.Path),folder)||!Owned(Engine.ReadComplete(expired.Path)))continue;
                        NoTreeLinks(expired.Path);
                        string removed=Path.Combine(folder,".expired_"+Guid.NewGuid().ToString("N"));
                        Directory.Move(WindowsPath.Io(expired.Path),WindowsPath.Io(removed));
                        Directory.Delete(WindowsPath.Io(removed),true);
                    }catch(IOException e){progress("Копия сохранена. Очистка старой копии: "+e.Message);}
                     catch(UnauthorizedAccessException e){progress("Копия сохранена. Очистка старой копии: "+e.Message);}
                }
            }
            return m;
        }
    }
}
}
