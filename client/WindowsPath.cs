using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AIBackup {
internal static class WindowsPath {
    // Use canonical DOS/UNC names for comparisons, UI and manifests. Convert only
    // at the filesystem boundary, including both names of a move or a copy.
    internal static string Display(string path){
        if(path.StartsWith(@"\\?\UNC\",StringComparison.OrdinalIgnoreCase))return @"\\"+path.Substring(8);
        if(path.StartsWith(@"\\?\",StringComparison.Ordinal)&&path.Length>=7&&path[5]==':'&&path[6]=='\\')return path.Substring(4);
        return path;
    }
    internal static string Io(string path){
        if(String.IsNullOrEmpty(path)||path.StartsWith(@"\\?\",StringComparison.Ordinal))return path;
        string full=Path.GetFullPath(path);
        if(full.StartsWith(@"\\.\",StringComparison.Ordinal))throw new IOException("Недопустимый путь устройства.");
        if(full.StartsWith(@"\\",StringComparison.Ordinal))return @"\\?\UNC\"+full.Substring(2);
        return @"\\?\"+full;
    }
    internal static IEnumerable<string> Directories(string dir){return Directory.EnumerateDirectories(Io(dir)).Select(Display);}
    [StructLayout(LayoutKind.Sequential)]
    struct AttributeTag {public uint Attributes,Tag;}
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out AttributeTag info,uint size);
    internal static FileStream OpenData(string path,FileShare share){
        try{return File.Open(Io(path),FileMode.Open,FileAccess.Read,share);}
        catch(UnauthorizedAccessException){
            // Some ACLs allow reading the data stream without granting all of GENERIC_READ.
            var handle=CreateFileW(Io(path),1,share,IntPtr.Zero,3,0,IntPtr.Zero);
            if(handle.IsInvalid){handle.Dispose();throw;}
            try{return new FileStream(handle,FileAccess.Read);}catch{handle.Dispose();throw;}
        }
    }
    internal static bool IsStoredLink(string path,FileAttributes attributes){
        if((attributes&FileAttributes.ReparsePoint)==0)return false;
        // Inspect the entry itself. Data-provider placeholders have a tag too, but are read as ordinary data.
        const uint openReparsePoint=0x00200000,backupSemantics=0x02000000;
        using(var file=CreateFileW(Io(path),0,FileShare.ReadWrite|FileShare.Delete,IntPtr.Zero,3,openReparsePoint|backupSemantics,IntPtr.Zero)){
            AttributeTag info;
            if(file.IsInvalid||!GetFileInformationByHandleEx(file,9,out info,8)){
                var error=new System.ComponentModel.Win32Exception(Marshal.GetLastWin32Error());
                throw new IOException("Не удалось определить тип файла или папки: "+path+". "+error.Message,error);
            }
            return IsStoredLinkTag(info.Tag,path);
        }
    }
    internal static bool IsStoredLinkTag(uint tag,string path){
        if(tag==0xa000000c||tag==0xa0000003)return true; // Symlink or junction.
        if((tag&0x20000000)!=0)throw new IOException("Неподдерживаемый тип ссылки: "+path);
        return false;
    }
    internal static IEnumerable<string> Files(string dir,string pattern="*"){return Directory.EnumerateFiles(Io(dir),pattern).Select(Display);}
}
}
