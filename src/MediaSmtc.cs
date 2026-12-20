#if WINRT
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Windows.Forms;
using Windows.Foundation;
using Windows.Media.Control;
using Windows.Storage.Streams;

namespace Wiios
{
    // Kontrol media resmi Windows (GlobalSystemMediaTransportControlsSessionManager, Windows 10 1809+).
    // Ini sumber yang sama dengan panel media di Quick Settings Windows: semua pemutar yang mendaftar ke sana
    // terbaca, termasuk tab browser di latar. Semua berbasis event: tidak ada timer atau polling.
    //
    // Sengaja TANPA async/await: csc bawaan Windows (C# 5) hanya bisa memakai `await` pada operasi WinRT lewat
    // System.Runtime.WindowsRuntime.dll, yang menuntut Windows.winmd gabungan dari Windows SDK. PC tanpa SDK
    // lalu jatuh diam-diam ke mode cadangan (notch kosong). Callback Completed bawaan WinRT tidak butuh itu.
    // Callback datang dari thread lain, jadi hasilnya selalu diteruskan ke thread UI lewat BeginInvoke.
    internal static class Smtc
    {
        static GlobalSystemMediaTransportControlsSessionManager mgr;
        static GlobalSystemMediaTransportControlsSession session;
        static Control ui;
        static Timer propsDebounce, gone;
        static int generation;   // naik tiap sesi berganti: hasil milik sesi lama dibuang
        static TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, CurrentSessionChangedEventArgs> onCurrent;
        static TypedEventHandler<GlobalSystemMediaTransportControlsSessionManager, SessionsChangedEventArgs> onSessions;
        static TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> onProps;
        static TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> onPlayback;
        static TypedEventHandler<GlobalSystemMediaTransportControlsSession, TimelinePropertiesChangedEventArgs> onTimeline;
        static MediaState state;

        public static bool Active { get { return mgr != null; } }

        // Mulai di latar; bila Windows menolak (versi lama, kebijakan), `failed` dipanggil di thread UI.
        public static bool Start(Control owner, Action failed)
        {
            ui = owner;
            propsDebounce = new Timer();
            propsDebounce.Interval = 350;   // judul/artis/sampul sering datang bertahap: tunggu sampai tenang
            propsDebounce.Tick += delegate { propsDebounce.Stop(); ReadProps(); };
            gone = new Timer(); gone.Interval = 1000;
            gone.Tick += delegate { gone.Stop(); if (session == null) Media.Publish(null); };
            onCurrent = delegate { Post(Rebind); };
            onSessions = delegate { Post(delegate { WatchAll(); Rebind(); }); };
            onAnyPlayback = delegate { Post(Rebind); };
            onAnyProps = delegate (GlobalSystemMediaTransportControlsSession s, MediaPropertiesChangedEventArgs a) { Post(delegate { ReadTitle(s); }); };
            onProps = delegate { Post(delegate { if (propsDebounce != null) { propsDebounce.Stop(); propsDebounce.Start(); } }); };
            onPlayback = delegate { Post(ReadPlayback); };
            onTimeline = delegate { Post(ReadTimeline); };
            running = true;
            int gen = ++startGen;
            Then(GlobalSystemMediaTransportControlsSessionManager.RequestAsync(),
                delegate (GlobalSystemMediaTransportControlsSessionManager m)
                {
                    if (!running || gen != startGen) return;   // sudah dihentikan selagi menunggu
                    if (m == null) { if (failed != null) failed(); return; }
                    mgr = m;
                    mgr.CurrentSessionChanged += onCurrent;
                    mgr.SessionsChanged += onSessions;
                    WatchAll();
                    Rebind();
                },
                delegate { mgr = null; if (running && gen == startGen && failed != null) failed(); });
            return true;
        }

        static bool running;
        static int startGen;

