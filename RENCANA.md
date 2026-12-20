# Rencana induk wiios

Disusun Bos dari hasil desainer dan engineer, 19 Des 2026. Menunggu persetujuan CEO.

**Visi:** Windows terasa seperti Mac, ringan, dan bisa diatur semua. Yang diubah hanya tampilan; keamanan dan sistem Windows tidak disentuh.
**Batas RAM:** paling banyak 45 MB saat diam. Fitur tambahan hanya memakai RAM saat dibuka.

## Status permintaan CEO

| # | Permintaan | Status |
|---|---|---|
| 1 | Search & Wi-Fi di atas | Search **selesai**. Wi-Fi: Pusat Kontrol sendiri dari kanan atas di Tahap 2 (dimajukan). Menu baterai ala Mac di Tahap 0 |
| 2 | Dock berisi pin taskbar | **Selesai** |
| 3 | Tampilan saat buka aplikasi | Tahap 0 |
| 4 | Tim agent + Bos | **Selesai** |
| 5 | Notch, fitur kerja, RAM/CPU minimal | CPU diam ≈ 0: Tahap 0. Notch & mode kerja: Tahap 4 |
| 6 | Animasi ala Mac | Panel wiios: Tahap 1–4. Mengecil ke Dock: Tahap 5 (prototipe) |
| 7 | Folder ala HP | Tahap 1 |
| 8 | Integrasi Start Windows | Tahap 2 (menu) + Tahap 3 (Launchpad) |
| 9 | Nama wiios | **Selesai** |
| 10 | Bisa mengatur semuanya | Tahap 2 (app Pengaturan), halaman bertambah tiap tahap |
| 11 | Laporan lengkap perubahan | Ringkas tiap tahap, lengkap setelah Tahap 5 |

## Tahapan

**Tahap 0: Perbaikan dasar.** Jendela penuh layar pas ke menu bar dan Dock tanpa pita wallpaper. Menu bar solid saat ada jendela penuh layar. *(Masukan CEO 19 Des)* Klik baterai membuka **menu baterai** kecil ala Mac tepat di bawah ikonnya, bukan lagi langsung ke Pengaturan. Isinya: persen, status mengisi/sisa waktu, Penghemat baterai, dan "Pengaturan Baterai…" di baris terakhir. Sisa bug E3, E4, E5, E8, E9, E10. Timer diganti event dan jam per menit, sehingga CPU diam ≈ 0. `gcConcurrent=false`. RAM ±36–38 MB.
*Bukti:* screenshot, RAM setelah 10 menit diam, CPU 0% selama 60 detik, taskbar pulih setelah ditutup paksa.

**Tahap 1: Folder Dock, Rapikan Desktop, tray.**
- Folder Dock berupa ikon kisi 3×3. Popover 4 kolom terbuka dengan animasi pegas, nama bisa diganti. Isi lewat klik kanan "Pindahkan ke folder" atau seret dari Explorer. Folder disimpan di `%APPDATA%\wiios\folders\<nama>`.
- "Rapikan Desktop" menampilkan pratinjau kelompok (Game, Dev, Riset, Kreator & Sosial). Hasilnya jadi folder wiios, ada tombol "Kembalikan desktop", dan Public Desktop dilewati.
- Tombol ⌃ memunculkan taskbar sementara untuk tray.
- RAM ±38–39 MB.

**Tahap 2: Pusat Kontrol + Pengaturan + fitur Windows.**
- *(Dimajukan dari Tahap 4 atas masukan CEO 19 Des: panel Wi-Fi Windows masih muncul di bawah.)* **Pusat Kontrol milik wiios** turun dari kanan atas, tepat di bawah ikon Wi-Fi. Isinya:
  - Wi-Fi: daftar jaringan dan sambung lewat Native WiFi API; kelayakannya dicek engineer dulu.
  - Bluetooth.
  - Volume dan kecerahan.
  - Pemutar musik.
  - Tombol "Pengaturan cepat Windows" sebagai cadangan.
  - Win+A tidak dipakai lagi dari ikon Wi-Fi.
- App Pengaturan dengan sidebar ala macOS. Berjalan sebagai proses terpisah `wiios.exe --settings`, langsung berlaku, ada cadangan `.bak`. Halaman pertama: Dock, Menu bar, Startup & Taskbar, Folder & Desktop.
- Menu logo: Widgets, Screenshot, Game bar, Task View, Pengaturan Windows.
- Menu nama app: Snap, Clipboard, Emoji.
- Pencarian menerima perintah dan menampilkan file terbaru.
- RAM wiios tetap ±38–39 MB (Pengaturan 15–22 MB hanya saat terbuka).

