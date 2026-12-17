using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    sealed class ExportChat {
        public string Key {get;set;}
        public string Title {get;set;}
        public int Messages {get;set;}
        public int Files {get;set;}
        public int Missing {get;set;}
        public int Branches {get;set;}
        public override string ToString(){return Title;}
    }
    sealed class ExportCatalog {
        public string Digest {get;set;}
        public ExportChat[] Chats {get;set;}
        public string[] Warnings {get;set;}
    }
    static string ChooseExport(IWin32Window owner){
        using(var dialog=new OpenFileDialog{Title="Экспорт ChatGPT",Filter="Экспорт ChatGPT (*.zip)|*.zip",CheckFileExists=true,RestoreDirectory=true}){
            return dialog.ShowDialog(owner)==DialogResult.OK?dialog.FileName:null;
        }
    }

    sealed class ChatGptGuide:ClientDialog {
        readonly Dictionary<string,string> words;
        readonly CapsuleButton first,second;
        readonly Label note;
        internal string FileName {get;private set;}

        static Label Line(string value,Font font,Color color){
            return new Label{Text=value,Font=font,ForeColor=color,UseMnemonic=false,
                AutoSize=true,Anchor=AnchorStyles.Left|AnchorStyles.Right,Margin=new Padding(0,4,0,4)};
        }
        static void Wide(TableLayoutPanel grid,Control control,int row){
            grid.Controls.Add(control,0,row);grid.SetColumnSpan(control,2);
        }
        static CapsuleButton Action(string name,string title){
            return new CapsuleButton{Name=name,Text=title,Dock=DockStyle.Fill,Margin=new Padding(9,4,0,4)};
        }
        internal ChatGptGuide():this(Clipboard.SetText,ChooseExport){}
        internal ChatGptGuide(Action<string> copyText,Func<IWin32Window,string> choose){
            using(var src=typeof(MainForm).Assembly.GetManifestResourceStream("AIBackup.TransferGuide.json"))
            using(var reader=new StreamReader(src))
                words=new System.Web.Script.Serialization.JavaScriptSerializer().Deserialize<Dictionary<string,string>>(reader.ReadToEnd());
            Text="Перенос из ChatGPT";StartPosition=FormStartPosition.CenterScreen;
            ClientSize=new Size(706,472);
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=11,Padding=new Padding(24,16,24,14)};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,202));
            foreach(int height in new[]{36,31,16,33,52,43,56,56,47,14,58})
                grid.RowStyles.Add(new RowStyle(SizeType.Absolute,height));
            Wide(grid,Line(words["title"],SectionFont,Ice),0);
            Wide(grid,Line(words["intro"],Font,Muted),1);
            foreach(var n in new[]{2,9})Wide(grid,new Panel{Height=1,BackColor=Edge,
                Anchor=AnchorStyles.Left|AnchorStyles.Right,Margin=Padding.Empty},n);
            Wide(grid,Line(words["direct"],CardFont,Ice),3);
            Wide(grid,Line(words["directHelp"],Font,Ice),4);
            Wide(grid,Line(words["file"],CardFont,Ice),5);
            grid.Controls.Add(Line(words["first"],Font,Ice),0,6);
            grid.Controls.Add(Line(words["second"],Font,Ice),0,7);
            first=Action("copyRequest",words["copyFirst"]);
            second=Action("copyCommand",words["copySecond"]);
            grid.Controls.Add(first,1,6);grid.Controls.Add(second,1,7);
            note=Line(words["note"],Font,Muted);note.Name="copyFeedback";Wide(grid,note,8);
            first.Click+=(o,e)=>Copy(copyText,true);
            second.Click+=(o,e)=>Copy(copyText,false);
            var footer=new TableLayoutPanel{ColumnCount=1,RowCount=2,Dock=DockStyle.Fill,Margin=Padding.Empty};
            footer.Controls.Add(Line(words["zip"],CardFont,Ice),0,0);
            var help=Line(words["zipHelp"],Font,Muted);help.Margin=Padding.Empty;
            footer.Controls.Add(help,0,1);grid.Controls.Add(footer,0,10);
            var open=Action("chooseZip",words["open"]);open.Primary=true;
            open.Click+=(o,e)=>{
                var path=choose(this);
                if(!String.IsNullOrEmpty(path)){FileName=path;DialogResult=DialogResult.OK;}
            };
            grid.Controls.Add(open,1,10);
            Controls.Add(grid);
            KeyPreview=true;
            KeyDown+=(o,e)=>{if(e.KeyCode==Keys.Escape){e.SuppressKeyPress=true;DialogResult=DialogResult.Cancel;}};
        }
        void Copy(Action<string> copyText,bool request){
            first.Text=words["copyFirst"];second.Text=words["copySecond"];
            try{
                copyText(words[request?"prompt":"command"]);
                (request?first:second).Text=words[request?"firstDone":"secondDone"];
                note.ForeColor=Muted;note.Text=words["note"];
            }catch(System.Runtime.InteropServices.ExternalException){
                note.ForeColor=Warning;note.Text=words["copyFailed"];
            }
        }
    }

    sealed class ChatGptPicker:ClientDialog {
        readonly TextBox search=new TextBox{Dock=DockStyle.Fill,Name="search",AccessibleName="Поиск по названию"};
        readonly CheckedListBox list=new CheckedListBox{Name="chats",AccessibleName="Чаты ChatGPT",Dock=DockStyle.Fill,IntegralHeight=false,CheckOnClick=true,BorderStyle=BorderStyle.None};
        readonly Label address,summary,note;
        readonly CapsuleButton pick,accept,all,none;
        readonly HashSet<string> marked=new HashSet<string>();
        readonly CancellationTokenSource stop=new CancellationTokenSource();
        ExportCatalog catalog;
        bool rendering,loading;
        internal string FileName {get;private set;}
        internal string Digest {get{return catalog.Digest;}}
        internal ExportChat[] Selected {get{return catalog.Chats.Where(x=>marked.Contains(x.Key)).ToArray();}}
        static CapsuleButton Key(string label,int width,DockStyle dock){
            return new CapsuleButton{Text=label,Width=width,Dock=dock};
        }
        internal ChatGptPicker(){
            Text="Перенос из ChatGPT";StartPosition=FormStartPosition.CenterScreen;
            ClientSize=new Size(694,476);
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=8,Padding=new Padding(23,14,23,14)};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int h in new[]{37,45,44,40})grid.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            foreach(int h in new[]{34,45,46})grid.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            grid.Controls.Add(Caption("Из ChatGPT в Codex",CardFont),0,0);
            var source=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            address=Caption("Выберите скачанный экспорт ChatGPT",Font);
            pick=Key("Выбрать ZIP…",160,DockStyle.Right);pick.Name="pick";
            source.Controls.Add(address);source.Controls.Add(pick);grid.Controls.Add(source,0,1);
            var find=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=2,RowCount=1,Margin=Padding.Empty,Padding=new Padding(0,8,0,0)};
            find.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,64));find.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            find.Controls.Add(new Label{Text="Поиск",AutoSize=true,Anchor=AnchorStyles.Left},0,0);
            find.Controls.Add(search,1,0);grid.Controls.Add(find,0,2);
            var bar=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            all=Key("Выбрать всё",124,DockStyle.Right);none=Key("Снять всё",106,DockStyle.Right);
            summary=Caption("Чаты из экспорта",Font);
            bar.Controls.Add(summary);bar.Controls.Add(all);bar.Controls.Add(none);grid.Controls.Add(bar,0,3);
            var box=new Panel{BackColor=Slate.FaceLight,Dock=DockStyle.Fill,Padding=new Padding(10,9,10,8)};
            list.BackColor=Slate.FaceLight;list.ForeColor=Ice;list.HorizontalScrollbar=true;
            box.Controls.Add(list);grid.Controls.Add(box,0,4);
            note=Caption("",Font);note.Name="note";grid.Controls.Add(note,0,5);
            var help=Caption("Чаты появятся в проекте ChatGPT. Перед переносом сохраните работу и закройте Codex. Исходный ZIP останется без изменений.",Font);
            help.ForeColor=Slate.Muted;grid.Controls.Add(help,0,6);
            var actions=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty};
            var cancel=Key("Отмена",106,DockStyle.Right);cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
            accept=Key("Перенести в Codex",195,DockStyle.Right);accept.Primary=true;accept.Name="transfer";
            actions.Controls.Add(cancel);actions.Controls.Add(accept);grid.Controls.Add(actions,0,7);Controls.Add(grid);
            pick.Click+=(o,e)=>{
                var path=ChooseExport(this);
                if(!String.IsNullOrEmpty(path))OpenExport(path);
            };
            search.TextChanged+=(o,e)=>RenderList();
            all.Click+=(o,e)=>{foreach(ExportChat item in list.Items)marked.Add(item.Key);RenderList();};
            none.Click+=(o,e)=>{marked.Clear();RenderList();};
            list.ItemCheck+=(o,e)=>{
                if(rendering)return;
                string key=((ExportChat)list.Items[e.Index]).Key;
                if(e.NewValue==CheckState.Checked)marked.Add(key);else marked.Remove(key);
                RefreshCount();
            };
            accept.Click+=(o,e)=>{if(accept.Enabled)DialogResult=DialogResult.OK;};
            FormClosing+=(o,e)=>stop.Cancel();FormClosed+=(o,e)=>stop.Dispose();
            RenderList();
        }
        internal async void OpenExport(string path){
            if(loading)return;
            FileName=path;address.Text=Path.GetFileName(path);
            loading=true;pick.Enabled=false;catalog=null;marked.Clear();search.Clear();RenderList();
            var token=stop.Token;
            try{
                var result=await Task.Run(()=>Engine.ModuleCall<ExportCatalog>("chatgpt_import.py",new {Mode="list",Zip=path},"Чтение экспорта",token),token);
                if(token.IsCancellationRequested)return;
                catalog=result;loading=false;RenderList();
            }catch(OperationCanceledException){}
            catch(Exception ex){if(!token.IsCancellationRequested){loading=false;RenderList();note.ForeColor=Slate.Error;note.Text=ex.Message;}}
            finally{if(!token.IsCancellationRequested)pick.Enabled=true;}
        }
        void RenderList(){
            rendering=true;list.BeginUpdate();
            try{
                list.Items.Clear();
                if(catalog!=null)foreach(var row in catalog.Chats)
                    if(row.Title.IndexOf(search.Text.Trim(),StringComparison.CurrentCultureIgnoreCase)>=0)
                        list.Items.Add(row,marked.Contains(row.Key));
            }finally{list.EndUpdate();rendering=false;}
            RefreshCount();
        }
        void RefreshCount(){
            var ready=catalog!=null;
            search.Enabled=list.Enabled=ready;all.Enabled=list.Items.Count>0;
            accept.Enabled=none.Enabled=ready&&marked.Count!=0;
            summary.Text=loading?"Читаем экспорт…":ready?"Найдено чатов: "+list.Items.Count+"   ·   Выбрано: "+marked.Count:"Чаты из экспорта";
            note.ForeColor=Ice;
            if(!accept.Enabled){note.Text=loading?"Подождите, пока загрузится список.":ready?"Отметьте чаты для переноса.":"Нужен ZIP с историей переписки из ChatGPT.";return;}
            var rows=Selected;
            note.Text="Сообщений: "+rows.Sum(r=>r.Messages)+"   ·   Вложений: "+rows.Sum(r=>r.Files);
            if(rows.Any(r=>r.Branches>1))note.Text+="   ·   С учётом веток: "+rows.Sum(r=>r.Branches)+" чатов";
            if(rows.Any(r=>r.Missing>0)){note.Text+="   ·   Нет в ZIP: "+rows.Sum(r=>r.Missing);note.ForeColor=Slate.Error;}
        }
    }

    async void TransferChatGpt(){
        if(busy||selectingSources)return;
        ShowMain();
        string stage=null;
        RestoreEntry entry=null;
        SetBusy(true);
        try{
            string zip,digest;ExportChat[] chats;
            using(var guide=new ChatGptGuide()){
                if(guide.ShowDialog(this)!=DialogResult.OK)return;
                zip=guide.FileName;
            }
            using(var form=new ChatGptPicker()){
                form.Shown+=(o,e)=>form.OpenExport(zip);
                if(form.ShowDialog(this)!=DialogResult.OK)return;
                zip=form.FileName;digest=form.Digest;chats=form.Selected;
            }
            entry=new RestoreEntry{Computer="ChatGPT",User=Environment.UserName,PointUtc=DateTime.UtcNow.ToString("o"),
                Source=zip,Selection=String.Join(", ",chats.Select(x=>x.Title))};
            ((ActionTile)clientRecovery).Message="";
            BeginRestore();ShowRestoreProgress(new RestoreProgress{Phase="Готовим чаты ChatGPT"});
            stage=PointArchive.NewStage();
            string path=Path.Combine(stage,"point");
            var result=await Task.Run(()=>Engine.ModuleCall<ExportCatalog>("chatgpt_import.py",
                new{Mode="prepare",Zip=zip,Digest=digest,Keys=chats.Select(x=>x.Key).ToArray(),Point=path},"Перенос из ChatGPT"));
            var source=new Settings{Share=stage,CodexHome=settings.CodexHome,ClientId=settings.ClientId};
            var point=new PointInfo{SnapshotPath=path,Id=result.Digest,HasCodexRecords=true};
            await RestoreIntoCodex(source,point,"all",null,entry,"Откройте проект ChatGPT в Codex.");
            if(entry.Chats.GetValueOrDefault()>0&&((result.Warnings!=null&&result.Warnings.Length>0)||entry.MissingAttachments!=null&&entry.MissingAttachments.Length>0)){
                entry.MissingAttachments=(entry.MissingAttachments??new string[0]).Concat(result.Warnings??new string[0]).ToArray();
                entry.Status="Перенесено с замечаниями";
                CompleteRestore("Перенос с замечаниями · см. журнал восстановления");
            }else if(entry.Chats.GetValueOrDefault()>0){
                entry.Status="Перенесено из ChatGPT";
                CompleteRestore("Перенесено чатов: "+entry.Chats+"\r\nПроект ChatGPT");
            }
        }catch(Exception ex){
            if(entry!=null){entry.Status="Ошибка переноса";entry.Problem=ex.Message;}
            lastError=ex.Message;currentState="Ошибка восстановления";
            ((ActionTile)clientRecovery).Message=ex.Message;dashboardHints.SetToolTip(clientRecovery,ex.Message);
        }finally{
            if(stage!=null){
                var warning=PointArchive.CleanupBackupStage(stage);
                if(warning!=null){if(entry!=null)entry.Problem=(entry.Problem+" "+warning).Trim();((ActionTile)clientRecovery).Message=warning;}
            }
            if(entry!=null)try{entry.Save();}catch(Exception){((ActionTile)clientRecovery).Message="Не удалось сохранить журнал";}
            restoreClock.Stop();restoreProgress=null;SetBusy(false);RenderLocal();
        }
    }
}
}