        // Jalankan operasi WinRT; ok/fail dipanggil di thread UI.
        static void Then<T>(IAsyncOperation<T> op, Action<T> ok, Action fail)
        {
            op.Completed = delegate (IAsyncOperation<T> o, AsyncStatus st)
            {
                T r = default(T);
                bool good = false;
                if (st == AsyncStatus.Completed) { try { r = o.GetResults(); good = true; } catch { } }
                Post(delegate { if (good) ok(r); else if (fail != null) fail(); });
            };
        }

        public static void Stop()
        {
            running = false;
            generation++; state = null; propsKnown = false; pinned = null;
            try
            {
                Unbind();
                if (mgr != null) { mgr.CurrentSessionChanged -= onCurrent; mgr.SessionsChanged -= onSessions; }
            }
            catch { }
            mgr = null;
            WatchAll();
            if (propsDebounce != null) { propsDebounce.Dispose(); propsDebounce = null; }
            if (gone != null) { gone.Dispose(); gone = null; }
        }

        static void Post(Action a)
        {
            try
            {
                if (ui != null && !ui.IsDisposed && ui.IsHandleCreated)
                    ui.BeginInvoke(new MethodInvoker(delegate { try { a(); } catch (Exception e) { Program.Log(e); } }));
            }
            catch { }
        }

        // Seperti Post, tapi memberi tahu bila tidak terkirim (pemanggil membuang sumber dayanya sendiri).
        static bool PostOrFalse(Action a)
        {
            try
            {
                if (ui != null && !ui.IsDisposed && ui.IsHandleCreated)
                {
                    ui.BeginInvoke(new MethodInvoker(delegate { try { a(); } catch (Exception e) { Program.Log(e); } }));
                    return true;
                }
            }
            catch { }
            return false;
        }

        // Pilih sesi: yang dianggap "sekarang" oleh Windows; kalau tidak ada, sesi pertama yang sedang memutar.
        static void Rebind()
        {
            if (mgr == null) return;
            GlobalSystemMediaTransportControlsSession pick = null;
            try
            {
                if (pinned != null)
                {   // dikunci pengguna lewat menu "Sumber lagu": tetap di sesi itu selama masih ada
                    foreach (GlobalSystemMediaTransportControlsSession s in mgr.GetSessions())
                        if (s.SourceAppUserModelId == pinned && (pick == null || IsPlaying(s))) { pick = s; if (IsPlaying(s)) break; }
                    if (pick == null) pinned = null;   // sesinya sudah hilang: kembali otomatis
                }
                if (pick == null)
                {
                    pick = mgr.GetCurrentSession();
                    if (pick == null || !IsPlaying(pick))
                        foreach (GlobalSystemMediaTransportControlsSession s in mgr.GetSessions())
                            if (IsPlaying(s)) { pick = s; break; }
                }
            }
            catch { }
            if (pick != null && session != null && ReferenceEquals(pick, session))
            { ReadPlayback(); return; }
            // Aplikasi yang sama (objek sesi bisa dibuat ulang): pertahankan judul & sampul, cukup pasang ulang event.
            bool sameApp = pick != null && session != null && state != null && pick.SourceAppUserModelId == session.SourceAppUserModelId;
            Unbind();
            session = pick;
            if (!sameApp) generation++;   // aplikasi sama: sampul yang sedang dimuat tetap dipakai
            if (session == null) { state = null; if (gone != null) { gone.Stop(); gone.Start(); } return; }
            if (gone != null) gone.Stop();
            try
            {
                session.MediaPropertiesChanged += onProps;
                session.PlaybackInfoChanged += onPlayback;
                session.TimelinePropertiesChanged += onTimeline;
            }
            catch { }
            if (!sameApp)
            {
                propsKnown = false;
                state = new MediaState();
                state.SourceId = session.SourceAppUserModelId;
                state.App = Media.AppName(state.SourceId);
            }
            ReadPlayback();
            ReadTimeline();
            ReadProps();   // judul sama = sampul lama tetap dipakai
        }

        static bool IsPlaying(GlobalSystemMediaTransportControlsSession s)
        {
            try { return s.GetPlaybackInfo().PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing; }
            catch { return false; }
        }

