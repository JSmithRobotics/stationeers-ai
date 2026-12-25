using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Serialization;
using Assets.Scripts.UI;
using BepInEx.Logging;
using HarmonyLib;
using ImGuiNET;
using UI.ImGuiUi;
using UI.ImGuiUi.ImGuiWindows;
using UnityEngine;

namespace StationeersAiMod
{
    public class AiPanelUi : MonoBehaviour
    {
        private const string SessionId = "default";
        private const float BaseReferenceFontPx = 22f;
        private const float BaseWindowWidth = 600f;
        private const float BaseWindowHeight = 740f;
        private const float MinFontMultiplier = 0.6f;
        private const float MaxFontMultiplier = 2.5f;
        private const float FontMultiplierStep = 0.1f;

        // Stationeers industrial dark-slate & amber-orange palette
        private static readonly Vector4 ColWindowBg = new Vector4(0.08f, 0.10f, 0.13f, 0.96f);
        private static readonly Vector4 ColTitleBg = new Vector4(0.12f, 0.15f, 0.20f, 0.98f);
        private static readonly Vector4 ColTitleBgActive = new Vector4(0.15f, 0.19f, 0.25f, 0.99f);
        private static readonly Vector4 ColOrange = new Vector4(0.96f, 0.51f, 0.14f, 1.00f);
        private static readonly Vector4 ColOrangeHover = new Vector4(1.00f, 0.59f, 0.22f, 1.00f);
        private static readonly Vector4 ColOrangeActive = new Vector4(0.84f, 0.41f, 0.09f, 1.00f);
        private static readonly Vector4 ColOrangeSelection = new Vector4(0.96f, 0.51f, 0.14f, 0.35f);
        private static readonly Vector4 ColText = new Vector4(0.92f, 0.94f, 0.97f, 1.00f);
        private static readonly Vector4 ColTextMuted = new Vector4(0.64f, 0.70f, 0.78f, 1.00f);
        private static readonly Vector4 ColChildBg = new Vector4(0.05f, 0.07f, 0.09f, 0.96f);
        private static readonly Vector4 ColFrameBg = new Vector4(0.10f, 0.12f, 0.16f, 1.00f);
        private static readonly Vector4 ColFrameHover = new Vector4(0.14f, 0.18f, 0.23f, 1.00f);
        private static readonly Vector4 ColFrameActive = new Vector4(0.17f, 0.22f, 0.28f, 1.00f);
        private static readonly Vector4 ColButton = new Vector4(0.16f, 0.20f, 0.26f, 1.00f);
        private static readonly Vector4 ColBorder = new Vector4(0.32f, 0.39f, 0.48f, 0.90f);
        private static readonly Vector4 ColSeparator = new Vector4(0.96f, 0.51f, 0.14f, 0.55f);
        private static readonly Vector4 ColScrollBg = new Vector4(0.06f, 0.08f, 0.10f, 0.85f);
        private static readonly Vector4 ColScrollGrab = new Vector4(0.26f, 0.32f, 0.40f, 1.00f);
        private static readonly Vector4 ColPopupBg = new Vector4(0.09f, 0.11f, 0.15f, 0.98f);
        private static readonly Vector4 ColHeader = new Vector4(0.18f, 0.23f, 0.30f, 1.00f);
        private static readonly Vector4 ColStatusOk = new Vector4(0.30f, 0.86f, 0.48f, 1.00f);
        private static readonly Vector4 ColStatusErr = new Vector4(0.92f, 0.32f, 0.32f, 1.00f);
        private static bool _blockingUguiClicks;

        private bool _busy;
        private bool _companionReady;
        private bool _autoSyncedPedia;
        private bool _syncingPedia;
        private bool _fetchedModels;
        private bool _loggedScaleMetrics;
        private readonly List<string> _availableModels = new List<string>();
        private string _statusText = "Checking...";
        private string _promptText = "";
        private string _proposedCode = "";
        private bool _scrollChatToBottom;
        private float _nextHealthCheck;
        private readonly List<ChatMessageEntry> _messages = new List<ChatMessageEntry>();
        private CompanionClient _client;
        private AiImGuiWindow _window;

