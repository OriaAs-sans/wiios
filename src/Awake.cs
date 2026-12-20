using System;
using System.Windows.Forms;

namespace Wiios
{
    // Jaga layar menyala. Status SetThreadExecutionState berlaku per thread, jadi selalu dipanggil dari thread UI
    // proses utama (hidup selama wiios berjalan). Statis supaya tetap aktif walau panel Pusat Kontrol ditutup/dibuang.
    internal static class Awake
    {
        public static readonly int[] Minutes = { 30, 60, 120, 0 };   // 0 = sampai dimatikan
        public static readonly string[] Labels = { "30 mnt", "1 jam", "2 jam", "Terus" };
        const uint ES_CONTINUOUS = 0x80000000, ES_SYSTEM_REQUIRED = 0x1, ES_DISPLAY_REQUIRED = 0x2;

        static Timer end;
        static int mode = -1;
        static DateTime until;

        public static int Mode { get { return mode; } }
        public static bool Active { get { return mode >= 0; } }

        public static string Status
        {
            get
            {
                if (mode < 0) return "Mati";
                if (Minutes[mode] == 0) return "Aktif";
                return "Aktif sampai " + until.ToString("HH'.'mm");
            }
        }

        public static void Start(int index)
        {
            if (index < 0 || index >= Minutes.Length) return;
            Native.SetThreadExecutionState(ES_CONTINUOUS | ES_DISPLAY_REQUIRED | ES_SYSTEM_REQUIRED);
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
        }

        public static void Stop()
        {
            if (end != null) end.Stop();
            if (mode >= 0) Native.SetThreadExecutionState(ES_CONTINUOUS);
            mode = -1;
        }
    }
}
