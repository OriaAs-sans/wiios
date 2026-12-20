# Keamanan: Mission Control

**Keputusan: DISETUJUI DENGAN SYARAT**

## Cara kerja sekarang
`DockPreview.cs` memakai `DwmRegisterThumbnail` ke jendela pratinjau milik wiios sendiri (hanya membaca gambar jendela lain, tanpa injeksi). `WindowTracker.IsAppWindow` sudah membuang jendela cloaked (`DWMWA_CLOAKED` = 14), jendela hantu, dan jendela alat. `MenuBar` mendaftarkan hotkey Win+Alt+Spasi dan Ctrl+Alt+Kiri/Kanan/Atas/Enter, serta hot corner dari gerak mouse di bar.

## API dan hook
`RegisterHotKey` (bukan hook, tidak membaca tombol lain), `DwmRegisterThumbnail`/`DwmUpdateThumbnailProperties`/`DwmUnregisterThumbnail`, `IVirtualDesktopManager.IsWindowOnCurrentVirtualDesktop` (COM resmi dan terdokumentasi, CLSID `AA509086-5CA9-4C25-8F95-589D3C07B48A`), `SetForegroundWindow` lewat `WindowTracker.Activate`. Tidak ada hook global. Tidak memakai COM virtual desktop internal.

## Data yang disentuh
Gambar sesaat jendela yang sedang tampil, ditampilkan HANYA di jendela Mission Control wiios. Tidak ada tangkapan layar ke disk, tidak ada buffer yang disimpan, tidak keluar dari PC.

## Izin
Tanpa admin. Jendela yang berjalan sebagai admin tetap tampil sebagai thumbnail (DWM), tetapi aktivasinya mungkin gagal: diabaikan tanpa error.

## Risiko
- Hotkey global yang merebut kombinasi umum merusak app lain. `Ctrl+Atas` yang disarankan merebut navigasi paragraf di editor teks dan Word, jadi TIDAK dipakai sebagai bawaan.
- Jendela layar penuh topmost di atas game: berisiko dianggap overlay oleh anti-cheat.
- Jendela dengan konten sensitif (browser privat, pengelola sandi) terlihat dalam thumbnail: sama seperti Alt+Tab Windows.

## Privasi
Thumbnail hanya di layar pengguna. Jendela yang menandai dirinya `WDA_EXCLUDEFROMCAPTURE` tetap ditampilkan DWM seperti Alt+Tab (perilaku Windows).

## Bila wiios crash
Jendela Mission Control hilang bersama proses, thumbnail DWM dilepas Windows otomatis. Tidak ada jendela lain yang diubah, tidak ada yang dipindahkan atau diubah ukurannya.

## Syarat
1. Hotkey bawaan: `Ctrl+Alt+Bawah` (id 14) untuk semua jendela dan `Ctrl+Alt+Shift+Bawah` (id 15) untuk app aktif. Dua id baru di bar utama; pendaftaran gagal diam-diam bila bentrok. Pengguna dapat mematikan hotkey di Pengaturan. (Ini menyimpang dari saran `Ctrl+Atas` di brief, dengan alasan di atas.)
2. Hot corner: tambah nilai "Mission Control" pada pilihan `hotCornerLeft`/`hotCornerRight` yang sudah ada. Tidak ada mouse hook baru.
3. Tidak aktif selama mode senyap (layar penuh atau game): hotkey diabaikan.
4. Form dibuat saat dibuka dan dibuang saat ditutup: semua thumbnail dilepas di `FormClosed` dan di `Dispose`. Esc di-RegisterHotKey hanya selama form terbuka (pola `DockPreview`).
5. Tidak ada timer polling; maksimum 24 thumbnail; jendela milik wiios dibuang dari daftar.
6. Klik kartu: pulihkan bila diminimalkan lalu aktifkan. Tidak menutup, memindahkan, atau mengubah ukuran jendela apa pun.
7. Pengaturan: "Mission Control" (bawaan nyala), pilihan hotkey nyala/mati, dan hot corner.
