using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    internal sealed class RestoreEntry {
        public string WhenUtc=DateTime.UtcNow.ToString("o"),Status="Отменено",Computer,User,PointUtc,Selection,Folder,Problem;
        public int? Chats,Projects,VerifiedFiles;
        public int MetadataOnly,EmbeddedImages;
        public int? CheckedChats;
        public int Duplicates,Skipped;
        public string[] DecisionsLog,MissingAttachments;
        public string Source,OpenInCodex;
        internal static string JournalFolder {get{return Path.Combine(Settings.Home,"restore-log");}}
        internal void Save(){
            var name=DateTime.UtcNow.ToString("yyyyMMddTHHmmssfffffff")+"_"+Guid.NewGuid().ToString("N")+".json";
            Json.Write(Path.Combine(JournalFolder,name),this);
        }
        static string LocalDate(string value){
            DateTimeOffset when;return DateTimeOffset.TryParse(value,out when)?when.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"):value;
        }
        public override string ToString(){return LocalDate(WhenUtc)+"   "+Status+"   "+Computer;}
        internal string Details(){
            var lines=new List<string>{Status,"Операция: "+LocalDate(WhenUtc),"Копия: "+LocalDate(PointUtc)+" · "+Computer+" · "+User,"Выбор: "+Selection};
            if(!String.IsNullOrEmpty(OpenInCodex))lines.Add(OpenInCodex);
            if(Chats.HasValue)lines.Add("Чаты: "+Chats+"   Проекты: "+Projects);
            if(VerifiedFiles.HasValue)lines.Add("Файлов, проверенных по SHA-256: "+VerifiedFiles);
            if(CheckedChats.HasValue)lines.Add("Чатов проверено: "+CheckedChats+"   Дубликатов создано: "+Duplicates+"   Пропущено: "+Skipped);
            if(DecisionsLog!=null)lines.AddRange(DecisionsLog);
            if(MissingAttachments!=null&&MissingAttachments.Length>0){
                lines.Add("Пропущенные файлы и папки:");
                lines.AddRange(MissingAttachments);
            }
            if(EmbeddedImages>0)lines.Add("Изображений из сохранённой истории: "+EmbeddedImages);
            if(MetadataOnly>0)lines.Add("Чатов только с метаданными: "+MetadataOnly);
            if(!String.IsNullOrEmpty(Folder))lines.Add("Восстановлено в: "+Folder);
            if(!String.IsNullOrEmpty(Source))lines.Add("Источник: "+Source);
            if(!String.IsNullOrEmpty(Problem))lines.Add(Environment.NewLine+Problem);
            return String.Join(Environment.NewLine,lines);
        }
    }
    sealed class BackupRow {
        internal string Text,Detail;internal bool Warning;
        public override string ToString(){return Text;}
    }
    static void LoadBackupJournal(ListBox list){
        if(!Directory.Exists(WindowsPath.Io(BackupRun.Folder)))return;
        foreach(string file in WindowsPath.Files(BackupRun.Folder,"*.json").OrderByDescending(p=>p,StringComparer.Ordinal)){
            BackupRun run;
            try{run=Json.Read<BackupRun>(file);if(run==null)throw new InvalidDataException();}
            catch(Exception){list.Items.Add(new BackupRow{Text="Не удалось прочитать запись",Detail=Path.GetFileName(file),Warning=true});continue;}
            DateTimeOffset when;
            string date=DateTimeOffset.TryParse(run.WhenUtc,out when)?when.ToLocalTime().ToString("dd.MM.yyyy HH:mm:ss"):run.WhenUtc;
            foreach(var group in (run.Skipped??new List<BackupSkip>()).GroupBy(s=>s.ChatId)){
                string title=group.Key==null?"Папки и файлы":"«"+(group.First().ChatTitle??group.Key)+"»";
                string status=group.Key==null?"Есть пропуски":"Чат не скопирован полностью";
                list.Items.Add(new BackupRow{Warning=true,Text=date+"   ·   "+title+"   ·   "+status,
                    Detail=title+Environment.NewLine+status+Environment.NewLine+Environment.NewLine+
                        String.Join(Environment.NewLine,group.Select(s=>String.IsNullOrEmpty(s.Path)?s.Reason:s.Reason+" — "+s.Path))});
            }
            string summary=run.Status;
            if(!String.IsNullOrEmpty(run.Warning))summary+=Environment.NewLine+run.Warning;
            if(run.ArchiveBytes.HasValue&&run.OriginalBytes.HasValue)
                summary+=Environment.NewLine+"До сжатия: "+Volume(run.OriginalBytes.Value)+" · ZIP: "+Volume(run.ArchiveBytes.Value);
            else if(run.OriginalBytes.HasValue&&!String.IsNullOrEmpty(run.Point))
                summary+=Environment.NewLine+"Без архивации · "+Volume(run.OriginalBytes.Value);
            if(run.CompleteChats!=null&&run.CompleteChats.Count>0)summary+=Environment.NewLine+Environment.NewLine+"Полностью скопированные чаты"+Environment.NewLine+String.Join(Environment.NewLine,run.CompleteChats);
            if(!String.IsNullOrEmpty(run.Point))summary+=Environment.NewLine+Environment.NewLine+run.Point;
            list.Items.Add(new BackupRow{Text=date+"   ·   "+run.Status,Detail=summary,Warning=!String.IsNullOrEmpty(run.Error)||!String.IsNullOrEmpty(run.Warning)});
        }
    }
    internal static void ShowRestoreJournal(IWin32Window owner,bool backup=false){
        string title=backup?"Журнал копирования":"Журнал восстановления";
        using(var window=new ClientDialog{Text=title,ClientSize=new Size(670,425),StartPosition=FormStartPosition.CenterParent}){
            var layout=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=3,Padding=new Padding(14)};
            layout.RowStyles.Add(new RowStyle(SizeType.Percent,36));layout.RowStyles.Add(new RowStyle(SizeType.Percent,64));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute,42));
            var list=new ListBox{Dock=DockStyle.Fill,AccessibleName="Операции восстановления"};
            var detail=new TextBox{Multiline=true,ReadOnly=true,Dock=DockStyle.Fill,ScrollBars=ScrollBars.Vertical,AccessibleName="Подробности восстановления"};
            var close=new CapsuleButton{Text="Закрыть",Width=104,Dock=DockStyle.Right,DialogResult=DialogResult.Cancel};
            layout.Controls.Add(list,0,0);layout.Controls.Add(detail,0,1);layout.Controls.Add(close,0,2);window.Controls.Add(layout);window.CancelButton=close;
            if(backup){
                list.AccessibleName="Операции копирования";detail.AccessibleName="Подробности копирования";
                list.DrawMode=DrawMode.OwnerDrawFixed;list.ItemHeight=list.Font.Height+5;
                list.DrawItem+=(s,e)=>{
                    if(e.Index<0)return;
                    var row=(BackupRow)list.Items[e.Index];e.DrawBackground();
                    var selected=(e.State&DrawItemState.Selected)!=0;
                    var bounds=e.Bounds;bounds.X+=5;bounds.Width-=5;
                    TextRenderer.DrawText(e.Graphics,(row.Warning?"!  ":"")+row.Text,e.Font,bounds,
                        selected?SystemColors.HighlightText:row.Warning?Slate.Error:list.ForeColor,TextFormatFlags.VerticalCenter|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPrefix);
                    if(row.Warning)using(var mark=new SolidBrush(Slate.Error))e.Graphics.FillRectangle(mark,e.Bounds.X,e.Bounds.Y+1,3,e.Bounds.Height-2);
                    e.DrawFocusRectangle();
                };
            }
            list.SelectedIndexChanged+=(s,e)=>{var item=list.SelectedItem as RestoreEntry;var row=list.SelectedItem as BackupRow;if(item!=null)detail.Text=item.Details();else if(row!=null)detail.Text=row.Detail;};
            try{
                if(backup)LoadBackupJournal(list);
                else if(Directory.Exists(WindowsPath.Io(RestoreEntry.JournalFolder))){
                    foreach(var file in WindowsPath.Files(RestoreEntry.JournalFolder,"*.json").OrderByDescending(p=>p,StringComparer.Ordinal)){
                        try{var entry=Json.Read<RestoreEntry>(file);if(entry!=null)list.Items.Add(entry);}
                        catch(Exception){list.Items.Add(new RestoreEntry{WhenUtc="",Status="Запись не читается",Problem=Path.GetFileName(file)});}
                    }
                }
                if(list.Items.Count!=0)list.SelectedIndex=0;else detail.Text=backup?"Здесь появятся результаты копирования с этого компьютера.":"Здесь появятся результаты восстановлений с этого компьютера.";
            }catch(Exception ex){detail.Text="Не удалось открыть журнал. "+ex.Message;}
            window.ShowDialog(owner);
        }
    }
}
}
