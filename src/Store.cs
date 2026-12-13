using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;

namespace Saveloader
{
    class SaveEntry
    {
        public string Id, Title, SavPath, BakPath, MetaPath;
        public DateTime Date;
        public bool Auto;
        public int Slot = -1;
        string hash;
        public string Hash { get { if (hash == null) hash = Util.PairHash(SavPath, BakPath); return hash; } }
        public void Refresh()
        {
            hash = null;
            Title = Util.ReadTitle(SavPath);
            Date = File.GetLastWriteTime(SavPath);
        }
    }

    class Profile
    {
        public string Id, Name, Dir;
        public int Order;
        public string Chosen = "";
        public List<SaveEntry> Saves = new List<SaveEntry>();
        public string SavesDir { get { return Path.Combine(Dir, "saves"); } }
        public string FilesDir(string set) { return Path.Combine(Path.Combine(Dir, "files"), set); }
        public List<SaveEntry> Sorted() { return Saves.OrderByDescending(e => e.Date).ThenBy(e => e.Auto).ToList(); }
        public SaveEntry Latest { get { return Sorted().FirstOrDefault(); } }
        public SaveEntry ToLoad
        {
            get
            {
                var c = Saves.FirstOrDefault(e => e.Id == Chosen);
                return c ?? Latest;
            }
        }
    }

    class ManItem
    {
        public string Hash, Eid;
        public ManItem(string h, string e) { Hash = h; Eid = e ?? ""; }
    }

    // Write-ahead state: who owns the game folder right now and exactly what was put there.
    class Journal
    {
        public string Fase = "idle", Dueno = "", Jugando = "";
        public Dictionary<string, ManItem> Items = new Dictionary<string, ManItem>();

        public string Serialize()
        {
            var sb = new StringBuilder();
            sb.Append("fase=").Append(Fase).Append("\r\n");
            sb.Append("dueno=").Append(Dueno).Append("\r\n");
            sb.Append("jugando=").Append(Jugando).Append("\r\n");
            foreach (var kv in Items.OrderBy(k => k.Key))
                sb.Append("M\t").Append(kv.Key).Append('\t').Append(kv.Value.Hash).Append('\t').Append(kv.Value.Eid).Append("\r\n");
            return sb.ToString();
        }

        public static Journal Parse(string[] lines)
        {
            var j = new Journal();
            foreach (var l in lines)
            {
                if (l.StartsWith("M\t"))
                {
                    var p = l.Split('\t');
                    string key = p.Length >= 2 && p[1].StartsWith("F:rune:") ? "F:game:" + p[1].Substring(7) : p.Length >= 2 ? p[1] : ""; // 1.0/1.1 set name
                    if (p.Length >= 4) j.Items[key] = new ManItem(p[2], p[3]);
                }
                else if (l.StartsWith("fase=")) j.Fase = l.Substring(5);
                else if (l.StartsWith("dueno=")) j.Dueno = l.Substring(6);
                else if (l.StartsWith("jugando=")) j.Jugando = l.Substring(8);
            }
            return j;
        }
    }

    class ImportRow
    {
        public string Key, Label; // Key "S:NN" or "FILES"
        public DateTime Date;
        public int Owner;
    }

    class Store
    {
        public readonly Config Cfg;
        public List<Profile> Profiles = new List<Profile>();
        public Journal J;
        public bool FirstRun;
        public string BackupDir;

        static readonly Regex SaveRx = new Regex(@"^SGTA500(\d\d)$", RegexOptions.IgnoreCase);
        static readonly Regex PhotoRx = new Regex(@"^PGTA5\d+$", RegexOptions.IgnoreCase);
        static readonly string[] Sets = { "game", "p4" };

        string ProfilesDir { get { return Path.Combine(Cfg.DataDir, "profiles"); } }
        string JournalPath { get { return Path.Combine(Cfg.DataDir, "state.txt"); } }
        string P4Dir { get { return Path.Combine(Path.Combine(Cfg.GameDir, "scripts"), "Persistence4"); } }

        public Store(Config cfg) { Cfg = cfg; }

        public void Init()
        {
            Directory.CreateDirectory(Cfg.DataDir);
            Log.Init(Cfg.DataDir);
            Log.W("--- start v" + Program.Version + "  game=" + Cfg.GameDir + "  saves=" + Cfg.SavesDir);
            MigrateLegacy();
            LoadProfiles();
            if (File.Exists(JournalPath)) J = Journal.Parse(File.ReadAllLines(JournalPath));
            else if (Profiles.Count > 0)
            {
                // State file lost but profiles exist: nobody owns the folder; anything there gets kept aside, never deleted.
                J = new Journal();
                SaveJournal();
                Log.W("state.txt was missing; recreated with no owner");
            }
            else { J = new Journal(); FirstRun = true; }
        }

        public void SaveJournal() { Util.WriteAtomic(JournalPath, J.Serialize()); }

