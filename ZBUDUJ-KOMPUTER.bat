@echo off
setlocal
cd /d "%~dp0"
echo Buduje aplikacje na komputer (Windows x64, samodzielna - bez instalacji .NET)...
where dotnet >nul 2>&1
if not errorlevel 1 goto mamdotnet
echo.
echo BRAK .NET SDK. Zainstaluj .NET 10 SDK z https://dotnet.microsoft.com/download
echo a potem uruchom ten plik ponownie. Albo uzyj gotowego EXE z folderu release.
pause
exit /b 1
:mamdotnet
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-windows.ps1"
if errorlevel 1 goto blad
if not exist "%~dp0windows-app\publish\TelMic.exe" goto blad
if not exist "%~dp0release\TelMic-Windows" mkdir "%~dp0release\TelMic-Windows"
xcopy "%~dp0windows-app\publish\*" "%~dp0release\TelMic-Windows\" /E /I /Y >nul
echo.
echo Gotowe: release\TelMic-Windows\TelMic.exe
echo Uruchomienie bez kompilacji: URUCHOM-KOMPUTER.bat
pause
exit /b 0
:blad
echo.
echo Budowanie aplikacji komputerowej sie nie powiodlo.
pause
exit /b 1
