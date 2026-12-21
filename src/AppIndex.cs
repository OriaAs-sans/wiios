using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;

namespace Wiios
{
    internal sealed class SearchItem
    {
        public string Name, Detail, Launch, Kind, Glyph;
        public string IconKey;   // sumber ikon bila beda dari Launch (mis. jendela terbuka: ikon aplikasinya)
        public IntPtr IconWindow;
        public int Score;
        public object Tag;                           // riwayat clipboard: ClipEntry asalnya
        public System.Drawing.Bitmap Thumb;          // riwayat clipboard: thumbnail gambar
    }

    // Sumber data pencarian: semua app (shell:AppsFolder = isi "All apps" Start Menu, termasuk app Store),
    // halaman Pengaturan, kalkulator, dan web. Dimuat saat pencarian pertama kali dibuka.
    internal static class AppIndex
    {
        static List<SearchItem> apps;
        static DateTime loadedAt;
        static Dictionary<string, int> usage;

        static readonly string[][] settingsPages =
        {
            new[] { "Wi-Fi", "ms-settings:network-wifi", "wifi internet jaringan network" },
            new[] { "Bluetooth & perangkat", "ms-settings:bluetooth", "bluetooth headset earphone mouse perangkat devices" },
            new[] { "Layar", "ms-settings:display", "display layar resolusi kecerahan brightness skala scale monitor" },
            new[] { "Suara", "ms-settings:sound", "sound suara audio volume speaker mikrofon microphone" },
            new[] { "Notifikasi", "ms-settings:notifications", "notifikasi notification" },
            new[] { "Baterai & daya", "ms-settings:powersleep", "baterai battery daya power sleep tidur" },
            new[] { "Penyimpanan", "ms-settings:storagesense", "storage penyimpanan disk ruang" },
            new[] { "Personalisasi", "ms-settings:personalization", "tema theme personalisasi tampilan" },
            new[] { "Latar belakang", "ms-settings:personalization-background", "wallpaper latar background" },
            new[] { "Warna & mode gelap", "ms-settings:colors", "warna color gelap dark terang light mode aksen accent" },
            new[] { "Aplikasi terinstal", "ms-settings:appsfeatures", "uninstall hapus aplikasi apps program add remove programs" },
            new[] { "Aplikasi default", "ms-settings:defaultapps", "default browser bawaan" },
            new[] { "Aplikasi startup", "ms-settings:startupapps", "startup login mulai" },
            new[] { "Akun", "ms-settings:yourinfo", "akun account profil" },
            new[] { "Opsi masuk", "ms-settings:signinoptions", "password sandi pin hello sign in masuk" },
            new[] { "Tanggal & waktu", "ms-settings:dateandtime", "jam waktu tanggal time date zona" },
            new[] { "Bahasa & wilayah", "ms-settings:regionlanguage", "bahasa language keyboard region wilayah" },
            new[] { "Mouse", "ms-settings:mousetouchpad", "mouse kursor scroll" },
            new[] { "Touchpad", "ms-settings:devices-touchpad", "touchpad gesture" },
            new[] { "Printer & scanner", "ms-settings:printers", "printer scanner cetak" },
            new[] { "Windows Update", "ms-settings:windowsupdate", "update pembaruan" },
            new[] { "Keamanan Windows", "windowsdefender:", "antivirus defender keamanan security virus" },
            new[] { "Privasi & izin", "ms-settings:privacy", "privasi privacy izin permission kamera camera" },
            new[] { "VPN", "ms-settings:network-vpn", "vpn" },
            new[] { "Hotspot seluler", "ms-settings:network-mobilehotspot", "hotspot tethering" },
            new[] { "Mode pesawat", "ms-settings:network-airplanemode", "airplane pesawat" },
            new[] { "Lampu malam", "ms-settings:nightlight", "night light lampu malam mata" },
            new[] { "Fokus & jangan ganggu", "ms-settings:quiethours", "fokus focus dnd jangan ganggu" },
            new[] { "Multitasking & snap", "ms-settings:multitasking", "snap multitasking jendela window" },
            new[] { "Game", "ms-settings:gaming-gamebar", "game bar gaming rekam" },
            new[] { "Tentang PC ini", "ms-settings:about", "about tentang spesifikasi spek pc nama ram" },
            new[] { "Pemulihan", "ms-settings:recovery", "recovery reset pemulihan" },
            new[] { "Taskbar", "ms-settings:taskbar", "taskbar" },
            new[] { "Aksesibilitas", "ms-settings:easeofaccess", "aksesibilitas accessibility" },
            new[] { "Pengaturan", "ms-settings:", "settings pengaturan setting" }
        };

