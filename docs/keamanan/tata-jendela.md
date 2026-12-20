# Keamanan: Tata beberapa jendela sekaligus

**Keputusan: DISETUJUI**

- **API:** `WindowTracker.Groups` (sudah membuang cloaked dan jendela hantu), `GetWindowPlacement`/`SetWindowPlacement`, `SetWindowPos`, `DwmGetWindowAttribute(EXTENDED_FRAME_BOUNDS)` untuk koreksi bingkai tak terlihat. Sama jenisnya dengan `WindowOps.Place` yang sudah ada. Tanpa hook, tanpa injeksi.
- **Data:** posisi dan ukuran jendela (HWND dan kotak) disimpan HANYA di memori untuk "kembalikan ukuran sebelumnya", tanpa judul jendela. Tidak ke disk, tidak keluar dari PC.
- **Izin:** tanpa admin. Jendela admin gagal dipindah (UIPI) dan dilewati diam-diam. Jendela yang macet (`IsHungAppWindow`) dilewati.
- **Crash:** jendela tetap di posisi terakhir (tidak ada yang rusak). Daftar "kembalikan" hilang karena hanya di memori.
- **Syarat:** maksimum 4 jendela per perintah, hanya jendela di monitor jendela aktif, tidak mengubah jendela yang di-maximize layar penuh (game), tidak aktif saat `Quiet.FullScreen`. Pemicu: perintah di pencarian dan menu, tanpa hotkey baru. Bisa dimatikan di Pengaturan.
