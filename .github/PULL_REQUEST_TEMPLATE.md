## What this changes

Fixes #

## How it was tested

- [ ] `dotnet build PHIZero.slnx -c Release` and `dotnet test PHIZero.slnx -c Release` pass
- [ ] A leak fix starts with a test that fails before the fix
- [ ] A change that masks more has a clean-text test showing everyday words are kept

## Checks

- [ ] Fake data only: no real patient data, names, numbers or recordings anywhere in this PR
- [ ] Every shared `spec/` case passes (a change to the rules or cases goes to [opencareLabs/phizero](https://github.com/opencareLabs/phizero) first; this PR then bumps `PHIZeroSpecRef`)
- [ ] CHANGELOG.md has a line under "Unreleased"
- [ ] Every commit is signed off (`git commit -s`, see CONTRIBUTING.md)
- [ ] AI tools helped with this PR (say which, and what you checked yourself):
