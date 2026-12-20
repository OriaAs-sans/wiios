using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;

namespace Wiios
{
    // ======================================================================================================
    //  Mesin gerak notch (engine animasi). Ringkasan API untuk kode gambar / desain:
    //
    //  Bentuk (DIP, dibaca di Render):
    //    curW, curH, curR      ukuran & radius notch saat ini (hasil pegas, bisa sedikit melewati target)
    //    toW, toH, toR         target (dari TargetSize untuk view sekarang)
    //    animating             true selama pegas bentuk belum diam
    //  Isi:
    //    curA                  opasitas isi view sekarang (0..1). Naik setelah MorphProgress >= ContentInAt.
    //    MorphProgress         0..1: seberapa jauh bentuk sudah menuju target sejak perpindahan view terakhir
    //    outView / outA        isi view sebelumnya yang sedang memudar keluar (ContentOutSec); digambar otomatis
    //                          oleh DrawOutgoing (memanggil DrawContent dengan view & curA ditukar sementara)
    //    fadeContent           isi baru sedang muncul (tombol belum bisa diklik, lihat BtnAt)
    //  Memulai gerak:
    //    Animate(ms, back, fade)   (nama lama) pilih pegas otomatis: fade=true & membesar -> ExpandSpring,
    //                          fade=true & mengecil -> CollapseSpring, fade=false (ukuran berubah) -> SizeSpring.
    //                          ms/back diabaikan. Kecepatan saat ini dipertahankan (bisa dibalik di tengah jalan).
    //    Go(view), Retarget()  tetap seperti dulu, memanggil Animate.
    //  Frame:
    //    Semua frame berasal dari FramePump: thread latar yang menunggu vblank (DwmFlush) lalu mem-Post SATU pesan
    //    WM_FRAME ke notch (tidak menumpuk). Di thread UI: OnPumpFrame -> pegas maju sesuai waktu nyata ->
    //    FrameClock yang jatuh tempo berdetak -> paling banyak SATU render. Pump hanya hidup selama ada yang
    //    bergerak; saat diam thread parkir di event (0 bangun, 0 CPU).
    //    FrameClock (pengganti Timer: Start/Stop/Enabled/Interval/Tick/Dt) untuk animasi terus-menerus:
    //      Interval 0 = tiap vblank (fxTick), >0 = dibatasi (barsTick, BarsFps). Buat yang baru lewat NewClock().
    //    Redraw()              di dalam frame / saat pump hidup: ditunda ke frame berikutnya (digabung).
    //    RedrawNow()           gambar sekarang juga (mis. sebelum menampilkan kotak ketik).
    //    RedrawBars()          hanya bagian visualizer (pembaruan sebagian, lihat NotchPaint.cs).
    //  Parameter pegas (response = periode ayun tanpa redaman, detik; damping 1 = tanpa pantul):
    //    ExpandSpring (0,42 dtk, 0,78) · CollapseSpring (0,34 dtk, 1,0) · SizeSpring (0,32 dtk, 0,9)
    //  Berhenti total saat disembunyikan (layar penuh), handle hilang, atau Dispose.
    // ======================================================================================================

    internal struct SpringSpec
    {
        public readonly float Response, Damping;
        public SpringSpec(float response, float damping) { Response = response; Damping = damping; }
    }

    // Osilator teredam, diselesaikan secara analitik: tepat untuk dt berapa pun (tidak tergantung frame rate,
    // tidak perlu sub-langkah). Target boleh diganti kapan saja; kecepatan dipertahankan.
    internal sealed class SpringValue
    {
        public float Value, Velocity, Target;
        public SpringSpec Spec = new SpringSpec(0.35f, 1f);

        public void Snap(float v) { Value = Target = v; Velocity = 0; }

        public bool Settled(float eps, float vEps) { return Math.Abs(Value - Target) < eps && Math.Abs(Velocity) < vEps; }

