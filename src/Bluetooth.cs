using System;
using System.Collections.Generic;
using System.Windows.Forms;
#if WINRT
using Windows.Devices.Enumeration;
using Windows.Devices.Radios;
using Windows.Foundation;
#endif

namespace Wiios
{
    internal sealed class BtDevice
    {
        public string Id, Name = "", Category = "";
        public bool Connected;
        public int Battery = -1;   // persen; -1 = tidak diketahui
        internal bool PeekPending;
    }

    // Bluetooth (docs\keamanan\bluetooth.md): status radio, daftar perangkat yang sudah dipasangkan beserta status sambung dan baterai
    // (bila Windows menyediakannya), dan intip notch saat perangkat tersambung atau mode pesawat berubah.
    // Hanya MEMBACA. Tidak memasangkan, menyambungkan, atau memutus perangkat; satu-satunya tindakan: nyalakan/matikan radio atas klik pengguna.
    // WinRT lewat event (tanpa polling), tanpa await (lihat MediaSmtc.cs). Di build tanpa WinRT semua ini tidak aktif.
    internal static partial class Bt
    {
        static Control ui;
        static readonly Dictionary<string, BtDevice> devs = new Dictionary<string, BtDevice>();
        static bool btOn, btKnown;
        public static event Action Changed;   // thread UI: daftar atau status radio berubah

        public static bool Available { get { return btKnown; } }
        public static bool RadioOn { get { return btOn; } }

        public static void Init(Control owner) { ui = owner; }

        // Pemantauan nyala bila Pusat Kontrol atau intip notch memakainya.
        // Pemantau menambah sekitar 5 MB RAM, jadi hanya menyala bila intip notch dinyalakan, atau selama Pusat Kontrol terbuka.
        // Setelah panel ditutup pemantau dibiarkan hidup 60 detik: membuka panel lagi tidak mengulang pencarian perangkat dari nol.
        static int demand;
        static Timer coolOff;
        static bool Cooling { get { return coolOff != null && coolOff.Enabled; } }
        public static void Apply() { ApplyImpl(Settings.NotchBt || (Settings.BtOn && (demand > 0 || Cooling))); }
        public static void Demand(int delta)
        {
            demand = Math.Max(0, demand + delta);
            if (delta > 0 && coolOff != null) coolOff.Stop();
            if (delta < 0 && demand == 0 && !Settings.NotchBt)
            {
                if (coolOff == null)
                {
                    coolOff = new Timer();
                    coolOff.Interval = 60000;
                    coolOff.Tick += delegate { coolOff.Stop(); Apply(); };
                }
                coolOff.Stop(); coolOff.Start();
            }
            Apply();
        }

        // Perangkat tersambung dulu, lalu urut nama. Salinan (aman dibaca di thread UI).
        public static List<BtDevice> Devices()
        {
            List<BtDevice> list = new List<BtDevice>(devs.Values);
            list.Sort(delegate (BtDevice a, BtDevice b)
            {
                if (a.Connected != b.Connected) return a.Connected ? -1 : 1;
                return string.Compare(a.Name, b.Name, StringComparison.CurrentCultureIgnoreCase);
            });
            return list;
        }

        static void Raise() { Action h = Changed; if (h != null) h(); }

        static void Post(Action a)
        {
            try
            {
                if (ui != null && !ui.IsDisposed && ui.IsHandleCreated)
                    ui.BeginInvoke(new MethodInvoker(delegate { try { a(); } catch (Exception e) { Program.Log(e); } }));
            }
            catch { }
        }

