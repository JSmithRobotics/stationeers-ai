use crate::models::{GameContext, QuotaBucket, QuotaGroup, TokenUsage, UsageResponse};
use serde_json::{json, Value};
use std::{future::Future, path::PathBuf, pin::Pin, process::Stdio};
use tokio::process::Command;

pub struct AgentTurnRequest {
    pub session_id: String,
    pub conversation_id: Option<String>,
    pub model: Option<String>,
    pub prompt: String,
    pub context: GameContext,
    pub companion_url: String,
}

pub struct AgentTurnResult {
    pub reply: String,
    pub conversation_id: Option<String>,
    pub usage: Option<TokenUsage>,
}

pub type AgentFuture<'a> =
    Pin<Box<dyn Future<Output = Result<AgentTurnResult, String>> + Send + 'a>>;

pub trait AgentRunner: Send + Sync {
    fn is_configured(&self) -> bool;
    fn default_model(&self) -> Option<String> {
        None
    }
    fn list_models(&self) -> Vec<String> {
        Vec::new()
    }
    fn get_usage(&self) -> UsageResponse {
        UsageResponse::default()
    }
    fn run_turn<'a>(&'a self, req: AgentTurnRequest) -> AgentFuture<'a>;
}

pub struct AgyRunner {
    bin: String,
    default_model: Option<String>,
}

impl AgyRunner {
    pub fn from_env(default_model: Option<String>) -> Self {
        let bin = std::env::var("AGY_BIN").unwrap_or_else(|_| "agy".to_string());
        let env_model = std::env::var("AGY_MODEL")
            .ok()
            .filter(|s| !s.trim().is_empty());
        Self {
            bin,
            default_model: default_model.filter(|s| !s.trim().is_empty()).or(env_model),
        }
    }

    pub fn build_prompt(req: &AgentTurnRequest) -> String {
        let ctx = &req.context;
        let pins = if ctx.pins.is_empty() {
            "none reported".to_string()
        } else {
            ctx.pins
                .iter()
                .map(|p| {
                    if p.fields.is_empty() {
                        format!("{}={} ({})", p.pin, p.name, p.prefab_name)
                    } else {
                        let state = p
                            .fields
                            .iter()
                            .map(|(k, v)| format!("{k}={v}"))
                            .collect::<Vec<_>>()
                            .join(", ");
                        format!("{}={} ({}) [{}]", p.pin, p.name, p.prefab_name, state)
                    }
                })
                .collect::<Vec<_>>()
                .join("; ")
        };
        let housing_state = if ctx.housing_state.is_empty() {
            String::new()
        } else {
            let pairs = ctx
                .housing_state
                .iter()
                .map(|(k, v)| format!("{k}={v}"))
                .collect::<Vec<_>>()
                .join(", ");
            format!("Housing/Device live state: {pairs}\n")
        };
        let source_line = if ctx.source.is_empty() {
            String::new()
        } else {
            format!("Context source: {}\n", ctx.source)
        };
        let net = if ctx.network_devices.is_empty() {
            "none reported".to_string()
        } else {
            ctx.network_devices
                .iter()
                .map(|d| format!("{}x {} ({})", d.count, d.name, d.prefab_name))
                .collect::<Vec<_>>()
                .join(", ")
        };
        let err_line = if ctx.error_line >= 0 {
            format!("Error on line {}: {}", ctx.error_line, ctx.error_message)
        } else {
            "No current chip error.".to_string()
        };
        let chip_name = if ctx.chip_name.is_empty() {
            "IC Housing"
        } else {
            &ctx.chip_name
        };

        if req.conversation_id.is_none() {
            format!(
                "You are an expert Stationeers IC10 programmer integrated inside the game.\n\
                 Hard Stationeers IC10 limits: max 128 lines, max 52 UTF-8 bytes per line, max 4096 total bytes, max 512 ops per tick.\n\
                 Quick cheat sheet: Temperature is Kelvin (`C + 273.15`), Pressure is kPa (`1 MPa = 1000 kPa`), always `yield` in main loops, prefer branchless `select`/`sgt`/`slt` where clean.\n\
                 Style: write clean, human-readable IC10 whenever the 128-line / 52-byte / 4096-byte budgets allow — always prefer `HASH(\"PrefabName\")` and `HASH(\"DeviceName\")` over raw integer hashes (define `define H_FOO HASH(\"...\")` at the top when needed to stay under 52 bytes/line), give pins and registers meaningful `alias` names, use `define` for thresholds/constants, and include brief `#` section comments. Only compact/golf if necessary to fit the limits.\n\
                 Device wiring & batching: when connected `d0`-`d5` pins or live device states are provided (e.g. from a wired Computer or pointing at an IC Housing in-world), use those exact pins and live readings for debugging and `simulate_ic10`. When no pins are reported (e.g. drafting on a Laptop or designing a new setup), proactively suggest a clean `d0`-`d5` screw-pin assignment for unique single devices (clearly documented in top `#` comments and your reply), and use batch instructions (`lb`/`sb` or named `lbn`/`sbn` with `HASH(...)`) for multitudes of identical devices like solar panels, Harvies, grow lights, batteries, vents, coolers, heaters, or displays.\n\
                 Workflow: use `get_game_context` if needed, call `search_library` to inspect the player's existing saved IC10 scripts, call `get_ic10_guide` for tested IC10 patterns, call `lookup_stationpedia` to check exact prefab hashes and readable/writable LogicType/LogicSlotType fields for any device you reference, draft IC10, test it with `simulate_ic10` using realistic mock devices, fix any errors, and finish by calling `propose_script` with a clear, descriptive `title` (e.g. `SolarDualAxisTracker`, `GreenhouseAtmoControl` — never generic names like `Chip 1` or `Script`) and a concise `description`. For multi-chip systems, call `propose_script` once per chip using a shared prefix + role (e.g. `FurnaceMaster`, `FurnaceIntake`, `FurnaceDisplay`) so all chips save cleanly together in the player's Stationeers IC10 Library.\n\n\
                 {source_line}\
                 Chip: {chip_name}\n\
                 {housing_state}\
                 Pins: {pins}\n\
                 Network devices: {net}\n\
                 {err_line}\n\
                 Current code:\n```\n{}\n```\n\n\
                 User request: {}",
                ctx.code, req.prompt
            )
        } else {
            format!(
                "[Updated game context]\n\
                 {source_line}\
                 Chip: {chip_name}\n\
                 {housing_state}\
                 Pins: {pins}\n\
                 Network devices: {net}\n\
                 {err_line}\n\
                 Current code:\n```\n{}\n```\n\n\
                 User message: {}",
                ctx.code, req.prompt
            )
        }
    }

