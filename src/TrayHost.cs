using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;
using Timer = System.Windows.Forms.Timer;

namespace Wiios
{
    // Ikon tray (area notifikasi) langsung di menu bar selama taskbar Windows disembunyikan wiios (eksperimen, 0.8).
    //
    // Cara kerjanya sama dengan shell terbuka seperti ManagedShell / Cairo Desktop / RetroBar, tanpa injeksi:
    // wiios membuat jendela tersembunyi milik sendiri berkelas "Shell_TrayWnd" dan menaruhnya paling atas
    // (HWND_TOPMOST), sehingga FindWindow("Shell_TrayWnd") di app lain menemukan jendela ini dulu. Shell_NotifyIcon
    // mengirim WM_COPYDATA ke sini; isinya dibaca dengan ketat (data dari luar), lalu pesan tetap diteruskan
    // ke Shell_TrayWnd milik explorer.exe, supaya Explorer tetap tahu semua ikon saat taskbar dimunculkan lagi.
    //
    // Jendela itu hidup di thread STA sendiri dengan loop pesan sendiri: Shell_NotifyIcon / SHAppBarMessage dari
    // seluruh sistem (dan penerusan ke Explorer yang bisa menunggu sampai 2 detik) tidak pernah menahan thread UI
    // wiios (yang juga memasang hook mouse saat panel terbuka). Daftar ikon dijaga `gate`; Changed dinaikkan di
    // thread UI.
    //
    // Yang tidak diubahh: proses lain, registry, file. Dimatikan = jendela dihapus; Explorer sudah punya semua ikon.
    internal static class TrayHost
    {
        sealed class TrayIcon
        {
            public int Serial;
            public IntPtr Owner;
            public uint Id, CallbackMsg, Version;
            public Guid Guid;
            public bool HasGuid, Hidden;
            public string Tip = "";
            public IntPtr Icon;        // salinan milik wiios (CopyIcon), dihapus saat diganti/dibuang
            public Bitmap Bmp;         // dibuat saat pertama digambar (thread UI, di dalam gate)
            public RectangleF R;       // posisi terakhir di menu bar (koordinat klien bar)
        }

        // Salinan data satu ikon untuk dipakai di luar gate (klik, tooltip).
        sealed class Snap
        {
            public int Serial;
            public IntPtr Owner;
            public uint Id, CallbackMsg, Version;
            public string Tip;
            public RectangleF R, More;
            public Point Origin;
            public float BarH;
            public bool HasAnchor;     // diklik dari panel ikon tray (TrayPanel): posisi sel di layar
            public Rectangle Anchor;
        }

        const string ClassName = "Shell_TrayWnd";
        const int WM_DESTROY = 0x0002, WM_CLOSE = 0x0010, WM_SHOWWINDOW = 0x0018, WM_WINDOWPOSCHANGING = 0x0046,
                  WM_COMMAND = 0x0111, WM_SYSCOMMAND = 0x0112, WM_TIMER = 0x0113, WM_COPYDATA = 0x004A, WM_USER = 0x0400;
        const int WM_APP_STOP = 0x8000 + 0x5701, WM_APP_BROADCAST = 0x8000 + 0x5702;   // pesan pribadi (WM_APP + n)
        const int FirstRegisteredMsg = 0xC000;
        const uint SWP_SHOWWINDOW = 0x0040;
        const int WM_MOUSEMOVE = 0x0200, WM_LBUTTONDOWN = 0x0201, WM_LBUTTONUP = 0x0202, WM_LBUTTONDBLCLK = 0x0203,
                  WM_RBUTTONDOWN = 0x0204, WM_RBUTTONUP = 0x0205, WM_RBUTTONDBLCLK = 0x0206, WM_CONTEXTMENU = 0x007B;
        const int NIN_SELECT = 0x0400;
        const int NIM_ADD = 0, NIM_MODIFY = 1, NIM_DELETE = 2, NIM_SETFOCUS = 3, NIM_SETVERSION = 4;
        const uint NIF_MESSAGE = 0x1, NIF_ICON = 0x2, NIF_TIP = 0x4, NIF_STATE = 0x8, NIF_GUID = 0x20;
        const int TrayMagic = 0x34753423;
        const int MaxIcons = 64, MaxVisible = 8, MaxIconsPerProcess = 8;
        const uint RestartTimerId = 1;

        // gate menjaga: icons (dan isi tiap TrayIcon), hwnd, barOrigin, barH, moreRect, nextSerial.
        static readonly object gate = new object();
        static readonly object trayGate = new object();   // menjaga explorerTray / explorerPid
        static readonly List<TrayIcon> icons = new List<TrayIcon>();
        static readonly int selfPid = Process.GetCurrentProcess().Id;
        static readonly string selfName = SelfName();
        static readonly uint taskbarCreated = Native.RegisterWindowMessage("TaskbarCreated");
        static IntPtr hwnd, hInst, explorerTray;
        static int explorerPid, nextSerial = 1;
        static WndProcFn proc;                   // referensi statis: jangan sampai dibuang GC selama kelas terdaftar
        static Native.EnumWindowsProc enumProc;
        static DateTime lastBroadcast = DateTime.MinValue;   // hanya dipakai di thread tray

        static Thread thread;                    // thread jendela "Shell_TrayWnd"
        static uint trayThreadId, uiThreadId;
        static volatile bool stopRequested;
        static SynchronizationContext uiContext;  // thread UI wiios (WindowsFormsSynchronizationContext)
        static int changePending;                 // 1 = gambar ulang sudah dijadwalkan (Interlocked)

        // Hanya thread UI:
        static Timer redrawSoon, applyAgain;
        static ToolTip tip;
        static Control tipOwner;
        static string hoverId;

        // Hanya dipakai di dalam gate:
        static Point barOrigin;
        static RectangleF moreRect;
        static float barH;

        // Dipanggil di thread UI saat ikon berubah (sudah digabung per 50 ms). MenuBar menggambar ulang.
        public static event Action Changed;

        public static bool Active { get { return Wnd != IntPtr.Zero; } }

        static IntPtr Wnd { get { lock (gate) return hwnd; } }

        static string SelfName()
        {
            try { using (Process p = Process.GetCurrentProcess()) return p.ProcessName; }
            catch { return "wiios"; }
        }

        // ---------- nyala / mati (thread UI) ----------

