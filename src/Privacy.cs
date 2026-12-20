using System;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Wiios
{
    // Penanda mikrofon/kamera untuk notch (titik oranye/hijau ala macOS).
    // Sumber: catatan "privasi" Windows di HKCU\...\CapabilityAccessManager\ConsentStore\{microphone,webcam},
    // satu subkey per aplikasi (NonPackaged\* untuk app desktop). Sedang dipakai = LastUsedTimeStart != 0
    // dan LastUsedTimeStop == 0. Hanya MEMBACA registry milik user sendiri.
    // Berbasis event: RegNotifyChangeKeyValue + wait di thread pool (tanpa thread khusus, tanpa polling).
    // Hasil diteruskan ke thread UI; notifikasi didaftarkan ulang setelah tiap perubahan.
    internal sealed class Privacy : IDisposable
    {
        const string Root = @"Software\Microsoft\Windows\CurrentVersion\CapabilityAccessManager\ConsentStore\";

        sealed class Watch
        {
            public string Name;
            public IntPtr Key;
            public AutoResetEvent Ev = new AutoResetEvent(false);
            public RegisteredWaitHandle Wait;
            public bool Failed;            // pendaftaran notifikasi gagal: dicoba lagi (retry)
            public int Tries;
        }

        readonly Control ui;
        readonly Action changed;
        readonly Watch mic = new Watch(), cam = new Watch();
        bool disposed;
        System.Windows.Forms.Timer retry;   // sekali jalan 5 dtk, hanya hidup setelah Arm gagal
        int scanSeq;

        public bool Mic, Cam;              // sedang dipakai
        public string MicApp = "", CamApp = "";

        public Privacy(Control ui, Action changed)
        {
            this.ui = ui; this.changed = changed;
            mic.Name = "microphone"; cam.Name = "webcam";
            Arm(mic); Arm(cam);
            ScanAsync();
        }

        void Arm(Watch w)
        {
            if (disposed) return;
            if (w.Key == IntPtr.Zero)
            {
                IntPtr k;
                int rc = Native.RegOpenKeyEx(Native.HKEY_CURRENT_USER, Root + w.Name, 0, Native.KEY_NOTIFY, out k);
                if (rc != 0) { ArmFailed(w, "RegOpenKeyEx " + w.Name + " = " + rc); return; }
                w.Key = k;
            }
            int filter = Native.REG_NOTIFY_CHANGE_LAST_SET | 0x1 /* NAME: app baru */ | Native.REG_NOTIFY_THREAD_AGNOSTIC;
            int rn = Native.RegNotifyChangeKeyValue(w.Key, true, filter, w.Ev.SafeWaitHandle.DangerousGetHandle(), true);
            if (rn != 0) { ArmFailed(w, "RegNotifyChangeKeyValue " + w.Name + " = " + rn); return; }
            if (w.Wait != null) w.Wait.Unregister(null);
            Watch ww = w;
            w.Wait = ThreadPool.RegisterWaitForSingleObject(w.Ev, delegate { Fired(ww); }, null, -1, true);
            w.Failed = false; w.Tries = 0;
        }

        // Tanpa notifikasi titik mik/kamera bisa macet: catat, lalu coba lagi 5 dtk kemudian (dibatasi, berhenti sendiri).
        void ArmFailed(Watch w, string why)
        {
            if (w.Tries == 0) Program.Log(new InvalidOperationException("Privacy: " + why));
            w.Failed = true;
            if (++w.Tries > 12) return;   // ~1 menit: menyerah sampai fitur dinyalakan ulang
            if (retry == null)
            {
                retry = new System.Windows.Forms.Timer();
                retry.Interval = 5000;
                retry.Tick += delegate
                {
                    retry.Stop();
                    if (disposed) return;
                    bool any = false;
                    foreach (Watch x in new Watch[] { mic, cam }) if (x.Failed) { Arm(x); any |= !x.Failed; }
                    if (any) ScanAsync();   // perubahan selama tidak terpantau
                };
            }
            if (!retry.Enabled) retry.Start();
        }

        // Thread pool: hanya meneruskan ke thread UI.
        void Fired(Watch w)
        {
            if (disposed) return;
            try
            {
                if (!ui.IsDisposed && ui.IsHandleCreated)
                    ui.BeginInvoke(new MethodInvoker(delegate
                    {
                        if (disposed) return;
                        Arm(w);
                        ScanAsync();
                    }));
            }
            catch { }
        }

        // Baca registry di thread pool, terapkan hasil di thread UI (hanya hasil pemindaian terakhir yang dipakai).
        void ScanAsync()
        {
            if (disposed) return;
            int seq = ++scanSeq;
            string micName = mic.Name, camName = cam.Name;
            ThreadPool.QueueUserWorkItem(delegate
            {
                if (disposed) return;
                string ma, ca;
                bool m = InUse(micName, out ma), c = InUse(camName, out ca);
                try
                {
                    if (!ui.IsDisposed && ui.IsHandleCreated)
                        ui.BeginInvoke(new MethodInvoker(delegate
                        {
                            if (disposed || seq != scanSeq) return;
                            try { Apply(m, c, ma, ca); } catch (Exception e) { Program.Log(e); }
                        }));
                }
                catch { }
            });
        }

        void Apply(bool m, bool c, string ma, string ca)
        {
            if (m == Mic && c == Cam && ma == MicApp && ca == CamApp) return;
            Mic = m; Cam = c; MicApp = ma; CamApp = ca;
            if (changed != null) changed();
        }

        static bool InUse(string cap, out string app)
        {
            app = "";
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(Root + cap))
                {
                    if (k == null) return false;
                    foreach (string sub in k.GetSubKeyNames())
                    {
                        if (sub == "NonPackaged")
                        {
                            using (RegistryKey np = k.OpenSubKey(sub))
                                if (np != null)
                                    foreach (string s2 in np.GetSubKeyNames())
                                        using (RegistryKey a = np.OpenSubKey(s2))
                                            if (Active(a)) { app = DesktopName(s2); return true; }
                            continue;
                        }
                        using (RegistryKey a = k.OpenSubKey(sub))
                            if (Active(a)) { app = PackageName(sub); return true; }
                    }
                }
            }
            catch { }
            return false;
        }

        static bool Active(RegistryKey a)
        {
            if (a == null) return false;
            object start = a.GetValue("LastUsedTimeStart"), stop = a.GetValue("LastUsedTimeStop");
            return start is long && (long)start != 0 && stop is long && (long)stop == 0;
        }

        // "C:#Program Files#Zoom#bin#Zoom.exe" -> "Zoom"
        static string DesktopName(string s)
        {
            int i = s.LastIndexOf('#');
            string n = i >= 0 ? s.Substring(i + 1) : s;
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            return Clean(n);
        }

        // "Microsoft.WindowsCamera_8wekyb3d8bbwe" -> "WindowsCamera"
        static string PackageName(string s)
        {
            int u = s.IndexOf('_');
            string n = u > 0 ? s.Substring(0, u) : s;
            int d = n.LastIndexOf('.');
            if (d >= 0 && d < n.Length - 1) n = n.Substring(d + 1);
            return Clean(n);
        }

        static string Clean(string n)
        {
            if (n.Length > 32) n = n.Substring(0, 32);
            return n.Replace("&", "");
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            if (retry != null) { retry.Dispose(); retry = null; }
            foreach (Watch w in new Watch[] { mic, cam })
            {
                if (w.Wait != null) { w.Wait.Unregister(null); w.Wait = null; }
                if (w.Key != IntPtr.Zero) { Native.RegCloseKey(w.Key); w.Key = IntPtr.Zero; }
                w.Ev.Dispose();
            }
        }
    }
}
