# Roadmap fitur wiios (setelah 1.2.0)

Catatan awal, belum ada perubahan kode. Dibuat dari pembacaan kode wiios 1.2.0 dan aturan di RENCANA.md bagian "Prinsip keamanan". Perkiraan RAM/CPU adalah **estimasi dari membaca kode, belum diukur**. Ukuran usaha: S (di bawah setengah hari), M (1 sampai 2 hari), L (lebih dari 2 hari).

Lima fitur prioritas (mode senyap, DDC, clipboard 2.0, volume per app, Mission Control) sudah dikerjakan di 1.2.0 dan tidak diulang di sini.

## Ringkasan

| # | Fitur | Usaha | Status |
|---|---|---|---|
| 1 | Panel wiios disembunyikan dari tangkap layar | S | Selesai di 1.3.0 (perlu uji manual) |
| 2 | Jaga layar menyala lebih pintar | M | Selesai di 1.3.0 (perlu uji manual) |
| 3 | Pin jendela selalu di atas dengan bingkai | M | Siap dikerjakan (dengan syarat) |
| 4 | Crop & Lock | M | Selesai di 1.4.0 (perlu uji manual) |
| 5 | Tata beberapa jendela sekaligus | M | Selesai di 1.3.0 (perlu uji manual) |
| 6 | Perintah cepat di pencarian | M | Siap dikerjakan (dengan syarat) |
| 7 | Snippet teks | M | Siap dikerjakan (dengan syarat) |
| 8 | Terang/gelap sesuai matahari | M | Siap dikerjakan (opt-in) |
| 9 | Rak notch jadi Tote | M | Selesai di 1.3.0 (perlu uji manual) |
| 10 | Intip Caps/Num Lock dan mode pesawat | M | Selesai di 1.4.0 (opt-in, perlu uji manual) |
| 11 | Tampilan menu bar (transparan, mengambang, Mica) | M | Transparan dan mengambang selesai di 1.4.0; Mica tidak didukung |
| 12 | Pemilih warna, file baru dari templat, jam dunia | M | Selesai di 1.3.0 (perlu uji manual) |
| 13 | Pengalih jendela penuh dengan pratinjau | M | Selesai di 1.3.0 (perlu uji manual) |
| 14 | Zona snap saat menyeret jendela | L | Selesai di 1.3.0 (perlu uji manual) |
| 15 | Workspaces | L | Siap dikerjakan (dengan syarat) |
| 16 | Quick Look | L | Perlu uji dulu (Spasi ditolak) |
| 17 | Screenshot, anotasi, OCR | L | Siap dikerjakan (dengan syarat) |
| 18 | Cari isi file lewat Windows Search | M | Siap dikerjakan (dengan syarat) |
| 19 | Mode wiios (Kerja, Main, Tidur) | M | Siap dikerjakan |
| 20 | Bluetooth dan baterai headset | L | Selesai di 1.4.0 (baterai belum teruji dengan perangkat tersambung) |
| 21 | Monitor sistem di menu bar | M | Siap dikerjakan (opt-in) |
| 22 | Peredup jendela latar | M | Perlu uji dulu |
| 23 | Lirik tersinkron (LRCLIB) | M | Perlu uji dulu (menyentuh prinsip "tanpa jaringan") |
| 24 | Cuaca (Open-Meteo) | M | Perlu uji dulu (prinsip "tanpa jaringan") |
| 25 | Kalender dari URL ICS | L | Perlu uji dulu (prinsip "tanpa jaringan") |
| 26 | Screen Time lokal | M | Siap dikerjakan (opt-in) |
| 27 | Stage Manager ringan | L | Perlu uji dulu |

## Aturan yang berlaku untuk semua fitur

- Tetap asInvoker. Tanpa injeksi, tanpa `WH_KEYBOARD_LL`, tanpa port jaringan, tanpa unduhan atau eksekusi kode otomatis, tanpa menyentuh Defender, SmartScreen, Firewall, UAC.
- Satu-satunya hook global yang boleh ada tetap `WH_MOUSE_LL` milik `OutsideClick` (hanya saat panel terbuka, dicabut oleh mode senyap).
- Berkas konfigurasi baru (alias, snippet, workspace, preset) diperlakukan sebagai input tak tepercaya: batas ukuran, karakter aman, tidak ada eksekusi otomatis.
- Jendela fitur dibuat saat dipanggil dan dibuang setelah ditutup. Tanpa timer menetap. Berhenti saat `Quiet.Active`.
- Setiap fitur punya tombol di Pengaturan dan bisa dimati.
- C# 5, lolos `build.ps1` dengan dan tanpa WinRT. Fitur yang butuh WinRT harus tetap bisa dikompilasi tanpa `await` (pola `Then<T>` di `MediaSmtc.cs`) dan menyembunyikan dirinya di build tanpa WinRT.

---

## Gelombang 1: fitur kecil

