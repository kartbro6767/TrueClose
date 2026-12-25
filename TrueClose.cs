using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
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
        public const string CurrentVersion = "4.4.0";
        public const string DefaultUpdateRepo = "kartbro6767/TrueClose";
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

        public static void TrimSelfMemory()
        {
            try
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Optimized, false);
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

        public static HardwareInfo Detect()
        {
            HardwareInfo hw = new HardwareInfo { CpuName = "Unbekannte CPU", GpuName = "Unbekannte GPU", GpuVramGB = 4, GpuTier = 2 };
            try
            {
                using (RegistryKey cpuKey = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", false))
                    if (cpuKey != null) { string cn = Convert.ToString(cpuKey.GetValue("ProcessorNameString")); if (!string.IsNullOrEmpty(cn)) hw.CpuName = cn.Trim(); }
            }
            catch { }

            try
            {
                ulong bestVram = 0; string bestGpu = null;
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
                                    if (bestGpu == null || vram > bestVram) { bestVram = vram; bestGpu = desc.Trim(); }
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
        public static List<GameEntry> ScanAllGames(List<string> customExes)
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
                        GameEntry ge = new GameEntry
                        {
                            Name = gName,
                            Source = "Manuell",
                            InstallDir = Path.GetDirectoryName(exe),
                            ExePath = exe
                        };
                        DetectGameConfig(ge);
                        found[gName] = ge;
                    }
                }
            }
            return found.Values.OrderBy(g => g.Name).ToList();
        }

        public static void DetectGameConfig(GameEntry ge)
        {
            ge.ConfigType = "DirectX";
            ge.ConfigPath = null;

            string lowName = (ge.Name ?? "").ToLowerInvariant();
            string lowExe = (ge.ExePath ?? "").ToLowerInvariant();
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

            // 1. ROBLOX (GlobalBasicSettings_13.xml + ClientAppSettings.json across all version dirs & Bloxstrap)
            if (lowName.Contains("roblox") || lowExe.Contains("robloxplayerbeta"))
            {
                ge.ConfigType = "Roblox";
                string gbs = Path.Combine(localApp, @"Roblox\GlobalBasicSettings_13.xml");
                ge.ConfigPath = gbs;
                return;
            }

            // 2. COUNTER-STRIKE 2 / SOURCE
            if (ge.AppId == "730" || lowName.Contains("counter-strike") || lowExe.Contains("cs2.exe"))
            {
                string csCfg = FindCs2CfgDir(ge.InstallDir);
                if (!string.IsNullOrEmpty(csCfg))
                {
                    ge.ConfigType = "Source";
                    ge.ConfigPath = csCfg;
                    return;
                }
            }

            // 3. ASSETTO CORSA COMPETIZIONE (videoSettings.json)
            if (lowName.Contains("competizione") || lowExe.Contains("ac2-win64-shipping"))
            {
                string accJson = Path.Combine(docs, @"Assetto Corsa Competizione\Config\videoSettings.json");
                if (File.Exists(accJson))
                {
                    ge.ConfigType = "ACC";
                    ge.ConfigPath = accJson;
                    return;
                }
            }

            // 4. ASSETTO CORSA (video.ini)
            if ((lowName == "assetto corsa" || (lowName.Contains("assetto corsa") && !lowName.Contains("evo") && !lowName.Contains("rally") && !lowName.Contains("competizione"))) || lowExe.EndsWith(@"\acs.exe"))
            {
                string acIni = Path.Combine(docs, @"Assetto Corsa\cfg\video.ini");
                if (File.Exists(acIni))
                {
                    ge.ConfigType = "AssettoCorsa";
                    ge.ConfigPath = acIni;
                    return;
                }
            }

            // 5. BEAMNG.DRIVE (settings.json)
            if (lowName.Contains("beamng") || lowExe.Contains("beamng"))
            {
                string bngJson = FindBeamNgSettings(localApp);
                if (!string.IsNullOrEmpty(bngJson))
                {
                    ge.ConfigType = "BeamNG";
                    ge.ConfigPath = bngJson;
                    return;
                }
            }

            // 6. ROCKET LEAGUE (TASystemSettings.ini)
            if (lowName.Contains("rocket league") || lowExe.Contains("rocketleague.exe"))
            {
                string rlIni = Path.Combine(docs, @"My Games\Rocket League\TAGame\Config\TASystemSettings.ini");
                if (File.Exists(rlIni))
                {
                    ge.ConfigType = "RocketLeague";
                    ge.ConfigPath = rlIni;
                    return;
                }
            }

            // 7. EURO TRUCK SIMULATOR 2 / AMERICAN TRUCK SIMULATOR (config.cfg)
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

            // 8. UNREAL ENGINE (Fortnite, Valorant, Delta Force, Hogwarts Legacy, Ready or Not, Bodycam, etc.)
            string ueIni = FindUnrealConfigDeep(ge.Name, ge.InstallDir);
            if (!string.IsNullOrEmpty(ueIni))
            {
                ge.ConfigType = "Unreal";
                ge.ConfigPath = ueIni;
                return;
            }
        }

        private static string FindBeamNgSettings(string localApp)
        {
            try
            {
                string root = Path.Combine(localApp, "BeamNG.drive");
                if (!Directory.Exists(root)) return null;
                string latest = Path.Combine(root, @"latest\settings\settings.json");
                if (File.Exists(latest)) return latest;
                string best = null; DateTime bestTime = DateTime.MinValue;
                foreach (string d in Directory.GetDirectories(root))
                {
                    string cand = Path.Combine(d, @"settings\settings.json");
                    if (File.Exists(cand))
                    {
                        DateTime wt = File.GetLastWriteTimeUtc(cand);
                        if (wt > bestTime) { bestTime = wt; best = cand; }
                    }
                }
                return best;
            }
            catch { return null; }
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
                    {
                        if (File.Exists(Path.Combine(d, "RobloxPlayerBeta.exe"))) dirs.Add(d);
                    }
                }
                catch { }
            }
            return dirs;
        }

        private static void ScanSteam(Dictionary<string, GameEntry> found)
        {
            try
            {
                string steamPath = null;
                using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", false))
                    if (rk != null) steamPath = Convert.ToString(rk.GetValue("SteamPath"));
                if (string.IsNullOrEmpty(steamPath) || !Directory.Exists(steamPath)) return;
                steamPath = steamPath.Replace('/', '\\');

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
                                Name = name,
                                Source = "Steam",
                                InstallDir = dir,
                                ExePath = FindMainExeInDir(dir),
                                AppId = appId,
                                LaunchUri = !string.IsNullOrEmpty(appId) ? ("steam://rungameid/" + appId) : null
                            };
                            DetectGameConfig(ge);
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
                if (rbxDirs.Count > 0 && !found.ContainsKey("Roblox"))
                {
                    string best = rbxDirs.OrderByDescending(d => File.GetLastWriteTimeUtc(Path.Combine(d, "RobloxPlayerBeta.exe"))).First();
                    GameEntry ge = new GameEntry { Name = "Roblox", Source = "Standalone", InstallDir = best, ExePath = Path.Combine(best, "RobloxPlayerBeta.exe") };
                    DetectGameConfig(ge);
                    found["Roblox"] = ge;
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
                try
                {
                    foreach (string sub in Directory.GetDirectories(dir))
                    {
                        string bin = Path.Combine(sub, @"Binaries\Win64");
                        if (Directory.Exists(bin))
                        {
                            candidates.AddRange(Directory.GetFiles(bin, "*Shipping.exe", SearchOption.TopDirectoryOnly));
                            candidates.AddRange(Directory.GetFiles(bin, "*.exe", SearchOption.TopDirectoryOnly));
                        }
                        string liveBin = Path.Combine(sub, @"ShooterGame\Binaries\Win64");
                        if (Directory.Exists(liveBin)) candidates.AddRange(Directory.GetFiles(liveBin, "*.exe", SearchOption.TopDirectoryOnly));
                    }
                    string directBin = Path.Combine(dir, @"Binaries\Win64");
                    if (Directory.Exists(directBin)) candidates.AddRange(Directory.GetFiles(directBin, "*.exe", SearchOption.TopDirectoryOnly));
                }
                catch { }
                string best = null; long bestSize = -1;
                foreach (string f in candidates)
                {
                    string fn = Path.GetFileName(f).ToLowerInvariant();
                    if (fn.Contains("unins") || fn.Contains("crash") || fn.Contains("setup") || fn.Contains("redist") ||
                        fn.Contains("dxsetup") || fn.Contains("easyanticheat") || fn.Contains("battleye") || fn.Contains("ueprereq")) continue;
                    long sz = 0; try { sz = new FileInfo(f).Length; } catch { }
                    if (fn.Contains("shipping.exe")) sz += 500000000L;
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

        private static string FindUnrealConfigDeep(string gameName, string installDir)
        {
            try
            {
                // 1. Search inside installDir (e.g. Delta Force: Game\DeltaForce\Saved\Config\WindowsClient\GameUserSettings.ini)
                if (!string.IsNullOrEmpty(installDir) && Directory.Exists(installDir))
                {
                    string inInstall = FindFileRecursiveBounded(installDir, "GameUserSettings.ini", 4);
                    if (!string.IsNullOrEmpty(inInstall)) return inInstall;
                }

                // 2. Search in %LOCALAPPDATA% (including 2-level nested UUID folders like VALORANT\Saved\Config\<UUID>\Windows\GameUserSettings.ini)
                string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                string cleanGame = Regex.Replace(gameName ?? "", "[^a-zA-Z0-9]", "").ToLowerInvariant();
                if (cleanGame.Length < 3) return null;

                // Explicit known alias mapping
                List<string> aliases = new List<string> { cleanGame };
                if (cleanGame.Contains("fortnite")) aliases.Add("fortnitegame");
                if (cleanGame.Contains("valorant")) aliases.Add("valorant");
                if (cleanGame.Contains("deltaforce")) aliases.Add("deltaforce");
                if (cleanGame.Contains("hogwarts")) aliases.Add("hogwartslegacy");
                if (cleanGame.Contains("readyornot")) aliases.Add("readyornot");
                if (cleanGame.Contains("bodycam")) aliases.Add("bodycam");
                if (cleanGame.Contains("assettocorsaevo")) aliases.Add("ace");
                if (cleanGame.Contains("assettocorsarally")) aliases.Add("acr");

                string bestIni = null;
                DateTime bestTime = DateTime.MinValue;

                foreach (string d in Directory.GetDirectories(localApp))
                {
                    string cleanFolder = Regex.Replace(Path.GetFileName(d), "[^a-zA-Z0-9]", "").ToLowerInvariant();
                    if (cleanFolder.Length < 3) continue;

                    bool matched = false;
                    foreach (string al in aliases)
                    {
                        if (cleanFolder.Contains(al) || al.Contains(cleanFolder)) { matched = true; break; }
                    }
                    if (!matched) continue;

                    string cfgRoot = Path.Combine(d, @"Saved\Config");
                    if (!Directory.Exists(cfgRoot)) continue;

                    string ini = FindFileRecursiveBounded(cfgRoot, "GameUserSettings.ini", 3);
                    if (!string.IsNullOrEmpty(ini))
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
            if (game == null || string.IsNullOrEmpty(game.ExePath)) return false;
            try
            {
                string target = Path.GetFileNameWithoutExtension(game.ExePath);
                if (string.IsNullOrEmpty(target)) return false;
                Process[] ps = Process.GetProcessesByName(target);
                bool running = ps.Length > 0;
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
                        string xml = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                        Match m = Regex.Match(xml, @"<(?:int|float)\s+name=""FramerateCap"">(\d+)", RegexOptions.IgnoreCase);
                        int val;
                        if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                    }
                    foreach (string vd in FindAllRobloxVersionDirs())
                    {
                        string jf = Path.Combine(vd, @"ClientSettings\ClientAppSettings.json");
                        if (File.Exists(jf))
                        {
                            Match m = Regex.Match(File.ReadAllText(jf, Encoding.UTF8), "\"DFIntTaskSchedulerTargetFps\"\\s*:\\s*(\\d+)");
                            int val;
                            if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                        }
                    }
                }
                else if (game.ConfigType == "Unreal" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    Match m = Regex.Match(txt, @"(?:FrameRateLimit|FPSLimitAlways)\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                    int val;
                    if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
                else if (game.ConfigType == "Source" && !string.IsNullOrEmpty(game.ConfigPath))
                {
                    string cfg = Path.Combine(game.ConfigPath, "autoexec.cfg");
                    if (File.Exists(cfg))
                    {
                        Match m = Regex.Match(File.ReadAllText(cfg, Encoding.UTF8), @"fps_max\s+(\d+)", RegexOptions.IgnoreCase);
                        int val;
                        if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                    }
                }
                else if (game.ConfigType == "AssettoCorsa" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), @"FPS_CAP_MS\s*=\s*([0-9\.]+)", RegexOptions.IgnoreCase);
                    double ms;
                    if (m.Success && double.TryParse(m.Groups[1].Value, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ms) && ms > 1.0)
                        return (int)Math.Round(1000.0 / ms);
                }
                else if (game.ConfigType == "ACC" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), "\"frameRateLimit\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
                    int val;
                    if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
                else if (game.ConfigType == "BeamNG" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), "\"FPSLimiter\"\\s*:\\s*(\\d+)", RegexOptions.IgnoreCase);
                    int val;
                    if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
                }
                else if (game.ConfigType == "RocketLeague" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
                {
                    Match m = Regex.Match(File.ReadAllText(game.ConfigPath, Encoding.UTF8), @"MaxSmoothedFrameRate\s*=\s*(\d+)", RegexOptions.IgnoreCase);
                    int val;
                    if (m.Success && int.TryParse(m.Groups[1].Value, out val) && val >= 30 && val <= 999) return val;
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

        public static string ApplyGameProfile(GameEntry game, GraphicsRecommendation rec, out bool wroteRealConfig)
        {
            wroteRealConfig = false;
            game.SavedTargetFps = rec.TargetFps;
            List<string> applied = new List<string>();

            // 1. Windows DirectX High-Performance GPU preference for this game EXE
            if (!string.IsNullOrEmpty(game.ExePath) && File.Exists(game.ExePath))
            {
                try
                {
                    using (RegistryKey rk = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences"))
                        if (rk != null) { rk.SetValue(game.ExePath, "GpuPreference=2;", RegistryValueKind.String); applied.Add("GPU-Höchstleistung gesetzt"); }
                }
                catch { }
            }

            // 2. ROBLOX: Update GlobalBasicSettings_13.xml (<int name="FramerateCap"> + SavedQualityLevel) AND ClientAppSettings.json across all version dirs!
            if (game.ConfigType == "Roblox")
            {
                try
                {
                    int qLevel = rec.UeQualityLevel == 3 ? 10 : (rec.UeQualityLevel == 2 ? 7 : (rec.UeQualityLevel == 1 ? 4 : 1));
                    string gbsXml = game.ConfigPath;
                    if (!string.IsNullOrEmpty(gbsXml) && File.Exists(gbsXml))
                    {
                        ClearReadOnly(gbsXml);
                        string bak = gbsXml + ".trueclose.bak";
                        if (!File.Exists(bak)) File.Copy(gbsXml, bak, false);

                        string xml = File.ReadAllText(gbsXml, Encoding.UTF8);
                        if (Regex.IsMatch(xml, @"<(?:int|float)\s+name=""FramerateCap"">[^<]*</(?:int|float)>", RegexOptions.IgnoreCase))
                        {
                            xml = Regex.Replace(xml, @"<(?:int|float)\s+name=""FramerateCap"">[^<]*</(?:int|float)>",
                                "<int name=\"FramerateCap\">" + rec.TargetFps + "</int>", RegexOptions.IgnoreCase);
                        }
                        else
                        {
                            int propsIdx = xml.IndexOf("<Properties>", StringComparison.OrdinalIgnoreCase);
                            if (propsIdx >= 0)
                                xml = xml.Insert(propsIdx + 12, "\r\n\t\t\t<int name=\"FramerateCap\">" + rec.TargetFps + "</int>");
                        }

                        if (Regex.IsMatch(xml, @"<int\s+name=""SavedQualityLevel"">[^<]*</int>", RegexOptions.IgnoreCase))
                            xml = Regex.Replace(xml, @"<int\s+name=""SavedQualityLevel"">[^<]*</int>", "<int name=\"SavedQualityLevel\">" + qLevel + "</int>", RegexOptions.IgnoreCase);

                        // Set GraphicsQualityLevel (manual slider) if present
                        if (Regex.IsMatch(xml, @"<token\s+name=""GraphicsQualityLevel"">[^<]*</token>", RegexOptions.IgnoreCase))
                            xml = Regex.Replace(xml, @"<token\s+name=""GraphicsQualityLevel"">[^<]*</token>", "<token name=\"GraphicsQualityLevel\">" + qLevel + "</token>", RegexOptions.IgnoreCase);

                        File.WriteAllText(gbsXml, xml, Encoding.UTF8);
                        wroteRealConfig = true;
                        applied.Add("GlobalBasicSettings_13.xml (FramerateCap=" + rec.TargetFps + ", Quality=" + qLevel + "/10)");
                    }

                    // Also write ClientAppSettings.json in all active Roblox version dirs + Bloxstrap if present
                    int fflagQ = rec.UeQualityLevel == 3 ? 21 : (rec.UeQualityLevel == 2 ? 14 : (rec.UeQualityLevel == 1 ? 8 : 2));
                    StringBuilder json = new StringBuilder();
                    json.AppendLine("{");
                    json.AppendLine("  \"FFlagTaskSchedulerTargetFps\": true,");
                    json.AppendLine("  \"DFIntTaskSchedulerTargetFps\": " + rec.TargetFps + ",");
                    json.AppendLine("  \"DFIntDebugFRMQualityLevelOverride\": " + fflagQ);
                    json.AppendLine("}");
                    string jsonStr = json.ToString();

                    int wroteDirs = 0;
                    foreach (string vd in FindAllRobloxVersionDirs())
                    {
                        try
                        {
                            string csDir = Path.Combine(vd, "ClientSettings");
                            if (!Directory.Exists(csDir)) Directory.CreateDirectory(csDir);
                            string jf = Path.Combine(csDir, "ClientAppSettings.json");
                            ClearReadOnly(jf);
                            File.WriteAllText(jf, jsonStr, new UTF8Encoding(false));
                            wroteDirs++;
                            wroteRealConfig = true;
                        }
                        catch { }
                    }
                    string bloxDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), @"Bloxstrap\Modifications\ClientSettings");
                    if (Directory.Exists(Path.GetDirectoryName(bloxDir)))
                    {
                        try
                        {
                            if (!Directory.Exists(bloxDir)) Directory.CreateDirectory(bloxDir);
                            File.WriteAllText(Path.Combine(bloxDir, "ClientAppSettings.json"), jsonStr, new UTF8Encoding(false));
                            wroteDirs++;
                        }
                        catch { }
                    }
                    if (wroteDirs > 0) applied.Add("ClientAppSettings.json (" + wroteDirs + "x)");
                }
                catch (Exception ex) { applied.Add("Roblox-Fehler: " + ex.Message); }
            }
            // 3. UNREAL ENGINE (Fortnite, Valorant, Delta Force, Hogwarts Legacy, Ready or Not, Bodycam, etc.)
            else if (game.ConfigType == "Unreal" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string bak = game.ConfigPath + ".trueclose.bak";
                    if (!File.Exists(bak)) File.Copy(game.ConfigPath, bak, false);

                    string[] lines = File.ReadAllLines(game.ConfigPath, Encoding.UTF8);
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
                    bool isValo = (game.Name ?? "").IndexOf("valorant", StringComparison.OrdinalIgnoreCase) >= 0;
                    if (isValo)
                    {
                        mainUpdates["bLimitFPSAlways"] = "True";
                        mainUpdates["FPSLimitAlways"] = rec.TargetFps.ToString() + ".000000";
                        mainUpdates["bLimitFPSInMenu"] = "True";
                        mainUpdates["FPSLimitInMenu"] = rec.TargetFps.ToString() + ".000000";
                    }

                    HashSet<string> writtenSg = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    HashSet<string> writtenMain = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    List<string> outLines = new List<string>();
                    int sgSecIdx = -1;
                    int userSecIdx = -1;

                    for (int i = 0; i < lines.Length; i++)
                    {
                        string line = lines[i];
                        string tr = line.Trim();
                        if (tr.Equals("[ScalabilityGroups]", StringComparison.OrdinalIgnoreCase)) sgSecIdx = outLines.Count;
                        if (tr.StartsWith("[") && tr.IndexOf("GameUserSettings]", StringComparison.OrdinalIgnoreCase) >= 0 && userSecIdx < 0)
                            userSecIdx = outLines.Count;

                        int eq = line.IndexOf('=');
                        if (eq > 0 && !tr.StartsWith("["))
                        {
                            string k = line.Substring(0, eq).Trim();
                            if (sgUpdates.ContainsKey(k)) { outLines.Add(k + "=" + sgUpdates[k]); writtenSg.Add(k); continue; }
                            if (mainUpdates.ContainsKey(k)) { outLines.Add(k + "=" + mainUpdates[k]); writtenMain.Add(k); continue; }
                        }
                        outLines.Add(line);
                    }

                    // Insert missing main keys directly under [/Script/...GameUserSettings] so Unreal actually reads them!
                    List<string> missingMain = new List<string>();
                    foreach (KeyValuePair<string, string> kv in mainUpdates)
                        if (!writtenMain.Contains(kv.Key)) missingMain.Add(kv.Key + "=" + kv.Value);

                    if (missingMain.Count > 0)
                    {
                        if (userSecIdx >= 0)
                        {
                            outLines.InsertRange(userSecIdx + 1, missingMain);
                            if (sgSecIdx > userSecIdx) sgSecIdx += missingMain.Count;
                        }
                        else
                        {
                            outLines.Add(""); outLines.Add("[/Script/Engine.GameUserSettings]"); outLines.AddRange(missingMain);
                        }
                    }

                    // Insert missing [ScalabilityGroups] keys
                    List<string> missingSg = new List<string>();
                    foreach (KeyValuePair<string, string> kv in sgUpdates)
                        if (!writtenSg.Contains(kv.Key)) missingSg.Add(kv.Key + "=" + kv.Value);
                    if (missingSg.Count > 0)
                    {
                        if (sgSecIdx >= 0) outLines.InsertRange(sgSecIdx + 1, missingSg);
                        else { outLines.Add(""); outLines.Add("[ScalabilityGroups]"); outLines.AddRange(missingSg); }
                    }

                    File.WriteAllLines(game.ConfigPath, outLines.ToArray(), Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add("GameUserSettings.ini (" + rec.TargetFps + " FPS & Grafikstufe " + q + "/3) geschrieben!");
                }
                catch (Exception ex) { applied.Add("Unreal-Config Fehler: " + ex.Message); }
            }
            // 4. SOURCE / CS2 (autoexec.cfg + Steam userdata cs2_machine_convars.vcfg)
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

                    // Also update Steam userdata cs2_machine_convars.vcfg so it takes effect even without +exec autoexec!
                    int vcfgHits = 0;
                    string steamPath = null;
                    using (RegistryKey rk = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", false))
                        if (rk != null) steamPath = Convert.ToString(rk.GetValue("SteamPath"));
                    if (!string.IsNullOrEmpty(steamPath))
                    {
                        string ud = Path.Combine(steamPath.Replace('/', '\\'), "userdata");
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
                                        File.WriteAllText(vcfg, t, Encoding.UTF8);
                                        vcfgHits++;
                                    }
                                }
                            }
                        }
                    }
                    applied.Add("CS2 autoexec.cfg" + (vcfgHits > 0 ? " + cs2_machine_convars.vcfg" : "") + " (fps_max " + rec.TargetFps + ") geschrieben!");
                }
                catch (Exception ex) { applied.Add("CS2-Config Fehler: " + ex.Message); }
            }
            // 5. ASSETTO CORSA (video.ini)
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
                    applied.Add("Assetto Corsa video.ini (FPS_CAP_MS=" + capMs + " ≈ " + rec.TargetFps + " FPS) geschrieben!");
                }
                catch (Exception ex) { applied.Add("AC-Config Fehler: " + ex.Message); }
            }
            // 6. ASSETTO CORSA COMPETIZIONE (videoSettings.json)
            else if (game.ConfigType == "ACC" && !string.IsNullOrEmpty(game.ConfigPath) && File.Exists(game.ConfigPath))
            {
                try
                {
                    ClearReadOnly(game.ConfigPath);
                    string txt = File.ReadAllText(game.ConfigPath, Encoding.UTF8);
                    txt = Regex.Replace(txt, "\"frameRateLimit\"\\s*:\\s*\\d+", "\"frameRateLimit\": " + rec.TargetFps);
                    txt = Regex.Replace(txt, "\"resolutionScale\"\\s*:\\s*\\d+", "\"resolutionScale\": " + rec.ResolutionScalePct);
                    txt = Regex.Replace(txt, "\"shadowQuality\"\\s*:\\s*\\d+", "\"shadowQuality\": " + rec.UeQualityLevel);
                    txt = Regex.Replace(txt, "\"effectsQuality\"\\s*:\\s*\\d+", "\"effectsQuality\": " + rec.UeQualityLevel);
                    File.WriteAllText(game.ConfigPath, txt, Encoding.UTF8);
                    wroteRealConfig = true;
                    applied.Add("ACC videoSettings.json (" + rec.TargetFps + " FPS) geschrieben!");
                }
                catch (Exception ex) { applied.Add("ACC-Config Fehler: " + ex.Message); }
            }
            // 7. BEAMNG.DRIVE (settings.json)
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
                catch (Exception ex) { applied.Add("BeamNG-Config Fehler: " + ex.Message); }
            }
            // 8. ROCKET LEAGUE (TASystemSettings.ini)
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
                catch (Exception ex) { applied.Add("RL-Config Fehler: " + ex.Message); }
            }
            // 9. ETS2 / ATS (config.cfg)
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
                    applied.Add("TruckSim config.cfg (r_vsync=0, limit_fps=" + rec.TargetFps + ") geschrieben!");
                }
                catch (Exception ex) { applied.Add("ETS2-Config Fehler: " + ex.Message); }
            }

            if (!wroteRealConfig)
            {
                applied.Add("Keine beschreibbare Config-Datei gefunden — nutze „Config wählen“ oder übernehme die Werte im Spielmenü.");
            }
            return string.Join("  •  ", applied.ToArray());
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

        public static Bitmap LoadBrandLogoBitmap(int size)
        {
            try
            {
                string icoPath = Path.Combine(AutoUpdater.InstallDir, "TrueClose.ico");
                if (File.Exists(icoPath))
                {
                    using (Icon ic = new Icon(icoPath, size, size))
                    {
                        return ic.ToBitmap();
                    }
                }
            }
            catch { }
            using (Icon fallback = CreateAppIcon(true))
            {
                return fallback.ToBitmap();
            }
        }

        public static Icon CreateAppIcon(bool active)
        {
            try
            {
                string icoPath = Path.Combine(AutoUpdater.InstallDir, "TrueClose.ico");
                if (File.Exists(icoPath))
                {
                    using (Icon fileIcon = new Icon(icoPath, 32, 32))
                    {
                        return (Icon)fileIcon.Clone();
                    }
                }
            }
            catch { }

            Bitmap bmp = new Bitmap(32, 32);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.Clear(Color.Transparent);
                using (GraphicsPath p = CreateRoundedRect(new Rectangle(2, 2, 28, 28), 8))
                using (SolidBrush bg = new SolidBrush(Color.FromArgb(18, 22, 32)))
                    g.FillPath(bg, p);
                using (Pen ring = new Pen(active ? AccentCyan : Color.FromArgb(90, 100, 115), 2.0f))
                    g.DrawEllipse(ring, 4, 4, 24, 24);
                using (Pen xRed = new Pen(AccentRed, 3.2f))
                {
                    xRed.StartCap = LineCap.Round; xRed.EndCap = LineCap.Round;
                    g.DrawLine(xRed, 21, 11, 11, 21);
                }
                using (Pen xWhite = new Pen(Color.White, 3.2f))
                {
                    xWhite.StartCap = LineCap.Round; xWhite.EndCap = LineCap.Round;
                    g.DrawLine(xWhite, 11, 11, 21, 21);
                }
            }
            IntPtr hIcon = bmp.GetHicon();
            Icon tmp = Icon.FromHandle(hIcon);
            Icon res = (Icon)tmp.Clone();
            NativeMethods.DestroyIcon(hIcon);
            tmp.Dispose(); bmp.Dispose();
            return res;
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

        private static string SettingsDir { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrueClose"); } }
        private static string SettingsFile { get { return Path.Combine(SettingsDir, "settings.ini"); } }

        public AppSettings()
        {
            AutoCloseEnabled = true; AutoKillSuspended = true; StrictTaskbarGuard = true;
            GamingGuardEnabled = true; AutoGamePriority = true; ShowHudOverlay = true;
            HideHudInFullscreen = true; ShowToastNotifications = true;
            HudX = -1; HudY = -1; LifetimeFreedMB = 0; LifetimeKilledProcesses = 0;
            Whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CustomGameExes = new List<string>();
            UpdateRepo = "";
            AutoCheckUpdates = true;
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
            try
            {
                using (RegistryKey edge = Registry.CurrentUser.CreateSubKey(@"Software\Policies\Microsoft\Edge"))
                    if (edge != null) { edge.SetValue("StartupBoostEnabled", disable ? 0 : 1, RegistryValueKind.DWord); edge.SetValue("BackgroundModeEnabled", disable ? 0 : 1, RegistryValueKind.DWord); }
                using (RegistryKey chrome = Registry.CurrentUser.CreateSubKey(@"Software\Policies\Google\Chrome"))
                    if (chrome != null) chrome.SetValue("BackgroundModeEnabled", disable ? 0 : 1, RegistryValueKind.DWord);
                using (RegistryKey brave = Registry.CurrentUser.CreateSubKey(@"Software\Policies\BraveSoftware\Brave"))
                    if (brave != null) brave.SetValue("BackgroundModeEnabled", disable ? 0 : 1, RegistryValueKind.DWord);
            }
            catch { }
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
        private readonly Dictionary<string, DateTime> _suspendedFirstSeen;
        private readonly Dictionary<uint, string> _pidPathCache;
        private readonly HashSet<int> _boostedGamePids;
        private readonly HashSet<string> _activeVerifiedKills;
        private readonly object _killLock = new object();

        private DateTime _lastSuspendedScanUtc;
        private DateTime _lastStrictSweepUtc;
        private DateTime _lastCacheClearUtc;

        public event EventHandler<KillEventArgs> ProcessAutoKilled;

        public ProcessEngine()
        {
            _winDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows).ToLowerInvariant();
            _trackedWindows = new Dictionary<IntPtr, TrackedWindow>();
            _pendingKills = new Dictionary<string, PendingKill>(StringComparer.OrdinalIgnoreCase);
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

                if (LooksLikeGame(procName, path) || (isFullscreenWin && !IsBrowser(procName)))
                {
                    localGames.Add(procName); localGamePids.Add(pid); localGameActive = true;
                }
                return true;
            }, IntPtr.Zero);

            // Fast parent/child expansion using our zero-alloc snapshot!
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

        public void TickMonitor(AppSettings settings)
        {
            DateTime now = DateTime.UtcNow;

            // Clear PID path cache every 60s to prevent stale PIDs & memory growth
            if ((now - _lastCacheClearUtc).TotalSeconds >= 60.0)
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

            // 2. Detect [X] closed windows (300ms grace)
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
                        _pendingKills[tw.ProcessName] = new PendingKill { ProcessName = tw.ProcessName, ExePath = tw.ExePath, DueUtc = now.AddMilliseconds(300), Reason = "Fenster [X] geschlossen" };
                }
            }
            foreach (IntPtr h in toRemove) _trackedWindows.Remove(h);

            // Check if we need a snapshot this tick (either pending kills OR 750ms scan cycle)
            bool hasDueKills = false;
            foreach (KeyValuePair<string, PendingKill> kv in _pendingKills)
                if (now >= kv.Value.DueUtc) { hasDueKills = true; break; }

            bool doScan = (now - _lastSuspendedScanUtc).TotalMilliseconds >= 750;
            if (!hasDueKills && !doScan) return;

            // Single ultra-lightweight native snapshot per scan!
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            HashSet<uint> openPids; HashSet<string> openNames; HashSet<string> openRoots; HashSet<string> gameNames; HashSet<uint> gamePids; bool anyGameActive;
            CollectOpenContext(snap, out openPids, out openNames, out openRoots, out gameNames, out gamePids, out anyGameActive);

            // 3. Process due [X] kills (with asynchronous 2-pass verification!)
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
                    if (settings.GamingGuardEnabled && anyGameActive && _launcherNames.Contains(key)) continue;

                    bool stillOpen = false;
                    foreach (string m in GetGroupMembers(key)) if (openNames.Contains(m)) { stillOpen = true; break; }
                    if (stillOpen) continue;

                    StartVerifiedKillAsync(pk.ProcessName, pk.ExePath, openPids, pk.Reason);
                }
            }

            if (!doScan) return;
            _lastSuspendedScanUtc = now;

            if (settings.AutoGamePriority && gamePids.Count > 0) BoostRunningGamesPriority(gamePids);

            if (settings.AutoKillSuspended)
                ScanSuspendedLightweight(snap, settings, now, openPids, openNames, openRoots);

            if (settings.StrictTaskbarGuard && (now - _lastStrictSweepUtc).TotalSeconds >= 4.0)
            {
                _lastStrictSweepUtc = now;
                RunStrictBackgroundSweepLightweight(snap, settings, openPids, openNames, openRoots, anyGameActive);
            }
        }

        private void BoostRunningGamesPriority(HashSet<uint> gamePids)
        {
            foreach (uint gpid in gamePids)
            {
                int id = (int)gpid;
                if (_boostedGamePids.Contains(id)) continue;
                try { using (Process p = Process.GetProcessById(id)) { if (p.PriorityClass != ProcessPriorityClass.High) p.PriorityClass = ProcessPriorityClass.High; _boostedGamePids.Add(id); } }
                catch { }
            }
            if (_boostedGamePids.Count > 30) _boostedGamePids.Clear();
        }

        private void ScanSuspendedLightweight(List<LightProcInfo> snap, AppSettings settings, DateTime now, HashSet<uint> openPids, HashSet<string> openNames, HashSet<string> openRoots)
        {
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            Dictionary<string, string> foundSuspended = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue; // Zero handles opened for ~170 OS processes!
                if (openPids.Contains(item.Pid) || openNames.Contains(item.Name)) continue;
                if (IsGroupProtected(item.Name, settings.Whitelist)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (settings.GamingGuardEnabled && LooksLikeGame(item.Name, path)) continue;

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
                else if ((now - first).TotalMilliseconds >= 350)
                {
                    _suspendedFirstSeen.Remove(kv.Key);
                    StartVerifiedKillAsync(kv.Key, kv.Value, openPids, "Angehalten-Prozess entfernt");
                }
            }

            List<string> stale = new List<string>();
            foreach (string k in _suspendedFirstSeen.Keys) if (!foundSuspended.ContainsKey(k)) stale.Add(k);
            foreach (string k in stale) _suspendedFirstSeen.Remove(k);
        }

        private void RunStrictBackgroundSweepLightweight(List<LightProcInfo> snap, AppSettings settings, HashSet<uint> openPids, HashSet<string> openNames, HashSet<string> openRoots, bool anyGameActive)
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
                if (settings.GamingGuardEnabled && anyGameActive && _launcherNames.Contains(item.Name)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (settings.GamingGuardEnabled && LooksLikeGame(item.Name, path)) continue;

                string root = GetDedicatedAppRoot(path);
                if (!string.IsNullOrEmpty(root) && openRoots.Contains(root)) continue;

                // Protect newly launched apps for 12s while their window appears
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
                StartVerifiedKillAsync(kv.Key, kv.Value, openPids, "Nicht in Taskleiste → entfernt");
            }
        }

        private List<uint> FindAllFamilyPids(string procName, string sampleExePath, HashSet<uint> protectedOpenPids)
        {
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            string dedicatedRoot = GetDedicatedAppRoot(sampleExePath);
            HashSet<string> groupMembers = new HashSet<string>(GetGroupMembers(procName), StringComparer.OrdinalIgnoreCase);

            // Detect shared family prefix (e.g. "spotify" catches Spotify + SpotifyLauncher + SpotifyWebHelper)
            string matchedPrefix = null;
            string lowProc = (procName ?? "").ToLowerInvariant();
            foreach (string pref in _familyPrefixes)
            {
                if (lowProc.StartsWith(pref)) { matchedPrefix = pref; break; }
            }

            HashSet<uint> targets = new HashSet<uint>();
            Dictionary<uint, string> pidNames = new Dictionary<uint, string>();

            foreach (LightProcInfo item in snap)
            {
                pidNames[item.Pid] = item.Name;
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (protectedOpenPids != null && protectedOpenPids.Contains(item.Pid)) continue;

                bool match = groupMembers.Contains(item.Name);
                if (!match && matchedPrefix != null && item.Name.ToLowerInvariant().StartsWith(matchedPrefix))
                {
                    match = true;
                }
                if (!match && !string.IsNullOrEmpty(dedicatedRoot))
                {
                    string p = NativeMethods.GetProcessImagePath(item.Pid);
                    if (!string.IsNullOrEmpty(p) && p.ToLowerInvariant().StartsWith(dedicatedRoot))
                    {
                        match = true;
                    }
                }
                if (match) targets.Add(item.Pid);
            }

            // Include child processes of any matched target (stops helper/renderer leftovers!)
            for (int pass = 0; pass < 2; pass++)
            {
                List<uint> children = new List<uint>();
                foreach (LightProcInfo item in snap)
                {
                    if (targets.Contains(item.ParentPid) && !targets.Contains(item.Pid))
                    {
                        if (item.Pid != ownPid && !_coreSystemProtected.Contains(item.Name) &&
                            (protectedOpenPids == null || !protectedOpenPids.Contains(item.Pid)))
                            children.Add(item.Pid);
                    }
                }
                foreach (uint c in children) targets.Add(c);
            }

            // Order: Launchers / Watchdogs / Updaters FIRST so they cannot respawn children!
            return targets.OrderByDescending(delegate(uint pid)
            {
                string n = pidNames.ContainsKey(pid) ? pidNames[pid].ToLowerInvariant() : "";
                if (n.Contains("launcher") || n.Contains("update") || n.Contains("service") || n.Contains("watchdog") || n.Contains("helper")) return 2;
                return 1;
            }).ToList();
        }

        private void StartVerifiedKillAsync(string procName, string sampleExePath, HashSet<uint> protectedOpenPids, string reason)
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
                    long freedKB;
                    int killedCount;
                    int remainingCount;
                    ExecuteVerifiedKill(procName, sampleExePath, openCopy, out freedKB, out killedCount, out remainingCount);

                    if (killedCount > 0 || remainingCount > 0)
                    {
                        // ONLY report verified completion after real post-check!
                        if (killedCount > 0)
                        {
                            RaiseKilled(familyKey, freedKB, killedCount, remainingCount, reason);
                        }
                    }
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
            freedKB = 0;
            killedCount = 0;

            // PASS 1: Kill launchers/parents first, then all family PIDs (including same WindowsApps/App folder!)
            List<uint> pass1 = FindAllFamilyPids(procName, sampleExePath, protectedOpenPids);
            foreach (uint pid in pass1)
            {
                long kb = NativeMethods.GetProcessWorkingSetKB(pid);
                if (KillSinglePid(pid, false))
                {
                    freedKB += Math.Max(100, kb);
                    killedCount++;
                }
            }

            // Wait 350ms to catch any slow exit or launcher respawn
            if (pass1.Count > 0) Thread.Sleep(350);

            // VERIFICATION + PASS 2 (force tree kill via taskkill /F /T if anything survived!)
            List<uint> pass2 = FindAllFamilyPids(procName, sampleExePath, protectedOpenPids);
            if (pass2.Count > 0)
            {
                foreach (uint pid in pass2)
                {
                    long kb = NativeMethods.GetProcessWorkingSetKB(pid);
                    if (KillSinglePid(pid, true))
                    {
                        freedKB += Math.Max(100, kb);
                        killedCount++;
                    }
                }
                Thread.Sleep(250);
            }

            // FINAL VERIFICATION: Is it ACTUALLY 0 processes in Task Manager now?
            List<uint> finalCheck = FindAllFamilyPids(procName, sampleExePath, protectedOpenPids);
            remainingCount = finalCheck.Count;
        }

        private bool KillSinglePid(uint pid, bool useTaskkillFallback)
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
            catch (ArgumentException)
            {
                return false; // Already exited
            }
            catch { }

            if (useTaskkillFallback)
            {
                try
                {
                    ProcessStartInfo psi = new ProcessStartInfo("taskkill.exe", string.Format("/F /T /PID {0}", pid));
                    psi.CreateNoWindow = true;
                    psi.UseShellExecute = false;
                    using (Process tk = Process.Start(psi))
                    {
                        tk.WaitForExit(1200);
                    }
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
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false; TopMost = true; BackColor = Theme.CardBg;
            Size = new Size(388, 76); Opacity = 0.96; DoubleBuffered = true;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            Location = new Point(wa.Right - Width - 18, wa.Bottom - Height - 18);

            Controls.Add(new Panel { BackColor = accent, Location = new Point(0, 0), Size = new Size(5, Height) });
            Controls.Add(new Label { Text = title, ForeColor = Theme.TextPrimary, Font = Theme.FontBold95, Location = new Point(16, 12), Size = new Size(360, 22) });
            Controls.Add(new Label { Text = subtitle, ForeColor = Theme.TextSecondary, Font = Theme.FontReg85, Location = new Point(16, 38), Size = new Size(360, 26) });

            _closeTimer = new System.Windows.Forms.Timer { Interval = 3600 };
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
            FormBorderStyle = FormBorderStyle.None; StartPosition = FormStartPosition.Manual;
            ShowInTaskbar = false; TopMost = true; BackColor = Color.FromArgb(18, 22, 30);
            Size = new Size(326, 62); Opacity = 0.92; DoubleBuffered = true; Cursor = Cursors.SizeAll;

            Rectangle wa = Screen.PrimaryScreen.WorkingArea;
            if (settings.HudX >= 0 && settings.HudY >= 0 && settings.HudX < wa.Right - 60 && settings.HudY < wa.Bottom - 40)
                Location = new Point(settings.HudX, settings.HudY);
            else
                Location = new Point(wa.Right - Width - 18, wa.Top + 18);

            _lblTop = new Label { Text = "TrueClose • Bereit", ForeColor = Theme.TextPrimary, Font = Theme.FontBold85, Location = new Point(28, 11), Size = new Size(184, 19), BackColor = Color.Transparent };
            _lblTop.MouseDown += DragMouseDown; Controls.Add(_lblTop);

            _lblBottom = new Label { Text = "CPU --%  •  RAM --%  •  --- Proz.", ForeColor = Theme.TextSecondary, Font = Theme.FontReg8, Location = new Point(12, 34), Size = new Size(202, 18), BackColor = Color.Transparent };
            _lblBottom.MouseDown += DragMouseDown; Controls.Add(_lblBottom);

            ModernButton btnClean = new ModernButton { Text = "Clean", Size = new Size(52, 28), Location = new Point(218, 17), FillColor = Theme.AccentRed, HoverColor = Color.FromArgb(248, 92, 92), CornerRadius = 7, Font = Theme.FontBold75 };
            btnClean.Click += delegate(object s, EventArgs e) { _onClean(); }; Controls.Add(btnClean);

            ModernButton btnOpen = new ModernButton { Text = "App", Size = new Size(44, 28), Location = new Point(274, 17), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92), CornerRadius = 7, Font = Theme.FontBold75 };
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
            _dotColor = gameActive ? Theme.AccentPurple : (autoActive ? Theme.AccentGreen : Theme.AccentAmber);
            _lblTop.Text = gameActive ? string.Format("Spiel geschützt • {0} Bg", bgCount) : string.Format("TrueClose • {0} Bg-Apps", bgCount);
            _lblBottom.Text = string.Format("CPU {0}%  •  RAM {1}%  •  {2} Proz.", cpuPct, ramPct, totalProcs);
            Invalidate();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); NativeMethods.ApplyRoundedCorners(Handle); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (Pen borderPen = new Pen(Theme.CardBorder, 1)) e.Graphics.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);
            using (SolidBrush dotBrush = new SolidBrush(_dotColor)) e.Graphics.FillEllipse(dotBrush, 12, 16, 10, 10);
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
        private ComboBox _cmbTargetFps;
        private Label _lblGameDetailTitle;
        private Label _lblGameDetailInfo;
        private Label _lblRecProfile;
        private Label _lblRecMatrix;
        private Label _lblRecApplyStatus;
        private bool _loadingGameSelection;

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

            Text = "TrueClose 4.4 — Ultra-Light & Auto-Update";
            Size = new Size(1080, 740);
            MinimumSize = new Size(940, 640);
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

            PictureBox brandLogo = new PictureBox { Image = Theme.LoadBrandLogoBitmap(36), SizeMode = PictureBoxSizeMode.Zoom, Location = new Point(16, 18), Size = new Size(38, 38), BackColor = Color.Transparent };
            sidebar.Controls.Add(brandLogo);
            sidebar.Controls.Add(new Label { Text = "TrueClose", Font = Theme.FontBrand, ForeColor = Theme.TextPrimary, Location = new Point(60, 16), Size = new Size(134, 28) });
            sidebar.Controls.Add(new Label { Text = "v4.4 • Gaming Suite", Font = Theme.FontBold75, ForeColor = Theme.AccentCyan, Location = new Point(62, 44), Size = new Size(134, 16) });

            _navButtons = new SidebarNavButton[]
            {
                new SidebarNavButton("◉", "Dashboard"),
                new SidebarNavButton("☰", "Laufende Apps"),
                new SidebarNavButton("▶", "Spiele & FPS"),
                new SidebarNavButton("⚡", "Optimierung"),
                new SidebarNavButton("✓", "Schutzliste"),
                new SidebarNavButton("◷", "Verlauf"),
                new SidebarNavButton("↓", "Updates")
            };
            for (int i = 0; i < _navButtons.Length; i++)
            {
                int idx = i;
                _navButtons[i].Location = new Point(10, 86 + i * 44);
                _navButtons[i].Click += delegate(object s, EventArgs e) { SelectPage(idx); };
                sidebar.Controls.Add(_navButtons[i]);
            }

            sidebar.Controls.Add(new Label
            {
                Text = "HOTKEYS:\nStrg+Alt+X  Aktive App killen\nStrg+Alt+C  Alles aufräumen",
                ForeColor = Theme.TextDim, Font = Theme.FontReg8,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Location = new Point(16, sidebar.Height - 118), Size = new Size(174, 54)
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

            _pages = new Panel[7];
            for (int i = 0; i < 7; i++)
            {
                _pages[i] = new Panel { Dock = DockStyle.Fill, BackColor = Theme.BgCanvas, Padding = new Padding(24, 16, 24, 20) };
                _contentHost.Controls.Add(_pages[i]);
            }

            BuildDashboardPage(_pages[0]);
            BuildAppsPage(_pages[1]);
            BuildGamesPage(_pages[2]);
            BuildOptimizePage(_pages[3]);
            BuildWhitelistPage(_pages[4]);
            BuildLogPage(_pages[5]);
            BuildUpdatesPage(_pages[6]);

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

            _trayIcon = new NotifyIcon { Icon = Theme.CreateAppIcon(_settings.AutoCloseEnabled), Text = "TrueClose 4.4 — Ultra-Light", ContextMenuStrip = trayMenu, Visible = true };
            _trayIcon.DoubleClick += delegate(object s, EventArgs e) { RestoreMainWindow(); };

            // --- HUD OVERLAY ---
            _hud = new HudOverlayForm(
                _settings,
                delegate() { CleanBackgroundApps(false); },
                delegate() { RestoreMainWindow(); },
                delegate(Point pt) { _settings.HudX = pt.X; _settings.HudY = pt.Y; _settings.Save(); }
            );

            // --- VERIFIED KILL EVENT (marshaled safely to UI thread) ---
            _engine.ProcessAutoKilled += delegate(object s, KillEventArgs args)
            {
                if (IsDisposed) return;
                MethodInvoker handle = delegate() { HandleVerifiedKillEvent(args); };
                if (InvokeRequired) { try { BeginInvoke(handle); } catch { } }
                else { handle(); }
            };

            // --- LOW-CPU TIMERS ---
            _monitorTimer = new System.Windows.Forms.Timer { Interval = 300 };
            _monitorTimer.Tick += delegate(object s, EventArgs e) { _engine.TickMonitor(_settings); };
            _monitorTimer.Start();

            _statsTimer = new System.Windows.Forms.Timer { Interval = 2500 };
            _statsTimer.Tick += delegate(object s, EventArgs e) { RefreshStatsAndHud(); };
            _statsTimer.Start();

            // Self-RAM trimming every 25 seconds so TrueClose stays around ~4-8 MB in background!
            _selfTrimTimer = new System.Windows.Forms.Timer { Interval = 25000 };
            _selfTrimTimer.Tick += delegate(object s, EventArgs e)
            {
                if (!Visible) NativeMethods.TrimSelfMemory();
            };
            _selfTrimTimer.Start();

            SelectPage(0);
            RefreshDrives();
            RefreshPowerPlanDisplay();
            RefreshStartupList();
            RefreshWhitelistUI();
            RefreshStatsAndHud();
            UpdateHudVisibility();
            DisableMnemonicsRecursive(this);
            AddLog("TrueClose 4.4 gestartet — Modern UI, Multi-Engine FPS-Tuner & Verified Clean aktiv.");

            // Silent auto-update check 4s after launch if repo is configured
            if (_settings.AutoCheckUpdates)
            {
                string effRepo = AutoUpdater.ResolveEffectiveRepo(_settings.UpdateRepo);
                if (!string.IsNullOrEmpty(effRepo))
                {
                    ThreadPool.QueueUserWorkItem(delegate(object st)
                    {
                        Thread.Sleep(4000);
                        if (!IsDisposed) RunUpdateCheckAsync(true);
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
            }
            base.WndProc(ref m);
        }

        private void BuildDashboardPage(Panel p)
        {
            VerticalScrollPanel scroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(scroll);

            AddPageHeader(scroll, "Dashboard", "Ultra-Light RAM-Engine, verifizierte Bestätigung & Live-Prozesszähler");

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
            _metricCards[0] = CreateMetricCard(scroll, "CPU-AUSLASTUNG", out _lblDashCpu); _metricCards[0].AccentTopColor = Theme.AccentCyan;
            _barCpu = new ModernProgressBar { Location = new Point(14, 68), Size = new Size(140, 7), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, BarColor = Theme.AccentCyan };
            _metricCards[0].Controls.Add(_barCpu);

            _metricCards[1] = CreateMetricCard(scroll, "ARBEITSSPEICHER", out _lblDashRam); _metricCards[1].AccentTopColor = Theme.AccentBlue;
            _barRam = new ModernProgressBar { Location = new Point(14, 68), Size = new Size(140, 7), Anchor = AnchorStyles.Left | AnchorStyles.Right | AnchorStyles.Top, BarColor = Theme.AccentBlue };
            _metricCards[1].Controls.Add(_barRam);

            _metricCards[2] = CreateMetricCard(scroll, "WINDOWS-PROZESSE", out _lblDashProcs); _metricCards[2].AccentTopColor = Theme.AccentPurple;
            _metricCards[3] = CreateMetricCard(scroll, "GESPART (PROZ. / RAM)", out _lblDashFreed); _metricCards[3].AccentTopColor = Theme.AccentGreen;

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

            ModernButton btnToGames = CreateAnchoredBtn("Spiele & FPS-Tuner →", 574, 104, 190, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnToGames.Height = 34; btnToGames.Click += delegate(object s, EventArgs e) { SelectPage(2); }; _cardImpact.Controls.Add(btnToGames);

            _cardSwitches = new RoundedCard { Location = new Point(0, 384), Size = new Size(780, 360) };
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

            _tglHud = AddToggleRow(_cardSwitches, 217, "Schwebendes Mini-Overlay (HUD)", "Zeigt live CPU, RAM, Prozessanzahl & Clean-Knopf kompakt oben rechts auf dem Desktop", _settings.ShowHudOverlay, Theme.AccentBlue);
            _tglHud.CheckedChanged += delegate(object s, EventArgs e) { _settings.ShowHudOverlay = _tglHud.Checked; _settings.Save(); UpdateHudVisibility(); };

            _tglHideHudFs = AddToggleRow(_cardSwitches, 252, "Overlay in Vollbild-Spielen automatisch ausblenden", "Stört nicht beim Zocken — erscheint automatisch wieder auf dem Desktop", _settings.HideHudInFullscreen, Theme.AccentCyan);
            _tglHideHudFs.CheckedChanged += delegate(object s, EventArgs e) { _settings.HideHudInFullscreen = _tglHideHudFs.Checked; _settings.Save(); UpdateHudVisibility(); };

            _tglToast = AddToggleRow(_cardSwitches, 287, "Verifiziertes Bestätigungs-Popup", "Zeigt unten rechts erst an, wenn wirklich 0 Restprozesse übrig sind", _settings.ShowToastNotifications, Theme.AccentBlue);
            _tglToast.CheckedChanged += delegate(object s, EventArgs e) { _settings.ShowToastNotifications = _tglToast.Checked; _settings.Save(); };

            _tglAutostart = AddToggleRow(_cardSwitches, 322, "Dauerhaft mit Windows starten", "Startet extrem sparsam (~4–8 MB RAM) direkt im Hintergrund", AppSettings.IsAutostartEnabled(), Theme.AccentGreen);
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
                if (c is Label) c.Width = Math.Max(200, w - c.Left);
            }
            _cardBanner.Location = new Point(0, 62);
            _cardBanner.Width = w;
            int gap = 12;
            int cw = Math.Max(100, (w - gap * 3) / 4);
            for (int i = 0; i < 4; i++)
            {
                int cx = i * (cw + gap);
                int thisW = (i == 3) ? Math.Max(100, w - cx) : cw;
                _metricCards[i].Location = new Point(cx, 114);
                _metricCards[i].Size = new Size(thisW, 90);
            }
            _cardImpact.Location = new Point(0, 214);
            _cardImpact.Width = w;
            _cardSwitches.Location = new Point(0, 384);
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
            if (g == null || string.IsNullOrEmpty(g.ExePath) || !File.Exists(g.ExePath)) return null;
            Image cached;
            if (_gameIconCache.TryGetValue(g.ExePath, out cached)) return cached;
            try
            {
                using (Icon ic = Icon.ExtractAssociatedIcon(g.ExePath))
                {
                    if (ic != null)
                    {
                        Bitmap bmp = ic.ToBitmap();
                        _gameIconCache[g.ExePath] = bmp;
                        return bmp;
                    }
                }
            }
            catch { }
            return null;
        }

        private void BuildGamesPage(Panel p)
        {
            AddPageHeader(p, "Spiele & FPS-Tuner", "Schreibt echte FPS- & Grafik-Einstellungen direkt in Spiel-Configs (Roblox, Unreal, CS2, AC/ACC, BeamNG, Rocket League, ETS2)");

            RoundedCard hwCard = new RoundedCard { Location = new Point(24, 74), Size = new Size(p.Width - 48, 46), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Color.FromArgb(18, 25, 38), BorderColor = Color.FromArgb(46, 72, 118), AccentTopColor = Theme.AccentCyan };
            p.Controls.Add(hwCard);
            hwCard.Controls.Add(new Label
            {
                Dock = DockStyle.Fill, Padding = new Padding(14, 0, 14, 0), TextAlign = ContentAlignment.MiddleLeft,
                ForeColor = Theme.AccentCyan, Font = Theme.FontBold85, UseMnemonic = false,
                Text = string.Format("Hardware:  GPU: {0} ({1} GB, Stufe {2}/5)   •   RAM: {3} GB   •   Monitor: {4}×{5} @ {6} Hz", _hw.GpuName, _hw.GpuVramGB, _hw.GpuTier, _hw.RamGB, _hw.ScreenWidth, _hw.ScreenHeight, _hw.RefreshRateHz)
            });

            RoundedCard leftCard = new RoundedCard { Location = new Point(24, 130), Size = new Size(326, p.Height - 150), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left };
            p.Controls.Add(leftCard);
            leftCard.Controls.Add(new Label { Text = "Deine Spiele (mit echtem App-Icon)", Font = Theme.FontBold95, ForeColor = Theme.TextPrimary, Location = new Point(14, 12), Size = new Size(298, 20), UseMnemonic = false });

            _listGames = new ListBox
            {
                Location = new Point(14, 40), Size = new Size(298, leftCard.Height - 102),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 42, Font = Theme.FontReg95
            };
            _listGames.DrawItem += DrawGameRow;
            _listGames.SelectedIndexChanged += delegate(object s, EventArgs e) { OnGameSelectionChanged(); };
            leftCard.Controls.Add(_listGames);

            ModernButton btnScan = CreateAnchoredBtn("Neu scannen", 14, leftCard.Height - 48, 132, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnScan.Click += delegate(object s, EventArgs e) { RefreshGamesList(); }; leftCard.Controls.Add(btnScan);

            ModernButton btnAddExe = CreateAnchoredBtn("+ Spiel (.exe)", 156, leftCard.Height - 48, 156, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Right);
            btnAddExe.Click += delegate(object s, EventArgs e) { AddCustomGameExe(); }; leftCard.Controls.Add(btnAddExe);

            RoundedCard rightCard = new RoundedCard { Location = new Point(364, 130), Size = new Size(p.Width - 388, p.Height - 150), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, AccentTopColor = Theme.AccentPurple };
            p.Controls.Add(rightCard);

            _lblGameDetailTitle = new Label { Text = "Wähle links ein Spiel aus", Font = Theme.FontMetric, ForeColor = Theme.TextPrimary, Location = new Point(18, 16), Size = new Size(rightCard.Width - 36, 28), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblGameDetailTitle);

            _lblGameDetailInfo = new Label { Text = "Plattform & erkannte Config-Datei erscheinen hier.", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(18, 46), Size = new Size(rightCard.Width - 36, 38), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblGameDetailInfo);

            rightCard.Controls.Add(new Label { Text = "Gewünschte Ziel-FPS:", Font = Theme.FontBold95, ForeColor = Theme.TextPrimary, Location = new Point(18, 94), Size = new Size(156, 24), UseMnemonic = false });

            _cmbTargetFps = new ComboBox { Location = new Point(178, 92), Size = new Size(220, 28), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbTargetFps.Items.AddRange(new object[] { "60 FPS  (Maximale Grafik)", "90 FPS  (Sehr flüssig)", "120 FPS (Hohe FPS)", "144 FPS (Monitor-Flüssig)", "165 FPS (Monitor-Maximum)", "240 FPS (Esport-Limit)", "250 FPS (High-Hz Limit)" });
            _cmbTargetFps.SelectedIndex = (_hw.RefreshRateHz >= 160) ? 4 : ((_hw.RefreshRateHz >= 140) ? 3 : 0);
            _cmbTargetFps.SelectedIndexChanged += delegate(object s, EventArgs e) { if (!_loadingGameSelection) UpdateSelectedGamePanel(); };
            rightCard.Controls.Add(_cmbTargetFps);

            ModernButton btnOpenCfg = CreateAnchoredBtn("Config öffnen", rightCard.Width - 134, 88, 116, Color.FromArgb(38, 48, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnOpenCfg.Height = 30;
            btnOpenCfg.Click += delegate(object s, EventArgs e) { OpenSelectedGameConfigFile(); };
            rightCard.Controls.Add(btnOpenCfg);

            _lblRecProfile = new Label { Text = "Empfohlenes Profil: --", Font = Theme.FontCardTitle, ForeColor = Theme.AccentGreen, Location = new Point(18, 130), Size = new Size(rightCard.Width - 36, 24), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblRecProfile);

            _lblRecMatrix = new Label { Text = "", Font = Theme.FontMono95, ForeColor = Theme.TextPrimary, BackColor = Theme.InputBg, Padding = new Padding(12), Location = new Point(18, 160), Size = new Size(rightCard.Width - 36, rightCard.Height - 268), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblRecMatrix);

            _lblRecApplyStatus = new Label { Text = "Hinweis: Spiel vor dem Anwenden schließen (oder danach neu starten), damit die neue Config-Datei eingelesen wird.", Font = Theme.FontReg8, ForeColor = Theme.TextSecondary, Location = new Point(18, rightCard.Height - 98), Size = new Size(rightCard.Width - 36, 40), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, UseMnemonic = false };
            rightCard.Controls.Add(_lblRecApplyStatus);

            ModernButton btnApply = CreateAnchoredBtn("✓ In Spiel-Config speichern", 18, rightCard.Height - 48, 210, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Left);
            btnApply.Click += delegate(object s, EventArgs e) { ApplySelectedGameOptimization(); }; rightCard.Controls.Add(btnApply);

            ModernButton btnLaunch = CreateAnchoredBtn("⚡ Turbo & Starten ▶", 238, rightCard.Height - 48, 178, Theme.AccentGreen, AnchorStyles.Bottom | AnchorStyles.Left);
            btnLaunch.Click += delegate(object s, EventArgs e) { BoostAndLaunchSelectedGame(); }; rightCard.Controls.Add(btnLaunch);
        }

        private void DrawGameRow(object sender, DrawItemEventArgs e)
        {
            if (e.Index < 0 || e.Index >= _games.Count) return;
            GameEntry g = _games[e.Index];
            bool sel = (e.State & DrawItemState.Selected) != 0;
            Graphics gr = e.Graphics;
            gr.SmoothingMode = SmoothingMode.AntiAlias;

            Color bg = sel ? Color.FromArgb(35, 49, 74) : ((e.Index % 2 == 0) ? Theme.InputBg : Color.FromArgb(18, 23, 33));
            using (SolidBrush br = new SolidBrush(bg)) gr.FillRectangle(br, e.Bounds);
            if (sel)
            {
                using (SolidBrush bar = new SolidBrush(Theme.AccentCyan))
                    gr.FillRectangle(bar, e.Bounds.X, e.Bounds.Y + 4, 3, e.Bounds.Height - 8);
            }

            // Draw real extracted game icon!
            Image img = GetGameIconCached(g);
            if (img != null)
            {
                gr.DrawImage(img, new Rectangle(e.Bounds.X + 10, e.Bounds.Y + 7, 26, 26));
            }
            else
            {
                using (SolidBrush fb = new SolidBrush(Color.FromArgb(40, 50, 70)))
                using (GraphicsPath fp = Theme.CreateRoundedRect(new Rectangle(e.Bounds.X + 10, e.Bounds.Y + 7, 26, 26), 6))
                    gr.FillPath(fb, fp);
                TextRenderer.DrawText(gr, "▶", Theme.FontBold85, new Rectangle(e.Bounds.X + 10, e.Bounds.Y + 7, 26, 26), Theme.AccentCyan, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
            }

            bool hasRealCfg = (g.ConfigType != "DirectX" && !string.IsNullOrEmpty(g.ConfigPath));
            int badgeW = hasRealCfg ? 66 : 44;
            Rectangle badgeRect = new Rectangle(e.Bounds.Right - badgeW - 8, e.Bounds.Y + 11, badgeW, 20);
            using (GraphicsPath bp = Theme.CreateRoundedRect(badgeRect, 5))
            using (SolidBrush bb = new SolidBrush(hasRealCfg ? Color.FromArgb(18, 56, 44) : Color.FromArgb(32, 42, 60)))
                gr.FillPath(bb, bp);
            TextRenderer.DrawText(gr, hasRealCfg ? "✓ CONFIG" : "GPU", Theme.FontBold75, badgeRect, hasRealCfg ? Theme.AccentGreen : Theme.TextSecondary, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);

            int textW = Math.Max(80, badgeRect.Left - (e.Bounds.X + 46));
            TextRenderer.DrawText(gr, g.Name, Theme.FontBold9, new Rectangle(e.Bounds.X + 44, e.Bounds.Y + 4, textW, 18), Theme.TextPrimary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            TextRenderer.DrawText(gr, g.Source + (hasRealCfg ? (" • " + g.ConfigType) : ""), Theme.FontReg8, new Rectangle(e.Bounds.X + 44, e.Bounds.Y + 22, textW, 15), Theme.TextSecondary, TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void OpenSelectedGameConfigFile()
        {
            int idx = _listGames.SelectedIndex;
            if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx];
            if (!string.IsNullOrEmpty(g.ConfigPath) && File.Exists(g.ConfigPath))
            {
                try { Process.Start("notepad.exe", "\"" + g.ConfigPath + "\""); } catch { }
            }
            else if (!string.IsNullOrEmpty(g.ConfigPath) && Directory.Exists(g.ConfigPath))
            {
                try { Process.Start("explorer.exe", "\"" + g.ConfigPath + "\""); } catch { }
            }
            else
            {
                ShowToast("Keine Config-Datei", "Für " + g.Name + " wurde keine lokale INI/JSON-Config erkannt.", Theme.AccentAmber);
            }
        }

        private void BuildOptimizePage(Panel p)
        {
            _optScroll = new VerticalScrollPanel { Dock = DockStyle.Fill };
            p.Controls.Add(_optScroll);

            AddPageHeader(_optScroll, "System & Optimierung", "Klicke bei jeder Karte auf [?] für die genaue Erklärung — inklusive Edge/Widgets-Prozessbremse");

            RoundedCard expCard = new RoundedCard { Location = new Point(0, 62), Size = new Size(780, 76), BackColor = Color.FromArgb(20, 28, 44), BorderColor = Color.FromArgb(48, 76, 128) };
            _optScroll.Controls.Add(expCard);

            _lblOptExplainTitle = new Label { Text = "ℹ  Detail-Erklärung: Klicke auf ein [?] oder einen Schalter", Font = Theme.FontBold95, ForeColor = Theme.AccentCyan, Location = new Point(14, 10), Size = new Size(750, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            expCard.Controls.Add(_lblOptExplainTitle);

            _lblOptExplainBody = new Label { Text = "Alle Tweaks hier sind sicher, sauber rückgängig machbar und sparen direkt Windows-Prozesse, RAM, SSD-Speicher oder Latenz ein.", Font = Theme.FontReg85, ForeColor = Theme.TextPrimary, Location = new Point(14, 32), Size = new Size(750, 38), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            expCard.Controls.Add(_lblOptExplainBody);

            RoundedCard diskCard = new RoundedCard { Location = new Point(0, 150), Size = new Size(384, 178) };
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

            RoundedCard cleanCard = new RoundedCard { Location = new Point(396, 150), Size = new Size(384, 178) };
            _optScroll.Controls.Add(cleanCard);
            AddCardTitleWithHelp(cleanCard, "Speicher, Shader-Cache & Ping", "Temp, DirectX-Shader, RAM-Trim & DNS",
                "Speicher, DirectX Shader-Cache & DNS-Reset",
                "• Temp & Papierkorb: gibt SSD-Speicher frei.\n• Shader-Cache: löscht alte DirectX/AMD/NVIDIA-Shader gegen Mikroruckler nach Treiber-Updates.\n• RAM-Boost: trimmt ungenutzten Speicher.\n• DNS-Reset: leert veraltete Netzwerk-Routen.");

            ModernButton btnTemp = new ModernButton { Text = "Temp-Dateien", Location = new Point(16, 56), Size = new Size(112, 34), FillColor = Theme.AccentGreen, HoverColor = Color.FromArgb(34, 206, 148) };
            btnTemp.Click += delegate(object s, EventArgs e) { CleanTempFiles(); }; cleanCard.Controls.Add(btnTemp);

            ModernButton btnShader = new ModernButton { Text = "Shader-Cache", Location = new Point(136, 56), Size = new Size(114, 34), FillColor = Theme.AccentAmber, HoverColor = Color.FromArgb(252, 180, 48) };
            btnShader.Click += delegate(object s, EventArgs e) { CleanShaderCache(); }; cleanCard.Controls.Add(btnShader);

            ModernButton btnBin = new ModernButton { Text = "Papierkorb", Location = new Point(258, 56), Size = new Size(110, 34), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92) };
            btnBin.Click += delegate(object s, EventArgs e) { EmptyRecycleBin(); }; cleanCard.Controls.Add(btnBin);

            ModernButton btnDns = CreateAnchoredBtn("DNS-Cache leeren (Netzwerk-Reset)", 16, 98, 352, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            btnDns.Height = 32; btnDns.Click += delegate(object s, EventArgs e) { FlushDnsCache(); }; cleanCard.Controls.Add(btnDns);

            ModernButton btnRam = CreateAnchoredBtn("RAM-Boost (Arbeitsspeicher trimmen)", 16, 136, 352, Theme.AccentPurple, AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right);
            btnRam.Height = 32; btnRam.Click += delegate(object s, EventArgs e) { RunRamBoost(); }; cleanCard.Controls.Add(btnRam);

            RoundedCard powerCard = new RoundedCard { Location = new Point(0, 340), Size = new Size(780, 232) };
            _optScroll.Controls.Add(powerCard);
            AddCardTitleWithHelp(powerCard, "Gaming-Tweaks, Prozess-Bremsen & Energieprofil", "Stoppt dauerhaft heimliche Edge/Widgets-Prozesse + CPU-Energieprofil",
                "Prozess-Bremsen & Windows-Gaming-Tweaks",
                "• Edge/Chrome Hintergrund aus: Verhindert, dass Edge Startup-Boost heimlich 10–15 Prozesse startet.\n• Widgets aus: Verhindert, dass Windows Widgets ständig WebView2-Prozesse im Hintergrund nachlädt.\n• Taskleiste „Task beenden“: Fügt im Rechtsklick auf Taskleisten-Symbole „Task beenden“ hinzu.\n• GameDVR aus & 1:1 Maus: Bessere 1%-Lows & präzises Zielen.");

            _lblPowerPlan = new Label { Location = new Point(400, 12), Size = new Size(330, 22), Anchor = AnchorStyles.Top | AnchorStyles.Right, ForeColor = Theme.AccentCyan, Font = Theme.FontBold85, TextAlign = ContentAlignment.MiddleRight };
            powerCard.Controls.Add(_lblPowerPlan);

            ModernButton btnBal = new ModernButton { Text = "Ausbalanciert", Location = new Point(16, 54), Size = new Size(125, 32), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92) };
            btnBal.Click += delegate(object s, EventArgs e) { SetPowerPlan("381b4222-f694-41f0-9685-ff5bb260df2e", "Ausbalanciert"); }; powerCard.Controls.Add(btnBal);

            ModernButton btnHigh = new ModernButton { Text = "Höchstleistung", Location = new Point(149, 54), Size = new Size(132, 32), FillColor = Theme.AccentBlue, HoverColor = Color.FromArgb(84, 149, 255) };
            btnHigh.Click += delegate(object s, EventArgs e) { SetPowerPlan("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Höchstleistung"); }; powerCard.Controls.Add(btnHigh);

            ModernButton btnUlt = new ModernButton { Text = "Ultimative Leistung", Location = new Point(289, 54), Size = new Size(152, 32), FillColor = Theme.AccentPurple, HoverColor = Color.FromArgb(158, 114, 255) };
            btnUlt.Click += delegate(object s, EventArgs e) { ActivateUltimatePowerPlan(); }; powerCard.Controls.Add(btnUlt);

            ModernButton btnWinSec = CreateAnchoredBtn("Kernisolierung / VBS öffnen", 452, 54, 174, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnWinSec.Height = 32;
            btnWinSec.Click += delegate(object s, EventArgs e)
            {
                try { Process.Start(new ProcessStartInfo("windowsdefender://coreisolation") { UseShellExecute = true }); } catch { }
                ShowExplanation("Kernisolierung / Speicher-Integrität (VBS)", "Speicher-Integrität kann in CPU-lastigen Spielen 5–10% FPS kosten. Du kannst es im geöffneten Windows-Fenster gezielt prüfen.");
            };
            powerCard.Controls.Add(btnWinSec);

            ModernButton btnExp = CreateAnchoredBtn("Explorer neu laden", 634, 54, 130, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnExp.Height = 32; btnExp.Click += delegate(object s, EventArgs e) { RestartExplorer(); }; powerCard.Controls.Add(btnExp);

            _tglBrowserBg = AddCompactToggle(powerCard, 16, 100, 240, "Edge/Chrome Boost aus (-15 Proz.)", AppSettings.IsBrowserBgDisabled(), Theme.AccentRed);
            _tglBrowserBg.CheckedChanged += delegate(object s, EventArgs e) { AppSettings.SetBrowserBgDisabled(_tglBrowserBg.Checked); ShowExplanation("Browser-Hintergrund-Boost", _tglBrowserBg.Checked ? "AUS: Microsoft Edge, Chrome & Brave starten keine heimlichen Hintergrundprozesse mehr." : "Standard aktiv."); };

            _tglWidgets = AddCompactToggle(powerCard, 268, 100, 240, "Windows Widgets aus (-10 Proz.)", AppSettings.IsWidgetsDisabled(), Theme.AccentAmber);
            _tglWidgets.CheckedChanged += delegate(object s, EventArgs e) { AppSettings.SetWidgetsDisabled(_tglWidgets.Checked); ShowExplanation("Windows Widgets", _tglWidgets.Checked ? "Deaktiviert: Stoppt dauerhafte EdgeWebView2-Prozesse im Hintergrund." : "Widgets wieder aktiv."); };

            _tglTaskbarEndTask = AddCompactToggle(powerCard, 520, 100, 244, "Taskleiste: „Task beenden“", AppSettings.IsTaskbarEndTaskEnabled(), Theme.AccentGreen);
            _tglTaskbarEndTask.CheckedChanged += delegate(object s, EventArgs e) { AppSettings.SetTaskbarEndTask(_tglTaskbarEndTask.Checked); ShowExplanation("Rechtsklick „Task beenden“", _tglTaskbarEndTask.Checked ? "Aktiviert: Rechtsklick auf ein Taskleisten-Symbol zeigt jetzt direkt „Task beenden“." : "Deaktiviert."); };

            _tglGameDvr = AddCompactToggle(powerCard, 16, 164, 366, "GameDVR / Hintergrund-Aufnahmen aus (bessere 1%-Lows)", AppSettings.IsGameDvrDisabled(), Theme.AccentPurple);
            _tglGameDvr.CheckedChanged += delegate(object s, EventArgs e) { AppSettings.SetGameDvrDisabled(_tglGameDvr.Checked); ShowExplanation("GameDVR aus", _tglGameDvr.Checked ? "Deaktiviert & Windows Spielemodus aktiv." : "Standard wiederhergestellt."); };

            _tglMouseAccel = AddCompactToggle(powerCard, 396, 164, 368, "Mausbeschleunigung aus (1:1 Raw Aim für Shooter)", NativeMethods.IsMouseAccelDisabled(), Theme.AccentCyan);
            _tglMouseAccel.CheckedChanged += delegate(object s, EventArgs e) { NativeMethods.SetMouseAccelDisabled(_tglMouseAccel.Checked); ShowExplanation("Mausbeschleunigung (1:1 Aim)", _tglMouseAccel.Checked ? "Ausgeschaltet — exakt lineare 1:1 Mausbewegung." : "Wieder eingeschaltet."); };

            RoundedCard startCard = new RoundedCard { Location = new Point(0, 584), Size = new Size(780, 184) };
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
                expCard.Width = w;
                int half = (w - 12) / 2;
                diskCard.Width = half;
                cleanCard.Location = new Point(half + 12, 150);
                cleanCard.Width = w - half - 12;
                powerCard.Width = w;
                startCard.Width = w;
                _optScroll.ResumeLayout(true);
                _optScroll.SuppressHorizontalScroll();
            };
            _optScroll.Resize += delegate(object s, EventArgs e) { layoutOpt(); };
            layoutOpt();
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
                Text = "TrueClose sucht automatisch beim Start nach neuen Updates. Wenn eine neue Version verfügbar ist, kannst du sie hier mit einem Klick herunterladen und installieren.",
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

            Action layoutUpd = delegate()
            {
                int w = scroll.ContentWidth;
                foreach (Control c in scroll.Controls) if (c is Label) c.Width = Math.Max(200, w - c.Left);
                statusCard.Width = w;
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
                            _navButtons[6].Text = "Updates • NEU";
                            _navButtons[6].Invalidate();
                            AddLog("Update verfügbar: TrueClose v" + res.LatestVersion + " auf GitHub gefunden.");
                            ShowToast("↓  TrueClose v" + res.LatestVersion + " verfügbar!", "Öffne den Reiter „Updates“ zum 1-Klick-Aktualisieren.", Theme.AccentBlue);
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

        private RoundedCard CreateMetricCard(Control parent, string label, out Label valueLbl)
        {
            RoundedCard c = new RoundedCard { Size = new Size(180, 90) }; parent.Controls.Add(c);
            c.Controls.Add(new Label { Text = label, Font = Theme.FontBold75, ForeColor = Theme.TextSecondary, Location = new Point(14, 12), Size = new Size(152, 16), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right });
            valueLbl = new Label { Text = "--", Font = Theme.FontMetric, ForeColor = Theme.TextPrimary, Location = new Point(12, 32), Size = new Size(156, 30), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            c.Controls.Add(valueLbl); return c;
        }

        private ModernToggle AddToggleRow(Control parent, int y, string title, string desc, bool initial, Color activeColor)
        {
            parent.Controls.Add(new Label { Text = title, Font = Theme.FontBold9, ForeColor = Theme.TextPrimary, Location = new Point(16, y), Size = new Size(parent.Width - 90, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right });
            parent.Controls.Add(new Label { Text = desc, Font = Theme.FontReg8, ForeColor = Theme.TextSecondary, Location = new Point(16, y + 17), Size = new Size(parent.Width - 90, 15), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right });
            ModernToggle tgl = new ModernToggle { Location = new Point(parent.Width - 62, y + 5), Anchor = AnchorStyles.Top | AnchorStyles.Right, ActiveColor = activeColor, Checked = initial };
            parent.Controls.Add(tgl); return tgl;
        }

        private ModernToggle AddCompactToggle(Control parent, int x, int y, int width, string title, bool initial, Color activeColor)
        {
            Panel box = new Panel { Location = new Point(x, y), Size = new Size(width, 52), BackColor = Theme.InputBg }; parent.Controls.Add(box);
            box.Controls.Add(new Label { Text = title, ForeColor = Theme.TextPrimary, Font = Theme.FontBold85, Location = new Point(10, 6), Size = new Size(width - 66, 40), TextAlign = ContentAlignment.MiddleLeft });
            ModernToggle t = new ModernToggle { Location = new Point(width - 54, 14), ActiveColor = activeColor, Checked = initial };
            box.Controls.Add(t); return t;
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
            if (idx == 3) { RefreshDrives(); RefreshPowerPlanDisplay(); RefreshStartupList(); }
            if (idx == 4) RefreshWhitelistUI();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyDarkTitleBar(Handle);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_KILL_ACTIVE, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.X);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_CLEAN_ALL, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.C);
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
            _monitorTimer.Stop(); _statsTimer.Stop(); _selfTrimTimer.Stop();
            if (_hud != null && !_hud.IsDisposed) _hud.Close();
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
                _trayIcon.Text = "TrueClose 4.4 — Spiel geschützt";
            }
            else if (_settings.AutoCloseEnabled)
            {
                _lblGameBadge.Text = _settings.StrictTaskbarGuard ? "●  ULTRA-CLEAN AKTIV" : "●  AUTO-X AKTIV";
                _lblGameBadge.BackColor = Color.FromArgb(18, 48, 38); _lblGameBadge.ForeColor = Theme.AccentGreen;
                _trayIcon.Text = "TrueClose 4.4 — Ultra-Light Aktiv";
            }
            else
            {
                _lblGameBadge.Text = "●  PAUSIERT";
                _lblGameBadge.BackColor = Color.FromArgb(68, 48, 18); _lblGameBadge.ForeColor = Theme.AccentAmber;
                _trayIcon.Text = "TrueClose 4.4 — Pausiert";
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

            int totalProcs; HashSet<uint> openPids;
            List<ProcessSummary> apps = _engine.GetRunningUserApps(_settings, out totalProcs, out openPids);
            int bgCount = 0; bool gameActive = false;
            foreach (ProcessSummary a in apps)
            {
                if (a.Status == AppStatus.Game) gameActive = true;
                if (a.Status == AppStatus.Background || a.Status == AppStatus.Suspended || a.Status == AppStatus.Bloat) bgCount++;
            }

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
            if (_hud.Visible) _hud.UpdateStats(_settings.AutoCloseEnabled, gameActive, cpuPct, ramPct, bgCount, totalProcs);
        }

        private void RefreshRunningAppsList()
        {
            int totalProcs; HashSet<uint> openPids;
            List<ProcessSummary> all = _engine.GetRunningUserApps(_settings, out totalProcs, out openPids);
            string filter = (_txtAppSearch.Text ?? "").Trim().ToLowerInvariant();
            _displayedApps = new List<ProcessSummary>();
            int cleanableApps = 0; int cleanableProcs = 0; long totalKB = 0;

            foreach (ProcessSummary a in all)
            {
                totalKB += a.RamKB;
                if (a.Status == AppStatus.Background || a.Status == AppStatus.Suspended || a.Status == AppStatus.Bloat)
                { cleanableApps++; cleanableProcs += a.Count; }
                if (filter.Length == 0 || a.DisplayName.ToLowerInvariant().Contains(filter) || a.Name.ToLowerInvariant().Contains(filter))
                    _displayedApps.Add(a);
            }

            _listApps.BeginUpdate(); _listApps.Items.Clear();
            foreach (ProcessSummary a in _displayedApps) _listApps.Items.Add(a.DisplayName);
            _listApps.EndUpdate();
            _lblAppsSummary.Text = string.Format("Windows-Prozesse: {0}  •  Aufräumbar: {1} Apps ({2} Proz.)  •  {3:F0} MB", totalProcs, cleanableApps, cleanableProcs, totalKB / 1024.0);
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
            int count; long beforeMB; long afterMB;
            long freed = _engine.BoostWorkingSetRam(out count, out beforeMB, out afterMB);
            _sessionFreedMB += freed; _settings.LifetimeFreedMB += freed; _settings.Save();
            string msg = string.Format("RAM-Boost: {0:F2} GB → {1:F2} GB (-{2} MB sofort frei, {3} Prozesse getrimmt)", beforeMB / 1024.0, afterMB / 1024.0, freed, count);
            _lblImpactSummary.Text = msg; _lblLastConfirm.Text = "✓  " + msg; AddLog(msg);
            RefreshStatsAndHud();
            ShowToast("✓  RAM-Boost abgeschlossen", string.Format("{0:F2} → {1:F2} GB (-{2} MB frei)", beforeMB / 1024.0, afterMB / 1024.0, freed), Theme.AccentPurple);
        }

        // --- GAMES ---
        private void RefreshGamesList()
        {
            _games = GameScanner.ScanAllGames(_settings.CustomGameExes);
            _listGames.BeginUpdate();
            _listGames.Items.Clear();
            foreach (GameEntry g in _games) _listGames.Items.Add(g.Name);
            _listGames.EndUpdate();
            if (_games.Count > 0) _listGames.SelectedIndex = 0;
        }

        private int GetSelectedTargetFps()
        {
            int[] m = new int[] { 60, 90, 120, 144, 165, 240, 250 };
            int i = _cmbTargetFps.SelectedIndex;
            return (i >= 0 && i < m.Length) ? m[i] : 144;
        }

        private void SelectClosestFpsIndex(int fps)
        {
            int[] m = new int[] { 60, 90, 120, 144, 165, 240, 250 };
            int bestIdx = 0; int bestDiff = int.MaxValue;
            for (int i = 0; i < m.Length; i++)
            {
                int diff = Math.Abs(m[i] - fps);
                if (diff < bestDiff) { bestDiff = diff; bestIdx = i; }
            }
            _cmbTargetFps.SelectedIndex = bestIdx;
        }

        private void OnGameSelectionChanged()
        {
            int idx = _listGames.SelectedIndex;
            if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx];
            _loadingGameSelection = true;
            try
            {
                int defaultFps = (_hw.RefreshRateHz >= 240) ? 240 : ((_hw.RefreshRateHz >= 160) ? 165 : ((_hw.RefreshRateHz >= 140) ? 144 : 120));
                int currentGameFps = GameScanner.ReadCurrentGameFpsLimit(g, defaultFps);
                SelectClosestFpsIndex(currentGameFps);
            }
            finally { _loadingGameSelection = false; }
            UpdateSelectedGamePanel();
        }

        private void UpdateSelectedGamePanel()
        {
            int idx = _listGames.SelectedIndex; if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx]; int fps = GetSelectedTargetFps();
            GraphicsRecommendation rec = GameScanner.ComputeRecommendation(_hw, fps);
            _lblGameDetailTitle.Text = g.Name;

            bool hasCfg = (g.ConfigType != "DirectX" && !string.IsNullOrEmpty(g.ConfigPath));
            string cfgInfo = hasCfg
                ? ("✓ Echte " + g.ConfigType + "-Config erkannt → wird direkt beschrieben!")
                : "⚠ Keine lokale INI/JSON-Config gefunden (GPU-Höchstleistung wird gesetzt; Werte im Spielmenü übernehmen)";

            _lblGameDetailInfo.Text = string.Format("Plattform: {0}  •  {1}\nConfig: {2}", g.Source, cfgInfo, hasCfg ? g.ConfigPath : (g.ExePath ?? g.InstallDir));
            _lblGameDetailInfo.ForeColor = hasCfg ? Theme.AccentGreen : Theme.AccentAmber;
            _lblRecProfile.Text = string.Format("Ziel: {0} FPS  →  Profil: {1}", fps, rec.ProfileLabel);

            StringBuilder sb = new StringBuilder();
            sb.AppendLine(string.Format("  Auflösung:       {0} × {1}  (Render-Skala: {2}%)", _hw.ScreenWidth, _hw.ScreenHeight, rec.ResolutionScalePct));
            sb.AppendLine(string.Format("  FPS-Limit:       {0} FPS  (VSync: Aus)", rec.TargetFps));
            sb.AppendLine(string.Format("  Texturen:        {0}", rec.Textures));
            sb.AppendLine(string.Format("  Schatten:        {0}", rec.Shadows));
            sb.AppendLine(string.Format("  Effekte:         {0}", rec.Effects));
            sb.AppendLine(string.Format("  Sichtweite:      {0}", rec.ViewDistance));
            sb.AppendLine(string.Format("  Post-Processing: {0}", rec.PostProcessing));
            sb.AppendLine(string.Format("  Upscaling:       {0}", rec.Upscaling));
            sb.AppendLine(); sb.AppendLine("  " + rec.Summary);
            _lblRecMatrix.Text = sb.ToString();
        }

        private void ApplySelectedGameOptimization()
        {
            int idx = _listGames.SelectedIndex; if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx]; int fps = GetSelectedTargetFps();
            bool running = GameScanner.IsGameCurrentlyRunning(g);
            bool wroteConfig;
            string res = GameScanner.ApplyGameProfile(g, GameScanner.ComputeRecommendation(_hw, fps), out wroteConfig);

            if (running && wroteConfig)
            {
                _lblRecApplyStatus.Text = "⚠  " + g.Name + " läuft gerade! Bitte Spiel schließen & neu öffnen, sonst überschreibt das Spiel die Config beim Beenden. (" + res + ")";
                _lblRecApplyStatus.ForeColor = Theme.AccentAmber;
                ShowToast("⚠  " + g.Name + " bitte neu starten!", "Config wurde geschrieben, aber das Spiel läuft gerade.", Theme.AccentAmber);
            }
            else
            {
                _lblRecApplyStatus.Text = (wroteConfig ? "✓  " : "ℹ  ") + res;
                _lblRecApplyStatus.ForeColor = wroteConfig ? Theme.AccentGreen : Theme.AccentCyan;
                ShowToast((wroteConfig ? "✓  " : "ℹ  ") + g.Name + " (" + fps + " FPS)", res, wroteConfig ? Theme.AccentGreen : Theme.AccentBlue);
            }
            AddLog(string.Format("FPS-Tuner ({0} @ {1} FPS): {2}", g.Name, fps, res));
        }

        private void BoostAndLaunchSelectedGame()
        {
            int idx = _listGames.SelectedIndex; if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx]; RunGamingTurbo();
            try
            {
                if (!string.IsNullOrEmpty(g.LaunchUri)) Process.Start(new ProcessStartInfo(g.LaunchUri) { UseShellExecute = true });
                else if (!string.IsNullOrEmpty(g.ExePath) && File.Exists(g.ExePath)) Process.Start(new ProcessStartInfo(g.ExePath) { WorkingDirectory = Path.GetDirectoryName(g.ExePath), UseShellExecute = true });
                AddLog("Spiel mit Gaming-Turbo gestartet: " + g.Name);
            }
            catch { ShowToast("Start fehlgeschlagen", "Konnte " + g.Name + " nicht direkt starten.", Theme.AccentAmber); }
        }

        private void AddCustomGameExe()
        {
            using (OpenFileDialog ofd = new OpenFileDialog { Title = "Spiel-Datei (.exe) auswählen", Filter = "Spiele (*.exe)|*.exe" })
                if (ofd.ShowDialog() == DialogResult.OK && !_settings.CustomGameExes.Contains(ofd.FileName))
                { _settings.CustomGameExes.Add(ofd.FileName); _settings.Save(); RefreshGamesList(); }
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
            long freedMB = CleanFolderSafe(Path.GetTempPath()) / (1024 * 1024);
            AddLog(string.Format("Temp-Ordner bereinigt (~{0} MB frei)", freedMB)); UpdateSelectedDriveInfo();
            ShowToast("✓  Temp-Dateien bereinigt", string.Format("~{0} MB Speicherplatz frei", freedMB), Theme.AccentGreen);
        }

        private void CleanShaderCache()
        {
            string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            long freed = 0;
            foreach (string d in new string[] { Path.Combine(la, "D3DSCache"), Path.Combine(la, @"AMD\DxCache"), Path.Combine(la, @"AMD\DxcCache"), Path.Combine(la, @"NVIDIA\DXCache"), Path.Combine(la, @"NVIDIA\GLCache") })
                freed += CleanFolderSafe(d);
            long mb = freed / (1024 * 1024);
            AddLog(string.Format("Shader-Cache geleert (~{0} MB frei)", mb)); UpdateSelectedDriveInfo();
            ShowToast("✓  Shader-Cache geleert", string.Format("~{0} MB veraltete Shader entfernt", mb), Theme.AccentAmber);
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
            try { NativeMethods.SHEmptyRecycleBin(Handle, null, 7); AddLog("Papierkorb geleert."); UpdateSelectedDriveInfo(); ShowToast("✓  Papierkorb geleert", "Speicherplatz freigegeben.", Theme.AccentGreen); }
            catch { }
        }

        private void FlushDnsCache()
        {
            try
            {
                using (Process pr = Process.Start(new ProcessStartInfo("ipconfig.exe", "/flushdns") { CreateNoWindow = true, UseShellExecute = false })) pr.WaitForExit(3000);
                AddLog("DNS-Cache geleert."); ShowToast("✓  DNS-Cache geleert", "Netzwerk-Zwischenspeicher zurückgesetzt.", Theme.AccentCyan);
            }
            catch { }
        }

        private void RestartExplorer()
        {
            try
            {
                foreach (Process p in Process.GetProcessesByName("explorer")) { try { p.Kill(); } catch { } finally { p.Dispose(); } }
                Thread.Sleep(400); Process.Start("explorer.exe"); AddLog("Windows-Explorer neu geladen.");
            }
            catch { }
        }

        private void RefreshPowerPlanDisplay()
        {
            try
            {
                using (Process pr = Process.Start(new ProcessStartInfo("powercfg.exe", "/getactivescheme") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }))
                {
                    string outStr = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(2000);
                    int p1 = outStr.IndexOf('('); int p2 = outStr.LastIndexOf(')');
                    if (p1 >= 0 && p2 > p1) { _lblPowerPlan.Text = "Aktiv: " + outStr.Substring(p1 + 1, p2 - p1 - 1); return; }
                }
            }
            catch { }
            _lblPowerPlan.Text = "Aktiv: Standard";
        }

        private void SetPowerPlan(string guid, string friendlyName)
        {
            try
            {
                using (Process pr = Process.Start(new ProcessStartInfo("powercfg.exe", "/setactive " + guid) { CreateNoWindow = true, UseShellExecute = false })) pr.WaitForExit(2000);
                RefreshPowerPlanDisplay(); AddLog("Energieprofil: " + friendlyName);
                ShowToast("✓  Energieprofil", "Aktiv: " + friendlyName, Theme.AccentBlue);
            }
            catch { }
        }

        private void ActivateUltimatePowerPlan()
        {
            try
            {
                string newGuid = "e9a42b02-d5df-448d-aa00-03f14749eb61";
                using (Process pr = Process.Start(new ProcessStartInfo("powercfg.exe", "-duplicatescheme " + newGuid) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true }))
                {
                    string txt = pr.StandardOutput.ReadToEnd(); pr.WaitForExit(2000);
                    foreach (string part in txt.Split(new char[] { ' ', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                        if (part.Length == 36 && part.Split('-').Length == 5) { newGuid = part; break; }
                }
                SetPowerPlan(newGuid, "Ultimative Leistung");
            }
            catch { SetPowerPlan("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Höchstleistung"); }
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
            while (_listLog.Items.Count > 250) _listLog.Items.RemoveAt(_listLog.Items.Count - 1);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            NativeMethods.SetProcessDPIAware();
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
