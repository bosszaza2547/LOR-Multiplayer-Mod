using System;
using HarmonyLib;
using RuinaSimpleCoop.Core;

namespace RuinaSimpleCoop.Features.EmotionEgo
{
    /// <summary>
    /// Disables vanilla team-floor Abnormality/E.G.O selection in Co-op mode,
    /// raises player team emotionLevelMax to match the highest active FloorAffinity,
    /// and redirects RoundEndPhase_ChoiceEmotionCard to PerPlayerEmotionService.
    /// </summary>
    [HarmonyPatch]
    public static class EmotionEgoPatches
    {
        [HarmonyPatch(typeof(EmotionBattleTeamModel), nameof(EmotionBattleTeamModel.Init))]
        [HarmonyPostfix]
        public static void EmotionBattleTeamModel_Init_Postfix(EmotionBattleTeamModel __instance, Faction faction, SephirahType sep)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return;
            if (faction != Faction.Player) return;

            int affinityCap = PerPlayerEmotionService.GetMaxAffinityEmotionLevelCap(sep);
            if (affinityCap > __instance.emotionLevelMax)
            {
                __instance.emotionLevelMax = affinityCap;
            }
        }

        [HarmonyPatch(typeof(EmotionBattleTeamModel), nameof(EmotionBattleTeamModel.CanUsingEgo))]
        [HarmonyPostfix]
        public static void EmotionBattleTeamModel_CanUsingEgo_Postfix(EmotionBattleTeamModel __instance, ref bool __result)
        {
            if (__result || CoopSessionState.Role == CoopRole.Offline || __instance == null) return;
            if (__instance.faction != Faction.Player || __instance.emotionLevel < 3) return;

            var alive = BattleObjectManager.instance?.GetAliveList(Faction.Player);
            if (alive == null) return;
            for (int i = 0; i < alive.Count; i++)
            {
                if (alive[i]?.personalEgoDetail != null && alive[i].personalEgoDetail.ExistsCard())
                {
                    __result = true;
                    return;
                }
            }
        }

        // ------------------------------------------------------------------
        // Personal-owned Floor E.G.O routing (SpecialCardListModel -> BattlePersonalEgoCardDetail)
        // Vanilla BattleDiceCardUI.GetClickableState & BattlePlayingCardSlotDetail.AddCard
        // route IsFloorEgo() cards to SpecialCardListModel. Since Co-op grants each player's
        // picked Floor E.G.O to their own unit's personalEgoDetail, redirect those calls here.
        // ------------------------------------------------------------------

        [HarmonyPatch(typeof(SpecialCardListModel), nameof(SpecialCardListModel.ExistEgoCardHand))]
        [HarmonyPostfix]
        public static void SpecialCardListModel_ExistEgoCardHand_Postfix(BattleDiceCardModel card, ref bool __result)
        {
            if (__result || CoopSessionState.Role == CoopRole.Offline || card == null) return;
            var hand = card.owner?.personalEgoDetail?.GetHand();
            if (hand != null && hand.Contains(card))
            {
                __result = true;
            }
        }

        [HarmonyPatch(typeof(SpecialCardListModel), nameof(SpecialCardListModel.UseCard))]
        [HarmonyPrefix]
        public static bool SpecialCardListModel_UseCard_Prefix(BattleDiceCardModel card)
        {
            if (CoopSessionState.Role == CoopRole.Offline || card == null) return true;
            var detail = card.owner?.personalEgoDetail;
            if (detail != null && detail.GetHand().Contains(card))
            {
                detail.UseCard(card);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(SpecialCardListModel), nameof(SpecialCardListModel.SpendCard))]
        [HarmonyPrefix]
        public static bool SpecialCardListModel_SpendCard_Prefix(BattleDiceCardModel card, ref bool __result)
        {
            if (CoopSessionState.Role == CoopRole.Offline || card == null) return true;
            var detail = card.owner?.personalEgoDetail;
            var cardId = card.GetID();
            if (detail != null && cardId != null && detail.ExistsCard(cardId.id))
            {
                __result = detail.SpendCard(card);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(SpecialCardListModel), nameof(SpecialCardListModel.ReturnCardToHand))]
        [HarmonyPrefix]
        public static bool SpecialCardListModel_ReturnCardToHand_Prefix(BattleUnitModel unit, BattleDiceCardModel appliedCard)
        {
            if (CoopSessionState.Role == CoopRole.Offline || appliedCard == null) return true;
            var owner = unit ?? appliedCard.owner;
            var detail = owner?.personalEgoDetail;
            var cardId = appliedCard.GetID();
            if (detail != null && cardId != null && detail.ExistsCard(cardId.id))
            {
                detail.ReturnCardToHand(appliedCard);
                return false;
            }
            return true;
        }

