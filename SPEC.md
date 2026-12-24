# stationeers-ai Specification

## Overview

`stationeers-ai` injects an Antigravity agent into Stationeers to help write, debug, and iterate on IC10 scripts using an in-process simulator backed by `Ryex/ic10emu`.

Components:
1. **`companion/` (`stationeers-ai`)** — Single Rust binary embedding `ic10emu` in-process, serving the HTTP API (`axum`), exposing an MCP stdio server (`stationeers-ai mcp`) for `agy`, and driving `agy` CLI headlessly.
2. **`mod/` (`StationeersAiMod`)** — Thin C# BepInEx 5 + Harmony plugin for Stationeers providing an in-game IMGUI panel docked next to the IC10 editor.

---

## Stationeers IC10 Limits

- **Max lines**: `128`
- **Max bytes per line**: `52` (UTF-8 byte length excluding `\r`/`\n`)
- **Max operations per tick**: `512` (before yield or tick boundary)
- **Registers**: `r0`–`r15` (plus `sp` / `ra` handled by the VM)
- **Stack size**: `512` floats
- **Pins**: `db` (chip housing), `d0`–`d5`

---

## Rust Binary Subcommands (`stationeers-ai`)

- `stationeers-ai serve [--host 127.0.0.1] [--port 8765] [--stationpedia-file stationpedia.json] [--model <name>]` — Starts the HTTP companion server.
- `stationeers-ai sim` — Reads a simulation JSON request from `stdin`, runs `ic10emu`, writes simulation JSON to `stdout`.
- `stationeers-ai pedia <query> [--limit 10] [--stationpedia-file stationpedia.json]` — Searches the live-imported `stationpedia.json` database (name, description, or numeric hash) and prints pretty JSON.
- `stationeers-ai mcp --companion-url http://127.0.0.1:8765 --session-id default` — Runs the JSON-RPC 2.0 MCP stdio server used by `agy` during `/api/chat` turns.

---

## Simulator JSON Contract (`sim` & `POST /api/simulate`)

### Input

```json
{
  "code": "alias sensor d0\nstart:\nl r0 sensor Temperature\nyield\nj start",
  "max_ticks": 10,
  "max_ops_per_tick": 512,
  "devices": {
    "d0": {
      "name": "Gas Sensor",
      "prefab_hash": 0,
      "fields": { "Temperature": 300.0 },
      "slots": {}
    }
  },
  "registers": {}
}
```

### Output

```json
{
  "ok": true,
  "validation_errors": [],
  "runtime_error": null,
  "ticks_executed": 10,
  "ops_executed": 30,
  "line": 3,
  "registers": { "r0": 300.0 },
  "stack": [],
  "devices": {
    "d0": { "fields": { "Temperature": 300.0 } }
  },
  "writes": [
    { "tick": 0, "device": "d0", "field": "On", "value": 1.0 }
  ]
}
```

---

## Companion HTTP API

Default bind address: `127.0.0.1:8765` (configurable via `--host` / `--port` for LAN play).

### `GET /api/health`

```json
{
  "status": "ok",
  "simulator": "ready",
  "antigravity": "ready",
  "stationpedia_count": 412
}
```

- `simulator`: `"ready"`
- `antigravity`: `"ready"` (if `agy` is available on `PATH` or `AGY_BIN`) or `"unconfigured"`
- `stationpedia_count`: Number of entities loaded from the live-imported Stationpedia JSON.

### `POST /api/stationpedia/import`

Replaces the in-memory Stationpedia store and persists it to `--stationpedia-file` (`stationpedia.json`). Called automatically by the Stationeers mod on first connect when `stationpedia_count == 0`, or via the **Sync Pedia** button.

Request:
```json
{
  "game_version": "0.2.5500",
  "entities": [
    {
      "prefab_name": "StructureGasSensor",
      "prefab_hash": -1252983604,
      "name": "Gas Sensor",
      "description": "Measures atmosphere properties.",
      "logic_types": { "Temperature": "Read", "Pressure": "Read" },
      "slot_logic_types": {},
      "slots": []
    }
  ]
}
```

### `GET /api/stationpedia?q=<query>&limit=10`

Searches the live-imported `stationpedia.json` store by exact numeric hash, exact prefab/display name, or case-insensitive substring match against prefab name, display name, or description.

### `GET /api/stationpedia/list?offset=0&limit=50&prefix=`

