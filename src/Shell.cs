using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;

namespace Wiios
{
    // Ikon, nama, dan peluncuran aplikasi lewat Shell Windows.
    internal static class Shell
    {
        public const string RecycleBin = "::{645FF040-5081-101B-9F08-00AA002F954E}";
        static Guid IID_IShellItem = new Guid("43826d1e-e718-42ee-bc55-a1e261c37bfe");

        public static string ParsingFor(string launch)
        {
            if (launch == "trash") return RecycleBin;
            if (launch.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase)) return @"shell:AppsFolder\" + launch.Substring(6);
            return launch;
        }

        public static Native.IShellItem Item(string parsing)
        {
            try
            {
                Native.IShellItem it;
                int hr = Native.SHCreateItemFromParsingName(parsing, IntPtr.Zero, ref IID_IShellItem, out it);
                return hr == 0 ? it : null;
            }
            catch { return null; }
        }

        public static bool Exists(string parsing)
        {
            Native.IShellItem it = Item(parsing);
            if (it == null) return false;
            Marshal.ReleaseComObject(it);
            return true;
        }

        public static string DisplayName(string parsing)
        {
            Native.IShellItem it = Item(parsing);
            if (it == null) return null;
            try { return NameOf(it, 0); }
            finally { Marshal.ReleaseComObject(it); }
        }

        // sigdn 0 = nama tampilan; 0x80018001 = nama parsing relatif (mis. AUMID di AppsFolder)
        public static string NameOf(Native.IShellItem it, uint sigdn)
        {
            IntPtr p;
            if (it.GetDisplayName(sigdn, out p) != 0 || p == IntPtr.Zero) return null;
            string s = Marshal.PtrToStringUni(p);
            Marshal.FreeCoTaskMem(p);
            return s;
        }

        public static Bitmap Image(string parsing, int px)
        {
            Native.IShellItem it = Item(parsing);
            if (it == null) return null;
            try
            {
                Native.IShellItemImageFactory f = it as Native.IShellItemImageFactory;
                if (f == null) return null;
                Native.SIZE sz; sz.cx = px; sz.cy = px;
                IntPtr hbm;
                if (f.GetImage(sz, 0x4 /* SIIGBF_ICONONLY */, out hbm) != 0 || hbm == IntPtr.Zero) return null;
                try { return FromHBitmap(hbm); }
                finally { Native.DeleteObject(hbm); }
            }
            catch { return null; }
            finally { Marshal.ReleaseComObject(it); }
        }

        // Salin HBITMAP 32-bit beserta alpha-nya (Image.FromHbitmap membuang alpha).
        static Bitmap FromHBitmap(IntPtr hbm)
        {
            Native.DIBSECTION ds = new Native.DIBSECTION();
            Native.GetObjectDib(hbm, Marshal.SizeOf(typeof(Native.DIBSECTION)), ref ds);
            int w = ds.dsBm.bmWidth, h = Math.Abs(ds.dsBm.bmHeight);
            if (ds.dsBm.bmBits == IntPtr.Zero || ds.dsBm.bmBitsPixel != 32 || w <= 0 || h <= 0)
            {
                using (Image tmp = System.Drawing.Image.FromHbitmap(hbm)) return new Bitmap(tmp);
            }
            bool bottomUp = ds.dsBmih.biHeight > 0;
            int rowBytes = w * 4;
            byte[] buf = new byte[rowBytes * h];
            for (int y = 0; y < h; y++)
            {
                int dstRow = bottomUp ? (h - 1 - y) : y;
                Marshal.Copy(IntPtr.Add(ds.dsBm.bmBits, y * ds.dsBm.bmWidthBytes), buf, dstRow * rowBytes, rowBytes);
            }
            bool anyAlpha = false;
            for (int i = 3; i < buf.Length; i += 4) if (buf[i] != 0) { anyAlpha = true; break; }
            if (!anyAlpha) for (int i = 3; i < buf.Length; i += 4) buf[i] = 255;

            Bitmap result = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            BitmapData data = result.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            for (int y = 0; y < h; y++) Marshal.Copy(buf, y * rowBytes, IntPtr.Add(data.Scan0, y * data.Stride), rowBytes);
            result.UnlockBits(data);
            return result;
        }

