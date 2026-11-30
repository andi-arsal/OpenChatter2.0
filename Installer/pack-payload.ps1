# Mengemas aplikasi (bin\Release) menjadi payload.llarchive memakai mesin arsip LLArchiver.exe.
# LLArchiver.exe adalah x86, jadi skrip ini harus dijalankan di PowerShell 32-bit (diatur oleh build-installer.ps1).
param(
  [Parameter(Mandatory = $true)][string]$LLArchiver
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$inst = $PSScriptRoot
$rel = "$root\bin\Release"
$pkg = "$inst\payload.llarchive"
if (Test-Path $pkg) { Remove-Item $pkg -Force }

# Daftar file ditulis eksplisit: bin\Release juga berisi PDB dan sisa ClickOnce (app.publish) yang tidak boleh ikut.
$files = [ordered]@{
  'OpenChatter2.0.exe'        = "$rel\OpenChatter2.0.exe"
  'OpenChatter2.0.exe.config' = "$rel\OpenChatter2.0.exe.config"
}
# Disertakan hanya bila ada. LICENSE.txt juga memunculkan halaman persetujuan lisensi di installer.
foreach ($optional in 'LICENSE.txt', 'THIRD-PARTY-NOTICES.txt') {
  if (Test-Path "$root\$optional") { $files[$optional] = "$root\$optional" }
}

# pakai mesin arsip dari LLArchiver.exe (DLL pendukung dimuat dari dalam exe lewat EmbeddedAssemblies)
$asm = [Reflection.Assembly]::LoadFrom($LLArchiver)
$asm.GetType('LLArchiver.EmbeddedAssemblies').GetMethod('Install', [Reflection.BindingFlags]'Public,NonPublic,Static').Invoke($null, $null) | Out-Null
$tItem = $asm.GetType('LLArchiver.Archives.AddItem')
$tList = [Collections.Generic.List``1].MakeGenericType($tItem)
$items = [Activator]::CreateInstance($tList)
foreach ($name in $files.Keys) {
  if (-not (Test-Path $files[$name])) { throw "File tidak ditemukan: $($files[$name]). Build aplikasi dulu." }
  $it = [Activator]::CreateInstance($tItem)
  $it.DiskPath = (Resolve-Path $files[$name]).Path
  $it.ArchivePath = $name
  $items.Add($it)
  Write-Host "   + $name"
}
$tLla = $asm.GetType('LLArchiver.Archives.LlaArchive')
$tLla.GetMethod('CreateEmpty').Invoke($null, @($pkg, $null)) | Out-Null
$arc = $tLla.GetMethod('Open').Invoke($null, @($pkg, $null))
$ctx = $asm.GetType('LLArchiver.Archives.OpContext').GetField('None').GetValue($null)
$level = 3 -bor 0x100   # Terbaik + solid (satu blok LZMA)
$arc.Add($items, $level, $ctx)
$arc.Dispose()
