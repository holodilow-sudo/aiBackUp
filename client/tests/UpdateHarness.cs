using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Web.Script.Serialization;

namespace AIBackup {
static class Json {internal static JavaScriptSerializer Serializer(){return new JavaScriptSerializer();}}
static class Program {
    internal const string DisplayName="Ai BackUp QA";
    [STAThread] static int Main(string[] args){
        if(args[0]=="--apply-update")return ClientUpdate.Apply(args);
        string dir=Path.GetDirectoryName(Application.ExecutablePath);
        try{
            if(args[0]=="--after-update"){
                ClientUpdate.Started(args[1]);
                File.WriteAllText(Path.Combine(dir,"started.txt"),ClientUpdate.VersionText+" "+args[2]);
                for(int n=0;n<40&&Directory.GetFiles(dir,".aibackup-update-*.exe").Length!=0;n++)Thread.Sleep(200);
                return 0;
            }
            string json=File.ReadAllText(args[0]);
            var package=ClientUpdate.Parse(json);
            if(package.Asset==null)throw new Exception("Expected newer release");
            string id=Guid.NewGuid().ToString("N");
            string stage=Path.Combine(dir,".aibackup-update-"+id+".exe");
            using(var src=File.OpenRead(args[1]))ClientUpdate.CopyVerified(src,stage,package);
            if(args.Length==3){
                // Simulate deployment replacing the EXE while its old process is in the tray.
                var replacement=Path.Combine(dir,"deployed.exe");
                File.Copy(args[2],replacement);
                File.AppendAllText(replacement,"local build");
                File.Replace(replacement,Application.ExecutablePath,null,true);
            }
            ClientUpdate.HandOff(id,true);
            return 0;
        }catch(Exception e){File.WriteAllText(Path.Combine(dir,"error.txt"),e.ToString());return 2;}
    }
}
}
