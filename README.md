# wiios

Menu bar atas + dock bawah ala macOS untuk Windows 11. Ringan, tanpa install, tanpa hak admin.

- **Hanya tampilan.** Tidak menyuntik kode ke `explorer.exe` atau proses lain, tidak menyentuh pengaturan keamanan.
  Dock dan menu bar adalah jendela biasa yang didaftarkan sebagai *AppBar* (cara resmi Windows untuk "taskbar kedua").
- **Tanpa dependensi.** Dibangun dengan compiler C# bawaan Windows (.NET Framework 4.8), hasilnya satu file `bin\wiios.exe`.

## Unduh dan pasang (pengguna)

1. Unduh `wiios-<versi>-x64.zip` dan `.sha256`-nya dari halaman **Releases** repo ini, lalu cocokkan SHA256
   (lihat [INSTALL.md](INSTALL.md)).
2. Ekstrak, jalankan `wiios.exe`, ikuti panduan singkat.
3. Di kartu terakhir pilih **Pasang & jalankan saat login**: wiios menyalin dirinya ke `%LOCALAPPDATA%\Programs\wiios`
   (folder yang hanya bisa diubah akunmu, tanpa admin) dan entri login menunjuk ke sana. Bisa juga lewat
   Pengaturan > Tentang > Pasang di folder aman, atau `wiios.exe --install`.
4. Mencabut: Pengaturan > Tentang > Hapus pemasangan (atau `wiios.exe --uninstall`). Pengaturan di `%APPDATA%\wiios` tidak dihapus.

Keamanan dan privasi: [SECURITY.md](SECURITY.md), [PRIVACY.md](PRIVACY.md).

## Menjalankan dari sumber

```powershell
.\build.ps1
.\bin\wiios.exe
```

## Fitur

**Menu bar:** logo Windows (Tentang PC, Pengaturan, Task Manager, sembunyikan taskbar, jalan saat login,
edit Dock, Sleep/Restart/Matikan, Kunci, Keluar) · nama aplikasi aktif (sembunyikan / perbesar / tutup) ·
cari (Win+S) · Wi-Fi & kontrol cepat (Win+A) · baterai · jam (Win+N).

**Dock:** aplikasi yang di-pin + yang sedang berjalan (titik di bawah ikon), efek zoom, label nama,
Tempat Sampah. Klik = buka / pindah ke jendela / minimize. Klik kanan = daftar jendela, jendela baru,
pin / lepas pin, keluar.

Bar dan dock otomatis bersembunyi saat ada aplikasi layar penuh (video, game).

**Baru di 1.4** (analisis keamanan di [docs/keamanan](docs/keamanan)):
- **Crop & Lock:** ketik crop di pencarian, seret kotak di layar, dan potongan jendela lain tampil sebagai jendela mini yang hidup.
- **Bluetooth** di Pusat Kontrol (tombol radio dan daftar perangkat terpasang, baterai bila tersedia) serta intip notch saat headset tersambung dan saat mode pesawat berubah.
- **Intip Caps Lock dan Num Lock** di notch (opt-in, bawaan mati).
- **Gaya menu bar:** Kaca (bawaan), Transparan, atau Mengambang (Pengaturan > Tampilan bar).

**Baru di 1.3** (analisis keamanan di [docs/keamanan](docs/keamanan)):
- **Panel wiios tidak tampil di tangkap layar dan screen share** (pencarian, clipboard, notch). Bisa dimatikan.
- **Jaga layar menyala lebih pintar:** aturan jam harian, selama app tertentu berjalan, dan saat charger dicolok, di Pengaturan > Fokus & daya.
- **Tata beberapa jendela:** ketik tata jendela di pencarian (dua kolom, tiga, empat, kembalikan ukuran sebelumnya).
- **Zona snap:** seret jendela sambil menahan Shift, lepas di tepi atau pojok layar.
- **Tote:** unduhan dan screenshot terbaru masuk rak notch otomatis, dan unduhan yang berjalan tampil di notch.
- **Alat bantu:** pemilih warna (ketik warna), file baru dari templat (ketik baru), jam dunia dan nomor minggu di menu jam.
- **Pengalih jendela** (Ctrl + Alt + W): pratinjau semua jendela dengan kotak cari.

