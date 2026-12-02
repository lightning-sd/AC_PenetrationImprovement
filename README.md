# AC_PenetrationImprovement

English | [简体中文](README.cn.md)

A BepInEx 6 IL2CPP plugin for Aicomi. Version **1.0.1**.

Improves penile alignment, bending, and clipping in selected H animations, and addresses animation-specific length, rotation, and leftover-pose issues after transitions. Results can vary with character proportions, body models, and other pose-modifying plugins.

## Motivation

Some of Aicomi's native H animations constrain the penile tip near the female entry target. With uncensored models, this can produce unnatural stretching, rotation, or a tip that remains visible outside the body. This plugin aims to make those animations and their penetration effects look more natural.

## Approach

The plugin builds on the approach used by SVS_PenetrationImprovement for the preceding game, SVS. It combines target-position adjustments, adaptive length calculations, and bending corrections to improve alignment and deformation. It also references and ports front-end mesh clipping from the Aicomi plugin AC_KeepLength to reduce clipping in selected animations, with additional transition handling and pose restoration for stability.

## Features

- Separate controls for vaginal, anal, and oral targets: alignment, bending limits, position offsets, and tip thickness.
- Axial rotation correction according to the animation and its current state.
- Automatic length compensation after native IK in selected animations.
- Dynamic clipping of front-end geometry beyond the native tip plane in selected animations.
- Restoration or cleanup of temporary state when animations change, actors temporarily leave, or scenes end, reducing leftover poses.

## Requirements

- BepInEx 6 IL2CPP. Run the game at least once after installing it to generate the interop assemblies.
- BepInEx Configuration Manager for the settings UI. Install a compatible version to use the sliders in-game.

## Installation and use

1. Make sure the requirements above are met.
2. Close the game and copy `AC_PenetrationImprovement.dll` from the release package into `BepInEx/plugins`. If there is any older DLL of this plugin in `BepInEx/plugins`, Please move it out of `BepInEx/plugins`, including its subfolders. Keep only one installed copy.
3. Start the game, open BepInEx Configuration Manager, and find `AC_PenetrationImprovement`. The panel shortcut is determined by your configuration manager.
4. Enter an H animation and adjust the settings below as needed.

## Settings

![UI](figures/UI.png)

`General > Enable Plugin` is the master switch and is enabled by default.

The three sections—Vagina Penetration, Anal Penetration, and Mouth Penetration—control their respective targets.

| Setting | Purpose | Vaginal default | Anal default | Oral default |
| --- | --- | --- | --- | --- |
| Enable | Enable corrections for this region | On | On | On |
| Bending Mechanics | Enable bending correction in the standard branch | On | On | On |
| Bending Angle Limit | Symmetric bending correction limit; range 0–90° | ±40° | ±20° | ±20° |
| Fine Tune | Adjust the target position along the branch's target axis | 0 | 0 | 0 |
| Penis Size | Tip thickness scale; range 0.5–2 | 1 | 1 | 0.87 |

Fine Tune ranges from -0.1 to 0.4 for vaginal targets, and from -0.1 to 0.1 for anal and oral targets. Values use game coordinate units, not real-world centimeters. The angle slider limits the additional bending correction applied by the plugin; the actual correction also depends on penetration depth and other factors.

Some animations use dedicated length or rotation handling and may not respond to every slider.

Debugging:

- Detail Logging: Detailed runtime output, disabled by default. Enable when troubleshooting; it can generate substantial per-frame output.
- Animation ID Diagnostic: Animation resource, state, and scene identification output, disabled by default.

Logs are written to `BepInEx/LogOutput.log`. When reporting an issue, include the animation ID, LoopType if known, reproduction steps, and relevant logs.

## Building from source

You need Windows, the .NET 6 SDK or another SDK capable of building net6.0, and an Aicomi installation configured with BepInEx.

Open PowerShell in the repository directory and run the following, replacing the path with your game directory:

```powershell
.\Build.ps1 -GameRoot "D:\Games\Aicomi"
```

Alternatively, set the `AICOMI_GAME_ROOT` environment variable and run `Build.ps1`. The output is `artifacts/AC_PenetrationImprovement.dll`; the script does not install it automatically. Unity references must come from this game's `BepInEx/interop` directory, not from another Unity installation.

Source code and developer documentation are in `src/`. See `HISTORY.en.md` for the condensed development history and `THIRD_PARTY_NOTICES.en.md` for attribution and licensing information. The release package contains only the DLL, user documentation, and third-party notices; developer files are in the source package.

