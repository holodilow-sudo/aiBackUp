using System;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
internal static class StorageLocation {
    [DllImport("mpr.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int WNetGetConnectionW(string drive,StringBuilder remote,ref int length);

    static readonly Regex DavServer=new Regex(@"^[a-z0-9.-]+@SSL(?:@[1-9][0-9]{0,4})?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    internal static int Kind(string path){
        if(String.IsNullOrEmpty(path)||!path.StartsWith(@"\\"))return 0;
        var parts=path.Substring(2).Split('\\');
        if(parts.Length<2||!DavServer.IsMatch(parts[0])||!String.Equals(parts[1],"DavWWWRoot",StringComparison.OrdinalIgnoreCase))return 2;
        var host=parts[0].Split('@');
        if(Uri.CheckHostName(host[0])==UriHostNameType.Unknown||host.Length>2&&Int32.Parse(host[2])>65535)return 2;
        return 1;
    }
    internal static string Destination(string text,int index){
        string value=(text??"").Trim();
        if(index==1&&value.StartsWith("https://",StringComparison.OrdinalIgnoreCase)){
            Uri url;
            if(!Uri.TryCreate(value,UriKind.Absolute,out url)||url.UserInfo.Length!=0||url.Query.Length!=0||url.Fragment.Length!=0||
                (url.HostNameType!=UriHostNameType.Dns&&url.HostNameType!=UriHostNameType.IPv4))
                throw new ArgumentException("Введите HTTPS-адрес папки WebDAV. Логин и пароль вводятся отдельно.");
            string tail=Uri.UnescapeDataString(url.AbsolutePath).Trim('/').Replace('/','\\');
            value=@"\\"+url.IdnHost+"@SSL"+(url.IsDefaultPort?"":"@"+url.Port)+@"\DavWWWRoot"+(tail.Length>0?"\\"+tail:"");
        }
        string path=Normalize(value);
        int kind=Kind(path);
        if(index!=kind&&!(index==1&&kind==0))
            throw new ArgumentException(index==0?"Выберите папку на локальном диске.":index==2?
                @"Введите сетевой путь вида \\сервер\папка.":"Укажите HTTPS-адрес WebDAV или локальную папку облачной синхронизации.");
        return path;
    }
    internal static string Display(string path){
        if(Kind(path)!=1)return path;
        var pieces=path.Substring(2).Split('\\');
        var host=pieces[0].Split('@');
        return new UriBuilder("https",host[0],host.Length==3?Int32.Parse(host[2]):-1,String.Join("/",pieces,2,pieces.Length-2)).Uri.AbsoluteUri;
    }
    internal static string Normalize(string value) {
        string path=(value??"").Trim();
        if(path.Length>=2&&path[0]=='"'&&path[path.Length-1]=='"')path=path.Substring(1,path.Length-2);
        path=path.Replace('/','\\');
        if(path.Length>=3 && Char.IsLetter(path[0]) && path[1]==':' && path[2]=='\\'){
            if(new DriveInfo(path.Substring(0,1)).DriveType!=DriveType.Network)return Path.GetFullPath(path);
            int length=512;
            var remote=new StringBuilder(length);
            int error=WNetGetConnectionW(path.Substring(0,2),remote,ref length);
            if(error==234){remote=new StringBuilder(length);error=WNetGetConnectionW(path.Substring(0,2),remote,ref length);}
            if(error==0)path=remote.ToString().TrimEnd('\\')+path.Substring(2);
        }
        if(!path.StartsWith(@"\\"))
            throw new ArgumentException(@"Введите полный путь к локальной или сетевой папке, например \\server\backup.");
        path=path.TrimEnd('\\');
        if(path.Length<3)throw new ArgumentException("Укажите имя NAS и общую папку.");
        var parts=path.Substring(2).Split('\\');
        if(parts.Length<2 || (parts[0].Contains("@")&&Kind(path)!=1) || parts[0].Contains(" "))
            throw new ArgumentException("Укажите имя NAS и общую папку.");
        foreach(string part in parts){
            if(String.IsNullOrWhiteSpace(part)||part.EndsWith(".")||part.EndsWith(" ")||
                part.IndexOfAny(Path.GetInvalidFileNameChars())>=0)
                throw new ArgumentException("Проверьте имена папок в сетевом пути.");
        }
        return path;
    }

    internal static string Server(string path){
        return Normalize(path).Substring(2).Split('\\')[0];
    }
}

public sealed partial class MainForm {
    void ApplyStoragePath(string path,int index,bool verified){
        bool changed=index!=settings.StorageIndex||!String.Equals(settings.Share,path,StringComparison.OrdinalIgnoreCase);
        if(changed){
            string oldPath=settings.Share,oldChoice=settings.StoragePaths[index];int oldIndex=settings.StorageIndex;
            DateTime oldSuccess=settings.LastSuccessUtc;
            settings.StoragePaths[index]=path;settings.StorageIndex=index;
            settings.Share=path;settings.LastSuccessUtc=DateTime.MinValue;
            try{settings.Save();}
            catch{settings.StoragePaths[index]=oldChoice;settings.StorageIndex=oldIndex;settings.Share=oldPath;settings.LastSuccessUtc=oldSuccess;throw;}
            nextTry=DateTime.MinValue;retryPending=false;consecutiveErrors=0;lastError="";currentState="Готово";
            speedButton.Clear();
            ((ActionTile)backup).Message=((ActionTile)clientRecovery).Message="";
            foreach(var control in new Control[]{speedButton,backup,clientRecovery})dashboardHints.SetToolTip(control,null);
        }
        storageRows[index].SetPath(path,verified);
        RefreshStorage();CheckStorage();
    }
    string ChooseFolderPath(bool restoring,bool codexProjects=false,int index=0){
        string selected=null;
        bool cloud=!restoring&&index==1,auth=!restoring&&index!=0;
        string title=restoring?"Папка восстановления":cloud?"Вход в облако":auth?"Вход в сетевую папку":StorageNames[index];
        using(var dialog=new ClientDialog{Text=title,StartPosition=FormStartPosition.CenterParent,
            Font=Font,ClientSize=new Size(560,auth?282:235),MinimizeBox=false,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog}){
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(16),ColumnCount=2,RowCount=auth?5:4};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            if(auth)grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var label=new Label{Text=restoring?"Куда восстановить файлы":cloud?"HTTPS-адрес WebDAV или папка облачной синхронизации":StorageNames[index]+" для копий",AutoSize=true};
            grid.Controls.Add(label,0,0);grid.SetColumnSpan(label,2);
            var address=new TextBox{Name="storageAddress",Text=restoring?"":StorageLocation.Display(settings.StoragePaths[index]??""),Dock=DockStyle.Fill,AccessibleName=label.Text};
            var browse=new CapsuleButton{Text="Обзор…",Dock=DockStyle.Fill,Height=32,MinimumSize=new Size(0,32)};
            grid.Controls.Add(address,0,1);grid.Controls.Add(browse,1,1);
            var detail=new Label{Name="connectionStatus",Dock=DockStyle.Fill,AutoEllipsis=true,Padding=new Padding(0,6,0,0)};
            TextBox login=null,secret=null;
            CheckBox remember=null;
            if(auth){
                var fields=new TableLayoutPanel{AutoSize=true,Dock=DockStyle.Fill,Margin=Padding.Empty,ColumnCount=2,RowCount=3};
                fields.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));fields.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
                login=new TextBox{Name="storageUser",Dock=DockStyle.Fill,AccessibleName="Пользователь"};
                secret=new TextBox{Name="storagePassword",Dock=DockStyle.Fill,AccessibleName="Пароль",UseSystemPasswordChar=true,MaxLength=1280};
                remember=new CheckBox{Name="rememberPassword",Text="Сохранить пароль в Windows",AutoSize=true,Enabled=false};
                secret.TextChanged+=(a,b)=>{remember.Enabled=secret.TextLength>0;if(!remember.Enabled)remember.Checked=false;};
                fields.Controls.Add(new Label{Text="Пользователь",AutoSize=true,Anchor=AnchorStyles.Left},0,0);fields.Controls.Add(login,1,0);
                fields.Controls.Add(new Label{Text="Пароль",AutoSize=true,Anchor=AnchorStyles.Left},0,1);fields.Controls.Add(secret,1,1);
                fields.Controls.Add(remember,1,2);grid.Controls.Add(fields,0,2);grid.SetColumnSpan(fields,2);
            }
            grid.Controls.Add(detail,0,grid.RowCount-2);grid.SetColumnSpan(detail,2);
            Action showFolder=()=>{
                if(codexProjects){detail.Text="Здесь появится новая папка с рабочими файлами. Чаты и проекты будут добавлены в ваш профиль Codex.";return;}
                if(restoring){detail.Text="Если в выбранной папке уже есть файлы, клиент создаст внутри отдельную папку с датой копии.";return;}
                if(auth){detail.ForeColor=Muted;detail.Text="Если доступ уже настроен, оставьте логин и пароль пустыми.";return;}
                try{detail.Text="Здесь будут храниться копии этого компьютера\r\n"+Engine.ComputerFolder(StorageLocation.Destination(address.Text,index));}
                catch(ArgumentException e){detail.Text=e.Message;}
            };
            address.TextChanged+=(a,b)=>showFolder();showFolder();
            browse.Click+=(a,b)=>{
                using(var picker=new FolderBrowserDialog{Description=label.Text}){
                    if(picker.ShowDialog(dialog)==DialogResult.OK)address.Text=picker.SelectedPath;
                }
            };
            var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,AutoSize=true,FlowDirection=FlowDirection.RightToLeft};
            var cancel=new CapsuleButton{Text="Отмена",DialogResult=DialogResult.Cancel,AutoSize=true};
            var accept=new CapsuleButton{Text=restoring?"Восстановить":auth?"Подключиться":"Сохранить",AutoSize=true};
            actions.Controls.AddRange(new Control[]{cancel,accept});grid.Controls.Add(actions,0,grid.RowCount-1);grid.SetColumnSpan(actions,2);
            bool connecting=false;dialog.FormClosing+=(a,b)=>{if(connecting)b.Cancel=true;};
            accept.Click+=async (a,b)=>{
                try{
                    if(!restoring&&busy)throw new InvalidOperationException("Дождитесь завершения текущей операции.");
                    string path=restoring?StorageLocation.Normalize(address.Text):StorageLocation.Destination(address.Text,index);
                    if(auth){
                        string user=login.Text.Trim(),password=secret.Text;bool persist=remember.Checked;
                        detail.Text="Проверяем доступ к выбранной папке…";detail.ForeColor=Muted;
                        connecting=true;grid.Enabled=false;
                        try{await Task.Run(()=>StorageLogin.Authenticate(path,user,password,persist));}
                        finally{connecting=false;grid.Enabled=true;}
                    }
                    if(!restoring)ApplyStoragePath(path,index,auth);
                    selected=path;dialog.DialogResult=DialogResult.OK;
                }catch(Exception ex){
                    detail.ForeColor=Warning;detail.Text=ex.Message;
                    if(secret!=null)secret.SelectAll();
                }
            };
            dialog.Controls.Add(grid);dialog.AcceptButton=accept;dialog.CancelButton=cancel;
            return dialog.ShowDialog(this)==DialogResult.OK?selected:null;
        }
    }
}
}
