using System;
using System.Collections.Generic;
using HarmonyLib;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Features.Save;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Appearance
{
    /// <summary>
    /// Manages full per-player / per-assistant profiles in coop_profiles.json:
    /// - Shared across all floors per unit: Appearance, Name, Title, Dialogues, Battle Symbols, Projection/Skin
    /// - Saved independently per floor (Malkuth..Keter): Key Page, Passive Attribution (+ toggles), Multi-Deck Combat Pages
    /// - Dynamically remaps slots whenever player join order or Extra Assistants change.
    /// </summary>
    public static class PlayerLoadoutProfileService
    {
        private sealed class SlotBinding
        {
            public string PlayerId;
            public string CleanPlayerName;
            public bool IsExtraAssistant;
            public int AssistantOrdinal;
            public string Key => $"{PlayerId}:{(IsExtraAssistant ? $"asst_{AssistantOrdinal}" : "main")}";
        }

        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");

        // Tracks which (PlayerId, IsExtraAssistant, AssistantOrdinal) currently occupies each lobby SlotIndex (0..4)
        private static readonly Dictionary<int, SlotBinding> ActiveSlotBindings = new Dictionary<int, SlotBinding>();
        private static ProfileStore _dirtyProfileStore;
        private static float _dirtyProfileFlushAt;

        public static void ResetSessionState()
        {
            FlushDirtyProfileImmediate();
            ActiveSlotBindings.Clear();
        }

        public static void MarkProfileDirty(ProfileStore store)
        {
            if (store == null) return;
            _dirtyProfileStore = store;
            _dirtyProfileFlushAt = Time.realtimeSinceStartup + 1.5f;
        }

        public static void TickFlushDirtyProfile()
        {
            if (_dirtyProfileStore == null) return;
            if (Time.realtimeSinceStartup >= _dirtyProfileFlushAt)
            {
                FlushDirtyProfileImmediate();
            }
        }

        public static void FlushDirtyProfileImmediate()
        {
            if (_dirtyProfileStore == null) return;
            var store = _dirtyProfileStore;
            _dirtyProfileStore = null;
            try { store.Save(); } catch { }
        }

        public static int ComputeAssistantOrdinal(int targetSlotIndex)
        {
            if (targetSlotIndex < 0 || targetSlotIndex >= CoopSessionState.Slots.Count) return 0;
            var target = CoopSessionState.Slots[targetSlotIndex];
            if (target == null || !target.IsExtraAssistant) return 0;

            int ordinal = 0;
            for (int i = 0; i < targetSlotIndex; i++)
            {
                var s = CoopSessionState.Slots[i];
                if (s != null && s.IsExtraAssistant && s.OwnerPlayerId == target.OwnerPlayerId)
                {
                    ordinal++;
                }
            }
            return ordinal;
        }

        private static string ResolveCleanPlayerName(string playerId, string fallbackSlotLabel)
        {
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var p = CoopSessionState.Players[i];
                if (p != null && p.PlayerId == playerId && !string.IsNullOrWhiteSpace(p.PlayerName))
                {
                    return p.PlayerName.Trim();
                }
            }
            return string.IsNullOrWhiteSpace(fallbackSlotLabel) ? "Librarian" : fallbackSlotLabel.Trim();
        }

        /// <summary>
        /// Synchronizes all active lobby slots (including Host Slot #0, remote Clients, and Extra Assistants).
        /// If any slot changed ownership due to player join/leave or +Asst/-Asst, saves its previous owner's
        /// state across all floors, clears the slot cleanly, and applies the new owner's profile across all floors.
        /// </summary>
        public static void HostSyncAllSlotProfiles(ProfileStore store)
        {
            if (CoopSessionState.Role != CoopRole.Host || store == null) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            var desiredBySlot = new Dictionary<int, SlotBinding>();
            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) continue;

                desiredBySlot[slot.SlotIndex] = new SlotBinding
                {
                    PlayerId = slot.OwnerPlayerId,
                    CleanPlayerName = ResolveCleanPlayerName(slot.OwnerPlayerId, slot.OwnerPlayerName),
                    IsExtraAssistant = slot.IsExtraAssistant,
                    AssistantOrdinal = ComputeAssistantOrdinal(s)
                };
            }

            CoopSessionState.IsApplyingNetworkSync = true;
            try
            {
                // Pass 1: Save & unequip any slot whose owner/role changed or was removed
                var existingKeys = new List<int>(ActiveSlotBindings.Keys);
                for (int i = 0; i < existingKeys.Count; i++)
                {
                    int slotIdx = existingKeys[i];
                    var oldBinding = ActiveSlotBindings[slotIdx];
                    if (desiredBySlot.TryGetValue(slotIdx, out var newBinding) && newBinding.Key == oldBinding.Key)
                    {
                        continue; // Still occupied by the exact same unit profile — keep live state intact
                    }

                    SaveAllFloorsForBinding(store, slotIdx, oldBinding, allowOverwriteWithBasicBook: true);
                    ClearSlotAcrossAllFloors(floors, slotIdx);
                    ActiveSlotBindings.Remove(slotIdx);
                }

                // Build floor application order with the currently active UI floor FIRST so limited (1-copy) Key Pages
                // always prioritize the floor the player is currently viewing if a legacy conflict ever exists.
                var orderedFloors = new List<LibraryFloorModel>(floors.Count);
                SephirahType currentUiSep = global::UI.UIController.Instance != null
                    ? global::UI.UIController.Instance.CurrentSephirah
                    : SephirahType.None;
                for (int f = 0; f < floors.Count; f++)
                {
                    if (floors[f] != null && floors[f].Sephirah == currentUiSep)
                    {
                        orderedFloors.Add(floors[f]);
                    }
                }
                for (int f = 0; f < floors.Count; f++)
                {
                    if (floors[f] != null && floors[f].Sephirah != currentUiSep)
                    {
                        orderedFloors.Add(floors[f]);
                    }
                }

                // Pass 2: Initialize new profiles (if first time) and apply to all newly bound / remapped slots
                foreach (var kv in desiredBySlot)
                {
                    int slotIdx = kv.Key;
                    var binding = kv.Value;
                    if (ActiveSlotBindings.ContainsKey(slotIdx)) continue;

                    // Ensure clean slate before applying profile to this slot across all floors
                    ClearSlotAcrossAllFloors(floors, slotIdx);

                    var profile = store.GetOrCreate(binding.PlayerId, binding.CleanPlayerName);
                    var dto = store.GetOrCreateUnitLoadout(profile, binding.IsExtraAssistant, binding.AssistantOrdinal);
                    EnsureUnitProfileInitialized(store, profile, dto, binding);

                    // 1. Apply shared cosmetics (Appearance, Name, Title, Dialogues, Battle Symbols, Projection) across all floors
                    for (int f = 0; f < orderedFloors.Count; f++)
                    {
                        var rawUnits = FloorRosterService.GetRawUnitDataList(orderedFloors[f]);
                        if (rawUnits == null || slotIdx >= rawUnits.Count || rawUnits[slotIdx] == null) continue;
                        ApplyCosmeticsToUnit(rawUnits[slotIdx], dto);
                    }

                    // 2. Apply per-floor Key Page + Passives + Multi-Deck across every opened floor (FCFS)
                    for (int f = 0; f < orderedFloors.Count; f++)
                    {
                        var floor = orderedFloors[f];
                        var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                        if (rawUnits == null || slotIdx >= rawUnits.Count || rawUnits[slotIdx] == null) continue;

                        var floorDto = dto.FindFloorLoadout(floor.Sephirah);
                        if (floorDto != null && floorDto.HasKeyPage)
                        {
                            ApplyFloorCombatLoadoutFCFS(rawUnits[slotIdx], binding.PlayerId, binding.CleanPlayerName, floorDto);
                            // Re-ensure projection stays intact after EquipBook
                            ApplyProjectionOnlyToUnit(rawUnits[slotIdx], dto);
                        }
                    }

                    ActiveSlotBindings[slotIdx] = binding;
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] HostSyncAllSlotProfiles warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        private static void EnsureUnitProfileInitialized(ProfileStore store, CoopPlayerProfile profile, UnitLoadoutProfileDto dto, SlotBinding binding)
        {
            if (dto == null) return;

            bool dirty = false;
            if (!dto.HasSavedLoadout && (dto.Appearance == null || !dto.Appearance.HasCustomAppearance))
            {
                // Brand-new player or assistant with zero saved history:
                // Generate a random native librarian look and start completely unequipped (no KeyPage/BattleSymbol/Projection)
                dto.Appearance = PlayerAppearanceService.CreateFreshDefaultAppearance(binding.CleanPlayerName, binding.IsExtraAssistant);
                if (!binding.IsExtraAssistant && profile != null)
                {
                    profile.Appearance = dto.Appearance;
                }
                dto.BattleSymbols = new BattleSymbolStateDto { HasData = true };
                dto.HasCustomBook = false;
                dto.CustomBookId = 0;
                dto.CustomBookPackageId = "";
                dto.WorkshopSkin = "";
                dto.FloorLoadouts.Clear();
                dto.HasSavedLoadout = true;
                dirty = true;
            }
            else if (dto.Appearance == null || !dto.Appearance.HasCustomAppearance || PlayerAppearanceService.HasCorruptedBlackHeadColors(dto.Appearance))
            {
                string keepName = dto.Appearance != null && !string.IsNullOrWhiteSpace(dto.Appearance.CustomName)
                    ? dto.Appearance.CustomName
                    : binding.CleanPlayerName;
                dto.Appearance = PlayerAppearanceService.CreateFreshDefaultAppearance(keepName, binding.IsExtraAssistant);
                dto.Appearance.HasCustomBook = dto.HasCustomBook;
                dto.Appearance.CustomBookId = dto.CustomBookId;
                dto.Appearance.CustomBookPackageId = dto.CustomBookPackageId ?? "";
                dto.Appearance.WorkshopSkin = dto.WorkshopSkin ?? "";
                dto.Appearance.ProjectionSynced = true;
                if (!binding.IsExtraAssistant && profile != null)
                {
                    profile.Appearance = dto.Appearance;
                }
                dto.HasSavedLoadout = true;
                dirty = true;
            }

            if (dirty)
            {
                store.Save();
            }
        }

        private static void ClearSlotAcrossAllFloors(List<LibraryFloorModel> floors, int slotIndex)
        {
            if (floors == null || slotIndex < 0) return;
            for (int f = 0; f < floors.Count; f++)
            {
                var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                if (rawUnits == null || slotIndex >= rawUnits.Count) continue;
                HostLobbyBackupService.UnequipUnitCompletely(rawUnits[slotIndex]);
            }
        }

        /// <summary>
        /// Saves a unit's current shared cosmetics and its specific floor's combat loadout into coop_profiles.json.
        /// </summary>
        public static void HostSaveSlotToProfile(ProfileStore store, int slotIndex, UnitDataModel sourceUnit, bool allowOverwriteWithBasicBook = false)
        {
            if (CoopSessionState.Role != CoopRole.Host || store == null || sourceUnit == null) return;
            if (slotIndex < 0 || slotIndex >= CoopSessionState.Slots.Count) return;

            var slot = CoopSessionState.Slots[slotIndex];
            if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) return;

            var binding = new SlotBinding
            {
                PlayerId = slot.OwnerPlayerId,
                CleanPlayerName = ResolveCleanPlayerName(slot.OwnerPlayerId, slot.OwnerPlayerName),
                IsExtraAssistant = slot.IsExtraAssistant,
                AssistantOrdinal = ComputeAssistantOrdinal(slotIndex)
            };

            SephirahType unitFloor = sourceUnit.OwnerSephirah;
            if (unitFloor == SephirahType.None)
            {
                UnitOwnershipService.TryLocateUnit(sourceUnit, out unitFloor, out _);
            }

            SaveUnitOnFloorForBinding(store, binding, unitFloor, sourceUnit, saveCosmetics: true, allowOverwriteWithBasicBook: allowOverwriteWithBasicBook);
            MarkProfileDirty(store);
        }

        private static void SaveAllFloorsForBinding(ProfileStore store, int slotIndex, SlotBinding binding, bool allowOverwriteWithBasicBook)
        {
            if (store == null || binding == null || string.IsNullOrEmpty(binding.PlayerId)) return;
            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            SephirahType activeFloor = global::UI.UIController.Instance != null &&
                                       global::UI.UIController.Instance.CurrentSephirah != SephirahType.None
                ? global::UI.UIController.Instance.CurrentSephirah
                : floors[0].Sephirah;

            bool savedCosmetics = false;
            for (int f = 0; f < floors.Count; f++)
            {
                var floor = floors[f];
                var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
                if (rawUnits == null || slotIndex < 0 || slotIndex >= rawUnits.Count || rawUnits[slotIndex] == null) continue;

                bool isCosmeticSource = !savedCosmetics && (floor.Sephirah == activeFloor || f == floors.Count - 1);
                SaveUnitOnFloorForBinding(store, binding, floor.Sephirah, rawUnits[slotIndex], isCosmeticSource, allowOverwriteWithBasicBook);
                if (isCosmeticSource) savedCosmetics = true;
            }

            store.Save();
        }

        private static void SaveUnitOnFloorForBinding(
            ProfileStore store,
            SlotBinding binding,
            SephirahType floor,
            UnitDataModel sourceUnit,
            bool saveCosmetics,
            bool allowOverwriteWithBasicBook)
        {
            if (store == null || binding == null || sourceUnit == null) return;

            try
            {
                var profile = store.GetOrCreate(binding.PlayerId, binding.CleanPlayerName);
                var dto = store.GetOrCreateUnitLoadout(profile, binding.IsExtraAssistant, binding.AssistantOrdinal);
                dto.HasSavedLoadout = true;

                bool isHostOwnedSlot = binding.PlayerId == CoopSessionState.LocalPlayerId;

                if (saveCosmetics)
                {
                    // 1. Appearance: capture directly for Host-owned units; for remote Clients, preserve synced DTO
                    //    so Workshop Skins missing on Host are never wiped.
                    if (isHostOwnedSlot && PlayerAppearanceService.HasPlayerCustomLook(sourceUnit))
                    {
                        var appDto = PlayerAppearanceService.CaptureFromUnit(sourceUnit);
                        if (appDto != null)
                        {
                            dto.Appearance = appDto;
                            if (!binding.IsExtraAssistant)
                            {
                                profile.Appearance = appDto;
                            }
                        }
                    }

                    // 2. Battle Symbols (shared across all floors for this unit)
                    var capturedGifts = HostLobbyBackupService.CaptureBattleSymbols(sourceUnit);
                    if (capturedGifts.HasData)
                    {
                        if (dto.BattleSymbols == null) dto.BattleSymbols = new BattleSymbolStateDto();
                        dto.BattleSymbols.HasData = true;
                        dto.BattleSymbols.EquippedGiftIds = capturedGifts.EquippedGiftIds;
                        dto.BattleSymbols.HiddenGiftIds = capturedGifts.HiddenGiftIds;
                        // Only persist equipped gift IDs in UnlockedGiftIds so cross-floor sharing unlocks just what the player wears
                        var unlockedWorn = new HashSet<int>(dto.BattleSymbols.UnlockedGiftIds ?? new List<int>());
                        for (int i = 0; i < capturedGifts.EquippedGiftIds.Count; i++)
                        {
                            unlockedWorn.Add(capturedGifts.EquippedGiftIds[i]);
                        }
                        dto.BattleSymbols.UnlockedGiftIds = new List<int>(unlockedWorn);
                    }

                    // 3. Appearance Projection & Workshop Skin (shared across all floors)
                    if (isHostOwnedSlot || dto.Appearance == null || !dto.Appearance.ProjectionSynced)
                    {
                        var customBook = sourceUnit.GetCustomBookItemData();
                        if (customBook != null && customBook.GetBookClassInfoId() != null && customBook.GetBookClassInfoId() != LorId.None)
                        {
                            var cid = customBook.GetBookClassInfoId();
                            dto.HasCustomBook = true;
                            dto.CustomBookId = cid.id;
                            dto.CustomBookPackageId = cid.packageId ?? "";
                        }
                        else
                        {
                            dto.HasCustomBook = false;
                            dto.CustomBookId = 0;
                            dto.CustomBookPackageId = "";
                        }
                        dto.WorkshopSkin = sourceUnit.workshopSkin ?? "";

                        if (dto.Appearance != null)
                        {
                            dto.Appearance.ProjectionSynced = true;
                            dto.Appearance.HasCustomBook = dto.HasCustomBook;
                            dto.Appearance.CustomBookId = dto.CustomBookId;
                            dto.Appearance.CustomBookPackageId = dto.CustomBookPackageId;
                            dto.Appearance.WorkshopSkin = dto.WorkshopSkin;
                        }
                    }
                    else
                    {
                        dto.HasCustomBook = dto.Appearance.HasCustomBook;
                        dto.CustomBookId = dto.Appearance.CustomBookId;
                        dto.CustomBookPackageId = dto.Appearance.CustomBookPackageId ?? "";
                        dto.WorkshopSkin = dto.Appearance.WorkshopSkin ?? "";
                    }
                }

                // 4. Per-Floor Key Page + Passives (+ Activated Filter) + Multi-Deck
                if (floor != SephirahType.None)
                {
                    var book = sourceUnit.bookItem;
                    bool isBlackSilence = book != null && ReferenceEquals(book, sourceUnit.blackSilenceBook);
                    if (book != null && (!book.IsBasicBook() || isBlackSilence))
                    {
                        var floorDto = dto.GetOrCreateFloorLoadout(floor);
                        var bid = book.GetBookClassInfoId();
                        floorDto.HasKeyPage = true;
                        floorDto.IsNativeBlackSilenceBook = isBlackSilence;
                        floorDto.KeyPageId = bid != null ? bid.id : 0;
                        floorDto.KeyPagePackageId = bid != null ? (bid.packageId ?? "") : "";
                        floorDto.CurrentDeckIndex = book.GetCurrentDeckIndex();

                        floorDto.PassiveBookIds = new List<LorIdDto>();
                        var pBooks = book.GetEquipedBookList(origin: false);
                        if (pBooks != null)
                        {
                            for (int i = 0; i < pBooks.Count; i++)
                            {
                                var pbid = pBooks[i]?.GetBookClassInfoId();
                                if (pbid != null && pbid != LorId.None)
                                {
                                    floorDto.PassiveBookIds.Add(new LorIdDto { Id = pbid.id, PackageId = pbid.packageId ?? "" });
                                }
                            }
                        }

                        floorDto.HasActivatedPassiveFilter = true;
                        floorDto.ActivatedPassiveIds = HostLobbyBackupService.CaptureActivatedPassiveIds(book);

                        floorDto.Decks = new List<DeckTabDto>();
                        var decks = book.GetDeckAll_nocopy();
                        if (decks != null)
                        {
                            for (int d = 0; d < decks.Count; d++)
                            {
                                var cards = book.GetCardListByIndex(d);
                                if (cards == null || cards.Count == 0) continue;
                                var tab = new DeckTabDto { DeckIndex = d };
                                for (int c = 0; c < cards.Count; c++)
                                {
                                    if (cards[c]?.id != null)
                                    {
                                        tab.Cards.Add(new LorIdDto { Id = cards[c].id.id, PackageId = cards[c].id.packageId ?? "" });
                                    }
                                }
                                floorDto.Decks.Add(tab);
                            }
                        }
                    }
                    else if (allowOverwriteWithBasicBook)
                    {
                        var existingFloor = dto.FindFloorLoadout(floor);
                        if (existingFloor != null)
                        {
                            existingFloor.HasKeyPage = false;
                            existingFloor.IsNativeBlackSilenceBook = false;
                            existingFloor.KeyPageId = 0;
                            existingFloor.KeyPagePackageId = "";
                            existingFloor.CurrentDeckIndex = 0;
                            existingFloor.PassiveBookIds.Clear();
                            existingFloor.HasActivatedPassiveFilter = false;
                            existingFloor.ActivatedPassiveIds.Clear();
                            existingFloor.Decks.Clear();
                        }
                    }
                }

                profile.LastSeenUtc = DateTime.UtcNow.ToString("o");
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] SaveUnitOnFloorForBinding warning: {ex.Message}");
            }
        }

        /// <summary>
        /// Saves all floors for slots owned by a departing player (or the last removed Extra Assistant),
        /// then cleanly unequips their items back into the shared inventory.
        /// </summary>
        public static void HostSaveAndReleasePlayerSlots(ProfileStore store, string playerId, bool onlyLastExtraAssistant = false)
        {
            if (CoopSessionState.Role != CoopRole.Host || string.IsNullOrEmpty(playerId)) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            int targetSlotToRelease = -1;
            if (onlyLastExtraAssistant)
            {
                for (int s = CoopSessionState.Slots.Count - 1; s >= 0; s--)
                {
                    var sl = CoopSessionState.Slots[s];
                    if (sl != null && sl.OwnerPlayerId == playerId && sl.IsExtraAssistant)
                    {
                        targetSlotToRelease = sl.SlotIndex;
                        break;
                    }
                }
                if (targetSlotToRelease < 0) return;
            }

            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || slot.OwnerPlayerId != playerId) continue;
                if (onlyLastExtraAssistant && slot.SlotIndex != targetSlotToRelease) continue;

                var binding = ActiveSlotBindings.TryGetValue(slot.SlotIndex, out var active)
                    ? active
                    : new SlotBinding
                    {
                        PlayerId = slot.OwnerPlayerId,
                        CleanPlayerName = ResolveCleanPlayerName(slot.OwnerPlayerId, slot.OwnerPlayerName),
                        IsExtraAssistant = slot.IsExtraAssistant,
                        AssistantOrdinal = ComputeAssistantOrdinal(s)
                    };

                SaveAllFloorsForBinding(store, slot.SlotIndex, binding, allowOverwriteWithBasicBook: true);
                ClearSlotAcrossAllFloors(floors, slot.SlotIndex);
                ActiveSlotBindings.Remove(slot.SlotIndex);
            }
        }

        /// <summary>
        /// Saves ALL active lobby slots (including Host Slot #0 and all Assistants) across ALL opened floors before closing the lobby.
        /// </summary>
        public static void HostSaveAllActivePlayerProfiles(ProfileStore store)
        {
            if (CoopSessionState.Role != CoopRole.Host || store == null) return;

            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) continue;

                var binding = ActiveSlotBindings.TryGetValue(slot.SlotIndex, out var active)
                    ? active
                    : new SlotBinding
                    {
                        PlayerId = slot.OwnerPlayerId,
                        CleanPlayerName = ResolveCleanPlayerName(slot.OwnerPlayerId, slot.OwnerPlayerName),
                        IsExtraAssistant = slot.IsExtraAssistant,
                        AssistantOrdinal = ComputeAssistantOrdinal(s)
                    };

                SaveAllFloorsForBinding(store, slot.SlotIndex, binding, allowOverwriteWithBasicBook: true);
            }
        }

        public static void PropagateProjectionAcrossFloors(int slotIndex, UnitDataModel sourceUnit)
        {
            if (sourceUnit == null) return;
            var customBook = sourceUnit.GetCustomBookItemData();
            string wsSkin = sourceUnit.workshopSkin ?? "";
            LorId cid = customBook != null ? customBook.GetBookClassInfoId() : null;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            CoopSessionState.IsApplyingNetworkSync = true;
            try
            {
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slotIndex < 0 || slotIndex >= rawUnits.Count) continue;
                    var target = rawUnits[slotIndex];
                    if (target == null || ReferenceEquals(target, sourceUnit)) continue;

                    if (cid != null && cid != LorId.None && BookXmlList.Instance != null)
                    {
                        var xmlInfo = BookXmlList.Instance.GetData(cid);
                        if (xmlInfo != null)
                        {
                            xmlInfo.canNotEquip = false;
                            var copy = new BookModel(xmlInfo);
                            if (UnitCustomBookItemRef != null) UnitCustomBookItemRef(target) = copy;
                            else target.EquipCustomCoreBook(copy);
                        }
                    }
                    else if (UnitCustomBookItemRef != null)
                    {
                        UnitCustomBookItemRef(target) = null;
                    }

                    target.workshopSkin = wsSkin;
                }
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        // ------------------------------------------------------------------
        // Battle Symbol Sync (Client <-> Host, shared across all floors)
        // ------------------------------------------------------------------

        public static void OnLocalBattleSymbolChanged(UnitDataModel unit)
        {
            if (CoopSessionState.Role == CoopRole.Offline || CoopSessionState.IsApplyingNetworkSync || unit == null) return;
            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(unit, out _)) return;
            if (!UnitOwnershipService.TryLocateUnit(unit, out SephirahType sep, out int slotIdx)) return;

            var state = HostLobbyBackupService.CaptureBattleSymbols(unit);

            if (CoopSessionState.Role == CoopRole.Client)
            {
                var pkt = new BattleSymbolSyncRequestPacket
                {
                    Sephirah = (int)sep,
                    SlotIndex = slotIdx,
                    EquippedGiftIds = state.EquippedGiftIds,
                    HiddenGiftIds = state.HiddenGiftIds
                };
                CoopLobbyManager.ClientSend(PacketType.BattleSymbolSyncRequest, JsonUtility.ToJson(pkt));
            }
            else if (CoopSessionState.Role == CoopRole.Host)
            {
                PropagateBattleSymbolsAcrossFloors(slotIdx, state, skipAlreadyUpdatedUnit: unit);
                CoopLobbyManager.HostSaveSlotProfile(slotIdx, unit);
                LoadoutDeltaService.HostBroadcastBattleSymbol(slotIdx, state, "Host updated Battle Symbols.");
            }
        }

        public static void HostHandleBattleSymbolSync(string connId, LobbyPlayerState sender, BattleSymbolSyncRequestPacket req, ProfileStore store)
        {
            if (CoopSessionState.Role != CoopRole.Host || sender == null || req == null) return;

            if (!UnitOwnershipService.CanPlayerModifySlot(sender.PlayerId, req.SlotIndex, out _))
            {
                SharedInventoryService.HostBroadcastSnapshot(null, connId);
                return;
            }

            var unit = UnitOwnershipService.GetUnitBySlot((SephirahType)req.Sephirah, req.SlotIndex);
            if (unit == null) return;

            var state = new BattleSymbolStateDto
            {
                HasData = true,
                UnlockedGiftIds = req.EquippedGiftIds != null ? new List<int>(req.EquippedGiftIds) : new List<int>(),
                EquippedGiftIds = req.EquippedGiftIds ?? new List<int>(),
                HiddenGiftIds = req.HiddenGiftIds ?? new List<int>()
            };

            PropagateBattleSymbolsAcrossFloors(req.SlotIndex, state);
            HostSaveSlotToProfile(store, req.SlotIndex, unit);
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: true, singlePortraitUnit: unit);
            LoadoutDeltaService.HostBroadcastBattleSymbol(req.SlotIndex, state, $"{sender.PlayerName} updated Battle Symbols.");
        }

        private static void PropagateBattleSymbolsAcrossFloors(int slotIndex, BattleSymbolStateDto state, UnitDataModel skipAlreadyUpdatedUnit = null)
        {
            var floors = FloorRosterService.GetOpenedFloorsSafe();
            CoopSessionState.IsApplyingNetworkSync = true;
            try
            {
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slotIndex < 0 || slotIndex >= rawUnits.Count) continue;
                    var targetUnit = rawUnits[slotIndex];
                    if (targetUnit == null || ReferenceEquals(targetUnit, skipAlreadyUpdatedUnit)) continue;
                    HostLobbyBackupService.ApplyBattleSymbols(
                        targetUnit,
                        state,
                        unlockFromDto: true,
                        refreshRenderer: true,
                        trackTempCoopUnlocks: true);
                }
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        private static void ApplyCosmeticsToUnit(UnitDataModel unit, UnitLoadoutProfileDto dto)
        {
            if (dto.Appearance != null && dto.Appearance.HasCustomAppearance)
            {
                PlayerAppearanceService.ApplyToUnit(unit, dto.Appearance, applyProjection: true);
            }

            if (dto.BattleSymbols != null && dto.BattleSymbols.HasData)
            {
                HostLobbyBackupService.ApplyBattleSymbols(
                    unit,
                    dto.BattleSymbols,
                    unlockFromDto: true,
                    refreshRenderer: false,
                    trackTempCoopUnlocks: true);
            }
            else if (unit.giftInventory != null)
            {
                try { unit.giftInventory.UnEquipAll(); } catch { }
            }

            ApplyProjectionOnlyToUnit(unit, dto);
        }

        private static void ApplyProjectionOnlyToUnit(UnitDataModel unit, UnitLoadoutProfileDto dto)
        {
            if (unit == null || dto == null) return;

            bool hasBook = dto.HasCustomBook || (dto.Appearance != null && dto.Appearance.ProjectionSynced && dto.Appearance.HasCustomBook);
            int bookId = dto.HasCustomBook ? dto.CustomBookId : (dto.Appearance != null ? dto.Appearance.CustomBookId : 0);
            string bookPkg = dto.HasCustomBook ? dto.CustomBookPackageId : (dto.Appearance != null ? dto.Appearance.CustomBookPackageId : "");
            string wsSkin = !string.IsNullOrEmpty(dto.WorkshopSkin)
                ? dto.WorkshopSkin
                : (dto.Appearance != null ? (dto.Appearance.WorkshopSkin ?? "") : "");

            if (hasBook && BookXmlList.Instance != null)
            {
                var xmlInfo = BookXmlList.Instance.GetData(HostLobbyBackupService.MakeLorId(bookPkg, bookId));
                if (xmlInfo != null)
                {
                    xmlInfo.canNotEquip = false;
                    var customBook = new BookModel(xmlInfo);
                    if (UnitCustomBookItemRef != null)
                        UnitCustomBookItemRef(unit) = customBook;
                    else
                        unit.EquipCustomCoreBook(customBook);
                }
                else if (UnitCustomBookItemRef != null)
                {
                    UnitCustomBookItemRef(unit) = null;
                }
            }
            else if (UnitCustomBookItemRef != null)
            {
                UnitCustomBookItemRef(unit) = null;
            }

            if (!string.IsNullOrEmpty(wsSkin) &&
                CustomizingResourceLoader.Instance != null &&
                CustomizingResourceLoader.Instance.IsExistWorkshopSkinData(wsSkin))
            {
                unit.workshopSkin = wsSkin;
            }
            else
            {
                unit.workshopSkin = "";
            }
        }

        private static void ApplyFloorCombatLoadoutFCFS(UnitDataModel unit, string ownerPlayerId, string ownerName, FloorCombatLoadoutDto floorDto)
        {
            if (unit == null || floorDto == null || !floorDto.HasKeyPage) return;

            BookModel chosenBook = null;
            if (floorDto.IsNativeBlackSilenceBook && unit.blackSilenceBook != null)
            {
                chosenBook = unit.blackSilenceBook;
            }
            else if (BookInventoryModel.Instance != null)
            {
                var targetClassId = HostLobbyBackupService.MakeLorId(floorDto.KeyPagePackageId, floorDto.KeyPageId);
                chosenBook = FindFreeBookForPlayerFCFS(ownerPlayerId, targetClassId, excludeBook: null);
            }

            if (chosenBook == null)
            {
                CoopSessionState.StatusMessage = $"{ownerName}'s saved Key Page on {unit.OwnerSephirah} is in use (FCFS) — using Default.";
                return;
            }

            if (chosenBook.ClassInfo != null) chosenBook.ClassInfo.canNotEquip = false;
            unit.EquipBook(chosenBook, false, false);

            // Apply Passive Attribution + Activated Passive Filter
            if (floorDto.PassiveBookIds != null && floorDto.PassiveBookIds.Count > 0)
            {
                try
                {
                    chosenBook.InitReservedDataForPassiveSuccession();
                    chosenBook.ReleaseAllEquipedPassiveBooks(origin: false);
                    var usedPassiveBooks = new HashSet<BookModel> { chosenBook };

                    for (int i = 0; i < floorDto.PassiveBookIds.Count; i++)
                    {
                        var pDto = floorDto.PassiveBookIds[i];
                        if (pDto == null) continue;
                        var pClassId = HostLobbyBackupService.MakeLorId(pDto.PackageId, pDto.Id);
                        var pBook = FindFreeBookForPlayerFCFS(ownerPlayerId, pClassId, excludeBook: chosenBook, alreadyPicked: usedPassiveBooks);
                        if (pBook != null)
                        {
                            chosenBook.EquipGivePassiveBook(pBook);
                            usedPassiveBooks.Add(pBook);
                        }
                    }

                    HostLobbyBackupService.ApplyPassiveFilterIfSpecified(
                        chosenBook,
                        floorDto.HasActivatedPassiveFilter,
                        floorDto.ActivatedPassiveIds);
                    chosenBook.ApplyPassiveSuccession();
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] ApplyFloorCombatLoadoutFCFS passives warning: {ex.Message}");
                }
            }

            // Apply Multi-Deck Combat Pages (FCFS: add as many copies as remain in InventoryModel)
            if (floorDto.Decks != null && floorDto.Decks.Count > 0)
            {
                try
                {
                    chosenBook.EmptyDeckToInventoryAll();
                    for (int d = 0; d < floorDto.Decks.Count; d++)
                    {
                        var tab = floorDto.Decks[d];
                        if (tab?.Cards == null) continue;
                        chosenBook.ChangeDeck(tab.DeckIndex);
                        for (int c = 0; c < tab.Cards.Count; c++)
                        {
                            var cDto = tab.Cards[c];
                            if (cDto == null) continue;
                            var cardId = HostLobbyBackupService.MakeLorId(cDto.PackageId, cDto.Id);
                            // Let UnitDataModel.AddCardFromInventory handle both finite inventory counts (FCFS)
                            // and infinite basic cards (Evade, Light Attack, Light Defense, Focused Strikes) whose GetCardCount() == 0!
                            unit.AddCardFromInventory(cardId);
                        }
                    }
                    chosenBook.ChangeDeck(floorDto.CurrentDeckIndex);
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] ApplyFloorCombatLoadoutFCFS deck warning: {ex.Message}");
                }
            }
        }

        private static BookModel FindFreeBookForPlayerFCFS(
            string playerId,
            LorId classId,
            BookModel excludeBook,
            HashSet<BookModel> alreadyPicked = null)
        {
            if (classId == null || BookInventoryModel.Instance == null) return null;
            var allBooks = BookInventoryModel.Instance.GetBookListAll();
            if (allBooks == null) return null;

            for (int i = 0; i < allBooks.Count; i++)
            {
                var b = allBooks[i];
                if (b == null || b.IsBasicBook() || ReferenceEquals(b, excludeBook)) continue;
                if (alreadyPicked != null && alreadyPicked.Contains(b)) continue;
                var bid = b.GetBookClassInfoId();
                if (bid == null || bid != classId) continue;
                if (b.owner != null) continue;
                // Only skip if this book is currently attributed AS A PASSIVE SOURCE to another book (GetGiveBookModel != null).
                // Do NOT use IsEquipedPassiveBook(), which is true when a Key Page itself has attributed passives on it (e.g. Mars' Page)!
                if (b.GetGiveBookModel() != null) continue;
                if (!UnitOwnershipService.CanPlayerUseBookFCFS(playerId, b, out _)) continue;
                return b;
            }
            return null;
        }
    }
}
