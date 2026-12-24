using System;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;

namespace StationeersAiMod
{
    /// <summary>
    /// Hooks Stationeers' IC10 editor (InputSourceCode) open/close events with Harmony and
    /// uses defensive reflection to read/write script text and connected chip metadata.
    /// Verify field/property names against your installed Assembly-CSharp.dll if game updates change them.
    /// </summary>
    public static class GameContextBridge
    {
        private static readonly Stack<string> UndoStack = new Stack<string>();
        private static object _activeEditor;
        private static ManualLogSource _log;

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
                return;
            }

            TryPatchPostfix(harmony, editorType, new[] { "ShowInputPanel", "Open", "Initialize" }, nameof(OnEditorOpenPostfix));
            TryPatchPostfix(harmony, editorType, new[] { "Close", "Cancel", "Submit", "HideInputPanel" }, nameof(OnEditorClosePostfix));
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
            return direct as string;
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
