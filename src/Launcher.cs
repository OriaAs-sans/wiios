using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace Wiios
{
    // Pencarian ala Spotlight di tengah atas layar. Dibuat saat dipanggil, dihancurkan 30 detik setelah ditutup.
    internal sealed class Launcher : AlphaWindow
    {
        protected override bool HideFromCapture { get { return true; } }

        string query = "";
        bool pinMode;   // "Tambah app ke Dock": memilih app = menyimpannya di Dock, bukan membukanya
        List<SearchItem> results = new List<SearchItem>();
        int sel;
        float W, inputH, rowH, pad, radius;
        Font big, nameF, smallF, glyphF;
        readonly VTimer fade = new VTimer();   // buka/tutup, selaras layar; hanya hidup selama bergerak
        float vis = 1f;                        // 0..1, untuk skala 0,97 -> 1 (alfa lewat Alpha)
        readonly Timer disposeTimer = new Timer();
        float fadeFrom, fontS;
        bool closing;
        // Format teks dipakai bersama tiap frame (tidak dibuat ulang); hanya dipakai dari thread UI.
        static readonly StringFormat LeftFmt = MakeFmt(false), RightFmt = MakeFmt(true);
        static StringFormat MakeFmt(bool far)
        {
            StringFormat f = new StringFormat(StringFormatFlags.NoWrap);
            f.LineAlignment = StringAlignment.Center;
            f.Trimming = StringTrimming.EllipsisCharacter;
            if (far) f.Alignment = StringAlignment.Far;
            return f;
        }
        readonly System.Diagnostics.Stopwatch fadeClock = new System.Diagnostics.Stopwatch();
        Point lastMouse;
        IntPtr prevFg;   // jendela aktif sebelum pencarian dibuka: tujuan tempel riwayat clipboard
        const int MaxRows = 8, MaxQuery = 200;

        protected override bool NoActivate { get { return false; } }

        public Launcher()
        {
            fade.Tick += delegate
            {
                // Berbasis waktu: muncul 140 ms OutCubic (alfa + skala 0,97 -> 1), tutup 90 ms InCubic.
                float dur = closing ? 90f : 140f;
                float t = Math.Min(1f, (float)fadeClock.ElapsedMilliseconds / dur);
                float e;
                if (closing) e = fadeFrom * (1f - t * t * t);
                else { float u = 1f - t; e = fadeFrom + (1f - fadeFrom) * (1f - u * u * u); }
                vis = e;
                Alpha = (byte)(255 * e);
                if (t >= 1f)
                {
                    fade.Stop();
                    if (closing) { closing = false; Hide(); disposeTimer.Start(); return; }
                    vis = 1f;
                }
                Redraw();
            };
            disposeTimer.Interval = 30000;
            disposeTimer.Tick += delegate { disposeTimer.Stop(); if (!Visible) Dispose(); };
            Deactivate += delegate { Close2(); };
            MouseMove += delegate (object s, MouseEventArgs e)
            {
                // Windows mengirim "gerak mouse" palsu tiap kali jendela berubah ukuran (tiap ketikan).
                // Abaikan kalau kursor sebenarnya diam, supaya pilihan tidak loncat ke baris di bawah kursor.
                Point sp = Control.MousePosition;
                if (sp == lastMouse) return;
                lastMouse = sp;
                if (closing) return;
                int i = RowAt(e.Y);
                if (i >= 0 && i != sel) { sel = i; Redraw(); }
            };
            MouseUp += delegate (object s, MouseEventArgs e)
            {
                int i = RowAt(e.Y);
                if (e.Button == MouseButtons.Left && i >= 0 && !closing) { sel = i; Execute(); }
            };
            KeyPress += OnChar;
        }

        public void Open() { Open(false); }

        Rectangle openScreen;   // "Di semua monitor": pencarian muncul di monitor tempat kursor saat dibuka

        public void Open(bool pin)
        {
            pinMode = pin;
            openScreen = Settings.AllMonitors ? Screen.FromPoint(Control.MousePosition).Bounds : Rectangle.Empty;
            IntPtr fg = Native.GetForegroundWindow();
            prevFg = fg != IntPtr.Zero && Control.FromHandle(fg) == null ? fg : IntPtr.Zero;
            disposeTimer.Stop();
            query = "";
            results.Clear();
            sel = 0;
            // Dibuka lagi saat masih memudar keluar: lanjut dari kecerahan sekarang, tanpa kedip ke 0.
            fadeFrom = Visible && closing ? Alpha / 255f : 0f;
            Alpha = (byte)(255 * fadeFrom);
            vis = fadeFrom;
            closing = false;
            fadeClock.Restart();
            if (!IsHandleCreated) CreateHandle();
            Relayout();
            Show();
            ForceForeground();
            fade.Start();
            lastMouse = Control.MousePosition;
            OutsideClick.Add(this, "bar:search", delegate (Point p) { return WinRect.Contains(p); }, Close2);
            GrabEscapeIfUnfocused();
            // Daftar app dimuat di thread latar, jadi mengetik tidak pernah tersendat.
            AppIndex.WarmUp(this, delegate { if (Visible && query.Length > 0) Update2(); });
        }

        // Buka dengan teks pencarian awal (mis. "clip" dari notch).
        public void OpenQuery(string q)
        {
            Open(false);
            query = q ?? "";
            if (query.Length > MaxQuery) query = query.Substring(0, MaxQuery);
            Update2();
        }

        protected override void OnEscape() { Close2(); }

        public void Close2()
        {
            OutsideClick.Remove(this);
            ReleaseEscape();
            if (!Visible || closing) return;
            closing = true;
            fadeFrom = Alpha / 255f;
            fadeClock.Restart();
            fade.Start();
        }

        public override void Relayout()
        {
            UpdateDpi();
            W = 680 * S; inputH = 56 * S; rowH = 42 * S; pad = 8 * S; radius = 14 * S;
            if (big == null || fontS != S)
            {
                if (big != null) { big.Dispose(); nameF.Dispose(); smallF.Dispose(); glyphF.Dispose(); }
                fontS = S;
                big = new Font("Segoe UI", 21f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                nameF = new Font("Segoe UI", 14f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                smallF = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                glyphF = new Font(Glyphs.Family, 18f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            }
            Rectangle screen = openScreen.IsEmpty ? Screen.PrimaryScreen.Bounds : openScreen;
            int h = (int)Math.Ceiling(inputH + (results.Count > 0 ? pad * 2 + results.Count * rowH : 0));
            int w = (int)Math.Ceiling(W);
            WinRect = new Rectangle(screen.Left + (screen.Width - w) / 2, screen.Top + (int)(screen.Height * 0.2f), w, h);
            Redraw();
        }

        protected override void Render(Graphics g)
        {
            Color bg = Theme.Dark ? Color.FromArgb(255, 32, 32, 35) : Color.FromArgb(255, 248, 248, 250);
            Color border = Theme.Dark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0);
            Color sub = Theme.Dark ? Color.FromArgb(150, 255, 255, 255) : Color.FromArgb(140, 0, 0, 0);
            if (vis < 0.9995f)
            {   // muncul/tutup: sedikit membesar dari tengah kolom input
                float sc = 0.97f + 0.03f * Math.Max(0f, vis), ox = WinRect.Width / 2f, oy = inputH / 2f;
                g.TranslateTransform(ox, oy); g.ScaleTransform(sc, sc); g.TranslateTransform(-ox, -oy);
            }
            RectangleF all = new RectangleF(0.5f, 0.5f, WinRect.Width - 1, WinRect.Height - 1);
            using (GraphicsPath p = RoundRect(all, radius))
            {
                using (SolidBrush b = new SolidBrush(bg)) g.FillPath(b, p);
                using (Pen pen = new Pen(border, Math.Max(1f, S))) g.DrawPath(pen, p);
            }

            StringFormat left = LeftFmt, right = RightFmt;

            using (SolidBrush text = new SolidBrush(Theme.Text))
            using (SolidBrush subB = new SolidBrush(sub))
            {
                // Kolom input
                g.DrawString("", glyphF, subB, new RectangleF(18 * S, 0, 30 * S, inputH), left);
                RectangleF tr = new RectangleF(54 * S, 0, W - 72 * S, inputH);
                if (query.Length == 0)
                    g.DrawString(pinMode ? "Ketik nama app untuk ditambahkan ke Dock…" : "Cari app, jendela, file, pengaturan, atau hitung…", big, subB, tr, left);
                else
                {
                    // Format tipografis yang sama untuk menggambar dan mengukur, termasuk spasi di akhir,
                    // supaya kursor teks tepat di ujung tulisan (juga setelah mengetik spasi).
                    using (StringFormat tf = (StringFormat)StringFormat.GenericTypographic.Clone())
                    {
                        tf.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoWrap;
                        tf.LineAlignment = StringAlignment.Center;
                        tf.Trimming = StringTrimming.None;
                        float tw = g.MeasureString(query, big, PointF.Empty, tf).Width;
                        // teks panjang: geser ke kiri supaya ujungnya (tempat mengetik) tetap terlihat
                        float shift = Math.Max(0f, tw + 4 * S - tr.Width);
                        g.SetClip(tr);
                        g.DrawString(query, big, text, new RectangleF(tr.X - shift, tr.Y, tw + 8 * S, tr.Height), tf);
                        g.ResetClip();
                        float cx = Math.Min(tr.Right, tr.X - shift + tw + 1 * S);
                        using (Pen caret = new Pen(Theme.Accent, Math.Max(1.5f, 1.5f * S)))
                            g.DrawLine(caret, cx, inputH * 0.28f, cx, inputH * 0.72f);
                    }
                }
                if (results.Count == 0) return;

                using (Pen line = new Pen(border, Math.Max(1f, S))) g.DrawLine(line, 0, inputH, W, inputH);

                for (int i = 0; i < results.Count; i++)
                {
                    SearchItem it = results[i];
                    RectangleF r = RowRect(i);
                    bool on = i == sel;
                    if (on)
                        using (GraphicsPath p = RoundRect(new RectangleF(r.X + 6 * S, r.Y + 2 * S, r.Width - 12 * S, r.Height - 4 * S), 8 * S))
                        using (SolidBrush b = new SolidBrush(Theme.Accent)) g.FillPath(b, p);
                    Brush nb = on ? Brushes.White : (Brush)text;
                    Brush sb = on ? (Brush)new SolidBrush(Color.FromArgb(210, 255, 255, 255)) : subB;

                    float icon = 26 * S;
                    RectangleF ir = new RectangleF(r.X + 18 * S, r.Y + (r.Height - icon) / 2, icon, icon);
                    if (it.Thumb != null)
                    {   // gambar dari riwayat clipboard: thumbnail muat di kotak ikon, rasio dipertahankan
                        float k = Math.Min(icon / it.Thumb.Width, icon / it.Thumb.Height);
                        float tw = it.Thumb.Width * k, th = it.Thumb.Height * k;
                        g.DrawImage(it.Thumb, new RectangleF(ir.X + (icon - tw) / 2, ir.Y + (icon - th) / 2, tw, th));
                    }
                    else if (it.Glyph != null) g.DrawString(it.Glyph, glyphF, nb, new RectangleF(ir.X - 2 * S, r.Y, icon + 4 * S, r.Height), left);
                    else
                    {
                        Bitmap bmp = IconCache.Get(it.IconKey ?? it.Launch, it.IconWindow, 32);
                        if (bmp != null) g.DrawImage(bmp, ir);
                    }
                    float tx = ir.Right + 12 * S;
                    float kindW = it.Kind == "ClipEmpty" ? 0f : it.Kind == "Clipboard" ? 170 * S : 110 * S;
                    g.DrawString(it.Name, nameF, nb, new RectangleF(tx, r.Y, r.Right - tx - kindW - 18 * S, r.Height), left);
                    g.DrawString(it.Detail ?? it.Kind, smallF, sb, new RectangleF(r.Right - kindW - 18 * S, r.Y, kindW, r.Height), right);
                    if (on && sb != subB) sb.Dispose();
                }
            }
        }

        RectangleF RowRect(int i)
        {
            return new RectangleF(0, inputH + pad + i * rowH, W, rowH);
        }

        int RowAt(int y)
        {
            for (int i = 0; i < results.Count; i++) if (RowRect(i).Contains(10, y)) return i;
            return -1;
        }

        // "clip", "clipboard", "clip kata", atau "c:kata" = riwayat clipboard. filter: kata kunci (boleh kosong).
        static bool IsClipQuery(string q, out string filter)
        {
            filter = "";
            string t = q.Trim();
            string low = t.ToLowerInvariant();
            if (low == "clip" || low == "clipboard") return true;
            if (low.StartsWith("c:")) { filter = t.Substring(2).Trim(); return true; }
            if (low.StartsWith("clip ")) { filter = t.Substring(5).Trim(); return true; }
            if (low.StartsWith("clipboard ")) { filter = t.Substring(10).Trim(); return true; }
            return false;
        }

        // "baru", "new", atau "baru kata" = file baru dari templat.
        static bool IsNewQuery(string q, out string filter)
        {
            filter = "";
            string t = q.Trim(), low = t.ToLowerInvariant();
            if (!Settings.NewFileOn) return false;
            if (low == "baru") return true;   // hanya awalan "baru": "new ..." sering nama app (New Outlook, New Teams)
            if (low.StartsWith("baru ")) { filter = t.Substring(5).Trim(); return true; }
            return false;
        }

        List<SearchItem> NewFileResults(string filter)
        {
            List<SearchItem> list = new List<SearchItem>();
            foreach (string[] t in NewFile.Templates())
            {
                if (filter.Length > 0 && t[0].IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                SearchItem it = new SearchItem();
                it.Name = t[0]; it.Launch = t[1]; it.Kind = "Templat"; it.Glyph = "\uE8A5"; it.Detail = "Buat di folder aktif";
                list.Add(it);
            }
            return list;   // kosong = tidak ada templat yang cocok: pemanggil jatuh ke pencarian biasa
        }

        List<SearchItem> ClipResults(string filter)
        {
            List<SearchItem> list = new List<SearchItem>();
            // Item yang disematkan di atas, lalu yang terbaru.
            List<ClipEntry> ordered = new List<ClipEntry>();
            foreach (ClipEntry e in ClipHistory.Entries) if (e.Pinned) ordered.Add(e);
            foreach (ClipEntry e in ClipHistory.Entries) if (!e.Pinned) ordered.Add(e);
            foreach (ClipEntry e in ordered)
            {
                if (filter.Length > 0)
                {
                    if (e.IsImage ? "gambar".IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0
                                  : e.Text.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) < 0) continue;
                }
                SearchItem it = new SearchItem();
                it.Name = e.IsImage ? "Gambar " + e.W + " x " + e.H : ClipHistory.OneLine(e.Text);
                it.Launch = e.IsImage ? "" : e.Text;
                it.Tag = e;
                it.Thumb = e.Thumb;
                it.Kind = "Clipboard";
                it.Detail = (e.Pinned ? "Disematkan · " : "Clipboard · ") + ClipHistory.Ago(e.Time);
                it.Glyph = e.IsImage ? null : e.Pinned ? "\uE840" : "\uE8C8";   // E840 = pin
                if (e.IsImage && e.Thumb == null) it.Glyph = "\uEB9F";
                list.Add(it);
                if (list.Count >= MaxRows - 1) break;
            }
            if (list.Count == 0)
            {
                SearchItem em = new SearchItem();
                em.Kind = "ClipEmpty"; em.Detail = ""; em.Glyph = "\uE8C8";
                em.Name = ClipHistory.Entries.Count == 0
                    ? "Riwayat clipboard kosong. Teks yang kamu salin akan muncul di sini."
                    : "Tidak ada riwayat clipboard yang cocok.";
                list.Add(em);
                return list;
            }
            SearchItem clr = new SearchItem();
            clr.Name = "Hapus riwayat clipboard"; clr.Kind = "ClipClear"; clr.Detail = ""; clr.Glyph = "\uE74D"; clr.Launch = "";
            list.Add(clr);
            return list;
        }

        void Update2()
        {
            string clipFilter, newFilter;
            if (!pinMode && IsNewQuery(query, out newFilter))
            {
                List<SearchItem> tpl = NewFileResults(newFilter);
                if (tpl.Count > 0)
                {
                    results = tpl;
                    sel = 0;
                    Relayout();
                    return;
                }
            }
            if (!pinMode && IsClipQuery(query, out clipFilter))
            {
                results = ClipResults(clipFilter);
                sel = 0;
                Relayout();
                return;
            }
            results = AppIndex.Search(query, MaxRows);
            if (pinMode)
            {   // hanya yang bisa disimpan di Dock: app dan shortcut
                results.RemoveAll(delegate (SearchItem x) { return x.Kind != "Aplikasi" && x.Kind != "File terbaru"; });
                for (int i = 0; i < results.Count; i++)
                {   // salinan: objek asli dipakai bersama oleh pencarian biasa
                    SearchItem x = results[i], c = new SearchItem();
                    c.Name = x.Name; c.Launch = x.Launch; c.Kind = x.Kind; c.Glyph = x.Glyph;
                    c.IconKey = x.IconKey; c.IconWindow = x.IconWindow; c.Score = x.Score;
                    c.Detail = "Enter = tambah ke Dock";
                    results[i] = c;
                }
            }
            sel = 0;
            Relayout();
        }

        void OnChar(object sender, KeyPressEventArgs e)
        {
            if (char.IsControl(e.KeyChar) || closing) return;
            e.Handled = true;
            if (query.Length >= MaxQuery) return;
            query += e.KeyChar;
            e.Handled = true;
            Update2();
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (closing) return true;   // sedang memudar keluar: ketikan tidak lagi untuk pencarian ini
            switch (keyData)
            {
                case Keys.Escape:
                    if (query.Length > 0) { query = ""; Update2(); } else Close2();
                    return true;
                case Keys.Enter: Execute(); return true;
                case Keys.Shift | Keys.Enter: Execute(false, false); return true;   // riwayat clipboard: salin saja, tanpa menempel
                case Keys.Alt | Keys.Enter: Execute(true, true); return true;       // riwayat clipboard: tempel sebagai teks biasa
                case Keys.Control | Keys.Enter: PinSelected(); return true;   // simpan app terpilih di Dock / sematkan item clipboard
                case Keys.Control | Keys.P: PinSelected(); return true;
                case Keys.Delete:
                    if (sel >= 0 && sel < results.Count && results[sel].Kind == "Clipboard" && IsClipView())
                    {
                        ClipHistory.Remove(results[sel].Tag as ClipEntry);
                        KeepSel();
                        return true;
                    }
                    break;
                case Keys.Down:
                case Keys.Tab:
                    if (results.Count > 0) { sel = (sel + 1) % results.Count; Redraw(); }
                    return true;
                case Keys.Up:
                case Keys.Shift | Keys.Tab:
                    if (results.Count > 0) { sel = (sel - 1 + results.Count) % results.Count; Redraw(); }
                    return true;
                case Keys.Back:
                    if (query.Length > 0) { query = query.Substring(0, query.Length - 1); Update2(); }
                    return true;
                case Keys.Control | Keys.Back:
                    {
                        string t = query.TrimEnd();
                        int sp = t.LastIndexOf(' ');
                        query = sp < 0 ? "" : t.Substring(0, sp + 1);
                        Update2();
                        return true;
                    }
                case Keys.Control | Keys.V:
                    try
                    {
                        string clip = Clipboard.GetText();
                        int nl = clip.IndexOfAny(new[] { '\r', '\n' });
                        if (nl >= 0) clip = clip.Substring(0, nl);
                        if (query.Length + clip.Length > MaxQuery) clip = clip.Substring(0, Math.Max(0, MaxQuery - query.Length));
                        query += clip;
                        Update2();
                    }
                    catch { }
                    return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        void PinSelected()
        {
            if (sel < 0 || sel >= results.Count) return;
            SearchItem it = results[sel];
            if (it.Kind == "Clipboard") { ClipHistory.TogglePin(it.Tag as ClipEntry); KeepSel(); return; }   // sematkan / lepas sematan
            if (it.Kind != "Aplikasi" && it.Kind != "File terbaru") return;
            Close2();
            Program.PinToDock(it.Launch);
        }

        bool IsClipView() { string f; return !pinMode && IsClipQuery(query, out f); }

        // Muat ulang daftar tanpa kehilangan baris terpilih.
        void KeepSel()
        {
            int keep = sel;
            Update2();
            sel = Math.Max(0, Math.Min(keep, results.Count - 1));
            Redraw();
        }

        void Execute() { Execute(true, false); }

        void Execute(bool paste, bool plain)
        {
            if (sel < 0 || sel >= results.Count) return;
            if (pinMode) { PinSelected(); return; }
            SearchItem it = results[sel];
            if (it.Kind == "ClipClear") { ClipHistory.Clear(); Update2(); return; }
            if (it.Kind == "ClipEmpty") return;
            Close2();
            switch (it.Kind)
            {
                case "Clipboard": ClipHistory.Paste(it.Tag as ClipEntry, prevFg, paste, plain); break;
                case "Templat": NewFile.Create(it.Launch, prevFg); break;
                case "Kalkulator": try { Clipboard.SetText(it.Launch); } catch { } break;
                case "Aplikasi": AppIndex.RecordUse(it.Launch); Shell.Launch(it.Launch); break;
                case "Jendela":
                    {
                        long hv;
                        if (long.TryParse(it.Launch.Substring(5), out hv)) WindowTracker.Activate(new IntPtr(hv));
                        break;
                    }
                case "Perintah": Program.RunCommand(it.Launch.Substring(4)); break;
                case "File terbaru": Shell.Launch(it.Launch); break;
                default: Shell.Open(it.Launch); break;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                fade.Dispose(); disposeTimer.Dispose();
                OutsideClick.Remove(this);
                IconCache.DropSmall();   // ikon hasil pencarian tidak perlu menetap di memori
                if (big != null) { big.Dispose(); nameF.Dispose(); smallF.Dispose(); glyphF.Dispose(); }
            }
            base.Dispose(disposing);
        }
    }

    internal static class Glyphs
    {
        static string family;
        // Segoe Fluent Icons (Windows 11), cadangan Segoe MDL2 Assets.
        public static string Family
        {
            get
            {
                if (family != null) return family;
                family = "Segoe MDL2 Assets";
                try { using (FontFamily f = new FontFamily("Segoe Fluent Icons")) family = f.Name; } catch { }
                return family;
            }
        }
    }
}
