# Membuat Installer\Output\OpenChatter-Setup.exe
#   1) build solution Release  2) kemas aplikasi menjadi payload.llarchive  3) bangun installer (payload tertanam)
# Jalankan:  powershell -ExecutionPolicy Bypass -File Installer\build-installer.ps1
# Butuh LLArchiver.exe (mesin pengemas). Bila lokasinya berbeda:  -LLArchiver "C:\...\LLArchiver.exe"
# Model suara ikut disertakan (installer +/- 130 MB). Untuk installer kecil tanpa suara: -WithoutVoice
param(
  [string]$LLArchiver = $env:LLARCHIVER_EXE,
  [switch]$WithoutVoice
)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$inst = $PSScriptRoot

$archiverCandidates = @(
  $LLArchiver,
  "D:\Documents\SharpDevelop Projects\LLArchiver\bin\Release\LLArchiver.exe",
  "${env:ProgramFiles(x86)}\LLArchiver\LLArchiver.exe",
  "$env:LOCALAPPDATA\Programs\LLArchiver\LLArchiver.exe")
if ($LLArchiver -and -not (Test-Path $LLArchiver)) { throw "LLArchiver tidak ditemukan: $LLArchiver" }
$LLArchiver = $archiverCandidates | Where-Object { $_ -and (Test-Path $_) } | Select-Object -First 1
if (-not $LLArchiver) { throw "LLArchiver.exe tidak ditemukan. Gunakan -LLArchiver atau variabel LLARCHIVER_EXE." }
Write-Host "LLArchiver: $LLArchiver"

# MSBuild: Visual Studio 2022 Build Tools / VS 2022 / VS 2019
$candidates = @(
  "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2022\BuildTools\MSBuild\Current\Bin\MSBuild.exe",
  "${env:ProgramFiles}\Microsoft Visual Studio\2022\Community\MSBuild\Current\Bin\MSBuild.exe",
  "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2019\Community\MSBuild\Current\Bin\MSBuild.exe",
  "${env:ProgramFiles(x86)}\Microsoft Visual Studio\2019\BuildTools\MSBuild\Current\Bin\MSBuild.exe")
$msbuild = $candidates | Where-Object { Test-Path $_ } | Select-Object -First 1
if (-not $msbuild) { throw "MSBuild tidak ditemukan." }
Write-Host "MSBuild: $msbuild"

# Tanda tangan digital (Authenticode): aplikasi ditandatangani SEBELUM dikemas, installer sesudah dibangun
# (Uninstall.exe adalah salinan installer, jadi ikut bertanda tangan). Pilih sertifikat CA lewat variabel lingkungan:
#   SIGN_PFX + SIGN_PFX_PASSWORD   : berkas .pfx (sertifikat OV/EV dari CA)
#   SIGN_THUMBPRINT                : sertifikat di Windows cert store / token USB / cloud
#   SIGN_AZURE_DLIB + SIGN_AZURE_META : Azure Trusted Signing (Artifact Signing)
# Tanpa SIGN_*: dipakai sertifikat self-signed pembuat BILA sudah ada di komputer ini (lihat sign-selfsigned.ps1).
# Hanya sertifikat CA yang membuat SmartScreen menampilkan nama penerbit.
$ts = if ($env:SIGN_TIMESTAMP_URL) { $env:SIGN_TIMESTAMP_URL } else { 'http://timestamp.digicert.com' }
$signArgs = $null
if ($env:SIGN_AZURE_DLIB -and $env:SIGN_AZURE_META) {
  $signArgs = @('sign','/v','/fd','SHA256','/tr','http://timestamp.acs.microsoft.com','/td','SHA256','/dlib',$env:SIGN_AZURE_DLIB,'/dmdf',$env:SIGN_AZURE_META)
} elseif ($env:SIGN_PFX) {
  $signArgs = @('sign','/v','/fd','SHA256','/tr',$ts,'/td','SHA256','/f',$env:SIGN_PFX,'/p',$env:SIGN_PFX_PASSWORD)
} elseif ($env:SIGN_THUMBPRINT) {
  $signArgs = @('sign','/v','/fd','SHA256','/tr',$ts,'/td','SHA256','/sha1',$env:SIGN_THUMBPRINT)
}
$signtool = $null
if ($signArgs) {
  $signtool = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\*\x64\signtool.exe" -ErrorAction SilentlyContinue |
    Sort-Object FullName -Descending | Select-Object -First 1 -ExpandProperty FullName
  if (-not $signtool) { throw "signtool.exe tidak ditemukan (pasang Windows SDK)." }
}
$selfSigned = (-not $signArgs) -and [bool](Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
  Where-Object { $_.Subject -eq 'CN=Andi Arsal Nur (Self-Signed), O=OpenChatter' -and $_.NotAfter -gt (Get-Date).AddDays(1) -and $_.HasPrivateKey })
