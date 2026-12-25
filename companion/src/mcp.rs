use crate::{
    guide::get_guide,
    library::DEFAULT_LIBRARY_LIMIT,
    models::{ProposeScriptRequest, ProposeScriptResponse},
    pedia::{DEFAULT_LIST_LIMIT, DEFAULT_SEARCH_LIMIT},
    sim::{run_simulation, validate_limits, SimulationRequest},
};
use serde_json::{json, Value};
use std::io::{self, BufRead, Write};

pub struct McpConfig {
    pub companion_url: String,
    pub session_id: String,
}

fn tool_definitions() -> Value {
    json!({
        "tools": [
            {
                "name": "get_game_context",
                "description": "Fetch the active Stationeers IC10 script, chip name, error line/message, connected pins (d0-d5), and network devices.",
                "inputSchema": {
                    "type": "object",
                    "properties": {},
                    "additionalProperties": false
                }
            },
            {
                "name": "simulate_ic10",
                "description": "Validate Stationeers IC10 limits (128 lines, 52 bytes/line) and simulate the script in ic10emu with mock devices and registers.",
                "inputSchema": {
                    "type": "object",
                    "properties": {
                        "code": { "type": "string", "description": "IC10 source code to simulate." },
                        "max_ticks": { "type": "integer", "default": 10, "minimum": 1 },
                        "max_ops_per_tick": { "type": "integer", "default": 512, "minimum": 1 },
                        "devices": {
                            "type": "object",
                            "description": "Map of pin (db, d0..d5) to { name, prefab_hash, fields: { LogicType: number } }."
                        },
                        "registers": {
                            "type": "object",
                            "description": "Optional initial register values (r0..r15)."
                        }
                    },
                    "required": ["code"]
                }
            },
            {
                "name": "lookup_stationpedia",
                "description": "Search the Stationpedia prefab database by name, description, or numeric prefab hash to get exact LogicType fields, LogicSlotType fields, modes, and slots.",
                "inputSchema": {
                    "type": "object",
                    "properties": {
                        "query": { "type": "string", "description": "Entity name, prefab name, description keyword, or numeric prefab hash." },
                        "limit": { "type": "integer", "default": 10, "minimum": 1, "maximum": 25 }
                    },
                    "required": ["query"]
                }
            },
            {
                "name": "get_ic10_guide",
                "description": "Fetch concise Stationeers IC10 reference docs and tested idiom examples (topics: list, basics, batch, hysteresis, solar, stack, furnace, multichip, all).",
                "inputSchema": {
                    "type": "object",
                    "properties": {
                        "topic": { "type": "string", "default": "list", "description": "Topic name to retrieve." }
                    }
                }
            },
            {
                "name": "list_stationpedia_prefabs",
                "description": "List available Stationpedia prefabs (compact: prefab_name, prefab_hash, name) with pagination and optional filter.",
                "inputSchema": {
                    "type": "object",
                    "properties": {
                        "offset": { "type": "integer", "default": 0, "minimum": 0 },
                        "limit": { "type": "integer", "default": 50, "minimum": 1, "maximum": 100 },
                        "prefix": { "type": "string", "description": "Optional case-insensitive filter on prefab_name or display name." }
                    }
                }
            },
            {
                "name": "search_library",
                "description": "Search and read IC10 scripts already saved in the player's Stationeers IC10 Library (by title, description, author, or code snippet). Pass an empty query to list all saved scripts.",
                "inputSchema": {
                    "type": "object",
                    "properties": {
                        "query": { "type": "string", "default": "", "description": "Case-insensitive search term (empty lists all saved scripts)." },
                        "limit": { "type": "integer", "default": 15, "minimum": 1, "maximum": 50 },
                        "include_code": { "type": "boolean", "default": true, "description": "Whether to include full IC10 source code in results." }
                    }
                }
            },
            {
                "name": "propose_script",
                "description": "Validate and submit a final IC10 script to the in-game UI for preview, Apply to Editor, and Save to Stationeers Library. Always give each script a clear, descriptive title (e.g. 'SolarDualAxisTracker', 'FurnaceAlloyMaster') and short description — never generic names like 'Chip 1' or 'Script'. For multi-chip systems, call this once per chip with distinct, related titles (e.g. 'FurnaceMaster', 'FurnaceIntake', 'FurnaceDisplay').",
                "inputSchema": {
                    "type": "object",
                    "properties": {
                        "title": { "type": "string", "description": "Descriptive, filesystem-safe script name for the Stationeers IC10 Library (e.g. 'SolarDualAxisTracker', 'AirlockMaster')." },
                        "description": { "type": "string", "description": "Short 1-line description of what this chip controls and its pin/device setup." },
                        "code": { "type": "string", "description": "Final IC10 source code." },
                        "summary": { "type": "string", "description": "Short summary of what the script does." }
                    },
                    "required": ["title", "code"]
                }
            }
        ]
    })
}

