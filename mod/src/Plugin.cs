using System.IO;
using BepInEx;
using BepInEx.Configuration;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace StationeersAiMod
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    public class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "com.stationeers.ai";
        public const string PluginName = "Stationeers AI (Antigravity IC10)";
        public const string PluginVersion = "0.1.8";

        public static ManualLogSource Log { get; private set; }
        public static ConfigEntry<string> CompanionUrl { get; private set; }
        public static ConfigEntry<bool> AutoStartCompanion { get; private set; }
        public static ConfigEntry<string> CompanionPath { get; private set; }
        public static ConfigEntry<string> Model { get; private set; }
        public static ConfigEntry<KeyCode> ToggleKey { get; private set; }
        public static ConfigEntry<float> FontScaleMultiplier { get; private set; }

        private static Harmony _harmony;
        private static AiPanelUi _panelUi;
        private static CompanionProcessManager _companionProcess;

        private void Awake()
        {
            Log = Logger;
            CompanionUrl = Config.Bind(
                "General",
                "CompanionUrl",
                "http://127.0.0.1:8765",
                "Base URL of the local stationeers-ai companion server."
            );
            AutoStartCompanion = Config.Bind(
                "General",
                "AutoStartCompanion",
                true,
                "Automatically start stationeers-ai.exe in the background when Stationeers launches (localhost URLs only)."
            );
            CompanionPath = Config.Bind(
                "General",
                "CompanionPath",
                "",
                "Optional path to stationeers-ai.exe (empty looks next to StationeersAiMod.dll in BepInEx/plugins)."
            );
            Model = Config.Bind(
                "General",
                "Model",
                "",
                "Optional agy model override (empty uses companion/agy default)."
            );
            ToggleKey = Config.Bind(
                "General",
                "ToggleKey",
                KeyCode.F8,
                "Hotkey to show or hide the AI assistant panel."
            );
            FontScaleMultiplier = Config.Bind(
                "General",
                "FontScaleMultiplier",
                1.0f,
                "Optional multiplier on top of Stationeers' UI Scaling (HUDScale) font height."
            );

            _companionProcess = new CompanionProcessManager();
            if (AutoStartCompanion.Value)
            {
                string assemblyPath = typeof(Plugin).Assembly.Location;
                string pluginDir = !string.IsNullOrEmpty(assemblyPath)
                    ? Path.GetDirectoryName(assemblyPath)
                    : (!string.IsNullOrEmpty(Info?.Location) ? Path.GetDirectoryName(Info.Location) : Paths.PluginPath);
                _companionProcess.StartIfNeeded(CompanionUrl.Value, CompanionPath.Value, pluginDir ?? Paths.PluginPath, Log);
            }

            _harmony = new Harmony(PluginGuid);
            GameContextBridge.ApplyHarmonyPatches(_harmony, Log);
            AiPanelUi.ApplyHarmonyPatches(_harmony, Log);

            // Host the IMGUI panel on its own HideAndDontSave GameObject so Stationeers'
            // startup scene transitions cannot destroy it even if HideManagerGameObject=false.
            var uiHost = new GameObject("StationeersAiPanelHost");
            uiHost.hideFlags = HideFlags.HideAndDontSave;
            DontDestroyOnLoad(uiHost);
            _panelUi = uiHost.AddComponent<AiPanelUi>();

            Application.quitting += HandleApplicationQuitting;
            System.AppDomain.CurrentDomain.ProcessExit += (_, __) => HandleApplicationQuitting();
            Log.LogInfo($"{PluginName} {PluginVersion} loaded. Companion URL: {CompanionUrl.Value} (toggle key: {ToggleKey.Value})");
        }

        private static void HandleApplicationQuitting()
        {
            _companionProcess?.Stop();
            _harmony?.UnpatchSelf();
        }

        private void OnApplicationQuit()
        {
            HandleApplicationQuitting();
        }
    }
}
