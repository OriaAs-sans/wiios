using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;

namespace Wiios
{
    // Kecerahan monitor eksternal lewat DDC/CI (docs\keamanan\kecerahan-ddc.md). dxva2 resmi. HANYA dua kode VCP yang
    // pernah ditulis: 0x10 (kecerahan) dan 0x12 (kontras); kode lain tidak punya jalur kode sama sekali. Semua panggilan
    // di satu thread latar (bisa ~40 ms atau lebih), dengan debounce; handle dilepas saat sesi dibuang (panel ditutup).
    internal sealed class DdcMonitor
    {
        public int Index;                  // urutan di enumerasi monitor Windows (dipakai untuk "matikan per monitor")
        public string Name;
        public int Bright = -1, Contrast = -1;   // persen 0-100; -1 = tidak didukung
        internal IntPtr Handle;
        internal uint MaxB, MaxC;
        internal int PendingB = -1, PendingC = -1;
        public bool HasContrast { get { return Contrast >= 0; } }
    }

    internal sealed class DdcSession : IDisposable
    {
        const byte VcpBrightness = 0x10, VcpContrast = 0x12;   // satu-satunya kode yang dipakai

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode, Pack = 1)]
        struct PHYSICAL_MONITOR
        {
            public IntPtr hPhysicalMonitor;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] public string szPhysicalMonitorDescription;
        }

        delegate bool MonitorEnumProc(IntPtr hMon, IntPtr hdc, IntPtr rect, IntPtr data);

        [DllImport("user32.dll")] static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc proc, IntPtr data);
        [DllImport("dxva2.dll")] static extern bool GetNumberOfPhysicalMonitorsFromHMONITOR(IntPtr hMon, out uint n);
        [DllImport("dxva2.dll")] static extern bool GetPhysicalMonitorsFromHMONITOR(IntPtr hMon, uint n, [Out] PHYSICAL_MONITOR[] arr);
        [DllImport("dxva2.dll")] static extern bool DestroyPhysicalMonitors(uint n, PHYSICAL_MONITOR[] arr);
        [DllImport("dxva2.dll")] static extern bool GetVCPFeatureAndVCPFeatureReply(IntPtr h, byte code, IntPtr type, out uint cur, out uint max);
        [DllImport("dxva2.dll")] static extern bool SetVCPFeature(IntPtr h, byte code, uint value);

        readonly System.Windows.Forms.Control ui;
        readonly Action loaded;
        readonly object gate = new object();
        readonly AutoResetEvent wake = new AutoResetEvent(false);
        readonly List<DdcMonitor> list = new List<DdcMonitor>();
        readonly List<PHYSICAL_MONITOR> physical = new List<PHYSICAL_MONITOR>();
        Thread th;
        volatile bool dead;

        // Monitor yang mendukung DDC (setelah Ready). Daftar baru disalin saat dibaca.
        public List<DdcMonitor> Monitors { get { lock (gate) return new List<DdcMonitor>(list); } }
        public volatile bool Ready;

        public DdcSession(System.Windows.Forms.Control ui, Action loaded)
        {
            this.ui = ui; this.loaded = loaded;
            th = new Thread(Run);
            th.IsBackground = true;
            th.Name = "wiios.ddc";
            th.Start();
        }

        // Nilai kecerahan/kontras yang diinginkan; dikirim di thread latar setelah debounce. pct 0-100.
        public void SetBrightness(DdcMonitor m, int pct) { m.Bright = Clamp(pct); m.PendingB = m.Bright; Poke(); }
        public void SetContrast(DdcMonitor m, int pct) { if (!m.HasContrast) return; m.Contrast = Clamp(pct); m.PendingC = m.Contrast; Poke(); }

        void Poke() { try { wake.Set(); } catch (ObjectDisposedException) { } }

        static int Clamp(int v) { return Math.Max(0, Math.Min(100, v)); }

        void Run()
        {
            try { Load(); }
            catch (Exception ex) { Program.Log(ex); }
            Ready = true;
            try { if (!dead && !ui.IsDisposed && ui.IsHandleCreated) ui.BeginInvoke(new System.Windows.Forms.MethodInvoker(delegate { if (!dead) loaded(); })); }
            catch { }
            // Pengirim: tunggu perubahan, redam 120 ms (nilai terakhir menang), kirim.
            while (true)
            {
                wake.WaitOne();
                if (!dead) Thread.Sleep(120);
                Flush();
                if (dead) break;
            }
            Flush();
            Release();   // handle dilepas di thread yang sama yang memakainya
            wake.Dispose();
        }

        void Load()
        {
            List<IntPtr> hmons = new List<IntPtr>();
            EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, delegate (IntPtr h, IntPtr hdc, IntPtr r, IntPtr d) { hmons.Add(h); return true; }, IntPtr.Zero);
            int idx = 0;
            foreach (IntPtr hm in hmons)
            {
                int thisIdx = idx++;
                if (dead) return;
                if (IsOff(thisIdx)) continue;
                uint n;
                if (!GetNumberOfPhysicalMonitorsFromHMONITOR(hm, out n) || n == 0 || n > 8) continue;
                PHYSICAL_MONITOR[] arr = new PHYSICAL_MONITOR[n];
                if (!GetPhysicalMonitorsFromHMONITOR(hm, n, arr)) continue;
                bool keptAny = false;
                foreach (PHYSICAL_MONITOR pm in arr)
                {
                    DdcMonitor m = Probe(pm, thisIdx);
                    if (m == null) { DestroyOne(pm); continue; }
                    physical.Add(pm);
                    lock (gate) list.Add(m);
                    keptAny = true;
                }
                if (!keptAny) continue;
            }
        }

        static bool IsOff(int index)
        {
            foreach (string p in Settings.DdcOff.Split(','))
            {
                int n;
                if (int.TryParse(p.Trim(), out n) && n == index + 1) return true;   // di Pengaturan nomor mulai dari 1
            }
            return false;
        }

        // Baca kecerahan; monitor yang tidak menjawab (laptop, TV, tanpa DDC) dilewati tanpa error.
        static DdcMonitor Probe(PHYSICAL_MONITOR pm, int index)
        {
            uint cur, max;
            bool ok = false;
            for (int attempt = 0; attempt < 2 && !ok; attempt++)
            {
                ok = GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, VcpBrightness, IntPtr.Zero, out cur, out max) && max > 0;
                if (ok)
                {
                    DdcMonitor m = new DdcMonitor();
                    m.Index = index; m.Handle = pm.hPhysicalMonitor;
                    m.Name = string.IsNullOrEmpty(pm.szPhysicalMonitorDescription) ? "Monitor" : pm.szPhysicalMonitorDescription;
                    m.MaxB = max;
                    m.Bright = Clamp((int)Math.Round(100.0 * Math.Min(cur, max) / max));
                    uint cc, cm;
                    if (GetVCPFeatureAndVCPFeatureReply(pm.hPhysicalMonitor, VcpContrast, IntPtr.Zero, out cc, out cm) && cm > 0)
                    {
                        m.MaxC = cm;
                        m.Contrast = Clamp((int)Math.Round(100.0 * Math.Min(cc, cm) / cm));
                    }
                    return m;
                }
                if (attempt == 0) Thread.Sleep(80);
            }
            return null;
        }

        void Flush()
        {
            List<DdcMonitor> snap;
            lock (gate) snap = new List<DdcMonitor>(list);
            foreach (DdcMonitor m in snap)
            {
                int b = Interlocked.Exchange(ref m.PendingB, -1), c = Interlocked.Exchange(ref m.PendingC, -1);
                // nilai dijepit ke rentang yang dilaporkan monitor sendiri
                if (b >= 0) SetVCPFeature(m.Handle, VcpBrightness, (uint)Math.Min((long)m.MaxB, (long)Math.Round(m.MaxB * b / 100.0)));
                if (c >= 0 && m.MaxC > 0) SetVCPFeature(m.Handle, VcpContrast, (uint)Math.Min((long)m.MaxC, (long)Math.Round(m.MaxC * c / 100.0)));
            }
        }

        static void DestroyOne(PHYSICAL_MONITOR pm) { try { DestroyPhysicalMonitors(1, new[] { pm }); } catch { } }

        void Release()
        {
            foreach (PHYSICAL_MONITOR pm in physical) DestroyOne(pm);
            physical.Clear();
            lock (gate) list.Clear();
        }

        // Dipanggil saat panel ditutup: thread menyelesaikan kiriman terakhir lalu melepas handle.
        public void Dispose()
        {
            if (dead) return;
            dead = true;
            wake.Set();
        }
    }
}
