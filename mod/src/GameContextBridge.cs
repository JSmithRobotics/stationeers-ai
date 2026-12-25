using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Assets.Scripts;
using Assets.Scripts.Objects;
using Assets.Scripts.Objects.Electrical;
using Assets.Scripts.Objects.Motherboards;
using Assets.Scripts.Objects.Pipes;
using Assets.Scripts.UI;
using BepInEx.Logging;
using HarmonyLib;

namespace StationeersAiMod
{
    /// <summary>
    /// Hooks Stationeers' IC10 editor (InputSourceCode) open/close events with Harmony,
    /// reads/writes script text via InputSourceCode.Copy()/Paste(), inspects live IC10 housings
    /// or devices pointed at with the player's crosshair, and reads connected d0-d5 pin states
    /// plus DataCableNetwork devices.
    /// </summary>
    public static class GameContextBridge
    {
        private static readonly Stack<string> UndoStack = new Stack<string>();
        private static ManualLogSource _log;

        private static CircuitHousing _inspectedHousing;
        private static Thing _inspectedDevice;

        // Curated high-signal LogicType fields read live from pinned or inspected devices.
        private static readonly string[] LiveStateFieldNames =
        {
            "On", "Open", "Powered", "Error", "Mode", "Setting", "Activate", "Lock",
            "Temperature", "Pressure", "Ratio", "Charge", "Maximum", "PowerActual",
            "PowerPotential", "PowerGeneration", "PowerRequired", "Horizontal", "Vertical",
            "SolarAngle", "Quantity", "Idle", "LineNumber", "Volume", "TotalMoles",
            "Combustion", "RatioOxygen", "RatioCarbonDioxide", "RatioNitrogen",
            "RatioVolatiles", "RatioPollutant", "ImportCount", "ExportCount"
        };

        private static readonly LogicType[] LiveStateLogicTypes = ResolveLiveStateLogicTypes();

        public static bool IsEditorOpen => IsEditorCurrentlyOpen();
        public static bool CanUndo => UndoStack.Count > 0;

        public static event Action EditorOpened;
        public static event Action EditorClosed;

        private static LogicType[] ResolveLiveStateLogicTypes()
        {
            var resolved = new List<LogicType>();
            for (int i = 0; i < LiveStateFieldNames.Length; i++)
            {
                if (Enum.TryParse(LiveStateFieldNames[i], out LogicType parsed) && parsed != LogicType.None)
                {
                    resolved.Add(parsed);
                }
            }
            return resolved.ToArray();
        }

        public static void ApplyHarmonyPatches(Harmony harmony, ManualLogSource log)
        {
            _log = log;
            var editorType = typeof(InputSourceCode);

            TryPatchMethod(harmony, editorType, nameof(InputSourceCode.ShowInputPanel), nameof(OnEditorOpenPostfix));
            TryPatchMethod(harmony, editorType, nameof(InputSourceCode.CancelInput), nameof(OnEditorClosePostfix));
            TryPatchMethod(harmony, editorType, nameof(InputSourceCode.SubmitInput), nameof(OnEditorClosePostfix));
        }

        private static void TryPatchMethod(Harmony harmony, Type targetType, string methodName, string postfixName)
        {
            var method = AccessTools.Method(targetType, methodName);
            if (method == null)
            {
                _log?.LogWarning($"Could not find {targetType.FullName}.{methodName}");
                return;
            }

            var postfix = typeof(GameContextBridge).GetMethod(postfixName, BindingFlags.Static | BindingFlags.NonPublic);
            harmony.Patch(method, postfix: new HarmonyMethod(postfix));
            _log?.LogInfo($"Hooked {targetType.FullName}.{methodName}");
        }

        private static void OnEditorOpenPostfix()
        {
            EditorOpened?.Invoke();
        }

        private static void OnEditorClosePostfix()
        {
            EditorClosed?.Invoke();
        }