### 1. Panel wiios disembunyikan dari tangkap layar dan screen share
**Status: Siap dikerjakan. Usaha: S.**
- **Tujuan:** clipboard, catatan, dan notifikasi notch tidak terlihat saat berbagi layar atau merekam.
- **File:** `AlphaWindow.cs` (satu properti `ExcludeFromCapture` di kelas dasar), `Launcher.cs`, `NotchNote.cs`, `Notch.cs`, `ControlCenter.cs`, `Settings.cs`, `SettingsApp.cs`, `Native.cs`.
- **API:** `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE = 0x11)`, Windows 10 2004 ke atas. Cadangan `WDA_MONITOR` (hitam) tidak dipakai.
- **Keamanan:** tanpa hook. Tidak menyentuh data. Tanpa admin dan tanpa identitas paket. Hanya berlaku untuk jendela milik wiios sendiri (API menolak jendela proses lain). Risiko antivirus dan anti-cheat nol. Menaikkan privasi. Crash: afinitas melekat pada jendela, hilang bersama proses. Perlu uji pada jendela layered per-piksel (`UpdateLayeredWindow`) karena sebagian versi Windows memperlakukannya berbeda.
- **RAM/CPU:** diam 0, aktif 0 (satu panggilan saat jendela dibuat).

### 2. Jaga layar menyala lebih pintar
**Status: Siap dikerjakan. Usaha: M.**
- **Tujuan:** aturan otomatis: sampai jam tertentu, selama app X berjalan, saat charger dicolok.
- **File:** `Awake.cs` (sekarang `SetThreadExecutionState` per thread), `ControlCenter.cs` (pilihan durasi), `NotchBattery.cs` (kabar AC/DC yang sudah ada), `Program.cs` (event foreground, untuk deteksi app X), `Settings.cs`, `SettingsApp.cs`, `Native.cs`.
- **API:** `PowerCreateRequest` / `PowerSetRequest` / `PowerClearRequest` (`PowerRequestDisplayRequired`, `PowerRequestSystemRequired`). Tidak lagi terikat thread.
- **Keamanan:** tanpa hook. Data yang disentuh: nama exe app yang berjalan (dibandingkan dengan daftar pengguna, tidak disimpan di luar). Tanpa admin. Risiko antivirus rendah. Crash: Windows otomatis melepas power request saat proses mati, jadi layar kembali normal sendiri. Syarat: deteksi "app X berjalan" lewat event foreground dan shell hook yang sudah ada, bukan memindai daftar proses berkala, dan satu timer sekali jalan untuk "sampai jam".
- **RAM/CPU:** diam 0, aktif 0.

### 3. Pin jendela selalu di atas dengan bingkai berwarna
**Status: Siap dikerjakan (dengan syarat). Usaha: M.**
- **Tujuan:** pin jendela app lain di atas, dengan bingkai berwarna sebagai penanda; dari menu nama app dan klik kanan Dock.
- **File:** `Shell.cs` (`WindowOps`), `MenuBar.cs` (menu nama app), `Dock.cs` (klik kanan), berkas baru `PinFrame.cs`, `Program.cs` (event lokasi yang sudah ada), `Settings.cs`, `SettingsApp.cs`.
- **API:** `SetWindowPos(HWND_TOPMOST / HWND_NOTOPMOST)`, `DwmGetWindowAttribute(DWMWA_EXTENDED_FRAME_BOUNDS)`, `EVENT_OBJECT_LOCATIONCHANGE` (sudah dipasang untuk jendela aktif). Bingkai: jendela milik wiios, layered, `WS_EX_TRANSPARENT | WS_EX_NOACTIVATE` (tembus klik).
- **Keamanan:** tanpa hook baru. Mengubah bendera z-order jendela app lain (sama jenisnya dengan `WindowOps.Place` yang sudah ada), bukan menyuntik atau menggambar di dalam app itu. Tidak bisa pada jendela admin (UIPI): gagal diam-diam. Anti-cheat: bingkai topmost bisa terbaca sebagai overlay, maka tidak aktif saat `Quiet.FullScreen`. Privasi nol. **Crash: jendela yang dipin tetap topmost sampai app itu ditutup.** Syarat: `wiios.exe --restore` melepas semua pin yang tercatat, dan daftar pin disimpan di memori plus berkas kecil tanpa judul jendela.
- **RAM/CPU:** diam 0, aktif kecil (satu bingkai per jendela, digambar saat pindah atau berubah ukuran).

### 4. Crop & Lock
**Status: Siap dikerjakan. Usaha: M.**
- **Tujuan:** potongan persegi dari jendela lain tampil sebagai jendela mini hidup (mis. kolom chat atau progress bar).
- **File:** berkas baru `CropLock.cs`, `DockPreview.cs` (pakai ulang kode thumbnail), `Shell.cs`, `MenuBar.cs` (menu), `Settings.cs`, `SettingsApp.cs`.
- **API:** `DwmRegisterThumbnail`, `DwmUpdateThumbnailProperties` dengan `DWM_TNP_RECTSOURCE`. Tidak memakai mode reparent.
- **Keamanan:** tanpa hook. Hanya membaca gambar jendela lain ke jendela milik wiios (sama seperti pratinjau Dock). Tanpa admin. Jendela mini terlihat saat screen share: gabungkan dengan fitur 1 (opsi "sembunyikan dari tangkap layar", bawaan nyala). Berhenti menggambar bila jendela sumber ditutup atau diminimalkan. Crash: thumbnail DWM dilepas Windows.
- **RAM/CPU:** diam 0 (tanpa potongan aktif), aktif rendah (kerja DWM di GPU).

