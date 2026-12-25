@echo off
setlocal
cd /d "%~dp0"
rem Uruchamia GOTOWA aplikacje komputerowa (bez kompilacji).
rem Uruchomienie "wprost" (nie start), zeby bylo widac kod bledu przy awarii.
if exist "%~dp0release\TelMic-Windows\TelMic.exe" set "EXE=%~dp0release\TelMic-Windows\TelMic.exe"
if not defined EXE if exist "%~dp0windows-app\publish\TelMic.exe" set "EXE=%~dp0windows-app\publish\TelMic.exe"
if defined EXE goto mam_exe
if exist "%~dp0windows-app\output\TelMic-Setup-1.0.0.exe" goto uruchom_instalator
echo.
echo NIE ZNALEZIONO gotowej aplikacji (release\TelMic-Windows\TelMic.exe).
echo Uruchom najpierw ZBUDUJ-KOMPUTER.bat (raz), a potem ten plik.
echo Jesli paczka ma folder release - upewnij sie, ze rozpakowales calosc.
pause
exit /b 1
:uruchom_instalator
echo Znalazlem tylko instalator - uruchamiam go (nadal bez kompilacji)...
start "" "%~dp0windows-app\output\TelMic-Setup-1.0.0.exe"
exit /b 0
:mam_exe
echo Uruchamiam TelMic: %EXE%
"%EXE%"
set "EC=%errorlevel%"
echo.
echo TelMic zakonczyl sie z kodem: %EC%
echo Log awarii: %LOCALAPPDATA%\TelMic\crash.log
if exist "%LOCALAPPDATA%\TelMic\crash.log" type "%LOCALAPPDATA%\TelMic\crash.log"
echo.
echo Jesli okno sie nie pojawilo: prawy przycisk na release\TelMic-Windows\TelMic.exe
echo (Wlasciwosci - Odblokuj) oraz sprawdz, czy antywirus nie zablokowal pliku.
pause
exit /b %EC%
