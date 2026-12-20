using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;

namespace Wiios
{
    // Rak notch: daftar path file/folder yang diseret ke notch untuk ditaruh sementara.
    // Hanya path yang disimpan (file tidak disalin atau dipindah), di memori + %APPDATA%\wiios\shelf.txt.
    // shelf.txt bisa diedit di luar wiios, jadi isinya dianggap tidak tepercaya: tiap baris divalidasi
    // (path absolut lokal/UNC, masih ada di disk; dari shelf.txt: UNC ditolak) dan tidak pernah dijalankan otomatis.
    internal static class Shelf
    {
        public const int Max = 12;

        internal sealed class Item { public string Path, Name; }

        static readonly List<Item> items = new List<Item>();
        static bool loaded;

        public static event Action Changed;   // thread UI

        static string FilePath { get { return System.IO.Path.Combine(Settings.Dir, "shelf.txt"); } }

        public static int Count { get { return items.Count; } }
        public static Item At(int i) { return i >= 0 && i < items.Count ? items[i] : null; }

        // Dibaca sekali, saat rak pertama kali dipakai (lazy).
        public static void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            try
            {
                if (!File.Exists(FilePath)) return;
                FileInfo fi = new FileInfo(FilePath);
                if (fi.Length > 64 * 1024) return;   // bukan buatan wiios: abaikan
                foreach (string line in File.ReadAllLines(FilePath))
                {
                    if (items.Count >= Max) break;
                    string p = Valid(line, true);
                    if (p != null && IndexOf(p) < 0) items.Add(Make(p));
                }
            }
            catch { }
        }

        static string Valid(string p) { return Valid(p, false); }

        // fromFile = baris shelf.txt (tidak tepercaya): path jaringan (UNC) ditolak, dan drive yang bukan disk lokal
        // tidak diperiksa ke disk (drive jaringan/USB yang terputus bisa menahan thread UI lama sekali).
        static string Valid(string p, bool fromFile)
        {
            if (string.IsNullOrEmpty(p)) return null;
            p = p.Trim();
            if (p.Length < 3 || p.Length > 1024) return null;
            if (p.IndexOfAny(System.IO.Path.GetInvalidPathChars()) >= 0) return null;
            if (p.StartsWith(@"\\?\") || p.StartsWith(@"\\.\")) return null;   // namespace perangkat: bukan file biasa
            try
            {
                if (!System.IO.Path.IsPathRooted(p)) return null;
                if (fromFile && (p.StartsWith(@"\\") || p.StartsWith("//"))) return null;
                p = System.IO.Path.GetFullPath(p);
                if (fromFile && p.StartsWith(@"\\")) return null;
                if (fromFile && !FixedDrive(p)) return p;   // dibersihkan nanti oleh Prune (di latar)
                if (!File.Exists(p) && !Directory.Exists(p)) return null;
                return p;
            }
            catch { return null; }
        }

        static bool FixedDrive(string p)
        {
            try { return new DriveInfo(System.IO.Path.GetPathRoot(p)).DriveType == DriveType.Fixed; }
            catch { return false; }
        }

        static Item Make(string p)
        {
            Item it = new Item(); it.Path = p;
            string n = null;
            try { n = System.IO.Path.GetFileName(p.TrimEnd('\\')); } catch { }
            it.Name = string.IsNullOrEmpty(n) ? p : n;
            return it;
        }

        static int IndexOf(string p)
        {
            for (int i = 0; i < items.Count; i++) if (string.Equals(items[i].Path, p, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        // Item baru masuk di depan; yang sudah ada dipindah ke depan. Lebih dari Max: yang paling lama dibuang.
        public static int Add(IEnumerable<string> paths)
        {
            EnsureLoaded();
            int n = 0;
            List<string> list = new List<string>(paths);
            if (list.Count > Max) list.RemoveRange(Max, list.Count - Max);   // ratusan file sekaligus: cukup 12 pertama
            for (int i = list.Count - 1; i >= 0; i--)
            {
                string p = Valid(list[i]);
                if (p == null) continue;
                int at = IndexOf(p);
                if (at >= 0) items.RemoveAt(at);
                items.Insert(0, Make(p));
                n++;
            }
            while (items.Count > Max) items.RemoveAt(items.Count - 1);
            if (n > 0) Commit();
            return n;
        }

        public static void Remove(string p)
        {
            int at = IndexOf(p);
            if (at < 0) return;
            items.RemoveAt(at);
            Commit();
        }

        public static void Clear()
        {
            if (items.Count == 0) return;
            items.Clear();
            Commit();
        }

        // File yang sudah dipindah/dihapus di luar wiios dikeluarkan dari rak.
        // Pemeriksaan disk di thread pool (path lepas/jaringan bisa lama), hasilnya diterapkan di thread UI.
        static bool pruning, pruneAgain;
        public static void Prune()
        {
            SynchronizationContext ui = SynchronizationContext.Current;
            if (ui == null) { PruneNow(); return; }
            if (pruning) { pruneAgain = true; return; }
            pruning = true;
            List<string> paths = new List<string>();
            foreach (Item it in items) paths.Add(it.Path);
            ThreadPool.QueueUserWorkItem(delegate
            {
                List<string> gone = new List<string>();
                foreach (string p in paths)
                {
                    try { if (!File.Exists(p) && !Directory.Exists(p)) gone.Add(p); } catch { }
                }
                ui.Post(delegate
                {
                    pruning = false;
                    int before = items.Count;
                    foreach (string p in gone) { int at = IndexOf(p); if (at >= 0) items.RemoveAt(at); }
                    if (items.Count != before) Commit();
                    if (pruneAgain) { pruneAgain = false; Prune(); }
                }, null);
            });
        }

        static void PruneNow()
        {
            int before = items.Count;
            items.RemoveAll(delegate (Item it) { return !File.Exists(it.Path) && !Directory.Exists(it.Path); });
            if (items.Count != before) Commit();
        }

        static void Commit()
        {
            try
            {
                Directory.CreateDirectory(Settings.Dir);
                List<string> lines = new List<string>();
                foreach (Item it in items) lines.Add(it.Path);
                File.WriteAllLines(FilePath, lines.ToArray());
            }
            catch (Exception e) { Program.Log(e); }
            Action h = Changed;
            if (h != null) h();
        }
    }
}
