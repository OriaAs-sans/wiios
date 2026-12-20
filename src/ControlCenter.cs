using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Wiios
{
    // Pusat Kontrol wiios: turun dari ikon Wi-Fi di menu bar. Wi-Fi, volume, kecerahan.
    // Semua sumber data (Native WiFi, Core Audio, WMI) dibuka saat panel dibuka dan dilepas saat ditutup.
    internal sealed class ControlCenter : AlphaWindow
    {
        sealed class Hit { public string Id; public RectangleF R; public WifiNetwork Net; }

        Wifi wifi;
        Audio audio;
        List<WifiNetwork> nets = new List<WifiNetwork>();
        int brightness = -1;
        float volume;
        bool muted;
        readonly List<Hit> hits = new List<Hit>();
        string hover, focus, drag;
        int anchorRight, anchorTop;
        float W, pad, rowH, radius;
        Font bold, body, small, glyph;
        readonly VTimer anim = new VTimer();   // buka/tutup, selaras layar; hanya hidup selama bergerak
        readonly Timer rescan = new Timer();
        float fontS;
        readonly Stopwatch clock = new Stopwatch();
        // Muncul: pegas ~0,22 dtk (hampir tanpa pantul) membesar dari pojok kanan atas. Tutup: 120 ms InQuad.
        readonly SpringValue openK = new SpringValue();
        bool closing;
        float vis = 1f, closeFrom;
        const float CloseMs = 120f;
        const int MaxNets = 6;

        protected override bool NoActivate { get { return false; } }

        public ControlCenter()
        {
            openK.Spec = new SpringSpec(0.22f, 0.9f);
            anim.Tick += delegate { AnimStep(); };
            rescan.Interval = 1800;   // hasil scan Wi-Fi datang belakangan: baca ulang sekali
            rescan.Tick += delegate { rescan.Stop(); if (wifi != null) { nets = wifi.Networks(); Relayout(); } };
            Deactivate += delegate { Close2(); };
            MouseMove += OnMove;
            MouseDown += OnDown;
            MouseUp += delegate { drag = null; };
            // Scroll di atas slider = atur volume/kecerahan 5% per langkah.
            MouseWheel += delegate (object s, MouseEventArgs e)
            {
                Hit h = HitAt(e.Location);
                if (h == null || closing) return;
                string id = h.Id == "vol-icon" ? "vol" : h.Id == "bright-icon" ? "bright" : h.Id;
                if (id != "vol" && id != "bright") return;
                float cur = id == "vol" ? volume : brightness / 100f;
                ApplySlider(id, Math.Max(0f, Math.Min(1f, cur + Math.Sign(e.Delta) * 0.05f)));
            };
            MouseLeave += delegate { if (hover != null) { hover = null; Redraw(); } };
        }

        public void Open(int rightEdge, int top)
        {
            anchorRight = rightEdge; anchorTop = top;
            if (closing) EndClose(false);   // dibuka lagi saat masih memudar keluar
            wifi = new Wifi();
            audio = new Audio();
            if (wifi.Available) { wifi.Scan(); nets = wifi.Networks(); rescan.Start(); }
            if (audio.Available) { volume = audio.Level; muted = audio.Muted; }
            // Kecerahan dibaca lewat WMI (lambat, ±0,2 dtk): di thread latar supaya panel langsung muncul.
            brightness = Brightness.Cached;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate
            {
                int b = Brightness.Get();
                try { if (IsHandleCreated && !IsDisposed) BeginInvoke(new MethodInvoker(delegate { if (Visible && b != brightness && drag != "bright") { brightness = b; Relayout(); } })); }
                catch { }
            });
            focus = null;
            if (!IsHandleCreated) CreateHandle();
            openK.Snap(0f); openK.Target = 1f;
            vis = 0f;
            Alpha = 0;
            anim.Start();
            Relayout();
            Show();
            ForceForeground();
            // Klik di luar panel (termasuk di menu bar/Dock, yang tidak pernah mengambil fokus) = tutup.
            OutsideClick.Add(this, "bar:quick", delegate (Point p) { return WinRect.Contains(p); }, Close2);
            GrabEscapeIfUnfocused();
        }

        protected override void OnEscape() { Close2(); }

        public void Close2()
        {
            OutsideClick.Remove(this);
            ReleaseEscape();
            if (!Visible || closing) return;
            rescan.Stop();
            drag = null; hover = null; focus = null;
            // Memudar keluar 120 ms (input diabaikan), lalu sembunyi dan lepas sumber data (EndClose).
            closing = true;
            closeFrom = vis;
            clock.Restart();
            anim.Start();
            Redraw();
        }

        void AnimStep()
        {
            if (closing)
            {
                float t = Math.Min(1f, clock.ElapsedMilliseconds / CloseMs);
                vis = closeFrom * (1f - t * t);
                if (t >= 1f) { EndClose(true); return; }
                Redraw();
                return;
            }
            openK.Step(anim.Dt);
            if (openK.Settled(0.002f, 0.01f)) { openK.Snap(1f); anim.Stop(); }
            vis = openK.Value;
            Redraw();
        }

        void EndClose(bool hide)
        {
            closing = false;
            anim.Stop();
            vis = 1f;
            if (hide) Hide();
            if (wifi != null) { wifi.Dispose(); wifi = null; }
            if (audio != null) { audio.Dispose(); audio = null; }
            if (hide) Program.ControlCenterClosed();
        }

        int NetRows() { return Math.Min(MaxNets, nets.Count); }

        public override void Relayout()
        {
            UpdateDpi();
            W = 340 * S; pad = 14 * S; rowH = 34 * S; radius = 14 * S;
            if (bold == null || fontS != S)
            {
                if (bold != null) { bold.Dispose(); body.Dispose(); small.Dispose(); glyph.Dispose(); }
                fontS = S;
                bold = new Font("Segoe UI Semibold", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                body = new Font("Segoe UI", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                small = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                glyph = new Font(Glyphs.Family, 15f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            float h = pad + 32 * S;                                    // judul Wi-Fi
            h += wifi != null && wifi.Available ? (NetRows() + 1) * rowH : rowH; // jaringan + "Jaringan lain"
            h += 14 * S + 24 * S + 38 * S;                              // garis + label suara + slider
            if (brightness >= 0) h += 24 * S + 38 * S;
            h += 24 * S + 36 * S;                                       // jaga layar menyala: label + pilihan durasi
            h += 14 * S + 3 * 30 * S + pad;                             // garis + 3 tautan
            int w = (int)Math.Ceiling(W), hh = (int)Math.Ceiling(h);
            int x = Math.Min(anchorRight, Screen.FromPoint(new Point(anchorRight - (int)(64 * S), anchorTop)).Bounds.Right - 8) - w;   // monitor bar yang diklik
            WinRect = new Rectangle(x, anchorTop, w, hh);
            Redraw();
        }

        // ---------- gambar ----------

        protected override void Render(Graphics g)
        {
            float e = Math.Max(0f, Math.Min(1f, vis));
            Alpha = (byte)(255 * Math.Min(1f, e * 1.4f));   // alfa sedikit mendahului skala
            if (e < 0.9995f)
            {   // membesar dari pojok kanan atas (di bawah ikon menu bar), 0,94 -> 1
                float sc = 0.94f + 0.06f * e, ox = W, oy = 0f;
                g.TranslateTransform(ox, oy); g.ScaleTransform(sc, sc); g.TranslateTransform(-ox, -oy);
            }

            hits.Clear();
            Color bg = Theme.Dark ? Color.FromArgb(255, 36, 36, 40) : Color.FromArgb(255, 248, 248, 250);
            Color border = Theme.Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);
            Color sub = Theme.Dark ? Color.FromArgb(185, 255, 255, 255) : Color.FromArgb(160, 0, 0, 0);
            Color line = Theme.Dark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);
            using (GraphicsPath p = RoundRect(new RectangleF(0.5f, 0.5f, W - 1, WinRect.Height - 1), radius))
            {
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                using (Pen pen = new Pen(border, Math.Max(1f, S))) g.DrawPath(pen, p);
            }

            using (SolidBrush text = new SolidBrush(Theme.Text))
            using (SolidBrush subB = new SolidBrush(sub))
            using (Pen lp = new Pen(line, Math.Max(1f, S)))
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            using (StringFormat right = new StringFormat(StringFormatFlags.NoWrap))
            {
                one.LineAlignment = StringAlignment.Center; one.Trimming = StringTrimming.EllipsisCharacter;
                right.LineAlignment = StringAlignment.Center; right.Alignment = StringAlignment.Far;
                float y = pad;
                float inner = W - pad * 2;

                // --- Wi-Fi ---
                WifiNetwork cur = nets.Find(n => n.Connected);
                g.DrawString("", glyph, text, new RectangleF(pad, y, 24 * S, 32 * S), one);
                g.DrawString("Wi-Fi", bold, text, new RectangleF(pad + 26 * S, y, 120 * S, 32 * S), one);
                string status = wifi == null || !wifi.Available ? "Tidak ada adaptor" : cur != null ? "Tersambung" : "Tidak tersambung";
                g.DrawString(status, small, subB, new RectangleF(pad, y, inner, 32 * S), right);
                y += 32 * S;
                if (wifi != null && wifi.Available)
                {
                    for (int i = 0; i < NetRows(); i++)
                    {
                        WifiNetwork n = nets[i];
                        RectangleF r = new RectangleF(pad * 0.5f, y, W - pad, rowH);
                        string id = "net:" + i;
                        Row(g, r, id);
                        Hit h = new Hit(); h.Id = id; h.R = r; h.Net = n; hits.Add(h);
                        g.DrawString(SignalGlyph(n.Signal), glyph, text, new RectangleF(r.X + pad * 0.5f, y, 24 * S, rowH), one);
                        g.DrawString(n.Ssid, n.Connected ? bold : body, text, new RectangleF(r.X + pad * 0.5f + 28 * S, y, inner - 110 * S, rowH), one);
                        string tail = n.Connected ? "Putuskan" : n.HasProfile ? "Sambung" : (n.Secured ? "" : "");
                        Font tf = n.Connected || n.HasProfile ? small : glyph;
                        if (tail.Length > 0) g.DrawString(tail, tf, n.Connected || n.HasProfile ? (Brush)subB : text, new RectangleF(r.X, y, r.Width - pad * 0.5f, rowH), right);
                        y += rowH;
                    }
                    RectangleF more = new RectangleF(pad * 0.5f, y, W - pad, rowH);
                    Row(g, more, "netmore");
                    Hit hm = new Hit(); hm.Id = "netmore"; hm.R = more; hits.Add(hm);
                    g.DrawString(nets.Count > MaxNets ? "Jaringan lain…" : "Sambung ke jaringan baru…", body, text,
                        new RectangleF(more.X + pad * 0.5f + 28 * S, y, inner, rowH), one);
                    y += rowH;
                }
                else
                {
                    g.DrawString("Wi-Fi tidak tersedia di PC ini.", small, subB, new RectangleF(pad, y, inner, rowH), one);
                    y += rowH;
                }

                y += 7 * S; g.DrawLine(lp, pad, y, W - pad, y); y += 7 * S;

                // --- Suara ---
                g.DrawString("Suara", small, subB, new RectangleF(pad, y, inner, 24 * S), one);
                y += 24 * S;
                Slider(g, "vol", y, muted ? "" : "", audio != null && audio.Available ? volume : 0f, text, subB, one, right);
                y += 38 * S;

                // --- Layar ---
                if (brightness >= 0)
                {
                    g.DrawString("Layar", small, subB, new RectangleF(pad, y, inner, 24 * S), one);
                    y += 24 * S;
                    Slider(g, "bright", y, "", brightness / 100f, text, subB, one, right);
                    y += 38 * S;
                }

                // --- Jaga layar menyala ---
                g.DrawString("Jaga layar menyala", small, subB, new RectangleF(pad, y, inner, 24 * S), one);
                using (SolidBrush accB = new SolidBrush(Theme.Accent))
                    g.DrawString(Awake.Status, small, Awake.Active ? (Brush)accB : subB, new RectangleF(pad, y, inner, 24 * S), right);
                y += 24 * S;
                {
                    int cn = Awake.Labels.Length;
                    float gap = 6 * S, cw = (inner - gap * (cn - 1)) / cn;
                    Color chipBg = Theme.Dark ? Color.FromArgb(40, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0);
                    using (StringFormat mid = new StringFormat(StringFormatFlags.NoWrap))
                    {
                        mid.Alignment = StringAlignment.Center; mid.LineAlignment = StringAlignment.Center;
                        for (int i = 0; i < cn; i++)
                        {
                            string cid = "awake:" + i;
                            bool on = Awake.Mode == i;
                            RectangleF cr = new RectangleF(pad + i * (cw + gap), y + 3 * S, cw, 30 * S);
                            Hit hc = new Hit(); hc.Id = cid; hc.R = cr; hits.Add(hc);
                            using (GraphicsPath cp = RoundRect(cr, 8 * S))
                            {
                                using (SolidBrush cb = new SolidBrush(on ? Theme.Accent : chipBg)) g.FillPath(cb, cp);
                                if (!on && cid == hover) using (SolidBrush hb = new SolidBrush(Theme.Hover)) g.FillPath(hb, cp);
                                if (cid == focus) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, cp);
                            }
                            g.DrawString(Awake.Labels[i], small, on ? Brushes.White : text, cr, mid);
                        }
                    }
                }
                y += 36 * S;

                y += 7 * S; g.DrawLine(lp, pad, y, W - pad, y); y += 7 * S;

                // --- Tautan ---
                foreach (string[] link in new[] {
                    new[] { "link:quick", "Pengaturan cepat Windows…" },
                    new[] { "link:wifi", "Pengaturan Wi-Fi…" },
                    new[] { "link:sound", "Pengaturan suara…" } })
                {
                    RectangleF r = new RectangleF(pad * 0.5f, y, W - pad, 30 * S);
                    Row(g, r, link[0]);
                    Hit h = new Hit(); h.Id = link[0]; h.R = r; hits.Add(h);
                    g.DrawString(link[1], body, text, new RectangleF(r.X + pad * 0.5f, y, inner, 30 * S), one);
                    y += 30 * S;
                }
            }
        }

        void Row(Graphics g, RectangleF r, string id)
        {
            if (id != hover && id != focus) return;
            using (GraphicsPath p = RoundRect(new RectangleF(r.X, r.Y + 1 * S, r.Width, r.Height - 2 * S), 8 * S))
            {
                using (SolidBrush b = new SolidBrush(Theme.Hover)) g.FillPath(b, p);
                if (id == focus) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
            }
        }

        void Slider(Graphics g, string id, float y, string icon, float value, Brush text, Brush sub, StringFormat one, StringFormat right)
        {
            RectangleF iconR = new RectangleF(pad, y, 26 * S, 38 * S);
            Hit hi = new Hit(); hi.Id = id + "-icon"; hi.R = iconR; hits.Add(hi);
            g.DrawString(icon, glyph, text, iconR, one);
            RectangleF track = new RectangleF(pad + 34 * S, y + 15 * S, W - pad * 2 - 34 * S - 44 * S, 8 * S);
            Hit ht = new Hit(); ht.Id = id; ht.R = new RectangleF(track.X - 6 * S, y, track.Width + 12 * S, 38 * S); hits.Add(ht);
            Color rail = Theme.Dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(50, 0, 0, 0);
            using (GraphicsPath p = RoundRect(track, 4 * S)) using (SolidBrush b = new SolidBrush(rail)) g.FillPath(b, p);
            RectangleF fill = new RectangleF(track.X, track.Y, Math.Max(track.Height, track.Width * value), track.Height);
            using (GraphicsPath p = RoundRect(fill, 4 * S)) using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
            float kx = track.X + track.Width * value, kr = 9 * S;
            g.FillEllipse(Brushes.White, kx - kr, track.Y + track.Height / 2 - kr, kr * 2, kr * 2);
            using (Pen kp = new Pen(Color.FromArgb(60, 0, 0, 0), Math.Max(1f, S))) g.DrawEllipse(kp, kx - kr, track.Y + track.Height / 2 - kr, kr * 2, kr * 2);
            if (focus == id) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawEllipse(ring, kx - kr - 3 * S, track.Y + track.Height / 2 - kr - 3 * S, kr * 2 + 6 * S, kr * 2 + 6 * S);
            g.DrawString((int)Math.Round(value * 100) + "%", body, text, new RectangleF(W - pad - 44 * S, y, 44 * S, 38 * S), right);
        }

        static string SignalGlyph(int q)
        {
            if (q < 25) return "";
            if (q < 50) return "";
            if (q < 75) return "";
            return "";
        }

        // ---------- interaksi ----------

        Hit HitAt(Point p)
        {
            foreach (Hit h in hits) if (h.R.Contains(p)) return h;
            return null;
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (closing) return;
            if (drag != null && e.Button == MouseButtons.Left) { SetSlider(drag, e.X); return; }
            Hit h = HitAt(e.Location);
            string id = h == null ? null : h.Id;
            if (id != hover) { hover = id; Redraw(); }
        }

        void OnDown(object sender, MouseEventArgs e)
        {
            Hit h = HitAt(e.Location);
            if (h == null || e.Button != MouseButtons.Left || closing) return;
            Activate(h, e.X);
        }

        void Activate(Hit h, int x)
        {
            if (h.Id == "vol" || h.Id == "bright") { drag = h.Id; SetSlider(h.Id, x); return; }
            if (h.Id.StartsWith("awake:"))
            {
                int ai = int.Parse(h.Id.Substring(6));
                if (Awake.Mode == ai) Awake.Stop(); else Awake.Start(ai);   // pilihan yang sama diklik lagi = matikan
                Redraw();
                return;
            }
            if (h.Id == "vol-icon") { if (audio != null) { muted = !muted; audio.Muted = muted; Redraw(); } return; }
            if (h.Id.StartsWith("net:") && h.Net != null)
            {
                // Klik jaringan yang tersambung hanya memutus bila tepat di tulisan "Putuskan" (hindari putus tak sengaja).
                if (h.Net.Connected) { if (x >= h.R.Right - 90 * S) wifi.Disconnect(); else return; }
                else if (h.Net.HasProfile) wifi.Connect(h.Net);
                else { Close2(); Shell.Open("ms-availablenetworks:"); return; }   // jaringan baru: panel resmi Windows
                rescan.Stop(); rescan.Start();
                return;
            }
            switch (h.Id)
            {
                case "netmore": Close2(); Shell.Open("ms-availablenetworks:"); break;
                case "link:quick": Close2(); KeyInput.Win(0x41); break;
                case "link:wifi": Close2(); Shell.Open("ms-settings:network-wifi"); break;
                case "link:sound": Close2(); Shell.Open("ms-settings:sound"); break;
            }
        }

        void SetSlider(string id, int x)
        {
            float trackX = pad + 34 * S, trackW = W - pad * 2 - 34 * S - 44 * S;
            float v = Math.Max(0f, Math.Min(1f, (x - trackX) / trackW));
            ApplySlider(id, v);
        }

        void ApplySlider(string id, float v)
        {
            if (id == "vol" && audio != null)
            {
                volume = v; audio.Level = v;
                if (muted && v > 0) { muted = false; audio.Muted = false; }
            }
            else if (id == "bright")
            {
                int b = (int)Math.Round(v * 100);
                if (b != brightness) { brightness = b; Brightness.SetAsync(b); }   // WMI lambat: dikirim di thread latar
            }
            Redraw();
        }

        List<string> FocusOrder()
        {
            List<string> ids = new List<string>();
            foreach (Hit h in hits) if (!h.Id.EndsWith("-icon")) ids.Add(h.Id);
            return ids;
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (closing) return true;
            List<string> order = FocusOrder();
            int i = focus == null ? -1 : order.IndexOf(focus);
            switch (keyData)
            {
                case Keys.Escape: Close2(); return true;
                case Keys.Down: case Keys.Tab: focus = order.Count == 0 ? null : order[(i + 1) % order.Count]; Redraw(); return true;
                case Keys.Up: case Keys.Shift | Keys.Tab: focus = order.Count == 0 ? null : order[(i - 1 + order.Count) % order.Count]; Redraw(); return true;
                case Keys.Left: case Keys.Right:
                    if (focus == "vol" || focus == "bright")
                    {
                        float cur = focus == "vol" ? volume : brightness / 100f;
                        ApplySlider(focus, Math.Max(0f, Math.Min(1f, cur + (keyData == Keys.Right ? 0.05f : -0.05f))));
                    }
                    return true;
                case Keys.Enter: case Keys.Space:
                    if (focus == "vol" && audio != null) { muted = !muted; audio.Muted = muted; Redraw(); return true; }
                    foreach (Hit h in hits) if (h.Id == focus && focus != "vol" && focus != "bright") { Activate(h, int.MaxValue); break; }
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anim.Dispose(); rescan.Dispose();
                OutsideClick.Remove(this);
                if (wifi != null) wifi.Dispose();
                if (audio != null) audio.Dispose();
                if (bold != null) { bold.Dispose(); body.Dispose(); small.Dispose(); glyph.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
