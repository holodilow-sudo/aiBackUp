param([string]$Exe=(Join-Path $PSScriptRoot '..\..\Ai BackUp.exe'))
$ErrorActionPreference='Stop'
Add-Type -AssemblyName System.Windows.Forms,System.Drawing,System.Web
[Windows.Forms.Application]::EnableVisualStyles()
$assembly=[Reflection.Assembly]::LoadFrom((Resolve-Path -LiteralPath $Exe).Path)
$formType=$assembly.GetType('AIBackup.MainForm+ProblemDialog',$true)
$script:requests=@()
$launch=[Action[string]]{param($address) $script:requests+=$address}
$dialog=[Activator]::CreateInstance($formType,[Reflection.BindingFlags]'Instance,NonPublic',$null,[object[]]@($launch.PSObject.BaseObject),$null)
try{
    $dialog.ShowInTaskbar=$false
    $dialog.Opacity=0
    $dialog.Show()
    $subject=$dialog.Controls.Find('subject',$true)[0]
    $details=$dialog.Controls.Find('details',$true)[0]
    $open=$dialog.Controls.Find('open',$true)[0]
    $copy=$dialog.Controls.Find('copy',$true)[0]
    if($open.Enabled -or $copy.Enabled){throw 'Empty form is enabled'}
    $subject.Text='Проверка + запись & #1 ?'
    $details.Text=' '
    if($open.Enabled){throw 'Blank description allowed'}
    $details.Text="Описание &labels=test+проверка %20 #1 = 7?"+[Environment]::NewLine+'Новая строка'
    if(!$open.Enabled -or !$copy.Enabled){throw 'Form cannot be submitted'}
    $open.PerformClick()
    if($requests.Count -ne 1){throw 'Expected one request'}
    $uri=[Uri]$requests[0]
    if($uri.GetLeftPart('Path') -cne 'https://github.com/holodilow-sudo/aiBackUp/issues/new' -or $uri.Fragment){throw 'Wrong target'}
    $data=[Web.HttpUtility]::ParseQueryString($uri.Query)
    $v=$assembly.GetName().Version.ToString(3)
    $os=[Environment]::OSVersion.Version.Build
    if($data.Count -ne 2 -or $data['title'] -cne ('[Ai BackUp] '+$subject.Text) -or
       $data['body'] -cne ($details.Text+[Environment]::NewLine+[Environment]::NewLine+"Ai BackUp $v  ·  Windows x64, сборка $os")){throw 'Wrong report content'}
    $details.Text='Проверка'*400
    if($open.Text -ne 'Копировать и открыть' -or $requests.Count -ne 1){throw 'Long description did not switch to clipboard mode'}
    Write-Output 'PASS problem report: blank input, user action, Russian text, special characters, version, long description. No issue posted.'
}finally{$dialog.Dispose()}
