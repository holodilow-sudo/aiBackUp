$ErrorActionPreference='Stop'
$src=Split-Path -Parent $PSScriptRoot
$testDir=Join-Path ([IO.Path]::GetTempPath()) ('AiBackUp update '+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($testDir)
$csc=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$original=Get-Content -Raw -Encoding UTF8 -LiteralPath (Join-Path $src 'ClientUpdate.cs')
$full=[regex]::Match($original,'VersionText="([0-9.]+)"').Groups[1].Value
$tag=([version]$full).ToString(3)
function Compile([string]$name,[string]$version){
    $folder=Join-Path $testDir $name
    [void][IO.Directory]::CreateDirectory($folder)
    $source=Join-Path $folder 'ClientUpdate.cs'
    [IO.File]::WriteAllText($source,$original.Replace(('VersionText="'+$full+'"'),('VersionText="'+$version+'"')),[Text.UTF8Encoding]::new($true))
    $bin=Join-Path $folder 'AIBackup.Client.exe'
    & $csc /nologo /target:winexe /platform:x64 /reference:System.Windows.Forms.dll /reference:System.Web.Extensions.dll "/out:$bin" $source (Join-Path $PSScriptRoot 'UpdateHarness.cs')
    if($LASTEXITCODE){throw 'Compilation failed'}
    return $bin
}
try{
    $old=Compile 'installed client' '0.1.0.0'
    $new=Compile 'release' $full
    $install=Split-Path -Parent $old
    $renamed=Join-Path $install 'Ai BackUp.exe'
    Move-Item -LiteralPath $old -Destination $renamed
    $asset=@{name='AiBackUp-Windows-x64.exe';state='uploaded';size=(Get-Item -LiteralPath $new).Length
        browser_download_url="https://github.com/holodilow-sudo/aiBackUp/releases/download/v$tag/AiBackUp-Windows-x64.exe"
        digest='sha256:'+(Get-FileHash -LiteralPath $new).Hash.ToLowerInvariant()}
    $release=@{tag_name="v$tag";draft=$false;prerelease=$false;assets=@($asset)}
    $meta=Join-Path $testDir 'latest.json'
    function RunClient{
        [IO.File]::WriteAllText($meta,($release | ConvertTo-Json -Depth 4))
        $process=Start-Process -FilePath $renamed -ArgumentList ('"'+$meta+'" "'+$new+'"') -WindowStyle Hidden -PassThru
        try{if(!$process.WaitForExit(20000)){throw 'Client timed out'};return $process.ExitCode}finally{$process.Dispose()}
    }
    $digest=$asset.digest
    $originalHash=(Get-FileHash -LiteralPath $renamed).Hash
    $asset.digest='sha256:'+('0'*64)
    if((RunClient) -eq 0){throw 'Accepted corrupt package'}
    $asset.digest=$digest
    $trustedUrl=$asset.browser_download_url
    $asset.browser_download_url=$trustedUrl.Replace('github.com','example.org')
    if((RunClient) -eq 0){throw 'Accepted foreign repository'}
    $asset.browser_download_url=$trustedUrl
    $release.prerelease=$true
    if((RunClient) -eq 0){throw 'Accepted prerelease'}
    $release.prerelease=$false
    $release.tag_name='v0.1.0'
    if((RunClient) -eq 0){throw 'Accepted same version'}
    $release.tag_name="v$tag"
    if((Get-FileHash -LiteralPath $renamed).Hash -ne $originalHash){throw 'Rejected package changed installed client'}
    Get-ChildItem -LiteralPath $install -Filter '.aibackup-update-*.exe' | ForEach-Object {[IO.File]::Delete($_.FullName)}
    if((RunClient) -ne 0){throw (Get-Content -Raw -LiteralPath (Join-Path $install 'error.txt'))}
    $started=Join-Path $install 'started.txt'
    for($i=0;$i -lt 100;$i++){
        if((Test-Path -LiteralPath $started) -and !(Get-ChildItem -LiteralPath $install -Filter '.aibackup-update-*')){break}
        Start-Sleep -Milliseconds 200
    }
    if((Get-Content -LiteralPath $started) -ne "$full --tray"){throw 'Updated client did not restart in tray mode'}
    if((Get-FileHash -LiteralPath $renamed).Hash -ne (Get-FileHash -LiteralPath $new).Hash){throw 'Replacement verification failed'}
    if(Get-ChildItem -LiteralPath $install -Filter '.aibackup-update-*'){throw 'Update staging was not cleaned'}
    Write-Output 'PASS: checksum, source URL, stable version, existing EXE preserved on rejection, atomic replacement and tray restart.'
}finally{
    $resolved=[IO.Path]::GetFullPath($testDir)
    if([IO.Path]::GetDirectoryName($resolved) -eq [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') -and
       [IO.Path]::GetFileName($resolved) -match '^AiBackUp update [0-9a-f]{32}$'){
        for($i=0;$i -lt 20;$i++){
            try{[IO.Directory]::Delete($resolved,$true);break}
            catch [IO.IOException]{if($i -eq 19){throw};Start-Sleep -Milliseconds 200}
            catch [UnauthorizedAccessException]{if($i -eq 19){throw};Start-Sleep -Milliseconds 200}
        }
    }
}
