using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Wiios
{
    // Logo wiios, digambar vektor (tajam di semua skala, tanpa berkas gambar).
    // Tiga bagian inti wiios jadi satu tanda: notch (kapsul di atas), "w" yang sekaligus gelombang musik,
    // dan dock (baris di bawah), di atas kotak membulat ala ikon app. Ukuran kecil (< 40 px) hanya "w" agar tetap terbaca.
    internal static class Logo
    {
        public static readonly Color Accent = Color.FromArgb(255, 176, 88, 204);

        public static void Draw(Graphics g, RectangleF r)
        {
            float s = Math.Min(r.Width, r.Height);
            RectangleF b = new RectangleF(r.X + (r.Width - s) / 2f, r.Y + (r.Height - s) / 2f, s, s);
            bool small = s < 40;
            SmoothingMode oldSm = g.SmoothingMode;
            g.SmoothingMode = SmoothingMode.AntiAlias;

            // kotak membulat (radius 22,5% seperti ikon app), gelap dengan gradasi tipis untuk kedalaman
            using (GraphicsPath tile = Squircle(b, s * 0.225f))
            {
                using (LinearGradientBrush bg = new LinearGradientBrush(b, Color.FromArgb(255, 46, 44, 54), Color.FromArgb(255, 17, 16, 21), 90f))
                    g.FillPath(bg, tile);
                if (!small)
                    using (Pen rim = new Pen(Color.FromArgb(40, 255, 255, 255), Math.Max(1f, s * 0.012f)))
                        g.DrawPath(rim, tile);
            }

            if (!small)
            {
                // notch
                float nw = s * 0.36f, nh = s * 0.085f;
                using (GraphicsPath notch = Pill(new RectangleF(b.X + (s - nw) / 2f, b.Y + s * 0.07f, nw, nh)))
                using (SolidBrush nb = new SolidBrush(Color.FromArgb(255, 4, 4, 6)))
                    g.FillPath(nb, notch);
                // dock: kapsul tipis dengan tiga titik app
                float dw = s * 0.56f, dh = s * 0.1f, dy = b.Y + s * 0.8f;
                RectangleF dock = new RectangleF(b.X + (s - dw) / 2f, dy, dw, dh);
                using (GraphicsPath dp = Pill(dock))
                using (SolidBrush db = new SolidBrush(Color.FromArgb(38, 255, 255, 255)))
                    g.FillPath(db, dp);
                float dot = dh * 0.46f;
                for (int i = 0; i < 3; i++)
                {
                    float cx = dock.X + dw * (0.28f + 0.22f * i);
                    using (SolidBrush pb = new SolidBrush(i == 1 ? Accent : Color.FromArgb(150, 255, 255, 255)))
                        g.FillEllipse(pb, cx - dot / 2f, dock.Y + (dh - dot) / 2f, dot, dot);
                }
            }

            // "w" sebagai gelombang: lima titik, sudut membulat
            float top = small ? 0.3f : 0.32f, bot = small ? 0.7f : 0.66f, mid = small ? 0.42f : 0.43f;
            float xl = small ? 0.2f : 0.22f, xr = 1f - xl;
            PointF[] w =
            {
                P(b, xl, top), P(b, xl + (xr - xl) * 0.25f, bot), P(b, 0.5f, mid),
                P(b, xl + (xr - xl) * 0.75f, bot), P(b, xr, top)
            };
            float stroke = s * (small ? 0.13f : 0.105f);
            RectangleF wb = new RectangleF(b.X, b.Y + s * top - stroke, s, s * (bot - top) + stroke * 2);
            using (LinearGradientBrush wbr = new LinearGradientBrush(wb, Color.FromArgb(255, 214, 142, 236), Color.FromArgb(255, 150, 62, 186), 90f))
            using (Pen p = new Pen(wbr, stroke))
            {
                p.LineJoin = LineJoin.Round; p.StartCap = LineCap.Round; p.EndCap = LineCap.Round;
                g.DrawLines(p, w);
            }
            g.SmoothingMode = oldSm;
        }

        public static Bitmap Render(int px)
        {
            Bitmap bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                Draw(g, new RectangleF(0, 0, px, px));
            }
            return bmp;
        }

        static Icon appIcon;
        // Ikon jendela: diambil dari ikon exe (wiios.ico ditanam oleh build.ps1); cadangan: digambar.
        public static Icon AppIcon()
        {
            if (appIcon != null) return appIcon;
            try { appIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch { }
            if (appIcon == null)
                using (Bitmap b = Render(32)) appIcon = Icon.FromHandle(b.GetHicon());
            return appIcon;
        }

        static PointF P(RectangleF b, float x, float y) { return new PointF(b.X + b.Width * x, b.Y + b.Height * y); }

        static GraphicsPath Pill(RectangleF r)
        {
            GraphicsPath p = new GraphicsPath();
            float d = r.Height;
            p.AddArc(r.X, r.Y, d, d, 90, 180);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 180);
            p.CloseFigure();
            return p;
        }

        static GraphicsPath Squircle(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
