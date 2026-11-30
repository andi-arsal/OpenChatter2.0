# Menandatangani satu file (bawaan: installer) dengan sertifikat buatan sendiri (self-signed) milik pembuat aplikasi.
# build-installer.ps1 memanggilnya otomatis bila sertifikat ini sudah ada. Pertama kali (membuat sertifikat), jalankan:
#   powershell -ExecutionPolicy Bypass -File Installer\sign-selfsigned.ps1
#
# Catatan: sertifikat self-signed TIDAK dipercaya Windows di komputer orang lain dan tidak
# menghilangkan peringatan SmartScreen. Untuk distribusi umum dibutuhkan sertifikat dari CA
# (lihat variabel SIGN_* di build-installer.ps1).
param(
  [string]$File = "$PSScriptRoot\Output\OpenChatter-Setup.exe",
  [string]$TimestampUrl = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
if (-not (Test-Path $File)) { throw "File tidak ditemukan: $File" }
$subject = 'CN=Andi Arsal Nur (Self-Signed), O=OpenChatter'

# pakai ulang sertifikat yang masih berlaku; buat baru bila belum ada
$cert = Get-ChildItem Cert:\CurrentUser\My -CodeSigningCert |
  Where-Object { $_.Subject -eq $subject -and $_.NotAfter -gt (Get-Date).AddDays(1) -and $_.HasPrivateKey } |
  Sort-Object NotAfter -Descending | Select-Object -First 1
if (-not $cert) {
  $cert = New-SelfSignedCertificate -Type CodeSigningCert -Subject $subject -FriendlyName 'Open Chatter code signing (self-signed)' `
    -CertStoreLocation Cert:\CurrentUser\My -KeyAlgorithm RSA -KeyLength 3072 -HashAlgorithm SHA256 -NotAfter (Get-Date).AddYears(3)
  Write-Host "Sertifikat baru dibuat: $($cert.Thumbprint)"
}

# cap waktu membuat tanda tangan tetap sah setelah sertifikat kedaluwarsa
$sig = Set-AuthenticodeSignature -FilePath $File -Certificate $cert -HashAlgorithm SHA256 -TimestampServer $TimestampUrl
if (-not $sig.SignerCertificate) { throw "Penandatanganan gagal: $($sig.StatusMessage)" }

# bagian PUBLIK sertifikat (tanpa kunci rahasia)
$cer = "$PSScriptRoot\Output\OpenChatter-SelfSigned.cer"   # selalu di Output, agar tidak ikut terkemas
New-Item -ItemType Directory -Force "$PSScriptRoot\Output" | Out-Null
Export-Certificate -Cert $cert -FilePath $cer | Out-Null

$check = Get-AuthenticodeSignature $File
Write-Host "Penanda tangan : $($check.SignerCertificate.Subject)"
Write-Host "Berlaku sampai : $($cert.NotAfter.ToString('yyyy-MM-dd'))"
Write-Host "Cap waktu      : $(if ($check.TimeStamperCertificate) { 'ada' } else { 'tidak ada' })"
Write-Host "Status Windows : $($check.Status) - $($check.StatusMessage)"
Write-Host "Sertifikat publik: $cer"
