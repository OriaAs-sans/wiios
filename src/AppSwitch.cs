using System;
using System.Collections.Generic;

namespace Wiios
{
    // Alt+` = pindah ke jendela lain dari app yang sama (seperti Cmd+` di macOS). Hotkey didaftarkan Receiver.
    internal static class AppSwitch
    {
        public const int IdNext = 40, IdPrev = 41;
        const uint MOD_ALT = 0x1, MOD_SHIFT = 0x4, MOD_NOREPEAT = 0x4000, VK_OEM_3 = 0xC0;

        // Gagal (dipakai app lain) = diam saja.
        public static void Register(IntPtr h)
        {
            Native.RegisterHotKey(h, IdNext, MOD_ALT | MOD_NOREPEAT, VK_OEM_3);
            Native.RegisterHotKey(h, IdPrev, MOD_ALT | MOD_SHIFT | MOD_NOREPEAT, VK_OEM_3);
        }

        public static void Unregister(IntPtr h)
        {
            Native.UnregisterHotKey(h, IdNext);
            Native.UnregisterHotKey(h, IdPrev);
        }

        public static void Cycle(bool backward)
        {
            try
            {
                IntPtr fg = Native.GetForegroundWindow();
                foreach (WinGroup g in WindowTracker.Groups())
                {
                    int i = g.Windows.IndexOf(fg);
                    if (i < 0) continue;
                    List<IntPtr> w = g.Windows;   // urutan Z: paling depan lebih dulu
                    if (w.Count < 2) return;
                    // Maju = ambil yang paling belakang (berputar lewat semua jendela); mundur = yang tepat di belakang jendela aktif.
                    WindowTracker.Activate(backward ? w[1] : w[w.Count - 1]);
                    return;
                }
            }
            catch { }
        }
    }
}
