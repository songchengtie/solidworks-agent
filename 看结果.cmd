@echo off
setlocal
py -3.12 -B -X utf8 "%~dp0app\show.py" %*
exit /b %errorlevel%
