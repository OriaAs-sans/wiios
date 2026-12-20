using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Pratinjau jendela saat kursor diam di atas ikon Dock (gambar langsung dari DWM, seperti thumbnail taskbar).
    // Hanya MEMBACA gambar jendela lain lewat DwmRegisterThumbnail ke jendela milik wiios sendiri: tanpa injeksi.
    // Timer hanya hidup sebentar (jeda 400 ms, toleransi 250 ms, buang jendela 30 dtk); saat diam tidak ada yang berjalan.
    internal static class DockPreview
    {
        const int DwellMs = 400, GraceMs = 250, DisposeMs = 30000;

        static Dock dock;
        static PreviewForm form;
        static Timer dwell, grace, disposeT;
        static string dwellKey, shownKey, suppressed;
        static Rectangle anchor;

        public static bool Showing { get { return shownKey != null && form != null && !form.IsDisposed; } }

        // Pratinjau tampil untuk Dock ini (Dock di monitor lain tetap boleh sembunyi otomatis & menampilkan label).
        public static bool ShowingFor(Dock d) { return d != null && dock == d && Showing; }

        // Dock lain (monitor lain) yang kini dilacak: pratinjau Dock lama ditutup dulu supaya Dock itu digambar ulang.
        static void Use(Dock d)
        {
            if (d == dock) return;
            StopDwell(); dwellKey = null;
            if (Showing) Close(false); else StopGrace();
            suppressed = null;
            dock = d;
        }

        // Dock dibuang (monitor dicabut / "Di semua monitor" dimatikan): jangan simpan rujukan ke Dock mati.
        internal static void Forget(Dock d)
        {
            if (d == null || d != dock) return;
            Close(false);
            dock = null;
        }

        static bool Same(string a, string b) { return a != null && b != null && string.Equals(a, b, StringComparison.OrdinalIgnoreCase); }

        // Dipanggil Dock setiap kursor bergerak di atasnya atau keluar darinya.
        public static void Track(Dock d)
        {
            try
            {
                Use(d);
                if (Showing) form.Prune();   // buang kartu jendela yang sudah tertutup
                if (!Settings.DockPreview) { StopDwell(); if (Showing) Close(false); return; }
                bool blocked;
                string key = d.PreviewKeyAtCursor(out blocked);
                if (blocked) { StopDwell(); if (Showing) Close(false); return; }
                if (key == null)
                {
                    suppressed = null; dwellKey = null; StopDwell();
                    if (Showing) StartGrace();
                    return;
                }
                if (Same(key, suppressed)) { StopDwell(); if (Showing && !Same(key, shownKey)) StartGrace(); return; }
                suppressed = null;
                if (Showing)
                {   // pratinjau sudah terbuka: pindah ke app lain langsung, tanpa jeda lagi
                    StopGrace();
                    if (!Same(key, shownKey)) Show(key);
                    return;
                }
                if (!Same(key, dwellKey))
                {
                    dwellKey = key;
                    if (dwell == null)
                    {
                        dwell = new Timer(); dwell.Interval = DwellMs;
                        dwell.Tick += delegate { dwell.Stop(); DwellDone(); };
                    }
                    dwell.Stop(); dwell.Start();
                }
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // Klik di Dock: tutup pratinjau, dan jangan muncul lagi untuk ikon ini sampai kursor pindah ikon.
        public static void Suppress(Dock d)
        {
            try
            {
                Use(d);
                bool blocked;
                string key = d.PreviewKeyAtCursor(out blocked);
                StopDwell(); dwellKey = null;
                if (Showing) Close(false);
                suppressed = key ?? suppressed;
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void DwellDone()
        {
            try
            {
                if (!Settings.DockPreview || dock == null || dock.IsDisposed) return;
                bool blocked;
                string key = dock.PreviewKeyAtCursor(out blocked);
                if (blocked || key == null || !Same(key, dwellKey) || Same(key, suppressed)) return;
                Show(key);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void Show(string key)
        {
            DockItem it = dock.PreviewItem(key);
            if (it == null) { if (Showing) Close(false); return; }
            List<IntPtr> wins = it.Windows.Where(Native.IsWindow).ToList();
            Rectangle a = dock.PreviewAnchor(key);
            if (wins.Count == 0 || a.IsEmpty) { if (Showing) Close(false); return; }
            if (disposeT != null) disposeT.Stop();
            if (form == null || form.IsDisposed) form = new PreviewForm();
            anchor = a;
            shownKey = key;
            StopGrace(); StopDwell();
            if (!form.Open(it, wins, anchor)) { Close(false); return; }
            dock.Redraw();   // label nama app disembunyikan selama pratinjau tampil
        }

        // dismissed = ditutup oleh pengguna (Esc, klik di luar, pilih jendela): jangan langsung muncul lagi di ikon yang sama.
        public static void Close(bool dismissed)
        {
            try
            {
                StopGrace(); StopDwell(); dwellKey = null;
                if (!Showing) { shownKey = null; return; }
                if (dismissed) suppressed = shownKey;
                shownKey = null;
                form.HideNow();
                if (disposeT == null)
                {
                    disposeT = new Timer(); disposeT.Interval = DisposeMs;
                    disposeT.Tick += delegate
                    {
                        disposeT.Stop();
                        if (!Showing && form != null && !form.IsDisposed) { form.Dispose(); form = null; }
                    };
                }
                disposeT.Stop(); disposeT.Start();
                if (dock != null && !dock.IsDisposed) { dock.Redraw(); dock.MarkLayoutDirty(); }
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        public static void Close() { Close(false); }

        // Kursor masuk/keluar jendela pratinjau.
        internal static void InPopup() { StopGrace(); }
        internal static void LeftPopup() { if (Showing) StartGrace(); }

        internal static Bitmap Icon()
        {
            if (dock == null || dock.IsDisposed || shownKey == null) return null;
            DockItem it = dock.PreviewItem(shownKey);
            return it == null ? null : it.Icon;
        }

        internal static string AppName()
        {
            if (dock == null || dock.IsDisposed || shownKey == null) return "";
            DockItem it = dock.PreviewItem(shownKey);
            return it == null || it.Name == null ? "" : it.Name;
        }

        internal static Rectangle Anchor { get { return anchor; } }

        // Ada jendela yang ditutup / dipilih dari pratinjau: Dock membaca ulang daftar jendela.
        internal static void WindowsChanged() { if (dock != null && !dock.IsDisposed) dock.MarkDirty(); }

        static void StartGrace()
        {
            if (grace == null)
            {
                grace = new Timer(); grace.Interval = GraceMs;
                grace.Tick += delegate
                {
                    grace.Stop();
                    try
                    {
                        if (!Showing) return;
                        form.Prune();
                        if (!Showing) return;
                        Point c = Cursor.Position;
                        if (form.Visible && form.Bounds.Contains(c)) return;
                        bool blocked = true;
                        string key = dock != null && !dock.IsDisposed ? dock.PreviewKeyAtCursor(out blocked) : null;
                        if (blocked || !Settings.DockPreview) { Close(false); return; }
                        if (key != null && Same(key, shownKey)) return;
                        if (key != null && !Same(key, suppressed)) { Show(key); return; }
                        Close(false);
                    }
                    catch (Exception ex) { Program.Log(ex); }
                };
            }
            if (!grace.Enabled) grace.Start();
        }

        static void StopGrace() { if (grace != null) grace.Stop(); }
        static void StopDwell() { if (dwell != null) dwell.Stop(); }

        // ---------- jendela pratinjau ----------

        // Jendela biasa (BUKAN layered): thumbnail DWM tidak tampil di jendela UpdateLayeredWindow.
        sealed class PreviewForm : Form
        {
            sealed class Card
            {
                public IntPtr Hwnd, Thumb;
                public string Title;
                public bool Minimized;
                public int SrcW, SrcH;
                public RectangleF R, Box, TitleR, CloseR;
            }

            [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int val, int size);
            [DllImport("user32.dll", EntryPoint = "SetWindowLongW")] static extern int SetWindowLong(IntPtr h, int idx, int val);

            const int EscId = 0x7E5D;
            // ukuran dalam DIP
            const float Pad = 10f, Gap = 8f, CardPad = 8f, BoxW = 200f, TitleH = 22f, CloseSz = 18f, IconSz = 16f;
            const int MaxCards = 5;

            readonly List<Card> cards = new List<Card>();
            float S = 1f, boxH = 120f;
            int hot = -1, down = -1;
            bool hotClose, downClose, escGrabbed;
            MouseButtons downBtn;
            Font font, smallFont;
            float fontScale;
            // Muncul: 120 ms OutCubic, memudar masuk sambil naik 8 DIP. Tutup: 80 ms memudar keluar.
            // Selama bergerak jendela dibuat layered (SetLayeredWindowAttributes) dan thumbnail DWM ikut memudar
            // lewat opasitasnya; setelah diam jendela kembali biasa. VTimer hanya hidup selama animasi.
            readonly VTimer fx = new VTimer();
            float fxMs, fxFrom, vis = 1f;
            bool fxOut;
            Rectangle home;            // posisi akhir jendela (tanpa geser animasi)
            byte thumbAlpha = 255;
            const float InMs = 120f, OutMs = 80f, RiseDip = 8f;
            static readonly StringFormat TitleFmt = MakeFmt(false), CenterFmt = MakeFmt(true);
            static StringFormat MakeFmt(bool center)
            {
                StringFormat f = new StringFormat(StringFormatFlags.NoWrap);
                f.Trimming = StringTrimming.EllipsisCharacter;
                if (center) f.Alignment = StringAlignment.Center; else f.LineAlignment = StringAlignment.Center;
                return f;
            }

            public PreviewForm()
            {
                FormBorderStyle = FormBorderStyle.None;
                ShowInTaskbar = false;
                StartPosition = FormStartPosition.Manual;
                Text = "";
                SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.UserPaint | ControlStyles.ResizeRedraw, true);
                fx.Tick += delegate { try { FxStep(); } catch (Exception ex) { fx.Stop(); Program.Log(ex); } };
            }

            void SetLayered(bool on, byte alpha)
            {
                if (!IsHandleCreated) return;
                int ex = Native.GetWindowLong(Handle, Native.GWL_EXSTYLE);
                bool has = (ex & Native.WS_EX_LAYERED) != 0;
                if (on)
                {
                    if (!has) SetWindowLong(Handle, Native.GWL_EXSTYLE, ex | Native.WS_EX_LAYERED);
                    Native.SetLayeredWindowAttributes(Handle, 0, alpha, 2);   // LWA_ALPHA
                    if (!has && Visible) { Invalidate(); Update(); }
                }
                else if (has)
                {
                    SetWindowLong(Handle, Native.GWL_EXSTYLE, ex & ~Native.WS_EX_LAYERED);
                    if (Visible) { Invalidate(); Update(); }   // isi harus digambar ulang setelah layered dilepas
                }
            }

            void ApplyFx()
            {
                float e = Math.Max(0f, Math.Min(1f, vis));
                byte a = (byte)(255 * e);
                Native.SetLayeredWindowAttributes(Handle, 0, a, 2);
                thumbAlpha = a;
                UpdateThumbs();
                int y = home.Y + (fxOut ? 0 : (int)Math.Round(RiseDip * S * (1f - e)));
                if (Top != y || Left != home.X)
                    Native.SetWindowPos(Handle, IntPtr.Zero, home.X, y, 0, 0, 0x0001 | 0x0004 | 0x0010);   // NOSIZE|NOZORDER|NOACTIVATE
            }

            void FxStep()
            {
                fxMs += fx.DtMs;
                bool done;
                if (fxOut)
                {
                    float t = Math.Min(1f, fxMs / OutMs);
                    vis = fxFrom * (1f - t * t);
                    done = t >= 1f;
                }
                else
                {
                    float t = Math.Min(1f, fxMs / InMs), u = 1f - t;
                    vis = fxFrom + (1f - fxFrom) * (1f - u * u * u);
                    done = t >= 1f;
                }
                if (!done) { ApplyFx(); return; }
                fx.Stop();
                if (fxOut) { FinishHide(); return; }
                vis = 1f;
                ApplyFx();
                SetLayered(false, 255);
            }

            void FinishHide()
            {
                fxOut = false;
                UnregisterAll();
                cards.Clear();
                hot = -1; down = -1;
                if (Visible) Hide();
                SetLayered(false, 255);
                thumbAlpha = 255;
                vis = 1f;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE | Native.WS_EX_TOPMOST;
                    cp.ClassStyle |= 0x20000;   // CS_DROPSHADOW
                    return cp;
                }
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                ApplyDwmLook();
            }

            void ApplyDwmLook()
            {
                try
                {
                    int round = 2;   // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND (Windows 11; diabaikan di Windows 10)
                    DwmSetWindowAttribute(Handle, 33, ref round, 4);
                    int dark = Theme.Dark ? 1 : 0;   // DWMWA_USE_IMMERSIVE_DARK_MODE: garis tepi DWM ikut tema
                    DwmSetWindowAttribute(Handle, 20, ref dark, 4);
                }
                catch { }
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == Native.WM_MOUSEACTIVATE) { m.Result = (IntPtr)3; return; }   // MA_NOACTIVATE
                // Pindah ke monitor ber-DPI lain: ukuran sudah dihitung untuk DPI monitor tujuan (Open), jadi jangan biarkan
                // WinForms mengubah ukuran jendela lagi ke "ukuran saran" Windows.
                if (m.Msg == Native.WM_DPICHANGED) { m.Result = IntPtr.Zero; return; }
                if (m.Msg == 0x0312 && m.WParam.ToInt32() == EscId) { DockPreview.Close(true); return; }   // WM_HOTKEY (Esc)
                base.WndProc(ref m);
            }

            static Color PanelBg { get { return Theme.Dark ? Color.FromArgb(255, 40, 40, 44) : Color.FromArgb(255, 243, 243, 245); } }
            static Color BoxBg { get { return Theme.Dark ? Color.FromArgb(255, 30, 30, 33) : Color.FromArgb(255, 226, 226, 230); } }
            static Color Muted { get { return Theme.Dark ? Color.FromArgb(160, 255, 255, 255) : Color.FromArgb(150, 0, 0, 0); } }

            // Buka/ganti isi pratinjau. false bila tidak ada yang bisa ditampilkan.
            public bool Open(DockItem it, List<IntPtr> wins, Rectangle a)
            {
                IntPtr h = Handle;   // jendela dibuat (belum tampil) supaya DPI & thumbnail bisa dipakai
                // DPI monitor tempat ikon berada (jendela ini bisa masih di monitor lain dari pratinjau sebelumnya)
                float k = Monitors.Scale(a);
                if (k > 0) S = k;
                else
                {
                    uint dpi = 96;
                    try { dpi = Native.GetDpiForWindow(h); } catch { }
                    S = (dpi == 0 ? 96 : dpi) / 96f;
                }
                ApplyDwmLook();   // tema bisa berubah sejak jendela dibuat
                bool animateIn = !Visible || fxOut;   // baru muncul (atau sedang memudar keluar): animasi masuk
                UnregisterAll();
                cards.Clear();
                hot = -1; down = -1; hotClose = false;
                Rectangle scr = Screen.FromRectangle(a).Bounds;
                int fit = (int)((scr.Width / S - Pad * 2 - 16) / (BoxW + CardPad * 2 + Gap));
                int max = Math.Max(1, Math.Min(MaxCards, fit));
                foreach (IntPtr w in wins)
                {
                    if (cards.Count >= max) break;
                    Card c = new Card();
                    c.Hwnd = w;
                    c.Title = WindowTracker.Title(w);
                    if (c.Title.Length == 0) c.Title = it.Name ?? "";
                    c.Minimized = Native.IsIconic(w);
                    if (!c.Minimized)
                    {
                        IntPtr t;
                        if (Native.DwmRegisterThumbnail(h, w, out t) == 0 && t != IntPtr.Zero)
                        {
                            Native.SIZE sz;
                            if (Native.DwmQueryThumbnailSourceSize(t, out sz) == 0 && sz.cx > 0 && sz.cy > 0) { c.Thumb = t; c.SrcW = sz.cx; c.SrcH = sz.cy; }
                            else Native.DwmUnregisterThumbnail(t);
                        }
                    }
                    if (c.Thumb == IntPtr.Zero)
                    {   // diminimalkan / gagal: kartu pengganti dengan rasio ukuran jendela normalnya
                        c.Minimized = true;
                        Native.WINDOWPLACEMENT wp = new Native.WINDOWPLACEMENT();
                        wp.length = Marshal.SizeOf(typeof(Native.WINDOWPLACEMENT));
                        if (Native.GetWindowPlacement(w, ref wp)) { c.SrcW = wp.rcNormal.Right - wp.rcNormal.Left; c.SrcH = wp.rcNormal.Bottom - wp.rcNormal.Top; }
                        if (c.SrcW <= 0 || c.SrcH <= 0) { c.SrcW = 16; c.SrcH = 10; }
                    }
                    cards.Add(c);
                }
                if (cards.Count == 0) { if (fxOut) { fx.Stop(); FinishHide(); } return false; }
                if (animateIn)
                {
                    fxFrom = Visible && fxOut ? Math.Max(0f, Math.Min(1f, vis)) : 0f;
                    vis = fxFrom;
                    fxOut = false;
                    fxMs = 0;
                    thumbAlpha = (byte)(255 * vis);
                    SetLayered(true, thumbAlpha);
                }
                LayoutAndPlace(a);
                if (!Visible) Show();
                Native.SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x0040);   // TOPMOST, NOSIZE|NOMOVE|NOACTIVATE|SHOWWINDOW
                if (animateIn) { ApplyFx(); fx.Start(); }
                else UpdateThumbs();
                Invalidate();
                return true;
            }

            void LayoutAndPlace(Rectangle a)
            {
                float mh = 0;
                foreach (Card c in cards) mh = Math.Max(mh, BoxW * c.SrcH / c.SrcW);
                boxH = Math.Max(90f, Math.Min(150f, mh));
                float cardW = BoxW + CardPad * 2, cardH = CardPad + boxH + 6 + TitleH + 4;
                for (int i = 0; i < cards.Count; i++)
                {
                    Card c = cards[i];
                    float x = Pad + i * (cardW + Gap), y = Pad;
                    c.R = Sc(new RectangleF(x, y, cardW, cardH));
                    c.Box = Sc(new RectangleF(x + CardPad, y + CardPad, BoxW, boxH));
                    c.TitleR = Sc(new RectangleF(x + CardPad, y + CardPad + boxH + 6, BoxW, TitleH));
                    c.CloseR = Sc(new RectangleF(x + CardPad + BoxW - CloseSz, y + CardPad + boxH + 6 + (TitleH - CloseSz) / 2f, CloseSz, CloseSz));
                }
                int w = (int)Math.Ceiling((Pad * 2 + cards.Count * cardW + (cards.Count - 1) * Gap) * S);
                int hh = (int)Math.Ceiling((Pad * 2 + cardH) * S);
                Rectangle scr = Screen.FromRectangle(a).Bounds;
                int px = a.X + a.Width / 2 - w / 2;
                px = Math.Max(scr.Left + (int)(8 * S), Math.Min(scr.Right - w - (int)(8 * S), px));
                int py = a.Y - (int)(10 * S) - hh;
                if (py < scr.Top) py = scr.Top;
                home = new Rectangle(px, py, w, hh);
                int dy = fx.Enabled && !fxOut ? (int)Math.Round(RiseDip * S * (1f - Math.Max(0f, Math.Min(1f, vis)))) : 0;
                Bounds = new Rectangle(px, py + dy, w, hh);
            }

            RectangleF Sc(RectangleF r) { return new RectangleF(r.X * S, r.Y * S, r.Width * S, r.Height * S); }

            // Thumbnail dipasang di kotak kartu, rasio jendela dipertahankan (di tengah kotak).
            void UpdateThumbs()
            {
                foreach (Card c in cards)
                {
                    if (c.Thumb == IntPtr.Zero) continue;
                    float k = Math.Min(c.Box.Width / c.SrcW, c.Box.Height / c.SrcH);
                    float tw = c.SrcW * k, th = c.SrcH * k;
                    float tx = c.Box.X + (c.Box.Width - tw) / 2f, ty = c.Box.Y + (c.Box.Height - th) / 2f;
                    Native.DWM_THUMBNAIL_PROPERTIES p = new Native.DWM_THUMBNAIL_PROPERTIES();
                    p.dwFlags = Native.DWM_TNP_RECTDESTINATION | Native.DWM_TNP_OPACITY | Native.DWM_TNP_VISIBLE | Native.DWM_TNP_SOURCECLIENTAREAONLY;
                    p.rcDestination.Left = (int)Math.Round(tx); p.rcDestination.Top = (int)Math.Round(ty);
                    p.rcDestination.Right = (int)Math.Round(tx + tw); p.rcDestination.Bottom = (int)Math.Round(ty + th);
                    p.opacity = thumbAlpha; p.fVisible = true; p.fSourceClientAreaOnly = false;
                    if (Native.DwmUpdateThumbnailProperties(c.Thumb, ref p) != 0)
                    {   // jendela sumber sudah tertutup
                        Native.DwmUnregisterThumbnail(c.Thumb); c.Thumb = IntPtr.Zero; c.Minimized = true;
                    }
                }
            }

            void UnregisterAll()
            {
                foreach (Card c in cards)
                    if (c.Thumb != IntPtr.Zero) { try { Native.DwmUnregisterThumbnail(c.Thumb); } catch { } c.Thumb = IntPtr.Zero; }
            }

            // Esc hanya ditangkap selama kursor di atas pratinjau, supaya tidak menelan Esc app aktif.
            void GrabEsc()
            {
                if (!escGrabbed && IsHandleCreated) escGrabbed = Native.RegisterHotKey(Handle, EscId, 0x4000 /* MOD_NOREPEAT */, 0x1B);
            }

            void ReleaseEsc()
            {
                if (escGrabbed && IsHandleCreated) Native.UnregisterHotKey(Handle, EscId);
                escGrabbed = false;
            }

            // Tutup dengan memudar 80 ms; kartu & thumbnail tetap sampai selesai (lihat FinishHide).
            public void HideNow()
            {
                ReleaseEsc();
                if (!Visible || !IsHandleCreated) { fx.Stop(); FinishHide(); return; }
                if (fxOut) return;
                hot = -1; down = -1; hotClose = false;
                fxFrom = fx.Enabled ? Math.Max(0f, Math.Min(1f, vis)) : 1f;
                vis = fxFrom;
                fxOut = true;
                fxMs = 0;
                SetLayered(true, (byte)(255 * vis));
                Invalidate();
                fx.Start();
            }

            protected override void Dispose(bool disposing)
            {
                try
                {
                    fx.Dispose();
                    UnregisterAll();
                    if (escGrabbed && IsHandleCreated) Native.UnregisterHotKey(Handle, EscId);
                    escGrabbed = false;
                    if (disposing)
                    {
                        if (font != null) { font.Dispose(); font = null; }
                        if (smallFont != null) { smallFont.Dispose(); smallFont = null; }
                    }
                }
                catch { }
                base.Dispose(disposing);
            }

            // ---------- gambar ----------

            protected override void OnPaintBackground(PaintEventArgs e) { }

            protected override void OnPaint(PaintEventArgs e)
            {
                try { Paint2(e.Graphics); }
                catch (Exception ex) { Program.Log(ex); }
            }

            void Paint2(Graphics g)
            {
                if (font == null || fontScale != S)
                {
                    if (font != null) font.Dispose();
                    if (smallFont != null) smallFont.Dispose();
                    font = new Font("Segoe UI", 12f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                    smallFont = new Font("Segoe UI", 11f * S, FontStyle.Regular, GraphicsUnit.Pixel);
                    fontScale = S;
                }
                g.Clear(PanelBg);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;
                Bitmap icon = null;
                try { icon = DockPreview.Icon(); if (icon != null && icon.Width <= 0) icon = null; } catch { icon = null; }
                for (int i = 0; i < cards.Count; i++)
                {
                    Card c = cards[i];
                    if (i == hot)
                        using (GraphicsPath p = Round(c.R, 9 * S))
                        using (SolidBrush b = new SolidBrush(i == down && !downClose ? Theme.Pressed : Theme.Hover)) g.FillPath(b, p);
                    using (GraphicsPath p = Round(c.Box, 6 * S))
                    using (SolidBrush b = new SolidBrush(BoxBg)) g.FillPath(b, p);   // tertutup thumbnail DWM bila ada
                    if (c.Thumb == IntPtr.Zero) DrawPlaceholder(g, c, icon);

                    // baris judul: ikon kecil + judul (dipotong "…"), tombol × saat kartu disorot
                    float tx = c.TitleR.X;
                    if (icon != null)
                    {
                        float isz = IconSz * S;
                        try { g.DrawImage(icon, new RectangleF(tx, c.TitleR.Y + (c.TitleR.Height - isz) / 2f, isz, isz)); } catch { }
                        tx += isz + 5 * S;
                    }
                    float right = c.CloseR.X - 4 * S;
                    RectangleF tr = new RectangleF(tx, c.TitleR.Y, Math.Max(1f, right - tx), c.TitleR.Height);
                    using (SolidBrush tb = new SolidBrush(Theme.Text))
                        g.DrawString(c.Title, font, tb, tr, TitleFmt);
                    if (i == hot) DrawClose(g, c, hotClose);
                }
            }

            void DrawPlaceholder(Graphics g, Card c, Bitmap icon)
            {
                float isz = Math.Min(48f * S, c.Box.Height * 0.45f);
                float cx = c.Box.X + c.Box.Width / 2f;
                float top = c.Box.Y + (c.Box.Height - isz - 20 * S) / 2f;
                if (icon != null)
                    try { g.DrawImage(icon, new RectangleF(cx - isz / 2f, top, isz, isz)); } catch { }
                using (SolidBrush tb = new SolidBrush(Muted))
                    g.DrawString("Diminimalkan", smallFont, tb, new RectangleF(c.Box.X, top + isz + 4 * S, c.Box.Width, 18 * S), CenterFmt);
            }

            void DrawClose(Graphics g, Card c, bool hover)
            {
                RectangleF r = c.CloseR;
                if (hover)
                    using (SolidBrush b = new SolidBrush(Color.FromArgb(230, 232, 72, 60))) g.FillEllipse(b, r);
                else
                    using (SolidBrush b = new SolidBrush(Theme.Hover)) g.FillEllipse(b, r);
                float k = r.Width * 0.28f;
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f;
                using (Pen pen = new Pen(hover ? Color.White : Theme.Text, Math.Max(1.2f, 1.4f * S)))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    g.DrawLine(pen, cx - k, cy - k, cx + k, cy + k);
                    g.DrawLine(pen, cx - k, cy + k, cx + k, cy - k);
                }
            }

            static GraphicsPath Round(RectangleF r, float rad)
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

            // ---------- mouse ----------

            int HitCard(Point p)
            {
                for (int i = 0; i < cards.Count; i++) if (cards[i].R.Contains(p)) return i;
                return -1;
            }

            protected override void OnMouseMove(MouseEventArgs e)
            {
                base.OnMouseMove(e);
                if (fxOut) return;   // sedang memudar keluar
                try
                {
                    DockPreview.InPopup();
                    GrabEsc();
                    PruneDead();
                    int h = HitCard(e.Location);
                    bool hc = h >= 0 && Inflate(cards[h].CloseR, 3 * S).Contains(e.Location);
                    if (h != hot || hc != hotClose) { hot = h; hotClose = hc; Invalidate(); }
                }
                catch (Exception ex) { Program.Log(ex); }
            }

            static RectangleF Inflate(RectangleF r, float d) { r.Inflate(d, d); return r; }

            protected override void OnMouseLeave(EventArgs e)
            {
                base.OnMouseLeave(e);
                if (hot >= 0 || down >= 0) { hot = -1; down = -1; hotClose = false; Invalidate(); }
                ReleaseEsc();
                DockPreview.LeftPopup();
            }

            protected override void OnMouseDown(MouseEventArgs e)
            {
                base.OnMouseDown(e);
                if (fxOut) return;
                down = HitCard(e.Location);
                downClose = down >= 0 && Inflate(cards[down].CloseR, 3 * S).Contains(e.Location);
                downBtn = e.Button;
                Invalidate();
            }

            protected override void OnMouseUp(MouseEventArgs e)
            {
                base.OnMouseUp(e);
                if (fxOut) { down = -1; return; }
                try
                {
                    int i = HitCard(e.Location);
                    bool onClose = i >= 0 && Inflate(cards[i].CloseR, 3 * S).Contains(e.Location);
                    int was = down; bool wasClose = downClose; MouseButtons btn = downBtn;
                    down = -1;
                    if (i < 0 || i != was || btn != e.Button) { Invalidate(); return; }
                    if (e.Button == MouseButtons.Middle || (e.Button == MouseButtons.Left && onClose && wasClose)) CloseWindow(i);
                    else if (e.Button == MouseButtons.Left && !onClose && !wasClose)
                    {
                        IntPtr h = cards[i].Hwnd;
                        DockPreview.Close(true);
                        WindowTracker.Activate(h);   // juga memulihkan jendela yang diminimalkan
                        DockPreview.WindowsChanged();
                    }
                    else Invalidate();
                }
                catch (Exception ex) { Program.Log(ex); }
            }

            // × atau klik tengah: minta jendela itu menutup (seperti tombol tutup-nya sendiri; app boleh bertanya simpan dulu).
            void CloseWindow(int i)
            {
                Card c = cards[i];
                Native.PostMessage(c.Hwnd, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
                RemoveCard(i);
                DockPreview.WindowsChanged();
            }

            void RemoveCard(int i)
            {
                Card c = cards[i];
                if (c.Thumb != IntPtr.Zero) { Native.DwmUnregisterThumbnail(c.Thumb); c.Thumb = IntPtr.Zero; }
                cards.RemoveAt(i);
                hot = -1; hotClose = false; down = -1;
                if (cards.Count == 0) { DockPreview.Close(true); return; }
                LayoutAndPlace(DockPreview.Anchor);
                UpdateThumbs();
                Invalidate();
            }

            public void Prune() { PruneDead(); }

            // Jendela yang sudah tertutup di luar wiios dibuang dari pratinjau.
            void PruneDead()
            {
                for (int i = cards.Count - 1; i >= 0; i--)
                    if (!Native.IsWindow(cards[i].Hwnd)) { RemoveCard(i); if (!DockPreview.Showing) return; }
            }
        }
    }
}
