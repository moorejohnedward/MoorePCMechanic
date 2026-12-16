$ErrorActionPreference='Continue'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
try { Set-DisplayResolution -Width 1920 -Height 1080 -Force } catch {}
"== publish folder"; Get-ChildItem out | ft Name,Length | Out-String
function Shot($n){ $b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $i=New-Object Drawing.Bitmap $b.Width,$b.Height; $g=[Drawing.Graphics]::FromImage($i); try{$g.CopyFromScreen(0,0,0,0,$i.Size)}catch{"shot: $_"}; $j=New-Object Drawing.Bitmap $i,1440,810; $en=[Drawing.Imaging.ImageCodecInfo]::GetImageEncoders()|?{$_.MimeType -eq 'image/jpeg'}; $ep=New-Object Drawing.Imaging.EncoderParameters 1; $ep.Param[0]=New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality),([long]70); $m=New-Object IO.MemoryStream; $j.Save($m,$en,$ep); $h=[Convert]::ToBase64String($m.ToArray()); for($k=0;$k -lt $h.Length;$k+=3000){ Write-Host ("IMG|$n|"+$h.Substring($k,[Math]::Min(3000,$h.Length-$k))) } }
$tmpnet="$env:TEMP\.net"
"temp .net before: " + (Test-Path "$tmpnet\MoorePCMechanic")
# attacks on the real exe: a fake DLL next to it, a startup hook, and fake parts in the old temp place
Copy-Item "$env:windir\System32\winver.exe" out\version.dll; Copy-Item "$env:windir\System32\winver.exe" out\d3dcompiler_47.dll
$env:DOTNET_STARTUP_HOOKS="C:\does-not-exist\hook.dll"
$exe="$pwd\out\MoorePCMechanic.exe"; $p=Start-Process $exe -PassThru; Start-Sleep 25
"running: " + (!$p.HasExited)
$env:DOTNET_STARTUP_HOOKS=$null
$mods=(Get-Process -Id $p.Id).Modules
"== helper DLLs"; $mods | ? { $_.ModuleName -like '*_cor3.dll' } | % { $_.FileName }
"== from the app's own or a user folder (should only be the exe)"; $mods | ? { $_.FileName -like 'D:\*' -or $_.FileName -like 'C:\Users\*' } | % { $_.FileName }
"temp .net after: " + (Test-Path "$tmpnet\MoorePCMechanic")
$A=[Windows.Automation.AutomationElement]; $T=[Windows.Automation.TreeScope]
$win=$A::RootElement.FindFirst($T::Children,(New-Object Windows.Automation.PropertyCondition($A::NameProperty,'Moore PC Mechanic')))
function El($id){ $win.FindFirst($T::Descendants,(New-Object Windows.Automation.PropertyCondition($A::AutomationIdProperty,$id))) }
$tabs=(El 'Tabs').FindAll($T::Children,(New-Object Windows.Automation.PropertyCondition($A::ControlTypeProperty,[Windows.Automation.ControlType]::TabItem)))
foreach($tb in $tabs){ $tb.GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 2; "tab ok: $($tb.Current.Name)" }
(El 'SaverTab').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 2; Shot 'a-saver'
(El 'TuneTab').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select(); Start-Sleep 2; Shot 'b-tune'
$w=$win.FindAll($T::Children,[Windows.Automation.Condition]::TrueCondition) | ? { $_.Current.ControlType.ProgrammaticName -eq 'ControlType.Window' } | % { $_.Current.Name }; "dialogs open: $w"
"== protected copy by itself, as the tasks run it"
$pf="C:\Program Files\Moore PC Mechanic"; New-Item -ItemType Directory -Force $pf | Out-Null; Copy-Item $exe "$pf\MoorePCMechanic.exe" -Force
$q=Start-Process "$pf\MoorePCMechanic.exe" '--tuneup' -PassThru; $ok=$q.WaitForExit(240000); "tune-up finished: $ok code $($q.ExitCode)"
$d="$([Environment]::GetFolderPath('MyDocuments'))\Moore PC Mechanic"
Get-Content "$d\tuneup-history.txt" -Tail 2
if(Test-Path "$d\error-log.txt"){ "ERRORS:"; Get-Content "$d\error-log.txt" }
"== protected folder"; Get-ChildItem $pf -Recurse | % { $_.FullName }
icacls "$pf\parts"
$q=Start-Process "$pf\MoorePCMechanic.exe" '--screensaver-auto' -PassThru; "screensaver run: $($q.WaitForExit(60000)) $($q.ExitCode)"
"== without admin rights"
runas /trustlevel:0x20000 "$exe --screensaver-auto"; Start-Sleep 15
Get-ChildItem "$env:LOCALAPPDATA\Moore PC Mechanic\parts" -Recurse -File -ErrorAction SilentlyContinue | % { $_.FullName }
Get-WinEvent -FilterHashtable @{LogName='Application';ProviderName='Application Error','.NET Runtime'} -MaxEvents 5 -ErrorAction SilentlyContinue | % { $_.Message.Substring(0,[Math]::Min(400,$_.Message.Length)) }
exit 0
