@echo off
setlocal
cd /d "%~dp0" || exit /b 1
rem The prebuilt executable is optional; the visible source can be built locally.
if exist "%~dp0FocusWidget.exe" goto run
set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"
if not exist "%CSC%" (
  echo .NET Framework 4.x compiler was not found.
  pause
  exit /b 1
)
"%CSC%" /nologo /target:winexe /platform:anycpu /codepage:65001 /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll /resource:Portrait.png,Portrait.png /resource:Blink.png,Blink.png /out:FocusWidget.exe FocusWidget.cs Dashboard.cs Glass.cs Motion.cs McpProbe.cs TimerInspection.cs RemoteFocus.cs TeamFocus.cs
if errorlevel 1 (
  pause
  exit /b 1
)
:run
if /i "%~1"=="--self-test" goto selftest
start "" "%~dp0FocusWidget.exe" %*
exit /b
:selftest
start "" /wait "%~dp0FocusWidget.exe" --self-test
if errorlevel 1 (
  echo Timer test FAILED.
  pause
  exit /b 1
)
echo Timer test passed.
