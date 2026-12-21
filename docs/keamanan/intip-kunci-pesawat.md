# Keamanan: Intip notch untuk Caps Lock, Num Lock, dan mode pesawat

**Keputusan: DISETUJUI DENGAN SYARAT (opt-in, bawaan mati)**

## Hasil uji kelayakan (di PC pengguna, 21 Des 2026)
`GetKeyState(VK_CAPITAL)` dari proses tanpa jendela IKUT berubah saat Caps Lock ditekan dari proses lain (uji: nilai 0, 1, 0). Jadi status bisa dibaca, tetapi Windows tidak mengirim event: satu-satunya jalan tanpa hook keyboard adalah membaca berkala (polling).

## Keputusan dan batas
- **Polling yang disetujui:** `GetKeyState` HANYA untuk dua kode konstan, `VK_CAPITAL (0x14)` dan `VK_NUMLOCK (0x90)`, bit toggle saja (bukan apakah tombol ditekan). Tidak ada kode tombol lain, tidak ada penyimpanan, tidak ada log. Tidak ada hook keyboard, tidak ada Raw Input.
- **Biaya:** timer 300 ms, bawaan MATI (opt-in), sehingga "CPU diam mendekati 0" tetap berlaku untuk pengguna yang tidak menyalakannya. Saat menyala sekitar 3 pembacaan per detik. Timer berhenti saat `Quiet.Active`.
- **Risiko antivirus:** membaca status tombol berulang mirip pola keylogger secara kasar. Dibatasi pada bit toggle dua tombol kunci dan dijelaskan di Pengaturan. Bila terbukti menimbulkan peringatan, fitur dicabut.
- **Mode pesawat:** lewat `Windows.Devices.Radios.Radio.StateChanged` (event, resmi). Uji: `Radio.RequestAccessAsync` = Allowed dan daftar radio (Wi-Fi, Bluetooth) terbaca tanpa identitas paket. Tanpa polling.
- **Data/izin/crash:** tidak ada data pengguna; tanpa admin; tidak ada keadaan yang perlu dipulihkan.
