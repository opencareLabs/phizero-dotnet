# Smoke test for the clinic chat example. $0, fake data only, no route out.
#   powershell -File examples\dotnet-azure-chat\smoke.ps1 [-Runs 1]
# llama.cpp (Qwen3-4B-Instruct-2507 Q4_K_M, CPU, tool calls on) and the app (linux-x64 publish in the
# .NET 10 runtime image) share a Docker --internal network. The app runs script.txt, then checks
# what reached the model and every connection it opened. Azure is never called.
# Needs: the GGUF in demo\models of a clone of opencareLabs/phizero (its demo/run.ps1 downloads it;`r`n#   -PythonRepo, default ..\phizero next to this repo) and the NER model in models\bert-base-NER.
param([int]$Runs = 1, [string]$PythonRepo = '')
$ErrorActionPreference = 'Continue'  # docker writes progress to stderr; exit codes are checked
$here = $PSScriptRoot
$root = Resolve-Path "$here\..\.."
if (-not $PythonRepo) { $PythonRepo = Join-Path (Split-Path $root -Parent) 'phizero' }
$models = "$PythonRepo\demo\models"
$ner = "$root\models\bert-base-NER"
$gguf = 'qwen3-4b-instruct-2507-q4_k_m.gguf'
$net = 'phz-chat'
foreach ($f in "$models\$gguf", "$ner\vocab.txt") { if (-not (Test-Path $f)) { throw "missing $f" } }
$pub = "$here\bin\publish"
dotnet publish "$here\ClinicChat.csproj" -c Release -r linux-x64 --self-contained false -o $pub -v q --nologo
if ($LASTEXITCODE) { throw 'publish failed' }

docker rm -f phz-chat-llama 2>$null | Out-Null
docker network rm $net 2>$null | Out-Null
docker network create --internal $net | Out-Null
$codes = @()
try {
  docker run -d --name phz-chat-llama --network $net --network-alias llama -v "${models}:/models:ro" ghcr.io/ggml-org/llama.cpp:server `
    -m "/models/$gguf" --host 0.0.0.0 --port 8080 -c 8192 -t 6 --parallel 1 --jinja --no-webui | Out-Null
  for ($i = 0; $i -lt 300; $i++) {  # llama.cpp logs this line once the model is loaded
    if ((docker logs phz-chat-llama 2>&1 | Out-String) -match 'server is listening') { break }; Start-Sleep 2
  }
  foreach ($n in 1..$Runs) {
    $out = "$here\runs\run-$n"; Remove-Item -Recurse -Force $out -ErrorAction SilentlyContinue; New-Item -ItemType Directory -Force $out | Out-Null
    docker run --rm --network $net -e Chat__Provider=local -e Chat__Local__Endpoint=http://llama:8080/v1 -e CLINICCHAT_OUT=/out `
      -e PHIZERO_NER_MODEL=/ner -e DOTNET_CLI_TELEMETRY_OPTOUT=1 -v "${pub}:/app:ro" -v "${ner}:/ner:ro" -v "${out}:/out" -w /app `
      mcr.microsoft.com/dotnet/runtime:10.0 dotnet ClinicChat.dll --script /app/script.txt
    $codes += $LASTEXITCODE
  }
} finally {
  docker rm -f phz-chat-llama 2>$null | Out-Null
  docker network rm $net 2>$null | Out-Null
}
"exit codes: $($codes -join ', ')"
if ($codes | Where-Object { $_ -ne 0 }) { exit 1 }
