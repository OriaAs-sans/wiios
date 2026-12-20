using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Panduan singkat saat wiios pertama kali dijalankan (Settings.FirstRunDone == false), atau lewat
    // Pengaturan > Tentang > "Tampilkan lagi" (kode pesan 8). Panel tengah layar, digambar sendiri seperti panel wiios lain.
    // Keyboard: → / Enter = lanjut, ← = kembali, Tab = pindah tombol, Esc = lewati.
    // Ditutup dengan cara apa pun = panduan dianggap selesai (FirstRunDone disimpan), lalu jendelanya dibuang (hemat RAM).
    internal sealed class Welcome : AlphaWindow
    {
        sealed class Step { public string Glyph, Title, Body; }

        // Isi dicocokkan dengan fitur yang benar-benar ada (MenuBar, Dock, Notch, Launcher, DesktopTidy).
        static readonly Step[] steps =
        {
            new Step { Glyph = "\uE700", Title = "Menu bar di atas",
                Body = "Klik logo untuk menu sistem dan ikon Wi-Fi untuk Pusat Kontrol. Win + Alt + Spasi membuka pencarian, ketik \"clip\" untuk riwayat clipboard." },
            new Step { Glyph = "\uE71D", Title = "Dock di bawah",
                Body = "Seret ikon untuk mengubah urutan, klik kanan untuk pin dan folder, klik tengah untuk jendela baru. Seret app dari Explorer ke Dock untuk menambahkannya." },
            new Step { Glyph = "\uE8D6", Title = "Notch yang hidup",
                Body = "Lagu yang diputar muncul di tengah atas. Arahkan kursor atau klik untuk kontrolnya, scroll untuk volume, dan seret file ke notch untuk ditaruh sementara." },
            new Step { Glyph = "\uE8B7", Title = "Desktop rapi",
                Body = "Menu logo > Dock & desktop > Rapikan Desktop menjadikan shortcut Desktop folder di Dock. Bisa dikembalikan kapan saja." },
            new Step { Glyph = "\uE713", Title = "Atur sesukamu",
                Body = "Semua bisa diubah di Pengaturan wiios dan langsung berlaku. Panduan ini bisa dibuka lagi dari Pengaturan > Tentang." }
        };

        // Kartu tambahan bila wiios berjalan dari luar folder pemasangan (mis. folder Unduhan). Lihat Install.cs.
        static readonly Step installStep = new Step { Glyph = "\uE72E", Title = "Pasang wiios di folder aman",
            Body = "Folder Unduhan bisa diubah program lain, sedangkan folder pemasangan hanya bisa diubah akunmu. wiios disalin ke sana dan dijalankan saat login." };

        static Welcome current;

        // Proses utama: tampilkan panduan (atau munculkan lagi bila sudah terbuka).
        public static void ShowGuide()
        {
            try
            {
                if (current == null || current.IsDisposed) current = new Welcome();
                current.Open();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // Saat pertama jalan: tunggu sebentar supaya menu bar dan Dock sempat muncul dulu.
        public static void ShowLater(int ms)
        {
            Timer t = new Timer();
            t.Interval = Math.Max(1, ms);
            t.Tick += delegate { t.Stop(); t.Dispose(); if (!Settings.FirstRunDone) ShowGuide(); };
            t.Start();
        }

        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);

        // Proses Pengaturan: izinkan wiios mengambil fokus (Pengaturan yang sedang aktif yang memberi izin, cara resmi Windows),
        // lalu kirim kode 8. false = wiios tidak berjalan.
        public static bool RequestFromSettings()
        {
            try
            {
                IntPtr h = Native.FindWindowEx((IntPtr)(-3), IntPtr.Zero, null, Receiver.Title);
                if (h == IntPtr.Zero) return false;
                int pid;
                Native.GetWindowThreadProcessId(h, out pid);
                if (pid != 0) AllowSetForegroundWindow(pid);
            }
            catch { }
            return Receiver.Send(8);
        }

        // ---------- keadaan ----------
        readonly Step[] pages;   // steps, ditambah installStep bila belum terpasang
        int page, dir = 1;
        string hover, pressed, focus = "next";
        bool keyboardUsed, closing;
        float W, H, pad, radius, fontS;
        Font titleF, bodyF, smallF, boldF, glyphF;
        readonly Dictionary<string, RectangleF> hits = new Dictionary<string, RectangleF>();
        readonly VTimer anim = new VTimer();   // selaras layar; hanya hidup selama buka/tutup/ganti halaman
        readonly Stopwatch openClock = new Stopwatch(), pageClock = new Stopwatch(), closeClock = new Stopwatch();
        const int OpenMs = 160, PageMs = 220, CloseMs = 120;
        float vis = 1f, closeFrom;   // 0..1: alfa + skala panel

        protected override bool NoActivate { get { return false; } }

        Welcome()
        {
            if (Install.IsInstalled) pages = steps;
            else { pages = new Step[steps.Length + 1]; steps.CopyTo(pages, 0); pages[steps.Length] = installStep; }
            // Timer hanya hidup selama animasi buka/ganti halaman.
            anim.Tick += delegate
            {
                try
                {
                    if (closing)
                    {   // tutup: 120 ms InQuad, lalu sembunyi dan buang
                        float t = Math.Min(1f, closeClock.ElapsedMilliseconds / (float)CloseMs);
                        vis = closeFrom * (1f - t * t);
                        if (t >= 1f) { anim.Stop(); EndClose(); return; }
                        Redraw();
                        return;
                    }
                    vis = Ease(openClock.ElapsedMilliseconds / (float)OpenMs);
                    if (openClock.ElapsedMilliseconds > OpenMs && pageClock.ElapsedMilliseconds > PageMs) { anim.Stop(); vis = 1f; }
                    Redraw();
                }
                catch (Exception ex) { anim.Stop(); Program.Log(ex); }
            };
            MouseMove += delegate (object s, MouseEventArgs e)
            {
                if (closing) return;
                string h = HitAt(e.Location);
                if (h != hover) { hover = h; Cursor = h != null ? Cursors.Hand : Cursors.Default; Redraw(); }
            };
            MouseLeave += delegate { if (hover != null) { hover = null; Redraw(); } };
            // Fokus pindah (Alt+Tab) tanpa klik: Esc tetap bisa menutup panduan.
            Deactivate += delegate { if (!closing && Visible) GrabEscapeIfUnfocused(); };
            MouseDown += delegate (object s, MouseEventArgs e)
            {
                pressed = e.Button == MouseButtons.Left ? HitAt(e.Location) : null;
                if (pressed != null) { keyboardUsed = false; Redraw(); }
            };
            MouseUp += delegate (object s, MouseEventArgs e)
            {
                string was = pressed;
                pressed = null;
                string h = HitAt(e.Location);
                if (e.Button == MouseButtons.Left && h != null && h == was) Press(h); else Redraw();
            };
        }

        void Open()
        {
            if (!IsHandleCreated) CreateHandle();
            bool wasVisible = Visible;
            if (!wasVisible)
            {
                page = 0; dir = 1; focus = "next"; closing = false;
                openClock.Restart(); pageClock.Restart();
                Alpha = 0; vis = 0f;
                anim.Start();
            }
            Relayout();
            if (!wasVisible) Show();
            ForceForeground();
            // Sengaja TIDAK menutup saat klik di luar: pengguna baru yang tidak sengaja mengklik jendela lain tidak boleh
            // kehilangan panduan (menutupnya menandai FirstRunDone). Tutup lewat tombol, Lewati, atau Esc.
            // Panduan bisa dibuka lagi dari Pengaturan.
            GrabEscapeIfUnfocused();
        }

        public override void Relayout()
        {
            UpdateDpi();
            W = 460 * S; H = 400 * S; pad = 28 * S; radius = 18 * S;
            if (titleF == null || fontS != S)
            {
                FreeFonts();
                fontS = S;
                titleF = new Font("Segoe UI Semibold", 21f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                bodyF = new Font("Segoe UI", 13.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                smallF = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                boldF = new Font("Segoe UI Semibold", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                glyphF = new Font(Glyphs.Family, 40f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            Rectangle scr = Screen.PrimaryScreen.WorkingArea;
            int w = (int)Math.Ceiling(W), h = (int)Math.Ceiling(H);
            WinRect = new Rectangle(scr.Left + (scr.Width - w) / 2, scr.Top + (scr.Height - h) / 2, w, h);
            Redraw();
        }

        static float Ease(float t) { t = Math.Max(0f, Math.Min(1f, t)); float u = 1f - t; return 1f - u * u * u; }

        static Color Fade(Color c, float a) { return Color.FromArgb((int)(c.A * Math.Max(0f, Math.Min(1f, a))), c.R, c.G, c.B); }

        // ---------- gambar ----------

        protected override void Render(Graphics g)
        {
            hits.Clear();
            float eo = Math.Max(0f, Math.Min(1f, vis));
            Alpha = (byte)(255 * eo);
            // muncul dengan skala 0,96 -> 1 dari tengah (tutup: kembali mengecil sambil memudar)
            float sc = 0.96f + 0.04f * eo;
            if (sc < 0.9995f)
            {
                g.TranslateTransform(W / 2, H / 2);
                g.ScaleTransform(sc, sc);
                g.TranslateTransform(-W / 2, -H / 2);
            }

            Color bg = Theme.Dark ? Color.FromArgb(255, 36, 36, 40) : Color.FromArgb(255, 248, 248, 250);
            Color border = Theme.Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);
            Color sub = Theme.Dark ? Color.FromArgb(185, 255, 255, 255) : Color.FromArgb(160, 0, 0, 0);
            Color dotOff = Theme.Dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(55, 0, 0, 0);
            Color accentText = Theme.Dark ? ControlPaint.Light(Theme.Accent, 0.5f) : Theme.Accent;
            using (GraphicsPath p = RoundRect(new RectangleF(0.5f, 0.5f, W - 1, H - 1), radius))
            {
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                using (Pen pen = new Pen(border, Math.Max(1f, S))) g.DrawPath(pen, p);
            }

            using (StringFormat center = new StringFormat())
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            {
                center.Alignment = StringAlignment.Center; center.LineAlignment = StringAlignment.Near;
                one.Alignment = StringAlignment.Center; one.LineAlignment = StringAlignment.Center;
                one.Trimming = StringTrimming.EllipsisCharacter;

                using (SolidBrush sb = new SolidBrush(sub))
                    g.DrawString("Selamat datang di wiios", smallF, sb, new RectangleF(pad, pad - 6 * S, W - pad * 2, 20 * S), one);

                // Isi halaman: masuk dari arah perpindahan sambil memudar masuk.
                float ep = Ease(pageClock.ElapsedMilliseconds / (float)PageMs);
                float dx = (1f - ep) * 28 * S * dir;
                Step st = pages[page];
                GraphicsState gs = g.Save();
                g.TranslateTransform(dx, 0);
                float tile = 88 * S, ty = 52 * S;
                RectangleF tr = new RectangleF((W - tile) / 2, ty, tile, tile);
                using (GraphicsPath tp = RoundRect(tr, 24 * S))
                using (SolidBrush tb = new SolidBrush(Fade(Color.FromArgb(Theme.Dark ? 60 : 36, Theme.Accent), ep)))
                    g.FillPath(tb, tp);
                using (StringFormat gc = new StringFormat()) using (SolidBrush gb = new SolidBrush(Fade(accentText, ep)))
                {
                    gc.Alignment = StringAlignment.Center; gc.LineAlignment = StringAlignment.Center;
                    g.DrawString(st.Glyph, glyphF, gb, tr, gc);
                }
                using (SolidBrush tb = new SolidBrush(Fade(Theme.Text, ep)))
                    g.DrawString(st.Title, titleF, tb, new RectangleF(pad, tr.Bottom + 16 * S, W - pad * 2, 32 * S), one);
                using (SolidBrush bb = new SolidBrush(Fade(sub, ep)))
                    g.DrawString(st.Body, bodyF, bb, new RectangleF(pad + 6 * S, tr.Bottom + 50 * S, W - pad * 2 - 12 * S, 76 * S), center);
                g.Restore(gs);

                // Halaman "Atur sesukamu": tautan ke Pengaturan.
                bool last = page == pages.Length - 1, inst = pages[page] == installStep;
                if (pages[page] == steps[steps.Length - 1])
                {
                    SizeF ls = g.MeasureString("Buka Pengaturan", boldF);
                    RectangleF lr = new RectangleF((W - ls.Width - 16 * S) / 2, 266 * S, ls.Width + 16 * S, 26 * S);
                    hits["settings"] = lr;
                    if (hover == "settings" || pressed == "settings")
                        using (GraphicsPath lp = RoundRect(lr, 6 * S)) using (SolidBrush hb = new SolidBrush(pressed == "settings" ? Theme.Pressed : Theme.Hover)) g.FillPath(hb, lp);
                    using (SolidBrush lb = new SolidBrush(Fade(accentText, ep)))
                        g.DrawString("Buka Pengaturan", boldF, lb, lr, one);
                    FocusRing(g, "settings", lr, 6 * S);
                }

                // Titik halaman (bisa diklik).
                float dot = 7 * S, gap = 10 * S, dy = H - pad - 36 * S - 24 * S;
                float total = pages.Length * dot + (pages.Length - 1) * gap + 10 * S;   // titik aktif lebih lebar
                float x = (W - total) / 2;
                for (int i = 0; i < pages.Length; i++)
                {
                    float dw = i == page ? dot + 10 * S : dot;
                    RectangleF dr = new RectangleF(x, dy, dw, dot);
                    using (GraphicsPath dp = RoundRect(dr, dot / 2)) using (SolidBrush db = new SolidBrush(i == page ? Theme.Accent : dotOff)) g.FillPath(db, dp);
                    hits["dot" + i] = RectangleF.Inflate(dr, gap / 2, 8 * S);
                    x += dw + gap;
                }

                // Tombol: Lewati (kiri), Kembali + Lanjut/Mulai (kanan).
                float bh = 36 * S, by = H - pad - bh, bw = 104 * S;
                // Kartu pasang: tombol utama lebar "Pasang & jalankan saat login", Lewati tetap di kiri.
                float nw = inst ? 214 * S : bw;
                RectangleF next = new RectangleF(W - pad - nw, by, nw, bh);
                if (inst) Button(g, "install", next, "Pasang & jalankan saat login", true);
                else Button(g, "next", next, last ? "Mulai" : "Lanjut", true);
                if (page > 0) Button(g, "back", new RectangleF(next.X - 10 * S - bw, by, bw, bh), "Kembali", false);
                if (!last || inst)
                {
                    SizeF ss = g.MeasureString("Lewati", bodyF);
                    RectangleF sr = new RectangleF(pad - 8 * S, by, ss.Width + 16 * S, bh);
                    hits["skip"] = sr;
                    if (hover == "skip" || pressed == "skip")
                        using (GraphicsPath sp = RoundRect(sr, 8 * S)) using (SolidBrush hb = new SolidBrush(pressed == "skip" ? Theme.Pressed : Theme.Hover)) g.FillPath(hb, sp);
                    using (SolidBrush skb = new SolidBrush(sub)) g.DrawString("Lewati", bodyF, skb, sr, one);
                    FocusRing(g, "skip", sr, 8 * S);
                }
            }
        }

        void Button(Graphics g, string id, RectangleF r, string label, bool primary)
        {
            hits[id] = r;
            Color fill = primary ? Theme.Accent : (Theme.Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0));
            if (id == pressed) fill = ControlPaint.Dark(fill, 0.1f);
            else if (id == hover) fill = primary ? ControlPaint.Light(fill, 0.15f) : (Theme.Dark ? Color.FromArgb(85, 255, 255, 255) : Color.FromArgb(45, 0, 0, 0));
            // tombol yang ditekan mengecil sedikit
            RectangleF d = id == pressed ? RectangleF.Inflate(r, -1.5f * S, -1.5f * S) : r;
            using (GraphicsPath p = RoundRect(d, 8 * S)) using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            using (StringFormat c = new StringFormat()) using (SolidBrush t = new SolidBrush(primary ? Color.White : Theme.Text))
            {
                c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                g.DrawString(label, boldF, t, d, c);
            }
            FocusRing(g, id, r, 8 * S);
        }

        void FocusRing(Graphics g, string id, RectangleF r, float rad)
        {
            if (!keyboardUsed || focus != id) return;
            RectangleF o = RectangleF.Inflate(r, 3 * S, 3 * S);
            using (GraphicsPath p = RoundRect(o, rad + 3 * S)) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
        }

        // ---------- interaksi ----------

        string HitAt(Point p)
        {
            foreach (KeyValuePair<string, RectangleF> kv in hits) if (kv.Value.Contains(p)) return kv.Key;
            return null;
        }

        void Press(string id)
        {
            if (id == null || closing) return;
            if (id == "next") { if (page == pages.Length - 1) Finish(); else Go(page + 1); }
            else if (id == "install") { Finish(); Install.FromMain(true); }   // salin, jalankan salinan terpasang, lalu keluar
            else if (id == "back") Go(page - 1);
            else if (id == "skip") Finish();
            else if (id == "settings") { Program.OpenSettings(); Finish(); }
            else if (id.StartsWith("dot", StringComparison.Ordinal))
            {
                int i;
                if (int.TryParse(id.Substring(3), out i)) Go(i);
            }
        }

        void Go(int to)
        {
            to = Math.Max(0, Math.Min(pages.Length - 1, to));
            if (to == page) { Redraw(); return; }
            dir = to > page ? 1 : -1;
            page = to;
            List<string> order = FocusOrder();
            if (!order.Contains(focus)) focus = order[order.Count - 1];   // tombol utama
            pageClock.Restart();
            if (!anim.Enabled) anim.Start();
            Redraw();
        }

        List<string> FocusOrder()
        {
            List<string> o = new List<string>();
            bool last = page == pages.Length - 1, inst = pages[page] == installStep;
            if (!last || inst) o.Add("skip");
            if (pages[page] == steps[steps.Length - 1]) o.Add("settings");
            if (page > 0) o.Add("back");
            o.Add(inst ? "install" : "next");
            return o;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (closing) return true;
            keyboardUsed = true;
            switch (keyData)
            {
                case Keys.Escape: Finish(); return true;
                case Keys.Right: case Keys.PageDown: if (page < pages.Length - 1) Go(page + 1); return true;
                case Keys.Left: case Keys.PageUp: if (page > 0) Go(page - 1); return true;
                case Keys.Home: Go(0); return true;
                case Keys.End: Go(pages.Length - 1); return true;
                case Keys.Tab:
                case Keys.Shift | Keys.Tab:
                    {
                        List<string> o = FocusOrder();
                        int i = o.IndexOf(focus);
                        i = keyData == Keys.Tab ? (i + 1) % o.Count : (i - 1 + o.Count) % o.Count;
                        focus = o[Math.Max(0, i)];
                        Redraw();
                        return true;
                    }
                case Keys.Enter: case Keys.Space: { List<string> fo = FocusOrder(); Press(fo.Contains(focus) ? focus : fo[fo.Count - 1]); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void OnEscape() { Finish(); }

        // Ditutup dengan cara apa pun: tandai selesai, simpan, lalu buang jendelanya.
        void Finish()
        {
            if (closing) return;
            closing = true;
            OutsideClick.Remove(this);
            ReleaseEscape();
            try
            {
                if (!Settings.FirstRunDone) { Settings.FirstRunDone = true; Settings.Save(); }
            }
            catch (Exception ex) { Program.Log(ex); }
            if (current == this) current = null;
            hover = null; pressed = null;
            // Memudar keluar 120 ms dulu (input diabaikan), lalu disembunyikan dan dibuang (EndClose).
            if (!IsHandleCreated || !Visible) { anim.Stop(); EndClose(); return; }
            closeFrom = Math.Max(0f, Math.Min(1f, vis));
            closeClock.Restart();
            if (!anim.Enabled) anim.Start();
        }

        void EndClose()
        {
            try { Hide(); } catch { }
            // Dibuang setelah event yang sedang berjalan selesai (Finish bisa dipanggil dari dalam MouseUp/ProcessCmdKey).
            try { if (IsHandleCreated) BeginInvoke(new MethodInvoker(Dispose)); else Dispose(); } catch { }
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            // Alt+F4: lewat Finish supaya FirstRunDone tersimpan. Keluar dari wiios / logoff tidak pernah dibatalkan
            // (membatalkan FormClosing di sini akan membatalkan Application.Exit).
            if (!closing && e.CloseReason == CloseReason.UserClosing) { e.Cancel = true; Finish(); return; }
            if (!closing)
            {
                closing = true;
                OutsideClick.Remove(this);
                try { if (!Settings.FirstRunDone) { Settings.FirstRunDone = true; Settings.Save(); } } catch { }
            }
            base.OnFormClosing(e);
        }

        void FreeFonts()
        {
            if (titleF != null) { titleF.Dispose(); bodyF.Dispose(); smallF.Dispose(); boldF.Dispose(); glyphF.Dispose(); titleF = null; }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anim.Dispose();
                OutsideClick.Remove(this);
                FreeFonts();
                if (current == this) current = null;
            }
            base.Dispose(disposing);
        }
    }
}
