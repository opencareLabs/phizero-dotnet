# .NET v0.4: 5 guarded runs + 1 unguarded run through Semantic Kernel (PHIZero kernel filters) with the
# real local model (Qwen3-4B-Instruct-2507, llama.cpp, CPU). Folders: demo-dotnet\runs\v04sk-N-guarded,
# demo-dotnet\runs\v04sk-unguarded. Fake data only, no route out.
$here = $PSScriptRoot
& "$here\run.ps1" -Rebuild -Chat sk -Runs guarded -RunTag 'v04sk-1-'
foreach ($n in 2..5) { & "$here\run.ps1" -Chat sk -Runs guarded -RunTag "v04sk-$n-" }
& "$here\run.ps1" -Chat sk -Runs unguarded -RunTag 'v04sk-'
"v04 sk runs done"
