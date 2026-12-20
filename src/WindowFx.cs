using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Animasi jendela "nyambung ke Dock" (mati secara bawaan, Settings.WindowFx).
    // Tanpa injeksi dan tanpa mengubah jendela milik proses lain: gambar jendela dipinjam lewat thumbnail DWM
    // (API publik yang juga dipakai Alt+Tab) ke satu jendela overlay milik wiios yang tembus klik.
    // Satu-satunya pengaturan Windows yang diubah: animasi minimize/maximize bawaan (SPI_SETANIMATION),
    // supaya tidak dobel. Nilainya dicatat di Settings.OrigMinAnimate dan dikembalikan saat fitur dimatikan/keluar.
    //
    // - Minimize: "Genie" 380 ms, N irisan thumbnail membentuk corong ke ikon Dock (cadangan: mengecil biasa 300 ms).
    // - Pulih, buka dari Dock, dan jendela app baru: jendela asli langsung tampil (tidak bisa disembunyikan tanpa
    //   menyentuh proses lain), jadi efeknya "pop": thumbnail 5% lebih besar, alfa 0,85, mengendap seperti pegas
    //   teredam ke ukuran asli lalu memudar (240 ms). Tidak pernah lebih kecil dari jendela asli, jadi tidak dobel.
    // - Tutup: potret kecil terakhir jendela aktif memudar + mengecil ke tengah (190 ms). Lihat "efek tutup".
    // Animasi selaras vblank (VTimer). Biaya: nol saat tidak dipakai (overlay dibuat saat animasi pertama,
    // timer hanya hidup selama animasi; potret hanya diambil sekali per pergantian jendela aktif).
    internal static class WindowFx
    {
        static Dock dock;
        static bool active;
        static int sessionOrig = -1;   // nilai asli yang dimatikan di sesi ini (cadangan bila settings.ini ditimpa)

        public static void ApplySetting(Dock d)
        {
            dock = d;
            if (Settings.WindowFx)
            {
                if (Settings.OrigMinAnimate < 0)
                {
                    int cur = sessionOrig >= 0 ? sessionOrig : GetMinAnimate();
                    if (cur < 0) { active = false; return; }   // tidak bisa dibaca: jangan ubah apa pun
                    Settings.OrigMinAnimate = cur;
                    Settings.Save();
                }
                if (sessionOrig < 0) sessionOrig = Settings.OrigMinAnimate;
                if (GetMinAnimate() != 0) SetMinAnimate(0);
                active = true;
            }
            else
            {
                active = false;
                Finish();
                StopSnap();
                int orig = Settings.OrigMinAnimate >= 0 ? Settings.OrigMinAnimate : sessionOrig;
                if (orig >= 0 && GetMinAnimate() != orig) SetMinAnimate(orig);
                sessionOrig = -1;
                if (Settings.OrigMinAnimate >= 0) { Settings.OrigMinAnimate = -1; Settings.Save(); }
                launches.Clear();
            }
        }

        // Keluar wiios / logoff: kembalikan animasi Windows. Settings tidak diubah (start berikutnya mematikannya lagi).
        public static void Shutdown()
        {
            active = false;
            // SessionEnded bisa datang dari thread lain: pembersihan tidak boleh menghalangi RestoreSystem
            try { Finish(); if (snapHost == null || !snapHost.InvokeRequired) StopSnap(); } catch { }
            RestoreSystem();
        }

        // Juga dipakai "wiios.exe --restore".
        public static void RestoreSystem()
        {
            int orig = sessionOrig >= 0 ? sessionOrig : Settings.OrigMinAnimate;
            if (orig >= 0 && GetMinAnimate() != orig) SetMinAnimate(orig);
        }

        const uint SPI_GETANIMATION = 0x48, SPI_SETANIMATION = 0x49, SPI_GETCLIENTAREAANIMATION = 0x1042, SPIF_SENDCHANGE = 0x2;

        static int GetMinAnimate()
        {
            Native.ANIMATIONINFO ai = new Native.ANIMATIONINFO();
            ai.cbSize = Marshal.SizeOf(typeof(Native.ANIMATIONINFO));
            if (!Native.SystemParametersInfoAnim(SPI_GETANIMATION, (uint)ai.cbSize, ref ai, 0)) return -1;
            return ai.iMinAnimate != 0 ? 1 : 0;
        }

        // Tanpa SPIF_UPDATEINIFILE: hanya untuk sesi ini, tidak ditulis ke registry. Bila wiios mati paksa,
        // nilai aslinya kembali sendiri saat logoff, dan start berikutnya memulihkannya dari Settings.OrigMinAnimate.
        static void SetMinAnimate(int v)
        {
            Native.ANIMATIONINFO ai = new Native.ANIMATIONINFO();
            ai.cbSize = Marshal.SizeOf(typeof(Native.ANIMATIONINFO));
            ai.iMinAnimate = v;
            Native.SystemParametersInfoAnim(SPI_SETANIMATION, (uint)ai.cbSize, ref ai, SPIF_SENDCHANGE);
        }

        // ---------- kapan boleh beranimasi ----------

        static bool CanAnimate()
        {
            if (!active || dock == null || dock.IsDisposed) return false;
            if (!Native.IsWindowVisible(dock.Handle)) return false;   // ada app layar penuh (Program.SetFullscreen)
            int q;
            if (Native.SHQueryUserNotificationState(out q) == 0 && (q == 2 || q == 3 || q == 4)) return false;   // layar penuh / game / presentasi
            if (Quiet.Active || Quiet.Lite) return false;   // mode senyap / Penghemat baterai: tanpa genie dan efek jendela
            bool anim;
            if (Native.SystemParametersInfoBool(SPI_GETCLIENTAREAANIMATION, 0, out anim, 0) && !anim) return false;   // "efek animasi" dimatikan
            return true;
        }

        // Rect jendela (termasuk bingkai tak terlihat, sama dengan sumber thumbnail) di monitor utama.
        static bool WindowRect(IntPtr h, out Rectangle r)
        {
            r = Rectangle.Empty;
            Screen p = Screen.PrimaryScreen;
            Native.RECT wr;
            if (!Native.IsIconic(h))
            {
                if (!Native.GetWindowRect(h, out wr)) return false;
                r = Rectangle.FromLTRB(wr.Left, wr.Top, wr.Right, wr.Bottom);
            }
            else
            {   // sudah mengecil: posisi normalnya (koordinat area kerja) dari placement
                Native.WINDOWPLACEMENT wp = new Native.WINDOWPLACEMENT();
                wp.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
                if (!Native.GetWindowPlacement(h, ref wp)) return false;
                r = Rectangle.FromLTRB(wp.rcNormal.Left, wp.rcNormal.Top, wp.rcNormal.Right, wp.rcNormal.Bottom);
                r.Offset(p.WorkingArea.X - p.Bounds.X, p.WorkingArea.Y - p.Bounds.Y);
                if ((wp.flags & 0x2) != 0 && p.Bounds.Contains(Center(r))) r = p.WorkingArea;   // WPF_RESTORETOMAXIMIZED
            }
            return r.Width >= 120 && r.Height >= 80 && p.Bounds.Contains(Center(r));
        }


        // ---------- kejadian ----------

        public static void OnMinimizeStart(IntPtr h)
        {
            if (!CanAnimate() || !WindowTracker.IsAppWindow(h)) return;
            Rectangle r;
            if (!WindowRect(h, out r)) return;
            Genie(h, r, DockTarget(h));
        }

        public static void OnMinimizeEnd(IntPtr h)
        {
            if (!CanAnimate() || !WindowTracker.IsAppWindow(h)) return;
            Pop(h, true);
        }

        // App yang diluncurkan dari Dock (10 dtk terakhir): jendela pertamanya "muncul" dari arah ikon.
        static readonly Dictionary<string, long> launches = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        static readonly Stopwatch since = Stopwatch.StartNew();

        public static void NoteLaunch(string launch)
        {
            if (!active || launch == null) return;
            launches[launch] = since.ElapsedMilliseconds;
        }

        public static void OnForeground(IntPtr h)
        {
            if (!active) return;
            if (h == snapWnd) snapAwaySince = -1; else if (snapAwaySince < 0) snapAwaySince = since.ElapsedMilliseconds;
            // Jendela app yang belum pernah dilihat Dock = baru dibuka (atau muncul lagi dari tray). Dicek sebelum
            // DockTarget, karena IconScreenRect mencatat jendela itu ke cache WindowTracker.
            bool fresh = !WindowTracker.IsKnown(h);
            string hit = null;
            if (launches.Count > 0)
            {
                long now = since.ElapsedMilliseconds;
                List<string> old = null;
                foreach (KeyValuePair<string, long> kv in launches)
                {
                    if (now - kv.Value > 10000) { if (old == null) old = new List<string>(); old.Add(kv.Key); continue; }
                    if (hit == null && WindowTracker.IsAppWindow(h) && Dock.LaunchMatches(kv.Key, h)) hit = kv.Key;
                }
                if (old != null) foreach (string k in old) launches.Remove(k);
                if (hit != null) launches.Remove(hit);
            }
            if (WindowTracker.IsAppWindow(h))
            {
                // Animasi buka/tutup bawaan Windows ikut mati bersama animasi minimize: wiios menggantinya.
                if ((hit != null || fresh) && CanAnimate()) Pop(h, hit != null);
                ScheduleSnap(h, 450);
            }
        }

        // Jendela aktif selesai digeser/diubah ukuran atau judulnya berubah: potret ulang (sekali, setelah tenang).
        public static void OnWindowChanged(IntPtr h)
        {
            if (!active || h != Native.GetForegroundWindow()) return;
            // judul yang terus berubah (pemutar media, jam): paling sering sekali per 5 dtk
            long wait = h == snapWnd ? 5000 - (since.ElapsedMilliseconds - snapAt) : 0;
            ScheduleSnap(h, (int)Math.Max(600, wait));
        }

        static void Pop(IntPtr h, bool towardDock)
        {
            Rectangle r;
            if (!WindowRect(h, out r)) return;
            Point a = Center(r);
            if (towardDock)
            {   // titik jangkar: titik di jendela yang paling dekat ke ikon (di dalam jendela, jadi skala >1 tetap menutupinya)
                Point ic = Center(DockTarget(h));
                a = new Point(Math.Max(r.Left, Math.Min(r.Right, ic.X)), Math.Max(r.Top, Math.Min(r.Bottom, ic.Y)));
            }
            PlayPop(h, r, a);
        }

        // Ikon app di Dock; bila Dock turun penuh atau app tidak punya ikon: tepi bawah tengah layar.
        static Rectangle DockTarget(IntPtr h)
        {
            Rectangle icon = dock.FullyHidden ? Rectangle.Empty : dock.IconScreenRect(h);
            if (!icon.IsEmpty) return icon;
            Rectangle b = Screen.PrimaryScreen.Bounds;
            int s = Math.Max(24, b.Height / 22);
            return new Rectangle(b.Left + (b.Width - s) / 2, b.Bottom - s, s, s);
        }

        static Point Center(Rectangle r) { return new Point(r.Left + r.Width / 2, r.Top + r.Height / 2); }

        // ---------- animasi ----------
        // Satu overlay dipakai ulang. Semua thumbnail tercatat di 'thumbs' dan SELALU dilepas di Finish()
        // (selesai, jendela sumber hilang, animasi baru, fitur dimatikan, keluar).

        const int MODE_SCALE = 1, MODE_POP = 2, MODE_GENIE = 3, MODE_CLOSE = 4;
        static Overlay overlay;
        static VTimer timer;
        static readonly Stopwatch clock = new Stopwatch();
        static readonly List<IntPtr> thumbs = new List<IntPtr>();
        static int mode;
        static Rectangle from, to, box;
        static float dur;
        static Point anchor;
        static float[] ys;
        static Native.SIZE srcSize;

        // Minimize ala "Genie": N irisan horizontal dari jendela yang sama (thumbnail DWM dengan rcSource berbeda)
        // disusun membentuk corong yang menyempit ke ikon Dock. Bagian bawah sampai ke ikon lebih dulu.
        // Cadangan (thumbnail ke-2..N gagal, atau ikon tidak di bawah jendela): efek mengecil biasa.
        internal static void Genie(IntPtr h, Rectangle r, Rectangle icon)
        {
            Finish();
            if (!Prepare(h)) return;
            Rectangle a = Resize(r, srcSize.cx, srcSize.cy);   // ukuran dari DWM (jendela maximize punya bingkai tak terlihat)
            Rectangle b = Fit(a, icon);
            int n = Math.Max(20, Math.Min(36, a.Height / 14));   // lebih banyak irisan = tepi corong lebih halus
            bool genie = Center(icon).Y > Center(a).Y && b.Top - a.Top >= 60;
            for (int i = 1; genie && i < n; i++)
                if (Register(h) == IntPtr.Zero) genie = false;
            if (genie) { ys = new float[n + 1]; Run(MODE_GENIE, a, b, 380f); return; }
            while (thumbs.Count > 1) { Native.DwmUnregisterThumbnail(thumbs[thumbs.Count - 1]); thumbs.RemoveAt(thumbs.Count - 1); }
            Run(MODE_SCALE, a, b, 300f);
        }

        // Pulih/buka: jendela asli sudah tampil seketika; overlay (5% lebih besar, alfa 0,85) mengendap ke ukuran asli
        // seperti pegas teredam kritis (tanpa memantul ke bawah 1, jadi selalu menutupi jendela asli) lalu memudar.
        internal static void PlayPop(IntPtr h, Rectangle r, Point a)
        {
            Finish();
            if (!Prepare(h)) return;
            anchor = a;
            Run(MODE_POP, r, ScaleAbout(r, a, 1.05f), 240f);
        }

        static IntPtr Register(IntPtr src)
        {
            IntPtr t;
            if (Native.DwmRegisterThumbnail(overlay.Handle, src, out t) != 0 || t == IntPtr.Zero) return IntPtr.Zero;
            thumbs.Add(t);
            return t;
        }

        // Overlay siap + thumbnail pertama + ukuran sumber. false = gagal (sudah dibersihkan).
        static bool Prepare(IntPtr src)
        {
            if (overlay == null || overlay.IsDisposed) overlay = new Overlay();
            if (Register(src) == IntPtr.Zero) return false;
            if (Native.DwmQueryThumbnailSourceSize(thumbs[0], out srcSize) != 0 || srcSize.cx <= 0 || srcSize.cy <= 0) { Finish(); return false; }
            return true;
        }

        static void Run(int m, Rectangle a, Rectangle b, float ms)
        {
            mode = m; from = a; to = b; dur = ms;
            Rectangle mon = Screen.PrimaryScreen.Bounds;
            box = Rectangle.Union(a, b);
            box.Inflate(2, 2);
            box.Intersect(mon);
            // overlay selebar layar bisa dikira "app layar penuh" oleh shell: sisakan 1 px
            if (box == mon) box.Height -= 1;
            if (box.Width <= 0 || box.Height <= 0) { Finish(); return; }
            clock.Restart();
            if (!Frame(0f)) { Finish(); return; }
            Native.SetWindowPos(overlay.Handle, (IntPtr)(-1), box.X, box.Y, box.Width, box.Height, 0x0010 | 0x0040);   // TOPMOST, NOACTIVATE|SHOWWINDOW
            if (timer == null) { timer = new VTimer(); timer.Interval = 1; timer.Tick += OnTick; }   // tiap frame, selaras vblank
            timer.Start();
        }

        static void OnTick(object s, EventArgs e)
        {
            float t = Math.Min(1f, (float)clock.Elapsed.TotalMilliseconds / dur);
            bool ok = false;
            try { ok = Frame(t); }
            finally { if (!ok || t >= 1f) Finish(); }
        }

        static bool Frame(float t)
        {
            if (thumbs.Count == 0) return false;
            if (mode == MODE_GENIE) return GenieFrame(t);
            if (mode == MODE_POP)
            {
                float x = 7.5f * t;
                float k = 1f + (to.Width / (float)from.Width - 1f) * (1f + x) * (float)Math.Exp(-x);
                float o = 0.85f * (1f - Smooth(Clamp01((t - 0.2f) / 0.8f)));
                return Put(thumbs[0], ScaleAbout(from, anchor, k), o, Rectangle.Empty);
            }
            if (mode == MODE_CLOSE)
            {
                float e = 1f - (1f - t) * (1f - t);   // ease-out
                return Put(thumbs[0], ScaleAbout(from, Center(from), 1f - 0.1f * e), 0.92f * (1f - e), Rectangle.Empty);
            }
            float ei = InOut(t);   // MODE_SCALE
            float f = Clamp01((t - 0.55f) / 0.45f);
            Rectangle r = Rectangle.FromLTRB(Lerp(from.Left, to.Left, ei), Lerp(from.Top, to.Top, ei), Lerp(from.Right, to.Right, ei), Lerp(from.Bottom, to.Bottom, ei));
            return Put(thumbs[0], r, 1f - 0.65f * f, Rectangle.Empty);
        }

        static bool GenieFrame(float t)
        {
            int n = thumbs.Count;
            float bend = Smooth(Clamp01(t / 0.45f));                  // corong terbentuk di awal
            float slide = InOut(Clamp01((t - 0.08f) / 0.84f));         // isi jendela mengalir turun ke ikon
            const float lag = 0.5f;                                  // bawah berangkat lebih dulu dari atas
            for (int k = 0; k <= n; k++)
            {
                float s = (float)k / n;
                float q = Clamp01(slide * (1f + lag) - (1f - s) * lag);
                float y0 = from.Top + s * from.Height, y1 = to.Top + s * to.Height;
                ys[k] = y0 + (y1 - y0) * q;
                if (k > 0 && ys[k] < ys[k - 1]) ys[k] = ys[k - 1];
            }
            float span = to.Top - from.Top;
            float o = 1f - Smooth(Clamp01((t - 0.72f) / 0.28f));
            bool ok = true;
            for (int k = 0; k < n; k++)
            {
                int top = (int)Math.Round(ys[k]), bot = (int)Math.Round(ys[k + 1]);
                float p = Smooth(Clamp01(((ys[k] + ys[k + 1]) / 2f - from.Top) / span)) * bend;
                int l = (int)Math.Round(from.Left + (to.Left - from.Left) * p);
                int r = (int)Math.Round(from.Right + (to.Right - from.Right) * p);
                Rectangle src = Rectangle.FromLTRB(0, srcSize.cy * k / n, srcSize.cx, srcSize.cy * (k + 1) / n);
                if (!Put(thumbs[k], Rectangle.FromLTRB(l, top, Math.Max(l + 1, r), bot), o, src)) ok = false;
            }
            return ok;
        }

        static bool Put(IntPtr th, Rectangle dst, float opacity, Rectangle src)
        {
            Native.DWM_THUMBNAIL_PROPERTIES p = new Native.DWM_THUMBNAIL_PROPERTIES();
            p.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_OPACITY | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_SOURCECLIENTAREAONLY;
            if (!src.IsEmpty)
            {
                p.dwFlags |= Native.DWM_TNP_RECTSOURCE;
                p.rcSource.Left = src.Left; p.rcSource.Top = src.Top; p.rcSource.Right = src.Right; p.rcSource.Bottom = src.Bottom;
            }
            p.rcDestination.Left = dst.Left - box.X; p.rcDestination.Top = dst.Top - box.Y;
            p.rcDestination.Right = dst.Right - box.X; p.rcDestination.Bottom = dst.Bottom - box.Y;
            p.opacity = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(opacity * 255f)));
            p.fVisible = dst.Height > 0 && dst.Width > 0;   // irisan setinggi 0 (sudah terlipat): sembunyikan
            p.fSourceClientAreaOnly = false;
            return Native.DwmUpdateThumbnailProperties(th, ref p) == 0;   // jendela sumber tertutup: berhenti
        }

        static Rectangle Resize(Rectangle r, int w, int h)
        {
            Point c = Center(r);
            return new Rectangle(c.X - w / 2, c.Y - h / 2, w, h);
        }

        // Ukuran akhir mengikuti rasio jendela di dalam kotak ikon.
        static Rectangle Fit(Rectangle a, Rectangle b)
        {
            float kf = Math.Min((float)b.Width / a.Width, (float)b.Height / a.Height);
            int w = Math.Max(1, (int)(a.Width * kf)), hh = Math.Max(1, (int)(a.Height * kf));
            Point c = Center(b);
            return new Rectangle(c.X - w / 2, c.Y - hh / 2, w, hh);
        }

        static Rectangle ScaleAbout(Rectangle r, Point a, float k)
        {
            return Rectangle.FromLTRB(
                (int)Math.Floor(a.X + (r.Left - a.X) * k), (int)Math.Floor(a.Y + (r.Top - a.Y) * k),
                (int)Math.Ceiling(a.X + (r.Right - a.X) * k), (int)Math.Ceiling(a.Y + (r.Bottom - a.Y) * k));
        }

        static float Clamp01(float v) { return v < 0f ? 0f : (v > 1f ? 1f : v); }
        static float Smooth(float u) { return u * u * (3f - 2f * u); }
        static float InOut(float t) { return t < 0.5f ? 4f * t * t * t : 1f - (float)Math.Pow(-2f * t + 2f, 3) / 2f; }
        static int Lerp(int a, int b, float e) { return (int)Math.Round(a + (b - a) * e); }

        static void Finish()
        {
            if (timer != null) timer.Stop();
            for (int i = 0; i < thumbs.Count; i++) Native.DwmUnregisterThumbnail(thumbs[i]);
            thumbs.Clear();
            mode = 0;
            ys = null;
            if (overlay != null && !overlay.IsDisposed && overlay.IsHandleCreated) Native.ShowWindow(overlay.Handle, Native.SW_HIDE);
            if (closing) { closing = false; DropSnap(); }   // snapshot sudah dipakai: lepaskan
        }

        // ---------- efek tutup ----------
        // Windows tidak memberi gambar jendela yang sudah ditutup, jadi wiios menyimpan SATU potret kecil jendela aktif
        // (PrintWindow PW_RENDERFULLCONTENT, hanya membaca, maks 1024x640 ≈ 2,5 MB, hanya di RAM). Diambil sekali
        // ~0,5 dtk setelah jendela aktif berganti / selesai digeser / judulnya berubah, di thread latar (jendela macet
        // tidak bisa membuat wiios macet). Saat jendela itu disembunyikan/dihancurkan (hook out-of-context hanya untuk
        // prosesnya), potret ditampilkan memudar + mengecil ke tengah (~190 ms) lewat thumbnail DWM dari jendela
        // di luar layar milik wiios. Dilewati: proses admin (ditinggikan), jendela yang minta tidak direkam
        // (display affinity), jendela macet, kelas jendela game, layar penuh/game, jendela milik wiios.

        static readonly int selfPid = Process.GetCurrentProcess().Id;
        static readonly HashSet<string> gameClasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "UnityWndClass", "UnrealWindow", "SDL_app", "GLFW30", "CryENGINE", "Valve001", "SDL_Window", "OgreD3D11Wnd", "RiotWindowClass"
        };
        static Timer snapTimer;
        static IntPtr snapWant, snapWnd;
        static Rectangle snapRect;
        static SnapHost snapHost;
        static int snapPid, snapGen;
        static long capturingSince = -1, snapAwaySince = -1, snapAt;
        static bool closing;
        static IntPtr hideHook, destroyHook;
        static Native.WinEventProc snapProc;

        static void ScheduleSnap(IntPtr h, int ms)
        {
            snapWant = h;
            if (snapTimer == null) { snapTimer = new Timer(); snapTimer.Tick += delegate { snapTimer.Stop(); TakeSnap(); }; }
            snapTimer.Stop();
            snapTimer.Interval = ms;
            snapTimer.Start();
        }

        static void TakeSnap()
        {
            IntPtr h = snapWant;
            if (h == IntPtr.Zero || h != Native.GetForegroundWindow()) return;
            if (mode != 0) { ScheduleSnap(h, 400); return; }   // jangan memotret saat animasi berjalan
            if (capturingSince >= 0 && since.ElapsedMilliseconds - capturingSince < 3000) { ScheduleSnap(h, 600); return; }
            if (!CanAnimate() || !WindowTracker.IsAppWindow(h) || Native.IsIconic(h) || Native.IsHungAppWindow(h)) return;
            uint aff;
            if (!Native.GetWindowDisplayAffinity(h, out aff) || aff != 0) return;   // jendela yang minta tidak direkam
            if (gameClasses.Contains(WindowTracker.ClassName(h))) return;
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == 0 || pid == selfPid || !IsPlainProcess(pid)) return;
            Rectangle wr;
            if (!WindowRect(h, out wr)) return;
            Native.RECT vr;   // bagian yang tampak (tanpa bingkai tak terlihat untuk resize)
            Rectangle vis = Native.DwmGetWindowRect(h, 9, out vr, Marshal.SizeOf(typeof(Native.RECT))) == 0
                ? Rectangle.FromLTRB(vr.Left, vr.Top, vr.Right, vr.Bottom) : wr;
            vis.Intersect(wr);
            if (vis.Width < 120 || vis.Height < 80) return;
            Rectangle crop = new Rectangle(vis.X - wr.X, vis.Y - wr.Y, vis.Width, vis.Height);
            int gen = ++snapGen;
            capturingSince = since.ElapsedMilliseconds;
            Control ui = dock;
            System.Threading.Thread th = new System.Threading.Thread(delegate ()
            {
                Bitmap small = null;
                try { small = Capture(h, wr.Width, wr.Height, crop); } catch { small = null; }
                try { ui.BeginInvoke((MethodInvoker)delegate { capturingSince = -1; SnapReady(gen, h, pid, vis, small); }); }
                catch { if (small != null) small.Dispose(); }
            });
            th.IsBackground = true;
            th.Priority = System.Threading.ThreadPriority.BelowNormal;
            th.Start();
        }

        // Proses biasa milik pengguna (tidak ditinggikan). Gagal membaca = anggap sensitif.
        static bool IsPlainProcess(int pid)
        {
            IntPtr hp = Native.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (hp == IntPtr.Zero) return false;
            try
            {
                IntPtr tok;
                if (!Native.OpenProcessToken(hp, 0x0008, out tok)) return false;   // TOKEN_QUERY
                try
                {
                    int elevated, len;
                    return Native.GetTokenInformation(tok, 20, out elevated, 4, out len) && elevated == 0;   // TokenElevation
                }
                finally { Native.CloseHandle(tok); }
            }
            finally { Native.CloseHandle(hp); }
        }

        // Thread latar. Bitmap ukuran penuh hanya sementara (langsung dibuang), yang disimpan versi kecil.
        static Bitmap Capture(IntPtr h, int w, int hh, Rectangle crop)
        {
            float k = Math.Min(0.5f, Math.Min(1024f / crop.Width, 640f / crop.Height));
            int sw = Math.Max(1, (int)(crop.Width * k)), sh = Math.Max(1, (int)(crop.Height * k));
            using (Bitmap full = new Bitmap(w, hh, System.Drawing.Imaging.PixelFormat.Format32bppRgb))
            {
                using (Graphics g = Graphics.FromImage(full))
                {
                    IntPtr dc = g.GetHdc();
                    bool ok;
                    try { ok = Native.PrintWindow(h, dc, 2); }   // PW_RENDERFULLCONTENT
                    finally { g.ReleaseHdc(dc); }
                    if (!ok) return null;
                }
                if (Blank(full, crop)) return null;   // tidak ada isi (mis. ditolak): jangan tampilkan kotak hitam
                Bitmap small = new Bitmap(sw, sh, System.Drawing.Imaging.PixelFormat.Format32bppRgb);
                using (Graphics g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.Half;
                    g.DrawImage(full, new Rectangle(0, 0, sw, sh), crop, GraphicsUnit.Pixel);
                }
                return small;
            }
        }

        static bool Blank(Bitmap b, Rectangle c)
        {
            for (int i = 1; i < 5; i++)
                for (int j = 1; j < 5; j++)
                {
                    Color px = b.GetPixel(c.X + c.Width * i / 5, c.Y + c.Height * j / 5);
                    if ((px.R | px.G | px.B) != 0) return false;
                }
            return true;
        }

        static void SnapReady(int gen, IntPtr h, int pid, Rectangle vis, Bitmap small)
        {
            if (gen != snapGen || small == null || !active || !Native.IsWindow(h) || closing)
            {
                if (small != null) small.Dispose();
                return;
            }
            if (snapHost == null || snapHost.IsDisposed) snapHost = new SnapHost();
            snapHost.SetImage(small);
            snapWnd = h; snapRect = vis; snapAt = since.ElapsedMilliseconds;
            snapAwaySince = h == Native.GetForegroundWindow() ? -1 : since.ElapsedMilliseconds;
            if (pid != snapPid || hideHook == IntPtr.Zero)
            {
                Unhook();
                if (snapProc == null) snapProc = OnSnapEvent;
                hideHook = Native.SetWinEventHook(0x8003, 0x8003, IntPtr.Zero, snapProc, (uint)pid, 0, 0x0002);      // EVENT_OBJECT_HIDE
                destroyHook = Native.SetWinEventHook(0x8001, 0x8001, IntPtr.Zero, snapProc, (uint)pid, 0, 0x0002);   // EVENT_OBJECT_DESTROY
                snapPid = pid;
            }
        }

        static void OnSnapEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            try
            {
                if (hwnd != snapWnd || idObject != 0 || snapWnd == IntPtr.Zero) return;
                PlayClose();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        internal static void PlayClose()
        {
            IntPtr h = snapWnd;
            snapWnd = IntPtr.Zero;
            // Hanya jendela yang sedang aktif (atau baru saja, karena menutupnya memindahkan fokus): jendela di belakang
            // yang tertutup tidak boleh "muncul" di atas jendela lain.
            bool wasActive = snapAwaySince < 0 || since.ElapsedMilliseconds - snapAwaySince < 400;
            if (snapHost == null || snapHost.IsDisposed || !wasActive || !CanAnimateClose()) { DropSnap(); return; }
            Rectangle r = snapRect;
            Native.RECT vr;   // masih ada (baru disembunyikan): pakai posisi terkininya
            if (Native.IsWindow(h) && !Native.IsIconic(h) && Native.DwmGetWindowRect(h, 9, out vr, Marshal.SizeOf(typeof(Native.RECT))) == 0 && vr.Right - vr.Left >= 120 && vr.Bottom - vr.Top >= 80)
                r = Rectangle.FromLTRB(vr.Left, vr.Top, vr.Right, vr.Bottom);
            Finish();
            if (!Prepare(snapHost.Handle)) { DropSnap(); return; }
            closing = true;
            Run(MODE_CLOSE, r, r, 190f);
        }

        static bool CanAnimateClose() { return CanAnimate() || testing; }
        internal static bool testing = false;   // hanya program uji (jendela tes sendiri, tanpa Dock); produksi selalu false

        static void Unhook()
        {
            if (hideHook != IntPtr.Zero) Native.UnhookWinEvent(hideHook);
            if (destroyHook != IntPtr.Zero) Native.UnhookWinEvent(destroyHook);
            hideHook = destroyHook = IntPtr.Zero;
            snapPid = 0;
        }

        // Lepas potret, jendela snapshot, dan hook (fitur mati, keluar, atau potret sudah dipakai).
        static void DropSnap()
        {
            snapWnd = IntPtr.Zero;
            Unhook();
            if (snapHost != null) { snapHost.Dispose(); snapHost = null; }
        }

        static void StopSnap()
        {
            if (snapTimer != null) snapTimer.Stop();
            snapWant = IntPtr.Zero;
            snapGen++;   // hasil potret yang masih berjalan dibuang
            closing = false;
            DropSnap();
        }

        // Jendela milik wiios: tanpa bingkai, tembus klik, tidak pernah aktif, latar transparan (kaca DWM penuh).
        sealed class Overlay : Form
        {
            public Overlay()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                BackColor = Color.Black;
                Text = "";
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= Native.WS_EX_LAYERED | 0x20 /*WS_EX_TRANSPARENT*/ | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                    return cp;
                }
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                Native.SetLayeredWindowAttributes(Handle, 0, 255, 0x2);   // LWA_ALPHA
                Native.MARGINS m = new Native.MARGINS(); m.Left = m.Right = m.Top = m.Bottom = -1;
                Native.DwmExtendFrameIntoClientArea(Handle, ref m);      // latar hitam = transparan
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)3; return; }   // MA_NOACTIVATE
                if (m.Msg == 0x0084) { m.Result = (IntPtr)(-1); return; }                // WM_NCHITTEST: HTTRANSPARENT
                base.WndProc(ref m);
            }
        }

        // Pemegang potret: jendela milik wiios di luar layar (tidak pernah terlihat, tidak ada di Alt+Tab/Dock),
        // hanya menjadi sumber thumbnail DWM supaya skala/alfa dikerjakan GPU (CPU per frame ~0).
        sealed class SnapHost : Form
        {
            Bitmap bmp;

            public SnapHost()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                BackColor = Color.Black;
                Text = "";
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= Native.WS_EX_NOACTIVATE | Native.WS_EX_TOOLWINDOW;
                    return cp;
                }
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            public void SetImage(Bitmap b)
            {
                Bitmap old = bmp;
                bmp = b;
                if (old != null) old.Dispose();
                // Di luar semua monitor (jendela ter-cloak tidak digambar DWM ke thumbnail, sudah diuji): tidak pernah tampak.
                Rectangle vs = SystemInformation.VirtualScreen;
                Native.SetWindowPos(Handle, IntPtr.Zero, vs.Right + 64, vs.Top, b.Width, b.Height, 0x0010 | 0x0040 | 0x0004);   // NOACTIVATE|SHOWWINDOW|NOZORDER
                Invalidate();
                Update();
            }

            protected override void OnPaintBackground(PaintEventArgs e) { }
            protected override void OnPaint(PaintEventArgs e) { if (bmp != null) e.Graphics.DrawImageUnscaled(bmp, 0, 0); }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)3; return; }
                if (m.Msg == 0x0084) { m.Result = (IntPtr)(-1); return; }
                base.WndProc(ref m);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing && bmp != null) { bmp.Dispose(); bmp = null; }
                base.Dispose(disposing);
            }
        }
    }
}
