# First open in the Unity editor

> **Done.** The project was first opened with Unity 6000.3.28f1 (6.3 LTS) and the
> generated files are committed. Packages now pin Entities 1.5.0, Entities
> Graphics 1.5.0, Input System 1.20.1, URP 17.3.0 and Test Framework 1.6.0.
> This page is kept for reference. Batch-mode equivalents of the steps below:
>
> ```
> Unity.exe -batchmode -quit -projectPath . -executeMethod OpenSkylines.Editor.ProjectSetup.RunBatch
> Unity.exe -batchmode -projectPath . -runTests -testPlatform EditMode -testResults results.xml
> Unity.exe -batchmode -quit -projectPath . -buildTarget Win64 -executeMethod OpenSkylines.Editor.PlayerBuild.BuildWindows64
> ```

This repository was set up by hand, without the Unity editor, so a few things
only exist after the project has been opened once. Do this once, on one
machine, and commit the result. Nobody needs to repeat it afterwards.

## Steps

1. **Install the latest Unity 6 LTS** from Unity Hub, with the Linux, Windows
   and Mac Mono build support modules you need.
2. **Unity Hub > Add > Add project from disk**, pick the cloned folder, and open
   it with that Unity 6 LTS version. Unity creates `Library/`, the missing
   `ProjectSettings/*.asset` files, `ProjectVersion.txt` and a `.meta` file for
   every file under `Assets/`.
3. **Packages.** `Packages/manifest.json` pins versions known to exist for
   Unity 6.0 (Entities 1.3.2, Entities Graphics 1.3.2, Input System 1.11.2).
   If your LTS is newer, open **Window > Package Manager**, select
   Entities, Entities Graphics and Input System, and **Update** each to the
   version marked as recommended for your editor. URP follows the editor
   automatically. Burst, Collections and Mathematics come in as dependencies
   of Entities.
4. **Automatic setup.** `Assets/OpenSkylines/Editor/ProjectSetup.cs` runs once
   by itself when scripts compile. It:
   - creates the URP asset and renderer in `Assets/Settings/` and assigns them
     to Graphics and every Quality level,
   - sets company and product name, linear colour space,
   - sets **Active Input Handling** to *Input System Package (New)*,
   - creates `Assets/Scenes/Sandbox.unity` (sun, 4 km ground plane, RTS camera,
     debug overlay) and adds it to Build Settings.

   When Unity asks to restart for the input change, say yes. If anything was
   skipped, run **OpenSkylines > Set Up Project** from the menu bar; it is safe
   to run again.
5. **Check it works.** Open `Assets/Scenes/Sandbox.unity` and press Play. You
   should be able to pan, rotate and zoom over the green plane, and the top-left
   overlay should show the tick counter climbing (30 per second). Then run
   **Window > General > Test Runner > EditMode > Run All**; all tests should pass.
6. **Commit** everything Unity generated:

   ```
   git add -A
   git status        # expect Assets/**.meta, Assets/Settings, Assets/Scenes,
                     # Packages/packages-lock.json, ProjectSettings/*
   git commit -m "Add files generated on first open in Unity"
   git push
   ```

   `Library/`, `Temp/`, `Logs/` and `UserSettings/` are ignored on purpose.

## If something goes wrong

- **Compile errors after updating packages:** the code targets Entities 1.3;
  newer Entities versions sometimes rename APIs. Send the Console errors and
  they can be fixed in a follow-up.
- **Package resolution error on open:** a pinned version may not be offered for
  your editor. Edit the version in `Packages/manifest.json` to the one Package
  Manager recommends, or remove the line and add the package again from
  Package Manager.
- **Pink ground:** the URP asset is not assigned. Run
  **OpenSkylines > Set Up Project**.
- **Camera does not move:** Active Input Handling is still on the old Input
  Manager. Set it in **Project Settings > Player > Other Settings** and restart.

## After that

CI needs a runner and the Unity license secrets on the server; see
[CI.md](CI.md).
