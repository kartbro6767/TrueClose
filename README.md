# TrueClose v6.8.0 — Modular PC-Booster, Recorder & Handy-Remote für Windows 11

Schlanke, offene Windows-Desktop-App (`.NET Framework 4.x`, 100 % ohne externe Laufzeit-Abhängigkeiten), sauber strukturiert in **18 Module (`src/*.cs`)** inklusive synchroner Einzeldatei (`TrueClose.cs`) für den eingebauten 1-Klick-GitHub-Updater.

## Installation (1 Klick)
1. ZIP-Datei komplett entpacken (Rechtsklick → **Alle extrahieren**).
2. **`TrueClose_Installieren.bat`** per Doppelklick ausführen.
3. TrueClose kopiert `src\*.cs` nach `%LOCALAPPDATA%\TrueClose\src\`, kompiliert direkt mit dem eingebauten Windows-.NET-Compiler (`csc.exe`) und startet automatisch.

## Automatische Updates & Einzeldatei-Sync
Über den Reiter **Updates** prüft TrueClose direkt gegen `version.txt` und `TrueClose.cs` im GitHub-Repository (`kartbro6767/TrueClose`, Branch `main`).
Bei Änderungen an Modulen in `src\*.cs` erzeugt **`Build_SingleFile.ps1`** jederzeit deterministisch die aktualisierte `TrueClose.cs`.
