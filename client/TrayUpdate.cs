using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace AIBackup {
public sealed partial class MainForm {
    ToolStripItem updateItem;
    ClientUpdate.Package offered;
    DateTime nextUpdateCheck=DateTime.UtcNow.AddSeconds(12);
    Version notified;
    bool checkingRelease,offeringUpdate;
    internal void ConfirmUpdateStart(string id){
        if(ClientUpdate.Started(id))
            tray.ShowBalloonTip(7000,Program.DisplayName,"Обновление установлено. Версия "+ClientUpdate.Installed.ToString(3)+".",ToolTipIcon.Info);
    }
    void CheckUpdateTimer(){
        if(!exit&&!checkingRelease&&!offeringUpdate&&DateTime.UtcNow>=nextUpdateCheck)CheckRelease(false);
    }
    void RefreshUpdateItem(){
        updateItem.Text=checkingRelease?"Проверяем обновление…":offered==null?"Обновление":"Обновление до "+offered.Label+"…";
        updateItem.Enabled=!checkingRelease&&!offeringUpdate&&!busy&&!selectingSources&&OwnedForms.Length==0;
    }
    async void CheckRelease(bool manual){
        if(checkingRelease||offeringUpdate||exit)return;
        checkingRelease=true;RefreshUpdateItem();
        nextUpdateCheck=DateTime.UtcNow.AddHours(6);
        try{
            var latest=await Task.Run(()=>ClientUpdate.Check());
            if(IsDisposed||exit)return;
            offered=latest!=null&&latest.Version>ClientUpdate.Installed?latest:null;
            if(offered!=null){
                if(manual)OfferUpdate();
                else if(notified!=offered.Version){
                    notified=offered.Version;
                    tray.ShowBalloonTip(10000,Program.DisplayName+" · новая версия "+offered.Label,
                        "Нажмите, чтобы установить обновление.",ToolTipIcon.Info);
                }
            }else if(manual)MessageBox.Show(this,latest==null?"В GitHub пока нет опубликованных релизов.":"Установлена актуальная версия "+ClientUpdate.Installed.ToString(3)+".","Обновление");
        }catch(Exception ex){
            if(IsDisposed||exit)return;
            nextUpdateCheck=DateTime.UtcNow.AddHours(1);
            if(manual)MessageBox.Show(this,ex.Message,"Обновление");
        }finally{checkingRelease=false;if(!IsDisposed&&!exit)RefreshUpdateItem();}
    }
    async void OfferUpdate(){
        var package=offered;
        if(package==null||offeringUpdate||busy||selectingSources||OwnedForms.Length!=0||exit)return;
        offeringUpdate=true;SetBusy(true);RefreshUpdateItem();
        try{
            if(MessageBox.Show(this,"Доступна версия "+package.Label+". Скачать обновление и перезапустить Ai BackUp?",
                "Обновление",MessageBoxButtons.YesNo,MessageBoxIcon.Information)!=DialogResult.Yes)return;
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
