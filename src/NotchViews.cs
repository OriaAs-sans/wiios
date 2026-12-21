using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Wiios
{
    // Tampilan notch (desain "Notch 2", DESIGN.md §1-§3). Semua ukuran DIP (x S).
    //   - Isi tiap keadaan ditata terhadap ukuran TARGET (bukan bentuk yang sedang bergerak), berpusat di tengah jendela,
    //     lalu dipotong ke kotak dalam badan. Isi baru muncul: alfa + skala 0,96 -> 1 + geser -6 -> 0 DIP.
    //   - Sampul & gelombang digambar sebagai lapisan "matched geometry": berpindah tempat dengan pegas saat notch
    //     berubah keadaan (kompak <-> intip lagu <-> lebar), bukan memudar.
    //   - Tiap tombol: hover (isi putih a18 mendekat 60 ms), tekan (skala pegas 0,94), sasaran klik >= 28 DIP.
    internal sealed partial class Notch
    {
        const float Pad = 14;
        bool heroArtInline;                      // ganti tab: sampul ikut isi tab (bukan lapisan matched)
        bool artFlight, waveFlight;              // sedang berpindah antar keadaan
        float artShownA, waveShownA;             // opasitas lapisan pada frame lalu
        RectangleF waveFastBox; float waveFastFifth; Rectangle waveFastDirty; Color waveFastBase;
        bool barsOnlyPaint;                      // PaintNow(true): hanya kotak gelombang
        long viewSince;                          // waktu (QPC) view sekarang dimulai
        long levelAt;                            // waktu level volume/kecerahan terakhir berubah
        bool scrubbing; float scrubFrac; float seekLast; long seekHoldUntil; float seekHoldFrac; DateTime seekIssuedUtc;
        float hoverX;                            // posisi kursor (piksel) untuk tooltip waktu
        string dragOutId;
        long calShiftTs; int calDir;
        DateTime noteSavedAt = DateTime.MinValue;
        readonly Dictionary<string, bool> scLast = new Dictionary<string, bool>();

        static float Clamp01(float x) { return x < 0 ? 0 : x > 1 ? 1 : x; }
        static float EaseOut3(float t) { t = Clamp01(t); float u = 1 - t; return 1 - u * u * u; }
        static float SecsSince(long ts) { return Secs(Stopwatch.GetTimestamp() - ts); }

        static float ShoulderDip(float h) { return h <= 32 ? 4 + 2 * h / 32f : Math.Min(10f, 6 + 4 * (h - 32) / 68f); }

        float PausedK() { return Spr("paused", media != null && media.PlayingKnown && !media.Playing ? 1f : 0f, SpPause); }

        // Kotak tata letak (piksel) tempat isi view v digambar. Kompak mengikuti bentuk yang sedang bergerak (elemen ikut
        // tepi saat lebarnya berubah) kecuali saat isinya baru muncul; yang lain memakai ukuran target.
        RectangleF ViewRect(View v, bool outgoing)
        {
            float w, h;
            if (outgoing) { w = outW; h = outH; }
            else if (v == View.Compact && !fadeContent) { w = curW; h = curH; }
            else { w = toW; h = toH; }
            return new RectangleF((WinRect.Width - w * S) / 2f, 0, w * S, h * S);
        }

        // ================================================================== render
        void RenderVisual(Graphics g)
        {
            if (WaveFastPath(g)) return;
            btns.Clear();
            PaintSetup(g);
            EnsureVisFonts();
            vFrame++;
            if ((vFrame & 1023) == 0) PruneSprings();
            inRender = true;
            waveFastBox = RectangleF.Empty;
            try { RenderCore(g); }
            finally { inRender = false; }
            if (VisualBusy) KickVisual();
        }

        void RenderCore(Graphics g)
        {
            if (curH < 0.5f || curW < 1f)
            {   // tersembunyi: jendela transparan penuh, klik tembus. Rak aktif: garis 1 px (alpha 1, tak terlihat)
                // di tepi atas tengah supaya file yang diseret ke sana bisa diterima notch.
                artShownA = waveShownA = 0;
                if (StripWanted())
                {
                    g.SmoothingMode = SmoothingMode.None;
                    g.FillRectangle(Br(Color.FromArgb(1, 0, 0, 0)), StripRect());
                }
                return;
            }
            g.PixelOffsetMode = PixelOffsetMode.Half;
            RectangleF b = Body();
            float r = Math.Min(curR * S, Math.Min(b.Height, b.Width / 2f));
            float sh = Math.Min(ShoulderDip(curH) * S, b.Height / 2f);
            float k = Clamp01((curH - 40f) / 50f);
            if (k > 0.02f)
            {
                int a = (int)Math.Round(k * 8) * (Theme.Dark ? 18 : 12);   // bertingkat: templat bayangan di-cache per tingkat
                if (a > 0) DrawShadow(g, b, r, a);
            }
            bool music = ShowsMusic();
            float hv = Approach("bodyhv", bodyHover && view != View.Expanded ? 1f : 0f, 0.06f);
            using (GraphicsPath p = NotchPath(b, r, sh))
            {
                g.FillPath(Br(Color.Black), p);
                if (k > 0.02f && Theme.Dark)
                {   // garis tipis hanya di sisi & bawah (bukan tepi atas layar / bahu), diwarnai aksen saat ada lagu
                    Color key = music && !artGray ? WithA(Color.FromArgb(46, accent.R, accent.G, accent.B), k) : Color.FromArgb((int)(26 * k), 255, 255, 255);
                    GraphicsState st = g.Save();
                    g.IntersectClip(new RectangleF(b.X - 2 * S, sh, b.Width + 4 * S, b.Height + 2 * S));
                    g.DrawPath(Pn(key, Math.Max(1f, S)), p);
                    g.Restore(st);
                }
                if (hv > 0.01f) g.FillPath(Br(Color.FromArgb((int)(14 * hv), 255, 255, 255)), p);
                waveFastBase = Color.FromArgb(255, (int)Math.Round(14 * hv), (int)Math.Round(14 * hv), (int)Math.Round(14 * hv));

                RectangleF inset = InsetRect(b, r);
                DrawBackdrop(g, inset);
                DrawOutgoing(g, b);   // isi view sebelumnya memudar keluar (NotchMotion.cs)
                if (curA > 0.02f)
                {
                    GraphicsState st = g.Save();
                    g.IntersectClip(inset);
                    if (curA < 0.999f)
                    {   // isi baru: skala 0,96 -> 1 dan geser -6 -> 0 DIP, berporos di tengah atas
                        // skala dibulatkan ke 0,01 dan geser ke piksel utuh: cache glyph teks terpakai ulang (skala baru tiap
                        // frame = semua huruf dirasterisasi ulang, beberapa ms per frame)
                        float sc = (float)Math.Round((0.96f + 0.04f * curA) * 100f) / 100f, cx = WinRect.Width / 2f;
                        g.TranslateTransform(cx, (float)Math.Round(-6 * S * (1f - curA)));
                        g.ScaleTransform(sc, sc);
                        g.TranslateTransform(-cx, 0);
                    }
                    DrawContent(g, ViewRect(view, false));
                    g.Restore(st);
                }
                DrawMatched(g, p, inset);
            }
        }

        // Wash (pendar sampul) di belakang semua isi. Pudar tanpa ColorMatrix (mahal untuk gambar sebesar ini): wash
        // digambar penuh lalu ditutup hitam transparan (1 - a). Benar karena di bawahnya hanya badan hitam.
        void DrawBackdrop(Graphics g, RectangleF inset)
        {
            if (media == null || media.Title.Length == 0 || artTiny6 == null) return;
            float pk = PausedK();
            Bitmap w; float k;
            GraphicsState st = g.Save();
            g.IntersectClip(inset);
            RectangleF lay = ViewRect(view, false);
            if (curA > 0.01f && WashFor(view, out w, out k))
            {
                float a = Clamp01(curA * k) * (1f - 0.6f * pk);
                DrawSprite(g, w, lay.X, lay.Y, 1f);
                if (a < 0.995f)
                    g.FillRectangle(Br(Color.FromArgb((int)Math.Round(255 * (1f - a)), 0, 0, 0)), (float)Math.Round(lay.X), (float)Math.Round(lay.Y), w.Width, w.Height);
            }
            if (outView != View.Hidden && outA > 0.02f && WashFor(outView, out w, out k))
            {
                RectangleF ol = ViewRect(outView, true);
                DrawSprite(g, w, ol.X, ol.Y, outA * k * (1f - 0.6f * pk));   // hanya ~100 ms
            }
            g.Restore(st);
        }

        bool WashFor(View v, out Bitmap spr, out float k)
        {
            spr = null; k = 0;
            if (v == View.PeekTrack) { spr = WashSprite(250, 64, 72, 32, 170, 66, 14, 60 / 255f); k = 1; return spr != null; }
            if (v != View.Expanded) return false;
            int mk = MainKind();
            float top;
            if (mk == 2) { top = 14; k = 1; }
            else if (mk == 4)
            {
                top = 44;
                int t = ShownTab();
                if (HomeTabAnimating())
                {
                    float ms = tabFade.ElapsedMilliseconds;
                    if (t == TabMusic) k = EaseOut3(ms / 180f);
                    else if (prevTab == TabMusic) k = 1f - EaseOut3(ms / 110f);
                    else return false;
                }
                else if (t == TabMusic) k = 1;
                else return false;
            }
            else return false;
            spr = WashSprite(270, top + MusicBottom() + 14, Pad + 42 + 40, top + 44, 150, 108, 26, 0.42f);
            return spr != null;
        }

        // Klip isi: kotak di dalam badan (0,3 r dari sudut bawah), supaya isi tidak keluar dari bentuk bulat.
        RectangleF InsetRect(RectangleF b, float r)
        {
            float i = 0.3f * r;
            return new RectangleF(b.X + i, b.Y, Math.Max(0, b.Width - 2 * i), Math.Max(0, b.Height - i));
        }

        bool ShowsMusic()
        {
            RectangleF t; float rad;
            return ArtSpec(view, ViewRect(view, false), out t, out rad);
        }

        // Hanya batang visualizer berubah: isi kotaknya dengan warna badan lalu gambar batang (tanpa render penuh).
        bool WaveFastPath(Graphics g)
        {
            if (!barsOnlyPaint || PaintClip.IsEmpty || waveFastBox.IsEmpty || PaintClip != waveFastDirty) return false;
            g.SetClip(PaintClip);
            g.CompositingMode = CompositingMode.SourceCopy;
            g.FillRectangle(Br(waveFastBase), PaintClip);
            g.CompositingMode = CompositingMode.SourceOver;
            barsDirty = Rectangle.Empty;
            DrawWave(g, waveFastBox, waveFastFifth, 1f);
            barsDirty = waveFastDirty;
            return true;
        }

        // ================================================================== lapisan matched geometry
        bool ArtSpec(View v, RectangleF lay, out RectangleF r, out float rad)
        {
            r = RectangleF.Empty; rad = 6;
            if (media == null || media.Title.Length == 0) return false;
            switch (v)
            {
                case View.Compact:
                    if (!HasMedia) return false;
                    r = new RectangleF(lay.X + 7 * S, lay.Y + lay.Height / 2f - 11 * S, 22 * S, 22 * S); rad = 6; return true;
                case View.PeekTrack:
                    r = R(lay, 10, 10, 44, 44); rad = 12; return true;
                case View.Expanded:
                    {
                        float top = MusicTop();
                        if (top < 0) return false;
                        r = R(lay, Pad, top + 2, 84, 84); rad = 14; return true;
                    }
            }
            return false;
        }

        bool WaveSpec(View v, RectangleF lay, out RectangleF box, out float fifth)
        {
            box = RectangleF.Empty; fifth = 0;
            if (media == null || media.Title.Length == 0) return false;
            switch (v)
            {
                case View.Compact:
                    {
                        if (!HasMedia) return false;
                        float mr = CompactMusicRight(lay), cy = lay.Y + lay.Height / 2f;
                        box = new RectangleF(mr - 26 * S, cy - 7 * S, 16 * S, 14 * S); return true;
                    }
                case View.PeekTrack:
                    box = R(lay, lay.Width / S - 36, 23, 24, 18); fifth = 1; return true;
                case View.Expanded:
                    {
                        float top = MusicTop();
                        if (top < 0) return false;
                        box = R(lay, Pad + 387, top + 6, 25, 18); fifth = 1; return true;
                    }
            }
            return false;
        }

        // Puncak isi lagu (DIP) di notch lebar, -1 = lagu tidak tampil sebagai lapisan matched.
        float MusicTop()
        {
            int k = MainKind();
            if (k == 2) return 14;
            if (k == 4 && ShownTab() == TabMusic && media != null && media.Title.Length > 0 && !HomeTabAnimating()) return 44;
            return -1;
        }

        bool HomeTabAnimating() { return tabFading && prevTab >= 0 && tabFade.ElapsedMilliseconds < 190; }

        void DrawMatched(Graphics g, GraphicsPath body, RectangleF inset)
        {
            bool morph = outView != View.Hidden || fadeContent;
            RectangleF lay = ViewRect(view, false), olay = ViewRect(outView, true);
            bool oldOn = outView != View.Hidden && outA > 0.02f;

            // ---- sampul
            RectangleF t, ot = RectangleF.Empty; float rad, orad = 6;
            bool now = ArtSpec(view, lay, out t, out rad);
            bool old = oldOn && ArtSpec(outView, olay, out ot, out orad);
            if (!now && old) { t = ot; rad = orad; }
            float a = 0;
            if (now || old)
            {
                bool matched = now && (old || artShownA > 0.5f);
                if (now && old && morph) artFlight = true;
                bool snap = (now && !matched) || (!artFlight && view == View.Compact);
                float x = Spr("ax", t.X / S, SpArt, snap, 0.04f), y = Spr("ay", t.Y / S, SpArt, snap, 0.04f);
                float w = Spr("aw", t.Width / S, SpArt, snap, 0.04f), rr = Spr("ar", rad, SpArt, snap, 0.04f);
                if (Math.Abs(x - t.X / S) < 0.05f && Math.Abs(y - t.Y / S) < 0.05f && Math.Abs(w - t.Width / S) < 0.05f) artFlight = false;
                a = now ? (matched ? 1f : curA) : outA;
                if (a > 0.01f)
                {
                    float pk = PausedK();
                    float hv = view == View.Expanded && now ? HoverK("art") : 0f;
                    float sc = (1f - pk * (w < 40 ? 0.14f : 0.10f)) * (1f + 0.03f * hv) * (view == View.Expanded && now ? PressScale("art") : 1f);
                    RectangleF ar = new RectangleF(x * S, y * S, w * S, w * S);
                    RectangleF dr = Scale(ar, sc);
                    GraphicsState st = g.Save();
                    if (morph || artFlight) using (Region rg = new Region(body)) g.IntersectClip(rg);   // sedang pindah: potong ke bentuk
                    else g.IntersectClip(body.GetBounds());   // diam: sampul & glow sudah di dalam badan
                    DrawArtWithGlow(g, dr, rr * sc, a, pk, hv, true);
                    g.Restore(st);
                }
            }
            artShownA = a;

            // ---- gelombang
            RectangleF wb, owb = RectangleF.Empty; float f5, of5 = 0;
            bool wNow = WaveSpec(view, lay, out wb, out f5);
            bool wOld = oldOn && WaveSpec(outView, olay, out owb, out of5);
            if (!wNow && wOld) { wb = owb; f5 = of5; }
            float wa = 0;
            if (wNow || wOld)
            {
                bool matched = wNow && (wOld || waveShownA > 0.5f);
                if (wNow && wOld && morph) waveFlight = true;
                bool snap = (wNow && !matched) || (!waveFlight && view == View.Compact);
                float x = Spr("wx", wb.X / S, SpArt, snap, 0.04f), y = Spr("wy", wb.Y / S, SpArt, snap, 0.04f);
                float w = Spr("ww", wb.Width / S, SpArt, snap, 0.04f), h = Spr("wh", wb.Height / S, SpArt, snap, 0.04f);
                float ff = Spr("wf", f5, SpArt, snap, 0.01f);
                if (Math.Abs(x - wb.X / S) < 0.05f && Math.Abs(y - wb.Y / S) < 0.05f && Math.Abs(w - wb.Width / S) < 0.05f) waveFlight = false;
                wa = wNow ? (matched ? 1f : curA) : outA;
                if (wa > 0.01f)
                {
                    RectangleF box = new RectangleF(x * S, y * S, w * S, h * S);
                    GraphicsState st = g.Save();
                    g.IntersectClip(inset);
                    float keep = curA; curA = 1f;
                    DrawWave(g, box, ff, wa);
                    curA = keep;
                    g.Restore(st);
                    if (wa >= 0.999f && !morph && !waveFlight && curA >= 0.999f && g.Transform.IsIdentity)
                    { waveFastBox = box; waveFastFifth = ff; }
                }
            }
            waveShownA = wa;
            if (!waveFastBox.IsEmpty) waveFastDirty = barsDirty;
        }

        void PruneSprings()
        {
            List<string> dead = null;
            foreach (KeyValuePair<string, VSpring> kv in vsp)
                if (kv.Value.Frame < vFrame - 600) { if (dead == null) dead = new List<string>(); dead.Add(kv.Key); }
            if (dead != null) foreach (string k in dead) vsp.Remove(k);
        }

        static RectangleF Scale(RectangleF r, float s)
        {
            if (Math.Abs(s - 1f) < 0.0005f) return r;
            float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
            return new RectangleF(cx - r.Width * s / 2f, cy - r.Height * s / 2f, r.Width * s, r.Height * s);
        }

        // ================================================================== ukuran tiap keadaan
        void VisTargetSize(out float w, out float h, out float r)
        {
            switch (view)
            {
                case View.Hidden: w = Math.Max(curW * 0.55f, 80); h = 0; r = 8; return;
                case View.PeekTrack: w = 360; h = 64; r = 24; return;
                case View.PeekDone: w = 384; h = 68; r = 26; return;
                case View.PeekLevel: w = 300; h = 38; r = 17; return;
                case View.PeekCharge: w = 300; h = 38; r = 17; return;
                case View.Expanded:
                    {
                        float bw, bh; MainSize(out bw, out bh);
                        float extra = PrivRowH() + ShelfH();
                        w = extra > 0 ? Math.Max(420, bw) : bw;
                        h = bh + extra + (bh <= 0 && extra <= 0 ? 4 : 0);
                        r = 30; return;
                    }
                default: CompactSize(out w, out h, out r); return;
            }
        }

        static string Zeroed(string s)
        {
            char[] c = s.ToCharArray();
            for (int i = 0; i < c.Length; i++) if (char.IsDigit(c[i])) c[i] = '0';
            return new string(c);
        }
        float CompactTitleW() { return media == null ? 0 : Math.Min(150f, TextW(media.Title, vT12) / S); }
        float TimerDigitsW() { return TextW(Zeroed(FocusRunning ? FocusText() : SwText()), vT13) / S; }
        float MusicBlockW(bool withTimer) { float tw = CompactTitleW(); if (withTimer) tw = Math.Min(tw, 110); return 37 + tw + 12 + 16 + 10; }
        float TimerBlockW(bool afterMusic) { return afterMusic ? 10 + 16 + 8 + TimerDigitsW() + 12 : 36 + TimerDigitsW() + 14; }

        void CompactSize(out float w, out float h, out float r)
        {
            EnsureVisFonts();
            h = 32; r = 13;
            bool music = HasMedia, timer = FocusRunning || SwActive;
            float ex = ExtrasW();
            if (!music && !timer)
            {
                if (ex > 0) { w = ExtrasContentW() + 24; h = 26; r = 11; }
                else w = 150;
            }
            else
            {
                if (music && !timer) w = Math.Max(180, Math.Min(340, MusicBlockW(false)));
                else if (!music) w = TimerBlockW(false);
                else w = MusicBlockW(true) + 1 + TimerBlockW(true);
                w = Math.Min(420, w + ex);
            }
            if (bodyHover && view == View.Compact) { w += 8; h += 3; r += 1; }
        }

        float CompactMusicRight(RectangleF lay)
        {
            bool timer = FocusRunning || SwActive;
            return timer ? lay.X + MusicBlockW(true) * S : lay.Right - ExtrasW() * S;
        }

        // Isi kanan notch kompak: chip rak + titik privasi.
        float ExtrasContentW()
        {
            int dots = privacy == null ? 0 : (privacy.Mic ? 1 : 0) + (privacy.Cam ? 1 : 0);
            bool chip = ShelfChip;
            return (chip ? 28 : 0) + (chip && dots > 0 ? 10 : 0) + (dots > 0 ? dots * 6 + (dots - 1) * 10 : 0);
        }

        // ================================================================== kompak
        void DrawCompact(Graphics g, RectangleF lay)
        {
            bool music = HasMedia, timer = FocusRunning || SwActive;
            float cy = lay.Y + lay.Height / 2f;
            float ex = ExtrasW() * S;
            if (!music && !timer)
            {
                float cw = ExtrasContentW() * S;
                if (cw > 0) DrawExtrasAt(g, lay.X + (lay.Width - cw) / 2f, cy);
                return;
            }
            float mainRight = lay.Right - ex;
            if (ex > 0) DrawExtrasAt(g, mainRight + 2 * S, cy);
            float x0 = lay.X;
            if (music)
            {
                float mr = CompactMusicRight(lay);
                RectangleF hit = new RectangleF(x0 + 4 * S, cy - 14 * S, 28 * S, 28 * S);
                AddBtn("c:art", hit, true);
                float pk = PausedK();
                float tx = x0 + 37 * S, tw = mr - 38 * S - tx;
                DrawTitleSwap(g, "ct", media.Title, vT12, Lerp(W(242), W(158), pk), new RectangleF(tx, cy - 10 * S, tw, 20 * S));
                if (timer)
                {
                    g.FillRectangle(Br(W(28)), mr, cy - 7 * S, Math.Max(1f, S), 14 * S);
                    DrawTimerSlot(g, mr + 10 * S, cy, 16);
                }
            }
            else DrawTimerSlot(g, x0 + 8 * S, cy, 20);
        }

        // Cincin timer fokus (atau ikon stopwatch) + angka.
        void DrawTimerSlot(Graphics g, float x, float cy, float ring)
        {
            RectangleF ic = new RectangleF(x, cy - ring / 2f * S, ring * S, ring * S);
            RectangleF hit = ic; hit.Inflate((28 - ring) / 2f * S, (28 - ring) / 2f * S);
            AddBtn("c:ring", hit, true);
            float tx = x + (ring + 8) * S;
            if (FocusRunning)
            {
                bool paused = focusPausedLeft > TimeSpan.Zero;
                Ring(g, ic, (ring < 18 ? 2.2f : 2.5f) * S, FocusFrac(), Orange, 64);
                if (paused)
                {
                    float bh = 7 * S * ring / 20f, bw = 2 * S;
                    float icx = ic.X + ic.Width / 2f, icy = ic.Y + ic.Height / 2f;
                    g.FillRectangle(Br(Tk(Orange, 255)), icx - 2.5f * S, icy - bh / 2f, bw, bh);
                    g.FillRectangle(Br(Tk(Orange, 255)), icx + 0.5f * S, icy - bh / 2f, bw, bh);
                }
                TextL(g, FocusText(), vT13, Tk(Orange, paused ? 150 : 255), new RectangleF(tx, cy - 10 * S, 90 * S, 20 * S));
            }
            else
            {
                Glyph(g, "\uE916", ring < 18 ? vG14 : vG16, sw.IsRunning ? W(242) : W(158), ic);
                TextL(g, SwText(), vT13, sw.IsRunning ? W(242) : W(158), new RectangleF(tx, cy - 10 * S, 90 * S, 20 * S));
            }
        }

        void DrawExtrasAt(Graphics g, float x, float cy)
        {
            if (ShelfChip)
            {
                RectangleF chip = new RectangleF(x, cy - 10 * S, 28 * S, 20 * S);
                RectangleF hit = chip; hit.Inflate(2 * S, 4 * S);
                AddBtn("c:chip", hit, true);
                float hv = HoverK("c:chip");
                using (GraphicsPath p = RoundRect(chip, 10 * S)) g.FillPath(Br(W((int)(26 + 18 * hv))), p);
                Glyph(g, "\uE7B8", vG9, W(200), new RectangleF(chip.X + 3 * S, chip.Y, 12 * S, chip.Height));
                TextC(g, Shelf.Count > 0 ? Shelf.Count.ToString() : "\u2193", vC11b, W(242), new RectangleF(chip.X + 13 * S, chip.Y, 14 * S, chip.Height));
                x += 38 * S;
            }
            if (privacy != null && privacy.Mic) { PrivDot(g, x + 3 * S, cy, Orange); x += 16 * S; }
            if (privacy != null && privacy.Cam) PrivDot(g, x + 3 * S, cy, Green);
        }

        void PrivDot(Graphics g, float cx, float cy, Color c)
        {
            g.FillEllipse(Br(Tk(c, 60)), cx - 6 * S, cy - 6 * S, 12 * S, 12 * S);
            g.FillEllipse(Br(Tk(c, 255)), cx - 3 * S, cy - 3 * S, 6 * S, 6 * S);
        }

        // Judul berganti: yang lama naik & memudar, yang baru masuk dari bawah (220 ms).
        sealed class Swap { public string Shown, Prev; public long At; }
        readonly Dictionary<string, Swap> swaps = new Dictionary<string, Swap>();
        void DrawTitleSwap(Graphics g, string key, string text, Font f, Color c, RectangleF r)
        {
            text = text ?? "";
            Swap s;
            if (!swaps.TryGetValue(key, out s)) { s = new Swap(); s.Shown = text; swaps[key] = s; }
            if (s.Shown != text)
            {
                s.Prev = s.Shown; s.Shown = text; s.At = Stopwatch.GetTimestamp();
                if (curA > 0.5f) HoldFrames(0.24f); else s.Prev = null;
            }
            float t = s.Prev == null ? 1f : SecsSince(s.At) / 0.22f;
            if (t >= 1f) { s.Prev = null; TextL(g, text, f, c, r); return; }
            float e = EaseOut3(t);
            GraphicsState st = g.Save();
            g.IntersectClip(new RectangleF(r.X, r.Y - 2 * S, r.Width, r.Height + 4 * S));
            TextL(g, s.Prev, f, WithA(c, 1f - e), new RectangleF(r.X, r.Y - 6 * S * e, r.Width, r.Height));
            TextL(g, text, f, WithA(c, e), new RectangleF(r.X, r.Y + 6 * S * (1f - e), r.Width, r.Height));
            g.Restore(st);
        }

        // ================================================================== intip
        void DrawPeekTrack(Graphics g, RectangleF lay)
        {
            if (media == null) return;
            float W0 = lay.Width / S;
            AddBtn("art", R(lay, 10, 10, 44, 44), true);
            float tw = W0 - 66 - 36 - 12;
            DrawTitleSwap(g, "pt", media.Title, vT13, W(242), R(lay, 66, 12, tw, 20));
            TextL(g, ArtistLine(false), vB12, W(158), R(lay, 66, 32, tw, 18));
        }

        void DrawPeekDone(Graphics g, RectangleF lay)
        {
            float W0 = lay.Width / S;
            float sc = Spr("donechk", SecsSince(viewSince) > 0.12f ? 1f : 0.4f, SpCheck);
            float cx = lay.X + 32 * S, cy = lay.Y + 34 * S, d = 36 * S * sc;
            g.FillEllipse(Br(Tk(Green, 255)), cx - d / 2f, cy - d / 2f, d, d);
            IconCheck(g, cx, cy + 0.5f * S, 15 * S * sc, C(255, 0, 0, 0), 2.6f * S * Math.Max(0.4f, sc));
            float bw = TextW("Istirahat 5 mnt", vT12) / S + 28;
            float tw = W0 - 62 - 14 - 30 - 8 - bw - 10;
            TextL(g, "Sesi fokus selesai", vT13, W(242), R(lay, 62, 14, tw, 20));
            TextL(g, focusMinutes + " mnt beres \u00B7 rehat dulu", vC11, W(158), R(lay, 62, 35, tw, 16));
            RectangleF close = R(lay, W0 - 14 - 30, 19, 30, 30);
            RectangleF brk = R(lay, W0 - 14 - 30 - 8 - bw, 19, bw, 30);
            AddBtn("break", brk, true);
            float hv = HoverK("break");
            GraphicsState st = Press(g, "break", brk);
            using (GraphicsPath p = RoundRect(brk, 15 * S)) g.FillPath(Br(Lerp(Tk(Orange, 255), Tk(Color.FromArgb(255, 255, 185, 80), 255), hv)), p);
            TextC(g, "Istirahat 5 mnt", vT12, C(255, 0, 0, 0), brk);
            Unpress(g, st);
            IconButton(g, "dismiss", close, W(26), W(242), IcX, 11, true);
        }

        void DrawPeekLevel(Graphics g, RectangleF lay)
        {
            float W0 = lay.Width / S, cy = lay.Y + lay.Height / 2f;
            bool mute = levelKind == 0 && (levelMuted || levelValue == 0);
            string glyph = levelKind == 1 ? "\uE706" : mute ? "\uE74F" : "\uE767";
            Glyph(g, glyph, vG16, W(242), new RectangleF(lay.X + 11 * S, cy - 11 * S, 22 * S, 22 * S));
            bool changing = SecsSince(levelAt) < 0.3f;
            float th = Spr("lvth", changing ? 6f : 4f, SpThin, false, 0.02f);
            RectangleF track = new RectangleF(lay.X + 44 * S, cy - th * S / 2f, (W0 - 52 - 44) * S, th * S);
            using (GraphicsPath p = RoundRect(track, track.Height / 2f)) g.FillPath(Br(W(40)), p);
            float frac = Spr("lvl", Clamp01(levelValue / 100f), SpLevel);
            if (frac > 0.002f)
                using (GraphicsPath p = RoundRect(new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * Clamp01(frac)), track.Height), track.Height / 2f))
                    g.FillPath(Br(mute ? W(102) : W(242)), p);
            TextR(g, levelValue.ToString(), vT12, mute ? W(102) : W(242), new RectangleF(lay.Right - 48 * S, cy - 10 * S, 34 * S, 20 * S));
        }

        void DrawPeekNote(Graphics g, RectangleF lay)
        {
            float cy = lay.Y + lay.Height / 2f;
            float sw = TextW(noteS, vT12);
            TextL(g, Fit(noteT, vT12, lay.Width - 40 * S - sw - 8 * S), vT12, W(242), new RectangleF(lay.X + 16 * S, cy - 10 * S, lay.Width - 32 * S - sw - 8 * S, 20 * S));
            TextR(g, noteS, vT12, W(158), new RectangleF(lay.Right - 16 * S - sw - 2, cy - 10 * S, sw + 2, 20 * S));
        }

        void DrawPeekCharge(Graphics g, RectangleF lay)
        {
            if (noteMode) { DrawPeekNote(g, lay); return; }
            float cy = lay.Y + lay.Height / 2f;
            bool low = !chargePlugged && chargePct >= 0 && chargePct <= 20;
            float x = lay.X + 14 * S;
            if (chargePlugged) { IconBolt(g, x, cy - 7 * S, 9 * S, 14 * S, Tk(Green, 255)); x += 16 * S; }
            TextL(g, chargePlugged ? "Mengisi daya" : low ? "Baterai lemah" : "Baterai", vT12, W(242), new RectangleF(x, cy - 10 * S, 150 * S, 20 * S));
            string pct = chargePct >= 0 ? chargePct + "%" : "";
            float pw = TextW(pct, vT12);
            Color tint = chargePlugged ? Tk(Green, 255) : low ? Tk(cRed, 255) : W(242);
            RectangleF num = new RectangleF(lay.Right - 14 * S - pw - 2, cy - 10 * S, pw + 2, 20 * S);
            if (pct.Length > 0) TextR(g, pct, vT12, tint, num);
            float frac = chargePct < 0 ? 1f : chargePct / 100f, k = 1f;
            if (chargePlugged) k = EaseOut3((chargeAnim.ElapsedMilliseconds - 120) / 700f);
            RectangleF bat = new RectangleF(num.X - 8 * S - 29 * S, cy - 6.5f * S, 26 * S, 13 * S);
            IconBattery(g, bat, frac * k, W(158), tint);
        }

        // ================================================================== lebar
        void DrawExpanded(Graphics g, RectangleF lay)
        {
            int k = MainKind();
            float mw, mh; MainSize(out mw, out mh);
            if (k == 1 || k == 3) DrawFocusPanel(g, lay, 14, false);
            else if (k == 2) DrawMusicHero(g, lay, 14);
            else if (k == 4) DrawHome(g, lay);
            float y = lay.Y + mh * S;
            if (PrivRowH() > 0) { DrawPrivacyRow(g, lay, y, mh > 0); y += PrivRowH() * S; }
            if (ShelfH() > 0) DrawShelf(g, lay, y, mh > 0 || PrivRowH() > 0);
            if (DateTime.Now < volFlashUntil) DrawVolFlash(g, lay);
        }

        float MusicBottom()
        {
            bool tl = media != null && media.HasTimeline;
            return (tl ? 136 : 110) + (FocusRunning ? 54 : 0);
        }

        string SubLine()
        {
            if (media == null) return "";
            string s = media.App ?? "";
            if (!string.IsNullOrEmpty(media.Album) && media.Album != media.Title) s = s.Length > 0 ? s + " \u00B7 " + media.Album : media.Album;
            if (media.PlayingKnown && !media.Playing) s = s.Length > 0 ? "Dijeda \u00B7 " + s : "Dijeda";
            return s;
        }

        // Tampilan lagu (tab Musik & notch lebar klasik). top = puncak isi (DIP dari atas badan).
        void DrawMusicHero(Graphics g, RectangleF lay, float top)
        {
            if (media == null || media.Title.Length == 0) return;
            float W0 = lay.Width / S - 2 * Pad;   // 412
            RectangleF c = new RectangleF(lay.X + Pad * S, lay.Y + top * S, W0 * S, MusicBottom() * S);
            float pk = PausedK();
            bool tl = media.HasTimeline;
            RectangleF art = R(c, 0, 2, 84, 84);
            AddBtn("art", art, true);
            if (heroArtInline)
            {   // ganti tab: sampul & gelombang ikut isi tab
                DrawArtWithGlow(g, Scale(art, 1f - 0.10f * pk), 14, curA, pk, 0, true);
                DrawWave(g, R(c, 387, 6, 25, 18), 1f, 1f);
            }
            float colX = 100, colW = W0 - colX;
            DrawTitleSwap(g, "et", media.Title, vH15, W(242), R(c, colX, 1, W0 - 25 - 10 - colX, 22));
            TextL(g, media.Artist, vB125, W(158), R(c, colX, 24, colW, 20));
            TextL(g, SubLine(), vC11, W(102), R(c, colX, 43, colW, 16));
            if (tl) DrawScrubber(g, c, colX, colW);
            DrawTransport(g, c, colX, colW, tl ? 116 : 90);
            if (FocusRunning) DrawFocusChip(g, R(c, 0, (tl ? 136 : 110) + 10, W0, 44));
        }

        void DrawScrubber(Graphics g, RectangleF c, float colX, float colW)
        {
            RectangleF full = R(c, colX, 64, colW, 4);
            seekTrack = full;
            AddBtn("seek", R(c, colX - 6, 50, colW + 12, 30), true);
            bool active = hoverBtn == "seek" || scrubbing;
            float th = Spr("seekth", active ? 7f : 4f, SpThin, false, 0.02f);
            float cy = c.Y + 66 * S;
            RectangleF track = new RectangleF(full.X, cy - th * S / 2f, full.Width, th * S);
            float rr = track.Height / 2f;
            using (GraphicsPath p = RoundRect(track, rr)) g.FillPath(Br(W(40)), p);
            TimeSpan pos = media.CurrentPosition, len = media.Duration;
            float frac = len.Ticks > 0 ? (float)Math.Min(1, pos.TotalSeconds / len.TotalSeconds) : 0;
            if (scrubbing) frac = scrubFrac;
            else if (Stopwatch.GetTimestamp() < seekHoldUntil && media.PositionAt <= seekIssuedUtc) frac = seekHoldFrac;
            VSpring v;
            bool have = vsp.TryGetValue("seekfill", out v);
            bool settled = !have || v.V.Value == v.V.Target;
            // Pegas mengejar target yang terus bergerak tidak pernah "diam" menurut eps (lagu < ~160 dtk): selesai bila
            // sisa jaraknya < 0,25 dtk lagu (di bawah 1 px pada umumnya), supaya frame tidak terus berjalan.
            float gap = have ? Math.Abs(v.V.Value - frac) * (float)len.TotalSeconds : 0f;
            // lompatan diukur dalam detik (bukan pecahan trek): detak 1 dtk biasa langsung, seek/lompat >= 1,5 dtk pakai pegas
            bool snap = scrubbing || (settled && Math.Abs(frac - seekLast) * len.TotalSeconds < 1.5) || (!settled && gap < 0.25f);
            seekLast = frac;
            float shown = Clamp01(Spr("seekfill", frac, SpFill, snap, 0.0005f));
            float fw = Math.Max(track.Height, track.Width * shown);
            using (GraphicsPath p = RoundRect(new RectangleF(track.X, track.Y, fw, track.Height), rr))
            using (LinearGradientBrush lb = new LinearGradientBrush(new RectangleF(track.X - 1, track.Y - 1, track.Width + 2, track.Height + 2), WithA(accent2, curA), WithA(accent, curA), 0f))
                g.FillPath(lb, p);
            float kn = Spr("knob", active ? 1f : 0f, SpKnob);
            float kx = track.X + track.Width * shown;
            if (kn > 0.02f)
            {
                float d = 12 * S * kn, ring = 3 * S * kn;
                g.FillEllipse(Br(C((int)(90 * Clamp01(kn)), 0, 0, 0)), kx - d / 2f - ring, cy - d / 2f - ring, d + 2 * ring, d + 2 * ring);
                g.FillEllipse(Br(W(255)), kx - d / 2f, cy - d / 2f, d, d);
            }
            TimeSpan cur = scrubbing ? TimeSpan.FromTicks((long)(len.Ticks * (double)scrubFrac)) : pos;
            TextL(g, Fmt(cur), vC11, W(102), R(c, colX, 72, 80, 16));
            TextR(g, "\u2212" + Fmt(len - cur), vC11, W(102), R(c, colX + colW - 80, 72, 80, 16));
            // tooltip waktu (P2)
            float tk = Spr("seektip", active ? 1f : 0f, SpKnob);
            if (tk > 0.02f && len.Ticks > 0)
            {
                float tx = scrubbing ? kx : Math.Max(track.X, Math.Min(track.Right, hoverX));
                float tf = Clamp01((tx - track.X) / Math.Max(1f, track.Width));
                string s = Fmt(TimeSpan.FromTicks((long)(len.Ticks * (double)tf)));
                float pw = Math.Max(44 * S, TextW(s, vC11b) + 16 * S);
                RectangleF tip = new RectangleF(tx - pw / 2f, cy - th * S / 2f - 8 * S - 20 * S + (1 - tk) * 4 * S, pw, 20 * S);
                using (GraphicsPath p = RoundRect(tip, 10 * S))
                {
                    g.FillPath(Br(C((int)(235 * Clamp01(tk)), 18, 18, 18)), p);
                    g.DrawPath(Pn(W((int)(30 * Clamp01(tk))), Math.Max(1f, S * 0.75f)), p);
                }
                TextC(g, s, vC11b, W((int)(242 * Clamp01(tk))), tip);
            }
        }

        void DrawTransport(Graphics g, RectangleF c, float colX, float colW, float ty)
        {
            float cx = c.X + (colX + colW / 2f) * S, cy = c.Y + ty * S, W0 = c.Width / S;
            SkipButton(g, "prev", cx - 52 * S, cy, media.CanPrev, false);
            SkipButton(g, "next", cx + 52 * S, cy, media.CanNext, true);
            PlayButton(g, cx, cy);
            GlyphButton(g, "out", "\uE7F5", c.X + (W0 - 14 - 32) * S, cy);
            GlyphButton(g, "open", "\uE8A7", c.X + (W0 - 14) * S, cy);
        }

        void SkipButton(Graphics g, string id, float x, float cy, bool en, bool fwd)
        {
            RectangleF hit = Centered(x, cy, 36 * S, 36 * S);
            AddBtn(id, hit, en);
            float hv = en ? HoverK(id) : 0f, pr = en ? PressK(id) : 0f;
            if (hv + pr > 0.01f) g.FillEllipse(Br(W((int)(18 * hv + 16 * Clamp01(pr)))), Centered(x, cy, 34 * S, 34 * S));
            GraphicsState st = en ? Press(g, id, hit) : null;
            IconSkip(g, x, cy, 20 * S, en ? W(242) : W(64), fwd);
            Unpress(g, st);
        }

        void PlayButton(Graphics g, float cx, float cy)
        {
            bool en = media.CanPlayPause;
            RectangleF hit = Centered(cx, cy, 44 * S, 44 * S);
            AddBtn("play", hit, en);
            float hv = en ? HoverK("play") : 0f, pr = en ? PressK("play") : 0f;
            float sc = 1f + 0.04f * hv - 0.06f * pr;
            float d = 40 * S * sc;
            g.FillEllipse(Br(W(en ? (int)(236 + 19 * hv) : 70)), Centered(cx, cy, d, d));
            bool playing = media.PlayingKnown && media.Playing;
            float p = Spr("pp", playing ? 1f : 0f, SpPop);
            float pa = Clamp01(p), qa = Clamp01(1f - p);
            Color ink = C(255, 0, 0, 0);
            if (pa > 0.01f) IconPause(g, cx, cy, 16 * S * sc * Math.Max(0.6f, 0.6f + 0.4f * p), WithA(ink, pa));
            if (qa > 0.01f) IconPlay(g, cx + 1 * S, cy, 15 * S * sc * Math.Max(0.6f, 0.6f + 0.4f * (1f - p)), WithA(ink, qa));
        }

        void GlyphButton(Graphics g, string id, string glyph, float cx, float cy)
        {
            RectangleF r = Centered(cx, cy, 28 * S, 28 * S);
            AddBtn(id, r, true);
            float hv = HoverK(id), pr = PressK(id);
            if (hv + pr > 0.01f) g.FillEllipse(Br(W((int)(18 * hv + 16 * Clamp01(pr)))), r);
            GraphicsState st = Press(g, id, r);
            Glyph(g, glyph, vG14, Lerp(W(158), W(242), hv), r);
            Unpress(g, st);
        }

        // Tombol bulat: isi + ikon (vektor "#..." atau glyph font) + hover (putih a18 di atas) + tekan.
        const string IcPlay = "#play", IcPause = "#pause", IcStop = "#stop", IcX = "#x", IcBack = "#back", IcCheck = "#check";
        void IconButton(Graphics g, string id, RectangleF r, Color fill, Color fg, string icon, float iconDip, bool en)
        {
            AddBtn(id, r, en);
            float hv = en ? HoverK(id) : 0f, pr = en ? PressK(id) : 0f;
            GraphicsState st = en ? Press(g, id, r) : null;
            if (fill.A > 0) g.FillEllipse(Br(fill), r);
            if (hv + pr > 0.01f) g.FillEllipse(Br(W((int)(18 * hv + 14 * Clamp01(pr)))), r);
            DrawIc(g, icon, r.X + r.Width / 2f, r.Y + r.Height / 2f, iconDip * S, fg);
            Unpress(g, st);
        }

        void DrawIc(Graphics g, string icon, float cx, float cy, float s, Color c)
        {
            switch (icon)
            {
                case IcPlay: IconPlay(g, cx + s * 0.06f, cy, s, c); return;
                case IcPause: IconPause(g, cx, cy, s, c); return;
                case IcStop: IconStop(g, cx, cy, s, c); return;
                case IcX: IconX(g, cx, cy, s * 0.8f, c, Math.Max(1.2f, s * 0.15f)); return;
                case IcBack: IconChevron(g, cx - s * 0.06f, cy, s, c, Math.Max(1.2f, s * 0.14f), false); return;
                case IcCheck: IconCheck(g, cx, cy, s, c, Math.Max(1.2f, s * 0.15f)); return;
            }
            Font f = s <= 10 * S ? vG9 : s <= 13 * S ? vG12 : s <= 15 * S ? vG14 : s <= 17 * S ? vG16 : s <= 20 * S ? vG18 : vG22;
            Glyph(g, icon, f, c, Centered(cx, cy, s * 2, s * 2));
        }

        void DrawFocusChip(Graphics g, RectangleF r)
        {
            using (GraphicsPath p = RoundRect(r, 16 * S)) g.FillPath(Br(W(12)), p);
            float cy = r.Y + r.Height / 2f;
            bool paused = focusPausedLeft > TimeSpan.Zero;
            Ring(g, new RectangleF(r.X + 12 * S, cy - 11 * S, 22 * S, 22 * S), 2.6f * S, FocusFrac(), Orange, 64);
            TextL(g, "Fokus", vB12, W(158), new RectangleF(r.X + 44 * S, cy - 10 * S, 60 * S, 20 * S));
            float fx = r.X + 44 * S + TextW("Fokus", vB12) + 4 * S;
            TextL(g, FocusText(), vH15, Tk(Orange, paused ? 150 : 255), new RectangleF(fx, cy - 11 * S, 110 * S, 22 * S));
            IconButton(g, "fpause", Centered(r.Right - 12 * S - 30 * S - 8 * S - 15 * S, cy, 30 * S, 30 * S), Tk(Orange, 56), Tk(Orange, 255), paused ? IcPlay : IcPause, 11, true);
            IconButton(g, "fstop", Centered(r.Right - 12 * S - 15 * S, cy, 30 * S, 30 * S), W(26), W(242), IcStop, 11, true);
        }

        // Timer fokus: halaman Pintasan > Fokus (back = true) dan notch lebar klasik (panel cepat / timer).
        void DrawFocusPanel(Graphics g, RectangleF lay, float top, bool back)
        {
            float W0 = lay.Width / S - 2 * Pad;
            RectangleF c = new RectangleF(lay.X + Pad * S, lay.Y + top * S, W0 * S, 76 * S);
            float x = 0;
            if (back) { IconButton(g, "back", R(c, 0, 0, 28, 28), W(20), W(242), IcBack, 12, true); x = 40; }
            if (FocusRunning)
            {
                bool paused = focusPausedLeft > TimeSpan.Zero;
                Ring(g, R(c, x, 6, 64, 64), 6 * S, FocusFrac(), Orange, 64);
                if (paused) DrawIc(g, IcPause, c.X + (x + 32) * S, c.Y + 38 * S, 16 * S, Tk(Orange, 255));
                TextL(g, "Fokus \u00B7 " + focusMinutes + " mnt" + (paused ? " \u00B7 dijeda" : ""), vB12, W(158), R(c, x + 80, 8, 200, 18));
                TextL(g, FocusText(), vDisp30, Tk(Orange, paused ? 150 : 255), R(c, x + 77, 24, 200, 44));
                IconButton(g, "fpause", R(c, W0 - 40 - 12 - 40, 18, 40, 40), Tk(Orange, 56), Tk(Orange, 255), paused ? IcPlay : IcPause, 14, true);
                IconButton(g, "fstop", R(c, W0 - 40, 18, 40, 40), W(26), W(242), IcStop, 14, true);
                return;
            }
            TextL(g, "Timer fokus", vT13, W(242), R(c, x, 4, 200, 20));
            TextL(g, "Notch menghitung mundur, lalu memberi tahu", vC11, W(102), R(c, x, 23, W0 - x, 16));
            int[] mins = { 5, 15, 25, 45, 60 };
            float cx = x;
            foreach (int m in mins)
            {
                RectangleF r = R(c, cx, 44, 52, 30);
                string id = "f:" + m;
                AddBtn(id, r, true);
                float hv = HoverK(id);
                bool sel = m == (focusMinutes > 0 ? focusMinutes : 25);
                GraphicsState st = Press(g, id, r);
                using (GraphicsPath p = RoundRect(r, 15 * S))
                    g.FillPath(Br(sel ? Lerp(Tk(Orange, 255), Tk(Color.FromArgb(255, 255, 185, 80), 255), hv) : W((int)(26 + 18 * hv))), p);
                TextC(g, m.ToString(), vT13, sel ? C(255, 0, 0, 0) : W(242), r);
                Unpress(g, st);
                cx += 60;
            }
            TextL(g, "menit", vC11, W(102), R(c, cx, 44, 60, 30));
        }

        void DrawVolFlash(Graphics g, RectangleF lay)
        {
            RectangleF track = new RectangleF(lay.X + 40 * S, lay.Bottom - 8 * S, lay.Width - 80 * S, 3 * S);
            using (GraphicsPath p = RoundRect(track, 1.5f * S)) g.FillPath(Br(W(40)), p);
            float frac = Clamp01(volFlashValue / 100f);
            if (frac > 0)
                using (GraphicsPath p = RoundRect(new RectangleF(track.X, track.Y, Math.Max(3 * S, track.Width * frac), track.Height), 1.5f * S))
                    g.FillPath(Br(volFlashMuted ? W(102) : W(242)), p);
        }

        // ================================================================== panel lengkap (tab)
        static readonly string[] TabGlyphs = { "\uE8D6", "\uE787", "\uE70B", "\uE8A9", "\uE7B8" };

        void DrawHome(Graphics g, RectangleF lay)
        {
            RectangleF b = new RectangleF(lay.X, lay.Y, lay.Width, Math.Max(0, lay.Height - (PrivRowH() + ShelfH()) * S));
            int tab = ShownTab();
            DrawTabBar(g, b, tab);
            GraphicsState st0 = g.Save();
            g.IntersectClip(new RectangleF(b.X, b.Y + 40 * S, b.Width, Math.Max(1f, b.Height - 40 * S + 2 * S)));
            if (HomeTabAnimating() && TabValid(prevTab))
            {   // arah: isi baru masuk dari sisi tab yang dituju, yang lama keluar ke sisi lain
                float ms = tabFade.ElapsedMilliseconds;
                int dir = tab > prevTab ? 1 : -1;
                float eo = EaseOut3(ms / 110f), ei = EaseOut3(ms / 180f);
                float a0 = curA; int n = btns.Count;
                heroArtInline = true;
                if (eo < 1f)
                {
                    curA = a0 * (1f - eo);
                    GraphicsState s = g.Save();
                    g.TranslateTransform(-dir * 12 * S * eo, 0);
                    DrawTab(g, b, prevTab, prevSub);
                    g.Restore(s);
                }
                if (btns.Count > n) btns.RemoveRange(n, btns.Count - n);   // tombol isi lama tidak bisa diklik
                curA = a0 * ei;
                GraphicsState s2 = g.Save();
                g.TranslateTransform(dir * 16 * S * (1f - ei), 0);
                DrawTab(g, b, tab, shownSub);
                g.Restore(s2);
                curA = a0; heroArtInline = false;
            }
            else DrawTab(g, b, tab, shownSub);
            g.Restore(st0);
        }

        void DrawTab(Graphics g, RectangleF b, int tab, string sub)
        {
            switch (tab)
            {
                case TabMusic: DrawMusicHero(g, b, 44); break;
                case TabCal: DrawCalendar(g, b); break;
                case TabNote: DrawNote(g, b); break;
                case TabShelf: DrawShelfBlock(g, b, b.Y + 44 * S); break;
                default:
                    if (sub == "focus") DrawFocusPanel(g, b, 44, true);
                    else if (sub == "sw") DrawStopwatchPage(g, b);
                    else DrawShortcuts(g, b);
                    break;
            }
        }

        void DrawTabBar(Graphics g, RectangleF b, int sel)
        {
            List<int> tabs = new List<int>();
            for (int i = 0; i <= TabShelf; i++) if (TabValid(i)) tabs.Add(i);
            float[] w = new float[tabs.Count];
            float total = 0;
            for (int i = 0; i < tabs.Count; i++)
            {
                w[i] = tabs[i] == sel ? 44 + TextW(TabNames[tabs[i]], vT12) / S : 36;
                total += w[i] + (i > 0 ? 4 : 0);
            }
            float x = (b.Width / S - total) / 2f;
            float[] tx = new float[tabs.Count], tw = new float[tabs.Count];
            float ax = x, aw = 36;
            for (int i = 0; i < tabs.Count; i++)
            {
                if (tabs[i] == sel) { ax = x; aw = w[i]; }
                tx[i] = SprD("tabx:" + tabs[i], x, SpTab);
                tw[i] = SprD("tabw:" + tabs[i], w[i], SpTab);
                x += w[i] + 4;
            }
            float ix = SprD("tabix", ax, SpTab), iw = SprD("tabiw", aw, SpTab);
            RectangleF ind = R(b, ix, 9, iw, 28);
            using (GraphicsPath p = RoundRect(ind, 14 * S))
            {
                g.FillPath(Br(W(30)), p);
                RectangleF inner = ind; inner.Inflate(-0.5f * S, -0.5f * S);
                using (GraphicsPath q = RoundRect(inner, 13.5f * S)) g.DrawPath(Pn(W(14), Math.Max(1f, S * 0.75f)), q);
            }
            float ms = tabFading ? tabFade.ElapsedMilliseconds : 10000;
            for (int i = 0; i < tabs.Count; i++)
            {
                int t = tabs[i];
                string id = "tab:" + t;
                bool on = t == sel;
                RectangleF pill = R(b, tx[i], 9, tw[i], 28);
                AddBtn(id, new RectangleF(pill.X, b.Y + 6 * S, pill.Width, 34 * S), true);
                float hv = on ? 0f : HoverK(id);
                GraphicsState st = Press(g, id, pill);
                float icx = pill.X + 18 * S, icy = pill.Y + pill.Height / 2f;
                if (hv > 0.01f) g.FillEllipse(Br(W((int)(18 * hv))), Centered(icx, icy, 28 * S, 28 * S));
                Glyph(g, TabGlyphs[t], vG14, on ? W(242) : Lerp(W(158), W(242), hv), Centered(icx, icy, 22 * S, 22 * S));
                float la = on ? (ms < 300 ? Clamp01((ms - 60f) / 140f) : 1f) : (t == prevTab && ms < 90 ? 1f - ms / 90f : 0f);
                if (tw[i] > 37 && la > 0.01f)
                {
                    GraphicsState cs = g.Save();
                    g.IntersectClip(new RectangleF(pill.X, pill.Y, pill.Width - 6 * S, pill.Height));
                    TextL(g, TabNames[t], vT12, WithA(W(242), la), new RectangleF(pill.X + 32 * S, pill.Y, 160 * S, pill.Height));
                    g.Restore(cs);
                }
                Unpress(g, st);
            }
            // kanan: pengaturan notch; kiri: baterai (P2)
            GlyphButton(g, "home:set", "\uE713", b.X + (b.Width / S - Pad - 14) * S, b.Y + 23 * S);
            bool charging; int pct = BatteryPct(out charging);
            if (pct >= 0)
            {
                RectangleF bat = R(b, Pad + 4, 18, 20, 10);
                bool low = !charging && pct <= 20;
                IconBattery(g, bat, pct / 100f, W(102), charging ? Tk(Green, 230) : low ? Tk(cRed, 255) : W(158));
                TextL(g, pct + "%", vC11, W(102), R(b, Pad + 30, 14, 50, 18));
            }
        }

        int batPct = -2; bool batCharging; int batAt;
        int BatteryPct(out bool charging)
        {
            if (batPct == -2 || unchecked(Environment.TickCount - batAt) > 15000)
            {
                batAt = Environment.TickCount;
                try
                {
                    PowerStatus ps = SystemInformation.PowerStatus;
                    bool has = ps.BatteryChargeStatus != BatteryChargeStatus.Unknown && (ps.BatteryChargeStatus & BatteryChargeStatus.NoSystemBattery) == 0;
                    float f = ps.BatteryLifePercent;
                    batPct = has && f >= 0 && f <= 1 ? (int)Math.Round(f * 100) : -1;
                    batCharging = ps.PowerLineStatus == PowerLineStatus.Online;
                }
                catch { batPct = -1; }
            }
            charging = batCharging;
            return batPct;
        }

        // Sambungan listrik (gelombang hidup terus hanya saat tidak memakai baterai).
        bool OnAC()
        {
            bool ch; int p = BatteryPct(out ch);
            return p < 0 || ch;
        }

        // ---------- Pintasan ----------
        void DrawShortcuts(Graphics g, RectangleF b)
        {
            List<ScItem> l = Shortcuts();
            RectangleF c = R(b, Pad, 44, b.Width / S - 2 * Pad, 140);
            float cw = c.Width / 5f;
            for (int i = 0; i < l.Count; i++)
            {
                ScItem s = l[i];
                RectangleF cell = new RectangleF(c.X + (i % 5) * cw, c.Y + (i / 5) * 70 * S, cw, 70 * S);
                AddBtn(s.Id, cell, s.Enabled);
                float hv = s.Enabled ? HoverK(s.Id) : 0f;
                float onK = Approach("son:" + s.Id, s.On ? 1f : 0f, 0.05f);
                bool was;
                float pop = Spr("spop:" + s.Id, 1f, SpPop);
                if (scLast.TryGetValue(s.Id, out was) && was != s.On) { Bump("spop:" + s.Id, 0.8f); pop = 0.8f; }
                scLast[s.Id] = s.On;
                float ccx = cell.X + cell.Width / 2f, ccy = cell.Y + 25 * S - hv * S;
                RectangleF circ = Centered(ccx, ccy, 46 * S, 46 * S);
                GraphicsState st = s.Enabled ? Press(g, s.Id, circ) : null;
                Color onFill, onInk;
                OnColors(s, out onFill, out onInk);
                Color fill = !s.Enabled ? W(12) : Lerp(W(26), onFill, onK);
                g.FillEllipse(Br(fill), circ);
                if (hv > 0.01f) g.FillEllipse(Br(W((int)(18 * hv))), circ);
                Color gc = !s.Enabled ? W(64) : Lerp(W(242), onInk, onK);
                float gs = s.On ? Math.Max(0.5f, pop) : 1f;
                GraphicsState ps = null;
                if (Math.Abs(gs - 1f) > 0.002f) { ps = g.Save(); g.TranslateTransform(ccx, ccy); g.ScaleTransform(gs, gs); g.TranslateTransform(-ccx, -ccy); }
                Glyph(g, s.Glyph, vG18, gc, Centered(ccx, ccy, 30 * S, 30 * S));
                if (ps != null) g.Restore(ps);
                if (s.Slash) g.DrawLine(PnRound(gc, 1.8f * S), ccx - 9 * S, ccy - 9 * S, ccx + 9 * S, ccy + 9 * S);
                Unpress(g, st);
                TextC(g, Fit(s.Label, vC11, cell.Width - 4 * S), vC11, !s.Enabled ? W(64) : s.On ? W(242) : Lerp(W(158), W(242), hv), new RectangleF(cell.X + 2 * S, cell.Y + 51 * S, cell.Width - 4 * S, 16 * S));
            }
        }

        void Bump(string key, float value)
        {
            VSpring v;
            if (vsp.TryGetValue(key, out v)) { v.V.Value = value; v.V.Velocity = 0; KickVisual(); }
        }

        void OnColors(ScItem s, out Color fill, out Color ink)
        {
            ink = W(255);
            switch (s.Id)
            {
                case "sc:awake": fill = Tk(cYellow, 255); ink = C(255, 0, 0, 0); return;
                case "sc:mute": case "sc:mic": fill = Tk(cRed, 255); return;
                case "sc:focus": fill = Tk(Orange, 255); return;
                default: fill = Tk(Blue, 255); return;
            }
        }

        void DrawStopwatchPage(Graphics g, RectangleF b)
        {
            float W0 = b.Width / S - 2 * Pad;
            RectangleF c = R(b, Pad, 44, W0, 76);
            IconButton(g, "back", R(c, 0, 0, 28, 28), W(20), W(242), IcBack, 12, true);
            TextL(g, sw.IsRunning ? "Stopwatch" : SwActive ? "Stopwatch \u00B7 dijeda" : "Stopwatch", vB12, W(158), R(c, 40, 8, 200, 18));
            TextL(g, SwText(), vDisp30, sw.IsRunning ? W(242) : W(200), R(c, 37, 24, 220, 44));
            bool run = sw.IsRunning;
            float x = W0 - 40;
            if (SwActive) { IconButton(g, "sw:reset", R(c, x, 18, 40, 40), W(26), W(242), "\uE72C", 14, true); x -= 52; }
            IconButton(g, "sw:toggle", R(c, x, 18, 40, 40), run ? Tk(cRed, 255) : Tk(Green, 255), run ? W(255) : C(255, 0, 0, 0), run ? IcPause : IcPlay, 14, true);
        }

        // ---------- Kalender ----------
        float CalBodyH() { return 46 + CalRows() * 26; }

        void DrawCalendar(Graphics g, RectangleF b)
        {
            DateTime today = DateTime.Today;
            float W0 = b.Width / S - 2 * Pad;
            RectangleF c = R(b, Pad, 44, W0, CalBodyH());
            // ubin hari ini
            RectangleF tile = R(c, 0, 0, 164, CalBodyH());
            AddBtn("cal:app", tile, true);
            float hv = HoverK("cal:app");
            GraphicsState st = Press(g, "cal:app", tile);
            using (GraphicsPath p = RoundRect(tile, 16 * S)) g.FillPath(Br(W((int)(10 + 8 * hv))), p);
            TextL(g, DayName(today.DayOfWeek, false).ToUpperInvariant(), vC11b, Tk(cRed, 255), R(tile, 14, 12, 140, 16));
            TextL(g, today.Day.ToString(), vDisp30, W(242), R(tile, 11, 28, 140, 42));
            TextL(g, MonthName(today.Month) + " " + today.Year, vB12, W(158), R(tile, 14, 72, 140, 18));
            TextL(g, "Minggu ke-" + IsoWeek(today), vC11, W(102), R(tile, 14, 90, 140, 16));
            TextL(g, "Buka kalender", vC11, Lerp(W(64), W(158), hv), new RectangleF(tile.X + 14 * S, tile.Bottom - 26 * S, 140 * S, 16 * S));
            Unpress(g, st);

            // kisi bulan
            float gx = 176, gw = W0 - gx, cw = gw / 7f;
            string mt = MonthName(calMonth.Month) + " " + calMonth.Year;
            float mw = TextW(mt, vT12) / S + 16;
            RectangleF title = R(c, gx, -1, mw, 28);
            AddBtn("cal:today", title, true);
            float th = HoverK("cal:today");
            st = Press(g, "cal:today", title);
            if (th > 0.01f) using (GraphicsPath p = RoundRect(title, 13 * S)) g.FillPath(Br(W((int)(18 * th))), p);
            TextL(g, mt, vT12, W(242), new RectangleF(title.X + 8 * S, title.Y, title.Width, title.Height));
            Unpress(g, st);
            NavButton(g, "cal:prev", R(c, W0 - 60, -1, 28, 28), false, calMonth > DateTime.MinValue.AddMonths(1));
            NavButton(g, "cal:next", R(c, W0 - 28, -1, 28, 28), true, calMonth < DateTime.MaxValue.AddMonths(-2));
            DayOfWeek[] order = { DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday };
            for (int i = 0; i < 7; i++)
            {
                string dn = DayName(order[i], true);
                if (dn.Length > 3) dn = dn.Substring(0, 3);
                TextC(g, dn, vC11, i == 6 ? Tk(cRed, 170) : W(102), R(c, gx + i * cw, 28, cw, 16));
            }
            // pindah bulan: kisi bergeser +-20 DIP dan memudar masuk (200 ms)
            float ct = calShiftTs == 0 ? 1f : EaseOut3(SecsSince(calShiftTs) / 0.2f);
            float off = calDir * 20 * S * (1f - ct);
            float a0 = curA; curA = a0 * ct;
            int lead = CalLead(), rows = CalRows(), days = DateTime.DaysInMonth(calMonth.Year, calMonth.Month);
            for (int i = 0; i < rows * 7; i++)
            {
                int day = i - lead + 1;
                DateTime d;
                try { d = calMonth.AddDays(i - lead); } catch { continue; }
                bool inMonth = day >= 1 && day <= days;
                RectangleF cell = R(c, gx + (i % 7) * cw, 46 + (i / 7) * 26, cw, 26);
                cell.X += off;
                string id = "cal:d:" + i;
                RectangleF hit = cell; hit.Inflate(0, 1 * S);   // sasaran klik 28 DIP
                AddBtn(id, hit, true);
                float dh = HoverK(id);
                GraphicsState ds = Press(g, id, cell);
                RectangleF circ = Centered(cell.X + cell.Width / 2f, cell.Y + cell.Height / 2f, 24 * S, 24 * S);
                bool isToday = d == today;
                if (isToday) g.FillEllipse(Br(Tk(cRed, 255)), circ);
                else if (dh > 0.01f) g.FillEllipse(Br(W((int)(18 * dh))), circ);
                Color tc = isToday ? W(255) : !inMonth ? W(64) : d.DayOfWeek == DayOfWeek.Sunday ? Tk(cRed, 230) : W(242);
                TextC(g, d.Day.ToString(), isToday ? vT12 : vB12, tc, cell);
                Unpress(g, ds);
            }
            curA = a0;
        }

        void NavButton(Graphics g, string id, RectangleF r, bool right, bool en)
        {
            AddBtn(id, r, en);
            float hv = en ? HoverK(id) : 0f, pr = en ? PressK(id) : 0f;
            if (hv + pr > 0.01f) g.FillEllipse(Br(W((int)(18 * hv + 14 * Clamp01(pr)))), r);
            GraphicsState st = en ? Press(g, id, r) : null;
            IconChevron(g, r.X + r.Width / 2f + (right ? 1 : -1) * 0.5f * S, r.Y + r.Height / 2f, 11 * S, en ? W(200) : W(64), 1.6f * S, right);
            Unpress(g, st);
        }

        // ---------- Catatan ----------
        void DrawNote(Graphics g, RectangleF b)
        {
            if (!noteHooked) { noteHooked = true; NoteStore.Saved += OnNoteSaved; }
            string text = NoteStore.Text;
            bool writable = NoteStore.Writable;
            string problem = NoteStore.Problem;
            float W0 = b.Width / S - 2 * Pad;
            RectangleF area = R(b, Pad, 44, W0, 108);
            bool editing = NoteEditing;
            if (!editing) AddBtn("note:area", area, writable);   // tidak terbaca: hanya baca (Salin tetap bisa)
            float hv = editing || !writable ? 0f : HoverK("note:area");
            float np = editing || !writable ? 0f : Clamp01(PressK("note:area"));
            using (GraphicsPath p = RoundRect(area, 16 * S))
            {
                g.FillPath(Br(W((int)(16 + 6 * hv + 8 * np))), p);
                if (editing) g.DrawPath(Pn(Tk(Blue, 150), 1.5f * S), p);
            }
            noteTextRect = new RectangleF(area.X + 14 * S, area.Y + 10 * S, area.Width - 28 * S, area.Height - 20 * S);
            if (!editing)
            {
                if (text.Length == 0 && writable)
                {
                    Glyph(g, "\uE70F", vG12, W(64), new RectangleF(noteTextRect.X, noteTextRect.Y, 14 * S, 18 * S));
                    TextL(g, "Tulis catatan\u2026", vB125, W(64), new RectangleF(noteTextRect.X + 20 * S, noteTextRect.Y, noteTextRect.Width - 20 * S, 18 * S));
                }
                else   // kartu hanya memuat ~5 baris: 400 karakter cukup (catatan hanya-baca bisa panjang)
                    g.DrawString(text.Length > 400 ? text.Substring(0, 400) : text, vB125, Br(W(242)), noteTextRect, sfNote);
            }
            float by = area.Bottom + 8 * S;
            bool justSaved = (DateTime.Now - noteSavedAt).TotalMilliseconds < 1800 && !NoteStore.Pending && problem == null;
            float sa = justSaved ? Clamp01((1800f - (float)(DateTime.Now - noteSavedAt).TotalMilliseconds) / 300f) : 0f;
            string status = problem ?? (editing ? "Esc = selesai" : NoteStore.Pending ? "Menyimpan\u2026" : "");
            string count = text.Length + "/" + NoteStore.MaxChars;
            float lx = b.X + Pad * S;
            TextL(g, count + (status.Length > 0 ? "  \u00B7  " + status : ""), vC11, problem != null ? Tk(Orange, 255) : W(102), new RectangleF(lx, by, (W0 - 100) * S, 28 * S));
            if (sa > 0.01f && !editing)
            {
                float sx = lx + TextW(count, vC11) + 10 * S;
                IconCheck(g, sx + 5 * S, by + 14 * S, 9 * S, WithA(Tk(Green, 255), sa), 1.6f * S);
                TextL(g, "Tersimpan", vC11, WithA(W(158), sa), new RectangleF(sx + 14 * S, by, 100 * S, 28 * S));
            }
            RectangleF copy = new RectangleF(b.X + (Pad + W0 - 84) * S, by, 84 * S, 28 * S);
            bool can = text.Length > 0, copied = DateTime.Now < noteCopiedUntil;
            AddBtn("note:copy", copy, can);
            float ch = can ? HoverK("note:copy") : 0f;
            GraphicsState st = can ? Press(g, "note:copy", copy) : null;
            using (GraphicsPath p = RoundRect(copy, 14 * S)) g.FillPath(Br(!can ? W(12) : W((int)(26 + 18 * ch))), p);
            Color tc = !can ? W(64) : W(242);
            if (copied) IconCheck(g, copy.X + 20 * S, copy.Y + copy.Height / 2f, 10 * S, Tk(Green, 255), 1.7f * S);
            else Glyph(g, "\uE8C8", vG12, tc, new RectangleF(copy.X + 12 * S, copy.Y, 16 * S, copy.Height));
            TextL(g, copied ? "Disalin" : "Salin", vC11b, tc, new RectangleF(copy.X + 32 * S, copy.Y, copy.Width - 34 * S, copy.Height));
            Unpress(g, st);
        }

        static readonly StringFormat sfNote = MakeNoteSf();   // dibuat sekali, bukan tiap frame
        static StringFormat MakeNoteSf()
        {
            StringFormat sf = new StringFormat();
            sf.Trimming = StringTrimming.EllipsisWord;
            sf.FormatFlags = StringFormatFlags.LineLimit;
            return sf;
        }

        // ---------- Rak ----------
        float ShelfBlockH() { int rows = Math.Max(1, (Shelf.Count + ShelfPerRow - 1) / ShelfPerRow); return 28 + rows * 66; }

        void DrawShelf(Graphics g, RectangleF lay, float y, bool divider)
        {
            if (divider) g.FillRectangle(Br(W(28)), lay.X + Pad * S, y, lay.Width - 2 * Pad * S, Math.Max(1f, S));
            DrawShelfBlock(g, lay, y + 12 * S);
        }

        void DrawShelfBlock(Graphics g, RectangleF lay, float top)
        {
            float W0 = lay.Width / S - 2 * Pad;
            RectangleF c = new RectangleF(lay.X + Pad * S, top, W0 * S, ShelfBlockH() * S);
            int n = Shelf.Count;
            bool shownBefore = vsp.ContainsKey("shelfhdr") && vsp["shelfhdr"].Frame >= vFrame - 1;
            Spr("shelfhdr", 0, SpTab);
            TextL(g, n > 0 ? "Rak \u00B7 " + n + " file" : "Rak", vT12, W(158), R(c, 0, 0, 200, 22));
            if (Shelf.DownloadText != null && !dropHover)
                TextL(g, Fit(Shelf.DownloadText, vC11, (W0 - 210) * S), vC11, Lerp(W(102), W(242), 0.6f), R(c, 110, 1, W0 - 210, 22));
            if (n > 0 && !dropHover)
            {
                string lbl = "Hapus semua";
                float lw = TextW(lbl, vC11) / S + 16;
                RectangleF clr = R(c, W0 - lw + 6, -3, lw, 28);
                AddBtn("shclear", clr, true);
                float hv = HoverK("shclear");
                GraphicsState st = Press(g, "shclear", clr);
                if (hv > 0.01f) using (GraphicsPath p = RoundRect(clr, 14 * S)) g.FillPath(Br(W((int)(14 * hv))), p);
                TextC(g, lbl, vC11, Lerp(W(102), W(242), hv), clr);
                Unpress(g, st);
            }
            int rows = Math.Max(1, (n + ShelfPerRow - 1) / ShelfPerRow);
            if (dropHover || n == 0) { DrawDropZone(g, R(c, 0, 28, W0, rows * 66 - 4)); return; }
            float slot = W0 / ShelfPerRow;
            int px = S > 1.01f ? 64 : 32;   // ukuran yang dibagi dengan pencarian/folder (tidak dibuang Dock)
            for (int i = 0; i < n; i++)
            {
                Shelf.Item it = Shelf.At(i);
                if (it == null) break;
                float tx = SprD("shpx:" + it.Path, (i % ShelfPerRow) * slot + (slot - 56) / 2f, SpTab);
                float ty = SprD("shpy:" + it.Path, 28 + (i / ShelfPerRow) * 66, SpTab);
                bool fresh = shownBefore && !vsp.ContainsKey("shpop:" + it.Path);
                float pop = Spr("shpop:" + it.Path, 1f, SpPop);
                if (fresh) { Bump("shpop:" + it.Path, 0.6f); pop = 0.6f; }
                RectangleF t = R(c, tx, ty, 56, 62);
                string id = "sh:" + i, xid = "shx:" + i;
                float hv = Approach("h:" + id, hoverBtn == id || hoverBtn == xid ? 1f : 0f, 0.06f);
                RectangleF badge = Centered(t.Right - 6 * S, t.Y + 6 * S, 18 * S, 18 * S);
                if (hv > 0.5f) { RectangleF bh = badge; bh.Inflate(5 * S, 5 * S); AddBtn(xid, bh, true); }
                AddBtn(id, t, true);
                float a0 = curA;
                if (dragOutId == id) curA = a0 * 0.4f;
                curA *= Clamp01((pop - 0.6f) / 0.4f + 0.2f);
                GraphicsState st = Press(g, id, t);
                if (Math.Abs(pop - 1f) > 0.002f) { float cx = t.X + t.Width / 2f, cy = t.Y + t.Height / 2f; g.TranslateTransform(cx, cy); g.ScaleTransform(pop, pop); g.TranslateTransform(-cx, -cy); }
                if (hv > 0.01f) using (GraphicsPath p = RoundRect(t, 12 * S)) g.FillPath(Br(W((int)(14 * hv))), p);
                Bitmap ic = null;
                try { ic = IconCache.Get(it.Path, IntPtr.Zero, px); } catch { }
                if (ic != null) DrawIcon(g, ic, new RectangleF(t.X + 12 * S, t.Y + 6 * S, 32 * S, 32 * S));
                else Glyph(g, "\uE7C3", vG22, W(158), new RectangleF(t.X + 12 * S, t.Y + 6 * S, 32 * S, 32 * S));
                TextC(g, Fit(it.Name, vC105, t.Width - 4 * S), vC105, Lerp(W(158), W(242), hv), new RectangleF(t.X - 2 * S, t.Y + 41 * S, t.Width + 4 * S, 16 * S));
                if (hv > 0.01f)
                {
                    float bk = Approach("h:" + xid, hoverBtn == xid ? 1f : 0f, 0.06f);
                    GraphicsState bs = Press(g, xid, badge);
                    g.FillEllipse(Br(W((int)((200 + 55 * bk) * hv))), badge);
                    IconX(g, badge.X + badge.Width / 2f, badge.Y + badge.Height / 2f, 7 * S, C((int)(255 * hv), 0, 0, 0), 1.5f * S);
                    Unpress(g, bs);
                }
                Unpress(g, st);
                curA = a0;
            }
        }

        void DrawDropZone(Graphics g, RectangleF z)
        {
            float k = Approach("drop", dropHover ? 1f : 0f, 0.06f);
            using (GraphicsPath p = RoundRect(z, 16 * S))
            {
                if (k > 0.01f) g.FillPath(Br(Tk(Blue, (int)(40 * k))), p);
                Pen pn = Pn(Lerp(W(102), Tk(Blue, 200), k), 1.5f * S);
                pn.DashPattern = new float[] { 4f, 2.67f };   // 6 / 4 DIP (dalam satuan lebar pena)
                g.DrawPath(pn, p);
            }
            float cx = z.X + z.Width / 2f, cy = z.Y + z.Height / 2f, gs = 1f + 0.08f * k;
            Glyph(g, "\uE898", vG22, Lerp(W(158), W(242), k), Centered(cx, cy - 11 * S, 34 * S * gs, 34 * S * gs));
            TextC(g, dropHover ? "Lepaskan untuk menaruh di rak" : "Seret file ke sini untuk ditaruh di rak", vB12, Lerp(W(158), W(242), k), new RectangleF(z.X + 8 * S, cy + 8 * S, z.Width - 16 * S, 20 * S));
        }

        // ---------- baris privasi ----------
        void DrawPrivacyRow(Graphics g, RectangleF lay, float y, bool divider)
        {
            if (divider) g.FillRectangle(Br(W(28)), lay.X + Pad * S, y, lay.Width - 2 * Pad * S, Math.Max(1f, S));
            float x = lay.X + Pad * S, cy = y + 18 * S;
            if (privacy.Mic) x += PrivChip(g, x, cy, Orange, "Mikrofon \u00B7 " + (privacy.MicApp.Length > 0 ? privacy.MicApp : "aplikasi")) + 8 * S;
            if (privacy.Cam) PrivChip(g, x, cy, Green, "Kamera \u00B7 " + (privacy.CamApp.Length > 0 ? privacy.CamApp : "aplikasi"));
        }

        float PrivChip(Graphics g, float x, float cy, Color c, string text)
        {
            float tw = Math.Min(TextW(text, vC11), 170 * S);
            RectangleF r = new RectangleF(x, cy - 12 * S, tw + 34 * S, 24 * S);
            using (GraphicsPath p = RoundRect(r, 12 * S)) g.FillPath(Br(W(12)), p);
            g.FillEllipse(Br(Tk(c, 255)), r.X + 10 * S, cy - 3 * S, 6 * S, 6 * S);
            TextL(g, text, vC11, W(158), new RectangleF(r.X + 20 * S, r.Y, tw + 12 * S, r.Height));
            return r.Width;
        }
    }
}