        public void Step(double dt)
        {
            if (dt <= 0) return;
            double w0 = 2 * Math.PI / Math.Max(0.02, Spec.Response), z = Math.Max(0.05, Spec.Damping);
            double d0 = Value - Target, v0 = Velocity, d, v;
            if (Math.Abs(z - 1) < 1e-3)
            {   // teredam kritis
                double e = Math.Exp(-w0 * dt), c = v0 + w0 * d0;
                d = (d0 + c * dt) * e;
                v = (v0 - w0 * c * dt) * e;
            }
            else if (z < 1)
            {   // kurang teredam: sedikit melewati target
                double a = z * w0, wd = w0 * Math.Sqrt(1 - z * z), e = Math.Exp(-a * dt);
                double cos = Math.Cos(wd * dt), sin = Math.Sin(wd * dt);
                d = e * (d0 * cos + (v0 + a * d0) / wd * sin);
                v = e * (v0 * cos - (a * v0 + w0 * w0 * d0) / wd * sin);
            }
            else
            {   // terlalu teredam
                double s = Math.Sqrt(z * z - 1), r1 = -w0 * (z - s), r2 = -w0 * (z + s);
                double c1 = (v0 - r2 * d0) / (r1 - r2), c2 = d0 - c1;
                double e1 = Math.Exp(r1 * dt), e2 = Math.Exp(r2 * dt);
                d = c1 * e1 + c2 * e2;
                v = c1 * r1 * e1 + c2 * r2 * e2;
            }
            Value = (float)(Target + d);
            Velocity = (float)v;
        }
    }

    // Pengganti System.Windows.Forms.Timer yang berdetak dari FramePump (selaras vblank, digabung dengan render).
    internal sealed class FrameClock : IDisposable
    {
        public int Interval;                 // ms; 0 = tiap frame
        public event EventHandler Tick;
        internal Action Started;             // dipasang pemilik: membangunkan pump
        internal long LastTs;
        bool on;
        float dt;

        public bool Enabled { get { return on; } set { if (value) Start(); else Stop(); } }
        public float Dt { get { return dt; } }               // detik sejak detak sebelumnya
        public float DtMs { get { return dt * 1000f; } }

        public void Start()
        {
            if (on) { if (Started != null) Started(); return; }   // pump mungkin sempat berhenti (mis. layar penuh)
            on = true; dt = 0;
            LastTs = Stopwatch.GetTimestamp();
            if (Started != null) Started();
        }

        public void Stop() { on = false; }

        internal void Fire(long ts)
        {
            dt = (float)Math.Max(0, Math.Min(0.25, (ts - LastTs) / (double)Stopwatch.Frequency));
            LastTs = ts;
            EventHandler h = Tick;
            if (h != null) h(this, EventArgs.Empty);
        }

        public void Dispose() { on = false; Tick = null; Started = null; }
    }

    // Thread latar yang menunggu vblank dan mengirim satu pesan frame ke jendela pemilik.
    //   Utama   : DwmFlush (kembali setelah komposisi DWM berikutnya = selaras layar).
    //   Cadangan: bila DwmFlush gagal atau kembali terlalu cepat (DWM tidak sedang menyusun apa pun), tidur sampai
    //             vblank berikutnya menurut DwmGetCompositionTimingInfo (atau 60 Hz) dengan waitable timer resolusi
    //             tinggi; bila itu pun tidak ada, timeBeginPeriod(1) + Sleep, hanya selama pump hidup.
    //   Saat tidak dipakai: parkir di AutoResetEvent (tidak ada bangun sama sekali).
    internal sealed class FramePump : IDisposable
    {
        public const int WM_FRAME = 0x8000 + 0x4E7;   // WM_APP + n (hanya untuk jendela notch)

        [DllImport("dwmapi.dll")] static extern int DwmFlush();
        [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, IntPtr info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWaitableTimerExW(IntPtr attr, string name, uint flags, uint access);
        [DllImport("kernel32.dll")] static extern bool SetWaitableTimer(IntPtr h, ref long due, int period, IntPtr apc, IntPtr arg, bool resume);
        [DllImport("kernel32.dll")] static extern uint WaitForSingleObject(IntPtr h, uint ms);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint ms);
        [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint ms);
        [DllImport("user32.dll")] static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);

        static readonly long Freq = Stopwatch.Frequency;
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        Thread thread;
        IntPtr hwnd;
        volatile bool run, quit, urgent;
        volatile int minIntervalMs;
        int posted;               // 1 = pesan frame masih di antrean (Interlocked)
        long stamp;               // QPC vblank terakhir (Interlocked)
        long period = Freq / 60;  // QPC per refresh (Interlocked)

