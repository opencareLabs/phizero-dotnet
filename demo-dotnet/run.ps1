# PHIZero .NET demo. $0, fake data only, no route out.  powershell -File demo-dotnet\run.ps1 [-Rebuild] [-Runs guarded,unguarded] [-RunTag x-]
# The agent is .NET: Whisper.net STT (ggml base.en), the PHIZero IChatClient guard, ILogger/OpenTelemetry scrub,
# TTS routing. The model server (llama.cpp, Qwen3-4B-Instruct-2507 Q4_K_M, CPU), the "cloud" LLM and TTS vendor
# stubs, the local Piper TTS and the fake caller reuse the Python demo image (demo/run.ps1 in a clone of opencareLabs/phizero builds it; -PythonRepo points to that clone, default ..\phizero).
# 1) control: egress probes on a normal Docker network (proves the probes can see the internet)
# 2) guarded: everything on an --internal network, PHIZero on
# 3) unguarded: same, PHIZero off (shows the leak scan is not blind)
# -Chat sk: the agent calls the model through Semantic Kernel (PHIZero kernel filters) instead of the IChatClient guard.
param([switch]$Rebuild, [string[]]$Runs = @('guarded', 'unguarded'), [int]$Patients = 3, [string]$RunTag = '',
      [ValidateSet('meai', 'sk')][string]$Chat = 'meai', [string]$PythonRepo = '')
$ErrorActionPreference = 'Continue'
$here = $PSScriptRoot
$root = Split-Path $here -Parent
if (-not $PythonRepo) { $PythonRepo = Join-Path (Split-Path $root -Parent) 'phizero' }
$pyImg = 'phizero-demo:0.3'
$img = 'phizero-dotnet-demo:0.1'
$llamaImg = 'ghcr.io/ggml-org/llama.cpp:server'
$gguf = 'qwen3-4b-instruct-2507-q4_k_m.gguf'
$net = 'phz-int'
$pyModels = "$PythonRepo\demo\models" # Piper voice + the GGUF model (phizero demo/run.ps1 sets these up)
$netModels = "$root\models"          # bert-base-NER (ONNX) + ggml-base.en.bin (Whisper.net)

foreach ($f in "$pyModels\$gguf", "$pyModels\en_US-lessac-medium.onnx", "$netModels\ggml-base.en.bin", "$netModels\bert-base-NER\vocab.txt") {
  if (-not (Test-Path $f)) { throw "missing $f (see README.md: Demo)" }
}
if (-not (docker images -q $pyImg)) { throw "$pyImg not built; run demo\run.ps1 -Rebuild once in $PythonRepo" }
if ($Rebuild -or -not (docker images -q $img)) {
  Remove-Item -Recurse -Force "$here\build" -ErrorAction SilentlyContinue
  dotnet publish "$here\agent" -c Release -r linux-x64 --self-contained false -o "$here\build\agent" -v q
  dotnet publish "$root\src\PHIZero.Cli" -c Release -r linux-x64 --self-contained false -o "$here\build\cli" -v q
  docker build -t $img -f "$here\Dockerfile" $root
}

function Fresh($name) {
  $d = "$here\runs\$RunTag$name"; Remove-Item -Recurse -Force $d -ErrorAction SilentlyContinue
  New-Item -ItemType Directory -Force "$d\out", "$d\vault", "$d\export" | Out-Null; return $d
}
function Cleanup { docker rm -f phz-agent phz-llm phz-llama phz-cloudtts phz-localtts phz-caller 2>$null | Out-Null }
$app = @('-v', "$here\app\gen_certs.py:/app/gen_certs.py:ro", '-v', "$here\app\localtts.py:/app/localtts.py:ro",
         '-v', "$here\app\overmask_demo.py:/app/overmask_demo.py:ro", '-v', "$here\policy.yaml:/app/policy.yaml:ro")

# certs + a fresh transcript key (both throwaway, demo only)
$certs = "$here\certs"; Remove-Item -Recurse -Force $certs -ErrorAction SilentlyContinue; New-Item -ItemType Directory $certs | Out-Null
docker run --rm --network none -v "${certs}:/certs" @app $pyImg python gen_certs.py
$tkey = (docker run --rm --network none $pyImg phizero keygen).Trim()
New-Item -ItemType Directory -Force "$here\runs" | Out-Null

Cleanup
docker network rm $net 2>$null | Out-Null
docker network create --internal --subnet 172.31.0.0/24 $net | Out-Null
docker network inspect $net --format 'network={{.Name}} internal={{.Internal}}'

# 1) control
$c = Fresh 'control'
docker run --rm --name phz-caller -e MODE=probe -v "${c}\out:/out" -v "${certs}:/certs:ro" $pyImg python caller.py