**Baru di 1.2** (analisis keamanan tiap fitur ada di [docs/keamanan](docs/keamanan)):
- **Mode senyap otomatis:** saat app layar penuh, game, presentasi, atau Jangan ganggu aktif, notch tidak mengintip, ikon Dock tidak memantul, gelombang dan efek jendela berhenti, dan hook mouse tidak dipasang. Saat Penghemat baterai Windows menyala, zoom Dock, genie, dan gelombang notch dimatikan sementara. Hanya membaca status Windows.
- **Kecerahan monitor eksternal (DDC/CI):** slider per monitor di Pusat Kontrol, opsi samakan semua monitor, kontras opsional. Hanya kode VCP 0x10 dan 0x12 yang pernah ditulis.
- **Riwayat clipboard 2.0:** sematkan item, tempel sebagai teks biasa (Alt+Enter), gambar (maks 10 / 20 MB), app yang dikecualikan, hapus otomatis setelah batas waktu dan saat Windows dikunci. Hanya di memori; format "jangan pantau" dan teks yang mirip token rahasia dilewati.
- **Volume per app** di Pusat Kontrol: slider dan tombol bisu untuk app yang sedang bersuara (Core Audio resmi).
- **Mission Control:** Ctrl + Alt + Bawah (semua jendela) atau Ctrl + Alt + Shift + Bawah (app aktif), atau lewat sudut layar. Klik untuk pindah, Esc untuk menutup.
- Halaman Pengaturan baru: Fokus & daya, Mission Control, Clipboard, Layar & suara. Semua fitur bisa dimatikan.

**Baru di 1.1:**
- Notch dirombak total. Animasi kini mengikuti refresh layar (bukan timer 15 ms) dan memakai gerak pegas yang tetap
  mulus saat kursor bolak-balik di tengah animasi. Hanya bagian notch yang berubah yang digambar ulang, jadi lebih ringan.
- Tampilan baru: warna notch mengikuti sampul album (cahaya lembut di belakang sampul, garis tepi berwarna),
  gelombang musik berwarna, sampul album "terbang" antara notch kecil dan lebar, tab dengan penanda yang meluncur,
  bar progres yang bisa diseret (Shift+scroll = maju/mundur 10 detik), tombol putar putih, dan efek tekan di semua tombol.
- Intip baru: volume/kecerahan dengan bar tipis, timer selesai, mengisi daya, baterai lemah 20% / 10%, dan area taruh file.
- Hemat daya: gelombang berhenti saat layar mati atau terkunci, dan saat pakai baterai hanya bergerak bila notch disorot.

**Baru di 1.0:**
- Pratinjau jendela di Dock: diamkan kursor di ikon app yang terbuka untuk melihat jendelanya secara langsung.
  Klik pratinjau = pindah ke jendela itu, × atau klik tengah = tutup. (Pengaturan > Dock > Pratinjau jendela, bawaan nyala.)
- Menu bar dan Dock di semua monitor (Pengaturan > Dock > Di semua monitor, bawaan mati). Tiap Dock menandai app yang
  jendelanya ada di monitor itu, dan layar penuh di satu monitor hanya menyembunyikan bar & Dock monitor itu.
- Ikon tray di menu bar (Pengaturan > Menu bar, eksperimen, bawaan mati): saat taskbar disembunyikan, ikon Discord, Laragon, dll.
  tampil langsung di menu bar; klik, klik kanan, dan klik ganda diteruskan ke app-nya. Ikon sistem Windows 11
  (volume, jaringan, baterai) memang bukan ikon tray, jadi tidak ikut.
- Notch: panel lengkap dengan tab Musik, Kalender, Catatan, Pintasan (dan Rak saat ada file). Catatan tersimpan otomatis
  di `%APPDATA%\wiios\note.txt`. Pintasan: tangkap layar, kunci layar, jaga layar menyala, bisukan suara/mikrofon,
  timer fokus, stopwatch, riwayat clipboard, desktop, Pengaturan. (Pengaturan > Notch > Panel lengkap.)
- Panduan singkat saat pertama dibuka, serta ekspor/impor preset (lihat di bawah).
- Paket rilis untuk winget: `release.ps1` dan folder `winget\` (tidak ada yang dikirim otomatis).

**Autostart (perbaikan):** "Jalankan wiios saat login" kini memasang dua hal: entri Run (cadangan) dan satu tugas Task Scheduler
"saat login" milik akunmu sendiri (hak terbatas, tanpa admin) yang menjalankan `wiios.exe --autostart` seketika. Entri Run saja
membuat wiios baru jalan setelah semua program startup lain selesai (di laptop dengan program pabrikan yang lambat bisa 90 detik)
dan pernah terlewati sama sekali. Mematikan opsi itu menghapus keduanya. `--autostart` menunggu taskbar Explorer siap dulu.

**Baru di 0.9:**
- Pengaturan kini benar-benar langsung berlaku: perintah dikirim ke jendela penerima wiios (sebelumnya pesan siaran tidak sampai,
  jadi perubahan baru terasa setelah restart). Dock muncul sebentar saat diatur, walau tertutup jendela, dan memperagakan pembesaran.
- "Edit daftar…" kini pop-up: seret untuk mengurutkan, hapus, tambah app dari daftar terpasang. Dock berubah saat itu juga.
- Notch: buka dengan kursor atau klik, rak file (seret file ke notch, seret keluar saat perlu), titik oranye/hijau saat mikrofon/kamera
  dipakai, intip baterai saat charger dicolok, scroll = volume, klik progres = lompat posisi lagu, gerak pegas yang lebih hidup.
- Animasi jendela ke Dock (Pengaturan > Dock, bawaan mati): jendela mengecil ke ikonnya saat di-minimize. Animasi minimize Windows
  dimatikan selama fitur ini menyala dan dikembalikan saat dimatikan atau saat wiios keluar.
- Pencarian: ketik "clip" untuk riwayat clipboard (teks saja, hanya di memori, isi dari pengelola sandi dilewati).
- Pusat Kontrol: Jaga layar menyala (30 mnt, 1 jam, 2 jam, terus).
- Alt+` pindah antar jendela dari app yang sama.

