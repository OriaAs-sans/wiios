using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Wiios
{
    // Pemilih warna (docs\keamanan\alat-bantu.md). Dipanggil pengguna: layar difoto SEKALI ke memori (hanya selama jendela ini
    // terbuka), kaca pembesar menampilkan piksel di bawah kursor, klik menyalin kode warna, Esc/klik kanan membatalkan.
    // Foto layar tidak pernah ditulis ke disk dan dibuang begitu jendela ditutup.
    internal sealed class ColorPicker : Form
    {
        static ColorPicker current;

        Bitmap shot;
        Rectangle vs;
        Point mouse;
        bool done;
        Color picked;
        string note;
        readonly Timer closeTimer = new Timer();
        Font font;

        public static void Open()
        {
            if (current != null && !current.IsDisposed) { current.Close(); return; }
            if (!Settings.PickerOn || Quiet.FullScreen) return;
            try { current = new ColorPicker(); current.ShowIt(); }
            catch (Exception ex) { Program.Log(ex); if (current != null) { current.Dispose(); current = null; } }
        }

        ColorPicker()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            DoubleBuffered = true;
            KeyPreview = true;
            Cursor = Cursors.Cross;
            vs = SystemInformation.VirtualScreen;
            shot = new Bitmap(vs.Width, vs.Height, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(shot)) g.CopyFromScreen(vs.Location, Point.Empty, vs.Size);   // satu kali, di memori
            Bounds = new Rectangle(vs.X, vs.Y, vs.Width, vs.Height - 1);   // 1 px kurang dari layar penuh: Windows tidak menyembunyikan bar dan Dock
            font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            closeTimer.Interval = 700;
            closeTimer.Tick += delegate { closeTimer.Stop(); Close(); };
        }

        void ShowIt()
        {
            mouse = PointToClient(Cursor.Position);
            Show();
            CaptureGuard.Set(Handle, Settings.HideFromCapture);
            WindowTracker.Activate(Handle);
        }

        Color PixelAt(Point client)
        {
            int x = Math.Max(0, Math.Min(shot.Width - 1, client.X)), y = Math.Max(0, Math.Min(shot.Height - 1, client.Y));
            Color c = shot.GetPixel(x, y);
            return Color.FromArgb(255, c.R, c.G, c.B);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.DrawImageUnscaled(shot, 0, 0);
            if (done) { DrawLabel(g, picked, note); return; }
            // kaca pembesar 11 x 11 piksel diperbesar 12x
            const int n = 11, z = 12;
            int size = n * z;
            int lx = mouse.X + 24, ly = mouse.Y + 24;
            if (lx + size + 8 > ClientSize.Width) lx = mouse.X - 24 - size;
            if (ly + size + 56 > ClientSize.Height) ly = mouse.Y - 24 - size - 40;
            Rectangle lr = new Rectangle(lx, ly, size, size);
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.DrawImage(shot, lr, new Rectangle(mouse.X - n / 2, mouse.Y - n / 2, n, n), GraphicsUnit.Pixel);
            using (Pen p = new Pen(Color.White, 2)) g.DrawRectangle(p, lr);
            using (Pen p = new Pen(Color.Black, 1)) g.DrawRectangle(p, lr.X - 1, lr.Y - 1, lr.Width + 2, lr.Height + 2);
            using (Pen c = new Pen(Color.FromArgb(220, 255, 255, 255), 2)) g.DrawRectangle(c, lr.X + (n / 2) * z, lr.Y + (n / 2) * z, z, z);
            DrawLabel2(g, PixelAt(mouse), lr.X, lr.Bottom + 6, "Klik = salin hex · Shift+klik = rgb · Esc = batal");
        }

        void DrawLabel2(Graphics g, Color c, int x, int y, string hint)
        {
            string main = Hex(c) + "   " + Rgb(c);
            SizeF a = g.MeasureString(main, font), b = g.MeasureString(hint, font);
            int w = (int)Math.Max(a.Width, b.Width) + 16;
            Rectangle r = new Rectangle(x, y, w, 40);
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(235, 30, 30, 34))) g.FillRectangle(bg, r);
            using (SolidBrush sw = new SolidBrush(c)) g.FillRectangle(sw, r.X + 6, r.Y + 6, 14, 14);
            g.DrawString(main, font, Brushes.White, r.X + 26, r.Y + 5);
            using (SolidBrush dim = new SolidBrush(Color.FromArgb(170, 255, 255, 255))) g.DrawString(hint, font, dim, r.X + 8, r.Y + 22);
        }

        void DrawLabel(Graphics g, Color c, string text)
        {
            int x = mouse.X + 24, y = mouse.Y + 24;
            using (SolidBrush bg = new SolidBrush(Color.FromArgb(235, 30, 30, 34))) g.FillRectangle(bg, x, y, 190, 28);
            using (SolidBrush sw = new SolidBrush(c)) g.FillRectangle(sw, x + 6, y + 7, 14, 14);
            g.DrawString(text, font, Brushes.White, x + 26, y + 6);
        }

        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        static string Rgb(Color c) { return "rgb(" + c.R + ", " + c.G + ", " + c.B + ")"; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (done) return;
            mouse = e.Location;
            Invalidate();
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (done) return;
            if (e.Button != MouseButtons.Left) { Close(); return; }
            picked = PixelAt(e.Location);
            bool rgb = (ModifierKeys & Keys.Shift) != 0;
            string text = rgb ? Rgb(picked) : Hex(picked);
            try { Clipboard.SetText(text); note = "Disalin " + text; }
            catch { note = "Gagal menyalin"; }
            done = true;
            Invalidate();
            closeTimer.Start();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { Close(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            if (!done && Visible) Close();
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            base.OnFormClosed(e);
            if (current == this) current = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                closeTimer.Dispose();
                if (font != null) font.Dispose();
                if (shot != null) { shot.Dispose(); shot = null; GC.Collect(); }   // foto layar langsung dibuang
            }
            base.Dispose(disposing);
        }
    }
}
