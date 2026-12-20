using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using Microsoft.VisualBasic.FileIO;

namespace Wiios
{
    // Folder ala HP. Tiap folder = folder sungguhan berisi shortcut di %APPDATA%\wiios\folders\<nama>,
    // plus file ".order" untuk urutan. Bisa dibuka dan dirapikan juga lewat Explorer.
    internal static class Folders
    {
        public static string Root { get { return Path.Combine(Settings.Dir, "folders"); } }
        public static int Version;   // naik setiap isi folder berubah (untuk cache ikon)

        public const string Prefix = "folder:";
        public static bool IsFolder(string launch) { return launch != null && launch.StartsWith(Prefix, StringComparison.Ordinal) && ValidName(launch.Substring(Prefix.Length)); }
        public static string NameOf(string launch) { return launch.Substring(Prefix.Length); }

        // Nama folder harus nama berkas biasa (tanpa \ / : .. dsb). Mencegah baris "folder:..\..\Dokumen" di pins.txt
        // membuat wiios memindah/menghapus folder di luar %APPDATA%\wiios\folders.
        static bool ValidName(string name) { return !string.IsNullOrEmpty(name) && name == SafeName(name); }

        static string DirOf(string name)
        {
            if (!ValidName(name)) throw new ArgumentException("Nama folder tidak sah: " + name);
            return Path.Combine(Root, name);
        }

        // Semua folder wiios yang ada di disk (nama yang sah saja).
        public static List<string> AllNames()
        {
            List<string> names = new List<string>();
            try
            {
                if (Directory.Exists(Root))
                    foreach (string d in Directory.GetDirectories(Root))
                    {
                        string n = Path.GetFileName(d);
                        if (ValidName(n)) names.Add(n);
                    }
            }
            catch { }
            names.Sort(StringComparer.CurrentCultureIgnoreCase);
            return names;
        }

        public static bool Exists(string name) { return ValidName(name) && Directory.Exists(Path.Combine(Root, name)); }

