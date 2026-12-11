<h1 align="center">tack</h1>
<p align="center">
 <img src="./tack.png" width="150"  />
</p>

<p align="center">
<strong>Folder-based version pinning that even your IDE will respect.</strong>
</p>

<br>

Tack is a **Windows** per-directory tool-version dispatcher. You register the versions of Node, Python or any other CLI you already have, or let tack fetch Node and Python for you; tack makes sure that whenever *anything* runs a bare `node`, it gets the version that directory is supposed to use. That includes Visual Studio, Rider, a pre-build event, a background test runner or a scheduled task, none of which ever sourced your PowerShell profile.

Already know you want it? [Skip the details and install it ▼](#installing)

### At a glance

- **Reaches what shell hooks can't.** `nvm use` and `mise activate` only change a shell that ran a hook. tack's shims are real files on PATH, so a GUI, a scheduled task and a terminal all hit them the same way, as long as they run as you.
- **Bring your own installs, or let tack fetch Node and Python.** Register what you already have (winget, an archive, nvm-windows), or run `tack tool install node@lts`. Nothing is downloaded unless you ask, and a repo can never make tack download anything.
- **Pin it in the repo**, with a two-line `tack.yml` that's picked up the moment it's saved. No reshim needed.
- **…or pin it without touching the repo.** A **zone** pins a directory and everything under it from your machine's own config. For the employer repo where nobody wants your tooling files committed.
- **Always explains itself.** `tack info` tells you which version a directory gets *and the exact rule that won*.
- **Invisible where it isn't configured.** No rule? The command falls straight through to whatever was next on PATH, as if tack weren't there.
- **An off switch.** `tack disable` / `tack enable`, instantly, just for you, with no PATH edits and no admin rights.
- **A doctor that fixes things.** `tack doctor` names whatever gets to a command before tack does (looking at you, nvm-windows) and says what to do about it; `tack doctor --fix` sorts out what's tack's to sort.
- **No admin, ever.** tack lives in your profile and only touches your own user PATH. Nothing it installs is visible to SYSTEM, services or anyone else on the machine.

## How it works

tack puts one directory of tiny proxy executables — **shims** — at the front of your user PATH. There's one per command it manages: `node.exe`, `npm.exe`, `npx.exe`, `python.exe`… When something runs `node`, it's the shim that starts. The shim looks at the caller's working directory, decides which registered version applies there, then runs that version's real binary with the same arguments, streams and Ctrl-C handling, and exits with its exit code.

The shim is a NativeAOT binary built for fast start-up, since it runs on every single tool call. It reads one precompiled lookup file and only goes looking for a `tack.yml` on disk when there is one.

Commands a version ships alongside its main binary always follow it. Pin `node@20` in a directory and `npm` and `npx` there are node 20's too.

### Which version wins

For any directory, tack takes the first rule that applies, top to bottom:

1. **`TACK_<TOOL>_VERSION`** environment variable, e.g. `TACK_NODE_VERSION=18.19.0`. The escape hatch, handy in CI.
2. **A zone that ignores tack files.** A zone added with `--ignore-tack-files` beats the repo's own `tack.yml`.
3. **The nearest `tack.yml`**, walking up from the current directory to the drive root.
4. **The deepest zone** containing the current directory.
5. **The tool's default**, which is the first version you registered.
6. **Passthrough.** Nothing matched, so run whatever is next on PATH.

Versions match by dotted prefix, so `python: "3.12"` picks the highest registered `3.12.x` (and never `3.121`).

## Features

### `tack.yml` — pinning in the repo

```yaml
tools:
  node: 20.11.0
  python: "3.12"
```

Drop it in a project root, or let `tack use node@20.11.0` write it for you. It deliberately understands only this flat `tools:` map, so the shim can read it fast without a YAML library. It's picked up the moment it exists; there's nothing to refresh.

### Zones — pinning without the repo

```powershell
tack zone add C:\work\employer node@18
tack zone add C:\work\employer\new-thing node@22   # deeper zones win
```

A zone is a plain directory, and it covers itself and everything under it. Every zone that applies to a directory is one of its parents, so the deepest one always wins outright. There's no specificity scoring and there are no ties. Adding a zone that already exists for the same directory and tool updates it. `tack zone list` shows them all, and `tack zone remove` with no arguments opens an interactive picker.

- **`--ignore-tack-files`** lifts a zone above a repo's `tack.yml`, for when the machine's rule has to win.
- **`node@none`** switches tack off for node in that directory tree, so `node` runs whatever is next on PATH. A deeper zone can switch it back on.
- **`none`** on its own (`tack zone add C:\legacy none`) switches tack off for *every* tool there, including ones you register later.

### The registry

```powershell
tack tool add node@20.11.0                       # finds node on PATH for you
tack tool add node@18.19.0 C:\node\18.19         # or point at the install (--path works too)
tack tool list                                   # every version, its folder, default and what resolves here
tack tool list --expand                          # the same as plain lines, for copying paths
tack tool remove                                 # interactive multi-select
```

`tool add` works out which commands an install provides by scanning its folder (override with `--exposes node,npm,npx`). Leave out the folder and it finds the tool on PATH the way `where` does, skipping tack's own shims. If there's more than one match, you pick. PATH entries like `%NVM_HOME%` are expanded, so an nvm-windows install is registered by its real directory.

Removing a version tidies up after itself: a tool left with nothing is dropped, a default pointing at the removed version moves to the highest one left, and any zone still pointing at it is flagged for you to fix.

### Managed installs — letting tack fetch Node and Python

```powershell
tack tool available node            # the newest of each major, LTS marked
tack tool available python 3.12     # every 3.12.x (--all adds what can't be installed here, and why)
tack tool install node@lts          # the newest LTS, registered as e.g. node@24.21.0
tack tool install node@20           # the newest 20.x
tack tool install python@latest     # the newest stable Python
tack tool remove node@20.20.2       # unregisters it and deletes its files
```

`tool install` downloads the official build (from nodejs.org, or python.org's zips), checks it, unpacks it into tack's own folder and registers it exactly as `tool add` would. It's opt-in: `tool add` still takes installs from anywhere, and the two mix freely. Only `tool install` and `tool available` use the network. The shim never does, and a `tack.yml` can never cause a download. A repo can pin `node: 20`, but only you decide to fetch it.

- **Aliases are resolved when you install.** `node@20`, `node@lts` and `python@latest` register the exact version they found (`node@20.20.2`). Pins match by prefix, so `node: 20` in a `tack.yml` still picks it. Pre-releases are installed only when you name one exactly (`python@3.15.0rc2`). Python has no LTS, so `python@lts` is an error. A version that's already registered from somewhere else is refused rather than replaced, so remove it first.
- **Where they go.** `%LocalAppData%\tack\installs\<tool>\<version>\`. It's local rather than roaming because these folders are hundreds of MB and specific to the machine's architecture. They survive `tack update`, and uninstalling tack keeps them along with the rest of its data. tack picks the build for your machine's native architecture whenever the vendor publishes one. On Windows 11 on Arm, a version with no arm64 build (Node 18 and older) gets the x64 build instead, which Windows runs under emulation. tack warns before it downloads one, and `tool available` marks those versions `x64 only, runs emulated`. Windows 10 on Arm can't run x64, so there those versions fail and say why.
- **Integrity fails closed.** Downloads are HTTPS only, every redirect included. The archive's SHA-256 has to match the vendor's published value (Node's `SHASUMS256.txt`, python.org's index), or the download is deleted and nothing is registered. Installs unpack into a staging folder and move into place only when complete, so a failed or interrupted install never leaves a half-registered version behind.
- **What that check doesn't prove.** The hash comes from the same host as the archive, so it catches a damaged or truncated download but not a forged one. That's the same position `install.ps1` takes for tack itself, and only checking signatures (still to come) would close the gap. Behind a TLS-inspecting gateway, the archive and its hash both pass through something that could rewrite them. Gateways like that often hold a download until they've scanned all of it too. tack says it's waiting for the server rather than sitting at 0%.
- **Python is 3.11 onwards,** since that's where python.org starts publishing hashed zips. Older versions can still be registered with `tool add`. The zip ships without `pip.exe`, so tack makes a working `pip` and `pip3` offline from the pip bundled in the zip. It adds no registry entries, `py` launcher or `python3` alias.
- **Removal deletes what tack installed, and only that.** `tool remove` on a managed version deletes its folder. `--keep-files` leaves the folder and hands it to you, and tack never deletes it later. If anything is running from the folder, removal stops and names it (`node.exe (pid 1234)`), and the same goes for a terminal whose current directory is inside it. Nothing changes in that case. A version registered with `tool add` is never deleted, wherever it lives. Removing a Python breaks any venv made from it, and tack warns you first.
- **Seeing them.** `tool list` marks managed versions (`--expand` adds where they came from), and `tack info node` names the source. `tack doctor --fix` sweeps up anything an interrupted install left behind.

**npm and pip globals.** The Node zips don't ship the config the Node installer adds, so npm's global prefix is the version's own folder. `npm i -g typescript` is therefore per version, like nvm on Linux and macOS. Outside a venv, `pip install black` puts `black.exe` in that version's `Scripts\`. Both land in folders the version already searches. Run **`tack reshim`** afterwards to shim them: it rescans every version tack installed, adds the commands that have appeared and drops the ones that have gone. A command that only one version has fails under another version with a message naming the folders it looked in, much like nvm. A name another tool already provides isn't taken over, and tack says so. Versions registered with `tool add` aren't rescanned; run `tool add` again to pick up new commands. `pip install --user` goes to `%AppData%\Python\Python3XX\` as it does for any Python, which every install of that minor version shares.

### Environment variables per version

A version can carry environment variables, set for its commands only. A version name doesn't have to be a number, so the same install can be registered twice under different names:

```powershell
tack tool add claude@personal                    # the first one registered is the default
tack tool add claude@work --env CLAUDE_CONFIG_DIR=%USERPROFILE%\.claude-work
tack zone add C:\work claude@work                # every claude under C:\work uses the work account
```

Repeat `--env` for more than one. `%VARS%` are expanded when the command runs, not when you add it, and `NAME=` (no value) removes that variable for the command instead. Re-adding a version replaces its variables along with everything else, so give all of them again.

The variables live only in your machine's config. A `tack.yml` can pick `claude: work` by name but can never set a variable itself, so cloning a repo can't slip something like `NODE_OPTIONS` into every command you run inside it.

`tack info claude` lists the variables with their expanded values. `tack log` records the names but never the values, in case one is a token.

### Seeing what's going on

- **`tack info`**: a table of every registered tool, the version it resolves to in the current directory, and why.
- **`tack info node`**: the same for one tool, as a tree showing the winning rule and the exact binary that will run.
- **`tack which node`**: just the absolute path, for scripts.
- **`tack doctor`**: a PATH health checklist. Is the shims dir on PATH, and ahead of the installs it has to beat? Are any registered folders missing, or any old config needing attention?
- **`tack log on`**: records every shim call to `%LocalAppData%\tack\logs\shim.log`. Each entry has the arguments, working directory, the version chosen and why, the binary that ran, and the **chain of processes that made the call**, parent first, with full paths. It's for tracking down the IDE, build step or rogue script invoking a tool from somewhere unexpected. `tack log off` stops it, and `tack log open` opens the folder with the log selected.

  ```text
  2026-09-25 14:03:12.481  node 20.11.0  (TackYml: C:\repo\tack.yml)  pid 18204
    args    --version
    cwd     C:\repo\src
    runs    C:\node\20.11.0\node.exe
    caller  [9920] C:\Windows\System32\cmd.exe
            [4412] C:\Program Files\Microsoft Visual Studio\2022\Community\Common7\IDE\devenv.exe
            [2231] C:\Windows\explorer.exe
            (parent [1096] has exited)
  ```

  Logging adds a little to every tool call, so switch it off when you're done. When it's off it costs nothing. The log rolls over to `shim.log.1` at 5 MB, so a log you forget about can't eat the disk.

### Your PATH, and what tack can't reach

Windows builds a process's PATH as *system entries, then user entries*. tack's shims go first on your **user** PATH, so they beat everything installed just for you (scoop, the Microsoft Store's `python` alias), but anything on the **system** PATH comes first. A Node installed for all users, Git for Windows' `git`, a system-wide Python: tack can't get in front of those, and it doesn't try.

Instead it tells you. `tack tool add`, `tack info`, `tack which` and `tack doctor` all say when a plain call won't reach tack:

```text
'node' isn't intercepted: C:\Program Files\nodejs\node.exe comes first (system PATH entry 4). To let tack
manage node, uninstall that copy or take its folder off the system PATH (needs admin), then register the
versions you want with tack
```

Moving it is your call, and the only change that needs admin. Install the versions you want per-user (or keep the system-wide one and register its folder with tack), and take the system-wide folder off the system PATH. Windows' own commands (`curl`, `tar`, `where`, `ssh`) can't be moved at all, so `tool add` won't take them on.

Why not just go on the system PATH? Every account on the machine searches it, SYSTEM and services included, and tack's shims live in a folder you can write. That combination lets any program running as you plant code that SYSTEM later runs. tack 0.1.x did exactly that; [ADR 0002](docs/adr/0002-shims-on-the-user-path.md) explains the fix.

**`tack doctor --fix`** restamps the shims, removes ones your config no longer uses, and moves the shims dir back to the front of your user PATH if an installer has put something ahead of it. It edits the registry value directly, so tokens like `%USERPROFILE%` stay as tokens instead of being baked into literal paths. It prints the full before/after and saves a timestamped backup in `%LocalAppData%\tack\path-backups\`, so any edit can be undone by hand. It never touches the system PATH; if `doctor` finds a tack folder there (0.1.x put one there), it says how to remove it.

### The off switch

`tack disable` switches tack off for you. The shims stay on PATH, but each one passes your call straight through to the next match on PATH, even in shells that are already open. `tack enable` switches it back on. It's a setting in your own config, so it needs no PATH edits or admin prompt and doesn't affect anyone else on the machine. That makes it the quickest way to answer "is this tack's fault?"

Configuration keeps working while tack is disabled: add tools and zones as normal, and they go live the moment you re-enable.

### The little things

- **`tack changelog`** shows what's new in the latest release (`--all` for the full history).
- The shims carry honest Windows file metadata, so a copied `node.exe` identifies itself as tack rather than as an anonymous unsigned binary.
- Stamping leaves identical shims alone (it compares their contents). A shim that's in use, or being scanned by antivirus, is moved aside rather than causing an error.
- tack only ever writes its own entries in your **user** PATH, never the system PATH, and never asks for admin.
- Removing a tool removes its shims too.
- `tack doctor` checks that nobody but you (and SYSTEM and Administrators) can write tack's folders, since anything there runs in your sessions.

## Installing

```powershell
irm https://raw.githubusercontent.com/ArcticGizmo/tack/main/install.ps1 | iex
```

That's the whole install, and it needs no admin. tack installs to `%LocalAppData%\Tack\`, adds a normal uninstaller under Settings → Apps, and puts the shims dir at the **front of your user PATH** and `tack` at the end of it. If anything went wrong with the PATH, `& "$env:LOCALAPPDATA\Tack\current\tack.exe" setup` puts it right. Open a **new** terminal afterwards so it picks up the PATH change, then:

```powershell
tack tool add node@20.11.0      # register a node you already have
tack tool install node@lts      # or let tack fetch one
tack info
```

What the script does, in order: resolves the latest release, fetches `SHA256SUMS.txt` and the installer for your machine (`Tack-win-arm64-Setup.exe` on ARM64 Windows, `Tack-win-Setup.exe` everywhere else), **checks the installer against the manifest and deletes it rather than run it on any mismatch**, then hands off to the installer and runs `tack setup` in your terminal to show where tack landed. It's [`install.ps1`](install.ps1) in this repo — read it before piping it into your shell, the same as you should with any installer.

It reads the machine's architecture from the registry rather than from PowerShell, which reports x64 when it's itself running emulated. Set `$env:TACK_ARCH = 'x64'` to put the x64 build on an ARM64 PC anyway. A pinned release from before ARM64 builds existed installs as x64, with a warning.

**It won't install over an existing tack.** Velopack's installer, run over an install, replaces the whole `%LocalAppData%\Tack\` folder, and that's also where your config, shims and managed Node and Python live. Use `tack update` instead. If you really mean to start again, `$env:TACK_FORCE = '1'` lets it go ahead.

Pin a version instead of taking the latest:

```powershell
$env:TACK_VERSION = '0.1.0'; irm https://raw.githubusercontent.com/ArcticGizmo/tack/main/install.ps1 | iex
```

Because PowerShell rather than a browser does the downloading, nothing is tagged with the mark-of-the-web — so this route never hits the **"Windows protected your PC"** SmartScreen wall.

### Installer by hand

Prefer to click things: download `Tack-win-Setup.exe` (or `Tack-win-arm64-Setup.exe` on ARM64 Windows) from
the [latest release](https://github.com/ArcticGizmo/tack/releases/latest) and run it. Identical install,
identical self-updates. Don't run it over an existing tack; see above.

A browser download *is* tagged with the mark-of-the-web, so SmartScreen shows the blue **"Windows protected
your PC"** dialog — click **More info → Run anyway**, or use the one-liner above and skip it. To check the
download against the release's `SHA256SUMS.txt` yourself:

```powershell
$want = (Select-String -Path SHA256SUMS.txt -Pattern 'Tack-win-Setup.exe').Line.Split()[0]
(Get-FileHash Tack-win-Setup.exe -Algorithm SHA256).Hash -eq $want   # True
```

### A note on antivirus

tack copies one small exe under the names of real tools and puts it on PATH. That's exactly what it's for, but it can look suspicious to endpoint security. The binaries aren't code-signed yet. On a managed machine (CrowdStrike, Defender for Endpoint and so on), ask your security team to allow-list `%LocalAppData%\Tack\` and `%LocalAppData%\tack\shims\` before a quarantine does it for you. If you use `tack tool install`, add `%LocalAppData%\tack\installs\` too: the Node and Python it downloads are unpacked there and run from there. Unpacking takes a few seconds per version, mostly because of on-access scanning.

### Uninstalling

Uninstall from Settings → Apps. tack's user PATH entries are removed, but your registry, zones, shims and managed installs under `%LocalAppData%\tack\` are kept, so a reinstall picks up where you left off. Delete that folder too if you want a clean slate.

## Updating

```powershell
tack update --check   # is there anything new?
tack update           # get it
```

`tack update` downloads the latest release and swaps it in as the command exits. The next `tack` you type is the new one. Every shim is then restamped with the new build, so fixes to the proxy reach tools you registered long ago. Versions installed with `tack tool install` aren't touched. Run `tack changelog` to see what changed.

An x64 tack on ARM64 Windows (installed before there was an ARM64 build, or on purpose) runs every shim under emulation. `tack update` notices, and moves it to the native ARM64 build as soon as a release has one at least as new, shims included. It says so as it goes. From then on it updates from the ARM64 feed.

The one-liner is only a verified download-and-run wrapper around the installer, so an install through it is
an ordinary installed copy — Velopack owns everything from there, and you never need to re-run the script.
Only a hand-extracted portable zip is outside that: download the new release and replace the folder.

## Building a release (maintainers)

Releases are created by pushing a version tag. GitHub Actions handles the build and publishes the artifacts to the GitHub Release automatically.

**Steps:**

1. Bump `<Version>` in `Directory.Build.props` and add the release's section to `CHANGELOG.md` (the
   `bump-version` Claude skill does both, working from the last git tag)
2. Commit the change
3. Push a matching tag:
   ```
   git tag v0.2.0
   git push origin v0.2.0
   ```
4. GitHub Actions builds twice, x64 on `windows-latest` and ARM64 on `windows-11-arm`. Each publishes
   `tack.exe` and the NativeAOT `tack-shim.exe`, checks both are the architecture it claims, records the
   shim's start-up latency in the run summary, and packs both with Velopack. x64 goes on the default `win`
   channel (`Tack-win-Setup.exe`, unchanged), ARM64 on `win-arm64` (`Tack-win-arm64-Setup.exe`). The `release`
   job then flattens the artifacts, writes `SHA256SUMS.txt` over them, and uploads the lot to the release page

Everyone can then run `tack update` to get the new version.

### Checksums (maintainers)

`SHA256SUMS.txt` is generated in the `release` job from the exact files about to be uploaded — never in a
build job — so it can't drift from what users download. It's plain `sha256sum` format, so
`sha256sum -c SHA256SUMS.txt` works on it directly.

Two guards run before it's written, because [`install.ps1`](install.ps1) depends on the result and a silently
wrong manifest is worse than a failed release:

- a duplicate asset basename fails the release rather than publishing one of two different files under one
  name;
- a missing `Tack-win-Setup.exe`, `Tack-win-arm64-Setup.exe` or either Velopack feed (`releases.win.json`,
  `releases.win-arm64.json`) fails the release, since the one-liner and `tack update` resolve them by name.

Pull requests run [`ci.yml`](.github/workflows/ci.yml) on both architectures: the tests, the installer
tests, the same publishes, the architecture check and a `tack --version`. A broken ARM64 toolchain then
shows up on the PR rather than on a release tag.

`install.ps1` refuses to install a release that has no `SHA256SUMS.txt`. If you ever hand-upload a release,
run `publish.bat` (it writes the same manifest into `releases\`) and include the file.

**What this does and doesn't buy.** Checksums prove the bytes you ran are the bytes that were published —
they catch truncated downloads, a proxy or mirror rewriting the payload, and tampering anywhere between
GitHub and the disk. They are *not* a signature: the manifest lives on the same release as the installer, so
anyone who could replace one could replace both. Closing that gap needs code signing, which is still to come.

`install.ps1` must stay **pure ASCII**. It has no byte-order mark, so Windows PowerShell 5.1 reads it in the
system codepage, where a stray em dash becomes a curly quote that PowerShell treats as a string delimiter.
[`tools/test-install.ps1`](tools/test-install.ps1) checks that and the installer's other hard-won lessons.

### Building locally (optional)

If you want to produce release artifacts without pushing a tag, install the `vpk` CLI once:

```
dotnet tool install -g vpk
```

Then run:

```
publish.bat                # x64: Tack-win-Setup.exe + SHA256SUMS.txt
publish.bat arm64          # ARM64: Tack-win-arm64-Setup.exe + SHA256SUMS.txt
publish.bat 1.2.3 arm64    # a version too, in either order
```

Artifacts land in `releases/`; each architecture is published into its own emptied `publish\win-<arch>\`
first, so one can't leak into the other. NativeAOT needs Visual Studio's **Desktop development with C++**
workload to link (plus its **C++ ARM64 build tools** for arm64). Without it, `publish.bat` falls back to a self-contained single-file shim, which works but starts
noticeably slower than a CI build. `publish.bat` hashes everything currently in `releases\`, which
accumulates older versions' `.nupkg`s locally; CI starts from a clean artifact set.

## Development

Requirements: .NET 10 SDK

```
run.bat --help          # the CLI, from source
dotnet test             # the test suite
```

The tests never touch the network: install sources parse recorded indexes and the installer runs against a fake
downloader. Set `TACK_LIVE_TESTS=1` to add the tests that really download from nodejs.org and python.org.

`Tack.Core` is the engine (config, resolution, reshim and PATH handling). `Tack.Cli` is the Spectre.Console
front end, and `Tack.Shim` is the NativeAOT proxy. The CLI only formats output: every decision is made in
Core, so it's all unit-testable.

Debug builds run as an isolated **dev profile**. They keep their own config, `resolved.json`, shims and managed installs under
`%LocalAppData%\tack (Dev)\`, so hacking on tack never touches your real setup. After a rebuild,
`run.bat reshim` refreshes the dev shims. Set `TACK_DEV=0` to point a debug build at the real profile, or
`TACK_DEV=1` to force a release build into dev.

To try a dev build as if it were really installed, run `run.bat setup`. This puts the dev shims on your user
PATH, **directly behind** the release tack's. The dev build then beats every per-user install but never the
release tack. Run the release `tack disable` to hand shared commands like `node` over to dev, and
`tack enable` to take them back. `run.bat setup --remove` takes the dev shims off your PATH again.

Useful switches for debugging the shim:

- `TACK_SHIM_DEBUG=1` makes the shim trace its decisions to stderr.
- `TACK_RESOLVED=<path>` points the shim at a specific `resolved.json`. If that file doesn't exist, the shim
  treats it as no config and passes straight through.

Without `TACK_RESOLVED`, a shim reads only the `resolved.json` in the calling account's own `%LocalAppData%`. It
picks `tack` or `tack (Dev)` from the name of the folder its shims folder is in (not from `TACK_DEV`). An account
with no config, such as SYSTEM, a service or another user, just gets passthrough.

[`tools/bench-shim.ps1`](tools/bench-shim.ps1) measures the shim's start-up overhead against a stub tool.
