# Menyusun website untuk GitHub Pages dari folder Website\ (satu sumber), lalu - bila diminta - mengirimnya
# ke cabang "gh-pages". File unduhan (.exe/.zip) tidak ikut: GitHub menolak file di atas 100 MB di Git,
# jadi tombol unduh diarahkan ke GitHub Releases ("latest"), dengan nama file yang sama persis.
#
#   powershell -ExecutionPolicy Bypass -File Installer\publish-pages.ps1            # hanya menyusun Installer\pages-out\
#   powershell -ExecutionPolicy Bypass -File Installer\publish-pages.ps1 -Push      # sekaligus kirim ke cabang gh-pages
#
# Syarat sebelum website berfungsi (dilakukan di situs GitHub, bukan oleh skrip ini):
#   1) repositori publik,  2) Release dengan OpenChatter-Setup.exe dan OpenChatter-Setup.zip, ditandai "latest",
#   3) Settings > Pages > Deploy from a branch > gh-pages / (root).
param(
  [string]$Owner = 'andi-arsal',
  [string]$Repo = 'OpenChatter2.0',
  [switch]$Push
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$site = Join-Path $root 'Website'
$out = Join-Path $PSScriptRoot 'pages-out'
$base = "https://$Owner.github.io/$Repo/"
$releases = "https://github.com/$Owner/$Repo/releases/latest/download/"

if (Test-Path $out) { Remove-Item $out -Recurse -Force }
New-Item -ItemType Directory $out | Out-Null
Get-ChildItem $site -Force | Where-Object { $_.Name -ne 'download' } | Copy-Item -Destination $out -Recurse -Force
New-Item -ItemType File (Join-Path $out '.nojekyll') | Out-Null   # tanpa proses Jekyll

$indexPath = Join-Path $out 'index.html'
$html = [IO.File]::ReadAllText($indexPath, [Text.Encoding]::UTF8)
function Replace-Once([string]$old, [string]$new) {
  if (([regex]::Matches($html, [regex]::Escape($old))).Count -ne 1) { throw "Teks tidak ditemukan tepat sekali: $old" }
  $script:html = $html.Replace($old, $new)
}
Replace-Once 'href="download/OpenChatter-Setup.exe"' "href=`"$($releases)OpenChatter-Setup.exe`""
Replace-Once 'href="download/OpenChatter-Setup.zip"' "href=`"$($releases)OpenChatter-Setup.zip`""
Replace-Once '<meta property="og:image" content="og-image.png" />' "<meta property=`"og:url`" content=`"$base`" />`n    <meta property=`"og:image`" content=`"$($base)og-image.png`" />"
[IO.File]::WriteAllText($indexPath, $html, (New-Object Text.UTF8Encoding $false))

# Pemeriksaan: tidak boleh ada rujukan ke folder download, dan semua tautan lokal harus ada.
if ($html -match '(?:href|src)="download/') { throw "Masih ada tautan lokal ke folder download/." }
$missing = [regex]::Matches($html, '(?:href|src)="([^"#:]+)"') | ForEach-Object { $_.Groups[1].Value } |
  Where-Object { $_ -notmatch '^(https?|mailto)' -and -not (Test-Path (Join-Path $out $_)) } | Select-Object -Unique
if ($missing) { throw "Tautan lokal tidak ditemukan: $($missing -join ', ')" }
$size = (Get-ChildItem $out -Recurse -File | Measure-Object Length -Sum).Sum
Write-Host ("Website untuk Pages siap di {0} ({1:N0} KB, {2} file)" -f $out, ($size / 1KB), @(Get-ChildItem $out -Recurse -File).Count)
Write-Host "Alamat nanti: $base"
Write-Host "Unduhan menuju: $($releases)OpenChatter-Setup.exe"

if ($Push) {
  $remote = (& git -C $root remote get-url origin).Trim()
  if (-not $remote) { throw "Remote origin tidak ditemukan." }
  # Repositori sementara di dalam pages-out: hanya berisi isi website, lalu dikirim ke cabang gh-pages
  # (cabang khusus hasil keluaran skrip ini, jadi aman ditimpa).
  Push-Location $out
  try {
    & git init -q
    & git checkout -q -b gh-pages
    & git add -A
    & git -c "user.name=$(& git -C $root config user.name)" -c "user.email=$(& git -C $root config user.email)" commit -q -m "Website unduhan Open Chatter"
    & git remote add origin $remote
    & git push --force origin gh-pages
    if ($LASTEXITCODE -ne 0) { throw "git push gagal." }
  } finally {
    Pop-Location
    Remove-Item (Join-Path $out '.git') -Recurse -Force -ErrorAction SilentlyContinue
  }
  Write-Host "Terkirim ke cabang gh-pages di $remote"
}
