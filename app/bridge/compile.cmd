@echo off
setlocal
call "%~1" >nul
if errorlevel 1 exit /b 1
lib.exe /nologo /machine:x64 /def:mscoree.def /out:mscoree.lib
if errorlevel 1 exit /b 1
cl.exe /nologo /LD /clr /EHa /MD /W4 /O2 /utf-8 /Brepro Adapter.cpp /link /out:SwJob.Adapter.dll /NOLOGO /Brepro
exit /b %errorlevel%
