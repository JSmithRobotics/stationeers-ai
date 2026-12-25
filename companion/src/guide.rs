pub const TOPICS: &[&str] = &[
    "basics",
    "batch",
    "hysteresis",
    "solar",
    "stack",
    "furnace",
    "multichip",
];

const BASICS_GUIDE: &str = r#"# IC10 Basics, Readability & Limits
- Max 128 lines, max 52 UTF-8 bytes per line, max 4096 total bytes, max 512 ops per tick.
- Always call `yield` inside main loops to avoid stalling at the op limit.
- Units:
  - Temperature is in Kelvin (`K = C + 273.15`; 20 C = 293.15 K).
  - Pressure is in kPa (`1 MPa = 1000 kPa`; 1 atm = 101.325 kPa).
  - Power is in Watts.
- Readability (prefer whenever line & byte budgets allow):
  - Always prefer `HASH("PrefabName")` and `HASH("DeviceName")` over raw numeric hashes.
  - Put long hashes in top-level `define` constants (e.g. `define H_COOLER HASH("StructureWallCooler")`) so instructions stay well under 52 bytes/line.
  - Give both devices and registers meaningful `alias` names (e.g. `alias sensor d0`, `alias tempK r0`).
  - Use `define` for thresholds/constants and short `#` comments to label sections.
  - Only compact or strip comments if needed to stay under 128 lines / 4096 bytes.
"#;

const BATCH_EXAMPLE: &str = r#"# Batch room cooling controller
define H_SENSOR HASH("StructureGasSensor")
define H_COOLER HASH("StructureWallCooler")
define MAX_TEMP_K 298.15
alias tempK r0
alias coolOn r1

main:
lb tempK H_SENSOR Temperature Average
sgt coolOn tempK MAX_TEMP_K
sb H_COOLER On coolOn
yield
j main
"#;

const HYSTERESIS_EXAMPLE: &str = r#"# Hysteresis heater controller
alias sensor d0
alias heater d1
define LOW_K 292.15
define HIGH_K 296.15
alias tempK r0
alias isOn r2

move isOn 0
main:
l tempK sensor Temperature
slt r3 tempK LOW_K
sgt r4 tempK HIGH_K
select isOn r3 1 isOn
select isOn r4 0 isOn
s heater On isOn
yield
j main
"#;

const SOLAR_EXAMPLE: &str = r#"# Dual-axis solar tracking
alias sensor d0
define H_PANEL HASH("StructureSolarPanelDual")
alias horiz r0
alias vert r1

main:
l horiz sensor Horizontal
l vert sensor Vertical
sub vert 90 vert
sb H_PANEL Horizontal horiz
sb H_PANEL Vertical vert
yield
j main
"#;

const STACK_EXAMPLE: &str = r#"move r0 300
move r1 290
jal clamp_min
move r2 r0
yield
clamp_min:
max r0 r0 r1
j ra
"#;

const FURNACE_EXAMPLE: &str = r#"alias furnace d0
alias intake d1
alias exhaust d2
define MAX_KPA 5000
define TARGET_K 1500
main:
l r0 furnace Temperature
l r1 furnace Pressure
slt r2 r0 TARGET_K
sgt r3 r1 MAX_KPA
s intake On r2
s exhaust On r3
yield
j main
"#;

const MULTICHIP_EXAMPLE: &str = r#"# Publisher/Subscriber via Setting register
alias peer d0
alias outDev d1
main:
l r0 peer Setting
sgt r1 r0 0
s db Setting r1
s outDev On r1
yield
j main
"#;

pub fn example_scripts() -> Vec<(&'static str, &'static str)> {
    vec![
        ("batch", BATCH_EXAMPLE),
        ("hysteresis", HYSTERESIS_EXAMPLE),
        ("solar", SOLAR_EXAMPLE),
        ("stack", STACK_EXAMPLE),
        ("furnace", FURNACE_EXAMPLE),
        ("multichip", MULTICHIP_EXAMPLE),
    ]
}

