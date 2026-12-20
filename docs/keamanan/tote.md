# Keamanan: Rak notch menjadi Tote

**Keputusan: DISETUJUI DENGAN SYARAT**

- **API:** `FileSystemWatcher` (Unduhan dan `Pictures\Screenshots`, folder bawaan lewat `Environment.GetFolderPath`/`SHGetKnownFolderPath`). Tanpa hook.
- **Data:** hanya nama dan ukuran berkas (bukan isinya) di memori. Berkas tidak dipindah, disalin, atau dihapus. Item otomatis tidak ditulis ke `shelf.txt`. Tidak keluar dari PC.
- **Izin:** tanpa admin. Folder yang berada di jaringan (UNC) atau bukan disk lokal tidak dipantau.
- **Privasi:** nama berkas tampil di notch, jadi ikut dikecualikan dari tangkap layar (fitur sembunyi dari tangkap layar) bila menyala.
- **Antivirus:** memantau folder Unduhan itu umum; tidak membaca isi.
- **Crash:** tidak ada keadaan yang perlu dipulihkan.
- **Syarat:**
  1. Item otomatis dibatasi 5, hanya berkas yang sudah selesai (bukan .crdownload/.part/.tmp), dan dibuang setelah 1 jam atau saat tidak ada lagi di disk.
  2. Progres unduhan: ukuran berkas parsial dibaca dengan timer 1 detik yang hidup HANYA selama ada berkas parsial; bila ukuran total tak diketahui, ditampilkan sebagai ukuran terunduh, bukan persen.
  3. Pemantau dimatikan saat `Quiet.Active`, dan bisa dimatikan di Pengaturan (bawaan nyala, mengikuti pengaturan Rak).
  4. Tanpa pembukaan otomatis berkas apa pun.