        // true bila `path` berada di dalam folder `root` (setelah dinormalkan; "..\" tidak bisa lolos).
        public static bool IsUnder(string path, string root)
        {
            try
            {
                string full = LongPath(Path.GetFullPath(path));
                string r = LongPath(Path.GetFullPath(root)).TrimEnd('\\') + "\\";
                return full.StartsWith(r, StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern int GetLongPathName(string shortPath, System.Text.StringBuilder longPath, int size);

        // Bentuk panjang (bukan 8.3 seperti DOWNLO~1) dari path penuh. Bagian yang belum ada dibiarkan apa adanya:
        // induk terdekat yang ada dinormalkan, sisanya ditempel kembali.
        public static string LongPath(string full)
        {
            try
            {
                string rest = "", cur = full;
                for (int guard = 0; guard < 64 && !string.IsNullOrEmpty(cur); guard++)
                {
                    System.Text.StringBuilder sb = new System.Text.StringBuilder(1024);
                    int n = GetLongPathName(cur, sb, sb.Capacity);
                    if (n > 0 && n < sb.Capacity) return sb.ToString() + rest;
                    string parent = Path.GetDirectoryName(cur);
                    if (string.IsNullOrEmpty(parent)) break;
                    rest = "\\" + Path.GetFileName(cur) + rest;
                    cur = parent;
                }
            }
            catch { }
            return full;
        }

        public static List<string> Items(string name)
        {
            List<string> result = new List<string>();
            if (!Exists(name)) return result;
            string dir = DirOf(name);
            HashSet<string> files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (string f0 in Directory.GetFiles(dir))
                {
                    if (f0.EndsWith(".order", StringComparison.OrdinalIgnoreCase)) continue;
                    // desktop.ini / Thumbs.db buatan Explorer bukan isi folder
                    FileAttributes a = File.GetAttributes(f0);
                    if ((a & (FileAttributes.Hidden | FileAttributes.System)) != 0) continue;
                    files.Add(f0);
                }
                string order = Path.Combine(dir, ".order");
                if (File.Exists(order))
                    foreach (string line in File.ReadAllLines(order))
                    {
                        string t = line.Trim();
                        if (t.Length == 0 || t.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) continue;
                        string f = Path.Combine(dir, t);
                        if (files.Remove(f)) result.Add(f);
                    }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            result.AddRange(files.OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            return result;
        }

        static void SaveOrder(string name, List<string> items)
        {
            try { File.WriteAllLines(Path.Combine(DirOf(name), ".order"), items.Select(Path.GetFileName).ToArray()); } catch { }
            Version++;
        }

        public static string Create(string baseName)
        {
            string name = SafeName(baseName);
            string candidate = name;
            for (int i = 2; Exists(candidate); i++) candidate = name + " " + i;
            Directory.CreateDirectory(DirOf(candidate));
            Version++;
            return candidate;
        }

        public static bool Rename(string oldName, string newName)
        {
            newName = SafeName(newName);
            if (!Exists(oldName)) return false;
            if (newName.Length == 0 || string.Equals(oldName, newName, StringComparison.Ordinal)) return false;
            if (Exists(newName) && !string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                if (string.Equals(oldName, newName, StringComparison.OrdinalIgnoreCase))
                {   // hanya beda huruf besar/kecil: lewat nama sementara
                    string tmp = DirOf(oldName) + ".tmp";
                    Directory.Move(DirOf(oldName), tmp);
                    Directory.Move(tmp, DirOf(newName));
                }
                else Directory.Move(DirOf(oldName), DirOf(newName));
                Version++;
                return true;
            }
            catch { return false; }
        }

        // Tambahkan ke folder: shortcut disalin, path .exe/aumid dibuatkan shortcut, berkas lain dibuatkan shortcut.
        public static string Add(string name, string launch, string displayName)
        {
            string dir = DirOf(name);
            Directory.CreateDirectory(dir);
            string target;
            if (Links.IsLink(launch) && File.Exists(launch))
            {
                target = Unique(dir, Path.GetFileName(launch));
                File.Copy(launch, target);
            }
            else
            {
                target = Unique(dir, SafeName(displayName ?? Path.GetFileNameWithoutExtension(launch)) + ".lnk");
                if (!Links.CreateShortcut(launch, target)) return null;
            }
            List<string> items = Items(name);
            if (!items.Contains(target, StringComparer.OrdinalIgnoreCase)) items.Add(target);
            SaveOrder(name, items);
            return target;
        }

        // Pindahkan berkas (mis. shortcut dari Desktop) ke folder. Mengembalikan path barunya.
        public static string MoveIn(string name, string file)
        {
            string dir = DirOf(name);
            Directory.CreateDirectory(dir);
            string target = Unique(dir, Path.GetFileName(file));
            File.Move(file, target);
            List<string> items = Items(name);
            SaveOrder(name, items);
            return target;
        }

        // Keluarkan dari folder ke Dock: berkasnya dipindah ke folder pin wiios (tidak dihapus).
        public static string TakeOut(string name, string file)
        {
            string pinsDir = Path.Combine(Settings.Dir, "pins");
            Directory.CreateDirectory(pinsDir);
            string target = Unique(pinsDir, Path.GetFileName(file));
            File.Move(file, target);
            SaveOrder(name, Items(name));
            return target;
        }

        // Hapus dari folder = ke Recycle Bin, jadi masih bisa dipulihkan.
        public static void Recycle(string name, string file)
        {
            try { FileSystem.DeleteFile(file, UIOption.OnlyErrorDialogs, RecycleOption.SendToRecycleBin); } catch { }
            SaveOrder(name, Items(name));
        }

        public static void Reorder(string name, List<string> items) { SaveOrder(name, items); }

        // Bubarkan: semua isi keluar ke folder pin wiios, folder kosongnya dihapus.
        public static List<string> Dissolve(string name)
        {
            List<string> moved = new List<string>();
            foreach (string f in Items(name))
            {
                try { moved.Add(TakeOut(name, f)); } catch { }   // satu berkas terkunci tidak boleh menggagalkan semuanya
            }
            try
            {
                string order = Path.Combine(DirOf(name), ".order");
                if (File.Exists(order)) File.Delete(order);
                if (!Directory.EnumerateFileSystemEntries(DirOf(name)).Any()) Directory.Delete(DirOf(name));
            }
            catch { }
            Version++;
            return moved;
        }

        public static void DeleteIfEmpty(string name)
        {
            try
            {
                if (Items(name).Count > 0) return;
                string order = Path.Combine(DirOf(name), ".order");
                if (File.Exists(order)) File.Delete(order);
                if (!Directory.EnumerateFileSystemEntries(DirOf(name)).Any()) Directory.Delete(DirOf(name));
                Version++;
            }
            catch { }
        }

        public static void OpenInExplorer(string name) { if (Exists(name)) Shell.Open(DirOf(name)); }

        public static string DisplayName(string file)
        {
            return Path.GetFileNameWithoutExtension(file);
        }

        static string Unique(string dir, string fileName)
        {
            string path = Path.Combine(dir, fileName);
            string stem = Path.GetFileNameWithoutExtension(fileName), ext = Path.GetExtension(fileName);
            for (int i = 2; File.Exists(path); i++) path = Path.Combine(dir, stem + " (" + i + ")" + ext);
            return path;
        }

        public static string SafeName(string s)
        {
            if (s == null) return "";
            foreach (char c in Path.GetInvalidFileNameChars()) s = s.Replace(c, ' ');
            s = s.Trim().TrimEnd('.');
            return s.Length > 60 ? s.Substring(0, 60).Trim() : s;
        }

        // ---------- ikon folder: kotak berisi kisi 3x3 ----------

        static readonly Dictionary<string, Bitmap> iconCache = new Dictionary<string, Bitmap>(StringComparer.OrdinalIgnoreCase);
        static int iconCacheVersion = -1;
        static bool iconCacheDark;

        public static Bitmap Icon(string name, int px)
        {
            if (iconCacheVersion != Version || iconCacheDark != Theme.Dark)
            {
                // jangan Dispose: Dock lain masih bisa menggambar bitmap lama; GC yang membebaskan
                iconCache.Clear();
                iconCacheVersion = Version;
                iconCacheDark = Theme.Dark;
            }
            string key = name + "@" + px;
            Bitmap bmp;
            if (iconCache.TryGetValue(key, out bmp)) return bmp;
            bmp = new Bitmap(px, px, PixelFormat.Format32bppPArgb);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float inset = px * 0.06f;
                RectangleF box = new RectangleF(inset, inset, px - inset * 2, px - inset * 2);
                using (GraphicsPath p = Round(box, box.Width * 0.24f))
                {
                    Color fill = Theme.Dark ? Color.FromArgb(110, 255, 255, 255) : Color.FromArgb(150, 255, 255, 255);
                    using (SolidBrush b = new SolidBrush(fill)) g.FillPath(b, p);
                    using (Pen pen = new Pen(Theme.DockBorder, Math.Max(1f, px / 64f))) g.DrawPath(pen, p);
                }
                List<string> items = Items(name);
                float pad = box.Width * 0.13f, gapI = box.Width * 0.06f;
                float cell = (box.Width - pad * 2 - gapI * 2) / 3f;
                for (int i = 0; i < Math.Min(9, items.Count); i++)
                {
                    Bitmap ic = IconCache.Get(items[i], IntPtr.Zero, 64);
                    if (ic == null) continue;
                    float x = box.X + pad + (i % 3) * (cell + gapI);
                    float y = box.Y + pad + (i / 3) * (cell + gapI);
                    g.DrawImage(ic, new RectangleF(x, y, cell, cell));
                }
            }
            iconCache[key] = bmp;
            return bmp;
        }

        static GraphicsPath Round(RectangleF r, float rad)
        {
            GraphicsPath p = new GraphicsPath();
            float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }
    }
}