        /// <summary>
        /// Snapshots whatever IC10 Housing or ILogicable device the player's crosshair is currently
        /// pointing at (typically called right before opening the AI panel with F8).
        /// </summary>
        public static void CaptureLookedAtTarget()
        {
            try
            {
                Thing target = CursorManager.CursorThing ?? CursorManager.Instance?.FoundThing;
                if (target == null)
                {
                    if (!IsEditorCurrentlyOpen())
                    {
                        _inspectedHousing = null;
                        _inspectedDevice = null;
                    }
                    return;
                }

                if (target is CircuitHousing housing)
                {
                    _inspectedHousing = housing;
                    _inspectedDevice = null;
                    return;
                }

                if (target is ProgrammableChip chip)
                {
                    var parentHousing = GetMemberValue(chip, "CircuitHousing") as CircuitHousing;
                    if (parentHousing != null)
                    {
                        _inspectedHousing = parentHousing;
                        _inspectedDevice = null;
                        return;
                    }
                }

                if (target is ILogicable)
                {
                    _inspectedHousing = null;
                    _inspectedDevice = target;
                    return;
                }

                if (!IsEditorCurrentlyOpen())
                {
                    _inspectedHousing = null;
                    _inspectedDevice = null;
                }
            }
            catch (Exception e)
            {
                _log?.LogWarning($"CaptureLookedAtTarget failed: {e.Message}");
            }
        }

        private static bool IsEditorCurrentlyOpen()
        {
            try
            {
                var inst = InputSourceCode.Instance;
                if (inst == null) return false;
                return inst.IsVisible || InputSourceCode.InputState == InputPanelState.Waiting;
            }
            catch
            {
                return false;
            }
        }

        public static GameContext CaptureContext()
        {
            var ctx = new GameContext();
            var editor = InputSourceCode.Instance;

            // Priority 1: Live IC10 editor (Laptop or Computer)
            if (editor != null && IsEditorCurrentlyOpen())
            {
                ctx.Source = "editor";
                try
                {
                    ctx.Code = InputSourceCode.Copy() ?? "";
                }
                catch (Exception e)
                {
                    _log?.LogWarning($"InputSourceCode.Copy() failed: {e.Message}");
                }

                try
                {
                    var pcm = editor.PCM;
                    if (pcm != null)
                    {
                        if (string.IsNullOrEmpty(ctx.Code))
                        {
                            var pcmCode = pcm.GetSourceCode();
                            if (!string.IsNullOrEmpty(pcmCode))
                            {
                                ctx.Code = pcmCode;
                            }
                        }

                        ReadMotherboardContext(pcm, ctx);
                    }
                }
                catch (Exception e)
                {
                    _log?.LogWarning($"Failed to inspect ProgrammableChipMotherboard context: {e.Message}");
                }

                return ctx;
            }

            // Priority 2: IC10 Housing pointed at with crosshair
            if (_inspectedHousing != null)
            {
                ctx.Source = "looked_at_housing";
                try
                {
                    PopulateFromHousing(_inspectedHousing, ctx, includeChipCode: true);
                }
                catch (Exception e)
                {
                    _log?.LogWarning($"Failed to inspect pointed IC Housing: {e.Message}");
                }
                return ctx;
            }

            // Priority 3: Any other ILogicable device pointed at with crosshair
            if (_inspectedDevice != null)
            {
                ctx.Source = "looked_at_device";
                try
                {
                    string displayName = GetMemberValue(_inspectedDevice, "DisplayName")?.ToString() ?? _inspectedDevice.name;
                    string prefabName = GetMemberValue(_inspectedDevice, "PrefabName")?.ToString() ?? "";
                    int prefabHash = GetMemberValue(_inspectedDevice, "PrefabHash") is int h ? h : 0;

                    ctx.ChipName = string.IsNullOrEmpty(prefabName) ? displayName : $"{displayName} ({prefabName})";
                    if (_inspectedDevice is ILogicable logicable)
                    {
                        var state = ReadLiveDeviceState(logicable);
                        foreach (var kv in state)
                        {
                            ctx.HousingState[kv.Key] = kv.Value;
                        }
                        ctx.Pins.Add(new PinInfo
                        {
                            Pin = "target",
                            Name = displayName,
                            PrefabName = prefabName,
                            PrefabHash = prefabHash,
                            Fields = state
                        });
                    }
                    ReadNetworkDevices(_inspectedDevice, ctx.NetworkDevices);
                }
                catch (Exception e)
                {
                    _log?.LogWarning($"Failed to inspect pointed device: {e.Message}");
                }
                return ctx;
            }

            return ctx;
        }

