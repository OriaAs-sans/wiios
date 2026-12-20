# Keamanan: Kecerahan monitor eksternal (DDC/CI)

**Keputusan: DISETUJUI DENGAN SYARAT**

## Cara kerja sekarang
`SystemControls.cs` `Brightness` memakai WMI (hanya layar internal laptop), dipanggil dari `ControlCenter` dan thread latar. Monitor eksternal tidak didukung.

## API dan hook
- `dxva2.dll`: `GetNumberOfPhysicalMonitorsFromHMONITOR`, `GetPhysicalMonitorsFromHMONITOR`, `GetVCPFeatureAndVCPFeatureReply`, `SetVCPFeature`, `DestroyPhysicalMonitors`. API resmi Windows, bukan hook, tidak global.
- Berbicara lewat kabel video ke firmware monitor (DDC/CI). Ini satu-satunya fitur yang MENULIS ke perangkat keras luar.

## Data yang disentuh
Hanya nilai kecerahan (0x10) dan kontras (0x12). Tidak ada data pengguna. Tidak ada yang keluar dari PC.

## Izin
Tanpa admin. Tidak butuh driver.

## Risiko khusus
- Firmware monitor murahan bisa menulis ke memori flash tiap `SetVCPFeature` (aus bila dipanggil ratusan kali) atau hang bila dipanggil terlalu cepat. Mitigasi: debounce.
- Memanggil `SetVCPFeature` dengan kode lain bisa mengubah input, mematikan layar, atau mengubah setelan pabrik. Mitigasi: daftar putih kode.
- Panggilan bisa memblokir sampai ~1 dtk atau macet. Mitigasi: thread latar.
- Antivirus/anti-cheat: dxva2 dipakai utilitas kecerahan umum (mis. Monitorian), tidak ada perilaku mirip malware.

## Privasi
Tidak ada. Nama monitor (deskripsi fisik) hanya ditampilkan di panel, tidak disimpan.

## Bila wiios crash
Nilai kecerahan tetap di tingkat terakhir yang dipilih pengguna, sama seperti tombol di monitor. Tidak ada keadaan wiios yang perlu dipulihkan. Handle monitor dilepas Windows saat proses berakhir.

## Syarat
1. Hanya kode VCP 0x10 dan 0x12 yang boleh ditulis (konstanta keras di kode, tidak ada API generik yang menerima kode dari luar). Nilai dijepit ke maksimum yang dilaporkan monitor.
2. Semua panggilan di satu thread latar dengan antrean "nilai terakhir menang", debounce minimal 120 ms, dan tulisan terakhir saat slider dilepas.
3. `DestroyPhysicalMonitors` saat panel ditutup. Tidak ada handle yang dibiarkan hidup.
4. Monitor yang gagal membaca 0x10 dalam percobaan awal (timeout) disembunyikan, tanpa dialog error, dan tidak dicoba terus-menerus.
5. Kontras (0x12) hanya muncul bila monitor mendukung DAN pengguna menyalakan opsi "Tampilkan kontras" (bawaan mati).
6. Layar internal tetap lewat WMI, tidak diubah.
7. Pengaturan: tombol "Kecerahan monitor eksternal" (bawaan nyala), "Samakan semua monitor", dan matikan per monitor (disimpan berdasar nomor urut, bukan nama atau nomor seri).
