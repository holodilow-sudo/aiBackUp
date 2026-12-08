using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    internal sealed class RestoreItems {public string[] Chats {get;set;} public string[] Projects {get;set;}}
    sealed class RestoreConflict {
        public string Id {get;set;} public string Title {get;set;} public string Token {get;set;}
        public bool Match {get;set;} public bool HasHistory {get;set;} public bool Unreadable {get;set;}
        public override string ToString(){return Title+" — "+(!HasHistory?"в копии только метаданные":Match?"история подтверждена по SHA-256":Unreadable?"местная история не читается":"контрольные суммы SHA-256 различаются");}
    }
    sealed class RestoreDecision {public string Token {get;set;} public bool Duplicate {get;set;}}
    sealed class ImportResult {public string Folder {get;set;} public int Chats {get;set;} public int Projects {get;set;} public int MetadataOnly {get;set;} public int Missing {get;set;} public string[] MissingAttachments {get;set;} public int? VerifiedFiles {get;set;} public int EmbeddedImages {get;set;}
        public RestoreConflict[] Conflicts {get;set;} public int Duplicates {get;set;} public int Skipped {get;set;} public int CheckedChats {get;set;} public string[] DecisionsLog {get;set;}}

    static string RestoreParent(string home,string storage){
        foreach(var special in new[]{Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.LocalApplicationData,Environment.SpecialFolder.UserProfile}){
            string dir=Environment.GetFolderPath(special);
            if(String.IsNullOrWhiteSpace(dir))continue;
            string parent=Path.Combine(dir,"Восстановленные проекты Codex");
            if(!Engine.Inside(parent,storage)&&!Engine.Inside(parent,home))return parent;
        }
        throw new IOException("Не удалось подобрать папку для восстановленных проектов вне хранилища и профиля Codex.");
    }
    static T ImportCall<T>(Settings settings,PointInfo point,string mode,string kind=null,object key=null,string parent=null){
        return RunImport<T>(settings,point,mode,kind,key,parent,null);
    }
    static T RunImport<T>(Settings settings,PointInfo point,string mode,string kind,object key,string parent,Action<RestoreProgress> report){
        return ImportWithDecisions<T>(settings,point,mode,kind,key,parent,report,null);
    }
    static T ImportWithDecisions<T>(Settings settings,PointInfo point,string mode,string kind,object key,string parent,Action<RestoreProgress> report,Dictionary<string,RestoreDecision> decisions){
        return DirectStore.WithPoint(settings,point,(snapshot,manifest,storage)=>PointArchive.WithFiles(snapshot,manifest,true,System.Threading.CancellationToken.None,report,path=>DiscoveryRuntime.Run("import_codex.py",process=>{
            var output=process.StandardOutput.ReadToEndAsync();
            var error=new System.Text.StringBuilder();
            process.ErrorDataReceived+=(sender,eventArgs)=>{
                var line=eventArgs.Data;if(line==null)return;
                if(report!=null&&line.StartsWith("P ",StringComparison.Ordinal)){
                    try{var update=Json.Serializer().Deserialize<RestoreProgress>(line.Substring(2));
                        if(update!=null&&!String.IsNullOrWhiteSpace(update.Phase)){report(update);return;}}
                    catch(ArgumentException){}catch(InvalidOperationException){}
                }
                error.AppendLine(line);
            };
            process.BeginErrorReadLine();
            var data=new {Root=path,Hash=point.Id,Storage=storage,ArchiveRoot=manifest.Format==2?snapshot:null,
                Mode=mode,Kind=kind,Key=key,Decisions=decisions,Parent=parent??(mode=="apply"?RestoreParent(settings.CodexHome,storage):null),Home=settings.CodexHome,Progress=report!=null};
            string json=System.Text.RegularExpressions.Regex.Replace(Json.Serializer().Serialize(data),@"[^\u0000-\u007f]",m=>"\\u"+((int)m.Value[0]).ToString("x4"));
            process.StandardInput.Write(json);process.StandardInput.Close();process.WaitForExit();
            if(process.ExitCode!=0){
                string reason=output.Result.Trim();
                throw new IOException(reason.StartsWith("\"")?Json.Serializer().Deserialize<string>(reason):"Ошибка модуля восстановления. "+error.ToString().Trim());
            }
            return Json.Serializer().Deserialize<T>(output.Result);
        },true)),true,report);
    }

    static bool ChooseRestoreDuplicates(IWin32Window owner,RestoreConflict[] conflicts,Dictionary<string,RestoreDecision> decisions){
        bool single=conflicts.Length==1;
        using(var dialog=new ClientDialog{Text=single?"Чат найден в Codex":"Чаты найдены в Codex",ClientSize=new Size(650,single?178:338),StartPosition=FormStartPosition.CenterParent}){
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,Padding=new Padding(14),ColumnCount=1,RowCount=3};
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));layout.RowStyles.Add(new RowStyle(SizeType.Percent,100));layout.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
            var intro=new Label{Dock=DockStyle.Top,AutoSize=true,Text=single?"Такой чат уже есть в этом профиле Codex.":"Отметьте чаты, для которых нужно создать дубликат. Остальные совпадения будут пропущены."};
            var list=new CheckedListBox{Dock=DockStyle.Fill,CheckOnClick=true,IntegralHeight=false,HorizontalScrollbar=true,AccessibleName="Чаты для восстановления с пометкой «дубликат»"};
            layout.Controls.Add(intro,0,0);
            if(single)layout.Controls.Add(new TextBox{Dock=DockStyle.Fill,ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,Text=conflicts[0].ToString()},0,1);
            else{foreach(var conflict in conflicts)list.Items.Add(conflict,false);layout.Controls.Add(list,0,1);}
            var buttons=new FlowLayoutPanel{Dock=DockStyle.Fill,FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
            var skip=new CapsuleButton{Text=single?"Не восстанавливать":"Пропустить все совпадения",Width=207,Height=34,DialogResult=DialogResult.No};
            var create=new CapsuleButton{Text=single?"Восстановить как дубликат":"Восстановить отмеченные как дубликаты",Width=single?218:317,Height=34,Primary=true,DialogResult=DialogResult.Yes,Enabled=single};
            if(!single)list.ItemCheck+=(s,e)=>{create.Enabled=list.CheckedIndices.Count+(e.NewValue==CheckState.Checked?1:-1)>0;};
            buttons.Controls.Add(skip);buttons.Controls.Add(create);layout.Controls.Add(buttons,0,2);dialog.Controls.Add(layout);
            dialog.AcceptButton=skip;dialog.Shown+=(s,e)=>skip.Focus();
            var answer=dialog.ShowDialog(owner);
            if(answer!=DialogResult.Yes&&answer!=DialogResult.No)return false;
            for(int i=0;i<conflicts.Length;i++)decisions[conflicts[i].Id]=new RestoreDecision{Token=conflicts[i].Token,Duplicate=answer==DialogResult.Yes&&(single||list.GetItemChecked(i))};
            return true;
        }
    }

    static void RecordRestoreResult(RestoreEntry entry,ImportResult result){
        entry.Chats=result.Chats;entry.Projects=result.Projects;entry.Folder=result.Folder;entry.MetadataOnly=result.MetadataOnly;
        entry.CheckedChats=result.CheckedChats;entry.Duplicates=result.Duplicates;entry.Skipped=result.Skipped;entry.DecisionsLog=result.DecisionsLog;
        entry.VerifiedFiles=result.VerifiedFiles;
        entry.EmbeddedImages=result.EmbeddedImages;
        entry.MissingAttachments=result.MissingAttachments;
        if(result.Skipped>0&&result.Chats==0){entry.Status="Пропущено по выбору пользователя";return;}
        entry.Status=result.MetadataOnly>0||result.Missing>0?"Восстановлено с замечаниями":result.Duplicates>0?"Восстановлено с дубликатами":"Восстановлено";
    }

    async Task RestoreIntoCodex(Settings source,PointInfo point,string kind,RestoreItems items,RestoreEntry entry,string location){
        cancelRestoreWait=false;
        try{
            while(await Task.Run(()=>Engine.CodexRunning())){
                waitingForRestore=true;currentState="Закройте Codex";RenderLocal();
                await Task.Delay(1000);
                if(cancelRestoreWait){currentState="Готово";return;}
            }
            if(cancelRestoreWait){currentState="Готово";return;}
        }finally{waitingForRestore=false;}
        BeginRestore();
        var decisions=new Dictionary<string,RestoreDecision>();
        ImportResult result;
        while(true){
            result=await Task.Run(()=>ImportWithDecisions<ImportResult>(source,point,"apply",kind,items,null,ShowRestoreProgress,decisions));
            if(result.Conflicts==null||result.Conflicts.Length==0)break;
            if(!ChooseRestoreDuplicates(this,result.Conflicts,decisions)){CompleteRestore("Восстановление отменено");return;}
            if(await Task.Run(()=>Engine.CodexRunning()))throw new IOException("Codex открыт. Закройте его и повторите восстановление.");
        }
        RecordRestoreResult(entry,result);
        if(result.Skipped>0&&result.Chats==0){CompleteRestore(entry.Status);return;}
        string status=String.Format("Восстановлено в Codex · чатов: {0}, дубликатов: {1}, пропущено: {2}",result.Chats,result.Duplicates,result.Skipped);
        if(result.MetadataOnly==0){
            completedRestoreHint=result.Duplicates>0?"Дубликаты отмечены в списке чатов Codex.":!String.IsNullOrEmpty(location)?location:"Откройте список чатов в Codex.";
            entry.OpenInCodex=completedRestoreHint;
        }
        string detail=completedRestoreHint??"Подробности в журнале восстановления.";
        if(result.Missing>0){
            var note="Пропущено путей: "+result.Missing;
            if(entry.MissingAttachments==null)entry.Problem=note;
            ((ActionTile)clientRecovery).Message=note+" · см. журнал";
            detail+=" "+note+".";status+=" · "+note;
        }
        if(result.MetadataOnly>0){var note="Чатов без сохранённой переписки: "+result.MetadataOnly;detail+=". "+note;((ActionTile)clientRecovery).Message=note;}
        dashboardHints.SetToolTip(clientRecovery,detail);
        CompleteRestore(status);
    }
}
}
