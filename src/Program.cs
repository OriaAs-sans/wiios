using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Wiios
{
    internal static class Program
    {
        static MenuBar bar;
        static Receiver receiver;
        static Dock dock;
        static Notch notch;
        static Native.WinEventProc hookProc;
        static readonly List<IntPtr> hooks = new List<IntPtr>();
        static readonly int selfPid = Process.GetCurrentProcess().Id;

        [STAThread]
        static void Main(string[] args)
        {
            Settings.Load();
            // settings.ini sesaat dikunci (antivirus/OneDrive saat login): coba lagi sebentar sebelum menyerah
            for (int i = 0; i < 3 && Settings.LoadFailed; i++) { Thread.Sleep(200); Settings.Load(); }
            // "wiios.exe --restore": kembalikan taskbar ke kondisi semula lalu keluar.
            if (args.Length > 0 && args[0] == "--restore") { TaskbarHider.Restore(); WindowFx.RestoreSystem(); return; }
            // "wiios.exe --settings": aplikasi Pengaturan sebagai proses terpisah
            if (args.Length > 0 && args[0] == "--settings") { SettingsApp.Run(); return; }
            // "wiios.exe --install" / "--uninstall": pasang ke / cabut dari %LOCALAPPDATA%\Programs\wiios (Install.cs).
            if (args.Length > 0 && args[0] == "--install") { Install.RunCli(); return; }
            if (args.Length > 0 && args[0] == "--uninstall") { Install.UninstallCli(); return; }

            bool created;
            Mutex mutex = new Mutex(true, @"Local\wiios.SingleInstance", out created);
            // Dijalankan ulang setelah pemasangan: instance lama sedang keluar, tunggu mutex-nya lepas (maks 10 detik).
            if (!created && Array.IndexOf(args, Install.RelaunchFlag) >= 0)
                for (int i = 0; i < 40 && !created; i++) { mutex.Dispose(); Thread.Sleep(250); mutex = new Mutex(true, @"Local\wiios.SingleInstance", out created); }
            using (mutex)
            {
                if (!created) return;
                // Dijalankan Task Scheduler saat login: bisa lebih awal dari taskbar Explorer. Tunggu shell siap.
                if (Array.IndexOf(args, Autostart.Flag) >= 0) Autostart.WaitForShell();
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += delegate (object s, ThreadExceptionEventArgs e) { Log(e.Exception); };
                AppDomain.CurrentDomain.UnhandledException += delegate (object s, UnhandledExceptionEventArgs e)
                {
                    Log(e.ExceptionObject as Exception);
                    TaskbarHider.Restore();
                    try { WindowFx.RestoreSystem(); } catch { }   // animasi minimize Windows jangan tetap mati setelah crash
                };

                // Sesi sebelumnya mati paksa saat taskbar tersembunyi, lalu "sembunyikan taskbar" dimatikan: pulihkan.
                if (!Settings.HideTaskbar && Settings.TaskbarHiddenByWiios) TaskbarHider.Restore();
                Theme.Refresh();
                bar = new MenuBar();
                dock = new Dock();
                bar.Show();
                dock.Show();
                ApplyNotch();
                receiver = new Receiver();   // perintah dari aplikasi Pengaturan
                if (Settings.HideTaskbar && !Settings.LoadFailed) TaskbarHider.Hide();   // settings.ini terkunci: tunggu nilai asli
                StartHooks();
                WindowFx.ApplySetting(dock);   // animasi jendela; juga memulihkan animasi Windows bila sesi lalu mati paksa
                Monitors.Apply(bar, dock);     // menu bar + Dock di monitor lain (bila "Di semua monitor" menyala)
                if (!Settings.FirstRunDone && !Settings.LoadFailed) Welcome.ShowLater(1200);   // panduan singkat saat pertama dijalankan
                if (Settings.LoadFailed) StartLoadRetry();
                ThreadPool.QueueUserWorkItem(delegate { Autostart.EnsureAtStart(); });   // pastikan tugas 'saat login' ada dan menunjuk ke exe ini
                SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
                SystemEvents.UserPreferenceChanged += OnPrefChanged;
                Quiet.Changed += OnQuietChanged;                            // mode senyap / Penghemat baterai
                SystemEvents.PowerModeChanged += OnPowerChanged;
                ClipHistory.Apply();                                        // pemantau clipboard dan pembersihan otomatis
                Awake.Apply();                                              // aturan jaga layar menyala (jam, app, charger)
                Tote.Apply();
                Bt.Init(bar); Bt.Apply();                                   // Bluetooth: radio, perangkat, intip notch
                LockWatch.Apply();                                          // intip Caps/Num Lock (opt-in)
                // Logoff/shutdown tidak memicu ApplicationExit: kembalikan taskbar di sini juga.
                SystemEvents.SessionEnded += OnSessionEnded;
                Application.ApplicationExit += OnExit;
                Application.Run();
            }
        }

        // Semua hook out-of-context (tidak ada kode yang masuk ke proses lain) dan dipersempit:
        // - foreground & minimize: seluruh sistem, jarang terjadi
        // - show: hanya proses explorer (taskbar muncul lagi, jendela File Explorer baru)
        // - pindah/ubah ukuran: hanya proses milik jendela aktif, dipasang ulang saat jendela aktif berganti
        // Jendela dibuat/ditutup datang lewat shell hook (RegisterShellHookWindow) di MenuBar.
        const uint OutOfContext = 0x0000 | 0x0002; // WINEVENT_OUTOFCONTEXT | WINEVENT_SKIPOWNPROCESS
        static IntPtr explorerHook, locationHook;
        static int locationPid;

        static void StartHooks()
        {
            hookProc = OnWinEvent; // simpan referensi supaya tidak dibuang GC
            hooks.Add(Native.SetWinEventHook(0x0003, 0x0003, IntPtr.Zero, hookProc, 0, 0, OutOfContext)); // foreground
            hooks.Add(Native.SetWinEventHook(0x0016, 0x0017, IntPtr.Zero, hookProc, 0, 0, OutOfContext)); // minimize start/end
            hooks.Add(Native.SetWinEventHook(0x000A, 0x000A, IntPtr.Zero, hookProc, 0, 0, OutOfContext)); // mulai digeser (zona snap)
            hooks.Add(Native.SetWinEventHook(0x000B, 0x000B, IntPtr.Zero, hookProc, 0, 0, OutOfContext)); // selesai digeser (Dock per monitor, zona snap)
            HookExplorer();
            HookLocation(Native.GetForegroundWindow());
        }

        public static void HookExplorer()
        {
            if (explorerHook != IntPtr.Zero) Native.UnhookWinEvent(explorerHook);
            explorerHook = IntPtr.Zero;
            int pid;
            IntPtr tray = TrayHost.ExplorerTray();   // bukan jendela tiruan wiios (ikon tray di menu bar)
            if (tray == IntPtr.Zero) return;
            Native.GetWindowThreadProcessId(tray, out pid);
            explorerHook = Native.SetWinEventHook(0x8002, 0x8002, IntPtr.Zero, hookProc, (uint)pid, 0, OutOfContext);
        }

        static void HookLocation(IntPtr fg)
        {
            int pid = 0;
            if (fg != IntPtr.Zero) Native.GetWindowThreadProcessId(fg, out pid);
            if (pid == locationPid) return;
            if (locationHook != IntPtr.Zero) Native.UnhookWinEvent(locationHook);
            locationHook = IntPtr.Zero;
            locationPid = pid;
            if (pid != 0 && pid != selfPid)
                locationHook = Native.SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, hookProc, (uint)pid, 0, OutOfContext);
        }

        static void OnWinEvent(IntPtr hook, uint evt, IntPtr hwnd, int idObject, int idChild, uint thread, uint time)
        {
            // Dipanggil dari dalam GetMessage, bukan WndProc: pengecualian di sini tidak ditangkap ThreadException dan mematikan proses.
            try { OnWinEventCore(evt, hwnd, idObject, idChild); }
            catch (Exception ex) { Log(ex); }
        }

        static void OnWinEventCore(uint evt, IntPtr hwnd, int idObject, int idChild)
        {
            if (evt == 0x0003)
            {
                bar.OnForeground(hwnd); HookLocation(hwnd);
                Quiet.Check();   // layar penuh / presentasi / jangan ganggu: Windows tidak mengirim kabar, jadi dicek saat jendela aktif berganti
                TrayHost.EnsureFirst(false);   // ikon tray: jendela penerima tetap ditemukan lebih dulu dari taskbar Explorer
                WindowFx.OnForeground(hwnd);   // jendela pertama app yang baru diluncurkan dari Dock
                Media.Recheck();   // data lagu browser yang dijeda bisa basi bila tab aktif berganti
                if (notch != null && !notch.IsDisposed) notch.FollowForeground(hwnd);   // hanya berbuat bila "ikuti monitor aktif" menyala
                // jendela aktif yang belum dikenal (mis. muncul lagi dari tray): baca ulang daftar app
                Monitors.MovedToOtherMonitor(hwnd);   // catat monitor jendela aktif (Dock per monitor)
                if (!WindowTracker.IsKnown(hwnd) && WindowTracker.IsAppWindow(hwnd)) dock.MarkDirty(); else dock.MarkPlacementDirty();
                return;
            }
            if (idObject != 0 || idChild != 0) return; // hanya jendela itu sendiri, bukan kursor/kontrol di dalamnya
            // Jendela anak (panel browser, tab Explorer, scroll) ikut melapor pindah/ukuran: tidak relevan untuk Dock.
            if ((Native.GetWindowLong(hwnd, Native.GWL_STYLE) & Native.WS_CHILD) != 0) return;
            if (evt == 0x8002) { TaskbarHider.OnShown(hwnd); if (WindowTracker.IsAppWindow(hwnd)) dock.MarkDirty(); return; }
            // Selesai digeser/diubah ukuran: sekali per gerakan. Hanya Dock per monitor yang perlu (jendela bisa pindah monitor).
            if (evt == 0x000A) { SnapZones.Begin(hwnd); return; }
            if (evt == 0x000B) { SnapZones.End(hwnd); WindowFx.OnWindowChanged(hwnd); if (Monitors.Active) dock.MarkDirty(); return; }
            // Geser/ubah ukuran memicu puluhan event per detik: hanya jendela aktif yang relevan.
            if (evt == 0x800B && hwnd != Native.GetForegroundWindow()) return;
            if (evt == 0x0016) WindowFx.OnMinimizeStart(hwnd); else if (evt == 0x0017) WindowFx.OnMinimizeEnd(hwnd);
            // pindah/ukuran hanya mengubah "apakah dock tertimpa", bukan daftar aplikasi (kecuali jendela pindah monitor)
            if (evt == 0x800B) { WindowFx.OnWindowChanged(hwnd); if (Monitors.MovedToOtherMonitor(hwnd)) dock.MarkDirty(); else dock.MarkLayoutDirty(); return; }
            dock.MarkPlacementDirty();   // minimize/pulih: titik per monitor dibaca ulang bila Dock per monitor menyala
        }

        public static void OnShellEvent() { dock.MarkDirty(); Media.Poke(); }

        // Judul jendela berubah (lagu berganti, tab browser pindah): hanya notch yang perlu tahu.
        public static void OnTitleChanged(IntPtr h) { Media.OnTitleChanged(h); WindowFx.OnWindowChanged(h); }   // Media: hanya mode cadangan; WindowFx: potret ulang jendela aktif

        // Tepi atas tengah disentuh saat notch tersembunyi: buka panel cepat (timer fokus).
        public static void OpenNotchQuick() { if (notch != null && !notch.IsDisposed) notch.OpenQuickPanel(); }

        static bool mediaStarted;

        static void ApplyNotch()
        {
            if (Settings.ShowNotch)
            {
                if (!mediaStarted) { mediaStarted = true; Media.Start(bar); }   // data lagu hanya dibaca bila notch dipakai
                if (notch == null || notch.IsDisposed) { notch = new Notch(); notch.Show(); notch.KeepAboveBar(); }
            }
            else
            {
                if (notch != null) { notch.Dispose(); notch = null; }
                if (mediaStarted) { mediaStarted = false; Media.Stop(); }
            }
        }

        public static void Trace(string s)
        {
            try { File.AppendAllText(Path.Combine(Settings.Dir, "trace.log"), DateTime.Now.ToString("HH:mm:ss.fff") + " " + s + Environment.NewLine); } catch { }
        }

        // Pesan dari aplikasi Pengaturan. Isinya hanya kode perintah; tidak ada data dari luar yang dijalankan.
        public static void OnWiiosMessage(int code)
        {
            switch (code)
            {
                case 1:
                    bool full = forceFull; forceFull = false;
                    bool wasHidden = Settings.HideTaskbar, oldAll = Settings.AllMonitors, oldTray = Settings.TrayIcons, oldFx = Settings.WindowFx;
                    int oldSize = Settings.IconSize; float oldMag = Settings.Magnify; string oldAuto = Settings.DockAutohide;
                    string oldNotch = NotchKey(), oldBarStyle = Settings.BarStyle;
                    Settings.Load();
                    if (wasHidden != Settings.HideTaskbar) { if (Settings.HideTaskbar) TaskbarHider.Hide(); else TaskbarHider.Restore(); }
                    else if (full && Settings.HideTaskbar) TaskbarHider.Hide();
                    bool magChg = Math.Abs(oldMag - Settings.Magnify) > 0.001f;
                    bool dockChg = oldSize != Settings.IconSize || magChg || oldAuto != Settings.DockAutohide;
                    if (full || wasHidden != Settings.HideTaskbar || oldAll != Settings.AllMonitors || oldTray != Settings.TrayIcons)
                    {
                        TrayHost.Apply();   // "Ikon tray di menu bar" nyala/mati tanpa restart
                        bar.Relayout();
                        dock.Relayout();
                        Monitors.Apply(bar, dock);
                    }
                    else
                    {   // geseran slider: kerjakan hanya yang berubah supaya Dock tidak patah-patah
                        bar.Redraw();
                        if (dockChg) { dock.Relayout(); Monitors.Apply(bar, dock); }
                    }
                    ApplyNotch();
                    Quiet.Check();                  // pengaturan mode senyap berubah
                    CaptureGuard.ApplyAll();        // sembunyi dari tangkap layar nyala/mati
                    Awake.Apply();                  // aturan jaga layar menyala
                    Tote.Apply();                   // unduhan dan screenshot terbaru masuk rak
                    Bt.Apply(); LockWatch.Apply();  // Bluetooth dan intip Caps/Num Lock
                    if (oldBarStyle != Settings.BarStyle) { bar.ApplyStyle(); Monitors.ApplyBarStyle(); RelayoutSoon(); }   // gaya menu bar
                    ClipHistory.Apply();            // riwayat clipboard nyala/mati, batas waktu
                    bar.ApplyMission();             // hotkey Mission Control nyala/mati
                    if (notch != null && !notch.IsDisposed) notch.ApplySettings();   // OSD & ikuti monitor tanpa restart
                    if (full || oldFx != Settings.WindowFx) WindowFx.ApplySetting(dock);   // animasi jendela nyala/mati tanpa restart
                    if (!Settings.DockPreview) DockPreview.Close();   // pratinjau jendela dimatikan: tutup yang sedang tampil
                    // Pratinjau langsung: tunjukkan bagian yang baru diubah, walau sedang tertutup jendela lain.
                    if (oldSize != Settings.IconSize || magChg || oldAuto != Settings.DockAutohide)
                        dock.Preview(magChg);
                    if (oldNotch != NotchKey() && notch != null && !notch.IsDisposed) notch.PreviewSettings();
                    if (full || wasHidden != Settings.HideTaskbar || oldAll != Settings.AllMonitors || oldTray != Settings.TrayIcons)
                        RelayoutSoon();   // area kerja baru diperbarui Windows sesaat setelah taskbar muncul/hilang
                    break;
                case 2: TidyDesktop(); break;
                case 3: UntidyDesktop(); break;
                case 4: ReimportPins(); break;
                case 5: EditPins(); break;
                case 6: RestoreFolderPins(true); break;
                case 7: dock.ReloadPins(); break;   // daftar Dock diubah dari Pengaturan
                case 8: Welcome.ShowGuide(); break; // "Tampilkan panduan lagi" dari Pengaturan > Tentang
                case 9: ClipHistory.ClearAll(); break;   // "Hapus semua riwayat clipboard" dari Pengaturan
            }
        }

        // settings.ini terkunci saat start: coba baca lagi tiap 2 detik; bila berhasil, terapkan semuanya.
        static bool forceFull;
        static System.Windows.Forms.Timer loadRetry;

        static void StartLoadRetry()
        {
            loadRetry = new System.Windows.Forms.Timer();
            loadRetry.Interval = 2000;
            loadRetry.Tick += delegate
            {
                Settings.Load();
                if (Settings.LoadFailed) return;
                loadRetry.Stop(); loadRetry.Dispose(); loadRetry = null;
                forceFull = true;
                OnWiiosMessage(1);
                if (!Settings.FirstRunDone) Welcome.ShowLater(1200);
            };
            loadRetry.Start();
        }

        static string NotchKey() { return Settings.NotchPause + "|" + Settings.NotchPeek + "|" + Settings.NotchBars + "|" + Settings.NotchOsd; }

        public static void SetBarSolid(bool solid) { if (bar != null) bar.SetSolid(solid); }

        public static void ToggleTaskbar()
        {
            Settings.HideTaskbar = !Settings.HideTaskbar;
            Settings.Save();
            if (Settings.HideTaskbar) TaskbarHider.Hide(); else TaskbarHider.Restore();
            RelayoutSoon();
        }

        // pins.txt diedit manual: Dock dimuat ulang begitu berkas disimpan (Notepad Windows 11 bisa langsung
        // menyerahkan berkas ke jendela lain, jadi menunggu prosesnya selesai tidak bisa diandalkan).
        static FileSystemWatcher pinsWatcher;
        static System.Windows.Forms.Timer pinsReload;
        public static DateTime LastOwnPinsSave;

        public static void EditPins()
        {
            string path = Path.Combine(Settings.Dir, "pins.txt");
            try
            {
                if (!File.Exists(path)) { List<PinSpec> cur = Settings.LoadPins(); if (cur != null) Settings.SavePins(cur); }
                if (pinsWatcher == null)
                {
                    pinsReload = new System.Windows.Forms.Timer();
                    pinsReload.Interval = 400;
                    pinsReload.Tick += delegate { pinsReload.Stop(); dock.ReloadPins(); };
                    pinsWatcher = new FileSystemWatcher(Settings.Dir, "pins.txt");
                    pinsWatcher.NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size;
                    pinsWatcher.SynchronizingObject = dock;
                    FileSystemEventHandler h = delegate
                    {
                        if ((DateTime.Now - LastOwnPinsSave).TotalMilliseconds < 1500) return;   // simpanan wiios sendiri
                        pinsReload.Stop(); pinsReload.Start();
                    };
                    pinsWatcher.Changed += h;
                    pinsWatcher.Created += h;
                    pinsWatcher.Renamed += delegate { if ((DateTime.Now - LastOwnPinsSave).TotalMilliseconds < 1500) return; pinsReload.Stop(); pinsReload.Start(); };
                    pinsWatcher.EnableRaisingEvents = true;
                }
                using (Process.Start("notepad.exe", "\"" + path + "\"")) { }
            }
            catch (Exception ex) { Log(ex); }
        }

        static FolderPopover folderPop;
        public static bool FolderOpen { get { return folderPop != null && !folderPop.IsDisposed && folderPop.Visible; } }
        public static void OnFolderClosed() { if (dock != null && !dock.IsDisposed) dock.MarkLayoutDirty(); }

        public static void OpenFolder(string name, Point iconCenter, bool rename)
        {
            // Klik ikon folder yang sama saat folder terbuka = tutup (seperti macOS).
            if (!rename && OutsideClick.JustClosed("folder:" + name)) return;
            if (folderPop != null && !folderPop.IsDisposed && folderPop.IsOpenFor(name) && !rename) { folderPop.CloseNow(); return; }
            if (folderPop == null || folderPop.IsDisposed) folderPop = new FolderPopover();
            folderPop.Open(name, iconCenter, rename);
        }

        public static void DockChanged() { dock.Changed(); }
        public static void PinToDock(string launch) { dock.AddPin(launch); }
        public static void RenameFolderPin(string oldName, string newName) { dock.RenamePin(oldName, newName); }

        static TidySheet tidySheet;

        public static void TidyDesktop()
        {
            if (tidySheet != null && !tidySheet.IsDisposed && tidySheet.Visible) return;   // sudah terbuka
            List<DesktopEntry> entries = DesktopTidy.Scan();
            TidySheet sheet = tidySheet = new TidySheet(entries, delegate (List<string> folders)
            {
                foreach (string name in folders) dock.AddPin(Folders.Prefix + name);
                dock.Changed();
            });
            sheet.Open();
        }

        public static void UntidyDesktop()
        {
            if (MessageBox.Show("Kembalikan semua shortcut yang dirapikan wiios ke Desktop?", "wiios", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, MessageBoxOptions.DefaultDesktopOnly) != DialogResult.Yes) return;
            int n = DesktopTidy.Restore();
            dock.PruneEmptyFolders();
            MessageBox.Show(n + " shortcut dikembalikan ke Desktop.", "wiios", MessageBoxButtons.OK,
                MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
        }

        // Perintah dari pencarian. Yang butuh kursor teks di app (emoji, clipboard) diberi jeda singkat
        // supaya fokus sempat kembali ke app sebelumnya setelah pencarian tertutup.
        public static void RunCommand(string id)
        {
            switch (id)
            {
                case "lock": Native.LockWorkStation(); break;
                case "sleep": Application.SetSuspendState(PowerState.Suspend, false, false); break;
                case "restart": ConfirmPower("/r /t 0", "Restart komputer sekarang?"); break;
                case "shutdown": ConfirmPower("/s /t 0", "Matikan komputer sekarang?"); break;
                case "clipboard": Later(delegate { KeyInput.Win(0x56); }); break;
                case "emoji": Later(delegate { KeyInput.Win(0xBE); }); break;
                case "screenshot": Shell.Open("ms-screenclip:"); break;
                case "taskview": KeyInput.Win(0x09); break;
                case "widgets": KeyInput.Win(0x57); break;
                case "start": Later(delegate { KeyInput.Tap(0x5B); }); break;
                case "tray": TaskbarHider.PeekTray(); break;
                case "tidy": TidyDesktop(); break;
                case "settings": OpenSettings(); break;
                case "arrange-left": Later(delegate { IntPtr f = Native.GetForegroundWindow(); if (WindowTracker.IsAppWindow(f)) WindowOps.Place(f, "left"); }); break;
                case "arrange-right": Later(delegate { IntPtr f = Native.GetForegroundWindow(); if (WindowTracker.IsAppWindow(f)) WindowOps.Place(f, "right"); }); break;
                case "arrange-2": Later(delegate { WindowArrange.Run("2"); }); break;
                case "arrange-3": Later(delegate { WindowArrange.Run("3"); }); break;
                case "arrange-4": Later(delegate { WindowArrange.Run("4"); }); break;
                case "arrange-undo": Later(delegate { WindowArrange.Run("undo"); }); break;
                case "picker": Later(delegate { ColorPicker.Open(); }); break;
                case "croplock": Later(delegate { CropLock.Begin(); }); break;
                case "croplock-close": CropLock.CloseAll(); break;
                case "newfile": Later(delegate { ShowNewFile(); }); break;
            }
        }

        static void Later(MethodInvoker a)
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 200;
            t.Tick += delegate { t.Stop(); t.Dispose(); a(); };
            t.Start();
        }

        static void ConfirmPower(string args, string question)
        {
            if (MessageBox.Show(question, "wiios", MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                    MessageBoxDefaultButton.Button2, MessageBoxOptions.DefaultDesktopOnly) != DialogResult.Yes) return;
            ProcessStartInfo psi = new ProcessStartInfo("shutdown.exe", args);
            psi.CreateNoWindow = true; psi.UseShellExecute = false;
            using (Process.Start(psi)) { }
        }

        // Aplikasi Pengaturan berjalan sebagai proses terpisah: tidak memakan RAM wiios saat ditutup.
        public static void OpenSettings() { OpenSettings(null); }

        // page: halaman awal Pengaturan (hanya huruf kecil a-z, mis. "notch").
        public static void OpenSettings(string page)
        {
            try
            {
                string arg = "--settings";
                if (page != null && System.Text.RegularExpressions.Regex.IsMatch(page, "^[a-z]{1,16}$")) arg += " " + page;
                ProcessStartInfo psi = new ProcessStartInfo(Application.ExecutablePath, arg);
                psi.UseShellExecute = false;
                using (Process.Start(psi)) { }
            }
            catch (Exception ex) { Log(ex); }
        }

        static ControlCenter control;
        static System.Windows.Forms.Timer controlDispose;

        public static void ShowControlCenter(int rightEdge, int top)
        {
            // Klik ikon Wi-Fi lagi saat panel terbuka = tutup.
            if (OutsideClick.JustClosed("bar:quick")) return;
            if (control != null && !control.IsDisposed && control.Visible) { control.Close2(); return; }
            if (controlDispose != null) controlDispose.Stop();
            if (control == null || control.IsDisposed) control = new ControlCenter();
            control.Open(rightEdge, top);
        }

        // Panel dibuang 30 detik setelah ditutup, supaya membukanya lagi tetap cepat tapi tidak menetap di memori.
        public static void ControlCenterClosed()
        {
            if (controlDispose == null)
            {
                controlDispose = new System.Windows.Forms.Timer();
                controlDispose.Interval = 30000;
                controlDispose.Tick += delegate
                {
                    controlDispose.Stop();
                    if (control != null && !control.IsDisposed && !control.Visible) { control.Dispose(); control = null; GC.Collect(); }
                };
            }
            controlDispose.Stop();
            controlDispose.Start();
        }

        static Launcher launcher;

        // Pencarian dalam mode "tambah ke Dock" (dari klik kanan Dock).
        public static void AddAppToDock()
        {
            if (launcher != null && !launcher.IsDisposed && launcher.Visible) launcher.Close2();
            if (launcher == null || launcher.IsDisposed) launcher = new Launcher();
            launcher.Open(true);
        }

        public static void ShowLauncher()
        {
            // Ikon cari / Win+Alt+Spasi saat pencarian terbuka = tutup.
            if (OutsideClick.JustClosed("bar:search")) return;
            if (launcher != null && !launcher.IsDisposed && launcher.Visible) { launcher.Close2(); return; }
            if (launcher == null || launcher.IsDisposed) launcher = new Launcher();
            launcher.Open();
        }

        // Pencarian langsung berisi "clip" (riwayat clipboard), dari Pintasan di notch.
        public static void ShowClipHistory()
        {
            if (launcher == null || launcher.IsDisposed) launcher = new Launcher();
            launcher.OpenQuery("clip");
        }

        // Pencarian langsung berisi "baru" (daftar templat file baru).
        public static void ShowNewFile()
        {
            if (launcher == null || launcher.IsDisposed) launcher = new Launcher();
            launcher.OpenQuery("baru");
        }

        public static void ReimportPins()
        {
            if (MessageBox.Show("Ganti daftar app di Dock dengan pin dari taskbar Windows?\n\nFolder wiios tetap dipertahankan.", "wiios", MessageBoxButtons.YesNo,
                    MessageBoxIcon.Question, MessageBoxDefaultButton.Button2, MessageBoxOptions.DefaultDesktopOnly) != DialogResult.Yes) return;
            Settings.ImportTaskbarPins();
            dock.ReloadPins();
            RestoreFolderPins(false);   // folder wiios tidak ada di taskbar Windows: jangan ikut hilang dari Dock
        }

        // Folder wiios tetap ada di disk walau ikonnya hilang dari Dock (mis. setelah "Ambil ulang pin").
        // Ini memasang lagi semua folder yang berisi ke Dock. Tidak memindah atau menghapus apa pun.
        public static void RestoreFolderPins(bool tell)
        {
            int n = 0;
            foreach (string name in Folders.AllNames())
            {
                if (Folders.Items(name).Count == 0) continue;
                if (dock.HasPin(Folders.Prefix + name)) continue;
                dock.AddPin(Folders.Prefix + name);
                n++;
            }
            if (tell)
                MessageBox.Show(n == 0 ? "Semua folder sudah ada di Dock." : n + " folder dikembalikan ke Dock.", "wiios",
                    MessageBoxButtons.OK, MessageBoxIcon.Information, MessageBoxDefaultButton.Button1, MessageBoxOptions.DefaultDesktopOnly);
        }

        // Sembunyikan bar & dock saat ada aplikasi layar penuh (video, game, presentasi).
        public static void SetFullscreen(Form f, bool fullscreen)
        {
            if (fullscreen)
            {
                string cls = WindowTracker.ClassName(Native.GetForegroundWindow());
                if (cls == "Progman" || cls == "WorkerW") return; // klik desktop sering dilaporkan keliru sebagai layar penuh
                if (!Monitors.FullscreenHere(f)) return;          // layar penuh di monitor lain (bila "Di semua monitor")
            }
            // Menu bar dan dock ikut hilang selama ada aplikasi layar penuh (video, game, presentasi).
            Native.ShowWindow(bar.Handle, fullscreen ? Native.SW_HIDE : Native.SW_SHOWNA);
            Native.ShowWindow(dock.Handle, fullscreen ? Native.SW_HIDE : Native.SW_SHOWNA);
            if (notch != null && !notch.IsDisposed) { notch.HideForFullscreen(fullscreen); if (!fullscreen) notch.KeepAboveBar(); }
            if (fullscreen)
            {   // panel yang terbuka ikut ditutup supaya tidak menggantung di atas game/video
                DockPreview.Close();
                if (control != null && !control.IsDisposed) control.Close2();
                if (launcher != null && !launcher.IsDisposed) launcher.Close2();
                if (folderPop != null && !folderPop.IsDisposed) folderPop.CloseNow();
            }
        }

        static void RelayoutSoon()
        {
            System.Windows.Forms.Timer t = new System.Windows.Forms.Timer();
            t.Interval = 400;
            t.Tick += delegate { t.Stop(); t.Dispose(); bar.Relayout(); dock.Relayout(); };
            t.Start();
        }

        static void OnDisplayChanged(object s, EventArgs e)
        {
            bar.BeginInvoke(new MethodInvoker(delegate
            {
                WindowTracker.ScreensChanged(); bar.Relayout(); dock.Relayout();
                if (notch != null && !notch.IsDisposed) notch.Relayout();
            }));
        }

        static void OnPrefChanged(object s, UserPreferenceChangedEventArgs e)
        {
            UserPreferenceCategory cat = e.Category;
            bar.BeginInvoke(new MethodInvoker(delegate
            {
                if (cat == UserPreferenceCategory.Locale)
                {   // format jam 12/24 jam atau zona waktu berubah
                    System.Globalization.CultureInfo.CurrentCulture.ClearCachedData();
                    TimeZoneInfo.ClearCachedData();
                    bar.Redraw();
                }
                if (cat == UserPreferenceCategory.Desktop) { bar.Relayout(); dock.Relayout(); }   // area kerja/taskbar berubah
                bool was = Theme.Dark;
                Color accent = Theme.Accent;
                Theme.Refresh();
                // ikon folder ikut warna tema, jadi dock dibangun ulang (bukan sekadar digambar ulang)
                if (was != Theme.Dark || accent != Theme.Accent)
                {
                    bar.Redraw(); dock.Changed();
                    Monitors.RedrawBars();   // bar di monitor lain (Monitors mendengar event ini sebelum tema diperbarui)
                    if (notch != null && !notch.IsDisposed) notch.Redraw();   // bayangan dan garis tepi notch ikut tema
                }
            }));
        }

        // Intip teks di notch (Caps Lock, Bluetooth, mode pesawat).
        public static void PeekNotch(string title, string sub) { if (notch != null && !notch.IsDisposed) notch.PeekNote(title, sub); }

        public static void SetClipboardWatch(bool on) { if (receiver != null) receiver.SetClip(on); }

        static void OnQuietChanged()
        {
            try { bar.BeginInvoke(new MethodInvoker(QuietApply)); } catch { }   // jangan bekerja di dalam getter yang sedang dipakai menggambar
        }

        static void QuietApply()
        {
            if (Quiet.Active) OutsideClick.DropHook();
            if (notch != null && !notch.IsDisposed) notch.ApplyQuiet();
            MissionControl.CloseIfQuiet();
        }

        static void OnPowerChanged(object s, PowerModeChangedEventArgs e)
        {
            try { bar.BeginInvoke(new MethodInvoker(delegate { Quiet.Check(); Awake.Apply(); })); } catch { }
        }

        static void OnSessionEnded(object s, SessionEndedEventArgs e) { TaskbarHider.Restore(); WindowFx.Shutdown(); }

        static void OnExit(object s, EventArgs e)
        {
            SystemEvents.SessionEnded -= OnSessionEnded;
            try { Media.Stop(); } catch { }
            foreach (IntPtr h in hooks) if (h != IntPtr.Zero) Native.UnhookWinEvent(h);
            if (explorerHook != IntPtr.Zero) Native.UnhookWinEvent(explorerHook);
            if (locationHook != IntPtr.Zero) Native.UnhookWinEvent(locationHook);
            SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
            SystemEvents.UserPreferenceChanged -= OnPrefChanged;
            SystemEvents.PowerModeChanged -= OnPowerChanged;
            Quiet.Changed -= OnQuietChanged;
            WindowFx.Shutdown();
            TaskbarHider.Restore();
        }

        internal static void Log(Exception ex)
        {
            if (ex == null) return;
            try
            {
                // Pembatas laju: maks 20 entri per menit, sisanya dibuang diam-diam.
                lock (logGate)
                {
                    DateTime now = DateTime.Now;
                    if ((now - logWindow).TotalSeconds >= 60) { logWindow = now; logCount = 0; }
                    if (++logCount > 20) return;
                    Directory.CreateDirectory(Settings.Dir);
                    string path = Path.Combine(Settings.Dir, "error.log");
                    // Rotasi: lebih dari 1 MB dipindah ke error.log.old (menimpa yang lama).
                    try
                    {
                        FileInfo fi = new FileInfo(path);
                        if (fi.Exists && fi.Length > 1024 * 1024) File.Copy(path, path + ".old", true);
                        if (fi.Exists && fi.Length > 1024 * 1024) File.Delete(path);
                    }
                    catch { }
                    File.AppendAllText(path, now.ToString("s") + "  " + ex + Environment.NewLine);
                }
            }
            catch { }
        }

        static readonly object logGate = new object();
        static DateTime logWindow = DateTime.MinValue;
        static int logCount;
    }
}