        public bool Running { get { return run; } }
        public long Stamp { get { return Interlocked.Read(ref stamp); } }
        public long Period { get { return Interlocked.Read(ref period); } }
        public int MinIntervalMs { set { minIntervalMs = value; } }

        public void Start(IntPtr h)
        {
            if (quit) return;   // sudah Dispose (mis. StartPump terlambat saat bongkar): jangan buat thread / Set event tertutup
            hwnd = h;
            if (run) return;
            Interlocked.Exchange(ref posted, 0);
            run = true;
            if (thread == null || !thread.IsAlive)
            {
                thread = new Thread(Loop, 256 * 1024);   // tumpukan kecil: hanya loop tunggu
                thread.IsBackground = true;
                thread.Name = "wiios-frame";
                thread.Priority = ThreadPriority.AboveNormal;   // hampir selalu menunggu; bangun tepat waktu
                thread.Start();
            }
            try { wake.Set(); } catch (ObjectDisposedException) { run = false; }
        }

        public void Stop() { run = false; }
        public void Urgent() { if (!quit) urgent = true; }                         // frame berikutnya walau sedang dibatasi
        public void Ack() { Interlocked.Exchange(ref posted, 0); }      // dipanggil thread UI saat pesan diproses

        public void Dispose()
        {
            if (quit) return;
            quit = true; run = false;
            try { wake.Set(); } catch { }
            Thread t = thread;
            if (t != null && t.IsAlive) t.Join(200);
            if (t == null || !t.IsAlive) wake.Close();
        }

        // ---------- thread latar ----------
        IntPtr timer, timing;
        bool periodOn, timerTried;
        int dwmBad, errors;
        long lastStamp, nextTiming, vblankPhase;

        void Loop()
        {
            long lastPost = 0;
            try
            {
                while (!quit)
                {
                    try
                    {
                        if (!run) { EndPeriod(); wake.WaitOne(); continue; }
                        long t = WaitVBlank();
                        if (quit || !run) continue;
                        Interlocked.Exchange(ref stamp, t);
                        int mi = minIntervalMs;
                        if (mi > 0 && !urgent && t - lastPost < mi * Freq / 1000 - Period / 2) continue;   // dibatasi (mis. bar 30 fps)
                        urgent = false;
                        if (Interlocked.CompareExchange(ref posted, 1, 0) != 0) continue;   // frame lalu belum diproses UI: lewati
                        lastPost = t;
                        if (!PostMessage(hwnd, WM_FRAME, IntPtr.Zero, IntPtr.Zero)) Interlocked.Exchange(ref posted, 0);
                    }
                    catch (Exception e)
                    {
                        if (errors++ < 3) Program.Log(e);
                        Thread.Sleep(16);
                    }
                }
            }
            finally
            {
                EndPeriod();
                if (timer != IntPtr.Zero) { CloseHandle(timer); timer = IntPtr.Zero; }
                if (timing != IntPtr.Zero) { Marshal.FreeHGlobal(timing); timing = IntPtr.Zero; }
            }
        }

        long WaitVBlank()
        {
            long now = Stopwatch.GetTimestamp();
            if (now >= nextTiming) { RefreshTiming(); nextTiming = now + Freq; }
            long p = Period;
            if (dwmBad < 3)
            {
                int hr;
                try { hr = DwmFlush(); } catch (Exception) { hr = -1; dwmBad = 3; }
                long t1 = Stopwatch.GetTimestamp();
                if (hr == 0)
                {
                    dwmBad = 0;
                    if (t1 - now >= p / 4 && t1 - lastStamp >= p / 2) { lastStamp = t1; return t1; }   // benar-benar menunggu vblank
                }
                else dwmBad++;
                now = t1;
            }
            // DwmFlush kembali terlalu cepat / gagal: tunggu vblank berikutnya menurut jadwal DWM.
            long next;
            if (vblankPhase != 0)
            {
                long k = (now - vblankPhase) / p + 1;
                next = vblankPhase + k * p;
            }
            else next = now + p;
            if (next - lastStamp < p / 2) next += p;
            SleepUntil(next);
            lastStamp = next;
            return next;
        }

