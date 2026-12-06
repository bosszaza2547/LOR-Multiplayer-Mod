using System;
using System.Collections.Generic;
using System.IO;
using RuinaSimpleCoop.Network;
using UnityEngine;

namespace RuinaSimpleCoop.Config
{
    [Serializable]
    public class PlayerAppearanceDto
    {
        public bool HasCustomAppearance;
        public string CustomName;
        public int AppearanceType; // (int)Gender
        public int FrontHairId;
        public int BackHairId;
        public int EyeId;
        public int BrowId;
        public int MouthId;
        public int HeadId;
        public int Height;
        public float HairR = 1f;
        public float HairG = 1f;
        public float HairB = 1f;
        public float EyeR = 1f;
        public float EyeG = 1f;
        public float EyeB = 1f;
        public float SkinR = 1f;
        public float SkinG = 1f;
        public float SkinB = 1f;

        // Core Page Projection & Workshop Skin (synced alongside appearance)
        public bool ProjectionSynced;
        public bool HasCustomBook;
        public int CustomBookId;
        public string CustomBookPackageId = "";
        public string WorkshopSkin = "";
    }

    [Serializable]
    public class LorIdDto
    {
        public int Id;
        public string PackageId = "";
    }

    [Serializable]
    public class BattleSymbolStateDto
    {
        public bool HasData;
        public List<int> UnlockedGiftIds = new List<int>();
        public List<int> EquippedGiftIds = new List<int>();
        public List<int> HiddenGiftIds = new List<int>();
    }

    [Serializable]
    public class UnitLoadoutProfileDto
    {
        public bool HasSavedLoadout;
        public PlayerAppearanceDto Appearance;
        public BattleSymbolStateDto BattleSymbols = new BattleSymbolStateDto();

        // Appearance Projection (Custom Skin / Core Book skin)
        public bool HasCustomBook;
        public int CustomBookId;
        public string CustomBookPackageId = "";
        public string WorkshopSkin = "";

        // Key Page + Passive Attribution + Deck
        public bool HasKeyPage;
        public int KeyPageId;
        public string KeyPagePackageId = "";
        public List<LorIdDto> PassiveBookIds = new List<LorIdDto>();
        public List<LorIdDto> DeckCards = new List<LorIdDto>();
    }

    [Serializable]
    public class CoopPlayerProfile
    {
        public string PlayerId;
        public string LastKnownName;
        public int FloorAffinity; // SephirahType
        public int ExtraAssistants;

        // Per-player saved appearance (legacy field kept for backward compatibility)
        public PlayerAppearanceDto Appearance;

        // Full per-unit saved loadouts (Main unit + Assistant #0, #1, ...)
        public UnitLoadoutProfileDto MainLoadout = new UnitLoadoutProfileDto();
        public List<UnitLoadoutProfileDto> AssistantLoadouts = new List<UnitLoadoutProfileDto>();

        // Legacy fields kept for backward compatibility
        public int KeyPageId;
        public List<int> DeckCardIds = new List<int>();
        public List<int> PassiveIds = new List<int>();

        public string LastSeenUtc;
    }

    [Serializable]
    public class ProfileDatabase
    {
        public List<CoopPlayerProfile> Profiles = new List<CoopPlayerProfile>();
    }

    /// <summary>
    /// Host-side persistent storage for player profiles (coop_profiles.json).
    /// </summary>
    public class ProfileStore
    {
        private ProfileDatabase _db = new ProfileDatabase();

        public static string ProfilesPath
        {
            get
            {
                string dir = Path.Combine(Application.persistentDataPath, "RuinaSimpleCoop");
                if (!Directory.Exists(dir))
                {
                    Directory.CreateDirectory(dir);
                }
                return Path.Combine(dir, "coop_profiles.json");
            }
        }

        public IReadOnlyList<CoopPlayerProfile> Profiles => _db.Profiles;