### 5. Tata beberapa jendela sekaligus
**Status: Siap dikerjakan. Usaha: M.**
- **Tujuan:** kiri-kanan, empat, tiga, dan "kembalikan ukuran sebelumnya".
- **File:** `Shell.cs` (`WindowOps`), `WindowTracker.cs` (filter), `Launcher.cs` atau menu bar (pemicu), `MenuBar.cs` (hotkey), `Settings.cs`, `SettingsApp.cs`.
- **API:** `EnumWindows` (lewat `WindowTracker.IsAppWindow` yang sudah membuang cloaked), `GetWindowPlacement`, `SetWindowPos`, `DWMWA_EXTENDED_FRAME_BOUNDS`.
- **Keamanan:** tanpa hook. Menyentuh posisi dan ukuran jendela (disimpan di memori per `HWND`, tanpa judul). Tanpa admin. Tidak mengubah jendela admin (UIPI). Crash: jendela tetap di posisi terakhirnya, tidak ada yang rusak, "kembalikan" hilang karena hanya di memori.
- **RAM/CPU:** diam 0, aktif sesaat.

### 6. Perintah cepat di pencarian
**Status: Siap dikerjakan (dengan syarat). Usaha: M.**
- **Tujuan:** timer, catatan baru, kunci, sleep/restart (dengan konfirmasi), ubah satuan, zona waktu, emoji, alias buatan pengguna.
- **File:** `Launcher.cs`, `AppIndex.cs` (hasil pencarian), `Program.cs` (`RunCommand` yang sudah ada), `NotchNote.cs`, `Notch.cs` (timer fokus), berkas baru `QuickCommands.cs` dan data emoji tertanam, `Settings.cs`, `SettingsApp.cs`.
- **API:** `LockWorkStation`, `SetSuspendState` (powrprof) atau `shutdown.exe` (pola yang sudah dipakai), `TimeZoneInfo`.
- **Keamanan:** tanpa hook. Sleep, restart, dan matikan wajib konfirmasi. **Alias** adalah satu-satunya jalur eksekusi dari berkas pengguna: syarat `aliases.txt` diperlakukan tak tepercaya (maks 256 KB, maks 100 alias, target hanya path .exe/.lnk atau URL http/https, tanpa argumen bebas), alias baru atau yang berubah dikonfirmasi saat pertama dijalankan, perubahan oleh proses lain tidak berlaku diam-diam. Tanpa admin. Tanpa jaringan: konversi dan zona waktu dihitung lokal. Crash: tidak ada keadaan.
- **RAM/CPU:** tabel emoji tertanam sekitar 100 sampai 300 KB, dimuat saat dipakai. CPU diam 0.

### 7. Snippet teks dari pencarian
**Status: Siap dikerjakan (dengan syarat). Usaha: M.**
- **Tujuan:** teks tersimpan dengan `{tanggal}` dan `{clipboard}`, ditempel dari pencarian. Tanpa ekspansi otomatis.
- **File:** `Launcher.cs`, `ClipHistory.cs` (pakai ulang `Paste` dan pemulihan clipboard), berkas baru `Snippets.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `Clipboard` + `SendInput` Ctrl+V (pola yang sama dengan clipboard 2.0).
- **Keamanan:** tanpa hook (tidak ada deteksi ketikan, jadi tidak ada ekspansi otomatis). `snippets.txt` ada di disk dalam teks biasa: syarat peringatan di Pengaturan "jangan simpan sandi di snippet", batas ukuran, perlakuan tak tepercaya. `{clipboard}` membaca clipboard saat dipakai dan tunduk pada penanda "jangan pantau". Hasil tempel ditandai `ExcludeClipboardContentFromMonitorProcessing` seperti clipboard 2.0. Tanpa admin. Crash: isi clipboard lama bisa belum dipulihkan (sama seperti clipboard 2.0).
- **RAM/CPU:** diam 0.

### 8. Ganti terang/gelap otomatis sesuai matahari
**Status: Siap dikerjakan (opt-in, bawaan mati). Usaha: M.**
- **Tujuan:** mode terang dan gelap Windows berganti saat matahari terbit dan terbenam di kota pengguna.
- **File:** `Theme.cs`, berkas baru `SunSchedule.cs` (rumus matahari NOAA, tabel kota kecil atau input lintang/bujur), `Program.cs` (satu timer sekali jalan dan `SystemEvents.TimeChanged`), `Settings.cs`, `SettingsApp.cs`.
- **API:** menulis `HKCU\...\Themes\Personalize` (`AppsUseLightTheme`, `SystemUsesLightTheme`) lalu `WM_SETTINGCHANGE`. Tanpa internet dan tanpa layanan lokasi: kota dipilih dari tabel tertanam (kota-kota Indonesia dan besar dunia) atau lintang/bujur diketik.
- **Keamanan:** tanpa hook. Mengubah pengaturan tampilan pengguna (bukan keamanan) di HKCU saja, sehingga opt-in dan terlihat di Pengaturan. Data lokasi: hanya kota/lintang-bujur yang diketik pengguna, disimpan lokal. Tanpa admin. Crash: tema tetap di nilai terakhir, tidak ada yang rusak.
- **RAM/CPU:** diam 0 (timer sekali jalan), aktif sesaat saat berganti.

### 9. Rak notch jadi "Tote"
**Status: Siap dikerjakan. Usaha: M.**
- **Tujuan:** unduhan dan screenshot terbaru muncul otomatis di rak notch, plus progres unduhan.
- **File:** `NotchShelf.cs`, `Notch.cs`, `NotchViews.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `FileSystemWatcher` pada folder Unduhan (`SHGetKnownFolderPath`) dan `Pictures\Screenshots`. Progres: berkas parsial (.crdownload, .part, .tmp) dipantau ukurannya hanya selama ada.
- **Keamanan:** tanpa hook. Menyentuh nama dan ukuran berkas, bukan isi. Tidak memindahkan atau menghapus berkas apa pun. Tanpa admin. Folder jaringan (UNC) dilewati. Privasi: nama berkas tampil di notch, ikut disembunyikan dari tangkap layar (fitur 1) bila menyala. Crash: tidak ada keadaan.
- **RAM/CPU:** diam sekitar 0 (buffer `FileSystemWatcher` 8 KB), aktif rendah. Timer ukuran unduhan hanya hidup saat ada berkas parsial.

