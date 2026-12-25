@echo off
setlocal
cd /d "%~dp0"
rem Instaluje TelMic.apk z tego folderu na telefon podlaczony kablem USB (adb install -r).
if exist "%~dp0TelMic.apk" goto mamapk
echo BRAK TelMic.apk w tym folderze. Zbuduj go: ZBUDUJ-TELEFON-APK.bat
pause
exit /b 1
:mamapk
set "ADB="
where adb >nul 2>&1
if not errorlevel 1 set "ADB=adb"
if defined ADB goto mamadb
if exist "%LOCALAPPDATA%\TelMic\platform-tools\adb.exe" set "ADB=%LOCALAPPDATA%\TelMic\platform-tools\adb.exe"
if exist "%~dp0release\platform-tools\adb.exe" set "ADB=%~dp0release\platform-tools\adb.exe"
if defined ADB goto mamadb
echo.
echo NIE ZNALEZIONO adb.exe.
echo Pobierz platform-tools ze strony Google:
echo https://dl.google.com/android/repository/platform-tools-latest-windows.zip
echo albo uruchom kreator w aplikacji TelMic na komputerze (pobierze ADB za zgoda).
pause
exit /b 1
:mamadb
echo Podlacz telefon kablem (debugowanie USB wlaczone) i czekam...
"%ADB%" wait-for-device
"%ADB%" install -r "%~dp0TelMic.apk"
if errorlevel 1 goto blad
echo.
echo Zainstalowano. Otworz TelMic na telefonie i dotknij Polacz.
pause
exit /b 0
:blad
echo.
echo Instalacja sie nie udala. Sprawdz: kabel z transmisja danych,
echo debugowanie USB oraz zezwolenie "Zawsze zezwalaj na ten komputer" na telefonie.
pause
exit /b 1
