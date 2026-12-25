use crate::sim::SimulationResult;
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;

fn default_session_id() -> String {
    "default".to_string()
}

fn default_error_line() -> i32 {
    -1
}

#[derive(Debug, Clone, Serialize)]
pub struct HealthResponse {
    pub status: String,
    pub simulator: String,
    pub antigravity: String,
    pub stationpedia_count: usize,
}

#[derive(Debug, Clone, Serialize)]
pub struct StationpediaImportResponse {
    pub imported: usize,
    pub game_version: String,
}

#[derive(Debug, Clone, Serialize)]
pub struct ModelsResponse {
    pub default_model: Option<String>,
    pub models: Vec<String>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct TokenUsage {
    #[serde(default)]
    pub input_tokens: u64,
    #[serde(default)]
    pub output_tokens: u64,
    #[serde(default)]
    pub thinking_tokens: u64,
    #[serde(default)]
    pub cache_read_tokens: u64,
    #[serde(default)]
    pub total_tokens: u64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct QuotaBucket {
    pub id: String,
    pub name: String,
    pub window: String,
    pub remaining_fraction: f64,
    #[serde(default)]
    pub description: String,
    #[serde(default)]
    pub reset_time: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct QuotaGroup {
    pub name: String,
    #[serde(default)]
    pub description: String,
    pub buckets: Vec<QuotaBucket>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct UsageResponse {
    pub groups: Vec<QuotaGroup>,
    #[serde(default)]
    pub error: Option<String>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ProposedScript {
    pub title: String,
    #[serde(default)]
    pub description: String,
    pub code: String,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct PinInfo {
    pub pin: String,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub prefab_name: String,
    #[serde(default)]
    pub prefab_hash: i32,
    #[serde(default)]
    pub fields: BTreeMap<String, f64>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct NetworkDeviceInfo {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub prefab_name: String,
    #[serde(default)]
    pub prefab_hash: i32,
    #[serde(default)]
    pub count: u32,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct GameContext {
    #[serde(default)]
    pub source: String,
    #[serde(default)]
    pub code: String,
    #[serde(default)]
    pub chip_name: String,
    #[serde(default = "default_error_line")]
    pub error_line: i32,
    #[serde(default)]
    pub error_message: String,
    #[serde(default)]
    pub housing_state: BTreeMap<String, f64>,
    #[serde(default)]
    pub pins: Vec<PinInfo>,
    #[serde(default)]
    pub network_devices: Vec<NetworkDeviceInfo>,
}

impl Default for GameContext {
    fn default() -> Self {
        Self {
            source: String::new(),
            code: String::new(),
            chip_name: String::new(),
            error_line: -1,
            error_message: String::new(),
            housing_state: BTreeMap::new(),
            pins: Vec::new(),
            network_devices: Vec::new(),
        }
    }
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ChatRequest {
    #[serde(default = "default_session_id")]
    pub session_id: String,
    pub prompt: String,
    #[serde(default)]
    pub model: Option<String>,
    #[serde(default)]
    pub context: GameContext,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ToolCallSummary {
    pub name: String,
    pub summary: String,
}

#[derive(Debug, Clone, Serialize)]
pub struct ChatResponse {
    pub session_id: String,
    pub reply: String,
    pub proposed_code: Option<String>,
    #[serde(default)]
    pub proposed_scripts: Vec<ProposedScript>,
    pub simulation: Option<SimulationResult>,
    pub tool_calls: Vec<ToolCallSummary>,
    #[serde(default)]
    pub usage: Option<TokenUsage>,
}

#[derive(Debug, Clone, Deserialize)]
pub struct ResetSessionRequest {
    #[serde(default = "default_session_id")]
    pub session_id: String,
}

#[derive(Debug, Clone, Serialize)]
pub struct ResetSessionResponse {
    pub session_id: String,
    pub reset: bool,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct ProposeScriptRequest {
    pub code: String,
    #[serde(default)]
    pub title: String,
    #[serde(default)]
    pub description: String,
    #[serde(default)]
    pub summary: String,
}

#[derive(Debug, Clone, Serialize)]
pub struct ProposeScriptResponse {
    pub accepted: bool,
    pub validation_errors: Vec<String>,
}
