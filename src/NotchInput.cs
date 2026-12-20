using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;

namespace Wiios
{
    // Interaksi baru notch (desain "Notch 2" §4):
    //   - kompak: hover membesar (W+8, H+3) dengan pegas sendiri; klik sampul/cincin/chip membuka tab yang sesuai
    //   - progres lagu: seret untuk menggeser (isi mengikuti kursor, Seek saat dilepas)
    //   - roda: di atas baris tab = ganti tab (jeda 250 ms); Shift + roda = geser lagu +-10 dtk
    internal sealed partial class Notch
    {
        static readonly SpringSpec PeekSpring = new SpringSpec(0.40f, 0.72f), HoverGrow = new SpringSpec(0.28f, 0.70f),
                                   HoverShrink = new SpringSpec(0.28f, 1.0f);
        SpringSpec? nextSpec;      // pegas untuk Animate berikutnya (sekali pakai)

        // Windows > Aksesibilitas > Efek animasi mati: pegas tanpa pantulan & cepat, gelombang diam.
        [System.Runtime.InteropServices.DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")]
        static extern bool SpiGetInt(uint action, uint param, ref int value, uint winIni);
        static bool reduceMotion; static int reduceAt; static bool reduceRead;
        static bool ReduceMotion
        {
            get
            {
                if (!reduceRead || unchecked(Environment.TickCount - reduceAt) > 10000)
                {
                    reduceRead = true; reduceAt = Environment.TickCount;
                    try { int v = 1; if (SpiGetInt(0x1042 /* SPI_GETCLIENTAREAANIMATION */, 0, ref v, 0)) reduceMotion = v == 0; }
                    catch (Exception) { reduceMotion = false; }
                }
                return reduceMotion;
            }
        }
        int wheelTabAt, seekAcc;

        void HoverRetarget()
        {
            nextSpec = bodyHover ? HoverGrow : HoverShrink;
            Retarget();
            nextSpec = null;
            UpdateBars();   // dengan baterai: gelombang hidup selama kursor di atas notch
        }

        // Klik bagian notch kompak: pilih tab yang dibuka.
        void CompactTarget(string id)
        {
            if (!Settings.NotchHome) return;
            switch (id)
            {
                case "c:art": case "art": userTab = TabMusic; userSub = null; break;
                case "c:ring": userTab = TabShort; userSub = FocusRunning ? "focus" : SwActive ? "sw" : null; break;
                case "c:chip": userTab = TabShelf; userSub = null; break;
            }
        }

        float FracAt(Point p)
        {
            if (seekTrack.Width <= 0) return 0;
            return Math.Max(0f, Math.Min(1f, (p.X - seekTrack.X) / seekTrack.Width));
        }

        void BeginScrub(Point p)
        {
            if (media == null || !media.HasTimeline || seekTrack.Width <= 0) return;
            scrubbing = true; scrubRecaptured = false;
            scrubFrac = FracAt(p);
            hoverX = p.X;
        }

        void MoveScrub(Point p)
        {
            float f = FracAt(p);
            if (Math.Abs(f - scrubFrac) * seekTrack.Width < 0.5f) return;
            scrubFrac = f; hoverX = p.X;
            Redraw();
        }

        void EndScrub(Point p)
        {
            scrubFrac = FracAt(p);
            scrubbing = false;
            if (media == null || !media.HasTimeline || view != View.Expanded) return;
            SeekTo(TimeSpan.FromTicks((long)(media.Duration.Ticks * (double)scrubFrac)));
        }

        // Geser dibatalkan tanpa Seek (tangkapan mouse hilang: Alt+Tab, menu, dll.). Progres kembali ke posisi lagu.
        void CancelScrub()
        {
            if (!scrubbing) return;
            scrubbing = false; pressBtn = null; dragArmed = false; scrubRecaptured = false;
            StartFx();   // skala tombol kembali ke 1
            Redraw();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")] static extern IntPtr GetCapture();
        bool scrubRecaptured, inCaptureChanged;

        // WM_CAPTURECHANGED. WinForms juga melepas tangkapan setelah tombol kanan/tengah dilepas; bila tombol kiri
        // masih ditekan dan tidak ada jendela lain di thread ini yang menangkap, tangkap lagi (sekali per geser).
        // Selain itu tangkapan diambil pihak lain -> geser diakhiri supaya tidak macet.
        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            base.OnMouseCaptureChanged(e);
            if (inCaptureChanged) return;
            inCaptureChanged = true;
            try
            {
                if (!scrubbing || Capture) return;
                if (!scrubRecaptured && (Control.MouseButtons & MouseButtons.Left) != 0 && GetCapture() == IntPtr.Zero && IsHandleCreated)
                {
                    scrubRecaptured = true;
                    Capture = true;
                    if (Capture) return;
                }
                CancelScrub();
            }
            catch (Exception ex) { Program.Log(ex); scrubbing = false; }
            finally { inCaptureChanged = false; }
        }

        // Posisi baru datang lewat event timeline; sampai itu, progres ditahan di posisi tujuan (tidak melompat balik).
        void SeekTo(TimeSpan t)
        {
            if (media == null || !media.HasTimeline) return;
            if (t < TimeSpan.Zero) t = TimeSpan.Zero;
            if (media.Duration > TimeSpan.Zero && t > media.Duration) t = media.Duration;
            seekHoldFrac = media.Duration.Ticks > 0 ? (float)(t.Ticks / (double)media.Duration.Ticks) : 0;
            seekHoldUntil = Stopwatch.GetTimestamp() + Stopwatch.Frequency * 3 / 2;
            seekIssuedUtc = DateTime.UtcNow;
            try { Media.Seek(t); } catch (Exception e) { Program.Log(e); }
            Redraw();
        }

        bool WheelSpecial(MouseEventArgs e)
        {
            if ((Control.ModifierKeys & Keys.Shift) != 0 && media != null && media.HasTimeline && media.Title.Length > 0)
            {
                seekAcc += e.Delta;
                int steps = seekAcc / 120;
                if (steps != 0)
                {
                    seekAcc -= steps * 120;
                    TimeSpan cur = Stopwatch.GetTimestamp() < seekHoldUntil ? TimeSpan.FromTicks((long)(media.Duration.Ticks * (double)seekHoldFrac)) : media.CurrentPosition;
                    SeekTo(cur + TimeSpan.FromSeconds(10 * steps));
                }
                return true;
            }
            if (view == View.Expanded && HomeOn && e.Y < 40 * S)
            {
                if (unchecked(Environment.TickCount - wheelTabAt) < 250) return true;
                List<int> tabs = new List<int>();
                for (int i = 0; i <= TabShelf; i++) if (TabValid(i)) tabs.Add(i);
                int at = tabs.IndexOf(ShownTab());
                int next = at + (e.Delta < 0 ? 1 : -1);
                if (at < 0 || next < 0 || next >= tabs.Count) return true;
                wheelTabAt = Environment.TickCount;
                int t = tabs[next];
                SwitchTab(t, t == TabShort ? SubFor(t) : null, true);
                return true;
            }
            return false;
        }
    }
}
