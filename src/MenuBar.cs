using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;

namespace Wiios
{
    // Bar atas ala macOS: menu sistem, nama aplikasi aktif, pencarian, kontrol cepat, baterai, jam.
    internal sealed class MenuBar : AlphaWindow
    {
        sealed class Hot { public string Id; public RectangleF R; }

        readonly AppBar appBar;
        readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        readonly Timer clock = new Timer();
        readonly List<Hot> hots = new List<Hot>();
        static readonly int selfPid = Process.GetCurrentProcess().Id;
        string appName = "Desktop";
        IntPtr appHwnd;
        string hoverId, pressedId;
        Font font, bold, glyph;
        string glyphFamily;
        bool inRelayout;
        readonly uint shellMsg = Native.RegisterWindowMessage("SHELLHOOK");
        readonly uint wiiosMsg = Native.RegisterWindowMessage("wiios.Message");
        readonly VTimer solidAnim = new VTimer();   // kaca <-> solid, selaras layar; hanya hidup selama bergerak
        // Sorotan hover tombol bar memudar: masuk 100 ms, keluar 140 ms. Hanya persegi tombol yang digambar ulang.
        readonly VTimer hoverAnim = new VTimer();
        readonly Dictionary<string, float> hoverAmt = new Dictionary<string, float>();
        const float HoverInMs = 100f, HoverOutMs = 140f;
        float solidT, solidTarget, solidFrom;   // 0 = kaca, 1 = solid (saat ada jendela di-maximize)
        readonly Stopwatch solidClock = new Stopwatch();
        // Menu bar di monitor lain (Settings.AllMonitors, lihat Monitors.cs). Hotkey & shell hook hanya milik bar utama.
        readonly bool isPrimary = true;
        readonly string device;
        Rectangle lastMon;

        public MenuBar(string device) : this() { isPrimary = false; this.device = device; }
        public bool IsPrimary { get { return isPrimary; } }

        // Batas monitor bar ini; untuk bar tambahan sekaligus skala DPI monitornya sendiri.
        Rectangle MonBounds()
        {
            if (isPrimary) return Screen.PrimaryScreen.Bounds;
            Screen sc = Monitors.Find(device);
            if (sc != null) { lastMon = sc.Bounds; float k = Monitors.Scale(lastMon); if (k > 0) S = k; }
            return lastMon;
        }

        public MenuBar()
        {
            appBar = new AppBar(this, Native.ABE_TOP);
            // Jam cukup bangun sekali per menit (tepat di pergantian menit); baterai lewat WM_POWERBROADCAST.
            clock.Interval = MsToNextMinute();
            clock.Tick += delegate { clock.Interval = MsToNextMinute(); Redraw(); };
            hoverAnim.Tick += delegate { HoverStep(); };
            solidAnim.Tick += delegate
            {
                float t = Math.Min(1f, (float)solidClock.ElapsedMilliseconds / 150f);
                float u = 1f - t;
                solidT = solidFrom + (solidTarget - solidFrom) * (1f - u * u * u);   // OutCubic 150 ms
                if (t >= 1f) { solidT = solidTarget; solidAnim.Stop(); }
                Redraw();
            };
            MouseMove += delegate (object s, MouseEventArgs e)
            {
                HotCorner(e.Location);
                string id = HitId(e.Location); if (id != hoverId) { string old = hoverId; hoverId = id; HoverChanged(); RedrawHots(old, id, null); TrayHost.OnHover(this, id); }
            };
            MouseLeave += delegate { string oh = hoverId, op = pressedId; hoverId = null; pressedId = null; HoverChanged(); RedrawHots(oh, op, null); TrayHost.OnHover(this, null); };   // cornerArmed hanya dipasang lagi oleh gerak menjauh
            MouseDown += delegate (object s, MouseEventArgs e) { if (e.Button == MouseButtons.Left) { pressedId = HitId(e.Location); Redraw(); } TrayHost.OnMouse(HitId(e.Location), e.Button, true); };
            MouseUp += OnUp;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            appBar.Register();
            // Win+Alt+Space membuka pencarian (Alt+Space dibiarkan untuk menu jendela bawaan Windows)
            if (isPrimary) {
            Native.RegisterHotKey(Handle, 1, 0x8 | 0x1 | 0x4000, 0x20);
            // Tata jendela: Ctrl+Alt+Kiri/Kanan/Atas/Enter (kalau bentrok dengan app lain, pendaftarannya cukup gagal diam-diam)
            Native.RegisterHotKey(Handle, 10, 0x2 | 0x1 | 0x4000, 0x25);
            Native.RegisterHotKey(Handle, 11, 0x2 | 0x1 | 0x4000, 0x27);
            Native.RegisterHotKey(Handle, 12, 0x2 | 0x1 | 0x4000, 0x26);
            Native.RegisterHotKey(Handle, 13, 0x2 | 0x1 | 0x4000, 0x0D);
            ApplyMission();
            try { wtsOn = WTSRegisterSessionNotification(Handle, 0); } catch { wtsOn = false; }   // kunci sesi: riwayat clipboard dibersihkan (jendela biasa, bukan message-only)
            }
            Theme.EnableBlur(Handle, Settings.BarStyle == "glass");
            if (isPrimary) Native.RegisterShellHookWindow(Handle); // kabar jendela dibuat/ditutup, tanpa hook global
            if (isPrimary && trayChanged == null) { trayChanged = OnTrayChanged; TrayHost.Changed += trayChanged; }   // ikon tray hanya di bar utama
            Relayout();
            clock.Start();
            OnForeground(Native.GetForegroundWindow());
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            Native.UnregisterHotKey(Handle, 1);
            for (int id = 10; id <= 13; id++) Native.UnregisterHotKey(Handle, id);
            Native.DeregisterShellHookWindow(Handle);
            if (trayChanged != null) { TrayHost.Changed -= trayChanged; trayChanged = null; }   // event statis: jangan tahan bar yang dibuang
            appBar.Unregister();
            clock.Stop(); solidAnim.Stop(); hoverAnim.Stop(); hoverAmt.Clear(); if (topDwell != null) topDwell.Stop();   // bar tambahan dibuang saat monitor dicabut
            base.OnHandleDestroyed(e);
        }

