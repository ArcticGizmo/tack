---
name: release-next-version
description: Ship the current branch as the next tack release. Opens (or reuses) a PR for the current branch, waits for the PR checks, stops and reports a FAIL if any check fails, otherwise squash-merges it, then tags the new main head with the Directory.Build.props version (vX.Y.Z) and pushes the tag, which kicks off the Release workflow, and watches that workflow until the GitHub Release is published (both the x64 and ARM64 installers attached) or the build fails. Use when the user says "release next version", "release this", "/release-next-version", or wants to merge the current branch and cut the tagged release.
---

# Release Next Version

Takes the current branch from "done" to "published release": PR → green checks → squash-merge → tag the
new `main` head → push the tag → watch the Release workflow to completion. Pushing a `v*` tag triggers
`.github/workflows/release.yml`, which builds and publishes the GitHub Release.

Invoking this skill is the user's go-ahead for the outward-facing steps (pushing the branch, opening the
PR, merging, pushing the tag). Anything *not* listed here (force-pushes, bypassing checks, deleting
branches, re-tagging) is out of scope: stop and ask.

## Repo facts this relies on

- Repo is `ArcticGizmo/tack`; **squash-merge only** (merge commits and rebase are disabled). The remote
  branch is **not** auto-deleted on merge, and this skill doesn't delete it either: that's the user's call.
- Tags are **lightweight**, `vMAJOR.MINOR.PATCH`, and must match `<Version>` in `Directory.Build.props`
  (the release build takes its version from the tag; every project inherits the props value). The bump
  normally rides in the branch being released, made with `/bump-version`.
- CI (`ci.yml`) runs on pull requests only, with **no** `paths-ignore`, so every PR should get two checks,
  `windows-x64` and `windows-arm64` (tests, installer tests, the release's publishes, the architecture
  check, a `tack --version` smoke run). A PR with no checks means CI didn't start, not that it was skipped.
- The Release workflow (`release.yml`) has `build-windows`, a matrix of two legs (x64 on `windows-latest`,
  packed on Velopack's default `win` channel; arm64 on `windows-11-arm`, packed on `win-arm64`), then
  `release` (`needs` both), the **only** job that creates the GitHub Release. A failed leg means no Release
  is published at all, never a half-populated one. A tag-triggered run's `headBranch` is the tag name
  (e.g. `v0.2.4`). No job sets `timeout-minutes`, so GitHub's 6-hour default applies; x64-only runs took
  about 2 minutes, and the ARM64 leg makes it longer, so expect roughly 5–15 minutes.
- Use the Bash tool (Git Bash) for the snippets below.

## Steps

### 1. Preflight: gather everything in one batch

```bash
BRANCH=$(git rev-parse --abbrev-ref HEAD); echo "BRANCH=$BRANCH"
echo "=== status ==="; git status --porcelain
git fetch origin --tags --quiet
VERSION=$(sed -n 's/.*<Version>\(.*\)<\/Version>.*/\1/p' Directory.Build.props | head -1); echo "VERSION=$VERSION"
echo "LAST_TAG=$(git tag --sort=-v:refname | head -1)"
echo "TAG_EXISTS_LOCAL=$(git tag -l "v$VERSION")"
echo "TAG_EXISTS_REMOTE=$(git ls-remote --tags origin "refs/tags/v$VERSION")"
echo "=== commits on $BRANCH not on origin/main ==="
git log origin/main..HEAD --no-merges --pretty=format:'%h %s'
echo; echo "=== CHANGELOG section ==="; grep -n "^## \[v$VERSION\]" CHANGELOG.md
echo "=== existing PR ==="; gh pr view --json number,state,url,title 2>&1
```

Stop and report (don't try to fix it yourself) if any of these hold:

- `BRANCH` is `main` (or detached `HEAD`): there's nothing to PR. Say so.
- The working tree is dirty: uncommitted changes wouldn't be in the release. List them and ask
  whether to commit them first.
- There are no commits on the branch ahead of `origin/main`.
- `v$VERSION` already exists (locally or on the remote), or `VERSION` isn't greater than `LAST_TAG`:
  the version hasn't been bumped. Suggest running `/bump-version` (and committing its
  `Directory.Build.props` + `CHANGELOG.md` edits) first. Never move or overwrite an existing tag.
- `CHANGELOG.md` has no `## [v$VERSION]` section: `tack changelog` (built from that file) would ship
  without this release's notes. Suggest `/bump-version`, which writes it.
- An existing PR for the branch is `CLOSED` or `MERGED`: ask rather than open a second one.

### 2. Push the branch and open (or reuse) the PR

```bash
git push -u origin HEAD
```

If step 1 found an `OPEN` PR, reuse it. Otherwise create one against `main`:

- **Title:** a concise, plain summary of the branch's net change, the way the history reads (e.g.
  `Shim commands added to managed versions on reshim`). No version suffix.
