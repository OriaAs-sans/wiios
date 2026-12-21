using System;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Panel wiios tidak tampil di tangkap layar dan screen share (docs\keamanan\sembunyi-tangkap-layar.md).
    // SetWindowDisplayAffinity hanya berlaku untuk jendela milik proses ini.
    internal static class CaptureGuard
    {
        [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr h, uint affinity);

        const uint WDA_NONE = 0, WDA_EXCLUDEFROMCAPTURE = 0x11;

        [DllImport("user32.dll")] static extern bool GetWindowDisplayAffinity(IntPtr h, out uint affinity);

        static bool warned;

        // Terapkan lalu baca balik: bila Windows menolak (atau diam-diam mengabaikan), pengguna diberi tahu SEKALI,
        // supaya tidak mengira panel sudah tersembunyi dari screen share.
        public static void Set(IntPtr h, bool hide) { Set(h, hide, true); }

        // warn = false: jendela bantu internal (pemilih warna, pemilih kotak) yang selalu dikecualikan; kegagalannya tidak perlu peringatan.
        public static void Set(IntPtr h, bool hide, bool warn)
        {
            if (h == IntPtr.Zero) return;
            bool ok = false;
            try
            {
                uint want = hide ? WDA_EXCLUDEFROMCAPTURE : WDA_NONE, got;
                ok = SetWindowDisplayAffinity(h, want) && GetWindowDisplayAffinity(h, out got) && got == want;
            }
            catch { ok = false; }
            if (!ok && hide && warn && !warned)
            {
                warned = true;
                Program.Log(new InvalidOperationException("SetWindowDisplayAffinity gagal atau diabaikan Windows untuk jendela wiios."));
                Timer t = new Timer();
                t.Interval = 800;   // di luar pembuatan jendela
                t.Tick += delegate
                {
                    t.Stop(); t.Dispose();
                    MessageBox.Show("Windows di PC ini tidak mau menyembunyikan panel wiios dari tangkap layar dan screen share, jadi pencarian, clipboard, dan notch TETAP terlihat saat direkam atau dibagikan.\n\nMatikan berbagi layar saat memakai panel itu, atau matikan opsi ini di Pengaturan > Fokus & daya.",
                        "wiios", MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
                };
                t.Start();
            }
        }

        // Pengaturan berubah: terapkan ke semua jendela wiios yang sedang terbuka.
        public static void ApplyAll()
        {
            System.Collections.Generic.List<Form> open = new System.Collections.Generic.List<Form>();
            foreach (Form f0 in Application.OpenForms) open.Add(f0);
            foreach (Form f in open)
            {
                AlphaWindow a = f as AlphaWindow;
                if (a != null) a.ApplyCapture();
            }
        }
    }
}
