using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIBackup {
internal sealed class ChatSelection {
    internal sealed class Item {
        internal string Name,Hint;
        internal List<Item> Children;
        internal string[] Paths=new string[0];
        internal ProjectSearch.Chat Chat;
        internal bool Selected;
        internal Item(string name){Name=name;}
        internal bool Group {get{return Children!=null;}}
    }
    internal sealed class Plan {
        internal bool Profile,Exports;
        internal List<string> Work;
        internal List<RestoreDependency> Dependencies;
        internal ChatSubset Subset;
        internal int ChatCount,MetadataCount,EmbeddedCount;
        internal ProjectSearch.Chat SingleChat;
        internal readonly Dictionary<Item,SelectionIssue> Issues=new Dictionary<Item,SelectionIssue>();
        internal SelectionIssue FirstIssue;
        internal string Missing {get{return FirstIssue==null?null:FirstIssue.Description;}}
        internal void ReportIssue(Item source,string reason,string path){
            SelectionIssue issue;
            if(!Issues.TryGetValue(source,out issue)){
                issue=new SelectionIssue{Source=source,Reason=reason};
                Issues.Add(source,issue);
                if(FirstIssue==null)FirstIssue=issue;
            }
            if(issue.Paths.Add(path))issue.Details.Add(issue.Details.Count==0?path:reason+": "+path);
        }
        internal List<string> PreferredIds;
        internal string Title;
        internal HashSet<Item> Required=new HashSet<Item>();
    }
    internal sealed class SelectionIssue {
        internal Item Source;
        internal string Reason;
        internal readonly HashSet<string> Paths=new HashSet<string>(PathsEqual);
        internal readonly List<string> Details=new List<string>();
        internal string Description {get{return Reason+" — «"+Source.Name+"»."+Environment.NewLine+String.Join(Environment.NewLine,Details);}}
    }
    static readonly StringComparer PathsEqual=StringComparer.OrdinalIgnoreCase;
    readonly Settings settings;
    readonly Dictionary<string,Item> chats=new Dictionary<string,Item>(PathsEqual);
    readonly Dictionary<string,Item> projectFiles=new Dictionary<string,Item>(PathsEqual);
    readonly Dictionary<string,string[]> projectRoots=new Dictionary<string,string[]>(PathsEqual);
    readonly ProjectSearch.Project[] projectRecords;
    readonly Dictionary<string,Item> folders=new Dictionary<string,Item>(PathsEqual);
    readonly HashSet<string> shared=new HashSet<string>(PathsEqual);
    readonly Dictionary<string,string> checkedPaths=new Dictionary<string,string>(PathsEqual);
    readonly HashSet<string> directories=new HashSet<string>(PathsEqual);
    readonly List<ProjectSearch.Edge> edges=new List<ProjectSearch.Edge>();
    readonly Dictionary<string,HashSet<string>> dependenciesByRoot=new Dictionary<string,HashSet<string>>(PathsEqual);
    internal List<RestoreDependency> RestoreEdges(){return edges.Select(e=>new RestoreDependency{From=e.From,To=e.To}).ToList();}
    readonly string[] databases;
    internal readonly List<Item> Groups=new List<Item>();
    internal readonly List<Item> UserChats=new List<Item>();
    internal readonly List<Item> Projects,Spaces=new List<Item>();
    internal readonly Item Profile,Exports;
    readonly Item other,data;
    internal void IncludeExports(){if(!data.Children.Contains(Exports))data.Children.Add(Exports);Exports.Selected=true;}
    internal int Issues;
    static Item Group(string name){return new Item(name){Children=new List<Item>()};}
    internal IEnumerable<Item> Leaves(Item item){
        if(!item.Group){yield return item;yield break;}
        foreach(var child in item.Children)foreach(var leaf in Leaves(child))yield return leaf;
    }
    internal IEnumerable<Item> All {get{return Groups.SelectMany(Leaves).Distinct();}}
    string Available(string path){
        if(String.IsNullOrWhiteSpace(path)||!Path.IsPathRooted(path)||ProjectSearch.StoreInstallation(path))return null;
        string result;
        if(checkedPaths.TryGetValue(path,out result))return result;
        try{
            string p=Path.GetFullPath(WindowsPath.Display(path));
            if(ProjectSearch.Allowed(p)&&!Engine.Inside(Settings.Home,p)&&!Engine.Inside(p,Settings.Home)&&
               (String.IsNullOrEmpty(settings.Share)||(!Engine.Inside(p,settings.Share)&&!Engine.Inside(Engine.ComputerFolder(settings.Share),p)))){
                if(Directory.Exists(WindowsPath.Io(p))){directories.Add(p);result=p;}
                else if(File.Exists(WindowsPath.Io(p)))result=p;
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(ArgumentException){}catch(NotSupportedException){}
        if(result==null)Issues++;
        checkedPaths[path]=result;return result;
    }
    string[] Paths(IEnumerable<string> paths){return paths.Select(Available).Where(p=>p!=null).Distinct(PathsEqual).ToArray();}
    Item PathItem(string name,string[] paths){
        return new Item(name){Hint=String.Join(Environment.NewLine,paths),Paths=paths,Selected=true};
    }
    internal Item AddFolder(string path){
        path=Available(path);if(path==null)return null;
        Item item;
        if(!folders.TryGetValue(path,out item)){
            item=PathItem(Path.GetFileName(path),new[]{path});other.Children.Add(item);folders[path]=item;
        }
        item.Selected=true;return item;
    }
    internal ChatSelection(Settings s,ProjectSearch.Report report){
        settings=s;Issues=report.Issues;databases=report.Databases;projectRecords=report.Projects;
        var pins=Group("Закреплённые");var projects=Group("Проекты");var recent=Group("Недавние");var archive=Group("Архив");
        other=Group("Другие папки и файлы");data=Group("Данные приложений");
        var reviews=Group("Служебные проверки Codex");var metadata=Group("Чаты без локальной истории");
        Groups.AddRange(new[]{pins,projects,recent,archive,reviews,metadata,data,other});
        Profile=new Item("Общие данные Codex"){Selected=Directory.Exists(WindowsPath.Io(s.CodexHome)),
            Hint="Настройки, базы, индексы чатов и вложения профиля. Включаются при выборе чата."};
        Exports=new Item("Экспорты ChatGPT"){Selected=Directory.Exists(WindowsPath.Io(s.ExportFolder)),Hint=s.ExportFolder};
        if(Profile.Selected)data.Children.Add(Profile);
        if(Exports.Selected)data.Children.Add(Exports);
        Projects=projects.Children;
        var byProject=new Dictionary<string,Item>(PathsEqual);
        foreach(var family in report.Projects.GroupBy(p=>p.AliasOf??p.Id,PathsEqual)
                .OrderBy(f=>(f.FirstOrDefault(p=>p.Id==f.Key)??f.First()).Name,StringComparer.CurrentCultureIgnoreCase)){
            var p=family.FirstOrDefault(entry=>entry.Id==family.Key)??family.First();
            var roots=family.SelectMany(entry=>entry.Roots).Distinct(PathsEqual).ToArray();
            var group=Group(p.Name);Projects.Add(group);
            foreach(var entry in family){projectRoots[entry.Id]=roots;byProject[entry.Id]=group;}
            var paths=Paths(roots);
            if(paths.Length>0){
                var files=PathItem("Файлы проекта",paths);
                group.Children.Add(files);foreach(var entry in family)projectFiles[entry.Id]=files;
                foreach(string path in paths)folders[path]=files;
            }
        }
        foreach(var c in report.Chats){
            if(c.MetadataOnly){
                var record=new Item(c.Title){Chat=c,Selected=true,
                    Hint="Сохраняются доступные сведения о записи, включая название, дату и краткое описание, если оно есть. Локальная переписка не найдена."};
                chats[c.Id]=record;
                if(!c.Guardian)UserChats.Add(record);
                (c.Guardian?reviews:metadata).Children.Add(record);
                Item owner;
                if(!c.Guardian&&byProject.TryGetValue(c.Project??"",out owner))owner.Children.Add(record);
                continue;
            }
            var item=PathItem(c.Title,Paths(DiskPaths(c)));item.Chat=c;
            if(!c.Guardian)UserChats.Add(item);
            item.Hint=c.Title+Environment.NewLine+item.Hint;chats[c.Id]=item;
            if(c.HistoricalCwds!=null&&c.HistoricalCwds.Length>0)
                item.Hint+=Environment.NewLine+"Актуальная рабочая папка: "+c.CurrentCwd+Environment.NewLine+
                    "Прежняя рабочая папка из истории: "+String.Join(", ",c.HistoricalCwds);
            if(c.EmbeddedPaths!=null&&c.EmbeddedPaths.Length>0)
                item.Hint+=Environment.NewLine+"Изображения из переписки: "+c.EmbeddedPaths.Length;
            if(c.Guardian){reviews.Children.Add(item);continue;}
            Item group;
            if(c.Pinned)pins.Children.Add(item);
            if(c.Archived)archive.Children.Add(item);
            if(byProject.TryGetValue(c.Project??"",out group))group.Children.Add(item);
            else if(!c.Pinned&&!c.Archived)recent.Children.Add(item);
        }
        projects.Children.RemoveAll(group=>group.Children.Count==0);
        var spacesById=new Dictionary<string,Item>(StringComparer.Ordinal);
        Action<ProjectSearch.Space,Item> place=(space,member)=>{
            if(space==null||String.IsNullOrEmpty(space.Id)||String.IsNullOrWhiteSpace(space.Name))return;
            Item group;
            if(!spacesById.TryGetValue(space.Id,out group)){
                group=Group(space.Name);Spaces.Add(group);spacesById.Add(space.Id,group);
            }
            if(!group.Children.Contains(member)&&!group.Children.Any(p=>p.Group&&p.Children.Contains(member)))
                group.Children.Add(member);
        };
        foreach(var p in report.Projects){
            var group=byProject[p.Id];
            if(group.Children.Count>0)foreach(var space in p.Spaces??new ProjectSearch.Space[0])place(space,group);
        }
        foreach(var item in UserChats){
            var c=item.Chat;
            foreach(var space in c.Spaces??new ProjectSearch.Space[0])place(space,item);
        }
        var chatFolders=new HashSet<string>(chats.Values.SelectMany(c=>c.Paths),PathsEqual);
        var conditional=new HashSet<string>(PathsEqual);
        foreach(var edge in report.Edges??new ProjectSearch.Edge[0]){
            string to=Available(edge.To);
            if(to==null||String.IsNullOrEmpty(edge.From)||!Path.IsPathRooted(edge.From))continue;
            edges.Add(new ProjectSearch.Edge{From=edge.From,To=to});conditional.Add(to);
            for(string parent=Path.GetFullPath(WindowsPath.Display(edge.From));parent!=null;parent=Path.GetDirectoryName(parent)){
                string key=parent.TrimEnd('\\','/');
                HashSet<string> targets;
                if(!dependenciesByRoot.TryGetValue(key,out targets))dependenciesByRoot[key]=targets=new HashSet<string>(PathsEqual);
                targets.Add(to);
            }
        }
        foreach(var r in report.Rows){
            if(r.Role=="Application"||r.Role=="Installer"||r.Role=="Components"||r.Role=="Tools")continue;
            string path=Available(r.Path);
            if(path==null||Engine.Inside(path,s.CodexHome)||Engine.Inside(path,s.ExportFolder))continue;
            if(r.Role=="Project"){
                if(!folders.ContainsKey(path)&&!chatFolders.Contains(path)){
                    AddFolder(path);
                }
            }else{
                if(r.Role!="Interface"&&!conditional.Contains(path))shared.Add(path);
                AddFolder(path);
            }
        }
        foreach(var path in s.WorkFolders??new List<string>()){
            if(!String.IsNullOrEmpty(path)&&!Engine.Inside(path,s.CodexHome)&&!Engine.Inside(path,s.ExportFolder))AddFolder(path);
        }
    }
    static IEnumerable<string> DiskPaths(ProjectSearch.Chat chat){
        return chat.Paths.Except(chat.EmbeddedPaths??new string[0],PathsEqual);
    }
    internal Plan Resolve(IEnumerable<string> legacyRoots=null){
        var plan=new Plan{Exports=Exports.Selected};
        var chosen=chats.Values.Where(c=>c.Selected).ToList();
        if(chosen.Count==1)plan.SingleChat=chosen[0].Chat;
        plan.PreferredIds=chosen.Select(i=>i.Chat.Id).ToList();
        plan.Title=Engine.ChatTitle(chosen.Select(i=>i.Chat.Title).ToList());
        var selected=new HashSet<Item>();
        var queue=new Queue<Item>(chosen);
        while(queue.Count>0){
            var c=queue.Dequeue();if(!selected.Add(c))continue;
            foreach(var id in c.Chat.Children){Item child;if(chats.TryGetValue(id,out child))queue.Enqueue(child);}
        }
        foreach(var item in selected)queue.Enqueue(item);
        while(queue.Count>0){
            foreach(var id in queue.Dequeue().Chat.Parents){
                Item parent;if(chats.TryGetValue(id,out parent)&&selected.Add(parent))queue.Enqueue(parent);
            }
        }
        plan.MetadataCount=selected.Count(item=>item.Chat.MetadataOnly);
        bool chatsOnly=selected.Count>0&&!Profile.Selected;
        var shells=new HashSet<string>(PathsEqual);
        if(chatsOnly){
            foreach(var group in selected.GroupBy(i=>i.Chat.Project??"")){
                Item files;
                if(!projectFiles.TryGetValue(group.Key,out files)||files.Selected)continue;
                foreach(string root in files.Paths)
                    if(group.All(i=>NarrowerWorkspace(i.Chat,root)))shells.Add(root);
            }
            foreach(var leaf in All.Where(i=>i.Selected&&i.Chat==null))shells.ExceptWith(leaf.Paths);
            foreach(var item in selected)shells.ExceptWith(item.Chat.Attachments??new string[0]);
        }
        plan.ChatCount=selected.Count-plan.MetadataCount;plan.Profile=Profile.Selected||selected.Count>0;
        plan.EmbeddedCount=selected.SelectMany(i=>i.Chat.EmbeddedPaths??new string[0]).Distinct(PathsEqual).Count();
        var paths=new HashSet<string>(PathsEqual);
        foreach(var leaf in All.Where(i=>i.Selected))paths.UnionWith(leaf.Paths);
        var sessions=new HashSet<string>(PathsEqual);
        foreach(var item in selected){
            var chat=item.Chat;
            if(!String.IsNullOrEmpty(chat.MissingRollout))plan.ReportIssue(item,"Недоступен файл истории",chat.MissingRollout);
            if(chat.CurrentCwd!=null&&chat.Paths.Contains(chat.CurrentCwd,PathsEqual)&&!chat.MetadataOnly&&
               !directories.Contains(Available(chat.CurrentCwd)))
                plan.ReportIssue(item,"Недоступна актуальная рабочая папка",chat.CurrentCwd);
            string[] roots;
            if(!projectRoots.TryGetValue(item.Chat.Project??"",out roots))roots=new string[0];
            var required=roots.Concat(item.Chat.MetadataOnly?new string[0]:DiskPaths(item.Chat));
            foreach(var missing in required.Where(p=>!String.IsNullOrWhiteSpace(p)&&!ProjectSearch.StoreInstallation(p)&&Available(p)==null)){
                bool attachment=chat.Attachments!=null&&chat.Attachments.Contains(missing,PathsEqual);
                plan.ReportIssue(item,attachment?"Недоступно вложение":"Недоступен связанный файл или каталог",missing);
            }
            plan.Required.Add(item);paths.UnionWith(item.Paths);sessions.UnionWith(item.Chat.Files);
            foreach(var path in item.Chat.Files.Where(p=>!Engine.Inside(p,settings.CodexHome))){
                var allowed=Available(path);
                if(allowed==null)plan.ReportIssue(item,"Недоступен файл истории",path);
                else paths.Add(allowed);
            }
            Item files;
            if(!item.Chat.MetadataOnly&&projectFiles.TryGetValue(item.Chat.Project??"",out files)){
                paths.UnionWith(files.Paths);plan.Required.Add(files);
            }
        }
        if(selected.Count>0){
            plan.Required.Add(Profile);
            if(plan.ChatCount>0&&!chatsOnly)paths.UnionWith(shared);
        }
        var requiredDatabases=chatsOnly?selected.SelectMany(i=>i.Chat.Metadata.Concat(i.Chat.History)).Distinct(PathsEqual).ToArray():databases;
        if(plan.Profile){
            paths.Add(settings.CodexHome);
            foreach(string db in requiredDatabases.Where(p=>!Engine.Inside(p,settings.CodexHome))){
                string path=Available(db);
                if(path!=null)paths.Add(path);
                else plan.ReportIssue(Profile,"Недоступна база Codex",db);
            }
        }
        if(legacyRoots!=null)paths.UnionWith(legacyRoots);
        var pending=new Queue<string>(paths);
        while(pending.Count>0){
            var root=pending.Dequeue();
            if(chatsOnly&&(PathsEqual.Equals(root,settings.CodexHome)||shells.Contains(root)))continue;
            HashSet<string> targets;
            if(dependenciesByRoot.TryGetValue(Path.GetFullPath(WindowsPath.Display(root)).TrimEnd('\\','/'),out targets))
                foreach(string target in targets)if(paths.Add(target))pending.Enqueue(target);
        }
        foreach(string p in paths){Item item;if(folders.TryGetValue(p,out item))plan.Required.Add(item);}
        plan.Dependencies=chatsOnly?edges.Where(e=>paths.Contains(e.To)).Select(e=>new RestoreDependency{From=e.From,To=e.To}).ToList():RestoreEdges();
        plan.Work=paths.Where(p=>!(plan.Profile&&Engine.Inside(p,settings.CodexHome))&&
            !(plan.Exports&&Engine.Inside(p,settings.ExportFolder))).OrderBy(p=>p,PathsEqual).ToList();
        if(plan.Profile && (selected.Count!=chats.Count || (selected.Count>0&&!Profile.Selected))){
            plan.Subset=new ChatSubset{Files=sessions.ToList(),Ids=selected.Select(i=>i.Chat.Id).ToList()};
            if(chatsOnly){
                plan.Subset.ScopedWorkspaceHints=true;
                plan.Subset.ProjectShells=shells.ToList();
                var ids=new HashSet<string>(selected.Select(i=>i.Chat.Project).Where(id=>!String.IsNullOrEmpty(id)),PathsEqual);
                foreach(var pair in projectFiles.Where(p=>p.Value.Selected))ids.Add(pair.Key);
                foreach(var p in projectRecords.Where(p=>p.AliasOf!=null&&ids.Contains(p.Id)))ids.Add(p.AliasOf);
                foreach(var p in projectRecords.Where(p=>p.AliasOf!=null&&ids.Contains(p.AliasOf)))ids.Add(p.Id);
                plan.Subset.ProjectIds=ids.ToList();
                var spaces=projectRecords.Where(p=>ids.Contains(p.Id)).SelectMany(p=>p.Spaces??new ProjectSearch.Space[0])
                    .Concat(selected.SelectMany(i=>i.Chat.Spaces??new ProjectSearch.Space[0]));
                plan.Subset.SectionIds=spaces.Select(space=>space.LocalSectionId).Where(id=>!String.IsNullOrEmpty(id)).Distinct(PathsEqual).ToList();
                plan.Subset.ContentPaths=paths.Where(p=>!shells.Contains(p)&&!PathsEqual.Equals(p,settings.CodexHome)).ToList();
            }
            foreach(string db in requiredDatabases)
                plan.Subset.Databases[db]=selected.Where(i=>i.Chat.History.Contains(db,PathsEqual)).Select(i=>i.Chat.Id).ToList();
            foreach(var item in selected.Where(i=>i.Chat.MetadataOnly)){
                foreach(string db in item.Chat.Metadata){
                    List<string> ids;
                    if(!plan.Subset.RequiredMetadata.TryGetValue(db,out ids))plan.Subset.RequiredMetadata[db]=ids=new List<string>();
                    ids.Add(item.Chat.Id);
                }
            }
        }
        return plan;
    }
    internal static bool NarrowerWorkspace(ProjectSearch.Chat chat,string root){
        return !String.IsNullOrEmpty(chat.CurrentCwd)&&!PathsEqual.Equals(chat.CurrentCwd,root)&&Engine.Inside(chat.CurrentCwd,root);
    }
}
}
