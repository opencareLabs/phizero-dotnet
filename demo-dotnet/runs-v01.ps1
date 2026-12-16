# .NET v0.1: 5 guarded runs + 1 unguarded run with the real local model (Qwen3-4B-Instruct-2507, llama.cpp, CPU).
# Each run's folder: demo-dotnet\runs\v01-N-guarded, demo-dotnet\runs\v01-unguarded. Fake data only, no route out.
$here = $PSScriptRoot
& "$here\run.ps1" -Rebuild -Runs guarded -RunTag 'v01-1-'
foreach ($n in 2..5) { & "$here\run.ps1" -Runs guarded -RunTag "v01-$n-" }
& "$here\run.ps1" -Runs unguarded -RunTag 'v01-'
"v01 runs done"
