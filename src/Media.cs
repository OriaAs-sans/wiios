using System;
using System.Collections.Generic;
using System.Drawing;
using System.Text;
using System.Windows.Forms;

namespace Wiios
{
    // Keadaan lagu yang sedang diputar, dari sumber mana pun.
    internal sealed class MediaState
    {
        public string Title = "", Artist = "", Album = "", App = "";
        public string SourceId;              // AUMID / nama exe pemutar (untuk ikon dan "buka pemutar")
        public bool Playing;
        public bool PlayingKnown = true;     // false: sumber tidak tahu putar/jeda (mode cadangan, browser)
        public bool HasTimeline;
        public TimeSpan Position, Duration;
        public DateTime PositionAt;          // waktu Position dibaca (untuk memperkirakan posisi saat ini)
        public Bitmap Art;                   // sampul album (boleh null), dimiliki MediaState
        public bool CanPrev = true, CanNext = true, CanPlayPause = true;
        public IntPtr Window;                // mode cadangan: jendela pemutar

        public string TrackKey { get { return SourceId + "|" + Title + "|" + Artist; } }

        public TimeSpan CurrentPosition
        {
            get
            {
                if (!HasTimeline) return TimeSpan.Zero;
                TimeSpan p = Position;
                if (Playing) p += DateTime.UtcNow - PositionAt;
                if (p < TimeSpan.Zero) p = TimeSpan.Zero;
                if (Duration > TimeSpan.Zero && p > Duration) p = Duration;
                return p;
            }
        }
    }

    // Sumber data lagu untuk notch.
    // Utama: kontrol media resmi Windows (SMTC, Windows 10 1809+) — membaca semua pemutar yang tampil di panel media
    // Windows (Spotify, Chrome/Edge/Firefox termasuk tab latar, Apple Music, VLC baru, dll.), lengkap dengan
    // putar/jeda, posisi, dan sampul album. Berbasis event: nol CPU saat tidak ada yang berubah.
    // Cadangan (bila build tanpa WinRT atau Windows menolak): membaca judul jendela pemutar.
    internal static class Media
    {
        public static MediaState Current;
        public static event Action Changed;          // selalu di thread UI
        public static event Action TrackChanged;     // lagu berganti (untuk "peek")
        public static string Mode = "mati";          // "Windows" atau "judul jendela" (ditampilkan di Pengaturan)
        static Control ui;
        static bool fallback;
        static Timer fallbackScan, spotifyPoll;
        static string lastTrack = "";

        public static void Start(Control owner)
        {
            ui = owner;
#if WINRT
            try { smtc = true; Mode = "Windows"; if (StartSmtc(owner) && smtc) return; }
            catch (Exception) { }   // Windows lama tanpa SMTC: pakai cadangan
            smtc = false;
#endif
            UseFallback();
        }

        public static void Stop()
        {
#if WINRT
            if (smtc) { smtc = false; try { StopSmtc(); } catch (Exception) { } }
#endif
            if (fallbackScan != null) { fallbackScan.Dispose(); fallbackScan = null; }
            if (spotifyPoll != null) { spotifyPoll.Dispose(); spotifyPoll = null; }
            fallback = false;
            Mode = "";
            Publish(null);
        }

        // Dipanggil sumber data (di thread UI) setiap ada perubahan.
        static MediaState raw;   // data apa adanya dari sumber; Current = raw, kecuali dianggap basi (lihat IsStale)

        internal static void Publish(MediaState s)
        {
            MediaState old = raw;
            raw = s;
            if (old != null && old != s && old.Art != null && (s == null || s.Art != old.Art)) old.Art.Dispose();
            Apply();
        }

        static void Apply()
        {
            MediaState s = raw;
            if (s != null && IsStale(s)) s = null;
            if (s == Current && s == null) return;   // tetap kosong: jangan bangunkan notch
            Current = s;
            string key = s == null ? "" : s.TrackKey;
            bool trackChanged = key != lastTrack && s != null && s.Title.Length > 0;
            lastTrack = key;
            Action c = Changed; if (c != null) c();
            if (trackChanged) { Action t = TrackChanged; if (t != null) t(); }
        }

