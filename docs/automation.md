# Automation

This repository follows [winkidney/agent-workbench](https://github.com/winkidney/agent-workbench), and four GitHub Actions pipelines keep it honest. The source of truth for *what* is followed is [UPSTREAM.md](../UPSTREAM.md): a pinned commit and the tag it belongs to.

## The four pipelines

| Workflow | When | What it does |
| --- | --- | --- |
| `ci.yml` `build` | every push, every PR, manual | `npm ci` → `npm test` → `npm run build` → `dotnet build -c Release` → optional `dotnet test` |
| `ci.yml` `follow` | a push to `main` only | if upstream moved, bump the pin and commit it |
| `ci.yml` `release` + `publish` | a tag `v*` | build win-x64 and win-arm64 self-contained, package, checksum, publish a GitHub release |
| `upstream.yml` | every six hours, manual | notice upstream moved, bump the pin, open a pull request |

## Why a pin, not a tag

A tag can be moved; a commit cannot. `UPSTREAM.md` records the commit, and `check_upstream.py` compares against `git ls-remote`, which always answers the live head. The tag is recorded too, but only as a label for people.

## Why a pull request, not a direct push

Following upstream usually needs code changes too — a protocol, a record shape or a UI change — and a bot that pushes a new pin straight to `main` would leave `main` claiming to follow code it does not implement. The poller opens a PR whose CI run proves whether the client still builds and passes its tests against the new pin, and a person merges the pair.

## Why `follow` needs a PAT

A commit pushed with the repository's own `GITHUB_TOKEN` does not trigger workflows. The `follow` job's push would never start the build that proves it works. So `follow` checks out with `secrets.UPSTREAM_FOLLOW_TOKEN`, and falls back to `GITHUB_TOKEN` when that secret is absent.

**To create it:** GitHub → your repository → Settings → Secrets and variables → Actions → New repository secret, name `UPSTREAM_FOLLOW_TOKEN`, value a fine-grained PAT with `Contents: Read and write` on this repository. The pipeline works without it; the pin moves just do not self-verify.

## How to follow by hand

```powershell
python scripts/check_upstream.py            # "upstream <head> <tag> (pinned <sha>)" or "upstream current <sha>"
python scripts/check_upstream.py --json     # the same as JSON
python scripts/bump.py --pin <sha> --tag <tag> --version <client-version>
```

`bump.py` edits `UPSTREAM.md` (pin, tag, followed-at) and `Directory.Build.props` (the client version, when `--version` is given), and never commits. Read the upstream diff named in `UPSTREAM.md`, change the C# or the page, then commit pin + code + docs in one PR.

## How a release happens

Push a tag `vX.Y.Z`. `ci.yml` builds both architectures, `publish` assembles `checksums.txt`, and `softprops/action-gh-release` publishes the archives. The version inside the binary comes from `Directory.Build.props`, which `bump.py` owns, so the tag and the shipped version cannot disagree by accident. To make a release:

```powershell
python scripts/bump.py --pin <sha> --tag <tag> --version 0.2.0
git add -A && git commit -m "chore: release 0.2.0 following <tag>"
git tag v0.2.0 && git push origin main v0.2.0
```

## When a run fails

- `build` red: read the "Upload build log on failure" artifact — it keeps `web/dist` and the Release output.
- `upstream` opened a PR that is red: the upstream change needs a code change this client has not made yet; do not merge until it is green.
- `release` published nothing: check the `publish` job's "Assemble checksums.txt" step; a leg that produced no zip is usually a failed `dotnet publish`, whose log is in the `release` leg.
