using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace AIBackup {
internal static class PointArchive {
    internal static string NewStage(){
        string path=Path.Combine(Sqlite.StagingRoot,"archive-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(WindowsPath.Io(path));
        return path;
    }
    internal static void RemoveStage(string path){
        if(!String.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(Sqlite.StagingRoot),StringComparison.OrdinalIgnoreCase)||
           !Path.GetFileName(path).StartsWith("archive-",StringComparison.Ordinal))throw new InvalidDataException("Недопустимая временная папка.");
        Directory.Delete(WindowsPath.Io(path),true);
    }
    internal static string CleanupBackupStage(string path){
        // A temporary file held by another process must not reverse the result of the commit.
        const string warning="Не удалось удалить временные файлы на этом ПК. ";
        try{RemoveStage(path);return null;}
        catch(DirectoryNotFoundException){return null;}
        catch(UnauthorizedAccessException ex){return warning+ex.Message;}
        catch(IOException ex){return warning+ex.Message;}
    }
    internal static long Run(string mode,string root,string target,string previous,CancellationToken token,Action<CopyProgress> report=null){
        return Engine.ModuleCall<long>("point_archive.py",new {Mode=mode,Root=root,Target=target,Previous=previous,Progress=report!=null},"Проверка ZIP-архива",token,report);
    }
    internal static Dictionary<string,long[]> Pack(string root,string target,string previous,CancellationToken token,Action<CopyProgress> report){
        return Engine.ModuleCall<Dictionary<string,long[]>>("point_archive.py",
            new {Mode="pack",Root=root,Target=target,Previous=previous,Progress=report!=null,Inventory=true},
            "Архивация и проверка ZIP",token,report);
    }
    // SHA-256 was checked by the packer. One directory listing detects lost or
    // replaced volumes before publication without reading the whole NAS twice.
    internal static void CheckVolumes(string root,Dictionary<string,long[]> expected,CancellationToken token){
        string path=Path.Combine(root,"archives");
        DirectStore.NoLink(path);
        var folder=new DirectoryInfo(WindowsPath.Io(path));
        int count=0;
        bool changed=false;
        long epoch=new DateTime(1970,1,1,0,0,0,DateTimeKind.Utc).Ticks;
        foreach(var file in folder.EnumerateFiles("*.zip")){
            token.ThrowIfCancellationRequested();
            long[] info;
            if(!expected.TryGetValue(file.Name,out info)||file.Length!=info[0]||(file.Attributes&FileAttributes.ReparsePoint)!=0)
                throw new IOException("Состав архива изменился перед завершением копирования. Повторите копирование.");
            if(file.LastWriteTimeUtc.Ticks-epoch!=info[1])changed=true;
            count++;
        }
        if(count!=expected.Count)throw new IOException("Часть архивов недоступна. Проверьте подключение и повторите копирование.");
        if(changed)Run("verify",root,null,null,token);
    }
    internal static T WithFiles<T>(string point,Manifest manifest,bool catalog,CancellationToken token,Action<RestoreProgress> report,Func<string,T> read){
        if(manifest.Format==1)return read(point);
        if(report!=null)report(new RestoreProgress{Phase="Распаковываем и проверяем архив"});
        string stage=NewStage();
        try{
            Run(catalog?"catalog":"unpack",point,stage,null,token);
            foreach(string name in new[]{"manifest.json","complete.json"})
                File.Copy(WindowsPath.Io(Path.Combine(point,name)),WindowsPath.Io(Path.Combine(stage,name)));
            return read(stage);
        }finally{RemoveStage(stage);}
    }
}
}
