using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;

namespace Wiios
{
    // Panel ikon tray wiios: turun dari tombol '^' di menu bar. Berisi SEMUA ikon area notifikasi yang diterima
    // TrayHost (termasuk yang tidak muat di bar dan yang disembunyikan app-nya), tanpa memunculkan taskbar Windows.
    // Klik diteruskan ke app pemilik lewat TrayHost (aturan keamanannya tetap sama). Bila TrayHost belum aktif,
    // panel menjelaskan dan menawarkan tombol untuk menyalakannya (tidak pernah dinyalakan tanpa klik pengguna).
    // Dibuat saat dibuka dan dibuang setelah tertutup: tidak ada biaya saat tidak dipakai.
    internal sealed class TrayPanel : AlphaWindow
    {
        sealed class Hit { public string Id; public RectangleF R; public int Serial; }
        sealed class Block { public string Text; public Font F; public bool Muted; public RectangleF R; }

        const int Cols = 6;
        const float OpenMs = 140f, CloseMs = 90f;
        const string PanelTag = "bar:tray";
        const string Hint = "Klik untuk membuka, klik kanan untuk menu";

        static TrayPanel current;   // paling banyak satu panel terbuka

        readonly VTimer anim = new VTimer();   // buka/tutup, selaras layar; hanya hidup selama bergerak
        readonly Stopwatch clock = new Stopwatch();
        readonly Timer settle = new Timer();   // setelah klik kiri: tunggu klik kedua (klik ganda), lalu tutup
        readonly List<Hit> hits = new List<Hit>();
        readonly List<Block> blocks = new List<Block>();
        List<TrayHost.PanelIcon> items = new List<TrayHost.PanelIcon>();
        Action changed;
        Rectangle button;            // tombol '^' di layar
        string mode;                 // "icons", "empty", "off", "wait"
        string hover, focus, pressed;
        int downSerial, leftClicks;
        bool closed, enabling;
        float vis, visFrom;
        float shadow, pad, cell, iconSz, radius, W, H, captionY;
        Font titleF, bodyF, smallF;
        float fontS;
        IntPtr restoreTo;

        protected override bool NoActivate { get { return false; } }

        // Klik tombol '^'. Klik ulang saat panel terbuka = tutup.
        public static void Toggle(Rectangle buttonScreen)
        {
            if (OutsideClick.JustClosed(PanelTag)) return;
            if (current != null && !current.IsDisposed && !current.closed) { current.Close(true); return; }
            TrayPanel p = new TrayPanel();
            current = p;
            p.Open(buttonScreen);
        }

        TrayPanel()
        {
            anim.Tick += delegate { AnimStep(); };
            anim.Failed += delegate
            {
                if (IsDisposed) return;
                if (closed) { Hide(); BeginInvoke(new MethodInvoker(Dispose)); }
                else { vis = 1f; try { Redraw(); } catch (Exception) { } }
            };
            settle.Tick += delegate { settle.Stop(); Close(false); };
            MouseMove += OnMove;
            MouseDown += OnDown;
            MouseUp += OnUp;
            MouseLeave += delegate { if (hover != null) { hover = null; Redraw(); } };
            // App pemilik ikon mengambil fokus (menunya muncul) atau klik di tempat lain: tutup tanpa merebut fokus.
            Deactivate += delegate { if (!closed && clock.ElapsedMilliseconds >= 250) Close(false); };
        }

        void Open(Rectangle btn)
        {
            button = btn;
            restoreTo = Native.GetForegroundWindow();
            changed = OnTrayChanged;
            TrayHost.Changed += changed;
            Reload();
            if (!IsHandleCreated) CreateHandle();
            clock.Restart();
            vis = visFrom = 0f;
            Alpha = 0;
            anim.Start();
            Relayout();
            Show();
            ForceForeground();
            // Bayangan bukan bagian panel: klik di sana dihitung klik di luar (panel menutup).
            OutsideClick.Add(this, PanelTag, delegate (Point p) { return BoxScreen().Contains(p); }, delegate { Close(false); });
            GrabEscapeIfUnfocused();
        }

