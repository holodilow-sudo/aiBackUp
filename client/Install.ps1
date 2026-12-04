param([ValidateSet('Client')][string]$Role='Client',[switch]$UseDefaults)
$ErrorActionPreference='Stop'
try {
    if(-not [Environment]::Is64BitOperatingSystem){throw 'Требуется Windows x64.'}
    $release=(Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -Name Release).Release
    if($release -lt 528040){throw 'Требуется .NET Framework 4.8.'}
    $session=(Get-Process -Id $PID).SessionId
    $running=Get-Process -Name 'AIBackup','AIBackup.Client','Ai BackUp' -ErrorAction SilentlyContinue | Where-Object SessionId -eq $session
    if($running){throw 'Дождитесь завершения копирования, выберите «Выход» в меню значка Ai BackUp в трее и повторите установку.'}
    $dir=Join-Path $env:LOCALAPPDATA 'AIBackup\Client'
    [void][IO.Directory]::CreateDirectory($dir)
    $exe=Join-Path $dir 'Ai BackUp.exe'
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'Ai BackUp.exe') -Destination $exe -Force
    $shell=New-Object -ComObject WScript.Shell
    $programs=[Environment]::GetFolderPath('Programs')
    $link=$shell.CreateShortcut((Join-Path $programs 'Ai BackUp.lnk'))
    $link.TargetPath=$exe
    $link.WorkingDirectory=$dir
    $link.Save()
    $legacy=Join-Path $programs 'AI Backup - Client.lnk'
    if(Test-Path -LiteralPath $legacy){
        $old=$shell.CreateShortcut($legacy)
        if($old.TargetPath -eq (Join-Path $dir 'AIBackup.Client.exe')){Remove-Item -LiteralPath $legacy}
    }
    Start-Process -FilePath $exe -ArgumentList '--install','--tray' -WindowStyle Hidden
} catch {Write-Error $_;exit 1}