        // Perintah: {nama, id, kata kunci}
        static readonly string[][] commands =
        {
            new[] { "Kunci layar", "lock", "kunci lock layar" },
            new[] { "Sleep", "sleep", "sleep tidur" },
            new[] { "Restart", "restart", "restart mulai ulang reboot" },
            new[] { "Matikan komputer", "shutdown", "matikan shutdown power off" },
            new[] { "Riwayat clipboard", "clipboard", "clipboard salin tempel paste" },
            new[] { "Emoji", "emoji", "emoji emotikon" },
            new[] { "Tangkapan layar", "screenshot", "screenshot tangkap layar snip capture" },
            new[] { "Task View", "taskview", "task view desktop virtual jendela" },
            new[] { "Widget", "widgets", "widget cuaca berita" },
            new[] { "Start Windows", "start", "start menu windows" },
            new[] { "Ikon tray", "tray", "tray taskbar ikon latar" },
            new[] { "Rapikan Desktop", "tidy", "rapikan desktop bersih folder" },
            new[] { "Pengaturan wiios", "settings", "pengaturan wiios settings dock menu bar" },
            new[] { "Tata jendela: kiri", "arrange-left", "tata jendela kiri snap" },
            new[] { "Tata jendela: kanan", "arrange-right", "tata jendela kanan snap" },
            new[] { "Tata jendela: dua kolom", "arrange-2", "tata jendela dua kolom kiri kanan bagi snap" },
            new[] { "Tata jendela: tiga", "arrange-3", "tata jendela tiga satu besar snap" },
            new[] { "Tata jendela: empat", "arrange-4", "tata jendela empat kotak seperempat snap" },
            new[] { "Kembalikan ukuran jendela", "arrange-undo", "kembalikan ukuran jendela undo tata sebelumnya" },
            new[] { "Crop & Lock: potong jendela", "croplock", "crop lock potong jendela mini potongan pantau" },
            new[] { "Tutup semua Crop & Lock", "croplock-close", "tutup crop lock jendela mini" },
            new[] { "Pemilih warna", "picker", "pemilih warna color picker eyedropper hex" },
            new[] { "File baru dari templat", "newfile", "file baru dari templat berkas dokumen buat new file" }
        };

        static List<SearchItem> recent;
        static DateTime recentAt;

        // File terbaru dari folder Recent resmi Windows (shell:recent), paling baru dulu.
        static List<SearchItem> Recent()
        {
            if (recent != null && (DateTime.Now - recentAt).TotalSeconds < 60) return recent;
            recent = new List<SearchItem>();
            recentAt = DateTime.Now;
            try
            {
                string dir = Environment.GetFolderPath(Environment.SpecialFolder.Recent);
                foreach (FileInfo f in new DirectoryInfo(dir).GetFiles("*.lnk").OrderByDescending(x => x.LastWriteTime).Take(200))
                {
                    SearchItem it = new SearchItem();
                    it.Name = Path.GetFileNameWithoutExtension(f.Name);
                    it.Launch = f.FullName;
                    it.Kind = "File terbaru";
                    recent.Add(it);
                }
            }
            catch { }
            return recent;
        }

        static bool loading;
        static readonly object loadGate = new object();