    fn prepare_mcp_workspace(companion_url: &str, session_id: &str) -> Result<PathBuf, String> {
        let exe = std::env::current_exe()
            .map_err(|e| format!("Failed to resolve current executable path: {e}"))?;

        let safe_session: String = session_id
            .chars()
            .map(|c| {
                if c.is_ascii_alphanumeric() || c == '-' || c == '_' {
                    c
                } else {
                    '_'
                }
            })
            .collect();
        let safe_session = if safe_session.is_empty() {
            "default".to_string()
        } else {
            safe_session
        };

        let workspace_dir = std::env::temp_dir()
            .join("stationeers-ai-workspace")
            .join(safe_session);
        let plugin_dir = workspace_dir
            .join(".agents")
            .join("plugins")
            .join("stationeers");
        std::fs::create_dir_all(&plugin_dir)
            .map_err(|e| format!("Failed to create MCP plugin directory: {e}"))?;

        let plugin_manifest = json!({ "name": "stationeers" });
        let manifest_str = serde_json::to_string_pretty(&plugin_manifest)
            .map_err(|e| format!("Failed to serialize plugin.json: {e}"))?;
        std::fs::write(plugin_dir.join("plugin.json"), manifest_str)
            .map_err(|e| format!("Failed to write plugin.json: {e}"))?;

        let mcp_config = json!({
            "mcpServers": {
                "stationeers": {
                    "command": exe.to_string_lossy(),
                    "args": [
                        "mcp",
                        "--companion-url",
                        companion_url,
                        "--session-id",
                        session_id
                    ]
                }
            }
        });
        let mcp_str = serde_json::to_string_pretty(&mcp_config)
            .map_err(|e| format!("Failed to serialize mcp_config.json: {e}"))?;
        std::fs::write(plugin_dir.join("mcp_config.json"), mcp_str)
            .map_err(|e| format!("Failed to write mcp_config.json: {e}"))?;

        Ok(workspace_dir)
    }

