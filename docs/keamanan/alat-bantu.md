# Keamanan: Pemilih warna, file baru dari templat, jam dunia dan nomor minggu

**Keputusan: DISETUJUI DENGAN SYARAT**

## Pemilih warna
- **API:** `Graphics.CopyFromScreen` SEKALI saat pemilih dibuka (foto layar di memori, supaya warna akurat), lalu satu jendela milik wiios menampilkan foto itu dengan kaca pembesar. Dibuat saat dipanggil dan dibuang (foto layar ikut dibuang) setelah ditutup.
- **Data:** membaca piksel layar adalah perilaku yang ditandai antivirus pada pencuri data. Syarat: hanya dipanggil pengguna (perintah pencarian), foto hanya di memori selama jendela terbuka, tidak pernah ditulis ke disk, hasil hanya kode warna teks yang disalin ke clipboard, jendela pemilih dikecualikan dari tangkap layar, tidak aktif saat `Quiet.FullScreen`.

## File baru dari templat
- **API:** `IShellWindows` lewat COM late-binding (resmi) untuk folder jendela Explorer yang aktif; cadangan folder Desktop. Templat: tiga bawaan (teks, markdown, html) dan berkas di `%APPDATA%\wiios\Templates` yang diisi pengguna. Tanpa shell extension, tanpa registry ShellNew.
- **Syarat:** tidak pernah menimpa berkas yang ada (nama unik "Berkas baru (2)"), hanya menyalin berkas templat (maks 5 MB, bukan .exe/.bat/.cmd/.ps1/.vbs/.js/.lnk/.scr), hanya ke folder lokal yang bisa ditulis pengguna, tidak membuka berkas setelah dibuat (hanya memilihnya di Explorer).

## Jam dunia dan nomor minggu
- **API:** `TimeZoneInfo`, `CultureInfo.Calendar`. Lokal, tanpa jaringan. Zona dipilih dari daftar zona Windows (`TimeZoneInfo.GetSystemTimeZones`) dan disimpan sebagai ID di settings.ini (dibersihkan karakter aman). Menu muncul saat jam diklik bila jam dunia atau nomor minggu dinyalakan (tautan ke notifikasi Windows ada di dalam menu); bila keduanya mati, klik jam tetap membuka notifikasi Windows.

## Umum
Tanpa hook, tanpa admin, tanpa jaringan. Crash: tidak ada keadaan. Ketiganya bisa dimatikan terpisah di Pengaturan.
