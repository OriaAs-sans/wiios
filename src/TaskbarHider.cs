using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Wiios
{
    // Menyembunyikan taskbar utama selama wiios berjalan, dan mengembalikannya saat keluar.
    // Yang diubah hanya: pengaturan "auto-hide taskbar" (status aslinya dicatat dulu) dan visibilitas
    // jendela taskbar utama (tidak permanen: restart explorer juga memunculkannya lagi).
    // Taskbar monitor lain dibiarkan, kecuali "Di semua monitor" menyala (Dock wiios juga ada di sana).
    internal static class TaskbarHider
    {
        static bool active;

        public static void Hide()
        {
            // Status asli dicatat hanya saat taskbar belum disembunyikan wiios (bukan setelah wiios mati paksa,
            // karena saat itu auto-hide yang terbaca adalah buatan wiios sendiri).
            if (!Settings.TaskbarHiddenByWiios || Settings.OrigAutohide < 0)
            {
                Settings.OrigAutohide = IsAutoHide() ? 1 : 0;
                Settings.TaskbarHiddenByWiios = true;
                Settings.Save();
            }
            SetAutoHide(true);
            active = true;
            HideNow();
            TrayHost.Apply();   // ikon tray di menu bar (eksperimen), bila dinyalakan
        }

        public static bool Active { get { return active; } }

        // Dipanggil hook saat explorer menampilkan jendela (mis. setelah Start dibuka).
        public static void OnShown(IntPtr h)
        {
            if (active && !peeking && h != IntPtr.Zero && h == TrayHost.ExplorerTray()) { HideNow(); TrayHost.EnsureFirst(false); }
            else if (active && !peeking && h != IntPtr.Zero && Settings.AllMonitors && WindowTracker.ClassName(h) == "Shell_SecondaryTrayWnd") HideNow();
        }

        // Tombol tray di menu bar: munculkan taskbar sebentar dengan area ikon tray terfokus (Win+B),
        // lalu sembunyikan lagi setelah fokus pindah ke tempat lain. Timer hanya hidup selama mengintip.
        static bool peeking;
        static System.Windows.Forms.Timer peekTimer;
        static DateTime peekStart, lastTrayFocus;

        public static void PeekTray()
        {
            IntPtr tray = TrayHost.ExplorerTray();
            if (tray == IntPtr.Zero) return;
            peeking = true;
            peekStart = lastTrayFocus = DateTime.Now;
            Native.ShowWindowAsync(tray, Native.SW_SHOWNA);
            KeyInput.Win(0x42); // Win+B: fokus ke area ikon tray
            if (peekTimer == null)
            {
                peekTimer = new System.Windows.Forms.Timer();
                peekTimer.Interval = 500;
                peekTimer.Tick += delegate { CheckPeek(); };
            }
            peekTimer.Start();
        }

        static void CheckPeek()
        {
            string cls = WindowTracker.ClassName(Native.GetForegroundWindow());
            // Masih dipakai kalau: menu/overflow tray terbuka, atau kursor masih di atas taskbar.
            bool popup = cls == "TopLevelWindowForOverflowXamlIsland" || cls == "NotifyIconOverflowWindow"
                || cls == "Xaml_WindowedPopupClass" || cls == "#32768";
            bool cursorOnBar = false;
            IntPtr tray = TrayHost.ExplorerTray();
            Native.RECT r; Native.POINT c;
            if (tray != IntPtr.Zero && Native.GetWindowRect(tray, out r) && Native.GetCursorPos(out c))
                cursorOnBar = c.X >= r.Left && c.X < r.Right && c.Y >= r.Top - 2 && c.Y < r.Bottom;
            bool onTray = popup || cursorOnBar;
            if (onTray) lastTrayFocus = DateTime.Now;
            bool done = (DateTime.Now - lastTrayFocus).TotalMilliseconds > 1200 || (DateTime.Now - peekStart).TotalSeconds > 30;
            if (!done) return;
            peekTimer.Stop();
            peeking = false;
            if (active) HideNow();
        }

        static void HideNow()
        {
            IntPtr h = TrayHost.ExplorerTray();
            if (h != IntPtr.Zero && Native.IsWindowVisible(h)) Native.ShowWindowAsync(h, Native.SW_HIDE);
            if (Settings.AllMonitors)
                foreach (IntPtr t in TrayWindows()) if (t != h && Native.IsWindowVisible(t)) { Native.ShowWindowAsync(t, Native.SW_HIDE); secondaryHidden = true; }
        }

        static bool secondaryHidden;   // taskbar monitor lain disembunyikan wiios (hanya saat "Di semua monitor")

        // "Di semua monitor" dinyalakan/dimatikan saat taskbar sedang disembunyikan: taskbar monitor lain ikut/batal.
        public static void SyncSecondary()
        {
            if (!active || peeking) return;
            if (Settings.AllMonitors) { HideNow(); return; }
            if (!secondaryHidden) return;
            secondaryHidden = false;
            IntPtr main = TrayHost.ExplorerTray();
            foreach (IntPtr t in TrayWindows()) if (t != main && !Native.IsWindowVisible(t)) Native.ShowWindowAsync(t, Native.SW_SHOWNA);
        }

        public static void Restore()
        {
            bool wasHidden = active || Settings.TaskbarHiddenByWiios;
            active = false;
            TrayHost.Apply();   // ikon tray kembali ke taskbar Explorer
            foreach (IntPtr h in TrayWindows()) Native.ShowWindowAsync(h, Native.SW_SHOWNA);
            if (!wasHidden) return;   // wiios tidak pernah mengubah auto-hide: jangan sentuh pengaturan pengguna
            // Status asli dikembalikan; penanda "disembunyikan wiios" dihapus supaya start berikutnya mencatat ulang
            // status asli yang benar (kalau pengguna mengubah auto-hide sendiri di antaranya).
            if (Settings.OrigAutohide >= 0) SetAutoHide(Settings.OrigAutohide == 1);
            if (Settings.TaskbarHiddenByWiios) { Settings.TaskbarHiddenByWiios = false; Settings.Save(); }
        }

        static List<IntPtr> TrayWindows()
        {
            List<IntPtr> list = new List<IntPtr>();
            IntPtr main = TrayHost.ExplorerTray();
            if (main != IntPtr.Zero) list.Add(main);
            IntPtr h = IntPtr.Zero;
            while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero) list.Add(h);
            return list;
        }

        static Native.APPBARDATA Data()
        {
            Native.APPBARDATA d = new Native.APPBARDATA();
            d.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            d.hWnd = TrayHost.ExplorerTray();
            return d;
        }

        static bool IsAutoHide()
        {
            Native.APPBARDATA d = Data();
            return (Native.SHAppBarMessage(Native.ABM_GETSTATE, ref d).ToInt64() & Native.ABS_AUTOHIDE) != 0;
        }

        static void SetAutoHide(bool on)
        {
            Native.APPBARDATA d = Data();
            d.lParam = (IntPtr)(on ? Native.ABS_AUTOHIDE : Native.ABS_ALWAYSONTOP);
            Native.SHAppBarMessage(Native.ABM_SETSTATE, ref d);
        }
    }
}