pub fn get_guide(topic: &str) -> String {
    match topic.trim().to_lowercase().as_str() {
        "" | "list" => format!(
            "Available IC10 guide topics: {} (or \"all\").",
            TOPICS.join(", ")
        ),
        "basics" => BASICS_GUIDE.to_string(),
        "batch" => format!(
            "# Batch Device Control\n\
             Use `lb rDest prefabHash LogicType BatchMode` (`Average`, `Sum`, `Minimum`, `Maximum`)\n\
             and `sb prefabHash LogicType rVal`. For named subsets, use `lbn` / `sbn`.\n\
             Verify exact prefab hashes via `lookup_stationpedia`.\n\n```ic10\n{BATCH_EXAMPLE}```"
        ),
        "hysteresis" => format!(
            "# Hysteresis Controller\n\
             Use separate low/high thresholds with `select` to prevent rapid on/off chatter.\n\n```ic10\n{HYSTERESIS_EXAMPLE}```"
        ),
        "solar" => format!(
            "# Solar Tracking\n\
             Read Daylight Sensor `Horizontal`/`Vertical` and batch-write to solar panels.\n\
             Verify panel prefab hash and angle polarity for your placement orientation.\n\n```ic10\n{SOLAR_EXAMPLE}```"
        ),
        "stack" => format!(
            "# Stack & Subroutines\n\
             Use `push`/`pop`/`peek`/`poke` (512-float stack, pointer `sp`) and `jal label` / `j ra`.\n\n```ic10\n{STACK_EXAMPLE}```"
        ),
        "furnace" => format!(
            "# Furnace Control\n\
             Monitor `Temperature` (Kelvin) and `Pressure` (kPa) to gate intake/exhaust safely.\n\n```ic10\n{FURNACE_EXAMPLE}```"
        ),
        "multichip" => format!(
            "# Multi-Chip Communication Patterns\n\
             1. **Housing `Setting` register (simplest)**: Master writes `s db Setting rVal`; worker reads via pin (`l r0 d0 Setting`) or named batch (`lbn r0 HASH(\"StructureCircuitHousing\") HASH(\"MasterHousing\") Setting Maximum`).\n\
             2. **Shared Logic Memory (`StructureLogicMemory`)**: Multiple chips read/write named memory units with `lbn`/`sbn` on `Setting`.\n\
             3. **Shared Stack Bus**: Write/read up to 512 floats directly on another IC housing's stack using `put d0 addr rVal` / `get rVal d0 addr` (or `putd`/`getd` by ReferenceId).\n\
             - Name every chip with a shared prefix + role (e.g. `FurnaceMaster`, `FurnaceIntake`, `FurnaceDisplay`) and call `propose_script` once per chip.\n\n```ic10\n{MULTICHIP_EXAMPLE}```"
        ),
        "all" => TOPICS
            .iter()
            .map(|t| get_guide(t))
            .collect::<Vec<_>>()
            .join("\n\n"),
        other => format!(
            "Unknown guide topic '{other}'. Available topics: {} (or \"all\").",
            TOPICS.join(", ")
        ),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::sim::{run_simulation, validate_limits, MockDeviceSpec, SimulationRequest};
    use std::collections::BTreeMap;

    fn mock_devices() -> BTreeMap<String, MockDeviceSpec> {
        let mut fields = BTreeMap::new();
        for (k, v) in [
            ("Temperature", 290.0),
            ("Pressure", 101.325),
            ("Horizontal", 45.0),
            ("Vertical", 30.0),
            ("On", 0.0),
            ("Open", 0.0),
            ("Setting", 0.0),
        ] {
            fields.insert(k.to_string(), v);
        }
        let mut devices = BTreeMap::new();
        for pin in ["d0", "d1", "d2"] {
            devices.insert(
                pin.to_string(),
                MockDeviceSpec {
                    name: format!("Mock_{pin}"),
                    prefab_hash: 0,
                    fields: fields.clone(),
                    slots: BTreeMap::new(),
                },
            );
        }
        devices
    }

    #[test]
    fn all_guide_examples_validate_and_run_in_sim() {
        let devices = mock_devices();
        for (name, code) in example_scripts() {
            let errs = validate_limits(code);
            assert!(errs.is_empty(), "example '{name}' failed limits: {errs:?}");

            let res = run_simulation(&SimulationRequest {
                code: code.to_string(),
                max_ticks: 1,
                max_ops_per_tick: 512,
                devices: devices.clone(),
                registers: BTreeMap::new(),
            });
            assert!(
                res.ok,
                "example '{name}' failed simulation: {:?}",
                res.runtime_error
            );
        }
    }

    #[test]
    fn lists_and_returns_topics() {
        let list = get_guide("list");
        for topic in TOPICS {
            assert!(list.contains(topic), "list missing topic {topic}");
            let body = get_guide(topic);
            assert!(!body.is_empty());
        }
        assert!(get_guide("unknown-topic").contains("Unknown guide topic"));
    }
}
