#!/usr/bin/env bash
# CycloneDX SBOM for the .NET solution, then the licence gate.
# Used by .github/workflows/supply-chain.yml (every PR and push to main) and release.yml (tags).
#   bash tools/sbom.sh [out-dir]      # needs the .NET 10 SDK and python3 on PATH
set -euo pipefail

out=${1:-out/sbom}
work=.sbom
mkdir -p "$out" "$work"
version=$(sed -n 's:.*<Version>\(.*\)</Version>.*:\1:p' Directory.Build.props)

# Every package of the solution except the test project.
dotnet tool install CycloneDX --version 6.3.2 --tool-path "$work/dntools" > /dev/null
"$work/dntools/dotnet-CycloneDX" PHIZero.slnx -t -F Json -o "$out" \
  -fn "phizero-dotnet-$version.cdx.json" -sn PHIZero -sv "$version"

python3 tools/license_check.py --cyclonedx "$out/phizero-dotnet-$version.cdx.json"
