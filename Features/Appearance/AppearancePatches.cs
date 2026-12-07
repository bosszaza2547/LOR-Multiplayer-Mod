using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Loadout;
using UnityEngine;

namespace RuinaSimpleCoop.Features.Appearance
{
    /// <summary>
    /// Unlocks Librarian customization for Host's Patron slot (no longer forced to Roland/Sephirah look),
    /// restricts customization to each player's own units, and hooks Save to persist & sync per PlayerId.
    /// </summary>
    [HarmonyPatch]
    public static class AppearancePatches
    {
        private static readonly AccessTools.FieldRef<global::UI.UILibrarianAppearanceInfoPanel, global::UI.UICustomGraphicObject> CustomizeButtonRef =
            AccessTools.FieldRefAccess<global::UI.UILibrarianAppearanceInfoPanel, global::UI.UICustomGraphicObject>("button_Customize");

        private static readonly AccessTools.FieldRef<global::UI.UILibrarianAppearanceInfoPanel, UnitDataModel> PanelUnitDataRef =
            AccessTools.FieldRefAccess<global::UI.UILibrarianAppearanceInfoPanel, UnitDataModel>("unitData");

        private static readonly AccessTools.FieldRef<global::UI.UICustomizePopup, UnitDataModel> PopupSelectedUnitRef =
            AccessTools.FieldRefAccess<global::UI.UICustomizePopup, UnitDataModel>("_selectedUnit");

        private static readonly AccessTools.FieldRef<CharacterAppearance, bool> AppearanceCustomizableRef =
            AccessTools.FieldRefAccess<CharacterAppearance, bool>("_customizable");

        private static readonly AccessTools.FieldRef<GiftInventory, UnitDataModel> GiftOwnerRef =
            AccessTools.FieldRefAccess<GiftInventory, UnitDataModel>("_owner");

        private static readonly AccessTools.FieldRef<global::UI.UIGiftPreviewSlot, global::UI.UILibrarianAppearanceInfoPanel> GiftSlotPanelRef =
            AccessTools.FieldRefAccess<global::UI.UIGiftPreviewSlot, global::UI.UILibrarianAppearanceInfoPanel>("panel");

        private static UnitDataModel _unlockedSephirahUnit;