fn ok_response(id: Value, result: Value) -> Value {
    json!({
        "jsonrpc": "2.0",
        "id": id,
        "result": result
    })
}

fn err_response(id: Value, code: i64, message: impl Into<String>) -> Value {
    json!({
        "jsonrpc": "2.0",
        "id": id,
        "error": {
            "code": code,
            "message": message.into()
        }
    })
}

fn tool_text(text: String, is_error: bool) -> Value {
    json!({
        "content": [{ "type": "text", "text": text }],
        "isError": is_error
    })
}

async fn handle_tool_call(
    client: &reqwest::Client,
    cfg: &McpConfig,
    name: &str,
    args: Value,
) -> Value {
    let base = cfg.companion_url.trim_end_matches('/');
    match name {
        "get_game_context" => {
            let url = format!("{base}/api/internal/context/{}", cfg.session_id);
            match client.get(&url).send().await {
                Ok(resp) if resp.status().is_success() => match resp.text().await {
                    Ok(body) => tool_text(body, false),
                    Err(e) => tool_text(format!("Failed to read context response: {e}"), true),
                },
                Ok(resp) => tool_text(
                    format!("Context request failed: HTTP {}", resp.status()),
                    true,
                ),
                Err(e) => tool_text(format!("Failed to reach companion server: {e}"), true),
            }
        }
        "simulate_ic10" => {
            let req: SimulationRequest = match serde_json::from_value(args) {
                Ok(r) => r,
                Err(e) => return tool_text(format!("Invalid simulate_ic10 arguments: {e}"), true),
            };
            let result = match tokio::task::spawn_blocking(move || run_simulation(&req)).await {
                Ok(r) => r,
                Err(e) => return tool_text(format!("Simulation task panicked: {e}"), true),
            };
            let sim_url = format!("{base}/api/internal/simulation/{}", cfg.session_id);
            let _ = client.post(&sim_url).json(&result).send().await;
            let text = serde_json::to_string_pretty(&result)
                .unwrap_or_else(|e| format!("Failed to serialize result: {e}"));
            tool_text(text, !result.ok)
        }
        "lookup_stationpedia" => {
            let query = args
                .get("query")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .to_string();
            let limit = args
                .get("limit")
                .and_then(|v| v.as_u64())
                .map(|v| v as usize)
                .unwrap_or(DEFAULT_SEARCH_LIMIT);
            let url = format!("{base}/api/stationpedia");
            match client
                .get(&url)
                .query(&[("q", query.as_str()), ("limit", &limit.to_string())])
                .send()
                .await
            {
                Ok(resp) if resp.status().is_success() => match resp.text().await {
                    Ok(body) => {
                        if body.trim() == "[]" {
                            tool_text(
                                "[] (No matching entities found. If Stationpedia has not been synced from the game mod yet, click 'Sync Pedia' in Stationeers.)"
                                    .to_string(),
                                false,
                            )
                        } else {
                            tool_text(body, false)
                        }
                    }
                    Err(e) => tool_text(format!("Failed to read Stationpedia response: {e}"), true),
                },
                Ok(resp) => tool_text(
                    format!("Stationpedia request failed: HTTP {}", resp.status()),
                    true,
                ),
                Err(e) => tool_text(format!("Failed to reach companion server: {e}"), true),
            }
        }
        "get_ic10_guide" => {
            let topic = args.get("topic").and_then(|v| v.as_str()).unwrap_or("list");
            tool_text(get_guide(topic), false)
        }
        "list_stationpedia_prefabs" => {
            let offset = args.get("offset").and_then(|v| v.as_u64()).unwrap_or(0) as usize;
            let limit = args
                .get("limit")
                .and_then(|v| v.as_u64())
                .map(|v| v as usize)
                .unwrap_or(DEFAULT_LIST_LIMIT);
            let prefix = args.get("prefix").and_then(|v| v.as_str()).unwrap_or("");
            let url = format!("{base}/api/stationpedia/list");
            match client
                .get(&url)
                .query(&[
                    ("offset", offset.to_string()),
                    ("limit", limit.to_string()),
                    ("prefix", prefix.to_string()),
                ])
                .send()
                .await
            {
                Ok(resp) if resp.status().is_success() => match resp.text().await {
                    Ok(body) => tool_text(body, false),
                    Err(e) => tool_text(
                        format!("Failed to read Stationpedia list response: {e}"),
                        true,
                    ),
                },
                Ok(resp) => tool_text(
                    format!("Stationpedia list request failed: HTTP {}", resp.status()),
                    true,
                ),
                Err(e) => tool_text(format!("Failed to reach companion server: {e}"), true),
            }
        }
        "search_library" => {
            let query = args
                .get("query")
                .and_then(|v| v.as_str())
                .unwrap_or("")
                .to_string();
            let limit = args
                .get("limit")
                .and_then(|v| v.as_u64())
                .map(|v| v as usize)
                .unwrap_or(DEFAULT_LIBRARY_LIMIT);
            let include_code = args
                .get("include_code")
                .and_then(|v| v.as_bool())
                .unwrap_or(true);
            let url = format!("{base}/api/library");
            match client
                .get(&url)
                .query(&[
                    ("q", query.as_str()),
                    ("limit", &limit.to_string()),
                    ("include_code", if include_code { "true" } else { "false" }),
                ])
                .send()
                .await
            {
                Ok(resp) if resp.status().is_success() => match resp.text().await {
                    Ok(body) => tool_text(body, false),
                    Err(e) => tool_text(format!("Failed to read library response: {e}"), true),
                },
                Ok(resp) => tool_text(
                    format!("Library search failed: HTTP {}", resp.status()),
                    true,
                ),
                Err(e) => tool_text(format!("Failed to reach companion server: {e}"), true),
            }
        }
        "propose_script" => {
            let req: ProposeScriptRequest = match serde_json::from_value(args) {
                Ok(r) => r,
                Err(e) => return tool_text(format!("Invalid propose_script arguments: {e}"), true),
            };
            let validation_errors = validate_limits(&req.code);
            if !validation_errors.is_empty() {
                let payload = ProposeScriptResponse {
                    accepted: false,
                    validation_errors,
                };
                return tool_text(
                    serde_json::to_string_pretty(&payload).unwrap_or_default(),
                    true,
                );
            }
            let url = format!("{base}/api/internal/propose/{}", cfg.session_id);
            match client.post(&url).json(&req).send().await {
                Ok(resp) if resp.status().is_success() => match resp.text().await {
                    Ok(body) => tool_text(body, false),
                    Err(e) => tool_text(format!("Failed to read propose response: {e}"), true),
                },
                Ok(resp) => tool_text(
                    format!("Propose request failed: HTTP {}", resp.status()),
                    true,
                ),
                Err(e) => tool_text(format!("Failed to reach companion server: {e}"), true),
            }
        }
        other => tool_text(format!("Unknown tool: {other}"), true),
    }
}

