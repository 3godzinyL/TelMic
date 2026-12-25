@echo off
setlocal
cd /d "%~dp0"
echo ============================================================
echo TelMic - budowanie wszystkiego:
echo  1) aplikacja na KOMPUTER (gotowy EXE, bez potrzeby .NET)
echo  2) aplikacja na TELEFON (APK w tym folderze)
echo ============================================================
call "%~dp0ZBUDUJ-KOMPUTER.bat"
if errorlevel 1 goto blad
call "%~dp0ZBUDUJ-TELEFON-APK.bat"
if errorlevel 1 goto blad
echo.
echo ============================================================
echo GOTOWE.
echo Komputer: uruchom URUCHOM-KOMPUTER.bat
echo Telefon: plik TelMic.apk lezy w tym folderze - wgraj go na telefon.
echo ============================================================
pause
exit /b 0
:blad
echo.
echo Budowanie sie nie powiodlo - przeczytaj komunikat powyzej.
pause
exit /b 1
