use crate::models::GameContext;
use serde_json::{json, Value};
use std::{future::Future, pin::Pin, process::Stdio};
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
                .map(|p| format!("{}={} ({})", p.pin, p.name, p.prefab_name))
                .collect::<Vec<_>>()
                .join(", ")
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
                 Hard Stationeers IC10 limits: max 128 lines, max 52 UTF-8 bytes per line, max 512 ops per tick.\n\
                 Quick cheat sheet: Temperature is Kelvin (`C + 273.15`), Pressure is kPa (`1 MPa = 1000 kPa`), always `yield` in main loops, use `HASH(\"PrefabName\")` for `lb`/`sb`/`lbn`/`sbn`, prefer branchless `select`/`sgt`/`slt`.\n\
                 Workflow: use `get_game_context` if needed, call `get_ic10_guide` for tested IC10 patterns, call `lookup_stationpedia` to check exact prefab hashes and readable/writable LogicType/LogicSlotType fields for any device you reference, draft IC10, test it with `simulate_ic10` using realistic mock devices, fix any errors, and finish by calling `propose_script` with the final script.\n\n\
                 Chip: {chip_name}\n\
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
                 Chip: {chip_name}\n\
                 Pins: {pins}\n\
                 Network devices: {net}\n\
                 {err_line}\n\
                 Current code:\n```\n{}\n```\n\n\
                 User message: {}",
                ctx.code, req.prompt
            )
        }
    }

    fn build_mcp_settings(companion_url: &str, session_id: &str) -> Result<String, String> {
        let exe = std::env::current_exe()
            .map_err(|e| format!("Failed to resolve current executable path: {e}"))?;
        let settings = json!({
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
        serde_json::to_string(&settings)
            .map_err(|e| format!("Failed to serialize MCP settings: {e}"))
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
            AgentTurnResult {
                reply,
                conversation_id,
            }
        } else {
            AgentTurnResult {
                reply: trimmed.to_string(),
                conversation_id: None,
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

        String::from_utf8_lossy(&output.stdout)
            .lines()
            .map(|l| l.trim())
            .filter(|l| {
                !l.is_empty()
                    && !l.starts_with("ERROR:")
                    && !l.starts_with("WARNING:")
                    && !l.starts_with("Available ")
            })
            .map(|l| l.trim_start_matches(['-', '*', ' ']).to_string())
            .collect()
    }

    fn run_turn<'a>(&'a self, req: AgentTurnRequest) -> AgentFuture<'a> {
        let selected_model = req
            .model
            .clone()
            .filter(|s| !s.trim().is_empty())
            .or_else(|| self.default_model.clone());

        Box::pin(async move {
            let settings = Self::build_mcp_settings(&req.companion_url, &req.session_id)?;
            let prompt = Self::build_prompt(&req);

            let mut cmd = Command::new(&self.bin);
            cmd.arg("-p")
                .arg(&prompt)
                .arg("--output-format")
                .arg("json")
                .arg("--dangerously-skip-permissions")
                .arg("--settings")
                .arg(&settings);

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
                return Err(format!(
                    "agy exited with {}: {}",
                    output.status,
                    stderr.trim()
                ));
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
