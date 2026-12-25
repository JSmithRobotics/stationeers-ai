use ic10emu::{
    errors::{ICError, LineError, VMError},
    interpreter::ICState,
    vm::{
        object::{
            templates::{FrozenObject, ObjectInfo, Prefab},
            ObjectID,
        },
        VM,
    },
};
use serde::{Deserialize, Serialize};
use stationeers_data::{
    enums::{
        basic::{Class, SortingClass},
        prefabs::StationpediaPrefab,
        script::LogicType,
        MemoryAccess,
    },
    templates::{
        DeviceInfo, ItemInfo, ItemLogicMemoryTemplate, LogicInfo, MemoryInfo, ObjectTemplate,
        PrefabInfo, SlotInfo, StructureCircuitHolderTemplate, StructureInfo,
        StructureLogicDeviceTemplate,
    },
};
use std::{collections::BTreeMap, rc::Rc, str::FromStr};

pub const MAX_LINES: usize = 128;
pub const MAX_LINE_BYTES: usize = 52;
pub const MAX_TOTAL_BYTES: usize = 4096;
pub const DEFAULT_MAX_TICKS: usize = 10;
pub const DEFAULT_MAX_OPS_PER_TICK: usize = 512;
pub const MAX_STACK_SIZE: usize = 512;

fn default_max_ticks() -> usize {
    DEFAULT_MAX_TICKS
}

fn default_max_ops_per_tick() -> usize {
    DEFAULT_MAX_OPS_PER_TICK
}

#[derive(Debug, Clone, Deserialize)]
pub struct SimulationRequest {
    pub code: String,
    #[serde(default = "default_max_ticks")]
    pub max_ticks: usize,
    #[serde(default = "default_max_ops_per_tick")]
    pub max_ops_per_tick: usize,
    #[serde(default)]
    pub devices: BTreeMap<String, MockDeviceSpec>,
    #[serde(default)]
    pub registers: BTreeMap<String, f64>,
}

