@echo off
setlocal
chcp 65001 >nul
set "builder=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\MSBuild.exe"
if not exist "%builder%" set "builder=%SystemRoot%\Microsoft.NET\Framework\v4.0.30319\MSBuild.exe"
"%builder%" "%~dp0src\AndroidTool.csproj" /nologo /verbosity:minimal /t:Build
exit /b %errorlevel%
