# Keamanan: Zona snap saat menyeret jendela

**Keputusan: DISETUJUI DENGAN SYARAT**

- **API:** `SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART 0x000A)` (satu hook out-of-context lagi di samping 0x000B yang sudah ada; bukan hook injeksi, tanpa kode di proses lain), `GetCursorPos`, `GetAsyncKeyState(VK_SHIFT/VK_LBUTTON)`, `SetWindowPos`, `DWMWA_EXTENDED_FRAME_BOUNDS`.
- **Tentang membaca tombol:** zona hanya tampil saat pengguna menahan **Shift** sambil menyeret jendela (supaya tidak berebut dengan snap bawaan Windows 11). Status Shift dan tombol kiri mouse dibaca dengan timer 16 ms HANYA selama jendela sedang diseret (dari `MOVESIZESTART` sampai `MOVESIZEEND`). Hanya dua bit itu yang dibaca, tidak ada tombol lain, tidak ada penyimpanan. Pola ini tidak dibuat sebagai pemantau ketikan dan dihentikan paksa jika seret berlangsung lebih dari 10 menit atau tombol mouse sudah lepas.
- **Data:** posisi kursor dan jendela yang sedang diseret. Tidak disimpan, tidak keluar dari PC.
- **Izin:** tanpa admin. Jendela admin dan jendela yang di-maximize tidak ditangani.
- **Anti-cheat:** tidak aktif saat `Quiet.FullScreen`. Overlay milik wiios, tembus klik, tidak mengubah jendela yang diseret sampai tombol mouse dilepas.
- **Crash:** overlay hilang bersama proses. Jendela yang diseret tetap di tempat ia dilepas.
- **Syarat:** bawaan nyala dengan Shift; celah antar zona dapat diatur (0 sampai 16 px); bisa dimatikan; overlay dikecualikan dari tangkap layar.
