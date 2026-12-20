using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace Wiios
{
    // Lembar pratinjau "Rapikan Desktop", digambar sendiri supaya serasi dengan panel wiios lain (gelap/terang).
    // Tidak ada yang dipindah sebelum "Rapikan" ditekan.
    // Keyboard: panah = pilih baris, Enter = ganti kelompok, Spasi = sembunyikan ikon, Ctrl+Enter = Rapikan, Esc = Batal.
    internal sealed class TidySheet : AlphaWindow
    {
        sealed class Row { public DesktopEntry Entry; public string Header; public RectangleF R; }

        readonly List<DesktopEntry> entries;
        readonly Action<List<string>> onDone;
        readonly List<Row> rows = new List<Row>();
        int sel = -1, hover = -1, scroll;     // scroll dalam piksel
        bool hideIcons = true;
        string hoverBtn, pressedBtn;
        RectangleF btnGo, btnCancel, toggle, listArea;
        float W, H, pad, rowH, headH, radius;
        Font titleF, bodyF, smallF, boldF;
        float contentH;
        // Muncul 160 ms OutCubic (alfa + skala 0,97 -> 1 dari tengah), tutup 120 ms InQuad. Timer hanya hidup selama bergerak.
        readonly VTimer anim = new VTimer();
        readonly System.Diagnostics.Stopwatch animClock = new System.Diagnostics.Stopwatch();
        float vis = 1f, closeFrom;
        bool closing;
        const float OpenMs = 160f, CloseMs = 120f;

        protected override bool NoActivate { get { return false; } }

        public TidySheet(List<DesktopEntry> entries, Action<List<string>> onDone)
        {
            this.entries = entries;
            this.onDone = onDone;
            MouseMove += OnMove;
            MouseLeave += delegate { if (closing) return; hover = -1; hoverBtn = null; Redraw(); };
            // Hanya klik kiri yang menekan tombol (klik kanan di "Rapikan" tidak boleh langsung memindah berkas).
            MouseDown += delegate (object s, MouseEventArgs e) { if (closing) return; pressedBtn = e.Button == MouseButtons.Left ? BtnAt(e.Location) : null; Redraw(); };
            MouseUp += OnUp;
            MouseWheel += delegate (object s, MouseEventArgs e) { if (!closing) ScrollBy(-Math.Sign(e.Delta) * (int)(rowH * 3)); };
            anim.Tick += delegate
            {
                float ms = animClock.ElapsedMilliseconds;
                if (closing)
                {
                    float t = Math.Min(1f, ms / CloseMs);
                    vis = closeFrom * (1f - t * t);
                    if (t >= 1f) { anim.Stop(); Hide(); Dispose(); return; }
                }
                else
                {
                    float t = Math.Min(1f, ms / OpenMs), u = 1f - t;
                    vis = 1f - u * u * u;
                    if (t >= 1f) { anim.Stop(); vis = 1f; }
                }
                Redraw();
            };
        }

        public void Open()
        {
            if (!IsHandleCreated) CreateHandle();
            vis = 0f; Alpha = 0;
            animClock.Restart();
            anim.Start();
            Relayout();
            Show();
            ForceForeground();
        }

        // Memudar keluar lalu dibuang. Input diabaikan selama memudar.
        void CloseAnimated()
        {
            if (closing) return;
            closing = true;
            if (!IsHandleCreated || !Visible) { anim.Stop(); Hide(); Dispose(); return; }
            closeFrom = Math.Max(0f, Math.Min(1f, vis));
            animClock.Restart();
            if (!anim.Enabled) anim.Start();
        }

        public override void Relayout()
        {
            UpdateDpi();
            W = 640 * S; H = 620 * S; pad = 24 * S; rowH = 32 * S; headH = 34 * S; radius = 16 * S;
            if (titleF == null)
            {
                titleF = new Font("Segoe UI Semibold", 18f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                bodyF = new Font("Segoe UI", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                smallF = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                boldF = new Font("Segoe UI Semibold", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            Rectangle scr = Screen.PrimaryScreen.WorkingArea;
            WinRect = new Rectangle(scr.Left + (scr.Width - (int)W) / 2, scr.Top + (scr.Height - (int)H) / 2, (int)W, (int)H);
            BuildRows();
            Redraw();
        }

        void BuildRows()
        {
            rows.Clear();
            foreach (string g in DesktopTidy.Groups.Concat(new[] { DesktopTidy.Locked }))
            {
                List<DesktopEntry> inGroup = entries.Where(e => e.Group == g).ToList();
                if (inGroup.Count == 0) continue;
                Row h = new Row(); h.Header = g + "  ·  " + inGroup.Count; rows.Add(h);
                foreach (DesktopEntry e in inGroup) { Row r = new Row(); r.Entry = e; rows.Add(r); }
            }
            if (sel >= rows.Count || (sel >= 0 && rows[sel].Entry == null)) sel = FirstEntry();
        }

        int FirstEntry() { for (int i = 0; i < rows.Count; i++) if (rows[i].Entry != null) return i; return -1; }

        // ---------- gambar ----------

        protected override void Render(Graphics g)
        {
            Color bg = Theme.Dark ? Color.FromArgb(255, 36, 36, 40) : Color.FromArgb(255, 248, 248, 250);
            Color border = Theme.Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);
            Color sub = Theme.Dark ? Color.FromArgb(185, 255, 255, 255) : Color.FromArgb(160, 0, 0, 0);
            Color line = Theme.Dark ? Color.FromArgb(36, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0);
            float ev = Math.Max(0f, Math.Min(1f, vis));
            Alpha = (byte)(255 * ev);
            if (ev < 0.9995f)
            {   // skala 0,97 -> 1 dari tengah lembar
                float sc = 0.97f + 0.03f * ev;
                g.TranslateTransform(W / 2, H / 2); g.ScaleTransform(sc, sc); g.TranslateTransform(-W / 2, -H / 2);
            }
            using (GraphicsPath p = RoundRect(new RectangleF(0.5f, 0.5f, W - 1, H - 1), radius))
            {
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                using (Pen pen = new Pen(border, Math.Max(1f, S))) g.DrawPath(pen, p);
            }
            using (SolidBrush text = new SolidBrush(Theme.Text))
            using (SolidBrush subB = new SolidBrush(sub))
            using (StringFormat left = new StringFormat())
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            {
                one.LineAlignment = StringAlignment.Center; one.Trimming = StringTrimming.EllipsisCharacter;
                float y = pad;
                g.DrawString("Rapikan Desktop", titleF, text, pad, y);
                y += 34 * S;
                string intro = "Shortcut di Desktop dijadikan folder di Dock. Milikmu dipindah (bukan dihapus), shortcut publik cukup disalin. Semua bisa dipulangkan " +
                               "kapan saja lewat menu logo, \"Kembalikan desktop\". Klik sebuah baris untuk mengganti kelompoknya.";
                RectangleF ir = new RectangleF(pad, y, W - pad * 2, 60 * S);
                g.DrawString(intro, smallF, subB, ir, left);
                y = ir.Bottom + 8 * S;

                // daftar (bisa di-scroll)
                listArea = new RectangleF(pad, y, W - pad * 2, H - y - 112 * S);
                using (Pen lp = new Pen(line, Math.Max(1f, S))) { g.DrawLine(lp, pad, listArea.Top, W - pad, listArea.Top); g.DrawLine(lp, pad, listArea.Bottom, W - pad, listArea.Bottom); }
                if (rows.Count == 0)
                    using (StringFormat c = new StringFormat()) { c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                        g.DrawString("Tidak ada shortcut di Desktop. Sudah rapi.", bodyF, subB, listArea, c); }
                g.SetClip(listArea);
                float ly = listArea.Top + 4 * S - scroll;
                for (int i = 0; i < rows.Count; i++)
                {
                    Row r = rows[i];
                    float h = r.Entry == null ? headH : rowH;
                    r.R = new RectangleF(listArea.X, ly, listArea.Width, h);
                    if (r.R.Bottom >= listArea.Top && r.R.Top <= listArea.Bottom)
                    {
                        if (r.Entry == null)
                            g.DrawString(r.Header, boldF, text, new RectangleF(r.R.X + 4 * S, r.R.Y + 6 * S, r.R.Width, h - 6 * S), one);
                        else
                        {
                            if (i == sel || i == hover)
                                using (GraphicsPath hp = RoundRect(new RectangleF(r.R.X, r.R.Y + 1 * S, r.R.Width, h - 2 * S), 8 * S))
                                using (SolidBrush hb = new SolidBrush(i == sel ? Theme.Pressed : Theme.Hover))
                                    g.FillPath(hb, hp);
                            if (i == sel)
                                using (GraphicsPath hp = RoundRect(new RectangleF(r.R.X, r.R.Y + 1 * S, r.R.Width, h - 2 * S), 8 * S))
                                using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S)))
                                    g.DrawPath(ring, hp);
                            Bitmap ic = IconCache.Get(r.Entry.Path, IntPtr.Zero, 32);
                            float isz = 20 * S;
                            if (ic != null) g.DrawImage(ic, new RectangleF(r.R.X + 10 * S, r.R.Y + (h - isz) / 2, isz, isz));
                            Brush nb = r.Entry.IsPublic ? (Brush)subB : text;
                            g.DrawString(r.Entry.Name, bodyF, nb, new RectangleF(r.R.X + 40 * S, r.R.Y, r.R.Width * 0.62f, h), one);
                            using (StringFormat rf = new StringFormat(one)) { rf.Alignment = StringAlignment.Far;
                                g.DrawString(r.Entry.IsPublic ? (hideIcons ? "Publik, disalin" : "Publik, dilewati") : "Desktop kamu, dipindah", smallF, subB,
                                    new RectangleF(r.R.X, r.R.Y, r.R.Width - 10 * S, h), rf); }
                        }
                    }
                    ly += h;
                }
                contentH = ly + scroll - listArea.Top;
                g.ResetClip();

                // sakelar sembunyikan ikon
                float ty = listArea.Bottom + 14 * S;
                toggle = new RectangleF(pad, ty, W - pad * 2, 28 * S);
                RectangleF sw = new RectangleF(pad, ty + 4 * S, 36 * S, 20 * S);
                using (GraphicsPath sp = RoundRect(sw, 10 * S))
                using (SolidBrush sb = new SolidBrush(hideIcons ? Theme.Accent : (Theme.Dark ? Color.FromArgb(80, 255, 255, 255) : Color.FromArgb(70, 0, 0, 0))))
                    g.FillPath(sb, sp);
                float knob = 16 * S;
                float kx = hideIcons ? sw.Right - knob - 2 * S : sw.X + 2 * S;
                g.FillEllipse(Brushes.White, kx, sw.Y + 2 * S, knob, knob);
                g.DrawString("Sembunyikan ikon desktop, supaya desktop benar-benar bersih", smallF, text,
                    new RectangleF(sw.Right + 10 * S, ty, W - pad * 2 - sw.Width - 10 * S, 28 * S), one);

                // tombol
                float bw = 112 * S, bh = 36 * S, by = H - pad - bh;
                btnCancel = new RectangleF(W - pad - bw, by, bw, bh);
                btnGo = new RectangleF(btnCancel.X - 10 * S - bw, by, bw, bh);
                DrawButton(g, btnGo, "Rapikan", true);
                DrawButton(g, btnCancel, "Batal", false);
                g.DrawString("Ctrl+Enter = Rapikan   ·   Esc = Batal", smallF, subB, new RectangleF(pad, by, btnGo.X - pad, bh), one);
            }
        }

        void DrawButton(Graphics g, RectangleF r, string label, bool primary)
        {
            string id = primary ? "go" : "cancel";
            Color fill = primary ? Theme.Accent : (Theme.Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0));
            if (id == pressedBtn) fill = ControlPaint.Dark(fill, 0.1f);
            else if (id == hoverBtn) fill = primary ? ControlPaint.Light(fill, 0.15f) : (Theme.Dark ? Color.FromArgb(85, 255, 255, 255) : Color.FromArgb(45, 0, 0, 0));
            using (GraphicsPath p = RoundRect(r, 8 * S))
            using (SolidBrush b = new SolidBrush(fill))
                g.FillPath(b, p);
            using (StringFormat c = new StringFormat()) using (SolidBrush t = new SolidBrush(primary ? Color.White : Theme.Text))
            {
                c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                g.DrawString(label, boldF, t, r, c);
            }
        }

        // ---------- interaksi ----------

        string BtnAt(Point p)
        {
            if (btnGo.Contains(p)) return "go";
            if (btnCancel.Contains(p)) return "cancel";
            if (toggle.Contains(p)) return "toggle";
            return null;
        }

        int RowAt(Point p)
        {
            if (!listArea.Contains(p)) return -1;
            for (int i = 0; i < rows.Count; i++) if (rows[i].Entry != null && rows[i].R.Contains(p)) return i;
            return -1;
        }

        void OnMove(object sender, MouseEventArgs e)
        {
            if (closing) return;
            int h = RowAt(e.Location);
            string b = BtnAt(e.Location);
            if (h != hover || b != hoverBtn) { hover = h; hoverBtn = b; Redraw(); }
        }

        void OnUp(object sender, MouseEventArgs e)
        {
            if (closing) return;
            string b = BtnAt(e.Location);
            string was = pressedBtn;
            pressedBtn = null;
            if (e.Button == MouseButtons.Left && b != null && b == was)
            {
                if (b == "go") Commit();
                else if (b == "cancel") Cancel();
                else if (b == "toggle") { hideIcons = !hideIcons; Redraw(); }
                return;
            }
            int r = RowAt(e.Location);
            // Klik baris (kiri atau kanan) = pilih kelompoknya lewat menu. Lebih jelas daripada harus tahu tombol Enter.
            if (r >= 0) { sel = r; Redraw(); if (e.Button == MouseButtons.Right || e.Button == MouseButtons.Left) GroupMenu(e.Location); }
            else Redraw();
        }

        void GroupMenu(Point at)
        {
            if (sel < 0 || rows[sel].Entry == null) return;
            DesktopEntry ent = rows[sel].Entry;
            ContextMenu cm = new ContextMenu();
            foreach (string grp in DesktopTidy.Groups)
                {
                    string gname = grp;
                    MenuItem mi = new MenuItem(gname, delegate { ent.Group = gname; BuildRows(); SelectEntry(ent); Redraw(); });
                    mi.Checked = ent.Group == gname;
                    cm.MenuItems.Add(mi);
                }
            ShowMenu(cm, at);
        }

        void SelectEntry(DesktopEntry e)
        {
            for (int i = 0; i < rows.Count; i++) if (rows[i].Entry == e) { sel = i; break; }
        }

        void MoveSel(int dir)
        {
            int i = sel;
            do { i += dir; } while (i >= 0 && i < rows.Count && rows[i].Entry == null);
            if (i < 0 || i >= rows.Count) return;
            sel = i;
            // jaga baris terpilih tetap terlihat
            RectangleF r = rows[sel].R;
            if (r.Top < listArea.Top) ScrollBy((int)(r.Top - listArea.Top) - (int)headH);
            else if (r.Bottom > listArea.Bottom) ScrollBy((int)(r.Bottom - listArea.Bottom) + 4);
            else Redraw();
        }

        void ScrollBy(int dy)
        {
            int max = Math.Max(0, (int)(contentH - listArea.Height + 8 * S));
            int n = Math.Max(0, Math.Min(max, scroll + dy));
            if (n != scroll) { scroll = n; Redraw(); }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (closing) return true;
            switch (keyData)
            {
                case Keys.Escape: Cancel(); return true;
                case Keys.Control | Keys.Enter: Commit(); return true;
                case Keys.Down: MoveSel(1); return true;
                case Keys.Up: MoveSel(-1); return true;
                case Keys.Space: hideIcons = !hideIcons; Redraw(); return true;
                case Keys.Enter:
                case Keys.Apps:
                    if (sel >= 0) GroupMenu(new Point((int)rows[sel].R.X + (int)(40 * S), (int)rows[sel].R.Bottom));
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void Commit()
        {
            if (closing) return;
            List<string> folders = DesktopTidy.Execute(entries, hideIcons);
            CloseAnimated();
            onDone(folders);
        }

        void Cancel()
        {
            CloseAnimated();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) anim.Dispose();
            if (disposing && titleF != null) { titleF.Dispose(); bodyF.Dispose(); smallF.Dispose(); boldF.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
