' Opens SmartPSS Lite if it is not already running, then opens the cameras.
' Run by the scheduled task "Cameras - keep open".
Set w = GetObject("winmgmts:\\.\root\cimv2")
If w.ExecQuery("SELECT ProcessId FROM Win32_Process WHERE Name='SmartPSSLite.exe'").Count = 0 Then
  Set s = CreateObject("WScript.Shell")
  here = CreateObject("Scripting.FileSystemObject").GetParentFolderName(WScript.ScriptFullName)
  s.CurrentDirectory = "C:\Program Files (x86)\SmartPSSLite"
  s.Run """C:\Program Files (x86)\SmartPSSLite\SmartPSSLite.exe""", 1, False
  s.Run "powershell -NoProfile -ExecutionPolicy Bypass -WindowStyle Hidden -File """ & here & "\open-cameras.ps1""", 0, False
End If
