using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Text;
using System.Windows.Forms;

namespace Wiios
{
    // Catatan cepat di notch (tab Catatan, panel lengkap).
    //
    // Mengetik: notch adalah jendela berlapis (UpdateLayeredWindow) yang tidak pernah aktif (WS_EX_NOACTIVATE), jadi
    // kontrol teks biasa tidak bisa hidup di dalamnya. Dipilih cara (b): saat area catatan diklik, sebuah jendela kecil
    // tanpa bingkai berisi TextBox asli Windows ditaruh tepat di atas area itu (dimiliki notch, jadi selalu di atasnya),
    // lalu diaktifkan. Alasannya: TextBox asli memberi kursor, seleksi mouse/keyboard, IME, undo, salin/tempel, dan
    // pembaca layar dengan benar. Menggambar kursor/seleksi sendiri (cara a) jauh lebih banyak kode, tanpa IME, dan
    // harus membalik WS_EX_NOACTIVATE di jendela notch yang dipakai bersama fitur lain. Jendela edit dibuat saat
    // mulai mengetik dan dibuang saat selesai (Esc, klik di luar, notch mengecil), jadi tidak menetap di memori.
    //
    // Penyimpanan: %APPDATA%\wiios\note.txt, dibaca saat tab Catatan pertama kali tampil, disimpan 800 ms setelah
    // ketikan terakhir (tulis ke .tmp lalu File.Replace dengan note.txt.bak). Isi berkas dianggap tidak tepercaya: maks.
    // 64 KB, UTF-8 ketat, karakter kendali dibuang, tidak pernah dijalankan.
    // Aturan utama: note.txt yang tidak berhasil dibaca TIDAK PERNAH ditimpa. Terkunci sebentar (antivirus/sinkronisasi)
    // = dicoba lagi; terlalu besar / bukan UTF-8 / lebih dari 2000 karakter = hanya baca (bisa disalin, tidak bisa diedit).
    // Gagal menyimpan = tetap "belum tersimpan", dicoba lagi beberapa kali, dan saat keluar disimpan ke note.recovered.txt.
    internal static class NoteStore
    {
        public const int MaxChars = 2000;
        const int MaxBytes = 64 * 1024, MaxSaveTries = 5, MaxLoadTries = 8;
        const int StOk = 1, StRetry = 2, StBlocked = 3;   // 0 = belum dibaca
        static string text = "";
        static int state;
        static string blockedWhy;            // alasan hanya-baca (StBlocked)
        static DateTime lastTry = DateTime.MinValue;
        static int loadTries, saveTries;
        static bool dirty, saveFailed, exitHooked;
        static Timer saveTimer, loadTimer;

        public static event Action Saved;   // thread UI: status penyimpanan/pembacaan berubah

        static string FilePath { get { return Path.Combine(Settings.Dir, "note.txt"); } }

        public static bool Pending { get { return dirty; } }
        public static bool Writable { get { EnsureLoaded(); return state == StOk; } }
        public static bool SaveFailed { get { return dirty && saveFailed; } }

        // Status singkat untuk baris bawah catatan bila ada masalah; null = normal.
        public static string Problem
        {
            get
            {
                EnsureLoaded();
                if (state == StRetry) return "Catatan sedang dipakai app lain\u2026";
                if (state == StBlocked) return blockedWhy;
                if (SaveFailed) return "Gagal menyimpan";
                return null;
            }
        }

        public static string Text { get { EnsureLoaded(); return text; } }

        public static void EnsureLoaded()
        {
            if (state == StOk) return;
            if (!exitHooked)
            {
                exitHooked = true;
                Application.ApplicationExit += delegate { FlushOnExit(); };   // ketikan terakhir tidak hilang saat wiios keluar
            }
            if (state != 0 && (DateTime.UtcNow - lastTry).TotalMilliseconds < 1000) return;   // jangan baca ulang tiap gambar
            TryLoad();
        }

