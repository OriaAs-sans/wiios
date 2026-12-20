using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Tata beberapa jendela sekaligus (docs\keamanan\tata-jendela.md): dua kolom, tiga, empat, dan "kembalikan ukuran sebelumnya".
    // Hanya memindah dan mengubah ukuran lewat SetWindowPos (seperti WindowOps.Place); kotak lama disimpan di memori saja.
    internal static class WindowArrange
    {
        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] static extern bool SetWindowPlacement(IntPtr h, ref Native.WINDOWPLACEMENT wp);

        const int MaxSaved = 8;
        static readonly Dictionary<IntPtr, Native.WINDOWPLACEMENT> saved = new Dictionary<IntPtr, Native.WINDOWPLACEMENT>();

        public static bool CanUndo { get { return saved.Count > 0; } }

        // mode: "2", "3", "4", atau "undo".
        public static void Run(string mode)
        {
            if (!Settings.ArrangeOn || Quiet.FullScreen) return;
            if (mode == "undo") { Undo(); return; }
            IntPtr fg = Native.GetForegroundWindow();
            Screen scr = WindowTracker.IsAppWindow(fg) ? Screen.FromHandle(fg) : Screen.FromPoint(Cursor.Position);
            List<IntPtr> wins = Candidates(scr, fg, mode == "4" ? 4 : mode == "3" ? 3 : 2);
            if (wins.Count < 2) return;   // satu jendela saja: tidak ada yang ditata
            Rectangle wa = scr.WorkingArea;
            int g = Settings.SnapGap;
            Rectangle[] cells = Cells(mode, wa, wins.Count, g);
            // simpan kotak lama (sekali per jendela, sebelum diubah)
            if (saved.Count + wins.Count > MaxSaved) saved.Clear();   // hanya tata terakhir yang bisa dikembalikan
            for (int i = 0; i < wins.Count && i < cells.Length; i++) Remember(wins[i]);
            for (int i = 0; i < wins.Count && i < cells.Length; i++) PlaceRect(wins[i], cells[i]);
        }

        static Rectangle[] Cells(string mode, Rectangle wa, int n, int gap)
        {
            int w2 = wa.Width / 2, h2 = wa.Height / 2;
            Rectangle l = new Rectangle(wa.X, wa.Y, w2, wa.Height), r = new Rectangle(wa.X + w2, wa.Y, wa.Width - w2, wa.Height);
            Rectangle[] c;
            if (mode == "4" && n >= 4)
                c = new[] { new Rectangle(wa.X, wa.Y, w2, h2), new Rectangle(wa.X + w2, wa.Y, wa.Width - w2, h2),
                            new Rectangle(wa.X, wa.Y + h2, w2, wa.Height - h2), new Rectangle(wa.X + w2, wa.Y + h2, wa.Width - w2, wa.Height - h2) };
            else if (mode == "3" && n >= 3)
                c = new[] { l, new Rectangle(wa.X + w2, wa.Y, wa.Width - w2, h2), new Rectangle(wa.X + w2, wa.Y + h2, wa.Width - w2, wa.Height - h2) };
            else c = new[] { l, r };
            for (int i = 0; i < c.Length; i++) c[i] = Inset(c[i], gap);
            return c;
        }

        internal static Rectangle Inset(Rectangle r, int gap)
        {
            if (gap <= 0 || r.Width <= gap * 2 + 40 || r.Height <= gap * 2 + 40) return r;
            return new Rectangle(r.X + gap, r.Y + gap, r.Width - gap * 2, r.Height - gap * 2);
        }

        // Jendela app yang terlihat (bukan diminimalkan) di monitor yang sama, urutan z dari atas; jendela aktif didahulukan.
        static List<IntPtr> Candidates(Screen scr, IntPtr fg, int max)
        {
            List<IntPtr> list = new List<IntPtr>();
            if (WindowTracker.IsAppWindow(fg) && !Native.IsIconic(fg) && OnScreen(fg, scr)) list.Add(fg);
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                if (list.Count >= max) return false;
                if (h == fg || !WindowTracker.IsAppWindow(h) || Native.IsIconic(h) || Native.IsHungAppWindow(h)) return true;
                if (WindowTracker.InfoFor(h) == null) return true;   // jendela wiios sendiri
                if (OnScreen(h, scr)) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        static bool OnScreen(IntPtr h, Screen scr)
        {
            try { return string.Equals(Screen.FromHandle(h).DeviceName, scr.DeviceName, StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        static void Remember(IntPtr h)
        {
            if (saved.ContainsKey(h)) return;
            Native.WINDOWPLACEMENT wp = new Native.WINDOWPLACEMENT();
            wp.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
            if (Native.GetWindowPlacement(h, ref wp)) saved[h] = wp;
        }

        static void Undo()
        {
            foreach (KeyValuePair<IntPtr, Native.WINDOWPLACEMENT> kv in new Dictionary<IntPtr, Native.WINDOWPLACEMENT>(saved))
            {
                IntPtr h = kv.Key;
                if (!Native.IsWindow(h) || Native.IsHungAppWindow(h)) continue;
                Native.WINDOWPLACEMENT wp = kv.Value;
                if (wp.showCmd == 2) wp.showCmd = 1;   // jangan mengembalikan ke keadaan diminimalkan
                SetWindowPlacement(h, ref wp);
            }
            saved.Clear();
        }

        // Pindahkan jendela agar tepi yang terlihat pas dengan target (bingkai tak terlihat Windows 11 dikoreksi).
        internal static bool PlaceRect(IntPtr h, Rectangle t)
        {
            if (h == IntPtr.Zero || !Native.IsWindow(h) || Native.IsHungAppWindow(h)) return false;
            if (Native.IsZoomed(h) || Native.IsIconic(h)) Native.ShowWindow(h, Native.SW_RESTORE);   // sinkron: posisi baru harus setelah restore
            Native.RECT wr, fr;
            int l = 0, tp = 0, r = 0, b = 0;
            if (Native.GetWindowRect(h, out wr) && Native.DwmGetWindowRect(h, 9, out fr, 16) == 0)
            { l = fr.Left - wr.Left; tp = fr.Top - wr.Top; r = wr.Right - fr.Right; b = wr.Bottom - fr.Bottom; }
            return SetWindowPos(h, IntPtr.Zero, t.X - l, t.Y - tp, t.Width + l + r, t.Height + tp + b, 0x0004 | 0x0010 | 0x4000);   // NOZORDER|NOACTIVATE|ASYNCWINDOWPOS
        }
    }
}
