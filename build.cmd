@echo off
setlocal
cd /d "%~dp0"

echo Building WmpDark (Release, x64)...
dotnet build "src\WmpDark\WmpDark.csproj" -c Release -p:Platform=x64
if errorlevel 1 goto :failed

echo.
echo Done.
echo   src\WmpDark\bin\x64\Release\net10.0-windows\WmpDark.exe
goto :eof

:failed
echo.
echo Build failed.
exit /b 1
