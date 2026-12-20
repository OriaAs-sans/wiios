using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using Microsoft.Win32;

namespace Wiios
{
    internal sealed class LinkInfo { public string Target, Args, Aumid; }

    // Membaca shortcut (.lnk) dan mengimpor pin taskbar Windows ke Dock (hanya membaca, tidak mengubah taskbar).
    internal static class Links
    {
        [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
        class CShellLink { }

        [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IShellLinkW
        {
            void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int cch, IntPtr pfd, uint flags);
            void GetIDList(out IntPtr pidl);
            void SetIDList(IntPtr pidl);
            void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch);
            void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch);
            void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch);
            void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string s);
            void GetHotkey(out short hk);
            void SetHotkey(short hk);
            void GetShowCmd(out int cmd);
            void SetShowCmd(int cmd);
            void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder s, int cch, out int idx);
            void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string s, int idx);
            void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string s, uint reserved);
            void Resolve(IntPtr hwnd, uint flags);
            void SetPath([MarshalAs(UnmanagedType.LPWStr)] string s);
        }

        [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
        static extern int SHParseDisplayName(string name, IntPtr bindCtx, out IntPtr pidl, uint sfgaoIn, out uint sfgaoOut);

        // Buat shortcut .lnk untuk path .exe/berkas, atau untuk app terpaket ("aumid:ID").
        public static bool CreateShortcut(string launch, string lnkPath)
        {
            object link = null;
            IntPtr pidl = IntPtr.Zero;
            try
            {
                link = new CShellLink();
                IShellLinkW sl = (IShellLinkW)link;
                if (launch.StartsWith("aumid:", StringComparison.OrdinalIgnoreCase))
                {
                    uint attrs;
                    if (SHParseDisplayName(@"shell:AppsFolder\" + launch.Substring(6), IntPtr.Zero, out pidl, 0, out attrs) != 0) return false;
                    sl.SetIDList(pidl);
                }
                else
                {
                    sl.SetPath(launch);
                    try { sl.SetWorkingDirectory(Path.GetDirectoryName(launch)); } catch { }
                }
                ((IPersistFile)link).Save(lnkPath, true);
                return true;
            }
            catch { return false; }
            finally
            {
                if (pidl != IntPtr.Zero) Marshal.FreeCoTaskMem(pidl);
                if (link != null) Marshal.ReleaseComObject(link);
            }
        }

        static readonly Dictionary<string, LinkInfo> cache = new Dictionary<string, LinkInfo>(StringComparer.OrdinalIgnoreCase);

        public static bool IsLink(string launch)
        {
            return launch != null && launch.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
        }

        public static LinkInfo Get(string path)
        {
            LinkInfo info;
            if (cache.TryGetValue(path, out info)) return info;
            info = new LinkInfo();
            object link = null;
            try
            {
                link = new CShellLink();
                ((IPersistFile)link).Load(path, 0);
                IShellLinkW sl = (IShellLinkW)link;
                StringBuilder sb = new StringBuilder(1024);
                sl.GetPath(sb, sb.Capacity, IntPtr.Zero, 0);
                info.Target = sb.Length > 0 ? sb.ToString() : null;
                sb.Length = 0;
                sl.GetArguments(sb, sb.Capacity);
                info.Args = sb.ToString();
                Native.IPropertyStore ps = link as Native.IPropertyStore;
                if (ps != null)
                {
                    Native.PROPERTYKEY key = new Native.PROPERTYKEY();
                    key.fmtid = new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"); key.pid = 5;
                    Native.PROPVARIANT pv;
                    if (ps.GetValue(ref key, out pv) == 0)
                    {
                        if (pv.vt == 31) info.Aumid = Marshal.PtrToStringUni(pv.p);
                        Native.PropVariantClear(ref pv);
                    }
                }
            }
            catch { }
            finally { if (link != null) Marshal.ReleaseComObject(link); }
            if (string.IsNullOrEmpty(info.Aumid)) info.Aumid = null;
            cache[path] = info;
            return info;
        }

        // Apakah grup jendela yang berjalan ini milik aplikasi dari shortcut tersebut?
        public static bool Matches(string lnk, WinGroup g)
        {
            LinkInfo li = Get(lnk);
            if (li.Aumid != null && g.Aumid != null && string.Equals(li.Aumid, g.Aumid, StringComparison.OrdinalIgnoreCase)) return true;
            if (g.Exe == null) return false;
            string target = li.Target;
            // File Explorer: shortcut-nya tidak punya path, hanya AUMID
            if (target == null && li.Aumid != null && li.Aumid.Equals("Microsoft.Windows.Explorer", StringComparison.OrdinalIgnoreCase))
                return Path.GetFileName(g.Exe).Equals("explorer.exe", StringComparison.OrdinalIgnoreCase);
            if (target == null) return false;
            if (string.Equals(target, g.Exe, StringComparison.OrdinalIgnoreCase)) return true;
            // Aplikasi Squirrel (Discord, dll.): Update.exe --processStart Discord.exe
            int i = li.Args == null ? -1 : li.Args.IndexOf("--processStart", StringComparison.OrdinalIgnoreCase);
            if (i >= 0)
            {
                string rest = li.Args.Substring(i + "--processStart".Length).Trim().Trim('"');
                int sp = rest.IndexOfAny(new[] { ' ', '"' });
                string exeName = sp > 0 ? rest.Substring(0, sp) : rest;
                return Path.GetFileName(g.Exe).Equals(exeName, StringComparison.OrdinalIgnoreCase)
                    && g.Exe.StartsWith(Path.GetDirectoryName(target), StringComparison.OrdinalIgnoreCase);
            }
            return false;
        }

        static string TaskbarPinDir
        {
            get
            {
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
                    @"Microsoft\Internet Explorer\Quick Launch\User Pinned\TaskBar");
            }
        }

        // Salin pin taskbar ke %APPDATA%\wiios\pins (supaya tetap ada walau dilepas dari taskbar),
        // urut sesuai urutan di taskbar.
        public static List<PinSpec> ImportTaskbarPins()
        {
            List<PinSpec> list = new List<PinSpec>();
            if (!Directory.Exists(TaskbarPinDir)) return list;
            string[] files = Directory.GetFiles(TaskbarPinDir, "*.lnk");
            byte[] fav = null;
            try
            {
                using (RegistryKey k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Explorer\Taskband"))
                    fav = k == null ? null : k.GetValue("Favorites") as byte[];
            }
            catch { }
            List<KeyValuePair<int, string>> ordered = new List<KeyValuePair<int, string>>();
            foreach (string f in files)
            {
                int pos = fav == null ? -1 : IndexOf(fav, Encoding.Unicode.GetBytes(Path.GetFileName(f)));
                ordered.Add(new KeyValuePair<int, string>(pos < 0 ? int.MaxValue : pos, f));
            }
            ordered.Sort(delegate (KeyValuePair<int, string> a, KeyValuePair<int, string> b)
            {
                int c = a.Key.CompareTo(b.Key);
                return c != 0 ? c : string.Compare(a.Value, b.Value, StringComparison.OrdinalIgnoreCase);
            });

            // Subfolder sendiri: tidak menimpa shortcut yang dikeluarkan dari folder ke Dock (yang ada di pins\).
            string dest = Path.Combine(Settings.Dir, "pins", "taskbar");
            Directory.CreateDirectory(dest);
            foreach (KeyValuePair<int, string> kv in ordered)
            {
                string copy = Path.Combine(dest, Path.GetFileName(kv.Value));
                try { File.Copy(kv.Value, copy, true); } catch { continue; }
                cache.Remove(copy);
                PinSpec p = new PinSpec();
                p.Launch = copy;
                list.Add(p);
            }
            return list;
        }

        static int IndexOf(byte[] hay, byte[] needle)
        {
            for (int i = 0; i <= hay.Length - needle.Length; i++)
            {
                int j = 0;
                while (j < needle.Length && hay[i + j] == needle[j]) j++;
                if (j == needle.Length) return i;
            }
            return -1;
        }
    }
}