- **Body:** a short `## Summary` of the user-facing changes (from the commit list in step 1 and the
  `## [v$VERSION]` section in `CHANGELOG.md`), a `## Test plan` noting what CI covers (both architectures)
  and anything still unverified live, then the PR attribution line.

Write the body to a temp file and pass it with `--body-file` (avoids quoting trouble):

```bash
gh pr create --base main --head "$BRANCH" --title "<title>" --body-file <file>
```

Record the PR number and URL.

### 3. Wait for the checks

CI takes several minutes (each job has a 30-minute ceiling, and the two run in parallel), so run the wait
with the Bash tool's `run_in_background: true` and a timeout of about 45 minutes (`2700000` ms), then wait
for the completion notification; don't poll. Checks can take a few seconds to register after the PR
opens, hence the short lead-in loop:

```bash
PR=<number>
found=0
for i in $(seq 1 18); do
  if gh pr checks "$PR" 2>&1 | grep -q 'no checks reported'; then sleep 10; else found=1; break; fi
done
if [ "$found" = 0 ]; then echo "RESULT=NO_CHECKS"; exit 0; fi
gh pr checks "$PR" --watch --fail-fast --interval 30
echo "RESULT=EXIT_$?"
```

Then branch on the result:

- **`EXIT_0`**: all checks passed. Confirm both `windows-x64` and `windows-arm64` are among them
  (`gh pr checks "$PR"`); if one is missing, treat it like `NO_CHECKS`. Otherwise continue to step 4.
- **Any other exit**: a check failed (or was cancelled). **Stop: this is a FAIL that needs fixing.**
  Do not merge, do not tag. Gather the evidence:

  ```bash
  gh pr checks "$PR"
  gh run list --branch "$BRANCH" --workflow ci.yml --limit 1 --json databaseId,url,conclusion
  gh run view <databaseId> --log-failed | tail -80
  ```

  Report back headed **`RELEASE FAILED — checks did not pass`**, with the PR URL, which job/step failed,
  the run URL, and the relevant tail of the failed log (the failing test names / compiler errors). A
  "Platform linker not found" in `windows-arm64` means the runner image lost its ARM64 C++ tools, not a
  code problem; say so. Leave the PR open. Don't attempt a fix unless the user asks.
- **`NO_CHECKS`**: nothing ran. CI has no path filter, so this is unexpected: the workflow may be
  disabled, or `ci.yml` may be missing from the branch. Say so, and ask the user whether to merge
  without checks. Don't merge on your own.

### 4. Squash-merge

```bash
gh pr merge "$PR" --squash
```

