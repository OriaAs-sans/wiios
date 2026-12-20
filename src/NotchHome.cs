using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;
using Microsoft.Win32;

namespace Wiios
{
    // Panel lengkap notch (Pengaturan > Notch > "Panel lengkap", Settings.NotchHome).
    // Notch lebar berisi baris tab: Musik · Kalender · Catatan · Pintasan (+ Rak bila ada file).
    //   Musik    : tampilan lagu yang sudah ada (DrawExpandedMedia), sampul = buka pemutar.
    //   Kalender : kisi bulan (Senin dulu), hari ini disorot, ‹ › ganti bulan, judul = kembali ke hari ini.
    //   Catatan  : catatan cepat (NotchNote.cs).
    //   Pintasan : tombol bulat (tangkap layar, kunci, jaga layar, bisu, mik, timer fokus, stopwatch, clipboard, desktop, pengaturan).
    // Tab terakhir diingat selama wiios berjalan. Ganti tab = isi memudar silang 160 ms (berbasis waktu, lewat fxTick
    // yang sudah ada, berhenti sendiri). Tidak ada timer baru saat diam; stopwatch hanya memakai secondTick (1 Hz)
    // selama berjalan dan notch tampil.
    internal sealed partial class Notch
    {
        const int TabMusic = 0, TabCal = 1, TabNote = 2, TabShort = 3, TabShelf = 4;
        static readonly string[] TabNames = { "Musik", "Kalender", "Catatan", "Pintasan", "Rak" };
        const float TabRowH = 34;

        int userTab = TabMusic;        // pilihan terakhir pengguna (diingat)
        string userSub;                // halaman dalam Pintasan: null, "focus", "sw"
        int shownTab = TabMusic;       // tab yang sedang tampil
        string shownSub;
        int prevTab = -1; string prevSub;
        readonly Stopwatch tabFade = new Stopwatch();
        bool tabFading;
        DateTime calMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);

        // stopwatch (Pintasan > Stopwatch)
        readonly Stopwatch sw = new Stopwatch();
        bool SwActive { get { return sw.IsRunning || sw.ElapsedTicks > 0; } }

        // status suara (dibaca saat tab Pintasan dibuka / setelah ditekan, bukan tiap gambar)
        bool spkAvail, spkMuted, micAvail, micMuted;

        bool HomeOn { get { return view == View.Expanded && MainKind() == 4; } }

        // Lagu terlihat (progres per detik & visualizer perlu jalan)?
        bool HomeShowsMedia() { return !HomeOn || ShownTab() == TabMusic; }

        // ---------- tab ----------

        bool TabValid(int t)
        {
            if (t == TabMusic) return media != null && media.Title.Length > 0;
            if (t == TabShelf) return Settings.NotchShelf && (Shelf.Count > 0 || dropHover);
            return t >= TabCal && t <= TabShort;
        }

        // Cadangan saat tab pilihan tidak tersedia (mis. tidak ada lagu): timer/stopwatch yang berjalan, lalu Kalender.
        void Fallback(out int tab, out string sub)
        {
            if (FocusRunning) { tab = TabShort; sub = "focus"; }
            else if (SwActive) { tab = TabShort; sub = "sw"; }
            else { tab = TabCal; sub = null; }
        }

        int ShownTab()
        {
            if (!TabValid(shownTab))
            {
                if (TabValid(userTab)) { shownTab = userTab; shownSub = userSub; }
                else Fallback(out shownTab, out shownSub);
            }
            return shownTab;
        }

        void HomeOnExpand()
        {
            if (!Settings.NotchHome) return;
            calMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            tabFading = false; prevTab = -1;
            if (dropHover && Settings.NotchShelf) { shownTab = TabShelf; shownSub = null; }
            else if (TabValid(userTab)) { shownTab = userTab; shownSub = userTab == TabShort ? userSub : null; }
            else Fallback(out shownTab, out shownSub);
            if (shownTab == TabShort) RefreshAudio();
        }

