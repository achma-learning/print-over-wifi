@echo off
rem Removes the print service from this PC. Your printer and your saved PDF files stay.
net session >nul 2>&1
if errorlevel 1 (
  echo Set s=CreateObject^("Shell.Application"^):s.ShellExecute "%~f0","","","runas",1 > "%temp%\wifiprint-admin.vbs"
  cscript //nologo "%temp%\wifiprint-admin.vbs" & del "%temp%\wifiprint-admin.vbs"
  exit /b
)
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0Install.ps1" -Uninstall
pause
