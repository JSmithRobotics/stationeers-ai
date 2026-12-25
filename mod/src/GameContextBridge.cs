using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text;
using Assets.Scripts.Objects.Electrical;
using Assets.Scripts.Objects.Motherboards;
using Assets.Scripts.Objects.Pipes;
using Assets.Scripts.UI;
using BepInEx.Logging;
using HarmonyLib;

namespace StationeersAiMod
{
    /// <summary>
    /// Hooks Stationeers' IC10 editor (InputSourceCode) open/close events with Harmony and
    /// reads/writes script text via InputSourceCode.Copy()/Paste() along with connected chip,
    /// d0-d5 pins, and cable network devices from ProgrammableChipMotherboard.
    /// </summary>
    public static class GameContextBridge
    {
        private static readonly Stack<string> UndoStack = new Stack<string>();
        private static ManualLogSource _log;

        public static bool IsEditorOpen => IsEditorCurrentlyOpen();
        public static bool CanUndo => UndoStack.Count > 0;

        public static event Action EditorOpened;
        public static event Action EditorClosed;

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
            if (editor == null)
            {
                return ctx;
            }

            if (IsEditorCurrentlyOpen())
            {
                try
                {
                    ctx.Code = InputSourceCode.Copy() ?? "";
                }
                catch (Exception e)
                {
                    _log?.LogWarning($"InputSourceCode.Copy() failed: {e.Message}");
                }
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

        private static void ReadMotherboardContext(ProgrammableChipMotherboard pcm, GameContext ctx)
        {
            var holder = FindSelectedCircuitHolder(pcm);
            if (holder != null)
            {
                var displayName = GetMemberValue(holder, "DisplayName")?.ToString();
                if (!string.IsNullOrEmpty(displayName))
                {
                    ctx.ChipName = displayName;
                }

                if (holder is CircuitHousing housing)
                {
                    ReadHousingPins(housing, ctx.Pins);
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
                    PrefabHash = prefabHash
                });
            }
        }

        private static void ReadNetworkDevices(object holderOrComputer, List<NetworkDeviceInfo> target)
        {
            if (holderOrComputer == null) return;
            var parentObj = GetMemberValue(holderOrComputer, "Parent") ?? holderOrComputer;
            var network = GetMemberValue(parentObj, "DataNetwork")
                          ?? GetMemberValue(parentObj, "CableNetwork")
                          ?? GetMemberValue(parentObj, "Network");
            if (network == null) return;

            var listObj = GetMemberValue(network, "AllDevices")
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
