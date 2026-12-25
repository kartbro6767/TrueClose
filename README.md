# ⚡ TrueClose — Ultra-Light Windows 10/11 Gaming, Clip & AI Suite

**TrueClose** ist ein extrem leichtes, komplett werbefreies All-in-One-Tool für Windows 10 & 11 (Desktop-PCs und Laptops). Ohne Electron, ohne Hintergrund-Bloat und ohne Drittanbieter-DLLs hält es dein System sauber, optimiert Spiele automatisch, nimmt 60-FPS-Clips direkt per GPU auf und lässt dich deinen PC per KI oder Smartphone steuern.

---

## ✨ Hauptfunktionen

* **🧹 Echtzeit Auto-Close & Hintergrund-Wächter**
  * Schließt Apps beim Klick auf `[X]` rückstandslos inklusive versteckter Launcher & Hintergrundprozesse (z. B. Spotify, Widgets, Updater, Edge-WebView2) — offene Taskleisten-Fenster, laufende Spiele und System-/VPN-Dienste (wie Tailscale) bleiben geschützt.
  * 1-Klick **RAM-Boost (Working-Set Trim)** & **Gaming-Turbo**.

* **🎮 Spiele-Zentrale & Auto-Game-Boost**
  * Erkennt Steam-, Epic-, Xbox/Store- & manuell hinzugefügte `.exe`-Spiele automatisch samt Logos & Installationsgröße.
  * Aktiviert beim Spielstart vollautomatisch **Windows GPU-Höchstleistung**, **CPU-Priorität Hoch**, **0,5-ms-Timer-Resolution**, **EcoQoS AUS** und drosselt offene Browser im Hintergrund für ruhigere 1%-Lows.
  * **Laptop-Akku-Schutz:** Schaltet im Akkubetrieb automatisch auf *Ausbalanciert* und pausiert den 0,5-ms-Timer.

* **🎬 60-FPS GPU Zero-Copy Clips & Replay-Puffer (AMD / NVIDIA / Intel)**
  * Flüssige 60-FPS-Aufnahme & Replay-Puffer (30 Sek. bis 60 Min.) per **AMD ReLive / D3D11 Zero-Copy (CQP)**, **NVIDIA NVENC** und **Intel QSV** mit **HEVC, H.264 und AV1**.
  * Integriertes **Windows WASAPI System-Audio** (320 kbit/s AAC oder verlustfreies FLAC) + synchrones Mikrofon ohne Stereomix.

* **✦ Eingebauter KI-Assistent (Sprache, Bildschirm-Sicht & Offline-Modus)**
  * Unterstützt **Google Gemini** (automatische Live-Modell-Erkennung), **OpenAI / ChatGPT**, **Ollama (Lokal)**, **100 % Offline (ohne Internet)** sowie den kostenlosen **Web-Modus**.
  * **👁 Bild & 🎤 Sprechen:** Screenshots per `Strg + V` einfügen, per **`👁 Bild`** aufnehmen oder direkt im Spiel per **`Strg + Alt + K`** Spielbild + Sprachfrage absenden.
  * **Sichere PC-Steuerung (mit 1-Klick-Bestätigung):** Spiele & Apps starten, Browser mit Webseiten/YouTube öffnen, Apps per Winget installieren/deinstallieren, Windows Update starten & Ordner sicher in den Papierkorb verschieben.

* **📱 Handy-Fernsteuerung & Live-Bildschirm (WLAN & von überall per Tailscale)**
  * Direkt im Smartphone-Browser nutzbar (optional ohne PIN, auch über **🔒 HTTPS** via Tailscale).
  * **📺 Vollbild Live-Stream:** Flüssiger MJPEG-Stream (Flüssig- & HD-Modus) mit präziser Touch-Bedienung (Klick, Doppelklick, Rechtsklick, Ziehen/Drag, Scrollen & Tastatur).
  * **🎤 Reinreden & Favoriten:** Direkte Spracheingabe auf der Handy-Webseite, Live-CPU/RAM/GPU-Anzeige sowie dauerhaft gespeicherte 1-Klick-Favoriten.

* **★ Ultra-Light Apps, Treiber-Check & Stresstest**
  * Isolierte Lite-Fenster für Spotify, Discord, YouTube Music, Twitch & WhatsApp (0 % GPU-Last).
  * Echte Chipsatz-, BIOS-, XMP-, ReBAR- & Windows-Update-Prüfung sowie CPU-, GPU- & SSD-Stresstests.
  * **1-Klick Auto-Update** direkt über GitHub.

---

## ⌨️ Globale Hotkeys

| Tastenkombination | Aktion |
| :--- | :--- |
| **`Strg + Alt + X`** | Aktives Fenster inkl. aller Hintergrundprozesse komplett beenden |
| **`Strg + Alt + C`** | Alle geschlossenen Hintergrund-Apps aufräumen |
| **`Strg + Alt + R`** | Replay-Clip sofort speichern (`Videos\TrueClose Clips`) |
| **`Strg + Alt + K`** | Im Spiel: Bildschirmfoto für die KI aufnehmen & direkt sprechen (2. Druck sendet ab) |

---

## 🚀 Download, Installation & Updates

* **Voraussetzung:** Windows 10 oder Windows 11 (64-Bit) — nutzt ausschließlich integrierte .NET-Framework-Bibliotheken (keine zusätzliche Runtime nötig).
* **Starten:** Lade unter **Releases** die aktuelle `TrueClose.exe` herunter und starte sie per Doppelklick.
* **Auto-Update:** TrueClose prüft automatisch gegen `version.txt` in diesem Repository und aktualisiert sich mit einem Klick unter **Updates**.

---

## 🔒 Datenschutz & Sicherheit

* Keine Telemetrie an fremde Server, keine Werbung, kein Tracking.
* Alle Einstellungen, API-Keys und Logs bleiben zu 100 % lokal auf dem eigenen PC unter `%APPDATA%\TrueClose\`.
* System- und Löschbefehle der KI erfordern eine Bestätigung und verschieben Dateien ausschließlich wiederherstellbar in den Papierkorb.
