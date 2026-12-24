use serde::{Deserialize, Serialize};
use std::{collections::BTreeMap, fs, path::PathBuf, sync::RwLock};

pub const DEFAULT_SEARCH_LIMIT: usize = 10;
pub const MAX_SEARCH_LIMIT: usize = 25;
pub const DEFAULT_LIST_LIMIT: usize = 50;
pub const MAX_LIST_LIMIT: usize = 100;

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct EntityListItem {
    pub prefab_name: String,
    pub prefab_hash: i32,
    pub name: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct EntityListPage {
    pub total: usize,
    pub offset: usize,
    pub limit: usize,
    pub items: Vec<EntityListItem>,
}

#[derive(Debug, Clone, Default, Serialize, Deserialize)]
pub struct StationpediaDump {
    #[serde(default)]
    pub game_version: String,
    #[serde(default)]
    pub entities: Vec<EntitySummary>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct EntitySummary {
    pub prefab_name: String,
    pub prefab_hash: i32,
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub description: String,
    #[serde(default)]
    pub logic_types: BTreeMap<String, String>,
    #[serde(default)]
    pub slot_logic_types: BTreeMap<u32, BTreeMap<String, String>>,
    #[serde(default, skip_serializing_if = "Option::is_none")]
    pub modes: Option<BTreeMap<u32, String>>,
    #[serde(default)]
    pub slots: Vec<String>,
}

pub struct StationpediaStore {
    dump: RwLock<StationpediaDump>,
    path: Option<PathBuf>,
}

impl StationpediaStore {
    pub fn load_or_empty(path: Option<PathBuf>) -> Self {
        let dump = path
            .as_ref()
            .and_then(|p| fs::read_to_string(p).ok())
            .and_then(|s| serde_json::from_str::<StationpediaDump>(&s).ok())
            .unwrap_or_default();

        Self {
            dump: RwLock::new(dump),
            path,
        }
    }

    pub fn import(&self, dump: StationpediaDump) -> Result<usize, String> {
        let count = dump.entities.len();
        if let Some(path) = &self.path {
            if let Some(parent) = path.parent() {
                if !parent.as_os_str().is_empty() {
                    fs::create_dir_all(parent).map_err(|e| {
                        format!("Failed to create directory for Stationpedia file: {e}")
                    })?;
                }
            }
            let json = serde_json::to_string_pretty(&dump)
                .map_err(|e| format!("Failed to serialize Stationpedia dump: {e}"))?;
            fs::write(path, json)
                .map_err(|e| format!("Failed to write {}: {e}", path.display()))?;
        }

        let mut guard = self.dump.write().expect("stationpedia lock poisoned");
        *guard = dump;
        Ok(count)
    }

    pub fn count(&self) -> usize {
        self.dump
            .read()
            .expect("stationpedia lock poisoned")
            .entities
            .len()
    }

    pub fn game_version(&self) -> String {
        self.dump
            .read()
            .expect("stationpedia lock poisoned")
            .game_version
            .clone()
    }

    pub fn search(&self, query: &str, limit: usize) -> Vec<EntitySummary> {
        let cap = limit.clamp(1, MAX_SEARCH_LIMIT);
        let q = query.trim();
        if q.is_empty() {
            return Vec::new();
        }

        let guard = self.dump.read().expect("stationpedia lock poisoned");
        if let Ok(hash) = q.parse::<i32>() {
            if let Some(entity) = guard.entities.iter().find(|e| e.prefab_hash == hash) {
                return vec![entity.clone()];
            }
        }

        let q_lower = q.to_lowercase();
        let mut exact = Vec::new();
        let mut matches = Vec::new();

        for entity in &guard.entities {
            let prefab_lower = entity.prefab_name.to_lowercase();
            let name_lower = entity.name.to_lowercase();
            let desc_lower = entity.description.to_lowercase();

            if prefab_lower == q_lower || name_lower == q_lower {
                exact.push(entity);
            } else if prefab_lower.contains(&q_lower)
                || name_lower.contains(&q_lower)
                || desc_lower.contains(&q_lower)
            {
                matches.push(entity);
            }
        }

        exact
            .into_iter()
            .chain(matches)
            .take(cap)
            .cloned()
            .collect()
    }

    pub fn list(&self, offset: usize, limit: usize, prefix: Option<&str>) -> EntityListPage {
        let cap = limit.clamp(1, MAX_LIST_LIMIT);
        let filter = prefix
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(str::to_lowercase);

        let guard = self.dump.read().expect("stationpedia lock poisoned");
        let mut items: Vec<EntityListItem> = guard
            .entities
            .iter()
            .filter(|e| match &filter {
                Some(f) => {
                    e.prefab_name.to_lowercase().contains(f) || e.name.to_lowercase().contains(f)
                }
                None => true,
            })
            .map(|e| EntityListItem {
                prefab_name: e.prefab_name.clone(),
                prefab_hash: e.prefab_hash,
                name: e.name.clone(),
            })
            .collect();

        items.sort_by(|a, b| a.prefab_name.cmp(&b.prefab_name));
        let total = items.len();
        let page_items = items.into_iter().skip(offset).take(cap).collect();

        EntityListPage {
            total,
            offset,
            limit: cap,
            items: page_items,
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn sample_dump() -> StationpediaDump {
        let mut logic_types = BTreeMap::new();
        logic_types.insert("Temperature".to_string(), "Read".to_string());
        StationpediaDump {
            game_version: "0.2.5500".to_string(),
            entities: vec![EntitySummary {
                prefab_name: "StructureGasSensor".to_string(),
                prefab_hash: -1252983604,
                name: "Gas Sensor".to_string(),
                description: "Measures atmosphere properties.".to_string(),
                logic_types,
                slot_logic_types: BTreeMap::new(),
                modes: None,
                slots: Vec::new(),
            }],
        }
    }

    #[test]
    fn imports_searches_and_persists_dump() {
        let temp_path = std::env::temp_dir().join(format!(
            "stationeers-ai-pedia-test-{}.json",
            std::process::id()
        ));
        let _ = fs::remove_file(&temp_path);

        let store = StationpediaStore::load_or_empty(Some(temp_path.clone()));
        assert_eq!(store.count(), 0);

        let imported = store.import(sample_dump()).expect("import succeeds");
        assert_eq!(imported, 1);
        assert_eq!(store.game_version(), "0.2.5500");

        let by_name = store.search("GasSensor", 5);
        assert_eq!(by_name.len(), 1);
        assert_eq!(by_name[0].prefab_name, "StructureGasSensor");

        let by_hash = store.search("-1252983604", 5);
        assert_eq!(by_hash.len(), 1);

        let reloaded = StationpediaStore::load_or_empty(Some(temp_path.clone()));
        assert_eq!(reloaded.count(), 1);
        let _ = fs::remove_file(&temp_path);
    }

    #[test]
    fn lists_prefabs_with_pagination_and_filter() {
        let store = StationpediaStore::load_or_empty(None);
        store
            .import(StationpediaDump {
                game_version: "test".to_string(),
                entities: vec![
                    EntitySummary {
                        prefab_name: "StructureGasSensor".to_string(),
                        prefab_hash: 1,
                        name: "Gas Sensor".to_string(),
                        description: String::new(),
                        logic_types: BTreeMap::new(),
                        slot_logic_types: BTreeMap::new(),
                        modes: None,
                        slots: Vec::new(),
                    },
                    EntitySummary {
                        prefab_name: "StructureAirConditioner".to_string(),
                        prefab_hash: 2,
                        name: "Air Conditioner".to_string(),
                        description: String::new(),
                        logic_types: BTreeMap::new(),
                        slot_logic_types: BTreeMap::new(),
                        modes: None,
                        slots: Vec::new(),
                    },
                ],
            })
            .expect("import succeeds");

        let p0 = store.list(0, 1, None);
        assert_eq!(p0.total, 2);
        assert_eq!(p0.items.len(), 1);
        assert_eq!(p0.items[0].prefab_name, "StructureAirConditioner");

        let p1 = store.list(1, 1, None);
        assert_eq!(p1.items.len(), 1);
        assert_eq!(p1.items[0].prefab_name, "StructureGasSensor");

        let filtered = store.list(0, 10, Some("Gas"));
        assert_eq!(filtered.total, 1);
        assert_eq!(filtered.items[0].prefab_name, "StructureGasSensor");
    }
}
