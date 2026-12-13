using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace AIBackup {
internal sealed class BackupRun {
    public string WhenUtc,Status,Point,Error,Warning;
    public long? OriginalBytes,ArchiveBytes;
    public List<string> CompleteChats;
    public List<BackupSkip> Skipped;
    internal static string Folder {get{return Path.Combine(Settings.Home,"backup-log");}}
    internal static void Save(Manifest result,string point,string error){
        var skipped=result==null?new List<BackupSkip>():result.Skipped??new List<BackupSkip>();
        string warning=result==null?null:result.CleanupWarning;
        var run=new BackupRun{WhenUtc=DateTime.UtcNow.ToString("o"),Point=point,Error=error,Warning=warning,Skipped=skipped,
            CompleteChats=result==null?null:result.ChatTitles,
            OriginalBytes=result==null?(long?)null:result.Bytes,ArchiveBytes=result!=null&&result.Format==2?(long?)result.ArchiveBytes:null,
            Status=!String.IsNullOrEmpty(error)?error:skipped.Count>0?"Копирование завершено с пропусками":
                warning!=null?"Копия сохранена. Есть предупреждение":"Скопировано без ошибок"};
        Json.Write(Path.Combine(Folder,DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffff")+"_"+Guid.NewGuid().ToString("N")+".json"),run);
    }
}
public sealed class BackupSkip {
    public string ChatId,ChatTitle,Path,Reason;
}
internal sealed class BackupAudit {
    public List<string> Titles {get;set;}
    public List<string> SavedTitles {get;set;}
    public List<BackupSkip> Skipped {get;set;}
    public List<BackupSkip> Resolved {get;set;}
}
internal sealed class CapturedLinks {
    public List<BackupLink> Links {get;set;}
    public List<BackupSkip> Skipped {get;set;}
}
internal sealed class NoFilesCopied:IOException {
    internal readonly Manifest Result;
    internal NoFilesCopied(Manifest result):base("Ничего не скопировано. Подробности в журнале копирования."){Result=result;}
}
internal sealed class SourceUnavailable:IOException {
    internal SourceUnavailable(string reason):base(reason){}
    internal static string Reason(Exception error){
        if(error is UnauthorizedAccessException)return "Нет доступа";
        if(error is FileNotFoundException||error is DirectoryNotFoundException)return "Не найдено";
        if(error is SourceUnavailable)return error.Message;
        var io=error as IOException;
        if(io!=null&&Engine.SharingViolation(io))return "Файл занят другим процессом";
        return null;
    }
    internal static T Read<T>(Func<T> read){
        try{return read();}
        catch(Exception e){string reason=Reason(e);if(reason==null)throw;throw new SourceUnavailable(reason);}
    }
}
internal sealed class BackupOmissions {
    readonly Manifest manifest;
    readonly ProjectSearch.Workspace[] chats;
    readonly IEnumerable<RestoreDependency> dependencies;
    internal BackupOmissions(Manifest m,ProjectSearch.Workspace[] selected,IEnumerable<RestoreDependency> edges){
        manifest=m;chats=selected;dependencies=edges??Enumerable.Empty<RestoreDependency>();
    }
    internal void Add(string path,string reason){
        var related=new HashSet<string>(StringComparer.OrdinalIgnoreCase){path};
        var pending=new Queue<string>(related);
        while(pending.Count>0){
            string child=pending.Dequeue();
            foreach(var edge in dependencies)
                if(!String.IsNullOrEmpty(edge.From)&&!String.IsNullOrEmpty(edge.To)&&Engine.Inside(child,edge.To)&&related.Add(edge.From))pending.Enqueue(edge.From);
        }
        var owners=chats.Where(c=>c.Owned.Any(p=>related.Any(value=>Engine.Inside(value,p)||Engine.Inside(p,value)))).ToArray();
        if(owners.Length==0)Record(path,reason,null,null);
        foreach(var c in owners)Record(path,reason,c.Id,c.Title);
    }
    internal void Record(string path,string reason,string id,string title){
        if(!manifest.Skipped.Any(s=>s.ChatId==id&&String.Equals(s.Path,path,StringComparison.OrdinalIgnoreCase)))
            manifest.Skipped.Add(new BackupSkip{Path=path,Reason=reason,ChatId=id,ChatTitle=title});
    }
    internal bool TryRead<T>(string path,Func<T> read,out T result){
        try{result=read();return true;}
        catch(Exception e){string reason=SourceUnavailable.Reason(e);if(reason==null)throw;Add(path,reason);result=default(T);return false;}
    }
}
}
