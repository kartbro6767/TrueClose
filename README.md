# ⚡ TrueClose — Ultra-Light Windows 10/11 Gaming, Clip & AI Suite

**TrueClose** ist ein extrem leichtes, komplett werbefreies All-in-One-Tool für Windows 10 & 11 (Desktop-PCs und Laptops). Ohne Electron, ohne Hintergrund-Bloat und ohne Drittanbieter-DLLs hält es dein System sauber, holt stabile FPS aus Spielen, nimmt Clips per Hardware-GPU auf und steuert deinen PC per KI oder Smartphone.

---

## ✨ Hauptfunktionen

* **🧹 Echtzeit Auto-Close & Hintergrund-Wächter**
  * Schließt Apps beim Klick auf `[X]` rückstandslos inklusive versteckter Launcher & Hintergrundprozesse (z. B. Spotify, Widgets, Updater, Edge-WebView2) — offene Taskleisten-Fenster und laufende Spiele bleiben geschützt.
  * 1-Klick **RAM-Boost (Working-Set Trim)** & **Gaming-Turbo**.

* **🎮 Spiele-Zentrale & Auto-Game-Boost (auch bei normalem Steam-Start)**
  * Erkennt Steam, Epic, Xbox/Store & manuell hinzugefügte `.exe`-Spiele automatisch samt Logos & Installationsgröße.
  * Aktiviert beim Spielstart vollautomatisch **Windows GPU-Höchstleistung**, **CPU-Priorität Hoch**, **0,5 ms Timer-Resolution**, **EcoQoS AUS** und drosselt offene Browser im Hintergrund für ruhigere 1%-Lows.
  * **Laptop-Akku-Schutz:** Schaltet im Akkubetrieb automatisch auf *Ausbalanciert* und pausiert den 0,5-ms-Timer.

* **🎬 Hardware-Clips & Replay-Puffer (AMD AMF / NVIDIA NVENC / Intel QSV)**
  * Flüssige 60-FPS-Aufnahme & Replay-Puffer (30 Sek. bis 60 Min.) per **Zero-Copy GPU-Capture** (`d3d11va` / `vpp_amf` / `ddagrab`) und **OBS-CQP-Modus** mit **HEVC, H.264 und AV1**.
  * Integriertes **Windows WASAPI System-Audio** (320 kbit/s AAC oder verlustfreies FLAC) + synchrones Mikrofon ohne Stereomix.

* **✦ Eingebauter KI-Assistent (Sprache, Bildschirm-Sicht & Offline-Modus)**
  * Funktioniert mit **Google Gemini** (automatische Live-Modell-Erkennung), **OpenAI / ChatGPT**, **Ollama (Lokal)**, **100 % Offline (ohne Internet)** sowie im kostenlosen **Web-Modus**.
  * **👁 Bild & 🎤 Sprechen:** Screenshots per `Strg + V` einfügen oder direkt im Spiel per **`Strg + Alt + K`** Spielbild aufnehmen + Frage stellen.
  * **Sichere PC-Steuerung (mit Bestätigung):** Spiele & Apps starten, Browser mit Webseite/YouTube-Suche öffnen, Apps per Winget installieren/deinstallieren, Windows Update starten & Ordner wiederherstellbar in den Papierkorb verschieben.

* **📱 Handy-Fernsteuerung & Live-Bildschirm im WLAN**
  * Direkt im Smartphone-Browser nutzbar (optional mit oder ohne PIN) — mit **🎤 Spracheingabe**, **gespeicherten 1-Klick-Favoriten**, Live-CPU/RAM/GPU-Werten und **Live-PC-Bildschirm mit Touch-Maus & Tastatur**.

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
| **`Strg + Alt + K`** | Im Spiel: Bildschirmfoto für KI aufnehmen & direkt sprechen (2. Druck sendet ab) |

---

## 🚀 Installation & Updates

* **Voraussetzung:** Windows 10 oder Windows 11 (64-Bit) — nutzt ausschließlich integrierte .NET-Framework-Bibliotheken (keine zusätzliche Runtime nötig).
* **Updates:** TrueClose prüft automatisch gegen `version.txt` in diesem Repository und aktualisiert sich mit einem Klick unter **Updates**.

---

## 🔒 Datenschutz & Sicherheit

* Keine Telemetrie an fremde Server, keine Werbung, kein Tracking.
* API-Keys und Einstellungen bleiben 100 % lokal unter `%APPDATA%\TrueClose\`.
* System- und Löschbefehle der KI erfordern eine Bestätigung und verschieben Dateien ausschließlich wiederherstellbar in den Papierkorb.
