$ErrorActionPreference='Continue'
Add-Type -AssemblyName UIAutomationClient,UIAutomationTypes,System.Drawing,System.Windows.Forms
try { Set-DisplayResolution -Width 1920 -Height 1080 -Force } catch { "res: $_" }
New-Item -ItemType Directory -Force shots | Out-Null
function Shot($n){ $b=[System.Windows.Forms.Screen]::PrimaryScreen.Bounds; $i=New-Object Drawing.Bitmap $b.Width,$b.Height; $g=[Drawing.Graphics]::FromImage($i); try{$g.CopyFromScreen(0,0,0,0,$i.Size)}catch{"shot: $_"}; $j=New-Object Drawing.Bitmap $i,1440,810; $en=[Drawing.Imaging.ImageCodecInfo]::GetImageEncoders()|?{$_.MimeType -eq 'image/jpeg'}; $ep=New-Object Drawing.Imaging.EncoderParameters 1; $ep.Param[0]=New-Object Drawing.Imaging.EncoderParameter ([Drawing.Imaging.Encoder]::Quality),([long]72); $m=New-Object IO.MemoryStream; $j.Save($m,$en,$ep); $h=[Convert]::ToBase64String($m.ToArray()); for($k=0;$k -lt $h.Length;$k+=3000){ Write-Host ("IMG|$n|"+$h.Substring($k,[Math]::Min(3000,$h.Length-$k))) }; "shot $n $($b.Width)x$($b.Height)" }
Get-NetAdapter -IncludeHidden | ft Name,Status,InterfaceDescription | Out-String
Get-NetIPAddress -AddressFamily IPv4 | ft InterfaceAlias,IPAddress,AddressState | Out-String
# Stand-in for Tailscale: a spare adapter with that name and an address in its range
$ad = Get-NetAdapter -IncludeHidden | ? { $_.Name -like 'vEthernet*' } | select -First 1
if(!$ad){ try{ New-VMSwitch -Name ts -SwitchType Internal | Out-Null; $ad=Get-NetAdapter -Name 'vEthernet (ts)' }catch{"switch: $_"} }
if($ad){ Rename-NetAdapter -Name $ad.Name -NewName 'Tailscale'; New-NetIPAddress -InterfaceAlias Tailscale -IPAddress 100.100.1.1 -PrefixLength 32 | Out-Null }
Start-Sleep 4
powercfg /change standby-timeout-ac 30
$exe="$pwd\out\MoorePCMechanic.exe"
$p=Start-Process $exe -PassThru
$A=[Windows.Automation.AutomationElement]; $T=[Windows.Automation.TreeScope]
Start-Sleep 25
$win=$A::RootElement.FindFirst($T::Children,(New-Object Windows.Automation.PropertyCondition($A::NameProperty,'Moore PC Mechanic')))
"window: $($win.Current.Name) pid $($p.Id) exited $($p.HasExited)"
function El($id){ $win.FindFirst($T::Descendants,(New-Object Windows.Automation.PropertyCondition($A::AutomationIdProperty,$id))) }
function Click($id){ $e=El $id; $o=$null; if($e.TryGetCurrentPattern([Windows.Automation.TogglePattern]::Pattern,[ref]$o)){$e.SetFocus(); Start-Sleep -m 400; [System.Windows.Forms.SendKeys]::SendWait(' ')} else {$e.GetCurrentPattern([Windows.Automation.InvokePattern]::Pattern).Invoke()}; "clicked $id" }
function Txt($id){ "$id = " + (El $id).Current.Name }
(El 'SaverTab').GetCurrentPattern([Windows.Automation.SelectionItemPattern]::Pattern).Select()
Start-Sleep 3; Shot '1-first'
'SaverNow','SaverAwakeInfo','SaverRemoteInfo' | % { Txt $_ }
Click 'SaverAutoCheck'; Click 'BtnSaverSave'; Start-Sleep 8
'SaverNow','SaverStatus','SaverSaveInfo','SaverAwakeInfo' | % { Txt $_ }
Shot '2-saved'
schtasks /Query /TN "Moore PC Mechanic\Screensaver schedule" /V /FO LIST
Click 'SaverRemoteCheck'; Start-Sleep 15
'SaverStatus','SaverRemoteInfo' | % { Txt $_ }
netsh advfirewall firewall show rule name="Moore PC Mechanic screensaver remote" verbose
schtasks /Query /TN "Moore PC Mechanic\Screensaver remote" /V /FO LIST | select-string 'Status|Last Result|Run As|Task To Run'
Get-Process MoorePCMechanic | ft Id,StartTime,WorkingSet64 | Out-String
Click 'BtnSaverLink'; Start-Sleep 2; Shot '3-link'
(El 'BtnSaverNewKey').SetFocus(); $sv=(El 'SaverLog'); try{$sv.GetCurrentPattern([Windows.Automation.ScrollItemPattern]::Pattern).ScrollIntoView()}catch{}
[System.Windows.Forms.SendKeys]::SendWait('{PGDN}'); Start-Sleep 1
$sc=(El 'SaverTab').FindFirst($T::Descendants,(New-Object Windows.Automation.PropertyCondition($A::ClassNameProperty,'ScrollViewer')))
try{ $sc.GetCurrentPattern([Windows.Automation.ScrollPattern]::Pattern).SetScrollPercent(-1,100)}catch{"scroll: $_"}
Start-Sleep 1; Shot '4-link-bottom'
$key=(Get-Content "$env:LOCALAPPDATA\Moore PC Mechanic\screensaver-remote-key.txt").Trim()
$u="http://100.100.1.1:8791/$key"
curl.exe -s -m 10 "$u/" -o shots/phone-before.html -w "GET %{http_code}`n"
curl.exe -s -m 20 -X POST -H "Content-Length: 0" "$u/on" -o NUL -w "ON %{http_code}`n"
Start-Sleep 1
curl.exe -s -m 10 "$u/" -o shots/phone-on.html -w "GET %{http_code}`n"
Get-Process | ? { $_.ProcessName -like '*.scr' } | ft Id,ProcessName,SessionId | Out-String
Shot '5-saver-running'
curl.exe -s -m 20 -X POST -H "Content-Length: 0" "$u/off" -o NUL -w "OFF %{http_code}`n"
Start-Sleep 6
curl.exe -s -m 10 "$u/" -o shots/phone-off.html -w "GET %{http_code}`n"
curl.exe -s -m 5 "http://127.0.0.1:8791/$key/" -o NUL -w "via 127.0.0.1 (should be 000) %{http_code}`n"
Shot '6-after-off'
"--- unplug: turn phone page off"
Click 'SaverRemoteCheck'; Start-Sleep 12
Txt 'SaverStatus'
curl.exe -s -m 5 "$u/" -o NUL -w "after off (should be 000) %{http_code}`n"
Get-Process MoorePCMechanic | ft Id | Out-String
netsh advfirewall firewall show rule name="Moore PC Mechanic screensaver remote"
Click 'SaverAwakeCheck'; Click 'SaverAutoCheck'; Click 'BtnSaverSave'; Start-Sleep 8
'SaverStatus','SaverAwakeInfo','SaverSaveInfo' | % { Txt $_ }
schtasks /Query /FO LIST /TN "Moore PC Mechanic\Screensaver schedule"
$d="$([Environment]::GetFolderPath('MyDocuments'))\Moore PC Mechanic"
Get-Content "$d\screensaver-history.txt"; Get-Content "$d\screensaver.json"
if(Test-Path "$d\error-log.txt"){ "ERRORS:"; Get-Content "$d\error-log.txt" }
"--- LOCK TEST"
Click 'SaverAutoCheck'; Click 'BtnSaverSave'; Start-Sleep 8; Txt 'SaverStatus'
Click 'SaverRemoteCheck'; Start-Sleep 12; Txt 'SaverRemoteInfo'
Add-Type 'using System.Runtime.InteropServices; public class L { [DllImport("user32.dll")] public static extern bool SystemParametersInfoW(uint a,uint b,System.IntPtr c,uint d); [DllImport("user32.dll")] public static extern bool LockWorkStation(); }'
"secure on: " + [L]::SystemParametersInfoW(0x77,1,[IntPtr]::Zero,1)
curl.exe -s -m 20 -X POST -H "Content-Length: 0" "$u/on" -o NUL -w "ON %{http_code}`n"; Start-Sleep 2
curl.exe -s -m 10 "$u/" -o shots/lock-a-on.html
curl.exe -s -m 25 -X POST -H "Content-Length: 0" "$u/off" -o NUL -w "OFF (password on) %{http_code}`n"; Start-Sleep 2
curl.exe -s -m 10 "$u/" -o shots/lock-b-off.html
"lock: " + [L]::LockWorkStation(); Start-Sleep 5
curl.exe -s -m 25 -X POST -H "Content-Length: 0" "$u/on" -o NUL -w "ON (locked) %{http_code}`n"; Start-Sleep 2
curl.exe -s -m 10 "$u/" -o shots/lock-c-on.html
curl.exe -s -m 25 -X POST -H "Content-Length: 0" "$u/off" -o NUL -w "OFF (locked) %{http_code}`n"; Start-Sleep 2
curl.exe -s -m 10 "$u/" -o shots/lock-d-off.html
Get-Content "$d\screensaver-history.txt" -Tail 8
"pending: "; Get-Content "$env:LOCALAPPDATA\Moore PC Mechanic\screensaver-pending.txt"
foreach($f in 'phone-before','phone-on','phone-off','lock-a-on','lock-b-off','lock-c-on','lock-d-off'){ if(Test-Path shots/$f.html){ "HTML|$f"; Get-Content shots/$f.html -Encoding UTF8 | select-string 'class="now"|<p>|<small>' } }
exit 0
