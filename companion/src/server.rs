use crate::{
    agent::{AgentRunner, AgentTurnRequest},
    library::{default_scripts_dir, search_library, LibrarySearchResponse, DEFAULT_LIBRARY_LIMIT},
    models::{
        ChatRequest, ChatResponse, GameContext, HealthResponse, ModelsResponse,
        ProposeScriptRequest, ProposeScriptResponse, ProposedScript, ResetSessionRequest,
        ResetSessionResponse, StationpediaImportResponse, ToolCallSummary, UsageResponse,
    },
    pedia::{
        EntityListPage, EntitySummary, StationpediaDump, StationpediaStore, DEFAULT_LIST_LIMIT,
        DEFAULT_SEARCH_LIMIT,
    },
    sim::{run_simulation, validate_limits, SimulationRequest, SimulationResult},
};
use axum::{
    extract::{Path, Query, State},
    http::StatusCode,
    routing::{get, post},
    Json, Router,
};
use serde::Deserialize;
use std::{collections::HashMap, path::PathBuf, sync::Arc};
use tokio::sync::RwLock;

#[derive(Debug, Clone, Default)]
pub struct SessionState {
    pub conversation_id: Option<String>,
    pub context: GameContext,
    pub proposed_code: Option<String>,
    pub proposed_scripts: Vec<ProposedScript>,
    pub last_simulation: Option<SimulationResult>,
    pub tool_calls: Vec<ToolCallSummary>,
}

#[derive(Clone)]
pub struct AppState {
    pub sessions: Arc<RwLock<HashMap<String, SessionState>>>,
    pub agent: Arc<dyn AgentRunner>,
    pub pedia: Arc<StationpediaStore>,
    pub self_url: String,
    pub scripts_dir: PathBuf,
}

impl AppState {
    pub fn new(
        agent: Arc<dyn AgentRunner>,
        pedia: Arc<StationpediaStore>,
        self_url: String,
    ) -> Self {
        Self {
            sessions: Arc::new(RwLock::new(HashMap::new())),
            agent,
            pedia,
            self_url,
            scripts_dir: default_scripts_dir(),
        }
    }

    pub fn with_scripts_dir(mut self, scripts_dir: PathBuf) -> Self {
        self.scripts_dir = scripts_dir;
        self
    }
}

pub fn build_router(state: AppState) -> Router {
    Router::new()
        .route("/api/health", get(health))
        .route("/api/models", get(models))
        .route("/api/usage", get(usage))
        .route("/api/library", get(library_search))
        .route("/api/simulate", post(simulate))
        .route("/api/stationpedia", get(stationpedia))
        .route("/api/stationpedia/list", get(stationpedia_list))
        .route("/api/stationpedia/import", post(import_stationpedia))
        .route("/api/chat", post(chat))
        .route("/api/session/reset", post(reset_session))
        .route(
            "/api/internal/context/{session_id}",
            get(internal_get_context),
        )
        .route(
            "/api/internal/simulation/{session_id}",
            post(internal_record_simulation),
        )
        .route(
            "/api/internal/propose/{session_id}",
            post(internal_propose_script),
        )
        .with_state(state)
}

async fn health(State(state): State<AppState>) -> Json<HealthResponse> {
    let antigravity = if state.agent.is_configured() {
        "ready"
    } else {
        "unconfigured"
    };
    Json(HealthResponse {
        status: "ok".to_string(),
        simulator: "ready".to_string(),
        antigravity: antigravity.to_string(),
        stationpedia_count: state.pedia.count(),
    })
}

#[derive(Debug, Deserialize)]
struct PediaQuery {
    q: String,
    #[serde(default = "default_pedia_limit")]
    limit: usize,
}

fn default_pedia_limit() -> usize {
    DEFAULT_SEARCH_LIMIT
}

async fn stationpedia(
    State(state): State<AppState>,
    Query(query): Query<PediaQuery>,
) -> Json<Vec<EntitySummary>> {
    Json(state.pedia.search(&query.q, query.limit))
}

#[derive(Debug, Deserialize)]
struct PediaListQuery {
    #[serde(default)]
    offset: usize,
    #[serde(default = "default_pedia_list_limit")]
    limit: usize,
    #[serde(default)]
    prefix: Option<String>,
}

