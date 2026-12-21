using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Wiios
{
    // Menu bar + Dock di setiap monitor (Settings.AllMonitors, mati secara bawaan).
    // Monitor utama tetap memakai bar & dock milik Program; di sini hanya salinan untuk monitor lain.
    // Tiap salinan terikat ke monitornya lewat nama perangkat (\\.\DISPLAYn), karena objek Screen hanya potret sesaat.
    // Selama fitur mati: tidak ada jendela, tidak ada langganan event, dan semua pemeriksaan di Dock/MenuBar
    // cukup `Monitors.Active == false`, jadi perilakunya sama persis dengan satu monitor.
    internal static class Monitors
    {
        static MenuBar mainBar;
        static Dock mainDock;
        static readonly List<string> devices = new List<string>();
        static readonly List<MenuBar> bars = new List<MenuBar>();
        static readonly List<Dock> docks = new List<Dock>();
        static Timer debounce;
        static bool subscribed, syncing, reloading;
        static readonly HashSet<string> hiddenGone = new HashSet<string>();   // pasangan bar/Dock yang disembunyikan karena monitornya dicabut

        [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, int flags);

        // Ada bar/Dock tambahan yang hidup.
        public static bool Active { get { return devices.Count > 0; } }

        // Dipanggil saat start dan setelah Pengaturan disimpan (kode 1).
        public static void Apply(MenuBar bar, Dock dock)
        {
            mainBar = bar; mainDock = dock;
            try { ApplyCore(); }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void ApplyCore()
        {
            List<string> want = new List<string>();
            if (Settings.AllMonitors)
                foreach (Screen s in Screen.AllScreens)
                    if (!s.Primary && !want.Contains(s.DeviceName)) want.Add(s.DeviceName);

            bool removed = false;
            HashSet<int> dropPx = new HashSet<int>();
            for (int i = devices.Count - 1; i >= 0; i--)
            {
                if (want.Contains(devices[i])) continue;
                if (docks[i].IconPxInUse > 0) dropPx.Add(docks[i].IconPxInUse);
                MenuBar b = bars[i]; Dock d = docks[i];
                devices.RemoveAt(i); bars.RemoveAt(i); docks.RemoveAt(i);
                try { b.Dispose(); } catch (Exception ex) { Program.Log(ex); }   // AppBar-nya dilepas di OnHandleDestroyed
                try { d.Dispose(); } catch (Exception ex) { Program.Log(ex); }
                removed = true;
            }

            // Yang sudah ada cukup ditata ulang (ukuran ikon, resolusi, DPI bisa berubah).
            for (int i = 0; i < devices.Count; i++)
            {
                try
                {
                    if (hiddenGone.Remove(devices[i]))
                    {   // monitor kembali sebelum debounce selesai
                        if (bars[i].IsHandleCreated) Native.ShowWindow(bars[i].Handle, Native.SW_SHOWNA);
                        if (docks[i].IsHandleCreated) Native.ShowWindow(docks[i].Handle, Native.SW_SHOWNA);
                    }
                    bars[i].Relayout(); docks[i].Relayout();
                }
                catch (Exception ex) { Program.Log(ex); }
            }

            bool added = false;
            foreach (string dev in want)
            {
                if (devices.Contains(dev)) continue;
                // Didaftarkan dulu sebelum Show: Relayout pertama Dock baru sudah perlu Active == true.
                MenuBar b = new MenuBar(dev);
                Dock d = new Dock(dev);
                devices.Add(dev); bars.Add(b); docks.Add(d);
                try { b.Show(); d.Show(); } catch (Exception ex) { Program.Log(ex); }
                added = true;
            }

            if (removed && !Active && mainDock != null && !mainDock.IsDisposed)
            {
                // Kembali satu Dock: ikon ukuran milik monitor lain dibuang (32/64 px dipakai bersama, dibiarkan IconCache).
                dropPx.Remove(mainDock.IconPxInUse);
                foreach (int px in dropPx) IconCache.PruneSize(px, new string[0]);
            }
            // Titik "berjalan" Dock utama berganti antara per monitor dan semua jendela.
            if ((added || removed) && mainDock != null && !mainDock.IsDisposed) mainDock.Changed();
            if (added || removed) { IntPtr fg = Native.GetForegroundWindow(); foreach (MenuBar b in bars) b.OnForeground(fg); }

            Subscribe(Settings.AllMonitors);
            TaskbarHider.SyncSecondary();
        }

        static void Subscribe(bool on)
        {
            if (on == subscribed) return;
            subscribed = on;
            if (on)
            {
                SystemEvents.DisplaySettingsChanged += OnDisplayChanged;
                SystemEvents.UserPreferenceChanged += OnPrefChanged;
                Application.ApplicationExit += OnExit;
            }
            else
            {
                SystemEvents.DisplaySettingsChanged -= OnDisplayChanged;
                SystemEvents.UserPreferenceChanged -= OnPrefChanged;
                Application.ApplicationExit -= OnExit;
                if (debounce != null) debounce.Stop();
            }
        }

        // Monitor dicolok/dicabut, resolusi atau monitor utama berganti: Windows mengirim beberapa kabar beruntun,
        // jadi ditunggu tenang 500 ms dulu. Timer hanya hidup selama menunggu.
        static void OnDisplayChanged(object s, EventArgs e)
        {
            Post(delegate
            {
                // Monitor dicabut: sembunyikan segera pasangannya, jangan menunggu debounce (kalau tidak menumpuk di monitor utama).
                for (int i = 0; i < devices.Count; i++)
                {
                    if (Find(devices[i]) != null || hiddenGone.Contains(devices[i])) continue;
                    hiddenGone.Add(devices[i]);
                    if (bars[i].IsHandleCreated) Native.ShowWindow(bars[i].Handle, Native.SW_HIDE);
                    if (docks[i].IsHandleCreated) Native.ShowWindow(docks[i].Handle, Native.SW_HIDE);
                }
                if (debounce == null)
                {
                    debounce = new Timer();
                    debounce.Interval = 500;
                    debounce.Tick += delegate
                    {
                        debounce.Stop();
                        try { ApplyCore(); } catch (Exception ex) { Program.Log(ex); }
                    };
                }
                debounce.Stop(); debounce.Start();
            });
        }

        // Tema/jam/area kerja: Program mengurus bar & Dock utama (dan Dock.Changed menyamakan Dock lain);
        // bar tambahan cukup digambar ulang, dan ditata ulang bila area kerja berubah.
        static void OnPrefChanged(object s, UserPreferenceChangedEventArgs e)
        {
            UserPreferenceCategory cat = e.Category;
            Post(delegate
            {
                for (int i = 0; i < bars.Count; i++)
                {
                    try
                    {
                        if (cat == UserPreferenceCategory.Desktop) { bars[i].Relayout(); docks[i].Relayout(); }
                        else bars[i].Redraw();
                    }
                    catch (Exception ex) { Program.Log(ex); }
                }
            });
        }

        // Dipanggil Program setelah Theme.Refresh: bar tambahan digambar ulang dengan warna tema baru.
        public static void ApplyBarStyle()
        {
            foreach (MenuBar b in bars.ToArray()) if (!b.IsDisposed) { try { b.ApplyStyle(); } catch (Exception ex) { Program.Log(ex); } }
        }

        public static void RedrawBars()
        {
            foreach (MenuBar b in bars.ToArray()) if (!b.IsDisposed) { try { b.Redraw(); } catch (Exception ex) { Program.Log(ex); } }
        }

        static void Post(MethodInvoker a)
        {
            try
            {
                if (mainBar != null && !mainBar.IsDisposed && mainBar.IsHandleCreated) mainBar.BeginInvoke(a);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void OnExit(object s, EventArgs e)
        {
            Subscribe(false);
            for (int i = bars.Count - 1; i >= 0; i--)
            {
                try { bars[i].Dispose(); } catch { }
                try { docks[i].Dispose(); } catch { }
            }
            devices.Clear(); bars.Clear(); docks.Clear();
        }

        // ---------- monitor ----------

        public static Screen Find(string device)
        {
            if (device == null) return null;
            foreach (Screen s in Screen.AllScreens) if (s.DeviceName == device) return s;
            return null;
        }

        // Skala DPI efektif monitor (GetDpiForMonitor); 0 bila tidak terbaca.
        public static float Scale(Rectangle r)
        {
            try
            {
                Native.POINT pt; pt.X = r.Left + r.Width / 2; pt.Y = r.Top + r.Height / 2;
                IntPtr mon = Native.MonitorFromPoint(pt, 2 /* MONITOR_DEFAULTTONEAREST */);
                uint dx, dy;
                if (mon != IntPtr.Zero && Native.GetDpiForMonitor(mon, 0 /* MDT_EFFECTIVE_DPI */, out dx, out dy) == 0 && dx > 0) return dx / 96f;
            }
            catch { }
            return 0;
        }

        static IntPtr MonitorOfRect(Rectangle r)
        {
            if (r.IsEmpty) r = Screen.PrimaryScreen.Bounds;
            Native.POINT pt; pt.X = r.Left + r.Width / 2; pt.Y = r.Top + r.Height / 2;
            return Native.MonitorFromPoint(pt, 2);
        }

        // Jendela yang di-minimize: MonitorFromWindow memakai posisi sebelum di-minimize.
        static IntPtr MonitorOf(IntPtr h) { return h == IntPtr.Zero ? IntPtr.Zero : MonitorFromWindow(h, 2); }

        // ---------- Dock ----------

        // Jendela di monitor Dock ini didahulukan, dan Here = jumlahnya (titik "berjalan" hanya untuk jendela di sini).
        public static void SortByMonitor(List<DockItem> list, Rectangle mon)
        {
            IntPtr me = MonitorOfRect(mon);
            Dictionary<IntPtr, bool> seen = new Dictionary<IntPtr, bool>();
            foreach (DockItem it in list)
            {
                if (it.IsSeparator) continue;
                if (it.Windows.Count == 0) { it.Here = 0; continue; }
                List<IntPtr> here = new List<IntPtr>(), other = new List<IntPtr>();
                foreach (IntPtr h in it.Windows)
                {
                    bool on;
                    if (!seen.TryGetValue(h, out on)) { on = MonitorOf(h) == me; seen[h] = on; }
                    (on ? here : other).Add(h);
                }
                it.Here = here.Count;
                here.AddRange(other);
                it.Windows = here;
            }
        }

        // Klik ikon di Dock monitor ini: jendela app di monitor ini yang diaktifkan, kecuali jendela aktif
        // sudah milik app ini di monitor ini (biar minimize / ganti jendela tetap seperti biasa).
        public static IntPtr PickHere(List<IntPtr> wins, IntPtr fg, Rectangle mon)
        {
            IntPtr me = MonitorOfRect(mon);
            if (fg != IntPtr.Zero && wins.Contains(fg) && MonitorOf(fg) == me) return IntPtr.Zero;
            foreach (IntPtr h in wins) if (MonitorOf(h) == me) return h;
            return IntPtr.Zero;
        }

        static IEnumerable<Dock> AllDocks()
        {
            if (mainDock != null && !mainDock.IsDisposed) yield return mainDock;
            foreach (Dock d in docks.ToArray()) if (!d.IsDisposed) yield return d;
        }

        // Dari Dock utama: lists = daftar jendela dibaca ulang juga (jendela dibuat/ditutup/pindah monitor),
        // selain itu cukup cek tertimpa / sembunyi otomatis (murah, untuk jendela yang sedang digeser).
        public static void MarkDocks(bool lists)
        {
            foreach (Dock d in docks.ToArray())
                if (!d.IsDisposed) { if (lists) d.MarkDirty(); else d.MarkLayoutDirty(); }
        }

        // Jendela aktif yang sedang bergerak pindah ke monitor lain (mis. Win+Shift+panah, tanpa EVENT_SYSTEM_MOVESIZEEND).
        // Murah: satu MonitorFromWindow per kejadian; dipanggil juga saat jendela aktif berganti untuk mencatat posisinya.
        static IntPtr movingWin, movingMon;
        public static bool MovedToOtherMonitor(IntPtr h)
        {
            if (!Active || h == IntPtr.Zero) { movingWin = IntPtr.Zero; return false; }
            IntPtr m = MonitorOf(h);
            bool changed = h == movingWin && m != movingMon;
            movingWin = h; movingMon = m;
            return changed;
        }

        public static void Preview(bool magnify)
        {
            foreach (Dock d in docks.ToArray()) if (!d.IsDisposed) { try { d.Preview(magnify); } catch (Exception ex) { Program.Log(ex); } }
        }

        // Dock utama memuat ulang pins.txt (kode 7, edit manual): Dock lain ikut.
        public static void ReloadPins()
        {
            if (reloading) return;
            reloading = true;
            try { foreach (Dock d in docks.ToArray()) if (!d.IsDisposed) d.ReloadPins(); }
            catch (Exception ex) { Program.Log(ex); }
            finally { reloading = false; }
        }

        // Satu sumber: pins.txt. Dock yang mengubah daftar menyimpannya, Dock lain membacanya ulang.
        public static void PinsSaved(Dock src)
        {
            if (!Active || reloading) return;
            reloading = true;
            try
            {
                foreach (Dock d in AllDocks())
                    if (d != src) d.ReloadPins();   // Dock utama tidak meneruskan lagi (reloading)
            }
            catch (Exception ex) { Program.Log(ex); }
            finally { reloading = false; }
        }

        // Dock membangun ulang daftarnya. Ikon (IconCache, Folders.Icon) dipakai bersama dan bisa di-dispose saat
        // dibangun ulang, jadi Dock lain langsung ikut dibangun ulang (tanpa sempat menggambar ikon lama), lalu
        // ikon dibuang hanya bila tidak dipakai Dock mana pun.
        public static void AfterRebuild(Dock src)
        {
            if (syncing) return;
            syncing = true;
            try
            {
                foreach (Dock d in AllDocks())
                    if (d != src && !d.Dragging && d.IsHandleCreated) d.Rebuild();
                List<string> live = new List<string>();
                HashSet<int> sizes = new HashSet<int>();
                foreach (Dock d in AllDocks())
                {
                    if (d.IconPxInUse > 0) sizes.Add(d.IconPxInUse);
                    foreach (DockItem it in d.Items) if (it.Launch != null && !it.IsFolder) live.Add(it.Launch);
                }
                IconCache.PruneWindows(live);
                foreach (int px in sizes) IconCache.PruneSize(px, live);
                // Ukuran yang tidak dipakai Dock mana pun lagi (ukuran ikon/DPI diganti). 32/64 px dilewati IconCache.
                foreach (int px in new[] { 48, 96, 128, 256 }) if (!sizes.Contains(px)) IconCache.PruneSize(px, new string[0]);
            }
            catch (Exception ex) { Program.Log(ex); }
            finally { syncing = false; }
        }

        // ---------- menu bar ----------

        public static void OnForeground(IntPtr h)
        {
            foreach (MenuBar b in bars.ToArray()) if (!b.IsDisposed) { try { b.OnForeground(h); } catch (Exception ex) { Program.Log(ex); } }
        }

        // Menu bar monitor ini menyatu jadi solid saat ada jendela maximize di monitor ini.
        public static void SetBarSolid(Dock d, bool solid)
        {
            int i = docks.IndexOf(d);
            if (i >= 0 && !bars[i].IsDisposed) bars[i].SetSolid(solid);
        }

        // Dipakai Program.SetFullscreen untuk bar utama: kabar layar penuh hanya berlaku bila jendela aktif
        // memang ada di monitor bar itu (Windows bisa mengabarkannya ke AppBar di monitor lain juga).
        public static bool FullscreenHere(Form bar)
        {
            if (!Active || bar == null) return true;
            IntPtr fg = Native.GetForegroundWindow();
            return fg == IntPtr.Zero || MonitorOf(fg) == MonitorOf(bar.Handle);
        }

        // ABN_FULLSCREENAPP di bar tambahan: hanya bar & Dock monitor itu yang hilang.
        public static void SetFullscreen(MenuBar bar, bool fullscreen)
        {
            int i = bars.IndexOf(bar);
            if (i < 0) return;
            if (fullscreen)
            {
                string cls = WindowTracker.ClassName(Native.GetForegroundWindow());
                if (cls == "Progman" || cls == "WorkerW") return;   // klik desktop sering dilaporkan keliru sebagai layar penuh
                if (!FullscreenHere(bar)) return;
            }
            Native.ShowWindow(bar.Handle, fullscreen ? Native.SW_HIDE : Native.SW_SHOWNA);
            if (!docks[i].IsDisposed) Native.ShowWindow(docks[i].Handle, fullscreen ? Native.SW_HIDE : Native.SW_SHOWNA);
            if (fullscreen) DockPreview.Close();   // pratinjau jendela tidak boleh menggantung di atas game/video
        }
    }
}
