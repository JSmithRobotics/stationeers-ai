using System.Collections.Generic;
using UnityEngine;

namespace StationeersAiMod
{
    public class AiPanelUi : MonoBehaviour
    {
        private const string SessionId = "default";
        private Rect _windowRect = new Rect(24, 60, 440, 620);
        private bool _visible;
        private bool _busy;
        private bool _companionReady;
        private bool _autoSyncedPedia;
        private bool _syncingPedia;
        private bool _fetchedModels;
        private readonly List<string> _availableModels = new List<string>();
        private int _selectedModelIndex;
        private string _statusText = "Checking...";
        private string _promptText = "";
        private string _proposedCode = "";
        private Vector2 _chatScroll;
        private Vector2 _codeScroll;
        private float _nextHealthCheck;
        private readonly List<string> _messages = new List<string>();
        private CompanionClient _client;

        private void Awake()
        {
            _client = new CompanionClient(() => Plugin.CompanionUrl.Value);
            GameContextBridge.EditorOpened += OnEditorOpened;
            GameContextBridge.EditorClosed += OnEditorClosed;
        }

        private void OnDestroy()
        {
            GameContextBridge.EditorOpened -= OnEditorOpened;
            GameContextBridge.EditorClosed -= OnEditorClosed;
        }

        private void OnEditorOpened() => _visible = true;
        private void OnEditorClosed() => _visible = false;