### 10. Intip notch untuk Caps Lock, Num Lock, mode pesawat
**Status: Perlu uji dulu. Usaha: M.**
- **Tujuan:** notch mengintip saat Caps/Num Lock atau mode pesawat berubah.
- **File:** `Notch.cs`, `NotchViews.cs`, `NotchInput.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `GetKeyState(VK_CAPITAL / VK_NUMLOCK)`. Mode pesawat: `Windows.Devices.Radios` (WinRT) atau kabar perubahan jaringan.
- **Keamanan:** **masalah inti:** tanpa hook keyboard tidak ada event saat tombol ditekan, dan `GetKeyState` di thread tanpa antrean masukan tidak andal. Jalan keluarnya adalah polling berkala, dan polling status tombol mirip pola keylogger yang ditandai antivirus. Rawinput `RIDEV_INPUTSINK` setara pemantau keyboard global dan dilarang. **Jalur yang mungkin:** hanya membaca status saat notch sudah akan tampil karena alasan lain (foreground berganti, hover). Caps Lock instan seperti di Mac kemungkinan **tidak bisa** tanpa mengorbankan aturan. Mode pesawat lewat event radio aman. Tanpa admin.
- **RAM/CPU:** jalur event: 0. Jalur polling: tidak disetujui.
- **Uji yang dibutuhkan:** apakah `GetKeyState` dari thread UI wiios mengikuti status saat jendela wiios tidak aktif. Bila tidak, Caps/Num dibatalkan dan hanya mode pesawat dikerjakan.

### 11. Tampilan menu bar: transparan, mengambang membulat, Mica
**Status: Transparan dan mengambang: Siap dikerjakan. Mica: Perlu uji dulu. Usaha: M.**
- **File:** `MenuBar.cs`, `Theme.cs` (`EnableBlur`), `AppBar.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `DWMWA_SYSTEMBACKDROP_TYPE`, `DWMWA_WINDOW_CORNER_PREFERENCE`, area kerja AppBar tetap.
- **Keamanan:** tanpa hook, tanpa data. Tanpa admin. Crash: tidak ada keadaan. Mode mengambang mengubah area kerja yang dilaporkan AppBar: uji jendela maximize tidak tertutup.
- **Risiko teknis:** Mica biasanya butuh jendela bukan layered, sedangkan menu bar wiios memakai `UpdateLayeredWindow`. Perlu dicek apakah backdrop DWM mau dipakai di jendela layered di build Windows pengguna. `Theme.EnableBlur` yang sudah ada perlu diperiksa apakah memakai API resmi atau tidak.
- **RAM/CPU:** diam 0, aktif 0.

