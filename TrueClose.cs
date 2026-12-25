using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace TrueCloseApp
{

    static class AppInfo
    {
        public const string CurrentVersion = "5.9.1";
        public const string DefaultUpdateRepo = "kartbro6767/TrueClose";
        public const string CurrentChangelog =
            "• Neuer Reiter \"✦ KI-Assistent\" (Gemini, ChatGPT / OpenAI & lokale Ollama-KI): Liest live deine echten PC-Daten (CPU/GPU/RAM, Top-Prozesse, Temperaturen, Treiber, Akku) aus, diagnostiziert Probleme & schlägt ausführbare 1-Klick-Reparatur-Aktionen vor\r\n" +
            "• Kostenloser 1-Klick Web-Modus (ohne API-Key): Kopiert Live-PC-Daten + deine Frage direkt in die Zwischenablage & öffnet Gemini Web (einfach Strg+V)\r\n" +
            "• Voller Laptop-Support: Automatische Akku-/Netzteil-Erkennung, Laptop-Sparmodus (pausiert 0,5 ms Timer & schaltet auf Ausbalanciert im Akkubetrieb, volle Leistung am Netzteil), bessere Hybrid-GPU-Erkennung (Optimus/SmartShift) & kompaktere Fenster-Mindestgröße\r\n" +
            "• Weiterhin extrem sparsam (~3–6 MB im Tray, 0 Zusatz-DLLs)";
    }

    class UpdateCheckResult
    {
        public bool Success;
        public bool UpdateAvailable;
        public string LatestVersion;
        public string Changelog;
        public string Branch;
        public string RepoSlug;
        public string ErrorMessage;
    }

    static class AutoUpdater
    {
        public static string InstallDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TrueClose"); }
        }

        public static string RepoFileInInstallDir
        {
            get { return Path.Combine(InstallDir, "update_repo.txt"); }
        }

        public static string NormalizeRepoSlug(string input)
        {
            if (string.IsNullOrEmpty(input)) return "";
            string s = input.Trim();
            if (s.StartsWith("#")) return "";
            s = s.Replace("\\", "/");
            int ghIdx = s.IndexOf("github.com/", StringComparison.OrdinalIgnoreCase);
            if (ghIdx >= 0) s = s.Substring(ghIdx + 11);
            int rawIdx = s.IndexOf("raw.githubusercontent.com/", StringComparison.OrdinalIgnoreCase);
            if (rawIdx >= 0) s = s.Substring(rawIdx + 26);
            s = s.Trim('/');
            if (s.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) s = s.Substring(0, s.Length - 4);

            string[] parts = s.Split(new char[] { '/' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                string owner = parts[0].Trim();
                string repo = parts[1].Trim();
                if (owner.Equals("DEIN-GITHUB-NAME", StringComparison.OrdinalIgnoreCase)) return "";
                if (owner.Length > 0 && repo.Length > 0) return owner + "/" + repo;
            }
            return "";
        }

        public static string ResolveEffectiveRepo(string settingsRepo)
        {
            string fixedRepo = NormalizeRepoSlug(AppInfo.DefaultUpdateRepo);
            if (fixedRepo.Length > 0) return fixedRepo;
            return NormalizeRepoSlug(settingsRepo);
        }

        private static void EnableTls12()
        {
            try
            {
                // 3072 = SecurityProtocolType.Tls12 (compatible with .NET 4.0 compiler)
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
            }
            catch { }
        }

        public static UpdateCheckResult CheckForUpdate(string repoInput)
        {
            UpdateCheckResult res = new UpdateCheckResult();
            string slug = NormalizeRepoSlug(repoInput);
            res.RepoSlug = slug;

            if (string.IsNullOrEmpty(slug))
            {
                res.Success = false;
                res.ErrorMessage = "Noch kein GitHub-Repository eingetragen (z. B. DeinName/TrueClose).";
                return res;
            }

            EnableTls12();
            string[] branches = new string[] { "main", "master" };
            string lastErr = "";

            foreach (string branch in branches)
            {
                string url = string.Format("https://raw.githubusercontent.com/{0}/{1}/version.txt?t={2}", slug, branch, DateTime.UtcNow.Ticks);
                try
                {
                    using (WebClient wc = new WebClient())
                    {
                        wc.Encoding = Encoding.UTF8;
                        wc.Headers.Add("User-Agent", "TrueClose-Updater/" + AppInfo.CurrentVersion);
                        wc.Headers.Add("Cache-Control", "no-cache");
                        string raw = wc.DownloadString(url);
                        if (string.IsNullOrEmpty(raw)) continue;

                        string[] lines = raw.Replace("\r\n", "\n").Split('\n');
                        string verLine = "";
                        List<string> notes = new List<string>();
                        foreach (string ln in lines)
                        {
                            string t = ln.Trim();
                            if (verLine.Length == 0)
                            {
                                if (t.Length > 0) verLine = t.TrimStart('v', 'V', '\uFEFF');
                            }
                            else
                            {
                                notes.Add(ln.TrimEnd());
                            }
                        }

                        Version remoteVer;
                        Version localVer;
                        if (!TryParseVersion(verLine, out remoteVer) || !TryParseVersion(AppInfo.CurrentVersion, out localVer))
                        {
                            res.Success = false;
                            res.ErrorMessage = "Ungültige Versionsnummer in version.txt: \"" + verLine + "\" (erwartet z. B. 4.3.0).";
                            return res;
                        }

                        res.Success = true;
                        res.Branch = branch;
                        res.LatestVersion = remoteVer.ToString();
                        res.UpdateAvailable = (remoteVer > localVer);
                        res.Changelog = string.Join(Environment.NewLine, notes.ToArray()).Trim();
                        if (res.Changelog.Length == 0) res.Changelog = "Keine Änderungsnotizen in version.txt angegeben.";
                        return res;
                    }
                }
                catch (WebException wex)
                {
                    HttpWebResponse resp = wex.Response as HttpWebResponse;
                    if (resp != null && resp.StatusCode == HttpStatusCode.NotFound)
                    {
                        lastErr = "Datei version.txt nicht im Repo \"" + slug + "\" gefunden (Branch main/master geprüft).";
                        continue;
                    }
                    lastErr = "Verbindungsfehler: " + wex.Message;
                }
                catch (Exception ex)
                {
                    lastErr = ex.Message;
                }
            }

            res.Success = false;
            res.ErrorMessage = lastErr.Length > 0 ? lastErr : "Konnte GitHub nicht erreichen.";
            return res;
        }

        private static bool TryParseVersion(string text, out Version ver)
        {
            ver = null;
            if (string.IsNullOrEmpty(text)) return false;
            string clean = text.Trim().TrimStart('v', 'V');
            string[] parts = clean.Split('.');
            if (parts.Length == 1) clean = clean + ".0.0";
            else if (parts.Length == 2) clean = clean + ".0";
            try
            {
                ver = new Version(clean);
                return true;
            }
            catch { return false; }
        }

        public static string DownloadCompileAndPrepareSwap(string repoSlug, string branch, out string swapBatPath)
        {
            swapBatPath = null;
            EnableTls12();

            if (!Directory.Exists(InstallDir)) Directory.CreateDirectory(InstallDir);

            string csUrl = string.Format("https://raw.githubusercontent.com/{0}/{1}/TrueClose.cs?t={2}", repoSlug, branch, DateTime.UtcNow.Ticks);
            string tempCs = Path.Combine(InstallDir, "TrueClose_update.cs");
            string newExe = Path.Combine(InstallDir, "TrueClose_new.exe");

            string downloadedCode;
            try
            {
                using (WebClient wc = new WebClient())
                {
                    wc.Encoding = Encoding.UTF8;
                    wc.Headers.Add("User-Agent", "TrueClose-Updater/" + AppInfo.CurrentVersion);
                    wc.Headers.Add("Cache-Control", "no-cache");
                    downloadedCode = wc.DownloadString(csUrl);
                }
            }
            catch (Exception ex)
            {
                return "Download von TrueClose.cs fehlgeschlagen: " + ex.Message;
            }

            if (string.IsNullOrEmpty(downloadedCode) || !downloadedCode.Contains("namespace TrueCloseApp") || !downloadedCode.Contains("static void Main"))
            {
                return "Heruntergeladene TrueClose.cs ist ungültig oder unvollständig (Update abgebrochen, alte App bleibt unberührt).";
            }

            File.WriteAllText(tempCs, downloadedCode, new UTF8Encoding(true));

            // Find built-in Windows .NET C# compiler
            string winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            string csc = Path.Combine(winDir, @"Microsoft.NET\Framework64\v4.0.30319\csc.exe");
            if (!File.Exists(csc)) csc = Path.Combine(winDir, @"Microsoft.NET\Framework\v4.0.30319\csc.exe");
            if (!File.Exists(csc)) return "Windows .NET Compiler (csc.exe) nicht gefunden.";

            if (File.Exists(newExe)) { try { File.Delete(newExe); } catch { } }

            string icoFile = Path.Combine(InstallDir, "TrueClose.ico");
            string icoArg = File.Exists(icoFile) ? ("/win32icon:\"" + icoFile + "\" ") : "";
            string args = string.Format(
                "/nologo /target:winexe /optimize+ /codepage:65001 {0}/out:\"{1}\" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll \"{2}\"",
                icoArg, newExe, tempCs
            );

            string compilerOut = "";
            int exitCode = -1;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(csc, args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                using (Process pr = Process.Start(psi))
                {
                    compilerOut = pr.StandardOutput.ReadToEnd() + "\n" + pr.StandardError.ReadToEnd();
                    pr.WaitForExit(30000);
                    exitCode = pr.ExitCode;
                }
            }
            catch (Exception ex)
            {
                return "Kompilierung fehlgeschlagen: " + ex.Message;
            }

            if (exitCode != 0 || !File.Exists(newExe))
            {
                string shortErr = compilerOut.Trim();
                if (shortErr.Length > 260) shortErr = shortErr.Substring(0, 260) + "...";
                return "Fehler beim Erstellen der neuen Version (alte App bleibt sicher erhalten): " + shortErr;
            }

            // Prepare atomic self-swap batch script
            string currentExe = Application.ExecutablePath;
            string targetCs = Path.Combine(InstallDir, "TrueClose.cs");
            string bat = Path.Combine(InstallDir, "apply_update.bat");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("@echo off");
            sb.AppendLine("timeout /t 1 /nobreak >nul");
            sb.AppendLine(":retry");
            sb.AppendLine("move /Y \"" + newExe + "\" \"" + currentExe + "\" >nul 2>&1");
            sb.AppendLine("if errorlevel 1 (");
            sb.AppendLine("  timeout /t 1 /nobreak >nul");
            sb.AppendLine("  goto retry");
            sb.AppendLine(")");
            sb.AppendLine("move /Y \"" + tempCs + "\" \"" + targetCs + "\" >nul 2>&1");
            sb.AppendLine("start \"\" \"" + currentExe + "\"");
            sb.AppendLine("del \"%~f0\"");

            File.WriteAllText(bat, sb.ToString(), Encoding.Default);
            swapBatPath = bat;
            return null; // null = success
        }

        public static string ExportGitHubUploadFolder()
        {
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string outDir = Path.Combine(desk, "TrueClose_GitHub_Upload");
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            string srcCs = Path.Combine(InstallDir, "TrueClose.cs");
            if (File.Exists(srcCs))
            {
                File.Copy(srcCs, Path.Combine(outDir, "TrueClose.cs"), true);
            }
            string verTxt = AppInfo.CurrentVersion + "\r\n- Neue Version von TrueClose\r\n- Verbesserungen & Bugfixes\r\n";
            File.WriteAllText(Path.Combine(outDir, "version.txt"), verTxt, new UTF8Encoding(false));
            return outDir;
        }

        public static string ExportFriendsShareFolder(string repoSlug)
        {
            string desk = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string outDir = Path.Combine(desk, "TrueClose_Fuer_Freunde");
            if (!Directory.Exists(outDir)) Directory.CreateDirectory(outDir);

            string srcCs = Path.Combine(InstallDir, "TrueClose.cs");
            if (File.Exists(srcCs)) File.Copy(srcCs, Path.Combine(outDir, "TrueClose.cs"), true);

            if (!string.IsNullOrEmpty(repoSlug))
            {
                File.WriteAllText(Path.Combine(outDir, "update_repo.txt"), repoSlug + "\r\n", new UTF8Encoding(false));
            }

            string installer =
                "@echo off\r\n" +
                "chcp 65001 >nul\r\n" +
                "title TrueClose - Einrichtung\r\n" +
                "color 0B\r\n" +
                "if not exist \"%~dp0TrueClose.cs\" (echo Bitte zuerst ZIP komplett entpacken! & pause & exit /b 1)\r\n" +
                "set \"CSC=%WINDIR%\\Microsoft.NET\\Framework64\\v4.0.30319\\csc.exe\"\r\n" +
                "if not exist \"%CSC%\" set \"CSC=%WINDIR%\\Microsoft.NET\\Framework\\v4.0.30319\\csc.exe\"\r\n" +
                "set \"INSTALL_DIR=%LOCALAPPDATA%\\TrueClose\"\r\n" +
                "if not exist \"%INSTALL_DIR%\" mkdir \"%INSTALL_DIR%\"\r\n" +
                "taskkill /F /IM TrueClose.exe >nul 2>&1\r\n" +
                "timeout /t 1 /nobreak >nul\r\n" +
                "copy /Y \"%~dp0TrueClose.cs\" \"%INSTALL_DIR%\\TrueClose.cs\" >nul\r\n" +
                "if exist \"%~dp0update_repo.txt\" copy /Y \"%~dp0update_repo.txt\" \"%INSTALL_DIR%\\update_repo.txt\" >nul\r\n" +
                "\"%CSC%\" /nologo /target:winexe /optimize+ /codepage:65001 /out:\"%INSTALL_DIR%\\TrueClose.exe\" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll \"%INSTALL_DIR%\\TrueClose.cs\"\r\n" +
                "if errorlevel 1 (echo Fehler beim Erstellen! & pause & exit /b 1)\r\n" +
                "powershell -NoProfile -ExecutionPolicy Bypass -Command \"$ws = New-Object -ComObject WScript.Shell; $s1 = $ws.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Desktop')) 'TrueClose.lnk')); $s1.TargetPath = '%INSTALL_DIR%\\TrueClose.exe'; $s1.WorkingDirectory = '%INSTALL_DIR%'; $s1.Save(); $s2 = $ws.CreateShortcut((Join-Path ([Environment]::GetFolderPath('Programs')) 'TrueClose.lnk')); $s2.TargetPath = '%INSTALL_DIR%\\TrueClose.exe'; $s2.WorkingDirectory = '%INSTALL_DIR%'; $s2.Save()\"\r\n" +
                "reg add \"HKCU\\Software\\Microsoft\\Windows\\CurrentVersion\\Run\" /v \"TrueClose\" /t REG_SZ /d \"\\\"%INSTALL_DIR%\\TrueClose.exe\\\" --minimized\" /f >nul\r\n" +
                "start \"\" \"%INSTALL_DIR%\\TrueClose.exe\"\r\n" +
                "timeout /t 2 >nul\r\n";

            File.WriteAllText(Path.Combine(outDir, "Start_und_Installieren.bat"), installer, new UTF8Encoding(false));
            return outDir;
        }
    }

    static class NativeMethods
    {
        public delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        public struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        public struct MEMORYSTATUSEX
        {
            public uint dwLength;
            public uint dwMemoryLoad;
            public ulong ullTotalPhys;
            public ulong ullAvailPhys;
            public ulong ullTotalPageFile;
            public ulong ullAvailPageFile;
            public ulong ullTotalVirtual;
            public ulong ullAvailVirtual;
            public ulong ullAvailExtendedVirtual;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct FILETIME
        {
            public uint dwLowDateTime;
            public uint dwHighDateTime;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct PROCESSENTRY32
        {
            public uint dwSize;
            public uint cntUsage;
            public uint th32ProcessID;
            public IntPtr th32DefaultHeapID;
            public uint th32ModuleID;
            public uint cntThreads;
            public uint th32ParentProcessID;
            public int pcPriClassBase;
            public uint dwFlags;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            public string szExeFile;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_MEMORY_COUNTERS
        {
            public uint cb;
            public uint PageFaultCount;
            public UIntPtr PeakWorkingSetSize;
            public UIntPtr WorkingSetSize;
            public UIntPtr QuotaPeakPagedPoolUsage;
            public UIntPtr QuotaPagedPoolUsage;
            public UIntPtr QuotaPeakNonPagedPoolUsage;
            public UIntPtr QuotaNonPagedPoolUsage;
            public UIntPtr PagefileUsage;
            public UIntPtr PeakPagefileUsage;
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct DEVMODE
        {
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmDeviceName;
            public short dmSpecVersion;
            public short dmDriverVersion;
            public short dmSize;
            public short dmDriverExtra;
            public int dmFields;
            public int dmPositionX;
            public int dmPositionY;
            public int dmDisplayOrientation;
            public int dmDisplayFixedOutput;
            public short dmColor;
            public short dmDuplex;
            public short dmYResolution;
            public short dmTTOption;
            public short dmCollate;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
            public string dmFormName;
            public short dmLogPixels;
            public int dmBitsPerPel;
            public int dmPelsWidth;
            public int dmPelsHeight;
            public int dmDisplayFlags;
            public int dmDisplayFrequency;
            public int dmICMMethod;
            public int dmICMIntent;
            public int dmMediaType;
            public int dmDitherType;
            public int dmReserved1;
            public int dmReserved2;
            public int dmPanningWidth;
            public int dmPanningHeight;
        }

        public const int GWL_EXSTYLE = -20;
        public const int WS_EX_TOOLWINDOW = 0x00000080;
        public const int WS_EX_APPWINDOW = 0x00040000;
        public const int WS_EX_NOACTIVATE = 0x08000000;
        public const int WS_EX_TOPMOST = 0x00000008;
        public const int WM_NCLBUTTONDOWN = 0x00A1;
        public const int WM_HOTKEY = 0x0312;
        public const int HTCAPTION = 0x02;
        public const int DWMWA_CLOAKED = 14;
        public const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
        public const int DWMWA_WINDOW_CORNER_PREFERENCE = 33;
        public const int DWMWCP_ROUND = 2;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint PROCESS_SET_QUOTA = 0x0100;
        public const uint TH32CS_SNAPPROCESS = 0x00000002;
        public const uint GW_OWNER = 4;
        public const int ENUM_CURRENT_SETTINGS = -1;
        public const uint SPI_GETMOUSE = 0x0003;
        public const uint SPI_SETMOUSE = 0x0004;
        public const uint SPIF_UPDATEINIFILE = 0x01;
        public const uint SPIF_SENDCHANGE = 0x02;
        public const uint MOD_ALT = 0x0001;
        public const uint MOD_CONTROL = 0x0002;
        public const uint MOD_NOREPEAT = 0x4000;

        public const int QUNS_BUSY = 2;
        public const int QUNS_RUNNING_D3D_FULL_SCREEN = 3;

        [DllImport("user32.dll")]
        public static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool EnumChildWindows(IntPtr hWndParent, EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [DllImport("user32.dll")]
        public static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsWindowVisible(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern bool IsIconic(IntPtr hWnd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetWindow(IntPtr hWnd, uint uCmd);

        [DllImport("user32.dll")]
        public static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        public static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [DllImport("user32.dll")]
        public static extern int GetWindowTextLength(IntPtr hWnd);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);

        [DllImport("user32.dll")]
        public static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        public static extern bool SetProcessDPIAware();

        [DllImport("user32.dll")]
        public static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        public static extern IntPtr SendMessage(IntPtr hWnd, int Msg, int wParam, int lParam);

        [DllImport("user32.dll")]
        public static extern bool DestroyIcon(IntPtr handle);

        [DllImport("user32.dll")]
        public static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        public static void SendMediaKey(byte vk)
        {
            try
            {
                keybd_event(vk, 0, 0, UIntPtr.Zero);
                keybd_event(vk, 0, 2, UIntPtr.Zero);
            }
            catch { }
        }

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool UnregisterHotKey(IntPtr hWnd, int id);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        public static extern bool EnumDisplaySettings(string deviceName, int modeNum, ref DEVMODE devMode);

        [DllImport("user32.dll", SetLastError = true)]
        public static extern bool SystemParametersInfo(uint uiAction, uint uiParam, int[] pvParam, uint fWinIni);

        [DllImport("dwmapi.dll")]
        public static extern int DwmGetWindowAttribute(IntPtr hwnd, int dwAttribute, out int pvAttribute, int cbAttribute);

        [DllImport("dwmapi.dll")]
        public static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        public static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool GetSystemTimes(out FILETIME lpIdleTime, out FILETIME lpKernelTime, out FILETIME lpUserTime);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr OpenProcess(uint dwDesiredAccess, bool bInheritHandle, uint dwProcessId);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool CloseHandle(IntPtr hObject);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool QueryFullProcessImageName(IntPtr hProcess, int dwFlags, StringBuilder lpExeName, ref int lpdwSize);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern IntPtr CreateToolhelp32Snapshot(uint dwFlags, uint th32ProcessID);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool Process32First(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        public static extern bool Process32Next(IntPtr hSnapshot, ref PROCESSENTRY32 lppe);

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessWorkingSetSize(IntPtr hProcess, IntPtr dwMinimumWorkingSetSize, IntPtr dwMaximumWorkingSetSize);

        [DllImport("kernel32.dll")]
        public static extern IntPtr GetCurrentProcess();

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool EmptyWorkingSet(IntPtr hProcess);

        [DllImport("psapi.dll", SetLastError = true)]
        public static extern bool GetProcessMemoryInfo(IntPtr hProcess, out PROCESS_MEMORY_COUNTERS counters, uint size);

        [DllImport("shell32.dll")]
        public static extern int SHQueryUserNotificationState(out int pquns);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint SHEmptyRecycleBin(IntPtr hwnd, string pszRootPath, uint dwFlags);

        [DllImport("ntdll.dll", SetLastError = true)]
        public static extern int NtSetTimerResolution(uint desiredResolution, bool setResolution, out uint currentResolution);

        [StructLayout(LayoutKind.Sequential)]
        public struct PROCESS_POWER_THROTTLING_STATE
        {
            public uint Version;
            public uint ControlMask;
            public uint StateMask;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetProcessInformation(IntPtr hProcess, int processInformationClass, ref PROCESS_POWER_THROTTLING_STATE processInformation, uint processInformationSize);

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern uint ExtractIconEx(string lpszFile, int nIconIndex, IntPtr[] phiconLarge, IntPtr[] phiconSmall, uint nIcons);

        public static bool SetHighPrecisionTimer(bool enable)
        {
            try
            {
                uint cur;
                return NtSetTimerResolution(5000u, enable, out cur) == 0; // 5000 * 100ns = 0.5 ms!
            }
            catch { return false; }
        }

        public static void DisablePowerThrottlingForProcess(IntPtr hProcess)
        {
            if (hProcess == IntPtr.Zero) return;
            try
            {
                PROCESS_POWER_THROTTLING_STATE state = new PROCESS_POWER_THROTTLING_STATE();
                state.Version = 1u;
                state.ControlMask = 1u; // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                state.StateMask = 0u;   // Disable throttling (Full Speed!)
                SetProcessInformation(hProcess, 4, ref state, (uint)Marshal.SizeOf(typeof(PROCESS_POWER_THROTTLING_STATE)));
            }
            catch { }
        }

        public static Bitmap ExtractLargeExeIconBitmap(string filePath)
        {
            if (string.IsNullOrEmpty(filePath) || !File.Exists(filePath)) return null;
            IntPtr[] large = new IntPtr[1];
            try
            {
                uint count = ExtractIconEx(filePath, 0, large, null, 1);
                if (count > 0 && large[0] != IntPtr.Zero)
                {
                    using (Icon ic = Icon.FromHandle(large[0]))
                    {
                        Bitmap raw = ic.ToBitmap();
                        Bitmap smooth = new Bitmap(32, 32);
                        using (Graphics g = Graphics.FromImage(smooth))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.SmoothingMode = SmoothingMode.HighQuality;
                            g.DrawImage(raw, new Rectangle(0, 0, 32, 32));
                        }
                        raw.Dispose();
                        return smooth;
                    }
                }
            }
            catch { }
            finally
            {
                if (large[0] != IntPtr.Zero) { try { DestroyIcon(large[0]); } catch { } }
            }
            return null;
        }

        public static void TrimSelfMemory()
        {
            try
            {
                if (GC.GetTotalMemory(false) > 8 * 1024 * 1024)
                {
                    GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
                }
                IntPtr self = GetCurrentProcess();
                EmptyWorkingSet(self);
                SetProcessWorkingSetSize(self, (IntPtr)(-1), (IntPtr)(-1));
            }
            catch { }
        }

        public static string GetWindowTitleSafe(IntPtr hWnd)
        {
            try
            {
                int len = GetWindowTextLength(hWnd);
                if (len <= 0) return "";
                StringBuilder sb = new StringBuilder(Math.Min(len + 1, 256));
                GetWindowText(hWnd, sb, sb.Capacity);
                return sb.ToString().Trim();
            }
            catch { return ""; }
        }

        public static string GetProcessImagePath(uint pid)
        {
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return null;
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                if (QueryFullProcessImageName(hProc, 0, sb, ref size)) return sb.ToString();
            }
            catch { }
            finally { if (hProc != IntPtr.Zero) CloseHandle(hProc); }
            return null;
        }

        public static long GetProcessWorkingSetKB(uint pid)
        {
            IntPtr hProc = IntPtr.Zero;
            try
            {
                hProc = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
                if (hProc == IntPtr.Zero) return 0;
                PROCESS_MEMORY_COUNTERS pmc = new PROCESS_MEMORY_COUNTERS();
                pmc.cb = (uint)Marshal.SizeOf(typeof(PROCESS_MEMORY_COUNTERS));
                if (GetProcessMemoryInfo(hProc, out pmc, pmc.cb))
                {
                    return (long)(pmc.WorkingSetSize.ToUInt64() / 1024UL);
                }
            }
            catch { }
            finally { if (hProc != IntPtr.Zero) CloseHandle(hProc); }
            return 0;
        }

        public static bool IsWindowCloaked(IntPtr hWnd)
        {
            try
            {
                int cloaked = 0;
                int hr = DwmGetWindowAttribute(hWnd, DWMWA_CLOAKED, out cloaked, Marshal.SizeOf(typeof(int)));
                return (hr == 0 && cloaked != 0);
            }
            catch { return false; }
        }

        public static void ApplyDarkTitleBar(IntPtr hWnd)
        {
            try { int useDark = 1; DwmSetWindowAttribute(hWnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref useDark, Marshal.SizeOf(typeof(int))); }
            catch { }
        }

        public static void ApplyRoundedCorners(IntPtr hWnd)
        {
            try { int pref = DWMWCP_ROUND; DwmSetWindowAttribute(hWnd, DWMWA_WINDOW_CORNER_PREFERENCE, ref pref, Marshal.SizeOf(typeof(int))); }
            catch { }
        }

        public static MEMORYSTATUSEX GetMemoryInfo()
        {
            MEMORYSTATUSEX mem = new MEMORYSTATUSEX();
            mem.dwLength = (uint)Marshal.SizeOf(typeof(MEMORYSTATUSEX));
            try { GlobalMemoryStatusEx(ref mem); }
            catch { }
            return mem;
        }

        public static int GetPrimaryRefreshRate()
        {
            try
            {
                DEVMODE dm = new DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE));
                if (EnumDisplaySettings(null, ENUM_CURRENT_SETTINGS, ref dm) && dm.dmDisplayFrequency > 1) return dm.dmDisplayFrequency;
            }
            catch { }
            return 60;
        }

        public static bool IsMouseAccelDisabled()
        {
            try
            {
                int[] mp = new int[3];
                if (SystemParametersInfo(SPI_GETMOUSE, 0, mp, 0)) return mp[2] == 0;
            }
            catch { }
            return false;
        }

        public static void SetMouseAccelDisabled(bool disable)
        {
            try
            {
                int[] mp = new int[3];
                if (disable) { mp[0] = 0; mp[1] = 0; mp[2] = 0; }
                else { mp[0] = 6; mp[1] = 10; mp[2] = 1; }
                SystemParametersInfo(SPI_SETMOUSE, 0, mp, SPIF_UPDATEINIFILE | SPIF_SENDCHANGE);
            }
            catch { }
        }

        public static bool IsFullscreenGameRunning()
        {
            try
            {
                int state;
                if (SHQueryUserNotificationState(out state) == 0)
                    if (state == QUNS_RUNNING_D3D_FULL_SCREEN || state == QUNS_BUSY) return true;
            }
            catch { }
            return false;
        }

        public static List<LightProcInfo> TakeProcessSnapshot()
        {
            List<LightProcInfo> list = new List<LightProcInfo>(220);
            IntPtr snap = IntPtr.Zero;
            try
            {
                snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
                if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return list;
                PROCESSENTRY32 pe = new PROCESSENTRY32();
                pe.dwSize = (uint)Marshal.SizeOf(typeof(PROCESSENTRY32));
                if (Process32First(snap, ref pe))
                {
                    do
                    {
                        string exe = pe.szExeFile ?? "";
                        string name = exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? exe.Substring(0, exe.Length - 4) : exe;
                        list.Add(new LightProcInfo { Pid = pe.th32ProcessID, ParentPid = pe.th32ParentProcessID, Name = name });
                    }
                    while (Process32Next(snap, ref pe));
                }
            }
            catch { }
            finally { if (snap != IntPtr.Zero && snap != new IntPtr(-1)) CloseHandle(snap); }
            return list;
        }

        public static ulong FileTimeToUInt64(FILETIME ft)
        {
            return (((ulong)ft.dwHighDateTime) << 32) | ft.dwLowDateTime;
        }
    }

    struct LightProcInfo
    {
        public uint Pid;
        public uint ParentPid;
        public string Name;
    }

    class HardwareInfo
    {
        public string CpuName;
        public string GpuName;
        public int GpuVramGB;
        public int GpuTier;
        public int RamGB;
        public int ScreenWidth;
        public int ScreenHeight;
        public int RefreshRateHz;
        public bool IsLaptop;

        public static bool IsOnBatteryPower()
        {
            try
            {
                PowerStatus ps = SystemInformation.PowerStatus;
                if (ps.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery ||
                    ps.BatteryChargeStatus == BatteryChargeStatus.Unknown) return false;
                return (ps.PowerLineStatus == PowerLineStatus.Offline);
            }
            catch { return false; }
        }

        public static string GetPowerStatusText()
        {
            try
            {
                PowerStatus ps = SystemInformation.PowerStatus;
                if (ps.BatteryChargeStatus == BatteryChargeStatus.NoSystemBattery ||
                    ps.BatteryChargeStatus == BatteryChargeStatus.Unknown)
                    return "Desktop-PC (Netzstrom)";
                int pct = Math.Max(0, Math.Min(100, (int)Math.Round(ps.BatteryLifePercent * 100f)));
                bool plugged = (ps.PowerLineStatus == PowerLineStatus.Online);
                return plugged ? string.Format("Laptop • ⚡ Netzteil ({0}%)", pct) : string.Format("Laptop • 🔋 Akku ({0}%)", pct);
            }
            catch { return "Desktop-PC"; }
        }

        private static bool LooksLikeDedicatedGpu(string desc)
        {
            string u = (desc ?? "").ToUpperInvariant();
            if (u.Contains("NVIDIA") || u.Contains("GEFORCE") || u.Contains("QUADRO") || u.Contains("RTX") || u.Contains("GTX")) return true;
            if (u.Contains("RADEON RX") || u.Contains("RADEON PRO") || u.Contains("RADEON(TM) RX") || u.Contains("INTEL ARC")) return true;
            return false;
        }

        public static HardwareInfo Detect()
        {
            HardwareInfo hw = new HardwareInfo { CpuName = "Unbekannte CPU", GpuName = "Unbekannte GPU", GpuVramGB = 4, GpuTier = 2 };
            try
            {
                PowerStatus ps = SystemInformation.PowerStatus;
                hw.IsLaptop = (ps.BatteryChargeStatus != BatteryChargeStatus.NoSystemBattery && ps.BatteryChargeStatus != BatteryChargeStatus.Unknown);
            }
            catch { hw.IsLaptop = false; }

            try
            {
                using (RegistryKey cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", false))
                    if (cpuKey != null) { string cn = Convert.ToString(cpuKey.GetValue("ProcessorNameString")); if (!string.IsNullOrEmpty(cn)) hw.CpuName = cn.Trim(); }
            }
            catch { }

            try
            {
                ulong bestScore = 0; ulong bestVram = 0; string bestGpu = null;
                using (RegistryKey dispKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", false))
                {
                    if (dispKey != null)
                    {
                        foreach (string sub in dispKey.GetSubKeyNames())
                        {
                            if (sub.Length != 4) continue;
                            try
                            {
                                using (RegistryKey sk = dispKey.OpenSubKey(sub, false))
                                {
                                    if (sk == null) continue;
                                    string desc = Convert.ToString(sk.GetValue("DriverDesc"));
                                    if (string.IsNullOrEmpty(desc) || desc.IndexOf("Microsoft Basic", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                    ulong vram = 0;
                                    object qw = sk.GetValue("HardwareInformation.qwMemorySize");
                                    if (qw != null) { try { vram = Convert.ToUInt64(qw); } catch { } }
                                    if (vram == 0)
                                    {
                                        object ms = sk.GetValue("HardwareInformation.MemorySize");
                                        if (ms is byte[]) { byte[] b = (byte[])ms; if (b.Length >= 4) vram = BitConverter.ToUInt32(b, 0); }
                                        else if (ms != null) { try { vram = Convert.ToUInt64(ms); } catch { } }
                                    }
                                    // Prioritize dedicated GPU on hybrid laptops (NVIDIA Optimus / AMD SmartShift)!
                                    ulong score = vram + (LooksLikeDedicatedGpu(desc) ? (100UL * 1024UL * 1024UL * 1024UL) : 0UL);
                                    if (bestGpu == null || score > bestScore) { bestScore = score; bestVram = vram; bestGpu = desc.Trim(); }
                                }
                            }
                            catch { }
                        }
                    }
                }
                if (!string.IsNullOrEmpty(bestGpu))
                {
                    hw.GpuName = bestGpu;
                    hw.GpuVramGB = bestVram > 0 ? Math.Max(2, (int)Math.Round(bestVram / (1024.0 * 1024.0 * 1024.0))) : 8;
                    hw.GpuTier = EstimateGpuTier(bestGpu, hw.GpuVramGB);
                }
            }
            catch { }

            NativeMethods.MEMORYSTATUSEX mem = NativeMethods.GetMemoryInfo();
            hw.RamGB = Math.Max(4, (int)Math.Round(mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0)));
            Rectangle bounds = Screen.PrimaryScreen.Bounds;
            hw.ScreenWidth = bounds.Width; hw.ScreenHeight = bounds.Height;
            hw.RefreshRateHz = NativeMethods.GetPrimaryRefreshRate();
            return hw;
        }

        private static int EstimateGpuTier(string name, int vramGB)
        {
            string u = (name ?? "").ToUpperInvariant();
            if (u.Contains("5090") || u.Contains("5080") || u.Contains("4090") || u.Contains("4080") ||
                u.Contains("9070 XT") || u.Contains("7900 XTX") || u.Contains("7900 XT") || u.Contains("5070 TI")) return 5;
            if (u.Contains("9070") || u.Contains("5070") || u.Contains("4070 TI") || u.Contains("4070 SUPER") ||
                u.Contains("7900 GRE") || u.Contains("7800 XT") || u.Contains("3090") || u.Contains("3080 TI") || u.Contains("6950") || u.Contains("6900")) return 4;
            if (u.Contains("4070") || u.Contains("3080") || u.Contains("3070") || u.Contains("7700 XT") ||
                u.Contains("6800") || u.Contains("4060 TI") || u.Contains("5060 TI") || u.Contains("9060 XT")) return 3;
            if (u.Contains("4060") || u.Contains("3060") || u.Contains("7600") || u.Contains("6700") ||
                u.Contains("6600") || u.Contains("2070") || u.Contains("2080") || u.Contains("5060")) return 2;
            if (vramGB >= 16) return 4;
            if (vramGB >= 12) return 3;
            if (vramGB >= 8) return 2;
            return 1;
        }
    }

    static class DiagnosticsManager
    {
        public static bool RecordingEnabled = false;
        private static readonly List<string> _events = new List<string>();
        private static readonly object _lock = new object();

        public static string LocalLogPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrueClose");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return Path.Combine(dir, "diagnostics_log.txt");
            }
        }

        public static void Record(string category, string message)
        {
            if (!RecordingEnabled) return;
            string line = string.Format("[{0}] [{1}] {2}", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"), category, message);
            lock (_lock)
            {
                _events.Add(line);
                if (_events.Count > 600) _events.RemoveAt(0);
            }
            try { File.AppendAllText(LocalLogPath, line + Environment.NewLine, Encoding.UTF8); }
            catch { }
        }

        public static string ExportFullReport(HardwareInfo hw, List<GameEntry> games, SystemAuditResult audit)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("============================================================");
            sb.AppendLine("TrueClose Diagnose- & Bug-Report (Lokal erstellt)");
            sb.AppendLine("Version: v" + AppInfo.CurrentVersion + "  |  Zeit: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Hinweis: Enthaelt KEINE Passwoerter, Browserdaten oder privaten Dateien.");
            sb.AppendLine("============================================================");
            sb.AppendLine();
            sb.AppendLine("[HARDWARE]");
            if (hw != null)
            {
                sb.AppendLine("CPU: " + hw.CpuName);
                sb.AppendLine("GPU: " + hw.GpuName + " (" + hw.GpuVramGB + " GB, Tier " + hw.GpuTier + "/5)");
                sb.AppendLine("RAM: " + hw.RamGB + " GB");
                sb.AppendLine("Monitor: " + hw.ScreenWidth + "x" + hw.ScreenHeight + " @ " + hw.RefreshRateHz + " Hz");
            }
            sb.AppendLine("OS: " + Environment.OSVersion.VersionString + " (64-Bit: " + Environment.Is64BitOperatingSystem + ")");
            sb.AppendLine();

            if (audit != null)
            {
                sb.AppendLine("[MAINBOARD, BIOS & XMP]");
                sb.AppendLine("Board: " + audit.BoardManufacturer + " " + audit.BoardProduct);
                sb.AppendLine("BIOS: " + audit.BiosVersion + " (" + audit.BiosDate + ")");
                sb.AppendLine("RAM/XMP: " + audit.XmpSummary);
                sb.AppendLine("Health: " + audit.HealthSummary);
                foreach (DriverInfoItem d in audit.Drivers)
                {
                    sb.AppendLine("  Treiber [" + d.Category + "]: " + d.DeviceName + " | Ver=" + d.Version + " | Datum=" + d.DateStr);
                }
                sb.AppendLine();
            }

            sb.AppendLine("[ERKANNTE SPIELE & CONFIGS (" + (games != null ? games.Count : 0) + ")]");
            if (games != null)
            {
                foreach (GameEntry g in games)
                {
                    sb.AppendLine(string.Format("  - {0} | Quelle={1} | AppId={2} | Type={3} | Exe={4} | Config={5} | Icon={6}",
                        g.Name, g.Source, g.AppId ?? "-", g.ConfigType, g.ExePath ?? "-", g.ConfigPath ?? "NICHT GEFUNDEN", g.IconPath ?? "EXE"));
                }
            }
            sb.AppendLine();

            sb.AppendLine("[EREIGNIS-PROTOKOLL]");
            lock (_lock)
            {
                foreach (string ev in _events) sb.AppendLine("  " + ev);
            }
            if (_events.Count == 0 && File.Exists(LocalLogPath))
            {
                try
                {
                    string[] tail = File.ReadAllLines(LocalLogPath, Encoding.UTF8);
                    int start = Math.Max(0, tail.Length - 120);
                    for (int i = start; i < tail.Length; i++) sb.AppendLine("  " + tail[i]);
                }
                catch { }
            }

            string desk = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string outPath = Path.Combine(desk, "TrueClose_Diagnose.txt");
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            return outPath;
        }
    }


    class AiSuggestedAction
    {
        public string Code;
        public string Parameter;
        public string Label;
    }

    class AiChatResponse
    {
        public bool Success;
        public string ReplyText;
        public string ErrorMessage;
        public List<AiSuggestedAction> Actions;

        public AiChatResponse()
        {
            Actions = new List<AiSuggestedAction>();
        }
    }

    static class AiAssistantEngine
    {
        private static string KeyFilePath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrueClose");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return Path.Combine(dir, "ai_key.dat");
            }
        }

        public static void SaveApiKey(string rawKey)
        {
            try
            {
                if (string.IsNullOrEmpty(rawKey)) { if (File.Exists(KeyFilePath)) File.Delete(KeyFilePath); return; }
                byte[] bytes = Encoding.UTF8.GetBytes(rawKey.Trim());
                for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(bytes[i] ^ 0x5A);
                File.WriteAllText(KeyFilePath, Convert.ToBase64String(bytes), Encoding.ASCII);
            }
            catch { }
        }

        public static string LoadApiKey()
        {
            try
            {
                if (!File.Exists(KeyFilePath)) return "";
                byte[] bytes = Convert.FromBase64String(File.ReadAllText(KeyFilePath, Encoding.ASCII).Trim());
                for (int i = 0; i < bytes.Length; i++) bytes[i] = (byte)(bytes[i] ^ 0x5A);
                return Encoding.UTF8.GetString(bytes);
            }
            catch { return ""; }
        }

        public static string JsonEscape(string s)
        {
            if (s == null) return "";
            StringBuilder sb = new StringBuilder(s.Length + 16);
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                if (c == '\\') sb.Append("\\\\");
                else if (c == '"') sb.Append("\\\"");
                else if (c == '\n') sb.Append("\\n");
                else if (c == '\r') sb.Append("\\r");
                else if (c == '\t') sb.Append("\\t");
                else if (c < 32) sb.Append("\\u" + ((int)c).ToString("x4"));
                else sb.Append(c);
            }
            return sb.ToString();
        }

        // Clean zero-dependency JSON string value extractor (handles \n, \", \\, \uXXXX!)
        public static string ExtractJsonStringField(string json, string fieldName, int startIndex)
        {
            if (string.IsNullOrEmpty(json)) return null;
            string token = "\"" + fieldName + "\"";
            int pos = json.IndexOf(token, Math.Max(0, startIndex), StringComparison.Ordinal);
            if (pos < 0) return null;
            pos = json.IndexOf(':', pos + token.Length);
            if (pos < 0) return null;
            pos++;
            while (pos < json.Length && char.IsWhiteSpace(json[pos])) pos++;
            if (pos >= json.Length || json[pos] != '"') return null;
            pos++;

            StringBuilder sb = new StringBuilder();
            while (pos < json.Length)
            {
                char c = json[pos++];
                if (c == '"') return sb.ToString();
                if (c == '\\' && pos < json.Length)
                {
                    char esc = json[pos++];
                    if (esc == 'n') sb.Append('\n');
                    else if (esc == 'r') sb.Append('\r');
                    else if (esc == 't') sb.Append('\t');
                    else if (esc == '"') sb.Append('"');
                    else if (esc == '\\') sb.Append('\\');
                    else if (esc == '/') sb.Append('/');
                    else if (esc == 'u' && pos + 4 <= json.Length)
                    {
                        int code;
                        if (int.TryParse(json.Substring(pos, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out code))
                            sb.Append((char)code);
                        pos += 4;
                    }
                    else sb.Append(esc);
                }
                else sb.Append(c);
            }
            return sb.ToString();
        }

        public static string BuildSystemPrompt()
        {
            return
                "Du bist der eingebaute TrueClose PC- & Laptop-Performance-Assistent auf dem Windows-Rechner des Nutzers. " +
                "Antworte direkt, klar, hilfsbereit und auf Deutsch (kurz & auf den Punkt, ohne Floskeln). " +
                "Dir werden aktuelle Live-Daten dieses PCs/Laptops mitgegeben (CPU, GPU, RAM, Top-Prozesse, Akku/Netzteil, Treiber, Temperaturen, letzte Logs). " +
                "Analysiere diese echten Werte genau.\n\n" +
                "WICHTIG — Du kannst dem Nutzer sichere TrueClose-Reparatur-Aktionen vorschlagen, die er per 1 Klick direkt in TrueClose ausführen kann! " +
                "Füge passende Aktions-Tags NUR wenn sinnvoll am Ende deiner Antwort in eigenen Zeilen ein (exakt so geschrieben):\n" +
                "[ACTION:CLEAN_BG] (Hintergrund-Apps leeren & RAM freigeben)\n" +
                "[ACTION:RAM_BOOST] (Arbeitsspeicher sofort trimmen)\n" +
                "[ACTION:GAMING_TURBO] (Gaming-Turbo: Ultimative Leistung + Aufräumen)\n" +
                "[ACTION:POWER_BALANCED] (Energieprofil Ausbalanciert für Laptop-Akku/Kühlung)\n" +
                "[ACTION:CLEAN_TEMP] (Windows Temp-Dateien bereinigen)\n" +
                "[ACTION:CLEAN_SHADERS] (GPU/DirectX Shader-Cache leeren)\n" +
                "[ACTION:FLUSH_DNS] (DNS-Cache / Netzwerk zurücksetzen)\n" +
                "[ACTION:CHECK_DRIVERS] (Treiber- & Windows-Update-Scan öffnen)\n" +
                "[ACTION:KILL_APP:Prozessname] (Eine bestimmte unnötige App wie z. B. OneDrive oder EpicWebHelper sauber beenden — niemals Windows-Systemprozesse!)";
        }

        public static AiChatResponse SendChatQuery(string provider, string model, string apiKey, string customEndpoint, string pcContext, string userQuestion)
        {
            AiChatResponse respObj = new AiChatResponse();
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                string sysPrompt = BuildSystemPrompt();
                string fullUserMsg = "=== AKTUELLE LIVE-DATEN MEINES PCs ===\n" + pcContext + "\n=== MEINE FRAGE ===\n" + userQuestion;

                string url;
                string bodyJson;
                string authHeader = null;

                if (provider == "Gemini")
                {
                    if (string.IsNullOrEmpty(apiKey)) { respObj.ErrorMessage = "Bitte gib deinen kostenlosen Google Gemini API-Key ein (oder nutze unten den 1-Klick Web-Modus ohne Key)."; return respObj; }
                    string mdl = string.IsNullOrEmpty(model) ? "gemini-2.5-flash" : model.Trim();
                    url = string.Format("https://generativelanguage.googleapis.com/v1beta/models/{0}:generateContent?key={1}", Uri.EscapeDataString(mdl), Uri.EscapeDataString(apiKey.Trim()));
                    bodyJson = "{\"system_instruction\":{\"parts\":[{\"text\":\"" + JsonEscape(sysPrompt) + "\"}]},\"contents\":[{\"role\":\"user\",\"parts\":[{\"text\":\"" + JsonEscape(fullUserMsg) + "\"}]}],\"generationConfig\":{\"temperature\":0.4,\"maxOutputTokens\":1200}}";
                }
                else if (provider == "Ollama")
                {
                    string mdl = string.IsNullOrEmpty(model) ? "llama3.2" : model.Trim();
                    url = string.IsNullOrEmpty(customEndpoint) ? "http://localhost:11434/api/chat" : customEndpoint.Trim();
                    bodyJson = "{\"model\":\"" + JsonEscape(mdl) + "\",\"stream\":false,\"messages\":[{\"role\":\"system\",\"content\":\"" + JsonEscape(sysPrompt) + "\"},{\"role\":\"user\",\"content\":\"" + JsonEscape(fullUserMsg) + "\"}]}";
                }
                else
                {
                    // OpenAI / ChatGPT / Custom OpenAI-compatible (Groq, OpenRouter, LM Studio)
                    if (string.IsNullOrEmpty(apiKey) && string.IsNullOrEmpty(customEndpoint))
                    { respObj.ErrorMessage = "Bitte gib deinen API-Key ein (oder nutze den 1-Klick Web-Modus ohne Key)."; return respObj; }
                    string mdl = string.IsNullOrEmpty(model) ? "gpt-4o-mini" : model.Trim();
                    url = string.IsNullOrEmpty(customEndpoint) ? "https://api.openai.com/v1/chat/completions" : customEndpoint.Trim();
                    if (!string.IsNullOrEmpty(apiKey)) authHeader = "Bearer " + apiKey.Trim();
                    bodyJson = "{\"model\":\"" + JsonEscape(mdl) + "\",\"temperature\":0.4,\"messages\":[{\"role\":\"system\",\"content\":\"" + JsonEscape(sysPrompt) + "\"},{\"role\":\"user\",\"content\":\"" + JsonEscape(fullUserMsg) + "\"}]}";
                }

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.Timeout = 35000;
                req.ReadWriteTimeout = 35000;
                req.UserAgent = "TrueClose/" + AppInfo.CurrentVersion;
                if (!string.IsNullOrEmpty(authHeader)) req.Headers.Add("Authorization", authHeader);

                byte[] payload = Encoding.UTF8.GetBytes(bodyJson);
                req.ContentLength = payload.Length;
                using (Stream reqStream = req.GetRequestStream()) reqStream.Write(payload, 0, payload.Length);

                string rawResponse;
                using (HttpWebResponse webResp = (HttpWebResponse)req.GetResponse())
                using (StreamReader sr = new StreamReader(webResp.GetResponseStream(), Encoding.UTF8))
                {
                    rawResponse = sr.ReadToEnd();
                }

                string extracted = null;
                if (provider == "Gemini")
                {
                    int partsIdx = rawResponse.IndexOf("\"parts\"", StringComparison.Ordinal);
                    extracted = ExtractJsonStringField(rawResponse, "text", partsIdx >= 0 ? partsIdx : 0);
                }
                else
                {
                    int msgIdx = rawResponse.IndexOf("\"message\"", StringComparison.Ordinal);
                    extracted = ExtractJsonStringField(rawResponse, "content", msgIdx >= 0 ? msgIdx : 0);
                }

                if (string.IsNullOrEmpty(extracted))
                {
                    respObj.ErrorMessage = "Unerwartete Antwort vom KI-Server.";
                    return respObj;
                }

                ParseActionsAndCleanText(extracted, respObj);
                respObj.Success = true;
                return respObj;
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                try
                {
                    if (wex.Response != null)
                    {
                        using (StreamReader sr = new StreamReader(wex.Response.GetResponseStream(), Encoding.UTF8))
                        {
                            string errBody = sr.ReadToEnd();
                            string msg = ExtractJsonStringField(errBody, "message", 0);
                            if (!string.IsNullOrEmpty(msg)) detail = msg;
                        }
                    }
                }
                catch { }
                respObj.ErrorMessage = "Verbindungsfehler (" + provider + "): " + detail;
                return respObj;
            }
            catch (Exception ex)
            {
                respObj.ErrorMessage = "KI-Fehler: " + ex.Message;
                return respObj;
            }
        }

        private static void ParseActionsAndCleanText(string rawText, AiChatResponse resp)
        {
            List<string> cleanLines = new List<string>();
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (string rawLine in rawText.Replace("\r\n", "\n").Split('\n'))
            {
                MatchCollection matches = Regex.Matches(rawLine, @"\[ACTION:([A-Z_]+)(?::([^\]]+))?\]");
                if (matches.Count > 0)
                {
                    foreach (Match m in matches)
                    {
                        string code = m.Groups[1].Value.Trim().ToUpperInvariant();
                        string param = m.Groups[2].Success ? m.Groups[2].Value.Trim() : "";
                        string key = code + ":" + param;
                        if (seen.Contains(key)) continue;
                        seen.Add(key);

                        string lbl = MapActionLabel(code, param);
                        if (!string.IsNullOrEmpty(lbl))
                            resp.Actions.Add(new AiSuggestedAction { Code = code, Parameter = param, Label = lbl });
                    }
                    string stripped = Regex.Replace(rawLine, @"\[ACTION:[^\]]+\]", "").Trim();
                    if (stripped.Length > 0) cleanLines.Add(stripped);
                }
                else
                {
                    cleanLines.Add(rawLine);
                }
            }
            resp.ReplyText = string.Join("\r\n", cleanLines.ToArray()).Trim();
        }

        private static string MapActionLabel(string code, string param)
        {
            if (code == "CLEAN_BG") return "🧹 Hintergrund-Apps leeren";
            if (code == "RAM_BOOST") return "⚡ RAM-Boost (Speicher trimmen)";
            if (code == "GAMING_TURBO") return "🚀 Gaming-Turbo aktivieren";
            if (code == "POWER_BALANCED") return "🔋 Profil: Ausbalanciert";
            if (code == "CLEAN_TEMP") return "🗑 Temp-Dateien löschen";
            if (code == "CLEAN_SHADERS") return "✨ Shader-Cache leeren";
            if (code == "FLUSH_DNS") return "🌐 DNS-Cache zurücksetzen";
            if (code == "CHECK_DRIVERS") return "⚙ Treiber & Updates scannen";
            if (code == "KILL_APP" && param.Length >= 2) return "✕ App beenden: " + param;
            return null;
        }
    }

    class DriverInfoItem
    {
        public string Category;
        public string DeviceName;
        public string Version;
        public string DateStr;
        public string StatusText;
        public Color StatusColor;
        public string OriginalStatusText;
        public Color OriginalStatusColor;
        public string DownloadUrl;

        public string Fingerprint { get { return (Category ?? "") + "::" + (Version ?? ""); } }
    }

    class SystemAuditResult
    {
        public string BoardManufacturer;
        public string BoardProduct;
        public string BoardRevision;
        public string BiosVersion;
        public string BiosDate;
        public string XmpStatusLabel;
        public Color XmpStatusColor;
        public string XmpSummary;
        public string XmpDetail;
        public string HealthSummary;
        public int MaxMonitorHz;
        public int CurrentMonitorHz;
        public bool HagsEnabled;
        public bool GameModeEnabled;
        public bool VbsActive;
        public string RebarStatusLabel;
        public Color RebarStatusColor;
        public List<DriverInfoItem> Drivers;
        public int PendingWinDriverUpdates;
        public string PendingWinUpdatesSummary;

        public SystemAuditResult()
        {
            BoardManufacturer = "Unbekannt";
            BoardProduct = "Unbekannt";
            BiosVersion = "-";
            BiosDate = "-";
            XmpStatusLabel = "Wird geprüft...";
            XmpStatusColor = Theme.AccentCyan;
            XmpSummary = "-";
            XmpDetail = "";
            HealthSummary = "";
            Drivers = new List<DriverInfoItem>();
            RebarStatusLabel = "ReBAR: Unbekannt";
            RebarStatusColor = Theme.TextSecondary;
            PendingWinDriverUpdates = 0;
            PendingWinUpdatesSummary = "";
        }
    }

    static class SystemAuditEngine
    {
        public static int DetectMaxRefreshRateForCurrentRes(int width, int height)
        {
            int maxHz = NativeMethods.GetPrimaryRefreshRate();
            try
            {
                NativeMethods.DEVMODE dm = new NativeMethods.DEVMODE();
                dm.dmSize = (short)Marshal.SizeOf(typeof(NativeMethods.DEVMODE));
                int mode = 0;
                while (NativeMethods.EnumDisplaySettings(null, mode, ref dm))
                {
                    if (dm.dmPelsWidth == width && dm.dmPelsHeight == height && dm.dmDisplayFrequency > maxHz)
                        maxHz = dm.dmDisplayFrequency;
                    mode++;
                    if (mode > 1000) break;
                }
            }
            catch { }
            return maxHz;
        }

        public static SystemAuditResult RunFullAudit(HardwareInfo hw)
        {
            SystemAuditResult res = new SystemAuditResult();
            res.CurrentMonitorHz = hw.RefreshRateHz;
            res.MaxMonitorHz = DetectMaxRefreshRateForCurrentRes(hw.ScreenWidth, hw.ScreenHeight);

            try
            {
                using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\BIOS", false))
                {
                    if (rk != null)
                    {
                        res.BoardManufacturer = Convert.ToString(rk.GetValue("BaseBoardManufacturer")) ?? "Unbekannt";
                        res.BoardProduct = Convert.ToString(rk.GetValue("BaseBoardProduct")) ?? "Unbekannt";
                        res.BoardRevision = Convert.ToString(rk.GetValue("BaseBoardVersion")) ?? "";
                        res.BiosVersion = Convert.ToString(rk.GetValue("BIOSVersion")) ?? "-";
                        res.BiosDate = Convert.ToString(rk.GetValue("BIOSReleaseDate")) ?? "-";
                    }
                }
            }
            catch { }

            try
            {
                using (RegistryKey hk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false))
                    if (hk != null) res.HagsEnabled = (Convert.ToInt32(hk.GetValue("HwSchMode", 0)) == 2);
            }
            catch { }
            try
            {
                using (RegistryKey gk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false))
                    if (gk != null) res.GameModeEnabled = (Convert.ToInt32(gk.GetValue("AutoGameModeEnabled", 1)) == 1);
            }
            catch { res.GameModeEnabled = true; }
            try
            {
                using (RegistryKey vk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", false))
                    if (vk != null) res.VbsActive = (Convert.ToInt32(vk.GetValue("Enabled", 0)) == 1);
            }
            catch { }

            // PowerShell CIM query: ALWAYS format DriverDate as unambiguous ISO yyyy-MM-dd!
            string psCmd =
                "$ErrorActionPreference='SilentlyContinue';" +
                "$mems = Get-CimInstance Win32_PhysicalMemory;" +
                "foreach($m in $mems){ Write-Output ('RAM|' + $m.Capacity + '|' + $m.Speed + '|' + $m.ConfiguredClockSpeed + '|' + $m.SMBIOSMemoryType + '|' + ($m.Manufacturer -replace '\\|','') + '|' + ($m.PartNumber -replace '\\|','')); }" +
                "function FmtDt($d){ if($d){ try { return ([datetime]$d).ToString('yyyy-MM-dd') } catch { return '' } } return '' };" +
                "$drvs = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceClass -in @('DISPLAY','NET','MEDIA','System') -and $_.DriverVersion };" +
                "$gpu = $drvs | Where-Object { $_.DeviceClass -eq 'DISPLAY' -and $_.DeviceName -notmatch 'Basic' } | Select-Object -First 1;" +
                "if($gpu){ Write-Output ('DRV|Grafikkarte (GPU)|' + $gpu.DeviceName + '|' + $gpu.DriverVersion + '|' + (FmtDt $gpu.DriverDate)); }" +
                "$chip = $drvs | Where-Object { $_.DeviceName -match 'AMD PCI|AMD GPIO|AMD PSP|AMD SMBus|AMD PPM|AMD 3D V-Cache|AMD Crash Defender|AMD I2C|Intel.*Chipset|PCI Express Root' } | Sort-Object DriverDate -Descending | Select-Object -First 1;" +
                "if($chip){ Write-Output ('DRV|Chipsatz|' + $chip.DeviceName + '|' + $chip.DriverVersion + '|' + (FmtDt $chip.DriverDate)); }" +
                "$aud = $drvs | Where-Object { $_.DeviceClass -eq 'MEDIA' -and $_.DeviceName -match 'Realtek|Audio|USB|Corsair|NVIDIA|AMD' } | Select-Object -First 1;" +
                "if($aud){ Write-Output ('DRV|Audio / Sound|' + $aud.DeviceName + '|' + $aud.DriverVersion + '|' + (FmtDt $aud.DriverDate)); }" +
                "$net = $drvs | Where-Object { $_.DeviceClass -eq 'NET' -and $_.DeviceName -notmatch 'WAN|Miniport|Bluetooth|Virtual|Nord|TAP|Hyper-V' } | Select-Object -First 1;" +
                "if($net){ Write-Output ('DRV|Netzwerk / LAN|' + $net.DeviceName + '|' + $net.DriverVersion + '|' + (FmtDt $net.DriverDate)); }" +
                "$rebar = 'U';" +
                "$large = Get-CimInstance Win32_PnPEntity | Where-Object { $_.Name -match 'Large Memory|Großer Speicher|Grosser Speicher' } | Select-Object -First 1;" +
                "if($large){ $rebar = '1'; }" +
                "if($rebar -ne '1'){ $mRanges = Get-CimInstance Win32_DeviceMemoryAddress; foreach($r in $mRanges){ if((([uint64]$r.EndingAddress - [uint64]$r.StartingAddress) -ge 536870912) -or ([uint64]$r.StartingAddress -ge 4294967296)){ $rebar = '1'; break } } }" +
                "Write-Output ('REBAR|' + $rebar);" +
                "try { $s = New-Object -ComObject Microsoft.Update.Session; $u = $s.CreateUpdateSearcher(); $u.Online = $true; $r = $u.Search('IsInstalled=0 and Type=''Driver'' and IsHidden=0'); foreach($up in $r.Updates){ Write-Output ('WU|' + ($up.Title -replace '\\|','')); } } catch {}";

            List<string> ramLines = new List<string>();
            List<string> drvLines = new List<string>();
            List<string> wuDriverUpdates = new List<string>();

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psCmd + "\"");
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.StandardOutputEncoding = Encoding.UTF8;
                using (Process pr = Process.Start(psi))
                {
                    string output = pr.StandardOutput.ReadToEnd();
                    pr.WaitForExit(9000);
                    foreach (string raw in output.Replace("\r\n", "\n").Split('\n'))
                    {
                        string ln = raw.Trim();
                        if (ln.StartsWith("RAM|")) ramLines.Add(ln);
                        else if (ln.StartsWith("DRV|")) drvLines.Add(ln);
                        else if (ln.StartsWith("WU|")) { string wt = ln.Substring(3).Trim(); if (wt.Length > 0) wuDriverUpdates.Add(wt); }
                        else if (ln.StartsWith("REBAR|"))
                        {
                            bool rbOn = (ln == "REBAR|1") || CheckRegistryRebarHint();
                            if (rbOn)
                            {
                                res.RebarStatusLabel = "✓ ReBAR / SAM: AN";
                                res.RebarStatusColor = Theme.AccentGreen;
                            }
                            else
                            {
                                res.RebarStatusLabel = "ℹ ReBAR / SAM: im GPU-Treiber prüfen";
                                res.RebarStatusColor = Theme.AccentCyan;
                            }
                        }
                    }
                }
            }
            catch { }

            EvaluateXmpStatus(res, ramLines, hw);

            // 1. Mainboard & BIOS (parse US MM/dd/yyyy registry date cleanly!)
            DateTime biosDt;
            bool biosOk = TryParseFlexibleDate(res.BiosDate, out biosDt);
            string biosDatePretty = biosOk ? biosDt.ToString("dd.MM.yyyy") : (string.IsNullOrEmpty(res.BiosDate) ? "-" : res.BiosDate.Trim());
            Color biosColor;
            string biosStatus = EvaluateDateStatus(biosOk, biosDt, 18, out biosColor);

            res.Drivers.Add(new DriverInfoItem
            {
                Category = "Mainboard & BIOS",
                DeviceName = (res.BoardManufacturer + " " + res.BoardProduct).Trim(),
                Version = res.BiosVersion,
                DateStr = biosDatePretty,
                StatusText = biosStatus,
                StatusColor = biosColor,
                DownloadUrl = BuildBoardSupportUrl(res.BoardManufacturer, res.BoardProduct, true)
            });

            // 2. Detected drivers (GPU, Chipset, Audio, LAN)
            foreach (string dl in drvLines)
            {
                string[] parts = dl.Split('|');
                if (parts.Length < 5) continue;
                string cat = parts[1].Trim();
                string dev = parts[2].Trim();
                string ver = parts[3].Trim();
                DateTime drvDt;
                bool dtOk = TryParseFlexibleDate(parts[4].Trim(), out drvDt);
                string dtPretty = dtOk ? drvDt.ToString("dd.MM.yyyy") : "-";

                int maxMonths = cat.Contains("GPU") ? 4 : (cat.Contains("Chipsatz") ? 12 : 18);
                Color stCol;
                string stText = EvaluateDateStatus(dtOk, drvDt, maxMonths, out stCol);
                string url = BuildDriverDownloadUrl(cat, dev, hw, res);
                res.Drivers.Add(new DriverInfoItem
                {
                    Category = cat,
                    DeviceName = dev,
                    Version = ver,
                    DateStr = dtPretty,
                    StatusText = stText,
                    StatusColor = stCol,
                    DownloadUrl = url
                });
            }

            // Override Chipset entry with the real installed AMD/Intel Chipset Software package from Windows Registry!
            string pkgName; string pkgVer; DateTime pkgDt; bool pkgHasDate;
            if (FindInstalledChipsetPackage(out pkgName, out pkgVer, out pkgDt, out pkgHasDate))
            {
                DriverInfoItem existingChip = res.Drivers.FirstOrDefault(d => d.Category.Contains("Chipsatz"));
                DateTime bestDt = pkgDt;
                bool bestOk = pkgHasDate;
                if (existingChip != null)
                {
                    DateTime pnpDt;
                    if (TryParseFlexibleDate(existingChip.DateStr, out pnpDt) && (!bestOk || pnpDt > bestDt))
                    {
                        bestDt = pnpDt;
                        bestOk = true;
                    }
                }
                Color cCol;
                string cStatus = EvaluateDateStatus(bestOk, bestDt, 12, out cCol);
                string cDatePretty = bestOk ? bestDt.ToString("dd.MM.yyyy") : "-";
                string cUrl = BuildDriverDownloadUrl("Chipsatz", pkgName, hw, res);
                if (existingChip != null)
                {
                    existingChip.DeviceName = pkgName;
                    existingChip.Version = pkgVer;
                    existingChip.DateStr = cDatePretty;
                    existingChip.StatusText = cStatus;
                    existingChip.StatusColor = cCol;
                    existingChip.DownloadUrl = cUrl;
                }
                else
                {
                    res.Drivers.Add(new DriverInfoItem
                    {
                        Category = "Chipsatz",
                        DeviceName = pkgName,
                        Version = pkgVer,
                        DateStr = cDatePretty,
                        StatusText = cStatus,
                        StatusColor = cCol,
                        DownloadUrl = cUrl
                    });
                }
            }

            if (!res.Drivers.Any(d => d.Category.Contains("GPU")))
            {
                res.Drivers.Insert(1, new DriverInfoItem
                {
                    Category = "Grafikkarte (GPU)",
                    DeviceName = hw.GpuName,
                    Version = "Siehe Hersteller-App",
                    DateStr = "-",
                    StatusText = "? Datum unklar",
                    StatusColor = Theme.TextSecondary,
                    DownloadUrl = BuildDriverDownloadUrl("GPU", hw.GpuName, hw, res)
                });
            }

            if (!res.Drivers.Any(d => d.Category.Contains("Chipsatz")))
            {
                bool isAmdCpu = (hw.CpuName ?? "").IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0 || (hw.CpuName ?? "").IndexOf("Ryzen", StringComparison.OrdinalIgnoreCase) >= 0;
                res.Drivers.Add(new DriverInfoItem
                {
                    Category = "Chipsatz",
                    DeviceName = isAmdCpu ? "AMD Ryzen Chipsatz" : "Intel Chipsatz",
                    Version = "System-Treiber",
                    DateStr = "-",
                    StatusText = "? Datum unklar",
                    StatusColor = Theme.TextSecondary,
                    DownloadUrl = isAmdCpu ? "https://www.amd.com/de/support/download/drivers.html" : "https://www.intel.de/content/www/de/de/download-center/home.html"
                });
            }

            List<string> healthNotes = new List<string>();
            if (res.MaxMonitorHz > res.CurrentMonitorHz)
                healthNotes.Add(string.Format("⚠ Monitor läuft auf {0} Hz, unterstützt aber {1} Hz!", res.CurrentMonitorHz, res.MaxMonitorHz));
            else
                healthNotes.Add(string.Format("✓ Monitor optimal ({0} Hz)", res.CurrentMonitorHz));
            healthNotes.Add(res.GameModeEnabled ? "✓ Spielemodus AN" : "⚠ Spielemodus AUS");
            healthNotes.Add(res.HagsEnabled ? "✓ HAGS AN" : "ℹ HAGS AUS");
            healthNotes.Add(res.VbsActive ? "⚠ Kernisolierung (VBS) AN (kostet ~5–10% CPU-FPS)" : "✓ Kernisolierung (VBS) AUS");
            res.HealthSummary = string.Join("   •   ", healthNotes.ToArray());

            res.PendingWinDriverUpdates = wuDriverUpdates.Count;
            if (wuDriverUpdates.Count > 0)
            {
                res.PendingWinUpdatesSummary = string.Format("↓ Online-Check: {0} Treiber-Update(s) verfügbar ({1})", wuDriverUpdates.Count, wuDriverUpdates[0]);
                foreach (DriverInfoItem d in res.Drivers)
                {
                    foreach (string wuTitle in wuDriverUpdates)
                    {
                        string wl = wuTitle.ToLowerInvariant();
                        bool match = false;
                        if (d.Category.Contains("GPU") && (wl.Contains("display") || wl.Contains("radeon") || wl.Contains("nvidia") || wl.Contains("geforce") || wl.Contains("graphics"))) match = true;
                        else if (d.Category.Contains("Audio") && (wl.Contains("audio") || wl.Contains("realtek") || wl.Contains("sound"))) match = true;
                        else if (d.Category.Contains("Netzwerk") && (wl.Contains("ethernet") || wl.Contains("lan") || wl.Contains("network") || wl.Contains("gbe") || wl.Contains("wifi") || wl.Contains("wireless"))) match = true;
                        else if (d.Category.Contains("Chipsatz") && (wl.Contains("chipset") || wl.Contains("smbus") || wl.Contains("gpio") || wl.Contains("pci") || wl.Contains("amd") || wl.Contains("intel"))) match = true;
                        if (match)
                        {
                            d.StatusText = "↓ Update verfügbar!";
                            d.StatusColor = Theme.AccentAmber;
                            break;
                        }
                    }
                }
            }
            else
            {
                res.PendingWinUpdatesSummary = "✓ Online-Check (Windows Update): Keine ausstehenden Treiber-Updates";
            }

            foreach (DriverInfoItem d in res.Drivers)
            {
                d.OriginalStatusText = d.StatusText;
                d.OriginalStatusColor = d.StatusColor;
            }
            return res;
        }

        private static bool FindInstalledChipsetPackage(out string pkgName, out string pkgVer, out DateTime pkgDate, out bool hasDate)
        {
            pkgName = ""; pkgVer = ""; pkgDate = DateTime.MinValue; hasDate = false;
            string[] uninstallPaths = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };

            string bestName = null;
            string bestVer = null;
            DateTime bestDt = DateTime.MinValue;
            bool bestHasDate = false;

            foreach (string rootPath in uninstallPaths)
            {
                try
                {
                    using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(rootPath, false))
                    {
                        if (rk == null) continue;
                        foreach (string sub in rk.GetSubKeyNames())
                        {
                            try
                            {
                                using (RegistryKey sk = rk.OpenSubKey(sub, false))
                                {
                                    if (sk == null) continue;
                                    string dn = Convert.ToString(sk.GetValue("DisplayName")) ?? "";
                                    if (dn.Length == 0) continue;
                                    string low = dn.ToLowerInvariant();

                                    bool isChipsetPkg =
                                        (low.Contains("amd") && low.Contains("chipset")) ||
                                        (low.Contains("intel") && low.Contains("chipset"));
                                    if (!isChipsetPkg) continue;

                                    string dv = (Convert.ToString(sk.GetValue("DisplayVersion")) ?? "").Trim();
                                    if (dv.Length == 0) continue;

                                    string idRaw = (Convert.ToString(sk.GetValue("InstallDate")) ?? "").Trim();
                                    DateTime dt;
                                    bool dtOk = TryParseFlexibleDate(idRaw, out dt);

                                    if (bestName == null || (dtOk && (!bestHasDate || dt > bestDt)))
                                    {
                                        bestName = dn.Trim();
                                        bestVer = dv;
                                        bestDt = dt;
                                        bestHasDate = dtOk;
                                    }
                                }
                            }
                            catch { }
                        }
                    }
                }
                catch { }
            }

            if (bestName != null)
            {
                pkgName = bestName;
                pkgVer = bestVer;
                pkgDate = bestDt;
                hasDate = bestHasDate;
                return true;
            }
            return false;
        }

        private static bool TryParseFlexibleDate(string raw, out DateTime dt)
        {
            dt = DateTime.MinValue;
            if (string.IsNullOrEmpty(raw)) return false;
            string s = raw.Trim();
            string[] formats = new string[]
            {
                "yyyy-MM-dd", "MM/dd/yyyy", "M/d/yyyy", "dd.MM.yyyy", "d.M.yyyy",
                "yyyyMMdd", "yyyy/MM/dd", "MM/dd/yyyy HH:mm:ss", "dd.MM.yyyy HH:mm:ss"
            };
            if (DateTime.TryParseExact(s, formats, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt))
                return (dt.Year >= 2005 && dt.Year <= 2040);
            if (DateTime.TryParse(s, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out dt))
                return (dt.Year >= 2005 && dt.Year <= 2040);
            if (DateTime.TryParse(s, out dt))
                return (dt.Year >= 2005 && dt.Year <= 2040);
            return false;
        }

        private static string EvaluateDateStatus(bool validDate, DateTime dt, int warnMonths, out Color col)
        {
            if (!validDate)
            {
                col = Theme.TextSecondary;
                return "? Nicht prüfbar";
            }
            double months = (DateTime.Now - dt).TotalDays / 30.4375;
            if (months < 1.0)
            {
                col = Theme.AccentGreen;
                return "✓ Aktuell (Neu)";
            }
            if (months <= warnMonths)
            {
                col = Theme.AccentGreen;
                return string.Format("✓ Aktuell ({0:F0} Mon.)", months);
            }
            if (months <= warnMonths * 2.0)
            {
                col = Theme.AccentAmber;
                return string.Format("⚠ Älter ({0:F0} Mon.)", months);
            }
            col = Theme.AccentRed;
            return string.Format("⚠ Veraltet ({0:F1} J.)", months / 12.0);
        }

        private static void EvaluateXmpStatus(SystemAuditResult res, List<string> ramLines, HardwareInfo hw)
        {
            if (ramLines.Count == 0)
            {
                res.XmpStatusLabel = "ℹ RAM-Takt nicht auslesbar";
                res.XmpStatusColor = Theme.AccentCyan;
                res.XmpSummary = hw.RamGB + " GB RAM erkannt (SMBIOS-Takt konnte nicht gelesen werden)";
                res.XmpDetail = "Öffne Task-Manager → Leistung → Arbeitsspeicher, um den aktuellen Takt (MT/s) zu prüfen.";
                return;
            }

            int sticks = ramLines.Count;
            int minConfigured = int.MaxValue;
            int maxRated = 0;
            int memType = 0;
            long totalBytes = 0;
            List<string> stickDescs = new List<string>();

            foreach (string rl in ramLines)
            {
                string[] p = rl.Split('|');
                if (p.Length < 7) continue;
                long cap = 0; long.TryParse(p[1], out cap); totalBytes += cap;
                int spd = 0; int.TryParse(p[2], out spd);
                int cfg = 0; int.TryParse(p[3], out cfg);
                int mt = 0; int.TryParse(p[4], out mt);
                if (cfg <= 0) cfg = spd;
                if (cfg > 0 && cfg < minConfigured) minConfigured = cfg;
                if (spd > maxRated) maxRated = spd;
                if (mt > 0) memType = mt;
                int gb = (int)Math.Round(cap / (1024.0 * 1024.0 * 1024.0));
                stickDescs.Add(string.Format("{0} GB ({1} MT/s, {2})", gb, cfg, (p[5] + " " + p[6]).Trim()));
            }

            if (minConfigured == int.MaxValue) minConfigured = maxRated;
            string gen = (memType == 34) ? "DDR5" : ((memType == 26) ? "DDR4" : ((minConfigured >= 4400) ? "DDR5" : "DDR4"));
            int totalGB = (int)Math.Round(totalBytes / (1024.0 * 1024.0 * 1024.0));
            bool dualChannel = (sticks >= 2);

            bool xmpActive = (gen == "DDR4" && minConfigured >= 2933) || (gen == "DDR5" && minConfigured >= 5200);
            bool xmpLikelyOff = (gen == "DDR4" && minConfigured <= 2400) || (gen == "DDR5" && minConfigured <= 4800);

            if (xmpActive)
            {
                res.XmpStatusLabel = "✓ XMP / EXPO AKTIV";
                res.XmpStatusColor = Theme.AccentGreen;
                res.XmpSummary = string.Format("{0}× Riegel = {1} GB {2} @ {3} MT/s  ({4})", sticks, totalGB, gen, minConfigured, dualChannel ? "Dual-Channel ✓" : "Single-Channel ⚠");
                res.XmpDetail = "Dein RAM läuft mit aktivem XMP/DOCP/EXPO-Profil über dem Standard-JEDEC-Takt — optimal für Gaming! Module: " + string.Join("  |  ", stickDescs.ToArray());
            }
            else if (xmpLikelyOff)
            {
                res.XmpStatusLabel = "⚠ XMP / EXPO WAHRSCHEINLICH AUS";
                res.XmpStatusColor = Theme.AccentRed;
                res.XmpSummary = string.Format("{0}× Riegel = {1} GB {2} läuft nur auf {3} MT/s (Standard-Takt!)", sticks, totalGB, gen, minConfigured);
                res.XmpDetail = "Tipp: PC neu starten → Entf/F2 ins BIOS → „XMP Profile 1“ / „DOCP“ / „EXPO“ aktivieren & speichern! Module: " + string.Join("  |  ", stickDescs.ToArray());
            }
            else
            {
                res.XmpStatusLabel = "ℹ Standard / Prüfen (" + minConfigured + " MT/s)";
                res.XmpStatusColor = Theme.AccentAmber;
                res.XmpSummary = string.Format("{0}× Riegel = {1} GB {2} @ {3} MT/s ({4})", sticks, totalGB, gen, minConfigured, dualChannel ? "Dual-Channel" : "Single-Channel");
                res.XmpDetail = "Prüfe im BIOS, ob dein RAM ein schnelleres XMP-Profil unterstützt. Module: " + string.Join("  |  ", stickDescs.ToArray());
            }
        }

        private static string MakeSlug(string product)
        {
            string s = (product ?? "").Trim();
            s = Regex.Replace(s, @"[^A-Za-z0-9]+", "-").Trim('-');
            return s;
        }

        private static bool ProbeUrlLive(string url)
        {
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "GET";
                req.Timeout = 2200;
                req.ReadWriteTimeout = 2200;
                req.UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36";
                req.Accept = "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8";
                req.AllowAutoRedirect = true;
                using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                {
                    if ((int)resp.StatusCode != 200) return false;
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        char[] buf = new char[4096];
                        int n = sr.Read(buf, 0, buf.Length);
                        string head = new string(buf, 0, n);
                        if (head.IndexOf("under maintenance", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                        if (head.IndexOf("Sorry for the inconvenience", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                        if (head.IndexOf("Page Not Found", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                        return true;
                    }
                }
            }
            catch { return false; }
        }

        private static bool CheckRegistryRebarHint()
        {
            try
            {
                using (RegistryKey dispKey = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}", false))
                {
                    if (dispKey == null) return false;
                    foreach (string sub in dispKey.GetSubKeyNames())
                    {
                        if (sub.Length != 4) continue;
                        try
                        {
                            using (RegistryKey sk = dispKey.OpenSubKey(sub, false))
                            {
                                if (sk == null) continue;
                                foreach (string k in new string[] { "KMD_RebarControlSupport", "EnableLargeBar", "DalAllowRebar", "RmEnableRebar" })
                                {
                                    object v = sk.GetValue(k);
                                    if (v != null && Convert.ToInt32(v) >= 1) return true;
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return false;
        }

        private static string CleanBrandName(string rawMfr)
        {
            string u = (rawMfr ?? "").ToUpperInvariant();
            if (u.Contains("GIGABYTE") || u.Contains("AORUS")) return "Gigabyte";
            if (u.Contains("MSI") || u.Contains("MICRO-STAR")) return "MSI";
            if (u.Contains("ASUS")) return "ASUS";
            if (u.Contains("ASROCK")) return "ASRock";
            if (u.Contains("BIOSTAR")) return "BIOSTAR";
            if (u.Contains("LENOVO")) return "Lenovo";
            if (u.Contains("DELL")) return "Dell";
            if (u.Contains("HP") || u.Contains("HEWLETT")) return "HP";
            if (u.Contains("ACER")) return "Acer";
            return Regex.Replace(rawMfr ?? "", @"(?i)\b(Technology|Co\.?,?|Ltd\.?|Inc\.?|Corporation|Corp\.?|International|Computer)\b", "").Trim();
        }

        private static string ExtractChipsetToken(string boardProduct)
        {
            Match m = Regex.Match(boardProduct ?? "", @"\b([ABXZH]\d{3}E?|TRX\d0|WRX\d0)\b", RegexOptions.IgnoreCase);
            return m.Success ? m.Groups[1].Value.ToUpperInvariant() : "";
        }

        // Button 2 ("🔍 Suche"): Precision official site: search so the #1 result is ALWAYS the exact official download page!
        public static string BuildDriverSearchUrl(DriverInfoItem item, SystemAuditResult audit)
        {
            if (item == null) return "https://www.google.com";
            string mfr = (audit != null ? audit.BoardManufacturer : "") ?? "";
            string prod = ((audit != null ? audit.BoardProduct : "") ?? "").Trim();
            string m = mfr.ToUpperInvariant();
            string cleanMfr = CleanBrandName(mfr);
            string dev = (item.DeviceName ?? "").Trim();
            string devUp = dev.ToUpperInvariant();

            string query;
            if (item.Category.Contains("GPU"))
            {
                if (devUp.Contains("AMD") || devUp.Contains("RADEON"))
                    query = "site:amd.com \"" + dev + "\" drivers";
                else if (devUp.Contains("NVIDIA") || devUp.Contains("GEFORCE"))
                    query = "site:nvidia.com \"" + dev + "\" treiber";
                else if (devUp.Contains("INTEL") || devUp.Contains("ARC"))
                    query = "site:intel.de \"" + dev + "\" treiber";
                else
                    query = "\"" + dev + "\" treiber download";
            }
            else if (item.Category.Contains("Chipsatz"))
            {
                string chipset = ExtractChipsetToken(prod);
                bool isAmd = devUp.Contains("AMD") || chipset.StartsWith("B3") || chipset.StartsWith("B4") || chipset.StartsWith("B5") || chipset.StartsWith("B6") || chipset.StartsWith("B8") || chipset.StartsWith("X3") || chipset.StartsWith("X4") || chipset.StartsWith("X5") || chipset.StartsWith("X6") || chipset.StartsWith("X8") || chipset.StartsWith("A3") || chipset.StartsWith("A5") || chipset.StartsWith("A6");
                if (isAmd)
                    query = chipset.Length > 0 ? ("site:amd.com \"" + chipset + "\" chipset drivers") : "site:amd.com chipset drivers";
                else
                    query = chipset.Length > 0 ? ("site:intel.de \"" + chipset + "\" chipsatz treiber") : "site:intel.de chipsatz treiber";
            }
            else
            {
                // Mainboard BIOS, Audio & LAN -> official motherboard support page!
                string extra = item.Category.Contains("BIOS") ? "support bios" : "support";
                if (m.Contains("GIGABYTE") || m.Contains("AORUS"))
                    query = "site:gigabyte.com/de/Motherboard \"" + prod + "\" " + extra;
                else if (m.Contains("MSI") || m.Contains("MICRO-STAR"))
                    query = "site:de.msi.com/Motherboard \"" + prod + "\" " + extra;
                else if (m.Contains("ASUS"))
                    query = "site:asus.com/de/motherboards-components \"" + prod + "\" " + extra;
                else if (m.Contains("ASROCK"))
                    query = "site:asrock.com \"" + prod + "\" support download";
                else
                    query = "\"" + (cleanMfr + " " + prod).Trim() + "\" " + extra + " download";
            }

            return "https://www.google.com/search?q=" + Uri.EscapeDataString(query);
        }

        // Button 1 ("↓ Direkt"): Opens the exact official product support page directly (even if Cloudflare/Akamai blocks background probes)!
        public static string ResolveVerifiedDownloadUrl(DriverInfoItem item, SystemAuditResult audit)
        {
            if (item == null) return "";
            string url = item.DownloadUrl ?? "";
            if (!url.StartsWith("BOARD_RESOLVE:")) return url;

            bool wantBios = url.EndsWith(":BIOS");
            string mfr = (audit != null ? audit.BoardManufacturer : "") ?? "";
            string prod = (audit != null ? audit.BoardProduct : "") ?? "";
            string revRaw = (audit != null ? (audit.BoardRevision ?? "") : "").Trim();
            string biosVer = (audit != null ? (audit.BiosVersion ?? "") : "").Trim().ToUpperInvariant();
            string m = mfr.ToUpperInvariant();
            string slug = MakeSlug(prod);

            // 1. GIGABYTE / AORUS (universal — probes live AND falls back to the exact direct Gigabyte support URL, never random search!)
            if ((m.Contains("GIGABYTE") || m.Contains("AORUS")) && slug.Length >= 3)
            {
                string anchor = wantBios ? "#support-bios" : "#support-dl-driver";
                bool letterBios = (biosVer.Length >= 2 && biosVer[0] == 'F' && char.IsLetter(biosVer[1]));
                List<string> variants = new List<string>();
                Match rm = Regex.Match(revRaw, @"(\d+)\.(\d+)");
                string exactRevUrl = null;
                if (rm.Success)
                {
                    exactRevUrl = "https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-" + rm.Groups[1].Value + rm.Groups[2].Value + "/support";
                    variants.Add(exactRevUrl);
                }

                if (letterBios)
                {
                    // Letter BIOS on Gigabyte (e.g. FA/FB/FC/FHd) belongs to newer board revisions (Rev 1.4 / 1.3 / 1.x)
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-14/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-13/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-1x/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "/support");
                }
                else
                {
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-10/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-1x/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-10-11-12/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-14/support");
                    variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-13/support");
                }
                variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-12/support");
                variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-11/support");
                variants.Add("https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-10/support");

                foreach (string v in variants.Distinct())
                {
                    if (ProbeUrlLive(v)) return v + anchor;
                }

                // If Cloudflare/Akamai blocked .NET HttpWebRequest, open the best direct Gigabyte support URL in the real browser!
                if (!string.IsNullOrEmpty(exactRevUrl)) return exactRevUrl + anchor;
                if (letterBios) return "https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-14/support" + anchor;
                return "https://www.gigabyte.com/de/Motherboard/" + slug + "-rev-10/support" + anchor;
            }

            // 2. MSI (direct product support URL works directly in browser!)
            if ((m.Contains("MSI") || m.Contains("MICRO-STAR")) && slug.Length >= 3)
            {
                string direct = "https://de.msi.com/Motherboard/" + slug + "/support" + (wantBios ? "#bios" : "#driver");
                return direct;
            }

            // 3. ASUS
            if (m.Contains("ASUS") && slug.Length >= 3)
            {
                string lowSlug = slug.ToLowerInvariant();
                string[] asusPaths = new string[]
                {
                    "https://www.asus.com/de/motherboards-components/motherboards/tuf-gaming/" + lowSlug + "/helpdesk_bios/",
                    "https://www.asus.com/de/motherboards-components/motherboards/rog-strix/" + lowSlug + "/helpdesk_bios/",
                    "https://www.asus.com/de/motherboards-components/motherboards/prime/" + lowSlug + "/helpdesk_bios/"
                };
                foreach (string ap in asusPaths) if (ProbeUrlLive(ap)) return ap;
                if (lowSlug.Contains("tuf")) return asusPaths[0];
                if (lowSlug.Contains("rog") || lowSlug.Contains("strix")) return asusPaths[1];
                if (lowSlug.Contains("prime")) return asusPaths[2];
                return "https://www.asus.com/de/support/download-center/";
            }

            // 4. ASRock
            if (m.Contains("ASROCK") && prod.Trim().Length >= 3)
            {
                return "https://www.asrock.com/support/index.de.asp?Model=" + Uri.EscapeDataString(prod.Trim());
            }

            // 5. OEM PCs / Laptops
            if (m.Contains("LENOVO")) return "https://pcsupport.lenovo.com/de/de/";
            if (m.Contains("DELL")) return "https://www.dell.com/support/home/de-de/drivers";
            if (m.Contains("HP") || m.Contains("HEWLETT")) return "https://support.hp.com/de-de/drivers";
            if (m.Contains("ACER")) return "https://www.acer.com/de-de/support/drivers-and-manuals";

            return BuildDriverSearchUrl(item, audit);
        }

        private static string BuildBoardSupportUrl(string mfr, string prod, bool wantBios)
        {
            return wantBios ? "BOARD_RESOLVE:BIOS" : "BOARD_RESOLVE:DRIVER";
        }

        private static string BuildDriverDownloadUrl(string category, string deviceName, HardwareInfo hw, SystemAuditResult res)
        {
            string u = (deviceName ?? "").ToUpperInvariant();
            if (category.Contains("GPU"))
            {
                if (u.Contains("AMD") || u.Contains("RADEON")) return "https://www.amd.com/de/support/download/drivers.html";
                if (u.Contains("NVIDIA") || u.Contains("GEFORCE")) return "https://www.nvidia.com/de-de/drivers/";
                if (u.Contains("INTEL") || u.Contains("ARC")) return "https://www.intel.de/content/www/de/de/download-center/home.html";
            }
            if (category.Contains("Chipsatz"))
            {
                bool amd = u.Contains("AMD") || (hw.CpuName ?? "").IndexOf("AMD", StringComparison.OrdinalIgnoreCase) >= 0;
                return amd ? "https://www.amd.com/de/support/download/drivers.html" : "https://www.intel.de/content/www/de/de/download-center/home.html";
            }
            return BuildBoardSupportUrl(res.BoardManufacturer, res.BoardProduct, false);
        }
    }

    static class HardwareSensorProbe
    {
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr AdlMainMallocCallback(int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLTemperature
        {
            public int iSize;
            public int iTemperature;
        }

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Main_Control_Create(AdlMainMallocCallback callback, int enumConnectedAdapters, out IntPtr context);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Main_Control_Destroy(IntPtr context);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_OverdriveN_Temperature_Get(IntPtr context, int adapterIndex, int tempType, out int temp);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL_Main_Control_Create(AdlMainMallocCallback callback, int enumConnectedAdapters);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL_Main_Control_Destroy();

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL_Overdrive5_Temperature_Get(int adapterIndex, int thermalControllerIndex, ref ADLTemperature temp);

        private static readonly AdlMainMallocCallback _adlMalloc = delegate(int size) { return Marshal.AllocHGlobal(size); };

        public static double ReadAmdGpuTempC()
        {
            // Method 1: ADL2 OverdriveN (safe simple int out parameter)
            IntPtr ctx = IntPtr.Zero;
            try
            {
                if (ADL2_Main_Control_Create(_adlMalloc, 1, out ctx) == 0 && ctx != IntPtr.Zero)
                {
                    for (int idx = 0; idx < 4; idx++)
                    {
                        int rawT = 0;
                        // 1 = Edge temp in millidegrees C
                        if (ADL2_OverdriveN_Temperature_Get(ctx, idx, 1, out rawT) == 0 && rawT > 10000 && rawT < 130000)
                        {
                            return Math.Round(rawT / 1000.0, 1);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (ctx != IntPtr.Zero) { try { ADL2_Main_Control_Destroy(ctx); } catch { } }
            }

            // Method 2: Classic ADL Overdrive5 fallback
            bool created = false;
            try
            {
                if (ADL_Main_Control_Create(_adlMalloc, 1) == 0)
                {
                    created = true;
                    for (int idx = 0; idx < 4; idx++)
                    {
                        ADLTemperature t = new ADLTemperature { iSize = Marshal.SizeOf(typeof(ADLTemperature)) };
                        if (ADL_Overdrive5_Temperature_Get(idx, 0, ref t) == 0 && t.iTemperature > 10000 && t.iTemperature < 130000)
                        {
                            return Math.Round(t.iTemperature / 1000.0, 1);
                        }
                    }
                }
            }
            catch { }
            finally
            {
                if (created) { try { ADL_Main_Control_Destroy(); } catch { } }
            }
            return -1;
        }

        public static double ReadNvidiaGpuTempC()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("nvidia-smi.exe", "--query-gpu=temperature.gpu --format=csv,noheader,nounits");
                psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
                using (Process pr = Process.Start(psi))
                {
                    string outStr = (pr.StandardOutput.ReadToEnd() ?? "").Trim();
                    pr.WaitForExit(1500);
                    string firstLine = outStr.Split(new char[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
                    double v;
                    if (!string.IsNullOrEmpty(firstLine) && double.TryParse(firstLine.Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 10 && v < 130)
                        return v;
                }
            }
            catch { }
            return -1;
        }

        public static double ReadGpuTempFast(string gpuName)
        {
            string u = (gpuName ?? "").ToUpperInvariant();
            double t = -1;
            if (u.Contains("NVIDIA") || u.Contains("GEFORCE")) t = ReadNvidiaGpuTempC();
            if (t < 0 && (u.Contains("AMD") || u.Contains("RADEON"))) t = ReadAmdGpuTempC();
            if (t < 0) t = ReadTempFromExternalMonitorWmi("GPU");
            return t;
        }

        public static double ReadTempFromExternalMonitorWmi(string targetKind)
        {
            try
            {
                string ps =
                    "$ErrorActionPreference='SilentlyContinue';" +
                    "foreach($ns in @('root/LibreHardwareMonitor','root/OpenHardwareMonitor')){" +
                    "  $s = Get-CimInstance -Namespace $ns -ClassName Sensor | Where-Object { $_.SensorType -eq 'Temperature' -and $_.Value -gt 15 -and $_.Value -lt 125 };" +
                    "  if($s){" +
                    "    if('" + targetKind + "' -eq 'GPU'){ $g = $s | Where-Object { $_.Name -match 'GPU Core|GPU Edge|GPU Hot' } | Select-Object -First 1; if($g){ Write-Output $g.Value; break } }" +
                    "    else { $c = $s | Where-Object { $_.Name -match 'Core \\(Tctl|CPU Package|Tdie|Core Average' } | Select-Object -First 1; if($c){ Write-Output $c.Value; break } }" +
                    "  }" +
                    "}";
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"");
                psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
                using (Process pr = Process.Start(psi))
                {
                    string txt = (pr.StandardOutput.ReadToEnd() ?? "").Trim();
                    pr.WaitForExit(1800);
                    double v;
                    if (double.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 15 && v < 125)
                        return Math.Round(v, 1);
                }
            }
            catch { }
            return -1;
        }

        public static double ReadCpuTempFast()
        {
            // 1. Check LibreHardwareMonitor / OpenHardwareMonitor if running (exact CPU Tctl/Package temp!)
            double ext = ReadTempFromExternalMonitorWmi("CPU");
            if (ext > 15 && ext < 125) return ext;

            // 2. Check Windows built-in ThermalZoneInformation (works without admin!) + MSAcpi fallback
            try
            {
                string ps =
                    "$ErrorActionPreference='SilentlyContinue';" +
                    "$tz = Get-CimInstance Win32_PerfFormattedData_Counters_ThermalZoneInformation | Where-Object { $_.HighPrecisionTemperature -gt 2800 -and $_.HighPrecisionTemperature -lt 3950 } | Sort-Object HighPrecisionTemperature -Descending | Select-Object -First 1;" +
                    "if($tz){ Write-Output ([math]::Round(($tz.HighPrecisionTemperature / 10.0) - 273.15, 1)); exit }" +
                    "$a = Get-CimInstance -Namespace root/wmi -ClassName MSAcpi_ThermalZoneTemperature | Where-Object { $_.CurrentTemperature -gt 2800 -and $_.CurrentTemperature -lt 3950 } | Sort-Object CurrentTemperature -Descending | Select-Object -First 1;" +
                    "if($a){ Write-Output ([math]::Round(($a.CurrentTemperature / 10.0) - 273.15, 1)); }";
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"");
                psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
                using (Process pr = Process.Start(psi))
                {
                    string txt = (pr.StandardOutput.ReadToEnd() ?? "").Trim();
                    pr.WaitForExit(1800);
                    double v;
                    if (double.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out v) && v > 15 && v < 125)
                        return Math.Round(v, 1);
                }
            }
            catch { }
            return -1;
        }

        public static void ReadCpuClockAndTemp(out int curMHz, out int maxMHz, out double tempC)
        {
            curMHz = 0; maxMHz = 0; tempC = ReadCpuTempFast();
            try
            {
                string ps = "$ErrorActionPreference='SilentlyContinue'; $p = Get-CimInstance Win32_Processor | Select-Object -First 1; if($p){ Write-Output ($p.CurrentClockSpeed.ToString() + '|' + $p.MaxClockSpeed.ToString()); }";
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + ps + "\"");
                psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
                using (Process pr = Process.Start(psi))
                {
                    string txt = (pr.StandardOutput.ReadToEnd() ?? "").Trim();
                    pr.WaitForExit(2000);
                    string[] pp = txt.Split('|');
                    if (pp.Length >= 2) { int.TryParse(pp[0], out curMHz); int.TryParse(pp[1], out maxMHz); }
                }
            }
            catch { }
        }
    }

    // --- BUILT-IN WINDOWS WASAPI LOOPBACK AUDIO CAPTURE (NO STEREOMIX NEEDED!) ---
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppEndpoint);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioClient
    {
        [PreserveSig] int Initialize(int shareMode, uint streamFlags, long hnsBufferDuration, long hnsPeriodicity, IntPtr pFormat, IntPtr audioSessionGuid);
        [PreserveSig] int GetBufferSize(out uint pNumBufferFrames);
        [PreserveSig] int GetStreamLatency(out long phnsLatency);
        [PreserveSig] int GetCurrentPadding(out uint pNumPaddingFrames);
        [PreserveSig] int IsFormatSupported(int shareMode, IntPtr pFormat, out IntPtr ppClosestMatch);
        [PreserveSig] int GetMixFormat(out IntPtr ppDeviceFormat);
        [PreserveSig] int GetDevicePeriod(out long phnsDefaultDevicePeriod, out long phnsMinimumDevicePeriod);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(IntPtr eventHandle);
        [PreserveSig] int GetService(ref Guid riid, [MarshalAs(UnmanagedType.IUnknown)] out object ppv);
    }

    [Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioCaptureClient
    {
        [PreserveSig] int GetBuffer(out IntPtr ppData, out uint pNumFramesToRead, out uint pdwFlags, out ulong pu64DevicePosition, out ulong pu64QPCPosition);
        [PreserveSig] int ReleaseBuffer(uint numFramesRead);
        [PreserveSig] int GetNextPacketSize(out uint pNumFramesInNextPacket);
    }

    class WasapiLoopbackPipe : IDisposable
    {
        private volatile bool _running;
        private Thread _thread;
        private NamedPipeServerStream _pipe;
        public string PipeName { get; private set; }
        public int SampleRate { get; private set; }
        public int Channels { get; private set; }
        public bool StartedOk { get; private set; }

        public WasapiLoopbackPipe()
        {
            PipeName = "TrueCloseAudio_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            SampleRate = 48000;
            Channels = 2;
        }

        public bool Start()
        {
            ManualResetEvent readyEv = new ManualResetEvent(false);
            _running = true;
            _thread = new Thread(delegate()
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                IAudioClient audioClient = null;
                IAudioCaptureClient captureClient = null;
                IntPtr formatPtr = IntPtr.Zero;

                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                    if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null)
                    {
                        readyEv.Set();
                        return;
                    }

                    Guid iidAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
                    object acObj;
                    if (device.Activate(ref iidAudioClient, 23, IntPtr.Zero, out acObj) != 0 || acObj == null)
                    {
                        readyEv.Set();
                        return;
                    }
                    audioClient = (IAudioClient)acObj;

                    if (audioClient.GetMixFormat(out formatPtr) != 0 || formatPtr == IntPtr.Zero)
                    {
                        readyEv.Set();
                        return;
                    }

                    short formatTag = Marshal.ReadInt16(formatPtr, 0);
                    short srcChannels = Marshal.ReadInt16(formatPtr, 2);
                    int sampleRate = Marshal.ReadInt32(formatPtr, 4);
                    short blockAlign = Marshal.ReadInt16(formatPtr, 12);
                    short bitsPerSample = Marshal.ReadInt16(formatPtr, 14);
                    bool isFloat = (bitsPerSample == 32) && (formatTag == 3 || (formatTag == -2 && Marshal.ReadInt32(formatPtr, 24) == 3));

                    if (sampleRate < 8000 || sampleRate > 192000) sampleRate = 48000;
                    if (srcChannels < 1) srcChannels = 2;
                    // Preserve native 2ch (Stereo / Dolby Atmos for Headphones 3D binaural), 6ch (5.1) or 8ch (7.1)!
                    int outChannels = (srcChannels == 6 || srcChannels == 8) ? srcChannels : 2;
                    SampleRate = sampleRate;
                    Channels = outChannels;

                    int hrInit = audioClient.Initialize(0, 0x00020000u, 10000000L, 0L, formatPtr, IntPtr.Zero);
                    if (hrInit != 0)
                    {
                        readyEv.Set();
                        return;
                    }

                    Guid iidCapture = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
                    object capObj;
                    if (audioClient.GetService(ref iidCapture, out capObj) != 0 || capObj == null)
                    {
                        readyEv.Set();
                        return;
                    }
                    captureClient = (IAudioCaptureClient)capObj;

                    int bytesPerFrameOut = outChannels * 4; // float32 per channel
                    _pipe = new NamedPipeServerStream(PipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 524288);
                    StartedOk = true;
                    readyEv.Set();

                    IAsyncResult ar = _pipe.BeginWaitForConnection(null, null);
                    DateTime waitStart = DateTime.UtcNow;
                    while (_running && !ar.IsCompleted && (DateTime.UtcNow - waitStart).TotalSeconds < 6.0)
                    {
                        Thread.Sleep(25);
                    }
                    if (!_running || !ar.IsCompleted) return;
                    _pipe.EndWaitForConnection(ar);

                    if (audioClient.Start() != 0) return;

                    int silenceFrames10ms = Math.Max(160, sampleRate / 100);
                    byte[] silenceBuf = new byte[silenceFrames10ms * bytesPerFrameOut];
                    byte[] rawBuf = new byte[65536];
                    byte[] outBuf = new byte[65536];
                    Stopwatch silenceClock = Stopwatch.StartNew();

                    while (_running && _pipe.IsConnected)
                    {
                        uint packetLen = 0;
                        if (captureClient.GetNextPacketSize(out packetLen) != 0) break;

                        if (packetLen == 0)
                        {
                            Thread.Sleep(10);
                            if (silenceClock.ElapsedMilliseconds >= 10)
                            {
                                int chunks = (int)Math.Min(5, silenceClock.ElapsedMilliseconds / 10);
                                silenceClock.Restart();
                                for (int c = 0; c < chunks && _running && _pipe.IsConnected; c++)
                                    _pipe.Write(silenceBuf, 0, silenceBuf.Length);
                            }
                            continue;
                        }

                        silenceClock.Restart();
                        while (packetLen > 0 && _running && _pipe.IsConnected)
                        {
                            IntPtr dataPtr; uint framesRead; uint flags; ulong devPos; ulong qpcPos;
                            if (captureClient.GetBuffer(out dataPtr, out framesRead, out flags, out devPos, out qpcPos) != 0) break;
                            try
                            {
                                if (framesRead > 0)
                                {
                                    int outBytes = (int)framesRead * bytesPerFrameOut;
                                    if (outBuf.Length < outBytes) outBuf = new byte[outBytes];

                                    bool silentFlag = (flags & 0x2u) != 0;
                                    if (silentFlag || dataPtr == IntPtr.Zero)
                                    {
                                        Array.Clear(outBuf, 0, outBytes);
                                    }
                                    else if (isFloat && srcChannels == outChannels)
                                    {
                                        // Zero-conversion native float32 copy (2ch Atmos binaural, 5.1, or 7.1 — ultra-low CPU!)
                                        Marshal.Copy(dataPtr, outBuf, 0, outBytes);
                                    }
                                    else
                                    {
                                        int inBytes = (int)framesRead * blockAlign;
                                        if (rawBuf.Length < inBytes) rawBuf = new byte[inBytes];
                                        Marshal.Copy(dataPtr, rawBuf, 0, inBytes);

                                        for (int f = 0; f < framesRead; f++)
                                        {
                                            int baseOff = f * blockAlign;
                                            int dstBase = f * bytesPerFrameOut;
                                            for (int ch = 0; ch < outChannels; ch++)
                                            {
                                                int srcCh = (ch < srcChannels) ? ch : 0;
                                                float sample = 0f;
                                                if (isFloat) sample = BitConverter.ToSingle(rawBuf, baseOff + srcCh * 4);
                                                else if (bitsPerSample == 16) sample = BitConverter.ToInt16(rawBuf, baseOff + srcCh * 2) / 32768f;
                                                byte[] sb = BitConverter.GetBytes(sample);
                                                int d = dstBase + ch * 4;
                                                outBuf[d] = sb[0]; outBuf[d + 1] = sb[1]; outBuf[d + 2] = sb[2]; outBuf[d + 3] = sb[3];
                                            }
                                        }
                                    }
                                    _pipe.Write(outBuf, 0, outBytes);
                                }
                            }
                            finally
                            {
                                captureClient.ReleaseBuffer(framesRead);
                            }
                            if (captureClient.GetNextPacketSize(out packetLen) != 0) break;
                        }
                    }
                }
                catch { }
                finally
                {
                    readyEv.Set();
                    try { if (audioClient != null) audioClient.Stop(); } catch { }
                    if (formatPtr != IntPtr.Zero) { try { Marshal.FreeCoTaskMem(formatPtr); } catch { } }
                    try { if (_pipe != null) _pipe.Dispose(); } catch { }
                    try { if (captureClient != null) Marshal.ReleaseComObject(captureClient); } catch { }
                    try { if (audioClient != null) Marshal.ReleaseComObject(audioClient); } catch { }
                    try { if (device != null) Marshal.ReleaseComObject(device); } catch { }
                    try { if (enumerator != null) Marshal.ReleaseComObject(enumerator); } catch { }
                }
            });
            _thread.SetApartmentState(ApartmentState.MTA);
            _thread.IsBackground = true;
            _thread.Priority = ThreadPriority.AboveNormal;
            _thread.Start();

            readyEv.WaitOne(2500);
            readyEv.Dispose();
            return StartedOk;
        }

        public void Dispose()
        {
            _running = false;
            try { if (_pipe != null) _pipe.Dispose(); } catch { }
        }
    }

    // --- ULTRA-LIGHT WEB-APP LAUNCHER (SPOTIFY, DISCORD & CO. EXTREM RESSOURCENSPAREND) ---
    class LiteAppPreset
    {
        public string Id;
        public string Name;
        public string Url;
        public string DesktopProcName;
        public string Description;
        public string SavingsNote;
    }

    static class LiteAppLauncher
    {
        public static readonly LiteAppPreset[] Presets = new LiteAppPreset[]
        {
            new LiteAppPreset { Id = "Spotify", Name = "Spotify Lite", Url = "https://open.spotify.com/", DesktopProcName = "Spotify", Description = "Voller Spotify-Player im eigenen App-Fenster ohne SpotifyLauncher & Electron-Ballast", SavingsNote = "Spart ~250–400 MB RAM & 0 % GPU-Last" },
            new LiteAppPreset { Id = "Discord", Name = "Discord Lite", Url = "https://discord.com/app", DesktopProcName = "Discord", Description = "Discord Chat & Voice im schlanken Fenster ohne Overlay-Bloat & 6 Hintergrundprozesse", SavingsNote = "Spart ~350–600 MB RAM & weniger Mikroruckler" },
            new LiteAppPreset { Id = "YouTubeMusic", Name = "YouTube Music Lite", Url = "https://music.youtube.com/", DesktopProcName = "", Description = "Musik-Player im eigenen kompakten Fenster (bleibt eingeloggt)", SavingsNote = "Minimale CPU-Last beim Zocken" },
            new LiteAppPreset { Id = "Twitch", Name = "Twitch Lite", Url = "https://www.twitch.tv/", DesktopProcName = "", Description = "Streams nebenbei schauen ohne vollen Browser mit 20 Tabs", SavingsNote = "Isoliertes Spar-Profil" },
            new LiteAppPreset { Id = "WhatsApp", Name = "WhatsApp Lite", Url = "https://web.whatsapp.com/", DesktopProcName = "WhatsApp", Description = "WhatsApp ohne UWP-Hintergrunddienst", SavingsNote = "0 Hintergrundprozesse nach Schließen" },
            new LiteAppPreset { Id = "ChatGPT", Name = "ChatGPT Lite", Url = "https://chatgpt.com/", DesktopProcName = "ChatGPT", Description = "ChatGPT ohne dauerhaften Hintergrund-Autostart", SavingsNote = "Sofort komplett weg beim [X]" }
        };

        public static string FindChromiumBrowserPath(out string browserName)
        {
            browserName = "";
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            string[,] candidates = new string[,]
            {
                { "Brave", Path.Combine(progFiles, @"BraveSoftware\Brave-Browser\Application\brave.exe") },
                { "Brave", Path.Combine(localApp, @"BraveSoftware\Brave-Browser\Application\brave.exe") },
                { "Edge", Path.Combine(progFiles86, @"Microsoft\Edge\Application\msedge.exe") },
                { "Edge", Path.Combine(progFiles, @"Microsoft\Edge\Application\msedge.exe") },
                { "Chrome", Path.Combine(progFiles, @"Google\Chrome\Application\chrome.exe") },
                { "Chrome", Path.Combine(progFiles86, @"Google\Chrome\Application\chrome.exe") },
                { "Chrome", Path.Combine(localApp, @"Google\Chrome\Application\chrome.exe") }
            };

            for (int i = 0; i < candidates.GetLength(0); i++)
            {
                if (File.Exists(candidates[i, 1]))
                {
                    browserName = candidates[i, 0];
                    return candidates[i, 1];
                }
            }
            return null;
        }

        public static string LaunchLiteApp(string appId, string url, bool disableGpuForGaming, out string usedBrowser)
        {
            string exe = FindChromiumBrowserPath(out usedBrowser);
            if (string.IsNullOrEmpty(exe))
                return "Kein Chromium-Browser (Brave, Edge oder Chrome) gefunden.";

            string cleanId = Regex.Replace(appId ?? "WebApp", "[^a-zA-Z0-9_-]", "");
            if (cleanId.Length == 0) cleanId = "WebApp";
            string profileDir = Path.Combine(AutoUpdater.InstallDir, @"LiteApps\" + cleanId);
            if (!Directory.Exists(profileDir)) Directory.CreateDirectory(profileDir);

            // Ultra-light standalone app window flags (persistent login, 0 background mode, single site renderer, optional 0% GPU!)
            string gpuFlag = disableGpuForGaming ? "--disable-gpu --disable-gpu-compositing " : "";
            string args = string.Format(
                "--app=\"{0}\" --user-data-dir=\"{1}\" {2}--no-first-run --no-default-browser-check --disable-background-mode --disable-extensions --disable-sync --disable-component-update --disable-background-networking --process-per-site --window-size=1160,760",
                url, profileDir, gpuFlag
            );

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(exe, args);
                psi.UseShellExecute = false;
                Process pr = Process.Start(psi);
                try { pr.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
                return null;
            }
            catch (Exception ex) { return "Start fehlgeschlagen: " + ex.Message; }
        }
    }

    // --- MEDAL-STYLE CLIP RECORDER & REPLAY BUFFER ENGINE (WASAPI AUDIO + HARDWARE GPU) ---
    class ClipRecorderEngine
    {
        private Process _replayProc;
        private Process _directProc;
        private WasapiLoopbackPipe _replayAudioPipe;
        private WasapiLoopbackPipe _directAudioPipe;
        private readonly object _lock = new object();
        private string _bufferDir;
        private int _bufferSeconds = 120;
        private bool _replayActive;
        private bool _directActive;
        private string _directOutPath;
        private string _activeEncoder = "-";
        private bool _hasActiveAudio;

        public const string WasapiSystemAudioLabel = "Windows System-Audio (Spiel & Desktop)";

        public bool IsReplayActive { get { return _replayActive; } }
        public bool IsDirectRecording { get { return _directActive; } }
        public string ActiveEncoder { get { return _activeEncoder; } }
        public bool HasActiveAudio { get { return _hasActiveAudio; } }

        public static string ClipsOutputDir
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "TrueClose Clips");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string FindFfmpegPath()
        {
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string[] directCandidates = new string[]
            {
                Path.Combine(AutoUpdater.InstallDir, @"ffmpeg\ffmpeg.exe"),
                Path.Combine(AutoUpdater.InstallDir, @"ffmpeg\bin\ffmpeg.exe"),
                Path.Combine(localApp, @"Microsoft\WinGet\Links\ffmpeg.exe"),
                @"C:\ffmpeg\bin\ffmpeg.exe",
                @"C:\Program Files\ffmpeg\bin\ffmpeg.exe"
            };
            foreach (string c in directCandidates) if (File.Exists(c)) return c;

            string hitTc = SearchFfmpegInDir(Path.Combine(AutoUpdater.InstallDir, "ffmpeg"), 3);
            if (!string.IsNullOrEmpty(hitTc)) return hitTc;

            string wgPkgs = Path.Combine(localApp, @"Microsoft\WinGet\Packages");
            if (Directory.Exists(wgPkgs))
            {
                try
                {
                    foreach (string pkgDir in Directory.GetDirectories(wgPkgs, "*FFmpeg*"))
                    {
                        string hit = SearchFfmpegInDir(pkgDir, 4);
                        if (!string.IsNullOrEmpty(hit)) return hit;
                    }
                }
                catch { }
            }

            List<string> pathEntries = new List<string>();
            try
            {
                pathEntries.AddRange((Environment.GetEnvironmentVariable("PATH") ?? "").Split(';'));
                using (RegistryKey uk = Registry.CurrentUser.OpenSubKey("Environment", false))
                    if (uk != null) pathEntries.AddRange((Convert.ToString(uk.GetValue("Path")) ?? "").Split(';'));
                using (RegistryKey mk = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", false))
                    if (mk != null) pathEntries.AddRange((Convert.ToString(mk.GetValue("Path")) ?? "").Split(';'));
            }
            catch { }

            foreach (string dir in pathEntries)
            {
                if (string.IsNullOrEmpty(dir)) continue;
                try
                {
                    string cand = Path.Combine(Environment.ExpandEnvironmentVariables(dir.Trim()), "ffmpeg.exe");
                    if (File.Exists(cand)) return cand;
                }
                catch { }
            }
            return null;
        }

        private static string SearchFfmpegInDir(string dir, int depth)
        {
            if (depth < 0 || string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
            try
            {
                string f = Path.Combine(dir, "ffmpeg.exe");
                if (File.Exists(f)) return f;
                if (depth == 0) return null;
                foreach (string sub in Directory.GetDirectories(dir))
                {
                    string hit = SearchFfmpegInDir(sub, depth - 1);
                    if (!string.IsNullOrEmpty(hit)) return hit;
                }
            }
            catch { }
            return null;
        }

        public static string DownloadAndInstallFfmpegDirect(Action<string> progressCallback)
        {
            string existing = FindFfmpegPath();
            if (!string.IsNullOrEmpty(existing)) return null;

            string ffDir = Path.Combine(AutoUpdater.InstallDir, "ffmpeg");
            string zipPath = Path.Combine(ffDir, "ffmpeg_download.zip");
            string extractDir = Path.Combine(ffDir, "extract_tmp");
            string targetExe = Path.Combine(ffDir, "ffmpeg.exe");

            try
            {
                if (!Directory.Exists(ffDir)) Directory.CreateDirectory(ffDir);
                if (File.Exists(zipPath)) File.Delete(zipPath);
                if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true);

                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;

                string[] mirrorUrls = new string[]
                {
                    "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip",
                    "https://github.com/GyanD/codexffmpeg/releases/latest/download/ffmpeg-release-essentials.zip"
                };

                bool downloaded = false; string lastErr = "";
                foreach (string url in mirrorUrls)
                {
                    try
                    {
                        if (progressCallback != null) progressCallback("Verbinde mit offiziellem FFmpeg-Server...");
                        HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                        req.UserAgent = "TrueClose/" + AppInfo.CurrentVersion;
                        req.Timeout = 20000; req.ReadWriteTimeout = 30000; req.AllowAutoRedirect = true;

                        using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                        using (Stream netStream = resp.GetResponseStream())
                        using (FileStream fs = new FileStream(zipPath, FileMode.Create, FileAccess.Write, FileShare.None))
                        {
                            long totalBytes = resp.ContentLength;
                            byte[] buf = new byte[65536];
                            long done = 0; DateTime lastReport = DateTime.MinValue;
                            int read;
                            while ((read = netStream.Read(buf, 0, buf.Length)) > 0)
                            {
                                fs.Write(buf, 0, read);
                                done += read;
                                if (progressCallback != null && (DateTime.UtcNow - lastReport).TotalMilliseconds >= 350)
                                {
                                    lastReport = DateTime.UtcNow;
                                    if (totalBytes > 0)
                                        progressCallback(string.Format("Lade Aufnahme-Engine: {0:F1} / {1:F1} MB ({2} %)...", done / 1048576.0, totalBytes / 1048576.0, (int)(done * 100 / totalBytes)));
                                    else
                                        progressCallback(string.Format("Lade Aufnahme-Engine: {0:F1} MB...", done / 1048576.0));
                                }
                            }
                        }
                        if (File.Exists(zipPath) && new FileInfo(zipPath).Length > 10 * 1024 * 1024) { downloaded = true; break; }
                    }
                    catch (Exception ex) { lastErr = ex.Message; }
                }

                if (!downloaded) return "Download fehlgeschlagen (" + lastErr + ").";

                if (progressCallback != null) progressCallback("Entpacke ffmpeg.exe (ca. 5 Sekunden)...");
                string psExtract = string.Format("Expand-Archive -LiteralPath '{0}' -DestinationPath '{1}' -Force", zipPath.Replace("'", "''"), extractDir.Replace("'", "''"));
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -ExecutionPolicy Bypass -Command \"" + psExtract + "\"");
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                using (Process pr = Process.Start(psi)) { pr.WaitForExit(90000); }

                string foundExe = SearchFfmpegInDir(extractDir, 4);
                if (string.IsNullOrEmpty(foundExe) || !File.Exists(foundExe)) return "Entpacken fehlgeschlagen — ffmpeg.exe nicht gefunden.";

                File.Copy(foundExe, targetExe, true);
                try { File.Delete(zipPath); } catch { }
                try { Directory.Delete(extractDir, true); } catch { }
                return File.Exists(targetExe) ? null : "ffmpeg.exe konnte nicht gespeichert werden.";
            }
            catch (Exception ex)
            {
                try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
                try { if (Directory.Exists(extractDir)) Directory.Delete(extractDir, true); } catch { }
                return "Installationsfehler: " + ex.Message;
            }
        }

        public static List<string> DetectAvailableEncoders(string ffmpegPath, string gpuName, string forcedEncoderChoice)
        {
            List<string> ordered = new List<string>();
            string availText = "";
            if (!string.IsNullOrEmpty(ffmpegPath))
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo(ffmpegPath, "-hide_banner -encoders");
                    psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                    using (Process pr = Process.Start(psi))
                    {
                        availText = pr.StandardOutput.ReadToEnd();
                        pr.WaitForExit(3000);
                    }
                }
                catch { }
            }

            string u = (gpuName ?? "").ToUpperInvariant();
            bool isNvidia = u.Contains("NVIDIA") || u.Contains("GEFORCE") || u.Contains("RTX") || u.Contains("GTX");
            bool isAmd = u.Contains("AMD") || u.Contains("RADEON");
            bool isIntel = u.Contains("INTEL") || u.Contains("ARC");

            Action<string> addIfAvail = delegate(string enc)
            {
                if (!string.IsNullOrEmpty(availText) && availText.Contains(enc) && !ordered.Contains(enc))
                    ordered.Add(enc);
            };

            string choice = (forcedEncoderChoice ?? "").ToUpperInvariant();
            if (choice.Contains("LIBX264"))
            {
                ordered.Add("libx264");
                return ordered;
            }

            // Build vendor-ordered preference lists: AV1 -> HEVC -> H.264
            List<string> av1s = new List<string>();
            List<string> hevcs = new List<string>();
            List<string> h264s = new List<string>();
            if (isNvidia) { av1s.Add("av1_nvenc"); hevcs.Add("hevc_nvenc"); h264s.Add("h264_nvenc"); }
            if (isAmd) { av1s.Add("av1_amf"); hevcs.Add("hevc_amf"); h264s.Add("h264_amf"); }
            if (isIntel) { av1s.Add("av1_qsv"); hevcs.Add("hevc_qsv"); h264s.Add("h264_qsv"); }
            // Secondary cross-vendor check in case dual GPU (e.g. iGPU + dGPU)
            av1s.AddRange(new string[] { "av1_nvenc", "av1_amf", "av1_qsv" });
            hevcs.AddRange(new string[] { "hevc_nvenc", "hevc_amf", "hevc_qsv" });
            h264s.AddRange(new string[] { "h264_nvenc", "h264_amf", "h264_qsv" });

            if (choice.Contains("H.264") || choice.Contains("H264"))
            {
                foreach (string e in h264s) addIfAvail(e);
            }
            else if (choice.Contains("HEVC") || choice.Contains("H.265"))
            {
                foreach (string e in hevcs) addIfAvail(e);
                foreach (string e in h264s) addIfAvail(e);
            }
            else
            {
                // Auto OR explicit AV1: newest AV1 hardware first -> HEVC -> H.264 -> CPU!
                foreach (string e in av1s) addIfAvail(e);
                foreach (string e in hevcs) addIfAvail(e);
                foreach (string e in h264s) addIfAvail(e);
            }

            if (!ordered.Contains("libx264")) ordered.Add("libx264");
            return ordered;
        }

        public static List<string> ListAudioDevices(string ffmpegPath)
        {
            List<string> devices = new List<string>();
            if (string.IsNullOrEmpty(ffmpegPath)) return devices;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(ffmpegPath, "-hide_banner -list_devices true -f dshow -i dummy");
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                psi.RedirectStandardError = true; psi.StandardErrorEncoding = Encoding.UTF8;
                using (Process pr = Process.Start(psi))
                {
                    string err = pr.StandardError.ReadToEnd();
                    pr.WaitForExit(3500);
                    bool inAudio = false;
                    foreach (string raw in err.Replace("\r\n", "\n").Split('\n'))
                    {
                        if (raw.IndexOf("(audio)", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Match m = Regex.Match(raw, "\"([^\"]+)\"");
                            if (m.Success && !devices.Contains(m.Groups[1].Value)) devices.Add(m.Groups[1].Value);
                            continue;
                        }
                        if (raw.IndexOf("DirectShow audio devices", StringComparison.OrdinalIgnoreCase) >= 0) { inAudio = true; continue; }
                        if (raw.IndexOf("DirectShow video devices", StringComparison.OrdinalIgnoreCase) >= 0) { inAudio = false; continue; }
                        if (inAudio && raw.IndexOf("Alternative name", StringComparison.OrdinalIgnoreCase) < 0)
                        {
                            Match m = Regex.Match(raw, "\"([^\"]+)\"");
                            if (m.Success && !devices.Contains(m.Groups[1].Value)) devices.Add(m.Groups[1].Value);
                        }
                    }
                }
            }
            catch { }
            return devices;
        }

        private string BuildVideoCodecArgs(string encoder, string qualityMode, string scaleFilter, bool highQualityMode)
        {
            string vf = "-vf \"" + scaleFilter + "\" ";
            bool isLow = (qualityMode == "Sparsam");
            bool isUltra = (qualityMode == "Ultra");

            // AV1 Hardware (AMD RDNA3/4 AMF, NVIDIA RTX 40/50 NVENC, Intel Arc QSV) —最高 quality per bit!
            if (encoder == "av1_amf")
            {
                string br = isLow ? "10M" : (isUltra ? "36M" : "20M");
                string mx = isLow ? "14M" : (isUltra ? "50M" : "28M");
                if (highQualityMode)
                    return vf + "-c:v av1_amf -quality " + (isLow ? "balanced" : "quality") + " -rc vbr_peak -b:v " + br + " -maxrate " + mx + " -pix_fmt yuv420p";
                return vf + "-c:v av1_amf -b:v " + br + " -pix_fmt yuv420p";
            }
            if (encoder == "av1_nvenc")
            {
                string br = isLow ? "10M" : (isUltra ? "36M" : "20M");
                string mx = isLow ? "14M" : (isUltra ? "50M" : "28M");
                string cq = isLow ? "25" : (isUltra ? "15" : "19");
                if (highQualityMode)
                    return vf + "-c:v av1_nvenc -preset p5 -rc vbr -cq " + cq + " -b:v " + br + " -maxrate " + mx + " -pix_fmt yuv420p";
                return vf + "-c:v av1_nvenc -preset p4 -b:v " + br + " -pix_fmt yuv420p";
            }
            if (encoder == "av1_qsv")
            {
                string br = isLow ? "10M" : (isUltra ? "36M" : "20M");
                return vf + "-c:v av1_qsv -preset medium -b:v " + br + " -pix_fmt nv12";
            }

            // HEVC / H.265 Hardware (AMD AMF, NVIDIA NVENC, Intel QSV)
            if (encoder == "hevc_amf")
            {
                string br = isLow ? "12M" : (isUltra ? "42M" : "24M");
                string mx = isLow ? "16M" : (isUltra ? "56M" : "34M");
                if (highQualityMode)
                    return vf + "-c:v hevc_amf -quality " + (isLow ? "balanced" : "quality") + " -rc vbr_peak -b:v " + br + " -maxrate " + mx + " -pix_fmt yuv420p";
                return vf + "-c:v hevc_amf -b:v " + br + " -pix_fmt yuv420p";
            }
            if (encoder == "hevc_nvenc")
            {
                string br = isLow ? "12M" : (isUltra ? "42M" : "24M");
                string mx = isLow ? "16M" : (isUltra ? "56M" : "34M");
                string cq = isLow ? "24" : (isUltra ? "15" : "19");
                if (highQualityMode)
                    return vf + "-c:v hevc_nvenc -preset p5 -rc vbr -cq " + cq + " -b:v " + br + " -maxrate " + mx + " -pix_fmt yuv420p";
                return vf + "-c:v hevc_nvenc -preset p4 -b:v " + br + " -pix_fmt yuv420p";
            }
            if (encoder == "hevc_qsv")
            {
                string br = isLow ? "12M" : (isUltra ? "42M" : "24M");
                return vf + "-c:v hevc_qsv -preset medium -b:v " + br + " -pix_fmt nv12";
            }

            // H.264 Hardware (Universal Compatibility)
            string hBr = isLow ? "14M" : (isUltra ? "48M" : "28M");
            string hMx = isLow ? "18M" : (isUltra ? "64M" : "38M");
            string hBuf = isLow ? "24M" : (isUltra ? "80M" : "48M");
            if (encoder == "h264_amf")
            {
                if (highQualityMode)
                    return vf + "-c:v h264_amf -profile:v high -quality " + (isLow ? "balanced" : "quality") + " -rc vbr_peak -b:v " + hBr + " -maxrate " + hMx + " -bufsize " + hBuf + " -pix_fmt yuv420p";
                return vf + "-c:v h264_amf -quality balanced -b:v " + hBr + " -pix_fmt yuv420p";
            }
            if (encoder == "h264_nvenc")
            {
                string cq = isLow ? "24" : (isUltra ? "16" : "19");
                if (highQualityMode)
                    return vf + "-c:v h264_nvenc -profile:v high -preset p5 -rc vbr -cq " + cq + " -b:v " + hBr + " -maxrate " + hMx + " -bufsize " + hBuf + " -pix_fmt yuv420p";
                return vf + "-c:v h264_nvenc -preset fast -b:v " + hBr + " -pix_fmt yuv420p";
            }
            if (encoder == "h264_qsv")
            {
                if (highQualityMode) return vf + "-c:v h264_qsv -profile:v high -preset medium -b:v " + hBr + " -maxrate " + hMx + " -pix_fmt nv12";
                return vf + "-c:v h264_qsv -preset veryfast -b:v " + hBr + " -pix_fmt nv12";
            }

            string crf = isLow ? "25" : (isUltra ? "16" : "20");
            return vf + "-c:v libx264 -preset veryfast -tune zerolatency -crf " + crf + " -pix_fmt yuv420p";
        }

        private string BuildAudioArgs(string sysAudioDev, string micDev, string audioQualityMode, WasapiLoopbackPipe wasapiPipe, out string mapArgs, out bool hasAudio, out string audioSummary)
        {
            bool useWasapi = (wasapiPipe != null && wasapiPipe.StartedOk);
            bool hasDshowSys = !useWasapi && !string.IsNullOrEmpty(sysAudioDev) && !sysAudioDev.StartsWith("Kein Audio") && sysAudioDev != WasapiSystemAudioLabel;
            bool hasMic = !string.IsNullOrEmpty(micDev) && !micDev.StartsWith("Kein Audio") && !string.Equals(sysAudioDev, micDev, StringComparison.OrdinalIgnoreCase);

            bool isFlac = (audioQualityMode ?? "").IndexOf("FLAC", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isStandard = (audioQualityMode ?? "").IndexOf("192", StringComparison.OrdinalIgnoreCase) >= 0;

            int wasapiCh = useWasapi ? wasapiPipe.Channels : 2;
            int wasapiSr = useWasapi ? wasapiPipe.SampleRate : 48000;
            int outSr = (wasapiSr >= 48000 && wasapiSr <= 96000) ? wasapiSr : 48000;

            List<string> inputs = new List<string>();
            if (useWasapi)
                inputs.Add(string.Format("-thread_queue_size 1024 -f f32le -ar {0} -ac {1} -i \"\\\\.\\pipe\\{2}\"", wasapiSr, wasapiCh, wasapiPipe.PipeName));
            else if (hasDshowSys)
                inputs.Add(string.Format("-thread_queue_size 512 -f dshow -i audio=\"{0}\"", sysAudioDev));

            if (hasMic)
                inputs.Add(string.Format("-thread_queue_size 512 -f dshow -i audio=\"{0}\"", micDev));

            hasAudio = (inputs.Count > 0);
            audioSummary = "AUS";
            if (!hasAudio) { mapArgs = "-an"; return ""; }

            // Single-input system audio preserves full native 2ch (Dolby Atmos Binaural) OR 6ch/8ch (5.1/7.1 Surround)!
            if (inputs.Count == 1)
            {
                if (isFlac)
                {
                    mapArgs = string.Format("-map 0:v -map 1:a -c:a flac -compression_level 3 -ar {0}", outSr);
                    audioSummary = string.Format("FLAC Verlustfrei ({0}ch / {1} kHz)", wasapiCh, outSr / 1000);
                }
                else
                {
                    string aBitrate = (wasapiCh >= 6) ? (isStandard ? "384k" : "512k") : (isStandard ? "192k" : "320k");
                    mapArgs = string.Format("-map 0:v -map 1:a -c:a aac -b:a {0} -ar {1}", aBitrate, outSr);
                    audioSummary = string.Format("AAC {0} ({1} / {2} kHz)", aBitrate, wasapiCh >= 6 ? (wasapiCh + "ch Surround") : "Spatial/Stereo", outSr / 1000);
                }
                return inputs[0] + " ";
            }

            // Dual input (System Audio + Mic): cleanly mix to high-bitrate stereo so amix works reliably even on 5.1/7.1 endpoints!
            if (isFlac)
            {
                mapArgs = string.Format("-filter_complex \"[1:a]aformat=channel_layouts=stereo[s1];[2:a]aformat=channel_layouts=stereo[s2];[s1][s2]amix=inputs=2:duration=longest:dropout_transition=0[aout]\" -map 0:v -map \"[aout]\" -c:a flac -compression_level 3 -ar {0}", outSr);
                audioSummary = "FLAC Verlustfrei + Mic";
            }
            else
            {
                string aBitrate = isStandard ? "192k" : "320k";
                mapArgs = string.Format("-filter_complex \"[1:a]aformat=channel_layouts=stereo[s1];[2:a]aformat=channel_layouts=stereo[s2];[s1][s2]amix=inputs=2:duration=longest:dropout_transition=0[aout]\" -map 0:v -map \"[aout]\" -c:a aac -b:a {0} -ar {1}", aBitrate, outSr);
                audioSummary = "AAC " + aBitrate + " Spatial + Mic";
            }
            return string.Join(" ", inputs.ToArray()) + " ";
        }

        private string _activeAudioSummary = "-";
        private bool _replayUsesFlac;
        public string ActiveAudioSummary { get { return _activeAudioSummary; } }

        private Process TrySpawnFfmpegVerified(string ffmpegPath, string args, out string stderrOut)
        {
            stderrOut = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(ffmpegPath, args);
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                psi.RedirectStandardInput = true; psi.RedirectStandardError = true;
                Process pr = Process.Start(psi);
                try { pr.PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }

                StringBuilder errBuf = new StringBuilder();
                pr.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data) && errBuf.Length < 1200) errBuf.AppendLine(e.Data);
                };
                pr.BeginErrorReadLine();

                if (pr.WaitForExit(950))
                {
                    stderrOut = errBuf.ToString().Trim();
                    try { pr.Dispose(); } catch { }
                    return null;
                }
                return pr;
            }
            catch (Exception ex) { stderrOut = ex.Message; return null; }
        }

        public string StartReplayBuffer(string ffmpegPath, string gpuName, string forcedEncoder, int bufferSec, int fps, string resLabel, string qualityMode, string sysAudioDev, string micDev, string audioQualityMode)
        {
            StopReplayBuffer();
            if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
                return "Aufnahme-Engine noch nicht installiert. Klicke oben auf „↓ Engine jetzt laden“.";

            _bufferSeconds = Math.Max(30, Math.Min(3600, bufferSec));
            _bufferDir = Path.Combine(Path.GetTempPath(), "TrueClose_ReplayBuffer");
            try
            {
                if (Directory.Exists(_bufferDir)) Directory.Delete(_bufferDir, true);
                Directory.CreateDirectory(_bufferDir);
            }
            catch { }

            int segLen = 5;
            int wrapCount = Math.Max(8, (_bufferSeconds / segLen) + 3);
            string scale = GetScaleFilter(resLabel);
            // Matroska (.mkv) segments support AV1, HEVC, H.264, 5.1/7.1 AAC & FLAC cleanly with zero muxer errors!
            string outPattern = Path.Combine(_bufferDir, "seg_%04d.mkv");
            bool wantWasapi = (sysAudioDev == WasapiSystemAudioLabel);
            bool usesFlac = (audioQualityMode ?? "").IndexOf("FLAC", StringComparison.OrdinalIgnoreCase) >= 0;

            List<string> encoders = DetectAvailableEncoders(ffmpegPath, gpuName, forcedEncoder);
            string lastErr = "";

            foreach (string enc in encoders)
            {
                bool[] hqTries = (enc == "libx264") ? new bool[] { true } : new bool[] { true, false };
                foreach (bool hqMode in hqTries)
                {
                    WasapiLoopbackPipe pipe = null;
                    if (wantWasapi)
                    {
                        pipe = new WasapiLoopbackPipe();
                        if (!pipe.Start()) { pipe.Dispose(); pipe = null; }
                    }

                    string mapArgs; bool hasAud; string audSum;
                    string audioIn = BuildAudioArgs(sysAudioDev, micDev, audioQualityMode, pipe, out mapArgs, out hasAud, out audSum);
                    string vCodec = BuildVideoCodecArgs(enc, qualityMode, scale, hqMode);

                    string args = string.Format(
                        "-hide_banner -loglevel error -thread_queue_size 512 -f gdigrab -framerate {0} -draw_mouse 1 -i desktop {1}{2} {3} -g {4} -f segment -segment_format matroska -segment_time {5} -segment_wrap {6} -reset_timestamps 1 \"{7}\"",
                        fps, audioIn, vCodec, mapArgs, fps * 2, segLen, wrapCount, outPattern
                    );
                    string err;
                    Process pr = TrySpawnFfmpegVerified(ffmpegPath, args, out err);
                    if (pr != null)
                    {
                        lock (_lock)
                        {
                            _replayProc = pr; _replayAudioPipe = pipe; _replayActive = true;
                            _activeEncoder = enc; _hasActiveAudio = hasAud; _activeAudioSummary = audSum; _replayUsesFlac = usesFlac;
                        }
                        DiagnosticsManager.Record("ClipRecorder", "Replay-Puffer aktiv (" + enc + ", " + audSum + ", " + _bufferSeconds + "s)");
                        return null;
                    }
                    if (pipe != null) pipe.Dispose();
                    lastErr = enc + ": " + err;
                }
            }

            return "Replay-Puffer konnte nicht gestartet werden (" + (lastErr.Length > 180 ? lastErr.Substring(0, 180) : lastErr) + ").";
        }

        public void StopReplayBuffer()
        {
            Process p = null; WasapiLoopbackPipe pipe = null;
            lock (_lock) { _replayActive = false; p = _replayProc; _replayProc = null; pipe = _replayAudioPipe; _replayAudioPipe = null; }
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        try { p.StandardInput.WriteLine("q"); p.StandardInput.Flush(); } catch { }
                        if (!p.WaitForExit(1500)) p.Kill();
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            if (pipe != null) pipe.Dispose();
            if (!string.IsNullOrEmpty(_bufferDir) && Directory.Exists(_bufferDir))
                try { Directory.Delete(_bufferDir, true); } catch { }
        }

        public string SaveReplayClipNow(string ffmpegPath, out string savedPath)
        {
            savedPath = null;
            if (!_replayActive || string.IsNullOrEmpty(_bufferDir) || !Directory.Exists(_bufferDir))
                return "Replay-Puffer ist nicht aktiv.";

            try
            {
                FileInfo[] allSegs = new DirectoryInfo(_bufferDir).GetFiles("seg_*.mkv")
                    .Where(f => f.Length > 4096)
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToArray();

                if (allSegs.Length == 0) return "Puffer sammelt noch die ersten Sekunden — warte 5 Sekunden und drücke erneut.";

                int usableCount = allSegs.Length > 1 ? allSegs.Length - 1 : 1;
                int maxNeeded = Math.Max(1, _bufferSeconds / 5);
                int skip = Math.Max(0, usableCount - maxNeeded);
                List<FileInfo> chosen = allSegs.Skip(skip).Take(usableCount - skip).ToList();

                string listFile = Path.Combine(_bufferDir, "concat_" + DateTime.UtcNow.Ticks + ".txt");
                StringBuilder sb = new StringBuilder();
                foreach (FileInfo fi in chosen) sb.AppendLine("file '" + fi.FullName.Replace("'", "'\\''") + "'");
                File.WriteAllText(listFile, sb.ToString(), new UTF8Encoding(false));

                string baseName = "Clip_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                string targetFile = Path.Combine(ClipsOutputDir, baseName + (_replayUsesFlac ? ".mkv" : ".mp4"));
                string remuxFlags = _replayUsesFlac ? "" : "-movflags +faststart ";
                string args = string.Format("-hide_banner -loglevel error -f concat -safe 0 -i \"{0}\" -c copy {1}\"{2}\"", listFile, remuxFlags, targetFile);

                ProcessStartInfo psi = new ProcessStartInfo(ffmpegPath, args);
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                using (Process pr = Process.Start(psi)) { pr.WaitForExit(35000); }

                // Automatic MKV fallback if MP4 muxer rejects any stream combination
                if ((!File.Exists(targetFile) || new FileInfo(targetFile).Length <= 10000) && !_replayUsesFlac)
                {
                    try { if (File.Exists(targetFile)) File.Delete(targetFile); } catch { }
                    targetFile = Path.Combine(ClipsOutputDir, baseName + ".mkv");
                    string mkvArgs = string.Format("-hide_banner -loglevel error -f concat -safe 0 -i \"{0}\" -c copy \"{1}\"", listFile, targetFile);
                    using (Process pr2 = Process.Start(new ProcessStartInfo(ffmpegPath, mkvArgs) { CreateNoWindow = true, UseShellExecute = false }))
                        pr2.WaitForExit(35000);
                }

                try { File.Delete(listFile); } catch { }
                if (File.Exists(targetFile) && new FileInfo(targetFile).Length > 10000) { savedPath = targetFile; return null; }
                return "Clip konnte nicht zusammengefügt werden.";
            }
            catch (Exception ex) { return "Clip-Fehler: " + ex.Message; }
        }

        public string StartDirectRecording(string ffmpegPath, string gpuName, string forcedEncoder, int fps, string resLabel, string qualityMode, string sysAudioDev, string micDev, string audioQualityMode)
        {
            StopDirectRecording(out _directOutPath);
            if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
                return "Aufnahme-Engine noch nicht installiert.";

            string scale = GetScaleFilter(resLabel);
            bool usesFlac = (audioQualityMode ?? "").IndexOf("FLAC", StringComparison.OrdinalIgnoreCase) >= 0;
            string ext = usesFlac ? ".mkv" : ".mp4";
            string outPath = Path.Combine(ClipsOutputDir, "Aufnahme_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss") + ext);
            bool wantWasapi = (sysAudioDev == WasapiSystemAudioLabel);

            List<string> encoders = DetectAvailableEncoders(ffmpegPath, gpuName, forcedEncoder);
            string lastErr = "";

            foreach (string enc in encoders)
            {
                bool[] hqTries = (enc == "libx264") ? new bool[] { true } : new bool[] { true, false };
                foreach (bool hqMode in hqTries)
                {
                    WasapiLoopbackPipe pipe = null;
                    if (wantWasapi)
                    {
                        pipe = new WasapiLoopbackPipe();
                        if (!pipe.Start()) { pipe.Dispose(); pipe = null; }
                    }

                    string mapArgs; bool hasAud; string audSum;
                    string audioIn = BuildAudioArgs(sysAudioDev, micDev, audioQualityMode, pipe, out mapArgs, out hasAud, out audSum);
                    string vCodec = BuildVideoCodecArgs(enc, qualityMode, scale, hqMode);
                    string muxFlag = usesFlac ? "" : "-movflags +faststart ";

                    string args = string.Format(
                        "-hide_banner -loglevel error -thread_queue_size 512 -f gdigrab -framerate {0} -draw_mouse 1 -i desktop {1}{2} {3} {4}\"{5}\"",
                        fps, audioIn, vCodec, mapArgs, muxFlag, outPath
                    );
                    string err;
                    Process pr = TrySpawnFfmpegVerified(ffmpegPath, args, out err);
                    if (pr != null)
                    {
                        lock (_lock)
                        {
                            _directProc = pr; _directAudioPipe = pipe; _directActive = true;
                            _directOutPath = outPath; _activeEncoder = enc; _hasActiveAudio = hasAud; _activeAudioSummary = audSum;
                        }
                        return null;
                    }
                    if (pipe != null) pipe.Dispose();
                    lastErr = enc + ": " + err;
                }
            }
            return "Aufnahme konnte nicht gestartet werden (" + (lastErr.Length > 180 ? lastErr.Substring(0, 180) : lastErr) + ").";
        }

        public void StopDirectRecording(out string savedPath)
        {
            savedPath = _directOutPath;
            Process p = null; WasapiLoopbackPipe pipe = null;
            lock (_lock) { _directActive = false; p = _directProc; _directProc = null; pipe = _directAudioPipe; _directAudioPipe = null; }
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        try { p.StandardInput.WriteLine("q"); p.StandardInput.Flush(); } catch { }
                        if (!p.WaitForExit(3000)) p.Kill();
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            if (pipe != null) pipe.Dispose();
        }

        private static string GetScaleFilter(string resLabel)
        {
            if (string.IsNullOrEmpty(resLabel) || resLabel.StartsWith("Original")) return "scale=trunc(iw/2)*2:trunc(ih/2)*2";
            if (resLabel.Contains("1920")) return "scale=1920:1080:flags=lanczos";
            if (resLabel.Contains("1280")) return "scale=1280:720:flags=lanczos";
            if (resLabel.Contains("2560")) return "scale=2560:1440:flags=lanczos";
            return "scale=trunc(iw/2)*2:trunc(ih/2)*2";
        }
    }

    class GpuUsageSampler : IDisposable
    {
        private readonly List<PerformanceCounter> _counters = new List<PerformanceCounter>();
        private bool _available;

        public GpuUsageSampler()
        {
            try
            {
                if (!PerformanceCounterCategory.Exists("GPU Engine")) return;
                PerformanceCounterCategory cat = new PerformanceCounterCategory("GPU Engine");
                string[] instances = cat.GetInstanceNames();
                foreach (string inst in instances)
                {
                    if (inst.IndexOf("engtype_3D", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        try
                        {
                            PerformanceCounter pc = new PerformanceCounter("GPU Engine", "Utilization Percentage", inst, true);
                            pc.NextValue(); // prime counter
                            _counters.Add(pc);
                        }
                        catch { }
                    }
                }
                _available = (_counters.Count > 0);
            }
            catch { _available = false; }
        }

        public bool IsAvailable { get { return _available; } }

        public int SamplePercent()
        {
            if (!_available) return -1;
            float sum = 0f;
            for (int i = _counters.Count - 1; i >= 0; i--)
            {
                try { sum += _counters[i].NextValue(); }
                catch { try { _counters[i].Dispose(); } catch { } _counters.RemoveAt(i); }
            }
            return (int)Math.Round(Math.Max(0f, Math.Min(100f, sum)));
        }

        public void Dispose()
        {
            foreach (PerformanceCounter pc in _counters) { try { pc.Dispose(); } catch { } }
            _counters.Clear();
        }
    }

    class StressResultDialog : Form
    {
        public StressResultDialog(string title, string verdictHeadline, Color verdictColor, string summaryText, string detailsBlock)
        {
            Text = "TrueClose — " + title;
            Size = new Size(540, 390);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgCanvas;
            ForeColor = Theme.TextPrimary;
            Icon = Theme.CreateAppIcon(true);

            Panel topStripe = new Panel { Dock = DockStyle.Top, Height = 5, BackColor = verdictColor };
            Controls.Add(topStripe);

            Controls.Add(new Label
            {
                Text = verdictHeadline,
                Font = Theme.FontMetric, ForeColor = verdictColor,
                Location = new Point(22, 18), Size = new Size(484, 32), UseMnemonic = false
            });

            Controls.Add(new Label
            {
                Text = summaryText,
                Font = Theme.FontBold9, ForeColor = Theme.TextPrimary,
                Location = new Point(22, 54), Size = new Size(484, 44), UseMnemonic = false
            });

            TextBox tb = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.InputBg, ForeColor = Theme.TextSecondary,
                BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontMono9,
                Location = new Point(22, 106), Size = new Size(480, 182),
                Text = detailsBlock
            };
            Controls.Add(tb);

            ModernButton btnOk = new ModernButton
            {
                Text = "Verstanden / Schließen",
                Location = new Point(312, 302), Size = new Size(190, 38),
                FillColor = Theme.AccentBlue, HoverColor = Color.FromArgb(84, 149, 255)
            };
            btnOk.Click += delegate(object s, EventArgs e) { Close(); };
            Controls.Add(btnOk);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyDarkTitleBar(Handle);
        }
    }

    static class GpuWebGlStressGenerator
    {
        public static string CreateAndGetHtmlPath(string gpuName, int durationSec)
        {
            string dir = AutoUpdater.InstallDir;
            if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
            string path = Path.Combine(dir, "gpu_stress.html");
            string safeGpu = (gpuName ?? "Unbekannte GPU").Replace("'", "").Replace("\"", "");

            string html = @"<!DOCTYPE html>
<html lang='de'>
<head>
<meta charset='utf-8'>
<title>TrueClose GPU-Stresstest & Leistungs-Auswertung</title>
<style>
  html,body{margin:0;padding:0;width:100%;height:100%;overflow:hidden;background:#090c12;font-family:Segoe UI,sans-serif;color:#f1f5f9;}
  canvas{width:100%;height:100%;display:block;}
  #hud{position:fixed;top:16px;left:16px;background:rgba(15,20,30,0.90);border:1px solid #2b3852;border-radius:12px;padding:14px 18px;backdrop-filter:blur(8px);min-width:320px;}
  h2{margin:0 0 6px 0;font-size:16px;color:#38bdf8;}
  .stat{font-size:13.5px;margin:4px 0;font-family:Consolas,monospace;}
  .fps{font-size:28px;font-weight:700;color:#10b981;}
  .barwrap{width:100%;height:8px;background:#1e293b;border-radius:4px;margin:8px 0;overflow:hidden;}
  .barfill{height:100%;width:0%;background:linear-gradient(90deg,#38bdf8,#8b5cf6);transition:width 0.3s;}
  .btns{margin-top:10px;display:flex;gap:8px;flex-wrap:wrap;}
  button{background:#1e293b;color:#fff;border:1px solid #3b4d6b;border-radius:7px;padding:6px 12px;cursor:pointer;font-weight:600;}
  button.active{background:#ef4444;border-color:#f87171;}
  button:hover{filter:brightness(1.15);}
  #verdict{display:none;position:fixed;top:50%;left:50%;transform:translate(-50%,-50%);background:rgba(13,18,28,0.96);border:2px solid #10b981;border-radius:16px;padding:24px 28px;max-width:480px;width:90%;box-shadow:0 20px 60px rgba(0,0,0,0.75);}
  #verdict h1{margin:0 0 8px 0;font-size:20px;}
  #verdict .vtext{font-size:14px;color:#cbd5e1;line-height:1.5;margin-bottom:14px;}
  #verdict .vbox{background:#0b101b;border:1px solid #25324a;border-radius:8px;padding:12px;font-family:Consolas,monospace;font-size:13px;line-height:1.6;margin-bottom:16px;white-space:pre-line;}
</style>
</head>
<body>
<canvas id='gl'></canvas>
<div id='hud'>
  <h2>TrueClose GPU-Stresstest</h2>
  <div class='fps' id='fps'>-- FPS</div>
  <div class='stat' id='ft'>Frametime: -- ms</div>
  <div class='stat' id='gpu'>GPU: __GPUNAME__</div>
  <div class='stat' id='prog'>Benchmark: 0 / __DUR__ s</div>
  <div class='barwrap'><div class='barfill' id='bf'></div></div>
  <div class='btns'>
    <button onclick='setLoad(1)' id='b1'>Mittel</button>
    <button onclick='setLoad(2)' id='b2'>Hoch</button>
    <button onclick='setLoad(3)' id='b3' class='active'>Extrem (100%)</button>
    <button onclick='restartBench()' id='br'>Neu starten</button>
  </div>
</div>
<div id='verdict'>
  <h1 id='vtitle'>Auswertung...</h1>
  <div class='vtext' id='vsub'></div>
  <div class='vbox' id='vstats'></div>
  <button onclick='document.getElementById(""verdict"").style.display=""none"";restartBench();'>Nochmal testen</button>
  <button onclick='window.close();' style='margin-left:8px;background:#3b82f6;border-color:#60a5fa;'>Fertig</button>
</div>
<script>
const BENCH_SEC = __DUR__;
const canvas = document.getElementById('gl');
const gl = canvas.getContext('webgl2', { antialias: false, powerPreference: 'high-performance' });
if (!gl) { document.getElementById('gpu').textContent = 'WebGL2 nicht verfuegbar!'; }
else {
  const dbg = gl.getExtension('WEBGL_debug_renderer_info');
  if (dbg) document.getElementById('gpu').textContent = 'GPU: ' + gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL);

  const vs = `#version 300 es
  in vec2 p; void main(){ gl_Position = vec4(p, 0.0, 1.0); }`;
  const fs = `#version 300 es
  precision highp float;
  uniform vec2 u_res; uniform float u_time; uniform int u_iters;
  out vec4 o;
  mat2 rot(float a){ float s=sin(a), c=cos(a); return mat2(c,-s,s,c); }
  float map(vec3 p){
    p.xz *= rot(u_time*0.4); p.xy *= rot(u_time*0.25);
    vec3 q = p; float s = 1.0;
    for(int i=0;i<6;i++){
      q = abs(q) - vec3(0.42, 0.36, 0.45);
      q.xz *= rot(0.55); q.yz *= rot(0.35);
      q *= 1.38; s *= 1.38;
    }
    return (length(q)-0.55)/s;
  }
  void main(){
    vec2 uv = (gl_FragCoord.xy - 0.5*u_res)/u_res.y;
    vec3 ro = vec3(0.0, 0.0, -3.2);
    vec3 rd = normalize(vec3(uv, 1.3));
    float t = 0.0; vec3 col = vec3(0.0);
    for(int i=0;i<220;i++){
      if(i >= u_iters) break;
      vec3 p = ro + rd * t;
      float d = map(p);
      float glow = exp(-abs(d)*18.0);
      col += glow * vec3(0.15 + 0.5*sin(t+u_time), 0.45, 0.95 - 0.4*cos(t)) * 0.032;
      t += max(0.012, abs(d)*0.6);
      if(t > 9.0) break;
    }
    o = vec4(col, 1.0);
  }`;

  function sh(type, src){ const s=gl.createShader(type); gl.shaderSource(s,src); gl.compileShader(s); return s; }
  const prog = gl.createProgram();
  gl.attachShader(prog, sh(gl.VERTEX_SHADER, vs));
  gl.attachShader(prog, sh(gl.FRAGMENT_SHADER, fs));
  gl.linkProgram(prog); gl.useProgram(prog);

  const buf = gl.createBuffer(); gl.bindBuffer(gl.ARRAY_BUFFER, buf);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1,-1, 1,-1, -1,1, 1,1]), gl.STATIC_DRAW);
  const loc = gl.getAttribLocation(prog, 'p'); gl.enableVertexAttribArray(loc); gl.vertexAttribPointer(loc, 2, gl.FLOAT, false, 0, 0);

  const uRes = gl.getUniformLocation(prog, 'u_res');
  const uTime = gl.getUniformLocation(prog, 'u_time');
  const uIters = gl.getUniformLocation(prog, 'u_iters');

  let load = 3, running = true, frames = 0, lastT = performance.now(), startT = lastT;
  let fpsSamples = [];

  window.setLoad = function(l){
    load = l;
    ['b1','b2','b3'].forEach((id,idx)=>document.getElementById(id).className=(idx+1===l?'active':''));
    resize();
  };
  window.restartBench = function(){
    fpsSamples = []; frames = 0; startT = performance.now(); lastT = startT; running = true;
    document.getElementById('verdict').style.display = 'none';
  };
  function resize(){
    const scale = load===1 ? 0.85 : (load===2 ? 1.25 : 1.75);
    canvas.width = Math.floor(window.innerWidth * scale);
    canvas.height = Math.floor(window.innerHeight * scale);
    gl.viewport(0, 0, canvas.width, canvas.height);
  }
  window.addEventListener('resize', resize); resize();

  function showVerdict(){
    running = false;
    if (fpsSamples.length < 4) return;
    const avg = fpsSamples.reduce((a,b)=>a+b,0) / fpsSamples.length;
    const early = fpsSamples.slice(0, Math.max(2, Math.floor(fpsSamples.length*0.3)));
    const late = fpsSamples.slice(Math.floor(fpsSamples.length*0.7));
    const earlyAvg = early.reduce((a,b)=>a+b,0) / early.length;
    const lateAvg = late.reduce((a,b)=>a+b,0) / late.length;
    const minFps = Math.min(...fpsSamples);
    const maxFps = Math.max(...fpsSamples);
    const stability = Math.min(100, Math.round((lateAvg / Math.max(1, earlyAvg)) * 100));

    const vBox = document.getElementById('verdict');
    const vTitle = document.getElementById('vtitle');
    const vSub = document.getElementById('vsub');
    if (stability >= 90) {
      vBox.style.borderColor = '#10b981'; vTitle.style.color = '#10b981';
      vTitle.textContent = '✓ Grafikkarte liefert 100 % volle Leistung!';
      vSub.textContent = 'Deine GPU hält den Takt unter 100 % Dauerlast stabil — kein Temperatur- oder Power-Throttling erkannt.';
    } else if (stability >= 78) {
      vBox.style.borderColor = '#f59e0b'; vTitle.style.color = '#f59e0b';
      vTitle.textContent = '⚠ Leichter Leistungsabfall unter Dauerlast';
      vSub.textContent = 'Die FPS sind gegen Ende leicht gesunken. Prüfe Lüfterkurve / GPU-Temperatur im Overlay.';
    } else {
      vBox.style.borderColor = '#ef4444'; vTitle.style.color = '#ef4444';
      vTitle.textContent = '⚠ Starkes Throttling erkannt!';
      vSub.textContent = 'Die GPU hat unter Last deutlich gedrosselt. Prüfe Kühlung, Airflow und Stromkabel.';
    }
    document.getElementById('vstats').textContent =
      'Durchschnitt:   ' + avg.toFixed(1) + ' FPS\n' +
      'Start vs. Ende: ' + earlyAvg.toFixed(1) + ' FPS  →  ' + lateAvg.toFixed(1) + ' FPS\n' +
      'Min / Max:      ' + minFps + ' / ' + maxFps + ' FPS\n' +
      'Stabilität:     ' + stability + ' %\n' +
      'Render-Aufl.:   ' + canvas.width + ' × ' + canvas.height + ' px';
    vBox.style.display = 'block';
  }

  function loop(now){
    if (running){
      const elapsed = (now - startT) * 0.001;
      const iters = load===1 ? 80 : (load===2 ? 145 : 220);
      gl.uniform2f(uRes, canvas.width, canvas.height);
      gl.uniform1f(uTime, elapsed);
      gl.uniform1i(uIters, iters);
      gl.drawArrays(gl.TRIANGLE_STRIP, 0, 4);
      gl.finish();
      frames++;
      if (now - lastT >= 500){
        const fps = Math.round(frames * 1000 / (now - lastT));
        const ms = ((now - lastT) / Math.max(1, frames)).toFixed(1);
        if (elapsed >= 1.5) fpsSamples.push(fps);
        document.getElementById('fps').textContent = fps + ' FPS';
        document.getElementById('ft').textContent = 'Frametime: ' + ms + ' ms  (' + canvas.width + '×' + canvas.height + ')';
        document.getElementById('prog').textContent = 'Benchmark: ' + Math.min(BENCH_SEC, Math.floor(elapsed)) + ' / ' + BENCH_SEC + ' s';
        document.getElementById('bf').style.width = Math.min(100, (elapsed / BENCH_SEC) * 100) + '%';
        frames = 0; lastT = now;
        if (elapsed >= BENCH_SEC) showVerdict();
      }
    }
    requestAnimationFrame(loop);
  }
  requestAnimationFrame(loop);
}
</script>
</body>
</html>";

            html = html.Replace("__GPUNAME__", safeGpu).Replace("__DUR__", durationSec.ToString());
            File.WriteAllText(path, html, new UTF8Encoding(false));
            return path;
        }
    }

    class BellButton : Control
    {
        public bool HasUpdate;
        private bool _hover;

        public BellButton()
        {
            Size = new Size(42, 36);
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush pbg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.BgCanvas))
                g.FillRectangle(pbg, ClientRectangle);

            Color bg = HasUpdate
                ? (_hover ? Color.FromArgb(120, 28, 36) : Color.FromArgb(88, 22, 30))
                : (_hover ? Color.FromArgb(34, 42, 58) : Color.FromArgb(22, 28, 40));
            Color border = HasUpdate ? Theme.AccentRed : Theme.CardBorder;

            using (GraphicsPath path = Theme.CreateRoundedRect(new Rectangle(1, 1, Width - 3, Height - 3), 9))
            using (SolidBrush br = new SolidBrush(bg))
            using (Pen pen = new Pen(border, HasUpdate ? 1.5f : 1f))
            {
                g.FillPath(br, path);
                g.DrawPath(pen, path);
            }

            // Draw crisp vector bell icon
            Color bellColor = HasUpdate ? Color.FromArgb(255, 110, 110) : Theme.TextSecondary;
            using (Pen bp = new Pen(bellColor, 2.0f))
            {
                g.DrawArc(bp, 14, 9, 13, 13, 180, 180);
                g.DrawLine(bp, 14, 15, 12, 23);
                g.DrawLine(bp, 27, 15, 29, 23);
                g.DrawLine(bp, 11, 23, 30, 23);
            }
            using (SolidBrush clapper = new SolidBrush(bellColor))
                g.FillEllipse(clapper, 18, 24, 5, 4);

            if (HasUpdate)
            {
                using (SolidBrush dot = new SolidBrush(Theme.AccentRed))
                    g.FillEllipse(dot, Width - 13, 4, 10, 10);
                using (Pen ring = new Pen(Theme.BgCanvas, 1.5f))
                    g.DrawEllipse(ring, Width - 13, 4, 10, 10);
            }
        }
    }

    class UpdateDialogForm : Form
    {
        public bool UpdateNowChosen;

        public UpdateDialogForm(string currentVer, string newVer, string changelog)
        {
            Text = "TrueClose — Neues Update verfügbar";
            Size = new Size(480, 310);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            TopMost = true;
            ShowInTaskbar = true;
            BackColor = Theme.BgCanvas;
            ForeColor = Theme.TextPrimary;
            Icon = Theme.CreateAppIcon(true);

            Controls.Add(new Label
            {
                Text = "↓  Neues Update verfügbar:  v" + newVer,
                Font = Theme.FontMetric, ForeColor = Theme.AccentGreen,
                Location = new Point(22, 18), Size = new Size(420, 28), UseMnemonic = false
            });

            Controls.Add(new Label
            {
                Text = "Installiert: v" + currentVer + "  →  Neu: v" + newVer,
                Font = Theme.FontBold9, ForeColor = Theme.TextSecondary,
                Location = new Point(24, 50), Size = new Size(420, 20), UseMnemonic = false
            });

            TextBox tb = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontMono9,
                Location = new Point(22, 78), Size = new Size(420, 128),
                Text = (changelog ?? "").Replace("- ", "• ")
            };
            Controls.Add(tb);

            ModernButton btnNow = new ModernButton
            {
                Text = "Jetzt aktualisieren",
                Location = new Point(22, 220), Size = new Size(216, 38),
                FillColor = Theme.AccentGreen, HoverColor = Color.FromArgb(34, 211, 153)
            };
            btnNow.Click += delegate(object s, EventArgs e) { UpdateNowChosen = true; DialogResult = DialogResult.OK; Close(); };
            Controls.Add(btnNow);

            ModernButton btnLater = new ModernButton
            {
                Text = "Erst später",
                Location = new Point(248, 220), Size = new Size(194, 38),
                FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92)
            };
            btnLater.Click += delegate(object s, EventArgs e) { UpdateNowChosen = false; DialogResult = DialogResult.Cancel; Close(); };
            Controls.Add(btnLater);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyDarkTitleBar(Handle);
        }
    }

    class DiagnosticsConsentDialog : Form
    {
        public bool Accepted;

        public DiagnosticsConsentDialog()
        {
            Text = "TrueClose — Lokale Diagnose-Aufzeichnung";
            Size = new Size(490, 290);
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            BackColor = Theme.BgCanvas;
            ForeColor = Theme.TextPrimary;
            Icon = Theme.CreateAppIcon(true);

            Controls.Add(new Label
            {
                Text = "Diagnose-Daten lokal aufzeichnen?",
                Font = Theme.FontMetric, ForeColor = Theme.TextPrimary,
                Location = new Point(22, 18), Size = new Size(430, 28), UseMnemonic = false
            });

            Controls.Add(new Label
            {
                Text = "TrueClose kann lokal auf deinem PC einen kleinen Bug- & Hardware-Bericht aufzeichnen (erkannte Spiele-Pfade, Config-Status, Treiberstand, App-Fehler).\n\n" +
                       "• 100 % lokal — es wird NICHTS automatisch ins Internet gesendet!\n" +
                       "• Keine Passwörter, keine privaten Dateien, kein Browserverlauf.\n" +
                       "• Du kannst die Datei (TrueClose_Diagnose.txt) jederzeit auf dem Desktop exportieren und teilen, um Bugs schneller zu beheben.",
                Font = Theme.FontReg9, ForeColor = Theme.TextSecondary,
                Location = new Point(22, 54), Size = new Size(432, 140), UseMnemonic = false
            });

            ModernButton btnYes = new ModernButton
            {
                Text = "Ja, lokal aufzeichnen",
                Location = new Point(22, 202), Size = new Size(216, 38),
                FillColor = Theme.AccentBlue, HoverColor = Color.FromArgb(84, 149, 255)
            };
            btnYes.Click += delegate(object s, EventArgs e) { Accepted = true; Close(); };
            Controls.Add(btnYes);

            ModernButton btnNo = new ModernButton
            {
                Text = "Nein, aus lassen",
                Location = new Point(248, 202), Size = new Size(204, 38),
                FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92)
            };
            btnNo.Click += delegate(object s, EventArgs e) { Accepted = false; Close(); };
            Controls.Add(btnNo);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyDarkTitleBar(Handle);
        }
    }

    class GameEntry
    {
        public string Name;
        public string Source;
        public string InstallDir;
        public string ExePath;
        public string ConfigType;   // "Unreal", "Roblox", "Source", "DirectX"
        public string ConfigPath;
        public string AppId;
        public string LaunchUri;
        public int SavedTargetFps;
        public string IconPath;
        public bool IsBoostedCached;
    }

    class GraphicsRecommendation
    {
        public int TargetFps;
        public string ProfileLabel;
        public int UeQualityLevel;
        public int ResolutionScalePct;
        public string Textures;
        public string Shadows;
        public string Effects;
        public string ViewDistance;
        public string PostProcessing;
        public string Upscaling;
        public string Summary;
    }

    static class GameScanner
    {
        private static string _cachedSteamPath = null;

        private static string GetSteamPath()
        {
            if (_cachedSteamPath != null) return _cachedSteamPath;
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", false))
                    if (rk != null) _cachedSteamPath = (Convert.ToString(rk.GetValue("SteamPath")) ?? "").Replace('/', '\\');
            }
            catch { _cachedSteamPath = ""; }
            return _cachedSteamPath ?? "";
        }

        public static List<GameEntry> ScanAllGames(List<string> customExes, Dictionary<string, string> customConfigs)
        {
            Dictionary<string, GameEntry> found = new Dictionary<string, GameEntry>(StringComparer.OrdinalIgnoreCase);
            ScanSteam(found);
            ScanEpic(found);
            ScanXboxFolders(found);
            ScanKnownStandalone(found);

            if (customExes != null)
            {
                foreach (string exe in customExes)
                {
                    if (string.IsNullOrEmpty(exe) || !File.Exists(exe)) continue;
                    string gName = Path.GetFileNameWithoutExtension(exe);
                    if (!found.ContainsKey(gName))
                    {
                        GameEntry ge = new GameEntry { Name = gName, Source = "Manuell", InstallDir = Path.GetDirectoryName(exe), ExePath = exe };
                        DetectGameConfig(ge);
                        ge.IconPath = FindBestGameIconPath(ge);
                        found[gName] = ge;
                    }
                }
            }

            // Apply saved manual custom config overrides
            if (customConfigs != null)
            {
                foreach (GameEntry ge in found.Values)
                {
                    string manualCfg;
                    if (customConfigs.TryGetValue(ge.Name, out manualCfg) && !string.IsNullOrEmpty(manualCfg) && File.Exists(manualCfg))
                    {
                        ge.ConfigPath = manualCfg;
                        string ext = Path.GetExtension(manualCfg).ToLowerInvariant();
                        if (ext == ".ini") ge.ConfigType = manualCfg.IndexOf("video.ini", StringComparison.OrdinalIgnoreCase) >= 0 ? "AssettoCorsa" : "Unreal";
                        else if (ext == ".json" || ext == ".videosettings") ge.ConfigType = "GenericJson";
                        else if (ext == ".xml") ge.ConfigType = "Roblox";
                        else if (ext == ".txt") ge.ConfigType = "Minecraft";
                        else if (ext == ".cfg") ge.ConfigType = "TruckSim";
                    }
                }
            }

            List<GameEntry> sorted = found.Values.OrderBy(g => g.Name).ToList();
            foreach (GameEntry ge in sorted) ge.IsBoostedCached = IsHighPerfGpuSet(ge.ExePath);
            return sorted;
        }

        public static string FindBestGameIconPath(GameEntry ge)
        {
            try
            {
                // 1. Steam local librarycache (real official Steam icons/headers!)
                if (!string.IsNullOrEmpty(ge.AppId))
                {
                    string sp = GetSteamPath();
                    if (!string.IsNullOrEmpty(sp))
                    {
                        string cacheDir = Path.Combine(sp, @"appcache\librarycache");
                        if (Directory.Exists(cacheDir))
                        {
                            // Flat naming (classic Steam)
                            string[] flatNames = new string[]
                            {
                                ge.AppId + "_icon.jpg", ge.AppId + "_icon.png",
                                ge.AppId + "_header.jpg", ge.AppId + "_capsule_231x87.jpg"
                            };
                            foreach (string fn in flatNames)
                            {
                                string full = Path.Combine(cacheDir, fn);
                                if (File.Exists(full)) return full;
                            }

                            // Subfolder naming (modern Steam 2024-2026: librarycache\<appid>\<hash>.jpg or library_capsule.jpg / header.jpg)
                            string subDir = Path.Combine(cacheDir, ge.AppId);
                            if (Directory.Exists(subDir))
                            {
                                // Look for 32x32/square icon jpgs first, then header/capsule
                                string[] prefNames = new string[] { "header.jpg", "library_600x900.jpg", "capsule_231x87.jpg" };
                                foreach (string f in Directory.GetFiles(subDir, "*.jpg"))
                                {
                                    string fn = Path.GetFileName(f).ToLowerInvariant();
                                    if (fn.Contains("icon") || (fn.Length == 44 && !fn.Contains("hero") && !fn.Contains("logo"))) return f;
                                }
                                foreach (string pn in prefNames)
                                {
                                    string full = Path.Combine(subDir, pn);
                                    if (File.Exists(full)) return full;
                                }
                                string[] anyJpg = Directory.GetFiles(subDir, "*.jpg");
                                if (anyJpg.Length > 0) return anyJpg[0];
                            }
                        }
                    }
                }

                // 2. Xbox / Store UWP Assets + Custom Game Folder Icons/Logos (including parent folder for Binaries\Win64 exes!)
                if (!string.IsNullOrEmpty(ge.InstallDir) && Directory.Exists(ge.InstallDir))
                {
                    List<string> assetDirs = new List<string>
                    {
                        Path.Combine(ge.InstallDir, "Assets"),
                        Path.Combine(ge.InstallDir, "Images"),
                        ge.InstallDir
                    };
                    try
                    {
                        DirectoryInfo parent1 = Directory.GetParent(ge.InstallDir);
                        if (parent1 != null && parent1.Exists)
                        {
                            assetDirs.Add(parent1.FullName);
                            DirectoryInfo parent2 = parent1.Parent;
                            if (parent2 != null && parent2.Exists && parent2.FullName.Length > 6) assetDirs.Add(parent2.FullName);
                        }
                    }
                    catch { }

                    foreach (string ad in assetDirs)
                    {
                        if (!Directory.Exists(ad)) continue;
                        foreach (string pat in new string[] { "*Square44x44Logo*.png", "*Square150x150Logo*.png", "*StoreLogo*.png", "*AppList*.png", "*.ico", "*logo*.png", "*icon*.png" })
                        {
                            string[] hits = Directory.GetFiles(ad, pat, SearchOption.TopDirectoryOnly);
                            if (hits.Length > 0) return hits[0];
                        }
                    }
                }
            }
            catch { }
            return null;
        }

        public static void DetectGameConfig(GameEntry ge)
        {
            ge.ConfigType = "DirectX";
            ge.ConfigPath = null;

            string lowName = (ge.Name ?? "").ToLowerInvariant();
            string lowExe = (ge.ExePath ?? "").ToLowerInvariant();
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

            // 1. ROBLOX (Standalone + Microsoft Store Package)
            if (lowName.Contains("roblox") || lowExe.Contains("robloxplayerbeta"))
            {
                ge.ConfigType = "Roblox";
                string storeXml = FindRobloxStoreSettings(localApp);
                string standXml = Path.Combine(localApp, @"Roblox\GlobalBasicSettings_13.xml");
                if (File.Exists(standXml)) ge.ConfigPath = standXml;
                else if (!string.IsNullOrEmpty(storeXml)) ge.ConfigPath = storeXml;
                else ge.ConfigPath = standXml;
                return;
            }

            // 2. MINECRAFT (Bedrock UWP vs Java strictly separated!)
            if (lowName.Contains("minecraft"))
            {
                string mcUwp = FindMinecraftBedrockOptions(localApp);
                string mcJava = Path.Combine(roaming, @".minecraft\options.txt");
                if (lowName.Contains("windows"))
                {
                    if (!string.IsNullOrEmpty(mcUwp)) { ge.ConfigType = "Minecraft"; ge.ConfigPath = mcUwp; return; }
                    return; // Don't falsely link Bedrock to Java config!
                }
                if (File.Exists(mcJava)) { ge.ConfigType = "Minecraft"; ge.ConfigPath = mcJava; return; }
                if (!string.IsNullOrEmpty(mcUwp)) { ge.ConfigType = "Minecraft"; ge.ConfigPath = mcUwp; return; }
            }

            // 3. COUNTER-STRIKE 2 / SOURCE
            if (ge.AppId == "730" || lowName.Contains("counter-strike") || lowExe.Contains("cs2.exe"))
            {
                string csCfg = FindCs2CfgDir(ge.InstallDir);
                if (!string.IsNullOrEmpty(csCfg)) { ge.ConfigType = "Source"; ge.ConfigPath = csCfg; return; }
            }

            // 4. ASSETTO CORSA EVO (Documents\ACE\video_settings.videoSettings or json)
            if (lowName.Contains("assetto corsa evo") || lowExe.Contains("assettocorsaevo"))
            {
                string aceCfg = FindAssettoCorsaEvoConfig(docs, localApp);
                if (!string.IsNullOrEmpty(aceCfg)) { ge.ConfigType = "ACEVO"; ge.ConfigPath = aceCfg; return; }
            }

            // 5. ASSETTO CORSA COMPETIZIONE (videoSettings.json)
            if (lowName.Contains("competizione") || lowExe.Contains("ac2-win64-shipping"))
            {
                string accJson = Path.Combine(docs, @"Assetto Corsa Competizione\Config\videoSettings.json");
                if (File.Exists(accJson)) { ge.ConfigType = "ACC"; ge.ConfigPath = accJson; return; }
            }

            // 6. ASSETTO CORSA (video.ini)
            if ((lowName == "assetto corsa" || (lowName.Contains("assetto corsa") && !lowName.Contains("evo") && !lowName.Contains("rally") && !lowName.Contains("competizione"))) || lowExe.EndsWith(@"\acs.exe"))
            {
                string acIni = Path.Combine(docs, @"Assetto Corsa\cfg\video.ini");
                if (File.Exists(acIni)) { ge.ConfigType = "AssettoCorsa"; ge.ConfigPath = acIni; return; }
            }

            // 7. BEAMNG.DRIVE (settings.json — supports v0.3x AND v0.40+ BeamNG\BeamNG.drive\current!)
            if (lowName.Contains("beamng") || lowExe.Contains("beamng"))
            {
                string bngJson = FindBeamNgSettings(localApp);
                if (!string.IsNullOrEmpty(bngJson)) { ge.ConfigType = "BeamNG"; ge.ConfigPath = bngJson; return; }
            }

            // 8. DELTA FORCE (Steam & Standalone: Game\DeltaForce\Saved\Config\WindowsClient\UserSystemSettingHD.ini / GameUserSettings.ini)
            if (lowName.Contains("delta force") || lowName.Contains("deltaforce") || lowExe.Contains("deltaforce"))
            {
                string dfIni = FindDeltaForceConfig(ge.InstallDir, localApp);
                if (!string.IsNullOrEmpty(dfIni)) { ge.ConfigType = "Unreal"; ge.ConfigPath = dfIni; return; }
            }

            // 9. ROCKET LEAGUE
            if (lowName.Contains("rocket league") || lowExe.Contains("rocketleague.exe"))
            {
                string rlIni = Path.Combine(docs, @"My Games\Rocket League\TAGame\Config\TASystemSettings.ini");
                if (File.Exists(rlIni)) { ge.ConfigType = "RocketLeague"; ge.ConfigPath = rlIni; return; }
            }

            // 10. EURO TRUCK SIMULATOR 2 / ATS
            if (lowName.Contains("euro truck simulator 2") || lowExe.Contains("eurotrucks2.exe"))
            {
                string etsCfg = Path.Combine(docs, @"Euro Truck Simulator 2\config.cfg");
                if (File.Exists(etsCfg)) { ge.ConfigType = "TruckSim"; ge.ConfigPath = etsCfg; return; }
            }
            if (lowName.Contains("american truck simulator") || lowExe.Contains("amtrucks.exe"))
            {
                string atsCfg = Path.Combine(docs, @"American Truck Simulator\config.cfg");
                if (File.Exists(atsCfg)) { ge.ConfigType = "TruckSim"; ge.ConfigPath = atsCfg; return; }
            }

            // 11. UNREAL ENGINE (Valorant, Fortnite, Assetto Corsa Rally, Bodycam, Hogwarts Legacy, Ready or Not, etc.)
            string ueIni = FindUnrealConfigDeep(ge.Name, ge.InstallDir);
            if (!string.IsNullOrEmpty(ueIni)) { ge.ConfigType = "Unreal"; ge.ConfigPath = ueIni; return; }
        }

        private static string FindRobloxStoreSettings(string localApp)
        {
            try
            {
                string pkgs = Path.Combine(localApp, "Packages");
                if (!Directory.Exists(pkgs)) return null;
                foreach (string d in Directory.GetDirectories(pkgs, "ROBLOXCORPORATION*"))
                {
                    string f = Path.Combine(d, @"LocalState\GlobalBasicSettings_13.xml");
                    if (File.Exists(f)) return f;
                }
            }
            catch { }
            return null;
        }

        private static string FindMinecraftBedrockOptions(string localApp)
        {
            try
            {
                string pkgs = Path.Combine(localApp, "Packages");
                if (!Directory.Exists(pkgs)) return null;
                foreach (string d in Directory.GetDirectories(pkgs, "Microsoft.MinecraftUWP*"))
                {
                    string f = Path.Combine(d, @"LocalState\games\com.mojang\minecraftpe\options.txt");
                    if (File.Exists(f)) return f;
                }
            }
            catch { }
            return null;
        }

        private static string FindAssettoCorsaEvoConfig(string docs, string localApp)
        {
            string[] candidates = new string[]
            {
                Path.Combine(docs, @"ACE\video_settings.videoSettings"),
                Path.Combine(docs, @"ACE\video_settings.json"),
                Path.Combine(docs, @"ACE\videoSettings.json"),
                Path.Combine(docs, @"ACE\Config\videoSettings.json"),
                Path.Combine(docs, @"Assetto Corsa EVO\video_settings.videoSettings"),
                Path.Combine(docs, @"Assetto Corsa EVO\video_settings.json"),
                Path.Combine(localApp, @"ACE\video_settings.videoSettings"),
                Path.Combine(localApp, @"ACE\video_settings.json")
            };
            foreach (string c in candidates) if (File.Exists(c)) return c;
            string odDocs = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), @"OneDrive\Documents");
            string[] searchDirs = new string[]
            {
                Path.Combine(docs, "ACE"),
                Path.Combine(docs, "Assetto Corsa EVO"),
                Path.Combine(odDocs, "ACE"),
                Path.Combine(odDocs, "Assetto Corsa EVO"),
                Path.Combine(localApp, "ACE")
            };
            foreach (string sd in searchDirs)
            {
                try
                {
                    if (!Directory.Exists(sd)) continue;
                    foreach (string pat in new string[] { "*.videoSettings", "*video*.json", "*graphics*.json", "*video*.ini" })
                    {
                        string[] hits = Directory.GetFiles(sd, pat, SearchOption.AllDirectories);
                        if (hits.Length > 0) return hits[0];
                    }
                }
                catch { }
            }
            return null;
        }

        private static string FindDeltaForceConfig(string installDir, string localApp)
        {
            List<string> roots = new List<string>();
            if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
            {
                roots.Add(Path.Combine(installDir, @"Game\DeltaForce\Saved\Config\WindowsClient"));
                roots.Add(Path.Combine(installDir, @"DeltaForce\Saved\Config\WindowsClient"));
                roots.Add(installDir);
            }
            roots.Add(Path.Combine(localApp, @"DeltaForce\Saved\Config\WindowsClient"));
            roots.Add(Path.Combine(localApp, @"DeltaForce\Saved\Config"));

            foreach (string r in roots)
            {
                if (!Directory.Exists(r)) continue;
                string hd = FindFileRecursiveBounded(r, "UserSystemSettingHD.ini", 5);
                if (!string.IsNullOrEmpty(hd)) return hd;
                string gus = FindFileRecursiveBounded(r, "GameUserSettings.ini", 5);
                if (!string.IsNullOrEmpty(gus)) return gus;
            }
            return null;
        }

        private static string FindBeamNgSettings(string localApp)
        {
            string[] roots = new string[]
            {
                Path.Combine(localApp, @"BeamNG\BeamNG.drive"),
                Path.Combine(localApp, "BeamNG.drive")
            };
            string best = null; DateTime bestTime = DateTime.MinValue;
            foreach (string root in roots)
            {
                try
                {
                    if (!Directory.Exists(root)) continue;
                    foreach (string pref in new string[] { @"current\settings\settings.json", @"latest\settings\settings.json" })
                    {
                        string p = Path.Combine(root, pref);
                        if (File.Exists(p)) return p;
                    }
                    foreach (string d in Directory.GetDirectories(root))
                    {
                        string cand = Path.Combine(d, @"settings\settings.json");
                        if (File.Exists(cand))
                        {
                            DateTime wt = File.GetLastWriteTimeUtc(cand);
                            if (wt > bestTime) { bestTime = wt; best = cand; }
                        }
                    }
                }
                catch { }
            }
            return best;
        }

        private static string FindCs2CfgDir(string installDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(installDir))
                {
                    string d1 = Path.Combine(installDir, @"game\csgo\cfg");
                    if (Directory.Exists(d1)) return d1;
                    string d2 = Path.Combine(installDir, @"csgo\cfg");
                    if (Directory.Exists(d2)) return d2;
                }
            }
            catch { }
            return null;
        }

        private static List<string> FindAllRobloxVersionDirs()
        {
            List<string> dirs = new List<string>();
            string[] roots = new string[]
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Roblox\Versions"),
                @"C:\Program Files (x86)\Roblox\Versions",
                @"C:\Program Files\Roblox\Versions"
            };
            foreach (string r in roots)
            {
                try
                {
                    if (!Directory.Exists(r)) continue;
                    foreach (string d in Directory.GetDirectories(r))
                        if (File.Exists(Path.Combine(d, "RobloxPlayerBeta.exe"))) dirs.Add(d);
                }
                catch { }
            }
            return dirs;
        }

        private static void ScanSteam(Dictionary<string, GameEntry> found)
        {
            try
            {
                string steamPath = GetSteamPath();
                if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath)) return;

                HashSet<string> libraries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                libraries.Add(steamPath);
                string vdf = Path.Combine(steamPath, @"steamapps\libraryfolders.vdf");
                if (File.Exists(vdf))
                {
                    foreach (Match m in Regex.Matches(File.ReadAllText(vdf, Encoding.UTF8), "\"path\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase))
                    {
                        string lib = m.Groups[1].Value.Replace("\\\\", "\\");
                        if (Directory.Exists(lib)) libraries.Add(lib);
                    }
                }
                foreach (string lib in libraries)
                {
                    string appsDir = Path.Combine(lib, "steamapps");
                    if (!Directory.Exists(appsDir)) continue;
                    foreach (string acf in Directory.GetFiles(appsDir, "appmanifest_*.acf"))
                    {
                        try
                        {
                            string content = File.ReadAllText(acf, Encoding.UTF8);
                            Match mName = Regex.Match(content, "\"name\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                            Match mDir = Regex.Match(content, "\"installdir\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                            Match mId = Regex.Match(content, "\"appid\"\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
                            if (!mName.Success || !mDir.Success) continue;
                            string name = mName.Groups[1].Value.Trim();
                            if (name.IndexOf("Steamworks Common", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("Proton", StringComparison.OrdinalIgnoreCase) >= 0 ||
                                name.IndexOf("Steam Linux Runtime", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                            string dir = Path.Combine(appsDir, "common", mDir.Groups[1].Value.Trim());
                            if (!Directory.Exists(dir) || found.ContainsKey(name)) continue;

                            string appId = mId.Success ? mId.Groups[1].Value.Trim() : null;
                            GameEntry ge = new GameEntry
                            {
                                Name = name, Source = "Steam", InstallDir = dir,
                                ExePath = FindMainExeInDir(dir), AppId = appId,
                                LaunchUri = !string.IsNullOrEmpty(appId) ? ("steam://rungameid/" + appId) : null
                            };
                            DetectGameConfig(ge);
                            ge.IconPath = FindBestGameIconPath(ge);
                            found[name] = ge;
                        }
                        catch { }
                    }
                }
            }
            catch { }
        }

        private static void ScanEpic(Dictionary<string, GameEntry> found)
        {
            try
            {
                string manDir = @"C:\ProgramData\Epic\EpicGamesLauncher\Data\Manifests";
                if (!Directory.Exists(manDir)) return;
                foreach (string file in Directory.GetFiles(manDir, "*.item"))
                {
                    try
                    {
                        string txt = File.ReadAllText(file, Encoding.UTF8);
                        Match mName = Regex.Match(txt, "\"DisplayName\"\\s*:\\s*\"([^\"]+)\"");
                        Match mLoc = Regex.Match(txt, "\"InstallLocation\"\\s*:\\s*\"([^\"]+)\"");
                        Match mExe = Regex.Match(txt, "\"LaunchExecutable\"\\s*:\\s*\"([^\"]+)\"");
                        if (!mName.Success || !mLoc.Success) continue;
                        string name = mName.Groups[1].Value.Trim();
                        if (name.IndexOf("Unreal Engine", StringComparison.OrdinalIgnoreCase) >= 0 || found.ContainsKey(name)) continue;
                        string loc = mLoc.Groups[1].Value.Replace("\\\\", "\\").Replace("/", "\\");
                        if (!Directory.Exists(loc)) continue;
                        string exe = mExe.Success ? Path.Combine(loc, mExe.Groups[1].Value.Replace("\\\\", "\\").Replace("/", "\\")) : null;
                        if (exe == null || !File.Exists(exe)) exe = FindMainExeInDir(loc);

                        GameEntry ge = new GameEntry { Name = name, Source = "Epic Games", InstallDir = loc, ExePath = exe };
                        DetectGameConfig(ge);
                        ge.IconPath = FindBestGameIconPath(ge);
                        found[name] = ge;
                    }
                    catch { }
                }
            }
            catch { }
        }

        private static void ScanXboxFolders(Dictionary<string, GameEntry> found)
        {
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    string xg = Path.Combine(d.Name, "XboxGames");
                    if (!Directory.Exists(xg)) continue;
                    foreach (string sub in Directory.GetDirectories(xg))
                    {
                        string name = Path.GetFileName(sub);
                        if (string.IsNullOrEmpty(name) || found.ContainsKey(name)) continue;
                        string cDir = Path.Combine(sub, "Content");
                        string sDir = Directory.Exists(cDir) ? cDir : sub;
                        string exe = FindMainExeInDir(sDir);
                        if (exe == null) continue;
                        GameEntry ge = new GameEntry { Name = name, Source = "Xbox / Store", InstallDir = sDir, ExePath = exe };
                        DetectGameConfig(ge);
                        ge.IconPath = FindBestGameIconPath(ge);
                        found[name] = ge;
                    }
                }
            }
            catch { }
        }

        private static void ScanKnownStandalone(Dictionary<string, GameEntry> found)
        {
            try
            {
                List<string> rbxDirs = FindAllRobloxVersionDirs();
                if (rbxDirs.Count > 0)
                {
                    string best = rbxDirs.OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, "RobloxPlayerBeta.exe"))).First();
                    GameEntry ge = new GameEntry { Name = "Roblox", Source = "Standalone", InstallDir = best, ExePath = Path.Combine(best, "RobloxPlayerBeta.exe") };
                    DetectGameConfig(ge);
                    ge.IconPath = FindBestGameIconPath(ge);
                    found["Roblox"] = ge; // Prefer standalone exe icon & config over Store launcher!
                }
            }
            catch { }

            string[] roots = new string[] { "Riot Games", "EA Games", "Delta Force", "Games", "Spiele" };
            try
            {
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    foreach (string rootName in roots)
                    {
                        string fullRoot = Path.Combine(d.Name, rootName);
                        if (!Directory.Exists(fullRoot)) continue;
                        foreach (string sub in Directory.GetDirectories(fullRoot))
                        {
                            string name = Path.GetFileName(sub);
                            if (string.IsNullOrEmpty(name) || name.IndexOf("Client", StringComparison.OrdinalIgnoreCase) >= 0 || found.ContainsKey(name)) continue;
                            string exe = FindMainExeInDir(sub);
                            if (exe == null) continue;
                            GameEntry ge = new GameEntry { Name = name, Source = "PC-Ordner", InstallDir = sub, ExePath = exe };
                            DetectGameConfig(ge);
                            ge.IconPath = FindBestGameIconPath(ge);
                            found[name] = ge;
                        }
                    }
                }
            }
            catch { }
        }

        private static string FindMainExeInDir(string dir)
        {
            try
            {
                List<string> candidates = new List<string>();
                try { candidates.AddRange(Directory.GetFiles(dir, "*.exe", SearchOption.TopDirectoryOnly)); } catch { }
                string[] knownSubBins = new string[]
                {
                    @"Binaries\Win64", @"bin\win_x64", @"game\bin\win64",
                    @"Game\DeltaForce\Binaries\Win64", @"live\ShooterGame\Binaries\Win64", @"ShooterGame\Binaries\Win64"
                };
                foreach (string sb in knownSubBins)
                {
                    string full = Path.Combine(dir, sb);
                    if (Directory.Exists(full)) { try { candidates.AddRange(Directory.GetFiles(full, "*.exe", SearchOption.TopDirectoryOnly)); } catch { } }
                }
                try
                {
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        string bin = Path.Combine(sub, @"Binaries\Win64");
                        if (Directory.Exists(bin)) candidates.AddRange(Directory.GetFiles(bin, "*.exe", SearchOption.TopDirectoryOnly));
                    }
                }
                catch { }
                string best = null; long bestSize = -1;
                foreach (string f in candidates)
                {
                    string fn = Path.GetFileName(f).ToLowerInvariant();
                    if (fn.Contains("unins") || fn.Contains("crash") || fn.Contains("setup") || fn.Contains("redist") ||
                        fn.Contains("dxsetup") || fn.Contains("easyanticheat") || fn.Contains("battleye") || fn.Contains("ueprereq") ||
                        fn.Contains("cefprocess") || fn.Contains("webhelper") || fn.Contains("vconsole")) continue;
                    long sz = 0; try { sz = new FileInfo(f).Length; } catch { }
                    if (fn.Contains("shipping.exe") || fn == "cs2.exe") sz += 500000000L;
                    if (sz > bestSize) { bestSize = sz; best = f; }
                }
                return best;
            }
            catch { return null; }
        }

        private static string FindFileRecursiveBounded(string rootDir, string fileName, int maxDepth)
        {
            if (maxDepth < 0 || string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return null;
            try
            {
                string direct = Path.Combine(rootDir, fileName);
                if (File.Exists(direct)) return direct;
                if (maxDepth == 0) return null;
                foreach (string sub in Directory.GetDirectories(rootDir))
                {
                    string name = Path.GetFileName(sub).ToLowerInvariant();
                    if (name == "content" || name == "paks" || name == "movies" || name == "engine" || name == "logs") continue;
                    string hit = FindFileRecursiveBounded(sub, fileName, maxDepth - 1);
                    if (hit != null) return hit;
                }
            }
            catch { }
            return null;
        }

        private static List<string> FindAllFilesRecursiveBounded(string rootDir, string fileName, int maxDepth)
        {
            List<string> results = new List<string>();
            if (maxDepth < 0 || string.IsNullOrEmpty(rootDir) || !Directory.Exists(rootDir)) return results;
            try
            {
                string direct = Path.Combine(rootDir, fileName);
                if (File.Exists(direct)) results.Add(direct);
                if (maxDepth == 0) return results;
                foreach (string sub in Directory.GetDirectories(rootDir))
                {
                    string name = Path.GetFileName(sub).ToLowerInvariant();
                    if (name == "content" || name == "paks" || name == "movies" || name == "engine" || name == "logs") continue;
                    results.AddRange(FindAllFilesRecursiveBounded(sub, fileName, maxDepth - 1));
                }
            }
            catch { }
            return results;
        }

        private static string FindUnrealConfigDeep(string gameName, string installDir)
        {
            try
            {
                if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
                {
                    string inInstall = FindFileRecursiveBounded(installDir, "GameUserSettings.ini", 5);
                    if (!string.IsNullOrEmpty(inInstall)) return inInstall;
                }

                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string cleanGame = Regex.Replace(gameName ?? "", "[^a-zA-Z0-9]", "").ToLowerInvariant();
                if (cleanGame.Length < 3) return null;

                List<string> aliases = new List<string> { cleanGame };
                if (cleanGame.Contains("fortnite")) aliases.Add("fortnitegame");
                if (cleanGame.Contains("valorant")) aliases.Add("valorant");
                if (cleanGame.Contains("deltaforce")) aliases.Add("deltaforce");
                if (cleanGame.Contains("hogwarts")) aliases.Add("hogwartslegacy");
                if (cleanGame.Contains("readyornot")) aliases.Add("readyornot");
                if (cleanGame.Contains("bodycam")) aliases.Add("bodycam");
                if (cleanGame.Contains("assettocorsarally")) aliases.Add("acr");

                string bestIni = null;
                DateTime bestTime = DateTime.MinValue;

                foreach (string d in Directory.GetDirectories(localApp))
                {
                    string cleanFolder = Regex.Replace(Path.GetFileName(d), "[^a-zA-Z0-9]", "").ToLowerInvariant();
                    if (cleanFolder.Length < 3) continue;

                    bool matched = false;
                    foreach (string al in aliases) if (cleanFolder.Contains(al) || al.Contains(cleanFolder)) { matched = true; break; }
                    if (!matched) continue;

                    string cfgRoot = Path.Combine(d, @"Saved\Config");
                    if (!Directory.Exists(cfgRoot)) continue;

                    foreach (string ini in FindAllFilesRecursiveBounded(cfgRoot, "GameUserSettings.ini", 4))
                    {
                        DateTime wt = File.GetLastWriteTimeUtc(ini);
                        if (wt > bestTime) { bestTime = wt; bestIni = ini; }
                    }
                }
                return bestIni;
            }
            catch { }
            return null;
        }

        private static void ClearReadOnly(string filePath)
        {
            try
            {
                if (File.Exists(filePath))
                {
                    FileAttributes attr = File.GetAttributes(filePath);
                    if ((attr & FileAttributes.ReadOnly) != 0)
                        File.SetAttributes(filePath, attr & ~FileAttributes.ReadOnly);
                }
            }
            catch { }
        }

        public static bool IsGameCurrentlyRunning(GameEntry game)
        {
            string dummy;
            return IsGameCurrentlyRunning(game, out dummy);
        }

        public static bool IsGameCurrentlyRunning(GameEntry game, out string priorityLabel)
        {
            priorityLabel = "";
            if (game == null || string.IsNullOrEmpty(game.ExePath)) return false;
            try
            {
                string target = Path.GetFileNameWithoutExtension(game.ExePath);
                if (string.IsNullOrEmpty(target)) return false;
                Process[] ps = Process.GetProcessesByName(target);
                bool running = ps.Length > 0;
                if (running)
                {
                    try { priorityLabel = ps[0].PriorityClass.ToString(); } catch { }
                }
                foreach (Process p in ps) p.Dispose();
                return running;
            }
            catch { return false; }
        }

        public static int ReadCurrentGameFpsLimit(GameEntry game, int fallbackFps)
        {
            try
            {
                if (game.ConfigType == "Roblox")
                {
                    if (!string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                    {
                        Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), @"<(?:int|float)\s+name=""FramerateCap"">(\d+)", RegexOptions.IgnoreCase);
                        int val; if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                    }
                }
                else if (game.ConfigType == "Unreal" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), @"(?:FrameRateLimit|FPSLimitAlways)\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                    int val; if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
                else if (game.ConfigType == "Source" && !string.IsNullOrEmpty(game.ConfigPath))
                {
                    string cfg = Path.Combine(game.ConfigPath, "autoexec.cfg");
                    if (File.Exists(cfg))
                    {
                        Match m = Regex.Match(File.ReadAllText(cfg, Encoding.UTF8), @"fps_max\s+(\d+)", RegexOptions.IgnoreCase);
                        int val; if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                    }
                }
                else if (game.ConfigType == "Minecraft" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), @"(?:gfx_max_framerate|maxFps):(\d+)", RegexOptions.IgnoreCase);
                    int val; if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
                else if (game.ConfigType == "AssettoCorsa" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), @"FPS_CAP_MS\s*=\s*([0-9\.]+)", RegexOptions.IgnoreCase);
                    double ms; if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ms) && ms > 1.0)
                        return (int)Math.Round(1000.0 / ms);
                }
                else if ((game.ConfigType == "ACC" || game.ConfigType == "ACEVO" || game.ConfigType == "GenericJson") && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), "\"(?:frameRateLimit|fps_limit|fpsLimit|frame_rate_limit)\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
                    int val; if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
                else if (game.ConfigType == "BeamNG" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), "\"FPSLimiter\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
                    int val; if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
                else if (game.ConfigType == "RocketLeague" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), @"MaxSmoothedFrameRate\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                    int val; if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
            }
            catch { }
            return game.SavedTargetFps > 0 ? game.SavedTargetFps : fallbackFps;
        }

        public static GraphicsRecommendation ComputeRecommendation(HardwareInfo hw, int targetFps)
        {
            GraphicsRecommendation rec = new GraphicsRecommendation { TargetFps = targetFps };
            double demand = ((double)hw.ScreenWidth * (double)hw.ScreenHeight / (1920.0 * 1080.0)) * (targetFps / 60.0);
            double[] tierPower = new double[] { 0.8, 1.3, 2.2, 3.4, 4.8, 6.8 };
            double ratio = tierPower[Math.Max(1, Math.Min(5, hw.GpuTier))] / Math.Max(0.5, demand);

            if (ratio >= 1.65)
            {
                rec.ProfileLabel = "Ultra / Maximal (Native)"; rec.UeQualityLevel = 3; rec.ResolutionScalePct = 100;
                rec.Textures = hw.GpuVramGB >= 12 ? "Ultra (Nativ)" : "Hoch"; rec.Shadows = "Ultra"; rec.Effects = "Ultra";
                rec.ViewDistance = "Ultra / Episch"; rec.PostProcessing = "Hoch"; rec.Upscaling = "Aus (Native AA / 100%)";
                rec.Summary = "Deine GPU hat reichlich Reserven für " + targetFps + " FPS in maximaler Grafikqualität.";
            }
            else if (ratio >= 1.05)
            {
                rec.ProfileLabel = "Hoch / Sweetspot"; rec.UeQualityLevel = 2; rec.ResolutionScalePct = 100;
                rec.Textures = hw.GpuVramGB >= 12 ? "Ultra" : "Hoch"; rec.Shadows = "Hoch"; rec.Effects = "Hoch";
                rec.ViewDistance = "Hoch"; rec.PostProcessing = "Mittel"; rec.Upscaling = "FSR / DLSS Qualität (falls nötig)";
                rec.Summary = "Optimale Balance aus scharfer Grafik und stabilen " + targetFps + " FPS.";
            }
            else if (ratio >= 0.65)
            {
                rec.ProfileLabel = "Kompetitiv / High-FPS"; rec.UeQualityLevel = 1; rec.ResolutionScalePct = 80;
                rec.Textures = hw.GpuVramGB >= 12 ? "Hoch (kostet kaum FPS)" : "Mittel"; rec.Shadows = "Mittel"; rec.Effects = "Mittel";
                rec.ViewDistance = "Hoch"; rec.PostProcessing = "Niedrig"; rec.Upscaling = "FSR / DLSS Qualität (75–80%)";
                rec.Summary = "Reduziert Schatten & Post-Processing, damit " + targetFps + " FPS konstant gehalten werden.";
            }
            else
            {
                rec.ProfileLabel = "Maximal-FPS / Esport"; rec.UeQualityLevel = 0; rec.ResolutionScalePct = 67;
                rec.Textures = hw.GpuVramGB >= 8 ? "Mittel–Hoch" : "Niedrig"; rec.Shadows = "Niedrig"; rec.Effects = "Niedrig";
                rec.ViewDistance = "Mittel"; rec.PostProcessing = "Niedrig / Aus"; rec.Upscaling = "FSR / DLSS Leistung (67%)";
                rec.Summary = "Maximale Frametime-Stabilität für extrem hohe " + targetFps + " FPS bei deiner Auflösung.";
            }
            return rec;
        }

        private static bool WriteUnrealIniSingle(string iniPath, GameEntry game, GraphicsRecommendation rec, bool lockReadOnly)
        {
            if (string.IsNullOrEmpty(iniPath) || !File.Exists(iniPath)) return false;
            ClearReadOnly(iniPath);
            string bak = iniPath + ".trueclose.bak";
            if (!File.Exists(bak)) File.Copy(iniPath, bak, false);

            string[] lines = File.ReadAllLines(iniPath, Encoding.UTF8);
            int q = rec.UeQualityLevel;

            Dictionary<string, string> sgUpdates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            sgUpdates["sg.ResolutionQuality"] = rec.ResolutionScalePct.ToString() + ".000000";
            sgUpdates["sg.ViewDistanceQuality"] = Math.Min(3, q + 1).ToString();
            sgUpdates["sg.ShadowQuality"] = q.ToString();
            sgUpdates["sg.GlobalIlluminationQuality"] = q.ToString();
            sgUpdates["sg.ReflectionQuality"] = q.ToString();
            sgUpdates["sg.PostProcessQuality"] = Math.Max(0, q - 1).ToString();
            sgUpdates["sg.TextureQuality"] = Math.Min(3, q + 1).ToString();
            sgUpdates["sg.EffectsQuality"] = q.ToString();
            sgUpdates["sg.FoliageQuality"] = q.ToString();
            sgUpdates["sg.ShadingQuality"] = q.ToString();

            Dictionary<string, string> mainUpdates = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            mainUpdates["FrameRateLimit"] = rec.TargetFps.ToString() + ".000000";
            mainUpdates["bUseVSync"] = "False";
            if ((game.Name ?? "").IndexOf("valorant", StringComparison.OrdinalIgnoreCase) >= 0)
            {
                mainUpdates["bLimitFPSAlways"] = "True";
                mainUpdates["FPSLimitAlways"] = rec.TargetFps.ToString() + ".000000";
                mainUpdates["bLimitFPSInMenu"] = "True";
                mainUpdates["FPSLimitInMenu"] = rec.TargetFps.ToString() + ".000000";
            }

            HashSet<string> writtenSg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            HashSet<string> writtenMain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            List<string> outLines = new List<string>();
            int sgSecIdx = -1; int userSecIdx = -1;

            for (int i = 0; i < lines.Length; i++)
            {
                string line = lines[i]; string tr = line.Trim();
                if (tr.Equals("[ScalabilityGroups]", StringComparison.OrdinalIgnoreCase)) sgSecIdx = outLines.Count;
                if (tr.StartsWith("[") && tr.IndexOf("GameUserSettings]", StringComparison.OrdinalIgnoreCase) >= 0 && userSecIdx < 0) userSecIdx = outLines.Count;

                int eq = line.IndexOf('=');
                if (eq > 0 && !tr.StartsWith("["))
                {
                    string k = line.Substring(0, eq).Trim();
                    if (sgUpdates.ContainsKey(k)) { outLines.Add(k + "=" + sgUpdates[k]); writtenSg.Add(k); continue; }
                    if (mainUpdates.ContainsKey(k)) { outLines.Add(k + "=" + mainUpdates[k]); writtenMain.Add(k); continue; }
                }
                outLines.Add(line);
            }

            List<string> missingMain = new List<string>();
            foreach (KeyValuePair<string, string> kv in mainUpdates) if (!writtenMain.Contains(kv.Key)) missingMain.Add(kv.Key + "=" + kv.Value);
            if (missingMain.Count > 0)
            {
                if (userSecIdx >= 0) { outLines.InsertRange(userSecIdx + 1, missingMain); if (sgSecIdx > userSecIdx) sgSecIdx += missingMain.Count; }
                else { outLines.Add(""); outLines.Add("[/Script/Engine.GameUserSettings]"); outLines.AddRange(missingMain); }
            }

            List<string> missingSg = new List<string>();
            foreach (KeyValuePair<string, string> kv in sgUpdates) if (!writtenSg.Contains(kv.Key)) missingSg.Add(kv.Key + "=" + kv.Value);
            if (missingSg.Count > 0)
            {
                if (sgSecIdx >= 0) outLines.InsertRange(sgSecIdx + 1, missingSg);
                else { outLines.Add(""); outLines.Add("[ScalabilityGroups]"); outLines.AddRange(missingSg); }
            }

            File.WriteAllLines(iniPath, outLines.ToArray(), Encoding.UTF8);
            if (lockReadOnly) { try { File.SetAttributes(iniPath, File.GetAttributes(iniPath) | FileAttributes.ReadOnly); } catch { } }
            return true;
        }

        public static string ApplyGameProfile(GameEntry game, GraphicsRecommendation rec, bool lockReadOnly, out bool wroteRealConfig)
        {
            wroteRealConfig = false;
            game.SavedTargetFps = rec.TargetFps;
            List<string> applied = new List<string>();
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            // 1. Windows DirectX High-Performance GPU preference
            if (!string.IsNullOrEmpty(game.ExePath) && File.Exists(game.ExePath))
            {
                try
                {
                    using (RegistryKey rk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                        if (rk != null) { rk.SetValue(game.ExePath, "GpuPreference=2;", RegistryValueKind.String); applied.Add("GPU-Höchstleistung"); }
                }
                catch { }
            }

            // 2. ROBLOX (ALL GlobalBasicSettings_13.xml — Standalone + Store — AND ClientAppSettings.json)
            if (game.ConfigType == "Roblox")
            {
                try
                {
                    int qLevel = rec.UeQualityLevel == 3 ? 10 : (rec.UeQualityLevel == 2 ? 7 : (rec.UeQualityLevel == 1 ? 4 : 1));
                    List<string> xmlTargets = new List<string>();
                    string standXml = Path.Combine(localApp, @"Roblox\GlobalBasicSettings_13.xml");
                    if (File.Exists(standXml)) xmlTargets.Add(standXml);
                    string storeXml = FindRobloxStoreSettings(localApp);
                    if (!string.IsNullOrEmpty(storeXml) && !xmlTargets.Contains(storeXml)) xmlTargets.Add(storeXml);

                    int xmlCount = 0;
                    foreach (string gbsXml in xmlTargets)
                    {
                        ClearReadOnly(gbsXml);
                        string bak = gbsXml + ".trueclose.bak";
                        if (!File.Exists(bak)) File.Copy(gbsXml, bak, false);
                        string xml = File.ReadAllText(gbsXml, Encoding.UTF8);
                        if (Regex.IsMatch(xml, @"<(?:int|float)\s+name=""FramerateCap"">[^<]*</(?:int|float)>", RegexOptions.IgnoreCase))
                            xml = Regex.Replace(xml, @"<(?:int|float)\s+name=""FramerateCap"">[^<]*</(?:int|float)>", "<int name=\"FramerateCap\">" + rec.TargetFps + "</int>", RegexOptions.IgnoreCase);
                        else
                        {
                            int pi = xml.IndexOf("<Properties>", StringComparison.OrdinalIgnoreCase);
                            if (pi >= 0) xml = xml.Insert(pi + 12, "\r\n\t\t\t<int name=\"FramerateCap\">" + rec.TargetFps + "</int>");
                        }
                        if (Regex.IsMatch(xml, @"<int\s+name=""SavedQualityLevel"">[^<]*</int>", RegexOptions.IgnoreCase))
                            xml = Regex.Replace(xml, @"<int\s+name=""SavedQualityLevel"">[^<]*</int>", "<int name=\"SavedQualityLevel\">" + qLevel + "</int>", RegexOptions.IgnoreCase);
                        if (Regex.IsMatch(xml, @"<token\s+name=""GraphicsQualityLevel"">[^<]*</token>", RegexOptions.IgnoreCase))
                            xml = Regex.Replace(xml, @"<token\s+name=""GraphicsQualityLevel"">[^<]*</token>", "<token name=\"GraphicsQualityLevel\">" + qLevel + "</token>", RegexOptions.IgnoreCase);
                        File.WriteAllText(gbsXml, xml, Encoding.UTF8);
                        xmlCount++; wroteRealConfig = true;
                    }

                    int fflagQ = rec.UeQualityLevel == 3 ? 21 : (rec.UeQualityLevel == 2 ? 14 : (rec.UeQualityLevel == 1 ? 8 : 2));
                    string jsonStr = "{\r\n  \"FFlagTaskSchedulerTargetFps\": true,\r\n  \"DFIntTaskSchedulerTargetFps\": " + rec.TargetFps + ",\r\n  \"DFIntDebugFRMQualityLevelOverride\": " + fflagQ + "\r\n}\r\n";
                    int jCount = 0;
                    foreach (string vd in FindAllRobloxVersionDirs())
                    {
                        try
                        {
                            string csDir = Path.Combine(vd, "ClientSettings");
                            if (!Directory.Exists(csDir)) Directory.CreateDirectory(csDir);
                            string jf = Path.Combine(csDir, "ClientAppSettings.json");
                            ClearReadOnly(jf); File.WriteAllText(jf, jsonStr, new UTF8Encoding(false));
                            jCount++; wroteRealConfig = true;
                        }
                        catch { }
                    }
                    applied.Add(string.Format("Roblox: {0}x XML (Cap={1}) + {2}x JSON geschrieben!", xmlCount, rec.TargetFps, jCount));
                }
                catch (Exception ex) { applied.Add("Roblox-Fehler: " + ex.Message); }
            }
            // 3. MINECRAFT (options.txt)
            else if (game.ConfigType == "Minecraft" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    txt = Regex.Replace(txt, @"gfx_max_framerate:\d+", "gfx_max_framerate:" + rec.TargetFps);
                    txt = Regex.Replace(txt, @"gfx_vsync:\d+", "gfx_vsync:0");
                    txt = Regex.Replace(txt, @"maxFps:\d+", "maxFps:" + rec.TargetFps);
                    txt = Regex.Replace(txt, @"enableVsync:(?:true|false)", "enableVsync:false");
                    File.WriteAllText(game.ConfigPath, txt, Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add("Minecraft options.txt (" + rec.TargetFps + " FPS, VSync Aus) geschrieben!");
                }
                catch (Exception ex) { applied.Add("Minecraft-Fehler: " + ex.Message); }
            }
            // 4. UNREAL ENGINE (incl. Valorant all-UUID write + Delta Force dual-INI write!)
            else if (game.ConfigType == "Unreal" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    int writtenFiles = 0;
                    if (WriteUnrealIniSingle(game.ConfigPath, game, rec, lockReadOnly)) writtenFiles++;

                    // If Valorant, also update every other account UUID's GameUserSettings.ini!
                    if ((game.Name ?? "").IndexOf("valorant", StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        string valRoot = Path.Combine(localApp, @"VALORANT\Saved\Config");
                        foreach (string ini in FindAllFilesRecursiveBounded(valRoot, "GameUserSettings.ini", 4))
                            if (!string.Equals(ini, game.ConfigPath, StringComparison.OrdinalIgnoreCase) && WriteUnrealIniSingle(ini, game, rec, lockReadOnly)) writtenFiles++;
                    }
                    // If Delta Force, update sibling GameUserSettings.ini / UserSystemSettingHD.ini too!
                    string sibDir = Path.GetDirectoryName(game.ConfigPath);
                    foreach (string sibName in new string[] { "GameUserSettings.ini", "UserSystemSettingHD.ini" })
                    {
                        string sib = Path.Combine(sibDir, sibName);
                        if (File.Exists(sib) && !string.Equals(sib, game.ConfigPath, StringComparison.OrdinalIgnoreCase) && WriteUnrealIniSingle(sib, game, rec, lockReadOnly)) writtenFiles++;
                    }

                    if (writtenFiles > 0)
                    {
                        wroteRealConfig = true;
                        applied.Add(string.Format("Unreal Config ({0} Datei(en): {1} FPS, Grafikstufe {2}/3) geschrieben!", writtenFiles, rec.TargetFps, rec.UeQualityLevel));
                    }
                }
                catch (Exception ex) { applied.Add("Unreal-Fehler: " + ex.Message); }
            }
            // 5. SOURCE / CS2
            else if (game.ConfigType == "Source" && !string.IsNullOrEmpty(game.ConfigPath))
            {
                try
                {
                    string autoexec = Path.Combine(game.ConfigPath, "autoexec.cfg");
                    ClearReadOnly(autoexec);
                    List<string> cfgLines = File.Exists(autoexec) ? new List<string>(File.ReadAllLines(autoexec, Encoding.UTF8)) : new List<string>();
                    cfgLines.RemoveAll(delegate(string l) { return l.TrimStart().StartsWith("fps_max", StringComparison.OrdinalIgnoreCase); });
                    cfgLines.Add("fps_max " + rec.TargetFps);
                    File.WriteAllLines(autoexec, cfgLines.ToArray(), new UTF8Encoding(false));
                    wroteRealConfig = true;

                    int vcfgHits = 0;
                    string sp = GetSteamPath();
                    if (!string.IsNullOrEmpty(sp))
                    {
                        string ud = Path.Combine(sp, "userdata");
                        if (Directory.Exists(ud))
                        {
                            foreach (string uDir in Directory.GetDirectories(ud))
                            {
                                string vcfg = Path.Combine(uDir, @"730\local\cfg\cs2_machine_convars.vcfg");
                                if (File.Exists(vcfg))
                                {
                                    ClearReadOnly(vcfg);
                                    string t = File.ReadAllText(vcfg, Encoding.UTF8);
                                    if (Regex.IsMatch(t, "\"fps_max\"\\s+\"[^\"]*\""))
                                    {
                                        t = Regex.Replace(t, "\"fps_max\"\\s+\"[^\"]*\"", "\"fps_max\"\t\t\"" + rec.TargetFps + ".000000\"");
                                        File.WriteAllText(vcfg, t, Encoding.UTF8); vcfgHits++;
                                    }
                                }
                            }
                        }
                    }
                    applied.Add("CS2 autoexec.cfg" + (vcfgHits > 0 ? " + vcfg" : "") + " (fps_max " + rec.TargetFps + ") geschrieben!");
                }
                catch (Exception ex) { applied.Add("CS2-Fehler: " + ex.Message); }
            }
            // 6. ASSETTO CORSA EVO / ACC / GenericJson
            else if ((game.ConfigType == "ACEVO" || game.ConfigType == "ACC" || game.ConfigType == "GenericJson") && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string bak = game.ConfigPath + ".trueclose.bak";
                    if (!File.Exists(bak)) File.Copy(game.ConfigPath, bak, false);
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    txt = Regex.Replace(txt, "\"(frameRateLimit|fps_limit|fpsLimit|frame_rate_limit)\"\\s*:\\s*\\d+", "\"$1\": " + rec.TargetFps, RegexOptions.IgnoreCase);
                    txt = Regex.Replace(txt, "\"(resolutionScale|resolution_scale)\"\\s*:\\s*\\d+", "\"$1\": " + rec.ResolutionScalePct, RegexOptions.IgnoreCase);
                    txt = Regex.Replace(txt, "\"(shadowQuality|shadow_quality)\"\\s*:\\s*\\d+", "\"$1\": " + rec.UeQualityLevel, RegexOptions.IgnoreCase);
                    txt = Regex.Replace(txt, "\"(vSync|vsync|enable_vsync)\"\\s*:\\s*(?:true|1)", "\"$1\": false", RegexOptions.IgnoreCase);
                    File.WriteAllText(game.ConfigPath, txt, Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add(Path.GetFileName(game.ConfigPath) + " (" + rec.TargetFps + " FPS) geschrieben!");
                }
                catch (Exception ex) { applied.Add("JSON-Fehler: " + ex.Message); }
            }
            // 7. ASSETTO CORSA (video.ini)
            else if (game.ConfigType == "AssettoCorsa" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string bak = game.ConfigPath + ".trueclose.bak";
                    if (!File.Exists(bak)) File.Copy(game.ConfigPath, bak, false);
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    string capMs = (1000.0 / rec.TargetFps).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
                    txt = Regex.Replace(txt, @"FPS_CAP_MS\s*=.*", "FPS_CAP_MS=" + capMs);
                    txt = Regex.Replace(txt, @"VSYNC\s*=.*", "VSYNC=0");
                    int shadowSz = rec.UeQualityLevel == 3 ? 2048 : (rec.UeQualityLevel == 2 ? 1024 : 512);
                    txt = Regex.Replace(txt, @"SHADOW_MAP_SIZE\s*=.*", "SHADOW_MAP_SIZE=" + shadowSz);
                    File.WriteAllText(game.ConfigPath, txt, Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add("AC video.ini (FPS_CAP_MS=" + capMs + " ≈ " + rec.TargetFps + " FPS) geschrieben!");
                }
                catch (Exception ex) { applied.Add("AC-Fehler: " + ex.Message); }
            }
            // 8. BEAMNG.DRIVE (settings.json)
            else if (game.ConfigType == "BeamNG" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    if (Regex.IsMatch(txt, "\"FPSLimiter\"\\s*:\\s*\\d+"))
                        txt = Regex.Replace(txt, "\"FPSLimiter\"\\s*:\\s*\\d+", "\"FPSLimiter\":" + rec.TargetFps);
                    if (Regex.IsMatch(txt, "\"FPSLimiterEnabled\"\\s*:\\s*(?:true|false)"))
                        txt = Regex.Replace(txt, "\"FPSLimiterEnabled\"\\s*:\\s*(?:true|false)", "\"FPSLimiterEnabled\":true");
                    File.WriteAllText(game.ConfigPath, txt, Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add("BeamNG settings.json (FPSLimiter=" + rec.TargetFps + ") geschrieben!");
                }
                catch (Exception ex) { applied.Add("BeamNG-Fehler: " + ex.Message); }
            }
            // 9. ROCKET LEAGUE
            else if (game.ConfigType == "RocketLeague" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    txt = Regex.Replace(txt, @"MaxSmoothedFrameRate\s*=\s*[0-9\.]+", "MaxSmoothedFrameRate=" + rec.TargetFps + ".000000");
                    File.WriteAllText(game.ConfigPath, txt, Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add("Rocket League TASystemSettings.ini (" + rec.TargetFps + " FPS) geschrieben!");
                }
                catch (Exception ex) { applied.Add("RL-Fehler: " + ex.Message); }
            }
            // 10. ETS2 / ATS
            else if (game.ConfigType == "TruckSim" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    txt = Regex.Replace(txt, @"uset\s+r_vsync\s+""\d+""", "uset r_vsync \"0\"");
                    if (Regex.IsMatch(txt, @"uset\s+t_limit_fps\s+""\d+"""))
                        txt = Regex.Replace(txt, @"uset\s+t_limit_fps\s+""\d+""", "uset t_limit_fps \"" + rec.TargetFps + "\"");
                    File.WriteAllText(game.ConfigPath, txt, Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add("TruckSim config.cfg (limit_fps=" + rec.TargetFps + ") geschrieben!");
                }
                catch (Exception ex) { applied.Add("ETS2-Fehler: " + ex.Message); }
            }

            if (!wroteRealConfig)
                applied.Add("Keine Config-Datei gefunden — klicke „Config wählen“ oder übernehme Werte im Spiel.");

            DiagnosticsManager.Record("FPS-Tuner", game.Name + " (" + game.ConfigType + ") -> " + rec.TargetFps + " FPS | wrote=" + wroteRealConfig + " | " + string.Join("; ", applied.ToArray()));
            return string.Join("  •  ", applied.ToArray());
        }

        public static bool IsHighPerfGpuSet(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences", false))
                {
                    if (rk == null) return false;
                    string v = Convert.ToString(rk.GetValue(exePath)) ?? "";
                    return v.IndexOf("GpuPreference=2", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
        }

        public static void SetHighPerfGpu(string exePath, bool enable)
        {
            if (string.IsNullOrEmpty(exePath)) return;
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                {
                    if (rk == null) return;
                    if (enable) rk.SetValue(exePath, "GpuPreference=2;", RegistryValueKind.String);
                    else if (rk.GetValue(exePath) != null) rk.DeleteValue(exePath, false);
                }
            }
            catch { }
        }

        public static bool IsFullscreenOptDisabled(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return false;
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers", false))
                {
                    if (rk == null) return false;
                    string v = Convert.ToString(rk.GetValue(exePath)) ?? "";
                    return v.IndexOf("DISABLEDXMAXIMIZEDWINDOWEDMODE", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            catch { return false; }
        }

        public static void SetFullscreenOptDisabled(string exePath, bool disable)
        {
            if (string.IsNullOrEmpty(exePath)) return;
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\AppCompatFlags\Layers"))
                {
                    if (rk == null) return;
                    if (disable) rk.SetValue(exePath, "~ DISABLEDXMAXIMIZEDWINDOWEDMODE", RegistryValueKind.String);
                    else if (rk.GetValue(exePath) != null) rk.DeleteValue(exePath, false);
                }
            }
            catch { }
        }

        public static double EstimateInstallSizeGB(string dir)
        {
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return -1;
            long total = 0;
            int fileCount = 0;
            try
            {
                Stack<string> stack = new Stack<string>();
                stack.Push(dir);
                while (stack.Count > 0 && fileCount < 8000)
                {
                    string cur = stack.Pop();
                    try
                    {
                        foreach (string f in Directory.GetFiles(cur))
                        {
                            try { total += new FileInfo(f).Length; fileCount++; } catch { }
                        }
                        foreach (string sub in Directory.GetDirectories(cur)) stack.Push(sub);
                    }
                    catch { }
                }
            }
            catch { }
            return total > 0 ? (total / (1024.0 * 1024.0 * 1024.0)) : -1;
        }

    }

    class CpuMonitor
    {
        private ulong _prevIdle;
        private ulong _prevKernel;
        private ulong _prevUser;
        private bool _initialized;

        public int GetCpuPercent()
        {
            NativeMethods.FILETIME idleFt, kernelFt, userFt;
            if (!NativeMethods.GetSystemTimes(out idleFt, out kernelFt, out userFt)) return 0;
            ulong idle = NativeMethods.FileTimeToUInt64(idleFt);
            ulong kernel = NativeMethods.FileTimeToUInt64(kernelFt);
            ulong user = NativeMethods.FileTimeToUInt64(userFt);
            if (!_initialized) { _prevIdle = idle; _prevKernel = kernel; _prevUser = user; _initialized = true; return 0; }
            ulong idleDiff = idle - _prevIdle; ulong kernelDiff = kernel - _prevKernel; ulong userDiff = user - _prevUser;
            _prevIdle = idle; _prevKernel = kernel; _prevUser = user;
            ulong total = kernelDiff + userDiff;
            if (total == 0) return 0;
            double usage = (double)(total - idleDiff) * 100.0 / (double)total;
            return (int)Math.Round(Math.Max(0.0, Math.Min(100.0, usage)));
        }
    }

    static class Theme
    {
        public static readonly Color BgCanvas = Color.FromArgb(11, 14, 20);
        public static readonly Color SidebarBg = Color.FromArgb(15, 19, 28);
        public static readonly Color CardBg = Color.FromArgb(20, 26, 37);
        public static readonly Color CardBorder = Color.FromArgb(35, 45, 64);
        public static readonly Color InputBg = Color.FromArgb(14, 18, 26);

        public static readonly Color TextPrimary = Color.FromArgb(243, 246, 251);
        public static readonly Color TextSecondary = Color.FromArgb(148, 163, 184);
        public static readonly Color TextDim = Color.FromArgb(100, 116, 139);

        public static readonly Color AccentBlue = Color.FromArgb(59, 130, 246);
        public static readonly Color AccentCyan = Color.FromArgb(14, 165, 233);
        public static readonly Color AccentGreen = Color.FromArgb(16, 185, 129);
        public static readonly Color AccentRed = Color.FromArgb(239, 68, 68);
        public static readonly Color AccentAmber = Color.FromArgb(245, 158, 11);
        public static readonly Color AccentPurple = Color.FromArgb(139, 92, 246);

        public static readonly Font FontBrand = new Font("Segoe UI", 15.5f, FontStyle.Bold);
        public static readonly Font FontHeader = new Font("Segoe UI", 17.5f, FontStyle.Bold);
        public static readonly Font FontMetric = new Font("Segoe UI", 14.5f, FontStyle.Bold);
        public static readonly Font FontCardTitle = new Font("Segoe UI", 10f, FontStyle.Bold);
        public static readonly Font FontBold95 = new Font("Segoe UI", 9.5f, FontStyle.Bold);
        public static readonly Font FontReg95 = new Font("Segoe UI", 9.5f, FontStyle.Regular);
        public static readonly Font FontBold9 = new Font("Segoe UI", 9f, FontStyle.Bold);
        public static readonly Font FontReg9 = new Font("Segoe UI", 9f, FontStyle.Regular);
        public static readonly Font FontBold85 = new Font("Segoe UI", 8.5f, FontStyle.Bold);
        public static readonly Font FontReg85 = new Font("Segoe UI", 8.5f, FontStyle.Regular);
        public static readonly Font FontReg8 = new Font("Segoe UI", 8f, FontStyle.Regular);
        public static readonly Font FontBold75 = new Font("Segoe UI", 7.5f, FontStyle.Bold);
        public static readonly Font FontGlyph = new Font("Segoe UI Symbol", 11f, FontStyle.Regular);
        public static readonly Font FontMono95 = new Font("Consolas", 9.5f, FontStyle.Regular);
        public static readonly Font FontMono9 = new Font("Consolas", 9f, FontStyle.Regular);

        public static GraphicsPath CreateRoundedRect(Rectangle bounds, int radius)
        {
            GraphicsPath path = new GraphicsPath();
            int d = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
            if (d <= 0) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.X, bounds.Y, d, d, 180, 90);
            path.AddArc(bounds.Right - d, bounds.Y, d, d, 270, 90);
            path.AddArc(bounds.Right - d, bounds.Bottom - d, d, d, 0, 90);
            path.AddArc(bounds.X, bounds.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private static Bitmap _cachedMasterLogo;
        private static readonly string EmbeddedLogoBase64 =
            "iVBORw0KGgoAAAANSUhEUgAAAGAAAABgCAYAAADimHc4AABYrElEQVR42u39d7yd11nnDX/Xuuvu+/SqLlmyrGrLvcjdsWM7pMgpTi+EEEIgQMjMMCiGGVqY" +
            "AeaBMDBAOknsOHGNe5HlXiTbko56OdLpdfe7r/X+cR8pCSS0med9eT/Ps/XZ0tFuZ9/ruta1rvL7XRf8O71t375dbt++3RRC/G99ztatW83t27fLf6/XKf49" +
            "fqlt2+407rrrtuT0/zdcfHH3ikXLBwulwqBh2r060W1uxulp+aFQcYxtmjRb/qRWyXys4klDcCrvyJNf/cpXpvWZz9xm3HXXXQrQ/68AFn6v1povfvGLAmBo" +
            "aEhMTU2JZ555JtZac8W1N64//4ILPu1mchcJKZfZll2U0iBRiiiKCMKQKIwIo4g4ioiTmDiKiaKQMAwIw7CqtToupXjVEvzV3d/5xqund0R3d7deu3btGUHc" +
            "cccX9emv9P+vAhDbtm2Ta9eu/YnPe/rpp+HKK+k+5xzNXXdx5513Kiml1vqfvE7j9o988gtnrV7zW929fW6r1aLZbNFqtXQQBCoIfB0GIWEYEUYhURyTRDFx" +
            "EqOUIkmUUCqRGoQQAtM0UUkcqyj64562zH/55je/2fxn12T7drFtQSF+2gu6u7v1/6ndJP73zcU243vf+17yzyzqP7DLS9yJCddavXlzQWo7s2zp4vzw8VP5" +
            "aqvSu3H95l/vHRi8aHZ2jiRWcSbjSCGEQAihkoQojtLFDwKCICCKovQexyRxTBzH6fNhoMMw1HEcKyGE6boZhI73xVHwez2dPdOWY05bjuvP12ZqXX19fhG8" +
            "P/mTP/H+tdd+1113Jf8/E8D27dvNO+64IwbsD3z8F29sb29fZ9tObxQnWd9vmQcPHz61YsWKnnw+n1WJagddVIqChLZYKcuy7ELg+/bI6IiZJDFr166jWCwy" +
            "MzOTIKQs5HNCK8V8pUK1WqHZaNBsNgl8jziKiZMErTVnhC8EhmFgGAZSpneAKI50HEXKdl1DCoHXamJISbFU1pZteWgdmIbR0pqKZRmhUmraMsx6FAWVyfHx" +
            "qYElS/pNw8IwjUbLa01qpfb3etUf/vUDD7T+d8+Wf6sAxJ133ilvu+225NJrbrjyqiuv/bOBRYs2ZHJZhAalNVEUMzY2zqHDh5BC0tnZgUaRJIokTgiCkKnJ" +
            "SaanJ+nv62P5ipU6CENVq9WEVkoGQcDY6CmSOMaxbSzHJuNmcNwMlmmCELCw+HGSEIUhQeDj+T6e5+F7PmEQEMUxtuNgmAYIqSzT1JZliUa9JluNJoVikXyp" +
            "jGWZqeCEBCFo1GuYUrJkyVKyhUL6vZMY3w9oNmqEvnfIRH/+h/fffW+6jtsF3KH+bxfA9u3b5e/8zu8orTUf/uRn/sN5W87/r242KyYnJ5NMNqtty0GgUEpj" +
            "WhYtz+OF559jZGREZLNZtNJCqYSZmVlhmSbnbtlCPp8Xp06N0Go2cGybYrFER0c7pWIRJ5NBCEmSJGfMTRiGPzI9SYxKFEqpdCecFkqcEEUhnufhtZq0munu" +
            "8X0f0OTyRbRWem52Gq0UuXxBSynQWhBHse7q6dFnrV6NkAZBEBDHEWEQ4vse9Xodx3HNjOsQBa0/vmTLPb95xx2of4tJEv9Gm5f77G/+57+56OKL31OpVNXs" +
            "7DymachcLofjukRRRJIooiggihVuNsPUxATHjhxBqQSBQBoSy7YZGRkhDgPOWXsOy1esoLenF2maNJstavU69XqNVqtFFEYkSqGSZOGwTYjj9PBN4vTnZOE5" +
            "lSgSnSqjlAJDptqttcJrtZifm2N6agLTsiiWywidvkcIsCybRUuWUSq3UatWEBJAEicJSZJQrVZp1KpopZRhmrpQLBpJ6D9O2Lj9sccem/rXCkH8qxc/m+37" +
            "j1/Yfu95W84/f2R0LPY8z8jnsqLWaPDCCy9y4sRxojBAa5BSotBIIRkcGGTF8uWUy2VaXou5uVlsy+KslStYe/Ya2tvbCaOYSqVKpVaj1fIIw4hEJalWK41S" +
            "ijhJiOMoXfw4Jo5/tOinFymKI/wFUxSFISpRQHo+WLaFlJIoCmnUa9TrDYQQZLNZbMtGKUV1fo6pyTFQ6c5SWmPIVGGKpTKltnaCKCKOI5QiLpRKpok6HM7O" +
            "3vLU808d3Lp1q7ljx474/5gATi/+ynPOW/GRj3z40XPWr19+amw8isPIymVcjgyf4v4Hf4hXq9LeVkRKiZAGhiFTN1BpmvU6U9MTOLbLJZdcwuZzN7Ny5Sra" +
            "i4Uz5kXK9PVhHNNoNJmbn2dyapqp6WlmZ+eYr8zTqDcIA584jFBJjNQKQwgMw8S2LTLZLJlslmwuj5PJYNoOSaIJggDf9wnDEKVjlNIorYijGN9rUa1UmJ4Y" +
            "JwwDsrkctmMvCCAhSRQCkAiiMCSbydC7aDHasAijEBWruFgsmY4tZ5rzszfu2PH4q/9SIYh/6eKfc94lK26//fYn1q3fsGR0bCyWQpiW5fD0K7t46okn6CoX" +
            "6OnuXLDHyYLGJggBUpr4vk9fTxebNm2mf2AA0zQByDo2ne1t5HNZ6o0mh48d4429Qxw8cozxiUka9QZBGKK1QgiBFAJDCkxAKoWhE4RK0CohUSo1U1qDEFiW" +
            "ST6Xp629g/bOTrLFMqZt4/k+1WqFVstDJTFaA0qTJDH1eoUwCDAtiySJQWlM08SQ8oxA6tUqxAmDy5Zj5AtEXoCK4yRXKBq2JeYrM6M3vPDCC6/8S8yR+Jcc" +
            "uB0di/p+5Qu/8fzac9YtHRufSBzHMRzX5b6dL7Nz53P0dbTT1VlCJiFJGGJIQRyGKJVufdsy2bBhA4sXLzljPmzbobu7i+6Odubn5njhlVd5+bXdnBwdww8j" +
            "TNvFyuaw3AyG46INE6USVBwjoggZBcjAx4wiMsQ4aCw0VuqNEmqNH8d4YYQXp+eH7Ti0t3fQ2ddHttxGKwiYm53Fb3lorVKh2RZRGFKtzKVRoZQY0sCQgiQK" +
            "EVrjSkmtWkMnCcuXLodCgabnkURhks3ljWzGno+aza0PPf7Qnn9OCP+UAMR2rcUdQmT+wxf/YMe5559/3vj4ROw4tulkc9yz81VefXOI3mUrWPq266k++yzJ" +
            "4SFc16JVbwACoRKazRaXXHIxbW1llNJks1lc16WtrY1Go87zL7zEy7t2U63VsTNZ3FIHRr6AMiyiMCBoNgmbTVSSIEwTw7IwTAMjDpG1eawopIwipyFOYoIk" +
            "IlIaISBjmuQdG8e0UAjqSUQ1CAmTmGwuT1dfP7nOTppBQHV+fuH8iNOdBtTm5ygU8gRBQKISMqZFHEesMG3e3beIu4aPMtZs0DcwSFAs0Gx5BFGYFAslw7bM" +
            "k0FYv/jxxx8fg+3yZ7mo4mcu/vbtxh133BF/9gu/fc9FF1/6tonxidiybDNXyPODna+we/9RBjZtYd0Hb6U5M8+Jr32LnFfBazXo6uzi6isux5TQbDSYnJxk" +
            "dnaWKAyRCPr7+zg1Ps4LL79Ks+WRK7djlTtRtksYhATVGlEUY5cKZJcsorBiOdmBfrJdnbi5LMo0aby5j4mv/C06aPLxrj6u6O4h0THNMGa65THSrHOsVuFo" +
            "vcpM4GMakvasS95xCYVgJvCp+j6W49I9MEho28zNzJDPZMjksuSyObK5PKZlEdTrjJ04Rq3ZIGfblGPFZ9esZVVXJ7///PMMVefp6x/Ay+dptFqEUZgUyx2G" +
            "MHjZEtEVDz9ciOGnB2vin8pGfuBjn/7trVdffcfsXCWSUljlcomHX3qdF3bvY/F5F7Px59+FP1Ph4LcfINOaoTIzzdmrV3HTlZdRrVSIwpCMbWHYJmiwSTg5" +
            "Ocd9T+zk2NAbFEol7K4BYtOiOTtHUKuR6e2h64Lz6Tp3M9mebqIopjE2jjcySjg5RTRfIW400XPT5IImdhwhvSZdlklRQLth02O7LMlkWFYskLEcZvwWr4yP" +
            "8+zkGCOtJiXXpq+QJ5EGJ32Pac9j41mrWLFhE3UliPyAMAzwfJ8w8LENkw7XYebEMUamp2jP5Sj6AR9Zu47VnV38zjM7OFqv0r1kCTXTWhBCFJfau0wpk7/b" +
            "8fhDH/tZh7L4WYfuW972zmsuvuzKx4U04iiMjM6ONrHrwBEefeYFutduYvOvfoKwWuPonQ+TUy3mag0uumALbzl3HWPDJ7BMA9MAlSToJEIAR6sBz+w7ycjh" +
            "/YigjnZcmpUKKozoPO88Bq+7Cquvl2BimvreIRrHh/HGxnCkJK5XSFo1igOL0HFEY3KMW7ZcRMmy+O5zj9OZyVEWkv3VCjkp6DRMojBk0HFYmcuzudTF4mye" +
            "qaDFIyMneG56Asc06MpnqSIAzYqePtylK5kSgigMMKXAAOIoRgUBy/IF3LlZdp86TtZxseot3nX22Wzo7uaLO57maNCibclS5oOIIAyIlY7bOjvNjC1uf/yh" +
            "B/7+p50Hxj8UyNDQPr127V35DVsueci03ba52Xly2Yw8NTHNo088RW9vP2s+/D4iNEe+dS8F7dOINde+7Wbeesn5TA2fJJexefm113jwkcepNppYmTwvTQfc" +
            "/8wrzBzZi2WC74fU5+bpuugC1n3mU/ResIXK0BHGf/Ag0488jJyeJp4eRbcqdC9bjmFI/MoM2bZ2LCmIKrPcungpqyyLJ08ep9NyyZoWw1HIQK7AmvY2hrwm" +
            "c0nCfBjww4lTvD43jSslNy9exo19S2iGIbunpzCUJmOYjM3OEU9OM5gvgGkwOznO2ImjZKWg3N5GrVrnrO4eLm1r5/WxUXTOZc/ICIO5LFcPDvDI2DgTtRqF" +
            "Ugk/jEi0IlZKW5Z91XkbL/zq3Xd/p/kPld74h9Wj4eGPqEuvuf62jq7+j05PTsZSCiMIIx576mkKWZf29hKBFzD5/KtkgjqVVsi1t97MDVvWM3bkOFnX4onn" +
            "XuTO79/H6MgYh48e49U3hxgen8Lya5iOTWN6lvzKVZz7+V+l89zNTD71LMe//h3UyRGozkDUpNjThxACvzqPQIBWRH6LJAzQgQdRxDsGB+k3TR48cZxASGbD" +
            "kEhAwbJoRDFjXkCX7bA4V+BkHNEyJFN+iwdPnaAZhtw8sIRb+5cwVq9xoFqh6Dj4OqEyNcHw8HFOjo5Qr9VpzUzT52bIlstMV6v0lMusy+V5bXIU5djsmRhn" +
            "stFiPFHMtJqEYUCh1E4QRiJO4sRxMnmt44njRw++kK7xsPqpAli6dKkcHh5WG8678KNSWhf6vqelkHLowAFmpybp7moniUKi8THcJKJSq3PuRRdy/YXnMnL4" +
            "GPmszUNPPsNd37uf8pp1rH7r27H8AEeCY0AYKbyWz5qPfZg177+NyRd3Mfros3hHjiDqM5R7e7Bch9bcDLHvo+MQFUfEXouw1Uh98SQGlYCADaZL1Gzx1Nw0" +
            "oRD4WmEAjShiLowwEFhCMBdH1JOYATdDn5vhZORT931Ozc9TjyM+tGotZxVKvDA5RowG2yQEelyXd/cO4Cew7+Qwy/MFzFKZY3OzdBaKtAvBvrlZtONyyGvS" +
            "ShKkZdJoeeQKBQzLBrQypCkMKeaHjx++e3jpUsmPCeCn1krDIMrFcSxOh/uV+Xly2QxREBIHIYaERmWO5YsGuHrjWk7s2YelYx567EnuvvsBOtdvYOMvf5LG" +
            "+Cm8qVG0SgibLey+Xi77739AafEgu3779zn1ne+x/C1bWfHxDxHbeapjpwiqFaQ0iAOPsFlHyDQ7KYVALOxfpTVSmnxl5AT//cRhtGmSoDHSsgFywY2UQlBN" +
            "EubjBEtKgiThcLOBGyX84uJV/PyaDXxn/BS/tOsFEPC/LrqCNW6BOT8g0ZrJIOJgtcavrTqHzZ297BraizkzDW6GnbMz1IsluoplJlutNO5QCmGYOK4LOnW5" +
            "pZBCGoaIk6QEwI7un/CEfkIAO7rTJ03T6IrimEQpoZRCGhJDSoQQCK1pNZpkszkuu+BcTh45jEwCnn35Ze7+/gOU1qzhvF/7FCP3PczcK69h5bIQRxhSsvSW" +
            "G5l69nkO/PH/wGpVcOyEE489xaLLtlA+7zyiMKJVnUNIkd5NE611WvFayIAmKkEIQSJgTmtm0MRCpHknrYlVQhgnxEmSCkpITDQmMB0GtJKITdk8t6xfy32j" +
            "x4hNA882+ZNjB/i74aO8Y9EyXGHS1GCbFi/Vq3zr6CE+d/ZGlpU7ee3gEG6zhmca7G80cLu60WjqUYxh2ximyWkggTQMQCClwLbtvBCC7dvX6p99CHd1GQwP" +
            "q/7BpdcZpr1ZIJQ0pJydm0UIjWkaaKDVarF+/Tosy0JFIaNT09x1/8Pkehdzzqc/wam77yeYrdJ97VVUD59ASo0hYf7V16jv3YttG5R6B4i8Jt7MPPbgYno3" +
            "n8PYE09jGzJNK8QJUghs1yGXz9PZ28fA4qUsWrqMxUuWMT8zjVAax7YQwPnnrGOwo4POXIGC42As7AStIuIkQUqwDQPCkF9dvZ5mGPC/Dg8R2xYrCnnmtWZX" +
            "rcKO+WmUYaQRcBTy3p5B5oOAF6fH+YVVa9hVr3JoepLu3l5qUUQrTrBsh3qjjmXbIAS+71MoFHHcDL7vadfNSN9vvDZ2avjOp5/ukjB0RgjmTxzCwA7AsMxg" +
            "ZnqSjs4uYpUgDQOlNHEUYVoWXqvJiaNH6OzsRKIJwxARtOgY7GPi/oepvfICzpIV9Fx2EbJYYPy730WGDdyMSywh8lrUxkYQUmLhM/ytb5Pt68U0TSLfxzRN" +
            "svkitmMjhaCjq5u29g7q1Xka1SrVMCQKAxzLwJQGfhAwPj2FJQyylsWSri46czlGZ6dB2YShTzPwCaMY1zB5cPQkM36LqmlgGQYnvRaVKCZr2xRMk0oYYScJ" +
            "HxpYxg29A/z2ntfYG3iI4wfoMy1OZlxyHR0Ex49jOw7NKI0bHMdB6zRra5qpbjuuq8PAIw7ChbLtXT/hBZk/7QwolsqZMJ5jcnqSgcHFqCRNCRumhe959Pf3" +
            "YhqSMAhQWlPIZugdGGB+/5tk3AzC0ISTI+z5wz9h5S9/kvyaNdRffh6RLZBtL9KYnSRKQtACaRqomQnmR4axbItSdw+2ZaGShCSOiKOQiVPDHD84RNDyiKOQ" +
            "bNbFsmxyhoElJE0hGZuaptZsYpsGtmGQcxxsAabW5CyLNtsmDiMqrSZPVqdxpYkhTYIkwUfjCEGf6xIqRagUazM5zuvs4T/teZVDcYAyTd4IfKw4YeWW8/CT" +
            "hDhRWKR5L8dxabZaOI6LBmzbwrEtmo1YNBt1ym3l0sLy/uwzoHvhDLAso6tcbqMyMyPQmmwmQxC0kFISRxFbtlyAaTs0m40zBZK2xSuI4xhpWyRxBCqE2TEO" +
            "/94f0Tx8EOk6BL6H12ohswVErojMlcDOg+mQa++grasHw7JJlCL0m7TqNaqVCrVqhSSKsWwb23Vx7QyJ0rSbFj22g0oSMrZNzrFTE6YVjVaDSrNOw/cIggAV" +
            "J9gaBlyXgUyWDJBDURRQEIKcFNSDkPkgIGMYDAc+v/7mSxxOIhJpEiaKrGmS2BaD7e34XoAwDJIkIgojOjq7U1BAEiMNA8d2cCybuelJoREYhlWWUgCof3YH" +
            "hEHkWLZNxs0yMzlBR0cnczPTVObmWLd+PUoLhNBU5mdZumQ5RyZnOb5vD1ahRKvVIg5jDNtBxxGu0SROILZccDLEmRxGvojI5RGmidRgJAnSa1GpzqGDmNhv" +
            "kvgtZBynRRKtQCWoOCGTzWE7DpWpSc5etZqS4/DS+Cid+QLCzdBs1bGlRBoGptZEzSa+lCghyAuBpWGJ5ZB1rLSypjWBSvC0poqmLqCpFKE0IJMhDNIMKHFE" +
            "KxC0Z3Mc3rmTjqXLcTIZvGoFrRVxHNPe0cXMzBRuJoObyTAxMU4YhhTbOknixP1pwJGfEMBCdR/TMtvDKMG0LdFs1Onu7iUOY8ptJRYvWcrMzCzZTI5GtUIr" +
            "0QwdOEwUeJimSexkWf6xbUz+4PuEtXlWrj2Hj95+Gx2FLIlpk8nnEI6DyDhI0wClUXFMVG+hwpAwCAiDAAN4/Pld3Pvd7+AaRuqfG1DqHkD5DXo6u+jq6sUV" +
            "goGuHjJxTE8ux4jfItapSdG1Kh//0Ic565KL8ZoNXMvAlQYFLchpgRASrTWh79EKQ+pCM+P7+FIQRyEP3Xs/z+3aRd4y+dWlq3hs7BSzzSY1ocmMjdJ/1hr2" +
            "TI5jGCZRHOE6LqZlg9a0vIBKdR7DMEFrLNMsP/jgg85NN90ULHjT+qekIrTYrpGT36t8RindXa/VNFqL9s5OpqYm2bBxI6ZlEy+Yg7nKPKM1n4nJKdxymerk" +
            "JOt+43MYpsnUjmewXZuTJ0eomjkuW3cWa/u7kHFMyZAUlSaXaArSpOhkKJdKlIpFShmXJd2dOEKzbMlimtk29u7ahWsaGE6GxavXUp0YpZTJ4OTy1AKPZrOJ" +
            "16xzflc3tVaLOFE48xU+fNu7eednfwmno522tjaymQz5QoFssYCZz6Jdm4YhmXMsalmX2Vhhd3cRasXehx/l0R1PY9guQRxzabHM2/uX8P2TR+nK5qmGAd2m" +
            "wVwSY0iJThKUTmsOURRhuy5eq4VKYp3J5YRhGN6xwwf+YmhoKPzxdIT5k4k5oU98+EOOEHYpTqKFMqGgXqvS3dPF4OBi5isVLNuiXC7z6muvMRfOYnf20Jyb" +
            "Y+Cmt5Lr7ebN3/ovdAwM0JifxTFCnvrhg+R7u3nPplU88PhO7n3wYdo6OjFyJZyObkQmhzIMdBgSzU1jCcXnPn47S0s5brv5GqaCgFe/9106chaTxw7j2A6l" +
            "Qol6EGBEEWXXTaPR2WkcaVBuNtn2trfx9l/9JSa8JuHEFF/+T9tpzc1RNG1yEmwhSLRixvcZC0PGK/NcdvONrL3kUuIXX+PxRx5GGyamgKXFAn8zfIQ/Wnse" +
            "Hx5czp0Tw/SW2jg4ehLlZuhdtJThU8OIRGE7NmFo02g0FsqZiVBKIaRRsNvaCkBj+/bt4o477vhHO0AA9PWty0pH/GocxbmTp4Z1qVQUYRSxcuUqurp6SFRC" +
            "qVhkdHyS10+M4rZ3pvVVJ8t5n/9lDv/114hHTqQ4nnwRv9XEVBH7jw7TvnEj775kE4dHJjh87Dh2oYQfQ0s4NLRFmIAyHGpTUxw+cZJzt2wmHzTZdN4mjnuK" +
            "YHYa1xSEXov52VnGJ0aZmJ6i3qjjICiYJuUg5PqLL+Q9X/yPTIQhTsvja791Byf2DtElwPA8wnqLmucx6XlU45CpuTlWbjmXt370oxT2HOI73/0WoyrGcBz6" +
            "Mxm00swnCSdrc/zSmvW8PDFKXSUY0sBuNHDb20mkIAx8hDAwLZNWs4kQgmazTjZXEKZlaa3C/3n04MHKjh07/rEJ2r59u9yxY4def+GGdsuwf31iYsIyLYNS" +
            "uSzCIOCyy7emfrtpks3nefipZynd8nNILZjZt5e1P/8xkpbH+BM7QUiCWpU4aKEBaRoktSp7Tk6wYvMm3nvlxRwcn+XUdJWLP3Q717/rWm66/kKuvOJcLr1y" +
            "C02nwJ6ndnJydo6Lt2ymFNRZt+Ecnn3lTUb270OpmCQMEUqnh7OKIYmZn5tlsKeXX/j9O6iYBi6ab/zO7/PSE0/w3osv4fbbtnHJeVu49PLLuXzpMjZkMuw6" +
            "cpjB9Wfz7s//Btl9R7jrq/+LXbV57EyWRAtaSUI1DCgqhRUndNoOF3b184OTx1iVzfOuwSXsmZ4g291DrV5Ha4Vp2/i+B9JACCGiKKJUbjcL+cJXDu3fO7l9" +
            "+3axY8cO/RNu6B13LNikULgt3zcbjTobN25ienKK/oFByuU2bNuis7OD48eG8RYvo23pUiqHj5Bftpy2jedw5Nv3sPoTH2fT7/42uXMvJDScNJeTKNyMizpx" +
            "mP/2pb/g+GyVz33iffR1d7L/tTepOzmKccJlJZfNjs1H33U1a29+K6+/9Bp/e8/DxG6e5VmLT3/0g+R6BtBaYNk20ki9nYxlQ5LQ39HFL//uF6Gnm4xhcN9f" +
            "/E92PPQwt5x7Pjd//KM456wle8lFZDvaaZ+Z56Whfdjd3bz1Fz+NPnKSb/71X/PS/AyZTI4YgSklZhJxvuPypY0X8btrzuXe4aMsKpQ5v62T47UqdibDxdkc" +
            "0vfJ5nIopUmSBNfNUK9VKZbbiKNQ+4FPEkWZf4RE/tEOuFLs2LFDX3nTzUuPHDr06b7+fjKZjBgfG+PCiy7GdV2kgEzG5cGnX6Dw1hvxjp1iZvcuVn74gzRH" +
            "x5l96mm8SpXy6lWs+9C7CCKovvkmUpCCoPI5lpSy3PvIU2y95AIuOH8jjzz2IrE0iXt7qU/O0+mamE2f1VvO4eBUkz1P7+ClN/Yx1Qi4/qKNdPb08fIru5Ba" +
            "IwUYQmIkCksa/NoX/zNLz9/E9//yb/jWn/wPdu/YydXLV3D7536VOdfGR9A4eJTs86/wwthxnhod5abf/A3MUPE3//X38Pq7MDHwwwAlJUrFvLOjn9+99Drm" +
            "44C/OzrEHt+jKA0u7+7lkfER8pbNpYsXsW9yGjraqdRqC8V9m1ajgWU5ZLI5Ffqe7OrqvvvQgb1Huru75dDQkP5p2VCxZ9eb0jBNunt69cjIKbq6usll81Tm" +
            "K4Bg5NQYc/kiua5OZl59lVz/AN0b1zH55DPYpsbb/zqv/96XeOGLX8I/cQwVx5i2RTabZXpqmiuu2sqagQ5++3f/iHZH8ivvv4k3H97ByaMneEM4HJ+p4UrF" +
            "4sDj45/YRvHs9ZzYv5+/++u/5RsPP8t1V5zP+977brwwBmEBAi+I+MSvfJZzr7qch/7um/ztH/93jrzxBptzJd7/y5+h1tdBkHHwqnXEK29y2K/z/dde47rP" +
            "/TJOqY1v/vF/I1zUy3VXX8voxDhZxyVrWSTAvEr4g5d38msvPs3zrTpYFjumRlnS3s7ZhSK7pqdIhGS1ZZORBtYCuAshyReKNBs1TNtBSoOTJ4eNf6ogYwwP" +
            "D6u16zdeumz5yttq1WoyNzcne3t7yeVyeJ5PNpfltdf30ThrNTIWjD36CINvvQEz4zL58BP0rFiBISGuTBEMD9M4dgwpodjWTtjyaHktiuV2PvHRD/L8zmd5" +
            "afcQt1x9GQXX5L47H6L/gvXUhM1ikeAagg5DYq1dw4FjM7RZBq+89ArlJcu59apLqDea7N87RBwEfPCjH2LbB2/jxXt/yJf/6++xolRko5nlo7/8GcwtG2iF" +
            "ETqJ8Z58Dkdo/uK+e1j3/vfStWET9335LznVqvCRz/0Gbz77PHsPHkQ4Nm2ug5cojrYaHPSbtEyLXsdldaHIyWaTVdk8fW6GxyZGWZIvsjyfY1+jReja+J6H" +
            "kAJpGHitJgKhim3tslTIvXzi2JEXu7q6jNNFmdMCEBdccIEIw9BedtY539JC9FQq87QaTTEwuIgwCIniCNuxeWX/YXIXXcL860M0Rk+x7Pb3MP7kMwSH9+NX" +
            "ZlBhQBL4SCEARSaXwzJN4iTG931K5TKb16/lsosv5IH7H+TAkePcesOVjI9N8OqOVznrmosZnvNYmTGwtWJle5F41XIODNfJ5zI8++QzLF67lrduvZix8XE2" +
            "bNzIp3/lU+x/7iX+6Av/idWZDOdog3d9/GN0ve16mp6HMC0O3f8wS5Xia/ffi1i7hk1vexv3ff3rvHloiI//5hfw/IgDr77CsZFTZLNZLEMihKSuFMIwiLRG" +
            "C8HJIKCWJOgg4IaeRTw9OYowDDa1ldlfrRIVC9TrdQRg2Q5eo4kUAqVBGtba6666/Kv33nuv/xM74HSx+MKt199RKLW/a3pqKlEqMZI4oa29nZbnYZoGvh9w" +
            "YK6G27+EqReeIzM4QNelFzJ2970YKiAJWqggAKHRWqGBYrmcJtXCgDCKMGyX88/dhGuZrN+wnm9/8++RtkNbqcT+Xa8zM1PHXr+WqdFZ1nUXkGHEhsXdNAd6" +
            "ODSrcAzNS088wzmb1nHF+Zu4dOvFzB87wR/++n9kiYILMbj0ne9k5SfeR6VRx8rmePmeBxg4OcHDzz/LE9OTbLrsMk6dOskDD93Pxz//BXxMnNBn7/M7Ga9W" +
            "sW0HYRi4lkk9ilCkOKOWTpF3eUNS9Tyu6e5n1muy329xTq5ANfSYLhTwPA+lFaZpEQYBWmsBSpm221ZvBW2nThy5f9u2bcbQ0JA2tm/fLr/85S+ra2982/q2" +
            "ju6vV2o1hNCyVq0I27bJZHN4fotsNkOlVufY+BQiiKkdP8LAtVcjTZPpp3fQvXQxtusQ1KoIIdBJgpPNYNk2cRjgeS0sx2VqeoZKJFmzcin5XJa1a8/m7u/d" +
            "Q6w19bkpdNNnvhGSXbqUyqlx1i/rI2r6nLeqj3nHZjzIENdnefWpZ7hi68WUk4gvfvbzdPohN+QKnHX5FWz8wi8x06iSyRfY8cOHyO4/wpHXd/HD6iwNU2Jo" +
            "zSu7XuX2z/wyVqkT4XmMPfEoT77+GnYmR6hJiR4iBRcHSYIhBQrNsmyOlbkCE80mZxULDGazPD0zRda2mPY8WsXSGZaOaVponRAEPrbjyjDwk0w2d/6mdZt2" +
            "3HPP945v27bNME6fyJsuuPhPTdvdWJ2fV47jGONjo5RKZQzTIoojcrkcEzPzTIyPI4XErzdYtu3tzO0Zor5nN8HcJFGzgVYpkFUrRb5QREiB77WIozRLaAjB" +
            "0L4hwlwHa5cN0tvVTm9fLw/ecy86jjBdB1859G7eQGtmnla9ytnLB0gaAReuXcShWpMKOeqTowy/vpeXn3gCJqa4qbeXjiXLuOT3/gNzQZNMLs9zjz3B0Zde" +
            "Y4Pt8MyBfYygafg+R8dOcfsvfJLus84mqNWJdj7LVx++n9jNYBoWiRAooXFNE0MKWnGcnp0a/DjhZKuBrxRdhsnF3T08NnaKMOMyicbJ5UkMA89rIQ0DIQxa" +
            "rQZuNo9KIi2kIRFiyakTR762b2ibkHfddVfy8z//85bS4pJ6raYBmWLtY7LZLEEYoFVqTuYq89huFqVB5LOYHe3UDh/GyWRSYkMYoFmgDAmBnc1h53I42Rxa" +
            "J+gkQRomWVPzw+/fxZMn5/DDkHPWnc3aTZsJgwgda5KgCcUcKldi19ExXtxzmHIxizlT51eu2cBAV5nyms0MnRrl6JFhLly0FJUvcslv/zqzJLi5HK+9+BKv" +
            "Pb2TLsOiaGVASByl0GHA+RdcwODa9czOzNJ74AB//8j9VC2LjGmhhCDROk1vu86Z6tppGpS3gHfNOTaHalWyQtBmWkQaXDeDHwSpCRNpsGtaxkKaQSGEkL7X" +
            "wvPDzR/80IfKcIeSAMfHxwe11gOB7wshhIyiiDR/keb/T2PzvVYLw7aI/BaZni6iICAYH6dz5Vn0rNmAYbs/wdnq7B9ACgO/1aTY1pHSSaOQnrPW0tvVyfe+" +
            "+fc8H7kEzSbXXXct+WIZJQxUYjI/Poa5chEqU+KZ1w/y6t7DFHMZeloev37TFqxWi/6BZSxZvJxTfsJVX/hVWl0FXNvmwN4D7HjwUUpasKHUSW12Fq/Rot20" +
            "aGtr46pbbmF8ZpaNJ0f5zvfuRDk2l3f2kACxSmjPZYi1JlaK5W1tSARag0BgCMGm9nbObW9nNgmp+BGDbo5WGGAZFlES41hWWg/WGsMwUjaVUgghhFaJBl2e" +
            "mmqsPBMHuGZumWGYZhiFCiDwvdSOa1KItoAgCAl8H8NyiH2fzMAA4XyFZG6WqaE3mDmyHx1HCARaKxw3gzQMGnOztKpV4igiVywhhUSaFnYhT74xy/e++i32" +
            "GGVW9nfxyU99grhRw20rcmDHPiLlUdi0lsDMcf8zr3DgyHEyjsMKW/CF915DUpunUq3z/s9/GuesxVhIRoZP8uBd38cNIzaXOyl5Hs89+wyL28qMNZt89HO/" +
            "iujuYcPkLPfc+V32+g3aMxlsIy1vtmcyGEJQ8VrMt1pYGgq2nULeFzJmB+p1XpydZSKKmAwClmTztIIQ0zBIEpWaWsNEwwK0PeVIpEIRiZCSQEc/EoAwjaVK" +
            "g1JKaVIyg2kYacEiTlLbFwQkcYQwJHEYku/rI56vouIIkoSo1SBRCUpoVJLg5HJopfDqdaRh0KxXQGvaBgaRuSJJq0Gpq4vWq89y97fv5mBosLy3nY997APU" +
            "9r1Oqb/A8z/cTZQ1yKxehRIW3334GY4Mj+IYBpuW9/Ked1zHez6wjeUXrcdAMzs9w/e/8V2k77MmW2Klm+GpJx+lu6ONF6cmec8vfQp70WI6T47y+A/u5jvj" +
            "J+gvlmkqTcGyWF0qIQzJbMvDFBIvjgiThKJtp54QoJWmEYXEC8Wc6dBjcT5HEsfpQa0VhgTbspBCYggj5UIohSGNM1GYipMlZwSgUb1xnPK6tNYLB6aZcq4W" +
            "HguCAKU0QghUFGMViwSVCpliG52r15Ft70THSWrttCbjZtFx6gHESYTtpHVc3BzakJhCkkQRTrHE9HNP8J1v/4ADU3WWD3Zz2y3XMv300+T6cjx9107irhJO" +
            "3wB+EPHdBx9nem6WOIq5/JLNXHnT5URhTOC1+O7XvkVrfp4BN8PGfI4fPng/XaUCT42OcMkH3kvXhvXUDx3mse9+h68dGqKcz5FojWs5CARF08JegLQrpfGj" +
            "lPZUstMiC0CsFT22w/lt7Qxkc8wGHu22A0ohhAQhQQtMy8I0TOTp6FhrDEMi5AK2KVG9PxKAoiuKUqa5Upo4jhFigZimEjTpYwBCGiShj8y4xNUaQWWW2RNH" +
            "8FtNsO2FLwFxHFOvzONmcxTLHQs15Dp+ZY7G8LG0eham8UimVODUyzu4854fcujUBBefu4YbNq7h1IMPk+3M8dzfP0otV8Qtlmm1mnz73kcJWq3UNqu0XPm1" +
            "v/k68+MTdFgma5oxTzz8EHkJTxw+Sv9bb2D19ddw8sBhnrn7br63700K+SyWlMRoHMPgQLPBuO/R8H1MIejIZii6DnO+T6iSVJuBzMLOOFirMR2FVMIYR0li" +
            "pZBCp3imBbKfMAykme4ArRWGNEnrwhrLsnrOFGTq9Ya03NyPWIZKgUjtf7IgFCVSoJGOYwwSJh96BFWvIR2TxMmhbTdNDXsNpFJMjg6jlUZaJkKaxFFEtq2D" +
            "js4uhNbY2SynDh1AoEEY5Eslht94hScsiSO2cvkF5zA/X+W1nTvJlNrYfc9DXHzhBhwF4xMTfO++H/LW665CZyy+8jffYPjgIbpsi6VezLMvvUzTaxDHMcZl" +
            "F7LhbTdz/OgJdj38CI+88QaFQgHbECAgUopFhTzVJAalmAsCxr0mtmWRoHljZgYBOFKQ04piorGFIJIKpOSg36QxeZJI6NT+i7TUaVg2MgwwDIk00nNRLkTX" +
            "AoHvt6wzAsjmsqVWEKX0zgUBSEOSLPBvlYpRhglSosMAKTWNN3YhLIsLr72Z0lXXEazswcjb7Puzv2biwXvJ5rOYmQIiX0R2dOMOLGbRhs2pWdr7Bro2l2qv" +
            "TkApMCyKHR28/tILdHe2c0vXFbzz7ddy9L/9NY3aHCqK2fVcg3dddxH5sEkQhkxOTXHy+HEq1TqLViyloxny6qNPcbIxR1bBZDHPZz76YSYCn4PPP89Dz+2k" +
            "2NZGBpAyhTgqobGEYKntcn65k8Jyl92jIww1m4wmEVWd0AxjGoHHBe3d/OeLLkPomGR0hudmZvnSxFGONz0QgkRpDMtALpATDSmRUqYAsbR5RUrRFZooiPUZ" +
            "AVRr9bphuWd4uJCmElLISZLafpm6YUiJ1mC0tSOAQwf2YraaqHIBSGge2I80DTy/hfB9jGYNKrM0Tx5DnzxGZ98idLNBmhbUaBRohWG5NOoB52zcwG1vu4GO" +
            "7k7ufOpVZmsNistXEQYJb3vHDdywYQVmEtHVXubu79/P2MgYN9/yVvxGA8MPKLZ85h+4j4xtMjo/z3Pf/R7nffB2Nl6+lTff2MOpsRHsQp5kAeskAKmhoRS7" +
            "a3NMT3kMVSrUEoWPxlfpuWZIyfFmnb989SUsNIEfcjIKyQoomTZTYcrCkQhMKTBFuuAsxBBCpNcrhUai0fLHasKWZSWxSlIkcpxW8ZMf2w1xHKcHqNYYlkUS" +
            "awbf8x7qh44y+egP4djBdNsJgWkIUDHFcjuW69KsVTBURFRvMbVnBm9yAg0UCjkMy0J7PmbGwQ9CevoH+Nxnf4FFPR3c9dIQ3/3W3Sy9+Sa82Oa2KzZwyzmD" +
            "tGZn6W4r8cBDT/DYk8+SMQ12PPkMl150AZ5qsezGa+jTmpd/+CBrenv59gMPks3nWfeebXzkFz7Ft/7sTxmvzZNxXSKdYEqDSa/FTBAipOS410QKScYyEUrR" +
            "l82gtGai0WQ4DDg+fipFcix0t7m23MnV3QP818NvYptWusjSSPnNSoFSaQygNUIppNagFVnXlmcOYcexW+mCx8RRRKI1SZygFwjQUZiG4uI0+thyMAp5rO4u" +
            "ssV2+lefTbmzA0mEEKkg88USvQOLCVseXr2GaVmUe/qwO7oxu/tptVqYto0wLcJYU+js4/O/9kt0lvI8ODTMN796N8tuuZGko4+33HgRN65bzMzoBO3FAi++" +
            "+ibfu/8xnGwON1fg9d17efXVXWSyWSabDTquv5Ibb30b0o9418pVPHH39xl+4BHyy5fwyV/8FGeV2ojCEFNKctKkGUYMWCaDjs2ifJ6SbdEIQ1pRxFnFIv2Z" +
            "DLFSaCFRhkl7Nst57R0MOhm6LZuibWGRlmuNhRY5SRyjVRr9JwssfL3QXEQojRSydkYAKk7G0sVe8Ha0IFnwgJRKey6kcG+JFgJh2STVBk6xQBQGtOamCBu1" +
            "M34yCPxmHZUkCwBZRdBs4NUqJF4DK1sgwcDO5FFKYnX18ZnP/zKDpSy7Jmr87Ze/RtvmtZiDq9h0zhKuO6uHmeMjFApZ9h48zncf2IFb7sWgCC1wC23sfu11" +
            "9g/tx3JdjlcqlK+6nI1br6EzTriib5Dvfe3r1F96hXDpYj7+gQ+yyskShTFl00JqTZtp0UwSamFINQhIlEZqEBqqQfgjII+ARpIw5vs044g2N0M9iTENiWGa" +
            "2KaJYUiiwE95xUlMHIVpYi+JfyxXlkz+KBBDj2qtSFQioig+4wHpBQ8oitII17RMBGC6Ls2JSexSidj3qE+M4Tdqab5Kpx6U32qm7pjjolSCaVk4joM/M0k0" +
            "O0GSKAzTQbT38NFf/zSLXXh9vMLf/PXXMIsFdP9Ketsz/NympczvO4rtGIxOzPC1e3cQ2x2UlmxmfKrKzKHDLC90kM3kefXZFzh1Yhhh2ewfG2XFTVfTf/Za" +
            "Oj2fFfkc9379GzTf2Mv4YD+/+I5tLNMSa8EPnwtCRrwWGcPANkwSrckaBo4Q1MMw1WDSOKieJJzyPWpRSLvtMtlIm4wYppn+KyTxggBQCUkUpTWBBbMktQbE" +
            "yBkBSMGwSv19mSRhCtFaCMIgLTJrlWDbDsQxluvijY3idnViFNtoW76G7rM3IgzrdM4D3/PQGnKFIqZpkyu20ahVaFQrOJZJJl9iuupx++d+icUiZs/RUb72" +
            "zW8ze/IEbt8KOosOb73sbCqvH8KSmnq9ydfufZaa3UfpwquY9D3iIEIaNurQfi7s6CdvOLz29E6mxycILYu9wyfYdNVWujs7GTAMWn6Lx7/zHeYOH+PQYB+f" +
            "e/s7aTaaWFJSsi1mfY+ZZpMO1yVjmpQtC0sIGlHKttFaYwDnlstsLrdRlha9bpbhRgPXzYCUCwhpRRRGaV5s4QyVgI4SpEaIVDDHzgige0n/cKKSmkAIlSaL" +
            "SBbemOaDEuIoxHFsVBJh53O0xsZwCkXs7h60VjRnp1BxhF7YqipJqMxMYZgm+XIb1dkpVKKwM1lmTx5nfPgYV7/jZlZkDEZOjPDE8y9x/LWXaB9YjDczzqVX" +
            "bUYePEEUeCRRxPceeZEJ0UXXdVcjex1mp2fQjolMQqLZaRZNj3HtwHLcSLDrhReZq8wzH0Ycq1W44urLmPNaFDMZDk+MsXfH00xUqxxdtoR3XXkNB2dneKY6" +
            "h2um+ZvxRo0OxyFnW4y1mkQqSen3C33uZnyPRCm6LIvOrMNws0axkCcRkHUzRFHax0Kk5p0kSdKMahIjtTaSJE4yhcyR0wIQX//zP58TQhyXhqmTRCm1kHeK" +
            "wuCMG+X5Hq6bQYUR0rAI5iuErRbuokFmjh6mNjpMHAZnMF4aqFfm8FtNWs0acRylkaGUNJsNLrjmGtYMdHPsjTepByGHXnyWTMYlqs6SLZfxpmsk1Somivuf" +
            "eJGTrQyD119J9yKLw7sPIgoWbtxAlyy0Y3Hi8EGW6JjrVqzBbIa8+uLLVLwmE1FIPQwouw7VKMJxXd48ehjm5xianqS1fBnvvOASms0GQgrMBX++6nkEScKk" +
            "1yLR6gw9KkoSTjSaDFXm6XczIGAy9Mi5GXylyOWyKSgrtSxEYZjGO2i0SpQlhTYMObH8+utPAsitW7caQghtG/I+y7aF1ug0FoAg9BEppBrf97FMA0wTK19E" +
            "aE3z+AnK685BOFnaV66lvGQleqFNgNaKKArRaKQwQMi0aYfns+HCS7nogvM4sW8vynJ59L4H6O7qxLItbMfGsCwKKkYkCTtffJ0TMzHtF13CwOo8rz3xJknc" +
            "ovnSs3ziU7fzkY9+kN31WWaFYOjZp1lTynJx3yJUrckbu19n2mtRsywy0sC2bISAwd4+dj75BDk/4I2ZKfrOO4+bNp9Ho9XCkKSRupE6D36cxkEG6TWtzObZ" +
            "Um6jJAQb2joYbzWIpMFixyXT8rCyWbx6HVMIDAFh4C00A1ForVXWzQgnk7nn//rsZ4OtW7eacseOHQkgVg52/6FEH7Mdx0iSSCEMkjBa0GVNGISoMCDbN0Db" +
            "+s3YuRwze/ZSWL4UI18Cw6BVmQW5EPVJie95IOSZxFTo+3T19bP1ysuZOHIAN1/k/u//gCV9nVz2lpvRToGg0MuW6y+hLw55afc+jo41KK47n74tfey86ynq" +
            "c7M0nn6Sj3/obYSmwaw0eM/tt/Py/BQjzRY7v/99zu/uYH25A69SY2jPXkZtm8svv4LFCnLa4OJzNjC46iwef+B+OgyDfXPTrL/4Us7u7afl+5hSkDEMLClo" +
            "RjFm6l1gIJgJAxI0BSFZXW5j3+QUpUKBcwslziq3keiEsF7HkgIH8H0PQwq0UsoxLakEE9nF/dsBsWPHjkQCetu2bfKb3/xms5BzfsGybCGExDAkYRSeCaHj" +
            "OE7T0VGEs6iP0vKzmHvzDcxsFrt/gNmjh/Gr8z9WkBEkKu3jaRgWpm0TRiGltnYq01PYmTzP7niWoiN5y623MlppEWT6uPiD72Ldol52vfAax8druEvWU75o" +
            "Fa///f00Dh+n9uSDvO+tl9G/ZJAdjz3NEw8/hrF0Cde+/e08Mj/JgXqVJx+6n8vb2ljq5qjPV3j1zT3Yy5bygeuuZTCMiMbHuPj888l0drJr5zMUTZOTtSq9" +
            "bR2EUUzGNLENgzhRhInCQC4EUlCNIg7WqrQZFj1WlpdnZ1jV3U13oUDYVkI1W2jfx5ECE43n+zimiQE667rSzDi/ds83vjG7bds2CWhjoWmq3rZtm/Hwg/cf" +
            "GVyybLEW8twkjpMoCKTjZECI1CMSAsdysM5ajZHNMf7cM7StOZvcwCBzu9+gc/lKMqV2vOpcCklUaQcTN1sgDFO0df+SZQwuXcarL++mWZnmkz//cfZN1njk" +
            "6de4YNtNXHnxJg489jzHT44ju88iv/U8Tjz6KNVX3sA7McS26y5m1dln8dLzu3jsnu8zfHA/lpOh56xVLCoWeGHf61T8gHh2mq1LVzDdqFNrNvDDJls2b6bf" +
            "yfLms88w0N3FsksuZWhoH7XJCRYtWkw4X+Ho2AimZdJmOcwEAbFKsKRGaViey7Eim6Pl+byttx/XNLl77CRvXb+Rcj7P0WyGmZERWtUajpV2VpmoVMladlLK" +
            "Zg1hWQ8+88qL/2Eb24y7htKWBf8IGdff3fFNrVKAqRCCwGulKWbSzieOimkcPUJ+5Qoy7d2MP/0MvedtwuzsIYki6tOTKOmStPVjDywjidNagrVQSx5Yuoz9" +
            "e/czfGiIT3z0Q4y3Iu5/9AX6Nqzm4msvYujJlxk+NY7RtYryNRcx8frLTDz2FPXxw1x70XrWrlvFntf38fh999FqVIhVzI6HHmT/3iHctWs57/LLOenVeWDk" +
            "BK8fHuLGwUH6tGBmfJJdr7zClnPP4/KN53LiwYfpmJ3jLW9/J2OTkwy9+Sb9vT2YEnJSEsQRfhSyxLIZUIJsEjPttWjGEV1SctngIp4aO0lbuY2z2rsYSWKk" +
            "Y1KdnMA0JLYQ1FseWmtytq21EFil4rfRWkxt/VFD2DMCWGjlq8MorjcbdUAYtuPie62FKFATxSFB0CI5dhxhGnRt3sLcG2/iVWp0nL+FysgIkZ2n6+fexRXf" +
            "+F8sevdtqETjeQ2UVrR1ddPyfF5/+Xk++Qsfp5ZovvvgM4i2Mjd84G2cen4Pxw4PkxT66bzqQhrTJzj67R/QmRdcc+l5bFq3in37j/PkY08zO3UKx81gOw71" +
            "Zo3nH3+UI0eOkVu3gbMvuAjZ0c73hvYxOT/N1WetoCNMGBkb5dAbr/KWa65iUWcnQ/fcT7HV5Ia3v4NDhw5SqczTUyphoJkLA1SScGP3AF+//hY+vGg5bYnm" +
            "VL3G2mIblpA8NzPJJStWkEczbhk05+dpNRvpuak0s40GjmVhGkJM12skQVgB9Gku3k9lyi9avDgqldtoVKu42SxhGC4UY9KuaZX5OexGlcahg3SfvwXLNDl2" +
            "zz0M3nAtor2Xsz//eTb+6icZeWwHx79zF4ZjouIEv1VHIdn1wot88pOfoFAsceed9zExNcPWD9/G1Mkqe0/M4xX6yV6wGV9XeeV/fIMtZw/ywffeyurFPQyP" +
            "z7LzlT2cPPImmVwO0zDSfE4mx/j0GK8/8zQzU3O469Zz9e0fZM2mjXz1iafwAo/LBgZYVPeoHD3B/KGD3HLxxbTmZnn9gQfpKxZ5xzvfyet79yC0oBklxCrB" +
            "sSx+ODbMnQf28P61G/kv55xPb6L5ucXLuf/YUVQuyyX9/Zxs1vCLeU4ePUayYC0aQcBco0FbLsdcs04+l2fZ8sXRz0RHnyYNdPZ1O2EsPlWvVk1Am5YllFJY" +
            "tpU2XPV9CrksUaVBYf06wvkK4y/sZNE11yIyOSr7D3LkW99l4oEHoDELaKRhIoSk2fL5yEc+yMqli/juPT9k34HDXPhbv077+rNpKU3bWYsprV2Gr+o8+3t/" +
            "zqp2ixuvvogTe95A54q8cGKW/Y/fQy6XwTZtTCHTpn1oLEMwOjVGwY/o7e7hSG2Os1avxpuZ5plXXuHSVavYsHwZ3X19OI5NOZthoFzmoTd243kei7ZsYUVb" +
            "B7t27yY20hx+hKKuNXvmZnnu5DCV0Gd5Ls/6nl6+tHc3l6xazcX5Ei+ZUDUkQ2+8gWGamKbBdKNBqJIUXRcEsqutnTAK/uzoiRPj27ZtO8MP+HGChtixY4e+" +
            "9aabsmPTs5+J48SqV+fI5PIiThLMhRoxQBSFlB2byZExkjhCtRrURyc454O3s//vvooeP4FlKPKd3UStBtK0aDZ93v3ed3PBuRv5wb0P8dwzOyh29+GFmrFd" +
            "e2mOjDF7bJjp/Yc4cOd9dMZ1br7hMk7s3UP74sXsy/Tyxg++Td5Os41CaXQSgYoRaFwBJdtmZnqC1XaO3oEB9lXnWbl0OVOjo7x04ADVKOTI1BT7x8d48chR" +
            "js3OMKsS9o6MoBLFok0bWZ3Js+fgQYRlkgBdbgYPwbxQTNTm+dyWi/j2oSEmTUlfochYrU6weiVDe/ZSqVaRhomUkrFalazrMNeok8sVaC8WGRhc+hdv7H1j" +
            "8sorr/zHAtixY8fps0BMzFQ/qRB5329pwzCE7dgpUsKyUUmMH/hpL7WJMZLKPHZ3P3MHhsgtX0HH5o2M73yW3rPWENarJGFIrd7g5ltv5ca3XMdDP3yERx9+" +
            "hFJbCduxiWYq+DNVqsMjNE+cpHXsOO1mwi3XX8L4oYO4pTJHe1fw3P/8v8iqkGy5k3w2Q0epjc5yiY5CgbKbISslRWmiBQydOMRlpR6SQoEjrTrnLF/OxOQk" +
            "R6amOTlf4fh8hYlmkxOeh2dZYFscOnaUxLJZseU8BpDsPnwY03YwpWBlvsRUrcbHVqzFlSZ/d2Q/a5Ys5rhpMFso4GSz7H711fT1hsG81yJWCqHBixPdViwJ" +
            "xzB85cg/PnToUPXHKUr/iCf8gcsvj/7T8F1Ry/Nx3CxSCjLZDNW5OSzLTilH0mB8dJS29jbOOfdSXnt9N8XOdvb95V9w6Zf/gr5rb2DqqUcQOqbR8rn6qqu5" +
            "6cbr2fXyy4StFldfdw3ljk6cfIHEyiEsGylAJhGWCimYmmN7d2M7OSYXreaZP/9T5MQwqr2TXFc/1RNDOLks3Z3dWEnE/PQU880Gl5Xa2Bt6TEj42jMP86nr" +
            "fo5mxmRPo8HFb/s58qYBiULqGEOnfay9JKEexVTDAI3gwMgp1l56Idf5Le5/6UWifI7a/CyXlTu5un8xv/Tck/T29DBvGlx541t44dnnePGll8AwSZQmAWZq" +
            "NbpLZfwoxLEdhBbYtq1WrlwZLVgb7ligJP24ADQgrvzwh4P4a9+pSGkMioUagGnaxHGE7zVxMjmihc4lQSuN8vr7Bjlx/BBWHLH/r/6aZbfcyszTj5HEinPW" +
            "bWLrDbfy1LOvMTs3S66jj1ypTJRxUbks0rQII0USRCR+hKoH4Dex8r1Ulqxi59e/ih45glUsIuIIISXZQpnQq+Lku8kJwdTYKYpOBsMwSDRk7QwzQZPvPvsI" +
            "77rsGo5rQf3ECRItKJkmrmlQMAzyjkuswYtiWgKqKqE6PcNIrcal55/PTLXCi8ePYQvJWweW8pWDe6k6Jiaa1eeeRz6T48SJE/iet4CCkMw1mnhBgGs7BEmM" +
            "EFKbUgodJ/VjtVojpYPdoX8mU96QUl963c2B56V5HMu2UaTF5LDVxM3m0xYsIsW+HN79Iv0bLqQ6N0Ujm6e++zX27HkTQ+i0Y26zyZ//+ZeJhYFbbkfMNDBK" +
            "NezODuxyhOXYRJHCr9SJqlWSeo1kfhahNI2dzxKcOoBbyCNRqLBJ9chubCdDdWYascHFsh0mZ2foKOR5dn6GRhxiCEHWyXHEa/KNHY/Qn80hFlob5AxJ2bDo" +
            "dBxsNwNa4PktZn2PikqoqIT5KORVCaHrIgSYhskfHd5DDKzs6SZasoRzzlnHPd/5Lo408EWKhdII5qqVNAiVEtt2aMVp81rTNKO3f+AD0X1/93c/mynPtm1S" +
            "3XVXEgbBrBBpF/G2gQ6mZ2ewrLRxarM2T77UTqtRx7JsWvU6M8f307FuI7M7nyRTKNI4dRRpu5iuy/HDh1K8jCGpnhIgTYRlg7QR0kxLnWhMw0DoJAXmRgFJ" +
            "0EyTYpkMqCRNCoqUoopKUChGR44xbbv4SYSXxIRxuACDJW3gZDmc8H2Ot5pkpIEJFEwDG0kYJwiVlgoTIYiBQCkCodECfKXSfhT5AgmakThmbVs7U37Ides3" +
            "8OpzzzExOkKhUGS+XiPjZpivVNBaY1omDa9JT3sXlWYTBIRxPP/hK68MPvJjLPl/LIC77gIgl8vFlco4xWJ6wIRjAaZlohJJq9Uiky1gO07adUIIvFaDyQP7" +
            "ib1WOjjBtJCWg58YLP/wx2gcPEDl1RcxMlkyhRJ+bR5EBDpOF1ZrdKwxbZd8uQwqQUdFlApRCw0woihECEG0kNq1bJdKdRbLtLEtGy8MaAQelkxBsY6U2KZF" +
            "1jJxhMRdaHfciiMqUYS0DAzMM4wtpaHTtqklEY1YsT6T5bJiJ3dPniK2JLYUNKKQRBq8fN99eI6DtVB8cSyDMPRp+C1c1wEEoVbYQtFRKBJGEZn2tlgaUv9D" +
            "jpj8B037BMDc3OyUaZp0dPfqKI4WkG6pFmYyGapzUximgRI6/QTLoXnqGE5HD3ECwnKI7QIrPv4xBt/2Vrz5CtIyyZbKCywaH5HESJ2kfeGEBNMmCj0a1Rni" +
            "qIVhSSzbwcq4dPQOMLD8LMqd3eSLRRzHRSlF0KoSNOaItMK0bMq5Aj3FEmf39rGys5O8a5NzXCzLpKk0I36Qti/TEhNBICAQ4AloCKhoRcHOgGFSj2Mu7+jh" +
            "CyvWUtaQkZLYDxgwLSbqNRyR7jStNaaUTM7N4Dg29kIDKcO0CKKQom3qXCZLrdma0UqzkIT7GS3LFlxRqXVYbGtDodFpVH0moLJtB8OwyOQKxFGEMC0STKIw" +
            "gnyBzne8l1BmKKxaRf95m3jtt36HePQEpmnSGDtFWKti2A5ti5dh5bIoYdF789vY/DtfRCMRArxGnfr8HIHXSuvScYTtOHT19LN4+VksXbEa0zKJ45AwDhBS" +
            "smrREtYtWcayrm6Ktk2UJMQa6nHEhO8xG4YgUy/o19ds5MNLVmIphW1arCyW01FYieJks4EpBHNas/3g6wwWclzU1okMY35+6Ur6hKSeJGQLeQwUcRJRzmQx" +
            "pYll2SkAV6TlG2EYRKFPzjLRphEuNEThZwrgtG1q7+zqMUyLOAyF0PwIbreAjpOGpOaFSCdHogVSJ6w973y8o4cIZqfY+Fv/mdbEJC98/j8iJk5hCo2OY3pu" +
            "ugV7xdkI00ElIWGriezsY8OnP0ZjYgoVpR0RU0RZSv1v1WrMjI9y4sAejh/ay/CR/Zw8foQoSkkkaR85ODo2wt7h4+waPs5Lp05ycG6Wac+jFsVoaWCaRqpQ" +
            "AkbqFT5y7rmsdDM0owgvURSFwaA0eF/fYjJp1oWaAV/Yu4s9c9P89uYtBIniublZ3n7zzSRCI6KIsmWhWimc31hoFGiY6e9LC/Fa6DCkPZfvFIb8pxs2sW1b" +
            "Wv0Kg1AtFOWVSnuiCZnObVEaDMuiNjlKZGZxyt14fgpr3HDRpUw99BDNkyNs/IWPIyMP7dXQSUgSRxjFMud/6UuUr7yG6ZFxEmWy5LZ30AwVh//+bgwzdXtP" +
            "D2wQC2DX05jKOIppNZtUK3MoNFGsCaMYDJPZao2a1yJIUlNpLEAC0SzMCkj7/5umxYMjJxiZmuWjK9fhKhiZn2ezm+d/XnAZSzJZvCithbeSBC9O+MiaDQR+" +
            "wFePHeK2972H6tQUo8dP0JvN0RUrTsxM45jmAugqdSsyCzwDIdACTbNaDVCa7T8rFwSwdYG/umTF6utizXmBFyillMSQtBpNTNMg0UlKPLZt6pUqpY1XYLgl" +
            "GvPzOOV2Bs46i6F778Uud9K1fgv+6CnsYplsZx9zu19n5sBBVn74Q7RdcBHzJ8Ywc3kmnnoGb99uCu3tZNo7aM1OY1gWQhroJE6h4QvgVikNDMtCaUHXjW+n" +
            "vPF8Gvv3prgcFAanXcJ0ISzAEAJfKVbk83SYFmNRyPR8BSNWzPstfnH1Ot46uIS/3LeHe6bHWNbbQ8a2yQuDjy5aSiuI+csjB3j/Rz9AZWaO3S+9wrJSGxus" +
            "DE+dPEZkGuQsJ7UUUhBEIYOLFoHnEceRtgxTamnsOT428u0dqdLrf7JvKIipKAh1EHjU5uewLAcnnyMIA0w3S2jm0G4RwzIZPzRE5srrcVdtZGZqHq9RZ9Nl" +
            "lzL52MMMP3IfSZKQNQ2yhiTf3UVy4igvf/az+ONjXPj7X8Qtl6nt2UMShtj5En6jgRaCfE8/2bZOkjDEyuRwCmn7+9N/EiXoueJSBt9yLQkGQmi0ghhNzrQo" +
            "WTa+Sui0bNZk82itmA0DipaFSBT7a/O0VMwfXbIVU8CnX9jBrsRn5UAfulgkdGxiKXh4Zopvzo2z7eMfZnRsgleffY5V5Ta2dfbz5uhJQiHodV1KaPKmSRz4" +
            "FEslCrk849OzxHGiDYS2bGfsxx2dn7oDLrjgAjE0NKSXrVolG43WB5vNuk6SRMZRTHvfIPValVDYDH7qs8RukXi2Aq0qjUaDvnf8HPH4NI1jh5DE9Pd24yY+" +
            "K1csZ8PmzSxaeTbVmWkiFZMvtzG+4xkmXnqZvssuYsk7347dP8Dc8Cje5DQ6jil09+LNzxAFPh0r1yINg9bMJPmuPuxsjlazxZJLLsUVguNPPEqfKekwTSYD" +
            "n0E3y6psnlO+h9TQ47jMeC1kGFFMNO/sX8THVq6llM3y53t2c//kGIsW9ePkM1hLl3P9O96FpaEeBMwJzTVvvYmxk6fY/cKLLC+3897exTx4ZB+7mlXaMxnO" +
            "tmw+sHQ1b1ZmaUnBunPP5+j+IfwoIlZKlXJ5wykV/uDgsSNDp9f4pwpg4Ql54sj7jv/lXx+7LBFyhU6SRKtYaqBz6UrmZufJLFrOeZ/9BBNHx1Bzc8STI1RO" +
            "DNO26UL07DT1U4eIvSaFfJbK1Bj7d79KZXaSszefT7lUplmZJ9vRjmq1GP7hQ1QOHqZ7y7ksecet5NatR9kutfEJgnrqBdnZPH6tQhL55Lv7EUCrWWVtz3La" +
            "Kg0O73qWdsuk3bKYDQJMICskFc/DSWJEGHJhoY0PDS7jtpUrsQ2Drx85wFeOH0a0lVi9cjl0d7N269Wce+55PP7QD3l19+toLSgU8oyPjHLs0CEGy2Wuzrfz" +
            "+NH9vFiboy2TZYkw+M0LL+fQ9BTPzE5y7tXXMHnqFNOTE0jTTNqyedNwnecLn/nUb2676y7x5aEh9U/PD9i+XXLHHeod73jfkoOnTu1qtrw2lSRaJbFsH1iC" +
            "0zXIgcPHWPbu97F82w28/Ad/SbLvdZL6PLGdp2vZGuTMCby5UVQYpE2NnLSzoek4LF27gWatztGDQ3QsXga5EvPT08yPT2B1tNN1+aV0XHwhTrFIODNLff9B" +
            "avsP4J06STw/h9AaHYYov86aleeQMyT7D+3GRZBPEoTSdFg2i1yXswtF1ra30Z8v0PQCXpqZ5umJUcbCgJ6+Xs5auQqdz/LygSE2b7mQ7s5OnnzsMSpz8ziO" +
            "fQaeaQlNb77AACZHRk8yryJ63CzLMfiNq67nteMn+MNdL7L+1ltoeS1ef/llLDejTYFqKxb9/ED3lgceeODA9u3b5R133KH+BQMc0tYFl1z1lpvmmq0Hm7V6" +
            "LIQwVBSK3jUbodjF/gMHWXzbe1i17S288d/+Cv+lncS1afymR3v/ElwzQUQ+CEkcpgS/MAgJA4/Ozm5KnT14vodGYLZ1opws9WqNyvgYYRThDg5SXncO5XPO" +
            "JtvTh5IGxDGq2SL2Wvh79zB7z53o2OedHb1cUm6nYAoK0sLSggTNZOhxsDrPnrkZjrWaJJkMixctZunSZRilIvOhT6I0xWKRA/uHePON19MpTI6LkBLHsjCE" +
            "IGdI7CDk6Pgo0jTodrJstB3+w1VXs/vYMP/9xedZetMNmI7LCzt2YGZcUDruKhXNJOO8/+nnd37rZ82SEf/UIOQdO3bE5112zedasfpvjfn5SEhpxWFA/4YL" +
            "UbkShw4cYuDmW1l0y7UcuOP3CPfvIvIb+PU6ubYOTFMS+x6WbacA1QVknJSSUrmNckcnSAOv2SRRKgV8FcqEWtKoVqjPzOI36iRSYJZKZDq7cDrasYp51NQU" +
            "3os7EUnAZZkCKzJZGlFAxfeZ9Hxm4pDQMMgX8vR19zDQ30++s4PIcWjGKWu/XCqi45hjhw5x+OBBwsBHAWEcI6RBK/BwDBNXCGbm58g4LgXbZrG0+f3zL+HN" +
            "yRG+vucNlr3lLRiZDM898RimkyFBR73lkuUbxh/uePn5L/xTI63EPzP21BQ7dsSbLrvqT/2Qz9bn5yJpSisJI3rXb0Fkixzeu5fC4sXI2hzB2AlUHKKTlLWY" +
            "RBGgyZfK2G6WOIo4jbpLlMK2LNo7O2nv7MK0rHSHRGnEamRyyEwOLS2iOCZstQibDSLPIwkCZBJgSIGVRKATLCBnWhQyLsV8gUIxTz5fwMhm0aZFIgUYBvl8" +
            "jlKhgO95HN1/gP173qRamceyLLQAQxqYlkUz9JleGOxjmxZZx8U1DVwh6LFsBoTB0MwUF9x6K9oyee6xRzEdl1jpqKdUtpRtfuvxl59//1Z9hbmDHcnPGvb5" +
            "z80RE7BNSvG95PytN/x9peG9t1mdj6Q0rCgK6Fq+Bjtf5uSeV9BxhG3baUsCrVNcfBCcqR24mSz5YgnNAl4yRbqSJDGmaVEslmjr6CBfKCANI50PHCcLzEyJ" +
            "NKw0NliYlmoKgUwSTA0ZQ2AJjSEFQhpgSoQh09SJ45LP5cnlcwgEU9OTHDl0kJFjxwmbTUzLOoNmNU2LRCmmaxUanodlWti2nRIvFmhHecsi8Vq0woirbnwr" +
            "nh+y+/lnU9ysSqLuYskim3nskeeefst2IbiDM3jlf/MkPZGOZBTJxkuu/nsvSt5bn5+LpJBWHAUUOnopdHQyNXyUoFnHcqxUAHGc3lUaFPleExUnZAtFsvkC" +
            "GhbaIKS9F1SS0mEd2yZfKFIolcjnCziOk/JrhUzzuFoj0JxG71nSxJQCy5TYlpkumONgLwRyYRhQrVYZGxtjfGyEeq2GISWu7aRCVCrF8ycx07UqlUYNwzDJ" +
            "utk0CpcSITSGkGnWs9mkraOLCy69ghPHj3F4717y+TxoHfWVSlZiycfrl1x464t/8if+6XEH/ydmSQpAGFKqcy+77u9qLe8jjUolRggjiSNhuy59i5cTeg2a" +
            "1flU60MfnaTRq0ZjO25aSJmfxWu1sGwH28kgpSCJUyZOij5K+yporZFSYlsWbiZDNpPFdTM4joVtOViWiXl6NxhpcKmShDAK05GzzSb1eh2v1UwJJkJgWdaC" +
            "NktMKbGQhIFPrVGnEXhI0yKbzaeTABdSGloppADLsjANg8HFS1mxajW7XnmZsZER8rmcNrVOukpF03Cd+9veteXdd/3an3g/zeP5352memaAxbmXXP27TT/8" +
            "rUa9jlaJ0lpLrTXdfX20d3RiylQ7pRBpwixOqNXTHE4cRSRRiO/7RIG3MCMgc8YUKKXROlnYtPoMQ11rgZSnE4OnNfPHJ8HrhZemu0PItLGGkDK9kw4XtYy0" +
            "XbLfalGv14lVjG3bOK6LZVoYRmp2UqG7WJa1UDJKMa9Kw7EjhwmDAMuxlSEEHYWCNF37r559+YVfQGu2s13e8S+cLfyvnScsYJuEu5ILL7/6w5Vm8GXP9zOR" +
            "14yVUkYSxximKQwj1U4hDaRpEscRrXo15QgsaDgabCdDnEREfqp9lm2n6e7TA5sBodVCU9/0IXmaLLjw2AJ6PhXGaR6ulCAM0uknKbBWJQlRFOA1PTy/RRwn" +
            "uK6LaaaQ+ZSBmxarDGmSzxfSfhlanZkJkA6i9rVhWkgpEtdxzEIuh2Xbv/HCy8/9MT/K8+h/jVb/629bt5rs2BFfc83N5082al9ptlrnNGt1TNPEtEwtQC8U" +
            "80XLa6hmrYpp2dowLViY85tEoYiiECfjCsvOEPieiIMQtBIsaK5hGOnYQjPd/lIaZzKdpxmbAn1GGOkZAVqlmdwwClPPK07ZnwvlKO06DrlsTnuBT6PV1LZl" +
            "Ydu2TkcYCuIkwQ8DkXEz5LJZ+SPKCkIpJcIgxHVdcrnMSDbvfmznzp2PLmQV/tWjzf/NM+VP+7bbf/EX8w+8PvSfGi3vfVqLPss0LLkwPLleraDRZDJ5xALB" +
            "+0dbWZFEEX4z7bLiuFmSRBGHQQLaEAtap06fDFojdKrqP9L2f1jNWJiovdDZRC7sCNOQKcMTkbiObUjDoNlqIg2DXDaPbaXIPSHEwoGfusmtVosgCGgrt2EY" +
            "5mkSe6KVmjRt+56z16763a997WsTW9lq7uBfNj/4/5gAfjxtAXDfX/1V9hs7d/bPjc8UCuVS13ylopJE1TMZpz0K4/ZYqWKC6FFatas4KSFEVxwnBaVVwW+1" +
            "2hq1atZxs0UlpJ1SfJSSqS350WILcaZuJM58+YVdsDBjPtVi/aOdgSZJUlcrm8kIpXXS9FvVYrHYymezc4ZhNoUQFSnFlGmaNRCzSukJ05Q1181UarW5mWw2" +
            "W8xkCnJurjK9uLe3te7cdeO/+Zu/Wf8HU8b5/74AfsxNBZJ/yxuFEBw9dsz9zne+k3nllVfaDg2Pf8YPol/xfJ8oCOIfU/b0R6EXhPEjmy9+4otohNZaCKEX" +
            "No92bMd0My6maXwlXyz94YUXbp659dZbW5deeql3mnj3b7j9m0zO/x0C+PEJrGIhq/oTnzs19SM8/I4f/XWGUPkPP+iyy665dr7V/NMgUucEvn+Gta9RWmul" +
            "xMJFS5Fq+WkJSSGEIG2LZxgGlmHhOg6WZR43bOPXnnvumR/8bAXaKrZu/cknfhxG/mMQ/tPAKs3/Ie3993Bb+B7bBTwtYUf8pS99KXf/w49/rN7wrwyiYJ1K" +
            "1CINrv6RZ5o2wlsAiUmRuplplUkFlmmM2Jazx3XtHevXn/3VP/uzP6ukWrtdwxlkmv53cuH/zm7bthn8mF3VWpvvf/8neqebM/1xEPcnUdIZq6Q0PzcPCtrK" +
            "JRzHbgghZyxHjJY6Oka/85WvjAshzhyM29hm3MW/3Vb/P/Emtm7dav6Uia//Kju98Bni3+tF/n8AdsBbgCgYhSAAAAAASUVORK5CYII=";

        private static Bitmap GetMasterLogoBitmap()
        {
            if (_cachedMasterLogo != null) return _cachedMasterLogo;
            try
            {
                byte[] bytes = Convert.FromBase64String(EmbeddedLogoBase64);
                using (MemoryStream ms = new MemoryStream(bytes))
                using (Image img = Image.FromStream(ms))
                {
                    _cachedMasterLogo = new Bitmap(img);
                    return _cachedMasterLogo;
                }
            }
            catch { return null; }
        }

        public static Bitmap LoadBrandLogoBitmap(int size)
        {
            Bitmap master = GetMasterLogoBitmap();
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.CompositingQuality = CompositingQuality.HighQuality;
                g.Clear(Color.Transparent);
                if (master != null)
                {
                    g.DrawImage(master, new Rectangle(0, 0, size, size));
                }
            }
            return bmp;
        }

        private static Icon _cachedSharedIcon;

        public static Icon CreateAppIcon(bool active)
        {
            if (_cachedSharedIcon != null) return _cachedSharedIcon;
            Bitmap master = GetMasterLogoBitmap();
            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.HighQuality;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.Clear(Color.Transparent);
                if (master != null)
                {
                    g.DrawImage(master, new Rectangle(0, 0, 32, 32));
                }
                else
                {
                    using (GraphicsPath p = CreateRoundedRect(new Rectangle(2, 2, 28, 28), 8))
                    using (SolidBrush bg = new SolidBrush(Color.FromArgb(18, 22, 32)))
                        g.FillPath(bg, p);
                    using (Pen xWhite = new Pen(Color.White, 3.0f))
                    {
                        g.DrawLine(xWhite, 10, 10, 22, 22); g.DrawLine(xWhite, 22, 10, 10, 22);
                    }
                }
            }
            IntPtr hIcon = bmp.GetHicon();
            Icon tmp = Icon.FromHandle(hIcon);
            Icon res = (Icon)tmp.Clone();
            NativeMethods.DestroyIcon(hIcon);
            tmp.Dispose(); bmp.Dispose();
            _cachedSharedIcon = res;
            return _cachedSharedIcon;
        }
    }

    class HighQualityLogoBox : Control
    {
        private readonly Bitmap _bmp;
        public HighQualityLogoBox(int size)
        {
            Size = new Size(size, size);
            _bmp = Theme.LoadBrandLogoBitmap(size);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = Theme.SidebarBg;
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.HighQuality;
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            e.Graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            using (SolidBrush bg = new SolidBrush(Theme.SidebarBg))
                e.Graphics.FillRectangle(bg, ClientRectangle);
            if (_bmp != null)
                e.Graphics.DrawImage(_bmp, new Rectangle(0, 0, Width, Height));
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && _bmp != null) _bmp.Dispose();
            base.Dispose(disposing);
        }
    }


    static class MiniIcons
    {
        public static void DrawBadge(Graphics g, Rectangle rect, string kind, Color accent)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (GraphicsPath bgPath = Theme.CreateRoundedRect(rect, 7))
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(34, accent.R, accent.G, accent.B)))
            using (Pen border = new Pen(Color.FromArgb(85, accent.R, accent.G, accent.B), 1f))
            {
                g.FillPath(bg, bgPath);
                g.DrawPath(border, bgPath);
            }

            float cx = rect.X + rect.Width / 2f;
            float cy = rect.Y + rect.Height / 2f;
            float s = Math.Min(rect.Width, rect.Height) * 0.28f;

            using (Pen pen = new Pen(accent, 1.8f))
            using (SolidBrush brush = new SolidBrush(accent))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                if (kind == "cpu" || kind == "chipset")
                {
                    RectangleF core = new RectangleF(cx - s, cy - s, s * 2f, s * 2f);
                    g.DrawRectangle(pen, core.X, core.Y, core.Width, core.Height);
                    g.FillRectangle(brush, cx - s * 0.42f, cy - s * 0.42f, s * 0.84f, s * 0.84f);
                    float pin = s * 0.45f;
                    for (int i = -1; i <= 1; i += 2)
                    {
                        float off = i * s * 0.48f;
                        g.DrawLine(pen, cx + off, core.Top, cx + off, core.Top - pin);
                        g.DrawLine(pen, cx + off, core.Bottom, cx + off, core.Bottom + pin);
                        g.DrawLine(pen, core.Left, cy + off, core.Left - pin, cy + off);
                        g.DrawLine(pen, core.Right, cy + off, core.Right + pin, cy + off);
                    }
                }
                else if (kind == "ram")
                {
                    RectangleF stick = new RectangleF(cx - s * 1.25f, cy - s * 0.65f, s * 2.5f, s * 1.3f);
                    g.DrawRectangle(pen, stick.X, stick.Y, stick.Width, stick.Height);
                    for (int k = 0; k < 3; k++)
                    {
                        float bx = stick.X + 3 + k * (stick.Width - 6) / 3f;
                        g.FillRectangle(brush, bx, stick.Y + 3, (stick.Width - 12) / 3f, stick.Height - 6);
                    }
                }
                else if (kind == "procs")
                {
                    g.DrawLine(pen, cx - s, cy - s * 0.65f, cx + s, cy - s * 0.65f);
                    g.DrawLine(pen, cx - s, cy, cx + s, cy);
                    g.DrawLine(pen, cx - s, cy + s * 0.65f, cx + s * 0.5f, cy + s * 0.65f);
                }
                else if (kind == "bolt" || kind == "saved")
                {
                    PointF[] bolt = new PointF[]
                    {
                        new PointF(cx + s * 0.15f, cy - s * 1.15f),
                        new PointF(cx - s * 0.75f, cy + s * 0.1f),
                        new PointF(cx - s * 0.05f, cy + s * 0.1f),
                        new PointF(cx - s * 0.25f, cy + s * 1.15f),
                        new PointF(cx + s * 0.75f, cy - s * 0.12f),
                        new PointF(cx + s * 0.05f, cy - s * 0.12f)
                    };
                    g.FillPolygon(brush, bolt);
                }
                else if (kind == "gpu")
                {
                    RectangleF card = new RectangleF(cx - s * 1.2f, cy - s * 0.8f, s * 2.4f, s * 1.6f);
                    g.DrawRectangle(pen, card.X, card.Y, card.Width, card.Height);
                    g.DrawEllipse(pen, cx - s * 0.85f, cy - s * 0.45f, s * 0.9f, s * 0.9f);
                    g.DrawEllipse(pen, cx + s * 0.1f, cy - s * 0.45f, s * 0.9f, s * 0.9f);
                }
                else if (kind == "bios")
                {
                    g.DrawRectangle(pen, cx - s * 1.1f, cy - s * 1.1f, s * 2.2f, s * 2.2f);
                    g.DrawLine(pen, cx - s * 0.6f, cy - s * 0.35f, cx + s * 0.6f, cy - s * 0.35f);
                    g.DrawLine(pen, cx - s * 0.6f, cy + s * 0.25f, cx + s * 0.2f, cy + s * 0.25f);
                    g.FillEllipse(brush, cx + s * 0.3f, cy + s * 0.1f, s * 0.45f, s * 0.45f);
                }
                else if (kind == "audio")
                {
                    PointF[] spk = new PointF[]
                    {
                        new PointF(cx - s * 1.0f, cy - s * 0.4f),
                        new PointF(cx - s * 0.45f, cy - s * 0.4f),
                        new PointF(cx + s * 0.15f, cy - s * 0.95f),
                        new PointF(cx + s * 0.15f, cy + s * 0.95f),
                        new PointF(cx - s * 0.45f, cy + s * 0.4f),
                        new PointF(cx - s * 1.0f, cy + s * 0.4f)
                    };
                    g.FillPolygon(brush, spk);
                    g.DrawArc(pen, cx + s * 0.1f, cy - s * 0.65f, s * 0.85f, s * 1.3f, -55, 110);
                }
                else if (kind == "net")
                {
                    g.DrawEllipse(pen, cx - s, cy - s, s * 2f, s * 2f);
                    g.DrawLine(pen, cx - s, cy, cx + s, cy);
                    g.DrawEllipse(pen, cx - s * 0.48f, cy - s, s * 0.96f, s * 2f);
                }
                else if (kind == "ssd")
                {
                    g.DrawRectangle(pen, cx - s * 1.1f, cy - s * 0.7f, s * 2.2f, s * 1.4f);
                    g.FillEllipse(brush, cx + s * 0.45f, cy - s * 0.2f, s * 0.4f, s * 0.4f);
                    g.DrawLine(pen, cx - s * 0.75f, cy, cx + s * 0.1f, cy);
                }
                else if (kind == "Spotify")
                {
                    g.DrawArc(pen, cx - s * 0.95f, cy - s * 0.75f, s * 1.9f, s * 1.1f, 205, 130);
                    g.DrawArc(pen, cx - s * 0.72f, cy - s * 0.25f, s * 1.44f, s * 0.85f, 205, 130);
                    g.DrawArc(pen, cx - s * 0.50f, cy + s * 0.22f, s * 1.0f, s * 0.6f, 205, 130);
                }
                else if (kind == "Discord")
                {
                    g.DrawArc(pen, cx - s * 1.0f, cy - s * 0.85f, s * 2.0f, s * 1.7f, 180, 180);
                    g.FillRectangle(brush, cx - s * 1.05f, cy - s * 0.05f, s * 0.42f, s * 0.85f);
                    g.FillRectangle(brush, cx + s * 0.63f, cy - s * 0.05f, s * 0.42f, s * 0.85f);
                    g.FillEllipse(brush, cx - s * 0.45f, cy + s * 0.15f, s * 0.28f, s * 0.28f);
                    g.FillEllipse(brush, cx + s * 0.18f, cy + s * 0.15f, s * 0.28f, s * 0.28f);
                }
                else if (kind == "YouTubeMusic")
                {
                    PointF[] tri = new PointF[] { new PointF(cx - s * 0.5f, cy - s * 0.75f), new PointF(cx - s * 0.5f, cy + s * 0.75f), new PointF(cx + s * 0.85f, cy) };
                    g.FillPolygon(brush, tri);
                }
                else if (kind == "Twitch")
                {
                    g.DrawRectangle(pen, cx - s * 0.9f, cy - s * 0.85f, s * 1.8f, s * 1.45f);
                    g.DrawLine(pen, cx - s * 0.25f, cy - s * 0.35f, cx - s * 0.25f, cy + s * 0.2f);
                    g.DrawLine(pen, cx + s * 0.35f, cy - s * 0.35f, cx + s * 0.35f, cy + s * 0.2f);
                }
                else if (kind == "WhatsApp")
                {
                    g.DrawEllipse(pen, cx - s * 0.95f, cy - s * 0.95f, s * 1.9f, s * 1.9f);
                    g.DrawArc(pen, cx - s * 0.45f, cy - s * 0.45f, s * 0.9f, s * 0.9f, 30, 140);
                }
                else
                {
                    g.DrawEllipse(pen, cx - s * 0.85f, cy - s * 0.85f, s * 1.7f, s * 1.7f);
                    g.FillEllipse(brush, cx - s * 0.3f, cy - s * 0.3f, s * 0.6f, s * 0.6f);
                }
            }
        }
    }

    class MiniIconBox : Control
    {
        public string IconKind;
        public Color Accent;
        public MiniIconBox(string kind, Color accent, int size)
        {
            IconKind = kind; Accent = accent; Size = new Size(size, size);
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }
        protected override void OnPaint(PaintEventArgs e)
        {
            using (SolidBrush pbg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.CardBg))
                e.Graphics.FillRectangle(pbg, ClientRectangle);
            MiniIcons.DrawBadge(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), IconKind, Accent);
        }
    }

    // Vertical-only Scroll Panel: eliminates horizontal scrolling bugs completely!
    class VerticalScrollPanel : Panel
    {
        public VerticalScrollPanel()
        {
            AutoScroll = true;
            AutoScrollMargin = new Size(0, 18);
            DoubleBuffered = true;
            BackColor = Theme.BgCanvas;
        }

        public void PlaceAt(Control c, int x, int logicalY)
        {
            if (c != null) c.Location = new Point(x, logicalY + AutoScrollPosition.Y);
        }

        public int ContentWidth
        {
            get
            {
                int avail = ClientSize.Width - 18;
                return Math.Max(420, avail);
            }
        }

        public void SuppressHorizontalScroll()
        {
            try
            {
                if (AutoScrollPosition.X != 0)
                {
                    AutoScrollPosition = new Point(0, -AutoScrollPosition.Y);
                }
                HorizontalScroll.Maximum = 0;
                HorizontalScroll.Enabled = false;
                HorizontalScroll.Visible = false;
            }
            catch { }
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            base.OnLayout(levent);
            SuppressHorizontalScroll();
        }

        protected override void OnResize(EventArgs eventargs)
        {
            base.OnResize(eventargs);
            SuppressHorizontalScroll();
        }
    }

    class RoundedCard : Panel
    {
        public int CornerRadius;
        public Color BorderColor;
        public Color AccentTopColor;

        public RoundedCard()
        {
            CornerRadius = 12;
            BorderColor = Theme.CardBorder;
            AccentTopColor = Color.Transparent;
            BackColor = Theme.CardBg;
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush parentBrush = new SolidBrush(Parent != null ? Parent.BackColor : Theme.BgCanvas))
                e.Graphics.FillRectangle(parentBrush, ClientRectangle);

            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, CornerRadius))
            {
                using (SolidBrush fill = new SolidBrush(BackColor))
                    e.Graphics.FillPath(fill, path);

                // Optional sleek top glow accent stripe (modern gaming dashboard look)
                if (AccentTopColor.A > 0)
                {
                    Region oldClip = e.Graphics.Clip;
                    e.Graphics.SetClip(path);
                    using (LinearGradientBrush topGrad = new LinearGradientBrush(
                        new Rectangle(0, 0, Math.Max(1, Width), 4),
                        AccentTopColor,
                        Color.FromArgb(40, AccentTopColor.R, AccentTopColor.G, AccentTopColor.B),
                        0f))
                    {
                        e.Graphics.FillRectangle(topGrad, 0, 0, Width, 3);
                    }
                    e.Graphics.Clip = oldClip;
                }

                using (Pen border = new Pen(BorderColor, 1f))
                    e.Graphics.DrawPath(border, path);
            }
        }
    }

    class ModernButton : Control
    {
        public Color FillColor;
        public Color HoverColor;
        public Color TextColor;
        public int CornerRadius;
        private bool _hover;
        private bool _pressed;

        public ModernButton()
        {
            FillColor = Theme.AccentBlue; HoverColor = Color.FromArgb(79, 146, 255); TextColor = Color.White;
            CornerRadius = 8; Cursor = Cursors.Hand; Font = Theme.FontBold9;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; _pressed = false; Invalidate(); base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) { _pressed = true; Invalidate(); } base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { _pressed = false; Invalidate(); base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush pBrush = new SolidBrush(Parent != null ? Parent.BackColor : Theme.CardBg))
                e.Graphics.FillRectangle(pBrush, ClientRectangle);

            Color c = FillColor;
            if (!Enabled) c = Color.FromArgb(38, 45, 58);
            else if (_pressed) c = ControlPaint.Dark(FillColor, 0.10f);
            else if (_hover) c = HoverColor;

            Color cBottom = Enabled ? ControlPaint.Dark(c, 0.08f) : c;
            Rectangle rect = new Rectangle(0, 0, Width - 1, Height - 1);
            using (GraphicsPath path = Theme.CreateRoundedRect(rect, CornerRadius))
            {
                using (LinearGradientBrush brush = new LinearGradientBrush(new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)), c, cBottom, 90f))
                    e.Graphics.FillPath(brush, path);
                if (_hover && Enabled)
                {
                    using (Pen glowPen = new Pen(Color.FromArgb(110, 255, 255, 255), 1f))
                        e.Graphics.DrawPath(glowPen, path);
                }
            }
            TextRenderer.DrawText(e.Graphics, Text, Font, ClientRectangle, Enabled ? TextColor : Theme.TextDim,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }
    }

    class ModernToggle : Control
    {
        private bool _checked;
        public Color ActiveColor;
        public event EventHandler CheckedChanged;

        public bool Checked
        {
            get { return _checked; }
            set { if (_checked != value) { _checked = value; Invalidate(); EventHandler h = CheckedChanged; if (h != null) h(this, EventArgs.Empty); } }
        }

        public ModernToggle()
        {
            Size = new Size(44, 24); ActiveColor = Theme.AccentBlue; Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnClick(EventArgs e) { Checked = !Checked; base.OnClick(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.CardBg))
                e.Graphics.FillRectangle(bg, ClientRectangle);
            Rectangle track = new Rectangle(1, 1, Width - 3, Height - 3);
            using (GraphicsPath path = Theme.CreateRoundedRect(track, (Height - 3) / 2))
            using (SolidBrush tb = new SolidBrush(_checked ? ActiveColor : Color.FromArgb(51, 60, 78)))
                e.Graphics.FillPath(tb, path);
            int knobSize = Height - 8;
            int knobX = _checked ? (Width - knobSize - 4) : 4;
            using (SolidBrush kb = new SolidBrush(Color.White))
                e.Graphics.FillEllipse(kb, knobX, 4, knobSize, knobSize);
        }
    }

    class ModernProgressBar : Control
    {
        private int _value;
        public Color BarColor;

        public int Value
        {
            get { return _value; }
            set { int v = Math.Max(0, Math.Min(100, value)); if (_value != v) { _value = v; Invalidate(); } }
        }

        public ModernProgressBar()
        {
            Size = new Size(180, 8); BarColor = Theme.AccentBlue;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush pbg = new SolidBrush(Parent != null ? Parent.BackColor : Theme.CardBg))
                e.Graphics.FillRectangle(pbg, ClientRectangle);
            int rad = Math.Max(2, Height / 2);
            using (GraphicsPath tp = Theme.CreateRoundedRect(new Rectangle(0, 0, Width - 1, Height - 1), rad))
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(37, 45, 60)))
                e.Graphics.FillPath(tb, tp);
            int fillW = (int)Math.Round((Width - 1) * (_value / 100.0));
            if (fillW > 2)
                using (GraphicsPath fp = Theme.CreateRoundedRect(new Rectangle(0, 0, fillW, Height - 1), rad))
                using (SolidBrush fb = new SolidBrush(BarColor))
                    e.Graphics.FillPath(fb, fp);
        }
    }

    class RamHistoryChart : Control
    {
        private readonly List<int> _samples;

        public RamHistoryChart()
        {
            _samples = new List<int>(48); DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        public void PushSample(int ramPct)
        {
            _samples.Add(Math.Max(0, Math.Min(100, ramPct)));
            while (_samples.Count > 45) _samples.RemoveAt(0);
            if (Visible) Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(Theme.InputBg)) g.FillRectangle(bg, ClientRectangle);
            using (Pen grid = new Pen(Color.FromArgb(32, 40, 54), 1))
                for (int pct = 25; pct <= 75; pct += 25)
                { int y = Height - (int)(Height * (pct / 100.0)); g.DrawLine(grid, 0, y, Width, y); }
            if (_samples.Count < 2) return;
            PointF[] pts = new PointF[_samples.Count];
            float stepX = (float)(Width - 8) / Math.Max(1, _samples.Count - 1);
            for (int i = 0; i < _samples.Count; i++)
                pts[i] = new PointF(4 + i * stepX, (Height - 6) - ((Height - 12) * (_samples[i] / 100f)));
            using (GraphicsPath area = new GraphicsPath())
            {
                area.AddLine(pts[0].X, Height, pts[0].X, pts[0].Y);
                area.AddLines(pts);
                area.AddLine(pts[pts.Length - 1].X, pts[pts.Length - 1].Y, pts[pts.Length - 1].X, Height);
                area.CloseFigure();
                using (LinearGradientBrush lg = new LinearGradientBrush(
                    new Rectangle(0, 0, Math.Max(1, Width), Math.Max(1, Height)),
                    Color.FromArgb(75, 59, 130, 246), Color.FromArgb(8, 59, 130, 246), 90f))
                    g.FillPath(lg, area);
            }
            using (Pen line = new Pen(Theme.AccentBlue, 2.2f)) g.DrawLines(line, pts);
        }
    }

    class SidebarNavButton : Control
    {
        public bool Selected;
        public string Glyph;
        private bool _hover;

        public SidebarNavButton(string glyph, string title)
        {
            Glyph = glyph; Text = title; Size = new Size(184, 42); Cursor = Cursors.Hand;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer, true);
        }

        protected override void OnMouseEnter(EventArgs e) { _hover = true; Invalidate(); base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { _hover = false; Invalidate(); base.OnMouseLeave(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(Theme.SidebarBg)) e.Graphics.FillRectangle(bg, ClientRectangle);
            if (Selected || _hover)
                using (GraphicsPath p = Theme.CreateRoundedRect(new Rectangle(6, 2, Width - 12, Height - 4), 8))
                using (SolidBrush b = new SolidBrush(Selected ? Color.FromArgb(30, 41, 59) : Color.FromArgb(24, 31, 44)))
                    e.Graphics.FillPath(b, p);
            if (Selected)
                using (SolidBrush bar = new SolidBrush(Theme.AccentBlue))
                using (GraphicsPath p = Theme.CreateRoundedRect(new Rectangle(6, 9, 4, Height - 18), 2))
                    e.Graphics.FillPath(bar, p);
            Color fg = Selected ? Theme.TextPrimary : (_hover ? Theme.TextPrimary : Theme.TextSecondary);
            TextRenderer.DrawText(e.Graphics, Glyph, Theme.FontGlyph, new Rectangle(18, 0, 26, Height), Selected ? Theme.AccentBlue : fg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(e.Graphics, Text, Selected ? Theme.FontBold95 : Theme.FontReg95, new Rectangle(48, 0, Width - 54, Height), fg, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
        }
    }

    class AppSettings
    {
        public bool AutoCloseEnabled;
        public bool AutoKillSuspended;
        public bool StrictTaskbarGuard;
        public bool GamingGuardEnabled;
        public bool AutoGamePriority;
        public bool AutoBoostOnGameStart;
        public bool AutoTimerResolution;
        public bool GamingFocusMode;
        public bool LaptopBatterySaver;
        public string AiProvider;
        public string AiModel;
        public string AiCustomEndpoint;
        public bool ShowHudOverlay;
        public bool HideHudInFullscreen;
        public bool ShowToastNotifications;
        public int HudX;
        public int HudY;
        public long LifetimeFreedMB;
        public int LifetimeKilledProcesses;
        public HashSet<string> Whitelist;
        public List<string> CustomGameExes;
        public string UpdateRepo;
        public bool AutoCheckUpdates;
        public bool DiagnosticsConsentAsked;
        public bool DiagnosticsEnabled;
        public Dictionary<string, string> CustomGameConfigs;
        public bool BrowserBgDisabled;
        public bool WidgetsDisabled;
        public bool TaskbarEndTaskEnabled;
        public bool GameDvrDisabled;
        public bool MouseAccelDisabled;
        public Dictionary<string, int> GameLaunchCounts;
        public Dictionary<string, string> GameLastPlayed;
        public HashSet<string> HighPriorityGames;
        public HashSet<string> ConfirmedDrivers;

        private static string SettingsDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrueClose"); } }
        private static string SettingsFile { get { return Path.Combine(SettingsDir, "settings.ini"); } }

        public AppSettings()
        {
            AutoCloseEnabled = true; AutoKillSuspended = true; StrictTaskbarGuard = true;
            GamingGuardEnabled = true; AutoGamePriority = true; AutoBoostOnGameStart = true; AutoTimerResolution = true; GamingFocusMode = true; LaptopBatterySaver = true; AiProvider = "Gemini"; AiModel = "gemini-2.5-flash"; AiCustomEndpoint = ""; ShowHudOverlay = true;
            HideHudInFullscreen = true; ShowToastNotifications = true;
            HudX = -1; HudY = -1; LifetimeFreedMB = 0; LifetimeKilledProcesses = 0;
            Whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CustomGameExes = new List<string>();
            UpdateRepo = "";
            AutoCheckUpdates = true;
            DiagnosticsConsentAsked = false;
            DiagnosticsEnabled = false;
            CustomGameConfigs = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            BrowserBgDisabled = IsBrowserBgDisabled();
            WidgetsDisabled = IsWidgetsDisabled();
            TaskbarEndTaskEnabled = IsTaskbarEndTaskEnabled();
            GameDvrDisabled = IsGameDvrDisabled();
            MouseAccelDisabled = NativeMethods.IsMouseAccelDisabled();
            GameLaunchCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            GameLastPlayed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HighPriorityGames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            ConfirmedDrivers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        public static AppSettings Load()
        {
            AppSettings s = new AppSettings();
            try
            {
                if (!File.Exists(SettingsFile)) return s;
                foreach (string raw in File.ReadAllLines(SettingsFile, Encoding.UTF8))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    int eq = line.IndexOf('='); if (eq <= 0) continue;
                    string key = line.Substring(0, eq).Trim(); string val = line.Substring(eq + 1).Trim();

                    if (key == "AutoCloseEnabled") s.AutoCloseEnabled = (val == "1");
                    else if (key == "AutoKillSuspended") s.AutoKillSuspended = (val == "1");
                    else if (key == "StrictTaskbarGuard") s.StrictTaskbarGuard = (val == "1");
                    else if (key == "GamingGuardEnabled") s.GamingGuardEnabled = (val == "1");
                    else if (key == "AutoGamePriority") s.AutoGamePriority = (val == "1");
                    else if (key == "AutoBoostOnGameStart") s.AutoBoostOnGameStart = (val == "1");
                    else if (key == "AutoTimerResolution") s.AutoTimerResolution = (val == "1");
                    else if (key == "GamingFocusMode") s.GamingFocusMode = (val == "1");
                    else if (key == "LaptopBatterySaver") s.LaptopBatterySaver = (val == "1");
                    else if (key == "AiProvider" && val.Length > 0) s.AiProvider = val;
                    else if (key == "AiModel" && val.Length > 0) s.AiModel = val;
                    else if (key == "AiCustomEndpoint") s.AiCustomEndpoint = val;
                    else if (key == "ShowHudOverlay") s.ShowHudOverlay = (val == "1");
                    else if (key == "HideHudInFullscreen") s.HideHudInFullscreen = (val == "1");
                    else if (key == "ShowToastNotifications") s.ShowToastNotifications = (val == "1");
                    else if (key == "HudX") { int v; if (int.TryParse(val, out v)) s.HudX = v; }
                    else if (key == "HudY") { int v; if (int.TryParse(val, out v)) s.HudY = v; }
                    else if (key == "LifetimeFreedMB") { long v; if (long.TryParse(val, out v)) s.LifetimeFreedMB = v; }
                    else if (key == "LifetimeKilledProcesses") { int v; if (int.TryParse(val, out v)) s.LifetimeKilledProcesses = v; }
                    else if (key == "Whitelist" && val.Length > 0)
                        foreach (string item in val.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                        { string c = item.Trim(); if (c.Length > 0) s.Whitelist.Add(c); }
                    else if (key == "CustomGameExes" && val.Length > 0)
                        foreach (string item in val.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                        { string c = item.Trim(); if (c.Length > 0) s.CustomGameExes.Add(c); }
                    else if (key == "UpdateRepo") s.UpdateRepo = val;
                    else if (key == "AutoCheckUpdates") s.AutoCheckUpdates = (val == "1");
                    else if (key == "DiagnosticsConsentAsked") s.DiagnosticsConsentAsked = (val == "1");
                    else if (key == "DiagnosticsEnabled") s.DiagnosticsEnabled = (val == "1");
                    else if (key == "BrowserBgDisabled") s.BrowserBgDisabled = (val == "1");
                    else if (key == "WidgetsDisabled") s.WidgetsDisabled = (val == "1");
                    else if (key == "TaskbarEndTaskEnabled") s.TaskbarEndTaskEnabled = (val == "1");
                    else if (key == "GameDvrDisabled") s.GameDvrDisabled = (val == "1");
                    else if (key == "MouseAccelDisabled") s.MouseAccelDisabled = (val == "1");
                    else if (key.StartsWith("GLaunch_")) { int cnt; if (int.TryParse(val, out cnt)) s.GameLaunchCounts[key.Substring(8)] = cnt; }
                    else if (key.StartsWith("GLast_")) { s.GameLastPlayed[key.Substring(6)] = val; }
                    else if (key == "HighPriorityGames" && val.Length > 0) foreach (string item in val.Split(';')) if (item.Trim().Length > 0) s.HighPriorityGames.Add(item.Trim());
                    else if (key == "ConfirmedDrivers" && val.Length > 0) foreach (string item in val.Split('|')) if (item.Trim().Length > 0) s.ConfirmedDrivers.Add(item.Trim());
                    else if (key.StartsWith("GameCfg_")) { string gn = key.Substring(8); if (gn.Length > 0 && val.Length > 0) s.CustomGameConfigs[gn] = val; }
                }
            }
            catch { }
            return s;
        }

        public void Save()
        {
            try
            {
                if (!Directory.Exists(SettingsDir)) Directory.CreateDirectory(SettingsDir);
                List<string> lines = new List<string>();
                lines.Add("AutoCloseEnabled=" + (AutoCloseEnabled ? "1" : "0"));
                lines.Add("AutoKillSuspended=" + (AutoKillSuspended ? "1" : "0"));
                lines.Add("StrictTaskbarGuard=" + (StrictTaskbarGuard ? "1" : "0"));
                lines.Add("GamingGuardEnabled=" + (GamingGuardEnabled ? "1" : "0"));
                lines.Add("AutoGamePriority=" + (AutoGamePriority ? "1" : "0"));
                lines.Add("AutoBoostOnGameStart=" + (AutoBoostOnGameStart ? "1" : "0"));
                lines.Add("AutoTimerResolution=" + (AutoTimerResolution ? "1" : "0"));
                lines.Add("GamingFocusMode=" + (GamingFocusMode ? "1" : "0"));
                lines.Add("LaptopBatterySaver=" + (LaptopBatterySaver ? "1" : "0"));
                lines.Add("AiProvider=" + (AiProvider ?? "Gemini"));
                lines.Add("AiModel=" + (AiModel ?? "gemini-2.5-flash"));
                lines.Add("AiCustomEndpoint=" + (AiCustomEndpoint ?? ""));
                lines.Add("ShowHudOverlay=" + (ShowHudOverlay ? "1" : "0"));
                lines.Add("HideHudInFullscreen=" + (HideHudInFullscreen ? "1" : "0"));
                lines.Add("ShowToastNotifications=" + (ShowToastNotifications ? "1" : "0"));
                lines.Add("HudX=" + HudX.ToString());
                lines.Add("HudY=" + HudY.ToString());
                lines.Add("LifetimeFreedMB=" + LifetimeFreedMB.ToString());
                lines.Add("LifetimeKilledProcesses=" + LifetimeKilledProcesses.ToString());
                lines.Add("Whitelist=" + string.Join(";", Whitelist.OrderBy(x => x).ToArray()));
                lines.Add("CustomGameExes=" + string.Join("|", CustomGameExes.ToArray()));
                lines.Add("UpdateRepo=" + (UpdateRepo ?? ""));
                lines.Add("AutoCheckUpdates=" + (AutoCheckUpdates ? "1" : "0"));
                lines.Add("DiagnosticsConsentAsked=" + (DiagnosticsConsentAsked ? "1" : "0"));
                lines.Add("DiagnosticsEnabled=" + (DiagnosticsEnabled ? "1" : "0"));
                lines.Add("BrowserBgDisabled=" + (BrowserBgDisabled ? "1" : "0"));
                lines.Add("WidgetsDisabled=" + (WidgetsDisabled ? "1" : "0"));
                lines.Add("TaskbarEndTaskEnabled=" + (TaskbarEndTaskEnabled ? "1" : "0"));
                lines.Add("GameDvrDisabled=" + (GameDvrDisabled ? "1" : "0"));
                lines.Add("MouseAccelDisabled=" + (MouseAccelDisabled ? "1" : "0"));
                foreach (KeyValuePair<string, int> kv in GameLaunchCounts) lines.Add("GLaunch_" + kv.Key + "=" + kv.Value);
                foreach (KeyValuePair<string, string> kv in GameLastPlayed) lines.Add("GLast_" + kv.Key + "=" + kv.Value);
                lines.Add("HighPriorityGames=" + string.Join(";", HighPriorityGames.OrderBy(x => x).ToArray()));
                lines.Add("ConfirmedDrivers=" + string.Join("|", ConfirmedDrivers.OrderBy(x => x).ToArray()));
                foreach (KeyValuePair<string, string> kv in CustomGameConfigs) lines.Add("GameCfg_" + kv.Key + "=" + kv.Value);
                File.WriteAllLines(SettingsFile, lines.ToArray(), Encoding.UTF8);
            }
            catch { }
        }

        public static bool IsAutostartEnabled()
        {
            try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false)) return (key != null && key.GetValue("TrueClose") != null); }
            catch { return false; }
        }

        public static void SetAutostart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                {
                    if (key == null) return;
                    if (enable) key.SetValue("TrueClose", "\"" + Application.ExecutablePath + "\" --minimized");
                    else if (key.GetValue("TrueClose") != null) key.DeleteValue("TrueClose", false);
                }
            }
            catch { }
        }

        public static bool IsTaskbarEndTaskEnabled()
        {
            try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings", false)) return (key != null && key.GetValue("TaskbarEndTask") != null && Convert.ToInt32(key.GetValue("TaskbarEndTask")) == 1); }
            catch { return false; }
        }

        public static void SetTaskbarEndTask(bool enable)
        {
            try { using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced\TaskbarDeveloperSettings")) if (key != null) key.SetValue("TaskbarEndTask", enable ? 1 : 0, RegistryValueKind.DWord); }
            catch { }
        }

        public static bool IsGameDvrDisabled()
        {
            try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore", false)) return (key != null && key.GetValue("GameDVR_Enabled") != null && Convert.ToInt32(key.GetValue("GameDVR_Enabled")) == 0); }
            catch { return false; }
        }

        public static void SetGameDvrDisabled(bool disable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"System\GameConfigStore")) if (key != null) key.SetValue("GameDVR_Enabled", disable ? 0 : 1, RegistryValueKind.DWord);
                using (RegistryKey key2 = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\GameDVR")) if (key2 != null) key2.SetValue("AppCaptureEnabled", disable ? 0 : 1, RegistryValueKind.DWord);
                using (RegistryKey gm = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\Microsoft\GameBar")) if (gm != null) gm.SetValue("AutoGameModeEnabled", 1, RegistryValueKind.DWord);
            }
            catch { }
        }

        public static bool IsBrowserBgDisabled()
        {
            try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Policies\Microsoft\Edge", false)) return (key != null && key.GetValue("StartupBoostEnabled") != null && Convert.ToInt32(key.GetValue("StartupBoostEnabled")) == 0); }
            catch { return false; }
        }

        public static void SetBrowserBgDisabled(bool disable)
        {
            try { using (RegistryKey edge = Registry.CurrentUser.CreateSubKey(@"Software\Policies\Microsoft\Edge")) if (edge != null) { edge.SetValue("StartupBoostEnabled", disable ? 0 : 1, RegistryValueKind.DWord); edge.SetValue("BackgroundModeEnabled", disable ? 0 : 1, RegistryValueKind.DWord); } } catch { }
            try { using (RegistryKey edgeUser = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Edge\Main")) if (edgeUser != null) edgeUser.SetValue("StartupBoostEnabled", disable ? 0 : 1, RegistryValueKind.DWord); } catch { }
            try { using (RegistryKey chrome = Registry.CurrentUser.CreateSubKey(@"Software\Policies\Google\Chrome")) if (chrome != null) chrome.SetValue("BackgroundModeEnabled", disable ? 0 : 1, RegistryValueKind.DWord); } catch { }
            try { using (RegistryKey brave = Registry.CurrentUser.CreateSubKey(@"Software\Policies\BraveSoftware\Brave")) if (brave != null) brave.SetValue("BackgroundModeEnabled", disable ? 0 : 1, RegistryValueKind.DWord); } catch { }
        }

        public static bool IsWidgetsDisabled()
        {
            try { using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced", false)) return (key != null && key.GetValue("TaskbarDa") != null && Convert.ToInt32(key.GetValue("TaskbarDa")) == 0); }
            catch { return false; }
        }

        public static void SetWidgetsDisabled(bool disable)
        {
            try { using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced")) if (key != null) key.SetValue("TaskbarDa", disable ? 0 : 1, RegistryValueKind.DWord); }
            catch { }
        }
    }

    enum AppStatus { Open, Game, Whitelisted, Suspended, Background, Bloat }

    class TrackedWindow
    {
        public IntPtr Hwnd;
        public uint Pid;
        public string ProcessName;
        public string ExePath;
        public DateTime FirstSeenUtc;
    }

    class PendingKill
    {
        public string ProcessName;
        public string ExePath;
        public DateTime DueUtc;
        public string Reason;
    }

    class ProcessSummary
    {
        public string Name;
        public string DisplayName;
        public long RamKB;
        public int Count;
        public AppStatus Status;
        public string ExePath;

        public string FormatRam()
        {
            double mb = RamKB / 1024.0;
            if (mb >= 10.0) return string.Format("{0:F0} MB", mb);
            return string.Format("{0:F1} MB", mb);
        }
    }

    class KillEventArgs : EventArgs
    {
        public string ProcessName;
        public long FreedKB;
        public int KilledCount;
        public int RemainingCount;
        public bool VerifiedZero;
        public string Reason;
    }

    class ProcessEngine
    {
        private readonly string _winDir;
        private readonly HashSet<string> _coreSystemProtected;
        private readonly HashSet<string> _safeBloatTargets;
        private readonly HashSet<string> _protectedStorePrefixes;
        private readonly HashSet<string> _genericParentFolders;
        private readonly string[] _gamePathHints;
        private readonly string[] _gameExeHints;
        private readonly HashSet<string> _launcherNames;
        private readonly Dictionary<string, string[]> _relatedGroups;
        private readonly string[] _familyPrefixes;

        private readonly Dictionary<IntPtr, TrackedWindow> _trackedWindows;
        private readonly Dictionary<string, PendingKill> _pendingKills;
        private readonly Dictionary<string, PendingKill> _deferredLauncherKills;
        private DateTime _lastGameSeenUtc;
        private readonly Dictionary<string, DateTime> _suspendedFirstSeen;
        private readonly Dictionary<uint, string> _pidPathCache;
        private readonly HashSet<int> _boostedGamePids;
        private readonly HashSet<string> _activeVerifiedKills;
        private readonly object _killLock = new object();

        private DateTime _lastSuspendedScanUtc;
        private DateTime _lastStrictSweepUtc;
        private DateTime _lastCacheClearUtc;

        public event EventHandler<KillEventArgs> ProcessAutoKilled;
        public event EventHandler<string> GameStartedAutoBoost;
        private bool _wasGameActivePrevTick;
        private bool _timerResActive;
        private readonly HashSet<int> _focusThrottledPids = new HashSet<int>();

        public ProcessEngine()
        {
            _winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
            _trackedWindows = new Dictionary<IntPtr, TrackedWindow>();
            _pendingKills = new Dictionary<string, PendingKill>(StringComparer.OrdinalIgnoreCase);
            _deferredLauncherKills = new Dictionary<string, PendingKill>(StringComparer.OrdinalIgnoreCase);
            _lastGameSeenUtc = DateTime.MinValue;
            _suspendedFirstSeen = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            _pidPathCache = new Dictionary<uint, string>();
            _boostedGamePids = new HashSet<int>();
            _activeVerifiedKills = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _lastSuspendedScanUtc = DateTime.MinValue;
            _lastStrictSweepUtc = DateTime.MinValue;
            _lastCacheClearUtc = DateTime.UtcNow;

            _coreSystemProtected = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "System", "Idle", "Registry", "smss", "csrss", "wininit", "services", "lsass",
                "svchost", "fontdrvhost", "winlogon", "dwm", "Memory Compression", "WUDFHost",
                "TrueClose", "explorer", "ApplicationFrameHost", "Taskmgr", "SystemSettings",
                "SearchHost", "SearchIndexer", "StartMenuExperienceHost", "ShellExperienceHost",
                "TextInputHost", "LockApp", "conhost", "WindowsTerminal", "cmd", "powershell", "pwsh",
                "MsMpEng", "NisSrv", "SecurityHealthSystray", "SecurityHealthService", "SecHealthUI",
                "audiodg", "ctfmon", "RuntimeBroker", "sihost", "spoolsv", "WmiPrvSE", "dllhost",
                "ShellHost", "SmartScreen", "PickerHost", "CredentialUIBroker", "taskhostw", "msedgewebview2",
                "dasHost", "AggregatorHost", "MoUsoCoreWorker", "TiWorker", "TrustedInstaller",
                "RadeonSoftware", "AMDRSServ", "AMDRSSrcExt", "cncmd", "amdow", "atieclxx", "atiesrxx",
                "nvcontainer", "NVDisplay.Container", "NVIDIA Share", "NVIDIA Overlay",
                "GamingServices", "GamingServicesNet", "BEService", "EasyAntiCheat", "EasyAntiCheat_EOS",
                "vgc", "vgtray", "EAAntiCheat.GameService", "SGuard64", "SGuardSvc64", "ACE-Tray", "AntiCheatExpert",
                "MozaPitHouse", "VRS", "iCUE", "Corsair.Service", "LGHUB", "lghub_agent",
                "NordVPN", "nordvpn-service", "RtkAudUService64", "NahimicService", "OpenConsole"
            };

            _safeBloatTargets = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "Spotify", "SpotifyLauncher", "SpotifyWebHelper", "SpotifyMigrator", "SpotifyStartupTask", "SpotifyCrashService",
                "ChatGPT", "Claude", "AnthropicClaude", "Copilot", "Widgets", "WidgetService",
                "PhoneExperienceHost", "CrossDeviceService", "YourPhone", "OneDrive",
                "OneDriveStandaloneUpdater", "FileCoAuth", "ms-teams", "Teams", "Skype",
                "XboxPcApp", "XboxPcAppFT", "XboxAppServices", "XboxGameBarWidgets",
                "GameBar", "GameBarFTServer", "Clipchamp", "Microsoft.Photos", "PhotosApp",
                "WinStore.App", "Cortana", "msedge", "MicrosoftEdgeUpdate",
                "BraveUpdate", "BraveCrashHandler", "BraveCrashHandler64",
                "GoogleUpdate", "GoogleCrashHandler", "GoogleCrashHandler64",
                "CrashReportClient", "CCXProcess", "CCLibrary", "CoreSync", "AdobeUpdateService",
                "Discord", "steamwebhelper", "steam", "EpicGamesLauncher", "EpicWebHelper",
                "EADesktop", "EABackgroundService", "UbisoftConnect", "upc",
                "RiotClientServices", "RiotClientUx", "Battle.net", "Agent", "Update",
                "ScreenClippingHost", "SnippingTool", "CalculatorApp", "Notepad", "mspaint",
                "HxTsr", "olk", "Outlook", "Slack", "Telegram", "WhatsApp", "Overwolf", "OverwolfBrowser"
            };

            _protectedStorePrefixes = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "microsoftwindows.client", "microsoft.ui.", "microsoft.vclibs.",
                "microsoft.net.", "microsoft.directx.", "microsoft.services.store",
                "microsoft.desktopappinstaller", "microsoft.gamingservices", "microsoft.sechealthui",
                "microsoft.aad.", "microsoft.accountscontrol", "microsoft.bioenrollment",
                "microsoft.lockapp", "microsoft.windowsterminal",
                "advancedmicrodevicesinc", "nvidiacorp", "realteksemiconductor"
            };

            _genericParentFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "program files", "program files (x86)", "common files", "windowsapps",
                "microsoft", "google", "adobe", "programs", "local", "roaming",
                "temp", "packages", "desktop", "downloads", "windows", "system32", "syswow64"
            };

            _gamePathHints = new string[]
            {
                @"\steamapps\common\", @"\epic games\", @"\riot games\", @"\ea games\",
                @"\ubisoft game launcher\games\", @"\gog galaxy\games\", @"\xboxgames\",
                @"\delta force\", @"\deltaforce\", @"\battlefield", @"\call of duty",
                @"\fortnite\", @"\roblox\", @"\iracing\", @"\assetto corsa",
                @"\beamng", @"\le mans ultimate", @"\raceroom", @"\minecraft"
            };

            _gameExeHints = new string[]
            {
                "-win64-shipping", "-win32-shipping", "deltaforce", "fortniteclient",
                "robloxplayerbeta", "bf6", "bf2042", "cs2", "valorant", "acs", "acc",
                "ac2-", "acevo", "beamng", "iracingsim", "lemansultimate", "eurotrucks2",
                "amtrucks", "flightsimulator", "rdr2", "gta5", "overwatch", "cod", "javaw"
            };

            _launcherNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "steam", "steamwebhelper", "epicgameslauncher", "epicwebhelper",
                "eadesktop", "eabackgroundservice", "ubisoftconnect", "upc",
                "riotclientux", "riotclientservices", "battle.net", "agent",
                "df_launcher", "delta_force_launcher", "launcher", "garena", "wegame"
            };

            string[] spotifyGroup = new string[] { "spotify", "spotifylauncher", "spotifywebhelper", "spotifymigrator", "spotifystartuptask", "spotifycrashservice" };
            _relatedGroups = new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
            {
                { "spotify", spotifyGroup },
                { "spotifylauncher", spotifyGroup },
                { "spotifywebhelper", spotifyGroup },
                { "spotifymigrator", spotifyGroup },
                { "steamwebhelper", new string[] { "steamwebhelper", "steam" } },
                { "steam", new string[] { "steam", "steamwebhelper" } },
                { "epicwebhelper", new string[] { "epicwebhelper", "epicgameslauncher" } },
                { "epicgameslauncher", new string[] { "epicgameslauncher", "epicwebhelper" } },
                { "battle.net", new string[] { "battle.net", "agent" } },
                { "eadesktop", new string[] { "eadesktop", "eabackgroundservice" } },
                { "ubisoftconnect", new string[] { "ubisoftconnect", "upc" } },
                { "riotclientux", new string[] { "riotclientux", "riotclientservices" } },
                { "robloxplayerbeta", new string[] { "robloxplayerbeta", "robloxplayerlauncher" } },
                { "chatgpt", new string[] { "chatgpt", "chatgpthelper" } },
                { "claude", new string[] { "claude", "anthropicclaude" } },
                { "widgets", new string[] { "widgets", "widgetservice" } },
                { "widgetservice", new string[] { "widgetservice", "widgets" } },
                { "phoneexperiencehost", new string[] { "phoneexperiencehost", "crossdeviceservice", "yourphone" } }
            };

            _familyPrefixes = new string[] { "spotify", "chatgpt", "claude", "discord", "roblox", "epic", "ubisoft", "riotclient", "overwolf" };
        }

        private string GetCachedPath(uint pid)
        {
            string cached;
            if (_pidPathCache.TryGetValue(pid, out cached)) return cached;
            string p = NativeMethods.GetProcessImagePath(pid);
            _pidPathCache[pid] = p;
            return p;
        }

        public string GetDedicatedAppRoot(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            string low = exePath.ToLowerInvariant();
            if (low.StartsWith(_winDir)) return null;

            // 1. Windows Store / MSIX package folder: ALWAYS 100% isolated per app!
            int waIdx = low.IndexOf(@"\windowsapps\");
            if (waIdx >= 0)
            {
                int start = waIdx + 13;
                int nextSlash = low.IndexOf('\\', start);
                if (nextSlash > start)
                {
                    return low.Substring(0, nextSlash + 1);
                }
            }

            // 2. Standard app directory (only if folder name is specific, not generic)
            string dir = Path.GetDirectoryName(low);
            if (string.IsNullOrEmpty(dir)) return null;
            string folderName = Path.GetFileName(dir);
            if (string.IsNullOrEmpty(folderName) || _genericParentFolders.Contains(folderName)) return null;
            if (dir.Length < 22) return null;

            // If inside versioned subfolder like ...\Discord\app-1.0.9\ or ...\AnthropicClaude\app-0.7\
            if (folderName.StartsWith("app-") || folderName.StartsWith("version"))
            {
                string parentDir = Path.GetDirectoryName(dir);
                if (!string.IsNullOrEmpty(parentDir))
                {
                    string parentName = Path.GetFileName(parentDir);
                    if (!string.IsNullOrEmpty(parentName) && !_genericParentFolders.Contains(parentName) && parentDir.Length >= 18)
                        return parentDir + "\\";
                }
            }
            return dir + "\\";
        }

        public string[] GetGroupMembers(string procName)
        {
            string[] group;
            if (_relatedGroups.TryGetValue(procName, out group)) return group;
            return new string[] { procName };
        }

        public bool IsCoreSystemProcess(string procName, string path)
        {
            if (string.IsNullOrEmpty(procName)) return true;
            if (_coreSystemProtected.Contains(procName)) return true;
            if (_safeBloatTargets.Contains(procName)) return false;
            if (string.IsNullOrEmpty(path)) return true;

            string lowerPath = path.ToLowerInvariant();
            if (lowerPath.StartsWith(_winDir)) return true;
            if (lowerPath.Contains(@"\windows\systemapps\")) return true;
            if (lowerPath.Contains(@"\windows\immersivecontrolpanel\")) return true;

            int waIdx = lowerPath.IndexOf(@"\windowsapps\");
            if (waIdx >= 0)
            {
                string after = lowerPath.Substring(waIdx + 13);
                foreach (string pref in _protectedStorePrefixes)
                    if (after.StartsWith(pref)) return true;
            }
            return false;
        }

        public bool IsGroupProtected(string procName, HashSet<string> whitelist)
        {
            foreach (string m in GetGroupMembers(procName))
            {
                if (_coreSystemProtected.Contains(m)) return true;
                if (whitelist.Contains(m)) return true;
            }
            return false;
        }

        public bool LooksLikeGame(string procName, string path)
        {
            string lowName = (procName ?? "").ToLowerInvariant();
            string lowPath = (path ?? "").ToLowerInvariant();
            foreach (string hint in _gameExeHints) if (lowName.Contains(hint)) return true;
            foreach (string ph in _gamePathHints) if (lowPath.Contains(ph)) return true;
            return false;
        }

        public string GetFriendlyName(string procName)
        {
            string l = (procName ?? "").ToLowerInvariant();
            if (l.StartsWith("spotify")) return "Spotify";
            if (l == "steamwebhelper" || l == "steam") return "Steam";
            if (l == "epicwebhelper" || l == "epicgameslauncher") return "Epic Games";
            if (l.StartsWith("roblox")) return "Roblox";
            if (l == "eadesktop" || l == "eabackgroundservice") return "EA App";
            if (l == "ubisoftconnect" || l == "upc") return "Ubisoft Connect";
            if (l.StartsWith("riotclient")) return "Riot Client";
            if (l == "discord") return "Discord";
            if (l.StartsWith("chatgpt")) return "ChatGPT";
            if (l == "claude" || l == "anthropicclaude") return "Claude";
            if (l == "copilot") return "Microsoft Copilot";
            if (l == "widgets" || l == "widgetservice") return "Windows Widgets";
            if (l == "phoneexperiencehost" || l == "crossdeviceservice") return "Smartphone-Link";
            if (l == "msedge") return "Microsoft Edge";
            if (l == "msedgewebview2") return "Edge WebView2";
            if (l == "onedrive") return "OneDrive";
            if (l == "brave") return "Brave Browser";
            if (l == "chrome") return "Google Chrome";
            if (l == "firefox") return "Firefox";
            return procName;
        }

        private uint ResolveRealWindowPid(IntPtr hWnd, out string procName, out string path)
        {
            procName = null; path = null;
            uint pid;
            NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
            if (pid == 0) return 0;

            path = GetCachedPath(pid);
            if (!string.IsNullOrEmpty(path)) procName = Path.GetFileNameWithoutExtension(path);

            if (string.Equals(procName, "ApplicationFrameHost", StringComparison.OrdinalIgnoreCase))
            {
                uint realPid = 0;
                NativeMethods.EnumChildWindows(hWnd, delegate(IntPtr child, IntPtr lp)
                {
                    uint cpid;
                    NativeMethods.GetWindowThreadProcessId(child, out cpid);
                    if (cpid != 0 && cpid != pid) { realPid = cpid; return false; }
                    return true;
                }, IntPtr.Zero);

                if (realPid != 0)
                {
                    pid = realPid;
                    path = GetCachedPath(pid);
                    procName = !string.IsNullOrEmpty(path) ? Path.GetFileNameWithoutExtension(path) : null;
                }
            }
            return pid;
        }

        private bool IsTaskbarWindowStrict(IntPtr hWnd)
        {
            if (!NativeMethods.IsWindowVisible(hWnd)) return false;
            if (NativeMethods.IsWindowCloaked(hWnd)) return false;

            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            bool isAppWin = (exStyle & NativeMethods.WS_EX_APPWINDOW) != 0;
            bool isToolWin = (exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0;
            if (isToolWin && !isAppWin) return false;

            IntPtr owner = NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER);
            if (owner != IntPtr.Zero && !isAppWin) return false;

            string title = NativeMethods.GetWindowTitleSafe(hWnd);
            if (title == "Default IME" || title == "MSCTFIME UI" || title == "GDI+ Window") return false;

            if (NativeMethods.IsIconic(hWnd)) return (title.Length > 0);

            NativeMethods.RECT r;
            if (!NativeMethods.GetWindowRect(hWnd, out r)) return false;
            int w = r.Right - r.Left; int h = r.Bottom - r.Top;
            if (w >= 640 && h >= 400) return true;
            return (title.Length > 0 && w >= 180 && h >= 100);
        }

        private bool IsQualifyingTrackWindow(IntPtr hWnd)
        {
            if (!NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd) || NativeMethods.IsWindowCloaked(hWnd)) return false;
            int exStyle = NativeMethods.GetWindowLong(hWnd, NativeMethods.GWL_EXSTYLE);
            if ((exStyle & NativeMethods.WS_EX_TOOLWINDOW) != 0) return false;
            IntPtr owner = NativeMethods.GetWindow(hWnd, NativeMethods.GW_OWNER);
            if (owner != IntPtr.Zero && (exStyle & NativeMethods.WS_EX_APPWINDOW) == 0) return false;

            NativeMethods.RECT rect;
            if (!NativeMethods.GetWindowRect(hWnd, out rect)) return false;
            int w = rect.Right - rect.Left; int h = rect.Bottom - rect.Top;
            if (w < 240 || h < 140) return false;
            return (NativeMethods.GetWindowTextLength(hWnd) > 0 || (w >= 800 && h >= 500));
        }

        private bool IsProcessSuspendedByPid(uint pid)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    ProcessThreadCollection threads = p.Threads;
                    if (threads == null || threads.Count == 0) return false;
                    foreach (ProcessThread t in threads)
                    {
                        if (t.ThreadState != System.Diagnostics.ThreadState.Wait || t.WaitReason != ThreadWaitReason.Suspended)
                            return false;
                    }
                    return true;
                }
            }
            catch { return false; }
        }

        public static bool IsSteamGameRunningByRegistry()
        {
            try
            {
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", false))
                {
                    if (rk != null)
                    {
                        object v = rk.GetValue("RunningAppID");
                        if (v != null && Convert.ToInt32(v) > 0) return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private bool IsLauncherProcess(string procName)
        {
            return _launcherNames.Contains(procName ?? "");
        }

        private bool IsRealGameProcess(string procName, string path)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            if (IsLauncherProcess(procName)) return false;
            if (_coreSystemProtected.Contains(procName)) return false;
            string lowName = procName.ToLowerInvariant();
            if (lowName.Contains("crash") || lowName.Contains("unins") || lowName.Contains("setup") || lowName.Contains("updater") || lowName.Contains("helper")) return false;
            return LooksLikeGame(procName, path);
        }

        private void CollectOpenContext(
            List<LightProcInfo> snap,
            out HashSet<uint> openPids,
            out HashSet<string> openNames,
            out HashSet<string> openRoots,
            out HashSet<string> gameNames,
            out HashSet<uint> gamePids,
            out bool anyGameActive)
        {
            openPids = new HashSet<uint>();
            openNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            openRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            gameNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            gamePids = new HashSet<uint>();
            anyGameActive = false;

            HashSet<uint> localPids = openPids;
            HashSet<string> localNames = openNames;
            HashSet<string> localRoots = openRoots;
            HashSet<string> localGames = gameNames;
            HashSet<uint> localGamePids = gamePids;
            bool localGameActive = false;

            // 1. Check Steam's own official RunningAppID registry flag FIRST (100% reliable for Delta Force & all Steam games!)
            if (IsSteamGameRunningByRegistry())
            {
                localGameActive = true;
            }

            // 2. Scan ALL visible taskbar windows
            Rectangle screenBounds = Screen.PrimaryScreen.Bounds;
            IntPtr fgHwnd = NativeMethods.GetForegroundWindow();

            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsTaskbarWindowStrict(hWnd)) return true;

                string procName; string path;
                uint pid = ResolveRealWindowPid(hWnd, out procName, out path);
                if (pid == 0 || string.IsNullOrEmpty(procName)) return true;
                if (IsCoreSystemProcess(procName, path)) return true;

                localPids.Add(pid);
                localNames.Add(procName);
                string root = GetDedicatedAppRoot(path);
                if (!string.IsNullOrEmpty(root)) localRoots.Add(root);

                bool isFullscreenWin = false;
                if (hWnd == fgHwnd && !NativeMethods.IsIconic(hWnd))
                {
                    NativeMethods.RECT r;
                    if (NativeMethods.GetWindowRect(hWnd, out r))
                        if ((r.Right - r.Left) >= screenBounds.Width - 2 && (r.Bottom - r.Top) >= screenBounds.Height - 2)
                            isFullscreenWin = true;
                }

                if (IsRealGameProcess(procName, path) || (isFullscreenWin && !IsBrowser(procName) && !IsLauncherProcess(procName)))
                {
                    localGames.Add(procName); localGamePids.Add(pid); localGameActive = true;
                }
                return true;
            }, IntPtr.Zero);

            // 3. ALSO scan ALL running processes in snapshot for any active game (even during loading/splash/minimized/borderless!)
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (IsLauncherProcess(item.Name)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsRealGameProcess(item.Name, path))
                {
                    localGameActive = true;
                    localGames.Add(item.Name);
                    localGamePids.Add(item.Pid);
                    localPids.Add(item.Pid);
                    localNames.Add(item.Name);
                }
            }

            // 4. Fast parent/child protection expansion using zero-alloc snapshot
            Dictionary<uint, uint> parentMap = new Dictionary<uint, uint>(snap.Count);
            Dictionary<uint, string> nameMap = new Dictionary<uint, string>(snap.Count);
            foreach (LightProcInfo item in snap) { parentMap[item.Pid] = item.ParentPid; nameMap[item.Pid] = item.Name; }

            HashSet<uint> expandedPids = new HashSet<uint>(localPids);
            foreach (uint pid in localPids)
            {
                uint cur = pid; int depth = 0;
                while (depth < 5 && parentMap.ContainsKey(cur))
                {
                    uint parent = parentMap[cur];
                    if (parent == 0 || parent == cur) break;
                    string pName;
                    if (!nameMap.TryGetValue(parent, out pName) || string.Equals(pName, "explorer", StringComparison.OrdinalIgnoreCase)) break;
                    if (!_coreSystemProtected.Contains(pName))
                    {
                        expandedPids.Add(parent);
                        localNames.Add(pName);
                    }
                    cur = parent; depth++;
                }
            }

            for (int pass = 0; pass < 2; pass++)
            {
                List<uint> newChildren = new List<uint>();
                foreach (LightProcInfo item in snap)
                {
                    if (expandedPids.Contains(item.ParentPid) && !expandedPids.Contains(item.Pid))
                        newChildren.Add(item.Pid);
                }
                foreach (uint cid in newChildren) expandedPids.Add(cid);
            }

            openPids = expandedPids;
            anyGameActive = localGameActive;
        }

        private bool IsBrowser(string procName)
        {
            string l = (procName ?? "").ToLowerInvariant();
            return (l == "brave" || l == "chrome" || l == "msedge" || l == "firefox" || l == "opera" || l == "vivaldi");
        }

        // Ultra-lightweight counter for HUD & Dashboard (ZERO Process.GetProcessById, ZERO thread scans!)
        public void GetLightweightHudCounts(AppSettings settings, out int totalProcs, out int bgCount, out bool gameActive)
        {
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            totalProcs = snap.Count;
            HashSet<uint> openPids; HashSet<string> openNames; HashSet<string> openRoots; HashSet<string> gameNames; HashSet<uint> gamePids;
            CollectOpenContext(snap, out openPids, out openNames, out openRoots, out gameNames, out gamePids, out gameActive);

            HashSet<string> bgApps = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (openPids.Contains(item.Pid) || openNames.Contains(item.Name)) continue;
                if (IsGroupProtected(item.Name, settings.Whitelist)) continue;
                if (gameActive && IsLauncherProcess(item.Name)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (IsRealGameProcess(item.Name, path)) continue;

                string root = GetDedicatedAppRoot(path);
                if (!string.IsNullOrEmpty(root) && openRoots.Contains(root)) continue;

                bgApps.Add(GetFriendlyName(item.Name));
            }
            bgCount = bgApps.Count;
        }

        public void TickMonitor(AppSettings settings)
        {
            DateTime now = DateTime.UtcNow;

            if ((now - _lastCacheClearUtc).TotalSeconds >= 90.0)
            {
                _pidPathCache.Clear();
                _lastCacheClearUtc = now;
            }

            // 1. Track open visible windows (cheap Win32 EnumWindows)
            HashSet<IntPtr> currentlyQualifying = new HashSet<IntPtr>();
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!IsQualifyingTrackWindow(hWnd)) return true;
                string procName; string path;
                uint pid = ResolveRealWindowPid(hWnd, out procName, out path);
                if (pid == 0 || string.IsNullOrEmpty(procName) || IsCoreSystemProcess(procName, path)) return true;

                currentlyQualifying.Add(hWnd);
                if (!_trackedWindows.ContainsKey(hWnd))
                    _trackedWindows[hWnd] = new TrackedWindow { Hwnd = hWnd, Pid = pid, ProcessName = procName, ExePath = path, FirstSeenUtc = now };
                return true;
            }, IntPtr.Zero);

            // 2. Detect [X] closed windows (400ms grace)
            List<IntPtr> toRemove = new List<IntPtr>();
            foreach (KeyValuePair<IntPtr, TrackedWindow> kv in _trackedWindows)
            {
                IntPtr hWnd = kv.Key; TrackedWindow tw = kv.Value;
                if (currentlyQualifying.Contains(hWnd)) continue;
                if (NativeMethods.IsWindow(hWnd) && NativeMethods.IsWindowVisible(hWnd) && NativeMethods.IsIconic(hWnd) && NativeMethods.GetWindowTextLength(hWnd) > 0) continue;

                toRemove.Add(hWnd);
                if (settings.AutoCloseEnabled && !IsGroupProtected(tw.ProcessName, settings.Whitelist))
                {
                    if ((now - tw.FirstSeenUtc).TotalSeconds >= 0.7 && !_pendingKills.ContainsKey(tw.ProcessName))
                        _pendingKills[tw.ProcessName] = new PendingKill { ProcessName = tw.ProcessName, ExePath = tw.ExePath, DueUtc = now.AddMilliseconds(400), Reason = "Fenster [X] geschlossen" };
                }
            }
            foreach (IntPtr h in toRemove) _trackedWindows.Remove(h);

            bool hasDueKills = false;
            foreach (KeyValuePair<string, PendingKill> kv in _pendingKills)
                if (now >= kv.Value.DueUtc) { hasDueKills = true; break; }

            bool doScan = (now - _lastSuspendedScanUtc).TotalMilliseconds >= 3000;
            if (!hasDueKills && !doScan) return;

            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            HashSet<uint> openPids; HashSet<string> openNames; HashSet<string> openRoots; HashSet<string> gameNames; HashSet<uint> gamePids; bool anyGameActive;
            CollectOpenContext(snap, out openPids, out openNames, out openRoots, out gameNames, out gamePids, out anyGameActive);

            if (anyGameActive)
            {
                if (!_wasGameActivePrevTick && gameNames.Count > 0)
                {
                    string firstGame = gameNames.FirstOrDefault() ?? "Spiel";
                    EventHandler<string> gh = GameStartedAutoBoost;
                    if (gh != null) gh(this, firstGame);
                }
                _lastGameSeenUtc = now;
            }
            _wasGameActivePrevTick = anyGameActive;
            bool gameActiveOrJustExited = anyGameActive || ((now - _lastGameSeenUtc).TotalSeconds < 4.5);

            // 3. Process due [X] kills — NEVER kill Steam or launchers while a game is running!
            if (hasDueKills)
            {
                List<string> dueKeys = new List<string>();
                foreach (KeyValuePair<string, PendingKill> kv in _pendingKills)
                    if (now >= kv.Value.DueUtc) dueKeys.Add(kv.Key);

                foreach (string key in dueKeys)
                {
                    PendingKill pk = _pendingKills[key];
                    _pendingKills.Remove(key);
                    if (!settings.AutoCloseEnabled || IsGroupProtected(key, settings.Whitelist)) continue;

                    // CRITICAL GAME-SAFE GUARD: If closing Steam/Launcher while a game is running, defer until game ends!
                    if (IsLauncherProcess(key) && gameActiveOrJustExited)
                    {
                        _deferredLauncherKills[key] = new PendingKill { ProcessName = pk.ProcessName, ExePath = pk.ExePath, DueUtc = now, Reason = "Spiel beendet → Launcher geschlossen" };
                        DiagnosticsManager.Record("GameGuard", "Launcher " + key + " geschuetzt (Spiel aktiv) — wird erst nach Spielende geschlossen.");
                        continue;
                    }

                    bool stillOpen = false;
                    foreach (string m in GetGroupMembers(key)) if (openNames.Contains(m)) { stillOpen = true; break; }
                    if (stillOpen) continue;

                    StartVerifiedKillAsync(pk.ProcessName, pk.ExePath, openPids, pk.Reason, IsLauncherProcess(key));
                }
            }

            // 4. Once ALL games have exited (plus 4.5s Cloud-Sync grace), cleanly close any deferred launchers that had their window closed!
            if (!gameActiveOrJustExited && _deferredLauncherKills.Count > 0)
            {
                List<string> defKeys = new List<string>(_deferredLauncherKills.Keys);
                foreach (string dk in defKeys)
                {
                    PendingKill pk = _deferredLauncherKills[dk];
                    _deferredLauncherKills.Remove(dk);
                    if (!settings.AutoCloseEnabled || IsGroupProtected(dk, settings.Whitelist)) continue;
                    bool stillOpen = false;
                    foreach (string m in GetGroupMembers(dk)) if (openNames.Contains(m)) { stillOpen = true; break; }
                    if (!stillOpen)
                    {
                        StartVerifiedKillAsync(pk.ProcessName, pk.ExePath, openPids, pk.Reason, true);
                    }
                }
            }

            if (!doScan) return;
            _lastSuspendedScanUtc = now;

            if (gamePids.Count > 0 && (settings.AutoGamePriority || settings.HighPriorityGames.Count > 0)) BoostRunningGamesPriority(gamePids, snap, settings);

            // Auto 0.5 ms Timer Resolution (ONLY while a game is actively running -> 0% power waste on desktop!)
            bool onBattery = settings.LaptopBatterySaver && HardwareInfo.IsOnBatteryPower();
            bool wantTimer = (anyGameActive && settings.AutoTimerResolution && !onBattery);
            if (wantTimer && !_timerResActive)
            {
                if (NativeMethods.SetHighPrecisionTimer(true)) _timerResActive = true;
            }
            else if (!wantTimer && _timerResActive)
            {
                NativeMethods.SetHighPrecisionTimer(false);
                _timerResActive = false;
            }

            // Gaming Focus Mode: lower priority of open background browsers while gaming -> smoother 1%-Lows, auto-restores on exit!
            if (anyGameActive && settings.GamingFocusMode)
            {
                ApplyGamingFocusThrottle(snap, gamePids);
            }
            else if (!anyGameActive && _focusThrottledPids.Count > 0)
            {
                RestoreGamingFocusPriorities();
            }

            if (settings.AutoKillSuspended)
                ScanSuspendedLightweight(snap, settings, now, openPids, openNames, openRoots, gameActiveOrJustExited);

            if (settings.StrictTaskbarGuard && (now - _lastStrictSweepUtc).TotalSeconds >= 10.0)
            {
                _lastStrictSweepUtc = now;
                RunStrictBackgroundSweepLightweight(snap, settings, openPids, openNames, openRoots, gameActiveOrJustExited);
            }
        }

        private void BoostRunningGamesPriority(HashSet<uint> gamePids, List<LightProcInfo> snap, AppSettings settings)
        {
            Dictionary<uint, string> pidNames = new Dictionary<uint, string>(snap.Count);
            foreach (LightProcInfo it in snap) pidNames[it.Pid] = it.Name;

            foreach (uint gpid in gamePids)
            {
                int id = (int)gpid;
                if (_boostedGamePids.Contains(id)) continue;

                string pname;
                if (!pidNames.TryGetValue(gpid, out pname)) pname = "";

                bool allowed = settings.AutoGamePriority;
                if (!allowed && settings.HighPriorityGames != null && settings.HighPriorityGames.Count > 0)
                {
                    string cleanP = Regex.Replace(pname, "[^a-zA-Z0-9]", "").ToLowerInvariant();
                    foreach (string g in settings.HighPriorityGames)
                    {
                        string cleanG = Regex.Replace(g ?? "", "[^a-zA-Z0-9]", "").ToLowerInvariant();
                        if (cleanG.Length >= 3 && (cleanP.Contains(cleanG) || cleanG.Contains(cleanP))) { allowed = true; break; }
                    }
                }
                if (!allowed) continue;

                try
                {
                    using (Process p = Process.GetProcessById(id))
                    {
                        if (p.PriorityClass != ProcessPriorityClass.High) p.PriorityClass = ProcessPriorityClass.High;
                        NativeMethods.DisablePowerThrottlingForProcess(p.Handle);
                        _boostedGamePids.Add(id);
                        DiagnosticsManager.Record("GameBoost", "CPU-Prioritaet HOCH gesetzt fuer: " + p.ProcessName + " (PID " + id + ")");
                    }
                }
                catch { }
            }
            if (_boostedGamePids.Count > 30) _boostedGamePids.Clear();
        }

        private void ApplyGamingFocusThrottle(List<LightProcInfo> snap, HashSet<uint> gamePids)
        {
            foreach (LightProcInfo item in snap)
            {
                if (gamePids.Contains(item.Pid)) continue;
                int id = (int)item.Pid;
                if (_focusThrottledPids.Contains(id)) continue;
                string ln = (item.Name ?? "").ToLowerInvariant();
                if (IsBrowser(ln) || ln == "discord" || ln == "spotify" || ln == "wallpaper64" || ln == "wallpaper32")
                {
                    try
                    {
                        using (Process p = Process.GetProcessById(id))
                        {
                            if (p.PriorityClass == ProcessPriorityClass.Normal)
                            {
                                p.PriorityClass = ProcessPriorityClass.BelowNormal;
                                _focusThrottledPids.Add(id);
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        public void RestoreGamingFocusPriorities()
        {
            foreach (int id in _focusThrottledPids)
            {
                try
                {
                    using (Process p = Process.GetProcessById(id))
                    {
                        if (!p.HasExited && p.PriorityClass == ProcessPriorityClass.BelowNormal)
                            p.PriorityClass = ProcessPriorityClass.Normal;
                    }
                }
                catch { }
            }
            _focusThrottledPids.Clear();
        }

        public void ReleaseRuntimeBoostHooks()
        {
            if (_timerResActive) { NativeMethods.SetHighPrecisionTimer(false); _timerResActive = false; }
            RestoreGamingFocusPriorities();
        }

        private void ScanSuspendedLightweight(List<LightProcInfo> snap, AppSettings settings, DateTime now, HashSet<uint> openPids, HashSet<string> openNames, HashSet<string> openRoots, bool gameProtected)
        {
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            Dictionary<string, string> foundSuspended = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (openPids.Contains(item.Pid) || openNames.Contains(item.Name)) continue;
                if (IsGroupProtected(item.Name, settings.Whitelist)) continue;
                if (gameProtected && IsLauncherProcess(item.Name)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (IsRealGameProcess(item.Name, path)) continue;

                string root = GetDedicatedAppRoot(path);
                if (!string.IsNullOrEmpty(root) && openRoots.Contains(root)) continue;

                if (IsProcessSuspendedByPid(item.Pid))
                {
                    if (!foundSuspended.ContainsKey(item.Name)) foundSuspended[item.Name] = path;
                }
            }

            foreach (KeyValuePair<string, string> kv in foundSuspended)
            {
                DateTime first;
                if (!_suspendedFirstSeen.TryGetValue(kv.Key, out first)) _suspendedFirstSeen[kv.Key] = now;
                else if ((now - first).TotalMilliseconds >= 600)
                {
                    _suspendedFirstSeen.Remove(kv.Key);
                    StartVerifiedKillAsync(kv.Key, kv.Value, openPids, "Angehalten-Prozess entfernt", IsLauncherProcess(kv.Key));
                }
            }

            List<string> stale = new List<string>();
            foreach (string k in _suspendedFirstSeen.Keys) if (!foundSuspended.ContainsKey(k)) stale.Add(k);
            foreach (string k in stale) _suspendedFirstSeen.Remove(k);
        }

        private void RunStrictBackgroundSweepLightweight(List<LightProcInfo> snap, AppSettings settings, HashSet<uint> openPids, HashSet<string> openNames, HashSet<string> openRoots, bool gameProtected)
        {
            DateTime nowLocal = DateTime.Now;
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            Dictionary<string, string> toKill = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (openPids.Contains(item.Pid) || openNames.Contains(item.Name)) continue;
                if (IsGroupProtected(item.Name, settings.Whitelist)) continue;
                if (gameProtected && IsLauncherProcess(item.Name)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (IsRealGameProcess(item.Name, path)) continue;

                string root = GetDedicatedAppRoot(path);
                if (!string.IsNullOrEmpty(root) && openRoots.Contains(root)) continue;

                try
                {
                    using (Process p = Process.GetProcessById((int)item.Pid))
                    {
                        if ((nowLocal - p.StartTime).TotalSeconds < 12.0) continue;
                    }
                }
                catch { continue; }

                if (!toKill.ContainsKey(item.Name)) toKill[item.Name] = path;
            }

            foreach (KeyValuePair<string, string> kv in toKill)
            {
                StartVerifiedKillAsync(kv.Key, kv.Value, openPids, "Nicht in Taskleiste → entfernt", IsLauncherProcess(kv.Key));
            }
        }

        private List<uint> FindAllFamilyPids(string procName, string sampleExePath, HashSet<uint> protectedOpenPids, bool isLauncherTarget)
        {
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            string dedicatedRoot = GetDedicatedAppRoot(sampleExePath);
            HashSet<string> groupMembers = new HashSet<string>(GetGroupMembers(procName), StringComparer.OrdinalIgnoreCase);

            string matchedPrefix = null;
            string lowProc = (procName ?? "").ToLowerInvariant();
            foreach (string pref in _familyPrefixes)
                if (lowProc.StartsWith(pref)) { matchedPrefix = pref; break; }

            HashSet<uint> targets = new HashSet<uint>();
            Dictionary<uint, string> pidNames = new Dictionary<uint, string>();

            foreach (LightProcInfo item in snap)
            {
                pidNames[item.Pid] = item.Name;
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (protectedOpenPids != null && protectedOpenPids.Contains(item.Pid)) continue;

                // Safety belt: NEVER kill a running game as collateral!
                string itemPath = GetCachedPath(item.Pid);
                if (isLauncherTarget && IsRealGameProcess(item.Name, itemPath)) continue;

                bool match = groupMembers.Contains(item.Name);
                if (!match && matchedPrefix != null && item.Name.ToLowerInvariant().StartsWith(matchedPrefix))
                    match = true;
                if (!match && !isLauncherTarget && !string.IsNullOrEmpty(dedicatedRoot))
                {
                    if (!string.IsNullOrEmpty(itemPath) && itemPath.ToLowerInvariant().StartsWith(dedicatedRoot))
                        match = true;
                }
                if (match) targets.Add(item.Pid);
            }

            // Only expand child processes for NON-launchers (prevents Steam from EVER killing child games!)
            if (!isLauncherTarget)
            {
                for (int pass = 0; pass < 2; pass++)
                {
                    List<uint> children = new List<uint>();
                    foreach (LightProcInfo item in snap)
                    {
                        if (targets.Contains(item.ParentPid) && !targets.Contains(item.Pid))
                        {
                            string cp = GetCachedPath(item.Pid);
                            if (item.Pid != ownPid && !_coreSystemProtected.Contains(item.Name) && !IsRealGameProcess(item.Name, cp) &&
                                (protectedOpenPids == null || !protectedOpenPids.Contains(item.Pid)))
                                children.Add(item.Pid);
                        }
                    }
                    foreach (uint c in children) targets.Add(c);
                }
            }

            return targets.OrderByDescending(delegate(uint pid)
            {
                string n = pidNames.ContainsKey(pid) ? pidNames[pid].ToLowerInvariant() : "";
                if (n.Contains("launcher") || n.Contains("update") || n.Contains("service") || n.Contains("watchdog") || n.Contains("helper")) return 2;
                return 1;
            }).ToList();
        }

        private void StartVerifiedKillAsync(string procName, string sampleExePath, HashSet<uint> protectedOpenPids, string reason, bool isLauncherTarget)
        {
            string familyKey = GetFriendlyName(procName);
            lock (_killLock)
            {
                if (_activeVerifiedKills.Contains(familyKey)) return;
                _activeVerifiedKills.Add(familyKey);
            }

            HashSet<uint> openCopy = protectedOpenPids != null ? new HashSet<uint>(protectedOpenPids) : new HashSet<uint>();
            ThreadPool.QueueUserWorkItem(delegate(object state)
            {
                try
                {
                    // Final real-time re-check right before killing any launcher!
                    if (isLauncherTarget && IsSteamGameRunningByRegistry()) return;

                    long freedKB; int killedCount; int remainingCount;
                    ExecuteVerifiedKill(procName, sampleExePath, openCopy, out freedKB, out killedCount, out remainingCount, isLauncherTarget);
                    if (killedCount > 0)
                        RaiseKilled(familyKey, freedKB, killedCount, remainingCount, reason);
                }
                catch { }
                finally
                {
                    lock (_killLock) { _activeVerifiedKills.Remove(familyKey); }
                }
            });
        }

        public void ExecuteVerifiedKill(string procName, string sampleExePath, HashSet<uint> protectedOpenPids, out long freedKB, out int killedCount, out int remainingCount)
        {
            ExecuteVerifiedKill(procName, sampleExePath, protectedOpenPids, out freedKB, out killedCount, out remainingCount, IsLauncherProcess(procName));
        }

        public void ExecuteVerifiedKill(string procName, string sampleExePath, HashSet<uint> protectedOpenPids, out long freedKB, out int killedCount, out int remainingCount, bool isLauncherTarget)
        {
            freedKB = 0; killedCount = 0;

            List<uint> pass1 = FindAllFamilyPids(procName, sampleExePath, protectedOpenPids, isLauncherTarget);
            foreach (uint pid in pass1)
            {
                long kb = NativeMethods.GetProcessWorkingSetKB(pid);
                if (KillSinglePid(pid, false, false))
                {
                    freedKB += Math.Max(100, kb);
                    killedCount++;
                }
            }

            if (pass1.Count > 0) Thread.Sleep(320);

            List<uint> pass2 = FindAllFamilyPids(procName, sampleExePath, protectedOpenPids, isLauncherTarget);
            if (pass2.Count > 0)
            {
                foreach (uint pid in pass2)
                {
                    long kb = NativeMethods.GetProcessWorkingSetKB(pid);
                    // NEVER use /T tree kill on launchers!
                    if (KillSinglePid(pid, true, !isLauncherTarget))
                    {
                        freedKB += Math.Max(100, kb);
                        killedCount++;
                    }
                }
                Thread.Sleep(220);
            }

            List<uint> finalCheck = FindAllFamilyPids(procName, sampleExePath, protectedOpenPids, isLauncherTarget);
            remainingCount = finalCheck.Count;
        }

        private bool KillSinglePid(uint pid, bool useTaskkillFallback, bool includeTree)
        {
            try
            {
                using (Process p = Process.GetProcessById((int)pid))
                {
                    if (p.HasExited) return false;
                    p.Kill();
                    p.WaitForExit(450);
                    if (p.HasExited) return true;
                }
            }
            catch (ArgumentException) { return false; }
            catch { }

            if (useTaskkillFallback)
            {
                try
                {
                    string tkArgs = includeTree ? string.Format("/F /T /PID {0}", pid) : string.Format("/F /PID {0}", pid);
                    ProcessStartInfo psi = new ProcessStartInfo("taskkill.exe", tkArgs);
                    psi.CreateNoWindow = true; psi.UseShellExecute = false;
                    using (Process tk = Process.Start(psi)) { tk.WaitForExit(1200); }
                    try { using (Process check = Process.GetProcessById((int)pid)) { return check.HasExited; } }
                    catch (ArgumentException) { return true; }
                }
                catch { }
            }
            return false;
        }

        public string KillActiveForegroundWindow(AppSettings settings, out long freedKB, out int killedCount, out int remainingCount)
        {
            freedKB = 0; killedCount = 0; remainingCount = 0;
            IntPtr hWnd = NativeMethods.GetForegroundWindow();
            if (hWnd == IntPtr.Zero) return null;

            string procName; string path;
            uint pid = ResolveRealWindowPid(hWnd, out procName, out path);
            if (pid == 0 || string.IsNullOrEmpty(procName) || IsCoreSystemProcess(procName, path)) return null;

            ExecuteVerifiedKill(procName, path, new HashSet<uint>(), out freedKB, out killedCount, out remainingCount);
            return GetFriendlyName(procName);
        }

        private void RaiseKilled(string displayName, long freedKB, int count, int remainingCount, string reason)
        {
            EventHandler<KillEventArgs> handler = ProcessAutoKilled;
            if (handler != null)
            {
                handler(this, new KillEventArgs
                {
                    ProcessName = displayName,
                    FreedKB = freedKB,
                    KilledCount = count,
                    RemainingCount = remainingCount,
                    VerifiedZero = (remainingCount == 0),
                    Reason = reason
                });
            }
        }

        public List<ProcessSummary> GetRunningUserApps(AppSettings settings, out int totalOsProcesses, out HashSet<uint> openPidsOut)
        {
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            totalOsProcesses = snap.Count;

            HashSet<uint> openPids; HashSet<string> openNames; HashSet<string> openRoots; HashSet<string> gameNames; HashSet<uint> gamePids; bool anyGameActive;
            CollectOpenContext(snap, out openPids, out openNames, out openRoots, out gameNames, out gamePids, out anyGameActive);
            openPidsOut = openPids;

            Dictionary<string, ProcessSummary> map = new Dictionary<string, ProcessSummary>(StringComparer.OrdinalIgnoreCase);
            Dictionary<string, bool> anySusp = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
            uint ownPid = (uint)Process.GetCurrentProcess().Id;

            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;

                long kb = NativeMethods.GetProcessWorkingSetKB(item.Pid);
                string root = GetDedicatedAppRoot(path);

                bool isThisPidOpen = openPids.Contains(item.Pid);
                bool isGame = gameNames.Contains(item.Name) || LooksLikeGame(item.Name, path);
                bool isLauncherWithGame = settings.GamingGuardEnabled && anyGameActive && _launcherNames.Contains(item.Name);
                bool isOpen = isThisPidOpen || openNames.Contains(item.Name) || (!string.IsNullOrEmpty(root) && openRoots.Contains(root));
                bool isWl = IsGroupProtected(item.Name, settings.Whitelist);

                if (string.Equals(item.Name, "msedgewebview2", StringComparison.OrdinalIgnoreCase)) isOpen = isThisPidOpen;

                // Only check thread suspension for non-open apps (keeps CPU ultra low!)
                bool isSusp = (!isOpen && !isGame) ? IsProcessSuspendedByPid(item.Pid) : false;

                ProcessSummary sum;
                if (!map.TryGetValue(item.Name, out sum))
                {
                    sum = new ProcessSummary
                    {
                        Name = item.Name,
                        DisplayName = GetFriendlyName(item.Name),
                        RamKB = 0,
                        Count = 0,
                        ExePath = path
                    };

                    if (isGame || isLauncherWithGame) sum.Status = AppStatus.Game;
                    else if (isOpen) sum.Status = AppStatus.Open;
                    else if (isWl) sum.Status = AppStatus.Whitelisted;
                    else if (_safeBloatTargets.Contains(item.Name)) sum.Status = AppStatus.Bloat;
                    else sum.Status = AppStatus.Background;

                    map[item.Name] = sum;
                    anySusp[item.Name] = isSusp;
                }
                else
                {
                    if (isOpen && sum.Status != AppStatus.Game && !string.Equals(item.Name, "msedgewebview2", StringComparison.OrdinalIgnoreCase))
                        sum.Status = AppStatus.Open;
                    anySusp[item.Name] = anySusp[item.Name] || isSusp;
                }

                sum.RamKB += kb;
                sum.Count++;
            }

            foreach (KeyValuePair<string, ProcessSummary> kv in map)
            {
                if ((kv.Value.Status == AppStatus.Background || kv.Value.Status == AppStatus.Bloat) && anySusp.ContainsKey(kv.Key) && anySusp[kv.Key])
                    kv.Value.Status = AppStatus.Suspended;
            }
            return map.Values.OrderByDescending(x => x.RamKB).ToList();
        }

        public long BoostWorkingSetRam(out int trimmedCount, out long beforeUsedMB, out long afterUsedMB)
        {
            trimmedCount = 0;
            NativeMethods.MEMORYSTATUSEX before = NativeMethods.GetMemoryInfo();
            beforeUsedMB = (long)(before.ullTotalPhys - before.ullAvailPhys) / (1024 * 1024);

            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            foreach (LightProcInfo item in snap)
            {
                if (item.Pid <= 4) continue;
                IntPtr h = NativeMethods.OpenProcess(NativeMethods.PROCESS_QUERY_LIMITED_INFORMATION | NativeMethods.PROCESS_SET_QUOTA, false, item.Pid);
                if (h != IntPtr.Zero)
                {
                    try { if (NativeMethods.EmptyWorkingSet(h)) trimmedCount++; }
                    finally { NativeMethods.CloseHandle(h); }
                }
            }

            NativeMethods.TrimSelfMemory();
            Thread.Sleep(150);
            NativeMethods.MEMORYSTATUSEX after = NativeMethods.GetMemoryInfo();
            afterUsedMB = (long)(after.ullTotalPhys - after.ullAvailPhys) / (1024 * 1024);
            long diff = beforeUsedMB - afterUsedMB;
            return diff > 0 ? diff : 0;
        }
    }

    class ToastOverlayForm : Form
    {
        private readonly System.Windows.Forms.Timer _closeTimer;
        private readonly Color _accent;
        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
                return cp;
            }
        }

        public ToastOverlayForm(string title, string subtitle, Color accent)
        {
            _accent = accent;
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false; TopMost = true; BackColor = Theme.CardBg;
            Size = new Size(416, 82); Opacity = 0.96; DoubleBuffered = true;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 18, wa.Bottom - Height - 18);

            Controls.Add(new Panel { BackColor = accent, Location = new Point(0, 0), Size = new Size(5, Height) });
            Controls.Add(new Label { Text = title, ForeColor = Theme.TextPrimary, Font = Theme.FontBold95, Location = new Point(16, 12), Size = new Size(386, 22), AutoEllipsis = true, UseMnemonic = false });
            Controls.Add(new Label { Text = subtitle, ForeColor = Theme.TextSecondary, Font = Theme.FontReg85, Location = new Point(16, 38), Size = new Size(386, 34), AutoEllipsis = true, UseMnemonic = false });

            _closeTimer = new System.Windows.Forms.Timer { Interval = 3800 };
            _closeTimer.Tick += delegate(object s, EventArgs e) { _closeTimer.Stop(); _closeTimer.Dispose(); Close(); Dispose(); };
            _closeTimer.Start();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); NativeMethods.ApplyRoundedCorners(Handle); }
        protected override void OnPaint(PaintEventArgs e) { base.OnPaint(e); using (Pen p = new Pen(Theme.CardBorder, 1)) e.Graphics.DrawRectangle(p, 0, 0, Width - 1, Height - 1); }
    }

    class HudOverlayForm : Form
    {
        private readonly Label _lblTop;
        private readonly Label _lblBottom;
        private readonly Bitmap _miniLogo;
        private readonly Action _onClean;
        private readonly Action _onOpen;
        private readonly Action<Point> _onMoved;
        private Color _dotColor;

        protected override bool ShowWithoutActivation { get { return true; } }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= NativeMethods.WS_EX_NOACTIVATE | NativeMethods.WS_EX_TOOLWINDOW | NativeMethods.WS_EX_TOPMOST;
                return cp;
            }
        }

        public HudOverlayForm(AppSettings settings, Action onClean, Action onOpen, Action<Point> onMoved)
        {
            _onClean = onClean; _onOpen = onOpen; _onMoved = onMoved; _dotColor = Theme.AccentGreen;
            _miniLogo = Theme.LoadBrandLogoBitmap(24);
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false; TopMost = true; BackColor = Color.FromArgb(16, 20, 29);
            Size = new Size(368, 68); Opacity = 0.94; DoubleBuffered = true; Cursor = Cursors.SizeAll;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (settings.HudX >= 0 && settings.HudY >= 0 && settings.HudX < wa.Right - 60 && settings.HudY < wa.Bottom - 40)
                Location = new Point(settings.HudX, settings.HudY);
            else
                Location = new Point(wa.Right - Width - 18, wa.Top + 18);

            _lblTop = new Label { Text = "TrueClose • Bereit", ForeColor = Theme.TextPrimary, Font = Theme.FontBold85, Location = new Point(44, 13), Size = new Size(202, 19), BackColor = Color.Transparent, AutoEllipsis = true, UseMnemonic = false };
            _lblTop.MouseDown += DragMouseDown; Controls.Add(_lblTop);

            _lblBottom = new Label { Text = "CPU --%  •  RAM --%  •  --- Proz.", ForeColor = Theme.TextSecondary, Font = Theme.FontReg8, Location = new Point(44, 35), Size = new Size(204, 18), BackColor = Color.Transparent, AutoEllipsis = true, UseMnemonic = false };
            _lblBottom.MouseDown += DragMouseDown; Controls.Add(_lblBottom);

            ModernButton btnClean = new ModernButton { Text = "Clean", Size = new Size(54, 30), Location = new Point(254, 19), FillColor = Theme.AccentRed, HoverColor = Color.FromArgb(248, 92, 92), CornerRadius = 7, Font = Theme.FontBold75 };
            btnClean.Click += delegate(object s, EventArgs e) { _onClean(); }; Controls.Add(btnClean);

            ModernButton btnOpen = new ModernButton { Text = "App", Size = new Size(46, 30), Location = new Point(312, 19), FillColor = Color.FromArgb(38, 48, 68), HoverColor = Color.FromArgb(56, 68, 94), CornerRadius = 7, Font = Theme.FontBold75 };
            btnOpen.Click += delegate(object s, EventArgs e) { _onOpen(); }; Controls.Add(btnOpen);

            MouseDown += DragMouseDown;
        }

        private void DragMouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left)
            {
                NativeMethods.ReleaseCapture();
                NativeMethods.SendMessage(Handle, NativeMethods.WM_NCLBUTTONDOWN, NativeMethods.HTCAPTION, 0);
                _onMoved(Location);
            }
        }

        public void UpdateStats(bool autoActive, bool gameActive, int cpuPct, int ramPct, int bgCount, int totalProcs)
        {
            Color nextCol = gameActive ? Theme.AccentPurple : (autoActive ? Theme.AccentGreen : Theme.AccentAmber);
            string topTxt = gameActive ? string.Format("Spiel geschützt  •  {0} Bg", bgCount) : string.Format("TrueClose  •  {0} Bg-Apps", bgCount);
            string botTxt = string.Format("CPU {0}%  •  RAM {1}%  •  {2} Proz.", cpuPct, ramPct, totalProcs);
            bool changed = (_dotColor != nextCol || _lblTop.Text != topTxt || _lblBottom.Text != botTxt);
            if (!changed) return;
            _dotColor = nextCol;
            _lblTop.Text = topTxt;
            _lblBottom.Text = botTxt;
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); NativeMethods.ApplyRoundedCorners(Handle); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            e.Graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
            using (SolidBrush topBar = new SolidBrush(_dotColor)) e.Graphics.FillRectangle(topBar, 0, 0, Width, 3);
            using (Pen borderPen = new Pen(Theme.CardBorder, 1)) e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            if (_miniLogo != null) e.Graphics.DrawImage(_miniLogo, new Rectangle(11, 21, 24, 24));
            using (SolidBrush dotBrush = new SolidBrush(_dotColor)) e.Graphics.FillEllipse(dotBrush, 29, 39, 9, 9);
            using (Pen ring = new Pen(BackColor, 1.5f)) e.Graphics.DrawEllipse(ring, 29, 39, 9, 9);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && _miniLogo != null) _miniLogo.Dispose();
            base.Dispose(disposing);
        }
    }

    class StartupItem
    {
        public string Name;
        public string Command;
        public bool Enabled;
    }

    class MainForm : Form
    {
        private const int HOTKEY_KILL_ACTIVE = 9001;
        private const int HOTKEY_CLEAN_ALL = 9002;
        private const int HOTKEY_SAVE_CLIP = 9003;

        private readonly AppSettings _settings;
        private readonly ProcessEngine _engine;
        private readonly HardwareInfo _hw;
        private readonly CpuMonitor _cpuMon;
        private readonly NotifyIcon _trayIcon;
        private readonly HudOverlayForm _hud;
        private readonly System.Windows.Forms.Timer _monitorTimer;
        private readonly System.Windows.Forms.Timer _statsTimer;
        private readonly System.Windows.Forms.Timer _selfTrimTimer;

        private readonly Panel _contentHost;
        private readonly SidebarNavButton[] _navButtons;
        private readonly Panel[] _pages;
        private readonly Label _lblGameBadge;

        // Dashboard
        private RoundedCard[] _metricCards;
        private Label _lblDashCpu;
        private Label _lblDashRam;
        private Label _lblDashProcs;
        private Label _lblDashFreed;
        private ModernProgressBar _barCpu;
        private ModernProgressBar _barRam;
        private RoundedCard _cardBanner;
        private Label _lblLastConfirm;
        private RoundedCard _cardImpact;
        private Label _lblImpactSummary;
        private RamHistoryChart _ramChart;
        private RoundedCard _cardSwitches;
        private ModernToggle _tglAutoClose;
        private ModernToggle _tglSuspended;
        private ModernToggle _tglStrictGuard;
        private ModernToggle _tglGamingGuard;
        private ModernToggle _tglAutoGamePrio;
        private ModernToggle _tglTimerRes;
        private ModernToggle _tglGamingFocus;
        private ModernToggle _tglHud;
        private ModernToggle _tglHideHudFs;
        private ModernToggle _tglToast;
        private ModernToggle _tglAutostart;

        // Apps page
        private ListBox _listApps;
        private TextBox _txtAppSearch;
        private Label _lblAppsSummary;
        private List<ProcessSummary> _displayedApps;

        // Games page
        private ListBox _listGames;
        private List<GameEntry> _games;
        private Label _lblGameDetailTitle;
        private Label _lblGameDetailInfo;
        private Label _lblRecApplyStatus;
        private bool _loadingGameSelection;
        private ModernToggle _tglGameGpuHigh;
        private ModernToggle _tglGameFsOpt;
        private ModernToggle _tglGameCpuPrio;
        private ModernToggle _tglGameAutoSteamBoost;
        private Label _lblGameSizeInfo;
        private Label _lblGamePlayStats;
        private Dictionary<string, double> _gameSizeCache = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        // Optimize page
        private VerticalScrollPanel _optScroll;
        private ComboBox _cmbDrives;
        private Label _lblDriveStats;
        private ModernProgressBar _barDrive;
        private Label _lblPowerPlan;
        private ModernToggle _tglTaskbarEndTask;
        private ModernToggle _tglGameDvr;
        private ModernToggle _tglMouseAccel;
        private ModernToggle _tglBrowserBg;
        private ModernToggle _tglWidgets;
        private ListBox _listStartup;
        private List<StartupItem> _startupItems;
        private Label _lblOptExplainTitle;
        private Label _lblOptExplainBody;

        // Whitelist & Log
        private ListBox _listWhitelist;
        private TextBox _txtWhitelistAdd;
        private ListBox _listLog;

        // Updates page
                private Label _lblUpdateStatus;
        private Label _lblUpdateNotes;
        private ModernButton _btnApplyUpdate;
        private ModernButton _btnCheckUpdate;
        private ModernToggle _tglAutoUpdateCheck;
        private UpdateCheckResult _lastUpdateResult;
        private BellButton _bellButton;
        private bool _updatePopupShownThisSession;

        // Drivers & XMP page
        private SystemAuditResult _lastAudit;
        private Label _lblXmpBadge;
        private Label _lblXmpSummary;
        private Label _lblXmpDetail;
        private Label _lblHealthBar;
        private ListBox _listDrivers;
        private ModernButton _btnAuditRefresh;
        private ModernButton _btnDriverDownload;

        // Stress test page
        private volatile bool _cpuStressRunning;
        private long _cpuOpsCounter;
        private long _cpuPeakOps;
        private DateTime _cpuStressStart;
        private System.Windows.Forms.Timer _stressUiTimer;
        private ComboBox _cmbStressDuration;
        private Label _lblCpuStressStats;
        private ModernProgressBar _barCpuStress;
        private ModernButton _btnCpuStressToggle;
        private ComboBox _cmbDiskStressDrive;
        private ComboBox _cmbDiskStressSize;
        private Label _lblDiskStressResult;
        private ModernProgressBar _barDiskStress;
        private ModernButton _btnDiskStressRun;
        private ModernToggle _tglDiagnostics;
        private List<long> _cpuOpsHistory;
        private List<int> _cpuLoadHistory;
        private volatile bool _gpuStressRunning;
        private GpuUsageSampler _gpuSampler;
        private List<int> _gpuLoadHistory;
        private DateTime _gpuStressStart;
        private System.Windows.Forms.Timer _gpuStressTimer;
        private Label _lblGpuStressStats;
        private ModernProgressBar _barGpuStress;
        private ModernButton _btnGpuStressToggle;
        private double _cpuPeakTempC;
        private double _gpuPeakTempC;

        // Clips & Aufnahme page
        private readonly ClipRecorderEngine _clipEngine = new ClipRecorderEngine();
        private Label _lblClipEngineStatus;
        private ModernButton _btnInstallFfmpeg;
        private ComboBox _cmbClipDuration;
        private ComboBox _cmbClipRes;
        private ComboBox _cmbClipFps;
        private ComboBox _cmbClipQuality;
        private ComboBox _cmbClipSysAudio;
        private ComboBox _cmbClipMicAudio;
        private ModernButton _btnReplayToggle;
        private ModernButton _btnSaveClipNow;
        private ModernButton _btnDirectRecToggle;
        private Label _lblClipLiveStatus;
        private ComboBox _cmbClipEncoder;
        private ComboBox _cmbClipAudioQuality;

        // Lite-Apps page
        private ModernToggle _tglLiteDisableGpu;
        private ModernToggle _tglLiteKillDesktop;
        private TextBox _txtLiteCustomUrl;
        private Label _lblLiteStatus;
        private bool _lastOnBattery;
        private bool _batteryStateInit;
        private ModernToggle _tglLaptopSaver;

        // KI-Assistent page
        private ComboBox _cmbAiProvider;
        private TextBox _txtAiModel;
        private TextBox _txtAiKey;
        private TextBox _txtAiEndpoint;
        private TextBox _txtAiChatLog;
        private TextBox _txtAiInput;
        private ModernButton _btnAiSend;
        private FlowLayoutPanel _pnlAiActions;
        private Label _lblAiStatus;

        private long _sessionFreedMB;
        private int _sessionKilledProcs;
        private bool _forceExit;
        private bool _startMinimized;

        public MainForm(bool startMinimized)
        {
            _startMinimized = startMinimized;
            _settings = AppSettings.Load();
            _engine = new ProcessEngine();
            _hw = HardwareInfo.Detect();
            _cpuMon = new CpuMonitor();
            _displayedApps = new List<ProcessSummary>();
            _games = new List<GameEntry>();
            _startupItems = new List<StartupItem>();

            Text = "TrueClose 5.9.1 — Ultra-Light & Auto-Update";
            Size = new Size(1080, 740);
            MinimumSize = new Size(880, 600);
            MaximizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgCanvas;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontReg95;
            Icon = Theme.CreateAppIcon(_settings.AutoCloseEnabled);
            DoubleBuffered = true;

            // --- SIDEBAR ---
            Panel sidebar = new Panel { Dock = DockStyle.Left, Width = 204, BackColor = Theme.SidebarBg };
            sidebar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.CardBorder, 1)) e.Graphics.DrawLine(p, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
            };
            Controls.Add(sidebar);

            HighQualityLogoBox brandLogo = new HighQualityLogoBox(40) { Location = new Point(15, 16) };
            sidebar.Controls.Add(brandLogo);
            sidebar.Controls.Add(new Label { Text = "TrueClose", Font = Theme.FontBrand, ForeColor = Theme.TextPrimary, Location = new Point(60, 16), Size = new Size(134, 28) });
            sidebar.Controls.Add(new Label { Text = "v5.9.1 • AI & Laptop", Font = Theme.FontBold75, ForeColor = Theme.AccentCyan, Location = new Point(62, 44), Size = new Size(134, 16) });

            _navButtons = new SidebarNavButton[]
            {
                new SidebarNavButton("◉", "Dashboard"),
                new SidebarNavButton("☰", "Laufende Apps"),
                new SidebarNavButton("▶", "Spiele-Zentrale"),
                new SidebarNavButton("★", "Lite-Apps"),
                new SidebarNavButton("⚙", "Treiber"),
                new SidebarNavButton("◈", "Stresstest"),
                new SidebarNavButton("●", "Clips & Aufnahme"),
                new SidebarNavButton("⚡", "Optimierung"),
                new SidebarNavButton("✦", "KI-Assistent"),
                new SidebarNavButton("✓", "Schutzliste"),
                new SidebarNavButton("◷", "Verlauf"),
                new SidebarNavButton("↓", "Updates")
            };
            for (int i = 0; i < _navButtons.Length; i++)
            {
                int idx = i;
                _navButtons[i].Height = 30;
                _navButtons[i].Location = new Point(10, 64 + i * 32);
                _navButtons[i].Click += delegate(object s, EventArgs e) { SelectPage(idx); };
                sidebar.Controls.Add(_navButtons[i]);
            }

            sidebar.Controls.Add(new Label
            {
                Text = "HOTKEYS:\nStrg+Alt+X  App killen\nStrg+Alt+C  Aufräumen\nStrg+Alt+R  Clip sichern",
                ForeColor = Theme.TextDim, Font = Theme.FontReg8,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Location = new Point(16, sidebar.Height - 126), Size = new Size(174, 66)
            });

            _lblGameBadge = new Label
            {
                Text = "●  ULTRA-CLEAN AKTIV", Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Location = new Point(14, sidebar.Height - 54), Size = new Size(176, 36),
                TextAlign = ContentAlignment.MiddleCenter, Font = Theme.FontBold85,
                BackColor = Color.FromArgb(18, 48, 38), ForeColor = Theme.AccentGreen
            };
            sidebar.Controls.Add(_lblGameBadge);

            // --- CONTENT HOST ---
            _contentHost = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgCanvas };
            Controls.Add(_contentHost);
            _contentHost.BringToFront();

            _pages = new Panel[12];
            for (int i = 0; i < 12; i++)
            {
                _pages[i] = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgCanvas, Padding = new Padding(24, 16, 24, 20) };
                _contentHost.Controls.Add(_pages[i]);
            }

            DiagnosticsManager.RecordingEnabled = _settings.DiagnosticsEnabled;

            BuildDashboardPage(_pages[0]);
            BuildAppsPage(_pages[1]);
            BuildGamesPage(_pages[2]);
            BuildLiteAppsPage(_pages[3]);
            BuildDriversXmpPage(_pages[4]);
            BuildStressTestPage(_pages[5]);
            BuildClipsPage(_pages[6]);
            BuildOptimizePage(_pages[7]);
            BuildAiAssistantPage(_pages[8]);
            BuildWhitelistPage(_pages[9]);
            BuildLogPage(_pages[10]);
            BuildUpdatesPage(_pages[11]);

            // --- TRAY ICON ---
            ContextMenuStrip trayMenu = new ContextMenuStrip();
            trayMenu.Items.Add("TrueClose öffnen", null, delegate(object s, EventArgs e) { RestoreMainWindow(); });
            trayMenu.Items.Add("⚡ Gaming-Turbo (Alles reinigen + Boost)", null, delegate(object s, EventArgs e) { RunGamingTurbo(); });
            trayMenu.Items.Add("Hintergrund komplett leeren (Strg+Alt+C)", null, delegate(object s, EventArgs e) { CleanBackgroundApps(false); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Mini-Overlay ein/aus", null, delegate(object s, EventArgs e) { _tglHud.Checked = !_tglHud.Checked; });
            trayMenu.Items.Add("Auto-Close ein/aus", null, delegate(object s, EventArgs e) { _tglAutoClose.Checked = !_tglAutoClose.Checked; });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("TrueClose komplett beenden", null, delegate(object s, EventArgs e) { _forceExit = true; Close(); });

            _trayIcon = new NotifyIcon { Icon = Theme.CreateAppIcon(_settings.AutoCloseEnabled), Text = "TrueClose 5.9.1 — Ultra-Light", ContextMenuStrip = trayMenu, Visible = true };
            _trayIcon.DoubleClick += delegate(object s, EventArgs e) { RestoreMainWindow(); };

            // --- HUD OVERLAY ---
            _hud = new HudOverlayForm(
                _settings,
                delegate() { CleanBackgroundApps(false); },
                delegate() { RestoreMainWindow(); },
                delegate(Point pt) { _settings.HudX = pt.X; _settings.HudY = pt.Y; _settings.Save(); }
            );

            // --- VERIFIED KILL EVENT (marshaled safely to UI thread) ---
            _engine.GameStartedAutoBoost += delegate(object s, string gameProc)
            {
                if (IsDisposed || !_settings.AutoBoostOnGameStart) return;
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    try
                    {
                        if (!(_settings.LaptopBatterySaver && HardwareInfo.IsOnBatteryPower())) ActivateUltimatePowerPlanWorker(true);
                        int c; long b; long a;
                        long freed = _engine.BoostWorkingSetRam(out c, out b, out a);
                        if (!IsDisposed)
                        {
                            BeginInvoke(new MethodInvoker(delegate()
                            {
                                AddLog(string.Format("⚡ Auto-Game-Boost (Steam/Normalstart erkannt: {0}): Ultimative Leistung + {1} MB RAM getrimmt.", gameProc, freed));
                                if (_settings.ShowToastNotifications && !NativeMethods.IsFullscreenGameRunning())
                                    ShowToast("⚡ Auto-Game-Boost aktiv", gameProc + " erkannt — Leistung & Priorität automatisch optimiert!", Theme.AccentPurple);
                            }));
                        }
                    }
                    catch { }
                });
            };

            _engine.ProcessAutoKilled += delegate(object s, KillEventArgs args)
            {
                if (IsDisposed) return;
                MethodInvoker handle = delegate() { HandleVerifiedKillEvent(args); };
                if (InvokeRequired) { try { BeginInvoke(handle); } catch { } }
                else { handle(); }
            };

            // --- LOW-CPU TIMERS ---
            _monitorTimer = new System.Windows.Forms.Timer { Interval = 850 };
            _monitorTimer.Tick += delegate(object s, EventArgs e) { _engine.TickMonitor(_settings); };
            _monitorTimer.Start();

            _statsTimer = new System.Windows.Forms.Timer { Interval = 3500 };
            _statsTimer.Tick += delegate(object s, EventArgs e) { RefreshStatsAndHud(); };
            _statsTimer.Start();

            // Self-RAM trimming every 45s in background + lightweight 2h periodic update check (0 extra timers!)
            DateTime lastPeriodicUpdateUtc = DateTime.UtcNow;
            _selfTrimTimer = new System.Windows.Forms.Timer { Interval = 45000 };
            _selfTrimTimer.Tick += delegate(object s, EventArgs e)
            {
                if (!Visible) NativeMethods.TrimSelfMemory();
                if (_settings.AutoCheckUpdates && !_updatePopupShownThisSession && (DateTime.UtcNow - lastPeriodicUpdateUtc).TotalMinutes >= 120.0)
                {
                    lastPeriodicUpdateUtc = DateTime.UtcNow;
                    RunUpdateCheckAsync(true);
                }
            };
            _selfTrimTimer.Start();

            SelectPage(0);
            RefreshWhitelistUI();
            if (!_startMinimized) RefreshStatsAndHud();
            UpdateHudVisibility();
            DisableMnemonicsRecursive(this);
            AddLog("TrueClose 5.9.1 gestartet — Ultra-Light RAM-Engine, Lite-Apps & Auto-Update aktiv.");

            // Auto-update check on PC boot & app start (with retry if Wi-Fi/LAN is still connecting!)
            if (_settings.AutoCheckUpdates)
            {
                string effRepo = AutoUpdater.ResolveEffectiveRepo(_settings.UpdateRepo);
                if (!string.IsNullOrEmpty(effRepo))
                {
                    ThreadPool.QueueUserWorkItem(delegate(object st)
                    {
                        Thread.Sleep(5000);
                        if (IsDisposed) return;
                        RunUpdateCheckAsync(true);

                        // Retry once after 20s in case PC just booted and internet wasn't ready yet
                        Thread.Sleep(20000);
                        if (!IsDisposed && (_lastUpdateResult == null || !_lastUpdateResult.Success))
                            RunUpdateCheckAsync(true);
                    });
                }
            }
        }

        private void HandleVerifiedKillEvent(KillEventArgs args)
        {
            long freedMB = Math.Max(0, (long)Math.Round(args.FreedKB / 1024.0));
            _sessionFreedMB += freedMB;
            _sessionKilledProcs += args.KilledCount;
            _settings.LifetimeFreedMB += freedMB;
            _settings.LifetimeKilledProcesses += args.KilledCount;
            _settings.Save();

            string ramStr = args.FreedKB >= 1024 ? string.Format("{0:F1} MB", args.FreedKB / 1024.0) : string.Format("{0} KB", args.FreedKB);
            string timeStr = DateTime.Now.ToString("HH:mm:ss");

            if (args.VerifiedZero)
            {
                _lblLastConfirm.Text = string.Format("✓ [{0}]  {1} VERIFIZIERT KOMPLETT BEENDET (0 Restprozesse • {2} gekillt • {3} frei)", timeStr, args.ProcessName, args.KilledCount, ramStr);
                _lblLastConfirm.ForeColor = Theme.AccentGreen;
                AddLog(string.Format("✓ {0} komplett beendet (0 Reste • {1} • {2} Proz. • {3} frei)", args.ProcessName, args.Reason, args.KilledCount, ramStr));
                if (_settings.ShowToastNotifications)
                {
                    ShowToast(
                        "✓  " + args.ProcessName + " komplett beendet",
                        string.Format("Verifiziert: 0 Restprozesse • {0} Proz. • {1} frei", args.KilledCount, ramStr),
                        Theme.AccentGreen
                    );
                }
            }
            else
            {
                _lblLastConfirm.Text = string.Format("⚠ [{0}]  {1}: {2} beendet, aber {3} Restprozess(e) noch aktiv (geschützt/Admin)", timeStr, args.ProcessName, args.KilledCount, args.RemainingCount);
                _lblLastConfirm.ForeColor = Theme.AccentAmber;
                AddLog(string.Format("⚠ {0}: {1} beendet, {2} Restprozess(e) aktiv ({3})", args.ProcessName, args.KilledCount, args.RemainingCount, args.Reason));
                // Kein nerviges Dauer-Popup bei geschuetzten System-Resten (nur im Verlauf protokollieren)
            }

            if (Visible || _hud.Visible) RefreshStatsAndHud();
            if (Visible && _pages[1].Visible) RefreshRunningAppsList();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == NativeMethods.WM_HOTKEY)
            {
                int id = m.WParam.ToInt32();
                if (id == HOTKEY_KILL_ACTIVE)
                {
                    ThreadPool.QueueUserWorkItem(delegate(object st)
                    {
                        long kb; int cnt; int rem;
                        string appName = _engine.KillActiveForegroundWindow(_settings, out kb, out cnt, out rem);
                        if (!string.IsNullOrEmpty(appName) && cnt > 0 && !IsDisposed)
                        {
                            BeginInvoke(new MethodInvoker(delegate()
                            {
                                string ramStr = string.Format("{0:F1} MB", kb / 1024.0);
                                string title = rem == 0 ? ("⚡ Komplett beendet: " + appName) : ("⚠ Teilweise beendet: " + appName);
                                string sub = rem == 0 ? string.Format("0 Restprozesse • {0} Proz. • {1} frei (Strg+Alt+X)", cnt, ramStr)
                                                      : string.Format("{0} gekillt, {1} Restprozess(e) aktiv", cnt, rem);
                                AddLog(string.Format("Hotkey Strg+Alt+X: {0} ({1} Proz., {2} Reste, {3})", appName, cnt, rem, ramStr));
                                ShowToast(title, sub, rem == 0 ? Theme.AccentRed : Theme.AccentAmber);
                                RefreshStatsAndHud();
                            }));
                        }
                    });
                }
                else if (id == HOTKEY_CLEAN_ALL) CleanBackgroundApps(Visible && _pages[1].Visible);
                else if (id == HOTKEY_SAVE_CLIP) SaveReplayClipAction();
            }
            base.WndProc(ref m);
        }

        private void BuildDashboardPage(Panel p)
        {
            VerticalScrollPanel scroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(scroll);

            AddPageHeader(scroll, "Dashboard", "Ultra-Light RAM-Engine, verifizierte Bestätigung & Live-Prozesszähler");

            _bellButton = new BellButton { Location = new Point(730, 8) };
            _bellButton.Click += delegate(object s, EventArgs e) { OnBellClicked(); };
            scroll.Controls.Add(_bellButton);
            _bellButton.BringToFront();

            _cardBanner = new RoundedCard { Location = new Point(0, 62), Size = new Size(780, 42), BackColor = Color.FromArgb(18, 36, 32), BorderColor = Color.FromArgb(26, 86, 66) };
            scroll.Controls.Add(_cardBanner);

            _lblLastConfirm = new Label
            {
                Text = "●  Bereit — Bestätigung erscheint erst nach echter Prüfung (0 Restprozesse inkl. Launcher wie SpotifyLauncher).",
                ForeColor = Theme.AccentGreen, Font = Theme.FontBold85,
                Dock = DockStyle.Fill, Padding = new Padding(14, 0, 14, 0), TextAlign = ContentAlignment.MiddleLeft
            };
            _cardBanner.Controls.Add(_lblLastConfirm);

            _metricCards = new RoundedCard[4];
            _metricCards[0] = CreateMetricCard(scroll, "CPU-AUSLASTUNG", "cpu", Theme.AccentCyan, out _lblDashCpu);
            _barCpu = new ModernProgressBar { Location = new Point(14, 68), Size = new Size(140, 7), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, BarColor = Theme.AccentCyan };
            _metricCards[0].Controls.Add(_barCpu);

            _metricCards[1] = CreateMetricCard(scroll, "ARBEITSSPEICHER", "ram", Theme.AccentBlue, out _lblDashRam);
            _barRam = new ModernProgressBar { Location = new Point(14, 68), Size = new Size(140, 7), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, BarColor = Theme.AccentBlue };
            _metricCards[1].Controls.Add(_barRam);

            _metricCards[2] = CreateMetricCard(scroll, "WINDOWS-PROZESSE", "procs", Theme.AccentPurple, out _lblDashProcs);
            _metricCards[3] = CreateMetricCard(scroll, "GESPART (PROZ. / RAM)", "saved", Theme.AccentGreen, out _lblDashFreed);

            _cardImpact = new RoundedCard { Location = new Point(0, 214), Size = new Size(780, 156) };
            scroll.Controls.Add(_cardImpact);

            _cardImpact.Controls.Add(new Label { Text = "Vorher/Nachher-Wirkungsbericht & 1-Klick-Turbo (offene Taskleisten-Apps & Spiele geschützt)", Font = Theme.FontBold95, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(700, 20) });

            _lblImpactSummary = new Label
            {
                Text = "Drücke auf „Gaming-Turbo“ oder „Alles leeren“, um Prozessanzahl & RAM live sinken zu sehen.",
                Font = Theme.FontReg85, ForeColor = Theme.AccentCyan,
                Location = new Point(16, 34), Size = new Size(740, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _cardImpact.Controls.Add(_lblImpactSummary);

            _ramChart = new RamHistoryChart { Location = new Point(16, 60), Size = new Size(340, 80), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _cardImpact.Controls.Add(_ramChart);

            ModernButton btnTurbo = CreateAnchoredBtn("⚡ Gaming-Turbo (Max Leistung)", 372, 60, 196, Theme.AccentPurple, AnchorStyles.Top | AnchorStyles.Right);
            btnTurbo.Click += delegate(object s, EventArgs e) { RunGamingTurbo(); }; _cardImpact.Controls.Add(btnTurbo);

            ModernButton btnCleanBg = CreateAnchoredBtn("Alles im Hintergrund leeren", 574, 60, 190, Theme.AccentRed, AnchorStyles.Top | AnchorStyles.Right);
            btnCleanBg.Click += delegate(object s, EventArgs e) { CleanBackgroundApps(true); }; _cardImpact.Controls.Add(btnCleanBg);

            ModernButton btnRamBoost = CreateAnchoredBtn("RAM-Boost (Trim)", 372, 104, 196, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Right);
            btnRamBoost.Height = 34; btnRamBoost.Click += delegate(object s, EventArgs e) { RunRamBoost(); }; _cardImpact.Controls.Add(btnRamBoost);

            ModernButton btnToGames = CreateAnchoredBtn("Spiele-Zentrale →", 574, 104, 190, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnToGames.Height = 34; btnToGames.Click += delegate(object s, EventArgs e) { SelectPage(2); }; _cardImpact.Controls.Add(btnToGames);

            _cardSwitches = new RoundedCard { Location = new Point(0, 384), Size = new Size(780, 470) };
            scroll.Controls.Add(_cardSwitches);

            _cardSwitches.Controls.Add(new Label { Text = "Echtzeit-Automatik & Prozess-Wächter", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(380, 22) });

            _tglAutoClose = AddToggleRow(_cardSwitches, 42, "Auto-Close beim Klick auf [X] (inkl. Launcher)", "Killt App + zugehörige Launcher (z. B. Spotify + SpotifyLauncher) und bestätigt erst bei 0 Resten", _settings.AutoCloseEnabled, Theme.AccentGreen);
            _tglAutoClose.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoCloseEnabled = _tglAutoClose.Checked; _settings.Save(); UpdateStatusBadges(false); };

            _tglSuspended = AddToggleRow(_cardSwitches, 77, "„Angehalten“-Apps blitzschnell killen", "Entfernt im Task-Manager angehaltene Rest-Prozesse (auch 0,5 MB Store-Reste) mit 2-Pass-Prüfung", _settings.AutoKillSuspended, Theme.AccentAmber);
            _tglSuspended.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoKillSuspended = _tglSuspended.Checked; _settings.Save(); };

            _tglStrictGuard = AddToggleRow(_cardSwitches, 112, "Dauer-Wächter: Alles schließen, was NICHT in der Taskleiste ist", "Beendet versteckte Tray-/Bloat-Apps (ChatGPT, Claude, Widgets, Edge-Boost, Updater) nach 12s Startschutz", _settings.StrictTaskbarGuard, Theme.AccentRed);
            _tglStrictGuard.CheckedChanged += delegate(object s, EventArgs e) { _settings.StrictTaskbarGuard = _tglStrictGuard.Checked; _settings.Save(); };

            _tglGamingGuard = AddToggleRow(_cardSwitches, 147, "Gaming-Guard & Taskleisten-Schutz", "Schützt automatisch alle offenen Taskleisten-Fenster sowie laufende Spiele inkl. deren Launcher", _settings.GamingGuardEnabled, Theme.AccentPurple);
            _tglGamingGuard.CheckedChanged += delegate(object s, EventArgs e) { _settings.GamingGuardEnabled = _tglGamingGuard.Checked; _settings.Save(); };

            _tglAutoGamePrio = AddToggleRow(_cardSwitches, 182, "Auto-Spiel-Priorität „Hoch“", "Gibt erkannten Spielen automatisch hohe CPU-Priorität für stabilere 1%-Lows & weniger Ruckler", _settings.AutoGamePriority, Theme.AccentCyan);
            _tglAutoGamePrio.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoGamePriority = _tglAutoGamePrio.Checked; _settings.Save(); };

            _tglTimerRes = AddToggleRow(_cardSwitches, 217, "Auto-Timer-Resolution (0,5 ms nur beim Zocken)", "Senkt Windows-Timer-Latenz & Frametime-Jitter in Spielen (gibt sie auf dem Desktop automatisch frei)", _settings.AutoTimerResolution, Theme.AccentGreen);
            _tglTimerRes.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoTimerResolution = _tglTimerRes.Checked; _settings.Save(); };

            _tglGamingFocus = AddToggleRow(_cardSwitches, 252, "Gaming-Fokus: Offene Browser/Apps beim Zocken drosseln", "Setzt offene Browser/Discord/Spotify im Spiel auf niedrige CPU-Prio (ohne Schließen) für bessere 1%-Lows", _settings.GamingFocusMode, Theme.AccentPurple);
            _tglGamingFocus.CheckedChanged += delegate(object s, EventArgs e) { _settings.GamingFocusMode = _tglGamingFocus.Checked; _settings.Save(); };

            _tglHud = AddToggleRow(_cardSwitches, 287, "Schwebendes Mini-Overlay (HUD)", "Zeigt live CPU, RAM, Prozessanzahl & Clean-Knopf kompakt oben rechts auf dem Desktop", _settings.ShowHudOverlay, Theme.AccentBlue);
            _tglHud.CheckedChanged += delegate(object s, EventArgs e) { _settings.ShowHudOverlay = _tglHud.Checked; _settings.Save(); UpdateHudVisibility(); };

            _tglHideHudFs = AddToggleRow(_cardSwitches, 322, "Overlay in Vollbild-Spielen automatisch ausblenden", "Stört nicht beim Zocken — erscheint automatisch wieder auf dem Desktop", _settings.HideHudInFullscreen, Theme.AccentCyan);
            _tglHideHudFs.CheckedChanged += delegate(object s, EventArgs e) { _settings.HideHudInFullscreen = _tglHideHudFs.Checked; _settings.Save(); UpdateHudVisibility(); };

            _tglToast = AddToggleRow(_cardSwitches, 357, "Verifiziertes Bestätigungs-Popup", "Zeigt unten rechts erst an, wenn wirklich 0 Restprozesse übrig sind", _settings.ShowToastNotifications, Theme.AccentBlue);
            _tglToast.CheckedChanged += delegate(object s, EventArgs e) { _settings.ShowToastNotifications = _tglToast.Checked; _settings.Save(); };

            _tglLaptopSaver = AddToggleRow(_cardSwitches, 392, "Laptop-Akku-Schutz (Auto-Profil bei Akku / Netzteil)", "Auf Laptops: wechselt im Akkubetrieb auf Ausbalanciert & pausiert 0,5 ms Timer; auf Desktop-PCs inaktiv", _settings.LaptopBatterySaver, Theme.AccentAmber);
            _tglLaptopSaver.CheckedChanged += delegate(object s, EventArgs e) { _settings.LaptopBatterySaver = _tglLaptopSaver.Checked; _settings.Save(); };

            _tglAutostart = AddToggleRow(_cardSwitches, 428, "Dauerhaft mit Windows starten", "Startet extrem sparsam (~4–8 MB RAM) direkt im Hintergrund", AppSettings.IsAutostartEnabled(), Theme.AccentGreen);
            _tglAutostart.CheckedChanged += delegate(object s, EventArgs e) { AppSettings.SetAutostart(_tglAutostart.Checked); };

            scroll.Resize += delegate(object s, EventArgs e) { LayoutDashboard(scroll); };
            LayoutDashboard(scroll);
        }

        private void LayoutDashboard(VerticalScrollPanel scroll)
        {
            int w = scroll.ContentWidth;
            scroll.SuspendLayout();
            foreach (Control c in scroll.Controls)
            {
                if (c is Label) c.Width = Math.Max(200, w - c.Left - 56);
            }
            if (_bellButton != null) scroll.PlaceAt(_bellButton, Math.Max(200, w - _bellButton.Width), 6);
            scroll.PlaceAt(_cardBanner, 0, 62);
            _cardBanner.Width = w;
            int gap = 12;
            int cw = Math.Max(100, (w - gap * 3) / 4);
            for (int i = 0; i < 4; i++)
            {
                int cx = i * (cw + gap);
                int thisW = (i == 3) ? Math.Max(100, w - cx) : cw;
                scroll.PlaceAt(_metricCards[i], cx, 114);
                _metricCards[i].Size = new Size(thisW, 90);
            }
            scroll.PlaceAt(_cardImpact, 0, 214);
            _cardImpact.Width = w;
            scroll.PlaceAt(_cardSwitches, 0, 384);
            _cardSwitches.Width = w;
            scroll.ResumeLayout(true);
            scroll.SuppressHorizontalScroll();
        }

        private void BuildAppsPage(Panel p)
        {
            AddPageHeader(p, "Laufende Apps & Prozesse", "Inklusive kleiner 0,5-MB-Prozesse, SpotifyLauncher, ChatGPT, Claude, Widgets & Edge-WebView2");

            RoundedCard card = new RoundedCard { Location = new Point(24, 76), Size = new Size(p.Width - 48, p.Height - 96), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(card);

            _txtAppSearch = new TextBox { Location = new Point(16, 14), Size = new Size(250, 26), BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg95 };
            _txtAppSearch.TextChanged += delegate(object s, EventArgs e) { RefreshRunningAppsList(); }; card.Controls.Add(_txtAppSearch);

            _lblAppsSummary = new Label { Location = new Point(276, 16), Size = new Size(card.Width - 292, 22), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, ForeColor = Theme.TextSecondary, Font = Theme.FontBold85, TextAlign = ContentAlignment.MiddleRight };
            card.Controls.Add(_lblAppsSummary);

            _listApps = new ListBox { Location = new Point(16, 48), Size = new Size(card.Width - 32, card.Height - 110), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None, DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 38, SelectionMode = SelectionMode.MultiExtended };
            _listApps.DrawItem += DrawAppRow; card.Controls.Add(_listApps);

            int btnY = card.Height - 48;
            ModernButton btnRef = CreateAnchoredBtn("Aktualisieren", 16, btnY, 120, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnRef.Click += delegate(object s, EventArgs e) { RefreshRunningAppsList(); }; card.Controls.Add(btnRef);

            ModernButton btnWl = CreateAnchoredBtn("Auf Schutzliste", 146, btnY, 136, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Left);
            btnWl.Click += delegate(object s, EventArgs e) { AddSelectedAppsToWhitelist(); }; card.Controls.Add(btnWl);

            ModernButton btnKill = CreateAnchoredBtn("Ausgewählte killen", 292, btnY, 158, Theme.AccentRed, AnchorStyles.Bottom | AnchorStyles.Left);
            btnKill.Click += delegate(object s, EventArgs e) { KillSelectedApps(); }; card.Controls.Add(btnKill);

            ModernButton btnClean = CreateAnchoredBtn("Alle nicht-offenen Apps leeren", card.Width - 240, btnY, 224, Color.FromArgb(185, 38, 38), AnchorStyles.Bottom | AnchorStyles.Right);
            btnClean.Click += delegate(object s, EventArgs e) { CleanBackgroundApps(true); }; card.Controls.Add(btnClean);
        }

        private Dictionary<string, Image> _gameIconCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        private Image GetGameIconCached(GameEntry g)
        {
            if (g == null) return null;
            string cacheKey = !string.IsNullOrEmpty(g.IconPath) ? g.IconPath : (g.ExePath ?? g.Name);
            Image cached;
            if (_gameIconCache.TryGetValue(cacheKey, out cached)) return cached;

            // 1. Load real Steam/Store/ICO image file if found
            if (!string.IsNullOrEmpty(g.IconPath) && File.Exists(g.IconPath))
            {
                try
                {
                    if (g.IconPath.EndsWith(".ico", StringComparison.OrdinalIgnoreCase))
                    {
                        using (Icon ic = new Icon(g.IconPath, 32, 32))
                        {
                            Bitmap b = ic.ToBitmap();
                            _gameIconCache[cacheKey] = b;
                            return b;
                        }
                    }
                    else
                    {
                        using (FileStream fs = new FileStream(g.IconPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                        using (Image raw = Image.FromStream(fs))
                        {
                            Bitmap thumb = new Bitmap(32, 32);
                            using (Graphics g2 = Graphics.FromImage(thumb))
                            {
                                g2.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g2.SmoothingMode = SmoothingMode.AntiAlias;
                                // Center-crop to square so Steam headers look sharp and clean
                                int side = Math.Min(raw.Width, raw.Height);
                                int sx = (raw.Width - side) / 2;
                                int sy = (raw.Height - side) / 2;
                                g2.DrawImage(raw, new Rectangle(0, 0, 32, 32), new Rectangle(sx, sy, side, side), GraphicsUnit.Pixel);
                            }
                            _gameIconCache[cacheKey] = thumb;
                            return thumb;
                        }
                    }
                }
                catch { }
            }

            // 2. Fallback: Crisp large EXE icon via Win32 ExtractIconEx -> Icon.ExtractAssociatedIcon
            if (!string.IsNullOrEmpty(g.ExePath) && File.Exists(g.ExePath))
            {
                Bitmap largeBmp = NativeMethods.ExtractLargeExeIconBitmap(g.ExePath);
                if (largeBmp != null)
                {
                    _gameIconCache[cacheKey] = largeBmp;
                    return largeBmp;
                }
                try
                {
                    using (Icon ic = Icon.ExtractAssociatedIcon(g.ExePath))
                    {
                        if (ic != null)
                        {
                            Bitmap bmp = ic.ToBitmap();
                            _gameIconCache[cacheKey] = bmp;
                            return bmp;
                        }
                    }
                }
                catch { }
            }
            return null;
        }

        private void BuildGamesPage(Panel p)
        {
            AddPageHeader(p, "Spiele-Zentrale & Booster", "Echte Infos pro Spiel (Größe, Laufwerk, Starts) + wirksame Windows-Booster & 1-Klick Gaming-Turbo-Start");

            RoundedCard hwCard = new RoundedCard { Location = new Point(24, 74), Size = new Size(p.Width - 48, 44), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Color.FromArgb(18, 25, 38), BorderColor = Color.FromArgb(46, 72, 118), AccentTopColor = Theme.AccentCyan };
            p.Controls.Add(hwCard);
            hwCard.Controls.Add(new Label
            {
                Dock = DockStyle.Fill, Padding = new Padding(14, 0, 14, 0), TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, ForeColor = Theme.AccentCyan, Font = Theme.FontBold85, UseMnemonic = false,
                Text = string.Format("GPU: {0} ({1} GB)  •  RAM: {2} GB  •  Monitor: {3}×{4} @ {5} Hz", _hw.GpuName, _hw.GpuVramGB, _hw.RamGB, _hw.ScreenWidth, _hw.ScreenHeight, _hw.RefreshRateHz)
            });

            RoundedCard leftCard = new RoundedCard { Location = new Point(24, 128), Size = new Size(326, p.Height - 148), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left };
            p.Controls.Add(leftCard);
            leftCard.Controls.Add(new Label { Text = "Deine Spiele-Bibliothek", Font = Theme.FontBold95, ForeColor = Theme.TextPrimary, Location = new Point(14, 12), Size = new Size(298, 20), UseMnemonic = false });

            _listGames = new ListBox
            {
                Location = new Point(12, 40), Size = new Size(302, leftCard.Height - 102),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 44, Font = Theme.FontReg95
            };
            _listGames.DrawItem += DrawGameRow;
            _listGames.SelectedIndexChanged += delegate(object s, EventArgs e) { OnGameSelectionChanged(); };
            _listGames.DoubleClick += delegate(object s, EventArgs e) { BoostAndLaunchSelectedGame(); };
            leftCard.Controls.Add(_listGames);

            ModernButton btnScan = CreateAnchoredBtn("Neu scannen", 14, leftCard.Height - 48, 132, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnScan.Click += delegate(object s, EventArgs e) { RefreshGamesList(); }; leftCard.Controls.Add(btnScan);

            ModernButton btnAddExe = CreateAnchoredBtn("+ Spiel (.exe)", 156, leftCard.Height - 48, 156, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Right);
            btnAddExe.Click += delegate(object s, EventArgs e) { AddCustomGameExe(); }; leftCard.Controls.Add(btnAddExe);

            RoundedCard rightCard = new RoundedCard { Location = new Point(364, 128), Size = new Size(p.Width - 388, p.Height - 148), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, AccentTopColor = Theme.AccentPurple };
            p.Controls.Add(rightCard);

            _lblGameDetailTitle = new Label { Text = "Wähle links ein Spiel aus", Font = Theme.FontHeader, ForeColor = Theme.TextPrimary, Location = new Point(20, 16), Size = new Size(rightCard.Width - 40, 32), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblGameDetailTitle);

            _lblGameDetailInfo = new Label { Text = "Plattform, Laufwerk & Pfad erscheinen hier.", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(20, 52), Size = new Size(rightCard.Width - 40, 36), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblGameDetailInfo);

            // Fact strip: Size + Drive + Starts/Last played
            Panel factBox = new Panel { Location = new Point(20, 96), Size = new Size(rightCard.Width - 40, 62), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg };
            rightCard.Controls.Add(factBox);

            _lblGameSizeInfo = new Label { Text = "Speicherplatz: --", Font = Theme.FontBold95, ForeColor = Theme.AccentCyan, Location = new Point(14, 10), Size = new Size(factBox.Width - 28, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            factBox.Controls.Add(_lblGameSizeInfo);

            _lblGamePlayStats = new Label { Text = "Turbo-Starts: 0  •  Zuletzt gestartet: noch nicht über TrueClose", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(14, 34), Size = new Size(factBox.Width - 28, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            factBox.Controls.Add(_lblGamePlayStats);

            // Real 100%-working Windows Per-Game Boosters!
            rightCard.Controls.Add(new Label { Text = "Pro-Spiel Windows-Booster (100 % wirksam — direkt im System gespeichert)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(20, 174), Size = new Size(rightCard.Width - 40, 22), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false });

            _tglGameGpuHigh = AddToggleRow(rightCard, 206, "Windows GPU-Höchstleistung für dieses Spiel", "Zwingt Windows, exakt diese .exe immer mit voller Leistung auf deiner Haupt-GPU auszuführen", false, Theme.AccentGreen);
            _tglGameGpuHigh.CheckedChanged += delegate(object s, EventArgs e) { OnGameBoosterToggled(); };

            _tglGameFsOpt = AddToggleRow(rightCard, 252, "Windows Vollbild-Optimierungen deaktivieren", "Verhindert DWM-Zusatzlatenz in vielen DX11/DX12-Spielen (Registry AppCompatFlags)", false, Theme.AccentCyan);
            _tglGameFsOpt.CheckedChanged += delegate(object s, EventArgs e) { OnGameBoosterToggled(); };

            _tglGameCpuPrio = AddToggleRow(rightCard, 298, "Automatisch hohe CPU-Priorität beim Start", "Greift auch bei normalem Start über Steam — setzt das Spiel automatisch auf CPU-Priorität „Hoch“", true, Theme.AccentPurple);
            _tglGameCpuPrio.CheckedChanged += delegate(object s, EventArgs e) { OnGameBoosterToggled(); };

            _tglGameAutoSteamBoost = AddToggleRow(rightCard, 344, "Auto-Game-Boost bei normalem Steam-/Desktop-Start", "Aktiviert Ultimative Leistung & RAM-Trim automatisch, sobald du irgendein Spiel über Steam startest", _settings.AutoBoostOnGameStart, Theme.AccentBlue);
            _tglGameAutoSteamBoost.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoBoostOnGameStart = _tglGameAutoSteamBoost.Checked; _settings.Save(); };

            _lblRecApplyStatus = new Label { Text = "Doppelklick links auf ein Spiel oder klicke unten auf „⚡ Mit Gaming-Turbo starten“, um RAM freizuräumen, Ultimative Leistung zu aktivieren und das Spiel sofort zu starten.", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(20, rightCard.Height - 100), Size = new Size(rightCard.Width - 40, 42), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblRecApplyStatus);

            ModernButton btnLaunch = CreateAnchoredBtn("⚡ Mit Gaming-Turbo starten ▶", 20, rightCard.Height - 50, 236, Theme.AccentGreen, AnchorStyles.Bottom | AnchorStyles.Left);
            btnLaunch.Click += delegate(object s, EventArgs e) { BoostAndLaunchSelectedGame(); }; rightCard.Controls.Add(btnLaunch);

            ModernButton btnFolder = CreateAnchoredBtn("📁 Spielordner öffnen", 268, rightCard.Height - 50, 176, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnFolder.Click += delegate(object s, EventArgs e) { OpenSelectedGameFolder(); }; rightCard.Controls.Add(btnFolder);

            ModernButton btnOptAll = CreateAnchoredBtn("Alle Booster an", 456, rightCard.Height - 50, 138, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Left);
            btnOptAll.Click += delegate(object s, EventArgs e)
            {
                _tglGameGpuHigh.Checked = true;
                _tglGameFsOpt.Checked = true;
                _tglGameCpuPrio.Checked = true;
                ShowToast("✓ Alle Booster aktiv", _lblGameDetailTitle.Text + " ist jetzt voll optimiert!", Theme.AccentGreen);
            };
            rightCard.Controls.Add(btnOptAll);
        }

        private void DrawGameRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _games.Count) return;
            GameEntry g = _games[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            Graphics gr = e.Graphics;
            gr.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = sel ? Color.FromArgb(32, 46, 70) : ((e.Index % 2 == 0) ? Theme.InputBg : Color.FromArgb(18, 23, 33));
            using (SolidBrush br = new SolidBrush(bg)) gr.FillRectangle(br, e.Bounds);
            if (sel)
            {
                using (SolidBrush bar = new SolidBrush(Theme.AccentCyan))
                    gr.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 4, 3, e.Bounds.Height - 8);
            }

            Image img = GetGameIconCached(g);
            Rectangle iconRect = new Rectangle(e.Bounds.X + 10, e.Bounds.Y + 8, 28, 28);
            if (img != null)
            {
                using (GraphicsPath clipP = Theme.CreateRoundedRect(iconRect, 6))
                {
                    Region oldC = gr.Clip;
                    gr.SetClip(clipP);
                    gr.DrawImage(img, iconRect);
                    gr.Clip = oldC;
                }
            }
            else
            {
                using (SolidBrush fb = new SolidBrush(Color.FromArgb(36, 46, 66)))
                using (GraphicsPath fp = Theme.CreateRoundedRect(iconRect, 6))
                    gr.FillPath(fb, fp);
                TextRenderer.DrawText(gr, "▶", Theme.FontBold85, iconRect, Theme.AccentCyan, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            bool boosted = g.IsBoostedCached;
            int badgeW = boosted ? 74 : 52;
            Rectangle badgeRect = new Rectangle(e.Bounds.X + e.Bounds.Width - badgeW - 6, e.Bounds.Y + 12, badgeW, 20);
            using (GraphicsPath bp = Theme.CreateRoundedRect(badgeRect, 5))
            using (SolidBrush bb = new SolidBrush(boosted ? Color.FromArgb(16, 56, 44) : Color.FromArgb(30, 40, 58)))
                gr.FillPath(bb, bp);
            TextRenderer.DrawText(gr, boosted ? "⚡ BOOST" : "BEREIT", Theme.FontBold75, badgeRect, boosted ? Theme.AccentGreen : Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            int textW = Math.Max(60, badgeRect.Left - (e.Bounds.X + 48));
            TextRenderer.DrawText(gr, g.Name, Theme.FontBold9, new Rectangle(e.Bounds.X + 46, e.Bounds.Y + 5, textW, 18), Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            string driveHint = (!string.IsNullOrEmpty(g.InstallDir) && g.InstallDir.Length >= 2) ? (" • Laufwerk " + g.InstallDir.Substring(0, 2).ToUpperInvariant()) : "";
            TextRenderer.DrawText(gr, g.Source + driveHint, Theme.FontReg8, new Rectangle(e.Bounds.X + 46, e.Bounds.Y + 23, textW, 15), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void OpenSelectedGameFolder()
        {
            int idx = _listGames.SelectedIndex;
            if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx];
            if (!string.IsNullOrEmpty(g.InstallDir) && Directory.Exists(g.InstallDir))
                try { Process.Start("explorer.exe", "\"" + g.InstallDir + "\""); } catch { }
        }

        private void BuildOptimizePage(Panel p)
        {
            _optScroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(_optScroll);

            AddPageHeader(_optScroll, "System & Optimierung", "Klicke bei jeder Karte auf [?] für die genaue Erklärung — alle Schalter werden dauerhaft gespeichert");

            RoundedCard expCard = new RoundedCard { Location = new Point(0, 62), Size = new Size(780, 114), BackColor = Color.FromArgb(18, 26, 42), BorderColor = Color.FromArgb(48, 76, 128), AccentTopColor = Theme.AccentCyan };
            _optScroll.Controls.Add(expCard);

            _lblOptExplainTitle = new Label { Text = "ℹ  Detail-Erklärung: Klicke auf ein [?] oder einen Schalter", Font = Theme.FontBold95, ForeColor = Theme.AccentCyan, Location = new Point(14, 12), Size = new Size(750, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            expCard.Controls.Add(_lblOptExplainTitle);

            _lblOptExplainBody = new Label { Text = "Alle Tweaks hier sind sicher, sauber rückgängig machbar und sparen direkt Windows-Prozesse, RAM, SSD-Speicher oder Latenz ein.", Font = Theme.FontReg85, ForeColor = Theme.TextPrimary, Location = new Point(14, 34), Size = new Size(750, 72), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            expCard.Controls.Add(_lblOptExplainBody);

            RoundedCard diskCard = new RoundedCard { Location = new Point(0, 188), Size = new Size(384, 178), AccentTopColor = Theme.AccentBlue };
            _optScroll.Controls.Add(diskCard);
            AddCardTitleWithHelp(diskCard, "Festplatte optimieren (TRIM / Defrag)", "Sichere Windows-Laufwerksoptimierung",
                "Festplatte optimieren (SSD TRIM / HDD Defrag)",
                "Sendet bei SSDs den sicheren TRIM-Befehl (hält volle Schreib- & Ladegeschwindigkeit ohne Verschleiß) und sortiert bei HDDs fragmentierte Dateien.");

            _cmbDrives = new ComboBox { Location = new Point(16, 56), Size = new Size(350, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbDrives.SelectedIndexChanged += delegate(object s, EventArgs e) { UpdateSelectedDriveInfo(); }; diskCard.Controls.Add(_cmbDrives);

            _lblDriveStats = new Label { Location = new Point(16, 88), Size = new Size(350, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, ForeColor = Theme.TextSecondary, Font = Theme.FontReg85 };
            diskCard.Controls.Add(_lblDriveStats);

            _barDrive = new ModernProgressBar { Location = new Point(16, 110), Size = new Size(350, 8), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BarColor = Theme.AccentCyan };
            diskCard.Controls.Add(_barDrive);

            ModernButton btnDefrag = CreateAnchoredBtn("Laufwerk jetzt optimieren", 16, 128, 350, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            btnDefrag.Click += delegate(object s, EventArgs e) { OptimizeSelectedDrive(); }; diskCard.Controls.Add(btnDefrag);

            RoundedCard cleanCard = new RoundedCard { Location = new Point(396, 188), Size = new Size(384, 178), AccentTopColor = Theme.AccentPurple };
            _optScroll.Controls.Add(cleanCard);
            AddCardTitleWithHelp(cleanCard, "Speicher, Shader-Cache & Ping", "Temp, DirectX-Shader, RAM-Trim & DNS",
                "Speicher, DirectX Shader-Cache & DNS-Reset",
                "• Temp & Papierkorb: gibt SSD-Speicher frei.\n• Shader-Cache: löscht alte DirectX/AMD/NVIDIA-Shader gegen Mikroruckler nach Treiber-Updates.\n• RAM-Boost: trimmt ungenutzten Speicher.\n• DNS-Reset: leert veraltete Netzwerk-Routen.");

            ModernButton btnTemp = new ModernButton { Text = "Temp", Location = new Point(16, 56), Size = new Size(106, 34), FillColor = Theme.AccentGreen, HoverColor = Color.FromArgb(34, 206, 148) };
            btnTemp.Click += delegate(object s, EventArgs e) { CleanTempFiles(); }; cleanCard.Controls.Add(btnTemp);

            ModernButton btnShader = new ModernButton { Text = "Shader-Cache", Location = new Point(130, 56), Size = new Size(116, 34), FillColor = Theme.AccentAmber, HoverColor = Color.FromArgb(252, 180, 48) };
            btnShader.Click += delegate(object s, EventArgs e) { CleanShaderCache(); }; cleanCard.Controls.Add(btnShader);

            ModernButton btnBin = new ModernButton { Text = "Papierkorb", Location = new Point(254, 56), Size = new Size(106, 34), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92) };
            btnBin.Click += delegate(object s, EventArgs e) { EmptyRecycleBin(); }; cleanCard.Controls.Add(btnBin);

            ModernButton btnDns = CreateAnchoredBtn("DNS-Cache leeren (Netzwerk-Reset)", 16, 98, 352, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            btnDns.Height = 32; btnDns.Click += delegate(object s, EventArgs e) { FlushDnsCache(); }; cleanCard.Controls.Add(btnDns);

            ModernButton btnRam = CreateAnchoredBtn("RAM-Boost (Arbeitsspeicher trimmen)", 16, 136, 352, Theme.AccentPurple, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            btnRam.Height = 32; btnRam.Click += delegate(object s, EventArgs e) { RunRamBoost(); }; cleanCard.Controls.Add(btnRam);

            RoundedCard powerCard = new RoundedCard { Location = new Point(0, 378), Size = new Size(780, 238), AccentTopColor = Theme.AccentGreen };
            _optScroll.Controls.Add(powerCard);
            AddCardTitleWithHelp(powerCard, "Gaming-Tweaks, Prozess-Bremsen & Energieprofil", "Stoppt dauerhaft heimliche Edge/Widgets-Prozesse + CPU-Energieprofil",
                "Prozess-Bremsen & Windows-Gaming-Tweaks",
                "• Edge/Chrome Boost AUS: Verhindert, dass Edge Startup-Boost heimlich 10–15 Prozesse startet.\n• Widgets AUS: Verhindert, dass Windows Widgets ständig WebView2-Prozesse im Hintergrund nachlädt.\n• Taskleiste „Task beenden“: Fügt im Rechtsklick auf Taskleisten-Symbole „Task beenden“ hinzu.\n• GameDVR AUS & 1:1 Maus: Bessere 1%-Lows & präzises Zielen.");

            _lblPowerPlan = new Label { Location = new Point(400, 12), Size = new Size(330, 22), Anchor = AnchorStyles.Top | AnchorStyles.Right, ForeColor = Theme.AccentCyan, Font = Theme.FontBold85, TextAlign = ContentAlignment.MiddleRight };
            powerCard.Controls.Add(_lblPowerPlan);

            ModernButton btnBal = new ModernButton { Text = "Ausbalanciert", Location = new Point(16, 54), Size = new Size(118, 32), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92) };
            btnBal.Click += delegate(object s, EventArgs e) { SetPowerPlan("381b4222-f694-41f0-9685-ff5bb260df2e", "Ausbalanciert"); }; powerCard.Controls.Add(btnBal);

            ModernButton btnHigh = new ModernButton { Text = "Höchstleistung", Location = new Point(142, 54), Size = new Size(124, 32), FillColor = Theme.AccentBlue, HoverColor = Color.FromArgb(84, 149, 255) };
            btnHigh.Click += delegate(object s, EventArgs e) { SetPowerPlan("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Höchstleistung"); }; powerCard.Controls.Add(btnHigh);

            ModernButton btnUlt = new ModernButton { Text = "Ultimative Leistung", Location = new Point(274, 54), Size = new Size(146, 32), FillColor = Theme.AccentPurple, HoverColor = Color.FromArgb(158, 114, 255) };
            btnUlt.Click += delegate(object s, EventArgs e) { ActivateUltimatePowerPlan(); }; powerCard.Controls.Add(btnUlt);

            ModernButton btnWinSec = CreateAnchoredBtn("Kernisolierung / VBS", 430, 54, 162, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnWinSec.Height = 32;
            btnWinSec.Click += delegate(object s, EventArgs e)
            {
                try { Process.Start(new ProcessStartInfo("windowsdefender://coreisolation") { UseShellExecute = true }); } catch { }
                ShowExplanation("Kernisolierung / Speicher-Integrität (VBS)", "Speicher-Integrität kann in CPU-lastigen Spielen 5–10% FPS kosten. Du kannst es im geöffneten Windows-Fenster gezielt prüfen.");
            };
            powerCard.Controls.Add(btnWinSec);

            ModernButton btnExp = CreateAnchoredBtn("Explorer neu laden", 600, 54, 134, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnExp.Height = 32; btnExp.Click += delegate(object s, EventArgs e) { RestartExplorer(); }; powerCard.Controls.Add(btnExp);

            Panel box1; Panel box2; Panel box3; Panel box4; Panel box5;
            _tglBrowserBg = AddCompactToggleResponsive(powerCard, 16, 98, 240, "Edge/Chrome Boost", "Status: AUS (spart RAM ✓)", "Status: AN (Standard)", _settings.BrowserBgDisabled || AppSettings.IsBrowserBgDisabled(), Theme.AccentGreen, out box1);
            _tglBrowserBg.CheckedChanged += delegate(object s, EventArgs e) { _settings.BrowserBgDisabled = _tglBrowserBg.Checked; _settings.Save(); AppSettings.SetBrowserBgDisabled(_tglBrowserBg.Checked); ShowExplanation("Browser-Hintergrund-Boost (gespeichert)", _tglBrowserBg.Checked ? "AUS: Microsoft Edge, Chrome & Brave starten keine heimlichen Hintergrundprozesse mehr." : "AN: Standard-Hintergrundverhalten wieder aktiv."); };

            _tglWidgets = AddCompactToggleResponsive(powerCard, 268, 98, 240, "Windows Widgets", "Status: AUS (spart RAM ✓)", "Status: AN (Standard)", _settings.WidgetsDisabled || AppSettings.IsWidgetsDisabled(), Theme.AccentGreen, out box2);
            _tglWidgets.CheckedChanged += delegate(object s, EventArgs e) { _settings.WidgetsDisabled = _tglWidgets.Checked; _settings.Save(); AppSettings.SetWidgetsDisabled(_tglWidgets.Checked); ShowExplanation("Windows Widgets (gespeichert)", _tglWidgets.Checked ? "AUS: Stoppt dauerhafte Widgets-Hintergrundprozesse." : "AN: Windows Widgets wieder aktiv."); };

            _tglTaskbarEndTask = AddCompactToggleResponsive(powerCard, 520, 98, 240, "Taskleiste „Task beenden“", "Status: AKTIV ✓", "Status: AUS", _settings.TaskbarEndTaskEnabled || AppSettings.IsTaskbarEndTaskEnabled(), Theme.AccentBlue, out box3);
            _tglTaskbarEndTask.CheckedChanged += delegate(object s, EventArgs e) { _settings.TaskbarEndTaskEnabled = _tglTaskbarEndTask.Checked; _settings.Save(); AppSettings.SetTaskbarEndTask(_tglTaskbarEndTask.Checked); ShowExplanation("Rechtsklick „Task beenden“ (gespeichert)", _tglTaskbarEndTask.Checked ? "AKTIV: Rechtsklick auf ein Taskleisten-Symbol zeigt direkt „Task beenden“." : "AUS: Standard-Kontextmenü."); };

            _tglGameDvr = AddCompactToggleResponsive(powerCard, 16, 166, 366, "GameDVR / Hintergrund-Aufnahme", "Status: AUS (bessere 1%-Lows ✓)", "Status: AN (Standard)", _settings.GameDvrDisabled || AppSettings.IsGameDvrDisabled(), Theme.AccentPurple, out box4);
            _tglGameDvr.CheckedChanged += delegate(object s, EventArgs e) { _settings.GameDvrDisabled = _tglGameDvr.Checked; _settings.Save(); AppSettings.SetGameDvrDisabled(_tglGameDvr.Checked); ShowExplanation("GameDVR (gespeichert)", _tglGameDvr.Checked ? "AUS: Hintergrund-Aufnahmen aus & Spielemodus aktiv." : "AN: Standard wiederhergestellt."); };

            _tglMouseAccel = AddCompactToggleResponsive(powerCard, 396, 166, 366, "Mausbeschleunigung (Zeigerpräzision)", "Status: AUS (1:1 Raw Aim ✓)", "Status: AN (Standard)", _settings.MouseAccelDisabled || NativeMethods.IsMouseAccelDisabled(), Theme.AccentCyan, out box5);
            _tglMouseAccel.CheckedChanged += delegate(object s, EventArgs e) { _settings.MouseAccelDisabled = _tglMouseAccel.Checked; _settings.Save(); NativeMethods.SetMouseAccelDisabled(_tglMouseAccel.Checked); ShowExplanation("Mausbeschleunigung (gespeichert)", _tglMouseAccel.Checked ? "AUS: Exakt lineare 1:1 Mausbewegung für Shooter." : "AN: Windows-Zeigerbeschleunigung aktiv."); };

            RoundedCard startCard = new RoundedCard { Location = new Point(0, 628), Size = new Size(780, 184) };
            _optScroll.Controls.Add(startCard);
            AddCardTitleWithHelp(startCard, "Autostart-Manager (Benutzer-Programme)", "Verhindert unnötige Prozesse schon direkt beim PC-Start",
                "Autostart-Manager", "Schaltet unnötige Programme beim Windows-Start ab (z. B. ChatGPT, Claude, Spotify, Launcher) und merkt sie sich zum Wiederaktivieren.");

            _listStartup = new ListBox { Location = new Point(16, 54), Size = new Size(600, 116), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontMono9 };
            startCard.Controls.Add(_listStartup);

            ModernButton btnToggleStart = CreateAnchoredBtn("Aktivieren / Aus", 628, 54, 136, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Right);
            btnToggleStart.Click += delegate(object s, EventArgs e) { ToggleSelectedStartup(); }; startCard.Controls.Add(btnToggleStart);

            ModernButton btnRefStart = CreateAnchoredBtn("Neu laden", 628, 98, 136, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnRefStart.Click += delegate(object s, EventArgs e) { RefreshStartupList(); }; startCard.Controls.Add(btnRefStart);

            Action layoutOpt = delegate()
            {
                int w = _optScroll.ContentWidth;
                _optScroll.SuspendLayout();
                foreach (Control c in _optScroll.Controls) if (c is Label) c.Width = Math.Max(200, w - c.Left);

                _optScroll.PlaceAt(expCard, 0, 62); expCard.Width = w;
                int half = (w - 12) / 2;
                _optScroll.PlaceAt(diskCard, 0, 188); diskCard.Width = half;
                int rightW = w - half - 12;
                _optScroll.PlaceAt(cleanCard, half + 12, 188); cleanCard.Width = rightW;

                // Responsive 3 buttons inside cleanCard
                int cBtnGap = 8;
                int cBtnW = Math.Max(70, (rightW - 32 - cBtnGap * 2) / 3);
                btnTemp.Location = new Point(16, 56); btnTemp.Width = cBtnW;
                btnShader.Location = new Point(16 + cBtnW + cBtnGap, 56); btnShader.Width = cBtnW;
                btnBin.Location = new Point(16 + (cBtnW + cBtnGap) * 2, 56); btnBin.Width = Math.Max(70, rightW - 16 - (16 + (cBtnW + cBtnGap) * 2));

                _optScroll.PlaceAt(powerCard, 0, 378); powerCard.Width = w;

                // Responsive 3-col top row + 2-col bottom row inside powerCard (zero clipping!)
                int innerW = w - 32;
                int col3 = Math.Max(150, (innerW - 20) / 3);
                box1.Location = new Point(16, 98); box1.Width = col3;
                box2.Location = new Point(16 + col3 + 10, 98); box2.Width = col3;
                box3.Location = new Point(16 + (col3 + 10) * 2, 98); box3.Width = Math.Max(150, w - 16 - box3.Left);

                int col2 = Math.Max(200, (innerW - 12) / 2);
                box4.Location = new Point(16, 166); box4.Width = col2;
                box5.Location = new Point(16 + col2 + 12, 166); box5.Width = Math.Max(200, w - 16 - box5.Left);

                // Reposition top action buttons cleanly inside powerCard
                btnExp.Location = new Point(w - 16 - btnExp.Width, 54);
                btnWinSec.Location = new Point(btnExp.Left - 8 - btnWinSec.Width, 54);

                _optScroll.PlaceAt(startCard, 0, 628); startCard.Width = w;
                _optScroll.ResumeLayout(true);
                _optScroll.SuppressHorizontalScroll();
            };
            _optScroll.Resize += delegate(object s, EventArgs e) { layoutOpt(); };
            layoutOpt();
        }

        // --- PAGE: KI-ASSISTENT (GEMINI / CHATGPT / OLLAMA + LIVE PC-DATEN & 1-KLICK-AKTIONEN) ---
        private void BuildAiAssistantPage(Panel p)
        {
            AddPageHeader(p, "KI-Assistent (Gemini / ChatGPT / Lokal)", "Liest live deine PC-/Laptop-Daten aus, findet Probleme & bietet sichere 1-Klick-Reparaturen — direkt per API oder kostenlos im Browser");

            // Card 1: KI-Verbindung (Gemini / OpenAI / Ollama)
            RoundedCard cfgCard = new RoundedCard { Location = new Point(24, 72), Size = new Size(p.Width - 48, 108), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AccentTopColor = Theme.AccentCyan };
            p.Controls.Add(cfgCard);

            cfgCard.Controls.Add(new MiniIconBox("bolt", Theme.AccentCyan, 20) { Location = new Point(14, 11) });
            cfgCard.Controls.Add(new Label { Text = "KI-Verbindung (optional für Direkt-Chat — unten auch 100 % kostenlos ohne API-Key nutzbar!)", Font = Theme.FontBold9, ForeColor = Theme.TextPrimary, Location = new Point(40, 12), Size = new Size(cfgCard.Width - 56, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

            cfgCard.Controls.Add(new Label { Text = "Anbieter:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(14, 42), Size = new Size(64, 22), UseMnemonic = false });
            _cmbAiProvider = new ComboBox { Location = new Point(80, 39), Size = new Size(146, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbAiProvider.Items.AddRange(new object[] { "Gemini", "OpenAI / ChatGPT", "Ollama (Lokal)" });
            int provIdx = (_settings.AiProvider == "OpenAI") ? 1 : ((_settings.AiProvider == "Ollama") ? 2 : 0);
            _cmbAiProvider.SelectedIndex = provIdx;
            _cmbAiProvider.SelectedIndexChanged += delegate(object s, EventArgs e) { OnAiProviderChanged(); };
            cfgCard.Controls.Add(_cmbAiProvider);

            cfgCard.Controls.Add(new Label { Text = "Modell:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(236, 42), Size = new Size(52, 22), UseMnemonic = false });
            _txtAiModel = new TextBox { Text = _settings.AiModel ?? "gemini-2.5-flash", Location = new Point(290, 40), Size = new Size(154, 24), BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg85 };
            cfgCard.Controls.Add(_txtAiModel);

            cfgCard.Controls.Add(new Label { Text = "API-Key:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(454, 42), Size = new Size(56, 22), UseMnemonic = false });
            _txtAiKey = new TextBox { Text = AiAssistantEngine.LoadApiKey(), UseSystemPasswordChar = true, Location = new Point(512, 40), Size = new Size(Math.Max(120, cfgCard.Width - 650), 24), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg85 };
            cfgCard.Controls.Add(_txtAiKey);

            ModernButton btnSaveAi = new ModernButton { Text = "Speichern", Size = new Size(88, 26), Location = new Point(cfgCard.Width - 130, 39), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Theme.AccentGreen, HoverColor = Color.FromArgb(34, 211, 153), Font = Theme.FontBold75 };
            btnSaveAi.Click += delegate(object s, EventArgs e) { SaveAiSettingsFromUi(); };
            cfgCard.Controls.Add(btnSaveAi);

            ModernButton btnGetKey = new ModernButton { Text = "?", Size = new Size(26, 26), Location = new Point(cfgCard.Width - 36, 39), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(38, 48, 68), HoverColor = Theme.AccentBlue, CornerRadius = 13, Font = Theme.FontBold85 };
            btnGetKey.Click += delegate(object s, EventArgs e)
            {
                try { Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true }); } catch { }
                ShowToast("Kostenloser Gemini Key", "Google AI Studio geöffnet — dort kannst du kostenlos einen API-Key erstellen.", Theme.AccentCyan);
            };
            cfgCard.Controls.Add(btnGetKey);

            cfgCard.Controls.Add(new Label { Text = "Endpoint (optional):", Font = Theme.FontReg8, ForeColor = Theme.TextDim, Location = new Point(14, 76), Size = new Size(118, 20), UseMnemonic = false });
            _txtAiEndpoint = new TextBox { Text = _settings.AiCustomEndpoint ?? "", Location = new Point(136, 73), Size = new Size(260, 22), BackColor = Theme.InputBg, ForeColor = Theme.TextSecondary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg8 };
            cfgCard.Controls.Add(_txtAiEndpoint);

            _lblAiStatus = new Label { Text = "✓ Live-PC-Daten aktiv (" + HardwareInfo.GetPowerStatusText() + ")", Font = Theme.FontBold75, ForeColor = Theme.AccentGreen, Location = new Point(406, 75), Size = new Size(cfgCard.Width - 420, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, UseMnemonic = false };
            cfgCard.Controls.Add(_lblAiStatus);

            // Card 2: Chat-Verlauf + Schnellfragen + Aktionsleiste + Eingabe
            RoundedCard chatCard = new RoundedCard { Location = new Point(24, 190), Size = new Size(p.Width - 48, p.Height - 210), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, AccentTopColor = Theme.AccentPurple };
            p.Controls.Add(chatCard);

            // Quick prompt chips
            string[,] quickPrompts = new string[,]
            {
                { "Was frisst RAM?", "Schau dir meine laufenden Prozesse und RAM-Auslastung an: Was frisst gerade unnötig Leistung und was kann ich schließen?" },
                { "Warum ruckelt es?", "Analysiere meinen PC (CPU, GPU, RAM, Treiber, VBS, Energieprofil): Was könnte gerade Ruckler oder schlechte FPS verursachen?" },
                { "Akku & Temp prüfen", "Prüfe meinen Geräte-Status (Laptop/Akku, Temperaturen, Energieprofil) und sag mir, was ich optimieren sollte." },
                { "Komplett-Check", "Mach einen kompletten Gesundheits-Check meines Systems anhand der Live-Daten und schlag mir die besten Optimierungen vor." }
            };
            for (int i = 0; i < quickPrompts.GetLength(0); i++)
            {
                string qLabel = quickPrompts[i, 0];
                string qPrompt = quickPrompts[i, 1];
                ModernButton qb = new ModernButton { Text = qLabel, Size = new Size(134, 26), Location = new Point(14 + i * 142, 12), FillColor = Color.FromArgb(32, 42, 62), HoverColor = Theme.AccentPurple, Font = Theme.FontBold75 };
                qb.Click += delegate(object s, EventArgs e) { _txtAiInput.Text = qPrompt; SendAiQuestionAction(); };
                chatCard.Controls.Add(qb);
            }

            _txtAiChatLog = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg9,
                Location = new Point(14, 46), Size = new Size(chatCard.Width - 28, chatCard.Height - 156),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Text = "✦ TrueClose KI-Assistent bereit!\r\n\r\n" +
                       "• Bei jeder Frage liest TrueClose automatisch deine echten Live-PC-Daten (CPU, GPU, RAM, Top-Prozesse, Treiber, Akku/Netzteil, Logs) aus und schickt sie als Kontext mit.\r\n" +
                       "• Wenn die KI eine Lösung vorschlägt, erscheinen direkt unter dem Chat sichere 1-Klick-Knöpfe (z. B. Hintergrund leeren, RAM-Boost, Gaming-Turbo, DNS-Reset).\r\n" +
                       "• Kein API-Key vorhanden? Tippe unten einfach deine Frage ein und klicke auf „🌐 Gemini Web“ — deine Live-PC-Daten + Frage werden sofort kopiert (einfach Strg+V drücken!)."
            };
            chatCard.Controls.Add(_txtAiChatLog);

            // Dynamic safe action buttons bar
            _pnlAiActions = new FlowLayoutPanel
            {
                Location = new Point(14, chatCard.Height - 104), Size = new Size(chatCard.Width - 28, 38),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.FromArgb(16, 22, 34), Padding = new Padding(4, 3, 4, 3), WrapContents = false, AutoScroll = true
            };
            chatCard.Controls.Add(_pnlAiActions);

            _txtAiInput = new TextBox
            {
                Location = new Point(14, chatCard.Height - 54), Size = new Size(chatCard.Width - 320, 34),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg95
            };
            _txtAiInput.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SendAiQuestionAction(); }
            };
            chatCard.Controls.Add(_txtAiInput);

            _btnAiSend = CreateAnchoredBtn("✦ Fragen (API)", chatCard.Width - 296, chatCard.Height - 56, 134, Theme.AccentPurple, AnchorStyles.Bottom | AnchorStyles.Right);
            _btnAiSend.Click += delegate(object s, EventArgs e) { SendAiQuestionAction(); };
            chatCard.Controls.Add(_btnAiSend);

            ModernButton btnWebGemini = CreateAnchoredBtn("🌐 Gemini Web", chatCard.Width - 154, chatCard.Height - 56, 140, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Right);
            btnWebGemini.Click += delegate(object s, EventArgs e) { OpenInWebAiAction(); };
            chatCard.Controls.Add(btnWebGemini);
        }

        private void OnAiProviderChanged()
        {
            int idx = _cmbAiProvider.SelectedIndex;
            if (idx == 0) { _txtAiModel.Text = "gemini-2.5-flash"; _txtAiEndpoint.Text = ""; }
            else if (idx == 1) { _txtAiModel.Text = "gpt-4o-mini"; _txtAiEndpoint.Text = ""; }
            else if (idx == 2) { _txtAiModel.Text = "llama3.2"; _txtAiEndpoint.Text = "http://localhost:11434/api/chat"; }
        }

        private void SaveAiSettingsFromUi()
        {
            _settings.AiProvider = _cmbAiProvider.SelectedIndex == 1 ? "OpenAI" : (_cmbAiProvider.SelectedIndex == 2 ? "Ollama" : "Gemini");
            _settings.AiModel = (_txtAiModel.Text ?? "").Trim();
            _settings.AiCustomEndpoint = (_txtAiEndpoint.Text ?? "").Trim();
            _settings.Save();
            AiAssistantEngine.SaveApiKey(_txtAiKey.Text);
            _lblAiStatus.Text = "✓ KI-Einstellungen lokal gespeichert (" + _settings.AiProvider + ")";
            _lblAiStatus.ForeColor = Theme.AccentGreen;
            ShowToast("✓ Gespeichert", "KI-Verbindung (" + _settings.AiProvider + ") lokal gesichert.", Theme.AccentGreen);
        }

        private string BuildLivePcSnapshotForAi()
        {
            StringBuilder sb = new StringBuilder();
            int cpuPct = _cpuMon.GetCpuPercent();
            NativeMethods.MEMORYSTATUSEX mem = NativeMethods.GetMemoryInfo();
            double usedGB = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            double totGB = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);

            sb.AppendLine("Gerät: " + HardwareInfo.GetPowerStatusText());
            sb.AppendLine("CPU: " + _hw.CpuName + " (Auslastung: " + cpuPct + "%)");
            sb.AppendLine(string.Format("GPU: {0} ({1} GB VRAM)", _hw.GpuName, _hw.GpuVramGB));
            sb.AppendLine(string.Format("RAM: {0:F1} / {1:F0} GB ({2}% belegt)", usedGB, totGB, mem.dwMemoryLoad));
            sb.AppendLine(string.Format("Monitor: {0}x{1} @ {2} Hz", _hw.ScreenWidth, _hw.ScreenHeight, _hw.RefreshRateHz));

            double gpuTemp = HardwareSensorProbe.ReadGpuTempFast(_hw.GpuName);
            if (gpuTemp > 15 && gpuTemp < 125) sb.AppendLine(string.Format("GPU-Temperatur: {0:F0} °C", gpuTemp));

            int totalProcs; HashSet<uint> openPids;
            List<ProcessSummary> apps = _engine.GetRunningUserApps(_settings, out totalProcs, out openPids);
            sb.AppendLine("Windows-Prozesse gesamt: " + totalProcs);
            sb.AppendLine("Top laufende Apps/Prozesse:");
            int shown = 0;
            foreach (ProcessSummary a in apps.OrderByDescending(x => x.RamKB))
            {
                if (shown >= 12) break;
                sb.AppendLine(string.Format("  - {0} ({1}): {2} Proz., {3:F0} MB, Status={4}", a.DisplayName, a.Name, a.Count, a.RamKB / 1024.0, a.Status));
                shown++;
            }

            if (_lastAudit != null)
            {
                sb.AppendLine("Mainboard/BIOS: " + _lastAudit.BoardManufacturer + " " + _lastAudit.BoardProduct + " | BIOS " + _lastAudit.BiosVersion);
                sb.AppendLine("Hardware-Check: " + _lastAudit.XmpStatusLabel + " | " + _lastAudit.RebarStatusLabel + " | VBS=" + (_lastAudit.VbsActive ? "AN" : "AUS"));
                if (!string.IsNullOrEmpty(_lastAudit.PendingWinUpdatesSummary)) sb.AppendLine(_lastAudit.PendingWinUpdatesSummary);
            }
            return sb.ToString();
        }

        private void SendAiQuestionAction()
        {
            string question = (_txtAiInput.Text ?? "").Trim();
            if (question.Length == 0) { ShowToast("Frage eingeben", "Tippe unten eine Frage ein oder klicke eine Schnellfrage an.", Theme.AccentAmber); return; }

            SaveAiSettingsFromUi();
            string prov = _settings.AiProvider;
            string mdl = _settings.AiModel;
            string key = AiAssistantEngine.LoadApiKey();
            string ep = _settings.AiCustomEndpoint;

            if (prov != "Ollama" && string.IsNullOrEmpty(key) && string.IsNullOrEmpty(ep))
            {
                ShowToast("Kein API-Key eingetragen", "Nutze rechts „🌐 Gemini Web“ (kostenlos ohne Key) oder trage oben deinen API-Key ein.", Theme.AccentAmber);
                return;
            }

            _txtAiInput.Clear();
            _btnAiSend.Enabled = false;
            _pnlAiActions.Controls.Clear();
            _lblAiStatus.Text = "Sammle Live-PC-Daten & frage " + prov + "...";
            _lblAiStatus.ForeColor = Theme.AccentCyan;
            _txtAiChatLog.AppendText("\r\n\r\n──────────────────────────────\r\nDU: " + question + "\r\n");

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string snapshot = BuildLivePcSnapshotForAi();
                AiChatResponse res = AiAssistantEngine.SendChatQuery(prov, mdl, key, ep, snapshot, question);
                if (IsDisposed) return;

                BeginInvoke(new MethodInvoker(delegate()
                {
                    _btnAiSend.Enabled = true;
                    if (!res.Success)
                    {
                        _lblAiStatus.Text = "⚠ " + res.ErrorMessage;
                        _lblAiStatus.ForeColor = Theme.AccentAmber;
                        _txtAiChatLog.AppendText("\r\n⚠ FEHLER: " + res.ErrorMessage + "\r\n");
                        return;
                    }

                    _lblAiStatus.Text = "✓ Antwort von " + prov + " (" + mdl + ") erhalten";
                    _lblAiStatus.ForeColor = Theme.AccentGreen;
                    _txtAiChatLog.AppendText("\r\nKI (" + prov + "):\r\n" + res.ReplyText + "\r\n");
                    _txtAiChatLog.SelectionStart = _txtAiChatLog.TextLength;
                    _txtAiChatLog.ScrollToCaret();

                    // Populate clickable 1-click safe action buttons!
                    _pnlAiActions.Controls.Clear();
                    foreach (AiSuggestedAction act in res.Actions)
                    {
                        AiSuggestedAction localAct = act;
                        ModernButton ab = new ModernButton
                        {
                            Text = localAct.Label,
                            Size = new Size(Math.Max(150, TextRenderer.MeasureText(localAct.Label, Theme.FontBold75).Width + 24), 28),
                            FillColor = Theme.AccentGreen, HoverColor = Color.FromArgb(34, 211, 153),
                            Font = Theme.FontBold75, Margin = new Padding(3, 2, 6, 2)
                        };
                        ab.Click += delegate(object s2, EventArgs e2) { ExecuteAiSuggestedAction(localAct); ab.Enabled = false; ab.Text = "✓ Ausgeführt"; };
                        _pnlAiActions.Controls.Add(ab);
                    }
                }));
            });
        }

        private void ExecuteAiSuggestedAction(AiSuggestedAction act)
        {
            if (act == null) return;
            AddLog("KI-Aktion vom Nutzer bestätigt: " + act.Code + (string.IsNullOrEmpty(act.Parameter) ? "" : (" (" + act.Parameter + ")")));
            if (act.Code == "CLEAN_BG") CleanBackgroundApps(false);
            else if (act.Code == "RAM_BOOST") RunRamBoost();
            else if (act.Code == "GAMING_TURBO") RunGamingTurbo();
            else if (act.Code == "POWER_BALANCED") SetPowerPlan("381b4222-f694-41f0-9685-ff5bb260df2e", "Ausbalanciert");
            else if (act.Code == "CLEAN_TEMP") CleanTempFiles();
            else if (act.Code == "CLEAN_SHADERS") CleanShaderCache();
            else if (act.Code == "FLUSH_DNS") FlushDnsCache();
            else if (act.Code == "CHECK_DRIVERS") { SelectPage(4); RunSystemAuditAsync(); }
            else if (act.Code == "KILL_APP" && !string.IsNullOrEmpty(act.Parameter))
            {
                string target = act.Parameter;
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    long kb; int cnt; int rem;
                    _engine.ExecuteVerifiedKill(target, null, new HashSet<uint>(), out kb, out cnt, out rem);
                    if (!IsDisposed)
                        BeginInvoke(new MethodInvoker(delegate() { ShowToast("KI-Aktion: " + target, cnt > 0 ? string.Format("{0} Prozess(e) beendet (~{1:F1} MB frei)", cnt, kb / 1024.0) : "Kein laufender Prozess gefunden.", Theme.AccentGreen); }));
                });
            }
        }

        private void OpenInWebAiAction()
        {
            string question = (_txtAiInput.Text ?? "").Trim();
            if (question.Length == 0) question = "Analysiere meine Live-PC-Daten und sag mir, was ich für mehr Leistung / Stabilität optimieren kann.";

            _lblAiStatus.Text = "Erstelle Live-PC-Snapshot für Gemini Web...";
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string snap = BuildLivePcSnapshotForAi();
                string prompt = "Hier sind die Live-Daten aus meinem TrueClose-Tool:\r\n\r\n" + snap + "\r\nMeine Frage: " + question;
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        try { Clipboard.SetText(prompt); } catch { }
                        string webUrl = (_cmbAiProvider.SelectedIndex == 1) ? "https://chatgpt.com/" : "https://gemini.google.com/app";
                        try { Process.Start(new ProcessStartInfo(webUrl) { UseShellExecute = true }); } catch { }
                        _lblAiStatus.Text = "✓ Live-PC-Daten + Frage kopiert — im Browser einfach Strg+V drücken!";
                        _lblAiStatus.ForeColor = Theme.AccentGreen;
                        ShowToast("✓ Bereit für Gemini / ChatGPT", "Live-PC-Daten kopiert — einfach Strg+V im Browser einfügen!", Theme.AccentBlue);
                    }));
                }
            });
        }


        private void BuildWhitelistPage(Panel p)
        {
            AddPageHeader(p, "Schutzliste (Ausnahmen)", "Diese Apps werden vom Dauer-Wächter, Auto-X und Hintergrund-Leeren niemals beendet");
            RoundedCard card = new RoundedCard { Location = new Point(24, 76), Size = new Size(p.Width - 48, p.Height - 96), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(card);

            _txtWhitelistAdd = new TextBox { Location = new Point(16, 18), Size = new Size(card.Width - 180, 28), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg95 };
            card.Controls.Add(_txtWhitelistAdd);

            ModernButton btnAdd = CreateAnchoredBtn("Hinzufügen", card.Width - 154, 16, 138, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Right);
            btnAdd.Height = 30; btnAdd.Click += delegate(object s, EventArgs e) { AddWhitelistEntry(_txtWhitelistAdd.Text); _txtWhitelistAdd.Clear(); }; card.Controls.Add(btnAdd);

            card.Controls.Add(new Label { Text = "Schnell schützen:", ForeColor = Theme.TextSecondary, Font = Theme.FontReg85, Location = new Point(16, 58), Size = new Size(118, 22) });
            string[] presets = new string[] { "Discord", "obs64", "Spotify", "Steam", "brave" };
            for (int i = 0; i < presets.Length; i++)
            {
                string pn = presets[i];
                ModernButton pb = new ModernButton { Text = "+ " + pn, Location = new Point(136 + i * 102, 54), Size = new Size(94, 26), FillColor = Color.FromArgb(35, 43, 58), HoverColor = Color.FromArgb(52, 64, 86), Font = Theme.FontBold75 };
                pb.Click += delegate(object s, EventArgs e) { AddWhitelistEntry(pn); }; card.Controls.Add(pb);
            }

            _listWhitelist = new ListBox { Location = new Point(16, 94), Size = new Size(card.Width - 32, card.Height - 156), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontMono95 };
            card.Controls.Add(_listWhitelist);

            ModernButton btnRem = CreateAnchoredBtn("Ausgewählte entfernen", 16, card.Height - 48, 195, Theme.AccentRed, AnchorStyles.Bottom | AnchorStyles.Left);
            btnRem.Click += delegate(object s, EventArgs e) { if (_listWhitelist.SelectedItem != null) { _settings.Whitelist.Remove(_listWhitelist.SelectedItem.ToString()); _settings.Save(); RefreshWhitelistUI(); } };
            card.Controls.Add(btnRem);
        }

        private void BuildLogPage(Panel p)
        {
            AddPageHeader(p, "Aktivitätsverlauf", "Verifiziertes Protokoll aller beendeten Apps, Rest-Prüfungen & Optimierungen");
            RoundedCard card = new RoundedCard { Location = new Point(24, 76), Size = new Size(p.Width - 48, p.Height - 96), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right };
            p.Controls.Add(card);

            _listLog = new ListBox { Location = new Point(16, 16), Size = new Size(card.Width - 32, card.Height - 78), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None, Font = Theme.FontMono95 };
            card.Controls.Add(_listLog);

            ModernButton btnClear = CreateAnchoredBtn("Verlauf leeren", 16, card.Height - 48, 155, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnClear.Click += delegate(object s, EventArgs e) { _listLog.Items.Clear(); }; card.Controls.Add(btnClear);
        }


        private void OnBellClicked()
        {
            if (_lastUpdateResult != null && _lastUpdateResult.Success && _lastUpdateResult.UpdateAvailable)
            {
                ShowUpdatePromptDialog();
            }
            else
            {
                SelectPage(11);
                RunUpdateCheckAsync(false);
            }
        }

        private void ShowUpdatePromptDialog()
        {
            if (_lastUpdateResult == null || !_lastUpdateResult.Success || !_lastUpdateResult.UpdateAvailable) return;
            using (UpdateDialogForm dlg = new UpdateDialogForm(AppInfo.CurrentVersion, _lastUpdateResult.LatestVersion, _lastUpdateResult.Changelog))
            {
                dlg.Shown += delegate(object s, EventArgs e) { try { dlg.Activate(); dlg.BringToFront(); } catch { } };
                if (Visible) dlg.ShowDialog(this);
                else dlg.ShowDialog();

                if (dlg.UpdateNowChosen)
                {
                    RestoreMainWindow();
                    SelectPage(11);
                    StartApplyUpdateAsync();
                }
            }
        }

        private void ExportDiagnosticsNow()
        {
            if (_games.Count == 0) _games = GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
            string outPath = DiagnosticsManager.ExportFullReport(_hw, _games, _lastAudit);
            AddLog("Diagnose-Bericht gespeichert: " + outPath);
            ShowToast("✓ Diagnose-Datei gespeichert", "Liegt auf deinem Desktop: TrueClose_Diagnose.txt", Theme.AccentCyan);
            try { Process.Start("explorer.exe", "/select,\"" + outPath + "\""); } catch { }
        }

        private void ReportBugOnGitHubAction()
        {
            if (_games.Count == 0) _games = GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
            string outPath = DiagnosticsManager.ExportFullReport(_hw, _games, _lastAudit);
            string summary = string.Format(
                "### Problem / Bug-Beschreibung\n(Hier kurz beschreiben, was nicht funktioniert hat)\n\n### System-Daten (TrueClose v{0})\n- CPU: {1}\n- GPU: {2} ({3} GB)\n- RAM: {4} GB\n- Monitor: {5}x{6} @ {7} Hz\n\n*(Tipp: Ziehe die Datei `TrueClose_Diagnose.txt` von deinem Desktop einfach per Drag & Drop hier ins Textfeld!)*",
                AppInfo.CurrentVersion, _hw.CpuName, _hw.GpuName, _hw.GpuVramGB, _hw.RamGB, _hw.ScreenWidth, _hw.ScreenHeight, _hw.RefreshRateHz
            );
            try { Clipboard.SetText(summary); } catch { }
            string slug = AutoUpdater.ResolveEffectiveRepo(_settings.UpdateRepo);
            string url = string.Format("https://github.com/{0}/issues/new?title={1}&body={2}",
                slug, Uri.EscapeDataString("Bug-Report TrueClose v" + AppInfo.CurrentVersion), Uri.EscapeDataString(summary));
            try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); } catch { }
            try { Process.Start("explorer.exe", "/select,\"" + outPath + "\""); } catch { }
            ShowToast("✓ Bug-Report vorbereitet", "GitHub Issues geöffnet & Diagnose-Datei markiert — einfach reinziehen!", Theme.AccentBlue);
        }

        // --- PAGE: TREIBER & HARDWARE-CHECK (2-Button-System: Direkt-Link + Suche + Info [?]) ---
        private void BuildDriversXmpPage(Panel p)
        {
            VerticalScrollPanel scroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(scroll);

            AddPageHeader(scroll, "Treiber & Updates", "Direkt-Link zur Herstellerseite + 1-Klick Browser-Suche pro Treiber, XMP/ReBAR-Status & Windows/Store Updates");

            RoundedCard infoCard = new RoundedCard { Location = new Point(0, 64), Size = new Size(780, 148), AccentTopColor = Theme.AccentCyan };
            scroll.Controls.Add(infoCard);

            infoCard.Controls.Add(new Label { Text = "System, Mainboard & Hardware-Status", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(460, 20), UseMnemonic = false });

            ModernButton btnHwExplain = new ModernButton { Text = "? Was heißt XMP / ReBAR / VBS?", Size = new Size(210, 24), Location = new Point(554, 10), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(34, 44, 66), HoverColor = Theme.AccentBlue, CornerRadius = 7, Font = Theme.FontBold75 };
            btnHwExplain.Click += delegate(object s, EventArgs e)
            {
                string exp =
                    "• XMP / DOCP / EXPO (RAM-Takt):\n  Lässt deinen Arbeitsspeicher mit seinem vollen gekauften Takt laufen (z. B. 3600 MT/s statt 2133 MT/s). Sollte immer AN sein.\n\n" +
                    "• Resizable BAR / AMD SAM (Smart Access Memory):\n  Erlaubt der CPU direkten Zugriff auf den gesamten GPU-Videospeicher (VRAM) statt nur 256-MB-Häppchen. Bringt je nach Spiel +3 bis +12 % mehr FPS. Prüfe es bei AMD unter Adrenalin → Leistung → Tuning.\n\n" +
                    "• VBS / Kernisolierung (Speicher-Integrität):\n  Windows-Sicherheits-Virtualisierung. Wenn VBS AUS ist, hast du oft +5 bis +10 % mehr CPU-FPS in Shootern & Sim-Racing.";
                using (StressResultDialog dlg = new StressResultDialog("Hardware-Begriffe einfach erklärt", "ℹ  XMP, Resizable BAR / SAM & VBS", Theme.AccentCyan, "Kurze Erklärung der wichtigsten BIOS- & Windows-Leistungsfunktionen:", exp))
                    dlg.ShowDialog(this);
            };
            infoCard.Controls.Add(btnHwExplain);

            _lblXmpSummary = new Label
            {
                Text = "Scanne Mainboard, BIOS, XMP, Resizable BAR und Treiber...",
                Font = Theme.FontBold9, ForeColor = Theme.TextPrimary,
                Location = new Point(16, 36), Size = new Size(746, 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false
            };
            infoCard.Controls.Add(_lblXmpSummary);

            _lblHealthBar = new Label
            {
                Text = "Prüfe XMP/EXPO, Resizable BAR / SAM & Monitor-Hz...",
                Font = Theme.FontBold85, ForeColor = Theme.AccentGreen,
                BackColor = Theme.InputBg, Padding = new Padding(10, 0, 10, 0), TextAlign = ContentAlignment.MiddleLeft,
                Location = new Point(16, 62), Size = new Size(746, 30),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false
            };
            infoCard.Controls.Add(_lblHealthBar);

            ModernButton btnWinUpd = CreateAnchoredBtn("Windows Update öffnen", 16, 102, 188, Theme.AccentGreen, AnchorStyles.Top | AnchorStyles.Left);
            btnWinUpd.Height = 32;
            btnWinUpd.Click += delegate(object s, EventArgs e) { try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); } catch { } };
            infoCard.Controls.Add(btnWinUpd);

            ModernButton btnMsStore = CreateAnchoredBtn("Microsoft Store Updates", 214, 102, 204, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Left);
            btnMsStore.Height = 32;
            btnMsStore.Click += delegate(object s, EventArgs e) { try { Process.Start(new ProcessStartInfo("ms-windows-store://downloadsandupdates") { UseShellExecute = true }); } catch { } };
            infoCard.Controls.Add(btnMsStore);

            _lblXmpDetail = new Label
            {
                Text = "Tipp: „↓ Direkt“ öffnet die Herstellerseite, „🔍 Suche“ sucht exakt nach deinem Modell im Browser.",
                Font = Theme.FontReg8, ForeColor = Theme.TextSecondary,
                Location = new Point(430, 102), Size = new Size(334, 34),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false
            };
            infoCard.Controls.Add(_lblXmpDetail);

            RoundedCard drvCard = new RoundedCard { Location = new Point(0, 226), Size = new Size(780, 366), AccentTopColor = Theme.AccentBlue };
            scroll.Controls.Add(drvCard);

            drvCard.Controls.Add(new Label { Text = "Installierte Treiber & BIOS — Direkt-Link ODER Browser-Suche pro Zeile", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(740, 20), UseMnemonic = false });
            drvCard.Controls.Add(new Label { Text = "Funktioniert universell für jedes Mainboard (Gigabyte, MSI, ASUS, ASRock, OEM) sowie AMD, NVIDIA & Intel.", Font = Theme.FontReg8, ForeColor = Theme.TextSecondary, Location = new Point(16, 32), Size = new Size(740, 16), UseMnemonic = false });

            _listDrivers = new ListBox
            {
                Location = new Point(16, 54), Size = new Size(748, 248),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 48
            };
            _listDrivers.DrawItem += DrawDriverRow;
            _listDrivers.DoubleClick += delegate(object s, EventArgs e) { OpenDriverDownloadAtIndex(_listDrivers.SelectedIndex, false); };
            _listDrivers.MouseClick += delegate(object s, MouseEventArgs e)
            {
                int idx = _listDrivers.IndexFromPoint(e.Location);
                if (idx >= 0 && _lastAudit != null && idx < _lastAudit.Drivers.Count)
                {
                    Rectangle r = _listDrivers.GetItemRectangle(idx);
                    int searchLeft = r.Right - 82;
                    int directLeft = searchLeft - 84;
                    if (e.X >= searchLeft) { _listDrivers.SelectedIndex = idx; OpenDriverDownloadAtIndex(idx, true); }
                    else if (e.X >= directLeft) { _listDrivers.SelectedIndex = idx; OpenDriverDownloadAtIndex(idx, false); }
                }
            };
            _listDrivers.MouseMove += delegate(object s, MouseEventArgs e)
            {
                int idx = _listDrivers.IndexFromPoint(e.Location);
                bool overBtn = false;
                if (idx >= 0 && _lastAudit != null && idx < _lastAudit.Drivers.Count)
                {
                    Rectangle r = _listDrivers.GetItemRectangle(idx);
                    if (e.X >= r.Right - 166) overBtn = true;
                }
                _listDrivers.Cursor = overBtn ? Cursors.Hand : Cursors.Default;
            };
            drvCard.Controls.Add(_listDrivers);

            _btnAuditRefresh = CreateAnchoredBtn("Neu scannen", 16, 314, 118, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Left);
            _btnAuditRefresh.Click += delegate(object s, EventArgs e) { RunSystemAuditAsync(); };
            drvCard.Controls.Add(_btnAuditRefresh);

            _btnDriverDownload = CreateAnchoredBtn("↓ Direkt-Seite", 142, 314, 138, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Left);
            _btnDriverDownload.Click += delegate(object s, EventArgs e) { OpenDriverDownloadAtIndex(_listDrivers.SelectedIndex, false); };
            drvCard.Controls.Add(_btnDriverDownload);

            ModernButton btnDrvSearch = CreateAnchoredBtn("🔍 Suche", 288, 314, 110, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Left);
            btnDrvSearch.Click += delegate(object s, EventArgs e) { OpenDriverDownloadAtIndex(_listDrivers.SelectedIndex, true); };
            drvCard.Controls.Add(btnDrvSearch);

            ModernButton btnMarkCurrent = CreateAnchoredBtn("✓ Als aktuell markieren", 406, 314, 196, Theme.AccentGreen, AnchorStyles.Top | AnchorStyles.Left);
            btnMarkCurrent.Click += delegate(object s, EventArgs e) { ToggleSelectedDriverConfirmed(); };
            drvCard.Controls.Add(btnMarkCurrent);

            Action layoutDrv = delegate()
            {
                int w = scroll.ContentWidth;
                scroll.SuspendLayout();
                foreach (Control c in scroll.Controls) if (c is Label) c.Width = Math.Max(200, w - c.Left);
                scroll.PlaceAt(infoCard, 0, 64); infoCard.Width = w;
                scroll.PlaceAt(drvCard, 0, 226); drvCard.Width = w;
                scroll.ResumeLayout(true);
                scroll.SuppressHorizontalScroll();
            };
            scroll.Resize += delegate(object s, EventArgs e) { layoutDrv(); };
            layoutDrv();
        }

        private void DrawDriverRow(object sender, DrawItemEventArgs e)
        {
            if (_lastAudit == null || e.Index < 0 || e.Index >= _lastAudit.Drivers.Count) return;
            DriverInfoItem d = _lastAudit.Drivers[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;

            using (SolidBrush br = new SolidBrush(sel ? Color.FromArgb(34, 48, 72) : ((e.Index % 2 == 0) ? Theme.InputBg : Color.FromArgb(18, 23, 33))))
                g.FillRectangle(br, e.Bounds);

            // Button 2 (rightmost): "🔍 Suche"
            int sBtnW = 74;
            Rectangle searchR = new Rectangle(e.Bounds.X + e.Bounds.Width - sBtnW - 6, e.Bounds.Y + 11, sBtnW, 26);
            using (GraphicsPath sp = Theme.CreateRoundedRect(searchR, 6))
            using (SolidBrush sb = new SolidBrush(Color.FromArgb(42, 52, 72)))
                g.FillPath(sb, sp);
            TextRenderer.DrawText(g, "🔍 Suche", Theme.FontBold75, searchR, Theme.TextPrimary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            // Button 1: "↓ Direkt"
            int dBtnW = 78;
            Rectangle directR = new Rectangle(searchR.Left - dBtnW - 6, e.Bounds.Y + 11, dBtnW, 26);
            using (GraphicsPath dp = Theme.CreateRoundedRect(directR, 6))
            using (SolidBrush db = new SolidBrush(Theme.AccentBlue))
                g.FillPath(db, dp);
            TextRenderer.DrawText(g, "↓ Direkt", Theme.FontBold75, directR, Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            // Status pill
            int badgeW = 128;
            Rectangle badgeR = new Rectangle(directR.Left - badgeW - 8, e.Bounds.Y + 12, badgeW, 24);
            using (GraphicsPath bp = Theme.CreateRoundedRect(badgeR, 6))
            using (SolidBrush bb = new SolidBrush(Color.FromArgb(34, d.StatusColor.R, d.StatusColor.G, d.StatusColor.B)))
                g.FillPath(bb, bp);
            TextRenderer.DrawText(g, d.StatusText, Theme.FontBold75, badgeR, d.StatusColor, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            string iconKind = d.Category.Contains("BIOS") ? "bios" : (d.Category.Contains("GPU") ? "gpu" : (d.Category.Contains("Chipsatz") ? "chipset" : (d.Category.Contains("Audio") ? "audio" : "net")));
            Color iconCol = d.Category.Contains("BIOS") ? Theme.AccentCyan : (d.Category.Contains("GPU") ? Theme.AccentPurple : (d.Category.Contains("Chipsatz") ? Theme.AccentBlue : (d.Category.Contains("Audio") ? Theme.AccentGreen : Theme.AccentAmber)));
            MiniIcons.DrawBadge(g, new Rectangle(e.Bounds.X + 10, e.Bounds.Y + 9, 30, 30), iconKind, iconCol);

            int leftW = Math.Max(100, badgeR.Left - (e.Bounds.X + 54));
            TextRenderer.DrawText(g, d.Category + "  —  " + d.DeviceName, Theme.FontBold9, new Rectangle(e.Bounds.X + 48, e.Bounds.Y + 6, leftW, 18), Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, "Version: " + d.Version + "   •   Datum: " + d.DateStr, Theme.FontReg85, new Rectangle(e.Bounds.X + 48, e.Bounds.Y + 25, leftW, 16), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void RunSystemAuditAsync()
        {
            if (_btnAuditRefresh != null) _btnAuditRefresh.Enabled = false;
            if (_lblXmpSummary != null) _lblXmpSummary.Text = "Scanne Mainboard, BIOS und installierte Treiber...";

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                SystemAuditResult res = SystemAuditEngine.RunFullAudit(_hw);
                if (IsDisposed) return;
                BeginInvoke(new MethodInvoker(delegate()
                {
                    _lastAudit = res;
                    string revText = (!string.IsNullOrEmpty(res.BoardRevision) && !res.BoardRevision.Equals("x.x", StringComparison.OrdinalIgnoreCase) && !res.BoardRevision.Equals("Default string", StringComparison.OrdinalIgnoreCase))
                        ? (" (Rev " + res.BoardRevision + ")") : "";
                    _lblXmpSummary.Text = string.Format("Mainboard: {0} {1}{2}   •   BIOS: {3}", res.BoardManufacturer, res.BoardProduct, revText, res.BiosVersion);
                    _lblHealthBar.Text = string.Format("{0}   •   {1}   •   Monitor: {2} Hz {3}   •   {4}",
                        res.XmpStatusLabel,
                        res.RebarStatusLabel,
                        res.CurrentMonitorHz,
                        res.MaxMonitorHz > res.CurrentMonitorHz ? ("(Max " + res.MaxMonitorHz + " Hz!)") : "✓",
                        res.VbsActive ? "⚠ VBS AN" : "✓ VBS AUS"
                    );
                    ApplyConfirmedDriverStates(res);
                    _listDrivers.BeginUpdate();
                    _listDrivers.Items.Clear();
                    foreach (DriverInfoItem d in res.Drivers) _listDrivers.Items.Add(d.Category);
                    _listDrivers.EndUpdate();
                    if (_listDrivers.Items.Count > 0) _listDrivers.SelectedIndex = 0;
                    if (_btnAuditRefresh != null) _btnAuditRefresh.Enabled = true;
                    if (!string.IsNullOrEmpty(res.PendingWinUpdatesSummary)) { _lblXmpDetail.Text = res.PendingWinUpdatesSummary; _lblXmpDetail.ForeColor = res.PendingWinDriverUpdates > 0 ? Theme.AccentAmber : Theme.AccentGreen; }
                    AddLog("Treiber-Check abgeschlossen: " + res.BoardProduct + " | BIOS " + res.BiosVersion);
                }));
            });
        }

        private void ApplyConfirmedDriverStates(SystemAuditResult audit)
        {
            if (audit == null || audit.Drivers == null) return;
            foreach (DriverInfoItem d in audit.Drivers)
            {
                if (_settings.ConfirmedDrivers != null && _settings.ConfirmedDrivers.Contains(d.Fingerprint))
                {
                    d.StatusText = "✓ Bestätigt aktuell";
                    d.StatusColor = Theme.AccentGreen;
                }
                else
                {
                    d.StatusText = d.OriginalStatusText ?? d.StatusText;
                    d.StatusColor = d.OriginalStatusColor;
                }
            }
        }

        private void ToggleSelectedDriverConfirmed()
        {
            if (_lastAudit == null) return;
            int idx = _listDrivers.SelectedIndex;
            if (idx < 0 || idx >= _lastAudit.Drivers.Count) return;
            DriverInfoItem d = _lastAudit.Drivers[idx];
            string fp = d.Fingerprint;

            if (_settings.ConfirmedDrivers.Contains(fp))
            {
                _settings.ConfirmedDrivers.Remove(fp);
                _settings.Save();
                ApplyConfirmedDriverStates(_lastAudit);
                _listDrivers.Invalidate();
                ShowToast("Markierung entfernt", d.Category + " wird wieder nach Datum bewertet.", Theme.AccentCyan);
            }
            else
            {
                _settings.ConfirmedDrivers.Add(fp);
                _settings.Save();
                ApplyConfirmedDriverStates(_lastAudit);
                _listDrivers.Invalidate();
                ShowToast("✓ Als aktuell gespeichert", d.Category + " (v" + d.Version + ") bleibt grün bis zum nächsten Update.", Theme.AccentGreen);
            }
        }

        private void OpenDriverDownloadAtIndex(int idx, bool useSearch)
        {
            if (_lastAudit == null || idx < 0 || idx >= _lastAudit.Drivers.Count) return;
            DriverInfoItem item = _lastAudit.Drivers[idx];
            if (useSearch)
            {
                string searchUrl = SystemAuditEngine.BuildDriverSearchUrl(item, _lastAudit);
                try { Process.Start(new ProcessStartInfo(searchUrl) { UseShellExecute = true }); } catch { }
                return;
            }

            ShowToast("Öffne Direkt-Seite...", "Prüfe offiziellen Link für " + item.Category + "...", Theme.AccentCyan);
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string finalUrl = SystemAuditEngine.ResolveVerifiedDownloadUrl(item, _lastAudit);
                if (!string.IsNullOrEmpty(finalUrl))
                {
                    try { Process.Start(new ProcessStartInfo(finalUrl) { UseShellExecute = true }); }
                    catch { }
                }
            });
        }

        // --- PAGE: STRESSTEST (CPU, GPU & SSD/HDD MIT LIVE- & PEAK-TEMPERATUR!) ---
        private void BuildStressTestPage(Panel p)
        {
            VerticalScrollPanel scroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(scroll);

            AddPageHeader(scroll, "Hardware-Stresstest & Temperatur-Check", "Prüft CPU, Grafikkarte & SSD/HDD unter Vollast inklusive Live- & Peak-Temperatur sowie Ergebnis-Fenster");

            RoundedCard cpuCard = new RoundedCard { Location = new Point(0, 64), Size = new Size(780, 166), AccentTopColor = Theme.AccentRed };
            scroll.Controls.Add(cpuCard);
            cpuCard.Controls.Add(new MiniIconBox("cpu", Theme.AccentRed, 22) { Location = new Point(16, 12) });
            cpuCard.Controls.Add(new Label { Text = "CPU All-Core Stresstest (" + Environment.ProcessorCount + " Threads + Temperatur & Auswertung)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(44, 14), Size = new Size(696, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

            _lblCpuStressStats = new Label { Text = "Bereit — lastet alle " + Environment.ProcessorCount + " Threads aus, misst Stabilität & Temperatur und öffnet das Ergebnis-Fenster.", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(16, 40), Size = new Size(746, 36), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            cpuCard.Controls.Add(_lblCpuStressStats);

            _barCpuStress = new ModernProgressBar { Location = new Point(16, 82), Size = new Size(746, 10), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BarColor = Theme.AccentRed };
            cpuCard.Controls.Add(_barCpuStress);

            cpuCard.Controls.Add(new Label { Text = "Dauer:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 112), Size = new Size(52, 24), UseMnemonic = false });
            _cmbStressDuration = new ComboBox { Location = new Point(72, 108), Size = new Size(138, 28), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbStressDuration.Items.AddRange(new object[] { "30 Sekunden", "60 Sekunden", "3 Minuten", "Endlos (Manuell)" });
            _cmbStressDuration.SelectedIndex = 0;
            cpuCard.Controls.Add(_cmbStressDuration);

            _btnCpuStressToggle = CreateAnchoredBtn("▶ CPU-Stresstest starten", 224, 104, 214, Theme.AccentRed, AnchorStyles.Top | AnchorStyles.Left);
            _btnCpuStressToggle.Click += delegate(object s, EventArgs e) { ToggleCpuStressTest(); };
            cpuCard.Controls.Add(_btnCpuStressToggle);

            RoundedCard gpuCard = new RoundedCard { Location = new Point(0, 244), Size = new Size(780, 166), AccentTopColor = Theme.AccentPurple };
            scroll.Controls.Add(gpuCard);
            gpuCard.Controls.Add(new MiniIconBox("gpu", Theme.AccentPurple, 22) { Location = new Point(16, 12) });
            gpuCard.Controls.Add(new Label { Text = "GPU-Stresstest — " + _hw.GpuName + " (30s Vollast + Live-Temperatur & Auswertung)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(44, 14), Size = new Size(712, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

            _lblGpuStressStats = new Label { Text = "Startet 30s Extrem-Last, misst GPU-Auslastung & Live-/Peak-Temperatur (°C) und zeigt danach ein klares Leistungs-Urteil!", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(16, 40), Size = new Size(746, 36), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            gpuCard.Controls.Add(_lblGpuStressStats);

            _barGpuStress = new ModernProgressBar { Location = new Point(16, 82), Size = new Size(746, 10), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BarColor = Theme.AccentPurple };
            gpuCard.Controls.Add(_barGpuStress);

            _btnGpuStressToggle = CreateAnchoredBtn("⚡ 30s GPU-Stresstest & Auswertung", 16, 106, 272, Theme.AccentPurple, AnchorStyles.Top | AnchorStyles.Left);
            _btnGpuStressToggle.Click += delegate(object s, EventArgs e) { ToggleGpuStressTest(); };
            gpuCard.Controls.Add(_btnGpuStressToggle);

            RoundedCard diskCard = new RoundedCard { Location = new Point(0, 424), Size = new Size(780, 174), AccentTopColor = Theme.AccentCyan };
            scroll.Controls.Add(diskCard);
            diskCard.Controls.Add(new MiniIconBox("ssd", Theme.AccentCyan, 22) { Location = new Point(16, 12) });
            diskCard.Controls.Add(new Label { Text = "SSD / HDD Geschwindigkeits- & Stresstest (Sequenziell Schreiben / Lesen + 4K IOPS)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(44, 14), Size = new Size(696, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

            _cmbDiskStressDrive = new ComboBox { Location = new Point(16, 44), Size = new Size(220, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            diskCard.Controls.Add(_cmbDiskStressDrive);

            _cmbDiskStressSize = new ComboBox { Location = new Point(246, 44), Size = new Size(134, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbDiskStressSize.Items.AddRange(new object[] { "256 MB (Schnell)", "512 MB (Standard)", "1024 MB (Intensiv)" });
            _cmbDiskStressSize.SelectedIndex = 1;
            diskCard.Controls.Add(_cmbDiskStressSize);

            _btnDiskStressRun = CreateAnchoredBtn("▶ SSD/HDD-Test starten", 392, 40, 204, Theme.AccentCyan, AnchorStyles.Top | AnchorStyles.Left);
            _btnDiskStressRun.Height = 32;
            _btnDiskStressRun.Click += delegate(object s, EventArgs e) { RunDiskBenchmarkAsync(); };
            diskCard.Controls.Add(_btnDiskStressRun);

            _barDiskStress = new ModernProgressBar { Location = new Point(16, 84), Size = new Size(746, 9), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BarColor = Theme.AccentCyan };
            diskCard.Controls.Add(_barDiskStress);

            _lblDiskStressResult = new Label { Text = "Testdatei wird im gewählten Laufwerk angelegt und direkt nach der Messung automatisch wieder gelöscht.", Font = Theme.FontMono9, ForeColor = Theme.TextSecondary, Location = new Point(16, 102), Size = new Size(746, 56), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            diskCard.Controls.Add(_lblDiskStressResult);

            _stressUiTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _stressUiTimer.Tick += delegate(object s, EventArgs e) { UpdateCpuStressUi(); };

            _gpuStressTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _gpuStressTimer.Tick += delegate(object s, EventArgs e) { UpdateGpuStressUi(); };

            Action layoutStress = delegate()
            {
                int w = scroll.ContentWidth;
                foreach (Control c in scroll.Controls) if (c is Label) c.Width = Math.Max(200, w - c.Left);
                scroll.PlaceAt(cpuCard, 0, 64); cpuCard.Width = w; scroll.PlaceAt(gpuCard, 0, 244); gpuCard.Width = w; scroll.PlaceAt(diskCard, 0, 424); diskCard.Width = w;
                scroll.SuppressHorizontalScroll();
            };
            scroll.Resize += delegate(object s, EventArgs e) { layoutStress(); };
            layoutStress();
        }

        private void RefreshStressDrives()
        {
            if (_cmbDiskStressDrive == null) return;
            _cmbDiskStressDrive.Items.Clear();
            foreach (DriveInfo d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.Fixed && d.IsReady)
                    _cmbDiskStressDrive.Items.Add(string.Format("{0}  ({1} • {2:F0} GB frei)", d.Name.TrimEnd('\\'), string.IsNullOrEmpty(d.VolumeLabel) ? "Datenträger" : d.VolumeLabel, d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0)));
            if (_cmbDiskStressDrive.Items.Count > 0) _cmbDiskStressDrive.SelectedIndex = 0;
        }

        private double _liveCpuTempC = -1;
        private double _liveGpuTempC = -1;

        private void ToggleCpuStressTest()
        {
            if (_cpuStressRunning)
            {
                _cpuStressRunning = false;
                _stressUiTimer.Stop();
                _btnCpuStressToggle.Text = "▶ CPU-Stresstest starten";
                _btnCpuStressToggle.FillColor = Theme.AccentRed;
                _barCpuStress.Value = 0;
                int elapsed = (int)(DateTime.UtcNow - _cpuStressStart).TotalSeconds;
                _lblCpuStressStats.Text = "CPU-Stresstest beendet (" + elapsed + "s). Peak: " + (_cpuPeakOps / 1000000.0).ToString("F1") + " M-Ops/s" + (_cpuPeakTempC > 15 ? ("  •  Max-Temp: " + _cpuPeakTempC.ToString("F1") + " °C") : "");
                _lblCpuStressStats.ForeColor = Theme.AccentGreen;
                AddLog("CPU-Stresstest beendet (Peak: " + (_cpuPeakOps / 1000000.0).ToString("F1") + " M-Ops/s).");

                if (elapsed >= 5 && _cpuOpsHistory != null && _cpuOpsHistory.Count >= 3)
                    ShowCpuStressVerdictAsync(elapsed, new List<long>(_cpuOpsHistory), new List<int>(_cpuLoadHistory), _cpuPeakOps, _cpuPeakTempC);
                return;
            }

            _cpuStressRunning = true;
            _cpuOpsCounter = 0; _cpuPeakOps = 0; _cpuPeakTempC = -1; _liveCpuTempC = -1;
            _cpuOpsHistory = new List<long>(); _cpuLoadHistory = new List<int>();
            _cpuStressStart = DateTime.UtcNow;
            _btnCpuStressToggle.Text = "■ STOPPEN & Auswerten";
            _btnCpuStressToggle.FillColor = Theme.AccentAmber;
            _lblCpuStressStats.ForeColor = Theme.TextPrimary;
            _stressUiTimer.Start();

            int threads = Math.Max(1, Environment.ProcessorCount);
            for (int t = 0; t < threads; t++)
            {
                Thread worker = new Thread(delegate()
                {
                    double acc = 1.0001;
                    while (_cpuStressRunning)
                    {
                        for (int k = 0; k < 50000; k++)
                        {
                            acc = Math.Sqrt(acc * acc + 0.123456) * Math.Sin(acc) + Math.Cos(acc) + 1.0;
                            if (acc > 1e6 || acc < 0.001) acc = 1.0001;
                        }
                        Interlocked.Add(ref _cpuOpsCounter, 50000);
                    }
                });
                worker.IsBackground = true; worker.Priority = ThreadPriority.BelowNormal; worker.Start();
            }
            // Background temp poller (every 3s so it adds zero overhead)
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                while (_cpuStressRunning)
                {
                    double tc = HardwareSensorProbe.ReadCpuTempFast();
                    if (tc > 15 && tc < 125) { _liveCpuTempC = tc; if (tc > _cpuPeakTempC) _cpuPeakTempC = tc; }
                    Thread.Sleep(2500);
                }
            });
            AddLog("CPU All-Core Stresstest gestartet (" + threads + " Threads).");
        }

        private void UpdateCpuStressUi()
        {
            if (!_cpuStressRunning) return;
            long ops = Interlocked.Exchange(ref _cpuOpsCounter, 0);
            if (ops > _cpuPeakOps) _cpuPeakOps = ops;
            int elapsed = (int)(DateTime.UtcNow - _cpuStressStart).TotalSeconds;
            int maxSec = _cmbStressDuration.SelectedIndex == 0 ? 30 : (_cmbStressDuration.SelectedIndex == 1 ? 60 : (_cmbStressDuration.SelectedIndex == 2 ? 180 : 0));

            int cpuPct = _cpuMon.GetCpuPercent();
            if (elapsed >= 2 && ops > 0) { _cpuOpsHistory.Add(ops); _cpuLoadHistory.Add(cpuPct); }
            _barCpuStress.Value = cpuPct;
            double ratio = _cpuPeakOps > 0 ? (ops * 100.0 / _cpuPeakOps) : 100.0;
            string throttleHint = (elapsed > 6 && ratio < 82.0) ? "⚠ Leistungsabfall erkannt (Throttling!)" : "✓ Stabiler Takt (volle Leistung)";
            string tempStr = _liveCpuTempC > 15 ? string.Format("  •  Temp: {0:F1} °C (Max: {1:F1} °C)", _liveCpuTempC, _cpuPeakTempC) : "";

            _lblCpuStressStats.Text = string.Format(
                "Laufzeit: {0}s {1}  •  Last: {2}%  •  {3:F1} M-Ops/s{4}\n{5}",
                elapsed, maxSec > 0 ? ("/ " + maxSec + "s") : "", cpuPct, ops / 1000000.0, tempStr, throttleHint
            );

            if (maxSec > 0 && elapsed >= maxSec) ToggleCpuStressTest();
        }

        private void ShowCpuStressVerdictAsync(int elapsed, List<long> opsList, List<int> loadList, long peakOps, double peakTempC)
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                int curMHz; int maxMHz; double endTemp;
                HardwareSensorProbe.ReadCpuClockAndTemp(out curMHz, out maxMHz, out endTemp);
                if (endTemp > peakTempC) peakTempC = endTemp;

                int n = opsList.Count;
                int earlyCnt = Math.Max(1, n / 3);
                int lateStart = Math.Max(0, n - earlyCnt);
                double earlyAvg = opsList.Take(earlyCnt).Average();
                double lateAvg = opsList.Skip(lateStart).Average();
                double overallAvg = opsList.Average();
                double stabilityPct = earlyAvg > 0 ? Math.Min(100.0, (lateAvg / earlyAvg) * 100.0) : 100.0;
                double avgLoad = loadList.Count > 0 ? loadList.Average() : 100.0;
                int maxLoad = loadList.Count > 0 ? loadList.Max() : 100;

                string headline; Color col; string summary;
                if (stabilityPct >= 90.0 && maxLoad >= 85 && (peakTempC < 0 || peakTempC < 88.0))
                {
                    headline = "✓ CPU läuft auf 100 % voller Leistung!";
                    col = Theme.AccentGreen;
                    summary = "Deine CPU hat die Dauerlast stabil gehalten — kein Temperatur- oder Power-Throttling erkannt.";
                }
                else if (peakTempC >= 88.0)
                {
                    headline = "⚠ CPU wird sehr heiß (" + peakTempC.ToString("F1") + " °C)!";
                    col = Theme.AccentRed;
                    summary = "Die Temperatur ist unter Vollast sehr hoch gestiegen — prüfe Kühler, Lüfterkurve & Wärmeleitpaste!";
                }
                else if (stabilityPct >= 78.0)
                {
                    headline = "⚠ Leichte Leistungsschwankung erkannt";
                    col = Theme.AccentAmber;
                    summary = "Die Leistung ist gegen Ende leicht gefallen (" + Math.Round(stabilityPct) + " % Stabilität).";
                }
                else
                {
                    headline = "⚠ Starkes Throttling erkannt!";
                    col = Theme.AccentRed;
                    summary = "Die CPU hat unter Vollast deutlich gedrosselt (" + Math.Round(stabilityPct) + " % Stabilität).";
                }

                StringBuilder sb = new StringBuilder();
                sb.AppendLine("Prozessor:          " + _hw.CpuName);
                sb.AppendLine("Testdauer:          " + elapsed + " Sekunden (" + Environment.ProcessorCount + " Threads)");
                sb.AppendLine(string.Format("CPU-Auslastung:     Ø {0:F0} %  (Max: {1} %)", avgLoad, maxLoad));
                sb.AppendLine(string.Format("Rechenleistung:     Ø {0:F1} M-Ops/s  |  Peak: {1:F1} M-Ops/s", overallAvg / 1000000.0, peakOps / 1000000.0));
                sb.AppendLine(string.Format("Start vs. Ende:     {0:F1}  →  {1:F1} M-Ops/s  (Stabilität: {2:F0} %)", earlyAvg / 1000000.0, lateAvg / 1000000.0, stabilityPct));
                if (curMHz > 0 && maxMHz > 0) sb.AppendLine(string.Format("Basis-Takt:         {0} MHz  (Nominal: {1} MHz)", curMHz, maxMHz));
                if (peakTempC > 15.0 && peakTempC < 125.0)
                    sb.AppendLine(string.Format("Max. Temperatur:    {0:F1} °C  {1}", peakTempC, peakTempC >= 88.0 ? "(⚠ zu heiß!)" : (peakTempC >= 78.0 ? "(ℹ warm, aber OK)" : "(✓ schön kühl)")));
                else
                    sb.AppendLine("Temperatur-Sensor:  Windows gibt ohne Kernel-Treiber keinen direkten CPU-Kern-Sensor frei (für exakte °C parallel AMD Adrenalin / HWiNFO öffnen).");

                if (!IsDisposed)
                    BeginInvoke(new MethodInvoker(delegate() { using (StressResultDialog dlg = new StressResultDialog("CPU-Stresstest Auswertung", headline, col, summary, sb.ToString())) dlg.ShowDialog(this); }));
            });
        }

        private void ToggleGpuStressTest()
        {
            if (_gpuStressRunning) { FinishGpuStressTest(); return; }

            _gpuStressRunning = true;
            _gpuLoadHistory = new List<int>();
            _gpuPeakTempC = -1; _liveGpuTempC = -1;
            _gpuStressStart = DateTime.UtcNow;
            _btnGpuStressToggle.Text = "■ STOPPEN & Auswerten";
            _btnGpuStressToggle.FillColor = Theme.AccentAmber;
            _lblGpuStressStats.Text = "Initialisiere GPU- & Temperatur-Sensor und starte 30s Vollast-Test...";
            _lblGpuStressStats.ForeColor = Theme.AccentCyan;

            try
            {
                string htmlPath = GpuWebGlStressGenerator.CreateAndGetHtmlPath(_hw.GpuName, 30);
                Process.Start(new ProcessStartInfo(htmlPath) { UseShellExecute = true });
            }
            catch (Exception ex)
            {
                _gpuStressRunning = false;
                _btnGpuStressToggle.Text = "⚡ 30s GPU-Stresstest & Auswertung";
                _btnGpuStressToggle.FillColor = Theme.AccentPurple;
                ShowToast("Fehler", ex.Message, Theme.AccentRed);
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                GpuUsageSampler sampler = new GpuUsageSampler();
                if (!IsDisposed && _gpuStressRunning)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (_gpuSampler != null) _gpuSampler.Dispose();
                        _gpuSampler = sampler;
                        _gpuStressTimer.Start();
                    }));
                }
                else sampler.Dispose();
            });

            // Background GPU temp poller (AMD ADL / NVIDIA SMI / LibreHardwareMonitor)
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                while (_gpuStressRunning)
                {
                    double gt = HardwareSensorProbe.ReadGpuTempFast(_hw.GpuName);
                    if (gt > 15 && gt < 125) { _liveGpuTempC = gt; if (gt > _gpuPeakTempC) _gpuPeakTempC = gt; }
                    Thread.Sleep(2000);
                }
            });

            AddLog("30s GPU-Stresstest + Temperatur-Überwachung gestartet (" + _hw.GpuName + ").");
        }

        private void UpdateGpuStressUi()
        {
            if (!_gpuStressRunning) return;
            int elapsed = (int)(DateTime.UtcNow - _gpuStressStart).TotalSeconds;
            int gpuPct = (_gpuSampler != null && _gpuSampler.IsAvailable) ? _gpuSampler.SamplePercent() : -1;
            if (elapsed >= 3 && gpuPct >= 0) _gpuLoadHistory.Add(gpuPct);

            string tempStr = _liveGpuTempC > 15 ? string.Format("  •  GPU-Temp: {0:F0} °C (Max: {1:F0} °C)", _liveGpuTempC, _gpuPeakTempC) : "";
            if (gpuPct >= 0)
            {
                _barGpuStress.Value = gpuPct;
                _lblGpuStressStats.Text = string.Format("Laufzeit: {0} / 30 s  •  3D-GPU-Last: {1} %{2}\nShader-Fenster im Vordergrund lassen — Auswertung folgt automatisch nach 30 s!", Math.Min(30, elapsed), gpuPct, tempStr);
            }
            else
            {
                _barGpuStress.Value = Math.Min(100, (int)(elapsed * 100 / 30.0));
                _lblGpuStressStats.Text = string.Format("Laufzeit: {0} / 30 s{1} — FPS-Auswertung folgt direkt nach 30 s.", Math.Min(30, elapsed), tempStr);
            }
            if (elapsed >= 31) FinishGpuStressTest();
        }

        private void FinishGpuStressTest()
        {
            _gpuStressRunning = false;
            _gpuStressTimer.Stop();
            if (_gpuSampler != null) { _gpuSampler.Dispose(); _gpuSampler = null; }
            _btnGpuStressToggle.Text = "⚡ 30s GPU-Stresstest & Auswertung";
            _btnGpuStressToggle.FillColor = Theme.AccentPurple;
            _barGpuStress.Value = 0;

            int elapsed = (int)(DateTime.UtcNow - _gpuStressStart).TotalSeconds;
            int maxGpu = (_gpuLoadHistory != null && _gpuLoadHistory.Count > 0) ? _gpuLoadHistory.Max() : -1;
            double avgGpu = (_gpuLoadHistory != null && _gpuLoadHistory.Count > 0) ? _gpuLoadHistory.Average() : -1;
            int lateStart = (_gpuLoadHistory != null && _gpuLoadHistory.Count > 2) ? Math.Max(0, _gpuLoadHistory.Count - Math.Max(2, _gpuLoadHistory.Count / 3)) : 0;
            double lateAvg = (_gpuLoadHistory != null && _gpuLoadHistory.Count > 0) ? _gpuLoadHistory.Skip(lateStart).Average() : -1;

            string headline; Color col; string summary;
            if (_gpuPeakTempC >= 90.0)
            {
                headline = "⚠ Grafikkarte sehr heiß (" + _gpuPeakTempC.ToString("F0") + " °C)!";
                col = Theme.AccentRed;
                summary = "Die GPU-Temperatur war sehr hoch — prüfe Lüfterkurve und Gehäuse-Airflow!";
            }
            else if (maxGpu >= 88 && lateAvg >= 78)
            {
                headline = "✓ Grafikkarte liefert 100 % volle Leistung!";
                col = Theme.AccentGreen;
                summary = "Deine " + _hw.GpuName + " hat unter Vollast stabil ohne Einbruch durchgezogen" + (_gpuPeakTempC > 15 ? (" (Max " + _gpuPeakTempC.ToString("F0") + " °C — gesund!).") : ".");
            }
            else if (maxGpu >= 55)
            {
                headline = "⚠ GPU nicht voll ausgelastet (Max " + maxGpu + " %)";
                col = Theme.AccentAmber;
                summary = "Shader-Fenster war ggf. im Hintergrund oder ein FPS-Limit / VSync bremst die GPU.";
            }
            else
            {
                headline = "ℹ GPU-Test abgeschlossen";
                col = Theme.AccentCyan;
                summary = "Siehe die genaue FPS- & Stabilitäts-Auswertung direkt im Shader-Fenster.";
            }

            StringBuilder sb = new StringBuilder();
            sb.AppendLine("Grafikkarte:        " + _hw.GpuName + " (" + _hw.GpuVramGB + " GB VRAM)");
            sb.AppendLine("Testdauer:          " + elapsed + " Sekunden");
            if (maxGpu >= 0) sb.AppendLine(string.Format("3D-GPU-Auslastung:  Max {0} %  |  Ø {1:F0} %", maxGpu, avgGpu));
            if (_gpuPeakTempC > 15.0 && _gpuPeakTempC < 125.0)
                sb.AppendLine(string.Format("Max. GPU-Temp:      {0:F1} °C  {1}", _gpuPeakTempC, _gpuPeakTempC >= 88.0 ? "(⚠ sehr heiß!)" : (_gpuPeakTempC >= 78.0 ? "(ℹ normal unter Vollast)" : "(✓ top gekühlt)")));
            else
                sb.AppendLine("GPU-Temperatur:     Treiber-Sensor nicht direkt freigegeben (sieh oben rechts in dein AMD Adrenalin Overlay).");
            sb.AppendLine("FPS-Stabilität:     Siehe auch die Detail-FPS-Auswertung im Browser-Tab.");

            _lblGpuStressStats.Text = headline + (_gpuPeakTempC > 15 ? ("  •  Max-Temp: " + _gpuPeakTempC.ToString("F0") + " °C") : "");
            _lblGpuStressStats.ForeColor = col;
            AddLog("GPU-Stresstest Auswertung: Max " + maxGpu + " %, Peak-Temp " + (_gpuPeakTempC > 15 ? _gpuPeakTempC.ToString("F0") + "°C" : "-"));

            using (StressResultDialog dlg = new StressResultDialog("GPU-Stresstest Auswertung", headline, col, summary, sb.ToString()))
                dlg.ShowDialog(this);
        }

        private void RunDiskBenchmarkAsync()
        {
            if (_cmbDiskStressDrive.SelectedItem == null) return;
            string driveRoot = _cmbDiskStressDrive.SelectedItem.ToString().Substring(0, 2) + "\\";
            int sizeMB = _cmbDiskStressSize.SelectedIndex == 0 ? 256 : (_cmbDiskStressSize.SelectedIndex == 2 ? 1024 : 512);

            _btnDiskStressRun.Enabled = false;
            _barDiskStress.Value = 10;
            _lblDiskStressResult.Text = "Teste " + driveRoot + " (" + sizeMB + " MB Schreiben, Lesen & 4K Random)...";
            _lblDiskStressResult.ForeColor = Theme.AccentCyan;

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string testFile = Path.Combine(driveRoot, "TrueClose_Bench_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp");
                try { using (FileStream fs = File.Create(testFile)) { } File.Delete(testFile); }
                catch { testFile = Path.Combine(Path.GetTempPath(), "TrueClose_Bench_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".tmp"); }

                try
                {
                    byte[] block = new byte[4 * 1024 * 1024];
                    new Random(42).NextBytes(block);
                    int blocks = sizeMB / 4;

                    Stopwatch swWrite = Stopwatch.StartNew();
                    using (FileStream fs = new FileStream(testFile, FileMode.Create, FileAccess.Write, FileShare.None, block.Length, FileOptions.WriteThrough))
                    {
                        for (int i = 0; i < blocks; i++) fs.Write(block, 0, block.Length);
                        fs.Flush(true);
                    }
                    swWrite.Stop();
                    double writeMBs = sizeMB / Math.Max(0.01, swWrite.Elapsed.TotalSeconds);
                    if (!IsDisposed) BeginInvoke(new MethodInvoker(delegate() { _barDiskStress.Value = 50; }));

                    Stopwatch swRead = Stopwatch.StartNew();
                    using (FileStream fs = new FileStream(testFile, FileMode.Open, FileAccess.Read, FileShare.None, block.Length, FileOptions.SequentialScan))
                    {
                        while (fs.Read(block, 0, block.Length) > 0) { }
                    }
                    swRead.Stop();
                    double readMBs = sizeMB / Math.Max(0.01, swRead.Elapsed.TotalSeconds);
                    if (!IsDisposed) BeginInvoke(new MethodInvoker(delegate() { _barDiskStress.Value = 80; }));

                    byte[] small = new byte[4096];
                    Random rnd = new Random(99);
                    long maxPos = Math.Max(4096, (long)sizeMB * 1024L * 1024L - 4096);
                    Stopwatch sw4k = Stopwatch.StartNew();
                    using (FileStream fs = new FileStream(testFile, FileMode.Open, FileAccess.Read, FileShare.None, 4096, FileOptions.RandomAccess))
                    {
                        for (int i = 0; i < 2000; i++)
                        {
                            long pos = ((long)(rnd.NextDouble() * (maxPos / 4096))) * 4096;
                            fs.Seek(pos, SeekOrigin.Begin);
                            fs.Read(small, 0, 4096);
                        }
                    }
                    sw4k.Stop();
                    int iops4k = (int)(2000.0 / Math.Max(0.001, sw4k.Elapsed.TotalSeconds));
                    try { File.Delete(testFile); } catch { }

                    string tier = (writeMBs >= 3000) ? "NVMe PCIe 4.0 / 5.0 Top-Speed ✓" : ((writeMBs >= 1200) ? "NVMe SSD Schnell ✓" : ((writeMBs >= 350) ? "SATA SSD Normal" : "HDD / Gedrosselt"));
                    string resText = string.Format("Ergebnis ({0} • {1} MB):   Schreiben: {2:F0} MB/s   •   Lesen: {3:F0} MB/s   •   4K Random: {4:N0} IOPS\nBewertung: {5}", driveRoot, sizeMB, writeMBs, readMBs, iops4k, tier);

                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            _barDiskStress.Value = 100;
                            _lblDiskStressResult.Text = resText;
                            _lblDiskStressResult.ForeColor = Theme.AccentGreen;
                            _btnDiskStressRun.Enabled = true;
                            AddLog("SSD/HDD-Test (" + driveRoot + "): Write " + Math.Round(writeMBs) + " MB/s, Read " + Math.Round(readMBs) + " MB/s");
                        }));
                    }
                }
                catch (Exception ex)
                {
                    try { File.Delete(testFile); } catch { }
                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            _barDiskStress.Value = 0;
                            _lblDiskStressResult.Text = "Fehler beim Testen: " + ex.Message;
                            _lblDiskStressResult.ForeColor = Theme.AccentRed;
                            _btnDiskStressRun.Enabled = true;
                        }));
                    }
                }
            });
        }

        // --- PAGE: LITE-APPS (SPOTIFY, DISCORD & CO. EXTREM RESSOURCENSPAREND) ---
        private void BuildLiteAppsPage(Panel p)
        {
            VerticalScrollPanel scroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(scroll);

            AddPageHeader(scroll, "Lite-Apps (Ultra-Sparsam für Gaming)", "Startet Spotify, Discord & Co. im schlanken App-Fenster — weniger RAM, 0 % GPU-Option & 0 Hintergrund-Reste");

            // Card 1: Optionen & Globale Medien-Steuerung
            RoundedCard optCard = new RoundedCard { Location = new Point(0, 64), Size = new Size(780, 148), AccentTopColor = Theme.AccentGreen };
            scroll.Controls.Add(optCard);

            optCard.Controls.Add(new Label { Text = "Spar-Optionen & Musik-Steuerung", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(420, 20), UseMnemonic = false });

            _tglLiteDisableGpu = AddToggleRow(optCard, 38, "0 % GPU-Last Modus (Hardware-Beschleunigung aus)", "Verhindert, dass Spotify oder Discord beim Zocken GPU-Leistung oder VRAM ziehen (sehr empfohlen!)", true, Theme.AccentGreen);
            _tglLiteKillDesktop = AddToggleRow(optCard, 74, "Schwere Desktop-App beim Start automatisch schließen", "Beendet z. B. das große Desktop-Spotify/Discord + Launcher, bevor die Lite-App aufgeht", true, Theme.AccentCyan);

            // Global Media Controls (work with Lite-Spotify & Desktop Spotify!)
            ModernButton btnPrev = new ModernButton { Text = "⏮ Zurück", Location = new Point(16, 112), Size = new Size(100, 28), FillColor = Color.FromArgb(36, 46, 66), HoverColor = Theme.AccentBlue, Font = Theme.FontBold75 };
            btnPrev.Click += delegate(object s, EventArgs e) { NativeMethods.SendMediaKey(0xB1); }; optCard.Controls.Add(btnPrev);

            ModernButton btnPlay = new ModernButton { Text = "⏯ Play / Pause", Location = new Point(124, 112), Size = new Size(124, 28), FillColor = Theme.AccentGreen, HoverColor = Color.FromArgb(34, 211, 153), Font = Theme.FontBold75 };
            btnPlay.Click += delegate(object s, EventArgs e) { NativeMethods.SendMediaKey(0xB3); }; optCard.Controls.Add(btnPlay);

            ModernButton btnNext = new ModernButton { Text = "⏭ Weiter", Location = new Point(256, 112), Size = new Size(100, 28), FillColor = Color.FromArgb(36, 46, 66), HoverColor = Theme.AccentBlue, Font = Theme.FontBold75 };
            btnNext.Click += delegate(object s, EventArgs e) { NativeMethods.SendMediaKey(0xB0); }; optCard.Controls.Add(btnNext);

            ModernButton btnMute = new ModernButton { Text = "🔇 Stumm", Location = new Point(364, 112), Size = new Size(92, 28), FillColor = Color.FromArgb(36, 46, 66), HoverColor = Theme.AccentRed, Font = Theme.FontBold75 };
            btnMute.Click += delegate(object s, EventArgs e) { NativeMethods.SendMediaKey(0xAD); }; optCard.Controls.Add(btnMute);

            _lblLiteStatus = new Label
            {
                Text = "Bereit — einloggen musst du dich pro Lite-App nur einmal.",
                Font = Theme.FontReg8, ForeColor = Theme.AccentCyan,
                Location = new Point(468, 115), Size = new Size(296, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, UseMnemonic = false
            };
            optCard.Controls.Add(_lblLiteStatus);

            // Card 2: App-Kacheln (2 Spalten x 3 Reihen)
            RoundedCard gridCard = new RoundedCard { Location = new Point(0, 226), Size = new Size(780, 280), AccentTopColor = Theme.AccentPurple };
            scroll.Controls.Add(gridCard);
            gridCard.Controls.Add(new Label { Text = "Ultra-Light Apps starten (bleiben separat eingeloggt & laufen auf BelowNormal-Priorität)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(740, 20), UseMnemonic = false });

            List<Panel> tilePanels = new List<Panel>();
            for (int i = 0; i < LiteAppLauncher.Presets.Length; i++)
            {
                LiteAppPreset pr = LiteAppLauncher.Presets[i];
                Panel tile = new Panel { BackColor = Theme.InputBg, Size = new Size(364, 72) };
                gridCard.Controls.Add(tile);
                tilePanels.Add(tile);

                Color icoCol = (pr.Id == "Spotify" || pr.Id == "WhatsApp") ? Theme.AccentGreen : ((pr.Id == "Discord" || pr.Id == "Twitch") ? Theme.AccentPurple : ((pr.Id == "YouTubeMusic") ? Theme.AccentRed : Theme.AccentCyan));
                tile.Controls.Add(new MiniIconBox(pr.Id, icoCol, 36) { Location = new Point(10, 18) });
                tile.Controls.Add(new Label { Text = pr.Name, Font = Theme.FontBold95, ForeColor = Theme.TextPrimary, Location = new Point(54, 8), Size = new Size(192, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });
                tile.Controls.Add(new Label { Text = pr.Description, Font = Theme.FontReg8, ForeColor = Theme.TextSecondary, Location = new Point(54, 28), Size = new Size(192, 16), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });
                tile.Controls.Add(new Label { Text = "✓ " + pr.SavingsNote, Font = Theme.FontBold75, ForeColor = Theme.AccentGreen, Location = new Point(54, 47), Size = new Size(192, 16), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

                Color btnCol = (pr.Id == "Spotify") ? Theme.AccentGreen : ((pr.Id == "Discord") ? Theme.AccentPurple : Theme.AccentBlue);
                ModernButton btnOpen = new ModernButton { Text = "▶ Starten", Size = new Size(96, 32), Location = new Point(tile.Width - 108, 20), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = btnCol, HoverColor = ControlPaint.Light(btnCol, 0.14f), Font = Theme.FontBold85 };
                btnOpen.Click += delegate(object s, EventArgs e) { LaunchLitePresetAction(pr); };
                tile.Controls.Add(btnOpen);
            }

            // Card 3: Eigene Lite-Web-App URL
            RoundedCard customCard = new RoundedCard { Location = new Point(0, 520), Size = new Size(780, 92), AccentTopColor = Theme.AccentBlue };
            scroll.Controls.Add(customCard);
            customCard.Controls.Add(new Label { Text = "Eigene Website als Lite-App öffnen (z. B. Kick, SimGrid, Netflix, YouTube)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(640, 20), UseMnemonic = false });

            _txtLiteCustomUrl = new TextBox { Text = "https://www.youtube.com/", Location = new Point(16, 44), Size = new Size(564, 28), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg95 };
            customCard.Controls.Add(_txtLiteCustomUrl);

            ModernButton btnOpenCustom = CreateAnchoredBtn("Als Lite-App starten", 592, 42, 172, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Right);
            btnOpenCustom.Height = 30;
            btnOpenCustom.Click += delegate(object s, EventArgs e)
            {
                string rawUrl = (_txtLiteCustomUrl.Text ?? "").Trim();
                if (rawUrl.Length == 0) return;
                if (!rawUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !rawUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    rawUrl = "https://" + rawUrl;
                string br;
                string err = LiteAppLauncher.LaunchLiteApp("Custom_" + Math.Abs(rawUrl.GetHashCode()), rawUrl, _tglLiteDisableGpu.Checked, out br);
                if (!string.IsNullOrEmpty(err)) ShowToast("Lite-App Fehler", err, Theme.AccentRed);
                else { _lblLiteStatus.Text = "✓ Gestartet über " + br + " (Spar-Profil)"; AddLog("Lite-App gestartet: " + rawUrl); }
            };
            customCard.Controls.Add(btnOpenCustom);

            Action layoutLite = delegate()
            {
                int w = scroll.ContentWidth;
                scroll.SuspendLayout();
                foreach (Control c in scroll.Controls) if (c is Label) c.Width = Math.Max(200, w - c.Left);
                scroll.PlaceAt(optCard, 0, 64); optCard.Width = w;
                scroll.PlaceAt(gridCard, 0, 226); gridCard.Width = w;

                int tileW = Math.Max(260, (w - 44) / 2);
                for (int i = 0; i < tilePanels.Count; i++)
                {
                    int col = i % 2;
                    int row = i / 2;
                    tilePanels[i].Location = new Point(16 + col * (tileW + 12), 42 + row * 78);
                    tilePanels[i].Width = (col == 1) ? Math.Max(260, w - 16 - tilePanels[i].Left) : tileW;
                }

                scroll.PlaceAt(customCard, 0, 520); customCard.Width = w;
                scroll.ResumeLayout(true);
                scroll.SuppressHorizontalScroll();
            };
            scroll.Resize += delegate(object s, EventArgs e) { layoutLite(); };
            layoutLite();
        }

        private void LaunchLitePresetAction(LiteAppPreset pr)
        {
            bool killDesk = _tglLiteKillDesktop.Checked;
            bool disGpu = _tglLiteDisableGpu.Checked;
            _lblLiteStatus.Text = "Starte " + pr.Name + "...";

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                int killedCnt = 0; long freedKB = 0;
                if (killDesk && !string.IsNullOrEmpty(pr.DesktopProcName))
                {
                    int rem;
                    _engine.ExecuteVerifiedKill(pr.DesktopProcName, null, new HashSet<uint>(), out freedKB, out killedCnt, out rem);
                }
                string br;
                string err = LiteAppLauncher.LaunchLiteApp(pr.Id, pr.Url, disGpu, out br);
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (killedCnt > 0) AddLog("Lite-Apps: Desktop-" + pr.DesktopProcName + " beendet (" + killedCnt + " Proz., ~" + Math.Round(freedKB / 1024.0) + " MB frei)");
                        if (!string.IsNullOrEmpty(err)) { ShowToast("Lite-App Fehler", err, Theme.AccentRed); return; }
                        _lblLiteStatus.Text = "✓ " + pr.Name + " läuft über " + br + (disGpu ? " (0 % GPU)" : "");
                        AddLog("Lite-App gestartet: " + pr.Name + " (" + br + ", 0%-GPU=" + disGpu + ")");
                        ShowToast("★ " + pr.Name + " gestartet", "Läuft im isolierten Ultra-Spar-Fenster (" + pr.SavingsNote + ")", Theme.AccentGreen);
                    }));
                }
            });
        }

        // --- PAGE: CLIPS & AUFNAHME (WASAPI SYSTEM-AUDIO + GPU ENCODER + BIS 60 MIN PUFFER) ---
        private void BuildClipsPage(Panel p)
        {
            VerticalScrollPanel scroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(scroll);

            AddPageHeader(scroll, "Clips & Aufnahme (AV1 / HEVC / Dolby Atmos Audio)", "Neueste Hardware-Encoder (AMD AMF / NVIDIA NVENC AV1 & HEVC) + Studio-/Spatial-Audio (320k–512k / FLAC)");

            // Card 1: Engine Status & 1-Klick Einrichtung
            RoundedCard engCard = new RoundedCard { Location = new Point(0, 64), Size = new Size(780, 96), AccentTopColor = Theme.AccentCyan };
            scroll.Controls.Add(engCard);
            engCard.Controls.Add(new MiniIconBox("gpu", Theme.AccentCyan, 22) { Location = new Point(16, 11) });
            engCard.Controls.Add(new Label { Text = "Hardware-Aufnahme-Engine (AV1 / HEVC / H.264 + WASAPI Spatial/Surround)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(44, 12), Size = new Size(500, 20), AutoEllipsis = true, UseMnemonic = false });

            _lblClipEngineStatus = new Label { Text = "Prüfe Aufnahme-Engine...", Font = Theme.FontBold85, ForeColor = Theme.AccentCyan, Location = new Point(16, 36), Size = new Size(520, 22), AutoEllipsis = true, UseMnemonic = false };
            engCard.Controls.Add(_lblClipEngineStatus);

            _btnInstallFfmpeg = CreateAnchoredBtn("↓ Engine jetzt laden (1 Klick)", 546, 18, 216, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Right);
            _btnInstallFfmpeg.Click += delegate(object s, EventArgs e) { InstallFfmpegAction(); };
            engCard.Controls.Add(_btnInstallFfmpeg);

            ModernButton btnRefEng = new ModernButton { Text = "Audio & Engine neu laden", Location = new Point(16, 62), Size = new Size(184, 26), FillColor = Color.FromArgb(38, 48, 66), HoverColor = Color.FromArgb(56, 70, 96), Font = Theme.FontBold75 };
            btnRefEng.Click += delegate(object s, EventArgs e) { RefreshClipEngineStatus(); };
            engCard.Controls.Add(btnRefEng);

            ModernButton btnSoundCfg = new ModernButton { Text = "Windows Sound-Geräte", Location = new Point(208, 62), Size = new Size(168, 26), FillColor = Color.FromArgb(38, 48, 66), HoverColor = Color.FromArgb(56, 70, 96), Font = Theme.FontBold75 };
            btnSoundCfg.Click += delegate(object s, EventArgs e) { try { Process.Start("control.exe", "mmsys.cpl,,1"); } catch { } };
            engCard.Controls.Add(btnSoundCfg);

            ModernButton btnOpenClips = new ModernButton { Text = "📁 Clip-Ordner öffnen", Location = new Point(384, 62), Size = new Size(158, 26), FillColor = Color.FromArgb(38, 48, 66), HoverColor = Color.FromArgb(56, 70, 96), Font = Theme.FontBold75 };
            btnOpenClips.Click += delegate(object s, EventArgs e) { try { Process.Start("explorer.exe", ClipRecorderEngine.ClipsOutputDir); } catch { } };
            engCard.Controls.Add(btnOpenClips);

            // Card 2: Einstellungen (Puffer, Auflösung, FPS, AV1/HEVC/H264 Encoder, Video-Qualität, Audio-Qualität, Audio-Quellen)
            RoundedCard cfgCard = new RoundedCard { Location = new Point(0, 174), Size = new Size(780, 236), AccentTopColor = Theme.AccentPurple };
            scroll.Controls.Add(cfgCard);
            cfgCard.Controls.Add(new Label { Text = "Video- & Audio-Qualität (Hardware-beschleunigt, extrem sparsam)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(560, 20), UseMnemonic = false });

            cfgCard.Controls.Add(new Label { Text = "Clip-Länge (Puffer):", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 44), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipDuration = new ComboBox { Location = new Point(154, 40), Size = new Size(166, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipDuration.Items.AddRange(new object[] { "30 Sekunden", "1 Minute", "2 Minuten", "5 Minuten", "10 Minuten", "15 Minuten", "30 Minuten", "45 Minuten", "60 Minuten" });
            _cmbClipDuration.SelectedIndex = 2;
            cfgCard.Controls.Add(_cmbClipDuration);

            cfgCard.Controls.Add(new Label { Text = "Auflösung:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(342, 44), Size = new Size(80, 22), UseMnemonic = false });
            _cmbClipRes = new ComboBox { Location = new Point(426, 40), Size = new Size(166, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipRes.Items.AddRange(new object[] { "Original (" + _hw.ScreenWidth + "×" + _hw.ScreenHeight + ")", "2560×1440 (1440p)", "1920×1080 (1080p)", "1280×720 (720p)" });
            _cmbClipRes.SelectedIndex = 0;
            cfgCard.Controls.Add(_cmbClipRes);

            cfgCard.Controls.Add(new Label { Text = "FPS:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(604, 44), Size = new Size(38, 22), UseMnemonic = false });
            _cmbClipFps = new ComboBox { Location = new Point(646, 40), Size = new Size(116, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipFps.Items.AddRange(new object[] { "60 FPS", "30 FPS" });
            _cmbClipFps.SelectedIndex = 0;
            cfgCard.Controls.Add(_cmbClipFps);

            cfgCard.Controls.Add(new Label { Text = "GPU-Codec:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 82), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipEncoder = new ComboBox { Location = new Point(154, 78), Size = new Size(270, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipEncoder.Items.AddRange(new object[] { "Auto (AV1 → HEVC → H.264 Beste Qualität)", "AV1 Hardware (AMD AMF / NVIDIA NVENC)", "HEVC / H.265 Hardware (Sehr scharf)", "H.264 Hardware (Maximale Kompatibilität)", "CPU (libx264 Fallback)" });
            _cmbClipEncoder.SelectedIndex = 0;
            cfgCard.Controls.Add(_cmbClipEncoder);

            cfgCard.Controls.Add(new Label { Text = "Video-Qualität:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(442, 82), Size = new Size(106, 22), UseMnemonic = false });
            _cmbClipQuality = new ComboBox { Location = new Point(552, 78), Size = new Size(210, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipQuality.Items.AddRange(new object[] { "Sparsam", "Ausgewogen", "Ultra" });
            _cmbClipQuality.SelectedIndex = 1;
            cfgCard.Controls.Add(_cmbClipQuality);

            cfgCard.Controls.Add(new Label { Text = "Audio-Qualität:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 120), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipAudioQuality = new ComboBox { Location = new Point(154, 116), Size = new Size(608, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipAudioQuality.Items.AddRange(new object[] { "Studio / Dolby Atmos Spatial (320k AAC / 512k 5.1 & 7.1 — MP4)", "Verlustfrei Studio (FLAC Lossless — Dolby Atmos / 5.1 / 7.1 — MKV)", "Standard (192k AAC — Sparsam)" });
            _cmbClipAudioQuality.SelectedIndex = 0;
            cfgCard.Controls.Add(_cmbClipAudioQuality);

            cfgCard.Controls.Add(new Label { Text = "Spiel- & PC-Audio:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 158), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipSysAudio = new ComboBox { Location = new Point(154, 154), Size = new Size(608, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipSysAudio.Items.Add(ClipRecorderEngine.WasapiSystemAudioLabel);
            _cmbClipSysAudio.Items.Add("Kein Audio (Aus)");
            _cmbClipSysAudio.SelectedIndex = 0;
            cfgCard.Controls.Add(_cmbClipSysAudio);

            cfgCard.Controls.Add(new Label { Text = "Mikrofon (optional):", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 196), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipMicAudio = new ComboBox { Location = new Point(154, 192), Size = new Size(608, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipMicAudio.Items.Add("Kein Audio (Aus)");
            _cmbClipMicAudio.SelectedIndex = 0;
            cfgCard.Controls.Add(_cmbClipMicAudio);

            // Card 3: Steuerung (Replay-Puffer & Normalaufnahme)
            RoundedCard ctrlCard = new RoundedCard { Location = new Point(0, 424), Size = new Size(780, 152), AccentTopColor = Theme.AccentRed };
            scroll.Controls.Add(ctrlCard);
            ctrlCard.Controls.Add(new Label { Text = "Sofortwiederholung (Replay-Puffer) & Normalaufnahme", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(640, 20), UseMnemonic = false });

            _lblClipLiveStatus = new Label
            {
                Text = "Bereit — Hardware AV1/HEVC + WASAPI Spatial/Dolby-Atmos-Audio aktiv! Strg + Alt + R speichert den Clip verlustfrei; beim Stoppen wird nichts gespeichert.",
                Font = Theme.FontReg85, ForeColor = Theme.TextSecondary,
                Location = new Point(16, 38), Size = new Size(746, 38),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false
            };
            ctrlCard.Controls.Add(_lblClipLiveStatus);

            _btnReplayToggle = CreateAnchoredBtn("▶ Replay-Puffer starten", 16, 92, 212, Theme.AccentGreen, AnchorStyles.Top | AnchorStyles.Left);
            _btnReplayToggle.Click += delegate(object s, EventArgs e) { ToggleReplayBufferAction(); };
            ctrlCard.Controls.Add(_btnReplayToggle);

            _btnSaveClipNow = CreateAnchoredBtn("★ Clip speichern (Strg+Alt+R)", 238, 92, 230, Theme.AccentPurple, AnchorStyles.Top | AnchorStyles.Left);
            _btnSaveClipNow.Enabled = false;
            _btnSaveClipNow.Click += delegate(object s, EventArgs e) { SaveReplayClipAction(); };
            ctrlCard.Controls.Add(_btnSaveClipNow);

            _btnDirectRecToggle = CreateAnchoredBtn("● Normal aufnehmen", 478, 92, 186, Theme.AccentRed, AnchorStyles.Top | AnchorStyles.Left);
            _btnDirectRecToggle.Click += delegate(object s, EventArgs e) { ToggleDirectRecAction(); };
            ctrlCard.Controls.Add(_btnDirectRecToggle);

            Action layoutClips = delegate()
            {
                int w = scroll.ContentWidth;
                scroll.SuspendLayout();
                foreach (Control c in scroll.Controls) if (c is Label) c.Width = Math.Max(200, w - c.Left);
                scroll.PlaceAt(engCard, 0, 64); engCard.Width = w;
                scroll.PlaceAt(cfgCard, 0, 174); cfgCard.Width = w;
                scroll.PlaceAt(ctrlCard, 0, 424); ctrlCard.Width = w;
                scroll.ResumeLayout(true);
                scroll.SuppressHorizontalScroll();
            };
            scroll.Resize += delegate(object s, EventArgs e) { layoutClips(); };
            layoutClips();
        }

        private int GetSelectedClipDurationSeconds()
        {
            int[] secs = new int[] { 30, 60, 120, 300, 600, 900, 1800, 2700, 3600 };
            int i = _cmbClipDuration.SelectedIndex;
            return (i >= 0 && i < secs.Length) ? secs[i] : 120;
        }

        private void RefreshClipEngineStatus()
        {
            if (_lblClipEngineStatus == null) return;
            _lblClipEngineStatus.Text = "Prüfe Aufnahme-Engine & Audio-Geräte...";
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string ff = ClipRecorderEngine.FindFfmpegPath();
                List<string> encs = !string.IsNullOrEmpty(ff) ? ClipRecorderEngine.DetectAvailableEncoders(ff, _hw.GpuName, null) : new List<string>();
                string bestEnc = encs.Count > 0 ? encs[0] : "-";
                List<string> audioDevs = !string.IsNullOrEmpty(ff) ? ClipRecorderEngine.ListAudioDevices(ff) : new List<string>();

                if (IsDisposed) return;
                BeginInvoke(new MethodInvoker(delegate()
                {
                    if (!string.IsNullOrEmpty(ff))
                    {
                        _lblClipEngineStatus.Text = "✓ Bereit — Auto-Encoder für deine GPU: " + bestEnc + " + WASAPI System-Audio ✓";
                        _lblClipEngineStatus.ForeColor = Theme.AccentGreen;
                        _btnInstallFfmpeg.Text = "✓ Engine bereit";
                        _btnInstallFfmpeg.FillColor = Color.FromArgb(24, 62, 46);
                    }
                    else
                    {
                        _lblClipEngineStatus.Text = "⚠ Aufnahme-Engine fehlt — 1 Klick rechts lädt sie direkt & automatisch herunter!";
                        _lblClipEngineStatus.ForeColor = Theme.AccentAmber;
                        _btnInstallFfmpeg.Text = "↓ Engine jetzt laden (1 Klick)";
                        _btnInstallFfmpeg.FillColor = Theme.AccentBlue;
                    }

                    string prevSys = Convert.ToString(_cmbClipSysAudio.SelectedItem);
                    string prevMic = Convert.ToString(_cmbClipMicAudio.SelectedItem);

                    _cmbClipSysAudio.Items.Clear();
                    _cmbClipSysAudio.Items.Add(ClipRecorderEngine.WasapiSystemAudioLabel);
                    _cmbClipSysAudio.Items.Add("Kein Audio (Aus)");
                    foreach (string d in audioDevs) _cmbClipSysAudio.Items.Add(d);
                    int sysIdx = _cmbClipSysAudio.Items.IndexOf(prevSys);
                    _cmbClipSysAudio.SelectedIndex = (sysIdx >= 0) ? sysIdx : 0; // Always defaults to WASAPI System Audio!

                    _cmbClipMicAudio.Items.Clear();
                    _cmbClipMicAudio.Items.Add("Kein Audio (Aus)");
                    foreach (string d in audioDevs) _cmbClipMicAudio.Items.Add(d);
                    int micIdx = _cmbClipMicAudio.Items.IndexOf(prevMic);
                    _cmbClipMicAudio.SelectedIndex = (micIdx >= 0) ? micIdx : 0;
                    if (_cmbClipMicAudio.SelectedIndex == 0 && audioDevs.Count > 0)
                    {
                        for (int i = 0; i < audioDevs.Count; i++)
                            if (audioDevs[i].IndexOf("Mikrofon", StringComparison.OrdinalIgnoreCase) >= 0 || audioDevs[i].IndexOf("Mic", StringComparison.OrdinalIgnoreCase) >= 0 || audioDevs[i].IndexOf("Headset", StringComparison.OrdinalIgnoreCase) >= 0)
                            { _cmbClipMicAudio.SelectedIndex = i + 1; break; }
                    }
                }));
            });
        }

        private void InstallFfmpegAction()
        {
            if (!string.IsNullOrEmpty(ClipRecorderEngine.FindFfmpegPath())) { RefreshClipEngineStatus(); return; }
            _btnInstallFfmpeg.Enabled = false;
            _btnInstallFfmpeg.Text = "Lädt...";
            _lblClipEngineStatus.ForeColor = Theme.AccentCyan;
            _lblClipEngineStatus.Text = "Starte direkten Download der Aufnahme-Engine...";

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string err = ClipRecorderEngine.DownloadAndInstallFfmpegDirect(delegate(string msg)
                {
                    if (!IsDisposed) BeginInvoke(new MethodInvoker(delegate() { _lblClipEngineStatus.Text = msg; }));
                });
                if (IsDisposed) return;
                BeginInvoke(new MethodInvoker(delegate()
                {
                    _btnInstallFfmpeg.Enabled = true;
                    RefreshClipEngineStatus();
                    if (!string.IsNullOrEmpty(err)) ShowToast("Download-Hinweis", err, Theme.AccentAmber);
                    else ShowToast("✓ Aufnahme-Engine installiert!", "Replay-Puffer & Clips mit Ton sind sofort einsatzbereit!", Theme.AccentGreen);
                }));
            });
        }

        private void ToggleReplayBufferAction()
        {
            if (_clipEngine.IsReplayActive)
            {
                _btnReplayToggle.Enabled = false;
                _btnSaveClipNow.Enabled = false;
                _lblClipLiveStatus.Text = "Stoppe Replay-Puffer & lösche Temp-Dateien...";
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    _engine.ReleaseRuntimeBoostHooks();
            _clipEngine.StopReplayBuffer();
                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            _btnReplayToggle.Enabled = true;
                            _btnReplayToggle.Text = "▶ Replay-Puffer starten";
                            _btnReplayToggle.FillColor = Theme.AccentGreen;
                            _lblClipLiveStatus.Text = "Replay-Puffer gestoppt — temporäre Pufferdaten wurden sauber gelöscht (nichts gespeichert).";
                            _lblClipLiveStatus.ForeColor = Theme.TextSecondary;
                            AddLog("Replay-Puffer gestoppt (Temp-Puffer gelöscht).");
                        }));
                    }
                });
                return;
            }

            string ff = ClipRecorderEngine.FindFfmpegPath();
            int durSec = GetSelectedClipDurationSeconds();
            string durTxt = Convert.ToString(_cmbClipDuration.SelectedItem);
            int fps = _cmbClipFps.SelectedIndex == 1 ? 30 : 60;
            string encChoice = Convert.ToString(_cmbClipEncoder.SelectedItem);
            string resLabel = Convert.ToString(_cmbClipRes.SelectedItem);
            string qual = Convert.ToString(_cmbClipQuality.SelectedItem);
            string sysAud = Convert.ToString(_cmbClipSysAudio.SelectedItem);
            string micAud = Convert.ToString(_cmbClipMicAudio.SelectedItem);

            _btnReplayToggle.Enabled = false;
            _lblClipLiveStatus.Text = "Starte Hardware-Replay-Puffer & WASAPI-Audio...";
            _lblClipLiveStatus.ForeColor = Theme.AccentCyan;

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string err = _clipEngine.StartReplayBuffer(ff, _hw.GpuName, encChoice, durSec, fps, resLabel, qual, sysAud, micAud, audQual);
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        _btnReplayToggle.Enabled = true;
                        if (!string.IsNullOrEmpty(err))
                        {
                            _lblClipLiveStatus.Text = "⚠ " + err;
                            _lblClipLiveStatus.ForeColor = Theme.AccentAmber;
                            ShowToast("Replay-Puffer", err, Theme.AccentAmber);
                            return;
                        }
                        _btnReplayToggle.Text = "■ Puffer stoppen (ohne Speichern)";
                        _btnReplayToggle.FillColor = Theme.AccentAmber;
                        _btnSaveClipNow.Enabled = true;
                        _lblClipLiveStatus.Text = string.Format("● REPLAY-PUFFER LÄUFT ({0}, {1} FPS, {2}, Ton: {3}) — Strg + Alt + R speichert Clip!",
                            durTxt, fps, _clipEngine.ActiveEncoder, _clipEngine.ActiveAudioSummary);
                        _lblClipLiveStatus.ForeColor = Theme.AccentGreen;
                        ShowToast("● Replay-Puffer aktiv", "Encoder: " + _clipEngine.ActiveEncoder + " • Strg+Alt+R sichert " + durTxt, Theme.AccentGreen);
                    }));
                }
            });
        }

        private void SaveReplayClipAction()
        {
            if (!_clipEngine.IsReplayActive)
            {
                ShowToast("Replay-Puffer aus", "Starte zuerst unter „Clips & Aufnahme“ den Replay-Puffer.", Theme.AccentAmber);
                return;
            }
            string ff = ClipRecorderEngine.FindFfmpegPath();
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string outMp4;
                string err = _clipEngine.SaveReplayClipNow(ff, out outMp4);
                if (IsDisposed) return;
                BeginInvoke(new MethodInvoker(delegate()
                {
                    if (!string.IsNullOrEmpty(err)) ShowToast("Clip-Hinweis", err, Theme.AccentAmber);
                    else
                    {
                        AddLog("✓ Clip gespeichert: " + outMp4);
                        ShowToast("✓ Clip gespeichert!", Path.GetFileName(outMp4) + " (Videos\\TrueClose Clips)", Theme.AccentPurple);
                    }
                }));
            });
        }

        private void ToggleDirectRecAction()
        {
            if (_clipEngine.IsDirectRecording)
            {
                _btnDirectRecToggle.Enabled = false;
                _lblClipLiveStatus.Text = "Finalisiere MP4-Aufnahme...";
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    string saved;
                    _clipEngine.StopDirectRecording(out saved);
                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            _btnDirectRecToggle.Enabled = true;
                            _btnDirectRecToggle.Text = "● Normal aufnehmen";
                            _btnDirectRecToggle.FillColor = Theme.AccentRed;
                            _lblClipLiveStatus.Text = "✓ Aufnahme gespeichert: " + (saved ?? "");
                            _lblClipLiveStatus.ForeColor = Theme.AccentGreen;
                            ShowToast("✓ Aufnahme gespeichert", Path.GetFileName(saved ?? "Video.mp4"), Theme.AccentGreen);
                        }));
                    }
                });
                return;
            }

            string ff = ClipRecorderEngine.FindFfmpegPath();
            int fps = _cmbClipFps.SelectedIndex == 1 ? 30 : 60;
            string encChoice = Convert.ToString(_cmbClipEncoder.SelectedItem);
            string resLabel = Convert.ToString(_cmbClipRes.SelectedItem);
            string qual = Convert.ToString(_cmbClipQuality.SelectedItem);
            string sysAud = Convert.ToString(_cmbClipSysAudio.SelectedItem);
            string micAud = Convert.ToString(_cmbClipMicAudio.SelectedItem);

            _btnDirectRecToggle.Enabled = false;
            _lblClipLiveStatus.Text = "Starte Hardware-Aufnahme...";
            _lblClipLiveStatus.ForeColor = Theme.AccentCyan;

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string err = _clipEngine.StartDirectRecording(ff, _hw.GpuName, encChoice, fps, resLabel, qual, sysAud, micAud, audQual);
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        _btnDirectRecToggle.Enabled = true;
                        if (!string.IsNullOrEmpty(err))
                        {
                            _lblClipLiveStatus.Text = "⚠ " + err;
                            _lblClipLiveStatus.ForeColor = Theme.AccentAmber;
                            ShowToast("Aufnahme", err, Theme.AccentAmber);
                            return;
                        }
                        _btnDirectRecToggle.Text = "■ Aufnahme beenden";
                        _btnDirectRecToggle.FillColor = Theme.AccentAmber;
                        _lblClipLiveStatus.Text = string.Format("● NORMALAUFNAHME LÄUFT ({0}, Ton: {1}) — klicke erneut zum Speichern.", _clipEngine.ActiveEncoder, _clipEngine.ActiveAudioSummary);
                        _lblClipLiveStatus.ForeColor = Theme.AccentRed;
                    }));
                }
            });
        }

        private void BuildUpdatesPage(Panel p)
        {
            VerticalScrollPanel scroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(scroll);

            AddPageHeader(scroll, "Updates", "Prüft automatisch auf neue Versionen und aktualisiert TrueClose mit einem Klick");

            RoundedCard statusCard = new RoundedCard { Location = new Point(0, 62), Size = new Size(780, 260) };
            scroll.Controls.Add(statusCard);

            statusCard.Controls.Add(new Label
            {
                Text = "Installierte Version:  v" + AppInfo.CurrentVersion,
                Font = Theme.FontMetric, ForeColor = Theme.TextPrimary,
                Location = new Point(18, 16), Size = new Size(460, 30)
            });

            _lblUpdateStatus = new Label
            {
                Text = "Status: Klicke auf „Nach Updates suchen“, um die neueste Version zu prüfen.",
                Font = Theme.FontBold9, ForeColor = Theme.AccentCyan,
                Location = new Point(18, 50), Size = new Size(740, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            statusCard.Controls.Add(_lblUpdateStatus);

            _lblUpdateNotes = new Label
            {
                Text = "Neu in v" + AppInfo.CurrentVersion + ":\r\n" + AppInfo.CurrentChangelog,
                Font = Theme.FontMono9, ForeColor = Theme.TextSecondary, BackColor = Theme.InputBg,
                Padding = new Padding(12), Location = new Point(18, 80), Size = new Size(744, 86),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            statusCard.Controls.Add(_lblUpdateNotes);

            _btnCheckUpdate = CreateAnchoredBtn("Nach Updates suchen", 18, 178, 195, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Left);
            _btnCheckUpdate.Click += delegate(object s, EventArgs e) { RunUpdateCheckAsync(false); };
            statusCard.Controls.Add(_btnCheckUpdate);

            _btnApplyUpdate = CreateAnchoredBtn("Jetzt automatisch aktualisieren", 224, 178, 245, Theme.AccentGreen, AnchorStyles.Top | AnchorStyles.Left);
            _btnApplyUpdate.Enabled = false;
            _btnApplyUpdate.Click += delegate(object s, EventArgs e) { StartApplyUpdateAsync(); };
            statusCard.Controls.Add(_btnApplyUpdate);

            _tglAutoUpdateCheck = AddToggleRow(statusCard, 222, "Beim Start automatisch nach Updates suchen", "Prüft leise 4 Sekunden nach dem Start im Hintergrund auf neue Versionen", _settings.AutoCheckUpdates, Theme.AccentGreen);
            _tglAutoUpdateCheck.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoCheckUpdates = _tglAutoUpdateCheck.Checked; _settings.Save(); };

            // Card 2: Lokale Diagnose & Bug-Report (Opt-In)
            RoundedCard diagCard = new RoundedCard { Location = new Point(0, 336), Size = new Size(780, 148), AccentTopColor = Theme.AccentCyan };
            scroll.Controls.Add(diagCard);
            diagCard.Controls.Add(new Label { Text = "Diagnose-Aufzeichnung & Bug-Report (100 % lokal)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(18, 14), Size = new Size(520, 20), UseMnemonic = false });
            _tglDiagnostics = AddToggleRow(diagCard, 42, "Diagnose-Daten lokal aufzeichnen", "Speichert Hardware, Spiele-Pfade & Fehler lokal (niemals automatischer Upload)", _settings.DiagnosticsEnabled, Theme.AccentCyan);
            _tglDiagnostics.CheckedChanged += delegate(object s, EventArgs e)
            {
                _settings.DiagnosticsEnabled = _tglDiagnostics.Checked;
                _settings.DiagnosticsConsentAsked = true;
                _settings.Save();
                DiagnosticsManager.RecordingEnabled = _settings.DiagnosticsEnabled;
            };
            ModernButton btnExportDiag = CreateAnchoredBtn("Diagnose-Datei speichern", 18, 96, 214, Theme.AccentPurple, AnchorStyles.Top | AnchorStyles.Left);
            btnExportDiag.Click += delegate(object s, EventArgs e) { ExportDiagnosticsNow(); };
            diagCard.Controls.Add(btnExportDiag);

            ModernButton btnReportBug = CreateAnchoredBtn("Bug melden (GitHub Issues)", 242, 96, 230, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Left);
            btnReportBug.Click += delegate(object s, EventArgs e) { ReportBugOnGitHubAction(); };
            diagCard.Controls.Add(btnReportBug);

            Action layoutUpd = delegate()
            {
                int w = scroll.ContentWidth;
                foreach (Control c in scroll.Controls) if (c is Label) c.Width = Math.Max(200, w - c.Left);
                scroll.PlaceAt(statusCard, 0, 62); statusCard.Width = w; scroll.PlaceAt(diagCard, 0, 336); diagCard.Width = w;
                scroll.SuppressHorizontalScroll();
            };
            scroll.Resize += delegate(object s, EventArgs e) { layoutUpd(); };
            layoutUpd();
        }

        private void RunUpdateCheckAsync(bool silent)
        {
            string repo = AutoUpdater.ResolveEffectiveRepo(_settings.UpdateRepo);
            if (!silent && !IsDisposed)
            {
                _lblUpdateStatus.Text = "Suche nach neuen Updates...";
                _lblUpdateStatus.ForeColor = Theme.AccentCyan;
                _btnCheckUpdate.Enabled = false;
                _btnApplyUpdate.Enabled = false;
            }

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                UpdateCheckResult res = AutoUpdater.CheckForUpdate(repo);
                if (IsDisposed) return;
                try
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        _lastUpdateResult = res;
                        _btnCheckUpdate.Enabled = true;

                        if (!res.Success)
                        {
                            if (!silent)
                            {
                                _lblUpdateStatus.Text = "⚠  " + res.ErrorMessage;
                                _lblUpdateStatus.ForeColor = Theme.AccentAmber;
                            }
                            return;
                        }

                        if (res.UpdateAvailable)
                        {
                            _lblUpdateStatus.Text = string.Format("✓  Neues Update verfügbar: v{0}  (aktuell: v{1})", res.LatestVersion, AppInfo.CurrentVersion);
                            _lblUpdateStatus.ForeColor = Theme.AccentGreen;
                            _lblUpdateNotes.Text = "Neuerungen in v" + res.LatestVersion + ":\r\n" + res.Changelog;
                            _btnApplyUpdate.Text = "Jetzt auf v" + res.LatestVersion + " aktualisieren";
                            _btnApplyUpdate.Enabled = true;
                            _navButtons[11].Text = "Updates • NEU";
                            _navButtons[11].Invalidate();
                            if (_bellButton != null) { _bellButton.HasUpdate = true; _bellButton.Invalidate(); }
                            AddLog("Update verfügbar: TrueClose v" + res.LatestVersion + " auf GitHub gefunden.");
                            if (!_updatePopupShownThisSession)
                            {
                                _updatePopupShownThisSession = true;
                                ShowUpdatePromptDialog();
                            }
                            else
                            {
                                ShowToast("↓  TrueClose v" + res.LatestVersion + " verfügbar!", "Klicke auf die rote Glocke im Dashboard zum Aktualisieren.", Theme.AccentRed);
                            }
                        }
                        else if (!silent)
                        {
                            _lblUpdateStatus.Text = string.Format("✓  Du bist auf dem neuesten Stand (v{0}).", AppInfo.CurrentVersion);
                            _lblUpdateStatus.ForeColor = Theme.AccentGreen;
                            _lblUpdateNotes.Text = "Aktuelle Online-Version: v" + res.LatestVersion + "\r\n" + res.Changelog;
                            _btnApplyUpdate.Enabled = false;
                        }
                    }));
                }
                catch { }
            });
        }

        private void StartApplyUpdateAsync()
        {
            if (_lastUpdateResult == null || !_lastUpdateResult.Success || !_lastUpdateResult.UpdateAvailable) return;
            string slug = _lastUpdateResult.RepoSlug;
            string branch = _lastUpdateResult.Branch;
            string targetVer = _lastUpdateResult.LatestVersion;

            _btnApplyUpdate.Enabled = false;
            _btnCheckUpdate.Enabled = false;
            _lblUpdateStatus.Text = "Lade v" + targetVer + " herunter & kompiliere sicher im Hintergrund...";
            _lblUpdateStatus.ForeColor = Theme.AccentCyan;

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string swapBat;
                string err = AutoUpdater.DownloadCompileAndPrepareSwap(slug, branch, out swapBat);
                if (IsDisposed) return;

                BeginInvoke(new MethodInvoker(delegate()
                {
                    if (!string.IsNullOrEmpty(err))
                    {
                        _lblUpdateStatus.Text = "⚠  " + err;
                        _lblUpdateStatus.ForeColor = Theme.AccentRed;
                        _btnCheckUpdate.Enabled = true;
                        _btnApplyUpdate.Enabled = true;
                        AddLog("Update fehlgeschlagen: " + err);
                        return;
                    }

                    _lblUpdateStatus.Text = "✓  Update bereit! TrueClose startet in 1 Sekunde neu...";
                    _lblUpdateStatus.ForeColor = Theme.AccentGreen;
                    AddLog("Update auf v" + targetVer + " erfolgreich erstellt — starte neu...");

                    try
                    {
                        ProcessStartInfo psi = new ProcessStartInfo("cmd.exe", "/c \"" + swapBat + "\"");
                        psi.CreateNoWindow = true;
                        psi.UseShellExecute = false;
                        Process.Start(psi);
                        _forceExit = true;
                        Close();
                    }
                    catch (Exception ex)
                    {
                        _lblUpdateStatus.Text = "⚠  Neustart fehlgeschlagen: " + ex.Message;
                        _lblUpdateStatus.ForeColor = Theme.AccentRed;
                    }
                }));
            });
        }


        // --- UI HELPERS ---
        private ModernButton CreateAnchoredBtn(string text, int x, int y, int w, Color fill, AnchorStyles anchor)
        {
            return new ModernButton { Text = text, Location = new Point(x, y), Size = new Size(w, 36), FillColor = fill, HoverColor = ControlPaint.Light(fill, 0.14f), Anchor = anchor };
        }

        private void AddPageHeader(Control parent, string title, string subtitle)
        {
            bool isScroll = (parent is Panel && ((Panel)parent).AutoScroll);
            int x = isScroll ? 0 : 24; int y = isScroll ? 2 : 14;
            int initW = Math.Max(360, parent.ClientSize.Width - x - 24);
            AnchorStyles anc = isScroll ? (AnchorStyles.Top | AnchorStyles.Left) : (AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            parent.Controls.Add(new Label { Text = title, UseMnemonic = false, Font = Theme.FontHeader, ForeColor = Theme.TextPrimary, Location = new Point(x, y), Size = new Size(initW, 32), Anchor = anc });
            parent.Controls.Add(new Label { Text = subtitle, UseMnemonic = false, Font = Theme.FontReg9, ForeColor = Theme.TextSecondary, Location = new Point(x + 2, y + 34), Size = new Size(initW - 2, 20), Anchor = anc });
        }

        private void AddCardTitleWithHelp(Control card, string title, string subtitle, string helpTitle, string helpBody)
        {
            card.Controls.Add(new Label { Text = title, Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(card.Width - 62, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right });
            card.Controls.Add(new Label { Text = subtitle, Font = Theme.FontReg8, ForeColor = Theme.TextSecondary, Location = new Point(16, 32), Size = new Size(card.Width - 62, 16), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right });
            ModernButton helpBtn = new ModernButton { Text = "?", Size = new Size(26, 26), Location = new Point(card.Width - 38, 12), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(37, 47, 68), HoverColor = Theme.AccentBlue, CornerRadius = 13, Font = Theme.FontBold9 };
            helpBtn.Click += delegate(object s, EventArgs a) { ShowExplanation(helpTitle, helpBody); }; card.Controls.Add(helpBtn);
        }

        private void DisableMnemonicsRecursive(Control parent)
        {
            foreach (Control c in parent.Controls)
            {
                Label lbl = c as Label;
                if (lbl != null) lbl.UseMnemonic = false;
                if (c.HasChildren) DisableMnemonicsRecursive(c);
            }
        }

        private void ShowExplanation(string title, string body) { _lblOptExplainTitle.Text = "ℹ  " + title; _lblOptExplainBody.Text = body; }

        private RoundedCard CreateMetricCard(Control parent, string label, string iconKind, Color accent, out Label valueLbl)
        {
            RoundedCard c = new RoundedCard { Size = new Size(180, 90), AccentTopColor = accent }; parent.Controls.Add(c);
            c.Controls.Add(new MiniIconBox(iconKind, accent, 22) { Location = new Point(12, 10) });
            c.Controls.Add(new Label { Text = label, Font = Theme.FontBold75, ForeColor = Theme.TextSecondary, Location = new Point(40, 13), Size = new Size(128, 16), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });
            valueLbl = new Label { Text = "--", Font = Theme.FontMetric, ForeColor = Theme.TextPrimary, Location = new Point(12, 36), Size = new Size(156, 28), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
            c.Controls.Add(valueLbl); return c;
        }

        private ModernToggle AddToggleRow(Control parent, int y, string title, string desc, bool initial, Color activeColor)
        {
            parent.Controls.Add(new Label { Text = title, Font = Theme.FontBold9, ForeColor = Theme.TextPrimary, Location = new Point(16, y), Size = new Size(parent.Width - 90, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });
            parent.Controls.Add(new Label { Text = desc, Font = Theme.FontReg8, ForeColor = Theme.TextSecondary, Location = new Point(16, y + 17), Size = new Size(parent.Width - 90, 16), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });
            ModernToggle tgl = new ModernToggle { Location = new Point(parent.Width - 62, y + 5), Anchor = AnchorStyles.Top | AnchorStyles.Right, ActiveColor = activeColor, Checked = initial };
            parent.Controls.Add(tgl); return tgl;
        }

        private ModernToggle AddCompactToggleResponsive(Control parent, int x, int y, int width, string title, string onStatusText, string offStatusText, bool initial, Color activeColor, out Panel containerBox)
        {
            Panel box = new Panel { Location = new Point(x, y), Size = new Size(width, 56), BackColor = Theme.InputBg };
            parent.Controls.Add(box);
            box.Controls.Add(new Label { Text = title, ForeColor = Theme.TextPrimary, Font = Theme.FontBold85, Location = new Point(10, 6), Size = new Size(width - 66, 22), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false });
            Label lblState = new Label
            {
                Text = initial ? onStatusText : offStatusText,
                ForeColor = initial ? activeColor : Theme.TextSecondary,
                Font = Theme.FontBold75, Location = new Point(10, 29), Size = new Size(width - 66, 18),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, TextAlign = ContentAlignment.MiddleLeft, AutoEllipsis = true, UseMnemonic = false
            };
            box.Controls.Add(lblState);
            ModernToggle t = new ModernToggle { Location = new Point(width - 54, 16), Anchor = AnchorStyles.Top | AnchorStyles.Right, ActiveColor = activeColor, Checked = initial };
            t.CheckedChanged += delegate(object s, EventArgs e)
            {
                lblState.Text = t.Checked ? onStatusText : offStatusText;
                lblState.ForeColor = t.Checked ? activeColor : Theme.TextSecondary;
            };
            box.Controls.Add(t);
            containerBox = box;
            return t;
        }

        private void DrawAppRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _displayedApps.Count) return;
            ProcessSummary app = _displayedApps[e.Index];
            bool selected = (e.State & DrawItemState.Selected) != 0;
            Graphics g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias;
            using (SolidBrush bg = new SolidBrush(selected ? Color.FromArgb(37, 50, 74) : ((e.Index % 2 == 0) ? Theme.InputBg : Color.FromArgb(22, 27, 37))))
                g.FillRectangle(bg, e.Bounds);

            string tagText; Color badgeBg; Color badgeFg;
            switch (app.Status)
            {
                case AppStatus.Game: tagText = "SPIEL"; badgeBg = Color.FromArgb(49, 32, 84); badgeFg = Theme.AccentPurple; break;
                case AppStatus.Open: tagText = "OFFEN"; badgeBg = Color.FromArgb(18, 56, 44); badgeFg = Theme.AccentGreen; break;
                case AppStatus.Whitelisted: tagText = "SCHUTZ"; badgeBg = Color.FromArgb(24, 48, 86); badgeFg = Theme.AccentBlue; break;
                case AppStatus.Suspended: tagText = "ANGEHALTEN"; badgeBg = Color.FromArgb(72, 48, 16); badgeFg = Theme.AccentAmber; break;
                case AppStatus.Bloat: tagText = "BLOAT/TRAY"; badgeBg = Color.FromArgb(78, 22, 34); badgeFg = Theme.AccentRed; break;
                default: tagText = "HINTERGRUND"; badgeBg = Color.FromArgb(68, 26, 32); badgeFg = Theme.AccentRed; break;
            }

            Rectangle badgeRect = new Rectangle(e.Bounds.X + 10, e.Bounds.Y + 8, 96, 22);
            using (GraphicsPath bp = Theme.CreateRoundedRect(badgeRect, 6))
            using (SolidBrush bb = new SolidBrush(badgeBg)) g.FillPath(bb, bp);
            TextRenderer.DrawText(g, tagText, Theme.FontBold75, badgeRect, badgeFg, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            string title = string.Equals(app.DisplayName, app.Name, StringComparison.OrdinalIgnoreCase) ? app.DisplayName : string.Format("{0}  ({1})", app.DisplayName, app.Name);
            int rightEdge = e.Bounds.Right - 14; int ramW = 86; int cntW = 92;
            int nameW = Math.Max(140, (rightEdge - ramW - cntW - 12) - (e.Bounds.X + 118));

            TextRenderer.DrawText(g, title, Theme.FontBold95, new Rectangle(e.Bounds.X + 118, e.Bounds.Y, nameW, e.Bounds.Height), Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(g, string.Format("{0} Prozess(e)", app.Count), Theme.FontReg85, new Rectangle(rightEdge - ramW - cntW, e.Bounds.Y, cntW, e.Bounds.Height), Theme.TextSecondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
            TextRenderer.DrawText(g, app.FormatRam(), Theme.FontBold95, new Rectangle(rightEdge - ramW, e.Bounds.Y, ramW, e.Bounds.Height), app.RamKB >= 512000 ? Theme.AccentAmber : Theme.TextPrimary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter);
        }

        // --- LIFECYCLE ---
        private void SelectPage(int idx)
        {
            for (int i = 0; i < _pages.Length; i++) { _pages[i].Visible = (i == idx); _navButtons[i].Selected = (i == idx); _navButtons[i].Invalidate(); }
            if (idx == 1) RefreshRunningAppsList();
            if (idx == 2 && _games.Count == 0) RefreshGamesList();
            if (idx == 4 && _lastAudit == null) RunSystemAuditAsync();
            if (idx == 5) RefreshStressDrives();
            if (idx == 6) RefreshClipEngineStatus();
            if (idx == 7) { RefreshDrives(); RefreshPowerPlanDisplay(); RefreshStartupList(); }
            if (idx == 9) RefreshWhitelistUI();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyDarkTitleBar(Handle);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_KILL_ACTIVE, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.X);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_CLEAN_ALL, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.C);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_SAVE_CLIP, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.R);
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            if (_startMinimized) { _startMinimized = false; Hide(); NativeMethods.TrimSelfMemory(); }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_forceExit && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                Hide();
                NativeMethods.TrimSelfMemory(); // Instantly drop own RAM when closing to tray!
                return;
            }
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_KILL_ACTIVE);
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_CLEAN_ALL);
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_SAVE_CLIP);
            _cpuStressRunning = false;
            if (_stressUiTimer != null) _stressUiTimer.Stop();
            _gpuStressRunning = false;
            if (_gpuStressTimer != null) _gpuStressTimer.Stop();
            if (_gpuSampler != null) { _gpuSampler.Dispose(); _gpuSampler = null; }
            _monitorTimer.Stop(); _statsTimer.Stop(); _selfTrimTimer.Stop();
            if (_hud != null && !_hud.IsDisposed) _hud.Close();
            foreach (Image img in _gameIconCache.Values) { try { img.Dispose(); } catch { } } _gameIconCache.Clear();
            if (_trayIcon != null) { _trayIcon.Visible = false; _trayIcon.Dispose(); }
            base.OnFormClosing(e);
        }

        public void RestoreMainWindow()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate(); BringToFront();
            RefreshStatsAndHud();
            if (_pages[1].Visible) RefreshRunningAppsList();
        }

        // --- LOGIC ---
        private void UpdateStatusBadges(bool gameActive)
        {
            if (gameActive && _settings.GamingGuardEnabled)
            {
                _lblGameBadge.Text = "●  SPIEL GESCHÜTZT";
                _lblGameBadge.BackColor = Color.FromArgb(46, 28, 82); _lblGameBadge.ForeColor = Theme.AccentPurple;
                _trayIcon.Text = "TrueClose 5.9.1 — Spiel geschützt";
            }
            else if (_settings.AutoCloseEnabled)
            {
                _lblGameBadge.Text = _settings.StrictTaskbarGuard ? "●  ULTRA-CLEAN AKTIV" : "●  AUTO-X AKTIV";
                _lblGameBadge.BackColor = Color.FromArgb(18, 48, 38); _lblGameBadge.ForeColor = Theme.AccentGreen;
                _trayIcon.Text = "TrueClose 5.9.1 — Ultra-Light Aktiv";
            }
            else
            {
                _lblGameBadge.Text = "●  PAUSIERT";
                _lblGameBadge.BackColor = Color.FromArgb(68, 48, 18); _lblGameBadge.ForeColor = Theme.AccentAmber;
                _trayIcon.Text = "TrueClose 5.9.1 — Pausiert";
            }
        }

        private void UpdateHudVisibility()
        {
            bool fs = _settings.HideHudInFullscreen && NativeMethods.IsFullscreenGameRunning();
            if (_settings.ShowHudOverlay && !fs) { if (!_hud.Visible) _hud.Show(); }
            else { if (_hud.Visible) _hud.Hide(); }
        }

        private void RefreshStatsAndHud()
        {
            // Skip heavy stats work completely if both MainWindow and HUD are hidden!
            UpdateHudVisibility();
            if (!Visible && !_hud.Visible) return;

            int cpuPct = _cpuMon.GetCpuPercent();
            NativeMethods.MEMORYSTATUSEX mem = NativeMethods.GetMemoryInfo();
            int ramPct = (int)mem.dwMemoryLoad;

            int totalProcs; int bgCount; bool gameActive;
            _engine.GetLightweightHudCounts(_settings, out totalProcs, out bgCount, out gameActive);

            if (Visible)
            {
                double usedGB = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
                double totGB = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                _lblDashCpu.Text = cpuPct.ToString() + " %"; _barCpu.Value = cpuPct;
                _lblDashRam.Text = string.Format("{0}% ({1:F1}/{2:F0}G)", ramPct, usedGB, totGB); _barRam.Value = ramPct;
                _lblDashProcs.Text = string.Format("{0}  ({1} Bg)", totalProcs, bgCount);
                _lblDashFreed.Text = string.Format("{0}P • {1} MB", _sessionKilledProcs, _sessionFreedMB);
                _ramChart.PushSample(ramPct);
                UpdateStatusBadges(gameActive);
            }
            if (_hw.IsLaptop && _settings.LaptopBatterySaver)
            {
                bool nowBat = HardwareInfo.IsOnBatteryPower();
                if (!_batteryStateInit) { _lastOnBattery = nowBat; _batteryStateInit = true; }
                else if (nowBat != _lastOnBattery)
                {
                    _lastOnBattery = nowBat;
                    if (nowBat)
                    {
                        SetPowerPlan("381b4222-f694-41f0-9685-ff5bb260df2e", "Ausbalanciert (Laptop-Akku)");
                        AddLog("🔋 Laptop-Akkubetrieb erkannt: automatisch auf Ausbalanciert gewechselt.");
                    }
                    else
                    {
                        SetPowerPlan("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Höchstleistung (Netzteil)");
                        AddLog("⚡ Laptop-Netzteil erkannt: automatisch auf Höchstleistung gewechselt.");
                    }
                }
            }
            if (_hud.Visible) _hud.UpdateStats(_settings.AutoCloseEnabled, gameActive, cpuPct, ramPct, bgCount, totalProcs);
        }

        private volatile bool _appsRefreshing;

        private void RefreshRunningAppsList()
        {
            if (_appsRefreshing) return;
            _appsRefreshing = true;
            string filter = (_txtAppSearch != null ? (_txtAppSearch.Text ?? "") : "").Trim().ToLowerInvariant();
            if (_lblAppsSummary != null && _displayedApps.Count == 0) _lblAppsSummary.Text = "Lade Prozesse...";

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    int totalProcs; HashSet<uint> openPids;
                    List<ProcessSummary> all = _engine.GetRunningUserApps(_settings, out totalProcs, out openPids);
                    List<ProcessSummary> filtered = new List<ProcessSummary>();
                    int cleanableApps = 0; int cleanableProcs = 0; long totalKB = 0;

                    foreach (ProcessSummary a in all)
                    {
                        totalKB += a.RamKB;
                        if (a.Status == AppStatus.Background || a.Status == AppStatus.Suspended || a.Status == AppStatus.Bloat)
                        { cleanableApps++; cleanableProcs += a.Count; }
                        if (filter.Length == 0 || a.DisplayName.ToLowerInvariant().Contains(filter) || a.Name.ToLowerInvariant().Contains(filter))
                            filtered.Add(a);
                    }

                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            _displayedApps = filtered;
                            _listApps.BeginUpdate();
                            _listApps.Items.Clear();
                            foreach (ProcessSummary a in _displayedApps) _listApps.Items.Add(a.DisplayName);
                            _listApps.EndUpdate();
                            _lblAppsSummary.Text = string.Format("Windows-Prozesse: {0}  •  Aufräumbar: {1} Apps ({2} Proz.)  •  {3:F0} MB", totalProcs, cleanableApps, cleanableProcs, totalKB / 1024.0);
                        }));
                    }
                }
                catch { }
                finally { _appsRefreshing = false; }
            });
        }

        private void AddSelectedAppsToWhitelist()
        {
            int added = 0;
            foreach (int idx in _listApps.SelectedIndices)
                if (idx >= 0 && idx < _displayedApps.Count) { _settings.Whitelist.Add(_displayedApps[idx].Name); added++; }
            if (added > 0) { _settings.Save(); RefreshWhitelistUI(); RefreshRunningAppsList(); ShowToast("Schutzliste", string.Format("{0} App(s) geschützt.", added), Theme.AccentBlue); }
        }

        private void KillSelectedApps()
        {
            List<ProcessSummary> targets = new List<ProcessSummary>();
            foreach (int idx in _listApps.SelectedIndices)
                if (idx >= 0 && idx < _displayedApps.Count) targets.Add(_displayedApps[idx]);
            if (targets.Count == 0) return;

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                long freedKBTotal = 0; int procsTotal = 0; int remTotal = 0;
                foreach (ProcessSummary app in targets)
                {
                    long kb; int cnt; int rem;
                    _engine.ExecuteVerifiedKill(app.Name, app.ExePath, new HashSet<uint>(), out kb, out cnt, out rem);
                    freedKBTotal += kb; procsTotal += cnt; remTotal += rem;
                }
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        long mb = (long)Math.Round(freedKBTotal / 1024.0);
                        _sessionFreedMB += mb; _sessionKilledProcs += procsTotal;
                        _settings.LifetimeFreedMB += mb; _settings.LifetimeKilledProcesses += procsTotal; _settings.Save();
                        RefreshRunningAppsList(); RefreshStatsAndHud();
                        string title = remTotal == 0 ? string.Format("✓  {0} Prozess(e) komplett beendet", procsTotal) : string.Format("⚠  {0} beendet, {1} Restprozess(e) noch da", procsTotal, remTotal);
                        ShowToast(title, string.Format("~{0:F1} MB RAM freigegeben", freedKBTotal / 1024.0), remTotal == 0 ? Theme.AccentGreen : Theme.AccentAmber);
                    }));
                }
            });
        }

        private void CleanBackgroundApps(bool refreshList)
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                NativeMethods.MEMORYSTATUSEX memBefore = NativeMethods.GetMemoryInfo();
                long beforeUsedMB = (long)(memBefore.ullTotalPhys - memBefore.ullAvailPhys) / (1024 * 1024);

                int procsBefore; HashSet<uint> openPids;
                List<ProcessSummary> apps = _engine.GetRunningUserApps(_settings, out procsBefore, out openPids);

                long totalFreedKB = 0; int totalKilledProcs = 0; int totalKilledApps = 0; int totalRemaining = 0;
                List<string> killedNames = new List<string>();
                HashSet<string> processedFamilies = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

                foreach (ProcessSummary app in apps)
                {
                    if (app.Status == AppStatus.Background || app.Status == AppStatus.Suspended || app.Status == AppStatus.Bloat)
                    {
                        if (processedFamilies.Contains(app.DisplayName)) continue;
                        processedFamilies.Add(app.DisplayName);

                        long kb; int cnt; int rem;
                        _engine.ExecuteVerifiedKill(app.Name, app.ExePath, openPids, out kb, out cnt, out rem);
                        if (cnt > 0) { totalFreedKB += kb; totalKilledProcs += cnt; totalKilledApps++; killedNames.Add(app.DisplayName); }
                        totalRemaining += rem;
                    }
                }

                int trimmed; long b2; long a2;
                _engine.BoostWorkingSetRam(out trimmed, out b2, out a2);

                NativeMethods.MEMORYSTATUSEX memAfter = NativeMethods.GetMemoryInfo();
                long afterUsedMB = (long)(memAfter.ullTotalPhys - memAfter.ullAvailPhys) / (1024 * 1024);
                int procsAfter = NativeMethods.TakeProcessSnapshot().Count;
                long realDropMB = Math.Max((long)Math.Round(totalFreedKB / 1024.0), beforeUsedMB - afterUsedMB);

                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        _sessionFreedMB += realDropMB; _sessionKilledProcs += totalKilledProcs;
                        _settings.LifetimeFreedMB += realDropMB; _settings.LifetimeKilledProcesses += totalKilledProcs; _settings.Save();
                        if (refreshList) RefreshRunningAppsList();
                        RefreshStatsAndHud();

                        string summary = string.Format("Ultra-Clean: Prozesse {0} → {1} (-{2} beendet)  •  RAM {3:F2} → {4:F2} GB (-{5} MB frei)",
                            procsBefore, procsAfter, totalKilledProcs, beforeUsedMB / 1024.0, afterUsedMB / 1024.0, realDropMB);
                        _lblImpactSummary.Text = summary; _lblLastConfirm.Text = "✓  " + summary;
                        AddLog(summary + (killedNames.Count > 0 ? " [" + string.Join(", ", killedNames.ToArray()) + "]" : ""));

                        ShowToast(
                            string.Format("✓  Prozesse: {0} → {1} ({2} Apps weg)", procsBefore, procsAfter, totalKilledApps),
                            string.Format("RAM: {0:F2} → {1:F2} GB (-{2} MB frei • {3} Reste)", beforeUsedMB / 1024.0, afterUsedMB / 1024.0, realDropMB, totalRemaining),
                            totalRemaining == 0 ? Theme.AccentGreen : Theme.AccentAmber
                        );
                    }));
                }
            });
        }

        private void RunGamingTurbo()
        {
            ActivateUltimatePowerPlan();
            CleanBackgroundApps(Visible && _pages[1].Visible);
            AddLog("⚡ Gaming-Turbo aktiviert: Ultimative Leistung + verifizierte Hintergrund-Bereinigung + RAM-Trim.");
        }

        private void RunRamBoost()
        {
            _lblImpactSummary.Text = "Optimiere Arbeitsspeicher (Working-Set Trim)...";
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                int count; long beforeMB; long afterMB;
                long freed = _engine.BoostWorkingSetRam(out count, out beforeMB, out afterMB);
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        _sessionFreedMB += freed; _settings.LifetimeFreedMB += freed; _settings.Save();
                        string msg = string.Format("RAM-Boost: {0:F2} GB → {1:F2} GB (-{2} MB sofort frei, {3} Prozesse getrimmt)", beforeMB / 1024.0, afterMB / 1024.0, freed, count);
                        _lblImpactSummary.Text = msg; _lblLastConfirm.Text = "✓  " + msg; AddLog(msg);
                        RefreshStatsAndHud();
                        ShowToast("✓  RAM-Boost abgeschlossen", string.Format("{0:F2} → {1:F2} GB (-{2} MB frei)", beforeMB / 1024.0, afterMB / 1024.0, freed), Theme.AccentPurple);
                    }));
                }
            });
        }

        // --- GAMES HUB (100% ASYNC) ---
        private volatile bool _gamesScanning;

        private void RefreshGamesList()
        {
            if (_gamesScanning) return;
            _gamesScanning = true;
            if (_lblGameDetailTitle != null && _games.Count == 0) _lblGameDetailTitle.Text = "Scanne installierte Spiele...";

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    List<GameEntry> scanned = GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            _games = scanned;
                            _listGames.BeginUpdate();
                            _listGames.Items.Clear();
                            foreach (GameEntry g in _games) _listGames.Items.Add(g.Name);
                            _listGames.EndUpdate();
                            if (_games.Count > 0) _listGames.SelectedIndex = 0;
                            else _lblGameDetailTitle.Text = "Keine Spiele erkannt — nutze '+ Spiel (.exe)'";
                        }));
                    }
                }
                catch { }
                finally { _gamesScanning = false; }
            });
        }

        private void OnGameSelectionChanged()
        {
            int idx = _listGames.SelectedIndex;
            if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx];
            _loadingGameSelection = true;
            try
            {
                _lblGameDetailTitle.Text = g.Name;
                string livePrio; bool running = GameScanner.IsGameCurrentlyRunning(g, out livePrio);
                string statusTxt = running ? ("● Läuft gerade (Windows CPU-Prio: " + livePrio + ")") : "Bereit";
                _lblGameDetailInfo.Text = string.Format("Plattform: {0}   •   Status: {1}\nPfad: {2}", g.Source, statusTxt, g.ExePath ?? g.InstallDir);
                _lblGameDetailInfo.ForeColor = running ? Theme.AccentGreen : Theme.TextSecondary;

                _tglGameGpuHigh.Checked = GameScanner.IsHighPerfGpuSet(g.ExePath);
                _tglGameFsOpt.Checked = GameScanner.IsFullscreenOptDisabled(g.ExePath);
                _tglGameCpuPrio.Checked = _settings.AutoGamePriority || _settings.HighPriorityGames.Contains(g.Name);

                int launches = 0; _settings.GameLaunchCounts.TryGetValue(g.Name, out launches);
                string lastP; _settings.GameLastPlayed.TryGetValue(g.Name, out lastP);
                _lblGamePlayStats.Text = string.Format("Turbo-Starts: {0}   •   Zuletzt gestartet: {1}", launches, string.IsNullOrEmpty(lastP) ? "noch nicht über TrueClose" : lastP);

                string drive = (!string.IsNullOrEmpty(g.InstallDir) && g.InstallDir.Length >= 2) ? g.InstallDir.Substring(0, 2).ToUpperInvariant() : "-";
                double cachedGB;
                if (_gameSizeCache.TryGetValue(g.Name, out cachedGB))
                {
                    _lblGameSizeInfo.Text = string.Format("Installationsgröße: {0:F1} GB   •   Laufwerk: {1}", cachedGB, drive);
                }
                else
                {
                    _lblGameSizeInfo.Text = "Berechne Installationsgröße auf Laufwerk " + drive + "...";
                    string targetName = g.Name;
                    string targetDir = g.InstallDir;
                    ThreadPool.QueueUserWorkItem(delegate(object st)
                    {
                        double gb = GameScanner.EstimateInstallSizeGB(targetDir);
                        if (gb > 0) _gameSizeCache[targetName] = gb;
                        if (!IsDisposed)
                        {
                            BeginInvoke(new MethodInvoker(delegate()
                            {
                                if (_listGames.SelectedIndex >= 0 && _listGames.SelectedIndex < _games.Count && _games[_listGames.SelectedIndex].Name == targetName)
                                {
                                    _lblGameSizeInfo.Text = gb > 0
                                        ? string.Format("Installationsgröße: {0:F1} GB   •   Laufwerk: {1}", gb, drive)
                                        : ("Laufwerk: " + drive + "  •  Größe nicht auslesbar");
                                }
                            }));
                        }
                    });
                }
            }
            finally { _loadingGameSelection = false; }
        }

        private void OnGameBoosterToggled()
        {
            if (_loadingGameSelection) return;
            int idx = _listGames.SelectedIndex;
            if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx];

            GameScanner.SetHighPerfGpu(g.ExePath, _tglGameGpuHigh.Checked);
            g.IsBoostedCached = _tglGameGpuHigh.Checked;
            GameScanner.SetFullscreenOptDisabled(g.ExePath, _tglGameFsOpt.Checked);
            if (_tglGameCpuPrio.Checked) _settings.HighPriorityGames.Add(g.Name);
            else _settings.HighPriorityGames.Remove(g.Name);
            _settings.Save();

            _listGames.Invalidate();
            _lblRecApplyStatus.Text = "✓ Gespeichert für " + g.Name + ": GPU-Höchstleistung=" + (_tglGameGpuHigh.Checked ? "AN" : "AUS") + "  •  Vollbild-Opt.=" + (_tglGameFsOpt.Checked ? "AUS" : "Standard") + "  •  CPU-Prio=" + (_tglGameCpuPrio.Checked ? "HOCH" : "Normal");
            _lblRecApplyStatus.ForeColor = Theme.AccentGreen;
            AddLog("Spiele-Booster aktualisiert für " + g.Name);
        }

        private void BoostAndLaunchSelectedGame()
        {
            int idx = _listGames.SelectedIndex; if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx];
            RunGamingTurbo();

            int c = 0; _settings.GameLaunchCounts.TryGetValue(g.Name, out c);
            _settings.GameLaunchCounts[g.Name] = c + 1;
            _settings.GameLastPlayed[g.Name] = DateTime.Now.ToString("dd.MM.yyyy HH:mm");
            _settings.Save();
            OnGameSelectionChanged();

            try
            {
                if (!string.IsNullOrEmpty(g.LaunchUri)) Process.Start(new ProcessStartInfo(g.LaunchUri) { UseShellExecute = true });
                else if (!string.IsNullOrEmpty(g.ExePath) && File.Exists(g.ExePath)) Process.Start(new ProcessStartInfo(g.ExePath) { WorkingDirectory = Path.GetDirectoryName(g.ExePath), UseShellExecute = true });
                AddLog("Spiel mit Gaming-Turbo gestartet: " + g.Name);
                if (_settings.AutoGamePriority || _settings.HighPriorityGames.Contains(g.Name))
                {
                    string watchExe = !string.IsNullOrEmpty(g.ExePath) ? Path.GetFileNameWithoutExtension(g.ExePath) : "";
                    if (!string.IsNullOrEmpty(watchExe))
                    {
                        ThreadPool.QueueUserWorkItem(delegate(object st)
                        {
                            for (int sec = 0; sec < 25; sec++)
                            {
                                Thread.Sleep(1000);
                                try
                                {
                                    Process[] ps = Process.GetProcessesByName(watchExe);
                                    if (ps.Length > 0)
                                    {
                                        foreach (Process gp in ps) { try { gp.PriorityClass = ProcessPriorityClass.High; } catch { } gp.Dispose(); }
                                        break;
                                    }
                                }
                                catch { }
                            }
                        });
                    }
                }
            }
            catch { ShowToast("Start fehlgeschlagen", "Konnte " + g.Name + " nicht direkt starten.", Theme.AccentAmber); }
        }

        private void AddCustomGameExe()
        {
            using (OpenFileDialog ofd = new OpenFileDialog { Title = "Spiel-Datei (.exe) auswählen", Filter = "Spiele (*.exe)|*.exe" })
            {
                if (ofd.ShowDialog() == DialogResult.OK && !_settings.CustomGameExes.Contains(ofd.FileName))
                {
                    string exe = ofd.FileName;
                    _settings.CustomGameExes.Add(exe);
                    _settings.Save();
                    string gName = Path.GetFileNameWithoutExtension(exe);
                    GameEntry ge = new GameEntry { Name = gName, Source = "Manuell", InstallDir = Path.GetDirectoryName(exe), ExePath = exe, IsBoostedCached = GameScanner.IsHighPerfGpuSet(exe) };
                    GameScanner.DetectGameConfig(ge);
                    ge.IconPath = GameScanner.FindBestGameIconPath(ge);
                    GetGameIconCached(ge); // Immediately warm icon cache so logo appears at once!
                    _games.Add(ge);
                    _games = _games.OrderBy(x => x.Name).ToList();
                    _listGames.BeginUpdate();
                    _listGames.Items.Clear();
                    foreach (GameEntry item in _games) _listGames.Items.Add(item.Name);
                    _listGames.EndUpdate();
                    int newIdx = _games.FindIndex(x => string.Equals(x.ExePath, exe, StringComparison.OrdinalIgnoreCase));
                    if (newIdx >= 0) _listGames.SelectedIndex = newIdx;
                    ShowToast("✓ Spiel hinzugefügt", gName + " inkl. Logo zur Spiele-Zentrale hinzugefügt.", Theme.AccentGreen);
                }
            }
        }

        // --- OPTIMIZE ---
        private void RefreshDrives()
        {
            _cmbDrives.Items.Clear();
            foreach (DriveInfo d in DriveInfo.GetDrives())
                if (d.DriveType == DriveType.Fixed && d.IsReady)
                    _cmbDrives.Items.Add(string.Format("{0}  ({1} • {2})", d.Name.TrimEnd('\\'), string.IsNullOrEmpty(d.VolumeLabel) ? "Lokaler Datenträger" : d.VolumeLabel, d.DriveFormat));
            if (_cmbDrives.Items.Count > 0) _cmbDrives.SelectedIndex = 0;
        }

        private void UpdateSelectedDriveInfo()
        {
            if (_cmbDrives.SelectedItem == null) return;
            try
            {
                DriveInfo d = new DriveInfo(_cmbDrives.SelectedItem.ToString().Substring(0, 2) + "\\");
                double tot = d.TotalSize / (1024.0 * 1024.0 * 1024.0); double free = d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                int pct = tot > 0 ? (int)Math.Round((tot - free) * 100.0 / tot) : 0;
                _lblDriveStats.Text = string.Format("Belegt: {0:F1} GB / {1:F1} GB  ({2:F1} GB frei)", tot - free, tot, free);
                _barDrive.Value = pct; _barDrive.BarColor = pct >= 85 ? Theme.AccentRed : (pct >= 70 ? Theme.AccentAmber : Theme.AccentCyan);
            }
            catch { }
        }

        private void OptimizeSelectedDrive()
        {
            if (_cmbDrives.SelectedItem == null) return;
            string drive = _cmbDrives.SelectedItem.ToString().Substring(0, 2);
            try
            {
                Process.Start(new ProcessStartInfo
                {
                    FileName = "cmd.exe",
                    Arguments = string.Format("/c title TrueClose Festplatten-Optimierung ({0}) && echo Starte sichere Windows-Optimierung (SSD TRIM / HDD Defrag) fuer {0}... && echo. && defrag.exe {0} /O /U /V && echo. && echo Fertig! Taste druecken. && pause >nul", drive),
                    Verb = "runas", UseShellExecute = true
                });
                AddLog("Festplatten-Optimierung für Laufwerk " + drive + " gestartet.");
            }
            catch { ShowToast("Abgebrochen", "Administrator-Bestätigung wurde abgebrochen.", Theme.AccentAmber); }
        }

        private void CleanTempFiles()
        {
            ShowToast("Bereinige Temp...", "Lösche temporäre Dateien im Hintergrund...", Theme.AccentCyan);
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                long freedMB = CleanFolderSafe(Path.GetTempPath()) / (1024 * 1024);
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        AddLog(string.Format("Temp-Ordner bereinigt (~{0} MB frei)", freedMB));
                        UpdateSelectedDriveInfo();
                        ShowToast("✓  Temp-Dateien bereinigt", string.Format("~{0} MB Speicherplatz frei", freedMB), Theme.AccentGreen);
                    }));
                }
            });
        }

        private void CleanShaderCache()
        {
            ShowToast("Leere Shader-Cache...", "Entferne veraltete DirectX/AMD/NVIDIA-Shader...", Theme.AccentAmber);
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                long freed = 0;
                foreach (string d in new string[] { Path.Combine(la, "D3DSCache"), Path.Combine(la, @"AMD\DxCache"), Path.Combine(la, @"AMD\DxcCache"), Path.Combine(la, @"NVIDIA\DXCache"), Path.Combine(la, @"NVIDIA\GLCache") })
                    freed += CleanFolderSafe(d);
                long mb = freed / (1024 * 1024);
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        AddLog(string.Format("Shader-Cache geleert (~{0} MB frei)", mb));
                        UpdateSelectedDriveInfo();
                        ShowToast("✓  Shader-Cache geleert", string.Format("~{0} MB veraltete Shader entfernt", mb), Theme.AccentAmber);
                    }));
                }
            });
        }

        private long CleanFolderSafe(string path)
        {
            long freed = 0; if (!Directory.Exists(path)) return 0;
            try
            {
                foreach (string f in Directory.GetFiles(path, "*", SearchOption.TopDirectoryOnly))
                    try { FileInfo fi = new FileInfo(f); long len = fi.Length; fi.Delete(); freed += len; } catch { }
                foreach (string d in Directory.GetDirectories(path))
                    try { long sz = GetDirSizeSafe(d); Directory.Delete(d, true); freed += sz; } catch { }
            }
            catch { }
            return freed;
        }

        private long GetDirSizeSafe(string path)
        {
            long sum = 0;
            try { foreach (string f in Directory.GetFiles(path, "*", SearchOption.AllDirectories)) try { sum += new FileInfo(f).Length; } catch { } }
            catch { }
            return sum;
        }

        private void EmptyRecycleBin()
        {
            IntPtr h = Handle;
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    NativeMethods.SHEmptyRecycleBin(h, null, 7);
                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            AddLog("Papierkorb geleert.");
                            UpdateSelectedDriveInfo();
                            ShowToast("✓  Papierkorb geleert", "Speicherplatz freigegeben.", Theme.AccentGreen);
                        }));
                    }
                }
                catch { }
            });
        }

        private void FlushDnsCache()
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    using (Process pr = Process.Start(new ProcessStartInfo("ipconfig.exe", "/flushdns") { CreateNoWindow = true, UseShellExecute = false })) pr.WaitForExit(3000);
                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            AddLog("DNS-Cache geleert.");
                            ShowToast("✓  DNS-Cache geleert", "Netzwerk-Zwischenspeicher zurückgesetzt.", Theme.AccentCyan);
                        }));
                    }
                }
                catch { }
            });
        }

        private void RestartExplorer()
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    foreach (Process p in Process.GetProcessesByName("explorer")) { try { p.Kill(); } catch { } finally { p.Dispose(); } }
                    Thread.Sleep(400); Process.Start("explorer.exe");
                    if (!IsDisposed) BeginInvoke(new MethodInvoker(delegate() { AddLog("Windows-Explorer neu geladen."); }));
                }
                catch { }
            });
        }

        private void RefreshPowerPlanDisplay()
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string label = "Aktiv: Standard";
                try
                {
                    using (Process pr = Process.Start(new ProcessStartInfo("powercfg.exe", "/getactivescheme") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }))
                    {
                        string outStr = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(2000);
                        int p1 = outStr.IndexOf('('); int p2 = outStr.LastIndexOf(')');
                        if (p1 >= 0 && p2 > p1) label = "Aktiv: " + outStr.Substring(p1 + 1, p2 - p1 - 1);
                    }
                }
                catch { }
                if (!IsDisposed) BeginInvoke(new MethodInvoker(delegate() { if (_lblPowerPlan != null) _lblPowerPlan.Text = label; }));
            });
        }

        private void SetPowerPlan(string guid, string friendlyName)
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    using (Process pr = Process.Start(new ProcessStartInfo("powercfg.exe", "/setactive " + guid) { CreateNoWindow = true, UseShellExecute = false })) pr.WaitForExit(2000);
                    if (!IsDisposed)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            RefreshPowerPlanDisplay();
                            AddLog("Energieprofil: " + friendlyName);
                            ShowToast("✓  Energieprofil", "Aktiv: " + friendlyName, Theme.AccentBlue);
                        }));
                    }
                }
                catch { }
            });
        }

        private void ActivateUltimatePowerPlan()
        {
            ThreadPool.QueueUserWorkItem(delegate(object st) { ActivateUltimatePowerPlanWorker(false); });
        }

        private void ActivateUltimatePowerPlanWorker(bool silent)
        {
            try
            {
                // First check if an Ultimate Performance plan ALREADY exists (prevents creating duplicate plans!)
                string existingGuid = null;
                using (Process listPr = Process.Start(new ProcessStartInfo("powercfg.exe", "/list") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }))
                {
                    string listOut = listPr.StandardOutput.ReadToEnd();
                    listPr.WaitForExit(2000);
                    foreach (string rawLine in listOut.Replace("\r\n", "\n").Split('\n'))
                    {
                        if (rawLine.IndexOf("Ultimative Leistung", StringComparison.OrdinalIgnoreCase) >= 0 ||
                            rawLine.IndexOf("Ultimate Performance", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Match gm = Regex.Match(rawLine, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                            if (gm.Success) { existingGuid = gm.Value; break; }
                        }
                    }
                }

                string targetGuid = existingGuid;
                if (string.IsNullOrEmpty(targetGuid))
                {
                    targetGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
                    using (Process dupPr = Process.Start(new ProcessStartInfo("powercfg.exe", "-duplicatescheme " + targetGuid) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }))
                    {
                        string txt = dupPr.StandardOutput.ReadToEnd(); dupPr.WaitForExit(2000);
                        Match gm = Regex.Match(txt, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                        if (gm.Success) targetGuid = gm.Value;
                    }
                }

                using (Process setPr = Process.Start(new ProcessStartInfo("powercfg.exe", "/setactive " + targetGuid) { CreateNoWindow = true, UseShellExecute = false }))
                {
                    setPr.WaitForExit(2000);
                    if (setPr.ExitCode != 0)
                    {
                        using (Process fb = Process.Start(new ProcessStartInfo("powercfg.exe", "/setactive 8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c") { CreateNoWindow = true, UseShellExecute = false }))
                            fb.WaitForExit(2000);
                    }
                }

                if (!silent && !IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        RefreshPowerPlanDisplay();
                        AddLog("Energieprofil: Ultimative Leistung");
                        ShowToast("✓  Energieprofil", "Aktiv: Ultimative Leistung", Theme.AccentPurple);
                    }));
                }
            }
            catch
            {
                if (!silent) SetPowerPlan("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Höchstleistung");
            }
        }

        private void RefreshStartupList()
        {
            _startupItems.Clear(); _listStartup.Items.Clear();
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                    if (key != null)
                        foreach (string name in key.GetValueNames())
                            if (!string.Equals(name, "TrueClose", StringComparison.OrdinalIgnoreCase))
                                _startupItems.Add(new StartupItem { Name = name, Command = Convert.ToString(key.GetValue(name)), Enabled = true });
                using (RegistryKey dis = Registry.CurrentUser.OpenSubKey(@"Software\TrueClose\DisabledStartup", false))
                    if (dis != null)
                        foreach (string name in dis.GetValueNames())
                            _startupItems.Add(new StartupItem { Name = name, Command = Convert.ToString(dis.GetValue(name)), Enabled = false });
            }
            catch { }
            foreach (StartupItem it in _startupItems)
                _listStartup.Items.Add(string.Format("{0} {1,-24}  {2}", it.Enabled ? "[AKTIV]" : "[AUS]  ", it.Name, it.Command));
        }

        private void ToggleSelectedStartup()
        {
            int idx = _listStartup.SelectedIndex; if (idx < 0 || idx >= _startupItems.Count) return;
            StartupItem it = _startupItems[idx];
            try
            {
                if (it.Enabled)
                {
                    using (RegistryKey dis = Registry.CurrentUser.CreateSubKey(@"Software\TrueClose\DisabledStartup")) if (dis != null) dis.SetValue(it.Name, it.Command, RegistryValueKind.String);
                    using (RegistryKey run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)) if (run != null) run.DeleteValue(it.Name, false);
                    AddLog("Autostart deaktiviert: " + it.Name);
                }
                else
                {
                    using (RegistryKey run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true)) if (run != null) run.SetValue(it.Name, it.Command, RegistryValueKind.String);
                    using (RegistryKey dis = Registry.CurrentUser.OpenSubKey(@"Software\TrueClose\DisabledStartup", true)) if (dis != null) dis.DeleteValue(it.Name, false);
                    AddLog("Autostart wieder aktiviert: " + it.Name);
                }
            }
            catch { }
            RefreshStartupList();
        }

        private void AddWhitelistEntry(string raw)
        {
            string clean = (raw ?? "").Trim();
            if (clean.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) clean = clean.Substring(0, clean.Length - 4);
            if (clean.Length == 0) return;
            _settings.Whitelist.Add(clean); _settings.Save(); RefreshWhitelistUI(); AddLog("Geschützt: " + clean);
        }

        private void RefreshWhitelistUI() { _listWhitelist.Items.Clear(); foreach (string item in _settings.Whitelist.OrderBy(x => x)) _listWhitelist.Items.Add(item); }

        private void ShowToast(string title, string subtitle, Color accent) { try { new ToastOverlayForm(title, subtitle, accent).Show(); } catch { } }

        private void AddLog(string message)
        {
            _listLog.Items.Insert(0, string.Format("[{0}]  {1}", DateTime.Now.ToString("HH:mm:ss"), message));
            while (_listLog.Items.Count > 150) _listLog.Items.RemoveAt(_listLog.Items.Count - 1);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            NativeMethods.SetProcessDPIAware();
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.BelowNormal; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            bool createdNew;
            using (Mutex mutex = new Mutex(true, @"Local\TrueClose_SingleInstance_Mutex", out createdNew))
            {
                EventWaitHandle showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\TrueClose_ShowWindow_Event");
                if (!createdNew) { showEvent.Set(); showEvent.Dispose(); return; }

                bool startMinimized = false;
                if (args != null) foreach (string a in args) if (string.Equals(a, "--minimized", StringComparison.OrdinalIgnoreCase)) startMinimized = true;

                MainForm form = new MainForm(startMinimized);
                Thread listener = new Thread(delegate()
                {
                    while (!form.IsDisposed)
                        if (showEvent.WaitOne(500) && !form.IsDisposed && form.IsHandleCreated)
                            try { form.BeginInvoke(new MethodInvoker(delegate() { form.RestoreMainWindow(); })); } catch { }
                });
                listener.IsBackground = true; listener.Start();

                Application.Run(form);
                showEvent.Dispose();
            }
        }
    }
}
