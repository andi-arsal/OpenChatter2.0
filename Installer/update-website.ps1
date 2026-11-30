# Menyalin hasil build installer ke website: file unduhan (.exe dan .zip), ukuran, checksum, dan file lisensi.
# Jalankan SETELAH build-installer.ps1:  powershell -ExecutionPolicy Bypass -File Installer\update-website.ps1
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$site = Join-Path $root 'Website'
$setup = Join-Path $PSScriptRoot 'Output\OpenChatter-Setup.exe'
if (-not (Test-Path $setup)) { throw "Installer belum dibangun: $setup" }

$download = Join-Path $site 'download'
New-Item -ItemType Directory -Force $download | Out-Null
Copy-Item $setup $download -Force
$zip = Join-Path $download 'OpenChatter-Setup.zip'
Compress-Archive -Path $setup -DestinationPath $zip -Force
foreach ($name in 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt') { Copy-Item (Join-Path $root $name) $site -Force }

function Get-Info([string]$file) {
  "{{ bytes: {0}, sha256: '{1}' }}" -f (Get-Item $file).Length, (Get-FileHash $file -Algorithm SHA256).Hash.ToLowerInvariant()
}
$release = @(
  '// Dibuat otomatis oleh Installer\update-website.ps1. Jangan diedit manual.',
  'window.RELEASE = {',
  "  setup: $(Get-Info (Join-Path $download 'OpenChatter-Setup.exe')),",
  "  zip: $(Get-Info $zip)",
  '};')
[IO.File]::WriteAllLines((Join-Path $site 'release.js'), $release, (New-Object Text.UTF8Encoding $false))
$release | ForEach-Object { Write-Host $_ }
