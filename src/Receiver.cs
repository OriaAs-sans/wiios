using System;
using System.Windows.Forms;

namespace Wiios
{
    // Saluran perintah dari aplikasi Pengaturan ke wiios yang berjalan.
    // Jendela "message-only" (induk HWND_MESSAGE): tidak terlihat, tidak ada di Alt+Tab, dan hanya bisa ditemukan
    // lewat FindWindowEx di desktop yang sama. Pesan siaran (HWND_BROADCAST) tidak andal sampai ke jendela AppBar,
    // sehingga dulu perubahan di Pengaturan baru berlaku setelah wiios dijalankan ulang.
    // Isi pesan hanya kode perintah 1..8; tidak ada data dari luar yang dibaca atau dijalankan.
    internal sealed class Receiver : NativeWindow, IDisposable
    {
        public const string Title = "wiios.Receiver";
        static readonly uint Msg = Native.RegisterWindowMessage("wiios.Message");

        public Receiver()
        {
            CreateParams cp = new CreateParams();
            cp.Caption = Title;
            cp.Parent = (IntPtr)(-3);   // HWND_MESSAGE
            CreateHandle(cp);
            SetClip(Settings.ClipOn);                    // riwayat clipboard (dilepas bila dimatikan di Pengaturan)
            AppSwitch.Register(Handle);                  // Alt+` pindah jendela dalam satu app
            try { wts = WTSRegisterSessionNotification(Handle, 0 /* NOTIFY_FOR_THIS_SESSION */); } catch { wts = false; }   // kunci sesi: riwayat clipboard dibersihkan
        }

        [System.Runtime.InteropServices.DllImport("wtsapi32.dll")] static extern bool WTSRegisterSessionNotification(IntPtr h, int flags);
        [System.Runtime.InteropServices.DllImport("wtsapi32.dll")] static extern bool WTSUnRegisterSessionNotification(IntPtr h);
        bool wts, clipOn;

        public void SetClip(bool on)
        {
            if (on == clipOn || Handle == IntPtr.Zero) return;
            clipOn = on;
            if (on) Native.AddClipboardFormatListener(Handle); else Native.RemoveClipboardFormatListener(Handle);
        }

        protected override void WndProc(ref Message m)
        {
            if (Msg != 0 && m.Msg == (int)Msg)
            {
                int code = m.WParam.ToInt32();
                if (code >= 1 && code <= 9) Program.OnWiiosMessage(code);
                m.Result = (IntPtr)1;
                return;
            }
            if (m.Msg == 0x02B1 && m.WParam.ToInt32() == 7) { ClipHistory.OnLock(); return; }   // WM_WTSSESSION_CHANGE, WTS_SESSION_LOCK
            if (m.Msg == 0x031D) { ClipHistory.OnUpdate(); return; }   // WM_CLIPBOARDUPDATE
            if (m.Msg == 0x0312)                                        // WM_HOTKEY
            {
                int id = m.WParam.ToInt32();
                if (id == AppSwitch.IdNext || id == AppSwitch.IdPrev) { AppSwitch.Cycle(id == AppSwitch.IdPrev); return; }
            }
            base.WndProc(ref m);
        }

        public void Dispose()
        {
            if (Handle != IntPtr.Zero)
            {
                SetClip(false);
                if (wts) { try { WTSUnRegisterSessionNotification(Handle); } catch { } wts = false; }
                AppSwitch.Unregister(Handle);
            }
            DestroyHandle();
        }

        [System.Runtime.InteropServices.DllImport("user32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string cls, string title);

        // Dipakai proses Pengaturan: kirim kode ke wiios. false = wiios tidak berjalan.
        public static bool Send(int code)
        {
            IntPtr h = FindWindowEx((IntPtr)(-3), IntPtr.Zero, null, Title);
            if (h == IntPtr.Zero || Msg == 0) return false;
            return Native.PostMessage(h, (int)Msg, (IntPtr)code, IntPtr.Zero);
        }

        public static bool Running { get { return FindWindowEx((IntPtr)(-3), IntPtr.Zero, null, Title) != IntPtr.Zero; } }
    }
}