        void HomeDragEnter()
        {
            if (view != View.Expanded || MainKind() != 4 || shownTab == TabShelf) return;
            SwitchTab(TabShelf, null, false);
        }

        void SwitchTab(int tab, string sub, bool remember)
        {
            if (remember) { userTab = tab; userSub = sub; }
            if (tab == shownTab && sub == shownSub) return;
            EndNoteEdit();
            prevTab = shownTab; prevSub = shownSub;
            shownTab = tab; shownSub = sub;
            tabFade.Restart(); tabFading = true;
            StartFx();
            if (tab == TabShort && sub == null) RefreshAudio();
            UpdateSecondTick();
            if (BarsWanted() && !barsTick.Enabled) barsTick.Start();
            Retarget();
        }

        bool HomeFxBusy()
        {
            if (!tabFading) return false;
            if (tabFade.ElapsedMilliseconds < 200) return true;
            tabFading = false;
            return false;
        }

        // Tinggi panel (DIP) per tab, termasuk baris tab (40) dan jarak bawah (14). Isi tab: NotchViews.cs.
        float HomeH()
        {
            switch (ShownTab())
            {
                case TabMusic: return 44 + MusicBottom() + 14;
                case TabCal: return 44 + CalBodyH() + 14;
                case TabNote: return 44 + NoteContentH + 14;
                case TabShelf: return 44 + ShelfBlockH() + 12;
                default: return 44 + (shownSub != null ? 76 : 2 * 70) + 14;
            }
        }

        void HomeSettingsChanged()
        {
            if (Settings.NotchHome) return;
            EndNoteEdit();
            if (SwActive) { sw.Reset(); UpdateSecondTick(); }
        }

        void HomeDispose()
        {
            EndNoteEdit();
            NoteStore.Saved -= OnNoteSaved;
            NoteStore.Flush();
        }

        // ---------- Kalender ----------

        static CultureInfo idCulture;
        static bool idTried;
        static readonly string[] MonthsId = { "Januari", "Februari", "Maret", "April", "Mei", "Juni", "Juli", "Agustus", "September", "Oktober", "November", "Desember" };
        static readonly string[] DaysId = { "Minggu", "Senin", "Selasa", "Rabu", "Kamis", "Jumat", "Sabtu" };
        static readonly string[] DaysShortId = { "Min", "Sen", "Sel", "Rab", "Kam", "Jum", "Sab" };

        static DateTimeFormatInfo IdFormat()
        {
            if (!idTried) { idTried = true; try { idCulture = new CultureInfo("id-ID"); } catch { idCulture = null; } }
            return idCulture != null ? idCulture.DateTimeFormat : null;
        }

        static string MonthName(int m)
        {
            DateTimeFormatInfo f = IdFormat();
            string s = null;
            try { if (f != null) s = f.GetMonthName(m); } catch { }
            return string.IsNullOrEmpty(s) ? MonthsId[m - 1] : Cap(s);
        }

        static string DayName(DayOfWeek d, bool shortName)
        {
            DateTimeFormatInfo f = IdFormat();
            string s = null;
            try { if (f != null) s = shortName ? f.AbbreviatedDayNames[(int)d] : f.DayNames[(int)d]; } catch { }
            if (string.IsNullOrEmpty(s)) s = shortName ? DaysShortId[(int)d] : DaysId[(int)d];
            return Cap(s);
        }

        static string Cap(string s) { return s.Length > 0 ? char.ToUpper(s[0]) + s.Substring(1) : s; }

        // Minggu ISO 8601 (Senin awal minggu, minggu pertama berisi Kamis pertama).
        static int IsoWeek(DateTime d)
        {
            Calendar cal = CultureInfo.InvariantCulture.Calendar;
            DayOfWeek dw = cal.GetDayOfWeek(d);
            if (dw >= DayOfWeek.Monday && dw <= DayOfWeek.Wednesday) d = d.AddDays(3);
            return cal.GetWeekOfYear(d, CalendarWeekRule.FirstFourDayWeek, DayOfWeek.Monday);
        }

