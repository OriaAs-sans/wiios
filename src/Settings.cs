using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Microsoft.Win32;

namespace Wiios
{
    internal sealed class PinSpec { public string Launch; public string Name; }

    // Disimpan di %APPDATA%\wiios: settings.ini dan pins.txt (bisa diedit manual).
    internal static partial class Settings
    {
        // Folder data pengguna. Hanya untuk pengujian (WIIOS_TEST=1 dan WIIOS_DATA = folder mutlak): data bisa dialihkan
        // ke folder lain supaya uji "pengguna baru" tidak menyentuh data asli. Tanpa WIIOS_TEST=1 variabel itu diabaikan.
        public static readonly string Dir = ResolveDir();
        static string ResolveDir()
        {
            if (Environment.GetEnvironmentVariable("WIIOS_TEST") == "1")
            {
                string d = Environment.GetEnvironmentVariable("WIIOS_DATA");
                if (!string.IsNullOrEmpty(d) && Path.IsPathRooted(d) && !d.StartsWith("\\\\", StringComparison.Ordinal)) return Path.GetFullPath(d);
            }
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "wiios");
        }
        static string IniPath { get { return iniOverride ?? Path.Combine(Dir, "settings.ini"); } }   // iniOverride: SettingsPreset.cs
        static string PinsPath { get { return Path.Combine(Dir, "pins.txt"); } }

