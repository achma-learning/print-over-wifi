@echo off
rem To skip the question, write the address of the printer PC after the = sign, for example 192.168.1.50
set "PRINTER_PC="
rem Adds the home Wi-Fi printer to this PC. USB printers and their drivers are not changed.
if "%~1"=="/noadmin" goto run
net session >nul 2>&1
if errorlevel 1 (
  powershell -NoProfile -Command "Start-Process -FilePath '%~f0' -Verb RunAs"
  exit /b
)
:run
powershell -NoProfile -ExecutionPolicy Bypass -Command "Invoke-Expression (([IO.File]::ReadAllText('%~f0') -split '#PS-PART#')[-1])"
if not "%~1"=="/noadmin" pause
exit /b
#PS-PART#
$ProgressPreference = 'SilentlyContinue'
function Say($text, $color) { Write-Host ''; Write-Host $text -ForegroundColor $color }
try {
    if (-not (Get-Command Add-Printer -ErrorAction SilentlyContinue)) { throw 'This Windows is too old. Windows 10 or 11 is needed.' }
    $ip = "$env:PRINTER_PC".Trim(); $port = 631
    if (-not $ip) { $ip = (Read-Host 'Address of the printer PC (for example 192.168.1.50)').Trim() }
    if ($ip -match '^(.+):(\d+)$') { $ip = $matches[1]; $port = $matches[2] }
    if ($ip -notmatch '^[A-Za-z0-9.-]+$') { throw 'That is not an address.' }
    $url = "http://${ip}:$port/ipp/print"
    Write-Host 'Looking for the printer PC...'
    try { $shown = "$((Invoke-RestMethod "http://${ip}:$port/api/status" -TimeoutSec 8).printer)" }
    catch { throw 'The printer PC does not answer. Check the address, that the PC is on, and that this PC is on the same network.' }
    # Characters that Windows does not allow in printer names
    $shown = $shown -replace '[\\,!"]', ' '
    $name = "print-over-wifi $shown".Trim(); $oldName = "[WiFi] $shown".Trim()
    if (@(Get-Printer | Where-Object { $_.Name -eq $name }).Count) { Say "Already set up: $name" Green; return }
    # Set up earlier with the old name: only rename it
    $before = @(Get-Printer | Where-Object { $_.Name -eq $oldName -and $_.DriverName -eq 'Microsoft IPP Class Driver' })
    if ($before.Count) { Rename-Printer -InputObject $before[0] -NewName $name -ErrorAction Stop; Say "RENAMED: $oldName is now $name" Green; return }

    $old = Get-WmiObject Win32_Printer -Filter 'Default=True'

    $mine = @()
    if (-not $mine.Count) {
        if (-not (Get-Command Add-Printer).Parameters.ContainsKey('IppURL')) {
            throw "This Windows version cannot add it automatically. Add it by hand in Settings, Printers, with this address: $url"
        }
        Write-Host 'Adding the printer (can take a minute)...'
        $before = @(Get-Printer | ForEach-Object { $_.Name })
        try { Add-Printer -IppURL $url -ErrorAction Stop }
        catch { throw "$($_.Exception.Message) If this PC already has this Wi-Fi printer under another name, use that one, or remove it and run this file again." }
        for ($i = 0; $i -lt 20 -and -not $mine.Count; $i++) {
            Start-Sleep 1
            $mine = @(Get-Printer | Where-Object { $before -notcontains $_.Name -and $_.DriverName -eq 'Microsoft IPP Class Driver' })
        }
        if (-not $mine.Count) { throw 'Windows did not finish adding the printer. Run this file again.' }
    }
    Rename-Printer -InputObject $mine[0] -NewName $name -ErrorAction Stop
    if (-not @(Get-Printer | Where-Object { $_.Name -eq $name }).Count) { throw 'The printer was added but could not be renamed.' }
    # Windows may make a new printer the default: put the previous default back
    if ($old -and $old.Name -ne $mine[0].Name) { Start-Sleep 2; $old.SetDefaultPrinter() | Out-Null; Write-Host "Default printer kept: $($old.Name)" }
    Say "DONE. Choose this printer when you print: $name" Green
    Write-Host 'The USB printer keeps its own name and works as before.'
}
catch { Say "FAILED: $($_.Exception.Message)" Red }