        static void TryLoad()
        {
            int was = state;
            lastTry = DateTime.UtcNow;
            try
            {
                FileInfo fi = new FileInfo(FilePath);
                if (!fi.Exists) { text = ""; state = StOk; }
                else if (fi.Length > MaxBytes) { text = ""; Block("Catatan terlalu besar (hanya baca)"); }
                else
                {
                    byte[] raw = File.ReadAllBytes(FilePath);
                    string s;
                    try { s = new UTF8Encoding(false, true).GetString(raw); }   // ketat: bukan UTF-8 = jangan diubah
                    catch (ArgumentException) { text = ""; Block("Catatan bukan UTF-8 (hanya baca)"); s = null; }
                    if (s != null)
                    {
                        string all = Clean(s, MaxBytes);
                        text = all;
                        if (all.Length > MaxChars) Block("Catatan terlalu panjang (hanya baca)");   // jangan dipotong diam-diam
                        else state = StOk;
                    }
                }
            }
            catch (Exception ex)
            {
                if (ex is IOException || ex is UnauthorizedAccessException)
                {   // terkunci sebentar / izin: coba lagi nanti, jangan anggap kosong
                    if (was != StRetry) Program.Log(ex);
                    state = StRetry;
                    if (++loadTries <= MaxLoadTries)
                    {
                        if (loadTimer == null)
                        {
                            loadTimer = new Timer();
                            loadTimer.Interval = 1500;
                            loadTimer.Tick += delegate
                            {
                                loadTimer.Stop();
                                try { if (state == StRetry) { TryLoad(); Notify(); } } catch (Exception e2) { Program.Log(e2); }
                            };
                        }
                        loadTimer.Stop(); loadTimer.Start();   // dibatasi MaxLoadTries; berhenti sendiri
                    }
                }
                else { Program.Log(ex); text = ""; Block("Catatan tidak bisa dibaca (hanya baca)"); }
            }
            if (state == StOk) { loadTries = 0; if (loadTimer != null) loadTimer.Stop(); }
        }

        static void Block(string why) { state = StBlocked; blockedWhy = why; }

        static void Notify()
        {
            Action h = Saved;
            if (h != null) { try { h(); } catch (Exception ex) { Program.Log(ex); } }
        }

        public static string Clean(string s) { return Clean(s, MaxChars); }

        // Baris baru jadi \r\n (TextBox Windows tidak menampilkan \n saja), karakter kendali lain dibuang, maks. cap.
        static string Clean(string s, int cap)
        {
            if (string.IsNullOrEmpty(s)) return "";
            StringBuilder b = new StringBuilder(Math.Min(s.Length, cap) + 16);
            for (int i = 0; i < s.Length && b.Length < cap; i++)
            {
                char c = s[i];
                if (c == '\r') { if (i + 1 < s.Length && s[i + 1] == '\n') i++; if (b.Length + 2 > cap) break; b.Append("\r\n"); continue; }
                if (c == '\n') { if (b.Length + 2 > cap) break; b.Append("\r\n"); continue; }
                if (c == '\t') { b.Append(' '); continue; }
                if (char.IsControl(c) || c == '\uFEFF') continue;
                if (char.IsHighSurrogate(c) && b.Length + 2 > cap) break;   // jangan potong di tengah emoji
                b.Append(c);
            }
            return b.ToString();
        }

        public static void Set(string s)
        {
            EnsureLoaded();
            if (state != StOk) return;   // berkas yang tidak terbaca tidak pernah ditimpa
            s = s ?? "";
            if (s.Length > MaxChars) s = s.Substring(0, MaxChars);
            if (s == text) return;
            text = s;
            dirty = true;
            saveTries = 0;
            Schedule(800);
        }

        static void Schedule(int ms)
        {
            if (saveTimer == null)
            {
                saveTimer = new Timer();
                saveTimer.Tick += delegate { saveTimer.Stop(); Flush(); };
            }
            saveTimer.Stop(); saveTimer.Interval = ms; saveTimer.Start();   // hanya hidup selama ada perubahan yang belum disimpan
        }

        public static void Flush()
        {
            if (saveTimer != null) saveTimer.Stop();
            if (!dirty || state != StOk) return;
            bool was = saveFailed;
            try
            {
                WriteAtomic(FilePath, text);
                dirty = false;          // hanya setelah benar-benar tertulis
                saveFailed = false;
                saveTries = 0;
            }
            catch (Exception ex)
            {
                if (!was) Program.Log(ex);
                saveFailed = true;
                if (++saveTries < MaxSaveTries) Schedule(2000 * saveTries);   // coba lagi, dibatasi; ketikan berikutnya mencoba lagi juga
            }
            Notify();
        }

        // Simpan sebentar lagi (bukan di frame pertama animasi mengecil). Keluar wiios / notch dibuang tetap menyimpan
        // langsung (FlushOnExit, HomeDispose).
        public static void FlushSoon()
        {
            if (dirty && state == StOk) Schedule(300);
        }