        int CalLead() { return ((int)calMonth.DayOfWeek + 6) % 7; }   // Senin = 0
        int CalRows() { return (CalLead() + DateTime.DaysInMonth(calMonth.Year, calMonth.Month) + 6) / 7; }

        void CalShift(int months)
        {
            try { calMonth = calMonth.AddMonths(months); } catch { return; }
            calDir = months > 0 ? 1 : -1; calShiftTs = Stopwatch.GetTimestamp(); HoldFrames(0.22f);   // kisi bergeser masuk
            Retarget();   // jumlah baris bisa berubah (5 / 6 minggu)
        }

        // Kalender Windows bila terpasang (protokol outlookcal: terdaftar). Kalau tidak, tidak berbuat apa-apa.
        static void OpenCalendarApp()
        {
            try
            {
                using (RegistryKey k = Registry.ClassesRoot.OpenSubKey("outlookcal"))
                    if (k == null) return;
                ProcessStartInfo psi = new ProcessStartInfo("outlookcal:");
                psi.UseShellExecute = true;
                using (Process.Start(psi)) { }
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // ---------- Pintasan ----------

        sealed class ScItem { public string Id, Glyph, Label; public bool On, Slash, Enabled = true; }

        List<ScItem> Shortcuts()
        {
            List<ScItem> l = new List<ScItem>();
            l.Add(Sc("sc:shot", "\uE722", "Tangkap layar", false));
            l.Add(Sc("sc:lock", "\uE72E", "Kunci layar", false));
            ScItem aw = Sc("sc:awake", "\uE706", Awake.Active ? (Awake.Mode >= 0 && Awake.Minutes[Awake.Mode] == 0 ? "Terus nyala" : "Sampai " + AwakeUntil()) : "Jaga layar", Awake.Active);
            l.Add(aw);
            ScItem vol = Sc("sc:mute", spkMuted ? "\uE74F" : "\uE767", spkMuted ? "Suara bisu" : "Bisukan suara", spkMuted);
            vol.Enabled = spkAvail; l.Add(vol);
            ScItem mic = Sc("sc:mic", "\uE720", micMuted ? "Mik dibisukan" : "Bisukan mik", micMuted);
            mic.Slash = micMuted; mic.Enabled = micAvail; l.Add(mic);
            l.Add(Sc("sc:focus", "\uE823", FocusRunning ? FocusText() : "Timer fokus", FocusRunning));
            l.Add(Sc("sc:sw", "\uE916", SwActive ? SwText() : "Stopwatch", sw.IsRunning));
            l.Add(Sc("sc:clip", "\uE77F", "Clipboard", false));
            l.Add(Sc("sc:desk", "\uE7F4", "Desktop", false));
            l.Add(Sc("sc:set", "\uE713", "Pengaturan", false));
            return l;
        }

        static ScItem Sc(string id, string glyph, string label, bool on)
        {
            ScItem s = new ScItem(); s.Id = id; s.Glyph = glyph; s.Label = label; s.On = on; return s;
        }

        static string AwakeUntil()
        {
            // Awake.Status = "Aktif sampai HH.mm"
            string st = Awake.Status;
            int i = st.LastIndexOf(' ');
            return i >= 0 ? st.Substring(i + 1) : st;
        }

        static readonly Color Blue = Color.FromArgb(255, 10, 132, 255);

        string SwText()
        {
            TimeSpan t = sw.Elapsed;
            if (t.TotalHours >= 1) return ((int)t.TotalHours) + ":" + t.Minutes.ToString("00") + ":" + t.Seconds.ToString("00");
            return ((int)t.TotalMinutes).ToString("00") + ":" + t.Seconds.ToString("00");
        }

        void SwToggle()
        {
            if (sw.IsRunning) sw.Stop(); else sw.Start();
            UpdateSecondTick();
            if (view == View.Expanded) Retarget(); else Settle();
        }

        void SwReset()
        {
            sw.Reset();
            UpdateSecondTick();
            if (view == View.Expanded) Retarget(); else Settle();
        }

        void RefreshAudio()
        {
            try { using (Audio a = new Audio()) { spkAvail = a.Available; spkMuted = spkAvail && a.Muted; } }
            catch (Exception ex) { spkAvail = false; Program.Log(ex); }
            try { using (Audio m = new Audio(1)) { micAvail = m.Available; micMuted = micAvail && m.Muted; } }
            catch (Exception ex) { micAvail = false; Program.Log(ex); }
        }

        void ToggleMute(int flow)
        {
            try
            {
                using (Audio a = new Audio(flow))
                    if (a.Available) a.Muted = !a.Muted;
            }
            catch (Exception ex) { Program.Log(ex); }
            RefreshAudio();
        }

        // Tutup notch, lalu jalankan aksi setelah bentuknya mengecil (mis. tangkap layar tanpa notch terbuka di gambar).
        void CloseThen(int ms, MethodInvoker a)
        {
            quickPanel = false;
            Settle();
            if (a == null) return;
            if (ms <= 0) { try { a(); } catch (Exception ex) { Program.Log(ex); } return; }
            Timer t = new Timer();
            t.Interval = ms;
            t.Tick += delegate
            {
                t.Stop(); t.Dispose();
                try { a(); } catch (Exception ex) { Program.Log(ex); }
            };
            t.Start();
        }

        // ---------- klik ----------

        bool HomeButton(string id)
        {
            if (id.StartsWith("tab:"))
            {
                int t;
                if (int.TryParse(id.Substring(4), out t) && TabValid(t))
                    SwitchTab(t, t == TabShort && shownTab == TabShort ? null : t == TabShort ? SubFor(t) : null, true);
                return true;
            }
            if (id.StartsWith("cal:d:") || id == "cal:app") { OpenCalendarApp(); return true; }
            if (id.StartsWith("note:")) { NoteButton(id); return true; }
            if (id.StartsWith("shx:")) { Shelf.Item it = ShelfItemOf("sh:" + id.Substring(4)); if (it != null) Shelf.Remove(it.Path); return true; }
            switch (id)
            {
                case "cal:prev": CalShift(-1); return true;
                case "cal:next": CalShift(1); return true;
                case "cal:today": calMonth = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1); Retarget(); return true;
                case "back": SwitchTab(TabShort, null, true); return true;
                case "sw:toggle": SwToggle(); return true;
                case "sw:reset": SwReset(); return true;
                case "sc:shot": CloseThen(320, delegate { Shell.Open("ms-screenclip:"); }); return true;
                case "sc:lock": CloseThen(0, delegate { Native.LockWorkStation(); }); return true;
                case "sc:awake":
                    if (Awake.Active) Awake.Stop(); else Awake.Start(1);   // 1 jam; pilihan lain di Pusat Kontrol
                    Redraw(); return true;
                case "sc:mute": ToggleMute(0); Redraw(); return true;
                case "sc:mic": ToggleMute(1); Redraw(); return true;
                case "sc:focus": SwitchTab(TabShort, "focus", true); return true;
                case "sc:sw": SwitchTab(TabShort, "sw", true); return true;
                case "sc:clip": CloseThen(0, delegate { Program.ShowClipHistory(); }); return true;
                case "sc:desk": CloseThen(0, delegate { KeyInput.Win(0x44); }); return true;   // Win+D
                case "sc:set": CloseThen(0, delegate { Program.OpenSettings(); }); return true;
                case "home:set": CloseThen(0, delegate { Program.OpenSettings("notch"); }); return true;
                case "out": CloseThen(0, delegate { Shell.Open("ms-settings:sound"); }); return true;   // pilih perangkat keluaran suara
            }
            return false;
        }

        // Klik tab Pintasan dari tab lain: kembali ke halaman terakhir di dalamnya (timer/stopwatch) bila masih berjalan.
        string SubFor(int t)
        {
            if (userSub == "focus" && FocusRunning) return "focus";
            if (userSub == "sw" && SwActive) return "sw";
            return null;
        }
    }
}
