using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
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
        private static readonly Vector4 ColStatusWarn = new Vector4(0.95f, 0.74f, 0.28f, 1.00f);
        private static readonly Vector4 ColStatusErr = new Vector4(0.92f, 0.32f, 0.32f, 1.00f);
        private static readonly string[] SpinnerFrames = { "|", "/", "-", "\\" };
        private static bool _blockingUguiClicks;

        private bool _busy;
        private float _thinkingStartTime;
        private Coroutine _activeChatCoroutine;
        private int _activeChatToken;
        private GameContext _cachedContext;
        private bool _cachedEditorOpen;
        private float _nextContextRefresh;
        private bool _companionReady;
        private int _lastAutoSyncedCount = -1;
        private bool _syncingPedia;
        private bool _fetchedModels;
        private bool _fetchedUsage;
        private bool _fetchingUsage;
        private bool _showLibrary;
        private bool _searchingLibrary;
        private string _libraryQuery = "";
        private readonly List<LibraryScriptItem> _libraryResults = new List<LibraryScriptItem>();
        private int _libraryTotal;
        private string _libraryError;
        private bool _loggedScaleMetrics;
        private readonly List<string> _availableModels = new List<string>();
        private UsageResponse _usage;
        private string _usageError;
        private long _sessionTokens;
        private long _lastTurnTokens;
        private string _statusText = "Checking...";
        private string _promptText = "";
        private float _promptWrapWidth = 400f;
        private bool _clearPromptPending;
        private ImGuiInputTextCallback _promptInputCallback;
        private readonly List<ProposedScript> _proposedScripts = new List<ProposedScript>();
        private int _selectedScriptIndex;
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

        private static void OnImGuiWindowDrawPostfix(UI.ImGuiUi.ImGuiWindows.ImGuiWindow __instance, ChromeStyleState __state)
        {
            if (!__state.Applied) return;
            if (__state.PushedColors > 0) ImGui.PopStyleColor(__state.PushedColors);
            if (__state.PushedVars > 0) ImGui.PopStyleVar(__state.PushedVars);

            // Prevent mouse clicks on this ImGui window (or its popups/dropdowns) from
            // passing through to underlying UGUI windows like the IC10 editor.
            // If the user just closed the window via X or Escape on this frame, IsShowing
            // is now false — always release UGUI clicks immediately.
            try
            {
                bool shouldBlock = __instance != null && __instance.IsShowing && ImGui.GetIO().WantCaptureMouse;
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
                _owner._nextContextRefresh = 0f;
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

        private unsafe void Awake()
        {
            _client = new CompanionClient(() => Plugin.CompanionUrl.Value);
            _promptInputCallback = HandlePromptInputCallback;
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
                GameContextBridge.CaptureLookedAtTarget();
                _nextContextRefresh = 0f;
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

            if (_window == null || !_window.IsShowing)
            {
                UpdateUguiClickBlock(false);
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
                        if (!_syncingPedia)
                        {
                            int liveCount = StationpediaExporter.CountLiveEntities();
                            if (liveCount > 0 && resp.StationpediaCount != liveCount && _lastAutoSyncedCount != liveCount)
                            {
                                _lastAutoSyncedCount = liveCount;
                                if (resp.StationpediaCount > 0)
                                {
                                    AddMessage("mod", $"Detected prefab count change ({resp.StationpediaCount} cached vs {liveCount} live); auto-syncing Stationpedia...");
                                }
                                SyncPedia();
                            }
                        }
                        if (!_fetchedModels)
                        {
                            _fetchedModels = true;
                            FetchModels();
                        }
                        if (!_fetchedUsage && !_fetchingUsage)
                        {
                            _fetchedUsage = true;
                            FetchUsage();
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

                // --- Quota & Session Token Usage Strip ---
                DrawUsageStrip();

                // --- Live Editor / Chip Context Strip ---
                DrawContextStrip();

                ImGui.Separator();

                // Compute responsive vertical layout based on current font/frame metrics
                float lineH = ImGui.GetTextLineHeightWithSpacing();
                float frameH = ImGui.GetFrameHeightWithSpacing();
                var activeScript = GetActiveProposedScript();
                bool hasCode = activeScript != null && !string.IsNullOrEmpty(activeScript.Code);
                bool hasMultipleScripts = _proposedScripts.Count > 1;

                float promptHeight = Mathf.Max(lineH * 3.4f, 64f * effectiveScale);
                float libraryHeight = _showLibrary ? Mathf.Max(lineH * 8.0f, 145f * effectiveScale) : 0f;
                float libraryReserve = _showLibrary ? (lineH + frameH + libraryHeight + 10f * effectiveScale) : 0f;
                float codeBlockHeight = hasCode ? Mathf.Max(lineH * 8.5f, 130f * effectiveScale) : 0f;
                float scriptTabsHeight = hasMultipleScripts ? (frameH + 4f * effectiveScale) : 0f;
                float scriptDescHeight = (hasCode && !string.IsNullOrWhiteSpace(activeScript.Description)) ? lineH : 0f;
                float codeReserve = hasCode ? (lineH + scriptTabsHeight + scriptDescHeight + codeBlockHeight + frameH + 10f * effectiveScale) : 0f;
                float bottomReserve = libraryReserve + codeReserve + lineH + promptHeight + frameH + 14f * effectiveScale;

                float availY = ImGui.GetContentRegionAvail().y;
                float chatHeight = Mathf.Max(lineH * 4.5f, availY - bottomReserve);

                // --- Chat Transcript ---
                if (ImGui.BeginChild("##aiChatScroll", new Vector2(0f, chatHeight), true))
                {
                    if (_messages.Count == 0 && !_busy)
                    {
                        ImGui.TextColored(ColTextMuted, "Open an IC10 editor or press F8. Ask for a script, bug fix, multi-chip system, or device lookup.");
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

                        if (_busy)
                        {
                            if (_messages.Count > 0) ImGui.Spacing();
                            float elapsed = Mathf.Max(0f, Time.unscaledTime - _thinkingStartTime);
                            int frameIdx = Mathf.FloorToInt(elapsed * 7f) % SpinnerFrames.Length;
                            int dotCount = (Mathf.FloorToInt(elapsed * 2.5f) % 3) + 1;
                            string dots = new string('.', dotCount);
                            ImGui.TextColored(ColOrange, "[AI]");
                            ImGui.SameLine();
                            ImGui.TextColored(ColStatusWarn, $"[{SpinnerFrames[frameIdx]}] Thinking{dots} ({Mathf.FloorToInt(elapsed)}s)");
                        }
                    }

                    if (_scrollChatToBottom)
                    {
                        ImGui.SetScrollHereY(1.0f);
                        _scrollChatToBottom = false;
                    }
                }
                ImGui.EndChild();

                // --- Collapsible IC10 Script Library Search ---
                if (_showLibrary)
                {
                    DrawLibrarySection(libraryHeight, effectiveScale);
                }

                // --- Proposed IC10 Script(s) ---
                if (hasCode)
                {
                    int lines = activeScript.Code.Split('\n').Length;
                    int totalBytes = Encoding.UTF8.GetByteCount(activeScript.Code.Replace("\r\n", "\n"));
                    bool overLimit = lines > 128 || totalBytes > 4096;
                    string headerLabel = hasMultipleScripts
                        ? $"PROPOSED IC10 ({_selectedScriptIndex + 1}/{_proposedScripts.Count}: {activeScript.Title} - {lines}/128L, {totalBytes}/4096B)"
                        : $"PROPOSED IC10: {activeScript.Title} ({lines}/128L, {totalBytes}/4096B)";
                    ImGui.TextColored(overLimit ? ColStatusErr : ColOrange, headerLabel);

                    if (hasMultipleScripts)
                    {
                        for (int i = 0; i < _proposedScripts.Count; i++)
                        {
                            if (i > 0) ImGui.SameLine();
                            bool isSelected = i == _selectedScriptIndex;
                            if (isSelected) ImGui.PushStyleColor(ImGuiCol.Button, ColOrange);
                            string tabLabel = $"{i + 1}: {_proposedScripts[i].Title}##chipTab{i}";
                            if (ImGui.Button(tabLabel))
                            {
                                _selectedScriptIndex = i;
                                activeScript = _proposedScripts[i];
                            }
                            if (isSelected) ImGui.PopStyleColor();
                        }
                    }

                    if (!string.IsNullOrWhiteSpace(activeScript.Description))
                    {
                        ImGui.TextColored(ColTextMuted, activeScript.Description);
                    }

                    bool pushedMono = false;
                    if (TryGetConsoleMonospaceFont(out var monoFont))
                    {
                        ImGui.PushFont(monoFont);
                        pushedMono = true;
                    }

                    try
                    {
                        string codeCopy = activeScript.Code;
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
                        if (GameContextBridge.ApplyCode(activeScript.Code))
                        {
                            AddMessage("mod", $"Applied '{activeScript.Title}' to editor.");
                        }
                        else
                        {
                            AddMessage("mod", "Failed to apply script (open the IC10 editor first).");
                        }
                    }
                    ImGui.PopStyleColor();

                    ImGui.SameLine();
                    if (ImGui.Button("Save to Library"))
                    {
                        if (GameContextBridge.SaveScriptToLibrary(activeScript.Title, activeScript.Description, activeScript.Code, out var savedName, out var saveErr))
                        {
                            AddMessage("mod", $"Saved '{savedName}' to Stationeers IC10 Library.");
                        }
                        else
                        {
                            AddMessage("error", $"Failed to save '{activeScript.Title}': {saveErr}");
                        }
                    }

                    if (hasMultipleScripts)
                    {
                        ImGui.SameLine();
                        if (ImGui.Button($"Save All ({_proposedScripts.Count}) to Library"))
                        {
                            int savedCount = 0;
                            var failed = new List<string>();
                            for (int i = 0; i < _proposedScripts.Count; i++)
                            {
                                var s = _proposedScripts[i];
                                if (GameContextBridge.SaveScriptToLibrary(s.Title, s.Description, s.Code, out _, out var saveErr))
                                {
                                    savedCount++;
                                }
                                else
                                {
                                    failed.Add($"{s.Title}: {saveErr}");
                                }
                            }
                            if (savedCount > 0)
                            {
                                AddMessage("mod", $"Saved {savedCount}/{_proposedScripts.Count} scripts to Stationeers IC10 Library.");
                            }
                            if (failed.Count > 0)
                            {
                                AddMessage("error", $"Library save errors: {string.Join("; ", failed)}");
                            }
                        }
                    }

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

                    ImGui.SameLine();
                    if (ImGui.Button("Clear##clearProposal"))
                    {
                        _proposedScripts.Clear();
                        _selectedScriptIndex = 0;
                    }
                    if (ImGui.IsItemHovered())
                    {
                        ImGui.SetTooltip("Dismiss proposed script preview (keeps chat history).");
                    }
                }

                // --- Prompt Input ---
                ImGui.TextColored(ColOrange, "PROMPT");
                ImGui.SameLine();
                ImGui.TextColored(ColTextMuted, "(Ctrl+Enter to send)");

                var style = ImGui.GetStyle();
                _promptWrapWidth = Mathf.Max(
                    120f,
                    ImGui.GetContentRegionAvail().x
                    - style.FramePadding.x * 2f
                    - style.ScrollbarSize
                    - 8f * effectiveScale
                );

                ImGui.InputTextMultiline(
                    "##aiPromptInput",
                    ref _promptText,
                    8192,
                    new Vector2(-1f, promptHeight),
                    ImGuiInputTextFlags.CallbackEdit | ImGuiInputTextFlags.CallbackAlways | ImGuiInputTextFlags.NoHorizontalScroll,
                    _promptInputCallback
                );

                bool ctrlEnter = ImGui.IsItemFocused()
                    && (Input.GetKey(KeyCode.LeftControl) || Input.GetKey(KeyCode.RightControl))
                    && (Input.GetKeyDown(KeyCode.Return) || Input.GetKeyDown(KeyCode.KeypadEnter));

                if (ctrlEnter && !_busy && !string.IsNullOrWhiteSpace(_promptText))
                {
                    string toSend = UnwrapSoftBreaks(_promptText, _promptWrapWidth);
                    _promptText = "";
                    _clearPromptPending = true;
                    SendPrompt(toSend);
                }

                // --- Action Bar ---
                bool canSend = !_busy && !string.IsNullOrWhiteSpace(_promptText);
                if (!canSend) ImGui.BeginDisabled(true);
                ImGui.PushStyleColor(ImGuiCol.Button, ColOrange);
                string sendLabel = _busy
                    ? $"Thinking {SpinnerFrames[Mathf.FloorToInt(Mathf.Max(0f, Time.unscaledTime - _thinkingStartTime) * 7f) % SpinnerFrames.Length]}##sendBtn"
                    : "Send##sendBtn";
                if (ImGui.Button(sendLabel))
                {
                    string toSend = UnwrapSoftBreaks(_promptText, _promptWrapWidth);
                    _promptText = "";
                    _clearPromptPending = true;
                    SendPrompt(toSend);
                }
                ImGui.PopStyleColor();
                if (!canSend) ImGui.EndDisabled();

                if (_busy)
                {
                    ImGui.SameLine();
                    ImGui.PushStyleColor(ImGuiCol.Button, ColStatusErr);
                    if (ImGui.Button("Cancel##cancelChat"))
                    {
                        CancelActiveChat();
                    }
                    ImGui.PopStyleColor();
                }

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
                if (_showLibrary) ImGui.PushStyleColor(ImGuiCol.Button, ColOrange);
                if (ImGui.Button("Library"))
                {
                    _showLibrary = !_showLibrary;
                    if (_showLibrary && _companionReady && !_searchingLibrary)
                    {
                        SearchLibraryScripts();
                    }
                }
                if (_showLibrary) ImGui.PopStyleColor();

                ImGui.SameLine();
                bool canReset = !_busy;
                if (!canReset) ImGui.BeginDisabled(true);
                if (ImGui.Button("Clear Chat##resetChat"))
                {
                    ResetChat();
                }
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip("Clear chat history, proposals, and start a fresh AI session.");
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
            _thinkingStartTime = Time.unscaledTime;
            int requestToken = ++_activeChatToken;
            AddMessage("user", prompt);

            GameContext ctx;
            try
            {
                ctx = GameContextBridge.CaptureContext();
                _cachedContext = ctx;
                _cachedEditorOpen = GameContextBridge.IsEditorOpen;
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"CaptureContext failed: {e}");
                AddMessage("error", $"Failed to read editor context: {e.Message}");
                ctx = new GameContext();
            }

            _activeChatCoroutine = StartCoroutine(_client.SendChat(new ChatRequest
            {
                SessionId = SessionId,
                Prompt = prompt,
                Model = string.IsNullOrEmpty(Plugin.Model.Value) ? null : Plugin.Model.Value,
                Context = ctx
            }, (resp, err) =>
            {
                if (requestToken != _activeChatToken)
                {
                    return;
                }
                _activeChatCoroutine = null;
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
                if (resp.ProposedScripts != null && resp.ProposedScripts.Count > 0)
                {
                    if (resp.ProposedScripts.Count == 1 && _proposedScripts.Count > 1)
                    {
                        var incoming = resp.ProposedScripts[0];
                        int existingIdx = _proposedScripts.FindIndex(s =>
                            string.Equals(s.Title, incoming.Title, StringComparison.OrdinalIgnoreCase));
                        if (existingIdx >= 0)
                        {
                            _proposedScripts[existingIdx] = incoming;
                            _selectedScriptIndex = existingIdx;
                        }
                        else
                        {
                            _proposedScripts.Clear();
                            _proposedScripts.Add(incoming);
                            _selectedScriptIndex = 0;
                        }
                    }
                    else
                    {
                        _proposedScripts.Clear();
                        _proposedScripts.AddRange(resp.ProposedScripts);
                        _selectedScriptIndex = 0;
                    }
                }
                else if (!string.IsNullOrEmpty(resp.ProposedCode))
                {
                    _proposedScripts.Clear();
                    _proposedScripts.Add(new ProposedScript
                    {
                        Title = "IC10_Script",
                        Description = "",
                        Code = resp.ProposedCode
                    });
                    _selectedScriptIndex = 0;
                }

                if (resp.Usage != null && resp.Usage.TotalTokens > 0)
                {
                    _lastTurnTokens = resp.Usage.TotalTokens;
                    _sessionTokens += resp.Usage.TotalTokens;
                }

                if (_companionReady && !_fetchingUsage)
                {
                    FetchUsage();
                }
            }));
        }

        private ProposedScript GetActiveProposedScript()
        {
            if (_proposedScripts.Count == 0) return null;
            if (_selectedScriptIndex < 0 || _selectedScriptIndex >= _proposedScripts.Count)
            {
                _selectedScriptIndex = 0;
            }
            return _proposedScripts[_selectedScriptIndex];
        }

        private static string UnwrapSoftBreaks(string text, float wrapWidth)
        {
            if (string.IsNullOrEmpty(text)) return "";
            string normalized = text.Replace("\r\n", "\n");
            if (wrapWidth < 80f) return normalized.Trim();

            var lines = normalized.Split('\n');
            var sb = new StringBuilder(normalized.Length);

            for (int i = 0; i < lines.Length; i++)
            {
                if (i == 0)
                {
                    sb.Append(lines[i]);
                    continue;
                }

                string prev = lines[i - 1];
                string cur = lines[i];

                if (string.IsNullOrWhiteSpace(prev) || string.IsNullOrWhiteSpace(cur))
                {
                    sb.Append('\n').Append(cur);
                    continue;
                }

                int spaceIdx = cur.IndexOfAny(new[] { ' ', '\t' });
                string firstWord = spaceIdx > 0 ? cur.Substring(0, spaceIdx) : cur;
                string candidate = prev + " " + firstWord;

                if (ImGui.CalcTextSize(candidate, true).x > wrapWidth)
                {
                    if (prev.Length > 0 && !char.IsWhiteSpace(prev[prev.Length - 1]))
                    {
                        sb.Append(' ');
                    }
                    sb.Append(cur);
                }
                else
                {
                    sb.Append('\n').Append(cur);
                }
            }

            return sb.ToString().Trim();
        }

        private unsafe int HandlePromptInputCallback(ImGuiInputTextCallbackData* rawData)
        {
            try
            {
                ImGuiInputTextCallbackDataPtr data = rawData;

                if (_clearPromptPending)
                {
                    _clearPromptPending = false;
                    if (data.BufTextLen > 0)
                    {
                        data.DeleteChars(0, data.BufTextLen);
                    }
                    return 0;
                }

                if ((data.EventFlag & ImGuiInputTextFlags.CallbackEdit) == 0)
                {
                    return 0;
                }

                if (data.HasSelection() || _promptWrapWidth < 80f)
                {
                    return 0;
                }

                for (int iter = 0; iter < 64; iter++)
                {
                    string text = data.Text;
                    if (string.IsNullOrEmpty(text)) break;

                    if (!TryFindOverflowBreak(text, _promptWrapWidth, out int charIndex, out bool replaceSpace))
                    {
                        break;
                    }

                    int bytePos = Encoding.UTF8.GetByteCount(text.Substring(0, charIndex));
                    int prevCursor = data.CursorPos;

                    if (replaceSpace)
                    {
                        data.DeleteChars(bytePos, 1);
                        data.InsertChars(bytePos, "\n");
                        data.CursorPos = Mathf.Clamp(prevCursor, 0, data.BufTextLen);
                    }
                    else
                    {
                        data.InsertChars(bytePos, "\n");
                        int nextCursor = prevCursor >= bytePos ? prevCursor + 1 : prevCursor;
                        data.CursorPos = Mathf.Clamp(nextCursor, 0, data.BufTextLen);
                    }
                }
            }
            catch
            {
            }

            return 0;
        }

        private static bool TryFindOverflowBreak(string text, float maxWidth, out int breakCharIndex, out bool replaceSpace)
        {
            breakCharIndex = -1;
            replaceSpace = false;

            int lineStart = 0;
            while (lineStart < text.Length)
            {
                int nl = text.IndexOf('\n', lineStart);
                int lineEnd = nl >= 0 ? nl : text.Length;
                int lineLen = lineEnd - lineStart;

                if (lineLen > 1)
                {
                    string line = text.Substring(lineStart, lineLen);
                    if (ImGui.CalcTextSize(line, true).x > maxWidth)
                    {
                        int lastSpaceInFit = -1;
                        int lastFittingOffset = 1;

                        for (int offset = 1; offset <= lineLen; offset++)
                        {
                            string prefix = text.Substring(lineStart, offset);
                            float w = ImGui.CalcTextSize(prefix, true).x;
                            if (w <= maxWidth)
                            {
                                lastFittingOffset = offset;
                                char c = text[lineStart + offset - 1];
                                if (c == ' ' || c == '\t')
                                {
                                    lastSpaceInFit = lineStart + offset - 1;
                                }
                            }
                            else
                            {
                                break;
                            }
                        }

                        if (lastSpaceInFit > lineStart)
                        {
                            breakCharIndex = lastSpaceInFit;
                            replaceSpace = true;
                            return true;
                        }

                        // No space fit on this line — hard-break at last fitting character
                        int hardBreak = lineStart + Math.Max(1, lastFittingOffset);
                        if (hardBreak < lineEnd)
                        {
                            breakCharIndex = hardBreak;
                            replaceSpace = false;
                            return true;
                        }
                    }
                }

                if (nl < 0) break;
                lineStart = nl + 1;
            }

            return false;
        }

        private void CancelActiveChat()
        {
            if (!_busy) return;
            _activeChatToken++;
            if (_activeChatCoroutine != null)
            {
                try
                {
                    StopCoroutine(_activeChatCoroutine);
                }
                catch
                {
                }
                _activeChatCoroutine = null;
            }
            _busy = false;
            AddMessage("mod", "Request cancelled.");
        }

        private void DrawContextStrip()
        {
            if (Time.unscaledTime >= _nextContextRefresh)
            {
                _nextContextRefresh = Time.unscaledTime + 0.5f;
                try
                {
                    _cachedEditorOpen = GameContextBridge.IsEditorOpen;
                    _cachedContext = GameContextBridge.CaptureContext();
                }
                catch
                {
                    _cachedEditorOpen = false;
                    _cachedContext = null;
                }
            }

            ImGui.TextColored(ColOrange, "CTX");
            ImGui.SameLine();

            if (_cachedContext == null || string.IsNullOrEmpty(_cachedContext.Source))
            {
                ImGui.TextColored(ColTextMuted, "No editor or housing (point at IC Housing + F8, or open IC10 editor)");
                return;
            }

            string sourceTag = _cachedContext.Source == "editor"
                ? "[EDITOR]"
                : (_cachedContext.Source == "looked_at_housing" ? "[HOUSING]" : "[DEVICE]");

            string code = _cachedContext.Code ?? "";
            int lines = string.IsNullOrEmpty(code) ? 0 : code.Split('\n').Length;
            int bytes = string.IsNullOrEmpty(code) ? 0 : Encoding.UTF8.GetByteCount(code.Replace("\r\n", "\n"));
            string chipLabel = string.IsNullOrWhiteSpace(_cachedContext.ChipName) ? "IC10" : _cachedContext.ChipName;
            int pinCount = _cachedContext.Pins != null ? _cachedContext.Pins.Count : 0;
            int netCount = 0;
            if (_cachedContext.NetworkDevices != null)
            {
                for (int i = 0; i < _cachedContext.NetworkDevices.Count; i++)
                {
                    netCount += (int)_cachedContext.NetworkDevices[i].Count;
                }
            }

            string summary = _cachedContext.Source == "looked_at_device"
                ? $"{sourceTag} {chipLabel} | {(_cachedContext.HousingState != null ? _cachedContext.HousingState.Count : 0)} fields | {netCount} net"
                : $"{sourceTag} {chipLabel} | {lines}L ({bytes}/4096B) | {pinCount} pins | {netCount} net";

            ImGui.TextColored(ColTextMuted, summary);
            if (ImGui.IsItemHovered())
            {
                var tip = new StringBuilder();
                tip.AppendLine($"Source: {_cachedContext.Source}");
                tip.AppendLine($"Target: {chipLabel}");
                if (_cachedContext.Source != "looked_at_device")
                {
                    tip.AppendLine($"Script: {lines}/128 lines, {bytes}/4096 bytes");
                }
                if (_cachedContext.HousingState != null && _cachedContext.HousingState.Count > 0)
                {
                    var hs = new List<string>();
                    foreach (var kv in _cachedContext.HousingState)
                    {
                        hs.Add($"{kv.Key}={kv.Value}");
                    }
                    tip.AppendLine("Live state: " + string.Join(", ", hs));
                }
                if (pinCount > 0)
                {
                    tip.AppendLine("Pins:");
                    for (int i = 0; i < _cachedContext.Pins.Count; i++)
                    {
                        var p = _cachedContext.Pins[i];
                        string fieldText = "";
                        if (p.Fields != null && p.Fields.Count > 0)
                        {
                            var fl = new List<string>();
                            foreach (var kv in p.Fields) fl.Add($"{kv.Key}={kv.Value}");
                            fieldText = " [" + string.Join(", ", fl) + "]";
                        }
                        tip.AppendLine($"  {p.Pin}: {p.Name} ({p.PrefabName}){fieldText}");
                    }
                }
                if (_cachedContext.NetworkDevices != null && _cachedContext.NetworkDevices.Count > 0)
                {
                    tip.AppendLine($"Network devices ({netCount} total):");
                    for (int i = 0; i < _cachedContext.NetworkDevices.Count && i < 12; i++)
                    {
                        var d = _cachedContext.NetworkDevices[i];
                        tip.AppendLine($"  {d.Count}x {d.Name} ({d.PrefabName})");
                    }
                }
                ImGui.SetTooltip(tip.ToString().TrimEnd());
            }

            if (_cachedContext.ErrorLine >= 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(ColStatusErr, $"| ERR L{_cachedContext.ErrorLine}: {_cachedContext.ErrorMessage}");
            }
        }

        private void DrawUsageStrip()
        {
            ImGui.TextColored(ColOrange, "QUOTA");
            ImGui.SameLine();

            if (_usage != null && _usage.Groups != null && _usage.Groups.Count > 0)
            {
                for (int g = 0; g < _usage.Groups.Count; g++)
                {
                    var grp = _usage.Groups[g];
                    if (g > 0)
                    {
                        ImGui.SameLine();
                        ImGui.TextColored(ColTextMuted, "|");
                        ImGui.SameLine();
                    }

                    string shortGroup = grp.Name.IndexOf("Gemini", StringComparison.OrdinalIgnoreCase) >= 0
                        ? "Gemini"
                        : (grp.Name.IndexOf("Claude", StringComparison.OrdinalIgnoreCase) >= 0 ? "Claude" : grp.Name);

                    ImGui.TextColored(ColTextMuted, shortGroup);

                    if (grp.Buckets != null)
                    {
                        for (int b = 0; b < grp.Buckets.Count; b++)
                        {
                            var bucket = grp.Buckets[b];
                            int pct = Mathf.Clamp(Mathf.RoundToInt((float)(bucket.RemainingFraction * 100.0)), 0, 100);
                            string winLabel = string.Equals(bucket.Window, "weekly", StringComparison.OrdinalIgnoreCase) ? "Wk" : bucket.Window;
                            Vector4 pctColor = pct >= 50 ? ColStatusOk : (pct >= 20 ? ColStatusWarn : ColStatusErr);

                            ImGui.SameLine();
                            ImGui.TextColored(pctColor, $"{winLabel} {pct}%");
                            if (ImGui.IsItemHovered() && !string.IsNullOrWhiteSpace(bucket.Description))
                            {
                                ImGui.SetTooltip($"{grp.Name} - {bucket.Name}\n{bucket.Description}");
                            }
                        }
                    }
                }
            }
            else if (_fetchingUsage)
            {
                ImGui.TextColored(ColTextMuted, "loading...");
            }
            else if (!string.IsNullOrEmpty(_usageError))
            {
                ImGui.TextColored(ColStatusErr, "unavailable");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip(_usageError);
                }
            }
            else
            {
                ImGui.TextColored(ColTextMuted, "--");
            }

            if (_sessionTokens > 0)
            {
                ImGui.SameLine();
                ImGui.TextColored(ColTextMuted, "|");
                ImGui.SameLine();
                ImGui.TextColored(ColTextMuted, $"TOK {FormatTokenCount(_sessionTokens)}");
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetTooltip($"Session tokens: {_sessionTokens:N0}\nLast turn: {_lastTurnTokens:N0}");
                }
            }

            ImGui.SameLine();
            bool canRefresh = _companionReady && !_fetchingUsage;
            if (!canRefresh) ImGui.BeginDisabled(true);
            if (ImGui.Button("Refresh##refreshUsage"))
            {
                FetchUsage();
            }
            if (!canRefresh) ImGui.EndDisabled();
        }

        private static string FormatTokenCount(long tokens)
        {
            if (tokens >= 1000000) return $"{tokens / 1000000.0:F1}M";
            if (tokens >= 1000) return $"{tokens / 1000.0:F1}k";
            return tokens.ToString();
        }

        private void FetchUsage()
        {
            _fetchingUsage = true;
            StartCoroutine(_client.GetUsage((resp, err) =>
            {
                _fetchingUsage = false;
                if (err != null)
                {
                    _usageError = err;
                    return;
                }
                if (resp != null && !string.IsNullOrEmpty(resp.Error))
                {
                    _usageError = resp.Error;
                    return;
                }
                _usageError = null;
                _usage = resp;
            }));
        }

        private void DrawLibrarySection(float listHeight, float effectiveScale)
        {
            ImGui.TextColored(ColOrange, $"IC10 LIBRARY ({_libraryTotal})");

            float availW = ImGui.GetContentRegionAvail().x;
            float btnW = Mathf.Max(80f * effectiveScale, 72f);
            ImGui.SetNextItemWidth(Mathf.Max(120f, availW - btnW - 12f * effectiveScale));
            bool submitted = ImGui.InputText(
                "##librarySearch",
                ref _libraryQuery,
                256,
                ImGuiInputTextFlags.EnterReturnsTrue
            );

            ImGui.SameLine();
            bool canSearch = _companionReady && !_searchingLibrary;
            if (!canSearch) ImGui.BeginDisabled(true);
            if (ImGui.Button(_searchingLibrary ? "..." : "Search##libSearchBtn") || (submitted && canSearch))
            {
                SearchLibraryScripts();
            }
            if (!canSearch) ImGui.EndDisabled();

            if (ImGui.BeginChild("##libraryResultsScroll", new Vector2(0f, listHeight), true))
            {
                if (!string.IsNullOrEmpty(_libraryError))
                {
                    ImGui.TextColored(ColStatusErr, _libraryError);
                }
                else if (_searchingLibrary && _libraryResults.Count == 0)
                {
                    ImGui.TextColored(ColTextMuted, "Searching library...");
                }
                else if (_libraryResults.Count == 0)
                {
                    ImGui.TextColored(ColTextMuted, "No matching scripts found in Stationeers IC10 Library.");
                }
                else
                {
                    for (int i = 0; i < _libraryResults.Count; i++)
                    {
                        var item = _libraryResults[i];
                        if (ImGui.Button($"Load##libLoad{i}"))
                        {
                            if (GameContextBridge.ApplyCode(item.Code))
                            {
                                AddMessage("mod", $"Loaded '{item.Title}' from library into editor.");
                            }
                            else
                            {
                                AddMessage("mod", "Open the IC10 editor first to load a script directly.");
                            }
                        }
                        ImGui.SameLine();
                        if (ImGui.Button($"View##libView{i}"))
                        {
                            _proposedScripts.Clear();
                            _proposedScripts.Add(new ProposedScript
                            {
                                Title = item.Title,
                                Description = item.Description,
                                Code = item.Code
                            });
                            _selectedScriptIndex = 0;
                        }
                        ImGui.SameLine();
                        ImGui.TextUnformatted($"{item.Title} ({item.LineCount}L)");
                        if (!string.IsNullOrWhiteSpace(item.Description))
                        {
                            ImGui.SameLine();
                            ImGui.TextColored(ColTextMuted, $"- {item.Description}");
                        }
                    }
                }
            }
            ImGui.EndChild();
        }

        private void SearchLibraryScripts()
        {
            _searchingLibrary = true;
            _libraryError = null;
            StartCoroutine(_client.SearchLibrary(_libraryQuery, 30, true, (resp, err) =>
            {
                _searchingLibrary = false;
                if (err != null)
                {
                    _libraryError = err;
                    return;
                }
                _libraryResults.Clear();
                if (resp != null && resp.Items != null)
                {
                    _libraryResults.AddRange(resp.Items);
                    _libraryTotal = resp.Total;
                }
                else
                {
                    _libraryTotal = 0;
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
            GameContext ctx;
            try
            {
                ctx = GameContextBridge.CaptureContext();
            }
            catch (Exception e)
            {
                Plugin.Log?.LogWarning($"CaptureContext failed: {e}");
                AddMessage("error", $"Failed to read editor context: {e.Message}");
                return;
            }

            var active = GetActiveProposedScript();
            var code = !string.IsNullOrWhiteSpace(ctx.Code) ? ctx.Code : (active != null ? active.Code : "");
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
            StationpediaDump dump;
            try
            {
                dump = StationpediaExporter.Export(Plugin.Log);
            }
            catch (Exception e)
            {
                _syncingPedia = false;
                Plugin.Log?.LogError($"Stationpedia export threw: {e}");
                AddMessage("error", $"Stationpedia export failed: {e.Message}");
                return;
            }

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
            _proposedScripts.Clear();
            _selectedScriptIndex = 0;
            _sessionTokens = 0;
            _lastTurnTokens = 0;
            StartCoroutine(_client.ResetSession(SessionId, (ok, err) =>
            {
                if (ok) AddMessage("mod", "Session reset.");
                else AddMessage("error", $"Reset failed: {err}");
            }));
        }
    }
}