        // Chrome/Edge/Firefox hanya memberi Windows SATU sesi media untuk semua tab. Saat pengguna pindah ke video lain
        // tapi sesi lama masih dijeda, notch akan menampilkan judul video yang salah. Bila sesi browser DIJEDA dan tab
        // yang sedang dilihat jelas video YouTube lain (judul jendela), data itu dianggap basi dan tidak ditampilkan.
        static bool IsStale(MediaState s)
        {
            if (s.Playing || !s.PlayingKnown || s.Title.Length == 0) return false;
            string app = AppName(s.SourceId);
            if (app != "Chrome" && app != "Edge" && app != "Firefox" && app != "Brave" && app != "Opera") return false;
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                if (fg == IntPtr.Zero) return false;
                MediaState tab = TitleScan.FromTab(WindowTracker.Title(fg), fg);
                if (tab == null || tab.Title.Length == 0) return false;
                string a = Norm(s.Title), b = Norm(tab.Title);
                if (a.Length == 0 || b.Length == 0) return false;
                return a.IndexOf(b, StringComparison.Ordinal) < 0 && b.IndexOf(a, StringComparison.Ordinal) < 0;
            }
            catch (Exception) { return false; }
        }

        static string Norm(string t)
        {
            StringBuilder sb = new StringBuilder(t.Length);
            foreach (char ch in t) if (char.IsLetterOrDigit(ch)) sb.Append(char.ToLowerInvariant(ch));
            return sb.ToString();
        }

        // Tab/jendela aktif berganti: nilai ulang apakah data sesi yang dijeda masih sesuai (murah: hanya bila relevan).
        public static void Recheck()
        {
            MediaState s = raw;
            if (s == null || s.Playing || !s.PlayingKnown) return;
            bool stale = IsStale(s);
            if (stale != (Current == null)) Apply();
        }

        // ---------- kontrol ----------

#if WINRT
        // Semua akses ke tipe WinRT lewat method terpisah: bila tipenya tidak ada di Windows ini,
        // galatnya muncul di sini (bisa ditangkap), bukan saat method pemanggil dikompilasi JIT.
        static bool smtc;

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool StartSmtc(Control owner) { return Smtc.Start(owner, delegate { smtc = false; UseFallback(); }); }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void StopSmtc() { Smtc.Stop(); }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool SmtcCmdCore(int which)
        {
            if (!Smtc.Active) return false;
            return which == 0 ? Smtc.PlayPause() : which == 1 ? Smtc.Next() : Smtc.Previous();
        }

        static bool SmtcCmd(int which)
        {
            try { return SmtcCmdCore(which); } catch (Exception) { return false; }
        }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static List<string[]> SmtcSessions() { return Smtc.Sessions(); }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static string SmtcPinned() { return Smtc.Pinned; }

        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static void SmtcPin(string aumid) { if (aumid == null) Smtc.Unpin(); else Smtc.Pin(aumid); }
#endif

        // Sesi media yang terbaca (hanya mode Windows): { AUMID, nama aplikasi, judul }.
        public static List<string[]> Sessions()
        {
#if WINRT
            if (smtc) { try { return SmtcSessions(); } catch (Exception) { } }
#endif
            return new List<string[]>();
        }

        // AUMID sumber yang dikunci pengguna di notch; null = otomatis.
        public static string PinnedSource
        {
            get
            {
#if WINRT
                if (smtc) { try { return SmtcPinned(); } catch (Exception) { } }
#endif
                return null;
            }
        }

        public static void PinSource(string aumid)
        {
#if WINRT
            if (smtc) { try { SmtcPin(aumid); } catch (Exception) { } }
#endif
        }

        public static void UnpinSource() { PinSource(null); }

