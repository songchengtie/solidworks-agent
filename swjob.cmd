@echo off
setlocal
if /I "%~1"=="drawing" goto :drawing
if /I "%~1"=="assembly" goto :assembly
if /I "%~1"=="export" goto :export
if /I "%~1"=="props" goto :props
if /I "%~1"=="sheet" goto :sheet
if /I "%~1"=="fab-pack" goto :fabpack
if /I "%~1"=="feedback" goto :feedback
"%~dp0app\bin\swjob.exe" %*
exit /b %errorlevel%

:drawing
py -3.12 -X utf8 -B "%~dp0app\drawing.py" %*
exit /b %errorlevel%

:assembly
py -3.12 -X utf8 -B "%~dp0app\asm_create.py" %*
exit /b %errorlevel%

:export
py -3.12 -X utf8 -B "%~dp0app\sw_export.py" %*
exit /b %errorlevel%

:props
py -3.12 -X utf8 -B "%~dp0app\sw_props.py" %*
exit /b %errorlevel%

:sheet
py -3.12 -X utf8 -B "%~dp0app\sw_drawing_sheet.py" %*
exit /b %errorlevel%

:fabpack
py -3.12 -X utf8 -B "%~dp0app\sw_fab_pack.py" %*
exit /b %errorlevel%

:feedback
py -3.12 -X utf8 -B "%~dp0app\feedback.py" %*
exit /b %errorlevel%
