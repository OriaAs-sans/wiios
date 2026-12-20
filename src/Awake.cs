using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Jaga layar menyala (docs\keamanan\jaga-layar-pintar.md). Memakai PowerCreateRequest/PowerSetRequest: tidak terikat thread
    // dan dilepas otomatis oleh Windows bila wiios mati. Dua sumber: pilihan manual di Pusat Kontrol (30 mnt, 1 jam, 2 jam, terus)
    // dan aturan otomatis di Pengaturan (jam harian, app tertentu berjalan, charger dicolok). Statis supaya tetap aktif walau panel dibuang.
    internal static class Awake
    {
        public static readonly int[] Minutes = { 30, 60, 120, 0 };   // 0 = sampai dimatikan
        public static readonly string[] Labels = { "30 mnt", "1 jam", "2 jam", "Terus" };

        [StructLayout(LayoutKind.Sequential)]
        struct REASON_CONTEXT
        {
            public uint Version, Flags;
            public IntPtr Reason, Pad1, Pad2;   // union Reason (24 byte): SimpleReasonString di awal
        }

        [DllImport("kernel32.dll")] static extern IntPtr PowerCreateRequest(ref REASON_CONTEXT ctx);
        [DllImport("kernel32.dll")] static extern bool PowerSetRequest(IntPtr req, int type);
        [DllImport("kernel32.dll")] static extern bool PowerClearRequest(IntPtr req, int type);
        const int RequestDisplay = 0, RequestSystem = 1;

        static Timer end, appPoll, boundary;
        static int mode = -1;
        static DateTime until;
        static IntPtr req, reasonStr;
        static bool rulesOn;

        public static int Mode { get { return mode; } }
        public static bool Active { get { return mode >= 0 || rulesOn; } }

        public static string Status
        {
            get
            {
                if (mode >= 0)
                {
                    if (Minutes[mode] == 0) return "Aktif";
                    return "Aktif sampai " + until.ToString("HH'.'mm");
                }
                return rulesOn ? "Aktif (aturan)" : "Mati";
            }
        }

        public static void Start(int index)
        {
            if (index < 0 || index >= Minutes.Length) return;
            mode = index;
            if (end == null)
            {
                end = new Timer();
                end.Tick += delegate { Stop(); };
            }
            end.Stop();
            if (Minutes[index] > 0)
            {
                until = DateTime.Now.AddMinutes(Minutes[index]);
                end.Interval = Minutes[index] * 60 * 1000;
                end.Start();
            }
            Sync();
        }

        public static void Stop()
        {
            if (end != null) end.Stop();
            mode = -1;
            Sync();
        }

        // Aturan otomatis dihitung ulang: saat start, pengaturan berubah, daya berubah, atau timer batas jam / app berjalan.
        public static void Apply()
        {
            rulesOn = RulesWant();
            Sync();
            // Timer pembaca app hanya hidup selama aturan "app berjalan" ada.
            bool needPoll = Settings.AwakeApps.Trim().Length > 0;
            if (needPoll)
            {
                if (appPoll == null)
                {
                    appPoll = new Timer();
                    appPoll.Interval = 30000;
                    appPoll.Tick += delegate
                    {
                        if (Quiet.FullScreen) return;   // saat game/video layar penuh: status terakhir dipertahankan, tidak memindai
                        rulesOn = RulesWant(); Sync();
                    };
                }
                if (!appPoll.Enabled) appPoll.Start();
            }
            else if (appPoll != null) appPoll.Stop();
            ScheduleBoundary();
        }

        static bool RulesWant()
        {
            try
            {
                if (Settings.AwakeCharger && SystemInformation.PowerStatus.PowerLineStatus == PowerLineStatus.Online) return true;
                if (InWindow()) return true;
                if (AppRunning()) return true;
            }
            catch (Exception ex) { Program.Log(ex); }
            return false;
        }

        static bool TryTime(string s, out TimeSpan t)
        {
            t = TimeSpan.Zero;
            DateTime d;
            if (string.IsNullOrEmpty(s) || !DateTime.TryParseExact(s, "HH:mm", System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out d)) return false;
            t = d.TimeOfDay;
            return true;
        }

        // Jendela harian "dari jam, sampai jam"; boleh melewati tengah malam.
        static bool InWindow()
        {
            TimeSpan a, b;
            if (!TryTime(Settings.AwakeFrom, out a) || !TryTime(Settings.AwakeTo, out b) || a == b) return false;
            TimeSpan n = DateTime.Now.TimeOfDay;
            return a < b ? (n >= a && n < b) : (n >= a || n < b);
        }

        static bool AppRunning()
        {
            foreach (string raw in Settings.AwakeApps.Split(';'))
            {
                string n = raw.Trim();
                if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
                if (n.Length == 0) continue;
                Process[] ps = null;
                try
                {
                    ps = Process.GetProcessesByName(n);
                    if (ps.Length > 0) return true;
                }
                catch { }
                finally { if (ps != null) foreach (Process p in ps) p.Dispose(); }
            }
            return false;
        }

        // Satu timer sekali jalan ke batas jam berikutnya (bukan polling).
        static void ScheduleBoundary()
        {
            if (boundary != null) boundary.Stop();
            TimeSpan a, b;
            if (!TryTime(Settings.AwakeFrom, out a) || !TryTime(Settings.AwakeTo, out b) || a == b) return;
            DateTime now = DateTime.Now, next = DateTime.MaxValue;
            foreach (TimeSpan t in new[] { a, b })
            {
                DateTime c = now.Date + t;
                if (c <= now) c = c.AddDays(1);
                if (c < next) next = c;
            }
            double ms = Math.Max(1000, Math.Min(int.MaxValue - 1, (next - now).TotalMilliseconds + 500));
            if (boundary == null)
            {
                boundary = new Timer();
                boundary.Tick += delegate { boundary.Stop(); Apply(); };
            }
            boundary.Interval = (int)ms;
            boundary.Start();
        }

        // Menahan atau melepas power request sesuai sumber yang aktif.
        static void Sync()
        {
            bool want = mode >= 0 || rulesOn;
            if (want && req == IntPtr.Zero) Hold();
            else if (!want && req != IntPtr.Zero) Release();
        }

        static void Hold()
        {
            try
            {
                reasonStr = Marshal.StringToHGlobalUni("wiios: jaga layar menyala");
                REASON_CONTEXT ctx = new REASON_CONTEXT();
                ctx.Version = 0; ctx.Flags = 1 /* POWER_REQUEST_CONTEXT_SIMPLE_STRING */; ctx.Reason = reasonStr;
                req = PowerCreateRequest(ref ctx);
                if (req == IntPtr.Zero || req == (IntPtr)(-1)) { req = IntPtr.Zero; FreeReason(); return; }
                PowerSetRequest(req, RequestDisplay);
                PowerSetRequest(req, RequestSystem);
            }
            catch (Exception ex) { Program.Log(ex); req = IntPtr.Zero; FreeReason(); }
        }

        static void Release()
        {
            try
            {
                PowerClearRequest(req, RequestDisplay);
                PowerClearRequest(req, RequestSystem);
                Native.CloseHandle(req);
            }
            catch (Exception ex) { Program.Log(ex); }
            req = IntPtr.Zero;
            FreeReason();
        }

        static void FreeReason() { if (reasonStr != IntPtr.Zero) { Marshal.FreeHGlobal(reasonStr); reasonStr = IntPtr.Zero; } }
    }
}
