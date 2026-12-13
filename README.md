# Cities: Skylines
# DriveIt (IOperateIt Revamped)
<img src="Images/banner.png" width="750px"/>

> This mod is rework of [IOperateItRevisited](https://github.com/will258012/IOperateItRevisited) by will258012 which is an updated version of [IOperateIt](https://github.com/tony56a/IOperateIt) by tony56a.

If you only want to *play* the mod, install the published version from Paradox Mods or the Steam Workshop instead of building it yourself. The instructions below are for **building DriveIt from source**.

## What you need

| Item | Notes |
|---|---|
| Cities: Skylines | Installed via Steam |
| Git for Windows | Free download: https://git-scm.com/downloads — install with the default options |
| Visual Studio 2022 **Community** | Free download: https://visualstudio.microsoft.com/vs/community/ — during installation, tick the workload **"Desktop development with .NET"**, then click Install |
| Internet connection | The first build automatically downloads a couple of small libraries |
| **UnifiedUILib** (GitHub release) | Download the library used at build time from https://github.com/kianzarrin/UnifiedUI/releases (step 3) |
| Steam Workshop: **UnifiedUI** | Subscribe to it before playing for optional UI components |
| Steam Workshop: **Harmony** | Subscribe to it before playing — the game needs it to load this mod |

No prior programming or Visual Studio experience is required; every click is spelled out below.

## Step 1 — Find your Cities: Skylines folder

1. Open Steam, right-click **Cities: Skylines** in your Library.
2. Choose **Manage** → **Browse local files**.
3. A window opens showing the game's files. Leave it open — everything below happens inside this folder. This is called the *game folder* below.

The mod's code must live inside this game folder, because the project refers to the game's own files by relative path.

## Step 2 — Download the source code

1. Inside the game folder, right-click an empty area and choose **Git Bash Here**.
   (If you don't see that option, open **Git Bash** from the Windows start menu and run `cd "C:\Path\To\Your\Cities Skylines"` first.)
2. Run this command:

   ```
   git clone --recursive https://github.com/bradleyq/IOperateItRevamped.git
   ```

   The `--recursive` part matters: the project uses a helper library (AlgernonCommons) that is stored as a *submodule* and is only downloaded by a recursive clone. Without it, the build will fail.
3. If you already cloned the repository earlier *without* `--recursive`, fix it instead by running:

   ```
   git submodule update --init --recursive
   ```

You now have a folder called `IOperateItRevamped` inside the game folder.

## Step 3 — Get UnifiedUILib (required for building)

The project compiles against the UnifiedUILib library and expects this exact file to exist:

```
<game folder>\UnifiedUI\UnifiedUILib.dll
```

1. Open https://github.com/kianzarrin/UnifiedUI/releases in your browser and download the latest release (the `.zip` file under its **Assets**).
2. Extract the archive and find `UnifiedUILib.dll` inside it.
3. In the game folder, create a folder named `UnifiedUI` (if it doesn't exist) and copy `UnifiedUILib.dll` into it, so the file is at `<game folder>\UnifiedUI\UnifiedUILib.dll`.

Note: this DLL only satisfies the build. If you also want the in-game Unified UI components (hotkeys, tool overlays) to work, the UnifiedUILib **mod** must be installed separately in the game as well — follow the installation instructions in that repository.

## Step 4 — Build the mod

1. Double-click `IOperateItRevamped\DriveIt.sln`. Windows opens it with Visual Studio. The first start can take a minute or two; if Visual Studio offers to install additional components, let it.
2. Look at the toolbar near the top of the window. There is a dropdown that usually says **Debug** — change it to **Release**.
3. In the menu, choose **Build** → **Build Solution** (or press `F7`).
4. Wait until the bottom status bar says **Build succeeded**. The first build downloads some packages, so it may take a few minutes.
5. The finished mod is in `IOperateItRevamped\DriveIt\bin\Release\net35\`. The important file is `DriveIt.dll`, but the whole folder's contents are needed (step 5).

## Step 5 — Install the mod into the game

1. In the **game folder** (step 1), create a new folder named exactly `DriveIt` (skip this if one already exists).
2. Copy *everything* from `IOperateItRevamped\DriveIt\bin\Release\net35` into that `DriveIt` folder. Afterwards the folder should contain at least:
   - `DriveIt.dll`
   - `CitiesHarmony.API.dll`
   - `UnifiedUILib.dll`
   - `Resources` (folder)
   - `Translations` (folder)
3. Start the game. Local mods load automatically — there is no in-game switch to flip. Make sure **Harmony** is subscribed and enabled in Steam, then drive to any vehicle and use the new Drive It button.

## Troubleshooting

- **Build errors mentioning `Assembly-CSharp`, `ColossalManaged` or `ICities`** — Visual Studio cannot find the game's files. Make sure the `IOperateItRevamped` folder is inside the game folder (step 1). If it still fails: in Visual Studio open **Solution Explorer** (View → Solution Explorer), right-click the broken reference → **Add Reference…** → browse to `<game folder>\Cities_Data\Managed\` and pick the file.
- **Build errors mentioning `AlgernonCommons`** — the submodule was not downloaded. Open Git Bash in the `IOperateItRevamped` folder and run `git submodule update --init --recursive`, then build again.
- **Build error mentioning `UnifiedUILib`** — see step 3.
- **Build error about .NET Framework 3.5** — open the **Visual Studio Installer**, click **Modify**, and make sure the workload **"Desktop development with .NET"** is ticked.
- **The mod does not appear in the game** — check that the folder is named exactly `DriveIt`, sits directly in the game folder, and contains `DriveIt.dll`. Also confirm you built in **Release** (not Debug). The game's log files (in the game folder) show why a mod failed to load.