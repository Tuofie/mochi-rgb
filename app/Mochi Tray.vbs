' Starts the Mochi RGB tray icon with no console flash (used by the "MochiRGB Tray" sign-in task).
Set fso = CreateObject("Scripting.FileSystemObject")
here = fso.GetParentFolderName(WScript.ScriptFullName)
CreateObject("WScript.Shell").Run "powershell.exe -NoProfile -ExecutionPolicy Bypass -STA -WindowStyle Hidden -File """ & here & "\MochiTray.ps1""", 0, False
