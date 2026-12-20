using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Wiios
{
    // Menu wiios yang digambar sendiri, gaya shadcn: sudut membulat, border tipis, bayangan lembut,
    // sorotan item halus, pintasan di kanan dengan warna redup, submenu, centang, dan animasi masuk 120 ms.
    // Isinya diambil dari ContextMenu/MenuItem biasa, jadi kode menu di tempat lain tidak perlu berubah;
    // memilih item memanggil MenuItem.PerformClick().
    internal sealed class PopMenu : AlphaWindow
    {
        sealed class Row { public MenuItem Item; public string Text, Hint; public bool Sep, Enabled, Checked, Kids; public RectangleF R; }   // Enabled/Checked/Kids disalin saat dibuat: ContextMenu asli dibuang saat menu menutup, tapi animasi tutup masih menggambar

        readonly List<Row> rows = new List<Row>();
        readonly PopMenu parent;
        PopMenu child;
        int sel = -1, childOf = -1;
        Point anchor;
        bool upward;
        float shadow, pad, itemH, W, radius;
        Font font, hintF, glyphF;
        readonly VTimer anim = new VTimer();   // animasi buka/tutup, selaras layar; hanya hidup selama bergerak
        readonly Timer hoverOpen = new Timer();
        readonly Stopwatch clock = new Stopwatch();
        Action onClosed;
        bool closed;
        float vis, visFrom;                    // 0 = tak tampak, 1 = penuh (alfa + skala)
        const float OpenMs = 140f, CloseMs = 90f;
        // Format teks dipakai bersama tiap frame (tidak dibuat ulang); hanya dari thread UI.
        static readonly StringFormat OneFmt = MakeFmt(false), RightFmt = MakeFmt(true);
        static StringFormat MakeFmt(bool far)
        {
            StringFormat f = new StringFormat(StringFormatFlags.NoWrap);
            f.LineAlignment = StringAlignment.Center;
            if (far) f.Alignment = StringAlignment.Far; else f.Trimming = StringTrimming.EllipsisCharacter;
            return f;
        }
        IntPtr restoreTo;

        protected override bool NoActivate { get { return false; } }

        public PopMenu(Menu.MenuItemCollection items, PopMenu parent)
        {
            this.parent = parent;
            foreach (MenuItem mi in items)
            {
                if (!mi.Visible) continue;
                Row r = new Row();
                if (mi.Text == "-") r.Sep = true;
                else
                {
                    r.Item = mi;
                    r.Enabled = mi.Enabled; r.Checked = mi.Checked; r.Kids = mi.MenuItems.Count > 0;
                    string t = mi.Text;
                    int tab = t.IndexOf('\t');
                    if (tab >= 0) { r.Hint = t.Substring(tab + 1); t = t.Substring(0, tab); }
                    r.Text = t.Replace("&&", "\u0001").Replace("&", "").Replace("\u0001", "&");
                }
                rows.Add(r);
            }
            anim.Tick += delegate { AnimStep(); };
            // Animasi gagal berulang (apa pun penyebabnya): jangan biarkan menu menempel di layar. Selesaikan seketika.
            anim.Failed += delegate
            {
                if (IsDisposed) return;
                if (closed) { Hide(); BeginInvoke(new MethodInvoker(Dispose)); }
                else { vis = 1f; try { Redraw(); } catch (Exception) { } }
            };
            hoverOpen.Interval = 220;
            hoverOpen.Tick += delegate { hoverOpen.Stop(); if (sel >= 0 && HasKids(sel)) OpenChild(sel, false); };
            MouseMove += OnMove;
            MouseUp += OnUp;
            MouseLeave += delegate { if (child == null && sel >= 0) { sel = -1; Redraw(); } };
            Deactivate += delegate { BeginInvoke(new MethodInvoker(CheckFocus)); };
        }

        // Buka di titik layar `at` (pojok kiri atas menu; kalau tidak muat ke bawah, menu dibuka ke atas).
        public void Open(Point at, Action closedCallback) { Open(at, closedCallback, null); }

        public void Open(Point at, Action closedCallback, string tag)
        {
            onClosed = closedCallback;
            anchor = at;
            if (parent == null) restoreTo = Native.GetForegroundWindow();
            if (!IsHandleCreated) CreateHandle();
            clock.Restart();
            vis = visFrom = 0f;
            Alpha = 0;
            anim.Start();
            Relayout();
            Show();
            ForceForeground();
            // Klik di mana pun di luar rantai menu (termasuk di menu bar/Dock yang tidak mengambil fokus) = tutup.
            if (parent == null)
            {
                openRoots.Add(this);
                OutsideClick.Add(this, tag, InsideChainAt, delegate { CloseAll(false); });
            }
        }

        static readonly List<PopMenu> openRoots = new List<PopMenu>();

        // Apakah titik layar ini ada di salah satu menu wiios yang sedang terbuka (dipakai panel pemilik menu).
        public static bool AnyContains(Point c)
        {
            foreach (PopMenu m in openRoots) if (m.InsideChainAt(c)) return true;
            return false;
        }

        bool InsideChainAt(Point c)
        {
            for (PopMenu m = this; m != null; m = m.child)
                if (m.Visible && m.WinRect.Contains(c)) return true;
            return false;
        }

        bool HasKids(int i) { return rows[i].Item != null && rows[i].Kids; }

        public override void Relayout()
        {
            UpdateDpi();
            shadow = 10 * S; pad = 4 * S; itemH = 32 * S; radius = 8 * S;
            if (font == null)
            {
                font = new Font("Segoe UI", 13.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                hintF = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                glyphF = new Font(Glyphs.Family, 11f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            float maxText = 0, maxHint = 0, h = pad * 2;
            using (Bitmap b = new Bitmap(1, 1))
            using (Graphics g = Graphics.FromImage(b))
                foreach (Row r in rows)
                {
                    if (r.Sep) { h += 9 * S; continue; }
                    maxText = Math.Max(maxText, g.MeasureString(r.Text, font).Width);
                    if (r.Hint != null) maxHint = Math.Max(maxHint, g.MeasureString(r.Hint, hintF).Width);
                    h += itemH;
                }
            W = Math.Max(220 * S, 32 * S + maxText + (maxHint > 0 ? maxHint + 28 * S : 0) + 36 * S);
            int w = (int)Math.Ceiling(W + shadow * 2), hh = (int)Math.Ceiling(h + shadow * 2);
            Rectangle scr = Screen.FromPoint(anchor).WorkingArea;
            int x = anchor.X - (int)shadow, y = anchor.Y - (int)shadow;
            upward = y + hh > scr.Bottom;
            if (upward) y = anchor.Y - hh + (int)shadow;
            if (x + w > scr.Right) x = parent != null ? parent.WinRect.X - w + (int)(shadow * 2) + (int)(4 * S) : scr.Right - w;
            x = Math.Max(scr.Left, x); y = Math.Max(scr.Top, y);
            WinRect = new Rectangle(x, y, w, hh);
            Redraw();
        }

        // ---------- gambar ----------

        protected override void Render(Graphics g)
        {
            float e = anim.Enabled || closed ? vis : 1f;
            Alpha = (byte)(255 * Math.Max(0f, Math.Min(1f, e)));
            float sc = 0.96f + 0.04f * e;   // sedikit membesar dari titik buka
            if (sc < 0.9995f)
            {
                float ox = shadow, oy = upward ? WinRect.Height - shadow : shadow;
                g.TranslateTransform(ox, oy); g.ScaleTransform(sc, sc); g.TranslateTransform(-ox, -oy);
            }

            bool dark = Theme.Dark;
            Color bg = dark ? Color.FromArgb(255, 24, 24, 27) : Color.FromArgb(255, 255, 255, 255);       // zinc-900 / putih
            Color border = dark ? Color.FromArgb(255, 39, 39, 42) : Color.FromArgb(255, 228, 228, 231);   // zinc-800 / zinc-200
            Color hover = dark ? Color.FromArgb(255, 39, 39, 42) : Color.FromArgb(255, 244, 244, 245);    // zinc-800 / zinc-100
            Color text = dark ? Color.FromArgb(255, 250, 250, 250) : Color.FromArgb(255, 9, 9, 11);       // zinc-50 / zinc-950
            Color muted = dark ? Color.FromArgb(255, 161, 161, 170) : Color.FromArgb(255, 113, 113, 122); // zinc-400 / zinc-500
            Color disabled = dark ? Color.FromArgb(255, 113, 113, 122) : Color.FromArgb(255, 161, 161, 170);

            RectangleF box = new RectangleF(shadow, shadow, W, WinRect.Height - shadow * 2);
            // bayangan lembut: beberapa lapis transparan
            for (int i = 6; i >= 1; i--)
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

            StringFormat one = OneFmt, right = RightFmt;
            {
                float y = box.Y + pad;
                for (int i = 0; i < rows.Count; i++)
                {
                    Row r = rows[i];
                    if (r.Sep)
                    {
                        using (Pen sp = new Pen(border, Math.Max(1f, S))) g.DrawLine(sp, box.X, y + 4.5f * S, box.Right, y + 4.5f * S);
                        y += 9 * S;
                        continue;
                    }
                    r.R = new RectangleF(box.X + pad, y, W - pad * 2, itemH);
                    bool enabled = r.Enabled;
                    if ((i == sel || i == childOf) && enabled)
                        using (GraphicsPath hp = RoundRect(r.R, 4 * S)) using (SolidBrush hb = new SolidBrush(hover)) g.FillPath(hb, hp);
                    using (SolidBrush tb = new SolidBrush(enabled ? text : disabled))
                    {
                        if (r.Checked) g.DrawString("", glyphF, tb, new RectangleF(r.R.X + 8 * S, y, 16 * S, itemH), one);
                        g.DrawString(r.Text, font, tb, new RectangleF(r.R.X + 30 * S, y, r.R.Width - 40 * S, itemH), one);
                    }
                    if (r.Hint != null)
                        using (SolidBrush mb = new SolidBrush(muted)) g.DrawString(r.Hint, hintF, mb, new RectangleF(r.R.X, y, r.R.Width - 10 * S, itemH), right);
                    if (HasKids(i))
                        using (SolidBrush mb = new SolidBrush(muted)) g.DrawString("", glyphF, mb, new RectangleF(r.R.X, y, r.R.Width - 8 * S, itemH), right);
                    y += itemH;
                }
            }
        }

        // ---------- interaksi ----------

        int RowAt(Point p)
        {
            for (int i = 0; i < rows.Count; i++) if (!rows[i].Sep && rows[i].R.Contains(p)) return i;
            return -1;
        }

        // Buka: 140 ms OutCubic (alfa + skala 0,96 -> 1). Tutup: 90 ms InQuad dari posisi saat ini, lalu jendela dibuang.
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

        void OnMove(object sender, MouseEventArgs e)
        {
            if (closed) return;
            int i = RowAt(e.Location);
            if (i == sel) return;
            sel = i;
            hoverOpen.Stop();
            if (i >= 0 && HasKids(i)) hoverOpen.Start();
            else if (child != null && i >= 0) CloseChild();
            Redraw();
        }

        void OnUp(object sender, MouseEventArgs e)
        {
            if (closed) return;
            int i = RowAt(e.Location);
            if (i < 0) return;
            Choose(i, false);
        }

        void Choose(int i, bool fromKeyboard)
        {
            Row r = rows[i];
            if (r.Item == null || !r.Enabled) return;
            if (HasKids(i)) { OpenChild(i, fromKeyboard); return; }
            MenuItem mi = r.Item;
            Root().CloseAll(false);
            mi.PerformClick();
        }

        void OpenChild(int i, bool selectFirst)
        {
            if (childOf == i && child != null) return;
            CloseChild();
            childOf = i;
            child = new PopMenu(rows[i].Item.MenuItems, this);
            Point at = new Point(WinRect.X + (int)(rows[i].R.Right + shadow - 2 * S), WinRect.Y + (int)(rows[i].R.Y - pad));
            child.Open(at, null);
            if (selectFirst) child.SelectNext(1);
            Redraw();
        }

        void CloseChild()
        {
            if (child != null) { child.CloseAll(true); child = null; }
            childOf = -1;
        }

        PopMenu Root() { PopMenu m = this; while (m.parent != null) m = m.parent; return m; }

        bool InChain(IntPtr h)
        {
            for (PopMenu m = this; m != null; m = m.child) if (m.IsHandleCreated && m.Handle == h) return true;
            return false;
        }

        // Tutup kalau fokus pindah ke luar rantai menu ini (klik di tempat lain).
        void CheckFocus()
        {
            if (closed) return;
            // Abaikan deaktivasi selama animasi buka: perpindahan fokus saat menu baru muncul bisa memicunya.
            if (clock.ElapsedMilliseconds < 250 && parent == null) return;
            PopMenu root = Root();
            if (!root.InChain(Native.GetForegroundWindow())) root.CloseAll(true);
        }

        void CloseAll(bool restoreFocus)
        {
            if (closed) return;
            closed = true;
            if (parent == null) { OutsideClick.Remove(this); openRoots.Remove(this); }
            if (child != null) { child.CloseAll(false); child = null; }
            hoverOpen.Stop();
            sel = -1;
            if (parent == null && restoreFocus && restoreTo != IntPtr.Zero && Native.IsWindow(restoreTo))
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == IntPtr.Zero || fg == Handle) Native.SetForegroundWindow(restoreTo);
            }
            if (parent != null) { parent.child = null; parent.childOf = -1; parent.Redraw(); }
            Action cb = onClosed; onClosed = null;
            if (cb != null) cb();
            // Memudar keluar 90 ms (tanpa menerima input), baru disembunyikan dan dibuang (lihat AnimStep).
            if (!IsHandleCreated || !Visible) { anim.Stop(); Hide(); if (IsHandleCreated) BeginInvoke(new MethodInvoker(Dispose)); else Dispose(); return; }
            visFrom = anim.Enabled ? vis : 1f;
            vis = visFrom;
            clock.Restart();
            anim.Start();
        }

        void SelectNext(int dir)
        {
            if (rows.Count == 0) return;
            int i = sel;
            for (int n = 0; n < rows.Count; n++)
            {
                i = (i + dir + rows.Count) % rows.Count;
                if (!rows[i].Sep && rows[i].Enabled) { sel = i; Redraw(); return; }
            }
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (closed) return true;
            switch (keyData)
            {
                case Keys.Down: SelectNext(1); return true;
                case Keys.Up: SelectNext(-1); return true;
                case Keys.Enter: case Keys.Space: if (sel >= 0) Choose(sel, true); return true;
                case Keys.Right: if (sel >= 0 && HasKids(sel)) OpenChild(sel, true); return true;
                case Keys.Left: if (parent != null) { PopMenu p = parent; CloseAll(false); p.ForceForegroundPublic(); } return true;
                case Keys.Escape: if (parent != null) { PopMenu p = parent; CloseAll(false); p.ForceForegroundPublic(); } else CloseAll(true); return true;
            }
            // ketik huruf: lompat ke item yang diawali huruf itu
            char c = (char)Native.MapVirtualKeyChar((uint)(keyData & Keys.KeyCode));
            if (char.IsLetterOrDigit(c))
                for (int n = 1; n <= rows.Count; n++)
                {
                    int i = (Math.Max(sel, -1) + n) % rows.Count;
                    if (!rows[i].Sep && rows[i].Text.StartsWith(c.ToString(), StringComparison.OrdinalIgnoreCase)) { sel = i; Redraw(); return true; }
                }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        public void ForceForegroundPublic() { ForceForeground(); }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anim.Dispose(); hoverOpen.Dispose();
                OutsideClick.Remove(this);
                if (font != null) { font.Dispose(); hintF.Dispose(); glyphF.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