pub async fn handle_message(
    client: &reqwest::Client,
    cfg: &McpConfig,
    msg: Value,
) -> Option<Value> {
    let method = msg.get("method").and_then(|v| v.as_str()).unwrap_or("");
    let id = msg.get("id").cloned();

    // Notifications have no id and expect no response.
    if method.starts_with("notifications/") || id.is_none() {
        return None;
    }
    let id = id.unwrap();

    match method {
        "initialize" => Some(ok_response(
            id,
            json!({
                "protocolVersion": "2024-11-05",
                "capabilities": { "tools": {} },
                "serverInfo": {
                    "name": "stationeers-ai",
                    "version": env!("CARGO_PKG_VERSION")
                }
            }),
        )),
        "tools/list" => Some(ok_response(id, tool_definitions())),
        "tools/call" => {
            let params = msg.get("params").cloned().unwrap_or(Value::Null);
            let name = params.get("name").and_then(|v| v.as_str()).unwrap_or("");
            let args = params
                .get("arguments")
                .cloned()
                .unwrap_or_else(|| json!({}));
            let result = handle_tool_call(client, cfg, name, args).await;
            Some(ok_response(id, result))
        }
        "ping" => Some(ok_response(id, json!({}))),
        other => Some(err_response(
            id,
            -32601,
            format!("Method not found: {other}"),
        )),
    }
}

