using System;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Loadout;

namespace RuinaSimpleCoop.Features.Roster
{
    [HarmonyPatch]
    internal static class ExclusivePagePatches
    {
        [ThreadStatic]
        private static int _allowGeburaDepth;

        [ThreadStatic]
        private static int _unitLoadDepth;

        private static bool IsEnabled =>
            CoopSessionState.IsApplyingNetworkSync ||
            (CoopSessionState.Config != null && CoopSessionState.Config.UnlockExclusivePages);

        // ------------------------------------------------------------------
        // Allow Red Mist (Gebura) & Exclusive Pages on any floor / librarian
        // ------------------------------------------------------------------

        [HarmonyPrefix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.EquipBook), new Type[] { typeof(BookModel), typeof(bool), typeof(bool) })]
        private static void EquipBook_Prefix(BookModel newBook)
        {
            if (!IsEnabled) return;
            _allowGeburaDepth++;
            UnlockBookXml(newBook);
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.EquipBook), new Type[] { typeof(BookModel), typeof(bool), typeof(bool) })]
        private static void EquipBook_Finalizer()
        {
            if (_allowGeburaDepth > 0) _allowGeburaDepth--;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.EquipBookForUI))]
        private static void EquipBookForUI_Prefix(BookModel newBook)
        {
            if (!IsEnabled) return;
            _allowGeburaDepth++;
            UnlockBookXml(newBook);
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.EquipBookForUI))]
        private static void EquipBookForUI_Finalizer()
        {
            if (_allowGeburaDepth > 0) _allowGeburaDepth--;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(global::UI.UIInvenEquipPageSlot), "SetOperatingPanel")]
        private static void SetOperatingPanel_Prefix(global::UI.UIInvenEquipPageSlot __instance)
        {
            if (!IsEnabled) return;
            _allowGeburaDepth++;
            UnlockBookXml(__instance?.BookDataModel);
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(global::UI.UIInvenEquipPageSlot), "SetOperatingPanel")]
        private static void SetOperatingPanel_Finalizer()
        {
            if (_allowGeburaDepth > 0) _allowGeburaDepth--;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(global::UI.UIInvenEquipPageSlot), nameof(global::UI.UIInvenEquipPageSlot.OnClickEquipButton))]
        private static void OnClickEquipButton_Prefix(global::UI.UIInvenEquipPageSlot __instance)
        {
            if (!IsEnabled) return;
            _allowGeburaDepth++;
            UnlockBookXml(__instance?.BookDataModel);
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(global::UI.UIInvenEquipPageSlot), nameof(global::UI.UIInvenEquipPageSlot.OnClickEquipButton))]
        private static void OnClickEquipButton_Finalizer()
        {
            if (_allowGeburaDepth > 0) _allowGeburaDepth--;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.IsGebura))]
        private static void IsGebura_Postfix(ref bool __result)
        {
            if (IsEnabled && _allowGeburaDepth > 0)
            {
                __result = true;
            }
        }

        // ------------------------------------------------------------------
        // Unlock Roland (Black Silence) & Binah (Arbiter) Key Pages & Decks
        // ------------------------------------------------------------------

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.IsChangeItemLock))]
        private static void IsChangeItemLock_Postfix(ref bool __result)
        {
            if (IsEnabled) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.IsBinahChangeItemLock))]
        private static void IsBinahChangeItemLock_Postfix(ref bool __result)
        {
            if (IsEnabled) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.IsBlackSilenceChangeItemLock))]
        private static void IsBlackSilenceChangeItemLock_Postfix(ref bool __result)
        {
            if (IsEnabled) __result = false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.ResetForBlackSilence))]
        private static bool ResetForBlackSilence_Prefix()
        {
            // Prevent vanilla from overwriting Roland's equipped Key Page / Appearance Projection
            // back to Black Silence during LoadFromSaveData or floor refreshes.
            return !IsEnabled;
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.LoadFromSaveData), new Type[] { typeof(GameSave.SaveData) })]
        private static void UnitLoadFromSaveData_Prefix()
        {
            if (!IsEnabled) return;
            _unitLoadDepth++;
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.LoadFromSaveData), new Type[] { typeof(GameSave.SaveData) })]
        private static void UnitLoadFromSaveData_Finalizer()
        {
            if (_unitLoadDepth > 0) _unitLoadDepth--;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(LibraryModel), nameof(LibraryModel.IsBlackSilenceLockedInLibrary))]
        private static void IsBlackSilenceLockedInLibrary_Postfix(ref bool __result)
        {
            // During UnitDataModel.LoadFromSaveData, returning true avoids the branch that calls
            // ResetForBlackSilence() AND jumps over loading customcorebookInstanceId (Appearance Projection).
            if (IsEnabled && _unitLoadDepth > 0)
            {
                __result = true;
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(UnitDataModel), nameof(UnitDataModel.EquipCustomCoreBook), new Type[] { typeof(BookModel) })]
        private static void EquipCustomCoreBook_Prefix(BookModel custombook)
        {
            if (!IsEnabled) return;
            UnlockBookXml(custombook);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(BookModel), nameof(BookModel.IsFixedDeck))]
        private static void IsFixedDeck_Postfix(ref bool __result)
        {
            if (IsEnabled) __result = false;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(BookModel), nameof(BookModel.IsDeckLocked))]
        private static void IsDeckLocked_Postfix(ref bool __result)
        {
            if (IsEnabled) __result = false;
        }

        // ------------------------------------------------------------------
        // Unlock Customize Button for Roland & Binah (respecting Co-op ownership)
        // ------------------------------------------------------------------

        [HarmonyPostfix]
        [HarmonyPatch(typeof(global::UI.UILibrarianAppearanceInfoPanel), nameof(global::UI.UILibrarianAppearanceInfoPanel.SetUnitData))]
        private static void AppearancePanel_SetUnitData_Postfix(global::UI.UILibrarianAppearanceInfoPanel __instance, UnitDataModel data)
        {
            if (!IsEnabled || __instance == null || data == null) return;
            if (__instance.button_Customize == null) return;

            bool canModify = CoopSessionState.Role == CoopRole.Offline ||
                             UnitOwnershipService.CanLocalPlayerModifyUnit(data, out _);
            if (canModify)
            {
                __instance.button_Customize.gameObject.SetActive(true);
                __instance.button_Customize.interactable = true;
            }
        }

        private static void UnlockBookXml(BookModel book)
        {
            if (book != null && book.ClassInfo != null)
            {
                book.ClassInfo.canNotEquip = false;
            }
        }
    }
}