        public static void Launch(string launch)
        {
            try
            {
                IconCache.ApproveNetwork(launch);   // klik pengguna: ikon pin UNC boleh diambil sekarang
                ProcessStartInfo psi;
                if (launch.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
                {
                    string id = launch.Substring(6);
                    if (!Preset.SafeAumid(id)) return;   // kutip/karakter kontrol: tidak pernah dijadikan argumen
                    // Dikutip: AUMID berspasi/berkoma tetap satu argumen untuk explorer.exe.
                    psi = new ProcessStartInfo("explorer.exe", "\"shell:AppsFolder\\" + id + "\"");
                }
                else
                {
                    psi = new ProcessStartInfo(launch);
                    // shortcut (.lnk) membawa folder kerjanya sendiri
                    if (!Links.IsLink(launch)) { try { psi.WorkingDirectory = Path.GetDirectoryName(launch); } catch { } }
                }
                psi.UseShellExecute = true;
                using (Process.Start(psi)) { }
            }
            catch (Exception ex)
            {
                MessageBox.Show("Gagal membuka " + launch + "\n\n" + ex.Message, "wiios",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
            }
        }

        public static void Open(string target)
        {
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(target);
                psi.UseShellExecute = true;
                using (Process.Start(psi)) { }
            }
            catch { }
        }
    }

