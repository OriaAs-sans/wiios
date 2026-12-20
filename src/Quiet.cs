using System;
using System.Runtime.InteropServices;

namespace Wiios
{
    // Mode senyap otomatis (docs\keamanan\mode-senyap.md). Hanya MEMBACA status Windows:
    // - Active: app layar penuh / game / presentasi / "jangan ganggu" -> notch tidak mengintip, Dock tidak memantul,
    //   gelombang dan efek jendela berhenti, hook mouse tidak dipasang.
    // - Lite: Penghemat baterai Windows menyala -> zoom Dock, genie, dan gelombang notch dimatikan sementara.
    // Tanpa timer: nilai dibaca malas (cache 1 dtk) dan diperiksa ulang saat jendela aktif berganti atau daya berubah.
    internal static class Quiet
    {
        [StructLayout(LayoutKind.Sequential)]
        struct SYSTEM_POWER_STATUS
        {
            public byte ACLineStatus, BatteryFlag, BatteryLifePercent, SystemStatusFlag;
            public int BatteryLifeTime, BatteryFullLifeTime;
        }

        [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS s);

        static bool silent, saver, full;
        static int lastRead = int.MinValue;
        public static event Action Changed;

        static void Refresh()
        {
            int now = Environment.TickCount;
            if (unchecked(now - lastRead) < 1000 && lastRead != int.MinValue) return;
            lastRead = now;
            bool s = false, p = false, f = false;
            try
            {
                int q;
                // 2 layar penuh, 3 game Direct3D layar penuh, 4 presentasi, 6 jangan ganggu, 7 app UWP layar penuh
                if (Native.SHQueryUserNotificationState(out q) == 0) { s = q == 2 || q == 3 || q == 4 || q == 6 || q == 7; f = q == 2 || q == 3 || q == 7; }
                SYSTEM_POWER_STATUS ps;
                if (GetSystemPowerStatus(out ps)) p = (ps.SystemStatusFlag & 1) != 0;   // 1 = Penghemat baterai menyala
            }
            catch { }
            bool changed = s != silent || p != saver;
            full = f;
            silent = s; saver = p;
            if (changed && Changed != null) { try { Changed(); } catch (Exception ex) { Program.Log(ex); } }
        }

        public static bool Active { get { if (!Settings.QuietAuto) return false; Refresh(); return silent; } }
        // Layar penuh / game saja (bukan presentasi atau Jangan ganggu): tempat overlay tidak boleh muncul.
        public static bool FullScreen { get { if (!Settings.QuietAuto) return false; Refresh(); return full; } }
        public static bool Lite { get { if (!Settings.QuietPower) return false; Refresh(); return saver; } }

        // Dipanggil saat jendela aktif berganti, daya berubah, atau pengaturan diubah.
        public static void Check() { lastRead = int.MinValue; Refresh(); }
    }
}
