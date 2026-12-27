# Installs, updates or removes the print service. Works with PowerShell 2.0 (Windows 7) and later.
# Without parameters it asks which printer to share. Example without questions:
#   .\Install.ps1 -Printer "HP LaserJet Pro MFP M25-M27 PCLmS" -Name "Living room printer" -KeepCopies no
param([string]$Printer, [string]$Name, [ValidateSet('yes', 'no', 'ask')][string]$KeepCopies = 'ask', [int]$Port = 631,
      [string]$Service = 'WifiPrint', [string]$Dir = "$env:ProgramFiles\WifiPrint", [switch]$NoTray, [switch]$Uninstall)
$ErrorActionPreference = 'Stop'
$src = Join-Path (Split-Path -Parent $MyInvocation.MyCommand.Path) 'src'
$copies = Join-Path $env:PUBLIC 'Desktop\Printed files'
$run = 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Run'

function Remove-PrintService {
    if (-not $NoTray) { Get-Process WifiPrintTray -ErrorAction SilentlyContinue | Stop-Process -Force }
    if (Get-Service $Service -ErrorAction SilentlyContinue) {
        Stop-Service $Service; sc.exe delete $Service | Out-Null
        for ($i = 0; $i -lt 20 -and (Get-Service $Service -ErrorAction SilentlyContinue); $i++) { Start-Sleep -Milliseconds 500 }
    }
    foreach ($r in "$Service-ipp", "$Service-discovery") { cmd /c "netsh advfirewall firewall delete rule name=`"$r`" >nul 2>&1" }
}

try {
    $me = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
    if (-not $me.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) { throw 'Start Install.bat, or run this as administrator.' }

    if ($Uninstall) {
        Remove-PrintService
        if (-not $NoTray) { Remove-ItemProperty $run -Name WifiPrintTray -ErrorAction SilentlyContinue }
        # Only files made by this program are deleted
        foreach ($f in 'WifiPrint.exe', 'WifiPrintTray.exe', 'log.txt', 'log.txt.old', 'history.txt') { if (Test-Path "$Dir\$f") { Remove-Item "$Dir\$f" -Force } }
        if (Test-Path "$Dir\spool") { Remove-Item "$Dir\spool" -Recurse -Force }
        if ((Test-Path $Dir) -and -not (Get-ChildItem $Dir -Force)) { Remove-Item $Dir }
        Write-Host 'REMOVED. Your printer and your saved PDF files were not touched.' -ForegroundColor Green
        return
    }

    $csc = @("$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe", "$env:windir\Microsoft.NET\Framework\v4.0.30319\csc.exe") | Where-Object { Test-Path $_ } | Select-Object -First 1
    if (-not $csc) { throw '.NET Framework 4 is missing. Install it from Microsoft, then run this again.' }

    $printers = @(Get-WmiObject Win32_Printer | Where-Object { $_.DriverName -ne 'Microsoft IPP Class Driver' } | ForEach-Object { $_.Name } | Sort-Object)
    if (-not $printers.Count) { throw 'No printer is installed on this PC. Install its driver and print a test page first.' }
    if (-not $Printer) {
        Write-Host 'Which printer should phones and computers use?'
        for ($i = 0; $i -lt $printers.Count; $i++) { Write-Host "  $($i + 1). $($printers[$i])" }
        $n = 0; while ($n -lt 1 -or $n -gt $printers.Count) { [void][int]::TryParse((Read-Host 'Number'), [ref]$n) }
        $Printer = $printers[$n - 1]
        if (-not $Name) { $Name = Read-Host "Name to show on phones and computers (Enter = $Printer)" }
    }
    elseif ($printers -notcontains $Printer) { throw "This PC has no printer named '$Printer'." }
    if (-not $Name) { $Name = $Printer }
    if ("$Printer$Name" -match '"') { throw 'The printer name cannot contain a double quote.' }
    if ($KeepCopies -eq 'ask') {
        Write-Host "Keep a PDF copy of every print for 90 days in '$copies'? Everyone who uses this PC can read them."
        $KeepCopies = if ((Read-Host 'Type yes or no') -match '^y') { 'yes' } else { 'no' }
    }

    New-Item $Dir -ItemType Directory -Force | Out-Null
    & $csc /nologo /optimize "/out:$Dir\new.exe" "/resource:$src\page.html,page.html" /r:System.ServiceProcess.dll /r:System.Drawing.dll "$src\WifiPrint.cs"
    if ($LASTEXITCODE) { throw 'The service could not be compiled. Nothing was changed.' }
    if (-not $NoTray) {
        & $csc /nologo /optimize /target:winexe "/out:$Dir\newtray.exe" /r:System.Windows.Forms.dll /r:System.Drawing.dll "$src\Tray.cs"
        if ($LASTEXITCODE) { throw 'The tray icon could not be compiled. Nothing was changed.' }
    }

    Remove-PrintService
    Move-Item "$Dir\new.exe" "$Dir\WifiPrint.exe" -Force
    $cmd = "`"$Dir\WifiPrint.exe`" --printer `"$Printer`" --name `"$Name`" --port $Port"
    if ($KeepCopies -eq 'yes') { New-Item $copies -ItemType Directory -Force | Out-Null; $cmd += " --archive `"$copies`"" }
    New-Service $Service -BinaryPathName $cmd -DisplayName 'WiFi Print (phones and computers)' -StartupType Automatic -DependsOn Spooler | Out-Null
    sc.exe failure $Service reset= 86400 actions= restart/10000/restart/60000/restart/60000 | Out-Null
    # Only devices on the same network can reach it
    foreach ($r in @("$Service-ipp", 'TCP', $Port), @("$Service-discovery", 'UDP', 5353)) {
        netsh advfirewall firewall add rule "name=$($r[0])" dir=in action=allow "protocol=$($r[1])" "localport=$($r[2])" remoteip=localsubnet | Out-Null
    }
    Start-Service $Service
    if (-not $NoTray) {
        Move-Item "$Dir\newtray.exe" "$Dir\WifiPrintTray.exe" -Force
        New-ItemProperty $run -Name WifiPrintTray -Value "`"$Dir\WifiPrintTray.exe`"" -Force | Out-Null
        explorer.exe "$Dir\WifiPrintTray.exe"      # through Explorer, so it does not run as administrator
    }

    $answer = $null
    for ($i = 0; $i -lt 15 -and -not $answer; $i++) {
        Start-Sleep 1
        try { $w = New-Object Net.WebClient; $w.Proxy = $null; $answer = $w.DownloadString("http://127.0.0.1:$Port/api/tray") } catch { }
    }
    if (-not $answer) { throw "The service was installed but does not answer. Look at $Dir\log.txt" }
    Write-Host ''
    Write-Host "DONE. $Name is shared over Wi-Fi." -ForegroundColor Green
    Write-Host "Printer: $(($answer -split "`n")[1])"
    Get-WmiObject Win32_NetworkAdapterConfiguration -Filter 'IPEnabled=True' | ForEach-Object { $_.IPAddress } | Where-Object { $_ -match '^\d+(\.\d+){3}$' -and $_ -notmatch '^169\.254' } |
        ForEach-Object { Write-Host "Address of this PC: $_    Print page: http://${_}:$Port/" }
}
catch { Write-Host "FAILED: $($_.Exception.Message)" -ForegroundColor Red; exit 1 }
