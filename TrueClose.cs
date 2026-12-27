using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.IO.Pipes;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;
using System.Reflection;
using Microsoft.Win32;

[assembly: AssemblyTitle("TrueClose")]
[assembly: AssemblyDescription("TrueClose PC Resource, Capture & Remote Companion")]
[assembly: AssemblyProduct("TrueClose")]
[assembly: AssemblyCompany("TrueClose Open Source")]
[assembly: AssemblyVersion("6.4.9.0")]
[assembly: AssemblyFileVersion("6.4.9.0")]

namespace TrueCloseApp
{

    static class AppInfo
    {
        public const string CurrentVersion = "6.4.9";
        public const string DefaultUpdateRepo = "kartbro6767/TrueClose";
        public const string CurrentChangelog =
            "• KRITISCHER FIX — Spiele werden NIEMALS mehr automatisch geschlossen (Dead by Daylight / UE / EAC Fix): Wenn ein Spiel-Bootstrapper (z. B. DeadByDaylight.exe) nach dem Start der echten Spiel-EXE (DeadByDaylight-Win64-Shipping.exe) beendet wird, bricht GameExitClean sofort ab — automatischer Exit-Cleanup fasst grundsätzlich NIEMALS laufende Spiele oder offene Fenster an\r\n" +
            "• Strikt sicherer Auto-Exit-Cleaner: Räumt nach echtem Spielende ausschließlich bekannte hängende Sub-Launcher-Reste (df_launcher, tbs_browser, UnrealCEFSubProcess, CrashReportClient, Delta-Force service) auf und prüft live, dass wirklich 0 Spielprozesse oder Fenster im Spielordner mehr laufen\r\n" +
            "• Manuelles Beenden bleibt im Spiele-Tab per „■ Spiel beenden“ verfügbar; RobloxCrashHandler bei offenem Roblox-Tray ebenfalls als aktiv geschützt";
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
            string platArg = Environment.Is64BitOperatingSystem ? "/platform:x64 " : "";
            string args = string.Format(
                "/nologo /target:winexe {0}/optimize+ /codepage:65001 {1}/out:\"{2}\" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll \"{3}\"",
                platArg, icoArg, newExe, tempCs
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

            if ((exitCode != 0 || !File.Exists(newExe)) && !string.IsNullOrEmpty(icoArg))
            {
                // Fallback: retry compilation cleanly without /win32icon in case an old/incompatible .ico is present
                try
                {
                    string noIcoArgs = string.Format(
                        "/nologo /target:winexe {0}/optimize+ /codepage:65001 /out:\"{1}\" /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll \"{2}\"",
                        platArg, newExe, tempCs
                    );
                    ProcessStartInfo psi2 = new ProcessStartInfo(csc, noIcoArgs) { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
                    using (Process pr2 = Process.Start(psi2))
                    {
                        compilerOut = pr2.StandardOutput.ReadToEnd() + "\n" + pr2.StandardError.ReadToEnd();
                        pr2.WaitForExit(30000);
                        exitCode = pr2.ExitCode;
                    }
                }
                catch { }
            }

            if (exitCode != 0 || !File.Exists(newExe))
            {
                string shortErr = compilerOut.Replace(InstallDir + "\\", "").Replace("\r", " ").Replace("\n", " ").Trim();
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
            sb.AppendLine("timeout /t 1 /nobreak >nul");
            sb.AppendLine("start \"\" \"" + currentExe + "\"");

            File.WriteAllText(bat, sb.ToString(), Encoding.Default);
            swapBatPath = bat;
            return null; // null = success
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
        public const uint PROCESS_TERMINATE = 0x0001;
        public const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;
        public const uint PROCESS_SET_LIMITED_INFORMATION = 0x2000;
        public const uint PROCESS_SET_QUOTA = 0x0100;
        public const uint ABOVE_NORMAL_PRIORITY_CLASS = 0x00008000;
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

        [DllImport("winmm.dll", CharSet = CharSet.Unicode)]
        public static extern int mciSendString(string command, StringBuilder buffer, int bufferSize, IntPtr hwndCallback);

        public static void TriggerWindowsDictation()
        {
            try
            {
                keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                keybd_event(0x48, 0, 0, UIntPtr.Zero);
                keybd_event(0x48, 0, 2, UIntPtr.Zero);
                keybd_event(0x5B, 0, 2, UIntPtr.Zero);
            }
            catch { }
        }

        [DllImport("user32.dll")]
        public static extern bool SetCursorPos(int X, int Y);

        [DllImport("user32.dll")]
        public static extern void mouse_event(uint dwFlags, int dx, int dy, int dwData, UIntPtr dwExtraInfo);

        [StructLayout(LayoutKind.Sequential)]
        public struct POINT
        {
            public int X;
            public int Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct CURSORINFO
        {
            public int cbSize;
            public int flags;
            public IntPtr hCursor;
            public POINT ptScreenPos;
        }

        [StructLayout(LayoutKind.Sequential)]
        public struct ICONINFO
        {
            public bool fIcon;
            public int xHotspot;
            public int yHotspot;
            public IntPtr hbmMask;
            public IntPtr hbmColor;
        }

        [DllImport("user32.dll")]
        public static extern bool GetCursorInfo(out CURSORINFO pci);

        [DllImport("user32.dll")]
        public static extern bool GetIconInfo(IntPtr hIcon, out ICONINFO piconinfo);

        [DllImport("user32.dll")]
        public static extern bool DrawIconEx(IntPtr hdc, int xLeft, int yTop, IntPtr hIcon, int cxWidth, int cyHeight, int istepIfAniCur, IntPtr hbrFlickerFreeDraw, int diFlags);

        [DllImport("gdi32.dll")]
        public static extern bool DeleteObject(IntPtr hObject);

        [DllImport("user32.dll")]
        public static extern bool GetCursorPos(out POINT lpPoint);

        private static ImageCodecInfo _cachedJpegCodec;

        public static byte[] CaptureScreenJpegBytes(int maxWidth, long quality)
        {
            try
            {
                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                int srcW = bounds.Width;
                int srcH = bounds.Height;
                if (srcW <= 0 || srcH <= 0) return null;

                int dstW = (maxWidth > 0 && srcW > maxWidth) ? maxWidth : srcW;
                int dstH = Math.Max(2, (int)Math.Round(srcH * (dstW / (double)srcW)));

                using (Bitmap full = new Bitmap(srcW, srcH, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(full))
                    {
                        g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);

                        // Draw the real Windows mouse cursor onto the captured frame so the user always sees it live!
                        try
                        {
                            CURSORINFO ci = new CURSORINFO();
                            ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
                            if (GetCursorInfo(out ci) && (ci.flags & 1) != 0 && ci.hCursor != IntPtr.Zero)
                            {
                                int hotX = 0; int hotY = 0;
                                ICONINFO ii;
                                if (GetIconInfo(ci.hCursor, out ii))
                                {
                                    hotX = ii.xHotspot; hotY = ii.yHotspot;
                                    if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                                    if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                                }
                                int cx = ci.ptScreenPos.X - bounds.X - hotX;
                                int cy = ci.ptScreenPos.Y - bounds.Y - hotY;
                                IntPtr hdc = g.GetHdc();
                                try { DrawIconEx(hdc, cx, cy, ci.hCursor, 0, 0, 0, IntPtr.Zero, 0x0003); }
                                finally { g.ReleaseHdc(hdc); }
                            }
                        }
                        catch { }
                    }

                    Bitmap target = full;
                    Bitmap scaled = null;
                    if (dstW != srcW || dstH != srcH)
                    {
                        scaled = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
                        using (Graphics gs = Graphics.FromImage(scaled))
                        {
                            gs.InterpolationMode = InterpolationMode.HighQualityBilinear;
                            gs.CompositingQuality = CompositingQuality.HighSpeed;
                            gs.DrawImage(full, 0, 0, dstW, dstH);
                        }
                        target = scaled;
                    }

                    try
                    {
                        if (_cachedJpegCodec == null)
                        {
                            foreach (ImageCodecInfo ici in ImageCodecInfo.GetImageEncoders())
                                if (ici.MimeType == "image/jpeg") { _cachedJpegCodec = ici; break; }
                        }
                        using (MemoryStream ms = new MemoryStream())
                        {
                            if (_cachedJpegCodec != null)
                            {
                                using (EncoderParameters ep = new EncoderParameters(1))
                                {
                                    ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                                    target.Save(ms, _cachedJpegCodec, ep);
                                }
                            }
                            else
                            {
                                target.Save(ms, ImageFormat.Jpeg);
                            }
                            return ms.ToArray();
                        }
                    }
                    finally
                    {
                        if (scaled != null) scaled.Dispose();
                    }
                }
            }
            catch { return null; }
        }

        private static readonly object _streamCapLock = new object();
        private static Bitmap _streamFullBmp;
        private static Bitmap _streamScaledBmp;
        private static int _streamFullW, _streamFullH, _streamDstW, _streamDstH;
        private static MemoryStream _streamJpgMs;

        public static void ReleaseStreamCaptureBuffers()
        {
            lock (_streamCapLock)
            {
                try { if (_streamFullBmp != null) { _streamFullBmp.Dispose(); _streamFullBmp = null; } } catch { }
                try { if (_streamScaledBmp != null) { _streamScaledBmp.Dispose(); _streamScaledBmp = null; } } catch { }
                try { if (_streamJpgMs != null) { _streamJpgMs.Dispose(); _streamJpgMs = null; } } catch { }
                _streamFullW = 0; _streamFullH = 0; _streamDstW = 0; _streamDstH = 0;
            }
        }

        public static byte[] CaptureScreenJpegStreamFrame(int maxWidth, long quality)
        {
            lock (_streamCapLock)
            {
                try
                {
                    Rectangle bounds = Screen.PrimaryScreen.Bounds;
                    int srcW = bounds.Width;
                    int srcH = bounds.Height;
                    if (srcW <= 0 || srcH <= 0) return null;

                    int dstW = (maxWidth > 0 && srcW > maxWidth) ? maxWidth : srcW;
                    int dstH = Math.Max(2, (int)Math.Round(srcH * (dstW / (double)srcW)));

                    if (_streamFullBmp == null || _streamFullW != srcW || _streamFullH != srcH)
                    {
                        if (_streamFullBmp != null) { try { _streamFullBmp.Dispose(); } catch { } }
                        _streamFullBmp = new Bitmap(srcW, srcH, PixelFormat.Format24bppRgb);
                        _streamFullW = srcW; _streamFullH = srcH;
                    }

                    using (Graphics g = Graphics.FromImage(_streamFullBmp))
                    {
                        g.CopyFromScreen(bounds.X, bounds.Y, 0, 0, bounds.Size, CopyPixelOperation.SourceCopy);
                        try
                        {
                            CURSORINFO ci = new CURSORINFO();
                            ci.cbSize = Marshal.SizeOf(typeof(CURSORINFO));
                            if (GetCursorInfo(out ci) && (ci.flags & 1) != 0 && ci.hCursor != IntPtr.Zero)
                            {
                                int hotX = 0; int hotY = 0;
                                ICONINFO ii;
                                if (GetIconInfo(ci.hCursor, out ii))
                                {
                                    hotX = ii.xHotspot; hotY = ii.yHotspot;
                                    if (ii.hbmMask != IntPtr.Zero) DeleteObject(ii.hbmMask);
                                    if (ii.hbmColor != IntPtr.Zero) DeleteObject(ii.hbmColor);
                                }
                                int cx = ci.ptScreenPos.X - bounds.X - hotX;
                                int cy = ci.ptScreenPos.Y - bounds.Y - hotY;
                                IntPtr hdc = g.GetHdc();
                                try { DrawIconEx(hdc, cx, cy, ci.hCursor, 0, 0, 0, IntPtr.Zero, 0x0003); }
                                finally { g.ReleaseHdc(hdc); }
                            }
                        }
                        catch { }
                    }

                    Bitmap target = _streamFullBmp;
                    if (dstW != srcW || dstH != srcH)
                    {
                        if (_streamScaledBmp == null || _streamDstW != dstW || _streamDstH != dstH)
                        {
                            if (_streamScaledBmp != null) { try { _streamScaledBmp.Dispose(); } catch { } }
                            _streamScaledBmp = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb);
                            _streamDstW = dstW; _streamDstH = dstH;
                        }
                        using (Graphics gs = Graphics.FromImage(_streamScaledBmp))
                        {
                            gs.InterpolationMode = InterpolationMode.Bilinear;
                            gs.CompositingQuality = CompositingQuality.HighSpeed;
                            gs.PixelOffsetMode = PixelOffsetMode.HighSpeed;
                            gs.DrawImage(_streamFullBmp, 0, 0, dstW, dstH);
                        }
                        target = _streamScaledBmp;
                    }

                    if (_cachedJpegCodec == null)
                    {
                        foreach (ImageCodecInfo ici in ImageCodecInfo.GetImageEncoders())
                            if (ici.MimeType == "image/jpeg") { _cachedJpegCodec = ici; break; }
                    }
                    if (_streamJpgMs == null) _streamJpgMs = new MemoryStream(262144);
                    _streamJpgMs.SetLength(0);

                    if (_cachedJpegCodec != null)
                    {
                        using (EncoderParameters ep = new EncoderParameters(1))
                        {
                            ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                            target.Save(_streamJpgMs, _cachedJpegCodec, ep);
                        }
                    }
                    else
                    {
                        target.Save(_streamJpgMs, ImageFormat.Jpeg);
                    }
                    return _streamJpgMs.ToArray();
                }
                catch { return null; }
            }
        }

        public static byte[] ImageToJpegBytes(Image src, int maxWidth, long quality)
        {
            if (src == null) return null;
            try
            {
                int srcW = src.Width; int srcH = src.Height;
                if (srcW <= 0 || srcH <= 0) return null;
                int dstW = (maxWidth > 0 && srcW > maxWidth) ? maxWidth : srcW;
                int dstH = Math.Max(2, (int)Math.Round(srcH * (dstW / (double)srcW)));
                using (Bitmap bmp = new Bitmap(dstW, dstH, PixelFormat.Format24bppRgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, 0, 0, dstW, dstH);
                    }
                    if (_cachedJpegCodec == null)
                    {
                        foreach (ImageCodecInfo ici in ImageCodecInfo.GetImageEncoders())
                            if (ici.MimeType == "image/jpeg") { _cachedJpegCodec = ici; break; }
                    }
                    using (MemoryStream ms = new MemoryStream())
                    {
                        if (_cachedJpegCodec != null)
                        {
                            using (EncoderParameters ep = new EncoderParameters(1))
                            {
                                ep.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, quality);
                                bmp.Save(ms, _cachedJpegCodec, ep);
                            }
                        }
                        else bmp.Save(ms, ImageFormat.Jpeg);
                        return ms.ToArray();
                    }
                }
            }
            catch { return null; }
        }

        public static void RemoteMouseClick(double normX, double normY, string mode)
        {
            try
            {
                Rectangle b = Screen.PrimaryScreen.Bounds;
                int x = b.X + Math.Max(0, Math.Min(b.Width - 1, (int)Math.Round(normX * b.Width)));
                int y = b.Y + Math.Max(0, Math.Min(b.Height - 1, (int)Math.Round(normY * b.Height)));
                SetCursorPos(x, y);
                Thread.Sleep(25);
                if (mode == "rclick")
                {
                    mouse_event(0x0008u, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(15);
                    mouse_event(0x0010u, 0, 0, 0, UIntPtr.Zero);
                }
                else if (mode == "dblclick")
                {
                    mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(12);
                    mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(60);
                    SetCursorPos(x, y);
                    mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(12);
                    mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero);
                }
                else if (mode == "down")
                {
                    mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero);
                }
                else if (mode == "up")
                {
                    mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero);
                }
                else if (mode != "move")
                {
                    mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero);
                }
            }
            catch { }
        }

        public static void RemoteMouseRelative(int dx, int dy)
        {
            try
            {
                POINT pt;
                if (!GetCursorPos(out pt)) return;
                Rectangle b = Screen.PrimaryScreen.Bounds;
                int nx = Math.Max(b.X, Math.Min(b.Right - 1, pt.X + dx));
                int ny = Math.Max(b.Y, Math.Min(b.Bottom - 1, pt.Y + dy));
                SetCursorPos(nx, ny);
            }
            catch { }
        }

        public static void RemoteMouseClickAtCursor(string mode)
        {
            try
            {
                if (mode == "rclickcur")
                {
                    mouse_event(0x0008u, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0010u, 0, 0, 0, UIntPtr.Zero);
                }
                else if (mode == "dblclickcur")
                {
                    mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(12);
                    mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(60);
                    mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero);
                    Thread.Sleep(12);
                    mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero);
                }
                else
                {
                    mouse_event(0x0002u, 0, 0, 0, UIntPtr.Zero);
                    mouse_event(0x0004u, 0, 0, 0, UIntPtr.Zero);
                }
            }
            catch { }
        }

        public static void RemoteMouseScroll(int delta)
        {
            try { mouse_event(0x0800u, 0, 0, delta, UIntPtr.Zero); } catch { }
        }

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

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool ProcessIdToSessionId(uint dwProcessId, out uint pSessionId);

        public static bool CanTerminateProcess(uint pid)
        {
            if (pid <= 4) return false;
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(PROCESS_TERMINATE, false, pid);
                return (h != IntPtr.Zero);
            }
            catch { return false; }
            finally { if (h != IntPtr.Zero) CloseHandle(h); }
        }

        public static bool IsServiceSessionProcess(uint pid)
        {
            if (pid <= 4) return true;
            try
            {
                uint sid;
                if (ProcessIdToSessionId(pid, out sid)) return (sid == 0);
            }
            catch { }
            return false;
        }

        [DllImport("kernel32.dll", SetLastError = true)]
        public static extern bool SetPriorityClass(IntPtr hProcess, uint dwPriorityClass);

        // Anti-Cheat-safe minimal-access priority setter (NEVER opens PROCESS_ALL_ACCESS like .NET Process.Handle!)
        public static bool SetProcessPrioritySafe(uint pid, uint priorityClass)
        {
            if (pid <= 4) return false;
            IntPtr h = IntPtr.Zero;
            try
            {
                h = OpenProcess(PROCESS_SET_LIMITED_INFORMATION, false, pid);
                if (h == IntPtr.Zero) return false;
                return SetPriorityClass(h, priorityClass);
            }
            catch { return false; }
            finally { if (h != IntPtr.Zero) CloseHandle(h); }
        }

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

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct SHFILEOPSTRUCT
        {
            public IntPtr hwnd;
            public uint wFunc;
            [MarshalAs(UnmanagedType.LPWStr)] public string pFrom;
            [MarshalAs(UnmanagedType.LPWStr)] public string pTo;
            public ushort fFlags;
            public bool fAnyOperationsAborted;
            public IntPtr hNameMappings;
            [MarshalAs(UnmanagedType.LPWStr)] public string lpszProgressTitle;
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        public static extern int SHFileOperation(ref SHFILEOPSTRUCT fileOp);

        public static bool MovePathToRecycleBin(string fullPath)
        {
            if (string.IsNullOrEmpty(fullPath)) return false;
            try
            {
                SHFILEOPSTRUCT op = new SHFILEOPSTRUCT();
                op.wFunc = 3u; // FO_DELETE
                op.pFrom = fullPath.TrimEnd('\\') + "\0\0";
                op.fFlags = 0x0040 | 0x0010 | 0x0004; // FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_SILENT
                return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted;
            }
            catch { return false; }
        }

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
            SetEcoQoSForProcess(hProcess, false);
        }

        public static void SetEcoQoSForProcess(IntPtr hProcess, bool enableEcoQoS)
        {
            if (hProcess == IntPtr.Zero) return;
            try
            {
                PROCESS_POWER_THROTTLING_STATE state = new PROCESS_POWER_THROTTLING_STATE();
                state.Version = 1u;
                state.ControlMask = 1u; // PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                state.StateMask = enableEcoQoS ? 1u : 0u; // 1 = Windows 11 Efficiency Mode (EcoQoS), 0 = Full Speed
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
            hw.RefreshScreenInfo();
            return hw;
        }

        public void RefreshScreenInfo()
        {
            try
            {
                Rectangle bounds = Screen.PrimaryScreen.Bounds;
                if (bounds.Width > 0 && bounds.Height > 0)
                {
                    ScreenWidth = bounds.Width;
                    ScreenHeight = bounds.Height;
                }
                int hz = NativeMethods.GetPrimaryRefreshRate();
                if (hz > 0) RefreshRateHz = hz;
            }
            catch { }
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

    class SessionPerformanceTracker
    {
        private readonly object _lock = new object();
        private readonly DateTime _startUtc = DateTime.UtcNow;
        private DateTime _lastSampleUtc = DateTime.MinValue;
        private long _killedFreedMB;
        private long _trimFreedMB;
        private long _gamingFreedMB;
        private int _totalKilledProcs;
        private int _autoSweepKills;
        private int _respawnCooldownHits;
        private int _gameBoostCount;
        private int _focusThrottleEvents;
        private readonly Dictionary<string, long> _appFreedMB = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _appKillCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        private int _deskSamples;
        private double _deskCpuSum;
        private double _deskRamUsedSumGB;
        private double _deskRamMinGB = 9999.0;
        private double _deskRamMaxGB;
        private double _deskGpuTempSum;
        private int _deskGpuTempSamples;

        private int _gameSamples;
        private double _gameSeconds;
        private double _timerResSeconds;
        private double _gameCpuSum;
        private double _gameFreeRamSumGB;
        private double _gameGpuTempSum;
        private double _gameGpuTempMax;
        private int _gameGpuTempSamples;
        private string _lastGameName = "-";

        public void RecordCleanup(string appName, long freedMB, int killedProcs, bool isAutoSweep, bool whileGaming, bool isRamTrim)
        {
            long safeMb = Math.Max(0, freedMB);
            int safeProcs = Math.Max(0, killedProcs);
            if (safeMb <= 0 && safeProcs <= 0) return;
            lock (_lock)
            {
                if (isRamTrim) _trimFreedMB += safeMb;
                else _killedFreedMB += safeMb;

                _totalKilledProcs += safeProcs;
                if (isAutoSweep) _autoSweepKills += safeProcs;
                if (whileGaming) _gamingFreedMB += safeMb;

                if (!string.IsNullOrEmpty(appName) && !isRamTrim)
                {
                    long prevMb; _appFreedMB.TryGetValue(appName, out prevMb);
                    _appFreedMB[appName] = prevMb + safeMb;
                    int prevCnt; _appKillCounts.TryGetValue(appName, out prevCnt);
                    _appKillCounts[appName] = prevCnt + safeProcs;
                }
            }
        }

        public void RecordRespawnCooldownHit()
        {
            lock (_lock) { _respawnCooldownHits++; }
        }

        public void RecordGameBoost(string gameName, long trimmedMB)
        {
            lock (_lock)
            {
                _gameBoostCount++;
                if (!string.IsNullOrEmpty(gameName)) _lastGameName = gameName;
                if (trimmedMB > 0)
                {
                    _trimFreedMB += trimmedMB;
                    _gamingFreedMB += trimmedMB;
                }
            }
        }

        public void RecordSample(int cpuPct, double usedRamGB, double freeRamGB, double gpuTempC, bool isGameActive, string activeGameName, bool timerResActive, int focusThrottledCount)
        {
            DateTime nowUtc = DateTime.UtcNow;
            lock (_lock)
            {
                double dtSec = 3.5;
                if (_lastSampleUtc != DateTime.MinValue)
                {
                    double rawDt = (nowUtc - _lastSampleUtc).TotalSeconds;
                    if (rawDt < 1.5) return; // Ignore rapid UI-triggered refreshes so sample counts & game time stay 100% accurate!
                    dtSec = Math.Min(15.0, rawDt);
                }
                _lastSampleUtc = nowUtc;

                if (isGameActive)
                {
                    _gameSamples++;
                    _gameSeconds += dtSec;
                    if (timerResActive) _timerResSeconds += dtSec;
                    if (focusThrottledCount > 0) _focusThrottleEvents++;
                    if (!string.IsNullOrEmpty(activeGameName)) _lastGameName = activeGameName;
                    _gameCpuSum += cpuPct;
                    _gameFreeRamSumGB += freeRamGB;
                    if (gpuTempC > 15 && gpuTempC < 125)
                    {
                        _gameGpuTempSum += gpuTempC;
                        if (gpuTempC > _gameGpuTempMax) _gameGpuTempMax = gpuTempC;
                        _gameGpuTempSamples++;
                    }
                }
                else
                {
                    _deskSamples++;
                    _deskCpuSum += cpuPct;
                    _deskRamUsedSumGB += usedRamGB;
                    if (usedRamGB < _deskRamMinGB) _deskRamMinGB = usedRamGB;
                    if (usedRamGB > _deskRamMaxGB) _deskRamMaxGB = usedRamGB;
                    if (gpuTempC > 15 && gpuTempC < 125)
                    {
                        _deskGpuTempSum += gpuTempC;
                        _deskGpuTempSamples++;
                    }
                }
            }
        }

        public string BuildDiagnosticsSection(long lifetimeFreedMB, int lifetimeKilledProcs, int autoBgIntervalSec, int activeRespawnCooldowns)
        {
            StringBuilder sb = new StringBuilder();
            lock (_lock)
            {
                TimeSpan up = DateTime.UtcNow - _startUtc;
                double elapsedHours = up.TotalHours;
                bool canExtrapolate = (elapsedHours >= 0.25); // Realistic hourly rate only after >= 15 min runtime!

                string ramRateStr = canExtrapolate
                    ? string.Format("(~{0:F0} MB/Std. echte Prozess-Ersparnis)", _killedFreedMB / elapsedHours)
                    : "(Std.-Hochrechnung erst ab 15 Min. Laufzeit)";
                string procRateStr = canExtrapolate
                    ? string.Format("~{0:F0} Prozesse/Std.", _totalKilledProcs / elapsedHours)
                    : "Sitzungs-Messung laeuft";

                sb.AppendLine("[LEISTUNGS- & ERSPARNIS-BILANZ (TC-BENCH)]");
                sb.AppendLine(string.Format("  Sitzungsdauer: {0:D2}:{1:D2}:{2:D2} | Auto-Hintergrund-Intervall: {3}",
                    (int)up.TotalHours, up.Minutes, up.Seconds, autoBgIntervalSec > 0 ? ("Alle " + autoBgIntervalSec + " Sek.") : "Aus (Manuell)"));
                sb.AppendLine(string.Format("  Echter befreiter Prozess-RAM (Sitzung): {0} MB  {1}", _killedFreedMB, ramRateStr));
                sb.AppendLine(string.Format("  Zusaetzlicher RAM-Trim (WorkingSet):    {0} MB", _trimFreedMB));
                sb.AppendLine(string.Format("  Beendete Prozesse (Sitzung): {0}  ({1} | Auto-Cleaner: {2} | Anti-Respawn-Pausen: {3}, aktiv: {4})",
                    _totalKilledProcs, procRateStr, _autoSweepKills, _respawnCooldownHits, activeRespawnCooldowns));
                sb.AppendLine(string.Format("  Gesamt-Ersparnis (Seit Installation): {0} MB RAM  •  {1} Prozesse beendet", lifetimeFreedMB, lifetimeKilledProcs));

                if (_appFreedMB.Count > 0)
                {
                    sb.AppendLine("  Top bereinigte Hintergrund-Apps (diese Sitzung):");
                    int shown = 0;
                    foreach (KeyValuePair<string, long> kv in _appFreedMB.OrderByDescending(x => x.Value))
                    {
                        if (shown >= 5) break;
                        int cnt = 0; _appKillCounts.TryGetValue(kv.Key, out cnt);
                        sb.AppendLine(string.Format("    - {0}: {1} MB frei ({2} Proz. beendet)", kv.Key, kv.Value, cnt));
                        shown++;
                    }
                }

                if (_deskSamples > 0)
                {
                    string dGpu = _deskGpuTempSamples > 0 ? string.Format("{0:F1}C", _deskGpuTempSum / _deskGpuTempSamples) : "-";
                    sb.AppendLine(string.Format("  Desktop-Schnitt ({0} Messungen): CPU={1:F1}% | RAM={2:F2} GB (Min {3:F2} / Max {4:F2} GB) | GPU-Temp={5}",
                        _deskSamples, _deskCpuSum / _deskSamples, _deskRamUsedSumGB / _deskSamples,
                        _deskRamMinGB < 9000 ? _deskRamMinGB : 0.0, _deskRamMaxGB, dGpu));
                }

                if (_gameSamples > 0 || _gameBoostCount > 0)
                {
                    double gMin = _gameSeconds / 60.0;
                    double tMin = _timerResSeconds / 60.0;
                    string gGpu = _gameGpuTempSamples > 0 ? string.Format("Ø {0:F1}C / Max {1:F0}C", _gameGpuTempSum / _gameGpuTempSamples, _gameGpuTempMax) : "-";
                    double avgGCpu = _gameSamples > 0 ? (_gameCpuSum / _gameSamples) : 0.0;
                    double avgGFree = _gameSamples > 0 ? (_gameFreeRamSumGB / _gameSamples) : 0.0;
                    sb.AppendLine(string.Format("  Gaming-Bilanz (Letztes Spiel: {0} | Spielzeit: {1:F1} Min.):", _lastGameName, gMin));
                    sb.AppendLine(string.Format("    - Spiel-Last: Ø CPU={0:F1}% | Ø Freier RAM={1:F1} GB | GPU-Temp={2}", avgGCpu, avgGFree, gGpu));
                    sb.AppendLine(string.Format("    - Aktive Boosts: GameBoost={0}x | 0,5-ms-Timer={1:F1} Min. | Fokus-Drosselung={2} Zyklen | Gaming-RAM befreit={3} MB",
                        _gameBoostCount, tMin, _focusThrottleEvents, _gamingFreedMB));
                }
                else
                {
                    sb.AppendLine("  Gaming-Bilanz: In dieser Sitzung wurde noch kein Spiel gestartet (wird ab Spielstart automatisch mitgemessen).");
                }

                sb.AppendLine("  Hinweis zu FPS/Frametimes: TrueClose misst echte RAM-Entlastung, Prozess-Reduktion, CPU-Last, 0,5-ms-Timer & GPU-Temp.");
                sb.AppendLine("  Exakte In-Game-FPS werden bewusst NICHT per DLL-Injection ausgelesen (100 % Anti-Cheat-sicher fuer Vanguard/EAC/BattlEye).");
            }
            return sb.ToString();
        }
    }

    static class DiagnosticsManager
    {
        public static bool RecordingEnabled = false;
        public static bool DevModeEnabled = false;
        private static readonly List<string> _events = new List<string>();
        private static readonly object _lock = new object();
        private static string _lastDedupKey = "";
        private static DateTime _lastDedupUtc = DateTime.MinValue;
        private const int MaxDevLogLines = 1000;

        public static string LocalLogPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrueClose");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return Path.Combine(dir, "diagnostics_log.txt");
            }
        }

        public static string DevTelemetryLogPath
        {
            get
            {
                string dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "TrueClose");
                if (!Directory.Exists(dir)) Directory.CreateDirectory(dir);
                return Path.Combine(dir, "dev_telemetry.log");
            }
        }

        public static void Record(string tag, string message)
        {
            if (!RecordingEnabled && !DevModeEnabled) return;
            DateTime nowUtc = DateTime.UtcNow;
            string dedupKey = (tag ?? "") + "|" + (message ?? "");
            lock (_lock)
            {
                if (dedupKey == _lastDedupKey && (nowUtc - _lastDedupUtc).TotalSeconds < 30.0) return;
                _lastDedupKey = dedupKey;
                _lastDedupUtc = nowUtc;

                string line = string.Format("[{0:yyyy-MM-dd HH:mm:ss}] [{1}] {2}", DateTime.Now, tag, message);
                _events.Add(line);
                if (_events.Count > 1000) _events.RemoveRange(0, _events.Count - 1000);
                try { File.AppendAllText(LocalLogPath, line + "\r\n", Encoding.UTF8); } catch { }

                if (DevModeEnabled)
                {
                    try
                    {
                        string devPath = DevTelemetryLogPath;
                        File.AppendAllText(devPath, line + "\r\n", Encoding.UTF8);
                        if (_events.Count % 25 == 0 && File.Exists(devPath))
                        {
                            string[] all = File.ReadAllLines(devPath, Encoding.UTF8);
                            if (all.Length > MaxDevLogLines)
                            {
                                string[] kept = all.Skip(all.Length - MaxDevLogLines).ToArray();
                                File.WriteAllLines(devPath, kept, Encoding.UTF8);
                            }
                        }
                    }
                    catch { }
                }
            }
        }

        public static void RecordDevSnapshot(string label, string details)
        {
            if (!DevModeEnabled) return;
            Record("DEV:" + label, details);
        }

        private static string ReadWindowsBuildPretty()
        {
            try
            {
                using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false))
                {
                    if (rk != null)
                    {
                        string prod = Convert.ToString(rk.GetValue("ProductName")) ?? "Windows";
                        string disp = Convert.ToString(rk.GetValue("DisplayVersion")) ?? "";
                        string bld = Convert.ToString(rk.GetValue("CurrentBuild")) ?? "";
                        string ubr = Convert.ToString(rk.GetValue("UBR")) ?? "";
                        int bNum = 0; int.TryParse(bld, out bNum);
                        if (bNum >= 22000 && prod.Contains("10")) prod = prod.Replace("10", "11");
                        return string.Format("{0} {1} (Build {2}.{3})", prod, disp, bld, ubr).Trim();
                    }
                }
            }
            catch { }
            return Environment.OSVersion.ToString();
        }

        private static long EstimateDirBytesFast(string dir, int maxFiles)
        {
            long sum = 0;
            if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return 0;
            try
            {
                int seen = 0;
                Stack<string> st = new Stack<string>();
                st.Push(dir);
                while (st.Count > 0 && seen < maxFiles)
                {
                    string cur = st.Pop();
                    try
                    {
                        foreach (string f in Directory.GetFiles(cur))
                        {
                            try { sum += new FileInfo(f).Length; seen++; } catch { }
                            if (seen >= maxFiles) break;
                        }
                        foreach (string sub in Directory.GetDirectories(cur)) st.Push(sub);
                    }
                    catch { }
                }
            }
            catch { }
            return sum;
        }

        private static bool IsRunningElevated()
        {
            try
            {
                using (System.Security.Principal.WindowsIdentity id = System.Security.Principal.WindowsIdentity.GetCurrent())
                {
                    return new System.Security.Principal.WindowsPrincipal(id).IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
                }
            }
            catch { return false; }
        }

        private static void AppendDeepDevTelemetrySections(StringBuilder sb, string ffPath)
        {
            // A) Drives & Free Space (critical for FFmpeg recording / shader cache / pagefile crashes!)
            try
            {
                sb.AppendLine();
                sb.AppendLine("[DEV: LAUFWERKE & SPEICHERPLATZ]");
                foreach (DriveInfo d in DriveInfo.GetDrives())
                {
                    if (d.DriveType != DriveType.Fixed || !d.IsReady) continue;
                    double freeGB = d.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    double totGB = d.TotalSize / (1024.0 * 1024.0 * 1024.0);
                    double freePct = totGB > 0 ? (freeGB * 100.0 / totGB) : 0.0;
                    sb.AppendLine(string.Format("  {0} ({1}) — Frei: {2:F1} GB / {3:F0} GB ({4:F0} %)", d.Name, d.DriveFormat, freeGB, totGB, freePct));
                }
            }
            catch { }

            // B) Recent Clips Inventory (last 6 files -> reveals real sizes, containers & anomalies immediately!)
            try
            {
                string cdir = ClipRecorderEngine.ClipsOutputDir;
                if (Directory.Exists(cdir))
                {
                    FileInfo[] clips = new DirectoryInfo(cdir).GetFiles()
                        .Where(f => f.Extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || f.Extension.Equals(".mkv", StringComparison.OrdinalIgnoreCase))
                        .OrderByDescending(f => f.LastWriteTimeUtc)
                        .Take(6)
                        .ToArray();
                    sb.AppendLine();
                    sb.AppendLine(string.Format("[DEV: LETZTE AUFNAHMEN / CLIPS ({0})]", clips.Length));
                    foreach (FileInfo fi in clips)
                    {
                        sb.AppendLine(string.Format("  - {0} | {1:F1} MB | {2:yyyy-MM-dd HH:mm:ss}", fi.Name, fi.Length / 1048576.0, fi.LastWriteTime));
                    }
                }
            }
            catch { }

            // C) Active Windows Audio Endpoints (WASAPI Playback + DirectShow Recording)
            try
            {
                List<KeyValuePair<string, string>> renderDevs = WasapiLoopbackPipe.ListActiveRenderEndpoints();
                List<string> capDevs = !string.IsNullOrEmpty(ffPath) ? ClipRecorderEngine.ListAudioDevices(ffPath) : new List<string>();
                sb.AppendLine();
                sb.AppendLine(string.Format("[DEV: AUDIO-ENDPUNKTE (Ausgabe={0}, Aufnahme={1})]", renderDevs.Count, capDevs.Count));
                foreach (KeyValuePair<string, string> r in renderDevs)
                    sb.AppendLine("  [OUT/WASAPI] " + r.Value);
                foreach (string c in capDevs)
                    sb.AppendLine("  [IN/DSHOW]   " + c);
            }
            catch { }

            // D) Windows Graphics / Gaming / Power Registry Flags (64-Bit Registry View + Cache Sizes!)
            try
            {
                sb.AppendLine();
                sb.AppendLine("[DEV: WINDOWS GRAFIK-, GAMING- & ENERGIE-FLAGS]");
                int hags = -1; int mpoDisable = -1; int vbs = -1; int gmode = -1; int gdvr = -1; int steamRun = -1;
                RegistryView rv64 = Environment.Is64BitOperatingSystem ? RegistryView.Registry64 : RegistryView.Default;
                using (RegistryKey hklm64 = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, rv64))
                {
                    try { using (RegistryKey k = hklm64.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\GraphicsDrivers", false)) if (k != null) hags = Convert.ToInt32(k.GetValue("HwSchMode", -1)); } catch { }
                    try { using (RegistryKey k = hklm64.OpenSubKey(@"SOFTWARE\Microsoft\Windows\Dwm", false)) if (k != null) mpoDisable = Convert.ToInt32(k.GetValue("OverlayTestMode", -1)); } catch { }
                    try { using (RegistryKey k = hklm64.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", false)) if (k != null) vbs = Convert.ToInt32(k.GetValue("Enabled", 0)); } catch { }
                }
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\GameBar", false)) if (k != null) gmode = Convert.ToInt32(k.GetValue("AutoGameModeEnabled", 1)); } catch { }
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"System\GameConfigStore", false)) if (k != null) gdvr = Convert.ToInt32(k.GetValue("GameDVR_Enabled", -1)); } catch { }
                try { using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam", false)) if (k != null) steamRun = Convert.ToInt32(k.GetValue("RunningAppID", 0)); } catch { }
                string pwrPlan = "-";
                try
                {
                    ProcessStartInfo ppsi = new ProcessStartInfo("powercfg.exe", "/getactivescheme");
                    ppsi.CreateNoWindow = true; ppsi.UseShellExecute = false; ppsi.RedirectStandardOutput = true;
                    using (Process ppr = Process.Start(ppsi))
                    {
                        pwrPlan = (ppr.StandardOutput.ReadToEnd() ?? "").Replace("\r", "").Replace("\n", " ").Trim();
                        ppr.WaitForExit(1500);
                    }
                }
                catch { }
                string hagsStr = (hags == 2) ? "AN(2)" : ((hags == 1) ? "AUS(1)" : "Standard");
                string mpoStr = (mpoDisable == 5) ? "AUS(5)" : "Aktiv(Standard)";
                string vbsStr = (vbs == 1) ? "AN(1)" : "AUS";
                sb.AppendLine(string.Format("  64-Bit-Prozess={0} | HAGS={1} | MPO={2} | VBS(HVCI)={3} | GameMode={4} | GameDVR={5} | SteamRunningAppID={6}",
                    Environment.Is64BitProcess, hagsStr, mpoStr, vbsStr, gmode, gdvr, steamRun));
                sb.AppendLine("  Aktiver PowerPlan: " + pwrPlan);

                // Quick estimate of Temp & GPU Shader Cache reclaimable space
                long tempBytes = EstimateDirBytesFast(Path.GetTempPath(), 1500);
                string la = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
                long shaderBytes = 0;
                foreach (string sd in new string[] { Path.Combine(la, "D3DSCache"), Path.Combine(la, @"AMD\DxCache"), Path.Combine(la, @"AMD\DxcCache"), Path.Combine(la, @"NVIDIA\DXCache"), Path.Combine(la, @"NVIDIA\GLCache") })
                    shaderBytes += EstimateDirBytesFast(sd, 800);
                sb.AppendLine(string.Format("  Cache-Groessen: Temp ~{0:F0} MB | GPU/DirectX Shader-Cache ~{1:F0} MB", tempBytes / 1048576.0, shaderBytes / 1048576.0));
            }
            catch { }

            // E) Windows Event Log Crash & GPU TDR Forensics (last 72h, UTF-8 + Properties fallback + exact WHEA/TDR filter!)
            try
            {
                string psForensics =
                    "[Console]::OutputEncoding=[System.Text.Encoding]::UTF8; $OutputEncoding=[System.Text.Encoding]::UTF8;" +
                    "$ErrorActionPreference='SilentlyContinue';" +
                    "$since=(Get-Date).AddHours(-72);" +
                    "$appErr = Get-WinEvent -FilterHashtable @{LogName='Application'; Id=@(1000,1002); StartTime=$since} -MaxEvents 12;" +
                    "foreach($e in $appErr){ " +
                    "  $m=($e.Message -replace '[\\r\\n\\t]+',' ').Trim();" +
                    "  if([string]::IsNullOrWhiteSpace($m) -and $e.Properties -and $e.Properties.Count -gt 0){ " +
                    "    if($e.Id -eq 1000 -and $e.Properties.Count -ge 7){ $m='App=' + $e.Properties[0].Value + ' Ver=' + $e.Properties[1].Value + ' Modul=' + $e.Properties[3].Value + ' Code=' + $e.Properties[6].Value; }" +
                    "    else { $m=('Props: ' + (($e.Properties | Select-Object -First 4 | ForEach-Object { $_.Value }) -join ' | ')); }" +
                    "  }" +
                    "  if($m.Length -gt 240){$m=$m.Substring(0,240)};" +
                    "  Write-Output ('CRASH|' + $e.TimeCreated.ToString('MM-dd HH:mm:ss') + '|ID=' + $e.Id + '|' + $m);" +
                    "}" +
                    "$sysRaw = Get-WinEvent -FilterHashtable @{LogName='System'; Id=@(4101,41,6008,1001,18,19,17,46); StartTime=$since} -MaxEvents 40;" +
                    "$sysErr = $sysRaw | Where-Object { ($_.Id -eq 4101) -or ($_.Id -eq 41 -and $_.ProviderName -match 'Kernel-Power') -or ($_.Id -eq 6008) -or ($_.Id -eq 1001 -and $_.ProviderName -match 'BugCheck|WER') -or ($_.ProviderName -match 'WHEA') } | Select-Object -First 10;" +
                    "foreach($e in $sysErr){ " +
                    "  $m=($e.Message -replace '[\\r\\n\\t]+',' ').Trim();" +
                    "  if([string]::IsNullOrWhiteSpace($m) -and $e.Properties){ $m=(($e.Properties | Select-Object -First 4 | ForEach-Object { $_.Value }) -join ' | '); }" +
                    "  if($m.Length -gt 220){$m=$m.Substring(0,220)};" +
                    "  Write-Output ('SYSERR|' + $e.TimeCreated.ToString('MM-dd HH:mm:ss') + '|ID=' + $e.Id + '|' + $e.ProviderName + '|' + $m);" +
                    "}" +
                    "$defErr = Get-WinEvent -FilterHashtable @{LogName='Microsoft-Windows-Windows Defender/Operational'; Id=@(1116,1117,1121); StartTime=$since} -MaxEvents 5;" +
                    "foreach($e in $defErr){ $m=($e.Message -replace '[\\r\\n\\t]+',' ').Trim(); if($m.Length -gt 180){$m=$m.Substring(0,180)}; Write-Output ('DEFENDER|' + $e.TimeCreated.ToString('MM-dd HH:mm:ss') + '|ID=' + $e.Id + '|' + $m); }" +
                    "$pnp = Get-CimInstance Win32_PnPSignedDriver | Where-Object { $_.DeviceClass -in @('DISPLAY','MEDIA','NET') -and $_.DriverVersion } | Sort-Object DeviceClass, DriverDate -Descending;" +
                    "foreach($d in $pnp){ $dt=''; if($d.DriverDate){ try{$dt=([datetime]$d.DriverDate).ToString('yyyy-MM-dd')}catch{} }; Write-Output ('ALLDRV|' + $d.DeviceClass + '|' + ($d.DeviceName -replace '\\|','') + '|' + ($d.DriverProviderName -replace '\\|','') + '|' + $d.DriverVersion + '|' + $dt); }";

                List<string> crashes = new List<string>();
                List<string> sysErrs = new List<string>();
                List<string> defErrs = new List<string>();
                List<string> allDrvs = new List<string>();

                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + psForensics + "\"");
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true; psi.StandardOutputEncoding = Encoding.UTF8;
                using (Process pr = Process.Start(psi))
                {
                    string outTxt = pr.StandardOutput.ReadToEnd();
                    pr.WaitForExit(6000);
                    foreach (string raw in (outTxt ?? "").Replace("\r\n", "\n").Split('\n'))
                    {
                        string ln = raw.Trim();
                        if (ln.StartsWith("CRASH|")) crashes.Add(ln.Substring(6));
                        else if (ln.StartsWith("SYSERR|")) sysErrs.Add(ln.Substring(7));
                        else if (ln.StartsWith("DEFENDER|")) defErrs.Add(ln.Substring(9));
                        else if (ln.StartsWith("ALLDRV|")) allDrvs.Add(ln.Substring(7));
                    }
                }

                sb.AppendLine();
                sb.AppendLine(string.Format("[DEV: WINDOWS APP-ABSTUERZE (letzte 72 Std.: {0})]", crashes.Count));
                if (crashes.Count == 0) sb.AppendLine("  Keine App-Abstuerze (Event ID 1000/1002) in den letzten 72 Std. gefunden.");
                foreach (string c in crashes) sb.AppendLine("  - " + c);

                sb.AppendLine();
                sb.AppendLine(string.Format("[DEV: GPU-TDR / HARDWARE / SYSTEM-FEHLER (letzte 72 Std.: {0})]", sysErrs.Count));
                if (sysErrs.Count == 0) sb.AppendLine("  Keine GPU-Resets (4101), WHEA- oder Kernel-Power-Fehler in den letzten 72 Std.");
                foreach (string s in sysErrs) sb.AppendLine("  - " + s);

                if (defErrs.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format("[DEV: WINDOWS DEFENDER EREIGNISSE (letzte 72 Std.: {0})]", defErrs.Count));
                    foreach (string d in defErrs) sb.AppendLine("  - " + d);
                }

                if (allDrvs.Count > 0)
                {
                    sb.AppendLine();
                    sb.AppendLine(string.Format("[DEV: ALLE DISPLAY/AUDIO/NETZWERK-TREIBER ({0})]", allDrvs.Count));
                    foreach (string d in allDrvs) sb.AppendLine("  - " + d);
                }
            }
            catch { }
        }

        private static string ReadFfmpegVersionLine(string ffPath)
        {
            if (string.IsNullOrEmpty(ffPath) || !File.Exists(ffPath)) return "NICHT INSTALLIERT";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(ffPath, "-version");
                psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardOutput = true;
                using (Process pr = Process.Start(psi))
                {
                    string first = pr.StandardOutput.ReadLine() ?? "";
                    pr.WaitForExit(1500);
                    return first.Trim();
                }
            }
            catch { return ffPath; }
        }

        public static string ExportFullReport(HardwareInfo hw, List<GameEntry> games, SystemAuditResult audit, AppSettings settings, string extraRuntimeInfo)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("============================================================");
            sb.AppendLine(DevModeEnabled ? "TrueClose ENTWICKLER-DIAGNOSE (TC-DEV — Erweitert & Lokal)" : "TrueClose Diagnose- & Bug-Report (Lokal erstellt)");
            sb.AppendLine("Version: v" + AppInfo.CurrentVersion + "  |  Zeit: " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            sb.AppendLine("Hinweis: Enthaelt KEINE Passwoerter, API-Keys, PINs oder Browserdaten.");
            sb.AppendLine("============================================================");
            sb.AppendLine();

            if (hw != null)
            {
                hw.RefreshScreenInfo();
                sb.AppendLine("[HARDWARE & SYSTEM]");
                sb.AppendLine("CPU: " + hw.CpuName + " (" + Environment.ProcessorCount + " Threads)");
                sb.AppendLine(string.Format("GPU: {0} ({1} GB, Tier {2}/5)", hw.GpuName, hw.GpuVramGB, hw.GpuTier));
                sb.AppendLine("RAM: " + hw.RamGB + " GB");
                sb.AppendLine(string.Format("Haupt-Monitor: {0}x{1} @ {2} Hz", hw.ScreenWidth, hw.ScreenHeight, hw.RefreshRateHz));
                try
                {
                    Screen[] scrs = Screen.AllScreens;
                    sb.AppendLine("Monitore gesamt: " + scrs.Length);
                    for (int si = 0; si < scrs.Length; si++)
                        sb.AppendLine(string.Format("  Monitor #{0}: {1}x{2} (Work={3}x{4}) Primary={5}", si + 1, scrs[si].Bounds.Width, scrs[si].Bounds.Height, scrs[si].WorkingArea.Width, scrs[si].WorkingArea.Height, scrs[si].Primary));
                }
                catch { }
                sb.AppendLine("Geraetetyp: " + HardwareInfo.GetPowerStatusText());
                sb.AppendLine("OS: " + ReadWindowsBuildPretty() + " (64-Bit: " + Environment.Is64BitOperatingSystem + ")");
                sb.AppendLine();
            }

            if (audit != null)
            {
                sb.AppendLine("[MAINBOARD, BIOS & HARDWARE-CHECK]");
                sb.AppendLine("Board: " + audit.BoardManufacturer + " " + audit.BoardProduct + (string.IsNullOrEmpty(audit.BoardRevision) ? "" : (" (Rev " + audit.BoardRevision + ")")));
                sb.AppendLine("BIOS: " + audit.BiosVersion + " (" + audit.BiosDate + ")");
                sb.AppendLine("XMP: " + audit.XmpStatusLabel + " | ReBAR: " + audit.RebarStatusLabel + " | VBS: " + (audit.VbsActive ? "AN" : "AUS"));
                if (!string.IsNullOrEmpty(audit.PendingWinUpdatesSummary)) sb.AppendLine("Windows Update: " + audit.PendingWinUpdatesSummary);
                foreach (DriverInfoItem d in audit.Drivers)
                    sb.AppendLine(string.Format("  Treiber [{0}]: {1} | Ver={2} | Datum={3} | Status={4}", d.Category, d.DeviceName, d.Version, d.DateStr, d.StatusText));
                sb.AppendLine();
            }

            if (games != null)
            {
                sb.AppendLine(string.Format("[ERKANNTE SPIELE ({0})]", games.Count));
                foreach (GameEntry g in games)
                    sb.AppendLine(string.Format("  - {0} | Quelle={1} | Boost={2} | Exe={3}", g.Name, g.Source, g.IsBoostedCached, g.ExePath ?? g.InstallDir));
                sb.AppendLine();
            }

            List<string> evCopy;
            lock (_lock) { evCopy = new List<string>(_events); }
            sb.AppendLine(string.Format("[EREIGNIS-PROTOKOLL ({0})]", evCopy.Count));
            foreach (string ev in evCopy) sb.AppendLine("  " + ev);

            if (DevModeEnabled)
            {
                sb.AppendLine();
                sb.AppendLine("[ENTWICKLER-TELEMETRIE (TC-DEV — TIEFENANALYSE)]");
                try
                {
                    using (Process self = Process.GetCurrentProcess())
                    {
                        sb.AppendLine(string.Format("  TrueClose RAM (WorkingSet): {0:F1} MB | Private: {1:F1} MB | Threads: {2} | Handles: {3}",
                            self.WorkingSet64 / 1048576.0, self.PrivateMemorySize64 / 1048576.0, self.Threads.Count, self.HandleCount));
                        sb.AppendLine("  TrueClose Laufzeit: " + (DateTime.Now - self.StartTime).ToString(@"hh\:mm\:ss") + " | Prio: " + self.PriorityClass);
                    }
                    sb.AppendLine("  Managed Heap (GC): " + (GC.GetTotalMemory(false) / 1048576.0).ToString("F2") + " MB");
                    sb.AppendLine("  .NET CLR: " + Environment.Version);
                    if (settings != null)
                    {
                        sb.AppendLine(string.Format("  Settings: AutoClose={0} Susp={1} Strict={2} GameGuard={3} AutoPrio={4} SteamBoost={5} Timer05={6} Focus={7} LaptopSaver={8}",
                            settings.AutoCloseEnabled, settings.AutoKillSuspended, settings.StrictTaskbarGuard, settings.GamingGuardEnabled,
                            settings.AutoGamePriority, settings.AutoBoostOnGameStart, settings.AutoTimerResolution, settings.GamingFocusMode, settings.LaptopBatterySaver));
                        sb.AppendLine(string.Format("  KI/Remote: Provider={0} Model={1} RemoteEnabled={2} Autostart={3} WhitelistCount={4}",
                            settings.AiProvider, settings.AiModel, settings.RemoteControlEnabled, AppSettings.IsAutostartEnabled() ? "AN" : "AUS", settings.Whitelist != null ? settings.Whitelist.Count : 0));
                    }
                    if (!string.IsNullOrEmpty(extraRuntimeInfo))
                    {
                        foreach (string rl in extraRuntimeInfo.Replace("\r\n", "\n").Split('\n'))
                            if (rl.Trim().Length > 0) sb.AppendLine("  " + rl);
                    }
                    string ff = ClipRecorderEngine.FindFfmpegPath();
                    sb.AppendLine("  FFmpeg Pfad: " + (string.IsNullOrEmpty(ff) ? "NICHT INSTALLIERT" : ff));
                    sb.AppendLine("  FFmpeg Version: " + ReadFfmpegVersionLine(ff));
                    if (!string.IsNullOrEmpty(ff) && hw != null)
                        sb.AppendLine("  Verfuegbare GPU-Encoder: " + string.Join(", ", ClipRecorderEngine.DetectAvailableEncoders(ff, hw.GpuName, null).ToArray()));
                    string brName;
                    string brExe = LiteAppLauncher.FindChromiumBrowserPath(out brName);
                    sb.AppendLine("  Lite-Apps Browser: " + (string.IsNullOrEmpty(brName) ? "Keiner" : (brName + " (" + brExe + ")")));
                    sb.AppendLine("  Clips-Ordner: " + ClipRecorderEngine.ClipsOutputDir);
                    sb.AppendLine("  Admin-Rechte (Elevated): " + IsRunningElevated());
                    if (settings != null)
                    {
                        sb.AppendLine(string.Format("  Clip-Config: DurIdx={0} ResIdx={1} FpsIdx={2} EncIdx={3} QualIdx={4} CapModeIdx={5} AudQualIdx={6} SysVol={7}% MicVol={8}%",
                            settings.ClipDurationIdx, settings.ClipResIdx, settings.ClipFpsIdx, settings.ClipEncoderIdx, settings.ClipQualityIdx,
                            settings.ClipCaptureModeIdx, settings.ClipAudioQualityIdx, settings.ClipSysVolPct, settings.ClipMicVolPct));
                        if (settings.Whitelist != null && settings.Whitelist.Count > 0)
                            sb.AppendLine("  Whitelist: " + string.Join(", ", settings.Whitelist.OrderBy(x => x).ToArray()));
                        if (settings.HighPriorityGames != null && settings.HighPriorityGames.Count > 0)
                            sb.AppendLine("  HighPrioGames: " + string.Join(", ", settings.HighPriorityGames.OrderBy(x => x).ToArray()));
                        if (settings.ConfirmedDrivers != null && settings.ConfirmedDrivers.Count > 0)
                            sb.AppendLine("  ConfirmedDrivers: " + string.Join(", ", settings.ConfirmedDrivers.OrderBy(x => x).ToArray()));
                    }
                    AppendDeepDevTelemetrySections(sb, ff);
                }
                catch { }

                string devLog = DevTelemetryLogPath;
                if (File.Exists(devLog))
                {
                    try
                    {
                        string[] devLines = File.ReadAllLines(devLog, Encoding.UTF8);
                        string[] tail = devLines.Skip(Math.Max(0, devLines.Length - 120)).ToArray();
                        sb.AppendLine();
                        sb.AppendLine(string.Format("[PERSISTENTER DEV-RINGPUFFER (letzte {0} / {1} Zeilen)]", tail.Length, devLines.Length));
                        foreach (string dl in tail) sb.AppendLine("  " + dl);
                    }
                    catch { }
                }
            }

            string desk = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string fileName = DevModeEnabled ? "TrueClose_Dev_Diagnose.txt" : "TrueClose_Diagnose.txt";
            string outPath = Path.Combine(desk, fileName);
            File.WriteAllText(outPath, sb.ToString(), new UTF8Encoding(false));
            return outPath;
        }
    }

    class AiSuggestedAction
    {
        public string Code;
        public string Parameter;
        public string Label;
        public bool NeedsConfirmPopup;
    }

    class AiChatResponse
    {
        public bool Success;
        public string ReplyText;
        public string ErrorMessage;
        public string UsedModel;
        public List<AiSuggestedAction> Actions;

        public AiChatResponse()
        {
            Actions = new List<AiSuggestedAction>();
            UsedModel = "";
        }
    }

    class VoiceMicRecorder
    {
        private bool _recording;
        private string _tempWavPath;
        public bool IsRecording { get { return _recording; } }

        public string Start()
        {
            StopAndDiscard();
            try
            {
                _tempWavPath = Path.Combine(Path.GetTempPath(), "tc_voice_" + DateTime.UtcNow.Ticks + ".wav");
                NativeMethods.mciSendString("close tc_mic", null, 0, IntPtr.Zero);
                int r1 = NativeMethods.mciSendString("open new Type waveaudio Alias tc_mic", null, 0, IntPtr.Zero);
                if (r1 != 0) return "Kein Mikrofon über Windows Audio erreichbar (MCI-Code " + r1 + ").";
                NativeMethods.mciSendString("set tc_mic time format ms bitspersample 16 channels 1 samplespersec 16000 bytespersec 32000 alignment 2", null, 0, IntPtr.Zero);
                int r2 = NativeMethods.mciSendString("record tc_mic", null, 0, IntPtr.Zero);
                if (r2 != 0)
                {
                    NativeMethods.mciSendString("close tc_mic", null, 0, IntPtr.Zero);
                    return "Mikrofon-Aufnahme konnte nicht gestartet werden (Code " + r2 + ").";
                }
                _recording = true;
                return null;
            }
            catch (Exception ex) { return "Mikrofon-Fehler: " + ex.Message; }
        }

        public byte[] StopAndGetWavBytes()
        {
            if (!_recording) return null;
            _recording = false;
            try
            {
                NativeMethods.mciSendString("stop tc_mic", null, 0, IntPtr.Zero);
                NativeMethods.mciSendString("save tc_mic \"" + _tempWavPath + "\"", null, 0, IntPtr.Zero);
                NativeMethods.mciSendString("close tc_mic", null, 0, IntPtr.Zero);
                if (!string.IsNullOrEmpty(_tempWavPath) && File.Exists(_tempWavPath))
                {
                    byte[] data = File.ReadAllBytes(_tempWavPath);
                    try { File.Delete(_tempWavPath); } catch { }
                    return (data.Length > 1000) ? data : null;
                }
            }
            catch { }
            return null;
        }

        public void StopAndDiscard()
        {
            _recording = false;
            try { NativeMethods.mciSendString("stop tc_mic", null, 0, IntPtr.Zero); } catch { }
            try { NativeMethods.mciSendString("close tc_mic", null, 0, IntPtr.Zero); } catch { }
            if (!string.IsNullOrEmpty(_tempWavPath) && File.Exists(_tempWavPath))
                try { File.Delete(_tempWavPath); } catch { }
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

        public static string SanitizeCommandArg(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string clean = Regex.Replace(raw, @"[&|;><^%`\$""'\r\n\t]", "").Trim();
            if (clean.Length > 96) clean = clean.Substring(0, 96).Trim();
            return clean;
        }

        public static string SanitizeUrlSpec(string raw)
        {
            if (string.IsNullOrEmpty(raw)) return "";
            string clean = Regex.Replace(raw, @"[;><^`\$""'\r\n\t]", "").Trim();
            if (clean.Length > 260) clean = clean.Substring(0, 260).Trim();
            return clean;
        }

        public static bool IsProtectedSystemTarget(string name)
        {
            string l = (name ?? "").ToLowerInvariant();
            string[] blocked = new string[] { "windows", "explorer", "system32", "defender", "kernel", "webview", "visual c++", ".net", "directx", "nvidia driver", "amd software", "radeon", "chipset", "trueclose" };
            foreach (string b in blocked) if (l.Contains(b)) return true;
            return false;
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

        private static int ScoreGeminiModel(string id)
        {
            string l = (id ?? "").ToLowerInvariant();
            if (!l.StartsWith("gemini-")) return -1;
            // Skip non-chat, legacy, and slow/experimental/codename models (e.g. gemini-4-hydrogen)
            string[] skip = new string[] {
                "embedding", "aqa", "imagen", "veo", "tts", "audio", "live", "gemma",
                "learnlm", "robotics", "computer-use", "vision", "1.0", "1.5",
                "thinking", "deep-research", "hydrogen", "carbon", "argon", "helium", "neon", "lithium"
            };
            foreach (string s in skip) if (l.Contains(s)) return -1;

            // Only pick known reliable flash / flash-lite / pro models
            bool isFlashLite = l.Contains("flash-lite");
            bool isFlash = l.Contains("flash") && !isFlashLite && !l.Contains("8b");
            bool isPro = l.Contains("pro");
            if (!isFlashLite && !isFlash && !isPro) return -1;

            int score = 0;
            // Strongly prefer fast, lightweight, high-quota Flash & Flash-Lite models (instant voice & chat, zero timeout!)
            if (isFlashLite) score += 2600;
            else if (isFlash) score += 2500;
            else score += 1000; // Pro only as fallback

            Match vm = Regex.Match(l, @"gemini-(\d+)(?:\.(\d+))?");
            if (vm.Success)
            {
                int maj = 0; int min = 0;
                int.TryParse(vm.Groups[1].Value, out maj);
                if (vm.Groups[2].Success) int.TryParse(vm.Groups[2].Value, out min);
                score += maj * 100 + min * 10;
            }

            if (l.Contains("latest")) score += 60;
            if (l.Contains("preview") || l.Contains("exp")) score -= 80;
            if (Regex.IsMatch(l, @"-\d{2,4}$")) score -= 25;
            return score;
        }

        private static int ScoreOpenAiModel(string id)
        {
            string l = (id ?? "").ToLowerInvariant();
            if (!l.StartsWith("gpt-")) return -1;
            if (l.Contains("audio") || l.Contains("realtime") || l.Contains("transcribe") || l.Contains("tts") || l.Contains("search") || l.Contains("image") || l.Contains("instruct")) return -1;
            int score = 0;
            Match vm = Regex.Match(l, @"gpt-(\d+)(?:\.(\d+))?");
            if (vm.Success)
            {
                int maj = 0; int min = 0;
                int.TryParse(vm.Groups[1].Value, out maj);
                if (vm.Groups[2].Success) int.TryParse(vm.Groups[2].Value, out min);
                score += maj * 1000 + min * 100;
            }
            if (l.Contains("4o")) score += 50;
            if (l.Contains("mini")) score += 10;
            if (l.Contains("nano")) score -= 10;
            if (Regex.IsMatch(l, @"-\d{4}-\d{2}-\d{2}$")) score -= 20;
            return score;
        }

        public static List<string> DiscoverBestModels(string provider, string apiKey, string customEndpoint)
        {
            List<string> results = new List<string>();
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;
                if (provider == "Gemini" && !string.IsNullOrEmpty(apiKey))
                {
                    string url = "https://generativelanguage.googleapis.com/v1beta/models?pageSize=100&key=" + Uri.EscapeDataString(apiKey.Trim());
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                    req.Timeout = 10000; req.ReadWriteTimeout = 10000;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        List<KeyValuePair<string, int>> scored = new List<KeyValuePair<string, int>>();
                        foreach (Match m in Regex.Matches(json, "\"name\"\\s*:\\s*\"models/([^\"]+)\""))
                        {
                            string mid = m.Groups[1].Value.Trim();
                            int endChunk = Math.Min(json.Length, m.Index + 1600);
                            string chunk = json.Substring(m.Index, endChunk - m.Index);
                            if (chunk.IndexOf("generateContent", StringComparison.OrdinalIgnoreCase) < 0) continue;
                            int sc = ScoreGeminiModel(mid);
                            if (sc > 0) scored.Add(new KeyValuePair<string, int>(mid, sc));
                        }
                        foreach (KeyValuePair<string, int> kv in scored.OrderByDescending(x => x.Value))
                            if (!results.Contains(kv.Key)) results.Add(kv.Key);
                    }
                }
                else if (provider == "OpenAI" && !string.IsNullOrEmpty(apiKey) && string.IsNullOrEmpty(customEndpoint))
                {
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create("https://api.openai.com/v1/models");
                    req.Timeout = 10000; req.ReadWriteTimeout = 10000;
                    req.Headers.Add("Authorization", "Bearer " + apiKey.Trim());
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        List<KeyValuePair<string, int>> scored = new List<KeyValuePair<string, int>>();
                        foreach (Match m in Regex.Matches(json, "\"id\"\\s*:\\s*\"([^\"]+)\""))
                        {
                            string mid = m.Groups[1].Value.Trim();
                            int sc = ScoreOpenAiModel(mid);
                            if (sc > 0) scored.Add(new KeyValuePair<string, int>(mid, sc));
                        }
                        foreach (KeyValuePair<string, int> kv in scored.OrderByDescending(x => x.Value))
                            if (!results.Contains(kv.Key)) results.Add(kv.Key);
                    }
                }
                else if (provider == "Ollama")
                {
                    string baseUrl = "http://localhost:11434";
                    if (!string.IsNullOrEmpty(customEndpoint))
                    {
                        Match bm = Regex.Match(customEndpoint, @"^https?://[^/]+");
                        if (bm.Success) baseUrl = bm.Value;
                    }
                    HttpWebRequest req = (HttpWebRequest)WebRequest.Create(baseUrl + "/api/tags");
                    req.Timeout = 4000; req.ReadWriteTimeout = 4000;
                    using (HttpWebResponse resp = (HttpWebResponse)req.GetResponse())
                    using (StreamReader sr = new StreamReader(resp.GetResponseStream(), Encoding.UTF8))
                    {
                        string json = sr.ReadToEnd();
                        foreach (Match m in Regex.Matches(json, "\"name\"\\s*:\\s*\"([^\"]+)\""))
                        {
                            string mid = m.Groups[1].Value.Trim();
                            if (mid.Length > 0 && !results.Contains(mid)) results.Add(mid);
                        }
                    }
                }
            }
            catch { }

            if (results.Count == 0)
            {
                if (provider == "Gemini") results.AddRange(new string[] { "gemini-flash-lite-latest", "gemini-flash-latest", "gemini-2.5-flash-lite", "gemini-2.5-flash", "gemini-2.0-flash" });
                else if (provider == "OpenAI") results.AddRange(new string[] { "gpt-4o", "gpt-4o-mini" });
                else results.Add("llama3.2");
            }
            return results;
        }

        public static string BuildSystemPrompt()
        {
            return
                "Du bist der eingebaute TrueClose PC- & Laptop-Assistent direkt auf dem Windows-Rechner des Nutzers. " +
                "Antworte direkt, locker, klar und auf Deutsch (kurz & konkret). " +
                "Du erhältst echte Live-Daten des PCs (CPU, GPU, RAM, Top-Prozesse, installierte Apps, Akku/Netzteil, Treiber, Temperaturen). " +
                "Wenn der Nutzer dir eine Sprachnachricht sendet, schreibe in Zeile 1 kurz 'Verstanden: <gesprochene Frage>' und beantworte sie direkt.\n\n" +
                "WICHTIG — Du kannst den PC über sichere TrueClose-Befehle (mit Nutzer-Bestätigung) direkt steuern! " +
                "Wenn der Nutzer eine Aktion wünscht (z. B. App installieren, App deinstallieren, Windows updaten, aufräumen, Einstellungen öffnen), füge die passenden Tags am Ende deiner Antwort in eigenen Zeilen ein:\n" +
                "[ACTION:OPEN_APP:AppName] (Öffnet eine installierte App direkt auf dem PC, z. B. Steam, Discord, Spotify, Brave, VLC, OBS Studio, Explorer, Notepad)\n" +
                "[ACTION:OPEN_URL:Browser|URL] (Öffnet eine Webseite oder Suche im gewünschten Browser, z. B. Brave|https://www.youtube.com/ oder Brave|https://www.youtube.com/results?search_query=Suchbegriff oder Default|https://www.google.com/)\n" +
                "[ACTION:DELETE_PATH:OrdnerOderDateiname] (Verschiebt eine Datei oder einen Ordner auf Desktop, Downloads oder Dokumente sicher in den Papierkorb — z. B. Server oder Desktop\\Server; NIEMALS Windows-Systemordner!)\n" +
                "[ACTION:LAUNCH_GAME:Spielname] (Startet ein installiertes Spiel direkt — z. B. Delta Force, Counter-Strike 2, Assetto Corsa EVO, BeamNG.drive; öffnet bei Steam-Spielen automatisch Steam + das Spiel!)\n" +
                "[ACTION:INSTALL_APP:AppName] (Installiert eine App per Winget, z. B. VLC, Discord, OBS Studio, 7-Zip, Steam)\n" +
                "[ACTION:UNINSTALL_APP:AppName] (Deinstalliert eine installierte Nutzer-App per Winget — nutze den exakten Namen aus der Liste installierter Apps; NIEMALS Windows-Systemkomponenten!)\n" +
                "[ACTION:WINDOWS_UPDATE] (Startet sofort Windows Update Suche & öffnet Windows Update)\n" +
                "[ACTION:WINGET_UPGRADE_ALL] (Aktualisiert alle installierten PC-Programme auf einmal per Winget)\n" +
                "[ACTION:OPEN_SETTINGS:Ziel] (Öffnet Windows-Bereich: windowsupdate | appsfeatures | sound | display | coreisolation | taskmgr | devmgmt)\n" +
                "[ACTION:CLEAN_BG] (Hintergrund-Apps leeren & RAM freigeben)\n" +
                "[ACTION:RAM_BOOST] (Arbeitsspeicher sofort trimmen)\n" +
                "[ACTION:GAMING_TURBO] (Gaming-Turbo: Ultimative Leistung + Aufräumen)\n" +
                "[ACTION:POWER_BALANCED] (Energieprofil Ausbalanciert für Laptop-Akku/Kühlung)\n" +
                "[ACTION:ECO_MAX] (Aktiviert Maximalen Energiesparmodus Eco-Max: CPU-Boost aus, Takt 55%, PCIe/WLAN/USB Sparen, Windows EcoQoS Effizienzmodus & Hintergrund leeren)\n" +
                "[ACTION:ECO_OFF] (Beendet Maximalen Energiesparmodus Eco-Max und stellt volle Leistung / vorheriges Profil wieder her)\n" +
                "[ACTION:CLEAN_TEMP] (Windows Temp-Dateien bereinigen)\n" +
                "[ACTION:CLEAN_SHADERS] (GPU/DirectX Shader-Cache leeren)\n" +
                "[ACTION:FLUSH_DNS] (DNS-Cache / Netzwerk zurücksetzen)\n" +
                "[ACTION:CHECK_DRIVERS] (Treiber- & Windows-Update-Scan öffnen)\n" +
                "[ACTION:KILL_APP:Prozessname] (Beendet eine laufende Nutzer-App sauber)\n" +
                "[ACTION:MEDIA_KEY:Befehl] (Medien/Lautstärke steuern: PLAY | NEXT | PREV | MUTE | VOLUP | VOLDOWN)\n\n" +
                "FEHLERTOLERANZ: Wenn der Nutzer Abkürzungen, Umgangssprache, kleine Tippfehler oder Spracherkennungs-Patzer verwendet " +
                "(z. B. 'mach mal valo an', 'cs starten', 'ac evo', 'ets', 'tsw', 'yt musik', 'spoti'), ordne die Absicht selbstständig " +
                "dem passenden installierten Spiel oder Programm aus den Live-Daten zu und gib direkt das exakte [ACTION:...]-Tag aus, ohne kleinlich nachzufragen.";
        }

        public static double FuzzySimilarity(string a, string b)
        {
            string s1 = Regex.Replace((a ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
            string s2 = Regex.Replace((b ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
            if (s1.Length == 0 || s2.Length == 0) return 0.0;
            if (s1 == s2) return 1.0;
            if (s1.Contains(s2) || s2.Contains(s1))
            {
                int mn = Math.Min(s1.Length, s2.Length);
                int mx = Math.Max(s1.Length, s2.Length);
                if (mn >= 3) return 0.78 + 0.20 * ((double)mn / mx);
            }
            int n = s1.Length; int m = s2.Length;
            if (Math.Abs(n - m) > Math.Max(4, Math.Max(n, m) / 2)) return 0.0;
            int[] prev = new int[m + 1];
            int[] curr = new int[m + 1];
            for (int j = 0; j <= m; j++) prev[j] = j;
            for (int i = 1; i <= n; i++)
            {
                curr[0] = i;
                char c1 = s1[i - 1];
                for (int j = 1; j <= m; j++)
                {
                    int cost = (c1 == s2[j - 1]) ? 0 : 1;
                    int del = prev[j] + 1;
                    int ins = curr[j - 1] + 1;
                    int sub = prev[j - 1] + cost;
                    curr[j] = Math.Min(Math.Min(del, ins), sub);
                }
                int[] tmp = prev; prev = curr; curr = tmp;
            }
            int dist = prev[m];
            return 1.0 - ((double)dist / Math.Max(n, m));
        }

        public static string ExpandCommonAlias(string input)
        {
            string low = (input ?? "").Trim().ToLowerInvariant();
            string clean = Regex.Replace(low, "[^a-z0-9]", "");
            if (clean == "cs" || clean == "cs2" || clean == "csgo" || clean == "counterstrike") return "Counter-Strike 2";
            if (clean == "ets" || clean == "ets2" || clean == "eurotruck") return "Euro Truck Simulator 2";
            if (clean == "ats" || clean == "americantruck") return "American Truck Simulator";
            if (clean == "ace" || clean == "acevo" || clean == "assettocorsaevo") return "Assetto Corsa EVO";
            if (clean == "acr" || clean == "acrally" || clean == "assettocorsarally") return "Assetto Corsa Rally";
            if (clean == "acc" || clean == "competizione") return "Assetto Corsa Competizione";
            if (clean == "tsw" || clean == "tsw7" || clean == "trainsim" || clean == "trainsimworld") return "Train Sim World";
            if (clean == "valo" || clean == "valorent" || clean == "valorant") return "VALORANT";
            if (clean == "beam" || clean == "beamng" || clean == "biemng") return "BeamNG.drive";
            if (clean == "mc" || clean == "minekraft") return "Minecraft";
            if (clean == "df" || clean == "delta" || clean == "deltaforce") return "Delta Force";
            if (clean == "fn" || clean == "fortnight") return "Fortnite";
            if (clean == "bc" || clean == "bodycam") return "Bodycam";
            if (clean == "dc" || clean == "diskord") return "Discord";
            if (clean == "spoti" || clean == "spottify") return "Spotify";
            if (clean == "stiem" || clean == "stiemm") return "Steam";
            if (clean == "braeve" || clean == "bref") return "Brave";
            if (clean == "yt" || clean == "jutub") return "YouTube";
            if (clean == "tm" || clean == "taskmgr") return "Taskmanager";
            return input;
        }

        public static AiChatResponse ProcessOfflineLocalCommand(string pcContext, string userQuestion, List<GameEntry> knownGames)
        {
            AiChatResponse resp = new AiChatResponse { Success = true, UsedModel = "Lokal-Offline" };
            string q = (userQuestion ?? "").Trim();
            string low = q.ToLowerInvariant();
            List<string> notes = new List<string>();
            HashSet<string> addedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            Action<string, string> addAct = delegate(string code, string param)
            {
                string p = (code == "OPEN_URL") ? SanitizeUrlSpec(param) : SanitizeCommandArg(param);
                string key = code + ":" + p;
                if (addedKeys.Contains(key)) return;
                bool needsPopup;
                string lbl = MapActionLabel(code, p, out needsPopup);
                if (!string.IsNullOrEmpty(lbl))
                {
                    addedKeys.Add(key);
                    resp.Actions.Add(new AiSuggestedAction { Code = code, Parameter = p, Label = lbl, NeedsConfirmPopup = needsPopup });
                }
            };

            if (knownGames != null && (low.Contains("start") || low.Contains("öffne") || low.Contains("oeffne") || low.Contains("spiel") || low.Contains("mach") || low.Contains("launch") || low.Contains("zock") || low.Contains("an")))
            {
                string qNorm = Regex.Replace(low, "[^a-z0-9]", "");
                string[] words = Regex.Split(low, @"[^a-z0-9äöüß]+");
                string expandedQuery = low;
                foreach (string w in words)
                {
                    if (w.Length >= 2)
                    {
                        string exp = ExpandCommonAlias(w);
                        if (!string.Equals(exp, w, StringComparison.OrdinalIgnoreCase))
                            expandedQuery += " " + exp.ToLowerInvariant();
                    }
                }
                string expNorm = Regex.Replace(expandedQuery, "[^a-z0-9]", "");
                GameEntry bestGame = null;
                double bestGameScore = 0.0;

                foreach (GameEntry g in knownGames)
                {
                    string gName = (g.Name ?? "").Trim();
                    string gNorm = Regex.Replace(gName.ToLowerInvariant(), "[^a-z0-9]", "");
                    if (gNorm.Length < 3) continue;
                    if (qNorm.Contains(gNorm) || expNorm.Contains(gNorm))
                    {
                        bestGame = g; bestGameScore = 1.0; break;
                    }
                    for (int wi = 0; wi < words.Length; wi++)
                    {
                        if (words[wi].Length < 4) continue;
                        double sc = FuzzySimilarity(words[wi], gName);
                        if (wi + 1 < words.Length)
                            sc = Math.Max(sc, FuzzySimilarity(words[wi] + words[wi + 1], gName));
                        if (sc > bestGameScore && sc >= 0.72) { bestGameScore = sc; bestGame = g; }
                    }
                }
                if (bestGame != null)
                {
                    addAct("LAUNCH_GAME", bestGame.Name);
                    notes.Add("Spiel erkannt: " + bestGame.Name + " (" + bestGame.Source + ") — wird direkt gestartet.");
                }
            }

            string[,] quickApps = new string[,]
            {
                { "steam", "Steam" }, { "discord", "Discord" }, { "spoti", "Spotify" }, { "spotify", "Spotify" },
                { "brave", "Brave" }, { "chrome", "Chrome" }, { "edge", "Edge" },
                { "firefox", "Firefox" }, { "obs", "OBS Studio" }, { "vlc", "VLC" },
                { "explorer", "Explorer" }, { "taskmanager", "Taskmanager" }, { "task manager", "Taskmanager" },
                { "notepad", "Notepad" }, { "editor", "Notepad" }, { "rechner", "Rechner" },
                { "einstellungen", "Einstellungen" }, { "powershell", "PowerShell" }, { "terminal", "Terminal" },
                { "epic", "Epic Games Launcher" }, { "roblox", "Roblox" }, { "whatsapp", "WhatsApp" }
            };
            bool wantsOpen = low.Contains("öffne") || low.Contains("oeffne") || low.Contains("starte") || low.Contains("mach ") || low.Contains("open ") || low.Contains("launch ") || low.Contains("suche") || low.Contains("geh auf") || low.Contains("zeig");
            bool wantsKill = low.Contains("beende") || low.Contains("schließ") || low.Contains("schliess") || low.Contains("kill") || low.Contains("stopp");
            bool wantsDeleteFile = (low.Contains("lösch") || low.Contains("loesch") || low.Contains("entfern")) && (low.Contains("ordner") || low.Contains("datei") || low.Contains("desktop") || low.Contains("download") || low.Contains("dokument"));
            bool wantsUninstall = !wantsDeleteFile && (low.Contains("deinstall") || low.Contains("entfern") || low.Contains("lösch") || low.Contains("loesch"));
            bool wantsInstall = (low.Contains("installier") && !wantsUninstall && !wantsDeleteFile);

            // A) Safe Desktop/Downloads/Documents Folder or File deletion (moves to Recycle Bin!)
            if (wantsDeleteFile)
            {
                Match dm = Regex.Match(q, @"(?i)(?:ordner|datei|folder|file)\s+(?:namens\s+)?[""']?([a-zA-Z0-9ÄÖÜäöüß._ -]{2,48})[""']?");
                if (!dm.Success) dm = Regex.Match(q, @"(?i)(?:lösche|loesche|lösch|loesch|entferne)\s+(?:den\s+|die\s+|das\s+)?(?:ordner\s+|datei\s+)?[""']?([a-zA-Z0-9ÄÖÜäöüß._ -]{2,48})[""']?");
                if (dm.Success)
                {
                    string tgt = Regex.Replace(dm.Groups[1].Value, @"(?i)(auf\s+meinem\s+desktop|auf\s+dem\s+desktop|vom\s+desktop|im\s+desktop|in\s+downloads|bitte|mal|jetzt)", "").Trim();
                    if (tgt.Length >= 2)
                    {
                        addAct("DELETE_PATH", tgt);
                        notes.Add("Ziel für Papierkorb erkannt: " + tgt + " (wird vor dem Löschen bestätigt).");
                    }
                }
            }

            // B) Browser + Website / Search (e.g. "Öffne Brave und öffne darin YouTube", "Suche auf YouTube nach X")
            string targetBrowser = "Default";
            if (low.Contains("brave")) targetBrowser = "Brave";
            else if (low.Contains("chrome")) targetBrowser = "Chrome";
            else if (low.Contains("edge")) targetBrowser = "Edge";
            else if (low.Contains("firefox")) targetBrowser = "Firefox";
            else if (low.Contains("opera")) targetBrowser = "Opera";

            string[,] webSites = new string[,]
            {
                { "youtube", "https://www.youtube.com/" }, { "yt", "https://www.youtube.com/" }, { "google", "https://www.google.com/" },
                { "twitch", "https://www.twitch.tv/" }, { "netflix", "https://www.netflix.com/" },
                { "github", "https://github.com/" }, { "amazon", "https://www.amazon.de/" },
                { "reddit", "https://www.reddit.com/" }, { "instagram", "https://www.instagram.com/" },
                { "tiktok", "https://www.tiktok.com/" }, { "chatgpt", "https://chatgpt.com/" },
                { "gemini", "https://gemini.google.com/app" }, { "wikipedia", "https://de.wikipedia.org/" }
            };
            bool handledBrowserUrl = false;
            if (wantsOpen && !wantsKill && !wantsUninstall && !wantsInstall && !wantsDeleteFile)
            {
                // Check explicit URL in prompt
                Match um = Regex.Match(q, @"(https?://[^\s]+)", RegexOptions.IgnoreCase);
                if (um.Success)
                {
                    addAct("OPEN_URL", targetBrowser + "|" + um.Groups[1].Value);
                    notes.Add("Öffne Webseite in " + targetBrowser + ": " + um.Groups[1].Value);
                    handledBrowserUrl = true;
                }
                else
                {
                    // Check YouTube search ("suche auf youtube nach ...")
                    Match ytSearch = Regex.Match(q, @"(?i)(?:suche|such)\s+(?:auf\s+|in\s+|bei\s+)?(?:youtube\s+)?(?:nach\s+)([^

.,!?]{2,60})");
                    if (low.Contains("youtube") && ytSearch.Success)
                    {
                        string sq = ytSearch.Groups[1].Value.Trim();
                        addAct("OPEN_URL", targetBrowser + "|https://www.youtube.com/results?search_query=" + Uri.EscapeDataString(sq));
                        notes.Add("Öffne YouTube-Suche in " + targetBrowser + ": " + sq);
                        handledBrowserUrl = true;
                    }
                    else
                    {
                        for (int wi = 0; wi < webSites.GetLength(0); wi++)
                        {
                            if (low.Contains(webSites[wi, 0]))
                            {
                                addAct("OPEN_URL", targetBrowser + "|" + webSites[wi, 1]);
                                notes.Add("Öffne " + webSites[wi, 0] + " in " + targetBrowser + ".");
                                handledBrowserUrl = true;
                                break;
                            }
                        }
                    }
                }
            }

            if (wantsOpen && !handledBrowserUrl && !wantsKill && !wantsUninstall && !wantsInstall && !wantsDeleteFile)
            {
                for (int i = 0; i < quickApps.GetLength(0); i++)
                {
                    if (low.Contains(quickApps[i, 0]))
                    {
                        addAct("OPEN_APP", quickApps[i, 1]);
                        notes.Add("App wird geöffnet: " + quickApps[i, 1]);
                    }
                }
                if (resp.Actions.Count == 0)
                {
                    Match om = Regex.Match(q, @"(?i)(?:öffne|oeffne|starte|open|launch)\s+(?:mir\s+)?(?:bitte\s+)?([a-zA-Z0-9ÄÖÜäöüß ._-]{2,32})");
                    if (om.Success)
                    {
                        string cand = Regex.Replace(om.Groups[1].Value, @"(?i)\b(bitte|mal|jetzt|auf|an|für mich|fuer mich)\b", "").Trim();
                        if (cand.Length >= 2) { addAct("OPEN_APP", cand); notes.Add("Suche & öffne App: " + cand); }
                    }
                }
            }

            if (wantsKill)
            {
                Match km = Regex.Match(q, @"(?i)(?:beende|schließe|schliesse|schließ|schliess|kill)\s+(?:bitte\s+)?([a-zA-Z0-9._-]{2,32})");
                if (km.Success)
                {
                    string tgt = km.Groups[1].Value.Trim();
                    addAct("KILL_APP", tgt);
                    notes.Add("Beende laufende App: " + tgt);
                }
            }
            if (wantsUninstall)
            {
                Match um = Regex.Match(q, @"(?i)(?:deinstalliere|deinstallier|entferne)\s+(?:mir\s+)?(?:bitte\s+)?([a-zA-Z0-9ÄÖÜäöüß ._-]{2,40})");
                if (um.Success)
                {
                    string tgt = um.Groups[1].Value.Trim();
                    addAct("UNINSTALL_APP", tgt);
                    notes.Add("Deinstallation vorbereitet: " + tgt);
                }
            }
            if (wantsInstall)
            {
                Match im = Regex.Match(q, @"(?i)(?:installiere|installier)\s+(?:mir\s+)?(?:bitte\s+)?([a-zA-Z0-9ÄÖÜäöüß ._-]{2,40})");
                if (im.Success)
                {
                    string tgt = im.Groups[1].Value.Trim();
                    addAct("INSTALL_APP", tgt);
                    notes.Add("Installation vorbereitet (benötigt Internet für Download): " + tgt);
                }
            }

            if (low.Contains("windows update") || low.Contains("windows updaten") || low.Contains("windows aktualis"))
            {
                addAct("WINDOWS_UPDATE", "");
                notes.Add("Öffne Windows Update & starte Suche.");
            }
            if (low.Contains("alle apps") && (low.Contains("updat") || low.Contains("aktualis")))
            {
                addAct("WINGET_UPGRADE_ALL", "");
                notes.Add("Starte Winget-Aktualisierung für alle Programme.");
            }
            if (low.Contains("hintergrund") || low.Contains("aufräum") || low.Contains("aufraeum") || low.Contains("leeren"))
            {
                addAct("CLEAN_BG", "");
                notes.Add("Räume unnötige Hintergrund-Apps auf.");
            }
            if (low.Contains("ram") && (low.Contains("boost") || low.Contains("frei") || low.Contains("trim") || low.Contains("frisst") || low.Contains("viel")))
            {
                addAct("RAM_BOOST", "");
                addAct("CLEAN_BG", "");
                notes.Add("RAM-Boost & Hintergrund-Aufräumen vorgeschlagen.");
            }
            if (low.Contains("turbo") || low.Contains("mehr fps") || low.Contains("leistung") || low.Contains("ruckel"))
            {
                addAct("GAMING_TURBO", "");
                notes.Add("Gaming-Turbo (Ultimative Leistung + RAM-Aufräumen) bereit.");
            }
            if ((low.Contains("eco") || low.Contains("energiespar") || low.Contains("stromspar")) && (low.Contains("aus") || low.Contains("beend") || low.Contains("stopp") || low.Contains("deaktiv") || low.Contains("normal")))
            {
                addAct("ECO_OFF", "");
                notes.Add("Maximaler Energiesparmodus wird beendet (Normalmodus wiederherstellen).");
            }
            else if (low.Contains("eco") || low.Contains("maximal") && low.Contains("spar") || low.Contains("strom spar") || low.Contains("stromspar") || low.Contains("energiespar"))
            {
                addAct("ECO_MAX", "");
                notes.Add("Maximaler Energiesparmodus (Eco-Max: CPU-Boost aus, EcoQoS, Hintergrund leeren) bereit.");
            }
            else if (low.Contains("akku") || low.Contains("spar") || low.Contains("ausbalanciert") || low.Contains("leise"))
            {
                addAct("POWER_BALANCED", "");
                notes.Add("Wechsel auf Energieprofil Ausbalanciert bereit.");
            }
            if (low.Contains("temp") && (low.Contains("lösch") || low.Contains("loesch") || low.Contains("leer") || low.Contains("bereinig")))
            {
                addAct("CLEAN_TEMP", "");
                notes.Add("Windows Temp-Bereinigung bereit.");
            }
            if (low.Contains("shader"))
            {
                addAct("CLEAN_SHADERS", "");
                notes.Add("DirectX/GPU Shader-Cache-Bereinigung bereit.");
            }
            if (low.Contains("dns") || low.Contains("ping") || low.Contains("internet reset"))
            {
                addAct("FLUSH_DNS", "");
                notes.Add("DNS-Cache-Reset bereit.");
            }
            if (low.Contains("treiber") || low.Contains("bios") || low.Contains("xmp"))
            {
                addAct("CHECK_DRIVERS", "");
                notes.Add("Öffne Treiber- & Hardware-Check.");
            }
            if (low.Contains("lauter") || low.Contains("lautstärke hoch") || low.Contains("ton lauter"))
            {
                addAct("MEDIA_KEY", "VOLUP");
                notes.Add("Lautstärke wird erhöht.");
            }
            else if (low.Contains("leiser") || low.Contains("lautstärke runter") || low.Contains("ton leiser"))
            {
                addAct("MEDIA_KEY", "VOLDOWN");
                notes.Add("Lautstärke wird gesenkt.");
            }
            else if (low.Contains("stumm") || low.Contains("mute") || low.Contains("ton aus"))
            {
                addAct("MEDIA_KEY", "MUTE");
                notes.Add("Ton Stumm ein/aus.");
            }
            else if (low.Contains("nächster song") || low.Contains("naechster song") || low.Contains("nächstes lied") || low.Contains("weiter skippen") || low.Contains("skip"))
            {
                addAct("MEDIA_KEY", "NEXT");
                notes.Add("Nächster Titel.");
            }
            else if (low.Contains("vorheriger song") || low.Contains("zurück musik") || low.Contains("letztes lied"))
            {
                addAct("MEDIA_KEY", "PREV");
                notes.Add("Vorheriger Titel.");
            }
            else if (low.Contains("musik pause") || low.Contains("pause musik") || low.Contains("play pause") || low.Contains("musik weiter") || low == "pause" || low == "play")
            {
                addAct("MEDIA_KEY", "PLAY");
                notes.Add("Play / Pause umgeschaltet.");
            }

            StringBuilder reply = new StringBuilder();
            if (notes.Count > 0)
            {
                reply.AppendLine("✓ Offline-Befehl direkt erkannt (ohne Internet):");
                foreach (string n in notes) reply.AppendLine("• " + n);
            }
            else
            {
                reply.AppendLine("ℹ Offline-Modus (kein Internet aktiv) — Aktuelle Live-Werte deines PCs:");
                reply.AppendLine();
                foreach (string ln in (pcContext ?? "").Replace("\r\n", "\n").Split('\n'))
                {
                    if (ln.StartsWith("Gerät:") || ln.StartsWith("CPU:") || ln.StartsWith("GPU:") || ln.StartsWith("RAM:") || ln.StartsWith("GPU-Temperatur:") || ln.StartsWith("  - "))
                        reply.AppendLine(ln);
                }
                reply.AppendLine();
                reply.AppendLine("Tipp für Offline-Befehle: Sag z. B. „Öffne Steam und starte Delta Force“, „Was frisst RAM?“, „Mach Gaming-Turbo“, „Temp löschen“ oder „Öffne Discord“. Für freie KI-Gespräche ohne Internet wähle oben „Ollama (Lokal)“.");
            }

            if (low.Contains("frisst") || low.Contains("check") || low.Contains("status") || low.Contains("temperatur"))
            {
                reply.AppendLine();
                reply.AppendLine("Live-Systemwerte:");
                foreach (string ln in (pcContext ?? "").Replace("\r\n", "\n").Split('\n'))
                {
                    if (ln.StartsWith("CPU:") || ln.StartsWith("RAM:") || ln.StartsWith("GPU-Temperatur:") || ln.StartsWith("Gerät:") || ln.StartsWith("  - "))
                        reply.AppendLine(ln);
                }
            }

            resp.ReplyText = reply.ToString().Trim();
            return resp;
        }

        public static AiChatResponse SendChatQuery(string provider, string model, string apiKey, string customEndpoint, string pcContext, string userQuestion, byte[] wavAudioBytes, byte[] jpegImageBytes)
        {
            return SendChatQueryWithMime(provider, model, apiKey, customEndpoint, pcContext, userQuestion, wavAudioBytes, "audio/wav", jpegImageBytes);
        }

        public static AiChatResponse SendChatQueryWithMime(string provider, string model, string apiKey, string customEndpoint, string pcContext, string userQuestion, byte[] wavAudioBytes, string audioMimeType, byte[] jpegImageBytes)
        {
            AiChatResponse respObj = new AiChatResponse();
            try
            {
                ServicePointManager.SecurityProtocol = (SecurityProtocolType)3072 | SecurityProtocolType.Tls;

                if (provider == "Gemini" && string.IsNullOrEmpty(apiKey))
                { respObj.ErrorMessage = "Bitte gib deinen kostenlosen Google Gemini API-Key ein (oder nutze unten „🌐 Gemini Web“ ohne Key)."; return respObj; }
                if (provider != "Gemini" && provider != "Ollama" && string.IsNullOrEmpty(apiKey) && string.IsNullOrEmpty(customEndpoint))
                { respObj.ErrorMessage = "Bitte gib deinen API-Key ein (oder nutze den kostenlosen Web-Modus)."; return respObj; }

                string reqModel = (model ?? "").Trim();
                bool isAuto = string.IsNullOrEmpty(reqModel) || reqModel.StartsWith("Auto", StringComparison.OrdinalIgnoreCase);
                List<string> candidates = new List<string>();
                if (!isAuto) candidates.Add(reqModel);

                List<string> discovered = DiscoverBestModels(provider, apiKey, customEndpoint);
                foreach (string dm in discovered)
                    if (!candidates.Contains(dm)) candidates.Add(dm);

                int maxAttempts = Math.Min(candidates.Count, 5);
                string lastErr = "";

                for (int i = 0; i < maxAttempts; i++)
                {
                    string tryModel = candidates[i];
                    int httpStatus;
                    AiChatResponse attempt = SendSingleModelRequest(provider, tryModel, apiKey, customEndpoint, pcContext, userQuestion, wavAudioBytes, audioMimeType, jpegImageBytes, out httpStatus);
                    if (attempt.Success)
                    {
                        attempt.UsedModel = tryModel;
                        return attempt;
                    }
                    lastErr = attempt.ErrorMessage;
                    bool retryable = (httpStatus == 0 || httpStatus == 404 || httpStatus == 408 || httpStatus == 429 || httpStatus == 400 || httpStatus == 403 || httpStatus == 500 || httpStatus == 503);
                    if (!retryable) break;
                }

                respObj.ErrorMessage = string.IsNullOrEmpty(lastErr) ? "Kein kompatibles KI-Modell erreichbar." : lastErr;
                return respObj;
            }
            catch (Exception ex)
            {
                respObj.ErrorMessage = "KI-Fehler: " + ex.Message;
                return respObj;
            }
        }

        private static AiChatResponse SendSingleModelRequest(string provider, string mdl, string apiKey, string customEndpoint, string pcContext, string userQuestion, byte[] wavAudioBytes, string audioMimeType, byte[] jpegImageBytes, out int httpStatus)
        {
            httpStatus = 0;
            AiChatResponse respObj = new AiChatResponse();
            try
            {
                string sysPrompt = BuildSystemPrompt();
                string extraHint = (jpegImageBytes != null && jpegImageBytes.Length > 0)
                    ? "\n(Dir wurde ein aktueller Screenshot des PC-/Spiel-Bildschirms mitgeschickt. Schau genau hin, beschreibe was auffällt und hilf direkt!)"
                    : "";
                string fullUserMsg = "=== AKTUELLE LIVE-DATEN MEINES PCs ===\n" + pcContext + "\n=== MEINE ANFRAGE ===\n" + userQuestion + extraHint;

                string url;
                string bodyJson;
                string authHeader = null;
                bool hasAudio = (wavAudioBytes != null && wavAudioBytes.Length > 0);
                bool hasImage = (jpegImageBytes != null && jpegImageBytes.Length > 0);

                if (provider == "Gemini")
                {
                    url = string.Format("https://generativelanguage.googleapis.com/v1beta/models/{0}:generateContent?key={1}", Uri.EscapeDataString(mdl), Uri.EscapeDataString(apiKey.Trim()));
                    List<string> parts = new List<string>();
                    string txtMsg = fullUserMsg + (hasAudio ? "\n(Höre dir die beigefügte deutsche Sprachnachricht an und führe sie aus!)" : "");
                    parts.Add("{\"text\":\"" + JsonEscape(txtMsg) + "\"}");
                    if (hasImage)
                        parts.Add("{\"inline_data\":{\"mime_type\":\"image/jpeg\",\"data\":\"" + Convert.ToBase64String(jpegImageBytes) + "\"}}");
                    if (hasAudio)
                    {
                        string safeMime = string.IsNullOrEmpty(audioMimeType) ? "audio/wav" : audioMimeType;
                        parts.Add("{\"inline_data\":{\"mime_type\":\"" + JsonEscape(safeMime) + "\",\"data\":\"" + Convert.ToBase64String(wavAudioBytes) + "\"}}");
                    }
                    bodyJson = "{\"system_instruction\":{\"parts\":[{\"text\":\"" + JsonEscape(sysPrompt) + "\"}]},\"contents\":[{\"role\":\"user\",\"parts\":[" + string.Join(",", parts.ToArray()) + "]}],\"generationConfig\":{\"temperature\":0.35,\"maxOutputTokens\":1400}}";
                }
                else if (provider == "Ollama")
                {
                    url = string.IsNullOrEmpty(customEndpoint) ? "http://localhost:11434/api/chat" : customEndpoint.Trim();
                    string imgField = hasImage ? (",\"images\":[\"" + Convert.ToBase64String(jpegImageBytes) + "\"]") : "";
                    bodyJson = "{\"model\":\"" + JsonEscape(mdl) + "\",\"stream\":false,\"messages\":[{\"role\":\"system\",\"content\":\"" + JsonEscape(sysPrompt) + "\"},{\"role\":\"user\",\"content\":\"" + JsonEscape(fullUserMsg) + "\"" + imgField + "}]}";
                }
                else
                {
                    url = string.IsNullOrEmpty(customEndpoint) ? "https://api.openai.com/v1/chat/completions" : customEndpoint.Trim();
                    if (!string.IsNullOrEmpty(apiKey)) authHeader = "Bearer " + apiKey.Trim();
                    if (hasImage)
                    {
                        string contentArr = "[{\"type\":\"text\",\"text\":\"" + JsonEscape(fullUserMsg) + "\"},{\"type\":\"image_url\",\"image_url\":{\"url\":\"data:image/jpeg;base64," + Convert.ToBase64String(jpegImageBytes) + "\"}}]";
                        bodyJson = "{\"model\":\"" + JsonEscape(mdl) + "\",\"temperature\":0.35,\"messages\":[{\"role\":\"system\",\"content\":\"" + JsonEscape(sysPrompt) + "\"},{\"role\":\"user\",\"content\":" + contentArr + "}]}";
                    }
                    else
                    {
                        bodyJson = "{\"model\":\"" + JsonEscape(mdl) + "\",\"temperature\":0.35,\"messages\":[{\"role\":\"system\",\"content\":\"" + JsonEscape(sysPrompt) + "\"},{\"role\":\"user\",\"content\":\"" + JsonEscape(fullUserMsg) + "\"}]}";
                    }
                }

                HttpWebRequest req = (HttpWebRequest)WebRequest.Create(url);
                req.Method = "POST";
                req.ContentType = "application/json; charset=utf-8";
                req.Timeout = 22000;
                req.ReadWriteTimeout = 22000;
                req.UserAgent = "TrueClose/" + AppInfo.CurrentVersion;
                if (!string.IsNullOrEmpty(authHeader)) req.Headers.Add("Authorization", authHeader);

                byte[] payload = Encoding.UTF8.GetBytes(bodyJson);
                req.ContentLength = payload.Length;
                using (Stream reqStream = req.GetRequestStream()) reqStream.Write(payload, 0, payload.Length);

                string rawResponse;
                using (HttpWebResponse webResp = (HttpWebResponse)req.GetResponse())
                {
                    httpStatus = (int)webResp.StatusCode;
                    using (StreamReader sr = new StreamReader(webResp.GetResponseStream(), Encoding.UTF8))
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
                    respObj.ErrorMessage = "Unerwartete Antwort vom KI-Server (" + mdl + ").";
                    return respObj;
                }

                ParseActionsAndCleanText(extracted, respObj);
                respObj.Success = true;
                respObj.UsedModel = mdl;
                return respObj;
            }
            catch (WebException wex)
            {
                string detail = wex.Message;
                try
                {
                    HttpWebResponse errResp = wex.Response as HttpWebResponse;
                    if (errResp != null)
                    {
                        httpStatus = (int)errResp.StatusCode;
                        using (StreamReader sr = new StreamReader(errResp.GetResponseStream(), Encoding.UTF8))
                        {
                            string errBody = sr.ReadToEnd();
                            string msg = ExtractJsonStringField(errBody, "message", 0);
                            if (!string.IsNullOrEmpty(msg)) detail = msg;
                        }
                    }
                }
                catch { }
                respObj.ErrorMessage = "Verbindungsfehler (" + mdl + "): " + detail;
                return respObj;
            }
            catch (Exception ex)
            {
                respObj.ErrorMessage = "KI-Fehler (" + mdl + "): " + ex.Message;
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
                        string param = m.Groups[2].Success ? ((code == "OPEN_URL") ? SanitizeUrlSpec(m.Groups[2].Value) : SanitizeCommandArg(m.Groups[2].Value)) : "";
                        string key = code + ":" + param;
                        if (seen.Contains(key)) continue;
                        seen.Add(key);

                        bool needsPopup;
                        string lbl = MapActionLabel(code, param, out needsPopup);
                        if (!string.IsNullOrEmpty(lbl))
                            resp.Actions.Add(new AiSuggestedAction { Code = code, Parameter = param, Label = lbl, NeedsConfirmPopup = needsPopup });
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

        private static string MapActionLabel(string code, string param, out bool needsConfirmPopup)
        {
            needsConfirmPopup = false;
            if (code == "OPEN_APP" && param.Length >= 2) { needsConfirmPopup = true; return "▶ App öffnen: " + param; }
            if (code == "OPEN_URL" && param.Length >= 4) { needsConfirmPopup = true; return "🌐 Browser öffnen: " + param; }
            if (code == "DELETE_PATH" && param.Length >= 2) { needsConfirmPopup = true; return "🗑 In Papierkorb: " + param; }
            if (code == "LAUNCH_GAME" && param.Length >= 2) { needsConfirmPopup = true; return "🎮 Spiel starten: " + param; }
            if (code == "INSTALL_APP" && param.Length >= 2) { needsConfirmPopup = true; return "↓ App installieren: " + param; }
            if (code == "UNINSTALL_APP" && param.Length >= 2) { needsConfirmPopup = true; return "🗑 App deinstallieren: " + param; }
            if (code == "WINDOWS_UPDATE") { needsConfirmPopup = true; return "🔄 Windows Update starten"; }
            if (code == "WINGET_UPGRADE_ALL") { needsConfirmPopup = true; return "↑ Alle PC-Apps aktualisieren"; }
            if (code == "OPEN_SETTINGS" && param.Length >= 2) { needsConfirmPopup = true; return "⚙ Öffnen: " + param; }
            if (code == "KILL_APP" && param.Length >= 2) { needsConfirmPopup = true; return "✕ App beenden: " + param; }
            if (code == "CLEAN_BG") return "🧹 Hintergrund-Apps leeren";
            if (code == "RAM_BOOST") return "⚡ RAM-Boost (Speicher trimmen)";
            if (code == "GAMING_TURBO") return "🚀 Gaming-Turbo aktivieren";
            if (code == "POWER_BALANCED") return "🔋 Profil: Ausbalanciert";
            if (code == "ECO_MAX") return "🍃 Maximalen Energiesparmodus (Eco-Max) aktivieren";
            if (code == "ECO_OFF") return "⚡ Energiesparmodus (Eco-Max) beenden";
            if (code == "CLEAN_TEMP") return "🗑 Temp-Dateien löschen";
            if (code == "CLEAN_SHADERS") return "✨ Shader-Cache leeren";
            if (code == "FLUSH_DNS") return "🌐 DNS-Cache zurücksetzen";
            if (code == "CHECK_DRIVERS") return "⚙ Treiber & Updates scannen";
            if (code == "MEDIA_KEY" && param.Length >= 2) return "🎵 Medien / Ton: " + param.ToUpperInvariant();
            return null;
        }
    }


    // --- LOCAL WI-FI MOBILE REMOTE SERVER (OPTIONAL PIN + LIVE SCREEN + TOUCH CONTROL, 0% LOAD WHEN OFF!) ---
    class MobileRemoteServer
    {
        public const int DefaultPort = 57890;
        private TcpListener _listener;
        private Thread _thread;
        private volatile bool _running;
        private volatile bool _requirePin;
        private string _pin = "123456";
        private int _activePort = DefaultPort;
        private int _activeStreams = 0;
        private Func<string, bool, string> _onRemoteCommand;
        private Func<byte[], string, string> _onRemoteVoice;
        private Func<string> _onStatusJson;
        private Action<string, string, double, double> _onRemoteInput;

        public bool IsRunning { get { return _running; } }
        public string Pin { get { return _pin; } }
        public bool RequirePin { get { return _requirePin; } }
        public int ActivePort { get { return _activePort; } }

        private static bool IsTailscaleIpv4(IPAddress ip)
        {
            if (ip == null || ip.AddressFamily != AddressFamily.InterNetwork) return false;
            byte[] b = ip.GetAddressBytes();
            return (b.Length == 4 && b[0] == 100 && b[1] >= 64 && b[1] <= 127);
        }

        public static string GetTailscaleIp()
        {
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (IsTailscaleIpv4(ua.Address)) return ua.Address.ToString();
                    }
                }
            }
            catch { }
            try
            {
                foreach (IPAddress ip in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                    if (IsTailscaleIpv4(ip)) return ip.ToString();
            }
            catch { }
            return "";
        }

        private static bool IsVirtualOrTunnelAdapter(NetworkInterface ni)
        {
            if (ni == null) return true;
            if (ni.NetworkInterfaceType == NetworkInterfaceType.Loopback || ni.NetworkInterfaceType == NetworkInterfaceType.Tunnel) return true;
            string d = ((ni.Description ?? "") + " " + (ni.Name ?? "")).ToLowerInvariant();
            string[] bad = new string[] { "tailscale", "vethernet", "hyper-v", "wsl", "vmware", "virtualbox", "vbox", "docker", "nordlynx", "wireguard", "wintun", "tap-", "zerotier", "hamachi", "bluetooth", "virtual" };
            foreach (string b in bad) if (d.Contains(b)) return true;
            return false;
        }

        public static string GetLocalLanIp()
        {
            string fallback = "";
            try
            {
                foreach (NetworkInterface ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    if (IsVirtualOrTunnelAdapter(ni)) continue;
                    IPInterfaceProperties props = ni.GetIPProperties();
                    bool hasGateway = (props.GatewayAddresses != null && props.GatewayAddresses.Count > 0);
                    foreach (UnicastIPAddressInformation ua in props.UnicastAddresses)
                    {
                        if (ua.Address.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ua.Address) && !IsTailscaleIpv4(ua.Address))
                        {
                            string s = ua.Address.ToString();
                            if (s.StartsWith("169.254.")) continue;
                            if (hasGateway && (s.StartsWith("192.168.") || s.StartsWith("10.") || s.StartsWith("172."))) return s;
                            if (string.IsNullOrEmpty(fallback) && (s.StartsWith("192.168.") || s.StartsWith("10.") || s.StartsWith("172."))) fallback = s;
                        }
                    }
                }
            }
            catch { }
            if (!string.IsNullOrEmpty(fallback)) return fallback;
            try
            {
                foreach (IPAddress ip in Dns.GetHostEntry(Dns.GetHostName()).AddressList)
                {
                    if (ip.AddressFamily == AddressFamily.InterNetwork && !IPAddress.IsLoopback(ip) && !IsTailscaleIpv4(ip))
                    {
                        string s = ip.ToString();
                        if (s.StartsWith("192.168.") || s.StartsWith("10.") || s.StartsWith("172.")) return s;
                    }
                }
            }
            catch { }
            return "127.0.0.1";
        }

        public string GetLanAccessUrl()
        {
            string baseUrl = string.Format("http://{0}:{1}/", GetLocalLanIp(), _activePort);
            return _requirePin ? (baseUrl + "?pin=" + _pin) : baseUrl;
        }

        public string GetTailscaleAccessUrl()
        {
            string tsIp = GetTailscaleIp();
            if (string.IsNullOrEmpty(tsIp)) return "";
            string baseUrl = string.Format("http://{0}:{1}/", tsIp, _activePort);
            return _requirePin ? (baseUrl + "?pin=" + _pin) : baseUrl;
        }

        public string GetAccessUrl()
        {
            string tsIp = GetTailscaleIp();
            string bestIp = !string.IsNullOrEmpty(tsIp) ? tsIp : GetLocalLanIp();
            string baseUrl = string.Format("http://{0}:{1}/", bestIp, _activePort);
            return _requirePin ? (baseUrl + "?pin=" + _pin) : baseUrl;
        }

        public string GetDisplayUrlText()
        {
            string tsIp = GetTailscaleIp();
            string lanIp = GetLocalLanIp();
            string mainUrl = GetAccessUrl();
            if (!string.IsNullOrEmpty(tsIp) && !string.IsNullOrEmpty(lanIp) && lanIp != "127.0.0.1")
                return mainUrl + "  (Heim-WLAN: " + lanIp + ")";
            return mainUrl;
        }

        public void UpdatePinConfig(bool requirePin, string pin)
        {
            _requirePin = requirePin;
            if (!string.IsNullOrEmpty(pin)) _pin = pin.Trim();
        }

        public string Start(bool requirePin, string pin, Func<string, bool, string> onRemoteCommand, Func<byte[], string, string> onRemoteVoice, Func<string> onStatusJson, Action<string, string, double, double> onRemoteInput)
        {
            _requirePin = requirePin;
            _pin = string.IsNullOrEmpty(pin) ? "123456" : pin.Trim();
            _onRemoteCommand = onRemoteCommand;
            _onRemoteVoice = onRemoteVoice;
            _onStatusJson = onStatusJson;
            _onRemoteInput = onRemoteInput;

            if (_running && _listener != null) return null;

            Stop();
            try
            {
                int wMin, cMin;
                ThreadPool.GetMinThreads(out wMin, out cMin);
                if (wMin < 8) ThreadPool.SetMinThreads(8, Math.Max(8, cMin));
            }
            catch { }

            string lastErr = "";

            for (int portOffset = 0; portOffset < 6; portOffset++)
            {
                int tryPort = DefaultPort + portOffset;
                int maxTries = (portOffset == 0) ? 12 : 2;
                for (int attempt = 0; attempt < maxTries; attempt++)
                {
                    TcpListener cand = null;
                    try
                    {
                        cand = new TcpListener(IPAddress.Any, tryPort);
                        // Allow immediate rebind of fixed port 57890 even if prior HTTP Connection:close sockets are in TIME_WAIT!
                        try
                        {
                            cand.Server.ExclusiveAddressUse = false;
                            cand.Server.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
                        }
                        catch { }
                        cand.Start();
                        _listener = cand;
                        _activePort = tryPort;
                        _running = true;
                        _thread = new Thread(AcceptLoop);
                        _thread.IsBackground = true;
                        _thread.Start();
                        return null;
                    }
                    catch (Exception ex)
                    {
                        lastErr = ex.Message;
                        try { if (cand != null) cand.Stop(); } catch { }
                        if (attempt + 1 < maxTries) Thread.Sleep(300);
                    }
                }
            }

            _running = false;
            return "Server-Start fehlgeschlagen (Port " + DefaultPort + "): " + lastErr;
        }

        public void Stop()
        {
            _running = false;
            TcpListener old = _listener;
            _listener = null;
            if (old != null)
            {
                try { old.Stop(); } catch { }
                try { if (old.Server != null) old.Server.Close(); } catch { }
            }
            try
            {
                if (_thread != null && _thread.IsAlive && Thread.CurrentThread != _thread)
                    _thread.Join(350);
            }
            catch { }
        }

        private void AcceptLoop()
        {
            while (_running)
            {
                TcpListener cur = _listener;
                if (cur == null) break;
                try
                {
                    TcpClient client = cur.AcceptTcpClient();
                    client.NoDelay = true;
                    ThreadPool.QueueUserWorkItem(delegate(object st) { HandleClient(client); });
                }
                catch { if (!_running) break; Thread.Sleep(50); }
            }
        }

        private static Dictionary<string, string> ParseQuery(string qs)
        {
            Dictionary<string, string> map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(qs)) return map;
            foreach (string part in qs.Split('&'))
            {
                int eq = part.IndexOf('=');
                if (eq > 0)
                {
                    string k = Uri.UnescapeDataString(part.Substring(0, eq).Replace("+", " "));
                    string v = Uri.UnescapeDataString(part.Substring(eq + 1).Replace("+", " "));
                    map[k] = v;
                }
            }
            return map;
        }

        private static int FindHeaderEnd(byte[] buf, int len)
        {
            for (int i = 0; i <= len - 4; i++)
                if (buf[i] == 13 && buf[i + 1] == 10 && buf[i + 2] == 13 && buf[i + 3] == 10) return i;
            return -1;
        }

        private void StreamMjpegPushLoop(NetworkStream ns, string qMode)
        {
            int maxW = 1920; long jpgQ = 80L; int targetMs = 33;
            if (string.Equals(qMode, "uhd", StringComparison.OrdinalIgnoreCase)) { maxW = 2560; jpgQ = 86L; targetMs = 42; }
            else if (string.Equals(qMode, "turbo", StringComparison.OrdinalIgnoreCase)) { maxW = 1280; jpgQ = 68L; targetMs = 28; }

            Interlocked.Increment(ref _activeStreams);
            ThreadPriority oldPrio = Thread.CurrentThread.Priority;
            try
            {
                try { Thread.CurrentThread.Priority = ThreadPriority.AboveNormal; } catch { }
                byte[] initHdr = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: multipart/x-mixed-replace; boundary=tcframe\r\n" +
                    "Cache-Control: no-store, no-cache, must-revalidate\r\n" +
                    "Pragma: no-cache\r\n" +
                    "Connection: close\r\n\r\n"
                );
                ns.Write(initHdr, 0, initHdr.Length);
                ns.Flush();

                Stopwatch sw = new Stopwatch();
                byte[] crlf = new byte[] { 13, 10 };
                while (_running)
                {
                    sw.Restart();
                    byte[] jpg = NativeMethods.CaptureScreenJpegStreamFrame(maxW, jpgQ);
                    if (jpg != null && jpg.Length > 200)
                    {
                        byte[] partHdr = Encoding.ASCII.GetBytes(string.Format("--tcframe\r\nContent-Type: image/jpeg\r\nContent-Length: {0}\r\n\r\n", jpg.Length));
                        try
                        {
                            ns.Write(partHdr, 0, partHdr.Length);
                            ns.Write(jpg, 0, jpg.Length);
                            ns.Write(crlf, 0, 2);
                            ns.Flush();
                        }
                        catch { break; }
                    }
                    int remain = targetMs - (int)sw.ElapsedMilliseconds;
                    if (remain > 2) Thread.Sleep(remain);
                }
            }
            catch { }
            finally
            {
                try { Thread.CurrentThread.Priority = oldPrio; } catch { }
                if (Interlocked.Decrement(ref _activeStreams) <= 0)
                {
                    _activeStreams = 0;
                    NativeMethods.ReleaseStreamCaptureBuffers();
                }
            }
        }

        private void StreamLivePcAudioLoop(NetworkStream ns)
        {
            string ff = ClipRecorderEngine.FindFfmpegPath();
            if (string.IsNullOrEmpty(ff) || !File.Exists(ff))
            {
                WriteHttpBytes(ns, "503 Service Unavailable", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("FFmpeg nicht installiert"));
                return;
            }

            WasapiLoopbackPipe pipe = new WasapiLoopbackPipe(false);
            if (!pipe.Start())
            {
                pipe.Dispose();
                WriteHttpBytes(ns, "500 Internal Server Error", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("WASAPI Audio Start fehlgeschlagen"));
                return;
            }

            Process pr = null;
            try
            {
                string args = string.Format(
                    "-hide_banner -loglevel error -f f32le -ar {0} -ac {1} -i \"\\\\.\\pipe\\{2}\" -c:a libmp3lame -b:a 128k -ar 44100 -ac 2 -flush_packets 1 -f mp3 pipe:1",
                    pipe.SampleRate, pipe.Channels, pipe.PipeName
                );
                ProcessStartInfo psi = new ProcessStartInfo(ff, args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                psi.RedirectStandardError = true;
                pr = Process.Start(psi);
                try { pr.BeginErrorReadLine(); } catch { }

                byte[] hdr = Encoding.ASCII.GetBytes(
                    "HTTP/1.1 200 OK\r\n" +
                    "Content-Type: audio/mpeg\r\n" +
                    "Cache-Control: no-store, no-cache\r\n" +
                    "Connection: close\r\n\r\n"
                );
                ns.Write(hdr, 0, hdr.Length);
                ns.Flush();

                Stream stdout = pr.StandardOutput.BaseStream;
                byte[] buf = new byte[4096];
                while (_running && !pr.HasExited)
                {
                    int n = stdout.Read(buf, 0, buf.Length);
                    if (n <= 0) break;
                    ns.Write(buf, 0, n);
                    ns.Flush();
                }
            }
            catch { }
            finally
            {
                try { pipe.RequestStop(); } catch { }
                if (pr != null)
                {
                    try { if (!pr.HasExited) pr.Kill(); } catch { }
                    try { pr.Dispose(); } catch { }
                }
                try { pipe.Dispose(); } catch { }
            }
        }

        private void HandleClient(TcpClient client)
        {
            try
            {
                using (client)
                {
                    client.ReceiveTimeout = 6000;
                    client.SendTimeout = 8000;
                    using (NetworkStream ns = client.GetStream())
                    {
                        // Clean single-request handler (Connection: close) — never blocks ThreadPool sockets!
                        byte[] hdrBuf = new byte[16384];
                        int totalRead = 0;
                        int hdrEnd = -1;
                        while (totalRead < hdrBuf.Length)
                        {
                            int r = ns.Read(hdrBuf, totalRead, hdrBuf.Length - totalRead);
                            if (r <= 0) break;
                            totalRead += r;
                            hdrEnd = FindHeaderEnd(hdrBuf, totalRead);
                            if (hdrEnd >= 0) break;
                        }
                        if (hdrEnd < 0) return;

                        string hdrText = Encoding.ASCII.GetString(hdrBuf, 0, hdrEnd);
                        string[] hdrLines = hdrText.Split(new string[] { "\r\n" }, StringSplitOptions.None);
                        if (hdrLines.Length == 0) return;
                        string[] parts = hdrLines[0].Split(' ');
                        if (parts.Length < 2) return;
                        string method = parts[0].ToUpperInvariant();
                        string rawTarget = parts[1];

                        int contentLen = 0;
                        string contentType = "";
                        for (int hi = 1; hi < hdrLines.Length; hi++)
                        {
                            int col = hdrLines[hi].IndexOf(':');
                            if (col <= 0) continue;
                            string hk = hdrLines[hi].Substring(0, col).Trim();
                            string hv = hdrLines[hi].Substring(col + 1).Trim();
                            if (hk.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) int.TryParse(hv, out contentLen);
                            else if (hk.Equals("Content-Type", StringComparison.OrdinalIgnoreCase)) contentType = hv;
                        }

                        string path = rawTarget;
                        string query = "";
                        int qIdx = rawTarget.IndexOf('?');
                        if (qIdx >= 0) { path = rawTarget.Substring(0, qIdx); query = rawTarget.Substring(qIdx + 1); }
                        Dictionary<string, string> qMap = ParseQuery(query);

                        string reqPin; qMap.TryGetValue("pin", out reqPin);
                        bool pinOk = !_requirePin || string.Equals(reqPin ?? "", _pin, StringComparison.Ordinal);

                        if (path == "/manifest.json")
                        {
                            string startUrl = _requirePin ? ("/?pin=" + Uri.EscapeDataString(_pin)) : "/";
                            string man = "{\r\n" +
                                "  \"name\": \"TrueClose\",\r\n" +
                                "  \"short_name\": \"TrueClose\",\r\n" +
                                "  \"description\": \"TrueClose PC-Steuerung & Sprach-KI\",\r\n" +
                                "  \"start_url\": \"" + startUrl + "\",\r\n" +
                                "  \"scope\": \"/\",\r\n" +
                                "  \"display\": \"standalone\",\r\n" +
                                "  \"background_color\": \"#0b0e14\",\r\n" +
                                "  \"theme_color\": \"#0ea5e9\",\r\n" +
                                "  \"icons\": [\r\n" +
                                "    { \"src\": \"/icon-192.png\", \"sizes\": \"192x192\", \"type\": \"image/png\", \"purpose\": \"any maskable\" },\r\n" +
                                "    { \"src\": \"/icon-512.png\", \"sizes\": \"512x512\", \"type\": \"image/png\", \"purpose\": \"any maskable\" }\r\n" +
                                "  ]\r\n" +
                                "}";
                            WriteHttpBytes(ns, "200 OK", "application/manifest+json; charset=utf-8", Encoding.UTF8.GetBytes(man));
                            return;
                        }

                        if (path == "/sw.js")
                        {
                            string sw = "self.addEventListener('install',function(e){self.skipWaiting();});" +
                                        "self.addEventListener('activate',function(e){e.waitUntil(self.clients.claim());});" +
                                        "self.addEventListener('fetch',function(e){e.respondWith(fetch(e.request));});";
                            WriteHttpBytes(ns, "200 OK", "application/javascript; charset=utf-8", Encoding.UTF8.GetBytes(sw));
                            return;
                        }

                        if (path == "/icon-192.png")
                        {
                            WriteHttpBytes(ns, "200 OK", "image/png", Theme.GetPwaIconPngBytes(192));
                            return;
                        }

                        if (path == "/icon-512.png")
                        {
                            WriteHttpBytes(ns, "200 OK", "image/png", Theme.GetPwaIconPngBytes(512));
                            return;
                        }

                        if (path == "/" || path == "/index.html")
                        {
                            WriteHttpBytes(ns, "200 OK", "text/html; charset=utf-8", Encoding.UTF8.GetBytes(BuildMobileHtml(_requirePin, pinOk ? _pin : "")));
                            return;
                        }

                        if (!pinOk)
                        {
                            WriteHttpBytes(ns, "403 Forbidden", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":false,\"reply\":\"Falscher PIN! Bitte prüfe den PIN in TrueClose.\"}"));
                            return;
                        }

                        if (path == "/api/status")
                        {
                            string json = (_onStatusJson != null) ? _onStatusJson() : "{\"ok\":true}";
                            WriteHttpBytes(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                            return;
                        }

                        if (path == "/api/audio.mp3")
                        {
                            StreamLivePcAudioLoop(ns);
                            return;
                        }

                        if (path == "/api/stream.mjpg")
                        {
                            string qMode; qMap.TryGetValue("q", out qMode);
                            StreamMjpegPushLoop(ns, qMode ?? "fhd");
                            return;
                        }

                        if (path == "/api/screen.jpg")
                        {
                            string qMode; qMap.TryGetValue("q", out qMode);
                            int maxW = 1920; long jpgQ = 80L;
                            if (string.Equals(qMode, "uhd", StringComparison.OrdinalIgnoreCase)) { maxW = 2560; jpgQ = 86L; }
                            else if (string.Equals(qMode, "turbo", StringComparison.OrdinalIgnoreCase)) { maxW = 1280; jpgQ = 68L; }
                            byte[] jpg = NativeMethods.CaptureScreenJpegStreamFrame(maxW, jpgQ);
                            if (jpg != null && jpg.Length > 200)
                                WriteHttpBytes(ns, "200 OK", "image/jpeg", jpg);
                            else
                                WriteHttpBytes(ns, "204 No Content", "text/plain", new byte[0]);
                            return;
                        }

                        if (path == "/api/input")
                        {
                            string act; qMap.TryGetValue("act", out act);
                            string val; qMap.TryGetValue("val", out val);
                            string sx; qMap.TryGetValue("x", out sx);
                            string sy; qMap.TryGetValue("y", out sy);
                            double nx = 0.5; double ny = 0.5;
                            double.TryParse(sx ?? "0.5", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out nx);
                            double.TryParse(sy ?? "0.5", System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out ny);
                            if (_onRemoteInput != null) _onRemoteInput(act ?? "", val ?? "", nx, ny);
                            WriteHttpBytes(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":true}"));
                            return;
                        }

                        if (path == "/api/voice" && method == "POST")
                        {
                            if (contentLen <= 0 || contentLen > 4500000)
                            {
                                WriteHttpBytes(ns, "400 Bad Request", "application/json; charset=utf-8", Encoding.UTF8.GetBytes("{\"ok\":false,\"reply\":\"Sprachaufnahme leer oder zu groß (max 4 MB).\"}"));
                                return;
                            }
                            byte[] body = new byte[contentLen];
                            int bodyStart = hdrEnd + 4;
                            int already = Math.Min(contentLen, Math.Max(0, totalRead - bodyStart));
                            if (already > 0) Buffer.BlockCopy(hdrBuf, bodyStart, body, 0, already);
                            int got = already;
                            while (got < contentLen)
                            {
                                int r = ns.Read(body, got, contentLen - got);
                                if (r <= 0) break;
                                got += r;
                            }
                            string mime = contentType;
                            string qMime;
                            if (qMap.TryGetValue("mime", out qMime) && !string.IsNullOrEmpty(qMime)) mime = qMime;
                            string json = (_onRemoteVoice != null) ? _onRemoteVoice(body, mime) : "{\"ok\":false,\"reply\":\"Sprach-KI nicht bereit.\"}";
                            WriteHttpBytes(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                            return;
                        }

                        if (path == "/api/cmd")
                        {
                            string cmdText; qMap.TryGetValue("q", out cmdText);
                            string confVal; qMap.TryGetValue("confirm", out confVal);
                            bool confirmed = (confVal == "1" || string.Equals(confVal, "true", StringComparison.OrdinalIgnoreCase));
                            string json = (_onRemoteCommand != null) ? _onRemoteCommand(cmdText ?? "", confirmed) : "{\"ok\":false,\"reply\":\"Nicht bereit\"}";
                            WriteHttpBytes(ns, "200 OK", "application/json; charset=utf-8", Encoding.UTF8.GetBytes(json));
                            return;
                        }

                        WriteHttpBytes(ns, "404 Not Found", "text/plain; charset=utf-8", Encoding.UTF8.GetBytes("Not found"));
                    }
                }
            }
            catch { }
        }

        private static void WriteHttpBytes(NetworkStream ns, string status, string contentType, byte[] data)
        {
            if (data == null) data = new byte[0];
            string hdr = string.Format("HTTP/1.1 {0}\r\nContent-Type: {1}\r\nContent-Length: {2}\r\nCache-Control: no-store\r\nConnection: close\r\n\r\n", status, contentType, data.Length);
            byte[] hb = Encoding.ASCII.GetBytes(hdr);
            ns.Write(hb, 0, hb.Length);
            if (data.Length > 0) ns.Write(data, 0, data.Length);
            ns.Flush();
        }

        private static string BuildMobileHtml(bool needPin, string prefillPin)
        {
            StringBuilder sb = new StringBuilder();
            sb.AppendLine("<!DOCTYPE html><html lang=\"de\"><head><meta charset=\"utf-8\">");
            sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width,initial-scale=1,maximum-scale=1,user-scalable=no\">");
            sb.AppendLine("<meta name=\"theme-color\" content=\"#0ea5e9\">");
            sb.AppendLine("<meta name=\"apple-mobile-web-app-capable\" content=\"yes\">");
            sb.AppendLine("<link rel=\"manifest\" href=\"/manifest.json\">");
            sb.AppendLine("<link rel=\"icon\" href=\"/icon-192.png\">");
            sb.AppendLine("<title>TrueClose</title><style>");
            sb.AppendLine("body{margin:0;background:#0b0e14;color:#f3f6fb;font-family:-apple-system,Segoe UI,Roboto,sans-serif;padding:12px;-webkit-user-select:none;user-select:none;}");
            sb.AppendLine(".card{background:#141a25;border:1px solid #232d40;border-radius:14px;padding:12px;margin-bottom:10px;}");
            sb.AppendLine("h1{margin:0 0 3px 0;font-size:19px;color:#0ea5e9;} .sub{font-size:12px;color:#94a3b8;margin-bottom:8px;}");
            sb.AppendLine("input[type=text],input[type=password]{width:100%;box-sizing:border-box;background:#0e121a;color:#fff;border:1px solid #334155;border-radius:10px;padding:11px;font-size:15px;margin-bottom:8px;}");
            sb.AppendLine("button{border:0;border-radius:10px;padding:10px 10px;font-size:13px;font-weight:700;color:#fff;cursor:pointer;}");
            sb.AppendLine(".btn-main{flex:1;background:#8b5cf6;font-size:15px;padding:12px;} .btn-mic{background:#dc2626;font-size:15px;padding:12px 16px;} .btn-mic.idle{background:#1e293b;border:1px solid #38bdf8;}");
            sb.AppendLine(".btn-ok{background:#10b981;width:100%;margin-top:8px;} .btn-live{flex:1;background:#0284c7;font-size:14px;padding:12px;}");
            sb.AppendLine(".btn-fs{background:#7c3aed;font-size:14px;padding:12px 14px;} .btn-aud{background:#1e293b;border:1px solid #334155;font-size:14px;padding:12px 12px;} .btn-aud.on{background:#10b981;border-color:#34d399;}");
            sb.AppendLine(".grid{display:grid;grid-template-columns:1fr 1fr;gap:7px;} .grid4{display:grid;grid-template-columns:repeat(4,1fr);gap:6px;margin-top:8px;}");
            sb.AppendLine(".qbtn{background:#1e293b;border:1px solid #334155;} .qbtn.act{background:#0ea5e9;border-color:#38bdf8;} .qbtn.on{background:#10b981;border-color:#34d399;}");
            sb.AppendLine(".savedWrap{display:flex;flex-wrap:wrap;gap:6px;margin-top:8px;} .chip{background:#172554;border:1px solid #2563eb;border-radius:9px;padding:7px 10px;font-size:12px;display:inline-flex;align-items:center;gap:6px;}");
            sb.AppendLine(".log{background:#0e121a;border-radius:10px;padding:10px;font-size:13px;white-space:pre-wrap;min-height:54px;color:#e2e8f0;}");
            sb.AppendLine(".stat{font-size:13px;color:#38bdf8;font-weight:600;}");
            sb.AppendLine(".row{display:flex;gap:6px;margin-top:6px;align-items:center;} .row input{margin:0;flex:1;padding:9px;font-size:14px;}");
            sb.AppendLine("#scrWrap{display:none;margin-top:8px;position:relative;}");
            sb.AppendLine("#scrStage{position:relative;width:100%;background:#000;border-radius:10px;overflow:hidden;border:1px solid #334155;touch-action:none;min-height:170px;display:flex;align-items:center;justify-content:center;}");
            sb.AppendLine("#scrCv{width:100%;height:auto;display:block;pointer-events:none;}");
            sb.AppendLine("#scrWrap.fs{position:fixed;inset:0;z-index:9999;margin:0;background:#000;display:flex!important;flex-direction:column;}");
            sb.AppendLine("#scrWrap.fs #scrStage{flex:1;border:0;border-radius:0;overflow:hidden;}");
            sb.AppendLine("#scrWrap.fs #scrCv{width:100%;height:100%;object-fit:contain;}");
            sb.AppendLine("#fsBar{display:none;position:fixed;bottom:10px;left:50%;transform:translateX(-50%);z-index:10001;background:rgba(15,23,42,0.88);backdrop-filter:blur(8px);border:1px solid #334155;border-radius:14px;padding:6px;gap:5px;flex-wrap:wrap;justify-content:center;max-width:96vw;}");
            sb.AppendLine("#scrWrap.fs #fsBar{display:flex;} #scrWrap.fs #inlineCtrl{display:none;}");
            sb.AppendLine("#fsKb{display:none;position:fixed;top:12px;left:50%;transform:translateX(-50%);z-index:10002;background:rgba(15,23,42,0.94);border:1px solid #38bdf8;border-radius:12px;padding:8px;width:90vw;max-width:460px;}");
            sb.AppendLine(".ripple{position:absolute;width:26px;height:26px;border:2px solid #38bdf8;border-radius:50%;transform:translate(-50%,-50%) scale(0.4);pointer-events:none;animation:rip 0.35s ease-out forwards;}");
            sb.AppendLine("@keyframes rip{to{transform:translate(-50%,-50%) scale(1.6);opacity:0;}}");
            sb.AppendLine("</style></head><body>");

            sb.AppendLine("<audio id=\"pcAudio\" preload=\"none\" playsinline style=\"display:none\"></audio>");
            sb.AppendLine("<div class=\"card\"><h1>TrueClose Handy-Remote</h1><div class=\"sub\">Sprach-KI, Full-HD/1440p Live-Stream (inkl. Mauszeiger) & Live-Audio</div><div id=\"st\" class=\"stat\">Verbinde...</div></div>");

            sb.AppendLine("<div class=\"card\">");
            sb.AppendLine("<div class=\"row\" style=\"margin-top:0\"><button id=\"btnLive\" class=\"btn-live\" onclick=\"toggleScreen(false)\">📺 Live-Bild</button><button class=\"btn-fs\" onclick=\"toggleScreen(true)\">⛶ Vollbild</button><button id=\"btnAudTop\" class=\"btn-aud\" onclick=\"toggleAudio()\">🔇 Ton</button></div>");
            sb.AppendLine("<div id=\"scrWrap\">");
            sb.AppendLine("<div id=\"scrStage\"><canvas id=\"scrCv\" width=\"1920\" height=\"1080\"></canvas></div>");
            sb.AppendLine("<div id=\"inlineCtrl\">");
            sb.AppendLine("<div class=\"grid4\">");
            sb.AppendLine("<button id=\"mPad\" class=\"qbtn act\" onclick=\"setMode('pad')\">🖱 Touchpad</button>");
            sb.AppendLine("<button id=\"mClick\" class=\"qbtn\" onclick=\"setMode('click')\">👆 Direkt</button>");
            sb.AppendLine("<button id=\"mDbl\" class=\"qbtn\" onclick=\"setMode('dblclick')\">👆×2</button>");
            sb.AppendLine("<button id=\"mRight\" class=\"qbtn\" onclick=\"setMode('rclick')\">🖱 Rechts</button>");
            sb.AppendLine("<button id=\"mDrag\" class=\"qbtn\" onclick=\"setMode('drag')\">✋ Ziehen</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"sendScroll(260)\">⬆ Scroll</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"sendScroll(-260)\">⬇ Scroll</button>");
            sb.AppendLine("<button id=\"btnQual\" class=\"qbtn\" onclick=\"cycleQual()\">✨ Full HD</button>");
            sb.AppendLine("</div>");
            sb.AppendLine("<div class=\"row\"><input id=\"typeTxt\" type=\"text\" placeholder=\"Text direkt am PC tippen...\"><button class=\"qbtn\" style=\"background:#10b981\" onclick=\"sendText('typeTxt')\">OK</button><button class=\"qbtn\" onclick=\"sendKey('ENTER')\">↵</button><button class=\"qbtn\" onclick=\"sendKey('WIN')\">⊞</button></div>");
            sb.AppendLine("</div>");
            sb.AppendLine("<div id=\"fsKb\"><div class=\"row\" style=\"margin:0\"><input id=\"fsTxt\" type=\"text\" placeholder=\"Text am PC tippen...\"><button class=\"qbtn\" style=\"background:#10b981\" onclick=\"sendText('fsTxt')\">OK</button><button class=\"qbtn\" onclick=\"sendKey('ENTER')\">↵</button><button class=\"qbtn\" onclick=\"sendKey('BACKSPACE')\">⌫</button><button class=\"qbtn\" onclick=\"toggleFsKb()\">✕</button></div></div>");
            sb.AppendLine("<div id=\"fsBar\">");
            sb.AppendLine("<button id=\"fmPad\" class=\"qbtn act\" onclick=\"setMode('pad')\">🖱Pad</button>");
            sb.AppendLine("<button id=\"fmClick\" class=\"qbtn\" onclick=\"setMode('click')\">👆</button>");
            sb.AppendLine("<button id=\"fmDbl\" class=\"qbtn\" onclick=\"setMode('dblclick')\">×2</button>");
            sb.AppendLine("<button id=\"fmRight\" class=\"qbtn\" onclick=\"setMode('rclick')\">R</button>");
            sb.AppendLine("<button id=\"fmDrag\" class=\"qbtn\" onclick=\"setMode('drag')\">✋</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"sendScroll(260)\">⬆</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"sendScroll(-260)\">⬇</button>");
            sb.AppendLine("<button id=\"fBtnAud\" class=\"qbtn\" onclick=\"toggleAudio()\">🔇</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"toggleFsKb()\">⌨</button>");
            sb.AppendLine("<button id=\"fBtnQual\" class=\"qbtn\" onclick=\"cycleQual()\">FHD</button>");
            sb.AppendLine("<button class=\"qbtn\" style=\"background:#dc2626\" onclick=\"exitFs()\">✕</button>");
            sb.AppendLine("</div></div></div>");

            sb.AppendLine("<div class=\"card\">");
            if (needPin)
                sb.AppendLine("<input id=\"pin\" type=\"password\" placeholder=\"6-stelliger PIN\" value=\"" + prefillPin + "\">");
            else
                sb.AppendLine("<input id=\"pin\" type=\"hidden\" value=\"\">");
            sb.AppendLine("<input id=\"q\" type=\"text\" placeholder=\"z.B. Öffne Steam und starte Delta Force / Brave YouTube\">");
            sb.AppendLine("<div class=\"row\"><button id=\"btnMic\" class=\"btn-mic idle\" onclick=\"startVoice()\">🎤 Reinreden</button><button class=\"btn-main\" onclick=\"sendCmd(false)\">✦ Senden</button></div>");
            sb.AppendLine("<div id=\"savedBox\" class=\"savedWrap\"></div></div>");

            sb.AppendLine("<div class=\"card\"><div class=\"grid\">");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"quick('Mach Gaming-Turbo')\">⚡ Gaming-Turbo</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"quick('Hintergrund leeren')\">🧹 Hintergrund</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"quick('Öffne Steam')\">▶ Steam</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"quick('Öffne Brave und öffne YouTube')\">🌐 Brave+YT</button>");
            sb.AppendLine("<button class=\"qbtn\" style=\"background:#14532d;border-color:#22c55e\" onclick=\"quick('Maximaler Energiesparmodus')\">🍃 Max. Eco AN</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"quick('Eco Modus aus')\">⚡ Eco AUS</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"quick('Öffne Discord')\">💬 Discord</button>");
            sb.AppendLine("<button class=\"qbtn\" onclick=\"quick('Windows updaten')\">🔄 Win-Update</button>");
            sb.AppendLine("</div></div>");

            sb.AppendLine("<div class=\"card\"><div id=\"out\" class=\"log\">Bereit! Im 🖱 Touchpad-Modus bewegt dein Finger den PC-Mauszeiger butterweich, kurzes Tippen klickt. Live-Bild läuft jetzt im schnellen Full-HD/1440p Push-Stream!</div><div id=\"conf\"></div></div>");

            sb.AppendLine("<script>var lastQ='',liveOn=false,isFs=false,audOn=false,qualMode='fhd',tapMode='pad',mRec=null,mChunks=[];");
            sb.AppendLine("var cv=document.getElementById('scrCv'),ctx=cv.getContext('2d'),fetching=false,decoding=false,streamCtrl=null;");
            sb.AppendLine("var fpsCnt=0,liveFps=0,lastFpsT=Date.now(),baseStatus='Verbinde...';");
            sb.AppendLine("var ptrDown=false,ptrMoved=false,lastX=0,lastY=0,accDx=0,accDy=0,lastSendT=0,lastTapT=0,lastTapX=0,lastTapY=0,tapTimer=null;");
            sb.AppendLine("function pinQ(){var p=document.getElementById('pin').value;return p?('pin='+encodeURIComponent(p)+'&'):'';}");
            sb.AppendLine("function renderSt(){document.getElementById('st').textContent=liveOn?(baseStatus+'  •  Stream '+liveFps+' FPS ('+qualMode.toUpperCase()+')'):baseStatus;}");
            sb.AppendLine("function getSaved(){try{return JSON.parse(localStorage.getItem('tc_saved_cmds')||'[]');}catch(e){return [];}}");
            sb.AppendLine("function saveCmd(txt){if(!txt||txt.length<3)return;var arr=getSaved().filter(x=>x.toLowerCase()!==txt.toLowerCase());arr.unshift(txt);if(arr.length>8)arr=arr.slice(0,8);try{localStorage.setItem('tc_saved_cmds',JSON.stringify(arr));}catch(e){}renderSaved();}");
            sb.AppendLine("function delSaved(i){var arr=getSaved();arr.splice(i,1);try{localStorage.setItem('tc_saved_cmds',JSON.stringify(arr));}catch(e){}renderSaved();}");
            sb.AppendLine("function renderSaved(){var box=document.getElementById('savedBox');var arr=getSaved();box.innerHTML='';arr.forEach(function(t,i){var el=document.createElement('span');el.className='chip';var b=document.createElement('span');b.textContent='★ '+t;b.onclick=function(){quick(t);};var x=document.createElement('span');x.textContent='×';x.style.opacity='0.65';x.onclick=function(e){e.stopPropagation();delSaved(i);};el.appendChild(b);el.appendChild(x);box.appendChild(el);});}");
            sb.AppendLine("function setMode(m){tapMode=m;['mPad','mClick','mDbl','mRight','mDrag','fmPad','fmClick','fmDbl','fmRight','fmDrag'].forEach(id=>{var el=document.getElementById(id);if(el)el.classList.remove('act');});var map={pad:['mPad','fmPad'],click:['mClick','fmClick'],dblclick:['mDbl','fmDbl'],rclick:['mRight','fmRight'],drag:['mDrag','fmDrag']};(map[m]||[]).forEach(id=>{var el=document.getElementById(id);if(el)el.classList.add('act');});}");
            sb.AppendLine("function bumpFps(){fpsCnt++;var now=Date.now();if(now-lastFpsT>=1000){liveFps=Math.round(fpsCnt*1000/(now-lastFpsT));fpsCnt=0;lastFpsT=now;renderSt();}}");
            sb.AppendLine("function drawBlob(blob){decoding=true;if(window.createImageBitmap){createImageBitmap(blob).then(function(bmp){if(cv.width!==bmp.width||cv.height!==bmp.height){cv.width=bmp.width;cv.height=bmp.height;}ctx.drawImage(bmp,0,0);bmp.close();decoding=false;bumpFps();}).catch(function(){decoding=false;});}else{var u=URL.createObjectURL(blob);var im=new Image();im.onload=function(){if(cv.width!==im.width||cv.height!==im.height){cv.width=im.width;cv.height=im.height;}ctx.drawImage(im,0,0);URL.revokeObjectURL(u);decoding=false;bumpFps();};im.onerror=function(){URL.revokeObjectURL(u);decoding=false;};im.src=u;}}");
            sb.AppendLine("function findHdrEnd(a){for(var i=0;i<=a.length-4;i++)if(a[i]===13&&a[i+1]===10&&a[i+2]===13&&a[i+3]===10)return i;return -1;}");
            sb.AppendLine("function concatU8(a,b){if(!a||a.length===0)return b;var c=new Uint8Array(a.length+b.length);c.set(a,0);c.set(b,a.length);return c;}");
            sb.AppendLine("function stopStream(){if(streamCtrl){try{streamCtrl.abort();}catch(e){}streamCtrl=null;}liveFps=0;fpsCnt=0;renderSt();}");
            sb.AppendLine("function frameLoopFallback(){if(!liveOn||fetching)return;fetching=true;var t0=Date.now();fetch('/api/screen.jpg?'+pinQ()+'q='+qualMode+'&t='+t0).then(function(r){if(r.status===200)return r.blob();return null;}).then(function(b){fetching=false;if(b&&b.size>200&&!decoding)drawBlob(b);if(liveOn){var dt=Date.now()-t0;setTimeout(frameLoopFallback,Math.max(8,33-dt));}}).catch(function(){fetching=false;if(liveOn)setTimeout(frameLoopFallback,250);});}");
            sb.AppendLine("function startStream(){stopStream();if(!liveOn)return;if(!window.ReadableStream||!window.AbortController||!window.TextDecoder){frameLoopFallback();return;}streamCtrl=new AbortController();var ctrl=streamCtrl;var td=new TextDecoder('utf-8');fetch('/api/stream.mjpg?'+pinQ()+'q='+qualMode+'&t='+Date.now(),{signal:ctrl.signal}).then(function(r){if(!r.ok||!r.body)throw new Error('no stream');var reader=r.body.getReader();var buf=new Uint8Array(0);function pump(){return reader.read().then(function(res){if(res.done||!liveOn||ctrl.signal.aborted){if(liveOn&&!ctrl.signal.aborted)setTimeout(startStream,350);return;}buf=concatU8(buf,res.value);if(buf.length>4500000)buf=new Uint8Array(0);while(true){var he=findHdrEnd(buf);if(he<0)break;var hs=td.decode(buf.subarray(0,he));var m=/Content-Length:\\s*(\\d+)/i.exec(hs);if(!m){buf=buf.subarray(he+4);continue;}var fl=parseInt(m[1],10);var bs=he+4;if(buf.length<bs+fl)break;var fb=buf.slice(bs,bs+fl);var np=bs+fl;if(buf.length>=np+2&&buf[np]===13&&buf[np+1]===10)np+=2;buf=buf.subarray(np);if(!decoding&&fl>200)drawBlob(new Blob([fb],{type:'image/jpeg'}));}return pump();});}return pump();}).catch(function(){if(liveOn&&!ctrl.signal.aborted)setTimeout(startStream,450);});}");
            sb.AppendLine("function toggleScreen(wantFs){if(wantFs){if(!liveOn){liveOn=true;document.getElementById('scrWrap').style.display='block';document.getElementById('btnLive').textContent='■ Stopp';startStream();}enterFs();return;}liveOn=!liveOn;document.getElementById('scrWrap').style.display=liveOn?'block':'none';document.getElementById('btnLive').textContent=liveOn?'■ Stopp':'📺 Live-Bild';if(liveOn)startStream();else{exitFs();stopStream();}}");
            sb.AppendLine("function enterFs(){isFs=true;var w=document.getElementById('scrWrap');w.classList.add('fs');try{if(w.requestFullscreen)w.requestFullscreen().catch(()=>{});}catch(e){}}");
            sb.AppendLine("function exitFs(){isFs=false;document.getElementById('scrWrap').classList.remove('fs');document.getElementById('fsKb').style.display='none';try{if(document.fullscreenElement)document.exitFullscreen().catch(()=>{});}catch(e){}}");
            sb.AppendLine("function toggleFsKb(){var kb=document.getElementById('fsKb');var show=(kb.style.display!=='block');kb.style.display=show?'block':'none';if(show)document.getElementById('fsTxt').focus();}");
            sb.AppendLine("function cycleQual(){qualMode=(qualMode==='fhd')?'uhd':((qualMode==='uhd')?'turbo':'fhd');var lbl=(qualMode==='fhd')?'✨ Full HD':((qualMode==='uhd')?'💎 1440p':'⚡ Turbo');var flbl=(qualMode==='fhd')?'FHD':((qualMode==='uhd')?'1440':'⚡');document.getElementById('btnQual').textContent=lbl;document.getElementById('fBtnQual').textContent=flbl;if(liveOn)startStream();}");
            sb.AppendLine("function toggleAudio(){var a=document.getElementById('pcAudio');audOn=!audOn;var b1=document.getElementById('btnAudTop'),b2=document.getElementById('fBtnAud');if(audOn){a.src='/api/audio.mp3?'+pinQ()+'t='+Date.now();a.play().catch(()=>{});b1.textContent='🔊 Ton AN';b1.classList.add('on');b2.textContent='🔊';b2.classList.add('on');}else{a.pause();a.removeAttribute('src');a.load();b1.textContent='🔇 Ton';b1.classList.remove('on');b2.textContent='🔇';b2.classList.remove('on');}}");
            sb.AppendLine("function mapPoint(ev){var st=document.getElementById('scrStage');var r=st.getBoundingClientRect();var cw=r.width,ch=r.height;var nw=cv.width||16,nh=cv.height||9;var scale=Math.min(cw/nw,ch/nh);var rw=nw*scale,rh=nh*scale;var ox=(cw-rw)/2,oy=(ch-rh)/2;var cx=ev.clientX,cy=ev.clientY;var nx=(cx-r.left-ox)/rw;var ny=(cy-r.top-oy)/rh;return {nx:Math.max(0,Math.min(1,nx)),ny:Math.max(0,Math.min(1,ny)),px:cx-r.left,py:cy-r.top};}");
            sb.AppendLine("function showRip(px,py){var st=document.getElementById('scrStage');var d=document.createElement('div');d.className='ripple';d.style.left=px+'px';d.style.top=py+'px';st.appendChild(d);setTimeout(()=>d.remove(),380);}");
            sb.AppendLine("var stage=document.getElementById('scrStage');");
            sb.AppendLine("stage.addEventListener('contextmenu',function(ev){ev.preventDefault();});");
            sb.AppendLine("function fireSmartClick(isPadCur,nx,ny,isDbl){if(isPadCur){fetch('/api/input?'+pinQ()+'act='+(isDbl?'dblclickcur':'clickcur'));}else{fetch('/api/input?'+pinQ()+'act='+(isDbl?'dblclick':'click')+'&x='+nx.toFixed(4)+'&y='+ny.toFixed(4));}}");
            sb.AppendLine("stage.addEventListener('pointerdown',function(ev){ev.preventDefault();ptrDown=true;ptrMoved=false;lastX=ev.clientX;lastY=ev.clientY;accDx=0;accDy=0;var p=mapPoint(ev);var isMouse=(ev.pointerType==='mouse');if(isMouse&&ev.button===2){showRip(p.px,p.py);fetch('/api/input?'+pinQ()+'act=rclick&x='+p.nx.toFixed(4)+'&y='+p.ny.toFixed(4));ptrDown=false;return;}if(!isMouse&&tapMode==='pad'){return;}if(tapMode==='drag'){showRip(p.px,p.py);fetch('/api/input?'+pinQ()+'act=down&x='+p.nx.toFixed(4)+'&y='+p.ny.toFixed(4));return;}if(!isMouse&&(tapMode==='rclick'||tapMode==='dblclick')){showRip(p.px,p.py);fetch('/api/input?'+pinQ()+'act='+tapMode+'&x='+p.nx.toFixed(4)+'&y='+p.ny.toFixed(4));ptrDown=false;return;}});");
            sb.AppendLine("stage.addEventListener('pointermove',function(ev){if(!ptrDown)return;var dx=ev.clientX-lastX,dy=ev.clientY-lastY;lastX=ev.clientX;lastY=ev.clientY;if(Math.abs(dx)+Math.abs(dy)>3)ptrMoved=true;var now=Date.now();var isMouse=(ev.pointerType==='mouse');if(!isMouse&&tapMode==='pad'){accDx+=dx*2.2;accDy+=dy*2.2;if(now-lastSendT>=28&&(Math.abs(accDx)>=1||Math.abs(accDy)>=1)){lastSendT=now;var sx=Math.round(accDx),sy=Math.round(accDy);accDx=0;accDy=0;fetch('/api/input?'+pinQ()+'act=rel&x='+sx+'&y='+sy);}return;}if(tapMode==='drag'&&now-lastSendT>=36){lastSendT=now;var p=mapPoint(ev);fetch('/api/input?'+pinQ()+'act=move&x='+p.nx.toFixed(4)+'&y='+p.ny.toFixed(4));}});");
            sb.AppendLine("stage.addEventListener('pointerup',function(ev){if(!ptrDown)return;ptrDown=false;var p=mapPoint(ev);var isMouse=(ev.pointerType==='mouse');if(tapMode==='drag'){fetch('/api/input?'+pinQ()+'act=up&x='+p.nx.toFixed(4)+'&y='+p.ny.toFixed(4));return;}var usePadCur=(!isMouse&&tapMode==='pad');if(usePadCur&&ptrMoved){if(Math.abs(accDx)>=1||Math.abs(accDy)>=1){fetch('/api/input?'+pinQ()+'act=rel&x='+Math.round(accDx)+'&y='+Math.round(accDy));accDx=0;accDy=0;}return;}showRip(p.px,p.py);var now=Date.now();var dist=Math.hypot(ev.clientX-lastTapX,ev.clientY-lastTapY);if((now-lastTapT)<=380&&dist<34){lastTapT=0;if(tapTimer){clearTimeout(tapTimer);tapTimer=null;}fireSmartClick(usePadCur,p.nx,p.ny,true);}else{lastTapT=now;lastTapX=ev.clientX;lastTapY=ev.clientY;if(tapTimer){clearTimeout(tapTimer);tapTimer=null;}tapTimer=setTimeout(function(){tapTimer=null;fireSmartClick(usePadCur,p.nx,p.ny,false);},230);}});");
            sb.AppendLine("function sendScroll(d){fetch('/api/input?'+pinQ()+'act=scroll&val='+d);}");
            sb.AppendLine("function sendKey(k){fetch('/api/input?'+pinQ()+'act=key&val='+encodeURIComponent(k));}");
            sb.AppendLine("function sendText(id){var el=document.getElementById(id);var t=el.value;if(!t)return;el.value='';fetch('/api/input?'+pinQ()+'act=text&val='+encodeURIComponent(t));}");
            sb.AppendLine("var vadTimer=null,vadCtx=null,maxRecTimer=null;");
            sb.AppendLine("function clearVad(){if(vadTimer){clearInterval(vadTimer);vadTimer=null;}if(maxRecTimer){clearTimeout(maxRecTimer);maxRecTimer=null;}if(vadCtx){try{vadCtx.close();}catch(e){}vadCtx=null;}}");
            sb.AppendLine("function setupSilenceStop(stream){try{var AC=window.AudioContext||window.webkitAudioContext;if(!AC)return;vadCtx=new AC();if(vadCtx.state==='suspended'){vadCtx.resume().catch(function(){});}var src=vadCtx.createMediaStreamSource(stream);var an=vadCtx.createAnalyser();an.fftSize=512;src.connect(an);var buf=new Uint8Array(an.fftSize);var spoke=false,silMs=0,elMs=0;vadTimer=setInterval(function(){if(!mRec||mRec.state!=='recording'){clearVad();return;}if(vadCtx&&vadCtx.state!=='running')return;an.getByteTimeDomainData(buf);var sum=0;for(var i=0;i<buf.length;i++){var v=(buf[i]-128)*0.0078125;sum+=v*v;}var rms=Math.sqrt(sum*(1/buf.length));elMs+=120;if(rms>0.032){spoke=true;silMs=0;}else if(spoke){silMs+=120;if(silMs>=1650){mRec.stop();}}else if(elMs>=6500){mRec.stop();}},120);}catch(e){}}");
            sb.AppendLine("function startVoice(){var bm=document.getElementById('btnMic');if(mRec&&mRec.state==='recording'){mRec.stop();return;}if(window.isSecureContext&&navigator.mediaDevices&&navigator.mediaDevices.getUserMedia&&window.MediaRecorder){navigator.mediaDevices.getUserMedia({audio:true}).then(function(stream){mChunks=[];var mime=MediaRecorder.isTypeSupported('audio/webm')?'audio/webm':(MediaRecorder.isTypeSupported('audio/mp4')?'audio/mp4':'');mRec=mime?new MediaRecorder(stream,{mimeType:mime}):new MediaRecorder(stream);mRec.ondataavailable=function(e){if(e.data.size>0)mChunks.push(e.data);};mRec.onstop=function(){clearVad();stream.getTracks().forEach(t=>t.stop());bm.className='btn-mic idle';bm.textContent='🎤 Reinreden';var blob=new Blob(mChunks,{type:mRec.mimeType||'audio/webm'});sendVoiceBlob(blob,blob.type||'audio/webm');};mRec.start();bm.className='btn-mic';bm.textContent='■ Stopp & Senden';document.getElementById('out').textContent='🎤 Ich höre zu — sprich jetzt direkt ins Mikrofon! (Sendet automatisch nach kurzer Pause oder per ■ Stopp)';setupSilenceStop(stream);maxRecTimer=setTimeout(function(){if(mRec&&mRec.state==='recording')mRec.stop();},15000);}).catch(function(err){document.getElementById('out').textContent='⚠ Mikrofon-Zugriff wurde vom Browser blockiert. Bitte oben neben der Adresszeile das Schloss-Symbol antippen und Mikrofon auf Zulassen stellen.';});return;}document.getElementById('out').textContent='ℹ Direktes Browser-Mikrofon braucht HTTPS (Browser sperren Mikrofon auf http://).\\n• Lösung 1 (1-Klick-Mikrofon auf Handy & PC): In TrueClose einmal auf 🔒 HTTPS klicken und den https://-Link öffnen!\\n• Lösung 2 (sofort hier auf http://): Tippe einfach unten auf das Mikrofon-Symbol deiner Tastatur — das Textfeld ist schon markiert!';var qi=document.getElementById('q');if(qi)qi.focus();}");
            sb.AppendLine("function sendVoiceBlob(blob,mime){document.getElementById('out').textContent='🎤 Sende Sprachbefehl an PC-KI...';document.getElementById('conf').innerHTML='';fetch('/api/voice?'+pinQ()+'mime='+encodeURIComponent(mime),{method:'POST',headers:{'Content-Type':mime||'application/octet-stream'},body:blob}).then(r=>r.json()).then(d=>{document.getElementById('out').textContent=d.reply||'Erledigt';if(d.heard)saveCmd(d.heard);loadSt();}).catch(e=>{document.getElementById('out').textContent='Sprach-Upload fehlgeschlagen.';});}");
            sb.AppendLine("function loadSt(){fetch('/api/status?'+pinQ()+'t='+Date.now()).then(r=>r.json()).then(d=>{if(d.ok){baseStatus=d.status;renderSt();}}).catch(()=>{});}");
            sb.AppendLine("function quick(t){document.getElementById('q').value=t;sendCmd(false);}");
            sb.AppendLine("function sendCmd(conf){var inp=document.getElementById('q');var q=conf?lastQ:inp.value.trim();if(!q)return;lastQ=q;if(!conf){inp.value='';saveCmd(q);}document.getElementById('out').textContent='Sende an PC...';document.getElementById('conf').innerHTML='';fetch('/api/cmd?'+pinQ()+'q='+encodeURIComponent(q)+(conf?'&confirm=1':'')).then(r=>r.json()).then(d=>{document.getElementById('out').textContent=d.reply||'Erledigt';if(d.needsConfirm){document.getElementById('conf').innerHTML='<button class=\"btn-ok\" onclick=\"sendCmd(true)\">✓ Ja, sicher ausführen ('+d.confirmLabel+')</button>';}loadSt();}).catch(e=>{document.getElementById('out').textContent='Verbindungsfehler zum PC.';});}");
            sb.AppendLine("document.getElementById('q').addEventListener('keydown',function(e){if(e.key==='Enter'){e.preventDefault();sendCmd(false);}});");
            sb.AppendLine("document.getElementById('typeTxt').addEventListener('keydown',function(e){if(e.key==='Enter'){e.preventDefault();sendText('typeTxt');}});");
            sb.AppendLine("document.getElementById('fsTxt').addEventListener('keydown',function(e){if(e.key==='Enter'){e.preventDefault();sendText('fsTxt');}});");
            sb.AppendLine("if('serviceWorker' in navigator&&window.isSecureContext){navigator.serviceWorker.register('/sw.js').catch(function(){});}");
            sb.AppendLine("renderSaved();setInterval(loadSt,4000);loadSt();");
            sb.AppendLine("</script></body></html>");
            return sb.ToString();
        }
    }

    class DriverInfoItem
    {
        public string Category;
        public string DeviceName;
        public string Provider;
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
        public string OsVersionLabel;
        public bool IsWindows11;
        public bool WuCheckSucceeded;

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
            OsVersionLabel = "Windows";
            IsWindows11 = true;
            WuCheckSucceeded = false;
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
                using (RegistryKey osk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", false))
                {
                    if (osk != null)
                    {
                        string disp = Convert.ToString(osk.GetValue("DisplayVersion")) ?? "";
                        string bld = Convert.ToString(osk.GetValue("CurrentBuild")) ?? "";
                        int bNum = 0; int.TryParse(bld, out bNum);
                        res.IsWindows11 = (bNum >= 22000);
                        res.OsVersionLabel = (res.IsWindows11 ? "Windows 11" : "Windows 10") + (disp.Length > 0 ? (" " + disp) : "") + (bNum > 0 ? (" (Build " + bNum + ")") : "");
                    }
                }
            }
            catch { }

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
                "$gpu = $drvs | Where-Object { $_.DeviceClass -eq 'DISPLAY' -and $_.DeviceName -notmatch 'Basic' } | Sort-Object DriverDate -Descending | Select-Object -First 1;" +
                "if($gpu){ Write-Output ('DRV|Grafikkarte (GPU)|' + $gpu.DeviceName + '|' + $gpu.DriverVersion + '|' + (FmtDt $gpu.DriverDate) + '|' + ($gpu.DriverProviderName -replace '\\|','')); }" +
                "$chip = $drvs | Where-Object { $_.DeviceName -match 'AMD PCI|AMD GPIO|AMD PSP|AMD SMBus|AMD PPM|AMD 3D V-Cache|AMD Crash Defender|AMD I2C|Intel.*Chipset|PCI Express Root' } | Sort-Object @{Expression={$_.DriverProviderName -notmatch '^Microsoft$'};Descending=$true}, DriverDate -Descending | Select-Object -First 1;" +
                "if($chip){ Write-Output ('DRV|Chipsatz|' + $chip.DeviceName + '|' + $chip.DriverVersion + '|' + (FmtDt $chip.DriverDate) + '|' + ($chip.DriverProviderName -replace '\\|','')); }" +
                "$audList = $drvs | Where-Object { $_.DeviceClass -eq 'MEDIA' -and $_.DeviceName -match 'Realtek|Audio|Sound|Corsair|Creative|SteelSeries|Razer|Logitech|Conexant|Synaptics|NVIDIA|AMD' };" +
                "$aud = $audList | Sort-Object @{Expression={$_.DeviceName -match 'Realtek|Creative|Conexant|Synaptics|Sound Blaster'};Descending=$true}, @{Expression={$_.DriverProviderName -notmatch '^Microsoft$'};Descending=$true}, DriverDate -Descending | Select-Object -First 1;" +
                "if($aud){ Write-Output ('DRV|Audio / Sound|' + $aud.DeviceName + '|' + $aud.DriverVersion + '|' + (FmtDt $aud.DriverDate) + '|' + ($aud.DriverProviderName -replace '\\|','')); }" +
                "$net = $drvs | Where-Object { $_.DeviceClass -eq 'NET' -and $_.DeviceName -notmatch 'WAN|Miniport|Bluetooth|Virtual|Nord|TAP|Hyper-V|Tailscale|WireGuard|Wintun|Tunnel|ZeroTier' } | Sort-Object @{Expression={$_.DriverProviderName -notmatch '^Microsoft$'};Descending=$true}, DriverDate -Descending | Select-Object -First 1;" +
                "if($net){ Write-Output ('DRV|Netzwerk / LAN|' + $net.DeviceName + '|' + $net.DriverVersion + '|' + (FmtDt $net.DriverDate) + '|' + ($net.DriverProviderName -replace '\\|','')); }" +
                "$rebar = 'U';" +
                "$large = Get-CimInstance Win32_PnPEntity | Where-Object { $_.Name -match 'Large Memory|Großer Speicher|Grosser Speicher' } | Select-Object -First 1;" +
                "if($large){ $rebar = '1'; }" +
                "if($rebar -ne '1'){ $mRanges = Get-CimInstance Win32_DeviceMemoryAddress; foreach($r in $mRanges){ if((([uint64]$r.EndingAddress - [uint64]$r.StartingAddress) -ge 536870912) -or ([uint64]$r.StartingAddress -ge 4294967296)){ $rebar = '1'; break } } }" +
                "Write-Output ('REBAR|' + $rebar);" +
                "try { $s = New-Object -ComObject Microsoft.Update.Session; $u = $s.CreateUpdateSearcher(); $u.Online = $true; $r = $u.Search('IsInstalled=0 and Type=''Driver'' and IsHidden=0'); Write-Output 'WU_OK|1'; foreach($up in $r.Updates){ Write-Output ('WU|' + ($up.Title -replace '\\|','')); } } catch {}";

            List<string> ramLines = new List<string>();
            List<string> drvLines = new List<string>();
            List<string> wuDriverUpdates = new List<string>();

            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + psCmd + "\"");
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
                        else if (ln == "WU_OK|1") res.WuCheckSucceeded = true;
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
            bool wuAllUpToDate = (res.WuCheckSucceeded && wuDriverUpdates.Count == 0);
            string biosStatus = EvaluateDriverStatus("Mainboard & BIOS", res.BoardManufacturer, biosOk, biosDt, 18, res.IsWindows11, wuAllUpToDate, out biosColor);

            res.Drivers.Add(new DriverInfoItem
            {
                Category = "Mainboard & BIOS",
                DeviceName = (res.BoardManufacturer + " " + res.BoardProduct).Trim(),
                Provider = res.BoardManufacturer,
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
                string prov = (parts.Length >= 6) ? parts[5].Trim() : "";
                DateTime drvDt;
                bool dtOk = TryParseFlexibleDate(parts[4].Trim(), out drvDt);
                string dtPretty = dtOk ? drvDt.ToString("dd.MM.yyyy") : "-";

                int maxMonths = cat.Contains("GPU") ? (res.IsWindows11 ? 4 : 12) : (cat.Contains("Chipsatz") ? 12 : 18);
                Color stCol;
                string stText = EvaluateDriverStatus(cat, prov, dtOk, drvDt, maxMonths, res.IsWindows11, wuAllUpToDate, out stCol);
                string url = BuildDriverDownloadUrl(cat, dev, hw, res);
                res.Drivers.Add(new DriverInfoItem
                {
                    Category = cat,
                    DeviceName = dev,
                    Provider = prov,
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
                string cStatus = EvaluateDriverStatus("Chipsatz", pkgName, bestOk, bestDt, 12, res.IsWindows11, wuAllUpToDate, out cCol);
                string cDatePretty = bestOk ? bestDt.ToString("dd.MM.yyyy") : "-";
                string cUrl = BuildDriverDownloadUrl("Chipsatz", pkgName, hw, res);
                if (existingChip != null)
                {
                    existingChip.DeviceName = pkgName;
                    existingChip.Provider = pkgName;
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
                        Provider = pkgName,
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
                res.PendingWinUpdatesSummary = string.Format("✓ {0} Online-Check: Keine ausstehenden Windows-Update-Treiber", res.OsVersionLabel);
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

        private static string EvaluateDriverStatus(string category, string provider, bool validDate, DateTime dt, int warnMonths, bool isWin11, bool wuNoUpdates, out Color col)
        {
            bool isMsInbox = string.Equals((provider ?? "").Trim(), "Microsoft", StringComparison.OrdinalIgnoreCase);
            bool isDummyInboxDate = validDate && ((dt.Year == 2006 && dt.Month == 6 && dt.Day == 21) || (dt.Year == 1968 && dt.Month == 7 && dt.Day == 18) || dt.Year <= 2006);

            if (isDummyInboxDate || (isMsInbox && wuNoUpdates && !(category ?? "").Contains("GPU")))
            {
                col = Theme.AccentGreen;
                return isWin11 ? "✓ Win-11-Standard" : "✓ Win-10-Standard";
            }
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
            bool isGpu = (category ?? "").Contains("GPU");
            if (!isWin11 && wuNoUpdates && !isGpu)
            {
                col = Theme.AccentCyan;
                return string.Format("✓ Win-10-Stand ({0:F0} J.)", Math.Max(1.0, months / 12.0));
            }
            if (months <= warnMonths * 2.0)
            {
                col = Theme.AccentAmber;
                return string.Format("⚠ Älter ({0:F0} Mon.)", months);
            }
            if (wuNoUpdates && !isGpu && !(category ?? "").Contains("Chipsatz"))
            {
                col = Theme.AccentCyan;
                return string.Format("ℹ Letztstand ({0:F1} J.)", months / 12.0);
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
        // --- NATIVE WINDOWS 10/11 TASK-MANAGER GPU TEMP API (D3DKMT — WORKS ON AMD RX 9070 XT, NVIDIA & INTEL WITHOUT ADMIN!) ---
        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ADAPTERINFO
        {
            public uint hAdapter;
            public uint AdapterLuidLow;
            public int AdapterLuidHigh;
            public uint NumOfSources;
            public int bPresentMoveRegionsPreferred;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ENUMADAPTERS2
        {
            public uint NumAdapters;
            public IntPtr pAdapters;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_QUERYADAPTERINFO
        {
            public uint hAdapter;
            public uint Type;
            public IntPtr pPrivateDriverData;
            public uint PrivateDriverDataSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_ADAPTER_PERFDATA
        {
            public uint PhysicalAdapterIndex;
            public ulong MemoryFrequency;
            public ulong MaxMemoryFrequency;
            public ulong MaxMemoryFrequencyOC;
            public ulong MemoryBandwidth;
            public ulong PCIEBandwidth;
            public uint FanRPM;
            public uint Power;
            public uint Temperature; // tenths of a degree Celsius (e.g. 465 = 46.5 °C)
            public byte PowerStateOverride;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct D3DKMT_CLOSEADAPTER
        {
            public uint hAdapter;
        }

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTEnumAdapters2(ref D3DKMT_ENUMADAPTERS2 pData);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTQueryAdapterInfo(ref D3DKMT_QUERYADAPTERINFO pData);

        [DllImport("gdi32.dll")]
        private static extern int D3DKMTCloseAdapter(ref D3DKMT_CLOSEADAPTER pData);

        public static double ReadD3dkmtGpuTempC()
        {
            IntPtr pList = IntPtr.Zero;
            IntPtr pPerf = IntPtr.Zero;
            double bestTemp = -1;
            try
            {
                D3DKMT_ENUMADAPTERS2 ea = new D3DKMT_ENUMADAPTERS2();
                if (D3DKMTEnumAdapters2(ref ea) != 0 || ea.NumAdapters == 0 || ea.NumAdapters > 16) return -1;

                int infoSize = Marshal.SizeOf(typeof(D3DKMT_ADAPTERINFO));
                pList = Marshal.AllocHGlobal(infoSize * (int)ea.NumAdapters);
                ea.pAdapters = pList;
                if (D3DKMTEnumAdapters2(ref ea) != 0) return -1;

                int perfSize = Marshal.SizeOf(typeof(D3DKMT_ADAPTER_PERFDATA));
                pPerf = Marshal.AllocHGlobal(perfSize);

                for (int i = 0; i < (int)ea.NumAdapters; i++)
                {
                    IntPtr itemPtr = new IntPtr(pList.ToInt64() + i * infoSize);
                    D3DKMT_ADAPTERINFO info = (D3DKMT_ADAPTERINFO)Marshal.PtrToStructure(itemPtr, typeof(D3DKMT_ADAPTERINFO));
                    try
                    {
                        D3DKMT_ADAPTER_PERFDATA zeroPerf = new D3DKMT_ADAPTER_PERFDATA();
                        Marshal.StructureToPtr(zeroPerf, pPerf, false);

                        D3DKMT_QUERYADAPTERINFO q = new D3DKMT_QUERYADAPTERINFO();
                        q.hAdapter = info.hAdapter;
                        q.Type = 62u; // KMTQAITYPE_ADAPTERPERFDATA
                        q.pPrivateDriverData = pPerf;
                        q.PrivateDriverDataSize = (uint)perfSize;

                        if (D3DKMTQueryAdapterInfo(ref q) == 0)
                        {
                            D3DKMT_ADAPTER_PERFDATA perf = (D3DKMT_ADAPTER_PERFDATA)Marshal.PtrToStructure(pPerf, typeof(D3DKMT_ADAPTER_PERFDATA));
                            double tC = perf.Temperature / 10.0;
                            if (tC > 15.0 && tC < 125.0 && tC > bestTemp) bestTemp = Math.Round(tC, 1);
                        }
                    }
                    catch { }
                    finally
                    {
                        try
                        {
                            D3DKMT_CLOSEADAPTER cl = new D3DKMT_CLOSEADAPTER { hAdapter = info.hAdapter };
                            D3DKMTCloseAdapter(ref cl);
                        }
                        catch { }
                    }
                }
            }
            catch { }
            finally
            {
                if (pPerf != IntPtr.Zero) { try { Marshal.FreeHGlobal(pPerf); } catch { } }
                if (pList != IntPtr.Zero) { try { Marshal.FreeHGlobal(pList); } catch { } }
            }
            return bestTemp;
        }

        // --- AMD ADL2 PMLOG + LEGACY OVERDRIVE FALLBACK ---
        [UnmanagedFunctionPointer(CallingConvention.Cdecl)]
        private delegate IntPtr AdlMainMallocCallback(int size);

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLTemperature
        {
            public int iSize;
            public int iTemperature;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLSingleSensorData
        {
            public int supported;
            public int value;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ADLPMLogDataOutput
        {
            public int size;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 256)]
            public ADLSingleSensorData[] sensors;
        }

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Main_Control_Create(AdlMainMallocCallback callback, int enumConnectedAdapters, out IntPtr context);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_Main_Control_Destroy(IntPtr context);

        [DllImport("atiadlxx.dll", CallingConvention = CallingConvention.Cdecl)]
        private static extern int ADL2_New_QueryPMLogData_Get(IntPtr context, int adapterIndex, ref ADLPMLogDataOutput dataOutput);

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
            IntPtr ctx = IntPtr.Zero;
            try
            {
                if (ADL2_Main_Control_Create(_adlMalloc, 1, out ctx) == 0 && ctx != IntPtr.Zero)
                {
                    for (int idx = 0; idx < 4; idx++)
                    {
                        try
                        {
                            ADLPMLogDataOutput pm = new ADLPMLogDataOutput();
                            pm.sensors = new ADLSingleSensorData[256];
                            pm.size = Marshal.SizeOf(typeof(ADLPMLogDataOutput));
                            if (ADL2_New_QueryPMLogData_Get(ctx, idx, ref pm) == 0 && pm.sensors != null)
                            {
                                if (pm.sensors[8].supported != 0 && pm.sensors[8].value > 15 && pm.sensors[8].value < 125)
                                    return pm.sensors[8].value;
                                if (pm.sensors[17].supported != 0 && pm.sensors[17].value > 15 && pm.sensors[17].value < 125)
                                    return pm.sensors[17].value;
                            }
                        }
                        catch { }
                    }

                    for (int idx = 0; idx < 4; idx++)
                    {
                        int rawT = 0;
                        if (ADL2_OverdriveN_Temperature_Get(ctx, idx, 1, out rawT) == 0 && rawT > 10000 && rawT < 130000)
                            return Math.Round(rawT / 1000.0, 1);
                    }
                }
            }
            catch { }
            finally
            {
                if (ctx != IntPtr.Zero) { try { ADL2_Main_Control_Destroy(ctx); } catch { } }
            }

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
                            return Math.Round(t.iTemperature / 1000.0, 1);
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
            double t = ReadD3dkmtGpuTempC();
            if (t > 15 && t < 125) return t;
            string u = (gpuName ?? "").ToUpperInvariant();
            if (u.Contains("AMD") || u.Contains("RADEON")) t = ReadAmdGpuTempC();
            if (t < 0 && (u.Contains("NVIDIA") || u.Contains("GEFORCE"))) t = ReadNvidiaGpuTempC();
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
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + ps + "\"");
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
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + ps + "\"");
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
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + ps + "\"");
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
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDevice ppDevice);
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

    [Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioRenderClient
    {
        [PreserveSig] int GetBuffer(uint numFramesRequested, out IntPtr ppData);
        [PreserveSig] int ReleaseBuffer(uint numFramesWritten, uint dwFlags);
    }

    class WasapiLoopbackPipe : IDisposable
    {
        private volatile bool _running;
        private Thread _thread;
        private NamedPipeServerStream _pipe;
        private readonly bool _preserveSurround;
        private readonly string _deviceId;
        private volatile float _gain = 1.0f;
        public string PipeName { get; private set; }
        public int SampleRate { get; private set; }
        public int Channels { get; private set; }
        public bool StartedOk { get; private set; }
        public float Gain
        {
            get { return _gain; }
            set { _gain = Math.Max(0.0f, Math.Min(2.0f, value)); }
        }

        public WasapiLoopbackPipe(bool preserveSurround) : this(preserveSurround, null, 1.0f) { }

        public WasapiLoopbackPipe(bool preserveSurround, string deviceId, float gain)
        {
            _preserveSurround = preserveSurround;
            _deviceId = deviceId;
            _gain = Math.Max(0.0f, Math.Min(2.0f, gain));
            PipeName = "TrueCloseAudio_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            SampleRate = 48000;
            Channels = 2;
        }

        public static List<KeyValuePair<string, string>> ListActiveRenderEndpoints()
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            try
            {
                using (RegistryKey rk = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\MMDevices\Audio\Render", false))
                {
                    if (rk == null) return list;
                    foreach (string sub in rk.GetSubKeyNames())
                    {
                        try
                        {
                            using (RegistryKey dk = rk.OpenSubKey(sub, false))
                            {
                                if (dk == null) continue;
                                object st = dk.GetValue("DeviceState");
                                if (st == null || Convert.ToInt32(st) != 1) continue;
                                string desc = "";
                                string iface = "";
                                using (RegistryKey pk = dk.OpenSubKey("Properties", false))
                                {
                                    if (pk != null)
                                    {
                                        desc = (Convert.ToString(pk.GetValue("{a45c254e-df1c-4efd-8020-67d146a850e0},2")) ?? "").Trim();
                                        iface = (Convert.ToString(pk.GetValue("{b3f8fa53-0004-438e-9003-51a46e139bfc},6")) ?? "").Trim();
                                    }
                                }
                                string label = (desc.Length > 0 && iface.Length > 0) ? (desc + " (" + iface + ")") : (desc.Length > 0 ? desc : iface);
                                if (label.Length > 0)
                                {
                                    string epId = "{0.0.0.00000000}." + sub;
                                    list.Add(new KeyValuePair<string, string>(epId, label));
                                }
                            }
                        }
                        catch { }
                    }
                }
            }
            catch { }
            return list;
        }

        private static float ClampSample(float v)
        {
            if (v > 1.0f) return 1.0f;
            if (v < -1.0f) return -1.0f;
            return v;
        }

        private static float ReadChannelSample(byte[] raw, int baseOff, int chIdx, bool isFloat, short bitsPerSample)
        {
            if (isFloat) return BitConverter.ToSingle(raw, baseOff + chIdx * 4);
            if (bitsPerSample == 16) return BitConverter.ToInt16(raw, baseOff + chIdx * 2) / 32768f;
            if (bitsPerSample == 24)
            {
                int o = baseOff + chIdx * 3;
                int v = raw[o] | (raw[o + 1] << 8) | ((sbyte)raw[o + 2] << 16);
                return v / 8388608f;
            }
            if (bitsPerSample == 32) return BitConverter.ToInt32(raw, baseOff + chIdx * 4) / 2147483648f;
            return 0f;
        }

        private bool WritePipeSafe(byte[] buf, int count)
        {
            if (!_running || _pipe == null || !_pipe.IsConnected || count <= 0) return false;
            try
            {
                IAsyncResult wr = _pipe.BeginWrite(buf, 0, count, null, null);
                int waited = 0;
                while (!wr.IsCompleted)
                {
                    if (!_running) return false;
                    if (wr.AsyncWaitHandle.WaitOne(40)) break;
                    waited += 40;
                    if (waited >= 1200) return false;
                }
                if (!_running) return false;
                _pipe.EndWrite(wr);
                return true;
            }
            catch { return false; }
        }

        public bool Start()
        {
            ManualResetEvent readyEv = new ManualResetEvent(false);
            object readyLock = new object();
            bool readyDisposed = false;
            Action signalReady = delegate()
            {
                lock (readyLock)
                {
                    if (!readyDisposed)
                    {
                        try { readyEv.Set(); } catch { }
                    }
                }
            };
            _running = true;
            _thread = new Thread(delegate()
            {
                IMMDeviceEnumerator enumerator = null;
                IMMDevice device = null;
                IAudioClient audioClient = null;
                IAudioCaptureClient captureClient = null;
                IAudioClient silentRenderClient = null;
                IAudioRenderClient renderSvc = null;
                uint silentBufFrames = 0;
                IntPtr formatPtr = IntPtr.Zero;

                try
                {
                    enumerator = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
                    if (!string.IsNullOrEmpty(_deviceId))
                    {
                        try { if (enumerator.GetDevice(_deviceId, out device) != 0) device = null; } catch { device = null; }
                    }
                    if (device == null)
                    {
                        if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null)
                        {
                            if (enumerator.GetDefaultAudioEndpoint(0, 0, out device) != 0 || device == null)
                            {
                                signalReady();
                                return;
                            }
                        }
                    }

                    Guid iidAudioClient = new Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2");
                    object acObj;
                    if (device.Activate(ref iidAudioClient, 23, IntPtr.Zero, out acObj) != 0 || acObj == null)
                    {
                        signalReady();
                        return;
                    }
                    audioClient = (IAudioClient)acObj;

                    if (audioClient.GetMixFormat(out formatPtr) != 0 || formatPtr == IntPtr.Zero)
                    {
                        signalReady();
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

                    int outChannels = (_preserveSurround && (srcChannels == 6 || srcChannels == 8)) ? srcChannels : 2;
                    SampleRate = sampleRate;
                    Channels = outChannels;

                    // 1. OBS-STYLE SILENT RENDER KEEP-ALIVE: keeps Windows WASAPI clock running smoothly even during silence!
                    try
                    {
                        object renAcObj;
                        if (device.Activate(ref iidAudioClient, 23, IntPtr.Zero, out renAcObj) == 0 && renAcObj != null)
                        {
                            silentRenderClient = (IAudioClient)renAcObj;
                            if (silentRenderClient.Initialize(0, 0u, 2000000L, 0L, formatPtr, IntPtr.Zero) == 0)
                            {
                                Guid iidRender = new Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2");
                                object rsObj;
                                if (silentRenderClient.GetService(ref iidRender, out rsObj) == 0 && rsObj != null)
                                {
                                    renderSvc = (IAudioRenderClient)rsObj;
                                    if (silentRenderClient.GetBufferSize(out silentBufFrames) == 0 && silentBufFrames > 0)
                                    {
                                        IntPtr pSil;
                                        if (renderSvc.GetBuffer(silentBufFrames, out pSil) == 0)
                                            renderSvc.ReleaseBuffer(silentBufFrames, 0x2u);
                                        silentRenderClient.Start();
                                    }
                                }
                            }
                        }
                    }
                    catch { }

                    // 2. LOOPBACK CAPTURE CLIENT (AUDCLNT_STREAMFLAGS_LOOPBACK = 0x00020000)
                    int hrInit = audioClient.Initialize(0, 0x00020000u, 10000000L, 0L, formatPtr, IntPtr.Zero);
                    if (hrInit != 0)
                    {
                        signalReady();
                        return;
                    }

                    Guid iidCapture = new Guid("C8ADBD64-E71E-48A0-A4DE-185C395CD317");
                    object capObj;
                    if (audioClient.GetService(ref iidCapture, out capObj) != 0 || capObj == null)
                    {
                        signalReady();
                        return;
                    }
                    captureClient = (IAudioCaptureClient)capObj;

                    int bytesPerFrameOut = outChannels * 4;
                    _pipe = new NamedPipeServerStream(PipeName, PipeDirection.Out, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 0, 524288);
                    StartedOk = true;
                    signalReady();
                    DiagnosticsManager.RecordDevSnapshot("WASAPI", string.Format("Src={0}ch/{1}Hz/{2}bit Float={3} -> Out={4}ch", srcChannels, sampleRate, bitsPerSample, isFloat, outChannels));

                    IAsyncResult ar = _pipe.BeginWaitForConnection(null, null);
                    DateTime waitStart = DateTime.UtcNow;
                    while (_running && !ar.IsCompleted && (DateTime.UtcNow - waitStart).TotalSeconds < 6.0)
                    {
                        Thread.Sleep(20);
                    }
                    if (!_running || !ar.IsCompleted) return;
                    _pipe.EndWaitForConnection(ar);

                    if (audioClient.Start() != 0) return;

                    byte[] rawBuf = new byte[65536];
                    byte[] outBuf = new byte[65536];
                    float[] gainBuf = new float[16384];
                    int silChunkFrames = Math.Max(160, sampleRate / 100);
                    byte[] fallbackSilence = new byte[silChunkFrames * bytesPerFrameOut];
                    Stopwatch streamWatch = Stopwatch.StartNew();
                    long totalFramesWritten = 0;
                    Stopwatch keepAliveWatch = Stopwatch.StartNew();

                    while (_running && _pipe.IsConnected)
                    {
                        if (silentRenderClient != null && renderSvc != null && silentBufFrames > 0 && keepAliveWatch.ElapsedMilliseconds >= 60)
                        {
                            keepAliveWatch.Restart();
                            try
                            {
                                uint pad = 0;
                                if (silentRenderClient.GetCurrentPadding(out pad) == 0 && silentBufFrames > pad)
                                {
                                    uint avail = silentBufFrames - pad;
                                    IntPtr pSil;
                                    if (avail > 0 && renderSvc.GetBuffer(avail, out pSil) == 0)
                                        renderSvc.ReleaseBuffer(avail, 0x2u);
                                }
                            }
                            catch { }
                        }

                        uint packetLen = 0;
                        if (captureClient.GetNextPacketSize(out packetLen) != 0) break;

                        if (packetLen == 0)
                        {
                            long expectedFrames = (long)(streamWatch.Elapsed.TotalSeconds * sampleRate);
                            long deficit = expectedFrames - totalFramesWritten;
                            if (deficit >= silChunkFrames)
                            {
                                int emitFrames = (int)Math.Min(deficit, sampleRate / 10);
                                int emitBytes = emitFrames * bytesPerFrameOut;
                                if (fallbackSilence.Length < emitBytes) fallbackSilence = new byte[emitBytes];
                                if (!WritePipeSafe(fallbackSilence, emitBytes)) break;
                                totalFramesWritten += emitFrames;
                            }
                            else
                            {
                                Thread.Sleep(2);
                            }
                            continue;
                        }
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

                                    float curGain = _gain;
                                    bool silentFlag = (flags & 0x2u) != 0;
                                    if (silentFlag || dataPtr == IntPtr.Zero || curGain <= 0.001f)
                                    {
                                        Array.Clear(outBuf, 0, outBytes);
                                    }
                                    else if (isFloat && srcChannels == outChannels)
                                    {
                                        Marshal.Copy(dataPtr, outBuf, 0, outBytes);
                                        if (Math.Abs(curGain - 1.0f) > 0.01f)
                                        {
                                            int floatCount = outBytes / 4;
                                            if (gainBuf.Length < floatCount) gainBuf = new float[floatCount];
                                            Buffer.BlockCopy(outBuf, 0, gainBuf, 0, outBytes);
                                            for (int gi = 0; gi < floatCount; gi++) gainBuf[gi] = ClampSample(gainBuf[gi] * curGain);
                                            Buffer.BlockCopy(gainBuf, 0, outBuf, 0, outBytes);
                                        }
                                    }
                                    else
                                    {
                                        int inBytes = (int)framesRead * blockAlign;
                                        if (rawBuf.Length < inBytes) rawBuf = new byte[inBytes];
                                        Marshal.Copy(dataPtr, rawBuf, 0, inBytes);

                                        if (outChannels == 2 && srcChannels >= 6)
                                        {
                                            for (int f = 0; f < framesRead; f++)
                                            {
                                                int b = f * blockAlign;
                                                float fl = ReadChannelSample(rawBuf, b, 0, isFloat, bitsPerSample);
                                                float fr = ReadChannelSample(rawBuf, b, 1, isFloat, bitsPerSample);
                                                float fc = ReadChannelSample(rawBuf, b, 2, isFloat, bitsPerSample);
                                                float bl = ReadChannelSample(rawBuf, b, 4, isFloat, bitsPerSample);
                                                float br = ReadChannelSample(rawBuf, b, 5, isFloat, bitsPerSample);
                                                float sl = (srcChannels >= 8) ? ReadChannelSample(rawBuf, b, 6, isFloat, bitsPerSample) : 0f;
                                                float sr = (srcChannels >= 8) ? ReadChannelSample(rawBuf, b, 7, isFloat, bitsPerSample) : 0f;

                                                float lOut = ClampSample((fl + 0.7071f * fc + 0.7071f * bl + 0.5f * sl) * curGain);
                                                float rOut = ClampSample((fr + 0.7071f * fc + 0.7071f * br + 0.5f * sr) * curGain);

                                                byte[] lb = BitConverter.GetBytes(lOut);
                                                byte[] rb = BitConverter.GetBytes(rOut);
                                                int d = f * 8;
                                                outBuf[d] = lb[0]; outBuf[d + 1] = lb[1]; outBuf[d + 2] = lb[2]; outBuf[d + 3] = lb[3];
                                                outBuf[d + 4] = rb[0]; outBuf[d + 5] = rb[1]; outBuf[d + 6] = rb[2]; outBuf[d + 7] = rb[3];
                                            }
                                        }
                                        else
                                        {
                                            for (int f = 0; f < framesRead; f++)
                                            {
                                                int b = f * blockAlign;
                                                int dstBase = f * bytesPerFrameOut;
                                                for (int ch = 0; ch < outChannels; ch++)
                                                {
                                                    int srcCh = (ch < srcChannels) ? ch : 0;
                                                    float sample = ClampSample(ReadChannelSample(rawBuf, b, srcCh, isFloat, bitsPerSample) * curGain);
                                                    byte[] sb = BitConverter.GetBytes(sample);
                                                    int d = dstBase + ch * 4;
                                                    outBuf[d] = sb[0]; outBuf[d + 1] = sb[1]; outBuf[d + 2] = sb[2]; outBuf[d + 3] = sb[3];
                                                }
                                            }
                                        }
                                    }
                                    if (!WritePipeSafe(outBuf, outBytes)) break;
                                    totalFramesWritten += framesRead;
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
                    signalReady();
                    try { if (audioClient != null) audioClient.Stop(); } catch { }
                    try { if (silentRenderClient != null) silentRenderClient.Stop(); } catch { }
                    if (formatPtr != IntPtr.Zero) { try { Marshal.FreeCoTaskMem(formatPtr); } catch { } }
                    try { if (_pipe != null) { _pipe.Flush(); _pipe.Dispose(); } } catch { }
                    try { if (renderSvc != null) Marshal.ReleaseComObject(renderSvc); } catch { }
                    try { if (silentRenderClient != null) Marshal.ReleaseComObject(silentRenderClient); } catch { }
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

            try { readyEv.WaitOne(2500); } catch { }
            lock (readyLock) { readyDisposed = true; try { readyEv.Dispose(); } catch { } }
            return StartedOk;
        }

        public void RequestStop()
        {
            _running = false;
        }

        public void WaitExit(int timeoutMs)
        {
            _running = false;
            try
            {
                if (_thread != null && _thread.IsAlive && Thread.CurrentThread != _thread)
                    _thread.Join(timeoutMs);
            }
            catch { }
        }

        public void Dispose()
        {
            WaitExit(1500);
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
            new LiteAppPreset { Id = "AppleMusic", Name = "Apple Music Lite", Url = "https://music.apple.com/", DesktopProcName = "AppleMusic", Description = "Apple Music Web-Player im schlanken App-Fenster ohne schwere Store-App", SavingsNote = "Spart ~250–400 MB RAM & 0 % GPU-Last" },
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
        private string _directFinalPath;
        private string _directFfmpegPath;
        private bool _directUsesFlac;
        private string _activeEncoder = "-";
        private bool _hasActiveAudio;
        private readonly Stopwatch _directWatch = new Stopwatch();
        private readonly Stopwatch _replayWatch = new Stopwatch();

        public const string WasapiSystemAudioLabel = "Windows System-Audio (Auto — Aktives Standardgerät)";

        public bool IsReplayActive { get { return _replayActive; } }
        public bool IsDirectRecording { get { return _directActive; } }
        public string ActiveEncoder { get { return _activeEncoder; } }
        public bool HasActiveAudio { get { return _hasActiveAudio; } }
        public TimeSpan DirectElapsed { get { return _directWatch.Elapsed; } }
        public TimeSpan ReplayElapsed { get { return _replayWatch.Elapsed; } }

        public bool IsDirectProcessAlive()
        {
            lock (_lock) { return _directActive && _directProc != null && !_directProc.HasExited; }
        }

        public bool IsReplayProcessAlive()
        {
            lock (_lock) { return _replayActive && _replayProc != null && !_replayProc.HasExited; }
        }

        public void SetLiveSysVolume(int pct)
        {
            float g = Math.Max(0.0f, Math.Min(2.0f, pct / 100.0f));
            lock (_lock)
            {
                if (_directAudioPipe != null) _directAudioPipe.Gain = g;
                if (_replayAudioPipe != null) _replayAudioPipe.Gain = g;
            }
        }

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
                ProcessStartInfo psi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + psExtract + "\"");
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

            List<string> av1s = new List<string>();
            List<string> hevcs = new List<string>();
            List<string> h264s = new List<string>();
            if (isAmd) { av1s.Add("av1_amf"); hevcs.Add("hevc_amf"); h264s.Add("h264_amf"); }
            else if (isNvidia) { av1s.Add("av1_nvenc"); hevcs.Add("hevc_nvenc"); h264s.Add("h264_nvenc"); }
            else if (isIntel) { av1s.Add("av1_qsv"); hevcs.Add("hevc_qsv"); h264s.Add("h264_qsv"); }
            else
            {
                av1s.AddRange(new string[] { "av1_nvenc", "av1_amf", "av1_qsv" });
                hevcs.AddRange(new string[] { "hevc_nvenc", "hevc_amf", "hevc_qsv" });
                h264s.AddRange(new string[] { "h264_nvenc", "h264_amf", "h264_qsv" });
            }

            if (choice.Contains("H.264") || choice.Contains("H264"))
            {
                foreach (string e in h264s) addIfAvail(e);
            }
            else if (choice.StartsWith("HEVC") || choice.Contains("H.265"))
            {
                foreach (string e in hevcs) addIfAvail(e);
                foreach (string e in av1s) addIfAvail(e);
                foreach (string e in h264s) addIfAvail(e);
            }
            else
            {
                // Auto & AV1: ALWAYS prioritize the GPU vendor's NEWEST hardware encoder first (AMD AMF / NVIDIA NVENC / Intel QSV: AV1 -> HEVC -> H.264)!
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

        private string _activeCaptureMode = "";
        public string ActiveCaptureMode { get { return _activeCaptureMode; } }

        private void BuildVideoCaptureAndCodecArgs(string encoder, string qualityMode, string resLabel, int fps, int captureMode, bool highQualityMode, out string videoInputArgs, out string videoCodecArgs, out string modeLabel)
        {
            bool isLow = (qualityMode ?? "").StartsWith("Sparsam", StringComparison.OrdinalIgnoreCase);
            bool isUltra = (qualityMode ?? "").StartsWith("Ultra", StringComparison.OrdinalIgnoreCase);
            bool isNvenc = encoder.EndsWith("_nvenc");
            bool isAmf = encoder.EndsWith("_amf");
            bool isQsv = encoder.EndsWith("_qsv");
            bool isCpu = (encoder == "libx264");

            Rectangle scr = Screen.PrimaryScreen.Bounds;
            bool isAutoRes = string.IsNullOrEmpty(resLabel) || resLabel.StartsWith("Auto");
            bool isOriginal = !isAutoRes && resLabel.StartsWith("Original");

            int targetH = 0;
            if (isAutoRes)
            {
                // On Ultra: NEVER downscale native monitor resolution (keeps full 1440p / 4K sharpness!).
                if (!isUltra && scr.Height > 1440) targetH = 1440;
            }
            else if (!isOriginal)
            {
                if (resLabel.Contains("1080")) targetH = 1080;
                else if (resLabel.Contains("720")) targetH = 720;
                else if (resLabel.Contains("1440")) targetH = 1440;
            }

            string pixOut = isCpu ? "yuv420p" : "nv12";

            // ULTRA = maximum Lanczos + full_chroma_int sharpness (no quality compromises!); Balanced = accurate bilinear; Low = fast
            string scaleFlags = isUltra ? "lanczos+accurate_rnd+full_chroma_int" : (isLow ? "fast_bilinear" : "bilinear+accurate_rnd");
            string scaleExpr;
            if (targetH > 0 && scr.Height > targetH)
                scaleExpr = string.Format("scale=-2:{0}:flags={1}:in_range=pc:out_color_matrix=bt709:out_range=tv,", targetH, scaleFlags);
            else if ((scr.Width % 2 != 0) || (scr.Height % 2 != 0))
                scaleExpr = string.Format("scale=trunc(iw/2)*2:trunc(ih/2)*2:flags={0}:in_range=pc:out_color_matrix=bt709:out_range=tv,", scaleFlags);
            else
                scaleExpr = string.Format("scale=in_range=pc:out_color_matrix=bt709:out_range=tv:flags={0},", scaleFlags);

            string normColor = "format=" + pixOut + ",setparams=color_primaries=bt709:color_trc=bt709:colorspace=bt709:range=tv";

            string vfChain = "";
            if (captureMode == 4 && (encoder == "av1_amf" || encoder == "hevc_amf") && targetH == 0 && (scr.Width % 2 == 0) && (scr.Height % 2 == 0))
            {
                // AMD GPU ZERO-COPY (native monitor resolution directly on GPU into AMD VCN encoder!)
                videoInputArgs = string.Format("-f lavfi -i \"gfxcapture=monitor_idx=0:max_framerate={0}:output_fmt=8bit\"", fps);
                vfChain = "";
                modeLabel = "AMD GPU Zero-Copy " + fps + " FPS (OBS)";
            }
            else if (captureMode == 0 && isNvenc && targetH == 0)
            {
                videoInputArgs = string.Format("-f lavfi -i \"ddagrab=output_idx=0:framerate={0}:draw_mouse=1:dup_frames=1:output_fmt=bgra\"", fps);
                vfChain = "";
                modeLabel = "NVIDIA GPU Zero-Copy";
            }
            else if (captureMode == 1)
            {
                videoInputArgs = string.Format("-f lavfi -i \"ddagrab=output_idx=0:framerate={0}:draw_mouse=1:dup_frames=1:output_fmt=bgra\"", fps);
                vfChain = "hwdownload,format=bgra," + scaleExpr + normColor;
                modeLabel = "DXGI " + fps + "-FPS Studio";
            }
            else if (captureMode == 2)
            {
                videoInputArgs = string.Format("-f lavfi -i \"gfxcapture=monitor_idx=0:max_framerate={0}:output_fmt=8bit\"", fps);
                vfChain = "hwdownload,format=bgra," + scaleExpr + normColor;
                modeLabel = "WGC " + fps + "-FPS Studio (OBS)";
            }
            else
            {
                videoInputArgs = string.Format("-f gdigrab -framerate {0} -draw_mouse 1 -i desktop", fps);
                vfChain = scaleExpr + normColor;
                modeLabel = "GDI 1:1 Original-Farben";
            }

            string colorTags = "-colorspace bt709 -color_primaries bt709 -color_trc bt709 -color_range tv ";
            int fThreads = Math.Max(2, Math.Min(8, Environment.ProcessorCount / 2));
            string vf = string.IsNullOrEmpty(vfChain) ? "" : ("-filter_threads " + fThreads + " -vf \"" + vfChain + "\" ");

            // ULTRA = ALWAYS maximum quality preset (ZERO resource-saving compromises!)
            string amfQ = isUltra ? "quality" : ((isLow || fps >= 90) ? "speed" : "balanced");

            // H.264 / HEVC AMF CQP (0..51 scale): Ultra 14/15 = razor-sharp visually lossless master quality, NO bitrate cap!
            string cqpI = isLow ? "24" : (isUltra ? "14" : "19");
            string cqpP = isLow ? "25" : (isUltra ? "15" : "20");

            // AV1 AMF CQP (0..255 qindex scale):
            // Ultra 28/32 = razor-sharp visually lossless studio quality (~45-65 Mbit/s at 1440p60 — zero smearing, crisp HUD & foliage!)
            // Balanced 52/58 = crisp ~25-35 Mbit/s; Sparsam 88/96 = compact
            string av1QpI = isLow ? "88" : (isUltra ? "28" : "52");
            string av1QpP = isLow ? "96" : (isUltra ? "32" : "58");
            string av1FallbackI = isLow ? "96" : (isUltra ? "36" : "60");
            string av1FallbackP = isLow ? "104" : (isUltra ? "40" : "66");

            if (encoder == "av1_amf")
            {
                videoCodecArgs = highQualityMode
                    ? (vf + "-c:v av1_amf -usage transcoding -quality " + amfQ + " -rc cqp -qp_i " + av1QpI + " -qp_p " + av1QpP + " " + colorTags)
                    : (vf + "-c:v av1_amf -usage transcoding -quality balanced -rc cqp -qp_i " + av1FallbackI + " -qp_p " + av1FallbackP + " " + colorTags);
                return;
            }
            if (encoder == "hevc_amf")
            {
                videoCodecArgs = highQualityMode
                    ? (vf + "-c:v hevc_amf -usage transcoding -quality " + amfQ + " -rc cqp -qp_i " + cqpI + " -qp_p " + cqpP + " " + colorTags)
                    : (vf + "-c:v hevc_amf -usage transcoding -quality balanced -rc cqp -qp_i " + (isUltra ? "16" : cqpI) + " -qp_p " + (isUltra ? "17" : cqpP) + " " + colorTags);
                return;
            }
            if (encoder == "h264_amf")
            {
                videoCodecArgs = highQualityMode
                    ? (vf + "-c:v h264_amf -usage transcoding -quality " + amfQ + " -profile:v high -bf 0 -rc cqp -qp_i " + cqpI + " -qp_p " + cqpP + " " + colorTags)
                    : (vf + "-c:v h264_amf -usage transcoding -quality balanced -bf 0 -rc cqp -qp_i " + (isUltra ? "16" : cqpI) + " -qp_p " + (isUltra ? "17" : cqpP) + " " + colorTags);
                return;
            }
            if (encoder == "av1_nvenc" || encoder == "hevc_nvenc" || encoder == "h264_nvenc")
            {
                // NVIDIA NVENC: On Ultra use p7 + hq + fullres multipass + ConstQP 15 (absolute maximum NVIDIA quality!)
                string cq = isLow ? "24" : (isUltra ? "15" : "19");
                if (isUltra)
                {
                    videoCodecArgs = highQualityMode
                        ? (vf + "-c:v " + encoder + " -preset p7 -tune hq -multipass fullres -rc constqp -qp 15 " + colorTags)
                        : (vf + "-c:v " + encoder + " -preset p6 -rc vbr -cq 15 -b:v 0 " + colorTags);
                }
                else
                {
                    string nvPreset = isLow ? "p4" : "p5";
                    string nvTune = isLow ? "ll" : "hq";
                    videoCodecArgs = highQualityMode
                        ? (vf + "-c:v " + encoder + " -preset " + nvPreset + " -tune " + nvTune + " -rc vbr -cq " + cq + " -b:v 0 " + colorTags)
                        : (vf + "-c:v " + encoder + " -b:v 35M " + colorTags);
                }
                return;
            }
            if (isQsv)
            {
                string qsvQ = isLow ? "25" : (isUltra ? "15" : "20");
                string qsvPreset = isLow ? "veryfast" : (isUltra ? "slow" : "medium");
                string br = isLow ? "16M" : (isUltra ? "75M" : "30M");
                videoCodecArgs = highQualityMode
                    ? (vf + "-c:v " + encoder + " -preset " + qsvPreset + " -global_quality " + qsvQ + " " + colorTags)
                    : (vf + "-c:v " + encoder + " -preset fast -b:v " + br + " " + colorTags);
                return;
            }

            string crf = isLow ? "24" : (isUltra ? "15" : "19");
            string x264Preset = isLow ? "ultrafast" : (isUltra ? "fast" : "veryfast");
            videoCodecArgs = vf + "-c:v libx264 -preset " + x264Preset + " -crf " + crf + " " + colorTags;
        }

        private List<int> GetCaptureModesForEncoder(string encoder, string resLabel, int capturePrefIdx)
        {
            List<int> modes = new List<int>();
            if (capturePrefIdx == 1)
            {
                // Forced GDI: 100% exact SDR desktop colors (same capture method as the very first TrueClose version!)
                modes.Add(3);
                modes.Add(2);
                modes.Add(1);
                return modes;
            }
            if (capturePrefIdx == 2)
            {
                // Forced DXGI ddagrab (best only on pure SDR monitors without Windows HDR / ACM)
                bool isNvenc = encoder.EndsWith("_nvenc");
                bool isAutoOrOrig = string.IsNullOrEmpty(resLabel) || resLabel.StartsWith("Auto") || resLabel.StartsWith("Original");
                if (isNvenc && isAutoOrOrig) modes.Add(0);
                modes.Add(1);
                modes.Add(2);
                modes.Add(3);
                return modes;
            }
            // Default (0 = Auto): Try AMD GPU Zero-Copy WGC first on AMD native resolution (0% CPU frame copy like OBS!),
            // then WGC Studio (fast_bilinear), then GDI, then DXGI fallback.
            bool isAmfZeroCopyOk = (encoder == "av1_amf" || encoder == "hevc_amf");
            bool isNativeRes = string.IsNullOrEmpty(resLabel) || resLabel.StartsWith("Auto") || resLabel.StartsWith("Original");
            if (isAmfZeroCopyOk && isNativeRes) modes.Add(4);
            modes.Add(2);
            modes.Add(3);
            modes.Add(1);
            return modes;
        }

        private string BuildAudioArgs(string sysAudioDev, string micDev, string audioQualityMode, WasapiLoopbackPipe wasapiPipe, int sysVolPct, int micVolPct, out string mapArgs, out bool hasAudio, out string audioSummary)
        {
            bool useWasapi = (wasapiPipe != null && wasapiPipe.StartedOk);
            bool isWasapiLabel = !string.IsNullOrEmpty(sysAudioDev) && (sysAudioDev == WasapiSystemAudioLabel || sysAudioDev.StartsWith("[WASAPI] "));
            bool hasDshowSys = !useWasapi && !isWasapiLabel && !string.IsNullOrEmpty(sysAudioDev) && !sysAudioDev.StartsWith("Kein Audio");
            bool hasMic = (micVolPct > 0) && !string.IsNullOrEmpty(micDev) && !micDev.StartsWith("Kein Audio") && !string.Equals(sysAudioDev, micDev, StringComparison.OrdinalIgnoreCase);

            bool isFlac = (audioQualityMode ?? "").IndexOf("FLAC", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isStandard = (audioQualityMode ?? "").IndexOf("192", StringComparison.OrdinalIgnoreCase) >= 0;

            int wasapiCh = useWasapi ? wasapiPipe.Channels : 2;
            int wasapiSr = useWasapi ? wasapiPipe.SampleRate : 48000;
            int outSr = (wasapiSr >= 48000 && wasapiSr <= 96000) ? wasapiSr : 48000;
            string chLayoutFlag = (wasapiCh == 8) ? "-channel_layout 7.1 " : ((wasapiCh == 6) ? "-channel_layout 5.1 " : "");
            string sysGainStr = (Math.Max(0, Math.Min(200, sysVolPct)) / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);
            string micGainStr = (Math.Max(0, Math.Min(200, micVolPct)) / 100.0).ToString("0.00", System.Globalization.CultureInfo.InvariantCulture);

            List<string> inputs = new List<string>();
            bool firstIsMicOnly = false;
            if (useWasapi)
                inputs.Add(string.Format("-f f32le -ar {0} -ac {1} {2}-i \"\\\\.\\pipe\\{3}\"", wasapiSr, wasapiCh, chLayoutFlag, wasapiPipe.PipeName));
            else if (hasDshowSys)
                inputs.Add(string.Format("-f dshow -audio_buffer_size 30 -rtbufsize 128M -i audio=\"{0}\"", sysAudioDev));

            if (hasMic)
            {
                if (inputs.Count == 0) firstIsMicOnly = true;
                inputs.Add(string.Format("-f dshow -audio_buffer_size 30 -rtbufsize 128M -i audio=\"{0}\"", micDev));
            }

            hasAudio = (inputs.Count > 0);
            audioSummary = "AUS";
            if (!hasAudio) { mapArgs = "-an"; return ""; }

            if (inputs.Count == 1)
            {
                string singleGainFilter = "";
                if (firstIsMicOnly) singleGainFilter = ",volume=" + micGainStr;
                else if (!useWasapi && sysVolPct != 100) singleGainFilter = ",volume=" + sysGainStr;
                string trackTag = firstIsMicOnly ? string.Format("Mic {0}%", micVolPct) : string.Format("PC {0}%", sysVolPct);

                if (isFlac)
                {
                    mapArgs = string.Format("-map 0:v -map 1:a -af \"aresample=async=1:first_pts=0{0}\" -c:a flac -compression_level 1 -ar {1}", singleGainFilter, outSr);
                    audioSummary = string.Format("FLAC ({0}, {1} kHz)", trackTag, outSr / 1000);
                }
                else
                {
                    string aBitrate = isStandard ? "192k" : "320k";
                    mapArgs = string.Format("-map 0:v -map 1:a -af \"aresample=async=1:first_pts=0{0}\" -c:a aac -b:a {1} -ar {2}", singleGainFilter, aBitrate, outSr);
                    audioSummary = string.Format("AAC {0} ({1})", aBitrate, trackTag);
                }
                return inputs[0] + " ";
            }

            string sysVolExpr = (!useWasapi && sysVolPct != 100) ? (",volume=" + sysGainStr) : "";
            string mixFilter = string.Format(
                "[1:a]aresample=async=1000:min_hard_comp=0.100000:first_pts=0,aformat=sample_rates={0}:channel_layouts=stereo{1}[sys];" +
                "[2:a]aresample=async=1000:min_hard_comp=0.100000:first_pts=0,aformat=sample_rates={0}:channel_layouts=stereo,volume={2}[mic];" +
                "[sys][mic]amix=inputs=2:duration=longest:dropout_transition=0:normalize=0[aout]",
                outSr, sysVolExpr, micGainStr
            );

            if (isFlac)
            {
                mapArgs = string.Format("-filter_complex \"{0}\" -map 0:v -map \"[aout]\" -c:a flac -compression_level 1 -ar {1}", mixFilter, outSr);
                audioSummary = string.Format("FLAC (PC {0}% + Mic {1}%)", sysVolPct, micVolPct);
            }
            else
            {
                string aBitrate = isStandard ? "192k" : "320k";
                mapArgs = string.Format("-filter_complex \"{0}\" -map 0:v -map \"[aout]\" -c:a aac -b:a {1} -ar {2}", mixFilter, aBitrate, outSr);
                audioSummary = string.Format("AAC {0} (PC {1}% + Mic {2}%)", aBitrate, sysVolPct, micVolPct);
            }
            return string.Join(" ", inputs.ToArray()) + " ";
        }

        private string _activeAudioSummary = "-";
        private bool _replayUsesFlac;
        private string _lastFfmpegArgs = "-";
        private string _lastRecordingSummary = "-";
        private readonly List<string> _lastFfmpegLines = new List<string>();
        public string ActiveAudioSummary { get { return _activeAudioSummary; } }
        public string LastFfmpegArgs { get { lock (_lock) { return _lastFfmpegArgs; } } }
        public string LastRecordingSummary { get { lock (_lock) { return _lastRecordingSummary; } } }
        public List<string> GetLastFfmpegLogTail()
        {
            lock (_lock) { return new List<string>(_lastFfmpegLines); }
        }

        private Process TrySpawnFfmpegVerified(string ffmpegPath, string args, out string stderrOut)
        {
            stderrOut = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(ffmpegPath, args);
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                psi.RedirectStandardInput = true; psi.RedirectStandardError = true;
                Process pr = Process.Start(psi);
                try { pr.PriorityClass = ProcessPriorityClass.AboveNormal; } catch { }

                lock (_lock)
                {
                    _lastFfmpegArgs = args;
                    _lastFfmpegLines.Clear();
                }
                StringBuilder errBuf = new StringBuilder();
                pr.ErrorDataReceived += delegate(object s, DataReceivedEventArgs e)
                {
                    if (!string.IsNullOrEmpty(e.Data))
                    {
                        if (errBuf.Length < 1200) errBuf.AppendLine(e.Data);
                        if (DiagnosticsManager.DevModeEnabled)
                        {
                            lock (_lock)
                            {
                                _lastFfmpegLines.Add(e.Data);
                                if (_lastFfmpegLines.Count > 15) _lastFfmpegLines.RemoveAt(0);
                            }
                        }
                    }
                };
                pr.BeginErrorReadLine();

                if (pr.WaitForExit(1150))
                {
                    stderrOut = errBuf.ToString().Trim();
                    try { pr.Dispose(); } catch { }
                    return null;
                }
                return pr;
            }
            catch (Exception ex) { stderrOut = ex.Message; return null; }
        }

        public string StartReplayBuffer(string ffmpegPath, string gpuName, string forcedEncoder, int bufferSec, int fps, string resLabel, string qualityMode, string sysAudioDev, string micDev, string audioQualityMode, int capturePrefIdx, int sysVolPct, int micVolPct, string wasapiDeviceId)
        {
            string _prevDir; StopDirectRecording(out _prevDir);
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

            int segLen = 4;
            int wrapCount = Math.Max(10, (_bufferSeconds / segLen) + 4);
            string outPattern = Path.Combine(_bufferDir, "seg_%04d.mkv");
            bool wantWasapi = !string.IsNullOrEmpty(sysAudioDev) && (sysAudioDev == WasapiSystemAudioLabel || sysAudioDev.StartsWith("[WASAPI] "));
            bool usesFlac = (audioQualityMode ?? "").IndexOf("FLAC", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasMic = (micVolPct > 0) && !string.IsNullOrEmpty(micDev) && !micDev.StartsWith("Kein Audio");
            bool keepSurround = usesFlac && !hasMic;

            List<string> encoders = DetectAvailableEncoders(ffmpegPath, gpuName, forcedEncoder);
            string lastErr = "";

            foreach (string enc in encoders)
            {
                foreach (int capMode in GetCaptureModesForEncoder(enc, resLabel, capturePrefIdx))
                {
                    bool[] hqTries = (enc == "libx264") ? new bool[] { true } : new bool[] { true, false };
                    foreach (bool hqMode in hqTries)
                    {
                        WasapiLoopbackPipe pipe = null;
                        if (wantWasapi)
                        {
                            pipe = new WasapiLoopbackPipe(keepSurround, wasapiDeviceId, sysVolPct / 100.0f);
                            if (!pipe.Start()) { pipe.Dispose(); pipe = null; }
                        }

                        string mapArgs; bool hasAud; string audSum;
                        string audioIn = BuildAudioArgs(sysAudioDev, micDev, audioQualityMode, pipe, sysVolPct, micVolPct, out mapArgs, out hasAud, out audSum);
                        string vidIn; string vCodec; string mLabel;
                        BuildVideoCaptureAndCodecArgs(enc, qualityMode, resLabel, fps, capMode, hqMode, out vidIn, out vCodec, out mLabel);

                        string args = string.Format(
                            "-hide_banner -loglevel error {0} {1}{2} {3} -fps_mode cfr -r {4} -g {5} -max_interleave_delta 0 -max_muxing_queue_size 4096 -f segment -segment_format matroska -segment_time {6} -segment_wrap {7} -reset_timestamps 1 \"{8}\"",
                            vidIn, audioIn, vCodec, mapArgs, fps, fps * 2, segLen, wrapCount, outPattern
                        );
                        string err;
                        Process pr = TrySpawnFfmpegVerified(ffmpegPath, args, out err);
                        if (pr != null)
                        {
                            lock (_lock)
                            {
                                _replayProc = pr; _replayAudioPipe = pipe; _replayActive = true;
                                _activeEncoder = enc + " [" + mLabel + "]"; _activeCaptureMode = mLabel;
                                _hasActiveAudio = hasAud; _activeAudioSummary = audSum; _replayUsesFlac = usesFlac;
                                _replayWatch.Reset(); _replayWatch.Start();
                            }
                            DiagnosticsManager.Record("ClipRecorder", "Replay-Puffer aktiv (" + _activeEncoder + ", hq=" + hqMode + ", " + audSum + ", " + _bufferSeconds + "s)");
                            return null;
                        }
                        if (pipe != null) pipe.Dispose();
                        lastErr = enc + "(" + mLabel + "): " + err;
                        DiagnosticsManager.Record("ClipRecorder", "Encoder-Versuch fehlgeschlagen: " + lastErr);
                    }
                }
            }

            return "Replay-Puffer konnte nicht gestartet werden (" + (lastErr.Length > 200 ? lastErr.Substring(0, 200) : lastErr) + ").";
        }

        public void StopReplayBuffer()
        {
            Process p = null; WasapiLoopbackPipe pipe = null;
            lock (_lock) { _replayActive = false; _replayWatch.Stop(); p = _replayProc; _replayProc = null; pipe = _replayAudioPipe; _replayAudioPipe = null; }
            if (pipe != null) pipe.RequestStop();
            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        try { p.StandardInput.WriteLine("q"); p.StandardInput.Flush(); p.StandardInput.Close(); } catch { }
                        if (!p.WaitForExit(4000)) p.Kill();
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            if (pipe != null) pipe.WaitExit(1500);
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
                lock (_lock)
                {
                    if (_replayProc != null && _replayProc.HasExited)
                        return "Replay-Puffer wurde unerwartet beendet — bitte einmal stoppen und neu starten.";
                }

                FileInfo[] allSegs = new DirectoryInfo(_bufferDir).GetFiles("seg_*.mkv")
                    .Where(f => f.Length > 4096)
                    .OrderBy(f => f.LastWriteTimeUtc)
                    .ToArray();

                if (allSegs.Length == 0)
                    return "Puffer sammelt noch die ersten Sekunden — warte kurz (5 Sek.) und drücke erneut Strg+Alt+R.";

                int usableCount = allSegs.Length > 1 ? allSegs.Length - 1 : 1;
                int maxNeeded = Math.Max(1, _bufferSeconds / 4);
                int skip = Math.Max(0, usableCount - maxNeeded);
                List<FileInfo> chosen = allSegs.Skip(skip).Take(usableCount - skip).ToList();

                string listFileName = "concat_" + DateTime.UtcNow.Ticks + ".txt";
                string listFileFull = Path.Combine(_bufferDir, listFileName);
                StringBuilder sb = new StringBuilder();
                foreach (FileInfo fi in chosen) sb.AppendLine("file '" + fi.Name.Replace("'", "'\\''") + "'");
                File.WriteAllText(listFileFull, sb.ToString(), new UTF8Encoding(false));

                string baseName = "Clip_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
                string targetFile = Path.Combine(ClipsOutputDir, baseName + (_replayUsesFlac ? ".mkv" : ".mp4"));
                string fastFlag = _replayUsesFlac ? "" : " -movflags +faststart";
                string args = string.Format("-hide_banner -loglevel error -fflags +genpts -f concat -safe 0 -i \"{0}\" -c copy{1} \"{2}\"", listFileName, fastFlag, targetFile);

                string concatErr = "";
                ProcessStartInfo psi = new ProcessStartInfo(ffmpegPath, args);
                psi.WorkingDirectory = _bufferDir;
                psi.CreateNoWindow = true; psi.UseShellExecute = false; psi.RedirectStandardError = true;
                using (Process pr = Process.Start(psi))
                {
                    concatErr = pr.StandardError.ReadToEnd();
                    pr.WaitForExit(35000);
                }

                if ((!File.Exists(targetFile) || new FileInfo(targetFile).Length <= 10000) && !_replayUsesFlac)
                {
                    try { if (File.Exists(targetFile)) File.Delete(targetFile); } catch { }
                    targetFile = Path.Combine(ClipsOutputDir, baseName + ".mkv");
                    string mkvArgs = string.Format("-hide_banner -loglevel error -fflags +genpts -f concat -safe 0 -i \"{0}\" -c copy \"{1}\"", listFileName, targetFile);
                    ProcessStartInfo psi2 = new ProcessStartInfo(ffmpegPath, mkvArgs);
                    psi2.WorkingDirectory = _bufferDir;
                    psi2.CreateNoWindow = true; psi2.UseShellExecute = false; psi2.RedirectStandardError = true;
                    using (Process pr2 = Process.Start(psi2))
                    {
                        concatErr = pr2.StandardError.ReadToEnd();
                        pr2.WaitForExit(35000);
                    }
                }

                try { File.Delete(listFileFull); } catch { }
                if (File.Exists(targetFile) && new FileInfo(targetFile).Length > 10000) { savedPath = targetFile; return null; }
                string shortErr = (concatErr ?? "").Trim();
                if (shortErr.Length > 140) shortErr = shortErr.Substring(0, 140);
                return "Clip konnte nicht zusammengefügt werden" + (shortErr.Length > 0 ? (": " + shortErr) : ".");
            }
            catch (Exception ex) { return "Clip-Fehler: " + ex.Message; }
        }

        public string StartDirectRecording(string ffmpegPath, string gpuName, string forcedEncoder, int fps, string resLabel, string qualityMode, string sysAudioDev, string micDev, string audioQualityMode, int capturePrefIdx, int sysVolPct, int micVolPct, string wasapiDeviceId)
        {
            StopReplayBuffer();
            string _oldSaved;
            StopDirectRecording(out _oldSaved);
            if (string.IsNullOrEmpty(ffmpegPath) || !File.Exists(ffmpegPath))
                return "Aufnahme-Engine noch nicht installiert.";

            bool usesFlac = (audioQualityMode ?? "").IndexOf("FLAC", StringComparison.OrdinalIgnoreCase) >= 0;
            bool hasMic = (micVolPct > 0) && !string.IsNullOrEmpty(micDev) && !micDev.StartsWith("Kein Audio");
            bool keepSurround = usesFlac && !hasMic;
            string stamp = DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss");
            string finalPath = Path.Combine(ClipsOutputDir, "Aufnahme_" + stamp + (usesFlac ? ".mkv" : ".mp4"));
            // OBS-TRICK: Always record to crash-safe Matroska (.mkv), then remux losslessly to .mp4 in <1s on stop!
            string rawMkvPath = usesFlac ? finalPath : Path.Combine(ClipsOutputDir, "Aufnahme_" + stamp + "_rec.mkv");
            bool wantWasapi = !string.IsNullOrEmpty(sysAudioDev) && (sysAudioDev == WasapiSystemAudioLabel || sysAudioDev.StartsWith("[WASAPI] "));

            List<string> encoders = DetectAvailableEncoders(ffmpegPath, gpuName, forcedEncoder);
            string lastErr = "";

            foreach (string enc in encoders)
            {
                foreach (int capMode in GetCaptureModesForEncoder(enc, resLabel, capturePrefIdx))
                {
                    bool[] hqTries = (enc == "libx264") ? new bool[] { true } : new bool[] { true, false };
                    foreach (bool hqMode in hqTries)
                    {
                        WasapiLoopbackPipe pipe = null;
                        if (wantWasapi)
                        {
                            pipe = new WasapiLoopbackPipe(keepSurround, wasapiDeviceId, sysVolPct / 100.0f);
                            if (!pipe.Start()) { pipe.Dispose(); pipe = null; }
                        }

                        string mapArgs; bool hasAud; string audSum;
                        string audioIn = BuildAudioArgs(sysAudioDev, micDev, audioQualityMode, pipe, sysVolPct, micVolPct, out mapArgs, out hasAud, out audSum);
                        string vidIn; string vCodec; string mLabel;
                        BuildVideoCaptureAndCodecArgs(enc, qualityMode, resLabel, fps, capMode, hqMode, out vidIn, out vCodec, out mLabel);

                        string args = string.Format(
                            "-y -hide_banner -loglevel error {0} {1}{2} {3} -fps_mode cfr -r {4} -g {5} -max_interleave_delta 0 -max_muxing_queue_size 4096 -f matroska \"{6}\"",
                            vidIn, audioIn, vCodec, mapArgs, fps, fps * 2, rawMkvPath
                        );
                        string err;
                        Process pr = TrySpawnFfmpegVerified(ffmpegPath, args, out err);
                        if (pr != null)
                        {
                            lock (_lock)
                            {
                                _directProc = pr; _directAudioPipe = pipe; _directActive = true;
                                _directOutPath = rawMkvPath; _directFinalPath = finalPath; _directFfmpegPath = ffmpegPath; _directUsesFlac = usesFlac;
                                _activeEncoder = enc + " [" + mLabel + "]"; _activeCaptureMode = mLabel;
                                _hasActiveAudio = hasAud; _activeAudioSummary = audSum;
                                _directWatch.Reset(); _directWatch.Start();
                            }
                            DiagnosticsManager.Record("ClipRecorder", "Normalaufnahme aktiv (" + _activeEncoder + ", hq=" + hqMode + ", " + audSum + ")");
                            return null;
                        }
                        if (pipe != null) pipe.Dispose();
                        try { if (File.Exists(rawMkvPath)) File.Delete(rawMkvPath); } catch { }
                        lastErr = enc + "(" + mLabel + "): " + err;
                        DiagnosticsManager.Record("ClipRecorder", "Aufnahme-Encoder fehlgeschlagen: " + lastErr);
                    }
                }
            }
            return "Aufnahme konnte nicht gestartet werden (" + (lastErr.Length > 200 ? lastErr.Substring(0, 200) : lastErr) + ").";
        }

        public void StopDirectRecording(out string savedPath)
        {
            savedPath = null;
            Process p = null; WasapiLoopbackPipe pipe = null;
            string rawMkv = null; string finalTarget = null; string ff = null; bool usesFlac = false;
            lock (_lock)
            {
                _directActive = false;
                _directWatch.Stop();
                p = _directProc; _directProc = null;
                pipe = _directAudioPipe; _directAudioPipe = null;
                rawMkv = _directOutPath; _directOutPath = null;
                finalTarget = _directFinalPath; _directFinalPath = null;
                ff = _directFfmpegPath;
                usesFlac = _directUsesFlac;
            }

            if (p != null)
            {
                try
                {
                    if (!p.HasExited)
                    {
                        // Step 1: Send clean 'q' to FFmpeg FIRST while audio pipe is still flowing!
                        try { p.StandardInput.WriteLine("q"); p.StandardInput.Flush(); p.StandardInput.Close(); } catch { }
                        if (!p.WaitForExit(2500))
                        {
                            // Step 2: Signal audio pipe EOF so FFmpeg exits cleanly without deadlock
                            if (pipe != null) pipe.RequestStop();
                            if (!p.WaitForExit(4500)) p.Kill();
                        }
                    }
                }
                catch { }
                finally { try { p.Dispose(); } catch { } }
            }
            if (pipe != null) { pipe.RequestStop(); pipe.WaitExit(1500); }

            if (string.IsNullOrEmpty(rawMkv) || !File.Exists(rawMkv)) return;
            long rawLen = 0;
            try { rawLen = new FileInfo(rawMkv).Length; } catch { }
            if (rawLen <= 4096)
            {
                try { File.Delete(rawMkv); } catch { }
                return;
            }

            double recSec = Math.Max(0.1, _directWatch.Elapsed.TotalSeconds);
            Action<string> recordFinalStat = delegate(string fp)
            {
                try
                {
                    long bytes = new FileInfo(fp).Length;
                    double mb = bytes / 1048576.0;
                    double mbps = (bytes * 8.0) / (recSec * 1000000.0);
                    string s = string.Format("{0} | {1:F1} MB | {2:F1}s | Ø {3:F1} Mbit/s | {4}", Path.GetFileName(fp), mb, recSec, mbps, _activeEncoder);
                    lock (_lock) { _lastRecordingSummary = s; }
                    DiagnosticsManager.RecordDevSnapshot("REC_DONE", s);
                }
                catch { }
            };

            if (usesFlac || string.IsNullOrEmpty(finalTarget) || string.Equals(rawMkv, finalTarget, StringComparison.OrdinalIgnoreCase))
            {
                savedPath = rawMkv;
                recordFinalStat(savedPath);
                return;
            }

            // Step 3: Lossless instant MKV -> MP4 remux (<1s, stream copy, faststart!)
            if (!string.IsNullOrEmpty(ff) && File.Exists(ff))
            {
                try
                {
                    string remuxArgs = string.Format("-y -hide_banner -loglevel error -fflags +genpts -i \"{0}\" -c copy -movflags +faststart \"{1}\"", rawMkv, finalTarget);
                    ProcessStartInfo psi = new ProcessStartInfo(ff, remuxArgs);
                    psi.CreateNoWindow = true; psi.UseShellExecute = false;
                    using (Process rp = Process.Start(psi))
                    {
                        if (rp != null) rp.WaitForExit(30000);
                    }
                    if (File.Exists(finalTarget) && new FileInfo(finalTarget).Length > 4096)
                    {
                        try { File.Delete(rawMkv); } catch { }
                        savedPath = finalTarget;
                        recordFinalStat(savedPath);
                        return;
                    }
                }
                catch { }
            }

            // Fallback: keep the crash-safe MKV cleanly renamed so a recording is NEVER lost!
            string fallbackMkv = Path.ChangeExtension(finalTarget, ".mkv");
            try
            {
                if (File.Exists(fallbackMkv)) File.Delete(fallbackMkv);
                File.Move(rawMkv, fallbackMkv);
                savedPath = fallbackMkv;
            }
            catch { savedPath = rawMkv; }
            recordFinalStat(savedPath);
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
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) return null;
                List<string> candidates = new List<string>();
                Queue<KeyValuePair<string, int>> q = new Queue<KeyValuePair<string, int>>();
                q.Enqueue(new KeyValuePair<string, int>(dir, 0));
                HashSet<string> skipDirs = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
                {
                    "engine", "content", "saved", "redist", "_commonredist", "directx",
                    "shadercache", "movies", "audio", "sounds", "textures", "locales", "logs", "crashreportclient"
                };

                int visited = 0;
                while (q.Count > 0 && visited < 450)
                {
                    KeyValuePair<string, int> cur = q.Dequeue();
                    visited++;
                    try
                    {
                        foreach (string f in Directory.GetFiles(cur.Key, "*.exe", SearchOption.TopDirectoryOnly))
                            candidates.Add(f);
                    }
                    catch { }

                    if (cur.Value < 5)
                    {
                        try
                        {
                            string[] subs = Directory.GetDirectories(cur.Key);
                            // Prioritize Binaries / Win64 / bin / game folders first so UE4/UE5/Source games (e.g. Dead by Daylight) are found immediately!
                            Array.Sort(subs, delegate(string a, string b)
                            {
                                string la = (Path.GetFileName(a) ?? "").ToLowerInvariant();
                                string lb = (Path.GetFileName(b) ?? "").ToLowerInvariant();
                                int pa = (la == "binaries" || la == "win64" || la == "bin" || la == "win_x64" || la == "game") ? 0 : 1;
                                int pb = (lb == "binaries" || lb == "win64" || lb == "bin" || lb == "win_x64" || lb == "game") ? 0 : 1;
                                return pa.CompareTo(pb);
                            });
                            foreach (string sub in subs)
                            {
                                string sName = Path.GetFileName(sub);
                                if (!string.IsNullOrEmpty(sName) && !skipDirs.Contains(sName))
                                    q.Enqueue(new KeyValuePair<string, int>(sub, cur.Value + 1));
                            }
                        }
                        catch { }
                    }
                }

                string best = null; long bestScore = -1;
                foreach (string f in candidates)
                {
                    string fn = Path.GetFileName(f).ToLowerInvariant();
                    if (fn.Contains("unins") || fn.Contains("crash") || fn.Contains("setup") || fn.Contains("redist") ||
                        fn.Contains("dxsetup") || fn.Contains("easyanticheat") || fn.Contains("battleye") || fn.Contains("ueprereq") ||
                        fn.Contains("cefprocess") || fn.Contains("webhelper") || fn.Contains("vconsole") || fn.Contains("bootstrap") ||
                        fn.Contains("dotnet") || fn.Contains("vcredist") || fn.Contains("install")) continue;
                    long sz = 0; try { sz = new FileInfo(f).Length; } catch { }
                    long score = sz;
                    if (fn.Contains("-win64-shipping.exe") || fn.Contains("shipping.exe") || fn == "cs2.exe") score += 600000000L;
                    if (score > bestScore) { bestScore = score; best = f; }
                }
                return best;
            }
            catch { return null; }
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
            "iVBORw0KGgoAAAANSUhEUgAAAEAAAABACAMAAACdt4HsAAADAFBMVEUAAAArJy0YJTAsOUU0RVEtMzsVGyQqHCIXFhtNJy5I" +
            "SVEZNkgpFhstVmpVZHBuKTJMU1xRWmUud4xKMzg+Pj5qaG9UVVVzhZKWpa8oZnlveYUyh5lvMjqQOEMbRVeLmqRIHCSRMjxN" +
            "O0R9fX1tc3uKiJBrSFGPZ3A4lqilOUWpqK9NeY8qTGSSRVAxMzmHKzWwRlEbV3JHSE60yNIvDhM2i6prVFtvWmNwlaccMT0u" +
            "aoVMqMissrmtu8XU5Ovz9/kZSmRKt9KNlJzIxctFRkuranTNW2bP1NkzNTtOFBxvGSOOfIOV2OXM3OMrLDI8Q0tCR05EqLpV" +
            "xtlmOkKMWmWTc3vMU13vu8P///8PLEI3OT0uMjk0PENISk1RWmJZYmlMialKmbJljaONucmzV2TQ9fvo6OwdDBAAPz85PEQ6" +
            "Q0o5QUlOV1tLVVxaYmdUg5h1pbecsbyoiZKqqqq51+POp7AAAFU7AAAnKi03PEM2Pkg0PEMzO0Q7Q0s5Qks7UV4/f39DNzxG" +
            "O0BKTVNSW2NZYmlKaoZ1e4B3foZ6g4qUUlutfISrlJzPaHQVYoQ9Nzs/P386RkY6RUg9pLdCOj1GODxITGNLU1xSWmJaZ2db" +
            "ZG5VqqpXyeFpY2lyeoNveYF5gYlkqsSPytmknaO70dqz5/DFSVPHur/ausLlYWryhpQAAD8AAH8AVVUSXYUAf38bcZYkKTAy" +
            "OD04OEIkf6QzkJ89r8I5ssRQDRRIJCRMLUVIOz9IOkBGPUFDS1RITldMTGZIUFVOVV1XX2dRWmFWX2dVVapYYmVia3Vnb3dt" +
            "c3lweoN9hYt5gopjv9luwNRm09+GkJab4euS8PyhLDmrMDymTmKqVVW8VV6rbYGqf3+9j6C/v//Zho3Rl57XmqTieYLikJn/" +
            "qqrho7HrsLvnw8vg3eMAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA" +
            "AAAAAAAAAAAAAAAAAAAAAADWJwDyAAABAHRSTlMA/v7+/v3+/v7+/v/+//7//v7//QT+CP7+//7//////v///gP9/v/////+" +
            "////z////y7////////////////////8/1L///+O///////Njm3/////////Af80tckUdW3//////////wSDbrIkrCz/////" +
            "BP//AwSsOFFwsE/S/wSzjIrHjf9RdXH//////0QEFi7/TG7/zFEV1wP/D5LTyP////////////8EAgP/Av+fdRv//////wf/" +
            "kVt0ucYKYpsgjagDTrfLVqeApP///7///////wP//wb/BP//////A/////8AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAlPum" +
            "UAAACrtJREFUeNqNVwWXG0cSnu7pgR7WzI5mxFqtYEUrLTN5ec3MTLEds50Lx2FOLowXvtAxMzMzM/6Oqx5pnTjv/J7rvbVX" +
            "turrqq++qurmuMvYWfbHzqtPnPhW+HfwW5i7Ems72xa+0NbWduE5bgu3896fvPTSi1n32WfvOL6L+YfDLWDhlnDbZdwvPeSH" +
            "XmpZzou6hhEKWZYyHd5y2a827TmOu/vee3btvveFF370/ad+4EWjWSNkKQoB43ly846vHv/mt3etWbN799Nf+H8IZ7kTv0j5" +
            "fipruODnuiE42TCC8xXCC4LACzxAKa5rWF/r4r77Xv8t3N2+vywFYbvgYRnZ3DLIgIXRTIIIDMRiHwDmG++NoY27B043eDDw" +
            "ji4bmeoe8Zd5gbtxMRCIBIFBJMrtlyL8mfvxiJ+yBKJAzopX6p6b8rOh5veRICgWZASZBB+RiAh/KQKcXyr5um6wU6Ipv1SK" +
            "KrwaWAOCoSgW4UnjI0UKQ2hZ8m9h+fu6vc4gBsvac3msqkk9EovFeFStJuKUSuAHIUCIAqK/jyNFUNYsIbRxJ4A9Yv+8XIn6" +
            "IyU/pYO7bre3xyIRnWSc9esT9WqCIiQpLuMig+KzcZQRyDTXkNSWlhe9nKWvK+unun0jOqCDe/teW+eh/Hx/PxKQg2i8njAl" +
            "5FgKb/VXqbOJAjM372yq6ntZNyQYBjl17jRheSfb10aYMyAM3neAkcjypsVEWqOShvo2VOGTKCB+OiCyhdttQP0IKY/6JBLj" +
            "+cjaiG2z48EPZzIYYcyYMxNm3ZSkuEnzfZmgmvzRgIUWbhcD4C3goXOtzvMQvL6OgPKY9OCcZjFnTYnGkZgumlRRWFl4fnUA" +
            "EObWWAAgKF5WtUm7HYRu6+B9i2FYTAOMeUQTUD2E4kUJSkAYAOE/2Yxgt2KBk5X1IGw9FnDHUgLhsWMCJTkOYoVEUpyKEnwd" +
            "YVFQ0JEA4P3cnRZRkGG4UaCQeepQPp3pFtyVfEAhsGaalIUgQS0UQJUhrNVLACGi8NGQoWPdxkb33NjBgwfHVs55Kq8T1+Uz" +
            "SFo+NTX1n81vni+VFDluahkIDQtIWN1M4U6LV4xsFsT7WITH3lQ06g0MlEfHTqq6EurP5OnG8Tf6C4VCX1+p0CPRYpqioCuE" +
            "Y02A7xDB8jwjqcZiGLI4ldoaifXaldGxMnAhZGhhfMo0EwmzZ/n9PRqSzVaNZiAxER0LhHQNd1whrp+L2Ml2uxe0o+5P2b86" +
            "eHCP3r1ShyKi/KG5eHXz5rdrGx9Ia5KUqBXTreuZRtCO5pg7ZhDPj8Z021bX7lWhfKcH2les/GBZHeiGQij/fYBWN7/5drFw" +
            "xnEkLVFPm620ngEW0Kq2Ri/dEVK8nBFLtld4zAqYuuV0+TFAGNrqj/L8XKmntnnub/X8q85yaErQMrCQCIqz45FAR08bJORm" +
            "7aFIDPODmPDY90lKn1wxtsKe2O+PjqYTmw+dnzVzTi6nSUiUkNwKlACNonCUNUM4ZBEYdXoyFuGhOABgdHs6iQx3j/2ytzI6" +
            "RYv/Hn/jAOg3W8oDAEOgCRqHGYkRfzWEsCsELRqyoAdVjDFPsCqW56KYDL/cPb7C1pXEv8anNh6gmjvSd1gKACSpCDOJAQhH" +
            "AOA4jCorRNTOzxCCMQgQxsnAKFHX/nRg5fh+PfOn8bnCzIGFTGlGY/6OKCLaGgCAFG6EDO4AAJh3asTGgxjrwCMhyVMjlY8/" +
            "//K+sXEvOn5o+cyDtXjpzILEpMwAZNOEqcgAdoS58FMKG+U8hhkgYByCIHSyVfX9SO+6vQOHVo6N5woP/sZ89QxME5NKkgMC" +
            "ksxW1JjRfBfXpbDFpfA4omPGAaOBqFhNDQx9eq+XWnko5x74tZlbJskSNBMkIckaQCGFhSAAwNUwNBiAivnyWhtjVY+VYapi" +
            "9bSX7NznjY5kC+bC8hEkI40mqgAhx+vFtAYAhAFs4x5lbQsAgyohEWBxUIVWxupWr9vo3PPaWCraXaou5kuuhmAgmdDOImRC" +
            "000A4TqIIJhdwEEEYxGTRgpbvXPlh4bPjfmhUG70fH0xP9IPCmQpOAhSYBwspRC+mf0NPkM244AB6EQ9ea7cObniNR/2QCg3" +
            "cn7TYl+p2iRREiXNrLEBDyR2dHH/3CGwAUlglTAGCftRy91ltXdFtz+0R88U+nOlfxQX+h6optl+orKMpJqZsdigRB2wGm5k" +
            "AKDghhIFAMD6fg+rw6/4Q8PDlS/+9g/55X+dTWvumTgoiSJZhpamSn+gg+2gxKNQfQAgagCA4RMZ8PTB5LB/1/C6h6JRc3Ym" +
            "f/+DaZRxN1INqAT/dJHm+wUBavoVAPh6B4wGxA/pjMUAIOoRr2Lvv2vv5Efv8v3+xdkN+fur1HWyrsbaWQMdxTdYSJBRBzTj" +
            "R7jrWFegiD0Rgz4SAcPTo/vsV8q9wxO6T/jU+oV6Nf+XxH2uU4AzgQKt1awWFCgHejjYbVtWIRixpF1tn8DJCJOyMdD5sz17" +
            "JtVKKiTKSs75/KbqfX+vFZSMAxWkGi3SmQLbFKuad4ztkAMWYpCEvs4WsWqkJiaHeyd1wzMgIFmJ5s3Z+qa3Fjfm0wCwyayZ" +
            "+Zk+SmW06mwD4EbYnhjpttpuqyIWQz5vPz852Wl4J0FZoij3RfOLm2bfaqW59T2MgWK6XnCgHKgjcL+KO8YiwEwKMNRE4hNc" +
            "6dQnjOjJJGabVZI2uOsXTdNcgKF4mGoJ2M8WlFBGtzYBVrMZzXLHMVskqajh7dsHN7xyUoZJoYB00hvcQmFmprChsJHKZkJz" +
            "Q40dd2tzsTAAGUII8WpSJJXKkN3ba+u6KouD+MknWQPDYmxN1IuJeNyRaVrJCVANwLiNe18DAKooixhBCCJLGgcmyiIYz8uy" +
            "rMmQew+zw5omS31wPZAYwJeaEdwAk1SUQcWqKkba8UWD3QF/BGud6QdMAglolFKBycER5pcA2DQVAWAwMhHUQcXtSQiJbRlA" +
            "AMIlTU7XNcQgarTmwA1HlpDg3NYEWMNaEEO0JNmbFEXbFjsnMYs/SEKUmWna6+bhWisAFeP9DtVgOzh0CeAojBQAUId0vRKB" +
            "oW6DHgIWwDkSkUXWf5K0UEu0phGqxV0nnpYlWRDoEwHAx7ibBJgEIOLO3kqF1w2CO2MxnSUFP7EYtD8EDEOo1ZSUrOO4TsIE" +
            "QaOMRqeb9+UwaJlXPxvDnXBHE3gDbpoAYSchDLESAme434A7ddycApfOuNkTr1MLZHDh4gumA2o48bkY0MYkxa5papLdlO3I" +
            "IPQuWI1SeGoowW1J01pfpyBFp+udyzrraH2CUc9UIArBFU1NJnUdS+xy5SguXMGZPyOUFs0+JDmPc23vXNeBBkQYcfD/jZIS" +
            "C14phD0gFFj+HnOXAn8RacgC/y+/c91nCNdDHdhqA8qDIAIMeGeEQi5YKJigIL8AIMP8nwhkfNGuCRAaoaMgD1ZEzMatsPTm" +
            "kMCXfc4oIhIef++j6Sru0Q5WONj/gXDkRkegi9b81+BX1LHt3fEvIYTn4QAU+DTIEBuh4ECM6F02v/PS+Bv2YY57pqtrW9f0" +
            "TTccmf/EtSgQcyMXRt+1184fWTM9DV/o+sAVvaO3daClpmQb6GHuyqyNawve2NyHuD9eP7+9o2PVqo6O7fPT7FD28oaHd9sV" +
            "Ql0T4D3zyKcaj/XLPv//BzfrjuMeSreoAAAAAElFTkSuQmCC";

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

        private static byte[] _cachedPwaIcon192;
        private static byte[] _cachedPwaIcon512;

        public static byte[] GetPwaIconPngBytes(int size)
        {
            if (size <= 256 && _cachedPwaIcon192 != null) return _cachedPwaIcon192;
            if (size > 256 && _cachedPwaIcon512 != null) return _cachedPwaIcon512;
            int s = (size > 256) ? 512 : 192;
            try
            {
                using (Bitmap bmp = new Bitmap(s, s, PixelFormat.Format32bppArgb))
                {
                    using (Graphics g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.HighQuality;
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.Clear(Color.FromArgb(11, 14, 20));
                        Bitmap master = GetMasterLogoBitmap();
                        int pad = s / 7;
                        if (master != null)
                        {
                            g.DrawImage(master, new Rectangle(pad, pad, s - pad * 2, s - pad * 2));
                        }
                        else
                        {
                            using (Pen p = new Pen(AccentCyan, Math.Max(6f, s / 16f)))
                                g.DrawEllipse(p, pad, pad, s - pad * 2, s - pad * 2);
                        }
                    }
                    using (MemoryStream ms = new MemoryStream())
                    {
                        bmp.Save(ms, ImageFormat.Png);
                        byte[] data = ms.ToArray();
                        if (s == 192) _cachedPwaIcon192 = data; else _cachedPwaIcon512 = data;
                        return data;
                    }
                }
            }
            catch { return new byte[0]; }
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
                else if (kind == "AppleMusic")
                {
                    // Clean double music note for Apple Music
                    g.DrawLine(pen, cx - s * 0.35f, cy + s * 0.55f, cx - s * 0.35f, cy - s * 0.55f);
                    g.DrawLine(pen, cx + s * 0.55f, cy + s * 0.40f, cx + s * 0.55f, cy - s * 0.72f);
                    g.DrawLine(pen, cx - s * 0.35f, cy - s * 0.55f, cx + s * 0.55f, cy - s * 0.72f);
                    g.FillEllipse(brush, cx - s * 0.80f, cy + s * 0.32f, s * 0.52f, s * 0.42f);
                    g.FillEllipse(brush, cx + s * 0.10f, cy + s * 0.18f, s * 0.52f, s * 0.42f);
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
        private Color _fillColor = Theme.AccentBlue;
        private Color _hoverColor = Color.FromArgb(79, 146, 255);
        private Color _textColor = Color.White;
        public Color FillColor { get { return _fillColor; } set { if (_fillColor != value) { _fillColor = value; Invalidate(); } } }
        public Color HoverColor { get { return _hoverColor; } set { if (_hoverColor != value) { _hoverColor = value; Invalidate(); } } }
        public Color TextColor { get { return _textColor; } set { if (_textColor != value) { _textColor = value; Invalidate(); } } }
        public int CornerRadius;
        private bool _hover;
        private bool _pressed;

        public ModernButton()
        {
            CornerRadius = 8; Cursor = Cursors.Hand; Font = Theme.FontBold9;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        protected override void OnTextChanged(EventArgs e) { base.OnTextChanged(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); if (!Enabled) { _hover = false; _pressed = false; } Invalidate(); }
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
        public int AutoBgCleanIntervalSec;
        public bool GamingGuardEnabled;
        public bool AutoGamePriority;
        public bool AutoBoostOnGameStart;
        public bool AutoTimerResolution;
        public bool GamingFocusMode;
        public bool LaptopBatterySaver;
        public string AiProvider;
        public string AiModel;
        public string AiCustomEndpoint;
        public bool RemoteControlEnabled;
        public bool RemoteRequirePin;
        public string RemoteControlPin;
        public bool RemoteFirewallDone;
        public string TailscaleHttpsUrl;
        public int ClipDurationIdx;
        public int ClipResIdx;
        public int ClipFpsIdx;
        public int ClipEncoderIdx;
        public int ClipQualityIdx;
        public int ClipCaptureModeIdx;
        public int ClipAudioQualityIdx;
        public int ClipSysVolPct;
        public int ClipMicVolPct;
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
        public bool DevDiagnosticsUnlocked;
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
            AutoCloseEnabled = true; AutoKillSuspended = true; StrictTaskbarGuard = true; AutoBgCleanIntervalSec = 5;
            GamingGuardEnabled = true; AutoGamePriority = true; AutoBoostOnGameStart = true; AutoTimerResolution = true; GamingFocusMode = true; LaptopBatterySaver = true; AiProvider = "Gemini"; AiModel = "Auto"; AiCustomEndpoint = ""; RemoteControlEnabled = false; RemoteRequirePin = false; RemoteFirewallDone = false; TailscaleHttpsUrl = ""; ClipDurationIdx = 2; ClipResIdx = 0; ClipFpsIdx = 0; ClipEncoderIdx = 0; ClipQualityIdx = 1; ClipAudioQualityIdx = 0; ClipSysVolPct = 100; ClipMicVolPct = 120; RemoteControlPin = new Random().Next(100000, 999999).ToString(); ShowHudOverlay = true;
            HideHudInFullscreen = true; ShowToastNotifications = true;
            HudX = -1; HudY = -1; LifetimeFreedMB = 0; LifetimeKilledProcesses = 0;
            Whitelist = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            CustomGameExes = new List<string>();
            UpdateRepo = "";
            AutoCheckUpdates = true;
            DiagnosticsConsentAsked = false;
            DiagnosticsEnabled = false;
            DevDiagnosticsUnlocked = false;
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
                    else if (key == "AutoBgCleanIntervalSec") { int v; if (int.TryParse(val, out v)) s.AutoBgCleanIntervalSec = v; }
                    else if (key == "GamingGuardEnabled") s.GamingGuardEnabled = (val == "1");
                    else if (key == "AutoGamePriority") s.AutoGamePriority = (val == "1");
                    else if (key == "AutoBoostOnGameStart") s.AutoBoostOnGameStart = (val == "1");
                    else if (key == "AutoTimerResolution") s.AutoTimerResolution = (val == "1");
                    else if (key == "GamingFocusMode") s.GamingFocusMode = (val == "1");
                    else if (key == "LaptopBatterySaver") s.LaptopBatterySaver = (val == "1");
                    else if (key == "AiProvider" && val.Length > 0) s.AiProvider = val;
                    else if (key == "AiModel" && val.Length > 0) s.AiModel = (val.IndexOf("hydrogen", StringComparison.OrdinalIgnoreCase) >= 0 || val.IndexOf("carbon", StringComparison.OrdinalIgnoreCase) >= 0 || val.IndexOf("argon", StringComparison.OrdinalIgnoreCase) >= 0) ? "Auto" : val;
                    else if (key == "AiCustomEndpoint") s.AiCustomEndpoint = val;
                    else if (key == "RemoteControlEnabled") s.RemoteControlEnabled = (val == "1");
                    else if (key == "RemoteRequirePin") s.RemoteRequirePin = (val == "1");
                    else if (key == "RemoteControlPin" && val.Length >= 4) s.RemoteControlPin = val;
                    else if (key == "RemoteFirewallDone") s.RemoteFirewallDone = (val == "1");
                    else if (key == "TailscaleHttpsUrl") s.TailscaleHttpsUrl = val;
                    else if (key == "ClipDurationIdx") { int v; if (int.TryParse(val, out v)) s.ClipDurationIdx = v; }
                    else if (key == "ClipResIdx") { int v; if (int.TryParse(val, out v)) s.ClipResIdx = v; }
                    else if (key == "ClipFpsIdx") { int v; if (int.TryParse(val, out v)) s.ClipFpsIdx = v; }
                    else if (key == "ClipEncoderIdx") { int v; if (int.TryParse(val, out v)) s.ClipEncoderIdx = v; }
                    else if (key == "ClipQualityIdx") { int v; if (int.TryParse(val, out v)) s.ClipQualityIdx = v; }
                        else if (key == "ClipCaptureModeIdx") { int v; if (int.TryParse(val, out v)) s.ClipCaptureModeIdx = v; }
                    else if (key == "ClipAudioQualityIdx") { int v; if (int.TryParse(val, out v)) s.ClipAudioQualityIdx = v; }
                    else if (key == "ClipSysVolPct") { int v; if (int.TryParse(val, out v)) s.ClipSysVolPct = Math.Max(0, Math.Min(200, v)); }
                    else if (key == "ClipMicVolPct") { int v; if (int.TryParse(val, out v)) s.ClipMicVolPct = Math.Max(0, Math.Min(200, v)); }
                    else if (key == "ShowHudOverlay") s.ShowHudOverlay = (val == "1");
                    else if (key == "HideHudInFullscreen") s.HideHudInFullscreen = (val == "1");
                    else if (key == "ShowToastNotifications") s.ShowToastNotifications = (val == "1");
                    else if (key == "HudX") { int v; if (int.TryParse(val, out v)) s.HudX = v; }
                    else if (key == "HudY") { int v; if (int.TryParse(val, out v)) s.HudY = v; }
                    else if (key == "LifetimeFreedMB") { long v; if (long.TryParse(val, out v)) s.LifetimeFreedMB = v; }
                    else if (key == "LifetimeKilledProcesses") { int v; if (int.TryParse(val, out v)) s.LifetimeKilledProcesses = v; }
                    else if (key == "Whitelist" && val.Length > 0)
                    {
                        foreach (string wlItem in val.Split(new char[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
                        { string c = wlItem.Trim(); if (c.Length > 0) s.Whitelist.Add(c); }
                    }
                    else if (key == "CustomGameExes" && val.Length > 0)
                    {
                        foreach (string exeItem in val.Split(new char[] { '|' }, StringSplitOptions.RemoveEmptyEntries))
                        { string c = exeItem.Trim(); if (c.Length > 0) s.CustomGameExes.Add(c); }
                    }
                    else if (key == "UpdateRepo") s.UpdateRepo = val;
                    else if (key == "AutoCheckUpdates") s.AutoCheckUpdates = (val == "1");
                    else if (key == "DiagnosticsConsentAsked") s.DiagnosticsConsentAsked = (val == "1");
                    else if (key == "DiagnosticsEnabled") s.DiagnosticsEnabled = (val == "1");
                    else if (key == "DevDiagnosticsUnlocked") s.DevDiagnosticsUnlocked = (val == "1");
                    else if (key == "BrowserBgDisabled") s.BrowserBgDisabled = (val == "1");
                    else if (key == "WidgetsDisabled") s.WidgetsDisabled = (val == "1");
                    else if (key == "TaskbarEndTaskEnabled") s.TaskbarEndTaskEnabled = (val == "1");
                    else if (key == "GameDvrDisabled") s.GameDvrDisabled = (val == "1");
                    else if (key == "MouseAccelDisabled") s.MouseAccelDisabled = (val == "1");
                    else if (key.StartsWith("GLaunch_")) { int cnt; if (int.TryParse(val, out cnt)) s.GameLaunchCounts[key.Substring(8)] = cnt; }
                    else if (key.StartsWith("GLast_")) { s.GameLastPlayed[key.Substring(6)] = val; }
                    else if (key == "HighPriorityGames" && val.Length > 0)
                    {
                        foreach (string hpItem in val.Split(';'))
                        { string c = hpItem.Trim(); if (c.Length > 0) s.HighPriorityGames.Add(c); }
                    }
                    else if (key == "ConfirmedDrivers" && val.Length > 0)
                    {
                        foreach (string cdItem in val.Split('|'))
                        { string c = cdItem.Trim(); if (c.Length > 0) s.ConfirmedDrivers.Add(c); }
                    }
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
                lines.Add("AutoBgCleanIntervalSec=" + AutoBgCleanIntervalSec);
                lines.Add("GamingGuardEnabled=" + (GamingGuardEnabled ? "1" : "0"));
                lines.Add("AutoGamePriority=" + (AutoGamePriority ? "1" : "0"));
                lines.Add("AutoBoostOnGameStart=" + (AutoBoostOnGameStart ? "1" : "0"));
                lines.Add("AutoTimerResolution=" + (AutoTimerResolution ? "1" : "0"));
                lines.Add("GamingFocusMode=" + (GamingFocusMode ? "1" : "0"));
                lines.Add("LaptopBatterySaver=" + (LaptopBatterySaver ? "1" : "0"));
                lines.Add("AiProvider=" + (AiProvider ?? "Gemini"));
                lines.Add("AiModel=" + (AiModel ?? "gemini-2.5-flash"));
                lines.Add("AiCustomEndpoint=" + (AiCustomEndpoint ?? ""));
                lines.Add("RemoteControlEnabled=" + (RemoteControlEnabled ? "1" : "0"));
                lines.Add("RemoteRequirePin=" + (RemoteRequirePin ? "1" : "0"));
                lines.Add("RemoteControlPin=" + (RemoteControlPin ?? "482910"));
                lines.Add("RemoteFirewallDone=" + (RemoteFirewallDone ? "1" : "0"));
                if (!string.IsNullOrEmpty(TailscaleHttpsUrl)) lines.Add("TailscaleHttpsUrl=" + TailscaleHttpsUrl);
                lines.Add("ClipDurationIdx=" + ClipDurationIdx);
                lines.Add("ClipResIdx=" + ClipResIdx);
                lines.Add("ClipFpsIdx=" + ClipFpsIdx);
                lines.Add("ClipEncoderIdx=" + ClipEncoderIdx);
                lines.Add("ClipQualityIdx=" + ClipQualityIdx);
                lines.Add("ClipCaptureModeIdx=" + ClipCaptureModeIdx);
                lines.Add("ClipAudioQualityIdx=" + ClipAudioQualityIdx);
                lines.Add("ClipSysVolPct=" + ClipSysVolPct);
                lines.Add("ClipMicVolPct=" + ClipMicVolPct);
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
                lines.Add("DevDiagnosticsUnlocked=" + (DevDiagnosticsUnlocked ? "1" : "0"));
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
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key == null) return false;
                    string val = Convert.ToString(key.GetValue("TrueClose"));
                    if (string.IsNullOrEmpty(val)) return false;
                }
                using (RegistryKey appKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", false))
                {
                    if (appKey != null)
                    {
                        byte[] raw = appKey.GetValue("TrueClose") as byte[];
                        if (raw != null && raw.Length > 0 && raw[0] != 2 && raw[0] != 6) return false;
                    }
                }
                return true;
            }
            catch { return false; }
        }

        public static void SetAutostart(bool enable)
        {
            try
            {
                using (RegistryKey key = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                {
                    if (key != null)
                    {
                        if (enable) key.SetValue("TrueClose", "\"" + Application.ExecutablePath + "\" --minimized");
                        else if (key.GetValue("TrueClose") != null) key.DeleteValue("TrueClose", false);
                    }
                }
                if (enable)
                {
                    try
                    {
                        using (RegistryKey appKey = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", true))
                        {
                            if (appKey != null && appKey.GetValue("TrueClose") != null)
                                appKey.DeleteValue("TrueClose", false);
                        }
                    }
                    catch { }
                }
            }
            catch { }
        }

        public static void EnsureAutostartSynced(bool forceEnable)
        {
            try
            {
                bool hasKey = false;
                string curVal = "";
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key != null)
                    {
                        curVal = Convert.ToString(key.GetValue("TrueClose")) ?? "";
                        hasKey = !string.IsNullOrEmpty(curVal);
                    }
                }
                string wantVal = "\"" + Application.ExecutablePath + "\" --minimized";
                if (forceEnable || hasKey)
                {
                    if (!string.Equals(curVal, wantVal, StringComparison.OrdinalIgnoreCase) || !IsAutostartEnabled())
                        SetAutostart(true);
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
            try { using (RegistryKey feeds = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Feeds")) if (feeds != null) feeds.SetValue("ShellFeedsTaskbarViewMode", disable ? 2 : 0, RegistryValueKind.DWord); }
            catch { }
        }
    }

    enum AppStatus { Open, Game, Whitelisted, Suspended, Background, Bloat, SystemService }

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
        private readonly HashSet<string> _exactGameExeNames;
        private readonly HashSet<string> _launcherNames;
        private readonly Dictionary<string, string[]> _relatedGroups;
        private readonly string[] _familyPrefixes;

        private readonly Dictionary<IntPtr, TrackedWindow> _trackedWindows;
        private readonly Dictionary<string, PendingKill> _pendingKills;
        private readonly Dictionary<string, PendingKill> _deferredLauncherKills;
        private DateTime _lastGameSeenUtc;
        private readonly Dictionary<string, DateTime> _suspendedFirstSeen;
        private readonly Dictionary<uint, string> _pidPathCache;
        private class WatchedGameSession
        {
            public uint MainPid;
            public string MainName;
            public string GameRoot;
            public DateTime FirstSeenUtc;
            public DateTime WindowFirstSeenUtc;
            public bool HadLiveWindow;
            public DateTime WindowGoneSinceUtc;
            public DateTime MainExitedUtc;
        }

        private readonly HashSet<int> _boostedGamePids;
        private readonly Dictionary<uint, DateTime> _gamePidFirstSeenUtc = new Dictionary<uint, DateTime>();
        private readonly Dictionary<uint, WatchedGameSession> _watchedGameSessions = new Dictionary<uint, WatchedGameSession>();
        private readonly HashSet<string> _activeVerifiedKills;
        private readonly object _killLock = new object();

        private DateTime _lastSuspendedScanUtc;
        private DateTime _lastStrictSweepUtc;
        private DateTime _lastCacheClearUtc;

        public event EventHandler<KillEventArgs> ProcessAutoKilled;
        public event EventHandler<string> GameStartedAutoBoost;
        private bool _wasGameActivePrevTick;
        private string _activeGameName = "";
        private readonly Dictionary<uint, DateTime> _bgFirstSeenUtc = new Dictionary<uint, DateTime>();
        private readonly Dictionary<uint, DateTime> _unkillablePidUntilUtc = new Dictionary<uint, DateTime>();
        private readonly Dictionary<string, List<DateTime>> _recentAutoKillsByFamily = new Dictionary<string, List<DateTime>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, DateTime> _respawnCooldownUntilUtc = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _respawnTripCount = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<int> _ecoThrottledPids = new HashSet<int>();
        public int EcoThrottledCount { get { return _ecoThrottledPids.Count; } }
        public int ActiveRespawnCooldownCount { get { lock (_killLock) { DateTime now = DateTime.UtcNow; int c = 0; foreach (DateTime dt in _respawnCooldownUntilUtc.Values) if (now < dt) c++; return c; } } }
        public event EventHandler<string> RespawnCooldownTriggered;
        private DateTime _lastAutoRamTrimUtc = DateTime.MinValue;
        public bool IsGameActive { get { return _wasGameActivePrevTick; } }
        public string ActiveGameName { get { return _activeGameName; } }
        public bool IsTimerResolutionActive { get { return _timerResActive; } }
        public int FocusThrottledCount { get { return _focusThrottledPids.Count; } }
        public string GetDevEngineStateSummary()
        {
            return string.Format("GameActive={0} ({1}) | Timer05={2} | FocusThrottled={3} | EcoThrottled={4} | BoostedPids={5} | PendingKills={6} | DeferredLaunchers={7} | RespawnCooldowns={8}",
                _wasGameActivePrevTick, string.IsNullOrEmpty(_activeGameName) ? "-" : _activeGameName,
                _timerResActive, _focusThrottledPids.Count, _ecoThrottledPids.Count, _boostedGamePids.Count,
                _pendingKills.Count, _deferredLauncherKills.Count, ActiveRespawnCooldownCount);
        }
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
                "TrueClose", "ffmpeg", "explorer", "ApplicationFrameHost", "Taskmgr", "SystemSettings",
                "SearchHost", "SearchIndexer", "StartMenuExperienceHost", "ShellExperienceHost",
                "TextInputHost", "LockApp", "conhost", "WindowsTerminal", "cmd", "powershell", "pwsh",
                "MsMpEng", "NisSrv", "SecurityHealthSystray", "SecurityHealthService", "SecHealthUI",
                "audiodg", "ctfmon", "RuntimeBroker", "sihost", "spoolsv", "WmiPrvSE", "dllhost",
                "ShellHost", "SmartScreen", "PickerHost", "CredentialUIBroker", "taskhostw", "msedgewebview2",
                "dasHost", "AggregatorHost", "MoUsoCoreWorker", "TiWorker", "TrustedInstaller",
                "RadeonSoftware", "AMDRSServ", "AMDRSSrcExt", "cncmd", "amdow", "atieclxx", "atiesrxx",
                "AMDBugReportTool", "AMDUserExperience", "AMDInstallManager", "amdfendrsr", "AMDLink", "atiedxx", "RyzenMasterSDK", "AMDRyzenMaster",
                "nvcontainer", "NVDisplay.Container", "NVIDIA Share", "NVIDIA Overlay", "NVIDIA App", "NVIDIA Web Helper",
                "nvsphelper64", "nvsphelper", "NvTelemetryContainer", "NvBackend", "NvOAWrapperCache",
                "NVBroadcast", "NVIDIA Broadcast", "NVIDIA Broadcast UI", "FrameViewSDK", "PresentMon_x64",
                "nvnodejslauncher", "nvrla", "nvcplui", "nvtray", "nvxdsync", "nvvsvc", "nvstreamsvc", "nvstreamer",
                "igfxEM", "igfxHK", "igfxTray", "igfxCUIService", "igfxext", "IntelGraphicsSoftware", "ArcControl", "ArcControlAssist", "OneApp.IGCC.WinService", "IGCCTray", "IGCC", "PresentMonServer",
                "GameOverlayUI", "gameoverlayui64", "steamservice", "fossilize_replay", "vrserver", "vrcompositor", "vrmonitor",
                "EOSOverlayRenderer-Win64-Shipping", "EOSOverlayRenderer-Win32-Shipping", "EpicOnlineServicesUserHelper", "SocialClubHelper", "RockstarService",
                "GamingServices", "GamingServicesNet", "BEService", "BEService_x64", "BEDaisy", "EasyAntiCheat", "EasyAntiCheat_EOS",
                "vgc", "vgtray", "EAAntiCheat.GameService", "SGuard64", "SGuardSvc64", "SGuardUpdate64", "ACE-Tray", "ACE-Base", "ACE-Guard", "ACE-Service64", "AntiCheatExpert", "PnkBstrA", "PnkBstrB",
                "MozaPitHouse", "VRS", "VrsOne", "iCUE", "Corsair.Service", "LGHUB", "lghub_agent", "lghub_system_tray", "lghub_updater",
                "TRIGGERcmdAgent", "TRIGGERcmd", "AMDNoiseSuppression", "PresentMon-x64", "PresentMon", "corsaplay-media", "StreamDeck",
                "LogiLDA", "logi_download_assistant", "RtkAudUService", "NahimicSvc64", "NahimicSvc32",
                "NordVPN", "nordvpn-service", "tailscale-ipn", "tailscaled", "tailscale", "tailscale-gui", "tailscale-tray", "wireguard", "RtkAudUService64", "NahimicService", "OpenConsole", "TabTip", "DefenderSessionHelper", "CPUMetricsServer",
                "AMPLibraryAgent", "AMPDevicesAgent", "APSDaemon", "AppleMobileDeviceProcess", "AppleMobileDeviceService", "mDNSResponder", "WebKitNetworkProcess", "WebKitWebProcess", "WebKitGPUProcess", "AuthHost", "WWAHost", "WebViewHost", "TokenBroker", "UserOOBEBroker",
                "GCC", "ApCent", "GraphicsCardEngine", "GBT_DL_LIB", "EasyTuneEngineService", "RGBFusion", "GIGABYTEUpdateService",
                "ArmouryCrate", "ArmourySocketServer", "LightingService", "AsusCertService", "MSI.CentralServer", "CC_Engine_x64", "LEDKeeper2"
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
                "robloxplayerbeta", "bf2042", "valorant", "assettocorsa", "trainsimworld",
                "ac2-", "acevo", "beamng", "iracingsim", "lemansultimate", "eurotrucks2",
                "amtrucks", "flightsimulator", "rdr2", "gta5", "overwatch", "modernwarfare", "blackops", "javaw"
            };

            _exactGameExeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
            {
                "cod", "cs2", "bf6", "acs", "acc", "acr", "tsw"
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
                { "robloxplayerbeta", new string[] { "robloxplayerbeta", "robloxplayerlauncher", "robloxcrashhandler" } },
                { "robloxcrashhandler", new string[] { "robloxplayerbeta", "robloxplayerlauncher", "robloxcrashhandler" } },
                { "discord", new string[] { "discord", "discordsystemhelper", "discordptb", "discordcanary" } },
                { "discordsystemhelper", new string[] { "discord", "discordsystemhelper", "discordptb", "discordcanary" } },
                { "appletv", new string[] { "appletv", "amplibraryagent", "ampdevicesagent" } },
                { "applemusic", new string[] { "applemusic", "amplibraryagent", "ampdevicesagent" } },
                { "chatgpt", new string[] { "chatgpt", "chatgpthelper" } },
                { "claude", new string[] { "claude", "anthropicclaude" } },
                { "gemini", new string[] { "gemini", "geminiconnector", "geminiapplauncher", "geminicrashpadhandler" } },
                { "geminiconnector", new string[] { "gemini", "geminiconnector", "geminiapplauncher", "geminicrashpadhandler" } },
                { "geminiapplauncher", new string[] { "gemini", "geminiconnector", "geminiapplauncher", "geminicrashpadhandler" } },
                { "geminicrashpadhandler", new string[] { "gemini", "geminiconnector", "geminiapplauncher", "geminicrashpadhandler" } },
                { "widgets", new string[] { "widgets", "widgetservice" } },
                { "widgetservice", new string[] { "widgetservice", "widgets" } },
                { "phoneexperiencehost", new string[] { "phoneexperiencehost", "crossdeviceservice", "yourphone" } }
            };

            _familyPrefixes = new string[] { "spotify", "chatgpt", "claude", "gemini", "discord", "roblox", "epic", "ubisoft", "riotclient", "overwolf" };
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

        private bool IsPathUnderAnyRoot(string exePath, HashSet<string> roots)
        {
            if (string.IsNullOrEmpty(exePath) || roots == null || roots.Count == 0) return false;
            string low = exePath.ToLowerInvariant();
            foreach (string r in roots)
            {
                if (!string.IsNullOrEmpty(r) && low.StartsWith(r, StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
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
            if (lowerPath.Contains(@"\tailscale\")) return true;
            if (lowerPath.Contains(@"\nvidia corporation\") || lowerPath.Contains(@"\nvidia\")) return true;
            if (lowerPath.Contains(@"\amd\cnext\") || lowerPath.Contains(@"\amd\ati") || lowerPath.Contains(@"\program files\amd\") || lowerPath.Contains(@"\ati technologies\")) return true;
            if (lowerPath.Contains(@"\intel\graphics") || lowerPath.Contains(@"\intel\arc") || lowerPath.Contains(@"\intel\intel graphics")) return true;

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
            if (_exactGameExeNames.Contains(lowName)) return true;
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
            if (l == "discord" || l == "discordsystemhelper") return "Discord";
            if (l == "appletv") return "Apple TV";
            if (l == "applemusic") return "Apple Music";
            if (l == "appledevices") return "Apple Devices";
            if (l.StartsWith("chatgpt")) return "ChatGPT";
            if (l == "claude" || l == "anthropicclaude") return "Claude";
            if (l.StartsWith("gemini")) return "Gemini";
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
            if (lowName == "service" || lowName == "tbs_browser" || lowName.Contains("browser") || lowName.Contains("webhelper") ||
                lowName.Contains("cef") || lowName.Contains("launcher") || lowName.Contains("overlay") || lowName.Contains("anticheat") ||
                lowName.Contains("presentmon") || lowName.Contains("corsaplay") || lowName.Contains("video.ui") ||
                lowName.Contains("crash") || lowName.Contains("unins") || lowName.Contains("setup") ||
                lowName.Contains("updater") || lowName.Contains("helper") || lowName.Contains("installer") ||
                lowName.Contains("robloxstudio") || lowName.Contains("media.player") || lowName.Contains("mediaplayer") ||
                lowName == "vlc" || lowName == "mpv" || lowName == "wmplayer" || lowName == "photos" || lowName == "photosapp" || lowName.Contains("accountscontrol"))
                return false;
            return LooksLikeGame(procName, path);
        }

        private bool IsAntiCheatProtectedGame(string procName, string path)
        {
            string ln = (procName ?? "").ToLowerInvariant();
            string lp = (path ?? "").ToLowerInvariant();
            if (ln.Contains("deltaforce") || lp.Contains(@"\delta force\") || lp.Contains(@"\deltaforce\")) return true;
            if (ln.Contains("roblox")) return true;
            if (ln.Contains("valorant") || lp.Contains(@"\riot games\")) return true;
            if (ln.Contains("fortnite") || ln.Contains("r5apex") || ln.Contains("easyanticheat") || ln.Contains("battleye")) return true;
            if (ln == "cs2" || ln.Contains("bf2042") || ln == "bf6" || ln == "cod" || ln.Contains("modernwarfare") || ln.Contains("blackops")) return true;
            if (ln.Contains("rainbowsix") || ln.Contains("escapefromtarkov") || ln.Contains("bodycam") || ln.Contains("rustclient") || ln.Contains("pubg") || ln.Contains("tslgame")) return true;
            return false;
        }

        private bool IsGameCompanionProcess(string procName, string path)
        {
            if (string.IsNullOrEmpty(procName)) return false;
            string lowName = procName.ToLowerInvariant();
            if (lowName.Contains("gameoverlay") || lowName == "tbs_browser" || lowName == "df_launcher" || lowName == "deltaforcelauncher" || lowName == "unrealcefsubprocess") return true;
            if (lowName == "service")
            {
                if (string.IsNullOrEmpty(path) || LooksLikeGame(procName, path) || path.ToLowerInvariant().Contains("anti") || path.ToLowerInvariant().Contains("steam")) return true;
            }
            if (!string.IsNullOrEmpty(path) && LooksLikeGame(procName, path)) return true;
            return false;
        }

        private string GetGameBaseInstallRoot(string exePath)
        {
            if (string.IsNullOrEmpty(exePath)) return null;
            string low = exePath.ToLowerInvariant();
            string[] markers = new string[] { @"\steamapps\common\", @"\epic games\", @"\riot games\", @"\ea games\", @"\xboxgames\" };
            foreach (string mk in markers)
            {
                int idx = low.IndexOf(mk);
                if (idx >= 0)
                {
                    int start = idx + mk.Length;
                    int nextSlash = low.IndexOf('\\', start);
                    if (nextSlash > start) return low.Substring(0, nextSlash + 1);
                }
            }
            return GetDedicatedAppRoot(exePath);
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

            // 1. Check Steam's RunningAppID registry flag (verified below against live processes so stale keys after crashes don't stick forever!)
            bool steamRegSaysGame = IsSteamGameRunningByRegistry();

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

                string lowFs = (procName ?? "").ToLowerInvariant();
                bool isMediaOrTool = lowFs.Contains("media.player") || lowFs.Contains("mediaplayer") || lowFs.Contains("video.ui") ||
                                     lowFs.Contains("photos") || lowFs == "vlc" || lowFs == "mpv" || lowFs == "wmplayer" ||
                                     lowFs == "discord" || lowFs == "spotify" || lowFs == "trueclose" || lowFs.Contains("installer") || lowFs.Contains("studio") || lowFs.Contains("accountscontrol");
                if (IsRealGameProcess(procName, path) || (isFullscreenWin && !IsBrowser(procName) && !IsLauncherProcess(procName) && !isMediaOrTool))
                {
                    localGames.Add(procName); localGamePids.Add(pid); localGameActive = true;
                }
                return true;
            }, IntPtr.Zero);

            // 3. ALSO scan ALL running processes in snapshot for any active game (excluding idle tray processes like Roblox --launch-to-tray!)
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            bool steamProcessPresent = false;
            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (string.Equals(item.Name, "steam", StringComparison.OrdinalIgnoreCase)) steamProcessPresent = true;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (IsLauncherProcess(item.Name)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsRealGameProcess(item.Name, path))
                {
                    // Roblox stays alive in the tray (~170 MB) with NO window when --launch-to-tray is active -> do NOT lock Gaming-Mode 24/7!
                    if (string.Equals(item.Name, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase) && !localPids.Contains(item.Pid))
                    {
                        long rbxKb = NativeMethods.GetProcessWorkingSetKB(item.Pid);
                        if (rbxKb < 360 * 1024) continue;
                    }
                    localGameActive = true;
                    localGames.Add(item.Name);
                    localGamePids.Add(item.Pid);
                    localPids.Add(item.Pid);
                    localNames.Add(item.Name);
                    string gRoot = GetGameBaseInstallRoot(path);
                    if (!string.IsNullOrEmpty(gRoot)) localRoots.Add(gRoot);
                }
            }
            bool hasOpenSubLauncherWin = openNames.Contains("df_launcher") || openNames.Contains("delta_force_launcher");
            if (steamRegSaysGame && steamProcessPresent && (localGames.Count > 0 || hasOpenSubLauncherWin))
            {
                localGameActive = true;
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

                if (NativeMethods.IsServiceSessionProcess(item.Pid) || !NativeMethods.CanTerminateProcess(item.Pid)) continue;
                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (IsRealGameProcess(item.Name, path)) continue;
                if (gameActive && IsGameCompanionProcess(item.Name, path)) continue;

                string root = GetDedicatedAppRoot(path);
                if ((!string.IsNullOrEmpty(root) && openRoots.Contains(root)) || IsPathUnderAnyRoot(path, openRoots)) continue;
                string gRoot = GetGameBaseInstallRoot(path);
                if (!string.IsNullOrEmpty(gRoot) && openRoots.Contains(gRoot)) continue;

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

            // 2. Detect [X] closed windows (Alt-Tab & Game-safe: NEVER kill minimized/cloaked/still-open windows or games!)
            List<IntPtr> toRemove = new List<IntPtr>();
            foreach (KeyValuePair<IntPtr, TrackedWindow> kv in _trackedWindows)
            {
                IntPtr hWnd = kv.Key; TrackedWindow tw = kv.Value;
                if (currentlyQualifying.Contains(hWnd)) continue;
                if (NativeMethods.IsWindow(hWnd) && (NativeMethods.IsIconic(hWnd) || NativeMethods.IsWindowCloaked(hWnd) || NativeMethods.IsWindowVisible(hWnd))) continue;

                toRemove.Add(hWnd);
                if (IsRealGameProcess(tw.ProcessName, tw.ExePath) || IsGameCompanionProcess(tw.ProcessName, tw.ExePath)) continue;
                string lowTw = (tw.ProcessName ?? "").ToLowerInvariant();
                if (lowTw == "steamwebhelper" || lowTw == "df_launcher" || lowTw == "delta_force_launcher" || lowTw == "unrealcefsubprocess" || lowTw == "epicwebhelper" || lowTw == "riotclientservices") continue;
                if (settings.AutoCloseEnabled && !IsGroupProtected(tw.ProcessName, settings.Whitelist))
                {
                    if ((now - tw.FirstSeenUtc).TotalSeconds >= 1.2 && !_pendingKills.ContainsKey(tw.ProcessName))
                        _pendingKills[tw.ProcessName] = new PendingKill { ProcessName = tw.ProcessName, ExePath = tw.ExePath, DueUtc = now.AddMilliseconds(700), Reason = "Fenster [X] geschlossen" };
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
                string firstGame = gameNames.FirstOrDefault() ?? _activeGameName;
                if (!string.IsNullOrEmpty(firstGame)) _activeGameName = firstGame;
                if (!_wasGameActivePrevTick && gameNames.Count > 0)
                {
                    EventHandler<string> gh = GameStartedAutoBoost;
                    if (gh != null) gh(this, string.IsNullOrEmpty(firstGame) ? "Spiel" : firstGame);
                }
                _lastGameSeenUtc = now;
            }
            else
            {
                _activeGameName = "";
            }
            _wasGameActivePrevTick = anyGameActive;
            bool gameActiveOrJustExited = anyGameActive || ((now - _lastGameSeenUtc).TotalSeconds < 20.0);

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
                    if (IsRealGameProcess(pk.ProcessName, pk.ExePath) || IsGameCompanionProcess(pk.ProcessName, pk.ExePath)) continue;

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

            if (settings.AutoCloseEnabled) MonitorStuckGameExits(snap, gamePids, openPids, now);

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

            // ZERO-INTERFERENCE GAMING GUARD: While a game is running (or within 8s of Alt-Tab/exit),
            // pause background sweeps so overlays, anti-cheat helpers, GPU tools and Alt-Tab transitions NEVER crash!
            if (!gameActiveOrJustExited)
            {
                if (settings.AutoKillSuspended)
                    ScanSuspendedLightweight(snap, settings, now, openPids, openNames, openRoots, false);

                int sweepSec = settings.AutoBgCleanIntervalSec;
                if (settings.StrictTaskbarGuard && sweepSec > 0 && (now - _lastStrictSweepUtc).TotalSeconds >= sweepSec)
                {
                    _lastStrictSweepUtc = now;
                    RunStrictBackgroundSweepLightweight(snap, settings, openPids, openNames, openRoots, false);
                    if ((now - _lastAutoRamTrimUtc).TotalSeconds >= 90.0)
                {
                    NativeMethods.MEMORYSTATUSEX curMem = NativeMethods.GetMemoryInfo();
                        if (curMem.dwMemoryLoad >= 55)
                        {
                            _lastAutoRamTrimUtc = now;
                            ThreadPool.QueueUserWorkItem(delegate(object st) { int tc; long b; long a; BoostWorkingSetRam(out tc, out b, out a); });
                        }
                    }
                }
            }
        }

        private HashSet<uint> CollectAllPidsWithAnyWindow()
        {
            HashSet<uint> pids = new HashSet<uint>();
            NativeMethods.EnumWindows(delegate(IntPtr hWnd, IntPtr lParam)
            {
                if (!NativeMethods.IsWindow(hWnd)) return true;
                // Count visible OR minimized OR cloaked windows with a real title or size (protects Alt-Tab / minimized games 100%!)
                bool visibleOrMin = NativeMethods.IsWindowVisible(hWnd) || NativeMethods.IsIconic(hWnd) || NativeMethods.IsWindowCloaked(hWnd);
                if (!visibleOrMin) return true;
                NativeMethods.RECT r;
                if (NativeMethods.GetWindowRect(hWnd, out r))
                {
                    if ((r.Right - r.Left) < 60 && (r.Bottom - r.Top) < 60 && !NativeMethods.IsIconic(hWnd)) return true;
                }
                uint pid;
                NativeMethods.GetWindowThreadProcessId(hWnd, out pid);
                if (pid > 4) pids.Add(pid);
                return true;
            }, IntPtr.Zero);
            return pids;
        }

        private bool IsKnownStuckSubLauncherHelper(string procName, string exePath, string lowGameRoot, bool isDeltaForce)
        {
            string ln = (procName ?? "").ToLowerInvariant();
            if (ln == "df_launcher" || ln == "delta_force_launcher" || ln == "deltaforcelauncher" ||
                ln == "tbs_browser" || ln == "unrealcefsubprocess" || ln == "crashreportclient")
                return true;
            if (isDeltaForce && (ln == "deltaforceclient" || ln == "service"))
            {
                if (string.IsNullOrEmpty(lowGameRoot) || (!string.IsNullOrEmpty(exePath) && exePath.ToLowerInvariant().StartsWith(lowGameRoot)))
                    return true;
            }
            return false;
        }

        private bool IsAnyRealGameStillRunningInRoot(List<LightProcInfo> snap, HashSet<uint> windowedPids, string lowRoot)
        {
            if (string.IsNullOrEmpty(lowRoot)) return false;
            foreach (LightProcInfo it in snap)
            {
                if (it.Pid <= 4) continue;
                string p = GetCachedPath(it.Pid);
                if (string.IsNullOrEmpty(p)) continue;
                if (!p.ToLowerInvariant().StartsWith(lowRoot)) continue;
                // If ANY process inside the game folder still has a window OR is a real game exe (e.g. DeadByDaylight-Win64-Shipping!), the game is ACTIVE!
                if (windowedPids != null && windowedPids.Contains(it.Pid)) return true;
                if (IsRealGameProcess(it.Name, p)) return true;
            }
            return false;
        }

        private void MonitorStuckGameExits(List<LightProcInfo> snap, HashSet<uint> gamePids, HashSet<uint> openPids, DateTime now)
        {
            try
            {
                Dictionary<uint, LightProcInfo> byPid = new Dictionary<uint, LightProcInfo>(snap.Count);
                foreach (LightProcInfo it in snap) byPid[it.Pid] = it;

                HashSet<uint> windowedPids = (_watchedGameSessions.Count > 0 || gamePids.Count > 0) ? CollectAllPidsWithAnyWindow() : new HashSet<uint>();

                // 1. Track running real game executables ONLY (never kill them automatically!)
                foreach (uint gpid in gamePids)
                {
                    LightProcInfo info;
                    if (!byPid.TryGetValue(gpid, out info)) continue;
                    string ln = (info.Name ?? "").ToLowerInvariant();
                    if (ln == "deltaforceclient") continue;

                    WatchedGameSession sess;
                    if (!_watchedGameSessions.TryGetValue(gpid, out sess))
                    {
                        string path = GetCachedPath(gpid);
                        sess = new WatchedGameSession
                        {
                            MainPid = gpid,
                            MainName = info.Name,
                            GameRoot = GetGameBaseInstallRoot(path),
                            FirstSeenUtc = now,
                            WindowFirstSeenUtc = DateTime.MinValue,
                            HadLiveWindow = false,
                            WindowGoneSinceUtc = DateTime.MinValue,
                            MainExitedUtc = DateTime.MinValue
                        };
                        _watchedGameSessions[gpid] = sess;
                    }
                    sess.MainExitedUtc = DateTime.MinValue;
                }

                // 2. ONLY clean known stuck non-game sub-launchers (e.g. df_launcher / tbs_browser / UnrealCEFSubProcess)
                //    AFTER the real game has completely exited AND zero real game processes or windows remain in that game folder!
                List<uint> finishedKeys = new List<uint>();
                foreach (KeyValuePair<uint, WatchedGameSession> kv in _watchedGameSessions)
                {
                    WatchedGameSession sess = kv.Value;
                    bool stillAlive = byPid.ContainsKey(sess.MainPid);
                    if (stillAlive) continue;

                    if (sess.MainExitedUtc == DateTime.MinValue)
                    {
                        sess.MainExitedUtc = now;
                        continue;
                    }
                    if ((now - sess.MainExitedUtc).TotalSeconds < 6.0) continue;

                    finishedKeys.Add(kv.Key);
                    string lowRoot = (sess.GameRoot ?? "").ToLowerInvariant();

                    // CRITICAL PROTECTION (fixes Dead by Daylight / Unreal / EAC bootstrapper handoff!):
                    // If ANY real game exe OR ANY window is still alive inside the same game folder, DO NOTHING!
                    if (IsAnyRealGameStillRunningInRoot(snap, windowedPids, lowRoot)) continue;

                    bool isDeltaForce = (sess.MainName ?? "").ToLowerInvariant().Contains("deltaforce") ||
                                        lowRoot.Contains("delta force") || lowRoot.Contains("deltaforce");
                    CleanupOrphanedGameResiduesAsync(sess.MainName, sess.GameRoot, isDeltaForce);
                }
                foreach (uint k in finishedKeys) _watchedGameSessions.Remove(k);
            }
            catch { }
        }

        private void CleanupOrphanedGameResiduesAsync(string gameName, string gameRoot, bool isDeltaForce)
        {
            string lockKey = "GAME_EXIT_" + (gameName ?? "");
            lock (_killLock)
            {
                if (_activeVerifiedKills.Contains(lockKey)) return;
                _activeVerifiedKills.Add(lockKey);
            }

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    int killed; long freedKB;
                    TerminateGameResiduesInternal(gameName, gameRoot, isDeltaForce, false, out killed, out freedKB);
                    if (killed > 0)
                    {
                        string label = isDeltaForce ? "Delta Force" : GetFriendlyName(gameName);
                        DiagnosticsManager.Record("GameExitClean", string.Format("{0}: {1} haengende Sub-Launcher-Reste beendet ({2:F0} MB) — Steam wieder frei.", label, killed, freedKB / 1024.0));
                        RaiseKilled(label + " (Launcher-Reste)", freedKB, killed, 0, "Spielende → Steam freigegeben");
                    }
                }
                catch { }
                finally
                {
                    lock (_killLock) { _activeVerifiedKills.Remove(lockKey); }
                }
            });
        }

        private void TerminateGameResiduesInternal(string mainExeName, string gameRoot, bool isDeltaForce, bool userForced, out int killedCount, out long freedKB)
        {
            killedCount = 0; freedKB = 0;
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            string lowRoot = (gameRoot ?? "").ToLowerInvariant();
            string lowMain = (mainExeName ?? "").ToLowerInvariant();
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            HashSet<uint> liveWindowPids = CollectAllPidsWithAnyWindow();

            // AUTOMATIC SAFETY GATE: If ANY real game or window is still running in this game folder, NEVER kill anything!
            if (!userForced && IsAnyRealGameStillRunningInRoot(snap, liveWindowPids, lowRoot)) return;

            List<uint> targetPids = new List<uint>();
            foreach (LightProcInfo item in snap)
            {
                if (item.Pid <= 4 || item.Pid == ownPid) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue; // NEVER touch Anti-Cheat or Steam!
                string ln = (item.Name ?? "").ToLowerInvariant();
                if (ln == "steam" || ln == "steamwebhelper" || ln == "steamservice") continue;

                string p = GetCachedPath(item.Pid);
                bool hit = false;

                if (userForced)
                {
                    // User explicitly clicked "■ Spiel beenden" in Games tab
                    if (!string.IsNullOrEmpty(lowMain) && ln == lowMain) hit = true;
                    else if (IsKnownStuckSubLauncherHelper(item.Name, p, lowRoot, isDeltaForce)) hit = true;
                    else if (!string.IsNullOrEmpty(lowRoot) && !string.IsNullOrEmpty(p) && p.ToLowerInvariant().StartsWith(lowRoot))
                    {
                        if (!ln.Contains("anticheat") && !ln.Contains("sguard") && !ln.Contains("ace-") && !ln.Contains("battleye") && !ln.Contains("beservice") && !ln.Contains("vgc"))
                            hit = true;
                    }
                }
                else
                {
                    // AUTOMATIC MODE: NEVER kill any process with a visible/minimized window, NEVER kill any real game exe!
                    if (liveWindowPids.Contains(item.Pid)) continue;
                    if (IsRealGameProcess(item.Name, p)) continue;
                    if (IsKnownStuckSubLauncherHelper(item.Name, p, lowRoot, isDeltaForce))
                    {
                        // Non-Delta-Force helpers (e.g. UnrealCEFSubProcess/CrashReportClient) only if inside this game's folder!
                        if (isDeltaForce || (!string.IsNullOrEmpty(lowRoot) && !string.IsNullOrEmpty(p) && p.ToLowerInvariant().StartsWith(lowRoot)))
                            hit = true;
                    }
                }

                if (hit && !targetPids.Contains(item.Pid)) targetPids.Add(item.Pid);
            }

            foreach (uint pid in targetPids)
            {
                long kb = NativeMethods.GetProcessWorkingSetKB(pid);
                if (KillSinglePid(pid, true, false))
                {
                    killedCount++;
                    freedKB += Math.Max(100, kb);
                }
            }
        }

        public void ForceCloseGameCompletely(GameEntry game, out int killedCount, out long freedKB)
        {
            killedCount = 0; freedKB = 0;
            if (game == null) return;
            string mainExe = !string.IsNullOrEmpty(game.ExePath) ? Path.GetFileNameWithoutExtension(game.ExePath) : "";
            string root = GetGameBaseInstallRoot(!string.IsNullOrEmpty(game.ExePath) ? game.ExePath : game.InstallDir);
            if (string.IsNullOrEmpty(root) && !string.IsNullOrEmpty(game.InstallDir)) root = game.InstallDir.TrimEnd('\\') + "\\";
            bool isDf = (game.Name ?? "").IndexOf("Delta Force", StringComparison.OrdinalIgnoreCase) >= 0 ||
                        mainExe.IndexOf("DeltaForce", StringComparison.OrdinalIgnoreCase) >= 0;

            TerminateGameResiduesInternal(mainExe, root, isDf, true, out killedCount, out freedKB);
            // Second sweep after 350ms in case launcher respawned a helper during exit
            if (killedCount > 0)
            {
                Thread.Sleep(350);
                int k2; long kb2;
                TerminateGameResiduesInternal(mainExe, root, isDf, true, out k2, out kb2);
                killedCount += k2;
                freedKB += kb2;
            }
            if (killedCount > 0)
                DiagnosticsManager.Record("GameExitClean", string.Format("Manuelles Komplett-Beenden fuer {0}: {1} Prozesse beendet ({2:F0} MB) — Steam freigegeben.", game.Name, killedCount, freedKB / 1024.0));
        }

        private void BoostRunningGamesPriority(HashSet<uint> gamePids, List<LightProcInfo> snap, AppSettings settings)
        {
            DateTime nowUtc = DateTime.UtcNow;
            Dictionary<uint, string> pidNames = new Dictionary<uint, string>(snap.Count);
            foreach (LightProcInfo it in snap) pidNames[it.Pid] = it.Name;

            if (_gamePidFirstSeenUtc.Count > 32)
            {
                List<uint> dead = new List<uint>();
                foreach (uint k in _gamePidFirstSeenUtc.Keys) if (!pidNames.ContainsKey(k)) dead.Add(k);
                foreach (uint k in dead) _gamePidFirstSeenUtc.Remove(k);
            }

            foreach (uint gpid in gamePids)
            {
                int id = (int)gpid;
                if (_boostedGamePids.Contains(id)) continue;

                string pname;
                if (!pidNames.TryGetValue(gpid, out pname)) pname = "";
                string ppath = GetCachedPath(gpid);

                // CRITICAL STABILITY & ANTI-CHEAT PROTECTION:
                // NEVER touch Anti-Cheat protected games (Hyperion/Roblox, ACE/Delta Force, Vanguard, EAC, BattlEye)!
                if (IsAntiCheatProtectedGame(pname, ppath))
                {
                    _boostedGamePids.Add(id);
                    continue;
                }

                // Wait 15 seconds after game start so initial DX12/Vulkan shader compilation & menu init NEVER starve GPU/DWM threads!
                DateTime firstSeen;
                if (!_gamePidFirstSeenUtc.TryGetValue(gpid, out firstSeen))
                {
                    _gamePidFirstSeenUtc[gpid] = nowUtc;
                    continue;
                }
                if ((nowUtc - firstSeen).TotalSeconds < 15.0) continue;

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

                // Use minimal PROCESS_SET_LIMITED_INFORMATION + AboveNormal (NEVER High + NEVER PROCESS_ALL_ACCESS p.Handle!)
                if (NativeMethods.SetProcessPrioritySafe(gpid, NativeMethods.ABOVE_NORMAL_PRIORITY_CLASS))
                {
                    _boostedGamePids.Add(id);
                    DiagnosticsManager.Record("GameBoost", "CPU-Prioritaet Hoeher (AboveNormal, sicher) gesetzt fuer: " + pname + " (PID " + id + ")");
                }
                else
                {
                    _boostedGamePids.Add(id);
                }
            }
            if (_boostedGamePids.Count > 30) _boostedGamePids.Clear();
        }

        private void ApplyGamingFocusThrottle(List<LightProcInfo> snap, HashSet<uint> gamePids)
        {
            if (_focusThrottledPids.Count > 0)
            {
                HashSet<int> alive = new HashSet<int>();
                foreach (LightProcInfo it in snap) alive.Add((int)it.Pid);
                _focusThrottledPids.RemoveWhere(id => !alive.Contains(id));
            }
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

        public int ApplyEcoMaxProcessThrottle(AppSettings settings)
        {
            if (_timerResActive) { NativeMethods.SetHighPrecisionTimer(false); _timerResActive = false; }
            int count = 0;
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            foreach (LightProcInfo item in snap)
            {
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (IsRealGameProcess(item.Name, path)) continue;
                try
                {
                    using (Process p = Process.GetProcessById((int)item.Pid))
                    {
                        if (p.HasExited) continue;
                        if (p.PriorityClass == ProcessPriorityClass.Normal || p.PriorityClass == ProcessPriorityClass.AboveNormal)
                        {
                            p.PriorityClass = ProcessPriorityClass.BelowNormal;
                            _ecoThrottledPids.Add((int)item.Pid);
                        }
                        NativeMethods.SetEcoQoSForProcess(p.Handle, true);
                        _ecoThrottledPids.Add((int)item.Pid);
                        count++;
                    }
                }
                catch { }
            }
            return count;
        }

        public void RestoreEcoMaxProcessThrottle()
        {
            foreach (int id in _ecoThrottledPids)
            {
                try
                {
                    using (Process p = Process.GetProcessById(id))
                    {
                        if (!p.HasExited)
                        {
                            NativeMethods.SetEcoQoSForProcess(p.Handle, false);
                            if (p.PriorityClass == ProcessPriorityClass.BelowNormal || p.PriorityClass == ProcessPriorityClass.Idle)
                                p.PriorityClass = ProcessPriorityClass.Normal;
                        }
                    }
                }
                catch { }
            }
            _ecoThrottledPids.Clear();
        }

        public void ReleaseRuntimeBoostHooks()
        {
            if (_timerResActive) { NativeMethods.SetHighPrecisionTimer(false); _timerResActive = false; }
            RestoreGamingFocusPriorities();
            RestoreEcoMaxProcessThrottle();
        }

        private bool IsFamilyOnRespawnCooldown(string procName, DateTime nowUtc)
        {
            string fk = GetFriendlyName(procName);
            lock (_killLock)
            {
                DateTime until;
                if (_respawnCooldownUntilUtc.TryGetValue(fk, out until))
                {
                    if (nowUtc < until) return true;
                    _respawnCooldownUntilUtc.Remove(fk);
                }
            }
            return false;
        }

        private void RegisterAutoKillForRespawnGuard(string familyKey)
        {
            DateTime nowUtc = DateTime.UtcNow;
            bool tripped = false;
            lock (_killLock)
            {
                List<DateTime> hist;
                if (!_recentAutoKillsByFamily.TryGetValue(familyKey, out hist))
                {
                    hist = new List<DateTime>();
                    _recentAutoKillsByFamily[familyKey] = hist;
                }
                hist.RemoveAll(t => (nowUtc - t).TotalMinutes > 4.0);
                hist.Add(nowUtc);
                if (hist.Count >= 2)
                {
                    int trips = 0;
                    _respawnTripCount.TryGetValue(familyKey, out trips);
                    _respawnTripCount[familyKey] = trips + 1;
                    _respawnCooldownUntilUtc[familyKey] = nowUtc.AddHours(24.0);
                    hist.Clear();
                    tripped = true;
                }
                if (tripped)
                {
                    DiagnosticsManager.Record("AntiRespawn", familyKey + " startete sofort wieder neu — fuer diese Sitzung pausiert (0 % CPU-Verschwendung).");
                }
            }
            if (tripped)
            {
                EventHandler<string> ev = RespawnCooldownTriggered;
                if (ev != null) ev(this, familyKey);
            }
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
                if (IsFamilyOnRespawnCooldown(item.Name, now)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (IsRealGameProcess(item.Name, path) || (gameProtected && IsGameCompanionProcess(item.Name, path))) continue;

                string root = GetDedicatedAppRoot(path);
                if ((!string.IsNullOrEmpty(root) && openRoots.Contains(root)) || IsPathUnderAnyRoot(path, openRoots)) continue;
                string gRoot = GetGameBaseInstallRoot(path);
                if (!string.IsNullOrEmpty(gRoot) && openRoots.Contains(gRoot)) continue;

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
            DateTime nowUtc = DateTime.UtcNow;
            DateTime nowLocal = DateTime.Now;
            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            Dictionary<string, string> toKill = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            HashSet<uint> activePids = new HashSet<uint>();

            foreach (LightProcInfo item in snap)
            {
                activePids.Add(item.Pid);
                if (item.Pid == ownPid || item.Pid <= 4) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                if (openPids.Contains(item.Pid) || openNames.Contains(item.Name)) continue;
                if (IsGroupProtected(item.Name, settings.Whitelist)) continue;
                if (gameProtected && IsLauncherProcess(item.Name)) continue;

                DateTime coolUntil;
                if (_unkillablePidUntilUtc.TryGetValue(item.Pid, out coolUntil) && nowUtc < coolUntil) continue;
                if (IsFamilyOnRespawnCooldown(item.Name, nowUtc)) continue;
                if (NativeMethods.IsServiceSessionProcess(item.Pid) || !NativeMethods.CanTerminateProcess(item.Pid)) continue;

                string path = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, path)) continue;
                if (IsRealGameProcess(item.Name, path) || (gameProtected && IsGameCompanionProcess(item.Name, path))) continue;

                string root = GetDedicatedAppRoot(path);
                if ((!string.IsNullOrEmpty(root) && openRoots.Contains(root)) || IsPathUnderAnyRoot(path, openRoots)) continue;
                string gRoot = GetGameBaseInstallRoot(path);
                if (!string.IsNullOrEmpty(gRoot) && openRoots.Contains(gRoot)) continue;

                // Track process age cleanly — even if p.StartTime throws AccessDenied, use our own first-seen clock (6s launch grace!)
                double ageSec = -1.0;
                try
                {
                    using (Process p = Process.GetProcessById((int)item.Pid))
                    {
                        ageSec = (nowLocal - p.StartTime).TotalSeconds;
                    }
                }
                catch
                {
                    DateTime firstSeen;
                    if (!_bgFirstSeenUtc.TryGetValue(item.Pid, out firstSeen))
                    {
                        _bgFirstSeenUtc[item.Pid] = nowUtc;
                        ageSec = 0.0;
                    }
                    else
                    {
                        ageSec = (nowUtc - firstSeen).TotalSeconds;
                    }
                }
                if (ageSec < 6.0) continue;

                if (!toKill.ContainsKey(item.Name)) toKill[item.Name] = path;
            }

            // Prune exited PIDs from tracking maps
            if (_bgFirstSeenUtc.Count > 64)
            {
                List<uint> stale = new List<uint>();
                foreach (uint k in _bgFirstSeenUtc.Keys) if (!activePids.Contains(k)) stale.Add(k);
                foreach (uint k in stale) _bgFirstSeenUtc.Remove(k);
            }
            if (_unkillablePidUntilUtc.Count > 64)
            {
                List<uint> staleU = new List<uint>();
                foreach (uint k in _unkillablePidUntilUtc.Keys) if (!activePids.Contains(k)) staleU.Add(k);
                foreach (uint k in staleU) _unkillablePidUntilUtc.Remove(k);
            }

            foreach (KeyValuePair<string, string> kv in toKill)
            {
                StartVerifiedKillAsync(kv.Key, kv.Value, openPids, "Auto-Hintergrund-Cleaner → entfernt", IsLauncherProcess(kv.Key));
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

                // Safety belt: NEVER kill a running game or its companion helper (e.g. Delta Force service/tbs_browser) as collateral!
                string itemPath = GetCachedPath(item.Pid);
                if (IsRealGameProcess(item.Name, itemPath) || IsGameCompanionProcess(item.Name, itemPath)) continue;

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
                            if (item.Pid != ownPid && !_coreSystemProtected.Contains(item.Name) && !IsRealGameProcess(item.Name, cp) && !IsGameCompanionProcess(item.Name, cp) &&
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
                    // Final real-time re-check right before ANY automatic kill!
                    if (IsRealGameProcess(procName, sampleExePath)) return;
                    if (isLauncherTarget && IsSteamGameRunningByRegistry()) return;
                    HashSet<uint> liveWins = CollectAllPidsWithAnyWindow();
                    foreach (uint lw in liveWins) openCopy.Add(lw);

                    long freedKB; int killedCount; int remainingCount;
                    ExecuteVerifiedKill(procName, sampleExePath, openCopy, out freedKB, out killedCount, out remainingCount, isLauncherTarget);
                    if (killedCount > 0)
                    {
                        if ((reason ?? "").Contains("Auto-Hintergrund") || (reason ?? "").Contains("Angehalten"))
                            RegisterAutoKillForRespawnGuard(familyKey);
                        RaiseKilled(familyKey, freedKB, killedCount, remainingCount, reason);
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
            if (remainingCount > 0)
            {
                DateTime cool = DateTime.UtcNow.AddMinutes(10);
                foreach (uint remPid in finalCheck) _unkillablePidUntilUtc[remPid] = cool;
            }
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
                string gRoot = GetGameBaseInstallRoot(path);

                bool isThisPidOpen = openPids.Contains(item.Pid);
                bool isIdleRobloxTray = (string.Equals(item.Name, "RobloxPlayerBeta", StringComparison.OrdinalIgnoreCase) || string.Equals(item.Name, "RobloxCrashHandler", StringComparison.OrdinalIgnoreCase)) && !isThisPidOpen && !gameNames.Contains(item.Name) && kb < 360 * 1024;
                bool isGameHelper = anyGameActive && (IsGameCompanionProcess(item.Name, path) || (!string.IsNullOrEmpty(gRoot) && openRoots.Contains(gRoot)));
                bool isGame = !isIdleRobloxTray && (gameNames.Contains(item.Name) || IsRealGameProcess(item.Name, path) || isGameHelper);
                bool isLauncherWithGame = settings.GamingGuardEnabled && anyGameActive && _launcherNames.Contains(item.Name);
                bool isOpen = isIdleRobloxTray || isThisPidOpen || openNames.Contains(item.Name) || (!string.IsNullOrEmpty(root) && openRoots.Contains(root)) || IsPathUnderAnyRoot(path, openRoots);
                bool isWl = IsGroupProtected(item.Name, settings.Whitelist);
                bool isSvcOrElevated = !isOpen && !isGame && (NativeMethods.IsServiceSessionProcess(item.Pid) || !NativeMethods.CanTerminateProcess(item.Pid));

                if (string.Equals(item.Name, "msedgewebview2", StringComparison.OrdinalIgnoreCase)) isOpen = isThisPidOpen;

                bool isSusp = (!isOpen && !isGame && !isSvcOrElevated) ? IsProcessSuspendedByPid(item.Pid) : false;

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
                    else if (isSvcOrElevated) sum.Status = AppStatus.SystemService;
                    else if (_safeBloatTargets.Contains(item.Name)) sum.Status = AppStatus.Bloat;
                    else sum.Status = AppStatus.Background;

                    map[item.Name] = sum;
                    anySusp[item.Name] = isSusp;
                }
                else
                {
                    if (isOpen && sum.Status != AppStatus.Game && !string.Equals(item.Name, "msedgewebview2", StringComparison.OrdinalIgnoreCase))
                        sum.Status = AppStatus.Open;
                    else if (!isSvcOrElevated && sum.Status == AppStatus.SystemService && !isGame && !isOpen && !isWl)
                        sum.Status = _safeBloatTargets.Contains(item.Name) ? AppStatus.Bloat : AppStatus.Background;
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

            uint ownPid = (uint)Process.GetCurrentProcess().Id;
            List<LightProcInfo> snap = NativeMethods.TakeProcessSnapshot();
            foreach (LightProcInfo item in snap)
            {
                if (item.Pid <= 4 || item.Pid == ownPid) continue;
                if (_coreSystemProtected.Contains(item.Name)) continue;
                string pPath = GetCachedPath(item.Pid);
                if (IsCoreSystemProcess(item.Name, pPath) || IsRealGameProcess(item.Name, pPath) || IsGameCompanionProcess(item.Name, pPath)) continue;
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
        public string Source; // "HKCU", "StartupFolder", "HKLM", "HKLM32"
        public string Tag;    // "Wichtig", "Unnoetig", "Optional"
        public bool Enabled;
        public bool IsEssential;
        public bool IsRecommendedDisable;
    }

    class MainForm : Form
    {
        private const int HOTKEY_KILL_ACTIVE = 9001;
        private const int HOTKEY_CLEAN_ALL = 9002;
        private const int HOTKEY_SAVE_CLIP = 9003;
        private const int HOTKEY_AI_SCREEN = 9004;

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
        private readonly Panel _sidebar;
        private readonly Label _lblSidebarHotkeys;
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
        private ComboBox _cmbBgCleanInterval;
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
        private TextBox _txtDevCode;
        private Label _lblDevStatus;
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
        private Label _lblGamesHwInfo;
        private EventHandler _displayChangedHandler;
        private ComboBox _cmbClipFps;
        private ComboBox _cmbClipQuality;
        private ComboBox _cmbClipCaptureMode;
        private ComboBox _cmbClipSysAudio;
        private ComboBox _cmbClipMicAudio;
        private ModernButton _btnReplayToggle;
        private ModernButton _btnSaveClipNow;
        private ModernButton _btnDirectRecToggle;
        private Label _lblClipLiveStatus;
        private ComboBox _cmbClipEncoder;
        private ComboBox _cmbClipAudioQuality;
        private TrackBar _trkClipSysVol;
        private Label _lblClipSysVolVal;
        private TrackBar _trkClipMicVol;
        private Label _lblClipMicVolVal;
        private Label _lblClipAudioTracks;
        private readonly Dictionary<string, string> _wasapiDeviceMap = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private System.Windows.Forms.Timer _clipClockTimer;
        private int _recOpGen;
        private string _activeReplayDurTxt = "";
        private int _activeReplayFps = 60;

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
        private ModernButton _btnAiVoice;
        private readonly VoiceMicRecorder _voiceRec = new VoiceMicRecorder();
        private readonly MobileRemoteServer _remoteServer = new MobileRemoteServer();
        private ModernToggle _tglMobileRemote;
        private ModernToggle _tglRemotePin;
        private ModernButton _btnAiScreen;
        private bool _aiIncludeLiveScreen;
        private byte[] _aiPendingScreenJpeg;
        private Label _lblRemoteUrl;
        private Label _lblRemoteStatus;
        private ModernButton _btnCopyRemote;
        private ModernButton _btnCopyLan;
        private ModernButton _btnFwRem;
        private string _activeHttpsUrl = "";
        private volatile bool _ecoMaxActive = false;
        private string _preEcoPowerPlanGuid = "";
        private int _preEcoBrightness = -1;
        private ModernButton _btnEcoMaxDash;
        private ModernButton _btnEcoMaxOpt;
        private readonly SessionPerformanceTracker _perfTracker = new SessionPerformanceTracker();

        private long _sessionFreedMB;
        private int _sessionKilledProcs;
        private bool _forceExit;
        private bool _startMinimized;

        public MainForm(bool startMinimized)
        {
            _startMinimized = startMinimized;
            _settings = AppSettings.Load();
            _activeHttpsUrl = _settings.TailscaleHttpsUrl ?? "";
            _engine = new ProcessEngine();
            _hw = HardwareInfo.Detect();
            _cpuMon = new CpuMonitor();
            _displayedApps = new List<ProcessSummary>();
            _games = new List<GameEntry>();
            _startupItems = new List<StartupItem>();

            Text = "TrueClose 6.4.9 — Ultra-Light & Auto-Update";
            Size = new Size(1080, 740);
            MinimumSize = new Size(720, 560);
            MaximizeBox = true;
            StartPosition = FormStartPosition.CenterScreen;
            BackColor = Theme.BgCanvas;
            ForeColor = Theme.TextPrimary;
            Font = Theme.FontReg95;
            Icon = Theme.CreateAppIcon(_settings.AutoCloseEnabled);
            DoubleBuffered = true;

            // --- SIDEBAR ---
            _sidebar = new Panel { Dock = DockStyle.Left, Width = 204, BackColor = Theme.SidebarBg };
            Panel sidebar = _sidebar;
            sidebar.Paint += delegate(object s, PaintEventArgs e)
            {
                using (Pen p = new Pen(Theme.CardBorder, 1)) e.Graphics.DrawLine(p, sidebar.Width - 1, 0, sidebar.Width - 1, sidebar.Height);
            };
            Controls.Add(sidebar);

            HighQualityLogoBox brandLogo = new HighQualityLogoBox(40) { Location = new Point(15, 16) };
            sidebar.Controls.Add(brandLogo);
            sidebar.Controls.Add(new Label { Text = "TrueClose", Font = Theme.FontBrand, ForeColor = Theme.TextPrimary, Location = new Point(60, 16), Size = new Size(134, 28) });
            sidebar.Controls.Add(new Label { Text = "v6.4.9 • Final Pro Suite", Font = Theme.FontBold75, ForeColor = Theme.AccentCyan, Location = new Point(62, 44), Size = new Size(134, 16) });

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
                _navButtons[i].Width = sidebar.Width - 20;
                _navButtons[i].Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right;
                _navButtons[i].Location = new Point(10, 64 + i * 32);
                _navButtons[i].Click += delegate(object s, EventArgs e) { SelectPage(idx); };
                sidebar.Controls.Add(_navButtons[i]);
            }

            _lblSidebarHotkeys = new Label
            {
                Text = "HOTKEYS:\nStrg+Alt+X  App killen\nStrg+Alt+C  Aufräumen\nStrg+Alt+R  Clip sichern\nStrg+Alt+K  KI-Bild",
                ForeColor = Theme.TextDim, Font = Theme.FontReg8,
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Location = new Point(14, sidebar.Height - 126), Size = new Size(176, 66), AutoEllipsis = true
            };
            sidebar.Controls.Add(_lblSidebarHotkeys);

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
            DiagnosticsManager.DevModeEnabled = _settings.DevDiagnosticsUnlocked;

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
            trayMenu.Items.Add("🍃 Max. Energiesparen (Eco-Max ein/aus)", null, delegate(object s, EventArgs e) { ToggleMaxEcoMode(); });
            trayMenu.Items.Add("Hintergrund komplett leeren (Strg+Alt+C)", null, delegate(object s, EventArgs e) { CleanBackgroundApps(false); });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("Mini-Overlay ein/aus", null, delegate(object s, EventArgs e) { _tglHud.Checked = !_tglHud.Checked; });
            trayMenu.Items.Add("Auto-Close ein/aus", null, delegate(object s, EventArgs e) { _tglAutoClose.Checked = !_tglAutoClose.Checked; });
            trayMenu.Items.Add(new ToolStripSeparator());
            trayMenu.Items.Add("TrueClose komplett beenden", null, delegate(object s, EventArgs e) { _forceExit = true; Close(); });

            _trayIcon = new NotifyIcon { Icon = Theme.CreateAppIcon(_settings.AutoCloseEnabled), Text = "TrueClose 6.4.9 — Ultra-Light", ContextMenuStrip = trayMenu, Visible = true };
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
                        if (_ecoMaxActive) DeactivateMaxEcoModeInternal(false, true);
                        if (!(_settings.LaptopBatterySaver && HardwareInfo.IsOnBatteryPower())) ActivateUltimatePowerPlanWorker(true);
                        int c; long b; long a;
                        long freed = _engine.BoostWorkingSetRam(out c, out b, out a);
                        if (!IsDisposed)
                        {
                            BeginInvoke(new MethodInvoker(delegate()
                            {
                                _perfTracker.RecordGameBoost(gameProc, freed);
                                AddLog(string.Format("⚡ Auto-Game-Boost (Steam/Normalstart erkannt: {0}): Ultimative Leistung + {1} MB RAM getrimmt.", gameProc, freed));
                                if (_settings.ShowToastNotifications && !NativeMethods.IsFullscreenGameRunning())
                                    ShowToast("⚡ Auto-Game-Boost aktiv", gameProc + " erkannt — Leistung & Priorität automatisch optimiert!", Theme.AccentPurple);
                            }));
                        }
                    }
                    catch { }
                });
            };

            _engine.RespawnCooldownTriggered += delegate(object s, string famName)
            {
                _perfTracker.RecordRespawnCooldownHit();
                if (!IsDisposed && IsHandleCreated)
                    try { BeginInvoke(new MethodInvoker(delegate() { AddLog("🛡 Anti-Respawn: " + famName + " startete wiederholt neu → 20 Min. Pause (spart CPU)."); })); } catch { }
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
            _monitorTimer.Tick += delegate(object s, EventArgs e)
            {
                _engine.TickMonitor(_settings);
                int wantMs = _ecoMaxActive ? 3000 : ((!Visible && !_engine.IsGameActive) ? 1600 : 850);
                if (_monitorTimer.Interval != wantMs) _monitorTimer.Interval = wantMs;
            };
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

            Resize += delegate(object s, EventArgs e) { OnMainWindowResized(); };
            ResizeEnd += delegate(object s, EventArgs e) { Invalidate(true); };
            SelectPage(0);
            RefreshWhitelistUI();
            if (!_startMinimized) RefreshStatsAndHud();
            UpdateHudVisibility();
            DisableMnemonicsRecursive(this);
            AddLog("TrueClose 6.4.9 gestartet — 100 % Spiel-Schutz (kein Auto-Spiel-Kill), nativ 64-Bit & TC-DEV aktiv.");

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
            _perfTracker.RecordCleanup(args.ProcessName, freedMB, args.KilledCount, (args.Reason ?? "").Contains("Auto-Hintergrund"), _engine.IsGameActive, false);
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
                else if (id == HOTKEY_AI_SCREEN) CaptureScreenForAiHotkeyAction();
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

            _cardImpact = new RoundedCard { Location = new Point(0, 214), Size = new Size(780, 196) };
            scroll.Controls.Add(_cardImpact);

            _cardImpact.Controls.Add(new Label { Text = "Vorher/Nachher-Wirkungsbericht, 1-Klick-Turbo & Eco-Max (offene Apps & Spiele geschützt)", Font = Theme.FontBold95, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(700, 20) });

            _lblImpactSummary = new Label
            {
                Text = "Drücke auf „Gaming-Turbo“, „Alles leeren“ oder „Max. Energiesparen“, um sofort Wirkung zu sehen.",
                Font = Theme.FontReg85, ForeColor = Theme.AccentCyan,
                Location = new Point(16, 34), Size = new Size(740, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right
            };
            _cardImpact.Controls.Add(_lblImpactSummary);

            _ramChart = new RamHistoryChart { Location = new Point(16, 60), Size = new Size(340, 120), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right };
            _cardImpact.Controls.Add(_ramChart);

            ModernButton btnTurbo = CreateAnchoredBtn("⚡ Gaming-Turbo (Max Leistung)", 372, 60, 196, Theme.AccentPurple, AnchorStyles.Top | AnchorStyles.Right);
            btnTurbo.Click += delegate(object s, EventArgs e) { RunGamingTurbo(); }; _cardImpact.Controls.Add(btnTurbo);

            ModernButton btnCleanBg = CreateAnchoredBtn("Alles im Hintergrund leeren", 574, 60, 190, Theme.AccentRed, AnchorStyles.Top | AnchorStyles.Right);
            btnCleanBg.Click += delegate(object s, EventArgs e) { CleanBackgroundApps(true); }; _cardImpact.Controls.Add(btnCleanBg);

            ModernButton btnRamBoost = CreateAnchoredBtn("RAM-Boost (Trim)", 372, 104, 196, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Right);
            btnRamBoost.Height = 34; btnRamBoost.Click += delegate(object s, EventArgs e) { RunRamBoost(); }; _cardImpact.Controls.Add(btnRamBoost);

            ModernButton btnToGames = CreateAnchoredBtn("Spiele-Zentrale →", 574, 104, 190, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnToGames.Height = 34; btnToGames.Click += delegate(object s, EventArgs e) { SelectPage(2); }; _cardImpact.Controls.Add(btnToGames);

            _btnEcoMaxDash = CreateAnchoredBtn("🍃 Max. Energiesparen (Eco-Ultra — CPU-Boost AUS + EcoQoS)", 372, 146, 392, Color.FromArgb(20, 92, 62), AnchorStyles.Top | AnchorStyles.Right);
            _btnEcoMaxDash.Height = 34;
            _btnEcoMaxDash.Click += delegate(object s, EventArgs e) { ToggleMaxEcoMode(); };
            _cardImpact.Controls.Add(_btnEcoMaxDash);

            _cardSwitches = new RoundedCard { Location = new Point(0, 424), Size = new Size(780, 506) };
            scroll.Controls.Add(_cardSwitches);

            _cardSwitches.Controls.Add(new Label { Text = "Echtzeit-Automatik & Prozess-Wächter", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(380, 22) });

            _tglAutoClose = AddToggleRow(_cardSwitches, 42, "Auto-Close beim Klick auf [X] (inkl. Launcher)", "Killt App + zugehörige Launcher (z. B. Spotify + SpotifyLauncher) und bestätigt erst bei 0 Resten", _settings.AutoCloseEnabled, Theme.AccentGreen);
            _tglAutoClose.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoCloseEnabled = _tglAutoClose.Checked; _settings.Save(); UpdateStatusBadges(false); };

            _tglSuspended = AddToggleRow(_cardSwitches, 77, "„Angehalten“-Apps blitzschnell killen", "Entfernt im Task-Manager angehaltene Rest-Prozesse (auch 0,5 MB Store-Reste) mit 2-Pass-Prüfung", _settings.AutoKillSuspended, Theme.AccentAmber);
            _tglSuspended.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoKillSuspended = _tglSuspended.Checked; _settings.Save(); };

            _tglStrictGuard = AddToggleRow(_cardSwitches, 112, "Auto-Hintergrund-Cleaner (schließt alles, was nicht in der Taskleiste ist)", "Räumt versteckte Hintergrund-Apps & Bloat automatisch auf (ohne Klicken, 6s Startschutz für neue Apps)", _settings.StrictTaskbarGuard, Theme.AccentRed);
            _tglStrictGuard.CheckedChanged += delegate(object s, EventArgs e) { _settings.StrictTaskbarGuard = _tglStrictGuard.Checked; _settings.Save(); };

            _cardSwitches.Controls.Add(new Label { Text = "Auto-Cleaner-Intervall (ohne Klicken)", Font = Theme.FontBold85, ForeColor = Theme.TextPrimary, Location = new Point(16, 149), Size = new Size(520, 16), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });
            _cardSwitches.Controls.Add(new Label { Text = "Empfohlen: Alle 5 Sek. (~0,1 % CPU, kein Konflikt beim App-Start; jede Sekunde ist unnötig)", Font = Theme.FontReg8, ForeColor = Theme.TextDim, Location = new Point(16, 165), Size = new Size(520, 15), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });
            _cmbBgCleanInterval = new ComboBox { Location = new Point(_cardSwitches.Width - 208, 151), Size = new Size(192, 24), Anchor = AnchorStyles.Top | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, Font = Theme.FontBold75 };
            _cmbBgCleanInterval.Items.AddRange(new object[] { "Alle 5 Sek. (Empfohlen)", "Alle 3 Sek. (Turbo)", "Alle 10 Sek. (Sparsam)", "Alle 30 Sek. (Sanft)", "Aus (Nur manuell)" });
            int curIv = _settings.AutoBgCleanIntervalSec;
            _cmbBgCleanInterval.SelectedIndex = (curIv == 3) ? 1 : ((curIv == 10) ? 2 : ((curIv == 30) ? 3 : ((curIv <= 0) ? 4 : 0)));
            _cmbBgCleanInterval.SelectedIndexChanged += delegate(object s, EventArgs e)
            {
                int[] vals = new int[] { 5, 3, 10, 30, 0 };
                int idx = Math.Max(0, Math.Min(vals.Length - 1, _cmbBgCleanInterval.SelectedIndex));
                _settings.AutoBgCleanIntervalSec = vals[idx];
                _settings.Save();
            };
            _cardSwitches.Controls.Add(_cmbBgCleanInterval);

            _tglGamingGuard = AddToggleRow(_cardSwitches, 184, "Gaming-Guard & Taskleisten-Schutz", "Schützt automatisch alle offenen Taskleisten-Fenster sowie laufende Spiele inkl. deren Launcher", _settings.GamingGuardEnabled, Theme.AccentPurple);
            _tglGamingGuard.CheckedChanged += delegate(object s, EventArgs e) { _settings.GamingGuardEnabled = _tglGamingGuard.Checked; _settings.Save(); };

            _tglAutoGamePrio = AddToggleRow(_cardSwitches, 219, "Auto-Spiel-Priorität „Höher“ (Anti-Cheat-sicher)", "Setzt Nicht-Anti-Cheat-Spiele 15 Sek. nach Start sanft auf AboveNormal (überspringt ACE/Hyperion/Vanguard)", _settings.AutoGamePriority, Theme.AccentCyan);
            _tglAutoGamePrio.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoGamePriority = _tglAutoGamePrio.Checked; _settings.Save(); };

            _tglTimerRes = AddToggleRow(_cardSwitches, 254, "Auto-Timer-Resolution (0,5 ms nur beim Zocken)", "Senkt Windows-Timer-Latenz & Frametime-Jitter in Spielen (gibt sie auf dem Desktop automatisch frei)", _settings.AutoTimerResolution, Theme.AccentGreen);
            _tglTimerRes.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoTimerResolution = _tglTimerRes.Checked; _settings.Save(); };

            _tglGamingFocus = AddToggleRow(_cardSwitches, 289, "Gaming-Fokus: Offene Browser/Apps beim Zocken drosseln", "Setzt offene Browser/Discord/Spotify im Spiel auf niedrige CPU-Prio (ohne Schließen) für bessere 1%-Lows", _settings.GamingFocusMode, Theme.AccentPurple);
            _tglGamingFocus.CheckedChanged += delegate(object s, EventArgs e) { _settings.GamingFocusMode = _tglGamingFocus.Checked; _settings.Save(); };

            _tglHud = AddToggleRow(_cardSwitches, 324, "Schwebendes Mini-Overlay (HUD)", "Zeigt live CPU, RAM, Prozessanzahl & Clean-Knopf kompakt oben rechts auf dem Desktop", _settings.ShowHudOverlay, Theme.AccentBlue);
            _tglHud.CheckedChanged += delegate(object s, EventArgs e) { _settings.ShowHudOverlay = _tglHud.Checked; _settings.Save(); UpdateHudVisibility(); };

            _tglHideHudFs = AddToggleRow(_cardSwitches, 359, "Overlay in Vollbild-Spielen automatisch ausblenden", "Stört nicht beim Zocken — erscheint automatisch wieder auf dem Desktop", _settings.HideHudInFullscreen, Theme.AccentCyan);
            _tglHideHudFs.CheckedChanged += delegate(object s, EventArgs e) { _settings.HideHudInFullscreen = _tglHideHudFs.Checked; _settings.Save(); UpdateHudVisibility(); };

            _tglToast = AddToggleRow(_cardSwitches, 394, "Verifiziertes Bestätigungs-Popup", "Zeigt unten rechts erst an, wenn wirklich 0 Restprozesse übrig sind", _settings.ShowToastNotifications, Theme.AccentBlue);
            _tglToast.CheckedChanged += delegate(object s, EventArgs e) { _settings.ShowToastNotifications = _tglToast.Checked; _settings.Save(); };

            _tglLaptopSaver = AddToggleRow(_cardSwitches, 429, "Laptop-Akku-Schutz (Auto-Profil bei Akku / Netzteil)", "Auf Laptops: wechselt im Akkubetrieb auf Ausbalanciert & pausiert 0,5 ms Timer; auf Desktop-PCs inaktiv", _settings.LaptopBatterySaver, Theme.AccentAmber);
            _tglLaptopSaver.CheckedChanged += delegate(object s, EventArgs e) { _settings.LaptopBatterySaver = _tglLaptopSaver.Checked; _settings.Save(); };

            _tglAutostart = AddToggleRow(_cardSwitches, 464, "Dauerhaft mit Windows starten", "Startet extrem sparsam (~4–8 MB RAM) direkt im Hintergrund", AppSettings.IsAutostartEnabled(), Theme.AccentGreen);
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
            scroll.PlaceAt(_cardSwitches, 0, 424);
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
            _listApps.DrawItem += DrawAppRow;
            _listApps.Resize += delegate(object s, EventArgs e) { _listApps.Invalidate(); };
            card.Controls.Add(_listApps);

            int btnY = card.Height - 48;
            ModernButton btnRef = CreateAnchoredBtn("Aktualisieren", 16, btnY, 110, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnRef.Click += delegate(object s, EventArgs e) { RefreshRunningAppsList(); }; card.Controls.Add(btnRef);

            ModernButton btnWl = CreateAnchoredBtn("Schutzliste", 134, btnY, 116, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Left);
            btnWl.Click += delegate(object s, EventArgs e) { AddSelectedAppsToWhitelist(); }; card.Controls.Add(btnWl);

            ModernButton btnKill = CreateAnchoredBtn("Killen", 258, btnY, 120, Theme.AccentRed, AnchorStyles.Bottom | AnchorStyles.Left);
            btnKill.Click += delegate(object s, EventArgs e) { KillSelectedApps(); }; card.Controls.Add(btnKill);

            ModernButton btnClean = CreateAnchoredBtn("Hintergrund leeren", card.Width - 190, btnY, 174, Color.FromArgb(185, 38, 38), AnchorStyles.Bottom | AnchorStyles.Left);
            btnClean.Click += delegate(object s, EventArgs e) { CleanBackgroundApps(true); }; card.Controls.Add(btnClean);

            Action layoutApps = delegate()
            {
                int cw = Math.Max(420, card.ClientSize.Width);
                int by = Math.Max(120, card.ClientSize.Height - 48);
                int inner = cw - 32;
                int g = 8;
                int w1 = Math.Max(82, (int)(inner * 0.19));
                int w2 = Math.Max(88, (int)(inner * 0.21));
                int w3 = Math.Max(92, (int)(inner * 0.23));
                int w4 = Math.Max(110, inner - w1 - w2 - w3 - g * 3);
                btnRef.Text = (w1 < 104) ? "Refresh" : "Aktualisieren";
                btnWl.Text = (w2 < 120) ? "Schützen" : "Auf Schutzliste";
                btnKill.Text = (w3 < 138) ? "Killen" : "Ausgewählte killen";
                btnClean.Text = (w4 < 195) ? "Hintergrund leeren" : "Alle nicht-offenen Apps leeren";
                btnRef.SetBounds(16, by, w1, 34);
                btnWl.SetBounds(16 + w1 + g, by, w2, 34);
                btnKill.SetBounds(16 + w1 + w2 + g * 2, by, w3, 34);
                btnClean.SetBounds(16 + w1 + w2 + w3 + g * 3, by, w4, 34);
                _txtAppSearch.Width = Math.Max(130, Math.Min(250, cw / 3));
                _lblAppsSummary.SetBounds(_txtAppSearch.Right + 10, 16, Math.Max(120, cw - _txtAppSearch.Right - 26), 22);
                _listApps.Invalidate();
            };
            card.Resize += delegate(object s, EventArgs e) { layoutApps(); };
            layoutApps();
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

            RoundedCard hwCard = new RoundedCard { Location = new Point(24, 74), Size = new Size(p.Width - 48, 42), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Color.FromArgb(18, 25, 38), BorderColor = Color.FromArgb(46, 72, 118), AccentTopColor = Theme.AccentCyan };
            p.Controls.Add(hwCard);
            _lblGamesHwInfo = new Label
            {
                Dock = DockStyle.Fill, Padding = new Padding(14, 0, 14, 0), TextAlign = ContentAlignment.MiddleLeft,
                AutoEllipsis = true, ForeColor = Theme.AccentCyan, Font = Theme.FontBold85, UseMnemonic = false,
                Text = string.Format("GPU: {0} ({1} GB)  •  RAM: {2} GB  •  Monitor: {3}×{4} @ {5} Hz", _hw.GpuName, _hw.GpuVramGB, _hw.RamGB, _hw.ScreenWidth, _hw.ScreenHeight, _hw.RefreshRateHz)
            };
            hwCard.Controls.Add(_lblGamesHwInfo);

            RoundedCard leftCard = new RoundedCard { Location = new Point(24, 126), Size = new Size(300, p.Height - 146) };
            p.Controls.Add(leftCard);
            leftCard.Controls.Add(new Label { Text = "Deine Spiele-Bibliothek", Font = Theme.FontBold95, ForeColor = Theme.TextPrimary, Location = new Point(14, 12), Size = new Size(272, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

            _listGames = new ListBox
            {
                Location = new Point(10, 38), Size = new Size(leftCard.Width - 20, leftCard.Height - 96),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.None,
                DrawMode = DrawMode.OwnerDrawFixed, ItemHeight = 44, Font = Theme.FontReg95
            };
            _listGames.DrawItem += DrawGameRow;
            _listGames.Resize += delegate(object s, EventArgs e) { _listGames.Invalidate(); };
            _listGames.SelectedIndexChanged += delegate(object s, EventArgs e) { OnGameSelectionChanged(); };
            _listGames.DoubleClick += delegate(object s, EventArgs e) { BoostAndLaunchSelectedGame(); };
            leftCard.Controls.Add(_listGames);

            ModernButton btnScan = CreateAnchoredBtn("Neu scannen", 10, leftCard.Height - 46, 120, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnScan.Click += delegate(object s, EventArgs e) { RefreshGamesList(); }; leftCard.Controls.Add(btnScan);

            ModernButton btnAddExe = CreateAnchoredBtn("+ Spiel (.exe)", 138, leftCard.Height - 46, 140, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Left);
            btnAddExe.Click += delegate(object s, EventArgs e) { AddCustomGameExe(); }; leftCard.Controls.Add(btnAddExe);

            RoundedCard rightCard = new RoundedCard { Location = new Point(338, 126), Size = new Size(p.Width - 362, p.Height - 146), AccentTopColor = Theme.AccentPurple };
            p.Controls.Add(rightCard);

            _lblGameDetailTitle = new Label { Text = "Wähle links ein Spiel aus", Font = Theme.FontHeader, ForeColor = Theme.TextPrimary, Location = new Point(18, 14), Size = new Size(rightCard.Width - 36, 30), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
            rightCard.Controls.Add(_lblGameDetailTitle);

            _lblGameDetailInfo = new Label { Text = "Plattform, Laufwerk & Pfad erscheinen hier.", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(18, 48), Size = new Size(rightCard.Width - 36, 34), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
            rightCard.Controls.Add(_lblGameDetailInfo);

            Panel factBox = new Panel { Location = new Point(18, 88), Size = new Size(rightCard.Width - 36, 58), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg };
            rightCard.Controls.Add(factBox);

            _lblGameSizeInfo = new Label { Text = "Speicherplatz: --", Font = Theme.FontBold95, ForeColor = Theme.AccentCyan, Location = new Point(12, 8), Size = new Size(factBox.Width - 24, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
            factBox.Controls.Add(_lblGameSizeInfo);

            _lblGamePlayStats = new Label { Text = "Turbo-Starts: 0  •  Zuletzt gestartet: noch nicht über TrueClose", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(12, 31), Size = new Size(factBox.Width - 24, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
            factBox.Controls.Add(_lblGamePlayStats);

            rightCard.Controls.Add(new Label { Text = "Pro-Spiel Windows-Booster (100 % wirksam — direkt im System gespeichert)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(18, 160), Size = new Size(rightCard.Width - 36, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

            _tglGameGpuHigh = AddToggleRow(rightCard, 190, "Windows GPU-Höchstleistung für dieses Spiel", "Zwingt Windows, exakt diese .exe immer mit voller Leistung auf deiner Haupt-GPU auszuführen", false, Theme.AccentGreen);
            _tglGameGpuHigh.CheckedChanged += delegate(object s, EventArgs e) { OnGameBoosterToggled(); };

            _tglGameFsOpt = AddToggleRow(rightCard, 234, "Windows Vollbild-Optimierungen deaktivieren", "Verhindert DWM-Zusatzlatenz in vielen DX11/DX12-Spielen (Registry AppCompatFlags)", false, Theme.AccentCyan);
            _tglGameFsOpt.CheckedChanged += delegate(object s, EventArgs e) { OnGameBoosterToggled(); };

            _tglGameCpuPrio = AddToggleRow(rightCard, 278, "Auto-CPU-Priorität „Höher“ (Anti-Cheat-sicher)", "Setzt Nicht-Anti-Cheat-Spiele 15 Sek. nach Start sanft auf AboveNormal (überspringt ACE/Hyperion/Vanguard)", true, Theme.AccentPurple);
            _tglGameCpuPrio.CheckedChanged += delegate(object s, EventArgs e) { OnGameBoosterToggled(); };

            _tglGameAutoSteamBoost = AddToggleRow(rightCard, 322, "Auto-Game-Boost bei normalem Steam-/Desktop-Start", "Aktiviert Ultimative Leistung & RAM-Trim automatisch, sobald du irgendein Spiel über Steam startest", _settings.AutoBoostOnGameStart, Theme.AccentBlue);
            _tglGameAutoSteamBoost.CheckedChanged += delegate(object s, EventArgs e) { _settings.AutoBoostOnGameStart = _tglGameAutoSteamBoost.Checked; _settings.Save(); };

            _lblRecApplyStatus = new Label { Text = "Doppelklick links auf ein Spiel oder klicke unten auf „⚡ Turbo-Start“, um RAM freizuräumen und direkt zu starten.", Font = Theme.FontReg85, ForeColor = Theme.TextSecondary, Location = new Point(18, rightCard.Height - 92), Size = new Size(rightCard.Width - 36, 36), Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false };
            rightCard.Controls.Add(_lblRecApplyStatus);

            ModernButton btnLaunch = CreateAnchoredBtn("⚡ Turbo-Start ▶", 18, rightCard.Height - 46, 150, Theme.AccentGreen, AnchorStyles.Bottom | AnchorStyles.Left);
            btnLaunch.Click += delegate(object s, EventArgs e) { BoostAndLaunchSelectedGame(); }; rightCard.Controls.Add(btnLaunch);

            ModernButton btnForceStop = CreateAnchoredBtn("■ Spiel beenden", 176, rightCard.Height - 46, 125, Theme.AccentRed, AnchorStyles.Bottom | AnchorStyles.Left);
            btnForceStop.Click += delegate(object s, EventArgs e) { ForceCloseSelectedGame(); }; rightCard.Controls.Add(btnForceStop);

            ModernButton btnFolder = CreateAnchoredBtn("📁 Ordner", 309, rightCard.Height - 46, 95, Color.FromArgb(40, 49, 66), AnchorStyles.Bottom | AnchorStyles.Left);
            btnFolder.Click += delegate(object s, EventArgs e) { OpenSelectedGameFolder(); }; rightCard.Controls.Add(btnFolder);

            ModernButton btnOptAll = CreateAnchoredBtn("Alle an", 412, rightCard.Height - 46, 90, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Left);
            btnOptAll.Click += delegate(object s, EventArgs e)
            {
                _tglGameGpuHigh.Checked = true;
                _tglGameFsOpt.Checked = true;
                _tglGameCpuPrio.Checked = true;
                ShowToast("✓ Alle Booster aktiv", _lblGameDetailTitle.Text + " ist jetzt voll optimiert!", Theme.AccentGreen);
            };
            rightCard.Controls.Add(btnOptAll);

            Action layoutGames = delegate()
            {
                int availW = Math.Max(460, p.ClientSize.Width - 48);
                int availH = Math.Max(360, p.ClientSize.Height - 146);
                int gap = 12;
                int leftW = Math.Max(205, Math.Min(320, (int)(availW * 0.35)));
                int rightW = Math.Max(240, availW - leftW - gap);

                p.SuspendLayout();
                hwCard.SetBounds(24, 74, availW, 42);
                leftCard.SetBounds(24, 126, leftW, availH);
                rightCard.SetBounds(24 + leftW + gap, 126, rightW, availH);

                int lBtnW = Math.Max(84, (leftW - 28) / 2);
                btnScan.SetBounds(10, availH - 46, lBtnW, 34);
                btnAddExe.SetBounds(18 + lBtnW, availH - 46, Math.Max(84, leftW - 28 - lBtnW), 34);

                int rInner = rightW - 36;
                int bGap = 7;
                int wLaunch = Math.Max(95, (int)(rInner * 0.34));
                int wStop = Math.Max(82, (int)(rInner * 0.26));
                int wFolder = Math.Max(66, (int)(rInner * 0.20));
                int wOpt = Math.Max(66, rInner - wLaunch - wStop - wFolder - bGap * 3);
                btnLaunch.Text = (wLaunch < 165) ? "⚡ Turbo-Start ▶" : "⚡ Gaming-Turbo Start ▶";
                btnForceStop.Text = (wStop < 118) ? "■ Beenden" : "■ Spiel beenden";
                btnFolder.Text = (wFolder < 105) ? "📁 Ordner" : "📁 Spielordner";
                btnOptAll.Text = (wOpt < 105) ? "Alle an" : "Alle Booster an";
                btnLaunch.SetBounds(18, availH - 46, wLaunch, 34);
                btnForceStop.SetBounds(18 + wLaunch + bGap, availH - 46, wStop, 34);
                btnFolder.SetBounds(18 + wLaunch + wStop + bGap * 2, availH - 46, wFolder, 34);
                btnOptAll.SetBounds(18 + wLaunch + wStop + wFolder + bGap * 3, availH - 46, wOpt, 34);
                _lblRecApplyStatus.Visible = (availH >= 425);

                p.ResumeLayout(true);
                leftCard.Invalidate(true);
                rightCard.Invalidate(true);
            };
            p.Resize += delegate(object s, EventArgs e) { layoutGames(); };
            layoutGames();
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

            _btnEcoMaxOpt = new ModernButton { Text = "🍃 Eco-Max", Location = new Point(16, 54), Size = new Size(106, 32), FillColor = Color.FromArgb(20, 92, 62), HoverColor = Theme.AccentGreen, Font = Theme.FontBold85 };
            _btnEcoMaxOpt.Click += delegate(object s, EventArgs e) { ToggleMaxEcoMode(); }; powerCard.Controls.Add(_btnEcoMaxOpt);

            ModernButton btnBal = new ModernButton { Text = "Ausbalanciert", Location = new Point(128, 54), Size = new Size(106, 32), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Color.FromArgb(56, 68, 92), Font = Theme.FontBold75 };
            btnBal.Click += delegate(object s, EventArgs e) { if (_ecoMaxActive) DeactivateMaxEcoMode(false); SetPowerPlan("381b4222-f694-41f0-9685-ff5bb260df2e", "Ausbalanciert"); }; powerCard.Controls.Add(btnBal);

            ModernButton btnHigh = new ModernButton { Text = "Höchstleistung", Location = new Point(240, 54), Size = new Size(112, 32), FillColor = Theme.AccentBlue, HoverColor = Color.FromArgb(84, 149, 255), Font = Theme.FontBold75 };
            btnHigh.Click += delegate(object s, EventArgs e) { if (_ecoMaxActive) DeactivateMaxEcoMode(false); SetPowerPlan("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c", "Höchstleistung"); }; powerCard.Controls.Add(btnHigh);

            ModernButton btnUlt = new ModernButton { Text = "Ultimativ", Location = new Point(358, 54), Size = new Size(92, 32), FillColor = Theme.AccentPurple, HoverColor = Color.FromArgb(158, 114, 255), Font = Theme.FontBold75 };
            btnUlt.Click += delegate(object s, EventArgs e) { if (_ecoMaxActive) DeactivateMaxEcoMode(false); ActivateUltimatePowerPlan(); }; powerCard.Controls.Add(btnUlt);

            ModernButton btnWinSec = CreateAnchoredBtn("VBS / Kernisol.", 460, 54, 128, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnWinSec.Height = 32; btnWinSec.Font = Theme.FontBold75;
            btnWinSec.Click += delegate(object s, EventArgs e)
            {
                try { Process.Start(new ProcessStartInfo("windowsdefender://coreisolation") { UseShellExecute = true }); } catch { }
                ShowExplanation("Kernisolierung / Speicher-Integrität (VBS)", "Speicher-Integrität kann in CPU-lastigen Spielen 5–10% FPS kosten. Du kannst es im geöffneten Windows-Fenster gezielt prüfen.");
            };
            powerCard.Controls.Add(btnWinSec);

            ModernButton btnExp = CreateAnchoredBtn("Explorer neu", 596, 54, 114, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnExp.Height = 32; btnExp.Font = Theme.FontBold75; btnExp.Click += delegate(object s, EventArgs e) { RestartExplorer(); }; powerCard.Controls.Add(btnExp);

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

            RoundedCard startCard = new RoundedCard { Location = new Point(0, 628), Size = new Size(780, 224), AccentTopColor = Theme.AccentAmber };
            _optScroll.Controls.Add(startCard);
            AddCardTitleWithHelp(startCard, "Autostart-Manager (Alle Windows-Autostarts + 1-Klick-Cleaner)", "Zeigt Registry, Startup-Ordner & System-Autostarts — schaltet Sinnloses sauber ab (schützt TrueClose, Tailscale & Treiber)",
                "Autostart-Manager", "Zeigt alle Programme aus Benutzer-Registry, Startup-Ordner, Windows Task-Manager (StartupApproved) und System-Autostart.\n• „🧹 Sinnloses AUS“ deaktiviert mit 1 Klick alle unnötigen Programme (Spotify, Discord, OneDrive, Teams, Edge, GCC/ApCent, Launcher, Updater) und lässt TrueClose, Tailscale, Windows-Sicherheit & Treiber unberührt.\n• Doppelklick auf einen Eintrag oder „Aktivieren / Aus“ schaltet ihn einzeln um.");

            _listStartup = new ListBox { Location = new Point(16, 54), Size = new Size(584, 156), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontMono9 };
            _listStartup.DoubleClick += delegate(object s, EventArgs e) { ToggleSelectedStartup(); };
            startCard.Controls.Add(_listStartup);

            ModernButton btnCleanStart = CreateAnchoredBtn("🧹 Sinnloses AUS", 612, 54, 152, Theme.AccentGreen, AnchorStyles.Top | AnchorStyles.Right);
            btnCleanStart.Height = 36;
            btnCleanStart.Click += delegate(object s, EventArgs e) { DisableUnnecessaryStartupsAction(); };
            startCard.Controls.Add(btnCleanStart);

            ModernButton btnToggleStart = CreateAnchoredBtn("Aktivieren / Aus", 612, 98, 152, Theme.AccentBlue, AnchorStyles.Top | AnchorStyles.Right);
            btnToggleStart.Height = 34;
            btnToggleStart.Click += delegate(object s, EventArgs e) { ToggleSelectedStartup(); };
            startCard.Controls.Add(btnToggleStart);

            ModernButton btnRefStart = CreateAnchoredBtn("Neu laden", 612, 140, 152, Color.FromArgb(40, 49, 66), AnchorStyles.Top | AnchorStyles.Right);
            btnRefStart.Height = 32;
            btnRefStart.Click += delegate(object s, EventArgs e) { RefreshStartupList(); };
            startCard.Controls.Add(btnRefStart);

            ModernButton btnWinStartApps = CreateAnchoredBtn("Win Autostart", 612, 178, 152, Color.FromArgb(36, 44, 62), AnchorStyles.Top | AnchorStyles.Right);
            btnWinStartApps.Height = 30; btnWinStartApps.Font = Theme.FontBold75;
            btnWinStartApps.Click += delegate(object s, EventArgs e) { try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); } catch { } };
            startCard.Controls.Add(btnWinStartApps);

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

                // Reposition all 6 top action buttons responsively inside powerCard (zero overlap!)
                int pGap = 6;
                int bw = Math.Max(78, (innerW - pGap * 5) / 6);
                _btnEcoMaxOpt.SetBounds(16, 54, bw, 32);
                btnBal.SetBounds(16 + (bw + pGap), 54, bw, 32);
                btnHigh.SetBounds(16 + (bw + pGap) * 2, 54, bw, 32);
                btnUlt.SetBounds(16 + (bw + pGap) * 3, 54, bw, 32);
                btnWinSec.SetBounds(16 + (bw + pGap) * 4, 54, bw, 32);
                btnExp.SetBounds(16 + (bw + pGap) * 5, 54, Math.Max(78, w - 16 - (16 + (bw + pGap) * 5)), 32);

                _optScroll.PlaceAt(startCard, 0, 628); startCard.Width = w;
                _optScroll.ResumeLayout(true);
                _optScroll.SuppressHorizontalScroll();
            };
            _optScroll.Resize += delegate(object s, EventArgs e) { layoutOpt(); };
            layoutOpt();
        }

        // --- PAGE: KI-ASSISTENT (AUTO-MODELL + SPRACHEINGABE + PC-STEUERUNG MIT BESTÄTIGUNG) ---
        private void BuildAiAssistantPage(Panel p)
        {
            AddPageHeader(p, "KI-Assistent (Sprache, Auto-Modell & PC-Steuerung)", "Erkennt automatisch das beste KI-Modell, versteht Sprache (🎤) und führt nach deiner Bestätigung Updates & App-Installationen aus");

            RoundedCard cfgCard = new RoundedCard { Location = new Point(24, 72), Size = new Size(p.Width - 48, 108), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AccentTopColor = Theme.AccentCyan };
            p.Controls.Add(cfgCard);

            cfgCard.Controls.Add(new MiniIconBox("bolt", Theme.AccentCyan, 20) { Location = new Point(14, 11) });
            cfgCard.Controls.Add(new Label { Text = "KI-Verbindung — „Auto“ wählt automatisch das neueste & stärkste Modell für deinen Key (nie wieder veraltet!)", Font = Theme.FontBold9, ForeColor = Theme.TextPrimary, Location = new Point(40, 12), Size = new Size(cfgCard.Width - 56, 18), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false });

            cfgCard.Controls.Add(new Label { Text = "Anbieter:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(14, 42), Size = new Size(64, 22), UseMnemonic = false });
            _cmbAiProvider = new ComboBox { Location = new Point(80, 39), Size = new Size(146, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbAiProvider.Items.AddRange(new object[] { "Gemini", "OpenAI / ChatGPT", "Ollama (Lokal)", "Lokal Offline (Ohne Internet)" });
            int provIdx = (_settings.AiProvider == "OpenAI") ? 1 : ((_settings.AiProvider == "Ollama") ? 2 : ((_settings.AiProvider == "Offline") ? 3 : 0));
            _cmbAiProvider.SelectedIndex = provIdx;
            _cmbAiProvider.SelectedIndexChanged += delegate(object s, EventArgs e) { OnAiProviderChanged(); };
            cfgCard.Controls.Add(_cmbAiProvider);

            cfgCard.Controls.Add(new Label { Text = "Modell:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(236, 42), Size = new Size(52, 22), UseMnemonic = false });
            string initMdl = string.IsNullOrEmpty(_settings.AiModel) ? "Auto" : _settings.AiModel;
            _txtAiModel = new TextBox { Text = initMdl, Location = new Point(290, 40), Size = new Size(154, 24), BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg85 };
            cfgCard.Controls.Add(_txtAiModel);

            cfgCard.Controls.Add(new Label { Text = "API-Key:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(454, 42), Size = new Size(56, 22), UseMnemonic = false });
            _txtAiKey = new TextBox { Text = AiAssistantEngine.LoadApiKey(), UseSystemPasswordChar = true, Location = new Point(512, 40), Size = new Size(Math.Max(90, cfgCard.Width - 756), 24), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg85 };
            cfgCard.Controls.Add(_txtAiKey);

            ModernButton btnEyeAi = new ModernButton { Text = "👁", Size = new Size(28, 26), Location = new Point(cfgCard.Width - 236, 39), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(38, 48, 68), HoverColor = Theme.AccentBlue, Font = Theme.FontBold75 };
            btnEyeAi.Click += delegate(object s, EventArgs e) { _txtAiKey.UseSystemPasswordChar = !_txtAiKey.UseSystemPasswordChar; };
            cfgCard.Controls.Add(btnEyeAi);

            ModernButton btnSaveAi = new ModernButton { Text = "Speichern", Size = new Size(82, 26), Location = new Point(cfgCard.Width - 202, 39), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Theme.AccentGreen, HoverColor = Color.FromArgb(34, 211, 153), Font = Theme.FontBold75 };
            btnSaveAi.Click += delegate(object s, EventArgs e) { SaveAndAutoDiscoverAiAction(); };
            cfgCard.Controls.Add(btnSaveAi);

            ModernButton btnTestAi = new ModernButton { Text = "Testen", Size = new Size(72, 26), Location = new Point(cfgCard.Width - 114, 39), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Theme.AccentBlue, HoverColor = Color.FromArgb(84, 149, 255), Font = Theme.FontBold75 };
            btnTestAi.Click += delegate(object s, EventArgs e) { TestAiConnectionAction(); };
            cfgCard.Controls.Add(btnTestAi);

            ModernButton btnGetKey = new ModernButton { Text = "?", Size = new Size(26, 26), Location = new Point(cfgCard.Width - 36, 39), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(38, 48, 68), HoverColor = Theme.AccentBlue, CornerRadius = 13, Font = Theme.FontBold85 };
            btnGetKey.Click += delegate(object s, EventArgs e)
            {
                try { Process.Start(new ProcessStartInfo("https://aistudio.google.com/apikey") { UseShellExecute = true }); } catch { }
                ShowToast("Kostenloser Gemini Key", "Google AI Studio geöffnet — Key kopieren, einfügen & auf Speichern klicken.", Theme.AccentCyan);
            };
            cfgCard.Controls.Add(btnGetKey);

            cfgCard.Controls.Add(new Label { Text = "Endpoint (optional):", Font = Theme.FontReg8, ForeColor = Theme.TextDim, Location = new Point(14, 76), Size = new Size(118, 20), UseMnemonic = false });
            _txtAiEndpoint = new TextBox { Text = _settings.AiCustomEndpoint ?? "", Location = new Point(136, 73), Size = new Size(240, 22), BackColor = Theme.InputBg, ForeColor = Theme.TextSecondary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg8 };
            cfgCard.Controls.Add(_txtAiEndpoint);

            _lblAiStatus = new Label { Text = "✓ Bereit — Auto-Modell aktiv (" + HardwareInfo.GetPowerStatusText() + ")", Font = Theme.FontBold75, ForeColor = Theme.AccentGreen, Location = new Point(386, 75), Size = new Size(cfgCard.Width - 400, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, TextAlign = ContentAlignment.MiddleRight, AutoEllipsis = true, UseMnemonic = false };
            cfgCard.Controls.Add(_lblAiStatus);

            // Card 1b: Handy-Fernsteuerung (klar getrennt: 🌐 Fernzugriff Überall vs. 🏠 Heim-WLAN!)
            RoundedCard remCard = new RoundedCard { Location = new Point(24, 188), Size = new Size(p.Width - 48, 78), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, BackColor = Color.FromArgb(16, 23, 36), AccentTopColor = Theme.AccentGreen };
            p.Controls.Add(remCard);

            remCard.Controls.Add(new Label { Text = "📱 Handy:", Font = Theme.FontBold85, ForeColor = Theme.TextPrimary, Location = new Point(12, 12), Size = new Size(72, 20), UseMnemonic = false });

            _tglMobileRemote = new ModernToggle { Location = new Point(84, 10), ActiveColor = Theme.AccentGreen, Checked = _settings.RemoteControlEnabled };
            _tglMobileRemote.CheckedChanged += delegate(object s, EventArgs e) { OnMobileRemoteToggled(); };
            remCard.Controls.Add(_tglMobileRemote);

            remCard.Controls.Add(new Label { Text = "PIN:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(142, 12), Size = new Size(32, 20), UseMnemonic = false });

            _tglRemotePin = new ModernToggle { Location = new Point(176, 10), ActiveColor = Theme.AccentAmber, Checked = _settings.RemoteRequirePin };
            _tglRemotePin.CheckedChanged += delegate(object s, EventArgs e) { OnMobileRemoteToggled(); };
            remCard.Controls.Add(_tglRemotePin);

            _lblRemoteStatus = new Label
            {
                Text = _settings.RemoteControlEnabled ? "✓ Aktiv — bereit für Handy-Steuerung & Full-HD Live-Bild" : "Aus (0 % Last) — einschalten für Handy-Steuerung & Live-Bildschirm",
                Font = Theme.FontBold85, ForeColor = _settings.RemoteControlEnabled ? Theme.AccentGreen : Theme.TextSecondary,
                Location = new Point(234, 12), Size = new Size(Math.Max(140, remCard.Width - 424), 20),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false
            };
            remCard.Controls.Add(_lblRemoteStatus);

            ModernButton btnTsHttps = new ModernButton { Text = "🔒 HTTPS", Size = new Size(74, 24), Location = new Point(remCard.Width - 182, 10), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(38, 48, 68), HoverColor = Theme.AccentPurple, Font = Theme.FontBold75 };
            btnTsHttps.Click += delegate(object s, EventArgs e) { EnableTailscaleHttpsAction(); };
            remCard.Controls.Add(btnTsHttps);

            _btnFwRem = new ModernButton
            {
                Text = _settings.RemoteFirewallDone ? "✓ WLAN frei" : "WLAN-Freigabe",
                Size = new Size(96, 24), Location = new Point(remCard.Width - 102, 10), Anchor = AnchorStyles.Top | AnchorStyles.Right,
                FillColor = _settings.RemoteFirewallDone ? Color.FromArgb(20, 62, 46) : Color.FromArgb(38, 48, 68),
                HoverColor = Theme.AccentGreen, Font = Theme.FontBold75
            };
            _btnFwRem.Click += delegate(object s, EventArgs e) { AllowFirewallForMobileRemote(); };
            remCard.Controls.Add(_btnFwRem);

            _lblRemoteUrl = new Label
            {
                Text = "",
                Font = Theme.FontMono9, ForeColor = Theme.AccentCyan,
                Location = new Point(12, 45), Size = new Size(Math.Max(160, remCard.Width - 266), 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false
            };
            remCard.Controls.Add(_lblRemoteUrl);

            _btnCopyRemote = new ModernButton { Text = "🌐 Tailscale-Link", Size = new Size(124, 25), Location = new Point(remCard.Width - 252, 43), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(28, 52, 88), HoverColor = Theme.AccentPurple, Font = Theme.FontBold75 };
            _btnCopyRemote.Click += delegate(object s, EventArgs e)
            {
                RefreshRemoteUiLabels(null);
                string tsUrl = !string.IsNullOrEmpty(_activeHttpsUrl) ? _activeHttpsUrl : _remoteServer.GetTailscaleAccessUrl();
                if (string.IsNullOrEmpty(tsUrl))
                {
                    ShowToast("Tailscale nicht verbunden", "Verbinde Tailscale auf dem PC (Status: Connected) — zu Hause klappt direkt der 🏠 WLAN-Link!", Theme.AccentAmber);
                    return;
                }
                try { Clipboard.SetText(tsUrl); } catch { }
                ShowToast("✓ 🌐 Tailscale-Link kopiert", tsUrl + " — funktioniert zu Hause & unterwegs mit Tailscale!", Theme.AccentPurple);
            };
            remCard.Controls.Add(_btnCopyRemote);

            _btnCopyLan = new ModernButton { Text = "🏠 WLAN-Link", Size = new Size(116, 25), Location = new Point(remCard.Width - 122, 43), Anchor = AnchorStyles.Top | AnchorStyles.Right, FillColor = Color.FromArgb(24, 58, 52), HoverColor = Theme.AccentGreen, Font = Theme.FontBold75 };
            _btnCopyLan.Click += delegate(object s, EventArgs e)
            {
                string lanUrl = _remoteServer.GetLanAccessUrl();
                try { Clipboard.SetText(lanUrl); } catch { }
                ShowToast("✓ 🏠 Heim-WLAN-Link kopiert", lanUrl + " — direkt im eigenen WLAN am Handy öffnen!", Theme.AccentGreen);
            };
            remCard.Controls.Add(_btnCopyLan);

            RefreshRemoteUiLabels(null);

            RoundedCard chatCard = new RoundedCard { Location = new Point(24, 274), Size = new Size(p.Width - 48, p.Height - 294), Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right, AccentTopColor = Theme.AccentPurple };
            p.Controls.Add(chatCard);

            string[,] quickPrompts = new string[,]
            {
                { "Was frisst RAM?", "Schau dir meine laufenden Prozesse und RAM-Auslastung an: Was frisst gerade unnötig Leistung und was kann ich schließen?" },
                { "Windows updaten", "Bitte starte jetzt Windows Update auf meinem PC." },
                { "Alle Apps updaten", "Aktualisiere bitte alle meine installierten PC-Programme auf die neueste Version." },
                { "Komplett-Check", "Mach einen kompletten Gesundheits-Check meines Systems (CPU, GPU, RAM, Treiber, Temps) und schlag die besten Fixes vor." }
            };
            for (int i = 0; i < quickPrompts.GetLength(0); i++)
            {
                string qLabel = quickPrompts[i, 0];
                string qPrompt = quickPrompts[i, 1];
                ModernButton qb = new ModernButton { Text = qLabel, Size = new Size(134, 26), Location = new Point(14 + i * 142, 12), FillColor = Color.FromArgb(32, 42, 62), HoverColor = Theme.AccentPurple, Font = Theme.FontBold75 };
                qb.Click += delegate(object s, EventArgs e) { _txtAiInput.Text = qPrompt; SendAiQuestionAction(null); };
                chatCard.Controls.Add(qb);
            }

            _txtAiChatLog = new TextBox
            {
                Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary,
                BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg9,
                Location = new Point(14, 46), Size = new Size(chatCard.Width - 28, chatCard.Height - 156),
                Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                Text = "✦ TrueClose KI-Assistent v6.0 bereit!\r\n\r\n" +
                       "• Auto-Modell: Füge einfach deinen Gemini-Key ein & klicke auf „Speichern“ — TrueClose sucht live das neueste & beste Modell heraus.\r\n" +
                       "• Reinreden statt tippen: Klicke unten auf „🎤 Sprechen“, sag einfach dein Problem oder z. B. „Installiere VLC“ / „Deinstalliere OneDrive“ / „Mach Windows Update“.\r\n" +
                       "• PC-Steuerung mit Bestätigung: Bei System-Aktionen fragt dich TrueClose kurz per Bestätigungs-Fenster und führt den Befehl dann automatisch aus."
            };
            chatCard.Controls.Add(_txtAiChatLog);

            _pnlAiActions = new FlowLayoutPanel
            {
                Location = new Point(14, chatCard.Height - 104), Size = new Size(chatCard.Width - 28, 38),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Color.FromArgb(16, 22, 34), Padding = new Padding(4, 3, 4, 3), WrapContents = false, AutoScroll = true
            };
            chatCard.Controls.Add(_pnlAiActions);

            _txtAiInput = new TextBox
            {
                Location = new Point(14, chatCard.Height - 54), Size = new Size(chatCard.Width - 524, 34),
                Anchor = AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right,
                BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontReg95
            };
            _txtAiInput.KeyDown += delegate(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; SendAiQuestionAction(null); }
                else if (e.Control && e.KeyCode == Keys.V)
                {
                    try
                    {
                        if (Clipboard.ContainsImage())
                        {
                            e.SuppressKeyPress = true;
                            using (Image clipImg = Clipboard.GetImage())
                            {
                                byte[] jpg = NativeMethods.ImageToJpegBytes(clipImg, 1280, 76L);
                                if (jpg != null && jpg.Length > 500) AttachAiPreviewImage(jpg, "Zwischenablage (Strg+V)");
                            }
                        }
                    }
                    catch { }
                }
            };
            chatCard.Controls.Add(_txtAiInput);

            _btnAiScreen = CreateAnchoredBtn("👁 Bild", chatCard.Width - 500, chatCard.Height - 56, 86, Color.FromArgb(40, 52, 74), AnchorStyles.Bottom | AnchorStyles.Right);
            _btnAiScreen.Click += delegate(object s, EventArgs e) { ToggleAiScreenVisionAction(); };
            chatCard.Controls.Add(_btnAiScreen);

            _btnAiVoice = CreateAnchoredBtn("🎤 Sprechen", chatCard.Width - 408, chatCard.Height - 56, 112, Color.FromArgb(40, 52, 74), AnchorStyles.Bottom | AnchorStyles.Right);
            _btnAiVoice.Click += delegate(object s, EventArgs e) { ToggleAiVoiceAction(); };
            chatCard.Controls.Add(_btnAiVoice);

            _btnAiSend = CreateAnchoredBtn("✦ Senden", chatCard.Width - 290, chatCard.Height - 56, 124, Theme.AccentPurple, AnchorStyles.Bottom | AnchorStyles.Right);
            _btnAiSend.Click += delegate(object s, EventArgs e) { SendAiQuestionAction(null); };
            chatCard.Controls.Add(_btnAiSend);

            ModernButton btnWebGemini = CreateAnchoredBtn("🌐 Gemini Web", chatCard.Width - 158, chatCard.Height - 56, 144, Theme.AccentBlue, AnchorStyles.Bottom | AnchorStyles.Right);
            btnWebGemini.Click += delegate(object s, EventArgs e) { OpenInWebAiAction(); };
            chatCard.Controls.Add(btnWebGemini);

            chatCard.Resize += delegate(object s, EventArgs e)
            {
                int cw = Math.Max(420, chatCard.ClientSize.Width);
                int by = Math.Max(120, chatCard.ClientSize.Height - 54);
                bool narrow = (cw < 650);
                int wWeb = narrow ? 86 : 132;
                int wSend = narrow ? 78 : 114;
                int wMic = narrow ? 74 : 108;
                int wScr = narrow ? 68 : 88;
                btnWebGemini.Text = narrow ? "🌐 Web" : "🌐 Gemini Web";
                _btnAiSend.Text = narrow ? "✦ Los" : "✦ Senden";
                _btnAiVoice.Text = _voiceRec.IsRecording ? "■ Stopp" : (narrow ? "🎤 Mic" : "🎤 Sprechen");
                btnWebGemini.SetBounds(cw - 14 - wWeb, by - 2, wWeb, 36);
                _btnAiSend.SetBounds(btnWebGemini.Left - 5 - wSend, by - 2, wSend, 36);
                _btnAiVoice.SetBounds(_btnAiSend.Left - 5 - wMic, by - 2, wMic, 36);
                _btnAiScreen.SetBounds(_btnAiVoice.Left - 5 - wScr, by - 2, wScr, 36);
                _txtAiInput.SetBounds(14, by, Math.Max(80, _btnAiScreen.Left - 20), 34);
            };
        }

        private void OnAiProviderChanged()
        {
            int idx = _cmbAiProvider.SelectedIndex;
            _txtAiModel.Text = (idx == 3) ? "Eingebaut (0 ms)" : "Auto";
            _txtAiEndpoint.Text = (idx == 2) ? "http://localhost:11434/api/chat" : "";
        }

        private void SaveAiSettingsFromUi()
        {
            int pi = _cmbAiProvider.SelectedIndex;
            _settings.AiProvider = (pi == 1) ? "OpenAI" : ((pi == 2) ? "Ollama" : ((pi == 3) ? "Offline" : "Gemini"));
            string mdl = (_txtAiModel.Text ?? "").Trim();
            _settings.AiModel = string.IsNullOrEmpty(mdl) ? "Auto" : mdl;
            _settings.AiCustomEndpoint = (_txtAiEndpoint.Text ?? "").Trim();
            _settings.Save();
            AiAssistantEngine.SaveApiKey(_txtAiKey.Text);
        }

        private void SaveAndAutoDiscoverAiAction()
        {
            SaveAiSettingsFromUi();
            string prov = _settings.AiProvider;
            string key = AiAssistantEngine.LoadApiKey();
            string ep = _settings.AiCustomEndpoint;

            if (prov == "Offline")
            {
                _lblAiStatus.Text = "✓ Lokal Offline aktiv — funktioniert komplett ohne Internet & ohne API-Key!";
                _lblAiStatus.ForeColor = Theme.AccentGreen;
                ShowToast("✓ Offline-Modus aktiv", "Steuere Apps, Spiele & PC-Checks komplett ohne Internet.", Theme.AccentGreen);
                return;
            }
            if (prov != "Ollama" && string.IsNullOrEmpty(key) && string.IsNullOrEmpty(ep))
            {
                _lblAiStatus.Text = "✓ Gespeichert (ohne Key kannst du „🌐 Gemini Web“ nutzen)";
                _lblAiStatus.ForeColor = Theme.AccentGreen;
                return;
            }

            _lblAiStatus.Text = "Suche automatisch das beste verfügbare " + prov + "-Modell...";
            _lblAiStatus.ForeColor = Theme.AccentCyan;
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                List<string> models = AiAssistantEngine.DiscoverBestModels(prov, key, ep);
                string best = models.Count > 0 ? models[0] : "Auto";
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (_settings.AiModel.Equals("Auto", StringComparison.OrdinalIgnoreCase) || string.IsNullOrEmpty(_settings.AiModel))
                        {
                            _txtAiModel.Text = best;
                            _settings.AiModel = best;
                            _settings.Save();
                        }
                        _lblAiStatus.Text = "✓ Bestes Live-Modell erkannt: " + best + " (Auto-Fallback aktiv)";
                        _lblAiStatus.ForeColor = Theme.AccentGreen;
                        ShowToast("✓ KI bereit (" + prov + ")", "Bestes aktuelles Modell: " + best, Theme.AccentGreen);
                    }));
                }
            });
        }

        private void TestAiConnectionAction()
        {
            SaveAiSettingsFromUi();
            string prov = _settings.AiProvider;
            string mdl = _settings.AiModel;
            string key = AiAssistantEngine.LoadApiKey();
            string ep = _settings.AiCustomEndpoint;

            if (prov == "Offline")
            {
                _lblAiStatus.Text = "✓ Lokal Offline aktiv — funktioniert komplett ohne Internet & ohne API-Key!";
                _lblAiStatus.ForeColor = Theme.AccentGreen;
                ShowToast("✓ Offline-Modus aktiv", "Steuere Apps, Spiele & PC-Checks komplett ohne Internet.", Theme.AccentGreen);
                return;
            }
            if (prov != "Ollama" && string.IsNullOrEmpty(key) && string.IsNullOrEmpty(ep))
            {
                _lblAiStatus.Text = "⚠ Kein API-Key — klicke auf '?' für kostenlosen Gemini-Key oder nutze '🌐 Gemini Web'";
                _lblAiStatus.ForeColor = Theme.AccentAmber;
                return;
            }

            _lblAiStatus.Text = "Ermittle bestes Modell & teste Verbindung zu " + prov + "...";
            _lblAiStatus.ForeColor = Theme.AccentCyan;
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                AiChatResponse r = AiAssistantEngine.SendChatQuery(prov, mdl, key, ep, "Verbindungstest", "Antworte nur mit: Verbindung OK!", null, null);
                if (!IsDisposed)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (r.Success)
                        {
                            if (!string.IsNullOrEmpty(r.UsedModel))
                            {
                                _txtAiModel.Text = r.UsedModel;
                                _settings.AiModel = r.UsedModel;
                                _settings.Save();
                            }
                            _lblAiStatus.Text = "✓ Verbunden mit " + prov + " (" + r.UsedModel + ")!";
                            _lblAiStatus.ForeColor = Theme.AccentGreen;
                            ShowToast("✓ KI verbunden!", prov + " nutzt automatisch " + r.UsedModel, Theme.AccentGreen);
                        }
                        else
                        {
                            _lblAiStatus.Text = "⚠ " + r.ErrorMessage;
                            _lblAiStatus.ForeColor = Theme.AccentRed;
                            ShowToast("KI-Verbindung fehlgeschlagen", r.ErrorMessage, Theme.AccentRed);
                        }
                    }));
                }
            });
        }

        private void ToggleAiVoiceAction()
        {
            string prov = _cmbAiProvider.SelectedIndex == 1 ? "OpenAI" : (_cmbAiProvider.SelectedIndex == 2 ? "Ollama" : "Gemini");
            string key = (_txtAiKey.Text ?? "").Trim();

            if (prov == "Gemini" && !string.IsNullOrEmpty(key))
            {
                if (_voiceRec.IsRecording)
                {
                    _btnAiVoice.Text = "🎤 Sprechen";
                    _btnAiVoice.FillColor = Color.FromArgb(40, 52, 74);
                    byte[] wav = _voiceRec.StopAndGetWavBytes();
                    if (wav == null || wav.Length < 1200)
                    {
                        ShowToast("Keine Sprache erkannt", "Bitte etwas länger ins Mikrofon sprechen.", Theme.AccentAmber);
                        return;
                    }
                    SendAiQuestionAction(wav);
                    return;
                }

                string err = _voiceRec.Start();
                if (!string.IsNullOrEmpty(err))
                {
                    _txtAiInput.Focus();
                    NativeMethods.TriggerWindowsDictation();
                    ShowToast("Windows-Diktat gestartet", "Sprich jetzt — Windows schreibt direkt ins Textfeld!", Theme.AccentCyan);
                    return;
                }
                _btnAiVoice.Text = "■ Stopp";
                _btnAiVoice.FillColor = Theme.AccentRed;
                _lblAiStatus.Text = "● Hört zu... Sprich jetzt ins Mikrofon und klicke dann auf „■ Stopp“!";
                _lblAiStatus.ForeColor = Theme.AccentRed;
                return;
            }

            _txtAiInput.Focus();
            NativeMethods.TriggerWindowsDictation();
            _lblAiStatus.Text = "🎤 Windows-Spracheingabe (Win+H) aktiviert — sprich einfach ins Mikrofon!";
            _lblAiStatus.ForeColor = Theme.AccentCyan;
        }

        private List<string> CollectInstalledUserAppNames(int limit)
        {
            HashSet<string> names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string[] roots = new string[]
            {
                @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall",
                @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall"
            };
            RegistryKey[] hives = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
            foreach (RegistryKey hive in hives)
            {
                foreach (string rp in roots)
                {
                    try
                    {
                        using (RegistryKey rk = hive.OpenSubKey(rp, false))
                        {
                            if (rk == null) continue;
                            foreach (string sub in rk.GetSubKeyNames())
                            {
                                if (names.Count >= limit) return names.OrderBy(x => x).ToList();
                                try
                                {
                                    using (RegistryKey sk = rk.OpenSubKey(sub, false))
                                    {
                                        if (sk == null) continue;
                                        string dn = (Convert.ToString(sk.GetValue("DisplayName")) ?? "").Trim();
                                        if (dn.Length < 2) continue;
                                        if (dn.StartsWith("Microsoft Visual C++", StringComparison.OrdinalIgnoreCase) ||
                                            dn.StartsWith("Windows ", StringComparison.OrdinalIgnoreCase) ||
                                            dn.IndexOf("Update for ", StringComparison.OrdinalIgnoreCase) >= 0) continue;
                                        names.Add(dn);
                                    }
                                }
                                catch { }
                            }
                        }
                    }
                    catch { }
                }
            }
            return names.OrderBy(x => x).ToList();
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
            sb.AppendLine("Top laufende Apps:");
            int shown = 0;
            foreach (ProcessSummary a in apps.OrderByDescending(x => x.RamKB))
            {
                if (shown >= 6) break;
                sb.AppendLine(string.Format("  - {0} ({1}): {2} Proz., {3:F0} MB, {4}", a.DisplayName, a.Name, a.Count, a.RamKB / 1024.0, a.Status));
                shown++;
            }

            List<GameEntry> knownGames = (_games != null && _games.Count > 0) ? _games : GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
            if (knownGames != null && knownGames.Count > 0)
            {
                List<string> gNames = new List<string>();
                foreach (GameEntry ge in knownGames) { if (gNames.Count >= 18) break; gNames.Add(ge.Name + " (" + ge.Source + ")"); }
                sb.AppendLine("Installierte Spiele (direkt startbar): " + string.Join(", ", gNames.ToArray()));
            }

            try
            {
                string deskDir = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                List<string> deskItems = new List<string>();
                foreach (string d in Directory.GetDirectories(deskDir))
                {
                    if (deskItems.Count >= 18) break;
                    deskItems.Add("[Ordner] " + Path.GetFileName(d));
                }
                foreach (string f in Directory.GetFiles(deskDir))
                {
                    if (deskItems.Count >= 28) break;
                    string fn = Path.GetFileName(f);
                    if (!fn.EndsWith(".ini", StringComparison.OrdinalIgnoreCase)) deskItems.Add(fn);
                }
                if (deskItems.Count > 0) sb.AppendLine("Desktop-Inhalt (Ordner & Dateien): " + string.Join(", ", deskItems.ToArray()));
            }
            catch { }

            List<string> installedApps = CollectInstalledUserAppNames(16);
            if (installedApps.Count > 0)
                sb.AppendLine("Installierte Nutzer-Apps (Auswahl): " + string.Join(", ", installedApps.ToArray()));

            if (_lastAudit != null)
            {
                sb.AppendLine("Mainboard/BIOS: " + _lastAudit.BoardManufacturer + " " + _lastAudit.BoardProduct + " | BIOS " + _lastAudit.BiosVersion);
                sb.AppendLine("Hardware-Check: " + _lastAudit.XmpStatusLabel + " | " + _lastAudit.RebarStatusLabel + " | VBS=" + (_lastAudit.VbsActive ? "AN" : "AUS"));
                if (!string.IsNullOrEmpty(_lastAudit.PendingWinUpdatesSummary)) sb.AppendLine(_lastAudit.PendingWinUpdatesSummary);
            }
            return sb.ToString();
        }

        private void AttachAiPreviewImage(byte[] jpgBytes, string sourceLabel)
        {
            if (jpgBytes == null || jpgBytes.Length < 500) return;
            _aiPendingScreenJpeg = jpgBytes;
            if (_btnAiScreen != null)
            {
                _btnAiScreen.Text = "👁 Foto ✓";
                _btnAiScreen.FillColor = Theme.AccentGreen;
            }
            if (_lblAiStatus != null)
            {
                _lblAiStatus.Text = string.Format("✓ Bild angehängt ({0}, {1} KB) — tippe Frage, drücke 🎤 Sprechen oder direkt Senden!", sourceLabel, jpgBytes.Length / 1024);
                _lblAiStatus.ForeColor = Theme.AccentGreen;
            }
            if (_pnlAiActions != null)
            {
                _pnlAiActions.Controls.Clear();
                try
                {
                    using (MemoryStream ms = new MemoryStream(jpgBytes))
                    using (Image raw = Image.FromStream(ms))
                    {
                        Bitmap thumb = new Bitmap(52, 30);
                        using (Graphics g = Graphics.FromImage(thumb))
                        {
                            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                            g.DrawImage(raw, 0, 0, 52, 30);
                        }
                        PictureBox pb = new PictureBox { Image = thumb, Size = new Size(52, 30), SizeMode = PictureBoxSizeMode.StretchImage, Margin = new Padding(2, 1, 6, 1) };
                        _pnlAiActions.Controls.Add(pb);
                    }
                }
                catch { }
                Label lbl = new Label { Text = "👁 Bild angehängt (" + (jpgBytes.Length / 1024) + " KB) — jetzt sprechen oder Frage senden!", ForeColor = Theme.AccentCyan, Font = Theme.FontBold75, AutoSize = true, Margin = new Padding(2, 8, 8, 2) };
                _pnlAiActions.Controls.Add(lbl);
                ModernButton btnRem = new ModernButton { Text = "✕ Entfernen", Size = new Size(92, 26), FillColor = Color.FromArgb(64, 34, 40), HoverColor = Theme.AccentRed, Font = Theme.FontBold75, Margin = new Padding(4, 3, 4, 2) };
                btnRem.Click += delegate(object s, EventArgs e) { ClearAttachedAiImage(); };
                _pnlAiActions.Controls.Add(btnRem);
            }
        }

        private void ClearAttachedAiImage()
        {
            _aiPendingScreenJpeg = null;
            _aiIncludeLiveScreen = false;
            if (_btnAiScreen != null)
            {
                _btnAiScreen.Text = "👁 Bild";
                _btnAiScreen.FillColor = Color.FromArgb(40, 52, 74);
            }
            if (_pnlAiActions != null) _pnlAiActions.Controls.Clear();
            if (_lblAiStatus != null) { _lblAiStatus.Text = "Bild entfernt."; _lblAiStatus.ForeColor = Theme.TextSecondary; }
        }

        private void ToggleAiScreenVisionAction()
        {
            if (_aiPendingScreenJpeg != null)
            {
                ClearAttachedAiImage();
                return;
            }

            try
            {
                if (Clipboard.ContainsImage())
                {
                    using (Image clipImg = Clipboard.GetImage())
                    {
                        byte[] clipJpg = NativeMethods.ImageToJpegBytes(clipImg, 1280, 76L);
                        if (clipJpg != null && clipJpg.Length > 500)
                        {
                            AttachAiPreviewImage(clipJpg, "Zwischenablage");
                            ShowToast("👁 Screenshot eingefügt!", "Jetzt einfach deine Frage schreiben, 🎤 Sprechen oder Senden!", Theme.AccentGreen);
                            return;
                        }
                    }
                }
            }
            catch { }

            bool wasVis = Visible;
            if (wasVis) { Opacity = 0.0; Application.DoEvents(); Thread.Sleep(160); }
            byte[] snap = NativeMethods.CaptureScreenJpegBytes(1280, 76L);
            if (wasVis) Opacity = 1.0;

            if (snap != null && snap.Length > 500)
            {
                AttachAiPreviewImage(snap, "Bildschirmfoto");
                ShowToast("👁 Bildschirm aufgenommen!", "Vorschau unten sichtbar — jetzt einfach Frage tippen, 🎤 Sprechen oder Senden!", Theme.AccentGreen);
            }
            else
            {
                ShowToast("Screenshot-Hinweis", "Nutze Win+Shift+S und drücke Strg+V im Textfeld (oder Strg+Alt+K im Spiel).", Theme.AccentAmber);
            }
        }

        private void CaptureScreenForAiHotkeyAction()
        {
            if (_voiceRec.IsRecording && _aiPendingScreenJpeg != null)
            {
                _btnAiVoice.Text = "🎤 Sprechen";
                _btnAiVoice.FillColor = Color.FromArgb(40, 52, 74);
                byte[] wav = _voiceRec.StopAndGetWavBytes();
                if (wav != null && wav.Length >= 1200)
                {
                    ShowToast("✦ Sende Spielbild + Sprache...", "KI analysiert dein Spielbild und deine Frage!", Theme.AccentPurple);
                    SendAiQuestionAction(wav);
                }
                else
                {
                    ShowToast("👁 Spielbild bereit", "Sprache war zu kurz — öffne KI-Assistent & stelle deine Frage.", Theme.AccentCyan);
                }
                return;
            }

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                byte[] jpg = NativeMethods.CaptureScreenJpegBytes(1280, 76L);
                if (jpg == null || jpg.Length < 1000 || IsDisposed) return;
                BeginInvoke(new MethodInvoker(delegate()
                {
                    AttachAiPreviewImage(jpg, "Spiel-Hotkey Strg+Alt+K");
                    string prov = _cmbAiProvider.SelectedIndex == 1 ? "OpenAI" : (_cmbAiProvider.SelectedIndex == 2 ? "Ollama" : "Gemini");
                    string key = (_txtAiKey.Text ?? "").Trim();
                    if (prov == "Gemini" && !string.IsNullOrEmpty(key))
                    {
                        string micErr = _voiceRec.Start();
                        if (string.IsNullOrEmpty(micErr))
                        {
                            _btnAiVoice.Text = "■ Stopp";
                            _btnAiVoice.FillColor = Theme.AccentRed;
                            _lblAiStatus.Text = "● Spielbild erfasst + Mikrofon HÖRT ZU — sprich & drücke nochmal Strg+Alt+K!";
                            _lblAiStatus.ForeColor = Theme.AccentRed;
                            ShowToast("👁+🎤 Spielbild erfasst — sprich jetzt!", "Stell deine Frage und drücke nochmal Strg+Alt+K zum Absenden!", Theme.AccentGreen);
                            return;
                        }
                    }
                    ShowToast("👁 Bildschirm für KI erfasst!", "Foto hängt an — öffne KI-Assistent & sprich oder tippe deine Frage!", Theme.AccentGreen);
                    AddLog("KI-Vision: Bildschirm-Foto per Hotkey Strg+Alt+K erfasst (" + (jpg.Length / 1024) + " KB).");
                }));
            });
        }

        private void SendAiQuestionAction(byte[] wavAudio)
        {
            string question = (_txtAiInput.Text ?? "").Trim();
            bool isVoice = (wavAudio != null && wavAudio.Length > 0);
            bool hasPendingImg = (_aiPendingScreenJpeg != null && _aiPendingScreenJpeg.Length > 0);
            if (!isVoice && question.Length == 0)
            {
                if (hasPendingImg) question = "Schau dir dieses Bild von meinem Bildschirm genau an und erkläre mir, was du siehst oder wie ich das Problem lösen kann.";
                else { ShowToast("Frage eingeben", "Tippe eine Frage ein, füge mit Strg+V ein Bild ein oder klicke auf „🎤 Sprechen“.", Theme.AccentAmber); return; }
            }

            SaveAiSettingsFromUi();
            string prov = _settings.AiProvider;
            string mdl = _settings.AiModel;
            string key = AiAssistantEngine.LoadApiKey();
            string ep = _settings.AiCustomEndpoint;

            if (prov != "Ollama" && prov != "Offline" && string.IsNullOrEmpty(key) && string.IsNullOrEmpty(ep))
            {
                prov = "Offline";
            }

            byte[] attachedImg = _aiPendingScreenJpeg;
            _aiPendingScreenJpeg = null;
            bool captureFresh = (attachedImg == null && _aiIncludeLiveScreen);
            if (_btnAiScreen != null && attachedImg != null && !_aiIncludeLiveScreen)
            {
                _btnAiScreen.Text = "👁 Bild";
                _btnAiScreen.FillColor = Color.FromArgb(40, 52, 74);
            }

            if (captureFresh)
            {
                // Briefly minimize TrueClose so we see the game/desktop behind it cleanly!
                bool wasVis = Visible;
                if (wasVis) { Opacity = 0.0; Application.DoEvents(); Thread.Sleep(120); }
                attachedImg = NativeMethods.CaptureScreenJpegBytes(1280, 74L);
                if (wasVis) Opacity = 1.0;
            }
            bool hasImg = (attachedImg != null && attachedImg.Length > 0);

            _txtAiInput.Clear();
            _btnAiSend.Enabled = false;
            _pnlAiActions.Controls.Clear();
            _lblAiStatus.Text = (hasImg ? "👁 Bildschirm + " : "") + (isVoice ? ("Sprachnachricht an " + prov + "...") : ("Live-PC-Daten an " + prov + "..."));
            _lblAiStatus.ForeColor = Theme.AccentCyan;
            _txtAiChatLog.AppendText("\r\n\r\n──────────────────────────────\r\nDU: " + (hasImg ? "👁 [Bildschirm] " : "") + (isVoice ? "🎤 [Sprachnachricht]" : question) + "\r\n");

            byte[] imgToSend = attachedImg;
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string snapshot = BuildLivePcSnapshotForAi();
                AiChatResponse res;
                if (prov == "Offline")
                {
                    List<GameEntry> gList = (_games != null && _games.Count > 0) ? _games : GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
                    res = AiAssistantEngine.ProcessOfflineLocalCommand(snapshot, question, gList);
                }
                else
                {
                    res = AiAssistantEngine.SendChatQuery(prov, mdl, key, ep, snapshot, isVoice ? "Bitte verstehe und beantworte meine Sprachnachricht." : question, wavAudio, imgToSend);
                    if (!res.Success && !isVoice)
                    {
                        List<GameEntry> gList = (_games != null && _games.Count > 0) ? _games : GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
                        AiChatResponse offRes = AiAssistantEngine.ProcessOfflineLocalCommand(snapshot, question, gList);
                        if (offRes.Actions.Count > 0)
                        {
                            offRes.ReplyText = "(Kein " + prov + "-Server erreichbar → automatisch über Offline-Engine ausgeführt)\r\n\r\n" + offRes.ReplyText;
                            if (prov == "Ollama")
                                offRes.ReplyText += "\r\n\r\n(Tipp: Falls du zusätzlich ein lokales Ollama-Sprachmodell willst, tippe einfach „Installiere Ollama“.)";
                            res = offRes;
                        }
                        else if (prov == "Ollama")
                        {
                            res.ErrorMessage = "Ollama läuft lokal noch nicht auf http://localhost:11434. Tipp: Wähle „Lokal Offline“ (sofort ohne Ollama!) oder tippe „Installiere Ollama“.";
                        }
                    }
                }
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

                    if (!string.IsNullOrEmpty(res.UsedModel) && !string.Equals(_settings.AiModel, res.UsedModel, StringComparison.OrdinalIgnoreCase))
                    {
                        _txtAiModel.Text = res.UsedModel;
                        _settings.AiModel = res.UsedModel;
                        _settings.Save();
                    }

                    _lblAiStatus.Text = "✓ Antwort von " + prov + " (" + res.UsedModel + ")";
                    _lblAiStatus.ForeColor = Theme.AccentGreen;
                    _txtAiChatLog.AppendText("\r\nKI (" + res.UsedModel + "):\r\n" + res.ReplyText + "\r\n");
                    _txtAiChatLog.SelectionStart = _txtAiChatLog.TextLength;
                    _txtAiChatLog.ScrollToCaret();
                    if (hasImg && (!Visible || Form.ActiveForm != this))
                    {
                        string shortAns = (res.ReplyText ?? "").Replace("\r", " ").Replace("\n", " ").Trim();
                        if (shortAns.Length > 110) shortAns = shortAns.Substring(0, 110) + "...";
                        ShowToast("✦ KI-Antwort zu deinem Bild", shortAns, Theme.AccentPurple);
                    }

                    _pnlAiActions.Controls.Clear();
                    List<AiSuggestedAction> autoPromptList = new List<AiSuggestedAction>();
                    foreach (AiSuggestedAction act in res.Actions)
                    {
                        AiSuggestedAction localAct = act;
                        if (localAct.NeedsConfirmPopup && autoPromptList.Count < 3) autoPromptList.Add(localAct);
                        ModernButton ab = new ModernButton
                        {
                            Text = localAct.Label,
                            Size = new Size(Math.Max(154, TextRenderer.MeasureText(localAct.Label, Theme.FontBold75).Width + 24), 28),
                            FillColor = localAct.NeedsConfirmPopup ? Theme.AccentBlue : Theme.AccentGreen,
                            HoverColor = Color.FromArgb(56, 189, 248),
                            Font = Theme.FontBold75, Margin = new Padding(3, 2, 6, 2)
                        };
                        ab.Click += delegate(object s2, EventArgs e2)
                        {
                            if (ExecuteAiSuggestedAction(localAct, true)) { ab.Enabled = false; ab.Text = "✓ Ausgeführt"; }
                        };
                        _pnlAiActions.Controls.Add(ab);
                    }

                    if (autoPromptList.Count > 0)
                    {
                        StringBuilder qsb = new StringBuilder();
                        foreach (AiSuggestedAction pa in autoPromptList) qsb.AppendLine("• " + pa.Label);
                        DialogResult dr = MessageBox.Show(
                            this,
                            "Die KI schlägt folgende PC-Aktion(en) vor:\n\n" + qsb.ToString() + "\nMöchtest du das jetzt automatisch ausführen?",
                            "TrueClose KI — Aktion bestätigen",
                            MessageBoxButtons.YesNo,
                            MessageBoxIcon.Question
                        );
                        if (dr == DialogResult.Yes)
                        {
                            foreach (AiSuggestedAction pa in autoPromptList) ExecuteAiSuggestedAction(pa, false);
                        }
                    }
                }));
            });
        }

        private bool ExecuteAiSuggestedAction(AiSuggestedAction act, bool askConfirmIfSensitive)
        {
            if (act == null) return false;
            string param = AiAssistantEngine.SanitizeCommandArg(act.Parameter);

            if (askConfirmIfSensitive && act.NeedsConfirmPopup)
            {
                DialogResult dr = MessageBox.Show(
                    this,
                    "Aktion wirklich ausführen?\n\n" + act.Label,
                    "TrueClose KI — Sicherheits-Bestätigung",
                    MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question
                );
                if (dr != DialogResult.Yes) return false;
            }

            AddLog("KI-Aktion bestätigt: " + act.Code + (string.IsNullOrEmpty(param) ? "" : (" (" + param + ")")));

            if (act.Code == "LAUNCH_GAME" && param.Length >= 2)
            {
                return LaunchGameByNameAction(param);
            }
            if (act.Code == "OPEN_APP" && param.Length >= 2)
            {
                return LaunchAppByNameAction(param);
            }
            if (act.Code == "OPEN_URL" && param.Length >= 4)
            {
                return LaunchBrowserWithUrlAction(AiAssistantEngine.SanitizeUrlSpec(act.Parameter));
            }
            if (act.Code == "DELETE_PATH" && param.Length >= 2)
            {
                return SafeDeleteUserPathToRecycleBin(param);
            }
            if (act.Code == "INSTALL_APP" && param.Length >= 2)
            {
                string ps = string.Format("Write-Host 'TrueClose KI: Installiere {0} via Winget...' -ForegroundColor Cyan; winget install --name '{0}' --accept-package-agreements --accept-source-agreements; Write-Host ''; Read-Host 'Fertig! Enter zum Schliessen'", param);
                try { Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + ps + "\"") { UseShellExecute = true }); } catch { }
                ShowToast("↓ Installation gestartet", param + " wird über Winget installiert...", Theme.AccentBlue);
                return true;
            }
            if (act.Code == "UNINSTALL_APP" && param.Length >= 2)
            {
                if (AiAssistantEngine.IsProtectedSystemTarget(param))
                {
                    ShowToast("Geschützte Systemkomponente", param + " darf aus Sicherheitsgründen nicht automatisch deinstalliert werden.", Theme.AccentRed);
                    return false;
                }
                string ps = string.Format("Write-Host 'TrueClose KI: Deinstalliere {0} via Winget...' -ForegroundColor Yellow; winget uninstall --name '{0}' --accept-source-agreements; if ($LASTEXITCODE -ne 0) {{ Start-Process 'ms-settings:appsfeatures' }}; Write-Host ''; Read-Host 'Fertig! Enter zum Schliessen'", param);
                try { Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + ps + "\"") { UseShellExecute = true }); } catch { }
                ShowToast("🗑 Deinstallation gestartet", param + " wird entfernt...", Theme.AccentAmber);
                return true;
            }
            if (act.Code == "WINDOWS_UPDATE")
            {
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    try { using (Process pr = Process.Start(new ProcessStartInfo("usoclient.exe", "StartInteractiveScan") { CreateNoWindow = true, UseShellExecute = false })) pr.WaitForExit(3000); } catch { }
                });
                try { Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true }); } catch { }
                ShowToast("🔄 Windows Update gestartet", "Windows sucht jetzt direkt nach neuen Updates.", Theme.AccentGreen);
                return true;
            }
            if (act.Code == "WINGET_UPGRADE_ALL")
            {
                string ps = "Write-Host 'TrueClose KI: Aktualisiere alle PC-Apps via Winget...' -ForegroundColor Green; winget upgrade --all --accept-package-agreements --accept-source-agreements; Write-Host ''; Read-Host 'Fertig! Enter zum Schliessen'";
                try { Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + ps + "\"") { UseShellExecute = true }); } catch { }
                ShowToast("↑ App-Updates gestartet", "Winget aktualisiert alle veralteten Programme.", Theme.AccentGreen);
                return true;
            }
            if (act.Code == "OPEN_SETTINGS" && param.Length >= 2)
            {
                string t = param.ToLowerInvariant();
                try
                {
                    if (t.Contains("task")) Process.Start("taskmgr.exe");
                    else if (t.Contains("dev")) Process.Start("devmgmt.msc");
                    else if (t.Contains("core")) Process.Start(new ProcessStartInfo("windowsdefender://coreisolation") { UseShellExecute = true });
                    else if (t.Contains("app")) Process.Start(new ProcessStartInfo("ms-settings:appsfeatures") { UseShellExecute = true });
                    else if (t.Contains("sound")) Process.Start(new ProcessStartInfo("ms-settings:sound") { UseShellExecute = true });
                    else if (t.Contains("disp")) Process.Start(new ProcessStartInfo("ms-settings:display") { UseShellExecute = true });
                    else Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true });
                }
                catch { }
                return true;
            }

            if (act.Code == "CLEAN_BG") CleanBackgroundApps(false);
            else if (act.Code == "RAM_BOOST") RunRamBoost();
            else if (act.Code == "GAMING_TURBO") RunGamingTurbo();
            else if (act.Code == "POWER_BALANCED") { if (_ecoMaxActive) DeactivateMaxEcoMode(false); SetPowerPlan("381b4222-f694-41f0-9685-ff5bb260df2e", "Ausbalanciert"); }
            else if (act.Code == "ECO_MAX") ActivateMaxEcoMode();
            else if (act.Code == "ECO_OFF") DeactivateMaxEcoMode(true);
            else if (act.Code == "CLEAN_TEMP") CleanTempFiles();
            else if (act.Code == "CLEAN_SHADERS") CleanShaderCache();
            else if (act.Code == "FLUSH_DNS") FlushDnsCache();
            else if (act.Code == "CHECK_DRIVERS") { SelectPage(4); RunSystemAuditAsync(); }
            else if (act.Code == "MEDIA_KEY" && !string.IsNullOrEmpty(param))
            {
                string mk = param.Trim().ToUpperInvariant();
                if (mk == "PLAY" || mk == "PAUSE") NativeMethods.SendMediaKey(0xB3);
                else if (mk == "NEXT") NativeMethods.SendMediaKey(0xB0);
                else if (mk == "PREV") NativeMethods.SendMediaKey(0xB1);
                else if (mk == "MUTE") NativeMethods.SendMediaKey(0xAD);
                else if (mk == "VOLUP") { for (int vi = 0; vi < 5; vi++) { NativeMethods.SendMediaKey(0xAF); Thread.Sleep(20); } }
                else if (mk == "VOLDOWN") { for (int vi = 0; vi < 5; vi++) { NativeMethods.SendMediaKey(0xAE); Thread.Sleep(20); } }
                AddLog("KI-Aktion: Medien/Ton → " + mk);
            }
            else if (act.Code == "KILL_APP" && !string.IsNullOrEmpty(param))
            {
                if (AiAssistantEngine.IsProtectedSystemTarget(param)) return false;
                string target = param;
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    long kb; int cnt; int rem;
                    _engine.ExecuteVerifiedKill(target, null, new HashSet<uint>(), out kb, out cnt, out rem);
                    if (!IsDisposed)
                        BeginInvoke(new MethodInvoker(delegate() { ShowToast("KI-Aktion: " + target, cnt > 0 ? string.Format("{0} Prozess(e) beendet (~{1:F1} MB frei)", cnt, kb / 1024.0) : "Kein laufender Prozess gefunden.", Theme.AccentGreen); }));
                });
            }
            return true;
        }

        private bool LaunchGameByNameAction(string gameName)
        {
            if (_games == null || _games.Count == 0)
                _games = GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);

            string expandedName = AiAssistantEngine.ExpandCommonAlias(gameName ?? "");
            string targetClean = Regex.Replace(expandedName, "[^a-zA-Z0-9]", "").ToLowerInvariant();
            GameEntry best = null;
            int bestScore = 0;

            foreach (GameEntry g in _games)
            {
                string gn = (g.Name ?? "").Trim();
                string gClean = Regex.Replace(gn, "[^a-zA-Z0-9]", "").ToLowerInvariant();
                if (string.Equals(gn, gameName, StringComparison.OrdinalIgnoreCase) || gClean == targetClean)
                { best = g; bestScore = 100; break; }
                if (gClean.Contains(targetClean) && targetClean.Length >= 3)
                {
                    int sc = 70 - Math.Min(30, Math.Abs(gClean.Length - targetClean.Length));
                    if (sc > bestScore) { bestScore = sc; best = g; }
                }
                else if (targetClean.Contains(gClean) && gClean.Length >= 4)
                {
                    if (50 > bestScore) { bestScore = 50; best = g; }
                }
                else
                {
                    double sim = AiAssistantEngine.FuzzySimilarity(expandedName, gn);
                    int fsc = (int)Math.Round(sim * 68.0);
                    if (sim >= 0.65 && fsc > bestScore) { bestScore = fsc; best = g; }
                }
            }

            if (best == null)
            {
                if (LaunchAppByNameAction(gameName)) return true;
                ShowToast("Spiel nicht gefunden", "Konnte „" + gameName + "“ nicht in deiner Spiele-Bibliothek finden.", Theme.AccentAmber);
                return false;
            }

            if (_settings.AutoBoostOnGameStart) RunGamingTurbo();
            try
            {
                if (!string.IsNullOrEmpty(best.LaunchUri))
                    Process.Start(new ProcessStartInfo(best.LaunchUri) { UseShellExecute = true });
                else if (!string.IsNullOrEmpty(best.ExePath) && File.Exists(best.ExePath))
                    Process.Start(new ProcessStartInfo(best.ExePath) { WorkingDirectory = Path.GetDirectoryName(best.ExePath), UseShellExecute = true });
                else
                    return false;

                ShowToast("🎮 Starte " + best.Name, "Wird direkt gestartet (" + best.Source + ")...", Theme.AccentGreen);
                AddLog("KI-Aktion: Spiel gestartet → " + best.Name);
                return true;
            }
            catch
            {
                ShowToast("Start fehlgeschlagen", "Konnte " + best.Name + " nicht starten.", Theme.AccentAmber);
                return false;
            }
        }

        private bool LaunchAppByNameAction(string appName)
        {
            string raw = AiAssistantEngine.ExpandCommonAlias((appName ?? "").Trim());
            string low = raw.ToLowerInvariant();
            string clean = Regex.Replace(low, "[^a-z0-9]", "");
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string roaming = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            string progFiles = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string progFiles86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            try
            {
                if (clean == "steam")
                {
                    string sp = Path.Combine(progFiles86, @"Steam\steam.exe");
                    if (File.Exists(sp)) { Process.Start(sp); ShowToast("▶ Steam gestartet", "Steam wird geöffnet...", Theme.AccentGreen); return true; }
                    Process.Start(new ProcessStartInfo("steam://open/main") { UseShellExecute = true });
                    ShowToast("▶ Steam gestartet", "Steam wird geöffnet...", Theme.AccentGreen);
                    return true;
                }
                if (clean == "discord")
                {
                    string du = Path.Combine(localApp, @"Discord\Update.exe");
                    if (File.Exists(du)) { Process.Start(du, "--processStart Discord.exe"); ShowToast("▶ Discord gestartet", "Discord wird geöffnet...", Theme.AccentGreen); return true; }
                }
                if (clean == "spotify")
                {
                    string spExe = Path.Combine(roaming, @"Spotify\Spotify.exe");
                    if (File.Exists(spExe)) { Process.Start(spExe); ShowToast("▶ Spotify gestartet", "Spotify wird geöffnet...", Theme.AccentGreen); return true; }
                    Process.Start(new ProcessStartInfo("spotify:") { UseShellExecute = true });
                    return true;
                }
                if (clean == "explorer" || clean == "dateiexplorer") { Process.Start("explorer.exe"); return true; }
                if (clean == "notepad" || clean == "editor") { Process.Start("notepad.exe"); return true; }
                if (clean == "rechner" || clean == "calculator" || clean == "calc") { Process.Start("calc.exe"); return true; }
                if (clean == "paint" || clean == "mspaint") { Process.Start("mspaint.exe"); return true; }
                if (clean == "taskmanager" || clean == "taskmgr") { Process.Start("taskmgr.exe"); return true; }
                if (clean == "cmd" || clean == "eingabeaufforderung") { Process.Start("cmd.exe"); return true; }
                if (clean == "powershell" || clean == "terminal") { Process.Start("powershell.exe"); return true; }
                if (clean == "einstellungen" || clean == "settings") { Process.Start(new ProcessStartInfo("ms-settings:") { UseShellExecute = true }); return true; }
                if (clean == "microsoftstore" || clean == "store") { Process.Start(new ProcessStartInfo("ms-windows-store:") { UseShellExecute = true }); return true; }

                List<string> searchRoots = new List<string>
                {
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs"),
                    Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.StartMenu), "Programs"),
                    Environment.GetFolderPath(Environment.SpecialFolder.Desktop),
                    Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory)
                };
                string bestLnk = null;
                int bestLnkScore = 0;

                foreach (string root in searchRoots)
                {
                    if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                    Stack<string> dirs = new Stack<string>();
                    dirs.Push(root);
                    int visited = 0;
                    while (dirs.Count > 0 && visited < 250)
                    {
                        string cur = dirs.Pop();
                        visited++;
                        try
                        {
                            foreach (string f in Directory.GetFiles(cur, "*.lnk"))
                            {
                                string fn = Path.GetFileNameWithoutExtension(f);
                                string fnClean = Regex.Replace(fn.ToLowerInvariant(), "[^a-z0-9]", "");
                                if (fnClean.Contains("uninstall") || fnClean.Contains("deinstall")) continue;
                                if (fnClean == clean) { bestLnk = f; bestLnkScore = 100; break; }
                                if (fnClean.Contains(clean) && clean.Length >= 2)
                                {
                                    int sc = 80 - Math.Min(40, Math.Abs(fnClean.Length - clean.Length));
                                    if (sc > bestLnkScore) { bestLnkScore = sc; bestLnk = f; }
                                }
                                else if (clean.Length >= 3)
                                {
                                    double sim = AiAssistantEngine.FuzzySimilarity(clean, fnClean);
                                    int fsc = (int)Math.Round(sim * 74.0);
                                    if (sim >= 0.68 && fsc > bestLnkScore) { bestLnkScore = fsc; bestLnk = f; }
                                }
                            }
                            if (bestLnkScore == 100) break;
                            foreach (string sub in Directory.GetDirectories(cur)) dirs.Push(sub);
                        }
                        catch { }
                    }
                    if (bestLnkScore == 100) break;
                }

                if (!string.IsNullOrEmpty(bestLnk))
                {
                    Process.Start(new ProcessStartInfo(bestLnk) { UseShellExecute = true });
                    ShowToast("▶ " + Path.GetFileNameWithoutExtension(bestLnk), "App wird direkt geöffnet...", Theme.AccentGreen);
                    AddLog("KI-Aktion: App geöffnet → " + bestLnk);
                    return true;
                }

                string[] appPathRoots = new string[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\App Paths" };
                RegistryKey[] hives = new RegistryKey[] { Registry.LocalMachine, Registry.CurrentUser };
                foreach (RegistryKey hive in hives)
                {
                    try
                    {
                        using (RegistryKey rk = hive.OpenSubKey(appPathRoots[0], false))
                        {
                            if (rk == null) continue;
                            foreach (string sub in rk.GetSubKeyNames())
                            {
                                string sc = Regex.Replace(Path.GetFileNameWithoutExtension(sub).ToLowerInvariant(), "[^a-z0-9]", "");
                                if (sc == clean || (clean.Length >= 3 && sc.Contains(clean)))
                                {
                                    using (RegistryKey sk = rk.OpenSubKey(sub, false))
                                    {
                                        string exe = (Convert.ToString(sk != null ? sk.GetValue("") : null) ?? "").Trim().Trim('"');
                                        if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                                        {
                                            Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
                                            ShowToast("▶ " + raw, "App wird direkt geöffnet...", Theme.AccentGreen);
                                            AddLog("KI-Aktion: App geöffnet → " + exe);
                                            return true;
                                        }
                                    }
                                }
                            }
                        }
                    }
                    catch { }
                }

                if (_games != null && _games.Any(x => Regex.Replace((x.Name ?? "").ToLowerInvariant(), "[^a-z0-9]", "").Contains(clean)))
                    return LaunchGameByNameAction(raw);
            }
            catch { }

            ShowToast("App nicht gefunden", "Konnte „" + raw + "“ nicht auf dem PC finden.", Theme.AccentAmber);
            return false;
        }

        private bool LaunchBrowserWithUrlAction(string spec)
        {
            if (string.IsNullOrEmpty(spec)) return false;
            string browser = "Default";
            string url = spec.Trim();
            int bar = spec.IndexOf('|');
            if (bar > 0)
            {
                browser = spec.Substring(0, bar).Trim();
                url = spec.Substring(bar + 1).Trim();
            }
            if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                url = "https://" + url;

            string bLow = browser.ToLowerInvariant();
            string localApp = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);

            string browserExe = null;
            if (bLow.Contains("brave"))
            {
                string[] cands = new string[] { Path.Combine(pf, @"BraveSoftware\Brave-Browser\Application\brave.exe"), Path.Combine(localApp, @"BraveSoftware\Brave-Browser\Application\brave.exe") };
                foreach (string c in cands) if (File.Exists(c)) { browserExe = c; break; }
            }
            else if (bLow.Contains("chrome"))
            {
                string[] cands = new string[] { Path.Combine(pf, @"Google\Chrome\Application\chrome.exe"), Path.Combine(pf86, @"Google\Chrome\Application\chrome.exe"), Path.Combine(localApp, @"Google\Chrome\Application\chrome.exe") };
                foreach (string c in cands) if (File.Exists(c)) { browserExe = c; break; }
            }
            else if (bLow.Contains("edge"))
            {
                string[] cands = new string[] { Path.Combine(pf86, @"Microsoft\Edge\Application\msedge.exe"), Path.Combine(pf, @"Microsoft\Edge\Application\msedge.exe") };
                foreach (string c in cands) if (File.Exists(c)) { browserExe = c; break; }
            }
            else if (bLow.Contains("firefox"))
            {
                string[] cands = new string[] { Path.Combine(pf, @"Mozilla Firefox\firefox.exe"), Path.Combine(pf86, @"Mozilla Firefox\firefox.exe") };
                foreach (string c in cands) if (File.Exists(c)) { browserExe = c; break; }
            }
            else if (bLow.Contains("opera"))
            {
                string[] cands = new string[] { Path.Combine(localApp, @"Programs\Opera GX\opera.exe"), Path.Combine(localApp, @"Programs\Opera\opera.exe") };
                foreach (string c in cands) if (File.Exists(c)) { browserExe = c; break; }
            }

            try
            {
                if (!string.IsNullOrEmpty(browserExe))
                    Process.Start(new ProcessStartInfo(browserExe, "\"" + url + "\"") { UseShellExecute = false });
                else
                    Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });

                ShowToast("🌐 Browser geöffnet", browser + " → " + url, Theme.AccentGreen);
                AddLog("KI-Aktion: Browser geöffnet → " + browser + " | " + url);
                return true;
            }
            catch
            {
                ShowToast("Browser-Fehler", "Konnte URL nicht öffnen: " + url, Theme.AccentAmber);
                return false;
            }
        }

        private string ResolveSafeUserPath(string nameOrRel)
        {
            string clean = (nameOrRel ?? "").Trim().Trim('"');
            if (clean.Length < 2 || clean.Contains("..")) return null;

            string desk = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
            string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
            string downloads = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            string[] allowedRoots = new string[] { desk, downloads, docs };

            // If user passed an absolute path, verify it is STRICTLY inside Desktop / Downloads / Documents!
            if (Path.IsPathRooted(clean))
            {
                try
                {
                    string full = Path.GetFullPath(clean);
                    foreach (string root in allowedRoots)
                    {
                        if (!string.IsNullOrEmpty(root) && full.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                            if (Directory.Exists(full) || File.Exists(full)) return full;
                    }
                }
                catch { }
                return null;
            }

            // Strip optional "Desktop\" / "Downloads\" prefix
            string trimmed = Regex.Replace(clean, @"^(?i)(desktop|downloads|dokumente|documents)[\\/]", "").Trim();
            if (trimmed.Length == 0) return null;

            foreach (string root in allowedRoots)
            {
                if (string.IsNullOrEmpty(root) || !Directory.Exists(root)) continue;
                string direct = Path.Combine(root, trimmed);
                if (Directory.Exists(direct) || File.Exists(direct)) return direct;

                // Case-insensitive match on folder/file name (including without extension)
                try
                {
                    foreach (string d in Directory.GetDirectories(root))
                        if (string.Equals(Path.GetFileName(d), trimmed, StringComparison.OrdinalIgnoreCase)) return d;
                    foreach (string f in Directory.GetFiles(root))
                    {
                        string fn = Path.GetFileName(f);
                        if (string.Equals(fn, trimmed, StringComparison.OrdinalIgnoreCase) || string.Equals(Path.GetFileNameWithoutExtension(f), trimmed, StringComparison.OrdinalIgnoreCase))
                            return f;
                    }
                }
                catch { }
            }
            return null;
        }

        private bool SafeDeleteUserPathToRecycleBin(string targetSpec)
        {
            string fullPath = ResolveSafeUserPath(targetSpec);
            if (string.IsNullOrEmpty(fullPath))
            {
                ShowToast("Nicht gefunden", "„" + targetSpec + "“ wurde nicht auf Desktop, Downloads oder Dokumenten gefunden.", Theme.AccentAmber);
                return false;
            }

            bool ok = NativeMethods.MovePathToRecycleBin(fullPath);
            if (ok)
            {
                ShowToast("🗑 In Papierkorb verschoben", fullPath + " (jederzeit wiederherstellbar)", Theme.AccentGreen);
                AddLog("KI-Aktion: In Papierkorb verschoben → " + fullPath);
                return true;
            }
            ShowToast("Löschen fehlgeschlagen", "Konnte " + fullPath + " nicht in den Papierkorb verschieben.", Theme.AccentRed);
            return false;
        }

        private void RefreshRemoteUiLabels(string errorMsg)
        {
            if (_lblRemoteUrl == null) return;
            if (!string.IsNullOrEmpty(errorMsg))
            {
                if (_lblRemoteStatus != null) { _lblRemoteStatus.Text = "⚠ " + errorMsg; _lblRemoteStatus.ForeColor = Theme.AccentAmber; }
                _lblRemoteUrl.Text = "Server nicht gestartet — prüfe Firewall / Port 57890.";
                _lblRemoteUrl.ForeColor = Theme.AccentAmber;
                return;
            }
            if (!_settings.RemoteControlEnabled)
            {
                if (_lblRemoteStatus != null) { _lblRemoteStatus.Text = "Aus (0 % Last) — einschalten für Handy-Steuerung & Live-Bildschirm"; _lblRemoteStatus.ForeColor = Theme.TextSecondary; }
                _lblRemoteUrl.Text = "🏠 Heim-WLAN & 🌐 Fernzugriff deaktiviert";
                _lblRemoteUrl.ForeColor = Theme.TextDim;
                return;
            }
            string tsUrl = !string.IsNullOrEmpty(_activeHttpsUrl) ? _activeHttpsUrl : _remoteServer.GetTailscaleAccessUrl();
            string lanUrl = _remoteServer.GetLanAccessUrl();
            if (_lblRemoteStatus != null)
            {
                _lblRemoteStatus.Text = (_settings.RemoteRequirePin ? "🔒 Aktiv (mit PIN)" : "✓ Aktiv (Ohne PIN)") + "  •  Port " + _remoteServer.ActivePort;
                _lblRemoteStatus.ForeColor = Theme.AccentGreen;
            }
            if (!string.IsNullOrEmpty(tsUrl))
            {
                _lblRemoteUrl.Text = "🌐 Tailscale: " + tsUrl + "   |   🏠 WLAN: " + lanUrl;
                _lblRemoteUrl.ForeColor = Theme.AccentCyan;
                if (_btnCopyRemote != null) { _btnCopyRemote.Text = "🌐 Tailscale-Link"; _btnCopyRemote.FillColor = Color.FromArgb(28, 52, 88); }
            }
            else
            {
                _lblRemoteUrl.Text = "🏠 Heim-WLAN: " + lanUrl + "   |   🌐 Tailscale: nicht verbunden";
                _lblRemoteUrl.ForeColor = Theme.AccentCyan;
                if (_btnCopyRemote != null) { _btnCopyRemote.Text = "🌐 Tailscale-Link"; _btnCopyRemote.FillColor = Color.FromArgb(36, 42, 56); }
            }
        }

        private void OnMobileRemoteToggled()
        {
            bool wantOn = _tglMobileRemote.Checked;
            bool wantPin = (_tglRemotePin != null) ? _tglRemotePin.Checked : _settings.RemoteRequirePin;
            _settings.RemoteControlEnabled = wantOn;
            _settings.RemoteRequirePin = wantPin;
            if (string.IsNullOrEmpty(_settings.RemoteControlPin))
                _settings.RemoteControlPin = new Random().Next(100000, 999999).ToString();
            _settings.Save();

            if (wantOn)
            {
                if (!AppSettings.IsAutostartEnabled())
                {
                    AppSettings.SetAutostart(true);
                    if (_tglAutostart != null) _tglAutostart.Checked = true;
                }

                if (_remoteServer.IsRunning)
                {
                    _remoteServer.UpdatePinConfig(wantPin, _settings.RemoteControlPin);
                    string url = _remoteServer.GetAccessUrl();
                    RefreshRemoteUiLabels(null);
                    ShowToast(wantPin ? "🔒 PIN aktiviert" : "✓ PIN deaktiviert", "Sofort aktiv: " + url, Theme.AccentGreen);
                    return;
                }
                StartMobileRemoteInternal(false);
            }
            else
            {
                _remoteServer.Stop();
                RefreshRemoteUiLabels(null);
                AddLog("📱 Handy-Fernsteuerung gestoppt.");
            }
        }

        private void StartMobileRemoteInternal(bool silent)
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string err = _remoteServer.Start(_settings.RemoteRequirePin, _settings.RemoteControlPin, HandleRemotePhoneCommand, HandleRemotePhoneVoice, BuildMobileStatusJson, HandleRemotePhoneInput);
                if (IsDisposed || !IsHandleCreated) return;
                try
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (!string.IsNullOrEmpty(err))
                        {
                            RefreshRemoteUiLabels(err);
                            if (!silent) ShowToast("Handy-Remote Fehler", err, Theme.AccentAmber);
                            return;
                        }
                        string url = _remoteServer.GetAccessUrl();
                        RefreshRemoteUiLabels(null);
                        AddLog("📱 Handy-Fernsteuerung aktiv im WLAN (PIN=" + _settings.RemoteRequirePin + "): " + url);
                        if (!silent) ShowToast("📱 Handy-Remote aktiv!", "Im Handy-Browser öffnen: " + url, Theme.AccentGreen);
                    }));
                }
                catch { }
            });
        }

        private void HandleRemotePhoneInput(string act, string val, double nx, double ny)
        {
            try
            {
                if (act == "rel")
                {
                    NativeMethods.RemoteMouseRelative((int)Math.Round(nx), (int)Math.Round(ny));
                    return;
                }
                if (act == "clickcur" || act == "rclickcur" || act == "dblclickcur")
                {
                    NativeMethods.RemoteMouseClickAtCursor(act);
                    return;
                }
                if (act == "click" || act == "dblclick" || act == "rclick" || act == "move" || act == "down" || act == "up")
                {
                    NativeMethods.RemoteMouseClick(nx, ny, act);
                    return;
                }
                if (act == "scroll")
                {
                    int delta = 0; int.TryParse(val ?? "0", out delta);
                    if (delta != 0) NativeMethods.RemoteMouseScroll(delta);
                    return;
                }
                if (act == "key" || act == "text")
                {
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            try
                            {
                                if (act == "key")
                                {
                                    string k = (val ?? "").ToUpperInvariant();
                                    if (k == "ENTER") SendKeys.SendWait("{ENTER}");
                                    else if (k == "ESC") SendKeys.SendWait("{ESC}");
                                    else if (k == "BACKSPACE") SendKeys.SendWait("{BACKSPACE}");
                                    else if (k == "WIN")
                                    {
                                        NativeMethods.keybd_event(0x5B, 0, 0, UIntPtr.Zero);
                                        NativeMethods.keybd_event(0x5B, 0, 2, UIntPtr.Zero);
                                    }
                                }
                                else if (act == "text" && !string.IsNullOrEmpty(val))
                                {
                                    string escaped = Regex.Replace(val, @"([+^%~(){}\[\]])", "{$1}");
                                    SendKeys.SendWait(escaped);
                                }
                            }
                            catch { }
                        }));
                    }
                }
            }
            catch { }
        }

        private void EnableTailscaleHttpsAction()
        {
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    int port = _remoteServer.ActivePort > 0 ? _remoteServer.ActivePort : MobileRemoteServer.DefaultPort;
                    ProcessStartInfo psi = new ProcessStartInfo("tailscale", "serve --bg " + port);
                    psi.CreateNoWindow = true; psi.UseShellExecute = false;
                    psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                    string outTxt = ""; string errTxt = "";
                    using (Process pr = Process.Start(psi))
                    {
                        outTxt = pr.StandardOutput.ReadToEnd();
                        errTxt = pr.StandardError.ReadToEnd();
                        pr.WaitForExit(10000);
                    }
                    string combined = (outTxt + "\n" + errTxt).Trim();
                    Match m = Regex.Match(combined, @"https://[a-zA-Z0-9._-]+\.ts\.net[^\s]*");
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            if (m.Success)
                            {
                                string httpsUrl = m.Value.TrimEnd('/') + "/";
                                try { Clipboard.SetText(httpsUrl); } catch { }
                                _activeHttpsUrl = httpsUrl;
                                _settings.TailscaleHttpsUrl = httpsUrl;
                                _settings.Save();
                                RefreshRemoteUiLabels(null);
                                AddLog("🔒 Tailscale HTTPS aktiv (1-Klick Browser-Mic bereit!): " + httpsUrl);
                                ShowToast("🔒 Tailscale HTTPS aktiv!", "Link kopiert: " + httpsUrl + " (1-Klick 🎤 Reinreden im Browser!)", Theme.AccentGreen);
                            }
                            else
                            {
                                Match authLink = Regex.Match(combined, @"https://login\.tailscale\.com[^\s]+");
                                if (authLink.Success)
                                {
                                    try { Process.Start(new ProcessStartInfo(authLink.Value) { UseShellExecute = true }); } catch { }
                                    ShowToast("Einmalig HTTPS aktivieren", "Tailscale-Seite geöffnet — dort auf Enable klicken & danach nochmal 🔒 HTTPS drücken!", Theme.AccentCyan);
                                }
                                else
                                {
                                    string shortMsg = combined.Length > 140 ? combined.Substring(0, 140) : combined;
                                    ShowToast("Tailscale HTTPS Hinweis", shortMsg.Length > 0 ? shortMsg : "Tailscale ist nicht installiert oder nicht angemeldet.", Theme.AccentAmber);
                                }
                            }
                        }));
                    }
                }
                catch
                {
                    if (!IsDisposed && IsHandleCreated)
                        BeginInvoke(new MethodInvoker(delegate() { ShowToast("Tailscale nicht gefunden", "Installiere Tailscale für den festen HTTPS-Link von überall.", Theme.AccentAmber); }));
                }
            });
        }

        private void AllowFirewallForMobileRemote()
        {
            try
            {
                string psCmd = "Get-NetFirewallApplicationFilter | Where-Object {$_.Program -like '*TrueClose*'} | Get-NetFirewallRule | Remove-NetFirewallRule -ErrorAction SilentlyContinue; Get-NetFirewallRule -DisplayName '*TrueClose*' -ErrorAction SilentlyContinue | Remove-NetFirewallRule; New-NetFirewallRule -DisplayName 'TrueClose Mobile Remote' -Direction Inbound -Action Allow -Protocol TCP -LocalPort 57890-57895 -Profile Any | Out-Null";
                using (Process pr = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + psCmd + "\"") { Verb = "runas", UseShellExecute = true, WindowStyle = ProcessWindowStyle.Minimized }))
                {
                    if (pr != null) pr.WaitForExit(8000);
                }
                _settings.RemoteFirewallDone = true;
                _settings.Save();
                if (_btnFwRem != null) { _btnFwRem.Text = "✓ WLAN frei"; _btnFwRem.FillColor = Color.FromArgb(20, 62, 46); }
                AddLog("✓ Dauerhafte Windows-Firewall-Freigabe (Ports 57890–57895, dauerhaft gespeichert) eingerichtet.");
                ShowToast("✓ WLAN dauerhaft freigegeben!", "Bleibt auch nach jedem PC-Neustart automatisch aktiv.", Theme.AccentGreen);
            }
            catch { ShowToast("Abgebrochen", "Firewall-Freigabe wurde abgebrochen.", Theme.AccentAmber); }
        }

        private string BuildMobileStatusJson()
        {
            try
            {
                int cpuPct = _cpuMon.GetCpuPercent();
                NativeMethods.MEMORYSTATUSEX mem = NativeMethods.GetMemoryInfo();
                double gpuTemp = HardwareSensorProbe.ReadGpuTempFast(_hw.GpuName);
                string txt = string.Format("CPU {0}%  •  RAM {1}%{2}", cpuPct, mem.dwMemoryLoad, (gpuTemp > 15 && gpuTemp < 125) ? string.Format("  •  GPU {0:F0}°C", gpuTemp) : "");
                return "{\"ok\":true,\"status\":\"" + AiAssistantEngine.JsonEscape(txt) + "\"}";
            }
            catch { return "{\"ok\":true,\"status\":\"Verbunden\"}"; }
        }

        private byte[] ConvertPhoneAudioToWavIfPossible(byte[] rawAudio, string mime, out string finalMime)
        {
            finalMime = string.IsNullOrEmpty(mime) ? "audio/mp4" : mime.Split(';')[0].Trim().ToLowerInvariant();
            if (finalMime == "audio/wav" || finalMime == "audio/x-wav") { finalMime = "audio/wav"; return rawAudio; }
            string ff = ClipRecorderEngine.FindFfmpegPath();
            if (string.IsNullOrEmpty(ff) || !File.Exists(ff)) return rawAudio;
            string tmpIn = Path.Combine(Path.GetTempPath(), "tc_mvoice_" + Guid.NewGuid().ToString("N").Substring(0, 8) + ".bin");
            string tmpOut = tmpIn + ".wav";
            try
            {
                File.WriteAllBytes(tmpIn, rawAudio);
                ProcessStartInfo psi = new ProcessStartInfo(ff, string.Format("-y -hide_banner -loglevel error -i \"{0}\" -ac 1 -ar 16000 -f wav \"{1}\"", tmpIn, tmpOut));
                psi.CreateNoWindow = true; psi.UseShellExecute = false;
                using (Process pr = Process.Start(psi)) { pr.WaitForExit(6000); }
                if (File.Exists(tmpOut) && new FileInfo(tmpOut).Length > 800)
                {
                    byte[] wav = File.ReadAllBytes(tmpOut);
                    finalMime = "audio/wav";
                    return wav;
                }
            }
            catch { }
            finally
            {
                try { if (File.Exists(tmpIn)) File.Delete(tmpIn); } catch { }
                try { if (File.Exists(tmpOut)) File.Delete(tmpOut); } catch { }
            }
            return rawAudio;
        }

        private string HandleRemotePhoneVoice(byte[] rawAudio, string mime)
        {
            if (rawAudio == null || rawAudio.Length < 400)
                return "{\"ok\":false,\"reply\":\"Sprachaufnahme war zu kurz — bitte etwas länger sprechen.\"}";

            string key = AiAssistantEngine.LoadApiKey();
            if (_settings.AiProvider != "Gemini" || string.IsNullOrEmpty(key))
                return "{\"ok\":false,\"reply\":\"Für direkte Sprachnachrichten vom Handy bitte in TrueClose unter KI-Assistent deinen Gemini API-Key hinterlegen.\"}";

            string sendMime;
            byte[] sendAudio = ConvertPhoneAudioToWavIfPossible(rawAudio, mime, out sendMime);
            string snap = BuildLivePcSnapshotForAi();

            AiChatResponse res = AiAssistantEngine.SendChatQueryWithMime("Gemini", _settings.AiModel, key, _settings.AiCustomEndpoint, snap, "Bitte verstehe und führe meinen deutschen Sprachbefehl vom Handy direkt aus.", sendAudio, sendMime, null);
            if (!res.Success)
                return "{\"ok\":false,\"reply\":\"KI-Sprachfehler: " + AiAssistantEngine.JsonEscape(res.ErrorMessage ?? "Unbekannt") + "\"}";

            string heard = "";
            Match hm = Regex.Match(res.ReplyText ?? "", @"(?i)Verstanden:\s*([^\r\n]+)");
            if (hm.Success) heard = hm.Groups[1].Value.Trim();

            List<string> done = new List<string>();
            foreach (AiSuggestedAction act in res.Actions)
            {
                // Safety: do not blindly delete/uninstall from voice without text confirmation
                if (act.Code == "DELETE_PATH" || act.Code == "UNINSTALL_APP") continue;
                AiSuggestedAction localAct = act;
                if (!IsDisposed && IsHandleCreated)
                {
                    try { Invoke(new MethodInvoker(delegate() { ExecuteAiSuggestedAction(localAct, false); })); } catch { }
                    done.Add(localAct.Label);
                }
            }

            string finalReply = res.ReplyText ?? "";
            if (done.Count > 0) finalReply = "✓ Ausgeführt am PC:\n• " + string.Join("\n• ", done.ToArray()) + "\n\n" + finalReply;
            return "{\"ok\":true,\"heard\":\"" + AiAssistantEngine.JsonEscape(heard) + "\",\"reply\":\"" + AiAssistantEngine.JsonEscape(finalReply.Trim()) + "\"}";
        }

        private string HandleRemotePhoneCommand(string question, bool confirmed)
        {
            string q = (question ?? "").Trim();
            if (q.Length == 0) return "{\"ok\":false,\"reply\":\"Kein Befehl eingegeben.\"}";

            string snap = BuildLivePcSnapshotForAi();
            List<GameEntry> gList = (_games != null && _games.Count > 0) ? _games : GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);

            // Try fast offline command parser first; if no direct action matched and an online AI key is configured, ask the AI!
            AiChatResponse res = AiAssistantEngine.ProcessOfflineLocalCommand(snap, q, gList);
            if (res.Actions.Count == 0 && _settings.AiProvider != "Offline")
            {
                string key = AiAssistantEngine.LoadApiKey();
                if (_settings.AiProvider == "Ollama" || !string.IsNullOrEmpty(key))
                {
                    AiChatResponse onlineRes = AiAssistantEngine.SendChatQuery(_settings.AiProvider, _settings.AiModel, key, _settings.AiCustomEndpoint, snap, q, null, null);
                    if (onlineRes.Success) res = onlineRes;
                }
            }

            // Destructive actions from phone require explicit second tap on phone (confirmed == true)!
            AiSuggestedAction destructive = res.Actions.FirstOrDefault(a => a.Code == "DELETE_PATH" || a.Code == "UNINSTALL_APP" || a.Code == "KILL_APP");
            if (destructive != null && !confirmed)
            {
                string detail = destructive.Label;
                if (destructive.Code == "DELETE_PATH")
                {
                    string resolved = ResolveSafeUserPath(destructive.Parameter);
                    if (string.IsNullOrEmpty(resolved))
                        return "{\"ok\":false,\"reply\":\"Ordner/Datei '" + AiAssistantEngine.JsonEscape(destructive.Parameter) + "' wurde auf Desktop, Downloads oder Dokumenten nicht gefunden.\"}";
                    detail = "In Papierkorb: " + resolved;
                }
                return "{\"ok\":true,\"needsConfirm\":true,\"confirmLabel\":\"" + AiAssistantEngine.JsonEscape(detail) + "\",\"reply\":\"Sicherheits-Bestätigung nötig:\\n" + AiAssistantEngine.JsonEscape(detail) + "\"}";
            }

            List<string> done = new List<string>();
            foreach (AiSuggestedAction act in res.Actions)
            {
                AiSuggestedAction localAct = act;
                if (!IsDisposed && IsHandleCreated)
                {
                    try { Invoke(new MethodInvoker(delegate() { ExecuteAiSuggestedAction(localAct, false); })); } catch { }
                    done.Add(localAct.Label);
                }
            }

            string finalReply = res.ReplyText ?? "";
            if (done.Count > 0) finalReply = "✓ Ausgeführt am PC:\n• " + string.Join("\n• ", done.ToArray()) + "\n\n" + finalReply;
            return "{\"ok\":true,\"reply\":\"" + AiAssistantEngine.JsonEscape(finalReply.Trim()) + "\"}";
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

        private string BuildExtraDevRuntimeInfo()
        {
            StringBuilder sb = new StringBuilder();
            try
            {
                float dpiX = 96f;
                using (Graphics g = CreateGraphics()) dpiX = g.DpiX;
                sb.AppendLine(string.Format("Fenster: {0}x{1} (Client {2}x{3}) | DPI={4:F0} ({5:F0}%)", Width, Height, ClientSize.Width, ClientSize.Height, dpiX, dpiX * 100f / 96f));
                NativeMethods.MEMORYSTATUSEX mem = NativeMethods.GetMemoryInfo();
                double usedGB = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
                double totGB = mem.ullTotalPhys / (1024.0 * 1024.0 * 1024.0);
                double gpuT = HardwareSensorProbe.ReadGpuTempFast(_hw.GpuName);
                sb.AppendLine(string.Format("Live-Last: CPU={0}% | RAM={1}% ({2:F1}/{3:F0} GB) | GPU-Temp={4:F0}C | EcoMax={5}", _cpuMon.GetCpuPercent(), mem.dwMemoryLoad, usedGB, totGB, gpuT, _ecoMaxActive ? "AN" : "AUS"));
                sb.AppendLine("Engine-Status: " + _engine.GetDevEngineStateSummary());
                sb.AppendLine(string.Format("Remote/Netz: Running={0} Port={1} LAN={2} Tailscale={3} HTTPS={4}",
                    _remoteServer.IsRunning, _remoteServer.ActivePort, MobileRemoteServer.GetLocalLanIp(),
                    string.IsNullOrEmpty(MobileRemoteServer.GetTailscaleIp()) ? "AUS" : "AKTIV",
                    string.IsNullOrEmpty(_activeHttpsUrl) ? "AUS" : "GESPEICHERT"));
                sb.AppendLine(string.Format("ClipEngine: Replay={0} Direct={1} ActiveEncoder={2} Audio={3}", _clipEngine.IsReplayActive, _clipEngine.IsDirectRecording, _clipEngine.ActiveEncoder, _clipEngine.ActiveAudioSummary));
                sb.AppendLine("Letzte Aufnahme-Bilanz: " + _clipEngine.LastRecordingSummary);
                if (!string.IsNullOrEmpty(_clipEngine.LastFfmpegArgs) && _clipEngine.LastFfmpegArgs != "-")
                    sb.AppendLine("Letzter FFmpeg-Befehl: " + _clipEngine.LastFfmpegArgs);
                List<string> ffTail = _clipEngine.GetLastFfmpegLogTail();
                if (ffTail.Count > 0)
                {
                    sb.AppendLine("Letzte FFmpeg-Meldungen (" + ffTail.Count + "):");
                    foreach (string fl in ffTail) sb.AppendLine("    | " + fl);
                }
                int tp; HashSet<uint> op;
                List<ProcessSummary> topApps = _engine.GetRunningUserApps(_settings, out tp, out op);
                int maxApps = DiagnosticsManager.DevModeEnabled ? 25 : 8;
                sb.AppendLine("Top-" + maxApps + " Nutzer-Apps & Klassifizierung (gesamt " + tp + " Windows-Proz.):");
                int c = 0;
                foreach (ProcessSummary a in topApps.OrderByDescending(x => x.RamKB))
                {
                    if (c >= maxApps) break;
                    string pathInfo = (DiagnosticsManager.DevModeEnabled && !string.IsNullOrEmpty(a.ExePath)) ? (" | " + a.ExePath) : "";
                    sb.AppendLine(string.Format("    * {0} ({1}): {2} Proz., {3:F0} MB, [{4}]{5}", a.DisplayName, a.Name, a.Count, a.RamKB / 1024.0, a.Status, pathInfo));
                    c++;
                }
            }
            catch { }
            try
            {
                List<StartupItem> stItems = CollectAllStartupItems();
                int activeSt = stItems.Count(x => x.Enabled);
                sb.AppendLine("Autostart-Eintraege (" + activeSt + " aktiv / " + stItems.Count + " gesamt):");
                foreach (StartupItem si in stItems)
                    sb.AppendLine(string.Format("    * [{0}] [{1}] ({2}) {3} -> {4}", si.Enabled ? "AN" : "AUS", si.Tag, si.Source, si.Name, si.Command));
            }
            catch { }
            try
            {
                sb.AppendLine();
                sb.Append(_perfTracker.BuildDiagnosticsSection(_settings.LifetimeFreedMB, _settings.LifetimeKilledProcesses, _settings.AutoBgCleanIntervalSec, _engine.ActiveRespawnCooldownCount));
            }
            catch { }
            return sb.ToString();
        }

        private volatile bool _diagExporting;

        private void ExportDiagnosticsNow()
        {
            if (_diagExporting) return;
            _diagExporting = true;
            string extraUiInfo = BuildExtraDevRuntimeInfo();
            ShowToast("⏳ Erstelle Diagnose...", DiagnosticsManager.DevModeEnabled ? "Sammle TC-DEV Tiefen-Telemetrie & Crash-Logs (ca. 2–4 Sek.)..." : "Speichere Diagnose-Bericht...", Theme.AccentCyan);
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    if (_games.Count == 0) _games = GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
                    string outPath = DiagnosticsManager.ExportFullReport(_hw, _games, _lastAudit, _settings, extraUiInfo);
                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            AddLog("Diagnose-Bericht gespeichert: " + outPath);
                            ShowToast("✓ Diagnose-Datei gespeichert", "Liegt auf deinem Desktop: " + Path.GetFileName(outPath), Theme.AccentGreen);
                            try { Process.Start("explorer.exe", "/select,\"" + outPath + "\""); } catch { }
                        }));
                    }
                }
                catch (Exception ex)
                {
                    if (!IsDisposed && IsHandleCreated)
                        try { BeginInvoke(new MethodInvoker(delegate() { ShowToast("Diagnose-Fehler", ex.Message, Theme.AccentAmber); })); } catch { }
                }
                finally { _diagExporting = false; }
            });
        }

        private void ReportBugOnGitHubAction()
        {
            if (_games.Count == 0) _games = GameScanner.ScanAllGames(_settings.CustomGameExes, _settings.CustomGameConfigs);
            string outPath = DiagnosticsManager.ExportFullReport(_hw, _games, _lastAudit, _settings, BuildExtraDevRuntimeInfo());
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
            _listDrivers.Resize += delegate(object s, EventArgs e) { _listDrivers.Invalidate(); };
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
                int inner = Math.Max(360, w - 32);
                int g = 8;
                int bw1 = Math.Max(80, (int)(inner * 0.20));
                int bw2 = Math.Max(90, (int)(inner * 0.24));
                int bw3 = Math.Max(74, (int)(inner * 0.19));
                int bw4 = Math.Max(110, inner - bw1 - bw2 - bw3 - g * 3);
                _btnAuditRefresh.SetBounds(16, 314, bw1, 34);
                _btnDriverDownload.SetBounds(16 + bw1 + g, 314, bw2, 34);
                btnDrvSearch.SetBounds(16 + bw1 + bw2 + g * 2, 314, bw3, 34);
                btnMarkCurrent.SetBounds(16 + bw1 + bw2 + bw3 + g * 3, 314, bw4, 34);
                scroll.ResumeLayout(true);
                scroll.SuppressHorizontalScroll();
                _listDrivers.Invalidate();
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
                    _lblXmpSummary.Text = string.Format("System: {0}   •   Board: {1} {2}{3}   •   BIOS: {4}", res.OsVersionLabel, res.BoardManufacturer, res.BoardProduct, revText, res.BiosVersion);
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
                    DiagnosticsManager.RecordDevSnapshot("AUDIT", string.Format("Board={0} Rev={1} BIOS={2} WU={3} Drivers={4}", res.BoardProduct, res.BoardRevision, res.BiosVersion, res.PendingWinDriverUpdates, res.Drivers.Count));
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

                Color icoCol = (pr.Id == "Spotify" || pr.Id == "WhatsApp") ? Theme.AccentGreen : ((pr.Id == "Discord" || pr.Id == "Twitch") ? Theme.AccentPurple : ((pr.Id == "AppleMusic") ? Color.FromArgb(250, 45, 72) : Theme.AccentCyan));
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

            // Card 2: Einstellungen (Puffer, Auflösung, FPS, AV1/HEVC/H264 Encoder, Video-Qualität, Audio-Qualität, Audio-Mixer & Spuren)
            RoundedCard cfgCard = new RoundedCard { Location = new Point(0, 174), Size = new Size(780, 344), AccentTopColor = Theme.AccentPurple };
            scroll.Controls.Add(cfgCard);
            cfgCard.Controls.Add(new Label { Text = "Video- & Audio-Qualität (Hardware-beschleunigt, extrem sparsam)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(16, 12), Size = new Size(560, 20), UseMnemonic = false });

            cfgCard.Controls.Add(new Label { Text = "Clip-Länge (Puffer):", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 44), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipDuration = new ComboBox { Location = new Point(154, 40), Size = new Size(166, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipDuration.Items.AddRange(new object[] { "30 Sekunden", "1 Minute", "2 Minuten", "5 Minuten", "10 Minuten", "15 Minuten", "30 Minuten", "45 Minuten", "60 Minuten" });
            _cmbClipDuration.SelectedIndex = Math.Max(0, Math.Min(_cmbClipDuration.Items.Count - 1, _settings.ClipDurationIdx));
            _cmbClipDuration.SelectedIndexChanged += delegate(object s, EventArgs e) { _settings.ClipDurationIdx = _cmbClipDuration.SelectedIndex; _settings.Save(); };
            cfgCard.Controls.Add(_cmbClipDuration);

            cfgCard.Controls.Add(new Label { Text = "Auflösung:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(342, 44), Size = new Size(80, 22), UseMnemonic = false });
            _cmbClipRes = new ComboBox { Location = new Point(426, 40), Size = new Size(166, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipRes.Items.AddRange(new object[] { "Auto (Optimal für deinen PC)", "Original (" + _hw.ScreenWidth + "×" + _hw.ScreenHeight + ")", "1440p (Seitenverhältnis ok)", "1080p (Flüssig & Scharf)", "720p (Ultra-Sparsam)" });
            _cmbClipRes.SelectedIndex = Math.Max(0, Math.Min(_cmbClipRes.Items.Count - 1, _settings.ClipResIdx));
            _cmbClipRes.SelectedIndexChanged += delegate(object s, EventArgs e) { _settings.ClipResIdx = _cmbClipRes.SelectedIndex; _settings.Save(); };
            cfgCard.Controls.Add(_cmbClipRes);

            cfgCard.Controls.Add(new Label { Text = "FPS:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(604, 44), Size = new Size(38, 22), UseMnemonic = false });
            _cmbClipFps = new ComboBox { Location = new Point(646, 40), Size = new Size(116, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipFps.Items.AddRange(new object[] { "60 FPS", "30 FPS", "120 FPS (Ultra)" });
            _cmbClipFps.SelectedIndex = Math.Max(0, Math.Min(_cmbClipFps.Items.Count - 1, _settings.ClipFpsIdx));
            _cmbClipFps.SelectedIndexChanged += delegate(object s, EventArgs e) { _settings.ClipFpsIdx = _cmbClipFps.SelectedIndex; _settings.Save(); };
            cfgCard.Controls.Add(_cmbClipFps);

            cfgCard.Controls.Add(new Label { Text = "GPU-Codec:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 82), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipEncoder = new ComboBox { Location = new Point(154, 78), Size = new Size(270, 26), DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipEncoder.Items.AddRange(new object[] { "Auto (Neuester GPU-Encoder: AV1 → HEVC → H.264)", "AV1 Hardware (Neuester Codec — AMD/NVIDIA/Intel)", "HEVC / H.265 Hardware (Sehr scharf)", "H.264 Hardware (Maximale Kompatibilität)", "CPU (libx264 Fallback)" });
            _cmbClipEncoder.SelectedIndex = Math.Max(0, Math.Min(_cmbClipEncoder.Items.Count - 1, _settings.ClipEncoderIdx));
            _cmbClipEncoder.SelectedIndexChanged += delegate(object s, EventArgs e) { _settings.ClipEncoderIdx = _cmbClipEncoder.SelectedIndex; _settings.Save(); };
            cfgCard.Controls.Add(_cmbClipEncoder);

            cfgCard.Controls.Add(new Label { Text = "Video-Qualität:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(442, 82), Size = new Size(106, 22), UseMnemonic = false });
            _cmbClipQuality = new ComboBox { Location = new Point(552, 78), Size = new Size(210, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipQuality.Items.AddRange(new object[] { "Sparsam", "Ausgewogen", "Ultra (Max. Grafik)" });
            _cmbClipQuality.SelectedIndex = Math.Max(0, Math.Min(_cmbClipQuality.Items.Count - 1, _settings.ClipQualityIdx));
            _cmbClipQuality.SelectedIndexChanged += delegate(object s, EventArgs e) { _settings.ClipQualityIdx = _cmbClipQuality.SelectedIndex; _settings.Save(); };
            cfgCard.Controls.Add(_cmbClipQuality);

            cfgCard.Controls.Add(new Label { Text = "Audio-Qualität:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 120), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipAudioQuality = new ComboBox { Location = new Point(154, 116), Size = new Size(608, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipAudioQuality.Items.AddRange(new object[] { "Studio / Media-Player-Optimal (320k AAC Stereo — MP4, 100 % ruckel- & crashfrei)", "Verlustfrei Studio (FLAC Lossless — MKV, empfohlen für VLC / Schnittprogramme)", "Kompakt / Sparsam (192k AAC Stereo — Kleine Dateien, MP4)" });
            _cmbClipAudioQuality.SelectedIndex = Math.Max(0, Math.Min(_cmbClipAudioQuality.Items.Count - 1, _settings.ClipAudioQualityIdx));
            _cmbClipAudioQuality.SelectedIndexChanged += delegate(object s, EventArgs e) { _settings.ClipAudioQualityIdx = _cmbClipAudioQuality.SelectedIndex; _settings.Save(); };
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

            cfgCard.Controls.Add(new Label { Text = "Aufnahme-Modus:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 234), Size = new Size(134, 22), UseMnemonic = false });
            _cmbClipCaptureMode = new ComboBox { Location = new Point(154, 230), Size = new Size(608, 26), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, DropDownStyle = ComboBoxStyle.DropDownList, BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary };
            _cmbClipCaptureMode.Items.AddRange(new object[]
            {
                "Auto (WGC GPU — 1:1 Desktop-Farben wie OBS, HDR-sicher)",
                "GDI (100 % Original-Desktop-Farben wie erste Version)",
                "DXGI (ddagrab — nur für reines SDR ohne Windows-HDR)"
            });
            _cmbClipCaptureMode.SelectedIndex = Math.Max(0, Math.Min(_cmbClipCaptureMode.Items.Count - 1, _settings.ClipCaptureModeIdx));
            _cmbClipCaptureMode.SelectedIndexChanged += delegate(object s, EventArgs e) { _settings.ClipCaptureModeIdx = _cmbClipCaptureMode.SelectedIndex; _settings.Save(); };
            cfgCard.Controls.Add(_cmbClipCaptureMode);

            Label lblSysVolTitle = new Label { Text = "PC-Lautstärke:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(16, 272), Size = new Size(134, 22), UseMnemonic = false };
            cfgCard.Controls.Add(lblSysVolTitle);
            _trkClipSysVol = new TrackBar { Location = new Point(150, 266), Size = new Size(155, 28), Minimum = 0, Maximum = 200, SmallChange = 5, LargeChange = 10, TickStyle = TickStyle.None, Value = Math.Max(0, Math.Min(200, _settings.ClipSysVolPct)), BackColor = Theme.CardBg };
            _lblClipSysVolVal = new Label { Text = _trkClipSysVol.Value + " %", Font = Theme.FontBold85, ForeColor = Theme.AccentCyan, Location = new Point(308, 272), Size = new Size(50, 22), UseMnemonic = false };
            _trkClipSysVol.ValueChanged += delegate(object s, EventArgs e)
            {
                int v = _trkClipSysVol.Value;
                _lblClipSysVolVal.Text = (v == 0) ? "Stumm" : (v + " %");
                _settings.ClipSysVolPct = v;
                _clipEngine.SetLiveSysVolume(v);
            };
            _trkClipSysVol.MouseUp += delegate(object s, MouseEventArgs e) { _settings.Save(); };
            cfgCard.Controls.Add(_trkClipSysVol);
            cfgCard.Controls.Add(_lblClipSysVolVal);

            Label lblMicVolTitle = new Label { Text = "Mic-Lautstärke:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(372, 272), Size = new Size(112, 22), UseMnemonic = false };
            cfgCard.Controls.Add(lblMicVolTitle);
            _trkClipMicVol = new TrackBar { Location = new Point(486, 266), Size = new Size(155, 28), Minimum = 0, Maximum = 200, SmallChange = 5, LargeChange = 10, TickStyle = TickStyle.None, Value = Math.Max(0, Math.Min(200, _settings.ClipMicVolPct)), BackColor = Theme.CardBg };
            _lblClipMicVolVal = new Label { Text = _trkClipMicVol.Value + " %", Font = Theme.FontBold85, ForeColor = Theme.AccentPurple, Location = new Point(644, 272), Size = new Size(56, 22), UseMnemonic = false };
            _trkClipMicVol.ValueChanged += delegate(object s, EventArgs e)
            {
                int v = _trkClipMicVol.Value;
                _lblClipMicVolVal.Text = (v == 0) ? "Stumm" : (v + " %");
                _settings.ClipMicVolPct = v;
            };
            _trkClipMicVol.MouseUp += delegate(object s, MouseEventArgs e) { _settings.Save(); };
            cfgCard.Controls.Add(_trkClipMicVol);
            cfgCard.Controls.Add(_lblClipMicVolVal);

            _lblClipAudioTracks = new Label
            {
                Text = "Erkannte Audiospuren: Prüfe aktive Windows-Geräte...",
                Font = Theme.FontReg8, ForeColor = Theme.TextDim,
                Location = new Point(16, 308), Size = new Size(746, 22),
                Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right,
                AutoEllipsis = true, UseMnemonic = false
            };
            cfgCard.Controls.Add(_lblClipAudioTracks);

            // Card 3: Steuerung (Replay-Puffer & Normalaufnahme)
            RoundedCard ctrlCard = new RoundedCard { Location = new Point(0, 532), Size = new Size(780, 152), AccentTopColor = Theme.AccentRed };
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
                scroll.PlaceAt(ctrlCard, 0, 532); ctrlCard.Width = w;

                int halfVolW = Math.Max(90, Math.Min(175, (w - 430) / 2));
                _trkClipSysVol.SetBounds(150, 266, halfVolW, 28);
                _lblClipSysVolVal.SetBounds(_trkClipSysVol.Right + 4, 272, 50, 22);
                int micTitleX = _lblClipSysVolVal.Right + 10;
                lblMicVolTitle.SetBounds(micTitleX, 272, 108, 22);
                _trkClipMicVol.SetBounds(lblMicVolTitle.Right + 2, 266, Math.Max(90, Math.Min(halfVolW, w - 74 - lblMicVolTitle.Right)), 28);
                _lblClipMicVolVal.SetBounds(_trkClipMicVol.Right + 4, 272, 56, 22);

                int inner = Math.Max(360, w - 32);
                int g = 8;
                int b1 = Math.Max(120, (int)(inner * 0.34));
                int b2 = Math.Max(120, (int)(inner * 0.35));
                int b3 = Math.Max(105, inner - b1 - b2 - g * 2);
                _btnReplayToggle.SetBounds(16, 92, b1, 36);
                _btnSaveClipNow.SetBounds(16 + b1 + g, 92, b2, 36);
                _btnDirectRecToggle.SetBounds(16 + b1 + b2 + g * 2, 92, b3, 36);

                int fpsW = 114;
                int fpsX = Math.Max(380, w - 16 - fpsW);
                _cmbClipFps.SetBounds(fpsX, 40, fpsW, 26);
                int resW = Math.Max(120, Math.Min(175, (fpsX - 240) / 2));
                int durW = Math.Max(110, Math.Min(166, fpsX - 240 - resW));
                _cmbClipDuration.SetBounds(154, 40, durW, 26);
                _cmbClipRes.SetBounds(Math.Max(154 + durW + 74, fpsX - 46 - resW), 40, resW, 26);

                int encW = Math.Max(160, Math.Min(270, (w - 290)));
                _cmbClipEncoder.SetBounds(154, 78, encW, 26);
                int qualX = Math.Max(154 + encW + 106, w - 16 - 160);
                _cmbClipQuality.SetBounds(qualX, 78, Math.Max(96, w - 16 - qualX), 26);

                scroll.ResumeLayout(true);
                scroll.SuppressHorizontalScroll();
            };
            scroll.Resize += delegate(object s, EventArgs e) { layoutClips(); };
            layoutClips();

            // Zero-overhead recording clock: ONLY runs while recording or replay buffer is active (0% CPU when idle!)
            _clipClockTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _clipClockTimer.Tick += delegate(object s, EventArgs e) { UpdateClipLiveClock(); };
        }

        private string GetSelectedWasapiDeviceId()
        {
            string sel = Convert.ToString(_cmbClipSysAudio != null ? _cmbClipSysAudio.SelectedItem : null) ?? "";
            string devId;
            if (_wasapiDeviceMap.TryGetValue(sel, out devId)) return devId;
            return null;
        }

        private void UpdateClipLiveClock()
        {
            if (IsDisposed || _lblClipLiveStatus == null) return;
            if (_clipEngine.IsDirectRecording)
            {
                if (!_clipEngine.IsDirectProcessAlive())
                {
                    _clipClockTimer.Stop();
                    _btnDirectRecToggle.Text = "● Normal aufnehmen";
                    _btnDirectRecToggle.FillColor = Theme.AccentRed;
                    _btnDirectRecToggle.Enabled = true;
                    _lblClipLiveStatus.Text = "⚠ Aufnahme wurde unerwartet beendet — bitte erneut starten.";
                    _lblClipLiveStatus.ForeColor = Theme.AccentAmber;
                    return;
                }
                TimeSpan el = _clipEngine.DirectElapsed;
                string ts = string.Format("{0:D2}:{1:D2}:{2:D2}", (int)el.TotalHours, el.Minutes, el.Seconds);
                _lblClipLiveStatus.Text = string.Format("● AUFNAHME LÄUFT  [{0}]  •  {1}  •  Ton: {2}", ts, _clipEngine.ActiveEncoder, _clipEngine.ActiveAudioSummary);
                _lblClipLiveStatus.ForeColor = Theme.AccentRed;
                return;
            }
            if (_clipEngine.IsReplayActive)
            {
                if (!_clipEngine.IsReplayProcessAlive())
                {
                    _clipClockTimer.Stop();
                    _btnReplayToggle.Text = "▶ Replay-Puffer starten";
                    _btnReplayToggle.FillColor = Theme.AccentGreen;
                    _btnReplayToggle.Enabled = true;
                    _btnSaveClipNow.Enabled = false;
                    _lblClipLiveStatus.Text = "⚠ Replay-Puffer wurde unerwartet beendet — bitte neu starten.";
                    _lblClipLiveStatus.ForeColor = Theme.AccentAmber;
                    return;
                }
                TimeSpan el = _clipEngine.ReplayElapsed;
                string ts = string.Format("{0:D2}:{1:D2}:{2:D2}", (int)el.TotalHours, el.Minutes, el.Seconds);
                _lblClipLiveStatus.Text = string.Format("● REPLAY-PUFFER LÄUFT  [{0} | max. {1}]  •  {2} FPS  •  {3}  •  Ton: {4}  (Strg+Alt+R)",
                    ts, _activeReplayDurTxt, _activeReplayFps, _clipEngine.ActiveEncoder, _clipEngine.ActiveAudioSummary);
                _lblClipLiveStatus.ForeColor = Theme.AccentGreen;
                return;
            }
            _clipClockTimer.Stop();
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
                List<KeyValuePair<string, string>> wasapiRenderDevs = WasapiLoopbackPipe.ListActiveRenderEndpoints();

                if (IsDisposed) return;
                BeginInvoke(new MethodInvoker(delegate()
                {
                    if (!string.IsNullOrEmpty(ff))
                    {
                        _lblClipEngineStatus.Text = string.Format("✓ Bereit — Auto-Encoder: {0}  •  {1} Ausgabe- & {2} Mic-Spur(en) erkannt", bestEnc, wasapiRenderDevs.Count, audioDevs.Count);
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

                    _wasapiDeviceMap.Clear();
                    _cmbClipSysAudio.Items.Clear();
                    _cmbClipSysAudio.Items.Add(ClipRecorderEngine.WasapiSystemAudioLabel);
                    foreach (KeyValuePair<string, string> wd in wasapiRenderDevs)
                    {
                        string wLabel = "[WASAPI] " + wd.Value;
                        if (!_wasapiDeviceMap.ContainsKey(wLabel))
                        {
                            _wasapiDeviceMap[wLabel] = wd.Key;
                            _cmbClipSysAudio.Items.Add(wLabel);
                        }
                    }
                    foreach (string d in audioDevs)
                        if (d.IndexOf("Stereomix", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("Stereo Mix", StringComparison.OrdinalIgnoreCase) >= 0 || d.IndexOf("CABLE Output", StringComparison.OrdinalIgnoreCase) >= 0)
                            _cmbClipSysAudio.Items.Add(d);
                    _cmbClipSysAudio.Items.Add("Kein Audio (Aus)");
                    int sysIdx = _cmbClipSysAudio.Items.IndexOf(prevSys);
                    _cmbClipSysAudio.SelectedIndex = (sysIdx >= 0) ? sysIdx : 0;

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

                    if (_lblClipAudioTracks != null)
                    {
                        string outList = wasapiRenderDevs.Count > 0
                            ? string.Join(", ", wasapiRenderDevs.Take(3).Select(x => x.Value).ToArray())
                            : "Standard-Ausgabe";
                        string micList = audioDevs.Count > 0
                            ? string.Join(", ", audioDevs.Take(2).ToArray())
                            : "Kein Mikrofon";
                        _lblClipAudioTracks.Text = string.Format("Erkannte Spuren:  🔊 {0}   |   🎤 {1}", outList, micList);
                        _lblClipAudioTracks.ForeColor = Theme.TextSecondary;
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
            int opGen = ++_recOpGen;
            if (_clipEngine.IsReplayActive)
            {
                if (_clipClockTimer != null) _clipClockTimer.Stop();
                _btnReplayToggle.Enabled = false;
                _btnDirectRecToggle.Enabled = false;
                _btnSaveClipNow.Enabled = false;
                _lblClipLiveStatus.Text = "⏳ Stoppe Replay-Puffer & lösche Temp-Dateien...";
                _lblClipLiveStatus.ForeColor = Theme.AccentCyan;
                _lblClipLiveStatus.Refresh();
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    try { _clipEngine.StopReplayBuffer(); } catch { }
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try { BeginInvoke(new MethodInvoker(delegate()
                        {
                            if (opGen != _recOpGen) return;
                            _btnReplayToggle.Enabled = true;
                            _btnDirectRecToggle.Enabled = true;
                            _btnReplayToggle.Text = "▶ Replay-Puffer starten";
                            _btnReplayToggle.FillColor = Theme.AccentGreen;
                            _lblClipLiveStatus.Text = "Replay-Puffer gestoppt — temporäre Pufferdaten wurden sauber gelöscht (nichts gespeichert).";
                            _lblClipLiveStatus.ForeColor = Theme.TextSecondary;
                            _lblClipLiveStatus.Refresh();
                            AddLog("Replay-Puffer gestoppt (Temp-Puffer gelöscht).");
                        })); } catch { }
                    }
                });
                return;
            }

            if (_ecoMaxActive) DeactivateMaxEcoMode(false);
            string ff = ClipRecorderEngine.FindFfmpegPath();
            int durSec = GetSelectedClipDurationSeconds();
            string durTxt = Convert.ToString(_cmbClipDuration.SelectedItem);
            int fps = (_cmbClipFps.SelectedIndex == 2) ? 120 : ((_cmbClipFps.SelectedIndex == 1) ? 30 : 60);
            string encChoice = Convert.ToString(_cmbClipEncoder.SelectedItem);
            string resLabel = Convert.ToString(_cmbClipRes.SelectedItem);
            string qual = Convert.ToString(_cmbClipQuality.SelectedItem);
            string sysAud = Convert.ToString(_cmbClipSysAudio.SelectedItem);
            string micAud = Convert.ToString(_cmbClipMicAudio.SelectedItem);
            string audQual = Convert.ToString(_cmbClipAudioQuality.SelectedItem);
            int capPref = (_cmbClipCaptureMode != null) ? _cmbClipCaptureMode.SelectedIndex : _settings.ClipCaptureModeIdx;
            int sysVol = (_trkClipSysVol != null) ? _trkClipSysVol.Value : _settings.ClipSysVolPct;
            int micVol = (_trkClipMicVol != null) ? _trkClipMicVol.Value : _settings.ClipMicVolPct;
            string wasapiDevId = GetSelectedWasapiDeviceId();

            _activeReplayDurTxt = durTxt;
            _activeReplayFps = fps;
            if (_clipClockTimer != null) _clipClockTimer.Stop();
            _btnReplayToggle.Enabled = false;
            _btnDirectRecToggle.Enabled = false;
            _btnSaveClipNow.Enabled = false;
            _lblClipLiveStatus.Text = "⏳ Starte Hardware-Replay-Puffer & WASAPI-Audio...";
            _lblClipLiveStatus.ForeColor = Theme.AccentCyan;
            _lblClipLiveStatus.Refresh();

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string err = _clipEngine.StartReplayBuffer(ff, _hw.GpuName, encChoice, durSec, fps, resLabel, qual, sysAud, micAud, audQual, capPref, sysVol, micVol, wasapiDevId);
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (opGen != _recOpGen) return;
                        _btnReplayToggle.Enabled = true;
                        _btnDirectRecToggle.Enabled = true;
                        if (!string.IsNullOrEmpty(err))
                        {
                            _lblClipLiveStatus.Text = "⚠ " + err;
                            _lblClipLiveStatus.ForeColor = Theme.AccentAmber;
                            _lblClipLiveStatus.Refresh();
                            ShowToast("Replay-Puffer", err, Theme.AccentAmber);
                            return;
                        }
                        _btnDirectRecToggle.Text = "● Normal aufnehmen"; _btnDirectRecToggle.FillColor = Theme.AccentRed;
                        _btnReplayToggle.Text = "■ Puffer stoppen (ohne Speichern)";
                        _btnReplayToggle.FillColor = Theme.AccentAmber;
                        _btnSaveClipNow.Enabled = true;
                        UpdateClipLiveClock();
                        _lblClipLiveStatus.Refresh();
                        if (_clipClockTimer != null) _clipClockTimer.Start();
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
                        DiagnosticsManager.RecordDevSnapshot("CLIP_OK", string.Format("Encoder={0} Audio={1} File={2}", _clipEngine.ActiveEncoder, _clipEngine.ActiveAudioSummary, Path.GetFileName(outMp4)));
                        ShowToast("✓ Clip gespeichert!", Path.GetFileName(outMp4) + " (Videos\\TrueClose Clips)", Theme.AccentPurple);
                    }
                }));
            });
        }

        private void ToggleDirectRecAction()
        {
            int opGen = ++_recOpGen;
            if (_clipEngine.IsDirectRecording)
            {
                if (_clipClockTimer != null) _clipClockTimer.Stop();
                _btnDirectRecToggle.Enabled = false;
                _btnReplayToggle.Enabled = false;
                _btnDirectRecToggle.Text = "⏳ Speichere...";
                _lblClipLiveStatus.Text = "⏳ Finalisiere & speichere Aufnahme (MP4-Remux)...";
                _lblClipLiveStatus.ForeColor = Theme.AccentCyan;
                _lblClipLiveStatus.Refresh();
                ThreadPool.QueueUserWorkItem(delegate(object st)
                {
                    string saved = null;
                    try { _clipEngine.StopDirectRecording(out saved); } catch { }
                    if (!IsDisposed && IsHandleCreated)
                    {
                        try { BeginInvoke(new MethodInvoker(delegate()
                        {
                            if (opGen != _recOpGen) return;
                            _btnDirectRecToggle.Enabled = true;
                            _btnReplayToggle.Enabled = true;
                            _btnDirectRecToggle.Text = "● Normal aufnehmen";
                            _btnDirectRecToggle.FillColor = Theme.AccentRed;
                            if (!string.IsNullOrEmpty(saved) && File.Exists(saved) && new FileInfo(saved).Length > 8192)
                            {
                                double mb = new FileInfo(saved).Length / 1048576.0;
                                _lblClipLiveStatus.Text = string.Format("✓ Aufnahme gespeichert ({0:F1} MB): {1}", mb, saved);
                                _lblClipLiveStatus.ForeColor = Theme.AccentGreen;
                                _lblClipLiveStatus.Refresh();
                                ShowToast("✓ Aufnahme gespeichert", string.Format("{0} ({1:F1} MB)", Path.GetFileName(saved), mb), Theme.AccentGreen);
                                AddLog("✓ Normalaufnahme gespeichert: " + saved);
                            }
                            else
                            {
                                _lblClipLiveStatus.Text = "⚠ Aufnahme war zu kurz oder konnte nicht finalisiert werden — bitte erneut testen.";
                                _lblClipLiveStatus.ForeColor = Theme.AccentAmber;
                                _lblClipLiveStatus.Refresh();
                                ShowToast("Aufnahme-Hinweis", "Datei leer/zu kurz — bitte mind. 3 Sekunden aufnehmen.", Theme.AccentAmber);
                            }
                        })); } catch { }
                    }
                });
                return;
            }

            if (_ecoMaxActive) DeactivateMaxEcoMode(false);
            string ff = ClipRecorderEngine.FindFfmpegPath();
            int fps = (_cmbClipFps.SelectedIndex == 2) ? 120 : ((_cmbClipFps.SelectedIndex == 1) ? 30 : 60);
            string encChoice = Convert.ToString(_cmbClipEncoder.SelectedItem);
            string resLabel = Convert.ToString(_cmbClipRes.SelectedItem);
            string qual = Convert.ToString(_cmbClipQuality.SelectedItem);
            string sysAud = Convert.ToString(_cmbClipSysAudio.SelectedItem);
            string micAud = Convert.ToString(_cmbClipMicAudio.SelectedItem);
            string audQual = Convert.ToString(_cmbClipAudioQuality.SelectedItem);
            int capPref = (_cmbClipCaptureMode != null) ? _cmbClipCaptureMode.SelectedIndex : _settings.ClipCaptureModeIdx;
            int sysVol = (_trkClipSysVol != null) ? _trkClipSysVol.Value : _settings.ClipSysVolPct;
            int micVol = (_trkClipMicVol != null) ? _trkClipMicVol.Value : _settings.ClipMicVolPct;
            string wasapiDevId = GetSelectedWasapiDeviceId();

            if (_clipClockTimer != null) _clipClockTimer.Stop();
            _btnDirectRecToggle.Enabled = false;
            _btnReplayToggle.Enabled = false;
            _btnDirectRecToggle.Text = "⏳ Starte...";
            _lblClipLiveStatus.Text = "⏳ Starte Hardware-Aufnahme (GPU Zero-Copy / OBS-Modus)...";
            _lblClipLiveStatus.ForeColor = Theme.AccentCyan;
            _lblClipLiveStatus.Refresh();

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                string err = _clipEngine.StartDirectRecording(ff, _hw.GpuName, encChoice, fps, resLabel, qual, sysAud, micAud, audQual, capPref, sysVol, micVol, wasapiDevId);
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (opGen != _recOpGen) return;
                        _btnDirectRecToggle.Enabled = true;
                        _btnReplayToggle.Enabled = true;
                        if (!string.IsNullOrEmpty(err))
                        {
                            _btnDirectRecToggle.Text = "● Normal aufnehmen";
                            _btnDirectRecToggle.FillColor = Theme.AccentRed;
                            _lblClipLiveStatus.Text = "⚠ " + err;
                            _lblClipLiveStatus.ForeColor = Theme.AccentAmber;
                            _lblClipLiveStatus.Refresh();
                            ShowToast("Aufnahme", err, Theme.AccentAmber);
                            return;
                        }
                        _btnReplayToggle.Text = "▶ Replay-Puffer starten"; _btnReplayToggle.FillColor = Theme.AccentGreen; _btnSaveClipNow.Enabled = false;
                        _btnDirectRecToggle.Text = "■ Aufnahme beenden";
                        _btnDirectRecToggle.FillColor = Theme.AccentAmber;
                        _btnDirectRecToggle.Update();
                        _btnReplayToggle.Update();
                        UpdateClipLiveClock();
                        _lblClipLiveStatus.Refresh();
                        if (_clipClockTimer != null) _clipClockTimer.Start();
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

            // Card 2: Lokale Diagnose, Bug-Report & Entwickler-Code (100 % lokal)
            RoundedCard diagCard = new RoundedCard { Location = new Point(0, 336), Size = new Size(780, 196), AccentTopColor = Theme.AccentCyan };
            scroll.Controls.Add(diagCard);
            diagCard.Controls.Add(new Label { Text = "Diagnose-Aufzeichnung, Bug-Report & Dev-Modus (100 % lokal)", Font = Theme.FontCardTitle, ForeColor = Theme.TextPrimary, Location = new Point(18, 14), Size = new Size(580, 20), UseMnemonic = false });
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

            diagCard.Controls.Add(new Label { Text = "Dev-Code:", Font = Theme.FontBold85, ForeColor = Theme.TextSecondary, Location = new Point(18, 150), Size = new Size(74, 22), UseMnemonic = false });
            _txtDevCode = new TextBox { Text = _settings.DevDiagnosticsUnlocked ? "TC-DEV" : "", Location = new Point(96, 148), Size = new Size(136, 24), BackColor = Theme.InputBg, ForeColor = Theme.TextPrimary, BorderStyle = BorderStyle.FixedSingle, Font = Theme.FontMono9 };
            diagCard.Controls.Add(_txtDevCode);

            ModernButton btnDevApply = new ModernButton { Text = "Aktivieren", Size = new Size(86, 26), Location = new Point(240, 147), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Theme.AccentCyan, Font = Theme.FontBold75 };
            btnDevApply.Click += delegate(object s, EventArgs e)
            {
                string code = (_txtDevCode.Text ?? "").Trim().ToUpperInvariant();
                if (code == "TC-DEV")
                {
                    _settings.DevDiagnosticsUnlocked = true;
                    _settings.DiagnosticsEnabled = true;
                    _settings.Save();
                    DiagnosticsManager.DevModeEnabled = true;
                    DiagnosticsManager.RecordingEnabled = true;
                    if (_tglDiagnostics != null) _tglDiagnostics.Checked = true;
                    _lblDevStatus.Text = "✓ Entwickler-Diagnose AKTIV (RAM/Encoder/Update-Telemetrie)";
                    _lblDevStatus.ForeColor = Theme.AccentGreen;
                    ShowToast("✓ Dev-Modus aktiv", "Erweiterte technische Diagnose für TrueClose_Dev_Diagnose.txt eingeschaltet.", Theme.AccentGreen);
                }
                else
                {
                    _settings.DevDiagnosticsUnlocked = false;
                    _settings.Save();
                    DiagnosticsManager.DevModeEnabled = false;
                    _lblDevStatus.Text = "Aus (nur für Entwickler-Tests)";
                    _lblDevStatus.ForeColor = Theme.TextDim;
                }
            };
            diagCard.Controls.Add(btnDevApply);

            ModernButton btnDevClear = new ModernButton { Text = "Log leeren", Size = new Size(82, 26), Location = new Point(332, 147), FillColor = Color.FromArgb(40, 49, 66), HoverColor = Theme.AccentRed, Font = Theme.FontBold75 };
            btnDevClear.Click += delegate(object s, EventArgs e)
            {
                try { if (File.Exists(DiagnosticsManager.DevTelemetryLogPath)) File.Delete(DiagnosticsManager.DevTelemetryLogPath); } catch { }
                ShowToast("Dev-Log geleert", "dev_telemetry.log wurde zurückgesetzt.", Theme.AccentCyan);
            };
            diagCard.Controls.Add(btnDevClear);

            _lblDevStatus = new Label
            {
                Text = _settings.DevDiagnosticsUnlocked ? "✓ Entwickler-Diagnose AKTIV (dev_telemetry.log + Telemetrie)" : "Optionaler Code für erweiterte Entwickler-Telemetrie",
                Font = Theme.FontBold75, ForeColor = _settings.DevDiagnosticsUnlocked ? Theme.AccentGreen : Theme.TextDim,
                Location = new Point(422, 150), Size = new Size(340, 20), Anchor = AnchorStyles.Top | AnchorStyles.Left | AnchorStyles.Right, AutoEllipsis = true, UseMnemonic = false
            };
            diagCard.Controls.Add(_lblDevStatus);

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
                            DiagnosticsManager.RecordDevSnapshot("UPDATE", string.Format("Local={0} Remote={1} Repo={2} Branch={3}", AppInfo.CurrentVersion, res.LatestVersion, res.RepoSlug, res.Branch));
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
                        try { _remoteServer.Stop(); } catch { }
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
                case AppStatus.SystemService: tagText = "DIENST/ADMIN"; badgeBg = Color.FromArgb(30, 41, 59); badgeFg = Theme.TextSecondary; break;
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
        private void OnMainWindowResized()
        {
            if (_sidebar == null || IsDisposed) return;
            int targetSideW = (ClientSize.Width < 940) ? 168 : 204;
            if (_sidebar.Width != targetSideW)
            {
                _sidebar.SuspendLayout();
                _sidebar.Width = targetSideW;
                foreach (SidebarNavButton nb in _navButtons) { nb.Width = targetSideW - 20; nb.Invalidate(); }
                if (_lblSidebarHotkeys != null) _lblSidebarHotkeys.Visible = (ClientSize.Height >= 610 && targetSideW >= 180);
                _sidebar.ResumeLayout(true);
            }
            if (_listGames != null && _listGames.Visible) _listGames.Invalidate();
            if (_listApps != null && _listApps.Visible) _listApps.Invalidate();
            if (_listDrivers != null && _listDrivers.Visible) _listDrivers.Invalidate();
        }

        private void SelectPage(int idx)
        {
            for (int i = 0; i < _pages.Length; i++) { _pages[i].Visible = (i == idx); _navButtons[i].Selected = (i == idx); _navButtons[i].Invalidate(); }
            if (idx == 1) RefreshRunningAppsList();
            if (idx == 2 && _games.Count == 0) RefreshGamesList();
            if (idx == 4 && _lastAudit == null) RunSystemAuditAsync();
            if (idx == 5) RefreshStressDrives();
            if (idx == 6) RefreshClipEngineStatus();
            if (idx == 7) { RefreshDrives(); RefreshPowerPlanDisplay(); RefreshStartupList(); }
            if (idx == 8) { RefreshRemoteUiLabels(null); }
            if (idx == 9) RefreshWhitelistUI();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            NativeMethods.ApplyDarkTitleBar(Handle);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_KILL_ACTIVE, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.X);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_CLEAN_ALL, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.C);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_SAVE_CLIP, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.R);
            NativeMethods.RegisterHotKey(Handle, HOTKEY_AI_SCREEN, NativeMethods.MOD_CONTROL | NativeMethods.MOD_ALT | NativeMethods.MOD_NOREPEAT, (uint)Keys.K);
        }

        private void RefreshMonitorUiAfterSwitch()
        {
            try
            {
                _hw.RefreshScreenInfo();
                if (_lblGamesHwInfo != null && !_lblGamesHwInfo.IsDisposed)
                    _lblGamesHwInfo.Text = string.Format("GPU: {0} ({1} GB)  •  RAM: {2} GB  •  Monitor: {3}×{4} @ {5} Hz", _hw.GpuName, _hw.GpuVramGB, _hw.RamGB, _hw.ScreenWidth, _hw.ScreenHeight, _hw.RefreshRateHz);
                if (_cmbClipRes != null && !_cmbClipRes.IsDisposed && _cmbClipRes.Items.Count > 1)
                {
                    int prevIdx = _cmbClipRes.SelectedIndex;
                    _cmbClipRes.Items[1] = "Original (" + _hw.ScreenWidth + "×" + _hw.ScreenHeight + ")";
                    if (prevIdx >= 0 && prevIdx < _cmbClipRes.Items.Count) _cmbClipRes.SelectedIndex = prevIdx;
                }
            }
            catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            try { string oldBat = Path.Combine(AutoUpdater.InstallDir, "apply_update.bat"); if (File.Exists(oldBat)) File.Delete(oldBat); } catch { }
            AppSettings.EnsureAutostartSynced(_settings.RemoteControlEnabled);
            if (_tglAutostart != null) _tglAutostart.Checked = AppSettings.IsAutostartEnabled();

            if (_displayChangedHandler == null)
            {
                _displayChangedHandler = delegate(object ds, EventArgs de)
                {
                    if (!IsDisposed && IsHandleCreated)
                        try { BeginInvoke(new MethodInvoker(delegate() { RefreshMonitorUiAfterSwitch(); })); } catch { }
                };
                try { SystemEvents.DisplaySettingsChanged += _displayChangedHandler; } catch { }
                try
                {
                    NetworkChange.NetworkAddressChanged += delegate(object ns2, EventArgs ne2)
                    {
                        if (!IsDisposed && IsHandleCreated)
                            try { BeginInvoke(new MethodInvoker(delegate() { RefreshRemoteUiLabels(null); })); } catch { }
                    };
                }
                catch { }
            }

            if (_settings.RemoteControlEnabled && !_remoteServer.IsRunning) StartMobileRemoteInternal(true);
            try
            {
                List<string> lowDrives = new List<string>();
                foreach (DriveInfo di in DriveInfo.GetDrives())
                {
                    if (di.DriveType != DriveType.Fixed || !di.IsReady || di.TotalSize <= 0) continue;
                    double freeGB = di.AvailableFreeSpace / (1024.0 * 1024.0 * 1024.0);
                    double freePct = (di.AvailableFreeSpace * 100.0) / di.TotalSize;
                    if (freePct < 10.0 || freeGB < 25.0)
                        lowDrives.Add(string.Format("{0} nur {1:F1} GB ({2:F0} %) frei", di.Name.TrimEnd('\\'), freeGB, freePct));
                }
                if (lowDrives.Count > 0 && _lblLastConfirm != null && _cardBanner != null)
                {
                    string warnMsg = "⚠ SSD fast voll: " + string.Join("  •  ", lowDrives.ToArray()) + " — Platz freigeben vermeidet Spiel-Ruckler & Aufnahme-Abbrüche!";
                    _lblLastConfirm.Text = warnMsg;
                    _lblLastConfirm.ForeColor = Theme.AccentAmber;
                    _cardBanner.BackColor = Color.FromArgb(44, 34, 16);
                    _cardBanner.BorderColor = Color.FromArgb(146, 98, 22);
                    AddLog(warnMsg);
                }
            }
            catch { }
            if (_startMinimized) { _startMinimized = false; Hide(); NativeMethods.TrimSelfMemory(); }
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                Thread.Sleep(4000);
                NativeMethods.TrimSelfMemory();
                Thread.Sleep(8000);
                if (!IsDisposed && IsHandleCreated && _remoteServer.IsRunning && _lblRemoteUrl != null)
                {
                    try
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            if (_remoteServer.IsRunning) RefreshRemoteUiLabels(null);
                        }));
                    }
                    catch { }
                }
            });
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
            if (_displayChangedHandler != null)
            {
                try { SystemEvents.DisplaySettingsChanged -= _displayChangedHandler; } catch { }
                _displayChangedHandler = null;
            }
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_KILL_ACTIVE);
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_CLEAN_ALL);
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_SAVE_CLIP);
            NativeMethods.UnregisterHotKey(Handle, HOTKEY_AI_SCREEN);
            _cpuStressRunning = false;
            if (_stressUiTimer != null) _stressUiTimer.Stop();
            _gpuStressRunning = false;
            if (_gpuStressTimer != null) _gpuStressTimer.Stop();
            if (_gpuSampler != null) { _gpuSampler.Dispose(); _gpuSampler = null; }
            _monitorTimer.Stop(); _statsTimer.Stop(); _selfTrimTimer.Stop();
            try { _engine.ReleaseRuntimeBoostHooks(); } catch { }
            try { _remoteServer.Stop(); } catch { }
            try { _voiceRec.StopAndDiscard(); } catch { }
            try { _clipEngine.StopReplayBuffer(); } catch { }
            try { if (_clipClockTimer != null) _clipClockTimer.Stop(); } catch { }
            try { string _ignPath; _clipEngine.StopDirectRecording(out _ignPath); } catch { }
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
                _trayIcon.Text = "TrueClose 6.4.9 — Spiel geschützt";
            }
            else if (_settings.AutoCloseEnabled)
            {
                _lblGameBadge.Text = _settings.StrictTaskbarGuard ? "●  ULTRA-CLEAN AKTIV" : "●  AUTO-X AKTIV";
                _lblGameBadge.BackColor = Color.FromArgb(18, 48, 38); _lblGameBadge.ForeColor = Theme.AccentGreen;
                _trayIcon.Text = "TrueClose 6.4.9 — Ultra-Light Aktiv";
            }
            else
            {
                _lblGameBadge.Text = "●  PAUSIERT";
                _lblGameBadge.BackColor = Color.FromArgb(68, 48, 18); _lblGameBadge.ForeColor = Theme.AccentAmber;
                _trayIcon.Text = "TrueClose 6.4.9 — Pausiert";
            }
        }

        private void UpdateHudVisibility()
        {
            bool fs = _settings.HideHudInFullscreen && NativeMethods.IsFullscreenGameRunning();
            if (_settings.ShowHudOverlay && !fs) { if (!_hud.Visible) _hud.Show(); }
            else { if (_hud.Visible) _hud.Hide(); }
        }

        private int _perfTickDiv = 0;

        private void RefreshStatsAndHud()
        {
            UpdateHudVisibility();
            int cpuPct = _cpuMon.GetCpuPercent();
            NativeMethods.MEMORYSTATUSEX mem = NativeMethods.GetMemoryInfo();
            double usedGBAll = (mem.ullTotalPhys - mem.ullAvailPhys) / (1024.0 * 1024.0 * 1024.0);
            double freeGBAll = mem.ullAvailPhys / (1024.0 * 1024.0 * 1024.0);
            _perfTickDiv++;
            double gpuTNow = (_perfTickDiv % 4 == 0) ? HardwareSensorProbe.ReadGpuTempFast(_hw.GpuName) : -1;
            _perfTracker.RecordSample(cpuPct, usedGBAll, freeGBAll, gpuTNow, _engine.IsGameActive, _engine.ActiveGameName, _engine.IsTimerResolutionActive, _engine.FocusThrottledCount);

            // Skip heavy HUD/UI work if both MainWindow and HUD are hidden!
            if (!Visible && !_hud.Visible) return;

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
                        string title;
                        string sub;
                        Color col;
                        if (procsTotal == 0 && remTotal > 0)
                        {
                            title = "⚠ Windows-Dienst / Admin-Rechte nötig";
                            sub = "Prozess läuft geschützt (Session 0 oder als Admin) und kann nur mit Admin-Rechten beendet werden.";
                            col = Theme.AccentAmber;
                        }
                        else if (remTotal == 0)
                        {
                            title = string.Format("✓  {0} Prozess(e) komplett beendet", procsTotal);
                            sub = string.Format("~{0:F1} MB RAM freigegeben", freedKBTotal / 1024.0);
                            col = Theme.AccentGreen;
                        }
                        else
                        {
                            title = string.Format("⚠  {0} beendet, {1} Dienst/Restprozess(e) geschützt", procsTotal, remTotal);
                            sub = string.Format("~{0:F1} MB RAM freigegeben (Rest benötigt Admin/Dienst-Stopp)", freedKBTotal / 1024.0);
                            col = Theme.AccentAmber;
                        }
                        ShowToast(title, sub, col);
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
                        long killedOnlyMB = (long)Math.Round(totalFreedKB / 1024.0);
                        long trimOnlyMB = Math.Max(0, realDropMB - killedOnlyMB);
                        if (killedOnlyMB > 0 || totalKilledProcs > 0)
                            _perfTracker.RecordCleanup("Hintergrund-Clean", killedOnlyMB, totalKilledProcs, false, _engine.IsGameActive, false);
                        if (trimOnlyMB > 0)
                            _perfTracker.RecordCleanup("RAM-Boost (Trim)", trimOnlyMB, 0, false, _engine.IsGameActive, true);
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
            if (_ecoMaxActive) DeactivateMaxEcoMode(false);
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
                        _perfTracker.RecordCleanup("RAM-Boost (Trim)", freed, 0, false, _engine.IsGameActive, true);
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

        private void ForceCloseSelectedGame()
        {
            int idx = _listGames.SelectedIndex;
            if (idx < 0 || idx >= _games.Count) return;
            GameEntry g = _games[idx];
            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                int killed; long freedKB;
                _engine.ForceCloseGameCompletely(g, out killed, out freedKB);
                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        if (killed > 0)
                        {
                            long mb = (long)Math.Round(freedKB / 1024.0);
                            _sessionFreedMB += mb; _sessionKilledProcs += killed;
                            _perfTracker.RecordCleanup(g.Name, mb, killed, false, false, false);
                            AddLog(string.Format("Spiel komplett beendet: {0} ({1} Prozesse / {2} MB frei — Steam wieder bereit)", g.Name, killed, mb));
                            ShowToast("✓ " + g.Name + " komplett beendet", string.Format("{0} Restprozesse geschlossen ({1} MB) — Steam wieder frei!", killed, mb), Theme.AccentGreen);
                        }
                        else
                        {
                            ShowToast("ℹ " + g.Name + " läuft nicht", "Keine laufenden Spiel- oder Launcher-Reste gefunden.", Theme.AccentCyan);
                        }
                        OnGameSelectionChanged();
                        RefreshStatsAndHud();
                    }));
                }
            });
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
                // Priority boost is handled safely by ProcessEngine after 15s startup grace (AboveNormal, skipping Anti-Cheat games).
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

        private void UpdateEcoMaxButtonsUi()
        {
            if (_btnEcoMaxDash != null && !_btnEcoMaxDash.IsDisposed)
            {
                _btnEcoMaxDash.Text = _ecoMaxActive
                    ? "🍃 Eco-Max AKTIV (CPU-Boost AUS + EcoQoS) — Klicken zum Beenden"
                    : "🍃 Max. Energiesparen (Eco-Ultra — CPU-Boost AUS + EcoQoS)";
                _btnEcoMaxDash.FillColor = _ecoMaxActive ? Theme.AccentGreen : Color.FromArgb(20, 92, 62);
            }
            if (_btnEcoMaxOpt != null && !_btnEcoMaxOpt.IsDisposed)
            {
                _btnEcoMaxOpt.Text = _ecoMaxActive ? "🍃 Eco AKTIV" : "🍃 Eco-Max";
                _btnEcoMaxOpt.FillColor = _ecoMaxActive ? Theme.AccentGreen : Color.FromArgb(20, 92, 62);
            }
            if (_statsTimer != null) _statsTimer.Interval = _ecoMaxActive ? 7000 : 3500;
            if (_monitorTimer != null) _monitorTimer.Interval = _ecoMaxActive ? 3000 : 850;
        }

        private void ToggleMaxEcoMode()
        {
            if (_ecoMaxActive) DeactivateMaxEcoMode(true);
            else ActivateMaxEcoMode();
        }

        private static string RunPowercfgQuick(string args)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo("powercfg.exe", args);
                psi.CreateNoWindow = true;
                psi.UseShellExecute = false;
                psi.RedirectStandardOutput = true;
                using (Process pr = Process.Start(psi))
                {
                    string txt = pr.StandardOutput.ReadToEnd();
                    pr.WaitForExit(2200);
                    return txt ?? "";
                }
            }
            catch { return ""; }
        }

        private void ActivateMaxEcoMode()
        {
            if (_ecoMaxActive) return;
            _ecoMaxActive = true;
            UpdateEcoMaxButtonsUi();
            if (_lblImpactSummary != null) _lblImpactSummary.Text = "🍃 Aktiviere Maximalen Energiesparmodus (CPU-Boost AUS, Takt 55 %, PCIe/WLAN/USB Sparen, EcoQoS)...";

            ThreadPool.QueueUserWorkItem(delegate(object st)
            {
                try
                {
                    // 1. Save current power plan GUID so we can restore it 1:1 on disable
                    string curOut = RunPowercfgQuick("/getactivescheme");
                    Match curM = Regex.Match(curOut, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                    if (curM.Success) _preEcoPowerPlanGuid = curM.Value;

                    // 2. Find or create dedicated "TrueClose Eco-Max" power scheme (no duplicates!)
                    string ecoGuid = null;
                    string listOut = RunPowercfgQuick("/list");
                    foreach (string rawLine in listOut.Replace("\r\n", "\n").Split('\n'))
                    {
                        if (rawLine.IndexOf("TrueClose Eco-Max", StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            Match gm = Regex.Match(rawLine, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                            if (gm.Success) { ecoGuid = gm.Value; break; }
                        }
                    }
                    if (string.IsNullOrEmpty(ecoGuid))
                    {
                        // Duplicate Windows Power Saver (a1841308...), fallback Balanced (381b4222...)
                        string dup = RunPowercfgQuick("-duplicatescheme a1841308-3541-4fab-bc81-f71556f20b4a");
                        Match gm = Regex.Match(dup, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                        if (!gm.Success)
                        {
                            dup = RunPowercfgQuick("-duplicatescheme 381b4222-f694-41f0-9685-ff5bb260df2e");
                            gm = Regex.Match(dup, @"[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}");
                        }
                        if (gm.Success)
                        {
                            ecoGuid = gm.Value;
                            RunPowercfgQuick("/changename " + ecoGuid + " \"TrueClose Eco-Max\" \"Maximaler Energiesparmodus von TrueClose\"");
                        }
                    }

                    if (!string.IsNullOrEmpty(ecoGuid))
                    {
                        // Tune ALL deep Windows power-saving levers (both AC desktop & DC battery!):
                        // CPU Boost OFF (0), Min CPU 5%, Max CPU 55%, Passive Cooling (0), PCIe ASPM Max (2), USB Suspend ON (1), WiFi Max Power Saving (3)
                        string[] subVals = new string[]
                        {
                            "SUB_PROCESSOR be337238-0d82-4146-a960-4f3749d470c7 0",
                            "SUB_PROCESSOR PROCTHROTTLEMIN 5",
                            "SUB_PROCESSOR PROCTHROTTLEMAX 55",
                            "SUB_PROCESSOR SYSCOOLPOL 0",
                            "SUB_PCIEXPRESS ASPM 2",
                            "2a737441-1930-4402-8d77-b2bebba308a3 48e6b7a6-50f5-4782-a5d4-53bb8f07e226 1",
                            "19cbb8fa-5279-450e-9fac-8a3d5fedd0c1 12bbebe6-58d6-4636-95bb-3217ef867c1a 3"
                        };
                        foreach (string sv in subVals)
                        {
                            RunPowercfgQuick("/setacvalueindex " + ecoGuid + " " + sv);
                            RunPowercfgQuick("/setdcvalueindex " + ecoGuid + " " + sv);
                        }
                        RunPowercfgQuick("/setactive " + ecoGuid);
                    }
                    else
                    {
                        RunPowercfgQuick("/setactive a1841308-3541-4fab-bc81-f71556f20b4a");
                    }

                    // Windows 10/11 Power Mode Slider -> Best Power Efficiency
                    RunPowercfgQuick("/overlaysetactive 961cc777-2547-4f9d-8174-7d86181b8a7a");

                    // 3. Apply Windows 11 Efficiency Mode (EcoQoS) + BelowNormal to non-critical background apps & stop 0.5ms timer
                    int ecoCount = _engine.ApplyEcoMaxProcessThrottle(_settings);

                    // 4. On laptops, gently dim internal display to 35% (and remember old brightness!)
                    if (_hw.IsLaptop)
                    {
                        try
                        {
                            string psBright = "$ErrorActionPreference='SilentlyContinue'; $b = (Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightness | Select-Object -First 1).CurrentBrightness; if($b){ Write-Output $b; (Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods | Select-Object -First 1) | Invoke-CimMethod -MethodName WmiSetBrightness -Arguments @{Timeout=1;Brightness=35} | Out-Null }";
                            ProcessStartInfo bPsi = new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + psBright + "\"") { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true };
                            using (Process bPr = Process.Start(bPsi))
                            {
                                string bo = (bPr.StandardOutput.ReadToEnd() ?? "").Trim();
                                bPr.WaitForExit(2500);
                                int oldB; if (int.TryParse(bo, out oldB) && oldB > 0 && oldB <= 100) _preEcoBrightness = oldB;
                            }
                        }
                        catch { }
                    }

                    // 5. Also clean idle background bloat & trim RAM
                    CleanBackgroundApps(false);
                    NativeMethods.TrimSelfMemory();

                    if (!IsDisposed && IsHandleCreated)
                    {
                        BeginInvoke(new MethodInvoker(delegate()
                        {
                            UpdateEcoMaxButtonsUi();
                            RefreshPowerPlanDisplay();
                            string msg = string.Format("🍃 Eco-Max AKTIV: CPU-Boost AUS • Takt 55 % • PCIe/USB/WLAN Max-Sparen • {0} Apps im Windows-Effizienzmodus (EcoQoS)", ecoCount);
                            if (_lblImpactSummary != null) _lblImpactSummary.Text = msg;
                            if (_lblLastConfirm != null) { _lblLastConfirm.Text = msg; _lblLastConfirm.ForeColor = Theme.AccentGreen; }
                            AddLog(msg);
                            DiagnosticsManager.Record("EcoMax", "Aktiviert (" + ecoCount + " Apps auf EcoQoS, CPU-Boost AUS, 55% Max-Takt)");
                            ShowToast("🍃 Maximaler Energiesparmodus AKTIV", "CPU-Boost AUS, Takt 55 %, PCIe-ASPM Max & " + ecoCount + " Apps im Effizienzmodus!", Theme.AccentGreen);
                        }));
                    }
                }
                catch { }
            });
        }

        private void DeactivateMaxEcoMode(bool restorePowerPlan)
        {
            ThreadPool.QueueUserWorkItem(delegate(object st) { DeactivateMaxEcoModeInternal(restorePowerPlan, false); });
        }

        private void DeactivateMaxEcoModeInternal(bool restorePowerPlan, bool silent)
        {
            if (!_ecoMaxActive) return;
            _ecoMaxActive = false;
            try
            {
                _engine.RestoreEcoMaxProcessThrottle();
                RunPowercfgQuick("/overlaysetactive 00000000-0000-0000-0000-000000000000");

                if (restorePowerPlan)
                {
                    string target = (!string.IsNullOrEmpty(_preEcoPowerPlanGuid) && _preEcoPowerPlanGuid.Length == 36)
                        ? _preEcoPowerPlanGuid
                        : "381b4222-f694-41f0-9685-ff5bb260df2e";
                    RunPowercfgQuick("/setactive " + target);
                }

                if (_hw.IsLaptop && _preEcoBrightness > 0 && _preEcoBrightness <= 100)
                {
                    int restoreB = _preEcoBrightness;
                    _preEcoBrightness = -1;
                    try
                    {
                        string psBright = "$ErrorActionPreference='SilentlyContinue'; (Get-CimInstance -Namespace root/WMI -ClassName WmiMonitorBrightnessMethods | Select-Object -First 1) | Invoke-CimMethod -MethodName WmiSetBrightness -Arguments @{Timeout=1;Brightness=" + restoreB + "} | Out-Null";
                        using (Process bPr = Process.Start(new ProcessStartInfo("powershell.exe", "-NoProfile -Command \"" + psBright + "\"") { CreateNoWindow = true, UseShellExecute = false }))
                            bPr.WaitForExit(2500);
                    }
                    catch { }
                }

                if (!IsDisposed && IsHandleCreated)
                {
                    BeginInvoke(new MethodInvoker(delegate()
                    {
                        UpdateEcoMaxButtonsUi();
                        RefreshPowerPlanDisplay();
                        if (!silent)
                        {
                            string msg = "⚡ Eco-Max beendet — vorheriges Energieprofil & volle CPU-Leistung wiederhergestellt.";
                            if (_lblImpactSummary != null) _lblImpactSummary.Text = msg;
                            if (_lblLastConfirm != null) { _lblLastConfirm.Text = "✓  " + msg; _lblLastConfirm.ForeColor = Theme.AccentCyan; }
                            AddLog(msg);
                            DiagnosticsManager.Record("EcoMax", "Deaktiviert — Normalmodus wiederhergestellt");
                            ShowToast("⚡ Eco-Max beendet", "Volle CPU-Leistung & vorheriges Energieprofil wieder aktiv.", Theme.AccentCyan);
                        }
                    }));
                }
            }
            catch { }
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

        private static string DisabledStartupLinksDir
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"TrueClose\DisabledStartupLinks"); }
        }

        private static bool IsStartupApprovedEnabled(RegistryKey rootHive, string approvedSubPath, string valueName)
        {
            try
            {
                using (RegistryKey ak = rootHive.OpenSubKey(approvedSubPath, false))
                {
                    if (ak == null) return true;
                    byte[] raw = ak.GetValue(valueName) as byte[];
                    if (raw == null || raw.Length == 0) return true;
                    return (raw[0] == 2 || raw[0] == 6);
                }
            }
            catch { return true; }
        }

        private static void SetStartupApprovedState(RegistryKey rootHive, string approvedSubPath, string valueName, bool enable)
        {
            try
            {
                using (RegistryKey ak = rootHive.CreateSubKey(approvedSubPath))
                {
                    if (ak == null) return;
                    byte[] val = new byte[12];
                    val[0] = enable ? (byte)2 : (byte)3;
                    ak.SetValue(valueName, val, RegistryValueKind.Binary);
                }
            }
            catch { }
        }

        private static void ClassifyStartupItem(StartupItem it)
        {
            string combo = ((it.Name ?? "") + " " + (it.Command ?? "")).ToLowerInvariant();
            string[] essentialKeys = new string[]
            {
                "trueclose", "tailscale", "securityhealth", "windowsdefender", "realtek", "rtkaud", "nahimic",
                "radeon", "amd", "nvidia", "nvcontainer", "igfx", "intel", "vgtray", "vanguard",
                "moza", "vrs", "icue", "corsair", "lghub", "logitech", "sena", "nordvpn", "wireguard", "ctfmon"
            };
            foreach (string ek in essentialKeys)
            {
                if (combo.Contains(ek))
                {
                    it.IsEssential = true;
                    it.IsRecommendedDisable = false;
                    it.Tag = "Wichtig";
                    return;
                }
            }
            string[] bloatKeys = new string[]
            {
                "onedrive", "spotify", "discord", "steam", "epicgames", "battle.net", "eadesktop", "ubisoft",
                "riotclient", "teams", "skype", "msedge", "edge", "chrome", "brave", "opera", "overwolf",
                "chatgpt", "claude", "copilot", "widget", "adobe", "ccxprocess", "coresync", "wallpaper",
                "phoneexperience", "yourphone", "cortana", "twitch", "telegram", "whatsapp", "slack", "zoom",
                "medal", "clipchamp", "gcc", "apcent", "gigabyte", "gbt_", "graphicscardengine", "updater", "update.exe", "launcher", "electron", "riot", "xbox"
            };
            foreach (string bk in bloatKeys)
            {
                if (combo.Contains(bk))
                {
                    it.IsEssential = false;
                    it.IsRecommendedDisable = true;
                    it.Tag = "Unnoetig";
                    return;
                }
            }
            it.IsEssential = false;
            it.IsRecommendedDisable = false;
            it.Tag = "Optional";
        }

        private List<StartupItem> CollectAllStartupItems()
        {
            List<StartupItem> list = new List<StartupItem>();
            HashSet<string> seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", false))
                {
                    if (key != null)
                    {
                        foreach (string name in key.GetValueNames())
                        {
                            if (string.IsNullOrEmpty(name)) continue;
                            bool winEnabled = IsStartupApprovedEnabled(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", name);
                            StartupItem it = new StartupItem { Name = name, Command = Convert.ToString(key.GetValue(name)) ?? "", Source = "HKCU", Enabled = winEnabled };
                            ClassifyStartupItem(it);
                            list.Add(it);
                            seenKeys.Add("HKCU:" + name);
                        }
                    }
                }
            }
            catch { }

            try
            {
                using (RegistryKey dis = Registry.CurrentUser.OpenSubKey(@"Software\TrueClose\DisabledStartup", false))
                {
                    if (dis != null)
                    {
                        foreach (string name in dis.GetValueNames())
                        {
                            if (string.IsNullOrEmpty(name) || seenKeys.Contains("HKCU:" + name)) continue;
                            StartupItem it = new StartupItem { Name = name, Command = Convert.ToString(dis.GetValue(name)) ?? "", Source = "HKCU", Enabled = false };
                            ClassifyStartupItem(it);
                            list.Add(it);
                            seenKeys.Add("HKCU:" + name);
                        }
                    }
                }
            }
            catch { }

            try
            {
                string stDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                if (!string.IsNullOrEmpty(stDir) && Directory.Exists(stDir))
                {
                    foreach (string f in Directory.GetFiles(stDir))
                    {
                        string fn = Path.GetFileName(f);
                        if (string.IsNullOrEmpty(fn) || fn.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)) continue;
                        bool winEnabled = IsStartupApprovedEnabled(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", fn);
                        StartupItem it = new StartupItem { Name = Path.GetFileNameWithoutExtension(fn), Command = f, Source = "StartupFolder", Enabled = winEnabled };
                        ClassifyStartupItem(it);
                        list.Add(it);
                        seenKeys.Add("FOLDER:" + fn);
                    }
                }
                if (Directory.Exists(DisabledStartupLinksDir))
                {
                    foreach (string f in Directory.GetFiles(DisabledStartupLinksDir))
                    {
                        string fn = Path.GetFileName(f);
                        if (string.IsNullOrEmpty(fn) || seenKeys.Contains("FOLDER:" + fn)) continue;
                        StartupItem it = new StartupItem { Name = Path.GetFileNameWithoutExtension(fn), Command = f, Source = "StartupFolder", Enabled = false };
                        ClassifyStartupItem(it);
                        list.Add(it);
                    }
                }
            }
            catch { }

            string[,] hklmSpecs = new string[,]
            {
                { "HKLM", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" },
                { "HKLM32", @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Run", @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run32" }
            };
            for (int hi = 0; hi < hklmSpecs.GetLength(0); hi++)
            {
                try
                {
                    string srcTag = hklmSpecs[hi, 0];
                    string runPath = hklmSpecs[hi, 1];
                    string appPath = hklmSpecs[hi, 2];
                    using (RegistryKey key = Registry.LocalMachine.OpenSubKey(runPath, false))
                    {
                        if (key != null)
                        {
                            foreach (string name in key.GetValueNames())
                            {
                                if (string.IsNullOrEmpty(name)) continue;
                                bool winEnabled = IsStartupApprovedEnabled(Registry.LocalMachine, appPath, name);
                                StartupItem it = new StartupItem { Name = name, Command = Convert.ToString(key.GetValue(name)) ?? "", Source = srcTag, Enabled = winEnabled };
                                ClassifyStartupItem(it);
                                list.Add(it);
                            }
                        }
                    }
                }
                catch { }
            }

            return list
                .OrderByDescending(x => x.Enabled)
                .ThenByDescending(x => x.IsRecommendedDisable)
                .ThenBy(x => x.IsEssential)
                .ThenBy(x => x.Name)
                .ToList();
        }

        private void RefreshStartupList()
        {
            int prevIdx = (_listStartup != null) ? _listStartup.SelectedIndex : -1;
            _startupItems = CollectAllStartupItems();
            _listStartup.Items.Clear();
            foreach (StartupItem it in _startupItems)
            {
                string st = it.Enabled ? "[AN] " : "[AUS]";
                string badge = it.IsEssential ? "[Wichtig] " : (it.IsRecommendedDisable ? "[Unnoetig]" : "[Optional]");
                string src = (it.Source == "HKLM" || it.Source == "HKLM32") ? "Sys" : (it.Source == "StartupFolder" ? "Ord" : "Usr");
                _listStartup.Items.Add(string.Format("{0} {1} ({2}) {3,-22} {4}", st, badge, src, it.Name.Length > 22 ? it.Name.Substring(0, 22) : it.Name, it.Command));
            }
            if (_listStartup.Items.Count > 0 && prevIdx >= 0 && prevIdx < _listStartup.Items.Count)
                _listStartup.SelectedIndex = prevIdx;
        }

        private bool ApplySingleStartupState(StartupItem it, bool wantEnable, out bool needsElevation)
        {
            needsElevation = false;
            if (it == null) return false;
            try
            {
                if (it.Source == "HKCU")
                {
                    if (!wantEnable)
                    {
                        using (RegistryKey dis = Registry.CurrentUser.CreateSubKey(@"Software\TrueClose\DisabledStartup"))
                            if (dis != null && !string.IsNullOrEmpty(it.Command)) dis.SetValue(it.Name, it.Command, RegistryValueKind.String);
                        using (RegistryKey run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true))
                            if (run != null) run.DeleteValue(it.Name, false);
                        SetStartupApprovedState(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", it.Name, false);
                    }
                    else
                    {
                        using (RegistryKey run = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
                            if (run != null && !string.IsNullOrEmpty(it.Command)) run.SetValue(it.Name, it.Command, RegistryValueKind.String);
                        using (RegistryKey dis = Registry.CurrentUser.OpenSubKey(@"Software\TrueClose\DisabledStartup", true))
                            if (dis != null) dis.DeleteValue(it.Name, false);
                        SetStartupApprovedState(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", it.Name, true);
                    }
                    return true;
                }
                if (it.Source == "StartupFolder")
                {
                    string stDir = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                    string fn = Path.GetFileName(it.Command);
                    if (string.IsNullOrEmpty(fn)) return false;
                    if (!wantEnable)
                    {
                        if (!Directory.Exists(DisabledStartupLinksDir)) Directory.CreateDirectory(DisabledStartupLinksDir);
                        string dst = Path.Combine(DisabledStartupLinksDir, fn);
                        if (File.Exists(it.Command) && !string.Equals(it.Command, dst, StringComparison.OrdinalIgnoreCase))
                        {
                            if (File.Exists(dst)) File.Delete(dst);
                            File.Move(it.Command, dst);
                        }
                        SetStartupApprovedState(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", fn, false);
                    }
                    else
                    {
                        string dst = Path.Combine(stDir, fn);
                        if (File.Exists(it.Command) && !string.Equals(it.Command, dst, StringComparison.OrdinalIgnoreCase))
                        {
                            if (File.Exists(dst)) File.Delete(dst);
                            File.Move(it.Command, dst);
                        }
                        SetStartupApprovedState(Registry.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\StartupFolder", fn, true);
                    }
                    return true;
                }
                if (it.Source == "HKLM" || it.Source == "HKLM32")
                {
                    needsElevation = true;
                    try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); } catch { }
                    return false;
                }
            }
            catch { }
            return false;
        }

        private void ToggleSelectedStartup()
        {
            int idx = _listStartup.SelectedIndex;
            if (idx < 0 || idx >= _startupItems.Count)
            {
                ShowToast("Bitte Eintrag wählen", "Klicke zuerst ein Programm in der Autostart-Liste an (oder nutze „🧹 Sinnloses AUS“).", Theme.AccentAmber);
                return;
            }
            StartupItem it = _startupItems[idx];
            if (string.Equals(it.Name, "TrueClose", StringComparison.OrdinalIgnoreCase) && it.Enabled)
            {
                ShowToast("TrueClose geschützt", "Nutze für TrueClose selbst den Schalter auf dem Dashboard.", Theme.AccentCyan);
                return;
            }
            bool wantEnable = !it.Enabled;
            bool needUac;
            bool ok = ApplySingleStartupState(it, wantEnable, out needUac);
            RefreshStartupList();
            if (ok)
            {
                string msg = (wantEnable ? "Autostart aktiviert: " : "Autostart deaktiviert: ") + it.Name;
                AddLog(msg);
                ShowToast(wantEnable ? "✓ Autostart AN" : "✓ Autostart AUS", it.Name + " (" + it.Source + ")", wantEnable ? Theme.AccentBlue : Theme.AccentGreen);
            }
            else
            {
                ShowToast("System-Autostart (Windows)", needUac ? ("„" + it.Name + "“ ist ein System-Autostart — Windows-Autostart-Einstellungen wurden zum Umschalten geöffnet.") : ("Konnte " + it.Name + " nicht ändern — nutze ggf. „Win Autostart“."), Theme.AccentCyan);
            }
        }

        private void DisableUnnecessaryStartupsAction()
        {
            _startupItems = CollectAllStartupItems();
            List<StartupItem> targets = _startupItems.Where(x => x.Enabled && x.IsRecommendedDisable && !x.IsEssential).ToList();
            if (targets.Count == 0)
            {
                RefreshStartupList();
                ShowToast("✓ Autostart bereits sauber!", "Keine unnötigen Autostart-Programme aktiv (TrueClose, Tailscale & Treiber geschützt).", Theme.AccentGreen);
                return;
            }

            int disabledCount = 0;
            List<string> disabledNames = new List<string>();
            List<StartupItem> hklmTargets = new List<StartupItem>();

            foreach (StartupItem it in targets)
            {
                if (it.Source == "HKLM" || it.Source == "HKLM32") { hklmTargets.Add(it); continue; }
                bool dummy;
                if (ApplySingleStartupState(it, false, out dummy))
                {
                    disabledCount++;
                    disabledNames.Add(it.Name);
                }
            }

            RefreshStartupList();
            if (disabledCount > 0)
            {
                string joined = string.Join(", ", disabledNames.ToArray());
                AddLog("🧹 Autostart bereinigt (" + disabledCount + " aus): " + joined);
                string extraSys = hklmTargets.Count > 0 ? (" • " + hklmTargets.Count + " System-Eintrag(e) bitte in Windows-Autostart umlegen.") : " (TrueClose, Tailscale & Treiber bleiben AN!)";
                ShowToast("✓ " + disabledCount + " unnötige Autostarts AUS!", joined + extraSys, Theme.AccentGreen);
                if (hklmTargets.Count > 0) { try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); } catch { } }
            }
            else if (hklmTargets.Count > 0)
            {
                try { Process.Start(new ProcessStartInfo("ms-settings:startupapps") { UseShellExecute = true }); } catch { }
                ShowToast("System-Autostarts gefunden", hklmTargets.Count + " System-Eintrag(e) — Windows-Autostart-Einstellungen wurden direkt geöffnet.", Theme.AccentCyan);
            }
            else
            {
                ShowToast("✓ Autostart bereits sauber!", "Keine unnötigen Benutzer-Autostarts aktiv.", Theme.AccentGreen);
            }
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
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
            Application.ThreadException += delegate(object s, ThreadExceptionEventArgs ex)
            {
                try { DiagnosticsManager.Record("UI-CrashGuard", ex.Exception != null ? ex.Exception.ToString() : "Unknown UI error"); } catch { }
            };
            AppDomain.CurrentDomain.UnhandledException += delegate(object s, UnhandledExceptionEventArgs ex)
            {
                try { DiagnosticsManager.Record("BG-CrashGuard", ex.ExceptionObject != null ? ex.ExceptionObject.ToString() : "Unknown BG error"); } catch { }
            };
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
