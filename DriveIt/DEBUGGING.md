# DriveIt Debugging Tools

DriveIt ships optional debugging tooling that is compiled in only when the
`DRIVEIT_DEBUG` symbol is defined. It provides a hot-reloadable script loader
for inspecting live game state, game-console capture, and wireframe debug
drawing. Nothing in this tooling exists in a default Release build.

---

## 1. Enabling the probe

The probe (`DriveIt/Code/Utils/StateProbe.cs`) is gated behind the
`DRIVEIT_DEBUG` conditional-compilation symbol:

| Build command | Probe |
|---|---|
| `dotnet build -c Debug` | included (Debug defines the symbol) |
| `dotnet build -c Release -p:EnableDebugHelper=true` | included |
| `dotnet build -c Release` | **compiled out** (zero runtime cost) |

Build, then deploy the DLL to the mod folder as usual:

```
dotnet build -c Release -p:EnableDebugHelper=true
copy DriveIt\bin\Release\net35\DriveIt.dll  <GameDir>\Files\Mods\DriveIt\
```

> **Hot-reload limitation.** The mod assembly (`DriveIt.dll`) is loaded once at
> game start and **cannot** be swapped in a running process — code changes
> require a game restart. The probe **scripts** (section 3) *are* hot-reloadable,
> so all observation/instrumentation logic iterates without restarting.

---

## 2. Folder layout

On level load the probe creates `<GameDir>/DriveItDebug/`:

```
DriveItDebug/
  scripts/                 drop C# dump scripts here (hot-reloaded)
  out/
    _status.txt            the probe's own compile/load/run log
    <ClassName>.txt        OnTick output   (rewritten every second)
    <ClassName>.load.txt   OnLoad output   (once per compile)
  build/                   transient compile output (cleared on each start)
  console_log.txt          captured game console (rotates to .old at 16 MB)
```

The absolute path is logged to `_status.txt` and to the console on startup.

---

## 3. Script loader (dump scripts)

A dump script is a C# class deriving from `DumpScriptBase`:

```csharp
using DriveIt.Utils;
using UnityEngine;

public class MyProbe : DumpScriptBase
{
    public override void OnTick(DumpContext ctx)
    {
        ctx.WriteLine("frame: " + Time.frameCount);
    }
}
```

- Put the file in `DriveItDebug/scripts/`. Within ~1 s of a change the probe
  recompiles the whole folder and hot-swaps the script — no restart.
- The **class name** determines the output file: `MyProbe` -> `out/MyProbe.txt`.
- Override the hooks you need (the base class no-ops both):
  - `OnLoad(ctx)` — once per (re)compile; writes `<ClassName>.load.txt`.
  - `OnTick(ctx)` — every second; writes `<ClassName>.txt`.
- Scripts are compiled against **every game assembly plus DriveIt itself**, so
  `NetManager`, `PrefabCollection<NetInfo>`, `TerrainManager`,
  `Singleton<VehicleManager>`, and DriveIt types are all available.

### DumpContext API

| Member | Description |
|---|---|
| `WriteLine(string)` / `Write(string)` | append to this script's output buffer |
| `ScriptName` | the script class name |
| `BasePath` | `DriveItDebug/` root |
| `OutputPath` | file the buffer is persisted to |

The buffer is flushed to disk after each `OnLoad`/`OnTick` call. To write extra
files, use `System.IO` with a path under `BasePath` — do not reuse `OutputPath`.

### Common game APIs for scripts

```csharp
PrefabCollection<NetInfo>.PrefabCount() / .GetPrefab(uint i)  // every network prefab
NetManager.instance.m_segments / m_nodes                      // nets placed in the city
TerrainManager.instance.SampleFinalHeight(x, z)               // terrain height
Singleton<VehicleManager>.instance.m_vehicles                 // vehicles
```

### Example scripts (live in `scripts/`)

- `ExampleProbe.cs` — auto-seeded on first run; dumps frame/time/camera each second.
- `RoadPrefabDump.cs` — one-shot dump of every `NetInfo` prefab: total count,
  per-service breakdown, the Road-service name list, and a full
  `name | service | layer` list.

---

## 4. Console log capture

The probe mirrors the Unity console to `DriveItDebug/console_log.txt`:

- Captures every `Debug.Log` / `Warning` / `Error` / `Exception` / `Assert`
  with timestamp, type and stack trace. This includes all DriveIt `Logging.*`
  output (`Message`, `Error`, `KeyMessage`, `LogException`), which routes
  through `Debug.Log`.
- Thread-safe: enqueued on the originating thread, drained to disk every 0.5 s.
- Opened for shared read/write, so it can be tailed live while the game runs.
- Rotates to `console_log.txt.old` once it reaches 16 MB (one backup kept).

---

## 5. Status log

`out/_status.txt` records the probe's own activity: startup paths, each compile
generation (including failures), script load results, and runtime exceptions
thrown by scripts. **Check it first when a script produces no output** — it
distinguishes a compile failure from a script that simply wrote nothing.

---

## 6. Wireframe debug drawing (`DebugHelper`)

Separate from the probe, `DriveIt.Utils.DebugHelper` draws wireframe markers,
boxes and meshes in the 3D view. It is gated by the **Detailed Logging**
setting (`Logging.DetailLogging`), not the build flag — enable it in the
DriveIt settings panel:

```csharp
DebugHelper.DrawDebugMarker(size, position, color);            // + rotation overload
DebugHelper.DrawDebugBox(size, center, rotation, color);
DebugHelper.DrawDebugMesh(worldSpaceMesh, color);              // identity transform
```

These are what the road/node collider debug wireframes use
(`RoadColliders.DrawDebugColliders` / `DrawDebugNodeColliders`).

---

## 7. Iteration loop

**Script changes (no restart):**
1. Edit/add a `.cs` file in `DriveItDebug/scripts/`.
2. Wait ~1–2 s — the probe recompiles and hot-swaps automatically.
3. Read `DriveItDebug/out/<ClassName>.txt` (or `.load.txt`).

**DriveIt code changes (restart required):**
1. Edit the mod source.
2. `dotnet build -c Release -p:EnableDebugHelper=true` (or `-c Debug`).
3. Deploy the DLL to `Files/Mods/DriveIt/` and restart the game.