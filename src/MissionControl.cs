using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Mission Control (docs\keamanan\mission-control.md): semua jendela app tampil mengecil dalam kisi, klik untuk pindah,
    // Esc untuk menutup. Mode kedua: hanya jendela app yang sedang aktif. Gambar jendela hanya DIBACA lewat thumbnail DWM
    // ke jendela milik wiios sendiri (tanpa injeksi, tanpa tangkapan layar, tanpa hook global). Jendela dibuat saat
    // dibuka dan dibuang saat ditutup; tidak ada timer yang hidup saat tertutup.
    internal sealed class MissionControl : Form
    {
        // IVirtualDesktopManager: COM resmi dan terdokumentasi (bukan antarmuka internal virtual desktop).
        [ComImport, Guid("AA509086-5CA9-4C25-8F95-589D3C07B48A")]
        class VirtualDesktopManagerCo { }

        [ComImport, Guid("A5CD92FF-29BE-454C-8D04-D82879FB3F1B"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IVirtualDesktopManager
        {
            [PreserveSig] int IsWindowOnCurrentVirtualDesktop(IntPtr h, [MarshalAs(UnmanagedType.Bool)] out bool on);
            [PreserveSig] int GetWindowDesktopId(IntPtr h, out Guid id);
            [PreserveSig] int MoveWindowToDesktop(IntPtr h, ref Guid id);
        }

        sealed class Card
        {
            public IntPtr Hwnd, Thumb;
            public string Title;
            public int SrcW = 16, SrcH = 9;
            public bool Minimized;
            public string Exe = "";
            public Rectangle Cell, Box, TitleR;
        }

        const int MaxCards = 24, EscId = 0x4D43;
        static MissionControl current;

        readonly List<Card> cards = new List<Card>();   // semua jendela
        List<Card> view = new List<Card>();              // yang tampil (disaring oleh kotak cari pengalih)
        readonly bool switcher;
        string filter = "";
        readonly VTimer fade = new VTimer();
        readonly System.Diagnostics.Stopwatch clock = new System.Diagnostics.Stopwatch();
        readonly bool appOnly;
        Font titleFont, hintFont;
        int hot = -1;
        RectangleF ringCur, ringTo;          // sorotan pilihan: bergeser halus ke kartu terpilih (seperti macOS)
        bool ringValid;
        readonly VTimer slide = new VTimer();
        int accV, accH;                       // akumulasi roda / geseran dua jari (touchpad mengirim langkah kecil)
        float S = 1f;
        bool escGrabbed, everActive, closing;
        int openedAt;

        public static bool IsOpen { get { return current != null && !current.IsDisposed; } }

        // Hotkey / hot corner: buka, atau tutup bila sudah terbuka.
        public static void Toggle(bool appOnly) { Open(appOnly, false); }

        // Pengalih jendela (Ctrl+Alt+W): jendela urut terakhir dipakai, ketik untuk mencari.
        public static void ToggleSwitcher() { Open(false, true); }

        static void Open(bool appOnly, bool switcher)
        {
            if (IsOpen) { current.CloseNow(); return; }
            if (switcher ? !Settings.SwitcherOn : !Settings.MissionOn) return;
            if (Quiet.FullScreen) return;   // tidak di atas game / layar penuh
            try
            {
                MissionControl m = new MissionControl(appOnly, switcher);
                if (!m.Populate()) { m.Dispose(); return; }
                current = m;
                m.ShowIt();
            }
            catch (Exception ex) { Program.Log(ex); if (current != null) { try { current.Dispose(); } catch { } current = null; } }
        }

        // Mode senyap menyala setelah dibuka: tutup (kecuali beberapa saat awal, saat jendela ini sendiri mengubah status layar).
        public static void CloseIfQuiet()
        {
            if (IsOpen && unchecked(Environment.TickCount - current.openedAt) > 1500 && Quiet.FullScreen) current.CloseNow();
        }

        MissionControl(bool appOnly, bool switcher)
        {
            this.appOnly = appOnly;
            this.switcher = switcher;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            KeyPreview = true;
            DoubleBuffered = true;
            BackColor = Color.FromArgb(18, 18, 22);
            Opacity = 0;
            Text = "wiios Mission Control";
            fade.Tick += delegate { FadeStep(); };
            slide.Tick += delegate { SlideStep(); };
        }

        // Kumpulkan jendela. false bila tidak ada yang bisa ditampilkan.
        bool Populate()
        {
            Screen scr = Screen.FromPoint(Cursor.Position);
            Rectangle b = scr.Bounds;
            Bounds = new Rectangle(b.X, b.Y, b.Width, b.Height - 1);   // 1 px kurang dari layar penuh: Windows tidak menganggapnya app layar penuh
            S = Math.Max(1f, DeviceDpi / 96f);

            List<WinGroup> groups = WindowTracker.Groups();
            List<IntPtr> wins = new List<IntPtr>();
            IntPtr fg = Native.GetForegroundWindow();
            if (switcher)
            {   // urutan z dari atas = terakhir dipakai (jendela aktif pertama, sebelumnya kedua)
                Native.EnumWindows(delegate (IntPtr h, IntPtr l)
                {
                    if (WindowTracker.IsAppWindow(h) && WindowTracker.InfoFor(h) != null) wins.Add(h);
                    return true;
                }, IntPtr.Zero);
            }
            else if (appOnly)
                foreach (WinGroup g in groups) if (g.Windows.Contains(fg)) { wins.AddRange(g.Windows); break; }
            if (wins.Count == 0 && !switcher)
                foreach (WinGroup g in groups) wins.AddRange(g.Windows);

            IVirtualDesktopManager vdm = null;
            try { vdm = (IVirtualDesktopManager)new VirtualDesktopManagerCo(); } catch { vdm = null; }
            try
            {
                foreach (IntPtr w in wins)
                {
                    if (cards.Count >= MaxCards) break;
                    if (vdm != null)
                    {   // hanya jendela di desktop virtual yang aktif; bila gagal ditanya, jendela tetap ikut
                        bool on;
                        try { if (vdm.IsWindowOnCurrentVirtualDesktop(w, out on) == 0 && !on) continue; } catch { }
                    }
                    Card c = new Card();
                    c.Hwnd = w;
                    c.Title = WindowTracker.Title(w);
                    c.Minimized = Native.IsIconic(w);
                    try { string[] inf = WindowTracker.InfoFor(w); if (inf != null && inf[0] != null) c.Exe = System.IO.Path.GetFileNameWithoutExtension(inf[0]); } catch { }
                    cards.Add(c);
                }
            }
            finally { if (vdm != null) Marshal.ReleaseComObject(vdm); }
            view = new List<Card>(cards);
            if (switcher && view.Count > 1) hot = 1;   // pilihan awal: jendela sebelumnya, seperti Alt+Tab
            return cards.Count > 0;
        }

        void ShowIt()
        {
            titleFont = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            hintFont = new Font("Segoe UI", 13f * S, FontStyle.Regular, GraphicsUnit.Pixel);
            openedAt = Environment.TickCount;
            lastMouse = PointToClient(Cursor.Position); mouseActive = false;
            Show();
            CaptureGuard.Set(Handle, Settings.HideFromCapture);
            WindowTracker.Activate(Handle);
            escGrabbed = Native.RegisterHotKey(Handle, EscId, 0x4000 /* MOD_NOREPEAT */, 0x1B);   // hanya selama terbuka
            RegisterThumbs();
            LayoutCards();
            SetHot(hot, true);
            clock.Restart();
            fade.Start();
            Invalidate();
        }

        void RegisterThumbs()
        {
            foreach (Card c in cards)
            {
                if (c.Minimized) { SizeFromPlacement(c); continue; }
                IntPtr t;
                if (Native.DwmRegisterThumbnail(Handle, c.Hwnd, out t) == 0 && t != IntPtr.Zero)
                {
                    Native.SIZE sz;
                    if (Native.DwmQueryThumbnailSourceSize(t, out sz) == 0 && sz.cx > 0 && sz.cy > 0) { c.Thumb = t; c.SrcW = sz.cx; c.SrcH = sz.cy; }
                    else Native.DwmUnregisterThumbnail(t);
                }
                if (c.Thumb == IntPtr.Zero) { c.Minimized = true; SizeFromPlacement(c); }
            }
        }

        static void SizeFromPlacement(Card c)
        {
            Native.WINDOWPLACEMENT wp = new Native.WINDOWPLACEMENT();
            wp.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
            if (Native.GetWindowPlacement(c.Hwnd, ref wp))
            {
                int w = wp.rcNormal.Right - wp.rcNormal.Left, h = wp.rcNormal.Bottom - wp.rcNormal.Top;
                if (w > 0 && h > 0) { c.SrcW = w; c.SrcH = h; return; }
            }
            c.SrcW = 16; c.SrcH = 10;
        }

        // Kisi: jumlah kolom dipilih supaya thumbnail 16:9 terbesar yang muat.
        void LayoutCards()
        {
            int n = view.Count;
            if (n == 0) { UpdateThumbs(255); return; }
            int mx = (int)(60 * S), top = (int)(70 * S), bot = (int)(50 * S);
            int availW = ClientSize.Width - mx * 2, availH = ClientSize.Height - top - bot;
            int bestCols = 1; long bestScore = -1;
            for (int cols = 1; cols <= n; cols++)
            {
                int rows = (n + cols - 1) / cols;
                long cw = availW / cols, ch = availH / rows;
                long score = Math.Min(cw * 9, ch * 16);
                if (score > bestScore) { bestScore = score; bestCols = cols; }
            }
            int rowsN = (n + bestCols - 1) / bestCols;
            int cellW = availW / bestCols, cellH = availH / rowsN;
            int pad = (int)(14 * S), titleH = (int)(26 * S);
            for (int i = 0; i < n; i++)
            {
                Card c = view[i];
                int r = i / bestCols, col = i % bestCols;
                int inRow = r == rowsN - 1 ? n - r * bestCols : bestCols;
                int rowX = mx + (availW - inRow * cellW) / 2;   // baris terakhir di tengah
                c.Cell = new Rectangle(rowX + col * cellW, top + r * cellH, cellW, cellH);
                int bw = c.Cell.Width - pad * 2, bh = c.Cell.Height - pad * 2 - titleH;
                if (bw < 20 || bh < 20) { bw = Math.Max(20, bw); bh = Math.Max(20, bh); }
                float k = Math.Min((float)bw / c.SrcW, (float)bh / c.SrcH);
                k = Math.Min(k, 1.0f);   // jangan memperbesar jendela kecil melewati ukuran aslinya
                int tw = Math.Max(1, (int)(c.SrcW * k)), th = Math.Max(1, (int)(c.SrcH * k));
                int bx = c.Cell.X + (c.Cell.Width - tw) / 2;
                int by = c.Cell.Y + pad + (bh - th) / 2;
                c.Box = new Rectangle(bx, by, tw, th);
                c.TitleR = new Rectangle(c.Cell.X + pad, c.Box.Bottom + (int)(8 * S), c.Cell.Width - pad * 2, titleH);
            }
            UpdateThumbs(255);
        }

        void UpdateThumbs(byte alpha)
        {
            foreach (Card c in cards)
            {
                if (c.Thumb == IntPtr.Zero) continue;
                bool shown = view.Contains(c);
                Native.DWM_THUMBNAIL_PROPERTIES p = new Native.DWM_THUMBNAIL_PROPERTIES();
                p.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_OPACITY | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_SOURCECLIENTAREAONLY;
                p.rcDestination.Left = c.Box.Left; p.rcDestination.Top = c.Box.Top;
                p.rcDestination.Right = c.Box.Right; p.rcDestination.Bottom = c.Box.Bottom;
                p.opacity = alpha; p.fVisible = shown; p.fSourceClientAreaOnly = false;
                if (Native.DwmUpdateThumbnailProperties(c.Thumb, ref p) != 0)
                {   // jendela sumber sudah tertutup
                    Native.DwmUnregisterThumbnail(c.Thumb); c.Thumb = IntPtr.Zero; c.Minimized = true;
                }
            }
        }

        void FadeStep()
        {
            float t = Math.Min(1f, clock.ElapsedMilliseconds / 150f);
            float e = 1f - (1f - t) * (1f - t);   // keluar-lambat
            if (closing) e = 1f - t;
            Opacity = Math.Max(0.0, Math.Min(1.0, e));
            if (t >= 1f)
            {
                fade.Stop();
                if (closing) { Close(); return; }
                Opacity = 1;
            }
        }

        public void CloseNow()
        {
            if (closing || IsDisposed) return;
            closing = true;
            clock.Restart();
            fade.Start();   // memudar 150 ms lalu Close()
        }

        // ---------- gambar ----------

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.ClearTypeGridFit;
            using (SolidBrush white = new SolidBrush(Color.FromArgb(235, 255, 255, 255)))
            using (SolidBrush dim = new SolidBrush(Color.FromArgb(150, 255, 255, 255)))
            using (StringFormat mid = new StringFormat(StringFormatFlags.NoWrap))
            using (StringFormat one = new StringFormat(StringFormatFlags.NoWrap))
            {
                mid.Alignment = StringAlignment.Center; mid.LineAlignment = StringAlignment.Center; mid.Trimming = StringTrimming.EllipsisCharacter;
                one.Alignment = StringAlignment.Center; one.LineAlignment = StringAlignment.Center; one.Trimming = StringTrimming.EllipsisCharacter;
                string head = switcher ? (filter.Length == 0 ? "Ketik untuk mencari jendela" : "Cari: " + filter + "\u258F") : appOnly ? "Jendela app ini" : "Semua jendela";
                g.DrawString(head, hintFont, switcher && filter.Length > 0 ? white : dim, new RectangleF(0, 22 * S, ClientSize.Width, 30 * S), mid);
                if (view.Count == 0) g.DrawString("Tidak ada jendela yang cocok", hintFont, dim, new RectangleF(0, ClientSize.Height / 2f - 15 * S, ClientSize.Width, 30 * S), mid);
                if (hot >= 0 && ringValid && hot < view.Count)
                    using (GraphicsPath p = Round(Rectangle.Round(ringCur), 12 * S))
                    {   // satu sorotan yang bergeser antar kartu
                        using (SolidBrush hb = new SolidBrush(Color.FromArgb(40, 255, 255, 255))) g.FillPath(hb, p);
                        using (Pen ring = new Pen(Theme.Accent, Math.Max(2f, 3 * S))) g.DrawPath(ring, p);
                    }
                for (int i = 0; i < view.Count; i++)
                {
                    Card c = view[i];
                    if (c.Thumb == IntPtr.Zero)
                    {   // diminimalkan: kartu pengganti
                        using (GraphicsPath p = Round(c.Box, 8 * S))
                        {
                            using (SolidBrush fb = new SolidBrush(Color.FromArgb(44, 255, 255, 255))) g.FillPath(fb, p);
                            using (Pen bp = new Pen(Color.FromArgb(60, 255, 255, 255), Math.Max(1f, S))) g.DrawPath(bp, p);
                        }
                        g.DrawString("Diminimalkan", titleFont, dim, c.Box, mid);
                    }
                    g.DrawString((c.Title.Length == 0 ? "(tanpa judul)" : c.Title) + (switcher && c.Exe.Length > 0 ? "  \u00B7  " + c.Exe : ""), titleFont, white, c.TitleR, one);
                }
            }
        }

        static GraphicsPath Round(Rectangle r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = Math.Min(rad * 2, Math.Min(r.Width, r.Height));
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        // ---------- interaksi ----------

        int HitCard(Point pt)
        {
            for (int i = 0; i < view.Count; i++)
            {
                Rectangle halo = Rectangle.Inflate(view[i].Box, (int)(10 * S), (int)(10 * S));
                halo.Height += (int)(34 * S);
                if (halo.Contains(pt)) return i;
            }
            return -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (closing) return;
            // Hover hanya berlaku setelah mouse benar-benar digeser: gerakan kecil (jari menyentuh touchpad) atau jendela yang baru muncul
            // di bawah kursor tidak boleh menimpa pilihan awal atau pilihan hasil geseran/panah.
            if (!mouseActive)
            {
                if (Math.Abs(e.X - lastMouse.X) + Math.Abs(e.Y - lastMouse.Y) < 8) return;
                mouseActive = true;
            }
            int h = HitCard(e.Location);
            Cursor = h >= 0 ? Cursors.Hand : Cursors.Default;
            if (h >= 0 && h != hot) SetHot(h);   // kursor di area kosong: pilihan tetap, tidak dihapus
        }

        Point lastMouse;
        bool mouseActive;

        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e);
            if (closing) return;
            int h = HitCard(e.Location);
            if (e.Button == MouseButtons.Left && h >= 0) Pick(h);
            else CloseNow();   // klik di luar kartu = tutup
        }

        void Pick(int i)
        {
            if (i < 0 || i >= view.Count) return;
            IntPtr target = view[i].Hwnd;
            Hide();   // langsung hilang: aktivasi tidak menunggu animasi
            Close();
            WindowTracker.Activate(target);
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (closing) return true;
            int n = view.Count;
            if (n == 0 && keyData != Keys.Escape && keyData != Keys.Back) return switcher ? base.ProcessCmdKey(ref msg, keyData) : true;
            switch (keyData)
            {
                case Keys.Escape: EscPressed(); return true;
                case Keys.Back: if (switcher && filter.Length > 0) { filter = filter.Substring(0, filter.Length - 1); ApplyFilter(); } return true;
                case Keys.Enter: if (hot >= 0) Pick(hot); else if (n == 1) Pick(0); return true;
                case Keys.Space: if (switcher) return base.ProcessCmdKey(ref msg, keyData); if (hot >= 0) Pick(hot); return true;
                case Keys.Right: case Keys.Tab: SetHot(hot < 0 ? 0 : (hot + 1) % n); return true;
                case Keys.Left: case Keys.Shift | Keys.Tab: SetHot(hot < 0 ? n - 1 : (hot - 1 + n) % n); return true;
                case Keys.Down: SetHot(hot < 0 ? 0 : Math.Min(n - 1, hot + RowLen())); return true;
                case Keys.Up: SetHot(hot < 0 ? 0 : Math.Max(0, hot - RowLen())); return true;
            }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        Rectangle Halo(Card c)
        {
            Rectangle halo = Rectangle.Inflate(c.Box, (int)(10 * S), (int)(10 * S));
            halo.Height += (int)(34 * S);
            return halo;
        }

        // Pilihan berpindah: sorotan bergeser halus (snap = tanpa animasi, mis. setelah tata letak berubah).
        void SetHot(int i, bool snap)
        {
            hot = i;
            if (i < 0 || i >= view.Count) { ringValid = false; slide.Stop(); Invalidate(); return; }
            ringTo = Halo(view[i]);
            if (!ringValid || snap) { ringCur = ringTo; ringValid = true; slide.Stop(); }
            else slide.Start();
            Invalidate();
        }

        void SetHot(int i) { SetHot(i, false); }

        void SlideStep()
        {
            float k = 1f - (float)Math.Exp(-slide.Dt * 18f);   // pendekatan eksponensial: cepat di awal, lembut di akhir
            ringCur = new RectangleF(ringCur.X + (ringTo.X - ringCur.X) * k, ringCur.Y + (ringTo.Y - ringCur.Y) * k,
                                     ringCur.Width + (ringTo.Width - ringCur.Width) * k, ringCur.Height + (ringTo.Height - ringCur.Height) * k);
            if (Math.Abs(ringTo.X - ringCur.X) < 0.5f && Math.Abs(ringTo.Y - ringCur.Y) < 0.5f && Math.Abs(ringTo.Width - ringCur.Width) < 0.5f) { ringCur = ringTo; slide.Stop(); }
            Invalidate();
        }

        // Roda mouse atau geseran dua jari di touchpad: pilihan bergeser ke kartu berikutnya/sebelumnya (tanpa memantau input global:
        // pesan ini hanya diterima jendela ini selagi terbuka dan kursor di atasnya).
        void Nudge(ref int acc, int delta, int sign)
        {
            acc += delta * sign;
            int steps = acc / 40;   // touchpad mengirim langkah kecil: satu kartu per ~40 satuan
            if (steps == 0 || view.Count == 0 || closing) return;
            acc -= steps * 40;
            steps = Math.Max(-3, Math.Min(3, steps));
            int n = view.Count;
            int to = hot < 0 ? (steps > 0 ? 0 : n - 1) : Math.Max(0, Math.Min(n - 1, hot + steps));
            SetHot(to);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e);
            Nudge(ref accV, e.Delta, -1);   // roda ke atas = kartu sebelumnya
        }

        // Esc: di pengalih, pertama menghapus teks cari, baru menutup.
        void EscPressed()
        {
            if (switcher && filter.Length > 0) { filter = ""; ApplyFilter(); }
            else CloseNow();
        }

        // Ketik untuk mencari (hanya di pengalih, hanya saat jendelanya sendiri memegang fokus: bukan penangkapan ketikan global).
        protected override void OnKeyPress(KeyPressEventArgs e)
        {
            base.OnKeyPress(e);
            if (!switcher || closing || char.IsControl(e.KeyChar) || filter.Length >= 40) return;
            filter += e.KeyChar;
            e.Handled = true;
            ApplyFilter();
        }

        void ApplyFilter()
        {
            view = cards.FindAll(delegate (Card c)
            {
                return filter.Length == 0
                    || c.Title.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0
                    || c.Exe.IndexOf(filter, StringComparison.CurrentCultureIgnoreCase) >= 0;
            });
            int nh = filter.Length > 0 && view.Count > 0 ? 0 : (view.Count > 1 ? 1 : (view.Count == 1 ? 0 : -1));
            LayoutCards();
            SetHot(nh, true);
        }

        int RowLen()
        {
            if (view.Count < 2) return 1;
            int y0 = view[0].Cell.Y, k = 1;
            while (k < view.Count && view[k].Cell.Y == y0) k++;
            return k;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == EscId) { EscPressed(); return; }
            if (m.Msg == 0x020E) { Nudge(ref accH, (short)((m.WParam.ToInt64() >> 16) & 0xFFFF), 1); m.Result = IntPtr.Zero; return; }   // WM_MOUSEHWHEEL: geser ke kanan = kartu berikutnya   // WM_HOTKEY: Esc walau fokus belum sampai
            if (m.Msg == 0x0006) { if ((m.WParam.ToInt32() & 0xFFFF) != 0) everActive = true; }   // WM_ACTIVATE
            base.WndProc(ref m);
        }

        protected override void OnDeactivate(EventArgs e)
        {
            base.OnDeactivate(e);
            // Fokus diambil jendela lain: tutup. Abaikan sebelum sempat aktif / beberapa saat awal.
            if (everActive && !closing && unchecked(Environment.TickCount - openedAt) > 400) CloseNow();
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= 0x80;   // WS_EX_TOOLWINDOW: tidak muncul di Alt+Tab / taskbar
                return cp;
            }
        }

        protected override void OnFormClosed(FormClosedEventArgs e)
        {
            Cleanup();
            base.OnFormClosed(e);
        }

        void Cleanup()
        {
            foreach (Card c in cards)
                if (c.Thumb != IntPtr.Zero) { try { Native.DwmUnregisterThumbnail(c.Thumb); } catch { } c.Thumb = IntPtr.Zero; }
            if (escGrabbed && IsHandleCreated) { Native.UnregisterHotKey(Handle, EscId); escGrabbed = false; }
            fade.Stop(); slide.Stop();
            if (current == this) current = null;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                Cleanup();
                fade.Dispose(); slide.Dispose();
                if (titleFont != null) titleFont.Dispose();
                if (hintFont != null) hintFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
