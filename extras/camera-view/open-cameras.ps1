# Opens Live View and all cameras in SmartPSS Lite, then checks its log that video started.
# Started by keep-open.vbs right after it starts the program. Log: open-cameras.log
$log='C:\Users\Public\SmartPSSLite\open-cameras.log'
function say($m){ "$(Get-Date -f 'yyyy-MM-dd HH:mm:ss') $m" | Out-File $log -Append -Encoding UTF8 }
if((Test-Path $log) -and (Get-Item $log).Length -gt 200KB){ Remove-Item $log }
Add-Type @"
using System;using System.Runtime.InteropServices;
public class K{[DllImport("user32.dll")]public static extern bool PostMessage(IntPtr h,uint m,IntPtr w,IntPtr l);
[DllImport("user32.dll")]public static extern bool GetWindowRect(IntPtr h,out R r);[DllImport("user32.dll")]public static extern int GetSystemMetrics(int i);
public struct R{public int L,T,Rt,B;}}
"@
function readlog { $o=''; $fs=$null; try{ $fs=[IO.File]::Open('C:\Users\Public\SmartPSSLite\Log\sdk_log\sdk_log.log','Open','Read','ReadWrite,Delete'); $r=New-Object IO.StreamReader $fs; $o=$r.ReadToEnd() }catch{} finally{ if($fs){$fs.Close()} }; $o }
function app { Get-Process SmartPSSLite -ea 0 | Where-Object {$_.MainWindowHandle -ne 0} | Select-Object -First 1 }
function plays($id){ ([regex]::Matches((readlog),"Netsdk:\d+ ${id}:\d+ [^\n]*Enter CLIENT_RealPlayEx")).Count }
function press($h,$x,$y,$n){ $l=[IntPtr]($y*65536+$x); [void][K]::PostMessage($h,0x200,[IntPtr]0,$l); Start-Sleep -m 150
  for($i=0;$i -lt $n;$i++){ $m=0x201; if($i -eq 1){$m=0x203}; [void][K]::PostMessage($h,$m,[IntPtr]1,$l); Start-Sleep -m 40; [void][K]::PostMessage($h,0x202,[IntPtr]0,$l); Start-Sleep -m 60 } }
# maximise with the program's own button (top right), unless the window already fills the screen
function maximise($h){ $r=New-Object K+R; [void][K]::GetWindowRect($h,[ref]$r); $w=$r.Rt-$r.L
  if($w -lt [K]::GetSystemMetrics(0)){ press $h ($w-44) 27 1; Start-Sleep 2; [void][K]::GetWindowRect($h,[ref]$r) }
  say "window $($r.Rt-$r.L)x$($r.B-$r.T), screen $([K]::GetSystemMetrics(0))x$([K]::GetSystemMetrics(1))" }
# wait (up to 5 minutes) until the program has logged in to the recorder
$end=(Get-Date).AddMinutes(5); $ok=$false
while((Get-Date) -lt $end){ $p=app; if($p -and (readlog) -match "Netsdk:\d+ $($p.Id):\d+ [^\n]*CLIENT_QueryUserInfoNew"){ $ok=$true; break }; Start-Sleep 3 }
if(-not $ok){ say 'recorder not connected after 5 minutes (internet or password?)'; exit 1 }
Start-Sleep 5
for($try=1;$try -le 3;$try++){
  $p=app; if(-not $p){ say 'program closed'; exit 1 }
  if((plays $p.Id) -gt 0){ say "cameras already playing"; maximise $p.MainWindowHandle; exit 0 }
  $h=$p.MainWindowHandle
  press $h 249 28 1; Start-Sleep 2      # Home
  press $h 80 115 1; Start-Sleep 6      # Live View
  press $h 95 168 2; Start-Sleep 15     # double-click the recorder
  $n=plays $p.Id; say "try $try : $n video streams opened"
  if($n -gt 0){ maximise $h; exit 0 }
}
exit 1
