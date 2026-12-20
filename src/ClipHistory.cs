using System;
using System.Collections.Generic;
using System.IO;
using System.Windows.Forms;

namespace Wiios
{
    internal sealed class ClipEntry
    {
        public string Text;
        public DateTime Time;
    }

    // Riwayat clipboard (teks saja), hanya di memori: tidak pernah ditulis ke disk. Dipanggil dari thread UI
    // oleh Receiver saat Windows mengirim WM_CLIPBOARDUPDATE. Isi yang ditandai pengelola sandi/aplikasi
    // sebagai "jangan dipantau" dilewati.
    internal static class ClipHistory
    {
        const int MaxEntries = 40, MaxChars = 20000;
        static readonly List<ClipEntry> entries = new List<ClipEntry>();   // terbaru di indeks 0
        static Timer retry;

        public static List<ClipEntry> Entries { get { return entries; } }

        public static void Clear() { entries.Clear(); }

        public static void OnUpdate() { Read(true); }

        static bool busy, pending;

        // Baca clipboard di thread STA latar: GetDataObject bisa menunggu sampai ~1 dtk bila clipboard terkunci,
        // dan di thread UI itu membekukan Dock/menu bar. Hasil dikirim balik ke thread UI lewat SynchronizationContext.
        static void Read(bool mayRetry)
        {
            if (busy) { pending = true; return; }
            busy = true;
            System.Threading.SynchronizationContext ctx = System.Threading.SynchronizationContext.Current;
            System.Threading.Thread th = new System.Threading.Thread(delegate()
            {
                string t = null; bool failed = false;
                try { t = ReadTextFiltered(); }
                catch { failed = true; }
                System.Threading.SendOrPostCallback done = delegate(object o)
                {
                    busy = false;
                    if (failed) { if (mayRetry) ScheduleRetry(); }
                    else if (t != null) AddEntry(t);
                    if (pending) { pending = false; Read(true); }
                };
                if (ctx != null) ctx.Post(done, null); else done(null);
            });
            th.SetApartmentState(System.Threading.ApartmentState.STA);
            th.IsBackground = true;
            th.Start();
        }

        // Thread latar. Mengembalikan teks yang boleh disimpan, atau null (bukan teks / ditandai privat / kosong).
        static string ReadTextFiltered()
        {
            IDataObject d = Clipboard.GetDataObject();
            if (d == null || !Clipboard.ContainsText()) return null;
            if (d.GetDataPresent("ExcludeClipboardContentFromMonitorProcessing")) return null;
            if (d.GetDataPresent("Clipboard Viewer Ignore")) return null;
            if (d.GetDataPresent("CanIncludeInClipboardHistory"))
            {
                MemoryStream ms = d.GetData("CanIncludeInClipboardHistory") as MemoryStream;
                if (ms != null && ms.Length >= 4)
                {
                    byte[] b = ms.ToArray();
                    if (BitConverter.ToInt32(b, 0) == 0) return null;
                }
            }
            string t = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(t)) return null;
            if (t.Length > MaxChars) t = t.Substring(0, MaxChars);
            return t;
        }

        // Thread UI: simpan ke daftar di memori.
        static void AddEntry(string t)
        {
            for (int i = 0; i < entries.Count; i++)
                if (entries[i].Text == t) { entries.RemoveAt(i); break; }
            ClipEntry e = new ClipEntry(); e.Text = t; e.Time = DateTime.Now;
            entries.Insert(0, e);
            if (entries.Count > MaxEntries) entries.RemoveRange(MaxEntries, entries.Count - MaxEntries);
        }

        // Clipboard bisa sedang dikunci aplikasi lain: coba sekali lagi 50 ms kemudian.
        static void ScheduleRetry()
        {
            if (retry == null)
            {
                retry = new Timer();
                retry.Interval = 50;
                retry.Tick += delegate { retry.Stop(); Read(false); };
            }
            retry.Stop(); retry.Start();
        }

        public static string Ago(DateTime t)
        {
            double s = (DateTime.Now - t).TotalSeconds;
            if (s < 60) return "baru saja";
            if (s < 3600) return (int)(s / 60) + " mnt lalu";
            if (s < 86400) return (int)(s / 3600) + " jam lalu";
            return (int)(s / 86400) + " hari lalu";
        }

        // Baris pertama yang berisi, dipotong untuk satu baris hasil pencarian.
        public static string OneLine(string text)
        {
            string line = "";
            foreach (string l in text.Split('\n'))
                if (l.Trim().Length > 0) { line = l.Trim().Replace('\t', ' '); break; }
            if (line.Length > 80) line = line.Substring(0, 80) + "…";
            else if (text.Trim().IndexOf('\n') >= 0) line += " …";
            return line;
        }

        // Salin ke clipboard; bila paste = true, kembalikan jendela sebelumnya ke depan lalu kirim Ctrl+V.
        public static void CopyAndPaste(string text, IntPtr target, bool paste)
        {
            try { Clipboard.SetText(text); } catch { return; }
            if (!paste) return;
            Timer t1 = new Timer();
            t1.Interval = 120;   // beri waktu pencarian hilang dan fokus kembali
            t1.Tick += delegate
            {
                t1.Stop(); t1.Dispose();
                if (target != IntPtr.Zero && Native.IsWindow(target)) WindowTracker.Activate(target);
                Timer t2 = new Timer();
                t2.Interval = 90;
                t2.Tick += delegate { t2.Stop(); t2.Dispose(); SendCtrlV(); };
                t2.Start();
            };
            t1.Start();
        }

        static void SendCtrlV()
        {
            ushort[] vk = { 0x11, 0x56, 0x56, 0x11 };
            Native.INPUT[] inp = new Native.INPUT[4];
            for (int i = 0; i < 4; i++) { inp[i].type = 1; inp[i].wVk = vk[i]; if (i >= 2) inp[i].dwFlags = 2; }
            Native.SendInput(4, inp, System.Runtime.InteropServices.Marshal.SizeOf(typeof(Native.INPUT)));
        }
    }
}
