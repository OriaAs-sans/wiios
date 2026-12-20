using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Rak notch jadi "Tote" (docs\keamanan\tote.md): unduhan dan screenshot terbaru masuk rak secara otomatis, dan unduhan
    // yang sedang berjalan tampil di notch. Hanya membaca nama dan ukuran berkas; tidak memindah, menyalin, atau membuka apa pun.
    // FileSystemWatcher berbasis event; timer 1 detik untuk ukuran unduhan hidup HANYA selama ada berkas parsial.
    internal static class Tote
    {
        [DllImport("shell32.dll")] static extern int SHGetKnownFolderPath(ref Guid id, uint flags, IntPtr token, out IntPtr path);
        [DllImport("ole32.dll")] static extern void CoTaskMemFree(IntPtr p);

        static readonly Guid DownloadsId = new Guid("374DE290-123F-4565-9164-39C4925E467B");
        static readonly string[] partialExt = { ".crdownload", ".part", ".tmp", ".download", ".partial", ".opdownload" };

        static readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        static readonly Dictionary<string, long> partials = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        static readonly HashSet<string> pending = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static System.Threading.SynchronizationContext ui;
        static Timer progress, settle;
        static bool on;

        // Dipanggil saat start dan tiap pengaturan dimuat ulang (thread UI).
        public static void Apply()
        {
            bool want = Settings.ToteOn && Settings.NotchShelf && Settings.ShowNotch;
            if (want == on) return;
            on = want;
            if (want) Start(); else Stop();
        }

        static void Start()
        {
            ui = System.Threading.SynchronizationContext.Current;
            foreach (string dir in Folders())
            {
                try
                {
                    FileSystemWatcher w = new FileSystemWatcher(dir);
                    w.IncludeSubdirectories = false;
                    w.NotifyFilter = NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.LastWrite;
                    w.InternalBufferSize = 8192;
                    w.Created += OnFile; w.Renamed += OnFile; w.Changed += OnFile;
                    w.EnableRaisingEvents = true;
                    watchers.Add(w);
                }
                catch (Exception ex) { Program.Log(ex); }
            }
        }

        static void Stop()
        {
            foreach (FileSystemWatcher w in watchers) { w.EnableRaisingEvents = false; w.Dispose(); }
            watchers.Clear();
            partials.Clear(); pending.Clear();
            if (progress != null) progress.Stop();
            if (settle != null) settle.Stop();
            Shelf.SetDownload(null);
        }

        // Unduhan dan screenshot: hanya folder lokal biasa (bukan jaringan).
        static List<string> Folders()
        {
            List<string> list = new List<string>();
            string d = Known(DownloadsId);
            if (d != null) list.Add(d);
            string s = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
            if (Directory.Exists(s)) list.Add(s);
            list.RemoveAll(delegate (string p) { return p.StartsWith(@"\\") || !Directory.Exists(p); });
            return list;
        }

        static string Known(Guid id)
        {
            IntPtr p;
            try
            {
                if (SHGetKnownFolderPath(ref id, 0, IntPtr.Zero, out p) != 0) return null;
                string s = Marshal.PtrToStringUni(p);
                CoTaskMemFree(p);
                return s;
            }
            catch { return null; }
        }

        static bool IsPartial(string path)
        {
            string e = Path.GetExtension(path).ToLowerInvariant();
            foreach (string x in partialExt) if (e == x) return true;
            return false;
        }

        // Thread pool: hanya meneruskan jalur ke thread UI.
        static void OnFile(object sender, FileSystemEventArgs e)
        {
            string path = e.FullPath;
            // Perubahan isi berkas biasa (diedit pengguna) diabaikan: hanya berkas baru/berganti nama, dan ukuran berkas parsial.
            if (e.ChangeType == WatcherChangeTypes.Changed && !IsPartial(path)) return;
            System.Threading.SynchronizationContext c = ui;
            if (c == null) return;
            c.Post(delegate { Handle(path); }, null);
        }

        static void Handle(string path)
        {
            if (!on || Quiet.Active) return;
            if (IsPartial(path))
            {
                long size = 0;
                try { FileInfo fi = new FileInfo(path); if (fi.Exists) size = fi.Length; } catch { }
                partials[path] = size;
                if (partials.Count > 8) return;
                StartProgress();
                return;
            }
            if (partials.Count > 0) { /* unduhan selesai: nama akhir datang sebagai Renamed */ }
            pending.Add(path);
            if (settle == null)
            {
                settle = new Timer();
                settle.Interval = 800;   // beri waktu app menyelesaikan tulisan
                settle.Tick += delegate { settle.Stop(); Flush(); };
            }
            settle.Stop(); settle.Start();
        }

        static void Flush()
        {
            string[] list = new string[pending.Count];
            pending.CopyTo(list);
            pending.Clear();
            foreach (string p in list)
            {
                try
                {
                    FileInfo fi = new FileInfo(p);
                    if (!fi.Exists || fi.Length == 0 || (fi.Attributes & (FileAttributes.Directory | FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    if (DateTime.Now - fi.LastWriteTime < TimeSpan.FromMilliseconds(500)) { pending.Add(p); continue; }   // masih ditulis: periksa lagi
                    Shelf.AddAuto(p);
                }
                catch { }
            }
            if (pending.Count > 0) settle.Start();
        }

        static void StartProgress()
        {
            if (progress == null)
            {
                progress = new Timer();
                progress.Interval = 1000;
                progress.Tick += delegate { Tick(); };
            }
            if (!progress.Enabled) progress.Start();
            Tick();
        }

        static void Tick()
        {
            if (!on) { progress.Stop(); Shelf.SetDownload(null); return; }
            string best = null; long bestSize = -1;
            foreach (string p in new List<string>(partials.Keys))
            {
                long size = -1;
                try { FileInfo fi = new FileInfo(p); if (fi.Exists) size = fi.Length; } catch { }
                if (size < 0) { partials.Remove(p); continue; }
                partials[p] = size;
                if (size > bestSize) { bestSize = size; best = p; }
            }
            if (best == null) { progress.Stop(); Shelf.SetDownload(null); return; }
            string name = Path.GetFileName(best);
            // nama berkas parsial: buang akhiran .crdownload dst. supaya terbaca nama aslinya
            foreach (string x in partialExt) if (name.EndsWith(x, StringComparison.OrdinalIgnoreCase)) { name = name.Substring(0, name.Length - x.Length); break; }
            Shelf.SetDownload("Mengunduh " + name + " \u00B7 " + (bestSize / 1048576.0).ToString("0.0") + " MB");
        }
    }
}
