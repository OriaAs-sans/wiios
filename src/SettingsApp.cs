using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Aplikasi Pengaturan wiios: proses terpisah ("wiios.exe --settings"), jadi tidak memakan RAM wiios saat ditutup.
    // Tiap perubahan langsung disimpan (kunci tampilan saja) lalu wiios yang berjalan diberi tahu untuk memuat ulang.
    internal sealed class SettingsApp : Form
    {
        // ---------- animasi ----------
        static readonly Stopwatch clk = Stopwatch.StartNew();
        static long Now() { return clk.ElapsedMilliseconds; }

        // Nilai yang bergerak dari From ke To dalam Dur ms dengan kurva OutCubic: 1-(1-t)^3.
        sealed class Anim
        {
            public float From, To; public long T0; public int Dur;
            public Anim(float v) { From = To = v; }
            public float Val(long now)
            {
                if (Dur <= 0 || now - T0 >= Dur) return To;
                float t = Math.Max(0f, (now - T0) / (float)Dur), u = 1f - t;
                return From + (To - From) * (1f - u * u * u);
            }
            public bool Active(long now) { return Dur > 0 && now - T0 < Dur; }
            public void Go(float to, int dur, long now) { From = Val(now); To = to; T0 = now; Dur = dur; }
        }

        static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        // ---------- kontrol yang digambar sendiri ----------
        abstract class Ctl
        {
            public string Label, Help;
            public RectangleF R;          // seluruh baris
            public RectangleF Hot;        // area kontrol di kanan
            public float Top, H;          // posisi dan tinggi di dalam isi halaman (tanpa offset gulir)
            public readonly Anim Hov = new Anim(0f);   // sorotan hover kartu
            public abstract void Draw(SettingsApp a, Graphics g);
            public virtual void Click(SettingsApp a, PointF p) { }
            public virtual void Drag(SettingsApp a, PointF p) { }
            public virtual bool Key(SettingsApp a, Keys k) { return false; }
            public virtual bool RowClick { get { return false; } }   // true = seluruh kartu bisa diklik
            public virtual bool Interactive { get { return true; } }
            public virtual bool Wide { get { return false; } }       // true = kontrol di baris kedua kartu
            public bool NeedsWiios;                                   // aksi dikerjakan proses wiios yang berjalan
            public bool NoSave;                                       // aksi langsung, tanpa simpan/muat ulang pengaturan
            public float FixedH;                                      // tinggi tetap dalam DIP (0 = otomatis)
            public virtual bool Bare { get { return false; } }        // true = tanpa kartu dan label (hiasan)
            public string Header;                                     // judul kelompok di hasil pencarian (kontrol pertama tiap halaman)
        }

        sealed class Toggle : Ctl
        {
            public Func<bool> Get; public Action<bool> Set;
            readonly Anim pos = new Anim(-1f);
            public override void Draw(SettingsApp a, Graphics g)
            {
                float s = a.S; bool on = Get(); long now = Now();
                if (pos.To < 0f) { pos.From = pos.To = on ? 1f : 0f; }
                else if ((pos.To > 0.5f) != on) pos.Go(on ? 1f : 0f, 160, now);
                float t = pos.Val(now);
                if (pos.Active(now)) a.animActive = true;
                Hot = new RectangleF(R.Right - 16 * s - 40 * s, R.Y + (R.Height - 22 * s) / 2, 40 * s, 22 * s);
                using (GraphicsPath p = RR(Hot, 11 * s))
                using (SolidBrush b = new SolidBrush(Lerp(a.Rail, Theme.Accent, t))) g.FillPath(b, p);
                float k = 18 * s, x0 = Hot.X + 2 * s, x1 = Hot.Right - k - 2 * s;
                g.FillEllipse(Brushes.White, x0 + (x1 - x0) * t, Hot.Y + 2 * s, k, k);
            }
            void Flip(SettingsApp a)
            {
                bool nv = !Get();
                Set(nv);
                if (NoSave) a.Done(this, nv ? "nyala" : "mati"); else a.Changed(this, nv ? "nyala" : "mati");
            }
            public override void Click(SettingsApp a, PointF p) { Flip(a); }
            public override bool Key(SettingsApp a, Keys k)
            {
                if (k == Keys.Space || k == Keys.Enter) { Flip(a); return true; }
                return false;
            }
            public override bool RowClick { get { return true; } }
        }

        sealed class Slider : Ctl
        {
            public float Min, Max, Step; public Func<float> Get; public Action<float> Set; public Func<float, string> Fmt;
            public override void Draw(SettingsApp a, Graphics g)
            {
                float s = a.S;
                Hot = new RectangleF(R.Right - 16 * s - 240 * s, R.Y, 240 * s, R.Height);
                RectangleF track = new RectangleF(Hot.X, R.Y + R.Height / 2 - 3 * s, 180 * s, 6 * s);
                float t = (Get() - Min) / (Max - Min);
                using (GraphicsPath p = RR(track, 3 * s)) using (SolidBrush b = new SolidBrush(a.Rail)) g.FillPath(b, p);
                using (GraphicsPath p = RR(new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * t), track.Height), 3 * s))
                using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
                float kr = (a.dragging == this || a.hoverCtl == this ? 10 : 9) * s, kx = track.X + track.Width * t;   // kenop 18 -> 20 DIP
                g.FillEllipse(Brushes.White, kx - kr, track.Y + 3 * s - kr, kr * 2, kr * 2);
                using (Pen kp = new Pen(Color.FromArgb(60, 0, 0, 0), Math.Max(1f, s))) g.DrawEllipse(kp, kx - kr, track.Y + 3 * s - kr, kr * 2, kr * 2);
                using (StringFormat f = new StringFormat()) using (SolidBrush tb = new SolidBrush(Theme.Text))
                {
                    f.Alignment = StringAlignment.Far; f.LineAlignment = StringAlignment.Center;
                    g.DrawString(Fmt(Get()), a.body, tb, new RectangleF(track.Right, R.Y, Hot.Right - track.Right, R.Height), f);
                }
            }
            void SetVal(SettingsApp a, float v)
            {
                if (v == Get()) return;
                Set(v); a.Changed(this, Fmt(Get()));
            }
            void SetFrom(SettingsApp a, PointF p)
            {
                float t = Math.Max(0f, Math.Min(1f, (p.X - Hot.X) / (180 * a.S)));
                float v = Min + t * (Max - Min);
                v = (float)Math.Round(v / Step) * Step;
                SetVal(a, Math.Max(Min, Math.Min(Max, v)));
            }
            public override void Click(SettingsApp a, PointF p) { SetFrom(a, p); }
            public override void Drag(SettingsApp a, PointF p) { SetFrom(a, p); }
            public override bool Key(SettingsApp a, Keys k)
            {
                float v = Get();
                if (k == Keys.Left) v -= Step;
                else if (k == Keys.Right) v += Step;
                else if (k == Keys.PageUp) v += Step * 5;
                else if (k == Keys.PageDown) v -= Step * 5;
                else if (k == Keys.Home) v = Min;
                else if (k == Keys.End) v = Max;
                else return false;
                SetVal(a, Math.Max(Min, Math.Min(Max, v)));
                return true;
            }
        }

        sealed class Segmented : Ctl
        {
            public string[] Options; public Func<int> Get; public Action<int> Set;
            public bool ForceWide;
            readonly Anim pos = new Anim(-1f);
            float segW;
            public override bool Wide { get { return ForceWide || Options.Length > 3; } }
            public override void Draw(SettingsApp a, Graphics g)
            {
                float s = a.S, h = 28 * s;
                int n = Options.Length;
                segW = 78 * s;
                foreach (string o in Options) segW = Math.Max(segW, g.MeasureString(o, a.small).Width + 20 * s);
                if (Wide) segW = Math.Min(segW, (R.Width - 32 * s) / n);
                if (Wide) Hot = new RectangleF(R.X + 16 * s, R.Bottom - 10 * s - h, segW * n, h);   // baris kedua kartu
                else Hot = new RectangleF(R.Right - 16 * s - segW * n, R.Y + (R.Height - h) / 2, segW * n, h);
                int cur = Get(); long now = Now();
                if (pos.To < 0f) { pos.From = pos.To = cur; }
                else if ((int)pos.To != cur) pos.Go(cur, 180, now);
                float pv = pos.Val(now);
                if (pos.Active(now)) a.animActive = true;
                using (GraphicsPath p = RR(Hot, 8 * s)) using (SolidBrush b = new SolidBrush(a.Rail)) g.FillPath(b, p);
                RectangleF hl = new RectangleF(Hot.X + pv * segW + 2 * s, Hot.Y + 2 * s, segW - 4 * s, h - 4 * s);
                using (GraphicsPath p = RR(hl, 6 * s)) using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
                using (StringFormat f = new StringFormat())
                {
                    f.Alignment = StringAlignment.Center; f.LineAlignment = StringAlignment.Center;
                    for (int i = 0; i < n; i++)
                    {
                        RectangleF r = new RectangleF(Hot.X + i * segW, Hot.Y, segW, h);
                        float near = 1f - Math.Min(1f, Math.Abs(pv - i));
                        using (SolidBrush tb = new SolidBrush(Lerp(Theme.Text, Color.White, near)))
                            g.DrawString(Options[i], a.small, tb, r, f);
                    }
                }
            }
            public override void Click(SettingsApp a, PointF p)
            {
                if (segW <= 0) return;
                int i = (int)((p.X - Hot.X) / segW);
                if (i >= 0 && i < Options.Length && i != Get()) { Set(i); a.Changed(this, Options[i]); }
            }
            public override bool Key(SettingsApp a, Keys k)
            {
                if (k == Keys.Left || k == Keys.Right)
                {
                    int i = Math.Max(0, Math.Min(Options.Length - 1, Get() + (k == Keys.Right ? 1 : -1)));
                    if (i != Get()) { Set(i); a.Changed(this, Options[i]); }
                    return true;
                }
                return false;
            }
        }

        sealed class Btn : Ctl
        {
            public string Text; public Action Act;
            public override void Draw(SettingsApp a, Graphics g)
            {
                float s = a.S;
                SizeF ts = g.MeasureString(Text, a.small);
                float w = ts.Width + 28 * s, h = 30 * s;
                Hot = new RectangleF(R.Right - 16 * s - w, R.Y + (R.Height - h) / 2, w, h);
                Color fill = a.pressedCtl == this ? a.ButtonPressed : a.hoverCtl == this ? a.ButtonHover : a.ButtonFill;
                using (GraphicsPath p = RR(Hot, 8 * s)) using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                using (StringFormat f = new StringFormat()) using (SolidBrush tb = new SolidBrush(Theme.Text))
                {
                    f.Alignment = StringAlignment.Center; f.LineAlignment = StringAlignment.Center;
                    g.DrawString(Text, a.small, tb, Hot, f);
                }
            }
            public override void Click(SettingsApp a, PointF p) { a.Run(this); }
            public override bool Key(SettingsApp a, Keys k) { if (k == Keys.Space || k == Keys.Enter) { a.Run(this); return true; } return false; }
        }

        sealed class Info : Ctl
        {
            public Func<string> Value;
            public override void Draw(SettingsApp a, Graphics g)
            {
                using (StringFormat f = new StringFormat()) using (SolidBrush tb = new SolidBrush(a.Sub))
                {
                    f.Alignment = StringAlignment.Far; f.LineAlignment = StringAlignment.Center;
                    g.DrawString(Value(), a.body, tb, new RectangleF(R.X, R.Y, R.Width - 16 * a.S, R.Height), f);
                }
                Hot = RectangleF.Empty;
            }
            public override bool Interactive { get { return false; } }
        }

        // Logo dan nama di halaman Tentang. Logo digambar oleh kelas Logo.
        sealed class Brand : Ctl
        {
            public override bool Bare { get { return true; } }
            public override bool Interactive { get { return false; } }
            public override void Draw(SettingsApp a, Graphics g)
            {
                float s = a.S, sz = 64 * s;
                Hot = RectangleF.Empty;
                Logo.Draw(g, new RectangleF(R.X + (R.Width - sz) / 2, R.Y + 8 * s, sz, sz));
                using (StringFormat f = new StringFormat()) using (SolidBrush tb = new SolidBrush(Theme.Text))
                {
                    f.Alignment = StringAlignment.Center; f.LineAlignment = StringAlignment.Center;
                    g.DrawString("wiios", a.title, tb, new RectangleF(R.X, R.Y + 8 * s + sz + 4 * s, R.Width, 32 * s), f);
                }
            }
        }

        sealed class Page { public string Name, Glyph; public List<Ctl> Ctls = new List<Ctl>(); public RectangleF Nav; }

        // ---------- keadaan ----------
        public float S = 1f;
        Font title, body, small, glyph, navFont, navBold;
        readonly List<Page> pages = new List<Page>();
        int page, focus = -1;          // focus: -1 = sidebar, -2 = tombol banner, -3 = kotak cari, selain itu indeks kontrol di halaman
        bool keyboardUsed;             // cincin fokus hanya tampil setelah keyboard dipakai (klik mouse tidak)
        Ctl dragging, hoverCtl, pressedCtl;
        int hoverNav = -1;
        bool wiiosRunning = true;
        string toast;
        RectangleF bannerBtn;
        float scroll, contentH;        // offset gulir isi halaman dan tinggi seluruh isi (piksel)
        bool animActive;               // diisi saat menggambar: masih ada animasi berjalan
        string ramText = "";           // cache memori wiios, diperbarui statusTimer saat halaman Tentang tampil
        int pollLeft;                  // sisa pengecekan status setelah tombol "Jalankan wiios"
        string query = "";             // teks kotak cari; tidak kosong = mode cari
        bool caretOn = true;
        RectangleF searchBox;
        readonly List<Ctl> results = new List<Ctl>();
        readonly Timer caretTimer = new Timer();
        static string startPage;       // argumen halaman: "wiios.exe --settings notch"
        readonly Timer toastTimer = new Timer();
        readonly Timer saveTimer = new Timer(), statusTimer = new Timer();
        readonly VTimer animTimer = new VTimer();   // selaras layar; hidup hanya selama ada animasi (diatur di OnPaint)
        readonly Anim scrollA = new Anim(0f);       // gulir halus: target roda mouse dikejar 120 ms OutCubic
        readonly Anim pageA = new Anim(1f);         // ganti halaman: isi memudar masuk 140 ms sambil naik 8 DIP
        const int ScrollMs = 120, PageMs = 140;
        static readonly StringFormat OneFmt = MakeOneFmt();
        static StringFormat MakeOneFmt()
        {
            StringFormat f = new StringFormat(StringFormatFlags.NoWrap);
            f.LineAlignment = StringAlignment.Center; f.Trimming = StringTrimming.EllipsisCharacter;
            return f;
        }

        Color Rail { get { return Theme.Dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(45, 0, 0, 0); } }
        Color Sub { get { return Theme.Dark ? Color.FromArgb(190, 255, 255, 255) : Color.FromArgb(165, 0, 0, 0); } }
        Color Card { get { return Theme.Dark ? Color.FromArgb(255, 43, 43, 47) : Color.FromArgb(255, 255, 255, 255); } }
        Color ButtonFill { get { return Theme.Dark ? Color.FromArgb(255, 62, 62, 68) : Color.FromArgb(255, 232, 232, 236); } }
        Color ButtonHover { get { return Theme.Dark ? Color.FromArgb(255, 76, 76, 84) : Color.FromArgb(255, 220, 220, 226); } }
        Color ButtonPressed { get { return Theme.Dark ? Color.FromArgb(255, 54, 54, 60) : Color.FromArgb(255, 205, 205, 212); } }
        Color CardHover { get { return Theme.Dark ? Color.FromArgb(255, 50, 50, 55) : Color.FromArgb(255, 248, 248, 250); } }
        Color Back { get { return Theme.Dark ? Color.FromArgb(255, 30, 30, 33) : Color.FromArgb(255, 242, 242, 245); } }
        Color Side { get { return Theme.Dark ? Color.FromArgb(255, 36, 36, 40) : Color.FromArgb(255, 233, 233, 238); } }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public SettingsApp()
        {
            Text = "Pengaturan wiios";
            DoubleBuffered = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.CenterScreen;
            MinimizeBox = true; MaximizeBox = false;
            FormBorderStyle = FormBorderStyle.FixedSingle;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            try { Icon li = Logo.AppIcon(); if (li != null) Icon = li; } catch { }
            // Throttle: simpan paling lama 80 ms setelah perubahan pertama, jadi Dock ikut berubah selagi slider digeser.
            saveTimer.Interval = 80;
            saveTimer.Tick += delegate { saveTimer.Stop(); FlushSave(); };
            // Hidup hanya saat halaman Tentang tampil (atau sebentar setelah "Jalankan wiios").
            statusTimer.Interval = 2000;
            statusTimer.Tick += delegate
            {
                bool run = WiiosRunning(), about = IsAbout(), dirty = run != wiiosRunning;
                wiiosRunning = run;
                if (about) { string r = MainRam(); if (r != ramText) { ramText = r; dirty = true; } }
                if (pollLeft > 0) pollLeft--;
                if (!about && pollLeft <= 0) statusTimer.Stop();
                if (dirty) Invalidate();
            };
            // Hidup hanya selama ada animasi (diatur di OnPaint). Update: gambar di frame ini juga, bukan menunggu WM_PAINT.
            animTimer.Tick += delegate { Invalidate(); Update(); };
            caretTimer.Interval = 530;
            caretTimer.Tick += delegate { caretOn = !caretOn; Invalidate(Rectangle.Ceiling(searchBox)); };
            toastTimer.Interval = 1600;
            toastTimer.Tick += delegate { toastTimer.Stop(); toast = null; Invalidate(); };
            wiiosRunning = WiiosRunning();
            BuildPages();
            if (startPage != null)
                for (int i = 0; i < pages.Count; i++)
                    if (string.Equals(pages[i].Name, startPage, StringComparison.OrdinalIgnoreCase)) page = i;
            if (IsAbout()) ramText = MainRam();
            SyncStatusTimer();
        }

        bool IsAbout() { return pages[page].Name == "Tentang"; }

        void SyncStatusTimer()
        {
            if (IsAbout() || pollLeft > 0) { if (!statusTimer.Enabled) statusTimer.Start(); }
            else statusTimer.Stop();
        }

        void SetPage(int i)
        {
            bool changed = i != page || query.Length > 0;
            page = i; focus = -1; query = ""; results.Clear(); hoverCtl = null; pressedCtl = null; dragging = null; scroll = 0;
            StopScrollAnim();
            if (changed) { pageA.From = 0f; pageA.To = 1f; pageA.T0 = Now(); pageA.Dur = PageMs; }
            if (IsAbout()) ramText = MainRam();
            SyncStatusTimer();
            Invalidate();
        }

        // Perubahan yang masih menunggu throttle disimpan dulu (sebelum ekspor/impor preset).
        void FlushPending() { if (saveTimer.Enabled) { saveTimer.Stop(); FlushSave(); } }

        void FlushSave()
        {
            if (Settings.SaveUi()) Notify(1);
            else ShowToast("Gagal menyimpan: " + Settings.LastError);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            uint dpi = 96;
            try { dpi = Native.GetDpiForWindow(Handle); } catch { }
            S = (dpi == 0 ? 96 : dpi) / 96f;   // DeviceDpi WinForms 4.8 tidak selalu benar tanpa app.config khusus
            MakeFonts();
            Rectangle wa0 = Screen.FromHandle(Handle).WorkingArea;
            ClientSize = new Size(Math.Min((int)(780 * S), wa0.Width - 40), Math.Min((int)(600 * S), wa0.Height - 60));
            // CenterScreen dihitung sebelum ukuran akhir diketahui: tengahkan ulang supaya tidak terpotong layar.
            Rectangle wa = Screen.FromHandle(Handle).WorkingArea;
            Location = new Point(wa.X + Math.Max(0, (wa.Width - Width) / 2), wa.Y + Math.Max(0, (wa.Height - Height) / 2));
            int dark = Theme.Dark ? 1 : 0;
            try { DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }   // bilah judul gelap (resmi)
        }

        protected override void OnDpiChanged(DpiChangedEventArgs e)
        {
            base.OnDpiChanged(e);
            S = e.DeviceDpiNew / 96f;
            MakeFonts();
            Rectangle wa = Screen.FromHandle(Handle).WorkingArea;   // ikut skala layar baru, tapi tidak lebih besar dari layar
            ClientSize = new Size(Math.Min((int)(780 * S), wa.Width - 40), Math.Min((int)(600 * S), wa.Height - 60));
            Invalidate();
        }

        // Nilai yang diubah dari menu proses utama (mis. sembunyikan taskbar) terlihat saat jendela diaktifkan lagi.
        protected override void OnActivated(EventArgs e)
        {
            base.OnActivated(e);
            if (!saveTimer.Enabled) { Settings.Load(); Invalidate(); }
        }

        void MakeFonts()
        {
            if (title != null) { title.Dispose(); body.Dispose(); small.Dispose(); glyph.Dispose(); navFont.Dispose(); navBold.Dispose(); }
            title = new Font("Segoe UI Semibold", 20f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            body = new Font("Segoe UI", 13.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            small = new Font("Segoe UI", 12.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            navFont = new Font("Segoe UI", 13.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            navBold = new Font("Segoe UI Semibold", 13.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            glyph = new Font(Glyphs.Family, 15f * S, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        // Pesan ke wiios yang berjalan: 1 = muat ulang pengaturan, 2 = rapikan desktop, 3 = kembalikan desktop,
        // 4 = ambil ulang pin taskbar, 5 = (lama) edit daftar dock, 6 = pasang lagi semua folder ke dock, 7 = muat ulang daftar Dock dari pins.txt, 8 = tampilkan panduan singkat. Hanya proses wiios yang mengenali pesan ini.
        static void Notify(int code)
        {
            Receiver.Send(code);   // langsung ke jendela penerima wiios (siaran tidak andal sampai)
        }

        // Perubahan kontrol: simpan (throttle 80 ms) dan tampilkan "<Label>: <nilai>".
        void Changed(Ctl c, string value)
        {
            if (!saveTimer.Enabled) saveTimer.Start();
            ShowToast(wiiosRunning ? c.Label + ": " + value : "Tersimpan, berlaku saat wiios berjalan");
        }

        // Aksi langsung tanpa simpan pengaturan.
        void Done(Ctl c, string value) { ShowToast(c.Label + ": " + value); Invalidate(); }

        void ShowToast(string t) { toast = t; toastTimer.Stop(); toastTimer.Start(); Invalidate(); }

        // wiios utama memegang mutex ini selama berjalan (tanpa memindai daftar proses).
        static bool WiiosRunning()
        {
            System.Threading.Mutex m;
            if (!System.Threading.Mutex.TryOpenExisting(@"Local\wiios.SingleInstance", out m)) return false;
            m.Dispose();
            return true;
        }

        void Run(Btn b)
        {
            if (b.NeedsWiios && !WiiosRunning())
            {
                wiiosRunning = false;
                ShowToast("Jalankan wiios dulu (tombol di atas), lalu coba lagi");
                return;
            }
            b.Act();
            Invalidate();
        }

        static void StartWiios()
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath);
                psi.UseShellExecute = false;
                using (Process.Start(psi)) { }
            }
            catch { }
        }

        void BuildPages()
        {
            Page dock = AddPage("Dock", "");
            dock.Ctls.Add(new Slider { Label = "Ukuran ikon", Min = 32, Max = 96, Step = 4, Get = () => Settings.IconSize, Set = v => { Settings.IconSize = (int)v; Settings.MarkUi("iconSize"); }, Fmt = v => (int)v + " px" });
            dock.Ctls.Add(new Slider { Label = "Pembesaran saat kursor lewat", Help = "1,0x berarti tanpa efek zoom.", Min = 1f, Max = 2f, Step = 0.1f, Get = () => Settings.Magnify, Set = v => { Settings.Magnify = v; Settings.MarkUi("magnify"); }, Fmt = v => v.ToString("0.0") + "x" });
            dock.Ctls.Add(new Segmented { Label = "Sembunyikan Dock", Help = "Pintar: menyingkir saat tertimpa jendela, muncul saat kursor ke tepi bawah.", Options = new[] { "Pintar", "Selalu", "Tidak" },
                Get = () => Settings.DockAutohide == "always" ? 1 : Settings.DockAutohide == "never" ? 2 : 0,
                Set = i => { Settings.DockAutohide = i == 1 ? "always" : i == 2 ? "never" : "smart"; Settings.MarkUi("dockAutohide"); } });
            dock.Ctls.Add(new Btn { Label = "Daftar app di Dock", Help = "Cara cepat: seret app ke Dock, atau klik kanan ikon di Dock.", Text = "Edit daftar…", Act = () => DockEditor.Open(this) });
            dock.Ctls.Add(new Toggle { Label = "Animasi jendela ke Dock", Help = "Jendela mengecil ke ikonnya di Dock saat di-minimize dan keluar lagi saat dipulihkan. Animasi minimize bawaan Windows dimatikan selama ini menyala dan dikembalikan saat dimatikan.", Get = () => Settings.WindowFx, Set = v => { Settings.WindowFx = v; Settings.MarkUi("windowFx"); } });
            dock.Ctls.Add(new Toggle { Label = "Pratinjau jendela", Help = "Arahkan kursor ke ikon app yang terbuka untuk melihat jendelanya. Klik pratinjau untuk pindah ke jendela itu.", Get = () => Settings.DockPreview, Set = v => { Settings.DockPreview = v; Settings.MarkUi("dockPreview"); } });
            dock.Ctls.Add(new Toggle { Label = "Di semua monitor", Help = "Menu bar dan Dock juga muncul di monitor lain. Tiap Dock menandai app yang jendelanya ada di monitor itu.", Get = () => Settings.AllMonitors, Set = v => { Settings.AllMonitors = v; Settings.MarkUi("allMonitors"); } });
            dock.Ctls.Add(new Btn { Label = "Pin dari taskbar Windows", Text = "Ambil ulang", Act = () => Notify(4), NeedsWiios = true });

            Page notch = AddPage("Notch", "\uE7F4");
            notch.Ctls.Add(new Toggle { Label = "Notch di tengah atas", Help = "Lagu yang diputar, tombol putar/lanjut, dan timer fokus. Arahkan kursor ke notch.", Get = () => Settings.ShowNotch, Set = v => { Settings.ShowNotch = v; Settings.MarkUi("showNotch"); } });
            notch.Ctls.Add(new Segmented { Label = "Saat lagu dijeda", Help = "Berapa lama notch tetap tampil setelah lagu dijeda.", ForceWide = true, Options = new[] { "Sembunyi 30 dtk", "Tetap tampil", "Langsung sembunyi" },
                Get = () => Settings.NotchPause == "keep" ? 1 : Settings.NotchPause == "now" ? 2 : 0,
                Set = i => { Settings.NotchPause = i == 1 ? "keep" : i == 2 ? "now" : "30s"; Settings.MarkUi("notchPause"); } });
            notch.Ctls.Add(new Toggle { Label = "Panel lengkap", Help = "Notch lebar berisi tab Musik, Kalender, Catatan, dan Pintasan cepat.", Get = () => Settings.NotchHome, Set = v => { Settings.NotchHome = v; Settings.MarkUi("notchHome"); } });
            notch.Ctls.Add(new Toggle { Label = "Intip lagu baru", Help = "Notch muncul sebentar saat lagu berganti", Get = () => Settings.NotchPeek, Set = v => { Settings.NotchPeek = v; Settings.MarkUi("notchPeek"); } });
            notch.Ctls.Add(new Toggle { Label = "Volume dan kecerahan", Help = "Notch menampilkan level saat volume atau kecerahan diubah", Get = () => Settings.NotchOsd, Set = v => { Settings.NotchOsd = v; Settings.MarkUi("notchOsd"); } });
            notch.Ctls.Add(new Toggle { Label = "Ikuti monitor aktif", Help = "Notch pindah ke layar tempat jendela aktif berada", Get = () => Settings.NotchFollow, Set = v => { Settings.NotchFollow = v; Settings.MarkUi("notchFollow"); } });
            notch.Ctls.Add(new Toggle { Label = "Gelombang animasi", Help = "Matikan untuk menghemat CPU", Get = () => Settings.NotchBars, Set = v => { Settings.NotchBars = v; Settings.MarkUi("notchBars"); } });

            notch.Ctls.Add(new Segmented { Label = "Buka notch dengan", Help = "Cara notch melebar untuk menampilkan kontrol.", Options = new[] { "Arahkan kursor", "Klik" },
                Get = () => Settings.NotchOpen == "click" ? 1 : 0,
                Set = i => { Settings.NotchOpen = i == 1 ? "click" : "hover"; Settings.MarkUi("notchOpen"); } });
            notch.Ctls.Add(new Toggle { Label = "Rak file", Help = "Seret file ke notch untuk ditaruh sementara, lalu seret keluar saat perlu", Get = () => Settings.NotchShelf, Set = v => { Settings.NotchShelf = v; Settings.MarkUi("notchShelf"); } });
            notch.Ctls.Add(new Toggle { Label = "Penanda mikrofon dan kamera", Help = "Titik oranye saat mikrofon dipakai, hijau saat kamera dipakai", Get = () => Settings.NotchPrivacy, Set = v => { Settings.NotchPrivacy = v; Settings.MarkUi("notchPrivacy"); } });
            notch.Ctls.Add(new Toggle { Label = "Intip baterai saat mengisi", Help = "Notch menampilkan persen baterai saat charger dicolok atau dicabut", Get = () => Settings.NotchCharge, Set = v => { Settings.NotchCharge = v; Settings.MarkUi("notchCharge"); } });

            Page bar = AddPage("Menu bar", "");
            bar.Ctls.Add(new Toggle { Label = "Tampilkan persen baterai", Get = () => Settings.ShowBatteryPercent, Set = v => { Settings.ShowBatteryPercent = v; Settings.MarkUi("showBatteryPercent"); } });
            bar.Ctls.Add(new Toggle { Label = "Tampilkan tanggal di jam", Get = () => Settings.ShowDate, Set = v => { Settings.ShowDate = v; Settings.MarkUi("showDate"); } });
            bar.Ctls.Add(new Toggle { Label = "Tombol ikon tray", Help = "Menampilkan ikon tray (Laragon, Discord, dll.) saat taskbar disembunyikan.", Get = () => Settings.ShowTray, Set = v => { Settings.ShowTray = v; Settings.MarkUi("showTray"); } });
            bar.Ctls.Add(new Toggle { Label = "Ikon tray di menu bar (eksperimen)", Help = "Saat taskbar disembunyikan, ikon tray (Discord, dll.) tampil langsung di menu bar. Klik dan klik kanan diteruskan ke app-nya. Matikan bila ada ikon yang tidak bereaksi.", Get = () => Settings.TrayIcons, Set = v => { Settings.TrayIcons = v; Settings.MarkUi("trayIcons"); } });
            bar.Ctls.Add(Corner("Sudut kiri atas", "Dorong kursor ke pojok kiri atas.", () => Settings.HotCornerLeft, v => { Settings.HotCornerLeft = v; Settings.MarkUi("hotCornerLeft"); }));
            bar.Ctls.Add(Corner("Sudut kanan atas", "Dorong kursor ke pojok kanan atas.", () => Settings.HotCornerRight, v => { Settings.HotCornerRight = v; Settings.MarkUi("hotCornerRight"); }));

            Page fokus = AddPage("Fokus & daya", "\uE7E8");
            fokus.Ctls.Add(new Toggle { Label = "Mode senyap otomatis", Help = "Saat app layar penuh, game, presentasi, atau Jangan ganggu aktif: notch tidak mengintip, ikon Dock tidak memantul, gelombang dan efek jendela berhenti.", Get = () => Settings.QuietAuto, Set = v => { Settings.QuietAuto = v; Settings.MarkUi("quietAuto"); } });
            fokus.Ctls.Add(new Toggle { Label = "Hemat saat Penghemat baterai menyala", Help = "Zoom Dock, animasi genie, dan gelombang notch dimatikan sementara. Kembali normal saat Penghemat baterai Windows mati.", Get = () => Settings.QuietPower, Set = v => { Settings.QuietPower = v; Settings.MarkUi("quietPower"); } });
            fokus.Ctls.Add(new Toggle { Label = "Sembunyikan panel wiios dari tangkap layar", Help = "Pencarian (termasuk clipboard), notch, dan jendela wiios lain tidak terlihat di rekaman layar dan screen share. Menu bar dan Dock tetap terlihat.", Get = () => Settings.HideFromCapture, Set = v => { Settings.HideFromCapture = v; Settings.MarkUi("hideFromCapture"); } });
            fokus.Ctls.Add(new Toggle { Label = "Jaga layar menyala saat charger dicolok", Help = "Layar tidak padam selama laptop tersambung ke listrik.", Get = () => Settings.AwakeCharger, Set = v => { Settings.AwakeCharger = v; Settings.MarkUi("awakeCharger"); } });
            Btn awApps = new Btn { Label = "Jaga layar menyala selama app ini berjalan", Help = "Nama exe dipisah titik koma (contoh: vlc.exe;obs64.exe). Kosong = mati.", Text = "Edit…" };
            awApps.Act = () =>
            {
                string r = AskText(this, "Jaga layar menyala", "Nama exe dipisah titik koma. Selama salah satunya berjalan, layar tidak padam.", Settings.AwakeApps);
                if (r == null) return;
                Settings.AwakeApps = Settings.CleanList(r.Trim(), ';', 300);
                Settings.MarkUi("awakeApps");
                Changed(awApps, "disimpan");
            };
            fokus.Ctls.Add(awApps);
            fokus.Ctls.Add(new Info { Label = "App yang dipantau", Value = () => Settings.AwakeApps.Length == 0 ? "Tidak ada" : Settings.AwakeApps });
            Btn awTime = new Btn { Label = "Jaga layar menyala pada jam tertentu", Help = "Tiap hari dari jam sampai jam (contoh: 08:00 sampai 17:00). Kosongkan untuk mematikan.", Text = "Atur…" };
            awTime.Act = () =>
            {
                string r = AskText(this, "Jam jaga layar", "Tulis \"dari-sampai\" dengan jam 24 jam, contoh: 08:00-17:00. Kosongkan untuk mematikan.", Settings.AwakeFrom.Length == 0 ? "" : Settings.AwakeFrom + "-" + Settings.AwakeTo);
                if (r == null) return;
                string[] p = r.Trim().Split('-');
                string a = p.Length == 2 ? Settings.CleanTime(p[0]) : "", b = p.Length == 2 ? Settings.CleanTime(p[1]) : "";
                if (a.Length == 0 || b.Length == 0) { a = ""; b = ""; }
                Settings.AwakeFrom = a; Settings.AwakeTo = b;
                Settings.MarkUi("awakeFrom"); Settings.MarkUi("awakeTo");
                Changed(awTime, a.Length == 0 ? "mati" : a + " sampai " + b);
            };
            fokus.Ctls.Add(awTime);
            fokus.Ctls.Add(new Info { Label = "Jam saat ini", Value = () => Settings.AwakeFrom.Length == 0 ? "Mati" : Settings.AwakeFrom + " sampai " + Settings.AwakeTo });
            fokus.Ctls.Add(new Toggle { Label = "Zona snap saat menyeret jendela", Help = "Seret jendela sambil menahan Shift: tepi kiri/kanan = setengah, pojok = seperempat, atas = penuh, bawah = sepertiga. Lepas untuk menaruh.", Get = () => Settings.SnapOn, Set = v => { Settings.SnapOn = v; Settings.MarkUi("snapOn"); } });
            fokus.Ctls.Add(new Slider { Label = "Celah antar jendela", Help = "Dipakai zona snap dan perintah tata jendela.", Min = 0, Max = 16, Step = 2, Get = () => Settings.SnapGap, Set = v => { Settings.SnapGap = (int)v; Settings.MarkUi("snapGap"); }, Fmt = v => (int)v + " px" });
            fokus.Ctls.Add(new Toggle { Label = "Perintah tata jendela", Help = "Ketik tata jendela di pencarian: dua kolom, tiga, empat, dan kembalikan ukuran sebelumnya.", Get = () => Settings.ArrangeOn, Set = v => { Settings.ArrangeOn = v; Settings.MarkUi("arrangeOn"); } });
            fokus.Ctls.Add(new Info { Label = "Yang dibaca", Help = "Hanya status layar penuh dan daya dari Windows. wiios tidak mengubah Penghemat baterai atau Jangan ganggu.", Value = () => "Hanya baca" });

            Page mission = AddPage("Mission Control", "\uE7C4");
            mission.Ctls.Add(new Toggle { Label = "Mission Control", Help = "Semua jendela tampil mengecil dalam kisi. Klik untuk pindah, Esc untuk menutup.", Get = () => Settings.MissionOn, Set = v => { Settings.MissionOn = v; Settings.MarkUi("missionOn"); } });
            mission.Ctls.Add(new Toggle { Label = "Pintasan keyboard", Help = "Ctrl + Alt + Bawah untuk semua jendela, Ctrl + Alt + Shift + Bawah untuk jendela app aktif. Matikan bila bentrok dengan app lain.", Get = () => Settings.MissionKeys, Set = v => { Settings.MissionKeys = v; Settings.MarkUi("missionKeys"); } });
            mission.Ctls.Add(new Toggle { Label = "Pengalih jendela", Help = "Pratinjau semua jendela dengan kotak cari. Ketik untuk menyaring, Enter untuk pindah.", Get = () => Settings.SwitcherOn, Set = v => { Settings.SwitcherOn = v; Settings.MarkUi("switcherOn"); } });
            mission.Ctls.Add(new Toggle { Label = "Pintasan pengalih jendela", Help = "Ctrl + Alt + W. Matikan bila bentrok dengan app lain.", Get = () => Settings.SwitcherKeys, Set = v => { Settings.SwitcherKeys = v; Settings.MarkUi("switcherKeys"); } });
            mission.Ctls.Add(new Toggle { Label = "Pindah app langsung (tanpa memilih)", Help = "Ctrl + Alt + Shift + Kanan = app berikutnya, + Kiri = sebelumnya, urutannya tetap seperti Space di macOS. Untuk geser tiga jari: Pengaturan Windows > Touchpad > Gestur lanjutan > geser tiga jari kiri/kanan > Pintasan khusus, lalu rekam pintasan itu.", Get = () => Settings.StepKeys, Set = v => { Settings.StepKeys = v; Settings.MarkUi("stepKeys"); } });
            mission.Ctls.Add(new Info { Label = "Sudut layar", Help = "Pilih Mission Control atau Jendela app ini di Menu bar > Sudut layar.", Value = () => "Menu bar" });

            Page clip = AddPage("Clipboard", "\uE8C8");
            clip.Ctls.Add(new Toggle { Label = "Riwayat clipboard", Help = "Ketik clip di pencarian. Hanya di memori: tidak pernah ditulis ke disk atau dikirim ke luar PC. Item yang ditandai pribadi oleh app (mis. pengelola sandi) dilewati.", Get = () => Settings.ClipOn, Set = v => { Settings.ClipOn = v; Settings.MarkUi("clipOn"); } });
            clip.Ctls.Add(new Toggle { Label = "Simpan gambar", Help = "Maksimum 10 gambar atau 20 MB, hanya di memori.", Get = () => Settings.ClipImages, Set = v => { Settings.ClipImages = v; Settings.MarkUi("clipImages"); } });
            int[] clipMin = { 5, 15, 30, 60, 0 };
            clip.Ctls.Add(new Segmented { Label = "Hapus item otomatis setelah", Help = "Item yang tidak disematkan dibuang setelah waktu ini, dan saat Windows dikunci.", ForceWide = true, Options = new[] { "5 menit", "15 menit", "30 menit", "1 jam", "Tidak" },
                Get = () => Math.Max(0, Array.IndexOf(clipMin, Settings.ClipMinutes)),
                Set = i => { Settings.ClipMinutes = clipMin[i]; Settings.MarkUi("clipMinutes"); } });
            clip.Ctls.Add(new Toggle { Label = "Hapus item yang disematkan saat Windows dikunci", Get = () => Settings.ClipPinLock, Set = v => { Settings.ClipPinLock = v; Settings.MarkUi("clipPinLock"); } });
            Btn exBtn = new Btn { Label = "App yang dikecualikan", Help = "Selalu dikecualikan: KeePass, 1Password, Bitwarden, Dashlane, LastPass, NordPass, Enpass, Keeper, RoboForm. Tambahkan nama exe lain, pisahkan dengan titik koma.", Text = "Edit…" };
            exBtn.Act = () =>
            {
                string r = AskText(this, "App yang dikecualikan", "Nama exe tambahan, dipisah titik koma (contoh: myvault.exe;secrets.exe). Clipboard dari app ini tidak pernah dicatat.", Settings.ClipExclude);
                if (r == null) return;
                Settings.ClipExclude = Settings.CleanList(r.Trim(), ';', 400);
                Settings.MarkUi("clipExclude");
                Changed(exBtn, "disimpan");
            };
            clip.Ctls.Add(exBtn);
            clip.Ctls.Add(new Info { Label = "Tambahan saat ini", Value = () => Settings.ClipExclude.Length == 0 ? "Tidak ada" : Settings.ClipExclude });
            clip.Ctls.Add(new Btn { Label = "Hapus semua riwayat", Help = "Termasuk item yang disematkan.", Text = "Hapus sekarang", Act = () => Notify(9), NeedsWiios = true });

            Page look = AddPage("Tampilan bar", "\uE771");
            look.Ctls.Add(new Segmented { Label = "Gaya menu bar", Help = "Kaca: blur di belakang bar (bawaan). Transparan: hampir tanpa latar, solid saat ada jendela di-maximize. Mengambang: kapsul bulat dengan celah di atas.", ForceWide = true, Options = new[] { "Kaca", "Transparan", "Mengambang" },
                Get = () => Settings.BarStyle == "clear" ? 1 : Settings.BarStyle == "float" ? 2 : 0,
                Set = i => { Settings.BarStyle = i == 1 ? "clear" : i == 2 ? "float" : "glass"; Settings.MarkUi("barStyle"); } });
            look.Ctls.Add(new Info { Label = "Mica", Help = "Tidak tersedia: menu bar memakai jendela alfa per-piksel yang tidak mendukung efek Mica Windows.", Value = () => "Tidak didukung" });
            look.Ctls.Add(new Toggle { Label = "Crop & Lock", Help = "Ketik crop di pencarian lalu seret kotak di layar: potongan jendela lain tampil sebagai jendela mini yang hidup (klik ganda = ke jendela asal, klik kanan = menu).", Get = () => Settings.CropOn, Set = v => { Settings.CropOn = v; Settings.MarkUi("cropOn"); } });
            look.Ctls.Add(new Toggle { Label = "Bluetooth di Pusat Kontrol", Help = "Tombol Bluetooth dan daftar perangkat yang sudah dipasangkan (sambung/pasang tetap lewat Windows). Baterai tampil bila Windows menyediakannya.", Get = () => Settings.BtOn, Set = v => { Settings.BtOn = v; Settings.MarkUi("btOn"); } });
            look.Ctls.Add(new Toggle { Label = "Intip notch: Bluetooth dan mode pesawat", Help = "Notch mengintip saat headset tersambung (dengan baterai bila ada) dan saat mode pesawat atau Bluetooth berubah. Menambah sekitar 5 MB RAM selama menyala.", Get = () => Settings.NotchBt, Set = v => { Settings.NotchBt = v; Settings.MarkUi("notchBt"); } });
            look.Ctls.Add(new Toggle { Label = "Intip notch: Caps Lock dan Num Lock", Help = "wiios membaca status nyala/mati dua tombol itu 3 kali per detik (tidak ada hook keyboard, tidak membaca tombol lain). Bawaan mati. Berhenti saat game atau layar penuh.", Get = () => Settings.NotchLocks, Set = v => { Settings.NotchLocks = v; Settings.MarkUi("notchLocks"); } });

            Page tools = AddPage("Alat bantu", "\uE90F");
            tools.Ctls.Add(new Toggle { Label = "Rak otomatis (Tote)", Help = "Unduhan dan screenshot terbaru masuk ke rak notch, dan unduhan yang berjalan tampil di notch. wiios hanya membaca nama dan ukuran berkas.", Get = () => Settings.ToteOn, Set = v => { Settings.ToteOn = v; Settings.MarkUi("toteOn"); } });
            tools.Ctls.Add(new Toggle { Label = "Pemilih warna", Help = "Ketik warna di pencarian. Layar difoto sekali di memori saja selama pemilih terbuka.", Get = () => Settings.PickerOn, Set = v => { Settings.PickerOn = v; Settings.MarkUi("pickerOn"); } });
            tools.Ctls.Add(new Toggle { Label = "File baru dari templat", Help = "Ketik baru di pencarian. Berkas dibuat di folder File Explorer yang aktif (atau Desktop), tidak pernah menimpa berkas yang ada.", Get = () => Settings.NewFileOn, Set = v => { Settings.NewFileOn = v; Settings.MarkUi("newFileOn"); } });
            tools.Ctls.Add(new Btn { Label = "Folder templat", Help = "Taruh berkas templat milikmu di sini (maks 5 MB, bukan program atau skrip).", Text = "Buka", Act = () => { try { System.IO.Directory.CreateDirectory(NewFile.TemplateDir); Shell.Open(NewFile.TemplateDir); } catch { } } });
            tools.Ctls.Add(new Toggle { Label = "Nomor minggu di menu jam", Help = "Klik jam di menu bar untuk melihatnya.", Get = () => Settings.WeekNumber, Set = v => { Settings.WeekNumber = v; Settings.MarkUi("weekNumber"); } });
            Btn zonesBtn = new Btn { Label = "Jam dunia di menu jam", Help = "Pilih sampai 5 zona waktu. Dihitung lokal, tanpa internet.", Text = "Pilih…" };
            zonesBtn.Act = () =>
            {
                string r = PickZones(this, Settings.WorldZones);
                if (r == null) return;
                Settings.WorldZones = Settings.CleanList(r, ';', 400);
                Settings.MarkUi("worldZones");
                Changed(zonesBtn, "disimpan");
            };
            tools.Ctls.Add(zonesBtn);
            tools.Ctls.Add(new Info { Label = "Zona terpilih", Value = () => Settings.WorldZones.Length == 0 ? "Tidak ada" : (Settings.WorldZones.Split(';').Length + " zona") });

            Page ds = AddPage("Layar & suara", "\uE7F4");
            ds.Ctls.Add(new Toggle { Label = "Kecerahan monitor eksternal", Help = "Slider di Pusat Kontrol untuk monitor yang mendukung DDC/CI. Monitor yang tidak mendukung disembunyikan.", Get = () => Settings.DdcOn, Set = v => { Settings.DdcOn = v; Settings.MarkUi("ddcOn"); } });
            ds.Ctls.Add(new Toggle { Label = "Samakan semua monitor", Help = "Satu slider mengatur semua monitor eksternal.", Get = () => Settings.DdcSync, Set = v => { Settings.DdcSync = v; Settings.MarkUi("ddcSync"); } });
            ds.Ctls.Add(new Toggle { Label = "Tampilkan slider kontras", Help = "Hanya untuk monitor yang mendukung.", Get = () => Settings.DdcContrast, Set = v => { Settings.DdcContrast = v; Settings.MarkUi("ddcContrast"); } });
            for (int mi = 1; mi <= 3; mi++)
            {
                int num = mi;
                ds.Ctls.Add(new Toggle { Label = "Layar " + num + " ikut diatur", Help = num == 1 ? "Nomor mengikuti urutan layar di Windows. Matikan untuk layar yang tidak ingin disentuh." : null,
                    Get = () => !MonitorOff(num),
                    Set = v => { SetMonitorOff(num, !v); Settings.MarkUi("ddcOff"); } });
            }
            ds.Ctls.Add(new Toggle { Label = "Volume per app di Pusat Kontrol", Help = "Daftar app yang sedang bersuara, dengan slider dan tombol bisu per app.", Get = () => Settings.AppVolume, Set = v => { Settings.AppVolume = v; Settings.MarkUi("appVolume"); } });

            Page desk = AddPage("Folder & Desktop", "");
            desk.Ctls.Add(new Btn { Label = "Rapikan Desktop", Help = "Jadikan shortcut Desktop folder di Dock. Bisa dikembalikan.", Text = "Rapikan…", Act = () => Notify(2), NeedsWiios = true });
            desk.Ctls.Add(new Btn { Label = "Folder hilang dari Dock?", Help = "Pasang lagi semua folder wiios ke Dock. Tidak ada yang dipindah.", Text = "Tampilkan folder", Act = () => Notify(6), NeedsWiios = true });
            desk.Ctls.Add(new Btn { Label = "Kembalikan desktop", Help = "Pulangkan semua shortcut yang pernah dirapikan.", Text = "Kembalikan…", Act = () => Notify(3), NeedsWiios = true });
            desk.Ctls.Add(new Toggle { Label = "Tampilkan ikon desktop", Get = () => DesktopTidy.DesktopIconsVisible(), Set = v => { if (v != DesktopTidy.DesktopIconsVisible()) DesktopTidy.ToggleDesktopIcons(); }, NoSave = true });
            desk.Ctls.Add(new Btn { Label = "Folder wiios", Help = "Isi folder bisa dirapikan juga lewat Explorer.", Text = "Buka di Explorer", Act = () => Shell.Open(Folders.Root) });

            Page start = AddPage("Mulai & Taskbar", "");
            start.Ctls.Add(new Toggle { Label = "Sembunyikan taskbar Windows", Help = "Taskbar kembali normal saat wiios ditutup.", Get = () => Settings.HideTaskbar, Set = v => { Settings.HideTaskbar = v; Settings.MarkUi("hideTaskbar"); } });
            start.Ctls.Add(new Toggle { Label = "Jalankan wiios saat login", Help = Install.IsInstalled ? null : "Sebaiknya pasang di folder aman dulu (Tentang > Pasang di folder aman).", Get = () => Settings.AutoStart, Set = v => Settings.AutoStart = v });
            start.Ctls.Add(new Info { Label = "Kalau wiios pernah ditutup paksa", Help = "Jalankan ini bila taskbar tidak muncul lagi.", Value = () => "wiios.exe --restore" });

            Page backup = AddPage("Cadangan", "\uE74E");
            backup.Ctls.Add(new Btn { Label = "Ekspor preset", Help = "Simpan pengaturan dan daftar Dock ke satu file .wiios.", Text = "Ekspor…", Act = () => { FlushPending(); string r = Preset.Export(this); if (r != null) ShowToast(r); } });
            backup.Ctls.Add(new Btn { Label = "Impor preset", Help = "Pakai preset dari file. Yang sekarang dicadangkan dulu.", Text = "Impor…", Act = () => { FlushPending(); string r = Preset.Import(this); if (r != null) ShowToast(r); } });
            backup.Ctls.Add(new Info { Label = "Yang ikut", Help = "Folder Dock hanya namanya; isi folder tetap di PC ini.", Value = () => "Pengaturan + daftar Dock" });

            Page about = AddPage("Tentang", "");
            about.Ctls.Add(new Brand { FixedH = 116 });
            about.Ctls.Add(new Info { Label = "Versi", Value = () => "wiios " + AppVersion.Text });
            string exeDir = System.IO.Path.GetDirectoryName(Install.CurrentExe);
            about.Ctls.Add(new Btn { Label = "Lokasi wiios", Help = exeDir, Text = "Buka", Act = () => Shell.Open(exeDir) });
            about.Ctls.Add(new Info { Label = "Terpasang di folder aman", Help = Install.InstallDir, Value = () => Install.IsInstalled ? "Ya" : "Tidak" });
            if (!Install.IsInstalled)
                about.Ctls.Add(new Btn { Label = "Pasang di folder aman", Help = "Folder Unduhan bisa diubah program lain, folder pemasangan hanya bisa diubah akunmu.", Text = "Pasang…", Act = InstallHere });
            else
                about.Ctls.Add(new Btn { Label = "Hapus pemasangan", Help = "wiios berhenti berjalan saat login dan foldernya dihapus. Pengaturanmu tetap disimpan.", Text = "Hapus pemasangan…", Act = UninstallHere });
            about.Ctls.Add(new Info { Label = "Memori wiios", Help = "Memori pribadi proses wiios yang berjalan (bukan aplikasi Pengaturan ini).", Value = () => ramText });
            about.Ctls.Add(new Info { Label = "Keamanan", Help = "Tanpa admin, tanpa port jaringan, tidak menyentuh pengaturan keamanan Windows.", Value = () => "Hanya tampilan" });
            about.Ctls.Add(new Info { Label = "Pencarian", Help = "Buka pencarian dari mana saja.", Value = () => "Win + Alt + Spasi" });
            about.Ctls.Add(new Info { Label = "Tata jendela", Help = "Kiri, kanan, penuh, tengah.", Value = () => "Ctrl + Alt + ← → ↑ Enter" });
            about.Ctls.Add(new Btn { Label = "Folder data", Text = "Buka", Act = () => Shell.Open(Settings.Dir) });
            about.Ctls.Add(new Btn { Label = "Panduan singkat", Help = "Tur 1 menit: menu bar, Dock, notch, dan lainnya.", Text = "Tampilkan lagi", Act = () => { if (Welcome.RequestFromSettings()) ShowToast("Panduan dibuka"); }, NeedsWiios = true });
        }

        // Pasang dari Pengaturan: wiios utama yang berjalan dari exe ini ditutup, lalu salinan terpasang dijalankan.
        void InstallHere()
        {
            if (MessageBox.Show(this, "Pasang wiios di folder aman?\n\nwiios disalin ke:\n" + Install.InstallDir +
                    "\n\nwiios yang sedang berjalan ditutup lalu dijalankan lagi dari sana. Pengaturanmu tetap sama.",
                    "wiios", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button1) != DialogResult.Yes) return;
            FlushPending();
            string err;
            Cursor = Cursors.WaitCursor;
            bool ok = Install.FromSettings(out err);
            Cursor = Cursors.Default;
            if (!ok) { MessageBox.Show(this, "wiios gagal dipasang.\n\n" + err, "wiios", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            MessageBox.Show(this, "wiios terpasang dan berjalan dari folder aman. Buka Pengaturan lagi lewat menu logo.", "wiios", MessageBoxButtons.OK, MessageBoxIcon.Information);
            Close();
        }

        // Cabut: "wiios.exe --uninstall" (Install.cs) menghapus entri login, menutup wiios, lalu menanyakan folder program.
        void UninstallHere()
        {
            if (MessageBox.Show(this, "Hapus pemasangan wiios?\n\nwiios ditutup, taskbar Windows dikembalikan, dan wiios tidak lagi berjalan saat login.\n\nPengaturanmu di " + Settings.Dir + " tetap disimpan.",
                    "wiios", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            FlushPending();
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, "--uninstall");
                psi.UseShellExecute = false;
                using (Process.Start(psi)) { }
                Close();
            }
            catch (Exception ex) { Program.Log(ex); ShowToast("Gagal: " + ex.Message); }
        }

        static bool MonitorOff(int num)
        {
            foreach (string p in Settings.DdcOff.Split(',')) { int n; if (int.TryParse(p.Trim(), out n) && n == num) return true; }
            return false;
        }

        static void SetMonitorOff(int num, bool off)
        {
            List<int> list = new List<int>();
            foreach (string p in Settings.DdcOff.Split(',')) { int n; if (int.TryParse(p.Trim(), out n) && n != num && n > 0) list.Add(n); }
            if (off) list.Add(num);
            list.Sort();
            Settings.DdcOff = string.Join(",", list.ConvertAll<string>(delegate (int n) { return n.ToString(); }).ToArray());
        }

        // Daftar zona waktu Windows dengan kotak centang (maksimum 5).
        static string PickZones(IWin32Window owner, string current)
        {
            List<string> have = new List<string>(current.Split(';'));
            using (Form f = new Form())
            {
                f.Text = "Jam dunia"; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
                f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false; f.ClientSize = new Size(460, 380);
                CheckedListBox lb = new CheckedListBox(); lb.CheckOnClick = true; lb.SetBounds(12, 12, 436, 320);
                foreach (TimeZoneInfo tz in TimeZoneInfo.GetSystemTimeZones()) lb.Items.Add(new ZoneItem(tz), have.Contains(tz.Id));
                lb.ItemCheck += delegate (object s, ItemCheckEventArgs e) { if (e.NewValue == CheckState.Checked && lb.CheckedItems.Count >= 5) e.NewValue = CheckState.Unchecked; };
                Button ok = new Button(); ok.Text = "Simpan"; ok.DialogResult = DialogResult.OK; ok.SetBounds(278, 342, 80, 28);
                Button no = new Button(); no.Text = "Batal"; no.DialogResult = DialogResult.Cancel; no.SetBounds(364, 342, 80, 28);
                f.Controls.Add(lb); f.Controls.Add(ok); f.Controls.Add(no); f.AcceptButton = ok; f.CancelButton = no;
                if (f.ShowDialog(owner) != DialogResult.OK) return null;
                List<string> ids = new List<string>();
                foreach (object o in lb.CheckedItems) ids.Add(((ZoneItem)o).Id);
                return string.Join(";", ids.ToArray());
            }
        }

        sealed class ZoneItem
        {
            public readonly string Id, Text;
            public ZoneItem(TimeZoneInfo tz) { Id = tz.Id; Text = tz.DisplayName; }
            public override string ToString() { return Text; }
        }

        // Kotak teks sederhana (hanya ada di proses Pengaturan).
        static string AskText(IWin32Window owner, string title, string help, string initial)
        {
            using (Form f = new Form())
            {
                f.Text = title; f.FormBorderStyle = FormBorderStyle.FixedDialog; f.StartPosition = FormStartPosition.CenterParent;
                f.MaximizeBox = false; f.MinimizeBox = false; f.ShowInTaskbar = false; f.ClientSize = new Size(440, 150);
                Label l = new Label(); l.Text = help; l.SetBounds(12, 10, 416, 52);
                TextBox t = new TextBox(); t.Text = initial; t.MaxLength = 300; t.SetBounds(12, 68, 416, 24);
                Button ok = new Button(); ok.Text = "Simpan"; ok.DialogResult = DialogResult.OK; ok.SetBounds(262, 106, 80, 28);
                Button no = new Button(); no.Text = "Batal"; no.DialogResult = DialogResult.Cancel; no.SetBounds(348, 106, 80, 28);
                f.Controls.Add(l); f.Controls.Add(t); f.Controls.Add(ok); f.Controls.Add(no);
                f.AcceptButton = ok; f.CancelButton = no;
                return f.ShowDialog(owner) == DialogResult.OK ? t.Text : null;
            }
        }

        static readonly string[] cornerIds = { "none", "taskview", "desktop", "search", "notif", "mission", "appexpose" };

        static Segmented Corner(string label, string help, Func<string> get, Action<string> set)
        {
            return new Segmented
            {
                Label = label, Help = help, ForceWide = true, Options = new[] { "Mati", "Semua jendela", "Desktop", "Cari", "Notifikasi", "Mission Control", "Jendela app ini" },
                Get = () => Math.Max(0, Array.IndexOf(cornerIds, get())),
                Set = i => set(cornerIds[i])
            };
        }

        Page AddPage(string name, string g) { Page p = new Page { Name = name, Glyph = g }; pages.Add(p); return p; }

        static string MainRam()
        {
            int me = Process.GetCurrentProcess().Id;
            foreach (Process p in Process.GetProcessesByName("wiios"))
                using (p) if (p.Id != me) return (p.PrivateMemorySize64 / 1048576.0).ToString("0.0") + " MB";
            return "wiios tidak berjalan";
        }

        void Launch()
        {
            StartWiios();
            pollLeft = 8;          // cek status tiap 2 dtk sebentar supaya banner hilang setelah wiios hidup
            SyncStatusTimer();
            ShowToast("Menjalankan wiios…");
        }

        // ---------- gambar ----------

        float ContentTop() { return 24 * S + 44 * S + (wiiosRunning ? 0 : 64 * S); }
        float ViewBottom() { return ClientSize.Height - 24 * S - 20 * S - 6 * S; }   // di atas baris bantuan/toast
        float SideW { get { return 210 * S; } }

        bool Searching { get { return query.Length > 0; } }
        List<Ctl> Cur() { return Searching ? results : pages[page].Ctls; }

        // Huruf kecil dan tanpa aksen sederhana, supaya "kecerahan" cocok dengan "Kecerahan" dan "cafe" dengan "café".
        static string Fold(string t)
        {
            if (string.IsNullOrEmpty(t)) return "";
            string d = t.ToLowerInvariant().Normalize(System.Text.NormalizationForm.FormD);
            System.Text.StringBuilder sb = new System.Text.StringBuilder(d.Length);
            foreach (char ch in d)
                if (System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.NonSpacingMark) sb.Append(ch);
            return sb.ToString();
        }

        void RebuildResults()
        {
            results.Clear();
            foreach (Page pg in pages) foreach (Ctl c in pg.Ctls) c.Header = null;
            string[] words = Fold(query).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (words.Length > 0)
                foreach (Page pg in pages)
                {
                    bool first = true;
                    foreach (Ctl c in pg.Ctls)
                    {
                        if (c.Bare) continue;
                        string hay = Fold(c.Label) + " " + Fold(c.Help);
                        bool ok = true;
                        foreach (string w in words) if (hay.IndexOf(w, StringComparison.Ordinal) < 0) { ok = false; break; }
                        if (!ok) continue;
                        if (first) { c.Header = pg.Name; first = false; }
                        results.Add(c);
                    }
                }
            scroll = 0; focus = focus >= 0 ? -1 : focus; hoverCtl = null; pressedCtl = null; dragging = null;
            StopScrollAnim();
        }

        void StopScrollAnim() { scrollA.Dur = 0; scrollA.From = scrollA.To = scroll; }

        void SetQuery(string q)
        {
            if (q == query) return;
            query = q;
            RebuildResults();
            caretOn = true;
            Invalidate();
        }

        // Fokus ke kartu pertama yang bisa dipakai di isi (hasil pencarian atau halaman).
        void FocusContent()
        {
            List<Ctl> cs = Cur();
            for (int i = 0; i < cs.Count; i++)
                if (!(cs[i] is Info) && !cs[i].Bare) { focus = i; EnsureVisible(); Invalidate(); return; }
        }

        void LayoutPage()
        {
            float y = 0;
            foreach (Ctl c in Cur())
            {
                if (c.Header != null) y += (y > 0 ? 14 : 0) * S + 26 * S;   // judul kelompok hasil pencarian
                c.Top = y;
                c.H = c.FixedH > 0 ? c.FixedH * S : (c.Help == null ? 52 : 66) * S + (c.Wide ? 34 * S : 0);
                y += c.H + 8 * S;
            }
            contentH = Math.Max(0, y - 8 * S);
        }

        void ClampScroll()
        {
            float max = Math.Max(0, contentH - (ViewBottom() - ContentTop()));
            scroll = Math.Max(0, Math.Min(max, scroll));
        }

        // Fokus keyboard menggulir ke kartu yang difokus.
        void EnsureVisible()
        {
            if (focus < 0 || focus >= Cur().Count) return;
            LayoutPage();
            StopScrollAnim();
            Ctl c = Cur()[focus];
            float vh = ViewBottom() - ContentTop();
            if (c.Top < scroll) scroll = c.Top;
            else if (c.Top + c.H > scroll + vh) scroll = c.Top + c.H - vh;
            ClampScroll();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Back);
            animActive = false;
            long now = Now();
            float sideW = SideW, pad = 24 * S;
            using (SolidBrush sb = new SolidBrush(Side)) g.FillRectangle(sb, 0, 0, sideW, ClientSize.Height);

            if (scrollA.Active(now)) { scroll = scrollA.Val(now); animActive = true; }
            float pk = pageA.Val(now);
            if (pageA.Active(now)) animActive = true;
            StringFormat one = OneFmt;
            using (SolidBrush text = new SolidBrush(Theme.Text))
            using (SolidBrush sub = new SolidBrush(Sub))
            {
                searchBox = new RectangleF(10 * S, 12 * S, sideW - 20 * S, 32 * S);
                DrawSearch(g, text, sub);
                float ny = 54 * S;
                bool sr = Searching;
                for (int i = 0; i < pages.Count; i++)
                {
                    RectangleF r = new RectangleF(10 * S, ny, sideW - 20 * S, 34 * S);
                    pages[i].Nav = r;
                    if (i == page && !sr)
                        using (GraphicsPath p = RR(r, 8 * S)) using (SolidBrush b = new SolidBrush(Color.FromArgb(48, Theme.Accent))) g.FillPath(b, p);
                    else if (i == hoverNav)
                        using (GraphicsPath p = RR(r, 8 * S)) using (SolidBrush b = new SolidBrush(Theme.Hover)) g.FillPath(b, p);
                    if (keyboardUsed && focus == -1 && i == page && !sr)
                        using (GraphicsPath p = RR(r, 8 * S)) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
                    g.DrawString(pages[i].Glyph, glyph, text, new RectangleF(r.X + 10 * S, r.Y, 24 * S, r.Height), one);
                    g.DrawString(pages[i].Name, i == page && !sr ? navBold : navFont, text, new RectangleF(r.X + 40 * S, r.Y, r.Width - 44 * S, r.Height), one);
                    ny += 38 * S;
                }

                List<Ctl> cur = Cur();
                float x = sideW + pad, w = ClientSize.Width - sideW - pad * 2;
                // Ganti halaman: isi (judul sampai kartu) digeser naik 8 DIP selama memudar masuk.
                GraphicsState pageState = null;
                if (pk < 0.999f) { pageState = g.Save(); g.TranslateTransform(0, 8 * S * (1f - pk)); }
                g.DrawString(sr ? "Hasil pencarian" : pages[page].Name, title, text, x, pad);

                // Pemberitahuan bila wiios (Dock & menu bar) tidak berjalan: pengaturan tetap disimpan,
                // tapi tanpa ini pengguna mengira tombol-tombolnya rusak.
                bannerBtn = RectangleF.Empty;
                if (!wiiosRunning)
                {
                    RectangleF br = new RectangleF(x, pad + 44 * S, w, 56 * S);
                    using (GraphicsPath p = RR(br, 10 * S)) using (SolidBrush b = new SolidBrush(Color.FromArgb(Theme.Dark ? 60 : 36, Theme.Accent))) g.FillPath(b, p);
                    g.DrawString("wiios sedang tidak berjalan. Dock dan menu bar tidak tampil.", body, text,
                        new RectangleF(br.X + 16 * S, br.Y, br.Width - 180 * S, br.Height), one);
                    bannerBtn = new RectangleF(br.Right - 16 * S - 140 * S, br.Y + (br.Height - 32 * S) / 2, 140 * S, 32 * S);
                    using (GraphicsPath p = RR(bannerBtn, 8 * S)) using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
                    using (StringFormat c = new StringFormat()) { c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                        g.DrawString("Jalankan wiios", small, Brushes.White, bannerBtn, c); }
                    if (keyboardUsed && focus == -2)
                        using (GraphicsPath p = RR(bannerBtn, 8 * S)) using (Pen ring = new Pen(Theme.Dark ? Color.White : Theme.Text, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
                }

                float vt = ContentTop(), vb = ViewBottom();
                LayoutPage(); ClampScroll();
                g.SetClip(new RectangleF(sideW, vt, ClientSize.Width - sideW, Math.Max(0f, vb - vt)));
                if (sr && cur.Count == 0)
                    g.DrawString("Tidak ada pengaturan untuk \"" + query + "\"", body, sub, new RectangleF(x, vt + 8 * S, w, 24 * S), one);
                for (int i = 0; i < cur.Count; i++)
                {
                    Ctl c = cur[i];
                    float y = vt - scroll + c.Top, h = c.H;
                    c.R = new RectangleF(x, y, w, h);
                    if (c.Header != null && y - 26 * S < vb && y > vt - 26 * S)
                        g.DrawString(c.Header, navBold, sub, new RectangleF(x + 4 * S, y - 26 * S, w, 22 * S), one);
                    if (c.R.Bottom < vt || c.R.Y > vb) { c.Hot = RectangleF.Empty; continue; }
                    if (c.Bare) { c.Draw(this, g); continue; }
                    float target = c.Interactive && c == hoverCtl ? 1f : 0f;
                    if (c.Hov.To != target) c.Hov.Go(target, 100, now);
                    if (c.Hov.Active(now)) animActive = true;
                    Color card = Lerp(Card, CardHover, c.Hov.Val(now));
                    using (GraphicsPath p = RR(c.R, 10 * S)) using (SolidBrush b = new SolidBrush(card)) g.FillPath(b, p);
                    if (keyboardUsed && focus == i)
                        using (GraphicsPath p = RR(c.R, 10 * S)) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
                    c.Draw(this, g);   // kontrol digambar dulu, supaya teks di kiri tahu batasnya dan tidak tertimpa
                    float textH = h - (c.Wide ? 34 * S : 0);
                    float tw = c.Wide ? w - 32 * S : c.Hot.IsEmpty ? w * 0.55f : Math.Max(80 * S, c.Hot.Left - (x + 16 * S) - 16 * S);
                    if (c.Help == null) g.DrawString(c.Label, body, text, new RectangleF(x + 16 * S, y, tw, textH), one);
                    else
                    {
                        g.DrawString(c.Label, body, text, new RectangleF(x + 16 * S, y + 10 * S, tw, 24 * S), one);
                        g.DrawString(c.Help, small, sub, new RectangleF(x + 16 * S, y + 34 * S, tw, 24 * S), one);
                    }
                }
                g.ResetClip();
                if (pageState != null)
                {   // pudar masuk: tutup isi dengan warna latar yang makin transparan (murah, tanpa bitmap perantara)
                    g.Restore(pageState);
                    int ca = (int)(255 * (1f - pk) * (1f - pk));
                    if (ca > 0) using (SolidBrush fb = new SolidBrush(Color.FromArgb(ca, Back))) g.FillRectangle(fb, sideW, 0, ClientSize.Width - sideW, vb + 1);
                }

                // Bilah gulir tipis semi-transparan, hanya bila isi lebih tinggi dari area.
                float vh = vb - vt;
                if (contentH > vh + 0.5f)
                {
                    float th = Math.Max(24 * S, vh * vh / contentH), maxS = contentH - vh;
                    RectangleF tr = new RectangleF(ClientSize.Width - 8 * S, vt + (vh - th) * (scroll / maxS), 4 * S, th);
                    int cv = Theme.Dark ? 255 : 0;
                    using (GraphicsPath p = RR(tr, 2 * S)) using (SolidBrush b = new SolidBrush(Color.FromArgb(Theme.Dark ? 90 : 70, cv, cv, cv))) g.FillPath(b, p);
                }

                RectangleF foot = new RectangleF(x, ClientSize.Height - pad - 20 * S, w, 20 * S);
                if (toast != null)
                    using (SolidBrush ab = new SolidBrush(Theme.Dark ? ControlPaint.Light(Theme.Accent, 0.5f) : Theme.Accent))
                        g.DrawString("✓  " + toast, small, ab, foot, one);
                else
                    g.DrawString("Klik kartu atau tombolnya untuk mengubah. Semua perubahan langsung tersimpan.", small, sub, foot, one);
            }
            if (animActive) { if (!animTimer.Enabled) animTimer.Start(); }
            else if (animTimer.Enabled) animTimer.Stop();
            bool wantCaret = focus == -3 && Form.ActiveForm == this;
            if (wantCaret) { if (!caretTimer.Enabled) caretTimer.Start(); }
            else if (caretTimer.Enabled) { caretTimer.Stop(); caretOn = true; }
        }

        // Kotak cari ala macOS: kaca pembesar, teks (atau placeholder), caret berkedip saat fokus.
        void DrawSearch(Graphics g, Brush text, Brush sub)
        {
            RectangleF b = searchBox;
            bool foc = focus == -3;
            using (GraphicsPath p = RR(b, 8 * S)) using (SolidBrush fb = new SolidBrush(Card)) g.FillPath(fb, p);
            using (GraphicsPath p = RR(b, 8 * S)) using (Pen bp = foc ? new Pen(Theme.Accent, Math.Max(1.5f, 2 * S)) : new Pen(Rail, 1f)) g.DrawPath(bp, p);
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            {
                one.LineAlignment = StringAlignment.Center;
                g.DrawString("\uE721", glyph, sub, new RectangleF(b.X + 8 * S, b.Y, 22 * S, b.Height), one);
            }
            RectangleF tr = new RectangleF(b.X + 32 * S, b.Y, b.Width - 40 * S, b.Height);
            using (StringFormat f = new StringFormat(StringFormat.GenericTypographic))
            {
                f.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                f.LineAlignment = StringAlignment.Center;
                float tw = query.Length == 0 ? 0 : g.MeasureString(query, body, 10000, f).Width;
                float off = Math.Max(0f, tw - tr.Width + 2 * S);
                GraphicsState st = g.Save();
                g.SetClip(tr, CombineMode.Intersect);
                if (query.Length == 0) g.DrawString("Cari pengaturan", body, sub, tr, f);
                else g.DrawString(query, body, text, new RectangleF(tr.X - off, tr.Y, tr.Width + off + 40 * S, tr.Height), f);
                if (foc && caretOn)
                {
                    float cx = tr.X + tw - off + 1 * S;
                    using (Pen cp = new Pen(Theme.Text, Math.Max(1f, S))) g.DrawLine(cp, cx, b.Y + 8 * S, cx, b.Bottom - 8 * S);
                }
                g.Restore(st);
            }
        }

        // ---------- interaksi ----------

        // Area klik: toggle & tombol = seluruh kartu; slider & pilihan = kontrolnya (diperlebar sedikit).
        RectangleF HitArea(Ctl c)
        {
            if (!c.Interactive) return RectangleF.Empty;
            if (c.RowClick) return c.R;
            RectangleF r = c.Hot;
            if (!r.IsEmpty) r.Inflate(6 * S, 6 * S);
            return r;
        }

        Ctl CtlAt(Point p, out int index)
        {
            index = -1;
            if (p.X < SideW || p.Y < ContentTop() || p.Y > ViewBottom()) return null;   // di luar area isi yang terlihat
            List<Ctl> cs = Cur();
            for (int i = 0; i < cs.Count; i++)
            {
                RectangleF r = HitArea(cs[i]);
                if (!r.IsEmpty && r.Contains(p)) { index = i; return cs[i]; }
            }
            return null;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            keyboardUsed = false;
            if (searchBox.Contains(e.Location)) { focus = -3; caretOn = true; Invalidate(); return; }
            if (focus == -3) { focus = -1; Invalidate(); }
            if (!bannerBtn.IsEmpty && bannerBtn.Contains(e.Location)) { Launch(); return; }
            for (int i = 0; i < pages.Count; i++)
                if (pages[i].Nav.Contains(e.Location)) { SetPage(i); return; }
            int idx;
            Ctl c = CtlAt(e.Location, out idx);
            if (c == null) { Invalidate(); return; }
            focus = idx;
            if (c is Toggle) c.Click(this, e.Location);                                        // toggle: bereaksi saat ditekan
            else if (c is Slider || c is Segmented) { dragging = c; c.Click(this, e.Location); }   // langsung, bisa digeser
            else pressedCtl = c;                                                               // tombol: saat dilepas
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging != null && e.Button == MouseButtons.Left) { dragging.Drag(this, e.Location); return; }
            int idx, nav = -1;
            Ctl c = CtlAt(e.Location, out idx);
            for (int i = 0; i < pages.Count; i++) if (pages[i].Nav.Contains(e.Location)) nav = i;
            bool ibeam = searchBox.Contains(e.Location);
            bool hand = c != null || nav >= 0 || (!bannerBtn.IsEmpty && bannerBtn.Contains(e.Location));
            Cursor want = ibeam ? Cursors.IBeam : hand ? Cursors.Hand : Cursors.Default;
            if (Cursor != want) Cursor = want;
            if (c != hoverCtl || nav != hoverNav) { hoverCtl = c; hoverNav = nav; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (hoverCtl != null || hoverNav != -1) { hoverCtl = null; hoverNav = -1; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            LayoutPage();
            // Gulir halus: 48 DIP per notch ke target, dikejar 120 ms OutCubic. Notch berikutnya menambah ke target.
            long now = Now();
            float from = scrollA.Active(now) ? scrollA.Val(now) : scroll;
            float baseT = scrollA.Active(now) ? scrollA.To : scroll;
            float max = Math.Max(0, contentH - (ViewBottom() - ContentTop()));
            float target = Math.Max(0, Math.Min(max, baseT - e.Delta / 120f * 48 * S));
            if (Math.Abs(target - from) < 0.5f) return;
            scrollA.From = from; scrollA.To = target; scrollA.T0 = now; scrollA.Dur = ScrollMs;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            Ctl dr = dragging;
            dragging = null;
            if (dr is Slider && saveTimer.Enabled) { saveTimer.Stop(); FlushSave(); }   // lepas slider: simpan segera
            Ctl was = pressedCtl;
            pressedCtl = null;
            if (was == null) { if (dr != null) Invalidate(); return; }
            int idx;
            if (CtlAt(e.Location, out idx) == was) was.Click(this, e.Location);
            Invalidate();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            keyboardUsed = true;
            List<Ctl> cs = Cur();
            List<int> focusable = new List<int>();
            for (int i = 0; i < cs.Count; i++) if (!(cs[i] is Info) && !cs[i].Bare) focusable.Add(i);
            if (keyData == (Keys.Control | Keys.F)) { focus = -3; caretOn = true; Invalidate(); return true; }
            if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab))
            {
                // urutan: kotak cari -> sidebar -> tombol banner (bila tampil) -> kontrol-kontrol halaman -> kembali ke kotak cari
                List<int> order = new List<int> { -3, -1 };
                if (!wiiosRunning) order.Add(-2);
                order.AddRange(focusable);
                int idx = Math.Max(0, order.IndexOf(focus));
                idx = keyData == Keys.Tab ? (idx + 1) % order.Count : (idx - 1 + order.Count) % order.Count;
                focus = order[idx]; EnsureVisible(); Invalidate(); return true;
            }
            if (keyData == (Keys.Control | Keys.Tab)) { SetPage((page + 1) % pages.Count); return true; }
            if (keyData == Keys.Escape)
            {
                if (Searching) { SetQuery(""); return true; }
                Close(); return true;
            }
            if (focus == -3)
            {
                if (keyData == Keys.Back) { if (query.Length > 0) SetQuery(query.Substring(0, query.Length - 1)); return true; }
                if (keyData == (Keys.Control | Keys.Back)) { SetQuery(""); return true; }
                if (keyData == Keys.Enter || keyData == Keys.Down) { FocusContent(); return true; }
                if (keyData == Keys.Space || (keyData & Keys.Control) == 0) return base.ProcessCmdKey(ref msg, keyData);   // karakter diurus OnKeyPress
            }
            else if (focus == -1)
            {
                if (keyData == Keys.Down) { SetPage((page + 1) % pages.Count); return true; }
                if (keyData == Keys.Up) { SetPage((page - 1 + pages.Count) % pages.Count); return true; }
                if ((keyData == Keys.Enter || keyData == Keys.Space) && focusable.Count > 0)
                {
                    focus = focusable[0]; EnsureVisible(); Invalidate(); return true;   // pindah ke kontrol pertama halaman
                }
            }
            else if (focus == -2)
            {
                if (keyData == Keys.Enter || keyData == Keys.Space) { if (!wiiosRunning) Launch(); return true; }
            }
            else
            {
                if (keyData == Keys.Down || keyData == Keys.Up)
                {
                    int idx = focusable.IndexOf(focus);
                    if (idx < 0) idx = 0;
                    idx = keyData == Keys.Down ? Math.Min(focusable.Count - 1, idx + 1) : Math.Max(0, idx - 1);
                    focus = focusable[idx]; EnsureVisible(); Invalidate(); return true;
                }
                if (focus < cs.Count && cs[focus].Key(this, keyData)) { Invalidate(); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (focus != -3 || e.Handled || char.IsControl(e.KeyChar)) return;
            if (query.Length < 40) SetQuery(query + e.KeyChar);
            e.Handled = true;
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (focus == -3) Invalidate(Rectangle.Ceiling(searchBox));
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (saveTimer.Enabled) { saveTimer.Stop(); Settings.SaveUi(); Notify(1); }
            base.OnFormClosing(e);
        }

        static GraphicsPath RR(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // Titik masuk "wiios.exe --settings": satu jendela saja; kalau sudah terbuka, jendela itu yang dimunculkan.
        public static void Run()
        {
            bool created;
            using (System.Threading.Mutex m = new System.Threading.Mutex(true, @"Local\wiios.Settings", out created))
            {
                if (!created)
                {
                    IntPtr h = Native.FindWindow(null, "Pengaturan wiios");
                    if (h != IntPtr.Zero) { Native.ShowWindow(h, Native.SW_RESTORE); Native.SetForegroundWindow(h); }
                    return;
                }
                string[] av = Environment.GetCommandLineArgs();   // [0]=exe, [1]=--settings, [2]=halaman (opsional, mis. "notch")
                if (av.Length > 2) startPage = av[2];
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Settings.Load();
                Theme.Refresh();
                Application.Run(new SettingsApp());
            }
        }
    }
}
