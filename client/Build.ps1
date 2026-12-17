$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.IO.Compression
Add-Type -AssemblyName System.IO.Compression.FileSystem
$compiler=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$outputDir=Split-Path -Parent $PSScriptRoot
$stage=[IO.Path]::Combine([IO.Path]::GetTempPath(),('AIBackup-build-'+[Guid]::NewGuid().ToString('N')))
[void][IO.Directory]::CreateDirectory($stage)
$sources=@('DirectStore.cs','DirectModels.cs','StorageLocation.cs','WindowsPath.cs','DiscoveryRuntime.cs','Sources.cs','SelectionSize.cs','AIBackup.cs','ClientWindow.cs','BlueWindow.cs','SlateTheme.cs','ClientFonts.cs','AnimatedProgress.cs','IconAnimation.cs','StorageSpeedView.cs','SoftTrayMenu.cs','GlassThemeButton.cs')
$common=@('/nologo','/platform:x64','/reference:System.Windows.Forms.dll','/reference:System.Drawing.dll','/reference:System.Web.Extensions.dll',
    '/reference:System.Security.dll','/reference:System.IO.Compression.dll')
  $sources+=@('ChatSelection.cs','ChatPicker.cs','ChatSubset.cs','CodexRestore.cs','RestoreBrowser.cs','RestoreJournal.cs','SchedulePanel.cs','ScheduledCodex.cs','ScheduledChats.cs','StorageChoices.cs','StorageLogin.cs')
$winApp=@('/target:winexe','/win32manifest:app.manifest','/win32icon:AIBackup.ico','/resource:Fonts\Inter-Regular.ttf,Inter-Regular.ttf','/resource:Fonts\Inter-SemiBold.ttf,Inter-SemiBold.ttf','/resource:Fonts\LICENSE.txt,Inter-LICENSE.txt')

function Write-Archive([string]$destination,[Collections.IDictionary]$entries){
    $archive=[IO.Compression.ZipFile]::Open($destination,[IO.Compression.ZipArchiveMode]::Create)
    try{
        foreach($name in $entries.Keys){
            [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($archive,$entries[$name],$name)
        }
    }finally{$archive.Dispose()}
}

function Publish-Artifact([string]$source,[string]$destination){
    $parent=Split-Path -Parent $destination
    [void][IO.Directory]::CreateDirectory($parent)
    $incoming=Join-Path $parent ([Guid]::NewGuid().ToString('N')+'.tmp')
    try{
        [IO.File]::Copy($source,$incoming)
        if([IO.File]::Exists($destination)){
            [IO.File]::Replace($incoming,$destination,[System.Management.Automation.Language.NullString]::Value)
        }else{[IO.File]::Move($incoming,$destination)}
    }finally{if([IO.File]::Exists($incoming)){[IO.File]::Delete($incoming)}}
}

Push-Location $PSScriptRoot
try{
    $sources+=@('BackupSkips.cs','ClientUpdate.cs','TrayUpdate.cs','TrayUpdateHint.cs','PointArchive.cs','ProblemReport.cs','ChatGptImport.cs')
    $moduleDir=Join-Path $PSScriptRoot 'Discovery'
    $runtime=Join-Path $stage 'Discovery.zip'
    $moduleFiles=[ordered]@{}
    foreach($file in Get-ChildItem -LiteralPath $moduleDir -File){
        $moduleFiles[$file.Name]=$file.FullName
    }
    Write-Archive $runtime $moduleFiles
    $exe=Join-Path $stage 'AIBackup.Client.exe'
    & $compiler @common @winApp /define:CLIENT "/resource:$runtime,AIBackup.Discovery.zip" /resource:TransferGuide.json,AIBackup.TransferGuide.json "/out:$exe" @sources
    if($LASTEXITCODE -ne 0){throw 'Client build failed.'}
    $entries=[ordered]@{
        'Ai BackUp.exe'=$exe
        'Install.cmd'=Join-Path $PSScriptRoot 'Install.cmd'
        'Install.ps1'=Join-Path $PSScriptRoot 'Install.ps1'
        'README.txt'=Join-Path $PSScriptRoot 'Client-guide.txt'
        'Inter-LICENSE.txt'=Join-Path $PSScriptRoot 'Fonts\LICENSE.txt'
    }
    $archive='AIBackup-Client-Windows-x64.zip'
    Write-Archive (Join-Path $stage $archive) $entries
    Publish-Artifact (Join-Path $stage $archive) (Join-Path $outputDir $archive)
    Publish-Artifact $exe (Join-Path $outputDir 'Ai BackUp.exe')
    try{Publish-Artifact $exe (Join-Path $PSScriptRoot 'AIBackup.Client.exe')}
    catch [IO.IOException]{Write-Warning "Built $archive. The loose executable could not be updated: $($_.Exception.Message)"}
    Write-Output (Join-Path $outputDir $archive)
    Write-Output (Join-Path $outputDir 'Ai BackUp.exe')
}finally{
    Pop-Location
    # The fresh per-build directory only contains the compiler and archive outputs, all flat files.
    foreach($file in [IO.Directory]::GetFiles($stage)){[IO.File]::Delete($file)}
    [IO.Directory]::Delete($stage)
}