### 12. Pemilih warna, file baru dari templat, jam dunia dan nomor minggu
**Status: Siap dikerjakan. Usaha: M.**
- **Tujuan:** pemilih warna (dibuat saat dipanggil, dibuang setelah dipakai), file baru dari templat lewat menu wiios (tanpa shell extension), jam dunia dan nomor minggu di menu jam.
- **File:** berkas baru `ColorPicker.cs`, `NewFileMenu.cs`, `MenuBar.cs` (menu jam), `PopMenu.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `GetPixel`/`BitBlt` dari layar saat kursor digerakkan (hanya selama pemilih terbuka). Folder aktif Explorer lewat `IShellWindows`/`IFolderView` (COM resmi). Templat dari folder templat wiios atau `ShellNew` di HKCU. `TimeZoneInfo`, `CultureInfo.Calendar.GetWeekOfYear`.
- **Keamanan:** tanpa hook. Pemilih warna membaca piksel layar HANYA selama dibuka dan tidak menyimpan gambar. Tanpa admin. File baru ditulis hanya di folder yang dipilih pengguna (tanpa menimpa berkas yang ada). Privasi: jendela pemilih dikecualikan dari tangkap layar. Crash: tidak ada keadaan.
- **RAM/CPU:** diam 0, aktif sesaat.

---

## Gelombang 2: fitur besar

### 13. Pengalih jendela penuh dengan pratinjau hidup dan ketik untuk cari
**Status: Siap dikerjakan. Usaha: M.**
- **File:** berkas baru `WindowSwitcher.cs`, `MissionControl.cs` (pakai ulang kisi dan thumbnail), `AppSwitch.cs`, `MenuBar.cs` (hotkey), `Settings.cs`, `SettingsApp.cs`.
- **API:** `RegisterHotKey` (bukan Alt+Tab; Ctrl+Alt+Tab dicadangkan Windows, kombinasi final diputuskan saat implementasi), thumbnail DWM, `WindowTracker`.
- **Keamanan:** tanpa hook. Ketik untuk cari hanya aktif saat jendela terbuka dan memegang fokus (`KeyPreview` pada form sendiri), jadi tidak ada penangkapan ketikan global. Thumbnail seperti fitur Mission Control. Dikecualikan dari tangkap layar secara bawaan. Tanpa admin. Crash: jendela dibuang.
- **RAM/CPU:** diam 0, aktif seperti Mission Control (thumbnail DWM).

### 14. Zona snap saat menyeret jendela
**Status: Siap dikerjakan (dengan syarat). Usaha: L.**
- **File:** berkas baru `SnapZones.cs`, `Shell.cs` (`WindowOps`), `Program.cs` (event winevent), `Settings.cs`, `SettingsApp.cs`.
- **API:** `SetWinEventHook(EVENT_SYSTEM_MOVESIZESTART 0x000A / END 0x000B)` (hook out-of-context seperti yang sudah ada), `GetCursorPos`, `DWMWA_EXTENDED_FRAME_BOUNDS`, `SetWindowPos`.
- **Keamanan:** tanpa hook keyboard. Posisi kursor dibaca dengan timer 16 ms HANYA selama jendela sedang diseret. Tombol pengubah (mis. Shift) dibaca lewat `Control.ModifierKeys` selama seret saja. Tanpa admin, jendela admin dilewati. Tumpang tindih dengan Snap Layouts bawaan Windows 11: harus bisa dimatikan dan tidak aktif saat Windows snap sedang bekerja. Anti-cheat: tidak aktif pada `Quiet.FullScreen`. Crash: jendela yang sedang diseret tidak berubah, overlay hilang.
- **Syarat:** overlay milik wiios, tembus klik, tanpa mengubah jendela yang diseret sampai dilepas.
- **RAM/CPU:** diam 0, aktif sedang selama seret (timer 16 ms dan overlay).

### 15. Workspaces
**Status: Siap dikerjakan (dengan syarat). Usaha: L.**
- **File:** `Preset.cs` (pola simpan/muat), berkas baru `Workspaces.cs`, `Shell.cs`, `WindowTracker.cs`, `Dock.cs` (menu), `Settings.cs`, `SettingsApp.cs`.
- **API:** `GetWindowPlacement` / `SetWindowPlacement`, `Shell.Launch` (yang sudah ada), `EnumWindows`.
- **Keamanan:** tanpa hook. Workspace menyimpan daftar app (path .exe, aumid) dan posisi, tanpa judul jendela. **Membuka workspace meluncurkan program**: syarat hanya jalur yang pernah dipin atau dipilih pengguna lewat dialog, berkas diperlakukan tak tepercaya (batas ukuran, ekstensi .exe/.lnk/aumid seperti `Preset.cs`), dan workspace hasil impor meminta konfirmasi sebelum dibuka. Tanpa admin. Crash: tidak ada keadaan.
- **RAM/CPU:** diam 0, aktif saat membuka (polling singkat hingga 15 detik untuk mencocokkan jendela baru, lalu berhenti).

### 16. Quick Look
**Status: Perlu uji dulu. Spasi sebagai pemicu ditolak. Usaha: L.**
- **File:** berkas baru `QuickLook.cs` (+ mode proses `wiios.exe --quicklook`), `Program.cs`, `MenuBar.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `IShellWindows` / `IFolderView` untuk berkas terpilih di Explorer (resmi), `IPreviewHandler` di proses pembantu, `CreateJobObject` (batas memori dan waktu).
- **Keamanan:** **pemicu Spasi tidak mungkin tanpa hook keyboard global atau `RegisterHotKey` pada Spasi yang akan merebut Spasi di semua app.** Pemicu yang diusulkan: hotkey khusus (mis. Ctrl+Alt+Y). **Risiko lebih besar:** preview handler adalah kode pihak ketiga (Office, PDF) yang mem-parse file tak tepercaya, dan menjalankannya atas perintah wiios menambah permukaan serangan (file unduhan berbahaya dipratinjau). Syarat jika diteruskan: proses pembantu terpisah dengan token terbatas dan job object (batas memori, batas waktu 5 detik, kill saat tutup), batas ukuran file, hanya tipe berkas yang pengguna pilih, bawaan mati. Tanpa admin.
- **RAM/CPU:** diam 0, aktif tinggi (proses pembantu, 20 sampai 100 MB sementara).
- **Uji yang dibutuhkan:** apakah isolasi proses pembantu cukup, dan apakah handler di PC pengguna stabil. Bila tidak lolos: ditolak.