        // 1.0/1.1 used Spanish folder names. Each rename stands alone, so an interrupted run just continues next time.
        void MigrateLegacy()
        {
            string d = Cfg.DataDir;
            Ren(Path.Combine(d, "perfiles"), Path.Combine(d, "profiles"));
            Ren(Path.Combine(d, "estado.txt"), Path.Combine(d, "state.txt"));
            Ren(Path.Combine(d, "papelera"), Path.Combine(d, "trash"));
            Ren(Path.Combine(d, "sin_dueno"), Path.Combine(d, "unowned"));
            foreach (var b in Directory.GetDirectories(d, "backup_inicial_*"))
                Ren(b, Path.Combine(d, "initial_backup_" + Path.GetFileName(b).Substring("backup_inicial_".Length)));
            if (!Directory.Exists(ProfilesDir)) return;
            foreach (var p in Directory.GetDirectories(ProfilesDir))
            {
                Ren(Path.Combine(p, "perfil.txt"), Path.Combine(p, "profile.txt"));
                Ren(Path.Combine(p, "partidas"), Path.Combine(p, "saves"));
                Ren(Path.Combine(p, "historial"), Path.Combine(p, "history"));
                Ren(Path.Combine(p, "archivos", "rune"), Path.Combine(p, "archivos", "game"));
                Ren(Path.Combine(p, "archivos"), Path.Combine(p, "files"));
            }
        }

        static void Ren(string from, string to)
        {
            if (File.Exists(from) && !File.Exists(to)) { File.Move(from, to); Log.W("migrated " + from + " -> " + to); }
            else if (Directory.Exists(from) && !Directory.Exists(to)) { Directory.Move(from, to); Log.W("migrated " + from + " -> " + to); }
        }

        public Profile Find(string id) { return Profiles.FirstOrDefault(p => p.Id == id); }

        // ---------------- profiles ----------------

        void LoadProfiles()
        {
            Profiles.Clear();
            if (!Directory.Exists(ProfilesDir)) return;
            foreach (var dir in Directory.GetDirectories(ProfilesDir))
                Profiles.Add(LoadProfile(dir));
            Profiles = Profiles.OrderBy(p => p.Order).ThenBy(p => p.Name).ToList();
        }

        Profile LoadProfile(string dir)
        {
            var meta = Config.ReadIni(Path.Combine(dir, "profile.txt"));
            var p = new Profile { Id = Path.GetFileName(dir), Dir = dir };
            string v;
            p.Name = meta.TryGetValue("name", out v) || meta.TryGetValue("nombre", out v) ? v : p.Id;
            p.Order = meta.TryGetValue("order", out v) || meta.TryGetValue("orden", out v) ? ParseInt(v, 0) : 0;
            p.Chosen = meta.TryGetValue("chosen", out v) || meta.TryGetValue("elegida", out v) ? v : "";
            if (Directory.Exists(p.SavesDir))
                foreach (var sav in Directory.GetFiles(p.SavesDir, "*.sav"))
                    p.Saves.Add(LoadEntry(sav));
            return p;
        }

        static int ParseInt(string s, int def) { int v; return int.TryParse(s, out v) ? v : def; }

        SaveEntry LoadEntry(string sav)
        {
            var e = new SaveEntry { Id = Path.GetFileNameWithoutExtension(sav), SavPath = sav };
            e.BakPath = Path.ChangeExtension(sav, ".bak");
            e.MetaPath = Path.ChangeExtension(sav, ".txt");
            var m = Config.ReadIni(e.MetaPath);
            string v;
            if (m.TryGetValue("slot", out v)) e.Slot = ParseInt(v, -1);
            e.Auto = m.TryGetValue("auto", out v) && v == "1";
            e.Refresh();
            return e;
        }

        void WriteMeta(SaveEntry e)
        {
            Util.WriteAtomic(e.MetaPath, "slot=" + e.Slot + "\r\nauto=" + (e.Auto ? "1" : "0") + "\r\n");
        }

        public void SaveProfile(Profile p)
        {
            Util.WriteAtomic(Path.Combine(p.Dir, "profile.txt"),
                "name=" + p.Name + "\r\norder=" + p.Order + "\r\nchosen=" + p.Chosen + "\r\n");
        }

        public bool NameTaken(string name, Profile except)
        {
            return Profiles.Any(p => p != except && string.Equals(p.Name, name, StringComparison.CurrentCultureIgnoreCase));
        }

        // "Lucio" -> "Lucio (2)" when a profile already has that name.
        public string UniqueName(string name)
        {
            string n = name;
            for (int i = 2; NameTaken(n, null); i++) n = name + " (" + i + ")";
            return n;
        }

        string NewProfileId()
        {
            string id = "p" + DateTime.Now.ToString("yyyyMMddHHmmssfff");
            while (Directory.Exists(Path.Combine(ProfilesDir, id))) id += "x";
            return id;
        }

        public Profile CreateProfile(string name)
        {
            string id = NewProfileId();
            var p = new Profile { Id = id, Name = name, Dir = Path.Combine(ProfilesDir, id) };
            p.Order = Profiles.Count == 0 ? 0 : Profiles.Max(x => x.Order) + 1;
            Directory.CreateDirectory(p.SavesDir);
            SaveProfile(p);
            Profiles.Add(p);
            Log.W("profile created: " + name + " (" + id + ")");
            return p;
        }

