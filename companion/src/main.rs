use clap::{Parser, Subcommand};
use stationeers_ai::{
    agent::AgyRunner,
    library::default_scripts_dir,
    mcp::{run_stdio, McpConfig},
    pedia::{StationpediaStore, DEFAULT_SEARCH_LIMIT},
    server::{build_router, AppState},
    sim::{run_simulation, SimulationRequest},
};
use std::{
    io::{self, Read},
    path::PathBuf,
    sync::Arc,
};

#[derive(Parser)]
#[command(
    name = "stationeers-ai",
    version,
    about = "Stationeers IC10 AI companion & simulator"
)]
struct Cli {
    #[command(subcommand)]
    command: Commands,
}

#[derive(Subcommand)]
enum Commands {
    /// Start the HTTP companion server for the Stationeers mod.
    Serve {
        #[arg(long, default_value = "127.0.0.1")]
        host: String,
        #[arg(long, default_value_t = 8765)]
        port: u16,
        #[arg(long, default_value = "stationpedia.json")]
        stationpedia_file: PathBuf,
        #[arg(long)]
        scripts_dir: Option<PathBuf>,
        #[arg(long)]
        model: Option<String>,
    },
    /// Read a simulation JSON request from stdin and write the result JSON to stdout.
    Sim,
    /// Search the imported Stationpedia JSON database.
    Pedia {
        query: String,
        #[arg(long, default_value_t = DEFAULT_SEARCH_LIMIT)]
        limit: usize,
        #[arg(long, default_value = "stationpedia.json")]
        stationpedia_file: PathBuf,
    },
    /// Run the JSON-RPC 2.0 MCP stdio server used by agy.
    Mcp {
        #[arg(long, default_value = "http://127.0.0.1:8765")]
        companion_url: String,
        #[arg(long, default_value = "default")]
        session_id: String,
    },
}

#[tokio::main]
async fn main() {
    let cli = Cli::parse();

    match cli.command {
        Commands::Serve {
            host,
            port,
            stationpedia_file,
            scripts_dir,
            model,
        } => {
            tracing_subscriber::fmt()
                .with_env_filter(
                    tracing_subscriber::EnvFilter::try_from_default_env()
                        .unwrap_or_else(|_| "info".into()),
                )
                .init();

            let self_host = if host == "0.0.0.0" {
                "127.0.0.1"
            } else {
                host.as_str()
            };
            let self_url = format!("http://{self_host}:{port}");
            let agent = Arc::new(AgyRunner::from_env(model));
            let pedia = Arc::new(StationpediaStore::load_or_empty(Some(
                stationpedia_file.clone(),
            )));
            let pedia_count = pedia.count();
            let resolved_scripts_dir = scripts_dir.unwrap_or_else(default_scripts_dir);
            let app = build_router(
                AppState::new(agent, pedia, self_url.clone())
                    .with_scripts_dir(resolved_scripts_dir.clone()),
            );

            let addr = format!("{host}:{port}");
            let listener = match tokio::net::TcpListener::bind(&addr).await {
                Ok(l) => l,
                Err(e) => {
                    eprintln!("Failed to bind {addr}: {e}");
                    std::process::exit(1);
                }
            };
            tracing::info!(
                "stationeers-ai listening on {addr} (mcp bridge: {self_url}, stationpedia: {} entities from {}, library: {})",
                pedia_count,
                stationpedia_file.display(),
                resolved_scripts_dir.display()
            );
            if let Err(e) = axum::serve(listener, app).await {
                eprintln!("Server error: {e}");
                std::process::exit(1);
            }
        }
        Commands::Sim => {
            let mut input = String::new();
            if let Err(e) = io::stdin().read_to_string(&mut input) {
                eprintln!("Failed to read stdin: {e}");
                std::process::exit(1);
            }
            let req: SimulationRequest = match serde_json::from_str(&input) {
                Ok(r) => r,
                Err(e) => {
                    eprintln!("Invalid simulation request JSON: {e}");
                    std::process::exit(1);
                }
            };
            let result = run_simulation(&req);
            match serde_json::to_string(&result) {
                Ok(json) => println!("{json}"),
                Err(e) => {
                    eprintln!("Failed to serialize result JSON: {e}");
                    std::process::exit(1);
                }
            }
        }
        Commands::Pedia {
            query,
            limit,
            stationpedia_file,
        } => {
            let store = StationpediaStore::load_or_empty(Some(stationpedia_file));
            let results = store.search(&query, limit);
            match serde_json::to_string_pretty(&results) {
                Ok(json) => println!("{json}"),
                Err(e) => {
                    eprintln!("Failed to serialize Stationpedia results: {e}");
                    std::process::exit(1);
                }
            }
        }
        Commands::Mcp {
            companion_url,
            session_id,
        } => {
            let cfg = McpConfig {
                companion_url,
                session_id,
            };
            if let Err(e) = run_stdio(cfg).await {
                eprintln!("MCP stdio error: {e}");
                std::process::exit(1);
            }
        }
    }
}