    fn parse_models_output(stdout: &str) -> Vec<String> {
        let mut models = Vec::new();
        for line in stdout.lines() {
            let trimmed = line.trim();
            if trimmed.is_empty()
                || trimmed.starts_with("ERROR:")
                || trimmed.starts_with("WARNING:")
                || trimmed.starts_with("Available ")
                || trimmed.starts_with("Fetching ")
            {
                continue;
            }
            let raw_id = trimmed
                .split('\t')
                .next()
                .unwrap_or("")
                .trim()
                .trim_start_matches(['-', '*', ' ']);
            if raw_id.is_empty() || raw_id.contains(char::is_whitespace) {
                continue;
            }
            let id = raw_id.to_string();
            if !models.contains(&id) {
                models.push(id);
            }
        }
        models
    }

    fn parse_usage_output(stdout: &str) -> UsageResponse {
        let trimmed = stdout.trim();
        let val: Value = match serde_json::from_str(trimmed) {
            Ok(v) => v,
            Err(e) => {
                return UsageResponse {
                    groups: Vec::new(),
                    error: Some(format!("Failed to parse usage JSON: {e}")),
                };
            }
        };

        let mut groups = Vec::new();
        if let Some(arr) = val
            .pointer("/command/data/groups")
            .and_then(|v| v.as_array())
        {
            for g in arr {
                let name = g
                    .get("name")
                    .and_then(|v| v.as_str())
                    .unwrap_or("")
                    .to_string();
                let description = g
                    .get("description")
                    .and_then(|v| v.as_str())
                    .unwrap_or("")
                    .to_string();
                let mut buckets = Vec::new();
                if let Some(b_arr) = g.get("buckets").and_then(|v| v.as_array()) {
                    for b in b_arr {
                        buckets.push(QuotaBucket {
                            id: b
                                .get("id")
                                .and_then(|v| v.as_str())
                                .unwrap_or("")
                                .to_string(),
                            name: b
                                .get("name")
                                .and_then(|v| v.as_str())
                                .unwrap_or("")
                                .to_string(),
                            window: b
                                .get("window")
                                .and_then(|v| v.as_str())
                                .unwrap_or("")
                                .to_string(),
                            remaining_fraction: b
                                .get("remaining_fraction")
                                .and_then(|v| v.as_f64())
                                .unwrap_or(0.0),
                            description: b
                                .get("description")
                                .and_then(|v| v.as_str())
                                .unwrap_or("")
                                .to_string(),
                            reset_time: b
                                .get("reset_time")
                                .and_then(|v| v.as_str())
                                .unwrap_or("")
                                .to_string(),
                        });
                    }
                }
                if !name.is_empty() && !buckets.is_empty() {
                    groups.push(QuotaGroup {
                        name,
                        description,
                        buckets,
                    });
                }
            }
        }

        UsageResponse {
            groups,
            error: None,
        }
    }

    fn parse_output(stdout: &str) -> AgentTurnResult {
        let trimmed = stdout.trim();
        if let Ok(val) = serde_json::from_str::<Value>(trimmed) {
            let reply = val
                .get("result")
                .or_else(|| val.get("response"))
                .or_else(|| val.get("text"))
                .and_then(|v| v.as_str())
                .map(ToString::to_string)
                .unwrap_or_else(|| trimmed.to_string());
            let conversation_id = val
                .get("conversation_id")
                .or_else(|| val.get("conversationId"))
                .or_else(|| val.get("session_id"))
                .and_then(|v| v.as_str())
                .map(ToString::to_string);
            let usage = val
                .get("usage")
                .and_then(|v| serde_json::from_value::<TokenUsage>(v.clone()).ok());
            AgentTurnResult {
                reply,
                conversation_id,
                usage,
            }
        } else {
            AgentTurnResult {
                reply: trimmed.to_string(),
                conversation_id: None,
                usage: None,
            }
        }
    }
}

impl AgentRunner for AgyRunner {
    fn is_configured(&self) -> bool {
        std::process::Command::new(&self.bin)
            .arg("--help")
            .stdout(Stdio::null())
            .stderr(Stdio::null())
            .status()
            .is_ok()
    }

    fn default_model(&self) -> Option<String> {
        self.default_model.clone()
    }

    fn list_models(&self) -> Vec<String> {
        let output = match std::process::Command::new(&self.bin)
            .arg("models")
            .stderr(Stdio::null())
            .output()
        {
            Ok(out) if out.status.success() => out,
            _ => return Vec::new(),
        };

        Self::parse_models_output(&String::from_utf8_lossy(&output.stdout))
    }

