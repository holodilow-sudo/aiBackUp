using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

namespace AIBackup {
internal static class ClientFonts {
    [DllImport("gdi32.dll",SetLastError=true)]
    static extern IntPtr AddFontMemResourceEx(IntPtr data,uint length,IntPtr reserved,ref uint count);
    [DllImport("gdi32.dll")]static extern bool RemoveFontMemResourceEx(IntPtr handle);
    static readonly PrivateFontCollection bundled=new PrivateFontCollection();
    static readonly List<IntPtr> memory=new List<IntPtr>(),handles=new List<IntPtr>();
    static readonly FontFamily regular,semibold;
    static readonly FontStyle headingStyle;
    static ClientFonts(){
        regular=Installed("SF Pro Text","SF Pro","SF UI Text","San Francisco Text",
            "San Francisco","SF Pro Display","SF UI Display");
        if(regular!=null){
            semibold=Installed("SF Pro Text Semibold","SF Pro Semibold","SF Pro Display Semibold",
                "SF UI Text Semibold","San Francisco Text Semibold","San Francisco Semibold",
                "SF UI Display Semibold")??regular;
            headingStyle=semibold==regular&&regular.IsStyleAvailable(FontStyle.Bold)?FontStyle.Bold:FontStyle.Regular;
            return;
        }
        Register("Inter-Regular.ttf");Register("Inter-SemiBold.ttf");
        foreach(var family in bundled.Families){
            if(family.Name=="Inter")regular=family;
            else if(family.Name=="Inter SemiBold")semibold=family;
        }
        regular=regular??Installed("Inter","Segoe UI");
        semibold=semibold??Installed("Inter SemiBold","Segoe UI Semibold")??regular;
        AppDomain.CurrentDomain.ProcessExit+=(s,e)=>{
            bundled.Dispose();
            foreach(var handle in handles)RemoveFontMemResourceEx(handle);
            foreach(var data in memory)Marshal.FreeCoTaskMem(data);
        };
    }
    static FontFamily Installed(params string[] names){
        foreach(var name in names){try{return new FontFamily(name);}catch(ArgumentException){}}
        return null;
    }
    static void Register(string name){
        using(var stream=typeof(ClientFonts).Assembly.GetManifestResourceStream(name)){
            if(stream==null)return;
            using(var reader=new BinaryReader(stream)){
                byte[] bytes=reader.ReadBytes(checked((int)stream.Length));
                IntPtr data=Marshal.AllocCoTaskMem(bytes.Length);memory.Add(data);
                Marshal.Copy(bytes,0,data,bytes.Length);
                uint count=0;IntPtr handle=AddFontMemResourceEx(data,(uint)bytes.Length,IntPtr.Zero,ref count);
                if(handle!=IntPtr.Zero)handles.Add(handle);
                bundled.AddMemoryFont(data,bytes.Length);
            }
        }
    }
    internal static Font Body(float pt){return new Font(regular,pt,FontStyle.Regular,GraphicsUnit.Point);}
    internal static Font Heading(float size,GraphicsUnit unit=GraphicsUnit.Point){return new Font(semibold,size,headingStyle,unit);}
}
}