        private void Update()
        {
            if (Input.GetKeyDown(Plugin.ToggleKey.Value))
            {
                _visible = !_visible;
            }

            if (_visible && Time.unscaledTime >= _nextHealthCheck)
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

        private void OnGUI()
        {
            if (!_visible) return;
            _windowRect = GUILayout.Window(948271, _windowRect, DrawWindow, "Stationeers AI (IC10)");
        }

        private void DrawWindow(int windowId)
        {
            GUILayout.BeginHorizontal();
            var prevColor = GUI.color;
            GUI.color = _companionReady ? Color.green : Color.red;
            GUILayout.Label("●", GUILayout.Width(16));
            GUI.color = prevColor;
            GUILayout.Label(_statusText);
            if (GUILayout.Button("X", GUILayout.Width(26)))
            {
                _visible = false;
            }
            GUILayout.EndHorizontal();

            GUILayout.BeginHorizontal();
            var currentModelLabel = string.IsNullOrEmpty(Plugin.Model.Value) ? "default" : Plugin.Model.Value;
            GUILayout.Label($"Model: {currentModelLabel}");
            GUI.enabled = _availableModels.Count > 1;
            if (GUILayout.Button("<", GUILayout.Width(24)))
            {
                CycleModel(-1);
            }
            if (GUILayout.Button(">", GUILayout.Width(24)))
            {
                CycleModel(1);
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            _chatScroll = GUILayout.BeginScrollView(_chatScroll, GUILayout.Height(220));
            foreach (var msg in _messages)
            {
                GUILayout.Label(msg, GUI.skin.box);
            }
            GUILayout.EndScrollView();

            if (!string.IsNullOrEmpty(_proposedCode))
            {
                int lines = _proposedCode.Split('\n').Length;
                GUILayout.Label($"Proposed IC10 ({lines}/128 lines):");
                _codeScroll = GUILayout.BeginScrollView(_codeScroll, GUILayout.Height(140));
                GUILayout.TextArea(_proposedCode);
                GUILayout.EndScrollView();

                GUILayout.BeginHorizontal();
                if (GUILayout.Button("Apply"))
                {
                    if (GameContextBridge.ApplyCode(_proposedCode))
                    {
                        _messages.Add("[mod] Applied proposed script to editor.");
                    }
                    else
                    {
                        _messages.Add("[mod] Failed to apply script (open the IC10 editor first).");
                    }
                }
                GUI.enabled = GameContextBridge.CanUndo;
                if (GUILayout.Button("Undo"))
                {
                    if (GameContextBridge.UndoApply())
                    {
                        _messages.Add("[mod] Restored previous script.");
                    }
                }
                GUI.enabled = true;
                GUILayout.EndHorizontal();
            }

            GUILayout.Label("Prompt:");
            _promptText = GUILayout.TextArea(_promptText, GUILayout.Height(72));

            GUILayout.BeginHorizontal();
            GUI.enabled = !_busy && !string.IsNullOrWhiteSpace(_promptText);
            if (GUILayout.Button(_busy ? "Thinking..." : "Send"))
            {
                SendPrompt(_promptText.Trim());
                _promptText = "";
            }
            GUI.enabled = !_busy && _companionReady;
            if (GUILayout.Button("Test", GUILayout.Width(52)))
            {
                RunQuickTest();
            }
            GUI.enabled = !_syncingPedia && _companionReady;
            if (GUILayout.Button(_syncingPedia ? "Syncing..." : "Sync Pedia", GUILayout.Width(86)))
            {
                SyncPedia();
            }
            GUI.enabled = !_busy;
            if (GUILayout.Button("Reset", GUILayout.Width(56)))
            {
                ResetChat();
            }
            GUI.enabled = true;
            GUILayout.EndHorizontal();

            GUI.DragWindow();
        }

        private void SendPrompt(string prompt)
        {
            _busy = true;
            _messages.Add($"You: {prompt}");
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
                    _messages.Add($"[error] {err}");
                    return;
                }

                if (resp.ToolCalls != null)
                {
                    foreach (var tc in resp.ToolCalls)
                    {
                        _messages.Add($"[tool] {tc.Name}: {tc.Summary}");
                    }
                }
                _messages.Add($"AI: {resp.Reply}");
                if (!string.IsNullOrEmpty(resp.ProposedCode))
                {
                    _proposedCode = resp.ProposedCode;
                }
                _chatScroll.y = float.MaxValue;
            }));
        }

        private void FetchModels()
        {
            StartCoroutine(_client.GetModels((resp, err) =>
            {
                if (err != null || resp == null) return;
                _availableModels.Clear();
                _availableModels.Add("");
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
                int idx = _availableModels.IndexOf(Plugin.Model.Value ?? "");
                _selectedModelIndex = idx >= 0 ? idx : 0;
            }));
        }

        private void CycleModel(int delta)
        {
            if (_availableModels.Count == 0) return;
            _selectedModelIndex = (_selectedModelIndex + delta + _availableModels.Count) % _availableModels.Count;
            Plugin.Model.Value = _availableModels[_selectedModelIndex];
        }

        private void RunQuickTest()
        {
            var ctx = GameContextBridge.CaptureContext();
            var code = !string.IsNullOrWhiteSpace(ctx.Code) ? ctx.Code : _proposedCode;
            if (string.IsNullOrWhiteSpace(code))
            {
                _messages.Add("[sim] No IC10 code in editor or proposal to test.");
                return;
            }

            StartCoroutine(_client.Simulate(new SimulationRequest { Code = code, MaxTicks = 1 }, (resp, err) =>
            {
                if (err != null)
                {
                    _messages.Add($"[sim] Request failed: {err}");
                    return;
                }

                if (resp.Ok)
                {
                    _messages.Add($"[sim] OK (ticks={resp.TicksExecuted}, ops={resp.OpsExecuted})");
                }
                else if (resp.ValidationErrors != null && resp.ValidationErrors.Count > 0)
                {
                    _messages.Add($"[sim] Limit error: {string.Join("; ", resp.ValidationErrors)}");
                }
                else if (resp.RuntimeError != null)
                {
                    _messages.Add($"[sim] Line {resp.RuntimeError.Line}: {resp.RuntimeError.Message}");
                }
                else
                {
                    _messages.Add("[sim] Failed.");
                }
                _chatScroll.y = float.MaxValue;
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
                    _messages.Add($"[error] Stationpedia sync failed: {err}");
                    return;
                }
                _messages.Add($"[mod] Synced {resp.Imported} Stationpedia entities (v{resp.GameVersion}).");
            }));
        }

        private void ResetChat()
        {
            _messages.Clear();
            _proposedCode = "";
            StartCoroutine(_client.ResetSession(SessionId, (ok, err) =>
            {
                _messages.Add(ok ? "[mod] Session reset." : $"[error] Reset failed: {err}");
            }));
        }
    }
}