        public static bool ApplyCode(string newCode)
        {
            if (!IsEditorCurrentlyOpen())
            {
                _log?.LogWarning("Cannot apply code: IC10 editor is not currently open.");
                return false;
            }

            try
            {
                var current = InputSourceCode.Copy();
                if (current != null)
                {
                    UndoStack.Push(current);
                }

                InputSourceCode.Paste(newCode ?? "");
                return true;
            }
            catch (Exception e)
            {
                _log?.LogWarning($"InputSourceCode.Paste() failed: {e.Message}");
                return false;
            }
        }

        public static bool UndoApply()
        {
            if (!IsEditorCurrentlyOpen() || UndoStack.Count == 0)
            {
                return false;
            }

            var previous = UndoStack.Pop();
            try
            {
                InputSourceCode.Paste(previous ?? "");
                return true;
            }
            catch (Exception e)
            {
                _log?.LogWarning($"Undo InputSourceCode.Paste() failed: {e.Message}");
                return false;
            }
        }

        public static bool SaveScriptToLibrary(string title, string description, string code, out string savedTitle, out string error)
        {
            savedTitle = SanitizeLibraryName(title);
            error = null;

            if (string.IsNullOrWhiteSpace(code))
            {
                error = "Script code is empty.";
                return false;
            }

            try
            {
                var scriptsRoot = StationSaveUtils.GetSavePathScriptsSubDir();
                if (scriptsRoot == null)
                {
                    error = "Could not locate Stationeers scripts directory.";
                    return false;
                }

                var scriptDir = new DirectoryInfo(Path.Combine(scriptsRoot.FullName, savedTitle));
                Directory.CreateDirectory(scriptDir.FullName);

                var data = new InstructionData
                {
                    DateTime = DateTime.UtcNow.ToFileTimeUtc(),
                    Title = savedTitle,
                    Description = string.IsNullOrWhiteSpace(description) ? "Generated by Stationeers AI" : description.Trim(),
                    Author = "Stationeers AI",
                    Instructions = code
                };

                data.SaveToFile(scriptDir);

                try
                {
                    ScriptHelpWindow.ScriptLibraryWindow?.ReloadFileList();
                }
                catch
                {
                }

                _log?.LogInfo($"Saved IC10 script '{savedTitle}' to library: {scriptDir.FullName}");
                return true;
            }
            catch (Exception e)
            {
                error = e.Message;
                _log?.LogWarning($"Failed to save IC10 script '{savedTitle}' to library: {e}");
                return false;
            }
        }

