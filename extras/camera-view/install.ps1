# Installs the camera view: run in PowerShell as administrator.
#   powershell -ExecutionPolicy Bypass -File install.ps1              for the account you are using
#   powershell -ExecutionPolicy Bypass -File install.ps1 -User PC\name   for another account
#   powershell -ExecutionPolicy Bypass -File install.ps1 -Remove
param([string]$User = "$env:USERDOMAIN\$env:USERNAME", [switch]$Remove)
$ErrorActionPreference = 'Stop'
$name = 'Cameras - keep open'
$dir  = "$env:ProgramFiles\CameraView"
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$s = New-Object -ComObject Schedule.Service; $s.Connect(); $f = $s.GetFolder('\')
if ($Remove) {
  $f.DeleteTask($name, 0)
  foreach ($n in 'keep-open.vbs','open-cameras.ps1') { if (Test-Path "$dir\$n") { Remove-Item "$dir\$n" } }
  'Removed. SmartPSS Lite itself is still installed.'; exit
}
if (-not (Test-Path 'C:\Program Files (x86)\SmartPSSLite\SmartPSSLite.exe')) { throw 'Install SmartPSS Lite first.' }
New-Item -ItemType Directory -Force $dir | Out-Null
foreach ($n in 'keep-open.vbs','open-cameras.ps1') { Copy-Item "$here\$n" "$dir\$n" -Force }
$t = $s.NewTask(0)
$t.RegistrationInfo.Description = 'Opens SmartPSS Lite and the cameras 2 minutes after sign-in, and again if the program is closed'
$t.Principal.UserId = $User; $t.Principal.LogonType = 3; $t.Principal.RunLevel = 1   # SmartPSS Lite needs administrator rights
$g = $t.Triggers.Create(9); $g.UserId = $User; $g.Delay = 'PT2M'; $g.Repetition.Interval = 'PT5M'
$a = $t.Actions.Create(0); $a.Path = "$env:SystemRoot\System32\wscript.exe"; $a.Arguments = "//B `"$dir\keep-open.vbs`""
$t.Settings.ExecutionTimeLimit = 'PT1M'; $t.Settings.MultipleInstances = 2
$t.Settings.DisallowStartIfOnBatteries = $false; $t.Settings.StopIfGoingOnBatteries = $false
[void]$f.RegisterTaskDefinition($name, $t, 6, $null, $null, 3)
"DONE. The cameras open 2 minutes after $User signs in."
