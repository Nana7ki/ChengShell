Option Explicit
Dim ws, fs, root, env, exe, dir, file, arg
Set ws = CreateObject("WScript.Shell")
Set fs = CreateObject("Scripting.FileSystemObject")
root = fs.GetParentFolderName(WScript.ScriptFullName)
Set env = ws.Environment("PROCESS")
ws.CurrentDirectory = root
exe = root & "\dist\Host\ChengShell.Host.exe"
If Not fs.FileExists(exe) Or Not fs.FileExists(root & "\dist\ChengShell.Watchdog.exe") Then
    WScript.Echo "Extract the complete release or run build.ps1 first."
    WScript.Quit 2
End If
If Not fs.FileExists(root & "\dist\Host\coreclr.dll") And env("DOTNET_ROOT_X64") = "" Then
    dir = env("DOTNET_ROOT")
    If dir = "" And fs.FileExists(root & "\.local\dotnet-root.txt") Then
        Set file = fs.OpenTextFile(root & "\.local\dotnet-root.txt")
        If Not file.AtEndOfStream Then dir = file.ReadLine
        file.Close
    End If
    If dir = "" Then
        For Each arg In Split(env("PATH"), ";")
            arg = Replace(arg, Chr(34), "")
            If Len(arg) > 0 Then
                If fs.FileExists(arg & "\dotnet.exe") Then
                    dir = arg
                    Exit For
                End If
            End If
        Next
    End If
    If dir <> "" Then env("DOTNET_ROOT_X64") = dir
End If
env("DOTNET_BUNDLE_EXTRACT_BASE_DIR") = root & "\data\dotnet"
If WScript.Arguments.Count > 0 Then
    Select Case LCase(WScript.Arguments(0))
        Case "--validate"
            WScript.Quit 0
        Case "--check"
            WScript.Quit ws.Run(Chr(34) & exe & Chr(34) & " --check", 1, True)
        Case Else
            WScript.Quit 2
    End Select
End If
ws.Run Chr(34) & exe & Chr(34), 1, False
