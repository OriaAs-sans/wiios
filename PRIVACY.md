# Privasi wiios

- **Tidak ada telemetri.** wiios tidak mengumpulkan statistik, laporan crash, atau data pemakaian untuk dikirim ke siapa pun.
- **Tidak ada jaringan.** wiios tidak membuka port, tidak menghubungi server, dan tidak memeriksa pembaruan otomatis.

## Data lokal (`%APPDATA%\wiios`)

Semua file berikut hanya ada di komputermu dan bisa dihapus kapan saja (keluar dari wiios dulu):

| File / folder | Isi |
|---|---|
| `settings.ini` | Pengaturan tampilan dan status taskbar/animasi asli (untuk dikembalikan). |
| `pins.txt`, `pins\` | Daftar app di Dock (path atau ID app) dan shortcut yang dibutuhkan Dock. |
| `folders\` | Folder Dock berisi shortcut (termasuk shortcut Desktop yang dirapikan). |
| `tidy.log` | Catatan Rapikan Desktop, supaya shortcut bisa dikembalikan. |
| `note.txt` (dan `note.recovered.txt` bila ada) | Catatan yang kamu ketik di notch. |
| `shelf.txt` | Rak file notch: **hanya path** file yang kamu taruh, bukan isi filenya. |
| `usage.txt` | Hitungan app yang dibuka dari pencarian, untuk mengurutkan hasil. |
| `error.log` (+ `.old`) | Pesan galat wiios. Bisa memuat path di komputermu. |
| `trace.log` | Catatan diagnostik untuk pengembang (versi rilis biasanya tidak menulisnya). |
| `*.before-import` | Cadangan sebelum impor preset. |

Lokasi program (bila dipasang): `%LOCALAPPDATA%\Programs\wiios`, berisi `wiios.exe` dan `wiios.exe.config` saja.
Entri "saat login": nilai `wiios` di `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` dan tugas Task Scheduler `wiios`.

## Hanya di memori (tidak pernah ditulis ke disk)

- **Riwayat clipboard** (ketik "clip" di pencarian): teks saja, maksimal 40 entri, hilang saat wiios keluar.
  Isi dari pengelola sandi yang menandai clipboard sebagai rahasia dilewati.
- **Potret efek tutup jendela** (bila "Animasi jendela" menyala): wiios menyimpan satu gambar kecil jendela aktif
  (maks 1024x640) di RAM untuk animasi saat jendela itu ditutup, diganti saat jendela aktif berganti. Tidak diambil dari
  proses admin, jendela yang menolak direkam, game, atau layar penuh.
- **Data lagu** di notch (judul, artis, sampul) dibaca dari kontrol media Windows dan tidak disimpan.

## Saat melapor bug

Periksa isi `error.log`, `note.txt`, `shelf.txt`, dan `usage.txt` sebelum melampirkannya. File itu bisa memuat
nama akun Windows, path folder pribadi, atau catatanmu.
