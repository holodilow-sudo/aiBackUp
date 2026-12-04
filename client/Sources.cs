using System;
using System.Collections;
using System.Collections.Generic;
using System.Threading;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace AIBackup {
internal static class ProjectSearch {
    internal sealed class Candidate {
        public string Path {get;set;} public string Role {get;set;} public string[] Evidence {get;set;}
    }
    internal sealed class Report {
        public int CatalogIssues {get;set;}
        public Candidate[] Rows {get;set;} public int Issues {get;set;} public int UnavailableChats {get;set;}
        public Chat[] Chats {get;set;} public Project[] Projects {get;set;}
        public Edge[] Edges {get;set;} public string[] Databases {get;set;}
    }
    internal sealed class Edge { public string From,To; }
    internal sealed class Space {
        public string Id {get;set;} public string Name {get;set;}
        public string LocalSectionId {get;set;}
    }
    internal sealed class Chat {
        public string Id {get;set;} public string Title {get;set;} public string Project {get;set;} public string SectionName {get;set;}
        public string SectionId {get;set;} public Space[] Spaces {get;set;}
        public string[] Paths {get;set;} public string[] Files {get;set;} public string[] Children {get;set;}
        public string[] EmbeddedPaths {get;set;}
        public string CurrentCwd {get;set;} public string[] HistoricalCwds {get;set;}
        public string[] ContainerHints {get;set;}
        public string MissingRollout {get;set;} public string[] Attachments {get;set;}
        public string[] History {get;set;}
        public string[] Parents {get;set;}
        public string[] Metadata {get;set;} public bool MetadataOnly {get;set;} public bool Guardian {get;set;}
        public bool Pinned {get;set;} public bool Archived {get;set;}
    }
    internal sealed class Project {
        public string Id {get;set;} public string Name {get;set;} public string[] Roots {get;set;}
        public string AliasOf {get;set;} public Space[] Spaces {get;set;}
    }
    internal sealed class Workspace {
        public string Id {get;set;}
        public string Title {get;set;}
        public string[] Owned {get;set;}
        public string[] Inputs {get;set;}
        public string Current {get;set;}
        public string[] Previous {get;set;}
        public Dictionary<string,string> Attachments {get;set;}
    }
    internal static Workspace[] CurrentWorkspaces(Settings s,CancellationToken token){
        if(!s.IncludeCodex||!Directory.Exists(WindowsPath.Io(s.CodexHome)))return new Workspace[0];
        var dbFolders=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(string path in s.WorkFolders??new List<string>()){
            if(String.IsNullOrEmpty(path)||StoreInstallation(path))continue;
            if(Path.GetFileName(path).StartsWith("state_",StringComparison.OrdinalIgnoreCase)&&String.Equals(Path.GetExtension(path),".sqlite",StringComparison.OrdinalIgnoreCase))
                dbFolders.Add(Path.GetDirectoryName(path));
            else if(Directory.Exists(WindowsPath.Io(path))&&ProjectSearch.Allowed(path))
                dbFolders.Add(path);
        }
        if(s.ChatSelection!=null&&s.ChatSelection.Databases!=null)
            foreach(string path in s.ChatSelection.Databases.Keys)dbFolders.Add(Path.GetDirectoryName(path));
        return Engine.ModuleCall<Workspace[]>("chat_catalog.py",new {Home=s.CodexHome,DatabaseFolders=dbFolders,Ids=s.ChatSelection==null?null:s.ChatSelection.Ids,
            Files=s.ChatSelection==null?null:s.ChatSelection.Files},
            "Проверка рабочих папок чатов",token);
    }
    internal static bool StoreInstallation(string path){
        if(String.IsNullOrWhiteSpace(path))return false;
        try{
            string full=Path.GetFullPath(WindowsPath.Display(path));
            string root=Path.GetPathRoot(full);
            if(root.Length!=3||root[1]!=':')return false;
            string tail=full.Substring(root.Length).TrimEnd('\\')+"\\";
            return tail.StartsWith(@"WindowsApps\",StringComparison.OrdinalIgnoreCase)||
                tail.StartsWith(@"Program Files\WindowsApps\",StringComparison.OrdinalIgnoreCase)||
                tail.StartsWith(@"Program Files (x86)\WindowsApps\",StringComparison.OrdinalIgnoreCase);
        }catch(ArgumentException){return false;}catch(NotSupportedException){return false;}catch(IOException){return false;}
    }
    internal static bool Allowed(string path){
        if(StoreInstallation(path))return false;
        string full=Path.GetFullPath(WindowsPath.Display(path)).TrimEnd('\\');
        var user=Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if(full.Length<3||Engine.Inside(user,full)||Engine.Inside(full,Environment.GetFolderPath(Environment.SpecialFolder.Windows)))return false;
        return !new[]{Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.CommonApplicationData}
            .Any(id=>String.Equals(full,Environment.GetFolderPath(id),StringComparison.OrdinalIgnoreCase));
    }
    internal static Report Scan(Settings s,CancellationToken token,IProgress<int> progress=null){
        token.ThrowIfCancellationRequested();
        return DiscoveryRuntime.Run("search.py \""+Path.GetFullPath(s.CodexHome).TrimEnd('\\')+"\"",process=>{
            using(token.Register(()=>{try{if(!process.HasExited)process.Kill();}catch(InvalidOperationException){}})){
                var errors=new System.Text.StringBuilder();
                process.ErrorDataReceived+=(sender,e)=>{
                    if(e.Data==null)return;int n;
                    if(e.Data.StartsWith("P ")&&int.TryParse(e.Data.Substring(2),out n)){if(progress!=null)progress.Report(n);}
                    else errors.AppendLine(e.Data);
                };
                process.BeginErrorReadLine();
                string output=process.StandardOutput.ReadToEnd();process.WaitForExit();token.ThrowIfCancellationRequested();
                if(process.ExitCode!=0)throw new IOException("Модуль поиска не завершился. "+errors.ToString());
                return Json.Serializer().Deserialize<Report>(output);
            }
        });
    }
    static void Paths(object node,ISet<string> result){
        var path=node as string;
        if(path!=null){
            if(path.StartsWith(@"\\?\",StringComparison.Ordinal))path=path.Substring(4);
            if(Regex.IsMatch(path,@"^[A-Za-z]:[\\/]")){
                try{result.Add(Path.GetFullPath(path).TrimEnd('\\'));}catch(ArgumentException){}catch(NotSupportedException){}catch(PathTooLongException){}
            }
            return;
        }
        var map=node as IDictionary;
        if(map!=null){foreach(object value in map.Values)Paths(value,result);return;}
        var array=node as IEnumerable;
        if(array!=null)foreach(object value in array)Paths(value,result);
    }
    static void Read(Action action,Action failed){
        try{action();}catch(IOException){failed();}catch(UnauthorizedAccessException){failed();}
        catch(ArgumentException){failed();}catch(InvalidOperationException){failed();}
    }
    public static HashSet<string> Find(Settings s,out int failures,CancellationToken token=default(CancellationToken)){
        var paths=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        int errors=0;Action failed=()=>errors++;
        string state=Path.Combine(s.CodexHome,".codex-global-state.json");
        if(File.Exists(WindowsPath.Io(state)))Read(()=>{
            var map=Json.Read<Dictionary<string,object>>(state);
            foreach(var pair in map)
                if(pair.Key.Contains("workspace-root")||pair.Key.Contains("writable-roots"))
                    Paths(pair.Value,paths);
        },failed);
        string config=Path.Combine(s.CodexHome,"config.toml");
        if(File.Exists(WindowsPath.Io(config)))Read(()=>{
            foreach(string line in File.ReadLines(WindowsPath.Io(config))){
                var match=Regex.Match(line.Trim(),@"^\[projects\.(?:""(?<q>(?:\\.|[^""\\])*)""|'(?<l>[^']*)')\]");
                if(match.Success)Paths(match.Groups["l"].Success?match.Groups["l"].Value:
                    Json.Serializer().Deserialize<string>("\""+match.Groups["q"].Value+"\""),paths);
            }
        },failed);
        foreach(string section in new[]{"sessions","archived_sessions"}){
            var stack=new Stack<string>();string root=Path.Combine(s.CodexHome,section);
            if(Directory.Exists(WindowsPath.Io(root)))stack.Push(root);
            while(stack.Count>0){
                token.ThrowIfCancellationRequested();string dir=stack.Pop();
                Read(()=>{
                    if((File.GetAttributes(WindowsPath.Io(dir))&FileAttributes.ReparsePoint)!=0)return;
                    foreach(string sub in WindowsPath.Directories(dir))stack.Push(sub);
                    foreach(string file in WindowsPath.Files(dir,"*.jsonl"))Read(()=>{
                        token.ThrowIfCancellationRequested();
                        using(var stream=new FileStream(WindowsPath.Io(file),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
                        using(var reader=new StreamReader(stream)){
                            var map=Json.Serializer().Deserialize<Dictionary<string,object>>(reader.ReadLine()??"{}");
                            object payload,cwd;
                            if(map!=null && map.TryGetValue("payload",out payload) && payload is IDictionary<string,object> &&
                                ((IDictionary<string,object>)payload).TryGetValue("cwd",out cwd))Paths(cwd,paths);
                        }
                    },failed);
                },failed);
            }
        }
        paths.RemoveWhere(p=>p.Length<=3||!Directory.Exists(WindowsPath.Io(p))||Engine.Inside(p,s.CodexHome)||Engine.Inside(p,s.ExportFolder));
        failures=errors;return paths;
    }
}
}
