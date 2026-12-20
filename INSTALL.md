# Memasang wiios

Butuh Windows 11 (x64). Tidak butuh hak admin dan tidak perlu memasang .NET (sudah bawaan Windows).

## Langkah

1. **Unduh** dari halaman **Releases** repo resmi wiios di GitHub dua file ini:
   `wiios-<versi>-x64.zip` dan `wiios-<versi>-x64.zip.sha256`.
2. **Cek SHA256.** Buka PowerShell di folder unduhan:

   ```powershell
   Get-FileHash .\wiios-<versi>-x64.zip -Algorithm SHA256
   Get-Content .\wiios-<versi>-x64.zip.sha256
   ```

   Kedua nilai harus sama persis. Bila berbeda, hapus zip-nya dan jangan dijalankan.
3. **Ekstrak** zip ke folder sementara (mis. folder baru di Unduhan).
4. **Jalankan `wiios.exe`.** Bila muncul "Windows protected your PC" (SmartScreen), itu karena wiios belum bertanda
   tangan digital. Bila SHA256 sudah cocok, klik **More info** > **Run anyway**. Jangan mematikan SmartScreen/Defender.
5. **Ikuti panduan singkat.** Di kartu terakhir pilih **Pasang & jalankan saat login**. wiios menyalin dirinya ke
   `%LOCALAPPDATA%\Programs\wiios` (folder yang hanya bisa diubah akunmu), menambahkan shortcut di menu Start,
   lalu berjalan dari sana dan menyala otomatis saat login. Bisa juga nanti lewat
   Pengaturan wiios > Tentang > **Pasang di folder aman**.
6. Setelah terpasang, folder hasil ekstrak boleh dihapus.

Semua pengaturan lain (Dock, notch, menu bar, taskbar) diatur dari aplikasi Pengaturan wiios (menu logo > Pengaturan).

## Memperbarui

Unduh versi baru, cek SHA256, dan ekstrak. Lalu buka PowerShell di folder hasil ekstrak dan jalankan:

```powershell
.\wiios.exe --install
```

wiios yang sedang berjalan dari folder pemasangan ditutup, salinannya diganti versi baru, lalu dijalankan lagi.
Pengaturanmu tetap.

## Mencabut

- Pengaturan wiios > Tentang > **Hapus pemasangan…**: wiios ditutup, taskbar Windows dikembalikan, entri "saat login"
  dihapus, lalu kamu ditanya apakah folder program dihapus juga.
- Atau dari PowerShell: `& "$env:LOCALAPPDATA\Programs\wiios\wiios.exe" --uninstall`
- Pengaturanmu di `%APPDATA%\wiios` tidak dihapus. Hapus folder itu sendiri bila tidak diperlukan lagi.

## Taskbar hilang?

Bila wiios pernah ditutup paksa dan taskbar Windows tidak muncul lagi, jalankan:

```powershell
& "$env:LOCALAPPDATA\Programs\wiios\wiios.exe" --restore
```

(atau `wiios.exe --restore` dari folder tempat wiios berada).
