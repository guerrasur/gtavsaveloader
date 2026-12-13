using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Win32;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Saveloader
{
    static class Program
    {
        public const string Version = "1.3.0";
#if UITEST
        // Test builds never meet a real launcher: own window title and own single-instance lock.
        public const string WindowTitle = "GTA V Saveloader UITEST";
        const string MutexName = "Local\\GTAVSaveloaderUITEST";
#else
        public const string WindowTitle = "GTA V Saveloader";
        const string MutexName = "Local\\GTAVSaveloader";
#endif

        [STAThread]
        static void Main()
        {
            bool created;
            using (var mutex = new Mutex(true, MutexName, out created))
            {
                if (!created)
                {
                    IntPtr h = Native.FindWindow(null, WindowTitle);
                    if (h != IntPtr.Zero) { Native.ShowWindow(h, 9); Native.SetForegroundWindow(h); }
                    return;
                }
                try { Native.SetProcessDPIAware(); } catch { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.Run(new MainForm());
                GC.KeepAlive(mutex);
            }
        }
    }

    static class Native
    {
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern IntPtr FindWindow(string cls, string title);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int value, int size);
        [DllImport("kernel32.dll", SetLastError = true)] public static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        public static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

        public static string ProcessPath(int pid)
        {
            IntPtr h = OpenProcess(0x1000 /* QUERY_LIMITED_INFORMATION */, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024); int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }
    }

    static class Log
    {
        static string path;
        public static void Init(string dir) { path = Path.Combine(dir, "saveloader.log"); }
        public static void W(string s)
        {
            if (path == null) return;
            try { File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss  ") + s + "\r\n", Encoding.UTF8); } catch { }
        }
    }

    // UI language. Every user-facing string is written in both languages at the place it is used.
    static class Lang
    {
        public static bool En;
        public static string T(string es, string en) { return En ? en : es; }
        public static string Code { get { return En ? "en" : "es"; } }
    }

    class Config
    {
        public string ExeDir, IniPath, GameDir, SavesDir, DataDir, LaunchExe, Language;
        public bool Sound = true;
        public bool SavesManual;          // SavesDir comes from the ini, not from detection

        const string DefaultIni =
            "; GTA V Saveloader\r\n" +
            "[Paths]\r\n" +
            "; Game folder (the one with GTA5.exe), absolute or relative to this .exe. Empty = detect.\r\n" +
            "Game=\r\n" +
            "; Story Mode saves folder. Empty = detect (RUNE emulator or Documents\\Rockstar Games\\GTA V\\Profiles).\r\n" +
            "Saves=\r\n" +
            "; Launcher data: profiles, history, state and backups.\r\n" +
            "Data=data\r\n" +
            "; Executable started inside the game folder (PlayGTAV.exe or GTA5.exe).\r\n" +
            "Launch=PlayGTAV.exe\r\n" +
            "[Launcher]\r\n" +
            "; es or en. Empty = ask on start.\r\n" +
            "Language=\r\n" +
            "; Menu sounds (1 = on, 0 = off).\r\n" +
            "Sound=1\r\n";

        public static Dictionary<string, string> ReadIni(string path)
        {
            if (!File.Exists(path)) return new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            return ParseIni(File.ReadAllLines(path));
        }

        public static Dictionary<string, string> ParseIni(IEnumerable<string> lines)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var raw in lines)
            {
                string l = raw.Trim();
                if (l.Length == 0 || l[0] == ';' || l[0] == '#' || l[0] == '[') continue;
                int i = l.IndexOf('=');
                if (i > 0) d[l.Substring(0, i).Trim()] = l.Substring(i + 1).Trim();
            }
            return d;
        }

        // Reads a key, also accepting its name from the 1.0/1.1 Spanish ini.
        static string Get(Dictionary<string, string> d, string k, string old, string def)
        {
            string v;
            if (d.TryGetValue(k, out v) && v.Length > 0) return v;
            if (old != null && d.TryGetValue(old, out v) && v.Length > 0) return v;
            return def;
        }

        public bool HasGame { get { return GameDir != null && IsGameDir(GameDir); } }
        public bool HasSaves { get { return SavesDir != null && Directory.Exists(SavesDir); } }

        public static bool IsGameDir(string dir)
        {
            try { return dir != null && File.Exists(Path.Combine(dir, "GTA5.exe")); } catch { return false; }
        }

        public static Config Load()
        {
            var c = new Config();
            c.ExeDir = Path.GetDirectoryName(Application.ExecutablePath);
            c.IniPath = Path.Combine(c.ExeDir, "saveloader.ini");
            if (!File.Exists(c.IniPath)) { try { File.WriteAllText(c.IniPath, DefaultIni, new UTF8Encoding(false)); } catch { } }
            var d = ReadIni(c.IniPath);

            string lang = Get(d, "Language", "Idioma", "").ToLowerInvariant();
            c.Language = lang == "en" || lang == "es" ? lang : null;
            Lang.En = c.Language == "en";
            c.Sound = Get(d, "Sound", "Sonidos", "1") != "0";

            // A data folder from 1.0/1.1 ("datos") is kept when the ini does not name one.
            string data = Get(d, "Data", "Datos", "");
            if (data.Length == 0) data = Directory.Exists(Path.Combine(c.ExeDir, "datos")) ? "datos" : "data";
            c.DataDir = Path.GetFullPath(Path.Combine(c.ExeDir, data));

            string game = Get(d, "Game", "Juego", "");
            if (game.Length > 0)
            {
                try { c.GameDir = Path.GetFullPath(Path.Combine(c.ExeDir, game)); } catch { c.GameDir = null; }
                if (!IsGameDir(c.GameDir)) c.GameDir = null;
            }
            if (c.GameDir == null)
            {
                c.GameDir = Detect.GameDir(c.ExeDir);
                if (c.GameDir != null) { try { c.SetIni("Game", c.GameDir); } catch { } }
            }

            c.LaunchExe = Get(d, "Launch", "Lanzar", "PlayGTAV.exe");
            if (c.GameDir != null && !File.Exists(Path.Combine(c.GameDir, c.LaunchExe)))
                c.LaunchExe = File.Exists(Path.Combine(c.GameDir, "PlayGTAV.exe")) ? "PlayGTAV.exe" : "GTA5.exe";

            string saves = Get(d, "Saves", "Partidas", "");
            if (saves.Length > 0)
            {
                try { c.SavesDir = Path.GetFullPath(Path.Combine(c.ExeDir, saves)); c.SavesManual = true; } catch { }
            }
            if (c.SavesDir == null && c.GameDir != null) c.SavesDir = Detect.SavesDir(c.GameDir);
            return c;
        }

        // Rewrites one key of saveloader.ini in place (comments and other keys are kept).
        public void SetIni(string key, string value)
        {
            var lines = File.Exists(IniPath) ? new List<string>(File.ReadAllLines(IniPath)) : new List<string>();
            bool done = false;
            for (int i = 0; i < lines.Count && !done; i++)
            {
                string l = lines[i].Trim();
                int eq = l.IndexOf('=');
                if (eq > 0 && l[0] != ';' && l[0] != '#' && string.Equals(l.Substring(0, eq).Trim(), key, StringComparison.OrdinalIgnoreCase))
                { lines[i] = key + "=" + value; done = true; }
            }
            if (!done) lines.Add(key + "=" + value);
            Util.WriteAtomic(IniPath, string.Join("\r\n", lines) + "\r\n");
        }
    }

    // Finds GTA V Legacy and its Story Mode saves on any PC.
    static class Detect
    {
        public static string GameDir(string exeDir)
        {
            var cands = new List<string>();
            // 1. Next to the launcher: inside the game folder, beside it, or holding it.
            cands.Add(exeDir);
            string parent = Path.GetDirectoryName(exeDir);
            if (parent != null) cands.Add(parent);
            AddSubdirs(cands, exeDir);
            if (parent != null) AddSubdirs(cands, parent);
            // 2. What the installers write in the registry.
            foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
                foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
                {
                    AddReg(cands, hive, view, @"SOFTWARE\Rockstar Games\Grand Theft Auto V", "InstallFolder");
                    AddReg(cands, hive, view, @"SOFTWARE\Rockstar Games\GTAV", "InstallFolderSteam");
                    AddReg(cands, hive, view, @"SOFTWARE\Rockstar Games\GTAV", "InstallFolderEpic");
                    AddReg(cands, hive, view, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Steam App 271590", "InstallLocation");
                }
            // 3. Every Steam library.
            foreach (var lib in SteamLibraries())
                cands.Add(Path.Combine(lib, "steamapps", "common", "Grand Theft Auto V"));
            // 4. Usual install folders.
            string pf = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
            string pf86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            foreach (var root in new[] { pf, pf86 })
            {
                if (string.IsNullOrEmpty(root)) continue;
                cands.Add(Path.Combine(root, "Rockstar Games", "Grand Theft Auto V"));
                cands.Add(Path.Combine(root, "Epic Games", "GTAV"));
            }

            foreach (var c in cands)
            {
                if (string.IsNullOrEmpty(c)) continue;
                string dir = c.Trim().Trim('"');
                // Some keys point at a "GTAV" subfolder or at the exe itself.
                foreach (var d in new[] { dir, SafeParent(dir) })
                    if (Config.IsGameDir(d)) { try { return Path.GetFullPath(d); } catch { } }
            }
            return null;
        }

        static string SafeParent(string p) { try { return Path.GetDirectoryName(p.TrimEnd('\\')); } catch { return null; } }

        static void AddSubdirs(List<string> list, string dir)
        {
            try { list.AddRange(Directory.GetDirectories(dir)); } catch { }
        }

        static void AddReg(List<string> list, RegistryHive hive, RegistryView view, string key, string value)
        {
            try
            {
                using (var b = RegistryKey.OpenBaseKey(hive, view))
                using (var k = b.OpenSubKey(key))
                {
                    var v = k == null ? null : k.GetValue(value) as string;
                    if (!string.IsNullOrEmpty(v)) list.Add(v);
                }
            }
            catch { }
        }

        static List<string> SteamLibraries()
        {
            var libs = new List<string>();
            string steam = null;
            try
            {
                using (var k = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam"))
                    if (k != null) steam = k.GetValue("SteamPath") as string;
                if (steam == null)
                    using (var b = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, RegistryView.Registry32))
                    using (var k = b.OpenSubKey(@"SOFTWARE\Valve\Steam"))
                        if (k != null) steam = k.GetValue("InstallPath") as string;
            }
            catch { }
            if (steam == null) return libs;
            steam = steam.Replace('/', '\\');
            libs.Add(steam);
            try
            {
                string vdf = Path.Combine(steam, "steamapps", "libraryfolders.vdf");
                if (File.Exists(vdf))
                    foreach (System.Text.RegularExpressions.Match m in
                             System.Text.RegularExpressions.Regex.Matches(File.ReadAllText(vdf), "\"path\"\\s+\"([^\"]+)\""))
                        libs.Add(m.Groups[1].Value.Replace("\\\\", "\\"));
            }
            catch { }
            return libs;
        }

        // RUNE emulator first (its UserId is in the game folder), then the official Rockstar profile folder.
        public static string SavesDir(string gameDir)
        {
            try
            {
                var emu = Config.ReadIni(Path.Combine(gameDir, "socialclub_emu.ini"));
                string uid;
                if (emu.TryGetValue("UserId", out uid) && uid.Length > 0)
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments), "Socialclub", "RUNE", "GTA V", uid);
            }
            catch { }
            try
            {
                string profiles = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Rockstar Games", "GTA V", "Profiles");
                if (!Directory.Exists(profiles)) return null;
                // The profile that was saved to most recently is the one in use.
                string best = null; DateTime bestT = DateTime.MinValue;
                foreach (var d in Directory.GetDirectories(profiles))
                {
                    DateTime t = DateTime.MinValue;
                    bool any = false;
                    foreach (var f in Directory.GetFiles(d))
                    {
                        string n = Path.GetFileName(f);
                        if (n.StartsWith("SGTA5", StringComparison.OrdinalIgnoreCase) || n.Equals("cfg.dat", StringComparison.OrdinalIgnoreCase))
                        {
                            any = true;
                            DateTime w = File.GetLastWriteTimeUtc(f);
                            if (w > t) t = w;
                        }
                    }
                    if (any && (best == null || t > bestT)) { best = d; bestT = t; }
                }
                return best;
            }
            catch { return null; }
        }

        // A folder the user picked as the saves folder: it must look like one, or be empty.
        public static bool LooksLikeSaves(string dir)
        {
            try
            {
                var files = Directory.GetFiles(dir);
                if (files.Length == 0) return true;
                foreach (var f in files)
                {
                    string n = Path.GetFileName(f);
                    if (n.StartsWith("SGTA5", StringComparison.OrdinalIgnoreCase) || n.Equals("cfg.dat", StringComparison.OrdinalIgnoreCase) || n.Equals("pc_settings.bin", StringComparison.OrdinalIgnoreCase))
                        return true;
                }
            }
            catch { }
            return false;
        }
    }


    static class Util
    {
        public const string TmpSuffix = ".saveloader-tmp";

        public static string Hash(string path)
        {
            using (var sha = SHA1.Create())
            using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                return BitConverter.ToString(sha.ComputeHash(fs)).Replace("-", "");
        }

        public static string PairHash(string main, string bak)
        {
            return Hash(main) + "/" + (bak != null && File.Exists(bak) ? Hash(bak) : "-");
        }

        // Copies through a temp file in the destination folder, then swaps it in; keeps the source's write time.
        public static void CopyWithTime(string src, string dst)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(dst));
            DateTime t = File.GetLastWriteTimeUtc(src);
            string tmp = dst + TmpSuffix;
            File.Copy(src, tmp, true);
            File.SetAttributes(tmp, FileAttributes.Normal);
            if (File.Exists(dst))
            {
                File.SetAttributes(dst, FileAttributes.Normal);
                File.Replace(tmp, dst, null);
            }
            else File.Move(tmp, dst);
            File.SetLastWriteTimeUtc(dst, t);
        }

        public static string UniquePath(string dir, string name)
        {
            Directory.CreateDirectory(dir);
            string p = Path.Combine(dir, name);
            for (int i = 2; File.Exists(p) || Directory.Exists(p); i++)
                p = Path.Combine(dir, Path.GetFileNameWithoutExtension(name) + " (" + i + ")" + Path.GetExtension(name));
            return p;
        }

        public static void MoveToDir(string file, string dir)
        {
            if (!File.Exists(file)) return;
            File.SetAttributes(file, FileAttributes.Normal);
            File.Move(file, UniquePath(dir, Path.GetFileName(file)));
        }

        public static void CopyToDir(string file, string dir)
        {
            if (!File.Exists(file)) return;
            string dst = UniquePath(dir, Path.GetFileName(file));
            File.Copy(file, dst);
            File.SetLastWriteTimeUtc(dst, File.GetLastWriteTimeUtc(file));
        }

        public static void WriteAtomic(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + TmpSuffix;
            File.WriteAllText(tmp, text, new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(tmp, path, null); else File.Move(tmp, path);
        }

        public static void CopyTree(string src, string dst)
        {
            if (!Directory.Exists(src)) return;
            Directory.CreateDirectory(dst);
            foreach (var f in Directory.GetFiles(src))
            {
                string d = Path.Combine(dst, Path.GetFileName(f));
                File.Copy(f, d, true);
                File.SetLastWriteTimeUtc(d, File.GetLastWriteTimeUtc(f));
            }
            foreach (var sub in Directory.GetDirectories(src))
                CopyTree(sub, Path.Combine(dst, Path.GetFileName(sub)));
        }

        // Story Mode save header: UTF-16LE title at offset 4, e.g. "Bienes dañados (73.6%)".
        public static string ReadTitle(string path)
        {
            try
            {
                using (var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) return ReadTitle(fs);
            }
            catch { return Lang.T("Partida", "Save"); }
        }

        public static string ReadTitle(Stream s)
        {
            try
            {
                byte[] b = new byte[0x204];
                int n = 0, r;
                while (n < b.Length && (r = s.Read(b, n, b.Length - n)) > 0) n += r;
                var sb = new StringBuilder();
                for (int i = 4; i + 1 < n; i += 2)
                {
                    char c = (char)(b[i] | (b[i + 1] << 8));
                    if (c == '\0') break;
                    if (c < ' ') return Lang.T("Partida", "Save");
                    sb.Append(c);
                }
                if (sb.Length == 0) return Lang.T("Partida", "Save");
                // The header title ends with " - MM/dd/yy HH:mm:ss"; the launcher shows the date in its own column.
                return System.Text.RegularExpressions.Regex.Replace(sb.ToString(), @"\s+-\s+[\d\./\-]+\s+[\d:]+\s*$", "");
            }
            catch { return Lang.T("Partida", "Save"); }
        }
    }
}