        // DWM_TIMING_INFO (pack 1, 292 byte): qpcRefreshPeriod di offset 12, qpcVBlank di offset 28.
        void RefreshTiming()
        {
            try
            {
                if (timing == IntPtr.Zero) timing = Marshal.AllocHGlobal(292);
                for (int i = 0; i < 292; i += 4) Marshal.WriteInt32(timing, i, 0);
                Marshal.WriteInt32(timing, 0, 292);
                if (DwmGetCompositionTimingInfo(IntPtr.Zero, timing) != 0) return;
                long per = Marshal.ReadInt64(timing, 12), vb = Marshal.ReadInt64(timing, 28);
                if (per >= Freq / 500 && per <= Freq / 20) { Interlocked.Exchange(ref period, per); vblankPhase = vb; }
                if (dwmBad >= 3) dwmBad = 0;   // DWM hidup lagi: coba DwmFlush lagi
            }
            catch (Exception) { }
        }

        void SleepUntil(long target)
        {
            long wait = (target - Stopwatch.GetTimestamp()) * 10000000 / Freq;   // satuan 100 ns
            if (wait <= 0) return;
            if (!timerTried)
            {
                timerTried = true;
                try { timer = CreateWaitableTimerExW(IntPtr.Zero, null, 0x2 /* HIGH_RESOLUTION, Win10 1803+ */, 0x1F0003); } catch (Exception) { timer = IntPtr.Zero; }
            }
            if (timer != IntPtr.Zero)
            {
                long due = -wait;
                if (SetWaitableTimer(timer, ref due, 0, IntPtr.Zero, IntPtr.Zero, false)) { WaitForSingleObject(timer, 100); return; }
            }
            if (!periodOn) { try { timeBeginPeriod(1); periodOn = true; } catch (Exception) { } }
            Thread.Sleep((int)Math.Max(1, wait / 10000));
        }

