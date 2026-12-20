# Fuzzing

Two kinds, both run by `.github/workflows/fuzz.yml`:

| Kind | Tool | Where | Runs |
|---|---|---|---|
| Property-based | FsCheck 3.6 | `tests/PHIZero.Tests/FuzzPropertyTests.cs` | every `dotnet test`; 3 more rounds per pull request, 30 weekly |
| Coverage-guided | SharpFuzz 2.3 + libFuzzer (`libfuzzer-dotnet`) | `fuzz/PHIZero.Fuzz/Program.cs` | 2 min per pull request, 15 min weekly |

The coverage-guided targets match the Python package's Atheris run (`fuzz/fuzz_phizero.py` in
opencareLabs/phizero): known-value matching and rehydrate, the leak scan, spelled forms, Kokoro text steps,
every shared regex (slow-backtracking check) and sealing, plus the Twilio and ACS message parsers. No model
is loaded. Fake values only.

Run it on Linux (as CI does):

```bash
dotnet tool install --tool-path ~/sf SharpFuzz.CommandLine --version 2.3.0
curl -sSfL -o libfuzzer-dotnet https://github.com/Metalnem/libfuzzer-dotnet/releases/download/v2025.05.02.0904/libfuzzer-dotnet-ubuntu
chmod +x libfuzzer-dotnet
dotnet publish fuzz/PHIZero.Fuzz -c Release -o out/fuzz
for d in PHIZero PHIZero.Kokoro PHIZero.Telephony; do ~/sf/sharpfuzz out/fuzz/$d.dll; done
mkdir -p corpus crashes && cp fuzz/seeds/* corpus/
./libfuzzer-dotnet -max_total_time=120 -timeout=10 -artifact_prefix=crashes/ \
  --target_path=dotnet --target_arg=out/fuzz/PHIZero.Fuzz.dll corpus/
```

`python fuzz/make_seeds.py` rewrites `fuzz/seeds/`. The first byte of an input picks the target.