        public static bool HideTaskbar = true;
        public static int OrigAutohide = -1;   // status auto-hide taskbar asli, untuk dikembalikan
        public static int IconSize = 48;
        public static float Magnify = 1.7f;
        public static bool TaskbarImported;
        public static bool TaskbarHiddenByWiios;  // taskbar sedang disembunyikan wiios (untuk pemulihan setelah mati paksa)   // pin taskbar sudah pernah diimpor ke Dock
        public static string DockAutohide = "smart"; // smart = menyingkir saat tertimpa jendela; always; never
        public static bool TidyHidIcons;      // ikon desktop disembunyikan oleh "Rapikan Desktop" (dikembalikan saat Kembalikan)
        public static bool ShowBatteryPercent = true, ShowTray = true, ShowDate = true;
        // Sudut layar (hot corners): none, taskview, desktop, search, notif
        public static string HotCornerLeft = "none", HotCornerRight = "none";
        public static bool ShowNotch = true;
        public static string NotchPause = "30s";   // saat lagu dijeda: 30s = sembunyi setelah 30 detik; keep = tetap tampil; now = langsung sembunyi
        public static bool NotchPeek = true;       // notch muncul sebentar saat lagu berganti
        public static bool NotchBars = true;       // gelombang animasi di notch
        public static bool NotchOsd = true;        // notch menampilkan level saat volume/kecerahan diubah
        public static string NotchOpen = "hover";  // notch melebar saat: "hover" (kursor diam sebentar) | "click"
        public static bool NotchShelf = true;      // rak: seret file ke notch untuk ditaruh sementara
        public static bool NotchPrivacy = true;    // titik oranye/hijau saat mikrofon/kamera dipakai
        public static bool NotchCharge = true;     // intip baterai saat charger dicolok/dicabut
        public static bool WindowFx = false;       // animasi jendela minimize/pulih ke/dari ikon Dock
        public static int OrigMinAnimate = -1;     // animasi minimize Windows sebelum WindowFx menyala (untuk dikembalikan)
        public static bool NotchFollow = false;    // notch pindah ke layar tempat jendela aktif berada
        // ---- 0.8 ----
        public static bool DockPreview = true;     // pratinjau jendela saat kursor diam di atas ikon Dock
        public static bool TrayIcons = false;      // ikon tray langsung di menu bar saat taskbar disembunyikan (eksperimen)
        public static bool AllMonitors = false;    // menu bar dan Dock juga di monitor lain
        public static bool NotchHome = true;       // notch lebar berisi tab: Musik, Kalender, Catatan, Pintasan
        public static bool FirstRunDone;           // panduan singkat sudah pernah ditampilkan
        // ---- 1.2 ----
        public static bool QuietAuto = true;       // mode senyap saat layar penuh / presentasi / jangan ganggu
        public static bool QuietPower = true;      // hemat efek saat Penghemat baterai Windows menyala
        public static bool MissionOn = true;       // Mission Control
        public static bool MissionKeys = true;     // hotkey Ctrl+Alt+Bawah (semua jendela), Ctrl+Alt+Shift+Bawah (app aktif)
        public static bool ClipOn = true;          // riwayat clipboard
        public static bool ClipImages = true;      // gambar ikut disimpan (hanya memori)
        public static int ClipMinutes = 30;        // item non-pin dibuang setelah N menit (0 = tanpa batas)
        public static bool ClipPinLock;            // pin ikut dihapus saat sesi dikunci
        public static string ClipExclude = "";     // exe tambahan yang dikecualikan, dipisah ';'
        public static bool DdcOn = true;           // kecerahan monitor eksternal (DDC/CI)
        public static bool DdcSync;                // geser satu monitor = semua monitor ikut
        public static bool DdcContrast;            // tampilkan slider kontras
        public static string DdcOff = "";          // nomor urut monitor yang dimatikan, dipisah ','
        public static bool AppVolume = true;       // volume per app di Pusat Kontrol
        // ---- 1.3 ----
        public static bool HideFromCapture = true; // panel wiios tidak tampil di tangkap layar / screen share
        public static bool AwakeCharger;           // jaga layar menyala saat charger dicolok
        public static string AwakeApps = "";       // jaga layar menyala selama app ini berjalan (nama exe, dipisah ';')
        public static string AwakeFrom = "", AwakeTo = "";   // jaga layar menyala tiap hari dari jam ke jam (HH:mm), kosong = mati
        public static bool ArrangeOn = true;       // perintah tata beberapa jendela
        public static bool ToteOn = true;          // unduhan dan screenshot terbaru masuk rak notch
        public static bool PickerOn = true;        // pemilih warna
        public static bool NewFileOn = true;       // file baru dari templat
        public static string WorldZones = "";      // jam dunia di menu jam: ID zona waktu Windows, dipisah ';'
        public static bool WeekNumber;             // nomor minggu di menu jam
        public static bool SwitcherOn = true;      // pengalih jendela dengan pratinjau
        public static bool SwitcherKeys = true;    // hotkey Ctrl+Alt+W
        public static bool StepKeys = true;        // pintasan Ctrl+Alt+Shift+Kanan/Kiri: pindah langsung ke app berikutnya/sebelumnya
        public static bool SnapOn = true;          // zona snap saat menyeret jendela sambil menahan Shift
        public static int SnapGap = 6;             // celah antar zona (px)
        // ---- 1.4 ----
        public static bool CropOn = true;          // Crop & Lock
        public static string BarStyle = "glass";   // gaya menu bar: glass (bawaan), clear (transparan), float (mengambang)
        public static bool NotchLocks;             // intip notch untuk Caps Lock / Num Lock (membaca status berkala, bawaan mati)
        public static bool BtOn = true;            // Bluetooth di Pusat Kontrol
        public static bool NotchBt;                // intip notch saat headset tersambung dan saat mode pesawat berubah (opt-in: pemantau Bluetooth menambah sekitar 5 MB RAM selama menyala)
        static string CornerValue(string v)
        {
            v = v.ToLowerInvariant();
            return v == "taskview" || v == "desktop" || v == "search" || v == "notif" || v == "mission" || v == "appexpose" ? v : "none";
        }

