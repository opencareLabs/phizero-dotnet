# Contributing to PHIZero for .NET

Thanks for helping. A few rules keep this project safe to work on in public.
Everyone here follows the [Code of Conduct](CODE_OF_CONDUCT.md).

## Fake data only

* Never put real patient data in an issue, a pull request, a test, a fixture,
  a log or a recording. That includes your own name and phone number.
* Use `Evals.FakePatients(n)`, the patients in `spec/fake-patients.yaml`, or
  invent clearly fake values (phone numbers in the 555 range).
* Security bugs and PHI leaks go through [SECURITY.md](SECURITY.md), not public issues.

## Set up

Needs the .NET 10 SDK and the local NER model (MIT, about 104 MiB). The
download commands are in the [README quick start](README.md#quick-start). Then:

```bash
export PHIZERO_NER_MODEL=$PWD/models/bert-base-NER   # PowerShell: $env:PHIZERO_NER_MODEL = ...
dotnet build PHIZero.slnx -c Release
dotnet test PHIZero.slnx -c Release
```

The first build downloads the shared spec from opencareLabs/phizero into
`spec/` (see [docs/SHARED-SPEC.md](docs/SHARED-SPEC.md)). Later builds work offline.

## The shared spec rule

`spec/rules.yaml` and `spec/cases/` belong to
[opencareLabs/phizero](https://github.com/opencareLabs/phizero/tree/main/spec)
and are read by both libraries. **Both implementations must pass every `spec/`
case.**

* A change to a rule or a case goes to opencareLabs/phizero first, with the
  Python tests passing there.
* Then a pull request here bumps `PHIZeroSpecRef` in `Directory.Build.props` and
  makes the .NET side pass. CI fails if any shared case fails.
* If you only work in .NET, say so in the PR; a maintainer can port the Python
  side.

Regexes in `spec/rules.yaml` must use the subset that Python `re` and .NET
`System.Text.RegularExpressions` read the same way.

## Changes

* One change per pull request. Say which issue it fixes (`Fixes #N`).
* A fix for a leak starts with a test that shows the leak (it fails before the
  fix) and passes after it.
* Keep false masks low: if a change masks more, add a clean-text test that
  shows everyday words are kept.
* No new network calls in tests. Tests run on CPU, offline after the first build.
* New dependencies need a reason in the PR: maintained, recent release,
  licence compatible with Apache-2.0. The licence gate (`tools/license_check.py`)
  runs on every pull request.
* Add a line to [CHANGELOG.md](CHANGELOG.md) under "Unreleased".

## AI-assisted contributions

You may use AI tools. Say so in the pull request (the template has a box for
it), and check every line yourself: you are responsible for the change, its
tests and its facts. Do not paste real patient data into an AI tool.

## Sign-off (optional)

You may add a [Developer Certificate of Origin](https://developercertificate.org/)
sign-off to your commits with `git commit -s`. It is welcome, not required.

## The demo

`demo-dotnet/run.ps1` runs the voice demo with the .NET agent in Docker on a
network with no route out. It reuses the Python demo image, so it needs a clone
of opencareLabs/phizero (see the README). It is optional for a PR; CI does not
run it.

## Licence

By contributing you agree your work is released under the Apache-2.0 licence
of this project.
