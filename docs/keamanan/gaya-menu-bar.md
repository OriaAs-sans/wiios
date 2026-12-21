# Keamanan: Gaya menu bar (transparan, mengambang)

**Keputusan: DISETUJUI. Mica DITOLAK untuk saat ini.**

- **Transparan dan Mengambang:** hanya mengubah cara menu bar wiios digambar dan apakah blur di belakangnya menyala. Tanpa hook, tanpa data, tanpa admin. Mengambang menambah margin di atas bar (area kerja AppBar ikut dinaikkan) dan menggambar bar sebagai kapsul bulat; piksel margin sengaja hampir transparan tetapi tetap menangkap mouse supaya sudut layar dan tepi atas notch tetap berfungsi.
- **Crash:** tidak ada keadaan di luar jendela wiios; AppBar dilepas Windows bila proses mati.
- **Mica ditolak:** menu bar memakai `UpdateLayeredWindow` (alfa per-piksel) dan efek Mica (`DWMWA_SYSTEMBACKDROP_TYPE`) tidak berlaku pada jendela layered. Mengganti jenis jendela berisiko merusak Dock dan animasi. Blur bawaan saat ini memakai `SetWindowCompositionAttribute` (API tidak resmi yang sudah ada sejak awal); gaya baru tidak menambah ketergantungan padanya, justru gaya Mengambang tidak memakainya.
