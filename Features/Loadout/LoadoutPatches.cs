using System;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Loadout
{
    /// <summary>
    /// Intercepts the game's native Key Page, Combat Page, and Passive Attribution UI actions
    /// to enforce Unit Ownership and First-Come-First-Served (FCFS) inventory rules,
    /// routing Client edits through Host and broadcasting Host edits to Clients.
    /// </summary>
    [HarmonyPatch(typeof(UnitDataModel))]
    internal static class UnitLoadoutPatches
    {
        private static bool ShouldIntercept()
        {
            return CoopSessionState.Role != CoopRole.Offline && !CoopSessionState.IsApplyingNetworkSync;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.EquipBook), new Type[] { typeof(BookModel), typeof(bool), typeof(bool) })]
        private static bool EquipBook_Prefix(UnitDataModel __instance, BookModel newBook, bool isEnemySetting, ref bool __result, out BookModel __state)
        {
            __state = __instance != null ? __instance.bookItem : null;
            if (isEnemySetting || !ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = false;
                return false;
            }

            if (newBook != null && !UnitOwnershipService.CanPlayerUseBookFCFS(CoopSessionState.LocalPlayerId, newBook, out string heldBy))
            {
                CoopSessionState.StatusMessage = $"Locked (FCFS): '{newBook.Name}' is already equipped by {heldBy}.";
                __result = false;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendEquipBook(__instance, newBook);
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(UnitDataModel.EquipBook), new Type[] { typeof(BookModel), typeof(bool), typeof(bool) })]
        private static void EquipBook_Postfix(UnitDataModel __instance, BookModel newBook, bool isEnemySetting, BookModel __state)
        {
            // Note: vanilla UnitDataModel.EquipBook always returns false even on success,
            // so detect actual changes by comparing bookItem before/after.
            if (isEnemySetting || __instance == null) return;
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            if (ReferenceEquals(__state, __instance.bookItem)) return;

            string bookName = newBook != null ? newBook.Name : "Default";
            if (UnitOwnershipService.TryLocateUnit(__instance, out SephirahType sep, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, __instance, allowOverwriteWithBasicBook: newBook == null);
                LoadoutDeltaService.HostBroadcastEquipBook(sep, slotIdx, newBook, $"Host equipped {bookName}.");
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.EquipCustomCoreBook), new Type[] { typeof(BookModel) })]
        private static bool EquipCustomCoreBook_Prefix(UnitDataModel __instance, out BookModel __state)
        {
            __state = __instance != null ? __instance.GetCustomBookItemData() : null;
            if (!ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: Appearance Projection belongs to {ownerName}.";
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(UnitDataModel.EquipCustomCoreBook), new Type[] { typeof(BookModel) })]
        private static void EquipCustomCoreBook_Postfix(UnitDataModel __instance, BookModel __state)
        {
            if (__instance == null) return;
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            if (ReferenceEquals(__state, __instance.GetCustomBookItemData())) return;

            // When saving inside UICustomizePopup, OnClickSave_Postfix already saves & broadcasts appearance + projection once
            if (global::UI.UICustomizePopup.Instance != null && global::UI.UICustomizePopup.Instance.IsOpened()) return;

            if (UnitOwnershipService.TryLocateUnit(__instance, out _, out int slotIdx))
            {
                Appearance.PlayerLoadoutProfileService.PropagateProjectionAcrossFloors(slotIdx, __instance);
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, __instance);
                LoadoutDeltaService.HostBroadcastProjection(slotIdx, __instance, "Host updated Appearance Projection.");
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.AddCardFromInventory), new Type[] { typeof(LorId) })]
        private static bool AddCardFromInventory_Prefix(UnitDataModel __instance, LorId cardId, ref CardEquipState __result)
        {
            if (!ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = CardEquipState.LackOfCards;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendAddCard(__instance, cardId);
                __result = CardEquipState.LackOfCards;
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(UnitDataModel.AddCardFromInventory), new Type[] { typeof(LorId) })]
        private static void AddCardFromInventory_Postfix(UnitDataModel __instance, LorId cardId, CardEquipState __result)
        {
            if (__result != CardEquipState.Equippable) return;
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;

            if (__instance != null && UnitOwnershipService.TryLocateUnit(__instance, out SephirahType sep, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, __instance);
                int deckIdx = __instance.bookItem != null ? __instance.bookItem.GetCurrentDeckIndex() : 0;
                LoadoutDeltaService.HostBroadcastAddCard(sep, slotIdx, cardId, deckIdx, "Host updated deck.");
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.MoveCardToInventory), new Type[] { typeof(LorId) })]
        private static bool MoveCardToInventory_Prefix(UnitDataModel __instance, LorId cardId, ref bool __result)
        {
            if (!ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = false;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendRemoveCard(__instance, cardId);
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(UnitDataModel.MoveCardToInventory), new Type[] { typeof(LorId) })]
        private static void MoveCardToInventory_Postfix(UnitDataModel __instance, LorId cardId, bool __result)
        {
            if (!__result) return;
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;

            if (__instance != null && UnitOwnershipService.TryLocateUnit(__instance, out SephirahType sep, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, __instance);
                int deckIdx = __instance.bookItem != null ? __instance.bookItem.GetCurrentDeckIndex() : 0;
                LoadoutDeltaService.HostBroadcastRemoveCard(sep, slotIdx, cardId, deckIdx, "Host returned a card to shared inventory.");
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.EmptyDeckToInventory))]
        private static bool EmptyDeckToInventory_Prefix(UnitDataModel __instance)
        {
            if (!ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendEmptyDeck(__instance, allDecks: false);
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(UnitDataModel.EmptyDeckToInventory))]
        private static void EmptyDeckToInventory_Postfix(UnitDataModel __instance)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            if (__instance != null && UnitOwnershipService.TryLocateUnit(__instance, out SephirahType sep, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, __instance);
                LoadoutDeltaService.HostBroadcastEmptyDeck(sep, slotIdx, allDecks: false, "Host emptied deck.");
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.EquipBookForUI), new Type[] { typeof(BookModel), typeof(bool), typeof(bool) })]
        private static bool EquipBookForUI_Prefix(UnitDataModel __instance, BookModel newBook, bool isEnemySetting, ref bool __result)
        {
            if (isEnemySetting || !ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = false;
                return false;
            }

            if (newBook != null && !UnitOwnershipService.CanPlayerUseBookFCFS(CoopSessionState.LocalPlayerId, newBook, out string heldBy))
            {
                CoopSessionState.StatusMessage = $"Locked (FCFS): '{newBook.Name}' is already equipped by {heldBy}.";
                __result = false;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendEquipBook(__instance, newBook);
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.AddCardInDeckFromInventory), new Type[] { typeof(LOR_DiceSystem.DiceCardXmlInfo) })]
        private static bool AddCardInDeckFromInventory_Prefix(UnitDataModel __instance, LOR_DiceSystem.DiceCardXmlInfo card, ref CardEquipState __result)
        {
            if (!ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = CardEquipState.LackOfCards;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client && card != null && card.id != null)
            {
                SharedInventoryService.ClientSendAddCard(__instance, card.id);
                __result = CardEquipState.LackOfCards;
                return false;
            }

            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.RemoveCardInDeck), new Type[] { typeof(LOR_DiceSystem.DiceCardXmlInfo) })]
        private static bool RemoveCardInDeck_Prefix(UnitDataModel __instance, LOR_DiceSystem.DiceCardXmlInfo card, ref bool __result)
        {
            if (!ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = false;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client && card != null && card.id != null)
            {
                SharedInventoryService.ClientSendRemoveCard(__instance, card.id);
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(UnitDataModel.EmptyDeckToInventoryAll))]
        private static bool EmptyDeckToInventoryAll_Prefix(UnitDataModel __instance)
        {
            if (!ShouldIntercept()) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(__instance, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendEmptyDeck(__instance, allDecks: true);
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(UnitDataModel.EmptyDeckToInventoryAll))]
        private static void EmptyDeckToInventoryAll_Postfix(UnitDataModel __instance)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            if (__instance != null && UnitOwnershipService.TryLocateUnit(__instance, out SephirahType sep, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, __instance);
                LoadoutDeltaService.HostBroadcastEmptyDeck(sep, slotIdx, allDecks: true, "Host emptied all decks.");
            }
        }
    }

    [HarmonyPatch(typeof(BookModel))]
    internal static class PassiveSuccessionPatches
    {
        private static bool ShouldIntercept()
        {
            return CoopSessionState.Role != CoopRole.Offline && !CoopSessionState.IsApplyingNetworkSync;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(BookModel.AddCardFromInventoryToCurrentDeck), new Type[] { typeof(LorId) })]
        private static bool Book_AddCardToCurrentDeck_Prefix(BookModel __instance, LorId cardId, ref CardEquipState __result)
        {
            if (!ShouldIntercept()) return true;
            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit == null) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(ownerUnit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = CardEquipState.LackOfCards;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendAddCard(ownerUnit, cardId);
                __result = CardEquipState.LackOfCards;
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(BookModel.AddCardFromInventoryToCurrentDeck), new Type[] { typeof(LorId) })]
        private static void Book_AddCardToCurrentDeck_Postfix(BookModel __instance, CardEquipState __result)
        {
            if (__result != CardEquipState.Equippable) return;
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit != null && UnitOwnershipService.TryLocateUnit(ownerUnit, out _, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, ownerUnit);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(BookModel.MoveCardFromCurrentDeckToInventory), new Type[] { typeof(LorId) })]
        private static bool Book_MoveCardToInventory_Prefix(BookModel __instance, LorId cardId, ref bool __result)
        {
            if (!ShouldIntercept()) return true;
            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit == null) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(ownerUnit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                __result = false;
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendRemoveCard(ownerUnit, cardId);
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(BookModel.MoveCardFromCurrentDeckToInventory), new Type[] { typeof(LorId) })]
        private static void Book_MoveCardToInventory_Postfix(BookModel __instance, bool __result)
        {
            if (!__result || CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit != null && UnitOwnershipService.TryLocateUnit(ownerUnit, out _, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, ownerUnit);
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(BookModel.EmptyDeckToInventory))]
        private static bool Book_EmptyDeck_Prefix(BookModel __instance)
        {
            if (!ShouldIntercept()) return true;
            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit == null) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(ownerUnit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendEmptyDeck(ownerUnit, allDecks: false);
                return false;
            }

            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(BookModel.EmptyDeckToInventoryAll))]
        private static bool Book_EmptyDeckAll_Prefix(BookModel __instance)
        {
            if (!ShouldIntercept()) return true;
            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit == null) return true;

            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(ownerUnit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: This librarian belongs to {ownerName}.";
                return false;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                SharedInventoryService.ClientSendEmptyDeck(ownerUnit, allDecks: true);
                return false;
            }

            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(BookModel.EquipGivePassiveBook), new Type[] { typeof(BookModel) })]
        private static bool EquipGivePassiveBook_Prefix(BookModel __instance, BookModel book, ref bool __result)
        {
            if (!ShouldIntercept()) return true;

            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit != null && !UnitOwnershipService.CanLocalPlayerModifyUnit(ownerUnit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: Passive attribution belongs to {ownerName}.";
                __result = false;
                return false;
            }

            if (book != null && !UnitOwnershipService.CanPlayerUseBookFCFS(CoopSessionState.LocalPlayerId, book, out string heldBy))
            {
                CoopSessionState.StatusMessage = $"Locked (FCFS): '{book.Name}' is already used by {heldBy}.";
                __result = false;
                return false;
            }

            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(BookModel.ApplyPassiveSuccession))]
        private static bool ApplyPassiveSuccession_Prefix(BookModel __instance)
        {
            if (!ShouldIntercept()) return true;

            var popup = global::UI.UIPassiveSuccessionPopup.Instance;
            bool popupOpen = popup != null && popup.IsOpened();
            var activePopupBook = popupOpen ? popup.CurrentBookModel : null;

            if (CoopSessionState.Role == CoopRole.Client)
            {
                // UIPassiveSuccessionPopup loops over ALL books in BookInventoryModel on Apply.
                // Only send one PassiveSyncRequest for the book actually being edited, and suppress
                // local originData commits across all books until Host validates & broadcasts back.
                if (activePopupBook != null)
                {
                    if (ReferenceEquals(__instance, activePopupBook))
                    {
                        var activeOwner = UnitOwnershipService.GetBookOwner(activePopupBook);
                        if (activeOwner != null)
                        {
                            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(activeOwner, out string ownerName))
                            {
                                CoopSessionState.StatusMessage = $"Read-only: Cannot modify {ownerName}'s passives.";
                            }
                            else
                            {
                                SharedInventoryService.ClientSendPassiveSync(activeOwner, activePopupBook);
                            }
                        }
                    }
                    return false;
                }

                var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
                if (ownerUnit != null)
                {
                    if (!UnitOwnershipService.CanLocalPlayerModifyUnit(ownerUnit, out string ownerName))
                    {
                        CoopSessionState.StatusMessage = $"Read-only: Cannot modify {ownerName}'s passives.";
                        return false;
                    }
                    SharedInventoryService.ClientSendPassiveSync(ownerUnit, __instance);
                    return false;
                }
                return false;
            }

            // Host: enforce ownership on the target book
            var hostOwner = UnitOwnershipService.GetBookOwner(__instance);
            if (hostOwner != null && !UnitOwnershipService.CanLocalPlayerModifyUnit(hostOwner, out string hostOwnerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: Cannot modify {hostOwnerName}'s passives.";
                return false;
            }

            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(BookModel.ApplyPassiveSuccession))]
        private static void ApplyPassiveSuccession_Postfix(BookModel __instance)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;

            // When UIPassiveSuccessionPopup commits all books in inventory, only save & broadcast
            // once for the actually edited book instead of spamming every librarian across all floors.
            var popup = global::UI.UIPassiveSuccessionPopup.Instance;
            if (popup != null && popup.IsOpened() && popup.CurrentBookModel != null && !ReferenceEquals(__instance, popup.CurrentBookModel))
            {
                return;
            }

            var ownerUnit = UnitOwnershipService.GetBookOwner(__instance);
            if (ownerUnit != null && UnitOwnershipService.TryLocateUnit(ownerUnit, out SephirahType sep, out int slotIdx))
            {
                Lobby.CoopLobbyManager.HostSaveSlotProfile(slotIdx, ownerUnit);
                LoadoutDeltaService.HostBroadcastPassiveSync(sep, slotIdx, __instance, "Host updated Passive Attribution.");
            }
        }
    }
}
