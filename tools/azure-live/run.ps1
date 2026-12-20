# Live cloud test: Azure Speech (F0) / Fish Audio STT+TTS and Azure de-identification, fake patients only.
#   powershell -File tools\azure-live\run.ps1 -Work DIR [-Runs azure-local,azure-deid,...] [-Patients 3] [-PythonRepo ..\phizero] [-Kokoro DIR]
# DIR must hold turns.json and audio\ (make_audio.py, Kokoro, --network none); fish-audio\ is made on first use.
# Keys go into this process only: the Speech key from `az cognitiveservices account keys list`, the Fish Audio key from
# FISH_API_KEY or the fishvoice DPAPI file. Never printed. The model runs locally (llama.cpp, CPU, 127.0.0.1 only).
param([Parameter(Mandatory)][string]$Work, [string[]]$Runs = @('azure-local', 'azure-deid', 'azure-deid-only', 'azure-off'),
      [int]$Patients = 3, [string]$PythonRepo = '', [string]$ResourceGroup = 'rg-phizero', [string]$Speech = 'phizero-speech-service',
      [string]$Deid = 'phizerodeid', [string]$Kokoro = '', [string]$SpecRef = '')   # -SpecRef: test a newer shared spec commit
$ErrorActionPreference = 'Continue'
$root = Split-Path (Split-Path $PSScriptRoot -Parent) -Parent
if (-not $PythonRepo) { $PythonRepo = Join-Path (Split-Path $root -Parent) 'phizero' }
$az = (Get-Command az -ErrorAction SilentlyContinue).Source
if (-not $az) { $az = 'C:\Program Files\Microsoft SDKs\Azure\CLI2\wbin\az.cmd'; $env:PATH += ";$(Split-Path $az)" }

$matrix = @{   # name = speech, finder, guard, watch list
  'azure-local' = 'azure', 'local', 'on', 'on'; 'azure-deid' = 'azure', 'local+azure', 'on', 'on'
  'azure-deid-only' = 'azure', 'azure', 'on', 'off'; 'azure-off' = 'azure', 'local', 'off', 'off'
  'azure-plain' = 'azure', 'azure-plain', 'off', 'off'   # no PHIZero: Azure de-id Redact on each caller turn
  'fish-local' = 'fish', 'local', 'on', 'on'; 'fish-off' = 'fish', 'local', 'off', 'off'
}
$Runs = $Runs -split ',' | Where-Object { $_ }   # -File passes "a,b" as one string
foreach ($r in $Runs) { if (-not $matrix.ContainsKey($r)) { throw "unknown run '$r' (one of: $($matrix.Keys -join ', '))" } }
$needAzure = $Runs | Where-Object { $matrix[$_][0] -eq 'azure' }
$needFish = $Runs | Where-Object { $matrix[$_][0] -eq 'fish' }
if ($needAzure) {
  $sku = & $az cognitiveservices account show -g $ResourceGroup -n $Speech --query sku.name -o tsv
  if ($sku -ne 'F0') { throw "Speech resource is on $sku, not F0: stopping (no paid tier)" }
  $env:AZURE_SPEECH_KEY = & $az cognitiveservices account keys list -g $ResourceGroup -n $Speech --query key1 -o tsv
}
$deidUrl = & $az resource show -g $ResourceGroup -n $Deid --resource-type Microsoft.HealthDataAIServices/deidServices --query properties.serviceUrl -o tsv
if ($needFish -and -not $env:FISH_API_KEY) {
  Add-Type -AssemblyName System.Security
  $enc = [IO.File]::ReadAllBytes("$env:APPDATA\aitecharchive\fish.dpapi")
  $env:FISH_API_KEY = [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect($enc, $null, 'CurrentUser')).Trim()
}

$exe = "$PSScriptRoot\bin\Release\net10.0\PHIZero.AzureLive.exe"
$specArg = if ($SpecRef) { @("-p:PHIZeroSpecRef=$SpecRef") } else { @() }
dotnet build "$PSScriptRoot" -c Release -v q -nologo @specArg | Out-Null
if ($needFish -and -not (Test-Path "$Work\fish-audio")) { & $exe --make-audio fish --work $Work --audio "$Work\fish-audio" }

docker rm -f phz-live-llama 2>$null | Out-Null
docker run -d --name phz-live-llama -p 127.0.0.1:8080:8080 -v "$PythonRepo\demo\models:/models:ro" ghcr.io/ggml-org/llama.cpp:server `
  -m /models/qwen3-4b-instruct-2507-q4_k_m.gguf --host 0.0.0.0 --port 8080 -c 8192 -t 6 --parallel 1 --no-webui | Out-Null
try {
  for ($i = 0; $i -lt 120; $i++) { try { if ((Invoke-WebRequest http://127.0.0.1:8080/health -UseBasicParsing -TimeoutSec 2).StatusCode -eq 200) { break } } catch { Start-Sleep 2 } }
  foreach ($r in $Runs) {
    $s, $f, $g, $w = $matrix[$r]
    $audio = if ($s -eq 'fish') { "$Work\fish-audio" } else { "$Work\audio" }
    $voice = if ($Kokoro) { @('--kokoro', (Resolve-Path $Kokoro).Path) } else { @() }   # local-kokoro speaks the PHI sentences
    & $exe --work $Work --audio $audio --out "$Work\runs\$r" --speech $s --finder $f --guard $g --watch $w --patients $Patients --deid-endpoint $deidUrl @voice
    if ($LASTEXITCODE -ne 0) { throw "run $r failed" }
  }
} finally {
  docker rm -f phz-live-llama | Out-Null
  Remove-Item Env:AZURE_SPEECH_KEY, Env:FISH_API_KEY -ErrorAction SilentlyContinue
}