        public void RenameProfile(Profile p, string name)
        {
            Log.W("profile renamed: " + p.Name + " -> " + name);
            p.Name = name;
            SaveProfile(p);
        }

        public string DeleteProfile(Profile p)
        {
            string safe = new string(p.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c).ToArray());
            string dst = Util.UniquePath(Path.Combine(Cfg.DataDir, "trash"), safe + "_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            Directory.Move(p.Dir, dst);
            Profiles.Remove(p);
            if (J.Dueno == p.Id) { J.Dueno = ""; SaveJournal(); }
            Log.W("profile deleted: " + p.Name + " -> " + dst);
            return dst;
        }

        public void SetChosen(Profile p, SaveEntry e)
        {
            p.Chosen = (e == null || e == p.Latest) ? "" : e.Id;
            SaveProfile(p);
        }

        // ---------------- game folder ----------------

        string SetDir(string set) { return set == "game" ? Cfg.SavesDir : P4Dir; }

        static bool SetMatch(string set, string name)
        {
            if (set == "game")
                return name.Equals("cfg.dat", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("pc_settings.bin", StringComparison.OrdinalIgnoreCase)
                    || PhotoRx.IsMatch(name);
            return name.EndsWith(".json", StringComparison.OrdinalIgnoreCase);
        }

        string SlotPath(int slot) { return Path.Combine(Cfg.SavesDir, "SGTA500" + slot.ToString("00")); }

        static int SlotOf(string key) { return int.Parse(key.Substring(2)); }

        public Dictionary<string, string> Snapshot()
        {
            var d = new Dictionary<string, string>();
            if (Directory.Exists(Cfg.SavesDir))
                foreach (var f in Directory.GetFiles(Cfg.SavesDir))
                {
                    var m = SaveRx.Match(Path.GetFileName(f));
                    if (m.Success) d["S:" + m.Groups[1].Value] = Util.PairHash(f, f + ".bak");
                }
            foreach (var set in Sets)
            {
                string dir = SetDir(set);
                if (!Directory.Exists(dir)) continue;
                foreach (var f in Directory.GetFiles(dir))
                    if (SetMatch(set, Path.GetFileName(f)))
                        d["F:" + set + ":" + Path.GetFileName(f)] = Util.Hash(f);
            }
            return d;
        }

        bool SameAsManifest(Dictionary<string, string> cur)
        {
            if (cur.Count != J.Items.Count) return false;
            foreach (var kv in cur)
            {
                ManItem mi;
                if (!J.Items.TryGetValue(kv.Key, out mi) || mi.Hash != kv.Value) return false;
            }
            return true;
        }

        public bool GameRunning() { return GameProcesses().Count > 0; }

        // Names of this game's processes that are running (an unreadable path counts, to stay on the safe side).
        public List<string> GameProcesses()
        {
            var found = new List<string>();
            string root = Cfg.GameDir.TrimEnd('\\') + "\\";
            foreach (var name in new[] { "GTA5", "PlayGTAV", "GTAVLauncher" })
                foreach (var proc in Process.GetProcessesByName(name))
                {
                    string path = Native.ProcessPath(proc.Id);
                    proc.Dispose();
                    if ((path == null || path.StartsWith(root, StringComparison.OrdinalIgnoreCase)) && !found.Contains(name)) found.Add(name);
                }
            return found;
        }

        // ---------------- collect: game folder -> owner profile ----------------

        SaveEntry FindEntry(Profile p, string eid)
        {
            return string.IsNullOrEmpty(eid) ? null : p.Saves.FirstOrDefault(e => e.Id == eid);
        }

        SaveEntry NewEntry(Profile p, int slot, string main)
        {
            string id = DateTime.Now.ToString("yyyyMMdd_HHmmss_fff") + "_" + slot.ToString("00");
            while (File.Exists(Path.Combine(p.SavesDir, id + ".sav"))) id += "x";
            var e = new SaveEntry { Id = id, SavPath = Path.Combine(p.SavesDir, id + ".sav") };
            e.BakPath = Path.ChangeExtension(e.SavPath, ".bak");
            e.MetaPath = Path.ChangeExtension(e.SavPath, ".txt");
            WriteEntry(e, slot, main);
            p.Saves.Add(e);
            return e;
        }

        void WriteEntry(SaveEntry e, int slot, string main)
        {
            Util.CopyWithTime(main, e.SavPath);
            if (File.Exists(main + ".bak")) Util.CopyWithTime(main + ".bak", e.BakPath);
            else if (File.Exists(e.BakPath)) File.Delete(e.BakPath);
            e.Slot = slot;
            e.Auto = slot == 15;
            WriteMeta(e);
            e.Refresh();
        }

        // Reuses an entry only if no slot claims it: that is a copy left by an interrupted collect.
        SaveEntry AdoptOrCreate(Profile p, string key, string hash, HashSet<string> claimed)
        {
            int slot = SlotOf(key);
            var same = p.Saves.FirstOrDefault(e => !claimed.Contains(e.Id) && e.Hash == hash);
            if (same != null)
            {
                if (same.Slot != slot) { same.Slot = slot; same.Auto = slot == 15; WriteMeta(same); }
                return same;
            }
            return NewEntry(p, slot, SlotPath(slot));
        }

        public string Collect(Profile owner)
        {
            var cur = Snapshot();
            var man = J.Items;
            var newMan = new Dictionary<string, ManItem>();
            var claimed = new HashSet<string>(man.Values.Select(m => m.Eid));
            string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
            string hist = owner != null
                ? Path.Combine(Path.Combine(owner.Dir, "history"), stamp)
                : Path.Combine(Path.Combine(Cfg.DataDir, "unowned"), stamp);
            int added = 0, updated = 0, removed = 0, files = 0;

            var keys = new SortedSet<string>(cur.Keys);
            keys.UnionWith(man.Keys);
            foreach (var key in keys)
            {
                string ch; cur.TryGetValue(key, out ch);
                ManItem mi; man.TryGetValue(key, out mi);
                bool isSave = key.StartsWith("S:");
                string set = null, name = null, gamePath;
                if (isSave) gamePath = SlotPath(SlotOf(key));
                else
                {
                    var parts = key.Split(new[] { ':' }, 3);
                    set = parts[1]; name = parts[2];
                    gamePath = Path.Combine(SetDir(set), name);
                }

                if (owner == null)
                {
                    // No owner: keep anything new or changed aside, untouched.
                    if (ch != null && (mi == null || mi.Hash != ch))
                    {
                        string dir = Path.Combine(hist, isSave ? "saves" : set);
                        Util.CopyToDir(gamePath, dir);
                        if (isSave) Util.CopyToDir(gamePath + ".bak", dir);
                        files++;
                    }
                    if (ch != null) newMan[key] = new ManItem(ch, "");
                    continue;
                }

                if (isSave)
                {
                    if (ch != null)
                    {
                        SaveEntry e = mi != null ? FindEntry(owner, mi.Eid) : null;
                        if (e != null && mi.Hash == ch) { newMan[key] = mi; continue; }
                        if (e != null)
                        {
                            string hd = Path.Combine(hist, "saves");
                            Util.CopyToDir(e.SavPath, hd); Util.CopyToDir(e.BakPath, hd); Util.CopyToDir(e.MetaPath, hd);
                            WriteEntry(e, SlotOf(key), gamePath);
                            updated++;
                        }
                        else { e = AdoptOrCreate(owner, key, ch, claimed); claimed.Add(e.Id); added++; }
                        newMan[key] = new ManItem(ch, e.Id);
                    }
                    else
                    {
                        SaveEntry e = FindEntry(owner, mi.Eid);
                        if (e != null)
                        {
                            string hd = Path.Combine(hist, "saves");
                            Util.MoveToDir(e.SavPath, hd); Util.MoveToDir(e.BakPath, hd); Util.MoveToDir(e.MetaPath, hd);
                            owner.Saves.Remove(e);
                            if (owner.Chosen == e.Id) { owner.Chosen = ""; SaveProfile(owner); }
                            removed++;
                        }
                    }
                }
                else
                {
                    string dst = Path.Combine(owner.FilesDir(set), name);
                    if (ch != null)
                    {
                        bool same = mi != null && mi.Hash == ch && File.Exists(dst);
                        if (!same)
                        {
                            if (File.Exists(dst)) Util.CopyToDir(dst, Path.Combine(hist, set));
                            Util.CopyWithTime(gamePath, dst);
                            files++;
                        }
                        newMan[key] = new ManItem(ch, "");
                    }
                    else if (File.Exists(dst)) { Util.MoveToDir(dst, Path.Combine(hist, set)); files++; }
                }
            }

            J.Items = newMan;
            SaveJournal();
            string who = owner != null ? owner.Name : Lang.T("(sin dueño)", "(no owner)");
            Log.W("collected -> " + (owner != null ? owner.Name : "(no owner)") + ": new=" + added + " updated=" + updated + " removed=" + removed + " files=" + files);
            if (owner == null && files > 0) return Lang.T("Había archivos sin perfil: se copiaron a ", "There were files with no profile: they were copied to ") + RelData(hist);
            if (added + updated + removed + files == 0) return Lang.T("Sin cambios en el perfil ", "No changes in profile ") + who + ".";
            var parts2 = new List<string>();
            if (added > 0) parts2.Add(added + (added == 1 ? Lang.T(" partida nueva", " new save") : Lang.T(" partidas nuevas", " new saves")));
            if (updated > 0) parts2.Add(updated + Lang.T(updated == 1 ? " actualizada" : " actualizadas", " updated"));
            if (removed > 0) parts2.Add(removed + Lang.T(removed == 1 ? " borrada" : " borradas", " removed"));
            if (files > 0) parts2.Add(files + (files == 1 ? Lang.T(" archivo de datos", " data file") : Lang.T(" archivos de datos", " data files")));
            return Lang.T("Guardado en el perfil ", "Saved to profile ") + who + ": " + string.Join(", ", parts2) + ".";
        }

        // "C:\...\data\unowned\x" -> "data\unowned\x", for short status lines.
        public string RelData(string path)
        {
            string root = Path.GetDirectoryName(Cfg.DataDir.TrimEnd('\\'));
            return root != null && path.StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase) ? path.Substring(root.Length + 1) : path;
        }

