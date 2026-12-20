using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;

namespace Wiios
{
    internal sealed class WinGroup
    {
        public string Exe, Aumid, Key;
        public readonly List<IntPtr> Windows = new List<IntPtr>();
    }

    // Membaca daftar jendela aplikasi (seperti Alt+Tab) dan mengelompokkannya per aplikasi.
    internal static class WindowTracker
    {
        static readonly Dictionary<IntPtr, string[]> cache = new Dictionary<IntPtr, string[]>();
        static readonly int selfPid = Process.GetCurrentProcess().Id;
        static readonly HashSet<string> skipClasses = new HashSet<string>
        {
            "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
            "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame", "TopLevelWindowForOverflowXamlIsland"
        };

        public static List<WinGroup> Groups()
        {
            List<WinGroup> list = new List<WinGroup>();
            Dictionary<string, WinGroup> byKey = new Dictionary<string, WinGroup>(StringComparer.OrdinalIgnoreCase);
            HashSet<IntPtr> seen = new HashSet<IntPtr>();
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (!IsAppWindow(h)) return true;
                seen.Add(h);
                string[] info = InfoFor(h);
                if (info == null) return true;
                string key = info[1] ?? info[0] ?? ("hwnd:" + h.ToInt64());
                WinGroup g;
                if (!byKey.TryGetValue(key, out g))
                {
                    g = new WinGroup(); g.Exe = info[0]; g.Aumid = info[1]; g.Key = key;
                    byKey[key] = g; list.Add(g);
                }
                g.Windows.Add(h);
                return true;
            }, IntPtr.Zero);
            foreach (IntPtr stale in cache.Keys.Where(k => !seen.Contains(k)).ToList()) cache.Remove(stale);
            return list;
        }

        public static bool IsAppWindow(IntPtr h)
        {
            if (!Native.IsWindowVisible(h)) return false;
            int ex = Native.GetWindowLong(h, Native.GWL_EXSTYLE);
            if ((ex & Native.WS_EX_APPWINDOW) == 0)
            {
                if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return false;
                if ((ex & Native.WS_EX_TOOLWINDOW) != 0) return false;
                if ((ex & Native.WS_EX_NOACTIVATE) != 0) return false;
            }
            int cloaked;
            if (Native.DwmGetWindowAttribute(h, 14, out cloaked, 4) == 0 && cloaked != 0) return false;
            if (Native.GetWindowTextLength(h) == 0) return false;
            if (skipClasses.Contains(ClassName(h))) return false;
            if (IsGhost(h, ex)) return false;
            return true;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool GetLayeredWindowAttributes(IntPtr h, out uint key, out byte alpha, out uint flags);

        // Jendela "hantu": terlihat menurut Windows tapi tidak tampak di layar (transparan penuh, sangat kecil,
        // atau di luar semua monitor). Beberapa launcher game meninggalkan jendela seperti ini saat sembunyi ke tray;
        // kalau dianggap jendela app, klik di Dock hanya "mengaktifkan" sesuatu yang tidak kelihatan.
        static bool IsGhost(IntPtr h, int ex)
        {
            if (Native.IsIconic(h)) return false;   // jendela yang di-minimize tetap jendela app
            Native.RECT r;
            if (!Native.GetWindowRect(h, out r)) return true;
            if (r.Right - r.Left < 40 || r.Bottom - r.Top < 40) return true;
            System.Drawing.Rectangle wr = System.Drawing.Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
            bool onScreen = false;
            foreach (System.Drawing.Rectangle sb in ScreenBounds())
                if (sb.IntersectsWith(wr)) { onScreen = true; break; }
            if (!onScreen) return true;
            if ((ex & Native.WS_EX_LAYERED) != 0)
            {
                uint key, flags; byte alpha;
                if (GetLayeredWindowAttributes(h, out key, out alpha, out flags) && (flags & 0x2) != 0 && alpha == 0) return true;
            }
            return false;
        }

        // Batas monitor disimpan (Screen.AllScreens membuat objek baru tiap panggilan, dan ini dipanggil per jendela).
        static System.Drawing.Rectangle[] screens;
        public static void ScreensChanged() { screens = null; }
        static System.Drawing.Rectangle[] ScreenBounds()
        {
            if (screens == null)
            {
                System.Windows.Forms.Screen[] all = System.Windows.Forms.Screen.AllScreens;
                screens = new System.Drawing.Rectangle[all.Length];
                for (int i = 0; i < all.Length; i++) screens[i] = all[i].Bounds;
            }
            return screens;
        }

        public static bool IsKnown(IntPtr h) { return cache.ContainsKey(h); }

        // [0] = path exe, [1] = AppUserModelID (boleh null). null jika jendela milik wiios sendiri.
        public static string[] InfoFor(IntPtr h)
        {
            string[] info;
            if (cache.TryGetValue(h, out info)) return info;
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == selfPid) return null;
            info = new[] { ExePath(pid), WindowAumid(h) ?? ProcessAumid(pid) };
            cache[h] = info;
            return info;
        }

        public static bool IsPackagedExe(string exe)
        {
            return exe.EndsWith(@"\ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase)
                || exe.IndexOf(@"\WindowsApps\", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Cara meluncurkan ulang aplikasi pemilik jendela ini.
        public static string LaunchFor(string exe, string aumid, IntPtr h)
        {
            if (aumid != null && (exe == null || IsPackagedExe(exe))) return "aumid:" + aumid;
            if (exe != null) return exe;
            return "hwnd:" + h.ToInt64();
        }

        public static string ClassName(IntPtr h)
        {
            StringBuilder sb = new StringBuilder(256);
            Native.GetClassName(h, sb, sb.Capacity);
            return sb.ToString();
        }

        public static string Title(IntPtr h)
        {
            int len = Native.GetWindowTextLength(h);
            if (len <= 0) return "";
            StringBuilder sb = new StringBuilder(len + 1);
            Native.GetWindowText(h, sb, sb.Capacity);
            return sb.ToString();
        }

        static string ExePath(int pid)
        {
            IntPtr hp = Native.OpenProcess(0x1000, false, pid);
            if (hp == IntPtr.Zero) return null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageName(hp, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { Native.CloseHandle(hp); }
        }

        static string ProcessAumid(int pid)
        {
            IntPtr hp = Native.OpenProcess(0x1000, false, pid);
            if (hp == IntPtr.Zero) return null;
            try
            {
                int len = 512;
                StringBuilder sb = new StringBuilder(len);
                return Native.GetApplicationUserModelId(hp, ref len, sb) == 0 ? sb.ToString() : null;
            }
            catch { return null; }
            finally { Native.CloseHandle(hp); }
        }

        static Guid IID_IPropertyStore = new Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99");

        static string WindowAumid(IntPtr h)
        {
            Native.IPropertyStore ps = null;
            try
            {
                if (Native.SHGetPropertyStoreForWindow(h, ref IID_IPropertyStore, out ps) != 0 || ps == null) return null;
                Native.PROPERTYKEY key = new Native.PROPERTYKEY();
                key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"); key.pid = 5;
                Native.PROPVARIANT pv;
                if (ps.GetValue(ref key, out pv) != 0) return null;
                string s = pv.vt == 31 ? System.Runtime.InteropServices.Marshal.PtrToStringUni(pv.p) : null;
                Native.PropVariantClear(ref pv);
                return string.IsNullOrEmpty(s) ? null : s;
            }
            catch { return null; }
            finally { if (ps != null) System.Runtime.InteropServices.Marshal.ReleaseComObject(ps); }
        }

        public static void Activate(IntPtr h)
        {
            if (h == IntPtr.Zero || !Native.IsWindow(h)) return;
            // Versi async: aplikasi yang sedang "Not Responding" tidak ikut membuat dock & menu bar macet.
            if (Native.IsIconic(h)) Native.ShowWindowAsync(h, Native.SW_RESTORE);
            Native.mouse_event(0x0001, 0, 0, 0, IntPtr.Zero);   // input terakhir milik wiios = boleh memindah fokus
            // Dock tidak pernah mengambil fokus, jadi Windows sering menolak SetForegroundWindow biasa
            // (jendela hanya berkedip). Sambungkan input thread ke jendela yang sedang aktif dulu, baru pindahkan fokus.
            int pid;
            IntPtr fgw = Native.GetForegroundWindow();
            uint fgThread = Native.GetWindowThreadProcessId(fgw, out pid);
            uint me = Native.GetCurrentThreadId();
            bool attach = fgThread != 0 && fgThread != me && !Native.IsHungAppWindow(fgw);
            if (attach) Native.AttachThreadInput(me, fgThread, true);
            Native.SetForegroundWindow(h);   // sekaligus membawa jendela ke depan
            if (attach) Native.AttachThreadInput(me, fgThread, false);
        }
    }
}
