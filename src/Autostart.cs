using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace Wiios
{
    // Menyalakan wiios SEGERA saat login.
    //
    // Entri "Run" di registry saja tidak cukup: Windows menjalankan daftar Run satu per satu dan menunggu tiap program
    // selesai. Di laptop yang punya program startup bawaan pabrikan yang lambat (mis. 30 detik + 21 detik), wiios baru
    // dijalankan sekitar 90 detik setelah login, dan pada satu boot entri Run bahkan terlewati. Karena itu "Jalankan wiios
    // saat login" juga mendaftarkan satu tugas Task Scheduler milik akun pengguna sendiri (pemicu "saat login", hak
    // terbatas, TANPA admin) yang berjalan seketika, tidak ikut antrean. Entri Run tetap dipasang sebagai cadangan; bila
    // keduanya menyala, instance kedua langsung keluar (mutex tunggal).
    //
    // Keamanan: tugas hanya menjalankan wiios.exe milik sendiri dengan hak pengguna (LeastPrivilege, InteractiveToken),
    // dibuat/dihapus lewat schtasks.exe dari System32 dengan argumen tetap. Mematikan "Jalankan wiios saat login"
    // menghapus KEDUANYA (tugas dan entri Run).
    internal static class Autostart
    {
        public const string TaskName = "wiios";
        public const string Flag = "--autostart";   // wiios menunggu shell Windows siap sebelum menampilkan bar/Dock

        static string Schtasks { get { return Path.Combine(Environment.SystemDirectory, "schtasks.exe"); } }

        static int Run(string args, out string output)
        {
            output = "";
            try
            {
                ProcessStartInfo psi = new ProcessStartInfo(Schtasks, args);
                psi.UseShellExecute = false; psi.CreateNoWindow = true;
                psi.RedirectStandardOutput = true; psi.RedirectStandardError = true;
                using (Process p = Process.Start(psi))
                {
                    string o = p.StandardOutput.ReadToEnd();
                    p.StandardError.ReadToEnd();
                    if (!p.WaitForExit(8000)) { try { p.Kill(); } catch { } return -1; }
                    output = o;
                    return p.ExitCode;
                }
            }
            catch (Exception) { return -1; }
        }

        static string Exe { get { return System.Windows.Forms.Application.ExecutablePath; } }

        static string XmlPath { get { return Path.Combine(Settings.Dir, "autostart.xml"); } }

        // Apakah tugas ada, dan menunjuk ke wiios.exe yang sedang berjalan (atau ke exe yang diberikan)?
        public static bool TaskOk() { return TaskOk(Exe); }

        public static bool TaskOk(string exe)
        {
            string o;
            if (Run("/Query /TN " + TaskName + " /XML", out o) != 0) return false;
            return o.IndexOf(SecurityElement.Escape(exe), StringComparison.OrdinalIgnoreCase) >= 0 && o.IndexOf(Flag, StringComparison.Ordinal) >= 0;
        }

        public static bool Enable() { return Enable(Exe); }

        // exe: path wiios.exe yang dijalankan saat login (Install memakai path salinan terpasang).
        public static bool Enable(string exe)
        {
            if (Install.TestMode) return true;   // mode uji: Task Scheduler nyata tidak disentuh
            try
            {
                string me = System.Security.Principal.WindowsIdentity.GetCurrent().Name;
                string xml =
"<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
"<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
"  <RegistrationInfo><Description>Menjalankan wiios saat login (dibuat oleh wiios; hapus lewat Pengaturan wiios).</Description></RegistrationInfo>\r\n" +
"  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + SecurityElement.Escape(me) + "</UserId></LogonTrigger></Triggers>\r\n" +
"  <Principals><Principal id=\"Author\"><UserId>" + SecurityElement.Escape(me) + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>\r\n" +
"  <Settings>\r\n" +
"    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
"    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
"    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
"    <AllowHardTerminate>true</AllowHardTerminate>\r\n" +
"    <StartWhenAvailable>true</StartWhenAvailable>\r\n" +
"    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
"    <Priority>5</Priority>\r\n" +
"  </Settings>\r\n" +
"  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>" + Flag + "</Arguments></Exec></Actions>\r\n" +
"</Task>\r\n";
                Directory.CreateDirectory(Settings.Dir);
                File.WriteAllText(XmlPath, xml, Encoding.Unicode);
                string o;
                int code = Run("/Create /TN " + TaskName + " /XML \"" + XmlPath + "\" /F", out o);
                try { File.Delete(XmlPath); } catch { }
                return code == 0;
            }
            catch (Exception ex) { Program.Log(ex); return false; }
        }

        public static void Disable()
        {
            if (Install.TestMode) return;
            string o;
            Run("/Delete /TN " + TaskName + " /F", out o);
        }

        // Entri Run (cadangan tugas login) di HKCU. Format sama dengan Settings.AutoStart: path dalam tanda kutip.
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

        public static void SetRun(string exe)
        {
            if (Install.TestMode) return;
            using (RegistryKey k = Registry.CurrentUser.CreateSubKey(RunKey)) k.SetValue("wiios", "\"" + exe + "\"");
        }

        static string RunValue()
        {
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey)) return k == null ? null : k.GetValue("wiios") as string;
        }

        // Cabut: hapus entri Run dan tugas login. Data pengguna tidak disentuh.
        public static void Uninstall()
        {
            if (Install.TestMode) return;
            using (RegistryKey k = Registry.CurrentUser.OpenSubKey(RunKey, true)) if (k != null) k.DeleteValue("wiios", false);
            Disable();
        }

        // Dipanggil di latar saat wiios mulai: pengguna sudah menyalakan "Jalankan wiios saat login" (entri Run ada)
        // tapi entri Run / tugasnya menunjuk ke lokasi lama (mis. folder dipindah): perbarui keduanya ke exe ini.
        // Pengecualian: ada salinan terpasang dan exe ini bukan salinan itu (mis. zip lama dijalankan sebentar):
        // "saat login" tetap menunjuk ke salinan terpasang.
        public static void EnsureAtStart()
        {
            try
            {
                if (!Settings.AutoStart) return;
                if (!Install.IsInstalled && Install.InstalledCopyExists) return;
                if (!string.Equals(RunValue(), "\"" + Exe + "\"", StringComparison.OrdinalIgnoreCase)) SetRun(Exe);
                if (!TaskOk()) Enable();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // Dipakai "wiios.exe --autostart": saat login wiios bisa jalan sebelum Explorer selesai membuat taskbar.
        // Tunggu sampai jendela taskbar ada (maks 40 detik), lalu beri Explorer sebentar untuk tenang.
        public static void WaitForShell()
        {
            int waited = 0;
            while (Native.FindWindow("Shell_TrayWnd", null) == IntPtr.Zero && waited < 40000) { Thread.Sleep(250); waited += 250; }
            Thread.Sleep(waited > 0 ? 1200 : 300);
        }
    }
}