        // ---------------- deploy: profile -> game folder ----------------

        public List<KeyValuePair<int, SaveEntry>> AssignSlots(Profile p, out int hidden)
        {
            var load = p.ToLoad;
            var list = p.Sorted();
            if (load != null) list = list.Where(e => e.Date <= load.Date).ToList();
            var res = new List<KeyValuePair<int, SaveEntry>>();
            var used = new HashSet<int>();
            var auto = list.FirstOrDefault(e => e.Auto);
            if (auto != null) { res.Add(new KeyValuePair<int, SaveEntry>(15, auto)); used.Add(15); }
            var manual = list.Where(e => e != auto).Take(15).ToList();
            hidden = p.Saves.Count - res.Count - manual.Count;
            var later = new List<SaveEntry>();
            foreach (var e in manual)
            {
                if (e.Slot >= 0 && e.Slot <= 14 && !used.Contains(e.Slot)) { res.Add(new KeyValuePair<int, SaveEntry>(e.Slot, e)); used.Add(e.Slot); }
                else later.Add(e);
            }
            foreach (var e in later)
            {
                int s = 0; while (used.Contains(s)) s++;
                res.Add(new KeyValuePair<int, SaveEntry>(s, e)); used.Add(s);
            }
            return res;
        }

        void ClearManaged()
        {
            Directory.CreateDirectory(Cfg.SavesDir);
            foreach (var f in Directory.GetFiles(Cfg.SavesDir))
            {
                string n = Path.GetFileName(f);
                string baseName = n.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ? n.Substring(0, n.Length - 4) : n;
                if (SaveRx.IsMatch(baseName) || SetMatch("game", n) || n.EndsWith(Util.TmpSuffix))
                { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
            }
            if (Directory.Exists(P4Dir))
                foreach (var f in Directory.GetFiles(P4Dir))
                {
                    string n = Path.GetFileName(f);
                    if (SetMatch("p4", n) || n.EndsWith(Util.TmpSuffix)) { File.SetAttributes(f, FileAttributes.Normal); File.Delete(f); }
                }
        }

        public void Deploy(Profile p)
        {
            J.Fase = "deploying"; J.Dueno = p.Id; J.Jugando = ""; J.Items = new Dictionary<string, ManItem>();
            SaveJournal();
            ClearManaged();
            int hidden;
            var assign = AssignSlots(p, out hidden);
            var eidBySlot = new Dictionary<string, string>();
            foreach (var a in assign)
            {
                string dst = SlotPath(a.Key);
                Util.CopyWithTime(a.Value.SavPath, dst);
                if (File.Exists(a.Value.BakPath)) Util.CopyWithTime(a.Value.BakPath, dst + ".bak");
                eidBySlot["S:" + a.Key.ToString("00")] = a.Value.Id;
            }
            foreach (var set in Sets)
            {
                string src = p.FilesDir(set);
                if (!Directory.Exists(src)) continue;
                foreach (var f in Directory.GetFiles(src))
                    if (SetMatch(set, Path.GetFileName(f)))
                        Util.CopyWithTime(f, Path.Combine(SetDir(set), Path.GetFileName(f)));
            }
            var items = new Dictionary<string, ManItem>();
            foreach (var kv in Snapshot())
            {
                string eid; eidBySlot.TryGetValue(kv.Key, out eid);
                items[kv.Key] = new ManItem(kv.Value, eid);
            }
            J.Items = items; J.Fase = "idle";
            SaveJournal();
            var load = p.ToLoad;
            Log.W("deployed profile " + p.Name + ": " + assign.Count + " saves in the game, hidden=" + hidden +
                  ", load=" + (load != null ? load.Title : "(new)"));
        }

        // ---------------- sessions & recovery ----------------

        public string Recover()
        {
            if (J.Fase == "deploying")
            {
                var p = Find(J.Dueno);
                if (p != null) { Log.W("recovery: interrupted deploy, redoing it"); Deploy(p); return Lang.T("Se completó una preparación interrumpida del perfil ", "An interrupted switch to profile ") + p.Name + Lang.T(".", " was completed."); }
                J.Fase = "idle"; J.Dueno = ""; SaveJournal();
            }
            string msg = null;
            if (!SameAsManifest(Snapshot()))
            {
                var owner = Find(J.Dueno);
                Log.W("recovery: the saves changed outside the launcher");
                msg = Collect(owner);
                if (owner != null) msg = Lang.T("Cambios hechos fuera del lanzador. ", "Changes made outside the launcher. ") + msg;
            }
            if (J.Jugando.Length > 0) { J.Jugando = ""; SaveJournal(); }
            return msg;
        }

        public void PrepareSession(Profile p)
        {
            if (J.Fase != "deploying" && !SameAsManifest(Snapshot())) Collect(Find(J.Dueno));
            Deploy(p);
        }

        public void MarkPlaying(Profile p) { J.Jugando = p.Id; SaveJournal(); Log.W("game started with profile " + p.Name); }

        public string FinishSession()
        {
            if (J.Fase == "deploying") return Recover();
            var owner = Find(J.Dueno);
            string msg = Collect(owner);
            if (owner != null && owner.Chosen.Length > 0) { owner.Chosen = ""; SaveProfile(owner); }
            J.Jugando = ""; SaveJournal();
            if (owner != null) PruneHistory(owner, 40);
            return msg;
        }

        void PruneHistory(Profile p, int keep)
        {
            try
            {
                string h = Path.Combine(p.Dir, "history");
                if (!Directory.Exists(h)) return;
                var dirs = Directory.GetDirectories(h).OrderByDescending(d => d).Skip(keep);
                foreach (var d in dirs) Directory.Delete(d, true);
            }
            catch (Exception ex) { Log.W("could not prune history: " + ex.Message); }
        }

        // ---------------- first run ----------------

        public void BackupInitial()
        {
            if (Directory.GetDirectories(Cfg.DataDir, "initial_backup_*").Length > 0)
            {
                BackupDir = Directory.GetDirectories(Cfg.DataDir, "initial_backup_*")[0];
                return;
            }
            string dst = Path.Combine(Cfg.DataDir, "initial_backup_" + DateTime.Now.ToString("yyyyMMdd_HHmmss"));
            string tmp = dst + "_incomplete";
            if (Directory.Exists(tmp)) Directory.Delete(tmp, true);
            Util.CopyTree(Cfg.SavesDir, Path.Combine(tmp, "saves"));
            Util.CopyTree(P4Dir, Path.Combine(tmp, "Persistence4"));
            File.WriteAllText(Path.Combine(tmp, "README.txt"),
                "Full copy made before the first import. / Copia completa previa a la primera importación.\r\n" +
                "saves        <- " + Cfg.SavesDir + "\r\n" +
                (Directory.Exists(P4Dir) ? "Persistence4 <- " + P4Dir + "\r\n" : ""), Encoding.UTF8);
            Directory.Move(tmp, dst);
            BackupDir = dst;
            Log.W("initial backup: " + dst);
        }

        string ImportCfgPath { get { return Path.Combine(Cfg.ExeDir, "import.cfg"); } }

        // import.cfg (optional) splits the existing saves among several profiles on the first run.
        public bool HasImportCfg { get { return File.Exists(ImportCfgPath); } }

        public bool HasSavesToImport
        {
            get { return Directory.Exists(Cfg.SavesDir) && Directory.GetFiles(Cfg.SavesDir).Any(f => SaveRx.IsMatch(Path.GetFileName(f))); }
        }

        public List<ImportRow> BuildImportRows(string defaultName, out List<string> names, out int filesOwner)
        {
            var cfg = Config.ReadIni(ImportCfgPath);
            string v;
            string list = cfg.TryGetValue("profiles", out v) || cfg.TryGetValue("perfiles", out v) ? v : defaultName;
            names = list.Split(',').Select(s => s.Trim()).Where(s => s.Length > 0).Distinct().ToList();
            if (names.Count == 0) names.Add(defaultName);
            var nm = names;
            Func<string, int> idx = n => { int i = nm.FindIndex(x => x.Equals(n, StringComparison.CurrentCultureIgnoreCase)); return i < 0 ? 0 : i; };
            filesOwner = cfg.TryGetValue("files", out v) || cfg.TryGetValue("archivos", out v) ? idx(v) : 0;

            var rows = new List<ImportRow>();
            if (Directory.Exists(Cfg.SavesDir))
                foreach (var f in Directory.GetFiles(Cfg.SavesDir))
                {
                    string n = Path.GetFileName(f);
                    var m = SaveRx.Match(n);
                    if (!m.Success) continue;
                    rows.Add(new ImportRow
                    {
                        Key = "S:" + m.Groups[1].Value,
                        Label = Util.ReadTitle(f),
                        Date = File.GetLastWriteTime(f),
                        Owner = cfg.TryGetValue(n, out v) ? idx(v) : 0
                    });
                }
            rows = rows.OrderByDescending(r => r.Date).ToList();
            rows.Add(new ImportRow { Key = "FILES", Label = Directory.Exists(P4Dir) ? Lang.T("Fotos de Snapmatic y autos de Persistence4", "Snapmatic photos and Persistence4 cars") : Lang.T("Fotos de Snapmatic", "Snapmatic photos"), Owner = filesOwner });
            return rows;
        }

        public Profile Import(List<ImportRow> rows, List<string> names)
        {
            var profs = names.Select(n => CreateProfile(n)).ToList();
            foreach (var r in rows.Where(r => r.Key != "FILES"))
            {
                int slot = SlotOf(r.Key);
                var e = NewEntry(profs[r.Owner], slot, SlotPath(slot));
                Log.W("imported " + r.Key + " \"" + e.Title + "\" -> " + profs[r.Owner].Name);
            }
            var filesOwner = profs[rows.First(r => r.Key == "FILES").Owner];
            if (Directory.Exists(Cfg.SavesDir))
                foreach (var f in Directory.GetFiles(Cfg.SavesDir))
                {
                    string n = Path.GetFileName(f);
                    if (!SetMatch("game", n)) continue;
                    bool settings = !PhotoRx.IsMatch(n); // cfg.dat / pc_settings.bin go to everyone
                    foreach (var p in profs)
                        if (settings || p == filesOwner) Util.CopyWithTime(f, Path.Combine(p.FilesDir("game"), n));
                }
            if (Directory.Exists(P4Dir))
                foreach (var f in Directory.GetFiles(P4Dir))
                    if (SetMatch("p4", Path.GetFileName(f)))
                        Util.CopyWithTime(f, Path.Combine(filesOwner.FilesDir("p4"), Path.GetFileName(f)));
            FirstRun = false;
            Deploy(filesOwner);
            Log.W("import finished; game folder -> " + filesOwner.Name);
            return filesOwner;
        }

        // ---------------- export / import of profiles (.zip) ----------------
        // Layout: saveloader-export.txt (manifest with exact file times) + profiles/<id>/{profile.txt, saves/*, files/game/*, files/p4/*}.
        // History is left out: it only holds older copies.

        public const string ManifestName = "saveloader-export.txt";
        static readonly Regex EntryRx = new Regex(@"^profiles/([A-Za-z0-9_]+)/(profile\.txt|saves/[A-Za-z0-9_]+\.(?:sav|bak|txt)|files/(game|p4)/([^/\\:*?""<>|]+))$", RegexOptions.IgnoreCase);

        public void ExportProfiles(List<Profile> list, string zipPath)
        {
            string tmp = zipPath + Util.TmpSuffix;
            if (File.Exists(tmp)) File.Delete(tmp);
            var man = new StringBuilder();
            man.Append("saveloader-export=1\r\nversion=").Append(Program.Version)
               .Append("\r\ndate=").Append(DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss")).Append("\r\nprofiles=").Append(list.Count).Append("\r\n");
            try
            {
                using (var fs = new FileStream(tmp, FileMode.CreateNew))
                using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
                {
                    foreach (var p in list)
                    {
                        string root = "profiles/" + p.Id + "/";
                        AddEntry(zip, Path.Combine(p.Dir, "profile.txt"), root + "profile.txt", man);
                        if (Directory.Exists(p.SavesDir))
                            foreach (var f in Directory.GetFiles(p.SavesDir))
                            {
                                string ext = Path.GetExtension(f).ToLowerInvariant();
                                if (ext == ".sav" || ext == ".bak" || ext == ".txt") AddEntry(zip, f, root + "saves/" + Path.GetFileName(f), man);
                            }
                        foreach (var set in Sets)
                        {
                            string dir = p.FilesDir(set);
                            if (!Directory.Exists(dir)) continue;
                            foreach (var f in Directory.GetFiles(dir))
                                if (SetMatch(set, Path.GetFileName(f))) AddEntry(zip, f, root + "files/" + set + "/" + Path.GetFileName(f), man);
                        }
                    }
                    var me = zip.CreateEntry(ManifestName);
                    using (var w = new StreamWriter(me.Open(), new UTF8Encoding(false))) w.Write(man.ToString());
                }
                if (File.Exists(zipPath)) { File.SetAttributes(zipPath, FileAttributes.Normal); File.Delete(zipPath); }
                File.Move(tmp, zipPath);
            }
            catch { try { File.Delete(tmp); } catch { } throw; }
            Log.W("exported " + list.Count + " profile(s) -> " + zipPath + ": " + string.Join(", ", list.Select(p => p.Name)));
        }

        static void AddEntry(ZipArchive zip, string src, string name, StringBuilder man)
        {
            if (!File.Exists(src)) return;
            var e = zip.CreateEntry(name, CompressionLevel.Optimal);
            DateTime t = File.GetLastWriteTime(src);
            if (t.Year >= 1980 && t.Year <= 2107) e.LastWriteTime = t;
            using (var o = e.Open())
            using (var f = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite)) f.CopyTo(o);
            man.Append("T\t").Append(name).Append('\t').Append(File.GetLastWriteTimeUtc(src).Ticks).Append("\r\n");
        }

        static ZipArchive OpenArchive(string zipPath, out Dictionary<string, DateTime> times)
        {
            var zip = new ZipArchive(new FileStream(zipPath, FileMode.Open, FileAccess.Read, FileShare.Read), ZipArchiveMode.Read);
            var me = zip.GetEntry(ManifestName);
            if (me == null)
            {
                zip.Dispose();
                throw new InvalidDataException(Lang.T("El archivo no es una exportación del GTA V Saveloader.", "The file is not a GTA V Saveloader export."));
            }
            times = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
            using (var r = new StreamReader(me.Open(), Encoding.UTF8))
            {
                string l;
                while ((l = r.ReadLine()) != null)
                {
                    var p = l.Split('\t');
                    long ticks;
                    if (p.Length == 3 && p[0] == "T" && long.TryParse(p[2], out ticks)) times[p[1]] = new DateTime(ticks, DateTimeKind.Utc);
                }
            }
            return zip;
        }

        static string EntryName(ZipArchiveEntry e) { return e.FullName.Replace('\\', '/'); }

        static DateTime EntryTimeUtc(ZipArchiveEntry e, Dictionary<string, DateTime> times)
        {
            DateTime t;
            return times.TryGetValue(EntryName(e), out t) ? t : e.LastWriteTime.UtcDateTime;
        }

        // What an export holds, without touching anything.
        public List<ArchiveProfile> ReadArchive(string zipPath)
        {
            Dictionary<string, DateTime> times;
            var res = new Dictionary<string, ArchiveProfile>();
            using (var zip = OpenArchive(zipPath, out times))
            {
                foreach (var e in zip.Entries)
                {
                    var m = EntryRx.Match(EntryName(e));
                    if (!m.Success) continue;
                    string key = m.Groups[1].Value, rest = m.Groups[2].Value;
                    ArchiveProfile ap;
                    if (!res.TryGetValue(key, out ap)) res[key] = ap = new ArchiveProfile { Key = key, Name = key };
                    if (rest.Equals("profile.txt", StringComparison.OrdinalIgnoreCase))
                    {
                        ap.HasMeta = true;
                        var meta = Config.ParseIni(ReadLines(e));
                        string v;
                        if (meta.TryGetValue("name", out v) || meta.TryGetValue("nombre", out v)) ap.Name = v;
                        if (meta.TryGetValue("order", out v) || meta.TryGetValue("orden", out v)) ap.Order = ParseInt(v, 0);
                    }
                    else if (rest.EndsWith(".sav", StringComparison.OrdinalIgnoreCase))
                    {
                        ap.Saves++;
                        DateTime t = EntryTimeUtc(e, times).ToLocalTime();
                        if (ap.Latest == null || t > ap.Date)
                        {
                            ap.Date = t;
                            using (var s = e.Open()) ap.Latest = Util.ReadTitle(s);
                        }
                    }
                }
            }
            return res.Values.Where(a => a.HasMeta).OrderBy(a => a.Order).ThenBy(a => a.Name).ToList();
        }

        static List<string> ReadLines(ZipArchiveEntry e)
        {
            var lines = new List<string>();
            using (var r = new StreamReader(e.Open(), Encoding.UTF8))
            {
                string l;
                while ((l = r.ReadLine()) != null) lines.Add(l);
            }
            return lines;
        }

        // Adds the chosen profiles of an export as new profiles: existing ones are never overwritten.
        public List<Profile> ImportArchive(string zipPath, List<string> keys)
        {
            var added = new List<Profile>();
            var archive = ReadArchive(zipPath).Where(a => keys.Contains(a.Key)).ToList();
            string work = Path.Combine(Cfg.DataDir, "import_tmp");
            if (Directory.Exists(work)) Directory.Delete(work, true);
            Dictionary<string, DateTime> times;
            using (var zip = OpenArchive(zipPath, out times))
            {
                foreach (var ap in archive)
                {
                    string id = NewProfileId();
                    string dir = Path.Combine(work, id);
                    string rootFull = Path.GetFullPath(dir) + "\\";
                    string prefix = "profiles/" + ap.Key + "/";
                    foreach (var e in zip.Entries)
                    {
                        string n = EntryName(e);
                        var m = EntryRx.Match(n);
                        if (!m.Success || m.Groups[1].Value != ap.Key) continue;
                        if (m.Groups[3].Success && !SetMatch(m.Groups[3].Value.ToLowerInvariant(), m.Groups[4].Value)) continue;
                        string dst = Path.GetFullPath(Path.Combine(dir, n.Substring(prefix.Length).Replace('/', '\\')));
                        if (!dst.StartsWith(rootFull, StringComparison.OrdinalIgnoreCase)) continue; // never write outside the profile
                        Directory.CreateDirectory(Path.GetDirectoryName(dst));
                        using (var i = e.Open())
                        using (var o = new FileStream(dst, FileMode.Create)) i.CopyTo(o);
                        File.SetLastWriteTimeUtc(dst, EntryTimeUtc(e, times));
                    }
                    string name = UniqueName(ap.Name);
                    int order = Profiles.Count == 0 ? 0 : Profiles.Max(x => x.Order) + 1;
                    Util.WriteAtomic(Path.Combine(dir, "profile.txt"), "name=" + name + "\r\norder=" + order + "\r\nchosen=\r\n");
                    Directory.CreateDirectory(Path.Combine(dir, "saves"));
                    string final = Path.Combine(ProfilesDir, id);
                    Directory.CreateDirectory(ProfilesDir);
                    Directory.Move(dir, final);
                    var p = LoadProfile(final);
                    Profiles.Add(p);
                    added.Add(p);
                    Log.W("imported profile " + ap.Name + " as " + name + " (" + id + ", " + p.Saves.Count + " saves) from " + zipPath);
                }
            }
            try { Directory.Delete(work, true); } catch { }
            return added;
        }
    }

    class ArchiveProfile
    {
        public string Key, Name, Latest;
        public int Saves, Order;
        public DateTime Date;
        public bool HasMeta;
    }
}
