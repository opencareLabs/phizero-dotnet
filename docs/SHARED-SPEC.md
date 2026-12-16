# The shared spec

The rules, the fake patients and the shared test cases live in one place:
[`spec/` in opencareLabs/phizero](https://github.com/opencareLabs/phizero/tree/main/spec).
The Python package and this .NET package both read them, so the two cannot drift.

This repository does not commit a copy. It pins one commit of opencareLabs/phizero
in [`Directory.Build.props`](../Directory.Build.props):

```xml
<PHIZeroSpecRef>b385783d975455ddeeb373d3bf5853fafc464149</PHIZeroSpecRef>
```

## What the build does

The first `dotnet build` (or `test`, `pack`) of `src/PHIZero` downloads that commit
of opencareLabs/phizero as a zip from `codeload.github.com` and copies:

| From opencareLabs/phizero | To this checkout | Used for |
|---|---|---|
| `spec/` (rules, fake patients, `cases/`, `fuzzy-golden.json`, `report-shape.yaml`, `test-policy.yaml`) | `spec/` | embedded in `PHIZero.dll` (rules, fake patients); read by the tests |
| `src/phizero/data/common_en.txt` | `spec/common_en.txt` | embedded in `PHIZero.dll` (everyday words) |

It writes the commit to `spec/.ref`. Later builds skip the download while
`spec/.ref` matches `PHIZeroSpecRef`, so they work offline. `spec/` is in
`.gitignore`. The target is `FetchPHIZeroSpec` in
[`src/PHIZero/PHIZero.csproj`](../src/PHIZero/PHIZero.csproj).

## What CI checks

The `dotnet` job in [`ci.yml`](../.github/workflows/ci.yml) builds (which fetches
the spec), checks that `spec/.ref` equals `PHIZeroSpecRef`, and runs `dotnet test`.
`SpecCaseTests` runs every case in `spec/cases/`; one failing case fails the job.

## How to bump it

1. Merge the rule or case change in opencareLabs/phizero first, with the Python
   tests passing there.
2. Here, on a branch, set `PHIZeroSpecRef` in `Directory.Build.props` to the new
   full commit SHA (or a tag such as `v0.4.0`) of opencareLabs/phizero.
3. Run `dotnet test PHIZero.slnx -c Release`. The build sees that `spec/.ref`
   differs and fetches again. Fix the .NET code until every case passes.
4. Open one pull request with the new ref and the .NET fix, and add a line to
   `CHANGELOG.md`.

Use a full 40-character SHA or a tag. A branch name such as `main` would make
builds change without a commit here.
