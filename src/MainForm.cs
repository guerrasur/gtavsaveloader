using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Windows.Forms;

namespace Saveloader
{
    class Dialog
    {
        public Image Title;
        public string Message;
        public string[] Buttons;
        public int Focus;
        public int Cancel = -1;          // index used by Esc / B; -1 = not cancellable
        public Action<int> OnResult;
        public bool IsInput;
        public string Text = "";
        public RectangleF[] BtnRects = new RectangleF[0];
    }

    enum RK { Profile, Opt, Save, Add, Sep, Settings, SetOpt, ImpRow, ImpBtn, Lang, Check }

    // One profile in the export / import picker.
    class XItem
    {
        public string Key, Name, Sub;
        public bool On = true;
    }

    // One line of the menu. The whole menu is a single vertical list that is rebuilt on every change.
    class Row
    {
        public RK Kind;
        public string Key, Text, Sub, Right;
        public Color RightColor = Color.Empty;
        public Profile P;
        public SaveEntry Save;
        public int Imp = -1;
        public bool Expanded, Marked, Enabled = true;
        public float Y, H;
        public bool Focusable { get { return Kind != RK.Sep; } }
    }

    class MainForm : Form
    {
        // ---- logical layout of the 9:16 panel (scaled to fit the screen) ----
        const float PW = 432, PH = 768, X0 = 30, X1 = 402;
        const float ListTop = 176, ListBottom = 716, Gap = 2, ItemH = 38;
        const int Preview = 3;            // saves shown under "Elegir partida" before it is opened

        static readonly Color Yellow = Color.FromArgb(240, 200, 80);
        static readonly Color Green = Color.FromArgb(114, 204, 114);
        static readonly Color PanelDark = Color.FromArgb(26, 26, 26);
        static readonly Color SubDark = Color.FromArgb(17, 17, 17);
        static readonly Color Muted = Color.FromArgb(150, 150, 150);
        static readonly Color Disabled = Color.FromArgb(105, 105, 105);

        enum Mode { Loading, Language, Main, Import, Waiting, Transfer }

        Config cfg;
        Store store;
        float S = 1f;
        Mode mode = Mode.Loading;
        Dialog dlg;
        string status = "";
        int tick;

        // menu state
        List<Row> rows = new List<Row>();
        string focusKey;
        string expanded;                  // id of the open profile, or null
        bool savesAll, settingsOpen;
        float scrollY;

        List<ImportRow> importRows;
        List<string> importNames;

        // export / import of profiles
        bool xExport;
        string xZip, xDir;
        List<XItem> xItems;

        DateTime launchAt, lastAny, lastGta;
        bool sawGta, hiddenForGame;

        Image imgTitle, imgLanguage;
        readonly Dictionary<string, Image> imgCache = new Dictionary<string, Image>();
        // Lettering in the current language: "alert", "new", "rename", "playing", "import".
        Image Img(string key)
        {
            string name = key + "_" + Lang.Code + ".png";
            Image img;
            if (!imgCache.TryGetValue(name, out img)) { img = Res(name); imgCache[name] = img; }
            return img;
        }
        TF fItem, fItemBold, fSmall, fTiny;
        readonly Timer frame = new Timer { Interval = 16 };
        readonly Timer waitTimer = new Timer { Interval = 1000 };
        readonly Gamepad pad = new Gamepad();
        Sfx sfx;

        public MainForm()
        {
            Text = Program.WindowTitle;
            FormBorderStyle = FormBorderStyle.Sizable;
            MaximizeBox = true;
#if UITEST
            StartPosition = FormStartPosition.Manual;
            Location = new Point(-5000, 0);
#else
            StartPosition = FormStartPosition.CenterScreen;
#endif
            BackColor = Color.Black;
            KeyPreview = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }

            imgTitle = Res("title.png"); imgLanguage = Res("language.png");
            GdiText.Init(Path.Combine(Path.GetDirectoryName(Application.ExecutablePath), "Chalet.otf"));
            fItem = new TF(16f, false);
            fItemBold = new TF(16f, true);
            fSmall = new TF(14f, false);
            fTiny = new TF(13f, false);
            sfx = new Sfx();

            // DPI scale, reduced if needed so the whole panel fits the screen.
            float dpi;
            using (var g = CreateGraphics()) dpi = g.DpiX / 96f;
            var wa = Screen.PrimaryScreen.WorkingArea;
            S = Math.Min(dpi, Math.Min(wa.Height * 0.66f / PH, (wa.Width - 40f) / PW));
            S = (float)Math.Floor(S * 100) / 100f;
            ClientSize = new Size((int)Math.Ceiling(PW * S), (int)Math.Ceiling(PH * S));
            MinimumSize = Size;

            frame.Tick += OnFrame;
            waitTimer.Tick += OnWaitTick;
        }

        static Image Res(string name)
        {
            var s = Assembly.GetExecutingAssembly().GetManifestResourceStream(name);
            return s == null ? null : Image.FromStream(s);
        }

#if UITEST
        // Test builds open off-screen and never take the focus, so they cannot disturb a running game.
        protected override bool ShowWithoutActivation { get { return true; } }
        protected override CreateParams CreateParams { get { var p = base.CreateParams; p.ExStyle |= 0x08000000 /* WS_EX_NOACTIVATE */; return p; } }
#endif

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int on = 1;
            try { Native.DwmSetWindowAttribute(Handle, 20, ref on, 4); } catch { }
        }

        protected override void OnShown(EventArgs e)
        {
            base.OnShown(e);
            frame.Start();
            Startup();
#if UITEST
            UiTestStart();
#endif
        }

#if UITEST
        // Test-only build: replays SAVELOADER_UITEST="U,D,L,R,A,B,Q,E,T:text,S:file.png,W:ms" one step at a time.
        Queue<string> uiSteps;
        int uiWait;
        void UiTestStart()
        {
            string s = Environment.GetEnvironmentVariable("SAVELOADER_UITEST");
            if (string.IsNullOrEmpty(s)) return;
            uiSteps = new Queue<string>(s.Split(','));
            var t = new Timer { Interval = 50 };
            t.Tick += (o, e) =>
            {
                if (uiWait > 0) { uiWait -= 50; return; }
                if (uiSteps.Count == 0) { t.Stop(); return; }
                string st = uiSteps.Dequeue();
                uiWait = 350;
                switch (st[0])
                {
                    case 'U': HandleKey(PadKey.Up); break;
                    case 'D': HandleKey(PadKey.Down); break;
                    case 'L': HandleKey(PadKey.Left); break;
                    case 'R': HandleKey(PadKey.Right); break;
                    case 'A': HandleKey(PadKey.Accept); break;
                    case 'B': HandleKey(PadKey.Back); break;
                    case 'Q': HandleKey(PadKey.PrevTab); break;
                    case 'E': HandleKey(PadKey.NextTab); break;
                    case 'F': ToggleFullscreen(); break;
                    case 'T': if (dlg != null) { dlg.Text = st.Substring(2); Invalidate(); } break;
                    case 'W': uiWait = int.Parse(st.Substring(2)); break;
                    case 'S':
                        using (var bmp = new Bitmap(Width, Height))
                        {
                            DrawToBitmap(bmp, new Rectangle(0, 0, Width, Height));
                            bmp.Save(st.Substring(2));
                        }
                        break;
                }
            };
            t.Start();
        }
