# TrueClose v6.3.9 — PC-Booster, Recorder & Handy-Remote für Windows 11

Schlanke, offene Windows-Desktop-App in einer einzigen C#-Datei (`TrueClose.cs`) ohne externe Abhängigkeiten.

## Highlights
- **Auto-Close & Hintergrund-Cleaner:** Schließt Apps beim `[X]`-Klick vollständig (inkl. Launcher) und räumt unnötige Hintergrund-Prozesse automatisch im wählbaren Intervall auf (inkl. Anti-Respawn-Schutz & Spielschutz).
- **Gaming-Turbo & Eco-Max:** 1-Klick-Wechsel zwischen maximaler Gaming-Leistung (Ultimative Leistung, 0,5-ms-Timer, GameBoost) und maximalem Energiesparen (**Eco-Max** mit CPU-Boost AUS, 55 % Max-Takt & Windows-11-Effizienzmodus).
- **OBS-Klasse Clips & Aufnahme:** Hardware-beschleunigte 60/120-FPS-Aufnahme (AV1 / HEVC / H.264 über AMD AMF / NVIDIA NVENC) mit Windows Graphics Capture (WGC), echten 1:1 Desktop-Farben und verlustfreiem WASAPI-Audio.
- **KI-Assistent & Handy-Remote:** Steuere deinen PC vom Handy oder im Heim-WLAN / per Tailscale — inkl. Full-HD/1440p-Live-Bild, Maus/Doppelklick, Live-Ton und direkter Sprachsteuerung (über `🔒 HTTPS`).
- **Autostart-Manager, Lite-Apps & Treiber-Check:** Unnötige Autostarts mit 1 Klick deaktivieren, Spotify/Discord/Apple Music als Ultra-Light-App starten und XMP/ReBAR/Treiber prüfen.

## Installation (1 Klick)
1. ZIP-Datei komplett entpacken (Rechtsklick → **Alle extrahieren**).
2. **`TrueClose_Installieren.bat`** per Doppelklick ausführen.
3. TrueClose kompiliert sich direkt lokal mit dem eingebauten Windows-.NET-Compiler (`csc.exe`) in `%LOCALAPPDATA%\TrueClose` und startet automatisch.

## Automatische Updates
Über den Reiter **Updates** prüft TrueClose direkt gegen `version.txt` und `TrueClose.cs` in diesem GitHub-Repository.
