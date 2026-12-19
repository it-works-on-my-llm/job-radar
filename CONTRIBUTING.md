# Contributing to Job Radar

Thanks for helping. This page covers the rules, local setup and how
changes get merged.

## Ground rules

- $0 only: no paid services, packages or tools.
- No telemetry, ever.
- No machine learning in the app.
- Rules and configuration are data, not code.
- Test fixtures are synthetic. Never commit real scraped responses,
  personal data, keys or brand assets.
- LinkedIn and Indeed are fetched logged-out only.

## Setup (Linux, macOS and Windows)

1. Install the exact .NET SDK version named in `global.json`, using
   [dotnet-install.sh](https://learn.microsoft.com/dotnet/core/tools/dotnet-install-script)
   or the [official installer](https://dotnet.microsoft.com/download/dotnet/10.0).
   The pin uses `rollForward: disable`, so other versions won't build.
2. Turn off telemetry in your shell profile:

   ```sh
   export DOTNET_CLI_TELEMETRY_OPTOUT=1
   export DOTNET_NOLOGO=1
   export AVALONIA_TELEMETRY_OPTOUT=1
   export TESTINGPLATFORM_TELEMETRY_OPTOUT=1
   ```

   On Windows, set the same four variables to `1` in your user
   environment variables.
3. Run what CI runs:

   ```sh
   dotnet restore --locked-mode
   dotnet build -c Release
   dotnet test -c Release
   dotnet format --verify-no-changes
   ```

## Workflow

- Start from an issue. If there isn't one, open one first.
- Branch name: `<type>/<issue#>-<short-description>`, for example
  `feat/42-salary-factor`.
- Commits and PR titles follow
  [Conventional Commits](https://www.conventionalcommits.org/):
  `type(scope): subject`.
  - Types: feat, fix, docs, chore, ci, refactor, test, perf, build,
    style.
  - Scopes: ui, data, sources, extraction, rating, api, packaging, ci,
    deps, docs, repo.
  - The subject starts lowercase, has no trailing period, and the
    whole line is at most 72 characters.
- The commit body explains what changed and why, and ends with
  `Closes #N` or `Refs #N`.
- PRs are squash-merged, and the PR title becomes the commit on
  `main`.
- Required checks: CI OK, PR title and CodeQL.

## Releasing

- release-please keeps a release PR open on a `release-please--`
  branch. It bumps the version but leaves `CHANGELOG.md` alone.
- Before merging it, write the `## [X.Y.Z]` section of
  `CHANGELOG.md` on that branch. Your push also runs the required
  checks, which don't start on a PR the workflow opened, and the
  changelog check fails until the section exists.
- Merging creates a draft release. The publish job waits for the
  `release` environment's approval, then uploads the archives,
  `SHA256SUMS` and attestations and publishes the draft.

## Code rules

- Warnings are errors.
- Native AOT with zero trim or AOT warnings.
- JSON uses source generation.
- Avalonia bindings are compiled.
- SQL is parameterized and goes through the one database helper only.
- One concern per PR, about 400 changed lines at most (lock files
  don't count).
- Never weaken a test to make it pass.

## Adding a package

- Check the owner, downloads, license, repository, AOT compatibility
  and transitive tree. Make sure there's no paid EULA and no telemetry.
- Add the owner to the `owners` list under `trustedSigners` in
  `nuget.config`, in the same PR. Restore fails for unlisted owners.
- If the package ships in the app, add it to `THIRD-PARTY-NOTICES.md`.
- List the package, its version and why it's needed in the PR.

## SDK bumps

Dependabot only edits `global.json`. Push a lock-file refresh to the
same PR:

```sh
dotnet restore --force-evaluate
```