if (-not $signArgs -and -not $selfSigned) {
  Write-Warning "Tidak ada sertifikat: aplikasi dan installer TIDAK ditandatangani, SmartScreen akan memperingatkan."
}

function Invoke-Signing([string[]]$files, [string]$description) {
  foreach ($f in $files) {
    if ($signArgs) {
      & $signtool @signArgs /d $description $f
      if ($LASTEXITCODE -ne 0) { throw "Penandatanganan gagal: $f" }
      & $signtool verify /pa /v $f
      if ($LASTEXITCODE -ne 0) { throw "Verifikasi tanda tangan gagal: $f" }
    } elseif ($selfSigned) {
      & "$inst\sign-selfsigned.ps1" -File $f -TimestampUrl $ts
    }
  }
}

Write-Host "1) Build aplikasi (Release)..."
& $msbuild "$root\OpenChatter2.0.sln" -nologo -v:m -p:Configuration=Release -t:Rebuild
if ($LASTEXITCODE -ne 0) { throw "Build aplikasi gagal." }

Invoke-Signing @("$root\bin\Release\OpenChatter2.0.exe") "Open Chatter"

if (-not $WithoutVoice) {
  Write-Host "   Menyiapkan file suara..."
  & "$inst\prepare-voice.ps1"
}

# Uninstaller kecil tanpa payload, agar folder instalasi tidak menyimpan salinan installer yang besar.
Write-Host "   Membangun uninstaller..."
& $msbuild "$inst\OpenChatter.Setup.csproj" -nologo -v:m -p:Configuration=Release -p:UninstallerOnly=true -t:Rebuild
if ($LASTEXITCODE -ne 0) { throw "Build uninstaller gagal." }
Invoke-Signing @("$inst\obj\uninstaller\out\Uninstall.exe") "Open Chatter Uninstall"

Write-Host "2) Mengemas payload.llarchive (dikompres dengan LLArchiver, LZMA solid)..."
# LLArchiver.exe bisa x86 atau x64; PowerShell yang memuatnya harus sama bitnya.
$ps32 = "powershell.exe"
$archiverArch = [Reflection.AssemblyName]::GetAssemblyName($LLArchiver).ProcessorArchitecture
$ps32Path = "$env:WINDIR\SysWOW64\WindowsPowerShell\v1.0\powershell.exe"
if ($archiverArch -eq 'X86' -and (Test-Path $ps32Path)) { $ps32 = $ps32Path }
$packArgs = @('-LLArchiver', $LLArchiver)
if ($WithoutVoice) { $packArgs += '-WithoutVoice' }
& $ps32 -NoProfile -ExecutionPolicy Bypass -File "$inst\pack-payload.ps1" @packArgs
if ($LASTEXITCODE -ne 0 -or -not (Test-Path "$inst\payload.llarchive")) { throw "Pengemasan payload gagal." }

Write-Host "3) Membangun installer..."
& $msbuild "$inst\OpenChatter.Setup.csproj" -nologo -v:m -p:Configuration=Release -t:Rebuild
if ($LASTEXITCODE -ne 0) { throw "Build installer gagal." }

$out = "$inst\Output\OpenChatter-Setup.exe"

Invoke-Signing @($out) "Open Chatter Setup"

Write-Host ("Selesai: {0}  ({1:N1} MB)" -f $out, ((Get-Item $out).Length / 1MB))
