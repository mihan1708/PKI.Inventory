Option Explicit

Dim shell, fso, scriptDir, powershell, scriptPath, commandLine
Set shell = CreateObject("WScript.Shell")
Set fso = CreateObject("Scripting.FileSystemObject")

scriptDir = fso.GetParentFolderName(WScript.ScriptFullName)
scriptPath = fso.BuildPath(scriptDir, "TrayLauncher.ps1")
powershell = shell.ExpandEnvironmentStrings("%SystemRoot%") & "\System32\WindowsPowerShell\v1.0\powershell.exe"

If Not fso.FileExists(scriptPath) Then
    MsgBox "TrayLauncher.ps1 not found:" & vbCrLf & scriptPath, vbCritical, "PKI.Inventory"
    WScript.Quit 1
End If

If Not fso.FileExists(powershell) Then
    MsgBox "Windows PowerShell not found:" & vbCrLf & powershell, vbCritical, "PKI.Inventory"
    WScript.Quit 1
End If

commandLine = Chr(34) & powershell & Chr(34) & " -NoProfile -STA -ExecutionPolicy Bypass -File " & Chr(34) & scriptPath & Chr(34)
shell.Run commandLine, 0, False
