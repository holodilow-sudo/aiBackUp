using System;
using System.Drawing;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace AIBackup {
internal sealed class TrayUpdateHint : Form {
    [StructLayout(LayoutKind.Sequential)]
    struct IconIdentifier {
        public int Size;
        public IntPtr Window;
        public int Id;
        public Guid GuidItem;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct NativeRect { public int Left,Top,Right,Bottom; }
    [DllImport("shell32.dll")]
    static extern int Shell_NotifyIconGetRect(ref IconIdentifier icon,out NativeRect rect);

    readonly Timer expiry=new Timer{Interval=20000};
    readonly Action update;
    protected override bool ShowWithoutActivation {get{return true;}}
    protected override CreateParams CreateParams {
        get {
            var cp=base.CreateParams;
            cp.ExStyle|=0x08000000|0x80; // WS_EX_NOACTIVATE | WS_EX_TOOLWINDOW
            cp.ClassStyle|=0x20000; // CS_DROPSHADOW
            return cp;
        }
    }

    internal TrayUpdateHint(string version,Action updateAction) {
        update=updateAction;
        FormBorderStyle=FormBorderStyle.None;
        ShowInTaskbar=false;
        TopMost=true;
        StartPosition=FormStartPosition.Manual;
        BackColor=Color.FromArgb(43,39,39);
        ForeColor=Color.WhiteSmoke;
        Font=SystemFonts.MessageBoxFont;
        AutoScaleMode=AutoScaleMode.None;
        var line=new FlowLayoutPanel{AutoSize=true,WrapContents=false,Margin=Padding.Empty,
            Padding=new Padding(8,5,8,5),BackColor=BackColor};
        var message=new Label{AutoSize=true,Text="Ai BackUp · Доступна версия "+version+" ·",
            ForeColor=ForeColor,Margin=new Padding(0,0,4,0)};
        var action=new LinkLabel{AutoSize=true,Text="Обновить",LinkColor=Color.White,ActiveLinkColor=Color.White,
            VisitedLinkColor=Color.White,Margin=Padding.Empty,LinkBehavior=LinkBehavior.AlwaysUnderline,
            AccessibleName="Обновить Ai BackUp"};
        line.Controls.Add(message);
        line.Controls.Add(action);
        Controls.Add(line);
        ClientSize=line.GetPreferredSize(Size.Empty);
        action.LinkClicked+=(s,e)=>Choose();
        message.Cursor=Cursors.Hand;message.Click+=(s,e)=>Choose();
        line.Click+=(s,e)=>Choose();
        expiry.Tick+=(s,e)=>{if(!Bounds.Contains(Cursor.Position))Close();};
        Shown+=(s,e)=>expiry.Start();
    }
    void Choose(){Close();update();}
    protected override void Dispose(bool disposing){if(disposing)expiry.Dispose();base.Dispose(disposing);}

    // WinForms on .NET Framework keeps the HWND and ID for its NotifyIcon private.
    // The shell returns the overflow chevron's bounds when the icon is hidden.
    internal static Rectangle IconBounds(NotifyIcon tray) {
        const BindingFlags flags=BindingFlags.Instance|BindingFlags.NonPublic;
        var handleField=typeof(NotifyIcon).GetField("window",flags);
        var idField=typeof(NotifyIcon).GetField("id",flags);
        var window=handleField==null?null:handleField.GetValue(tray) as NativeWindow;
        if(window!=null&&window.Handle!=IntPtr.Zero&&idField!=null){
            var key=new IconIdentifier{Size=Marshal.SizeOf(typeof(IconIdentifier)),Window=window.Handle,Id=(int)idField.GetValue(tray)};
            NativeRect r;
            if(Shell_NotifyIconGetRect(ref key,out r)>=0&&r.Right>r.Left&&r.Bottom>r.Top)
                return Rectangle.FromLTRB(r.Left,r.Top,r.Right,r.Bottom);
        }
        var work=Screen.PrimaryScreen.WorkingArea;
        return new Rectangle(work.Right-30,work.Bottom-1,1,1);
    }
    internal void Present(Rectangle icon) {
        var work=Screen.FromRectangle(icon).WorkingArea;
        int x=icon.Left+(icon.Width-Width)/2;
        int y=icon.Top-Height-4;
        if(y<work.Top)y=icon.Bottom+4;
        Location=new Point(Math.Max(work.Left,Math.Min(x,work.Right-Width)),Math.Max(work.Top,Math.Min(y,work.Bottom-Height)));
        Show();
    }
}
}
