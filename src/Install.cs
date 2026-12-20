using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading;
using System.Windows.Forms;

namespace Wiios
{
    // Pemasangan sendiri ke %LOCALAPPDATA%\Programs\wiios, tanpa admin.
    //
    // Mengapa: zip rilis biasanya diekstrak ke folder Unduhan/Desktop. Folder itu bisa ditulis program apa pun yang
    // berjalan sebagai pengguna dan sering disinkronkan (OneDrive). Folder pemasangan dibatasi untuk akun pengguna,
    // SYSTEM, dan Administrators saja (dicek dan dirapikan di SecureDir), dan entri "saat login" menunjuk ke sana.
    //
    // Yang TIDAK dilakukan: tidak menyentuh %APPDATA%\wiios (data pengguna), tidak butuh admin, tidak memakai jaringan,
    // tidak menghentikan wiios lain kecuali yang berjalan dari folder pemasangan sendiri (atau, dari Pengaturan setelah
    // dikonfirmasi, salinan yang sedang dipasang itu sendiri).
    //
    // Mode uji (variabel lingkungan WIIOS_TEST=1): folder diambil dari variabel LOCALAPPDATA, entri Run/tugas login,
    // shortcut menu Start, dan menjalankan salinan terpasang dilewati. Tanpa variabel itu tidak ada yang berubah.
    internal static class Install
    {
        public const string RelaunchFlag = "--relaunch";   // salinan terpasang menunggu instance lama selesai keluar

        public static bool TestMode { get { return Environment.GetEnvironmentVariable("WIIOS_TEST") == "1"; } }

        static string LocalAppData
        {
            get
            {
                if (TestMode)
                {
                    string t = Environment.GetEnvironmentVariable("LOCALAPPDATA");
                    if (!string.IsNullOrEmpty(t) && Path.IsPathRooted(t)) return Path.GetFullPath(t);
                }
                return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            }
        }

        public static string InstallDir { get { return Path.Combine(Path.Combine(LocalAppData, "Programs"), "wiios"); } }
        public static string InstallExe { get { return Path.Combine(InstallDir, "wiios.exe"); } }
        public static string CurrentExe { get { return Path.GetFullPath(Application.ExecutablePath); } }
        public static bool IsInstalled { get { return SamePath(CurrentExe, InstallExe); } }
        public static bool InstalledCopyExists { get { return File.Exists(InstallExe); } }

        static bool SamePath(string a, string b)
        {
            try { return string.Equals(Path.GetFullPath(a).TrimEnd('\\'), Path.GetFullPath(b).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase); }
            catch { return false; }
        }

        // ---------- pasang ----------

        // Salin exe yang berjalan ke InstallDir, rapikan izin folder, arahkan "saat login" ke salinan itu.
        // stopSource: juga hentikan wiios lain yang berjalan dari exe ini (hanya dari Pengaturan, setelah dikonfirmasi).
        public static bool Perform(bool enableAutostart, bool stopSource, out string error)
        {
            error = null;
            try
            {
                string src = CurrentExe, dir = InstallDir, dst = InstallExe;
                CheckNoReparse(dir);
                int killed = StopInstances(dst, stopSource ? src : null);
                if (killed > 0) RestoreShell();
                Directory.CreateDirectory(dir);
                CheckNoReparse(dir);
                SecureDir(dir);
                if (!IsInstalled)
                {
                    CopyAtomic(src, dst);
                    string cfg = src + ".config";
                    if (File.Exists(cfg)) CopyAtomic(cfg, dst + ".config");
                }
                if (enableAutostart || Settings.AutoStart) { Autostart.SetRun(dst); Autostart.Enable(dst); }
                try { CreateShortcut(dst); } catch (Exception ex) { Program.Log(ex); }   // opsional: menu Start
                return true;
            }
            catch (Exception ex) { Program.Log(ex); error = ex.Message; return false; }
        }

