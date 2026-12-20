# Keamanan: Volume per app di Pusat Kontrol

**Keputusan: DISETUJUI DENGAN SYARAT**

## Cara kerja sekarang
`SystemControls.cs` `Audio`: COM Core Audio resmi (`IMMDeviceEnumerator`, `IAudioEndpointVolume`) dengan pola `PreserveSig` dan callback COM manual (`AudioCallback`, `OwnContext`). Pusat Kontrol membuka dan melepas `Audio` saat panel dibuka dan ditutup.

## API dan hook
`IMMDeviceEnumerator` -> `IMMDevice.Activate(IAudioSessionManager2)` -> `GetSessionEnumerator` -> `IAudioSessionControl` / `IAudioSessionControl2` (PID, state) -> `ISimpleAudioVolume` (volume dan bisu). `IAudioSessionNotification` dan `IAudioSessionEvents` hanya selama panel terbuka. API resmi, bukan hook, tidak global. TANPA `IPolicyConfig`.

## Data yang disentuh
Daftar proses yang punya sesi audio (nama exe, ikon, PID), tingkat volume per sesi. Hanya di memori selama panel terbuka. Tidak disimpan, tidak keluar dari PC.

## Izin
Tanpa admin. Proses admin atau proses lain pengguna yang tidak bisa dibuka dengan `PROCESS_QUERY_LIMITED_INFORMATION`: tampil dengan ikon dan nama generik, tetap bisa diatur volumenya (itu hak sesi audio, bukan hak proses).

## Risiko
- Mengubah volume app dicatat Windows secara persisten per app (sama seperti Volume Mixer bawaan). Itu perilaku Windows yang dikenal pengguna.
- Callback COM dari thread audio: harus dialihkan ke thread UI dan dilepas dengan benar, kalau tidak bocor atau macet.
- Antivirus/anti-cheat: sama dengan pemantau volume yang sudah ada, tidak ada perilaku baru.

## Privasi
Nama app yang sedang memutar suara terlihat di panel (mis. nama browser). Tidak disimpan.

## Bila wiios crash
Tidak ada keadaan wiios yang perlu dipulihkan. Volume yang sudah diatur pengguna tetap, seperti di Volume Mixer.

## Syarat
1. Tidak memakai `IPolicyConfig` atau API tidak resmi.
2. `IAudioSessionNotification` (sesi baru) didaftarkan hanya saat panel terbuka dan dilepas (`UnregisterSessionNotification`, `Marshal.ReleaseComObject`) di `EndClose` dan `Dispose`. Perubahan status/volume sesi yang sudah ada dibaca ulang tiap 1,5 dtk HANYA selama panel terlihat (pengganti `IAudioSessionEvents` per sesi, lebih sederhana dan tanpa objek callback tambahan); timer dihentikan saat panel ditutup.
3. Sesi wiios sendiri (PID sendiri) tidak ditampilkan. Sesi "Suara sistem" ditampilkan dengan nama "Suara sistem".
4. Perubahan lewat slider memakai `OwnContext` supaya OSD notch tidak ikut muncul.
5. Maksimum 8 app ditampilkan, urut dari yang aktif; panel menggulir bila lebih.
6. Pengaturan: tombol "Volume per app di Pusat Kontrol" (bawaan nyala).
