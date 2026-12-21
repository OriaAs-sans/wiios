# Keamanan: Pindah app langsung (Ctrl+Alt+Shift+Kanan/Kiri)

**Keputusan: DISETUJUI**

- **API:** `RegisterHotKey` (dua pintasan baru), `WindowTracker.Groups` (sudah ada, membuang cloaked dan jendela hantu), `WindowTracker.Activate` (sudah ada). Tanpa hook, tanpa membaca touchpad atau keyboard.
- **Geser tiga jari:** dikerjakan Windows sendiri. Pengguna memasangkan gestur ke pintasan lewat "Pintasan khusus" di pengaturan touchpad Windows (Advanced gestures). wiios hanya menerima pintasan keyboard biasa.
- **Data:** nama app dan jumlah app untuk intip notch, hanya di memori. Tidak ada yang disimpan atau keluar dari PC. Tanpa admin; jendela admin bisa gagal diaktifkan (UIPI), diabaikan.
- **Crash:** pintasan dilepas Windows saat proses berakhir; tidak ada keadaan lain.
- **Syarat:** bisa dimatikan di Pengaturan; urutan app tetap (HWND terkecil per app), bukan terakhir dipakai.
