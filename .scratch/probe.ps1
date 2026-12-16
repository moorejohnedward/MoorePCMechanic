Add-Type @'
using System; using System.Text; using System.Collections.Generic; using System.Runtime.InteropServices;
public class P {
 [DllImport("user32.dll",SetLastError=true)] public static extern IntPtr OpenInputDesktop(uint f,bool i,uint a);
 [DllImport("user32.dll",SetLastError=true)] public static extern IntPtr OpenDesktopW([MarshalAs(UnmanagedType.LPWStr)]string n,uint f,bool i,uint a);
 [DllImport("user32.dll")] public static extern bool CloseDesktop(IntPtr h);
 [DllImport("user32.dll",CharSet=CharSet.Unicode)] public static extern bool GetUserObjectInformationW(IntPtr h,int i,StringBuilder s,int n,out int need);
 public delegate bool E(IntPtr h,IntPtr l);
 [DllImport("user32.dll",SetLastError=true)] public static extern bool EnumDesktopWindows(IntPtr d,E e,IntPtr l);
 [DllImport("user32.dll",SetLastError=true)] public static extern bool PostMessageW(IntPtr h,uint m,IntPtr w,IntPtr l);
 [DllImport("user32.dll")] public static extern IntPtr GetDesktopWindow();
 [DllImport("user32.dll",SetLastError=true)] public static extern bool SystemParametersInfoW(uint a,uint b,ref int c,uint d);
 [DllImport("user32.dll",SetLastError=true,EntryPoint="SystemParametersInfoW")] public static extern bool Set(uint a,uint b,IntPtr c,uint d);
 [DllImport("wtsapi32.dll",SetLastError=true)] static extern bool WTSQuerySessionInformationW(IntPtr s,int i,int c,out IntPtr p,out int n);
 [DllImport("user32.dll")] public static extern bool SwitchDesktop(IntPtr h);
 public static string Inp(){ var h=OpenInputDesktop(0,false,1); if(h==IntPtr.Zero) return "denied("+Marshal.GetLastWin32Error()+")"; var s=new StringBuilder(200); int n; GetUserObjectInformationW(h,2,s,200,out n); CloseDesktop(h); return s.ToString(); }
 public static string Lock(){ IntPtr p; int n; if(!WTSQuerySessionInformationW(IntPtr.Zero,-1,25,out p,out n)) return "?"; return "lvl"+Marshal.ReadInt32(p)+" sess"+Marshal.ReadInt32(p,8)+" state"+Marshal.ReadInt32(p,12)+" flags"+Marshal.ReadInt32(p,16); }
 public static string St(){ int r=0,a=0,s=0; SystemParametersInfoW(0x72,0,ref r,0); SystemParametersInfoW(0x10,0,ref a,0); SystemParametersInfoW(0x76,0,ref s,0); bool ok=Set(0x0F,300,IntPtr.Zero,1); int e=Marshal.GetLastWin32Error(); return "running="+r+" active="+a+" secure="+s+" input="+Inp()+" lock="+Lock()+" set="+(ok?"ok":"err"+e); }
 public static int CloseGently(){ int c=0; var d=OpenDesktopW("Screen-saver",0,false,0x0081); if(d==IntPtr.Zero) return -Marshal.GetLastWin32Error(); EnumDesktopWindows(d,(h,l)=>{ PostMessageW(h,0x10,IntPtr.Zero,IntPtr.Zero); c++; return true; },IntPtr.Zero); CloseDesktop(d); return c; }
}
'@
function Scrs { (Get-Process | ? { $_.ProcessName -like '*.scr' } | % { "$($_.ProcessName)#$($_.Id)" }) -join ',' }
function W($n,$t){ for($i=0;$i -lt $t;$i++){ "$n +${i}s: $([P]::St()) procs=$(Scrs)"; Start-Sleep 1 } }
Set-ItemProperty 'HKCU:\Control Panel\Desktop' SCRNSAVE.EXE "$env:windir\system32\scrnsave.scr"
"session: $((Get-Process -Id $PID).SessionId) user $env:USERNAME"; Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System' | select Inactivity*,DisableLock* | fl | Out-String
"active set: " + [P]::Set(0x11,1,[IntPtr]::Zero,1); "secure off: " + [P]::Set(0x77,0,[IntPtr]::Zero,1)
W 'idle' 2
function Start-Sv { [P]::PostMessageW([P]::GetDesktopWindow(),0x112,[IntPtr]0xF140,[IntPtr]::Zero) | Out-Null; Start-Sleep 3 }
"secure on: " + [P]::Set(0x77,1,[IntPtr]::Zero,1)
"grace: $((Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon').ScreenSaverGracePeriod)"
"=== C: password on, 20 seconds, then kill"; Start-Sv; W 'showing' 18; Get-Process | ? { $_.ProcessName -like '*.scr' } | Stop-Process -Force; W 'after kill' 10
exit 0
