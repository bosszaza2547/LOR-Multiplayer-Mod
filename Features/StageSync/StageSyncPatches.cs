using System;
using System.Collections.Generic;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using StoryScene;

namespace RuinaSimpleCoop.Features.StageSync
{
    [HarmonyPatch(typeof(global::UI.UIController))]
    internal static class UIControllerStageSyncPatches
    {
        private static bool IsClientPhaseBlocked(global::UI.UIPhase targetPhase, out string reason)
        {
            reason = "";
            if (CoopSessionState.Role != CoopRole.Client || CoopSessionState.IsApplyingNetworkSync)
            {
                return false;
            }

            // Block Burn Books, Invitation / Reception, and Gacha screens for Clients
            if (targetPhase == global::UI.UIPhase.FloorFeedingBookFixed ||
                targetPhase == global::UI.UIPhase.GachaResult)
            {
                reason = "Only Host can burn books.";
                return true;
            }

            if (targetPhase == global::UI.UIPhase.Invitation ||
                targetPhase == global::UI.UIPhase.Invitation_BookList)
            {
                reason = "Only Host can select receptions and send invitations.";
                return true;
            }

            // Always allow BattleResult so post-battle summary works properly
            if (targetPhase == global::UI.UIPhase.BattleResult)
            {
                return false;
            }

            // Once Host brings Client into BattleSetting, lock Client inside BattleSetting
            // ONLY when CurrentUIPhase is BattleSetting AND the panel is actually active (never block BattleResult / Curtains Closed).
            var uiCtrl = global::UI.UIController.Instance;
            var battleSetting = uiCtrl != null
                ? uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel
                : null;
            if (uiCtrl != null &&
                uiCtrl.CurrentUIPhase == global::UI.UIPhase.BattleSetting &&
                battleSetting != null && battleSetting.gameObject.activeInHierarchy)
            {
                bool allowedFromBattleSetting =
                    targetPhase == global::UI.UIPhase.BattleSetting ||
                    targetPhase == global::UI.UIPhase.Librarian ||
                    targetPhase == global::UI.UIPhase.Librarian_CardList ||
                    targetPhase == global::UI.UIPhase.Customize_Librarian ||
                    targetPhase == global::UI.UIPhase.Custom_CoreBook ||
                    targetPhase == global::UI.UIPhase.Story ||
                    targetPhase == global::UI.UIPhase.BattleResult;

                if (!allowedFromBattleSetting)
                {
                    reason = "Locked in Battle Setting — waiting for Host to begin stage.";
                    return true;
                }
            }

            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIController.CallUIPhase), new Type[] { typeof(global::UI.UIPhase) })]
        private static bool CallUIPhase_Enum_Prefix(global::UI.UIPhase phase)
        {
            if (IsClientPhaseBlocked(phase, out string reason))
            {
                CoopSessionState.StatusMessage = reason;
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIController.CallUIPhase), new Type[] { typeof(int) })]
        private static bool CallUIPhase_Int_Prefix(int phase)
        {
            if (IsClientPhaseBlocked((global::UI.UIPhase)phase, out string reason))
            {
                CoopSessionState.StatusMessage = reason;
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIController.CallUIPhase_FullTransitionAnim), new Type[] { typeof(global::UI.UIPhase), typeof(Action) })]
        private static bool CallUIPhase_FullTransitionAnim_Prefix(global::UI.UIPhase phase)
        {
            if (IsClientPhaseBlocked(phase, out string reason))
            {
                CoopSessionState.StatusMessage = reason;
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIController.CallUIPhase_RevelAnim), new Type[] { typeof(global::UI.UIPhase) })]
        private static bool CallUIPhase_RevelAnim_Prefix(global::UI.UIPhase phase)
        {
            if (IsClientPhaseBlocked(phase, out string reason))
            {
                CoopSessionState.StatusMessage = reason;
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.SetCurrentSephirah), new Type[] { typeof(SephirahType) })]
        private static void SetCurrentSephirah_Postfix(global::UI.UIController __instance, SephirahType targetSephirah)
        {
            // Clients can browse/edit any floor freely; Host's selected floor is enforced authoritatively on StartBattle.
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIController.BackBattlePrepare))]
        private static bool BackBattlePrepare_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Locked in Battle Setting — waiting for Host.";
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.BackBattlePrepare))]
        private static void BackBattlePrepare_Postfix()
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStageLeavePrepare();
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIController.OnClickStartCreatureStage), new Type[] { typeof(SephirahType) })]
        private static bool OnClickStartCreatureStage_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Only Host can start Abnormality/Realization battles.";
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.OpenStory), new Type[] { typeof(string), typeof(StoryRoot.OnEndStoryFunc), typeof(bool) })]
        private static void OpenStory_String_Postfix(string story, bool skipEnable)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStoryOpen(story, skipEnable);
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.OpenStory), new Type[] { typeof(StageStoryInfo), typeof(StoryRoot.OnEndStoryFunc), typeof(bool), typeof(bool), typeof(bool) })]
        private static void OpenStory_StageStoryInfo_Postfix(StageStoryInfo storyInfo, bool skipEnable)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            if (storyInfo == null) return;

            if (!string.IsNullOrEmpty(storyInfo.story))
            {
                StageSyncService.HostBroadcastStoryOpen(storyInfo.story, skipEnable);
            }
            else
            {
                StageSyncService.HostBroadcastStoryOpen(storyInfo.chapter, storyInfo.group, storyInfo.episode, skipEnable);
            }
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.OpenStory), new Type[] { typeof(int), typeof(int), typeof(int), typeof(StoryRoot.OnEndStoryFunc), typeof(bool), typeof(bool), typeof(bool) })]
        private static void OpenStory_Ints_Postfix(int chapter, int group, int episode, bool skipEnable)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStoryOpen(chapter, group, episode, skipEnable);
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.PrepareBattle), new Type[] { typeof(StageClassInfo), typeof(List<DropBookXmlInfo>) })]
        private static void PrepareBattle_Postfix(global::UI.UIController __instance, StageClassInfo stageInfo, List<DropBookXmlInfo> selectedBooks)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStagePrepare(stageInfo, __instance.CurrentSephirah, selectedBooks, false, false, false);
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.PrepareBattleBluePrimary), new Type[] { typeof(StageClassInfo), typeof(SephirahType) })]
        private static void PrepareBattleBluePrimary_Postfix(StageClassInfo stageinfo, SephirahType sep)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStagePrepare(stageinfo, sep, null, false, true, false);
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.PrepareBattleEndContents), new Type[] { typeof(StageClassInfo), typeof(bool), typeof(bool), typeof(bool), typeof(bool) })]
        private static void PrepareBattleEndContents_Postfix(global::UI.UIController __instance, StageClassInfo stageinfo)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStagePrepare(stageinfo, __instance.CurrentSephirah, null, false, false, true);
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIController.OnClickStartCreatureStage), new Type[] { typeof(SephirahType) })]
        private static void OnClickStartCreatureStage_Postfix(SephirahType targetSephirah)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            var stageInfo = StageController.Instance?.GetStageModel()?.ClassInfo;
            StageSyncService.HostBroadcastStagePrepare(stageInfo, targetSephirah, null, true, false, false);
        }

        [HarmonyPrefix]
        [HarmonyPatch("StartBattle")]
        private static bool StartBattle_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client &&
                !CoopSessionState.IsApplyingNetworkSync &&
                !StageSyncService.IsClientAuthorizedToStartBattle)
            {
                CoopSessionState.StatusMessage = "Only Host can start the battle.";
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch("StartBattle")]
        private static void StartBattle_Postfix()
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStageStartBattle();
        }
    }

    [HarmonyPatch(typeof(global::UI.UIBattleSettingPanel))]
    internal static class BattleSettingTogglePatches
    {
        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.SetToggles))]
        private static void SetToggles_Postfix(global::UI.UIBattleSettingPanel __instance)
        {
            if (CoopSessionState.Role == CoopRole.Offline || __instance == null) return;
            var slots = __instance.currentAvailbleUnitslots;
            if (slots == null || slots.Count == 0) return;

            int desired = CoopSessionState.GetDesiredUnitCount();
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i] == null) continue;
                if (i < desired)
                {
                    slots[i].SetYesToggleState();
                }
                else
                {
                    slots[i].SetNoToggleState();
                }
            }
            __instance.SetAvailibleText();

            if (CoopSessionState.Role == CoopRole.Host && !CoopSessionState.IsApplyingNetworkSync)
            {
                StageSyncService.HostBroadcastBattleToggles();
            }
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.GetAvailableMaxState))]
        private static bool GetAvailableMaxState_Prefix(ref bool __result)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return true;
            // Allow Host to enable all Lobby slots (up to 5) even on stages with smaller default unit caps
            __result = false;
            return false;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.SelectedToggles))]
        private static bool SelectedToggles_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Only Host can toggle which librarians deploy.";
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.SelectedToggles))]
        private static void SelectedToggles_Postfix()
        {
            if (CoopSessionState.Role == CoopRole.Host && !CoopSessionState.IsApplyingNetworkSync)
            {
                StageSyncService.HostBroadcastBattleToggles();
            }
        }
    }

    [HarmonyPatch(typeof(StoryRoot))]
    internal static class StoryRootSyncPatches
    {
        [HarmonyPostfix]
        [HarmonyPatch(nameof(StoryRoot.EndStory), new Type[] { typeof(bool) })]
        private static void EndStory_Postfix(bool forcely)
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStoryEnd(forcely);
        }
    }

    [HarmonyPatch(typeof(global::UI.UIBattleSettingPanel))]
    internal static class BattleSettingClientGuardPatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.OnClickBattleStart))]
        private static bool OnClickBattleStart_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Waiting for Host to begin the stage.";
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.OnClickBattleStart))]
        private static void OnClickBattleStart_Postfix()
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStageStartBattle();
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.OnClickBackButton))]
        private static bool OnClickBackButton_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Locked in Battle Setting — waiting for Host.";
                return false;
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.OnClickBackButton))]
        private static void OnClickBackButton_Postfix()
        {
            if (CoopSessionState.Role != CoopRole.Host || CoopSessionState.IsApplyingNetworkSync) return;
            StageSyncService.HostBroadcastStageLeavePrepare();
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIBattleSettingPanel.OnCancel))]
        private static bool OnCancel_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Locked in Battle Setting — waiting for Host.";
                return false;
            }
            return true;
        }
    }

    [HarmonyPatch(typeof(global::UI.UIInvitationRightMainPanel))]
    internal static class InvitationClientGuardPatch
    {
        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIInvitationRightMainPanel.OnClickSendButton))]
        private static bool OnClickSendButton_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Only Host can send invitations.";
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIInvitationRightMainPanel.OnClickSendButtonForBlue))]
        private static bool OnClickSendButtonForBlue_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Only Host can send invitations.";
                return false;
            }
            return true;
        }

        [HarmonyPrefix]
        [HarmonyPatch(nameof(global::UI.UIInvitationRightMainPanel.SendInvitation))]
        private static bool SendInvitation_Prefix()
        {
            if (CoopSessionState.Role == CoopRole.Client && !CoopSessionState.IsApplyingNetworkSync)
            {
                CoopSessionState.StatusMessage = "Only Host can send invitations.";
                return false;
            }
            return true;
        }
    }
}
