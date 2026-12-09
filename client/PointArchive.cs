using System;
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
    internal static long Run(string mode,string root,string target,string previous,CancellationToken token,Action<CopyProgress> report=null){
        return Engine.ModuleCall<long>("point_archive.py",new {Mode=mode,Root=root,Target=target,Previous=previous,Progress=report!=null},"Проверка ZIP-архива",token,report);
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