        static void Unbind()
        {
            if (session == null) return;
            try
            {
                session.MediaPropertiesChanged -= onProps;
                session.PlaybackInfoChanged -= onPlayback;
                session.TimelinePropertiesChanged -= onTimeline;
            }
            catch { }
            session = null;
        }

        static void ReadPlayback()
        {
            if (session == null || state == null) return;
            try
            {
                GlobalSystemMediaTransportControlsSessionPlaybackInfo info = session.GetPlaybackInfo();
                bool was = state.Playing;
                TimeSpan pos = state.CurrentPosition;
                GlobalSystemMediaTransportControlsSessionPlaybackStatus st = info.PlaybackStatus;
                if (st != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Changing && st != GlobalSystemMediaTransportControlsSessionPlaybackStatus.Opened)
                    state.Playing = st == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                if (state.HasTimeline && was != state.Playing) { state.Position = pos; state.PositionAt = DateTime.UtcNow; }
                GlobalSystemMediaTransportControlsSessionPlaybackControls c = info.Controls;
                state.CanNext = c.IsNextEnabled; state.CanPrev = c.IsPreviousEnabled;
                state.CanPlayPause = c.IsPlayPauseToggleEnabled || c.IsPlayEnabled || c.IsPauseEnabled;
            }
            catch { }
            // Sesi lain mungkin mulai memutar sementara sesi ini berhenti: pilih ulang.
            if (!state.Playing && mgr != null && pinned == null)
            {
                try
                {
                    foreach (GlobalSystemMediaTransportControlsSession s in mgr.GetSessions())
                        if (!ReferenceEquals(s, session) && IsPlaying(s)) { Rebind(); return; }
                }
                catch { }
            }
            if (propsKnown) Media.Publish(state);
        }

        static void ReadTimeline()
        {
            if (session == null || state == null) return;
            try
            {
                GlobalSystemMediaTransportControlsSessionTimelineProperties t = session.GetTimelineProperties();
                TimeSpan dur = t.EndTime - t.StartTime;
                state.HasTimeline = dur > TimeSpan.FromSeconds(1);
                state.Duration = dur;
                state.Position = t.Position - t.StartTime;
                // LastUpdatedTime: kapan pemutar melaporkan Position. Dipakai untuk memperkirakan posisi saat ini.
                DateTime at = t.LastUpdatedTime.UtcDateTime;
                state.PositionAt = at.Year < 2000 || at > DateTime.UtcNow ? DateTime.UtcNow : at;
            }
            catch { state.HasTimeline = false; }
            if (propsKnown) Media.Publish(state);
        }

        static int propsSeq;
        static bool propsKnown;

        static void ReadProps()
        {
            GlobalSystemMediaTransportControlsSession s = session;
            int gen = generation, seq = ++propsSeq;
            if (s == null || state == null) return;
            IAsyncOperation<GlobalSystemMediaTransportControlsSessionMediaProperties> op;
            try { op = s.TryGetMediaPropertiesAsync(); }
            catch { propsKnown = true; Media.Publish(state); return; }
            Then(op, delegate (GlobalSystemMediaTransportControlsSessionMediaProperties p)
            {
                if (gen != generation || seq != propsSeq || state == null) return;
                if (p == null) { propsKnown = true; Media.Publish(state); return; }
                string title = p.Title ?? "", artist = p.Artist ?? "", album = p.AlbumTitle ?? "";
                if (artist.Length == 0) artist = p.AlbumArtist ?? "";
                if (title.Length == 0 && artist.Length > 0) { title = artist; artist = ""; }   // tanpa judul: notch tidak hilang
                bool same = title == state.Title && artist == state.Artist;
                if (same) state.Album = album;
                else
                {
                    MediaState next = Clone(state);
                    next.Title = title; next.Artist = artist; next.Album = album; next.Art = null;
                    state = next;
                }
                propsKnown = true;
                Media.Publish(state);
                // Sampul: dimuat setelah judul tampil. Browser sering mengirim sampul belakangan dengan judul yang sama.
                if (state.Art == null && p.Thumbnail != null && title.Length > 0)
                    LoadArt(p.Thumbnail, delegate (Bitmap b)
                    {
                        if (b == null) return;
                        if (gen != generation || state == null || state.Art != null || state.Title != title || state.Artist != artist) { b.Dispose(); return; }
                        MediaState n2 = Clone(state); n2.Art = b; state = n2; Media.Publish(state);
                    });
            },
            delegate { if (gen == generation && state != null) { propsKnown = true; Media.Publish(state); } });
        }

