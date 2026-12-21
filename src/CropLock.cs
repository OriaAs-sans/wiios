using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Crop & Lock (docs\keamanan\croplock.md): potongan persegi dari jendela lain tampil sebagai jendela mini yang hidup
    // (mis. kolom chat, progress bar). Memakai thumbnail DWM dengan rcSource ke jendela milik wiios sendiri: hanya MEMBACA gambar,
    // tanpa reparent dan tanpa injeksi. Pemilihan: pengguna menyeret kotak di layar (tanpa foto layar).
    internal static class CropLock
    {
        [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Point p);
        [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr h, ref Point p);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr h, out Native.RECT r);

        const int MaxWindows = 4;
        static readonly List<CropWindow> open = new List<CropWindow>();
        static Timer alive;
        static Selector selecting;

        public static void Begin()
        {
            if (!Settings.CropOn || Quiet.FullScreen) return;
            if (selecting != null && !selecting.IsDisposed) { selecting.Close(); return; }
            try { selecting = new Selector(); selecting.ShowIt(); }
            catch (Exception ex) { Program.Log(ex); if (selecting != null) { selecting.Dispose(); selecting = null; } }
        }

        public static void CloseAll()
        {
            foreach (CropWindow w in open.ToArray()) { try { w.Close(); } catch { } }
        }

        // Hasil pemilihan: kotak dalam koordinat layar, titik awal untuk mencari jendela sumbernya.
        static void Selected(Rectangle screenRect, Point start)
        {
            IntPtr h = WindowFromPoint(start);
            if (h == IntPtr.Zero) return;
            IntPtr root = GetAncestor(h, 2 /* GA_ROOT */);
            if (root == IntPtr.Zero) root = h;
            try
            {
                if (!WindowTracker.IsAppWindow(root) || WindowTracker.InfoFor(root) == null) return;   // desktop, taskbar, atau jendela wiios sendiri
            }
            catch { return; }
            Point origin = new Point(0, 0);
            Native.RECT cr;
            if (!ClientToScreen(root, ref origin) || !GetClientRect(root, out cr)) return;
            Rectangle client = new Rectangle(origin.X, origin.Y, cr.Right - cr.Left, cr.Bottom - cr.Top);
            Rectangle inter = Rectangle.Intersect(client, screenRect);
            if (inter.Width < 24 || inter.Height < 24) return;
            Rectangle src = new Rectangle(inter.X - client.X, inter.Y - client.Y, inter.Width, inter.Height);   // koordinat klien jendela sumber
            while (open.Count >= MaxWindows) open[0].Close();
            CropWindow w = new CropWindow(root, src);
            open.Add(w);
            w.ShowIt();
            if (alive == null)
            {
                alive = new Timer();
                alive.Interval = 2000;
                alive.Tick += delegate
                {
                    foreach (CropWindow c in open.ToArray()) if (!Native.IsWindow(c.Source)) c.Close();
                    if (open.Count == 0) alive.Stop();
                };
            }
            if (!alive.Enabled) alive.Start();
        }

        static void Forget(CropWindow w)
        {
            open.Remove(w);
            if (open.Count == 0 && alive != null) alive.Stop();
        }

        // ---------- pemilih kotak ----------

        sealed class Selector : Form
        {
            readonly Band[] bands = new Band[4];
            Point start;
            bool dragging;

            public Selector()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                KeyPreview = true;
                Cursor = Cursors.Cross;
                BackColor = Color.Black;
                Opacity = 0.004;   // alfa 1 dari 255: menangkap mouse, hampir tidak terlihat
                Rectangle vs = SystemInformation.VirtualScreen;
                Bounds = new Rectangle(vs.X, vs.Y, vs.Width, vs.Height - 1);   // 1 px kurang dari layar penuh: bar dan Dock tidak disembunyikan Windows
                for (int i = 0; i < 4; i++) bands[i] = new Band();
            }

            public void ShowIt()
            {
                Show();
                CaptureGuard.Set(Handle, true, false);
                WindowTracker.Activate(Handle);
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button != MouseButtons.Left) { Close(); return; }
                start = Cursor.Position;
                dragging = true;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (!dragging) return;
                Rectangle r = Norm(start, Cursor.Position);
                bands[0].Place(new Rectangle(r.X, r.Y, r.Width, 2));
                bands[1].Place(new Rectangle(r.X, r.Bottom - 2, r.Width, 2));
                bands[2].Place(new Rectangle(r.X, r.Y, 2, r.Height));
                bands[3].Place(new Rectangle(r.Right - 2, r.Y, 2, r.Height));
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (!dragging) return;
                dragging = false;
                Rectangle r = Norm(start, Cursor.Position);
                Point s = start;
                Hide();   // supaya WindowFromPoint melihat jendela di bawahnya, bukan penangkap klik
                foreach (Band b in bands) b.Hide();
                Close();
                if (r.Width >= 40 && r.Height >= 40) Selected(r, s);   // jendela sumber = tempat seretan dimulai
            }

            protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
            {
                if (keyData == Keys.Escape) { Close(); return true; }
                return base.ProcessCmdKey(ref msg, keyData);
            }

            protected override void OnDeactivate(EventArgs e)
            {
                base.OnDeactivate(e);
                if (!dragging && Visible && IsHandleCreated) BeginInvoke(new MethodInvoker(delegate { if (!IsDisposed && !dragging && !ContainsFocus) Close(); }));
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                base.OnFormClosed(e);
                foreach (Band b in bands) { try { b.Close(); b.Dispose(); } catch { } }
                if (selecting == this) selecting = null;
            }

            static Rectangle Norm(Point a, Point b)
            {
                return Rectangle.FromLTRB(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
            }
        }

        // Garis bingkai pilihan: jendela kecil, tembus klik.
        sealed class Band : Form
        {
            public Band()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                BackColor = Theme.Accent;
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

            public void Place(Rectangle r)
            {
                Bounds = r;
                if (!Visible) { Show(); CaptureGuard.Set(Handle, true, false); }
            }
        }

        // ---------- jendela mini ----------

        sealed class CropWindow : Form
        {
            public readonly IntPtr Source;
            readonly Rectangle src;
            IntPtr thumb;

            public CropWindow(IntPtr source, Rectangle srcRect)
            {
                Source = source; src = srcRect;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                BackColor = Color.FromArgb(70, 70, 78);
                float k = Math.Min(1f, Math.Min(520f / src.Width, 360f / src.Height));
                int w = Math.Max(140, (int)(src.Width * k)), h = Math.Max(90, (int)(src.Height * k));
                ClientSize = new Size(w, h);
                Rectangle wa = Screen.FromHandle(source).WorkingArea;
                Location = new Point(wa.Right - w - 24, wa.Bottom - h - 24);
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= 0x08000000 | 0x80;   // NOACTIVATE | TOOLWINDOW
                    return cp;
                }
            }

            public void ShowIt()
            {
                Show();
                CaptureGuard.Set(Handle, Settings.HideFromCapture);
                IntPtr t;
                if (Native.DwmRegisterThumbnail(Handle, Source, out t) == 0 && t != IntPtr.Zero) thumb = t;
                UpdateThumb();
            }

            void UpdateThumb()
            {
                if (thumb == IntPtr.Zero) return;
                // gambar potongan ditaruh di tengah dengan rasio asli (pita di sisi bila jendela diubah ukurannya)
                int cw = ClientSize.Width - 2, ch = ClientSize.Height - 2;
                float k = Math.Min((float)cw / src.Width, (float)ch / src.Height);
                int tw = Math.Max(1, (int)(src.Width * k)), th = Math.Max(1, (int)(src.Height * k));
                int x = 1 + (cw - tw) / 2, y = 1 + (ch - th) / 2;
                Native.DWM_THUMBNAIL_PROPERTIES p = new Native.DWM_THUMBNAIL_PROPERTIES();
                p.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_RECTSOURCE | Native.DWM_TNP_OPACITY | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_SOURCECLIENTAREAONLY;
                p.rcDestination.Left = x; p.rcDestination.Top = y; p.rcDestination.Right = x + tw; p.rcDestination.Bottom = y + th;
                p.rcSource.Left = src.Left; p.rcSource.Top = src.Top; p.rcSource.Right = src.Right; p.rcSource.Bottom = src.Bottom;
                p.opacity = 255; p.fVisible = true; p.fSourceClientAreaOnly = true;
                if (Native.DwmUpdateThumbnailProperties(thumb, ref p) != 0) { Native.DwmUnregisterThumbnail(thumb); thumb = IntPtr.Zero; }
            }

            protected override void OnResize(EventArgs e)
            {
                base.OnResize(e);
                UpdateThumb();
            }

            protected override void WndProc(ref Message m)
            {
                switch (m.Msg)
                {
                    case 0x0084:   // WM_NCHITTEST: sudut kanan bawah = ubah ukuran, selebihnya = seret
                        {
                            Point p = PointToClient(new Point((short)(m.LParam.ToInt64() & 0xFFFF), (short)((m.LParam.ToInt64() >> 16) & 0xFFFF)));
                            m.Result = (IntPtr)(InGrip(p) ? 1 : 2);   // pegangan sudut = area klien (ubah ukuran ditangani sendiri); selebihnya = seret
                            return;
                        }
                    case 0x00A3: Native.ShowWindowAsync(Source, Native.SW_RESTORE); WindowTracker.Activate(Source); return;   // klik ganda = ke jendela asal
                    case 0x00A8: Close(); return;                                                                              // klik tengah = tutup
                    case 0x00A5: ShowMenu(); return;                                                                           // klik kanan = menu
                }
                base.WndProc(ref m);
            }

            // Ubah ukuran lewat pegangan sudut kanan bawah, dikerjakan sendiri (jendela tanpa bingkai tidak punya tepi ubah-ukuran Windows).
            bool gripDown;
            Point gripStart;
            Size gripSize;

            bool InGrip(Point p) { return p.X >= ClientSize.Width - 18 && p.Y >= ClientSize.Height - 18; }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (gripDown)
                {
                    int dx = Cursor.Position.X - gripStart.X;
                    int w = Math.Max(120, gripSize.Width + dx);
                    int h = (int)Math.Round((w - 2) * (double)src.Height / src.Width) + 2;   // rasio potongan dipertahankan
                    if (h < 80) { h = 80; w = (int)Math.Round((h - 2) * (double)src.Width / src.Height) + 2; }
                    ClientSize = new Size(w, h);
                    return;
                }
                Cursor = InGrip(e.Location) ? Cursors.SizeNWSE : Cursors.Default;
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (e.Button == MouseButtons.Left && InGrip(e.Location)) { gripDown = true; gripStart = Cursor.Position; gripSize = ClientSize; Capture = true; }
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                gripDown = false; Capture = false;
            }

            void ShowMenu()
            {
                ContextMenu cm = new ContextMenu();
                cm.MenuItems.Add("Buka jendela asal", delegate { Native.ShowWindowAsync(Source, Native.SW_RESTORE); WindowTracker.Activate(Source); });
                MenuItem top = new MenuItem("Selalu di atas", delegate { TopMost = !TopMost; });
                top.Checked = TopMost;
                cm.MenuItems.Add(top);
                cm.MenuItems.Add("-");
                cm.MenuItems.Add("Tutup", delegate { Close(); });
                cm.Show(this, PointToClient(Cursor.Position));
            }

            protected override void OnFormClosed(FormClosedEventArgs e)
            {
                base.OnFormClosed(e);
                if (thumb != IntPtr.Zero) { try { Native.DwmUnregisterThumbnail(thumb); } catch { } thumb = IntPtr.Zero; }
                Forget(this);
            }
        }
    }
}
