# stationeers-ai

In-game Stationeers IC10 assistant powered by Antigravity (`agy`) and an in-process `Ryex/ic10emu` simulator.

## Architecture

```
┌───────────────────────────┐   HTTP (127.0.0.1:8765)   ┌──────────────────────────────────┐
│  Stationeers (Windows)    │ ◄───────────────────────► │  stationeers-ai (Rust binary)    │
│  BepInEx 5 + Harmony mod  │                           │  ├─ axum HTTP server (`serve`)   │
│  - Hooks InputSourceCode  │                           │  ├─ ic10emu simulator (`sim`)    │
│  - IMGUI chat panel (F8)  │                           │  ├─ MCP stdio server (`mcp`)     │
│  - Reads/writes IC10 code │                           │  └─ calls `agy` CLI headlessly   │
└───────────────────────────┘                           └──────────────────────────────────┘
```

- **`companion/`** — Single Rust binary (`stationeers-ai`) with four subcommands:
  - `serve` — Starts the HTTP companion server for the game mod.
  - `sim` — Runs a single JSON simulation request from `stdin` to `stdout`.
  - `pedia` — Searches the live-imported `stationpedia.json` database (synced straight from your installed Stationeers client + mods via the in-game mod).
  - `mcp` — JSON-RPC 2.0 MCP stdio server automatically wired into `agy` during `/api/chat`.
- **`mod/`** — C# BepInEx 5 + Harmony plugin scaffold targeting `net48`.
- **`scripts/install-mod.ps1`** — Windows PowerShell helper that locates Stationeers, optionally downloads BepInEx 5 x64, builds `StationeersAiMod.dll`, downloads `stationeers-ai.exe` from GitHub Releases (or copies/builds a local one with `-BuildCompanion`), installs both into `BepInEx\plugins\`, installs Antigravity CLI (`agy`) if missing, and prompts to run `agy login`.
- **`SPEC.md`** — Full HTTP, simulator, and MCP tool contract.

---

## 1. Companion Server (`companion/`)

### Requirements
- Rust toolchain (`cargo`)
- Antigravity CLI (`agy`) installed and logged in (`agy login`), or set `AGY_BIN` if not on `PATH`

### Build & Test

```bash
cd companion
cargo test
cargo build --release
```

### Run

```bash
# Default localhost bind (127.0.0.1:8765)
./target/release/stationeers-ai serve

# Bind for LAN play (game on another PC)
./target/release/stationeers-ai serve --host 0.0.0.0 --port 8765
```

### Quick Simulator & Stationpedia Checks

```bash
echo '{"code":"move r0 10\nadd r1 r0 32\nyield\n","max_ticks":1}' | ./target/release/stationeers-ai sim
./target/release/stationeers-ai pedia CircuitHousing --limit 3
```

---

## 2. Stationeers Mod (`mod/`)

> Note: The C# mod is scaffolded here and must be built on a machine with `.NET SDK` and Stationeers installed so MSBuild can reference `Assembly-CSharp.dll` and BepInEx DLLs.

### Automated Install (PowerShell)

```powershell
.\scripts\install-mod.ps1
# Or specify your path / skip BepInEx, Antigravity, or login / also build the Rust companion:
.\scripts\install-mod.ps1 -StationeersDir "D:\Games\Stationeers" -SkipBepInEx -BuildCompanion
.\scripts\install-mod.ps1 -SkipAntigravity -SkipLogin
```

### Manual Install

#### Install BepInEx 5 (includes Harmony)
1. Download **BepInEx 5.4.x (x64)** from GitHub Releases (or use **StationeersLaunchPad**, which bundles BepInEx).
2. Extract it into your Stationeers install folder (next to `rocketstation.exe`).
3. Launch Stationeers once to generate `BepInEx/plugins/` and `BepInEx/config/`.

### Build & Install `StationeersAiMod.dll`

```powershell
cd mod
copy Directory.Build.props.example Directory.Build.props
# Edit Directory.Build.props so StationeersDir points to your Stationeers install folder
dotnet build -c Release
copy bin\Release\StationeersAiMod.dll "<StationeersDir>\BepInEx\plugins\"
```

### Configuration

After running Stationeers once with the mod installed, edit `BepInEx/config/com.stationeers.ai.cfg`:
- `CompanionUrl` (default `http://127.0.0.1:8765`)
- `AutoStartCompanion` (default `true` — starts `stationeers-ai.exe` automatically on localhost URLs and stops it when quitting Stationeers)
- `CompanionPath` (default empty — looks for `stationeers-ai.exe` next to `StationeersAiMod.dll` in `BepInEx/plugins`)
- `Model` (default empty — uses companion/`agy` default, or cycle models in the panel)
- `ToggleKey` (default `F8`)

### Version Note

`GameContextBridge.cs` hooks `Assets.Scripts.UI.InputSourceCode` with Harmony and reads/writes editor text and chip pins via defensive reflection. If a Stationeers update renames any member, check `BepInEx/LogOutput.log` for the exact warning and update the member name list in `mod/src/GameContextBridge.cs`.

---

## License

Licensed under the [GNU General Public License v3.0 or later](LICENSE).
