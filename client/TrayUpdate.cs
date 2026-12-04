using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    ToolStripItem updateItem;
    ClientUpdate.Package offered;
    DateTime nextUpdateCheck=DateTime.UtcNow.AddSeconds(12);
    Version notified;
    TrayUpdateHint updateHint;
    DateTime nextHintOnHover;
    bool checkingRelease,offeringUpdate;
    void CloseUpdateHint(){
        if(updateHint!=null)updateHint.Close();
    }
    void ShowUpdateHint(){
        if(offered==null||exit||offeringUpdate||busy||selectingSources||OwnedForms.Length!=0||updateHint!=null||
            (tray.ContextMenuStrip!=null&&tray.ContextMenuStrip.Visible))return;
        var hint=new TrayUpdateHint(offered.Label,()=>OfferUpdate(Screen.FromPoint(Cursor.Position)));
        updateHint=hint;
        hint.FormClosed+=(s,e)=>{updateHint=null;nextHintOnHover=DateTime.UtcNow.AddSeconds(3);};
        hint.Present(TrayUpdateHint.IconBounds(tray));
        notified=offered.Version;
    }
    internal void ConfirmUpdateStart(string id){
        if(ClientUpdate.Started(id))
            tray.ShowBalloonTip(7000,Program.DisplayName,"Обновление установлено. Версия "+ClientUpdate.Installed.ToString(3)+".",ToolTipIcon.Info);
    }
    void CheckUpdateTimer(){
        if(busy||selectingSources||OwnedForms.Length!=0)CloseUpdateHint();
        else if(offered!=null&&notified!=offered.Version)ShowUpdateHint();
        if(!exit&&!checkingRelease&&!offeringUpdate&&DateTime.UtcNow>=nextUpdateCheck)CheckRelease(false);
    }
    void RefreshUpdateItem(){
        updateItem.Text=checkingRelease?"Проверяем обновление…":offered==null?"Обновление":"Обновить до "+offered.Label+"…";
        updateItem.Enabled=!checkingRelease&&!offeringUpdate&&!busy&&!selectingSources&&OwnedForms.Length==0;
    }
    async void CheckRelease(bool manual){
        if(checkingRelease||offeringUpdate||exit)return;
        var screen=Screen.FromPoint(Cursor.Position);
        checkingRelease=true;RefreshUpdateItem();
        nextUpdateCheck=DateTime.UtcNow.AddHours(6);
        try{
            var latest=await Task.Run(()=>ClientUpdate.Check());
            if(IsDisposed||exit)return;
            offered=latest!=null&&latest.Version>ClientUpdate.Installed?latest:null;
            if(offered!=null){
                if(manual)OfferUpdate(screen);
                else if(notified!=offered.Version)ShowUpdateHint();
            }else if(manual)MessageBox.Show(this,latest==null?"В GitHub пока нет опубликованных релизов.":"Установлена актуальная версия "+ClientUpdate.Installed.ToString(3)+".","Обновление");
        }catch(Exception ex){
            if(IsDisposed||exit)return;
            nextUpdateCheck=DateTime.UtcNow.AddHours(1);
            if(manual)MessageBox.Show(this,ex.Message,"Обновление");
        }finally{checkingRelease=false;if(!IsDisposed&&!exit)RefreshUpdateItem();}
    }
    async void OfferUpdate(Screen screen){
        var package=offered;
        if(package==null||offeringUpdate||busy||selectingSources||OwnedForms.Length!=0||exit)return;
        CloseUpdateHint();
        offeringUpdate=true;SetBusy(true);RefreshUpdateItem();
        try{
            using(var dialog=new ClientDialog{
                Text="Обновление Ai BackUp",ClientSize=new System.Drawing.Size(440,126),
                StartPosition=FormStartPosition.Manual,Location=screen.WorkingArea.Location
            }){
                var message=new Label{Dock=DockStyle.Fill,Padding=new Padding(16,12,16,0),
                    Text="Доступна версия "+package.Label+".\nПосле загрузки Ai BackUp перезапустится."};
                var actions=new FlowLayoutPanel{Dock=DockStyle.Bottom,Height=50,Padding=new Padding(8,0,8,6),
                    FlowDirection=FlowDirection.RightToLeft,WrapContents=false};
                var install=new CapsuleButton{Text="Обновить",Primary=true,Width=116,Height=34,DialogResult=DialogResult.OK};
                var later=new CapsuleButton{Text="Позже",Width=96,Height=34,DialogResult=DialogResult.Cancel};
                actions.Controls.Add(install);
                actions.Controls.Add(later);
                dialog.Controls.Add(message);
                dialog.Controls.Add(actions);
                dialog.AcceptButton=install;
                dialog.CancelButton=later;
                dialog.Load+=(sender,e)=>{
                    var area=screen.WorkingArea;
                    dialog.Location=new System.Drawing.Point(area.Left+(area.Width-dialog.Width)/2,
                                                            area.Top+(area.Height-dialog.Height)/2);
                };
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
            }
            updateItem.Text="Загружаем обновление…";
            string id=await Task.Run(()=>ClientUpdate.Download(package));
            if(IsDisposed||exit)return;
            bool hidden=!Visible;
            await Task.Run(()=>ClientUpdate.HandOff(id,hidden));
            exit=true;Close();
        }catch(Exception e){
            if(!IsDisposed&&!exit)MessageBox.Show(this,"Не удалось обновить Ai BackUp.\n"+e.Message,"Обновление");
        }finally{offeringUpdate=false;if(!IsDisposed&&!exit){SetBusy(false);RefreshUpdateItem();}}
    }
}
}
