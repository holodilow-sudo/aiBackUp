using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace AIBackup {
internal sealed class NoScheduledChanges:Exception {}

internal static class ScheduledChats {
    internal sealed class VersionResult {
        public Dictionary<string,string> Versions {get;set;}
    }
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    internal static bool Enabled(Settings s){return s.ScheduledSlot!=null&&s.IncludeCodex&&s.Calendar!=null&&s.Calendar.OnlyChangedChats;}
    internal static ProjectSearch.Report RefreshLegacySelection(ref Settings settings,CancellationToken token){
        var subset=settings.ChatSelection;
        if(!settings.IncludeCodex||subset==null||subset.ContentPaths==null||subset.ScopedWorkspaceHints||
                settings.WorkFolders==null||settings.WorkFolders.Count==0)return null;
        var report=ProjectSearch.Scan(settings,token);
        var selectedIds=new HashSet<string>(subset.Ids,Same);
        var roots=report.Chats.Where(c=>selectedIds.Contains(c.Id)).SelectMany(c=>c.ContainerHints??new string[0])
            .Intersect(settings.WorkFolders,Same).ToArray();
        if(roots.Length==0)return report;
        var preferred=new HashSet<string>(settings.PreferredChatIds??subset.Ids,Same);
        var catalog=new ChatSelection(settings,report);
        foreach(var item in catalog.All)item.Selected=item.Chat!=null&&preferred.Contains(item.Chat.Id);
        catalog.Exports.Selected=settings.IncludeExports;
        var previous=catalog.Resolve(roots);
        if(previous.Subset==null||!selectedIds.SetEquals(previous.Subset.Ids)||
                !new HashSet<string>(previous.Work,Same).SetEquals(settings.WorkFolders))
            throw new IOException("Откройте «Что копировать» и подтвердите выбранные папки. В прежнем выборе сохранён общий каталог нескольких чатов.");
        var plan=catalog.Resolve();
        var copy=Json.Serializer().Deserialize<Settings>(Json.Serializer().Serialize(settings));
        copy.ScheduledSlot=settings.ScheduledSlot;
        copy.ChatSelection=plan.Subset;copy.WorkFolders=plan.Work;copy.RestoreDependencies=plan.Dependencies;
        settings=copy;
        return report;
    }
    internal static Settings Select(Settings original,Dictionary<string,string> saved,CancellationToken token,ProjectSearch.Report report=null){
        if(!Directory.Exists(WindowsPath.Io(original.CodexHome)))throw new IOException("Профиль Codex недоступен.");
        if(report==null)report=ProjectSearch.Scan(original,token);
        var catalog=new ChatSelection(original,report);
        var leaves=catalog.All.ToList();
        var allowed=original.ChatSelection==null?null:new HashSet<string>(original.ChatSelection.Ids,Same);
        var chats=report.Chats.Where(c=>allowed==null||allowed.Contains(c.Id)).ToList();
        var absent=(allowed??new HashSet<string>(Same)).Except(chats.Select(c=>c.Id),Same).ToList();
        foreach(var item in leaves)item.Selected=item.Chat!=null&&(allowed==null||allowed.Contains(item.Chat.Id));
        var complete=catalog.Resolve();
        var other=(original.WorkFolders??new List<string>()).Except(complete.Work,Same).ToList();
        bool exports=original.IncludeExports&&Directory.Exists(WindowsPath.Io(original.ExportFolder));
        var extras=other.Concat(exports?new[]{original.ExportFolder}:new string[0]).ToArray();
        var projects=report.Projects.ToDictionary(p=>p.Id,Same);
        var dependencies=catalog.RestoreEdges();
        var inputs=chats.Select(c=>{
            ProjectSearch.Project project;projects.TryGetValue(c.Project??"",out project);
            var roots=new HashSet<string>(c.Files,Same);
            roots.UnionWith(c.Paths.Except(c.EmbeddedPaths??new string[0],Same));
            if(project!=null){
                roots.UnionWith(project.Roots);
                foreach(string root in project.Roots.Where(p=>ChatSelection.NarrowerWorkspace(c,p)))
                    if(!(c.Attachments??new string[0]).Contains(root,Same))roots.Remove(root);
            }
            var pending=new Queue<string>(roots);
            while(pending.Count>0){
                string path=pending.Dequeue();
                foreach(var edge in dependencies.Where(e=>Engine.Inside(e.From,path)))
                    if(roots.Add(edge.To))pending.Enqueue(edge.To);
            }
            return new {c.Id,Identity=new {c.Title,c.Project,c.Parents,c.Children,c.Pinned,c.Archived,c.MetadataOnly,
                    ProjectName=project==null?null:project.Name,ProjectRoots=project==null?null:project.Roots},Paths=roots.ToArray()};
        }).ToArray();
        var paths=extras.Concat(inputs.SelectMany(c=>c.Paths)).Distinct(Same).ToArray();
        foreach(var p in paths){
            if(!ProjectSearch.Allowed(p)||Engine.Inside(original.Share,p)||Engine.Inside(p,original.Share)||
                    Engine.Inside(Settings.Home,p)||Engine.Inside(p,Settings.Home)||Same.Equals(p,original.CodexHome))
                throw new IOException("Путь для проверки пересекается с профилем или хранилищем: "+p);
        }
        var comparison=Engine.ModuleCall<VersionResult>("chat_versions.py",
            new {Chats=inputs,Other=extras,report.Databases,ExcludedChildren=Engine.InterfaceCaches(paths).ToArray()},"Сравнение чатов",token);
        var versions=comparison.Versions;
        token.ThrowIfCancellationRequested();
        var changed=new HashSet<string>(versions.Where(pair=>{
            string prior;return pair.Value==null||!saved.TryGetValue(pair.Key,out prior)||prior!=pair.Value;
        }).Select(pair=>pair.Key),Same);
        if(changed.Count==0&&absent.Count==0)throw new NoScheduledChanges();
        foreach(var item in leaves)item.Selected=item.Chat!=null&&changed.Contains(item.Chat.Id);
        var plan=catalog.Resolve();
        var copy=Json.Serializer().Deserialize<Settings>(Json.Serializer().Serialize(original));
        copy.ScheduledSlot=original.ScheduledSlot;
        copy.AbsentChatIds=absent;
        copy.IncludeCodex=plan.Profile;
        copy.IncludeExports=changed.Contains("@other")&&exports;
        copy.ChatSelection=plan.Subset;copy.PreferredChatIds=plan.PreferredIds;copy.BackupSelectionTitle=plan.Title;
        copy.WorkFolders=plan.Work.Concat(changed.Contains("@other")?other:new List<string>()).Distinct(Same).ToList();
        copy.RestoreDependencies=plan.Dependencies;
        var included=new HashSet<string>(plan.Subset==null?plan.PreferredIds:plan.Subset.Ids,Same);
        if(changed.Contains("@other"))included.Add("@other");
        copy.ScheduledVersions=versions.Where(p=>p.Value!=null&&included.Contains(p.Key)).ToDictionary(p=>p.Key,p=>p.Value);
        return copy;
    }
}
}
