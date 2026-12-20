# Keamanan wiios

## Melaporkan kerentanan

Jangan membuka issue publik untuk masalah keamanan. Laporkan secara privat lewat
**GitHub Security Advisories**: tab **Security** di repo ini > **Report a vulnerability**.
Sertakan versi wiios (Pengaturan > Tentang), build Windows (`winver`), dan langkah untuk mereproduksi.
Jangan lampirkan file dari `%APPDATA%\wiios` tanpa memeriksa isinya dulu (bisa memuat path dan catatan pribadi).

## Model ancaman singkat

wiios adalah aplikasi tampilan (menu bar, Dock, notch) yang berjalan sebagai pengguna biasa.

- **Tanpa jaringan.** wiios tidak membuka port, tidak punya pembaruan otomatis, tidak mengirim telemetri,
  dan tidak mengunduh atau menjalankan kode dari internet.
- **Tanpa admin.** Manifest `asInvoker`; pemasangan ke `%LOCALAPPDATA%\Programs\wiios` dan entri "saat login"
  (HKCU Run + tugas Task Scheduler milik akunmu dengan hak terbatas) tidak butuh admin.
- **Tanpa injeksi.** Tidak ada DLL yang disuntikkan, tidak ada hook di dalam proses lain, explorer.exe tidak di-patch.
  wiios memakai jendela miliknya sendiri, hook WinEvent di luar proses, dan Shell API publik.
- **Tidak menyentuh pengaturan keamanan Windows** (Defender, SmartScreen, Firewall, UAC, Core isolation,
  Secure Boot, Windows Update).
- **Komunikasi antar-proses** hanya pesan jendela lokal berisi kode perintah angka; tidak ada data yang dijalankan.
- **Folder pemasangan** dibatasi: hanya akunmu, SYSTEM, dan Administrators yang boleh menulis. Izin tulis untuk pihak
  lain dibuang saat memasang. Folder yang berupa junction/symlink ditolak.

Di luar cakupan: program lain yang sudah berjalan dengan akunmu bisa melakukan apa pun yang akunmu bisa,
termasuk mengubah file wiios. wiios tidak bisa melindungi dari itu.

## Data yang disimpan

Semua di komputermu sendiri, di `%APPDATA%\wiios`. Tidak ada yang dikirim keluar. Rinciannya di [PRIVACY.md](PRIVACY.md).

## Memeriksa zip unduhan (SHA256)

Tiap rilis punya file `wiios-<versi>-x64.zip.sha256`. Di PowerShell, dari folder unduhan:

```powershell
Get-FileHash .\wiios-<versi>-x64.zip -Algorithm SHA256
Get-Content .\wiios-<versi>-x64.zip.sha256
```

Kedua nilai harus sama persis. Bila berbeda, jangan jalankan isinya dan unduh ulang dari halaman Releases resmi repo ini.
SHA256 hanya membuktikan file sama dengan yang diunggah di Release; unduh hanya dari repo resmi.

## Peringatan SmartScreen

`wiios.exe` belum ditandatangani secara digital, jadi Windows SmartScreen bisa menampilkan
"Windows protected your PC" saat pertama dijalankan. Yang sebaiknya dilakukan:

1. Pastikan zip diunduh dari halaman Releases repo ini dan SHA256-nya cocok (lihat di atas).
2. Bila cocok, klik **More info** > **Run anyway**.
3. Jangan mematikan SmartScreen atau Defender untuk menjalankan wiios. Itu tidak perlu.

Bila ragu, bangun sendiri dari sumber: `.\build.ps1` (hanya butuh compiler C# bawaan Windows).
