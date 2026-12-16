# Pack the .NET packages, install them from a local folder feed into a fresh throwaway console app,
# and run a smoke test. Nothing is published. Fake data only.
#   powershell -File tools\nuget-local-smoke.ps1 [-Work <folder>]
# Needs the .NET 10 SDK and the NER model (PHIZERO_NER_MODEL, else dotnet\models\bert-base-NER).
# Restore still downloads the packages' own dependencies from nuget.org.
param([string]$Work = (Join-Path $env:TEMP "phizero-nuget-smoke-$(Get-Date -Format yyyyMMddHHmmss)"))
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
$feed = Join-Path $Work 'feed'
$app = Join-Path $Work 'app'
$tools = Join-Path $Work 'tools'
$ner = if ($env:PHIZERO_NER_MODEL) { $env:PHIZERO_NER_MODEL } else { Join-Path $root 'dotnet\models\bert-base-NER' }
if (-not (Test-Path (Join-Path $ner 'vocab.txt'))) { throw "NER model not found at $ner (see README: .NET)" }
New-Item -ItemType Directory -Force $feed, $app | Out-Null

$ver = ([xml](Get-Content (Join-Path $root 'dotnet\Directory.Build.props'))).Project.PropertyGroup.Version
foreach ($p in 'PHIZero', 'PHIZero.Azure', 'PHIZero.Cli') {
  dotnet pack (Join-Path $root "dotnet\src\$p\$p.csproj") -c Release -o $feed -v q --nologo
  if ($LASTEXITCODE) { throw "pack $p failed" }
}
Get-ChildItem $feed -Filter *.nupkg | ForEach-Object { "packed $($_.Name) $([math]::Round($_.Length / 1KB)) KiB" }

# a fresh app that knows only the local feed (for PHIZero*) and nuget.org (for their dependencies)
@"
<?xml version="1.0" encoding="utf-8"?>
<configuration>
  <packageSources>
    <clear />
    <add key="local" value="$feed" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="PHIZero*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -Encoding utf8 (Join-Path $Work 'nuget.config')
Push-Location $app
try {
  dotnet new console -n SmokeApp -o . --force | Out-Null
  if ($LASTEXITCODE) { throw "dotnet new failed" }
  foreach ($pkg in "PHIZero@$ver", "PHIZero.Azure@$ver", 'Microsoft.Extensions.AI@11.1.0', 'Microsoft.SemanticKernel.Core@1.83.0') {
    $n, $v = $pkg -split '@'
    dotnet add package $n --version $v | Out-Null
    if ($LASTEXITCODE) { throw "add package $pkg failed" }
  }
  Copy-Item (Join-Path $PSScriptRoot 'nuget-smoke\Program.cs') .\Program.cs -Force
  Copy-Item (Join-Path $root 'examples\policy.yaml') .\policy.yaml -Force
  $env:PHIZERO_NER_MODEL = (Resolve-Path $ner).Path
  dotnet run -c Release --nologo
  if ($LASTEXITCODE) { throw "smoke test failed" }
  $resolved = Select-String -Path obj\project.assets.json -Pattern '"PHIZero(\.Azure)?/[^"]+"' | Select-Object -First 2 | ForEach-Object { $_.Matches[0].Value }
  "resolved from the local feed: $($resolved -join ', ')"
}
finally { Pop-Location }

# the CLI as a dotnet tool, from the same feed
dotnet tool install PHIZero.Cli --version $ver --tool-path $tools --add-source $feed --ignore-failed-sources | Out-Null
if ($LASTEXITCODE) { throw "tool install failed" }
& (Join-Path $tools 'phizero.exe') check (Join-Path $root 'examples\policy.yaml')
if ($LASTEXITCODE) { throw "phizero check failed" }
"SMOKE: PASS (work folder $Work)"
