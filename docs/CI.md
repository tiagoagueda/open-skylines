# Continuous integration

**Status: running** (issue #379, 28 November 2026). Every push and pull
request runs the plain .NET tests on the shared Linux runner, twice (the
second time under the pt-PT culture). Every push to this repository runs the
Unity edit-mode tests on a Windows runner labelled `unity` (pegasus or
frigg); pushes to `main` (and manual runs) also build the Windows player
there, in the same job. Pull requests don't run on those runners (see
[Pull requests and the Unity runner](#pull-requests-and-the-unity-runner)).
See [The runners](#the-runners). Results are on the repository's **Actions**
tab.

## What is here

| Path | What it does |
| --- | --- |
| `DotNet/OpenSkylines.Pure.sln` | Builds the Unity-free game code as plain .NET and runs its tests with NUnit, including the string and translation checks. No Unity, no license, about a minute. |
| `Tools/ci/unity.sh`, `Tools/ci/unity.ps1` | Run Unity in batch mode: edit-mode tests, or a Linux, Windows or macOS player of the game (`build`) or of the asset editor (`asset-editor`). Same commands on every OS. |
| `Tests/EditMode/*Benchmarks.cs` | Benchmark tests (category `Benchmark`) of the hot paths. They run with the rest and fail only 25 times over budget; `OPENSKYLINES_BENCH_STRICT=1` makes the budget the limit on the reference machine. See [PERFORMANCE.md](PERFORMANCE.md). |
| `Tools/ci/check-pure-sources.sh` | Lists Unity-free files that the .NET build does not cover yet. |
| `Tools/assets/check_generated.py` | Runs every asset generator in a temporary copy and lists the package files that come out different from the repository's (issue #440; [ASSETS.md](ASSETS.md)). |
| `Tools/ci/github_readme.py` | Writes `.github/README.md` from `README.md`; `--check` fails when it is out of date (issue #622; [The GitHub mirror](#the-github-mirror)). |
| `Tools/ci/bitcoin_qr.py` | Writes `docs/images/donate-bitcoin*.svg`, the two theme variants of the Bitcoin QR code, from `Donations.BitcoinQr`; `--check` fails when either is out of date (issue #822; [UI.md](UI.md)). |
| `DotNet/OpenSkylines.Pure.Tests/TestCulture.cs` | Runs the .NET tests under the culture `OPENSKYLINES_TEST_CULTURE` names (`pt-PT` in CI). |
| `Assets/OpenSkylines/Editor/PlayerBuild.cs`, `AssetEditorBuild.cs` | The build entry points the scripts and workflows call (game, asset editor). |
| `.forgejo/workflows/dotnet-tests.yml` | Active: the plain .NET tests on the Linux runner (`ubuntu-latest`), in the invariant and the pt-PT culture, the asset generators' check and the mirror README's check. |
| `.forgejo/workflows/unity.yml` | Active: one job on pegasus or frigg (label `unity`): edit-mode tests on every push, then the Windows player on `main` and on demand. |
| `.forgejo/workflow-templates/unity-gameci.yml` | Not active: the same in GameCI's Docker images, with the license in Forgejo secrets, for a Linux box with Docker (option B below); also builds the asset editor for all three systems. |
| `.forgejo/workflow-templates/asset-editor-native.yml` | Not active: the asset editor's Linux and macOS players, each on its own system (see [Asset editor players](#asset-editor-players)). |

All of it also works locally.

## Running it locally

**Plain .NET tests** (needs the .NET 8 SDK and the Git LFS files: the
governance script tests load `Assets/ThirdParty/LuaCSharp/Lua.dll`, the
asset pack tests read the packs' models):

```
git lfs pull
dotnet test DotNet/OpenSkylines.Pure.sln
```

**Edit-mode tests and players** (needs Unity 6000.3.29f1 from Unity Hub, with
the Linux, Windows and Mac *Mono* build support modules; close the editor
first, since Unity can't open the same project twice):

```
Tools/ci/unity.sh test-editmode              # Linux, macOS
Tools/ci/unity.sh build linux|windows|macos  # player into Build/<target>/
Tools/ci/unity.sh asset-editor linux|windows|macos  # asset editor into Build/AssetEditor<target>/

.\Tools\ci\unity.ps1 test-editmode           # Windows
.\Tools\ci\unity.ps1 build windows
.\Tools\ci\unity.ps1 asset-editor windows
```

The scripts find the editor under the default Unity Hub folder; set
`UNITY_EDITOR` to the editor executable to use another one. Unity's log goes
to `Logs/ci-*.log` and test results to `Logs/editmode-results.xml` (both
ignored by git). Exit codes: 0 passed, 2 tests failed, 3 the run could not
start, 69 Unity not found.

The Unity commands underneath, if you prefer them directly:

```
Unity -batchmode -nographics -projectPath . -runTests -testPlatform EditMode -testResults results.xml
Unity -batchmode -nographics -quit -projectPath . -buildTarget Linux64 -executeMethod OpenSkylines.Editor.PlayerBuild.BuildFromCommandLine [-buildOutput <path>]
```

`-buildTarget` is `Linux64`, `Win64` or `OSXUniversal`.

## What a player build carries

Besides the game, every player build (from these scripts or the Build
Profiles window) gets its licence notices, copied after the build by
`Assets/OpenSkylines/Editor/BuildLicences.cs`:

- a `Licences` folder next to the executable (next to the `.app` on macOS)
  with the repository's `LICENSE` (MIT), `Assets/ThirdParty/CREDITS.md`, and
  every licence or notice file under `Assets/ThirdParty/` (any name starting
  with LICENSE, LICENCE, NOTICE or COPYING), each in its project's folder:
  `Licences/ABStreet/LICENSE.txt`, `Licences/ABStreet/NOTICE.txt`,
  `Licences/Lucide/LICENSE.txt` and so on;
- the same files in the player's `StreamingAssets/Licences`, where the main
  menu's Credits page reads them.

The repository's files are the only source; nothing is generated under
`Assets/`. A new third-party project needs only its licence file in its own
folder under `Assets/ThirdParty/` and its line in `CREDITS.md`. A build stops
with an error when `LICENSE` is missing or the copy fails, and
`PlayerBuild` exits with code 1 in batch mode when the `Licences` folder is
not next to the executable afterwards. `LicenceFilesTests` checks the list.

## The plain .NET build

Much of the game's logic (economy, modding, calendar, localisation, setup,
GeoTIFF import, UI icon and date helpers) uses no Unity API. `DotNet/` compiles
those files straight from `Assets/`, nothing copied, as a .NET Standard 2.1
library with C# 9, the same profile and language version Unity 6 uses, so code
that builds here builds in Unity. The tests are the edit-mode test files that
only touch that code (`EconomyModelTests`, `ModdingTests`), run by plain
NUnit 3. They keep running in Unity's Test Runner too.

The same solution holds the string tools (`OpenSkylines.I18n`) and their tests
(`OpenSkylines.I18n.Tests`): the localisation code, plus a check of the whole
repository that fails on hard-coded player-facing text or a translation
template out of date with the code. Problems in a language file (`.po`) never
fail: translations come from Weblate (issue #594). The workflow's "Report
translation problems" step lists them (`I18n -- check`, lines starting with
`warning:`). See "Text" in
[UI.md](UI.md) and [TRANSLATING.md](TRANSLATING.md). It also builds `ossign`
(`OpenSkylines.Sign`), the package signing tool for authors ("Signing" in
[MODDING.md](MODDING.md)).

**Culture.** The CI container has no `LANG`, so the first run is in the
invariant culture, but players run the game in their own: pt-PT writes `1,5`
for 1.5 and compares text by its own rules. CI therefore runs the suite a
second time with `OPENSKYLINES_TEST_CULTURE=pt-PT`; the `[SetUpFixture]` in
`DotNet/OpenSkylines.Pure.Tests/TestCulture.cs` (also linked into the string
tool tests) sets that culture on every test thread, and fails the run if the
runtime has no such culture. Locally:

```
OPENSKYLINES_TEST_CULTURE=pt-PT dotnet test DotNet/OpenSkylines.Pure.sln
```

Code that parses or formats numbers for files, saves or the network names
`CultureInfo.InvariantCulture`; a test that fails only in the second run is
such a bug (issue #525).

**Determinism.** The .NET run proves determinism on CoreCLR only. The game
runs on Unity's Mono (and IL2CPP, which may fuse multiply-adds), where float
code can round differently, so the Unity edit-mode run is the authority for
the determinism tests: a determinism test that passes in .NET and fails in
Unity is a real failure.

Rules for keeping it working:

- A file can join `OpenSkylines.Pure.csproj` when it uses no `UnityEngine`,
  `UnityEditor` or `Unity.*` namespace and depends only on files already
  linked. `Tools/ci/check-pure-sources.sh` lists candidates.
- A test file can join `OpenSkylines.Pure.Tests.csproj` under the same rule.
- `DotNet/OpenSkylines.Pure/UnityShims.cs` stands in for the few Unity
  attributes and paths such files mention (`RuntimeInitializeOnLoadMethod`,
  `Application.streamingAssetsPath`). Add only attributes and plain values
  there; a file that needs real engine behaviour stays out.
- Not covered yet: `Scripting/` (uses `Unity.Mathematics.Random` and
  `SimClock`), `SimRandom`, terrain and roads (`Unity.Mathematics`). Moving
  their maths off `Unity.Mathematics` would bring them in, but it isn't worth
  changing game code for that alone.

## The runners

**.NET tests: `ouranos`**, the server-wide Linux runner (labels
`ubuntu-latest`, `ubuntu-24.04`, `ubuntu-22.04`). The job runs in a
`node:22-bookworm` container, as Postulo's CI does, installs Git LFS, checks
out with the LFS files, sets up .NET 8 and runs `DotNet/OpenSkylines.Pure.sln`,
then again under pt-PT. The test results (`.trx`, one per run) are an
artifact of the run. Last, it runs `Tools/assets/check_generated.py`, which
fails when an asset generator writes a package file other than the
committed one (a generator that is not byte-stable across machines, or a
generator change committed without its output), for every generator, and
`Tools/ci/github_readme.py --check` (see
[The GitHub mirror](#the-github-mirror)), and
`Tools/ci/bitcoin_qr.py --check`, which fails when
`docs/images/donate-bitcoin*.svg` no longer matches `Donations.BitcoinQr`
(issue #822).

**Unity: `pegasus-unity`**, registered for this repository only, with the
label `unity`, kept for Unity tests and Windows builds. It runs
`C:\forgejo-runner\forgejo-runner.exe` in host mode on pegasus (Windows,
Unity 6000.3.29f1 with Windows and Linux build support, signed in to Unity
Hub as the runner's user). The project pins the same 6000.3.29f1 (since
27 November 2026), so `Tools/ci/unity.ps1` finds that editor itself.

**Second Windows runner: `frigg`** (since 5 December 2026, issue #873),
registered for this repository only, in host mode, with the labels `unity`,
`windows` and `frigg`. frigg is a small laptop
(i5-4200U, 2 cores, 8 GB) at the bottom of what Unity 6 accepts. It has
Unity 6000.3.29f1 with Windows and Linux (Mono) build support, Unity Hub,
Node.js LTS and Visual Studio 2022 Build Tools (C++ x64). The runner is
`C:\forgejo-runner\forgejo-runner.exe` v13.2.2, built from source (Forgejo
publishes no Windows binary), and runs as the scheduled task `forgejo-runner`
at startup as the runner's user, with its log in
`C:\forgejo-runner\runner.log`. Unity Hub is signed in as that user.

**Two `unity` runners:** Forgejo does not balance between runners: a queued
job goes to the first idle runner with the label that asks for work. Pushes
to two branches can run at once, one per machine, and when one machine is
off the other takes everything; but a job may land on frigg, which takes
several times longer than pegasus, while pegasus is free. So that a run
never splits across machines, the tests and the build are one job (the
build steps run only on `main` and manual runs): the build needs the clone
the tests just left, and each machine has its own clone and its own copies
of results and players.

**Slow tests:** frigg takes about three times as long as pegasus (the
edit-mode run took 50 minutes there on 5 December 2026). Unity's test
framework stops a test after 180 s unless the test method itself carries
`[Timeout]`; on a class or the assembly the attribute is ignored. So any test
that takes more than a minute on pegasus gets
`[Timeout(TestTimeouts.Slow)]` (15 minutes,
`Assets/OpenSkylines/Tests/EditMode/TestTimeouts.cs`). Without it, it can
pass on pegasus and fail on frigg with "Timeout value of 180000 ms was
exceeded". The run's results list each test's duration.

How the Unity jobs work, and why:

- **Node.js** (LTS, installed with winget on 27 November 2026, on frigg on
  5 December) is on both machines for the `upload-artifact` steps. The runner
  is a scheduled task (`forgejo-runner-unity` on pegasus, `forgejo-runner` on
  frigg); restart it after changing the machine's PATH.
- **A clone that stays:** the checkout is done with git, not
  `actions/checkout`, into `%USERPROFILE%\forgejo-ci\open-skylines`. Each run
  fetches the pushed ref, checks out its commit, removes every untracked and
  ignored file except `Library` and `Logs` (`git clean -ffdx -e /Library/ -e
  /Logs/`: baked EntityScenes, `Build`, `Temp`, `Assets/AssetStoreTools*` and
  the like go, so nothing one branch left is compiled into or shipped with
  the next) and pulls the LFS files. Git runs with `core.hooksPath` set to an
  empty folder outside the clone and `core.fsmonitor=false`, so no hook or
  command an earlier run wrote into `.git` runs. Unity's `Library` survives
  between runs; on the very first run it is copied from pegasus's own
  `unity-ci` clone when there is one.
- **Leftover processes:** cancelling a run (a newer push to the same branch
  does) kills the step's shell but not `Unity.exe` or the smoke test's player,
  which keep the project locked. Each job therefore starts by stopping, with
  their process trees, every process whose executable is inside the clone and
  every `Unity*` or `bee_backend` process whose command line names it. That is
  safe because each runner takes one job at a time; a second runner on the
  same machine would need its own clone first (issue #522).
- **Event values through `env:`:** the ref, commit, run number and server URL
  reach the scripts as environment variables (`$env:REF`), never pasted into
  the script text, where a branch name holding `$(...)` or quotes would run as
  code (issue #523).
- **Pinned actions and image:** every `uses:` names a commit, with its tag in
  a comment, and the .NET job's container image a digest, so a moved tag
  cannot change what runs (`upload-artifact` runs Node on the runner machine itself).
  To update one, look up the tag's commit with
  `git ls-remote https://data.forgejo.org/actions/<name> refs/tags/<tag>`
  (the same commits as on GitHub) and the image's index digest with
  `docker buildx imagetools inspect node:22-bookworm`. Pinned on
  28 November 2026: checkout v4.4.0, setup-dotnet v4.3.1, upload-artifact
  v3.2.1 (v4 needs GitHub's artifact service).
- **Results:** the artifact `editmode-results` (the NUnit XML and Unity's
  log), also kept on the machine that ran the job in
  `%USERPROFILE%\forgejo-ci\results\<run>\`.
  The run's log prints the totals and every failed test with its message.
- **Players:** the artifact `OpenSkylines-windows` (a zip, kept 14 days; the
  build log as `build-log-windows` when a build fails), also kept on the
  machine that built it in `%USERPROFILE%\forgejo-ci\builds\`, the ten
  newest there. The run's log names the machine.
- **Checks on the player:** the build fails unless the executable was
  replaced with the shortcut-launch fix (issue #1; Unity's own executable
  hangs when started from a shortcut), which needs the **Visual Studio 2022
  Build Tools with the C++ x64 workload** (installed with winget on
  28 November 2026). Then the player is started in batch mode and must stay
  up for 40 s, which catches types the player's Mono cannot load; the run
  fails with its own message when the player or its log is missing.
- **One job at a time:** each runner takes one job at a time, and a newer push
  to the same branch cancels the older run. The workflow's Unity and a manual
  Unity run on pegasus (`unity-ci`) can overlap; they use separate clones.
- **Linux and macOS players** are not built: the runner is for Windows builds,
  and pegasus has no Mac build support. `Tools/ci/unity.ps1 build linux` still
  works there by hand. Nor is the asset editor (see below).

## Pull requests and the Unity runner

pegasus runs jobs in host mode, as the user who holds the Unity licence, in
the clone that later `main` builds and the shipped player come from. A pull
request's code (its own `Tools/ci/unity.ps1`, its editor scripts, anything
it writes into the clone) would run there too, so `unity.yml` has no
`pull_request` trigger (issue #521). It runs on pushes to this repository,
which only people with write access can make, and on manual runs.

- **A branch in this repository** gets the Unity tests on every push, before
  and after its pull request is opened.
- **A pull request from a fork** gets the .NET tests (in a container on the
  shared runner) at once. For the Unity tests, a maintainer reads the change,
  then pushes it to a branch here (`git fetch <fork> <branch>` and
  `git push origin FETCH_HEAD:refs/heads/pr/<n>`), or starts **Unity** from
  the Actions tab on such a branch.
- The GameCI template (`unity-gameci.yml`) has no `pull_request` trigger
  either: its runner is in host mode and its jobs hold the licence secrets.

What still carries over between runs is Unity's `Library` (its import cache,
compiled assemblies included) and `Logs`. Only trusted pushes write to them;
if anything there is in doubt, delete the clone's `Library` and the next run
imports from the seed again.

## The GitHub mirror

The project lives on Forgejo, at
[source.tiagoagueda.com/tiagoagueda/open-skylines](https://source.tiagoagueda.com/tiagoagueda/open-skylines):
the code, the issues, the pull requests and CI. The copy at
[github.com/tiagoagueda/open-skylines](https://github.com/tiagoagueda/open-skylines)
is a **read-only mirror** that Forgejo pushes to by itself (issue #622);
nothing is developed there, and its issues are turned off. A few things in the
repository exist only for that copy:

- **`.github/README.md`.** GitHub shows it in preference to the root README,
  and Forgejo ignores it. It is the root README with a notice on top (this is
  a mirror; issues, suggestions and pull requests go to Forgejo) and with
  every relative link and picture made absolute on Forgejo, since GitHub
  would resolve them from `.github/`. It is **generated**: never edit it by
  hand. After changing `README.md`, run

  ```
  python3 Tools/ci/github_readme.py
  ```

  (`python` on Windows; standard library only) and commit both files. CI runs
  it with `--check`, which fails when `.github/README.md` is out of date or
  when `README.md` links to a file that is not in the repository. The file is
  written with LF line endings on every system and the check ignores line
  endings, so it gives the same answer on Windows and Linux.
- **`.github/FUNDING.yml`.** The mirror's Sponsor button (issue #623): Buy Me
  a Coffee, and a custom link to [FUNDING.md](../FUNDING.md) on the mirror,
  which has the Bitcoin address (GitHub has no field for one). Correct the
  link if the mirror gets another name. Forgejo does not read this file here:
  its own donation button comes from **`.forgejo/FUNDING.yml`** (issue #835),
  with the same account and `FUNDING.md` on Forgejo. Forgejo looks in
  `.forgejo/`, then `.github/`, then the root, and uses only the first funding
  file it finds.
- **`.github/ISSUE_TEMPLATE/config.yml`.** Turns blank issues off on GitHub
  and makes its New issue button point at Forgejo's issue chooser. Forgejo's
  own templates are in `.forgejo/issue_template/`.

Being outside `Assets/`, none of these needs a Unity `.meta` file.

The mirror's own settings are on the servers, not in the repository: the push
mirror in Forgejo's repository settings, and on GitHub the description and
website pointing at Forgejo, with issues, wiki and projects off.

## Asset editor players

The asset editor (docs/ASSETS.md, "Builds") has the same three targets as
the game, through `OpenSkylines.Editor.AssetEditorBuild.BuildFromCommandLine`
and `Tools/ci/unity.sh asset-editor <linux|windows|macos>`. No active
workflow builds it yet, since no Linux or Mac runner exists. To turn it on:

- **Native runners (preferred):** register a Linux and/or a Mac machine with
  Unity as in option A below, with the labels `unity-linux:host` and
  `unity-macos:host`, then copy
  `.forgejo/workflow-templates/asset-editor-native.yml` into
  `.forgejo/workflows/` (drop the matrix entry of a machine you don't have).
  It builds on `main` and on demand, starts the player for 40 s as a smoke
  test, and uploads a `.tar.gz` (Linux) or a `ditto` zip (macOS, which keeps
  the bundle intact).
- **GameCI:** the `asset-editor` job of `unity-gameci.yml` builds all three
  in Docker when that template is turned on (option B).
- **pegasus by hand:** `Tools\ci\unity.ps1 asset-editor linux` cross-builds
  the Linux player with the Mono module pegasus has; a Mac player needs the
  Mac Build Support module, which pegasus lacks.

Not verified yet: a Linux or macOS asset editor build has not been made on
any machine (none had the modules when issue #369 was done), so the first
run may meet the Burst cross-compilation limit below.

## Other ways to run Unity in CI

The current setup is option A on pegasus. The notes below are for adding or
moving a Unity runner.

**A. A machine that already has Unity (what pegasus is).** Any PC or Mac
where Unity 6000.3.x is installed with the build modules wanted and signed in
to Unity Hub. The workflow uses that machine's own license, so no Unity secret
goes into Forgejo.

1. Install [forgejo-runner](https://forgejo.org/docs/latest/admin/actions/),
   Git with Git LFS and PowerShell 7 (`pwsh`). `unity.yml` needs nothing else;
   Node.js only if you add JavaScript actions such as `upload-artifact`.
2. In Forgejo, **Settings > Actions > Runners**, create a registration token,
   then register in host mode with the `unity` label:

   ```
   forgejo-runner register --instance https://source.tiagoagueda.com \
     --token <registration token> --name unity-builder --labels unity:host
   ```

   Run it as the user who is signed in to Unity Hub, since the license is
   per user and machine.
3. Set `UNITY_EDITOR` in `unity.yml` to that machine's editor if its
   version differs.

A runner on a machine people also work on (freyja, for example) shares the
CPU and the Unity install with them; it checks out into its own folder, so it
never touches the main clones, but a build slows everything else down.

**B. GameCI in Docker, license in Forgejo secrets.** For a dedicated Linux
box with Docker (about 16 GB RAM, 50 GB free disk).

1. Install forgejo-runner, register it in host mode with the label
   `unity-docker` (`--labels unity-docker:host`). Host mode is required:
   GameCI starts Unity with its own `docker run`, which can't see the checkout
   from inside a job container.
2. Add the license secrets (see [Unity licensing](#unity-licensing)).
3. `git mv .forgejo/workflow-templates/unity-gameci.yml .forgejo/workflows/` and push.

Use A or B, not both, or every push runs the Unity tests twice.

## Unity licensing

- **Which license.** Unity Personal is allowed while the project's revenue
  and funding stay under Unity's Personal threshold, which an open-source
  project with no income does. CI uses the same license as the editor.
- **Option A** needs nothing extra: the editor on the runner machine is
  already activated through Unity Hub. If activation lapses, open Unity Hub
  on that machine as the runner's user and sign in again.
- **Option B** needs three repository secrets, set in Forgejo under
  **Settings > Actions > Secrets**:

  | Secret | Value |
  | --- | --- |
  | `UNITY_EMAIL` | Unity ID email |
  | `UNITY_PASSWORD` | Unity ID password |
  | `UNITY_LICENSE` | Contents of a `Unity_lic.ulf` file (Personal) |

  To get the `.ulf` for Personal, activate Unity once in Unity Hub on any
  machine and copy the file: Windows `C:\ProgramData\Unity\Unity_lic.ulf`,
  macOS `/Library/Application Support/Unity/Unity_lic.ulf`, Linux
  `~/.local/share/unity3d/Unity/Unity_lic.ulf`. GameCI's
  [activation guide](https://game.ci/docs/github/activation) has the details.
  With a Pro or Plus license, use `UNITY_SERIAL` instead of `UNITY_LICENSE`.
- **Seats.** Each activation takes a seat on your Unity ID. GameCI returns
  the seat when a job ends, but a crashed job can leave one taken; if
  activation starts failing, check and release seats at
  [id.unity.com](https://id.unity.com).
- **Keeping secrets secret.** Never commit a license file (`.gitignore`
  excludes `*.ulf` and `*.alf`). Keep credentials only in Forgejo secrets,
  which Forgejo masks in logs and, by default, does not pass to pull requests
  from forks.
  `Tools/ci/` scripts never take or print credentials. Don't add `set -x` or
  echo steps around the license.

## Cross-platform builds

- One machine can build all three players with the **Mono** scripting
  backend, as long as the three Mono build support modules are installed.
  **IL2CPP** needs the target's own OS, so it would need a Linux, Windows and
  Mac runner each.
- **Burst** compiles ahead of time for the target platform and may not
  support every cross-OS combination. If a cross build fails with a Burst
  AOT error, build that platform on its own OS, or turn Burst AOT off for that
  target in **Project Settings > Burst AOT Settings** for CI builds.
- **macOS players** from CI are unsigned and not notarised, so Gatekeeper
  warns on first launch (right-click > Open works). Signing and notarising
  need a Mac and an Apple Developer ID; leave that for release builds.
