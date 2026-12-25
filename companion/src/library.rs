use serde::Serialize;
use std::{
    fs,
    path::{Path, PathBuf},
};

pub const DEFAULT_LIBRARY_LIMIT: usize = 20;

#[derive(Debug, Clone, Serialize)]
pub struct LibraryScript {
    pub title: String,
    pub description: String,
    pub author: String,
    pub line_count: usize,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub code: Option<String>,
}

#[derive(Debug, Clone, Serialize)]
pub struct LibrarySearchResponse {
    pub scripts_dir: String,
    pub total: usize,
    pub items: Vec<LibraryScript>,
}

pub fn default_scripts_dir() -> PathBuf {
    if let Ok(profile) = std::env::var("USERPROFILE") {
        return PathBuf::from(profile)
            .join("Documents")
            .join("My Games")
            .join("Stationeers")
            .join("scripts");
    }
    if let Ok(home) = std::env::var("HOME") {
        return PathBuf::from(home)
            .join("Documents")
            .join("My Games")
            .join("Stationeers")
            .join("scripts");
    }
    PathBuf::from("scripts")
}

pub fn search_library(
    scripts_dir: &Path,
    query: &str,
    limit: usize,
    include_code: bool,
) -> LibrarySearchResponse {
    let limit = limit.clamp(1, 50);
    let q = query.trim().to_ascii_lowercase();
    let mut matches: Vec<(u8, LibraryScript)> = Vec::new();

    if let Ok(entries) = fs::read_dir(scripts_dir) {
        for entry in entries.flatten() {
            let path = entry.path();
            if !path.is_dir() {
                continue;
            }
            let xml_path = path.join("instruction.xml");
            let content = match fs::read_to_string(&xml_path) {
                Ok(c) => c,
                Err(_) => continue,
            };
            let folder_name = path
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or("")
                .to_string();
            let parsed = parse_instruction_xml(&content, &folder_name);

            let rank = if q.is_empty() {
                Some(2)
            } else if parsed.title.to_ascii_lowercase().contains(&q) {
                Some(0)
            } else if parsed.description.to_ascii_lowercase().contains(&q)
                || parsed.author.to_ascii_lowercase().contains(&q)
            {
                Some(1)
            } else if parsed
                .code
                .as_deref()
                .unwrap_or("")
                .to_ascii_lowercase()
                .contains(&q)
            {
                Some(2)
            } else {
                None
            };

            if let Some(r) = rank {
                let mut item = parsed;
                if !include_code {
                    item.code = None;
                }
                matches.push((r, item));
            }
        }
    }

    matches.sort_by(|a, b| {
        a.0.cmp(&b.0)
            .then_with(|| a.1.title.to_ascii_lowercase().cmp(&b.1.title.to_ascii_lowercase()))
    });

    let total = matches.len();
    let items = matches.into_iter().take(limit).map(|(_, s)| s).collect();

    LibrarySearchResponse {
        scripts_dir: scripts_dir.display().to_string(),
        total,
        items,
    }
}

pub fn parse_instruction_xml(xml: &str, fallback_title: &str) -> LibraryScript {
    let title = extract_xml_tag(xml, "Title")
        .map(|s| clean_text(&s))
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| fallback_title.to_string());
    let description = extract_xml_tag(xml, "Description")
        .map(|s| clean_text(&s))
        .unwrap_or_default();
    let author = extract_xml_tag(xml, "Author")
        .map(|s| clean_text(&s))
        .unwrap_or_default();
    let code = extract_xml_tag(xml, "Instructions")
        .map(|s| decode_xml_entities(&s).replace("\r\n", "\n"))
        .unwrap_or_default();
    let line_count = if code.is_empty() {
        0
    } else {
        code.lines().count()
    };

    LibraryScript {
        title,
        description,
        author,
        line_count,
        code: Some(code),
    }
}

fn extract_xml_tag(xml: &str, tag: &str) -> Option<String> {
    let open = format!("<{tag}>");
    let close = format!("</{tag}>");
    let start = xml.find(&open)? + open.len();
    let end = xml[start..].find(&close)? + start;
    Some(xml[start..end].to_string())
}

fn clean_text(raw: &str) -> String {
    decode_xml_entities(raw)
        .replace('\u{200B}', "")
        .trim()
        .to_string()
}

fn decode_xml_entities(input: &str) -> String {
    input
        .replace("&lt;", "<")
        .replace("&gt;", ">")
        .replace("&quot;", "\"")
        .replace("&apos;", "'")
        .replace("&amp;", "&")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_stationeers_instruction_xml() {
        let xml = r#"<?xml version="1.0" encoding="utf-8"?>
<InstructionData>
  <Title>Daylight</Title>
  <Description>Grow lights&#x200B;</Description>
  <Author>nativeJS</Author>
  <Instructions>alias s d0
yield
slt r0 r1 10 &amp;&amp; # &lt;test&gt;</Instructions>
</InstructionData>"#;
        let parsed = parse_instruction_xml(xml, "Fallback");
        assert_eq!(parsed.title, "Daylight");
        assert_eq!(parsed.author, "nativeJS");
        assert_eq!(parsed.line_count, 3);
        assert!(parsed.code.unwrap().contains("<test>"));
    }

    #[test]
    fn searches_library_directory_by_title_and_code() {
        let dir = std::env::temp_dir().join(format!(
            "stationeers-ai-lib-test-{}",
            std::process::id()
        ));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(dir.join("SolarTrack")).unwrap();
        fs::write(
            dir.join("SolarTrack").join("instruction.xml"),
            "<InstructionData><Title>SolarTrack</Title><Description>Dual axis</Description><Author>me</Author><Instructions>yield\nj main</Instructions></InstructionData>",
        )
        .unwrap();
        fs::create_dir_all(dir.join("BatteryMgr")).unwrap();
        fs::write(
            dir.join("BatteryMgr").join("instruction.xml"),
            "<InstructionData><Title>BatteryMgr</Title><Description>Power</Description><Author>me</Author><Instructions>lb r0 -400115994 Ratio Average\nyield</Instructions></InstructionData>",
        )
        .unwrap();

        let all = search_library(&dir, "", 10, false);
        assert_eq!(all.total, 2);
        assert!(all.items[0].code.is_none());

        let by_code = search_library(&dir, "-400115994", 10, true);
        assert_eq!(by_code.total, 1);
        assert_eq!(by_code.items[0].title, "BatteryMgr");
        assert!(by_code.items[0].code.as_deref().unwrap().contains("Ratio"));

        let _ = fs::remove_dir_all(&dir);
    }
}
