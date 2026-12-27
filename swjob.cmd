@echo off
setlocal
if /I "%~1"=="show" goto :native
if /I "%~1"=="sketch-evidence" goto :native
if /I "%~1"=="pair-plan" goto :native
if /I "%~1"=="compare-pairs" goto :native
if /I "%~1"=="evidence" goto :native
if /I "%~1"=="drawing" goto :native
if /I "%~1"=="export" goto :native
if /I "%~1"=="props" goto :native
if /I "%~1"=="sheet" goto :native
if /I "%~1"=="fab-pack" goto :native
if /I "%~1"=="assembly" goto :assembly
if /I "%~1"=="feedback" goto :feedback
"%~dp0app\bin\swjob.exe" %*
exit /b %errorlevel%

:native
"%~dp0app\bin\SwJob.Tools.exe" %*
exit /b %errorlevel%

:assembly
py -3.12 -X utf8 -B "%~dp0app\asm_create.py" %*
exit /b %errorlevel%

:feedback
py -3.12 -X utf8 -B "%~dp0app\feedback.py" %*
exit /b %errorlevel%
