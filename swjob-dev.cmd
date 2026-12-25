@echo off
setlocal
set "SWJOB_PROFILE=dev-fast"
call "%~dp0swjob.cmd" %*
exit /b %errorlevel%