        // "wiios.exe --install"
        public static void RunCli()
        {
            Application.EnableVisualStyles();
            string err;
            if (!Perform(false, false, out err)) { Tell("wiios gagal dipasang.\n\n" + err, true); return; }
            string other = RunningElsewhere();
            if (other != null)
            {
                Tell("wiios sudah dipasang di:\n" + InstallDir + "\n\nwiios lain masih berjalan dari:\n" + other +
                    "\n\nTutup dulu lewat menu logo > Keluar dari wiios, lalu buka wiios dari menu Start.", false);
                return;
            }
            if (TestMode) { Tell("OK " + InstallExe, false); return; }
            LaunchInstalled();
        }

        // Dari panduan pertama kali (proses utama): pasang, jalankan salinan terpasang, lalu keluar.
        public static void FromMain(bool autostart)
        {
            string err;
            if (!Perform(autostart, false, out err)) { Tell("wiios gagal dipasang.\n\n" + err, true); return; }
            if (TestMode) return;
            if (LaunchInstalled()) Application.Exit();
        }

        // Dari aplikasi Pengaturan (proses terpisah). wiios utama yang berjalan dari exe ini ikut dihentikan
        // (pengguna sudah mengonfirmasi), taskbar dikembalikan, lalu salinan terpasang dijalankan.
        public static bool FromSettings(out string error)
        {
            if (!Perform(false, true, out error)) return false;
            string other = RunningElsewhere();
            if (other != null) { error = "wiios lain masih berjalan dari " + other + ". Tutup dulu, lalu buka wiios dari menu Start."; return false; }
            if (!LaunchInstalled()) { error = "Salinan terpasang tidak bisa dijalankan."; return false; }
            return true;
        }

        public static bool LaunchInstalled()
        {
            if (TestMode) return true;
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(InstallExe, RelaunchFlag);
                psi.UseShellExecute = false;
                psi.WorkingDirectory = InstallDir;
                using (Process.Start(psi)) { }
                return true;
            }
            catch (Exception ex) { Program.Log(ex); return false; }
        }

        // ---------- cabut ----------

        // "wiios.exe --uninstall": hapus entri Run + tugas login, hentikan wiios dari folder pemasangan, lalu tawarkan
        // menghapus folder program. Data pengguna (%APPDATA%\wiios) tidak dihapus.
        public static void UninstallCli()
        {
            Application.EnableVisualStyles();
            try { Autostart.Uninstall(); } catch (Exception ex) { Program.Log(ex); }
            try { RemoveShortcut(); } catch (Exception ex) { Program.Log(ex); }
            int killed = StopInstances(InstallExe, null);
            if (killed > 0) RestoreShell();
            string dir = InstallDir;
            if (!Directory.Exists(dir))
            {
                Tell("wiios tidak lagi berjalan saat login.\n\nPengaturanmu tetap ada di:\n" + Settings.Dir, false);
                return;
            }
            if (!Ask("wiios tidak lagi berjalan saat login.\n\nHapus juga folder program?\n" + dir +
                    "\n\nPengaturanmu di " + Settings.Dir + " tetap disimpan.")) return;
            string err = DeleteInstallDir();
            if (err != null) Tell("Folder program tidak bisa dihapus otomatis: " + err + "\n\nHapus manual:\n" + dir, true);
        }

