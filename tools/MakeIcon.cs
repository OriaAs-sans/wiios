using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;

// Membuat wiios.ico (16-256 px, entri PNG) dan pratinjau PNG dari src\Logo.cs.
// Dipanggil build.ps1: MakeIcon.exe <ico> [png-pratinjau]
static class MakeIcon
{
    static int Main(string[] a)
    {
        int[] sizes = { 16, 20, 24, 32, 40, 48, 64, 96, 128, 256 };
        byte[][] pngs = new byte[sizes.Length][];
        for (int i = 0; i < sizes.Length; i++)
            using (Bitmap b = Wiios.Logo.Render(sizes[i]))
            using (MemoryStream ms = new MemoryStream())
            {
                if (sizes[i] >= 256) b.Save(ms, ImageFormat.Png);   // PNG hanya untuk 256 px (standar sejak Vista)
                else WriteDib(ms, b);                               // ukuran kecil: DIB 32-bit, terbaca semua pembaca ikon
                pngs[i] = ms.ToArray();
            }
        using (BinaryWriter w = new BinaryWriter(File.Create(a[0])))
        {
            w.Write((short)0); w.Write((short)1); w.Write((short)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i])); w.Write((byte)(sizes[i] >= 256 ? 0 : sizes[i]));
                w.Write((byte)0); w.Write((byte)0); w.Write((short)1); w.Write((short)32);
                w.Write(pngs[i].Length); w.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (byte[] p in pngs) w.Write(p);
        }
        if (a.Length > 1)
            using (Bitmap b = Wiios.Logo.Render(512)) b.Save(a[1], ImageFormat.Png);
        return 0;
    }

    static void WriteDib(Stream st, Bitmap b)
    {
        int n = b.Width;
        BinaryWriter w = new BinaryWriter(st);
        w.Write(40); w.Write(n); w.Write(n * 2); w.Write((short)1); w.Write((short)32);
        w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0); w.Write(0);
        for (int y = n - 1; y >= 0; y--)            // baris dari bawah ke atas, BGRA
            for (int x = 0; x < n; x++)
            {
                Color c = b.GetPixel(x, y);
                w.Write(c.B); w.Write(c.G); w.Write(c.R); w.Write(c.A);
            }
        int maskRow = ((n + 31) / 32) * 4;          // masker AND: semua 0 (alpha yang menentukan)
        w.Write(new byte[maskRow * n]);
        w.Flush();
    }
}
