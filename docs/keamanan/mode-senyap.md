# Keamanan: Mode senyap otomatis

**Keputusan: DISETUJUI**

## Cara kerja sekarang
- `Program.SetFullscreen` (dipicu ABN_FULLSCREENAPP dari AppBar) menyembunyikan bar, Dock, dan notch (`Notch.HideForFullscreen` mengisi `fsHidden`), menutup panel terbuka.
- `WindowFx.CanAnimate` sudah memanggil `SHQueryUserNotificationState` (layar penuh, game, presentasi).
- Hook `WH_MOUSE_LL` hanya dipasang oleh `OutsideClick` saat ada panel terbuka, dan dicabut saat panel ditutup. Panel ditutup saat layar penuh, jadi hook otomatis tidak ada.
- Daya: sudah memakai `SystemInformation.PowerStatus` (baterai), belum ada deteksi Penghemat energi.

## API dan hook
- `SHQueryUserNotificationState` (shell32): hanya membaca status. Bukan hook, tidak global.
- `GetSystemPowerStatus` (kernel32), bit `SystemStatusFlag` = Penghemat baterai menyala. Hanya membaca. Cadangan WinRT `EnergySaverStatusChanged` TIDAK dipakai: cukup satu API klasik, dicek saat jendela aktif berganti dan saat `PowerModeChanged` (SystemEvents, sudah dipakai .NET). Tidak ada hook baru.

## Data yang disentuh
Hanya status layar dan daya. Tidak ada data pengguna, tidak ada yang keluar dari PC.

## Izin
Tanpa admin, tanpa izin khusus, tanpa identitas paket.

## Anti-cheat dan antivirus
Fitur ini justru mengurangi jejak wiios saat game: tidak ada overlay, tidak ada hook, animasi berhenti. Tidak ada perilaku baru yang mirip keylogger.

## Privasi
Tidak ada. Status tidak disimpan.

## Bila wiios crash
Tidak ada yang diubah di sistem. Hanya jendela wiios sendiri yang disembunyikan/ditampilkan.

## Syarat
1. Hanya membaca status, tidak mengubah Penghemat energi atau Jangan ganggu Windows.
2. Pengecekan hanya saat jendela aktif berganti dan saat perubahan daya (event), tidak ada timer polling baru.
3. Pengaturan: satu tombol "Mode senyap otomatis" (bawaan nyala) dan satu tombol "Hemat saat Penghemat energi menyala" (bawaan nyala).
