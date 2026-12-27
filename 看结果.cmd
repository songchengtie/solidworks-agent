@echo off
setlocal
"%~dp0app\bin\SwJob.Tools.exe" show %*
exit /b %errorlevel%
