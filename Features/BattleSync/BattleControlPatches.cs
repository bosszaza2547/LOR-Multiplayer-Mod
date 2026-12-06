using HarmonyLib;
using LOR_BattleUnit_UI;
using RuinaSimpleCoop.Core;
using UnityEngine.EventSystems;

namespace RuinaSimpleCoop.Features.BattleSync
{
    /// <summary>
    /// Enforces per-unit ownership during combat (players can inspect friends' hands
    /// but cannot equip, unequip, or switch targets on units they don't own) and
    /// broadcasts local card/target actions to the Co-op session.
    /// </summary>
    [HarmonyPatch]
    public static class BattleControlPatches
    {
        private static readonly AccessTools.FieldRef<BattlePlayingCardSlotDetail, BattleUnitModel> SlotSelfRef =
            AccessTools.FieldRefAccess<BattlePlayingCardSlotDetail, BattleUnitModel>("_self");

        // ------------------------------------------------------------------
        // Inspect-Only Guard for Friends' Hands (Allow hover/view, block click/drag)
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(BattleDiceCardUI), nameof(BattleDiceCardUI.OnClick))]
        [HarmonyPrefix]
        public static bool BattleDiceCardUI_OnClick_Prefix()
        {
            return CanControlCurrentlySelectedHandUnit();
        }

        [HarmonyPatch(typeof(BattleDiceCardUI), nameof(BattleDiceCardUI.OnPointerDown))]
        [HarmonyPrefix]
        public static bool BattleDiceCardUI_OnPointerDown_Prefix(PointerEventData eventData)
        {
            return CanControlCurrentlySelectedHandUnit();
        }

        [HarmonyPatch(typeof(BattleDiceCardUI), nameof(BattleDiceCardUI.OnDrag))]
        [HarmonyPrefix]
        public static bool BattleDiceCardUI_OnDrag_Prefix(PointerEventData eventData)
        {
            return CanControlCurrentlySelectedHandUnit();
        }

        [HarmonyPatch(typeof(BattleUnitCardsInHandUI), nameof(BattleUnitCardsInHandUI.ApplySelectedCard))]
        [HarmonyPrefix]
        public static bool ApplySelectedCard_Prefix(BattleUnitCardsInHandUI __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || BattleCardSyncService.IsApplyingRemoteCardAction)
            {
                return true;
            }

            var selected = __instance != null ? __instance.SelectedModel : null;
            if (selected == null) return true;

            if (!BattleCardSyncService.CanLocalPlayerControlBattleUnit(selected, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Locked: Controlled by {ownerName}.";
                return false;
            }

            return true;
        }

        // ------------------------------------------------------------------
        // Equip Card Sync
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(BattlePlayingCardSlotDetail), nameof(BattlePlayingCardSlotDetail.AddCard))]
        [HarmonyPostfix]
        public static void AddCard_Postfix(
            BattlePlayingCardSlotDetail __instance,
            BattleDiceCardModel card,
            BattleUnitModel target,
            int targetSlot,
            bool isEnemyAuto)
        {
            if (CoopSessionState.Role == CoopRole.Offline || isEnemyAuto || BattleCardSyncService.IsApplyingRemoteCardAction)
            {
                return;
            }

            if (__instance == null || SlotSelfRef == null) return;
            BattleUnitModel actor = SlotSelfRef(__instance);
            if (actor == null || actor.faction != Faction.Player) return;

            BattleCardSyncService.ReportLocalCardEquip(actor, actor.cardOrder, card, target, targetSlot);
        }

        // ------------------------------------------------------------------
        // Unequip Card (EmptySpeedDiceSlot) Ownership & Sync
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(SpeedDiceUI), "EmptySpeedDiceSlot")]
        [HarmonyPrefix]
        public static bool EmptySpeedDiceSlot_Prefix(SpeedDiceUI __instance, out bool __state)
        {
            __state = false;
            if (CoopSessionState.Role == CoopRole.Offline || BattleCardSyncService.IsApplyingRemoteCardAction)
            {
                return true;
            }

            var actor = __instance != null && __instance.view != null ? __instance.view.model : null;
            if (actor == null || actor.faction != Faction.Player) return true;

            if (!BattleCardSyncService.CanLocalPlayerControlBattleUnit(actor, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Locked: Controlled by {ownerName}.";
                return false;
            }

            __state = __instance.CardInDice != null;
            return true;
        }

        [HarmonyPatch(typeof(SpeedDiceUI), "EmptySpeedDiceSlot")]
        [HarmonyPostfix]
        public static void EmptySpeedDiceSlot_Postfix(SpeedDiceUI __instance, bool __state)
        {
            if (!__state || CoopSessionState.Role == CoopRole.Offline || BattleCardSyncService.IsApplyingRemoteCardAction)
            {
                return;
            }

            var actor = __instance != null && __instance.view != null ? __instance.view.model : null;
            if (actor == null || actor.faction != Faction.Player) return;

            BattleCardSyncService.ReportLocalCardUnequip(actor, __instance.OrderOfDice);
        }

        // ------------------------------------------------------------------
        // Switch Target (OnClickSwitchTarget) Ownership & Sync
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(SpeedDiceUI), nameof(SpeedDiceUI.OnClickSwitchTarget))]
        [HarmonyPrefix]
        public static bool OnClickSwitchTarget_Prefix(SpeedDiceUI __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || BattleCardSyncService.IsApplyingRemoteCardAction)
            {
                return true;
            }

            var actor = __instance != null && __instance.view != null ? __instance.view.model : null;
            if (actor == null || actor.faction != Faction.Player) return true;

            if (!BattleCardSyncService.CanLocalPlayerControlBattleUnit(actor, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Locked: Controlled by {ownerName}.";
                return false;
            }

            return true;
        }

        [HarmonyPatch(typeof(SpeedDiceUI), nameof(SpeedDiceUI.OnClickSwitchTarget))]
        [HarmonyPostfix]
        public static void OnClickSwitchTarget_Postfix(SpeedDiceUI __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || BattleCardSyncService.IsApplyingRemoteCardAction)
            {
                return;
            }

            var actor = __instance != null && __instance.view != null ? __instance.view.model : null;
            if (actor == null || actor.faction != Faction.Player) return;

            var cardInDice = __instance.CardInDice;
            if (cardInDice != null && cardInDice.target != null)
            {
                BattleCardSyncService.ReportLocalSwitchTarget(
                    actor,
                    __instance.OrderOfDice,
                    cardInDice.target,
                    cardInDice.targetSlotOrder);
            }
        }

        private static bool CanControlCurrentlySelectedHandUnit()
        {
            if (CoopSessionState.Role == CoopRole.Offline || BattleCardSyncService.IsApplyingRemoteCardAction)
            {
                return true;
            }

            var bmUi = BattleManagerUI.Instance;
            if (bmUi == null || bmUi.ui_unitCardsInHand == null) return true;

            var selected = bmUi.ui_unitCardsInHand.SelectedModel;
            if (selected == null || selected.faction != Faction.Player) return true;

            if (!BattleCardSyncService.CanLocalPlayerControlBattleUnit(selected, out string ownerName))
            {
                CoopSessionState.StatusMessage = $"Inspect only: {ownerName}'s unit.";
                return false;
            }

            return true;
        }
    }
}
