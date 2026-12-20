# Keamanan: Riwayat clipboard 2.0

**Keputusan: DISETUJUI DENGAN SYARAT** (fitur dengan risiko privasi tertinggi dari kelima fitur)

## Cara kerja sekarang
`ClipHistory.cs`: dipicu `WM_CLIPBOARDUPDATE` (Receiver), membaca teks di thread STA latar, hanya memori, 40 entri, 20.000 karakter. Sudah melewati `ExcludeClipboardContentFromMonitorProcessing`, `Clipboard Viewer Ignore`, dan `CanIncludeInClipboardHistory` = 0. Belum memeriksa `CanUploadToCloudClipboard`. Tempel: `Clipboard.SetText` lalu Ctrl+V lewat `SendInput`.

## API dan hook
`AddClipboardFormatListener` (sudah ada, bukan hook global, tidak ada WH_KEYBOARD_LL), `GetClipboardOwner` + `GetWindowThreadProcessId` + `QueryFullProcessImageName` (hak PROCESS_QUERY_LIMITED_INFORMATION), `SendInput` (hanya Ctrl+V ke jendela aktif), `WTSRegisterSessionNotification` (sudah terdaftar di Notch, event kunci sesi).

## Data yang disentuh dan ke mana pergi
Isi clipboard (bisa berisi sandi, token, data pribadi). Hanya di memori proses wiios. TIDAK ditulis ke disk, TIDAK ke error.log, TIDAK ke jaringan (wiios tidak punya kode jaringan). Dibuang saat wiios keluar.

## Izin
Tanpa admin. `SendInput` tidak bisa menembus jendela yang berjalan sebagai admin (UIPI): gagal diam-diam, ini perilaku yang diinginkan.

## Risiko antivirus dan privasi
- Pemantau clipboard adalah perilaku yang juga dipakai pencuri data. Mitigasi: tanpa jaringan, tanpa disk, dan fitur ini boleh dimatikan total.
- Layar pencarian menampilkan isi clipboard: orang di belakang bisa melihat. Mitigasi: item yang terlihat seperti rahasia disembunyikan (lihat syarat 6).
- Pin menyimpan item lebih lama. Mitigasi: pin tetap hanya di memori dan hilang saat wiios ditutup.

## Bila wiios crash
Riwayat hilang (hanya memori). Clipboard Windows tidak berubah. Bila crash terjadi tepat di tengah "tempel", isi clipboard lama mungkin belum dikembalikan (lihat syarat 5).

## Syarat
1. Lewati item dengan format `ExcludeClipboardContentFromMonitorProcessing`, `Clipboard Viewer Ignore`, `CanIncludeInClipboardHistory` = 0, dan `CanUploadToCloudClipboard` = 0.
2. Daftar app dikecualikan berdasar nama exe pemilik clipboard (bawaan: KeePass, KeePassXC, 1Password, Bitwarden, Dashlane, LastPass, NordPass, Enpass, Keeper, RoboForm; dapat diedit). Bila pemilik tidak dapat ditentukan, item tetap disimpan.
3. Gambar: hanya di memori, maksimum 10 gambar dan 20 MB total, gambar lebih besar dari 8 MB atau 8000 px dilewati. Item tertua non-pin dibuang lebih dulu. Teks tetap maksimum 40 entri dan 20.000 karakter.
4. Hapus semua item NON-pin saat sesi dikunci (WTS_SESSION_LOCK) dan setelah batas waktu yang bisa diatur (bawaan 30 menit, pilihan 5, 15, 30, 60 menit, tanpa batas). Pin juga dihapus saat sesi dikunci hanya bila pengguna menyalakan "Hapus pin saat kunci" (bawaan mati).
5. Tempel: simpan salinan clipboard lama (teks, bitmap, atau daftar file saja; format lain tidak dipulihkan dan pengguna diberi tahu di Pengaturan), taruh item, kirim Ctrl+V, kembalikan isi lama setelah ~400 ms. Isi yang wiios taruh sendiri ditandai `ExcludeClipboardContentFromMonitorProcessing` + `CanIncludeInClipboardHistory` = 0 + `CanUploadToCloudClipboard` = 0 supaya tidak masuk riwayat Windows atau awan, dan diabaikan oleh pemantau wiios sendiri.
6. Item teks yang terlihat seperti rahasia (satu token panjang tanpa spasi >= 20 karakter dengan campuran huruf/angka, atau berawalan `-----BEGIN`, `sk-`, `ghp_`, `AKIA`) tidak disimpan. Aturan ini sengaja sederhana dan hanya mengurangi risiko, bukan jaminan.
7. Tidak ada isi clipboard yang masuk `error.log` atau pesan pengecualian.
8. Pengaturan: "Riwayat clipboard" (bawaan nyala, dapat dimatikan total: pemantau dilepas dan memori dikosongkan), "Simpan gambar" (bawaan nyala), batas waktu, daftar app dikecualikan, tombol "Hapus semua sekarang".