fn default_pedia_list_limit() -> usize {
    DEFAULT_LIST_LIMIT
}

async fn stationpedia_list(
    State(state): State<AppState>,
    Query(query): Query<PediaListQuery>,
) -> Json<EntityListPage> {
    Json(
        state
            .pedia
            .list(query.offset, query.limit, query.prefix.as_deref()),
    )
}

async fn import_stationpedia(
    State(state): State<AppState>,
    Json(dump): Json<StationpediaDump>,
) -> Result<Json<StationpediaImportResponse>, (StatusCode, String)> {
    let game_version = dump.game_version.clone();
    let imported = state
        .pedia
        .import(dump)
        .map_err(|e| (StatusCode::INTERNAL_SERVER_ERROR, e))?;
    Ok(Json(StationpediaImportResponse {
        imported,
        game_version,
    }))
}

async fn models(
    State(state): State<AppState>,
) -> Result<Json<ModelsResponse>, (StatusCode, String)> {
    let agent = state.agent.clone();
    let default_model = agent.default_model();
    let models = tokio::task::spawn_blocking(move || agent.list_models())
        .await
        .map_err(|e| (StatusCode::INTERNAL_SERVER_ERROR, e.to_string()))?;
    Ok(Json(ModelsResponse {
        default_model,
        models,
    }))
}

async fn usage(
    State(state): State<AppState>,
) -> Result<Json<UsageResponse>, (StatusCode, String)> {
    let agent = state.agent.clone();
    let resp = tokio::task::spawn_blocking(move || agent.get_usage())
        .await
        .map_err(|e| (StatusCode::INTERNAL_SERVER_ERROR, e.to_string()))?;
    Ok(Json(resp))
}

#[derive(Debug, Deserialize)]
struct LibraryQuery {
    #[serde(default)]
    q: String,
    #[serde(default = "default_library_limit")]
    limit: usize,
    #[serde(default = "default_include_code")]
    include_code: bool,
}

fn default_library_limit() -> usize {
    DEFAULT_LIBRARY_LIMIT
}

fn default_include_code() -> bool {
    true
}

async fn library_search(
    State(state): State<AppState>,
    Query(query): Query<LibraryQuery>,
) -> Result<Json<LibrarySearchResponse>, (StatusCode, String)> {
    let dir = state.scripts_dir.clone();
    let resp = tokio::task::spawn_blocking(move || {
        search_library(&dir, &query.q, query.limit, query.include_code)
    })
    .await
    .map_err(|e| (StatusCode::INTERNAL_SERVER_ERROR, e.to_string()))?;
    Ok(Json(resp))
}

async fn simulate(
    Json(req): Json<SimulationRequest>,
) -> Result<Json<SimulationResult>, (StatusCode, String)> {
    let result = tokio::task::spawn_blocking(move || run_simulation(&req))
        .await
        .map_err(|e| (StatusCode::INTERNAL_SERVER_ERROR, e.to_string()))?;
    Ok(Json(result))
}

async fn chat(
    State(state): State<AppState>,
    Json(req): Json<ChatRequest>,
) -> Result<Json<ChatResponse>, (StatusCode, String)> {
    let session_id = req.session_id.clone();
    let conversation_id = {
        let mut sessions = state.sessions.write().await;
        let session = sessions.entry(session_id.clone()).or_default();
        session.context = req.context.clone();
        session.proposed_code = None;
        session.proposed_scripts.clear();
        session.last_simulation = None;
        session.tool_calls.clear();
        session.conversation_id.clone()
    };

    let turn = state
        .agent
        .run_turn(AgentTurnRequest {
            session_id: session_id.clone(),
            conversation_id,
            model: req.model,
            prompt: req.prompt,
            context: req.context,
            companion_url: state.self_url.clone(),
        })
        .await
        .map_err(|e| (StatusCode::BAD_GATEWAY, e))?;

    let (proposed_code, proposed_scripts, simulation, tool_calls) = {
        let mut sessions = state.sessions.write().await;
        let session = sessions.entry(session_id.clone()).or_default();
        if turn.conversation_id.is_some() {
            session.conversation_id = turn.conversation_id;
        }
        (
            session.proposed_code.clone(),
            session.proposed_scripts.clone(),
            session.last_simulation.clone(),
            session.tool_calls.clone(),
        )
    };

    Ok(Json(ChatResponse {
        session_id,
        reply: turn.reply,
        proposed_code,
        proposed_scripts,
        simulation,
        tool_calls,
        usage: turn.usage,
    }))
}

