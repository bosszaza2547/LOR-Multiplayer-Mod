using System;
using System.IO;
using UnityEngine;

namespace RuinaSimpleCoop.Config
{
    [Serializable]
    public class ModConfig
    {
        public KeyCode ToggleMenuKey = KeyCode.F6;
        public string PlayerId = "";
        public string PlayerName = "Player";
        public string LastHostIp = "127.0.0.1";
        public int DefaultPort = 7777;

        // Phase 1 features
        public bool RosterOverrideEnabled = true;
        public int TargetUnitCount = 2; // 1..5 librarians on active floor
        public bool UnlockExclusivePages = true;

        private static string ConfigPath
        {
            get
            {
                string dir = Path.Combine(Application.persistentDataPath, "RuinaSimpleCoop");
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                return Path.Combine(dir, "config.json");
            }
        }

        public static ModConfig Load()
        {
            try
            {
                string path = ConfigPath;
                if (File.Exists(path))
                {
                    string json = File.ReadAllText(path);
                    var loaded = JsonUtility.FromJson<ModConfig>(json);
                    if (loaded != null)
                    {
                        loaded.Clamp();
                        return loaded;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to load config: {ex.Message}");
            }

            var cfg = new ModConfig();
            cfg.Save();
            return cfg;
        }

        public void Save()
        {
            try
            {
                Clamp();
                File.WriteAllText(ConfigPath, JsonUtility.ToJson(this, true));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to save config: {ex.Message}");
            }
        }

        public void Clamp()
        {
            if (TargetUnitCount < 1) TargetUnitCount = 1;
            if (TargetUnitCount > 5) TargetUnitCount = 5;
            if (DefaultPort < 1 || DefaultPort > 65535) DefaultPort = 7777;
            if (string.IsNullOrWhiteSpace(PlayerName)) PlayerName = "Player";
            if (string.IsNullOrWhiteSpace(LastHostIp)) LastHostIp = "127.0.0.1";
            if (string.IsNullOrWhiteSpace(PlayerId))
            {
                PlayerId = "p_" + Guid.NewGuid().ToString("N").Substring(0, 10);
            }
        }
    }
}