        private static bool IsUnlockableCustomHeadSkin(CharacterAppearance app)
        {
            if (app == null) return false;
            string n = app.name ?? "";
            string r = app.resourceName ?? "";
            return n.IndexOf("BlackSilence", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   r.IndexOf("BlackSilence", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   n.IndexOf("Binah", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                   r.IndexOf("Binah", System.StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // Phase 7: BlackSilence & Binah prefabs already have separate Head/Face/FrontHair layers
        // and customPivot on every motion, but ship with _customizable = false.
        // Enabling _customizable lets players keep their custom head on both skins (UI & Battle)
        // while preserving all original weapon animations and VFX.
        [HarmonyPatch(typeof(CharacterAppearance), nameof(CharacterAppearance.Initialize))]
        [HarmonyPrefix]
        public static void CharacterAppearance_Initialize_Prefix(CharacterAppearance __instance)
        {
            if (AppearanceCustomizableRef != null && IsUnlockableCustomHeadSkin(__instance))
            {
                AppearanceCustomizableRef(__instance) = true;
            }
        }

        [HarmonyPatch(typeof(CharacterAppearance), nameof(CharacterAppearance.InitCustomData))]
        [HarmonyPrefix]
        public static void CharacterAppearance_InitCustomData_Prefix(CharacterAppearance __instance, UnitCustomizingData customizeData)
        {
            if (AppearanceCustomizableRef != null && customizeData != null && IsUnlockableCustomHeadSkin(__instance))
            {
                AppearanceCustomizableRef(__instance) = true;
            }
        }

        [HarmonyPatch(typeof(global::UI.UICustomizeMainTap), "init")]
        [HarmonyPrefix]
        public static void CustomizeMainTap_Init_Prefix(ref bool isSephirah)
        {
            if (CoopSessionState.Role != CoopRole.Offline)
            {
                // Unlock Hair, Face, Body Size, Name, and Dialogue tabs for Host's Patron slot too
                isSephirah = false;
            }
        }

        [HarmonyPatch(typeof(global::UI.UICustomizeNamePanel), nameof(global::UI.UICustomizeNamePanel.SetNameRootActive))]
        [HarmonyPrefix]
        public static void CustomizeNamePanel_SetNameRootActive_Prefix(ref bool istrue)
        {
            if (CoopSessionState.Role != CoopRole.Offline)
            {
                // Unlock the name input box & name list for Host's Patron slot
                istrue = true;
            }
        }

        // Allow UICharacterRenderer to render Host's customized appearance even on a Sephirah/Patron unit
        [HarmonyPatch(typeof(global::UI.UICharacterRenderer), nameof(global::UI.UICharacterRenderer.SetCharacter))]
        [HarmonyPrefix]
        public static void CharacterRenderer_SetCharacter_Prefix(UnitDataModel unit, out bool __state)
        {
            __state = false;
            if (CoopSessionState.Role != CoopRole.Offline && unit != null && unit.isSephirah &&
                PlayerAppearanceService.HasPlayerCustomLook(unit))
            {
                unit.isSephirah = false;
                __state = true;
            }
        }

        [HarmonyPatch(typeof(global::UI.UICharacterRenderer), nameof(global::UI.UICharacterRenderer.SetCharacter))]
        [HarmonyPostfix]
        public static void CharacterRenderer_SetCharacter_Postfix(UnitDataModel unit, bool __state)
        {
            if (__state && unit != null)
            {
                unit.isSephirah = true;
            }
        }

        [HarmonyPatch(typeof(global::UI.UILibrarianAppearanceInfoPanel), nameof(global::UI.UILibrarianAppearanceInfoPanel.SetUnitData))]
        [HarmonyPostfix]
        public static void SetUnitData_Postfix(global::UI.UILibrarianAppearanceInfoPanel __instance, UnitDataModel data)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null || data == null) return;
            if (CustomizeButtonRef == null) return;

            var btn = CustomizeButtonRef(__instance);
            if (btn == null) return;

            bool canEdit = UnitOwnershipService.CanLocalPlayerModifyUnit(data, out _);
            btn.gameObject.SetActive(canEdit);
        }

        [HarmonyPatch(typeof(global::UI.UILibrarianAppearanceInfoPanel), nameof(global::UI.UILibrarianAppearanceInfoPanel.OnClickCustomizeButton))]
        [HarmonyPrefix]
        public static bool OnClickCustomizeButton_Prefix(global::UI.UILibrarianAppearanceInfoPanel __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return true;
            if (PanelUnitDataRef == null) return true;

            var unit = PanelUnitDataRef(__instance);
            if (unit != null && !UnitOwnershipService.CanLocalPlayerModifyUnit(unit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: Appearance belongs to {ownerName}.";
                return false;
            }

            return true;
        }

        // Keep isSephirah cleared for the entire time UICustomizePopup is open so all sub-tabs
        // (Hairstyle, Face, Body Size, Name, Dialogue) stay editable for Host's Patron slot.

        [HarmonyPatch(typeof(global::UI.UICustomizePopup), nameof(global::UI.UICustomizePopup.Open))]
        [HarmonyPrefix]
        public static void PopupOpen_Prefix(global::UI.UICustomizePopup __instance)
        {
            UnlockSephirahForPopup(__instance);
        }

        [HarmonyPatch(typeof(global::UI.UICustomizePopup), nameof(global::UI.UICustomizePopup.InitReservedData))]
        [HarmonyPrefix]
        public static void InitReservedData_Prefix(global::UI.UICustomizePopup __instance)
        {
            UnlockSephirahForPopup(__instance);
        }

        [HarmonyPatch(typeof(global::UI.UICustomizePopup), nameof(global::UI.UICustomizePopup.OnClickSave))]
        [HarmonyPrefix]
        public static void OnClickSave_Prefix(global::UI.UICustomizePopup __instance)
        {
            UnlockSephirahForPopup(__instance);
        }

        [HarmonyPatch(typeof(global::UI.UICustomizePopup), nameof(global::UI.UICustomizePopup.OnClickSave))]
        [HarmonyPostfix]
        public static void OnClickSave_Postfix(global::UI.UICustomizePopup __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null || PopupSelectedUnitRef == null)
            {
                RestoreUnlockedSephirah();
                return;
            }

            var unit = PopupSelectedUnitRef(__instance);
            RestoreUnlockedSephirah();

            if (unit != null)
            {
                if (unit.customizeData != null)
                {
                    PlayerAppearanceService.SetUseCustomData(unit.customizeData, true);
                }
                PlayerAppearanceService.OnLocalCustomizeSaved(unit);
            }
        }

        [HarmonyPatch(typeof(global::UI.UICustomizePopup), nameof(global::UI.UICustomizePopup.CloseAllPanels))]
        [HarmonyPostfix]
        public static void CloseAllPanels_Postfix()
        {
            RestoreUnlockedSephirah();
        }

        private static void UnlockSephirahForPopup(global::UI.UICustomizePopup popup)
        {
            if (CoopSessionState.Role == CoopRole.Offline || popup == null || PopupSelectedUnitRef == null) return;
            var unit = PopupSelectedUnitRef(popup);
            if (unit == null)
            {
                unit = global::UI.UIController.Instance != null ? global::UI.UIController.Instance.CurrentUnit : null;
            }
            if (unit == null || !unit.isSephirah) return;
            if (!UnitOwnershipService.CanLocalPlayerModifyUnit(unit, out _)) return;

            _unlockedSephirahUnit = unit;
            PlayerAppearanceService.BackupPatronSpecialId(unit);
            unit.isSephirah = false;
            if (unit.customizeData != null)
            {
                // Clear Sephirah special head override so preview & saved look use custom hair/face/skin
                PlayerAppearanceService.SetUseCustomData(unit.customizeData, true);
            }
        }

        private static void RestoreUnlockedSephirah()
        {
            if (_unlockedSephirahUnit != null)
            {
                _unlockedSephirahUnit.isSephirah = true;
                _unlockedSephirahUnit = null;
            }
        }

        // ------------------------------------------------------------------
        // Battle Symbol (Gift) Ownership & Sync Patches
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(GiftInventory), nameof(GiftInventory.AddGift), new System.Type[] { typeof(int) })]
        [HarmonyPostfix]
        public static void GiftInventory_AddGift_Postfix(GiftInventory __instance, int id, GiftModel __result)
        {
            if (__result != null && !CoopSessionState.IsApplyingNetworkSync)
            {
                Save.HostLobbyBackupService.NotifyLegitimateGiftEarned(__instance, id);
            }
        }

        [HarmonyPatch(typeof(GiftInventory), nameof(GiftInventory.Equip))]
        [HarmonyPrefix]
        public static bool GiftInventory_Equip_Prefix(GiftInventory __instance, ref bool __result)
        {
            if (CoopSessionState.Role == CoopRole.Offline || CoopSessionState.IsApplyingNetworkSync || __instance == null) return true;
            var unit = GiftOwnerRef != null ? GiftOwnerRef(__instance) : null;
            if (unit != null && !UnitOwnershipService.CanLocalPlayerModifyUnit(unit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: Battle Symbols belong to {ownerName}.";
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(GiftInventory), nameof(GiftInventory.Equip))]
        [HarmonyPostfix]
        public static void GiftInventory_Equip_Postfix(GiftInventory __instance, bool __result)
        {
            if (!__result || CoopSessionState.Role == CoopRole.Offline || CoopSessionState.IsApplyingNetworkSync || __instance == null) return;
            var unit = GiftOwnerRef != null ? GiftOwnerRef(__instance) : null;
            if (unit != null) PlayerLoadoutProfileService.OnLocalBattleSymbolChanged(unit);
        }

        [HarmonyPatch(typeof(GiftInventory), nameof(GiftInventory.UnEquip))]
        [HarmonyPrefix]
        public static bool GiftInventory_UnEquip_Prefix(GiftInventory __instance, ref bool __result)
        {
            if (CoopSessionState.Role == CoopRole.Offline || CoopSessionState.IsApplyingNetworkSync || __instance == null) return true;
            var unit = GiftOwnerRef != null ? GiftOwnerRef(__instance) : null;
            if (unit != null && !UnitOwnershipService.CanLocalPlayerModifyUnit(unit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: Battle Symbols belong to {ownerName}.";
                __result = false;
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(GiftInventory), nameof(GiftInventory.UnEquip))]
        [HarmonyPostfix]
        public static void GiftInventory_UnEquip_Postfix(GiftInventory __instance, bool __result)
        {
            if (!__result || CoopSessionState.Role == CoopRole.Offline || CoopSessionState.IsApplyingNetworkSync || __instance == null) return;
            var unit = GiftOwnerRef != null ? GiftOwnerRef(__instance) : null;
            if (unit != null) PlayerLoadoutProfileService.OnLocalBattleSymbolChanged(unit);
        }

        private static UnitDataModel ResolveGiftPreviewSlotUnit(global::UI.UIGiftPreviewSlot slot)
        {
            if (slot != null && GiftSlotPanelRef != null && PanelUnitDataRef != null)
            {
                var panel = GiftSlotPanelRef(slot);
                if (panel != null)
                {
                    var panelUnit = PanelUnitDataRef(panel);
                    if (panelUnit != null) return panelUnit;
                }
            }
            return global::UI.UIController.Instance != null ? global::UI.UIController.Instance.CurrentUnit : null;
        }

        [HarmonyPatch(typeof(global::UI.UIGiftPreviewSlot), nameof(global::UI.UIGiftPreviewSlot.OnClickToggle))]
        [HarmonyPrefix]
        public static bool GiftPreviewSlot_OnClickToggle_Prefix(global::UI.UIGiftPreviewSlot __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || CoopSessionState.IsApplyingNetworkSync) return true;
            var unit = ResolveGiftPreviewSlotUnit(__instance);
            if (unit != null && !UnitOwnershipService.CanLocalPlayerModifyUnit(unit, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Read-only: Battle Symbols belong to {ownerName}.";
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(global::UI.UIGiftPreviewSlot), nameof(global::UI.UIGiftPreviewSlot.OnClickToggle))]
        [HarmonyPostfix]
        public static void GiftPreviewSlot_OnClickToggle_Postfix(global::UI.UIGiftPreviewSlot __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || CoopSessionState.IsApplyingNetworkSync) return;
            var unit = ResolveGiftPreviewSlotUnit(__instance);
            if (unit != null) PlayerLoadoutProfileService.OnLocalBattleSymbolChanged(unit);
        }
    }
}
