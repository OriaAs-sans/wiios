using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace Wiios
{
    internal sealed class DockItem
    {
        public string Launch;     // path .exe/.lnk, "aumid:...", "hwnd:..." atau "trash"
        public string Name;
        public bool Pinned, IsSeparator, IsTrash;
        public List<IntPtr> Windows = new List<IntPtr>();
        public int Here = -1;     // Dock per monitor: jumlah jendela di monitor Dock ini (-1 = semua dihitung)
        public Bitmap Icon;
        public float BaseC, X, W, Scale = 1f;
        // Animasi susunan (Dock.BeginReflow): identitas, kehadiran 0..1 (null = hadir penuh), geser X (null = diam).
        internal string Key;
        internal SpringValue Pres, Off;
        internal bool Leaving;                // sedang menghilang (tidak ada lagi di daftar; hanya digambar)
        internal Bitmap Ghost;                // salinan ikon milik item yang menghilang (cache bisa membuang aslinya)
        internal float OldC;                  // posisi layar sebelum susunan berubah (NaN = item baru)
        public bool Running { get { return Windows.Count > 0; } }
        public bool IsFolder { get { return Folders.IsFolder(Launch); } }
        public bool CanLaunch { get { return !IsSeparator && !IsTrash && !IsFolder && Launch != null && !Launch.StartsWith("hwnd:"); } }
    }

    // Dock bawah. Tidak memesan area layar: jendela yang di-maximize memakai layar penuh,
    // dan dock menyingkir saat tertimpa jendela, lalu muncul lagi saat kursor menyentuh tepi bawah.
    internal sealed class Dock : AlphaWindow
    {
        readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        readonly VTimer anim = new VTimer();     // selaras vblank, hanya menyala selama ada gerak
        readonly Timer debounce = new Timer();   // kejadian jendela -> refresh (sekali jalan, digabung)
        readonly Timer hideDelay = new Timer();  // jeda sebelum dock turun setelah kursor pergi
        readonly Timer upWatch = new Timer();    // Dock tidak pernah foreground: WM_LBUTTONUP di luar jendela tidak datang
        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        List<DockItem> items = new List<DockItem>();
        List<PinSpec> pins;
        bool needsRender, inRelayout, mouseInside, listDirty = true;
        int pressed = -1, lastPx;
        string pressedLaunch;                    // item yang ditekan (indeks bisa bergeser kalau daftar berubah)
        bool dragging;                           // ikon yang di-pin sedang digeser untuk mengubah urutan
        int downX;
        float hover, hoverTarget, mouseX = -100000f;
        // Magnify: pegas teredam kritis untuk besar zoom dan posisi kursor yang diikuti (mx = mouseX diperhalus).
        readonly SpringValue hoverS = new SpringValue(), mouseS = new SpringValue();
        float mx = -100000f;
        // Animasi susunan: draw = items + ikon yang sedang menghilang, dalam urutan tergambar.
        List<DockItem> draw = new List<DockItem>();
        static readonly SpringSpec InSpring = new SpringSpec(0.25f, 0.8f);    // ikon baru: sedikit melewati 1
        static readonly SpringSpec OutSpring = new SpringSpec(0.18f, 1f);     // ikon hilang
        static readonly SpringSpec MoveSpring = new SpringSpec(0.25f, 1f);    // geser ke posisi baru
        float hideFrom, hideSeen, hideElapsed;
        float hideT, hideTarget;                // 0 = terlihat, 1 = tersembunyi
        string signature = "";
        float B, M, gap, padX, padY, margin, sepW, bgH, radius;
        int screenX, screenW, dockBottom, winH;
        Rectangle restBg;                        // latar dock (posisi diam) dalam koordinat layar
        readonly ImageAttributes pressedAttr = new ImageAttributes();
        Font tipFont;
        // Pantulan ikon saat app diluncurkan: launch -> waktu mulai (ms pada bounceClock).
        readonly Dictionary<string, long> bounces = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        readonly System.Diagnostics.Stopwatch bounceClock = System.Diagnostics.Stopwatch.StartNew();
        static readonly float[] BounceAmp = { 1f, 0.6f, 0.35f };
        const float BounceMs = 380f, BounceH = 14f;
        float tipFontScale;
        // Dock di monitor lain (Settings.AllMonitors, lihat Monitors.cs). Dock utama tetap Program.dock.
        readonly bool isPrimary = true;
        readonly string device;
        Rectangle monBounds;

        public Dock(string device) : this() { isPrimary = false; this.device = device; }
        public bool IsPrimary { get { return isPrimary; } }
        internal Rectangle MonitorBounds { get { return monBounds; } }
        internal int IconPxInUse { get { return lastPx; } }
        internal bool Dragging { get { return dragging; } }
        internal List<DockItem> Items { get { return items; } }
        internal void Rebuild() { RefreshWindows(true); }

        public Dock()
        {
            AllowDrop = true;
            pins = Settings.LoadPins();
            if (pins == null) { pins = new List<PinSpec>(); StartPinsRetry(); }
            anim.Interval = 0; anim.Tick += AnimTick;
            hoverS.Spec = new SpringSpec(0.22f, 1f);
            mouseS.Spec = new SpringSpec(0.18f, 1f);
            mouseS.Snap(mx);
            debounce.Interval = 120;
            debounce.Tick += delegate
            {
                debounce.Stop();
                if (listDirty && !dragging) { listDirty = false; RefreshWindows(false); }
                UpdateAutoHide();
            };
            hideDelay.Interval = 600;
            hideDelay.Tick += delegate { hideDelay.Stop(); UpdateAutoHide(); };
            upWatch.Interval = 30;
            upWatch.Tick += delegate
            {
                int vk = SystemInformation.MouseButtonsSwapped ? 0x02 : 0x01;
                if ((GetAsyncKeyState(vk) & 0x8000) != 0) return;
                upWatch.Stop();
                if (pressed < 0 && !dragging) return;            // MouseUp sudah datang normal
                Point c = PointToClient(Cursor.Position);
                OnUp(this, new MouseEventArgs(MouseButtons.Left, 1, c.X, c.Y, 0));
                if (!ClientRectangle.Contains(c)) { mouseInside = false; hoverTarget = 0; StartAnim(); hideDelay.Start(); }
            };
            MouseMove += OnMove;
            MouseLeave += delegate
            {
                DockPreview.Track(this);   // pratinjau jendela: tutup setelah jeda bila kursor tidak masuk ke pratinjau
                if (dragging) return;   // sedang menggeser ikon: tunggu tombol mouse dilepas
                hoverTarget = 0; pressed = -1; mouseInside = false; StartAnim(); hideDelay.Start();
            };
            MouseDown += delegate (object s, MouseEventArgs e)
            {
                DockPreview.Suppress(this);   // klik di Dock menutup pratinjau jendela
                if (e.Button != MouseButtons.Left) return;
                pressed = e.Y >= IconTop() ? HitIndex(e.X) : -1;
                pressedLaunch = pressed >= 0 ? items[pressed].Launch : null;
                downX = e.X; dragging = false;
                upWatch.Start();
                needsRender = true; StartAnim();
            };
            MouseUp += OnUp;
            ColorMatrix cmx = new ColorMatrix();
            cmx.Matrix00 = cmx.Matrix11 = cmx.Matrix22 = 0.65f;
            pressedAttr.SetColorMatrix(cmx);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            Relayout();
        }

        // Dipanggil saat ada jendela dibuat/ditutup: daftar aplikasi perlu dibaca ulang.
        public void MarkDirty()
        {
            listDirty = true;
            if (isPrimary && Monitors.Active) Monitors.MarkDocks(true);   // Dock monitor lain ikut membaca ulang
            if (!debounce.Enabled) debounce.Start();
        }

        // Dipanggil saat jendela dipindah/diubah ukuran: cukup cek apakah dock tertimpa (jauh lebih murah).
        public void MarkLayoutDirty()
        {
            if (isPrimary && Monitors.Active) Monitors.MarkDocks(false);   // jendela bisa menimpa Dock monitor lain
            if (!debounce.Enabled) debounce.Start();
        }

        // Jendela aktif berganti / di-minimize / selesai digeser: dengan Dock per monitor, titik "berjalan" per monitor
        // bisa berubah, jadi daftarnya dibaca ulang. Satu monitor: cukup cek tertimpa seperti biasa.
        public void MarkPlacementDirty()
        {
            if (Monitors.Active) MarkDirty(); else MarkLayoutDirty();
        }

        public void ReloadPins()
        {
            if (isPrimary) Monitors.ReloadPins();   // Dock monitor lain ikut membaca pins.txt
            List<PinSpec> p = Settings.LoadPins();
            if (p == null) { StartPinsRetry(); return; }   // berkas sedang dikunci: coba lagi sebentar lagi
            pinsLoaded = true;
            pins = p;
            RefreshWindows(true);
        }

        // pins.txt gagal dibaca (dikunci antivirus/OneDrive): jangan pernah menimpanya dengan daftar kosong.
        bool pinsLoaded = true;
        Timer pinsRetry;

        void StartPinsRetry()
        {
            pinsLoaded = false;
            if (pinsRetry == null)
            {
                pinsRetry = new Timer(); pinsRetry.Interval = 1000;
                pinsRetry.Tick += delegate
                {
                    List<PinSpec> p = Settings.LoadPins();
                    if (p == null) return;
                    pinsRetry.Stop(); pinsLoaded = true; pins = p; RefreshWindows(true);
                };
            }
            if (!pinsRetry.Enabled) pinsRetry.Start();
        }

        void SavePinsSafe() { if (pinsLoaded) { Settings.SavePins(pins); Monitors.PinsSaved(this); } }

        public override void Relayout()
        {
            if (inRelayout) return;
            inRelayout = true;
            try
            {
                Screen scr = isPrimary ? Screen.PrimaryScreen : Monitors.Find(device);
                if (scr == null) return;   // monitornya baru dicabut: Monitors membuang Dock ini sebentar lagi
                if (!isPrimary) { float k = Monitors.Scale(scr.Bounds); if (k > 0) S = k; }
                monBounds = scr.Bounds;
                B = Settings.IconSize * S; M = Settings.Magnify;
                gap = 4 * S; padX = 6 * S; padY = 6 * S; margin = 6 * S; sepW = 13 * S; radius = 18 * S;
                bgH = B + padY * 2;
                screenX = scr.Bounds.Left; screenW = scr.Bounds.Width;
                // Taskbar disembunyikan: dock di tepi layar. Taskbar tampil: dock di atasnya.
                // Monitor lain: selalu di atas area kerja (taskbar kedua yang tampil tetap di bawah Dock).
                dockBottom = Settings.HideTaskbar && isPrimary ? scr.Bounds.Bottom : scr.WorkingArea.Bottom;
                winH = (int)Math.Ceiling(bgH + margin + B * (M - 1) + 46 * S + BounceH * S);   // + ruang pantulan (transparan, tembus klik)
                RefreshWindows(true);
                UpdateAutoHide();
            }
            finally { inRelayout = false; }
        }

        // ---------- daftar item ----------

        int IconPx()
        {
            int need = (int)Math.Ceiling(B * M);
            foreach (int s in new[] { 48, 64, 96, 128, 256 }) if (s >= need) return s;
            return 256;
        }

        static bool Matches(string launch, WinGroup g)
        {
            if (Links.IsLink(launch)) return Links.Matches(launch, g);
            if (launch.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
                return g.Aumid != null && string.Equals(g.Aumid, launch.Substring(6), StringComparison.OrdinalIgnoreCase);
            return g.Exe != null && string.Equals(g.Exe, launch, StringComparison.OrdinalIgnoreCase);
        }

        void RefreshWindows(bool force)
        {
            List<WinGroup> groups = WindowTracker.Groups();
            List<DockItem> list = new List<DockItem>();
            HashSet<WinGroup> used = new HashSet<WinGroup>();
            foreach (PinSpec p in pins)
            {
                DockItem it = new DockItem(); it.Launch = p.Launch; it.Name = p.Name; it.Pinned = true;
                if (it.IsFolder)
                {
                    // Folder: titik muncul kalau salah satu isinya berjalan; app itu tetap tampil sendiri juga.
                    it.Name = Folders.NameOf(p.Launch);
                    foreach (string f in Folders.Items(it.Name))
                        foreach (WinGroup g in groups)
                            if (Matches(f, g)) it.Windows.AddRange(g.Windows);
                    list.Add(it);
                    continue;
                }
                foreach (WinGroup g in groups)
                    if (Matches(p.Launch, g)) { it.Windows.AddRange(g.Windows); used.Add(g); }
                list.Add(it);
            }
            bool sep = false;
            Dictionary<string, DockItem> extra = new Dictionary<string, DockItem>(StringComparer.OrdinalIgnoreCase);
            foreach (WinGroup g in groups)
            {
                if (used.Contains(g)) continue;
                string lf = WindowTracker.LaunchFor(g.Exe, g.Aumid, g.Windows[0]);
                DockItem prev;
                if (lf != null && extra.TryGetValue(lf, out prev)) { prev.Windows.AddRange(g.Windows); continue; }   // profil/PWA Chrome: satu ikon
                if (!sep) { DockItem s = new DockItem(); s.IsSeparator = true; list.Add(s); sep = true; }
                DockItem it = new DockItem();
                it.Launch = lf;
                it.Windows.AddRange(g.Windows);
                if (lf != null) extra[lf] = it;
                list.Add(it);
            }
            DockItem s2 = new DockItem(); s2.IsSeparator = true; list.Add(s2);
            DockItem trash = new DockItem(); trash.IsTrash = true; trash.Launch = "trash"; list.Add(trash);
            if (Monitors.Active) Monitors.SortByMonitor(list, monBounds);   // jendela di monitor ini didahulukan

            StringBuilder sb = new StringBuilder();
            sb.Append(Folders.Version).Append('\n');
            foreach (DockItem it in list) sb.Append(it.IsSeparator ? "|" : it.Launch).Append(it.Running ? "*" : "").Append('\n');
            string sig = sb.ToString();
            if (!force && sig == signature && items.Count == list.Count)
            {
                bool cnt = false;
                for (int i = 0; i < list.Count; i++) { if (items[i].Windows.Count != list[i].Windows.Count) cnt = true; items[i].Windows = list[i].Windows; }
                for (int i = 0; i < list.Count; i++) { if (items[i].Here != list[i].Here) cnt = true; items[i].Here = list[i].Here; }
                DropLaunchedBounces();
                if (cnt) Redraw();   // jumlah titik jendela berubah
                return;
            }
            signature = sig;
            int px = IconPx();
            if (lastPx != 0 && lastPx != px && !Monitors.Active) IconCache.PruneSize(lastPx, new string[0]);   // ukuran ikon diganti
            // Susunan berubah: geser/munculkan/hilangkan dengan pegas. Tidak saat start, relayout (DPI/ukuran ikon),
            // drag-urut, atau saat Dock tidak terlihat (langsung ke susunan akhir).
            bool animate = draw.Count > 0 && !inRelayout && !dragging && lastPx == px && Visible && hideT < 0.999f;
            lastPx = px;
            foreach (DockItem it in list)
            {
                if (it.IsSeparator) continue;
                if (it.IsFolder) { it.Icon = Folders.Icon(it.Name, px); continue; }
                IntPtr hw = it.Running ? it.Windows[0] : IntPtr.Zero;
                if (it.Name == null) it.Name = Names.For(it.Launch, hw);
                it.Icon = IconCache.Get(it.Launch, hw, px);
            }
            AssignKeys(list);
            if (animate) BeginReflow(list); else SnapReflow(list);
            items = list;
            DropLaunchedBounces();
            List<string> live = new List<string>();
            foreach (DockItem it in list) if (it.Launch != null && !it.IsFolder) live.Add(it.Launch);
            if (Monitors.Active) Monitors.AfterRebuild(this);   // Dock lain disamakan dulu; ikon dibuang bila tak dipakai Dock mana pun
            else IconCache.PruneWindows(live);
            if (!Monitors.Active) IconCache.PruneSize(px, live);   // ikon app yang sudah tidak ada di Dock dibuang dari memori
            if (pressed >= items.Count) pressed = -1;
            SizeWindow();
            if (animate) { FinishReflow(); StartAnim(); }
            Redraw();
        }

        // Jendela hanya selebar dock + ruang untuk zoom & label (bukan selebar layar), supaya tiap frame murah.
        void SizeWindow()
        {
            float baseTotal = BaseTotal();
            float room = B * (M - 1) * 5 + 60 * S;
            // Ikon yang sedang menghilang masih memakan ruang: jendela memberi tempat sampai animasinya selesai.
            int w = (int)Math.Ceiling(Math.Min(screenW, Math.Max(baseTotal, DrawTotal()) + padX * 2 + room));
            int oldX = WinRect.X;
            WinRect = new Rectangle(screenX + (screenW - w) / 2, dockBottom - winH, w, winH);
            if (WinRect.X != oldX)
            {   // koordinat kursor (klien) ikut bergeser bersama jendela
                float dx = oldX - WinRect.X;
                mouseX += dx; mx += dx; mouseS.Value += dx; mouseS.Target += dx;
            }
            float bgW = baseTotal + padX * 2;
            restBg = new Rectangle((int)(screenX + (screenW - bgW) / 2), (int)(dockBottom - margin - bgH), (int)bgW, (int)bgH);
        }

        float BaseTotal()
        {
            float t = 0;
            for (int i = 0; i < items.Count; i++) t += (items[i].IsSeparator ? sepW : B) + (i > 0 ? gap : 0);
            return t;
        }

        float DrawTotal()
        {
            float t = 0;
            for (int i = 0; i < draw.Count; i++) t += (draw[i].IsSeparator ? sepW : B) + (i > 0 ? gap : 0);
            return t;
        }

        // ---------- animasi susunan (app dibuka/ditutup, pin ditambah/dihapus, urutan berubah) ----------

        static float Slot(DockItem it) { return it.Pres == null ? 1f : Math.Max(0f, Math.Min(1f, it.Pres.Value)); }
        static float OffOf(DockItem it) { return it.Off == null ? 0f : it.Off.Value; }

        // Identitas stabil antar-bangun-ulang: launch; pemisah menurut posisinya; jendela tanpa launch menurut handle.
        static void AssignKeys(List<DockItem> list)
        {
            HashSet<string> seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < list.Count; i++)
            {
                DockItem it = list[i];
                string k;
                if (it.IsSeparator) k = i + 1 < list.Count && list[i + 1].IsTrash ? "|end" : "|mid";
                else if (it.Launch != null) k = it.Launch;
                else k = it.Windows.Count > 0 ? "|w" + it.Windows[0].ToInt64() : "|?";
                string b = k; int n = 2;
                while (!seen.Add(k)) k = b + "#" + n++;
                it.Key = k;
            }
        }

        // Tanpa animasi: susunan baru langsung dipakai.
        void SnapReflow(List<DockItem> list)
        {
            foreach (DockItem o in draw) if (o.Ghost != null) { o.Ghost.Dispose(); o.Ghost = null; }
            draw = new List<DockItem>(list);
        }

        // Pusat ikon (tanpa zoom) dalam koordinat klien; hanya bergantung pada susunan & kehadiran.
        void LayoutBase(out float baseLeft, out float baseTotal)
        {
            float x = 0;
            for (int i = 0; i < draw.Count; i++)
            {
                DockItem it = draw[i];
                float p = Slot(it), w0 = (it.IsSeparator ? sepW : B) * p;
                it.BaseC = x + w0 / 2f;
                x += w0 + gap * p;
            }
            baseTotal = draw.Count > 0 ? x - gap * Slot(draw[draw.Count - 1]) : 0f;
            baseLeft = screenX + screenW / 2f - WinRect.X - baseTotal / 2f;   // tengah layar (bukan tengah jendela): tidak goyang saat jendela diubah ukuran
            foreach (DockItem it in draw) it.BaseC += baseLeft;
        }

        // Sebelum daftar diganti: catat posisi lama, bawa status pegas ke item baru, item yang hilang jadi "hantu".
        void BeginReflow(List<DockItem> list)
        {
            float bl, bt;
            LayoutBase(out bl, out bt);   // draw & WinRect masih yang lama
            Dictionary<string, DockItem> old = new Dictionary<string, DockItem>(StringComparer.OrdinalIgnoreCase);
            foreach (DockItem o in draw)
            {
                o.OldC = WinRect.X + o.BaseC + OffOf(o);
                if (o.Key != null && !old.ContainsKey(o.Key)) old[o.Key] = o;
            }
            Dictionary<DockItem, DockItem> map = new Dictionary<DockItem, DockItem>();   // lama -> baru
            foreach (DockItem n in list)
            {
                DockItem o;
                n.OldC = float.NaN;
                if (n.Key != null && old.TryGetValue(n.Key, out o) && !map.ContainsKey(o))
                {
                    map[o] = n;
                    n.OldC = o.OldC; n.Off = o.Off; n.Pres = o.Pres;
                    if (o.Leaving && n.Pres != null) { n.Pres.Target = 1f; n.Pres.Spec = InSpring; }   // kembali sebelum habis
                    if (o.Ghost != null) { o.Ghost.Dispose(); o.Ghost = null; }
                }
                else
                {
                    n.Pres = new SpringValue(); n.Pres.Spec = InSpring;
                    n.Pres.Value = 0f; n.Pres.Target = 1f;
                }
            }
            List<DockItem> merged = new List<DockItem>(list);
            int at = 0;
            foreach (DockItem o in draw)
            {
                DockItem n;
                if (map.TryGetValue(o, out n)) { at = merged.IndexOf(n) + 1; continue; }
                if (!o.Leaving)
                {
                    o.Leaving = true;
                    if (o.Pres == null) { o.Pres = new SpringValue(); o.Pres.Snap(1f); }
                    o.Pres.Target = 0f; o.Pres.Spec = OutSpring;
                    if (o.Ghost == null && o.Icon != null) o.Ghost = CopyIcon(o.Icon);
                }
                merged.Insert(Math.Min(at, merged.Count), o);   // tetap di sebelah kanan tetangga kirinya yang lama
                at++;
            }
            draw = merged;
        }

        // Setelah jendela diukur ulang: item yang tetap ada mulai dari posisi lamanya lalu meluncur ke posisi baru.
        void FinishReflow()
        {
            float bl, bt;
            LayoutBase(out bl, out bt);
            foreach (DockItem it in draw)
            {
                if (float.IsNaN(it.OldC)) continue;
                float d = it.OldC - (WinRect.X + it.BaseC);
                it.OldC = float.NaN;
                if (it.Off == null)
                {
                    if (Math.Abs(d) < 0.5f) continue;
                    it.Off = new SpringValue(); it.Off.Spec = MoveSpring;
                }
                it.Off.Value = d; it.Off.Target = 0f;   // kecepatan lama dipertahankan
            }
        }

        // Satu langkah pegas semua item. moved = ada yang berubah frame ini; hasil = masih ada yang bergerak.
        bool StepItems(float dt, out bool moved)
        {
            bool active = false, dropped = false;
            moved = false;
            for (int i = draw.Count - 1; i >= 0; i--)
            {
                DockItem it = draw[i];
                if (it.Pres != null)
                {
                    moved = true;
                    it.Pres.Step(dt);
                    if (it.Leaving)
                    {
                        if (it.Pres.Value <= 0.01f)
                        {
                            draw.RemoveAt(i);
                            if (it.Ghost != null) { it.Ghost.Dispose(); it.Ghost = null; }
                            dropped = true;
                            continue;
                        }
                    }
                    else if (it.Pres.Settled(0.002f, 0.02f)) it.Pres = null;
                    if (it.Pres != null) active = true;
                }
                if (it.Off != null)
                {
                    moved = true;
                    it.Off.Step(dt);
                    if (it.Off.Settled(0.25f, 4f)) it.Off = null; else active = true;
                }
            }
            if (dropped && draw.Count == items.Count) SizeWindow();   // hantu terakhir habis: ruang cadangan dilepas
            return active;
        }

        static Bitmap CopyIcon(Bitmap src)
        {
            try
            {
                Bitmap b = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppPArgb);
                using (Graphics g = Graphics.FromImage(b))
                {
                    g.CompositingMode = CompositingMode.SourceCopy;
                    g.DrawImage(src, 0, 0, src.Width, src.Height);
                }
                return b;
            }
            catch { return null; }   // ikon asli sudah dibuang: hantu tidak digambar
        }

        // ---------- sembunyi otomatis ----------

        protected override void OnMenuClosed() { if (!IsDisposed) UpdateAutoHide(); }

        // Pratinjau dari Pengaturan: dock muncul sebentar (walau tertutup jendela) supaya perubahan langsung terlihat.
        // magnify: peragakan efek pembesaran di tengah dock tanpa perlu mengarahkan kursor.
        DateTime previewUntil = DateTime.MinValue;
        Timer previewEnd;
        bool demoHover;
        public void Preview(bool magnify)
        {
            if (isPrimary) Monitors.Preview(magnify);
            if (IsDisposed || !Visible) return;   // layar penuh: dock memang disembunyikan
            previewUntil = DateTime.Now.AddMilliseconds(2200);
            if (previewEnd == null)
            {
                previewEnd = new Timer(); previewEnd.Interval = 2250;
                previewEnd.Tick += delegate
                {
                    previewEnd.Stop();
                    if (demoHover && !mouseInside) { hoverTarget = 0; StartAnim(); }
                    demoHover = false;
                    UpdateAutoHide();
                };
            }
            if (magnify && !mouseInside && Settings.Magnify > 1.01f)
            {
                demoHover = true;
                mouseX = Width / 2f;
                if (hover < 0.01f) { mouseS.Snap(mouseX); mx = mouseX; }
                hoverTarget = 1f;
                needsRender = true;
            }
            previewEnd.Stop(); previewEnd.Start();
            UpdateAutoHide();
            StartAnim();
        }

        void UpdateAutoHide()
        {
            bool overlap, anyMax;
            ScanWindows(out overlap, out anyMax);
            if (isPrimary) Program.SetBarSolid(anyMax); else Monitors.SetBarSolid(this, anyMax);
            bool hide;
            if (mouseInside || MenuOpen || Program.FolderOpen || bounces.Count > 0 || DateTime.Now < previewUntil || DockPreview.ShowingFor(this)) hide = false;   // menu / folder dari Dock masih terbuka   // jangan sembunyi selagi menu dock terbuka
            else if (Settings.DockAutohide == "never") hide = false;
            else if (Settings.DockAutohide == "always") hide = true;
            else hide = overlap;
            float target = hide ? 1f : 0f;
            if (target != hideTarget) { hideTarget = target; StartAnim(); }
        }

        // Satu kali lewat daftar jendela: adakah yang menimpa dock, dan adakah yang di-maximize.
        void ScanWindows(out bool overlap, out bool anyMax)
        {
            bool ov = false, mx = false;
            Rectangle bg = restBg;
            Rectangle mon = isPrimary ? Screen.PrimaryScreen.Bounds : monBounds;   // hanya jendela di monitor Dock ini
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!WindowTracker.IsAppWindow(h) || Native.IsIconic(h)) return true;
                Native.RECT r;
                if (Native.DwmGetWindowRect(h, 9, out r, 16) != 0) return true; // DWMWA_EXTENDED_FRAME_BOUNDS
                Rectangle wr = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
                if (!wr.IntersectsWith(mon)) return true;
                if (wr.IntersectsWith(bg)) ov = true;
                if (Native.IsZoomed(h)) mx = true;
                return !(ov && mx);
            }, IntPtr.Zero);
            overlap = ov; anyMax = mx;
        }

        // ---------- tata letak & efek zoom ----------

        void ComputeLayout(out float left, out float total)
        {
            float baseLeft, baseTotal;
            LayoutBase(out baseLeft, out baseTotal);   // lebar slot ikut kehadiran (ikon baru/hilang membuka/menutup ruang)

            float R = B * 2.6f;
            float extraTotal = 0, extraLeft = 0;
            foreach (DockItem it in draw)
            {
                float w0 = (it.IsSeparator ? sepW : B) * Slot(it);
                if (it.IsSeparator) it.Scale = 1f;
                else
                {
                    float d = Math.Abs(mx - (it.BaseC + OffOf(it)));
                    float f = d >= R ? 0f : (float)Math.Pow(Math.Cos(d / R * Math.PI / 2), 2);
                    it.Scale = 1f + (M - 1f) * hover * f;
                }
                float w = it.IsSeparator ? w0 : w0 * it.Scale;
                float extra = w - w0;
                extraTotal += extra;
                float l0 = it.BaseC - w0 / 2f, r0 = it.BaseC + w0 / 2f;
                // Ikon di bawah kursor tetap di bawah kursor saat dock melebar.
                if (r0 <= mx) extraLeft += extra;
                else if (l0 < mx && w0 > 0f) extraLeft += extra * (mx - l0) / w0;
                it.W = w;
            }
            left = baseLeft - extraLeft;
            total = baseTotal + extraTotal;
            float x = left;
            foreach (DockItem it in draw) { it.X = x + OffOf(it); x += it.W + gap * Slot(it); }
        }

        // Objek gambar yang dipakai ulang antar-frame (warna/ketebalan disetel tiap frame: aman saat tema/DPI berganti).
        static readonly float[] ShInf = { 2f, 5f, 9f };
        readonly SolidBrush fillBrush = new SolidBrush(Color.Black), dotBrush = new SolidBrush(Color.Black);
        readonly Pen linePen = new Pen(Color.Black);
        readonly GraphicsPath[] shPaths = new GraphicsPath[ShInf.Length];
        GraphicsPath bgPath;
        RectangleF pathRect;
        float pathRadius;
        LinearGradientBrush hiBrush;
        Color hiColor;
        ImageAttributes fadeAttr;
        ColorMatrix fadeCm;
        readonly PointF[] dest3 = new PointF[3];

        // Bentuk latar & bayangan hanya dibuat ulang bila ukuran latar berubah (mis. tidak saat naik/turun/memantul).
        void EnsureBgPaths(RectangleF bg)
        {
            if (bgPath != null && bg == pathRect && radius == pathRadius) return;
            FreeBgPaths();
            for (int k = 0; k < ShInf.Length; k++)
            {
                RectangleF sr = bg; sr.Inflate(ShInf[k] * S, ShInf[k] * S); sr.Offset(0, 2 * S);
                shPaths[k] = RoundRect(sr, radius + ShInf[k] * S);
            }
            bgPath = RoundRect(bg, radius);
            pathRect = bg; pathRadius = radius;
        }

        void FreeBgPaths()
        {
            for (int k = 0; k < shPaths.Length; k++) if (shPaths[k] != null) { shPaths[k].Dispose(); shPaths[k] = null; }
            if (bgPath != null) { bgPath.Dispose(); bgPath = null; }
            if (hiBrush != null) { hiBrush.Dispose(); hiBrush = null; }   // bergantung pada ukuran latar
        }

        protected override void Render(Graphics g)
        {
            if (items.Count == 0) return;
            float left, total;
            ComputeLayout(out left, out total);
            float bgBottom = WinRect.Height - margin;
            float bgTop = bgBottom - bgH;
            RectangleF bg = new RectangleF(left - padX, bgTop, total + padX * 2, bgH);

            // Area tak terlihat (alpha 1) di tepi bawah:
            // - tersembunyi: garis 2 px untuk memanggil dock;
            // - terlihat: celah di bawah dock ikut dihitung "di dalam dock", supaya kursor di tepi layar
            //   tidak dianggap keluar (kalau tidak, dock naik-turun terus).
            float stripH = hideT > 0.5f ? 2 * S : margin + 1;
            fillBrush.Color = Color.FromArgb(1, 0, 0, 0);
            g.FillRectangle(fillBrush, bg.Left, WinRect.Height - stripH, bg.Width, stripH);
            if (hideT >= 0.999f) return;

            g.TranslateTransform(0, hideT * (bgH + margin + 2 * S));
            // Selama bergerak: skala ikon yang lebih ringan (frame lebih cepat = lebih mulus). Saat diam: kualitas penuh.
            if (anim.Enabled) g.InterpolationMode = InterpolationMode.HighQualityBilinear;

            // Area tak terlihat (alpha 1) supaya kursor tidak "jatuh" di sela ikon yang membesar.
            // Hanya setinggi ikon yang membesar: bagian di atasnya tetap tembus klik ke aplikasi di belakang.
            if (hover > 0.01f)
            {
                float zt = Math.Max(0f, bgBottom - padY - B * (1f + (M - 1f) * hover) - 6 * S);
                g.FillRectangle(fillBrush, bg.Left, zt, bg.Width, bgBottom - zt);
            }

            // Bayangan lembut (3 lapis), isi, kilap tipis di atas, garis tepi.
            int[] sh = Theme.DockShadow;
            EnsureBgPaths(bg);
            for (int k = Math.Min(sh.Length, ShInf.Length) - 1; k >= 0; k--)
            {
                fillBrush.Color = Color.FromArgb(sh[k], 0, 0, 0);
                g.FillPath(fillBrush, shPaths[k]);
            }
            fillBrush.Color = Theme.DockBg;
            g.FillPath(fillBrush, bgPath);
            RectangleF hr = new RectangleF(bg.X, bg.Y, bg.Width, Math.Max(2f, bg.Height * 0.4f));
            Color hc = Theme.DockHighlight;
            if (hiBrush == null || hiColor != hc)
            {
                if (hiBrush != null) hiBrush.Dispose();
                hiBrush = new LinearGradientBrush(new RectangleF(hr.X, hr.Y - 1, hr.Width, hr.Height + 2), hc, Color.FromArgb(0, hc), LinearGradientMode.Vertical);
                hiColor = hc;
            }
            GraphicsState gs = g.Save();
            g.SetClip(bgPath, CombineMode.Intersect);
            g.FillRectangle(hiBrush, hr);
            g.Restore(gs);
            linePen.Color = Theme.DockBorder; linePen.Width = Math.Max(1f, S);
            g.DrawPath(linePen, bgPath);

            float baseline = bgBottom - padY;
            int hoverIdx = hover > 0.5f ? HitIndex(mouseX) : -1;
            DockItem pressedItem = pressed >= 0 && pressed < items.Count ? items[pressed] : null;
            for (int i = 0; i < draw.Count; i++)
            {
                DockItem it = draw[i];
                float a = 1f, k = 1f;   // alfa & skala muncul/hilang
                if (it.Pres != null)
                {
                    float v = it.Pres.Value;
                    a = Math.Max(0f, Math.Min(1f, v));
                    k = Math.Max(0f, it.Leaving ? 0.6f + 0.4f * a : 0.3f + 0.7f * v);
                    if (a <= 0.004f) continue;
                }
                if (it.IsSeparator)
                {
                    float cx = it.X + it.W / 2f;
                    Color sc = Theme.Sep;
                    linePen.Color = a < 1f ? Color.FromArgb((int)(sc.A * a), sc) : sc;
                    g.DrawLine(linePen, cx, bgTop + padY * 1.4f, cx, bgBottom - padY * 1.4f);
                    continue;
                }
                float full = B * it.Scale, sz = full * k;
                Bitmap icon = it.Leaving ? it.Ghost : it.Icon;
                if (icon != null)
                {
                    bool isPressed = it == pressedItem;
                    if (k == 1f && a >= 1f)
                    {
                        RectangleF r = new RectangleF(it.X, baseline - sz - BounceOffset(it), sz, sz);
                        if (isPressed)
                            g.DrawImage(icon, Rectangle.Round(r), 0, 0, icon.Width, icon.Height, GraphicsUnit.Pixel, pressedAttr);
                        else
                            g.DrawImage(icon, r);
                    }
                    else
                    {   // skala dari titik pusat ikon + alfa
                        float cx = it.X + it.W / 2f, cy = baseline - full / 2f - BounceOffset(it);
                        float l = cx - sz / 2f, t = cy - sz / 2f;
                        dest3[0] = new PointF(l, t); dest3[1] = new PointF(l + sz, t); dest3[2] = new PointF(l, t + sz);
                        if (fadeAttr == null) { fadeAttr = new ImageAttributes(); fadeCm = new ColorMatrix(); }
                        fadeCm.Matrix00 = fadeCm.Matrix11 = fadeCm.Matrix22 = isPressed ? 0.65f : 1f;
                        fadeCm.Matrix33 = a;
                        fadeAttr.SetColorMatrix(fadeCm);
                        g.DrawImage(icon, dest3, new RectangleF(0, 0, icon.Width, icon.Height), GraphicsUnit.Pixel, fadeAttr);
                    }
                }
                if (it.Running && !it.IsFolder)
                {   // 1 titik per jendela, maksimal 3
                    Color dc = Theme.Dot;
                    dotBrush.Color = a < 1f ? Color.FromArgb((int)(dc.A * a), dc) : dc;
                    float dr = 2f * S, step = dr * 2 + 3 * S;
                    int n = Math.Min(3, it.Here >= 0 ? it.Here : it.Windows.Count);
                    float cx = it.X + it.W / 2f, cy = bgBottom - padY / 2f;
                    for (int j = 0; j < n; j++)
                    {
                        float dx = cx + (j - (n - 1) / 2f) * step;
                        g.FillEllipse(dotBrush, dx - dr, cy - dr, dr * 2, dr * 2);
                    }
                }
            }

            if (hoverIdx >= 0 && !items[hoverIdx].IsSeparator && !DockPreview.ShowingFor(this)) DrawTip(g, items[hoverIdx], baseline);
        }

        void DrawTip(Graphics g, DockItem it, float baseline)
        {
            if (tipFont == null || tipFontScale != S)
            {
                if (tipFont != null) tipFont.Dispose();
                tipFont = new Font("Segoe UI", 12.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                tipFontScale = S;
            }
            Font f = tipFont;
            SizeF ts = g.MeasureString(it.Name, f);
            float w = ts.Width + 14 * S, h = ts.Height + 6 * S;
            float cx = it.X + it.W / 2f;
            float x = Math.Max(4 * S, Math.Min(WinRect.Width - w - 4 * S, cx - w / 2f));
            float y = baseline - B * it.Scale - 10 * S - h;
            if (y < 0) y = 0;
            int a = (int)(255 * Math.Min(1f, (hover - 0.5f) * 2f));
            RectangleF r = new RectangleF(x, y, w, h);
            using (GraphicsPath p = RoundRect(r, 7 * S))
            {
                using (SolidBrush b = new SolidBrush(Color.FromArgb(a * Theme.TipBg.A / 255, Theme.TipBg))) g.FillPath(b, p);
                using (Pen pen = new Pen(Color.FromArgb(a * Theme.TipBorder.A / 255, Theme.TipBorder), Math.Max(1f, S))) g.DrawPath(pen, p);
            }
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            using (SolidBrush tb = new SolidBrush(Color.FromArgb(a * Theme.Text.A / 255, Theme.Text)))
            {
                sf.Alignment = StringAlignment.Center; sf.LineAlignment = StringAlignment.Center;
                g.DrawString(it.Name, f, tb, r, sf);
            }
        }

        int HitIndex(float x)
        {
            for (int i = 0; i < items.Count; i++)
            {
                DockItem it = items[i];
                if (it.IsSeparator) continue;
                if (x >= it.X - gap / 2f && x < it.X + it.W + gap / 2f) return i;
            }
            return -1;
        }

        // Batas atas area ikon (koordinat jendela). Klik di atasnya (area label/zoom yang kosong) bukan klik ikon.
        float IconTop()
        {
            return WinRect.Height - margin - padY - B * (1f + (M - 1f) * hover) - 6 * S + hideT * (bgH + margin + 2 * S);
        }

        // ---------- animasi ----------

        // Tinggi pantulan (px, naik) untuk item ini; 0 bila tidak memantul.
        float BounceOffset(DockItem it)
        {
            long t0;
            if (bounces.Count == 0 || it.Launch == null || !bounces.TryGetValue(it.Launch, out t0)) return 0f;
            float e = bounceClock.ElapsedMilliseconds - t0;
            int n = (int)(e / BounceMs);
            if (e < 0 || n >= BounceAmp.Length) return 0f;
            float t = (e - n * BounceMs) / BounceMs;
            return BounceH * S * BounceAmp[n] * (float)Math.Abs(Math.Sin(Math.PI * t));
        }

        void StartBounce(string launch)
        {
            if (launch == null) return;
            if (Quiet.Active) return;   // mode senyap: ikon tidak memantul
            bounces[launch] = bounceClock.ElapsedMilliseconds;
            WindowFx.NoteLaunch(launch);   // jendela pertamanya nanti "muncul dari ikon" (bila WindowFx menyala)
            StartAnim();
        }

        // Buang pantulan yang sudah selesai (3 kali); true bila masih ada yang berjalan.
        bool TickBounces()
        {
            if (bounces.Count == 0) return false;
            long now = bounceClock.ElapsedMilliseconds;
            List<string> done = null;
            foreach (KeyValuePair<string, long> kv in bounces)
                if (now - kv.Value >= BounceMs * BounceAmp.Length) { if (done == null) done = new List<string>(); done.Add(kv.Key); }
            if (done != null) foreach (string k in done) bounces.Remove(k);
            if (bounces.Count == 0) { UpdateAutoHide(); needsRender = true; return false; }
            return true;
        }

        // App yang diluncurkan sudah punya jendela: pantulan berhenti.
        void DropLaunchedBounces()
        {
            if (bounces.Count == 0) return;
            foreach (DockItem it in items)
                if (it.Running && it.Launch != null) bounces.Remove(it.Launch);
            if (bounces.Count == 0) { needsRender = true; StartAnim(); UpdateAutoHide(); }
        }

        void StartAnim() { if (!anim.Enabled) anim.Start(); }

        int PinnedCount() { int n = 0; while (n < items.Count && items[n].Pinned) n++; return n; }

        // Geser ikon yang di-pin ke kiri/kanan untuk mengubah urutan Dock (disimpan saat tombol mouse dilepas).
        void DragReorder(MouseEventArgs e)
        {
            if (pressed < 0 || pressed >= items.Count || !items[pressed].Pinned) return;
            if (!dragging && Math.Abs(e.X - downX) > 8 * S) dragging = true;
            if (!dragging) return;
            int n = PinnedCount();
            if (n != pins.Count) return;   // daftar sedang tidak sinkron: jangan ubah apa pun
            int h = HitIndex(e.X);
            if (h < 0) h = e.X < items[0].X ? 0 : n - 1;
            if (h >= n) h = n - 1;
            if (h == pressed) return;
            DockItem it = items[pressed]; items.RemoveAt(pressed); items.Insert(h, it);
            // urutan tergambar ikut (tanpa animasi: drag punya geraknya sendiri); h < n jadi items[h + 1] selalu ada
            draw.Remove(it); it.Off = null;
            int di = draw.IndexOf(items[h + 1]);
            draw.Insert(di < 0 ? draw.Count : di, it);
            PinSpec p = pins[pressed]; pins.RemoveAt(pressed); pins.Insert(h, p);
            pressed = h;
            needsRender = true;
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && pressed >= 0) DragReorder(e);
            mouseInside = true;
            hideDelay.Stop();
            demoHover = false;
            if (hideTarget != 0f) hideTarget = 0f;   // kursor menyentuh garis bawah: dock naik
            mouseX = e.X;
            if (hover < 0.01f) { mouseS.Snap(mouseX); mx = mouseX; }   // zoom baru mulai: langsung di bawah kursor
            hoverTarget = hideT < 0.3f && e.Y >= IconTop() - 8 * S && !Quiet.Lite ? 1f : 0f;   // Penghemat baterai: tanpa zoom
            needsRender = true;
            StartAnim();
            DockPreview.Track(this);
        }

        void AnimTick(object sender, EventArgs e)
        {
            try { AnimStep(); }
            catch (Exception ex)
            {
                anim.Stop();
                Program.Log(ex);
                BeginInvoke(new MethodInvoker(delegate { RefreshWindows(true); }));
            }
        }

        // Satu frame (selaras vblank). Semua gerak berbasis waktu nyata (anim.Dt), bukan hitungan detak.
        void AnimStep()
        {
            // UI sempat macet lama: perlambat sedikit daripada melompat (tidak ada frame yang "hilang" di awal gerak).
            float dt = Math.Min(anim.Dt, 1f / 30f);
            bool changed = false, active = false;

            // Magnify: besar zoom & posisi kursor yang diikuti, keduanya pegas teredam kritis (tanpa patah, tanpa lewat).
            hoverS.Target = hoverTarget;
            if (hoverS.Value != hoverS.Target || hoverS.Velocity != 0f)
            {
                hoverS.Step(dt);
                if (hoverS.Settled(0.002f, 0.01f)) hoverS.Snap(hoverTarget); else active = true;
                changed = true;
            }
            hover = Math.Max(0f, Math.Min(1f, hoverS.Value));
            if (hover <= 0f) mouseS.Snap(mouseX);   // tanpa zoom posisi kursor tidak terlihat: tidak perlu dikejar
            else
            {
                mouseS.Target = mouseX;
                if (mouseS.Value != mouseS.Target || mouseS.Velocity != 0f)
                {
                    mouseS.Step(dt);
                    if (mouseS.Settled(0.2f, 2f)) mouseS.Snap(mouseX); else active = true;
                    changed = true;
                }
            }
            mx = mouseS.Value;

            if (hideTarget != hideSeen) { hideSeen = hideTarget; hideFrom = hideT; hideElapsed = 0f; }
            if (hideT != hideTarget)
            {   // berbasis waktu: muncul 240 ms OutCubic, sembunyi 200 ms InCubic
                hideElapsed += dt;
                float ht = Math.Min(1f, hideElapsed * 1000f / (hideTarget < hideFrom ? 240f : 200f));
                float he;
                if (hideTarget < hideFrom) { float u = 1f - ht; he = 1f - u * u * u; }
                else he = ht * ht * ht;
                hideT = ht >= 1f ? hideTarget : hideFrom + (hideTarget - hideFrom) * he;
                changed = true;
                if (hideT != hideTarget) active = true;
            }

            bool moved;
            if (StepItems(dt, out moved)) active = true;
            if (moved) changed = true;

            bool bouncing = TickBounces();
            if (needsRender || bouncing) { changed = true; needsRender = false; }
            // Berhenti begitu semua diam (juga saat kursor diam di atas dock), supaya CPU bisa idle.
            if (!active && !bouncing) { anim.Stop(); Redraw(); }   // frame akhir kualitas penuh
            else if (changed) Redraw();
        }

        // ---------- klik ----------

        void OnUp(object sender, MouseEventArgs e)
        {
            upWatch.Stop();
            int idx = e.Y >= IconTop() ? HitIndex(e.X) : -1;
            string was = pressedLaunch;
            pressed = -1; pressedLaunch = null;
            needsRender = true;
            StartAnim();
            if (dragging)
            {   // selesai menggeser: simpan urutan baru, jangan anggap sebagai klik
                dragging = false;
                SavePinsSafe();
                RefreshWindows(true);
                // MouseLeave selama menggeser diabaikan: bila dilepas di luar Dock, kembalikan ke keadaan normal.
                Point c = PointToClient(Cursor.Position);
                if (!ClientRectangle.Contains(c)) { mouseInside = false; hoverTarget = 0; pressed = -1; StartAnim(); hideDelay.Start(); }
                return;
            }
            if (hideT > 0.3f) return;
            if (idx < 0 || items[idx].IsSeparator)
            {   // klik kanan di bagian kosong Dock: menu Dock itu sendiri
                if (e.Button == MouseButtons.Right && e.Y >= IconTop()) ShowDockMenu(e.Location);
                return;
            }
            DockItem it = items[idx];
            if (e.Button == MouseButtons.Left && was != null && string.Equals(it.Launch, was, StringComparison.OrdinalIgnoreCase)) Activate(it);
            else if (e.Button == MouseButtons.Right) ShowItemMenu(it);
            else if (e.Button == MouseButtons.Middle && it.CanLaunch) Shell.Launch(it.Launch);   // klik tengah = jendela baru
        }

        void Activate(DockItem it)
        {
            if (it.IsTrash) { Shell.Open("shell:RecycleBinFolder"); return; }
            if (it.IsFolder) { Program.OpenFolder(it.Name, IconCenter(it), false); return; }
            List<IntPtr> wins = it.Windows.Where(Native.IsWindow).ToList();
            if (wins.Count == 0) { if (it.CanLaunch) { Shell.Launch(it.Launch); StartBounce(it.Launch); } return; }
            IntPtr fg = Native.GetForegroundWindow();
            if (it.Here > 0)
            {   // Dock per monitor: app punya jendela di monitor ini -> jendela itu yang diaktifkan
                IntPtr here = Monitors.PickHere(wins, fg, monBounds);
                if (here != IntPtr.Zero) { WindowTracker.Activate(here); MarkDirty(); return; }
            }
            if (wins.Contains(fg))
            {
                // Sudah aktif: satu jendela -> minimize; banyak jendela -> pindah ke jendela berikutnya.
                if (wins.Count == 1) Native.ShowWindowAsync(fg, Native.SW_MINIMIZE);
                else WindowTracker.Activate(wins[wins.Count - 1]);
            }
            else WindowTracker.Activate(wins[0]);
            MarkDirty();
        }

        void ShowItemMenu(DockItem it)
        {
            ContextMenu cm = new ContextMenu();
            if (it.IsTrash)
            {
                cm.MenuItems.Add("Buka", delegate { Activate(it); });
                cm.MenuItems.Add("Kosongkan…", delegate { EmptyTrash(); });
            }
            else if (it.IsFolder)
            {
                string name = it.Name;
                cm.MenuItems.Add("Buka", delegate { Activate(it); });
                cm.MenuItems.Add("Ganti nama", delegate { Program.OpenFolder(name, IconCenter(it), true); });
                cm.MenuItems.Add("Tampilkan di Explorer", delegate { Folders.OpenInExplorer(name); });
                cm.MenuItems.Add("-");
                cm.MenuItems.Add("Bubarkan folder (isi kembali ke Dock)", delegate { DissolveFolder(it); });
                cm.MenuItems.Add("Hapus dari Dock", delegate { TogglePin(it); });
            }
            else
            {
                if (it.Running)
                {
                    foreach (IntPtr h in it.Windows.Take(12))
                    {
                        IntPtr hh = h;
                        string t = WindowTracker.Title(h);
                        if (t.Length > 60) t = t.Substring(0, 57) + "…";
                        cm.MenuItems.Add(t.Length == 0 ? it.Name : t.Replace("&", "&&"), delegate { WindowTracker.Activate(hh); });
                    }
                    cm.MenuItems.Add("-");
                }
                if (it.CanLaunch)
                {
                    cm.MenuItems.Add(it.Running ? "Jendela baru" : "Buka", delegate { Shell.Launch(it.Launch); });
                    cm.MenuItems.Add(it.Pinned ? "Hapus dari Dock" : "Simpan di Dock", delegate { TogglePin(it); });
                    MenuItem move = new MenuItem("Pindahkan ke folder");
                    foreach (PinSpec p in pins)
                    {
                        if (!Folders.IsFolder(p.Launch)) continue;
                        string fname = Folders.NameOf(p.Launch);
                        move.MenuItems.Add(fname.Replace("&", "&&"), delegate { MoveToFolder(it, fname); });
                    }
                    if (move.MenuItems.Count > 0) move.MenuItems.Add("-");
                    move.MenuItems.Add("Folder baru", delegate { MoveToFolder(it, null); });
                    cm.MenuItems.Add(move);
                }
                cm.MenuItems.Add("-");
                cm.MenuItems.Add("Tambah app ke Dock…", delegate { Program.AddAppToDock(); });
                if (it.Running)
                {
                    cm.MenuItems.Add("-");
                    cm.MenuItems.Add("Keluar", delegate
                    {
                        foreach (IntPtr h in it.Windows) Native.PostMessage(h, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                    });
                }
            }
            float bgTop = WinRect.Height - margin - bgH;
            ShowMenu(cm, new Point((int)(it.X + it.W / 2f), (int)bgTop));
        }

        // Dikosongkan di thread latar (Windows tetap menanyakan konfirmasi), supaya dock & jam tidak macet.
        void EmptyTrash()
        {
            System.Threading.Thread t = new System.Threading.Thread(delegate ()
            {
                Native.SHEmptyRecycleBin(IntPtr.Zero, null, 0);
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new MethodInvoker(delegate { IconCache.Remove("trash"); RefreshWindows(true); })); }
                catch { }
            });
            t.SetApartmentState(System.Threading.ApartmentState.STA);
            t.IsBackground = true;
            t.Start();
        }

        void ShowDockMenu(Point at)
        {
            ContextMenu cm = new ContextMenu();
            cm.MenuItems.Add("Tambah app ke Dock…", delegate { Program.AddAppToDock(); });
            cm.MenuItems.Add("Folder baru", delegate
            {
                string name = Folders.Create("Folder baru");
                AddPin(Folders.Prefix + name);
                Program.OpenFolder(name, IconCenter(items[Math.Max(0, PinIndex(Folders.Prefix + name))]), true);
            });
            cm.MenuItems.Add("Tampilkan semua folder di Dock", delegate { Program.RestoreFolderPins(true); });
            cm.MenuItems.Add("-");
            MenuItem hide = new MenuItem("Sembunyikan Dock");
            foreach (string[] o in new[] { new[] { "smart", "Pintar (saat tertimpa jendela)" }, new[] { "always", "Selalu" }, new[] { "never", "Tidak pernah" } })
            {
                string mode = o[0];
                MenuItem mi = new MenuItem(o[1], delegate { Settings.DockAutohide = mode; Settings.Save(); UpdateAutoHide(); });
                mi.Checked = Settings.DockAutohide == mode;
                hide.MenuItems.Add(mi);
            }
            cm.MenuItems.Add(hide);
            cm.MenuItems.Add("Pengaturan Dock…", delegate { Program.OpenSettings(); });
            ShowMenu(cm, new Point(at.X, (int)(WinRect.Height - margin - bgH)));
        }

        void TogglePin(DockItem it)
        {
            if (it.Pinned) pins.RemoveAll(p => string.Equals(p.Launch, it.Launch, StringComparison.OrdinalIgnoreCase));
            else { PinSpec p = new PinSpec(); p.Launch = it.Launch; pins.Add(p); }
            SavePinsSafe();
            RefreshWindows(true);
        }

        // ---------- folder ----------

        Point IconCenter(DockItem it)
        {
            return new Point(WinRect.X + (int)(it.X + it.W / 2f), WinRect.Y + (int)(WinRect.Height - margin - bgH));
        }

        int PinIndex(string launch)
        {
            return pins.FindIndex(p => string.Equals(p.Launch, launch, StringComparison.OrdinalIgnoreCase));
        }

        // Pindahkan app ke folder (folder baru bila target null). Folder menggantikan posisi app di Dock.
        void MoveToFolder(DockItem it, string target)
        {
            string name = target ?? Folders.Create(DesktopTidy.Category(it.Name, it.Launch));
            if (Folders.Add(name, it.Launch, it.Name) == null) return;
            int idx = PinIndex(it.Launch);
            if (idx >= 0)
            {
                pins.RemoveAt(idx);
                DeleteOwnCopy(it.Launch);
            }
            if (PinIndex(Folders.Prefix + name) < 0)
            {
                PinSpec f = new PinSpec(); f.Launch = Folders.Prefix + name;
                pins.Insert(idx >= 0 ? idx : pins.Count, f);
            }
            SavePinsSafe();
            RefreshWindows(true);
            if (target == null) Program.OpenFolder(name, IconCenter(items[Math.Max(0, PinIndex(Folders.Prefix + name))]), true);
        }

        // Shortcut salinan milik wiios (folder pins) boleh dihapus setelah disalin ke folder.
        static void DeleteOwnCopy(string launch)
        {
            try
            {
                // Hanya salinan pin taskbar yang dihapus. Shortcut yang dikeluarkan dari folder adalah milik pengguna: dibiarkan.
                string copies = System.IO.Path.Combine(Settings.Dir, "pins", "taskbar");
                if (Links.IsLink(launch) && Folders.IsUnder(launch, copies)) System.IO.File.Delete(launch);
            }
            catch { }
        }

        void DissolveFolder(DockItem it)
        {
            int idx = PinIndex(it.Launch);
            List<string> moved = Folders.Dissolve(it.Name);
            if (idx >= 0) pins.RemoveAt(idx); else idx = pins.Count;
            foreach (string f in moved)
            {
                if (PinIndex(f) >= 0) continue;   // sudah ada di Dock: jangan jadi ikon kembar
                PinSpec p = new PinSpec(); p.Launch = f; pins.Insert(Math.Min(idx++, pins.Count), p);
            }
            SavePinsSafe();
            RefreshWindows(true);
        }

        public bool HasPin(string launch) { return PinIndex(launch) >= 0; }

        public void AddPin(string launch)
        {
            if (PinIndex(launch) >= 0) return;
            PinSpec p = new PinSpec(); p.Launch = launch; pins.Add(p);
            SavePinsSafe();
            RefreshWindows(true);
        }

        public void RenamePin(string oldName, string newName)
        {
            int idx = PinIndex(Folders.Prefix + oldName);
            if (idx >= 0) pins[idx].Launch = Folders.Prefix + newName;
            SavePinsSafe();
            RefreshWindows(true);
        }

        public void Changed() { RefreshWindows(true); }

        // ---------- untuk WindowFx (hanya membaca) ----------

        // Dock turun penuh (tersembunyi): animasi jendela menuju tepi bawah layar saja.
        public bool FullyHidden { get { return hideT >= 0.999f || !Native.IsWindowVisible(Handle); } }

        // Posisi ikon app pemilik jendela ini di layar (seperti sedang digambar); kosong bila tidak ada ikonnya.
        public Rectangle IconScreenRect(IntPtr hwnd)
        {
            DockItem hit = null;
            foreach (DockItem it in items)
                if (!it.IsSeparator && !it.IsFolder && it.Windows.Contains(hwnd)) { hit = it; break; }
            if (hit == null)
            {   // jendela baru yang belum masuk daftar Dock: cocokkan lewat exe/AUMID
                string[] info = WindowTracker.InfoFor(hwnd);
                if (info == null) return Rectangle.Empty;
                WinGroup g = new WinGroup(); g.Exe = info[0]; g.Aumid = info[1];
                foreach (DockItem it in items)
                    if (!it.IsSeparator && !it.IsFolder && !it.IsTrash && it.Launch != null && !it.Launch.StartsWith("hwnd:") && Matches(it.Launch, g)) { hit = it; break; }
            }
            if (hit == null || hit.W <= 0) return Rectangle.Empty;
            float sz = B * hit.Scale;
            float top = WinRect.Height - margin - padY - sz + hideT * (bgH + margin + 2 * S);
            return new Rectangle(WinRect.X + (int)hit.X, WinRect.Y + (int)top, Math.Max(1, (int)sz), Math.Max(1, (int)sz));
        }

        // ---------- untuk DockPreview (pratinjau jendela) ----------

        // App di bawah kursor yang bisa dipratinjau (punya jendela); null bila tidak ada.
        // blocked: Dock sedang tidak boleh memunculkan pratinjau (ikon ditekan/digeser, menu/folder terbuka, tersembunyi).
        public string PreviewKeyAtCursor(out bool blocked)
        {
            blocked = dragging || pressed >= 0 || MenuOpen || Program.FolderOpen || hideT > 0.05f || hideTarget > 0f || !Visible;
            Point c = PointToClient(Cursor.Position);
            if (!ClientRectangle.Contains(c) || c.Y < IconTop() - 8 * S) return null;
            int i = HitIndex(c.X);
            if (i < 0) return null;
            DockItem it = items[i];
            if (it.IsSeparator || it.IsFolder || it.IsTrash || !it.Running || it.Launch == null) return null;
            return it.Launch;
        }

        public DockItem PreviewItem(string launch)
        {
            foreach (DockItem it in items)
                if (!it.IsSeparator && !it.IsFolder && string.Equals(it.Launch, launch, StringComparison.OrdinalIgnoreCase)) return it;
            return null;
        }

        // Posisi ikon di layar (seperti sedang digambar) untuk menaruh pratinjau tepat di atasnya.
        public Rectangle PreviewAnchor(string launch)
        {
            DockItem it = PreviewItem(launch);
            if (it == null || it.W <= 0) return Rectangle.Empty;
            float sz = B * it.Scale;
            float top = WinRect.Height - margin - padY - sz + hideT * (bgH + margin + 2 * S);
            return new Rectangle(WinRect.X + (int)it.X, WinRect.Y + (int)top, Math.Max(1, (int)it.W), Math.Max(1, (int)sz));
        }

        // Apakah jendela ini milik app yang ditunjuk "launch" (path/AUMID/shortcut di Dock).
        public static bool LaunchMatches(string launch, IntPtr hwnd)
        {
            if (launch == null) return false;
            string[] info = WindowTracker.InfoFor(hwnd);
            if (info == null) return false;
            WinGroup g = new WinGroup(); g.Exe = info[0]; g.Aumid = info[1];
            return Matches(launch, g);
        }

        // Buang ikon folder yang isinya sudah kosong (mis. setelah "Kembalikan desktop").
        public void PruneEmptyFolders()
        {
            string pinsDir = System.IO.Path.Combine(Settings.Dir, "pins");
            pins.RemoveAll(delegate (PinSpec p)
            {
                // shortcut milik wiios yang sudah dipulangkan ke Desktop: pin-nya ikut dibuang (bukan ikon rusak)
                if (Links.IsLink(p.Launch) && Folders.IsUnder(p.Launch, pinsDir) && !System.IO.File.Exists(p.Launch)) return true;
                if (!Folders.IsFolder(p.Launch)) return false;
                string n = Folders.NameOf(p.Launch);
                Folders.DeleteIfEmpty(n);
                return !Folders.Exists(n);
            });
            SavePinsSafe();
            RefreshWindows(true);
        }

        // Seret berkas/app dari Explorer: ke ikon folder = masuk folder; ke tempat lain di Dock = di-pin.
        protected override void OnDragEnter(DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            mouseInside = true; hideTarget = 0f; StartAnim();
            base.OnDragEnter(e);
        }

        protected override void OnDragOver(DragEventArgs e)
        {
            e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            base.OnDragOver(e);
        }

        protected override void OnDragLeave(EventArgs e)
        {
            mouseInside = false; hideDelay.Start();
            base.OnDragLeave(e);
        }

        protected override void OnDragDrop(DragEventArgs e)
        {
            base.OnDragDrop(e);
            string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
            if (files == null) return;
            Point c = PointToClient(new Point(e.X, e.Y));
            int idx = HitIndex(c.X);
            DockItem target = idx >= 0 ? items[idx] : null;
            foreach (string f in files)
            {
                if (target != null && target.IsFolder) Folders.Add(target.Name, f, null);
                else if (PinIndex(f) < 0) { PinSpec p = new PinSpec(); p.Launch = f; pins.Add(p); }
            }
            SavePinsSafe();
            RefreshWindows(true);
        }

        protected override void WndProc(ref Message m)
        {
            if (taskbarCreated != 0 && m.Msg == taskbarCreated)
            {
                // explorer.exe restart: sembunyikan lagi taskbar barunya dan pasang ulang hook-nya
                if (Settings.HideTaskbar && isPrimary) TaskbarHider.Hide();
                if (isPrimary) Program.HookExplorer();
                BeginInvoke(new MethodInvoker(Relayout));
            }
            base.WndProc(ref m);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) { try { DockPreview.Forget(this); } catch { } }   // pratinjau milik Dock ini (monitor dicabut) ikut ditutup
            if (disposing) { anim.Dispose(); debounce.Dispose(); hideDelay.Dispose(); upWatch.Dispose(); if (pinsRetry != null) pinsRetry.Dispose(); pressedAttr.Dispose(); if (tipFont != null) tipFont.Dispose(); }
            if (disposing)
            {
                foreach (DockItem o in draw) if (o.Ghost != null) { o.Ghost.Dispose(); o.Ghost = null; }
                FreeBgPaths(); fillBrush.Dispose(); dotBrush.Dispose(); linePen.Dispose();
                if (fadeAttr != null) fadeAttr.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
