using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Wiios
{
    // Pemilih warna (docs\keamanan\alat-bantu.md). Dipanggil pengguna. Tanpa foto layar penuh: tiap gerakan kursor hanya membaca blok
    // 11 x 11 piksel di bawah kursor (CopyFromScreen) dan menampilkannya di kaca pembesar. Jendela penangkap klik hampir transparan
    // dan kaca pembesar dikecualikan dari tangkap layar, jadi tidak mengubah warna yang terbaca. Klik menyalin kode warna,
    // Esc / klik kanan membatalkan. Tidak ada gambar yang disimpan atau ditulis ke disk.
    internal sealed class ColorPicker : Form
    {
        const int N = 11, Z = 12;   // blok 11 x 11 piksel diperbesar 12x

        static ColorPicker current;

        readonly Bitmap block = new Bitmap(N, N, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
        Loupe loupe;
        Color picked;
        bool done;
        readonly Timer closeTimer = new Timer();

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
            KeyPreview = true;
            Cursor = Cursors.Cross;
            BackColor = Color.Black;
            Opacity = 0.004;   // alfa 1 dari 255: tetap menangkap klik, hampir tidak mengubah piksel (dan dikecualikan dari tangkap layar)
            Rectangle vs = SystemInformation.VirtualScreen;
            Bounds = new Rectangle(vs.X, vs.Y, vs.Width, vs.Height - 1);   // 1 px kurang dari layar penuh: Windows tidak menyembunyikan bar dan Dock
            closeTimer.Interval = 700;
            closeTimer.Tick += delegate { closeTimer.Stop(); Close(); };
        }

        bool opening;
        int openedAt;

        void ShowIt()
        {
            // Kaca pembesar dibuat dulu dan Deactivate diabaikan selama pembukaan: aktivasi jendela ini tidak boleh menutup dan
            // membuang kaca pembesar di tengah jalan.
            opening = true;
            openedAt = Environment.TickCount;
            loupe = new Loupe(block);
            Show();
            CaptureGuard.Set(Handle, true, false);   // selalu: supaya jendela ini tidak ikut terbaca
            Sample(Cursor.Position);
            loupe.Show();
            CaptureGuard.Set(loupe.Handle, true, false);
            WindowTracker.Activate(Handle);
            opening = false;
        }

        // Baca blok di sekitar titik layar p; piksel tengah = warna terpilih.
        void Sample(Point p)
        {
            using (Graphics g = Graphics.FromImage(block))
                g.CopyFromScreen(p.X - N / 2, p.Y - N / 2, 0, 0, new Size(N, N));
            Color c = block.GetPixel(N / 2, N / 2);
            picked = Color.FromArgb(255, c.R, c.G, c.B);
            if (loupe != null && !loupe.IsDisposed) loupe.Update(p, picked);
        }

        static string Hex(Color c) { return "#" + c.R.ToString("X2") + c.G.ToString("X2") + c.B.ToString("X2"); }
        static string Rgb(Color c) { return "rgb(" + c.R + ", " + c.G + ", " + c.B + ")"; }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (!done) Sample(Cursor.Position);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (done) return;
            if (e.Button != MouseButtons.Left) { Close(); return; }
            Sample(Cursor.Position);
            bool rgb = (ModifierKeys & Keys.Shift) != 0;
            string text = rgb ? Rgb(picked) : Hex(picked);
            string note;
            try { Clipboard.SetText(text); note = "Disalin " + text; }
            catch { note = "Gagal menyalin"; }
            done = true;
            if (loupe != null && !loupe.IsDisposed) { loupe.Note = note; loupe.Invalidate(); }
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
            if (opening || done || !Visible || IsDisposed || unchecked(Environment.TickCount - openedAt) < 500) return;
            Close();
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
                if (loupe != null) { loupe.Dispose(); loupe = null; }
                block.Dispose();
            }
            base.Dispose(disposing);
        }

        // Kaca pembesar: jendela kecil, tembus klik, tidak merebut fokus.
        sealed class Loupe : Form
        {
            readonly Bitmap block;
            readonly Font font = new Font("Segoe UI", 12f, FontStyle.Regular, GraphicsUnit.Pixel);
            Color color;
            public string Note;

            public Loupe(Bitmap block)
            {
                this.block = block;
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                TopMost = true;
                DoubleBuffered = true;
                BackColor = Color.FromArgb(30, 30, 34);
                ClientSize = new Size(N * Z + 12, N * Z + 12 + 44);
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

            public void Update(Point cursor, Color c)
            {
                color = c;
                Rectangle wa = Screen.FromPoint(cursor).Bounds;
                int x = cursor.X + 24, y = cursor.Y + 24;
                if (x + Width > wa.Right) x = cursor.X - 24 - Width;
                if (y + Height > wa.Bottom) y = cursor.Y - 24 - Height;
                Location = new Point(x, y);
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                Graphics g = e.Graphics;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                Rectangle lr = new Rectangle(6, 6, N * Z, N * Z);
                g.DrawImage(block, lr, 0, 0, N, N, GraphicsUnit.Pixel);
                using (Pen p = new Pen(Color.FromArgb(220, 255, 255, 255), 2)) g.DrawRectangle(p, lr.X + (N / 2) * Z, lr.Y + (N / 2) * Z, Z, Z);
                string main = Note ?? (Hex(color) + "   " + Rgb(color));
                using (SolidBrush sw = new SolidBrush(color)) g.FillRectangle(sw, 6, lr.Bottom + 8, 14, 14);
                g.DrawString(main, font, Brushes.White, 26, lr.Bottom + 6);
                using (SolidBrush dim = new SolidBrush(Color.FromArgb(170, 255, 255, 255)))
                    g.DrawString("Klik = hex, Shift+klik = rgb, Esc = batal", font, dim, 6, lr.Bottom + 25);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing) font.Dispose();
                base.Dispose(disposing);
            }
        }
    }
}
