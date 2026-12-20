using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    internal sealed class DesktopEntry
    {
        public string Path, Name, Group;
        public bool IsPublic;
    }

    // "Rapikan Desktop": shortcut di Desktop pengguna dikelompokkan jadi folder wiios.
    // File DIPINDAH (bukan dihapus) dan dicatat di tidy.log, jadi "Kembalikan desktop" bisa memulangkan semuanya.
    // Shortcut di Public Desktop butuh admin, jadi tidak disentuh (hanya ikut tersembunyi bila ikon disembunyikan).
    internal static class DesktopTidy
    {
        public const string Skip = "Jangan dipindah";
        public const string Locked = "Tidak bisa dipindah (Public Desktop, butuh admin)";
        public static readonly string[] Groups = { "Game", "Dev", "Riset", "Kreator & Sosial", "Lainnya", Skip };

        static readonly string[][] keywords =
        {
            new[] { "Game", "steam", "epic games", "riot", "valorant", "hoyo", "mihoyo", "genshin", "honkai", "zenless", "star rail",
                    "reverse1999", "bluepoch", "roblox", "minecraft", "xbox", "battle.net", "ubisoft", "ea app", "gog galaxy",
                    "gryphlink", "wuthering", "arknights", "game" },
            new[] { "Dev", "visual studio", "vs code", "vscode", "code.exe", "netbeans", "intellij", "pycharm", "android studio",
                    "laragon", "herd", "xampp", "docker", "git", "postman", "terminal", "powershell", "antigravity", "cursor",
                    "node", "python", "heidisql", "dbeaver", "notepad++" },
            new[] { "Riset", "mendeley", "zotero", "word", "excel", "powerpoint", "onenote", "acrobat", "pdf", "notion", "obsidian" },
            new[] { "Kreator & Sosial", "obs", "discord", "adobe", "after effects", "premiere", "photoshop", "illustrator", "capcut",
                    "davinci", "spotify", "telegram", "whatsapp", "zoom", "figma", "blender", "canva" }
        };

        public static string Category(string name, string launch)
        {
            string hay = ((name ?? "") + " " + (launch ?? "")).ToLowerInvariant();
            if (Links.IsLink(launch))
            {
                LinkInfo li = Links.Get(launch);
                hay += " " + (li.Target ?? "").ToLowerInvariant() + " " + (li.Aumid ?? "").ToLowerInvariant();
            }
            foreach (string[] k in keywords)
                for (int i = 1; i < k.Length; i++)
                    if (hay.Contains(k[i])) return k[0];
            return "Lainnya";
        }

        static string UserDesktop { get { return Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory); } }
        static string PublicDesktop { get { return Environment.GetFolderPath(Environment.SpecialFolder.CommonDesktopDirectory); } }
        static string LogPath { get { return System.IO.Path.Combine(Settings.Dir, "tidy.log"); } }

        public static List<DesktopEntry> Scan()
        {
            List<DesktopEntry> list = new List<DesktopEntry>();
            foreach (string dir in new[] { UserDesktop, PublicDesktop })
            {
                if (string.IsNullOrEmpty(dir) || !Directory.Exists(dir)) continue;
                bool pub = dir == PublicDesktop;
                foreach (string f in Directory.GetFiles(dir))
                {
                    string ext = System.IO.Path.GetExtension(f).ToLowerInvariant();
                    if (ext != ".lnk" && ext != ".url") continue;
                    DesktopEntry e = new DesktopEntry();
                    e.Path = f; e.Name = System.IO.Path.GetFileNameWithoutExtension(f); e.IsPublic = pub;
                    e.Group = Category(e.Name, f);
                    list.Add(e);
                }
            }
            return list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
        }

        public static bool HasLog { get { return File.Exists(LogPath) && new FileInfo(LogPath).Length > 0; } }

        // Jalankan pemindahan. Mengembalikan daftar folder yang terisi.
        public static List<string> Execute(List<DesktopEntry> entries, bool hideIcons)
        {
            List<string> folders = new List<string>();
            Directory.CreateDirectory(Settings.Dir);
            using (StreamWriter log = new StreamWriter(LogPath, true))
            {
                log.AutoFlush = true; // tiap pemindahan langsung tercatat di disk, aman walau wiios mati di tengah jalan
                foreach (DesktopEntry e in entries)
                {
                    if (e.Group == Skip || e.Group == Locked) continue;
                    // Kalau ikon desktop tetap tampil, salinan shortcut publik hanya jadi dobel: lewati.
                    if (e.IsPublic && !hideIcons) continue;
                    try
                    {
                        if (!Folders.Exists(e.Group)) Directory.CreateDirectory(System.IO.Path.Combine(Folders.Root, e.Group));
                        if (e.IsPublic)
                        {
                            // Public Desktop butuh admin untuk dipindah: cukup disalin, aslinya tetap (ikut tersembunyi).
                            string copy = Folders.Add(e.Group, e.Path, null);
                            if (copy != null) log.WriteLine("COPY\t" + copy);
                        }
                        else
                        {
                            string moved = Folders.MoveIn(e.Group, e.Path);
                            log.WriteLine(e.Path + "\t" + moved);
                        }
                        if (!folders.Contains(e.Group)) folders.Add(e.Group);
                    }
                    catch { }
                }
            }
            if (hideIcons && DesktopIconsVisible())
            {
                ToggleDesktopIcons();
                Settings.TidyHidIcons = true;
                Settings.Save();
            }
            Folders.Version++;
            return folders;
        }

        // Pulangkan semua shortcut ke Desktop sesuai tidy.log, munculkan lagi ikon bila wiios yang menyembunyikan.
        public static int Restore()
        {
            int n = 0;
            if (File.Exists(LogPath))
            {
                List<string> failed = new List<string>();
                string desk = Path.GetFullPath(UserDesktop).TrimEnd('\\');
                string pinsDir = Path.Combine(Settings.Dir, "pins");
                foreach (string line in File.ReadAllLines(LogPath))
                {
                    string[] p = line.Split('\t');
                    if (p.Length != 2) continue;
                    try
                    {
                        if (p[0] == "COPY")
                        {   // salinan milik wiios dari Public Desktop: cukup dihapus, aslinya tidak pernah dipindah
                            if (Folders.IsUnder(p[1], Folders.Root) && File.Exists(p[1])) File.Delete(p[1]);
                            continue;
                        }
                        // Keamanan: hanya memulangkan berkas DARI folder wiios KE Desktop pengguna, apa pun isi log-nya.
                        string destDir = Path.GetDirectoryName(Path.GetFullPath(p[0]));
                        if (!string.Equals(destDir, desk, StringComparison.OrdinalIgnoreCase)) { failed.Add(line); continue; }
                        string src = p[1];
                        // Folder bisa sudah diganti nama atau isinya dikeluarkan ke Dock: cari berkasnya di folder wiios.
                        if (!File.Exists(src)) src = FindMoved(Path.GetFileName(src));
                        if (src == null || !(Folders.IsUnder(src, Folders.Root) || Folders.IsUnder(src, pinsDir)))
                        { failed.Add(line); continue; }   // catatan disimpan, tidak dibuang
                        string dest = p[0];
                        string dir = Path.GetDirectoryName(dest), stem = Path.GetFileNameWithoutExtension(dest), ext = Path.GetExtension(dest);
                        if (File.Exists(dest)) dest = Path.Combine(dir, stem + " (wiios)" + ext);
                        for (int k = 2; File.Exists(dest); k++) dest = Path.Combine(dir, stem + " (wiios " + k + ")" + ext);
                        File.Move(src, dest);
                        n++;
                    }
                    catch { failed.Add(line); }
                }
                File.WriteAllLines(LogPath, failed.ToArray());
            }
            if (Settings.TidyHidIcons)
            {
                if (!DesktopIconsVisible()) ToggleDesktopIcons();
                Settings.TidyHidIcons = false;
                Settings.Save();
            }
            Folders.Version++;
            return n;
        }

        static string FindMoved(string fileName)
        {
            // nama dari log dipakai sebagai nama berkas biasa, bukan pola (* ? \ tidak diterima)
            if (string.IsNullOrEmpty(fileName) || fileName.IndexOfAny(new[] { '*', '?' }) >= 0 || fileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) return null;
            // Hanya bila tepat satu kandidat: nama kembar (mis. salinan lain) bisa membuat berkas yang salah dipindah.
            string hit = null;
            string imported = Path.Combine(Settings.Dir, "pins", "taskbar");
            foreach (string root in new[] { Folders.Root, Path.Combine(Settings.Dir, "pins") })
            {
                if (!Directory.Exists(root)) continue;
                try
                {
                    foreach (string f in Directory.GetFiles(root, fileName, SearchOption.AllDirectories))
                    {
                        if (Folders.IsUnder(f, imported)) continue;   // salinan pin taskbar, bukan milik desktop
                        if (hit != null) return null;
                        hit = f;
                    }
                }
                catch { }
            }
            return hit;
        }

        // ---------- ikon desktop: sama dengan klik kanan desktop > Tampilan > Tampilkan ikon desktop ----------


        static IntPtr DefView()
        {
            IntPtr prog = Native.FindWindow("Progman", null);
            IntPtr dv = Native.FindWindowEx(prog, IntPtr.Zero, "SHELLDLL_DefView", null);
            IntPtr w = IntPtr.Zero;
            while (dv == IntPtr.Zero && (w = Native.FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
                dv = Native.FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
            return dv;
        }

        public static bool DesktopIconsVisible()
        {
            IntPtr dv = DefView();
            IntPtr lv = dv == IntPtr.Zero ? IntPtr.Zero : Native.FindWindowEx(dv, IntPtr.Zero, "SysListView32", null);
            return lv != IntPtr.Zero && Native.IsWindowVisible(lv);
        }

        public static void ToggleDesktopIcons()
        {
            IntPtr dv = DefView();
            if (dv != IntPtr.Zero)
            {   // WM_COMMAND "Show desktop icons"; Explorer yang macet tidak boleh ikut membekukan wiios
                IntPtr res;
                Native.SendMessageTimeout(dv, 0x0111, (IntPtr)0x7402, IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, 1000, out res);
            }
        }
    }

}
