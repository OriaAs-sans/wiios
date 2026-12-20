using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace Wiios
{
    // Biaya gambar notch (lihat NotchMotion.cs untuk mesin gerak).
    //   - Pembaruan sebagian: hanya gabungan kotak notch frame lalu & sekarang (+ ruang bayangan/bahu) yang dihapus,
    //     digambar, dan dikirim ke DWM (AlphaWindowDirty.cs). Visualizer saja = hanya kotak bar.
    //   - Bayangan: 5 lapis jalur antialias (mahal, ~1 ms) diganti 9-slice dari templat kecil per radius (cache).
    //   - Saat bergerak: interpolasi Bilinear (HighQualityBicubic hanya untuk frame diam).
    //   - Kode Render memakai ClipTo/Unclip, bukan SetClip/ResetClip, supaya klip pembaruan sebagian tetap berlaku.
    internal sealed partial class Notch
    {
        Rectangle lastPaint;          // kotak yang tergambar pada render penuh terakhir (piksel klien)
        Rectangle barsDirty;          // kotak visualizer pada render terakhir

        // Dipanggil di awal Render.
        void PaintSetup(Graphics g)
        {
            paintedView = view;
            barsDirty = Rectangle.Empty;
            if (MotionBusy) g.InterpolationMode = InterpolationMode.Bilinear;
        }

        void ClipTo(Graphics g, RectangleF r)
        {
            g.SetClip(r);
            if (!PaintClip.IsEmpty) g.SetClip(PaintClip, CombineMode.Intersect);
        }

        void Unclip(Graphics g)
        {
            if (PaintClip.IsEmpty) g.ResetClip(); else g.SetClip(PaintClip);
        }

        // Semua yang Render gambar ada di dalam kotak ini: badan + bahu (Shoulder) + bayangan (5 + 3 DIP ke bawah).
        Rectangle PaintBounds()
        {
            if (curH < 0.5f || curW < 1f)
            {
                if (!StripWanted()) return Rectangle.Empty;
                RectangleF s = StripRect();
                return Rectangle.FromLTRB((int)Math.Floor(s.X) - 1, 0, (int)Math.Ceiling(s.Right) + 1, 2);
            }
            RectangleF b = Body();
            float side = Math.Max(Shoulder, 20f) * S + 2, below = 26 * S + 2;   // bahu maks. 10, bayangan 18 ke samping, 6+18 ke bawah
            return Rectangle.FromLTRB((int)Math.Floor(b.X - side), 0, (int)Math.Ceiling(b.Right + side), (int)Math.Ceiling(b.Bottom + below));
        }

        void SetDirtyFor(bool barsOnly)
        {
            Rectangle cur = PaintBounds();
            if (barsOnly && !barsDirty.IsEmpty) { RedrawDirty = barsDirty; return; }
            Rectangle d = lastPaint.IsEmpty ? cur : cur.IsEmpty ? lastPaint : Rectangle.Union(lastPaint, cur);
            if (d.IsEmpty) d = new Rectangle(0, 0, 1, 1);   // tidak ada yang tergambar sebelum & sesudah
            RedrawDirty = d;
            lastPaint = cur;
        }

        // DrawBars mencatat letaknya, supaya detak visualizer hanya menggambar ulang kotak itu.
        void NoteBars(RectangleF r)
        {
            Rectangle x = Rectangle.FromLTRB((int)Math.Floor(r.X) - 2, (int)Math.Floor(r.Y) - 2, (int)Math.Ceiling(r.Right) + 2, (int)Math.Ceiling(r.Bottom) + 2);
            barsDirty = barsDirty.IsEmpty ? x : Rectangle.Union(barsDirty, x);
        }

        // ---------- bayangan 9-slice ----------

        // Templat: bayangan badan kecil (radius r) + tiga kuas tekstur untuk bagian yang direntang:
        // baris sisi kiri/kanan (diulang ke bawah) dan kolom tengah bagian bawah (diulang ke samping).
        sealed class ShadowTpl
        {
            public Bitmap Bmp; public TextureBrush LeftRow, RightRow, MidCol; public int X0, Lc, Hb, BodyW;
            public void Dispose() { Bmp.Dispose(); LeftRow.Dispose(); RightRow.Dispose(); MidCol.Dispose(); }
        }
        readonly Dictionary<int, ShadowTpl> shadowCache = new Dictionary<int, ShadowTpl>();
        float shadowS; int shadowA = -1, shadowKeep = -1;

        // Lapisan bayangan untuk badan selebar w x tinggi h (piksel) di x0, radius r. Satu-satunya definisi tampilan
        // bayangan: dipakai templat dan jalur cadangan.
        void ShadowLayers(Graphics g, float x0, float w, float h, float r, int baseA)
        {
            // 9 lapis konsentris, tiap lapis 2 DIP lebih besar, alfa menurun gaussian; turun 6 DIP (lembut & lebar)
            for (int i = 9; i >= 1; i--)
            {
                int a = (int)Math.Round(baseA * 0.20 * Math.Exp(-(i / 4.2) * (i / 4.2)));
                if (a <= 0) continue;
                float inf = i * 2 * S;
                using (GraphicsPath p = ShadowPath(x0 - inf, w + inf * 2, h + inf + 6 * S, r + inf))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(a, 0, 0, 0))) g.FillPath(sb, p);
            }
        }

        // Atas datar (menempel tepi layar), sudut bawah bulat. (NotchPath dengan bahu 0 menutup bentuk secara diagonal,
        // sehingga dulu sisi kanan tidak berbayang.)
        static GraphicsPath ShadowPath(float x0, float w, float h, float r)
        {
            GraphicsPath p = new GraphicsPath();
            r = Math.Max(0.5f, Math.Min(r, Math.Min(h, w / 2f)));
            p.AddLine(x0, 0, x0, h - r);
            p.AddArc(x0, h - 2 * r, 2 * r, 2 * r, 180, -90);
            p.AddArc(x0 + w - 2 * r, h - 2 * r, 2 * r, 2 * r, 90, -90);
            p.AddLine(x0 + w, h - r, x0 + w, 0);
            p.CloseFigure();
            return p;
        }

        void DrawShadow(Graphics g, RectangleF b, float r, int baseA)
        {
            ShadowTpl t = null;
            // radius dibulatkan ke 3 px: bayangan lembut tidak terlihat bedanya, dan saat bentuk bergerak tidak perlu
            // membuat templat baru tiap frame (dulu penyebab frame lambat di tengah animasi)
            try { t = ShadowTemplate((float)Math.Max(1, Math.Round(r / 3f) * 3f), baseA); } catch (Exception e) { Program.Log(e); }
            int bx = (int)Math.Round(b.X), bw = (int)Math.Round(b.Right) - bx, bh = (int)Math.Round(b.Bottom);
            if (t == null || bw < t.BodyW || bh < t.Hb || !g.Transform.IsIdentity)
            {
                ShadowLayers(g, b.X, b.Width, b.Height, r, baseA);
                return;
            }
            InterpolationMode im = g.InterpolationMode;
            PixelOffsetMode pm = g.PixelOffsetMode;
            SmoothingMode sm = g.SmoothingMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            g.PixelOffsetMode = PixelOffsetMode.Half;
            g.SmoothingMode = SmoothingMode.None;
            int th = t.Bmp.Height, left = bx - t.X0, topH = bh - t.Hb + 1, botY = topH;
            int right = left + t.Lc + 1 + bw - t.BodyW;     // awal kolom kanan
            int midW = right - (left + t.Lc);
            // Sisi lurus: satu baris templat diulang ke bawah. Tengah atas tertutup badan hitam: tidak digambar.
            Tile(g, t.LeftRow, left, 0, t.Lc, topH);
            Tile(g, t.RightRow, right, 0, t.Lc, topH);
            // Sudut bawah: salinan 1:1. Tepi bawah: kolom tengah diulang ke samping.
            g.DrawImage(t.Bmp, new Rectangle(left, botY, t.Lc, th - 1), 0, 1, t.Lc, th - 1, GraphicsUnit.Pixel);
            g.DrawImage(t.Bmp, new Rectangle(right, botY, t.Lc, th - 1), t.Lc + 1, 1, t.Lc, th - 1, GraphicsUnit.Pixel);
            if (midW > 0) Tile(g, t.MidCol, left + t.Lc, botY, midW, th - 1);
            g.InterpolationMode = im;
            g.PixelOffsetMode = pm;
            g.SmoothingMode = sm;
        }

        static void Tile(Graphics g, TextureBrush tb, int x, int y, int w, int h)
        {
            if (w <= 0 || h <= 0) return;
            tb.ResetTransform();
            tb.TranslateTransform(x, y);
            g.FillRectangle(tb, x, y, w, h);
        }

        static Bitmap Crop(Bitmap src, int x, int y, int w, int h)
        {
            Bitmap b = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.CompositingMode = CompositingMode.SourceCopy;
                g.InterpolationMode = InterpolationMode.NearestNeighbor;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.DrawImage(src, new Rectangle(0, 0, w, h), x, y, w, h, GraphicsUnit.Pixel);
            }
            return b;
        }

        static TextureBrush TileBrush(Bitmap src, int x, int y, int w, int h)
        {
            using (Bitmap b = Crop(src, x, y, w, h)) return new TextureBrush(b, WrapMode.Tile);   // kuas menyimpan salinannya sendiri
        }

        ShadowTpl ShadowTemplate(float r, int baseA)
        {
            if (shadowS != S) { ClearShadowCache(); shadowS = S; }
            int key = (int)Math.Round(r * 2) * 512 + Math.Max(0, Math.Min(511, baseA));   // per 0,5 px x tingkat alfa
            ShadowTpl t;
            if (shadowCache.TryGetValue(key, out t)) { shadowKeep = key; return t; }
            if (shadowCache.Count >= 48) ClearShadowCache();   // batas memori (~0,5 MB): animasi berikutnya membangun lagi
            float rr = (key / 512) / 2f;
            int rc = (int)Math.Ceiling(rr);
            t = new ShadowTpl();
            t.X0 = (int)Math.Ceiling(18 * S) + 2;
            t.Lc = t.X0 + rc + 1;
            t.Hb = rc + 2;
            int tw = 2 * t.Lc + 1, th = t.Hb + (int)Math.Ceiling(24 * S) + 3;
            t.BodyW = tw - 2 * t.X0;
            t.Bmp = new Bitmap(tw, th, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(t.Bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                g.CompositingQuality = CompositingQuality.AssumeLinear;
                ShadowLayers(g, t.X0, t.BodyW, t.Hb, rr, baseA);
            }
            // baris 2: jelas di dalam bagian sisi lurus (baris 0 bisa terkena antialias tepi atas di sebagian renderer)
            t.LeftRow = TileBrush(t.Bmp, 0, 2, t.Lc, 1);
            t.RightRow = TileBrush(t.Bmp, t.Lc + 1, 2, t.Lc, 1);
            t.MidCol = TileBrush(t.Bmp, t.Lc, 1, 1, th - 1);
            shadowCache[key] = t;
            shadowKeep = key;
            return t;
        }

        // Gerak selesai: simpan hanya templat ukuran akhir.
        void TrimShadowCache()
        {
            if (shadowCache.Count <= 1) return;
            ShadowTpl keep;
            bool has = shadowCache.TryGetValue(shadowKeep, out keep);
            foreach (KeyValuePair<int, ShadowTpl> kv in shadowCache) if (!has || kv.Key != shadowKeep) kv.Value.Dispose();
            shadowCache.Clear();
            if (has) shadowCache[shadowKeep] = keep;
        }

        void ClearShadowCache()
        {
            foreach (ShadowTpl t in shadowCache.Values) t.Dispose();
            shadowCache.Clear();
        }
    }
}