### 17. Screenshot dengan anotasi, pin ke layar, dan OCR
**Status: Siap dikerjakan (dengan syarat). Usaha: L.**
- **File:** berkas baru `Capture.cs`, `CaptureEditor.cs`, `Ocr.cs` (hanya build WinRT), `MenuBar.cs` (hotkey), `Settings.cs`, `SettingsApp.cs`.
- **API:** `Graphics.CopyFromScreen`/`BitBlt`, `Windows.Media.Ocr.OcrEngine` (WinRT, di perangkat, tanpa jaringan), `Clipboard`.
- **Keamanan:** tanpa hook. **Membaca isi layar** adalah perilaku yang ditandai antivirus pada pencuri data. Syarat: hanya saat pengguna menekan hotkey atau memilih menu, tidak pernah otomatis atau berkala, gambar hanya di memori kecuali pengguna menyimpan, tidak ada kode jaringan, editor dikecualikan dari tangkap layar. Konten terlindungi DRM tampil hitam (perilaku Windows, bukan bug). Hotkey bukan PrintScreen (milik Windows). Tanpa admin. Build tanpa WinRT: OCR disembunyikan. Crash: gambar di memori hilang.
- **RAM/CPU:** diam 0, aktif tinggi sesaat (bitmap layar 2880 x 1800 sekitar 20 MB, dibuang setelah ditutup).

### 18. Cari isi file lewat indeks Windows Search
**Status: Siap dikerjakan (dengan syarat). Usaha: M.**
- **File:** `AppIndex.cs`, `Launcher.cs`, berkas baru `FileSearch.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `ISearchQueryHelper` + `System.Data.OleDb` (provider `Search.CollatorDSO`), opsional Everything lewat `WM_COPYDATA` ke jendela Everything yang berjalan.
- **Keamanan:** tanpa hook. Indeks Windows Search sudah dibatasi izin pengguna (hasil sesuai hak akses). Teks cari berasal dari pengguna: wajib di-escape (kutip tunggal) agar tidak mengubah query. Hasil dibatasi 20, timeout 2 detik, di thread latar. Jaringan: tidak ada. Everything bersifat opsional, hanya dipakai bila sudah berjalan, hanya membaca. Tanpa admin. Privasi: path berkas tampil di pencarian, ikut dikecualikan dari tangkap layar (fitur 1). Crash: tidak ada keadaan.
- **RAM/CPU:** memuat `System.Data.OleDb` menambah sekitar 5 sampai 8 MB yang tidak dilepas, sehingga mendekati batas 45 MB. Syarat ukur dulu; bila melewati batas, jalankan di proses pembantu singkat (`wiios.exe --search`). CPU diam 0.

### 19. Mode wiios (Kerja, Main, Tidur)
**Status: Siap dikerjakan. Usaha: M.**
- **File:** `Preset.cs` (ganti preset), `Quiet.cs`, `Program.cs` (event tampilan dan daya yang sudah ada), `NotchBattery.cs`, berkas baru `Modes.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `SystemEvents.DisplaySettingsChanged` (jumlah monitor), `WlanGetAvailableNetworkList` / notifikasi WLAN (nama Wi-Fi tersambung), notifikasi daya AC/DC yang sudah ada, satu timer sekali jalan untuk jadwal.
- **Keamanan:** tanpa hook. HANYA aksi bawaan wiios (ganti preset pengaturan wiios, matikan intip, mode senyap). Tidak ada skrip dan tidak meluncurkan program. Tanpa admin. Data: nama Wi-Fi dibandingkan dengan daftar pengguna lokal, tidak dikirim. Crash: preset terakhir tetap aktif sesuai berkas.
- **RAM/CPU:** diam 0 (event dan satu timer sekali jalan).

### 20. Bluetooth di Pusat Kontrol dan intip notch saat headset tersambung
**Status: Perlu uji dulu. Usaha: L.**
- **File:** `ControlCenter.cs`, `Notch.cs`, `NotchViews.cs`, `MediaSmtc.cs` (pola WinRT tanpa `await`), berkas baru `BluetoothInfo.cs` (hanya WINRT), `Settings.cs`, `SettingsApp.cs`.
- **API:** `Windows.Devices.Radios.Radio`, `Windows.Devices.Enumeration.DeviceInformation.CreateWatcher`, baterai lewat properti perangkat `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2` (dibaca tanpa membuka koneksi) sebagai pilihan pertama, GATT 0x180F hanya bila perlu.
- **Keamanan:** tanpa hook. Data: nama perangkat Bluetooth dan persen baterai, hanya ditampilkan. **Tidak memasangkan, tidak menyambungkan, tidak mengirim apa pun ke perangkat** pada tahap ini, kecuali tombol nyala/mati radio bila ternyata aman. GATT membuka koneksi ke perangkat dan mungkin butuh capability: ditandai uji. Tanpa admin. Anti-cheat dan antivirus: rendah.
- **RAM/CPU:** diam rendah (watcher berbasis event), aktif rendah. Assembly WinRT bisa menambah RAM beberapa MB: ukur.
- **Uji yang dibutuhkan:** apakah `Radio` dan `DeviceInformation` jalan tanpa identitas paket di build Insider pengguna, apakah properti baterai tersedia untuk headset yang dipakai, dan apakah build tanpa WinRT tetap bersih.

