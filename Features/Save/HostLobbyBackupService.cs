using System;
using System.Collections.Generic;
using System.IO;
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
    public class HostDeckSnapshotDto
    {
        public int DeckIndex;
        public List<LorIdDto> Cards = new List<LorIdDto>();
    }

    [Serializable]
    public class HostUnitSnapshotDto
    {
        public int Sephirah;
        public int SlotIndex;
        public bool IsSephirahUnit;
        public string RawName = "";
        public int AppearanceType;

        public bool UseCustomData;
        public bool HasSpecialCustomId;
        public int SpecialCustomId;
        public string SpecialCustomPackageId = "";
        public PlayerAppearanceDto Appearance;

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
        public List<HostDeckSnapshotDto> Decks = new List<HostDeckSnapshotDto>();
    }

    [Serializable]
    public class HostPreLobbyBackupDto
    {
        public string CapturedUtc = "";
        public List<HostUnitSnapshotDto> Units = new List<HostUnitSnapshotDto>();
    }

    /// <summary>
    /// Captures all Host librarian loadouts (slots 0..4 across every opened floor) before starting
    /// a Co-op lobby, clears slots 1..4 into the shared inventory for joining friends, and restores
    /// Host's exact pre-lobby setups upon closing the lobby — while preserving all newly earned
    /// stage progress, cards, Key Pages, and unlocked Battle Symbols.
    /// </summary>
    public static class HostLobbyBackupService
    {
        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");

        private static readonly AccessTools.FieldRef<UnitDataModel, string> UnitRawNameRef =
            AccessTools.FieldRefAccess<UnitDataModel, string>("_name");

        private static HostPreLobbyBackupDto _activeBackup;

        public static string BackupFilePath =>
            Path.Combine(
                Path.GetDirectoryName(ProfileStore.ProfilesPath) ?? Application.persistentDataPath,
                $"host_pre_lobby_backup_{System.Diagnostics.Process.GetCurrentProcess().Id}.json");

        public static bool HasActiveBackup => _activeBackup != null;

        public static void CaptureAndPrepareLobby()
        {
            if (LibraryModel.Instance == null) return;

            try
            {
                if (_activeBackup == null)
                {
                    if (File.Exists(BackupFilePath))
                    {
                        // Recover backup from a previous crash so we never overwrite the clean pre-lobby setup
                        string existingJson = File.ReadAllText(BackupFilePath);
                        var recovered = PacketSerializer.Deserialize<HostPreLobbyBackupDto>(existingJson);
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
                            Debug.Log($"[RuinaSimpleCoop] Captured Host pre-lobby backup ({_activeBackup.Units.Count} units).");
                        }
                    }
                }

                // Clear Host's slots 1..4 into shared inventory so friends start with a clean shared pool
                // while Host's own slot #0 stays untouched.
                ClearNonHostSlotsToInventory();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] CaptureAndPrepareLobby warning: {ex.Message}");
            }
        }

        public static void RestoreHostPreLobbyState()
        {
            try
            {
                if (_activeBackup == null && File.Exists(BackupFilePath))
                {
                    string json = File.ReadAllText(BackupFilePath);
                    _activeBackup = PacketSerializer.Deserialize<HostPreLobbyBackupDto>(json);
                }

                if (_activeBackup == null || _activeBackup.Units == null || _activeBackup.Units.Count == 0)
                {
                    return;
                }

                if (LibraryModel.Instance == null) return;

                CoopSessionState.IsApplyingNetworkSync = true;
                try
                {
                    // Pass 1: Unequip every unit's Key Page, Passives, and Decks back to shared inventory
                    // so there are zero FCFS/ownership conflicts when re-equipping Host's original setups.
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

                    // Pass 2: Restore each unit's appearance, Battle Symbols, projection, Key Page, Passives, and Decks
                    for (int i = 0; i < _activeBackup.Units.Count; i++)
                    {
                        RestoreUnitSnapshot(_activeBackup.Units[i]);
                    }
                }
                finally
                {
                    CoopSessionState.IsApplyingNetworkSync = false;
                }

                _activeBackup = null;
                if (File.Exists(BackupFilePath))
                {
                    File.Delete(BackupFilePath);
                }

                Debug.Log("[RuinaSimpleCoop] Restored Host's pre-lobby librarian setups across all floors.");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] RestoreHostPreLobbyState warning: {ex.Message}");
            }
        }

        /// <summary>
        /// Cleanly returns a unit's equipped Deck cards, Passive Attribution source books,
        /// and Key Page back into the shared inventory without destroying any items.
        /// </summary>
        public static void UnequipUnitCompletely(UnitDataModel unit)
        {
            if (unit == null) return;

            bool prevSync = CoopSessionState.IsApplyingNetworkSync;
            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;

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
                CoopSessionState.IsApplyingNetworkSync = prevSync;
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

        public static void ApplyBattleSymbols(UnitDataModel unit, BattleSymbolStateDto dto, bool unlockFromDto)
        {
            if (unit == null || unit.giftInventory == null || dto == null || !dto.HasData) return;

            var inv = unit.giftInventory;
            if (unlockFromDto && dto.UnlockedGiftIds != null)
            {
                for (int i = 0; i < dto.UnlockedGiftIds.Count; i++)
                {
                    int id = dto.UnlockedGiftIds[i];
                    if (!inv.AlreadyGained(id))
                    {
                        inv.AddGift(id);
                    }
                }
            }

            inv.UnEquipAll();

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
                    // NOTE: GiftInventory.Equip(g) unconditionally sets g.isShowEquipGift = true at the end!
                    // Always set isShowEquipGift AFTER calling Equip(g) so hidden Battle Symbols stay hidden.
                    inv.Equip(g);
                }
                g.isShowEquipGift = !hiddenSet.Contains(id);
            }

            if (!BattleSync.BattleTurnSyncService.IsBattleActive &&
                global::UI.UICharacterRenderer.Instance != null &&
                global::UI.UICharacterRenderer.Instance.isActiveAndEnabled)
            {
                global::UI.UICharacterRenderer.Instance.OnUpdateCharacterGift(unit);
            }
        }

        private static void ClearNonHostSlotsToInventory()
        {
            var floors = FloorRosterService.GetOpenedFloorsSafe();
            for (int f = 0; f < floors.Count; f++)
            {
                var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                if (rawUnits == null) continue;
                for (int u = 1; u < rawUnits.Count; u++)
                {
                    UnequipUnitCompletely(rawUnits[u]);
                }
            }
        }

        private static HostPreLobbyBackupDto CaptureAllFloors()
        {
            var backup = new HostPreLobbyBackupDto
            {
                CapturedUtc = DateTime.UtcNow.ToString("o")
            };

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            for (int f = 0; f < floors.Count; f++)
            {
                var floor = floors[f];
                var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                if (rawUnits == null) continue;

                for (int u = 0; u < rawUnits.Count; u++)
                {
                    var unit = rawUnits[u];
                    if (unit == null) continue;
                    backup.Units.Add(CaptureUnitSnapshot(floor.Sephirah, u, unit));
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

            bool hasCustomPlayerLook = PlayerAppearanceService.HasPlayerCustomLook(unit);
            var snap = new HostUnitSnapshotDto
            {
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                IsSephirahUnit = unit.isSephirah,
                RawName = UnitRawNameRef != null ? (UnitRawNameRef(unit) ?? "") : "",
                AppearanceType = (int)unit.appearanceType,
                UseCustomData = hasCustomPlayerLook,
                Appearance = hasCustomPlayerLook ? PlayerAppearanceService.CaptureFromUnit(unit) : null,
                BattleSymbols = CaptureBattleSymbols(unit),
                WorkshopSkin = unit.workshopSkin ?? ""
            };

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

                var decks = book.GetDeckAll_nocopy();
                if (decks != null)
                {
                    for (int d = 0; d < decks.Count; d++)
                    {
                        var cards = book.GetCardListByIndex(d);
                        if (cards == null || cards.Count == 0) continue;
                        var deckSnap = new HostDeckSnapshotDto { DeckIndex = d };
                        for (int c = 0; c < cards.Count; c++)
                        {
                            if (cards[c] == null || cards[c].id == null) continue;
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

            // 1. Appearance & Name
            if (snap.UseCustomData && snap.Appearance != null)
            {
                PlayerAppearanceService.ApplyToUnit(unit, snap.Appearance);
            }
            else if (unit.customizeData != null)
            {
                if (unit.isSephirah)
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
                    PlayerAppearanceService.SetUseCustomData(unit.customizeData, false);
                    unit.customizeData.specialCustomID = snap.HasSpecialCustomId
                        ? MakeLorId(snap.SpecialCustomPackageId, snap.SpecialCustomId)
                        : LorId.None;
                }
            }

            unit.appearanceType = (Gender)snap.AppearanceType;
            if (UnitRawNameRef != null)
            {
                UnitRawNameRef(unit) = snap.RawName ?? "";
            }
            unit.ResetTempName();

            // 2. Battle Symbols (keeps newly unlocked gifts while restoring Host's equipped/hidden state)
            ApplyBattleSymbols(unit, snap.BattleSymbols, unlockFromDto: true);

            // 3. Appearance Projection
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
            if (!string.IsNullOrEmpty(snap.WorkshopSkin))
            {
                unit.workshopSkin = snap.WorkshopSkin;
            }

            // 4. Key Page + Passives + Decks
            if (!snap.HasKeyPage) return;

            BookModel book = null;
            if (snap.IsNativeBlackSilenceBook && unit.blackSilenceBook != null)
            {
                book = unit.blackSilenceBook;
            }
            else if (BookInventoryModel.Instance != null)
            {
                if (snap.BookInstanceId >= 0)
                {
                    book = BookInventoryModel.Instance.GetBookByInstanceId(snap.BookInstanceId);
                }
                if (book == null)
                {
                    book = FindAvailableBookByClassId(MakeLorId(snap.KeyPagePackageId, snap.KeyPageId));
                }
            }
            if (book == null) return;

            if (book.ClassInfo != null)
            {
                book.ClassInfo.canNotEquip = false;
            }
            unit.EquipBook(book, false, true);

            // Restore Passive Attribution
            if (snap.PassiveBookInstanceIds != null && snap.PassiveBookInstanceIds.Count > 0)
            {
                book.InitReservedDataForPassiveSuccession();
                book.ReleaseAllEquipedPassiveBooks(origin: false);
                for (int i = 0; i < snap.PassiveBookInstanceIds.Count; i++)
                {
                    BookModel pBook = BookInventoryModel.Instance.GetBookByInstanceId(snap.PassiveBookInstanceIds[i]);
                    if (pBook == null && snap.PassiveBookClassIds != null && i < snap.PassiveBookClassIds.Count)
                    {
                        var dto = snap.PassiveBookClassIds[i];
                        pBook = FindAvailableBookByClassId(MakeLorId(dto.PackageId, dto.Id));
                    }
                    if (pBook != null && !ReferenceEquals(pBook, book))
                    {
                        book.EquipGivePassiveBook(pBook);
                    }
                }
                book.ApplyPassiveSuccession();
            }

            // Restore Decks
            if (snap.Decks != null && snap.Decks.Count > 0)
            {
                book.EmptyDeckToInventoryAll();
                for (int d = 0; d < snap.Decks.Count; d++)
                {
                    var deckSnap = snap.Decks[d];
                    if (deckSnap == null || deckSnap.Cards == null) continue;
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
        }

        public static BookModel FindAvailableBookByClassId(LorId classId)
        {
            if (classId == null || BookInventoryModel.Instance == null) return null;
            var allBooks = BookInventoryModel.Instance.GetBookListAll();
            if (allBooks == null) return null;

            for (int i = 0; i < allBooks.Count; i++)
            {
                var b = allBooks[i];
                if (b == null || b.IsBasicBook()) continue;
                var bid = b.GetBookClassInfoId();
                if (bid != null && bid == classId && UnitOwnershipService.GetBookOwner(b) == null)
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
