using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace Wiios
{
    // Volume per app (docs\keamanan\volume-per-app.md). Core Audio resmi: IMMDeviceEnumerator -> IAudioSessionManager2
    // -> sesi -> ISimpleAudioVolume. Tanpa IPolicyConfig. Dipakai hanya selama Pusat Kontrol terbuka (dibuat saat dibuka,
    // dibuang saat ditutup); pemberitahuan sesi baru didaftarkan saat itu dan dilepas di Dispose.
    internal sealed class AppSession
    {
        public string Key, Name, ExePath;
        public float Volume;
        public bool Muted, System;
        internal List<ISimpleAudioVolume> Vols = new List<ISimpleAudioVolume>();
        public Bitmap Icon { get { return ExePath == null ? null : IconCache.Get(ExePath, IntPtr.Zero, 32); } }
    }

    [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface ISimpleAudioVolume
    {
        [PreserveSig] int SetMasterVolume(float level, ref Guid ctx);
        [PreserveSig] int GetMasterVolume(out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int state);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string name);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string name, ref Guid ctx);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string path);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string path, ref Guid ctx);
        [PreserveSig] int GetGroupingParam(out Guid g);
        [PreserveSig] int SetGroupingParam(ref Guid g, ref Guid ctx);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr events);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
        [PreserveSig] int GetProcessId(out uint pid);
        [PreserveSig] int IsSystemSoundsSession();
        [PreserveSig] int SetDuckingPreference([MarshalAs(UnmanagedType.Bool)] bool optOut);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int count);
        [PreserveSig] int GetSession(int index, out IAudioSessionControl session);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr groupId, uint flags, out IAudioSessionControl session);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr groupId, uint flags, out ISimpleAudioVolume vol);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator e);
        [PreserveSig] int RegisterSessionNotification(IntPtr notification);
        [PreserveSig] int UnregisterSessionNotification(IntPtr notification);
        [PreserveSig] int RegisterDuckNotification([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr notification);
        [PreserveSig] int UnregisterDuckNotification(IntPtr notification);
    }

    [ComImport, Guid("641DD20B-4D41-49CC-ABA3-174B9477BB08"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioSessionNotification
    {
        [PreserveSig] int OnSessionCreated(IntPtr newSession);
    }

    // Callback sesi baru: datang dari thread audio, hanya meneruskan kabar "daftar berubah" ke thread UI.
    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class SessionCreatedCallback : IAudioSessionNotification
    {
        internal Action Created;
        public int OnSessionCreated(IntPtr newSession)
        {
            try { Action a = Created; if (a != null) a(); } catch { }
            return 0;
        }
    }

    internal sealed class AppAudio : IDisposable
    {
        readonly System.Windows.Forms.Control ui;
        readonly Action changed;
        object enumerator, device;
        IAudioSessionManager2 mgr;
        SessionCreatedCallback cb;
        IntPtr cbPtr;
        bool dead;
        readonly int selfPid = System.Diagnostics.Process.GetCurrentProcess().Id;
        public readonly List<AppSession> Sessions = new List<AppSession>();
        public bool Available { get { return mgr != null; } }

        public AppAudio(System.Windows.Forms.Control ui, Action changed)
        {
            this.ui = ui; this.changed = changed;
            try
            {
                object o = Audio.OpenSessionManager(out enumerator, out device);
                if (o == null) return;
                mgr = (IAudioSessionManager2)o;
                cb = new SessionCreatedCallback();
                cb.Created = delegate { Post(); };
                cbPtr = Marshal.GetComInterfaceForObject(cb, typeof(IAudioSessionNotification));
                if (mgr.RegisterSessionNotification(cbPtr) != 0) { Marshal.Release(cbPtr); cbPtr = IntPtr.Zero; }
                Refresh();
            }
            catch (Exception ex) { Program.Log(ex); mgr = null; }
        }

        void Post()
        {
            try { if (!dead && !ui.IsDisposed && ui.IsHandleCreated) ui.BeginInvoke(new System.Windows.Forms.MethodInvoker(delegate { if (!dead) changed(); })); }
            catch { }
        }

        static readonly Dictionary<string, string> nameCache = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        // Daftar ulang app yang sedang mengeluarkan suara (sesi aktif), dikelompokkan per exe. Dipanggil di thread UI.
        public void Refresh()
        {
            if (mgr == null || dead) return;
            ReleaseSessions();
            IAudioSessionEnumerator en = null;
            try
            {
                if (mgr.GetSessionEnumerator(out en) != 0 || en == null) return;
                int n;
                if (en.GetCount(out n) != 0) return;
                Dictionary<string, AppSession> byKey = new Dictionary<string, AppSession>(StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < n && Sessions.Count < 12; i++)
                {
                    IAudioSessionControl c;
                    if (en.GetSession(i, out c) != 0 || c == null) continue;
                    try
                    {
                        IAudioSessionControl2 c2 = (IAudioSessionControl2)c;
                        int state;
                        if (c2.GetState(out state) != 0 || state != 1) { Marshal.ReleaseComObject(c); continue; }   // 1 = aktif
                        uint pid;
                        c2.GetProcessId(out pid);
                        if ((int)pid == selfPid) { Marshal.ReleaseComObject(c); continue; }
                        bool sys = c2.IsSystemSoundsSession() == 0;
                        string path = sys ? null : ExePath((int)pid);
                        string key = sys ? "sys" : (path ?? "pid:" + pid);
                        ISimpleAudioVolume v = (ISimpleAudioVolume)c;
                        AppSession s;
                        if (!byKey.TryGetValue(key, out s))
                        {
                            s = new AppSession();
                            s.Key = key; s.System = sys; s.ExePath = path;
                            s.Name = sys ? "Suara sistem" : FriendlyName(path, c2, pid);
                            float lv; bool mu;
                            v.GetMasterVolume(out lv); v.GetMute(out mu);
                            s.Volume = lv; s.Muted = mu;
                            byKey[key] = s; Sessions.Add(s);
                        }
                        s.Vols.Add(v);
                    }
                    catch { try { Marshal.ReleaseComObject(c); } catch { } }
                }
            }
            catch (Exception ex) { Program.Log(ex); }
            finally { if (en != null) { try { Marshal.ReleaseComObject(en); } catch { } } }
            Sessions.Sort(delegate (AppSession a, AppSession b) { return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase); });
        }

        static string ExePath(int pid)
        {
            if (pid <= 0) return null;
            IntPtr hp = Native.OpenProcess(0x1000, false, pid);   // PROCESS_QUERY_LIMITED_INFORMATION: cukup untuk membaca path
            if (hp == IntPtr.Zero) return null;
            try
            {
                StringBuilder sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return Native.QueryFullProcessImageName(hp, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally { Native.CloseHandle(hp); }
        }

        static string FriendlyName(string path, IAudioSessionControl2 c2, uint pid)
        {
            string name;
            if (path != null)
            {
                if (nameCache.TryGetValue(path, out name)) return name;
                try
                {
                    System.Diagnostics.FileVersionInfo fi = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
                    name = !string.IsNullOrEmpty(fi.FileDescription) ? fi.FileDescription : fi.ProductName;
                }
                catch { name = null; }
                if (string.IsNullOrEmpty(name)) name = Path.GetFileNameWithoutExtension(path);
                if (nameCache.Count > 64) nameCache.Clear();
                nameCache[path] = name;
                return name;
            }
            string dn;
            if (c2.GetDisplayName(out dn) == 0 && !string.IsNullOrEmpty(dn)) return dn;
            return "App (PID " + pid + ")";
        }

        public void SetVolume(AppSession s, float v)
        {
            v = Math.Max(0f, Math.Min(1f, v));
            s.Volume = v;
            Guid ctx = Audio.OwnContext;   // OSD notch tidak ikut muncul
            foreach (ISimpleAudioVolume x in s.Vols) { try { x.SetMasterVolume(v, ref ctx); } catch { } }
            if (s.Muted && v > 0) SetMuted(s, false);
        }

        public void SetMuted(AppSession s, bool mute)
        {
            s.Muted = mute;
            Guid ctx = Audio.OwnContext;
            foreach (ISimpleAudioVolume x in s.Vols) { try { x.SetMute(mute, ref ctx); } catch { } }
        }

        void ReleaseSessions()
        {
            foreach (AppSession s in Sessions)
                foreach (ISimpleAudioVolume v in s.Vols) { try { Marshal.ReleaseComObject(v); } catch { } }
            Sessions.Clear();
        }

        public void Dispose()
        {
            if (dead) return;
            dead = true;
            try { if (mgr != null && cbPtr != IntPtr.Zero) mgr.UnregisterSessionNotification(cbPtr); } catch { }
            if (cbPtr != IntPtr.Zero) { Marshal.Release(cbPtr); cbPtr = IntPtr.Zero; }
            ReleaseSessions();
            if (mgr != null) { try { Marshal.ReleaseComObject(mgr); } catch { } mgr = null; }
            if (device != null) { try { Marshal.ReleaseComObject(device); } catch { } device = null; }
            if (enumerator != null) { try { Marshal.ReleaseComObject(enumerator); } catch { } enumerator = null; }
        }
    }
}
