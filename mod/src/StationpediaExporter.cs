using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Objects.Motherboards;
using Assets.Scripts.Objects.Pipes;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace StationeersAiMod
{
    /// <summary>
    /// Exports live prefab and logic metadata from the running Stationeers client
    /// so Stationpedia data stays matched to the installed game + mods.
    /// </summary>
    public static class StationpediaExporter
    {
        private static readonly LogicType[] AllLogicTypes = (LogicType[])Enum.GetValues(typeof(LogicType));
        private static readonly LogicSlotType[] AllLogicSlotTypes = (LogicSlotType[])Enum.GetValues(typeof(LogicSlotType));

        public static int CountLiveEntities()
        {
            try
            {
                var prefabType = AccessTools.TypeByName("Assets.Scripts.Objects.Prefab");
                if (prefabType == null) return 0;

                var allPrefabsMember = GetStaticMemberValue(prefabType, "AllPrefabs");
                if (!(allPrefabsMember is IEnumerable prefabs)) return 0;

                int count = 0;
                foreach (var prefab in prefabs)
                {
                    if (prefab == null) continue;
                    var prefabName = GetMemberValue(prefab, "PrefabName")?.ToString();
                    if (!string.IsNullOrEmpty(prefabName))
                    {
                        count++;
                    }
                }
                return count;
            }
            catch
            {
                return 0;
            }
        }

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
                return dump;
            }

            int withLogic = 0;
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

                if (prefab is ILogicable logicable)
                {
                    TryCollectLogicTypes(logicable, entry);
                    if (entry.LogicTypes.Count > 0 || entry.SlotLogicTypes.Count > 0)
                    {
                        withLogic++;
                    }
                }

                dump.Entities.Add(entry);
            }

            log?.LogInfo($"Exported {dump.Entities.Count} Stationpedia entities ({withLogic} with logic fields, game version {dump.GameVersion}).");
            return dump;
        }

        private static void TryCollectLogicTypes(ILogicable logicable, EntitySummary entry)
        {
            for (int i = 0; i < AllLogicTypes.Length; i++)
            {
                var lt = AllLogicTypes[i];
                if (lt == LogicType.None) continue;

                bool r = false;
                bool w = false;
                try { r = logicable.CanLogicRead(lt); } catch { }
                try { w = logicable.CanLogicWrite(lt); } catch { }

                if (!r && !w) continue;
                entry.LogicTypes[lt.ToString()] = (r && w) ? "ReadWrite" : (r ? "Read" : "Write");
            }

            int totalSlots = 0;
            try { totalSlots = logicable.TotalSlots; } catch { }
            if (totalSlots <= 0) return;

            for (int slot = 0; slot < totalSlots && slot < 32; slot++)
            {
                Dictionary<string, string> slotDict = null;
                for (int i = 0; i < AllLogicSlotTypes.Length; i++)
                {
                    var lst = AllLogicSlotTypes[i];
                    if (lst == LogicSlotType.None) continue;

                    bool r = false;
                    try { r = logicable.CanLogicRead(lst, slot); } catch { }
                    if (!r) continue;

                    if (slotDict == null)
                    {
                        slotDict = new Dictionary<string, string>();
                    }
                    slotDict[lst.ToString()] = "Read";
                }

                if (slotDict != null && slotDict.Count > 0)
                {
                    entry.SlotLogicTypes[(uint)slot] = slotDict;
                }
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
