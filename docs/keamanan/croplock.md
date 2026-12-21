# Keamanan: Crop & Lock

**Keputusan: DISETUJUI DENGAN SYARAT**

- **API:** `DwmRegisterThumbnail` / `DwmUpdateThumbnailProperties` dengan `DWM_TNP_RECTSOURCE` + `fSourceClientAreaOnly`, `WindowFromPoint`, `GetAncestor`, `ClientToScreen`. Tanpa reparent, tanpa injeksi, tanpa hook. Hanya MEMBACA gambar jendela lain ke jendela mini milik wiios sendiri (pola yang sama dengan pratinjau Dock).
- **Pemilihan:** pengguna menjalankan perintah "Crop & Lock" lalu menyeret kotak di layar. Jendela penangkap klik hampir transparan dan dikecualikan dari tangkap layar; empat garis bingkai kecil menandai kotak. Tidak ada foto layar.
- **Data:** hanya gambar potongan yang tampil di jendela mini (di GPU/DWM). Tidak disimpan, tidak ditulis ke disk, tidak keluar dari PC. Jendela mini ikut aturan "sembunyikan dari tangkap layar" (bawaan nyala).
- **Izin:** tanpa admin. Jendela admin tidak bisa dipilih (DWM tetap menampilkan, tetapi dilewati agar konsisten dengan fitur lain). Jendela milik wiios sendiri, desktop, dan taskbar tidak bisa dipilih.
- **Anti-cheat:** jendela mini topmost kecil; tidak dibuat saat `Quiet.FullScreen`. Maks 4 jendela mini.
- **Crash:** thumbnail dan jendela mini hilang bersama proses.
- **Syarat:** satu timer 2 dtk hanya hidup selama ada jendela mini (menutup yang sumbernya sudah ditutup); bisa dimatikan di Pengaturan.
