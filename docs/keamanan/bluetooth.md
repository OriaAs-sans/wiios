# Keamanan: Bluetooth di Pusat Kontrol dan intip notch saat headset tersambung

**Keputusan: DISETUJUI DENGAN SYARAT**

## Hasil uji kelayakan (di PC pengguna, 21 Des 2026)
- `Radio.RequestAccessAsync` = Allowed dan `Radio.GetRadiosAsync` mengembalikan Wi-Fi dan Bluetooth tanpa identitas paket.
- `DeviceInformation.FindAllAsync` (AssociationEndpoint, protokol Bluetooth klasik) mengembalikan perangkat terpasang beserta properti `System.Devices.Aep.IsConnected` dan `Aep.Category` tanpa identitas paket.
- Properti baterai `{104EA319-6EE2-4701-BD47-8DDBF425BBE5} 2` ada tetapi kosong untuk perangkat yang tidak tersambung. **Belum bisa diuji dengan perangkat tersambung** (tidak ada yang tersambung saat uji): baterai tampil bila Windows menyediakannya.
- Pencarian BLE/GATT lewat `FindAllAsync` melewati 60 detik: GATT TIDAK dipakai.

## API
`Windows.Devices.Radios.Radio` (status dan nyalakan/matikan radio atas klik pengguna), `DeviceInformation.CreateWatcher` (hanya perangkat yang sudah dipasangkan) dengan properti IsConnected, Category, baterai. Event WinRT, tanpa polling, tanpa hook.

## Batas
- **Tidak memasangkan, tidak menyambungkan, tidak memutus, tidak membuka koneksi ke perangkat.** Klik perangkat membuka halaman Bluetooth Windows (`ms-settings:bluetooth`).
- Satu-satunya tindakan yang mengubah sistem: tombol Bluetooth di Pusat Kontrol (nyalakan/matikan radio) atas klik pengguna. Tidak diubah otomatis.
- **Data:** nama perangkat, status sambung, persen baterai: hanya di memori dan di layar. Tidak disimpan, tidak keluar dari PC. Nama perangkat ikut disembunyikan dari tangkap layar (notch dan Pusat Kontrol).
- Tanpa admin. Crash: tidak ada keadaan; status radio tidak diubah oleh wiios di luar klik pengguna.
- **Syarat:** pemantau perangkat dan radio berhenti bila dimatikan di Pengaturan; dimuat hanya di build WinRT (tersembunyi di build tanpa WinRT).
