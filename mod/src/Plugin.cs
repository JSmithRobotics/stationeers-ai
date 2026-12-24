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
        public const string PluginVersion = "0.1.0";

        public static ManualLogSource Log { get; private set; }
        public static ConfigEntry<string> CompanionUrl { get; private set; }
        public static ConfigEntry<bool> AutoStartCompanion { get; private set; }
        public static ConfigEntry<string> CompanionPath { get; private set; }
        public static ConfigEntry<string> Model { get; private set; }
        public static ConfigEntry<KeyCode> ToggleKey { get; private set; }

        private Harmony _harmony;
        private AiPanelUi _panelUi;
        private CompanionProcessManager _companionProcess;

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

            _companionProcess = new CompanionProcessManager();
            if (AutoStartCompanion.Value)
            {
                string pluginDir = Path.GetDirectoryName(Info.Location) ?? Paths.PluginPath;
                _companionProcess.StartIfNeeded(CompanionUrl.Value, CompanionPath.Value, pluginDir, Log);
            }

            _harmony = new Harmony(PluginGuid);
            GameContextBridge.ApplyHarmonyPatches(_harmony, Log);

            _panelUi = gameObject.AddComponent<AiPanelUi>();
            Log.LogInfo($"{PluginName} {PluginVersion} loaded. Companion URL: {CompanionUrl.Value}");
        }

        private void OnApplicationQuit()
        {
            _companionProcess?.Stop();
        }

        private void OnDestroy()
        {
            _companionProcess?.Stop();
            _harmony?.UnpatchSelf();
        }
    }
}
