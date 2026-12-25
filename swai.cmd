@echo off
setlocal
py -3.12 -X utf8 -B "%~dp0app\swai.py" %*
exit /b %errorlevel%