        public void Load()
        {
            try
            {
                string path = ProfilesPath;
                if (File.Exists(path))
                {
                    string raw = File.ReadAllText(path);
                    var loaded = PacketSerializer.Deserialize<ProfileDatabase>(raw);
                    if (loaded != null && loaded.Profiles != null)
                    {
                        _db = loaded;
                        return;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to load coop_profiles.json: {ex.Message}");
            }

            _db = new ProfileDatabase();
        }

        public void Save()
        {
            try
            {
                File.WriteAllText(ProfilesPath, PacketSerializer.Serialize(_db));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Failed to save coop_profiles.json: {ex.Message}");
            }
        }

        public CoopPlayerProfile Find(string playerId)
        {
            if (string.IsNullOrEmpty(playerId)) return null;
            for (int i = 0; i < _db.Profiles.Count; i++)
            {
                if (_db.Profiles[i].PlayerId == playerId)
                {
                    return _db.Profiles[i];
                }
            }
            return null;
        }

        public CoopPlayerProfile GetOrCreate(string playerId, string playerName)
        {
            var existing = Find(playerId);
            if (existing != null)
            {
                if (!string.IsNullOrWhiteSpace(playerName))
                {
                    existing.LastKnownName = playerName;
                }
                existing.LastSeenUtc = DateTime.UtcNow.ToString("o");
                return existing;
            }

            var created = new CoopPlayerProfile
            {
                PlayerId = playerId,
                LastKnownName = string.IsNullOrWhiteSpace(playerName) ? "Player" : playerName,
                FloorAffinity = (int)SephirahType.None,
                ExtraAssistants = 0,
                KeyPageId = 0,
                LastSeenUtc = DateTime.UtcNow.ToString("o")
            };
            _db.Profiles.Add(created);
            Save();
            return created;
        }

        public void Upsert(string playerId, string playerName, SephirahType floorAffinity, int extraAssistants)
        {
            if (string.IsNullOrEmpty(playerId)) return;

            var profile = GetOrCreate(playerId, playerName);
            profile.LastKnownName = string.IsNullOrWhiteSpace(playerName) ? profile.LastKnownName : playerName;
            profile.FloorAffinity = (int)floorAffinity;
            profile.ExtraAssistants = Math.Max(0, extraAssistants);
            profile.LastSeenUtc = DateTime.UtcNow.ToString("o");
            Save();
        }

        public void UpsertAppearance(string playerId, string playerName, PlayerAppearanceDto appearance)
        {
            if (string.IsNullOrEmpty(playerId) || appearance == null) return;

            var profile = GetOrCreate(playerId, playerName);
            profile.Appearance = appearance;
            if (profile.MainLoadout == null) profile.MainLoadout = new UnitLoadoutProfileDto();
            profile.MainLoadout.Appearance = appearance;
            profile.LastSeenUtc = DateTime.UtcNow.ToString("o");
            Save();
        }

        public UnitLoadoutProfileDto GetOrCreateUnitLoadout(CoopPlayerProfile profile, bool isExtraAssistant, int assistantOrdinal)
        {
            if (profile == null) return null;

            if (!isExtraAssistant)
            {
                if (profile.MainLoadout == null)
                {
                    profile.MainLoadout = new UnitLoadoutProfileDto();
                }
                if (profile.MainLoadout.Appearance == null && profile.Appearance != null)
                {
                    profile.MainLoadout.Appearance = profile.Appearance;
                }
                return profile.MainLoadout;
            }

            if (profile.AssistantLoadouts == null)
            {
                profile.AssistantLoadouts = new List<UnitLoadoutProfileDto>();
            }
            int idx = Math.Max(0, assistantOrdinal);
            while (profile.AssistantLoadouts.Count <= idx)
            {
                profile.AssistantLoadouts.Add(new UnitLoadoutProfileDto());
            }
            if (profile.AssistantLoadouts[idx] == null)
            {
                profile.AssistantLoadouts[idx] = new UnitLoadoutProfileDto();
            }
            return profile.AssistantLoadouts[idx];
        }
    }
}