        static readonly List<GlobalSystemMediaTransportControlsSession> watched = new List<GlobalSystemMediaTransportControlsSession>();
        static TypedEventHandler<GlobalSystemMediaTransportControlsSession, PlaybackInfoChangedEventArgs> onAnyPlayback;
        static TypedEventHandler<GlobalSystemMediaTransportControlsSession, MediaPropertiesChangedEventArgs> onAnyProps;
        static readonly Dictionary<string, string> titles = new Dictionary<string, string>();   // AUMID -> judul (menu "Sumber lagu")
        static void WatchAll()
        {
            foreach (GlobalSystemMediaTransportControlsSession w in watched)
            { try { w.PlaybackInfoChanged -= onAnyPlayback; w.MediaPropertiesChanged -= onAnyProps; } catch { } }
            watched.Clear();
            if (mgr == null) { titles.Clear(); return; }
            HashSet<string> live = new HashSet<string>();
            try
            {
                foreach (GlobalSystemMediaTransportControlsSession w in mgr.GetSessions())
                {
                    w.PlaybackInfoChanged += onAnyPlayback; w.MediaPropertiesChanged += onAnyProps; watched.Add(w);
                    live.Add(w.SourceAppUserModelId ?? "");
                    ReadTitle(w);
                }
            }
            catch { }
            foreach (string k in new List<string>(titles.Keys)) if (!live.Contains(k)) titles.Remove(k);
        }

        // Hanya judul (tanpa sampul), untuk daftar sesi di menu notch.
        static void ReadTitle(GlobalSystemMediaTransportControlsSession s)
        {
            if (s == null || mgr == null) return;
            string id;
            IAsyncOperation<GlobalSystemMediaTransportControlsSessionMediaProperties> op;
            try { id = s.SourceAppUserModelId ?? ""; op = s.TryGetMediaPropertiesAsync(); } catch { return; }
            Then(op, delegate (GlobalSystemMediaTransportControlsSessionMediaProperties p) { if (p != null && mgr != null) titles[id] = p.Title ?? ""; }, null);
        }

        // ---------- pemilih sumber (menu klik kanan notch) ----------

        static string pinned;   // AUMID sesi yang dikunci pengguna; null = otomatis
        public static string Pinned { get { return pinned; } }

        // Satu entri per aplikasi: { AUMID, nama aplikasi, judul }.
        public static List<string[]> Sessions()
        {
            List<string[]> r = new List<string[]>();
            if (mgr == null) return r;
            HashSet<string> seen = new HashSet<string>();
            try
            {
                foreach (GlobalSystemMediaTransportControlsSession s in mgr.GetSessions())
                {
                    string id = s.SourceAppUserModelId ?? "";
                    if (id.Length == 0 || !seen.Add(id)) continue;
                    string t;
                    if (session != null && state != null && id == session.SourceAppUserModelId) t = state.Title;
                    else if (!titles.TryGetValue(id, out t)) t = "";
                    r.Add(new string[] { id, Media.AppName(id), t ?? "" });
                }
            }
            catch { }
            return r;
        }

        public static void Pin(string aumid) { pinned = string.IsNullOrEmpty(aumid) ? null : aumid; Rebind(); }
        public static void Unpin() { pinned = null; Rebind(); }

