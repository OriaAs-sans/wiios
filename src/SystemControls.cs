using System;
using System.Collections.Generic;
using System.Linq;
using System.Management;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;

namespace Wiios
{
    // ---------- Volume (Core Audio, API resmi) ----------
    internal sealed class Audio : IDisposable
    {
        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
        class MMDeviceEnumeratorCo { }

        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator
        {
            [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
            [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice dev);
            [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IMMDevice dev);
            [PreserveSig] int RegisterEndpointNotificationCallback(IntPtr client);
            [PreserveSig] int UnregisterEndpointNotificationCallback(IntPtr client);
        }

        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice
        {
            [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
        }

        [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioEndpointVolume
        {
            [PreserveSig] int RegisterControlChangeNotify(IntPtr n);
            [PreserveSig] int UnregisterControlChangeNotify(IntPtr n);
            [PreserveSig] int GetChannelCount(out uint c);
            [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid ctx);
            [PreserveSig] int SetMasterVolumeLevelScalar(float lvl, ref Guid ctx);
            [PreserveSig] int GetMasterVolumeLevel(out float db);
            [PreserveSig] int GetMasterVolumeLevelScalar(out float lvl);
            [PreserveSig] int SetChannelVolumeLevel(uint ch, float db, ref Guid ctx);
            [PreserveSig] int SetChannelVolumeLevelScalar(uint ch, float lvl, ref Guid ctx);
            [PreserveSig] int GetChannelVolumeLevel(uint ch, out float db);
            [PreserveSig] int GetChannelVolumeLevelScalar(uint ch, out float lvl);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
        }

        IAudioEndpointVolume vol;
        object device, enumerator;
        Guid ctx = OwnContext;
        // Konteks perubahan volume dari slider wiios sendiri: OSD notch tidak perlu menampilkannya.
        public static readonly Guid OwnContext = new Guid("6f1d2a5e-93c4-4b7a-9e0d-51a7c3e8b204");

        public bool Available { get { return vol != null; } }

        // Dipakai AppAudio: satu kelas COM enumerator saja (dua kelas ComImport ber-CLSID sama membuat cast gagal).
        internal static object OpenSessionManager(out object enumeratorObj, out object deviceObj)
        {
            enumeratorObj = null; deviceObj = null;
            enumeratorObj = new MMDeviceEnumeratorCo();
            IMMDevice dev;
            if (((IMMDeviceEnumerator)enumeratorObj).GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return null;
            deviceObj = dev;
            Guid iid = typeof(IAudioSessionManager2).GUID;
            object o;
            return dev.Activate(ref iid, 23 /* CLSCTX_ALL */, IntPtr.Zero, out o) == 0 ? o : null;
        }

        public Audio() : this(0) { }

        // flow: 0 = keluaran (speaker), 1 = masukan (mikrofon). Perangkat bawaan Windows untuk peran multimedia.
        public Audio(int flow)
        {
            try
            {
                enumerator = new MMDeviceEnumeratorCo();
                IMMDevice dev;
                if (((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(flow == 1 ? 1 : 0 /*render/capture*/, 1 /*multimedia*/, out dev) != 0 || dev == null) return;
                device = dev;
                Guid iid = typeof(IAudioEndpointVolume).GUID;
                object o;
                if (dev.Activate(ref iid, 23 /*CLSCTX_ALL*/, IntPtr.Zero, out o) == 0) vol = (IAudioEndpointVolume)o;
            }
            catch { vol = null; }
        }

        public float Level
        {
            get { float v = 0; if (vol != null) vol.GetMasterVolumeLevelScalar(out v); return v; }
            set { if (vol != null) vol.SetMasterVolumeLevelScalar(Math.Max(0f, Math.Min(1f, value)), ref ctx); }
        }

        public bool Muted
        {
            get { bool m = false; if (vol != null) vol.GetMute(out m); return m; }
            set { if (vol != null) vol.SetMute(value, ref ctx); }
        }

        public void Dispose()
        {
            if (vol != null) { Marshal.ReleaseComObject(vol); vol = null; }
            if (device != null) { Marshal.ReleaseComObject(device); device = null; }
            if (enumerator != null) { Marshal.ReleaseComObject(enumerator); enumerator = null; }
        }

        // Memantau volume perangkat keluaran bawaan (untuk OSD di notch). Berbasis callback Core Audio:
        // nol CPU saat volume tidak berubah. Callback datang dari thread audio, diteruskan ke thread UI.
        // Perangkat bawaan berganti (headset dicolok): pemantauan pindah ke perangkat baru tanpa menampilkan OSD.
        internal sealed class Watch : IDisposable
        {
            readonly System.Windows.Forms.Control ui;
            readonly Action<int, bool> changed;   // (persen 0-100, bisu), di thread UI
            object enumerator;
            IAudioEndpointVolume vol;
            object device;
            IntPtr volCb, devCb;
            AudioCallback cb;
            int lastLevel = -1;
            bool lastMuted, dead;

            public Watch(System.Windows.Forms.Control ui, Action<int, bool> changed)
            {
                this.ui = ui; this.changed = changed;
                cb = new AudioCallback();
                cb.Volume = OnVolumeThread;
                cb.DefaultChanged = delegate { Post(Bind); };
                try
                {
                    enumerator = new MMDeviceEnumeratorCo();
                    devCb = Marshal.GetComInterfaceForObject(cb, typeof(IMMNotificationClient));
                    if (((IMMDeviceEnumerator)enumerator).RegisterEndpointNotificationCallback(devCb) != 0) { Marshal.Release(devCb); devCb = IntPtr.Zero; }
                }
                catch (Exception e) { Program.Log(e); }
                Bind();
            }

            void Bind()
            {
                if (dead) return;
                Unbind();
                try
                {
                    IMMDevice dev;
                    if (enumerator == null || ((IMMDeviceEnumerator)enumerator).GetDefaultAudioEndpoint(0, 1, out dev) != 0 || dev == null) return;
                    device = dev;
                    Guid iid = typeof(IAudioEndpointVolume).GUID;
                    object o;
                    if (dev.Activate(ref iid, 23, IntPtr.Zero, out o) != 0) return;
                    vol = (IAudioEndpointVolume)o;
                    float lvl; bool m;
                    if (vol.GetMasterVolumeLevelScalar(out lvl) == 0) lastLevel = (int)Math.Round(lvl * 100);
                    if (vol.GetMute(out m) == 0) lastMuted = m;   // nilai awal: bukan perubahan, jangan tampil
                    volCb = Marshal.GetComInterfaceForObject(cb, typeof(IAudioEndpointVolumeCallback));
                    if (vol.RegisterControlChangeNotify(volCb) != 0) { Marshal.Release(volCb); volCb = IntPtr.Zero; }
                }
                catch (Exception e) { Program.Log(e); }
            }

            void Unbind()
            {
                try
                {
                    if (vol != null && volCb != IntPtr.Zero) vol.UnregisterControlChangeNotify(volCb);
                }
                catch { }
                if (volCb != IntPtr.Zero) { Marshal.Release(volCb); volCb = IntPtr.Zero; }
                if (vol != null) { Marshal.ReleaseComObject(vol); vol = null; }
                if (device != null) { Marshal.ReleaseComObject(device); device = null; }
            }

            // Thread audio: baca datanya di sini (penunjuknya hanya sah selama callback), lalu ke thread UI.
            void OnVolumeThread(Guid ctx, bool muted, float level)
            {
                if (dead) return;
                Post(delegate
                {
                    int pct = (int)Math.Round(Math.Max(0f, Math.Min(1f, level)) * 100);
                    bool same = pct == lastLevel && muted == lastMuted;
                    lastLevel = pct; lastMuted = muted;
                    if (same || ctx == OwnContext) return;   // hanya kanal berubah / slider wiios sendiri
                    changed(pct, muted);
                });
            }

            void Post(System.Windows.Forms.MethodInvoker a)
            {
                try { if (!dead && !ui.IsDisposed && ui.IsHandleCreated) ui.BeginInvoke(new System.Windows.Forms.MethodInvoker(delegate { if (!dead) a(); })); }
                catch { }
            }

            public void Dispose()
            {
                if (dead) return;
                dead = true;
                Unbind();
                try { if (enumerator != null && devCb != IntPtr.Zero) ((IMMDeviceEnumerator)enumerator).UnregisterEndpointNotificationCallback(devCb); } catch { }
                if (devCb != IntPtr.Zero) { Marshal.Release(devCb); devCb = IntPtr.Zero; }
                if (enumerator != null) { Marshal.ReleaseComObject(enumerator); enumerator = null; }
            }
        }
    }

    // Antarmuka callback Core Audio. Harus publik supaya Windows bisa memanggil objek .NET lewat COM.
    [ComImport, Guid("657804FA-D6AD-4496-8A60-352752AF4F89"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IAudioEndpointVolumeCallback
    {
        [PreserveSig] int OnNotify(IntPtr data);
    }

    [ComImport, Guid("7991EEC9-7E89-4D85-8390-6C703CEC60C0"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    public interface IMMNotificationClient
    {
        [PreserveSig] int OnDeviceStateChanged([MarshalAs(UnmanagedType.LPWStr)] string id, int state);
        [PreserveSig] int OnDeviceAdded([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDeviceRemoved([MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnDefaultDeviceChanged(int flow, int role, [MarshalAs(UnmanagedType.LPWStr)] string id);
        [PreserveSig] int OnPropertyValueChanged([MarshalAs(UnmanagedType.LPWStr)] string id, IntPtr key);   // PROPERTYKEY per nilai = penunjuk di x64
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    public sealed class AudioCallback : IAudioEndpointVolumeCallback, IMMNotificationClient
    {
        internal Action<Guid, bool, float> Volume;
        internal Action DefaultChanged;

        // AUDIO_VOLUME_NOTIFICATION_DATA: GUID konteks (16 byte), BOOL bisu, float volume utama, ...
        public int OnNotify(IntPtr data)
        {
            try
            {
                if (data == IntPtr.Zero) return 0;
                byte[] g = new byte[16];
                Marshal.Copy(data, g, 0, 16);
                bool muted = Marshal.ReadInt32(data, 16) != 0;
                float level = BitConverter.ToSingle(BitConverter.GetBytes(Marshal.ReadInt32(data, 20)), 0);
                Action<Guid, bool, float> v = Volume;
                if (v != null) v(new Guid(g), muted, level);
            }
            catch { }
            return 0;
        }

        public int OnDefaultDeviceChanged(int flow, int role, string id)
        {
            if (flow == 0 && role == 1) { Action d = DefaultChanged; if (d != null) d(); }   // keluaran, multimedia
            return 0;
        }

        public int OnDeviceStateChanged(string id, int state) { return 0; }
        public int OnDeviceAdded(string id) { return 0; }
        public int OnDeviceRemoved(string id) { return 0; }
        public int OnPropertyValueChanged(string id, IntPtr key) { return 0; }
    }

    // ---------- Kecerahan layar laptop (WMI, tanpa admin). Dimuat hanya saat Pusat Kontrol dibuka. ----------
    internal static class Brightness
    {
        static volatile bool unsupported;          // PC tanpa layar internal: jangan tanya WMI lagi tiap panel dibuka
        static int pending = -1, busy;
        static volatile int cached = -1;
        public static int Cached { get { return unsupported ? -1 : cached; } }   // nilai terakhir yang diketahui

        public static int Get()
        {
            if (unsupported) return -1;
            try
            {
                using (ManagementObjectSearcher s = new ManagementObjectSearcher("root\\WMI", "SELECT CurrentBrightness FROM WmiMonitorBrightness"))
                using (ManagementObjectCollection col = s.Get())
                    foreach (ManagementObject o in col)
                        using (o) return cached = Convert.ToInt32(o["CurrentBrightness"]);
            }
            catch (ManagementException ex)
            {
                // Hanya kode "tidak ada/tidak didukung" yang dianggap permanen; error sesaat lainnya memakai nilai terakhir.
                if (ex.ErrorCode == ManagementStatus.NotSupported || ex.ErrorCode == ManagementStatus.InvalidClass
                    || ex.ErrorCode == ManagementStatus.InvalidNamespace) { unsupported = true; return -1; }
                return cached;
            }
            catch { return cached; }
            unsupported = true;
            return -1; // koleksi kosong: tidak didukung (mis. monitor eksternal)
        }

        // Dipanggil saat slider digeser. WMI butuh 100-300 ms per panggilan, jadi dikerjakan di thread latar
        // dan hanya nilai terakhir yang dikirim (slider tetap mulus, UI tidak tersendat).
        public static int LastOwnSet = Environment.TickCount - 100000;   // slider wiios sendiri: OSD notch diam sebentar

        public static void SetAsync(int percent)
        {
            cached = percent;
            LastOwnSet = Environment.TickCount;
            Interlocked.Exchange(ref pending, percent);
            if (Interlocked.CompareExchange(ref busy, 1, 0) != 0) return;
            ThreadPool.QueueUserWorkItem(delegate
            {
                while (true)
                {
                    int v;
                    while ((v = Interlocked.Exchange(ref pending, -1)) >= 0) Set(v);
                    Interlocked.Exchange(ref busy, 0);
                    if (Volatile.Read(ref pending) < 0 || Interlocked.CompareExchange(ref busy, 1, 0) != 0) break;
                }
            });
        }

        static void Set(int percent)
        {
            try
            {
                using (ManagementClass c = new ManagementClass("root\\WMI", "WmiMonitorBrightnessMethods", null))
                using (ManagementObjectCollection col = c.GetInstances())
                    foreach (ManagementObject o in col)
                        using (o) o.InvokeMethod("WmiSetBrightness", new object[] { (uint)1, (byte)Math.Max(0, Math.Min(100, percent)) });
            }
            catch { }
        }
    }

    // ---------- Wi-Fi (Native WiFi API). wiios hanya menyambung ke jaringan yang profilnya sudah ada;
    // jaringan baru (butuh kata sandi) diserahkan ke panel Wi-Fi Windows, jadi wiios tidak pernah memegang sandi. ----------
    internal sealed class WifiNetwork
    {
        public string Ssid, Profile;
        public int Signal;           // 0..100
        public bool Secured, Connected, HasProfile;
        public int BssType;
    }

    internal sealed class Wifi : IDisposable
    {
        [DllImport("wlanapi.dll")] static extern int WlanOpenHandle(uint ver, IntPtr res, out uint neg, out IntPtr h);
        [DllImport("wlanapi.dll")] static extern int WlanCloseHandle(IntPtr h, IntPtr res);
        [DllImport("wlanapi.dll")] static extern int WlanEnumInterfaces(IntPtr h, IntPtr res, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern int WlanGetAvailableNetworkList(IntPtr h, ref Guid iface, uint flags, IntPtr res, out IntPtr list);
        [DllImport("wlanapi.dll")] static extern int WlanScan(IntPtr h, ref Guid iface, IntPtr ssid, IntPtr ie, IntPtr res);
        [DllImport("wlanapi.dll")] static extern int WlanDisconnect(IntPtr h, ref Guid iface, IntPtr res);
        [DllImport("wlanapi.dll")] static extern int WlanConnect(IntPtr h, ref Guid iface, ref ConnParams p, IntPtr res);
        [DllImport("wlanapi.dll")] static extern void WlanFreeMemory(IntPtr p);

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct ConnParams
        {
            public int mode;                                    // 0 = pakai profil
            [MarshalAs(UnmanagedType.LPWStr)] public string profile;
            public IntPtr ssid, bssids;
            public int bssType;
            public uint flags;
        }

        IntPtr handle;
        Guid iface;
        public bool Available { get; private set; }

        public Wifi()
        {
            uint neg;
            if (WlanOpenHandle(2, IntPtr.Zero, out neg, out handle) != 0) return;
            IntPtr list;
            if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0) return;
            try
            {
                int n = Marshal.ReadInt32(list);
                if (n <= 0) return;
                byte[] g = new byte[16];
                Marshal.Copy(IntPtr.Add(list, 8), g, 0, 16);   // WLAN_INTERFACE_INFO pertama: GUID di awal
                iface = new Guid(g);
                Available = true;
            }
            finally { WlanFreeMemory(list); }
        }

        public void Scan() { if (Available) WlanScan(handle, ref iface, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero); }

        public List<WifiNetwork> Networks()
        {
            List<WifiNetwork> result = new List<WifiNetwork>();
            if (!Available) return result;
            IntPtr list;
            if (WlanGetAvailableNetworkList(handle, ref iface, 0, IntPtr.Zero, out list) != 0) return result;
            try
            {
                int n = Marshal.ReadInt32(list);
                const int size = 628;                           // sizeof(WLAN_AVAILABLE_NETWORK)
                for (int i = 0; i < n; i++)
                {
                    IntPtr p = IntPtr.Add(list, 8 + i * size);
                    WifiNetwork w = new WifiNetwork();
                    w.Profile = Marshal.PtrToStringUni(p);
                    int len = Math.Min(32, Marshal.ReadInt32(p, 512));
                    byte[] ssid = new byte[len];
                    Marshal.Copy(IntPtr.Add(p, 516), ssid, 0, len);
                    w.Ssid = Encoding.UTF8.GetString(ssid);
                    w.BssType = Marshal.ReadInt32(p, 548);
                    w.Signal = Marshal.ReadInt32(p, 604);
                    w.Secured = Marshal.ReadInt32(p, 608) != 0;
                    int flags = Marshal.ReadInt32(p, 620);
                    w.Connected = (flags & 1) != 0;
                    w.HasProfile = (flags & 2) != 0 && !string.IsNullOrEmpty(w.Profile);
                    if (w.Ssid.Length == 0) continue;           // jaringan tersembunyi
                    result.Add(w);
                }
            }
            finally { WlanFreeMemory(list); }
            // satu baris per SSID: utamakan yang tersambung / punya profil / sinyal terkuat
            return result.GroupBy(w => w.Ssid)
                .Select(gr => gr.OrderByDescending(w => w.Connected).ThenByDescending(w => w.HasProfile).ThenByDescending(w => w.Signal).First())
                .OrderByDescending(w => w.Connected).ThenByDescending(w => w.HasProfile).ThenByDescending(w => w.Signal)
                .ToList();
        }

        public bool Connect(WifiNetwork w)
        {
            if (!Available || !w.HasProfile) return false;
            ConnParams p = new ConnParams();
            p.mode = 0; p.profile = w.Profile; p.bssType = w.BssType == 0 ? 1 : w.BssType;
            return WlanConnect(handle, ref iface, ref p, IntPtr.Zero) == 0;
        }

        public void Disconnect() { if (Available) WlanDisconnect(handle, ref iface, IntPtr.Zero); }

        public void Dispose()
        {
            if (handle != IntPtr.Zero) { WlanCloseHandle(handle, IntPtr.Zero); handle = IntPtr.Zero; }
        }
    }
}
