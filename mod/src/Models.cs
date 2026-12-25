using System;
using System.Collections.Generic;
using Newtonsoft.Json;

namespace StationeersAiMod
{
    public class HealthResponse
    {
        [JsonProperty("status")] public string Status { get; set; }
        [JsonProperty("simulator")] public string Simulator { get; set; }
        [JsonProperty("antigravity")] public string Antigravity { get; set; }
        [JsonProperty("stationpedia_count")] public int StationpediaCount { get; set; }
    }

    public class EntitySummary
    {
        [JsonProperty("prefab_name")] public string PrefabName { get; set; }
        [JsonProperty("prefab_hash")] public int PrefabHash { get; set; }
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("description")] public string Description { get; set; } = "";
        [JsonProperty("logic_types")] public Dictionary<string, string> LogicTypes { get; set; } = new Dictionary<string, string>();
        [JsonProperty("slot_logic_types")] public Dictionary<uint, Dictionary<string, string>> SlotLogicTypes { get; set; } = new Dictionary<uint, Dictionary<string, string>>();
        [JsonProperty("modes")] public Dictionary<uint, string> Modes { get; set; }
        [JsonProperty("slots")] public List<string> Slots { get; set; } = new List<string>();
    }

    public class StationpediaDump
    {
        [JsonProperty("game_version")] public string GameVersion { get; set; } = "";
        [JsonProperty("entities")] public List<EntitySummary> Entities { get; set; } = new List<EntitySummary>();
    }

    public class StationpediaImportResponse
    {
        [JsonProperty("imported")] public int Imported { get; set; }
        [JsonProperty("game_version")] public string GameVersion { get; set; }
    }

    public class ModelsResponse
    {
        [JsonProperty("default_model")] public string DefaultModel { get; set; }
        [JsonProperty("models")] public List<string> Models { get; set; } = new List<string>();
    }

    public class TokenUsage
    {
        [JsonProperty("input_tokens")] public long InputTokens { get; set; }
        [JsonProperty("output_tokens")] public long OutputTokens { get; set; }
        [JsonProperty("thinking_tokens")] public long ThinkingTokens { get; set; }
        [JsonProperty("cache_read_tokens")] public long CacheReadTokens { get; set; }
        [JsonProperty("total_tokens")] public long TotalTokens { get; set; }
    }

    public class QuotaBucket
    {
        [JsonProperty("id")] public string Id { get; set; } = "";
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("window")] public string Window { get; set; } = "";
        [JsonProperty("remaining_fraction")] public double RemainingFraction { get; set; }
        [JsonProperty("description")] public string Description { get; set; } = "";
        [JsonProperty("reset_time")] public string ResetTime { get; set; } = "";
    }

    public class QuotaGroup
    {
        [JsonProperty("name")] public string Name { get; set; } = "";
        [JsonProperty("description")] public string Description { get; set; } = "";
        [JsonProperty("buckets")] public List<QuotaBucket> Buckets { get; set; } = new List<QuotaBucket>();
    }

    public class UsageResponse
    {
        [JsonProperty("groups")] public List<QuotaGroup> Groups { get; set; } = new List<QuotaGroup>();
        [JsonProperty("error")] public string Error { get; set; }
    }

    public class ProposedScript
    {
        [JsonProperty("title")] public string Title { get; set; } = "";
        [JsonProperty("description")] public string Description { get; set; } = "";
        [JsonProperty("code")] public string Code { get; set; } = "";
    }

    public class LibraryScriptItem
    {
        [JsonProperty("title")] public string Title { get; set; } = "";
        [JsonProperty("description")] public string Description { get; set; } = "";
        [JsonProperty("author")] public string Author { get; set; } = "";
        [JsonProperty("line_count")] public int LineCount { get; set; }
        [JsonProperty("code")] public string Code { get; set; } = "";
    }

    public class LibrarySearchResponse
    {
        [JsonProperty("scripts_dir")] public string ScriptsDir { get; set; } = "";
        [JsonProperty("total")] public int Total { get; set; }
        [JsonProperty("items")] public List<LibraryScriptItem> Items { get; set; } = new List<LibraryScriptItem>();
    }

    public class PinInfo
    {
        [JsonProperty("pin")] public string Pin { get; set; }
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("prefab_name")] public string PrefabName { get; set; }
        [JsonProperty("prefab_hash")] public int PrefabHash { get; set; }
        [JsonProperty("fields")] public Dictionary<string, double> Fields { get; set; } = new Dictionary<string, double>();
    }

    public class NetworkDeviceInfo
    {
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("prefab_name")] public string PrefabName { get; set; }
        [JsonProperty("prefab_hash")] public int PrefabHash { get; set; }
        [JsonProperty("count")] public uint Count { get; set; }
    }

    public class GameContext
    {
        [JsonProperty("source")] public string Source { get; set; } = "";
        [JsonProperty("code")] public string Code { get; set; } = "";
        [JsonProperty("chip_name")] public string ChipName { get; set; } = "IC Housing";
        [JsonProperty("error_line")] public int ErrorLine { get; set; } = -1;
        [JsonProperty("error_message")] public string ErrorMessage { get; set; } = "";
        [JsonProperty("housing_state")] public Dictionary<string, double> HousingState { get; set; } = new Dictionary<string, double>();
        [JsonProperty("pins")] public List<PinInfo> Pins { get; set; } = new List<PinInfo>();
        [JsonProperty("network_devices")] public List<NetworkDeviceInfo> NetworkDevices { get; set; } = new List<NetworkDeviceInfo>();
    }

    public class ChatRequest
    {
        [JsonProperty("session_id")] public string SessionId { get; set; } = "default";
        [JsonProperty("prompt")] public string Prompt { get; set; }
        [JsonProperty("model")] public string Model { get; set; }
        [JsonProperty("context")] public GameContext Context { get; set; }
    }

    public class ToolCallSummary
    {
        [JsonProperty("name")] public string Name { get; set; }
        [JsonProperty("summary")] public string Summary { get; set; }
    }

    public class RuntimeErrorInfo
    {
        [JsonProperty("line")] public int Line { get; set; }
        [JsonProperty("message")] public string Message { get; set; }
    }

    public class SimulationRequest
    {
        [JsonProperty("code")] public string Code { get; set; }
        [JsonProperty("max_ticks")] public int MaxTicks { get; set; } = 1;
        [JsonProperty("max_ops_per_tick")] public int MaxOpsPerTick { get; set; } = 512;
    }

    public class SimulationSummary
    {
        [JsonProperty("ok")] public bool Ok { get; set; }
        [JsonProperty("ticks_executed")] public int TicksExecuted { get; set; }
        [JsonProperty("ops_executed")] public int OpsExecuted { get; set; }
        [JsonProperty("validation_errors")] public List<string> ValidationErrors { get; set; }
        [JsonProperty("runtime_error")] public RuntimeErrorInfo RuntimeError { get; set; }
    }

    public class ChatResponse
    {
        [JsonProperty("session_id")] public string SessionId { get; set; }
        [JsonProperty("reply")] public string Reply { get; set; }
        [JsonProperty("proposed_code")] public string ProposedCode { get; set; }
        [JsonProperty("proposed_scripts")] public List<ProposedScript> ProposedScripts { get; set; }
        [JsonProperty("simulation")] public SimulationSummary Simulation { get; set; }
        [JsonProperty("tool_calls")] public List<ToolCallSummary> ToolCalls { get; set; }
        [JsonProperty("usage")] public TokenUsage Usage { get; set; }
    }

    public class ResetSessionRequest
    {
        [JsonProperty("session_id")] public string SessionId { get; set; } = "default";
    }
}