        private static string SanitizeLibraryName(string raw)
        {
            string trimmed = (raw ?? "").Trim();
            if (string.IsNullOrEmpty(trimmed))
            {
                return "AI_Script_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            }

            var invalid = Path.GetInvalidFileNameChars();
            var sb = new StringBuilder(trimmed.Length);
            for (int i = 0; i < trimmed.Length; i++)
            {
                char c = trimmed[i];
                bool bad = false;
                for (int j = 0; j < invalid.Length; j++)
                {
                    if (c == invalid[j]) { bad = true; break; }
                }
                sb.Append(bad ? '_' : c);
            }

            string clean = sb.ToString().Trim().TrimEnd('.');
            if (string.IsNullOrEmpty(clean))
            {
                clean = "AI_Script_" + DateTime.Now.ToString("yyyyMMdd_HHmmss");
            }
            return clean;
        }

        private static void PopulateFromHousing(CircuitHousing housing, GameContext ctx, bool includeChipCode)
        {
            var displayName = GetMemberValue(housing, "DisplayName")?.ToString();
            if (!string.IsNullOrEmpty(displayName))
            {
                ctx.ChipName = displayName;
            }

            if (housing is ILogicable housingLogic)
            {
                var hState = ReadLiveDeviceState(housingLogic);
                foreach (var kv in hState)
                {
                    ctx.HousingState[kv.Key] = kv.Value;
                }
            }

            ReadHousingPins(housing, ctx.Pins);

            var chip = GetMemberValue(housing, "ProgrammableChip") as ProgrammableChip;
            if (chip != null)
            {
                ReadChipErrors(chip, ctx);
                if (includeChipCode && string.IsNullOrEmpty(ctx.Code))
                {
                    try
                    {
                        var chipCode = chip.GetSourceCode();
                        if (!string.IsNullOrEmpty(chipCode))
                        {
                            ctx.Code = chipCode;
                        }
                    }
                    catch
                    {
                    }
                }
            }

            ReadNetworkDevices(housing, ctx.NetworkDevices);
        }

        private static void ReadMotherboardContext(ProgrammableChipMotherboard pcm, GameContext ctx)
        {
            var holder = FindSelectedCircuitHolder(pcm);
            if (holder is CircuitHousing housing)
            {
                PopulateFromHousing(housing, ctx, includeChipCode: false);
            }
            else if (holder != null)
            {
                var displayName = GetMemberValue(holder, "DisplayName")?.ToString();
                if (!string.IsNullOrEmpty(displayName))
                {
                    ctx.ChipName = displayName;
                }

                var chip = GetMemberValue(holder, "ProgrammableChip") as ProgrammableChip;
                if (chip != null)
                {
                    ReadChipErrors(chip, ctx);
                }

                ReadNetworkDevices(holder, ctx.NetworkDevices);
            }

            if (ctx.NetworkDevices.Count == 0)
            {
                var parentComputer = GetMemberValue(pcm, "ParentComputer")
                                     ?? GetMemberValue(pcm, "ParentSlot");
                if (parentComputer != null)
                {
                    ReadNetworkDevices(parentComputer, ctx.NetworkDevices);
                }
            }
        }

        private static object FindSelectedCircuitHolder(ProgrammableChipMotherboard pcm)
        {
            var holdersObj = GetMemberValue(pcm, "_circuitHolders");
            if (!(holdersObj is IList holders) || holders.Count == 0)
            {
                return null;
            }

            int idx = 0;
            var dropdown = GetMemberValue(pcm, "_dropdown");
            if (dropdown != null)
            {
                var selectedObj = GetMemberValue(dropdown, "SelectedIndex")
                                  ?? GetMemberValue(dropdown, "Value")
                                  ?? GetMemberValue(dropdown, "value");
                if (selectedObj is int selected && selected >= 0 && selected < holders.Count)
                {
                    idx = selected;
                }
            }

            return holders[idx];
        }

        private static void ReadChipErrors(ProgrammableChip chip, GameContext ctx)
        {
            if (chip == null) return;

            var chipName = GetMemberValue(chip, "DisplayName")?.ToString();
            if (!string.IsNullOrEmpty(chipName))
            {
                ctx.ChipName = string.IsNullOrEmpty(ctx.ChipName) ? chipName : $"{ctx.ChipName} ({chipName})";
            }

            try
            {
                double lineNum = chip.LineNumber;
                if (!double.IsNaN(lineNum) && !double.IsInfinity(lineNum))
                {
                    ctx.HousingState["LineNumber"] = Math.Round(lineNum, 0);
                }
            }
            catch
            {
            }

            if (chip.CompilationError)
            {
                if (GetMemberValue(chip, "CompileErrorLineNumber") is ushort compileLine)
                {
                    ctx.ErrorLine = compileLine;
                }
                ctx.ErrorMessage = GetMemberValue(chip, "CompileErrorType")?.ToString() ?? "CompilationError";
                return;
            }

            if (!string.IsNullOrEmpty(chip.ErrorTypeString) &&
                !string.Equals(chip.ErrorTypeString, "None", StringComparison.OrdinalIgnoreCase))
            {
                if (GetMemberValue(chip, "_ErrorLineNumber") is ushort runtimeLine)
                {
                    ctx.ErrorLine = runtimeLine;
                }
                ctx.ErrorMessage = chip.ErrorTypeString;
            }
        }

        private static void ReadHousingPins(CircuitHousing housing, List<PinInfo> target)
        {
            var devices = housing.Devices;
            if (devices == null) return;

            for (int i = 0; i < devices.Length && i < 6; i++)
            {
                var dev = devices[i];
                if (dev == null) continue;
                var thing = dev.GetAsThing;
                string displayName = GetMemberValue(thing ?? (object)dev, "DisplayName")?.ToString() ?? "";
                string prefabName = GetMemberValue(thing ?? (object)dev, "PrefabName")?.ToString() ?? "";
                int prefabHash = dev.GetPrefabHash();

                target.Add(new PinInfo
                {
                    Pin = $"d{i}",
                    Name = displayName,
                    PrefabName = prefabName,
                    PrefabHash = prefabHash,
                    Fields = ReadLiveDeviceState(dev)
                });
            }
        }

        private static Dictionary<string, double> ReadLiveDeviceState(ILogicable dev)
        {
            var result = new Dictionary<string, double>();
            if (dev == null) return result;

            for (int i = 0; i < LiveStateLogicTypes.Length; i++)
            {
                var lt = LiveStateLogicTypes[i];
                try
                {
                    if (!dev.CanLogicRead(lt)) continue;
                    double val = dev.GetLogicValue(lt);
                    if (double.IsNaN(val) || double.IsInfinity(val)) continue;
                    result[lt.ToString()] = Math.Round(val, 3);
                }
                catch
                {
                }
            }

            return result;
        }

        private static void ReadNetworkDevices(object holderOrComputer, List<NetworkDeviceInfo> target)
        {
            if (holderOrComputer == null) return;
            var parentObj = GetMemberValue(holderOrComputer, "Parent") ?? holderOrComputer;
            var network = GetMemberValue(parentObj, "DataCableNetwork")
                          ?? GetMemberValue(parentObj, "InputNetwork1")
                          ?? GetMemberValue(parentObj, "DataNetwork")
                          ?? GetMemberValue(parentObj, "CableNetwork")
                          ?? GetMemberValue(parentObj, "Network");
            if (network == null) return;

            var listObj = GetMemberValue(network, "DataDeviceList")
                          ?? GetMemberValue(network, "DeviceList")
                          ?? GetMemberValue(network, "AllDevices")
                          ?? GetMemberValue(network, "Devices");
            if (!(listObj is IEnumerable devices)) return;

            var counts = new Dictionary<string, NetworkDeviceInfo>();
            foreach (var dev in devices)
            {
                if (dev == null) continue;
                var prefabName = GetMemberValue(dev, "PrefabName")?.ToString() ?? "";
                var displayName = GetMemberValue(dev, "DisplayName")?.ToString() ?? prefabName;
                var prefabHash = GetMemberValue(dev, "PrefabHash") is int h ? h : 0;
                if (string.IsNullOrEmpty(prefabName) && prefabHash == 0) continue;

                var key = $"{prefabHash}:{prefabName}:{displayName}";
                if (counts.TryGetValue(key, out var existing))
                {
                    existing.Count++;
                }
                else
                {
                    counts[key] = new NetworkDeviceInfo
                    {
                        Name = displayName,
                        PrefabName = prefabName,
                        PrefabHash = prefabHash,
                        Count = 1
                    };
                }
            }

            target.AddRange(counts.Values);
        }

        private static object GetMemberValue(object instance, string name)
        {
            if (instance == null) return null;
            var type = instance.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.CanRead) return prop.GetValue(instance, null);

            var field = type.GetField(name, flags);
            if (field != null) return field.GetValue(instance);

            return null;
        }
    }
}
