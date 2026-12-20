using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace Wiios
{
    // Bantuan Settings untuk preset: membaca nilai lewat aturan yang sama dengan Settings.Load (tanpa menyalin aturannya).
    internal static partial class Settings
    {
        static string iniOverride;   // dipakai IniPath selama LoadUiFrom saja

        internal static string IniFile { get { return Path.Combine(Dir, "settings.ini"); } }
        internal static string PinsFile { get { return PinsPath; } }

        internal static bool IsUiKey(string k) { return k != null && Array.IndexOf(uiKeys, k.Trim().ToLowerInvariant()) >= 0; }

        // Nilai kunci tampilan yang sedang di memori, sudah dinormalkan (nama kunci seperti di settings.ini).
        internal static List<KeyValuePair<string, string>> UiValues()
        {
            List<KeyValuePair<string, string>> list = new List<KeyValuePair<string, string>>();
            foreach (string line in AllLines())
            {
                int i = line.IndexOf('=');
                if (i <= 0) continue;
                string k = line.Substring(0, i);
                if (Array.IndexOf(uiKeys, k.ToLowerInvariant()) >= 0) list.Add(new KeyValuePair<string, string>(k, line.Substring(i + 1)));
            }
            return list;
        }

        // Baca berkas ini dengan Load() yang biasa (kunci tak dikenal diabaikan, nilai divalidasi dan dibatasi).
        // Hanya mengubah nilai di memori; settings.ini tidak disentuh.
        internal static void LoadUiFrom(string path)
        {
            bool lf = LoadFailed;
            iniOverride = path;
            try { Load(); }
            finally { iniOverride = null; LoadFailed = lf; }
        }

        internal static void MarkAllUi() { foreach (string k in uiKeys) dirtyUi.Add(k); }
    }

    // Ekspor/impor preset (Pengaturan > Cadangan). Berkas .wiios = teks UTF-8:
    //   # wiios preset 1
    //   [settings]   kunci tampilan saja (bukan status mesin seperti origAutohide/taskbarHidden/origMinAnimate)
    //   [pins]       daftar Dock: path, aumid:ID, atau folder:Nama, lalu TAB dan nama opsional
    // Berkas preset adalah input tak tepercaya: ukuran dibatasi, kunci tak dikenal diabaikan, nilai divalidasi oleh
    // Settings.Load, dan pin yang tidak menunjuk ke berkas/app/folder yang ada di PC ini dibuang. Tidak ada yang dijalankan.
    // Pin berkas: hanya folder, .exe, .lnk; bukan dari Unduhan/%TEMP%/cache internet; nama tampilan yang berbeda dari
    // nama berkasnya dibuang (tidak bisa menyamar).
    internal static class Preset
    {
        const string Header = "# wiios preset 1";
        const long MaxBytes = 256 * 1024;
        const int MaxPins = 300, MaxNameLen = 80, MaxValueLen = 64;

        // Daftar izin: dari preset hanya folder, .exe, dan .lnk yang diterima sebagai pin berkas (plus folder:Nama dan
        // aumid:ID). Semua jenis lain (.msi, .cpl, .msc, .jar, .chm, skrip, .settingcontent-ms, .appref-ms, ...) dibuang.
        static readonly string[] allowedExt = { ".exe", ".lnk" };
        const int MaxChecks = MaxPins;   // batas pemeriksaan ke disk/Shell (COM) per impor

        static string Profile { get { return Environment.GetFolderPath(Environment.SpecialFolder.UserProfile).TrimEnd('\\'); } }
        const string ProfileToken = "%USERPROFILE%\\";

        // ---------- ekspor ----------

        public static string Export(IWin32Window owner)
        {
            string path;
            using (SaveFileDialog d = new SaveFileDialog())
            {
                d.Title = "Ekspor preset wiios";
                d.Filter = "Preset wiios (*.wiios)|*.wiios";
                d.FileName = "wiios-preset.wiios";
                d.DefaultExt = "wiios";
                d.AddExtension = true;
                d.OverwritePrompt = true;
                if (d.ShowDialog(owner) != DialogResult.OK) return null;
                path = d.FileName;
            }
            try
            {
                List<string> lines = new List<string>();
                lines.Add(Header);
                lines.Add("# Dibuat wiios " + AppVersion.Text + ", " + DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                lines.Add("[settings]");
                int ns = 0;
                foreach (KeyValuePair<string, string> kv in Settings.UiValues()) { lines.Add(kv.Key + "=" + kv.Value); ns++; }
                lines.Add("[pins]");
                lines.Add("# <path, aumid:ID, atau folder:Nama><TAB><nama opsional>. Isi folder tidak ikut (tetap di PC asal).");
                int np = 0, skipped = 0;
                List<PinSpec> cur = ReadCurrentPins();
                if (cur != null)
                    foreach (PinSpec p in cur)
                    {
                        string l = ExportLaunch(p.Launch);
                        if (l == null) { skipped++; continue; }
                        string name = CleanName(p.Name);
                        lines.Add(name == null ? l : l + "\t" + name);
                        np++;
                    }
                File.WriteAllLines(path, lines.ToArray(), new UTF8Encoding(false));
                return "Preset disimpan: " + ns + " pengaturan, " + np + " item Dock" + (skipped > 0 ? " (" + skipped + " dilewati)" : "");
            }
            catch (Exception ex) { return "Gagal mengekspor: " + ex.Message; }
        }

        // Pin dalam bentuk yang masih berarti di PC lain. null = tidak bisa dibawa.
        static string ExportLaunch(string launch)
        {
            if (string.IsNullOrEmpty(launch)) return null;
            if (Folders.IsFolder(launch)) return launch;                         // nama saja; isinya tetap lokal
            if (launch.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
            {
                string id = launch.Substring(6);
                return SafeAumid(id) ? "aumid:" + id : null;
            }
            if (!LocalPath(launch)) return null;
            if (Folders.IsUnder(launch, Settings.Dir))
            {
                // Shortcut salinan wiios (pins\, folders\): bawa tujuannya, bukan berkas .lnk lokalnya.
                if (!Links.IsLink(launch) || !File.Exists(launch)) return null;
                LinkInfo li = Links.Get(launch);
                if (li.Aumid != null && li.Aumid.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
                    return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
                if (li.Target != null && string.IsNullOrEmpty(li.Args) && LocalPath(li.Target) && File.Exists(li.Target) && !Folders.IsUnder(li.Target, Settings.Dir))
                    return Portable(li.Target);
                if (li.Aumid != null && SafeAumid(li.Aumid)) return "aumid:" + li.Aumid;
                return null;
            }
            return Portable(launch);
        }

        static string Portable(string path)
        {
            string prof = Profile;
            if (prof.Length > 3 && path.StartsWith(prof + "\\", StringComparison.OrdinalIgnoreCase))
                return ProfileToken + path.Substring(prof.Length + 1);
            return path;
        }

        // Baca pins.txt apa adanya (tanpa impor taskbar atau pin bawaan seperti Settings.LoadPins).
        static List<PinSpec> ReadCurrentPins()
        {
            string src = Settings.PinsFile;
            try
            {
                if ((!File.Exists(src) || new FileInfo(src).Length == 0) && File.Exists(src + ".bak")) src = src + ".bak";
                if (!File.Exists(src)) return null;
                List<PinSpec> list = new List<PinSpec>();
                foreach (string raw in File.ReadAllLines(src))
                {
                    string line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#")) continue;
                    string[] parts = line.Split('\t');
                    PinSpec p = new PinSpec();
                    p.Launch = parts[0].Trim().Trim('"');
                    if (p.Launch.Length == 0) continue;
                    p.Name = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : null;
                    list.Add(p);
                }
                return list;
            }
            catch { return null; }
        }

        // ---------- impor ----------

        public static string Import(IWin32Window owner)
        {
            string path;
            using (OpenFileDialog d = new OpenFileDialog())
            {
                d.Title = "Impor preset wiios";
                d.Filter = "Preset wiios (*.wiios)|*.wiios|Semua file (*.*)|*.*";
                d.CheckFileExists = true;
                d.Multiselect = false;
                if (d.ShowDialog(owner) != DialogResult.OK) return null;
                path = d.FileName;
            }

            string[] lines;
            try
            {
                if (new FileInfo(path).Length > MaxBytes) return Fail(owner, "File terlalu besar untuk preset wiios (maks 256 KB).");
                lines = File.ReadAllLines(path, Encoding.UTF8);
            }
            catch (Exception ex) { return Fail(owner, "File tidak bisa dibaca: " + ex.Message); }

            // ---- urai ----
            int first = 0;
            while (first < lines.Length && lines[first].Trim().TrimStart('\uFEFF').Length == 0) first++;
            if (first >= lines.Length || !string.Equals(lines[first].Trim().TrimStart('\uFEFF').Trim(), Header, StringComparison.OrdinalIgnoreCase))
                return Fail(owner, "Ini bukan file preset wiios (atau versinya tidak dikenal).");

            Dictionary<string, string> sets = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            List<PinSpec> pins = new List<PinSpec>();
            bool hasPins = false;
            int dropped = 0, checks = 0;
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            string section = null;
            for (int n = first + 1; n < lines.Length; n++)
            {
                string t = lines[n].Trim();
                if (t.Length == 0) continue;
                if (t.StartsWith("[") && t.EndsWith("]")) { section = t.Substring(1, t.Length - 2).Trim().ToLowerInvariant(); if (section == "pins") hasPins = true; continue; }
                if (t.StartsWith("#") || t.StartsWith(";")) continue;
                if (section == "settings")
                {
                    int i = t.IndexOf('=');
                    if (i <= 0) continue;
                    string k = t.Substring(0, i).Trim(), v = t.Substring(i + 1).Trim();
                    if (!Settings.IsUiKey(k) || v.Length > MaxValueLen || HasControl(v)) continue;   // kunci tak dikenal / status mesin: abaikan
                    sets[k.ToLowerInvariant()] = v;
                }
                else if (section == "pins")
                {
                    if (pins.Count >= MaxPins) { dropped++; continue; }
                    string[] parts = t.Split('\t');
                    string key = Normalize(parts[0].Trim().Trim('"'));
                    if (key == null) { dropped++; continue; }
                    if (!seen.Add(key)) continue;                          // duplikat: dilewati sebelum cek disk/COM
                    if (++checks > MaxChecks) { dropped++; continue; }     // preset yang membanjiri cek: sisanya dibuang
                    string launch = ImportLaunch(key);
                    if (launch == null) { dropped++; continue; }
                    PinSpec p = new PinSpec();
                    p.Launch = launch;
                    p.Name = parts.Length > 1 ? ImportName(launch, parts[1]) : null;
                    pins.Add(p);
                }
            }

            // ---- hitung perubahan: nilai divalidasi oleh Settings.Load lewat berkas sementara ----
            List<KeyValuePair<string, string>> before = Settings.UiValues();
            int changed = 0;
            try
            {
                ApplyValues(sets);
                List<KeyValuePair<string, string>> after = Settings.UiValues();
                for (int i = 0; i < after.Count && i < before.Count; i++) if (after[i].Value != before[i].Value) changed++;
            }
            catch (Exception ex) { RestoreValues(before); return Fail(owner, "Preset tidak bisa dibaca: " + ex.Message); }

            List<PinSpec> curPins = ReadCurrentPins() ?? new List<PinSpec>();
            bool pinsChange = hasPins && pins.Count > 0 && !SamePins(pins, curPins);
            if (changed == 0 && !pinsChange)
            {
                RestoreValues(before);
                string same = "Preset ini sama dengan pengaturanmu sekarang. Tidak ada yang diubah.";
                if (hasPins && pins.Count == 0 && dropped > 0) same += "\n\nSemua " + dropped + " item Dock di preset tidak ada di PC ini, jadi Dock tidak diubah.";
                MessageBox.Show(owner, same, "Impor preset", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return "Tidak ada yang berubah";
            }

            StringBuilder q = new StringBuilder();
            q.Append("Impor preset \"").Append(Path.GetFileName(path)).Append("\"?\n\n");
            q.Append("• ").Append(changed).Append(" pengaturan berubah\n");
            if (pinsChange)
                q.Append("• Daftar Dock diganti: ").Append(pins.Count).Append(" item (sekarang ").Append(curPins.Count).Append(")\n");
            else if (hasPins && pins.Count == 0)
                q.Append("• Daftar Dock tidak diubah (tidak ada item yang cocok di PC ini)\n");
            else
                q.Append("• Daftar Dock tidak diubah\n");
            if (dropped > 0) q.Append("• ").Append(dropped).Append(" item Dock dilewati: tidak ada di PC ini atau formatnya tidak diizinkan\n");
            q.Append("\nPengaturan sekarang dicadangkan dulu sebagai settings.ini.before-import dan pins.txt.before-import di folder data wiios.");
            if (MessageBox.Show(owner, q.ToString(), "Impor preset", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            {
                RestoreValues(before);
                return "Impor dibatalkan";
            }

            // ---- terapkan ----
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                if (File.Exists(Settings.IniFile)) File.Copy(Settings.IniFile, Settings.IniFile + ".before-import", true);
                if (pinsChange && File.Exists(Settings.PinsFile)) File.Copy(Settings.PinsFile, Settings.PinsFile + ".before-import", true);
            }
            catch (Exception ex)
            {
                RestoreValues(before);
                return Fail(owner, "Cadangan gagal dibuat, impor dibatalkan: " + ex.Message);
            }
            // Pengaturan memuat ulang settings.ini saat jendelanya aktif lagi (MessageBox barusan ditutup): terapkan ulang.
            try { ApplyValues(sets); }
            catch (Exception ex) { RestoreValues(before); return Fail(owner, "Preset tidak bisa dibaca: " + ex.Message); }
            Settings.MarkAllUi();
            if (!Settings.SaveUi()) { RestoreValues(before); return Fail(owner, "Gagal menyimpan: " + Settings.LastError); }
            if (pinsChange) Settings.SavePins(pins);
            bool live = Receiver.Send(1);       // wiios yang berjalan memuat ulang pengaturan...
            if (pinsChange) Receiver.Send(7);   // ...dan daftar Dock
            return "Preset diimpor: " + changed + " pengaturan" + (pinsChange ? ", " + pins.Count + " item Dock" : "") + (live ? "" : ". Berlaku saat wiios berjalan");
        }

        static string Fail(IWin32Window owner, string msg)
        {
            MessageBox.Show(owner, msg, "Impor preset", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return null;
        }

        // Tulis kunci yang lolos saring ke settings sementara, lalu biarkan Settings.Load memvalidasinya.
        static void ApplyValues(Dictionary<string, string> sets)
        {
            if (sets.Count == 0) return;
            string tmp = Path.Combine(Path.GetTempPath(), "wiios-preset-" + Guid.NewGuid().ToString("N") + ".ini");
            try
            {
                List<string> l = new List<string>();
                foreach (KeyValuePair<string, string> kv in sets) l.Add(kv.Key + "=" + kv.Value);
                File.WriteAllLines(tmp, l.ToArray(), new UTF8Encoding(false));
                Settings.LoadUiFrom(tmp);
            }
            finally { try { File.Delete(tmp); } catch { } }
        }

        static void RestoreValues(List<KeyValuePair<string, string>> before)
        {
            Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (KeyValuePair<string, string> kv in before) d[kv.Key] = kv.Value;
            try { ApplyValues(d); } catch { Settings.Load(); }
        }

        static bool SamePins(List<PinSpec> a, List<PinSpec> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!string.Equals(a[i].Launch, b[i].Launch, StringComparison.OrdinalIgnoreCase) || (a[i].Name ?? "") != (b[i].Name ?? "")) return false;
            return true;
        }

        // Bentuk pin dari preset tanpa menyentuh disk/COM (untuk cek duplikat dan saringan murah). null = ditolak.
        static string Normalize(string s)
        {
            if (string.IsNullOrEmpty(s) || s.Length > 1024 || HasControl(s)) return null;
            if (s.StartsWith(Folders.Prefix, StringComparison.Ordinal)) return Folders.IsFolder(s) ? s : null;
            if (s.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
            {
                string id = s.Substring(6);
                return SafeAumid(id) ? "aumid:" + id : null;
            }
            if (s.StartsWith(ProfileToken, StringComparison.OrdinalIgnoreCase)) s = Profile + "\\" + s.Substring(ProfileToken.Length);
            if (!LocalPath(s)) return null;
            if (shortNameRx.IsMatch(s)) return null;   // segmen bernama pendek 8.3 (DOWNLO~1): bisa menyamarkan Unduhan/Temp
            if (s.IndexOf(".{", StringComparison.Ordinal) >= 0) return null;   // folder "nama.{CLSID}" = objek shell, bukan folder
            if (Folders.IsUnder(s, Settings.Dir) || Untrusted(s)) return null;  // berkas internal wiios / folder unduhan & sementara
            return s;
        }

        // Pin yang sudah dinormalkan -> pin yang sah di PC ini, atau null. Hanya bentuk ini yang diterima:
        // folder:Nama (folder wiios yang sudah ada), aumid:ID (app yang terdaftar di Windows), folder lokal yang ada,
        // atau berkas .exe/.lnk lokal yang ada.
        static string ImportLaunch(string s)
        {
            if (s.StartsWith(Folders.Prefix, StringComparison.Ordinal))
                return Folders.Exists(Folders.NameOf(s)) ? s : null;
            if (s.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
            {
                try { return Shell.Exists(Shell.ParsingFor(s)) ? s : null; } catch { return null; }
            }
            try
            {
                if (!LocalDrive(s)) return null;
                if (Directory.Exists(s)) return s;
                string ext = Path.GetExtension(s);
                bool ok = false;
                foreach (string a in allowedExt) if (string.Equals(ext, a, StringComparison.OrdinalIgnoreCase)) ok = true;
                return ok && File.Exists(s) ? s : null;
            }
            catch { return null; }
        }

        // Nama tampilan dari preset hanya dipakai bila sama dengan nama berkas/folder-nya (supaya pin tidak bisa menyamar
        // sebagai app lain). Selain itu null: Dock memakai nama asli dari Windows.
        static string ImportName(string launch, string raw)
        {
            string n = CleanName(raw);
            if (n == null) return null;
            if (launch.StartsWith(Folders.Prefix, StringComparison.Ordinal)) return n;   // folder wiios: nama pilihan sendiri
            if (launch.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase)) return null;
            string own;
            try { own = Directory.Exists(launch) ? Path.GetFileName(launch.TrimEnd('\\')) : Path.GetFileNameWithoutExtension(launch); }
            catch { return null; }
            return string.Equals(n, own, StringComparison.OrdinalIgnoreCase) ? n : null;
        }

        // Folder Unduhan, sementara (%TEMP%), dan cache internet: pin dari preset ke sini ditolak (tempat berkas asing).
        static List<string> untrustedRoots;
        static bool Untrusted(string s)
        {
            if (untrustedRoots == null)
            {
                List<string> r = new List<string>();
                try { r.Add(Path.GetTempPath()); } catch { }
                try { r.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Temp")); } catch { }
                try { r.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Temp")); } catch { }
                try { r.Add(Environment.GetFolderPath(Environment.SpecialFolder.InternetCache)); } catch { }
                try { r.Add(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft\\Windows\\INetCache")); } catch { }
                try { r.Add(Path.Combine(Profile, "Downloads")); } catch { }
                string dl = KnownFolder(new Guid("374DE290-123F-4565-9164-39C4925E467B"));   // FOLDERID_Downloads (bisa dipindah)
                if (dl != null) r.Add(dl);
                r.RemoveAll(x => string.IsNullOrEmpty(x) || x.Length < 4 || !Path.IsPathRooted(x));
                untrustedRoots = r;
            }
            foreach (string root in untrustedRoots) if (Folders.IsUnder(s, root)) return true;   // folder Unduhan sendiri tetap boleh
            return false;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);

        static string KnownFolder(Guid id)
        {
            IntPtr p = IntPtr.Zero;
            try
            {
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) != 0) return null;
                return System.Runtime.InteropServices.Marshal.PtrToStringUni(p);
            }
            catch { return null; }
            finally { if (p != IntPtr.Zero) System.Runtime.InteropServices.Marshal.FreeCoTaskMem(p); }
        }

        // Path lokal biasa "C:\...": bukan jaringan (\\server), bukan perangkat (\\?\), tanpa "..".
        static readonly Regex shortNameRx = new Regex(@"~\d", RegexOptions.CultureInvariant);
        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern uint GetDriveType(string root);
        // Hanya drive lokal (tetap / lepas pasang): drive jaringan terpetakan ditolak walau berhuruf drive.
        static bool LocalDrive(string s)
        {
            try
            {
                uint t = GetDriveType(s.Substring(0, 3));
                return t == 3 || t == 2;   // DRIVE_FIXED, DRIVE_REMOVABLE
            }
            catch { return false; }
        }
        static readonly Regex localRx = new Regex(@"^[A-Za-z]:\\", RegexOptions.CultureInvariant);
        static bool LocalPath(string s)
        {
            if (s == null || s.Length < 4 || s.Length > 1024 || !localRx.IsMatch(s)) return false;
            if (s.IndexOfAny(Path.GetInvalidPathChars()) >= 0 || s.IndexOfAny(new[] { '*', '?', '"', '<', '>', '|', '/' }) >= 0) return false;
            if (s.IndexOf(':', 2) >= 0) return false;   // tanpa alternate data stream
            foreach (string seg in s.Split('\\')) if (seg == ".." || seg == ".") return false;
            return true;
        }

        internal static bool SafeAumid(string id)
        {
            if (string.IsNullOrEmpty(id) || id.Length > 256 || HasControl(id)) return false;
            if (id.IndexOf("..", StringComparison.Ordinal) >= 0 || id.StartsWith("\\") || id.StartsWith("/")) return false;
            return id.IndexOfAny(new[] { '"', '<', '>', '|', '*', '?', '\t' }) < 0;
        }

        static bool HasControl(string s)
        {
            foreach (char c in s) if (char.IsControl(c)) return true;
            return false;
        }

        static string CleanName(string n)
        {
            if (n == null) return null;
            StringBuilder sb = new StringBuilder();
            foreach (char c in n) if (!char.IsControl(c)) sb.Append(c);
            string r = sb.ToString().Trim();
            if (r.Length > MaxNameLen) r = r.Substring(0, MaxNameLen).Trim();
            return r.Length == 0 ? null : r;
        }
    }
}
