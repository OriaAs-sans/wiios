using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Pop-up "Edit daftar Dock": jendela modal milik Pengaturan. Tiap perubahan langsung disimpan ke pins.txt
    // lalu wiios diberi tahu (kode 7), jadi Dock berubah saat itu juga. Digambar sendiri seperti SettingsApp.
    internal sealed class DockEditor : Form
    {
        // ---------- animasi ----------
        static readonly Stopwatch clk = Stopwatch.StartNew();
        static long Now() { return clk.ElapsedMilliseconds; }

        sealed class An
        {
            public float From, To; public long T0; public int Dur;
            public An(float v) { From = To = v; }
            public float Val(long now)
            {
                if (Dur <= 0 || now - T0 >= Dur) return To;
                float t = Math.Max(0f, (now - T0) / (float)Dur), u = 1f - t;
                return From + (To - From) * (1f - u * u * u);
            }
            public bool Active(long now) { return Dur > 0 && now - T0 < Dur; }
            public void Go(float to, int dur, long now) { From = Val(now); To = to; T0 = now; Dur = dur; }
            public void Set(float v) { From = To = v; Dur = 0; }
        }

        static Color Lerp(Color a, Color b, float t)
        {
            t = Math.Max(0f, Math.Min(1f, t));
            return Color.FromArgb((int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        sealed class Row
        {
            public PinSpec Spec; public string Name; public bool IsFolder;
            public readonly An Y = new An(0f);      // posisi di isi daftar (piksel, tanpa gulir)
            public readonly An Hov = new An(0f);
        }

        // ---------- keadaan ----------
        readonly Rectangle ownerBounds;
        float S;
        Font titleF, bodyF, smallF, glyphF;
        readonly List<Row> rows = new List<Row>();
        bool adding;                       // false = daftar Dock, true = pilih app untuk ditambah
        int zone;                          // fokus keyboard: 0 daftar, 1 tombol kiri, 2 tombol kanan
        int focusRow = -1, hoverRow = -1, pressRow = -1, hoverBtn;   // hoverBtn: 1 kiri, 2 kanan
        bool hoverDel, keyboardUsed, dragging;
        int pressBtn;
        Point pressPt;
        float dragOff, dragY, scroll;
        int dragStart;
        string query = "";
        List<SearchItem> filt = new List<SearchItem>();
        int sel;
        bool loadingApps;
        RectangleF btnL, btnR;
        readonly VTimer animTimer = new VTimer();   // selaras layar; hidup hanya selama ada animasi (diatur di OnPaint)
        bool animActive;

        Color Rail { get { return Theme.Dark ? Color.FromArgb(70, 255, 255, 255) : Color.FromArgb(45, 0, 0, 0); } }
        Color Sub { get { return Theme.Dark ? Color.FromArgb(190, 255, 255, 255) : Color.FromArgb(165, 0, 0, 0); } }
        Color Card { get { return Theme.Dark ? Color.FromArgb(255, 43, 43, 47) : Color.FromArgb(255, 255, 255, 255); } }
        Color CardHover { get { return Theme.Dark ? Color.FromArgb(255, 50, 50, 55) : Color.FromArgb(255, 248, 248, 250); } }
        Color ButtonFill { get { return Theme.Dark ? Color.FromArgb(255, 62, 62, 68) : Color.FromArgb(255, 232, 232, 236); } }
        Color ButtonHover { get { return Theme.Dark ? Color.FromArgb(255, 76, 76, 84) : Color.FromArgb(255, 220, 220, 226); } }
        Color ButtonPressed { get { return Theme.Dark ? Color.FromArgb(255, 54, 54, 60) : Color.FromArgb(255, 205, 205, 212); } }
        Color Back { get { return Theme.Dark ? Color.FromArgb(255, 30, 30, 33) : Color.FromArgb(255, 242, 242, 245); } }

        float Pitch { get { return 56 * S; } }
        float RowH { get { return 52 * S; } }
        float Pad { get { return 16 * S; } }
        float ListTop { get { return 72 * S; } }
        float ListBottom { get { return ClientSize.Height - 68 * S; } }

        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);

        public static void Open(SettingsApp owner)
        {
            using (DockEditor d = new DockEditor(owner.Bounds, owner.S)) d.ShowDialog(owner);
        }

        DockEditor(Rectangle ownerBounds, float scale)
        {
            this.ownerBounds = ownerBounds;
            S = scale <= 0 ? 1f : scale;
            Text = "Edit daftar Dock";
            DoubleBuffered = true;
            KeyPreview = true;
            StartPosition = FormStartPosition.Manual;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = false; MaximizeBox = false; ShowInTaskbar = false;
            try { Icon li = Logo.AppIcon(); if (li != null) Icon = li; } catch { }
            animTimer.Tick += delegate { Invalidate(); Update(); };   // gambar di frame ini juga (WM_PAINT biasa bisa tertunda)
            List<PinSpec> pins = Settings.LoadPins();
            if (pins != null) foreach (PinSpec p in pins) rows.Add(MakeRow(p));
            Reslot(false);
            if (rows.Count > 0) focusRow = 0; else zone = 1;
        }

        Row MakeRow(PinSpec p)
        {
            Row r = new Row(); r.Spec = p;
            r.IsFolder = Folders.IsFolder(p.Launch);
            string n = p.Name;
            if (n == null)
            {
                try { n = r.IsFolder ? Folders.NameOf(p.Launch) : Names.For(p.Launch, IntPtr.Zero); } catch { }
            }
            r.Name = string.IsNullOrEmpty(n) ? "Aplikasi" : n;
            return r;
        }

        void Reslot(bool animate)
        {
            long now = Now();
            for (int i = 0; i < rows.Count; i++)
            {
                if (dragging && i == pressRow) continue;
                if (animate) rows[i].Y.Go(i * Pitch, 170, now); else rows[i].Y.Set(i * Pitch);
            }
        }

        void Save()
        {
            List<PinSpec> l = new List<PinSpec>();
            foreach (Row r in rows) l.Add(r.Spec);
            Settings.SavePins(l);
            Receiver.Send(7);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            MakeFonts();
            Rectangle wa = Screen.FromRectangle(ownerBounds).WorkingArea;
            ClientSize = new Size((int)(420 * S), Math.Min((int)(520 * S), wa.Height - 80));
            int x = ownerBounds.X + (ownerBounds.Width - Width) / 2, y = ownerBounds.Y + (ownerBounds.Height - Height) / 2;
            Location = new Point(Math.Max(wa.X, Math.Min(wa.Right - Width, x)), Math.Max(wa.Y, Math.Min(wa.Bottom - Height, y)));
            int dark = Theme.Dark ? 1 : 0;
            try { DwmSetWindowAttribute(Handle, 20, ref dark, 4); } catch { }
        }

        void MakeFonts()
        {
            titleF = new Font("Segoe UI Semibold", 18f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            bodyF = new Font("Segoe UI", 13.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            smallF = new Font("Segoe UI", 12.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            glyphF = new Font(Glyphs.Family, 14f * S, FontStyle.Regular, GraphicsUnit.Pixel);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                animTimer.Dispose();
                if (titleF != null) { titleF.Dispose(); bodyF.Dispose(); smallF.Dispose(); glyphF.Dispose(); }
            }
            base.Dispose(disposing);
        }

        // ---------- mode tambah app ----------

        void StartAdding()
        {
            adding = true; query = ""; sel = 0; scroll = 0; hoverRow = -1; pressRow = -1; dragging = false;
            RebuildFilter();
            if (AppIndex.Apps().Count == 0)
            {
                loadingApps = true;
                AppIndex.WarmUp(this, delegate { loadingApps = false; RebuildFilter(); Invalidate(); });
            }
            Invalidate();
        }

        void StopAdding()
        {
            adding = false; scroll = 0; hoverRow = -1;
            zone = rows.Count > 0 ? 0 : 1;
            if (focusRow >= rows.Count) focusRow = rows.Count - 1;
            if (focusRow < 0 && rows.Count > 0) focusRow = 0;
            Invalidate();
        }

        static string Fold(string t) { return string.IsNullOrEmpty(t) ? "" : t.ToLowerInvariant(); }

        void RebuildFilter()
        {
            filt.Clear();
            string[] words = Fold(query).Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (SearchItem it in AppIndex.Apps())
            {
                string hay = Fold(it.Name);
                bool ok = true;
                foreach (string w in words) if (hay.IndexOf(w, StringComparison.Ordinal) < 0) { ok = false; break; }
                if (ok) filt.Add(it);
            }
            filt.Sort(delegate (SearchItem a, SearchItem b) { return string.Compare(a.Name, b.Name, StringComparison.OrdinalIgnoreCase); });
            sel = 0; scroll = 0;
        }

        void AddItem(SearchItem it)
        {
            for (int i = 0; i < rows.Count; i++)
                if (string.Equals(rows[i].Spec.Launch, it.Launch, StringComparison.OrdinalIgnoreCase)) { focusRow = i; StopAdding(); EnsureVisible(); return; }
            PinSpec p = new PinSpec(); p.Launch = it.Launch;
            rows.Add(MakeRow(p));
            Reslot(false);
            Save();
            focusRow = rows.Count - 1;
            StopAdding();
            EnsureVisible();
        }

        void RemoveAt(int i)
        {
            if (i < 0 || i >= rows.Count) return;
            rows.RemoveAt(i);
            Reslot(true);
            Save();
            if (rows.Count == 0) { focusRow = -1; zone = 1; }
            else focusRow = Math.Min(i, rows.Count - 1);
            hoverRow = -1; hoverDel = false;
            ClampScroll();
            Invalidate();
        }

        void MoveRow(int i, int to)
        {
            if (i < 0 || i >= rows.Count || to < 0 || to >= rows.Count || i == to) return;
            Row r = rows[i]; rows.RemoveAt(i); rows.Insert(to, r);
            Reslot(true);
        }

        // ---------- tata letak ----------

        float ContentH() { return adding ? Math.Max(0, filt.Count * 44 * S - 4 * S) : Math.Max(0, rows.Count * Pitch - 4 * S); }
        float ViewTop() { return adding ? ListTop + 42 * S : ListTop; }

        void ClampScroll()
        {
            float max = Math.Max(0, ContentH() - (ListBottom - ViewTop()));
            scroll = Math.Max(0, Math.Min(max, scroll));
        }

        void EnsureVisible()
        {
            float vh = ListBottom - ViewTop();
            float top, h;
            if (adding) { if (sel < 0 || sel >= filt.Count) return; top = sel * 44 * S; h = 40 * S; }
            else { if (focusRow < 0 || focusRow >= rows.Count) return; top = focusRow * Pitch; h = RowH; }
            if (top < scroll) scroll = top;
            else if (top + h > scroll + vh) scroll = top + h - vh;
            ClampScroll();
            Invalidate();
        }

        RectangleF RowRect(float contentY)
        {
            return new RectangleF(Pad, ListTop - scroll + contentY, ClientSize.Width - Pad * 2, RowH);
        }

        RectangleF DelRect(RectangleF r)
        {
            float d = 28 * S;
            return new RectangleF(r.Right - 12 * S - d, r.Y + (r.Height - d) / 2, d, d);
        }

        int RowAt(Point p)
        {
            if (p.Y < ListTop || p.Y > ListBottom || p.X < Pad || p.X > ClientSize.Width - Pad) return -1;
            float yc = p.Y - ListTop + scroll;
            int i = (int)Math.Floor(yc / Pitch);
            if (i < 0 || i >= rows.Count) return -1;
            if (yc - i * Pitch > RowH) return -1;
            return i;
        }

        int ResultAt(Point p)
        {
            if (p.Y < ViewTop() || p.Y > ListBottom || p.X < Pad || p.X > ClientSize.Width - Pad) return -1;
            float yc = p.Y - ViewTop() + scroll;
            int i = (int)Math.Floor(yc / (44 * S));
            if (i < 0 || i >= filt.Count) return -1;
            if (yc - i * 44 * S > 40 * S) return -1;
            return i;
        }

        // ---------- gambar ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
            g.Clear(Back);
            animActive = false;
            long now = Now();
            ClampScroll();
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            using (SolidBrush text = new SolidBrush(Theme.Text))
            using (SolidBrush sub = new SolidBrush(Sub))
            {
                one.LineAlignment = StringAlignment.Center; one.Trimming = StringTrimming.EllipsisCharacter;
                float w = ClientSize.Width;
                g.DrawString(adding ? "Tambah app" : "Edit daftar Dock", titleF, text, new RectangleF(Pad, 14 * S, w - Pad * 2, 28 * S), one);
                g.DrawString(adding ? "Pilih app untuk ditaruh di akhir Dock." : "Seret untuk mengurutkan. Perubahan langsung terlihat di Dock.", smallF, sub,
                    new RectangleF(Pad, 44 * S, w - Pad * 2, 18 * S), one);

                g.SetClip(new RectangleF(0, ViewTop(), w, Math.Max(0f, ListBottom - ViewTop())));
                if (adding) DrawAdd(g, text, sub, one, now);
                else DrawList(g, text, sub, one, now);
                g.ResetClip();
                if (adding) DrawSearch(g, text, sub);

                DrawButtons(g, now);
            }
            if (animActive) { if (!animTimer.Enabled) animTimer.Start(); }
            else if (animTimer.Enabled) animTimer.Stop();
        }

        void DrawList(Graphics g, Brush text, Brush sub, StringFormat one, long now)
        {
            if (rows.Count == 0)
            {
                using (StringFormat c = new StringFormat())
                {
                    c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                    g.DrawString("Dock kosong. Tambah app untuk mulai.", bodyF, sub, new RectangleF(Pad, ListTop, ClientSize.Width - Pad * 2, ListBottom - ListTop), c);
                }
                return;
            }
            for (int i = 0; i < rows.Count; i++)
            {
                if (dragging && i == pressRow) continue;
                DrawRow(g, i, RowRect(rows[i].Y.Val(now)), false, text, one, now);
            }
            if (dragging && pressRow >= 0 && pressRow < rows.Count)
                DrawRow(g, pressRow, RowRect(dragY), true, text, one, now);
        }

        void DrawRow(Graphics g, int i, RectangleF r, bool lifted, Brush text, StringFormat one, long now)
        {
            if (r.Bottom < ViewTop() || r.Y > ListBottom) return;
            Row row = rows[i];
            float target = (hoverRow == i && !dragging) || lifted ? 1f : 0f;
            if (row.Hov.To != target) row.Hov.Go(target, 100, now);
            if (row.Hov.Active(now)) animActive = true;
            if (row.Y.Active(now)) animActive = true;
            float hv = row.Hov.Val(now);
            using (GraphicsPath p = RR(r, 10 * S))
            {
                if (lifted)
                    using (SolidBrush sh = new SolidBrush(Color.FromArgb(Theme.Dark ? 90 : 40, 0, 0, 0)))
                    using (GraphicsPath sp = RR(new RectangleF(r.X, r.Y + 3 * S, r.Width, r.Height), 10 * S)) g.FillPath(sh, sp);
                using (SolidBrush b = new SolidBrush(Lerp(Card, CardHover, hv))) g.FillPath(b, p);
                if (lifted) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
                else if (keyboardUsed && zone == 0 && focusRow == i) using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
            }
            float isz = 32 * S;
            RectangleF ir = new RectangleF(r.X + 12 * S, r.Y + (r.Height - isz) / 2, isz, isz);
            DrawIcon(g, row, ir);
            RectangleF nr = new RectangleF(ir.Right + 12 * S, r.Y, r.Right - ir.Right - 12 * S - 48 * S, r.Height);
            g.DrawString(row.Name, bodyF, text, nr, one);
            if (hv > 0.02f)
            {
                RectangleF d = DelRect(r);
                if (hoverDel && hoverRow == i)
                    using (GraphicsPath p = RR(d, 8 * S)) using (SolidBrush b = new SolidBrush(Theme.Pressed)) g.FillPath(b, p);
                using (StringFormat c = new StringFormat())
                using (SolidBrush gb = new SolidBrush(Color.FromArgb((int)(255 * hv), Theme.Text)))
                {
                    c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                    g.DrawString("\uE711", glyphF, gb, d, c);
                }
            }
        }

        void DrawIcon(Graphics g, Row row, RectangleF ir)
        {
            Bitmap bmp = null;
            try
            {
                if (row.IsFolder) bmp = Folders.Icon(Folders.NameOf(row.Spec.Launch), 64);
                else bmp = IconCache.Get(row.Spec.Launch, IntPtr.Zero, 32);
            }
            catch { }
            if (bmp != null) g.DrawImage(bmp, ir);
        }

        void DrawAdd(Graphics g, Brush text, Brush sub, StringFormat one, long now)
        {
            float vt = ViewTop(), w = ClientSize.Width;
            if (filt.Count == 0)
            {
                using (StringFormat c = new StringFormat())
                {
                    c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                    string msg = loadingApps ? "Memuat daftar app…" : query.Length > 0 ? "Tidak ada app untuk \"" + query + "\"" : "Tidak ada app";
                    g.DrawString(msg, bodyF, sub, new RectangleF(Pad, vt, w - Pad * 2, 60 * S), c);
                }
                return;
            }
            float pitch = 44 * S;
            int first = Math.Max(0, (int)(scroll / pitch)), last = Math.Min(filt.Count - 1, (int)((scroll + ListBottom - vt) / pitch) + 1);
            for (int i = first; i <= last; i++)
            {
                RectangleF r = new RectangleF(Pad, vt - scroll + i * pitch, w - Pad * 2, 40 * S);
                if (i == sel)
                    using (GraphicsPath p = RR(r, 8 * S)) using (SolidBrush b = new SolidBrush(Color.FromArgb(Theme.Dark ? 70 : 48, Theme.Accent))) g.FillPath(b, p);
                float isz = 26 * S;
                RectangleF ir = new RectangleF(r.X + 10 * S, r.Y + (r.Height - isz) / 2, isz, isz);
                Bitmap bmp = null;
                try { bmp = IconCache.Get(filt[i].Launch, IntPtr.Zero, 32); } catch { }
                if (bmp != null) g.DrawImage(bmp, ir);
                g.DrawString(filt[i].Name, bodyF, text, new RectangleF(ir.Right + 12 * S, r.Y, r.Right - ir.Right - 20 * S, r.Height), one);
            }
        }

        void DrawSearch(Graphics g, Brush text, Brush sub)
        {
            RectangleF b = new RectangleF(Pad, ListTop, ClientSize.Width - Pad * 2, 34 * S);
            using (GraphicsPath p = RR(b, 8 * S)) using (SolidBrush fb = new SolidBrush(Card)) g.FillPath(fb, p);
            using (GraphicsPath p = RR(b, 8 * S)) using (Pen bp = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(bp, p);
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            {
                one.LineAlignment = StringAlignment.Center;
                g.DrawString("\uE721", glyphF, sub, new RectangleF(b.X + 10 * S, b.Y, 22 * S, b.Height), one);
            }
            RectangleF tr = new RectangleF(b.X + 36 * S, b.Y, b.Width - 46 * S, b.Height);
            using (StringFormat f = new StringFormat(StringFormat.GenericTypographic))
            {
                f.FormatFlags |= StringFormatFlags.NoWrap | StringFormatFlags.MeasureTrailingSpaces;
                f.LineAlignment = StringAlignment.Center;
                float tw = query.Length == 0 ? 0 : g.MeasureString(query, bodyF, 10000, f).Width;
                float off = Math.Max(0f, tw - tr.Width + 2 * S);
                GraphicsState st = g.Save();
                g.SetClip(tr, CombineMode.Intersect);
                if (query.Length == 0) g.DrawString("Cari app", bodyF, sub, tr, f);
                else g.DrawString(query, bodyF, text, new RectangleF(tr.X - off, tr.Y, tr.Width + off + 40 * S, tr.Height), f);
                float cx = tr.X + tw - off + 1 * S;
                using (Pen cp = new Pen(Theme.Text, Math.Max(1f, S))) g.DrawLine(cp, cx, b.Y + 8 * S, cx, b.Bottom - 8 * S);
                g.Restore(st);
            }
        }

        void DrawButtons(Graphics g, long now)
        {
            float h = 36 * S, y = ClientSize.Height - 16 * S - h, w = ClientSize.Width;
            btnR = new RectangleF(w - Pad - 96 * S, y, 96 * S, h);
            btnL = adding ? RectangleF.Empty : new RectangleF(Pad, y, 130 * S, h);
            if (!adding) DrawBtn(g, btnL, "Tambah app…", false, 1);
            DrawBtn(g, btnR, adding ? "Kembali" : "Selesai", !adding, 2);
        }

        void DrawBtn(Graphics g, RectangleF r, string label, bool primary, int id)
        {
            Color fill;
            if (primary) fill = pressBtn == id ? ControlPaint.Dark(Theme.Accent, 0.1f) : hoverBtn == id ? ControlPaint.Light(Theme.Accent, 0.1f) : Theme.Accent;
            else fill = pressBtn == id ? ButtonPressed : hoverBtn == id ? ButtonHover : ButtonFill;
            using (GraphicsPath p = RR(r, 8 * S)) using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
            if (keyboardUsed && zone == id)
                using (GraphicsPath p = RR(r, 8 * S)) using (Pen ring = new Pen(primary ? Color.White : Theme.Accent, Math.Max(1.5f, 2 * S))) g.DrawPath(ring, p);
            using (StringFormat f = new StringFormat())
            using (SolidBrush tb = new SolidBrush(primary ? Color.White : Theme.Text))
            {
                f.Alignment = StringAlignment.Center; f.LineAlignment = StringAlignment.Center;
                g.DrawString(label, smallF, tb, r, f);
            }
        }

        // ---------- mouse ----------

        int BtnAt(Point p)
        {
            if (!btnL.IsEmpty && btnL.Contains(p)) return 1;
            if (btnR.Contains(p)) return 2;
            return 0;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            keyboardUsed = false;
            int b = BtnAt(e.Location);
            if (b != 0) { pressBtn = b; Invalidate(); return; }
            if (adding)
            {
                int ri = ResultAt(e.Location);
                if (ri >= 0) { sel = ri; AddItem(filt[ri]); }
                return;
            }
            int i = RowAt(e.Location);
            if (i < 0) return;
            zone = 0; focusRow = i;
            if (DelRect(RowRect(rows[i].Y.Val(Now()))).Contains(e.Location)) { RemoveAt(i); return; }
            pressRow = i; pressPt = e.Location; dragging = false;
            Invalidate();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (adding)
            {
                int ri = ResultAt(e.Location);
                if (ri >= 0 && ri != sel) { sel = ri; Invalidate(); }
                int bb = BtnAt(e.Location);
                if (bb != hoverBtn) { hoverBtn = bb; Invalidate(); }
                Cursor = ri >= 0 || bb != 0 ? Cursors.Hand : Cursors.Default;
                return;
            }
            if (pressRow >= 0 && e.Button == MouseButtons.Left)
            {
                if (!dragging && Math.Abs(e.Y - pressPt.Y) > 5 * S)
                {
                    dragging = true; dragStart = pressRow;
                    dragOff = e.Y - RowRect(rows[pressRow].Y.Val(Now())).Y;
                }
                if (dragging)
                {
                    if (e.Y < ListTop + 20 * S) scroll -= 10 * S; else if (e.Y > ListBottom - 20 * S) scroll += 10 * S;
                    ClampScroll();
                    dragY = Math.Max(0, Math.Min((rows.Count - 1) * Pitch, e.Y - dragOff - ListTop + scroll));
                    int to = Math.Max(0, Math.Min(rows.Count - 1, (int)Math.Round(dragY / Pitch)));
                    if (to != pressRow) { MoveRow(pressRow, to); pressRow = to; focusRow = to; }
                    Cursor = Cursors.SizeNS;
                    Invalidate();
                    return;
                }
            }
            int i = RowAt(e.Location), bt = BtnAt(e.Location);
            bool del = i >= 0 && DelRect(RowRect(rows[i].Y.Val(Now()))).Contains(e.Location);
            Cursor = del || bt != 0 ? Cursors.Hand : Cursors.Default;
            if (i != hoverRow || del != hoverDel || bt != hoverBtn) { hoverRow = i; hoverDel = del; hoverBtn = bt; Invalidate(); }
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            if (!dragging && (hoverRow != -1 || hoverBtn != 0)) { hoverRow = -1; hoverDel = false; hoverBtn = 0; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            float before = scroll;
            scroll -= e.Delta / 120f * 48 * S;
            ClampScroll();
            if (scroll != before) Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (e.Button != MouseButtons.Left) return;
            int pb = pressBtn; pressBtn = 0;
            if (pb != 0)
            {
                if (BtnAt(e.Location) == pb) ActivateBtn(pb);
                Invalidate();
                return;
            }
            if (dragging)
            {
                dragging = false;
                Row r = rows[pressRow];
                r.Y.Set(dragY);
                r.Y.Go(pressRow * Pitch, 150, Now());
                if (pressRow != dragStart) Save();
                pressRow = -1;
                Invalidate();
                return;
            }
            pressRow = -1;
        }

        void ActivateBtn(int b)
        {
            if (b == 1 && !adding) StartAdding();
            else if (b == 2) { if (adding) StopAdding(); else Close(); }
        }

        // ---------- keyboard ----------

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            keyboardUsed = true;
            if (keyData == Keys.Escape)
            {
                if (adding) StopAdding(); else Close();
                return true;
            }
            if (adding)
            {
                if (keyData == Keys.Down) { if (sel < filt.Count - 1) { sel++; EnsureVisible(); } return true; }
                if (keyData == Keys.Up) { if (sel > 0) { sel--; EnsureVisible(); } return true; }
                if (keyData == Keys.PageDown) { sel = Math.Min(filt.Count - 1, sel + 8); EnsureVisible(); return true; }
                if (keyData == Keys.PageUp) { sel = Math.Max(0, sel - 8); EnsureVisible(); return true; }
                if (keyData == Keys.Enter) { if (sel >= 0 && sel < filt.Count) AddItem(filt[sel]); return true; }
                if (keyData == Keys.Back) { if (query.Length > 0) { query = query.Substring(0, query.Length - 1); RebuildFilter(); Invalidate(); } return true; }
                if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab)) return true;
                return base.ProcessCmdKey(ref msg, keyData);
            }
            if (keyData == Keys.Tab || keyData == (Keys.Shift | Keys.Tab))
            {
                int dir = keyData == Keys.Tab ? 1 : -1;
                int z = zone;
                for (int k = 0; k < 3; k++)
                {
                    z = (z + dir + 3) % 3;
                    if (z != 0 || rows.Count > 0) break;
                }
                zone = z;
                if (zone == 0 && focusRow < 0 && rows.Count > 0) focusRow = 0;
                if (zone == 0) EnsureVisible();
                Invalidate();
                return true;
            }
            if (zone == 0)
            {
                if (keyData == Keys.Down) { if (focusRow < rows.Count - 1) { focusRow++; EnsureVisible(); } return true; }
                if (keyData == Keys.Up) { if (focusRow > 0) { focusRow--; EnsureVisible(); } return true; }
                if (keyData == (Keys.Alt | Keys.Down)) { MoveFocused(1); return true; }
                if (keyData == (Keys.Alt | Keys.Up)) { MoveFocused(-1); return true; }
                if (keyData == Keys.Delete) { RemoveAt(focusRow); return true; }
            }
            else
            {
                if (keyData == Keys.Left || keyData == Keys.Right) { zone = zone == 1 ? 2 : 1; Invalidate(); return true; }
                if (keyData == Keys.Enter || keyData == Keys.Space) { ActivateBtn(zone); return true; }
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void MoveFocused(int d)
        {
            int to = focusRow + d;
            if (focusRow < 0 || to < 0 || to >= rows.Count) return;
            MoveRow(focusRow, to);
            focusRow = to;
            Save();
            EnsureVisible();
        }

        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!adding || e.Handled || char.IsControl(e.KeyChar)) return;
            if (query.Length < 40) { query += e.KeyChar; RebuildFilter(); Invalidate(); }
            e.Handled = true;
        }

        static GraphicsPath RR(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
