using System;
using System.Collections.Generic;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Roster;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Loadout
{
    /// <summary>
    /// Resolves unit ownership (Slot -> OwnerPlayerId), enforces First-Come-First-Served (FCFS)
    /// item locks across players, and tags librarian names with their owner in Co-op mode.
    /// </summary>
    public static class UnitOwnershipService
    {
        private static readonly AccessTools.FieldRef<BookModel, UnitDataModel> BookOwnerRef =
            AccessTools.FieldRefAccess<BookModel, UnitDataModel>("owner");
        private static readonly AccessTools.FieldRef<BookModel, UnitDataModel> BookBasicOwnerRef =
            AccessTools.FieldRefAccess<BookModel, UnitDataModel>("basicBookOwner");
        private static readonly AccessTools.FieldRef<BookModel, int> BookInstanceIdRef =
            AccessTools.FieldRefAccess<BookModel, int>("instanceId");
        private static readonly AccessTools.FieldRef<UnitDataModel, string> UnitRawNameRef =
            AccessTools.FieldRefAccess<UnitDataModel, string>("_name");

        public static UnitDataModel GetBookOwner(BookModel book)
        {
            if (book == null) return null;
            return BookOwnerRef(book) ?? (BookBasicOwnerRef != null ? BookBasicOwnerRef(book) : null);
        }

        public static int GetBookInstanceId(BookModel book)
        {
            return book != null ? BookInstanceIdRef(book) : -1;
        }

        public static bool TryLocateUnit(UnitDataModel unit, out SephirahType sephirah, out int slotIndex)
        {
            sephirah = SephirahType.None;
            slotIndex = -1;
            if (unit == null) return false;

            var library = LibraryModel.Instance;
            if (library == null) return false;

            // Fast path: check unit's OwnerSephirah first
            if (unit.OwnerSephirah != SephirahType.None)
            {
                var floor = library.GetFloor(unit.OwnerSephirah);
                if (TryFindIndexInFloor(floor, unit, out slotIndex))
                {
                    sephirah = floor.Sephirah;
                    return true;
                }
            }

            // Fallback: scan all opened floors
            var floors = library.GetOpenedFloorList();
            if (floors != null)
            {
                for (int f = 0; f < floors.Count; f++)
                {
                    if (TryFindIndexInFloor(floors[f], unit, out slotIndex))
                    {
                        sephirah = floors[f].Sephirah;
                        return true;
                    }
                }
            }

            return false;
        }

        public static UnitDataModel GetUnitBySlot(SephirahType sephirah, int slotIndex)
        {
            if (slotIndex < 0) return null;
            var library = LibraryModel.Instance;
            if (library == null) return null;

            var floor = library.GetFloor(sephirah);
            if (floor == null) return null;

            var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
            if (rawUnits == null || slotIndex >= rawUnits.Count) return null;

            return rawUnits[slotIndex];
        }

        public static CoopUnitSlot GetSlotForUnit(UnitDataModel unit)
        {
            if (!TryLocateUnit(unit, out _, out int slotIndex)) return null;
            return GetSlotByIndex(slotIndex);
        }

        public static CoopUnitSlot GetSlotByIndex(int slotIndex)
        {
            if (slotIndex < 0 || slotIndex >= CoopSessionState.Slots.Count) return null;
            return CoopSessionState.Slots[slotIndex];
        }

        public static bool CanPlayerModifySlot(string playerId, int slotIndex, out string ownerName)
        {
            ownerName = "";
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            var slot = GetSlotByIndex(slotIndex);
            if (slot == null)
            {
                // Slots outside active lobby roster are Host-only
                ownerName = CoopSessionState.ConnectedHostName;
                return CoopSessionState.Role == CoopRole.Host && playerId == CoopSessionState.LocalPlayerId;
            }

            ownerName = slot.OwnerPlayerName ?? slot.OwnerPlayerId;
            return string.Equals(slot.OwnerPlayerId, playerId, StringComparison.Ordinal);
        }

        public static bool CanPlayerModifyUnit(string playerId, UnitDataModel unit, out string ownerName)
        {
            ownerName = "";
            if (CoopSessionState.Role == CoopRole.Offline) return true;
            if (unit == null) return false;

            if (!TryLocateUnit(unit, out _, out int slotIndex))
            {
                // Enemy or temporary non-floor unit: allow normal game behavior
                return true;
            }

            return CanPlayerModifySlot(playerId, slotIndex, out ownerName);
        }

        public static bool CanLocalPlayerModifyUnit(UnitDataModel unit, out string ownerName)
        {
            return CanPlayerModifyUnit(CoopSessionState.LocalPlayerId, unit, out ownerName);
        }

        /// <summary>
        /// First-Come-First-Served (FCFS) check for Key Pages and Passive Source Books.
        /// A player may reuse/move a book between their own units (Main + Assistant),
        /// but CANNOT take a book currently equipped or attributed by another player.
        /// </summary>
        public static bool CanPlayerUseBookFCFS(string playerId, BookModel book, out string heldByName)
        {
            heldByName = "";
            if (CoopSessionState.Role == CoopRole.Offline) return true;
            if (book == null || book.IsBasicBook()) return true;

            // 1. Check direct Key Page equip owner
            UnitDataModel currentOwnerUnit = GetBookOwner(book);
            if (currentOwnerUnit != null)
            {
                var ownerSlot = GetSlotForUnit(currentOwnerUnit);
                if (ownerSlot != null && !string.Equals(ownerSlot.OwnerPlayerId, playerId, StringComparison.Ordinal))
                {
                    heldByName = ownerSlot.OwnerPlayerName ?? ownerSlot.OwnerPlayerId;
                    return false;
                }
            }

            // 2. Check if book is currently attributed as a Passive source to another player's equipped Key Page
            BookModel receiverBook = book.GetGiveBookModel();
            if (receiverBook != null)
            {
                UnitDataModel receiverUnit = GetBookOwner(receiverBook);
                if (receiverUnit != null)
                {
                    var receiverSlot = GetSlotForUnit(receiverUnit);
                    if (receiverSlot != null && !string.Equals(receiverSlot.OwnerPlayerId, playerId, StringComparison.Ordinal))
                    {
                        heldByName = receiverSlot.OwnerPlayerName ?? receiverSlot.OwnerPlayerId;
                        return false;
                    }
                }
            }

            return true;
        }

        /// <summary>
        /// Tags each librarian's temporary display name with [You] or [OwnerName]
        /// so players can immediately see which librarian belongs to whom in the game's UI.
        /// </summary>
        public static void ApplyOwnerNameTags()
        {
            try
            {
                var library = LibraryModel.Instance;
                if (library == null) return;

                var floors = library.GetOpenedFloorList();
                if (floors == null) return;

                bool isOnline = CoopSessionState.Role != CoopRole.Offline;
                string localId = CoopSessionState.LocalPlayerId;

                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null) continue;

                    for (int i = 0; i < rawUnits.Count; i++)
                    {
                        var unit = rawUnits[i];
                        if (unit == null) continue;

                        if (!isOnline || i >= CoopSessionState.Slots.Count)
                        {
                            unit.ResetTempName();
                            continue;
                        }

                        var slot = CoopSessionState.Slots[i];
                        string tag = string.Equals(slot.OwnerPlayerId, localId, StringComparison.Ordinal)
                            ? "[You]"
                            : $"[{slot.OwnerPlayerName}]";

                        // Reset first to get clean base name without stacking prefixes.
                        // Prefer _name so Patron units (isSephirah == true) also show their custom name instead of "Roland".
                        unit.ResetTempName();
                        string customRawName = UnitRawNameRef != null ? UnitRawNameRef(unit) : null;
                        string baseName = !string.IsNullOrWhiteSpace(customRawName) ? customRawName : unit.name;
                        if (string.IsNullOrEmpty(baseName)) baseName = $"Librarian #{i + 1}";

                        unit.SetTempName($"{tag} {baseName}");
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyOwnerNameTags warning: {ex.Message}");
            }
        }

        public static void ClearAllOwnerNameTags()
        {
            try
            {
                var library = LibraryModel.Instance;
                if (library == null) return;

                var floors = library.GetOpenedFloorList();
                if (floors == null) return;

                for (int f = 0; f < floors.Count; f++)
                {
                    var rawUnits = FloorRosterService.GetRawUnitDataList(floors[f]);
                    if (rawUnits == null) continue;

                    for (int i = 0; i < rawUnits.Count; i++)
                    {
                        rawUnits[i]?.ResetTempName();
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClearAllOwnerNameTags warning: {ex.Message}");
            }
        }

        private static bool TryFindIndexInFloor(LibraryFloorModel floor, UnitDataModel unit, out int slotIndex)
        {
            slotIndex = -1;
            if (floor == null || unit == null) return false;

            var rawUnits = FloorRosterService.GetRawUnitDataList(floor);
            if (rawUnits == null) return false;

            for (int i = 0; i < rawUnits.Count; i++)
            {
                if (ReferenceEquals(rawUnits[i], unit))
                {
                    slotIndex = i;
                    return true;
                }
            }

            return false;
        }
    }
}
