# Membuat paket rilis wiios: dist\wiios-<versi>-x64.zip + dist\wiios-<versi>-x64.zip.sha256.
# Tidak mengunggah atau mengirim apa pun. Versi dibaca dari satu sumber: src\Version.cs (AppVersion.Text).
# Dipakai juga oleh .github\workflows\release.yml. -AllowFallback: izinkan build tanpa deteksi lagu (hanya untuk uji lokal).
param([switch]$AllowFallback)
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot

$verFile = Join-Path $root 'src\Version.cs'
$m = [regex]::Match((Get-Content -Raw -Encoding UTF8 $verFile), 'Text\s*=\s*"(\d+\.\d+\.\d+)"')
if (-not $m.Success) { throw "Nomor versi tidak ditemukan di $verFile" }
$version = $m.Groups[1].Value
Write-Host "wiios $version"

# Semua teks dibaca dengan -Encoding UTF8 (PS 5.1 membaca UTF-8 tanpa BOM sebagai ANSI) dan ditulis UTF-8 tanpa BOM.

# 1. Build (build.ps1 berhenti sendiri bila wiios masih berjalan).
$started = Get-Date
# 6>&1: tangkap keluaran Write-Host build.ps1 supaya baris "deteksi lagu: ..." bisa diperiksa.
$buildOut = @(& (Join-Path $root 'build.ps1') 6>&1 | ForEach-Object { "$_" })
$buildOut | ForEach-Object { Write-Host $_ }
if ($LASTEXITCODE -ne 0) { throw "Build gagal (kode $LASTEXITCODE)" }
if (-not ($buildOut -match 'deteksi lagu: kontrol media Windows')) {
    if ($AllowFallback) { Write-Host 'PERINGATAN: build memakai mode cadangan (tanpa kontrol media Windows).' -ForegroundColor Yellow }
    else { throw 'Build jatuh ke mode cadangan (deteksi lagu: judul jendela). Rilis dibatalkan. Pakai -AllowFallback hanya untuk uji lokal.' }
}
$exe = Join-Path $root 'bin\wiios.exe'
$config = Join-Path $root 'bin\wiios.exe.config'
if (-not (Test-Path $exe) -or (Get-Item $exe).LastWriteTime -lt $started.AddSeconds(-2)) { throw 'bin\wiios.exe tidak diperbarui oleh build' }

# 2. Kumpulkan isi zip (rata, tanpa subfolder: winget portable memanggil wiios.exe langsung).
#    Isi: wiios.exe, wiios.exe.config, BACA-SAYA.txt (ringkas untuk pengguna), INSTALL.md, LICENSE (bila sudah ada).
#    README.md proyek (catatan pengembang) sengaja tidak ikut.
$dist = Join-Path $root 'dist'
$stage = Join-Path $dist "wiios-$version-x64"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force $stage | Out-Null
Copy-Item $exe, $config, (Join-Path $root 'INSTALL.md') $stage
$utf8 = New-Object Text.UTF8Encoding($false)   # PS 5.1: Set-Content -Encoding UTF8 menambah BOM
$readme = @"
wiios $version - menu bar, Dock, dan notch ala macOS untuk Windows 11

Mulai:
1. Jalankan wiios.exe dari folder ini.
2. Ikuti panduan singkat. Di kartu terakhir pilih "Pasang & jalankan saat login":
   wiios disalin ke %LOCALAPPDATA%\Programs\wiios (folder yang hanya bisa diubah akunmu).
3. Setelah terpasang, folder hasil ekstrak ini boleh dihapus.

Taskbar Windows hilang setelah wiios ditutup paksa? Jalankan:  wiios.exe --restore
Mencabut: Pengaturan wiios > Tentang > Hapus pemasangan.

wiios tidak memakai jaringan, tidak butuh admin, dan tidak menyuntikkan kode ke program lain.
Pengaturan disimpan di %APPDATA%\wiios. Langkah lengkap dan cara memeriksa SHA256: INSTALL.md.
"@
[IO.File]::WriteAllText((Join-Path $stage 'BACA-SAYA.txt'), ($readme -replace "`r?`n", "`r`n"), $utf8)
$license = $null
foreach ($n in 'LICENSE', 'LICENSE.txt', 'LICENSE.md') {
    $p = Join-Path $root $n
    if (Test-Path $p) { Copy-Item $p $stage; $license = $n; break }
}
if (-not $license) {
    Write-Host 'Catatan: belum ada file LICENSE, jadi zip tanpa lisensi.' -ForegroundColor Yellow
}

# 3. Zip + SHA256.
$zip = Join-Path $dist "wiios-$version-x64.zip"
if (Test-Path $zip) { Remove-Item -Force $zip }
Compress-Archive -Path (Join-Path $stage '*') -DestinationPath $zip
Remove-Item -Recurse -Force $stage
$hash = (Get-FileHash -Algorithm SHA256 $zip).Hash
[IO.File]::WriteAllText("$zip.sha256", "$hash  wiios-$version-x64.zip`r`n", $utf8)

# 4. Isi versi dan SHA256 di manifest winget (lokal saja; URL GitHub tetap kamu isi sendiri).
$wg = Join-Path $root 'winget'
if (Test-Path $wg) {
    Get-ChildItem $wg -Filter *.yaml | ForEach-Object {
        $t = Get-Content -Raw -Encoding UTF8 $_.FullName
        $n = $t -replace '(?m)^PackageVersion:[^\r\n]*', "PackageVersion: $version"
        $n = $n -replace '/v\d+\.\d+\.\d+/wiios-\d+\.\d+\.\d+-x64\.zip', "/v$version/wiios-$version-x64.zip"
        $n = $n -replace '(?m)^([ \t]*InstallerSha256:)[^\r\n]*', "`$1 $hash"
        if ($n -ne $t) { [IO.File]::WriteAllText($_.FullName, $n, $utf8) }
    }
    Write-Host 'Manifest winget diperbarui: PackageVersion dan InstallerSha256.'
}

Write-Host ''
Write-Host "OK -> dist\wiios-$version-x64.zip" -ForegroundColor Green
Write-Host "SHA256: $hash"
Write-Host 'Unggah zip INI juga ke rilis GitHub (zip dari build lain punya SHA256 berbeda). Langkah lengkap: winget\README.md'
