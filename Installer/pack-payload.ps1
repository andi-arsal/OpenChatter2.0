# Mengemas aplikasi (bin\Release) menjadi payload.llarchive memakai mesin arsip LLArchiver.exe.
# Skrip ini harus dijalankan di PowerShell yang bitnya sama dengan LLArchiver.exe, x86 atau x64 (diatur oleh build-installer.ps1).
param(
  [Parameter(Mandatory = $true)][string]$LLArchiver,
  [switch]$WithoutVoice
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

# Bridge WhatsApp ikut dipasang bila sudah dibuild (lihat README, bagian WhatsApp API).
$bridge = "$root\whatsapp-mcp\whatsapp-bridge\whatsapp-bridge.exe"
if (Test-Path $bridge) { $files['whatsapp/whatsapp-bridge.exe'] = $bridge }
else { Write-Warning "whatsapp-bridge.exe belum dibuild: fitur WhatsApp API tidak ikut dalam installer." }

# File suara (disiapkan prepare-voice.ps1) dipasang di subfolder voice di sebelah aplikasi.
$voiceFiles = [ordered]@{}
if (-not $WithoutVoice) {
  $voice = "$inst\voice"
  if (-not (Test-Path $voice)) { throw "Folder voice belum ada. Jalankan prepare-voice.ps1." }
  foreach ($f in Get-ChildItem $voice -Recurse -File | Sort-Object FullName) {
    $name = 'voice/' + $f.FullName.Substring($voice.Length + 1).Replace([string][char]92, '/')
    # Teks lisensi masuk blok pertama karena dibaca saat wizard dibuka.
    if ($name -match '^voice/[^/]+\.txt$') { $files[$name] = $f.FullName } else { $voiceFiles[$name] = $f.FullName }
  }
}

# Avatar 3D bawaan untuk panggilan suara (folder avatars di samping aplikasi).
$avatarFiles = [ordered]@{}
if (Test-Path "$root\Avatars") {
  foreach ($f in Get-ChildItem "$root\Avatars" -File | Where-Object { $_.Extension -in '.vrm', '.txt' } | Sort-Object Name) {
    $avatarFiles['avatars/' + $f.Name] = $f.FullName
  }
}

# pakai mesin arsip dari LLArchiver.exe (DLL pendukung dimuat dari dalam exe lewat EmbeddedAssemblies)
$asm = [Reflection.Assembly]::LoadFrom($LLArchiver)
$asm.GetType('LLArchiver.EmbeddedAssemblies').GetMethod('Install', [Reflection.BindingFlags]'Public,NonPublic,Static').Invoke($null, $null) | Out-Null
$tItem = $asm.GetType('LLArchiver.Archives.AddItem')
$tList = [Collections.Generic.List``1].MakeGenericType($tItem)
function New-ItemList($map) {
  $items = [Activator]::CreateInstance($tList)
  foreach ($name in $map.Keys) {
    if (-not (Test-Path $map[$name])) { throw "File tidak ditemukan: $($map[$name]). Build aplikasi dulu." }
    $it = [Activator]::CreateInstance($tItem)
    $it.DiskPath = (Resolve-Path $map[$name]).Path
    $it.ArchivePath = $name
    $items.Add($it)
    Write-Host "   + $name"
  }
  , $items
}
$tLla = $asm.GetType('LLArchiver.Archives.LlaArchive')
$tLla.GetMethod('CreateEmpty').Invoke($null, @($pkg, $null)) | Out-Null
$arc = $tLla.GetMethod('Open').Invoke($null, @($pkg, $null))
$ctx = $asm.GetType('LLArchiver.Archives.OpContext').GetField('None').GetValue($null)
$level = 3 -bor 0x100   # Terbaik + solid (satu blok LZMA)
$arc.Add((New-ItemList $files), $level, $ctx)
$arc.Dispose()
if ($voiceFiles.Count -gt 0) {
  $arc = $tLla.GetMethod('Open').Invoke($null, @($pkg, $null))
  # Model int8 hampir tidak bisa dipadatkan lagi: tingkat ringan tanpa blok solid agar pemasangan cepat.
  $arc.Add((New-ItemList $voiceFiles), 1, $ctx)
  $arc.Dispose()
}
if ($avatarFiles.Count -gt 0) {
  # VRM sudah terkompresi (tekstur PNG): tingkat ringan agar pemasangan cepat.
  $arc = $tLla.GetMethod('Open').Invoke($null, @($pkg, $null))
  $arc.Add((New-ItemList $avatarFiles), 1, $ctx)
  $arc.Dispose()
}