foreach ($run in $Runs) {
  $d = Fresh $run
  Copy-Item "$c\out\probe.json" "$d\out\control-probe.json"
  New-Item -ItemType File -Force "$d\out\llm-replies.jsonl" | Out-Null
  "{""mode"": ""local:$gguf"", ""agent"": ""dotnet"", ""chat"": ""$Chat""}" | Out-File -Encoding ascii "$d\out\llm-mode.json"
  $on = if ($run -eq 'guarded') { 'on' } else { 'off' }
  $patients = if ($run -eq 'guarded') { "$Patients" } else { '1' }
  $io = @('-v', "${d}\out:/out", '-v', "${d}\vault:/vault", '-v', "${d}\export:/export", '-v', "${d}:/rundir", '-v', "${certs}:/certs:ro")
  $py = $io + @('-v', "${pyModels}:/models:ro") + $app
  Cleanup
  # the model server: CPU only, model file read-only, no route out
  docker run -d --name phz-llama --network $net --network-alias llama -v "${pyModels}:/models:ro" $llamaImg `
    -m "/models/$gguf" --host 0.0.0.0 --port 8080 -c 8192 -t 6 --parallel 1 --no-webui | Out-Null
  docker run -d --name phz-llm --network $net --network-alias llm -e VG_ROLE=llm -e LLM_MODE=local -e VG_INTERNAL_NAMES=agent,llm,cloudtts,localtts @py $pyImg python llm_stub.py | Out-Null
  docker exec phz-llm python wait_llama.py
  docker run -d --name phz-cloudtts --network $net --network-alias cloudtts -e VG_ROLE=cloudtts @py $pyImg python cloudtts_stub.py | Out-Null
  docker run -d --name phz-localtts --network $net --network-alias localtts -e VG_ROLE=localtts @py $pyImg python localtts.py | Out-Null
  docker run -d --name phz-agent --network $net --network-alias agent -e PHIZERO=$on -e PATIENTS=$patients -e CHAT=$Chat `
    -e PHIZERO_TRANSCRIPT_KEY=$tkey @io -v "${netModels}:/models:ro" $img | Out-Null
  $memLog = "$d\out\mem.csv"
  $mem = Start-Job -ArgumentList $memLog {
    param($f)
    while ($true) {
      docker stats --no-stream --format '{{.Name}},{{.MemUsage}}' phz-agent phz-llm phz-llama phz-cloudtts phz-localtts 2>$null | Add-Content $f
      Start-Sleep 1
    }
  }
  $sw = [Diagnostics.Stopwatch]::StartNew()
  docker run --rm --name phz-caller --network $net -e VG_ROLE=caller -e PATIENTS=$patients -e VG_INTERNAL_NAMES=agent,llm,cloudtts,localtts @py $pyImg python caller.py
  "$([int]$sw.Elapsed.TotalSeconds)" | Out-File -Encoding ascii "$d\out\wall.txt"
  Stop-Job $mem; Remove-Job $mem
  $peak = @{}
  foreach ($l in (Get-Content $memLog -ErrorAction SilentlyContinue)) {
    $n, $u = $l -split ',', 2
    if ($u -match '^([\d.]+)\s*([KMG]i?B)') {
      $mib = [double]$Matches[1] * @{ 'KiB' = 1 / 1024; 'MiB' = 1; 'GiB' = 1024; 'kB' = 1 / 1024; 'MB' = 1; 'GB' = 1024 }[$Matches[2]]
      if ($mib -gt $peak[$n]) { $peak[$n] = $mib }
    }
  }
  $peak.GetEnumerator() | ForEach-Object { "$($_.Key) peak_mib=$([math]::Round($_.Value))" } | Out-File -Encoding ascii "$d\out\mem-peak.txt"
  docker inspect phz-agent --format 'status={{.State.Status}} exit={{.State.ExitCode}} oom={{.State.OOMKilled}}' | Tee-Object "$d\out\agent-state.txt"
  docker logs phz-agent > "$d\out\agent-stdout.log" 2>&1
  docker exec phz-agent sh -c "cat /proc/net/route" > "$d\out\agent-routes.txt"
  docker logs phz-llama > "$d\out\llama-stdout.log" 2>&1
  # real TLS handshakes to each hop, from inside the network, by the .NET CLI
  docker exec phz-agent dotnet /cli/PHIZero.Cli.dll check /app/policy.yaml --probe --json /out/check.json | Tee-Object "$d\out\check.txt"
  Cleanup
  $off = @('--rm', '--network', 'none') + $py
  docker run @off -e MODE=export $pyImg python caller.py
  docker run @off $pyImg python summarize.py /rundir $run
  if ($run -eq 'guarded') { docker run @off $pyImg python overmask_demo.py /rundir }
  docker run --rm --network none @io --entrypoint dotnet $img /cli/PHIZero.Cli.dll report --policy /app/policy.yaml --hops /out/check.json `
    --ledger /out/events.jsonl --scan /out/llm-received.jsonl /out/llm-replies.jsonl /out/cloudtts-received.jsonl /out/agent.log `
    /out/agent-stdout.log /out/traces.jsonl /export /vault/transcripts --secrets /vault/secrets.json --extra /out/demo-numbers.json --out /rundir/report
}
docker network rm $net | Out-Null
Remove-Item -Recurse -Force $certs
"demo done: reports in $here\runs\${RunTag}guarded\report and $here\runs\${RunTag}unguarded\report"