async fn reset_session(
    State(state): State<AppState>,
    Json(req): Json<ResetSessionRequest>,
) -> Json<ResetSessionResponse> {
    let mut sessions = state.sessions.write().await;
    sessions.remove(&req.session_id);
    Json(ResetSessionResponse {
        session_id: req.session_id,
        reset: true,
    })
}

async fn internal_get_context(
    State(state): State<AppState>,
    Path(session_id): Path<String>,
) -> Json<GameContext> {
    let sessions = state.sessions.read().await;
    let ctx = sessions
        .get(&session_id)
        .map(|s| s.context.clone())
        .unwrap_or_default();
    Json(ctx)
}

async fn internal_record_simulation(
    State(state): State<AppState>,
    Path(session_id): Path<String>,
    Json(sim): Json<SimulationResult>,
) -> StatusCode {
    let summary = format!(
        "ok={} ticks={} ops={}",
        sim.ok, sim.ticks_executed, sim.ops_executed
    );
    let mut sessions = state.sessions.write().await;
    let session = sessions.entry(session_id).or_default();
    session.tool_calls.push(ToolCallSummary {
        name: "simulate_ic10".to_string(),
        summary,
    });
    session.last_simulation = Some(sim);
    StatusCode::OK
}

async fn internal_propose_script(
    State(state): State<AppState>,
    Path(session_id): Path<String>,
    Json(req): Json<ProposeScriptRequest>,
) -> Json<ProposeScriptResponse> {
    let validation_errors = validate_limits(&req.code);
    if !validation_errors.is_empty() {
        return Json(ProposeScriptResponse {
            accepted: false,
            validation_errors,
        });
    }
    let line_count = req.code.lines().count();
    let mut sessions = state.sessions.write().await;
    let session = sessions.entry(session_id).or_default();

    let title = if !req.title.trim().is_empty() {
        req.title.trim().to_string()
    } else if !req.summary.trim().is_empty() {
        let derived: String = req
            .summary
            .split_whitespace()
            .take(4)
            .map(|w| {
                let clean: String = w.chars().filter(|c| c.is_ascii_alphanumeric()).collect();
                let mut chars = clean.chars();
                match chars.next() {
                    Some(first) => first.to_ascii_uppercase().to_string() + chars.as_str(),
                    None => String::new(),
                }
            })
            .collect();
        if derived.is_empty() {
            format!("IC10_Script_{}", session.proposed_scripts.len() + 1)
        } else {
            derived
        }
    } else {
        format!("IC10_Script_{}", session.proposed_scripts.len() + 1)
    };
    let description = if !req.description.trim().is_empty() {
        req.description.trim().to_string()
    } else {
        req.summary.trim().to_string()
    };

    let entry = ProposedScript {
        title: title.clone(),
        description,
        code: req.code.clone(),
    };
    if let Some(existing) = session
        .proposed_scripts
        .iter_mut()
        .find(|s| s.title.eq_ignore_ascii_case(&title))
    {
        *existing = entry;
    } else {
        session.proposed_scripts.push(entry);
    }

    session.proposed_code = Some(req.code);
    session.tool_calls.push(ToolCallSummary {
        name: "propose_script".to_string(),
        summary: if req.summary.is_empty() {
            format!("{title} ({line_count} lines)")
        } else {
            format!("{title}: {}", req.summary)
        },
    });
    Json(ProposeScriptResponse {
        accepted: true,
        validation_errors: Vec::new(),
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::agent::{AgentFuture, AgentTurnResult};
    use axum::body::Body;
    use http_body_util::BodyExt;
    use serde_json::{json, Value};
    use tower::ServiceExt;

    struct FakeAgent {
        state_ref: Arc<RwLock<HashMap<String, SessionState>>>,
    }

    impl AgentRunner for FakeAgent {
        fn is_configured(&self) -> bool {
            true
        }

        fn default_model(&self) -> Option<String> {
            Some("fake-model-a".to_string())
        }

        fn list_models(&self) -> Vec<String> {
            vec!["fake-model-a".to_string(), "fake-model-b".to_string()]
        }

        fn run_turn<'a>(&'a self, req: AgentTurnRequest) -> AgentFuture<'a> {
            let sessions = self.state_ref.clone();
            Box::pin(async move {
                let mut map = sessions.write().await;
                let s = map.entry(req.session_id).or_default();
                s.proposed_code = Some("move r0 99\nyield\n".to_string());
                s.tool_calls.push(ToolCallSummary {
                    name: "propose_script".to_string(),
                    summary: "test script".to_string(),
                });
                Ok(AgentTurnResult {
                    reply: "Proposed a tested script.".to_string(),
                    conversation_id: Some("conv-123".to_string()),
                    usage: None,
                })
            })
        }
    }

    #[tokio::test]
    async fn health_simulate_chat_and_reset_flow() {
        let sessions = Arc::new(RwLock::new(HashMap::new()));
        let agent = Arc::new(FakeAgent {
            state_ref: sessions.clone(),
        });
        let app = build_router(AppState {
            sessions,
            agent,
            pedia: Arc::new(StationpediaStore::load_or_empty(None)),
            self_url: "http://127.0.0.1:8765".to_string(),
            scripts_dir: default_scripts_dir(),
        });

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .uri("/api/health")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);
        let body = resp.into_body().collect().await.unwrap().to_bytes();
        let v: Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(v["status"], "ok");
        assert_eq!(v["simulator"], "ready");
        assert_eq!(v["antigravity"], "ready");

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .method("POST")
                    .uri("/api/simulate")
                    .header("content-type", "application/json")
                    .body(Body::from(
                        json!({ "code": "move r0 12\nyield\n", "max_ticks": 1 }).to_string(),
                    ))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);
        let body = resp.into_body().collect().await.unwrap().to_bytes();
        let v: Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(v["ok"], true);
        assert_eq!(v["registers"]["r0"], 12.0);

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .uri("/api/models")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);
        let body = resp.into_body().collect().await.unwrap().to_bytes();
        let v: Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(v["default_model"], "fake-model-a");
        assert_eq!(v["models"].as_array().unwrap().len(), 2);

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .method("POST")
                    .uri("/api/chat")
                    .header("content-type", "application/json")
                    .body(Body::from(
                        json!({
                            "session_id": "s1",
                            "model": "fake-model-b",
                            "prompt": "Write a script",
                            "context": { "chip_name": "Test Housing" }
                        })
                        .to_string(),
                    ))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);
        let body = resp.into_body().collect().await.unwrap().to_bytes();
        let v: Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(v["proposed_code"], "move r0 99\nyield\n");
        assert_eq!(v["tool_calls"][0]["name"], "propose_script");

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .method("POST")
                    .uri("/api/stationpedia/import")
                    .header("content-type", "application/json")
                    .body(Body::from(
                        json!({
                            "game_version": "0.2.5500",
                            "entities": [{
                                "prefab_name": "StructureCircuitHousing",
                                "prefab_hash": -128473777,
                                "name": "IC Housing",
                                "logic_types": { "Setting": "ReadWrite" }
                            }]
                        })
                        .to_string(),
                    ))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .uri("/api/stationpedia?q=CircuitHousing&limit=5")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);
        let body = resp.into_body().collect().await.unwrap().to_bytes();
        let v: Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(v.as_array().unwrap().len(), 1);

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .uri("/api/stationpedia/list?offset=0&limit=10")
                    .body(Body::empty())
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);
        let body = resp.into_body().collect().await.unwrap().to_bytes();
        let v: Value = serde_json::from_slice(&body).unwrap();
        assert_eq!(v["total"], 1);
        assert_eq!(v["items"][0]["prefab_name"], "StructureCircuitHousing");

        let resp = app
            .clone()
            .oneshot(
                axum::http::Request::builder()
                    .method("POST")
                    .uri("/api/session/reset")
                    .header("content-type", "application/json")
                    .body(Body::from(json!({ "session_id": "s1" }).to_string()))
                    .unwrap(),
            )
            .await
            .unwrap();
        assert_eq!(resp.status(), StatusCode::OK);
    }
}
