using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

[assembly: AssemblyVersion(AIBackup.ClientUpdate.VersionText)]
[assembly: AssemblyFileVersion(AIBackup.ClientUpdate.VersionText)]

namespace AIBackup {
internal static class ClientUpdate {
    internal const string VersionText="7.1.10.0";
    internal const string Repository="holodilow-sudo/aiBackUp";
    internal const string AssetName="AiBackUp-Windows-x64.exe";
    const string Api="https://api.github.com/repos/"+Repository+"/releases/latest";
    const long MaxBytes=128*1024*1024;
    internal static readonly Version Installed=new Version(VersionText);
    internal sealed class Asset {
        public string name {get;set;} public string digest {get;set;}
        public string state {get;set;} public string browser_download_url {get;set;}
        public long size {get;set;}
    }
    internal sealed class Release {
        public string tag_name {get;set;}
        public bool draft {get;set;} public bool prerelease {get;set;}
        public Asset[] assets {get;set;}
    }
    internal sealed class Package {
        internal Version Version;
        internal Asset Asset;
        internal string Label {get{return Version.ToString(3);}}
    }
    internal static Package Parse(string json){
        var release=Json.Serializer().Deserialize<Release>(json);
        if(release==null||release.draft||release.prerelease||!Regex.IsMatch(release.tag_name??"",@"^v[0-9]+\.[0-9]+\.[0-9]+$"))
            throw new InvalidDataException("У релиза GitHub неподдерживаемый номер версии.");
        Version parsed;
        if(!Version.TryParse(release.tag_name.Substring(1),out parsed))throw new InvalidDataException("Некорректный номер версии релиза.");
        var version=new Version(parsed.Major,parsed.Minor,parsed.Build,0);
        var package=new Package{Version=version};
        if(version<=Installed)return package;
        var asset=(release.assets??new Asset[0]).SingleOrDefault(a=>a!=null&&a.name==AssetName);
        string url="https://github.com/"+Repository+"/releases/download/"+release.tag_name+"/"+AssetName;
        if(asset==null||asset.state!="uploaded"||asset.size<=0||asset.size>MaxBytes||
            !String.Equals(asset.browser_download_url,url,StringComparison.OrdinalIgnoreCase)||
            !Regex.IsMatch(asset.digest??"",@"\Asha256:[a-fA-F0-9]{64}\z"))
            throw new InvalidDataException("У релиза отсутствует проверяемый EXE для Windows x64.");
        package.Asset=asset;return package;
    }
    static HttpWebResponse Open(string url,bool asset){
        var uri=new Uri(url);
        for(int hops=0;hops<6;hops++){
            bool trusted=asset?(uri.Host=="github.com"||uri.Host=="release-assets.githubusercontent.com"||
                uri.Host=="objects.githubusercontent.com"||uri.Host=="github-releases.githubusercontent.com"):uri.Host=="api.github.com";
            if(!trusted||uri.Scheme!="https"||!uri.IsDefaultPort||uri.UserInfo.Length!=0)
                throw new InvalidDataException("GitHub вернул неожиданный адрес загрузки.");
            var request=(HttpWebRequest)WebRequest.Create(uri);
            if(!asset)request.CachePolicy=new System.Net.Cache.RequestCachePolicy(System.Net.Cache.RequestCacheLevel.NoCacheNoStore);
            request.UserAgent="AiBackUp/"+VersionText;request.Accept=asset?"application/octet-stream":"application/vnd.github+json";
            request.Timeout=request.ReadWriteTimeout=20000;request.AllowAutoRedirect=false;
            var response=(HttpWebResponse)request.GetResponse();
            if(response.StatusCode==HttpStatusCode.OK)return response;
            using(response){
                string next=response.Headers["Location"];
                if((int)response.StatusCode<300||(int)response.StatusCode>=400||String.IsNullOrEmpty(next))
                    throw new InvalidDataException("Неожиданный ответ GitHub.");
                uri=new Uri(uri,next);
            }
        }
        throw new IOException("Слишком много перенаправлений при загрузке.");
    }
    internal static Package Check(){
        try{
            using(var response=Open(Api,false))using(var stream=response.GetResponseStream())using(var bytes=new MemoryStream()){
                var buffer=new byte[8192];int n;
                while((n=stream.Read(buffer,0,buffer.Length))>0){
                    if(bytes.Length+n>1024*1024)throw new IOException("Слишком большой ответ сервера обновлений.");
                    bytes.Write(buffer,0,n);
                }
                return Parse(Encoding.UTF8.GetString(bytes.ToArray()));
            }
        }catch(WebException e){
            using(var response=e.Response as HttpWebResponse){
                if(response!=null&&response.StatusCode==HttpStatusCode.NotFound)return null;
                throw new IOException("Не удалось проверить релиз GitHub. "+e.Message,e);
            }
        }
    }
    internal static void CopyVerified(Stream input,string file,Package package){
        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None)){
            var block=new byte[81920];int n;
            while((n=input.Read(block,0,block.Length))!=0){
                if(output.Length+n>package.Asset.size)throw new InvalidDataException("Размер обновления не совпал.");
                output.Write(block,0,n);
            }
            if(output.Length!=package.Asset.size)throw new EndOfStreamException("Загрузка обновления не завершена.");
        }
        using(var sha=SHA256.Create())using(var stream=File.OpenRead(file)){
            string hash=BitConverter.ToString(sha.ComputeHash(stream)).Replace("-","");
            if(!String.Equals("sha256:"+hash,package.Asset.digest,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Контрольная сумма обновления не совпала.");
        }
        var assembly=AssemblyName.GetAssemblyName(file);
        if(assembly.Name!="AIBackup.Client"||assembly.Version!=package.Version||
           assembly.ProcessorArchitecture!=ProcessorArchitecture.Amd64)
            throw new InvalidDataException("Загруженный файл не соответствует версии клиента Windows x64.");
    }
    static string Pending(string exe,string id){return Path.Combine(Path.GetDirectoryName(exe),".aibackup-update-"+id+".exe");}
    static string Signal(string id){return @"Local\AiBackUp-update-"+id;}
    static void Remove(string path){try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}}
    internal static string Download(Package package){
        string id=Guid.NewGuid().ToString("N"),dest=Pending(Application.ExecutablePath,id);
        try{
            using(var response=Open(package.Asset.browser_download_url,true))using(var input=response.GetResponseStream())
                CopyVerified(input,dest,package);
            return id;
        }catch{Remove(dest);throw;}
    }
    static Process Launch(string exe,string args){
        return Process.Start(new ProcessStartInfo(exe,args){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)});
    }
    const int InvalidTarget=2,NewerOnDisk=3;
    static int CheckTarget(string path){
        var old=AssemblyName.GetAssemblyName(path);
        if(old.Name!="AIBackup.Client")return InvalidTarget;
        // A deployment may have replaced the file while the previous client was running.
        return old.Version>Installed?NewerOnDisk:0;
    }
    static string PreparationError(int code){
        if(code==NewerOnDisk)return "На диске уже установлена более новая версия. Завершите Ai BackUp через трей и откройте его снова.";
        if(code==InvalidTarget)return "Не удалось определить EXE запущенного клиента. Откройте Ai BackUp из папки установки.";
        if((code&unchecked((int)0xffff0000))==unchecked((int)0x80070000))
            return "Не удалось подготовить обновление. "+new System.ComponentModel.Win32Exception(code&0xffff).Message;
        return "Модуль обновления завершился до замены EXE (код "+code+").";
    }
    internal static void HandOff(string id,bool hidden){
        string staged=Pending(Application.ExecutablePath,id);
        try{
            using(var ready=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id)))
            using(var parent=Process.GetCurrentProcess())
            using(var helper=Launch(staged,"--apply-update "+parent.Id+" "+id+(hidden?" --tray":""))){
                var elapsed=Stopwatch.StartNew();
                while(!ready.WaitOne(100)){
                    if(helper.HasExited)throw new IOException(PreparationError(helper.ExitCode));
                    if(elapsed.ElapsedMilliseconds>=30000)throw new IOException("Истекло время подготовки обновления. Клиент продолжает работу.");
                }
            }
        }catch{Remove(staged);throw;}
    }
    internal static int Apply(string[] args){
        int pid;Guid nonce;
        if(args.Length<3||!Int32.TryParse(args[1],out pid)||!Guid.TryParseExact(args[2],"N",out nonce))return 2;
        string id=nonce.ToString("N"),staged=Application.ExecutablePath,target=null,prior=staged+".previous",incoming=staged+".new";
        string mode=args.Contains("--tray")?" --tray":"";
        bool readySent=false,parentExited=false,replaced=false,started=false;
        try{
            using(var parent=Process.GetProcessById(pid)){
                target=parent.MainModule.FileName;
                if(!String.Equals(staged,Pending(target,id),StringComparison.OrdinalIgnoreCase))return 2;
                int status=CheckTarget(target);
                if(status!=0)return status;
                using(var ready=EventWaitHandle.OpenExisting(Signal(id))){
                    File.Copy(staged,incoming,false);
                    ready.Set();readySent=true;
                    if(!parent.WaitForExit(30000))throw new IOException("Предыдущая версия продолжает работу.");
                    parentExited=true;
                }
            }
            int current=CheckTarget(target);
            if(current==InvalidTarget)target=null;
            if(current!=0)throw new IOException(PreparationError(current));
            File.Replace(incoming,target,prior,true);replaced=true;
            using(var booted=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(id)+"-started"))
            using(var child=Launch(target,"--after-update "+id+mode)){
                for(int i=0;i<120&&!child.HasExited;i++){
                    if(booted.WaitOne(250)){started=true;break;}
                }
                if(!started&&!child.HasExited){
                    // Windows may still be starting the process. Keep its rollback copy.
                    return 1;
                }
                if(!started)throw new IOException("Новая версия завершилась при запуске.");
            }
            Remove(prior);return 0;
        }catch(Exception e){
            if(!readySent)return e.HResult;
            try{
                if(replaced&&!started&&File.Exists(prior))File.Replace(prior,target,null,true);
                if(parentExited&&target!=null)using(Launch(target,mode.Trim())){}
            }catch(Exception recovery){MessageBox.Show(recovery.Message,Program.DisplayName+" — возврат версии");}
            MessageBox.Show("Не удалось установить обновление.\n"+e.Message,Program.DisplayName);return 1;
        }finally{Remove(incoming);}
    }
    internal static bool Started(string id){
        Guid nonce;if(!Guid.TryParseExact(id,"N",out nonce))return false;
        try{using(var booted=EventWaitHandle.OpenExisting(Signal(id)+"-started"))booted.Set();}
        catch(WaitHandleCannotBeOpenedException){return false;}
        string staged=Pending(Application.ExecutablePath,id);
        Task.Run(()=>{
            for(int i=0;i<30&&File.Exists(staged);i++){Thread.Sleep(400);Remove(staged);}
        });
        return true;
    }
}
}
