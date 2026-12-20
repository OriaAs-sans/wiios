# Keamanan: Jaga layar menyala yang lebih pintar

**Keputusan: DISETUJUI DENGAN SYARAT**

- **API:** `PowerCreateRequest`, `PowerSetRequest`, `PowerClearRequest` (kernel32) dengan `PowerRequestDisplayRequired` dan `PowerRequestSystemRequired`. Resmi, tanpa hook. Menggantikan `SetThreadExecutionState` yang terikat thread.
- **Pemicu:** (a) jendela waktu harian "dari jam sampai jam", (b) selama app tertentu berjalan, (c) saat charger tercolok.
- **Data:** hanya nama exe yang dicocokkan dengan daftar buatan pengguna (tidak disimpan di tempat lain, tidak keluar dari PC). Tanpa admin.
- **Crash:** Windows otomatis melepas power request saat proses berakhir, layar kembali ke perilaku normal sendiri.
- **Antivirus:** `PowerSetRequest` dipakai player video dan presentasi. Tidak ada risiko khusus.
- **Syarat:**
  1. Tanpa polling bila aturan "app berjalan" kosong. Bila diisi, satu timer 30 detik yang hidup hanya selama aturan itu menyala, dan berhenti saat `Quiet.FullScreen` agar tidak menambah beban saat game.
  2. Pemicu charger memakai `SystemEvents.PowerModeChanged` (event), pemicu jam memakai satu timer sekali jalan ke batas berikutnya.
  3. Aturan hanya menahan layar, tidak pernah mematikan Penghemat baterai atau mengubah rencana daya Windows.
  4. Semua aturan bawaan mati.