        protected override void OnEscape() { Close(true); }

        Rectangle BoxScreen()
        {
            return new Rectangle(WinRect.X + (int)shadow, WinRect.Y + (int)shadow, (int)Math.Ceiling(W), (int)Math.Ceiling(H));
        }

        void OnTrayChanged()
        {
            if (closed || IsDisposed) return;
            Reload();
            Relayout();
        }

        void Reload()
        {
            DisposeItems();
            if (TrayHost.Active)
            {
                items = TrayHost.PanelIcons();
                mode = items.Count > 0 ? "icons" : "empty";
            }
            else mode = Settings.TrayIcons ? "wait" : "off";
            if (focus != null && focus.StartsWith("ti:") && FindItem(focus) == null) focus = null;
            if (hover != null && hover.StartsWith("ti:") && FindItem(hover) == null) hover = null;
        }

        TrayHost.PanelIcon FindItem(string id)
        {
            foreach (TrayHost.PanelIcon p in items) if ("ti:" + p.Serial == id) return p;
            return null;
        }

        void DisposeItems()
        {
            foreach (TrayHost.PanelIcon p in items) if (p.Bmp != null) p.Bmp.Dispose();
            items = new List<TrayHost.PanelIcon>();
        }

        // ---------- tata letak ----------

        public override void Relayout()
        {
            UpdateDpi();
            shadow = 12 * S; pad = 10 * S; cell = 40 * S; iconSz = 20 * S; radius = 12 * S;
            if (titleF == null || fontS != S)
            {
                if (titleF != null) { titleF.Dispose(); bodyF.Dispose(); smallF.Dispose(); }
                fontS = S;
                titleF = new Font("Segoe UI Semibold", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                bodyF = new Font("Segoe UI", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                smallF = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            hits.Clear();
            blocks.Clear();
            float x0 = shadow, y0 = shadow;
            if (mode == "icons")
            {
                W = pad * 2 + Cols * cell;
                float y = y0 + pad + 24 * S;
                for (int i = 0; i < items.Count; i++)
                {
                    Hit h = new Hit();
                    h.Id = "ti:" + items[i].Serial; h.Serial = items[i].Serial;
                    h.R = new RectangleF(x0 + pad + (i % Cols) * cell, y + (i / Cols) * cell, cell, cell);
                    hits.Add(h);
                }
                y += ((items.Count + Cols - 1) / Cols) * cell;
                captionY = y;
                H = y + 28 * S - y0;
            }
            else
            {
                W = 300 * S;
                float inner = W - pad * 2 - 4 * S;
                float y = y0 + pad + 2 * S;
                using (Bitmap bmp = new Bitmap(1, 1))
                using (Graphics g = Graphics.FromImage(bmp))
                {
                    if (mode == "empty")
                    {
                        y = AddBlock(g, "Belum ada ikon tray", titleF, false, y, inner);
                        y = AddBlock(g, enabling ? "Menunggu app memasang ulang ikonnya di wiios."
                                                 : "Ikon app akan muncul di sini begitu app memasangnya.", smallF, true, y + 2 * S, inner);
                        y = AddButton("peek", y + 10 * S, 32 * S);
                    }
                    else if (mode == "off")
                    {
                        y = AddBlock(g, "Ikon tray belum dihubungkan ke wiios", titleF, false, y, inner);
                        y = AddBlock(g, "Fitur ini memakai cara kerja eksperimen: wiios menerima ikon tray seperti taskbar Windows dan tetap meneruskannya ke Windows.",
                            smallF, true, y + 4 * S, inner);
                        y = AddButton("enable", y + 12 * S, 34 * S);
                        y = AddButton("peek", y + 6 * S, 28 * S);
                    }
                    else   // "wait": sudah dinyalakan tapi belum bisa menerima ikon (mis. taskbar belum disembunyikan)
                    {
                        y = AddBlock(g, "Ikon tray belum terhubung", titleF, false, y, inner);
                        y = AddBlock(g, "wiios belum bisa menerima ikon tray saat ini. Ikon akan muncul di sini setelah taskbar Windows disembunyikan wiios.",
                            smallF, true, y + 4 * S, inner);
                        y = AddButton("peek", y + 12 * S, 32 * S);
                    }
                }
                H = y + pad - y0;
            }

            int w = (int)Math.Ceiling(W + shadow * 2), hh = (int)Math.Ceiling(H + shadow * 2);
            Point mid = new Point(button.X + button.Width / 2, button.Y + button.Height / 2);
            Rectangle mon = Screen.FromPoint(mid).Bounds;
            int x = mid.X - w / 2;
            int edge = (int)(8 * S);
            x = Math.Max(mon.Left + edge - (int)shadow, Math.Min(x, mon.Right - edge + (int)shadow - w));
            int top = button.Bottom + (int)(4 * S) - (int)shadow;
            WinRect = new Rectangle(x, top, w, hh);
            Redraw();
        }

        float AddBlock(Graphics g, string text, Font f, bool muted, float y, float inner)
        {
            float th = (float)Math.Ceiling(g.MeasureString(text, f, (int)inner).Height);
            Block b = new Block(); b.Text = text; b.F = f; b.Muted = muted;
            b.R = new RectangleF(shadow + pad + 2 * S, y, inner, th);
            blocks.Add(b);
            return y + th;
        }

        float AddButton(string id, float y, float h)
        {
            Hit b = new Hit(); b.Id = id;
            b.R = new RectangleF(shadow + pad, y, W - pad * 2, h);
            hits.Add(b);
            return y + h;
        }

        static string ButtonText(string id)
        {
            return id == "enable" ? "Aktifkan ikon tray wiios" : "Tampilkan taskbar sebentar";
        }

        // ---------- gambar ----------

        protected override void Render(Graphics g)
        {
            float e = anim.Enabled || closed ? vis : 1f;
            Alpha = (byte)(255 * Math.Max(0f, Math.Min(1f, e)));
            float sc = 0.96f + 0.04f * e;   // sedikit membesar dari bawah tombol '^'
            if (sc < 0.9995f)
            {
                float ox = button.X + button.Width / 2f - WinRect.X, oy = shadow;
                g.TranslateTransform(ox, oy); g.ScaleTransform(sc, sc); g.TranslateTransform(-ox, -oy);
            }

            bool dark = Theme.Dark;
            Color bg = dark ? Color.FromArgb(255, 24, 24, 27) : Color.FromArgb(255, 255, 255, 255);
            Color border = dark ? Color.FromArgb(255, 39, 39, 42) : Color.FromArgb(255, 228, 228, 231);
            Color hoverC = dark ? Color.FromArgb(255, 39, 39, 42) : Color.FromArgb(255, 244, 244, 245);
            Color pressC = dark ? Color.FromArgb(255, 52, 52, 56) : Color.FromArgb(255, 228, 228, 231);
            Color text = dark ? Color.FromArgb(255, 250, 250, 250) : Color.FromArgb(255, 9, 9, 11);
            Color muted = dark ? Color.FromArgb(255, 161, 161, 170) : Color.FromArgb(255, 113, 113, 122);

            RectangleF box = new RectangleF(shadow, shadow, W, H);
            for (int i = 6; i >= 1; i--)   // bayangan lembut
            {
                float grow = i * shadow / 6f;
                RectangleF sr = new RectangleF(box.X - grow, box.Y - grow + shadow * 0.35f, box.Width + grow * 2, box.Height + grow * 2);
                using (GraphicsPath sp = RoundRect(sr, radius + grow))
                using (SolidBrush sb = new SolidBrush(Color.FromArgb(dark ? 9 : 5, 0, 0, 0))) g.FillPath(sb, sp);
            }
            using (GraphicsPath p = RoundRect(box, radius))
            {
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                using (Pen pen = new Pen(border, Math.Max(1f, S))) g.DrawPath(pen, p);
            }

            using (SolidBrush tb = new SolidBrush(text))
            using (SolidBrush mb = new SolidBrush(muted))
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            using (StringFormat mid = new StringFormat(StringFormatFlags.NoWrap))
            using (StringFormat right = new StringFormat(StringFormatFlags.NoWrap))
            {
                one.LineAlignment = StringAlignment.Center; one.Trimming = StringTrimming.EllipsisCharacter;
                mid.LineAlignment = StringAlignment.Center; mid.Alignment = StringAlignment.Center; mid.Trimming = StringTrimming.EllipsisCharacter;
                right.LineAlignment = StringAlignment.Center; right.Alignment = StringAlignment.Far;

                if (mode == "icons")
                {
                    RectangleF head = new RectangleF(box.X + pad + 4 * S, box.Y + pad, W - pad * 2 - 8 * S, 22 * S);
                    g.DrawString("Ikon tray", titleF, tb, head, one);
                    g.DrawString(items.Count + " ikon", smallF, mb, head, right);
                    foreach (Hit h in hits)
                    {
                        TrayHost.PanelIcon it = FindItem(h.Id);
                        if (it == null) continue;
                        RectangleF cr = new RectangleF(h.R.X + 2 * S, h.R.Y + 2 * S, h.R.Width - 4 * S, h.R.Height - 4 * S);
                        bool isPressed = h.Id == pressed, isHover = h.Id == hover;
                        if (isPressed || isHover || h.Id == focus)
                            using (GraphicsPath cp = RoundRect(cr, 8 * S))
                            {
                                if (isPressed || isHover) using (SolidBrush hb = new SolidBrush(isPressed ? pressC : hoverC)) g.FillPath(hb, cp);
                                if (h.Id == focus) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, cp);
                            }
                        RectangleF ir = new RectangleF(h.R.X + (h.R.Width - iconSz) / 2f, h.R.Y + (h.R.Height - iconSz) / 2f, iconSz, iconSz);
                        if (!it.Hidden) g.DrawImage(it.Bmp, ir);
                        else
                            using (ImageAttributes ia = new ImageAttributes())
                            {   // disembunyikan app-nya sendiri: tetap bisa diklik, tampil redup
                                ColorMatrix cm = new ColorMatrix(); cm.Matrix33 = 0.5f;
                                ia.SetColorMatrix(cm);
                                g.DrawImage(it.Bmp, Rectangle.Round(ir), 0, 0, it.Bmp.Width, it.Bmp.Height, GraphicsUnit.Pixel, ia);
                            }
                    }
                    // Nama ikon di bawah kisi (pengganti tooltip, juga untuk fokus keyboard).
                    string show = hover != null && hover.StartsWith("ti:") ? hover : focus;
                    TrayHost.PanelIcon cur = show == null ? null : FindItem(show);
                    RectangleF cap = new RectangleF(box.X + pad, captionY, W - pad * 2, 26 * S);
                    if (cur != null) g.DrawString(cur.Label + (cur.Hidden ? " (disembunyikan app)" : ""), smallF, tb, cap, mid);
                    else g.DrawString(Hint, smallF, mb, cap, mid);
                }
                else
                {
                    foreach (Block b in blocks) using (SolidBrush bb = new SolidBrush(b.Muted ? muted : text)) g.DrawString(b.Text, b.F, bb, b.R);
                    foreach (Hit h in hits)
                    {
                        bool primary = h.Id == "enable";
                        bool small = h.Id == "peek" && mode == "off";
                        using (GraphicsPath bp = RoundRect(h.R, 8 * S))
                        {
                            Color fill = primary ? Theme.Accent : (h.Id == pressed ? pressC : h.Id == hover ? hoverC : Color.Empty);
                            if (primary && (h.Id == hover || h.Id == pressed)) fill = Color.FromArgb(h.Id == pressed ? 200 : 225, fill);
                            if (!fill.IsEmpty) using (SolidBrush fb = new SolidBrush(fill)) g.FillPath(fb, bp);
                            if (!primary && !small) using (Pen bpen = new Pen(border, Math.Max(1f, S))) g.DrawPath(bpen, bp);
                            if (h.Id == focus) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, bp);
                        }
                        Brush br = primary ? Brushes.White : small ? (Brush)mb : tb;
                        g.DrawString(ButtonText(h.Id), small ? smallF : (primary ? titleF : bodyF), br, h.R, mid);
                    }
                }
            }
        }

        // ---------- interaksi ----------

        Hit HitAt(Point p)
        {
            foreach (Hit h in hits) if (h.R.Contains(p)) return h;
            return null;
        }

        Rectangle CellScreen(Hit h)
        {
            return new Rectangle(WinRect.X + (int)h.R.X, WinRect.Y + (int)h.R.Y, (int)h.R.Width, (int)h.R.Height);
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (closed) return;
            Hit h = HitAt(e.Location);
            string id = h == null ? null : h.Id;
            if (id != hover) { hover = id; Redraw(); }
        }

        void OnDown(object sender, MouseEventArgs e)
        {
            if (closed) return;
            Hit h = HitAt(e.Location);
            if (h == null) return;
            if (h.Serial != 0)
            {
                if (e.Button != MouseButtons.Left && e.Button != MouseButtons.Right) return;
                settle.Stop();
                downSerial = h.Serial;
                pressed = h.Id;
                TrayHost.PanelMouse(h.Serial, e.Button, true, CellScreen(h));   // klik kedua yang cepat = klik ganda (TrayHost)
            }
            else if (e.Button == MouseButtons.Left) pressed = h.Id;
            Redraw();
        }

        void OnUp(object sender, MouseEventArgs e)
        {
            if (closed) return;
            Hit h = HitAt(e.Location);
            string was = pressed;
            pressed = null;
            if (h != null && h.Serial != 0 && h.Serial == downSerial)
            {
                downSerial = 0;
                TrayHost.PanelMouse(h.Serial, e.Button, false, CellScreen(h));
                if (e.Button == MouseButtons.Right || ++leftClicks >= 2) { Close(false); return; }
                // Klik kiri: panel tetap sebentar supaya klik kedua masih bisa menjadi klik ganda, lalu menutup.
                settle.Interval = Math.Max(200, Math.Min(600, SystemInformation.DoubleClickTime));
                settle.Start();
                Redraw();
                return;
            }
            downSerial = 0;
            if (h != null && h.Serial == 0 && h.Id == was && e.Button == MouseButtons.Left) { Activate(h); return; }
            Redraw();
        }

        void Activate(Hit h)
        {
            if (closed) return;
            if (h.Serial != 0) { Close(false); TrayHost.PanelClick(h.Serial, MouseButtons.Left, CellScreen(h)); return; }
            switch (h.Id)
            {
                case "peek": Close(false); TaskbarHider.PeekTray(); break;
                case "enable": EnableTray(); break;
            }
        }

        // Hanya dari klik/Enter pengguna di tombol "Aktifkan ikon tray wiios". Disimpan seperti dari aplikasi
        // Pengaturan (kunci tampilan "trayIcons"), lalu TrayHost dinyalakan tanpa restart.
        void EnableTray()
        {
            enabling = true;
            Settings.TrayIcons = true;
            Settings.MarkUi("trayIcons");
            Settings.SaveUi();
            TrayHost.Apply();   // menyiarkan TaskbarCreated: app yang sudah berjalan memasang ulang ikonnya lewat wiios
            if (closed || IsDisposed) return;
            focus = null; hover = null;
            Reload();
            Relayout();
        }

        List<string> Order()
        {
            List<string> ids = new List<string>();
            foreach (Hit h in hits) ids.Add(h.Id);
            return ids;
        }

        Hit ById(string id)
        {
            foreach (Hit h in hits) if (h.Id == id) return h;
            return null;
        }

        void MoveFocus(int delta, bool grid)
        {
            List<string> order = Order();
            if (order.Count == 0) return;
            int i = focus == null ? -1 : order.IndexOf(focus);
            int n;
            if (i < 0) n = delta >= 0 ? 0 : order.Count - 1;
            else if (grid)
            {
                n = i + delta;
                if (n < 0 || n >= order.Count) return;   // atas/bawah di tepi kisi: tetap
            }
            else n = (i + delta + order.Count) % order.Count;
            focus = order[n];
            Redraw();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (closed) return true;
            Hit f = focus == null ? null : ById(focus);
            bool icons = mode == "icons";
            switch (keyData)
            {
                case Keys.Escape: Close(true); return true;
                case Keys.Tab: MoveFocus(1, false); return true;
                case Keys.Shift | Keys.Tab: MoveFocus(-1, false); return true;
                case Keys.Right: MoveFocus(1, false); return true;
                case Keys.Left: MoveFocus(-1, false); return true;
                case Keys.Down: MoveFocus(icons && f != null ? Cols : 1, icons && f != null); return true;
                case Keys.Up: MoveFocus(icons && f != null ? -Cols : -1, icons && f != null); return true;
                case Keys.Enter: case Keys.Space:
                    if (f != null) Activate(f);
                    return true;
                case Keys.Apps: case Keys.Shift | Keys.F10:
                    if (f != null && f.Serial != 0) { Close(false); TrayHost.PanelClick(f.Serial, MouseButtons.Right, CellScreen(f)); }
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // ---------- buka / tutup ----------

        // Buka: 140 ms OutCubic (alfa + skala 0,96 -> 1). Tutup: 90 ms InQuad dari posisi saat ini, lalu dibuang.
        void AnimStep()
        {
            float ms = clock.ElapsedMilliseconds;
            bool done;
            if (closed)
            {
                float t = Math.Min(1f, ms / CloseMs);
                vis = visFrom * (1f - t * t);
                done = t >= 1f;
            }
            else
            {
                float t = Math.Min(1f, ms / OpenMs), u = 1f - t;
                vis = 1f - u * u * u;
                done = t >= 1f;
            }
            if (!done) { Redraw(); return; }
            anim.Stop();
            if (closed) { Hide(); BeginInvoke(new MethodInvoker(Dispose)); return; }
            vis = 1f;
            Redraw();
        }

        void Close(bool restoreFocus)
        {
            if (closed) return;
            closed = true;
            if (current == this) current = null;
            OutsideClick.Remove(this);
            ReleaseEscape();
            settle.Stop();
            if (changed != null) { TrayHost.Changed -= changed; changed = null; }
            hover = null; pressed = null;
            if (restoreFocus && restoreTo != IntPtr.Zero && Native.IsWindow(restoreTo) && IsHandleCreated)
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == Handle) Native.SetForegroundWindow(restoreTo);
            }
            if (!IsHandleCreated || !Visible) { anim.Stop(); Hide(); if (IsHandleCreated) BeginInvoke(new MethodInvoker(Dispose)); else Dispose(); return; }
            visFrom = anim.Enabled ? vis : 1f;
            vis = visFrom;
            clock.Restart();
            anim.Start();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anim.Dispose(); settle.Dispose();
                OutsideClick.Remove(this);
                if (changed != null) { TrayHost.Changed -= changed; changed = null; }
                if (current == this) current = null;
                DisposeItems();
                if (titleF != null) { titleF.Dispose(); bodyF.Dispose(); smallF.Dispose(); titleF = null; }
            }
            base.Dispose(disposing);
        }
    }
}
