using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    AnimatedProgress localBar;
    const string CopySucceeded="Скопировано без ошибок",CopyPartial="Скопировано с ошибками",CopyFailed="Ошибка копирования";
    TableLayoutPanel progressDetails;
    Label completionLabel;
    TableLayoutPanel completionPanel;
    Label lastCopy;
    ProgressReadout readout;
    CapsuleButton cancelWait;
    bool waitingForRestore,cancelRestoreWait;
    string idleCloseRequest;
    bool checkingApps;
    DateTime nextAppCheck;
    void CheckIdleApps(){
        if(busy||!Visible||!Connected||currentState!="Готово"||checkingApps||DateTime.UtcNow<nextAppCheck)return;
        nextAppCheck=DateTime.UtcNow.AddSeconds(4);checkingApps=true;
        var selection=new Settings{WaitForCodex=settings.WaitForCodex,IncludeCodex=settings.IncludeCodex,
            WorkFolders=settings.WorkFolders==null?null:settings.WorkFolders.ToList()};
        Task.Run(()=>{
            string request=null;
            try{request=Engine.CloseRequest(selection);}catch(Exception ex){Log(ex.Message);}
            Ui(()=>{checkingApps=false;idleCloseRequest=request;if(Visible)RenderLocal();});
        });
    }
    Button clientRecovery;
    StorageSpeedTile speedButton;
    readonly ToolTip dashboardHints=new ToolTip{AutoPopDelay=18000};
    BackupPolicy policy;
    bool Connected {get{return policy!=null&&storageRows[settings.StorageIndex].Available;}}
    void CheckStorage(){
        foreach(var row in storageRows)row.CheckAccess(()=>{
            if(row.Available&&row.Path!=settings.StoragePaths[row.Index]){
                settings.StoragePaths[row.Index]=row.Path;
                if(row.Index==settings.StorageIndex)settings.Share=row.Path;
            }
            if(Visible)RenderLocal();else RefreshStorage();
        });
    }
    void RefreshStorage(){
        bool ready=!busy&&!selectingSources;
        foreach(var row in storageRows){
            row.Enabled=ready;
            row.ShowStatus(row.Index==settings.StorageIndex&&!String.IsNullOrEmpty(settings.Share),dashboardHints);
        }
        backup.Enabled=ready&&Connected;
        if(!ready)((ActionTile)backup).HoverWhileDisabled(false);
        clientRecovery.Enabled=ready;
        speedButton.Enabled=ready&&Connected;
        RefreshTrayText();
    }
    async void ChooseRecovery(){
        if(busy||selectingSources)return;
        ((ActionTile)clientRecovery).Message="";dashboardHints.SetToolTip(clientRecovery,null);
        RestoreEntry entry=null;
        SetBusy(true);
        try{
            var source=new Settings{Share=settings.Share,ClientId=settings.ClientId,CodexHome=settings.CodexHome};
            PointInfo point;string kind,location;RestoreItems items;bool externalLinks;
            using(var dialog=new RestoreBrowser(source)){
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                point=dialog.Point;kind=dialog.Kind;items=dialog.Items;externalLinks=dialog.ExternalLinks;
                entry=new RestoreEntry{Computer=point.Computer,User=point.User,PointUtc=point.CreatedUtc,Source=point.SnapshotPath,Selection=dialog.SelectionText};
                location=dialog.OpenInCodex;
            }
            if(kind!="files"){await RestoreIntoCodex(source,point,kind,items,entry,location);return;}
            string target=ChooseFolderPath(true);if(target==null)return;
            BeginRestore();
            string restoredFolder=await Task.Run(()=>DirectStore.Recover(source,point,target,ignore=>{},System.Threading.CancellationToken.None,verifyOnly:false,externalLinks:externalLinks,allowSubfolder:true,report:ShowRestoreProgress));
            CompleteRestore("Файлы восстановлены");
            entry.Status=currentState;entry.Folder=restoredFolder;entry.VerifiedFiles=point.Files;
            dashboardHints.SetToolTip(clientRecovery,"Папка с восстановленными файлами:\r\n"+restoredFolder);
        }catch(Exception ex){
            if(entry!=null){entry.Status="Ошибка восстановления";entry.Problem=ex.Message;}
            currentState="Ошибка восстановления";lastError=ex.Message;
            ((ActionTile)clientRecovery).Message=ex.Message;
            dashboardHints.SetToolTip(clientRecovery,ex.Message);
            Log("Ошибка восстановления: "+ex);
            MessageBox.Show(this,ex.Message,"Восстановление");
        }finally{
            if(entry!=null){
                try{entry.Save();}catch(Exception ex){((ActionTile)clientRecovery).Message="Не удалось сохранить журнал";dashboardHints.SetToolTip(clientRecovery,ex.Message);Log("Журнал восстановления: "+ex.Message);}
            }
            restoreClock.Stop();restoreProgress=null;
            SetBusy(false);RenderLocal();
        }
    }
    static bool ShowExports(Settings settings,Form owner){
        bool imported=false;
        try{
            Directory.CreateDirectory(WindowsPath.Io(settings.ExportFolder));
            int count=Directory.GetFiles(WindowsPath.Io(settings.ExportFolder),"*.zip").Length;
            using(var dialog=new ClientDialog{Text="Экспорты ChatGPT",Size=new Size(590,238),StartPosition=FormStartPosition.CenterParent}){
                var label=new Label{Dock=DockStyle.Fill,Padding=new Padding(16),Text="Выберите скачанный ZIP или поместите его в папку экспортов.\r\n\r\n"+settings.ExportFolder+"\r\nZIP-файлов в папке: "+count};
                var open=new CapsuleButton{Text="Открыть папку экспортов",Dock=DockStyle.Bottom,Height=38};
                open.Click+=(a,b)=>OpenFolder(settings.ExportFolder);
                var import=new CapsuleButton{Text="Добавить скачанный ZIP…",Dock=DockStyle.Bottom,Height=38};
                import.Click+=async (a,b)=>{
                    using(var picker=new OpenFileDialog{Filter="Архив экспорта ChatGPT (*.zip)|*.zip",Multiselect=false}){
                        if(picker.ShowDialog(dialog)!=DialogResult.OK)return;
                        string source=picker.FileName;string dest=Path.Combine(settings.ExportFolder,Path.GetFileName(source));
                        if(String.Equals(source,dest,StringComparison.OrdinalIgnoreCase))return;
                        import.Enabled=false;
                        try{
                            await Task.Run(()=>{string part=dest+"."+Guid.NewGuid().ToString("N")+".importing";
                                try{File.Copy(WindowsPath.Io(source),WindowsPath.Io(part),false);File.Move(WindowsPath.Io(part),WindowsPath.Io(dest));}finally{if(File.Exists(WindowsPath.Io(part)))File.Delete(WindowsPath.Io(part));}});
                            imported=true;
                            if(!dialog.IsDisposed)label.Text="Добавлен "+Path.GetFileName(dest)+"\r\n\r\n"+settings.ExportFolder+"\r\nZIP-файлов в папке: "+Directory.GetFiles(WindowsPath.Io(settings.ExportFolder),"*.zip").Length;
                        }catch(Exception err){MessageBox.Show(err.Message,"Добавление экспорта");}
                        finally{if(!import.IsDisposed)import.Enabled=true;}
                    }
                };
                dialog.FormClosing+=(a,b)=>{if(!import.Enabled)b.Cancel=true;};
                dialog.Controls.Add(label);dialog.Controls.Add(import);dialog.Controls.Add(open);dialog.ShowDialog(owner);
            }
        }catch(Exception e){MessageBox.Show(owner,e.Message);}
        return imported;
    }

    sealed class DividerLine:Panel{}
    sealed class ProgressReadout:Control {
        string stage="",detail="";
        Color stageColor;
        readonly Timer pulse=new Timer{Interval=80};
        readonly ToolTip fullStatus=new ToolTip();
        bool highlighted;
        public ProgressReadout(){
            SetStyle(ControlStyles.UserPaint|ControlStyles.Opaque|ControlStyles.AllPaintingInWmPaint|
                ControlStyles.OptimizedDoubleBuffer|ControlStyles.ResizeRedraw,true);
            Dock=DockStyle.Fill;Margin=new Padding(5,0,0,0);TabStop=false;
            AccessibleRole=AccessibleRole.StaticText;
            pulse.Tick+=(s,e)=>Invalidate();
        }
        protected override void OnVisibleChanged(EventArgs e){base.OnVisibleChanged(e);if(pulse!=null)pulse.Enabled=Visible&&highlighted;}
        protected override void Dispose(bool disposing){if(disposing){pulse.Dispose();fullStatus.Dispose();}base.Dispose(disposing);}
        internal void SetStatus(string nextStage,string nextDetail,Color color,bool highlight=false){
            if(stage==nextStage&&detail==nextDetail&&stageColor==color&&highlighted==highlight)return;
            highlighted=highlight;pulse.Enabled=Visible&&highlighted;
            if(stage!=nextStage)fullStatus.SetToolTip(this,nextStage);
            stage=nextStage;detail=nextDetail;stageColor=color;
            AccessibleName=stage;AccessibleDescription=detail;Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e){
            var g=e.Graphics;
            PaintBackdrop(this,g);
            if(Width<1||Height<1)return;
            var flags=DrawFlags|TextFormatFlags.WordBreak|TextFormatFlags.EndEllipsis;
            var available=new Size(Width,Int32.MaxValue);
            int heading=TextRenderer.MeasureText(g,stage,Font,available,flags).Height;
            int lines=detail.Length==0?0:TextRenderer.MeasureText(g,detail,Font,available,flags).Height;
            heading=Math.Min(heading,Math.Max(Font.Height,Height-lines));
            int y=Math.Max(0,(Height-heading-lines)/2);
            if(highlighted){
                var area=new Rectangle(0,Math.Max(0,y-10),Width,Math.Min(Height,heading+20));
                using(var shape=new GraphicsPath()){
                    shape.AddEllipse(area);
                    using(var glow=new PathGradientBrush(shape)){
                        int alpha=48+(int)(16*Math.Sin(Environment.TickCount/520d));
                        glow.CenterColor=Color.FromArgb(alpha,Slate.Dark?Color.Gold:Color.DarkOrange);
                        glow.SurroundColors=new[]{Color.Transparent};g.FillPath(glow,shape);
                    }
                }
            }
            TextRenderer.DrawText(g,stage,Font,new Rectangle(0,y,Width,Math.Min(Height,heading)),stageColor,flags);
            y+=heading;
            if(lines>0&&y<Height)TextRenderer.DrawText(g,detail,Font,new Rectangle(0,y,Width,Math.Min(Height-y,lines)),Muted,flags);
        }
    }
    static Panel Divider(){
        return new DividerLine{Dock=DockStyle.Bottom,Height=1,Margin=new Padding(0,0,0,2),BackColor=Edge};
    }
    DashboardCard BuildStorageCard(){
        var card=new DashboardCard{Margin=new Padding(0,0,7,7)};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Color.Transparent,ColumnCount=1,RowCount=6,Margin=Padding.Empty};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,30));
        for(int i=0;i<3;i++)layout.RowStyles.Add(new RowStyle(SizeType.Percent,100f/3));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,2));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,61));
        card.Controls.Add(layout);
        layout.Controls.Add(CardHeading("Хранилище","\uEDA2"),0,0);
        InitializeStorageRows(layout);
        layout.Controls.Add(Divider(),0,4);
        speedButton=new StorageSpeedTile{Margin=Padding.Empty,Dock=DockStyle.Fill};
        speedButton.Click+=(s,e)=>MeasureSpeed();layout.Controls.Add(speedButton,0,5);
        return card;
    }
    DashboardCard BuildProgressCard(){
        var card=new DashboardCard{Margin=new Padding(7,0,0,7)};
        var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Color.Transparent,ColumnCount=1,RowCount=2};
        layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        layout.RowStyles.Add(new RowStyle(SizeType.Absolute,30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        transferHeading=CardHeading("Копирование","\uE9D9");layout.Controls.Add(transferHeading,0,0);
        var body=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Color.Transparent};
        layout.Controls.Add(body,0,1);
        var grid=progressDetails=new TableLayoutPanel{Dock=DockStyle.Fill,Margin=Padding.Empty,BackColor=Color.Transparent,ColumnCount=2,RowCount=3};
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,42));grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,58));
        grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));grid.RowStyles.Add(new RowStyle(SizeType.Absolute,4));grid.RowStyles.Add(new RowStyle(SizeType.Absolute,32));
        localBar=new AnimatedProgress{Dock=DockStyle.Fill,Margin=Padding.Empty,DialVisual=true,AccessibleName="Ход копирования"};
        grid.Controls.Add(localBar,0,0);
        readout=new ProgressReadout();grid.Controls.Add(readout,1,0);
        var line=Divider();grid.Controls.Add(line,0,1);grid.SetColumnSpan(line,2);
        lastCopy=Caption("",Font);lastCopy.ForeColor=Muted;
        cancelWait=new CapsuleButton{Text="Отменить ожидание",Dock=DockStyle.Left,Width=180,Visible=false,Margin=Padding.Empty};
        var footer=new Panel{Dock=DockStyle.Fill,BackColor=Color.Transparent,Margin=Padding.Empty};
        footer.Controls.Add(lastCopy);footer.Controls.Add(cancelWait);grid.Controls.Add(footer,0,2);grid.SetColumnSpan(footer,2);
        cancelWait.Click+=(s,e)=>{
            if(waitingForRestore)cancelRestoreWait=true;
            else if(!busy&&retryPending){
                if(scheduledWait!=null&&!ChangeCalendar(c=>c.LastSlot=scheduledWait,false))return;
                scheduledWait=null;retryPending=false;currentState="Готово";lastError="";RenderLocal();
            }
        };
        completionLabel=Caption("",CardFont);
        completionLabel.UseMnemonic=false;
        completionLabel.TextAlign=ContentAlignment.MiddleCenter;
        completionPanel=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Color.Transparent,Margin=Padding.Empty,ColumnCount=1,RowCount=2,Visible=false};
        completionPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
        completionPanel.RowStyles.Add(new RowStyle(SizeType.Percent,100));
        completionPanel.RowStyles.Add(new RowStyle(SizeType.Absolute,36));
        var journal=new CapsuleButton{Text="Журнал копирования…",Anchor=AnchorStyles.None,Height=30,Width=178};
        journal.Click+=(s,e)=>ShowRestoreJournal(this,true);
        completionPanel.Controls.Add(completionLabel,0,0);completionPanel.Controls.Add(journal,0,1);
        body.Controls.Add(grid);body.Controls.Add(completionPanel);
        card.Controls.Add(layout);
        return card;
    }

    BlueSurface dashboardPage;
    ClientCaption clientCaption;
    ThemeFade themeFade;

    [DllImport("user32.dll")] static extern bool ReleaseCapture();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr hwnd,int message,IntPtr wParam,IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr GetSystemMenu(IntPtr hwnd,bool reset);
    [DllImport("user32.dll")] static extern uint EnableMenuItem(IntPtr menu,uint command,uint flags);
    [DllImport("user32.dll")] static extern int TrackPopupMenu(IntPtr menu,uint flags,int x,int y,int reserved,IntPtr hwnd,IntPtr area);
    protected override CreateParams CreateParams{
        get{var p=base.CreateParams;p.Style|=0x00080000|0x00020000;return p;} // System menu and taskbar minimize.
    }
    void CaptionMenu(Point screen){
        var menu=GetSystemMenu(Handle,false);if(menu==IntPtr.Zero)return;
        foreach(uint command in new uint[]{0xf000,0xf030,0xf120})EnableMenuItem(menu,command,1);
        int cmd=TrackPopupMenu(menu,0x102,screen.X,screen.Y,0,Handle,IntPtr.Zero);
        if(cmd!=0)SendMessage(Handle,0x112,(IntPtr)cmd,IntPtr.Zero);
    }
    protected override bool ProcessCmdKey(ref Message msg,Keys keyData){
        if(keyData==(Keys.Alt|Keys.Space)&&clientCaption!=null){CaptionMenu(PointToScreen(new Point(0,clientCaption.Bottom)));return true;}
        return base.ProcessCmdKey(ref msg,keyData);
    }

    sealed class ClientCaption:Panel {
        readonly MainForm form;
        sealed class Key:Button {
            readonly int index;
            bool over;
            internal Key(int i,string title){
                index=i;AccessibleName=title;TabStop=false;Dock=DockStyle.Right;Width=46;
                FlatStyle=FlatStyle.Flat;FlatAppearance.BorderSize=0;Enabled=i!=1;
                SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.Opaque,true);
            }
            protected override void OnMouseEnter(EventArgs e){over=true;Invalidate();base.OnMouseEnter(e);}
            protected override void OnMouseLeave(EventArgs e){over=false;Invalidate();base.OnMouseLeave(e);}
            protected override void OnPaint(PaintEventArgs e){
                bool hot=Enabled&&over;
                e.Graphics.Clear(hot?(index==2?Color.FromArgb(196,43,28):Slate.Rule):Slate.ShellLight);
                int x=Width/2,y=Height/2,n=Math.Max(4,Px(e.Graphics,5));
                using(var p=new Pen(!Enabled?Blend(Slate.ShellLight,Ice,.3f):hot&&index==2?Color.White:Ice)){
                    if(index==0)e.Graphics.DrawLine(p,x-n,y,x+n,y);
                    else if(index==1)e.Graphics.DrawRectangle(p,x-n,y-n,2*n,2*n);
                    else {e.Graphics.DrawLine(p,x-n,y-n,x+n,y+n);e.Graphics.DrawLine(p,x+n,y-n,x-n,y+n);}
                }
            }
        }
        internal ClientCaption(MainForm form){
            this.form=form;Dock=DockStyle.Top;Height=26;DoubleBuffered=true;Name="clientCaption";
            var minimize=new Key(0,"Свернуть");minimize.Click+=(s,e)=>form.WindowState=FormWindowState.Minimized;
            var close=new Key(2,"Закрыть");close.Click+=(s,e)=>form.Close();
            Controls.Add(minimize);Controls.Add(new Key(1,"Развернуть"));Controls.Add(close);
        }
        protected override void OnPaintBackground(PaintEventArgs e){e.Graphics.Clear(Slate.ShellLight);}
        protected override void OnPaint(PaintEventArgs e){
            int pad=Px(e.Graphics,4),icon=Px(e.Graphics,16);
            if(form.Icon!=null)e.Graphics.DrawIcon(form.Icon,new Rectangle(pad,(Height-icon)/2,icon,icon));
            int left=icon+pad*2;
            TextRenderer.DrawText(e.Graphics,form.Text,SystemFonts.CaptionFont,new Rectangle(left,0,Math.Max(1,Width-left),Height),
                Ice,TextFormatFlags.NoPadding|TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine);
        }
        protected override void OnMouseDown(MouseEventArgs e){
            base.OnMouseDown(e);
            if(e.Button==MouseButtons.Left){ReleaseCapture();SendMessage(form.Handle,0xA1,(IntPtr)2,IntPtr.Zero);}
            if(e.Button==MouseButtons.Right)form.CaptionMenu(PointToScreen(e.Location));
        }
    }

    sealed class ThemeFade:Control {
        readonly Timer frames=new Timer{Interval=15};
        readonly Bitmap before,after;
        readonly ImageAttributes alpha=new ImageAttributes();
        readonly ColorMatrix matrix=new ColorMatrix();
        readonly double start;
        internal static Bitmap CapturePage(Control page){
            var picture=new Bitmap(page.Width,page.Height);
            try{page.DrawToBitmap(picture,new Rectangle(Point.Empty,page.Size));return picture;}
            catch{picture.Dispose();throw;}
        }
        internal ThemeFade(Control page,Bitmap before,Bitmap after){
            this.before=before;this.after=after;Bounds=page.Bounds;TabStop=false;
            SetStyle(ControlStyles.Opaque|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer|ControlStyles.UserPaint,true);
            page.Parent.Controls.Add(this);BringToFront();start=AnimatedProgress.AnimationSeconds;
            frames.Tick+=(s,e)=>{if(AnimatedProgress.AnimationSeconds-start>=.20)Dispose();else Invalidate();};
            frames.Start();
        }
        protected override void WndProc(ref Message m){
            if(m.Msg==0x84){m.Result=(IntPtr)(-1);return;}base.WndProc(ref m);
        }
        protected override void OnPaint(PaintEventArgs e){
            double t=Math.Max(0,Math.Min(1,(AnimatedProgress.AnimationSeconds-start)/.20));
            e.Graphics.DrawImageUnscaled(after,0,0);
            matrix.Matrix33=(float)(1-t*t*(3-2*t));alpha.SetColorMatrix(matrix);
            e.Graphics.DrawImage(before,ClientRectangle,0,0,before.Width,before.Height,GraphicsUnit.Pixel,alpha);
        }
        protected override void Dispose(bool disposing){
            if(disposing&&!IsDisposed){frames.Dispose();before.Dispose();after.Dispose();alpha.Dispose();}base.Dispose(disposing);
        }
    }
    void EndThemeFade(){if(themeFade!=null&&!themeFade.IsDisposed)themeFade.Dispose();themeFade=null;}

    void BuildClientWindow(bool hidden,bool previewMode) {
        policy=settings.Scheme??new BackupPolicy{Hours=Math.Max(1,Math.Min(720,settings.IntervalHours))};
        settings.Scheme=policy;
        Text=Program.DisplayName;
        SuspendLayout();
        AutoScaleDimensions=new SizeF(96,96);AutoScaleMode=AutoScaleMode.Dpi;
        FormBorderStyle=FormBorderStyle.None;MaximizeBox=false;
        SizeGripStyle=SizeGripStyle.Hide;Size=new Size(870,535);
        var body=new TableLayoutPanel{Dock=DockStyle.Fill,BackColor=Color.Transparent,ColumnCount=2,RowCount=2};
        body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,49));body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,51));
        body.RowStyles.Add(new RowStyle(SizeType.Percent,70));body.RowStyles.Add(new RowStyle(SizeType.Percent,30));
        body.Controls.Add(BuildStorageCard(),0,0);
        body.Controls.Add(BuildProgressCard(),1,0);
        backup=new ActionTile("Создать копию","Codex","\uE898"){Primary=true,Margin=new Padding(0,7,7,0)};
        backup.Click+=(s,e)=>StartBackup();
        clientRecovery=new ActionTile("Восстановить","Выбрать резервную копию по дате","\uE777"){Margin=new Padding(7,7,0,0)};
        clientRecovery.Click+=(s,e)=>ChooseRecovery();
        body.Controls.Add(backup,0,1);body.Controls.Add(clientRecovery,1,1);
        // Windows sends mouse movement over a disabled child to its parent.
        body.MouseMove+=(s,e)=>((ActionTile)backup).HoverWhileDisabled(!busy&&!selectingSources&&backup.Bounds.Contains(e.Location));
        body.MouseLeave+=(s,e)=>((ActionTile)backup).HoverWhileDisabled(false);
        var workspace=new Panel{BackColor=Color.Transparent};workspace.Controls.Add(body);
        var page=dashboardPage=Page(workspace);page.Dock=DockStyle.Fill;page.Padding=new Padding(21,8,21,15);
        var header=new Panel{Dock=DockStyle.Top,Height=38,BackColor=Color.Transparent};
        var title=Caption(Program.DisplayName,SectionFont);
        var theme=new GlassThemeButton(ChangeTheme,settings.TransparencyPercent,
            percent=>Opacity=1-percent/100d,SaveTransparency){Dock=DockStyle.Right,Width=64};
        dashboardHints.SetToolTip(theme,"Сменить тему · Правый щелчок — прозрачность");
        header.Controls.Add(title);BuildCalendar(workspace,header);header.Controls.Add(theme);
        page.Controls.Add(header);Controls.Add(page);
        clientCaption=new ClientCaption(this);Controls.Add(clientCaption);
        Opacity=1-settings.TransparencyPercent/100d;
        ResumeLayout(true);
        Disposed+=(s,e)=>dashboardHints.Dispose();
        tray=new NotifyIcon {Text=Program.DisplayName};
        backupIcon=new BackupIconAnimation(this,tray);
        var menu=new SoftTrayMenu();
        menu.Items.Add("Открыть",null,(a,b)=>ShowMain());
        var sourcesItem=menu.Items.Add("Что копировать…",null,(a,b)=>EditWorkFolders());
        var copyItem=menu.Items.Add("Создать резервную копию",null,(a,b)=>StartBackup());
        var recoverItem=menu.Items.Add("Восстановить…",null,(a,b)=>ChooseRecovery());
        var chatGptItem=menu.Items.Add("Перенести чаты из ChatGPT…",null,(a,b)=>TransferChatGpt());
        menu.Items.Add("Журнал восстановления…",null,(a,b)=>ShowRestoreJournal(this));
        menu.Items.Add("Журнал копирования…",null,(a,b)=>ShowRestoreJournal(this,true));
        var trayTheme=menu.Items.Add("Сменить тему",null,(a,b)=>ChangeTheme(!Slate.Dark));
        updateItem=menu.Items.Add("Обновление",null,(a,b)=>CheckRelease(true));
        var problemItem=menu.Items.Add("Сообщить о проблеме…",null,(a,b)=>ReportProblem());
        tray.MouseMove+=(a,b)=>{if(!menu.Visible)OnTrayHover();};
        var exitItem=menu.Items.Add("Выход",null,(a,b)=>{if(busy)return;exit=true;Close();});
        menu.Opening+=(s,e)=>{
            CloseUpdateHint();
            bool ready=!busy&&!selectingSources&&OwnedForms.Length==0;
            sourcesItem.Enabled=exitItem.Enabled=ready;
            trayTheme.Enabled=OwnedForms.Length==0;
            problemItem.Enabled=OwnedForms.Length==0;
            chatGptItem.Enabled=ready;
            RefreshUpdateItem();
            copyItem.Enabled=ready&&Connected;recoverItem.Enabled=ready;
        };
        tray.ContextMenuStrip=menu;tray.DoubleClick+=(a,b)=>ShowMain();
        tray.Visible=!previewMode;
        Disposed+=(s,e)=>{CloseUpdateHint();menu.Dispose();};
        FormClosing+=(a,b)=>{if(!exit && b.CloseReason==CloseReason.UserClosing){b.Cancel=true;Hide();}else{timer.Stop();tray.Dispose();}};
        RenderLocal();
        Shown+=(a,b)=>{if(previewMode)return;if(hidden)Hide();UpdateDetail();Tick();};
    }

    int SaveTransparency(int percent){
        int previous=settings.TransparencyPercent;
        if(previous==percent)return percent;
        settings.TransparencyPercent=percent;
        try{settings.Save();return percent;}
        catch(Exception e){
            settings.TransparencyPercent=previous;
            Opacity=1-previous/100d;
            MessageBox.Show(this,e.Message,"Не удалось сохранить прозрачность");
            return previous;
        }
    }
    void ChangeTheme(bool dark){
        if(Slate.Dark==dark)return;
        EndThemeFade();
        bool animate=Visible&&WindowState!=FormWindowState.Minimized&&!calendarMotion.Enabled&&!SystemInformation.HighContrast
            &&SystemInformation.IsMenuAnimationEnabled&&dashboardPage.Width>0&&dashboardPage.Height>0;
        Bitmap prior=animate?ThemeFade.CapturePage(dashboardPage):null;
        try{
            SuspendLayout();dashboardPage.SuspendLayout();
            try{
                Slate.Dark=dark;backupIcon.RefreshTheme();
                ((SoftTrayMenu)tray.ContextMenuStrip).SyncTheme();
                RecolorDashboard(this);
                lastCopy.ForeColor=Muted;
                ThemeCaption(Handle,true);scheduleTime.BackColor=Slate.Face;scheduleTime.ForeColor=Slate.Ink;
                RenderLocal();
            }finally{dashboardPage.ResumeLayout(true);ResumeLayout(true);}
            if(prior!=null){
                var after=ThemeFade.CapturePage(dashboardPage);
                themeFade=new ThemeFade(dashboardPage,prior,after);prior=null;
            }
            Invalidate(true);
        }finally{if(prior!=null)prior.Dispose();}
    }
    static void RecolorDashboard(Control c){
        var theme=c as GlassThemeButton;
        if(theme!=null){theme.SyncTheme();return;}
        if(c is Form||c is BlueSurface||c is DashboardCard||c is CapsuleButton)c.BackColor=Navy;
        if(c is Form||c is Label||c is CapsuleButton)c.ForeColor=Ice;
        if(c is DividerLine)c.BackColor=Edge;
        foreach(Control child in c.Controls)RecolorDashboard(child);
    }

    volatile RestoreProgress restoreProgress;
    Label transferHeading;
    string completedRestoreStatus,completedRestoreHint;
    readonly System.Diagnostics.Stopwatch restoreClock=new System.Diagnostics.Stopwatch();
    void BeginRestore(){
        currentState="Восстановление";completedRestoreStatus=null;completedRestoreHint=null;lastError="";
        restoreClock.Restart();
        ShowRestoreProgress(new RestoreProgress{Phase="Открываем резервную копию"});
        RenderLocal();
    }
    void ShowRestoreProgress(RestoreProgress update){restoreProgress=update;}
    void CompleteRestore(string status){
        restoreProgress=null;
        completedRestoreStatus=currentState=status;
        RenderLocal();
    }
    async void MeasureSpeed(){
        if(busy||selectingSources||String.IsNullOrWhiteSpace(settings.Share))return;
        string root=settings.Share;bool acceptingSamples=true;SetBusy(true);
        speedButton.Begin();dashboardHints.SetToolTip(speedButton,null);
        try{
            var speeds=await Task.Run(()=>DirectStore.TestSpeed(root,(stage,fraction,rate)=>
                Ui(()=>{if(acceptingSamples)speedButton.Sample(stage,fraction,rate);})));
            acceptingSamples=false;
            speedButton.Complete(speeds);
            dashboardHints.SetToolTip(speedButton,settings.StorageIndex==1&&StorageLocation.Kind(root)==0?
                "Скорость работы с папкой на ПК. Нажмите, чтобы повторить замер.":"Нажмите, чтобы повторить замер");
        }catch(Exception ex){
            acceptingSamples=false;
            speedButton.Fail(ex.Message);
            dashboardHints.SetToolTip(speedButton,ex.Message);
        }finally{SetBusy(false);RenderLocal();}
    }
    void RenderLocal() {
        RefreshStorage();
        var p=transferProgress;
        bool restoreView=waitingForRestore||currentState=="Восстановление"||currentState=="Ошибка восстановления"||currentState==completedRestoreStatus;
        transferHeading.Text=restoreView?"Восстановление":"Копирование";
        localBar.AccessibleName=restoreView?"Ход восстановления":"Ход копирования";
        string last=settings.LastSuccessUtc==DateTime.MinValue?"ещё не создана":settings.LastSuccessUtc.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        lastCopy.Text="Последняя копия: "+last;
        bool finished=p==null&&(currentState==CopySucceeded||currentState==CopyPartial||currentState==CopyFailed);
        bool pending=p==null&&(waitingForRestore||(retryPending&&currentState.StartsWith("Закройте ",StringComparison.Ordinal)));
        cancelWait.Visible=pending;cancelWait.Enabled=waitingForRestore||!busy;lastCopy.Visible=!pending;
        if(finished){
            localBar.Running=false;localBar.Indeterminate=false;
            completionLabel.ForeColor=currentState==CopySucceeded?Success:Warning;
            var hint=currentState==CopySucceeded?lastCopy.Text:lastError;
            string message=currentState;
            if(currentState!=CopySucceeded&&!String.IsNullOrWhiteSpace(hint)){
                var lines=hint.Replace(@"\\?\UNC\",@"\\").Replace(@"\\?\","")
                    .Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                message+=Environment.NewLine+Environment.NewLine+String.Join(Environment.NewLine,lines.Take(2));
            }
            if(completionLabel.Text!=message)completionLabel.Text=message;
            if(dashboardHints.GetToolTip(completionLabel)!=hint){
                dashboardHints.SetToolTip(completionLabel,hint);
                completionLabel.AccessibleDescription=hint;
            }
        }
        progressDetails.Visible=!finished;
        completionPanel.Visible=finished;
        if(finished)return;
        string prompt=pending?currentState:(p==null&&!busy&&Connected&&currentState=="Готово"?idleCloseRequest:null);
        if(prompt!=null){
            localBar.Indeterminate=false;localBar.Running=false;localBar.Value=0;
            string hint=waitingForRestore?"Восстановление продолжится автоматически.":
                pending?("Повтор через "+Math.Max(1,(int)Math.Ceiling((nextTry-DateTime.UtcNow).TotalSeconds))+" с"):
                "Перед копированием выбранных данных";
            readout.SetStatus(prompt,hint,Slate.Dark?Color.FromArgb(255,213,124):Color.FromArgb(143,62,18),true);
            return;
        }
        var recovery=restoreProgress;
        if(currentState=="Восстановление"&&recovery!=null){
            localBar.Running=true;localBar.Indeterminate=recovery.Percent<0;localBar.Value=Math.Max(0,Math.Min(99,recovery.Percent));
            string detail=recovery.Detail??(recovery.Total>=0?"Файлы: "+recovery.Files+" из "+recovery.Total:
                recovery.Files>=0?"Проверено объектов: "+recovery.Files:"");
            if(recovery.Written>=0)detail+="\r\nЗаписано "+Volume(recovery.Written);
            else detail+=(detail.Length==0?"":"\r\n")+"Время: "+restoreClock.Elapsed.ToString(@"hh\:mm\:ss");
            readout.SetStatus(recovery.Phase,detail,Ice);
            return;
        }
        bool copying=p!=null&&p.Phase=="Копирование";
        bool active=p!=null;
        bool measurable=active&&(copying||p.VerifyingFiles)&&(p.TotalBytes>0||p.TotalFiles>0);
        bool recovered=completedRestoreStatus==currentState;
        int percent=recovered?100:0;
        if(measurable)percent=(int)Math.Min(100,p.TotalBytes>0?100d*p.WrittenBytes/p.TotalBytes:100d*p.WrittenFiles/p.TotalFiles);
        localBar.Indeterminate=active&&!measurable;
        localBar.Running=active;localBar.Value=percent;
        string stage=p!=null?p.Phase:currentState=="Готово"?"Готово к копированию":currentState;
        Color color=recovered?Success:
            currentState.StartsWith("Ошибка")?Warning:Ice;
        string details=active?p.Detail??"":recovered?(completedRestoreHint??""):"";
        if(copying&&measurable)details=String.Format("Скопировано {0}\r\nОсталось {1}",Volume(p.WrittenBytes),Volume(Math.Max(0,p.TotalBytes-p.WrittenBytes)));
        else if(active){
            if(p.VerifyingFiles)details=String.Format("Файлы: {0} из {1} · {2} из {3}",p.WrittenFiles,p.TotalFiles,Volume(p.WrittenBytes),Volume(p.TotalBytes));
            details+=(details.Length==0?"":"\r\n")+"Время: "+backupClock.Elapsed.ToString(@"hh\:mm\:ss");
        }
        if(p!=null&&!String.IsNullOrWhiteSpace(settings.BackupSelectionTitle))stage+=Environment.NewLine+settings.BackupSelectionTitle;
        readout.SetStatus(stage,details,color);
    }
}
}
