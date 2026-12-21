using System;
using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Wiios
{
    // Warna mengikuti mode terang/gelap Windows.
    internal static class Theme
    {
        public static bool Dark;

        public static void Refresh()
        {
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = k == null ? null : k.GetValue("AppsUseLightTheme");
                    Dark = v is int && (int)v == 0;
                }
            }
            catch { Dark = false; }
            try { Native.SetPreferredAppMode(Dark ? 2 : 3); Native.FlushMenuThemes(); } catch { }
            accent = ReadAccent();
        }

        static Color accent = Color.Empty;

        public static void AllowDarkMenus(IntPtr h)
        {
            try { Native.AllowDarkModeForWindow(h, true); } catch { }
        }

        // Blur di belakang jendela (API yang sama dipakai banyak aplikasi untuk efek kaca).
        public static void EnableBlur(IntPtr h) { EnableBlur(h, true); }

        // on = false: matikan blur (gaya menu bar transparan / mengambang).
        public static void EnableBlur(IntPtr h, bool on)
        {
            try
            {
                Native.ACCENT_POLICY ap = new Native.ACCENT_POLICY();
                ap.AccentState = on ? 3 : 0; // ACCENT_ENABLE_BLURBEHIND / ACCENT_DISABLED
                int size = Marshal.SizeOf(typeof(Native.ACCENT_POLICY));
                IntPtr p = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.StructureToPtr(ap, p, false);
                    Native.WINCOMPATTRDATA d = new Native.WINCOMPATTRDATA();
                    d.Attribute = 19; d.Data = p; d.SizeOfData = size;
                    Native.SetWindowCompositionAttribute(h, ref d);
                }
                finally { Marshal.FreeHGlobal(p); }
            }
            catch { }
        }

        // Warna aksen Windows (dipakai untuk baris terpilih di pencarian).
        // Disimpan: dipakai berkali-kali tiap frame animasi; membaca registry tiap kali boros CPU.
        // Diperbarui oleh Refresh() saat pengaturan Windows berubah.
        public static Color Accent { get { if (accent.IsEmpty) accent = ReadAccent(); return accent; } }

        static Color ReadAccent()
        {
            {
                try
                {
                    // Palet aksen Windows: entri ke-3 = warna aksen dasar yang dipilih pengguna.
                    using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Accent"))
                    {
                        byte[] p = k == null ? null : k.GetValue("AccentPalette") as byte[];
                        if (p != null && p.Length >= 16) return Color.FromArgb(255, p[12], p[13], p[14]);
                    }
                }
                catch { }
                try
                {
                    uint c; bool opaque;
                    if (Native.DwmGetColorizationColor(out c, out opaque) == 0)
                        return Color.FromArgb(255, (int)((c >> 16) & 0xFF), (int)((c >> 8) & 0xFF), (int)(c & 0xFF));
                }
                catch { }
                return Color.FromArgb(255, 0, 103, 192);
            }
        }

        public static Color Bar { get { return Dark ? Color.FromArgb(170, 24, 24, 26) : Color.FromArgb(175, 244, 244, 246); } }
        public static Color BarSolid { get { return Dark ? Color.FromArgb(255, 32, 32, 34) : Color.FromArgb(255, 240, 240, 242); } }
        public static Color Text { get { return Dark ? Color.FromArgb(245, 255, 255, 255) : Color.FromArgb(235, 18, 18, 20); } }
        public static Color Hover { get { return Dark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0); } }
        public static Color Pressed { get { return Dark ? Color.FromArgb(72, 255, 255, 255) : Color.FromArgb(52, 0, 0, 0); } }
        // Dock: cukup pekat (tanpa blur di belakangnya, latar tembus pandang terlihat kotor di wallpaper ramai).
        public static Color DockBg { get { return Dark ? Color.FromArgb(214, 28, 28, 30) : Color.FromArgb(214, 242, 242, 242); } }
        public static Color DockBorder { get { return Dark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0); } }
        public static Color DockHighlight { get { return Dark ? Color.FromArgb(18, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255); } }
        static readonly int[] dockShadowDark = new int[] { 60, 34, 14 };
        static readonly int[] dockShadowLight = new int[] { 34, 20, 8 };
        public static int[] DockShadow { get { return Dark ? dockShadowDark : dockShadowLight; } }
        public static Color Dot { get { return Dark ? Color.FromArgb(204, 255, 255, 255) : Color.FromArgb(178, 0, 0, 0); } }
        public static Color Sep { get { return Dark ? Color.FromArgb(56, 255, 255, 255) : Color.FromArgb(46, 0, 0, 0); } }
        public static Color TipBg { get { return Dark ? Color.FromArgb(235, 44, 44, 48) : Color.FromArgb(240, 250, 250, 252); } }
        public static Color TipBorder { get { return Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0); } }
    }
}