        static MediaState Clone(MediaState a)
        {
            MediaState b = new MediaState();
            b.Title = a.Title; b.Artist = a.Artist; b.Album = a.Album; b.App = a.App; b.SourceId = a.SourceId;
            b.Playing = a.Playing; b.PlayingKnown = a.PlayingKnown; b.HasTimeline = a.HasTimeline;
            b.Position = a.Position; b.Duration = a.Duration; b.PositionAt = a.PositionAt; b.Art = a.Art;
            b.CanNext = a.CanNext; b.CanPrev = a.CanPrev; b.CanPlayPause = a.CanPlayPause; b.Window = a.Window;
            return b;
        }

        // Sampul album dari pemutar, diperkecil ke maksimal 160 px (cukup untuk 56 DIP di 250%), lalu stream dilepas.
        static void LoadArt(IRandomAccessStreamReference thumb, Action<Bitmap> done)
        {
            IAsyncOperation<IRandomAccessStreamWithContentType> open;
            try { open = thumb.OpenReadAsync(); } catch { return; }
            Then(open, delegate (IRandomAccessStreamWithContentType ws)
            {
                if (ws == null) return;
                ulong size = 0;
                try { size = ws.Size; } catch { }
                if (size == 0 || size > 8 * 1024 * 1024) { ws.Dispose(); return; }
                DataReader rd = new DataReader(ws);
                IAsyncOperation<uint> load;
                try { load = rd.LoadAsync((uint)size); } catch { rd.Dispose(); return; }
                Then(load, delegate (uint n)
                {
                    byte[] buf = new byte[n];
                    try { rd.ReadBytes(buf); } catch { buf = null; }
                    rd.Dispose();   // menutup stream juga
                    if (buf == null) return;
                    // Decode + perkecil bicubic di thread pool (bukan thread UI: intip tidak patah); hasil kembali ke UI.
                    System.Threading.ThreadPool.QueueUserWorkItem(delegate
                    {
                        Bitmap b = Decode(buf);
                        if (b == null) return;
                        if (!PostOrFalse(delegate { done(b); })) b.Dispose();
                    });
                },
                delegate { rd.Dispose(); });
            }, null);
        }

        static Bitmap Decode(byte[] data)
        {
            try
            {
                using (MemoryStream ms = new MemoryStream(data))
                using (Image src = Image.FromStream(ms))
                {
                    int max = 160;
                    float k = Math.Min(1f, Math.Min((float)max / src.Width, (float)max / src.Height));
                    int w = Math.Max(1, (int)(src.Width * k)), h = Math.Max(1, (int)(src.Height * k));
                    Bitmap b = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppPArgb);
                    using (Graphics g = Graphics.FromImage(b))
                    {
                        g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        g.DrawImage(src, 0, 0, w, h);
                    }
                    return b;
                }
            }
            catch { return null; }
        }

        // ---------- kontrol: dikirim ke sesi yang ditampilkan (bukan sekadar "sesi aktif" Windows) ----------

        // false = tidak ada sesi: pemanggil boleh memakai tombol media keyboard sebagai cadangan.
        public static bool PlayPause() { GlobalSystemMediaTransportControlsSession s = session; if (s == null) return false; Fire(s.TryTogglePlayPauseAsync()); return true; }
        public static bool Next() { GlobalSystemMediaTransportControlsSession s = session; if (s == null) return false; Fire(s.TrySkipNextAsync()); return true; }
        public static bool Previous() { GlobalSystemMediaTransportControlsSession s = session; if (s == null) return false; Fire(s.TrySkipPreviousAsync()); return true; }

        // Lompat ke posisi lagu (klik progress bar notch). false = sesi tidak ada / tidak mendukung.
        public static bool Seek(TimeSpan pos)
        {
            GlobalSystemMediaTransportControlsSession s = session;
            if (s == null) return false;
            if (!s.GetPlaybackInfo().Controls.IsPlaybackPositionEnabled) return false;
            TimeSpan start = s.GetTimelineProperties().StartTime;
            Fire(s.TryChangePlaybackPositionAsync((pos + start).Ticks));
            return true;
        }

        static void Fire(IAsyncOperation<bool> op) { Then(op, delegate (bool ok) { }, null); }
    }
}
#endif
