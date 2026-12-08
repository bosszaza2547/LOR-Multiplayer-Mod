using System;
using System.Collections.Generic;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Features.Save;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Loadout
{
    /// <summary>
    /// Host-authoritative shared inventory & loadout coordinator using First-Come-First-Served (FCFS).
    /// Handles Client loadout requests, validates ownership + FCFS locks, and broadcasts snapshots.
    /// </summary>
    public static class SharedInventoryService
    {
        private static long _hostSnapshotVersion;
        private static HostStateSnapshotPacket _deferredClientSnapshot;

        public static void ClearDeferredSnapshot()
        {
            _deferredClientSnapshot = null;
        }

        public static void FlushDeferredSnapshotIfReady()
        {
            if (CoopSessionState.Role != CoopRole.Client || _deferredClientSnapshot == null) return;
            if (FloorRosterService.IsModalEditorOpen()) return;

            var pending = _deferredClientSnapshot;
            _deferredClientSnapshot = null;
            ApplySnapshotAndRefreshClient(pending);
        }

        public static void HostBroadcastSnapshot(string notice, string targetConnectionId = null)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;

            _hostSnapshotVersion++;
            CoopSessionState.SnapshotVersion = _hostSnapshotVersion;

            var snapshot = HostSaveSnapshotService.CaptureHostSnapshot(_hostSnapshotVersion, notice);
            if (snapshot == null) return;

            string json = JsonUtility.ToJson(snapshot);
            if (!string.IsNullOrEmpty(targetConnectionId))
            {
                CoopLobbyManager.HostSendTo(targetConnectionId, PacketType.HostStateSnapshot, json);
            }
            else
            {
                CoopLobbyManager.HostBroadcast(PacketType.HostStateSnapshot, json);
            }
        }

        public static void ClientHandleSnapshot(HostStateSnapshotPacket packet)
        {
            if (CoopSessionState.Role != CoopRole.Client || packet == null) return;

            // If Client is currently inside UICustomizePopup or UIPassiveSuccessionPopup,
            // defer replacing LibraryModel until they close/save the popup so they are never kicked out!
            if (FloorRosterService.IsModalEditorOpen())
            {
                if (_deferredClientSnapshot == null || packet.Version >= _deferredClientSnapshot.Version)
                {
                    _deferredClientSnapshot = packet;
                }
                if (!string.IsNullOrEmpty(packet.Notice))
                {
                    CoopSessionState.StatusMessage = packet.Notice;
                }
                return;
            }

            _deferredClientSnapshot = null;
            ApplySnapshotAndRefreshClient(packet);
        }

        private static void ApplySnapshotAndRefreshClient(HostStateSnapshotPacket packet)
        {
            if (HostSaveSnapshotService.ApplyHostSnapshot(packet))
            {
                RuinaSimpleCoop.Features.Appearance.PlayerAppearanceService.ClientApplyCachedAppearances();
                UnitOwnershipService.ApplyOwnerNameTags();
                FloorRosterService.RefreshActiveRosterUi();
            }
        }

        public static void ClientHandleLoadoutResult(LoadoutActionResultPacket packet)
        {
            if (packet == null) return;
            if (!string.IsNullOrEmpty(packet.Reason))
            {
                CoopSessionState.StatusMessage = packet.Accepted
                    ? packet.Reason
                    : $"Action blocked: {packet.Reason}";
            }
        }

        // ------------------------------------------------------------------
        // Client -> Host Request Senders
        // ------------------------------------------------------------------

        public static void ClientSendEquipBook(UnitDataModel unit, BookModel newBook)
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            if (!UnitOwnershipService.TryLocateUnit(unit, out SephirahType sep, out int slotIdx)) return;

            var pkt = new EquipBookRequestPacket
            {
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                BookInstanceId = newBook != null ? UnitOwnershipService.GetBookInstanceId(newBook) : -1
            };
            CoopLobbyManager.ClientSend(PacketType.EquipBookRequest, JsonUtility.ToJson(pkt));
        }

        public static void ClientSendAddCard(UnitDataModel unit, LorId cardId)
        {
            if (CoopSessionState.Role != CoopRole.Client || cardId == null) return;
            if (!UnitOwnershipService.TryLocateUnit(unit, out SephirahType sep, out int slotIdx)) return;

            int deckIdx = unit.bookItem != null ? unit.bookItem.GetCurrentDeckIndex() : 0;
            var pkt = new AddCardRequestPacket
            {
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                CardId = cardId.id,
                CardPackageId = cardId.packageId ?? "",
                DeckIndex = deckIdx
            };
            CoopLobbyManager.ClientSend(PacketType.AddCardRequest, JsonUtility.ToJson(pkt));
        }

        public static void ClientSendRemoveCard(UnitDataModel unit, LorId cardId)
        {
            if (CoopSessionState.Role != CoopRole.Client || cardId == null) return;
            if (!UnitOwnershipService.TryLocateUnit(unit, out SephirahType sep, out int slotIdx)) return;

            int deckIdx = unit.bookItem != null ? unit.bookItem.GetCurrentDeckIndex() : 0;
            var pkt = new RemoveCardRequestPacket
            {
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                CardId = cardId.id,
                CardPackageId = cardId.packageId ?? "",
                DeckIndex = deckIdx
            };
            CoopLobbyManager.ClientSend(PacketType.RemoveCardRequest, JsonUtility.ToJson(pkt));
        }

        public static void ClientSendEmptyDeck(UnitDataModel unit, bool allDecks)
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            if (!UnitOwnershipService.TryLocateUnit(unit, out SephirahType sep, out int slotIdx)) return;

            var pkt = new EmptyDeckRequestPacket
            {
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                AllDecks = allDecks
            };
            CoopLobbyManager.ClientSend(PacketType.EmptyDeckRequest, JsonUtility.ToJson(pkt));
        }

        public static void ClientSendPassiveSync(UnitDataModel unit, BookModel book)
        {
            if (CoopSessionState.Role != CoopRole.Client || unit == null || book == null) return;
            if (!UnitOwnershipService.TryLocateUnit(unit, out SephirahType sep, out int slotIdx)) return;

            var pkt = new PassiveSyncRequestPacket
            {
                Sephirah = (int)sep,
                SlotIndex = slotIdx
            };

            var equippedBooks = book.GetEquipedBookList(origin: false);
            if (equippedBooks != null)
            {
                for (int i = 0; i < equippedBooks.Count; i++)
                {
                    int instId = UnitOwnershipService.GetBookInstanceId(equippedBooks[i]);
                    if (instId >= 0) pkt.EquippedPassiveBookInstanceIds.Add(instId);
                }
            }

            var passives = book.GetPassiveInfoList(onlyActivated: true);
            if (passives != null)
            {
                for (int i = 0; i < passives.Count; i++)
                {
                    if (passives[i] != null && passives[i].passive != null && passives[i].passive.id != null)
                    {
                        pkt.ActivatedPassiveIds.Add(passives[i].passive.id.id);
                        pkt.ActivatedPassivePackageIds.Add(passives[i].passive.id.packageId ?? "");
                    }
                }
            }

            CoopLobbyManager.ClientSend(PacketType.PassiveSyncRequest, JsonUtility.ToJson(pkt));
        }

        // ------------------------------------------------------------------
        // Host Request Handlers (Authoritative Ownership + FCFS Validation)
        // ------------------------------------------------------------------

        public static void HostHandleEquipBook(string connId, LobbyPlayerState sender, EquipBookRequestPacket req)
        {
            if (sender == null || req == null) return;

            if (!UnitOwnershipService.CanPlayerModifySlot(sender.PlayerId, req.SlotIndex, out string ownerName))
            {
                SendResult(connId, false, $"Slot #{req.SlotIndex} belongs to {ownerName}.");
                return;
            }

            var unit = UnitOwnershipService.GetUnitBySlot((SephirahType)req.Sephirah, req.SlotIndex);
            if (unit == null)
            {
                SendResult(connId, false, "Target librarian not found on Host.");
                return;
            }

            BookModel targetBook = null;
            if (req.BookInstanceId >= 0 && BookInventoryModel.Instance != null)
            {
                targetBook = BookInventoryModel.Instance.GetBookByInstanceId(req.BookInstanceId);
                if (targetBook == null)
                {
                    SendResult(connId, false, "Key Page not found in Host inventory.");
                    return;
                }

                if (!UnitOwnershipService.CanPlayerUseBookFCFS(sender.PlayerId, targetBook, out string heldBy))
                {
                    SendResult(connId, false, $"Key Page '{targetBook.Name}' is already equipped by {heldBy} (FCFS).");
                    HostBroadcastSnapshot(null, connId);
                    return;
                }
            }

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                unit.EquipBook(targetBook, false, false);
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }

            string bookLabel = targetBook != null ? targetBook.Name : "Default";
            string notice = $"{sender.PlayerName} equipped {bookLabel}.";
            CoopSessionState.StatusMessage = notice;
            CoopLobbyManager.HostSaveSlotProfile(req.SlotIndex, unit, allowOverwriteWithBasicBook: targetBook == null);
            UnitOwnershipService.ApplyOwnerNameTags();
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: true, singlePortraitUnit: unit);
            LoadoutDeltaService.HostBroadcastEquipBook((SephirahType)req.Sephirah, req.SlotIndex, targetBook, notice);
        }

        public static void HostHandleAddCard(string connId, LobbyPlayerState sender, AddCardRequestPacket req)
        {
            if (sender == null || req == null) return;

            if (!UnitOwnershipService.CanPlayerModifySlot(sender.PlayerId, req.SlotIndex, out string ownerName))
            {
                SendResult(connId, false, $"Slot #{req.SlotIndex} belongs to {ownerName}.");
                return;
            }

            var unit = UnitOwnershipService.GetUnitBySlot((SephirahType)req.Sephirah, req.SlotIndex);
            if (unit == null)
            {
                SendResult(connId, false, "Target librarian not found on Host.");
                return;
            }

            var cardId = MakeLorId(req.CardPackageId, req.CardId);

            CardEquipState result;
            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                if (unit.bookItem != null && req.DeckIndex >= 0 && unit.bookItem.GetCurrentDeckIndex() != req.DeckIndex)
                {
                    unit.bookItem.ChangeDeck(req.DeckIndex);
                }
                result = unit.AddCardFromInventory(cardId);
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }

            if (result != CardEquipState.Equippable)
            {
                SendResult(connId, false, $"Cannot add card: {result}.");
                HostBroadcastSnapshot(null, connId);
                return;
            }

            CoopLobbyManager.HostSaveSlotProfile(req.SlotIndex, unit);
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: false);
            LoadoutDeltaService.HostBroadcastAddCard((SephirahType)req.Sephirah, req.SlotIndex, cardId, req.DeckIndex, $"{sender.PlayerName} updated their deck.");
        }

        public static void HostHandleRemoveCard(string connId, LobbyPlayerState sender, RemoveCardRequestPacket req)
        {
            if (sender == null || req == null) return;

            if (!UnitOwnershipService.CanPlayerModifySlot(sender.PlayerId, req.SlotIndex, out string ownerName))
            {
                SendResult(connId, false, $"Slot #{req.SlotIndex} belongs to {ownerName}.");
                return;
            }

            var unit = UnitOwnershipService.GetUnitBySlot((SephirahType)req.Sephirah, req.SlotIndex);
            if (unit == null) return;

            var cardId = MakeLorId(req.CardPackageId, req.CardId);
            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                if (unit.bookItem != null && req.DeckIndex >= 0 && unit.bookItem.GetCurrentDeckIndex() != req.DeckIndex)
                {
                    unit.bookItem.ChangeDeck(req.DeckIndex);
                }
                unit.MoveCardToInventory(cardId);
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }

            CoopLobbyManager.HostSaveSlotProfile(req.SlotIndex, unit);
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: false);
            LoadoutDeltaService.HostBroadcastRemoveCard((SephirahType)req.Sephirah, req.SlotIndex, cardId, req.DeckIndex, $"{sender.PlayerName} returned a card to shared inventory.");
        }

        public static void HostHandleEmptyDeck(string connId, LobbyPlayerState sender, EmptyDeckRequestPacket req)
        {
            if (sender == null || req == null) return;

            if (!UnitOwnershipService.CanPlayerModifySlot(sender.PlayerId, req.SlotIndex, out string ownerName))
            {
                SendResult(connId, false, $"Slot #{req.SlotIndex} belongs to {ownerName}.");
                return;
            }

            var unit = UnitOwnershipService.GetUnitBySlot((SephirahType)req.Sephirah, req.SlotIndex);
            if (unit == null) return;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                if (req.AllDecks)
                    unit.EmptyDeckToInventoryAll();
                else
                    unit.EmptyDeckToInventory();
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }

            CoopLobbyManager.HostSaveSlotProfile(req.SlotIndex, unit);
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: false);
            LoadoutDeltaService.HostBroadcastEmptyDeck((SephirahType)req.Sephirah, req.SlotIndex, req.AllDecks, $"{sender.PlayerName} emptied their deck.");
        }

        public static void HostHandlePassiveSync(string connId, LobbyPlayerState sender, PassiveSyncRequestPacket req)
        {
            if (sender == null || req == null) return;

            if (!UnitOwnershipService.CanPlayerModifySlot(sender.PlayerId, req.SlotIndex, out string ownerName))
            {
                SendResult(connId, false, $"Slot #{req.SlotIndex} belongs to {ownerName}.");
                HostBroadcastSnapshot(null, connId);
                return;
            }

            var unit = UnitOwnershipService.GetUnitBySlot((SephirahType)req.Sephirah, req.SlotIndex);
            if (unit == null || unit.bookItem == null)
            {
                SendResult(connId, false, "Target librarian has no Key Page.");
                HostBroadcastSnapshot(null, connId);
                return;
            }

            var sourceBooks = new List<BookModel>();
            if (req.EquippedPassiveBookInstanceIds != null && BookInventoryModel.Instance != null)
            {
                foreach (int instId in req.EquippedPassiveBookInstanceIds)
                {
                    var book = BookInventoryModel.Instance.GetBookByInstanceId(instId);
                    if (book == null) continue;

                    if (!UnitOwnershipService.CanPlayerUseBookFCFS(sender.PlayerId, book, out string heldBy))
                    {
                        SendResult(connId, false, $"Passive source '{book.Name}' is already in use by {heldBy} (FCFS).");
                        HostBroadcastSnapshot(null, connId);
                        return;
                    }
                    sourceBooks.Add(book);
                }
            }

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                var targetBook = unit.bookItem;
                targetBook.InitReservedDataForPassiveSuccession();
                targetBook.ReleaseAllEquipedPassiveBooks(origin: false);

                for (int i = 0; i < sourceBooks.Count; i++)
                {
                    targetBook.EquipGivePassiveBook(sourceBooks[i]);
                }

                if (req.ActivatedPassiveIds != null && req.ActivatedPassivePackageIds != null)
                {
                    var activatedList = new List<RuinaSimpleCoop.Config.LorIdDto>();
                    int count = Math.Min(req.ActivatedPassiveIds.Count, req.ActivatedPassivePackageIds.Count);
                    for (int i = 0; i < count; i++)
                    {
                        activatedList.Add(new RuinaSimpleCoop.Config.LorIdDto
                        {
                            Id = req.ActivatedPassiveIds[i],
                            PackageId = req.ActivatedPassivePackageIds[i] ?? ""
                        });
                    }
                    HostLobbyBackupService.ApplyPassiveFilterIfSpecified(targetBook, hasFilter: true, activatedList);
                }

                targetBook.ApplyPassiveSuccession();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] HostHandlePassiveSync warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }

            CoopLobbyManager.HostSaveSlotProfile(req.SlotIndex, unit);
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: false);
            LoadoutDeltaService.HostBroadcastPassiveSync((SephirahType)req.Sephirah, req.SlotIndex, unit.bookItem, $"{sender.PlayerName} updated Passive Attribution.");
        }

        public static void HostHandleFullSnapshotRequest(string connId)
        {
            if (CoopSessionState.Role != CoopRole.Host || string.IsNullOrEmpty(connId)) return;
            HostBroadcastSnapshot(null, connId);
        }

        /// <summary>
        /// Solo-test helper: lets a Dummy Client equip the first available unequipped Key Page
        /// so the Host can verify FCFS lock behavior solo.
        /// </summary>
        public static bool DummyEquipFirstAvailableBook(string dummyId)
        {
            if (CoopSessionState.Role != CoopRole.Host) return false;
            if (BookInventoryModel.Instance == null) return false;

            int dummySlot = -1;
            for (int i = 0; i < CoopSessionState.Slots.Count; i++)
            {
                if (CoopSessionState.Slots[i].OwnerPlayerId == dummyId)
                {
                    dummySlot = i;
                    break;
                }
            }
            if (dummySlot < 0) return false;

            SephirahType activeSep = global::UI.UIController.Instance != null && global::UI.UIController.Instance.CurrentSephirah != SephirahType.None
                ? global::UI.UIController.Instance.CurrentSephirah
                : SephirahType.Keter;

            var unit = UnitOwnershipService.GetUnitBySlot(activeSep, dummySlot);
            if (unit == null) return false;

            var freeBooks = BookInventoryModel.Instance.GetBookList_equipWithOutEquipedBook();
            if (freeBooks == null || freeBooks.Count == 0)
            {
                CoopSessionState.StatusMessage = "No free Key Pages available for Dummy to equip.";
                return false;
            }

            BookModel chosen = null;
            for (int i = 0; i < freeBooks.Count; i++)
            {
                if (freeBooks[i] != null && !freeBooks[i].IsBasicBook() &&
                    UnitOwnershipService.CanPlayerUseBookFCFS(dummyId, freeBooks[i], out _))
                {
                    chosen = freeBooks[i];
                    break;
                }
            }

            if (chosen == null)
            {
                CoopSessionState.StatusMessage = "No eligible Key Page for Dummy to equip.";
                return false;
            }

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                unit.EquipBook(chosen, false, false);
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }

            string notice = $"Dummy equipped '{chosen.Name}' on {activeSep} slot #{dummySlot} (FCFS locked).";
            CoopSessionState.StatusMessage = notice;
            UnitOwnershipService.ApplyOwnerNameTags();
            FloorRosterService.RefreshActiveRosterUi();
            HostBroadcastSnapshot(notice);
            return true;
        }

        private static LorId MakeLorId(string packageId, int id)
        {
            return string.IsNullOrEmpty(packageId) ? new LorId(id) : new LorId(packageId, id);
        }

        private static void SendResult(string connId, bool accepted, string reason)
        {
            var pkt = new LoadoutActionResultPacket
            {
                Accepted = accepted,
                Reason = reason
            };
            CoopLobbyManager.HostSendTo(connId, PacketType.LoadoutActionResult, JsonUtility.ToJson(pkt));
        }
    }
}