**Baru di 0.8:**
- Logo wiios (notch, "w" bergelombang, dan dock dalam satu ikon), ditanam di `wiios.exe` dan jendela Pengaturan. Sumbernya `src\Logo.cs` (vektor); `wiios.ico` dibuat ulang oleh build bila dihapus.
- Notch menampilkan level volume dan kecerahan saat diubah (tidak saat layar penuh). Flyout bawaan Windows tetap muncul.
- Klik kanan notch > Sumber lagu: pilih pemutar bila ada beberapa yang aktif, atau Otomatis.
- Notch bisa mengikuti monitor tempat jendela aktif berada (Pengaturan > Notch, bawaan mati).
- Pengaturan punya kotak cari (Ctrl+F).
- Dock: ikon memantul saat app sedang dibuka, dan titik di bawah ikon menunjukkan jumlah jendela (sampai 3).

**Baru di 0.7:**
- Notch kini benar-benar membaca kontrol media Windows. Di 0.6 build diam-diam jatuh ke mode cadangan, sehingga notch kosong saat lagu diputar.
- Notch tidak lagi berkedip saat ganti lagu, tidak menyisakan kapsul kosong, dan timer fokus tidak berbunyi di tengah game.
- Pengaturan: halaman Notch baru (lama tampil saat dijeda, intip lagu baru, gelombang animasi). Slider langsung berlaku saat digeser.
  Halaman bisa di-scroll, toggle dan pilihan beranimasi, dan perubahan dari menu tidak lagi tertimpa.
- Animasi pencarian, bar, Dock, dan folder berbasis waktu, jadi tetap halus saat komputer sibuk.
- Slider kecerahan tidak hilang permanen karena gangguan sesaat, dan ikon app yang gagal dimuat dicoba lagi.

**Baru di 0.6:**
- Notch dirancang ulang. Lagu kini dibaca lewat kontrol media Windows (yang sama dengan panel media di Quick Settings),
  jadi Spotify, YouTube di Chrome/Edge/Firefox, Apple Music, Media Player, VLC, dll. terdeteksi lengkap dengan sampul album,
  progres, dan status putar/jeda. `build.ps1` menulis mode yang dipakai di baris terakhir
  ("deteksi lagu: kontrol media Windows"). Bila PC tidak bisa membangun mode itu, otomatis memakai cadangan (judul jendela).
- Notch **menghilang sendiri** saat tidak dipakai: tidak ada lagu, atau lagu dijeda lebih dari 30 detik.
  Saat lagu baru mulai, notch mengintip sebentar (judul + sampul) lalu mengecil.
  Arahkan kursor ke notch = terbuka lebar (kontrol lagu, progres, tombol buka pemutar); kursor pergi = mengecil lagi.
  Klik tengah = putar/jeda. Klik kanan = sembunyikan 1 jam / hentikan timer.
- Saat notch tersembunyi, tahan kursor di tepi atas tengah layar sebentar untuk membuka timer fokus (5/15/25/45/60 menit).
- Dock: tampilan baru (lebih pekat, bayangan lembut, kilap tipis), tidak lagi turun saat menu atau folder dari Dock masih terbuka.
- Perbaikan: daftar Dock tidak lagi bisa tertimpa saat file sedang dikunci antivirus/OneDrive, panel lebih andal
  tertutup saat klik di luar, folder yang baru diganti nama tidak terbuka lagi saat ikonnya diklik, dan lainnya.

**Baru di 0.5:**
- Notch di tengah atas (versi awal; diganti di 0.6).
- Klik kanan bagian kosong Dock: Tambah app ke Dock, Folder baru, atur sembunyi Dock.
  Di pencarian, Ctrl+Enter menyimpan app terpilih ke Dock.
- Animasi Dock lebih halus (berbasis waktu, tidak tersendat saat komputer sibuk).