        void EndPeriod()
        {
            if (!periodOn) return;
            periodOn = false;
            try { timeEndPeriod(1); } catch (Exception) { }
        }
    }

    internal sealed partial class Notch
    {
        public static readonly SpringSpec ExpandSpring = new SpringSpec(0.42f, 0.78f);
        public static readonly SpringSpec CollapseSpring = new SpringSpec(0.34f, 1.0f);
        public static readonly SpringSpec SizeSpring = new SpringSpec(0.32f, 0.9f);
        const float ContentInAt = 0.55f;     // isi baru mulai muncul setelah 55% perjalanan bentuk
        const float ContentOutSec = 0.10f;   // isi lama memudar keluar
        const float ContentInSec = 0.15f;    // pudar masuk bila bentuk (hampir) tidak berubah
        const int BarsFps = 30;              // visualizer: dibatasi, hanya saat tampil & lagu diputar

        readonly SpringValue sW = new SpringValue(), sH = new SpringValue(), sR = new SpringValue();
        readonly FramePump pump = new FramePump();
        readonly FrameClock barsTick = new FrameClock(), fxTick = new FrameClock();
        readonly List<FrameClock> clocks = new List<FrameClock>();
        float fromW, fromH, fromR, toW, toH, toR;   // from* = awal perpindahan terakhir (untuk desain)
        bool animating, fadeContent;
        float fadeD0;                    // jarak bentuk (DIP) saat isi baru mulai
        long fadeStartTs, simTs;
        View outView = View.Hidden;      // isi lama yang memudar keluar (Hidden = tidak ada)
        float outA, outA0, outW, outH;   // outW/H: ukuran (DIP) tempat isi lama tadinya tergambar
        long outStartTs;
        View paintedView = View.Hidden;  // view yang isinya terakhir tergambar
        bool inFrame, frameWanted, barsWanted;

        public float MorphProgress
        {
            get
            {
                if (fadeD0 < 1f) return 1f;
                float d = Math.Abs(curW - toW) + Math.Abs(curH - toH);
                return Math.Max(0f, Math.Min(1f, 1f - d / fadeD0));
            }
        }

        void InitMotion()
        {
            clocks.Add(fxTick); clocks.Add(barsTick);
            foreach (FrameClock c in clocks) c.Started = StartPump;
        }

        // Jam frame baru untuk animasi terus-menerus lain (Interval 0 = tiap vblank).
        FrameClock NewClock(int intervalMs)
        {
            FrameClock c = new FrameClock();
            c.Interval = intervalMs; c.Started = StartPump;
            clocks.Add(c);
            return c;
        }

        static float Smooth01(float x) { x = Math.Max(0f, Math.Min(1f, x)); return x * x * (3 - 2 * x); }
        static float Secs(long ticks) { return (float)(ticks / (double)Stopwatch.Frequency); }

        // Mulai/ubah gerak menuju ukuran view sekarang. ms & back tidak dipakai lagi (dipertahankan untuk pemanggil lama).
        void Animate(float ms, bool back, bool fade)
        {
            float w, h, r;
            TargetSize(out w, out h, out r);
            long now = Stopwatch.GetTimestamp();
            SpringSpec spec = !fade ? SizeSpring
                : (h > curH + 0.5f || (Math.Abs(h - curH) <= 0.5f && w > curW + 0.5f)) ? ExpandSpring : CollapseSpring;
            if (nextSpec.HasValue) { if (!fade || h > curH + 0.5f) spec = nextSpec.Value; nextSpec = null; }   // intip masuk / hover (NotchInput.cs)
            if (ReduceMotion) spec = new SpringSpec(0.20f, 1.0f);
            if (!animating)
            {   // mulai dari diam: waktu simulasi mulai sekarang (bukan frame visualizer terakhir)
                sW.Velocity = sH.Velocity = sR.Velocity = 0;
                simTs = now;
            }
            sW.Value = curW; sH.Value = curH; sR.Value = curR;   // kecepatan dipertahankan
            sW.Target = w; sH.Target = h; sR.Target = r;
            sW.Spec = sH.Spec = sR.Spec = spec;
            fromW = curW; fromH = curH; fromR = curR;
            toW = w; toH = h; toR = r;

            if (fade)
            {
                if (outView == view && outA > 0.02f) { curA = Math.Max(curA, outA); outView = View.Hidden; outA = 0; }   // kembali ke isi yang sedang memudar
                else if (paintedView != view)
                {
                    if (paintedView != View.Hidden && curA > 0.05f) { outView = paintedView; outA0 = outA = curA; outStartTs = now; outW = curW; outH = curH; }
                    curA = 0f;
                }
                fadeContent = curA < 1f;
                fadeD0 = Math.Abs(w - curW) + Math.Abs(h - curH);
                fadeStartTs = now;
            }
            else fadeContent = fadeContent && curA < 1f;   // jangan membekukan isi yang sedang muncul

            int wh = WinHeightFor(Math.Max(toH * 1.03f, curH));   // pegas sedikit melewati target
            if (wh > WinRect.Height) WinRect = new Rectangle(WinRect.X, WinRect.Y, WinRect.Width, wh);

            if (fsHidden || !IsHandleCreated)
            {   // tidak terlihat: langsung ke akhir, dan kanvas langsung digambar dengan keadaan akhir itu, supaya
                // saat jendela tampil lagi (keluar layar penuh) tidak ada bentuk basi yang terlihat / menangkap klik
                MotionSnap();
                if (IsHandleCreated && !IsDisposed && !inFrame) PaintNow(false); else frameWanted = true;
                return;
            }
            animating = true;
            StartPump();
        }

        // Semua gerak langsung ke keadaan akhir (disembunyikan, layar penuh).
        void MotionSnap()
        {
            curW = toW; curH = toH; curR = toR;
            sW.Snap(toW); sH.Snap(toH); sR.Snap(toR);
            curA = 1f; fadeContent = false; animating = false;
            outView = View.Hidden; outA = 0;
            int wh = WinHeightFor(toH);
            if (wh < WinRect.Height && view != View.Expanded) WinRect = new Rectangle(WinRect.X, WinRect.Y, WinRect.Width, wh);
            // Jam frame yang masih menyala (gelombang, tekan tombol) tetap butuh pump; hanya berhenti bila tidak ada
            // yang menyala, atau notch tersembunyi untuk layar penuh / handle hilang.
            if (fsHidden || !IsHandleCreated || !AnyClockOn) pump.Stop();
            else UpdatePumpRate();
        }

        bool AnyClockOn
        {
            get { foreach (FrameClock c in clocks) if (c.Enabled) return true; return false; }
        }

        // Keluar dari layar penuh / setelah gangguan: hidupkan pump lagi bila masih ada yang bergerak atau jam menyala.
        void ResumePumpIfNeeded()
        {
            if (fsHidden || IsDisposed || !IsHandleCreated) return;
            if (MotionBusy || frameWanted || AnyClockOn)
            {
                if (!pump.Running) simTs = Stopwatch.GetTimestamp();
                StartPump();
            }
        }

        void StepMotion(double dt, long ts)
        {
            if (animating)
            {
                sW.Step(dt); sH.Step(dt); sR.Step(dt);
                if (sH.Value < 0) { sH.Value = 0; if (sH.Velocity < 0) sH.Velocity = 0; }
                if (sW.Value < 0) { sW.Value = 0; if (sW.Velocity < 0) sW.Velocity = 0; }
                if (sR.Value < 0) { sR.Value = 0; if (sR.Velocity < 0) sR.Velocity = 0; }
                curW = sW.Value; curH = sH.Value; curR = sR.Value;
                float eps = 0.06f, vEps = 1.5f;   // DIP, DIP/dtk (< 0,1 px pada 1,5x)
                if (sW.Settled(eps, vEps) && sH.Settled(eps, vEps) && sR.Settled(eps, vEps))
                {
                    curW = toW; curH = toH; curR = toR;
                    sW.Snap(toW); sH.Snap(toH); sR.Snap(toR);
                    animating = false;
                    int wh = WinHeightFor(toH);   // rak/privasi ditutup: kembalikan kanvas ke ukuran dasar
                    if (wh < WinRect.Height && view != View.Expanded) WinRect = new Rectangle(WinRect.X, WinRect.Y, WinRect.Width, wh);
                    TrimShadowCache();
                }
                else
                {
                    int wh = WinHeightFor(curH);   // melewati target lebih jauh dari perkiraan (kecepatan dibawa)
                    if (wh > WinRect.Height) WinRect = new Rectangle(WinRect.X, WinRect.Y, WinRect.Width, wh);
                }
            }
            if (fadeContent)
            {
                float a = fadeD0 < 1f ? Secs(ts - fadeStartTs) / ContentInSec
                                      : Smooth01((MorphProgress - ContentInAt) / (1f - ContentInAt));
                if (!animating && fadeD0 >= 1f) a = 1f;   // bentuk sudah diam
                if (fadeD0 >= 1f && Secs(ts - fadeStartTs) > 0.20f) a = Math.Max(a, Smooth01((Secs(ts - fadeStartTs) - 0.20f) / ContentInSec));   // paling lambat 200 ms
                curA = Math.Max(curA, Math.Min(1f, a));
                if (curA >= 0.999f) { curA = 1f; fadeContent = false; }
            }
            if (outView != View.Hidden)
            {
                float t = Secs(ts - outStartTs) / ContentOutSec;
                outA = outA0 * (1f - Smooth01(t));
                if (t >= 1f) { outView = View.Hidden; outA = 0; }
            }
            StepVisual(dt, ts);   // pegas kecil: tab, tombol, sampul, aksen (NotchArt.cs)
        }

        bool MotionBusy { get { return animating || fadeContent || outView != View.Hidden || VisualBusy; } }

        void StartPump()
        {
            if (IsDisposed || !IsHandleCreated || fsHidden) return;
            UpdatePumpRate();
            if (!pump.Running) pumpStartAt = Environment.TickCount;
            pump.Start(Handle);
        }

        void UpdatePumpRate()
        {
            int mi = int.MaxValue;
            if (MotionBusy || frameWanted) mi = 0;
            foreach (FrameClock c in clocks) if (c.Enabled) mi = Math.Min(mi, Math.Max(0, c.Interval));
            pump.MinIntervalMs = mi == int.MaxValue ? 0 : mi;
        }

        // Pesan WM_FRAME dari FramePump (thread UI).
        void OnPumpFrame()
        {
            try { OnPumpFrameCore(); }
            finally { pump.Ack(); }   // di akhir: selama thread UI sibuk tidak ada pesan frame baru yang menyalip input
        }

        void OnPumpFrameCore()
        {
            lastFrameAt = Environment.TickCount;
            if (IsDisposed || !IsHandleCreated) { pump.Stop(); return; }
            long ts = pump.Stamp;
            if (ts == 0) ts = Stopwatch.GetTimestamp();
            double dt = Math.Max(0, Math.Min(0.25, (ts - simTs) / (double)Stopwatch.Frequency));
            if (ts > simTs) simTs = ts;
            inFrame = true;
            try
            {
                if (MotionBusy) { StepMotion(dt, ts); frameWanted = true; }
                long half = pump.Period / 2;
                for (int i = 0; i < clocks.Count; i++)
                {
                    FrameClock c = clocks[i];
                    if (!c.Enabled) continue;
                    if (c.Interval > 0 && ts - c.LastTs < c.Interval * Stopwatch.Frequency / 1000 - half) continue;
                    try { c.Fire(ts); } catch (Exception e) { Program.Log(e); c.Stop(); }
                }
            }
            catch (Exception e) { Program.Log(e); MotionSnap(); frameWanted = true; }
            finally { inFrame = false; }
            if (frameWanted) PaintNow(false);
            else if (barsWanted) PaintNow(true);
            barsWanted = false;
            bool more = MotionBusy || frameWanted || AnyClockOn;
            if (!more || fsHidden) pump.Stop();
            else if (!pump.Running) StartPump();   // mis. dihentikan di jalur pengecualian: jam yang menyala tidak boleh beku
            else UpdatePumpRate();
        }

        // Menggantikan AlphaWindow.Redraw untuk notch: menggabungkan permintaan gambar selama ada animasi.
        public new void Redraw()
        {
            if (inFrame) { frameWanted = true; return; }
            if (PumpAlive) { frameWanted = true; pump.Urgent(); UpdatePumpRate(); return; }
            PaintNow(false);
        }

        // Pump hidup dan benar-benar mengirim frame (jaga-jaga: bila 250 ms tidak ada frame, gambar langsung).
        int lastFrameAt, pumpStartAt;
        bool PumpAlive
        {
            get
            {
                if (!pump.Running || !IsHandleCreated || fsHidden) return false;
                int last = unchecked(pumpStartAt - lastFrameAt) > 0 ? pumpStartAt : lastFrameAt;
                return unchecked(Environment.TickCount - last) < 250;
            }
        }

        void RedrawNow() { PaintNow(false); }

        void RedrawBars()
        {
            if (inFrame) { barsWanted = true; return; }
            if (PumpAlive) { barsWanted = true; pump.Urgent(); return; }
            PaintNow(true);
        }

        void PaintNow(bool barsOnly)
        {
            if (!barsOnly) frameWanted = false;
            barsWanted = false;
            SetDirtyFor(barsOnly);
            barsOnlyPaint = barsOnly;
            try { base.Redraw(); } finally { barsOnlyPaint = false; }
        }

        // Isi view lama yang memudar keluar: tetap di tempat & ukurannya semula, dipotong bentuk sekarang, di bawah isi baru.
        void DrawOutgoing(Graphics g, RectangleF b)
        {
            if (outView == View.Hidden || outA <= 0.02f) return;
            View keepV = view; float keepA = curA; int n = btns.Count;
            RectangleF ob = new RectangleF((WinRect.Width - outW * S) / 2f, 0, outW * S, outH * S);
            System.Drawing.Drawing2D.GraphicsState gs = g.Save();
            g.IntersectClip(InsetRect(b, Math.Min(curR * S, Math.Min(b.Height, b.Width / 2f))));
            float t = outA0 > 0.001f ? 1f - outA / outA0 : 1f;   // 0 -> 1 selama memudar: skala 1 -> 0,97, geser 0 -> -3 DIP
            float sc = (float)Math.Round((1f - 0.03f * t) * 100f) / 100f, cx = WinRect.Width / 2f;   // dibulatkan: cache glyph
            g.TranslateTransform(cx, (float)Math.Round(-3 * S * t)); g.ScaleTransform(sc, sc); g.TranslateTransform(-cx, 0);
            try { view = outView; curA = outA; DrawContent(g, ob); }
            catch (Exception e) { Program.Log(e); outView = View.Hidden; outA = 0; }
            finally
            {
                view = keepV; curA = keepA;
                if (btns.Count > n) btns.RemoveRange(n, btns.Count - n);   // tombol isi lama tidak bisa diklik
                g.Restore(gs);
            }
        }

        void MotionDispose()
        {
            pump.Stop();
            pump.Dispose();   // quit + bangunkan + Join: thread frame selesai
            foreach (FrameClock c in clocks) c.Dispose();
            clocks.Clear();
            ClearShadowCache();
        }
    }
}