        [HarmonyPatch(typeof(StageController), "RoundEndPhase_ChoiceEmotionCard")]
        [HarmonyPrefix]
        public static bool RoundEndPhase_ChoiceEmotionCard_Prefix(StageController __instance, ref bool __result)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            // Preserve vanilla wait for units returning to formation
            var alive = BattleObjectManager.instance?.GetAliveList();
            if (alive != null)
            {
                for (int i = 0; i < alive.Count; i++)
                {
                    if (alive[i] != null && alive[i].view != null && !alive[i].view.FormationReturned)
                    {
                        __result = false;
                        return false;
                    }
                }
            }

            // Preserve vanilla enemy emotion card selection
            var wave = __instance.GetCurrentWaveModel();
            if (wave != null && wave.HasSkillPoint())
            {
                wave.PickRandomEmotionCard();
            }

            __result = PerPlayerEmotionService.HandleRoundEndChoicePhase(__instance);
            return false;
        }

        [HarmonyPatch(typeof(StageLibraryFloorModel), nameof(StageLibraryFloorModel.StartPickEmotionCard))]
        [HarmonyPrefix]
        public static bool StartPickEmotionCard_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            // Never open vanilla team-floor LevelUpUI during Co-op
            return false;
        }

        [HarmonyPatch(typeof(StageLibraryFloorModel), nameof(StageLibraryFloorModel.OnPickEgoCard))]
        [HarmonyPrefix]
        public static bool OnPickEgoCard_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;

            // Keep vanilla shared floor E.G.O pool empty; E.G.O cards are granted via BattlePersonalEgoCardDetail
            return false;
        }

        [HarmonyPatch(typeof(LevelUpUI), nameof(LevelUpUI.OnSelectPassive))]
        [HarmonyPrefix]
        public static bool LevelUpUI_OnSelectPassive_Prefix(LevelUpUI __instance, EmotionPassiveCardUI picked)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;
            if (!NativeLevelUpUiBridge.IsDrivingNativeUi) return true;

            return !NativeLevelUpUiBridge.HandleNativePassiveSelected(__instance, picked);
        }

        [HarmonyPatch(typeof(LevelUpUI), nameof(LevelUpUI.OnSelectEgoCard))]
        [HarmonyPrefix]
        public static bool LevelUpUI_OnSelectEgoCard_Prefix(LevelUpUI __instance, BattleDiceCardUI picked)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;
            if (!NativeLevelUpUiBridge.IsDrivingNativeUi) return true;

            return !NativeLevelUpUiBridge.HandleNativeEgoCardSelected(__instance, picked);
        }

        [HarmonyPatch(typeof(LevelUpUI), nameof(LevelUpUI.OnSelectEgo))]
        [HarmonyPrefix]
        public static bool LevelUpUI_OnSelectEgo_Prefix(LevelUpUI __instance, EmotionEgoCardUI picked)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;
            if (!NativeLevelUpUiBridge.IsDrivingNativeUi) return true;

            return !NativeLevelUpUiBridge.HandleNativeEgoSelected(__instance, picked);
        }
    }
}
