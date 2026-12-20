using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Zona snap saat menyeret jendela sambil menahan Shift (docs\keamanan\zona-snap.md).
    // Hook WinEvent MOVESIZESTART/END (out-of-context, tanpa kode di proses lain). Selama seret: timer 16 ms membaca
    // posisi kursor dan HANYA dua bit tombol (Shift, tombol kiri mouse); berhenti saat seret selesai.
    // Jendela yang diseret baru dipindah setelah tombol dilepas; pratinjau adalah jendela milik wiios, tembus klik.
    internal static class SnapZones
    {
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        [DllImport("user32.dll")] static extern IntPtr SendMessageTimeout(IntPtr h, uint msg, IntPtr w, IntPtr l, uint flags, uint timeout, out IntPtr result);

        // Seret judul/badan jendela = pindah. Tepi atau pojok = ubah ukuran (HTLEFT 10 sampai HTBOTTOMRIGHT 17): zona tidak ikut.
        static bool IsResizeDrag(IntPtr h)
        {
            try
            {
                Point p = Cursor.Position;
                IntPtr r;
                IntPtr lp = new IntPtr(((p.Y & 0xFFFF) << 16) | (p.X & 0xFFFF));
                if (SendMessageTimeout(h, 0x0084 /* WM_NCHITTEST */, IntPtr.Zero, lp, 0x2 /* SMTO_ABORTIFHUNG */, 50, out r) == IntPtr.Zero) return true;   // tidak menjawab: anggap bukan seret biasa
                int code = (int)(r.ToInt64() & 0xFFFF);
                return code >= 10 && code <= 17;
            }
            catch { return true; }
        }

        static VTimer timer;
        static Preview preview;
        static IntPtr drag;
        static Rectangle zone;
        static bool hasZone, released;
        static int startTick, upTick;

        public static void Begin(IntPtr h)
        {
            if (!Settings.SnapOn || Quiet.FullScreen) return;
            if (drag != IntPtr.Zero) Cancel();
            try
            {
                if (!WindowTracker.IsAppWindow(h) || Native.IsZoomed(h) || WindowTracker.InfoFor(h) == null || IsResizeDrag(h)) return;
            }
            catch { return; }
            drag = h; hasZone = false; released = false;
            startTick = Environment.TickCount;
            if (timer == null) { timer = new VTimer(); timer.Interval = 16; timer.Tick += delegate { Tick(); }; }
            timer.Start();
        }

        // MOVESIZEEND: bila ada zona terpilih, jendela dipindah ke sana.
        public static void End(IntPtr h)
        {
            if (drag == IntPtr.Zero || h != drag) return;
            IntPtr w = drag; bool go = hasZone; Rectangle z = zone;
            Cancel();
            if (go) WindowArrange.PlaceRect(w, z);
        }

        static void Cancel()
        {
            drag = IntPtr.Zero; hasZone = false;
            if (timer != null) timer.Stop();
            if (preview != null) { try { preview.Close(); preview.Dispose(); } catch { } preview = null; }
        }

        static void Tick()
        {
            if (drag == IntPtr.Zero) { if (timer != null) timer.Stop(); return; }
            int now = Environment.TickCount;
            bool left = (GetAsyncKeyState(0x01) & 0x8000) != 0;   // tombol kiri mouse
            if (!Native.IsWindow(drag) || unchecked(now - startTick) > 600000 || Quiet.FullScreen) { Cancel(); return; }
            if (!left)
            {   // tombol dilepas: zona terakhir dipertahankan sampai kabar MOVESIZEEND datang; bila tak datang, batalkan
                if (!released) { released = true; upTick = now; }
                else if (unchecked(now - upTick) > 1500) Cancel();
                return;
            }
            bool shift = (GetAsyncKeyState(0x10) & 0x8000) != 0;
            Rectangle z = Rectangle.Empty;
            bool has = false;
            if (shift) { z = ZoneAt(Cursor.Position); has = !z.IsEmpty; }
            if (has != hasZone || (has && z != zone))
            {
                hasZone = has; zone = z;
                if (!has) { if (preview != null) preview.HideZone(); }
                else
                {
                    if (preview == null) preview = new Preview();
                    preview.ShowZone(z);
                }
            }
        }

        // Daerah pemicu: tepi layar (6 persen, minimal 28 px). Pojok = seperempat, kiri/kanan = setengah, atas = penuh,
        // bawah = sepertiga (kiri, tengah, kanan menurut posisi kursor).
        static Rectangle ZoneAt(Point p)
        {
            Screen s = Screen.FromPoint(p);
            Rectangle b = s.Bounds, wa = s.WorkingArea;
            int bx = Math.Max(28, b.Width * 6 / 100), by = Math.Max(28, b.Height * 6 / 100);
            bool l = p.X < b.Left + bx, r = p.X >= b.Right - bx, t = p.Y < b.Top + by, bt = p.Y >= b.Bottom - by;
            int w2 = wa.Width / 2, h2 = wa.Height / 2;
            Rectangle z;
            if (l && t) z = new Rectangle(wa.X, wa.Y, w2, h2);
            else if (r && t) z = new Rectangle(wa.X + w2, wa.Y, wa.Width - w2, h2);
            else if (l && bt) z = new Rectangle(wa.X, wa.Y + h2, w2, wa.Height - h2);
            else if (r && bt) z = new Rectangle(wa.X + w2, wa.Y + h2, wa.Width - w2, wa.Height - h2);
            else if (l) z = new Rectangle(wa.X, wa.Y, w2, wa.Height);
            else if (r) z = new Rectangle(wa.X + w2, wa.Y, wa.Width - w2, wa.Height);
            else if (t) z = wa;
            else if (bt)
            {
                int third = wa.Width / 3;
                int idx = Math.Max(0, Math.Min(2, (p.X - wa.X) / Math.Max(1, third)));
                z = new Rectangle(wa.X + idx * third, wa.Y, idx == 2 ? wa.Width - 2 * third : third, wa.Height);
            }
            else return Rectangle.Empty;
            return WindowArrange.Inset(z, Settings.SnapGap);
        }

        // Pratinjau zona: jendela kecil milik wiios, tembus klik, tidak merebut fokus, tidak tampil di tangkap layar.
        sealed class Preview : Form
        {
            public Preview()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                BackColor = Theme.Accent;
                Opacity = 0.35;
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x20 | 0x08000000 | 0x80 | 0x8;   // TRANSPARENT | NOACTIVATE | TOOLWINDOW | TOPMOST
                    return cp;
                }
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                CaptureGuard.Set(Handle, Settings.HideFromCapture);
            }

            public void ShowZone(Rectangle z)
            {
                Bounds = z;
                if (!Visible) Show();
                UpdateRegion();
            }

            public void HideZone() { if (Visible) Hide(); }

            void UpdateRegion()
            {
                using (GraphicsPath p = new GraphicsPath())
                {
                    int d = Math.Min(24, Math.Min(Width, Height));
                    p.AddArc(0, 0, d, d, 180, 90); p.AddArc(Width - d, 0, d, d, 270, 90);
                    p.AddArc(Width - d, Height - d, d, d, 0, 90); p.AddArc(0, Height - d, d, d, 90, 90);
                    p.CloseFigure();
                    Region = new Region(p);
                }
            }
        }
    }
}
