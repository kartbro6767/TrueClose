@echo off
chcp 65001 >nul
title TrueClose 4.2 (Auto-Update Edition) - Einrichtung
color 0B

if not exist "%~dp0TrueClose.cs" (
    echo =========================================================
    echo   HINWEIS: Bitte entpacke die ZIP-Datei zuerst komplett!
    echo   Rechtsklick auf TrueClose_v4_2.zip -^> "Alle extrahieren..."
    echo   Danach Start_und_Installieren.bat erneut anklicken.
    echo =========================================================
    pause
    exit /b 1
)

echo =========================================================
echo   TrueClose 4.2 (Auto-Update Edition) wird eingerichtet...
echo =========================================================
echo.

set "CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%CSC%" set "CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe"

if not exist "%CSC%" (
    echo [FEHLER] Windows .NET Compiler wurde nicht gefunden.
    pause
    exit /b 1
)

set "INSTALL_DIR=%LOCALAPPDATA%\TrueClose"
if not exist "%INSTALL_DIR%" mkdir "%INSTALL_DIR%"

echo [1/4] Beende alte TrueClose-Version...
taskkill /F /IM TrueClose.exe >nul 2>&1
timeout /t 1 /nobreak >nul

copy /Y "%~dp0TrueClose.cs" "%INSTALL_DIR%\TrueClose.cs" >nul
if exist "%~dp0update_repo.txt" copy /Y "%~dp0update_repo.txt" "%INSTALL_DIR%\update_repo.txt" >nul

echo [2/4] Erstelle TrueClose 4.2 (TrueClose.exe)...
"%CSC%" /nologo /target:winexe /optimize+ /codepage:65001 /out:"%INSTALL_DIR%\TrueClose.exe" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll "%INSTALL_DIR%\TrueClose.cs"

if errorlevel 1 (
    echo.
    echo [FEHLER] Beim Erstellen der App ist ein Fehler aufgetreten.
    pause
    exit /b 1
)

echo [3/4] Aktualisiere Desktop- und Startmenue-Verknuepfung...
powershell -NoProfile -ExecutionPolicy Bypass -Command "$ws = New-Object -ComObject WScript.Shell; $desk = [Environment]::GetFolderPath('Desktop'); $s1 = $ws.CreateShortcut((Join-Path $desk 'TrueClose.lnk')); $s1.TargetPath = '%INSTALL_DIR%\TrueClose.exe'; $s1.WorkingDirectory = '%INSTALL_DIR%'; $s1.Description = 'TrueClose 4.2 - Ultra-Light, Verified Kill & 1-Klick Auto-Update'; $s1.Save(); $start = Join-Path ([Environment]::GetFolderPath('Programs')) 'TrueClose.lnk'; $s2 = $ws.CreateShortcut($start); $s2.TargetPath = '%INSTALL_DIR%\TrueClose.exe'; $s2.WorkingDirectory = '%INSTALL_DIR%'; $s2.Save()"

echo [4/4] Aktiviere Autostart und starte TrueClose 4.2...
reg add "HKCU\Software\Microsoft\Windows\CurrentVersion\Run" /v "TrueClose" /t REG_SZ /d "\"%INSTALL_DIR%\TrueClose.exe\" --minimized" /f >nul

start "" "%INSTALL_DIR%\TrueClose.exe"

echo.
echo =========================================================
echo   FERTIG! TrueClose 4.2 (mit Auto-Updater) laeuft jetzt.
echo =========================================================
timeout /t 3 >nul
