using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Windows.Forms;

namespace Wiios
{
    // Jendela isi folder ala HP: muncul membesar dari ikon di Dock (pegas ringan), menciut kembali saat ditutup.
    // Isi digambar sekali ke bitmap, lalu tiap frame animasi hanya bitmap itu yang diskalakan.
    internal sealed class FolderPopover : AlphaWindow
    {
        string folder;
        List<string> items = new List<string>();
        Point anchor;                  // titik tengah ikon folder di layar (asal animasi)
        int sel = -1, hoverIdx = -1, scrollRow;
        bool renaming, renameFresh;   // renameFresh: nama lama "terpilih", ketikan pertama menggantinya
        float fontS;
        string renameText = "";
        float cellW, cellH, iconSz, pad, titleH, radius;
        int cols = 4, visRows;
        Font titleF, labelF;
        Bitmap content;                // isi popover pada skala penuh
        bool contentDirty = true;
        readonly VTimer anim = new VTimer();   // buka/tutup, selaras layar; hanya hidup selama bergerak
        readonly Timer disposeTimer = new Timer();
        readonly Stopwatch clock = new Stopwatch();
        bool closing;
        // Buka: pegas ringan ~0,24 dtk, skala 0,6 -> 1 dari titik ikon. Tutup: 150 ms InQuad kembali ke ikon.
        readonly SpringValue openK = new SpringValue();
        float vis = 1f, closeFrom;
        const float CloseMs = 150f;
        Action afterClose;

        protected override bool NoActivate { get { return false; } }

        public FolderPopover()
        {
            AllowDrop = true;
            openK.Spec = new SpringSpec(0.26f, 0.82f);
            anim.Tick += delegate { AnimStep(); };
            disposeTimer.Interval = 30000;
            disposeTimer.Tick += delegate { disposeTimer.Stop(); if (!Visible) Dispose(); };
            Deactivate += delegate { if (!closing && Visible && !MenuOpen) Close2(null); };
            MouseMove += delegate (object s, MouseEventArgs e)
            {
                int i = CellAt(e.Location);
                if (i != hoverIdx) { hoverIdx = i; contentDirty = true; Redraw(); }
            };
            MouseLeave += delegate { if (hoverIdx != -1) { hoverIdx = -1; contentDirty = true; Redraw(); } };
            MouseUp += OnUp;
            MouseWheel += delegate (object s, MouseEventArgs e)
            {
                int maxRow = Math.Max(0, RowsTotal() - visRows);
                int r = Math.Max(0, Math.Min(maxRow, scrollRow - Math.Sign(e.Delta)));
                if (r != scrollRow) { scrollRow = r; contentDirty = true; Redraw(); }
            };
            KeyPress += OnChar;
            DragEnter += delegate (object s, DragEventArgs e) { e.Effect = e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None; };
            DragDrop += delegate (object s, DragEventArgs e)
            {
                string[] files = e.Data.GetData(DataFormats.FileDrop) as string[];
                if (files == null) return;
                foreach (string f in files) Folders.Add(folder, f, null);
                Reload();
                Program.DockChanged();
            };
        }

        public string FolderName { get { return folder; } }

        public void Open(string name, Point iconCenter, bool startRename)
        {
            disposeTimer.Stop();
            folder = name;
            anchor = iconCenter;
            sel = -1; hoverIdx = -1; scrollRow = 0;
            renaming = startRename;
            renameFresh = startRename;
            renameText = name;
            bool reopen = closing && Visible;   // dibuka lagi saat masih menciut: lanjut dari ukuran sekarang
            closing = false;
            if (!IsHandleCreated) CreateHandle();
            if (reopen) openK.Snap(vis); else { openK.Snap(0f); vis = 0f; Alpha = 0; }
            openK.Target = 1f;
            Reload();          // muat ikon dulu (sinkron), baru jam animasi dimulai supaya frame pertama tidak meloncat
            if (contentDirty || content == null) RenderContent();
            clock.Restart();
            anim.Start();
            Show();
            ForceForeground();
            // Klik di mana pun di luar folder = tutup (juga klik di Dock atau di aplikasi lain).
            // Selama menu klik-kanan milik folder terbuka, menu itu yang ditutup lebih dulu.
            OutsideClick.Add(this, "folder:" + name, delegate (Point p) { return WinRect.Contains(p) || (MenuOpen && PopMenu.AnyContains(p)); }, delegate { Close2(null); });
            GrabEscapeIfUnfocused();
        }

        public void CloseNow() { Close2(null); }

        public bool IsOpenFor(string name) { return Visible && !closing && folder == name; }

