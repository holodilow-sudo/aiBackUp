# Run in a separate Windows PowerShell process. Only generated files are used.
param([string]$Exe=(Join-Path $PSScriptRoot '..\..\Ai BackUp.exe'))
$ErrorActionPreference='Stop'
[Console]::OutputEncoding=[Text.UTF8Encoding]::new($false)
# Simulate a host whose default redirected stdin writer emits a UTF-8 BOM.
[Console]::InputEncoding=[Text.Encoding]::UTF8
$asm=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe).Path)
$scratch=[IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\')
$dir=Join-Path $scratch ('abqa-'+[guid]::NewGuid().ToString('N'))
if(Test-Path -LiteralPath $dir){throw 'Test directory already exists'}
function Get-VolumeFile([string]$point){
    $folder='\\?\'+[IO.Path]::GetFullPath((Join-Path $point 'archives'))
    $volumes=[IO.Directory]::GetFiles($folder,'*.zip')
    if($volumes.Count -ne 1){throw 'Expected one test volume'}
    return $volumes[0]
}
$source=Join-Path $dir 'source'
$share=Join-Path $dir 'store'
$env:USERPROFILE=Join-Path $dir 'user'
$env:APPDATA=Join-Path $env:USERPROFILE 'Roaming'
$env:LOCALAPPDATA=Join-Path $env:USERPROFILE 'Local'
$env:CODEX_HOME=Join-Path $env:USERPROFILE '.codex'
$env:CODEX_SQLITE_HOME=$env:CODEX_HOME
[AIBackup.Settings]::Home=Join-Path $dir 'settings'
[void][IO.Directory]::CreateDirectory($source)
[void][IO.Directory]::CreateDirectory($share)
$s=[AIBackup.Settings]::new()
$s.IncludeCodex=$false
$s.IncludeExports=$false
$s.WaitForCodex=$false
$s.Share=$share
$s.WorkFolders.Add($source)
$s.ClientId='qa'
$pol=[AIBackup.BackupPolicy]::new()
$none=[Threading.CancellationToken]::None
$noop=[Action[string]]{param($msg)}
$final=''
$first=Join-Path $source 'важное.txt'
[IO.File]::WriteAllText($first,'Рабочие данные')
[void][AIBackup.DirectStore]::Backup($s,$noop,$none,[ref]$final,$null,$pol)
$marker=Join-Path $final 'complete.json'
$store=[IO.Path]::GetDirectoryName($final)
$old=([AIBackup.DirectStore]::OwnPoints($s))[0]
$markerHash=(Get-FileHash -LiteralPath $marker).Hash
$slot=$s.GetType().GetField('ScheduledSlot',[Reflection.BindingFlags]'Instance,NonPublic')
$script:failed=0
$script:ran=0
function Test-Case([string]$Name,[scriptblock]$Body){
 $script:ran++
 try{& $Body;Write-Output "PASS $Name"}
 catch{$script:failed++;Write-Output ("FAIL "+$Name+' / '+$_.Exception.GetBaseException().Message+' line '+$_.InvocationInfo.ScriptLineNumber)}
}
function Assert-Case([bool]$ok,[string]$message){if(!$ok){throw $message}}
function Invoke-BackupTrial($callback=$null,$progress=$noop,$token=$none){
 $script:resultPath=''
 $script:problem=$null
 $script:resultManifest=$null
 try{$script:resultManifest=[AIBackup.DirectStore]::Backup($s,$progress,$token,[ref]$script:resultPath,$callback,$pol)}
 catch{$script:problem=$_.Exception.GetBaseException()}
}
function Test-NoPublication([string]$label,$action){
 Test-Case $label {
    $previous=@([AIBackup.DirectStore]::OwnPoints($s)).Count
    $script:didInject=$false
    $script:injectedOK=$false
    $script:before=@([IO.Directory]::GetDirectories($store,'.partial_*'))
    $cb=[Action[AIBackup.CopyProgress]]{param($p)
      if(!$script:didInject -and $p.Phase -eq 'Завершаем резервную копию'){
        $script:didInject=$true
        $tmp=[IO.Directory]::GetDirectories($store,'.partial_*') | Where-Object {$_ -notin $script:before} | Select-Object -First 1
        & $action $tmp
        $script:injectedOK=$true
      }
    }
    $script:cts=[Threading.CancellationTokenSource]::new()
    try{Invoke-BackupTrial $cb $noop $script:cts.Token}finally{$script:cts.Dispose()}
    Assert-Case ($script:didInject -and $script:injectedOK) 'fault not injected'
    Assert-Case ($null -ne $script:problem) 'published despite failure'
    Assert-Case (@([AIBackup.DirectStore]::OwnPoints($s)).Count -eq $previous) 'extra recovery point'
 }
}
Test-NoPublication 'cancel at commit' {param($tmp) $script:cts.Cancel()}
Test-NoPublication 'missing ZIP at commit' {param($tmp) $v=Get-VolumeFile $tmp;[IO.File]::Move($v,(Join-Path $dir 'detached.zip'))}
Test-NoPublication 'corrupt manifest at commit' {param($tmp) [IO.File]::WriteAllText((Join-Path $tmp 'manifest.json'),'{}')}
Test-NoPublication 'inaccessible completion marker' {param($tmp) [void][IO.Directory]::CreateDirectory((Join-Path $tmp 'complete.json'))}
Test-NoPublication 'truncated ZIP at commit' {param($tmp) $v=Get-VolumeFile $tmp;[IO.File]::WriteAllText($v,'truncated')}
Test-NoPublication 'changed same size ZIP at commit' {param($tmp)
 $v=Get-VolumeFile $tmp
 $b=[IO.File]::ReadAllBytes($v)
 $b[0]=0
 [IO.File]::WriteAllBytes($v,$b)
 [IO.File]::SetLastWriteTimeUtc($v,[DateTime]::UtcNow.AddSeconds(-5))
}
Test-Case 'staging cleanup blocked after verified copy' {
 $script:held=$null
 $stage=[AIBackup.Sqlite].GetField('StagingRoot',[Reflection.BindingFlags]'Static,NonPublic').GetValue($null)
 Assert-Case ($stage.StartsWith($dir+'\')) 'wrong test root'
 $cb=[Action[AIBackup.CopyProgress]]{param($p)
   if($p.Phase -eq 'Завершаем резервную копию'){
      $item=[IO.Directory]::GetFiles($stage,'важное.txt',[IO.SearchOption]::AllDirectories)[0]
      $script:held=[IO.File]::Open($item,'Open','Read','Read')
   }
 }
 try{
    Invoke-BackupTrial $cb
    Assert-Case ($null -ne $script:held) 'test lock missing'
    Assert-Case ($null -eq $script:problem) ('reported failure after commit: '+$script:problem.Message)
    $log=$asm.GetType('AIBackup.BackupRun').GetMethod('Save',[Reflection.BindingFlags]'Static,NonPublic')
    $log.Invoke($null,@($script:resultManifest,$script:resultPath,$null))
    $record=Get-Content -Raw -Encoding UTF8 (Join-Path $dir 'settings\backup-log\*.json') | ConvertFrom-Json
    Assert-Case ($record.Point -and $record.Warning -and !$record.Error) 'missing cleanup warning'
    [AIBackup.Engine]::Verify($script:resultPath,$script:resultManifest,$none)
 }finally{if($script:held){$script:held.Dispose()}}
}
Test-Case 'no duplicate for a healthy scheduled slot' {
 $slot.SetValue($s,'test-slot-healthy')
 try{
    Invoke-BackupTrial
    $previous=$script:resultPath
    Assert-Case (!$script:problem) 'first run error'
    Invoke-BackupTrial
    Assert-Case (!$script:problem -and $previous -eq $script:resultPath) 'duplicated a valid point'
 }finally{$slot.SetValue($s,$null)}
}
Test-Case 'same scheduled slot with a damaged archive' {
 $slot.SetValue($s,'test-slot-01')
 try{
    Invoke-BackupTrial
    $previous=$script:resultPath
    $zip=Get-VolumeFile $previous
    [IO.File]::WriteAllText($zip,'broken')
    Invoke-BackupTrial
    Assert-Case ($null -eq $script:problem -and $previous -ne $script:resultPath) 'returned broken backup as success'
    [AIBackup.Engine]::Verify($script:resultPath,$script:resultManifest,$none)
 }finally{$slot.SetValue($s,$null)}
}
Test-Case 'malformed number in old manifest' {
 $bad=Join-Path $store '20251212T121212Z_invalid_00000011'
 [void][IO.Directory]::CreateDirectory($bad)
 $path=Join-Path $bad 'manifest.json'
 [IO.File]::WriteAllText($path,'{"Files":[],"CreatedUtc":"invalid","Format": "xyz"}')
 $h=(Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant()
 [IO.File]::WriteAllText((Join-Path $bad 'complete.json'),('{"ManifestSha256":"'+$h+'"}'))
 try{Invoke-BackupTrial;Assert-Case (!$script:problem) ("old invalid manifest blocked a fresh backup: "+$script:problem.Message)}
 finally{[IO.Directory]::Move($bad,(Join-Path $dir 'invalid-meta'))}
}
Test-Case 'malformed optional SQLite file with healthy data' {
 $db=Join-Path $source 'bad.db'
 [IO.File]::WriteAllBytes($db,[Text.Encoding]::ASCII.GetBytes("SQLite format 3`0"+('z'*600)))
 try{Invoke-BackupTrial;Assert-Case (!$script:problem -and $script:resultManifest.Skipped.Count -eq 1 -and $script:resultManifest.Files.Count -eq 1) ('database blocks healthy file or silent loss: '+$script:problem.Message)}
 finally{[IO.File]::Move($db,(Join-Path $dir 'bad.db'))}
}
Test-Case 'disappearing source before read' {
 $gone=Join-Path $source 'gone.txt';[IO.File]::WriteAllText($gone,'a')
 $g=[Action[string]]{param($msg) if($msg.EndsWith('gone.txt')){[IO.File]::Move($gone,(Join-Path $dir 'gone.txt'))}}
 Invoke-BackupTrial $null $g
 Assert-Case (!$script:problem -and $script:resultManifest.Skipped.Count -eq 1 -and $script:resultManifest.Files.Count -eq 1) ('failed to retain healthy file: '+$script:problem.Message)
}
Test-Case 'all files locked' {
 $lock=[IO.File]::Open($first,'Open','ReadWrite','None')
 try{Invoke-BackupTrial;Assert-Case ($script:problem.GetType().Name -eq 'NoFilesCopied') 'reported success with no files'}finally{$lock.Dispose()}
}
Test-Case 'missing source folder' {
 $s.WorkFolders[0]=Join-Path $dir 'missing'
 try{Invoke-BackupTrial;Assert-Case ($script:problem.GetType().Name -eq 'NoFilesCopied') 'reported success with missing source'}finally{$s.WorkFolders[0]=$source}
}
Test-Case 'malformed storage or offline storage' {
 foreach($bad in @('',(Join-Path $dir 'offline'),$first)){
   $s.Share=$bad
   try{Invoke-BackupTrial;Assert-Case ($null -ne $script:problem) 'accepted offline destination'}finally{$s.Share=$share}
 }
}
Test-Case 'lost write permission on test destination only' {
 $folder=Join-Path $dir 'no-write'
 [void][IO.Directory]::CreateDirectory($folder)
 $s.Share=$folder
 $sid=[Security.Principal.WindowsIdentity]::GetCurrent().User.Value
 $acl=[IO.Directory]::GetAccessControl($folder)
 $deny=[Security.AccessControl.FileSystemAccessRule]::new([Security.Principal.SecurityIdentifier]::new($sid),'CreateDirectories, CreateFiles','Deny')
 $new=[IO.Directory]::GetAccessControl($folder)
 $new.AddAccessRule($deny)
 [IO.Directory]::SetAccessControl($folder,$new)
 try{Invoke-BackupTrial;Assert-Case ($script:problem -is [UnauthorizedAccessException]) ('expected access denied: '+$script:problem.Message)}
 finally{[IO.Directory]::SetAccessControl($folder,$acl);$s.Share=$share}
}
Test-Case 'cancel during SHA-256' {
 $cts=[Threading.CancellationTokenSource]::new()
 $cb=[Action[AIBackup.CopyProgress]]{param($p) if($p.VerifyingFiles){$cts.Cancel()}}
 try{Invoke-BackupTrial $cb $noop $cts.Token;Assert-Case ($script:problem -is [OperationCanceledException]) ('expected cancellation: '+$script:problem.Message)}finally{$cts.Dispose()}
}
Test-Case 'baseline intact and retry restores' {
 Assert-Case ((Get-FileHash -LiteralPath $marker).Hash -eq $markerHash) 'first changed'
 [AIBackup.DirectStore]::Recover($s,$old,(Join-Path $dir 'first-restored'),$noop,$none)
 $saved=Join-Path $dir 'first-restored/work_01/важное.txt'
 Assert-Case ([IO.File]::ReadAllText($saved) -eq 'Рабочие данные') 'wrong baseline bytes'
 Invoke-BackupTrial
 Assert-Case ($null -eq $script:problem) ('retry error: '+$script:problem.Message)
 [AIBackup.Engine]::Verify($script:resultPath,$script:resultManifest,$none)
}
Test-Case 'scheduled ZIP on, files, back to ZIP and manual override' {
 Assert-Case $s.Calendar.ArchiveZip 'ZIP must be on by default'
 $pol.Kind='incremental'
 try{
    foreach($mode in @('default','loose','zipped','manual')){
        $s.Calendar.ArchiveZip=$mode -in @('default','zipped')
        if($mode -eq 'manual'){$slot.SetValue($s,$null)}else{$slot.SetValue($s,'zip-'+$mode)}
        Invoke-BackupTrial
        Assert-Case ($null -eq $script:problem) ('backup failed: '+$script:problem.Message)
        $point=$script:resultPath
        $zip=$mode -ne 'loose'
        Assert-Case (($script:resultManifest.Format -eq 2) -eq $zip) ('wrong format for '+$mode)
        Assert-Case ([IO.Directory]::Exists((Join-Path $point 'archives')) -eq $zip) 'archive mismatch'
        Assert-Case ([IO.Directory]::Exists((Join-Path $point 'work_01')) -ne $zip) 'payload mismatch'
        [AIBackup.Engine]::Verify($point,$script:resultManifest,$none)
        $dest=Join-Path $dir ('restored-'+$mode)
        [AIBackup.Engine]::Restore($point,$dest,$noop,$none)
        Assert-Case ([IO.File]::ReadAllText((Join-Path $dest 'work_01/важное.txt')) -eq 'Рабочие данные') ('restore failed: '+$mode)
    }
 }finally{$slot.SetValue($s,$null);$s.Calendar.ArchiveZip=$true;$pol.Kind='full'}
}
Write-Output "Total $script:ran failed $script:failed"
if($script:failed){throw "Backup tests failed. Inspect $dir"}
$resolved=(Resolve-Path -LiteralPath $dir).ProviderPath
if($resolved -ne $dir -or [IO.Path]::GetDirectoryName($resolved) -ne $scratch -or
   [IO.Path]::GetFileName($resolved) -notmatch '^abqa-[a-f0-9]{32}$'){throw 'Invalid test directory'}
[IO.Directory]::Delete(('\\?\'+$resolved),$true)