        // Validasi ketat: hanya InstallDir milik kita, tanpa junction/symlink, dan karakter yang aman untuk cmd.
        static string DeleteInstallDir()
        {
            string dir = Path.GetFullPath(InstallDir);
            string expected = Path.GetFullPath(Path.Combine(Path.Combine(LocalAppData, "Programs"), "wiios"));
            if (!string.Equals(dir, expected, StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(Path.GetFileName(dir), "wiios", StringComparison.OrdinalIgnoreCase)) return "lokasi tidak dikenal";
            try { CheckNoReparse(dir); } catch (Exception ex) { return ex.Message; }
            if (!IsInstalled)
            {   // exe ini bukan dari folder itu: hapus langsung
                try { Directory.Delete(dir, true); return null; }
                catch (Exception ex) { Program.Log(ex); }
            }
            // exe ini sendiri ada di folder itu: hapus setelah proses ini keluar, lewat skrip cmd kecil di %TEMP%.
            string temp = Path.GetFullPath(Path.GetTempPath());
            if (!CmdSafe(dir) || !CmdSafe(temp)) return "path memuat karakter khusus";
            if (TestMode) return null;
            string script = Path.Combine(temp, "wiios-uninstall-" + Path.GetRandomFileName().Replace(".", "") + ".cmd");
            string q = "\"" + dir + "\"", sys = Environment.SystemDirectory;   // alat sistem lewat path penuh, bukan PATH
            if (!CmdSafe(sys)) return "path memuat karakter khusus";
            string body =
                "@echo off\r\n" +
                "\"" + Path.Combine(sys, "chcp.com") + "\" 65001 >nul\r\n" +
                "set n=0\r\n" +
                ":wait\r\n" +
                "\"" + Path.Combine(sys, "timeout.exe") + "\" /t 1 /nobreak >nul\r\n" +
                "rmdir /s /q " + q + " 2>nul\r\n" +
                "if not exist " + q + " goto done\r\n" +
                "set /a n+=1\r\n" +
                "if %n% lss 30 goto wait\r\n" +
                ":done\r\n" +
                "del \"%~f0\"\r\n";
            try
            {
                using (FileStream fs = new FileStream(script, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] b = new UTF8Encoding(false).GetBytes(body);
                    fs.Write(b, 0, b.Length);
                }
                ProcessStartInfo psi = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), "/d /c \"\"" + script + "\"\"");
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.WorkingDirectory = temp;
                using (Process.Start(psi)) { }
                return null;
            }
            catch (Exception ex) { Program.Log(ex); return ex.Message; }
        }

        static bool CmdSafe(string p)
        {
            foreach (char c in p) if (c < 32 || "%!^&|<>\"".IndexOf(c) >= 0) return false;
            return true;
        }

        // ---------- bantuan ----------

        // Folder (atau folder Programs di atasnya) yang ternyata junction/symlink bisa mengalihkan salinan ke tempat lain.
        static void CheckNoReparse(string dir)
        {
            foreach (string d in new string[] { Path.GetDirectoryName(dir), dir })
                if (Directory.Exists(d) && (File.GetAttributes(d) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Folder pemasangan berupa tautan (junction/symlink), dibatalkan: " + d);
        }

        // Proses wiios yang dihentikan paksa tidak sempat mengembalikan taskbar: kerjakan dari sini (sama seperti --restore).
        static void RestoreShell()
        {
            if (TestMode) return;   // mode uji: taskbar pengguna yang nyata tidak disentuh
            try { TaskbarHider.Restore(); } catch (Exception ex) { Program.Log(ex); }
            try { WindowFx.RestoreSystem(); } catch (Exception ex) { Program.Log(ex); }
        }

        // Hentikan wiios yang path image-nya PERSIS pathA (atau pathB bila diberikan). Proses lain tidak disentuh.
        static int StopInstances(string pathA, string pathB)
        {
            int self = Process.GetCurrentProcess().Id, n = 0;
            List<string> names = new List<string>();
            names.Add("wiios");
            if (pathB != null)
            {
                string nb = Path.GetFileNameWithoutExtension(pathB);
                if (!names.Contains(nb)) names.Add(nb);
            }
            foreach (string name in names)
                foreach (Process p in Process.GetProcessesByName(name))
                    using (p)
                    {
                        if (p.Id == self) continue;
                        string img = ImagePath(p.Id);
                        if (img == null) continue;
                        if (!SamePath(img, pathA) && (pathB == null || !SamePath(img, pathB))) continue;
                        try { p.Kill(); p.WaitForExit(5000); n++; }
                        catch (Exception ex) { Program.Log(ex); }
                    }
            return n;
        }

        // wiios utama (pemegang jendela penerima) yang berjalan dari luar folder pemasangan, atau null.
        static string RunningElsewhere()
        {
            IntPtr h = Native.FindWindowEx((IntPtr)(-3), IntPtr.Zero, null, Receiver.Title);
            if (h == IntPtr.Zero) return null;
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            if (pid == 0 || pid == Process.GetCurrentProcess().Id) return null;
            string img = ImagePath(pid);
            if (img == null) return "(lokasi tidak diketahui)";
            return SamePath(img, InstallExe) ? null : img;
        }

        [DllImport("kernel32.dll", SetLastError = true)] static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
        [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool MoveFileEx(string from, string to, uint flags);
        const uint PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, MOVEFILE_REPLACE_EXISTING = 0x1, MOVEFILE_WRITE_THROUGH = 0x8;

        static string ImagePath(int pid)
        {
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : null;
            }
            finally { CloseHandle(h); }
        }

        // Tulis ke nama sementara di folder tujuan, cocokkan SHA256, lalu ganti atomik (MoveFileEx). File yang
        // masih terkunci (proses baru saja dihentikan) dicoba ulang sampai ~6 detik.
        static void CopyAtomic(string src, string dst)
        {
            string tmp = dst + ".new-" + Path.GetRandomFileName().Replace(".", "");
            try
            {
                using (FileStream i = new FileStream(src, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                using (FileStream o = new FileStream(tmp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    i.CopyTo(o);
                    o.Flush(true);
                }
                if (!SameHash(src, tmp)) throw new IOException("Salinan tidak sama dengan aslinya: " + Path.GetFileName(dst));
                for (int n = 0; ; n++)
                {
                    if (MoveFileEx(tmp, dst, MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH)) return;
                    int code = Marshal.GetLastWin32Error();
                    if (n >= 15) throw new IOException("File sedang dipakai: " + dst + " (kode " + code + ")");
                    Thread.Sleep(400);
                }
            }
            finally { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } }
        }

        static bool SameHash(string a, string b)
        {
            using (SHA256 sha = SHA256.Create())
            {
                byte[] ha, hb;
                using (FileStream f = new FileStream(a, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete)) ha = sha.ComputeHash(f);
                using (FileStream f = new FileStream(b, FileMode.Open, FileAccess.Read, FileShare.Read)) hb = sha.ComputeHash(f);
                if (ha.Length != hb.Length) return false;
                for (int i = 0; i < ha.Length; i++) if (ha[i] != hb[i]) return false;
                return true;
            }
        }

        // Izin tulis untuk pihak lain tidak boleh ada di folder program kita. Warisan dari %LOCALAPPDATA% biasanya
        // sudah benar (pengguna, SYSTEM, Administrators); bila tidak, warisan diputus (aturan lama disalin), ACE tulis
        // milik pihak lain dibuang (izin baca tetap), dan pengguna sendiri dipastikan punya kendali penuh.
        const FileSystemRights WriteMask = FileSystemRights.WriteData | FileSystemRights.AppendData |
            FileSystemRights.WriteExtendedAttributes | FileSystemRights.WriteAttributes | FileSystemRights.DeleteSubdirectoriesAndFiles |
            FileSystemRights.Delete | FileSystemRights.ChangePermissions | FileSystemRights.TakeOwnership |
            (FileSystemRights)0x40000000 | (FileSystemRights)0x10000000;   // GENERIC_WRITE, GENERIC_ALL (ACE khusus warisan)

        // Daftar izin, bukan daftar larangan: selain akun ini, SYSTEM, Administrators, dan CREATOR OWNER, tidak ada yang
        // boleh menulis. Jadi Everyone/Users/Authenticated Users tersaring, begitu juga SID kapabilitas sandbox/AppContainer
        // yang diwarisi dari profil.
        static bool AllowedWriter(IdentityReference id)
        {
            SecurityIdentifier sid = id as SecurityIdentifier;
            if (sid == null) return false;
            if (sid.IsWellKnown(WellKnownSidType.LocalSystemSid) || sid.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) ||
                sid.IsWellKnown(WellKnownSidType.CreatorOwnerSid)) return true;
            SecurityIdentifier me = WindowsIdentity.GetCurrent().User;
            return me != null && sid.Equals(me);
        }

        static bool BadRule(FileSystemAccessRule r)
        {
            return r.AccessControlType == AccessControlType.Allow && (r.FileSystemRights & WriteMask) != 0 && !AllowedWriter(r.IdentityReference);
        }

        public static bool DirIsPrivate(string dir)
        {
            DirectorySecurity ds = Directory.GetAccessControl(dir, AccessControlSections.Access);
            foreach (FileSystemAccessRule r in ds.GetAccessRules(true, true, typeof(SecurityIdentifier))) if (BadRule(r)) return false;
            return true;
        }

        static void SecureDir(string dir)
        {
            DirectoryInfo di = new DirectoryInfo(dir);
            DirectorySecurity ds = di.GetAccessControl(AccessControlSections.Access);
            bool bad = false, inheritedBad = false;
            foreach (FileSystemAccessRule r in ds.GetAccessRules(true, true, typeof(SecurityIdentifier)))
                if (BadRule(r)) { bad = true; if (r.IsInherited) inheritedBad = true; }
            if (!bad) return;
            if (inheritedBad)
            {
                ds.SetAccessRuleProtection(true, true);   // putus warisan, salin aturan warisan sebagai aturan eksplisit
                di.SetAccessControl(ds);
                ds = di.GetAccessControl(AccessControlSections.Access);
            }
            foreach (FileSystemAccessRule r in ds.GetAccessRules(true, false, typeof(SecurityIdentifier)))
                if (BadRule(r))
                {
                    ds.RemoveAccessRuleSpecific(r);
                    ds.AddAccessRule(new FileSystemAccessRule(r.IdentityReference, FileSystemRights.ReadAndExecute,
                        r.InheritanceFlags, r.PropagationFlags, AccessControlType.Allow));   // baca/jalankan tetap boleh
                }
            SecurityIdentifier me = WindowsIdentity.GetCurrent().User;
            ds.AddAccessRule(new FileSystemAccessRule(me, FileSystemRights.FullControl,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            di.SetAccessControl(ds);
            if (!DirIsPrivate(dir)) throw new UnauthorizedAccessException("Izin folder pemasangan tidak bisa dibatasi: " + dir);
        }

        // Shortcut menu Start "wiios" (supaya salinan terpasang bisa dibuka lagi setelah ditutup). Lewat WScript.Shell
        // bawaan Windows; gagal = diabaikan.
        static string ShortcutPath { get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "wiios.lnk"); } }

        static void CreateShortcut(string target)
        {
            if (TestMode) return;
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            object sh = Activator.CreateInstance(t);
            try
            {
                object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { ShortcutPath });
                try
                {
                    Type lt = lnk.GetType();
                    lt.InvokeMember("TargetPath", BindingFlags.SetProperty, null, lnk, new object[] { target });
                    lt.InvokeMember("WorkingDirectory", BindingFlags.SetProperty, null, lnk, new object[] { Path.GetDirectoryName(target) });
                    lt.InvokeMember("Description", BindingFlags.SetProperty, null, lnk, new object[] { "wiios" });
                    lt.InvokeMember("Save", BindingFlags.InvokeMethod, null, lnk, null);
                }
                finally { Marshal.FinalReleaseComObject(lnk); }
            }
            finally { Marshal.FinalReleaseComObject(sh); }
        }

        // Hanya shortcut yang menunjuk ke salinan terpasang yang dihapus.
        static void RemoveShortcut()
        {
            if (TestMode) return;
            string path = ShortcutPath;
            if (!File.Exists(path)) return;
            Type t = Type.GetTypeFromProgID("WScript.Shell");
            if (t == null) return;
            object sh = Activator.CreateInstance(t);
            string target = null;
            try
            {
                object lnk = t.InvokeMember("CreateShortcut", BindingFlags.InvokeMethod, null, sh, new object[] { path });
                try { target = lnk.GetType().InvokeMember("TargetPath", BindingFlags.GetProperty, null, lnk, null) as string; }
                finally { Marshal.FinalReleaseComObject(lnk); }
            }
            finally { Marshal.FinalReleaseComObject(sh); }
            if (target != null && SamePath(target, InstallExe)) File.Delete(path);
        }

        static void Tell(string text, bool error)
        {
            if (TestMode) { TestLog(text); return; }
            MessageBox.Show(text, "wiios", MessageBoxButtons.OK, error ? MessageBoxIcon.Warning : MessageBoxIcon.Information);
        }

        static bool Ask(string text)
        {
            if (TestMode) { TestLog("ASK " + text); return Environment.GetEnvironmentVariable("WIIOS_TEST_YES") == "1"; }
            return MessageBox.Show(text, "wiios", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        }

        static void TestLog(string text)
        {
            try { File.AppendAllText(Path.Combine(LocalAppData, "wiios-test.log"), text.Replace("\n", " | ") + Environment.NewLine); } catch { }
        }
    }
}
