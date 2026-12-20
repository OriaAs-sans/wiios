# Merilis wiios lewat winget

Folder ini berisi manifest winget (skema 1.6.0) untuk wiios sebagai aplikasi **portable** di dalam zip.
Tidak ada yang dikirim ke mana pun sampai kamu sendiri menjalankan langkah 6. **Mengirim manifest ke
`microsoft/winget-pkgs` berarti wiios terbit untuk umum** (nama paket, nama Publisher, dan tautan GitHub-mu
terlihat semua orang). Itu keputusanmu.

| File | Isi |
|---|---|
| `OriaAs-sans.wiios.yaml` | versi paket |
| `OriaAs-sans.wiios.installer.yaml` | zip berisi `wiios.exe` portable, alias perintah `wiios`, x64, Windows 11 |
| `OriaAs-sans.wiios.locale.en-US.yaml` | Publisher, nama, lisensi, deskripsi, tag |

Identifier `OriaAs-sans.wiios` hanya usulan. Kalau mau ganti (mis. `NamaKamu.wiios`), ubah `PackageIdentifier`
di ketiga file **dan** nama file-nya supaya sama.

## Langkah

1. **Lisensi.** Repo ini belum punya file `LICENSE`. Pilih lisensi (mis. MIT), simpan sebagai `LICENSE` di folder
   utama wiios, lalu isi `License:` di `OriaAs-sans.wiios.locale.en-US.yaml` (mis. `License: MIT`, dan bila ada
   `LicenseUrl: https://github.com/OriaAs-sans/wiios/blob/main/LICENSE`). winget menolak manifest tanpa lisensi.

2. **Buat paket.** Di PowerShell, di folder utama wiios (tutup wiios dulu lewat menu logo > Keluar):

   ```powershell
   .\release.ps1
   ```

   Hasilnya `dist\wiios-1.1.0-x64.zip` dan SHA256-nya. Skrip ini juga mengisi `PackageVersion` dan
   `InstallerSha256` di manifest. Versi diambil dari `src\Version.cs`; untuk rilis berikutnya cukup ubah angka di sana.

3. **Repo dan rilis GitHub (publik).**
   - Buat repo publik bernama `wiios` di GitHub dan unggah kodenya.
   - Buka *Releases > Draft a new release*, tag `v1.1.0`, lalu lampirkan `dist\wiios-1.1.0-x64.zip`
     **dari run `release.ps1` yang sama** (zip dari build lain punya SHA256 berbeda dan winget akan menolaknya).
   - Terbitkan rilisnya. URL unduhannya akan berbentuk
     `https://github.com/OriaAs-sans/wiios/releases/download/v1.1.0/wiios-1.1.0-x64.zip`.

4. **Isi URL.** Ganti `OriaAs-sans` dengan nama akun GitHub-mu di `OriaAs-sans.wiios.installer.yaml` (`InstallerUrl`)
   dan di `OriaAs-sans.wiios.locale.en-US.yaml` (`PublisherUrl`, `PackageUrl`). Pastikan `InstallerSha256` sama dengan
   yang dicetak `release.ps1` (juga tersimpan di `dist\wiios-1.1.0-x64.zip.sha256`).

5. **Cek dan coba di PC sendiri.**

   ```powershell
   winget validate --manifest winget
   ```

   Memasang dari manifest lokal perlu izin sekali dari winget. Perintah ini mengubah pengaturan winget
   (bukan wiios) dan harus dijalankan di PowerShell **sebagai administrator**; lewati kalau tidak mau:

   ```powershell
   winget settings --enable LocalManifestFiles
   ```

   Lalu di PowerShell biasa:

   ```powershell
   winget install --manifest winget
   wiios            # alias perintah dari winget
   winget uninstall --manifest winget
   ```

   Saat memasang, winget mengunduh zip dari URL GitHub dan mencocokkan SHA256-nya. Kalau gagal, biasanya
   zip yang diunggah bukan zip yang di-hash.

6. **Kirim ke winget (opsional, publik).** Pilih salah satu:
   - **wingetcreate:** `wingetcreate submit --token <TOKEN_GITHUB> winget`
     (token GitHub dengan izin `public_repo`; wingetcreate membuat fork dan PR untukmu).
   - **Manual:** fork `microsoft/winget-pkgs`, salin ketiga file ke
     `manifests/o/OriaAs-sans/wiios/1.1.0/`, commit, lalu buka Pull Request ke `microsoft/winget-pkgs`.

   Bot winget akan memvalidasi dan memindai paketnya. Setelah PR digabung, siapa pun bisa memasang dengan
   `winget install OriaAs-sans.wiios`.

## Kenapa portable aman untuk wiios

- wiios tidak perlu dipasang: satu `wiios.exe` (+ `wiios.exe.config`), berjalan sebagai user biasa, tanpa admin.
- Data hanya ditulis ke `%APPDATA%\wiios` (`settings.ini`, `pins.txt`, `folders\`, `pins\`, `usage.txt`,
  `shelf.txt`, `tidy.log`, `error.log`). Tidak ada yang ditulis di samping `wiios.exe`, jadi folder paket winget
  boleh hanya-baca. Di luar itu wiios hanya memakai pengaturan milik user sendiri yang dikembalikan saat keluar
  (auto-hide taskbar, animasi minimize, ikon desktop), dan memindah shortcut Desktop hanya saat kamu menekan
  "Rapikan Desktop".
- **Jalan saat login** menulis satu nilai di `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` berisi path
  `wiios.exe` yang sedang berjalan. Dari winget, path itu berada di folder paket winget
  (`%LOCALAPPDATA%\Microsoft\WinGet\Packages\...`) atau alias `%LOCALAPPDATA%\Microsoft\WinGet\Links\wiios.exe`,
  tergantung cara wiios dibuka. Setelah `winget upgrade`, matikan lalu nyalakan lagi opsi itu supaya path-nya
  segar.
- **Sebelum `winget uninstall`:** keluar dari wiios lewat menu logo > "Keluar dari wiios" (supaya taskbar kembali
  dan file tidak terkunci), dan matikan "Jalankan wiios saat login". winget tidak menghapus `%APPDATA%\wiios`;
  hapus sendiri kalau mau bersih total.
- wiios butuh .NET Framework 4.8, yang sudah bawaan Windows 10 versi 1903 ke atas dan Windows 11, jadi manifest
  tidak mencantumkan dependensi.