        protected override void OnEscape()
        {
            if (renaming) { renaming = false; renameFresh = false; contentDirty = true; Redraw(); return; }
            Close2(null);
        }

        void Reload()
        {
            items = Folders.Items(folder);
            if (sel >= items.Count) sel = items.Count - 1;
            if (hoverIdx >= items.Count) hoverIdx = -1;
            int vr = Math.Max(1, Math.Min(3, RowsTotal()));
            scrollRow = Math.Max(0, Math.Min(scrollRow, RowsTotal() - vr));
            Relayout();
        }

        public override void Relayout()
        {
            UpdateDpi();
            cellW = 84 * S; cellH = 92 * S; iconSz = 52 * S; pad = 20 * S; titleH = 40 * S; radius = 22 * S;
            if (titleF == null || fontS != S)
            {
                if (titleF != null) { titleF.Dispose(); labelF.Dispose(); }
                fontS = S;
                titleF = new Font("Segoe UI Semibold", 17f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                labelF = new Font("Segoe UI", 11.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            visRows = Math.Max(1, Math.Min(3, RowsTotal()));
            int w = (int)Math.Ceiling(pad * 2 + cols * cellW);
            int h = (int)Math.Ceiling(pad + titleH + visRows * cellH + pad * 0.6f);
            Rectangle scr = Screen.FromPoint(anchor).Bounds;   // monitor Dock yang diklik
            int x = Math.Max(scr.Left + 8, Math.Min(scr.Right - w - 8, anchor.X - w / 2));
            int y = anchor.Y - h - (int)(14 * S);
            if (y < scr.Top + 40) y = scr.Top + 40;
            WinRect = new Rectangle(x, y, w, h);
            contentDirty = true;
            Redraw();
        }

        int RowsTotal() { return Math.Max(1, (items.Count + cols - 1) / cols); }

        // ---------- gambar ----------

        void RenderContent()
        {
            int w = WinRect.Width, h = WinRect.Height;
            if (content == null || content.Width != w || content.Height != h)
            {
                if (content != null) content.Dispose();
                content = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            }
            using (Graphics g = Graphics.FromImage(content))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;

                Color bg = Theme.Dark ? Color.FromArgb(255, 40, 40, 44) : Color.FromArgb(255, 246, 246, 248);
                Color border = Theme.Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);
                RectangleF all = new RectangleF(0.5f, 0.5f, w - 1, h - 1);
                using (GraphicsPath p = RoundRect(all, radius))
                {
                    using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                    using (Pen pen = new Pen(border, Math.Max(1f, S))) g.DrawPath(pen, p);
                }

                using (StringFormat c = new StringFormat(StringFormatFlags.NoWrap))
                using (SolidBrush text = new SolidBrush(Theme.Text))
                {
                    c.Alignment = StringAlignment.Center; c.LineAlignment = StringAlignment.Center;
                    c.Trimming = StringTrimming.EllipsisCharacter;
                    RectangleF tr = new RectangleF(pad, pad * 0.5f, w - pad * 2, titleH);
                    if (renaming)
                    {
                        using (GraphicsPath p = RoundRect(new RectangleF(tr.X + w * 0.2f, tr.Y + 4 * S, tr.Width - w * 0.4f, tr.Height - 8 * S), 8 * S))
                        using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S)))
                            g.DrawPath(ring, p);
                        if (renameFresh)
                        {   // nama lama tampil terpilih: ketikan pertama menggantinya (seperti macOS)
                            SizeF ts = g.MeasureString(renameText, titleF);
                            using (SolidBrush sb = new SolidBrush(Color.FromArgb(90, Theme.Accent)))
                                g.FillRectangle(sb, tr.X + (tr.Width - ts.Width) / 2, tr.Y + (tr.Height - ts.Height) / 2, ts.Width, ts.Height);
                            g.DrawString(renameText, titleF, text, tr, c);
                        }
                        else g.DrawString(renameText + "|", titleF, text, tr, c);
                    }
                    else g.DrawString(folder, titleF, text, tr, c);

                    if (items.Count == 0)
                    {
                        using (SolidBrush sub = new SolidBrush(Theme.Dark ? Color.FromArgb(170, 255, 255, 255) : Color.FromArgb(150, 0, 0, 0)))
                            g.DrawString("Seret app ke sini, atau klik kanan ikon di Dock lalu \"Pindahkan ke folder\".",
                                labelF, sub, new RectangleF(pad, pad + titleH, w - pad * 2, cellH), c);
                    }

                    int first = scrollRow * cols;
                    for (int i = first; i < Math.Min(items.Count, first + visRows * cols); i++)
                    {
                        RectangleF cr = CellRect(i);
                        if (i == hoverIdx || i == sel)
                            using (GraphicsPath p = RoundRect(new RectangleF(cr.X + 4 * S, cr.Y + 2 * S, cr.Width - 8 * S, cr.Height - 4 * S), 12 * S))
                            using (SolidBrush hb = new SolidBrush(i == sel ? Theme.Pressed : Theme.Hover))
                                g.FillPath(hb, p);
                        if (i == sel)
                            using (GraphicsPath p = RoundRect(new RectangleF(cr.X + 4 * S, cr.Y + 2 * S, cr.Width - 8 * S, cr.Height - 4 * S), 12 * S))
                            using (Pen ring = new Pen(Theme.Accent, Math.Max(1.5f, 2 * S)))
                                g.DrawPath(ring, p);
                        Bitmap ic = IconCache.Get(items[i], IntPtr.Zero, 64);
                        if (ic != null) g.DrawImage(ic, new RectangleF(cr.X + (cr.Width - iconSz) / 2, cr.Y + 8 * S, iconSz, iconSz));
                        g.DrawString(Folders.DisplayName(items[i]), labelF, text,
                            new RectangleF(cr.X + 2 * S, cr.Y + 8 * S + iconSz + 2 * S, cr.Width - 4 * S, 20 * S), c);
                    }
                    if (RowsTotal() > visRows)
                    {   // penanda masih ada baris lain (scroll)
                        string more = scrollRow + visRows < RowsTotal() ? "⌄" : "⌃";
                        using (SolidBrush sub = new SolidBrush(Theme.Dark ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(130, 0, 0, 0)))
                            g.DrawString(more, labelF, sub, new RectangleF(0, h - pad * 0.9f, w, pad * 0.8f), c);
                    }
                }
            }
            contentDirty = false;
        }

        protected override void Render(Graphics g)
        {
            if (contentDirty || content == null) RenderContent();
            float k = vis;   // 1 saat diam; Open menyetel 0 sebelum gambar pertama supaya tidak berkedip penuh
            // Skala dibatasi 1: bitmap isi seukuran jendela, lewat 1 berarti tepinya terpotong.
            float scale = 0.6f + 0.4f * Math.Max(0f, Math.Min(1f, k));
            float alpha = closing ? Math.Min(1f, k * 1.3f) : Math.Min(1f, k * 2f);
            Alpha = (byte)(255 * Math.Max(0f, Math.Min(1f, alpha)));
            if (scale >= 0.9995f) { g.DrawImage(content, 0, 0); return; }
            float ox = anchor.X - WinRect.X, oy = WinRect.Height;   // membesar dari arah ikon di bawahnya
            g.TranslateTransform(ox, oy);
            g.ScaleTransform(scale, scale);
            g.TranslateTransform(-ox, -oy);
            g.DrawImage(content, 0, 0);
        }

        void AnimStep()
        {
            if (closing)
            {
                float t = Math.Min(1f, clock.ElapsedMilliseconds / CloseMs);
                vis = closeFrom * (1f - t * t);
                if (t >= 1f) { FinishAnim(); return; }
            }
            else
            {
                openK.Step(anim.Dt);
                vis = openK.Value;
                if (openK.Settled(0.002f, 0.01f)) { openK.Snap(1f); vis = 1f; FinishAnim(); return; }
            }
            Redraw();
        }

        void FinishAnim()
        {
            anim.Stop();
            if (closing)
            {
                Hide();
                closing = false;
                disposeTimer.Start();
                Program.OnFolderClosed();   // Dock boleh sembunyi lagi
                Action a = afterClose; afterClose = null;
                if (a != null) a();
            }
            else Redraw();
        }

        void Close2(Action then)
        {
            OutsideClick.Remove(this);
            ReleaseEscape();
            if (closing || !Visible) { if (then != null && !closing) then(); return; }
            if (renaming) CommitRename();
            afterClose = then;
            closeFrom = anim.Enabled ? Math.Max(0f, Math.Min(1f, vis)) : 1f;
            vis = closeFrom;
            closing = true;
            clock.Restart();
            anim.Start();
        }

        RectangleF CellRect(int i)
        {
            int r = i / cols - scrollRow, c = i % cols;
            return new RectangleF(pad + c * cellW, pad + titleH + r * cellH, cellW, cellH);
        }

        int CellAt(Point p)
        {
            int first = scrollRow * cols;
            for (int i = first; i < Math.Min(items.Count, first + visRows * cols); i++)
                if (CellRect(i).Contains(p)) return i;
            return -1;
        }

        bool OnTitle(Point p) { return p.Y >= pad * 0.5f && p.Y < pad * 0.5f + titleH; }

        // ---------- interaksi ----------

        void OnUp(object sender, MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && OnTitle(e.Location) && !renaming) { StartRename(); return; }
            int i = CellAt(e.Location);
            if (i < 0) return;
            if (e.Button == MouseButtons.Left) Launch(i);
            else if (e.Button == MouseButtons.Right) ItemMenu(i, e.Location);
        }

        void Launch(int i)
        {
            if (i < 0 || i >= items.Count) return;
            string f = items[i];
            Close2(delegate { Shell.Launch(f); });
        }

        void ItemMenu(int i, Point at)
        {
            string f = items[i];
            ContextMenu cm = new ContextMenu();
            cm.MenuItems.Add("Buka", delegate { Launch(i); });
            cm.MenuItems.Add("Keluarkan ke Dock", delegate { TakeOut(f); });
            cm.MenuItems.Add("Tampilkan di Explorer", delegate { OpenSelect(f); });
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Hapus dari folder (ke Recycle Bin)", delegate { Folders.Recycle(folder, f); Reload(); Program.DockChanged(); });
            ShowMenu(cm, at);
        }

        static void OpenSelect(string f)
        {
            try { using (Process.Start("explorer.exe", "/select,\"" + f + "\"")) { } } catch { }
        }

        void TakeOut(string f)
        {
            string moved = Folders.TakeOut(folder, f);
            Program.PinToDock(moved);
            Reload();
        }

        void StartRename()
        {
            renaming = true;
            renameFresh = true;
            renameText = folder;
            contentDirty = true;
            Redraw();
        }

        void CommitRename()
        {
            renaming = false;
            renameFresh = false;
            string n = Folders.SafeName(renameText);
            if (n.Length > 0 && n != folder && Folders.Rename(folder, n))
            {
                Program.RenameFolderPin(folder, n);
                OutsideClick.Retag(this, "folder:" + folder, "folder:" + n);
                folder = n;
            }
            contentDirty = true;
            Redraw();
        }

        void OnChar(object sender, KeyPressEventArgs e)
        {
            if (char.IsControl(e.KeyChar)) return;
            e.Handled = true;
            if (renaming)
            {
                if (renameFresh) { renameText = ""; renameFresh = false; }
                if (renameText.Length < 60) renameText += e.KeyChar;
                contentDirty = true; Redraw(); return;
            }
            // ketik huruf: lompat ke item yang namanya diawali huruf itu
            string k = e.KeyChar.ToString();
            for (int n = 1; n <= items.Count; n++)
            {
                int i = (Math.Max(sel, -1) + n) % items.Count;
                if (Folders.DisplayName(items[i]).StartsWith(k, StringComparison.OrdinalIgnoreCase)) { Select(i); return; }
            }
        }

        void Select(int i)
        {
            sel = i;
            if (sel >= 0)
            {
                int row = sel / cols;
                if (row < scrollRow) scrollRow = row;
                if (row >= scrollRow + visRows) scrollRow = row - visRows + 1;
            }
            contentDirty = true;
            Redraw();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (renaming)
            {
                switch (keyData)
                {
                    case Keys.Enter: CommitRename(); return true;
                    case Keys.Escape: renaming = false; renameFresh = false; contentDirty = true; Redraw(); return true;
                    case Keys.Back:
                        if (renameFresh) { renameText = ""; renameFresh = false; }
                        else if (renameText.Length > 0) renameText = renameText.Substring(0, renameText.Length - 1);
                        contentDirty = true; Redraw(); return true;
                }
                return base.ProcessCmdKey(ref msg, keyData);
            }
            int n = items.Count;
            switch (keyData)
            {
                case Keys.Escape: Close2(null); return true;
                case Keys.F2: StartRename(); return true;
                case Keys.Enter: if (sel >= 0) Launch(sel); return true;
                case Keys.Delete: if (sel >= 0 && sel < n) TakeOut(items[sel]); return true;
                case Keys.Right: if (n > 0) Select(sel < 0 ? 0 : Math.Min(n - 1, sel + 1)); return true;
                case Keys.Left: if (n > 0) Select(sel < 0 ? 0 : Math.Max(0, sel - 1)); return true;
                case Keys.Down: if (n > 0) Select(sel < 0 ? 0 : Math.Min(n - 1, sel + cols)); return true;
                case Keys.Up: if (n > 0) Select(sel < 0 ? 0 : Math.Max(0, sel - cols)); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                anim.Dispose(); disposeTimer.Dispose();
                OutsideClick.Remove(this);
                if (content != null) content.Dispose();
                if (titleF != null) { titleF.Dispose(); labelF.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }
}