        // Lompat ke posisi lagu; hanya mode Windows (SMTC) dan bila pemutar mengizinkan.
        public static bool Seek(TimeSpan pos)
        {
#if WINRT
            if (smtc) { try { return SmtcSeek(pos); } catch (Exception) { } }
#endif
            return false;
        }

#if WINRT
        [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
        static bool SmtcSeek(TimeSpan pos) { return Smtc.Active && Smtc.Seek(pos); }
#endif

        public static void PlayPause()
        {
#if WINRT
            if (smtc && SmtcCmd(0)) return;
#endif
            KeyInput.Tap(0xB3);
            // Hanya mode cadangan (Spotify lewat judul jendela): tampilkan perkiraan sampai pindai berikutnya.
            // Di mode Windows keadaan asli datang sendiri lewat event; menebak di sini bisa membalik status yang benar.
            if (fallback && Current != null && Current.PlayingKnown) { Current.Playing = !Current.Playing; Publish(Current); }
            Poke();
        }

        public static void Next()
        {
#if WINRT
            if (smtc && SmtcCmd(1)) return;
#endif
            KeyInput.Tap(0xB0); Poke();
        }

        public static void Previous()
        {
#if WINRT
            if (smtc && SmtcCmd(2)) return;
#endif
            KeyInput.Tap(0xB1); Poke();
        }

        // Bawa jendela pemutar ke depan.
        public static void OpenPlayer()
        {
            MediaState s = Current;
            if (s == null) return;
            if (s.Window != IntPtr.Zero && Native.IsWindow(s.Window)) { WindowTracker.Activate(s.Window); return; }
            string id = s.SourceId ?? "";
            string exeName = id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? id : null;
            if (exeName == null)
            {   // AUMID browser/Spotify tidak berakhiran .exe: cocokkan lewat nama aplikasinya
                string an = AppName(id);
                if (an == "Chrome") exeName = "chrome.exe";
                else if (an == "Edge") exeName = "msedge.exe";
                else if (an == "Firefox") exeName = "firefox.exe";
                else if (an == "Spotify") exeName = "Spotify.exe";
                else if (an == "Brave") exeName = "brave.exe";
                else if (an == "Opera") exeName = "opera.exe";
            }
            foreach (WinGroup g in WindowTracker.Groups())
            {
                bool match = (g.Aumid != null && string.Equals(g.Aumid, id, StringComparison.OrdinalIgnoreCase))
                    || (exeName != null && g.Exe != null && g.Exe.EndsWith("\\" + exeName, StringComparison.OrdinalIgnoreCase));
                if (match && g.Windows.Count > 0) { WindowTracker.Activate(g.Windows[0]); return; }
            }
            if (!string.IsNullOrEmpty(id) && !id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && id.IndexOf('!') > 0)
                Shell.Launch("aumid:" + id);   // app Store yang tertutup ke tray: buka lagi
            else if (AppName(id) == "Spotify")
                Shell.Launch("spotify:");      // Spotify desktop yang tersembunyi di tray
        }

        // Nama tampilan pemutar dari AUMID / nama exe SMTC.
        public static string AppName(string id)
        {
            if (string.IsNullOrEmpty(id)) return "";
            string l = id.ToLowerInvariant();
            if (l.Contains("spotify")) return "Spotify";
            if (l.Contains("chrome")) return "Chrome";
            if (l.Contains("msedge") || l.Contains("microsoftedge")) return "Edge";
            if (l.Contains("firefox") || l.Contains("308046b0af4a39cb")) return "Firefox";
            if (l.Contains("opera")) return "Opera";
            if (l.Contains("brave")) return "Brave";
            if (l.Contains("zunemusic") || l.Contains("mediaplayer")) return "Media Player";
            if (l.Contains("applemusic")) return "Apple Music";
            if (l.Contains("vlc")) return "VLC";
            if (l.Contains("youtube")) return "YouTube Music";
            string n = id;
            int bang = n.IndexOf('!'); if (bang > 0) n = n.Substring(bang + 1);
            if (n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) n = n.Substring(0, n.Length - 4);
            int us = n.IndexOf('_'); if (us > 0) n = n.Substring(0, us);
            int dot = n.LastIndexOf('.'); if (dot >= 0 && dot < n.Length - 1) n = n.Substring(dot + 1);
            return n.Length > 0 ? char.ToUpper(n[0]) + n.Substring(1) : id;
        }

        // ---------- mode cadangan: judul jendela ----------

        static bool SameAs(MediaState a, MediaState b)
        {
            if (a == null || b == null) return a == b;
            return a.TrackKey == b.TrackKey && a.Playing == b.Playing && a.PlayingKnown == b.PlayingKnown && a.Window == b.Window;
        }

        static void UseFallback()
        {
            if (fallback) return;
            fallback = true;
            Mode = "judul jendela";
            fallbackScan = new Timer(); fallbackScan.Interval = 400;
            fallbackScan.Tick += delegate
            {
                fallbackScan.Stop();
                MediaState n = TitleScan.Scan();
                if (!SameAs(n, Current)) Publish(n);   // tidak berubah: jangan bangunkan notch
                UpdateSpotifyPoll();
            };
            spotifyPoll = new Timer(); spotifyPoll.Interval = 4000;   // hanya hidup selama Spotify terbuka
            spotifyPoll.Tick += delegate { if (TitleScan.SpotifyTitleChanged()) Poke(); };
            Poke();
        }

        static void UpdateSpotifyPoll()
        {
            if (spotifyPoll == null) return;
            if (TitleScan.SpotifyHwnd != IntPtr.Zero) { if (!spotifyPoll.Enabled) spotifyPoll.Start(); }
            else spotifyPoll.Stop();
        }

        // Judul jendela berubah / jendela dibuat: pindai ulang (dibatasi, bukan tiap kejadian).
        public static void Poke()
        {
            if (fallback && fallbackScan != null && !fallbackScan.Enabled) fallbackScan.Start();
        }

        public static void OnTitleChanged(IntPtr h) { if (fallback) { if (TitleScan.MayBeMedia(h)) Poke(); } else Recheck(); }
    }

