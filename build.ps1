# Build wiios memakai compiler C# bawaan Windows (.NET Framework 4.8). Tidak perlu install apa pun.
$ErrorActionPreference = 'Stop'
$root = $PSScriptRoot
$csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
if (-not (Test-Path $csc)) { throw "Compiler C# bawaan Windows tidak ditemukan: $csc" }
# wiios yang sedang berjalan mengunci bin\wiios.exe: minta ditutup dulu (taskbar dikembalikan dengan benar lewat menu).
if (Get-Process -Name wiios -ErrorAction SilentlyContinue) {
    Write-Host "wiios masih berjalan. Tutup dulu lewat menu logo > 'Keluar dari wiios', lalu jalankan build lagi." -ForegroundColor Yellow
    exit 1
}
New-Item -ItemType Directory -Force (Join-Path $root 'bin') | Out-Null
$sources = @(Get-ChildItem (Join-Path $root 'src') -Filter *.cs | ForEach-Object { $_.FullName })
# Logo: wiios.ico dibuat dari src\Logo.cs (vektor) bila belum ada, lalu ditanam ke exe.
$ico = Join-Path $root 'wiios.ico'
if (-not (Test-Path $ico)) {
    # Alat dibuat di folder proyek (obj\), bukan %TEMP% yang bisa ditulis proses lain, lalu dihapus.
    $objDir = Join-Path $root 'obj'
    New-Item -ItemType Directory -Force $objDir | Out-Null
    $tool = Join-Path $objDir 'wiios-MakeIcon.exe'
    & $csc /nologo /target:exe /platform:x64 "/out:$tool" /r:System.Drawing.dll /r:System.Windows.Forms.dll `
        (Join-Path $root 'tools\MakeIcon.cs') (Join-Path $root 'src\Logo.cs')
    if ($LASTEXITCODE -eq 0) { & $tool $ico (Join-Path $root 'logo.png'); }
    Remove-Item $tool -ErrorAction SilentlyContinue
}
$common = @('/nologo', '/target:winexe', '/platform:x64', '/optimize+',
    "/out:$(Join-Path $root 'bin\wiios.exe')",
    "/win32manifest:$(Join-Path $root 'app.manifest')",
    "/win32icon:$ico",
    '/r:System.dll', '/r:System.Core.dll', '/r:System.Drawing.dll', '/r:System.Windows.Forms.dll',
    '/r:Microsoft.VisualBasic.dll', '/r:System.Management.dll')

# Cari referensi untuk membaca lagu lewat kontrol media Windows (SMTC). Semua file ini bawaan Windows 10/11.
function Find-Ref([string]$name) {
    $dirs = @(
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'),
        (Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\WPF'),
        (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8\Facades'),
        (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.7.2\Facades'),
        (Join-Path ${env:ProgramFiles(x86)} 'Reference Assemblies\Microsoft\Framework\.NETFramework\v4.5\Facades'))
    foreach ($d in $dirs) { $p = Join-Path $d $name; if (Test-Path $p) { return $p } }
    $gac = Join-Path $env:WINDIR ('Microsoft.NET\assembly\GAC_MSIL\' + [IO.Path]::GetFileNameWithoutExtension($name))
    if (Test-Path $gac) {
        $hit = Get-ChildItem $gac -Recurse -Filter $name -ErrorAction SilentlyContinue | Select-Object -First 1
        if ($hit) { return $hit.FullName }
    }
    return $null
}

$winrtArgs = $null
$winmdDir = Join-Path $env:WINDIR 'System32\WinMetadata'
if (Test-Path (Join-Path $winmdDir 'Windows.Media.winmd')) {
    $refs = @()
    $ok = $true
    # Tanpa System.Runtime.WindowsRuntime.dll: file itu menuntut Windows.winmd gabungan dari Windows SDK.
    # MediaSmtc.cs sengaja tidak memakai await, jadi cukup fasad dasar ini.
    foreach ($n in 'System.Runtime.dll', 'System.Runtime.InteropServices.WindowsRuntime.dll') {
        $p = Find-Ref $n
        if ($p) { $refs += "/r:$p" } elseif ($n -eq 'System.Runtime.dll') { $ok = $false }
    }
    Get-ChildItem $winmdDir -Filter *.winmd | ForEach-Object { $refs += "/r:$($_.FullName)" }
    if ($ok) { $winrtArgs = @('/define:WINRT') + $refs }
}

$mode = 'judul jendela (cadangan)'
$built = $false
if ($winrtArgs) {
    Write-Host 'Build dengan kontrol media Windows...'
    $old = $ErrorActionPreference; $ErrorActionPreference = 'Continue'
    $log = & $csc @common @winrtArgs @sources 2>&1
    $code = $LASTEXITCODE
    $ErrorActionPreference = $old
    if ($code -eq 0) { $built = $true; $mode = 'kontrol media Windows' }
    else {
        Write-Host 'PERINGATAN: mode kontrol media Windows gagal dibuild, notch memakai mode cadangan (judul jendela).' -ForegroundColor Yellow
        $log | ForEach-Object { "$_" } | Where-Object { $_ -match 'error' } | Select-Object -First 6 | ForEach-Object { Write-Host "  $_" -ForegroundColor DarkGray }
    }
}
if (-not $built) {
    & $csc @common @sources
    if ($LASTEXITCODE -ne 0) { throw "Build gagal" }
}
# GC tanpa thread latar: lebih hemat memori untuk aplikasi yang hampir selalu diam.
@'
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <startup><supportedRuntime version="v4.0" sku=".NETFramework,Version=v4.8"/></startup>
  <runtime><gcConcurrent enabled="false"/></runtime>
</configuration>
'@ | Set-Content -Encoding utf8 (Join-Path $root 'bin\wiios.exe.config')
Write-Host "OK -> bin\wiios.exe  (deteksi lagu: $mode)"