**Baru di 0.4:**
- Geser ikon di Dock ke kiri/kanan untuk mengubah urutan (tersimpan otomatis).
- Klik tengah ikon Dock = buka jendela baru app itu.
- Pencarian juga menemukan jendela yang sedang terbuka (judul tab, dokumen); Enter = pindah ke sana.
- Sudut layar (hot corners): dorong kursor ke pojok kiri/kanan atas untuk Task View, Desktop, atau Cari.
  Atur di Pengaturan wiios → Menu bar (bawaan: mati).
- Scroll di atas slider volume/kecerahan di panel Wi-Fi untuk mengatur 5% per langkah.

**Panel & menu:** Pusat Kontrol (Wi-Fi), folder Dock, pencarian, dan semua menu tertutup saat klik di luar,
saat menekan Esc, atau saat ikon pembukanya diklik lagi.

**Pengaturan wiios:** menu logo → "Pengaturan wiios…". Klik kartu atau tombolnya; perubahan langsung tersimpan.
Kalau wiios sedang tidak berjalan, ada tombol "Jalankan wiios" di atas.

## Pengaturan

Semua disimpan di `%APPDATA%\wiios\`:

- `pins.txt`: daftar aplikasi di Dock (path `.exe` atau `aumid:ID`, satu per baris).
- `settings.ini`: `iconSize` (24–128, bawaan 48), `magnify` (1.0–3.0, bawaan 1.7), `hideTaskbar`.

## Folder hilang dari Dock?

Folder wiios disimpan di `%APPDATA%\wiios\folders` dan tidak ikut terhapus saat ikonnya hilang dari Dock.
Pasang lagi lewat menu logo → Dock & desktop → "Tampilkan semua folder di Dock",
atau Pengaturan wiios → Folder & Desktop → "Tampilkan folder".

## Mengembalikan taskbar

Taskbar dikembalikan otomatis saat keluar lewat menu "Keluar dari wiios".
Kalau wiios ditutup paksa, jalankan:

```powershell
.\bin\wiios.exe --restore
```

## Batasan versi ini

- Notch, animasi jendela ke Dock, dan Rapikan Desktop hanya di monitor utama.
- Ikon tray di menu bar masih eksperimen. Bila ada ikon yang tidak bereaksi, matikan lagi; tombol ⌃ tetap bisa
  memunculkan taskbar sebentar.
- Ikon hanya bisa digeser di antara app yang di-pin (bukan app yang sedang berjalan saja).
- Notch mode cadangan (judul jendela) hanya mengenali Spotify desktop dan tab YouTube/YouTube Music/SoundCloud yang
  sedang aktif, dan tidak tahu lagu dijeda atau tidak (notch menghilang 30 detik setelah judul berganti).

## Panduan singkat dan preset

- Saat pertama dijalankan, wiios menampilkan panduan singkat (menu bar, Dock, notch, Rapikan Desktop, Pengaturan).
  Esc atau "Lewati" untuk menutup. Buka lagi lewat Pengaturan wiios > Tentang > "Tampilkan lagi".
- Pengaturan wiios > Cadangan: **Ekspor preset…** menyimpan pengaturan tampilan dan daftar Dock ke file `.wiios`,
  **Impor preset…** memakainya lagi (di PC ini atau PC lain). Sebelum impor, isi yang akan berubah ditampilkan dulu dan
  `settings.ini` / `pins.txt` lama dicadangkan sebagai `*.before-import` di `%APPDATA%\wiios`.
  Yang tidak ikut: status mesin (taskbar asli, animasi asli), isi folder Dock (hanya namanya; di PC lain folder yang belum
  ada dilewati), dan shortcut salinan wiios (diganti dengan app tujuannya bila bisa). Pin yang tidak ada di PC tujuan dilewati.

## Rilis & winget

`.\release.ps1` membangun wiios lalu membuat `dist\wiios-<versi>-x64.zip` dan `dist\wiios-<versi>-x64.zip.sha256`.
Isi zip: `wiios.exe`, `wiios.exe.config`, `BACA-SAYA.txt`, `INSTALL.md`, dan `LICENSE`. Versi diambil dari
`src\Version.cs`. Rilis dibatalkan bila build jatuh ke mode cadangan (tanpa deteksi lagu); `-AllowFallback` hanya untuk uji lokal.

GitHub: push tag `v<versi>` (mis. `v1.1.0`) menjalankan `.github\workflows\release.yml` di runner Windows milik GitHub:
build dari sumber lewat `release.ps1`, lalu zip + `.sha256` diunggah ke Release tag itu. Hanya memakai `GITHUB_TOKEN` bawaan,
tanpa secret lain dan tanpa layanan pihak ketiga. Langkah winget ada di `winget\README.md` (tidak ada yang dikirim otomatis).

**Lisensi:** MIT (lihat berkas `LICENSE`).
