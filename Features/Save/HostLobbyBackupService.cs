using System;
using System.Collections.Generic;
using System.IO;
using GameSave;
using HarmonyLib;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Appearance;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Network;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Save
{
    [Serializable]
    public class HostUnitSnapshotDto
    {
        public int Sephirah;
        public int SlotIndex;
        public bool IsSephirahUnit;
        public string RawName = "";
        public int NameId;
        public int PrefixId;
        public int PostfixId;
        public int UnitGender;
        public int AppearanceType;

        public bool UseCustomData;
        public bool HasSpecialCustomId;
        public int SpecialCustomId;
        public string SpecialCustomPackageId = "";
        public PlayerAppearanceDto FullAppearance;
        public string DialogueSaveGzipB64 = "";

        public BattleSymbolStateDto BattleSymbols = new BattleSymbolStateDto();

        public bool HasCustomBook;
        public int CustomBookId;
        public string CustomBookPackageId = "";
        public string WorkshopSkin = "";

        public bool HasKeyPage;
        public bool IsNativeBlackSilenceBook;
        public int BookInstanceId = -1;
        public int KeyPageId;
        public string KeyPagePackageId = "";
        public int CurrentDeckIndex;
        public List<int> PassiveBookInstanceIds = new List<int>();
        public List<LorIdDto> PassiveBookClassIds = new List<LorIdDto>();
        public bool HasActivatedPassiveFilter;
        public List<LorIdDto> ActivatedPassiveIds = new List<LorIdDto>();
        public List<DeckTabDto> Decks = new List<DeckTabDto>();
    }

    [Serializable]
    public class HostPreLobbyBackupDto
    {
        public string CapturedUtc = "";
        public List<HostUnitSnapshotDto> Units = new List<HostUnitSnapshotDto>();
    }

    /// <summary>
    /// Captures all Host single-player librarian loadouts (slots 0..4 across every opened floor)
    /// before starting a Co-op lobby, clears all slots into the shared inventory for Co-op profiles,
    /// and restores Host's exact single-player setups upon closing the lobby (or recovering from a crash).
    /// </summary>
    public static class HostLobbyBackupService
    {
        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");
        private static readonly AccessTools.FieldRef<UnitDataModel, string> UnitRawNameRef =
            AccessTools.FieldRefAccess<UnitDataModel, string>("_name");
        private static readonly AccessTools.FieldRef<UnitDataModel, int> UnitNameIdRef =
            AccessTools.FieldRefAccess<UnitDataModel, int>("_nameID");
        private static readonly AccessTools.FieldRef<UnitDataModel, int> UnitPrefixIdRef =
            AccessTools.FieldRefAccess<UnitDataModel, int>("prefixID");
        private static readonly AccessTools.FieldRef<UnitDataModel, int> UnitPostfixIdRef =
            AccessTools.FieldRefAccess<UnitDataModel, int>("postfixID");
        private static readonly AccessTools.FieldRef<UnitDataModel, Gender> UnitGenderRef =
            AccessTools.FieldRefAccess<UnitDataModel, Gender>("gender");
        private static readonly AccessTools.FieldRef<GiftInventory, List<GiftModel>> GiftEquippedListRef =
            AccessTools.FieldRefAccess<GiftInventory, List<GiftModel>>("_equippedList");
        private static readonly AccessTools.FieldRef<GiftInventory, List<GiftModel>> GiftUnequippedListRef =
            AccessTools.FieldRefAccess<GiftInventory, List<GiftModel>>("_unequippedList");

        private static HostPreLobbyBackupDto _activeBackup;
        private static bool _checkedStartupCrashRecovery;

        // Tracks Battle Symbols temporarily injected onto units across floors during Co-op sharing
        // so floor-exclusive E.G.O symbols don't permanently pollute other floors in single-player saves.
        private static readonly Dictionary<UnitDataModel, HashSet<int>> TempCoopInjectedGifts =
            new Dictionary<UnitDataModel, HashSet<int>>();

        public static string BackupFilePath =>
            Path.Combine(
                Path.GetDirectoryName(ProfileStore.ProfilesPath) ?? Application.persistentDataPath,
                "host_pre_lobby_backup.json");

        public static bool HasActiveBackup => _activeBackup != null;

        public static void NotifyLegitimateGiftEarned(GiftInventory inv, int giftId)
        {
            if (inv == null || CoopSessionState.IsApplyingNetworkSync) return;
            foreach (var kv in TempCoopInjectedGifts)
            {
                if (kv.Key != null && ReferenceEquals(kv.Key.giftInventory, inv))
                {
                    kv.Value.Remove(giftId);
                    break;
                }
            }
        }

        /// <summary>
        /// Called once in Offline mode once LibraryModel is loaded. If a previous Co-op Host session
        /// crashed or exited after an auto-save without running RestoreHostPreLobbyState(), recovers it cleanly.
        /// </summary>
        public static void TryRecoverCrashBackupIfPresent()
        {
            if (_checkedStartupCrashRecovery) return;
            if (CoopSessionState.Role != CoopRole.Offline) return;
            if (LibraryModel.Instance == null || global::UI.UIController.Instance == null) return;

            var opened = LibraryModel.Instance.GetOpenedFloorList();
            if (opened == null || opened.Count == 0) return;

            _checkedStartupCrashRecovery = true;
            if (!File.Exists(BackupFilePath)) return;

            Debug.Log("[RuinaSimpleCoop] Detected lingering host_pre_lobby_backup.json from a previous unclosed session — recovering single-player loadouts...");
            RestoreHostPreLobbyState(flushSaveToDisk: true);
            FloorRosterService.RestoreNativeFloorUnitCounts();
        }

        public static void CaptureAndPrepareLobby()
        {
            if (LibraryModel.Instance == null) return;

            try
            {
                _checkedStartupCrashRecovery = true;
                if (_activeBackup == null)
                {
                    if (File.Exists(BackupFilePath))
                    {
                        string existingXml = File.ReadAllText(BackupFilePath);
                        var recovered = PacketSerializer.Deserialize<HostPreLobbyBackupDto>(existingXml);
                        if (recovered != null && recovered.Units != null && recovered.Units.Count > 0)
                        {
                            _activeBackup = recovered;
                            Debug.Log($"[RuinaSimpleCoop] Recovered existing Host pre-lobby backup ({_activeBackup.Units.Count} units).");
                        }
                    }

                    if (_activeBackup == null)
                    {
                        _activeBackup = CaptureAllFloors();
                        if (_activeBackup != null && _activeBackup.Units.Count > 0)
                        {
                            File.WriteAllText(BackupFilePath, PacketSerializer.Serialize(_activeBackup));
                            Debug.Log($"[RuinaSimpleCoop] Captured Host pre-lobby backup ({_activeBackup.Units.Count} units across all opened floors).");
                        }
                    }
                }

                // Clear ALL slots (0..4) across all opened floors into shared inventory so Host & Clients
                // load their Co-op profiles from a clean shared FCFS pool without single-player collisions.
                ClearAllSlotsToInventory();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] CaptureAndPrepareLobby warning: {ex.Message}");
            }
        }

        public static bool RestoreHostPreLobbyState(bool flushSaveToDisk = true)
        {
            try
            {
                if (_activeBackup == null && File.Exists(BackupFilePath))
                {
                    string raw = File.ReadAllText(BackupFilePath);
                    _activeBackup = PacketSerializer.Deserialize<HostPreLobbyBackupDto>(raw);
                }

                if (_activeBackup == null || _activeBackup.Units == null || _activeBackup.Units.Count == 0)
                {
                    TempCoopInjectedGifts.Clear();
                    return false;
                }

                if (LibraryModel.Instance == null) return false;

                CoopSessionState.IsApplyingNetworkSync = true;
                try
                {
                    // Pass 1: Unequip every unit's Key Page, Passives, Decks, Projections, and Battle Symbols
                    var floors = FloorRosterService.GetOpenedFloorsSafe();
                    for (int f = 0; f < floors.Count; f++)
                    {
                        var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                        if (rawUnits == null) continue;
                        for (int u = 0; u < rawUnits.Count; u++)
                        {
                            try { UnequipUnitCompletely(rawUnits[u]); }
                            catch (Exception ex) { Debug.LogWarning($"[RuinaSimpleCoop] Unequip pass warning ({floors[f].Sephirah} #{u}): {ex.Message}"); }
                        }
                    }

                    // Remove temporary cross-floor Co-op Battle Symbols before restoring exact single-player gifts
                    CleanupTempCoopInjectedGifts(_activeBackup.Units);

                    // Pass 2: Restore each unit independently so an error on one floor/unit NEVER aborts Keter or other floors
                    for (int i = 0; i < _activeBackup.Units.Count; i++)
                    {
                        var snap = _activeBackup.Units[i];
                        try
                        {
                            RestoreUnitSnapshot(snap);
                        }
                        catch (Exception ex)
                        {
                            Debug.LogWarning($"[RuinaSimpleCoop] RestoreUnitSnapshot warning (Sephirah={snap?.Sephirah} Slot={snap?.SlotIndex}): {ex.Message}");
                        }
                    }
                }
                finally
                {
                    CoopSessionState.IsApplyingNetworkSync = false;
                }

                _activeBackup = null;
                TempCoopInjectedGifts.Clear();
                if (File.Exists(BackupFilePath))
                {
                    try { File.Delete(BackupFilePath); } catch { }
                }

                if (flushSaveToDisk && SaveManager.Instance != null)
                {
                    try { SaveManager.Instance.SavePlayData(1, false); }
                    catch (Exception ex) { Debug.LogWarning($"[RuinaSimpleCoop] Post-restore SavePlayData warning: {ex.Message}"); }
                }

                Debug.Log("[RuinaSimpleCoop] Restored Host's pre-lobby librarian setups across all floors.");
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] RestoreHostPreLobbyState warning: {ex.Message}");
                return false;
            }
        }

        public static void UnequipUnitCompletely(UnitDataModel unit)
        {
            if (unit == null) return;

            CoopSessionState.IsApplyingNetworkSync = true;
            try
            {
                var book = unit.bookItem;
                if (book != null && !book.IsBasicBook())
                {
                    try { book.EmptyDeckToInventoryAll(); } catch { }
                    try
                    {
                        book.InitReservedDataForPassiveSuccession();
                        book.ReleaseAllEquipedPassiveBooks(origin: false);
                        book.ApplyPassiveSuccession();
                    }
                    catch { }
                    try { unit.EquipBook(null, false, false); } catch { }
                }
                else
                {
                    try { unit.EmptyDeckToInventoryAll(); } catch { }
                }

                if (UnitCustomBookItemRef != null)
                {
                    UnitCustomBookItemRef(unit) = null;
                }
                unit.workshopSkin = "";

                if (unit.giftInventory != null)
                {
                    try { unit.giftInventory.UnEquipAll(); } catch { }
                }
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        public static BattleSymbolStateDto CaptureBattleSymbols(UnitDataModel unit)
        {
            var dto = new BattleSymbolStateDto();
            if (unit == null || unit.giftInventory == null) return dto;

            dto.HasData = true;
            var all = unit.giftInventory.GetGifts();
            if (all != null)
            {
                for (int i = 0; i < all.Count; i++)
                {
                    var g = all[i];
                    if (g == null) continue;
                    int id = g.GetGiftClassInfoId();
                    if (!dto.UnlockedGiftIds.Contains(id)) dto.UnlockedGiftIds.Add(id);
                    if (!g.isShowEquipGift && !dto.HiddenGiftIds.Contains(id)) dto.HiddenGiftIds.Add(id);
                }
            }

            var equipped = unit.giftInventory.GetEquippedList();
            if (equipped != null)
            {
                for (int i = 0; i < equipped.Count; i++)
                {
                    var g = equipped[i];
                    if (g == null) continue;
                    int id = g.GetGiftClassInfoId();
                    if (!dto.EquippedGiftIds.Contains(id)) dto.EquippedGiftIds.Add(id);
                    if (!dto.UnlockedGiftIds.Contains(id)) dto.UnlockedGiftIds.Add(id);
                }
            }

            return dto;
        }

        public static void ApplyBattleSymbols(
            UnitDataModel unit,
            BattleSymbolStateDto dto,
            bool unlockFromDto,
            bool refreshRenderer = false,
            bool trackTempCoopUnlocks = false)
        {
            if (unit == null || unit.giftInventory == null || dto == null || !dto.HasData) return;

            var inv = unit.giftInventory;
            var toUnlock = new HashSet<int>();
            if (unlockFromDto)
            {
                if (dto.UnlockedGiftIds != null)
                {
                    for (int i = 0; i < dto.UnlockedGiftIds.Count; i++) toUnlock.Add(dto.UnlockedGiftIds[i]);
                }
                if (dto.EquippedGiftIds != null)
                {
                    for (int i = 0; i < dto.EquippedGiftIds.Count; i++) toUnlock.Add(dto.EquippedGiftIds[i]);
                }
            }

            foreach (int id in toUnlock)
            {
                if (GiftXmlList.Instance != null && GiftXmlList.Instance.GetData(id) == null) continue;
                if (!inv.AlreadyGained(id))
                {
                    try
                    {
                        inv.AddGift(id);
                        if (trackTempCoopUnlocks)
                        {
                            if (!TempCoopInjectedGifts.TryGetValue(unit, out var set))
                            {
                                set = new HashSet<int>();
                                TempCoopInjectedGifts[unit] = set;
                            }
                            set.Add(id);
                        }
                    }
                    catch { }
                }
            }

            try { inv.UnEquipAll(); } catch { }

            var allGifts = inv.GetGifts();
            if (allGifts == null) return;

            var hiddenSet = new HashSet<int>(dto.HiddenGiftIds ?? new List<int>());
            var equippedSet = new HashSet<int>(dto.EquippedGiftIds ?? new List<int>());

            for (int i = 0; i < allGifts.Count; i++)
            {
                var g = allGifts[i];
                if (g == null) continue;
                int id = g.GetGiftClassInfoId();
                if (equippedSet.Contains(id))
                {
                    // GiftInventory.Equip(g) unconditionally sets g.isShowEquipGift = true at the end!
                    // Always restore isShowEquipGift AFTER calling Equip(g).
                    try { inv.Equip(g); } catch { }
                }
                g.isShowEquipGift = !hiddenSet.Contains(id);
            }

            if (refreshRenderer &&
                !BattleSync.BattleTurnSyncService.IsBattleActive &&
                global::UI.UICharacterRenderer.Instance != null &&
                global::UI.UICharacterRenderer.Instance.isActiveAndEnabled &&
                global::UI.UIController.Instance != null &&
                unit.OwnerSephirah == global::UI.UIController.Instance.CurrentSephirah)
            {
                try { global::UI.UICharacterRenderer.Instance.OnUpdateCharacterGift(unit); } catch { }
            }
        }

        public static List<LorIdDto> CaptureActivatedPassiveIds(BookModel book)
        {
            var result = new List<LorIdDto>();
            if (book == null) return result;
            try
            {
                var activeList = book.GetPassiveInfoList(onlyActivated: true);
                if (activeList != null)
                {
                    for (int i = 0; i < activeList.Count; i++)
                    {
                        var pid = activeList[i]?.passive?.id;
                        if (pid != null && pid != LorId.None)
                        {
                            result.Add(new LorIdDto { Id = pid.id, PackageId = pid.packageId ?? "" });
                        }
                    }
                }
            }
            catch { }
            return result;
        }

        public static void ApplyPassiveFilterIfSpecified(BookModel targetBook, bool hasFilter, List<LorIdDto> activatedIds)
        {
            if (targetBook == null || !hasFilter || activatedIds == null) return;
            try
            {
                var allowed = new HashSet<LorId>();
                for (int i = 0; i < activatedIds.Count; i++)
                {
                    if (activatedIds[i] != null)
                    {
                        allowed.Add(MakeLorId(activatedIds[i].PackageId, activatedIds[i].Id));
                    }
                }

                var models = targetBook.GetPassiveModelList();
                if (models == null) return;

                for (int i = 0; i < models.Count; i++)
                {
                    var pm = models[i];
                    var cur = pm?.reservedData?.currentpassive;
                    if (cur != null && cur.id != null && !allowed.Contains(cur.id))
                    {
                        try { targetBook.ReleasePassive(pm, origin: false); } catch { }
                    }
                }
            }
            catch { }
        }

        private static void ClearAllSlotsToInventory()
        {
            var floors = FloorRosterService.GetOpenedFloorsSafe();
            for (int f = 0; f < floors.Count; f++)
            {
                var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                if (rawUnits == null) continue;
                for (int u = 0; u < rawUnits.Count; u++)
                {
                    UnequipUnitCompletely(rawUnits[u]);
                }
            }
        }

        private static void CleanupTempCoopInjectedGifts(List<HostUnitSnapshotDto> backupUnits)
        {
            if (TempCoopInjectedGifts.Count == 0) return;

            var preLobbyUnlockedByUnit = new Dictionary<UnitDataModel, HashSet<int>>();
            if (backupUnits != null && LibraryModel.Instance != null)
            {
                for (int i = 0; i < backupUnits.Count; i++)
                {
                    var b = backupUnits[i];
                    if (b == null) continue;
                    var floor = LibraryModel.Instance.GetFloor((SephirahType)b.Sephirah);
                    var raw = FloorRosterService.GetRawUnitDataList(floor);
                    if (raw == null || b.SlotIndex < 0 || b.SlotIndex >= raw.Count || raw[b.SlotIndex] == null) continue;
                    preLobbyUnlockedByUnit[raw[b.SlotIndex]] = new HashSet<int>(b.BattleSymbols?.UnlockedGiftIds ?? new List<int>());
                }
            }

            foreach (var kv in TempCoopInjectedGifts)
            {
                var unit = kv.Key;
                var injected = kv.Value;
                if (unit?.giftInventory == null || injected == null || injected.Count == 0) continue;

                preLobbyUnlockedByUnit.TryGetValue(unit, out var origSet);
                try { unit.giftInventory.UnEquipAll(); } catch { }

                var unequipped = GiftUnequippedListRef != null ? GiftUnequippedListRef(unit.giftInventory) : null;
                var equipped = GiftEquippedListRef != null ? GiftEquippedListRef(unit.giftInventory) : null;

                unequipped?.RemoveAll(g => g != null && injected.Contains(g.GetGiftClassInfoId()) && (origSet == null || !origSet.Contains(g.GetGiftClassInfoId())));
                equipped?.RemoveAll(g => g != null && injected.Contains(g.GetGiftClassInfoId()) && (origSet == null || !origSet.Contains(g.GetGiftClassInfoId())));
            }
        }

        private static HostPreLobbyBackupDto CaptureAllFloors()
        {
            var backup = new HostPreLobbyBackupDto { CapturedUtc = DateTime.UtcNow.ToString("o") };
            var floors = FloorRosterService.GetOpenedFloorsSafe();
            for (int f = 0; f < floors.Count; f++)
            {
                var floor = floors[f];
                var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                if (rawUnits == null) continue;

                for (int u = 0; u < rawUnits.Count; u++)
                {
                    if (rawUnits[u] == null) continue;
                    backup.Units.Add(CaptureUnitSnapshot(floor.Sephirah, u, rawUnits[u]));
                }
            }
            return backup;
        }

        private static HostUnitSnapshotDto CaptureUnitSnapshot(SephirahType sep, int slotIdx, UnitDataModel unit)
        {
            if (unit.isSephirah)
            {
                PlayerAppearanceService.BackupPatronSpecialId(unit);
            }

            bool useCustom = unit.customizeData != null && PlayerAppearanceService.GetUseCustomData(unit.customizeData);
            var snap = new HostUnitSnapshotDto
            {
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                IsSephirahUnit = unit.isSephirah,
                RawName = UnitRawNameRef != null ? (UnitRawNameRef(unit) ?? "") : "",
                NameId = UnitNameIdRef != null ? UnitNameIdRef(unit) : 0,
                PrefixId = UnitPrefixIdRef != null ? UnitPrefixIdRef(unit) : 0,
                PostfixId = UnitPostfixIdRef != null ? UnitPostfixIdRef(unit) : 0,
                UnitGender = UnitGenderRef != null ? (int)UnitGenderRef(unit) : (int)unit.appearanceType,
                AppearanceType = (int)unit.appearanceType,
                UseCustomData = useCustom,
                // Always capture full customizeData (hair, face, colors, height) even when _bUseCustomData == false!
                FullAppearance = PlayerAppearanceService.CaptureFromUnit(unit),
                BattleSymbols = CaptureBattleSymbols(unit),
                WorkshopSkin = unit.workshopSkin ?? ""
            };

            if (unit.battleDialogModel != null)
            {
                try { snap.DialogueSaveGzipB64 = HostSaveSnapshotService.SerializeSaveData(unit.battleDialogModel.GetSaveData()); }
                catch { }
            }

            if (unit.customizeData != null && unit.customizeData.specialCustomID != null && unit.customizeData.specialCustomID != LorId.None)
            {
                snap.HasSpecialCustomId = true;
                snap.SpecialCustomId = unit.customizeData.specialCustomID.id;
                snap.SpecialCustomPackageId = unit.customizeData.specialCustomID.packageId ?? "";
            }

            var customBook = unit.GetCustomBookItemData();
            if (customBook != null)
            {
                var cid = customBook.GetBookClassInfoId();
                if (cid != null && cid != LorId.None)
                {
                    snap.HasCustomBook = true;
                    snap.CustomBookId = cid.id;
                    snap.CustomBookPackageId = cid.packageId ?? "";
                }
            }

            var book = unit.bookItem;
            if (book != null && (!book.IsBasicBook() || ReferenceEquals(book, unit.blackSilenceBook)))
            {
                var bid = book.GetBookClassInfoId();
                snap.HasKeyPage = true;
                snap.IsNativeBlackSilenceBook = ReferenceEquals(book, unit.blackSilenceBook);
                snap.BookInstanceId = UnitOwnershipService.GetBookInstanceId(book);
                snap.KeyPageId = bid != null ? bid.id : 0;
                snap.KeyPagePackageId = bid != null ? (bid.packageId ?? "") : "";
                snap.CurrentDeckIndex = book.GetCurrentDeckIndex();

                var passiveBooks = book.GetEquipedBookList(origin: false);
                if (passiveBooks != null)
                {
                    for (int i = 0; i < passiveBooks.Count; i++)
                    {
                        var pb = passiveBooks[i];
                        if (pb == null) continue;
                        snap.PassiveBookInstanceIds.Add(UnitOwnershipService.GetBookInstanceId(pb));
                        var pbid = pb.GetBookClassInfoId();
                        snap.PassiveBookClassIds.Add(new LorIdDto
                        {
                            Id = pbid != null ? pbid.id : 0,
                            PackageId = pbid != null ? (pbid.packageId ?? "") : ""
                        });
                    }
                }

                snap.HasActivatedPassiveFilter = true;
                snap.ActivatedPassiveIds = CaptureActivatedPassiveIds(book);

                var decks = book.GetDeckAll_nocopy();
                if (decks != null)
                {
                    for (int d = 0; d < decks.Count; d++)
                    {
                        var cards = book.GetCardListByIndex(d);
                        if (cards == null || cards.Count == 0) continue;
                        var deckSnap = new DeckTabDto { DeckIndex = d };
                        for (int c = 0; c < cards.Count; c++)
                        {
                            if (cards[c]?.id == null) continue;
                            deckSnap.Cards.Add(new LorIdDto
                            {
                                Id = cards[c].id.id,
                                PackageId = cards[c].id.packageId ?? ""
                            });
                        }
                        snap.Decks.Add(deckSnap);
                    }
                }
            }

            return snap;
        }

        private static void RestoreUnitSnapshot(HostUnitSnapshotDto snap)
        {
            if (snap == null || LibraryModel.Instance == null) return;

            var floor = LibraryModel.Instance.GetFloor((SephirahType)snap.Sephirah);
            var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
            if (rawUnits == null || snap.SlotIndex < 0 || snap.SlotIndex >= rawUnits.Count) return;

            var unit = rawUnits[snap.SlotIndex];
            if (unit == null) return;

            // 1. Appearance, Name, Title (Prefix/Postfix), Gender, and Battle Dialogues
            try
            {
                if (snap.FullAppearance != null)
                {
                    PlayerAppearanceService.ApplyCustomizeFieldsOnly(unit, snap.FullAppearance);
                }

                if (unit.customizeData != null)
                {
                    if (unit.isSephirah && ! (snap.UseCustomData && !snap.HasSpecialCustomId))
                    {
                        if (snap.HasSpecialCustomId)
                        {
                            unit.customizeData.specialCustomID = MakeLorId(snap.SpecialCustomPackageId, snap.SpecialCustomId);
                            unit.customizeData.SetCustomData(true);
                        }
                        else
                        {
                            PlayerAppearanceService.TryRestoreNativePatronCustomizeData(unit);
                        }
                    }
                    else
                    {
                        PlayerAppearanceService.SetUseCustomData(unit.customizeData, snap.UseCustomData);
                        unit.customizeData.specialCustomID = snap.HasSpecialCustomId
                            ? MakeLorId(snap.SpecialCustomPackageId, snap.SpecialCustomId)
                            : LorId.None;
                    }
                }

                if (UnitGenderRef != null) UnitGenderRef(unit) = (Gender)snap.UnitGender;
                unit.appearanceType = (Gender)snap.AppearanceType;
                if (UnitNameIdRef != null) UnitNameIdRef(unit) = snap.NameId;
                if (UnitPrefixIdRef != null) UnitPrefixIdRef(unit) = snap.PrefixId;
                if (UnitPostfixIdRef != null) UnitPostfixIdRef(unit) = snap.PostfixId;
                if (UnitRawNameRef != null) UnitRawNameRef(unit) = snap.RawName ?? "";
                unit.ResetTempName();

                if (!string.IsNullOrEmpty(snap.DialogueSaveGzipB64) && unit.battleDialogModel != null)
                {
                    var dlgSave = HostSaveSnapshotService.DeserializeSaveData(snap.DialogueSaveGzipB64);
                    if (dlgSave != null) unit.battleDialogModel.LoadFromSaveData(dlgSave);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Restore appearance warning ({(SephirahType)snap.Sephirah} #{snap.SlotIndex}): {ex.Message}");
            }

            // 2. Battle Symbols (do NOT touch UICharacterRenderer inside the multi-floor restore loop)
            try
            {
                ApplyBattleSymbols(unit, snap.BattleSymbols, unlockFromDto: true, refreshRenderer: false, trackTempCoopUnlocks: false);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Restore Battle Symbols warning ({(SephirahType)snap.Sephirah} #{snap.SlotIndex}): {ex.Message}");
            }

            // 3. Key Page + Passives + Multi-Decks
            if (snap.HasKeyPage)
            {
                try
                {
                    BookModel book = null;
                    if (snap.IsNativeBlackSilenceBook && unit.blackSilenceBook != null)
                    {
                        book = unit.blackSilenceBook;
                    }
                    else if (BookInventoryModel.Instance != null)
                    {
                        if (snap.BookInstanceId >= 0)
                        {
                            var byInst = BookInventoryModel.Instance.GetBookByInstanceId(snap.BookInstanceId);
                            if (byInst != null && UnitOwnershipService.GetBookOwner(byInst) == null)
                            {
                                book = byInst;
                            }
                        }
                        if (book == null)
                        {
                            book = FindAvailableBookByClassId(MakeLorId(snap.KeyPagePackageId, snap.KeyPageId));
                        }
                    }

                    if (book != null)
                    {
                        if (book.ClassInfo != null) book.ClassInfo.canNotEquip = false;
                        unit.EquipBook(book, false, true);

                        // Restore Passive Attribution + Activated Filter
                        if (snap.PassiveBookInstanceIds != null && snap.PassiveBookInstanceIds.Count > 0)
                        {
                            try
                            {
                                book.InitReservedDataForPassiveSuccession();
                                book.ReleaseAllEquipedPassiveBooks(origin: false);
                                var picked = new HashSet<BookModel> { book };
                                for (int i = 0; i < snap.PassiveBookInstanceIds.Count; i++)
                                {
                                    BookModel pBook = BookInventoryModel.Instance.GetBookByInstanceId(snap.PassiveBookInstanceIds[i]);
                                    if (pBook != null && (UnitOwnershipService.GetBookOwner(pBook) != null || pBook.GetGiveBookModel() != null || picked.Contains(pBook)))
                                    {
                                        pBook = null;
                                    }
                                    if (pBook == null && snap.PassiveBookClassIds != null && i < snap.PassiveBookClassIds.Count)
                                    {
                                        var dto = snap.PassiveBookClassIds[i];
                                        pBook = FindAvailableBookByClassId(MakeLorId(dto.PackageId, dto.Id), picked);
                                    }
                                    if (pBook != null)
                                    {
                                        book.EquipGivePassiveBook(pBook);
                                        picked.Add(pBook);
                                    }
                                }
                                ApplyPassiveFilterIfSpecified(book, snap.HasActivatedPassiveFilter, snap.ActivatedPassiveIds);
                                book.ApplyPassiveSuccession();
                            }
                            catch (Exception ex)
                            {
                                Debug.LogWarning($"[RuinaSimpleCoop] Restore passives warning ({(SephirahType)snap.Sephirah} #{snap.SlotIndex}): {ex.Message}");
                            }
                        }

                        // Restore Multi-Decks
                        if (snap.Decks != null && snap.Decks.Count > 0)
                        {
                            try
                            {
                                book.EmptyDeckToInventoryAll();
                                for (int d = 0; d < snap.Decks.Count; d++)
                                {
                                    var deckSnap = snap.Decks[d];
                                    if (deckSnap?.Cards == null) continue;
                                    book.ChangeDeck(deckSnap.DeckIndex);
                                    for (int c = 0; c < deckSnap.Cards.Count; c++)
                                    {
                                        var cardDto = deckSnap.Cards[c];
                                        if (cardDto == null) continue;
                                        unit.AddCardFromInventory(MakeLorId(cardDto.PackageId, cardDto.Id));
                                    }
                                }
                                book.ChangeDeck(snap.CurrentDeckIndex);
                            }
                            catch (Exception ex)
                            {
                                Debug.LogWarning($"[RuinaSimpleCoop] Restore deck warning ({(SephirahType)snap.Sephirah} #{snap.SlotIndex}): {ex.Message}");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] Restore Key Page warning ({(SephirahType)snap.Sephirah} #{snap.SlotIndex}): {ex.Message}");
                }
            }

            // 4. Appearance Projection & Workshop Skin (applied AFTER EquipBook so nothing clears it)
            try
            {
                if (snap.HasCustomBook && BookXmlList.Instance != null)
                {
                    var xmlInfo = BookXmlList.Instance.GetData(MakeLorId(snap.CustomBookPackageId, snap.CustomBookId));
                    if (xmlInfo != null)
                    {
                        xmlInfo.canNotEquip = false;
                        var customBook = new BookModel(xmlInfo);
                        if (UnitCustomBookItemRef != null)
                            UnitCustomBookItemRef(unit) = customBook;
                        else
                            unit.EquipCustomCoreBook(customBook);
                    }
                }
                else if (UnitCustomBookItemRef != null)
                {
                    UnitCustomBookItemRef(unit) = null;
                }

                unit.workshopSkin = snap.WorkshopSkin ?? "";
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] Restore projection warning ({(SephirahType)snap.Sephirah} #{snap.SlotIndex}): {ex.Message}");
            }
        }

        public static BookModel FindAvailableBookByClassId(LorId classId, HashSet<BookModel> exclude = null)
        {
            if (classId == null || BookInventoryModel.Instance == null) return null;
            var allBooks = BookInventoryModel.Instance.GetBookListAll();
            if (allBooks == null) return null;

            for (int i = 0; i < allBooks.Count; i++)
            {
                var b = allBooks[i];
                if (b == null || b.IsBasicBook()) continue;
                if (exclude != null && exclude.Contains(b)) continue;
                var bid = b.GetBookClassInfoId();
                if (bid != null && bid == classId && UnitOwnershipService.GetBookOwner(b) == null && b.GetGiveBookModel() == null)
                {
                    return b;
                }
            }
            return null;
        }

        public static LorId MakeLorId(string packageId, int id)
        {
            return string.IsNullOrEmpty(packageId) ? new LorId(id) : new LorId(packageId, id);
        }
    }
}
