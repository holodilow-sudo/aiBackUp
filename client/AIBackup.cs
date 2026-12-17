using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Security.Cryptography;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: System.Reflection.AssemblyTitle(AIBackup.Program.DisplayName)]
[assembly: System.Reflection.AssemblyProduct(AIBackup.Program.DisplayName)]

namespace AIBackup {
public sealed class Settings {
    public string Share = "";
    public string[] StoragePaths = new string[3];
    public int StorageIndex;
    public string ClientId = Environment.MachineName + "_" + Environment.UserName + "_" + Guid.NewGuid().ToString("N").Substring(0,8);
    public string CodexHome = Environment.GetEnvironmentVariable("CODEX_HOME") ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex");
    public string ExportFolder = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "ChatGPT Exports");
    public List<string> WorkFolders = new List<string>();
    public bool IncludeCodex=true, IncludeExports=true;
    public List<string> ExcludedFolders=new List<string>();
    // Null includes the complete history, including chats created after discovery.
    public ChatSubset ChatSelection;
    public List<string> PreferredChatIds;
    public Dictionary<string,string> SelectedChatNames;
    public string BackupSelectionTitle;
    public List<RestoreDependency> RestoreDependencies;
    public int IntervalHours = 24;
    public BackupPolicy Scheme;
    public BackupCalendar Calendar=new BackupCalendar();
    internal string ScheduledSlot;
    internal List<string> AbsentChatIds;
    internal Dictionary<string,string> ScheduledVersions;
    public bool WaitForCodex = true;
    public bool AutoStart = true;
    public const int MaxTransparency=80;
    public int TransparencyPercent;
    public bool Configured = false;
    public DateTime LastSuccessUtc = DateTime.MinValue;
    public static string Home = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIBackup");
    static void NormalizeDate(IDictionary<string,object> fields,string key) {
        object raw;
        if(!fields.TryGetValue(key,out raw)||!(raw is string))return;
        // JSON writers may leave slashes unescaped. JavaScriptSerializer then returns a string for the same timestamp.
        var match=System.Text.RegularExpressions.Regex.Match((string)raw,@"\A/Date\((-?[0-9]+)(?:[+-][0-9]{4})?\)/\z");
        if(match.Success){
            long milliseconds=long.Parse(match.Groups[1].Value,System.Globalization.CultureInfo.InvariantCulture);
            fields[key]=DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).UtcDateTime;
        }
    }
    public static Settings Load() {
        Directory.CreateDirectory(WindowsPath.Io(Home));
        string p=Path.Combine(Home,"settings.json");
        if (File.Exists(WindowsPath.Io(p))) {
            var fields=Json.Read<Dictionary<string,object>>(p);
            NormalizeDate(fields,"LastSuccessUtc");
            object calendar;
            if(fields.TryGetValue("Calendar",out calendar)&&calendar is IDictionary<string,object>)
                NormalizeDate((IDictionary<string,object>)calendar,"ChangedUtc");
            var existing=Json.Serializer().ConvertToType<Settings>(fields);
            if(existing.Share==null)existing.Share="";
            existing.TransparencyPercent=Math.Max(0,Math.Min(MaxTransparency,existing.TransparencyPercent));
            return existing;
        }
        Settings s=new Settings();
        string d= @"D:\codex";
        string docs=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),"Codex");
        if(Directory.Exists(WindowsPath.Io(d))) s.WorkFolders.Add(d);
        else if(Directory.Exists(WindowsPath.Io(docs))) s.WorkFolders.Add(docs);
        return s;
    }
    public void Save() { Json.Write(Path.Combine(Home,"settings.json"),this); }
}
public static class Json {
    [DllImport("kernel32.dll", CharSet=CharSet.Unicode, SetLastError=true)]
    static extern bool MoveFileEx(string source, string destination, uint flags);
    internal static JavaScriptSerializer Serializer() { return new JavaScriptSerializer {MaxJsonLength=int.MaxValue,RecursionLimit=100}; }
    public static T Read<T>(string p) {
        using(var file=new FileStream(WindowsPath.Io(p),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
        using(var reader=new StreamReader(file,Encoding.UTF8))
            return Serializer().Deserialize<T>(reader.ReadToEnd());
    }
    public static void Write(string p,object o) {
        WriteBytes(p,Encoding.UTF8.GetBytes(Serializer().Serialize(o)));
    }
    internal static string WriteHashed(string path,object value){
        byte[] bytes=Encoding.UTF8.GetBytes(Serializer().Serialize(value));
        WriteBytes(path,bytes);
        using(var hash=SHA256.Create())return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }
    static void WriteBytes(string p,byte[] bytes) {
        Directory.CreateDirectory(WindowsPath.Io(Path.GetDirectoryName(p)));
        string tmp=p+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllBytes(WindowsPath.Io(tmp),bytes);
            if(!MoveFileEx(WindowsPath.Io(tmp),WindowsPath.Io(p),0x1 | 0x8))
                throw new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error(), "Не удалось обновить " + p);
        } finally { if(File.Exists(WindowsPath.Io(tmp))) File.Delete(WindowsPath.Io(tmp)); }
    }
}
public sealed class Entry { public string Path; public long Bytes; public string Sha256; }
public sealed class SourceInfo { public string Label; public string Original; public bool? IsFile; }
public sealed class RestoreDependency { public string From,To; }
public sealed class BackupLink { public string Path,Target,External,Kind; }
public sealed class Manifest {
    internal string CleanupWarning;
    public long ArchiveBytes;
    public bool? HasSavedChats;
    public List<BackupSkip> Skipped=new List<BackupSkip>();
    public Dictionary<string,string> ScheduledVersions;
    public string BackupKind, BaseSnapshot, ScheduledSlot;
    public string Title;
    public List<string> ChatTitles;
    public List<BackupLink> Links=new List<BackupLink>();
    public List<RestoreDependency> Dependencies;
    public string OwnerSid;
    public int Format=1; public string ClientId; public string Computer=Environment.MachineName; public string User=Environment.UserName;
    public string CreatedUtc=DateTime.UtcNow.ToString("o"); public string Consistency;
    public List<SourceInfo> Sources=new List<SourceInfo>(); public List<Entry> Files=new List<Entry>(); public List<string> Directories=new List<string>();
    public List<string> Notes=new List<string>(); public long Bytes;
}
public sealed class CopyProgress {
    public string Phase;
    public string Detail;
    public bool VerifyingFiles;
    public long TotalBytes, WrittenBytes;
    public int TotalFiles, WrittenFiles;
}
sealed class PlannedFile {
    public string Source, Relative, Prepared;
    public long Length;
}
public sealed class DeferredException:Exception {
    public DeferredException(string message):base(message){}
}
public static partial class Engine {
    internal static bool OmitSession(string relative,string path,HashSet<string> selected){
        return selected!=null && (relative.EndsWith(".jsonl",StringComparison.OrdinalIgnoreCase)||relative.EndsWith(".jsonl.zst",StringComparison.OrdinalIgnoreCase)) &&
            (relative.StartsWith(@"sessions\",StringComparison.OrdinalIgnoreCase) ||
             relative.StartsWith(@"archived_sessions\",StringComparison.OrdinalIgnoreCase)) && !selected.Contains(path);
    }
    internal static string ComputerFolder(string share) {
        return ComputerFolder(share,Environment.MachineName);
    }
    internal static string ComputerFolder(string share,string name) {
        if(String.IsNullOrWhiteSpace(name)||name.Length>63||!System.Text.RegularExpressions.Regex.IsMatch(name,@"^[\p{L}\p{Nd}_-]+$"))
            throw new InvalidDataException("Некорректное имя компьютера.");
        string[] reserved = { "clients", "snapshots", "_installers", "_diagnostics" };
        if (reserved.Contains(name, StringComparer.OrdinalIgnoreCase)) name = "PC-" + name;
        return SafeChild(share,name);
    }
    public static string Hash(string path) {
        using(var f=new FileStream(WindowsPath.Io(path),FileMode.Open,FileAccess.Read,FileShare.Read))
        using(var h=SHA256.Create()) return BitConverter.ToString(h.ComputeHash(f)).Replace("-", "").ToLowerInvariant();
    }
    static string RestoreHash(string path,byte[] buffer,CancellationToken ct,Action<long> advanced){
        using(var stream=new FileStream(WindowsPath.Io(path),FileMode.Open,FileAccess.Read,FileShare.Read))
            return StreamHash(stream,buffer,ct,advanced);
    }
    internal static string StreamHash(FileStream stream,byte[] buffer,CancellationToken ct,Action<long> advanced,string source=null){
        using(var hash=SHA256.Create()){
            int count;
            while((count=ReadBlock(stream,buffer,source))!=0){
                CheckCancel(ct);hash.TransformBlock(buffer,0,count,null,0);if(advanced!=null)advanced(count);
            }
            hash.TransformFinalBlock(buffer,0,0);
            return BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant();
        }
    }
    public static bool Inside(string path,string root) {
        string p=Path.GetFullPath(WindowsPath.Display(path)).TrimEnd('\\','/'); string r=Path.GetFullPath(WindowsPath.Display(root)).TrimEnd('\\','/');
        return p.Equals(r,StringComparison.OrdinalIgnoreCase)||p.StartsWith(r+"\\",StringComparison.OrdinalIgnoreCase);
    }
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access,bool inherit,int pid);
    [DllImport("advapi32.dll")] static extern bool OpenProcessToken(IntPtr process,uint access,out IntPtr token);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr handle);
    public static bool CodexRunning() {
        return AppRunning(new[]{"codex","codex-desktop","codex-cli","codexdesktop"});
    }
    static bool AppRunning(string[] names) {
        using(var self=Process.GetCurrentProcess())
        using(var current=System.Security.Principal.WindowsIdentity.GetCurrent()){
            foreach(var name in names){
                var processes=Process.GetProcessesByName(name);
                try{
                    foreach(var p in processes){
                        IntPtr handle=OpenProcess(0x1000,false,p.Id),token=IntPtr.Zero;
                        try{
                            if(handle!=IntPtr.Zero&&OpenProcessToken(handle,8,out token)){
                                using(var owner=new System.Security.Principal.WindowsIdentity(token))
                                    if(current.User.Equals(owner.User))return true;
                            }else if(p.SessionId==self.SessionId)return true;
                        }catch(InvalidOperationException){}finally{
                            if(token!=IntPtr.Zero)CloseHandle(token);
                            if(handle!=IntPtr.Zero)CloseHandle(handle);
                        }
                    }
                }finally{foreach(var p in processes)p.Dispose();}
            }
        }
        return false;
    }
    internal static string CloseRequest(Settings s){
        if(!s.WaitForCodex)return null;
        bool liveChat=(s.WorkFolders??new List<string>()).Any(IsChatData);
        return CloseRequest(s.IncludeCodex,liveChat);
    }
    internal static string CloseRequest(bool codexProfile,bool liveChat){
        bool codex=codexProfile&&CodexRunning();
        bool chat=(codexProfile||liveChat)&&AppRunning(new[]{"ChatGPT","ChatGPT-Desktop"});
        if(codex&&chat)return "Закройте Codex и ChatGPT";
        return codex?"Закройте Codex":chat?"Закройте ChatGPT":null;
    }
    static bool IsChatData(string path){
        if(String.IsNullOrWhiteSpace(path))return false;
        string local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        if(Inside(path,Path.Combine(local,"ChatGPT"))||Inside(path,Path.Combine(roaming,"ChatGPT")))return true;
        return Path.GetFullPath(WindowsPath.Display(path)).StartsWith(Path.Combine(local,"Packages","OpenAI.ChatGPT"),StringComparison.OrdinalIgnoreCase);
    }
    internal static void CheckApps(Settings s){
        string request=CloseRequest(s);
        if(request!=null)throw new DeferredException(request);
    }
    internal static bool SharingViolation(IOException error){
        int code=error.HResult&0xffff;return code==32||code==33;
    }
    static int ReadBlock(FileStream stream,byte[] buffer,string source){
        try{return stream.Read(buffer,0,buffer.Length);}
        catch(IOException error){
            if(source!=null&&SharingViolation(error))throw new SourceUnavailable("Файл занят другим процессом");
            throw;
        }
    }
    static FileStream OpenSource(string source,bool export,out bool shared){
        shared=false;
        try{return WindowsPath.OpenData(source,FileShare.Read);}
        catch(IOException error){
            if(!SharingViolation(error))throw;
            if(export)throw new SourceUnavailable("Файл экспорта занят другим процессом");
        }
        try{
            shared=true;
            return WindowsPath.OpenData(source,FileShare.ReadWrite|FileShare.Delete);
        }catch(IOException error){
            if(SharingViolation(error))throw new SourceUnavailable("Файл занят другим процессом");
            throw;
        }
    }
    internal static bool Ephemeral(string relative) {
        string top=relative.Split('\\','/')[0].ToLowerInvariant();
        return new[]{".sandbox",".sandbox-bin",".sandbox-secrets","tmp",".tmp","cache","thread-writer-locks","project-metadata-locks",".ai-backup-transfers"}.Contains(top)
            || relative.EndsWith(".lock",StringComparison.OrdinalIgnoreCase);
    }
    // This web component is installed by Codex and is not conversation data.
    // Recognize only the current user's desktop app profiles, including MSIX.
    internal static IEnumerable<string> InterfaceCaches(IEnumerable<string> roots){
        string roaming=Environment.GetEnvironmentVariable("APPDATA")??Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
        string local=Environment.GetEnvironmentVariable("LOCALAPPDATA")??Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        string desktop=Path.Combine(roaming,"Codex");
        string packages=Path.Combine(local,"Packages");
        foreach(string value in roots){
            string root=Path.GetFullPath(WindowsPath.Display(value)).TrimEnd('\\');
            if(!String.Equals(root,desktop,StringComparison.OrdinalIgnoreCase)){
                const string suffix=@"\LocalCache\Roaming\Codex";
                if(!root.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))continue;
                string family=root.Substring(0,root.Length-suffix.Length);
                if(!String.Equals(Path.GetDirectoryName(family),packages,StringComparison.OrdinalIgnoreCase)||
                    !Path.GetFileName(family).StartsWith("OpenAI.",StringComparison.OrdinalIgnoreCase))continue;
            }
            yield return Path.Combine(root,@"web\Codex\ZxcvbnData");
        }
    }
    internal static bool IsProvisioningGuard(string relative) {
        return System.Text.RegularExpressions.Regex.IsMatch(relative,
            @"\A\.codex-provisioning-[0-9a-fA-F]{16}\.guard\z",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase |
            System.Text.RegularExpressions.RegexOptions.CultureInvariant);
    }
    static bool SqliteFile(string p) {
        if(!p.EndsWith(".sqlite",StringComparison.OrdinalIgnoreCase)&&!p.EndsWith(".db",StringComparison.OrdinalIgnoreCase)) return false;
        using(var s=WindowsPath.OpenData(p,FileShare.ReadWrite|FileShare.Delete)) {
            byte[] h=new byte[16]; return s.Read(h,0,16)==16&&Encoding.ASCII.GetString(h)=="SQLite format 3\0";
        }
    }
    static void CheckCancel(CancellationToken ct) { ct.ThrowIfCancellationRequested(); }
    internal static bool IsExportImport(string relative){
        return System.Text.RegularExpressions.Regex.IsMatch(relative,@"\.[a-f0-9]{32}\.importing$");
    }
    internal static bool IsSqliteSidecar(string file){
        foreach(string suffix in new[]{"-wal","-shm","-journal"}){
            if(!file.EndsWith(suffix,StringComparison.OrdinalIgnoreCase))continue;
            string main=file.Substring(0,file.Length-suffix.Length);
            return File.Exists(WindowsPath.Io(main))&&SqliteFile(main);
        }
        return false;
    }
    public static Manifest Backup(Settings s,Action<string> progress,CancellationToken ct,out string final) { return BackupCore(s,progress,ct,out final,false); }
    internal static Manifest BackupCore(Settings s,Action<string> progress,CancellationToken ct,out string final,bool localTest,Action<CopyProgress> report=null,string snapshotRoot=null,DirectStore.PreviousFiles previous=null,string ownerSid=null,string kind="full") {
        CheckApps(s);
        if(!localTest&&!s.Share.StartsWith(@"\\")) throw new Exception("Требуется сетевой путь.");
        if(!Directory.Exists(WindowsPath.Io(snapshotRoot??s.Share))) throw new IOException("Папка хранилища недоступна.");
        Manifest m=new Manifest { ClientId=s.ClientId, OwnerSid=ownerSid, Consistency=s.WaitForCodex?"Codex process not detected; online SQLite snapshots":"Live files; independent online SQLite snapshots; no global atomic snapshot" };
        m.BackupKind=previous==null?"full":kind;
        m.BaseSnapshot=previous==null?null:previous.Name;
        m.ScheduledSlot=s.ScheduledSlot;
        m.ScheduledVersions=s.ScheduledVersions;
        if(!s.WaitForCodex) m.Notes.Add("Копия при работающем Codex: базы согласованы по отдельности; единый момент для всех файлов не гарантируется.");
        if(s.IncludeCodex && Directory.Exists(WindowsPath.Io(s.CodexHome)))
        m.Sources.Add(new SourceInfo {Label="codex",Original=Path.GetFullPath(WindowsPath.Display(s.CodexHome))});
        if(report!=null)report(new CopyProgress{Phase="Проверяем рабочие папки чатов"});
        var workspaces=ProjectSearch.CurrentWorkspaces(s,ct);
        var omissions=new BackupOmissions(m,workspaces,s.RestoreDependencies);
        if(s.IncludeCodex&&!m.Sources.Any(x=>x.Label=="codex")){
            omissions.Add(s.CodexHome,"Профиль Codex недоступен");
            foreach(string id in s.PreferredChatIds??new List<string>()){
                string title;omissions.Record(s.CodexHome,"Профиль Codex недоступен",id,s.SelectedChatNames!=null&&s.SelectedChatNames.TryGetValue(id,out title)?title:id);
            }
        }
        foreach(string id in s.AbsentChatIds??new List<string>()){
            string title;omissions.Record("","История чата не найдена",id,s.SelectedChatNames!=null&&s.SelectedChatNames.TryGetValue(id,out title)?title:id);
        }
        var currentPaths=workspaces.SelectMany(w=>new[]{w.Current}.Concat(w.Attachments.Values).Concat(w.Inputs.Where(p=>File.Exists(WindowsPath.Io(p))))).Where(p=>!String.IsNullOrEmpty(p)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var retired=new HashSet<string>(workspaces.SelectMany(w=>w.Previous.Concat(w.Attachments.Keys)),StringComparer.OrdinalIgnoreCase);
        var work=new List<string>(s.WorkFolders??new List<string>());
        work.RemoveAll(p=>retired.Contains(p)&&!File.Exists(WindowsPath.Io(p))&&!Directory.Exists(WindowsPath.Io(p)));
        foreach(string path in currentPaths){
            if(Inside(path,s.CodexHome)||s.IncludeExports&&Inside(path,s.ExportFolder))continue;
            if((s.ExcludedFolders??new List<string>()).Any(folder=>Inside(path,folder)))
                throw new IOException("Рабочие файлы чата находятся в исключённой папке: "+path);
            work.Add(path);
        }
        int index=0;
        foreach(string f in work.Where(x=>!String.IsNullOrWhiteSpace(x)).Distinct(StringComparer.OrdinalIgnoreCase)) {
            if(ProjectSearch.StoreInstallation(f))continue;
            if(!ProjectSearch.Allowed(f))throw new IOException("Выберите более узкий источник вместо "+f);
            FileAttributes attributes;
            if(!omissions.TryRead(f,()=>File.GetAttributes(WindowsPath.Io(f)),out attributes))continue;
            m.Sources.Add(new SourceInfo {Label="work_"+(++index).ToString("00"),Original=Path.GetFullPath(WindowsPath.Display(f))});
        }
        if(s.IncludeExports && Directory.Exists(WindowsPath.Io(s.ExportFolder))) m.Sources.Add(new SourceInfo {Label="chatgpt_exports",Original=Path.GetFullPath(WindowsPath.Display(s.ExportFolder))});
        else if(s.IncludeExports)omissions.Add(s.ExportFolder,"Папка экспортов недоступна");
        if(m.Sources.Count==0&&m.Skipped.Count>0)throw new NoFilesCopied(m);
        if(m.Sources.Count==0)throw new IOException("Нет данных Codex, рабочих папок или экспортов ChatGPT для копирования.");
        if(index==0) m.Notes.Add("Рабочие папки не выбраны.");
        var selectedSources=m.Sources.ToArray();
        var omitted=new HashSet<string>(s.ExcludedFolders??new List<string>(),StringComparer.OrdinalIgnoreCase);
        omitted.UnionWith(InterfaceCaches(selectedSources.Select(source=>source.Original)));
        foreach(var source in selectedSources)source.IsFile=File.Exists(WindowsPath.Io(source.Original));
        m.Dependencies=s.RestoreDependencies==null?null:s.RestoreDependencies.Where(e=>!ProjectSearch.StoreInstallation(e.To)).ToList();
        m.Sources.RemoveAll(child=>child.Label.StartsWith("work_") && selectedSources.Any(parent=>
            child!=parent && Engine.Inside(child.Original,parent.Original) &&
            !String.Equals(child.Original,parent.Original,StringComparison.OrdinalIgnoreCase) &&
            !omitted.Any(skip=>Engine.Inside(skip,parent.Original)&&Engine.Inside(child.Original,skip))));
        string baseDir=snapshotRoot??ComputerFolder(s.Share);
        string name=DateTime.UtcNow.ToString("yyyyMMddTHHmmssZ")+"_"+Environment.UserName+"_"+Guid.NewGuid().ToString("N").Substring(0,8);
        string outgoing=Path.Combine(baseDir,".partial_"+name); final=Path.Combine(baseDir,name);
        foreach(var source in m.Sources) {
            if(Inside(baseDir,source.Original)||Inside(source.Original,s.Share)||Inside(source.Original,Settings.Home)||Inside(Settings.Home,source.Original))
                throw new Exception("Источник пересекается с хранилищем или папкой приложения: "+source.Original);
        }
        Directory.CreateDirectory(WindowsPath.Io(outgoing));
        DirectStore.NoLink(outgoing);
        // Only a scheduled run can opt out. Manual backups always create verified ZIP volumes.
        bool compress=s.ScheduledSlot==null||s.Calendar==null||s.Calendar.ArchiveZip;
        string partial=compress?PointArchive.NewStage():outgoing;
        m.Notes.Add("Символические ссылки и junction сохраняются в манифесте. Временные каталоги Codex и lock-файлы пропускаются.");
        var stagedChatFiles=new List<string>();
        try {
            var plan=new List<PlannedFile>();
            var subset=s.ChatSelection;
            var scope=subset==null?null:subset.Scope(s.CodexHome,currentPaths);
            var selectedSessions=subset==null?null:new HashSet<string>(subset.Files,StringComparer.OrdinalIgnoreCase);
            var pendingLinks=new List<object>();
            var excluded=new HashSet<string>(omitted,StringComparer.OrdinalIgnoreCase);
            foreach(var source in m.Sources)excluded.Add(source.Original.TrimEnd('\\'));
            long totalBytes=0;
            if(report!=null)report(new CopyProgress {Phase="Подсчёт файлов"});
            foreach(var source in m.Sources) {
                bool rootLink;
                if(!omissions.TryRead(source.Original,()=>WindowsPath.IsStoredLink(source.Original,File.GetAttributes(WindowsPath.Io(source.Original))),out rootLink))continue;
                if(rootLink){
                    Directory.CreateDirectory(WindowsPath.Io(Path.Combine(partial,source.Label)));m.Directories.Add(source.Label);
                    pendingLinks.Add(new {Original=source.Original,Path=Path.Combine(source.Label,Path.GetFileName(source.Original))});continue;
                }
                if(source.IsFile==true){
                    var single=new FileInfo(WindowsPath.Io(source.Original));
                    long bytes;if(!omissions.TryRead(source.Original,()=>single.Length,out bytes))continue;
                    Directory.CreateDirectory(WindowsPath.Io(Path.Combine(partial,source.Label)));
                    m.Directories.Add(source.Label);
                    plan.Add(new PlannedFile{Source=source.Original,Relative=Path.Combine(source.Label,single.Name),Length=bytes});
                    totalBytes+=bytes;
                    continue;
                }
                var stack=new Stack<string>(); stack.Push(source.Original);
                while(stack.Count>0) {
                    CheckCancel(ct);
                    string dir=stack.Pop(); string dirRel=dir.Substring(source.Original.TrimEnd('\\').Length).TrimStart('\\');
                    string[] children,files;
                    if(!omissions.TryRead(dir,()=>WindowsPath.Directories(dir).ToArray(),out children)||
                       !omissions.TryRead(dir,()=>WindowsPath.Files(dir).ToArray(),out files))continue;
                    string directoryRelative=Path.Combine(source.Label,dirRel);m.Directories.Add(directoryRelative);
                    Directory.CreateDirectory(WindowsPath.Io(Path.Combine(partial,directoryRelative)));
                    foreach(string child in children) {
                        if(scope!=null&&!scope.Allows(source.Original,child))continue;
                        if(excluded.Contains(child) || String.Equals(child,s.CodexHome,StringComparison.OrdinalIgnoreCase) || String.Equals(child,s.ExportFolder,StringComparison.OrdinalIgnoreCase))continue;
                        string rel=child.Substring(source.Original.TrimEnd('\\').Length).TrimStart('\\');
                        if(source.Label=="codex"&&Ephemeral(rel)) continue;
                        bool link;if(!omissions.TryRead(child,()=>WindowsPath.IsStoredLink(child,File.GetAttributes(WindowsPath.Io(child))),out link))continue;
                        if(link) {pendingLinks.Add(new {Original=child,Path=Path.Combine(source.Label,rel)});continue;}
                        stack.Push(child);
                    }
                    foreach(string file in files) {
                        if(scope!=null&&!scope.Allows(source.Original,file))continue;
                        if(excluded.Contains(file))continue;
                        CheckCancel(ct);
                        string rel=file.Substring(source.Original.TrimEnd('\\').Length).TrimStart('\\');
                        if(source.Label=="codex"&&OmitSession(rel,file,selectedSessions))continue;
                        if(source.Label=="chatgpt_exports" && IsExportImport(rel))continue;
                        if(source.Label=="codex" && IsProvisioningGuard(rel)) {
                            m.Notes.Add("Пропущена служебная блокировка Codex: " + rel);
                            continue;
                        }
                        if(source.Label=="codex"&&Ephemeral(rel)) continue;
                        bool link,sidecar;
                        if(!omissions.TryRead(file,()=>WindowsPath.IsStoredLink(file,File.GetAttributes(WindowsPath.Io(file))),out link))continue;
                        if(link) {pendingLinks.Add(new {Original=file,Path=Path.Combine(source.Label,rel)});continue;}
                        if(!omissions.TryRead(file,()=>IsSqliteSidecar(file),out sidecar)||sidecar)continue;
                        string relative=source.Label+"\\"+rel;
                        long length;if(!omissions.TryRead(file,()=>new FileInfo(WindowsPath.Io(file)).Length,out length))continue;
                        plan.Add(new PlannedFile {Source=file,Relative=relative,Length=length});
                        totalBytes+=length;
                    }
                }
            }
            if(subset!=null){
                var planned=new HashSet<string>(plan.Select(file=>file.Source),StringComparer.OrdinalIgnoreCase);
                foreach(string absent in selectedSessions.Concat(subset.Databases.Keys).Where(path=>!planned.Contains(path)))
                    omissions.Add(absent,"Источник истории не найден");
                if(report!=null)report(new CopyProgress{Phase="Подготовка записей чата"});
                foreach(var item in plan.ToArray()){
                    const string prefix=@"codex\";
                    string rel=item.Relative.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)?item.Relative.Substring(prefix.Length):"";
                    if(!subset.NeedsPreparation(item.Source,rel))continue;
                    CheckCancel(ct);
                    Directory.CreateDirectory(WindowsPath.Io(Sqlite.StagingRoot));
                    item.Prepared=Path.Combine(Sqlite.StagingRoot,Guid.NewGuid().ToString("N")+".tmp");
                    stagedChatFiles.Add(item.Prepared);
                    try{
                    SourceUnavailable.Read(()=>{using(WindowsPath.OpenData(item.Source,FileShare.ReadWrite|FileShare.Delete))return true;});
                    if(String.Equals(rel,"session_index.jsonl",StringComparison.OrdinalIgnoreCase))
                        subset.CopyIndex(item.Source,item.Prepared,ct);
                    else if(String.Equals(rel,".codex-global-state.json",StringComparison.OrdinalIgnoreCase))
                        ModuleCall<bool>("subset_sidebar.py",new {Source=item.Source,Target=item.Prepared,subset.Ids,subset.ProjectIds},"Подготовка списка чатов",ct);
                    else Sqlite.Snapshot(item.Source,item.Prepared,ct,File.Move,subset);
                    }catch(SourceUnavailable ex){
                        omissions.Add(item.Source,ex.Message);totalBytes-=item.Length;plan.Remove(item);continue;
                    }catch(IOException){
                        // Only skip when the original has actually become unavailable.
                        bool readable;
                        if(omissions.TryRead(item.Source,()=>{using(WindowsPath.OpenData(item.Source,FileShare.ReadWrite|FileShare.Delete))return true;},out readable))throw;
                        totalBytes-=item.Length;plan.Remove(item);continue;
                    }
                    long length=new FileInfo(WindowsPath.Io(item.Prepared)).Length;
                    totalBytes+=length-item.Length;item.Length=length;
                }
            }
            if(pendingLinks.Count!=0){
                var captured=LinkTool<CapturedLinks>("capture_available",new {Items=pendingLinks,Roots=m.Sources});
                m.Links=captured.Links;
                foreach(var skip in captured.Skipped)omissions.Add(skip.Path,skip.Reason);
            }
            long written=0;
            Action<string> publish=phase=>{
                if(report!=null)report(new CopyProgress {Phase=phase,TotalBytes=totalBytes,WrittenBytes=written,
                    TotalFiles=plan.Count,WrittenFiles=m.Files.Count});
            };
            byte[] buffer=new byte[1024*1024];
            publish("Копирование");
            foreach(var item in plan) {
                CheckCancel(ct);
                string destination=Path.Combine(partial,item.Relative);
                progress("Копирование: "+item.Relative);
                string sourceHash=null;
                long copiedLength=0;
                Action<string,string> transfer=(source,target)=>{
                    bool shared;
                    bool export=item.Relative.StartsWith(@"chatgpt_exports\",StringComparison.OrdinalIgnoreCase);
                    shared=false;
                    using(var input=SourceUnavailable.Read(()=>OpenSource(source,export,out shared))){
                        var before=new FileInfo(WindowsPath.Io(source));
                        long length=SourceUnavailable.Read(()=>before.Length);
                        DateTime modified=before.LastWriteTimeUtc;
                        totalBytes+=length-item.Length;
                        bool reused=previous!=null && previous.TryLink(input,target,item.Relative,length,ct,out sourceHash);
                        if(reused){copiedLength=length;written+=length;}
                        else{
                            input.Position=0;
                            using(var hash=SHA256.Create())
                            using(var output=new FileStream(WindowsPath.Io(target),FileMode.CreateNew,FileAccess.Write,FileShare.None)){
                                int count;
                                while((count=ReadBlock(input,buffer,source))>0){
                                    CheckCancel(ct);
                                    output.Write(buffer,0,count);
                                    hash.TransformBlock(buffer,0,count,null,0);
                                    copiedLength+=count;
                                    written+=count;
                                    publish("Копирование");
                                }
                                output.Flush(true);
                                hash.TransformFinalBlock(buffer,0,0);
                                sourceHash=BitConverter.ToString(hash.Hash).Replace("-","").ToLowerInvariant();
                            }
                        }
                        if(shared){
                            input.Position=0;
                            if(StreamHash(input,buffer,ct,null,source)!=sourceHash)throw new SourceUnavailable("Файл изменился во время копирования");
                        }
                        var after=new FileInfo(WindowsPath.Io(source));
                        if(copiedLength!=length || SourceUnavailable.Read(()=>after.Length)!=length || after.LastWriteTimeUtc!=modified){
                            throw new SourceUnavailable("Файл изменился во время копирования");
                        }
                        if(!reused)File.SetLastWriteTimeUtc(WindowsPath.Io(target),modified);
                    }
                };
                try{
                    if(item.Prepared!=null)transfer(item.Prepared,destination);
                    else if(SourceUnavailable.Read(()=>SqliteFile(item.Source))) Sqlite.Snapshot(item.Source,destination,ct,transfer,subset);
                    else transfer(item.Source,destination);
                }catch(SourceUnavailable ex){
                    omissions.Add(item.Source,ex.Message);
                    File.Delete(WindowsPath.Io(destination));
                    written-=copiedLength;totalBytes-=item.Length;continue;
                }
                var entry=new Entry {Path=item.Relative,Bytes=copiedLength,Sha256=sourceHash};
                m.Files.Add(entry);m.Bytes+=entry.Bytes;
                publish("Копирование");
            }
            CheckApps(s);
            progress("Проверка SHA-256 всех сохранённых файлов…"); VerifyLoose(partial,m,ct,report);
            string manifestFile=Path.Combine(partial,"manifest.json");
            Json.Write(manifestFile,m);
            List<string> savedTitles=null;
            if(m.Sources.Any(x=>x.Label=="codex")){
                progress("Проверяем чаты, проекты и связанные файлы…");
                if(report!=null)report(new CopyProgress{Phase="Проверяем состав чатов"});
                var names=workspaces.ToDictionary(w=>w.Id,w=>w.Title);
                foreach(string id in s.PreferredChatIds??new List<string>()){
                    string title;
                    if(!names.ContainsKey(id))names[id]=s.SelectedChatNames!=null&&s.SelectedChatNames.TryGetValue(id,out title)?title:id;
                }
                var audit=ModuleCall<BackupAudit>("import_codex.py",new {Mode="audit_backup",Root=partial,Hash=Hash(manifestFile),Preferred=s.PreferredChatIds,Names=names,Progress=report!=null},"Проверка состава",ct,report);
                m.ChatTitles=audit.Titles;
                savedTitles=audit.SavedTitles;
                m.HasSavedChats=m.ChatTitles.Count>0||savedTitles.Count>0;
                foreach(var resolved in audit.Resolved)m.Skipped.RemoveAll(same=>same.ChatId==resolved.ChatId&&String.Equals(same.Path,resolved.Path,StringComparison.OrdinalIgnoreCase));
                foreach(var skip in audit.Skipped)omissions.Record(skip.Path,skip.Reason,skip.ChatId,skip.ChatTitle);
            }
            if(m.Skipped.Count>0){
                if(m.ScheduledVersions!=null){
                    foreach(var skip in m.Skipped)m.ScheduledVersions.Remove(skip.ChatId??"@other");
                }
                if(m.Files.Count==0)throw new NoFilesCopied(m);
            }
            CheckCancel(ct);
            var titleChats=savedTitles!=null&&savedTitles.Count>0?savedTitles:m.ChatTitles;
            if(titleChats!=null && s.PreferredChatIds!=null && s.PreferredChatIds.Count>0)
                titleChats=titleChats.Take(s.PreferredChatIds.Distinct(StringComparer.OrdinalIgnoreCase).Count()).ToList();
            m.Title=ChatTitle(titleChats);
            if(!String.IsNullOrEmpty(m.Title)){
                var safe=new string(m.Title.Select(c=>Char.IsControl(c)||Path.GetInvalidFileNameChars().Contains(c)?' ':c).ToArray());
                safe=safe.Substring(0,Math.Min(60,safe.Length)).Trim().TrimEnd('.');
                if(safe.Length>0&&Char.IsHighSurrogate(safe[safe.Length-1]))safe=safe.Substring(0,safe.Length-1);
                int suffix=name.LastIndexOf('_');
                if(safe.Length>0)final=Path.Combine(baseDir,name.Insert(suffix,"_"+safe));
            }else m.Title=m.Sources.All(x=>x.Label=="chatgpt_exports")?"Экспорты ChatGPT":"Файлы и настройки";
            if(m.Skipped.Count>0)m.Title+=" · с пропусками";
            Dictionary<string,long[]> inventory=null;
            if(compress){
                Json.Write(manifestFile,m);
                publish("Архивация и проверка SHA-256");
                inventory=PointArchive.Pack(partial,outgoing,previous==null?null:previous.ArchiveRoot,ct,report);
                m.ArchiveBytes=inventory.Values.Sum(info=>info[0]);
                m.Format=2;
            }
            string publishedManifest=Path.Combine(outgoing,"manifest.json");
            string expected=Json.WriteHashed(publishedManifest,m);
            CheckCancel(ct);
            if(report!=null)report(new CopyProgress{Phase="Завершаем резервную копию"});
            CheckCancel(ct);
            if(Hash(publishedManifest)!=expected)throw new IOException("Описание копии изменилось при записи. Повторите копирование.");
            if(compress)PointArchive.CheckVolumes(outgoing,inventory,ct);
            CheckCancel(ct);
            Json.Write(Path.Combine(outgoing,"complete.json"),new {ManifestSha256=expected,CompletedUtc=DateTime.UtcNow.ToString("o")});
            CheckCancel(ct);
            Directory.Move(WindowsPath.Io(outgoing),WindowsPath.Io(final));
            return m;
        } catch(Exception failure) {
            // An incomplete folder never becomes a restore point. It is kept for diagnosis.
            try {File.WriteAllText(WindowsPath.Io(Path.Combine(outgoing,"INCOMPLETE.txt")),"Незавершённая копия. Не использовать для восстановления."+Environment.NewLine+failure.Message);} catch {}
            throw;
        }finally{
            if(compress)m.CleanupWarning=PointArchive.CleanupBackupStage(partial);
            foreach(string temp in stagedChatFiles){
                try{File.Delete(WindowsPath.Io(temp));}
                catch(IOException){}catch(UnauthorizedAccessException){}
            }
        }
    }
    public static string SafeChild(string root,string rel) {
        if(String.IsNullOrWhiteSpace(rel)||Path.IsPathRooted(rel)||rel.Contains(":")) throw new InvalidDataException("Недопустимый путь в манифесте.");
        foreach(string part in rel.Split('\\','/')){
            if(part.Length==0||part.TrimEnd(' ','.')!=part||part.IndexOfAny(Path.GetInvalidFileNameChars())>=0||
                System.Text.RegularExpressions.Regex.IsMatch(part,@"^(CON|PRN|AUX|NUL|CONIN\$|CONOUT\$|COM[0-9¹²³]|LPT[0-9¹²³])(?:\.|$)",System.Text.RegularExpressions.RegexOptions.IgnoreCase))
                throw new InvalidDataException("Недопустимое имя в манифесте.");
        }
        string p=Path.GetFullPath(Path.Combine(root,rel));
        if(!Inside(p,root)||p.Equals(Path.GetFullPath(root),StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Путь выходит за пределы копии.");
        return p;
    }
    public static void Verify(string root,Manifest m,CancellationToken ct) {
        VerifyWithProgress(root,m,ct,null);
    }
    internal static void VerifyWithProgress(string root,Manifest m,CancellationToken ct,Action<CopyProgress> report) {
        if(m.Format==2){PointArchive.Run("verify",root,null,null,ct,report);return;}
        VerifyLoose(root,m,ct,report);
    }
    static void VerifyLoose(string root,Manifest m,CancellationToken ct,Action<CopyProgress> report=null) {
        var buffer=new byte[128*1024];
        long bytes=0;
        long lastBytes=0,byteStep=Math.Max(8L*1024*1024,m.Bytes/50);
        int files=0;
        var clock=Stopwatch.StartNew();
        Action<bool> publish=force=>{
            if(report==null||(!force&&clock.ElapsedMilliseconds<200&&bytes-lastBytes<byteStep))return;
            report(new CopyProgress{Phase="Проверка SHA-256",VerifyingFiles=true,TotalFiles=m.Files.Count,
                WrittenFiles=files,TotalBytes=m.Bytes,WrittenBytes=bytes});
            lastBytes=bytes;clock.Restart();
        };
        Action<long> advance=null;
        if(report!=null)advance=count=>{bytes+=count;publish(false);};
        publish(true);
        foreach(var e in m.Files) {
            CheckCancel(ct);string p=SafeChild(root,e.Path);
            if(!File.Exists(WindowsPath.Io(p))||new FileInfo(WindowsPath.Io(p)).Length!=e.Bytes||RestoreHash(p,buffer,ct,advance)!=e.Sha256) throw new InvalidDataException("Ошибка проверки файла: "+e.Path);
            files++;publish(false);
        }
        publish(true);
    }
    public static Manifest ReadComplete(string snapshot) {
        string digest;return ReadComplete(snapshot,out digest);
    }
    static T ReadMetadata<T>(string path){
        try{return Json.Read<T>(path);}
        catch(Exception ex){
            // JavaScriptSerializer can wrap conversion errors in a plain Exception.
            Exception cause=ex.GetBaseException();
            if(!(cause is FormatException||cause is OverflowException||cause is InvalidCastException))throw;
            throw new InvalidDataException("Неверное значение в описании копии: "+Path.GetFileName(path),ex);
        }
    }
    internal static Manifest ReadComplete(string snapshot,out string digest) {
        var complete=ReadMetadata<Dictionary<string,object>>(Path.Combine(snapshot,"complete.json"));
        digest=Hash(Path.Combine(snapshot,"manifest.json"));
        object expected;
        if(complete==null||!complete.TryGetValue("ManifestSha256",out expected)||!String.Equals(expected as string,digest,StringComparison.Ordinal))
            throw new InvalidDataException("Повреждён манифест копии.");
        var m=ReadMetadata<Manifest>(Path.Combine(snapshot,"manifest.json"));
        if(m==null||(m.Format!=1&&m.Format!=2)) throw new InvalidDataException("Неподдерживаемый формат копии.");
        if(m.Files==null||m.Files.Any(f=>f==null||String.IsNullOrWhiteSpace(f.Path)||f.Bytes<0)||
           m.Directories==null||(m.Skipped!=null&&m.Skipped.Any(skip=>skip==null)))
            throw new InvalidDataException("Некорректный список файлов резервной копии.");
        return m;
    }
    static T LinkTool<T>(string mode,object data){
        return ModuleCall<T>("links.py "+mode,data,"Обработка ссылок");
    }
    internal static string ChatTitle(IList<string> titles){
        if(titles==null||titles.Count==0)return null;
        string first=System.Text.RegularExpressions.Regex.Replace(titles[0],@"\s+"," ").Trim();
        return first+(titles.Count>1?" · ещё "+(titles.Count-1):"");
    }
    internal static T ModuleCall<T>(string arguments,object data,string operation,CancellationToken token=default(CancellationToken),Action<CopyProgress> report=null){
        return DiscoveryRuntime.Run(arguments,process=>{
          using(token.Register(()=>{try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}})){
            var output=process.StandardOutput.ReadToEndAsync();var error=new StringBuilder();
            process.ErrorDataReceived+=(sender,eventArgs)=>{
                var line=eventArgs.Data;if(line==null)return;
                if(report!=null&&line.StartsWith("P ",StringComparison.Ordinal)){
                    try{var update=Json.Serializer().Deserialize<CopyProgress>(line.Substring(2));
                        if(update!=null&&!String.IsNullOrEmpty(update.Phase)){report(update);return;}}
                    catch(ArgumentException){}catch(InvalidOperationException){}
                }
                error.AppendLine(line);
            };
            process.BeginErrorReadLine();
            DiscoveryRuntime.SendRequest(process,data);
            process.WaitForExit();
            token.ThrowIfCancellationRequested();
            if(process.ExitCode!=0)throw new IOException(operation+": "+(output.Result.Trim().Length==0?error.ToString():Json.Serializer().Deserialize<string>(output.Result)));
            return Json.Serializer().Deserialize<T>(output.Result);
          }
        },true);
    }
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern bool CreateDirectoryW(string path,IntPtr security);
    static string NewRestoreSubfolder(string parent,string createdUtc,string storageRoot,CancellationToken ct) {
        var date=DateTimeOffset.Parse(createdUtc,System.Globalization.CultureInfo.InvariantCulture).ToLocalTime();
        string name="Восстановлено "+date.ToString("yyyy-MM-dd HH-mm-ss",System.Globalization.CultureInfo.InvariantCulture);
        for(int number=1;;number++){
            ct.ThrowIfCancellationRequested();
            string folder=Path.Combine(parent,number==1?name:name+" ("+number+")");
            if(Inside(storageRoot,folder))continue;
            // Claim the name in a single operation, including when two clients restore the same point.
            if(CreateDirectoryW(WindowsPath.Io(folder),IntPtr.Zero))return folder;
            int error=Marshal.GetLastWin32Error();
            if(error!=183&&error!=80)throw new IOException("Не удалось создать папку восстановления: "+folder+". "+new System.ComponentModel.Win32Exception(error).Message);
        }
    }
    public static void Restore(string snapshot,string target,Action<string> progress,CancellationToken ct,bool externalLinks=false) {
        Restore(snapshot,target,progress,ct,externalLinks,snapshot,false);
    }
    delegate uint CopyCallback(long size,long transferred,long streamSize,long streamTransferred,uint stream,uint reason,IntPtr source,IntPtr dest,IntPtr data);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern bool CopyFileExW(string source,string dest,CopyCallback progress,IntPtr data,IntPtr cancel,uint flags);
    internal static string Restore(string snapshot,string target,Action<string> progress,CancellationToken ct,bool externalLinks,string storageRoot,bool allowSubfolder,Action<RestoreProgress> report=null) {
        Manifest m=ReadComplete(snapshot);
        return PointArchive.WithFiles(snapshot,m,false,ct,report,path=>RestoreLoose(path,m,target,progress,ct,externalLinks,storageRoot,allowSubfolder,report));
    }
    static string RestoreLoose(string snapshot,Manifest m,string target,Action<string> progress,CancellationToken ct,bool externalLinks,string storageRoot,bool allowSubfolder,Action<RestoreProgress> report){
        if(Inside(target,storageRoot))throw new IOException("Выберите папку восстановления вне хранилища.");
        string ioTarget=WindowsPath.Io(target);
        if(File.Exists(ioTarget))throw new IOException("Выбран файл. Укажите папку для восстановления.");
        bool occupied=Directory.Exists(ioTarget)&&Directory.EnumerateFileSystemEntries(ioTarget).Any();
        if(occupied&&!allowSubfolder)throw new IOException("Выберите новую или пустую папку восстановления.");
        if(!occupied&&Inside(storageRoot,target))throw new IOException("Выберите папку восстановления вне хранилища.");
        var clock=Stopwatch.StartNew();
        long bytes=m.Files.Sum(e=>e.Bytes),processed=0,written=0;
        int checkedFiles=0,restored=0;
        bool verifying=true;
        string phase="Проверяем файлы копии";
        Action<bool> publish=force=>{
            if(report==null||(!force&&clock.ElapsedMilliseconds<200))return;
            double fraction=bytes>0?processed/(3d*bytes):(checkedFiles+2d*restored)/Math.Max(1,3d*m.Files.Count);
            report(new RestoreProgress{Phase=phase,Percent=Math.Min(99,(int)(100*fraction)),Files=verifying?checkedFiles:restored,Total=m.Files.Count,Written=verifying?-1:written});
            clock.Restart();
        };
        byte[] buffer=report==null?null:new byte[1024*1024];
        Action<long> read=n=>{processed+=n;publish(false);};
        progress("Проверка резервной копии…");publish(true);
        if(report==null)VerifyLoose(snapshot,m,ct);
        else foreach(var e in m.Files){
            CheckCancel(ct);string src=SafeChild(snapshot,e.Path);
            if(!File.Exists(WindowsPath.Io(src))||new FileInfo(WindowsPath.Io(src)).Length!=e.Bytes||RestoreHash(src,buffer,ct,read)!=e.Sha256)
                throw new InvalidDataException("Ошибка проверки файла: "+e.Path);
            checkedFiles++;publish(false);
        }
        if(occupied)target=NewRestoreSubfolder(target,m.CreatedUtc,storageRoot,ct);
        else Directory.CreateDirectory(ioTarget);
        foreach(string d in m.Directories) Directory.CreateDirectory(WindowsPath.Io(SafeChild(target,d)));
        verifying=false;phase="Восстанавливаем и проверяем файлы";publish(true);
        foreach(var e in m.Files) {
            CheckCancel(ct);string dest=SafeChild(target,e.Path);Directory.CreateDirectory(WindowsPath.Io(Path.GetDirectoryName(dest)));
            progress("Восстановление: "+e.Path);
            string src=WindowsPath.Io(SafeChild(snapshot,e.Path));
            if(report==null)File.Copy(src,WindowsPath.Io(dest),false);
            else{
                long previous=0;
                CopyCallback callback=(size,done,streamSize,streamDone,stream,reason,from,to,data)=>{
                    long delta=done-previous;processed+=delta;written+=delta;previous=done;publish(false);
                    return ct.IsCancellationRequested?1u:0u;
                };
                if(!CopyFileExW(src,WindowsPath.Io(dest),callback,IntPtr.Zero,IntPtr.Zero,1)){
                    int error=Marshal.GetLastWin32Error();CheckCancel(ct);
                    throw new IOException("Не удалось восстановить "+e.Path+". "+new System.ComponentModel.Win32Exception(error).Message);
                }
                processed+=e.Bytes-previous;written+=e.Bytes-previous;
            }
            if((report==null?Hash(dest):RestoreHash(dest,buffer,ct,read))!=e.Sha256) throw new InvalidDataException("Ошибка проверки восстановленного файла: "+e.Path);
            restored++;publish(false);
        }
        phase="Завершаем восстановление";publish(true);
        File.Copy(WindowsPath.Io(Path.Combine(snapshot,"manifest.json")),WindowsPath.Io(Path.Combine(target,"manifest.json")),false);
        using(var instructions=new StreamWriter(new FileStream(WindowsPath.Io(Path.Combine(target,"RESTORE.txt")),FileMode.CreateNew,FileAccess.Write,FileShare.None),Encoding.UTF8))
            instructions.Write("Файлы извлечены и проверены SHA-256. Исходные пути перечислены в manifest.json.\r\nЗакройте Codex, переименуйте текущую .codex для отката и верните содержимое codex в исходную папку .codex.\r\nРабочие папки находятся в work_XX. ChatGPT — в chatgpt_exports.\r\nЕсли приложение было запущено во время резервирования, единого момента состояния всех файлов не гарантируется.\r\n");
        if(m.Links!=null && m.Links.Count>0){
            phase="Восстанавливаем ссылки";publish(true);
            progress("Восстановление и проверка ссылок…");
            var omitted=LinkTool<List<string>>("restore",new {Root=target,Items=m.Links,External=externalLinks});
            if(omitted.Count>0)File.AppendAllLines(WindowsPath.Io(Path.Combine(target,"RESTORE.txt")),new[]{"Внешние ссылки, оставленные по выбору пользователя:"}.Concat(omitted),Encoding.UTF8);
        }
        return target;
    }
}
public static class Sqlite {
    internal static string StagingRoot=Path.Combine(Settings.Home,"staging");
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_open_v2(byte[] p,out IntPtr db,int flags,byte[] vfs);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_close(IntPtr db);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_backup_init(IntPtr dst,byte[] dn,IntPtr src,byte[] sn);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_step(IntPtr b,int pages);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern int sqlite3_backup_finish(IntPtr b);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] public static extern int sqlite3_exec(IntPtr db,byte[] sql,IntPtr callback,IntPtr arg,out IntPtr err);
    [DllImport("winsqlite3.dll",CallingConvention=CallingConvention.Cdecl)] static extern void sqlite3_free(IntPtr p);
    [UnmanagedFunctionPointer(CallingConvention.Cdecl)] delegate int QueryCallback(IntPtr arg,int count,IntPtr values,IntPtr names);
    [DllImport("winsqlite3.dll",EntryPoint="sqlite3_exec",CallingConvention=CallingConvention.Cdecl)] static extern int ExecQuery(IntPtr db,byte[] sql,QueryCallback callback,IntPtr arg,out IntPtr err);
    static byte[] U(string s) {return Encoding.UTF8.GetBytes(s+"\0");}
    static string Error(IntPtr db) {return Marshal.PtrToStringAnsi(sqlite3_errmsg(db));}
    public static IntPtr Open(string p,int flags) {
        IntPtr db;int rc=sqlite3_open_v2(U(p.Length>=240?WindowsPath.Io(p):p),out db,flags,p.Length>=240?U("win32-longpath"):null);
        if(rc==0)return db;
        string error=Error(db);sqlite3_close(db);
        if(flags==1&&(rc==5||rc==6||rc==14))throw new SourceUnavailable(rc==14?"Не удалось открыть исходную базу данных":"Исходная база данных занята");
        throw new IOException(error);
    }
    public static void Exec(IntPtr db,string sql) {IntPtr e;int rc=sqlite3_exec(db,U(sql),IntPtr.Zero,IntPtr.Zero,out e);if(rc!=0){string s=Marshal.PtrToStringAnsi(e);sqlite3_free(e);throw new IOException(s);}}
    public static void Close(IntPtr db) {sqlite3_close(db);}
    public static string Scalar(IntPtr db,string sql) {
        string result=null;QueryCallback callback=(a,n,values,names)=>{if(n>0){IntPtr p=Marshal.ReadIntPtr(values);result=p==IntPtr.Zero?null:Marshal.PtrToStringAnsi(p);}return 0;};
        IntPtr error;int rc=ExecQuery(db,U(sql),callback,IntPtr.Zero,out error);GC.KeepAlive(callback);
        if(rc!=0){string message=Marshal.PtrToStringAnsi(error);sqlite3_free(error);throw new IOException(message);}return result;
    }
    public static void Snapshot(string source,string dest,CancellationToken ct,Action<string,string> transfer=null,ChatSubset subset=null) {
        string local=Path.Combine(StagingRoot,Guid.NewGuid().ToString("N")+".sqlite");Directory.CreateDirectory(WindowsPath.Io(Path.GetDirectoryName(local)));
        IntPtr src=IntPtr.Zero,dst=IntPtr.Zero,b=IntPtr.Zero;
        try {
            bool selectedHistory=subset!=null&&subset.ContentPaths!=null&&subset.Databases.ContainsKey(source)&&
                System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(source),@"^thread_history_\d+\.sqlite$",System.Text.RegularExpressions.RegexOptions.IgnoreCase)&&
                Engine.ModuleCall<bool>("snapshot_history.py",new {Source=source,Destination=local,subset.Ids},"Чтение истории выбранных чатов",ct);
            dst=Open(local,2|4);
            if(!selectedHistory){
                src=Open(source,1);
                b=sqlite3_backup_init(dst,U("main"),src,U("main"));if(b==IntPtr.Zero) throw new IOException(Error(dst));
                var clock=Stopwatch.StartNew(); int rc;
                do { ct.ThrowIfCancellationRequested();if(clock.Elapsed.TotalMinutes>5)throw new IOException("Превышено время SQLite snapshot: "+source);rc=sqlite3_backup_step(b,256);
                    if(rc==5||rc==6){if(clock.Elapsed.TotalSeconds>5)throw new SourceUnavailable("База данных занята другим процессом");Thread.Sleep(100);}
                    else if((rc&255)==11||(rc&255)==26)throw new SourceUnavailable("Исходная база SQLite повреждена или имеет неподдерживаемый формат");
                    else if(rc!=0&&rc!=101) throw new IOException("SQLite backup: "+Error(dst));
                } while(rc!=101);
                int finish=sqlite3_backup_finish(b);b=IntPtr.Zero;if(finish!=0)throw new IOException(Error(dst));
                Close(src);src=IntPtr.Zero;
            }
            if(subset!=null)subset.FilterSnapshot(source,dst,ct);
            if(Scalar(dst,"PRAGMA quick_check;")!="ok")throw new InvalidDataException("SQLite quick_check failed: "+source);
            Close(dst);dst=IntPtr.Zero;
            if(transfer==null) File.Copy(WindowsPath.Io(local),WindowsPath.Io(dest),false); else transfer(local,dest);
        } finally {if(b!=IntPtr.Zero)sqlite3_backup_finish(b);if(dst!=IntPtr.Zero)Close(dst);if(src!=IntPtr.Zero)Close(src);if(File.Exists(WindowsPath.Io(local)))File.Delete(WindowsPath.Io(local));}
    }
}
public sealed partial class MainForm:Form {
    volatile CopyProgress transferProgress;
    readonly Stopwatch backupClock=new Stopwatch();
    BackupIconAnimation backupIcon;
    int consecutiveErrors;
    readonly Settings settings;
    readonly System.Windows.Forms.Timer timer;
    NotifyIcon tray;
    bool busy,exit,retryPending;
    CancellationTokenSource cancellation;
    Button backup;
    string currentState="Готово",lastError="";
    DateTime nextTry=DateTime.MinValue;
    string scheduledWait;
    public MainForm(Settings s,bool hidden,bool previewMode=false) {
        settings=s;Slate.Dark=false;Font=ClientFonts.Body(10);StartPosition=FormStartPosition.CenterScreen;
        timer=new System.Windows.Forms.Timer {Interval=1000};timer.Tick+=(a,b)=>Tick();
        if(!previewMode)timer.Start();
        BuildClientWindow(hidden,previewMode);
    }
    static string SizeText(long n){return n>=1073741824?((double)n/1073741824).ToString("0.00")+" ГБ":((double)n/1048576).ToString("0.0")+" МБ";}
    static string Volume(long bytes) {
        if(bytes<1024)return bytes+" Б";
        if(bytes<1048576)return ((double)bytes/1024).ToString("0.#")+" КБ";
        return SizeText(bytes);
    }
    void ShowMain(){Show();WindowState=FormWindowState.Normal;Activate();}
    static void OpenFolder(string p){try{Process.Start("explorer.exe","\""+p+"\"");}catch(Exception e){MessageBox.Show(e.Message);}}
    void Log(string s){try{File.AppendAllText(WindowsPath.Io(Path.Combine(Settings.Home,"activity.log")),DateTime.Now.ToString("s")+" "+s+Environment.NewLine,Encoding.UTF8);}catch{}}
    void Ui(Action action){if(!IsDisposed&&IsHandleCreated)BeginInvoke(action);}
    void UpdateDetail(){
        backupIcon.SetActive(transferProgress!=null||currentState=="Восстановление");
        RenderLocal();
    }
    void Tick(){
        CheckUpdateTimer();
        CheckStorage();
        CheckIdleApps();
        if(Visible)UpdateDetail();else RefreshStorage();
        if(!settings.Configured||!Connected)return;
        if(busy||selectingSources||OwnedForms.Length!=0||DateTime.UtcNow<nextTry)return;
        if(retryPending){RunBackup(false,scheduledWait);return;}
        var slot=settings.Calendar.DueSlot(DateTime.UtcNow);
        if(slot!=null)RunBackup(false,slot);
    }
    void SetBusy(bool value){
        busy=value;
        timer.Interval=value?250:1000;
        scheduleSwitch.Enabled=scheduleCard.Enabled=!value;
        RefreshStorage();
    }
    void StartBackup(bool chooseSources=true){
        RunBackup(chooseSources,null);
    }
    void RunBackup(bool chooseSources,string slot){
        if(busy||selectingSources)return;
        if(!settings.Configured||!Connected){((ActionTile)backup).Message="Дождитесь подключения хранилища";return;}
        if(chooseSources && !EditWorkFolders(true))return;
        if(!Connected){((ActionTile)backup).Message="Папка для копий сейчас недоступна";return;}
        ((ActionTile)backup).Message="";dashboardHints.SetToolTip(backup,null);
        SetBusy(true);
        if(chooseSources||!retryPending){
            transferProgress=new CopyProgress {Phase="Подготовка"};currentState="Копирование";lastError="";
        }
        UpdateDetail();cancellation=new CancellationTokenSource();var token=cancellation.Token;
        backupClock.Restart();
        scheduledWait=slot;
        Task.Run(()=>{
            Settings copy=null;
            Manifest m=null,empty=null;string path="",error="",journalError=null;bool deferred=false,noChanges=false;
            try{
                var serializer=Json.Serializer();
                copy=serializer.Deserialize<Settings>(serializer.Serialize(settings));
                if(slot!=null){copy.ScheduledSlot=slot;copy.Scheme.Kind=copy.Calendar.Kind;copy.WaitForCodex=true;}
                if(!ScheduledChats.Enabled(copy)&&Engine.ShouldCloseForSchedule(copy)){
                    Engine.CloseScheduledCodex(token,()=>transferProgress=new CopyProgress{Phase="Закрываем Codex по расписанию"});
                }
                m=DirectStore.Backup(copy,ignore=>{},token,out path,update=>transferProgress=update,copy.Scheme??new BackupPolicy{Hours=copy.IntervalHours});
            }catch(NoScheduledChanges){noChanges=true;}catch(NoFilesCopied e){empty=e.Result;error=e.Message;}catch(DeferredException e){error=e.Message;deferred=true;}catch(OperationCanceledException){error="Операция отменена.";}catch(Exception e){error=e.Message;Log(e.ToString());}
            if(!deferred&&!noChanges){
                try{BackupRun.Save(m??empty,m==null?null:path,error);}
                catch(Exception e){journalError="Не удалось записать журнал: "+e.Message;Log(journalError);}
            }
            Ui(()=>{
                backupClock.Stop();transferProgress=null;SetBusy(false);cancellation.Dispose();cancellation=null;consecutiveErrors=(m!=null || deferred||noChanges)?0:Math.Min(6,consecutiveErrors+1);
                int retrySeconds=Math.Min(300,15*(1<<Math.Max(0,consecutiveErrors-1)));
                retryPending=deferred;if(!deferred)scheduledWait=null;
                nextTry=DateTime.UtcNow.AddSeconds(retrySeconds);
                if(noChanges){
                    settings.Calendar.LastSlot=slot;currentState="Изменений нет";lastError="";
                    try{settings.Save();Log("По расписанию: изменений нет.");}
                    catch(Exception e){lastError=e.Message;currentState=CopyFailed;Log(lastError);}
                }else if(m!=null){
                    var issues=new List<string>();
                    if(m.Skipped!=null&&m.Skipped.Count>0)issues.Add("Есть пропуски. Подробности — в журнале копирования.");
                    if(m.CleanupWarning!=null)issues.Add(m.CleanupWarning);
                    if(journalError!=null)issues.Add(journalError);
                    if(m.ScheduledVersions==null&&copy.IncludeCodex&&!m.Sources.Any(source=>source.Label=="codex"))
                        issues.Add("Выбранная папка профиля Codex недоступна.");
                    if(m.ScheduledVersions==null&&copy.IncludeExports&&!m.Sources.Any(source=>source.Label=="chatgpt_exports"))
                        issues.Add("Выбранная папка экспортов ChatGPT недоступна.");
                    settings.LastSuccessUtc=DateTime.UtcNow;
                    if(slot!=null)settings.Calendar.LastSlot=slot;
                    try{settings.Save();}catch(Exception e){issues.Add("Не удалось сохранить настройки: "+e.Message);}
                    lastError=String.Join(Environment.NewLine,issues);
                    currentState=issues.Count==0?CopySucceeded:CopyPartial;
                    Log(currentState+": "+path+(issues.Count==0?"":Environment.NewLine+lastError));
                }
                else{
                    currentState=deferred?error:CopyFailed;lastError=error+(journalError==null?"":Environment.NewLine+journalError);Log(error);
                    if(empty!=null&&slot!=null){settings.Calendar.LastSlot=slot;try{settings.Save();}catch(Exception e){lastError+=Environment.NewLine+e.Message;}}
                }
                ((ActionTile)backup).Message="";
                UpdateDetail();
            });
        });
    }
    const string StartupKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    static string StartupCommand { get { return "\""+Application.ExecutablePath+"\" --tray"; } }
    public static void SetAutoStart(bool enabled){
        using(var key=Registry.CurrentUser.CreateSubKey(StartupKey)){
            if(enabled)key.SetValue("AIBackup",StartupCommand);else key.DeleteValue("AIBackup",false);
        }
    }
    internal static void FollowStartupPath(){
        // On a manual launch from a new location, follow the executable only
        // when a startup entry already belongs to this client.
        using(var key=Registry.CurrentUser.OpenSubKey(StartupKey)){
            string previous=key==null?null:key.GetValue("AIBackup") as string;
            if(previous==null||String.Equals(previous,StartupCommand,StringComparison.OrdinalIgnoreCase))return;
            if(!previous.EndsWith(Program.DisplayName+".exe\" --tray",StringComparison.OrdinalIgnoreCase)&&
               !previous.EndsWith("AIBackup.Client.exe\" --tray",StringComparison.OrdinalIgnoreCase)&&
               !previous.EndsWith("AIBackup.exe\" --tray",StringComparison.OrdinalIgnoreCase))return;
        }
        SetAutoStart(true);
    }
    internal void Preview(string path){
        timer.Stop();Opacity=0;ShowInTaskbar=false;Show();UpdateDetail();PerformLayout();Application.DoEvents();
        using(var bitmap=new Bitmap(Width,Height)){
            DrawToBitmap(bitmap,new Rectangle(0,0,Width,Height));bitmap.Save(path,System.Drawing.Imaging.ImageFormat.Png);
        }
        Hide();tray.Dispose();
    }
}
public static class Program {
    public const string DisplayName="Ai BackUp";
    [STAThread] public static int Main(string[] args) {
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
        AppContext.SetSwitch("Switch.System.Net.DontEnableSchUseStrongCrypto",false);
        AppContext.SetSwitch("Switch.System.Net.DontEnableSystemDefaultTlsVersions",false);
        if(args.Length>0&&args[0]=="--apply-update")return ClientUpdate.Apply(args);
        // Older login scripts may still invoke the retired inventory command.
        if(args.Contains("--inventory"))return 0;
        if(args.Length>=2&&args[0]=="--self-test"){try{Tests.Run(Path.GetFullPath(args[1]));return 0;}catch(Exception e){Directory.CreateDirectory(WindowsPath.Io(args[1]));File.WriteAllText(WindowsPath.Io(Path.Combine(args[1],"self-test-result.txt")),e.ToString());return 1;}}
        if(args.Length>=3&&args[0]=="--network-test"){try{Tests.Network(Path.GetFullPath(args[1]),args[2]);return 0;}catch(Exception e){Directory.CreateDirectory(WindowsPath.Io(args[1]));File.WriteAllText(WindowsPath.Io(Path.Combine(args[1],"network-test-result.txt")),e.ToString());return 1;}}
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        if(args.Length>=2&&args[0]=="--preview"){using(var form=new MainForm(Settings.Load(),false,true)){form.Preview(Path.GetFullPath(args[1]));}return 0;}

        bool first;using(var mutex=new Mutex(true,@"Local\AIBackup_"+Environment.UserName,out first)){
            if(!first){MessageBox.Show("Клиент уже работает. Откройте его через трей.");return 0;}
            try{
                Settings s=Settings.Load();
                if(args.Contains("--install")||!s.Configured){
                    Directory.CreateDirectory(WindowsPath.Io(s.ExportFolder));
                    MainForm.SetAutoStart(s.AutoStart);
                    s.Configured=true;s.Save();
                }else if(s.AutoStart&&!args.Contains("--tray")){
                    try{MainForm.FollowStartupPath();}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
                }
                var main=new MainForm(s,args.Contains("--tray"));
                if(args.Length>=2&&args[0]=="--after-update")main.Shown+=(sender,ev)=>main.ConfirmUpdateStart(args[1]);
                Application.Run(main);return 0;
            }
            catch(Exception e){MessageBox.Show(e.ToString(),DisplayName+" — ошибка запуска");return 1;}
        }
    }
}
public static class Tests {
    public static void Network(string root,string network) {
        Directory.CreateDirectory(root);string source=Path.Combine(root,"synthetic-source");Directory.CreateDirectory(source);
        File.WriteAllText(Path.Combine(source,"synthetic-test.txt"),"AI Backup network test — synthetic data only",Encoding.UTF8);
        string share=Path.Combine(Engine.ComputerFolder(StorageLocation.Normalize(network)),"_diagnostics","AIBackup_"+Guid.NewGuid().ToString("N"));
        while(share.Length<320)share=Path.Combine(share,"тест-длинного-сетевого-пути");
        Directory.CreateDirectory(WindowsPath.Io(share));
        Settings s=new Settings {Share=share,CodexHome=source,WorkFolders=new List<string>(),ExportFolder=Path.Combine(root,"no-exports"),WaitForCodex=false,ClientId="TEST_"+Environment.MachineName};
        string snapshot;DirectStore.Probe(s);
        var m=DirectStore.Backup(s,x=>{},CancellationToken.None,out snapshot,null,new BackupPolicy());
        var point=DirectStore.OwnPoints(s).Single();
        string target=Path.Combine(root,"network-restored");
        while(target.Length<320)target=Path.Combine(target,"глубокая-папка-восстановления");
        DirectStore.Recover(s,point,target,x=>{},CancellationToken.None);
        string restored=Path.Combine(target,"codex","synthetic-test.txt");
        if(m.Files.Count!=1 || Engine.Hash(restored)!=Engine.Hash(Path.Combine(source,"synthetic-test.txt")))
            throw new InvalidDataException("SMB restore content mismatch");
        File.WriteAllText(Path.Combine(root,"network-test-result.txt"),"PASS: SMB copy; SHA-256 verify; manifest completion; restore from SMB. Synthetic data only.\r\nSnapshot: "+snapshot,Encoding.UTF8);
    }
    static string TestDeepPaths(string root){
        string deep=Path.Combine(root,"длинные-пути");
        while(deep.Length<360)deep=Path.Combine(deep,"уровень-вложенности-0123456789");
        string project=Path.Combine(deep,"проект"),source=Path.Combine(deep,"профиль"),exports=Path.Combine(deep,"экспорты");
        var s=new Settings{Share=Path.Combine(deep,"хранилище"),CodexHome=source,ExportFolder=exports,WaitForCodex=false,WorkFolders=new List<string>{project}};
        string rel=Path.Combine("исходники","модуль","рабочий файл.txt");
        foreach(string dir in new[]{source,exports,Path.GetDirectoryName(Path.Combine(project,rel)),s.Share})
            Directory.CreateDirectory(WindowsPath.Io(dir));
        File.WriteAllText(WindowsPath.Io(Path.Combine(project,rel)),"Глубокий путь — проверка");
        string zip=Path.Combine(exports,"экспорт.zip");
        File.WriteAllBytes(WindowsPath.Io(zip),new byte[]{80,75,5,6,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0,0});
        string dbPath=Path.Combine(source,"state.sqlite");
        IntPtr db=Sqlite.Open(dbPath,6);
        try{Sqlite.Exec(db,"PRAGMA journal_mode=WAL; CREATE TABLE deep(v); INSERT INTO deep VALUES(2026);");
            DirectStore.Probe(s);
            DirectStore.Probe(s);
            double[] speeds=DirectStore.TestSpeed(s.Share);
            if(speeds.Length!=2||speeds.Any(rate=>!(rate>0))||DirectStore.OwnPoints(s).Length!=0||
               Directory.EnumerateFileSystemEntries(WindowsPath.Io(s.Share)).Any())
                throw new Exception("Проверка хранилища, скорости или поиск копий изменили пустую папку.");
            string pcFolder=Engine.ComputerFolder(s.Share);
            string cancelledPath;
            try{DirectStore.Backup(s,ignore=>{},new CancellationToken(true),out cancelledPath,null,new BackupPolicy());}
            catch(OperationCanceledException){}
            if(Directory.Exists(WindowsPath.Io(pcFolder)))throw new Exception("Отменённая до запуска копия создала папку ПК.");
            string final;var manifest=DirectStore.Backup(s,ignore=>{},CancellationToken.None,out final,null,new BackupPolicy());
            using(var identity=System.Security.Principal.WindowsIdentity.GetCurrent()){
                string expectedFolder=Path.Combine(pcFolder,"users",identity.User.Value);
                if(!String.Equals(Path.GetDirectoryName(final),expectedFolder,StringComparison.OrdinalIgnoreCase))
                    throw new Exception("Копия сохранена вне папки этого компьютера и пользователя.");
            }
            DirectStore.Probe(s);
            var points=DirectStore.OwnPoints(s);
            if(points.Length!=1||manifest.Files.Count!=3)throw new Exception("Неверный состав глубокой копии");
            string restored=Path.Combine(deep,"восстановлено");
            DirectStore.Recover(s,points[0],restored,ignore=>{},CancellationToken.None);
            foreach(var entry in manifest.Files){
                string file=Path.Combine(restored,entry.Path);
                if(file.Length<=260||Engine.Hash(file)!=entry.Sha256)throw new Exception("Ошибка проверки глубокого пути: "+entry.Path);
            }
            if(Engine.Hash(Path.Combine(project,rel))!=Engine.Hash(Path.Combine(restored,"work_01",rel))||
                Engine.Hash(zip)!=Engine.Hash(Path.Combine(restored,"chatgpt_exports","экспорт.zip")))throw new Exception("Содержимое отличается");
            IntPtr restoredDb=Sqlite.Open(Path.Combine(restored,"codex","state.sqlite"),1);
            try{if(Sqlite.Scalar(restoredDb,"SELECT v FROM deep")!="2026")throw new Exception("Потеряна запись SQLite WAL");}
            finally{Sqlite.Close(restoredDb);}
            string expected=@"\\?\UNC\server\share\папка";
            if(WindowsPath.Io(@"\\server\share\папка")!=expected||WindowsPath.Display(expected)!=@"\\server\share\папка")throw new Exception("Формат UNC");
            return String.Format("Empty storage preserved by availability checks, speed test, restore search and pre-start cancellation; PC folder created by backup.\r\nDeep paths: source {0}, snapshot file {1}, restored file {2} characters; SHA-256 and WAL row verified.",
                Path.Combine(project,rel).Length,Path.Combine(final,"work_01",rel).Length,Path.Combine(restored,"work_01",rel).Length);
        }finally{Sqlite.Close(db);}
    }
    public static void Run(string root){
        Directory.CreateDirectory(root);
        string runtimeHome=Settings.Home;
        try{
            Settings.Home=Path.Combine(root,"client-settings");
            var stored=new Settings{Share=StorageLocation.Normalize(@"\\nas-test\backups\team\")};
            stored.Save();
            var reopened=Settings.Load();
            var worker=Json.Serializer().Deserialize<Settings>(Json.Serializer().Serialize(reopened));
            if(worker.Share!=@"\\nas-test\backups\team" || StorageLocation.Server(worker.Share)!="nas-test")
                throw new Exception("Selected storage was lost on restart or when starting a backup");
            string settingsFile=Path.Combine(Settings.Home,"settings.json");
            const string dateText="/Date(1796107388797)/";
            stored.Calendar.ChangedUtc=DateTimeOffset.FromUnixTimeMilliseconds(1796107388797).UtcDateTime;
            stored.BackupSelectionTitle=dateText;
            stored.Save();
            File.WriteAllText(settingsFile,File.ReadAllText(settingsFile).Replace(@"\/", "/"));
            var edited=Settings.Load();
            if(edited.Calendar.ChangedUtc!=stored.Calendar.ChangedUtc||edited.Calendar.ChangedUtc.Kind!=DateTimeKind.Utc||
               edited.LastSuccessUtc!=DateTime.MinValue||edited.Share!=stored.Share||edited.BackupSelectionTitle!=dateText)
                throw new Exception("Settings date compatibility failed");
            File.WriteAllText(Path.Combine(Settings.Home,"settings.json"),"{\"ClientId\":\"legacy\"}");
            var legacy=Settings.Load();
            if(legacy.Share!="" || legacy.ClientId!="legacy")throw new Exception("Storage settings migration failed");
            foreach(string invalid in new[]{@"\\nas-test", @"\\.\device", @"\\?\UNC\nas-test\share", @"\\nas-test\share\..\other", "relative"}){
                try{StorageLocation.Normalize(invalid);}catch(ArgumentException){continue;}
                throw new Exception("Invalid storage setting accepted: "+invalid);
            }
        }finally{Settings.Home=runtimeHome;}
        Sqlite.StagingRoot=Path.Combine(root,"staging");
        string source=Path.Combine(root,"source"),snap=Path.Combine(root,"snapshot"),restored=Path.Combine(root,"restored");Directory.CreateDirectory(source);Directory.CreateDirectory(snap);
        File.WriteAllText(Path.Combine(source,"тест.txt"),"Данные для проверки",Encoding.UTF8);File.Copy(Path.Combine(source,"тест.txt"),Path.Combine(snap,"тест.txt"));
        IntPtr db=Sqlite.Open(Path.Combine(source,"state.sqlite"),2|4);
        try{Sqlite.Exec(db,"PRAGMA journal_mode=WAL; CREATE TABLE test (value TEXT); INSERT INTO test VALUES ('committed-wal-data');");Sqlite.Snapshot(Path.Combine(source,"state.sqlite"),Path.Combine(snap,"state.sqlite"),CancellationToken.None);}finally{Sqlite.Close(db);}
        // Query a restored live-WAL snapshot through a callback to assert committed rows survived.
        IntPtr check=Sqlite.Open(Path.Combine(snap,"state.sqlite"),1);try{if(Sqlite.Scalar(check,"SELECT value FROM test;")!="committed-wal-data")throw new Exception("WAL row lost");}finally{Sqlite.Close(check);}
        Manifest m=new Manifest {ClientId="test"};foreach(string f in Directory.GetFiles(snap))m.Files.Add(new Entry {Path=Path.GetFileName(f),Bytes=new FileInfo(f).Length,Sha256=Engine.Hash(f)});
        Json.Write(Path.Combine(snap,"manifest.json"),m);Json.Write(Path.Combine(snap,"complete.json"),new {ManifestSha256=Engine.Hash(Path.Combine(snap,"manifest.json"))});
        Engine.Restore(snap,restored,x=>{},CancellationToken.None);
        if(Engine.Hash(Path.Combine(restored,"тест.txt"))!=Engine.Hash(Path.Combine(source,"тест.txt")))throw new Exception("Restore mismatch");
        bool blocked=false;try{Engine.SafeChild(root,@"..\escape");}catch(InvalidDataException){blocked=true;}if(!blocked)throw new Exception("Traversal not blocked");
        blocked=false;try{Engine.Restore(snap,restored,x=>{},CancellationToken.None);}catch(IOException){blocked=true;}if(!blocked)throw new Exception("Overwrite not blocked");
        File.AppendAllText(Path.Combine(snap,"тест.txt"),"corruption");blocked=false;try{Engine.Verify(snap,m,CancellationToken.None);}catch(InvalidDataException){blocked=true;}if(!blocked)throw new Exception("Corruption not detected");
        string share=Path.Combine(root,"share"),work=Path.Combine(root,"work"),exp=Path.Combine(root,"exports");Directory.CreateDirectory(share);Directory.CreateDirectory(work);Directory.CreateDirectory(exp);Directory.CreateDirectory(Path.Combine(work,"empty"));
        File.WriteAllText(Path.Combine(work,"рабочий файл.txt"),"work-data");File.WriteAllText(Path.Combine(exp,"chatgpt-export.zip"),"test-export-bytes");
        Settings s=new Settings {Share=share,CodexHome=source,ExportFolder=exp,WorkFolders=new List<string>{work},WaitForCodex=false,ClientId="integration-test"};
        const string guardName = ".codex-provisioning-f5485a200e14e960.guard";
        File.WriteAllText(Path.Combine(work,guardName),"working file");
        string final; Manifest full;
        var samples=new List<CopyProgress>();
        File.WriteAllBytes(Path.Combine(work,"large.bin"),new byte[3*1024*1024+1]);
        using (File.Open(Path.Combine(source,guardName),FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
            full=Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true,samples.Add);
        }
        CopyProgress finished=samples.Last(sample=>sample.VerifyingFiles);
        if(samples.First(sample=>sample.VerifyingFiles).WrittenBytes!=0 || samples.Last().Phase!="Завершаем резервную копию")
            throw new Exception("Verification must report its own progress before commit");
        if(full.Format!=2 || full.ArchiveBytes<=0 || full.ArchiveBytes>=full.Bytes ||
            !Directory.Exists(Path.Combine(final,"archives")) ||
            full.Sources.Any(src=>Directory.Exists(Path.Combine(final,src.Label))))
            throw new Exception("Backup must store only compressed payloads");
        if(!samples.Any(sample=>sample.Phase=="Проверка SHA-256") ||
            finished.Phase!="Архивация и проверка SHA-256" || finished.WrittenBytes!=full.Bytes ||
            finished.TotalBytes!=full.Bytes || finished.WrittenFiles!=full.Files.Count ||
            finished.TotalFiles!=full.Files.Count) throw new Exception("Incorrect final transfer counters");
        var middle=samples.First(sample=>sample.WrittenBytes>=1048576 && sample.TotalBytes-sample.WrittenBytes>=1048576);
        if(middle.Phase!="Копирование" || middle.WrittenBytes<=0 || middle.WrittenBytes>=middle.TotalBytes)
            throw new Exception("Missing in-file client progress");
        if(Path.GetDirectoryName(final)!=Engine.ComputerFolder(share))
            throw new Exception("Backup missing from computer folder");
        if(full.Files.Count!=6 || !full.Files.Any(f=>f.Path==Path.Combine("work_01",guardName)) ||
            !full.Notes.Any(note=>note.Contains(guardName))) throw new Exception("Provisioning guard scope failed");
        if(!File.Exists(Path.Combine(final,"complete.json")))throw new Exception("Completion missing");
        string fullRestore=Path.Combine(root,"full-restore");Engine.Restore(final,fullRestore,x=>{},CancellationToken.None);
        if(!Directory.Exists(Path.Combine(fullRestore,"work_01","empty")))throw new Exception("Empty directory lost");
        if(File.ReadAllText(Path.Combine(fullRestore,"work_01","рабочий файл.txt"))!="work-data")throw new Exception("Working file lost");
        string linked=Path.Combine(work,"linked-project"), skipped=Path.Combine(source,"optional");
        Directory.CreateDirectory(linked);Directory.CreateDirectory(skipped);
        File.WriteAllText(Path.Combine(linked,"project.txt"),"selected project");
        File.WriteAllText(Path.Combine(skipped,"omit.txt"),"omitted data");
        Json.Write(Path.Combine(source,".codex-global-state.json"),new Dictionary<string,object>{{"electron-saved-workspace-roots",new[]{linked}}});
        int searchErrors;
        if(!ProjectSearch.Find(s,out searchErrors).Contains(linked))throw new Exception("Linked project not discovered");
        s.ExcludedFolders.Add(skipped);s.ExcludedFolders.Add(linked);s.IncludeExports=false;
        var selection=Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true);
        if(selection.Files.Any(f=>f.Path.Contains("omit.txt")||f.Path.Contains("project.txt")||f.Path.StartsWith("chatgpt_exports")))throw new Exception("Folder exclusion ignored");
        s.IncludeCodex=false;s.WorkFolders=new List<string>{linked};s.ExcludedFolders.Clear();
        selection=Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true);
        if(selection.Files.Count!=1||selection.Files[0].Path!=Path.Combine("work_01","project.txt"))throw new Exception("Project-only selection ignored");
        string singleFile=Path.Combine(linked,"project.txt");
        s.WorkFolders=new List<string>{singleFile};
        selection=Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true);
        string fileRestore=Path.Combine(root,"file-resource-restore");
        Engine.Restore(final,fileRestore,x=>{},CancellationToken.None);
        if(selection.Files.Count!=1 || Engine.Hash(Path.Combine(fileRestore,"work_01","project.txt"))!=Engine.Hash(singleFile))
            throw new Exception("Individual linked resource failed restore");
        s.WorkFolders=new List<string>{linked,singleFile};
        selection=Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true);
        if(selection.Files.Count!=1)throw new Exception("Nested resource copied twice");
        s.WorkFolders=new List<string>{linked};
        s.ExcludedFolders.Add(singleFile);
        selection=Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true);
        if(selection.Files.Count!=0)throw new Exception("Deselected file was copied");
        bool cancelled=false;var cancel=new CancellationTokenSource();cancel.Cancel();try{Engine.BackupCore(s,x=>{},cancel.Token,out final,true);}catch(OperationCanceledException){cancelled=true;}if(!cancelled)throw new Exception("Cancellation not honored");
        string previousShare=s.Share;s.Share=Path.Combine(root,"missing-share");blocked=false;try{Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true);}catch(IOException){blocked=true;}if(!blocked)throw new Exception("Unavailable storage not rejected");s.Share=previousShare;
        s.WorkFolders.Add(share);blocked=false;try{Engine.BackupCore(s,x=>{},CancellationToken.None,out final,true);}catch(Exception){blocked=true;}if(!blocked)throw new Exception("Backup recursion not rejected");
        File.WriteAllText(Path.Combine(root,"self-test-result.txt"),"PASS: live SQLite WAL committed row; SQLite quick_check; full backup/restore of Codex + work + exports; empty directory; SHA-256; corruption detection; traversal guard; overwrite guard; cancellation; unavailable storage; recursion guard.\r\n"+TestDeepPaths(root)+"\r\nTest artifacts: "+root,Encoding.UTF8);
    }
}
}
