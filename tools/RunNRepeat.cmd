@echo off
:TOP
cls
dotnet build ..\example
IF %ERRORLEVEL% NEQ 0 goto DONE
dotnet run --no-build --project ..\example
set "LAST_ERRORLEVEL=%ERRORLEVEL%"
echo Server exit error level was %LAST_ERRORLEVEL%
ToTop.exe %0
IF %LAST_ERRORLEVEL% LSS 0 goto DONE
goto TOP
:DONE
