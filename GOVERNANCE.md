# Governance

PHIZero is two packages with one shared spec:
[opencareLabs/phizero](https://github.com/opencareLabs/phizero) (Python, owns
`spec/`) and [opencareLabs/phizero-dotnet](https://github.com/opencareLabs/phizero-dotnet)
(.NET). Both follow this document.

## Maintainers

| Name | GitHub | Area |
| --- | --- | --- |
| Sham | [@sham-2510](https://github.com/sham-2510) | Everything (lead maintainer) |

[`.github/CODEOWNERS`](.github/CODEOWNERS) lists who reviews which files.

## How decisions are made

* Small changes (bug fixes, leak fixes, docs, tests, dependency bumps) are
  decided in the pull request.
* Bigger changes need a **design issue first**, and a maintainer must agree
  in the issue before you build. A design issue says what problem it solves,
  the proposed change, how it is tested with fake data, and what it could
  break. Bigger changes are:
  * a new finder (a new kind of PHI to detect, or a new detection method),
  * a new hop (a new place text or audio passes through: STT, LLM, TTS,
    tools, logs, transcripts, exports),
  * a change to policy: what is masked, what may leave the process, defaults,
    or the shared rules and cases (those go to opencareLabs/phizero first),
  * a new runtime dependency, a public API break, or a new cloud service.
* Maintainers try to agree. If they cannot, the lead maintainer decides and
  writes the reason in the issue.

## How changes are merged

* Every change goes through a pull request. `main` is protected: no direct
  pushes, no force pushes, no deletion.
* A pull request merges when every required check is green (build and tests,
  CodeQL, dependency review, licence gate, DCO sign-off), every review
  conversation is resolved, and a maintainer has merged it.
* While there is one maintainer, the maintainer's own pull requests merge
  without a second approval, but go through the same checks. With two or
  more maintainers, every pull request needs one approval from a maintainer
  who did not write it.
* A change to the shared spec merges in opencareLabs/phizero first. A pull
  request here then bumps `PHIZeroSpecRef` (see
  [CONTRIBUTING.md](CONTRIBUTING.md#the-shared-spec-rule)).

## Becoming a maintainer

* Anyone who has had several pull requests merged over at least three months,
  reviews others' pull requests, and follows the
  [Code of Conduct](CODE_OF_CONDUCT.md) can be nominated by a maintainer, or
  can ask in an issue.
* The current maintainers decide in that issue. A new maintainer is added to
  this file and to CODEOWNERS in a pull request.
* A maintainer who is inactive for six months, or asks to step down, moves to
  an "Emeritus" list here. Access is removed for anyone who breaks the Code of
  Conduct or the fake-data rule on purpose.

## Security and PHI

Security bugs and PHI leaks follow [SECURITY.md](SECURITY.md). Real patient
data found in an issue, pull request or discussion is deleted by a maintainer
as soon as it is seen.

## Changes to this document

A change to governance is a pull request that stays open for at least seven
days so others can comment.
