using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace StationeersAiMod
{
    /// <summary>
    /// Exports live prefab and logic metadata from the running Stationeers client
    /// using defensive reflection so Stationpedia data stays matched to the installed game + mods.
    /// </summary>
    public static class StationpediaExporter
    {
        public static StationpediaDump Export(ManualLogSource log)
        {
            var dump = new StationpediaDump
            {
                GameVersion = Application.version ?? "unknown"
            };

            var prefabType = AccessTools.TypeByName("Assets.Scripts.Objects.Prefab");
            if (prefabType == null)
            {
                log?.LogWarning("Could not find Assets.Scripts.Objects.Prefab; Stationpedia export unavailable.");
                return dump;
            }

            var allPrefabsMember = GetStaticMemberValue(prefabType, "AllPrefabs");
            if (!(allPrefabsMember is IEnumerable prefabs))
            {
                log?.LogWarning("Prefab.AllPrefabs was not found or not enumerable.");
                const BindingFlags staticFlags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
                var members = new List<string>();
                foreach (var p in prefabType.GetProperties(staticFlags)) members.Add(p.Name);
                foreach (var f in prefabType.GetFields(staticFlags)) members.Add(f.Name);
                members.Sort();
                log?.LogInfo($"Static members on {prefabType.FullName}: {string.Join(", ", members)}");
                return dump;
            }

            var logicTypeEnum = AccessTools.TypeByName("Assets.Scripts.Objects.Motherboards.LogicType")
                                ?? AccessTools.TypeByName("Assets.Scripts.Objects.Electrical.LogicType");
            Array logicValues = logicTypeEnum != null ? Enum.GetValues(logicTypeEnum) : null;

            foreach (var prefab in prefabs)
            {
                if (prefab == null) continue;
                var prefabName = GetMemberValue(prefab, "PrefabName")?.ToString();
                if (string.IsNullOrEmpty(prefabName)) continue;

                var entry = new EntitySummary
                {
                    PrefabName = prefabName,
                    PrefabHash = GetMemberValue(prefab, "PrefabHash") is int h ? h : 0,
                    Name = GetMemberValue(prefab, "DisplayName")?.ToString() ?? prefabName,
                    Description = GetMemberValue(prefab, "Description")?.ToString() ?? ""
                };

                if (logicValues != null)
                {
                    TryCollectLogicTypes(prefab, logicValues, entry.LogicTypes);
                }

                dump.Entities.Add(entry);
            }

            log?.LogInfo($"Exported {dump.Entities.Count} Stationpedia entities (game version {dump.GameVersion}).");
            return dump;
        }

        private static void TryCollectLogicTypes(object prefab, Array logicValues, Dictionary<string, string> target)
        {
            var canRead = prefab.GetType().GetMethod("CanLogicRead", BindingFlags.Instance | BindingFlags.Public);
            var canWrite = prefab.GetType().GetMethod("CanLogicWrite", BindingFlags.Instance | BindingFlags.Public);
            if (canRead == null && canWrite == null) return;

            foreach (var lt in logicValues)
            {
                bool r = false;
                bool w = false;
                try
                {
                    if (canRead != null && canRead.GetParameters().Length == 1)
                        r = canRead.Invoke(prefab, new[] { lt }) is bool rb && rb;
                    if (canWrite != null && canWrite.GetParameters().Length == 1)
                        w = canWrite.Invoke(prefab, new[] { lt }) is bool wb && wb;
                }
                catch
                {
                    continue;
                }

                if (!r && !w) continue;
                target[lt.ToString()] = (r && w) ? "ReadWrite" : (r ? "Read" : "Write");
            }
        }

        private static object GetStaticMemberValue(Type type, string name)
        {
            const BindingFlags flags = BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.CanRead) return prop.GetValue(null, null);
            var field = type.GetField(name, flags);
            return field?.GetValue(null);
        }

        private static object GetMemberValue(object instance, string name)
        {
            if (instance == null) return null;
            var type = instance.GetType();
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var prop = type.GetProperty(name, flags);
            if (prop != null && prop.CanRead) return prop.GetValue(instance, null);
            var field = type.GetField(name, flags);
            return field?.GetValue(instance);
        }
    }
}