Returns a compact paginated listing (`{ total, offset, limit, items: [{ prefab_name, prefab_hash, name }] }`) sorted by `prefab_name`, optionally filtered by case-insensitive substring match on `prefab_name` or `name`.

### `POST /api/simulate`

Accepts the simulator input JSON schema and returns the simulator output JSON schema.

### `GET /api/models`

Returns `{ "default_model": "..." | null, "models": ["..."] }` by querying `agy models`.

### `POST /api/chat`

Request:
```json
{
  "session_id": "default",
  "prompt": "Write a solar tracking script for two daylight sensors.",
  "model": null,
  "context": {
    "code": "",
    "chip_name": "IC Housing",
    "error_line": -1,
    "error_message": "",
    "pins": [
      { "pin": "d0", "name": "Daylight Sensor", "prefab_name": "StructureDaylightSensor", "prefab_hash": 1076425094 }
    ],
    "network_devices": [
      { "name": "Solar Panel", "prefab_name": "StructureSolarPanelDual", "prefab_hash": -1545574413, "count": 4 }
    ]
  }
}
```

Response:
```json
{
  "session_id": "default",
  "reply": "Here is a solar tracking script tested against mock sensors...",
  "proposed_code": "...",
  "simulation": { "...": "last ic10emu result or null" },
  "tool_calls": [
    { "name": "simulate_ic10", "summary": "ok=true ticks=5 ops=42" }
  ]
}
```

### `POST /api/session/reset`

Request:
```json
{ "session_id": "default" }
```

Response:
```json
{ "session_id": "default", "reset": true }
```

### Internal MCP Bridge Endpoints

Used by `stationeers-ai mcp` while `agy` executes a `/api/chat` turn:
- `GET /api/internal/context/{session_id}` — Returns the latest `GameContext` for the session.
- `POST /api/internal/simulation/{session_id}` — Records the latest `SimulationResult` and tool call summary.
- `POST /api/internal/propose/{session_id}` — Records the proposed IC10 script (`{ code, summary }`) and tool call summary.

---

## MCP Tools (Exposed by `stationeers-ai mcp`)

1. `get_game_context` — Fetches the active script, chip name, error line/message, pins (`d0`–`d5`), and network devices from the companion server.
2. `get_ic10_guide` — Returns concise IC10 reference docs and tested idiom examples (`basics`, `batch`, `hysteresis`, `solar`, `stack`, `furnace`, `all`).
3. `lookup_stationpedia` — Searches the embedded Stationpedia prefab database for exact prefab hashes, readable/writable `LogicType` fields, `LogicSlotType` fields, modes, and slots.
4. `list_stationpedia_prefabs` — Lists compact prefab summaries (`prefab_name`, `prefab_hash`, `name`) with pagination and optional filter.
5. `simulate_ic10` — Runs `ic10emu` in-process (validating limits and executing up to `max_ticks` / `max_ops_per_tick` with optional mock `devices` and `registers`) and posts a summary back to the companion server.
6. `propose_script` — Validates IC10 limits and records the final candidate script on the companion server so the in-game UI can preview and apply it.

---

## C# Mod Design (`mod/`)

- Target framework: `net48` (Stationeers BepInEx 5 + Harmony).
- Plugin config (`BepInEx/config/...`):
  - `CompanionUrl` (default `http://127.0.0.1:8765`)
  - `AutoStartCompanion` (default `true`)
  - `CompanionPath` (default empty — looks next to `StationeersAiMod.dll`)
  - `Model` (default empty — uses companion/`agy` default)
  - `ToggleKey` (default `F8`)
- `GameContextBridge`:
  - Harmony patches hooking `InputSourceCode` open/close events directly.
  - Defensive reflection over `InputSourceCode` and `ProgrammableChip` to read the active editor text, chip name, error line, and connected `d0`–`d5` devices.
  - Maintains a local undo stack before applying proposed code.
  - Logs missing reflection targets clearly to `BepInEx/LogOutput.log`.
- `CompanionClient`:
  - Non-blocking coroutine HTTP client using `UnityWebRequest`.
- `AiPanelUi`:
  - IMGUI window docked alongside the IC10 editor (or toggled via `ToggleKey`).
  - Shows connection status dot, scrollable chat log, prompt input, Send / Reset buttons, proposed code preview with line count (`N/128`), and Apply / Undo buttons.
