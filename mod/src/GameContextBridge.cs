using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace StationeersAiMod
{
    /// <summary>
    /// Hooks Stationeers' IC10 editor (InputSourceCode) open/close events with Harmony and
    /// uses defensive reflection to read/write script text, connected pins, and cable network devices.
    /// Logs discovered member names on mismatch to help keep names aligned across game updates.
    /// </summary>
    public static class GameContextBridge
    {
        private static readonly Stack<string> UndoStack = new Stack<string>();
        private static object _activeEditor;
        private static ManualLogSource _log;
        private static bool _loggedEditorMembers;

        public static bool IsEditorOpen { get; private set; }
        public static bool CanUndo => UndoStack.Count > 0;

        public static event Action EditorOpened;
        public static event Action EditorClosed;

        public static void ApplyHarmonyPatches(Harmony harmony, ManualLogSource log)
        {
            _log = log;
            var editorType = AccessTools.TypeByName("Assets.Scripts.UI.InputSourceCode");
            if (editorType == null)
            {
                log.LogWarning("Could not find type Assets.Scripts.UI.InputSourceCode; open/close hooks disabled. Use toggle hotkey.");
                LogMatchingTypes("InputSourceCode");
                return;
            }

            TryPatchPostfix(harmony, editorType, new[] { "ShowInputPanel", "Open", "Initialize" }, nameof(OnEditorOpenPostfix));
            TryPatchPostfix(harmony, editorType, new[] { "Close", "Cancel", "Submit", "HideInputPanel" }, nameof(OnEditorClosePostfix));
        }

        private static void LogMatchingTypes(string substring)
        {
            var matches = new List<string>();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    foreach (var t in asm.GetTypes())
                    {
                        if (t.FullName != null && t.FullName.IndexOf(substring, StringComparison.OrdinalIgnoreCase) >= 0)
                        {
                            matches.Add(t.FullName);
                        }
                    }
                }
                catch
                {
                    // Skip assemblies that throw ReflectionTypeLoadException.
                }
            }
            if (matches.Count > 0)
            {
                _log?.LogInfo($"Types matching '{substring}': {string.Join(", ", matches.Take(20))}");
            }
        }

        private static void LogDeclaredMembers(Type type, string label)
        {
            if (type == null) return;
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var props = type.GetProperties(flags).Select(p => p.Name);
            var fields = type.GetFields(flags).Select(f => f.Name);
            var names = props.Concat(fields).Distinct().OrderBy(n => n).Take(40);
            _log?.LogInfo($"{label} members on {type.FullName}: {string.Join(", ", names)}");
        }

        private static void TryPatchPostfix(Harmony harmony, Type targetType, string[] candidateNames, string postfixName)
        {
            var postfix = typeof(GameContextBridge).GetMethod(postfixName, BindingFlags.Static | BindingFlags.NonPublic);
            foreach (var name in candidateNames)
            {
                var method = AccessTools.Method(targetType, name);
                if (method != null)
                {
                    harmony.Patch(method, postfix: new HarmonyMethod(postfix));
                    _log.LogInfo($"Hooked {targetType.FullName}.{name}");
                    return;
                }
            }

            _log.LogWarning($"No matching method found on {targetType.FullName} for {postfixName} (tried: {string.Join(", ", candidateNames)}).");
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
            var methods = targetType.GetMethods(flags).Select(m => m.Name).Distinct().OrderBy(n => n).Take(40);
            _log.LogInfo($"Declared methods on {targetType.FullName}: {string.Join(", ", methods)}");
        }

        private static void OnEditorOpenPostfix(object __instance)
        {
            _activeEditor = __instance;
            IsEditorOpen = true;
            EditorOpened?.Invoke();
        }

        private static void OnEditorClosePostfix()
        {
            IsEditorOpen = false;
            _activeEditor = null;
            EditorClosed?.Invoke();
        }

        public static GameContext CaptureContext()
        {
            var ctx = new GameContext();
            if (_activeEditor == null)
            {
                return ctx;
            }

            ctx.Code = ReadEditorCode(_activeEditor) ?? "";

            var chip = GetMemberValue(_activeEditor, "ProgrammableChip")
                       ?? GetMemberValue(_activeEditor, "Chip");
            if (chip != null)
            {
                var displayName = GetMemberValue(chip, "DisplayName")?.ToString();
                if (!string.IsNullOrEmpty(displayName))
                {
                    ctx.ChipName = displayName;
                }

                var errorLineObj = GetMemberValue(chip, "ErrorLineNumber")
                                   ?? GetMemberValue(chip, "ErrorLine");
                if (errorLineObj is int lineIdx)
                {
                    ctx.ErrorLine = lineIdx;
                }

                var errorMsg = GetMemberValue(chip, "ErrorMessage")?.ToString();
                if (!string.IsNullOrEmpty(errorMsg))
                {
                    ctx.ErrorMessage = errorMsg;
                }

                ReadPins(chip, ctx.Pins);
                ReadNetworkDevices(chip, ctx.NetworkDevices);
            }

            return ctx;
        }

        public static bool ApplyCode(string newCode)
        {
            if (_activeEditor == null)
            {
                _log?.LogWarning("Cannot apply code: no active IC10 editor instance.");
                return false;
            }

            var current = ReadEditorCode(_activeEditor);
            if (current != null)
            {
                UndoStack.Push(current);
            }

            if (WriteEditorCode(_activeEditor, newCode))
            {
                return true;
            }

            _log?.LogWarning("Failed to write proposed code to InputSourceCode via reflection.");
            LogEditorMembersOnce(_activeEditor);
            return false;
        }

        public static bool UndoApply()
        {
            if (_activeEditor == null || UndoStack.Count == 0)
            {
                return false;
            }

            var previous = UndoStack.Pop();
            return WriteEditorCode(_activeEditor, previous);
        }

        private static void LogEditorMembersOnce(object editor)
        {
            if (_loggedEditorMembers || editor == null) return;
            _loggedEditorMembers = true;
            LogDeclaredMembers(editor.GetType(), "Editor");
        }

        private static string ReadEditorCode(object editor)
        {
            var inputField = GetMemberValue(editor, "InputField")
                             ?? GetMemberValue(editor, "SourceCodeInput");
            if (inputField != null)
            {
                var text = GetMemberValue(inputField, "text");
                if (text is string s) return s;
            }

            var direct = GetMemberValue(editor, "InputString")
                         ?? GetMemberValue(editor, "SourceCode");
            if (direct is string ds) return ds;

            LogEditorMembersOnce(editor);
            return null;
        }

        private static bool WriteEditorCode(object editor, string code)
        {
            var inputField = GetMemberValue(editor, "InputField")
                             ?? GetMemberValue(editor, "SourceCodeInput");
            if (inputField != null && SetMemberValue(inputField, "text", code))
            {
                return true;
            }

            return SetMemberValue(editor, "InputString", code)
                   || SetMemberValue(editor, "SourceCode", code);
        }

        private static void ReadPins(object chip, List<PinInfo> target)
        {
            var devicesObj = GetMemberValue(chip, "Devices")
                             ?? GetMemberValue(chip, "DevicePins");
            if (devicesObj is Array arr)
            {
                for (int i = 0; i < arr.Length && i < 6; i++)
                {
                    var dev = arr.GetValue(i);
                    if (dev == null) continue;
                    target.Add(new PinInfo
                    {
                        Pin = $"d{i}",
                        Name = GetMemberValue(dev, "DisplayName")?.ToString() ?? "",
                        PrefabName = GetMemberValue(dev, "PrefabName")?.ToString() ?? "",
                        PrefabHash = GetMemberValue(dev, "PrefabHash") is int h ? h : 0
                    });
                }
            }
        }

        private static void ReadNetworkDevices(object chip, List<NetworkDeviceInfo> target)
        {
            var housing = GetMemberValue(chip, "CircuitHousing")
                          ?? GetMemberValue(chip, "ParentSlot");
            if (housing == null) return;

            var parentObj = GetMemberValue(housing, "Parent") ?? housing;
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

        private static bool SetMemberValue(object instance, string name, object value)
        {
            if (instance == null) return false;
            var type = instance.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.CanWrite)
            {
                prop.SetValue(instance, value, null);
                return true;
            }

            var field = type.GetField(name, flags);
            if (field != null)
            {
                field.SetValue(instance, value);
                return true;
            }

            return false;
        }
    }
}