#endif

        // ================= flow =================

        void Startup()
        {
            cfg = Config.Load();
            Sfx.Enabled = cfg.Sound;
            if (cfg.Language == null)
            {
                // First start: pick the language before anything else.
                mode = Mode.Language; scrollY = 0; focusKey = "L:en";
                Rebuild(); Invalidate();
                return;
            }
            StartupPaths();
        }

        void ChooseLanguage(bool en)
        {
            Lang.En = en;
            cfg.Language = Lang.Code;
            SaveIni("Language", cfg.Language);
            mode = Mode.Loading;
            StartupPaths();
        }

        // Makes sure the game and its saves were found; asks for the folder otherwise.
        void StartupPaths()
        {
            mode = Mode.Loading;
            if (!cfg.HasGame)
            {
                Alert(Lang.T("No encontré GTA V (Legacy) en esta PC.\nElegí la carpeta del juego: la que tiene GTA5.exe.",
                             "GTA V (Legacy) was not found on this PC.\nChoose the game folder: the one with GTA5.exe."),
                      new[] { Lang.T("Elegir carpeta", "Choose folder"), Lang.T("Salir", "Exit") },
                      i => { if (i == 0) PickStartFolder(true); else Close(); });
                return;
            }
            if (cfg.SavesDir == null)
            {
                Alert(Lang.T("No encontré la carpeta de partidas del modo historia.\nElegí la carpeta que tiene los archivos SGTA500…",
                             "The Story Mode saves folder was not found.\nChoose the folder with the SGTA500… files."),
                      new[] { Lang.T("Elegir carpeta", "Choose folder"), Lang.T("Salir", "Exit") },
                      i => { if (i == 0) PickStartFolder(false); else Close(); });
                return;
            }
            try
            {
                store = new Store(cfg);
                store.Init();
                if (store.GameRunning()) { BeginWaiting(false); return; }
                AfterGameFree();
            }
            catch (Exception ex) { mode = Mode.Main; Fail(Lang.T("No se pudo iniciar", "Could not start"), ex); }
        }

        void PickStartFolder(bool game)
        {
            string dir = BrowseFolder(game
                ? Lang.T("Elegí la carpeta de GTA V (la que tiene GTA5.exe).", "Choose the GTA V folder (the one with GTA5.exe).")
                : Lang.T("Elegí la carpeta de partidas (la que tiene los archivos SGTA500…).", "Choose the saves folder (the one with the SGTA500… files)."), null);
            if (dir != null)
            {
                bool ok = game ? Config.IsGameDir(dir) : Detect.LooksLikeSaves(dir);
                if (ok)
                {
                    SaveIni(game ? "Game" : "Saves", dir);
                    cfg = Config.Load();
                }
                else
                {
                    Alert(game ? Lang.T("Esa carpeta no tiene GTA5.exe.", "That folder has no GTA5.exe.")
                               : Lang.T("Esa carpeta no parece de partidas de GTA V.", "That folder does not look like a GTA V saves folder."),
                          new[] { Lang.T("Aceptar", "OK") }, i => StartupPaths());
                    return;
                }
            }
            StartupPaths();
        }

        string BrowseFolder(string description, string start)
        {
            using (var fb = new FolderBrowserDialog { Description = description, ShowNewFolderButton = false })
            {
                if (start != null && Directory.Exists(start)) fb.SelectedPath = start;
                return fb.ShowDialog(this) == DialogResult.OK ? Path.GetFullPath(fb.SelectedPath) : null;
            }
        }

        void AfterGameFree()
        {
            if (store.FirstRun) { StartFirstRun(); return; }
            string msg = store.Recover();
            mode = Mode.Main;
            if (msg != null) status = msg;
            FocusOwner();
            Invalidate();
        }

        void FocusOwner()
        {
            var owner = store.Find(store.J.Dueno) ?? store.Profiles.FirstOrDefault();
            focusKey = owner != null ? "P:" + owner.Id : "ADD";
            Rebuild();
        }

        // First run: back everything up, then either split the saves with import.cfg or give them all to one new profile.
        void StartFirstRun()
        {
            try { store.BackupInitial(); }
            catch (Exception ex) { mode = Mode.Main; Fail(Lang.T("No se pudo hacer la copia de seguridad inicial", "The initial backup failed"), ex); return; }
            string backup = Lang.T("Copia de seguridad hecha antes de tocar nada: ", "Backup made before touching anything: ") + store.RelData(store.BackupDir);
            if (store.HasImportCfg)
            {
                int filesOwner;
                importRows = store.BuildImportRows(Lang.T("Jugador 1", "Player 1"), out importNames, out filesOwner);
                mode = Mode.Import; scrollY = 0; focusKey = "I:0";
                status = backup;
                Rebuild();
                Invalidate();
                return;
            }
            mode = Mode.Main;
            status = backup;
            string prompt = store.HasSavesToImport
                ? Lang.T("Nombre de tu perfil.\nLas partidas que ya tenés quedan guardadas en él.", "Name your profile.\nThe saves you already have are kept in it.")
                : Lang.T("Nombre de tu primer perfil:", "Name your first profile:");
            ShowInput(Img("new"), prompt, "", name =>
            {
                if (store.GameRunning()) { Alert(Lang.T("GTA V está abierto. Cerralo antes de crear el perfil.", "GTA V is running. Close it before creating the profile."), new[] { Lang.T("Aceptar", "OK") }, i => StartFirstRun()); return; }
                try
                {
                    List<string> names; int fo;
                    var rowsIn = store.BuildImportRows(name, out names, out fo);
                    var owner = store.Import(rowsIn, names);
                    expanded = null; focusKey = "P:" + owner.Id;
                    status = Lang.T("Perfil " + owner.Name + " listo. ", "Profile " + owner.Name + " is ready. ") + backup;
                }
                catch (Exception ex) { Fail(Lang.T("La importación falló (los originales siguen en la copia de seguridad)", "The import failed (the originals are still in the backup)"), ex); }
            }, null, false);
        }

        // ---- game session: the window hides while the game runs and comes back when it closes ----

        void BeginWaiting(bool ours)
        {
            mode = Mode.Waiting;
            launchAt = lastAny = lastGta = DateTime.Now;
            sawGta = false;
            if (!ours) { try { sawGta = store.GameProcesses().Contains("GTA5"); } catch { } }
            waitTimer.Start();
            Invalidate();
        }

        void OnWaitTick(object s, EventArgs e)
        {
            List<string> procs;
            try { procs = store.GameProcesses(); } catch { procs = new List<string> { "GTA5" }; }
            DateTime now = DateTime.Now;
            if (procs.Count > 0) lastAny = now;
            if (procs.Contains("GTA5")) { sawGta = true; lastGta = now; }
            // Once GTA5.exe has run, its exit ends the session (PlayGTAV may linger a little).
            // If it never shows up, give the launcher time and stop when nothing of the game is left.
            bool done = sawGta
                ? (now - lastGta).TotalSeconds >= 4
                : procs.Count == 0 && (now - lastAny).TotalSeconds >= 15 && (now - launchAt).TotalSeconds >= 30;
            if (!done) { Invalidate(); return; }
            waitTimer.Stop();
            try
            {
                if (store.FirstRun) StartFirstRun();
                else
                {
                    status = store.FinishSession();
                    mode = Mode.Main;
                    savesAll = false;
                    Rebuild();
                }
            }
            catch (Exception ex) { mode = Mode.Main; Fail(Lang.T("No se pudieron guardar los datos del juego", "Could not save the game data"), ex); }
            ComeBack();
            sfx.Select();
            Invalidate();
        }

        void ComeBack()
        {
            if (hiddenForGame || !Visible) { Show(); hiddenForGame = false; }
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
#if !UITEST
            Activate();
            try { Native.SetForegroundWindow(Handle); } catch { }
#endif
        }

        void Play(Profile p)
        {
            if (p == null) return;
            if (store.GameRunning()) { Alert(Lang.T("GTA V ya está abierto.\nCerralo para poder cambiar de perfil.", "GTA V is already running.\nClose it to switch profiles.")); return; }
            Cursor = Cursors.WaitCursor;
            try { store.PrepareSession(p); }
            catch (Exception ex) { Fail(Lang.T("No se pudo preparar el perfil ", "Could not prepare profile ") + p.Name, ex); return; }
            finally { Cursor = Cursors.Default; }
            try
            {
                Process.Start(new ProcessStartInfo(Path.Combine(cfg.GameDir, cfg.LaunchExe))
                { WorkingDirectory = cfg.GameDir, UseShellExecute = true });
            }
            catch (Exception ex) { Fail(Lang.T("No se pudo abrir el juego", "Could not start the game"), ex); return; }
            store.MarkPlaying(p);
            BeginWaiting(true);
            hiddenForGame = true;
            Hide();
        }

        // ---- profiles ----

        static string[] YesNo { get { return new[] { Lang.T("Sí", "Yes"), "No" }; } }

        string GameOpen(string es, string en) { return Lang.T("GTA V está abierto. Cerralo antes de " + es + ".", "GTA V is running. Close it before " + en + "."); }

        void NewProfile()
        {
            ShowInput(Img("new"), Lang.T("Nombre del perfil nuevo:", "Name of the new profile:"), "", name =>
            {
                var p = store.CreateProfile(name);
                expanded = null; savesAll = false;
                focusKey = "P:" + p.Id;
                status = Lang.T("Perfil " + name + " creado. Arranca sin partidas.", "Profile " + name + " created. It starts with no saves.");
            }, null);
        }

        void RenameProfile(Profile p)
        {
            ShowInput(Img("rename"), Lang.T("Nuevo nombre para " + p.Name + ":", "New name for " + p.Name + ":"), p.Name, name =>
            {
                store.RenameProfile(p, name);
                status = Lang.T("Perfil renombrado a " + name + ".", "Profile renamed to " + name + ".");
            }, p);
        }

        void DeleteProfile(Profile p)
        {
            int n = p.Saves.Count;
            string trash = store.RelData(Path.Combine(cfg.DataDir, "trash"));
            Alert(Lang.T("¿Seguro que querés borrar el perfil \"" + p.Name + "\"?\n" +
                         (n == 1 ? "Su partida" : "Sus " + n + " partidas") + " y sus datos se mueven a la papelera del lanzador (" + trash + ").",
                         "Delete the profile \"" + p.Name + "\"?\n" +
                         (n == 1 ? "Its save" : "Its " + n + " saves") + " and data are moved to the launcher's trash (" + trash + ")."),
                  YesNo, i =>
                  {
                      if (i != 0) return;
                      if (store.GameRunning()) { Alert(GameOpen("borrar un perfil", "deleting a profile")); return; }
                      try
                      {
                          store.Recover();
                          store.DeleteProfile(p);
                          expanded = null; savesAll = false;
                          var first = store.Profiles.FirstOrDefault();
                          focusKey = first != null ? "P:" + first.Id : "ADD";
                          status = Lang.T("Perfil " + p.Name + " movido a la papelera.", "Profile " + p.Name + " moved to the trash.");
                      }
                      catch (Exception ex) { Fail(Lang.T("No se pudo borrar el perfil", "Could not delete the profile"), ex); }
                  }, 1);
        }

        void ChooseSave(Profile p, SaveEntry e)
        {
            store.SetChosen(p, e);
            var load = p.ToLoad;
            status = load == p.Latest ? Lang.T("Se carga la partida más reciente.", "The most recent save will be loaded.") :
                Lang.T("Se carga \"" + load.Title + "\". Las más recientes no aparecen en el juego esta vez, pero no se pierden.",
                       "\"" + load.Title + "\" will be loaded. Newer saves are left out of the game this time, but they are kept.");
            if (savesAll) { savesAll = false; focusKey = "O:play"; }
        }

        void ToggleProfile(Profile p)
        {
            if (expanded == p.Id) { expanded = null; savesAll = false; }
            else { expanded = p.Id; savesAll = false; settingsOpen = false; }
            focusKey = "P:" + p.Id;
        }

        // ---- import (only with import.cfg) ----

        void ConfirmImport()
        {
            var counts = importNames.Select((n, i) => n + ": " + importRows.Count(r => r.Key != "FILES" && r.Owner == i)).ToArray();
            var files = importRows.First(r => r.Key == "FILES");
            Alert(Lang.T("¿Seguro que querés importar las partidas así?\n", "Import the saves like this?\n") + string.Join("   ·   ", counts) +
                  "\n" + files.Label + " → " + importNames[files.Owner] + ". " +
                  Lang.T("La configuración del juego se copia a todos.", "The game settings are copied to everyone."),
                  YesNo, i =>
                  {
                      if (i != 0) return;
                      if (store.GameRunning()) { Alert(GameOpen("importar", "importing")); return; }
                      try
                      {
                          var owner = store.Import(importRows, importNames);
                          mode = Mode.Main; scrollY = 0;
                          focusKey = "P:" + owner.Id;
                          status = Lang.T("Importación lista. La copia de seguridad quedó en ", "Import done. The backup is in ") + store.RelData(store.BackupDir);
                      }
                      catch (Exception ex) { Fail(Lang.T("La importación falló (los originales siguen en la copia de seguridad)", "The import failed (the originals are still in the backup)"), ex); }
                  }, 1, Img("import"));
        }

        // ---- settings ----

        void ToggleLanguage()
        {
            Lang.En = !Lang.En;
            cfg.Language = Lang.Code;
            SaveIni("Language", cfg.Language);
            status = Lang.T("Idioma: español.", "Language: English.");
        }

        void ToggleSound()
        {
            cfg.Sound = !cfg.Sound;
            Sfx.Enabled = cfg.Sound;
            SaveIni("Sound", cfg.Sound ? "1" : "0");
            if (cfg.Sound) sfx.Select();
        }

        void ToggleLaunchExe()
        {
            string next = string.Equals(cfg.LaunchExe, "GTA5.exe", StringComparison.OrdinalIgnoreCase) ? "PlayGTAV.exe" : "GTA5.exe";
            if (!File.Exists(Path.Combine(cfg.GameDir, next))) { Alert(Lang.T("No encontré " + next + " en la carpeta del juego.", next + " is not in the game folder.")); return; }
            cfg.LaunchExe = next;
            SaveIni("Launch", next);
            status = Lang.T("El juego se va a abrir con " + next + ".", "The game will start with " + next + ".");
        }

        void SaveIni(string key, string value)
        {
            try { cfg.SetIni(key, value); }
            catch (Exception ex) { Fail(Lang.T("No se pudo guardar saveloader.ini", "Could not save saveloader.ini"), ex); }
        }

        void ChangeGameDir()
        {
            if (store.GameRunning()) { Alert(GameOpen("cambiar la carpeta del juego", "changing the game folder")); return; }
            string dir = BrowseFolder(Lang.T("Elegí la carpeta de GTA V (la que tiene GTA5.exe).", "Choose the GTA V folder (the one with GTA5.exe)."), cfg.GameDir);
            if (dir == null || SamePath(dir, cfg.GameDir)) return;
            if (!Config.IsGameDir(dir)) { Alert(Lang.T("Esa carpeta no tiene GTA5.exe.", "That folder has no GTA5.exe.")); return; }
            ConfirmPath("Game", dir, Lang.T("¿Seguro que querés cambiar la carpeta del juego?", "Change the game folder?"));
        }

        void ChangeSavesDir()
        {
            if (store.GameRunning()) { Alert(GameOpen("cambiar la carpeta de partidas", "changing the saves folder")); return; }
            string dir = BrowseFolder(Lang.T("Elegí la carpeta de partidas (la que tiene los archivos SGTA500…).", "Choose the saves folder (the one with the SGTA500… files)."), cfg.SavesDir);
            if (dir == null || SamePath(dir, cfg.SavesDir)) return;
            if (!Detect.LooksLikeSaves(dir)) { Alert(Lang.T("Esa carpeta no parece de partidas de GTA V.", "That folder does not look like a GTA V saves folder.")); return; }
            ConfirmPath("Saves", dir, Lang.T("¿Seguro que querés cambiar la carpeta de partidas?", "Change the saves folder?"));
        }

        static bool SamePath(string a, string b)
        {
            return a != null && b != null && string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);
        }

        void ConfirmPath(string key, string dir, string question)
        {
            string unowned = store.RelData(Path.Combine(cfg.DataDir, "unowned"));
            Alert(question + "\n" + dir + "\n" +
                  Lang.T("Lo que haya ahí se guarda aparte (" + unowned + ") hasta que juegues con un perfil.",
                         "Whatever is there is kept aside (" + unowned + ") until you play with a profile."),
                  YesNo, i => { if (i == 0) ApplyPath(key, dir); }, 1);
        }

        void ApplyPath(string key, string dir)
        {
            string oldValue = key == "Game" ? cfg.GameDir : cfg.SavesManual ? cfg.SavesDir : "";
            try
            {
                store.Recover();                         // pending changes in the old folders go to their owner first
                cfg.SetIni(key, dir);
                var nc = Config.Load();
                if (!nc.HasGame || nc.SavesDir == null)
                {
                    cfg.SetIni(key, oldValue);
                    Alert(Lang.T("Con esa carpeta no encuentro el juego o sus partidas. No se cambió nada.", "With that folder the game or its saves cannot be found. Nothing was changed."));
                    return;
                }
                // The new folders belong to nobody yet: whatever they hold is kept aside, never deleted.
                store.J = new Journal();
                store.SaveJournal();
                Log.W((key == "Game" ? "game" : "saves") + " folder changed -> " + dir);
                cfg = nc;
                Sfx.Enabled = cfg.Sound;
                store = new Store(cfg);
                store.Init();
                string msg = store.Recover();
                status = (key == "Game" ? Lang.T("Carpeta del juego: ", "Game folder: ") + cfg.GameDir : Lang.T("Carpeta de partidas: ", "Saves folder: ") + cfg.SavesDir) +
                         (msg != null ? ". " + msg : "");
            }
            catch (Exception ex) { Fail(Lang.T("No se pudo cambiar la carpeta", "Could not change the folder"), ex); }
        }

        void OpenDataDir()
        {
            try { Process.Start("explorer.exe", "\"" + cfg.DataDir + "\""); }
            catch (Exception ex) { Fail(Lang.T("No se pudo abrir la carpeta de datos", "Could not open the data folder"), ex); }
        }

        // ---- export / import of profiles (.zip) ----

        string XStartDir()
        {
            if (xDir != null && Directory.Exists(xDir)) return xDir;
            return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
        }

        static string SavesText(int n)
        {
            return n + (n == 1 ? Lang.T(" partida", " save") : Lang.T(" partidas", " saves"));
        }

        string Describe(int saves, string latest, DateTime date)
        {
            if (saves == 0) return Lang.T("Sin partidas", "No saves");
            string pct = Percent(latest);
            return SavesText(saves) + "  ·  " + (pct.Length > 0 ? pct : latest) + "  ·  " + date.ToString(Lang.En ? "MM/dd/yy" : "dd/MM/yy");
        }

        void StartExport()
        {
            if (store.Profiles.Count == 0) { Alert(Lang.T("No hay perfiles para exportar.", "There are no profiles to export.")); return; }
            if (store.GameRunning()) { Alert(GameOpen("exportar", "exporting")); return; }
            try
            {
                // Anything the game left in its folder goes to its profile first, so the export is up to date.
                string msg = store.Recover();
                if (msg != null) status = msg;
            }
            catch (Exception ex) { Fail(Lang.T("No se pudieron guardar los datos del juego", "Could not save the game data"), ex); return; }
            xExport = true; xZip = null;
            xItems = store.Profiles.Select(p =>
            {
                var l = p.Latest;
                return new XItem { Key = p.Id, Name = p.Name, Sub = Describe(p.Saves.Count, l != null ? l.Title : null, l != null ? l.Date : DateTime.MinValue) };
            }).ToList();
            EnterTransfer();
        }

        void StartImportZip()
        {
            string path;
            using (var od = new OpenFileDialog
            {
                Title = Lang.T("Elegí la exportación a importar", "Choose the export to import"),
                Filter = Lang.T("Exportación del Saveloader (*.zip)|*.zip", "Saveloader export (*.zip)|*.zip"),
                InitialDirectory = XStartDir(), CheckFileExists = true
            })
            {
                if (od.ShowDialog(this) != DialogResult.OK) return;
                path = od.FileName;
            }
            xDir = Path.GetDirectoryName(path);
            List<ArchiveProfile> found;
            try { found = store.ReadArchive(path); }
            catch (Exception ex) { Fail(Lang.T("No se pudo leer el archivo", "Could not read the file"), ex); return; }
            if (found.Count == 0) { Alert(Lang.T("Ese archivo no tiene perfiles.", "That file has no profiles.")); return; }
            xExport = false; xZip = path;
            xItems = found.Select(a =>
            {
                string name = store.UniqueName(a.Name);
                string sub = Describe(a.Saves, a.Latest, a.Date);
                if (name != a.Name) sub = Lang.T("Ya existe: entra como ", "Already exists: added as ") + name + "  ·  " + sub;
                return new XItem { Key = a.Key, Name = a.Name, Sub = sub };
            }).ToList();
            EnterTransfer();
        }

        void EnterTransfer()
        {
            mode = Mode.Transfer;
            scrollY = 0;
            focusKey = "X:all";
        }

        void EndTransfer()
        {
            mode = Mode.Main;
            xItems = null; xZip = null;
            scrollY = 0;
            focusKey = "SET";
        }

        void RunTransfer()
        {
            var keys = xItems.Where(x => x.On).Select(x => x.Key).ToList();
            if (keys.Count == 0) return;
            if (xExport) DoExport(keys); else DoImport(keys);
        }

        void DoExport(List<string> keys)
        {
            var sel = keys.Select(k => store.Find(k)).Where(p => p != null).ToList();
            string what = sel.Count == 1 ? new string(sel[0].Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray())
                                         : Lang.T("perfiles", "profiles");
            string path;
            using (var sd = new SaveFileDialog
            {
                Title = Lang.T("Guardar exportación", "Save export"),
                Filter = "Zip (*.zip)|*.zip", DefaultExt = "zip", AddExtension = true, OverwritePrompt = true,
                FileName = "GTA V Saveloader - " + what + " " + DateTime.Now.ToString("yyyy-MM-dd") + ".zip",
                InitialDirectory = XStartDir()
            })
            {
                if (sd.ShowDialog(this) != DialogResult.OK) return;
                path = sd.FileName;
            }
            xDir = Path.GetDirectoryName(path);
            Cursor = Cursors.WaitCursor;
            try { store.ExportProfiles(sel, path); }
            catch (Exception ex) { Fail(Lang.T("No se pudo exportar", "Could not export"), ex); return; }
            finally { Cursor = Cursors.Default; }
            EndTransfer();
            status = (sel.Count == 1 ? Lang.T("Perfil " + sel[0].Name + " exportado a ", "Profile " + sel[0].Name + " exported to ")
                                     : Lang.T(sel.Count + " perfiles exportados a ", sel.Count + " profiles exported to ")) + Path.GetFileName(path);
        }

        void DoImport(List<string> keys)
        {
            List<Profile> added;
            Cursor = Cursors.WaitCursor;
            try { added = store.ImportArchive(xZip, keys); }
            catch (Exception ex) { Fail(Lang.T("No se pudo importar (no se cambió ningún perfil existente)", "Could not import (no existing profile was changed)"), ex); return; }
            finally { Cursor = Cursors.Default; }
            EndTransfer();
            if (added.Count > 0) focusKey = "P:" + added[0].Id;
            expanded = null; savesAll = false; settingsOpen = false;
            status = (added.Count == 1 ? Lang.T("Perfil importado: ", "Profile imported: ") : Lang.T("Perfiles importados: ", "Profiles imported: ")) +
                     string.Join(", ", added.Select(p => p.Name + " (" + SavesText(p.Saves.Count) + ")")) + ".";
        }

        // ---- dialogs ----

        void Fail(string what, Exception ex)
        {
            Log.W("ERROR " + what + ": " + ex);
            Alert(what + ".\n" + ex.Message, new[] { Lang.T("Aceptar", "OK") }, null);
        }

        void Alert(string msg) { Alert(msg, new[] { Lang.T("Aceptar", "OK") }, null); }

        void Alert(string msg, string[] buttons, Action<int> onResult, int focus = 0, Image title = null)
        {
            dlg = new Dialog
            {
                Title = title ?? Img("alert"), Message = msg, Buttons = buttons, Focus = focus,
                Cancel = buttons.Length - 1, OnResult = onResult
            };
            Invalidate();
        }

        void ShowInput(Image title, string prompt, string initial, Action<string> ok, Profile except, bool cancellable = true)
        {
            dlg = new Dialog
            {
                Title = title, Message = prompt, IsInput = true, Text = initial,
                Buttons = cancellable ? new[] { Lang.T("Aceptar", "OK"), Lang.T("Cancelar", "Cancel") } : new[] { Lang.T("Aceptar", "OK") },
                Cancel = cancellable ? 1 : -1
            };
            inputButtonFocus = false;
            var self = dlg;
            dlg.OnResult = i =>
            {
                if (i != 0) return;
                string name = self.Text.Trim();
                if (name.Length == 0) { ShowInput(title, Lang.T("El nombre no puede quedar vacío.\n", "The name cannot be empty.\n") + prompt, "", ok, except, cancellable); return; }
                if (store.NameTaken(name, except)) { ShowInput(title, Lang.T("Ya existe un perfil con ese nombre.\n", "There is already a profile with that name.\n") + prompt, name, ok, except, cancellable); return; }
                try { ok(name); } catch (Exception ex) { Fail(Lang.T("No se pudo guardar el perfil", "Could not save the profile"), ex); }
            };
            Invalidate();
        }

        void CloseDialog(int result)
        {
            var d = dlg;
            dlg = null;
            sfx.Select();
            if (d.OnResult != null) d.OnResult(result);
            Rebuild();
            Invalidate();
        }

        // ================= menu model =================

        void Rebuild()
        {
            var list = new List<Row>();
            string dateFmt = Lang.En ? "MM/dd/yy  HH:mm" : "dd/MM/yy  HH:mm";
            if (mode == Mode.Language)
            {
                list.Add(new Row { Kind = RK.Lang, Key = "L:en", Text = "English" });
                list.Add(new Row { Kind = RK.Lang, Key = "L:es", Text = "Español" });
            }
            else if (mode == Mode.Import && importRows != null)
            {
                for (int i = 0; i < importRows.Count; i++)
                {
                    var ir = importRows[i];
                    list.Add(new Row
                    {
                        Kind = RK.ImpRow, Key = "I:" + i, Imp = i, Text = ir.Label,
                        Sub = ir.Key == "FILES" ? Lang.T("Fotos y datos guardados", "Photos and saved data") : ir.Date.ToString(dateFmt),
                        Right = importNames[ir.Owner], RightColor = ir.Owner == 0 ? Yellow : Green
                    });
                }
                list.Add(new Row { Kind = RK.Sep, Key = "SEP" });
                list.Add(new Row { Kind = RK.ImpBtn, Key = "B:imp", Text = Lang.T("Importar", "Import") });
                list.Add(new Row { Kind = RK.ImpBtn, Key = "B:exit", Text = Lang.T("Salir", "Exit") });
            }
            else if (mode == Mode.Transfer && xItems != null)
            {
                int on = xItems.Count(x => x.On);
                list.Add(new Row { Kind = RK.Check, Key = "X:all", Text = Lang.T("Todos los perfiles", "All profiles"), Marked = on == xItems.Count });
                for (int i = 0; i < xItems.Count; i++)
                    list.Add(new Row { Kind = RK.Check, Key = "X:" + i, Imp = i, Text = xItems[i].Name, Sub = xItems[i].Sub, Marked = xItems[i].On });
                list.Add(new Row { Kind = RK.Sep, Key = "SEP" });
                string verb = xExport ? Lang.T("Exportar", "Export") : Lang.T("Importar", "Import");
                list.Add(new Row { Kind = RK.ImpBtn, Key = "B:xgo", Text = verb + " (" + on + ")", Enabled = on > 0 });
                list.Add(new Row { Kind = RK.ImpBtn, Key = "B:xno", Text = Lang.T("Cancelar", "Cancel") });
            }
            else if (store != null && (mode == Mode.Main || mode == Mode.Waiting))
            {
                if (expanded != null && store.Find(expanded) == null) { expanded = null; savesAll = false; }
                foreach (var p in store.Profiles)
                {
                    bool open = p.Id == expanded;
                    list.Add(new Row { Kind = RK.Profile, Key = "P:" + p.Id, Text = p.Name, P = p, Expanded = open });
                    if (!open) continue;
                    var load = p.ToLoad;
                    var saves = p.Sorted();
                    list.Add(new Row { Kind = RK.Opt, Key = "O:play", Text = Lang.T("Jugar", "Play"), P = p, Right = load != null ? load.Title : Lang.T("Partida nueva", "New game") });
                    string pickRight = saves.Count == 0 ? Lang.T("Sin partidas", "No saves")
                                     : saves.Count <= Preview ? saves.Count + (saves.Count == 1 ? Lang.T(" partida", " save") : Lang.T(" partidas", " saves"))
                                     : savesAll ? Lang.T("Ocultar", "Hide") : Lang.T("Ver todas (", "See all (") + saves.Count + ")";
                    list.Add(new Row { Kind = RK.Opt, Key = "O:pick", Text = Lang.T("Elegir partida", "Choose save"), P = p, Right = pickRight, Expanded = savesAll, Enabled = saves.Count > 0 });
                    foreach (var e in savesAll ? saves : saves.Take(Preview))
                        list.Add(new Row { Kind = RK.Save, Key = "S:" + e.Id, Text = e.Title, Sub = e.Date.ToString(dateFmt), P = p, Save = e, Marked = e == load });
                    list.Add(new Row { Kind = RK.Opt, Key = "O:edit", Text = Lang.T("Editar perfil", "Edit profile"), P = p });
                    list.Add(new Row { Kind = RK.Opt, Key = "O:del", Text = Lang.T("Borrar perfil", "Delete profile"), P = p });
                }
                list.Add(new Row { Kind = RK.Add, Key = "ADD", Text = Lang.T("Agregar perfil", "Add profile") });
            }
            if (store != null && (mode == Mode.Main || mode == Mode.Waiting))
            {
                list.Add(new Row { Kind = RK.Sep, Key = "SEP" });
                list.Add(new Row { Kind = RK.Settings, Key = "SET", Text = Lang.T("Ajustes", "Settings"), Expanded = settingsOpen });
                if (settingsOpen)
                {
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:lang", Text = Lang.T("Idioma", "Language"), Right = Lang.En ? "English" : "Español" });
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:snd", Text = Lang.T("Sonidos", "Sounds"), Right = cfg.Sound ? Lang.T("Sí", "On") : Lang.T("No", "Off") });
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:exe", Text = Lang.T("Iniciar con", "Start with"), Right = cfg.LaunchExe });
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:dir", Text = Lang.T("Carpeta del juego", "Game folder"), Right = Path.GetFileName(cfg.GameDir.TrimEnd('\\')) });
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:saves", Text = Lang.T("Carpeta de partidas", "Saves folder"), Right = Path.GetFileName(cfg.SavesDir.TrimEnd('\\')) });
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:export", Text = Lang.T("Exportar perfiles", "Export profiles"), Right = ".zip" });
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:import", Text = Lang.T("Importar perfiles", "Import profiles"), Right = ".zip" });
                    list.Add(new Row { Kind = RK.SetOpt, Key = "C:data", Text = Lang.T("Abrir carpeta de datos", "Open data folder") });
                }
            }

            float y = mode == Mode.Language ? ListTop + 40 : ListTop;
            foreach (var r in list)
            {
                r.H = r.Kind == RK.Sep ? 17 : r.Kind == RK.Save || r.Kind == RK.ImpRow || (r.Kind == RK.Check && r.Sub != null) ? 46 : r.Kind == RK.Opt || r.Kind == RK.SetOpt ? 36 : ItemH;
                r.Y = y;
                y += r.H + (r.Kind == RK.Sep ? 0 : Gap);
            }

            int old = FocusIndex();
            rows = list;
            if (FocusIndex() < 0)
            {
                // FocusRow line vanished: stay at the same height in the list.
                int i = Math.Max(0, Math.Min(old < 0 ? 0 : old, rows.Count - 1));
                while (i < rows.Count && !rows[i].Focusable) i++;
                if (i >= rows.Count) { i = rows.Count - 1; while (i > 0 && !rows[i].Focusable) i--; }
                focusKey = i >= 0 && i < rows.Count ? rows[i].Key : null;
            }
            ClampScroll();
        }

        int FocusIndex() { return focusKey == null ? -1 : rows.FindIndex(r => r.Key == focusKey); }
        Row FocusRow { get { int i = FocusIndex(); return i >= 0 ? rows[i] : null; } }

        float ContentBottom() { return rows.Count == 0 ? ListTop : rows[rows.Count - 1].Y + rows[rows.Count - 1].H; }

        void ClampScroll()
        {
            float max = Math.Max(0, ContentBottom() - ListBottom);
            scrollY = Math.Max(0, Math.Min(max, scrollY));
        }

        void EnsureVisible()
        {
            var r = FocusRow;
            if (r == null) return;
            // Keep the row under an open section in view too, when it fits.
            if (r.Y - scrollY < ListTop) scrollY = r.Y - ListTop;
            if (r.Y + r.H - scrollY > ListBottom) scrollY = r.Y + r.H - ListBottom;
            ClampScroll();
        }

        void ActivateRow(Row r)
        {
            if (r == null || !r.Enabled) return;
            sfx.Select();
            focusKey = r.Key;
            switch (r.Kind)
            {
                case RK.Profile: ToggleProfile(r.P); break;
                case RK.Opt:
                    if (r.Key == "O:play") Play(r.P);
                    else if (r.Key == "O:pick") { if (r.P.Saves.Count > Preview) savesAll = !savesAll; }
                    else if (r.Key == "O:edit") RenameProfile(r.P);
                    else if (r.Key == "O:del") DeleteProfile(r.P);
                    break;
                case RK.Save: ChooseSave(r.P, r.Save); break;
                case RK.Add: NewProfile(); break;
                case RK.Settings:
                    settingsOpen = !settingsOpen;
                    if (settingsOpen) { expanded = null; savesAll = false; }
                    break;
                case RK.SetOpt:
                    if (r.Key == "C:lang") ToggleLanguage();
                    else if (r.Key == "C:snd") ToggleSound();
                    else if (r.Key == "C:exe") ToggleLaunchExe();
                    else if (r.Key == "C:dir") ChangeGameDir();
                    else if (r.Key == "C:saves") ChangeSavesDir();
                    else if (r.Key == "C:export") StartExport();
                    else if (r.Key == "C:import") StartImportZip();
                    else if (r.Key == "C:data") OpenDataDir();
                    break;
                case RK.Check:
                    if (r.Imp < 0) { bool all = !r.Marked; foreach (var x in xItems) x.On = all; }
                    else xItems[r.Imp].On = !xItems[r.Imp].On;
                    break;
                case RK.ImpRow: importRows[r.Imp].Owner = (importRows[r.Imp].Owner + 1) % importNames.Count; break;
                case RK.ImpBtn:
                    if (r.Key == "B:imp") ConfirmImport();
                    else if (r.Key == "B:exit") Close();
                    else if (r.Key == "B:xgo") RunTransfer();
                    else if (r.Key == "B:xno") EndTransfer();
                    break;
                case RK.Lang: ChooseLanguage(r.Key == "L:en"); break;
            }
            Rebuild();
            EnsureVisible();
            Invalidate();
        }

        // Esc / B: close the innermost open section.
        void Back()
        {
            var r = FocusRow;
            if (r == null) return;
            bool moved = true;
            if (r.Kind == RK.Save && savesAll) { savesAll = false; focusKey = "O:pick"; }
            else if (r.Kind == RK.Opt && r.Key == "O:pick" && savesAll) savesAll = false;
            else if ((r.Kind == RK.Opt || r.Kind == RK.Save) && expanded != null) { focusKey = "P:" + expanded; expanded = null; savesAll = false; }
            else if (r.Kind == RK.Profile && r.Expanded) { expanded = null; savesAll = false; }
            else if (r.Kind == RK.SetOpt || (r.Kind == RK.Settings && settingsOpen)) { settingsOpen = false; focusKey = "SET"; }
            else moved = false;
            if (!moved) return;
            sfx.Move();
            Rebuild();
            EnsureVisible();
        }

        void MoveFocus(int dir)
        {
            int i = FocusIndex();
            int j = i;
            do { j += dir; } while (j >= 0 && j < rows.Count && !rows[j].Focusable);
            if (j < 0 || j >= rows.Count) return;
            focusKey = rows[j].Key;
            sfx.Move();
            EnsureVisible();
        }

        // LB / RB (or Q / E): open the previous / next profile.
        void JumpProfile(int dir)
        {
            if (mode != Mode.Main || store.Profiles.Count == 0) return;
            int n = store.Profiles.Count;
            int cur = store.Profiles.FindIndex(p => p.Id == expanded);
            if (cur < 0) { var f = FocusRow; cur = f != null && f.P != null ? store.Profiles.IndexOf(f.P) : (dir > 0 ? -1 : 0); }
            int next = ((cur + dir) % n + n) % n;
            var np = store.Profiles[next];
            expanded = np.Id; savesAll = false; settingsOpen = false;
            focusKey = "O:play";
            sfx.Move();
            Rebuild();
            EnsureVisible();
        }

        // ================= input =================

        void HandleKey(PadKey k)
        {
            if (mode == Mode.Waiting || (mode == Mode.Loading && dlg == null)) return;
            if (dlg != null)
            {
                switch (k)
                {
                    case PadKey.Left: case PadKey.Up:
                        if (dlg.Focus > 0) { dlg.Focus--; sfx.Move(); } break;
                    case PadKey.Right: case PadKey.Down:
                        if (dlg.Focus < dlg.Buttons.Length - 1) { dlg.Focus++; sfx.Move(); } break;
                    case PadKey.Accept: CloseDialog(dlg.IsInput && !inputButtonFocus ? 0 : dlg.Focus); break;
                    case PadKey.Back: if (dlg.Cancel >= 0) CloseDialog(dlg.Cancel); break;
                }
                Invalidate();
                return;
            }
            var r = FocusRow;
            switch (k)
            {
                case PadKey.Up: MoveFocus(-1); break;
                case PadKey.Down: MoveFocus(1); break;
                case PadKey.Accept: ActivateRow(r); break;
                case PadKey.Back:
                    if (mode == Mode.Transfer) { sfx.Move(); EndTransfer(); Rebuild(); EnsureVisible(); }
                    else Back();
                    break;
                case PadKey.Left: if (mode != Mode.Transfer) Back(); break;
                case PadKey.Right:
                    if (r != null && (r.Kind == RK.Profile || r.Kind == RK.Settings) && !r.Expanded) ActivateRow(r);
                    else if (r != null && r.Key == "O:pick" && !savesAll && r.P.Saves.Count > Preview) ActivateRow(r);
                    break;
                case PadKey.PrevTab: JumpProfile(-1); break;
                case PadKey.NextTab: JumpProfile(1); break;
            }
            Invalidate();
        }

        bool inputButtonFocus; // in an input dialog, Enter accepts unless a button was reached with the arrows

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            bool typing = dlg != null && dlg.IsInput;
            PadKey k = PadKey.None;
            switch (keyData)
            {
                case Keys.Up: k = PadKey.Up; break;
                case Keys.Down: k = PadKey.Down; break;
                case Keys.Left: k = PadKey.Left; break;
                case Keys.Right: k = PadKey.Right; break;
                case Keys.Enter: k = PadKey.Accept; break;
                case Keys.Escape: case Keys.Back | Keys.Alt: k = PadKey.Back; break;
                case Keys.Q: if (!typing) k = PadKey.PrevTab; break;
                case Keys.E: if (!typing) k = PadKey.NextTab; break;
                case Keys.F11: ToggleFullscreen(); return true;
            }
            if (typing && (k == PadKey.Left || k == PadKey.Right)) inputButtonFocus = true;
            if (k != PadKey.None) { HandleKey(k); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        FormWindowState stateBeforeFull = FormWindowState.Normal;

        void ToggleFullscreen()
        {
            if (FormBorderStyle != FormBorderStyle.None)
            {
                stateBeforeFull = WindowState;
                WindowState = FormWindowState.Normal;
                FormBorderStyle = FormBorderStyle.None;
                WindowState = FormWindowState.Maximized;
            }
            else
            {
                FormBorderStyle = FormBorderStyle.Sizable;
                WindowState = stateBeforeFull;
            }
            Invalidate();
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            if (dlg == null || !dlg.IsInput) return;
            if (e.KeyChar == '\b') { if (dlg.Text.Length > 0) dlg.Text = dlg.Text.Substring(0, dlg.Text.Length - 1); }
            else if (!char.IsControl(e.KeyChar) && dlg.Text.Length < 20) dlg.Text += e.KeyChar;
            inputButtonFocus = false; dlg.Focus = 0;
            e.Handled = true;
            Invalidate();
        }

        void OnFrame(object s, EventArgs e)
        {
            tick++;
#if UITEST
            if (false)   // a real gamepad in use (e.g. in the game) must not drive a test run
#else
            if (ContainsFocus || Form.ActiveForm == this)
#endif
            {
                PadKey k = pad.Poll();
                if (k != PadKey.None)
                {
                    if (dlg != null && dlg.IsInput && (k == PadKey.Left || k == PadKey.Right)) inputButtonFocus = true;
                    HandleKey(k);
                }
            }
            if (dlg != null && dlg.IsInput && tick % 30 == 0) Invalidate();
            if (mode == Mode.Waiting && Visible && tick % 20 == 0) Invalidate();
        }

        // ---- mouse (panel is centred in the client area) ----

        float OffX { get { return (float)Math.Floor((ClientSize.Width - PW * S) / 2); } }
        float OffY { get { return (float)Math.Floor((ClientSize.Height - PH * S) / 2); } }
        PointF L(Point p) { return new PointF((p.X - OffX) / S, (p.Y - OffY) / S); }

        bool RowVisible(Row r) { float y = r.Y - scrollY; return y >= ListTop - 0.5f && y + r.H <= ListBottom + 0.5f; }
        RectangleF RowRect(Row r) { return new RectangleF(X0, r.Y - scrollY, X1 - X0, r.H); }

        Row RowAt(PointF p)
        {
            foreach (var r in rows)
                if (r.Focusable && RowVisible(r) && RowRect(r).Contains(p)) return r;
            return null;
        }

        Point lastMouse = new Point(-1, -1);

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            // Windows re-sends the last position when the window changes; only real movement takes the focus.
            if (e.Location == lastMouse) return;
            lastMouse = e.Location;
            if (mode == Mode.Waiting || (mode == Mode.Loading && dlg == null)) return;
            var p = L(e.Location);
            if (dlg != null)
            {
                for (int i = 0; i < dlg.BtnRects.Length; i++)
                    if (dlg.BtnRects[i].Contains(p) && dlg.Focus != i) { dlg.Focus = i; inputButtonFocus = true; sfx.Move(); Invalidate(); }
                return;
            }
            var r = RowAt(p);
            if (r != null && r.Key != focusKey) { focusKey = r.Key; sfx.Move(); Invalidate(); }
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left || mode == Mode.Waiting || (mode == Mode.Loading && dlg == null)) return;
            var p = L(e.Location);
            if (dlg != null)
            {
                for (int i = 0; i < dlg.BtnRects.Length; i++)
                    if (dlg.BtnRects[i].Contains(p)) { CloseDialog(i); return; }
                return;
            }
            var r = RowAt(p);
            if (r != null) ActivateRow(r);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            if (dlg != null || mode == Mode.Waiting) return;
            scrollY -= Math.Sign(e.Delta) * 48;
            ClampScroll();
            Invalidate();
        }

        // ================= painting =================

        protected override void OnPaintBackground(PaintEventArgs e) { }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Color.Black);
            float ox = OffX, oy = OffY;
            GdiText.Origin = new PointF(ox, oy);
            g.TranslateTransform(ox, oy);
            g.ScaleTransform(S, S);
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;

            DrawHeader(g);
            if (mode != Mode.Loading) DrawRows(g);
            if (status.Length > 0)
                GdiText.Draw(g, S, status, fTiny, Muted, new RectangleF(X0 - 10, ListBottom + 8, X1 - X0 + 20, PH - ListBottom - 12), StringAlignment.Center, true);
            if (mode == Mode.Waiting) DrawWaiting(g);
            if (dlg != null) DrawDialog(g);
        }

        static void Fill(Graphics g, Color c, RectangleF r) { using (var b = new SolidBrush(c)) g.FillRectangle(b, r); }

        void Txt(Graphics g, string s, TF f, Color c, RectangleF r, StringAlignment h)
        {
            GdiText.Draw(g, S, s, f, c, r, h, false);
        }

        static void DrawImage(Graphics g, Image img, float x, float y, float h)
        {
            if (img == null) return;
            float w = img.Width * h / img.Height;
            g.DrawImage(img, new RectangleF(x, y, w, h));
        }

        void DrawHeader(Graphics g)
        {
            if (imgTitle != null)
            {
                float w = X1 - X0, h = w * imgTitle.Height / imgTitle.Width;
                g.DrawImage(imgTitle, new RectangleF(X0, 60, w, h));
            }
            Txt(g, "v" + Program.Version, fTiny, Muted, new RectangleF(X0, 124, X1 - X0, 18), StringAlignment.Center);
            if (mode == Mode.Transfer)
                Txt(g, xExport ? Lang.T("Exportar: elegí qué perfiles van al .zip", "Export: choose the profiles for the .zip")
                               : Lang.T("Importar: elegí qué perfiles agregar", "Import: choose the profiles to add"),
                    fTiny, Color.White, new RectangleF(X0, 148, X1 - X0, 20), StringAlignment.Center);
            if (mode == Mode.Import)
                Txt(g, Lang.T("Importación inicial: tocá cada partida para elegir su perfil", "First import: click each save to choose its profile"), fTiny, Color.White, new RectangleF(X0, 148, X1 - X0, 20), StringAlignment.Center);
            if (mode == Mode.Language && imgLanguage != null)
            {
                float h = 34, w = imgLanguage.Width * h / imgLanguage.Height;
                g.DrawImage(imgLanguage, new RectangleF((PW - w) / 2, ListTop - 4, w, h));
            }
        }

        void DrawRows(Graphics g)
        {
            bool live = dlg == null && mode != Mode.Waiting;
            foreach (var r in rows)
            {
                if (!RowVisible(r)) continue;
                var rc = RowRect(r);
                bool focus = live && r.Key == focusKey;
                switch (r.Kind)
                {
                    case RK.Sep:
                        Fill(g, Color.White, new RectangleF(X0, rc.Y + rc.Height / 2 - 0.5f, X1 - X0, 1f));
                        break;

                    case RK.Profile:
                    case RK.Settings:
                    case RK.ImpBtn:
                    case RK.Lang:
                    {
                        bool white = focus || r.Expanded;
                        Fill(g, white ? Color.White : PanelDark, rc);
                        if (r.Expanded) Fill(g, Green, new RectangleF(rc.X, rc.Y, 5, rc.Height));
                        Color tc = !r.Enabled ? Disabled : white ? Color.Black : Color.White;
                        Txt(g, r.Text, fItem, tc, new RectangleF(rc.X + 14, rc.Y, rc.Width - 28, rc.Height), StringAlignment.Near);
                        if (r.Kind == RK.Profile && !r.Expanded && r.P.Latest != null)
                            Txt(g, Percent(r.P.Latest.Title), fSmall, white ? Color.FromArgb(80, 80, 80) : Muted, new RectangleF(rc.X + 14, rc.Y, rc.Width - 28, rc.Height), StringAlignment.Far);
                        break;
                    }

                    case RK.Add:
                    {
                        Fill(g, focus ? Color.White : PanelDark, rc);
                        Color fg = focus ? Color.Black : Color.White;
                        // "+" drawn as two bars so it looks the same with any font.
                        float cx = rc.X + 21, cy = rc.Y + rc.Height / 2;
                        Fill(g, fg, new RectangleF(cx - 6, cy - 1, 12, 2));
                        Fill(g, fg, new RectangleF(cx - 1, cy - 6, 2, 12));
                        Txt(g, r.Text, fItem, fg, new RectangleF(rc.X + 38, rc.Y, rc.Width - 52, rc.Height), StringAlignment.Near);
                        break;
                    }

                    case RK.Check:
                    {
                        Fill(g, focus ? Color.White : PanelDark, rc);
                        Color fg = focus ? Color.Black : Color.White;
                        // Check box on the right: outline, filled green when selected.
                        float bs = 18, bx = rc.Right - 14 - bs, by = rc.Y + (rc.Height - bs) / 2;
                        using (var pen = new Pen(fg, 1.5f)) g.DrawRectangle(pen, bx, by, bs, bs);
                        if (r.Marked) Fill(g, Green, new RectangleF(bx + 4, by + 4, bs - 8, bs - 8));
                        float tw = rc.Width - 28 - bs - 10;
                        if (r.Sub == null)
                            Txt(g, r.Text, fItemBold, fg, new RectangleF(rc.X + 14, rc.Y, tw, rc.Height), StringAlignment.Near);
                        else
                        {
                            Txt(g, r.Text, fItem, fg, new RectangleF(rc.X + 14, rc.Y + 4, tw, 22), StringAlignment.Near);
                            Txt(g, r.Sub, fTiny, focus ? Color.FromArgb(80, 80, 80) : Muted, new RectangleF(rc.X + 14, rc.Y + 24, tw, 18), StringAlignment.Near);
                        }
                        break;
                    }

                    case RK.Opt:
                    case RK.SetOpt:
                    {
                        var ir = new RectangleF(rc.X + 16, rc.Y, rc.Width - 16, rc.Height);
                        Fill(g, focus ? Color.White : SubDark, ir);
                        Color fg = !r.Enabled ? Disabled : focus ? Color.Black : Color.White;
                        // The label keeps its full width (both languages); the value on the right takes what is left.
                        float lw = string.IsNullOrEmpty(r.Right) ? ir.Width - 24 : Math.Min(ir.Width - 24 - 70, GdiText.Width(g, S, r.Text, fItem) + 4);
                        Txt(g, r.Text, fItem, fg, new RectangleF(ir.X + 12, ir.Y, lw, ir.Height), StringAlignment.Near);
                        if (!string.IsNullOrEmpty(r.Right))
                            Txt(g, r.Right, fSmall, focus ? Color.FromArgb(70, 70, 70) : Muted, new RectangleF(ir.X + 12 + lw + 10, ir.Y, ir.Width - 24 - lw - 10, ir.Height), StringAlignment.Far);
                        break;
                    }

                    case RK.Save:
                    case RK.ImpRow:
                    {
                        float indent = r.Kind == RK.Save ? 32 : 0;
                        var ir = new RectangleF(rc.X + indent, rc.Y, rc.Width - indent, rc.Height);
                        Fill(g, focus ? Color.White : r.Kind == RK.Save ? SubDark : PanelDark, ir);
                        if (r.Marked) Fill(g, Green, new RectangleF(ir.X, ir.Y + 4, 4, ir.Height - 8));
                        Color fg = focus ? Color.Black : Color.White;
                        float rightW = r.Kind == RK.ImpRow ? 70 : 0;
                        Txt(g, r.Text, r.Marked ? fItemBold : fItem, fg, new RectangleF(ir.X + 12, ir.Y + 4, ir.Width - 24 - rightW, 22), StringAlignment.Near);
                        Txt(g, r.Sub, fTiny, focus ? Color.FromArgb(80, 80, 80) : Muted, new RectangleF(ir.X + 12, ir.Y + 24, ir.Width - 24 - rightW, 18), StringAlignment.Near);
                        if (r.Kind == RK.ImpRow)
                            Txt(g, r.Right, fItemBold, focus ? Color.Black : r.RightColor, new RectangleF(ir.X + 12, ir.Y, ir.Width - 24, ir.Height), StringAlignment.Far);
                        break;
                    }
                }
            }

            // Thin scroll bar when the list is longer than the panel.
            float content = ContentBottom() - ListTop, view = ListBottom - ListTop;
            if (content > view + 0.5f)
            {
                float tx = X1 + 10;
                Fill(g, Color.FromArgb(40, 40, 40), new RectangleF(tx, ListTop, 3, view));
                float th = Math.Max(24, view * view / content);
                float ty = ListTop + (view - th) * scrollY / (content - view);
                Fill(g, Color.FromArgb(170, 170, 170), new RectangleF(tx, ty, 3, th));
            }
        }

        // "Bienes dañados (73.6%)" -> "73.6%"
        static string Percent(string title)
        {
            var m = System.Text.RegularExpressions.Regex.Match(title ?? "", @"\(([\d\.,]+%)\)\s*$");
            return m.Success ? m.Groups[1].Value : "";
        }

        void DrawWaiting(Graphics g)
        {
            Fill(g, Color.FromArgb(230, 0, 0, 0), new RectangleF(0, 0, PW, PH));
            var owner = store != null ? store.Find(store.J.Dueno) : null;
            string msg;
            if (store != null && store.J.Jugando.Length > 0 && owner != null)
            {
                var load = owner.ToLoad;
                msg = Lang.T("Perfil ", "Profile ") + owner.Name + "\n" + (load != null ? load.Title : Lang.T("partida nueva", "new game")) +
                      Lang.T("\n\nCuando cierres el juego, todo se guarda solo en el perfil.", "\n\nWhen you close the game, everything is saved to the profile.");
            }
            else
                msg = Lang.T("GTA V está abierto. Cuando se cierre, sus datos se guardan en " + (owner != null ? "el perfil " + owner.Name : "una carpeta aparte") + ".",
                             "GTA V is running. When it closes, its data is saved to " + (owner != null ? "profile " + owner.Name : "a separate folder") + ".");
            msg += "\n" + new string('·', 1 + (tick / 20) % 3);
            DrawCentered(g, Img("playing"), msg, null, null);
        }

        void DrawDialog(Graphics g)
        {
            Fill(g, Color.FromArgb(235, 0, 0, 0), new RectangleF(0, 0, PW, PH));
            dlg.BtnRects = DrawCentered(g, dlg.Title, dlg.Message, dlg.Buttons, dlg);
        }

        RectangleF[] DrawCentered(Graphics g, Image title, string msg, string[] buttons, Dialog d)
        {
            float lx = 24, lineW = PW - 48, msgW = lineW - 24;
            float titleH = 0, titleW = 0;
            if (title != null) { titleH = Math.Min(46, lineW * title.Height / title.Width); titleW = title.Width * titleH / title.Height; }
            float mh = GdiText.Measure(g, S, msg, fItem, msgW);
            bool input = d != null && d.IsInput;
            float total = titleH + 16 + 14 + mh + 14 + (input ? 50 : 0) + (buttons != null ? 20 + ItemH : 0);
            float y = Math.Max(40, (PH - total) / 2 - 30);

            if (title != null) g.DrawImage(title, new RectangleF((PW - titleW) / 2, y, titleW, titleH));
            float top = y + titleH + 16;
            using (var pen = new Pen(Color.White, 1.5f)) g.DrawLine(pen, lx, top, lx + lineW, top);
            GdiText.Draw(g, S, msg, fItem, Color.White, new RectangleF(lx + 12, top + 14, msgW, mh + 4), StringAlignment.Center, true);
            float bottom = top + 14 + mh + 14;
            if (input)
            {
                var box = new RectangleF(PW / 2 - 150, bottom, 300, 36);
                Fill(g, Color.FromArgb(34, 34, 34), box);
                Txt(g, d.Text, fItem, Color.White, box, StringAlignment.Center);
                if ((tick / 30) % 2 == 0)
                {
                    float tw = GdiText.Width(g, S, d.Text, fItem);
                    Fill(g, Color.White, new RectangleF(box.X + box.Width / 2 + tw / 2 + 2, box.Y + 9, 1.5f, box.Height - 18));
                }
                bottom = box.Bottom + 14;
            }
            using (var pen = new Pen(Color.White, 1.5f)) g.DrawLine(pen, lx, bottom, lx + lineW, bottom);

            if (buttons == null) return new RectangleF[0];
            float bw = Math.Min(160, (lineW - (buttons.Length - 1) * Gap) / buttons.Length);
            float totalW = buttons.Length * bw + (buttons.Length - 1) * Gap;
            var rects = new RectangleF[buttons.Length];
            for (int i = 0; i < buttons.Length; i++)
            {
                var r = new RectangleF((PW - totalW) / 2 + i * (bw + Gap), bottom + 20, bw, ItemH);
                rects[i] = r;
                bool focus = d.Focus == i && (!d.IsInput || inputButtonFocus || i == 0);
                Fill(g, focus ? Color.White : PanelDark, r);
                Txt(g, buttons[i], fItem, focus ? Color.Black : Color.White, r, StringAlignment.Center);
            }
            return rects;
        }
    }
}
