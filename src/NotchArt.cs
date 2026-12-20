using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace Wiios
{
    // Bahan gambar notch (desain "Notch 2", lihat DESIGN.md):
    //   - token warna, font per peran (dibuat sekali per DPI), kuas/pena yang dipakai ulang, cache lebar teks
    //   - pegas "langsung" untuk elemen kecil (Spr): target diberikan saat menggambar, pegas maju di StepVisual
    //     (dipanggil mesin gerak tiap frame). Selama ada pegas yang belum diam, VisualBusy = true -> pump frame hidup.
    //     Begitu semua diam, tidak ada frame lagi (0 CPU).
    //   - hover (mendekat eksponensial 60 ms) & tekan (pegas 0,16/0,75 turun, 0,30/0,55 naik) per tombol
    //   - warna aksen dari sampul (12 ember hue, aturan clamp), pudar silang 400 ms saat lagu berganti
    //   - sprite per lagu: sampul besar (dipakai TextureBrush), sampul bulat per ukuran (diam), glow & wash
    //     (sampul 4-6 px diperbesar bilinear + topeng radial, = blur murah)
    //   - sampul & gelombang "matched geometry": berpindah tempat antar keadaan (kompak <-> intip <-> lebar)
    //   - gelombang 5 batang: target acak per batang, penghalusan frame-independen; ikon vektor (play, pause, ...)
    internal sealed partial class Notch
    {
        // ---------- token warna (tidak tergantung tema: notch selalu hitam) ----------
        static readonly Color cRed = Color.FromArgb(255, 255, 69, 58), cYellow = Color.FromArgb(255, 255, 214, 10);

        Color W(int a) { return C(a, 255, 255, 255); }
        Color Tk(Color c, int a) { return C(a, c.R, c.G, c.B); }
        static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t), (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }
        static Color WithA(Color c, float a) { return Color.FromArgb(Math.Max(0, Math.Min(255, (int)(c.A * a))), c.R, c.G, c.B); }

        // ---------- kuas & pena yang dipakai ulang (langsung dipakai, jangan disimpan) ----------
        SolidBrush vBrush; Pen vPen;
        SolidBrush Br(Color c) { if (vBrush == null) vBrush = new SolidBrush(c); else vBrush.Color = c; return vBrush; }
        Pen Pn(Color c, float w)
        {
            if (vPen == null) vPen = new Pen(c, w);
            else { vPen.Color = c; vPen.Width = w; }
            vPen.StartCap = LineCap.Flat; vPen.EndCap = LineCap.Flat; vPen.DashStyle = DashStyle.Solid; vPen.LineJoin = LineJoin.Round;
            return vPen;
        }
        Pen PnRound(Color c, float w) { Pen p = Pn(c, w); p.StartCap = LineCap.Round; p.EndCap = LineCap.Round; return p; }

        // ---------- font per peran ----------
        internal static string FontOverride;   // hanya untuk harness pratinjau (Linux tanpa Segoe UI)
        internal static Action<Graphics, string, RectangleF, Color> GlyphPainter;   // hanya harness: ikon font tidak ada di Linux
        Font vDisp30, vH15, vT13, vT12, vB125, vB12, vC11, vC11b, vC105, vG9, vG12, vG14, vG16, vG18, vG22;
        float vFontS;

        void EnsureVisFonts()
        {
            if (vH15 != null && vFontS == S) return;
            DisposeVisFonts();
            vFontS = S;
            textW.Clear(); fitCache.Clear();
            vDisp30 = MkFont(2, 30); vH15 = MkFont(1, 15); vT13 = MkFont(1, 13); vT12 = MkFont(1, 12);
            vB125 = MkFont(0, 12.5f); vB12 = MkFont(0, 12); vC11 = MkFont(0, 11); vC11b = MkFont(1, 11); vC105 = MkFont(0, 10.5f);
            vG9 = MkGlyph(9); vG12 = MkGlyph(12); vG14 = MkGlyph(14); vG16 = MkGlyph(16); vG18 = MkGlyph(18); vG22 = MkGlyph(22);
        }

        // kind: 0 = teks biasa, 1 = semibold, 2 = angka besar (Variable Display bila ada)
        Font MkFont(int kind, float size)
        {
            if (FontOverride != null) return new Font(FontOverride, size * S, kind == 0 ? FontStyle.Regular : FontStyle.Bold, GraphicsUnit.Pixel);
            string fam = kind == 0 ? "Segoe UI" : kind == 1 ? "Segoe UI Semibold" : NumFamily();
            return new Font(fam, size * S, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        Font MkGlyph(float size) { return new Font(Glyphs.Family, size * S, FontStyle.Regular, GraphicsUnit.Pixel); }

        void DisposeVisFonts()
        {
            Font[] fs = { vDisp30, vH15, vT13, vT12, vB125, vB12, vC11, vC11b, vC105, vG9, vG12, vG14, vG16, vG18, vG22 };
            foreach (Font f in fs) if (f != null) f.Dispose();
            vH15 = null;
        }

        // Lebar teks (piksel) dengan format gambar yang sama (sfLeft). Di-cache: dipakai tiap frame.
        readonly Dictionary<string, float> textW = new Dictionary<string, float>();
        Bitmap measureBmp; Graphics measureG;
        float TextW(string s, Font f)
        {
            if (string.IsNullOrEmpty(s) || f == null) return 0;
            string key = f.Size.ToString("0.0") + (f.Bold ? "b" : "") + f.Name + "|" + s;
            float w;
            if (textW.TryGetValue(key, out w)) return w;
            if (measureG == null)
            {
                measureBmp = new Bitmap(1, 1);
                measureG = Graphics.FromImage(measureBmp);
                measureG.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            }
            w = (float)Math.Ceiling(measureG.MeasureString(s, f, new SizeF(100000, 1000), sfLeft).Width);
            if (textW.Count > 400) textW.Clear();
            textW[key] = w;
            return w;
        }

        // Potong dengan elipsis sendiri (rata tengah + Trimming tidak andal di semua GDI+). Di-cache lewat TextW.
        readonly Dictionary<string, string> fitCache = new Dictionary<string, string>();
        string Fit(string s, Font f, float maxW)
        {
            if (string.IsNullOrEmpty(s) || TextW(s, f) <= maxW) return s;
            string key = (int)maxW + "|" + f.Size.ToString("0.0") + "|" + s, r;
            if (fitCache.TryGetValue(key, out r)) return r;
            if (fitCache.Count > 200) fitCache.Clear();
            r = FitCore(s, f, maxW);
            fitCache[key] = r;
            return r;
        }

        string FitCore(string s, Font f, float maxW)
        {
            int lo = 0, hi = s.Length;
            while (lo < hi)
            {
                int mid = (lo + hi + 1) / 2;
                if (TextW(s.Substring(0, mid).TrimEnd() + "\u2026", f) <= maxW) lo = mid; else hi = mid - 1;
            }
            return lo <= 0 ? "\u2026" : s.Substring(0, lo).TrimEnd() + "\u2026";
        }

        // Teks satu baris, rata kiri/kanan/tengah, dipotong elipsis.
        void TextL(Graphics g, string s, Font f, Color c, RectangleF r) { if (c.A > 0) g.DrawString(s ?? "", f, Br(c), r, sfLeft); }
        void TextR(Graphics g, string s, Font f, Color c, RectangleF r) { if (c.A > 0) g.DrawString(s ?? "", f, Br(c), r, sfRight); }
        void TextC(Graphics g, string s, Font f, Color c, RectangleF r) { if (c.A > 0) g.DrawString(s ?? "", f, Br(c), r, sfCenterLine); }

        // Kotak (piksel) dari koordinat DIP relatif terhadap titik asal o.
        RectangleF R(RectangleF o, float x, float y, float w, float h) { return new RectangleF(o.X + x * S, o.Y + y * S, w * S, h * S); }
        static RectangleF Centered(float cx, float cy, float w, float h) { return new RectangleF(cx - w / 2f, cy - h / 2f, w, h); }

        // ---------- pegas langsung ----------
        sealed class VSpring
        {
            public readonly SpringValue V = new SpringValue();
            public int Frame;
            public float Eps = 0.002f, Tau;   // Tau > 0: mendekat eksponensial (hover), bukan pegas
        }
        readonly Dictionary<string, VSpring> vsp = new Dictionary<string, VSpring>();
        int vFrame;                // naik tiap render penuh
        long visHoldUntil;         // frame tetap jalan sampai waktu ini (penundaan kecil, mis. intip level)
        bool inRender;

        static readonly SpringSpec SpPress = new SpringSpec(0.16f, 0.75f), SpRelease = new SpringSpec(0.30f, 0.55f),
            SpTab = new SpringSpec(0.30f, 0.82f), SpThin = new SpringSpec(0.22f, 0.90f), SpFill = new SpringSpec(0.25f, 1.0f),
            SpPause = new SpringSpec(0.35f, 0.70f), SpPop = new SpringSpec(0.30f, 0.60f), SpArt = new SpringSpec(0.42f, 0.80f),
            SpKnob = new SpringSpec(0.25f, 0.70f), SpCheck = new SpringSpec(0.40f, 0.55f), SpLevel = new SpringSpec(0.22f, 1.0f);

        VSpring Get(string key, float target, bool snap)
        {
            VSpring v;
            if (!vsp.TryGetValue(key, out v)) { v = new VSpring(); vsp[key] = v; snap = true; }
            if (v.Frame < vFrame - 1) snap = true;   // tidak tergambar pada frame lalu: mulai langsung di target
            v.Frame = vFrame;
            if (snap) v.V.Snap(target); else v.V.Target = target;
            return v;
        }

        float Spr(string key, float target, SpringSpec spec) { return Spr(key, target, spec, false, 0.002f); }
        float SprD(string key, float target, SpringSpec spec) { return Spr(key, target, spec, false, 0.04f); }   // satuan DIP
        float Spr(string key, float target, SpringSpec spec, bool snap, float eps)
        {
            VSpring v = Get(key, target, snap);
            v.V.Spec = spec; v.Eps = eps; v.Tau = 0;
            return v.V.Value;
        }
        float Approach(string key, float target, float tau)
        {
            VSpring v = Get(key, target, false);
            v.Tau = tau; v.Eps = 0.004f;
            return v.V.Value;
        }

        float HoverK(string id) { return Approach("h:" + id, id == hoverBtn ? 1f : 0f, 0.06f); }
        float PressK(string id)
        {
            bool down = id == pressBtn && pressBtn != null;
            float k = Spr("p:" + id, down ? 1f : 0f, down ? SpPress : SpRelease);
            return k;
        }
        float PressScale(string id) { return 1f - 0.06f * PressK(id); }

        // Dipanggil mesin gerak tiap frame (StepMotion).
        void StepVisual(double dt, long ts)
        {
            foreach (VSpring v in vsp.Values)
            {
                if (v.Frame < vFrame - 1) continue;
                if (v.Tau > 0)
                {
                    float k = 1f - (float)Math.Exp(-dt / v.Tau);
                    v.V.Value += (v.V.Target - v.V.Value) * k;
                    if (Math.Abs(v.V.Value - v.V.Target) < v.Eps) v.V.Value = v.V.Target;
                }
                else
                {
                    v.V.Step(dt);
                    if (v.V.Settled(v.Eps, v.Eps * 20f)) v.V.Snap(v.V.Target);
                }
            }
            StepAccent(ts);
            if (artPrevBig != null && !ArtFading) { artPrevBig.Dispose(); artPrevBig = null; }   // pudar silang sampul selesai
        }

        bool VisualBusy
        {
            get
            {
                if (vFrame == 0) return false;
                if (Stopwatch.GetTimestamp() < visHoldUntil) return true;
                if (accentFading) return true;
                if (ArtFading) return true;
                foreach (VSpring v in vsp.Values)
                    if (v.Frame >= vFrame - 1 && (v.V.Value != v.V.Target)) return true;
                return false;
            }
        }

        void HoldFrames(float sec)
        {
            long until = Stopwatch.GetTimestamp() + (long)(sec * Stopwatch.Frequency);
            if (until > visHoldUntil) visHoldUntil = until;
            KickVisual();
        }

        // Pastikan frame berjalan (setelah target berubah di luar frame, mis. hover).
        void KickVisual()
        {
            if (inFrame) { frameWanted = true; return; }
            if (!IsHandleCreated || fsHidden || IsDisposed) return;
            if (!pump.Running) simTs = Stopwatch.GetTimestamp();
            StartPump();
        }

        // ---------- warna aksen dari sampul ----------
        Color accTo = Color.FromArgb(220, 255, 255, 255), acc2To = Color.FromArgb(150, 255, 255, 255);
        Color accFrom, acc2From;
        Color accent2 = Color.FromArgb(150, 255, 255, 255);
        Color washTint = Color.FromArgb(255, 77, 77, 77);
        bool accentFading, artGray = true;
        long accentStart;

        void SetPalette(Color a, Color a2, Color wash, bool gray)
        {
            accFrom = accent; acc2From = accent2;
            accTo = a; acc2To = a2; washTint = wash; artGray = gray;
            if (accFrom.ToArgb() == a.ToArgb() && acc2From.ToArgb() == a2.ToArgb()) { accentFading = false; return; }
            if (!IsHandleCreated || fsHidden || view == View.Hidden) { accent = a; accent2 = a2; accentFading = false; return; }
            accentStart = Stopwatch.GetTimestamp();
            accentFading = true;
            KickVisual();
        }

        void StepAccent(long ts)
        {
            if (!accentFading) return;
            float t = Secs(ts - accentStart) / 0.4f;
            if (t >= 1f || t < 0f) { accent = accTo; accent2 = acc2To; accentFading = false; return; }
            float e = t < 0.5f ? 4 * t * t * t : 1 - (float)Math.Pow(-2 * t + 2, 3) / 2;
            accent = Lerp(accFrom, accTo, e); accent2 = Lerp(acc2From, acc2To, e);
        }

        static void RgbToHsl(int r, int g, int b, out float h, out float s, out float l)
        {
            float rf = r / 255f, gf = g / 255f, bf = b / 255f;
            float max = Math.Max(rf, Math.Max(gf, bf)), min = Math.Min(rf, Math.Min(gf, bf));
            l = (max + min) / 2f;
            float d = max - min;
            if (d < 1e-5f) { h = 0; s = 0; return; }
            s = l > 0.5f ? d / (2f - max - min) : d / (max + min);
            if (max == rf) h = (gf - bf) / d + (gf < bf ? 6 : 0);
            else if (max == gf) h = (bf - rf) / d + 2;
            else h = (rf - gf) / d + 4;
            h *= 60f;
        }

        static double RelLum(Color c)
        {
            double r = Lin(c.R / 255.0), g = Lin(c.G / 255.0), b = Lin(c.B / 255.0);
            return 0.2126 * r + 0.7152 * g + 0.0722 * b;
        }
        static double Lin(double v) { return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }

        // Aksen depan: S >= 0,45, L di [0,56; 0,72], lalu dinaikkan sampai luminans relatif >= 0,20 (>= 4,5:1 di hitam).
        static Color Foreground(float h, float s, float l, float meanL)
        {
            s = Math.Max(s, 0.45f);
            l = Math.Max(0.56f, Math.Min(0.72f, l));
            if (meanL < 0.12f && s > 0.25f) l = 0.60f;
            if (meanL > 0.85f) { l = 0.68f; s = Math.Max(s, 0.40f); }
            Color c = FromHsl(h % 360f, Math.Min(1f, s), l);
            for (int i = 0; i < 30 && RelLum(c) < 0.20; i++) { l = Math.Min(0.92f, l + 0.015f); c = FromHsl(h % 360f, Math.Min(1f, s), l); }
            return c;
        }

        static void ExtractPalette(Bitmap src, out Color acc, out Color acc2, out Color wash, out bool gray)
        {
            acc = Color.FromArgb(220, 255, 255, 255); acc2 = Color.FromArgb(150, 255, 255, 255); wash = Color.FromArgb(255, 77, 77, 77); gray = true;
            const int N = 24;
            byte[] px = new byte[N * N * 4];
            using (Bitmap small = new Bitmap(N, N, PixelFormat.Format32bppArgb))
            {
                using (Graphics g = Graphics.FromImage(small))
                {
                    g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                    g.PixelOffsetMode = PixelOffsetMode.Half;
                    g.DrawImage(src, new Rectangle(0, 0, N, N));
                }
                BitmapData bd = small.LockBits(new Rectangle(0, 0, N, N), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
                try { for (int y = 0; y < N; y++) Marshal.Copy(bd.Scan0 + y * bd.Stride, px, y * N * 4, N * 4); }
                finally { small.UnlockBits(bd); }
            }
            double[] bw = new double[12], br = new double[12], bg = new double[12], bb = new double[12];
            double meanL = 0, total = 0; int n = 0;
            for (int i = 0; i < N * N; i++)
            {
                int b = px[i * 4], gch = px[i * 4 + 1], r = px[i * 4 + 2], a = px[i * 4 + 3];
                if (a < 128) continue;
                float h, s, l; RgbToHsl(r, gch, b, out h, out s, out l);
                meanL += l; n++;
                if (l < 0.08f || l > 0.95f) continue;
                double w = s * (1 - Math.Abs(l - 0.5) * 1.6);
                if (w <= 0) continue;
                int bin = ((int)(h / 30f)) % 12;
                bw[bin] += w; br[bin] += r * w; bg[bin] += gch * w; bb[bin] += b * w; total += w;
            }
            if (n == 0) return;
            meanL /= n;
            int top = 0;
            for (int i = 1; i < 12; i++) if (bw[i] > bw[top]) top = i;
            if (bw[top] <= 0 || total < 4) return;
            int sec = -1;
            for (int i = 0; i < 12; i++)
            {
                int d = Math.Abs(i - top); d = Math.Min(d, 12 - d);
                if (d < 2 || bw[i] < total * 0.06) continue;
                if (sec < 0 || bw[i] > bw[sec]) sec = i;
            }
            float dh, ds, dl;
            RgbToHsl((int)(br[top] / bw[top]), (int)(bg[top] / bw[top]), (int)(bb[top] / bw[top]), out dh, out ds, out dl);
            if (ds < 0.18f) return;   // sampul hitam-putih: aksen putih
            gray = false;
            acc = Foreground(dh, ds, dl, (float)meanL);
            if (sec >= 0)
            {
                float sh, ss, sl;
                RgbToHsl((int)(br[sec] / bw[sec]), (int)(bg[sec] / bw[sec]), (int)(bb[sec] / bw[sec]), out sh, out ss, out sl);
                acc2 = Foreground(sh, ss, sl, (float)meanL);
            }
            else acc2 = Foreground(dh + 20f, ds, dl, (float)meanL);
            wash = FromHsl(dh, Math.Min(0.70f, ds), Math.Max(0.30f, Math.Min(0.42f, dl)));
        }

        // ---------- sprite sampul per lagu ----------
        Bitmap artBig, artPrevBig, artTiny4, artTiny5, artTiny6;
        TextureBrush artBigBrush;
        long artFadeStart;
        readonly Dictionary<long, Bitmap> spriteCache = new Dictionary<long, Bitmap>();
        float spriteS;

        bool ArtFading { get { return artPrevBig != null && Secs(Stopwatch.GetTimestamp() - artFadeStart) < 0.25f; } }

        // Dipanggil SetArt: salinan milik notch (sampul asli dimiliki MediaState dan bisa dibuang kapan saja).
        void BuildArtAssets(Bitmap src)
        {
            DisposeArtAssets(artBig != null && IsHandleCreated && view != View.Hidden && !fsHidden);
            if (src == null) { SetPalette(Color.FromArgb(220, 255, 255, 255), Color.FromArgb(150, 255, 255, 255), Color.FromArgb(255, 77, 77, 77), true); return; }
            try
            {
                int big = Math.Max(16, (int)Math.Ceiling(84 * Math.Max(1f, S)));
                artBig = Scaled(src, big);
                artTiny4 = Tiny(src, 4); artTiny5 = Tiny(src, 5); artTiny6 = Tiny(src, 6);
                Color a, a2, w; bool gray;
                ExtractPalette(src, out a, out a2, out w, out gray);
                SetPalette(a, a2, w, gray);
            }
            catch (Exception e) { Program.Log(e); DisposeArtAssets(false); }
        }

        static Bitmap Tiny(Bitmap src, int n)
        {
            Bitmap b = new Bitmap(n, n, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(b))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                float s = Math.Min(src.Width, src.Height);
                g.DrawImage(src, new RectangleF(0, 0, n, n), new RectangleF((src.Width - s) / 2f, (src.Height - s) / 2f, s, s), GraphicsUnit.Pixel);
            }
            return b;
        }

        void DisposeArtAssets(bool keepForFade)
        {
            if (artPrevBig != null) { artPrevBig.Dispose(); artPrevBig = null; }
            if (keepForFade && artBig != null) { artPrevBig = artBig; artFadeStart = Stopwatch.GetTimestamp(); KickVisual(); }
            else if (artBig != null) artBig.Dispose();
            artBig = null;
            if (artBigBrush != null) { artBigBrush.Dispose(); artBigBrush = null; }
            Bitmap[] t = { artTiny4, artTiny5, artTiny6 };
            foreach (Bitmap b in t) if (b != null) b.Dispose();
            artTiny4 = artTiny5 = artTiny6 = null;
            ClearSprites();
        }

        void ClearSprites()
        {
            foreach (Bitmap b in spriteCache.Values) b.Dispose();
            spriteCache.Clear();
        }

        // Sampul kecil (n x n) diperbesar bilinear ke w x h piksel, lalu topeng radial (pusat cx,cy, jari-jari rx,ry)
        // dan pudar di tepi kiri/bawah (fadeL/fadeB px) supaya tidak terpotong keras oleh klip. Hasil PArgb siap pakai.
        static Bitmap Blob(Bitmap tiny, int w, int h, float cx, float cy, float rx, float ry, float fadeL, float fadeB,
                           float darken, Color mix, float mixK, float alpha) { return Blob(tiny, w, h, cx, cy, rx, ry, fadeL, fadeB, darken, mix, mixK, alpha, 1f); }

        // core < 1: penuh sampai (1 - core) dari pusat, lalu turun halus ke 0 di tepi elips
        static Bitmap Blob(Bitmap tiny, int w, int h, float cx, float cy, float rx, float ry, float fadeL, float fadeB,
                           float darken, Color mix, float mixK, float alpha, float core)
        {
            Bitmap up = new Bitmap(w, h, PixelFormat.Format32bppArgb);
            using (Graphics g = Graphics.FromImage(up))
            using (ImageAttributes ia = new ImageAttributes())
            {
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.PixelOffsetMode = PixelOffsetMode.Half;
                // sampul diregangkan ke kotak elips (bukan seluruh sprite) supaya warnanya mengikuti posisi sampul
                Rectangle dst = new Rectangle((int)(cx - rx), (int)(cy - ry), (int)(rx * 2), (int)(ry * 2));
                g.DrawImage(tiny, dst, 0, 0, tiny.Width, tiny.Height, GraphicsUnit.Pixel, ia);
            }
            BitmapData bd = up.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.ReadWrite, PixelFormat.Format32bppArgb);
            Bitmap res = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            BitmapData rd = res.LockBits(new Rectangle(0, 0, w, h), ImageLockMode.WriteOnly, PixelFormat.Format32bppPArgb);
            try
            {
                byte[] row = new byte[w * 4];
                for (int y = 0; y < h; y++)
                {
                    Marshal.Copy(bd.Scan0 + y * bd.Stride, row, 0, w * 4);
                    float dy = (y + 0.5f - cy) / ry;
                    float fb = fadeB > 0 ? Math.Min(1f, Math.Max(0f, (h - y - 0.5f) / fadeB)) : 1f;
                    for (int x = 0; x < w; x++)
                    {
                        float dx = (x + 0.5f - cx) / rx;
                        float m = (1f - (float)Math.Sqrt(dx * dx + dy * dy)) / core;
                        if (m <= 0) { row[x * 4] = row[x * 4 + 1] = row[x * 4 + 2] = row[x * 4 + 3] = 0; continue; }
                        m = Math.Min(1f, m);
                        m = m * m * (3 - 2 * m);
                        float fl = fadeL > 0 ? Math.Min(1f, Math.Max(0f, (x + 0.5f) / fadeL)) : 1f;
                        float a = m * fb * fl * alpha;
                        float b = row[x * 4], gch = row[x * 4 + 1], r = row[x * 4 + 2];
                        b = (b * (1 - mixK) + mix.B * mixK) * darken; gch = (gch * (1 - mixK) + mix.G * mixK) * darken; r = (r * (1 - mixK) + mix.R * mixK) * darken;
                        row[x * 4] = (byte)Math.Min(255f, b * a); row[x * 4 + 1] = (byte)Math.Min(255f, gch * a);
                        row[x * 4 + 2] = (byte)Math.Min(255f, r * a); row[x * 4 + 3] = (byte)Math.Min(255f, 255f * a);
                    }
                    Marshal.Copy(row, 0, rd.Scan0 + y * rd.Stride, w * 4);
                }
            }
            finally { up.UnlockBits(bd); res.UnlockBits(rd); up.Dispose(); }
            return res;
        }

        Bitmap Sprite(long key, Func<Bitmap> make)
        {
            if (spriteS != S) { ClearSprites(); spriteS = S; }
            Bitmap b;
            if (spriteCache.TryGetValue(key, out b)) return b;
            if (spriteCache.Count >= 12) ClearSprites();
            try { b = make(); } catch (Exception e) { Program.Log(e); b = null; }
            if (b != null) spriteCache[key] = b;
            return b;
        }

        // Cahaya di belakang sampul: sampul 4x4/5x5 diperbesar ke (sisi) px, topeng radial.
        // baked = alfa yang sudah dimasukkan ke sprite (saat diam tidak perlu ColorMatrix).
        Bitmap GlowSprite(int px, float baked)
        {
            Bitmap tiny = px > 60 * S ? artTiny5 : artTiny4;
            if (tiny == null) return null;
            long key = (1L << 40) + px * 256L + (int)(baked * 255);
            return Sprite(key, delegate { return Blob(tiny, px, px, px / 2f, px / 2f, px / 2f, px / 2f, 0, 0, 1f, Color.Black, 0f, baked, 0.6f); });
        }

        // Wash (pendar warna sampul di latar): sprite selebar wDip x hDip dari kiri-atas badan, pusat (cx, cy) DIP.
        Bitmap WashSprite(float wDip, float hDip, float cx, float cy, float rx, float ry, float fade, float alpha)
        {
            if (artTiny6 == null) return null;
            int w = Math.Max(1, (int)Math.Ceiling(wDip * S)), h = Math.Max(1, (int)Math.Ceiling(hDip * S));
            long key = (2L << 40) ^ (w * 1000003L + h * 9176L + (long)(cx * 31) + (long)(cy * 17) * 7 + (long)(rx * 3) + (long)(alpha * 100));
            Bitmap tiny = artTiny6; Color mix = washTint; float sc = S / 2f;   // dihitung setengah resolusi (kabur juga), lalu diperbesar
            return Sprite(key, delegate
            {
                using (Bitmap half = Blob(tiny, Math.Max(1, w / 2), Math.Max(1, h / 2), cx * sc, cy * sc, rx * sc, ry * sc, fade * sc, fade * sc, 0.55f, mix, 0.35f, alpha))
                {
                    Bitmap full = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(full))
                    using (ImageAttributes ia = new ImageAttributes())
                    {
                        ia.SetWrapMode(WrapMode.TileFlipXY);
                        g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                        g.PixelOffsetMode = PixelOffsetMode.Half;
                        g.CompositingMode = CompositingMode.SourceCopy;
                        g.DrawImage(half, new Rectangle(0, 0, w, h), 0, 0, half.Width, half.Height, GraphicsUnit.Pixel, ia);
                    }
                    return full;
                }
            });
        }

        // Gambar sprite 1:1 di piksel bulat (cepat) dengan opasitas a.
        static void DrawSprite(Graphics g, Bitmap b, float x, float y, float a)
        {
            if (b == null || a <= 0.01f) return;
            InterpolationMode im = g.InterpolationMode;
            g.InterpolationMode = InterpolationMode.NearestNeighbor;
            Rectangle d = new Rectangle((int)Math.Round(x), (int)Math.Round(y), b.Width, b.Height);
            if (a >= 0.995f) g.DrawImage(b, d);
            else
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = a; ia.SetColorMatrix(cm);
                    g.DrawImage(b, d, 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, ia);
                }
            g.InterpolationMode = im;
        }

        static void DrawScaled(Graphics g, Bitmap b, RectangleF r, float a)
        {
            if (b == null || a <= 0.01f) return;
            using (ImageAttributes ia = new ImageAttributes())
            {
                ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = Math.Min(1f, a); ia.SetColorMatrix(cm);
                ia.SetWrapMode(WrapMode.TileFlipXY);
                g.DrawImage(b, new Rectangle((int)Math.Round(r.X), (int)Math.Round(r.Y), (int)Math.Round(r.Width), (int)Math.Round(r.Height)), 0, 0, b.Width, b.Height, GraphicsUnit.Pixel, ia);
            }
        }

        // ---------- sampul ----------
        // r = kotak akhir (piksel, sudah termasuk skala jeda/hover). dim 0..1 = bayangan hitam saat dijeda.
        void DrawArtAt(Graphics g, RectangleF r, float radDip, float alpha, float dim, float dimA)
        {
            if (alpha <= 0.01f || r.Width < 1) return;
            float rad = radDip * S * (r.Width / Math.Max(1f, (float)Math.Round(r.Width)));
            bool fading = artPrevBig != null;
            float ft = 1f;
            if (fading)
            {
                ft = Secs(Stopwatch.GetTimestamp() - artFadeStart) / 0.22f;
                if (ft >= 1f || ft < 0f) { artPrevBig.Dispose(); artPrevBig = null; fading = false; ft = 1f; }
            }
            if (artBig == null)
            {
                if (fading) FillArt(g, artPrevBig, r, rad, alpha);
                DrawArtPlaceholder(g, r, rad, alpha * (fading ? ft : 1f));
            }
            else
            {
                if (fading) FillArt(g, artPrevBig, r, rad, alpha);
                bool rest = !fading && !MotionBusy && g.Transform.IsIdentity && Math.Abs(r.Width - (float)Math.Round(r.Width)) < 0.01f;
                if (rest) DrawArtCached(g, r, radDip, alpha);
                else FillArt(g, artBig, r, rad, alpha * ft);
            }
            if (dim > 0.01f)
                using (GraphicsPath p = RoundRect(r, rad)) g.FillPath(Br(Color.FromArgb((int)(dimA * dim * alpha), 0, 0, 0)), p);
        }

        void FillArt(Graphics g, Bitmap src, RectangleF r, float rad, float alpha)
        {
            if (src == null) return;
            using (GraphicsPath p = RoundRect(r, rad))
            {
                if (alpha >= 0.995f && src == artBig)
                {
                    if (artBigBrush == null) artBigBrush = new TextureBrush(artBig, WrapMode.Clamp);
                    artBigBrush.ResetTransform();
                    artBigBrush.TranslateTransform(r.X, r.Y);
                    artBigBrush.ScaleTransform(r.Width / src.Width, r.Height / src.Height);
                    g.FillPath(artBigBrush, p);
                    return;
                }
                using (ImageAttributes ia = new ImageAttributes())
                {
                    ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = Math.Min(1f, alpha); ia.SetColorMatrix(cm);
                    using (TextureBrush tb = new TextureBrush(src, new Rectangle(0, 0, src.Width, src.Height), ia))
                    {
                        tb.WrapMode = WrapMode.Clamp;
                        tb.TranslateTransform(r.X, r.Y);
                        tb.ScaleTransform(r.Width / src.Width, r.Height / src.Height);
                        g.FillPath(tb, p);
                    }
                }
            }
        }

        // Saat diam: bitmap bulat seukuran pas (sekali per ukuran), disalin 1:1.
        void DrawArtCached(Graphics g, RectangleF r, float radDip, float alpha)
        {
            int px = Math.Max(1, (int)Math.Round(r.Width));
            int key = px * 64 + (int)Math.Round(radDip * 2);
            Bitmap a;
            if (!artCache.TryGetValue(key, out a))
            {
                if (artCache.Count > 8) ClearArtCache();
                a = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
                using (Graphics ag = Graphics.FromImage(a))
                using (GraphicsPath clip = RoundRect(new RectangleF(0, 0, px, px), radDip * S))
                using (TextureBrush tb = new TextureBrush(artBig, WrapMode.Clamp))
                {
                    ag.SmoothingMode = SmoothingMode.AntiAlias;
                    ag.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    ag.PixelOffsetMode = PixelOffsetMode.HighQuality;
                    tb.ScaleTransform(px / (float)artBig.Width, px / (float)artBig.Height);
                    ag.FillPath(tb, clip);
                }
                artCache[key] = a;
            }
            DrawSprite(g, a, r.X, r.Y, alpha);
        }

        void DrawArtPlaceholder(Graphics g, RectangleF r, float rad, float alpha)
        {
            using (GraphicsPath p = RoundRect(r, rad))
            using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(r.X, r.Y - 1, r.Width, r.Height + 2),
                       Color.FromArgb((int)(52 * alpha), 255, 255, 255), Color.FromArgb((int)(26 * alpha), 255, 255, 255), 90f))
                g.FillPath(lb, p);
            IconNote(g, r.X + r.Width / 2f, r.Y + r.Height / 2f, r.Width * 0.42f, Color.FromArgb((int)(150 * alpha), 255, 255, 255));
        }

        // Cahaya + sampul + bayangan jeda. kind: ukuran glow mengikuti lebar sampul.
        void DrawArtWithGlow(Graphics g, RectangleF r, float radDip, float alpha, float pausedK, float hoverK, bool glow)
        {
            float wd = r.Width / S;   // 22 (kompak) .. 84 (lebar)
            if (glow && artTiny4 != null && alpha > 0.02f)
            {
                float extra, dy, baseA;
                GlowParams(wd, out extra, out dy, out baseA);
                float ga = (baseA + 30f / 255f * hoverK) * (1f - 0.55f * pausedK) * alpha;
                RectangleF gr = new RectangleF(r.X - extra / 2f * S, r.Y - extra / 2f * S + dy * S, r.Width + extra * S, r.Height + extra * S);
                int px = (int)Math.Round(gr.Width);
                bool moving = MotionBusy || !g.Transform.IsIdentity;
                Bitmap gs = moving ? GlowSprite((int)Math.Round(108 * S), 1f) : GlowSprite(px, baseA);
                if (gs != null)
                {
                    if (!moving && gs.Width == px) DrawSprite(g, gs, gr.X, gr.Y, ga / baseA);
                    else DrawScaled(g, gs, gr, ga);
                }
            }
            DrawArtAt(g, r, radDip, alpha, pausedK, wd > 40 ? 90 : 100);
        }

        // Glow: 22 DIP (kompak) -> 34, alfa 115; 84 DIP (lebar) -> 108, turun 8 DIP, alfa 140.
        static void GlowParams(float wd, out float extra, out float dy, out float baseA)
        {
            float t = Math.Max(0f, Math.Min(1f, (wd - 22f) / 62f));
            extra = 12f + 12f * t; dy = 8f * t;
            baseA = (float)Math.Round((115f + 25f * t) / 255f * 32f) / 32f;
        }

        // Sprite dibuat SEBELUM gerak dimulai (Go), supaya frame pertama animasi tidak tersendat (~2-3 ms sekali per lagu).
        void PrewarmSprites(View v)
        {
            if (artTiny4 == null || media == null || media.Title.Length == 0 || fsHidden) return;
            try
            {
                EnsureVisFonts();
                float wd = 0;
                if (v == View.Expanded)
                {
                    int k = MainKind();
                    float top = k == 2 ? 14 : k == 4 ? 44 : -1;
                    if (top < 0) return;
                    WashSprite(270, top + MusicBottom() + 14, Pad + 42 + 40, top + 44, 150, 108, 26, 0.42f);
                    wd = 84;
                }
                else if (v == View.PeekTrack) { WashSprite(250, 64, 72, 32, 170, 66, 14, 60 / 255f); wd = 44; }
                else if (v == View.Compact) wd = 22;
                else return;
                float extra, dy, baseA;
                GlowParams(wd, out extra, out dy, out baseA);
                GlowSprite((int)Math.Round(108 * S), 1f);
                GlowSprite((int)Math.Round((wd + extra) * S), baseA);
            }
            catch (Exception e) { Program.Log(e); }
        }

        // ---------- gelombang (visualizer) ----------
        static readonly float[] WaveStill = { 0.45f, 0.9f, 0.6f, 1f, 0.5f };
        readonly float[] waveH = { 0.45f, 0.9f, 0.6f, 1f, 0.5f }, waveT = { 0.45f, 0.9f, 0.6f, 1f, 0.5f }, waveNext = new float[5];
        readonly Random waveRnd = new Random();
        LinearGradientBrush waveBrush; int waveBrushKey;

        bool WaveLive { get { return barsTick.Enabled && media != null && media.Playing && BarsWanted(); } }
        float WaveRest(int i) { return media != null && media.Playing ? WaveStill[i] : 0.18f; }

        void WaveStep(float dt)
        {
            bool live = WaveLive;
            float k = 1f - (float)Math.Exp(-dt / (live ? 0.055f : 0.12f));
            for (int i = 0; i < 5; i++)
            {
                if (live)
                {
                    waveNext[i] -= dt;
                    if (waveNext[i] <= 0)
                    {
                        waveNext[i] = 0.09f + (float)waveRnd.NextDouble() * 0.11f;
                        float tg = 0.25f + 0.75f * (float)Math.Pow(waveRnd.NextDouble(), 0.8);
                        if (i == 1 || i == 3) tg = Math.Min(1f, tg * 1.1f);
                        waveT[i] = tg;
                    }
                }
                else waveT[i] = WaveRest(i);
                waveH[i] += (waveT[i] - waveH[i]) * k;
            }
        }

        bool WaveAtRest()
        {
            for (int i = 0; i < 5; i++) if (Math.Abs(waveH[i] - WaveRest(i)) > 0.005f) return false;
            return true;
        }

        // Jam visualizer: hidup selama diizinkan, atau sampai batang selesai turun ke posisi diam.
        void UpdateBars()
        {
            bool want = BarsWanted();
            bool settle = !want && Settings.NotchBars && view != View.Hidden && !fsHidden && ScreenLive && !WaveAtRest();
            if ((want || settle) && !barsTick.Enabled) barsTick.Start();
            else if (!want && !settle && barsTick.Enabled) barsTick.Stop();
        }

        // Kotak (piksel), n batang (4 atau 5; batang ke-5 memudar masuk dengan fifth).
        void DrawWave(Graphics g, RectangleF box, float fifth, float alpha)
        {
            NoteBars(box);
            if (!barsTick.Enabled) for (int i = 0; i < 5; i++) waveH[i] = WaveRest(i);
            int n = fifth > 0.02f ? 5 : 4;
            // 4 batang 2,5/2 (16 DIP) <-> 5 batang 3/2,5 (25 DIP), menyesuaikan lebar kotak
            float f = Math.Max(0f, Math.Min(1f, fifth));
            float bw = 2.5f + 0.5f * f, gap = 2f + 0.5f * f;
            float k = box.Width / ((4 + f) * bw + (3 + f) * gap);
            bw *= k; gap *= k;
            Color c1 = WithA(accent, alpha * curA), c2 = WithA(accent2, alpha * curA);
            int key = c1.ToArgb() ^ (c2.ToArgb() * 31) ^ ((int)box.Y * 7919) ^ ((int)box.Height * 104729);
            if (waveBrush == null || waveBrushKey != key)
            {
                if (waveBrush != null) waveBrush.Dispose();
                waveBrush = new LinearGradientBrush(new RectangleF(box.X, box.Y - 1, box.Width, box.Height + 2), c1, c2, 90f);
                waveBrushKey = key;
            }
            float cy = box.Y + box.Height / 2f, x = box.X;
            for (int i = 0; i < n; i++)
            {
                float hv = Math.Max(0.12f, Math.Min(1f, waveH[i]));
                float h = Math.Max(bw, box.Height * hv);
                RectangleF br = new RectangleF(x, cy - h / 2f, bw, h);
                if (i == 4 && fifth < 0.98f)
                {
                    Color f1 = WithA(c1, fifth);
                    using (GraphicsPath p = RoundRect(br, bw / 2f)) g.FillPath(Br(f1), p);
                }
                else using (GraphicsPath p = RoundRect(br, bw / 2f)) g.FillPath(waveBrush, p);
                x += bw + gap;
            }
        }

        // ---------- ikon vektor (tajam di semua DPI, tidak tergantung font) ----------
        void IconPlay(Graphics g, float cx, float cy, float s, Color c)
        {
            // segitiga membulat, sedikit ke kanan (pusat optik)
            float h = s, w = s * 0.88f, x0 = cx - w * 0.42f, y0 = cy - h / 2f;
            using (GraphicsPath p = new GraphicsPath())
            {
                p.AddPolygon(new PointF[] { new PointF(x0, y0), new PointF(x0 + w, cy), new PointF(x0, y0 + h) });
                using (Pen pn = new Pen(c, s * 0.16f)) { pn.LineJoin = LineJoin.Round; g.FillPath(Br(c), p); g.DrawPath(pn, p); }
            }
        }

        void IconPause(Graphics g, float cx, float cy, float s, Color c)
        {
            float bw = s * 0.30f, gap = s * 0.24f, h = s * 0.95f;
            using (GraphicsPath p = RoundRect(new RectangleF(cx - gap / 2f - bw, cy - h / 2f, bw, h), bw * 0.35f)) g.FillPath(Br(c), p);
            using (GraphicsPath p = RoundRect(new RectangleF(cx + gap / 2f, cy - h / 2f, bw, h), bw * 0.35f)) g.FillPath(Br(c), p);
        }

        // Mundur / maju: dua segitiga (gaya Apple).
        void IconSkip(Graphics g, float cx, float cy, float s, Color c, bool forward)
        {
            float h = s * 0.66f, w = s * 0.54f, dir = forward ? 1 : -1;
            using (GraphicsPath p = new GraphicsPath())
            {
                for (int k = 0; k < 2; k++)
                {
                    float xb = cx + dir * (k == 0 ? -w : 0);   // pangkal segitiga
                    p.AddPolygon(new PointF[] { new PointF(xb, cy - h / 2f), new PointF(xb + dir * w, cy), new PointF(xb, cy + h / 2f) });
                }
                g.FillPath(Br(c), p);
            }
        }

        void IconStop(Graphics g, float cx, float cy, float s, Color c)
        {
            float d = s * 0.72f;
            using (GraphicsPath p = RoundRect(Centered(cx, cy, d, d), d * 0.22f)) g.FillPath(Br(c), p);
        }

        void IconX(Graphics g, float cx, float cy, float s, Color c, float stroke)
        {
            float h = s / 2f;
            Pen p = PnRound(c, stroke);
            g.DrawLine(p, cx - h, cy - h, cx + h, cy + h);
            g.DrawLine(p, cx - h, cy + h, cx + h, cy - h);
        }

        void IconCheck(Graphics g, float cx, float cy, float s, Color c, float stroke)
        {
            Pen p = PnRound(c, stroke);
            g.DrawLines(p, new PointF[] { new PointF(cx - s * 0.42f, cy + s * 0.02f), new PointF(cx - s * 0.12f, cy + s * 0.32f), new PointF(cx + s * 0.44f, cy - s * 0.30f) });
        }

        void IconChevron(Graphics g, float cx, float cy, float s, Color c, float stroke, bool right)
        {
            Pen p = PnRound(c, stroke);
            float d = right ? 1 : -1, w = s * 0.28f, h = s * 0.5f;
            g.DrawLines(p, new PointF[] { new PointF(cx - d * w, cy - h), new PointF(cx + d * w, cy), new PointF(cx - d * w, cy + h) });
        }

        void IconBolt(Graphics g, float bx, float by, float bw, float bh, Color c)
        {
            PointF[] bolt = {
                new PointF(bx + bw * 0.62f, by), new PointF(bx, by + bh * 0.56f), new PointF(bx + bw * 0.45f, by + bh * 0.56f),
                new PointF(bx + bw * 0.36f, by + bh), new PointF(bx + bw, by + bh * 0.42f), new PointF(bx + bw * 0.55f, by + bh * 0.42f) };
            g.FillPolygon(Br(c), bolt);
        }

        // Not musik (pengganti sampul kosong).
        void IconNote(Graphics g, float cx, float cy, float s, Color c)
        {
            float hd = s * 0.34f;
            g.FillEllipse(Br(c), cx - s * 0.36f, cy + s * 0.16f, hd * 1.2f, hd);
            g.FillEllipse(Br(c), cx + s * 0.10f, cy + s * 0.04f, hd * 1.2f, hd);
            float st = Math.Max(1f, s * 0.09f);
            g.FillRectangle(Br(c), cx - s * 0.36f + hd * 1.2f - st, cy - s * 0.40f, st, s * 0.74f);
            g.FillRectangle(Br(c), cx + s * 0.10f + hd * 1.2f - st, cy - s * 0.52f, st, s * 0.74f);
            using (GraphicsPath p = new GraphicsPath())
            {
                float x1 = cx - s * 0.36f + hd * 1.2f - st, x2 = cx + s * 0.10f + hd * 1.2f;
                p.AddPolygon(new PointF[] { new PointF(x1, cy - s * 0.40f), new PointF(x2, cy - s * 0.52f), new PointF(x2, cy - s * 0.34f), new PointF(x1, cy - s * 0.22f) });
                g.FillPath(Br(c), p);
            }
        }

        // Baterai: garis luar, kepala, isi (frac 0..1).
        void IconBattery(Graphics g, RectangleF bat, float frac, Color outline, Color fill)
        {
            using (GraphicsPath p = RoundRect(bat, 3.5f * S * bat.Height / (13f * S))) g.DrawPath(Pn(outline, 1.2f * S), p);
            float cy = bat.Y + bat.Height / 2f;
            using (GraphicsPath nub = RoundRect(new RectangleF(bat.Right + 1.3f * S, cy - bat.Height * 0.19f, 1.8f * S, bat.Height * 0.38f), 0.8f * S)) g.FillPath(Br(outline), nub);
            RectangleF inner = bat; inner.Inflate(-2.1f * S, -2.1f * S);
            float fw = inner.Width * Math.Max(0f, Math.Min(1f, frac));
            if (fw > 0.5f)
                using (GraphicsPath p = RoundRect(new RectangleF(inner.X, inner.Y, Math.Max(1.6f * S, fw), inner.Height), 1.6f * S)) g.FillPath(Br(fill), p);
        }

        // Cincin progres (timer fokus): lintasan oranye redup + busur, ujung bulat, searah jarum jam dari atas.
        void Ring(Graphics g, RectangleF r, float stroke, float frac, Color c, int trackA)
        {
            r.Inflate(-stroke / 2f, -stroke / 2f);
            g.DrawEllipse(Pn(Tk(c, trackA), stroke), r);
            if (frac > 0.001f) g.DrawArc(PnRound(Tk(c, 255), stroke), r, -90, 360 * Math.Min(1f, frac));
        }

        float FocusFrac()
        {
            double total = Math.Max(1, focusMinutes * 60.0);
            return (float)Math.Max(0, Math.Min(1, 1 - FocusLeft.TotalSeconds / total));
        }

        void DisposeArt()
        {
            DisposeArtAssets(false);
            DisposeVisFonts();
            if (vBrush != null) { vBrush.Dispose(); vBrush = null; }
            if (vPen != null) { vPen.Dispose(); vPen = null; }
            if (waveBrush != null) { waveBrush.Dispose(); waveBrush = null; }
            if (measureG != null) { measureG.Dispose(); measureG = null; }
            if (measureBmp != null) { measureBmp.Dispose(); measureBmp = null; }
        }
    }
}