    // Membaca lagu dari judul jendela: Spotify desktop ("Artis - Lagu"), tab YouTube / YouTube Music / SoundCloud /
    // Spotify Web yang sedang aktif di browser. Tidak bisa melihat tab latar dan tidak tahu putar/jeda selain Spotify.
    internal static class TitleScan
    {
        public static IntPtr SpotifyHwnd;
        static string spotifyTitle, lastSpotifyTitle, lastSpotifyArtist;
        static readonly Dictionary<int, bool> spotifyPid = new Dictionary<int, bool>();
        static readonly StringBuilder cls = new StringBuilder(64);

        static string ClassOf(IntPtr h)
        {
            cls.Length = 0;
            Native.GetClassName(h, cls, cls.Capacity);
            return cls.ToString();
        }

        public static bool MayBeMedia(IntPtr h)
        {
            string c = ClassOf(h);
            return c.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal) || c == "MozillaWindowClass" || h == SpotifyHwnd;
        }

        public static bool SpotifyTitleChanged()
        {
            if (SpotifyHwnd == IntPtr.Zero || !Native.IsWindow(SpotifyHwnd)) return true;
            string t = WindowTracker.Title(SpotifyHwnd);
            if (t == spotifyTitle) return false;
            spotifyTitle = t;
            return true;
        }

        static bool IsSpotify(IntPtr h)
        {
            int pid;
            Native.GetWindowThreadProcessId(h, out pid);
            bool b;
            if (spotifyPid.TryGetValue(pid, out b)) return b;
            string exe = null;
            IntPtr hp = Native.OpenProcess(0x1000, false, pid);
            if (hp != IntPtr.Zero)
            {
                try
                {
                    StringBuilder sb = new StringBuilder(1024);
                    int size = sb.Capacity;
                    if (Native.QueryFullProcessImageName(hp, 0, sb, ref size)) exe = sb.ToString();
                }
                finally { Native.CloseHandle(hp); }
            }
            b = exe != null && exe.EndsWith("\\Spotify.exe", StringComparison.OrdinalIgnoreCase);
            if (spotifyPid.Count > 256) spotifyPid.Clear();
            spotifyPid[pid] = b;
            return b;
        }

