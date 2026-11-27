# Continuous integration

**Status: Unity CI is running (option A) since 2026-11-27.** The
`unity-host.yml` workflow is active and runs on **pegasus**, a Windows 11 PC with
Unity 6000.3.29f1 activated, through a forgejo-runner registered for this repository
only (label `unity`, host mode). It runs the edit-mode tests on every push and builds
the **Windows** player on `main`; Linux and macOS players are not built yet. The other
two workflows (`dotnet-tests.yml`, `unity-gameci.yml`) still wait in
`.forgejo/workflow-templates/`, a folder Forgejo does not read.

## What is here

| Path | What it does |
| --- | --- |
| `DotNet/OpenSkylines.Pure.sln` | Builds the Unity-free game code as plain .NET and runs its tests with NUnit, including the string and translation checks. No Unity, no license, about a minute. |
| `Tools/ci/unity.sh`, `Tools/ci/unity.ps1` | Run Unity in batch mode: edit-mode tests, or a Linux, Windows or macOS player. Same commands on every OS. |
| `Tests/EditMode/*Benchmarks.cs` | Benchmark tests (category `Benchmark`) of the hot paths. They run with the rest and fail only 25 times over budget; `OPENSKYLINES_BENCH_STRICT=1` makes the budget the limit on the reference machine. See [PERFORMANCE.md](PERFORMANCE.md). |
| `Tools/ci/check-pure-sources.sh` | Lists Unity-free files that the .NET build does not cover yet. |
| `Assets/OpenSkylines/Editor/PlayerBuild.cs` | The build entry points the scripts and workflows call. |
| `.forgejo/workflow-templates/dotnet-tests.yml` | Workflow: the plain .NET tests, on any runner. |
| `.forgejo/workflows/unity-host.yml` | **Active.** Workflow, option A: edit-mode tests and the three players on a machine with Unity already installed and activated. |
| `.forgejo/workflow-templates/unity-gameci.yml` | Workflow, option B: the same in GameCI's Docker images, with the license in Forgejo secrets. |

All of it works locally today; only the Forgejo side waits.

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

.\Tools\ci\unity.ps1 test-editmode           # Windows
.\Tools\ci\unity.ps1 build windows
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
repository that fails on hard-coded player-facing text, a translation template
out of date with the code, or a broken language file. See "Text" in
[UI.md](UI.md) and [TRANSLATING.md](TRANSLATING.md).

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

## Turning CI on

Do these when the Forgejo server can take runners. Nothing here has been
enabled.

### 1. The .NET tests (easy, no Unity)

1. Register any Forgejo runner with the default `docker` label
   ([Forgejo runner docs](https://forgejo.org/docs/latest/admin/actions/)).
2. Copy the workflow and push:

   ```
   git mv .forgejo/workflow-templates/dotnet-tests.yml .forgejo/workflows/
   ```

### 2. Unity tests and builds: pick A or B

**A. A machine that already has Unity (recommended to start).** For example
freyja, or any PC or Mac where Unity 6000.3.29f1 is installed with the three
Mono build modules and signed in to Unity Hub. The workflow uses that
machine's own license, so no Unity secret goes into Forgejo.

1. Install [forgejo-runner](https://forgejo.org/docs/latest/admin/actions/),
   Git with Git LFS, and Node.js (the checkout, cache and upload actions are
   JavaScript). On Windows, PowerShell 5.1 (built in) is enough.
2. In Forgejo, **Settings > Actions > Runners**, create a registration token,
   then register in host mode with the `unity` label:

   ```
   forgejo-runner register --instance https://source.tiagoagueda.com \
     --token <registration token> --name unity-builder --labels unity:host
   ```

   Run it as the user who is signed in to Unity Hub, since the license is
   per user and machine.
3. `git mv .forgejo/workflow-templates/unity-host.yml .forgejo/workflows/` and push.

On freyja, CI shares the CPU and the single Unity install with the agents
working there. The runner checks out into its own folder, so it never touches
the main clones, but a build will slow everything else down while it runs.

**B. GameCI in Docker, license in Forgejo secrets.** For a dedicated Linux
box with Docker (about 16 GB RAM, 50 GB free disk).

1. Install forgejo-runner, register it in host mode with the label
   `unity-docker` (`--labels unity-docker:host`). Host mode is required:
   GameCI starts Unity with its own `docker run`, which can't see the checkout
   from inside a job container.
2. Add the license secrets (see [Unity licensing](#unity-licensing)).
3. `git mv .forgejo/workflow-templates/unity-gameci.yml .forgejo/workflows/` and push.

Use A or B, not both, or every push runs the Unity tests twice.

### 3. Check it

Push a commit and open the repository's **Actions** tab. The first Unity run
is slow because it imports the whole project; later runs reuse the cached
`Library` folder. Players appear as downloadable artifacts for 14 days.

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