---

## Gelombang 3: nanti saja (semua opt-in, bawaan mati)

### 21. Monitor sistem CPU/RAM/jaringan di menu bar
**Status: Siap dikerjakan (opt-in). Usaha: M.**
- **File:** `MenuBar.cs`, berkas baru `SysMon.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `GetSystemTimes`, `GlobalMemoryStatusEx`, `GetIfTable2`/`GetIfEntry2` (hanya hitungan byte). Tanpa `PerformanceCounter` (memuat banyak memori).
- **Keamanan:** tanpa hook, tanpa admin, data lokal tidak disimpan. Aman.
- **RAM/CPU:** melanggar "CPU diam mendekati 0" selama menyala (polling 1 detik), sehingga wajib opt-in, jeda saat `Quiet.Active`, saat layar mati, dan saat bar tertutup. Perkiraan 0,1 sampai 0,3 persen CPU, RAM kecil.

### 22. Peredup jendela latar
**Status: Perlu uji dulu. Usaha: M.**
- **File:** berkas baru `Dimmer.cs`, `Program.cs` (event foreground dan lokasi), `Settings.cs`, `SettingsApp.cs`.
- **API:** jendela layered milik wiios, tembus klik, dipasang tepat di bawah jendela aktif dengan `SetWindowPos(hWndInsertAfter)`.
- **Keamanan:** tanpa hook. Tidak mengubah jendela app lain, hanya menaruh jendela sendiri di belakang jendela aktif. Risiko: urutan z harus diperbarui tiap fokus berganti, rawan kedip dan salah urutan dengan jendela topmost. Overlay layar penuh bisa dianggap overlay oleh anti-cheat: wajib mati di `Quiet.FullScreen`. Tanpa admin. Crash: overlay hilang bersama proses.
- **RAM/CPU:** diam 0, aktif kecil. Satu bitmap layar penuh sekitar 20 MB bila tidak hati-hati: gunakan satu warna dan alpha, bukan bitmap.
- **Uji yang dibutuhkan:** kestabilan urutan z dengan banyak jendela dan monitor.

### 23. Lirik tersinkron di notch
**Status: Perlu uji dulu. Perlu keputusan kebijakan. Usaha: M.**
- **Tujuan:** menampilkan lirik berjalan di notch.
- **File:** berkas baru `Lyrics.cs`, `Notch*.cs`, `Media.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** HTTPS ke `lrclib.net` (judul, artis, album, durasi).
- **Keamanan:** **ini kode jaringan pertama di wiios**, bertentangan dengan prinsip RENCANA.md "tidak ada kode jaringan" dan dengan pemeriksaan grep rutin. Data yang KELUAR dari PC: judul lagu, artis, album, durasi (menunjukkan kebiasaan mendengarkan). Syarat jika disetujui: opt-in eksplisit dengan penjelasan, bawaan mati, hanya satu domain yang di-pin dan hanya HTTPS dengan validasi sertifikat bawaan, tanpa cookie dan tanpa pengenal pengguna, batas waktu 5 detik, cache hasil di disk (hanya lirik, bukan riwayat permintaan), teks "Keamanan" di Pengaturan dan SECURITY.md/PRIVACY.md harus diubah jujur, dan kode jaringan dipisah ke satu berkas agar mudah diaudit. Tanpa admin.
- **RAM/CPU:** `System.Net.Http` menambah beberapa MB saat dipakai.

### 24. Cuaca dari Open-Meteo
**Status: Perlu uji dulu. Perlu keputusan kebijakan. Usaha: M.**
- **File:** berkas baru `Weather.cs`, `NotchHome.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** HTTPS ke `api.open-meteo.com`, kota dari tabel yang sama dengan fitur 8 (lintang/bujur), tanpa geocoding.
- **Keamanan:** kode jaringan (lihat 23). Data keluar: lintang dan bujur kota yang dipilih (lokasi perkiraan). Syarat 23 berlaku, ditambah: tidak memakai layanan lokasi Windows, interval minimal 30 menit dengan cache, hanya saat panel cuaca terlihat, dan catatan syarat non-komersial Open-Meteo di Pengaturan.
- **RAM/CPU:** diam 0 bila cache segar.

### 25. Jadwal kalender dari URL ICS
**Status: Perlu uji dulu. Perlu keputusan kebijakan. Usaha: L.**
- **File:** berkas baru `IcsCalendar.cs`, `NotchHome.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** HTTPS GET URL ICS, `System.Security.Cryptography.ProtectedData` (DPAPI, `CurrentUser`).
- **Keamanan:** kode jaringan (lihat 23). **URL ICS umumnya berisi token rahasia**: disimpan terenkripsi DPAPI, tidak pernah ditulis ke log atau error.log, tidak tampil utuh di UI, hanya `https://` (webcal diubah), redirect ke host lain atau ke alamat lokal/privat ditolak, batas ukuran respons (1 MB) dan jumlah acara. Parser ICS memproses data tak tepercaya: batas panjang baris dan ulangan (RRULE) dibatasi. Data keluar: isi URL yang dimasukkan pengguna ke server kalendernya sendiri. Tanpa admin.
- **RAM/CPU:** diam 0 antar sinkron, interval minimal 15 menit.

