using System;
using System.Collections.Generic;

namespace Wiios
{
    // Pindah langsung ke app berikutnya / sebelumnya tanpa menampilkan pilihan (docs\keamanan\pindah-app.md).
    // Dipicu pintasan keyboard (RegisterHotKey), yang bisa dipasangkan ke gestur geser tiga jari lewat "Pintasan khusus" di
    // pengaturan touchpad Windows: wiios tidak membaca touchpad. Urutan tetap (bukan terakhir dipakai) seperti urutan Space di macOS, per jendela (bukan per app):
    // jendela diurutkan menurut HWND-nya, yang naik menurut waktu pembuatan jendela dan tidak berubah saat fokus berpindah.
    internal static class AppStep
    {
        public static void Step(int dir)
        {
            if (!Settings.StepKeys) return;
            List<IntPtr> wins = new List<IntPtr>();
            foreach (WinGroup g in WindowTracker.Groups()) wins.AddRange(g.Windows);
            int n = wins.Count;
            if (n < 2) return;
            SeedOrder(wins);
            wins.Sort(delegate (IntPtr a, IntPtr b) { return order.IndexOf(a.ToInt64()).CompareTo(order.IndexOf(b.ToInt64())); });
            IntPtr fg = Native.GetForegroundWindow();
            int cur = wins.IndexOf(fg);
            if (cur < 0)
            {   // fokus di jendela anak/popup: cari jendela induknya
                IntPtr root = Native.GetAncestor(fg, 2u);
                cur = wins.IndexOf(root);
            }
            int next = cur < 0 ? (dir > 0 ? 0 : n - 1) : ((cur + dir) % n + n) % n;
            IntPtr target = wins[next];   // bila diminimalkan: dipulihkan
            WindowTracker.Activate(target);
            string name = "";
            try { name = Names.ForWindow(target); } catch { }
            Program.PeekNotch(name.Length == 0 ? "Aplikasi" : name, (next + 1) + " / " + n);
        }

        // Urutan jendela diingat selama wiios berjalan: tiap jendela (juga beberapa jendela dari app yang sama, mis. banyak jendela
        // Antigravity atau Chrome) punya satu posisi. Jendela baru masuk di ujung kanan; yang sudah tertutup dibuang.
        static readonly List<long> order = new List<long>();

        static void SeedOrder(List<IntPtr> wins)
        {
            HashSet<long> live = new HashSet<long>();
            foreach (IntPtr h in wins) live.Add(h.ToInt64());
            order.RemoveAll(delegate (long k) { return !live.Contains(k); });
            List<long> fresh = new List<long>();
            foreach (long k in live) if (!order.Contains(k)) fresh.Add(k);
            fresh.Sort();   // HWND naik menurut waktu pembuatan jendela
            order.AddRange(fresh);
        }
    }
}