        static void PeekDevice(BtDevice d)
        {
            if (!Settings.NotchBt) return;
            Program.PeekNotch(d.Name.Length == 0 ? "Perangkat Bluetooth" : d.Name, d.Battery >= 0 ? "Baterai " + d.Battery + "%" : "Tersambung");
        }

#if WINRT
        static bool running, initial;
        static int gen;
        static DeviceWatcher watcher;
        static List<Radio> radios = new List<Radio>();
        static Timer radioDebounce, connectDebounce;
        static bool lastAnyOn, lastBtOn;
        static TypedEventHandler<DeviceWatcher, DeviceInformation> onAdded;
        static TypedEventHandler<DeviceWatcher, DeviceInformationUpdate> onUpdated, onRemoved;
        static TypedEventHandler<DeviceWatcher, object> onDone;
        static TypedEventHandler<Radio, object> onRadio;

        const string Aqs = "System.Devices.Aep.ProtocolId:=\"{e0cbf06c-cd8b-4647-bb8a-263b43f0f974}\" AND System.Devices.Aep.IsPaired:=System.StructuredQueryType.Boolean#True";
        static readonly string[] Props = { "System.Devices.Aep.IsConnected", "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2", "System.Devices.Aep.Category" };
        const string KeyConn = "System.Devices.Aep.IsConnected", KeyBat = "{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2", KeyCat = "System.Devices.Aep.Category";

        static void Then<T>(IAsyncOperation<T> op, Action<T> ok)
        {
            op.Completed = delegate (IAsyncOperation<T> o, AsyncStatus st)
            {
                T r = default(T);
                bool good = false;
                if (st == AsyncStatus.Completed) { try { r = o.GetResults(); good = true; } catch { } }
                if (good) Post(delegate { ok(r); });
            };
        }

        static void ApplyImpl(bool want)
        {
            if (want && !running) Start();
            else if (!want && running) Stop();
        }