        // Aktif hanya selama "Ikon tray di menu bar" menyala DAN taskbar sedang disembunyikan wiios.
        public static void Apply()
        {
            try
            {
                bool want = Settings.TrayIcons && TaskbarHider.Active;
                bool on = Active;
                if (want && !on) Start();
                else if (!want && (on || (thread != null && thread.IsAlive))) Stop();
                else if (want) EnsureFirst(false);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void Start()
        {
            try
            {
                // explorer tidak berjalan: tidak ada yang bisa diteruskan
                if (ExplorerTray() == IntPtr.Zero) return;
                SynchronizationContext ctx = SynchronizationContext.Current;
                if (ctx == null) return;   // bukan thread UI dengan loop pesan WinForms
                if (thread != null && thread.IsAlive)
                {
                    // thread lama belum selesai berhenti: jangan Join di thread UI (bisa menunggu 2 dtk), jangan sampai
                    // ada dua jendela; coba lagi sekali 300 ms kemudian
                    stopRequested = true;
                    IntPtr old = Wnd;
                    if (old != IntPtr.Zero) Native.PostMessage(old, WM_APP_STOP, IntPtr.Zero, IntPtr.Zero);
                    if (applyAgain == null)
                    {
                        applyAgain = new Timer(); applyAgain.Interval = 300;
                        applyAgain.Tick += delegate { applyAgain.Stop(); Apply(); };
                    }
                    applyAgain.Stop(); applyAgain.Start();
                    return;
                }
                uiContext = ctx;
                uiThreadId = Native.GetCurrentThreadId();
                Interlocked.Exchange(ref changePending, 0);
                stopRequested = false;
                if (proc == null) proc = WndProc;
                using (ManualResetEvent ready = new ManualResetEvent(false))
                {
                    Thread t = new Thread(delegate () { TrayThread(ready); });
                    t.IsBackground = true;   // proses tetap bisa keluar; Windows menghapus jendelanya bersama proses
                    t.Name = "wiios tray host";
                    t.SetApartmentState(ApartmentState.STA);
                    thread = t;
                    t.Start();
                    ready.WaitOne(2000);
                }
                FireChanged();
            }
            catch (Exception ex) { Program.Log(ex); Stop(); }
        }

        // Thread jendela "Shell_TrayWnd": daftar kelas, buat jendela, lalu loop GetMessage biasa.
        static void TrayThread(ManualResetEvent ready)
        {
            IntPtr h = IntPtr.Zero;
            bool registered = false;
            try
            {
                trayThreadId = Native.GetCurrentThreadId();
                hInst = GetModuleHandle(null);
                WNDCLASSEX wc = new WNDCLASSEX();
                wc.cbSize = Marshal.SizeOf(typeof(WNDCLASSEX));
                wc.lpfnWndProc = proc;
                wc.hInstance = hInst;
                wc.lpszClassName = ClassName;
                if (RegisterClassEx(ref wc) != 0) registered = true;
                else if (Marshal.GetLastWin32Error() == 1410) registered = true;   // 1410 = kelas sudah terdaftar (dari thread sebelumnya)
                if (!registered) return;
                h = CreateWindowEx(Native.WS_EX_TOPMOST | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE, ClassName, "",
                    unchecked((int)0x80000000) | 0x04000000 | 0x02000000,   // WS_POPUP | WS_CLIPSIBLINGS | WS_CLIPCHILDREN (tidak pernah ditampilkan)
                    0, 0, 0, 0, IntPtr.Zero, IntPtr.Zero, hInst, IntPtr.Zero);
                if (h == IntPtr.Zero) return;
                // App dengan integritas rendah juga memanggil Shell_NotifyIcon; Explorer menerimanya, jadi kita juga
                // (hanya WM_COPYDATA, dan isinya dibaca ketat).
                try { ChangeWindowMessageFilterEx(h, WM_COPYDATA, 1, IntPtr.Zero); } catch { }
                lock (gate) hwnd = h;
                try { ready.Set(); } catch { }
                CopyExplorerRect(h);
                Native.SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);   // HWND_TOPMOST, NOSIZE|NOMOVE|NOACTIVATE
                Broadcast();   // app yang sudah berjalan memasang ulang ikonnya, kali ini lewat wiios

                MSG m;
                while (GetMessage(out m, IntPtr.Zero, 0, 0) > 0)
                {
                    TranslateMessage(ref m);
                    DispatchMessage(ref m);
                }
            }
            catch (Exception ex) { Program.Log(ex); }
            finally
            {
                try
                {
                    IntPtr left;
                    lock (gate) { left = hwnd; hwnd = IntPtr.Zero; }
                    if (left != IntPtr.Zero && Native.IsWindow(left)) DestroyWindow(left);
                    else if (h != IntPtr.Zero && Native.IsWindow(h)) DestroyWindow(h);
                    if (registered) UnregisterClass(ClassName, hInst);   // berhasil hanya bila tidak ada jendela kelas ini lagi
                }
                catch (Exception ex) { Program.Log(ex); }
                try { ready.Set(); } catch { }
                trayThreadId = 0;
                // Jendela hilang tanpa diminta (mis. error): menu bar perlu tahu bahwa ikon tidak lagi tampil.
                if (!stopRequested) ScheduleChanged();
            }
        }

        // Dipanggil juga dari jalur keluar (thread mana pun). Jendela dihapus di thread-nya sendiri; Explorer sudah
        // punya semua ikon karena pesan diteruskan.
        public static void Stop()
        {
            try
            {
                Thread t = thread;
                stopRequested = true;
                IntPtr h = Wnd;
                if (h != IntPtr.Zero) Native.PostMessage(h, WM_APP_STOP, IntPtr.Zero, IntPtr.Zero);
                uint me = Native.GetCurrentThreadId();
                if (t != null && me != trayThreadId && (me != uiThreadId || uiThreadId == 0))
                {
                    try { t.Join(1000); } catch { }
                    if (!t.IsAlive) thread = null;
                }
                lock (gate)
                {
                    foreach (TrayIcon ic in icons) FreeIcon(ic);
                    icons.Clear();
                    moreRect = RectangleF.Empty;
                }
                lock (trayGate) explorerTray = IntPtr.Zero;
                if (me != uiThreadId || uiThreadId == 0) return;   // objek UI hanya dibereskan di thread UI
                HideTip();
                if (tip != null) { tip.Dispose(); tip = null; tipOwner = null; }
                if (redrawSoon != null) { redrawSoon.Dispose(); redrawSoon = null; }
                Interlocked.Exchange(ref changePending, 0);
                hoverId = null;
                FireChanged();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // Explorer kadang menaruh taskbar-nya lagi di atas (Start, app layar penuh, restart). Dicek saat jendela aktif
        // berganti (tanpa timer): kalau FindWindow tidak lagi menemukan jendela kita, naikkan lagi (asinkron, tidak
        // menunggu thread tray). Tidak ada siaran TaskbarCreated di sini; siaran hanya saat mulai dan setelah
        // Explorer dijalankan ulang (force).
        public static void EnsureFirst(bool force)
        {
            IntPtr h = Wnd;
            if (h == IntPtr.Zero) return;
            try
            {
                if (Native.FindWindow(ClassName, null) != h)
                    Native.SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010 | 0x4000);   // TOPMOST, NOSIZE|NOMOVE|NOACTIVATE|ASYNCWINDOWPOS
                if (force) Native.PostMessage(h, WM_APP_BROADCAST, IntPtr.Zero, IntPtr.Zero);   // siaran dikerjakan thread tray
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // "TaskbarCreated" ke semua jendela tingkat atas, kecuali milik wiios sendiri (menu bar dan Dock tidak perlu
        // mendaftar ulang). Sama dengan HWND_BROADCAST: jendela message-only memang tidak pernah menerima siaran.
        // Hanya di thread tray.
        static void Broadcast()
        {
            lastBroadcast = DateTime.Now;
            if (taskbarCreated == 0) return;
            if (enumProc == null)
                enumProc = delegate (IntPtr h, IntPtr l)
                {
                    int pid;
                    Native.GetWindowThreadProcessId(h, out pid);
                    if (pid != selfPid) Native.PostMessage(h, (int)taskbarCreated, IntPtr.Zero, IntPtr.Zero);
                    return true;
                };
            Native.EnumWindows(enumProc, IntPtr.Zero);
        }

        // Ukuran/posisi jendela kita disamakan dengan taskbar Explorer: app yang membaca GetWindowRect("Shell_TrayWnd")
        // mendapat jawaban yang sama seperti sebelum fitur ini menyala. Hanya di thread tray (jendela milik sendiri).
        static void CopyExplorerRect(IntPtr h)
        {
            IntPtr t = ExplorerTray();
            Native.RECT r;
            if (t == IntPtr.Zero || h == IntPtr.Zero || !Native.GetWindowRect(t, out r)) return;
            Native.SetWindowPos(h, IntPtr.Zero, r.Left, r.Top, r.Right - r.Left, r.Bottom - r.Top, 0x0004 | 0x0010);   // NOZORDER|NOACTIVATE
        }

        // ---------- mencari taskbar Explorer yang asli (thread mana pun) ----------

        // Pengganti FindWindow("Shell_TrayWnd") untuk kode wiios sendiri (TaskbarHider, hook explorer, "--restore"):
        // selalu jendela milik explorer.exe, tidak pernah jendela tiruan wiios (proses ini atau proses wiios lain),
        // juga saat fitur ini mati di proses ini.
        public static IntPtr ExplorerTray()
        {
            lock (trayGate)
            {
                if (explorerTray != IntPtr.Zero && Native.IsWindow(explorerTray))
                {
                    int p;
                    Native.GetWindowThreadProcessId(explorerTray, out p);
                    if (p == explorerPid && p != selfPid) return explorerTray;
                }
                explorerTray = IntPtr.Zero;
                IntPtr h = IntPtr.Zero, other = IntPtr.Zero;
                // Hanya milik explorer.exe: shell tiruan lain (mis. RetroBar) yang juga meneruskan pesan bisa membuat
                // pesan berputar bolak-balik di antara kita.
                for (int guard = 0; guard < 16 && (h = Native.FindWindowEx(IntPtr.Zero, h, ClassName, null)) != IntPtr.Zero; guard++)
                {
                    int pid;
                    Native.GetWindowThreadProcessId(h, out pid);
                    if (pid == selfPid || pid == 0) continue;
                    string name = ProcName(pid);
                    bool isExplorerName = string.Equals(name, "explorer", StringComparison.OrdinalIgnoreCase);
                    // Nama saja tidak cukup (bisa ditiru): path image harus %WINDIR%\explorer.exe.
                    if (isExplorerName && IsWindowsExplorer(pid)) { explorerTray = h; explorerPid = pid; return h; }
                    // Cadangan (shell pengganti selain Explorer), tapi tidak pernah jendela tiruan wiios lain
                    // dan tidak pernah proses bernama "explorer" yang bukan explorer.exe Windows.
                    if (other == IntPtr.Zero && !isExplorerName && !string.Equals(name, selfName, StringComparison.OrdinalIgnoreCase)) other = h;
                }
                if (other != IntPtr.Zero) return other;
                // Tidak ada yang cocok: perilaku lama (FindWindow), kecuali jendela milik proses ini sendiri.
                IntPtr f = Native.FindWindow(ClassName, null);
                if (f != IntPtr.Zero)
                {
                    int fp;
                    Native.GetWindowThreadProcessId(f, out fp);
                    if (fp == selfPid) return IntPtr.Zero;
                }
                return f;
            }
        }

        static bool IsWindowsExplorer(int pid)
        {
            IntPtr hp = Native.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION
            if (hp == IntPtr.Zero) return false;
            try
            {
                System.Text.StringBuilder sb = new System.Text.StringBuilder(1024);
                int size = sb.Capacity;
                if (!Native.QueryFullProcessImageName(hp, 0, sb, ref size)) return false;
                string want = System.IO.Path.Combine(Environment.GetEnvironmentVariable("WINDIR") ?? "C:\\Windows", "explorer.exe");
                return string.Equals(System.IO.Path.GetFullPath(sb.ToString()), System.IO.Path.GetFullPath(want), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
            finally { Native.CloseHandle(hp); }
        }

        static string ProcName(int pid)
        {
            try { using (Process p = Process.GetProcessById(pid)) return p.ProcessName; }
            catch { return null; }
        }

        // ---------- jendela "Shell_TrayWnd" (thread tray) ----------

        static IntPtr WndProc(IntPtr h, uint msg, IntPtr w, IntPtr l)
        {
            try
            {
                if (msg == WM_COPYDATA) return OnCopyData(w, l);
                if (msg == WM_WINDOWPOSCHANGING)
                {
                    // Jendela ini tidak boleh pernah tampil, siapa pun yang meminta (ShowWindow / SetWindowPos dari luar).
                    if (l != IntPtr.Zero)
                    {
                        int off = IntPtr.Size * 2 + 16;   // WINDOWPOS.flags: 32 di x64, 24 di x86
                        int flags = Marshal.ReadInt32(l, off);
                        if ((flags & SWP_SHOWWINDOW) != 0) Marshal.WriteInt32(l, off, flags & ~(int)SWP_SHOWWINDOW);
                    }
                    // lanjut ke DefWindowProc (perilaku bawaan untuk ukuran/posisi tetap sama)
                }
                else if (msg == WM_SHOWWINDOW || msg == WM_SYSCOMMAND || msg == WM_CLOSE) return IntPtr.Zero;   // abaikan (DefWindowProc akan menampilkan/menghapus)
                else if (msg == WM_APP_STOP)
                {
                    if (!stopRequested) return IntPtr.Zero;   // hanya Stop() milik wiios yang boleh mematikan
                    lock (gate) hwnd = IntPtr.Zero;
                    DestroyWindow(h);
                    PostQuitMessage(0);
                    return IntPtr.Zero;
                }
                else if (msg == WM_DESTROY) { lock (gate) { if (hwnd == h) hwnd = IntPtr.Zero; } PostQuitMessage(0); return IntPtr.Zero; }
                else if (msg == WM_APP_BROADCAST) { BroadcastSoon(); return IntPtr.Zero; }
                else if (msg == WM_TIMER && w == (IntPtr)(int)RestartTimerId) { KillTimer(h, (UIntPtr)RestartTimerId); OnRestartSettled(h); return IntPtr.Zero; }
                else if (taskbarCreated != 0 && msg == taskbarCreated) { OnExplorerRestart(h); return IntPtr.Zero; }
                // Diteruskan: WM_COMMAND dan pesan WM_USER..0xBFFF. Pesan terdaftar (>= 0xC000) tidak, karena siaran
                // seperti itu sudah sampai sendiri ke Explorer (kalau diteruskan, Explorer menerimanya dua kali).
                else if (msg == WM_COMMAND || (msg >= WM_USER && msg < FirstRegisteredMsg)) return Forward(h, (int)msg, w, l);
            }
            catch (Exception ex) { Program.Log(ex); return IntPtr.Zero; }
            try { return DefWindowProc(h, msg, w, l); }
            catch { return IntPtr.Zero; }
        }

        static IntPtr OnCopyData(IntPtr w, IntPtr l)
        {
            long kind = -1;
            bool accepted = false, answered = false;
            IntPtr answer = IntPtr.Zero;
            try
            {
                if (l != IntPtr.Zero)
                {
                    COPYDATASTRUCT cds = (COPYDATASTRUCT)Marshal.PtrToStructure(l, typeof(COPYDATASTRUCT));
                    kind = cds.dwData.ToInt64();
                    if (cds.lpData != IntPtr.Zero && cds.cbData > 0)
                    {
                        if (kind == 1) accepted = OnTrayData(cds.lpData, cds.cbData);
                        else if (kind == 3) answered = IconRect(cds.lpData, cds.cbData, out answer);
                    }
                }
            }
            catch (Exception ex) { Program.Log(ex); accepted = false; answered = false; }
            if (answered) return answer;   // Shell_NotifyIconGetRect: posisi ikon di menu bar, bukan di taskbar tersembunyi
            IntPtr r = IntPtr.Zero;
            try { r = Forward(Wnd, WM_COPYDATA, w, l); } catch (Exception ex) { Program.Log(ex); }
            if (kind == 1 && accepted) return (IntPtr)1;
            return r;
        }

        // Pesan untuk taskbar diteruskan ke Explorer. Pesan kiriman (SendMessage) dijawab dengan jawaban Explorer
        // (maks. 2 detik, dan tidak menunggu kalau Explorer macet); pesan posting diposting ulang.
        // Hanya di thread tray, dan tidak pernah di dalam gate.
        static IntPtr Forward(IntPtr self, int msg, IntPtr w, IntPtr l)
        {
            IntPtr t = ExplorerTray();
            if (t == IntPtr.Zero || t == self) return IntPtr.Zero;
            if (msg == WM_COPYDATA || InSendMessage())
            {
                IntPtr r;
                if (Native.SendMessageTimeout(t, msg, w, l, 0x0002 /* SMTO_ABORTIFHUNG */, 2000, out r) == IntPtr.Zero) return IntPtr.Zero;
                return r;
            }
            Native.PostMessage(t, msg, w, l);
            return IntPtr.Zero;
        }

        static void OnExplorerRestart(IntPtr h)
        {
            // explorer.exe dijalankan ulang: taskbar barunya mungkin di atas kita. Tunggu sebentar sampai siap
            // (timer Win32 di thread ini, sekali jalan), lalu naikkan jendela kita lagi dan minta app memasang ulang ikonnya.
            lock (trayGate) explorerTray = IntPtr.Zero;
            SetTimer(h, (UIntPtr)RestartTimerId, 1500, IntPtr.Zero);
        }

        static void OnRestartSettled(IntPtr h)
        {
            CopyExplorerRect(h);
            if (Native.FindWindow(ClassName, null) != h)
                Native.SetWindowPos(h, (IntPtr)(-1), 0, 0, 0, 0, 0x0001 | 0x0002 | 0x0010);
            BroadcastSoon();
        }

        // Siaran setelah Explorer dijalankan ulang, paling sering sekali per 5 detik (shell lain yang juga menyiarkan
        // TaskbarCreated tidak boleh membuat kita ikut menyiarkan terus-menerus).
        static void BroadcastSoon()
        {
            if ((DateTime.Now - lastBroadcast).TotalSeconds >= 5) Broadcast();
        }

        // ---------- membaca pesan Shell_NotifyIcon (data dari proses lain: semua dibatasi panjangnya) ----------
        // SHELLTRAYDATA { int dwMagic; int dwMessage; NOTIFYICONDATA32 nid } dengan field handle selalu 32-bit:
        // nid: cbSize 0, hWnd 4, uID 8, uFlags 12, uCallbackMessage 16, hIcon 20, szTip[128] 24, dwState 280,
        // dwStateMask 284, szInfo[256] 288, uVersion 800, szInfoTitle[64] 804, dwInfoFlags 932, guidItem 936, hBalloonIcon 952.

        static bool OnTrayData(IntPtr data, int len)
        {
            if (len < 8 + 24 || len > 1 << 16) return false;
            if (Marshal.ReadInt32(data, 0) != TrayMagic) return false;
            int message = Marshal.ReadInt32(data, 4);
            IntPtr nid = new IntPtr(data.ToInt64() + 8);
            int avail = len - 8;
            IntPtr owner = (IntPtr)Marshal.ReadInt32(nid, 4);   // handle 32-bit, diperluas bertanda seperti aturan Windows
            uint id = (uint)Marshal.ReadInt32(nid, 8);
            uint flags = (uint)Marshal.ReadInt32(nid, 12);
            bool hasGuid = (flags & NIF_GUID) != 0 && avail >= 952;
            Guid guid = hasGuid ? ReadGuid(nid, 936) : Guid.Empty;
            if (guid == Guid.Empty) hasGuid = false;
            // Pesan callback sistem (< WM_USER, mis. WM_COMMAND/WM_CLOSE) ditolak: tanpa ini proses lain bisa memakai
            // wiios untuk mem-PostMessage perintah ke jendela app lain.
            if ((flags & NIF_MESSAGE) != 0 && (message == NIM_ADD || message == NIM_MODIFY))
            {
                uint cb = (uint)Marshal.ReadInt32(nid, 16);
                if (cb != 0 && cb < WM_USER) return false;
            }

            lock (gate)
            {
                TrayIcon ic = Find(hasGuid, guid, owner, id);
                switch (message)
                {
                    case NIM_ADD:
                        if (ic == null)
                        {
                            if (!Native.IsWindow(owner) || icons.Count >= MaxIcons) return false;
                            if (CountForProcess(owner) >= MaxIconsPerProcess) return false;
                            ic = new TrayIcon();
                            ic.Serial = nextSerial++;
                            ic.Owner = owner; ic.Id = id; ic.HasGuid = hasGuid; ic.Guid = guid;
                            icons.Add(ic);
                        }
                        Update(ic, nid, avail, flags, owner);
                        ScheduleChanged();
                        return true;
                    case NIM_MODIFY:
                        if (ic == null) return false;
                        if (Update(ic, nid, avail, flags, owner)) ScheduleChanged();
                        return true;
                    case NIM_DELETE:
                        if (ic == null) return false;
                        FreeIcon(ic);
                        icons.Remove(ic);
                        ScheduleChanged();   // tooltip ikon yang dihapus ditutup di thread UI
                        return true;
                    case NIM_SETVERSION:
                        if (ic == null || avail < 804) return false;
                        ic.Version = (uint)Marshal.ReadInt32(nid, 800);
                        return true;
                    default:
                        return false;   // NIM_SETFOCUS dll.: jawaban Explorer yang dipakai
                }
            }
        }

        // Di dalam gate. Jumlah ikon yang pemilik jendelanya satu proses dengan 'owner'.
        static int CountForProcess(IntPtr owner)
        {
            int pid, n = 0;
            Native.GetWindowThreadProcessId(owner, out pid);
            foreach (TrayIcon ic in icons)
            {
                int p;
                Native.GetWindowThreadProcessId(ic.Owner, out p);
                if (p == pid) n++;
            }
            return n;
        }

        // Di dalam gate.
        static TrayIcon Find(bool hasGuid, Guid guid, IntPtr owner, uint id)
        {
            foreach (TrayIcon ic in icons)
            {
                if (hasGuid) { if (ic.HasGuid && ic.Guid == guid) return ic; }
                else if (!ic.HasGuid && ic.Owner == owner && ic.Id == id) return ic;
            }
            return null;
        }

        // Mengisi field yang ditandai uFlags. true = tampilan di menu bar berubah.
        static bool Update(TrayIcon ic, IntPtr nid, int avail, uint flags, IntPtr owner)
        {
            bool visual = false;
            if (owner != IntPtr.Zero && Native.IsWindow(owner)) ic.Owner = owner;
            if ((flags & NIF_MESSAGE) != 0) ic.CallbackMsg = (uint)Marshal.ReadInt32(nid, 16);
            if ((flags & NIF_ICON) != 0)
            {
                IntPtr src = (IntPtr)Marshal.ReadInt32(nid, 20);
                FreeIcon(ic);
                if (src != IntPtr.Zero) ic.Icon = CopyIcon(src);   // app boleh menghapus ikonnya sendiri kapan saja
                visual = true;
            }
            if ((flags & NIF_TIP) != 0 && avail > 24) ic.Tip = ReadString(nid, 24, Math.Min(128, (avail - 24) / 2));
            if ((flags & NIF_STATE) != 0 && avail >= 288)
            {
                int state = Marshal.ReadInt32(nid, 280), mask = Marshal.ReadInt32(nid, 284);
                if ((mask & 1) != 0)   // NIS_HIDDEN
                {
                    bool hidden = (state & 1) != 0;
                    if (hidden != ic.Hidden) { ic.Hidden = hidden; visual = true; }
                }
            }
            return visual;
        }

        static string ReadString(IntPtr p, int off, int maxChars)
        {
            if (maxChars <= 0) return "";
            char[] buf = new char[maxChars];
            int n = 0;
            for (; n < maxChars; n++)
            {
                char c = (char)Marshal.ReadInt16(p, off + n * 2);
                if (c == '\0') break;
                buf[n] = c < ' ' && c != '\n' ? ' ' : c;
            }
            return new string(buf, 0, n).Trim();
        }

        static Guid ReadGuid(IntPtr p, int off)
        {
            byte[] b = new byte[16];
            Marshal.Copy(new IntPtr(p.ToInt64() + off), b, 0, 16);
            return new Guid(b);
        }

        // Shell_NotifyIconGetRect: WINNOTIFYICONIDENTIFIER { int dwMagic; int dwMessage; int cbSize; int pad;
        // uint hWnd; uint uID; GUID guidItem } — dwMessage 1 = pojok kiri atas, 2 = pojok kanan bawah (MAKELPARAM).
        static bool IconRect(IntPtr data, int len, out IntPtr result)
        {
            result = IntPtr.Zero;
            if (len < 40 || Marshal.ReadInt32(data, 0) != TrayMagic) return false;
            int which = Marshal.ReadInt32(data, 4);
            if (which != 1 && which != 2) return false;
            IntPtr owner = (IntPtr)Marshal.ReadInt32(data, 16);
            uint id = (uint)Marshal.ReadInt32(data, 20);
            Guid guid = ReadGuid(data, 24);
            lock (gate)
            {
                TrayIcon ic = Find(guid != Guid.Empty, guid, owner, id);
                if (ic != null && AnchorValid(ic))   // baru diklik dari panel ikon tray: posisi selnya
                {
                    result = which == 1 ? MakeLong(anchorRect.Left, anchorRect.Top) : MakeLong(anchorRect.Right, anchorRect.Bottom);
                    return true;
                }
                if (ic == null || ic.R.Width <= 0) return false;
                int left = barOrigin.X + (int)ic.R.Left, top = barOrigin.Y + (int)ic.R.Top;
                int right = barOrigin.X + (int)ic.R.Right, bottom = barOrigin.Y + (int)ic.R.Bottom;
                result = which == 1 ? MakeLong(left, top) : MakeLong(right, bottom);
                return true;
            }
        }

        static IntPtr MakeLong(int lo, int hi) { return (IntPtr)(int)((hi << 16) | (lo & 0xFFFF)); }

        // Di dalam gate (atau saat thread tray sudah berhenti).
        static void FreeIcon(TrayIcon ic)
        {
            if (ic.Bmp != null) { ic.Bmp.Dispose(); ic.Bmp = null; }
            if (ic.Icon != IntPtr.Zero) { DestroyIcon(ic.Icon); ic.Icon = IntPtr.Zero; }
        }

        // Banyak pesan berurutan (ikon beranimasi, app yang memasang ulang semua ikon) = satu gambar ulang.
        // Boleh dari thread mana pun: satu kiriman ke thread UI, timer 50 ms di sana.
        static void ScheduleChanged()
        {
            SynchronizationContext c = uiContext;
            if (c == null) return;
            if (Interlocked.Exchange(ref changePending, 1) != 0) return;   // sudah dijadwalkan
            try { c.Post(delegate (object o) { StartRedrawTimer(); }, null); }
            catch (Exception ex) { Interlocked.Exchange(ref changePending, 0); Program.Log(ex); }
        }

        // Thread UI.
        static void StartRedrawTimer()
        {
            try
            {
                if (redrawSoon == null)
                {
                    redrawSoon = new Timer();
                    redrawSoon.Interval = 50;
                    redrawSoon.Tick += delegate
                    {
                        redrawSoon.Stop();
                        Interlocked.Exchange(ref changePending, 0);
                        HideTipIfGone();
                        FireChanged();
                    };
                }
                if (!redrawSoon.Enabled) redrawSoon.Start();
            }
            catch (Exception ex) { Interlocked.Exchange(ref changePending, 0); Program.Log(ex); }
        }

        // Thread UI.
        static void FireChanged()
        {
            Action a = Changed;
            if (a == null) return;
            try { a(); } catch (Exception ex) { Program.Log(ex); }
        }

        // ---------- menu bar: gambar & klik (thread UI) ----------

        // Menggambar ikon dari kanan ke kiri mulai di x = rx. Mengembalikan tepi kiri yang baru.
        public static float Paint(Graphics g, float rx, float h, float s, Point origin, Action<Graphics, string, RectangleF> addHot)
        {
            if (!Active) return rx;
            // Hanya di menu bar monitor utama (kalau ada bar di monitor lain): satu posisi untuk klik & GetRect.
            if (!Screen.PrimaryScreen.Bounds.Contains(origin)) return rx;
            try
            {
                lock (gate)
                {
                    barOrigin = origin;
                    barH = h;
                    moreRect = RectangleF.Empty;
                    List<TrayIcon> vis = new List<TrayIcon>();
                    for (int i = icons.Count - 1; i >= 0; i--)
                    {
                        TrayIcon ic = icons[i];
                        ic.R = RectangleF.Empty;
                        if (!Native.IsWindow(ic.Owner)) { FreeIcon(ic); icons.RemoveAt(i); continue; }   // app sudah keluar tanpa NIM_DELETE
                        if (!ic.Hidden && ic.Icon != IntPtr.Zero) vis.Insert(0, ic);
                    }
                    if (vis.Count == 0) return rx;
                    float slot = 16 * s + 10 * s, size = 16 * s;
                    bool more = vis.Count > MaxVisible;
                    int show = more ? MaxVisible - 1 : vis.Count;
                    if (more)
                    {
                        moreRect = new RectangleF(rx - slot, 0, slot, h);
                        addHot(g, "ti:more", moreRect);
                        DrawChevron(g, moreRect, s);
                        rx = moreRect.Left;
                        for (int i = show; i < vis.Count; i++) vis[i].R = moreRect;
                    }
                    // ikon paling lama paling kanan, yang baru muncul di kirinya (seperti menu bar Mac)
                    for (int i = 0; i < show; i++)
                    {
                        TrayIcon ic = vis[i];
                        RectangleF r = new RectangleF(rx - slot, 0, slot, h);
                        ic.R = r;
                        addHot(g, "ti:" + ic.Serial, r);
                        if (ic.Bmp == null)
                        {
                            try { using (Icon ico = System.Drawing.Icon.FromHandle(ic.Icon)) ic.Bmp = ico.ToBitmap(); }
                            catch { ic.Bmp = null; }
                        }
                        if (ic.Bmp != null)
                            g.DrawImage(ic.Bmp, new RectangleF(r.X + (r.Width - size) / 2f, (h - size) / 2f, size, size));
                        rx = r.Left;
                    }
                    return rx - 2 * s;
                }
            }
            catch (Exception ex) { Program.Log(ex); return rx; }
        }

        static void DrawChevron(Graphics g, RectangleF r, float s)
        {
            float cx = r.X + r.Width / 2f, cy = r.Height / 2f, a = 3f * s;
            using (Pen p = new Pen(Theme.Text, 1.4f * s))
            {
                p.StartCap = p.EndCap = LineCap.Round;
                for (int k = -1; k <= 1; k += 2)
                {
                    float x = cx + k * 2.6f * s - a / 2f;
                    g.DrawLines(p, new[] { new PointF(x, cy - a), new PointF(x + a, cy), new PointF(x, cy + a) });
                }
            }
        }

        // Di dalam gate.
        static TrayIcon BySerial(string id)
        {
            if (id == null || !id.StartsWith("ti:") || id == "ti:more") return null;
            int serial;
            if (!int.TryParse(id.Substring(3), out serial)) return null;
            foreach (TrayIcon ic in icons) if (ic.Serial == serial) return ic;
            return null;
        }

        // Di dalam gate.
        static Snap SnapOf(TrayIcon ic)
        {
            Snap n = new Snap();
            n.Serial = ic.Serial; n.Owner = ic.Owner; n.Id = ic.Id; n.CallbackMsg = ic.CallbackMsg; n.Version = ic.Version;
            n.Tip = ic.Tip ?? ""; n.R = ic.R; n.More = moreRect; n.Origin = barOrigin; n.BarH = barH;
            if (AnchorValid(ic)) { n.HasAnchor = true; n.Anchor = anchorRect; }
            return n;
        }

        // Salinan ikon dengan id "ti:<serial>"; ikon yang app-nya sudah keluar dibuang (null).
        static Snap Lookup(string id)
        {
            bool gone = false;
            Snap n = null;
            lock (gate)
            {
                TrayIcon ic = BySerial(id);
                if (ic == null) return null;
                if (!Native.IsWindow(ic.Owner)) { FreeIcon(ic); icons.Remove(ic); gone = true; }
                else n = SnapOf(ic);
            }
            if (gone) ScheduleChanged();
            return n;
        }

        static int downSerial;
        static MouseButtons downButton;
        static DateTime lastDown = DateTime.MinValue;
        static int lastDownSerial;
        static MouseButtons lastDownButton;
        static bool downWasDouble;

        // Tombol mouse di ikon tray: diteruskan ke app pemiliknya sebagai pesan callback-nya, seperti Explorer.
        public static void OnMouse(string id, MouseButtons button, bool down)
        {
            if (id != null && id.StartsWith("ti:")) ClearAnchor();   // klik di menu bar: posisi menu bar, bukan panel
            MouseCore(id, button, down);
        }

        static void MouseCore(string id, MouseButtons button, bool down)
        {
            try
            {
                if (button != MouseButtons.Left && button != MouseButtons.Right) return;
                if (id == null || !id.StartsWith("ti:")) return;
                Snap ic = Lookup(id);
                if (ic == null) return;
                HideTip();
                bool left = button == MouseButtons.Left;
                if (down)
                {
                    downWasDouble = ic.Serial == lastDownSerial && button == lastDownButton
                        && (DateTime.Now - lastDown).TotalMilliseconds <= SystemInformation.DoubleClickTime;
                    lastDown = downWasDouble ? DateTime.MinValue : DateTime.Now;
                    lastDownSerial = ic.Serial; lastDownButton = button;
                    downSerial = ic.Serial; downButton = button;
                    Allow(ic);
                    if (downWasDouble) Send(ic, left ? WM_LBUTTONDBLCLK : WM_RBUTTONDBLCLK);
                    else Send(ic, left ? WM_LBUTTONDOWN : WM_RBUTTONDOWN);
                    return;
                }
                if (downSerial != ic.Serial || downButton != button) return;   // ditekan di tempat lain
                downSerial = 0;
                Allow(ic);
                Send(ic, left ? WM_LBUTTONUP : WM_RBUTTONUP);
                if (ic.Version >= 4)
                {
                    if (!left) Send(ic, WM_CONTEXTMENU);
                    else if (!downWasDouble) Send(ic, NIN_SELECT);
                }
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // App butuh izin jadi jendela aktif supaya menunya bisa muncul (wiios yang menerima klik terakhir).
        static void Allow(Snap ic)
        {
            int pid;
            Native.GetWindowThreadProcessId(ic.Owner, out pid);
            if (pid != 0) AllowSetForegroundWindow(pid);
        }

        static void Send(Snap ic, int mouseMsg)
        {
            if (ic.CallbackMsg == 0) return;   // ikon tanpa NIF_MESSAGE
            IntPtr w, l;
            if (ic.Version >= 4 && ic.HasAnchor)
            {
                w = MakeLong(ic.Anchor.X + ic.Anchor.Width / 2, ic.Anchor.Bottom);
                l = MakeLong(mouseMsg, (int)(ic.Id & 0xFFFF));
            }
            else if (ic.Version >= 4)
            {
                RectangleF r = ic.R.Width > 0 ? ic.R : ic.More;
                int x = ic.Origin.X + (int)(r.X + r.Width / 2f), y = ic.Origin.Y + (int)(r.Height > 0 ? r.Bottom : ic.BarH);
                w = MakeLong(x, y);
                l = MakeLong(mouseMsg, (int)(ic.Id & 0xFFFF));
            }
            else { w = (IntPtr)(int)ic.Id; l = (IntPtr)mouseMsg; }
            Native.PostMessage(ic.Owner, (int)ic.CallbackMsg, w, l);
        }

        // Kursor masuk ke ikon: tooltip saja (tidak ada pesan ke app).
        public static void OnHover(Control owner, string id)
        {
            try
            {
                if (id == hoverId) return;
                hoverId = id;
                Snap ic = id != null && id.StartsWith("ti:") ? Lookup(id) : null;
                if (ic == null) { HideTip(); return; }
                // Tidak mengirim WM_MOUSEMOVE ke app: pesan ke jendela pemilik hanya untuk klik nyata.
                if (ic.Tip.Length == 0) { HideTip(); return; }
                if (tip == null) { tip = new ToolTip(); tip.ShowAlways = true; tip.UseAnimation = false; tip.UseFading = false; }
                tipOwner = owner;
                tip.Show(ic.Tip, owner, (int)ic.R.Left, (int)(ic.R.Bottom + 4));
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void HideTip()
        {
            try { if (tip != null && tipOwner != null && !tipOwner.IsDisposed) tip.Hide(tipOwner); } catch { }
        }

        // Ikon di bawah kursor sudah dihapus app-nya (NIM_DELETE di thread tray): tutup tooltip-nya.
        static void HideTipIfGone()
        {
            string id = hoverId;
            if (id == null || !id.StartsWith("ti:") || id == "ti:more") return;
            bool gone;
            lock (gate) gone = BySerial(id) == null;
            if (gone) HideTip();
        }

        // Ikon yang tidak muat: daftar di menu "»". Tiap ikon punya "Buka" (klik) dan "Menu app…" (klik kanan).
        public static ContextMenu OverflowMenu()
        {
            ContextMenu cm = new ContextMenu();
            List<Snap> list = new List<Snap>();
            lock (gate)
            {
                foreach (TrayIcon ic in icons)
                {
                    if (ic.Hidden || ic.Icon == IntPtr.Zero || ic.R != moreRect || moreRect.Width <= 0) continue;
                    list.Add(SnapOf(ic));
                }
            }
            foreach (Snap ic in list)
            {
                int serial = ic.Serial;
                MenuItem mi = new MenuItem(Label(ic).Replace("&", "&&"));
                mi.MenuItems.Add("Buka", delegate { ClickLater(serial, MouseButtons.Left); });
                mi.MenuItems.Add("Menu app…", delegate { ClickLater(serial, MouseButtons.Right); });
                cm.MenuItems.Add(mi);
            }
            if (cm.MenuItems.Count == 0) { MenuItem none = new MenuItem("Tidak ada ikon lain"); none.Enabled = false; cm.MenuItems.Add(none); }
            cm.MenuItems.Add("-");
            cm.MenuItems.Add("Tampilkan taskbar sebentar", delegate { TaskbarHider.PeekTray(); });
            return cm;
        }

        static string Label(Snap ic)
        {
            string t = ic.Tip;
            int nl = t.IndexOf('\n');
            if (nl >= 0) t = t.Substring(0, nl);
            t = t.Trim();
            if (t.Length == 0)
            {
                try
                {
                    int pid;
                    Native.GetWindowThreadProcessId(ic.Owner, out pid);
                    using (Process p = Process.GetProcessById(pid)) t = p.ProcessName;
                }
                catch { t = "App"; }
            }
            if (t.Length > 48) t = t.Substring(0, 46).TrimEnd() + "…";
            return t;
        }

        // Dari menu "»": tunggu menu wiios tertutup dulu, supaya menu milik app tidak langsung kehilangan fokus.
        static void ClickLater(int serial, MouseButtons b)
        {
            Timer t = new Timer();
            t.Interval = 150;
            t.Tick += delegate
            {
                t.Stop(); t.Dispose();
                string id = "ti:" + serial;
                lastDownSerial = 0;
                OnMouse(id, b, true);
                OnMouse(id, b, false);
            };
            t.Start();
        }

        // ---------- panel ikon tray (TrayPanel, thread UI) ----------

        // Satu ikon untuk panel. Bmp adalah salinan milik pemanggil (wajib di-Dispose), bukan Bmp milik menu bar.
        public sealed class PanelIcon { public int Serial; public string Label; public Bitmap Bmp; public bool Hidden; }

        // Sel panel yang terakhir diklik (layar), dipakai 5 dtk untuk posisi menu app dan Shell_NotifyIconGetRect.
        // Dijaga gate.
        static int anchorSerial;
        static Rectangle anchorRect;
        static DateTime anchorUntil = DateTime.MinValue;

        // Di dalam gate.
        static bool AnchorValid(TrayIcon ic) { return ic.Serial == anchorSerial && DateTime.Now < anchorUntil; }

        static void SetAnchor(int serial, Rectangle cell)
        {
            lock (gate) { anchorSerial = serial; anchorRect = cell; anchorUntil = DateTime.Now.AddSeconds(5); }
        }

        static void ClearAnchor() { lock (gate) { anchorSerial = 0; anchorUntil = DateTime.MinValue; } }

        // Semua ikon yang diterima (termasuk yang disembunyikan app-nya lewat NIS_HIDDEN), urutan pemasangan.
        public static List<PanelIcon> PanelIcons()
        {
            List<PanelIcon> list = new List<PanelIcon>();
            List<Snap> snaps = new List<Snap>();
            bool gone = false;
            try
            {
                lock (gate)
                {
                    for (int i = icons.Count - 1; i >= 0; i--)
                        if (!Native.IsWindow(icons[i].Owner)) { FreeIcon(icons[i]); icons.RemoveAt(i); gone = true; }   // app keluar tanpa NIM_DELETE
                    foreach (TrayIcon ic in icons)
                    {
                        if (ic.Icon == IntPtr.Zero) continue;
                        Bitmap b;
                        try { using (Icon ico = System.Drawing.Icon.FromHandle(ic.Icon)) b = ico.ToBitmap(); }
                        catch { b = null; }
                        if (b == null) continue;
                        PanelIcon p = new PanelIcon();
                        p.Serial = ic.Serial; p.Bmp = b; p.Hidden = ic.Hidden;
                        list.Add(p);
                        snaps.Add(SnapOf(ic));
                    }
                }
                for (int i = 0; i < list.Count; i++) list[i].Label = Label(snaps[i]);   // nama proses dibaca di luar gate
            }
            catch (Exception ex) { Program.Log(ex); }
            if (gone) ScheduleChanged();
            return list;
        }

        // Tombol mouse di sel panel (mouse asli, jadi klik ganda dikenali seperti di menu bar). `cell` = sel di layar.
        public static void PanelMouse(int serial, MouseButtons button, bool down, Rectangle cell)
        {
            SetAnchor(serial, cell);
            MouseCore("ti:" + serial, button, down);
        }

        // Dari keyboard (Enter / Shift+F10): satu klik utuh.
        public static void PanelClick(int serial, MouseButtons button, Rectangle cell)
        {
            SetAnchor(serial, cell);
            lastDownSerial = 0;   // bukan klik ganda
            string id = "ti:" + serial;
            MouseCore(id, button, true);
            MouseCore(id, button, false);
        }

        // ---------- P/Invoke ----------

        delegate IntPtr WndProcFn(IntPtr h, uint msg, IntPtr w, IntPtr l);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX
        {
            public int cbSize;
            public uint style;
            public WndProcFn lpfnWndProc;
            public int cbClsExtra, cbWndExtra;
            public IntPtr hInstance, hIcon, hCursor, hbrBackground;
            public string lpszMenuName, lpszClassName;
            public IntPtr hIconSm;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct COPYDATASTRUCT { public IntPtr dwData; public int cbData; public IntPtr lpData; }

        [StructLayout(LayoutKind.Sequential)]
        struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int ptX, ptY; }

        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] static extern ushort RegisterClassEx(ref WNDCLASSEX wc);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool UnregisterClass(string cls, IntPtr hInst);
        [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern IntPtr CreateWindowEx(int exStyle, string cls, string title, int style, int x, int y, int w, int h,
            IntPtr parent, IntPtr menu, IntPtr hInst, IntPtr param);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DefWindowProc(IntPtr h, uint msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetMessage(out MSG m, IntPtr h, uint min, uint max);
        [DllImport("user32.dll")] static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("user32.dll")] static extern void PostQuitMessage(int code);
        [DllImport("user32.dll")] static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] static extern bool KillTimer(IntPtr h, UIntPtr id);
        [DllImport("user32.dll")] static extern bool InSendMessage();
        [DllImport("user32.dll")] static extern IntPtr CopyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr h);
        [DllImport("user32.dll")] static extern bool AllowSetForegroundWindow(int pid);
        [DllImport("user32.dll")] static extern bool ChangeWindowMessageFilterEx(IntPtr h, int msg, int action, IntPtr info);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern IntPtr GetModuleHandle(string name);
    }
}