pub async fn run_stdio(cfg: McpConfig) -> io::Result<()> {
    let client = reqwest::Client::new();
    let stdin = io::stdin();
    let mut stdout = io::stdout();

    for line in stdin.lock().lines() {
        let line = line?;
        let trimmed = line.trim();
        if trimmed.is_empty() {
            continue;
        }
        let msg: Value = match serde_json::from_str(trimmed) {
            Ok(v) => v,
            Err(e) => {
                let err = err_response(Value::Null, -32700, format!("Parse error: {e}"));
                writeln!(stdout, "{}", err)?;
                stdout.flush()?;
                continue;
            }
        };
        if let Some(resp) = handle_message(&client, &cfg, msg).await {
            writeln!(stdout, "{}", resp)?;
            stdout.flush()?;
        }
    }
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn test_cfg() -> McpConfig {
        McpConfig {
            companion_url: "http://127.0.0.1:0".to_string(),
            session_id: "test".to_string(),
        }
    }

    #[tokio::test]
    async fn handles_initialize_and_tools_list() {
        let client = reqwest::Client::new();
        let cfg = test_cfg();

        let init = handle_message(
            &client,
            &cfg,
            json!({ "jsonrpc": "2.0", "id": 1, "method": "initialize", "params": {} }),
        )
        .await
        .expect("initialize response");
        assert_eq!(init["result"]["serverInfo"]["name"], "stationeers-ai");

        let list = handle_message(
            &client,
            &cfg,
            json!({ "jsonrpc": "2.0", "id": 2, "method": "tools/list" }),
        )
        .await
        .expect("tools/list response");
        let tools = list["result"]["tools"].as_array().expect("tools array");
        assert_eq!(tools.len(), 7);
    }

    #[tokio::test]
    async fn executes_get_ic10_guide_tool_call() {
        let client = reqwest::Client::new();
        let cfg = test_cfg();

        let resp = handle_message(
            &client,
            &cfg,
            json!({
                "jsonrpc": "2.0",
                "id": 5,
                "method": "tools/call",
                "params": {
                    "name": "get_ic10_guide",
                    "arguments": { "topic": "hysteresis" }
                }
            }),
        )
        .await
        .expect("tools/call response");
        assert_eq!(resp["result"]["isError"], false);
        let text = resp["result"]["content"][0]["text"].as_str().unwrap();
        assert!(text.contains("select"));
    }

    #[tokio::test]
    async fn lookup_stationpedia_reports_unreachable_server() {
        let client = reqwest::Client::new();
        let cfg = test_cfg();

        let resp = handle_message(
            &client,
            &cfg,
            json!({
                "jsonrpc": "2.0",
                "id": 4,
                "method": "tools/call",
                "params": {
                    "name": "lookup_stationpedia",
                    "arguments": { "query": "CircuitHousing", "limit": 5 }
                }
            }),
        )
        .await
        .expect("tools/call response");
        assert_eq!(resp["result"]["isError"], true);
        let text = resp["result"]["content"][0]["text"].as_str().unwrap();
        assert!(
            text.contains("Failed to reach companion server")
                || text.contains("Stationpedia request failed"),
            "unexpected error text: {text}"
        );
    }

    #[tokio::test]
    async fn executes_simulate_ic10_tool_call() {
        let client = reqwest::Client::new();
        let cfg = test_cfg();

        let resp = handle_message(
            &client,
            &cfg,
            json!({
                "jsonrpc": "2.0",
                "id": 3,
                "method": "tools/call",
                "params": {
                    "name": "simulate_ic10",
                    "arguments": {
                        "code": "move r0 7\nyield\n",
                        "max_ticks": 1
                    }
                }
            }),
        )
        .await
        .expect("tools/call response");
        assert_eq!(resp["result"]["isError"], false);
        let text = resp["result"]["content"][0]["text"].as_str().unwrap();
        let parsed: Value = serde_json::from_str(text).unwrap();
        assert_eq!(parsed["ok"], true);
        assert_eq!(parsed["registers"]["r0"], 7.0);
    }
}
