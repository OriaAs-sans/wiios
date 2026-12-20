# Keamanan: Panel wiios disembunyikan dari tangkap layar

**Keputusan: DISETUJUI**

- **API:** `SetWindowDisplayAffinity(WDA_EXCLUDEFROMCAPTURE = 0x11)`, Windows 10 2004 ke atas. API ini hanya berlaku untuk jendela milik proses pemanggil, jadi tidak bisa menyentuh jendela app lain. Bukan hook, tidak global.
- **Jendela yang dipakai:** pencarian (termasuk riwayat clipboard), notch (catatan dan pengintip), Mission Control/pengalih, pemilih warna, pratinjau zona snap. Menu bar dan Dock tidak.
- **Data:** tidak ada yang disentuh. Tanpa admin, tanpa identitas paket.
- **Antivirus/anti-cheat:** tidak ada perilaku mencurigakan. Justru menaikkan privasi.
- **Crash:** afinitas melekat pada jendela dan hilang bersama proses.
- **Syarat:** satu pengaturan "Sembunyikan panel wiios dari tangkap layar" (bawaan nyala). Perubahan berlaku langsung pada jendela yang terbuka. Bila API gagal (Windows lama), diabaikan tanpa galat.
