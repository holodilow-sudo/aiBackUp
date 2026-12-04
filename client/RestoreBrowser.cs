using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    sealed class RestoreBrowser : ClientDialog {
        sealed class Folder {
            internal string Name;
            internal readonly SortedDictionary<string,Folder> Children=new SortedDictionary<string,Folder>(StringComparer.OrdinalIgnoreCase);
            internal readonly List<string> Files=new List<string>();
        }
        sealed class Row {
            internal PointInfo Point;
            internal string Kind,Id,Project;
            internal Folder Folder;
            internal ProjectSearch.Report Report;
            internal bool Loading;
            internal string[] SpaceProjects;
            internal ProjectSearch.Chat[] SpaceChats;
        }
        readonly Settings source;
        readonly TextBox path=new TextBox{Dock=DockStyle.Fill,AccessibleName="Папка с копиями"};
        readonly TextBox filter=new TextBox{Dock=DockStyle.Fill,AccessibleName="Поиск чатов, проектов и пространств",Enabled=false};
        readonly Label hint=new Label{Dock=DockStyle.Fill,AutoEllipsis=true};
        readonly TreeView tree=new TreeView{Dock=DockStyle.Fill,CheckBoxes=true,HideSelection=false,ShowNodeToolTips=true,AccessibleName="Что восстановить"};
        readonly Label selectionHint=new Label{Dock=DockStyle.Fill,AutoEllipsis=true};
        readonly CheckBox external=new CheckBox{Dock=DockStyle.Fill,Text="Включить ссылки на исходные пути при извлечении файлов"};
        readonly CapsuleButton restore=new CapsuleButton{Width=246,Height=36,Primary=true,Enabled=false};
        readonly CapsuleButton extract=new CapsuleButton{Text="Извлечь всю копию…",Width=158,Height=36,Visible=false};
        readonly Timer debounce=new Timer{Interval=400};
        readonly List<TreeNode> catalogs=new List<TreeNode>();
        readonly HashSet<string> displayed=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        readonly HashSet<string> chats=new HashSet<string>(),projects=new HashSet<string>();
        PointInfo checkedPoint;
        bool whole,updating;
        Settings loaded;
        System.Threading.CancellationTokenSource scanning;
        int revision;
        internal PointInfo Point;
        internal string Kind;
        internal string SelectionText,OpenInCodex;
        internal RestoreItems Items;
        internal bool ExternalLinks {get{return external.Checked;}}

        internal RestoreBrowser(Settings settings){
            source=settings;Text="Восстановление из копии";ClientSize=new Size(680,475);
            StartPosition=FormStartPosition.CenterParent;
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=1,RowCount=7};
            foreach(int h in new[]{22,40,32})layout.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            foreach(int h in new[]{37,27,42})layout.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            var address=new TableLayoutPanel{ColumnCount=2,RowCount=1,Dock=DockStyle.Fill,Margin=Padding.Empty};
            address.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));address.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute,96));
            var browse=new CapsuleButton{Text="Обзор…",Dock=DockStyle.Fill};
            address.Controls.Add(path,0,0);address.Controls.Add(browse,1,0);
            var search=new TableLayoutPanel{ColumnCount=2,Dock=DockStyle.Fill,Margin=Padding.Empty};
            search.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            search.Controls.Add(new Label{Text="Поиск",AutoSize=true,Anchor=AnchorStyles.Left},0,0);search.Controls.Add(filter,1,0);
            var actions=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
            var cancel=new CapsuleButton{Text="Отмена",Width=96,Height=36,DialogResult=DialogResult.Cancel};
            var journal=new CapsuleButton{Text="Журнал",Width=86,Height=36};
            journal.Click+=(a,b)=>ShowRestoreJournal(this);
            actions.Controls.AddRange(new Control[]{restore,extract,cancel,journal});
            layout.Controls.Add(new Label{Text="Папка с копиями",AutoSize=true},0,0);
            layout.Controls.Add(address,0,1);layout.Controls.Add(hint,0,2);layout.Controls.Add(tree,0,3);
            var detail=new Panel{Dock=DockStyle.Fill};
            detail.Controls.Add(selectionHint);detail.Controls.Add(external);
            layout.Controls.Add(search,0,4);layout.Controls.Add(detail,0,5);layout.Controls.Add(actions,0,6);
            Controls.Add(layout);CancelButton=cancel;
            tree.BackColor=Slate.FaceLight;tree.ForeColor=Ice;tree.LineColor=Slate.Rule;
            path.Text=settings.Share;
            path.TextChanged+=(a,b)=>{ResetTree();debounce.Stop();if(path.Text.Trim().Length>0)debounce.Start();};
            path.KeyDown+=(a,e)=>{if(e.KeyCode==Keys.Enter){e.SuppressKeyPress=true;debounce.Stop();LoadPath();}};
            browse.Click+=(a,b)=>{
                using(var dlg=new FolderBrowserDialog{Description="Папка хранилища, компьютера или отдельной копии",ShowNewFolderButton=false}){
                    if(dlg.ShowDialog(this)==DialogResult.OK){path.Text=dlg.SelectedPath;debounce.Stop();LoadPath();}
                }
            };
            debounce.Tick+=(a,b)=>{debounce.Stop();LoadPath();};
            Shown+=(a,b)=>LoadPath();
            tree.AfterSelect+=(a,e)=>UpdateButtons();
            tree.BeforeExpand+=(a,e)=>ExpandRow(e.Node);
            tree.AfterExpand+=(a,e)=>StyleChildren(e.Node);
            tree.BeforeCheck+=(a,e)=>{if(!updating&&!Checkable(e.Node))e.Cancel=true;};
            tree.AfterCheck+=(a,e)=>{if(!updating)ChangeCheck(e.Node);};
            filter.TextChanged+=(a,b)=>{foreach(var node in catalogs)ShowChats(node);};
            restore.Click+=(a,b)=>Choose(false);extract.Click+=(a,b)=>Choose(true);
            Disposed+=(a,b)=>{debounce.Dispose();if(scanning!=null)scanning.Cancel();};
        }
        void ResetTree(){
            revision++;if(scanning!=null)scanning.Cancel();
            ClearChecks();loaded=null;catalogs.Clear();displayed.Clear();filter.Clear();filter.Enabled=false;
            tree.Nodes.Clear();UpdateButtons();
            hint.Text=String.IsNullOrWhiteSpace(path.Text)?"Введите путь к папке или нажмите «Обзор…».":"Ищем копии в папке и подпапках…";
        }
        async void LoadPath(){
            ResetTree();if(String.IsNullOrWhiteSpace(path.Text))return;
            int current=revision;
            var request=new System.Threading.CancellationTokenSource();scanning=request;
            try{
                string entered=path.Text;
                var scan=new Settings{ClientId=source.ClientId,CodexHome=source.CodexHome};
                IProgress<Tuple<int,PointInfo[]>> progress=new Progress<Tuple<int,PointInfo[]>>(update=>{
                    if(IsDisposed||current!=revision||scanning!=request)return;
                    AddPoints(scan,update.Item2);
                    hint.Text="Поиск в подпапках. Найдено копий: "+displayed.Count+". Проверено папок: "+update.Item1+".";
                });
                var result=await Task.Run(()=>{
                    scan.Share=StorageLocation.Normalize(entered);
                    return DirectStore.SearchPoints(scan,request.Token,(n,points)=>progress.Report(Tuple.Create(n,points)));
                });
                if(IsDisposed||current!=revision)return;
                AddPoints(scan,result.Points);hint.Text=result.Summary();
            }catch(OperationCanceledException){}
             catch(Exception ex){if(!IsDisposed&&current==revision)hint.Text=ex.Message;}
            finally{if(scanning==request)scanning=null;request.Dispose();}
        }
        void AddPoints(Settings scan,PointInfo[] points){
            if(points.Length==0)return;
            bool selectFirst=displayed.Count==0;
            loaded=scan;TreeNode first=null;
            tree.BeginUpdate();
            try{
                foreach(var point in points){
                    if(!displayed.Add(point.Id))continue;
                    var machine=tree.Nodes[point.Computer];
                    bool newMachine=machine==null;
                    if(newMachine)machine=tree.Nodes.Add(point.Computer,point.Computer);
                    var created=DateTimeOffset.Parse(point.CreatedUtc);
                    string title=created.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss");
                    if(!String.IsNullOrWhiteSpace(point.User))title+=" · "+point.User;
                    if(!String.IsNullOrWhiteSpace(point.Title))title+=" · "+point.Title;
                    var date=Add(machine,title+(point.HasCodexRecords?" · Данные Codex":" · Только файлы"),point,"point");
                    int pos=machine.Nodes.Count-1;
                    while(pos>0&&DateTimeOffset.Parse(((Row)machine.Nodes[pos-1].Tag).Point.CreatedUtc)<created)pos--;
                    if(pos!=date.Index){date.Remove();machine.Nodes.Insert(pos,date);}
                    if(point.HasCodexRecords)date.Nodes.Add("Загрузка чатов и проектов…");
                    Add(date,"Файлы и папки",point,"files").Nodes.Add("Загрузка…");
                    if(newMachine){machine.Expand();HideBox(machine);}
                    if(first==null)first=date;
                }
                if(first!=null&&selectFirst){tree.SelectedNode=first;first.Expand();if(!((Row)first.Tag).Point.HasCodexRecords)first.Nodes[0].Expand();}
            }finally{tree.EndUpdate();}
        }
        static TreeNode Add(TreeNode parent,string text,PointInfo point,string kind,string id=null){
            var node=new TreeNode(text){Tag=new Row{Point=point,Kind=kind,Id=id}};
            parent.Nodes.Add(node);return node;
        }
        Row Selection(){
            return tree.SelectedNode==null?null:tree.SelectedNode.Tag as Row;
        }
        static bool Checkable(TreeNode node){
            var row=node.Tag as Row;return row!=null&&(row.Kind=="point"||row.Kind=="project"||row.Kind=="chat"||row.Kind=="space");
        }
        [StructLayout(LayoutKind.Sequential)]
        struct TreeItem {
            public uint Mask;public IntPtr Handle;public uint State,StateMask;
            public IntPtr Text;public int TextLength,Image,SelectedImage,Children;public IntPtr Param;
        }
        [DllImport("user32.dll",EntryPoint="SendMessageW")]
        static extern IntPtr TreeMessage(IntPtr window,int message,IntPtr unused,ref TreeItem item);
        static void HideBox(TreeNode node){
            // Native TreeView state images are optional per item. Group headings and file previews are navigation only.
            if(node.TreeView==null||Checkable(node))return;
            var item=new TreeItem{Mask=8,Handle=node.Handle,StateMask=0xF000};
            TreeMessage(node.TreeView.Handle,0x113F,IntPtr.Zero,ref item);
        }
        static void StyleChildren(TreeNode parent){foreach(TreeNode child in parent.Nodes)HideBox(child);}
        void ClearChecks(){checkedPoint=null;whole=false;chats.Clear();projects.Clear();}
        void ChangeCheck(TreeNode node){
            var row=node.Tag as Row;if(!Checkable(node))return;
            if(checkedPoint!=row.Point)ClearChecks();
            checkedPoint=row.Point;
            var date=node;
            while(((date.Tag as Row)==null||((Row)date.Tag).Kind!="point")&&date.Parent!=null)date=date.Parent;
            var report=((Row)date.Tag).Report;
            if(row.Kind=="point"){
                whole=node.Checked;chats.Clear();projects.Clear();
            }else{
                if(whole){
                    whole=false;
                    projects.UnionWith(report.Projects.Select(p=>p.Id));
                    chats.UnionWith(report.Chats.Where(c=>!projects.Contains(c.Project??"")).Select(c=>c.Id));
                }
                if(row.Kind=="space"){
                    bool select=node.Checked;
                    foreach(var id in row.SpaceProjects){
                        if(select)projects.Add(id);else projects.Remove(id);
                    }
                    var inside=new HashSet<string>(row.SpaceProjects);
                    chats.ExceptWith(report.Chats.Where(c=>inside.Contains(c.Project??"")).Select(c=>c.Id));
                    foreach(var chat in row.SpaceChats){
                        if(select){if(!projects.Contains(chat.Project??""))chats.Add(chat.Id);}
                        else{
                            if(projects.Remove(chat.Project??""))
                                chats.UnionWith(report.Chats.Where(c=>c.Project==chat.Project).Select(c=>c.Id));
                            chats.Remove(chat.Id);
                        }
                    }
                }else if(row.Kind=="project"){
                    if(node.Checked)projects.Add(row.Id);else projects.Remove(row.Id);
                    chats.ExceptWith(report.Chats.Where(c=>c.Project==row.Id).Select(c=>c.Id));
                }else if(node.Checked)chats.Add(row.Id);
                else{
                    if(row.Project!=null&&projects.Remove(row.Project))
                        chats.UnionWith(report.Chats.Where(c=>c.Project==row.Project).Select(c=>c.Id));
                    chats.Remove(row.Id);
                }
            }
            if(!whole&&chats.Count+projects.Count==0)checkedPoint=null;
            RefreshChecks();UpdateButtons();
        }
        void RefreshChecks(){
            updating=true;
            try{foreach(TreeNode machine in tree.Nodes)foreach(TreeNode date in machine.Nodes)SyncCheck(date);}
            finally{updating=false;}
        }
        void SyncCheck(TreeNode node){
            var row=node.Tag as Row;
            if(row!=null){
                if(row.Kind=="files")return;
                if(Checkable(node)){
                    bool value=row.Point==checkedPoint&&(whole||(row.Kind=="space"&&row.SpaceProjects.All(projects.Contains)&&
                        row.SpaceChats.All(c=>chats.Contains(c.Id)||projects.Contains(c.Project??"")))||(row.Kind=="project"&&projects.Contains(row.Id))||
                        (row.Kind=="chat"&&(chats.Contains(row.Id)||projects.Contains(row.Project??""))));
                    if(node.Checked!=value)node.Checked=value;
                }
            }
            foreach(TreeNode child in node.Nodes)SyncCheck(child);
        }
        void UpdateButtons(){
            var row=Selection();
            bool files=row!=null&&(row.Kind=="files"||row.Kind=="dir"||row.Kind=="file"||!row.Point.HasCodexRecords);
            restore.Enabled=checkedPoint!=null&&loaded!=null;
            restore.Text=checkedPoint!=null&&!checkedPoint.HasCodexRecords?"Извлечь всю копию…":"Восстановить в Codex";
            extract.Visible=files&&(checkedPoint==null||checkedPoint!=row.Point||row.Point.HasCodexRecords);
            external.Visible=files;selectionHint.Visible=!files;
            selectionHint.Text=checkedPoint==null?"Отметьте чат, проект или пространство для восстановления.":
                whole?"Отмечена вся копия.":String.Format("Отмечено проектов: {0}, чатов: {1}. Связанные данные включены.",projects.Count,chats.Count);
        }
        void Choose(bool files){
            var row=Selection();Point=files?(row==null?null:row.Point):checkedPoint;
            if(Point==null||loaded==null)return;
            source.Share=loaded.Share;Kind=files||!Point.HasCodexRecords?"files":whole?"all":"selection";
            SelectionText=Kind=="files"?"Все файлы копии":"Все чаты и проекты";
            var report=catalogs.Select(n=>(Row)n.Tag).Where(r=>r.Point==Point).Select(r=>r.Report).FirstOrDefault();
            if(Kind=="selection"){
                SelectionText=String.Join(", ",report.Projects.Where(p=>projects.Contains(p.Id)).Select(p=>"Проект «"+p.Name+"»")
                    .Concat(report.Chats.Where(c=>chats.Contains(c.Id)).Select(c=>"Чат «"+c.Title+"»")));
            }
            if(Kind!="files"&&report!=null){
                var chat=whole&&report.Chats.Length==1?report.Chats[0]:
                    !whole&&chats.Count==1&&projects.Count==0?report.Chats.First(c=>chats.Contains(c.Id)):null;
                if(chat!=null&&!chat.MetadataOnly&&!chat.Guardian){
                    var project=report.Projects.FirstOrDefault(p=>p.Id==chat.Project);
                    string group=chat.Archived?"Архив":project!=null?"Проекты → "+project.Name:
                        !String.IsNullOrEmpty(chat.SectionName)?chat.SectionName:chat.Pinned?"Закреплённые":
                        chat.SectionName==null?"Недавние":null;
                    OpenInCodex=group==null?"Найдите в Codex чат «"+chat.Title+"»":"Codex → "+group+" → "+chat.Title;
                }else if(!whole&&projects.Count==1&&chats.Count==0){
                    OpenInCodex="Codex → Проекты → "+report.Projects.First(p=>projects.Contains(p.Id)).Name;
                }
            }
            Items=new RestoreItems{Chats=chats.ToArray(),Projects=projects.ToArray()};DialogResult=DialogResult.OK;
        }
        async void ExpandRow(TreeNode node){
            var row=node.Tag as Row;if(row==null||row.Loading)return;
            if(row.Kind=="point"){
                if(!row.Point.HasCodexRecords||row.Report!=null)return;
            }else if(node.Nodes.Count!=1||node.Nodes[0].Tag!=null||node.Nodes[0].Text!="Загрузка…")return;
            if(row.Kind=="dir"){ShowFolder(node,row.Folder);return;}
            if(row.Kind!="files"&&row.Kind!="point")return;
            var scan=loaded;int current=revision;row.Loading=true;
            try{
                if(row.Kind=="files"){
                    var folder=await Task.Run(()=>DirectStore.WithPoint(scan,row.Point,(p,m,root)=>IndexFiles(m),false));
                    if(IsDisposed||revision!=current)return;
                    ShowFolder(node,folder);
                }else{
                    var report=await Task.Run(()=>ImportCall<ProjectSearch.Report>(scan,row.Point,"list"));
                    if(IsDisposed||revision!=current)return;
                    row.Report=report;catalogs.Add(node);filter.Enabled=true;ShowChats(node);
                }
            }catch(Exception ex){
                if(!IsDisposed&&revision==current){hint.Text=ex.Message;node.Collapse();}
            }finally{row.Loading=false;}
        }
        static Folder IndexFiles(Manifest manifest){
            var root=new Folder();
            var sources=(manifest.Sources??new List<SourceInfo>()).ToDictionary(s=>s.Label,s=>s,StringComparer.OrdinalIgnoreCase);
            Action<string,bool> add=(relative,isDir)=>{
                var parts=relative.Split(new[]{'\\','/'},StringSplitOptions.RemoveEmptyEntries);
                var parent=root;
                for(int i=0;i<parts.Length;i++){
                    string name=parts[i];SourceInfo src;
                    if(i==0&&sources.TryGetValue(name,out src)){
                        if(name=="codex")name="Профиль Codex";
                        else if(name=="chatgpt_exports")name="Экспорты ChatGPT";
                        else if(!String.IsNullOrEmpty(src.Original))name=Path.GetFileName(src.Original)+" ("+name+")";
                    }
                    if(i==parts.Length-1&&!isDir){parent.Files.Add(name);return;}
                    Folder child;if(!parent.Children.TryGetValue(name,out child))parent.Children[name]=child=new Folder{Name=name};
                    parent=child;
                }
            };
            foreach(var d in manifest.Directories)add(d,true);
            foreach(var f in manifest.Files)add(f.Path,false);
            if(manifest.Links!=null)foreach(var l in manifest.Links)add(l.Path,false);
            return root;
        }
        void ShowFolder(TreeNode parent,Folder folder){
            bool expanded=parent.IsExpanded;
            var point=((Row)parent.Tag).Point;parent.Nodes.Clear();
            foreach(var child in folder.Children.Values){
                var branch=Add(parent,child.Name,point,"dir");((Row)branch.Tag).Folder=child;
                if(child.Children.Count+child.Files.Count>0)branch.Nodes.Add("Загрузка…");
            }
            foreach(string file in folder.Files.OrderBy(f=>f,StringComparer.CurrentCultureIgnoreCase))Add(parent,file,point,"file");
            if(expanded)parent.Expand();
            if(parent.IsExpanded)StyleChildren(parent);
        }
        void ShowChats(TreeNode parent){
            var row=(Row)parent.Tag;var report=row.Report;if(report==null)return;
            tree.BeginUpdate();
            try{
                var open=new HashSet<string>(parent.Nodes.Cast<TreeNode>().Where(n=>n.IsExpanded).Select(n=>n.Text));
                foreach(var n in parent.Nodes.Cast<TreeNode>().ToArray()){
                    var r=n.Tag as Row;if(r==null||r.Kind!="files")n.Remove();
                }
                string term=filter.Text.Trim();
                Func<string,bool> matches=s=>(s??"").IndexOf(term,StringComparison.CurrentCultureIgnoreCase)>=0;
                var projects=report.Projects.ToDictionary(p=>p.Id,p=>new TreeNode(p.Name){Tag=new Row{Point=row.Point,Kind="project",Id=p.Id}});
                var recent=new TreeNode("Недавние");var pins=new TreeNode("Закреплённые");var archived=new TreeNode("Архив");
                var metadata=new TreeNode("Только сведения о чате");var reviews=new TreeNode("Служебные проверки Codex");
                foreach(var c in report.Chats){
                    TreeNode project;projects.TryGetValue(c.Project??"",out project);
                    if(!matches(c.Title)&&(project==null||!matches(project.Text)))continue;
                    var owner=c.MetadataOnly?metadata:c.Guardian?reviews:c.Archived?archived:project??recent;
                    if(owner!=recent||c.Spaces==null||c.Spaces.Length==0)
                        ((Row)Add(owner,c.Title,row.Point,"chat",c.Id).Tag).Project=c.Project;
                    if(c.Pinned)((Row)Add(pins,c.Title,row.Point,"chat",c.Id).Tag).Project=c.Project;
                }
                var groups=new List<TreeNode>();
                var sections=report.Projects.SelectMany(p=>p.Spaces??new ProjectSearch.Space[0])
                    .Concat(report.Chats.SelectMany(c=>c.Spaces??new ProjectSearch.Space[0])).GroupBy(s=>s.Id);
                foreach(var section in sections){
                    string name=section.First().Name;
                    var members=report.Projects.Where(p=>(p.Spaces??new ProjectSearch.Space[0]).Any(s=>s.Id==section.Key)).ToArray();
                    var memberIds=new HashSet<string>(members.Select(p=>p.Id));
                    var direct=report.Chats.Where(c=>!c.Guardian&&!memberIds.Contains(c.Project??"")&&
                        (c.Spaces??new ProjectSearch.Space[0]).Any(s=>s.Id==section.Key)).ToArray();
                    var space=new TreeNode(name){Tag=new Row{Point=row.Point,Kind="space",Id=section.Key,
                        SpaceProjects=memberIds.ToArray(),SpaceChats=direct}};
                    foreach(var member in members){
                        var project=new TreeNode(member.Name){Tag=new Row{Point=row.Point,Kind="project",Id=member.Id}};
                        foreach(var chat in report.Chats.Where(c=>c.Project==member.Id&&(matches(name)||matches(member.Name)||matches(c.Title))))
                            ((Row)Add(project,chat.Title,row.Point,"chat",chat.Id).Tag).Project=chat.Project;
                        if(project.Nodes.Count>0||matches(name)||matches(member.Name))space.Nodes.Add(project);
                    }
                    foreach(var chat in direct.Where(c=>matches(c.Title)||matches(name)))
                        ((Row)Add(space,chat.Title,row.Point,"chat",chat.Id).Tag).Project=chat.Project;
                    if(space.Nodes.Count>0)groups.Add(space);
                }
                if(pins.Nodes.Count>0)groups.Add(pins);
                groups.AddRange(report.Projects.Where(p=>(p.Spaces==null||p.Spaces.Length==0)&&projects[p.Id].Nodes.Count>0).Select(p=>projects[p.Id]));
                groups.AddRange(new[]{recent,archived,reviews,metadata}.Where(g=>g.Nodes.Count>0));
                if(groups.Count==0)groups.Add(new TreeNode(term.Length==0?"Чатов и проектов нет":"Совпадений нет"));
                int position=0;
                foreach(var group in groups){
                    parent.Nodes.Insert(position++,group);HideBox(group);
                    if(term.Length!=0||open.Contains(group.Text)||(group==recent&&projects.Count==0))group.Expand();
                }
                RefreshChecks();
            }finally{tree.EndUpdate();UpdateButtons();}
        }
    }
}
}
