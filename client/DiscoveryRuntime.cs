using System;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;

namespace AIBackup {
internal static class DiscoveryRuntime {
    internal static void SendRequest(Process process,object data){
        // Keep paths representable on legacy code pages. The Python readers
        // decode raw bytes so that JSON also handles the console writer's BOM.
        string json=System.Text.RegularExpressions.Regex.Replace(Json.Serializer().Serialize(data),
            @"[^\u0000-\u007f]",m=>"\\u"+((int)m.Value[0]).ToString("x4"));
        using(var writer=process.StandardInput)writer.Write(json);
    }

    // The embedded Windows Python distribution includes native libraries that
    // need real filenames. Each scan or link operation owns its directory.
    internal static T Run<T>(string arguments, Func<Process,T> readResult, bool redirectInput=false) {
        string dir=Path.Combine(Path.GetTempPath(),"AIBackup-discovery-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try {
            using(var resource=typeof(DiscoveryRuntime).Assembly.GetManifestResourceStream("AIBackup.Discovery.zip")){
                if(resource==null)throw new InvalidDataException("В клиенте отсутствует модуль поиска и обработки ссылок.");
                using(var archive=new ZipArchive(resource,ZipArchiveMode.Read)){
                    foreach(var entry in archive.Entries){
                        if(entry.Name.Length==0||entry.FullName!=entry.Name||entry.Name=="."||entry.Name==".."||
                            entry.Name.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                            throw new InvalidDataException("Некорректное имя файла встроенного модуля.");
                        using(var input=entry.Open())
                        using(var output=new FileStream(Path.Combine(dir,entry.Name),FileMode.CreateNew,FileAccess.Write,FileShare.None))
                            input.CopyTo(output);
                    }
                }
            }
            var start=new ProcessStartInfo(Path.Combine(dir,"python.exe"),"-B "+arguments){
                WorkingDirectory=dir,UseShellExecute=false,CreateNoWindow=true,
                RedirectStandardInput=redirectInput,RedirectStandardOutput=true,RedirectStandardError=true
            };
            using(var process=Process.Start(start)){
                try{return readResult(process);}
                finally{
                    if(!process.HasExited){
                        try{process.Kill();}catch(InvalidOperationException){}
                        process.WaitForExit();
                    }
                }
            }
        }finally{
            // The packaged runtime is flat and Python is launched with -B.
            // Never follow a subdirectory during cleanup.
            try{
                foreach(string file in Directory.GetFiles(dir))File.Delete(file);
                Directory.Delete(dir);
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
    }
}
}
