# Menyiapkan file suara yang disertakan di dalam installer: Installer\voice\
# Versi dan SHA-256 sama dengan yang dipakai aplikasi (Core\SpeechEngine.cs dan Core\SherpaRuntime.cs).
# Dipanggil oleh build-installer.ps1.
# Unduhan disimpan di Installer\voice-cache\ sehingga hanya sekali.
$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
[Net.ServicePointManager]::SecurityProtocol = [Net.ServicePointManager]::SecurityProtocol -bor [Net.SecurityProtocolType]::Tls12
$inst = $PSScriptRoot
$core = Split-Path -Parent $inst
$engine = Get-Content (Join-Path $core 'Core\SpeechEngine.cs') -Raw
$runtimeSource = Get-Content (Join-Path $core 'Core\SherpaRuntime.cs') -Raw
function Get-Constant([string]$source, [string]$file, [string]$name) {
  if ($source -notmatch "const string $name = `"([^`"]+)`"") { throw "Konstanta $name tidak ditemukan di $file" }
  $Matches[1]
}
$model = Get-Constant $engine 'SpeechEngine.cs' 'ModelName'
$runtimeVersion = Get-Constant $runtimeSource 'SherpaRuntime.cs' 'Version'
$downloads = @(
  @{ File = 'model.tar.bz2'; Sha = Get-Constant $engine 'SpeechEngine.cs' 'ModelSha256'
     Url = "https://github.com/k2-fsa/sherpa-onnx/releases/download/tts-models/$model.tar.bz2" },
  @{ File = "runtime-$runtimeVersion.nupkg"; Sha = Get-Constant $runtimeSource 'SherpaRuntime.cs' 'Sha256'
     Url = "https://api.nuget.org/v3-flatcontainer/org.k2fsa.sherpa.onnx.runtime.win-x64/$runtimeVersion/org.k2fsa.sherpa.onnx.runtime.win-x64.$runtimeVersion.nupkg" })

$cache = Join-Path $inst 'voice-cache'
New-Item -ItemType Directory -Force $cache | Out-Null
foreach ($item in $downloads) {
  $path = Join-Path $cache $item.File
  if (-not (Test-Path $path) -or (Get-FileHash $path).Hash -ne $item.Sha) {
    Write-Host "   mengunduh $($item.File)..."
    Invoke-WebRequest -Uri $item.Url -OutFile $path -UseBasicParsing
  }
  if ((Get-FileHash $path).Hash -ne $item.Sha) { throw "Checksum tidak cocok: $($item.File)" }
}

# Disusun ulang dari unduhan terverifikasi setiap kali, agar isinya pasti.
$voice = Join-Path $inst 'voice'
if (Test-Path $voice) { Remove-Item $voice -Recurse -Force }
$runtime = Join-Path $voice "runtime-$runtimeVersion"
New-Item -ItemType Directory -Force $runtime | Out-Null

& "$env:WINDIR\System32\tar.exe" -xf (Join-Path $cache 'model.tar.bz2') -C $voice
if ($LASTEXITCODE -ne 0) { throw "Ekstrak model gagal." }

Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = [IO.Compression.ZipFile]::OpenRead((Join-Path $cache "runtime-$runtimeVersion.nupkg"))
try {
  foreach ($dll in 'onnxruntime.dll', 'sherpa-onnx-c-api.dll') {
    $entry = $zip.GetEntry("runtimes/win-x64/native/$dll")
    if (-not $entry) { throw "$dll tidak ada di paket." }
    [IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path $runtime $dll))
  }
} finally { $zip.Dispose() }

Copy-Item (Join-Path $inst 'voice-licenses\*.txt') $voice
Write-Host ("   voice\ siap: {0:N0} MB" -f ((Get-ChildItem $voice -Recurse -File | Measure-Object Length -Sum).Sum / 1MB))