        public static MediaState Scan()
        {
            MediaState spotify = null, web = null;
            IntPtr spotifyMain = IntPtr.Zero;
            Native.EnumWindows(delegate (IntPtr h, IntPtr l)
            {
                int len = Native.GetWindowTextLength(h);
                if (len <= 0 || len > 400) return true;
                string c = ClassOf(h);
                bool chromeLike = c.StartsWith("Chrome_WidgetWin_", StringComparison.Ordinal);
                if (!chromeLike && c != "MozillaWindowClass") return true;
                string t = WindowTracker.Title(h);
                if (chromeLike && spotifyMain == IntPtr.Zero && IsSpotify(h))
                {
                    // Spotify: jendela utama tetap ada walau ke tray. Judul "Artis - Lagu", atau "Spotify ..." saat jeda.
                    if (t.IndexOf(" - ", StringComparison.Ordinal) > 0 || t.StartsWith("Spotify", StringComparison.OrdinalIgnoreCase))
                    {
                        spotifyMain = h;
                        spotify = new MediaState();
                        spotify.App = "Spotify"; spotify.SourceId = "Spotify.exe"; spotify.Window = h;
                        if (t.StartsWith("Spotify", StringComparison.OrdinalIgnoreCase))
                        {
                            if (lastSpotifyTitle == null) spotify = null;
                            else { spotify.Title = lastSpotifyTitle; spotify.Artist = lastSpotifyArtist; spotify.Playing = false; }
                        }
                        else
                        {
                            int dash = t.IndexOf(" - ", StringComparison.Ordinal);
                            spotify.Artist = t.Substring(0, dash); spotify.Title = t.Substring(dash + 3); spotify.Playing = true;
                            lastSpotifyTitle = spotify.Title; lastSpotifyArtist = spotify.Artist;
                        }
                    }
                    return true;
                }
                if (web != null || !Native.IsWindowVisible(h)) return true;
                web = FromTab(t, h);
                return true;
            }, IntPtr.Zero);
            SpotifyHwnd = spotifyMain;
            if (spotifyMain == IntPtr.Zero) { lastSpotifyTitle = null; lastSpotifyArtist = null; }
            if (spotify != null && spotify.Playing) return spotify;
            if (web != null) return web;
            return spotify;
        }

        static readonly string[][] sites =
        {
            new[] { " - YouTube Music", "YouTube Music" },
            new[] { " - YouTube", "YouTube" },
            new[] { " | Free Listening on SoundCloud", "SoundCloud" }
        };

        internal static MediaState FromTab(string t, IntPtr h)
        {
            foreach (string[] s in sites)
            {
                int i = t.IndexOf(s[0], StringComparison.Ordinal);
                if (i <= 0) continue;
                string title = t.Substring(0, i).Trim();
                if (title.StartsWith("(") && title.IndexOf(") ", StringComparison.Ordinal) > 0 && title.IndexOf(") ", StringComparison.Ordinal) < 6)
                    title = title.Substring(title.IndexOf(") ", StringComparison.Ordinal) + 2);
                if (title.Length == 0) return null;
                MediaState m = new MediaState();
                m.App = s[1]; m.Window = h; m.Playing = true; m.PlayingKnown = false; m.Title = title;
                string sep = s[1] == "Spotify Web" ? " • " : " - ";
                int d = title.IndexOf(sep, StringComparison.Ordinal);
                if ((s[1] == "YouTube Music" || s[1] == "Spotify Web") && d > 0) { m.Title = title.Substring(0, d); m.Artist = title.Substring(d + sep.Length); }
                return m;
            }
            return null;
        }
    }
}
