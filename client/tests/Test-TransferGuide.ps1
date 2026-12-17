param([string]$Client=(Join-Path $PSScriptRoot '../../Ai BackUp.exe'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing
$app=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Client).Path)
$kind=$app.GetType('AIBackup.MainForm+ChatGptGuide',$true)
$dark=$app.GetType('AIBackup.Slate',$true).GetField('Dark','Static,NonPublic')
$words=Get-Content -Encoding UTF8 -Raw -LiteralPath (Join-Path $PSScriptRoot '../TransferGuide.json') | ConvertFrom-Json
# Replace clipboard and native file chooser only in the test. No real user data needed.
$script:history=[Collections.Generic.List[string]]::new()
$script:selections=0
$copy=[Action[string]]{param($s) $script:history.Add($s)}
$choose=[Func[Windows.Forms.IWin32Window,string]]{param($owner)
    $script:selections++
    if($script:selections -gt 1){return 'export.zip'}
    return $null
}
foreach($theme in @($false,$true)){
    $dark.SetValue($null,$theme)
    $script:history.Clear()
    $script:selections=0
    $form=[Activator]::CreateInstance($kind,[Reflection.BindingFlags]'Instance,NonPublic',$null,[object[]]@($copy,$choose),$null)
    try {
        $form.StartPosition='Manual'
        $form.Location=[Drawing.Point]::new(-20000,-20000)
        $form.ShowInTaskbar=$false
        $form.Show()
        [Windows.Forms.Application]::DoEvents()
        if($script:selections -or $script:history.Count){throw 'Unexpected action when opening help'}
        $first=$form.Controls.Find('copyRequest',$true)[0]
        $second=$form.Controls.Find('copyCommand',$true)[0]
        $open=$form.Controls.Find('chooseZip',$true)[0]
        $first.PerformClick()
        if($script:history[0] -cne $words.prompt -or $first.Text -cne $words.firstDone){throw 'ChatGPT prompt'}
        $second.PerformClick()
        if($script:history[1] -cne $words.command -or $second.Text -cne $words.secondDone -or $first.Text -cne $words.copyFirst){throw 'Codex command'}
        $open.PerformClick()
        if(!$form.Visible -or $form.DialogResult -ne 'None'){throw 'Guide must stay open on cancel'}
        $open.PerformClick()
        $file=$kind.GetProperty('FileName',[Reflection.BindingFlags]'Instance,NonPublic').GetValue($form,$null)
        if($form.DialogResult -ne 'OK' -or $file -ne 'export.zip'){throw 'ZIP selection'}
    } finally {$form.Dispose()}
}
Write-Output 'Transfer guide OK in both themes'
