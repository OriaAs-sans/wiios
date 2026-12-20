# Keamanan: Pengalih jendela penuh dengan pratinjau dan ketik untuk cari

**Keputusan: DISETUJUI DENGAN SYARAT**

- **API:** `RegisterHotKey` pada kombinasi baru (Ctrl+Alt+W; Alt+Tab dan Ctrl+Alt+Tab milik Windows tidak disentuh), thumbnail DWM, `WindowTracker`. Memakai kisi dan kode Mission Control yang sudah disetujui.
- **Ketik untuk cari:** HANYA lewat `KeyPreview` pada jendela pengalih sendiri saat ia memegang fokus. Tidak ada hook keyboard atau penangkapan ketikan global. Teks cari hanya di memori, dibuang saat jendela ditutup.
- **Data:** gambar jendela hanya ke jendela milik wiios (sama seperti Mission Control), judul jendela dan nama exe untuk pencarian. Tidak keluar dari PC. Jendela dikecualikan dari tangkap layar.
- **Izin:** tanpa admin. Jendela admin tampil sebagai thumbnail tetapi aktivasinya bisa gagal: diabaikan.
- **Anti-cheat:** tidak aktif saat `Quiet.FullScreen`, dibuat saat dibuka dan dibuang saat ditutup.
- **Crash:** thumbnail dilepas Windows, tidak ada jendela lain yang diubah.
- **Syarat:** satu pengaturan "Pengalih jendela" (bawaan nyala); hotkey boleh dimatikan; pilihan awal adalah jendela yang aktif sebelumnya (seperti Alt+Tab).