        private struct ChatMessageEntry
        {
            public string Role;
            public string Text;
        }

        private struct ChromeStyleState
        {
            public bool Applied;
            public int PushedColors;
            public int PushedVars;
        }

        public static void ApplyHarmonyPatches(Harmony harmony, ManualLogSource log)
        {
            try
            {
                var drawMethod = AccessTools.Method(typeof(UI.ImGuiUi.ImGuiWindows.ImGuiWindow), nameof(UI.ImGuiUi.ImGuiWindows.ImGuiWindow.Draw));
                if (drawMethod == null) return;

                var prefix = typeof(AiPanelUi).GetMethod(nameof(OnImGuiWindowDrawPrefix), BindingFlags.Static | BindingFlags.NonPublic);
                var postfix = typeof(AiPanelUi).GetMethod(nameof(OnImGuiWindowDrawPostfix), BindingFlags.Static | BindingFlags.NonPublic);
                harmony.Patch(drawMethod, prefix: new HarmonyMethod(prefix), postfix: new HarmonyMethod(postfix));
            }
            catch (Exception e)
            {
                log?.LogWarning($"Could not patch ImGuiWindow.Draw for outer chrome styling: {e.Message}");
            }
        }

        private static void OnImGuiWindowDrawPrefix(UI.ImGuiUi.ImGuiWindows.ImGuiWindow __instance, out ChromeStyleState __state)
        {
            __state = default;
            if (!(__instance is AiImGuiWindow)) return;

            float scale = ComputeEffectiveScale();
            int colors = 0;
            int vars = 0;

            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 2f); vars++;
            ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 1.5f); vars++;
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(10f * scale, 10f * scale)); vars++;

            ImGui.PushStyleColor(ImGuiCol.WindowBg, ColWindowBg); colors++;
            ImGui.PushStyleColor(ImGuiCol.TitleBg, ColTitleBg); colors++;
            ImGui.PushStyleColor(ImGuiCol.TitleBgActive, ColTitleBgActive); colors++;
            ImGui.PushStyleColor(ImGuiCol.TitleBgCollapsed, ColTitleBg); colors++;
            ImGui.PushStyleColor(ImGuiCol.Border, ColBorder); colors++;
            ImGui.PushStyleColor(ImGuiCol.ResizeGrip, ColScrollGrab); colors++;
            ImGui.PushStyleColor(ImGuiCol.ResizeGripHovered, ColOrangeHover); colors++;
            ImGui.PushStyleColor(ImGuiCol.ResizeGripActive, ColOrangeActive); colors++;
            ImGui.PushStyleColor(ImGuiCol.ScrollbarBg, ColScrollBg); colors++;
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrab, ColScrollGrab); colors++;
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabHovered, ColOrangeHover); colors++;
            ImGui.PushStyleColor(ImGuiCol.ScrollbarGrabActive, ColOrangeActive); colors++;
            ImGui.PushStyleColor(ImGuiCol.TextSelectedBg, ColOrangeSelection); colors++;
            ImGui.PushStyleColor(ImGuiCol.PopupBg, ColPopupBg); colors++;
            ImGui.PushStyleColor(ImGuiCol.Header, ColHeader); colors++;
            ImGui.PushStyleColor(ImGuiCol.HeaderHovered, ColOrangeHover); colors++;
            ImGui.PushStyleColor(ImGuiCol.HeaderActive, ColOrangeActive); colors++;

            __state = new ChromeStyleState
            {
                Applied = true,
                PushedColors = colors,
                PushedVars = vars
            };
        }

        private static void OnImGuiWindowDrawPostfix(ChromeStyleState __state)
        {
            if (!__state.Applied) return;
            if (__state.PushedColors > 0) ImGui.PopStyleColor(__state.PushedColors);
            if (__state.PushedVars > 0) ImGui.PopStyleVar(__state.PushedVars);

            // Prevent mouse clicks on this ImGui window (or its popups/dropdowns) from
            // passing through to underlying UGUI windows like the IC10 editor.
            try
            {
                bool shouldBlock = ImGui.GetIO().WantCaptureMouse;
                UpdateUguiClickBlock(shouldBlock);
            }
            catch
            {
            }
        }

        private static void UpdateUguiClickBlock(bool block)
        {
            if (_blockingUguiClicks == block) return;
            _blockingUguiClicks = block;
            try
            {
                ImGuiManager.SetBlockUguiClicks(block);
            }
            catch
            {
            }
        }

        private sealed class AiImGuiWindow : UI.ImGuiUi.ImGuiWindows.ImGuiWindow
        {
            private readonly AiPanelUi _owner;
            private float _lastAppliedUiScale = -1f;

            public AiImGuiWindow(AiPanelUi owner, Vector2 initialSize)
                : base("STATIONEERS AI // IC10", initialSize)
            {
                _owner = owner;
            }

            public override ImGuiWindowFlags Flags =>
                ImGuiWindowFlags.NoCollapse |
                ImGuiWindowFlags.NoScrollbar |
                ImGuiWindowFlags.NoScrollWithMouse;

            public override bool MouseControlMode => true;
            public override bool CaptureKeyInput => true;

            public override void OnOpen()
            {
                _owner._nextHealthCheck = 0f;
            }

            public override void OnClose()
            {
                UpdateUguiClickBlock(false);
            }

            public override void DrawContent()
            {
                _owner.DrawImGuiContent(ref _lastAppliedUiScale);
            }
        }

        private void Awake()
        {
            _client = new CompanionClient(() => Plugin.CompanionUrl.Value);
            float initialScale = ComputeEffectiveScale();
            var initialSize = ComputeDefaultWindowSize(initialScale);
            _window = new AiImGuiWindow(this, initialSize);

            GameContextBridge.EditorOpened += OnEditorOpened;
            GameContextBridge.EditorClosed += OnEditorClosed;
            Plugin.Log?.LogInfo($"AiPanelUi initialized (native ImGui, toggle key: {Plugin.ToggleKey.Value}).");
        }

        private void OnDestroy()
        {
            GameContextBridge.EditorOpened -= OnEditorOpened;
            GameContextBridge.EditorClosed -= OnEditorClosed;
            UpdateUguiClickBlock(false);
            if (_window != null && _window.IsShowing)
            {
                ImGuiWindowManager.Close(_window);
            }
        }

        private void OnEditorOpened() => SetVisible(true);
        private void OnEditorClosed() => SetVisible(false);

        private void SetVisible(bool visible)
        {
            if (_window == null) return;
            if (visible && !_window.IsShowing)
            {
                ImGuiWindowManager.Open(_window);
            }
            else if (!visible && _window.IsShowing)
            {
                ImGuiWindowManager.Close(_window);
            }
        }

        private void Update()
        {
            if (Input.GetKeyDown(Plugin.ToggleKey.Value))
            {
                SetVisible(_window == null || !_window.IsShowing);
            }

            if (_window != null && _window.IsShowing && Time.unscaledTime >= _nextHealthCheck)
            {
                _nextHealthCheck = Time.unscaledTime + 10f;
                StartCoroutine(_client.CheckHealth((resp, err) =>
                {
                    if (resp != null && resp.Status == "ok")
                    {
                        _companionReady = true;
                        _statusText = $"sim: {resp.Simulator} | agy: {resp.Antigravity} | pedia: {resp.StationpediaCount}";
                        if (!_autoSyncedPedia && !_syncingPedia && resp.StationpediaCount == 0)
                        {
                            _autoSyncedPedia = true;
                            SyncPedia();
                        }
                        if (!_fetchedModels)
                        {
                            _fetchedModels = true;
                            FetchModels();
                        }
                    }
                    else
                    {
                        _companionReady = false;
                        _statusText = $"offline ({err})";
                    }
                }));
            }
        }

        /// <summary>
        /// Mirrors Assets.Scripts.CameraController.SetHudScale:
        /// maps Settings.CurrentData.HUDScale [20..140] to CanvasScaler referenceResolution.y [2304..768].
        /// </summary>
        private static float ComputeStationeersUiScale()
        {
            float hudScale = 100f;
            try
            {
                if (Settings.CurrentData != null && Settings.CurrentData.HUDScale > 0)
                {
                    hudScale = Mathf.Clamp(Settings.CurrentData.HUDScale, 20f, 140f);
                }
            }
            catch
            {
                hudScale = 100f;
            }

            float refHeight = 2304f + (768f - 2304f) * ((hudScale - 20f) / 120f);
            float screenHeight = Mathf.Max(480f, Screen.height);
            return screenHeight / refHeight;
        }

        private static float GetFontMultiplier()
        {
            if (Plugin.FontScaleMultiplier == null) return 1.0f;
            return Mathf.Clamp(Plugin.FontScaleMultiplier.Value, MinFontMultiplier, MaxFontMultiplier);
        }

        private static void AdjustFontMultiplier(float delta)
        {
            if (Plugin.FontScaleMultiplier == null) return;
            float next = Mathf.Clamp(GetFontMultiplier() + delta, MinFontMultiplier, MaxFontMultiplier);
            Plugin.FontScaleMultiplier.Value = (float)Math.Round(next, 2);
        }

        private static float ComputeEffectiveScale()
        {
            return ComputeStationeersUiScale() * GetFontMultiplier();
        }

        private static Vector2 ComputeDefaultWindowSize(float uiScale)
        {
            float maxW = Mathf.Max(380f, Screen.width * 0.85f);
            float maxH = Mathf.Max(400f, Screen.height * 0.85f);
            return new Vector2(
                Mathf.Clamp(BaseWindowWidth * uiScale, 380f, maxW),
                Mathf.Clamp(BaseWindowHeight * uiScale, 420f, maxH)
            );
        }

        private static bool TryGetConsoleMonospaceFont(out ImFontPtr monoFont)
        {
            monoFont = default;
            try
            {
                var fonts = ImGui.GetIO().Fonts.Fonts;
                if (fonts.Size > 1)
                {
                    monoFont = ImguiHelper.GetFont(1);
                    return true;
                }
            }
            catch
            {
            }
            return false;
        }

        private void DrawImGuiContent(ref float lastAppliedUiScale)
        {
            float uiScale = ComputeStationeersUiScale();
            float userMult = GetFontMultiplier();
            float effectiveScale = uiScale * userMult;

            // Measure the exact 1.0x rendered font height (accounts for FontSize, Font.Scale, and io.FontGlobalScale)
            ImGui.SetWindowFontScale(1f);
            float baseRenderedFontPx = ImGui.GetFontSize();
            if (baseRenderedFontPx < 1f) baseRenderedFontPx = 16f;

            float targetFontPx = Mathf.Clamp(BaseReferenceFontPx * effectiveScale, 12f, 72f);
            float fontScale = Mathf.Clamp(targetFontPx / baseRenderedFontPx, 0.5f, 4.5f);

            if (!_loggedScaleMetrics)
            {
                _loggedScaleMetrics = true;
                int hudVal = Settings.CurrentData != null ? Settings.CurrentData.HUDScale : -1;
                Plugin.Log?.LogInfo(
                    $"AiPanelUi scale metrics: HUDScale={hudVal}, Screen={Screen.width}x{Screen.height}, " +
                    $"uiScale={uiScale:F2}, mult={userMult:F2}, baseFontPx={baseRenderedFontPx:F1}, " +
                    $"targetFontPx={targetFontPx:F1}, fontScale={fontScale:F2}");
            }

            // Keep window size proportional if the user changes HUDScale or clicks +/- font buttons
            if (lastAppliedUiScale > 0f && Mathf.Abs(effectiveScale - lastAppliedUiScale) > 0.02f)
            {
                float ratio = effectiveScale / lastAppliedUiScale;
                var curSize = ImGui.GetWindowSize();
                var maxW = Mathf.Max(380f, Screen.width * 0.92f);
                var maxH = Mathf.Max(420f, Screen.height * 0.92f);
                ImGui.SetWindowSize(new Vector2(
                    Mathf.Clamp(curSize.x * ratio, 380f, maxW),
                    Mathf.Clamp(curSize.y * ratio, 420f, maxH)
                ));
            }
            lastAppliedUiScale = effectiveScale;

            int pushedColors = 0;
            int pushedVars = 0;

            try
            {
                ImGui.SetWindowFontScale(fontScale);

                ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, 2f); pushedVars++;
                ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, 2f); pushedVars++;
                ImGui.PushStyleVar(ImGuiStyleVar.ScrollbarRounding, 2f); pushedVars++;
                ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 1f); pushedVars++;
                ImGui.PushStyleVar(ImGuiStyleVar.ChildBorderSize, 1f); pushedVars++;
                ImGui.PushStyleVar(ImGuiStyleVar.FramePadding, new Vector2(8f * effectiveScale, 5f * effectiveScale)); pushedVars++;
                ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(7f * effectiveScale, 6f * effectiveScale)); pushedVars++;

                ImGui.PushStyleColor(ImGuiCol.Text, ColText); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.ChildBg, ColChildBg); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.FrameBg, ColFrameBg); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, ColFrameHover); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.FrameBgActive, ColFrameActive); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.Button, ColButton); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.ButtonHovered, ColOrangeHover); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.ButtonActive, ColOrangeActive); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.Border, ColBorder); pushedColors++;
                ImGui.PushStyleColor(ImGuiCol.Separator, ColSeparator); pushedColors++;

                // --- Status Header ---
                ImGui.TextColored(_companionReady ? ColStatusOk : ColStatusErr, _companionReady ? "[ONLINE]" : "[OFFLINE]");
                ImGui.SameLine();
                ImGui.TextColored(ColTextMuted, _statusText);

                // --- Model Dropdown & Font Size Toolbar ---
                string currentModelValue = Plugin.Model.Value ?? "";
                string currentModelLabel = string.IsNullOrEmpty(currentModelValue) ? "default" : currentModelValue;
                ImGui.TextColored(ColOrange, "MODEL");
                ImGui.SameLine();

                float availW = ImGui.GetContentRegionAvail().x;
                float comboW = Mathf.Clamp(220f * effectiveScale, 130f, Mathf.Max(130f, availW * 0.50f));
                ImGui.SetNextItemWidth(comboW);
                if (ImGui.BeginCombo("##modelSelect", currentModelLabel))
                {
                    if (_availableModels.Count == 0 && _companionReady)
                    {
                        FetchModels();
                    }

                    bool defaultSelected = string.IsNullOrEmpty(currentModelValue);
                    if (ImGui.Selectable("default", defaultSelected))
                    {
                        Plugin.Model.Value = "";
                    }

                    for (int i = 0; i < _availableModels.Count; i++)
                    {
                        string m = _availableModels[i];
                        if (string.IsNullOrWhiteSpace(m)) continue;
                        bool isSelected = string.Equals(m, currentModelValue, StringComparison.Ordinal);
                        if (ImGui.Selectable(m, isSelected))
                        {
                            Plugin.Model.Value = m;
                        }
                    }
                    ImGui.EndCombo();
                }

                ImGui.SameLine();
                ImGui.TextColored(ColTextMuted, "|");
                ImGui.SameLine();
                ImGui.TextColored(ColOrange, "FONT");
                ImGui.SameLine();

                bool canShrink = userMult > MinFontMultiplier + 0.001f;
                if (!canShrink) ImGui.BeginDisabled(true);
                if (ImGui.Button("-##fontDown"))
                {
                    AdjustFontMultiplier(-FontMultiplierStep);
                }
                if (!canShrink) ImGui.EndDisabled();

                ImGui.SameLine();
                ImGui.TextUnformatted($"{Mathf.RoundToInt(userMult * 100f)}%");
                ImGui.SameLine();

                bool canGrow = userMult < MaxFontMultiplier - 0.001f;
                if (!canGrow) ImGui.BeginDisabled(true);
                if (ImGui.Button("+##fontUp"))
                {
                    AdjustFontMultiplier(FontMultiplierStep);
                }
                if (!canGrow) ImGui.EndDisabled();

                ImGui.Separator();

                // Compute responsive vertical layout based on current font/frame metrics
                float lineH = ImGui.GetTextLineHeightWithSpacing();
                float frameH = ImGui.GetFrameHeightWithSpacing();
                bool hasCode = !string.IsNullOrEmpty(_proposedCode);

                float promptHeight = Mathf.Max(lineH * 3.4f, 64f * effectiveScale);
                float codeBlockHeight = hasCode ? Mathf.Max(lineH * 8.5f, 130f * effectiveScale) : 0f;
                float codeReserve = hasCode ? (lineH + codeBlockHeight + frameH + 10f * effectiveScale) : 0f;
                float bottomReserve = codeReserve + lineH + promptHeight + frameH + 14f * effectiveScale;

                float availY = ImGui.GetContentRegionAvail().y;
                float chatHeight = Mathf.Max(lineH * 5f, availY - bottomReserve);

                // --- Chat Transcript ---
                if (ImGui.BeginChild("##aiChatScroll", new Vector2(0f, chatHeight), true))
                {
                    if (_messages.Count == 0)
                    {
                        ImGui.TextColored(ColTextMuted, "Open an IC10 editor or press F8. Ask for a script, bug fix, or device lookup.");
                    }
                    else
                    {
                        for (int i = 0; i < _messages.Count; i++)
                        {
                            var entry = _messages[i];
                            DrawChatEntry(entry);
                            if (i < _messages.Count - 1)
                            {
                                ImGui.Spacing();
                            }
                        }
                    }

                    if (_scrollChatToBottom)
                    {
                        ImGui.SetScrollHereY(1.0f);
                        _scrollChatToBottom = false;
                    }
                }
                ImGui.EndChild();

                // --- Proposed IC10 Script ---
                if (hasCode)
                {
                    int lines = _proposedCode.Split('\n').Length;
                    ImGui.TextColored(ColOrange, $"PROPOSED IC10 ({lines}/128 LINES)");

                    bool pushedMono = false;
                    if (TryGetConsoleMonospaceFont(out var monoFont))
                    {
                        ImGui.PushFont(monoFont);
                        pushedMono = true;
                    }

                    try
                    {
                        string codeCopy = _proposedCode;
                        ImGui.InputTextMultiline(
                            "##proposedCode",
                            ref codeCopy,
                            16384,
                            new Vector2(-1f, codeBlockHeight),
                            ImGuiInputTextFlags.ReadOnly
                        );
                    }
                    finally
                    {
                        if (pushedMono) ImGui.PopFont();
                    }

                    // Primary orange Apply button
                    ImGui.PushStyleColor(ImGuiCol.Button, ColOrange);
                    if (ImGui.Button("Apply to Editor"))
                    {
                        if (GameContextBridge.ApplyCode(_proposedCode))
                        {
                            AddMessage("mod", "Applied proposed script to editor.");
                        }
                        else
                        {
                            AddMessage("mod", "Failed to apply script (open the IC10 editor first).");
                        }
                    }
                    ImGui.PopStyleColor();

                    ImGui.SameLine();
                    bool canUndo = GameContextBridge.CanUndo;
                    if (!canUndo) ImGui.BeginDisabled(true);
                    if (ImGui.Button("Undo"))
                    {
                        if (GameContextBridge.UndoApply())
                        {
                            AddMessage("mod", "Restored previous script.");
                        }
                    }
                    if (!canUndo) ImGui.EndDisabled();
                }

                // --- Prompt Input ---
                ImGui.TextColored(ColOrange, "PROMPT");
                ImGui.SameLine();
                ImGui.TextColored(ColTextMuted, "(Ctrl+Enter to send)");

                ImGui.InputTextMultiline(
                    "##aiPromptInput",
                    ref _promptText,
                    8192,
                    new Vector2(-1f, promptHeight)
                );

                bool ctrlEnter = ImGui.IsItemFocused()
                    && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                    && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter));

                if (ctrlEnter && !_busy && !string.IsNullOrWhiteSpace(_promptText))
                {
                    string toSend = _promptText.Trim();
                    _promptText = "";
                    SendPrompt(toSend);
                }

                // --- Action Bar ---
                bool canSend = !_busy && !string.IsNullOrWhiteSpace(_promptText);
                if (!canSend) ImGui.BeginDisabled(true);
                ImGui.PushStyleColor(ImGuiCol.Button, ColOrange);
                if (ImGui.Button(_busy ? "Thinking..." : "Send"))
                {
                    string toSend = _promptText.Trim();
                    _promptText = "";
                    SendPrompt(toSend);
                }
                ImGui.PopStyleColor();
                if (!canSend) ImGui.EndDisabled();

                ImGui.SameLine();
                bool canTest = !_busy && _companionReady;
                if (!canTest) ImGui.BeginDisabled(true);
                if (ImGui.Button("Test"))
                {
                    RunQuickTest();
                }
                if (!canTest) ImGui.EndDisabled();

                ImGui.SameLine();
                bool canSync = !_syncingPedia && _companionReady;
                if (!canSync) ImGui.BeginDisabled(true);
                if (ImGui.Button(_syncingPedia ? "Syncing..." : "Sync Pedia"))
                {
                    SyncPedia();
                }
                if (!canSync) ImGui.EndDisabled();

                ImGui.SameLine();
                bool canReset = !_busy;
                if (!canReset) ImGui.BeginDisabled(true);
                if (ImGui.Button("Reset"))
                {
                    ResetChat();
                }
                if (!canReset) ImGui.EndDisabled();
            }
            finally
            {
                if (pushedColors > 0) ImGui.PopStyleColor(pushedColors);
                if (pushedVars > 0) ImGui.PopStyleVar(pushedVars);
                ImGui.SetWindowFontScale(1f);
            }
        }

        private static void DrawChatEntry(ChatMessageEntry entry)
        {
            Vector4 labelColor;
            string prefix;
            Vector4 bodyColor = ColText;

            switch (entry.Role)
            {
                case "user":
                    labelColor = new Vector4(0.45f, 0.78f, 0.96f, 1.00f);
                    prefix = "YOU";
                    break;
                case "ai":
                    labelColor = ColOrange;
                    prefix = "AI";
                    break;
                case "tool":
                    labelColor = new Vector4(0.95f, 0.74f, 0.30f, 1.00f);
                    prefix = "TOOL";
                    bodyColor = ColTextMuted;
                    break;
                case "sim":
                    labelColor = ColStatusOk;
                    prefix = "SIM";
                    break;
                case "error":
                    labelColor = ColStatusErr;
                    prefix = "ERROR";
                    bodyColor = ColStatusErr;
                    break;
                default:
                    labelColor = ColStatusOk;
                    prefix = "MOD";
                    bodyColor = ColTextMuted;
                    break;
            }

            ImGui.TextColored(labelColor, $"[{prefix}]");
            ImGui.SameLine();
            ImGui.PushStyleColor(ImGuiCol.Text, bodyColor);
            ImGui.TextWrapped(entry.Text ?? "");
            ImGui.PopStyleColor();
        }

        private void AddMessage(string role, string text)
        {
            _messages.Add(new ChatMessageEntry { Role = role, Text = text });
            _scrollChatToBottom = true;
        }

        private void SendPrompt(string prompt)
        {
            _busy = true;
            AddMessage("user", prompt);
            var ctx = GameContextBridge.CaptureContext();

            StartCoroutine(_client.SendChat(new ChatRequest
            {
                SessionId = SessionId,
                Prompt = prompt,
                Model = string.IsNullOrEmpty(Plugin.Model.Value) ? null : Plugin.Model.Value,
                Context = ctx
            }, (resp, err) =>
            {
                _busy = false;
                if (err != null)
                {
                    AddMessage("error", err);
                    return;
                }

                if (resp.ToolCalls != null)
                {
                    foreach (var tc in resp.ToolCalls)
                    {
                        AddMessage("tool", $"{tc.Name}: {tc.Summary}");
                    }
                }
                AddMessage("ai", resp.Reply);
                if (!string.IsNullOrEmpty(resp.ProposedCode))
                {
                    _proposedCode = resp.ProposedCode;
                }
            }));
        }

        private void FetchModels()
        {
            StartCoroutine(_client.GetModels((resp, err) =>
            {
                if (err != null || resp == null)
                {
                    _fetchedModels = false;
                    return;
                }
                _availableModels.Clear();
                if (resp.Models != null)
                {
                    foreach (var m in resp.Models)
                    {
                        if (!string.IsNullOrWhiteSpace(m) && !_availableModels.Contains(m))
                        {
                            _availableModels.Add(m);
                        }
                    }
                }
            }));
        }

        private void RunQuickTest()
        {
            var ctx = GameContextBridge.CaptureContext();
            var code = !string.IsNullOrWhiteSpace(ctx.Code) ? ctx.Code : _proposedCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                AddMessage("sim", "No IC10 code in editor or proposal to test.");
                return;
            }

            StartCoroutine(_client.Simulate(new SimulationRequest { Code = code, MaxTicks = 1 }, (resp, err) =>
            {
                if (err != null)
                {
                    AddMessage("error", $"Sim request failed: {err}");
                    return;
                }

                if (resp.Ok)
                {
                    AddMessage("sim", $"OK (ticks={resp.TicksExecuted}, ops={resp.OpsExecuted})");
                }
                else if (resp.ValidationErrors != null && resp.ValidationErrors.Count > 0)
                {
                    AddMessage("error", $"Limit error: {string.Join("; ", resp.ValidationErrors)}");
                }
                else if (resp.RuntimeError != null)
                {
                    AddMessage("error", $"Line {resp.RuntimeError.Line}: {resp.RuntimeError.Message}");
                }
                else
                {
                    AddMessage("error", "Simulation failed.");
                }
            }));
        }

        private void SyncPedia()
        {
            _syncingPedia = true;
            var dump = StationpediaExporter.Export(Plugin.Log);
            StartCoroutine(_client.SyncStationpedia(dump, (resp, err) =>
            {
                _syncingPedia = false;
                if (err != null)
                {
                    AddMessage("error", $"Stationpedia sync failed: {err}");
                    return;
                }
                AddMessage("mod", $"Synced {resp.Imported} Stationpedia entities (v{resp.GameVersion}).");
            }));
        }

        private void ResetChat()
        {
            _messages.Clear();
            _proposedCode = "";
            StartCoroutine(_client.ResetSession(SessionId, (ok, err) =>
            {
                if (ok) AddMessage("mod", "Session reset.");
                else AddMessage("error", $"Reset failed: {err}");
            }));
        }
    }
}
