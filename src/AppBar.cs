using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace Wiios
{
    // Mendaftarkan jendela sebagai "AppBar" resmi Windows (seperti taskbar kedua),
    // supaya jendela yang di-maximize tidak menutupi menu bar / dock.
    internal sealed class AppBar
    {
        readonly Form form;
        readonly uint edge;
        public readonly uint CallbackMsg;
        bool registered;

        public AppBar(Form f, uint edge)
        {
            form = f;
            this.edge = edge;
            CallbackMsg = Native.RegisterWindowMessage("wiios.AppBar." + edge);
        }

        Native.APPBARDATA Data()
        {
            Native.APPBARDATA d = new Native.APPBARDATA();
            d.cbSize = Marshal.SizeOf(typeof(Native.APPBARDATA));
            d.hWnd = form.Handle;
            return d;
        }

        public void Register()
        {
            if (registered) return;
            Native.APPBARDATA d = Data();
            d.uCallbackMessage = CallbackMsg;
            Native.SHAppBarMessage(Native.ABM_NEW, ref d);
            registered = true;
        }

        // Dipanggil setelah explorer.exe restart: pendaftaran lama sudah hilang.
        public void Reset() { registered = false; }

        public void Unregister()
        {
            if (!registered) return;
            Native.APPBARDATA d = Data();
            Native.SHAppBarMessage(Native.ABM_REMOVE, ref d);
            registered = false;
        }

        // Wajib menurut aturan AppBar: beri tahu shell saat posisi jendela berubah.
        public void NotifyPosChanged()
        {
            if (!registered) return;
            Native.APPBARDATA d = Data();
            Native.SHAppBarMessage(Native.ABM_WINDOWPOSCHANGED, ref d);
        }

        // Pengaman "Di semua monitor": beberapa AppBar bisa saling memicu ABN_POSCHANGED. Panggilan identik
        // lebih dari 20 kali dalam 1 detik dijawab dari hasil terakhir tanpa bertanya ke shell lagi.
        Rectangle lastMon, lastResult;
        int lastThick, burst, burstStart;

        public Rectangle SetPos(Rectangle mon, int thickness)
        {
            if (Settings.AllMonitors && registered && !lastResult.IsEmpty && mon == lastMon && thickness == lastThick)
            {
                int now = Environment.TickCount;
                if (unchecked(now - burstStart) > 1000) { burstStart = now; burst = 0; }
                if (++burst > 20) return lastResult;
            }
            else burst = 0;
            lastMon = mon; lastThick = thickness;
            lastResult = SetPosCore(mon, thickness);
            return lastResult;
        }

        Rectangle SetPosCore(Rectangle mon, int thickness)
        {
            Native.APPBARDATA d = Data();
            d.uEdge = edge;
            d.rc.Left = mon.Left; d.rc.Right = mon.Right; d.rc.Top = mon.Top; d.rc.Bottom = mon.Bottom;
            if (edge == Native.ABE_TOP) d.rc.Bottom = d.rc.Top + thickness; else d.rc.Top = d.rc.Bottom - thickness;
            Native.SHAppBarMessage(Native.ABM_QUERYPOS, ref d);
            if (edge == Native.ABE_TOP) d.rc.Bottom = d.rc.Top + thickness; else d.rc.Top = d.rc.Bottom - thickness;
            Native.SHAppBarMessage(Native.ABM_SETPOS, ref d);
            return Rectangle.FromLTRB(d.rc.Left, d.rc.Top, d.rc.Right, d.rc.Bottom);
        }
    }
}
