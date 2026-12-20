using System;

namespace Wiios
{
    // Intip "Baterai lemah" (desain Notch 2 §2.4, P2): saat memakai baterai dan level turun melewati 20% atau 10%.
    // Notifikasi daya Windows (GUID_BATTERY_PERCENTAGE_REMAINING) ke jendela notch: berbasis event, 0 CPU saat diam.
    // Hanya terpasang bila Pengaturan > Notch > intip baterai menyala dan perangkat punya baterai.
    internal sealed partial class Notch
    {
        static readonly Guid BatPctGuid = new Guid("a7ad8041-b45a-4cae-87a3-eecbb468a9e1");
        IntPtr batReg;
        int batLast = -1;

        void ApplyBatteryWatch(bool want)
        {
            if (want && batReg == IntPtr.Zero)
            {
                batLast = -1;   // nilai pertama setelah didaftarkan = keadaan sekarang, bukan perubahan
                Guid g = BatPctGuid;
                try { batReg = Native.RegisterPowerSettingNotification(Handle, ref g, 0); } catch (Exception e) { Program.Log(e); batReg = IntPtr.Zero; }
            }
            else if (!want) UnregisterBattery();
        }

        void UnregisterBattery()
        {
            if (batReg != IntPtr.Zero) { try { Native.UnregisterPowerSettingNotification(batReg); } catch (Exception) { } batReg = IntPtr.Zero; }
        }

        // ---------- layar mati / sesi terkunci: gelombang 30 fps tidak perlu jalan ----------
        // GUID_CONSOLE_DISPLAY_STATE (0 = mati, 1 = nyala, 2 = redup) lewat notifikasi daya yang sama, dan
        // WTSRegisterSessionNotification untuk kunci/buka kunci. Keduanya berbasis event (0 CPU), dipasang selama handle ada.
        static readonly Guid DisplayGuid = new Guid("6fe69556-704a-47a0-8f24-c28d936fda47");
        const int WM_WTSSESSION_CHANGE = 0x02B1, WTS_SESSION_LOCK = 7, WTS_SESSION_UNLOCK = 8;
        [System.Runtime.InteropServices.DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
        [System.Runtime.InteropServices.DllImport("wtsapi32.dll")] static extern bool WTSUnRegisterSessionNotification(IntPtr h);
        IntPtr displayReg;
        bool displayOn = true, sessionLocked, wtsOn;

        bool ScreenLive { get { return displayOn && !sessionLocked; } }

        void RegisterIdleWatch()
        {
            if (displayReg == IntPtr.Zero)
            {
                Guid g = DisplayGuid;
                try { displayReg = Native.RegisterPowerSettingNotification(Handle, ref g, 0); } catch (Exception e) { Program.Log(e); displayReg = IntPtr.Zero; }
            }
            if (!wtsOn)
            {
                try { wtsOn = WTSRegisterSessionNotification(Handle, 0 /* NOTIFY_FOR_THIS_SESSION */); } catch (Exception e) { Program.Log(e); wtsOn = false; }
            }
        }

        void UnregisterIdleWatch()
        {
            if (displayReg != IntPtr.Zero) { try { Native.UnregisterPowerSettingNotification(displayReg); } catch (Exception) { } displayReg = IntPtr.Zero; }
            if (wtsOn) { try { WTSUnRegisterSessionNotification(Handle); } catch (Exception) { } wtsOn = false; }
            displayOn = true; sessionLocked = false;
        }

        void OnDisplayState(int v)
        {
            bool on = v != 0;
            if (on == displayOn) return;
            displayOn = on;
            UpdateBars();
            if (ScreenLive && view != View.Hidden && !fsHidden) Redraw();   // detak per detik tidak menggambar selama mati
        }

        void OnSessionChange(int code)
        {
            if (code == WTS_SESSION_LOCK) sessionLocked = true;
            else if (code == WTS_SESSION_UNLOCK) sessionLocked = false;
            else return;
            UpdateBars();
            if (ScreenLive && view != View.Hidden && !fsHidden) Redraw();
        }

        void OnBatteryPct(int v)
        {
            v = Math.Max(0, Math.Min(100, v));
            int old = batLast;
            batLast = v;
            batPct = -2;   // cache baterai di baris tab dibaca ulang
            if (old < 0 || acdcLast == 0) return;   // pertama kali / tersambung listrik
            if ((old > 20 && v <= 20) || (old > 10 && v <= 10)) ShowCharge(false);   // merah: "Baterai lemah"
        }
    }
}
