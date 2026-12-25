@echo off
setlocal
cd /d "%~dp0"
echo Buduje aplikacje na telefon (APK)...
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0scripts\build-android.ps1"
if errorlevel 1 goto blad
if exist "%~dp0dist\app-debug.apk" copy /Y "%~dp0dist\app-debug.apk" "%~dp0TelMic.apk" >nul
if exist "%~dp0TelMic.apk" goto ok
echo.
echo Zbudowano, ale nie znaleziono pliku APK (dist\app-debug.apk).
goto blad2
:ok
echo.
echo Gotowe: TelMic.apk jest w tym folderze. Wgraj go na telefon i zainstaluj.
pause
exit /b 0
:blad
echo.
echo Budowanie APK sie nie powiodlo. Potrzebne: Java 21 (JDK), Android SDK
echo (platforma 37 + NDK) oraz Gradle 9.6.1 albo Android Studio.
echo Szczegoly krok po kroku: docs\README_PL.md (rozdzial Dla programisty).
:blad2
pause
exit /b 1