        Action trayChanged;
        void OnTrayChanged() { if (IsHandleCreated && !IsDisposed) Redraw(); }   // ikon tray di menu bar berubah (thread UI)

        protected override void Dispose(bool disposing)
        {
            if (disposing && font != null) { font.Dispose(); bold.Dispose(); glyph.Dispose(); font = bold = glyph = null; }
            base.Dispose(disposing);
        }

        public override void Relayout()
        {
            if (inRelayout) return;
            if (!isPrimary && Monitors.Find(device) == null) return;   // monitor dicabut: jangan memesan area yang sudah tidak ada
            inRelayout = true;
            try
            {
                Rectangle screen = MonBounds();
                int h = (int)Math.Round(26 * S);
                int m = Settings.BarStyle == "float" ? (int)Math.Round(4 * S) : 0;   // gaya mengambang: celah di atas bar
                Rectangle bar = appBar.SetPos(screen, h + m);
                WinRect = new Rectangle(screen.Left, bar.Top, screen.Width, h + m);
                MakeFonts();
                Redraw();
            }
            finally { inRelayout = false; }
        }

        void MakeFonts()
        {
            if (font != null) { font.Dispose(); bold.Dispose(); glyph.Dispose(); }
            if (glyphFamily == null) glyphFamily = Glyphs.Family;
            font = new Font("Segoe UI", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            bold = new Font("Segoe UI Semibold", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            glyph = new Font(glyphFamily, 14f * S, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        static int MsToNextMinute()
        {
            DateTime n = DateTime.Now;
            return Math.Max(1000, (60 - n.Second) * 1000 - n.Millisecond + 50);
        }

        // Menu bar menyatu jadi solid saat ada jendela di-maximize, supaya tidak terasa dua lapis kaca.
        public void SetSolid(bool solid)
        {
            float t = solid ? 1f : 0f;
            if (t == solidTarget) return;
            solidTarget = t;
            solidFrom = solidT;
            solidClock.Restart();
            if (!solidAnim.Enabled) solidAnim.Start();
        }

        static Color Lerp(Color a, Color b, float t)
        {
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        // ---------- status (jam & baterai) ----------

        string ClockText()
        {
            DateTime now = DateTime.Now;
            return Settings.ShowDate ? now.ToString("ddd d MMM") + "   " + now.ToString("t") : now.ToString("t");
        }

        static bool HasBattery(PowerStatus p)
        {
            return (p.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0
                && (p.BatteryChargeStatus & BatteryChargeStatus.Unknown) == 0
                && p.BatteryLifePercent <= 1f;
        }

        // ---------- gambar ----------

        protected override void Render(Graphics g)
        {
            hots.Clear();
            string style = Settings.BarStyle;
            bool fl = style == "float", cl = style == "clear";
            curX = fl ? 8 * S : 0; curY = fl ? 4 * S : 0;
            float h = WinRect.Height - curY;
            float W = WinRect.Width - curX * 2;
            Color tint = Theme.Bar;
            Color baseC = fl ? Lerp(Color.FromArgb(215, tint.R, tint.G, tint.B), Theme.BarSolid, solidT)
                        : cl ? Lerp(Color.FromArgb(28, tint.R, tint.G, tint.B), Theme.BarSolid, solidT)
                        : Lerp(Theme.Bar, Theme.BarSolid, solidT);
            if (fl)
            {   // kapsul mengambang. Margin hampir transparan (alfa 1) supaya sudut layar dan tepi atas tetap menangkap mouse.
                g.SmoothingMode = SmoothingMode.AntiAlias;
                using (SolidBrush edge = new SolidBrush(Color.FromArgb(1, 0, 0, 0))) g.FillRectangle(edge, 0, 0, WinRect.Width, WinRect.Height);
                using (GraphicsPath pill = RoundRect(new RectangleF(curX, curY, W, h), 9 * S))
                {
                    using (SolidBrush bg = new SolidBrush(baseC)) g.FillPath(bg, pill);
                    using (Pen bp = new Pen(Theme.DockBorder, Math.Max(1f, S))) g.DrawPath(bp, pill);
                }
                g.TranslateTransform(curX, curY);
            }
            else using (SolidBrush bg = new SolidBrush(baseC)) g.FillRectangle(bg, 0, 0, WinRect.Width, h);

            StringFormat center = CenterFormat;
            float pad = 9 * S;

            // Kiri: logo Windows (menu sistem) + nama aplikasi aktif
            float x = 6 * S;
            float logo = 12 * S;
            RectangleF rWin = new RectangleF(x, 0, logo + pad * 2, h);
            AddHot(g, "win", rWin);
            DrawLogo(g, rWin, logo);
            x = rWin.Right;

            float nameW = Measure(g, appName, bold);
            RectangleF rApp = new RectangleF(x, 0, nameW + pad * 2, h);
            AddHot(g, "app", rApp);
            using (SolidBrush tb = new SolidBrush(Theme.Text))
            {
                g.DrawString(appName, bold, tb, rApp, center);

                // Kanan (dari kanan ke kiri): jam, baterai, kontrol cepat, cari
                float rx = W - 6 * S;
                string clockText = ClockText();
                float cwid = Measure(g, clockText, font);
                RectangleF rClock = new RectangleF(rx - cwid - pad * 2, 0, cwid + pad * 2, h);
                AddHot(g, "clock", rClock);
                g.DrawString(clockText, font, tb, rClock, center);
                rx = rClock.Left;

                PowerStatus p = SystemInformation.PowerStatus;   // dibaca sekali per gambar
                if (HasBattery(p))
                {
                    int pct = (int)Math.Round(p.BatteryLifePercent * 100);
                    string pctText = Settings.ShowBatteryPercent ? pct + "%" : "";
                    string bglyph = BatteryGlyph(pct, p.PowerLineStatus == PowerLineStatus.Online);
                    float gw = Measure(g, bglyph, glyph), tw = pctText.Length == 0 ? 0 : Measure(g, pctText, font);
                    RectangleF rBat = new RectangleF(rx - (gw + tw + 5 * S) - pad * 2, 0, gw + tw + 5 * S + pad * 2, h);
                    AddHot(g, "battery", rBat);
                    g.DrawString(pctText, font, tb, new RectangleF(rBat.X + pad, 0, tw, h), center);
                    g.DrawString(bglyph, glyph, tb, new RectangleF(rBat.X + pad + tw + 5 * S, 1 * S, gw, h), center);
                    rx = rBat.Left;
                }

                // "tray" hanya tampil kalau taskbar memang disembunyikan (ikon tray tidak terjangkau). Membuka panel
                // ikon tray wiios (TrayPanel), juga saat ikon tampil langsung di bar: panel memuat semua ikon.
                string[][] icons = Settings.HideTaskbar && Settings.ShowTray
                    ? new[] { new[] { "quick", "" }, new[] { "search", "" }, new[] { "tray", "" } }
                    : new[] { new[] { "quick", "" }, new[] { "search", "" } };
                foreach (string[] it in icons)
                {
                    float gw = Measure(g, it[1], glyph);
                    RectangleF r = new RectangleF(rx - gw - pad * 2, 0, gw + pad * 2, h);
                    AddHot(g, it[0], r);
                    g.DrawString(it[1], glyph, tb, new RectangleF(r.X, 1 * S, r.Width, h), center);
                    rx = r.Left;
                }
                if (TrayHost.Active) rx = TrayHost.Paint(g, rx, h, S, new Point(WinRect.X + (int)curX, WinRect.Y + (int)curY), AddHot);   // ikon tray langsung di bar
            }
        }

        // Format teks dipakai bersama tiap frame (tidak dibuat ulang), hanya dipakai dari thread UI.
        static readonly StringFormat CenterFormat = MakeCenterFormat();
        static StringFormat MakeCenterFormat()
        {
            StringFormat f = new StringFormat(StringFormatFlags.NoWrap | StringFormatFlags.NoClip);
            f.Trimming = StringTrimming.None;
            f.Alignment = StringAlignment.Center;
            f.LineAlignment = StringAlignment.Center;
            return f;
        }

        static string BatteryGlyph(int pct, bool charging)
        {
            int n = Math.Max(0, Math.Min(10, (int)Math.Round(pct / 10.0)));
            if (charging) return n >= 10 ? "" : ((char)(0xE85A + Math.Min(n, 9))).ToString();
            return n >= 10 ? "" : ((char)(0xE850 + n)).ToString();
        }

        float curX, curY;   // geseran gambar saat gaya mengambang (0 pada gaya lain)

        // Gaya menu bar berubah: blur nyala hanya pada gaya kaca; tata letak dan gambar ulang.
        public void ApplyStyle()
        {
            if (!IsHandleCreated) return;
            Theme.EnableBlur(Handle, Settings.BarStyle == "glass");
            Relayout();
        }

        void AddHot(Graphics g, string id, RectangleF r)
        {
            Hot hot = new Hot(); hot.Id = id; hot.R = new RectangleF(r.X + curX, r.Y + curY, r.Width, r.Height); hots.Add(hot);   // curX/curY: geseran gaya mengambang
            float amt;
            if (!hoverAmt.TryGetValue(id, out amt)) amt = id == hoverId && !hoverAnim.Enabled ? 1f : 0f;
            if (id != pressedId && amt <= 0.001f) return;
            Color c;
            if (id == pressedId) c = Theme.Pressed;
            else
            {
                Color hv = Theme.Hover;
                float e = amt * (2f - amt);   // OutQuad: muncul cepat, hilang lembut
                c = Color.FromArgb((int)(hv.A * e), hv.R, hv.G, hv.B);
            }
            RectangleF hr = new RectangleF(r.X + 2 * S, r.Y + 3 * S, r.Width - 4 * S, r.Height - 6 * S);
            using (GraphicsPath p = RoundRect(hr, 5 * S))
            using (SolidBrush b = new SolidBrush(c))
                g.FillPath(b, p);
        }

        // hoverId berganti: tombol baru mulai menyala, yang lama mulai padam.
        void HoverChanged()
        {
            if (hoverId != null && !hoverAmt.ContainsKey(hoverId)) hoverAmt[hoverId] = 0f;
            if (hoverAmt.Count > 0 && IsHandleCreated && !hoverAnim.Enabled) hoverAnim.Start();
        }

        void HoverStep()
        {
            float dt = hoverAnim.DtMs;
            bool moving = false;
            Rectangle d = Rectangle.Empty;
            bool full = false;
            foreach (string id in new List<string>(hoverAmt.Keys))
            {
                float v = hoverAmt[id], target = id == hoverId ? 1f : 0f;
                v = target > v ? Math.Min(1f, v + dt / HoverInMs) : Math.Max(0f, v - dt / HoverOutMs);
                if (v <= 0f && target <= 0f) hoverAmt.Remove(id); else hoverAmt[id] = v;
                if (v != target) moving = true;
                RectangleF r = HotRect(id);
                if (r.IsEmpty) { full = true; continue; }
                Rectangle ri = Rectangle.Inflate(Rectangle.Truncate(r), 3, 1);
                d = d.IsEmpty ? ri : Rectangle.Union(d, ri);
            }
            if (!moving) hoverAnim.Stop();
            if (!full && !d.IsEmpty && IsHandleCreated) RedrawDirty = d;
            Redraw();
        }

        void DrawLogo(Graphics g, RectangleF r, float size)
        {
            float gap = Math.Max(1f, 1.2f * S);
            float q = (size - gap) / 2f;
            float x0 = r.X + (r.Width - size) / 2f, y0 = (r.Height - size) / 2f;
            using (SolidBrush b = new SolidBrush(Theme.Text))
            {
                g.FillRectangle(b, x0, y0, q, q);
                g.FillRectangle(b, x0 + q + gap, y0, q, q);
                g.FillRectangle(b, x0, y0 + q + gap, q, q);
                g.FillRectangle(b, x0 + q + gap, y0 + q + gap, q, q);
            }
        }

        static float Measure(Graphics g, string s, Font f)
        {
            using (StringFormat sf = (StringFormat)StringFormat.GenericTypographic.Clone())
            {
                sf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces;
                // sedikit ruang ekstra: DrawString dengan StringFormat biasa butuh lebih lebar dari ukuran tipografis
                return (float)Math.Ceiling(g.MeasureString(s, f, PointF.Empty, sf).Width + f.Size * 0.3f);
            }
        }

        // Gambar ulang hanya persegi tombol yang berubah (sorotan hover), bukan seluruh bar selebar layar.
        void RedrawHots(string a, string b, string c)
        {
            Rectangle d = Rectangle.Empty;
            foreach (string id in new[] { a, b, c })
            {
                if (id == null) continue;
                RectangleF r = HotRect(id);
                if (r.IsEmpty) { d = Rectangle.Empty; break; }
                Rectangle ri = Rectangle.Inflate(Rectangle.Truncate(r), 3, 1);
                d = d.IsEmpty ? ri : Rectangle.Union(d, ri);
            }
            if (!d.IsEmpty && IsHandleCreated) RedrawDirty = d;
            Redraw();
        }

        string HitId(Point p)
        {
            foreach (Hot h in hots) if (h.R.Contains(p)) return h.Id;
            return null;
        }

        RectangleF HotRect(string id)
        {
            foreach (Hot h in hots) if (h.Id == id) return h.R;
            return RectangleF.Empty;
        }

        // ---------- sudut layar (hot corners) ----------
        // Menu bar membentang selebar layar di tepi atas, jadi kedua sudut atas bisa dideteksi dari gerak mouse
        // di menu bar sendiri: tanpa hook dan tanpa timer. Aksi jalan sekali, lalu siap lagi setelah kursor menjauh.
        bool cornerArmed = true;

        // Tepi atas tengah (±110 DIP): tahan 0,3 dtk untuk membuka panel cepat notch saat notch tersembunyi.
        Timer topDwell;

        void TopCenter(Point p)
        {
            if (!isPrimary) return;   // notch hanya di monitor utama
            bool zone = Settings.ShowNotch && p.Y <= Math.Max(2, (int)(2 * S)) && Math.Abs(p.X - WinRect.Width / 2f) <= 110 * S;
            if (!zone) { if (topDwell != null) topDwell.Stop(); return; }
            if (topDwell == null)
            {
                topDwell = new Timer(); topDwell.Interval = 300;
                topDwell.Tick += delegate
                {
                    topDwell.Stop();
                    Point c = PointToClient(Cursor.Position);
                    if (c.Y <= Math.Max(2, (int)(2 * S)) + 1 && Math.Abs(c.X - WinRect.Width / 2f) <= 110 * S) Program.OpenNotchQuick();
                };
            }
            if (!topDwell.Enabled) topDwell.Start();
        }

        // Mission Control: Ctrl+Alt+Bawah (semua jendela), Ctrl+Alt+Shift+Bawah (app aktif). Gagal daftar = diam-diam.
        [System.Runtime.InteropServices.DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
        bool wtsOn, missionKeys, switcherKeys, stepKeys;
        public void ApplyMission()
        {
            if (!isPrimary || !IsHandleCreated) return;
            bool want = Settings.MissionOn && Settings.MissionKeys;
            if (want != missionKeys)
            {
                missionKeys = want;
                if (want)
                {
                    Native.RegisterHotKey(Handle, 14, 0x2 | 0x1 | 0x4000, 0x28);
                    Native.RegisterHotKey(Handle, 15, 0x2 | 0x1 | 0x4 | 0x4000, 0x28);
                }
                else { Native.UnregisterHotKey(Handle, 14); Native.UnregisterHotKey(Handle, 15); }
            }
            bool sw = Settings.SwitcherOn && Settings.SwitcherKeys;
            if (sw != switcherKeys)
            {
                switcherKeys = sw;
                if (sw) Native.RegisterHotKey(Handle, 16, 0x2 | 0x1 | 0x4000, 0x57);   // Ctrl+Alt+W
                else Native.UnregisterHotKey(Handle, 16);
            }
            if (Settings.StepKeys != stepKeys)
            {
                stepKeys = Settings.StepKeys;
                if (stepKeys)
                {   // Ctrl+Alt+Shift+Kanan / Kiri: app berikutnya / sebelumnya (bisa dipasangkan ke geser tiga jari)
                    Native.RegisterHotKey(Handle, 17, 0x2 | 0x1 | 0x4 | 0x4000, 0x27);
                    Native.RegisterHotKey(Handle, 18, 0x2 | 0x1 | 0x4 | 0x4000, 0x25);
                }
                else { Native.UnregisterHotKey(Handle, 17); Native.UnregisterHotKey(Handle, 18); }
            }
        }

        void HotCorner(Point p)
        {
            TopCenter(p);
            int edge = Math.Max(2, (int)(2 * S));
            bool left = p.X <= edge && p.Y <= edge, right = p.X >= WinRect.Width - 1 - edge && p.Y <= edge;
            if (!left && !right)
            {
                if (p.X > 40 * S && p.X < WinRect.Width - 40 * S || p.Y > edge + 6) cornerArmed = true;
                return;
            }
            if (!cornerArmed || Control.MouseButtons != MouseButtons.None) return;
            cornerArmed = false;
            RunCorner(left ? Settings.HotCornerLeft : Settings.HotCornerRight);
        }

        static void RunCorner(string action)
        {
            switch (action)
            {
                case "taskview": KeyInput.Win(0x09); break;   // Win+Tab
                case "desktop": KeyInput.Win(0x44); break;    // Win+D
                case "search": Program.ShowLauncher(); break;
                case "notif": KeyInput.Win(0x4E); break;      // Win+N
                case "mission": MissionControl.Toggle(false); break;
                case "appexpose": MissionControl.Toggle(true); break;
            }
        }

        // ---------- interaksi ----------

        void OnUp(object sender, MouseEventArgs e)
        {
            string id = HitId(e.Location);
            string was = pressedId;
            pressedId = null;
            Redraw();
            if (id != null && id.StartsWith("ti:"))   // ikon tray di menu bar (TrayHost)
            {
                if (id != "ti:more") TrayHost.OnMouse(id, e.Button, false);
                else if (e.Button == MouseButtons.Left && id == was && !OutsideClick.JustClosed("bar:trayover"))
                    ShowMenu(TrayHost.OverflowMenu(), new Point((int)HotRect(id).Left, WinRect.Height), "bar:trayover");
                return;
            }
            if (e.Button != MouseButtons.Left || id == null || id != was) return;
            Point below = new Point((int)HotRect(id).Left, WinRect.Height);
            // Menu yang barusan ditutup oleh klik di tombol yang sama: klik itu berarti "tutup", bukan "buka lagi".
            if ((id == "win" || id == "app" || id == "battery" || id == "clock") && OutsideClick.JustClosed("bar:" + id)) { hoverId = null; HoverChanged(); Redraw(); return; }
            switch (id)
            {
                case "win": ShowMenu(SystemMenu(), below, "bar:win"); break;
                case "app": ShowMenu(AppMenu(), below, "bar:app"); break;
                case "search": Program.ShowLauncher(); break;
                case "tray":   // panel ikon tray wiios (Laragon, Discord, dll.); klik ulang menutup (lihat TrayPanel.Toggle)
                    {
                        RectangleF tr = HotRect("tray");
                        TrayPanel.Toggle(new Rectangle(WinRect.X + (int)tr.X, WinRect.Y, (int)tr.Width, WinRect.Height));
                        break;
                    }
                case "quick":   // Pusat Kontrol wiios, turun tepat di bawah ikon Wi-Fi
                    {
                        RectangleF qr = HotRect("quick");
                        Program.ShowControlCenter(WinRect.X + (int)qr.Right + (int)(60 * S), WinRect.Bottom + (int)(4 * S));
                        break;
                    }
                case "clock":
                    if (Settings.WeekNumber || Settings.WorldZones.Length > 0) ShowMenu(ClockMenu(), below, "bar:clock");   // jam dunia / nomor minggu
                    else KeyInput.Win(0x4E);   // Win+N  (notifikasi & kalender)
                    break;
                case "battery": ShowMenu(BatteryMenu(), below, "bar:battery"); break;
            }
            hoverId = null;
            HoverChanged();
            Redraw();
        }

        // Menu jam: nomor minggu dan jam dunia (lokal, tanpa jaringan), lalu tautan ke notifikasi Windows.
        static ContextMenu ClockMenu()
        {
            ContextMenu cm = new ContextMenu();
            DateTime now = DateTime.Now;
            if (Settings.WeekNumber)
            {
                int wk = System.Globalization.CultureInfo.CurrentCulture.Calendar.GetWeekOfYear(now, System.Globalization.CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
                MenuItem w = new MenuItem("Minggu ke-" + wk + " \u00B7 " + now.ToString("dddd, d MMMM yyyy")); w.Enabled = false; cm.MenuItems.Add(w);
            }
            int shown = 0;
            foreach (string raw in Settings.WorldZones.Split(';'))
            {
                string id = raw.Trim();
                if (id.Length == 0 || shown >= 5) continue;
                try
                {
                    TimeZoneInfo tz = TimeZoneInfo.FindSystemTimeZoneById(id);
                    string n = tz.DisplayName;
                    int p = n.IndexOf(") ");
                    if (p >= 0) n = n.Substring(p + 2);
                    int c = n.IndexOf(',');
                    if (c > 0) n = n.Substring(0, c);
                    DateTime t = TimeZoneInfo.ConvertTime(now, tz);
                    MenuItem z = new MenuItem(n + " \u00B7 " + t.ToString("ddd HH'.'mm")); z.Enabled = false; cm.MenuItems.Add(z);
                    shown++;
                }
                catch { }   // ID zona tidak dikenal di PC ini: dilewati
            }
            if (cm.MenuItems.Count > 0) cm.MenuItems.Add("-");
            cm.MenuItems.Add("Notifikasi dan kalender Windows", delegate { KeyInput.Win(0x4E); });
            return cm;
        }

        // Menu baterai ala macOS: status di atas, tautan ke pengaturan di bawah.
        static ContextMenu BatteryMenu()
        {
            ContextMenu cm = new ContextMenu();
            PowerStatus p = SystemInformation.PowerStatus;
            int pct = (int)Math.Round(p.BatteryLifePercent * 100);
            string state;
            if (p.PowerLineStatus == PowerLineStatus.Online)
                state = pct >= 100 ? "Terisi penuh" : "Sedang mengisi";
            else if (p.BatteryLifeRemaining > 0)
            {
                TimeSpan t = TimeSpan.FromSeconds(p.BatteryLifeRemaining);
                state = "Sisa sekitar " + (t.Hours > 0 ? t.Hours + " j " : "") + t.Minutes + " m";
            }
            else state = "Memakai baterai";
            // Baris status bisa diklik (ke detail pemakaian baterai), jadi teksnya tetap kontras penuh.
            cm.MenuItems.Add("Baterai " + pct + "%, " + state.ToLowerInvariant(),
                delegate { Shell.Open("ms-settings:batterysaver-usagedetails"); });
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Penghemat baterai…", delegate { Shell.Open("ms-settings:batterysaver"); });
            cm.MenuItems.Add("Mode daya…", delegate { Shell.Open("ms-settings:powersleep"); });
            return cm;
        }

        ContextMenu SystemMenu()
        {
            ContextMenu cm = new ContextMenu();
            cm.MenuItems.Add("Tentang PC ini", delegate { Shell.Open("ms-settings:about"); });
            cm.MenuItems.Add("Pengaturan Sistem…", delegate { Shell.Open("ms-settings:"); });
            cm.MenuItems.Add("Pengaturan wiios…", delegate { Program.OpenSettings(); });
            cm.MenuItems.Add("-");
            // Fitur bawaan Windows, dipanggil lewat pintasan/URI resminya
            cm.MenuItems.Add("Widget", delegate { KeyInput.Win(0x57); });                    // Win+W
            cm.MenuItems.Add("Tangkapan layar", delegate { Shell.Open("ms-screenclip:"); });
            cm.MenuItems.Add("Task View", delegate { KeyInput.Win(0x09); });                 // Win+Tab
            cm.MenuItems.Add("Game Bar", delegate { KeyInput.Win(0x47); });                  // Win+G
            cm.MenuItems.Add("Phone Link", delegate { Shell.Launch("aumid:Microsoft.YourPhone_8wekyb3d8bbwe!App"); });
            cm.MenuItems.Add("Start Windows", delegate { KeyInput.Tap(0x5B); });
            cm.MenuItems.Add("-");
            MenuItem dock = new MenuItem("Dock && desktop");
            MenuItem tb = new MenuItem("Sembunyikan taskbar Windows", delegate { Program.ToggleTaskbar(); });
            tb.Checked = Settings.HideTaskbar;
            dock.MenuItems.Add(tb);
            dock.MenuItems.Add("Edit daftar Dock…", delegate { Program.EditPins(); });
            dock.MenuItems.Add("Ambil ulang pin dari taskbar Windows", delegate { Program.ReimportPins(); });
            dock.MenuItems.Add("Tampilkan semua folder di Dock", delegate { Program.RestoreFolderPins(true); });
            dock.MenuItems.Add("-");
            dock.MenuItems.Add("Rapikan Desktop…", delegate { Program.TidyDesktop(); });
            MenuItem untidy = new MenuItem("Kembalikan desktop", delegate { Program.UntidyDesktop(); });
            untidy.Enabled = DesktopTidy.HasLog || Settings.TidyHidIcons;
            dock.MenuItems.Add(untidy);
            cm.MenuItems.Add(dock);
            MenuItem auto = new MenuItem("Jalankan wiios saat login", delegate { Settings.AutoStart = !Settings.AutoStart; });
            auto.Checked = Settings.AutoStart;
            cm.MenuItems.Add(auto);
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Task Manager", delegate { Shell.Open("taskmgr.exe"); });
            cm.MenuItems.Add("Sleep", delegate { Application.SetSuspendState(PowerState.Suspend, false, false); });
            cm.MenuItems.Add("Restart…", delegate { Power("/r /t 0", "Restart komputer sekarang?"); });
            cm.MenuItems.Add("Matikan…", delegate { Power("/s /t 0", "Matikan komputer sekarang?"); });
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Kunci Layar", delegate { Native.LockWorkStation(); });
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Keluar dari wiios", delegate { Application.Exit(); });
            return cm;
        }

        static void Power(string args, string question)
        {
            if (MessageBox.Show(question, "wiios", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2, MessageBoxOptions.DefaultDesktopOnly) != DialogResult.Yes) return;
            ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", args);
            psi.CreateNoWindow = true; psi.UseShellExecute = false;
            using (Process.Start(psi)) { }
        }

        ContextMenu AppMenu()
        {
            ContextMenu cm = new ContextMenu();
            IntPtr target = appHwnd;
            if (target == IntPtr.Zero || !Native.IsWindow(target))
            {
                cm.MenuItems.Add("Buka File Explorer", delegate { Shell.Open("explorer.exe"); });
                return cm;
            }
            string[] info = WindowTracker.InfoFor(target);
            string launch = info == null ? null : WindowTracker.LaunchFor(info[0], info[1], target);
            List<IntPtr> siblings = SameApp(target, info);

            if (launch != null && !launch.StartsWith("hwnd:"))
                cm.MenuItems.Add("Jendela baru", delegate { Shell.Launch(launch); });
            cm.MenuItems.Add("Sembunyikan " + appName, delegate { foreach (IntPtr h in siblings) Native.ShowWindowAsync(h, Native.SW_MINIMIZE); });
            cm.MenuItems.Add("Sembunyikan lainnya", delegate { WindowOps.MinimizeOthers(siblings); });
            cm.MenuItems.Add("-");

            MenuItem arrange = new MenuItem("Tata jendela");
            arrange.MenuItems.Add("Kiri ½\tCtrl+Alt+←", delegate { WindowOps.Place(target, "left"); });
            arrange.MenuItems.Add("Kanan ½\tCtrl+Alt+→", delegate { WindowOps.Place(target, "right"); });
            arrange.MenuItems.Add("Tengah\tCtrl+Alt+Enter", delegate { WindowOps.Place(target, "center"); });
            arrange.MenuItems.Add("Penuh\tCtrl+Alt+↑", delegate { WindowOps.Place(target, "full"); });
            arrange.MenuItems.Add("-");
            arrange.MenuItems.Add("Tata letak Windows (Snap)…", delegate { Native.SetForegroundWindow(target); KeyInput.Win(0x5A); });
            cm.MenuItems.Add(arrange);
            if (Native.IsZoomed(target)) cm.MenuItems.Add("Kembalikan ukuran", delegate { Native.ShowWindowAsync(target, Native.SW_RESTORE); });
            else cm.MenuItems.Add("Perbesar", delegate { Native.ShowWindowAsync(target, Native.SW_MAXIMIZE); });
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Riwayat clipboard", delegate { Native.SetForegroundWindow(target); KeyInput.Win(0x56); });   // Win+V
            cm.MenuItems.Add("Emoji", delegate { Native.SetForegroundWindow(target); KeyInput.Win(0xBE); });               // Win+.

            if (siblings.Count > 1)
            {
                cm.MenuItems.Add("-");
                foreach (IntPtr h in siblings)
                {
                    IntPtr hh = h;
                    string t = WindowTracker.Title(h);
                    if (t.Length > 60) t = t.Substring(0, 57) + "…";
                    MenuItem w = new MenuItem(t.Replace("&", "&&"), delegate { WindowTracker.Activate(hh); });
                    w.Checked = h == target;
                    cm.MenuItems.Add(w);
                }
            }
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Tutup jendela", delegate { Native.PostMessage(target, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero); });
            cm.MenuItems.Add("Keluar dari " + appName, delegate
            {
                foreach (IntPtr h in siblings) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            });
            return cm;
        }

        // Semua jendela milik aplikasi yang sama (dikelompokkan seperti di Dock).
        static List<IntPtr> SameApp(IntPtr target, string[] info)
        {
            List<IntPtr> list = new List<IntPtr>();
            if (info != null)
                foreach (WinGroup g in WindowTracker.Groups())
                    if (g.Windows.Contains(target)) { list.AddRange(g.Windows); break; }
            if (!list.Contains(target)) list.Insert(0, target);
            return list;
        }

        // Dipanggil oleh hook saat jendela aktif berganti.
        public void OnForeground(IntPtr h)
        {
            if (isPrimary) Monitors.OnForeground(h);
            if (h == IntPtr.Zero) return;
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == selfPid) return;
            string cls = WindowTracker.ClassName(h);
            string name;
            if (cls == "Progman" || cls == "WorkerW") { name = "Desktop"; appHwnd = IntPtr.Zero; }
            else if (!WindowTracker.IsAppWindow(h)) return;
            else { name = Names.ForWindow(h); appHwnd = h; }
            if (string.IsNullOrEmpty(name)) name = "Aplikasi";
            if (name.Length > 40) name = name.Substring(0, 38).TrimEnd() + "…";   // judul panjang tidak menutupi bar
            if (name != appName) { appName = name; Redraw(); }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x02B1 && isPrimary && m.WParam.ToInt32() == 7) ClipHistory.OnLock();   // WTS_SESSION_LOCK
            if (m.Msg == 0x0312) // WM_HOTKEY
            {
                int id = m.WParam.ToInt32();
                if (id == 1) Program.ShowLauncher();
                else if (id == 14 || id == 15) MissionControl.Toggle(id == 15);
                else if (id == 16) MissionControl.ToggleSwitcher();
                else if (id == 17 || id == 18) AppStep.Step(id == 17 ? 1 : -1);
                else if (id >= 10 && id <= 13)
                {
                    IntPtr fg = Native.GetForegroundWindow();
                    if (WindowTracker.IsAppWindow(fg)) WindowOps.Place(fg, id == 10 ? "left" : id == 11 ? "right" : id == 12 ? "full" : "center");
                }
                return;
            }
            if (shellMsg != 0 && m.Msg == shellMsg)
            {
                // Hanya kejadian yang mengubah daftar aplikasi. HSHELL_REDRAW (judul berubah: tab browser, pemutar musik)
                // datang terus-menerus, jadi hanya dipakai untuk jendela yang belum dikenal.
                int code = m.WParam.ToInt32();
                if (code == 1 || code == 2 || code == 13 || (code == 6 && !WindowTracker.IsKnown(m.LParam))) Program.OnShellEvent();
                else if (code == 6) Program.OnTitleChanged(m.LParam);
                return;
            }
            if (!isPrimary && wiiosMsg != 0 && m.Msg == wiiosMsg) return;   // perintah ditangani bar utama saja
            if (wiiosMsg != 0 && m.Msg == wiiosMsg) { int code = m.WParam.ToInt32(); if (code < 1 || code > 6) return; BeginInvoke(new MethodInvoker(delegate { Program.OnWiiosMessage(code); })); return; }
            if (m.Msg == 0x001E) // WM_TIMECHANGE: jam disinkronkan/diubah
            {
                System.Globalization.CultureInfo.CurrentCulture.ClearCachedData();
                TimeZoneInfo.ClearCachedData();
                clock.Interval = MsToNextMinute(); Redraw();
            }
            if (m.Msg == 0x0218) // WM_POWERBROADCAST: baterai berubah / kembali dari sleep
            {
                int ev = m.WParam.ToInt32();
                if (ev == 0x000A || ev == 0x0012 || ev == 0x0007) { clock.Interval = MsToNextMinute(); Redraw(); }
            }
            if (m.Msg == 0x0047 && appBar != null) appBar.NotifyPosChanged(); // WM_WINDOWPOSCHANGED
            if (appBar != null && m.Msg == appBar.CallbackMsg)
            {
                int code = m.WParam.ToInt32();
                if (code == Native.ABN_POSCHANGED) BeginInvoke(new MethodInvoker(Relayout));
                else if (code == Native.ABN_FULLSCREENAPP && !isPrimary) Monitors.SetFullscreen(this, m.LParam != IntPtr.Zero);
                else if (code == Native.ABN_FULLSCREENAPP) Program.SetFullscreen(this, m.LParam != IntPtr.Zero);
                return;
            }
            if (taskbarCreated != 0 && m.Msg == taskbarCreated)
            {
                appBar.Reset(); appBar.Register();
                BeginInvoke(new MethodInvoker(Relayout));
            }
            base.WndProc(ref m);
        }
    }
}