Don't pass `--delete-branch`, `--admin` or `--auto`. Leave both the remote and the local branch alone
(after a squash the local one can only be force-deleted, which is the user's call). If the merge is
refused (required review, branch protection, merge conflict), stop and report the message.

Then confirm the merge and capture the squash commit:

```bash
gh pr view "$PR" --json state,mergeCommit -q '.state + " " + .mergeCommit.oid'
git fetch origin --tags --quiet
git checkout main && git pull --ff-only origin main
echo "MAIN_HEAD=$(git rev-parse HEAD)"
```

`state` must be `MERGED`. Normally `MAIN_HEAD` equals the merge commit. If it doesn't, something else
landed on `main` in the meantime: stop and ask which commit to tag rather than guessing.

If `git pull --ff-only` fails (local `main` had diverged), stop and report; don't reset it.

### 5. Tag the new main head and push the tag

```bash
git tag "v$VERSION" "$MAIN_HEAD"
git push origin "v$VERSION"
```

(Lightweight tag, matching the existing ones.) Then find the Release run the tag triggered, filtering on
the tag so a stale or concurrent run can't be picked up. It can take a few seconds to register:

```bash
RUN=""
for i in $(seq 1 24); do
  RUN=$(gh run list --workflow release.yml --branch "v$VERSION" --event push --limit 1 --json databaseId -q '.[0].databaseId')
  [ -n "$RUN" ] && break
  sleep 5
done
echo "RUN=$RUN"
[ -n "$RUN" ] && gh run view "$RUN" --json url -q .url
```

If `RUN` is still empty after ~2 minutes, stop and report: the tag is pushed but no Release run started
(check the Actions tab; the workflow may be disabled). Don't re-push or re-tag.

### 6. Watch the Release workflow

Run the watch with the Bash tool's `run_in_background: true` and a timeout of 60 minutes (`3600000` ms),
then wait for the completion notification; don't poll. The watch output is redirected because
`gh run watch` redraws the whole job table every interval; the summary after it is what you read:

```bash
RUN=<id>
gh run watch "$RUN" --exit-status --interval 30 > /dev/null 2>&1
echo "RESULT=EXIT_$?"
gh run view "$RUN" --json status,conclusion,url,jobs \
  -q '"run: " + .status + " " + (.conclusion // "-") + "  " + .url, (.jobs[] | "  " + .name + ": " + .status + " " + (.conclusion // "-"))'
```

Then branch on the result:

- **`EXIT_0`**: the run succeeded. Confirm the Release really exists with the assets the install and
  update paths depend on:

  ```bash
  gh release view "v$VERSION" --json url,isDraft,assets \
    -q '.url, ("draft: " + (.isDraft|tostring)), (.assets[] | "  " + .name)'
  ```

  These must all be listed: `Tack-win-Setup.exe` and `Tack-win-arm64-Setup.exe` (`install.ps1` picks one
  by the machine's architecture), `SHA256SUMS.txt` (it verifies the installer against that), and
  `releases.win.json` and `releases.win-arm64.json` (the feeds `tack update` reads; the ARM64 one is also
  what moves an x64 install on ARM64 Windows to the native build). If any is missing, or the Release is a
  draft, report it as a problem: the run went green but an install or update path can't use this release.
  The release job's gate should have refused that, so say that the gate needs a look too.
- **Any other exit**: a job failed or was cancelled. **Stop: this is a RELEASE BUILD FAILURE.** The tag is
  pushed but, because `release` needs both legs, **no GitHub Release was published**. Gather the evidence:

  ```bash
  gh run view "$RUN" --log-failed | tail -80
  ```

  Report back headed **`RELEASE BUILD FAILED — v$VERSION tagged, no Release published`**, with the run URL,
  which job/step failed (name the leg, x64 or arm64), and the relevant tail of the failed log. A failure in
  "Check the binaries' architecture" means a leg produced the wrong architecture: say so plainly. Don't
  re-run, re-tag, delete the tag or push a fix on your own; say that the usual recovery once the cause is
  understood is `gh run rerun "$RUN" --failed` (a flaky runner) or a fix plus a new patch version (a real
  break), and let the user choose.
- **The background task timed out** (no `RESULT` line after 60 minutes): the run is still going or stuck.
  Report the run URL and the current job statuses (the `gh run view` line above), and don't wait further
  unless asked.

### 7. Report back

Print, plainly:

- **`Released v$VERSION`**
- The PR URL (merged) and the squash commit SHA that was tagged.
- The Release workflow run URL and its outcome (both `build-windows` legs and `release` green).
- The GitHub Release URL, and confirmation that both Setups, `SHA256SUMS.txt` and both feeds are attached.
- That local `main` is checked out and up to date, and the branch `$BRANCH` still exists locally and on
  the remote (delete them when you like).
- That installed copies pick it up with `tack update`, and that an x64 tack on ARM64 Windows moves to the
  native ARM64 build as part of that update.

On any stop in steps 1–6, report exactly which step stopped, why, and what state things were left in
(e.g. "PR #6 open, not merged, no tag", or "PR #6 merged, v0.2.4 tagged, Release build failed on
build-windows (arm64): no Release published").