    // Pintasan keyboard Windows dikirim dalam satu panggilan SendInput, supaya tombol Win tidak "tersangkut".
    internal static class KeyInput
    {
        public static void Win(ushort vk)
        {
            ushort[] seq = { 0x5B, vk };
            Native.INPUT[] inp = new Native.INPUT[4];
            for (int i = 0; i < 2; i++) { inp[i].type = 1; inp[i].wVk = seq[i]; }
            for (int i = 0; i < 2; i++) { inp[2 + i].type = 1; inp[2 + i].wVk = seq[1 - i]; inp[2 + i].dwFlags = 2; }
            Native.SendInput(4, inp, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.INPUT)));
        }

        // Satu tombol (mis. Win saja untuk membuka Start).
        public static void Tap(ushort vk)
        {
            Native.INPUT[] inp = new Native.INPUT[2];
            inp[0].type = 1; inp[0].wVk = vk;
            inp[1].type = 1; inp[1].wVk = vk; inp[1].dwFlags = 2;
            Native.SendInput(2, inp, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.INPUT)));
        }
    }

    // Tata jendela app lain lewat SetWindowPos (hanya memindah/mengubah ukuran, bukan injeksi).
    internal static class WindowOps
    {
        [DllImport("user32.dll")]
        static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);

        public static void Place(IntPtr h, string mode)
        {
            if (h == IntPtr.Zero || !Native.IsWindow(h)) return;
            if (mode == "full") { Native.ShowWindowAsync(h, Native.SW_MAXIMIZE); return; }
            if (Native.IsHungAppWindow(h)) return;   // aplikasi macet: jangan ikut membuat wiios macet
            if (Native.IsZoomed(h) || Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);   // sinkron: posisi baru harus setelah restore
            Rectangle wa = Screen.FromHandle(h).WorkingArea;   // sudah tanpa menu bar wiios
            Rectangle t;
            if (mode == "left") t = new Rectangle(wa.X, wa.Y, wa.Width / 2, wa.Height);
            else if (mode == "right") t = new Rectangle(wa.X + wa.Width / 2, wa.Y, wa.Width - wa.Width / 2, wa.Height);
            else
            {
                int w = wa.Width * 7 / 10, hh = wa.Height * 8 / 10;
                t = new Rectangle(wa.X + (wa.Width - w) / 2, wa.Y + (wa.Height - hh) / 2, w, hh);
            }
            // Jendela Win11 punya bingkai tak terlihat; koreksi supaya tepi yang terlihat pas dengan target.
            Native.RECT wr, fr;
            int l = 0, tp = 0, r = 0, b = 0;
            if (Native.GetWindowRect(h, out wr) && Native.DwmGetWindowRect(h, 9, out fr, 16) == 0)
            { l = fr.Left - wr.Left; tp = fr.Top - wr.Top; r = wr.Right - fr.Right; b = wr.Bottom - fr.Bottom; }
            SetWindowPos(h, IntPtr.Zero, t.X - l, t.Y - tp, t.Width + l + r, t.Height + tp + b, 0x0004 | 0x0010 | 0x4000); // NOZORDER|NOACTIVATE|ASYNCWINDOWPOS
        }

        public static void MinimizeOthers(List<IntPtr> keep)
        {
            foreach (WinGroup g in WindowTracker.Groups())
                foreach (IntPtr h in g.Windows)
                    if (!keep.Contains(h)) Native.ShowWindowAsync(h, 7); // SW_SHOWMINNOACTIVE
        }
    }

    internal static class Names
    {
        static readonly Dictionary<string, string> cache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        public static string For(string launch, IntPtr hwnd)
        {
            string n;
            if (cache.TryGetValue(launch, out n)) return n;
            n = null;
            if (launch == "trash") n = Shell.DisplayName(Shell.RecycleBin) ?? "Recycle Bin";
            else if (launch.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase)) n = Shell.DisplayName(Shell.ParsingFor(launch));
            else if (Links.IsLink(launch)) n = Path.GetFileNameWithoutExtension(launch);
            else if (launch.StartsWith("\\\\", StringComparison.Ordinal)) { try { n = Path.GetFileNameWithoutExtension(launch); } catch { } }   // UNC: tanpa akses jaringan
            else if (!launch.StartsWith("hwnd:"))
            {
                try
                {
                    FileVersionInfo vi = FileVersionInfo.GetVersionInfo(launch);
                    n = string.IsNullOrWhiteSpace(vi.FileDescription) ? null : vi.FileDescription.Trim();
                }
                catch { }
                if (n == null) { try { n = Path.GetFileNameWithoutExtension(launch); } catch { } }
                if (n == "Windows Explorer") n = "File Explorer";
            }
            if (n == null && hwnd != IntPtr.Zero) n = WindowTracker.Title(hwnd);
            if (string.IsNullOrEmpty(n)) n = "Aplikasi";
            if (!launch.StartsWith("hwnd:")) cache[launch] = n;
            return n;
        }

        public static string ForWindow(IntPtr h)
        {
            string[] info = WindowTracker.InfoFor(h);
            if (info == null) return WindowTracker.Title(h);
            return For(WindowTracker.LaunchFor(info[0], info[1], h), h);
        }
    }

    internal static class IconCache
    {
        static readonly Dictionary<string, Bitmap> cache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);

        static readonly HashSet<string> networkOk = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static bool IsNetwork(string launch) { return launch != null && launch.StartsWith("\\\\", StringComparison.Ordinal); }
        public static void ApproveNetwork(string launch) { if (IsNetwork(launch)) networkOk.Add(launch); }

        public static Bitmap Get(string launch, IntPtr hwnd, int px)
        {
            string key = launch + "@" + px;
            Bitmap b;
            if (cache.TryGetValue(key, out b)) return b;
            int t0;
            if (fallback != null && failedAt.TryGetValue(key, out t0) && unchecked(Environment.TickCount - t0) < 30000) return fallback;
            b = null;
            // Pin jaringan (\\server\...) tidak disentuh sebelum diklik: mengambil ikon = akses jaringan otomatis.
            if (IsNetwork(launch) && !networkOk.Contains(launch))
            {
                if (fallback == null) fallback = SystemIcons.Application.ToBitmap();
                return fallback;
            }
            if (!launch.StartsWith("hwnd:")) b = Shell.Image(Shell.ParsingFor(launch), px);
            if (b == null && hwnd != IntPtr.Zero) b = WindowIcon(hwnd);
            if (b == null)
            {
                // Ikon cadangan bersama: tidak masuk cache per-path (dicoba lagi nanti) dan tidak pernah di-dispose.
                if (fallback == null) fallback = SystemIcons.Application.ToBitmap();
                if (failedAt.Count > 256) failedAt.Clear();
                failedAt[key] = Environment.TickCount;   // jangan dicoba lagi selama 30 detik (hindari SendMessageTimeout berulang)
                return fallback;
            }
            failedAt.Remove(key);
            cache[key] = b;
            return b;
        }

        static Bitmap fallback;
        static readonly Dictionary<string, int> failedAt = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        // Buang ikon berukuran `px` yang tidak dipakai Dock lagi (app ditutup/di-unpin, atau ukuran ikon diganti).
        // 32 & 64 px dipakai bersama pencarian dan folder, jadi dibiarkan.
        public static void PruneSize(int px, ICollection<string> liveLaunches)
        {
            if (px == 32 || px == 64) return;
            string suf = "@" + px;
            HashSet<string> live = new HashSet<string>(liveLaunches, StringComparer.OrdinalIgnoreCase);
            List<string> drop = new List<string>();
            foreach (string k in cache.Keys)
                if (k.EndsWith(suf, StringComparison.Ordinal) && !live.Contains(k.Substring(0, k.Length - suf.Length))) drop.Add(k);
            foreach (string k in drop) { cache[k].Dispose(); cache.Remove(k); }
        }

        // Paksa ikon dibaca ulang (mis. Tempat Sampah setelah dikosongkan).
        public static void Remove(string launch)
        {
            List<string> drop = new List<string>();
            foreach (string k in cache.Keys) if (k.StartsWith(launch + "@", StringComparison.OrdinalIgnoreCase)) drop.Add(k);
            foreach (string k in drop) { cache[k].Dispose(); cache.Remove(k); }
        }

        // Ikon kecil (pencarian, file terbaru, lembar Rapikan) dibuang saat panelnya ditutup lama,
        // supaya cache tidak tumbuh tanpa batas. Ikon Dock dan folder tidak tersentuh.
        public static void DropSmall()
        {
            List<string> drop = new List<string>();
            foreach (string k in cache.Keys) if (k.EndsWith("@32", StringComparison.Ordinal)) drop.Add(k);
            foreach (string k in drop) cache.Remove(k);   // jangan Dispose: TidySheet/notch bisa masih menggambarnya; GC yang membebaskan
        }

        // Buang ikon milik jendela ("hwnd:") yang sudah tidak ada di Dock, supaya memori tidak terus naik.
        public static void PruneWindows(ICollection<string> liveLaunches)
        {
            HashSet<string> live = new HashSet<string>(liveLaunches, StringComparer.OrdinalIgnoreCase);
            List<string> drop = new List<string>();
            foreach (KeyValuePair<string, Bitmap> kv in cache)
            {
                if (!kv.Key.StartsWith("hwnd:")) continue;
                string launch = kv.Key.Substring(0, kv.Key.LastIndexOf('@'));
                if (!live.Contains(launch)) drop.Add(kv.Key);
            }
            foreach (string k in drop) { cache[k].Dispose(); cache.Remove(k); }
        }

        static Bitmap WindowIcon(IntPtr h)
        {
            try
            {
                IntPtr r;
                Native.SendMessageTimeout(h, Native.WM_GETICON, (IntPtr)1, IntPtr.Zero, 2, 100, out r);
                if (r == IntPtr.Zero) Native.SendMessageTimeout(h, Native.WM_GETICON, (IntPtr)2, IntPtr.Zero, 2, 100, out r);
                if (r == IntPtr.Zero) r = Native.GetClassLongPtr(h, -14);
                if (r == IntPtr.Zero) return null;
                using (Icon ic = Icon.FromHandle(r)) return ic.ToBitmap();
            }
            catch { return null; }
        }
    }
}