**Tahap 3: Launchpad.** Panel tengah: cari, kisi app + folder, Terbaru, Phone Link, Start Windows, daya. Dibuka lewat Dock atau Win+Alt+L, fade + skala 180 ms. +3–6 MB hanya saat terbuka.

**Tahap 4: Notch, Pusat Kontrol, Mode kerja.**
- Notch: musik (GSMTC), scroll volume, timer fokus, catatan cepat.
- Kalender mini saat jam diklik (Pusat Kontrol sudah dibangun di Tahap 2).
- Mode Kerja/Main, Dock sembunyi pintar, ikon memantul, jaga layar menyala, hot corner (mati sejak awal).
- RAM diam ±40–42 MB.

**Tahap 5: Efek mengecil ke Dock.** Prototipe 2–3 hari memakai overlay DWM thumbnail. Butuh izin mematikan animasi minimize Windows sementara. Dibatalkan kalau tidak mulus.

## Log kemajuan

- **Rilis GitHub + pemasangan aman (20 Des, disetujui CEO):** `src\Install.cs` memasang wiios ke
  `%LOCALAPPDATA%\Programs\wiios` tanpa admin (salin atomik + cek SHA256, izin tulis hanya akun/SYSTEM/Administrators,
  tolak junction), entri Run + tugas login diarahkan ke salinan terpasang, shortcut menu Start. `--install`, `--uninstall`
  (hapus folder lewat skrip cmd tertunda di %TEMP%, path divalidasi ketat), `--relaunch`. Kartu baru di panduan pertama dan
  Pengaturan > Tentang. Paket rilis: zip + `.sha256`, workflow tag `v*` (build di runner, Release draft, hanya
  GITHUB_TOKEN, gagal bila build jatuh ke mode cadangan). SECURITY/PRIVACY/INSTALL, .gitignore, templat issue.
  Lisensi: MIT (berkas LICENSE). Biaya RAM/CPU saat berjalan: nol (kode hanya jalan saat diklik).

- **1.1 (19 Des):** notch dirombak (desain dari riset Dynamic Island, boring.notch, NotchNook, Alcove; mesin animasi baru
  DwmFlush + pegas + update sebagian). Diperiksa lewat 27 gambar pratinjau (dirender di Linux dengan font pengganti) dan
  satu review kode (8 temuan, semua diperbaiki). Belum dijalankan di Windows.

