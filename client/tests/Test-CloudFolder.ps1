param([string]$Client=(Join-Path $PSScriptRoot '../../Ai BackUp.exe'),[string]$Screenshots)
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Client).Path)
$kind=$app.GetType('AIBackup.StorageLocation',$true)
$dark=$app.GetType('AIBackup.Slate',$true).GetField('Dark','Static,NonPublic')
$dest=$kind.GetMethod('Destination',[Reflection.BindingFlags]'Static,NonPublic')
$drive=$kind.GetMethod('MyDrive',[Reflection.BindingFlags]'Static,NonPublic')
$mounted=$kind.GetMethod('MountedFolder',[Reflection.BindingFlags]'Static,NonPublic')
$url='https://drive.google.com/drive/my-drive'
foreach($page in @($url,'https://DRIVE.GOOGLE.COM/drive/u/0/folders/test?usp=sharing',
    'https://docs.google.com/document/d/test','drive.google.com','\\drive.google.com@SSL\DavWWWRoot\drive\my-drive')){
    try { $null=$dest.Invoke($null,@($page,1));throw 'Website accepted' }
    catch {if($_.Exception.GetBaseException().Message -notmatch 'Google'){throw}}
}
if($dest.Invoke($null,@('https://dav.example.org:8443/path%20a',1)) -ne '\\dav.example.org@SSL@8443\DavWWWRoot\path a'){throw 'WebDAV path'}
if($dest.Invoke($null,@('\\test-server\backups',2)) -ne '\\test-server\backups'){throw 'NAS path'}
$root=[IO.Directory]::CreateDirectory((Join-Path ([IO.Path]::GetTempPath()) ('drive-check-'+[guid]::NewGuid().ToString('N')))).FullName
$old=[AIBackup.Settings]::Home
try {
    [AIBackup.Settings]::Home=$root
    try { $null=$mounted.Invoke($null,@($root,'Google Drive'));throw 'Virtual root accepted' }
    catch {if($_.Exception.GetBaseException() -isnot [IO.DirectoryNotFoundException]){throw}}
    foreach($name in @('My Drive','Мой диск')){
        $folder=[IO.Directory]::CreateDirectory((Join-Path $root $name))
        if($drive.Invoke($null,@($root)) -ne $folder.FullName){throw 'Localized Drive folder'}
        if($mounted.Invoke($null,@($root,'Google Drive')) -ne $folder.FullName){throw 'Drive root not corrected'}
        if($mounted.Invoke($null,@($root,'Backup')) -ne $root){throw 'Ordinary volume changed'}
        if($dest.Invoke($null,@($folder.FullName,1)) -ne $folder.FullName){throw 'Explicit folder changed'}
        $folder.Delete()
    }
    $folder=[IO.Directory]::CreateDirectory((Join-Path $root 'Мой диск\Резервные копии'))
    function Save-DialogFrame($form,$state){
        if(!$Screenshots){return}
        $form.Refresh()
        $image=[Drawing.Bitmap]::new($form.Width,$form.Height)
        try {
            $form.DrawToBitmap($image,[Drawing.Rectangle]::new(0,0,$form.Width,$form.Height))
            $image.Save((Join-Path $Screenshots "$theme-$state.png"),[Drawing.Imaging.ImageFormat]::Png)
        }finally{$image.Dispose()}
    }
    foreach($theme in @('light','dark')){
        $settings=[AIBackup.Settings]::new()
        $main=[AIBackup.MainForm]::new($settings,$false,$true)
        $dark.SetValue($null,$theme -eq 'dark')
        $timer=[Windows.Forms.Timer]::new()
        try {
            $main.StartPosition='Manual'
            $main.Location=[Drawing.Point]::new(-20000,-20000)
            $main.ShowInTaskbar=$false
            $main.Show()
            $script:err=$null
            $script:started=$false
            $script:deadline=(Get-Date).AddSeconds(10)
            $timer.Interval=75
            $timer.add_Tick({
                $dialog=$main.OwnedForms | Select-Object -First 1
                if(!$dialog){return}
                try {
                    if($dialog.Text -ne 'Облачная папка'){throw 'Unexpected cloud window'}
                    if((Get-Date) -gt $script:deadline){throw 'Cloud dialog timeout'}
                    if($script:started){return}
                    $address=$dialog.Controls.Find('storageAddress',$true)[0]
                    $login=$dialog.Controls.Find('storageUser',$true)[0]
                    $secret=$dialog.Controls.Find('storagePassword',$true)[0]
                    $remember=$dialog.Controls.Find('rememberPassword',$true)[0]
                    $browse=$dialog.Controls.Find('storageBrowse',$true)[0]
                    $connect=$dialog.Controls.Find('connectStorage',$true)[0]
                    $status=$dialog.Controls.Find('connectionStatus',$true)[0]
                    if($secret.Visible -or !$browse.Visible -or $connect.Enabled -or $status.Text){throw 'Empty folder'}
                    if($connect.Top -ne $dialog.CancelButton.Top -or $connect.Right -gt $dialog.CancelButton.Left){throw 'Cloud actions overlap or wrap'}
                    $compact=$dialog.Height
                    Save-DialogFrame $dialog 'start'
                    $address.Text='https://dav.example.org/folder'
                    if(!$secret.Visible -or $dialog.Height -le $compact){throw 'WebDAV login missing'}
                    $login.Text='test'
                    $secret.Text='test'
                    $remember.Checked=$true
                    Save-DialogFrame $dialog 'dav'
                    $address.Text=$url
                    if($login.Text -or $secret.Text -or $remember.Checked -or $secret.Visible -or $dialog.Height -ne $compact -or $connect.Enabled -or $status.Text -notmatch 'Google'){throw 'Drive website accepted or retained credentials'}
                    if($status.Height -lt $status.Font.Height -or $status.Bottom -gt $connect.Parent.Top){throw 'Clipped status'}
                    Save-DialogFrame $dialog 'google'
                    $address.Text=$folder.FullName
                    if(!$connect.Enabled -or $secret.Visible -or $status.Text){throw 'Folder mode'}
                    Save-DialogFrame $dialog 'folder'
                    $script:started=$true
                    $connect.PerformClick()
                } catch {
                    $script:err=$_
                    $timer.Stop()
                    $dialog.Close()
                }
            })
            $timer.Start()
            $main.Controls.Find('storageCloud',$true)[0].PerformClick()
            if($script:err){throw $script:err}
            if($settings.Share -ne $folder.FullName -or $settings.StorageIndex -ne 1){throw 'Cloud folder not selected'}
            if([IO.Directory]::GetFileSystemEntries($folder.FullName).Count){throw 'Folder changed during probe'}
        } finally {$timer.Dispose();$main.Dispose()}
    }
    Write-Output 'Cloud folder OK in both themes. Google website blocked, WebDAV and network paths preserved.'
} finally {
    [AIBackup.Settings]::Home=$old
    [IO.Directory]::Delete($root,$true)
}
