using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Wiios
{
    // Notch ala Dynamic Island, menempel di tepi atas layar, tengah.
    //   Tersembunyi : tidak ada lagu & timer (sentuh tepi atas tengah 0,3 dtk untuk panel cepat)
    //   Kompak      : lagu diputar dan/atau timer berjalan
    //   Intip       : sebentar saat lagu berganti (2,6 dtk) atau timer selesai (12 dtk)
    //   Lebar       : kursor diam di atas notch 0,18 dtk (atau klik); mengecil 0,35 dtk setelah kursor pergi.
    //                 Mode "klik": hanya klik yang melebarkan; klik di luar / kursor pergi 1 dtk menutup.
    //   Tambahan    : rak file (seret ke notch), titik mikrofon/kamera, intip baterai, scroll = volume.
    // Bentuk, ukuran, warna, dan waktu animasi mengikuti spesifikasi desain (lihat README).
    // Hemat: digambar hanya saat ada perubahan; tidak ada timer yang hidup saat diam.
    internal sealed partial class Notch : AlphaWindow
    {
        protected override bool HideFromCapture { get { return true; } }

        enum View { Hidden, Compact, PeekTrack, PeekDone, PeekLevel, PeekCharge, Expanded }

        sealed class Btn { public string Id; public RectangleF R; public bool Enabled = true; }

        // ---------- keadaan ----------
        View view = View.Hidden;
        MediaState media;
        DateTime pausedSince = DateTime.MinValue;
        DateTime focusEnd = DateTime.MinValue;     // MinValue = timer mati
        TimeSpan focusPausedLeft = TimeSpan.Zero;  // > 0 = timer dijeda
        int focusMinutes;
        bool quickPanel;                            // panel cepat (dibuka dari tepi atas saat tersembunyi)
        DateTime hiddenUntil = DateTime.MinValue;  // "sembunyikan notch selama 1 jam"

        // ---------- geometri yang dianimasikan (DIP) ----------
        float curW, curH, curR, curA;              // A = opasitas isi. Target, pegas & frame: NotchMotion.cs

        readonly Timer dwell = new Timer(), leavePoll = new Timer(), peekTimer = new Timer(),
                       secondTick = new Timer(), pausedHide = new Timer(), emptyGrace = new Timer(),
                       unhide = new Timer(), edgeDwell = new Timer(), volIdle = new Timer(), artWait = new Timer();
        readonly List<Btn> btns = new List<Btn>();
        string hoverBtn, pressBtn;
        DateTime barsUntil = DateTime.MinValue;
        float barsPhase;

        // ---------- sumber daya (dibuat sekali per skala DPI / per lagu) ----------
        Font fTitle, fTitleSm, fSub, fCaption, fNum, fNumBig, fGlyph, fGlyphBig, fGlyphSm, fGlyphMd, fChip;
        float fontS;
        readonly Dictionary<int, Bitmap> artCache = new Dictionary<int, Bitmap>();
        Bitmap artSource;
        Color accent = Color.FromArgb(220, 255, 255, 255);

        const float Shoulder = 10, Margin = 26;    // bahu cekung (maks.) & ruang bayangan
        const float MaxW = 440, MaxH = 204;      // lebar maks. = panel lengkap (NotchHome); tinggi jendela dasar; rak/privasi menambah sementara (WinHeight)

        static readonly Color Orange = Color.FromArgb(255, 255, 159, 10), Green = Color.FromArgb(255, 48, 209, 88);

        public Notch()
        {
            InitMotion();   // frame, barsTick, fxTick: FrameClock selaras vblank (NotchMotion.cs)
            dwell.Interval = 180; dwell.Tick += delegate { dwell.Stop(); if (CursorInBody(0) && view != View.Expanded && view != View.Hidden) Expand(); };
            leavePoll.Interval = 50; leavePoll.Tick += delegate { CheckLeave(); };
            peekTimer.Tick += delegate
            {
                peekTimer.Stop();
                if (view == View.PeekTrack || view == View.PeekDone || view == View.PeekLevel || view == View.PeekCharge) Settle();
                else if (view == View.Expanded) Redraw();   // garis volume (scroll) di notch lebar selesai
            };
            secondTick.Interval = 1000; secondTick.Tick += delegate { OnSecond(); };
            barsTick.Interval = 1000 / BarsFps; barsTick.Tick += delegate { barsPhase += barsTick.Dt; WaveStep(barsTick.Dt); if (!BarsWanted() && WaveAtRest()) { barsTick.Stop(); Redraw(); } else RedrawBars(); };
            pausedHide.Interval = 30000;   // lagu dijeda: notch menghilang sendiri (lama jeda dari Pengaturan)
            pausedHide.Tick += delegate { pausedHide.Stop(); pausedExpired = true; if (view == View.Compact) Settle(); };
            // Banyak pemutar sempat mengirim judul kosong di antara dua lagu: tunggu sebentar sebelum menyembunyikan.
            emptyGrace.Interval = 1500;
            // Lebar/intip tidak diciutkan di sini (OnMediaCore: Lebar & intip -> Retarget), hanya kompak yang ikut Settle.
            emptyGrace.Tick += delegate { emptyGrace.Stop(); OnMediaCore(true); };
            // Lagu baru tanpa sampul: sampul lama dipertahankan sebentar (sampul baru biasanya menyusul 0,1-0,5 dtk).
            artWait.Interval = 1200;
            artWait.Tick += delegate
            {
                artWait.Stop();
                Bitmap want = media != null && media == Media.Current ? media.Art : null;   // bukan sampul milik data lama (sudah dibuang)
                if (want != artSource) { SetArt(want); Redraw(); }
            };
            // "Sembunyikan 1 jam" selesai: tampil lagi tanpa menunggu lagu berganti
            unhide.Tick += delegate { unhide.Stop(); Settle(); };
            // Animasi kecil (tombol ditekan, baterai mengisi): hidup hanya selama ada yang bergerak.
            fxTick.Interval = 0; fxTick.Tick += delegate { FxStep(); };
            // Notch tersembunyi: tepi atas tengah disentuh 0,3 dtk = panel cepat (garis 1 px milik notch, lihat StripWanted).
            edgeDwell.Interval = 300;
            edgeDwell.Tick += delegate { edgeDwell.Stop(); if (view == View.Hidden && InEdgeStrip(PointToClient(Cursor.Position))) OpenQuickPanel(); };
            // Objek volume untuk scroll dilepas setelah 3 dtk tidak dipakai.
            volIdle.Interval = 3000;
            volIdle.Tick += delegate { volIdle.Stop(); if (wheelAudio != null) { wheelAudio.Dispose(); wheelAudio = null; } };
            MouseMove += OnMove;
            MouseDown += delegate (object s, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left) return;
                if (view != View.Hidden && !Body().Contains(e.Location)) return;   // pita bayangan di luar badan: bukan notch
                pressBtn = BtnAt(e.Location); pressAt = e.Location;
                dragArmed = pressBtn != null && pressBtn.StartsWith("sh:");
                if (pressBtn != null) { pressAnimId = pressBtn; StartFx(); }
                if (pressBtn == "seek" && view == View.Expanded) BeginScrub(e.Location);
                Redraw();
            };
            MouseUp += OnUp;
            MouseWheel += OnWheel;
            MouseLeave += delegate
            {
                bool dirty = bodyHover || (hoverBtn != null && view != View.Expanded);
                bool grow = bodyHover && view == View.Compact;
                bodyHover = false; if (view != View.Expanded) hoverBtn = null;
                if (grow) HoverRetarget(); else if (dirty) Redraw();
            };
            DragEnter += OnDragEnter;
            DragOver += delegate (object s, DragEventArgs e) { e.Effect = dropHover ? DropEffect(e.AllowedEffect) : DragDropEffects.None; };
            DragLeave += delegate { if (!dropHover) return; dropHover = false; if (view == View.Expanded) Retarget(); };
            DragDrop += OnDragDrop;
            Shelf.Changed += PrewarmShelfIcons;   // sebelum OnShelfChanged: ikon siap sebelum notch melebar/bergerak
            Shelf.Changed += OnShelfChanged;
            Shelf.ProgressChanged += OnShelfProgress;
            Media.Changed += OnMedia;
            Media.TrackChanged += OnTrack;
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            RegisterIdleWatch();   // layar mati / terkunci: gelombang berhenti (NotchBattery.cs)
            Relayout();
            media = Media.Current;
            SetArt(media != null ? media.Art : null);
            if (media != null) lastPlayingSource = media.SourceId ?? "";   // sudah ada saat notch dibuat: anggap miliknya
            if (media != null && media.Title.Length > 0 && media.PlayingKnown && !media.Playing) { pausedSince = DateTime.Now; pausedExpired = false; StartPausedHide(); }
            Settle();
            ApplySettings();
        }

        bool pausedExpired;      // jeda/status tak diketahui sudah lewat 30 dtk: notch boleh menghilang
        string unknownKey = "";
        string lastPlayingKey = "";
        string lastPlayingSource = "";   // aplikasi yang terakhir benar-benar memutar  // lagu (mode judul jendela) yang status putarnya tidak diketahui
        bool fsHidden;           // ada aplikasi layar penuh: jangan animasi
        bool pendingDone;        // timer fokus selesai saat layar penuh

        // ---------- data ----------

        void OnMedia() { OnMediaCore(false); }

        // graceDone = masa tunggu judul kosong (emptyGrace) sudah habis: putuskan sekarang.
        void OnMediaCore(bool graceDone)
        {
            MediaState next = Media.Current;
            bool show = next != null && next.Title.Length > 0;
            if (!show && !graceDone && view != View.Hidden && view != View.PeekTrack && !FocusRunning)
            {   // judul kosong sesaat (ganti lagu): tampilan & lagu lama tetap (bukan kapsul kosong), putuskan 1,5 dtk lagi
                if (!emptyGrace.Enabled) emptyGrace.Start();
                return;
            }
            media = next;
            Bitmap want = media != null ? media.Art : null;
            if (want != artSource)
            {   // lagu baru datang tanpa sampul dulu (sampul menyusul): jangan berkedip ke placeholder/putih, tunggu sebentar
                if (want == null && show && artSource != null) { if (!artWait.Enabled) artWait.Start(); }
                else { artWait.Stop(); SetArt(want); }   // juga melepas sampul lama yang sudah dibuang
            }
            else artWait.Stop();
            if (show) emptyGrace.Stop();
            if (show && media.Playing && media.PlayingKnown) { pausedSince = DateTime.MinValue; pausedExpired = false; pausedHide.Stop(); unknownKey = ""; lastPlayingKey = media.TrackKey; lastPlayingSource = media.SourceId ?? ""; }
            else if (show && !media.PlayingKnown)
            {   // mode cadangan: tidak tahu diputar atau dijeda; tampil selama jendela pemutarnya masih ada (lihat HasMedia)
                if (media.TrackKey != unknownKey) { unknownKey = media.TrackKey; pausedSince = DateTime.MinValue; pausedExpired = false; pausedHide.Stop(); }
            }
            else if (show && pausedSince == DateTime.MinValue && !pausedExpired && (media.SourceId ?? "") != lastPlayingSource)
                pausedExpired = true;   // sesi lain yang sedang dijeda (bukan yang barusan diputar): tidak perlu ditampilkan
            else if (show && pausedSince == DateTime.MinValue && !pausedExpired)
            {
                pausedSince = DateTime.Now; StartPausedHide();
            }
            if (!show) { pausedSince = DateTime.MinValue; pausedExpired = false; pausedHide.Stop(); unknownKey = ""; }
            UpdateBars();
            UpdateSecondTick();
            if (!show && view == View.PeekTrack) { peekTimer.Stop(); Settle(); return; }   // jangan sisakan kapsul kosong
            if (view == View.Expanded || view == View.PeekTrack || view == View.PeekDone || view == View.PeekLevel || view == View.PeekCharge) { Retarget(); Redraw(); return; }
            // Tampilan ringkas: tidak ada yang berubah di layar = tidak perlu menggambar ulang
            string key = show ? media.TrackKey + "|" + media.Playing + "|" + (media.Art != null) + "|" + HasMedia : "";
            if (view == View.Compact && key == lastCompactKey && !animating) return;
            lastCompactKey = key;
            Settle();
        }

        string lastCompactKey = "";

        // Lama notch tetap tampil saat lagu dijeda (Pengaturan > Notch).
        void StartPausedHide()
        {
            pausedHide.Stop();
            string mode = Settings.NotchPause ?? "30s";
            if (mode == "keep") return;
            pausedHide.Interval = mode == "now" ? 1500 : 30000;
            pausedHide.Start();
        }

        // Visualizer hanya bergerak saat lagu benar-benar diputar dan diizinkan di Pengaturan.
        bool BarsWanted()
        {
            if (!Settings.NotchBars || media == null || !media.Playing || fsHidden || view == View.Hidden || ReduceMotion || !ScreenLive || Quiet.Active || Quiet.Lite) return false;
            if (view == View.Expanded) return HomeShowsMedia();
            if (DateTime.Now <= barsUntil || view == View.PeekTrack) return true;
            // kompak: hidup terus saat tersambung listrik; dengan baterai hanya saat kursor di atasnya (hemat)
            return view == View.Compact && HasMedia && (OnAC() || bodyHover);
        }

        void OnTrack()
        {
            if (media == null || !media.Playing || view == View.Hidden || fsHidden) return;
            pausedExpired = false;
            barsUntil = DateTime.Now.AddSeconds(4);
            UpdateBars();
            if (!Settings.NotchPeek) return;
            // Intip: tidak saat lebar, saat kursor di atas notch, atau saat disembunyikan pengguna
            if (view == View.Expanded || view == View.PeekDone || view == View.PeekLevel || view == View.PeekCharge || UserHidden() || CursorInBody(8)) return;
            ShowPeek(View.PeekTrack, 2600);
        }

        bool HasMedia
        {
            get
            {
                if (media == null || media.Title.Length == 0) return false;
                if (media.Playing && media.PlayingKnown) return true;
                // mode cadangan: tidak tahu putar/jeda, tampil selama jendela pemutarnya masih ada
                if (!media.PlayingKnown) return media.Window != IntPtr.Zero && Native.IsWindow(media.Window);
                return pausedSince != DateTime.MinValue && !pausedExpired;
            }
        }
        bool FocusRunning { get { return focusEnd != DateTime.MinValue || focusPausedLeft > TimeSpan.Zero; } }
        bool UserHidden() { return DateTime.Now < hiddenUntil; }

        TimeSpan FocusLeft
        {
            get
            {
                if (focusPausedLeft > TimeSpan.Zero) return focusPausedLeft;
                if (focusEnd == DateTime.MinValue) return TimeSpan.Zero;
                TimeSpan l = focusEnd - DateTime.Now;
                return l < TimeSpan.Zero ? TimeSpan.Zero : l;
            }
        }

        void StartFocus(int minutes)
        {
            focusMinutes = minutes;
            focusPausedLeft = TimeSpan.Zero;
            focusEnd = DateTime.Now.AddMinutes(minutes);
            quickPanel = false;
            UpdateSecondTick();
            Retarget(); Redraw();
        }

        void StopFocus()
        {
            focusEnd = DateTime.MinValue; focusPausedLeft = TimeSpan.Zero;
            UpdateSecondTick();
            if (view == View.Expanded) { Retarget(); Redraw(); } else Settle();
        }

        void ToggleFocusPause()
        {
            if (focusPausedLeft > TimeSpan.Zero) { focusEnd = DateTime.Now + focusPausedLeft; focusPausedLeft = TimeSpan.Zero; }
            else if (focusEnd != DateTime.MinValue) { focusPausedLeft = FocusLeft; focusEnd = DateTime.MinValue; }
            UpdateSecondTick();
            Redraw();
        }

        // Satu repaint per detik hanya saat timer berjalan atau progress lagu tampil (notch lebar).
        void UpdateSecondTick()
        {
            bool need = focusEnd != DateTime.MinValue || (!fsHidden && view == View.Expanded && media != null && media.HasTimeline && media.Playing && HomeShowsMedia())
                        || (sw.IsRunning && view != View.Hidden && !fsHidden);   // stopwatch: tampil di notch kompak/lebar (tidak saat layar penuh)
            if (need && !secondTick.Enabled) secondTick.Start();
            else if (!need) secondTick.Stop();
        }

        void OnSecond()
        {
            if (focusEnd != DateTime.MinValue && DateTime.Now >= focusEnd)
            {
                focusEnd = DateTime.MinValue;
                UpdateSecondTick();
                if (fsHidden) { pendingDone = true; return; }   // jangan berbunyi di tengah game; tampilkan setelah keluar
                if (NoteHoldsOpen) { pendingDone = true; Redraw(); return; }   // sedang mengetik catatan: tampilkan setelah selesai
                System.Media.SystemSounds.Asterisk.Play();
                ShowPeek(View.PeekDone, 12000);
                return;
            }
            if (view != View.Hidden && !fsHidden && ScreenLive) Redraw();   // layar penuh / layar mati / terkunci: tidak perlu menggambar
        }

        // Kabar "timer fokus selesai" yang ditunda (layar penuh / sedang mengetik catatan).
        void ShowPendingDone()
        {
            try
            {
                if (!pendingDone || fsHidden || NoteHoldsOpen || IsDisposed || !IsHandleCreated) return;
                pendingDone = false;
                if (FocusRunning) return;   // sudah ada timer baru: kabar lama tidak perlu
                System.Media.SystemSounds.Asterisk.Play();
                ShowPeek(View.PeekDone, 12000);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // ---------- perpindahan keadaan ----------

        // Keadaan "diam" yang seharusnya tampil sekarang (bukan intip / lebar).
        void Settle()
        {
            if (UserHidden() || (!HasMedia && !FocusRunning && !SwActive && ExtrasW() <= 0)) Go(View.Hidden);
            else Go(View.Compact);
        }

        void Expand() { quickPanel = !HasMedia && !FocusRunning; Go(View.Expanded); }

        // Pratinjau dari Pengaturan: intip lagu sebentar supaya hasil pengaturan notch langsung terlihat.
        public void PreviewSettings()
        {
            if (!IsHandleCreated || fsHidden || UserHidden() || view == View.Expanded) return;
            if (!Settings.NotchBars) barsTick.Stop();
            if (media != null && media.Title.Length > 0) { if (media.Playing) barsUntil = DateTime.Now.AddSeconds(2); if (BarsWanted() && !barsTick.Enabled) barsTick.Start(); ShowPeek(View.PeekTrack, 2200); }
            else Settle();
        }

        public void OpenQuickPanel()
        {
            if (view != View.Hidden || UserHidden() || fsHidden) return;   // hanya saat notch tersembunyi
            quickPanel = !HasMedia && !FocusRunning;
            Go(View.Expanded);
        }

        void ShowPeek(View v, int ms)
        {
            if ((v == View.PeekTrack || v == View.PeekCharge) && Quiet.Active) return;   // mode senyap: tidak mengintip
            Go(v);
            peekTimer.Stop(); peekTimer.Interval = ms; peekTimer.Start();
        }

        void Go(View v)
        {
            View old = view;
            if (v == old) { Retarget(); return; }
            view = v;
            if (old == View.Expanded && pendingMove) { pendingMove = false; MoveTo(pendingDevice); }   // pindah monitor ditunda selama notch lebar
            if (v == View.Expanded)
            {
                if (!leavePoll.Enabled) leavePoll.Start();
                HomeOnExpand();   // panel lengkap: pilih tab
                // Mode klik: klik di luar notch menutupnya (hook mouse hanya selama notch lebar).
                if (Settings.NotchOpen == "click" && !outsideOn) { outsideOn = true; OutsideClick.Add(this, "notch", InsideNotch, CloseFromOutside); }
            }
            else
            {
                EndNoteEdit();   // catatan disimpan sebelum notch mengecil
                leavePoll.Stop(); hoverBtn = null; pressBtn = null; dropHover = false; shelfOnly = false; scrubbing = false;
                if (outsideOn) { outsideOn = false; OutsideClick.Remove(this); }
            }
            bodyHover = false;
            viewSince = Stopwatch.GetTimestamp();
            PrewarmSprites(v);   // NotchArt.cs
            if (v == View.PeekDone) HoldFrames(0.25f);
            if (v == View.PeekTrack || v == View.PeekDone || v == View.PeekLevel || v == View.PeekCharge) nextSpec = PeekSpring;
            if (v != View.PeekTrack && v != View.PeekDone) peekTimer.Stop();
            UpdateBars();
            UpdateSecondTick();
            // durasi & kurva: membesar dan Lebar<->Kompak = pegas teredam (sedikit memantul), lainnya ease-out-cubic
            bool growing = Rank(v) > Rank(old);
            float d = v == View.Hidden ? 200 : v == View.Expanded ? 280 : v == View.PeekTrack || v == View.PeekDone ? 260 : old == View.Hidden ? 240 : 220;
            Animate(d, (growing && v != View.Hidden) || (old == View.Expanded && v == View.Compact), true);
        }

        static int Rank(View v) { return v == View.Hidden ? 0 : v == View.Compact ? 1 : v == View.Expanded ? 3 : 2; }

        void Retarget()
        {
            if (view == View.Hidden) { if (curH < 0.5f) return; }
            float w, h, r; TargetSize(out w, out h, out r);
            if (Math.Abs(w - toW) < 0.5f && Math.Abs(h - toH) < 0.5f && Math.Abs(r - toR) < 0.5f) { Redraw(); return; }
            Animate(180, false, false);
        }

        // ---------- ukuran tiap keadaan ----------

        void TargetSize(out float w, out float h, out float r) { VisTargetSize(out w, out h, out r); }   // NotchViews.cs

        string measuredTitle; float measuredW, measuredS;
        float MeasureTitle()
        {
            if (media == null || fTitleSm == null) return 100;
            if (media.Title == measuredTitle && measuredS == S) return measuredW;
            measuredTitle = media.Title; measuredS = S;
            measuredW = MeasureTitleCore();
            return measuredW;
        }

        float MeasureTitleCore()
        {
            using (Bitmap b = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(b))
            using (StringFormat sf = new StringFormat(StringFormatFlags.NoWrap))
            {
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                return Math.Min(150, (float)Math.Ceiling(g.MeasureString(media.Title, fTitleSm, new SizeF(10000, 100), sf).Width / S) + 1);
            }
        }

        // ---------- animasi: pegas + frame selaras vblank, lihat NotchMotion.cs ----------

        static float EaseOutCubic(float t) { float u = 1 - t; return 1 - u * u * u; }

        // ---------- tata letak jendela ----------

        public override void Relayout()
        {
            EndNoteEdit();   // posisi/DPI berubah: kotak catatan tidak lagi pas
            Rectangle scr = TargetBounds();
            UpdateDpi();
            float ms = MonitorScale(scr);   // pindah monitor: pakai DPI monitor tujuan sejak awal (bukan monitor lama)
            if (ms > 0) S = ms;
            if (fTitle == null || fontS != S)
            {
                DisposeFonts();
                fontS = S;
                fTitle = new Font("Segoe UI Semibold", 14f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fTitleSm = new Font("Segoe UI Semibold", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fSub = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fCaption = new Font("Segoe UI", 11f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fChip = new Font("Segoe UI Semibold", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fNum = new Font("Segoe UI Semibold", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fNumBig = new Font(NumFamily(), 28f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fGlyph = new Font(Glyphs.Family, 20f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fGlyphBig = new Font(Glyphs.Family, 26f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fGlyphSm = new Font(Glyphs.Family, 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                fGlyphMd = new Font(Glyphs.Family, 16f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                ClearArtCache();
            }
            int w = (int)Math.Ceiling((MaxW + Shoulder * 2 + Margin * 2) * S), h = WinHeightFor(Math.Max(toH * 1.03f, curH));
            WinRect = new Rectangle(scr.Left + (scr.Width - w) / 2, scr.Top, w, h);
            PaintNow(false);   // langsung (bukan ditunda ke frame): kanvas sudah benar sebelum MoveTo menampilkan jendela
        }

        // Tinggi jendela (piksel) untuk isi setinggi hDip. Jendela hanya membesar selama rak/privasi tampil.
        int WinHeightFor(float hDip) { return (int)Math.Ceiling((Math.Max(MaxH, hDip) + Margin) * S); }

        static string NumFamily()
        {
            try { using (FontFamily f = new FontFamily("Segoe UI Variable Display Semibold")) return f.Name; } catch { }
            return "Segoe UI Semibold";
        }

        RectangleF Body()
        {
            float w = curW * S, h = curH * S;
            return new RectangleF((WinRect.Width - w) / 2f, 0, w, h);
        }

        bool CursorInBody(float marginDip)
        {
            if (!IsHandleCreated || view == View.Hidden) return false;
            RectangleF b = Body();
            b.Inflate(marginDip * S, marginDip * S);
            return b.Contains(PointToClient(Cursor.Position));
        }

        // ---------- interaksi ----------

        bool ClickMode { get { return Settings.NotchOpen == "click"; } }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (view == View.Hidden)
            {   // hanya garis 1 px di tepi atas (lihat StripWanted)
                if (!InEdgeStrip(e.Location)) return;
                UpdateStripBlock(Native.GetForegroundWindow());   // jendela aktif bisa di-maximize tanpa ganti fokus
                if (InEdgeStrip(e.Location) && !edgeDwell.Enabled) edgeDwell.Start();
                return;
            }
            // Item rak diseret keluar notch: serahkan ke Windows (seret-lepas ke Explorer/aplikasi lain).
            if (dragArmed && pressBtn != null && (Control.MouseButtons & MouseButtons.Left) != 0)
            {
                Size ds = SystemInformation.DragSize;
                if (Math.Abs(e.X - pressAt.X) > ds.Width || Math.Abs(e.Y - pressAt.Y) > ds.Height) { DragOutShelf(pressBtn); return; }
            }
            if (scrubbing)
            {   // tombol kiri sudah lepas tanpa MouseUp sampai ke sini (mis. tangkapan hilang): akhiri, jangan menggantung
                if ((Control.MouseButtons & MouseButtons.Left) == 0) CancelScrub(); else MoveScrub(e.Location);
                return;
            }
            // Mode klik: diam di atas notch tidak melebarkan, hanya sorotan halus.
            if ((view == View.Compact || view == View.PeekTrack) && !ClickMode) { if (!dwell.Enabled) dwell.Start(); }
            bool bh = view != View.Expanded && CursorInBody(0);
            string b = BtnAt(e.Location);
            bool grow = bh != bodyHover && view == View.Compact;
            if (b == "seek" && Math.Abs(e.X - hoverX) >= 1) { hoverX = e.X; if (b == hoverBtn) Redraw(); }
            if (b != hoverBtn || bh != bodyHover) { hoverBtn = b; bodyHover = bh; if (grow) HoverRetarget(); else Redraw(); }
        }

        void CheckLeave()
        {
            if (view != View.Expanded) { leavePoll.Stop(); return; }
            if (CursorInBody(8) || Control.MouseButtons != MouseButtons.None || MenuOpen || dropHover || dragOut || NoteHoldsOpen) { leaveSince = DateTime.MinValue; return; }
            if (hoverBtn != null) { hoverBtn = null; Redraw(); }
            if (leaveSince == DateTime.MinValue) leaveSince = DateTime.Now;
            if ((DateTime.Now - leaveSince).TotalMilliseconds >= (ClickMode ? 1000 : 350)) { leaveSince = DateTime.MinValue; quickPanel = false; Settle(); }
        }

        // Titik layar p masih di notch (untuk "klik di luar menutup"). Menu milik notch dihitung di dalam.
        bool InsideNotch(Point p)
        {
            if (MenuOpen || dragOut) return true;
            if (!IsHandleCreated) return false;
            RectangleF b = Body();
            b.Offset(WinRect.X, WinRect.Y);
            b.Inflate(2 * S, 2 * S);
            return b.Contains(p);
        }

        void CloseFromOutside()
        {
            outsideOn = false;
            if (view == View.Expanded) { quickPanel = false; Settle(); }
        }
        DateTime leaveSince = DateTime.MinValue;

        void OnUp(object sender, MouseEventArgs e)
        {
            if (scrubbing)
            {   // hanya lepas tombol kiri yang mengakhiri geser; tombol lain diabaikan selama menggeser
                if (e.Button != MouseButtons.Left) return;
                EndScrub(e.Location); pressBtn = null; dragArmed = false; Redraw(); return;
            }
            string id = BtnAt(e.Location);
            string was = pressBtn; pressBtn = null; dragArmed = false;
            if (was != null) StartFx();   // skala tombol kembali ke 1
            // Notch tersembunyi: garis tepi atas hanya membuka panel cepat lewat diam 0,3 dtk (edgeDwell), bukan klik,
            // supaya klik "lempar ke atas" (mis. ke tab browser) tidak membuka panel.
            if (view == View.Hidden) return;
            if (!Body().Contains(e.Location)) return;   // klik di pita bayangan (di luar badan) diabaikan
            if (e.Button == MouseButtons.Right)
            {
                if (id != null && id.StartsWith("sh:")) ShowShelfMenu(id, e.Location); else ShowNotchMenu(e.Location);
                return;
            }
            if (e.Button == MouseButtons.Middle) { if (media != null) Media.PlayPause(); return; }
            if (e.Button != MouseButtons.Left) return;
            if (view != View.Expanded)
            {
                if (view == View.PeekDone && id != null && id == was) { DoButton(id); return; }
                if (id != null && id == was) CompactTarget(id);   // sampul -> Musik, cincin -> Fokus, chip -> Rak
                dwell.Stop(); Expand(); return;    // klik notch kecil = buka langsung (mode hover maupun klik)
            }
            if (id == "seek" && was == "seek") { SeekAt(e.Location); Redraw(); return; }
            if (id != null && id == was) DoButton(id);
            Redraw();
        }

        void DoButton(string id)
        {
            switch (id)
            {
                case "prev": Media.Previous(); break;
                case "next": Media.Next(); break;
                case "play": Media.PlayPause(); break;
                case "open": case "art": Media.OpenPlayer(); break;
                case "fpause": ToggleFocusPause(); break;
                case "fstop": StopFocus(); break;
                case "break": peekTimer.Stop(); StartFocus(5); Settle(); break;
                case "dismiss": peekTimer.Stop(); Settle(); break;
                case "shclear": Shelf.Clear(); break;
                default:
                    if (HomeButton(id)) break;   // tombol panel lengkap (tab, kalender, catatan, pintasan)
                    if (id.StartsWith("sh:")) { Shelf.Item it = ShelfItemOf(id); if (it != null) OpenShelf(it.Path); break; }
                    if (id.StartsWith("f:")) { StartFocus(int.Parse(id.Substring(2))); if (view != View.Expanded) Settle(); }
                    break;
            }
        }

        void ShowNotchMenu(Point at)
        {
            ContextMenu cm = new ContextMenu();
            List<string[]> sources = Media.Sessions();
            if (sources.Count > 1)
            {   // lebih dari satu pemutar: pengguna boleh memilih mana yang ditampilkan
                MenuItem sub = new MenuItem("Sumber lagu");
                string pin = Media.PinnedSource, shown = media != null ? media.SourceId : null;
                MenuItem auto = new MenuItem("Otomatis", delegate { Media.UnpinSource(); });
                auto.Checked = pin == null;
                sub.MenuItems.Add(auto);
                sub.MenuItems.Add("-");
                foreach (string[] src in sources)
                {
                    string id = src[0], title = src[2];
                    if (title.Length > 40) title = title.Substring(0, 39).TrimEnd() + "\u2026";
                    string label = (title.Length > 0 ? src[1] + " \u00B7 " + title : src[1]).Replace("&", "&&");
                    MenuItem mi = new MenuItem(label, delegate
                    {   // sesi pilihan pengguna boleh tampil walau sedang dijeda
                        lastPlayingSource = id; pausedSince = DateTime.MinValue; pausedExpired = false;
                        Media.PinSource(id);
                    });
                    mi.Checked = id == shown;
                    sub.MenuItems.Add(mi);
                }
                cm.MenuItems.Add(sub);
                cm.MenuItems.Add("-");
            }
            cm.MenuItems.Add("Sembunyikan notch selama 1 jam", delegate
            {
                hiddenUntil = DateTime.Now.AddHours(1); Settle();
                unhide.Stop(); unhide.Interval = 3600 * 1000 + 500; unhide.Start();
            });
            if (FocusRunning) cm.MenuItems.Add("Hentikan timer fokus", delegate { StopFocus(); });
            if (Settings.NotchShelf && Shelf.Count > 0) cm.MenuItems.Add("Kosongkan rak", delegate { Shelf.Clear(); });
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Pengaturan notch…", delegate { Program.OpenSettings("notch"); });
            ShowMenu(cm, at);
        }

        string BtnAt(Point p)
        {
            if ((animating && fadeContent && curA < 1f) || curA < 0.9f) return null;
            foreach (Btn b in btns) if (b.Enabled && b.R.Contains(p)) return b.Id;
            return null;
        }

        // ---------- gambar ----------

        protected override void Render(Graphics g) { RenderVisual(g); }   // NotchViews.cs

        // Isi view sekarang (juga dipakai untuk isi lama yang memudar keluar).
        void DrawContent(Graphics g, RectangleF b)
        {
            switch (view)
            {
                case View.Compact: DrawCompact(g, b); break;
                case View.PeekTrack: DrawPeekTrack(g, b); break;
                case View.PeekDone: DrawPeekDone(g, b); break;
                case View.PeekLevel: DrawPeekLevel(g, b); break;
                case View.PeekCharge: DrawPeekCharge(g, b); break;
                case View.Expanded: DrawExpanded(g, b); break;
            }
        }

        static GraphicsPath NotchPath(RectangleF b, float r, float s)
        {
            GraphicsPath p = new GraphicsPath();
            float x0 = b.X, w = b.Width, h = b.Height;
            r = Math.Max(0.5f, r);
            if (s > 0.5f) p.AddArc(x0 - 2 * s, 0, 2 * s, 2 * s, 270, 90);           // bahu kiri (cekung)
            else p.AddLine(x0, 0, x0, 0.01f);
            p.AddArc(x0, h - 2 * r, 2 * r, 2 * r, 180, -90);                         // sudut kiri bawah
            p.AddArc(x0 + w - 2 * r, h - 2 * r, 2 * r, 2 * r, 90, -90);              // sudut kanan bawah
            if (s > 0.5f) p.AddArc(x0 + w, 0, 2 * s, 2 * s, 180, 90);                // bahu kanan (cekung)
            p.CloseFigure();
            return p;
        }

        // Warna di atas hitam (tetap sama di tema gelap/terang)
        Color C(int a, int r, int gr, int bl) { return Color.FromArgb((int)(a * curA), r, gr, bl); }
        Color Primary { get { return C(240, 255, 255, 255); } }
        Color Secondary { get { return C(158, 255, 255, 255); } }
        Color Tertiary { get { return C(102, 255, 255, 255); } }
        Color AccentA { get { return Color.FromArgb((int)(accent.A * curA), accent.R, accent.G, accent.B); } }

        void Text(Graphics g, string s, Font f, Color c, RectangleF r, bool right)
        {
            g.DrawString(s ?? "", f, Br(c), r, right ? sfRight : sfLeft);
        }

        // Dibuat sekali: dipakai belasan kali per frame saat animasi.
        static readonly StringFormat sfLeft = MakeSf(StringAlignment.Near, true), sfRight = MakeSf(StringAlignment.Far, true),
                                     sfCenter = MakeSf(StringAlignment.Center, false), sfCenterLine = MakeSf(StringAlignment.Center, true);
        static StringFormat MakeSf(StringAlignment a, bool line)
        {
            StringFormat sf = line ? new StringFormat(StringFormatFlags.NoWrap) : new StringFormat();
            sf.Alignment = a; sf.LineAlignment = StringAlignment.Center;
            if (line) sf.Trimming = StringTrimming.EllipsisCharacter;
            return sf;
        }

        void Glyph(Graphics g, string glyph, Font f, Color c, RectangleF r)
        {
            if (c.A == 0) return;
            if (GlyphPainter != null) { GlyphPainter(g, glyph, r, c); return; }
            g.DrawString(glyph, f, Br(c), r, sfCenter);
        }

        void AddBtn(string id, RectangleF r, bool enabled) { Btn b = new Btn(); b.Id = id; b.R = r; b.Enabled = enabled; btns.Add(b); }

        string ArtistLine(bool withApp)
        {
            if (media == null) return "";
            string a = media.Artist ?? "";
            if (withApp && !string.IsNullOrEmpty(media.App)) a = a.Length > 0 ? a + "  ·  " + media.App : media.App;
            return a;
        }

        string FocusText()
        {
            TimeSpan l = FocusLeft;
            if (l.TotalHours >= 1) return ((int)l.TotalHours) + ":" + l.Minutes.ToString("00") + ":" + l.Seconds.ToString("00");
            return ((int)l.TotalMinutes).ToString("00") + ":" + l.Seconds.ToString("00");
        }

        static string Fmt(TimeSpan t)
        {
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            return t.TotalHours >= 1 ? ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00")
                                     : ((int)t.TotalMinutes) + ":" + t.Seconds.ToString("00");
        }

        // ---------- sampul album: diperkecil & dibulatkan sekali per lagu per ukuran ----------

        void SetArt(Bitmap src)
        {
            ClearArtCache();
            artSource = src;
            BuildArtAssets(src);   // NotchArt.cs: salinan sampul, glow/wash, warna aksen (pudar silang)
            if (src != null && artBig != null) PrewarmSprites(view);   // sprite glow/wash dibuat sekarang, bukan di tengah frame
        }

        void ClearArtCache()
        {
            foreach (Bitmap b in artCache.Values) b.Dispose();
            artCache.Clear();
        }

        static Bitmap Scaled(Bitmap src, int px)
        {
            Bitmap b = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // potong tengah supaya sampul tidak gepeng
                float s = Math.Min(src.Width, src.Height);
                g.DrawImage(src, new RectangleF(0, 0, px, px), new RectangleF((src.Width - s) / 2f, (src.Height - s) / 2f, s, s), GraphicsUnit.Pixel);
            }
            return b;
        }

        static Color FromHsl(float h, float s, float l)
        {
            float c = (1 - Math.Abs(2 * l - 1)) * s, x = c * (1 - Math.Abs((h / 60f) % 2 - 1)), m = l - c / 2;
            float r = 0, g = 0, b = 0;
            if (h < 60) { r = c; g = x; } else if (h < 120) { r = x; g = c; } else if (h < 180) { g = c; b = x; }
            else if (h < 240) { g = x; b = c; } else if (h < 300) { r = x; b = c; } else { r = c; b = x; }
            return Color.FromArgb(255, (int)((r + m) * 255), (int)((g + m) * 255), (int)((b + m) * 255));
        }

        // ---------- OSD volume & kecerahan ----------
        // Volume: callback Core Audio. Kecerahan: notifikasi daya Windows ke jendela ini. Keduanya berbasis event
        // (nol CPU saat diam) dan hanya terpasang bila Pengaturan > Notch > OSD menyala.
        // Flyout bawaan Windows tetap muncul; menyembunyikannya butuh injeksi, jadi tidak dilakukan.

        static readonly Guid BrightGuid = new Guid("8ffee2c6-2d01-46be-adb9-398addc5b4ff");   // GUID_VIDEO_CURRENT_MONITOR_BRIGHTNESS
        Audio.Watch volWatch;
        IntPtr brightReg;
        bool brightKnown;
        int lastBright = -1;
        int levelKind;            // 0 = volume, 1 = kecerahan
        int levelValue;           // 0..100
        bool levelMuted;

        // Dipanggil saat notch dibuat dan saat Pengaturan disimpan.
        public void ApplySettings()
        {
            if (!IsHandleCreated) return;
            bool want = Settings.NotchOsd;
            if (want && volWatch == null) volWatch = new Audio.Watch(this, delegate (int pct, bool muted) { ShowLevel(0, pct, muted); });
            else if (!want && volWatch != null) { volWatch.Dispose(); volWatch = null; }
            if (want && brightReg == IntPtr.Zero)
            {
                brightKnown = false;   // Windows langsung mengirim nilai saat ini begitu didaftarkan: itu bukan perubahan
                Guid g = BrightGuid;
                brightReg = Native.RegisterPowerSettingNotification(Handle, ref g, 0 /* DEVICE_NOTIFY_WINDOW_HANDLE */);
            }
            else if (!want) UnregisterBrightness();
            if (!want && view == View.PeekLevel) Settle();

            // Penanda mikrofon/kamera: pemantau registry hanya hidup bila fitur menyala.
            if (Settings.NotchPrivacy && privacy == null)
            {
                try { privacy = new Privacy(this, OnPrivacy); } catch (Exception e) { Program.Log(e); privacy = null; }
            }
            else if (!Settings.NotchPrivacy && privacy != null) { privacy.Dispose(); privacy = null; }

            // Intip baterai: hanya di perangkat yang punya baterai.
            bool wantCharge = Settings.NotchCharge && HasBattery();
            bool wantAcDc = HasBattery() && (Settings.NotchCharge || Settings.NotchBars);   // juga untuk gelombang (OnAC)
            if (wantAcDc && acdcReg == IntPtr.Zero)
            {
                acdcKnown = false;   // nilai pertama setelah didaftarkan = keadaan sekarang, bukan colok/cabut
                Guid g = AcDcGuid;
                acdcReg = Native.RegisterPowerSettingNotification(Handle, ref g, 0);
            }
            else if (!wantAcDc) UnregisterAcDc();
            ApplyBatteryWatch(wantCharge);   // NotchBattery.cs: baterai lemah 20% / 10%
            if (!wantCharge && view == View.PeekCharge) Settle();

            // Rak: daftar dibaca saat pertama dipakai; notch menerima seret-lepas file hanya bila rak menyala.
            HomeSettingsChanged();
            if (Settings.NotchShelf) Shelf.EnsureLoaded();
            if (AllowDrop != Settings.NotchShelf) { try { AllowDrop = Settings.NotchShelf; } catch (Exception e) { Program.Log(e); } }
            if (!ClickMode && outsideOn) { outsideOn = false; OutsideClick.Remove(this); }

            if (view == View.Hidden || view == View.Compact) Settle(); else Retarget();
            if (view == View.Hidden) Redraw();   // garis tepi untuk seret-lepas muncul/hilang
            FollowForeground(Native.GetForegroundWindow());
        }

        void UnregisterBrightness()
        {
            if (brightReg != IntPtr.Zero) { Native.UnregisterPowerSettingNotification(brightReg); brightReg = IntPtr.Zero; }
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == FramePump.WM_FRAME) { try { OnPumpFrame(); } catch (Exception e) { Program.Log(e); } return; }
            if (m.Msg == Native.WM_POWERBROADCAST && m.WParam.ToInt64() == Native.PBT_POWERSETTINGCHANGE && m.LParam != IntPtr.Zero)
            {
                try { OnPowerSetting(m.LParam); } catch (Exception e) { Program.Log(e); }
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == Native.WM_DPICHANGED)
            {   // skala diambil Relayout dari monitor tujuan (bukan UpdateDpi milik AlphaWindow dulu): tidak ada frame
                // dengan S baru tapi kanvas lama, dan cache tidak dibangun dua kali
                if (IsHandleCreated) BeginInvoke(new MethodInvoker(Relayout));
                m.Result = IntPtr.Zero;
                return;
            }
            if (m.Msg == WM_WTSSESSION_CHANGE) { try { OnSessionChange(m.WParam.ToInt32()); } catch (Exception e) { Program.Log(e); } }
            base.WndProc(ref m);
        }

        // POWERBROADCAST_SETTING: GUID (16 byte), panjang data (4 byte), data (DWORD 0-100).
        void OnPowerSetting(IntPtr p)
        {
            byte[] g = new byte[16];
            System.Runtime.InteropServices.Marshal.Copy(p, g, 0, 16);
            if (System.Runtime.InteropServices.Marshal.ReadInt32(p, 16) < 4) return;
            Guid id = new Guid(g);
            if (id == AcDcGuid) { OnAcDc(System.Runtime.InteropServices.Marshal.ReadInt32(p, 20)); return; }
            if (id == BatPctGuid) { OnBatteryPct(System.Runtime.InteropServices.Marshal.ReadInt32(p, 20)); return; }
            if (id == DisplayGuid) { OnDisplayState(System.Runtime.InteropServices.Marshal.ReadInt32(p, 20)); return; }
            if (id != BrightGuid) return;
            int v = Math.Max(0, Math.Min(100, System.Runtime.InteropServices.Marshal.ReadInt32(p, 20)));
            bool first = !brightKnown;
            int old = lastBright;
            brightKnown = true; lastBright = v;
            if (first || v == old) return;
            if (unchecked(Environment.TickCount - Brightness.LastOwnSet) < 1500) return;   // slider Pusat Kontrol wiios sendiri
            ShowLevel(1, v, false);
        }

        void ShowLevel(int kind, int value, bool muted) { ShowLevel(kind, value, muted, false); }

        // own = perubahan dari scroll di notch sendiri: selalu ditampilkan walau OSD dimatikan.
        void ShowLevel(int kind, int value, bool muted, bool own)
        {
            if ((!Settings.NotchOsd && !own) || !IsHandleCreated || fsHidden || UserHidden()) return;
            if (view == View.Expanded || view == View.PeekDone) return;   // lebar: abaikan; timer selesai: jangan ditimpa
            levelKind = kind; levelValue = value; levelMuted = muted;
            levelAt = Stopwatch.GetTimestamp(); HoldFrames(0.36f);
            if (view == View.PeekLevel) { peekTimer.Stop(); peekTimer.Start(); Redraw(); return; }   // terus berubah: perbarui di tempat
            ShowPeek(View.PeekLevel, 1200);
        }

        // ---------- tata letak notch lebar: isi utama + baris privasi + rak ----------

        // 0 = hanya rak (dibuka dengan seret file), 1 = panel cepat, 2 = lagu, 3 = timer
        int MainKind()
        {
            bool title = media != null && media.Title.Length > 0;
            if (shelfOnly && !title && !FocusRunning) return 0;
            if (Settings.NotchHome) return 4;   // panel lengkap dengan tab
            if (quickPanel || (!title && !FocusRunning)) return 1;
            return title ? 2 : 3;
        }

        void MainSize(out float w, out float h)
        {
            switch (MainKind())
            {
                case 0: w = 420; h = 0; return;
                case 4: w = 440; h = HomeH(); return;
                case 2: w = 440; h = 14 + MusicBottom() + 14; return;
                default: w = 440; h = 14 + 76 + 14; return;
            }
        }

        const int ShelfPerRow = 7;
        bool PrivacyOn { get { return privacy != null && (privacy.Mic || privacy.Cam); } }
        bool ShelfShown { get { return Settings.NotchShelf && (Shelf.Count > 0 || dropHover || shelfOnly); } }
        bool ShelfChip { get { return Settings.NotchShelf && (Shelf.Count > 0 || Shelf.DownloadText != null); } }
        float PrivRowH() { return PrivacyOn ? 36 : 0; }
        float ShelfH()
        {
            if (!ShelfShown || MainKind() == 4) return 0;   // panel lengkap: rak jadi tab sendiri
            return 12 + ShelfBlockH() + 12;
        }

        // Lebar (DIP) chip rak + titik privasi di sisi kanan notch kompak. 0 = tidak ada.
        float ExtrasW()
        {
            float c = ExtrasContentW();   // NotchViews.cs
            return c <= 0 ? 0 : c + 12;
        }

        // ---------- garis tepi (notch tersembunyi) ----------

        bool StripWanted() { return view == View.Hidden && Settings.NotchShelf && !UserHidden() && !fsHidden && !stripBlocked; }

        // Jendela maximize/layar penuh menutupi tepi atas tengah (mis. tab browser): garis tidak dipasang, klik tembus ke sana.
        bool stripBlocked;
        void UpdateStripBlock(IntPtr fg)
        {
            bool blk = false;
            if (fg != IntPtr.Zero && fg != Handle)
            {
                Rectangle scr = TargetBounds();
                Native.RECT r;
                int x = scr.Left + scr.Width / 2;
                if (Native.GetWindowRect(fg, out r) && r.Left <= x && r.Right > x && r.Top <= scr.Top && r.Bottom > scr.Top)
                    blk = Native.IsZoomed(fg) || IsFullscreenOn(fg, scr);
            }
            if (blk == stripBlocked) return;
            stripBlocked = blk;
            if (blk) edgeDwell.Stop();
            if (view == View.Hidden) Redraw();
        }
        RectangleF StripRect() { float w = 220 * S; return new RectangleF((WinRect.Width - w) / 2f, 0, w, 1); }
        bool InEdgeStrip(Point p) { return StripWanted() && p.Y <= 1 && Math.Abs(p.X - WinRect.Width / 2f) <= 110 * S; }

        // ---------- tombol: skala 0,94 saat ditekan (100 ms) ----------

        void StartFx() { fxLast = Environment.TickCount; if (!fxTick.Enabled) fxTick.Start(); }

        void FxStep()
        {
            float dt = Math.Max(1, Math.Min(50, fxTick.DtMs));   // waktu nyata antar frame (vblank)
            bool busy = false;
            float target = pressBtn != null ? 1f : 0f;
            if (pressK != target)
            {
                pressK = target > pressK ? Math.Min(1f, pressK + dt / 100f) : Math.Max(0f, pressK - dt / 100f);
                busy = true;
            }
            if (view == View.PeekCharge && chargePlugged && chargeAnim.ElapsedMilliseconds < 900) busy = true;
            if (HomeFxBusy()) busy = true;   // tab berganti: isi memudar silang
            if (!busy) fxTick.Stop();
            if (!animating) Redraw();   // saat bentuk beranimasi, Step sudah menggambar
        }

        GraphicsState Press(Graphics g, string id, RectangleF r)
        {
            float k = PressScale(id);   // pegas (NotchArt.cs)
            if (Math.Abs(1f - k) < 0.0005f) return null;
            GraphicsState st = g.Save();
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            g.TranslateTransform(cx, cy); g.ScaleTransform(k, k); g.TranslateTransform(-cx, -cy);
            return st;
        }

        static void Unpress(Graphics g, GraphicsState st) { if (st != null) g.Restore(st); }

        // ---------- gestur: scroll = volume, klik progress = lompat ----------

        void OnWheel(object sender, MouseEventArgs e)
        {
            if (view == View.Hidden || fsHidden) return;
            if (WheelSpecial(e)) return;   // NotchInput.cs: tab (di atas baris tab), Shift = geser lagu
            wheelAcc += e.Delta;                // touchpad presisi mengirim delta kecil: dikumpulkan dulu
            int steps = wheelAcc / 120;
            if (steps == 0) return;
            wheelAcc -= steps * 120;
            volIdle.Stop(); volIdle.Start();
            try
            {
                if (wheelAudio == null) wheelAudio = new Audio();
                if (!wheelAudio.Available) return;
                float lv = (float)Math.Round(wheelAudio.Level * 50f) / 50f + steps * 0.02f;
                lv = Math.Max(0f, Math.Min(1f, lv));
                wheelAudio.Level = lv;          // konteks OwnContext: pemantau OSD tidak ikut menampilkan (tidak ganda)
                bool muted = wheelAudio.Muted;
                if (muted && steps > 0) { wheelAudio.Muted = false; muted = false; }
                int pct = (int)Math.Round(lv * 100);
                if (view == View.Expanded)
                {
                    volFlashValue = pct; volFlashMuted = muted; volFlashUntil = DateTime.Now.AddMilliseconds(1200);
                    peekTimer.Stop(); peekTimer.Interval = 1250; peekTimer.Start();
                    Redraw();
                }
                else ShowLevel(0, pct, muted, true);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        void SeekAt(Point p)
        {
            if (media == null || !media.HasTimeline || seekTrack.Width <= 0) return;
            float f = Math.Max(0f, Math.Min(1f, (p.X - seekTrack.X) / seekTrack.Width));
            Media.Seek(TimeSpan.FromTicks((long)(media.Duration.Ticks * (double)f)));   // posisi baru datang lewat event timeline
        }

        // ---------- rak: seret masuk / keluar ----------

        static DragDropEffects DropEffect(DragDropEffects allowed)
        {
            // Hanya path yang disimpan: "tautan" paling jujur; Copy bila sumber tidak mengizinkan Link. Tidak pernah Move.
            if ((allowed & DragDropEffects.Link) != 0) return DragDropEffects.Link;
            if ((allowed & DragDropEffects.Copy) != 0) return DragDropEffects.Copy;
            return DragDropEffects.None;
        }

        void OnDragEnter(object sender, DragEventArgs e)
        {
            if (dragOut || !Settings.NotchShelf || fsHidden || UserHidden() || !e.Data.GetDataPresent(DataFormats.FileDrop))
            { e.Effect = DragDropEffects.None; return; }
            e.Effect = DropEffect(e.AllowedEffect);
            Shelf.EnsureLoaded();
            dropHover = true;
            HomeDragEnter();   // panel lengkap sudah terbuka: pindah ke tab Rak
            if (view != View.Expanded)
            {
                dwell.Stop(); edgeDwell.Stop();
                quickPanel = false;
                shelfOnly = true;   // dibuka oleh seret file: tanpa panel timer
                Go(View.Expanded);
            }
            else Retarget();
        }

        void OnDragDrop(object sender, DragEventArgs e)
        {
            dropHover = false;
            try
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files != null && files.Length > 0) Shelf.Add(files);
            }
            catch (Exception ex) { Program.Log(ex); }
            if (view == View.Expanded) Retarget();
        }

        void OnShelfChanged()
        {
            if (!IsHandleCreated || IsDisposed) return;
            if (view == View.Expanded) Retarget();
            else if (view == View.Hidden || view == View.Compact) Settle();
            else Redraw();
        }

        // Teks unduhan berubah: gambar ulang hanya bila rak sedang terlihat.
        void OnShelfProgress()
        {
            if (view != View.Hidden && !fsHidden && ScreenLive && !IsDisposed && IsHandleCreated) Redraw();
        }

        // Ikon rak diambil saat daftar berubah, bukan di tengah frame animasi (ukuran sama dengan DrawShelfBlock).
        void PrewarmShelfIcons()
        {
            if (!IsHandleCreated || IsDisposed || !Settings.NotchShelf || fsHidden) return;
            int px = S > 1.01f ? 64 : 32;
            for (int i = 0; i < Shelf.Count; i++)
            {
                Shelf.Item it = Shelf.At(i);
                if (it == null) break;
                try { IconCache.Get(it.Path, IntPtr.Zero, px); } catch { }
            }
        }

        void OnPrivacy() { OnShelfChanged(); }

        Shelf.Item ShelfItemOf(string id)
        {
            int i;
            if (id == null || !id.StartsWith("sh:") || !int.TryParse(id.Substring(3), out i)) return null;
            return Shelf.At(i);
        }

        void DragOutShelf(string id)
        {
            dragArmed = false;
            Shelf.Item it = ShelfItemOf(id);
            pressBtn = null;
            if (it == null) return;
            if (!System.IO.File.Exists(it.Path) && !System.IO.Directory.Exists(it.Path)) { Shelf.Prune(); return; }
            DataObject d = new DataObject(DataFormats.FileDrop, new string[] { it.Path });
            dragOut = true;
            dragOutId = id; RedrawNow();   // item yang diseret tampil pudar
            try { DoDragDrop(d, DragDropEffects.Copy | DragDropEffects.Move | DragDropEffects.Link); }
            catch (Exception ex) { Program.Log(ex); }
            dragOut = false; dragOutId = null;
            Shelf.Prune();   // dipindah ke tempat lain: keluar dari rak
            StartFx();
            Redraw();
        }

        void OpenShelf(string path)
        {
            if (System.IO.File.Exists(path) || System.IO.Directory.Exists(path)) Shell.Open(path);
            else Shelf.Prune();
        }

        static void RevealShelf(string path)
        {
            if (!System.IO.File.Exists(path) && !System.IO.Directory.Exists(path)) { Shelf.Prune(); return; }
            try { using (Process.Start("explorer.exe", "/select,\"" + path + "\"")) { } } catch { }
        }

        void ShowShelfMenu(string id, Point at)
        {
            Shelf.Item it = ShelfItemOf(id);
            if (it == null) return;
            string path = it.Path;
            ContextMenu cm = new ContextMenu();
            cm.MenuItems.Add("Buka", delegate { OpenShelf(path); });
            cm.MenuItems.Add("Tampilkan di Explorer", delegate { RevealShelf(path); });
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Hapus dari rak", delegate { Shelf.Remove(path); });
            ShowMenu(cm, at);
        }

        void DrawIcon(Graphics g, Bitmap bmp, RectangleF r)
        {
            if (curA >= 0.99f) { g.DrawImage(bmp, r); return; }
            using (ImageAttributes ia = new ImageAttributes())
            {
                ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = curA; ia.SetColorMatrix(cm);
                g.DrawImage(bmp, new Rectangle((int)r.X, (int)r.Y, (int)r.Width, (int)r.Height), 0, 0, bmp.Width, bmp.Height, GraphicsUnit.Pixel, ia);
            }
        }

        // ---------- intip baterai: charger dicolok / dicabut ----------
        // Notifikasi daya Windows ke jendela ini (berbasis event, nol CPU saat diam). Hanya bila ada baterai.

        static readonly Guid AcDcGuid = new Guid("5d3e9a59-e9d5-4b00-a6bd-ff34ff516548");   // GUID_ACDC_POWER_SOURCE
        IntPtr acdcReg;
        bool acdcKnown;
        int acdcLast = -1;
        bool chargePlugged;
        int chargePct = -1;
        readonly Stopwatch chargeAnim = new Stopwatch();

        static bool HasBattery()
        {
            try
            {
                BatteryChargeStatus st = SystemInformation.PowerStatus.BatteryChargeStatus;
                return st != BatteryChargeStatus.Unknown && (st & BatteryChargeStatus.NoSystemBattery) == 0;
            }
            catch { return false; }
        }

        void UnregisterAcDc()
        {
            if (acdcReg != IntPtr.Zero) { Native.UnregisterPowerSettingNotification(acdcReg); acdcReg = IntPtr.Zero; }
        }

        // 0 = listrik (AC), 1 = baterai (DC), 2 = UPS
        void OnAcDc(int v)
        {
            bool first = !acdcKnown;
            int old = acdcLast;
            acdcKnown = true; acdcLast = v;
            batPct = -2;    // OnAC() membaca ulang (cache 15 dtk)
            UpdateBars();   // kompak: gelombang terus saat listrik, hanya saat hover dengan baterai
            if (first || v == old) return;
            ShowCharge(v == 0);
        }

        // Intip teks umum (Caps Lock, Bluetooth, mode pesawat): memakai tampilan PeekCharge dengan isi sendiri.
        bool noteMode; string noteT = "", noteS = "";

        public void PeekNote(string title, string sub)
        {
            if (!IsHandleCreated || IsDisposed || fsHidden || UserHidden() || !ScreenLive || Quiet.Active) return;
            if (view == View.Expanded || view == View.PeekDone) return;
            noteMode = true; noteT = title; noteS = sub;
            if (view == View.PeekCharge) { peekTimer.Stop(); peekTimer.Start(); Redraw(); return; }
            ShowPeek(View.PeekCharge, 2200);
            StartFx();
        }

        void ShowCharge(bool plugged)
        {
            if (!Settings.NotchCharge || !IsHandleCreated || fsHidden || UserHidden()) return;
            if (view == View.Expanded || view == View.PeekDone) return;
            noteMode = false;
            chargePlugged = plugged;
            float pf = SystemInformation.PowerStatus.BatteryLifePercent;
            chargePct = pf >= 0 && pf <= 1 ? (int)Math.Round(pf * 100) : -1;
            chargeAnim.Restart();
            ShowPeek(View.PeekCharge, 1800);
            StartFx();
        }

        // ---------- keadaan interaksi baru ----------
        bool bodyHover;            // kursor di atas notch (bukan lebar): sorotan halus
        bool dropHover;            // file sedang diseret di atas notch
        bool shelfOnly;            // notch lebar dibuka oleh seret file
        bool dragOut;              // item rak sedang diseret keluar (DoDragDrop berjalan)
        bool dragArmed;            // tombol kiri ditekan di item rak: gerak cukup jauh = mulai seret
        Point pressAt;
        string pressAnimId;        // tombol yang sedang/baru dilepas (animasi skala)
        float pressK;              // 0..1
        int fxLast;
        bool outsideOn;            // terdaftar di OutsideClick (mode klik)
        RectangleF seekTrack;
        Audio wheelAudio;
        int wheelAcc;
        DateTime volFlashUntil = DateTime.MinValue;
        int volFlashValue; bool volFlashMuted;
        Privacy privacy;

        // ---------- monitor: utama, atau mengikuti jendela aktif (Pengaturan > Notch) ----------

        string screenDevice;            // null = monitor utama
        string pendingDevice; bool pendingMove;

        Rectangle TargetBounds()
        {
            if (screenDevice != null)
            {
                foreach (Screen sc in Screen.AllScreens) if (sc.DeviceName == screenDevice) return sc.Bounds;
                screenDevice = null;   // monitornya dicabut
            }
            return Screen.PrimaryScreen.Bounds;
        }

        static float MonitorScale(Rectangle r)
        {
            try
            {
                Native.POINT pt; pt.X = r.Left + r.Width / 2; pt.Y = r.Top + r.Height / 2;
                IntPtr mon = Native.MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
                uint dx, dy;
                if (mon != IntPtr.Zero && Native.GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out dx, out dy) == 0 && dx > 0) return dx / 96f;
            }
            catch { }
            return 0;
        }

        // Jendela aktif berganti (event foreground di Program). Murah: keluar cepat bila fitur mati.
        public void FollowForeground(IntPtr fg)
        {
            if (!IsHandleCreated) return;
            FollowForegroundCore(fg);
            UpdateStripBlock(fg);
        }

        void FollowForegroundCore(IntPtr fg)
        {
            string dev = null;
            if (Settings.NotchFollow)
            {
                if (fg == IntPtr.Zero || !WindowTracker.IsAppWindow(fg)) return;   // desktop, menu, panel shell: tetap di tempat
                Screen sc = Screen.FromHandle(fg);
                // Game / video layar penuh di monitor lain: notch tidak ikut ke sana (kembali ke monitor utama).
                if (!sc.Primary && !IsFullscreenOn(fg, sc.Bounds)) dev = sc.DeviceName;
            }
            else if (screenDevice == null && !pendingMove) return;
            if (view == View.Expanded) { pendingDevice = dev; pendingMove = dev != screenDevice; return; }
            pendingMove = false;
            MoveTo(dev);
        }

        static bool IsFullscreenOn(IntPtr h, Rectangle mon)
        {
            Native.RECT r;
            if (Native.IsZoomed(h) || !Native.GetWindowRect(h, out r)) return false;
            return r.Left <= mon.Left && r.Top <= mon.Top && r.Right >= mon.Right && r.Bottom >= mon.Bottom;
        }

        // Sembunyikan, pindah, tampilkan lagi: tidak ada bingkai setengah jalan atau skala DPI yang salah.
        void MoveTo(string dev)
        {
            if (dev == screenDevice) return;
            screenDevice = dev;
            bool shown = !fsHidden && Visible;
            if (shown) Native.ShowWindow(Handle, Native.SW_HIDE);
            Relayout();
            if (shown) { Native.ShowWindow(Handle, Native.SW_SHOWNA); KeepAboveBar(); }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            UnregisterBrightness();
            UnregisterAcDc();
            UnregisterBattery();
            UnregisterIdleWatch();
            pump.Stop();
            base.OnHandleDestroyed(e);
        }

        // ---------- lain-lain ----------

        public void HideForFullscreen(bool hide)
        {
            if (!IsHandleCreated) return;
            bool was = fsHidden;
            fsHidden = hide;
            if (hide) { barsTick.Stop(); fxTick.Stop(); edgeDwell.Stop(); EndNoteEdit(); MotionSnap(); }
            else if (was)
            {   // kanvas bisa berisi frame lama (gerak dihentikan di tengah jalan): gambar keadaan sekarang sebelum tampil
                MotionSnap();
                PaintNow(false);
                UpdateBars();          // gelombang dihentikan saat disembunyikan
                ResumePumpIfNeeded();  // pegas kecil / jam lain yang masih menyala
            }
            Native.ShowWindow(Handle, hide ? Native.SW_HIDE : Native.SW_SHOWNA);
            if (!hide) KeepAboveBar();
            UpdateSecondTick();   // stopwatch/progres lagu: berhenti selama layar penuh, jalan lagi setelahnya
            if (!hide) ShowPendingDone();   // timer fokus selesai selama layar penuh: beri tahu sekarang
        }

        // Mode senyap / Penghemat baterai berubah: hentikan gelombang yang tidak lagi diizinkan.
        public void ApplyQuiet()
        {
            if (!IsHandleCreated || IsDisposed) return;
            if (!BarsWanted()) barsTick.Stop();
            UpdateBars();
            if (view != View.Hidden && !fsHidden && ScreenLive) Redraw();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        public void KeepAboveBar() { if (IsHandleCreated) SetWindowPos(Handle, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010); }

        void DisposeFonts()
        {
            Font[] fs = { fTitle, fTitleSm, fSub, fCaption, fNum, fNumBig, fGlyph, fGlyphBig, fGlyphSm, fGlyphMd, fChip };
            foreach (Font f in fs) if (f != null) f.Dispose();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Media.Changed -= OnMedia;
                Media.TrackChanged -= OnTrack;
                Shelf.Changed -= OnShelfChanged;
                Shelf.ProgressChanged -= OnShelfProgress;
                Shelf.Changed -= PrewarmShelfIcons;
                if (volWatch != null) { volWatch.Dispose(); volWatch = null; }
                if (privacy != null) { privacy.Dispose(); privacy = null; }
                if (wheelAudio != null) { wheelAudio.Dispose(); wheelAudio = null; }
                if (outsideOn) { outsideOn = false; OutsideClick.Remove(this); }
                HomeDispose();
                Timer[] ts = { dwell, leavePoll, peekTimer, secondTick, pausedHide, emptyGrace, unhide, edgeDwell, volIdle, artWait };
                foreach (Timer t in ts) t.Dispose();
                MotionDispose();
                DisposeFonts();
                ClearArtCache();
                DisposeArt();
            }
            base.Dispose(disposing);
        }
    }
}
