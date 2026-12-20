using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace Wiios
{
    // Pembaruan sebagian untuk jendela berlapis (opsional, hanya dipakai jendela yang mengisi RedrawDirty; saat ini Notch).
    //
    //   Subkelas mengisi RedrawDirty (piksel klien) tepat sebelum Redraw(). Redraw lalu hanya menghapus & menggambar
    //   bagian itu (g.Clip = PaintClip selama Render) dan mengirimnya ke DWM dengan UpdateLayeredWindowIndirect +
    //   prcDirty, sehingga DWM hanya menyalin persegi itu. UpdateLayeredWindow biasa tidak bisa memperbarui sebagian
    //   (pptSrc/psize harus seluruh jendela).
    //   Selalu kembali ke pembaruan penuh bila: kanvas baru dibuat, posisi/ukuran/opasitas berubah sejak pengiriman
    //   terakhir, atau UpdateLayeredWindowIndirect pernah gagal (lalu dimatikan untuk jendela ini).
    //   Render yang memakai SetClip/ResetClip sendiri harus menghormati PaintClip (lihat Notch.ClipTo/Unclip),
    //   kalau tidak ia hanya membuang waktu menggambar di luar bagian yang dikirim (hasil di layar tetap benar).
    internal abstract partial class AlphaWindow
    {
        protected Rectangle RedrawDirty;     // diisi subkelas sebelum Redraw; dipakai sekali. Kosong = penuh
        protected Rectangle PaintClip;       // selama Render: bagian yang sedang digambar ulang (kosong = penuh)
        Rectangle pushedRect;                // WinRect saat pengiriman penuh terakhir
        byte pushedAlpha;
        bool pushedOnce, indirectBroken;
        IntPtr ulwBlock;                     // POINT dst, SIZE, POINT src, BLENDFUNCTION, RECT dirty (memori tak terkelola)

        Rectangle TakeDirty(bool fresh, int w, int h)
        {
            Rectangle d = RedrawDirty;
            RedrawDirty = Rectangle.Empty;
            if (fresh || d.IsEmpty || indirectBroken || !pushedOnce || WinRect != pushedRect || Alpha != pushedAlpha) return Rectangle.Empty;
            d.Intersect(new Rectangle(0, 0, w, h));
            if (d.Width <= 0 || d.Height <= 0) return Rectangle.Empty;
            if ((long)d.Width * d.Height * 10 >= (long)w * h * 9) return Rectangle.Empty;   // hampir semua: penuh saja
            return d;
        }

        void ClearDirty(Graphics g, Rectangle d)
        {
            g.SetClip(d);
            PaintClip = d;
            g.CompositingMode = CompositingMode.SourceCopy;
            using (SolidBrush clear = new SolidBrush(Color.Transparent)) g.FillRectangle(clear, d);
            g.CompositingMode = CompositingMode.SourceOver;
        }

        void PushedFull() { pushedOnce = true; pushedRect = WinRect; pushedAlpha = Alpha; }

        [StructLayout(LayoutKind.Sequential)]
        struct ULWINFO
        {
            public int cbSize;
            public IntPtr hdcDst, pptDst, psize, hdcSrc, pptSrc;
            public int crKey;
            public IntPtr pblend;
            public int dwFlags;
            public IntPtr prcDirty;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindowIndirect(IntPtr hwnd, ref ULWINFO info);

        // true = terkirim. false = pemanggil mengirim penuh (kanvas di luar `d` masih berisi frame sebelumnya yang benar).
        bool PushDirty(IntPtr srcDc, int w, int h, Rectangle d)
        {
            try
            {
                if (ulwBlock == IntPtr.Zero) ulwBlock = Marshal.AllocHGlobal(48);
                IntPtr pDst = ulwBlock, pSize = ulwBlock + 8, pSrc = ulwBlock + 16, pBlend = ulwBlock + 24, pRect = ulwBlock + 32;
                Marshal.WriteInt32(pDst, 0, WinRect.X); Marshal.WriteInt32(pDst, 4, WinRect.Y);
                Marshal.WriteInt32(pSize, 0, w); Marshal.WriteInt32(pSize, 4, h);
                Marshal.WriteInt32(pSrc, 0, 0); Marshal.WriteInt32(pSrc, 4, 0);
                // BLENDFUNCTION: AC_SRC_OVER, 0, SourceConstantAlpha, AC_SRC_ALPHA
                Marshal.WriteInt32(pBlend, 0, 0 | (0 << 8) | (Alpha << 16) | (1 << 24));
                Marshal.WriteInt32(pRect, 0, d.Left); Marshal.WriteInt32(pRect, 4, d.Top);
                Marshal.WriteInt32(pRect, 8, d.Right); Marshal.WriteInt32(pRect, 12, d.Bottom);
                ULWINFO info = new ULWINFO();
                info.cbSize = Marshal.SizeOf(typeof(ULWINFO));
                info.pptDst = pDst; info.psize = pSize; info.hdcSrc = srcDc; info.pptSrc = pSrc;
                info.pblend = pBlend; info.dwFlags = 2 /* ULW_ALPHA */; info.prcDirty = pRect;
                if (UpdateLayeredWindowIndirect(Handle, ref info)) return true;
            }
            catch (Exception) { }   // Windows lama / entry point tidak ada
            indirectBroken = true;
            return false;
        }

        void FreeDirtyBlock()
        {
            if (ulwBlock != IntPtr.Zero) { Marshal.FreeHGlobal(ulwBlock); ulwBlock = IntPtr.Zero; }
            pushedOnce = false;
        }
    }
}