- **1.0 (19 Des), dikerjakan terpisah dari 0.9:** semua usulan riset 0.9 dibuat. Pratinjau jendela di Dock (DWM thumbnail),
  menu bar + Dock di semua monitor (bawaan mati), ikon tray di menu bar lewat jendela Shell_TrayWnd tiruan di thread sendiri
  yang meneruskan semua pesan ke Explorer (eksperimen, bawaan mati), panduan pertama + ekspor/impor preset, paket winget.
  Notch: panel lengkap (Musik, Kalender, Catatan, Pintasan, stopwatch). Dikerjakan 5 agen paralel, direview 2 agen,
  14 temuan diperbaiki 3 agen. Hanya lolos kompilasi (C# 5 tanpa WINRT dan dengan WINRT); belum dijalankan di Windows.

- **0.7, gabungan 0.6 + perbaikan (19 Des):**
  - 0.6 (dikembangkan terpisah: notch, media, Dock baru) jadi dasar di folder ini; tidak ada fitur versi lama yang hilang.
  - Notch kosong: build gagal di mode kontrol media Windows tanpa Windows SDK. MediaSmtc ditulis ulang tanpa await; diuji, judul + sampul tampil.
  - Audit engineer (19 temuan) dan riset desainer dikerjakan: notch, Pengaturan langsung berlaku + halaman Notch, animasi berbasis waktu.
  - CPU diam 0 ms/20 dtk. RAM WS 81,5 MB (private 41 MB), setara 0.6 (78,8 MB), naik dari 36,7 MB di versi lama karena fitur notch/media.
  - Keamanan lulus: Defender, Tamper, UAC utuh; 0 port; tidak elevated.
  - Catatan risiko 26H2: ikon desktop memakai WM_COMMAND 0x7402 (ID internal Explorer) dan tema gelap memakai API tak terdokumentasi.

- **Tahap 0, selesai (19 Des):**
  - Dock sembunyi pintar dan jendela penuh tanpa pita wallpaper.
  - Menu bar solid saat ada jendela maximize.
  - Menu baterai.
  - CPU diam 0 ms/60 dtk, RAM 36,7 MB.
  - Cek keamanan lulus.
  - Batasan: taskbar tidak pulih bila wiios ditutup paksa (solusi di revisi akhir).
- **Tahap 1, selesai dibangun (19 Des):**
  - Tombol tray ⌃: diuji, taskbar muncul lalu hilang lagi sendiri.
  - Folder Dock: ikon kisi, popover beranimasi, ganti nama, pindahkan ke folder, bubarkan, keluarkan, seret dari Explorer. Popover diuji.
  - Rapikan Desktop: panel pratinjau digambar sendiri. Shortcut pribadi dipindah, shortcut publik disalin tanpa admin, ikon desktop bisa disembunyikan, dan "Kembalikan desktop" tersedia. Pratinjau diuji; pemindahan sungguhan menunggu CEO menekan "Rapikan".
  - Perbaikan yang ditemukan saat uji: Dock naik-turun di tepi layar, fokus panel saat dibuka dari Dock, item menu tidak bereaksi.
  - Dipindah ke akhir (bersama revisi): lapisan folder langsung di desktop (WorkerW) dan judul app klasik disembunyikan.

- **Tahap 2, selesai dibangun (19 Des):**
  - Fitur Windows di menu logo dan menu nama app (tata jendela, Snap, clipboard, emoji, daftar jendela).
  - Pintasan Ctrl+Alt+panah.
  - Pencarian menerima perintah dan menampilkan file terbaru.
  - Pusat Kontrol: Wi-Fi, volume, kecerahan. Diuji di layar.
  - Aplikasi Pengaturan sebagai proses terpisah, berlaku langsung. Diuji dengan ukuran ikon 48 → 56 → 48.
  - CPU diam 0 ms, RAM 36,7 MB, keamanan lulus.
  - Bug diperbaiki: status auto-hide taskbar asli bisa tercatat salah setelah restart cepat; sekarang dicatat sekali dan tidak pernah ditimpa.
  - Belum: verifikasi Bos dan uji klik menu nama app dan perintah pencarian (ditunda karena kuota pemakaian CEO hampir habis).
  - Musik dan Bluetooth digabung ke Tahap 4 (notch, API media yang sama).

## Keputusan tim (oleh Bos)

- Folder disimpan sebagai folder fisik berisi `.lnk` (versi engineer).
- Hasil Rapikan Desktop langsung jadi folder wiios.
- Pengaturan berjalan sebagai proses terpisah.
- Logo tetap menu sistem, Launchpad punya tombol sendiri, tombol Win tetap membuka Start asli.
- Hot corner mati sejak awal.
- `TaskbarAl` tidak diubah.

## Prinsip keamanan (wajib, disetujui CEO 19 Des)

CEO mengizinkan item yang tadinya "tidak bisa" untuk dikerjakan, dengan syarat keamanan Windows tidak diganti
atau dilemahkan dan tetap aman dari serangan luar. Aturan ini berlaku untuk semua tahap:

1. **Tidak pernah disentuh:** Defender (antivirus & real-time), SmartScreen, Firewall, level UAC,
   Core isolation / Memory integrity (HVCI), Secure Boot, Windows Update, dan enforcement tanda tangan driver
   (tanpa test-signing). Tidak ada driver.
2. **Proses sistem terlarang:** tidak ada kode yang masuk ke dwm.exe, csrss, lsass, winlogon, services,
   atau proses yang berjalan sebagai SYSTEM/admin.
3. **wiios selalu berjalan sebagai user biasa** (asInvoker). Kalau ada aksi yang butuh admin, aksinya sekali jalan
   lewat dialog UAC yang kamu setujui sendiri, lalu selesai. wiios tidak pernah menetap sebagai admin.
4. **Tanpa pintu dari luar:**
   - Tidak membuka port jaringan dan tidak punya akses jarak jauh.
   - Tidak mengunduh atau menjalankan kode otomatis. Update wiios hanya manual.
   - Komunikasi antar-proses wiios hanya lewat pesan jendela lokal, dan pengirimnya dicek harus wiios.exe yang sama.
5. **File konfigurasi diperlakukan sebagai input tak tepercaya:** parser ketat, dan tidak ada perintah sembarang
   yang dijalankan dari konfigurasi.
6. **Modul "wiios Plus" (opsional, mati secara bawaan) memakai Windhawk.** Windhawk adalah mesin mod
   open-source yang sudah mapan, dipakai supaya kita tidak menulis injektor sendiri.
   - Daftar proses diset `*` (semua dikecualikan), lalu hanya proses tampilan milik user yang dibuka:
     explorer.exe, StartMenuExperienceHost.exe, ShellExperienceHost.exe, SearchHost.exe.
   - **Game tidak pernah disentuh**, supaya aman dari anti-cheat (Roblox, HoYoverse, Steam).
   - Versi mod dikunci ke versi yang sudah dibaca kodenya oleh engineer.
   - Satu tombol "Matikan wiios Plus" mengembalikan semuanya.
   - Biaya: Windhawk punya proses latar sendiri, jadi menambah RAM di luar wiios. Angkanya diukur engineer
     saat prototipe, lalu dilaporkan sebelum kamu memutuskan memakainya.
7. **Cek keamanan di akhir setiap tahap** (dilakukan Bos):
   - Defender dan real-time aktif.
   - UAC tidak berubah.
   - Tidak ada proses wiios yang berjalan sebagai admin.
   - Tidak ada port yang listening (`netstat`).
   - Daftar pengecualian Windhawk benar.

## Item yang tadinya "tidak bisa": rencana dengan jalur aman

| Item | Jalur yang dipakai | Dampak keamanan | Tahap |
|---|---|---|---|
| **Start, Search, Notifikasi, Quick Settings muncul dari atas** | wiios Plus: mod Windhawk *Shell Flyout Positions* (memindah posisi Start, Notification Center, Action Center) dan, bila perlu, *Taskbar on top*. Khusus panel Search belum terbukti, jadi engineer menguji dulu di build 26300. | Tidak melemahkan apa pun. Kode hanya masuk ke proses tampilan milik user. Risikonya stabilitas setelah update Windows; kalau rusak, matikan modul dan Windows kembali normal. | 2 (prototipe), sebelum Pusat Kontrol |
| **Membaca pin Start menu** | Utama: perintah resmi Windows `Export-StartLayout` (ekspor pin ke JSON, hanya baca), diuji dulu oleh engineer. Cadangan: start2.bin hanya baca, dan kalau formatnya tidak terbaca, fitur diam saja. | Nol. Hanya membaca file milik user sendiri. | 3 (Launchpad) |
| **Header aplikasi menyatu dengan menu bar** | Untuk app Win32 klasik: saat di-maximize, baris judulnya disembunyikan lewat gaya jendela (tanpa injeksi). Opt-in per app, dan dikembalikan saat restore atau saat wiios keluar. App dengan judul gambar sendiri (Chrome, Claude, VS Code, Discord) tidak bisa diubah dari luar. Gantinya, VS Code bisa diatur lewat opsinya sendiri (`window.titleBarStyle`), sisanya cukup menu bar solid. | Nol | 0–1 |
| **Animasi buka/tutup/minimize jendela app lain ala Mac** | Overlay gambar langsung jendela (DWM thumbnail) beranimasi dari/ke ikon Dock. Animasi bawaan Windows dimatikan sementara (dikembalikan saat keluar). Untuk jendela baru: jendela disembunyikan sesaat (alpha 0, tanpa injeksi) selama animasi, lalu ditampilkan. **Injeksi ke dwm.exe ditolak** (proses sistem). | Nol | 5 (prototipe) |
| **Folder ala HP digambar langsung di desktop** | Lapisan desktop wiios yang ditempel di belakang ikon (teknik WorkerW, dipakai juga oleh Lively Wallpaper), plus ikon asli disembunyikan. Folder bisa dibuka-tutup dengan animasi di desktop. Kalau tekniknya rusak setelah update, otomatis jatuh ke folder Dock. | Nol. Hanya pesan jendela ke Explorer, tanpa injeksi. | 1 (setelah folder Dock) |
| **Memindah 7 shortcut di Public Desktop** | Sekali jalan: tombol "Rapikan juga shortcut publik" memunculkan dialog UAC, kamu klik Ya, file dipindah, lalu selesai. Undo juga lewat UAC. Catatan: shortcut publik juga terlihat oleh akun Windows lain di PC ini. | Nol. UAC tetap berjalan normal dan wiios tidak menetap sebagai admin. | 1 |

**Satu-satunya yang tetap ditolak:** apa pun yang butuh masuk ke proses sistem (dwm.exe dan sejenisnya),
mematikan fitur keamanan, atau memasang driver. Ini melanggar syarat keamanan CEO.

## Keputusan CEO (menunggu)

1. **Rapikan Desktop:** pindahkan shortcut ke folder wiios (bisa dikembalikan), atau hanya ditampilkan? Ikon desktop disembunyikan? Saran: pindahkan + sembunyikan.
2. **Dock:** selalu terlihat, atau sembunyi pintar? Saran: sembunyi pintar.
3. **Notch saat tidak dipakai:** hilang, atau pil kecil? Saran: pil hanya saat musik diputar.
4. **Efek mengecil ke Dock:** izinkan mematikan animasi minimize Windows sementara? Saran: izinkan untuk prototipe.
