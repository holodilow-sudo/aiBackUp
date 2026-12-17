using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;

namespace AIBackup {
internal static class StorageLogin {
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Resource {
        public int Scope,Type,DisplayType,Usage;
        public string LocalName,RemoteName,Comment,Provider;
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Credential {
        public uint Flags,Type;
        public string Target,Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint Size;
        public IntPtr Blob;
        public uint Persist,Count;
        public IntPtr Attributes;
        public string Alias,User;
    }
    [DllImport("mpr.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int WNetAddConnection2W(ref Resource connection,IntPtr password,string user,int flags);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern bool CredWriteW(ref Credential credential,uint flags);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern bool CredReadW(string target,uint type,uint flags,out IntPtr result);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,SetLastError=true,ExactSpelling=true)]
    static extern bool CredDeleteW(string target,uint type,uint flags);
    [DllImport("advapi32.dll")]static extern void CredFree(IntPtr result);

    static string Endpoint(string path){
        return StorageLocation.Kind(path)==1?path:Path.GetPathRoot(path).TrimEnd('\\');
    }
    static string Target(string path){return "Ai BackUp/"+Endpoint(path);}
    static void Connect(string path,string user,IntPtr password){
        var resource=new Resource{Type=1,RemoteName=Endpoint(path)};
        int error=WNetAddConnection2W(ref resource,password,user,0);
        if(error==1219)throw new IOException("Windows уже подключена к этому серверу под другим именем. Закройте прежнее подключение или используйте ту же учётную запись.");
        if(error!=0)throw new Win32Exception(error);
    }
    static bool ConnectSaved(string path){
        IntPtr raw;
        if(!CredReadW(Target(path),1,0,out raw)){
            int error=Marshal.GetLastWin32Error();
            if(error==1168)return false;
            throw new Win32Exception(error);
        }
        try{
            var stored=(Credential)Marshal.PtrToStructure(raw,typeof(Credential));
            if(stored.Size==0||stored.Size>5120||stored.Size%2!=0||stored.Blob==IntPtr.Zero)
                throw new IOException("Введите пароль для хранилища ещё раз.");
            // Credential blobs have explicit lengths. The network provider requires a trailing NUL.
            IntPtr password=Marshal.AllocCoTaskMem((int)stored.Size+2);
            try{
                for(int i=0;i<stored.Size;i+=2)Marshal.WriteInt16(password,i,Marshal.ReadInt16(stored.Blob,i));
                Marshal.WriteInt16(password,(int)stored.Size,0);
                Connect(path,stored.User,password);
            }finally{
                for(int i=0;i<=stored.Size;i+=2)Marshal.WriteInt16(password,i,0);
                Marshal.FreeCoTaskMem(password);
            }
        }finally{CredFree(raw);}
        return true;
    }
    internal static void Verify(string path,bool allowSaved){
        if(StorageLocation.Kind(path)==1&&StorageLocation.GooglePage(path))throw new ArgumentException(StorageLocation.GoogleDriveHelp);
        try{DirectStore.ProbeAvailability(path);}
        catch(Exception ex){
            if(!allowSaved||StorageLocation.Kind(path)==0||
                !(ex is IOException||ex is UnauthorizedAccessException||ex is Win32Exception)||!ConnectSaved(path))throw;
            DirectStore.ProbeAvailability(path);
        }
    }
    internal static void Authenticate(string path,string user,string secret,bool remember){
        if(StorageLocation.Kind(path)==1&&StorageLocation.GooglePage(path))throw new ArgumentException(StorageLocation.GoogleDriveHelp);
        if(user.Length==0&&secret.Length==0){Verify(path,true);return;}
        if(user.Length==0||secret.Length==0)throw new ArgumentException("Введите логин и пароль либо оставьте оба поля пустыми для текущего подключения.");
        if(StorageLocation.Kind(path)==0)throw new ArgumentException("Вход в папку синхронизации выполняется в облачном клиенте. Для входа здесь укажите HTTPS-адрес WebDAV.");
        IntPtr password=Marshal.StringToCoTaskMemUni(secret);
        try{
            Connect(path,user,password);
            DirectStore.ProbeAvailability(path);
            if(remember){
                var stored=new Credential{Type=1,Target=Target(path),User=user,Size=(uint)secret.Length*2,Blob=password,Persist=2};
                if(!CredWriteW(ref stored,0))throw new Win32Exception(Marshal.GetLastWin32Error());
            }else if(!CredDeleteW(Target(path),1,0)){
                int error=Marshal.GetLastWin32Error();
                if(error!=1168)throw new Win32Exception(error);
            }
        }finally{Marshal.ZeroFreeCoTaskMemUnicode(password);}
    }
}
}
