@echo off
cd /d "%~dp0"
"%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /optimize+ /out:SystemMonitor.exe /r:System.Management.dll /r:System.Windows.Forms.dll /r:System.Drawing.dll SystemMonitor.cs
if %errorlevel%==0 (echo Build OK: SystemMonitor.exe) else (echo Build FAILED)
