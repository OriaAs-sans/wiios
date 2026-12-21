using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Intip notch untuk Caps Lock dan Num Lock (docs\keamanan\intip-kunci-pesawat.md). Opt-in, bawaan MATI.
    // Windows tidak mengirim event untuk ini dan hook keyboard dilarang, jadi satu-satunya jalan adalah membaca BIT TOGGLE dua tombol
    // kunci secara berkala. Hanya dua kode konstan (Caps Lock, Num Lock) dan hanya status nyala/mati, bukan apakah tombol ditekan;
    // tidak ada tombol lain, tidak ada penyimpanan, tidak ada log. Timer berhenti saat mode senyap.
    internal static class LockWatch
    {
        [DllImport("user32.dll")] static extern short GetKeyState(int vk);

        const int VkCapital = 0x14, VkNumLock = 0x90;   // satu-satunya dua kode yang pernah dibaca

        static Timer timer;
        static int last = -1;   // bit 0 = Caps Lock, bit 1 = Num Lock; -1 = belum dibaca

        public static void Apply()
        {
            bool want = Settings.NotchLocks && Settings.ShowNotch;
            if (want)
            {
                if (timer == null)
                {
                    timer = new Timer();
                    timer.Interval = 300;
                    timer.Tick += delegate { Tick(); };
                }
                if (!timer.Enabled) { last = -1; timer.Start(); }
            }
            else if (timer != null) { timer.Stop(); last = -1; }
        }

        static void Tick()
        {
            if (Quiet.Active) { last = -1; return; }   // game / layar penuh: tidak membaca, dan tidak mengintip saat kembali
            int cur = (GetKeyState(VkCapital) & 1) | ((GetKeyState(VkNumLock) & 1) << 1);
            if (last < 0) { last = cur; return; }   // pembacaan pertama: bukan perubahan
            int ch = cur ^ last;
            last = cur;
            if ((ch & 1) != 0) Program.PeekNotch("Caps Lock", (cur & 1) != 0 ? "Aktif" : "Mati");
            if ((ch & 2) != 0) Program.PeekNotch("Num Lock", (cur & 2) != 0 ? "Aktif" : "Mati");
        }
    }
}
