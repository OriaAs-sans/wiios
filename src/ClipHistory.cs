using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Wiios
{
    internal sealed class ClipEntry
    {
        public string Text, Rtf, Html;   // teks (selalu ada untuk item teks); Rtf/Html: format kaya bila ada
        public byte[] Png;                // item gambar: PNG di memori
        public Bitmap Thumb;              // thumbnail kecil untuk daftar
        public int W, H;
        public long Hash;
        public DateTime Time;
        public bool Pinned;
        public bool IsImage { get { return Png != null; } }
    }

    // Riwayat clipboard 2.0 (docs\keamanan\clipboard-2.md). SEMUA hanya di memori: tidak pernah ditulis ke disk,
    // log, atau jaringan. Dipanggil di thread UI oleh Receiver (WM_CLIPBOARDUPDATE). Yang dilewati:
    // format "jangan pantau" (Exclude..., Clipboard Viewer Ignore, CanIncludeInClipboardHistory = 0, CanUploadToCloudClipboard = 0),
    // app yang dikecualikan (pengelola sandi), dan teks yang tampak seperti token/kunci rahasia.
    internal static class ClipHistory
    {
        const int MaxText = 40, MaxPins = 20, MaxChars = 20000, MaxRich = 200000;
        const int MaxImages = 10, MaxPixels = 40000000, MaxImageBytes = 8 * 1024 * 1024;
        const long MaxImageTotal = 20L * 1024 * 1024;

        static readonly List<ClipEntry> entries = new List<ClipEntry>();   // terbaru di indeks 0
        static Timer retry, expire;
        static uint pendingSeq, retrySeq;

        static readonly string[] DefaultExcluded =
        {
            "keepass", "keepassxc", "1password", "bitwarden", "dashlane", "lastpass", "nordpass", "enpass", "keeper", "roboform"
        };

        public static List<ClipEntry> Entries { get { return entries; } }

        [DllImport("user32.dll")] static extern IntPtr GetClipboardOwner();
        [DllImport("user32.dll")] static extern uint GetClipboardSequenceNumber();

        // ---------- pengaturan ----------

        // Dipanggil saat start dan tiap pengaturan dimuat ulang.
        public static void Apply()
        {
            if (!Settings.ClipOn) ClearAll();
            else
            {
                if (!Settings.ClipImages) { entries.RemoveAll(delegate (ClipEntry e) { return e.IsImage; }); GC.Collect(); }
                ExpireNow();
                UpdateExpireTimer();
            }
            Program.SetClipboardWatch(Settings.ClipOn);
        }

        public static void Clear() { entries.RemoveAll(delegate (ClipEntry e) { return !e.Pinned; }); UpdateExpireTimer(); }

        public static void ClearAll() { bool img = entries.Exists(delegate (ClipEntry e) { return e.IsImage; }); entries.Clear(); UpdateExpireTimer(); if (img) GC.Collect(); }

        // Sesi dikunci: item non-pin dibuang (pin ikut bila diminta di Pengaturan).
        public static void OnLock()
        {
            if (Settings.ClipPinLock) ClearAll(); else { Clear(); GC.Collect(); }
        }

        public static void TogglePin(ClipEntry e)
        {
            if (e == null || !entries.Contains(e)) return;
            if (!e.Pinned)
            {
                int pins = 0;
                foreach (ClipEntry x in entries) if (x.Pinned) pins++;
                if (pins >= MaxPins) return;
            }
            e.Pinned = !e.Pinned;
            Trim();
            UpdateExpireTimer();
        }

        public static void Remove(ClipEntry e) { entries.Remove(e); UpdateExpireTimer(); }

        // ---------- membaca ----------

        sealed class Snap
        {
            public string Text, Rtf, Html;
            public byte[] Png;
            public Bitmap Thumb;
            public int W, H;
            public long Hash;
        }

        public static void OnUpdate()
        {
            if (!Settings.ClipOn) return;
            string owner = OwnerExe();
            if (IsExcluded(owner)) return;   // pengelola sandi dan app yang dikecualikan
            Read(true, GetClipboardSequenceNumber());
        }

        static bool busy, pending;

        // Baca clipboard di thread STA latar: GetDataObject bisa menunggu sampai ~1 dtk bila clipboard terkunci,
        // dan di thread UI itu membekukan Dock/menu bar. Hasil dikirim balik ke thread UI lewat SynchronizationContext.
        static void Read(bool mayRetry, uint seq)
        {
            if (busy) { pending = true; pendingSeq = seq; return; }
            busy = true;
            System.Threading.SynchronizationContext ctx = System.Threading.SynchronizationContext.Current;
            bool images = Settings.ClipImages;
            System.Threading.Thread th = new System.Threading.Thread(delegate ()
            {
                Snap s = null; bool failed = false;
                try { s = ReadFiltered(images, seq); if (s != null && GetClipboardSequenceNumber() != seq) s = null; }
                catch { failed = true; }
                System.Threading.SendOrPostCallback done = delegate (object o)
                {
                    busy = false;
                    if (failed) { if (mayRetry) ScheduleRetry(seq); }
                    else if (s != null && Settings.ClipOn) AddEntry(s);
                    if (pending) { pending = false; Read(true, pendingSeq); }
                };
                if (ctx != null) ctx.Post(done, null); else done(null);
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }

        static bool FlagIsZero(IDataObject d, string fmt)
        {
            if (!d.GetDataPresent(fmt)) return false;
            MemoryStream ms = d.GetData(fmt) as MemoryStream;
            if (ms == null || ms.Length < 4) return false;
            byte[] b = ms.ToArray();
            return BitConverter.ToInt32(b, 0) == 0;
        }

        // Thread latar. Mengembalikan isi yang boleh disimpan, atau null (ditandai privat / kosong / bukan teks atau gambar).
        static Snap ReadFiltered(bool images, uint seq)
        {
            // Isi clipboard sudah diganti (mis. pengelola sandi menyalin selagi kita membaca): jangan simpan, kabar barunya diproses sendiri.
            if (GetClipboardSequenceNumber() != seq) return null;
            IDataObject d = Clipboard.GetDataObject();
            if (d == null) return null;
            if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return null;
            if (d.GetDataPresent("Clipboard Viewer Ignore")) return null;
            if (FlagIsZero(d, "CanIncludeInClipboardHistory")) return null;
            if (FlagIsZero(d, "CanUploadToCloudClipboard")) return null;

            Snap s = new Snap();
            if (Clipboard.ContainsText())
            {
                string t = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(t)) return null;
                if (t.Length > MaxChars) t = t.Substring(0, MaxChars);
                if (LooksSecret(t)) return null;
                s.Text = t;
                try
                {
                    string rtf = d.GetDataPresent(DataFormats.Rtf) ? d.GetData(DataFormats.Rtf) as string : null;
                    if (rtf != null && rtf.Length <= MaxRich) s.Rtf = rtf;
                    string html = d.GetDataPresent(DataFormats.Html) ? d.GetData(DataFormats.Html) as string : null;
                    if (html != null && html.Length <= MaxRich) s.Html = html;
                }
                catch { s.Rtf = null; s.Html = null; }
                return s;
            }
            if (!images || !Clipboard.ContainsImage()) return null;
            using (Image img = Clipboard.GetImage())
            {
                if (img == null) return null;
                if ((long)img.Width * img.Height > MaxPixels || img.Width < 1 || img.Height < 1) return null;
                using (MemoryStream ms = new MemoryStream())
                {
                    img.Save(ms, ImageFormat.Png);
                    if (ms.Length > MaxImageBytes) return null;
                    s.Png = ms.ToArray();
                }
                s.W = img.Width; s.H = img.Height;
                float k = Math.Min(64f / img.Width, 64f / img.Height);
                if (k > 1f) k = 1f;
                int tw = Math.Max(1, (int)(img.Width * k)), th = Math.Max(1, (int)(img.Height * k));
                Bitmap thumb = new Bitmap(tw, th, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(thumb))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.DrawImage(img, 0, 0, tw, th);
                }
                s.Thumb = thumb;
                ulong h = 1469598103934665603UL;   // FNV-1a
                foreach (byte b in s.Png) { h ^= b; h *= 1099511628211UL; }
                s.Hash = unchecked((long)h);
            }
            return s;
        }

        // Teks yang tampak seperti kata sandi / token / kunci: tidak disimpan. Aturan sederhana, bukan jaminan.
        static bool LooksSecret(string t)
        {
            string s = t.Trim();
            if (s.StartsWith("-----BEGIN", StringComparison.Ordinal)) return true;
            if (s.Length < 20 || s.Length > 4096) return false;
            foreach (char c in s) if (char.IsWhiteSpace(c)) return false;
            string[] prefixes = { "sk-", "ghp_", "gho_", "ghu_", "ghs_", "github_pat_", "AKIA", "xoxb-", "xoxp-", "eyJ", "AIza" };
            foreach (string p in prefixes) if (s.StartsWith(p, StringComparison.Ordinal)) return true;
            if (s.IndexOf("://", StringComparison.Ordinal) >= 0 || s.IndexOf('\\') >= 0 || s.IndexOf('/') >= 0 || s.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) return false;
            bool digit = false, lower = false, upper = false, sym = false;
            foreach (char c in s)
            {
                if (char.IsDigit(c)) digit = true;
                else if (char.IsLower(c)) lower = true;
                else if (char.IsUpper(c)) upper = true;
                else if (c != '-' && c != '_' && c != '.') sym = true;   // pemisah umum di nama file bukan tanda rahasia
            }
            int classes = (digit ? 1 : 0) + (lower ? 1 : 0) + (upper ? 1 : 0) + (sym ? 1 : 0);
            return digit && classes >= 3;
        }

        // ---------- app yang dikecualikan ----------

        static string OwnerExe()
        {
            try
            {
                IntPtr h = GetClipboardOwner();
                if (h == IntPtr.Zero) return null;
                int pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid == 0) return null;
                IntPtr hp = Native.OpenProcess(0x1000, false, pid);
                if (hp == IntPtr.Zero) return null;
                try
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (!Native.QueryFullProcessImageName(hp, 0, sb, ref size)) return null;
                    string n = Path.GetFileNameWithoutExtension(sb.ToString());
                    return n == null ? null : n.ToLowerInvariant();
                }
                finally { Native.CloseHandle(hp); }
            }
            catch { return null; }
        }

        static bool IsExcluded(string exe)
        {
            if (exe == null) return false;
            foreach (string x in DefaultExcluded) if (exe == x) return true;
            foreach (string raw in Settings.ClipExclude.Split(';'))
            {
                string n = raw.Trim().ToLowerInvariant();
                if (n.EndsWith(".exe")) n = n.Substring(0, n.Length - 4);
                if (n.Length > 0 && n == exe) return true;
            }
            return false;
        }

        // ---------- daftar ----------

        // Thread UI: simpan ke daftar di memori.
        static void AddEntry(Snap s)
        {
            for (int i = 0; i < entries.Count; i++)
            {
                ClipEntry o = entries[i];
                bool same = s.Png == null ? (!o.IsImage && o.Text == s.Text) : (o.IsImage && o.Hash == s.Hash);
                if (!same) continue;
                bool wasPinned = o.Pinned;
                entries.RemoveAt(i);
                if (wasPinned) { o.Time = DateTime.Now; entries.Insert(0, o); return; }   // item yang disematkan hanya naik ke atas
                break;
            }
            ClipEntry e = new ClipEntry();
            e.Text = s.Text; e.Rtf = s.Rtf; e.Html = s.Html; e.Png = s.Png; e.Thumb = s.Thumb; e.W = s.W; e.H = s.H; e.Hash = s.Hash;
            e.Time = DateTime.Now;
            entries.Insert(0, e);
            Trim();
            UpdateExpireTimer();
        }

        // Batas jumlah dan ukuran. Item yang disematkan tidak dibuang otomatis (maks 20).
        static void Trim()
        {
            RemoveOldest(delegate (ClipEntry e) { return !e.IsImage; }, delegate { return CountNonPinned(false) > MaxText; });
            bool freed = false;
            while (CountNonPinned(true) > 0 && (CountImages() > MaxImages || ImageBytes() > MaxImageTotal))
            {
                if (!RemoveOldestOne(delegate (ClipEntry e) { return e.IsImage; })) break;
                freed = true;
            }
            if (freed) GC.Collect();
        }

        static int CountNonPinned(bool images) { int n = 0; foreach (ClipEntry e in entries) if (!e.Pinned && e.IsImage == images) n++; return n; }
        static int CountImages() { int n = 0; foreach (ClipEntry e in entries) if (e.IsImage) n++; return n; }
        static long ImageBytes() { long n = 0; foreach (ClipEntry e in entries) if (e.IsImage) n += e.Png.Length; return n; }

        static void RemoveOldest(Predicate<ClipEntry> kind, Func<bool> over)
        {
            while (over()) if (!RemoveOldestOne(kind)) break;
        }

        static bool RemoveOldestOne(Predicate<ClipEntry> kind)
        {
            for (int i = entries.Count - 1; i >= 0; i--)
                if (!entries[i].Pinned && kind(entries[i])) { entries.RemoveAt(i); return true; }
            return false;
        }

        // ---------- batas waktu ----------

        static void ExpireNow()
        {
            int min = Settings.ClipMinutes;
            if (min <= 0) return;
            DateTime cut = DateTime.Now.AddMinutes(-min);
            bool img = false;
            for (int i = entries.Count - 1; i >= 0; i--)
                if (!entries[i].Pinned && entries[i].Time < cut) { if (entries[i].IsImage) img = true; entries.RemoveAt(i); }
            if (img) GC.Collect();
        }

        // Timer 1 menit hanya hidup selama ada item non-pin dan batas waktu menyala.
        static void UpdateExpireTimer()
        {
            bool need = Settings.ClipOn && Settings.ClipMinutes > 0 && entries.Exists(delegate (ClipEntry e) { return !e.Pinned; });
            if (need)
            {
                if (expire == null)
                {
                    expire = new Timer();
                    expire.Interval = 60000;
                    expire.Tick += delegate { ExpireNow(); UpdateExpireTimer(); };
                }
                if (!expire.Enabled) expire.Start();
            }
            else if (expire != null) expire.Stop();
        }

        // Clipboard bisa sedang dikunci aplikasi lain: coba sekali lagi 50 ms kemudian.
        static void ScheduleRetry(uint seq)
        {
            retrySeq = seq;
            if (retry == null)
            {
                retry = new Timer();
                retry.Interval = 50;
                retry.Tick += delegate { retry.Stop(); Read(false, retrySeq); };
            }
            retry.Stop(); retry.Start();
        }

        // ---------- tampilan ----------

        public static string Ago(DateTime t)
        {
            double s = (DateTime.Now - t).TotalSeconds;
            if (s < 60) return "baru saja";
            if (s < 3600) return (int)(s / 60) + " mnt lalu";
            if (s < 86400) return (int)(s / 3600) + " jam lalu";
            return (int)(s / 86400) + " hari lalu";
        }

        // Baris pertama yang berisi, dipotong untuk satu baris hasil pencarian.
        public static string OneLine(string text)
        {
            string line = "";
            foreach (string l in text.Split('\n'))
                if (l.Trim().Length > 0) { line = l.Trim().Replace('\t', ' '); break; }
            if (line.Length > 80) line = line.Substring(0, 80) + "…";
            else if (text.Trim().IndexOf('\n') >= 0) line += " …";
            return line;
        }

        // ---------- tempel ----------

        sealed class OldClip { public string Text; public Bitmap Image; public string[] Files; }

        static MemoryStream Flag(int v) { return new MemoryStream(BitConverter.GetBytes(v)); }

        // Tanda "jangan pantau" untuk isi yang wiios taruh sendiri: tidak masuk riwayat Windows / awan / pemantau lain.
        static void Mark(DataObject d)
        {
            d.SetData("ExcludeClipboardContentFromMonitorProcessing", Flag(1));
            d.SetData("CanIncludeInClipboardHistory", Flag(0));
            d.SetData("CanUploadToCloudClipboard", Flag(0));
        }

        // Salinan isi clipboard sekarang (teks, gambar, atau daftar file saja). null bila kosong, ditandai privat, atau tidak bisa dibaca.
        static OldClip SnapshotCurrent()
        {
            try
            {
                IDataObject d = Clipboard.GetDataObject();
                if (d == null) return null;
                if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing") || d.GetDataPresent("Clipboard Viewer Ignore")
                    || FlagIsZero(d, "CanIncludeInClipboardHistory")) return null;   // rahasia: tidak disalin ke memori kita
                OldClip o = new OldClip();
                if (Clipboard.ContainsFileDropList()) { System.Collections.Specialized.StringCollection fl = Clipboard.GetFileDropList(); o.Files = new string[fl.Count]; fl.CopyTo(o.Files, 0); return o; }
                if (Clipboard.ContainsText()) { o.Text = Clipboard.GetText(); return o; }
                if (Clipboard.ContainsImage()) { using (Image im = Clipboard.GetImage()) { if (im != null) { o.Image = new Bitmap(im); return o; } } }
            }
            catch { }
            return null;
        }

        static void Restore(OldClip o)
        {
            if (o == null) return;
            try
            {
                DataObject d = new DataObject();
                if (o.Files != null) { System.Collections.Specialized.StringCollection fl = new System.Collections.Specialized.StringCollection(); fl.AddRange(o.Files); d.SetFileDropList(fl); }
                else if (o.Text != null) d.SetText(o.Text);
                else if (o.Image != null) d.SetImage(o.Image);
                else return;
                Mark(d);   // sudah ada di riwayat aslinya: jangan tercatat dua kali
                Clipboard.SetDataObject(d, true, 5, 20);
            }
            catch { }
            finally { if (o.Image != null) o.Image.Dispose(); }
        }

        // Taruh item di clipboard; bila paste = true: fokus ke jendela sebelumnya, Ctrl+V, lalu isi clipboard lama dikembalikan.
        public static void Paste(ClipEntry e, IntPtr target, bool paste, bool plain)
        {
            if (e == null) return;
            OldClip old = paste ? SnapshotCurrent() : null;
            try
            {
                DataObject d = new DataObject();
                if (e.IsImage)
                {
                    using (MemoryStream ms = new MemoryStream(e.Png))
                    using (Image src = Image.FromStream(ms))
                        d.SetImage(new Bitmap(src));
                }
                else
                {
                    d.SetText(e.Text);
                    if (!plain && e.Rtf != null) d.SetData(DataFormats.Rtf, e.Rtf);
                    if (!plain && e.Html != null) d.SetData(DataFormats.Html, e.Html);
                }
                if (paste) Mark(d);   // hanya sementara untuk ditempel: jangan masuk riwayat Windows
                Clipboard.SetDataObject(d, true, 5, 20);
            }
            catch { if (old != null && old.Image != null) old.Image.Dispose(); return; }
            if (!paste) return;
            Timer t1 = new Timer();
            t1.Interval = 120;   // beri waktu pencarian hilang dan fokus kembali
            t1.Tick += delegate
            {
                t1.Stop(); t1.Dispose();
                if (target != IntPtr.Zero && Native.IsWindow(target)) WindowTracker.Activate(target);
                Timer t2 = new Timer();
                t2.Interval = 90;
                t2.Tick += delegate
                {
                    t2.Stop(); t2.Dispose();
                    SendCtrlV();
                    Timer t3 = new Timer();
                    t3.Interval = 900;   // beri app yang lambat waktu membaca clipboard dulu
                    t3.Tick += delegate { t3.Stop(); t3.Dispose(); Restore(old); };
                    t3.Start();
                };
                t2.Start();
            };
            t1.Start();
        }

        static void SendCtrlV()
        {
            ushort[] vk = { 0x11, 0x56, 0x56, 0x11 };
            Native.INPUT[] inp = new Native.INPUT[4];
            for (int i = 0; i < 4; i++) { inp[i].type = 1; inp[i].wVk = vk[i]; if (i >= 2) inp[i].dwFlags = 2; }
            Native.SendInput(4, inp, Marshal.SizeOf(typeof(Native.INPUT)));
        }
    }
}
