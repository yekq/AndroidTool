@echo off
setlocal DisableDelayedExpansion
chcp 65001 >nul
if not exist "%~dp0..\AndroidTool.exe" (
    echo 找不到上级目录的 AndroidTool.exe，请保留原目录结构。
    pause
    exit /b 1
)
start "" "%~dp0..\AndroidTool.exe" --install-old %*
exit /b %errorlevel%
