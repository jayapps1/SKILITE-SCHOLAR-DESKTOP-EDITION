@echo off
setlocal
REM Skilite Scholar Desktop Edition — Safe Development Launcher (Batch 6A.1 / DEV-01)
REM Gracefully stops ONLY project-owned SkiliteScholar.Desktop and SkiliteScholar.Cloud.Api
REM processes, verifies DLL unlock, builds Release, starts Cloud API, and launches Desktop.
powershell.exe -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\Start-SkiliteScholar-Dev.ps1" %*
exit /b %ERRORLEVEL%
