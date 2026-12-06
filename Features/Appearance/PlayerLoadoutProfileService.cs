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
    /// Manages full per-player / per-assistant loadout profiles in coop_profiles.json
    /// (Appearance, Battle Symbols, Appearance Projection, Key Page, Passives, Deck)
    /// and handles Battle Symbol sync across Host & Clients.
    /// </summary>
    public static class PlayerLoadoutProfileService
    {
        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");

        // Tracks which (PlayerId, IsExtraAssistant, AssistantOrdinal) have already been loaded
        // into their current lobby slot during this session so we don't overwrite mid-session edits.
        private static readonly HashSet<string> AppliedProfileKeysThisSession = new HashSet<string>();

        public static void ResetSessionState()
        {
            AppliedProfileKeysThisSession.Clear();
        }

        private static string MakeSlotProfileKey(string playerId, bool isExtraAssistant, int assistantOrdinal)
        {
            return $"{playerId}:{(isExtraAssistant ? $"asst_{assistantOrdinal}" : "main")}";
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

        /// <summary>
        /// Host-side: saves a unit's current loadout (Appearance, Battle Symbols, Projection,
        /// Key Page, Passives, Deck) into coop_profiles.json for that slot's owner.
        /// </summary>
        public static void HostSaveSlotToProfile(ProfileStore store, int slotIndex, UnitDataModel sourceUnit, bool allowOverwriteWithBasicBook = false)
        {
            if (CoopSessionState.Role != CoopRole.Host || store == null || sourceUnit == null) return;
            if (slotIndex < 0 || slotIndex >= CoopSessionState.Slots.Count) return;

            var slot = CoopSessionState.Slots[slotIndex];
            if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) return;

            try
            {
                var profile = store.GetOrCreate(slot.OwnerPlayerId, slot.OwnerPlayerName);
                int asstOrd = ComputeAssistantOrdinal(slotIndex);
                var dto = store.GetOrCreateUnitLoadout(profile, slot.IsExtraAssistant, asstOrd);

                dto.HasSavedLoadout = true;

                // 1. Appearance: for Host's own slots, capture directly from unit; for remote Clients,
                //    preserve the Appearance DTO synced via AppearanceSyncRequest so missing Workshop skins on Host aren't wiped!
                bool isHostOwnedSlot = slot.OwnerPlayerId == CoopSessionState.LocalPlayerId;
                if (isHostOwnedSlot && PlayerAppearanceService.HasPlayerCustomLook(sourceUnit))
                {
                    var appDto = PlayerAppearanceService.CaptureFromUnit(sourceUnit);
                    if (appDto != null)
                    {
                        dto.Appearance = appDto;
                        if (!slot.IsExtraAssistant)
                        {
                            profile.Appearance = appDto;
                        }
                    }
                }

                // 2. Battle Symbols (merge newly unlocked gifts so unlocks are never lost)
                var capturedGifts = HostLobbyBackupService.CaptureBattleSymbols(sourceUnit);
                if (capturedGifts.HasData)
                {
                    if (dto.BattleSymbols == null) dto.BattleSymbols = new BattleSymbolStateDto();
                    dto.BattleSymbols.HasData = true;
                    var mergedUnlocked = new HashSet<int>(dto.BattleSymbols.UnlockedGiftIds ?? new List<int>());
                    for (int i = 0; i < capturedGifts.UnlockedGiftIds.Count; i++)
                    {
                        mergedUnlocked.Add(capturedGifts.UnlockedGiftIds[i]);
                    }
                    dto.BattleSymbols.UnlockedGiftIds = new List<int>(mergedUnlocked);
                    dto.BattleSymbols.EquippedGiftIds = capturedGifts.EquippedGiftIds;
                    dto.BattleSymbols.HiddenGiftIds = capturedGifts.HiddenGiftIds;
                }

                // 3. Appearance Projection & Workshop Skin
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
                }
                else
                {
                    dto.HasCustomBook = dto.Appearance.HasCustomBook;
                    dto.CustomBookId = dto.Appearance.CustomBookId;
                    dto.CustomBookPackageId = dto.Appearance.CustomBookPackageId ?? "";
                    dto.WorkshopSkin = dto.Appearance.WorkshopSkin ?? "";
                }

                // 4. Key Page + Passives + Deck
                var book = sourceUnit.bookItem;
                if (book != null && !book.IsBasicBook())
                {
                    var bid = book.GetBookClassInfoId();
                    dto.HasKeyPage = true;
                    dto.KeyPageId = bid != null ? bid.id : 0;
                    dto.KeyPagePackageId = bid != null ? (bid.packageId ?? "") : "";

                    dto.PassiveBookIds = new List<LorIdDto>();
                    var pBooks = book.GetEquipedBookList(origin: false);
                    if (pBooks != null)
                    {
                        for (int i = 0; i < pBooks.Count; i++)
                        {
                            var pbid = pBooks[i]?.GetBookClassInfoId();
                            if (pbid != null && pbid != LorId.None)
                            {
                                dto.PassiveBookIds.Add(new LorIdDto { Id = pbid.id, PackageId = pbid.packageId ?? "" });
                            }
                        }
                    }

                    dto.DeckCards = new List<LorIdDto>();
                    var cards = book.GetCardListFromCurrentDeck();
                    if (cards != null)
                    {
                        for (int i = 0; i < cards.Count; i++)
                        {
                            if (cards[i] != null && cards[i].id != null)
                            {
                                dto.DeckCards.Add(new LorIdDto { Id = cards[i].id.id, PackageId = cards[i].id.packageId ?? "" });
                            }
                        }
                    }
                }
                else if (allowOverwriteWithBasicBook)
                {
                    dto.HasKeyPage = false;
                    dto.KeyPageId = 0;
                    dto.KeyPagePackageId = "";
                    dto.PassiveBookIds.Clear();
                    dto.DeckCards.Clear();
                }

                profile.LastSeenUtc = DateTime.UtcNow.ToString("o");
                store.Save();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] HostSaveSlotToProfile warning: {ex.Message}");
            }
        }

        /// <summary>
        /// Host-side: applies saved profiles to any newly occupied non-Host slots (Clients and Assistants)
        /// that haven't been loaded yet in this session. Respects FCFS for Key Pages, Passives, and Deck.
        /// </summary>
        public static void HostApplyPendingSlotProfiles(ProfileStore store)
        {
            if (CoopSessionState.Role != CoopRole.Host || store == null) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            SephirahType primaryFloor = global::UI.UIController.Instance != null &&
                                        global::UI.UIController.Instance.CurrentSephirah != SephirahType.None
                ? global::UI.UIController.Instance.CurrentSephirah
                : floors[0].Sephirah;

            bool prevSync = CoopSessionState.IsApplyingNetworkSync;
            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;

                for (int s = 0; s < CoopSessionState.Slots.Count; s++)
                {
                    var slot = CoopSessionState.Slots[s];
                    if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) continue;
                    // Slot #0 is Host's own main unit (already set up by Host before opening lobby)
                    if (slot.SlotIndex == 0 && !slot.IsExtraAssistant) continue;

                    int asstOrd = ComputeAssistantOrdinal(s);
                    string key = MakeSlotProfileKey(slot.OwnerPlayerId, slot.IsExtraAssistant, asstOrd);
                    if (AppliedProfileKeysThisSession.Contains(key)) continue;

                    AppliedProfileKeysThisSession.Add(key);

                    var profile = store.Find(slot.OwnerPlayerId);
                    if (profile == null) continue;

                    var dto = store.GetOrCreateUnitLoadout(profile, slot.IsExtraAssistant, asstOrd);
                    if (dto == null || (!dto.HasSavedLoadout && dto.Appearance == null)) continue;

                    // 1. Apply cosmetics (Appearance, Battle Symbols, Projection) across all opened floors
                    for (int f = 0; f < floors.Count; f++)
                    {
                        var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                        if (rawUnits == null || slot.SlotIndex >= rawUnits.Count) continue;

                        var unit = rawUnits[slot.SlotIndex];
                        if (unit == null) continue;

                        ApplyCosmeticsToUnit(unit, dto);
                    }

                    // 2. Apply Key Page + Passives + Deck on the primary floor (FCFS)
                    if (dto.HasKeyPage)
                    {
                        var primaryUnit = UnitOwnershipService.GetUnitBySlot(primaryFloor, slot.SlotIndex);
                        if (primaryUnit != null)
                        {
                            ApplyCombatLoadoutFCFS(primaryUnit, slot.OwnerPlayerId, slot.OwnerPlayerName, dto);
                        }
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] HostApplyPendingSlotProfiles warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = prevSync;
            }
        }

        /// <summary>
        /// Host-side: saves all slots owned by a departing player (or removed assistant) to coop_profiles.json,
        /// then cleanly unequips their Key Pages, Passives, and Decks back into the shared inventory.
        /// </summary>
        public static void HostSaveAndReleasePlayerSlots(ProfileStore store, string playerId, bool onlyExtraAssistants = false)
        {
            if (CoopSessionState.Role != CoopRole.Host || string.IsNullOrEmpty(playerId)) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || slot.OwnerPlayerId != playerId) continue;
                if (onlyExtraAssistants && !slot.IsExtraAssistant) continue;
                if (slot.SlotIndex == 0 && !slot.IsExtraAssistant) continue;

                int asstOrd = ComputeAssistantOrdinal(s);
                string key = MakeSlotProfileKey(slot.OwnerPlayerId, slot.IsExtraAssistant, asstOrd);
                AppliedProfileKeysThisSession.Remove(key);

                // Find the floor where this slot currently holds a non-basic Key Page (or fall back to first floor)
                UnitDataModel bestUnit = null;
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slot.SlotIndex >= rawUnits.Count) continue;
                    var u = rawUnits[slot.SlotIndex];
                    if (u == null) continue;
                    if (bestUnit == null) bestUnit = u;
                    if (u.bookItem != null && !u.bookItem.IsBasicBook())
                    {
                        bestUnit = u;
                        break;
                    }
                }

                if (bestUnit != null && store != null)
                {
                    HostSaveSlotToProfile(store, slot.SlotIndex, bestUnit, allowOverwriteWithBasicBook: false);
                }

                // Unequip across all opened floors so Key Pages, Passives, and Cards return cleanly to shared inventory
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slot.SlotIndex >= rawUnits.Count) continue;
                    HostLobbyBackupService.UnequipUnitCompletely(rawUnits[slot.SlotIndex]);
                }
            }
        }

        /// <summary>
        /// Host-side: saves all currently active non-Host slots before closing the lobby.
        /// </summary>
        public static void HostSaveAllActivePlayerProfiles(ProfileStore store)
        {
            if (CoopSessionState.Role != CoopRole.Host || store == null) return;

            var floors = FloorRosterService.GetOpenedFloorsSafe();
            if (floors == null || floors.Count == 0) return;

            for (int s = 0; s < CoopSessionState.Slots.Count; s++)
            {
                var slot = CoopSessionState.Slots[s];
                if (slot == null || string.IsNullOrEmpty(slot.OwnerPlayerId)) continue;

                UnitDataModel bestUnit = null;
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slot.SlotIndex >= rawUnits.Count) continue;
                    var u = rawUnits[slot.SlotIndex];
                    if (u == null) continue;
                    if (bestUnit == null) bestUnit = u;
                    if (u.bookItem != null && !u.bookItem.IsBasicBook())
                    {
                        bestUnit = u;
                        break;
                    }
                }

                if (bestUnit != null)
                {
                    HostSaveSlotToProfile(store, slot.SlotIndex, bestUnit, allowOverwriteWithBasicBook: false);
                }
            }
        }

        // ------------------------------------------------------------------
        // Battle Symbol Sync (Client <-> Host)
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
                SharedInventoryService.HostBroadcastSnapshot("Host updated Battle Symbols.");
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
                EquippedGiftIds = req.EquippedGiftIds ?? new List<int>(),
                HiddenGiftIds = req.HiddenGiftIds ?? new List<int>()
            };

            PropagateBattleSymbolsAcrossFloors(req.SlotIndex, state);
            HostSaveSlotToProfile(store, req.SlotIndex, unit);
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: false);
            SharedInventoryService.HostBroadcastSnapshot($"{sender.PlayerName} updated Battle Symbols.");
        }

        private static void PropagateBattleSymbolsAcrossFloors(int slotIndex, BattleSymbolStateDto state, UnitDataModel skipAlreadyUpdatedUnit = null)
        {
            var floors = FloorRosterService.GetOpenedFloorsSafe();
            bool unlock = state.UnlockedGiftIds != null && state.UnlockedGiftIds.Count > 0;
            bool prevSync = CoopSessionState.IsApplyingNetworkSync;
            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null || slotIndex < 0 || slotIndex >= rawUnits.Count) continue;
                    var targetUnit = rawUnits[slotIndex];
                    if (targetUnit == null || ReferenceEquals(targetUnit, skipAlreadyUpdatedUnit)) continue;
                    HostLobbyBackupService.ApplyBattleSymbols(targetUnit, state, unlockFromDto: unlock);
                }
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = prevSync;
            }
        }

        private static void ApplyCosmeticsToUnit(UnitDataModel unit, UnitLoadoutProfileDto dto)
        {
            if (dto.Appearance != null && dto.Appearance.HasCustomAppearance)
            {
                PlayerAppearanceService.ApplyToUnit(unit, dto.Appearance);
            }

            if (dto.BattleSymbols != null && dto.BattleSymbols.HasData)
            {
                HostLobbyBackupService.ApplyBattleSymbols(unit, dto.BattleSymbols, unlockFromDto: true);
            }

            if (dto.HasCustomBook && BookXmlList.Instance != null)
            {
                var xmlInfo = BookXmlList.Instance.GetData(HostLobbyBackupService.MakeLorId(dto.CustomBookPackageId, dto.CustomBookId));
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

            if (!string.IsNullOrEmpty(dto.WorkshopSkin) &&
                CustomizingResourceLoader.Instance != null &&
                CustomizingResourceLoader.Instance.IsExistWorkshopSkinData(dto.WorkshopSkin))
            {
                unit.workshopSkin = dto.WorkshopSkin;
            }
        }

        private static void ApplyCombatLoadoutFCFS(UnitDataModel unit, string ownerPlayerId, string ownerName, UnitLoadoutProfileDto dto)
        {
            if (BookInventoryModel.Instance == null) return;

            var targetClassId = HostLobbyBackupService.MakeLorId(dto.KeyPagePackageId, dto.KeyPageId);
            BookModel chosenBook = FindFreeBookForPlayerFCFS(ownerPlayerId, targetClassId, excludeBook: null);
            if (chosenBook == null)
            {
                // Key Page is already in use by Host or an earlier player (FCFS) — leave unit on Default Key Page
                CoopSessionState.StatusMessage = $"{ownerName}'s saved Key Page is already in use (FCFS) — using Default.";
                return;
            }

            unit.EquipBook(chosenBook, false, false);

            // Apply Passive Attribution (skip any passive source book currently in use by someone else)
            if (dto.PassiveBookIds != null && dto.PassiveBookIds.Count > 0)
            {
                chosenBook.InitReservedDataForPassiveSuccession();
                chosenBook.ReleaseAllEquipedPassiveBooks(origin: false);
                var usedPassiveBooks = new HashSet<BookModel> { chosenBook };

                for (int i = 0; i < dto.PassiveBookIds.Count; i++)
                {
                    var pDto = dto.PassiveBookIds[i];
                    if (pDto == null) continue;
                    var pClassId = HostLobbyBackupService.MakeLorId(pDto.PackageId, pDto.Id);
                    var pBook = FindFreeBookForPlayerFCFS(ownerPlayerId, pClassId, excludeBook: chosenBook, alreadyPicked: usedPassiveBooks);
                    if (pBook != null)
                    {
                        chosenBook.EquipGivePassiveBook(pBook);
                        usedPassiveBooks.Add(pBook);
                    }
                }
                chosenBook.ApplyPassiveSuccession();
            }

            // Apply Deck Cards (FCFS: add as many copies as remain in InventoryModel)
            if (dto.DeckCards != null && dto.DeckCards.Count > 0)
            {
                chosenBook.EmptyDeckToInventoryAll();
                for (int i = 0; i < dto.DeckCards.Count; i++)
                {
                    var cDto = dto.DeckCards[i];
                    if (cDto == null) continue;
                    var cardId = HostLobbyBackupService.MakeLorId(cDto.PackageId, cDto.Id);
                    if (InventoryModel.Instance == null || InventoryModel.Instance.GetCardCount(cardId) > 0)
                    {
                        unit.AddCardFromInventory(cardId);
                    }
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
            var freeBooks = BookInventoryModel.Instance.GetBookList_equipWithOutEquipedBook();
            if (freeBooks == null) return null;

            for (int i = 0; i < freeBooks.Count; i++)
            {
                var b = freeBooks[i];
                if (b == null || b.IsBasicBook() || ReferenceEquals(b, excludeBook)) continue;
                if (alreadyPicked != null && alreadyPicked.Contains(b)) continue;
                var bid = b.GetBookClassInfoId();
                if (bid == null || bid != classId) continue;
                if (b.owner != null) continue;
                if (!UnitOwnershipService.CanPlayerUseBookFCFS(playerId, b, out _)) continue;
                return b;
            }
            return null;
        }
    }
}