### 26. Screen Time lokal
**Status: Siap dikerjakan (opt-in). Usaha: M.**
- **File:** berkas baru `ScreenTime.cs`, `Program.cs` (event foreground yang sudah ada), `Notch.cs` atau halaman Pengaturan (laporan), `Settings.cs`, `SettingsApp.cs`.
- **API:** event foreground (sudah ada), `QueryFullProcessImageName`.
- **Keamanan:** tanpa hook baru. Mencatat nama exe dan durasi per hari ke berkas lokal; TIDAK mencatat judul jendela atau isi. Ini log aktivitas yang sensitif: bawaan mati, tombol "Hapus semua" satu klik, tidak dikirim ke mana pun, ditulis dengan ACL folder data pengguna, hanya peringatan, tidak pernah menutup atau membatasi app. Tanpa admin. Crash: kehilangan paling banyak beberapa menit terakhir (disimpan berkala).
- **RAM/CPU:** diam 0 (hanya mencatat saat fokus berganti), ditulis ke disk tiap beberapa menit.

### 27. Stage Manager versi ringan
**Status: Perlu uji dulu. Paling akhir. Usaha: L.**
- **File:** berkas baru `StageLite.cs`, `Shell.cs`, `WindowTracker.cs`, `Dock.cs`, `Settings.cs`, `SettingsApp.cs`.
- **API:** `ShowWindow(SW_MINIMIZE)` / `SetWindowPos` pada jendela lain, event foreground.
- **Keamanan:** mengubah keadaan banyak jendela app lain sekaligus (minimize, geser). Risiko pengguna kehilangan jendela bila wiios crash di tengah mode. Syarat: peta pemulihan di disk (HWND dan kotak) agar `wiios.exe --restore` bisa mengembalikan semuanya, jendela admin dilewati, tidak menutup atau memaksa apa pun. Tidak ada efek visual di dalam jendela app lain.
- **RAM/CPU:** diam 0, aktif sesaat per perpindahan.
- **Uji yang dibutuhkan:** pemulihan setelah crash dan interaksi dengan Mission Control dan snap Windows.

---

## Tidak akan dibuat

| Yang ditolak | Alasan |
|---|---|
| Injeksi DLL atau menambal Explorer | Menyalahi prinsip keamanan wiios. Kode di proses lain bisa merusak shell dan dibaca antivirus sebagai malware. |
| Hook keyboard global `WH_KEYBOARD_LL` (ganti Alt+Tab, ekspansi teks otomatis, tahan huruf untuk aksen) | Setara keylogger: membaca semua ketikan termasuk sandi. Ditandai antivirus dan anti-cheat. Snippet 7 dan pengalih 13 dibuat tanpa ini. |
| COM virtual desktop tidak resmi untuk membuat, menamai, atau berpindah desktop | Antarmuka internal berubah di tiap build Windows (apalagi Insider) dan bisa merusak desktop pengguna. Hanya `IVirtualDesktopManager` resmi yang dipakai. |
| Night Shift lewat `SetDeviceGammaRamp` | Tidak resmi dan mudah dibatalkan driver atau game, dan bisa membuat warna layar tertinggal salah bila wiios crash. |
| Membaca notifikasi semua app atau kalender sistem tanpa identitas paket | Butuh `UserNotificationListener` dengan identitas paket dan izin pengguna, dan membaca isi pesan pribadi. |
| UI WebView2 atau Electron dan widget desktop berat | Melanggar batas RAM 45 MB dan menambah permukaan serangan. |
| Sensor suhu dan kipas | Butuh driver kernel dan admin. |
| Fitur yang membuka port atau mengirim isi clipboard keluar | Isi clipboard bisa berisi sandi. Tidak boleh keluar dari PC dalam kondisi apa pun. |
| Tab atau reparent jendela app lain, efek pada jendela milik app lain | Merusak app yang tidak dirancang untuk itu dan rawan crash. Crop & Lock memakai thumbnail DWM, bukan reparent. |
| Menjalankan wiios sebagai admin | Melanggar asInvoker. Semua fitur dirancang tanpa admin (jendela admin dilewati). |

## Urutan yang disarankan

1. Gelombang 1 dulu, dimulai dari **1, 2, 5, 9, 12** (usaha kecil dan risiko rendah), lalu 3, 4, 6, 7, 8, 11.
2. Fitur 10 baru dikerjakan setelah uji `GetKeyState` (hanya mode pesawat bila gagal).
3. Gelombang 2: 13 dan 19 dulu (memakai ulang kode yang sudah ada), 14 dan 15 sesudahnya, 16 dan 20 hanya bila uji lolos.
4. Gelombang 3: 21 dan 26 yang tidak menyentuh jaringan. Fitur 23, 24, 25 menunggu keputusan Anda soal prinsip "tidak ada kode jaringan".