        // Daftar dari berkas tak tepercaya: hanya karakter aman, panjang dibatasi.
        // Jam "HH:mm" atau kosong.
        internal static string CleanTime(string v)
        {
            DateTime t;
            if (v != null && DateTime.TryParseExact(v.Trim(), "H:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out t)) return t.ToString("HH:mm", CultureInfo.InvariantCulture);
            return "";
        }

        internal static string CleanList(string v, char sep, int max)
        {
            System.Text.StringBuilder sb = new System.Text.StringBuilder();
            foreach (char c in v)
                if (char.IsLetterOrDigit(c) || c == sep || c == ':' || c == '.' || c == '-' || c == '_' || c == ' ') sb.Append(c);
            string s = sb.ToString();
            return s.Length > max ? s.Substring(0, max) : s;
        }

        // Kunci yang boleh diubah aplikasi Pengaturan. Kunci lain (status taskbar asli, ikon desktop, impor)
        // dikelola proses wiios utama dan tidak pernah ditimpa dari Pengaturan.
        static readonly string[] uiKeys = { "hidetaskbar", "iconsize", "magnify", "dockautohide", "showbatterypercent", "showtray", "showdate", "hotcornerleft", "hotcornerright", "shownotch", "notchpause", "notchpeek", "notchbars", "notchosd", "notchfollow", "notchopen", "notchshelf", "notchprivacy", "notchcharge", "windowfx", "dockpreview", "trayicons", "allmonitors", "notchhome", "quietauto", "quietpower", "missionon", "missionkeys", "clipon", "clipimages", "clipminutes", "clippinlock", "clipexclude", "ddcon", "ddcsync", "ddccontrast", "ddcoff", "appvolume", "hidefromcapture", "awakecharger", "awakeapps", "awakefrom", "awaketo", "arrangeon", "toteon", "pickeron", "newfileon", "worldzones", "weeknumber", "switcheron", "switcherkeys", "stepkeys", "snapon", "snapgap", "cropon", "barstyle", "notchlocks", "bton", "notchbt" };

        static readonly HashSet<string> dirtyUi = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public static void MarkUi(string key) { dirtyUi.Add(key); }
        // settings.ini ada tapi gagal dibaca (dikunci antivirus/OneDrive): jangan timpa dengan nilai bawaan.
        public static bool LoadFailed;

        const long MaxFileBytes = 256 * 1024, MaxPinCount = 300;
        // Berkas konfigurasi tak tepercaya: lebih dari 256 KB = gagal muat (IOException), bukan crash/habis memori.
        static string[] ReadLinesLimited(string path)
        {
            if (new FileInfo(path).Length > MaxFileBytes) throw new IOException("Berkas terlalu besar: " + path);
            return File.ReadAllLines(path);
        }

        public static void Load()
        {
            try
            {
                if (!File.Exists(IniPath)) return;
                foreach (string line in ReadLinesLimited(IniPath))
                {
                    int i = line.IndexOf('=');
                    if (i <= 0) continue;
                    string k = line.Substring(0, i).Trim().ToLowerInvariant();
                    string v = line.Substring(i + 1).Trim();
                    int n; float f;
                    switch (k)
                    {
                        case "hidetaskbar": HideTaskbar = v == "1" || v.ToLowerInvariant() == "true"; break;
                        case "importedtaskbar": TaskbarImported = v == "1"; break;
                        case "tidyhidicons": TidyHidIcons = v == "1"; break;
                        case "taskbarhidden": TaskbarHiddenByWiios = v == "1"; break;
                        case "showbatterypercent": ShowBatteryPercent = v != "0"; break;
                        case "showtray": ShowTray = v != "0"; break;
                        case "showdate": ShowDate = v != "0"; break;
                        case "shownotch": ShowNotch = v != "0"; break;
                        case "notchpeek": NotchPeek = v != "0"; break;
                        case "notchbars": NotchBars = v != "0"; break;
                        case "notchosd": NotchOsd = v != "0"; break;
                        case "notchfollow": NotchFollow = v == "1"; break;
                        case "notchopen": NotchOpen = v.ToLowerInvariant() == "click" ? "click" : "hover"; break;
                        case "notchshelf": NotchShelf = v != "0"; break;
                        case "notchprivacy": NotchPrivacy = v != "0"; break;
                        case "notchcharge": NotchCharge = v != "0"; break;
                        case "windowfx": WindowFx = v == "1"; break;
                        case "dockpreview": DockPreview = v != "0"; break;
                        case "trayicons": TrayIcons = v == "1"; break;
                        case "allmonitors": AllMonitors = v == "1"; break;
                        case "notchhome": NotchHome = v != "0"; break;
                        case "firstrundone": FirstRunDone = v == "1"; break;
                        case "quietauto": QuietAuto = v != "0"; break;
                        case "quietpower": QuietPower = v != "0"; break;
                        case "missionon": MissionOn = v != "0"; break;
                        case "missionkeys": MissionKeys = v != "0"; break;
                        case "clipon": ClipOn = v != "0"; break;
                        case "clipimages": ClipImages = v != "0"; break;
                        case "clippinlock": ClipPinLock = v == "1"; break;
                        case "clipminutes":
                            int cm;
                            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out cm)) ClipMinutes = cm == 5 || cm == 15 || cm == 60 || cm == 0 ? cm : 30;
                            break;
                        case "clipexclude": ClipExclude = CleanList(v, ';', 400); break;
                        case "ddcon": DdcOn = v != "0"; break;
                        case "ddcsync": DdcSync = v == "1"; break;
                        case "ddccontrast": DdcContrast = v == "1"; break;
                        case "ddcoff": DdcOff = CleanList(v, ',', 60); break;
                        case "appvolume": AppVolume = v != "0"; break;
                        case "hidefromcapture": HideFromCapture = v != "0"; break;
                        case "awakecharger": AwakeCharger = v == "1"; break;
                        case "awakeapps": AwakeApps = CleanList(v, ';', 300); break;
                        case "awakefrom": AwakeFrom = CleanTime(v); break;
                        case "awaketo": AwakeTo = CleanTime(v); break;
                        case "arrangeon": ArrangeOn = v != "0"; break;
                        case "toteon": ToteOn = v != "0"; break;
                        case "pickeron": PickerOn = v != "0"; break;
                        case "newfileon": NewFileOn = v != "0"; break;
                        case "worldzones": WorldZones = CleanList(v, ';', 400); break;
                        case "weeknumber": WeekNumber = v == "1"; break;
                        case "switcheron": SwitcherOn = v != "0"; break;
                        case "switcherkeys": SwitcherKeys = v != "0"; break;
                        case "stepkeys": StepKeys = v != "0"; break;
                        case "snapon": SnapOn = v != "0"; break;
                        case "cropon": CropOn = v != "0"; break;
                        case "barstyle": { string bs = v.ToLowerInvariant(); BarStyle = bs == "clear" || bs == "float" ? bs : "glass"; break; }
                        case "notchlocks": NotchLocks = v == "1"; break;
                        case "bton": BtOn = v != "0"; break;
                        case "notchbt": NotchBt = v == "1"; break;
                        case "snapgap":
                            int sg;
                            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out sg)) SnapGap = Math.Max(0, Math.Min(16, sg));
                            break;
                        case "origminanimate":
                            int om;
                            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out om) && om >= -1 && om <= 1) OrigMinAnimate = om;
                            break;
                        case "notchpause":
                            string np = v.ToLowerInvariant();
                            NotchPause = np == "keep" || np == "now" ? np : "30s";
                            break;
                        case "hotcornerleft": HotCornerLeft = CornerValue(v); break;
                        case "hotcornerright": HotCornerRight = CornerValue(v); break;
                        case "dockautohide":
                            string m = v.ToLowerInvariant();
                            if (m == "smart" || m == "always" || m == "never") DockAutohide = m;
                            break;
                        case "origautohide":
                            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n)) OrigAutohide = n;
                            break;
                        case "iconsize":
                            if (int.TryParse(v, NumberStyles.Integer, CultureInfo.InvariantCulture, out n))
                                IconSize = Math.Max(24, Math.Min(128, n));
                            break;
                        case "magnify":
                            if (float.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out f))
                                Magnify = Math.Max(1f, Math.Min(3f, f));
                            break;
                    }
                }
                LoadFailed = false;
            }
            catch { LoadFailed = File.Exists(IniPath); }
        }

        static string[] AllLines()
        {
            return new[]
            {
                "hideTaskbar=" + (HideTaskbar ? "1" : "0"),
                "origAutohide=" + OrigAutohide.ToString(CultureInfo.InvariantCulture),
                "iconSize=" + IconSize.ToString(CultureInfo.InvariantCulture),
                "magnify=" + Magnify.ToString(CultureInfo.InvariantCulture),
                "importedTaskbar=" + (TaskbarImported ? "1" : "0"),
                "dockAutohide=" + DockAutohide,
                "tidyHidIcons=" + (TidyHidIcons ? "1" : "0"),
                "taskbarHidden=" + (TaskbarHiddenByWiios ? "1" : "0"),
                "showBatteryPercent=" + (ShowBatteryPercent ? "1" : "0"),
                "showTray=" + (ShowTray ? "1" : "0"),
                "showDate=" + (ShowDate ? "1" : "0"),
                "hotCornerLeft=" + HotCornerLeft,
                "hotCornerRight=" + HotCornerRight,
                "showNotch=" + (ShowNotch ? "1" : "0"),
                "notchPause=" + (NotchPause == "keep" || NotchPause == "now" ? NotchPause : "30s"),
                "notchPeek=" + (NotchPeek ? "1" : "0"),
                "notchBars=" + (NotchBars ? "1" : "0"),
                "notchOsd=" + (NotchOsd ? "1" : "0"),
                "notchFollow=" + (NotchFollow ? "1" : "0"),
                "notchOpen=" + (NotchOpen == "click" ? "click" : "hover"),
                "notchShelf=" + (NotchShelf ? "1" : "0"),
                "notchPrivacy=" + (NotchPrivacy ? "1" : "0"),
                "notchCharge=" + (NotchCharge ? "1" : "0"),
                "windowFx=" + (WindowFx ? "1" : "0"),
                "dockPreview=" + (DockPreview ? "1" : "0"),
                "trayIcons=" + (TrayIcons ? "1" : "0"),
                "allMonitors=" + (AllMonitors ? "1" : "0"),
                "notchHome=" + (NotchHome ? "1" : "0"),
                "firstRunDone=" + (FirstRunDone ? "1" : "0"),
                "quietAuto=" + (QuietAuto ? "1" : "0"),
                "quietPower=" + (QuietPower ? "1" : "0"),
                "missionOn=" + (MissionOn ? "1" : "0"),
                "missionKeys=" + (MissionKeys ? "1" : "0"),
                "clipOn=" + (ClipOn ? "1" : "0"),
                "clipImages=" + (ClipImages ? "1" : "0"),
                "clipMinutes=" + ClipMinutes.ToString(CultureInfo.InvariantCulture),
                "clipPinLock=" + (ClipPinLock ? "1" : "0"),
                "clipExclude=" + ClipExclude,
                "ddcOn=" + (DdcOn ? "1" : "0"),
                "ddcSync=" + (DdcSync ? "1" : "0"),
                "ddcContrast=" + (DdcContrast ? "1" : "0"),
                "ddcOff=" + DdcOff,
                "appVolume=" + (AppVolume ? "1" : "0"),
                "hideFromCapture=" + (HideFromCapture ? "1" : "0"),
                "awakeCharger=" + (AwakeCharger ? "1" : "0"),
                "awakeApps=" + AwakeApps,
                "awakeFrom=" + AwakeFrom,
                "awakeTo=" + AwakeTo,
                "arrangeOn=" + (ArrangeOn ? "1" : "0"),
                "toteOn=" + (ToteOn ? "1" : "0"),
                "pickerOn=" + (PickerOn ? "1" : "0"),
                "newFileOn=" + (NewFileOn ? "1" : "0"),
                "worldZones=" + WorldZones,
                "weekNumber=" + (WeekNumber ? "1" : "0"),
                "switcherOn=" + (SwitcherOn ? "1" : "0"),
                "switcherKeys=" + (SwitcherKeys ? "1" : "0"),
                "stepKeys=" + (StepKeys ? "1" : "0"),
                "snapOn=" + (SnapOn ? "1" : "0"),
                "cropOn=" + (CropOn ? "1" : "0"),
                "barStyle=" + (BarStyle == "clear" || BarStyle == "float" ? BarStyle : "glass"),
                "notchLocks=" + (NotchLocks ? "1" : "0"),
                "btOn=" + (BtOn ? "1" : "0"),
                "notchBt=" + (NotchBt ? "1" : "0"),
                "snapGap=" + SnapGap.ToString(CultureInfo.InvariantCulture),
                "origMinAnimate=" + OrigMinAnimate.ToString(CultureInfo.InvariantCulture)
            };
        }

        // Tulis ke berkas sementara lalu ganti, supaya settings.ini tidak pernah setengah jadi.
        // Isi ditulis sampai benar-benar ke disk sebelum mengganti berkas lama (aman saat listrik mati / crash).
        static void WriteAtomic(string path, string[] lines, bool durable)
        {
            // Nama sementara unik per proses (wiios dan Pengaturan menulis bergantian); satu kali coba ulang bila terkunci sesaat.
            string tmp = path + "." + System.Diagnostics.Process.GetCurrentProcess().Id + ".tmp";
            try { WriteAtomicOnce(path, tmp, lines, durable); }
            catch
            {
                try { File.Delete(tmp); } catch { }
                System.Threading.Thread.Sleep(100);
                WriteAtomicOnce(path, tmp, lines, durable);
            }
        }

        static void WriteAtomicOnce(string path, string tmp, string[] lines, bool durable)
        {
            Directory.CreateDirectory(Dir);
            using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
            using (StreamWriter w = new StreamWriter(fs, new System.Text.UTF8Encoding(false)))
            {
                foreach (string l in lines) w.WriteLine(l);
                w.Flush();
                if (durable) fs.Flush(true); else fs.Flush();
            }
            if (!File.Exists(path)) { File.Move(tmp, path); return; }
            try { File.Replace(tmp, path, path + ".bak"); }
            catch (IOException)
            {   // File.Replace bisa gagal (antivirus/sinkronisasi memegang berkas): salin biasa, jangan diam-diam gagal
                try { File.Copy(path, path + ".bak", true); } catch { }
                File.Copy(tmp, path, true);
                File.Delete(tmp);
            }
        }

        static void WriteAtomic(string[] lines, bool durable) { WriteAtomic(IniPath, lines, durable); }

        public static void Save()
        {
            if (LoadFailed && File.Exists(IniPath)) return;
            try
            {
                // Kunci tampilan dimiliki aplikasi Pengaturan: ambil dari disk supaya perubahan yang baru disimpan
                // tidak tertimpa. hidetaskbar dan dockautohide juga diubah lewat menu proses utama: pakai nilai memori.
                Dictionary<string, string> cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(IniPath))
                    foreach (string line in ReadLinesLimited(IniPath))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) cur[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
                string[] all = AllLines();
                for (int n = 0; n < all.Length; n++)
                {
                    int i = all[n].IndexOf('=');
                    string k = all[n].Substring(0, i);
                    if (Array.IndexOf(uiKeys, k.ToLowerInvariant()) < 0) continue;
                    if (k.Equals("hideTaskbar", StringComparison.OrdinalIgnoreCase) || k.Equals("dockAutohide", StringComparison.OrdinalIgnoreCase)) continue;
                    string dv;
                    if (cur.TryGetValue(k, out dv)) all[n] = k + "=" + dv;
                }
                WriteAtomic(all, true);
            }
            catch { }
        }

        // Dipakai aplikasi Pengaturan: hanya kunci tampilan yang ditimpa, sisanya diambil dari berkas saat ini.
        public static bool SaveUi()
        {
            try
            {
                Dictionary<string, string> cur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                if (File.Exists(IniPath))
                    foreach (string line in ReadLinesLimited(IniPath))
                    {
                        int i = line.IndexOf('=');
                        if (i > 0) cur[line.Substring(0, i).Trim()] = line.Substring(i + 1).Trim();
                    }
                foreach (string line in AllLines())
                {
                    int i = line.IndexOf('=');
                    string k = line.Substring(0, i);
                    if (dirtyUi.Contains(k) || !cur.ContainsKey(k)) cur[k] = line.Substring(i + 1);
                }
                List<string> outLines = new List<string>();
                foreach (KeyValuePair<string, string> kv in cur) outLines.Add(kv.Key + "=" + kv.Value);
                WriteAtomic(outLines.ToArray(), false);
                dirtyUi.Clear();
                return true;
            }
            catch (Exception ex) { LastError = ex.Message; return false; }
        }

        public static string LastError;

        // Sekali saja: isi Dock dengan pin taskbar Windows milik pengguna (urutan sama).
        // Setelah itu Dock diatur sendiri; impor ulang tersedia di menu sistem.
        public static List<PinSpec> ImportTaskbarPins()
        {
            List<PinSpec> imported = Links.ImportTaskbarPins();
            TaskbarImported = true;
            Save();
            if (imported.Count > 0) SavePins(imported);
            return imported;
        }

        // null = pins.txt ada tapi tidak bisa dibaca sekarang: pemanggil mempertahankan daftar yang sedang dipakai.
        public static List<PinSpec> LoadPins()
        {
            bool haveFile = File.Exists(PinsPath) || File.Exists(PinsPath + ".bak");
            if (!TaskbarImported && !haveFile)   // hanya saat benar-benar belum pernah ada daftar Dock
            {
                List<PinSpec> imported = ImportTaskbarPins();
                if (imported.Count > 0) return imported;
            }
            List<PinSpec> list = new List<PinSpec>();
            if (haveFile)
            try
            {
                string src = PinsPath;
                // pins.txt hilang/kosong (mis. listrik mati saat menyimpan): pakai cadangan terakhir
                if ((!File.Exists(src) || new FileInfo(src).Length == 0) && File.Exists(PinsPath + ".bak")) src = PinsPath + ".bak";
                if (!File.Exists(src)) return list;   // pins.txt kosong, tanpa cadangan: daftar kosong
                {
                    foreach (string raw in ReadLinesLimited(src))
                    {
                        string line = raw.Trim();
                        if (line.Length == 0 || line.StartsWith("#")) continue;
                        string[] parts = line.Split('\t');
                        PinSpec p = new PinSpec();
                        p.Launch = parts[0].Trim().Trim('"');
                        if (p.Launch.Length == 0) continue;
                        bool dup = false;
                        foreach (PinSpec x in list) if (string.Equals(x.Launch, p.Launch, StringComparison.OrdinalIgnoreCase)) { dup = true; break; }
                        if (dup) continue;
                        if (list.Count >= MaxPinCount) break;
                        p.Name = parts.Length > 1 && parts[1].Trim().Length > 0 ? parts[1].Trim() : null;
                        list.Add(p);
                    }
                    return list;
                }
            }
            catch (IOException) { return null; }               // dikunci sementara: jangan timpa daftar pengguna
            catch (UnauthorizedAccessException) { return null; }
            catch { return null; }

            // Pin bawaan: hanya yang benar-benar terpasang.
            AddPath(list, Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"));
            AddPath(list, AppPath("msedge.exe"));
            AddPath(list, AppPath("chrome.exe"));
            foreach (string a in new[]
            {
                "windows.immersivecontrolpanel_cw5n1h2txyewy!microsoft.windows.immersivecontrolpanel",
                "Microsoft.WindowsTerminal_8wekyb3d8bbwe!App",
                "Microsoft.WindowsNotepad_8wekyb3d8bbwe!App"
            })
            {
                if (Shell.Exists(Shell.ParsingFor("aumid:" + a)))
                {
                    PinSpec p = new PinSpec(); p.Launch = "aumid:" + a; list.Add(p);
                }
            }
            SavePins(list);
            return list;
        }

        public static void SavePins(List<PinSpec> pins)
        {
            try
            {
                List<string> lines = new List<string>();
                lines.Add("# Satu aplikasi per baris: <path .exe atau aumid:ID><TAB><nama opsional>");
                foreach (PinSpec p in pins) lines.Add(p.Name == null ? p.Launch : p.Launch + "\t" + p.Name);
                Program.LastOwnPinsSave = DateTime.Now;
                WriteAtomic(PinsPath, lines.ToArray(), true);
            }
            catch { }
        }

        static void AddPath(List<PinSpec> list, string path)
        {
            if (string.IsNullOrEmpty(path) || !File.Exists(path)) return;
            foreach (PinSpec x in list) if (string.Equals(x.Launch, path, StringComparison.OrdinalIgnoreCase)) return;
            PinSpec p = new PinSpec(); p.Launch = path; list.Add(p);
        }

        static string AppPath(string exe)
        {
            foreach (RegistryKey root in new[] { Registry.CurrentUser, Registry.LocalMachine })
            {
                try
                {
                    using (RegistryKey k = root.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\App Paths\" + exe))
                    {
                        string v = k == null ? null : k.GetValue("") as string;
                        if (!string.IsNullOrEmpty(v)) return v.Trim('"');
                    }
                }
                catch { }
            }
            return null;
        }

        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static bool AutoStart
        {
            get
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey))
                        return k != null && k.GetValue("wiios") != null;
                }
                catch { return false; }
            }
            set
            {
                try
                {
                    using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey))
                    {
                        if (value) k.SetValue("wiios", "\"" + System.Windows.Forms.Application.ExecutablePath + "\"");
                        else k.DeleteValue("wiios", false);
                    }
                    // Tugas "saat login" (jalan seketika, tidak ikut antrean Run): lihat Autostart.cs. Di latar: schtasks butuh ~100 ms.
                    bool on = value;
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate { if (on) Autostart.Enable(); else Autostart.Disable(); });
                }
                catch { }
            }
        }
    }
}
