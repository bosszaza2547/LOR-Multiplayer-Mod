using System;
using System.Collections.Generic;
using System.IO;
using RuinaSimpleCoop.Network;
using UnityEngine;

namespace RuinaSimpleCoop.Config
{
    [Serializable]
    public class DialogueEntryDto
    {
        public int DialogType; // (int)LOR_XML.DialogType
        public bool IsCustom;
        public string XmlId = "";
        public string Text = "";
    }

    [Serializable]
    public class PlayerAppearanceDto
    {
        public bool HasCustomAppearance;
        public bool UseCustomData = true;
        public string CustomName = "";
        public bool HasTitleIds;
        public int NameId;
        public int PrefixId;
        public int PostfixId;
        public int UnitGender;     // (int)Gender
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

        // Core Page Projection & Workshop Skin (synced alongside appearance across all floors)
        public bool ProjectionSynced;
        public bool HasCustomBook;
        public int CustomBookId;
        public string CustomBookPackageId = "";
        public string WorkshopSkin = "";

        // Battle Dialogues (START_BATTLE, BATTLE_VICTORY, DEATH, COLLEAGUE_DEATH, KILLS_OPPONENT)
        public List<DialogueEntryDto> Dialogues = new List<DialogueEntryDto>();
    }

    [Serializable]
    public class LorIdDto
    {
        public int Id;
        public string PackageId = "";
    }

    [Serializable]
    public class DeckTabDto
    {
        public int DeckIndex;
        public List<LorIdDto> Cards = new List<LorIdDto>();
    }

    [Serializable]
    public class FloorCombatLoadoutDto
    {
        public int Sephirah; // (int)SephirahType
        public bool HasKeyPage;
        public bool IsNativeBlackSilenceBook;
        public int KeyPageId;
        public string KeyPagePackageId = "";
        public int CurrentDeckIndex;
        public List<LorIdDto> PassiveBookIds = new List<LorIdDto>();
        public bool HasActivatedPassiveFilter;
        public List<LorIdDto> ActivatedPassiveIds = new List<LorIdDto>();
        public List<DeckTabDto> Decks = new List<DeckTabDto>();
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

        // Appearance Projection (Custom Skin / Core Book skin — shared across all floors)
        public bool HasCustomBook;
        public int CustomBookId;
        public string CustomBookPackageId = "";
        public string WorkshopSkin = "";

        // Per-floor Key Page + Passive Attribution + Multi-Deck Combat Pages
        public List<FloorCombatLoadoutDto> FloorLoadouts = new List<FloorCombatLoadoutDto>();

        // Legacy single-floor fields kept for automatic migration of older coop_profiles.json files
        public bool HasKeyPage;
        public int KeyPageId;
        public string KeyPagePackageId = "";
        public List<LorIdDto> PassiveBookIds = new List<LorIdDto>();
        public List<LorIdDto> DeckCards = new List<LorIdDto>();

        public FloorCombatLoadoutDto FindFloorLoadout(SephirahType floor)
        {
            if (FloorLoadouts == null) return null;
            int target = (int)floor;
            for (int i = 0; i < FloorLoadouts.Count; i++)
            {
                if (FloorLoadouts[i] != null && FloorLoadouts[i].Sephirah == target)
                {
                    return FloorLoadouts[i];
                }
            }
            return null;
        }

        public FloorCombatLoadoutDto GetOrCreateFloorLoadout(SephirahType floor)
        {
            if (FloorLoadouts == null) FloorLoadouts = new List<FloorCombatLoadoutDto>();
            var existing = FindFloorLoadout(floor);
            if (existing != null) return existing;

            var created = new FloorCombatLoadoutDto { Sephirah = (int)floor };
            FloorLoadouts.Add(created);
            return created;
        }

        public void MigrateLegacySingleFloorIfNeeded(SephirahType fallbackFloor = SephirahType.Keter)
        {
            if (!HasKeyPage) return;
            if (FloorLoadouts == null) FloorLoadouts = new List<FloorCombatLoadoutDto>();

            if (FloorLoadouts.Count == 0)
            {
                var migrated = new FloorCombatLoadoutDto
                {
                    Sephirah = (int)fallbackFloor,
                    HasKeyPage = true,
                    KeyPageId = KeyPageId,
                    KeyPagePackageId = KeyPagePackageId ?? "",
                    CurrentDeckIndex = 0,
                    PassiveBookIds = PassiveBookIds != null ? new List<LorIdDto>(PassiveBookIds) : new List<LorIdDto>()
                };
                if (DeckCards != null && DeckCards.Count > 0)
                {
                    migrated.Decks.Add(new DeckTabDto
                    {
                        DeckIndex = 0,
                        Cards = new List<LorIdDto>(DeckCards)
                    });
                }
                FloorLoadouts.Add(migrated);
            }

            HasKeyPage = false;
            KeyPageId = 0;
            KeyPagePackageId = "";
            PassiveBookIds?.Clear();
            DeckCards?.Clear();
        }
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
                profile.MainLoadout.MigrateLegacySingleFloorIfNeeded();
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
            profile.AssistantLoadouts[idx].MigrateLegacySingleFloorIfNeeded();
            return profile.AssistantLoadouts[idx];
        }
    }
}