        // Muat ulang daftar app di thread latar (STA, untuk COM shell). Dipanggil saat pencarian dibuka;
        // `done` dijalankan di thread UI setelah daftar baru siap. Sebelum siap, pencarian memakai daftar lama.
        // Hasil dan flag `loading` ditetapkan di thread pekerja, jadi jendela yang ditutup lebih dulu tidak
        // membuat pemuatan berikutnya macet.
        public static void WarmUp(System.Windows.Forms.Control ui, System.Windows.Forms.MethodInvoker done)
        {
            lock (loadGate)
            {
                if (loading || (apps != null && (DateTime.Now - loadedAt).TotalMinutes < 5)) return;
                loading = true;
            }
            System.Threading.Thread t = new System.Threading.Thread(delegate ()
            {
                List<SearchItem> l;
                try { l = LoadApps(); } catch { l = new List<SearchItem>(); }
                lock (loadGate) { apps = l; loadedAt = DateTime.Now; loading = false; }
                if (done == null) return;
                try { ui.BeginInvoke(done); }
                catch { }   // jendela sudah dibuang: daftar tetap tersimpan
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        public static List<SearchItem> Apps()
        {
            lock (loadGate) return apps ?? new List<SearchItem>();
        }

        static List<SearchItem> LoadApps()
        {
            List<SearchItem> list = new List<SearchItem>();
            Native.IShellItem folder = Shell.Item("shell:AppsFolder");
            if (folder == null) return list;
            Native.IEnumShellItems en = null;
            try
            {
                Guid bhid = new Guid("94f60519-2850-4924-aa5a-d15e84868039"); // BHID_EnumItems
                Guid iid = new Guid("70629033-e363-4a28-a567-0db78006e6d7");  // IEnumShellItems
                IntPtr p;
                if (folder.BindToHandler(IntPtr.Zero, ref bhid, ref iid, out p) != 0 || p == IntPtr.Zero) return list;
                en = (Native.IEnumShellItems)Marshal.GetObjectForIUnknown(p);
                Marshal.Release(p);
                HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                Native.IShellItem child;
                uint got;
                while (en.Next(1, out child, out got) == 0 && got == 1)
                {
                    try
                    {
                        string name = Shell.NameOf(child, 0);
                        string id = Shell.NameOf(child, 0x80018001);
                        if (string.IsNullOrEmpty(name) || string.IsNullOrEmpty(id)) continue;
                        string lower = name.ToLowerInvariant();
                        if (lower.Contains("uninstall") || lower.Contains("hapus instalasi")) continue;
                        if (id.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                        if (!seen.Add(name)) continue;
                        SearchItem it = new SearchItem();
                        it.Name = name; it.Launch = "aumid:" + id; it.Kind = "Aplikasi";
                        list.Add(it);
                    }
                    finally { Marshal.ReleaseComObject(child); }
                }
            }
            catch { }
            finally
            {
                if (en != null) Marshal.ReleaseComObject(en);
                Marshal.ReleaseComObject(folder);
            }
            return list;
        }

        public static List<SearchItem> Search(string query, int max)
        {
            List<SearchItem> result = new List<SearchItem>();
            string q = query.Trim().ToLowerInvariant();
            if (q.Length == 0) return result;

            string calc = Calculator.TryEval(query);
            if (calc != null)
            {
                SearchItem c = new SearchItem();
                c.Name = "= " + calc; c.Detail = "Enter = salin"; c.Kind = "Kalkulator"; c.Launch = calc; c.Glyph = "";
                result.Add(c);
            }

            List<SearchItem> scored = new List<SearchItem>();
            Dictionary<string, int> used = Usage();
            foreach (SearchItem a in Apps())
            {
                int s = Score(a.Name, null, q);
                if (s <= 0) continue;
                int n;
                if (used.TryGetValue(a.Launch, out n)) s += Math.Min(n, 10) * 4;
                a.Score = s;
                scored.Add(a);
            }
            foreach (string[] c in commands)
            {
                if (!Settings.ArrangeOn && c[1].StartsWith("arrange-")) continue;
                if (!Settings.PickerOn && c[1] == "picker") continue;
                if (!Settings.CropOn && c[1].StartsWith("croplock")) continue;
                if (!Settings.NewFileOn && c[1] == "newfile") continue;
                int s = Score(c[0], c[2], q);
                if (s <= 0) continue;
                SearchItem it = new SearchItem();
                it.Name = c[0]; it.Launch = "cmd:" + c[1]; it.Kind = "Perintah"; it.Glyph = ""; it.Score = s - 2;
                scored.Add(it);
            }
            // Jendela yang sedang terbuka (judul tab browser, dokumen, dll.): Enter = pindah ke jendela itu.
            if (q.Length >= 2)
                foreach (WinGroup g in WindowTracker.Groups())
                    foreach (IntPtr h in g.Windows)
                    {
                        string t = WindowTracker.Title(h);
                        if (t.Length == 0) continue;
                        int s = Score(t, null, q);
                        if (s <= 0) continue;
                        SearchItem it = new SearchItem();
                        it.Name = t.Length > 90 ? t.Substring(0, 88) + "…" : t;
                        it.Kind = "Jendela"; it.Detail = "Jendela terbuka";
                        it.Launch = "hwnd:" + h.ToInt64();
                        it.IconKey = WindowTracker.LaunchFor(g.Exe, g.Aumid, h);
                        it.IconWindow = h;
                        it.Score = s - 3;
                        scored.Add(it);
                    }
            if (q.Length >= 2)
                foreach (SearchItem r in Recent())
                {
                    int s = Score(r.Name, null, q);
                    if (s <= 0) continue;
                    r.Score = s - 12;   // app & pengaturan tetap di atas
                    scored.Add(r);
                }
            foreach (string[] sp in settingsPages)
            {
                int s = Score(sp[0], sp[2], q);
                if (s <= 0) continue;
                SearchItem it = new SearchItem();
                it.Name = sp[0]; it.Launch = sp[1]; it.Kind = "Pengaturan"; it.Glyph = ""; it.Score = s - 5;
                scored.Add(it);
            }
            scored.Sort(delegate (SearchItem x, SearchItem y)
            {
                int c = y.Score.CompareTo(x.Score);
                return c != 0 ? c : string.Compare(x.Name, y.Name, StringComparison.OrdinalIgnoreCase);
            });
            for (int i = 0; i < scored.Count && result.Count < max - 1; i++) result.Add(scored[i]);

            SearchItem web = new SearchItem();
            web.Name = "Cari “" + query.Trim() + "” di web";
            web.Kind = "Web"; web.Glyph = "";
            web.Launch = "https://www.google.com/search?q=" + Uri.EscapeDataString(query.Trim());
            result.Add(web);
            return result;
        }

        // awalan nama > awal kata > singkatan > kata kunci > mengandung
        static int Score(string name, string keywords, string q)
        {
            string n = name.ToLowerInvariant();
            if (n.StartsWith(q)) return 100;
            string[] words = n.Split(new[] { ' ', '-', '_', '.', '&', '(' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (string w in words) if (w.StartsWith(q)) return 80;
            if (q.Length >= 2)
            {
                string acr = "";
                foreach (string w in words) acr += w[0];
                if (acr.StartsWith(q)) return 60;
            }
            if (keywords != null)
                foreach (string k in keywords.Split(' ')) if (k.StartsWith(q)) return 55;
            if (q.Length >= 3 && n.Contains(q)) return 40;
            return 0;
        }

        static string UsagePath { get { return Path.Combine(Settings.Dir, "usage.txt"); } }

        static Dictionary<string, int> Usage()
        {
            if (usage != null) return usage;
            usage = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            try
            {
                if (File.Exists(UsagePath))
                    foreach (string line in File.ReadAllLines(UsagePath))
                    {
                        string[] p = line.Split('\t');
                        int n;
                        if (p.Length == 2 && int.TryParse(p[0], out n)) usage[p[1]] = n;
                    }
            }
            catch { }
            return usage;
        }

        public static void RecordUse(string launch)
        {
            Dictionary<string, int> u = Usage();
            int n;
            u.TryGetValue(launch, out n);
            u[launch] = n + 1;
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                List<string> lines = new List<string>();
                foreach (KeyValuePair<string, int> kv in u) lines.Add(kv.Value + "\t" + kv.Key);
                File.WriteAllLines(UsagePath, lines.ToArray());
            }
            catch { }
        }
    }

    // Kalkulator kecil: + - * x / : % ^ dan kurung; koma atau titik sebagai desimal.
    internal static class Calculator
    {
        public static string TryEval(string input)
        {
            // Batas panjang: parser rekursif; ekspresi raksasa bisa menghabiskan stack dan mematikan wiios.
            if (input == null || input.Length > 120) return null;
            string s = input.Replace(" ", "").Replace(',', '.').Replace('x', '*').Replace('×', '*').Replace(':', '/').Replace('÷', '/');
            if (s.Length < 2) return null;
            bool hasDigit = false, hasOp = false;
            foreach (char c in s)
            {
                if (char.IsDigit(c)) hasDigit = true;
                else if ("+-*/%^()".IndexOf(c) >= 0) { if (c != '(' && c != ')') hasOp = true; }
                else if (c != '.') return null;
            }
            if (!hasDigit || !hasOp) return null;
            try
            {
                int pos = 0;
                double v = Expr(s, ref pos);
                if (pos != s.Length || double.IsNaN(v) || double.IsInfinity(v)) return null;
                return Math.Round(v, 10).ToString("0.##########", CultureInfo.InvariantCulture);
            }
            catch { return null; }
        }

        static double Expr(string s, ref int p)
        {
            double v = Term(s, ref p);
            while (p < s.Length && (s[p] == '+' || s[p] == '-'))
            {
                char op = s[p++];
                double r = Term(s, ref p);
                v = op == '+' ? v + r : v - r;
            }
            return v;
        }

        static double Term(string s, ref int p)
        {
            double v = Power(s, ref p);
            while (p < s.Length && (s[p] == '*' || s[p] == '/' || s[p] == '%'))
            {
                char op = s[p++];
                if (op == '%' && (p >= s.Length || "+-*/)".IndexOf(s[p]) >= 0)) { v = v / 100.0; continue; } // 50% = 0.5
                double r = Power(s, ref p);
                v = op == '*' ? v * r : op == '/' ? v / r : v % r;
            }
            return v;
        }

        static double Power(string s, ref int p)
        {
            double v = Unary(s, ref p);
            if (p < s.Length && s[p] == '^') { p++; v = Math.Pow(v, Power(s, ref p)); }
            return v;
        }

        static double Unary(string s, ref int p)
        {
            if (p < s.Length && s[p] == '-') { p++; return -Unary(s, ref p); }
            if (p < s.Length && s[p] == '+') { p++; return Unary(s, ref p); }
            if (p < s.Length && s[p] == '(')
            {
                p++;
                double v = Expr(s, ref p);
                if (p >= s.Length || s[p] != ')') throw new FormatException();
                p++;
                return v;
            }
            int start = p;
            while (p < s.Length && (char.IsDigit(s[p]) || s[p] == '.')) p++;
            if (start == p) throw new FormatException();
            return double.Parse(s.Substring(start, p - start), CultureInfo.InvariantCulture);
        }
    }
}