    fn get_usage(&self) -> UsageResponse {
        let output = match std::process::Command::new(&self.bin)
            .arg("usage")
            .arg("--json")
            .output()
        {
            Ok(out) => out,
            Err(e) => {
                return UsageResponse {
                    groups: Vec::new(),
                    error: Some(format!("Failed to run '{} usage --json': {e}", self.bin)),
                };
            }
        };

        if !output.status.success() {
            let stderr = String::from_utf8_lossy(&output.stderr);
            let stdout = String::from_utf8_lossy(&output.stdout);
            let detail = if !stderr.trim().is_empty() {
                stderr.trim()
            } else {
                stdout.trim()
            };
            return UsageResponse {
                groups: Vec::new(),
                error: Some(format!("agy usage exited with {}: {}", output.status, detail)),
            };
        }

        Self::parse_usage_output(&String::from_utf8_lossy(&output.stdout))
    }

    fn run_turn<'a>(&'a self, req: AgentTurnRequest) -> AgentFuture<'a> {
        let selected_model = req
            .model
            .clone()
            .filter(|s| !s.trim().is_empty())
            .or_else(|| self.default_model.clone());

        Box::pin(async move {
            let workspace_dir = Self::prepare_mcp_workspace(&req.companion_url, &req.session_id)?;
            let prompt = Self::build_prompt(&req);

            let mut cmd = Command::new(&self.bin);
            cmd.current_dir(&workspace_dir)
                .arg("-p")
                .arg(&prompt)
                .arg("--output-format")
                .arg("json")
                .arg("--dangerously-skip-permissions");

            if let Some(model) = &selected_model {
                cmd.arg("--model").arg(model);
            }

            if let Some(conv_id) = &req.conversation_id {
                cmd.arg("--resume").arg(conv_id);
            }

            let output = cmd
                .output()
                .await
                .map_err(|e| format!("Failed to spawn '{}': {e}", self.bin))?;

            if !output.status.success() {
                let stderr = String::from_utf8_lossy(&output.stderr);
                let stdout = String::from_utf8_lossy(&output.stdout);
                let detail = if !stderr.trim().is_empty() {
                    stderr.trim()
                } else {
                    stdout.trim()
                };
                return Err(format!("agy exited with {}: {}", output.status, detail));
            }

            let stdout = String::from_utf8_lossy(&output.stdout);
            Ok(Self::parse_output(&stdout))
        })
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_agy_models_table_output() {
        let sample = "\
Fetching available models...\n\
gemini-4-neon-high\tGemini Neon (High)\n\
claude-sonnet-5-5-medium\tClaude Sonnet 5.5 (Medium)\n\
ERROR: ignore me\n";
        let parsed = AgyRunner::parse_models_output(sample);
        assert_eq!(
            parsed,
            vec![
                "gemini-4-neon-high".to_string(),
                "claude-sonnet-5-5-medium".to_string()
            ]
        );
    }

    #[test]
    fn parses_agy_usage_json_output() {
        let sample = r#"{"status":"SUCCESS","command":{"name":"usage","data":{"groups":[{"name":"Gemini Models","description":"Gemini","buckets":[{"id":"gemini-5h","name":"Five Hour Limit Remaining","window":"5h","remaining_fraction":0.82,"description":"Refreshes in 3h","reset_time":"2026-12-25T20:10:21Z"}]}]}}}"#;
        let parsed = AgyRunner::parse_usage_output(sample);
        assert!(parsed.error.is_none());
        assert_eq!(parsed.groups.len(), 1);
        assert_eq!(parsed.groups[0].name, "Gemini Models");
        assert_eq!(parsed.groups[0].buckets[0].window, "5h");
        assert!((parsed.groups[0].buckets[0].remaining_fraction - 0.82).abs() < 1e-6);
    }

    #[test]
    fn frames_first_turn_with_preamble_and_followup_compactly() {
        let first = AgyRunner::build_prompt(&AgentTurnRequest {
            session_id: "s1".to_string(),
            conversation_id: None,
            model: None,
            prompt: "Write solar tracking".to_string(),
            context: GameContext::default(),
            companion_url: "http://127.0.0.1:8765".to_string(),
        });
        assert!(first.contains("Hard Stationeers IC10 limits"));
        assert!(first.contains("lookup_stationpedia"));

        let followup = AgyRunner::build_prompt(&AgentTurnRequest {
            session_id: "s1".to_string(),
            conversation_id: Some("conv-1".to_string()),
            model: None,
            prompt: "Add night parking".to_string(),
            context: GameContext::default(),
            companion_url: "http://127.0.0.1:8765".to_string(),
        });
        assert!(!followup.contains("Hard Stationeers IC10 limits"));
        assert!(followup.contains("[Updated game context]"));
        assert!(followup.contains("Add night parking"));
    }
}
