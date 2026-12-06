using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace RuinaSimpleCoop.Config
{
    [Serializable]
    public class BannedAbnoConfig
    {
        public string Description = "Abnormality pages listed here (by internal Name or Sephirah:Id, case-insensitive) will never be offered in Co-op.";
        public List<string> BannedNames = new List<string>();
        public List<string> BannedSephirahIds = new List<string>();
    }

    /// <summary>
    /// Host-editable blacklist for griefing / team-kill Abnormality pages (e.g. Mountain of Corpses).
    /// Stored at %APPDATA%/../LocalLow/Project Moon/LibraryOfRuina/RuinaSimpleCoop/banned_abno_pages.json.
    /// </summary>
    public static class BannedAbnoStore
    {
        private static BannedAbnoConfig _config;
        private static readonly HashSet<string> BannedNameSet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private static readonly HashSet<string> BannedKeySet = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static string FilePath
        {
            get
            {
                string dir = Path.Combine(Application.persistentDataPath, "RuinaSimpleCoop");
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                return Path.Combine(dir, "banned_abno_pages.json");
            }
        }

        public static void EnsureLoaded()
        {
            if (_config != null) return;
            Reload();
        }

        public static void Reload()
        {
            try
            {
                string path = FilePath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var loaded = JsonUtility.FromJson<BannedAbnoConfig>(json);
                    if (loaded != null)
                    {
                        _config = loaded;
                        RebuildSets();
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to load banned_abno_pages.json: {ex.Message}");
            }

            _config = CreateDefault();
            Save();
            RebuildSets();
        }

        public static void Save()
        {
            try
            {
                if (_config == null) _config = CreateDefault();
                File.WriteAllText(FilePath, JsonUtility.ToJson(_config, true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to save banned_abno_pages.json: {ex.Message}");
            }
        }

        public static bool IsBanned(EmotionCardXmlInfo info)
        {
            if (info == null) return true;
            EnsureLoaded();

            string sephirahKey = $"{info.Sephirah}:{info.id}";
            if (BannedKeySet.Contains(sephirahKey))
            {
                return true;
            }

            if (!string.IsNullOrEmpty(info.Name))
            {
                if (BannedNameSet.Contains(info.Name))
                {
                    return true;
                }

                // Also allow partial keyword matching for entries like "Mountain"
                foreach (var banned in BannedNameSet)
                {
                    if (!string.IsNullOrEmpty(banned) &&
                        info.Name.IndexOf(banned, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static BannedAbnoConfig CreateDefault()
        {
            return new BannedAbnoConfig
            {
                BannedNames = new List<string>
                {
                    // Team-kill / ally-sacrifice Abnormality pages
                    "Mountain_1",
                    "Mountain_2",
                    "Mountain_3",
                    "MountainOfCorpses",
                    "BigBird_3"
                },
                BannedSephirahIds = new List<string>
                {
                    // Example format: "Gebura:14"
                }
            };
        }

        private static void RebuildSets()
        {
            BannedNameSet.Clear();
            BannedKeySet.Clear();
            if (_config == null) return;

            if (_config.BannedNames != null)
            {
                foreach (var name in _config.BannedNames)
                {
                    if (!string.IsNullOrWhiteSpace(name))
                    {
                        BannedNameSet.Add(name.Trim());
                    }
                }
            }

            if (_config.BannedSephirahIds != null)
            {
                foreach (var key in _config.BannedSephirahIds)
                {
                    if (!string.IsNullOrWhiteSpace(key))
                    {
                        BannedKeySet.Add(key.Trim());
                    }
                }
            }
        }
    }
}
