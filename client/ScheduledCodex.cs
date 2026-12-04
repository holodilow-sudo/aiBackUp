using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Threading;

namespace AIBackup {
public static partial class Engine {
    internal static bool ShouldCloseForSchedule(Settings copy){
        return copy.ScheduledSlot!=null&&copy.IncludeCodex&&copy.Calendar!=null&&copy.Calendar.Enabled&&copy.Calendar.AllowClose;
    }
    internal static bool KnownCodexPath(string file){
        if(String.IsNullOrEmpty(file))return false;
        string apps=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),"WindowsApps")+Path.DirectorySeparatorChar;
        if(file.StartsWith(apps,StringComparison.OrdinalIgnoreCase)){
            string package=file.Substring(apps.Length).Split(Path.DirectorySeparatorChar)[0];
            return package.StartsWith("OpenAI.Codex_",StringComparison.OrdinalIgnoreCase)&&package.EndsWith("__2p2nqsd0c76g0",StringComparison.OrdinalIgnoreCase);
        }
        return file.IndexOf(@"\node_modules\@openai\codex",StringComparison.OrdinalIgnoreCase)>=0&&
            file.EndsWith(@"\codex\codex.exe",StringComparison.OrdinalIgnoreCase);
    }
    static bool OwnCodexProcess(Process p,WindowsIdentity user,int session){
        if(p.HasExited||p.SessionId!=session||!KnownCodexPath(p.MainModule.FileName))return false;
        IntPtr token;
        if(!OpenProcessToken(p.Handle,8,out token))return false;
        try{using(var owner=new WindowsIdentity(token))return user.User.Equals(owner.User);}
        finally{CloseHandle(token);}
    }
    internal static void CloseForSchedule(List<Process> processes,CancellationToken cancel,int graceMs){
        foreach(var p in processes){
            cancel.ThrowIfCancellationRequested();
            try{if(!p.HasExited)p.CloseMainWindow();}catch(InvalidOperationException){}
        }
        var clock=Stopwatch.StartNew();
        foreach(var p in processes){
            try{
                while(!p.HasExited&&clock.ElapsedMilliseconds<graceMs){
                    cancel.ThrowIfCancellationRequested();
                    p.WaitForExit(100);
                }
                cancel.ThrowIfCancellationRequested();
                if(!p.HasExited){p.Kill();if(!p.WaitForExit(5000))throw new DeferredException("Закройте Codex");}
            }catch(InvalidOperationException){}
            catch(Win32Exception){if(!p.HasExited)throw new DeferredException("Закройте Codex");}
        }
    }
    internal static void CloseScheduledCodex(CancellationToken cancel,Action starting){
        var targets=new List<Process>();
        try{
            using(var user=WindowsIdentity.GetCurrent())
            using(var self=Process.GetCurrentProcess()){
                foreach(string name in new[]{"codex","codex-desktop","codex-cli","codexdesktop"}){
                    foreach(var p in Process.GetProcessesByName(name)){
                        bool keep=false;
                        try{keep=OwnCodexProcess(p,user,self.SessionId);}
                        catch(InvalidOperationException){}catch(Win32Exception){}
                        finally{if(keep)targets.Add(p);else p.Dispose();}
                    }
                }
            }
            if(targets.Count==0)return;
            starting();CloseForSchedule(targets,cancel,12000);
        }finally{foreach(var p in targets)p.Dispose();}
    }
}
}
