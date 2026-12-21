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
| `shelf.txt` | Rak file notch: **hanya path** file yang kamu taruh, bukan isi filenya. Item otomatis (Tote) tidak ditulis. |
| `Templates\` | Berkas templat "File baru" milikmu (bila kamu membuatnya). |
| `usage.txt` | Hitungan app yang dibuka dari pencarian, untuk mengurutkan hasil. |
| `error.log` (+ `.old`) | Pesan galat wiios. Bisa memuat path di komputermu. |
| `trace.log` | Catatan diagnostik untuk pengembang (versi rilis biasanya tidak menulisnya). |
| `*.before-import` | Cadangan sebelum impor preset. |

Lokasi program (bila dipasang): `%LOCALAPPDATA%\Programs\wiios`, berisi `wiios.exe` dan `wiios.exe.config` saja.
Entri "saat login": nilai `wiios` di `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` dan tugas Task Scheduler `wiios`.

## Hanya di memori (tidak pernah ditulis ke disk)

- **Riwayat clipboard** (ketik "clip" di pencarian): teks (maksimal 40 entri) dan gambar (maksimal 10 gambar / 20 MB),
  hilang saat wiios keluar. Item yang tidak disematkan dibuang setelah batas waktu (bawaan 30 menit) dan saat Windows
  dikunci. Dilewati: isi yang ditandai "jangan pantau" oleh app, isi dari pengelola sandi (KeePass, 1Password, Bitwarden,
  dan sejenisnya, bisa ditambah di Pengaturan), dan teks yang mirip token atau kunci rahasia. Bisa dimatikan total.
- **Pemilih warna** (ketik "warna"): hanya blok 11 x 11 piksel di bawah kursor yang dibaca selama pemilih terbuka. Tidak ada
  gambar layar yang disimpan.
- **Pratinjau jendela** (Mission Control, pengalih jendela, Dock): gambar jendela hanya ditampilkan di jendela wiios sendiri
  lewat DWM, tidak disimpan.
- **Rak otomatis (Tote)**: nama dan ukuran berkas baru di folder Unduhan dan `Pictures\Screenshots` (bukan isinya).
- **Crop & Lock**: gambar potongan jendela hanya tampil di jendela mini wiios (DWM), tidak disimpan.
- **Bluetooth**: nama perangkat terpasang, status sambung, dan baterai (bila ada), hanya di memori dan di layar.
- **Intip Caps/Num Lock** (opsional): hanya status nyala/mati dua tombol itu yang dibaca, tidak disimpan.
- **Tata jendela**: posisi dan ukuran lama jendela, agar bisa dikembalikan.
- **Daftar volume per app dan monitor eksternal**: nama app yang sedang bersuara dan nilai kecerahan monitor, hanya selama
  Pusat Kontrol terbuka.
- **Potret efek tutup jendela** (bila "Animasi jendela" menyala): wiios menyimpan satu gambar kecil jendela aktif
  (maks 1024x640) di RAM untuk animasi saat jendela itu ditutup, diganti saat jendela aktif berganti. Tidak diambil dari
  proses admin, jendela yang menolak direkam, game, atau layar penuh.
- **Data lagu** di notch (judul, artis, sampul) dibaca dari kontrol media Windows dan tidak disimpan.

## Panel wiios dan tangkap layar

Secara bawaan pencarian (termasuk clipboard), notch, dan jendela wiios yang memuat isi pribadi disembunyikan dari tangkap layar
dan screen share (opsi di Pengaturan > Fokus & daya). Bila Windows menolaknya, wiios memberi tahu sekali.

## Saat melapor bug

Periksa isi `error.log`, `note.txt`, `shelf.txt`, dan `usage.txt` sebelum melampirkannya. File itu bisa memuat
nama akun Windows, path folder pribadi, atau catatanmu.