#[derive(Debug, Clone, Default, Deserialize)]
pub struct MockDeviceSpec {
    #[serde(default)]
    pub name: String,
    #[serde(default)]
    pub prefab_hash: i32,
    #[serde(default)]
    pub fields: BTreeMap<String, f64>,
    #[serde(default)]
    #[allow(dead_code)]
    pub slots: BTreeMap<String, BTreeMap<String, f64>>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct RuntimeErrorInfo {
    pub line: i32,
    pub message: String,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DeviceWrite {
    pub tick: usize,
    pub device: String,
    pub field: String,
    pub value: f64,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct DeviceOutput {
    pub fields: BTreeMap<String, f64>,
}

#[derive(Debug, Clone, Serialize, Deserialize)]
pub struct SimulationResult {
    pub ok: bool,
    pub validation_errors: Vec<String>,
    pub runtime_error: Option<RuntimeErrorInfo>,
    pub ticks_executed: usize,
    pub ops_executed: usize,
    pub line: u32,
    pub registers: BTreeMap<String, f64>,
    pub stack: Vec<f64>,
    pub devices: BTreeMap<String, DeviceOutput>,
    pub writes: Vec<DeviceWrite>,
}

impl SimulationResult {
    fn failed_validation(validation_errors: Vec<String>) -> Self {
        Self {
            ok: false,
            validation_errors,
            runtime_error: None,
            ticks_executed: 0,
            ops_executed: 0,
            line: 0,
            registers: BTreeMap::new(),
            stack: Vec::new(),
            devices: BTreeMap::new(),
            writes: Vec::new(),
        }
    }

    fn failed_runtime(line: i32, message: String) -> Self {
        Self {
            ok: false,
            validation_errors: Vec::new(),
            runtime_error: Some(RuntimeErrorInfo { line, message }),
            ticks_executed: 0,
            ops_executed: 0,
            line: line.max(0) as u32,
            registers: BTreeMap::new(),
            stack: Vec::new(),
            devices: BTreeMap::new(),
            writes: Vec::new(),
        }
    }
}

pub fn validate_limits(code: &str) -> Vec<String> {
    let mut errors = Vec::new();
    let lines: Vec<&str> = code.split('\n').map(|l| l.trim_end_matches('\r')).collect();
    if lines.len() > MAX_LINES {
        errors.push(format!(
            "Script has {} lines, exceeding the Stationeers limit of {} lines.",
            lines.len(),
            MAX_LINES
        ));
    }
    let mut total_bytes: usize = 0;
    for (idx, line) in lines.iter().enumerate() {
        let len = line.len();
        total_bytes += len + usize::from(idx + 1 < lines.len());
        if len > MAX_LINE_BYTES {
            errors.push(format!(
                "Line {} is {} bytes, exceeding the Stationeers limit of {} bytes.",
                idx, len, MAX_LINE_BYTES
            ));
        }
    }
    if total_bytes > MAX_TOTAL_BYTES {
        errors.push(format!(
            "Script is {} bytes, exceeding the Stationeers limit of {} bytes.",
            total_bytes, MAX_TOTAL_BYTES
        ));
    }
    errors
}

fn parse_pin(pin: &str) -> Result<Option<usize>, String> {
    match pin {
        "db" => Ok(None),
        "d0" => Ok(Some(0)),
        "d1" => Ok(Some(1)),
        "d2" => Ok(Some(2)),
        "d3" => Ok(Some(3)),
        "d4" => Ok(Some(4)),
        "d5" => Ok(Some(5)),
        other => Err(format!(
            "Unsupported device pin '{other}' (expected db or d0..d5)."
        )),
    }
}

fn parse_register(name: &str) -> Result<u32, String> {
    let Some(rest) = name.strip_prefix('r') else {
        return Err(format!(
            "Invalid register name '{name}' (expected r0..r15)."
        ));
    };
    let idx: u32 = rest
        .parse()
        .map_err(|_| format!("Invalid register name '{name}' (expected r0..r15)."))?;
    if idx > 15 {
        return Err(format!(
            "Register index {idx} out of range (expected r0..r15)."
        ));
    }
    Ok(idx)
}

fn build_mock_device_template(
    pin: &str,
    spec: &MockDeviceSpec,
    parsed_fields: &BTreeMap<LogicType, f64>,
) -> ObjectTemplate {
    let mut logic_types = BTreeMap::new();
    for lt in parsed_fields.keys() {
        logic_types.insert(*lt, MemoryAccess::ReadWrite);
    }
    // Always allow common control fields if not explicitly listed.
    for default_lt in [
        LogicType::On,
        LogicType::Setting,
        LogicType::Open,
        LogicType::Lock,
    ] {
        logic_types
            .entry(default_lt)
            .or_insert(MemoryAccess::ReadWrite);
    }

    let name = if spec.name.is_empty() {
        format!("Mock_{pin}")
    } else {
        spec.name.clone()
    };
    let prefab_name = name.replace(' ', "");
    let hash = if spec.prefab_hash != 0 {
        spec.prefab_hash
    } else {
        0
    };

    ObjectTemplate::StructureLogicDevice(StructureLogicDeviceTemplate {
        prefab: PrefabInfo {
            prefab_name,
            prefab_hash: hash,
            desc: format!("Mock device for {pin}"),
            name,
        },
        structure: StructureInfo { small_grid: false },
        thermal_info: None,
        internal_atmo_info: None,
        logic: LogicInfo {
            logic_slot_types: BTreeMap::new(),
            logic_types,
            modes: None,
            transmission_receiver: false,
            wireless_logic: false,
            circuit_holder: false,
        },
        slots: BTreeMap::new(),
        device: DeviceInfo {
            connection_list: Vec::new(),
            device_pins_length: Some(0),
            has_activate_state: false,
            has_atmosphere: false,
            has_color_state: false,
            has_lock_state: true,
            has_mode_state: false,
            has_on_off_state: true,
            has_open_state: true,
            has_reagents: false,
        },
    })
}

fn read_device_fields(vm: &Rc<VM>, id: ObjectID, tracked: &[LogicType]) -> BTreeMap<String, f64> {
    let mut out = BTreeMap::new();
    let Some(obj) = vm.get_object(id) else {
        return out;
    };
    let obj_ref = obj.borrow();
    let Some(logic) = obj_ref.as_logicable() else {
        return out;
    };
    for lt in tracked {
        if let Ok(val) = logic.get_logic(*lt) {
            out.insert(lt.to_string(), val);
        }
    }
    out
}

fn extract_vm_error(err: VMError, fallback_line: u32) -> RuntimeErrorInfo {
    match err {
        VMError::LineError(LineError { error, line, msg }) => RuntimeErrorInfo {
            line: line as i32,
            message: if msg.is_empty() {
                error.to_string()
            } else {
                format!("{error}: {msg}")
            },
        },
        VMError::ICError(ICError::ParseError(pe)) => RuntimeErrorInfo {
            line: pe.line as i32,
            message: pe.to_string(),
        },
        other => RuntimeErrorInfo {
            line: fallback_line as i32,
            message: other.to_string(),
        },
    }
}

fn build_ic10_template() -> ObjectTemplate {
    let mut logic_types = BTreeMap::new();
    for lt in [
        LogicType::Setting,
        LogicType::LineNumber,
        LogicType::Error,
        LogicType::On,
    ] {
        logic_types.insert(lt, MemoryAccess::ReadWrite);
    }

    ObjectTemplate::ItemLogicMemory(ItemLogicMemoryTemplate {
        prefab: PrefabInfo {
            prefab_name: StationpediaPrefab::ItemIntegratedCircuit10.to_string(),
            prefab_hash: StationpediaPrefab::ItemIntegratedCircuit10 as i32,
            desc: "IC10 programmable chip".to_string(),
            name: "Integrated Circuit (IC10)".to_string(),
        },
        item: ItemInfo {
            consumable: false,
            filter_type: None,
            ingredient: false,
            max_quantity: 1,
            reagents: None,
            slot_class: Class::ProgrammableChip,
            sorting_class: SortingClass::Default,
        },
        thermal_info: None,
        internal_atmo_info: None,
        logic: LogicInfo {
            logic_slot_types: BTreeMap::new(),
            logic_types,
            modes: None,
            transmission_receiver: false,
            wireless_logic: false,
            circuit_holder: false,
        },
        slots: BTreeMap::new(),
        memory: MemoryInfo {
            instructions: None,
            memory_access: MemoryAccess::ReadWrite,
            memory_size: 512,
        },
    })
}

fn build_housing_template() -> ObjectTemplate {
    let mut logic_types = BTreeMap::new();
    for lt in [
        LogicType::Setting,
        LogicType::On,
        LogicType::LineNumber,
        LogicType::Error,
    ] {
        logic_types.insert(lt, MemoryAccess::ReadWrite);
    }

    let mut slots = BTreeMap::new();
    slots.insert(
        0,
        SlotInfo::Direct {
            name: "ProgrammableChip".to_string(),
            class: Class::ProgrammableChip,
            index: 0,
        },
    );

    ObjectTemplate::StructureCircuitHolder(StructureCircuitHolderTemplate {
        prefab: PrefabInfo {
            prefab_name: StationpediaPrefab::StructureCircuitHousing.to_string(),
            prefab_hash: StationpediaPrefab::StructureCircuitHousing as i32,
            desc: "IC10 circuit housing".to_string(),
            name: "IC Housing".to_string(),
        },
        structure: StructureInfo { small_grid: true },
        thermal_info: None,
        internal_atmo_info: None,
        logic: LogicInfo {
            logic_slot_types: BTreeMap::new(),
            logic_types,
            modes: None,
            transmission_receiver: false,
            wireless_logic: false,
            circuit_holder: true,
        },
        slots,
        device: DeviceInfo {
            connection_list: Vec::new(),
            device_pins_length: Some(6),
            has_activate_state: false,
            has_atmosphere: false,
            has_color_state: false,
            has_lock_state: false,
            has_mode_state: false,
            has_on_off_state: true,
            has_open_state: false,
            has_reagents: false,
        },
    })
}

pub fn run_simulation(req: &SimulationRequest) -> SimulationResult {
    let validation_errors = validate_limits(&req.code);
    if !validation_errors.is_empty() {
        return SimulationResult::failed_validation(validation_errors);
    }

    let vm = VM::new();
    let ic_template = build_ic10_template();
    let ch_template = build_housing_template();
    vm.import_template_database([
        (ic_template.prefab().prefab_hash, ic_template.clone()),
        (ch_template.prefab().prefab_hash, ch_template.clone()),
    ]);

    let frozen_ic = FrozenObject::with_template(
        ObjectInfo::with_prefab(Prefab::Name(
            StationpediaPrefab::ItemIntegratedCircuit10.to_string(),
        )),
        ic_template,
    );
    let ic = match vm.add_object_frozen(frozen_ic) {
        Ok(id) => id,
        Err(e) => {
            return SimulationResult::failed_runtime(-1, format!("Failed to create IC10: {e}"));
        }
    };

    let frozen_ch = FrozenObject::with_template(
        ObjectInfo::with_prefab(Prefab::Name(
            StationpediaPrefab::StructureCircuitHousing.to_string(),
        )),
        ch_template,
    );
    let ch = match vm.add_object_frozen(frozen_ch) {
        Ok(id) => id,
        Err(e) => {
            return SimulationResult::failed_runtime(
                -1,
                format!("Failed to create IC housing: {e}"),
            );
        }
    };

    if let Err(e) = vm.set_slot_occupant(ch, 0, Some(ic), 1) {
        return SimulationResult::failed_runtime(-1, format!("Failed to socket IC10: {e}"));
    }

    let mut device_ids: BTreeMap<String, (ObjectID, Vec<LogicType>)> = BTreeMap::new();
    let default_net = vm.get_default_network();
    default_net
        .borrow_mut()
        .as_mut_network()
        .expect("default network")
        .add_data(ch);

    for (pin, spec) in &req.devices {
        let pin_idx = match parse_pin(pin) {
            Ok(p) => p,
            Err(msg) => return SimulationResult::failed_validation(vec![msg]),
        };

        let mut parsed_fields = BTreeMap::new();
        for (field_name, value) in &spec.fields {
            let lt = match LogicType::from_str(field_name) {
                Ok(lt) => lt,
                Err(_) => {
                    return SimulationResult::failed_validation(vec![format!(
                        "Unknown LogicType '{field_name}' on device '{pin}'."
                    )]);
                }
            };
            parsed_fields.insert(lt, *value);
        }

        if let Some(idx) = pin_idx {
            let template = build_mock_device_template(pin, spec, &parsed_fields);
            let mut obj_info =
                ObjectInfo::with_prefab(Prefab::Name(template.prefab().prefab_name.clone()));
            obj_info.name = Some(template.prefab().name.clone());
            obj_info.prefab_hash = Some(template.prefab().prefab_hash);
            obj_info.logic_values = Some(parsed_fields.clone());

            let dev_id = match vm.add_object_frozen(FrozenObject::with_template(obj_info, template))
            {
                Ok(id) => id,
                Err(e) => {
                    return SimulationResult::failed_runtime(
                        -1,
                        format!("Failed to create mock device '{pin}': {e}"),
                    );
                }
            };
            default_net
                .borrow_mut()
                .as_mut_network()
                .expect("default network")
                .add_data(dev_id);
            if let Err(e) = vm.set_pin(ch, idx, Some(dev_id)) {
                return SimulationResult::failed_runtime(
                    -1,
                    format!("Failed to bind device '{pin}': {e}"),
                );
            }

            let mut tracked: Vec<LogicType> = parsed_fields.keys().copied().collect();
            for default_lt in [
                LogicType::On,
                LogicType::Setting,
                LogicType::Open,
                LogicType::Lock,
            ] {
                if !tracked.contains(&default_lt) {
                    tracked.push(default_lt);
                }
            }
            device_ids.insert(pin.clone(), (dev_id, tracked));
        } else {
            for (lt, val) in &parsed_fields {
                let _ = vm.set_logic_field(ch, *lt, *val, true);
            }
            let tracked: Vec<LogicType> = parsed_fields.keys().copied().collect();
            device_ids.insert("db".to_string(), (ch, tracked));
        }
    }

    if let Err(e) = vm.set_code(ic, &req.code) {
        let err_info = extract_vm_error(e, 0);
        return SimulationResult::failed_runtime(err_info.line, err_info.message);
    }

    for (reg_name, val) in &req.registers {
        let idx = match parse_register(reg_name) {
            Ok(i) => i,
            Err(msg) => return SimulationResult::failed_validation(vec![msg]),
        };
        if let Err(e) = vm.set_register(ic, idx, *val) {
            return SimulationResult::failed_runtime(
                -1,
                format!("Failed to set register '{reg_name}': {e}"),
            );
        }
    }

    let mut writes = Vec::new();
    let mut ticks_executed = 0usize;
    let mut ops_executed = 0usize;
    let mut runtime_error: Option<RuntimeErrorInfo> = None;

    let mut last_fields: BTreeMap<String, BTreeMap<String, f64>> = device_ids
        .iter()
        .map(|(pin, (id, tracked))| (pin.clone(), read_device_fields(&vm, *id, tracked)))
        .collect();

    let ic_obj = vm.get_object(ic).expect("ic object exists");

    'tick_loop: for tick in 0..req.max_ticks {
        ticks_executed = tick + 1;
        {
            let mut ic_ref = ic_obj.borrow_mut();
            if let Some(prog) = ic_ref.as_mut_programmable() {
                if matches!(prog.get_state(), ICState::Yield | ICState::Sleep(_, _)) {
                    prog.set_state(ICState::Running);
                }
            }
        }

        for _op in 0..req.max_ops_per_tick {
            let current_line = ic_obj
                .borrow()
                .as_integrated_circuit()
                .map(|c| c.get_instruction_pointer())
                .unwrap_or(0);

            if let Err(e) = vm.step_programmable(ic, false) {
                runtime_error = Some(extract_vm_error(e, current_line));
                break 'tick_loop;
            }
            ops_executed += 1;

            for (pin, (id, tracked)) in &device_ids {
                let now = read_device_fields(&vm, *id, tracked);
                if let Some(prev) = last_fields.get(pin) {
                    for (field, val) in &now {
                        let changed = match prev.get(field) {
                            Some(old) => old.to_bits() != val.to_bits(),
                            None => true,
                        };
                        if changed {
                            writes.push(DeviceWrite {
                                tick,
                                device: pin.clone(),
                                field: field.clone(),
                                value: *val,
                            });
                        }
                    }
                }
                last_fields.insert(pin.clone(), now);
            }

            let state = ic_obj
                .borrow()
                .as_integrated_circuit()
                .map(|c| c.get_state())
                .unwrap_or(ICState::Ended);

            match state {
                ICState::Yield | ICState::Sleep(_, _) => break,
                ICState::Ended => break 'tick_loop,
                ICState::HasCaughtFire => {
                    runtime_error = Some(RuntimeErrorInfo {
                        line: current_line as i32,
                        message: "IC caught fire during simulation.".to_string(),
                    });
                    break 'tick_loop;
                }
                ICState::Error(le) => {
                    runtime_error = Some(RuntimeErrorInfo {
                        line: le.line as i32,
                        message: le.to_string(),
                    });
                    break 'tick_loop;
                }
                ICState::Start | ICState::Running => {}
            }
        }
    }

    let (line, registers, stack) = {
        let ic_ref = ic_obj.borrow();
        let line = ic_ref
            .as_integrated_circuit()
            .map(|c| c.get_instruction_pointer())
            .unwrap_or(0);
        let mut registers = BTreeMap::new();
        if let Some(ic_iface) = ic_ref.as_integrated_circuit() {
            let regs = ic_iface.get_registers();
            for i in 0..16.min(regs.len()) {
                registers.insert(format!("r{i}"), regs[i]);
            }
        }
        let mut stack = Vec::new();
        if let Some(ic_iface) = ic_ref.as_integrated_circuit() {
            let mut last_nonzero: Option<usize> = None;
            let mut buf = Vec::with_capacity(MAX_STACK_SIZE);
            for addr in 0..MAX_STACK_SIZE {
                let v = ic_iface.get_stack(addr as f64).unwrap_or(0.0);
                if v != 0.0 {
                    last_nonzero = Some(addr);
                }
                buf.push(v);
            }
            if let Some(end) = last_nonzero {
                stack = buf[..=end].to_vec();
            }
        }
        (line, registers, stack)
    };

    let devices = last_fields
        .into_iter()
        .map(|(pin, fields)| (pin, DeviceOutput { fields }))
        .collect();

    SimulationResult {
        ok: runtime_error.is_none(),
        validation_errors: Vec::new(),
        runtime_error,
        ticks_executed,
        ops_executed,
        line,
        registers,
        stack,
        devices,
        writes,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn validates_line_count_limit() {
        let code = (0..129).map(|_| "nop").collect::<Vec<_>>().join("\n");
        let res = run_simulation(&SimulationRequest {
            code,
            max_ticks: 1,
            max_ops_per_tick: 512,
            devices: BTreeMap::new(),
            registers: BTreeMap::new(),
        });
        assert!(!res.ok);
        assert!(res.validation_errors.iter().any(|e| e.contains("128")));
    }

    #[test]
    fn validates_line_byte_limit() {
        let long_line = format!("# {}", "a".repeat(55));
        let res = run_simulation(&SimulationRequest {
            code: long_line,
            max_ticks: 1,
            max_ops_per_tick: 512,
            devices: BTreeMap::new(),
            registers: BTreeMap::new(),
        });
        assert!(!res.ok);
        assert!(res.validation_errors.iter().any(|e| e.contains("52")));
    }

    #[test]
    fn executes_arithmetic_and_yield() {
        let code = "move r0 10\nadd r1 r0 32\nyield\n";
        let res = run_simulation(&SimulationRequest {
            code: code.to_string(),
            max_ticks: 1,
            max_ops_per_tick: 512,
            devices: BTreeMap::new(),
            registers: BTreeMap::new(),
        });
        assert!(res.ok, "unexpected error: {:?}", res.runtime_error);
        assert_eq!(res.registers.get("r0"), Some(&10.0));
        assert_eq!(res.registers.get("r1"), Some(&42.0));
        assert_eq!(res.ticks_executed, 1);
        assert_eq!(res.ops_executed, 3);
    }

    #[test]
    fn reads_and_writes_mock_device_fields() {
        let mut devices = BTreeMap::new();
        let mut sensor_fields = BTreeMap::new();
        sensor_fields.insert("Temperature".to_string(), 320.0);
        devices.insert(
            "d0".to_string(),
            MockDeviceSpec {
                name: "GasSensor".to_string(),
                prefab_hash: 0,
                fields: sensor_fields,
                slots: BTreeMap::new(),
            },
        );
        let mut cooler_fields = BTreeMap::new();
        cooler_fields.insert("On".to_string(), 0.0);
        devices.insert(
            "d1".to_string(),
            MockDeviceSpec {
                name: "Cooler".to_string(),
                prefab_hash: 0,
                fields: cooler_fields,
                slots: BTreeMap::new(),
            },
        );

        let code = "l r0 d0 Temperature\nsgt r1 r0 300\ns d1 On r1\nyield\n";
        let res = run_simulation(&SimulationRequest {
            code: code.to_string(),
            max_ticks: 1,
            max_ops_per_tick: 512,
            devices,
            registers: BTreeMap::new(),
        });
        assert!(res.ok, "unexpected error: {:?}", res.runtime_error);
        assert_eq!(res.registers.get("r0"), Some(&320.0));
        assert_eq!(res.registers.get("r1"), Some(&1.0));
        assert_eq!(res.devices["d1"].fields.get("On"), Some(&1.0));
        assert_eq!(res.writes.len(), 1);
        assert_eq!(res.writes[0].device, "d1");
        assert_eq!(res.writes[0].field, "On");
        assert_eq!(res.writes[0].value, 1.0);
    }

    #[test]
    fn reports_parse_error_with_line() {
        let code = "move r0 1\nbadop r0 2\n";
        let res = run_simulation(&SimulationRequest {
            code: code.to_string(),
            max_ticks: 1,
            max_ops_per_tick: 512,
            devices: BTreeMap::new(),
            registers: BTreeMap::new(),
        });
        assert!(!res.ok);
        let err = res.runtime_error.expect("expected runtime error");
        assert_eq!(err.line, 1);
    }

    #[test]
    fn bounds_infinite_loop() {
        let code = "loop:\nj loop\n";
        let res = run_simulation(&SimulationRequest {
            code: code.to_string(),
            max_ticks: 2,
            max_ops_per_tick: 50,
            devices: BTreeMap::new(),
            registers: BTreeMap::new(),
        });
        assert!(res.ok, "unexpected error: {:?}", res.runtime_error);
        assert_eq!(res.ticks_executed, 2);
        assert_eq!(res.ops_executed, 100);
    }
}
