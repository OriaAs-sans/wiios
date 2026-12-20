using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Jendela tanpa bingkai dengan alpha per-piksel (UpdateLayeredWindow).
    // Gambar langsung ke satu DIB yang dipakai ulang, jadi tidak ada salin-bitmap tiap frame.
    // Piksel yang transparan penuh tidak menangkap klik (klik tembus ke jendela di bawahnya).
    internal abstract partial class AlphaWindow : Form
    {
        protected float S = 1f;              // skala DPI
        protected Rectangle WinRect;         // posisi & ukuran jendela (piksel fisik)
        protected byte Alpha = 255;          // opasitas keseluruhan (untuk fade)
        protected virtual bool NoActivate { get { return true; } } // false = bisa menerima keyboard
        IntPtr memDc, dib, oldBmp, bits;
        Bitmap canvas;
        int cw, ch;

        protected AlphaWindow()
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_LAYERED | Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;
                if (NoActivate) cp.ExStyle |= Native.WS_EX_NOACTIVATE;
                return cp;
            }
        }

        protected override bool ShowWithoutActivation { get { return NoActivate; } }

        // true = jendela ini memuat isi pribadi (clipboard, catatan, notifikasi): disembunyikan dari tangkap layar bila diatur.
        protected virtual bool HideFromCapture { get { return false; } }

        internal void ApplyCapture()
        {
            if (IsHandleCreated && HideFromCapture) CaptureGuard.Set(Handle, Settings.HideFromCapture);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            UpdateDpi();
            Theme.AllowDarkMenus(Handle);
            ApplyCapture();
        }

        protected void UpdateDpi()
        {
            uint dpi = 96;
            try { dpi = Native.GetDpiForWindow(Handle); } catch { }
            if (dpi == 0) dpi = 96;
            S = dpi / 96f;
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == Native.WM_MOUSEACTIVATE && NoActivate) { m.Result = (IntPtr)3; return; } // MA_NOACTIVATE
            if (m.Msg == 0x0312 && m.WParam.ToInt32() == EscHotkeyId) { OnEscape(); return; }      // WM_HOTKEY
            base.WndProc(ref m);
            // Ditunda: WM_DPICHANGED bisa datang di tengah Relayout (saat Bounds diubah), yang lalu menolak dipanggil ulang.
            if (m.Msg == Native.WM_DPICHANGED) { UpdateDpi(); if (IsHandleCreated) BeginInvoke(new MethodInvoker(Relayout)); }
        }

        public abstract void Relayout();
        protected abstract void Render(Graphics g);

        public void Redraw()
        {
            if (!IsHandleCreated || WinRect.Width <= 0 || WinRect.Height <= 0) return;
            bool fresh = EnsureCanvas(WinRect.Width, WinRect.Height);
            Rectangle dirty = TakeDirty(fresh, cw, ch);   // kosong = seluruh kanvas (lihat AlphaWindowDirty.cs)
            using (Graphics g = Graphics.FromImage(canvas))
            {
                if (dirty.IsEmpty) g.Clear(Color.Transparent); else ClearDirty(g, dirty);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                // HighQuality = gamma-corrected, yang menurunkan alpha di atas kanvas transparan
                g.CompositingQuality = CompositingQuality.AssumeLinear;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                try { Render(g); } finally { PaintClip = Rectangle.Empty; }
            }
            Native.GdiFlush();
            if (!dirty.IsEmpty && PushDirty(memDc, cw, ch, dirty)) { if (Bounds != WinRect) Bounds = WinRect; return; }
            Native.POINT dst; dst.X = WinRect.X; dst.Y = WinRect.Y;
            Native.SIZE sz; sz.cx = cw; sz.cy = ch;
            Native.POINT src; src.X = 0; src.Y = 0;
            Native.BLENDFUNCTION bf; bf.BlendOp = 0; bf.BlendFlags = 0; bf.SourceConstantAlpha = Alpha; bf.AlphaFormat = 1;
            Native.UpdateLayeredWindow(Handle, IntPtr.Zero, ref dst, ref sz, memDc, ref src, 0, ref bf, 2);
            PushedFull();
            if (Bounds != WinRect) Bounds = WinRect;   // samakan state WinForms; ULW sudah memindah+mengubah ukuran jendela
        }

        bool EnsureCanvas(int w, int h)
        {
            if (canvas != null && w == cw && h == ch) return false;
            FreeCanvas();
            Native.BITMAPINFOHEADER bi = new Native.BITMAPINFOHEADER();
            bi.biSize = Marshal.SizeOf(typeof(Native.BITMAPINFOHEADER));
            bi.biWidth = w; bi.biHeight = -h; bi.biPlanes = 1; bi.biBitCount = 32;
            IntPtr screen = Native.GetDC(IntPtr.Zero);
            memDc = Native.CreateCompatibleDC(screen);
            dib = Native.CreateDIBSection(screen, ref bi, 0, out bits, IntPtr.Zero, 0);
            Native.ReleaseDC(IntPtr.Zero, screen);
            oldBmp = Native.SelectObject(memDc, dib);
            canvas = new Bitmap(w, h, w * 4, PixelFormat.Format32bppPArgb, bits);
            cw = w; ch = h;
            return true;
        }

        void FreeCanvas()
        {
            if (canvas != null) { canvas.Dispose(); canvas = null; }
            if (memDc != IntPtr.Zero) { Native.SelectObject(memDc, oldBmp); Native.DeleteDC(memDc); memDc = IntPtr.Zero; }
            if (dib != IntPtr.Zero) { Native.DeleteObject(dib); dib = IntPtr.Zero; }
            FreeDirtyBlock();
        }

        protected override void Dispose(bool disposing)
        {
            FreeCanvas();
            base.Dispose(disposing);
        }

        // Menu wiios (PopMenu). `tag` dipakai supaya klik ulang tombol yang sama menutup menu, bukan membukanya lagi.
        protected void ShowMenu(ContextMenu cm, Point clientPt) { ShowMenu(cm, clientPt, null); }

        protected void ShowMenu(ContextMenu cm, Point clientPt, string tag)
        {
            // Digambar sendiri (PopMenu, gaya shadcn). ContextMenu-nya dibuang setelah perintah yang dipilih selesai.
            MenuOpen = true;
            PopMenu pm = new PopMenu(cm.MenuItems, null);
            pm.Open(PointToScreen(clientPt), delegate
            {
                MenuOpen = false;
                if (!IsDisposed && IsHandleCreated) BeginInvoke(new MethodInvoker(delegate { cm.Dispose(); OnMenuClosed(); }));
            }, tag);
        }

        protected virtual void OnMenuClosed() { }

        // Esc untuk menutup panel. Biasanya panel punya fokus keyboard dan Esc ditangani ProcessCmdKey.
        // Kalau Windows menolak memberi fokus, Esc didaftarkan sementara sebagai hotkey selama panel terbuka.
        const int EscHotkeyId = 0x7E5C;
        bool escGrabbed;

        protected virtual void OnEscape() { }

        protected void GrabEscapeIfUnfocused()
        {
            if (!escGrabbed && IsHandleCreated && Native.GetForegroundWindow() != Handle)
                escGrabbed = Native.RegisterHotKey(Handle, EscHotkeyId, 0x4000 /* MOD_NOREPEAT */, 0x1B);
        }

        protected void ReleaseEscape()
        {
            if (escGrabbed && IsHandleCreated) Native.UnregisterHotKey(Handle, EscHotkeyId);
            escGrabbed = false;
        }

        protected override void OnActivated(EventArgs e) { ReleaseEscape(); base.OnActivated(e); }

        protected override void OnHandleDestroyed(EventArgs e) { ReleaseEscape(); base.OnHandleDestroyed(e); }

        protected bool MenuOpen;   // panel yang menutup saat kehilangan fokus perlu tahu ada menu miliknya yang terbuka

        // Panel yang butuh keyboard (pencarian, folder) dibuka dari dock/menu bar yang tidak pernah mengambil fokus.
        // Windows bisa menolak SetForegroundWindow biasa dalam kondisi itu, jadi input thread disambungkan sebentar
        // ke jendela yang sedang aktif (cara resmi, tanpa menyentuh proses lain).
        protected void ForceForeground()
        {
            // Gerakan mouse 0 piksel: Windows memberi izin pindah fokus ke proses yang menerima input terakhir.
            Native.mouse_event(0x0001, 0, 0, 0, IntPtr.Zero);
            IntPtr fg = Native.GetForegroundWindow();
            int pid;
            uint other = fg == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fg, out pid);
            uint me = Native.GetCurrentThreadId();
            // Jangan sambung ke aplikasi yang sedang macet: AttachThreadInput bisa ikut membuat wiios macet.
            bool attach = other != 0 && other != me && !Native.IsHungAppWindow(fg);
            if (attach) Native.AttachThreadInput(me, other, true);
            Native.SetForegroundWindow(Handle);
            Native.BringWindowToTop(Handle);
            Activate();
            if (attach) Native.AttachThreadInput(me, other, false);
        }

        protected static GraphicsPath RoundRect(RectangleF r, float rad)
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

    // Menutup panel/menu wiios saat ada klik di luarnya.
    // Panel yang dibuka dari menu bar/Dock sering tidak mendapat fokus (Windows menolak memindah fokus), dan klik
    // di menu bar/Dock sendiri tidak pernah memindah fokus. Jadi event Deactivate saja tidak bisa diandalkan.
    // Hook mouse tingkat rendah hanya dipasang selama ada panel yang terbuka, lalu dilepas lagi (hemat CPU).
    internal static class OutsideClick
    {
        sealed class Watch { public Control Owner; public string Tag; public Func<Point, bool> Inside; public Action Close; }

        static readonly List<Watch> watches = new List<Watch>();
        static IntPtr hook;
        static Native.LowLevelMouseProc proc;        // referensi disimpan supaya delegate tidak dibuang GC
        static System.Windows.Forms.Timer poll;      // cadangan bila hook gagal dipasang
        static bool wasDown;
        static int lastHookDown = -100000;   // hook barusan melapor: poll tidak perlu ikut (posisinya bisa sudah bergeser)
        static string lastTag;
        static int lastTick;

        // `inside(p)`: true bila titik layar p masih bagian dari panel. `close` dipanggil di thread UI.
        public static void Add(Control owner, string tag, Func<Point, bool> inside, Action close)
        {
            Remove(owner);
            Watch w = new Watch(); w.Owner = owner; w.Tag = tag; w.Inside = inside; w.Close = close;
            watches.Add(w);
            Ensure();
        }

        public static void Remove(Control owner)
        {
            watches.RemoveAll(delegate (Watch w) { return w.Owner == owner; });
            if (watches.Count == 0) Release();
        }

        // true bila panel bertanda `tag` baru saja ditutup oleh klik di luar. Dipakai tombol pembuka panel:
        // klik ikon yang sama untuk kedua kalinya berarti "tutup", bukan "buka lagi".
        public static void Retag(Control owner, string oldTag, string newTag)
        {
            foreach (Watch w in watches) if (w.Owner == owner) w.Tag = newTag;
            if (lastTag == oldTag) lastTag = newTag;
        }

        public static bool JustClosed(string tag)
        {
            return tag != null && tag == lastTag && unchecked(Environment.TickCount - lastTick) < 500;
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern short GetAsyncKeyState(int vk);
        static System.Threading.SynchronizationContext ui;

        static void Ensure()
        {
            if (ui == null) ui = System.Threading.SynchronizationContext.Current;
            // Win7+: hook yang pernah time-out dilepas diam-diam oleh Windows tanpa kabar. Pasang ulang tiap panel dibuka.
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
            if (proc == null) proc = HookProc;
            // Mode senyap (game / layar penuh): tanpa hook mouse global, cukup poll 30 ms selama panel terbuka.
            if (!Quiet.Active) hook = Native.SetWindowsHookEx(14 /* WH_MOUSE_LL */, proc, Native.GetModuleHandle(null), 0);
            // Jaring pengaman: hook bisa dilepas Windows tanpa kabar bila thread UI sempat sibuk.
            // Poll murah ini hanya hidup selama ada panel terbuka; deteksi ganda tidak berbahaya.
            wasDown = AnyButtonDown();   // tombol yang masih ditekan saat panel dibuka bukan "klik di luar"
            if (poll != null && poll.Enabled) return;
            if (poll == null)
            {
                poll = new System.Windows.Forms.Timer();
                poll.Interval = 30;
                poll.Tick += delegate { Poll(); };
            }
            wasDown = AnyButtonDown();
            poll.Start();
        }

        // Mode senyap menyala: cabut hook mouse yang sedang terpasang (poll tetap menutup panel saat klik di luar).
        public static void DropHook()
        {
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
        }

        static void Release()
        {
            if (hook != IntPtr.Zero) { Native.UnhookWindowsHookEx(hook); hook = IntPtr.Zero; }
            if (poll != null) poll.Stop();
        }

        static IntPtr HookProc(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                int msg = w.ToInt32();
                // WM_LBUTTONDOWN, WM_RBUTTONDOWN, WM_MBUTTONDOWN, WM_XBUTTONDOWN
                if (msg == 0x201 || msg == 0x204 || msg == 0x207 || msg == 0x20B)
                {
                    lastHookDown = Environment.TickCount;
                    Clicked(new Point(System.Runtime.InteropServices.Marshal.ReadInt32(l, 0), System.Runtime.InteropServices.Marshal.ReadInt32(l, 4)));
                }
            }
            return Native.CallNextHookEx(hook, code, w, l);
        }

        // GetKeyState (Control.MouseButtons) hanya tahu klik di jendela milik thread ini; GetAsyncKeyState melihat semuanya.
        static bool AnyButtonDown()
        {
            return (GetAsyncKeyState(0x01) & 0x8000) != 0 || (GetAsyncKeyState(0x02) & 0x8000) != 0 || (GetAsyncKeyState(0x04) & 0x8000) != 0;
        }

        static void Poll()
        {
            bool down = AnyButtonDown();
            if (down && !wasDown && unchecked(Environment.TickCount - lastHookDown) > 250) Clicked(Cursor.Position);
            wasDown = down;
        }

        // Harus cepat (Windows melepas hook yang lambat): penutupan sendiri ditunda lewat BeginInvoke.
        static void Clicked(Point p)
        {
            if (watches.Count == 0) return;
            foreach (Watch x in watches.ToArray())
            {
                bool inside;
                try { inside = x.Inside(p); } catch { inside = false; }
                if (inside) continue;
                watches.Remove(x);
                lastTag = x.Tag; lastTick = Environment.TickCount;
                Watch y = x;
                try
                {
                    if (!y.Owner.IsDisposed && y.Owner.IsHandleCreated)
                        y.Owner.BeginInvoke(new MethodInvoker(delegate
                        {
                            try { y.Close(); } catch { }
                            if (watches.Count == 0) Release();   // hook dilepas di luar callback-nya sendiri
                        }));
                }
                catch { }
            }
            // Pemilik yang sudah dibuang tidak memanggil Release: lepas hook di sini (ditunda, di luar callback).
            if (watches.Count == 0 && ui != null) ui.Post(delegate { if (watches.Count == 0) Release(); }, null);
        }
    }
}
