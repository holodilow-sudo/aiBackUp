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
    bool selectingSources;
    bool EditWorkFolders(bool forBackup=false){
        if(busy||selectingSources)return false;
        using(var picker=new ChatPicker(settings,forBackup)){
            selectingSources=true;
            try{
                if(picker.ShowDialog(this)!=DialogResult.OK)return false;
                UpdateDetail();return true;
            }finally{selectingSources=false;}
        }
    }
    sealed class ChatPicker:ClientDialog {
        readonly Settings settings;
        readonly bool forBackup;
        sealed class SourceTree:TreeView{
            protected override CreateParams CreateParams{
                get{var p=base.CreateParams;p.Style|=0x80;return p;} // TVS_NOTOOLTIPS, including clipped native labels.
            }
        }
        readonly TreeView tree=new SourceTree{Dock=DockStyle.Fill,CheckBoxes=true,
            HideSelection=false,BorderStyle=BorderStyle.None,Name="sourceTree",AccessibleName="Проекты и чаты"};
        readonly TextBox filter=new TextBox{Dock=DockStyle.Fill,Name="chatFilter",AccessibleName="Поиск чата или проекта"};
        readonly ComboBox view=new ComboBox{DropDownStyle=ComboBoxStyle.DropDownList,Name="selectionView",
            AccessibleName="Что показать",Width=150,Anchor=AnchorStyles.Left};
        readonly ImageList icons=new ImageList{ColorDepth=ColorDepth.Depth32Bit};
        readonly Label status,count,blockReason;
        readonly RowStyle reasonRow;
        readonly AnimatedProgress progress;
        readonly Button accept,add,all,none;
        readonly CancellationTokenSource scan=new CancellationTokenSource();
        CancellationTokenSource sizing;
        ChatSelection catalog;
        ChatSelection.Plan plan;
        bool updating;
        readonly HashSet<ChatSelection.Item> expanded=new HashSet<ChatSelection.Item>();
        SelectionSize measured;

        internal ChatPicker(Settings settings,bool forBackup){
            this.settings=settings;this.forBackup=forBackup;Text="Что копировать";ClientSize=new Size(830,500);StartPosition=FormStartPosition.CenterParent;
            var body=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=6,Padding=new Padding(17,12,17,10)};
            foreach(int h in new[]{77,42,44})body.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            body.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            reasonRow=new RowStyle(SizeType.Absolute,0);body.RowStyles.Add(reasonRow);
            body.RowStyles.Add(new RowStyle(SizeType.Absolute,48));
            // Centre the dial and its halo on the card face, above the bottom shadow.
            var banner=new DashboardCard{Margin=Padding.Empty,Padding=new Padding(10,8,8,11)};
            status=Caption("Ищем чаты, проекты и связанные файлы…",Font);status.Name="sourceStage";
            status.AutoEllipsis=false;
            progress=new AnimatedProgress{Name="sourceProgress",Width=65,Dock=DockStyle.Left,DialVisual=true,Running=true,Indeterminate=true};
            banner.Controls.Add(status);banner.Controls.Add(progress);body.Controls.Add(banner,0,0);
            var search=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=3,RowCount=1,Padding=new Padding(4,8,4,0)};
            view.Items.AddRange(new object[]{"Чаты","Проекты","Пространства"});
            if(!forBackup)view.Items.Add("Все источники");
            view.SelectedIndex=forBackup?0:3;
            var label=new Label{Text="Поиск",AutoSize=true,Anchor=AnchorStyles.Left};
            filter.AccessibleName="Поиск по названию";tree.AccessibleName="Выбор источников Codex";
            search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            search.Controls.Add(view,0,0);search.Controls.Add(label,1,0);search.Controls.Add(filter,2,0);body.Controls.Add(search,0,1);
            var toolbar=new Panel{Dock=DockStyle.Fill};
            count=Caption("Готовим полный состав копии…",Font);count.Name="selectionSize";
            count.AutoEllipsis=false;
            all=ButtonFor("Выбрать всё",122);none=ButtonFor("Снять всё",108);
            toolbar.Controls.Add(count);toolbar.Controls.Add(Actions(all,none));body.Controls.Add(toolbar,0,2);
            tree.BackColor=Slate.FaceLight;tree.ForeColor=Ice;tree.LineColor=Slate.Rule;
            tree.ShowLines=false;tree.FullRowSelect=true;
            tree.Nodes.Add(new TreeNode("Идёт поиск…"));
            body.Controls.Add(tree,0,3);
            blockReason=Caption("",Font);blockReason.Name="selectionBlockReason";
            blockReason.UseMnemonic=false;blockReason.AutoEllipsis=false;blockReason.AccessibleName="Причина недоступности кнопки";
            body.Controls.Add(blockReason,0,4);
            var footer=new Panel{Dock=DockStyle.Fill};
            add=ButtonFor("Добавить папку…",152);add.Dock=DockStyle.Left;
            var zip=ButtonFor("Добавить ZIP…",134);zip.Dock=DockStyle.Left;zip.Enabled=false;
            add.Visible=zip.Visible=!forBackup;
            add.EnabledChanged+=(s,e)=>zip.Enabled=add.Enabled;
            zip.Click+=(s,e)=>{
                if(catalog!=null&&ShowExports(settings,this)){
                    catalog.IncludeExports();Render();Changed();
                }
            };
            var cancel=ButtonFor("Отмена",98);cancel.DialogResult=DialogResult.Cancel;CancelButton=cancel;
            accept=ButtonFor(forBackup?"Начать копирование":"Сохранить",196);((CapsuleButton)accept).Primary=true;
            footer.Controls.Add(zip);footer.Controls.Add(add);footer.Controls.Add(Actions(cancel,accept));body.Controls.Add(footer,0,5);Controls.Add(body);
            accept.Enabled=all.Enabled=none.Enabled=add.Enabled=tree.Enabled=false;
            all.Click+=(s,e)=>SelectAll(true);none.Click+=(s,e)=>SelectAll(false);
            tree.AfterCheck+=Check;filter.TextChanged+=(s,e)=>Render();
            view.SelectedIndexChanged+=(s,e)=>Render();
            tree.NodeMouseClick+=(s,e)=>{
                var location=tree.HitTest(e.Location).Location;
                var item=e.Node.Tag as ChatSelection.Item;
                if(e.Button!=MouseButtons.Left||item==null||item.Chat==null||
                   (location&(TreeViewHitTestLocations.Label|TreeViewHitTestLocations.Image))==0)return;
                foreach(var leaf in catalog.All)leaf.Selected=leaf==item;
                Changed();
            };
            tree.AfterSelect+=(s,e)=>{if(!updating&&plan!=null)ExplainSelection();};
            tree.AfterExpand+=(s,e)=>{if(!updating&&filter.TextLength==0)expanded.Add((ChatSelection.Item)e.Node.Tag);};
            tree.AfterCollapse+=(s,e)=>{if(!updating&&filter.TextLength==0)expanded.Remove((ChatSelection.Item)e.Node.Tag);};
            add.Click+=(s,e)=>{using(var dlg=new FolderBrowserDialog()){
                if(dlg.ShowDialog(this)!=DialogResult.OK)return;
                if(catalog.AddFolder(dlg.SelectedPath)==null){MessageBox.Show(this,"Выберите доступную папку вне хранилища.");return;}
                Changed();Render();
            }};
            accept.Click+=(s,e)=>SaveSelection();Shown+=(s,e)=>Discover();
        }
        static Button ButtonFor(string text,int width){return new CapsuleButton{Text=text,Width=width,Height=38,Margin=Padding.Empty};}
        static FlowLayoutPanel Actions(params Button[] buttons){
            var panel=new FlowLayoutPanel{AutoSize=true,Dock=DockStyle.Right,WrapContents=false};panel.Controls.AddRange(buttons);return panel;
        }
        async void Discover(){
            var token=scan.Token;
            ShowReason("Идёт поиск чатов и проектов…",false);
            try{
                var updates=new Progress<int>(value=>{
                    if(token.IsCancellationRequested||catalog!=null)return;
                    progress.Indeterminate=false;progress.Value=value;
                    if(value>=85)status.Text=value>=98?"Проверяем вложения и пути…":"Проверяем историю чатов…";
                });
                var report=await Task.Run(()=>ProjectSearch.Scan(settings,token,updates),token);
                var result=await Task.Run(()=>new ChatSelection(settings,report),token);
                if(token.IsCancellationRequested)return;
                catalog=result;
                if(forBackup)foreach(var leaf in catalog.All)leaf.Selected=false;
                progress.Indeterminate=false;progress.Value=100;
                int metadata=report.Chats.Count(chat=>chat.MetadataOnly);
                status.Text=forBackup?"Поиск завершён · найдено чатов: "+result.UserChats.Count:
                    "Поиск завершён · найдено чатов: "+(report.Chats.Length-metadata)+(metadata>0?" · только сведения о записи: "+metadata:"")
                    +(report.UnavailableChats>0?" · ссылок без данных: "+report.UnavailableChats:"");
                if(report.CatalogIssues>0)status.Text+=" · ошибок чтения каталога: "+report.CatalogIssues;
                all.Enabled=none.Enabled=add.Enabled=tree.Enabled=true;
                int side=Math.Max(16,tree.Font.Height);icons.ImageSize=new Size(side,side);
                foreach(string glyph in new[]{"\uE8B7","\uE8BD","\uE718","\uE81C","\uE7B8","\uE8A5"}){
                    var icon=new Bitmap(side,side);
                    using(var g=Graphics.FromImage(icon))using(var brush=new SolidBrush(Muted))
                    using(var face=new Font("Segoe MDL2 Assets",side*.76f,GraphicsUnit.Pixel))
                    using(var format=new StringFormat{Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center})
                        g.DrawString(glyph,face,brush,new RectangleF(0,0,side,side),format);
                    icons.Images.Add(icon);
                }
                tree.ImageList=icons;
                foreach(var group in catalog.Groups.Where(g=>g.Name=="Проекты"||g.Name=="Недавние"||g.Name=="Закреплённые"))expanded.Add(group);
                Changed();Render();
            }catch(Exception ex){if(!token.IsCancellationRequested){status.Text="Поиск прерван";count.Text="";ShowReason("Не удалось завершить поиск: "+ex.Message,true);}}
            finally{if(!token.IsCancellationRequested)progress.Running=false;}
        }
        List<ChatSelection.Item> VisibleGroups(){
            switch(view.SelectedIndex){
                case 0:return catalog.UserChats;
                case 1:return catalog.Projects;
                case 2:return catalog.Spaces;
                default:return catalog.Groups;
            }
        }
        void SelectAll(bool value){
            foreach(var item in value?VisibleGroups().SelectMany(catalog.Leaves).Distinct():catalog.All)item.Selected=value;
            Changed();
        }
        bool IsChecked(ChatSelection.Item item){return item.Selected||plan.Required.Contains(item);}
        void Check(object sender,TreeViewEventArgs e){
            if(updating||catalog==null)return;
            var item=(ChatSelection.Item)e.Node.Tag;
            if(item==null){updating=true;e.Node.Checked=false;updating=false;return;}
            foreach(var leaf in catalog.Leaves(item))leaf.Selected=e.Node.Checked;
            Changed();
        }
        static bool Match(string value,string query){
            return value!=null&&value.IndexOf(query,StringComparison.CurrentCultureIgnoreCase)>=0;
        }
        TreeNode Node(ChatSelection.Item item,string query){
            int icon=item.Chat!=null?1:item.Name=="Закреплённые"?2:item.Name=="Недавние"?3:item.Name=="Архив"?4:
                item==catalog.Profile||item==catalog.Exports?5:0;
            var node=new TreeNode(item.Name){Tag=item,ImageIndex=icon,SelectedImageIndex=icon};
            bool match=Match(item.Name,query)||(!forBackup&&Match(item.Hint,query));
            if(item.Group){
                foreach(var child in item.Children){var n=Node(child,match?"":query);if(n!=null)node.Nodes.Add(n);}
                if(node.Nodes.Count==0)return null;
                if(filter.TextLength!=0||expanded.Contains(item))node.Expand();
            }else if(!match)return null;
            Mark(node);return node;
        }
        void Mark(TreeNode node){
            var item=node.Tag as ChatSelection.Item;if(item==null)return;
            string title=item.Name;
            bool marked;
            if(item.Group){
                var leaves=catalog.Leaves(item).Distinct().ToArray();
                int n=leaves.Count(leaf=>view.SelectedIndex==1||view.SelectedIndex==2?leaf.Selected:IsChecked(leaf));
                marked=n==leaves.Length;
                if(n>0&&n<leaves.Length)title+=" ("+n+" из "+leaves.Length+")";
            }else{
                marked=IsChecked(item);
                ChatSelection.SelectionIssue issue;
                if(plan.Issues.TryGetValue(item,out issue))title+="   ·   "+issue.Reason;
                if(measured!=null&&marked&&item.Chat==null){
                    long bytes=0;bool found=false,partial=false;
                    IEnumerable<string> paths=item==catalog.Profile?new[]{settings.CodexHome}:item==catalog.Exports?new[]{settings.ExportFolder}:item.Paths;
                    var roots=paths.ToArray();
                    foreach(string p in roots){
                        SourceBytes value;
                        if(roots.Any(other=>other!=p&&Engine.Inside(p,other))||!measured.Rows.TryGetValue(p,out value))continue;
                        found=true;bytes+=value.Bytes;partial|=value.Partial;
                    }
                    if(found)title+="   ·   "+(partial?"≥ ":"")+Volume(bytes);
                }
            }
            if(node.Checked!=marked)node.Checked=marked;
            if(node.Text!=title)node.Text=title;
        }
        void MarkBranch(TreeNode node){Mark(node);foreach(TreeNode child in node.Nodes)MarkBranch(child);}
        void Render(){
            if(catalog==null)return;
            updating=true;tree.BeginUpdate();
            try{
                tree.Nodes.Clear();
                tree.ShowPlusMinus=tree.ShowRootLines=view.SelectedIndex!=0;
                foreach(var item in VisibleGroups()){var node=Node(item,filter.Text.Trim());if(node!=null)tree.Nodes.Add(node);}
                if(tree.Nodes.Count==0)tree.Nodes.Add(new TreeNode(filter.TextLength!=0?"Совпадений нет":
                    view.SelectedIndex==2?"Нет пространств с локальными проектами или чатами":
                    view.SelectedIndex==1?"Проекты не найдены":"Чаты не найдены"));
            }finally{tree.EndUpdate();updating=false;}
            ExplainSelection();
        }
        void ShowReason(string message,bool error){
            blockReason.ForeColor=error?Slate.Error:Muted;
            blockReason.Text=message;
            reasonRow.Height=message.Length==0?0:blockReason.Font.Height*2+10;
        }
        void ExplainSelection(){
            var focused=tree.SelectedNode==null?null:tree.SelectedNode.Tag as ChatSelection.Item;
            if(plan.FirstIssue!=null){
                ChatSelection.SelectionIssue issue;
                if(focused==null||!plan.Issues.TryGetValue(focused,out issue))issue=plan.FirstIssue;
                string path=issue.Details[0];
                if(issue.Details.Count>1)path=Path.GetFileName(path)+"  ·  ещё "+(issue.Details.Count-1);
                ShowReason(issue.Reason+" — «"+issue.Source.Name+"»."+Environment.NewLine+path,false);
            }else if(!accept.Enabled){
                ShowReason(focused!=null&&focused.Chat!=null
                    ?"Чат «"+focused.Name+"» не отмечен. Поставьте галочку слева от названия."
                    :forBackup?"Отметьте чат, проект или пространство для копирования.":"Отметьте источник для копирования.",false);
            }else if(plan.SingleChat!=null){
                var chat=plan.SingleChat;
                string text=chat.MetadataOnly?"Выбраны сведения о чате без локальной переписки.":
                    "История найдена  ·  Вложений: "+(chat.Attachments??new string[0]).Distinct(StringComparer.OrdinalIgnoreCase).Count();
                if(!chat.MetadataOnly&&!String.IsNullOrEmpty(chat.CurrentCwd)){
                    string folder=Path.GetFileName(chat.CurrentCwd.TrimEnd('\\','/'));
                    string drive=Path.GetPathRoot(chat.CurrentCwd);
                    if(drive.Length>=2&&drive[1]==':')folder+=" ("+drive.Substring(0,2)+")";
                    SourceBytes bytes;
                    if(measured!=null&&measured.Rows.TryGetValue(chat.CurrentCwd,out bytes))
                        folder+=" · "+(bytes.Partial?"не менее ":"")+Volume(bytes.Bytes);
                    text+=Environment.NewLine+(chat.HistoricalCwds!=null&&chat.HistoricalCwds.Length>0?"Папка после переноса: ":"Рабочая папка: ")+folder;
                }
                ShowReason(text,false);
            }else ShowReason("",false);
        }
        async void Changed(){
            if(sizing!=null)sizing.Cancel();
            measured=null;
            plan=catalog.Resolve();
            updating=true;
            tree.BeginUpdate();
            try{foreach(TreeNode node in tree.Nodes)MarkBranch(node);}finally{tree.EndUpdate();updating=false;}
            accept.Enabled=plan.Profile||plan.Exports||plan.Work.Count>0;
            ExplainSelection();
            string stats="Чатов: "+plan.ChatCount+(plan.MetadataCount>0?" · записей без истории: "+plan.MetadataCount:"")
                +(plan.EmbeddedCount>0?" · изображений из переписки: "+plan.EmbeddedCount:"");
            if(!accept.Enabled){
                count.Text=stats+(plan.Issues.Count>0?" · источников с ошибками: "+plan.Issues.Count:"");
                return;
            }
            string prefix=stats+"   ·   ";
            count.Text=prefix+"подсчёт объёма…";
            var roots=new List<string>(plan.Work);
            if(plan.Profile)roots.Add(settings.CodexHome);if(plan.Exports)roots.Add(settings.ExportFolder);
            var subset=plan.Subset;
            var job=sizing=new CancellationTokenSource();
            try{
                await Task.Delay(180,job.Token);
                var size=await Task.Run(()=>SelectionSize.Measure(roots.ToArray(),new string[0],settings.CodexHome,settings.ExportFolder,job.Token,subset),job.Token);
                if(!job.IsCancellationRequested){
                    measured=size;count.Text=prefix+(size.Total.FilteredMetadata?"файлы ":"")+(size.Total.Partial?"не менее ":"")+Volume(size.Total.Bytes)
                        +(size.Total.FilteredMetadata?" + записи чата":"");
                    if(forBackup)ExplainSelection();
                    if(!forBackup){
                        updating=true;tree.BeginUpdate();
                        try{foreach(TreeNode node in tree.Nodes)MarkBranch(node);}finally{tree.EndUpdate();updating=false;}
                    }
                }
            }catch(OperationCanceledException){}catch(Exception ex){if(!job.IsCancellationRequested)count.Text="Ошибка подсчёта: "+ex.Message;}
            finally{if(sizing==job)sizing=null;job.Dispose();}
        }
        void SaveSelection(){
            if(!accept.Enabled)return;
            var oldWork=settings.WorkFolders;var oldExcluded=settings.ExcludedFolders;var oldSubset=settings.ChatSelection;
            var oldDependencies=settings.RestoreDependencies;settings.RestoreDependencies=plan.Dependencies;
            var oldPreferred=settings.PreferredChatIds;var oldTitle=settings.BackupSelectionTitle;
            var oldNames=settings.SelectedChatNames;
            settings.SelectedChatNames=catalog.All.Where(i=>i.Chat!=null&&plan.Required.Contains(i)).ToDictionary(i=>i.Chat.Id,i=>i.Name,StringComparer.OrdinalIgnoreCase);
            settings.PreferredChatIds=plan.PreferredIds;settings.BackupSelectionTitle=plan.Title;
            bool oldProfile=settings.IncludeCodex,oldExports=settings.IncludeExports;
            settings.WorkFolders=plan.Work;settings.ChatSelection=plan.Subset;settings.ExcludedFolders=new List<string>();
            settings.IncludeCodex=plan.Profile;settings.IncludeExports=plan.Exports;
            try{settings.Save();DialogResult=DialogResult.OK;}
            catch(Exception ex){
                settings.WorkFolders=oldWork;settings.ExcludedFolders=oldExcluded;settings.ChatSelection=oldSubset;
                settings.RestoreDependencies=oldDependencies;
                settings.PreferredChatIds=oldPreferred;settings.SelectedChatNames=oldNames;settings.BackupSelectionTitle=oldTitle;
                settings.IncludeCodex=oldProfile;settings.IncludeExports=oldExports;MessageBox.Show(this,ex.Message,"Состав копии");
            }
        }
        protected override void Dispose(bool disposing){
            if(disposing&&!IsDisposed){scan.Cancel();scan.Dispose();if(sizing!=null)sizing.Cancel();}
            base.Dispose(disposing);
            if(disposing)icons.Dispose();
        }
    }
}
}