        static void Start()
        {
            running = true; initial = true;
            int g = ++gen;
            radioDebounce = new Timer(); radioDebounce.Interval = 600;
            radioDebounce.Tick += delegate { radioDebounce.Stop(); RadioSettled(); };
            connectDebounce = new Timer(); connectDebounce.Interval = 1500;   // baterai sering datang sesaat setelah tersambung
            connectDebounce.Tick += delegate { connectDebounce.Stop(); FlushConnectPeeks(); };
            onRadio = delegate { Post(delegate { if (radioDebounce != null) { radioDebounce.Stop(); radioDebounce.Start(); } }); };
            Then(Radio.RequestAccessAsync(), delegate (RadioAccessStatus st)
            {
                if (!running || g != gen || st != RadioAccessStatus.Allowed) return;
                Then(Radio.GetRadiosAsync(), delegate (IReadOnlyList<Radio> list)
                {
                    if (!running || g != gen) return;
                    radios = new List<Radio>(list);
                    foreach (Radio r in radios) { try { r.StateChanged += onRadio; } catch { } }
                    lastAnyOn = AnyOn(); lastBtOn = BtRadioOn();
                    btOn = lastBtOn; btKnown = FindBt() != null;
                    Raise();
                });
            });
            try
            {
                watcher = DeviceInformation.CreateWatcher(Aqs, Props, DeviceInformationKind.AssociationEndpoint);
                onAdded = delegate (DeviceWatcher w, DeviceInformation i) { string id = i.Id, n = i.Name; Dictionary<string, object> p = Copy(i.Properties); Post(delegate { Upsert(id, n, p); }); };
                onUpdated = delegate (DeviceWatcher w, DeviceInformationUpdate u) { string id = u.Id; Dictionary<string, object> p = Copy(u.Properties); Post(delegate { Upsert(id, null, p); }); };
                onRemoved = delegate (DeviceWatcher w, DeviceInformationUpdate u) { string id = u.Id; Post(delegate { if (devs.Remove(id)) Raise(); }); };
                onDone = delegate (DeviceWatcher w, object o) { Post(delegate { initial = false; Raise(); }); };
                watcher.Added += onAdded; watcher.Updated += onUpdated; watcher.Removed += onRemoved; watcher.EnumerationCompleted += onDone;
                watcher.Start();
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void Stop()
        {
            running = false; gen++;
            try
            {
                if (watcher != null)
                {
                    watcher.Added -= onAdded; watcher.Updated -= onUpdated; watcher.Removed -= onRemoved; watcher.EnumerationCompleted -= onDone;
                    if (watcher.Status == DeviceWatcherStatus.Started || watcher.Status == DeviceWatcherStatus.EnumerationCompleted) watcher.Stop();
                }
            }
            catch { }
            watcher = null;
            foreach (Radio r in radios) { try { r.StateChanged -= onRadio; } catch { } }
            radios.Clear();
            if (radioDebounce != null) { radioDebounce.Dispose(); radioDebounce = null; }
            if (connectDebounce != null) { connectDebounce.Dispose(); connectDebounce = null; }
            devs.Clear(); btKnown = false; btOn = false;
            Raise();
        }

        static Dictionary<string, object> Copy(IReadOnlyDictionary<string, object> src)
        {
            Dictionary<string, object> d = new Dictionary<string, object>();
            try { foreach (KeyValuePair<string, object> kv in src) d[kv.Key] = kv.Value; } catch { }
            return d;
        }

        static void Upsert(string id, string name, Dictionary<string, object> p)
        {
            if (!running) return;
            BtDevice d;
            if (!devs.TryGetValue(id, out d)) { if (devs.Count >= 40) return; d = new BtDevice(); d.Id = id; devs[id] = d; }
            bool was = d.Connected;
            if (!string.IsNullOrEmpty(name)) d.Name = name.Trim();
            object o;
            if (p.TryGetValue(KeyConn, out o) && o is bool) d.Connected = (bool)o;
            if (p.TryGetValue(KeyBat, out o)) { try { d.Battery = o == null ? -1 : Math.Max(0, Math.Min(100, Convert.ToInt32(o))); } catch { d.Battery = -1; } }
            if (p.TryGetValue(KeyCat, out o) && o != null)
            {
                string[] arr = o as string[];
                d.Category = arr != null ? string.Join(",", arr) : o.ToString();
            }
            if (!d.Connected) d.Battery = -1;
            if (!initial && !was && d.Connected)
            {
                d.PeekPending = true;
                if (connectDebounce != null) { connectDebounce.Stop(); connectDebounce.Start(); }
            }
            Raise();
        }

        static void FlushConnectPeeks()
        {
            foreach (BtDevice d in devs.Values)
                if (d.PeekPending) { d.PeekPending = false; if (d.Connected) PeekDevice(d); }
        }

        static Radio FindBt() { foreach (Radio r in radios) if (r.Kind == RadioKind.Bluetooth) return r; return null; }
        static bool BtRadioOn() { Radio r = FindBt(); return r != null && r.State == RadioState.On; }
        static bool AnyOn() { foreach (Radio r in radios) if (r.State == RadioState.On) return true; return false; }

        // Perubahan radio sudah tenang: mode pesawat (semua mati/nyala lagi) didahulukan dari perubahan satu radio.
        static void RadioSettled()
        {
            bool any = AnyOn(), bt = BtRadioOn();
            btOn = bt;
            if (Settings.NotchBt)
            {
                if (lastAnyOn && !any && radios.Count > 0) Program.PeekNotch("Mode pesawat", "Aktif");
                else if (!lastAnyOn && any) Program.PeekNotch("Mode pesawat", "Mati");
                else if (bt != lastBtOn) Program.PeekNotch("Bluetooth", bt ? "Aktif" : "Mati");
            }
            lastAnyOn = any; lastBtOn = bt;
            Raise();
        }

        // Atas klik pengguna di Pusat Kontrol: nyalakan atau matikan radio Bluetooth.
        public static void SetRadio(bool on)
        {
            Radio r = FindBt();
            if (r == null) return;
            Then(r.SetStateAsync(on ? RadioState.On : RadioState.Off), delegate (RadioAccessStatus st) { if (running) { btOn = BtRadioOn(); Raise(); } });
        }
#else
        static void ApplyImpl(bool want) { }
        public static void SetRadio(bool on) { }
#endif
    }
}
