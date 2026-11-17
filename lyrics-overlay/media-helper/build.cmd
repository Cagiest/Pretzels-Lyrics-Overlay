@echo off
rem Builds media-helper.exe with the C# compiler that comes with Windows (.NET Framework 4), against Windows'
rem own WinRT descriptions. No SDK needed.
setlocal
set FW=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319
set WM=%WINDIR%\System32\WinMetadata
"%FW%\csc.exe" /nologo /target:exe /platform:anycpu /optimize+ /out:"%~dp0media-helper.exe" ^
  /r:"%WM%\Windows.Foundation.winmd" /r:"%WM%\Windows.Media.winmd" /r:"%WM%\Windows.Storage.winmd" ^
  /r:"%FW%\System.Runtime.dll" ^
  "%~dp0MediaHelper.cs"
