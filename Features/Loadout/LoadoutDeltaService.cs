using System;
using System.Collections.Generic;
using HarmonyLib;
using RuinaSimpleCoop.Config;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Appearance;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Roster;
using RuinaSimpleCoop.Features.Save;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Loadout
{
    /// <summary>
    /// Lightweight per-action delta broadcaster & in-place Client applier for all loadout edits
    /// (Key Page, Combat Page, Passive Attribution, Battle Symbols, Appearance Projection).
    /// Eliminates full LibraryModel SaveData serialization/reload stalls on every click.
    /// </summary>
    public static class LoadoutDeltaService
    {
        private static readonly AccessTools.FieldRef<UnitDataModel, BookModel> UnitCustomBookItemRef =
            AccessTools.FieldRefAccess<UnitDataModel, BookModel>("_CustomBookItem");

        private static float _lastSnapshotFallbackRequestAt = -10f;
        private static bool _pendingDeltaUiRefresh;
        private static bool _pendingDeltaReloadPortrait;

        public static void ClearPendingUiRefresh()
        {
            _pendingDeltaUiRefresh = false;
            _pendingDeltaReloadPortrait = false;
        }

        public static void FlushPendingUiRefreshIfReady()
        {
            if (!_pendingDeltaUiRefresh) return;
            if (FloorRosterService.IsModalEditorOpen()) return;

            bool reloadPortrait = _pendingDeltaReloadPortrait;
            _pendingDeltaUiRefresh = false;
            _pendingDeltaReloadPortrait = false;

            if (reloadPortrait)
            {
                UnitOwnershipService.ApplyOwnerNameTags();
            }
            FloorRosterService.RefreshActiveRosterUi(reloadPortraits: reloadPortrait);
        }

        // ------------------------------------------------------------------
        // Host Delta Broadcasters
        // ------------------------------------------------------------------

        public static void HostBroadcastEquipBook(SephirahType sep, int slotIdx, BookModel newBook, string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            var pkt = new LoadoutDeltaPacket
            {
                Action = LoadoutDeltaAction.EquipBook,
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                BookInstanceId = newBook != null ? UnitOwnershipService.GetBookInstanceId(newBook) : -1,
                Notice = notice ?? ""
            };
            Broadcast(pkt);
        }

        public static void HostBroadcastAddCard(SephirahType sep, int slotIdx, LorId cardId, int deckIdx, string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host || cardId == null) return;
            var pkt = new LoadoutDeltaPacket
            {
                Action = LoadoutDeltaAction.AddCard,
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                CardId = cardId.id,
                CardPackageId = cardId.packageId ?? "",
                DeckIndex = deckIdx,
                Notice = notice ?? ""
            };
            Broadcast(pkt);
        }

        public static void HostBroadcastRemoveCard(SephirahType sep, int slotIdx, LorId cardId, int deckIdx, string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host || cardId == null) return;
            var pkt = new LoadoutDeltaPacket
            {
                Action = LoadoutDeltaAction.RemoveCard,
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                CardId = cardId.id,
                CardPackageId = cardId.packageId ?? "",
                DeckIndex = deckIdx,
                Notice = notice ?? ""
            };
            Broadcast(pkt);
        }

        public static void HostBroadcastEmptyDeck(SephirahType sep, int slotIdx, bool allDecks, string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            var pkt = new LoadoutDeltaPacket
            {
                Action = LoadoutDeltaAction.EmptyDeck,
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                AllDecks = allDecks,
                Notice = notice ?? ""
            };
            Broadcast(pkt);
        }

        public static void HostBroadcastPassiveSync(SephirahType sep, int slotIdx, BookModel book, string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host || book == null) return;
            var pkt = new LoadoutDeltaPacket
            {
                Action = LoadoutDeltaAction.PassiveSync,
                Sephirah = (int)sep,
                SlotIndex = slotIdx,
                Notice = notice ?? ""
            };

            var equippedBooks = PassiveSuccessionHelper.GetPassiveSourceBooks(book, useReserved: false);
            for (int i = 0; i < equippedBooks.Count; i++)
            {
                int instId = UnitOwnershipService.GetBookInstanceId(equippedBooks[i]);
                if (instId >= 0) pkt.EquippedPassiveBookInstanceIds.Add(instId);
            }

            var passives = PassiveSuccessionHelper.CaptureAttributedPassiveIds(book, useReserved: false);
            for (int i = 0; i < passives.Count; i++)
            {
                pkt.ActivatedPassiveIds.Add(passives[i].Id);
                pkt.ActivatedPassivePackageIds.Add(passives[i].PackageId ?? "");
            }

            Broadcast(pkt);
        }

        public static void HostBroadcastBattleSymbol(int slotIdx, BattleSymbolStateDto state, string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host || state == null) return;
            var pkt = new LoadoutDeltaPacket
            {
                Action = LoadoutDeltaAction.BattleSymbolSync,
                SlotIndex = slotIdx,
                EquippedGiftIds = state.EquippedGiftIds != null ? new List<int>(state.EquippedGiftIds) : new List<int>(),
                HiddenGiftIds = state.HiddenGiftIds != null ? new List<int>(state.HiddenGiftIds) : new List<int>(),
                Notice = notice ?? ""
            };
            Broadcast(pkt);
        }

        public static void HostBroadcastProjection(int slotIdx, UnitDataModel unit, string notice)
        {
            if (CoopSessionState.Role != CoopRole.Host || unit == null) return;
            var customBook = unit.GetCustomBookItemData();
            var cid = customBook != null ? customBook.GetBookClassInfoId() : null;

            var pkt = new LoadoutDeltaPacket
            {
                Action = LoadoutDeltaAction.ProjectionSync,
                SlotIndex = slotIdx,
                HasCustomBook = cid != null && cid != LorId.None,
                CustomBookId = cid != null && cid != LorId.None ? cid.id : 0,
                CustomBookPackageId = cid != null && cid != LorId.None ? (cid.packageId ?? "") : "",
                WorkshopSkin = unit.workshopSkin ?? "",
                Notice = notice ?? ""
            };
            Broadcast(pkt);
        }

        private static void Broadcast(LoadoutDeltaPacket pkt)
        {
            CoopLobbyManager.HostBroadcast(PacketType.LoadoutDeltaSync, PacketSerializer.Serialize(pkt));
        }

        // ------------------------------------------------------------------
        // Client In-Place Delta Applier (Zero LoadFromSaveData Stall)
        // ------------------------------------------------------------------

        public static void ClientHandleLoadoutDelta(LoadoutDeltaPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            bool reloadPortrait = false;
            UnitDataModel affectedUnit = null;
            bool needFallbackSnapshot = false;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;

                switch (pkt.Action)
                {
                    case LoadoutDeltaAction.EquipBook:
                    {
                        affectedUnit = UnitOwnershipService.GetUnitBySlot((SephirahType)pkt.Sephirah, pkt.SlotIndex);
                        if (affectedUnit == null)
                        {
                            needFallbackSnapshot = true;
                            break;
                        }

                        BookModel targetBook = null;
                        if (pkt.BookInstanceId >= 0)
                        {
                            targetBook = BookInventoryModel.Instance?.GetBookByInstanceId(pkt.BookInstanceId);
                            if (targetBook == null)
                            {
                                needFallbackSnapshot = true;
                                break;
                            }
                        }

                        affectedUnit.EquipBook(targetBook, false, false);
                        reloadPortrait = true;
                        break;
                    }

                    case LoadoutDeltaAction.AddCard:
                    {
                        affectedUnit = UnitOwnershipService.GetUnitBySlot((SephirahType)pkt.Sephirah, pkt.SlotIndex);
                        if (affectedUnit == null)
                        {
                            needFallbackSnapshot = true;
                            break;
                        }

                        int prevDeck = affectedUnit.bookItem != null ? affectedUnit.bookItem.GetCurrentDeckIndex() : 0;
                        if (affectedUnit.bookItem != null && pkt.DeckIndex >= 0 && prevDeck != pkt.DeckIndex)
                        {
                            affectedUnit.bookItem.ChangeDeck(pkt.DeckIndex);
                        }

                        var cardId = MakeLorId(pkt.CardPackageId, pkt.CardId);
                        var res = affectedUnit.AddCardFromInventory(cardId);
                        if (res != CardEquipState.Equippable)
                        {
                            needFallbackSnapshot = true;
                        }
                        break;
                    }

                    case LoadoutDeltaAction.RemoveCard:
                    {
                        affectedUnit = UnitOwnershipService.GetUnitBySlot((SephirahType)pkt.Sephirah, pkt.SlotIndex);
                        if (affectedUnit == null)
                        {
                            needFallbackSnapshot = true;
                            break;
                        }

                        if (affectedUnit.bookItem != null && pkt.DeckIndex >= 0 && affectedUnit.bookItem.GetCurrentDeckIndex() != pkt.DeckIndex)
                        {
                            affectedUnit.bookItem.ChangeDeck(pkt.DeckIndex);
                        }

                        var cardId = MakeLorId(pkt.CardPackageId, pkt.CardId);
                        affectedUnit.MoveCardToInventory(cardId);
                        break;
                    }

                    case LoadoutDeltaAction.EmptyDeck:
                    {
                        affectedUnit = UnitOwnershipService.GetUnitBySlot((SephirahType)pkt.Sephirah, pkt.SlotIndex);
                        if (affectedUnit == null)
                        {
                            needFallbackSnapshot = true;
                            break;
                        }

                        if (pkt.AllDecks)
                            affectedUnit.EmptyDeckToInventoryAll();
                        else
                            affectedUnit.EmptyDeckToInventory();
                        break;
                    }

                    case LoadoutDeltaAction.PassiveSync:
                    {
                        affectedUnit = UnitOwnershipService.GetUnitBySlot((SephirahType)pkt.Sephirah, pkt.SlotIndex);
                        if (affectedUnit == null || affectedUnit.bookItem == null)
                        {
                            needFallbackSnapshot = true;
                            break;
                        }

                        var targetBook = affectedUnit.bookItem;
                        var sourceBooks = new List<BookModel>();

                        if (pkt.EquippedPassiveBookInstanceIds != null && BookInventoryModel.Instance != null)
                        {
                            for (int i = 0; i < pkt.EquippedPassiveBookInstanceIds.Count; i++)
                            {
                                var pBook = BookInventoryModel.Instance.GetBookByInstanceId(pkt.EquippedPassiveBookInstanceIds[i]);
                                if (pBook == null)
                                {
                                    needFallbackSnapshot = true;
                                    break;
                                }
                                sourceBooks.Add(pBook);
                            }
                        }

                        if (!needFallbackSnapshot)
                        {
                            var desiredPassives = PassiveSuccessionHelper.ConvertParallelListsToLorIds(
                                pkt.ActivatedPassiveIds,
                                pkt.ActivatedPassivePackageIds);
                            PassiveSuccessionHelper.ApplyPassives(targetBook, sourceBooks, desiredPassives);
                        }
                        break;
                    }

                    case LoadoutDeltaAction.BattleSymbolSync:
                    {
                        var state = new BattleSymbolStateDto
                        {
                            HasData = true,
                            UnlockedGiftIds = pkt.EquippedGiftIds != null ? new List<int>(pkt.EquippedGiftIds) : new List<int>(),
                            EquippedGiftIds = pkt.EquippedGiftIds ?? new List<int>(),
                            HiddenGiftIds = pkt.HiddenGiftIds ?? new List<int>()
                        };

                        var floors = FloorRosterService.GetOpenedFloorsSafe();
                        var activeSep = global::UI.UIController.Instance != null ? global::UI.UIController.Instance.CurrentSephirah : SephirahType.None;
                        for (int f = 0; f < floors.Count; f++)
                        {
                            var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                            if (rawUnits == null || pkt.SlotIndex < 0 || pkt.SlotIndex >= rawUnits.Count) continue;
                            var targetUnit = rawUnits[pkt.SlotIndex];
                            if (targetUnit == null) continue;
                            bool isCurrentFloor = floors[f].Sephirah == activeSep;
                            HostLobbyBackupService.ApplyBattleSymbols(
                                targetUnit,
                                state,
                                unlockFromDto: true,
                                refreshRenderer: isCurrentFloor,
                                trackTempCoopUnlocks: true);
                            if (isCurrentFloor) affectedUnit = targetUnit;
                        }
                        reloadPortrait = true;
                        break;
                    }

                    case LoadoutDeltaAction.ProjectionSync:
                    {
                        var floors = FloorRosterService.GetOpenedFloorsSafe();
                        var activeSep = global::UI.UIController.Instance != null ? global::UI.UIController.Instance.CurrentSephirah : SephirahType.None;
                        for (int f = 0; f < floors.Count; f++)
                        {
                            var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                            if (rawUnits == null || pkt.SlotIndex < 0 || pkt.SlotIndex >= rawUnits.Count) continue;
                            var targetUnit = rawUnits[pkt.SlotIndex];
                            if (targetUnit == null) continue;

                            if (pkt.HasCustomBook && BookXmlList.Instance != null)
                            {
                                var xmlInfo = BookXmlList.Instance.GetData(MakeLorId(pkt.CustomBookPackageId, pkt.CustomBookId));
                                if (xmlInfo != null)
                                {
                                    xmlInfo.canNotEquip = false;
                                    var copy = new BookModel(xmlInfo);
                                    if (UnitCustomBookItemRef != null) UnitCustomBookItemRef(targetUnit) = copy;
                                    else targetUnit.EquipCustomCoreBook(copy);
                                }
                            }
                            else if (UnitCustomBookItemRef != null)
                            {
                                UnitCustomBookItemRef(targetUnit) = null;
                            }

                            if (!string.IsNullOrEmpty(pkt.WorkshopSkin) &&
                                CustomizingResourceLoader.Instance != null &&
                                CustomizingResourceLoader.Instance.IsExistWorkshopSkinData(pkt.WorkshopSkin))
                            {
                                targetUnit.workshopSkin = pkt.WorkshopSkin;
                            }
                            else
                            {
                                targetUnit.workshopSkin = "";
                            }

                            if (floors[f].Sephirah == activeSep) affectedUnit = targetUnit;
                        }
                        reloadPortrait = true;
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleLoadoutDelta warning: {ex.Message}");
                needFallbackSnapshot = true;
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }

            if (needFallbackSnapshot)
            {
                float now = Time.realtimeSinceStartup;
                if (now - _lastSnapshotFallbackRequestAt > 1.0f)
                {
                    _lastSnapshotFallbackRequestAt = now;
                    CoopLobbyManager.ClientSend(PacketType.RequestFullSnapshot, "{}");
                }
                return;
            }

            if (!string.IsNullOrEmpty(pkt.Notice))
            {
                CoopSessionState.StatusMessage = pkt.Notice;
            }

            if (!FloorRosterService.IsModalEditorOpen())
            {
                if (reloadPortrait)
                {
                    UnitOwnershipService.ApplyOwnerNameTags();
                }
                FloorRosterService.RefreshActiveRosterUi(
                    reloadPortraits: reloadPortrait,
                    singlePortraitUnit: reloadPortrait ? affectedUnit : null);
            }
            else
            {
                _pendingDeltaUiRefresh = true;
                if (reloadPortrait) _pendingDeltaReloadPortrait = true;
            }
        }

        private static LorId MakeLorId(string packageId, int id)
        {
            return string.IsNullOrEmpty(packageId) ? new LorId(id) : new LorId(packageId, id);
        }
    }
}