        static void FlushOnExit()
        {
            try
            {
                Flush();
                if (dirty && state == StOk)
                {   // note.txt tetap tidak bisa ditulis: simpan ketikan di berkas lain supaya tidak hilang
                    try { WriteAtomic(Path.Combine(Settings.Dir, "note.recovered.txt"), text); }
                    catch (Exception ex) { Program.Log(ex); }
                }
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        static void WriteAtomic(string path, string content)
        {
            Directory.CreateDirectory(Settings.Dir);
            string tmp = path + ".tmp";
            try
            {
                using (FileStream fs = new FileStream(tmp, FileMode.Create, FileAccess.Write, FileShare.None))
                using (StreamWriter w = new StreamWriter(fs, new UTF8Encoding(false)))
                {
                    w.Write(content);
                    w.Flush();
                    fs.Flush();   // tanpa fsync (Flush(true)) di thread UI: File.Replace di bawah sudah atomik
                }
                if (!File.Exists(path)) { File.Move(tmp, path); return; }
                try { File.Replace(tmp, path, path + ".bak", true); }   // isi lama tetap ada di .bak
                catch (Exception ex)
                {
                    if (!(ex is IOException || ex is UnauthorizedAccessException)) throw;
                    // dikunci antivirus/sinkronisasi, atau ReplaceFile gagal di tengah (note.txt sudah jadi .bak): salin biasa
                    File.Copy(tmp, path, true);
                }
            }
            finally
            {
                try { if (File.Exists(tmp)) File.Delete(tmp); } catch { }
            }
        }
    }

    // Kotak ketik sementara di atas area catatan notch (lihat penjelasan di atas).
    internal sealed class NoteEditor : Form
    {
        readonly TextBox box;
        readonly Font font;
        bool ending;
        IntPtr prevFg;              // jendela yang aktif sebelum mulai mengetik (dikembalikan saat selesai)
        public Action Ended;        // Esc / kehilangan fokus
        public Action Edited;       // teks berubah

        public NoteEditor(float S, Color back, Color fore)
        {
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            StartPosition = FormStartPosition.Manual;
            TopMost = true;
            AutoScaleMode = AutoScaleMode.None;
            BackColor = back;
            MinimumSize = new Size(1, 1);
            font = new Font("Segoe UI", 12.5f * S, FontStyle.Regular, GraphicsUnit.Pixel);   // sama dengan teks catatan di notch
            box = new TextBox();
            box.Multiline = true;
            box.AcceptsReturn = true;
            box.AcceptsTab = false;
            box.WordWrap = true;
            box.ScrollBars = ScrollBars.None;
            box.BorderStyle = BorderStyle.None;
            box.MaxLength = NoteStore.MaxChars;
            box.BackColor = back;
            box.ForeColor = fore;
            box.Font = font;
            box.Dock = DockStyle.Fill;
            box.Text = NoteStore.Text;
            box.KeyDown += OnKey;
            box.TextChanged += delegate
            {
                try { NoteStore.Set(box.Text); if (Edited != null) Edited(); } catch (Exception ex) { Program.Log(ex); }
            };
            Controls.Add(box);
            Deactivate += delegate { End(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                CreateParams cp = base.CreateParams;
                cp.ExStyle |= Native.WS_EX_TOOLWINDOW | Native.WS_EX_TOPMOST;   // tidak muncul di Alt+Tab / taskbar
                return cp;
            }
        }

        // Tampil, ambil fokus keyboard, dan taruh kursor teks di dekat titik layar yang diklik.
        public void Begin(IWin32Window owner, Point clickScreen)
        {
            prevFg = Native.GetForegroundWindow();
            Show(owner);
            if (!Native.SetForegroundWindow(Handle) || Native.GetForegroundWindow() != Handle)
            {   // klik barusan milik proses ini, jadi biasanya diizinkan; cadangan: sambung input thread sebentar
                IntPtr fg = Native.GetForegroundWindow();
                int pid;
                uint other = fg == IntPtr.Zero ? 0 : Native.GetWindowThreadProcessId(fg, out pid);
                uint me = Native.GetCurrentThreadId();
                bool attach = other != 0 && other != me && !Native.IsHungAppWindow(fg);
                if (attach) Native.AttachThreadInput(me, other, true);
                Native.SetForegroundWindow(Handle);
                Native.BringWindowToTop(Handle);
                if (attach) Native.AttachThreadInput(me, other, false);
            }
            Activate();
            box.Focus();
            int len = box.TextLength, idx = len;
            try
            {
                Point p = box.PointToClient(clickScreen);
                if (len > 0)
                {
                    Point last = box.GetPositionFromCharIndex(len - 1);
                    if (p.Y < last.Y + font.Height)
                    {
                        idx = box.GetCharIndexFromPosition(p);
                        Point cp = box.GetPositionFromCharIndex(idx);
                        if (p.X > cp.X + font.Height / 3 && cp.Y + font.Height > p.Y) idx = Math.Min(len, idx + 1);
                    }
                }
            }
            catch { idx = len; }
            box.Select(Math.Max(0, Math.Min(len, idx)), 0);
            box.ScrollToCaret();
        }

        void OnKey(object sender, KeyEventArgs e)
        {
            try
            {
                if (e.KeyCode == Keys.Escape) { e.Handled = e.SuppressKeyPress = true; End(); return; }
                if (e.Control && !e.Alt && e.KeyCode == Keys.A) { e.Handled = e.SuppressKeyPress = true; box.SelectAll(); return; }
                if (e.Control && !e.Alt && e.KeyCode == Keys.Back) { e.Handled = e.SuppressKeyPress = true; DeleteWord(); return; }
                if ((e.Control && !e.Alt && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert))
                {   // tempel sebagai teks biasa, baris baru dirapikan, tidak melewati batas
                    e.Handled = e.SuppressKeyPress = true;
                    string clip = "";
                    try { clip = Clipboard.GetText(); } catch { }
                    clip = NoteStore.Clean(clip);
                    int room = NoteStore.MaxChars - (box.TextLength - box.SelectionLength);
                    if (room <= 0) return;
                    if (clip.Length > room) clip = NoteStore.Clean(clip.Substring(0, room));
                    if (clip.Length > room) clip = clip.Substring(0, room);
                    box.SelectedText = clip;
                }
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        // Ctrl+Backspace: hapus kata sebelum kursor (TextBox bawaan menyisipkan karakter kotak).
        void DeleteWord()
        {
            if (box.SelectionLength > 0) { box.SelectedText = ""; return; }
            string t = box.Text;
            int s = box.SelectionStart, i = s;
            while (i > 0 && char.IsWhiteSpace(t[i - 1])) i--;
            while (i > 0 && !char.IsWhiteSpace(t[i - 1])) i--;
            if (i == s) return;
            box.Select(i, s - i);
            box.SelectedText = "";
        }

        protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
        {
            if (keyData == Keys.Escape) { End(); return true; }
            return base.ProcessCmdKey(ref msg, keyData);
        }

        // Selesai lewat Esc (kotak ketik masih aktif): kembalikan fokus keyboard ke jendela sebelumnya, kalau masih ada.
        // Kalau fokus sudah pindah sendiri (klik di luar), biarkan.
        public void ReturnFocus()
        {
            try
            {
                if (!IsHandleCreated || IsDisposed || Native.GetForegroundWindow() != Handle) return;
                IntPtr p = prevFg;
                if (p != IntPtr.Zero && p != Handle && Native.IsWindow(p)) Native.SetForegroundWindow(p);
            }
            catch (Exception ex) { Program.Log(ex); }
        }

        void End()
        {
            if (ending) return;
            ending = true;
            Action a = Ended;
            if (a != null && IsHandleCreated && !IsDisposed) BeginInvoke(a);   // di luar event Deactivate/KeyDown
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) font.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed partial class Notch
    {
        const float NoteContentH = 144;   // kartu 108 + baris status 36
        NoteEditor noteEditor;
        RectangleF noteTextRect;             // piksel klien: tempat teks / kotak ketik
        DateTime noteCopiedUntil = DateTime.MinValue;
        bool noteHooked;

        bool NoteEditing { get { return noteEditor != null && !noteEditor.IsDisposed; } }
        // Notch tidak mengecil selama kotak ketik benar-benar memegang fokus (kalau Windows menolak memberi fokus,
        // aturan biasa berlaku dan kotak ketik ditutup bersama notch).
        bool NoteHoldsOpen { get { return NoteEditing && noteEditor.IsHandleCreated && Native.GetForegroundWindow() == noteEditor.Handle; } }

        // Warna area catatan (putih alfa 16 di atas hitam) = warna latar kotak ketik, supaya menyatu.
        static readonly Color NoteBack = Color.FromArgb(16, 16, 16), NoteFore = Color.FromArgb(241, 241, 241);

        void OnNoteSaved()
        {
            if (!NoteStore.Pending && NoteStore.Problem == null)
            {   // "Tersimpan" tampil 1,5 dtk lalu memudar (frame hanya untuk pudarnya)
                noteSavedAt = DateTime.Now;
                Timer t = new Timer(); t.Interval = 1500;
                t.Tick += delegate { t.Stop(); t.Dispose(); try { if (!IsDisposed && IsHandleCreated) HoldFrames(0.35f); } catch (Exception ex) { Program.Log(ex); } };
                t.Start();
            }
            if (!IsDisposed && IsHandleCreated && view == View.Expanded && HomeOn && ShownTab() == TabNote) Redraw();
        }

        void NoteButton(string id)
        {
            if (id == "note:area") { noteRetries = 0; BeginNoteEdit(); return; }
            if (id == "note:copy")
            {
                string t = NoteStore.Text;
                if (t.Length == 0) return;
                try { Clipboard.SetText(t); } catch (Exception ex) { Program.Log(ex); return; }
                noteCopiedUntil = DateTime.Now.AddMilliseconds(1400);
                Redraw();
                Timer tm = new Timer();
                tm.Interval = 1450;
                tm.Tick += delegate { tm.Stop(); tm.Dispose(); if (!IsDisposed && IsHandleCreated) Redraw(); };
                tm.Start();
            }
        }

        // Klik datang saat bentuk/isi masih bergerak: coba lagi sebentar lagi (paling lama ~0,5 dtk), selama kursor
        // masih di area catatan. Timer sekali pakai, hanya hidup sesaat.
        int noteRetries;
        void RetryNoteEdit()
        {
            if (noteRetries >= 10) return;
            noteRetries++;
            Timer t = new Timer(); t.Interval = 50;
            t.Tick += delegate
            {
                t.Stop(); t.Dispose();
                try
                {
                    if (IsDisposed || !IsHandleCreated || NoteEditing || view != View.Expanded || !HomeOn || ShownTab() != TabNote) return;
                    if (!noteTextRect.Contains(PointToClient(Cursor.Position))) return;
                    BeginNoteEdit();
                }
                catch (Exception ex) { Program.Log(ex); }
            };
            t.Start();
        }

        void BeginNoteEdit()
        {
            if (NoteEditing || view != View.Expanded || fsHidden) return;
            if (animating || tabFading || fadeContent || curA < 0.999f) { RetryNoteEdit(); return; }   // letak area belum final
            if (noteTextRect.Width < 20 || noteTextRect.Height < 10) return;
            if (!NoteStore.Writable) { Redraw(); return; }   // note.txt belum/tidak terbaca: jangan sampai tertimpa
            try
            {
                NoteEditor ed = new NoteEditor(S, NoteBack, NoteFore);
                ed.Bounds = new Rectangle(WinRect.X + (int)Math.Round(noteTextRect.X), WinRect.Y + (int)Math.Round(noteTextRect.Y),
                                          (int)Math.Round(noteTextRect.Width), (int)Math.Round(noteTextRect.Height));
                ed.Ended = delegate { EndNoteEdit(); };
                ed.Edited = delegate { if (!IsDisposed && IsHandleCreated) Redraw(); };
                noteEditor = ed;
                hoverBtn = null;
                RedrawNow();   // area tanpa teks dulu, supaya tidak ada teks ganda di balik kotak ketik
                ed.Begin(this, Cursor.Position);
            }
            catch (Exception ex)
            {
                Program.Log(ex);
                if (noteEditor != null) { try { noteEditor.Dispose(); } catch { } noteEditor = null; }
            }
        }

        void EndNoteEdit()
        {
            NoteEditor ed = noteEditor;
            if (ed == null) return;
            noteEditor = null;
            try { ed.Ended = null; ed.Edited = null; ed.ReturnFocus(); if (!ed.IsDisposed) ed.Dispose(); } catch (Exception ex) { Program.Log(ex); }
            NoteStore.FlushSoon();
            if (!IsDisposed && IsHandleCreated) Redraw();
            if (pendingDone && !fsHidden && IsHandleCreated && !IsDisposed) BeginInvoke(new Action(ShowPendingDone));   // di luar Go()
        }
    }
}
