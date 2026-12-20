using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows.Forms;

namespace Wiios
{
    // Pengganti System.Windows.Forms.Timer untuk ANIMASI: berdetak selaras layar (vblank) memakai FramePump yang sama
    // dengan notch, jadi gerak Dock/panel semulus notch di layar 60/120/144 Hz. Timer WinForms berdetak ~15,6 ms dan
    // tidak selaras layar, itu sumber patah-patah halus.
    //   - Dibuat dan dinyalakan HANYA dari thread UI. Tick selalu di thread UI.
    //   - Interval <= 20 ms = tiap frame. Interval lebih besar = tiap Interval ms (dibulatkan ke frame terdekat).
    //   - Dt / DtMs = waktu nyata sejak detak sebelumnya (gunakan untuk animasi berbasis waktu, bukan hitung detak).
    //   - Saat tidak ada VTimer menyala, thread frame parkir (tidak ada bangun sama sekali): CPU diam tetap 0.
    internal sealed class VTimer : IDisposable
    {
        public int Interval = 16;
        public event EventHandler Tick;
        public event EventHandler Failed;   // Tick gagal 3 kali berturut-turut: timer dihentikan; pemilik harus membersihkan diri
        internal int Errors;
        internal bool On;
        internal long Last;
        float dt;

        public bool Enabled { get { return On; } set { if (value) Start(); else Stop(); } }
        public float Dt { get { return dt; } }
        public float DtMs { get { return dt * 1000f; } }

        public void Start()
        {
            if (On) { FrameHub.Wake(); return; }   // pump mungkin sempat berhenti
            On = true; dt = 0;
            Last = Stopwatch.GetTimestamp();
            FrameHub.Add(this);
        }

        public void Stop() { On = false; }

        internal void RaiseFailed() { EventHandler f = Failed; if (f != null) f(this, EventArgs.Empty); }

        public void Dispose() { On = false; Tick = null; }

        internal void Fire(long now)
        {
            dt = (float)Math.Max(0, Math.Min(0.25, (now - Last) / (double)Stopwatch.Frequency));
            Last = now;
            EventHandler h = Tick;
            if (h != null) h(this, EventArgs.Empty);
        }
    }

    // Satu jendela tersembunyi (message-only) + satu FramePump untuk semua VTimer.
    internal sealed class FrameHub : NativeWindow
    {
        static FrameHub inst;
        static FramePump pump;
        static readonly List<VTimer> timers = new List<VTimer>();
        static bool dispatching;

        static void Ensure()
        {
            if (inst != null) return;
            inst = new FrameHub();
            CreateParams cp = new CreateParams();
            cp.Caption = "wiios.FrameHub";
            cp.Parent = (IntPtr)(-3);   // HWND_MESSAGE
            inst.CreateHandle(cp);
            pump = new FramePump();
        }

        internal static void Add(VTimer t)
        {
            Ensure();
            if (!timers.Contains(t)) timers.Add(t);
            pump.Start(inst.Handle);
        }

        internal static void Wake() { Ensure(); pump.Start(inst.Handle); }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == FramePump.WM_FRAME) { pump.Ack(); Dispatch(); return; }
            base.WndProc(ref m);
        }

        static void Dispatch()
        {
            if (dispatching) return;   // Tick yang memutar message loop (mis. dialog): jangan masuk lagi
            dispatching = true;
            try
            {
                long now = Stopwatch.GetTimestamp();
                long freq = Stopwatch.Frequency;
                long halfFrame = pump.Period / 2;
                VTimer[] snap = timers.ToArray();
                foreach (VTimer t in snap)
                {
                    if (!t.On) continue;
                    if (t.Interval > 20 && now - t.Last < t.Interval * freq / 1000 - halfFrame) continue;
                    // Satu animasi rusak tidak boleh mematikan yang lain, dan tidak boleh MEMBEKUKAN panelnya: bila Tick melempar
                    // error berulang kali, timer dihentikan tapi pemilik diberi tahu lewat Failed agar bisa menutup/membersihkan dirinya.
                    try { t.Fire(now); t.Errors = 0; }
                    catch (Exception e)
                    {
                        Program.Log(e);
                        if (++t.Errors >= 3)
                        {
                            t.On = false;
                            try { t.RaiseFailed(); } catch (Exception e2) { Program.Log(e2); }
                        }
                    }
                }
                timers.RemoveAll(delegate (VTimer t) { return !t.On; });
                if (timers.Count == 0) pump.Stop();
            }
            finally { dispatching = false; }
        }
    }
}
