using System;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    void ReportProblem(){
        using(var form=new ProblemDialog(url=>{
            using(Process.Start(new ProcessStartInfo(url){UseShellExecute=true})){}
        })) form.ShowDialog(this);
    }

    sealed class ProblemDialog : ClientDialog {
        const string NewIssue="https://github.com/"+ClientUpdate.Repository+"/issues/new";
        // Keep links short enough for the Windows default browser handler.
        const int SafeUrlLength=1900;
        readonly TextBox subject,details;
        readonly Label status;
        readonly CapsuleButton copy,open;
        readonly Action<string> openBrowser;
        readonly string version="Ai BackUp "+ClientUpdate.Installed.ToString(3)+"  ·  Windows x64, сборка "+Environment.OSVersion.Version.Build;
        string IssueTitle {get{return "[Ai BackUp] "+subject.Text.Trim();}}
        string IssueBody {get{return details.Text.Trim()+"\r\n\r\n"+version;}}
        string Address(bool full){
            var url=NewIssue+"?title="+Uri.EscapeDataString(IssueTitle);
            return full?url+"&body="+Uri.EscapeDataString(IssueBody):url;
        }
        internal ProblemDialog(Action<string> launch){
            openBrowser=launch;
            Text="Сообщить о проблеме";
            ClientSize=new Size(594,453);
            StartPosition=FormStartPosition.CenterScreen;
            var grid=new TableLayoutPanel{Dock=DockStyle.Fill,ColumnCount=1,RowCount=9,Padding=new Padding(21,13,21,15)};
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent,100));
            foreach(int h in new[]{36,28,37,29})grid.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent,100));
            foreach(int h in new[]{31,47,45,43})grid.RowStyles.Add(new RowStyle(SizeType.Absolute,h));
            subject=new TextBox{Name="subject",AccessibleName="Краткое название проблемы",MaxLength=100,Dock=DockStyle.Fill,TabIndex=0};
            details=new TextBox{Name="details",AccessibleName="Описание проблемы",Multiline=true,AcceptsReturn=true,
                ScrollBars=ScrollBars.Vertical,MaxLength=4000,Dock=DockStyle.Fill,TabIndex=1};
            grid.Controls.Add(Caption("Что произошло?",CardFont),0,0);
            grid.Controls.Add(Caption("Краткое название проблемы",Font),0,1);
            grid.Controls.Add(subject,0,2);
            grid.Controls.Add(Caption("Что вы нажали, чего ожидали и что увидели вместо этого?",Font),0,3);
            grid.Controls.Add(details,0,4);
            var info=Caption(version,Font);info.ForeColor=Slate.Muted;grid.Controls.Add(info,0,5);
            var notice=Caption("Отчёт будет виден всем на GitHub. Уберите личные данные, имена чатов, пути и пароли. Журналы и файлы не прикрепляются.",Font);
            notice.AutoEllipsis=false;
            grid.Controls.Add(notice,0,6);
            status=Caption("",Font);status.AutoEllipsis=false;status.Name="status";
            grid.Controls.Add(status,0,7);
            var buttons=new Panel{Dock=DockStyle.Fill,Margin=Padding.Empty,TabIndex=2};
            copy=new CapsuleButton{Name="copy",Text="Скопировать текст",Width=175,Dock=DockStyle.Left,TabIndex=1};
            open=new CapsuleButton{Name="open",Text="Открыть на GitHub",Width=183,Primary=true,Dock=DockStyle.Right,TabIndex=0};
            var close=new CapsuleButton{Text="Закрыть",Dock=DockStyle.Right,Width=107,DialogResult=DialogResult.Cancel,TabIndex=2};
            buttons.Controls.Add(close);buttons.Controls.Add(open);buttons.Controls.Add(copy);
            grid.Controls.Add(buttons,0,8);Controls.Add(grid);CancelButton=close;
            subject.TextChanged+=(s,e)=>UpdateButtons();
            details.TextChanged+=(s,e)=>UpdateButtons();
            copy.Click+=(s,e)=>{
                if(CopyText(IssueTitle+"\r\n\r\n"+IssueBody))Message("Текст скопирован. Отчёт не отправлен.",false);
            };
            open.Click+=(s,e)=>OpenIssue();
            UpdateButtons();
        }
        void Message(string text,bool error){
            status.Text=text;status.ForeColor=error?Slate.Error:Ice;
        }
        bool CopyText(string text){
            try{Clipboard.SetText(text);return true;}
            catch(System.Runtime.InteropServices.ExternalException){
                Message("Буфер обмена занят. Повторите копирование.",true);
                return false;
            }
        }
        void UpdateButtons(){
            bool ready=!String.IsNullOrWhiteSpace(subject.Text)&&!String.IsNullOrWhiteSpace(details.Text);
            open.Enabled=copy.Enabled=ready;
            bool paste=ready&&Address(true).Length>SafeUrlLength;
            open.Text=paste?"Копировать и открыть":"Открыть на GitHub";
            Message(!ready?"Заполните оба поля. Для публикации нужен вход на GitHub.":
                paste?"Описание длинное. Вставьте его на GitHub из буфера обмена перед отправкой.":
                "В браузере проверьте текст и подтвердите создание обращения.",false);
        }
        void OpenIssue(){
            if(!open.Enabled)return;
            string url=Address(true);
            bool paste=url.Length>SafeUrlLength;
            if(paste){
                if(!CopyText(IssueBody))return;
                url=Address(false);
            }
            try{
                openBrowser(url);
                Message(paste?"Вставьте описание на GitHub клавишами Ctrl+V и подтвердите публикацию.":
                    "Подтвердите публикацию на GitHub. Если текст пропал после входа, скопируйте его здесь.",false);
            }catch(Exception){
                Message("Не удалось открыть браузер. Скопируйте текст и откройте раздел Issues в holodilow-sudo/aiBackUp.",true);
            }
        }
    }
}
}
