using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;

namespace Wiios
{
    // File baru dari templat (docs\keamanan\alat-bantu.md): dibuat di folder jendela File Explorer yang sedang aktif (atau Desktop).
    // Tanpa shell extension. Tidak pernah menimpa berkas yang ada, tidak membuka berkas yang dibuat.
    internal static class NewFile
    {
        const long MaxTemplate = 5L * 1024 * 1024;
        static readonly string[] blockedExt = { ".exe", ".bat", ".cmd", ".ps1", ".vbs", ".js", ".lnk", ".scr", ".com", ".msi", ".dll", ".jar", ".hta", ".reg" };

        public static string TemplateDir { get { return Path.Combine(Settings.Dir, "Templates"); } }

        // {nama, id}. id: "builtin:txt|md|html" atau path berkas templat milik pengguna.
        public static List<string[]> Templates()
        {
            List<string[]> list = new List<string[]>();
            list.Add(new[] { "Dokumen teks (.txt)", "builtin:txt" });
            list.Add(new[] { "Markdown (.md)", "builtin:md" });
            list.Add(new[] { "Halaman HTML (.html)", "builtin:html" });
            try
            {
                if (Directory.Exists(TemplateDir))
                    foreach (string f in Directory.GetFiles(TemplateDir))
                    {
                        if (list.Count >= 30) break;
                        if (!Allowed(f)) continue;
                        list.Add(new[] { Path.GetFileName(f), f });
                    }
            }
            catch { }
            return list;
        }

        static bool Allowed(string f)
        {
            try
            {
                string e = Path.GetExtension(f).ToLowerInvariant();
                if (Array.IndexOf(blockedExt, e) >= 0) return false;
                FileInfo fi = new FileInfo(f);
                return fi.Exists && fi.Length <= MaxTemplate && (fi.Attributes & FileAttributes.Hidden) == 0;
            }
            catch { return false; }
        }

        // Folder jendela File Explorer aktif (lewat Shell.Application, COM resmi); cadangan: Desktop.
        // Explorer bertab: tab bisa berbagi HWND dan tab aktif tidak bisa dibedakan lewat API ini. Bila ada lebih dari satu
        // folder yang cocok, pengguna ditanya dulu (jangan menebak diam-diam).
        public static string TargetFolder(IntPtr fg)
        {
            string desktop = Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
            List<string> paths = new List<string>();
            try { paths = ExplorerFolders(fg); } catch { }
            paths.RemoveAll(delegate (string p) { return p == null || p.StartsWith(@"\\") || !Directory.Exists(p); });
            if (paths.Count == 0) return desktop;
            if (paths.Count == 1) return paths[0];
            string q = "File Explorer punya beberapa tab. Buat berkas baru di:\n\n" + paths[0] + "\n\nYa = di folder itu, Tidak = di Desktop.";
            return System.Windows.Forms.MessageBox.Show(q, "wiios", System.Windows.Forms.MessageBoxButtons.YesNo, System.Windows.Forms.MessageBoxIcon.Question,
                System.Windows.Forms.MessageBoxDefaultButton.Button1, System.Windows.Forms.MessageBoxOptions.DefaultDesktopOnly) == System.Windows.Forms.DialogResult.Yes ? paths[0] : desktop;
        }

        static object Get(object o, string name) { return o.GetType().InvokeMember(name, BindingFlags.GetProperty, null, o, null); }

        // Semua folder (tanpa duplikat) dari jendela/tab Explorer dengan HWND yang sama dengan jendela aktif sebelumnya.
        static List<string> ExplorerFolders(IntPtr fg)
        {
            List<string> found = new List<string>();
            if (fg == IntPtr.Zero) return found;
            Type t = Type.GetTypeFromProgID("Shell.Application");
            if (t == null) return found;
            object shell = Activator.CreateInstance(t), wins = null;
            try
            {
                wins = t.InvokeMember("Windows", BindingFlags.InvokeMethod, null, shell, null);
                int n = Convert.ToInt32(Get(wins, "Count"));
                for (int i = 0; i < n; i++)
                {
                    object w = wins.GetType().InvokeMember("Item", BindingFlags.InvokeMethod, null, wins, new object[] { i });
                    if (w == null) continue;
                    try
                    {
                        if (Convert.ToInt64(Get(w, "HWND")) != fg.ToInt64()) continue;
                        object doc = Get(w, "Document"), folder = Get(doc, "Folder"), self = Get(folder, "Self");
                        string p = Get(self, "Path") as string;
                        if (p != null && !found.Contains(p)) found.Add(p);
                    }
                    catch { }
                    finally { Marshal.ReleaseComObject(w); }
                }
            }
            finally
            {
                if (wins != null) Marshal.ReleaseComObject(wins);
                Marshal.ReleaseComObject(shell);
            }
            return found;
        }

        // Buat berkas dari templat. Mengembalikan path yang dibuat, atau null.
        public static string Create(string templateId, IntPtr fg)
        {
            if (!Settings.NewFileOn) return null;
            try
            {
                string dir = TargetFolder(fg);
                string ext, content = "";
                string src = null;
                if (templateId.StartsWith("builtin:"))
                {
                    ext = "." + templateId.Substring(8);
                    if (ext == ".html") content = "<!DOCTYPE html>\r\n<html lang=\"id\">\r\n<head>\r\n<meta charset=\"utf-8\">\r\n<title></title>\r\n</head>\r\n<body>\r\n\r\n</body>\r\n</html>\r\n";
                    else if (ext != ".txt" && ext != ".md") return null;
                }
                else
                {
                    // hanya berkas di folder Templates milik wiios
                    string full = Path.GetFullPath(templateId);
                    if (!string.Equals(Path.GetDirectoryName(full), Path.GetFullPath(TemplateDir), StringComparison.OrdinalIgnoreCase) || !Allowed(full)) return null;
                    src = full; ext = Path.GetExtension(full);
                }
                string stem = "Berkas baru";
                string dst = Path.Combine(dir, stem + ext);
                for (int i = 2; File.Exists(dst) || Directory.Exists(dst); i++) dst = Path.Combine(dir, stem + " (" + i + ")" + ext);
                if (src != null) File.Copy(src, dst, false);
                else using (FileStream fs = new FileStream(dst, FileMode.CreateNew, FileAccess.Write)) { byte[] b = new System.Text.UTF8Encoding(false).GetBytes(content); fs.Write(b, 0, b.Length); }
                // hanya menyorot berkasnya di Explorer, tidak membukanya
                ProcessStartInfo psi = new ProcessStartInfo("explorer.exe", "/select,\"" + dst + "\"");
                psi.UseShellExecute = false;
                using (Process.Start(psi)) { }
                return dst;
            }
            catch (Exception ex) { Program.Log(ex); return null; }
        }
    }
}
