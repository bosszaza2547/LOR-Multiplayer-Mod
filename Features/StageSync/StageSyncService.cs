using System;
using System.Collections.Generic;
using HarmonyLib;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Features.Loadout;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using StoryScene;
using UnityEngine;

namespace RuinaSimpleCoop.Features.StageSync
{
    /// <summary>
    /// Synchronizes Story cutscenes, Battle Setting preparation, and Stage Entry
    /// from Host to all Clients, including Story-locked solo / Spectator detection.
    /// </summary>
    public static class StageSyncService
    {
        private static float _lastHostStartBattleTime = -10f;
        private static float _lastHostLeavePrepareTime = -10f;
        private static StagePrepareSyncPacket _lastHostPreparePacket;
        private static StageStartBattleSyncPacket _pendingClientStartBattle;
        private static float _pendingStartBattleReceivedAt;
        private static float _nextPendingStartAttemptAt;
        private static float _clientAuthorizedStartUntil = -10f;
        private static bool _pendingStartBattlePrepared;
        private static int _lastEnteredBattleSessionId;
        public static int CurrentBattleSessionId { get; private set; }
        public static bool IsCurrentStageStoryLocked { get; private set; }

        /// <summary>
        /// True while Client has been authorized by Host's StageStartBattleSync to transition
        /// through UIBgScreenChangeAnim.StartBg -> async UIController.StartBattle().
        /// </summary>
        public static bool IsClientAuthorizedToStartBattle =>
            _pendingClientStartBattle != null || Time.realtimeSinceStartup <= _clientAuthorizedStartUntil;

        public static void ResetSessionIds()
        {
            CurrentBattleSessionId = 0;
            _lastEnteredBattleSessionId = 0;
            _pendingClientStartBattle = null;
            _pendingStartBattlePrepared = false;
            _clientAuthorizedStartUntil = -10f;
        }

        public static bool IsStoryLockedStage(StageClassInfo stageInfo)
        {
            // Follow natural slot order (Slot 0 = Host, Slot 1..4 = Clients):
            // Solo stages (1 unit) naturally give Slot 0 to Host; 3-unit stages (e.g. The Head)
            // naturally give Slots 0..2 to the first 3 players without needing a blanket Spectator lock.
            return false;
        }

        // ------------------------------------------------------------------
        // Host Broadcasters
        // ------------------------------------------------------------------

        public static void HostBroadcastStoryOpen(string storyId, bool skipEnable)
        {
            if (CoopSessionState.Role != CoopRole.Host || string.IsNullOrEmpty(storyId)) return;

            var pkt = new StoryOpenSyncPacket
            {
                Mode = 0,
                StoryId = storyId,
                SkipEnable = skipEnable
            };
            CoopLobbyManager.HostBroadcast(PacketType.StoryOpenSync, JsonUtility.ToJson(pkt));
        }

        public static void HostBroadcastStoryOpen(int chapter, int group, int episode, bool skipEnable)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;

            var pkt = new StoryOpenSyncPacket
            {
                Mode = 1,
                Chapter = chapter,
                Group = group,
                Episode = episode,
                SkipEnable = skipEnable
            };
            CoopLobbyManager.HostBroadcast(PacketType.StoryOpenSync, JsonUtility.ToJson(pkt));
        }

        public static void HostBroadcastStoryEnd(bool forcely)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;

            var pkt = new StoryEndSyncPacket { Forcely = forcely };
            CoopLobbyManager.HostBroadcast(PacketType.StoryEndSync, JsonUtility.ToJson(pkt));
        }

        public static void HostBroadcastStagePrepare(
            StageClassInfo stageInfo,
            SephirahType sephirah,
            List<DropBookXmlInfo> selectedBooks,
            bool isCreature,
            bool isBluePrimary,
            bool isEndContents)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;

            bool storyLocked = IsStoryLockedStage(stageInfo);
            IsCurrentStageStoryLocked = storyLocked;

            var pkt = new StagePrepareSyncPacket
            {
                StageId = stageInfo != null && stageInfo.id != null ? stageInfo.id.id : -1,
                StagePackageId = stageInfo != null && stageInfo.id != null ? (stageInfo.id.packageId ?? "") : "",
                Sephirah = (int)sephirah,
                IsCreatureBattle = isCreature,
                IsBluePrimary = isBluePrimary,
                IsEndContents = isEndContents,
                IsStoryLocked = storyLocked
            };

            if (selectedBooks != null)
            {
                for (int i = 0; i < selectedBooks.Count; i++)
                {
                    if (selectedBooks[i] != null && selectedBooks[i].id != null)
                    {
                        pkt.DropBookIds.Add(selectedBooks[i].id.id);
                    }
                }
            }

            _lastHostPreparePacket = pkt;
            CoopLobbyManager.HostBroadcast(PacketType.StagePrepareSync, JsonUtility.ToJson(pkt));
            if (storyLocked)
            {
                CoopSessionState.StatusMessage = "Story-locked stage detected: Host plays solo, Clients spectate.";
            }
        }

        public static void HostSyncCurrentBattleSettingToNewClient(string connId)
        {
            if (CoopSessionState.Role != CoopRole.Host || string.IsNullOrEmpty(connId)) return;
            if (_lastHostPreparePacket == null) return;

            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null || uiCtrl.CurrentUIPhase != global::UI.UIPhase.BattleSetting) return;

            var battleSetting = uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel;
            if (battleSetting != null && battleSetting.gameObject.activeInHierarchy)
            {
                _lastHostPreparePacket.Sephirah = (int)uiCtrl.CurrentSephirah;
                CoopLobbyManager.HostSendTo(connId, PacketType.StagePrepareSync, JsonUtility.ToJson(_lastHostPreparePacket));
            }
        }

        public static void HostBroadcastStageStartBattle()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;

            // Debounce so OnClickBattleStart + UIController.StartBattle don't double-send
            float now = Time.realtimeSinceStartup;
            if (now - _lastHostStartBattleTime < 1.5f) return;
            _lastHostStartBattleTime = now;
            _lastHostPreparePacket = null;

            var stageCtrl = StageController.Instance;
            var stageModel = stageCtrl != null ? stageCtrl.GetStageModel() : null;
            var stageInfo = stageModel != null ? stageModel.ClassInfo : null;
            var uiCtrl = global::UI.UIController.Instance;
            SephirahType sep = uiCtrl != null ? uiCtrl.CurrentSephirah : SephirahType.Keter;

            bool isCreature = stageInfo != null && stageInfo.stageType == StageType.Creature;
            bool storyLocked = IsStoryLockedStage(stageInfo);
            IsCurrentStageStoryLocked = storyLocked;

            // Flush any debounced profile writes before entering battle
            Appearance.PlayerLoadoutProfileService.FlushDirtyProfileImmediate();

            CurrentBattleSessionId++;

            int currentWaveIdx = -1;
            if (stageModel?.waveList != null)
            {
                var frontWave = stageModel.GetFrontAvailableWave();
                if (frontWave != null)
                {
                    currentWaveIdx = stageModel.waveList.IndexOf(frontWave);
                }
            }

            var pkt = new StageStartBattleSyncPacket
            {
                BattleSessionId = CurrentBattleSessionId,
                StageId = stageInfo != null && stageInfo.id != null ? stageInfo.id.id : -1,
                StagePackageId = stageInfo != null && stageInfo.id != null ? (stageInfo.id.packageId ?? "") : "",
                Sephirah = (int)sep,
                CurrentWaveIndex = currentWaveIdx,
                IsCreatureBattle = isCreature,
                IsStoryLocked = storyLocked,
                ClientIsSpectator = storyLocked,
                EnabledSlotIndices = CaptureCurrentBattleSettingEnabledSlots()
            };

            CoopLobbyManager.HostBroadcast(PacketType.StageStartBattleSync, JsonUtility.ToJson(pkt));
        }

        public static void HostBroadcastBattleToggles()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null) return;

            var pkt = new StageToggleSyncPacket
            {
                Sephirah = (int)uiCtrl.CurrentSephirah,
                EnabledSlotIndices = CaptureCurrentBattleSettingEnabledSlots()
            };
            CoopLobbyManager.HostBroadcast(PacketType.StageToggleSync, JsonUtility.ToJson(pkt));
        }

        public static void ClientHandleStageToggleSync(StageToggleSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            ApplyBattleSettingEnabledSlots(pkt.EnabledSlotIndices);
        }

        public static List<int> CaptureCurrentBattleSettingEnabledSlots()
        {
            var result = new List<int>();
            var uiCtrl = global::UI.UIController.Instance;
            var battleSetting = uiCtrl != null
                ? uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel
                : null;
            if (battleSetting == null || battleSetting.currentAvailbleUnitslots == null) return result;

            var slots = battleSetting.currentAvailbleUnitslots;
            for (int i = 0; i < slots.Count; i++)
            {
                if (slots[i] != null && slots[i].IsToggleSelected)
                {
                    result.Add(i);
                }
            }
            return result;
        }

        public static void ApplyBattleSettingEnabledSlots(List<int> enabledIndices)
        {
            if (enabledIndices == null || enabledIndices.Count == 0) return;
            var uiCtrl = global::UI.UIController.Instance;
            var battleSetting = uiCtrl != null
                ? uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel
                : null;
            if (battleSetting == null || battleSetting.currentAvailbleUnitslots == null) return;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                var enabledSet = new HashSet<int>(enabledIndices);
                var slots = battleSetting.currentAvailbleUnitslots;
                for (int i = 0; i < slots.Count; i++)
                {
                    if (slots[i] == null) continue;
                    if (enabledSet.Contains(i))
                    {
                        slots[i].SetYesToggleState();
                    }
                    else
                    {
                        slots[i].SetNoToggleState();
                    }
                }
                battleSetting.SetAvailibleText();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ApplyBattleSettingEnabledSlots warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        public static void HostBroadcastStageFloor(SephirahType sephirah)
        {
            if (CoopSessionState.Role != CoopRole.Host || sephirah == SephirahType.None) return;

            var pkt = new StageFloorSyncPacket { Sephirah = (int)sephirah };
            CoopLobbyManager.HostBroadcast(PacketType.StageFloorSync, JsonUtility.ToJson(pkt));
        }

        public static void HostBroadcastStageLeavePrepare()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            float now = Time.realtimeSinceStartup;
            if (now - _lastHostLeavePrepareTime < 1.0f) return;
            _lastHostLeavePrepareTime = now;

            _lastHostPreparePacket = null;
            CoopLobbyManager.HostBroadcast(PacketType.StageLeavePrepareSync, "{}");
        }

        private static bool _pendingClientLeaveBattleSetting;
        private static float _pendingClientLeaveDeadline;
        private static float _nextClientLeaveRetryAt;

        public static void Tick()
        {
            if (!_pendingClientLeaveBattleSetting) return;

            if (CoopSessionState.Role != CoopRole.Client || Time.realtimeSinceStartup > _pendingClientLeaveDeadline)
            {
                _pendingClientLeaveBattleSetting = false;
                return;
            }

            if (Time.realtimeSinceStartup < _nextClientLeaveRetryAt) return;
            _nextClientLeaveRetryAt = Time.realtimeSinceStartup + 0.25f;

            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null) return;

            var battleSetting = uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel;
            bool stillInBattleSetting = uiCtrl.CurrentUIPhase == global::UI.UIPhase.BattleSetting ||
                                        (battleSetting != null && battleSetting.gameObject.activeInHierarchy);

            if (stillInBattleSetting)
            {
                try
                {
                    CoopSessionState.IsApplyingNetworkSync = true;
                    CleanupClientBattlePrepareState(uiCtrl);
                    uiCtrl.CallUIPhase(global::UI.UIPhase.Sephirah);
                }
                catch { }
                finally
                {
                    CoopSessionState.IsApplyingNetworkSync = false;
                }
            }
            else if (uiCtrl.CurrentUIPhase == global::UI.UIPhase.Sephirah)
            {
                CleanupClientBattlePrepareState(uiCtrl);
                _pendingClientLeaveBattleSetting = false;
            }
        }

        public static void CleanupClientBattlePrepareState(global::UI.UIController uiCtrl = null)
        {
            try
            {
                var sc = StageController.Instance;
                if (sc != null && sc.GetStageModel() != null && !BattleSync.BattleTurnSyncService.IsBattleActive)
                {
                    sc.ClearBattle();
                }
                if (uiCtrl != null)
                {
                    uiCtrl.SetStageInfo(null);
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] CleanupClientBattlePrepareState warning: {ex.Message}");
            }
        }

        public static void ClientHandleStageLeavePrepare()
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            _pendingClientLeaveBattleSetting = true;
            _pendingClientLeaveDeadline = Time.realtimeSinceStartup + 4.0f;
            _nextClientLeaveRetryAt = Time.realtimeSinceStartup + 0.25f;

            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null) return;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                // Clear StageController/BattleSetting state so returning to Main Menu never shows
                // "You will lose this battle and forfeit the books you used for the Invitation."
                CleanupClientBattlePrepareState(uiCtrl);
                uiCtrl.CallUIPhase(global::UI.UIPhase.Sephirah);
                CoopSessionState.StatusMessage = "Host left Battle Setting.";
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleStageLeavePrepare warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        public static void ClientHandleStageFloor(StageFloorSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            SephirahType sep = (SephirahType)pkt.Sephirah;
            if (sep == SephirahType.None) return;

            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null) return;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                uiCtrl.SetCurrentSephirah(sep);
                StageController.Instance?.SetCurrentSephirah(sep);

                var battleSetting = uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel;
                if (battleSetting != null && battleSetting.gameObject.activeInHierarchy)
                {
                    battleSetting.SetCurrentSephirahButton();
                }
                RuinaSimpleCoop.Features.Roster.FloorRosterService.RefreshActiveRosterUi();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleStageFloor warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        // ------------------------------------------------------------------
        // Client Handlers
        // ------------------------------------------------------------------

        public static void ClientHandleStoryOpen(StoryOpenSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null) return;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                StoryRoot.OnEndStoryFunc onEnd = () =>
                {
                    try
                    {
                        CoopSessionState.IsApplyingNetworkSync = true;
                        var ctrl = global::UI.UIController.Instance;
                        if (ctrl != null)
                        {
                            var retMethod = AccessTools.Method(typeof(global::UI.UIController), "ReturnFromEndStory");
                            if (retMethod != null)
                            {
                                retMethod.Invoke(ctrl, null);
                            }
                            else
                            {
                                ctrl.CallUIPhase(global::UI.UIPhase.Sephirah);
                            }
                        }
                    }
                    catch { }
                    finally
                    {
                        CoopSessionState.IsApplyingNetworkSync = false;
                    }
                };

                if (pkt.Mode == 0 && !string.IsNullOrEmpty(pkt.StoryId))
                {
                    uiCtrl.OpenStory(pkt.StoryId, onEnd, pkt.SkipEnable);
                }
                else
                {
                    uiCtrl.OpenStory(pkt.Chapter, pkt.Group, pkt.Episode, onEnd, pkt.SkipEnable, save: false, JustReadStory: true);
                }
                CoopSessionState.StatusMessage = "Watching Host's story scene...";
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleStoryOpen warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        public static void ClientHandleStoryEnd(StoryEndSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                var storyRoot = UnityEngine.Object.FindObjectOfType<StoryRoot>();
                if (storyRoot != null && storyRoot.gameObject.activeInHierarchy)
                {
                    storyRoot.EndStory(pkt.Forcely);
                }
                var uiCtrl = global::UI.UIController.Instance;
                if (uiCtrl != null && uiCtrl.CurrentUIPhase == global::UI.UIPhase.Story)
                {
                    var retMethod = AccessTools.Method(typeof(global::UI.UIController), "ReturnFromEndStory");
                    if (retMethod != null)
                    {
                        retMethod.Invoke(uiCtrl, null);
                    }
                    else
                    {
                        uiCtrl.CallUIPhase(global::UI.UIPhase.Sephirah);
                    }
                }
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleStoryEnd warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        public static void ClientHandleStagePrepare(StagePrepareSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            _pendingClientLeaveBattleSetting = false;

            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null) return;

            IsCurrentStageStoryLocked = pkt.IsStoryLocked;
            CoopSessionState.IsSpectatorMode = pkt.IsStoryLocked;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                SephirahType sep = (SephirahType)pkt.Sephirah;

                if (pkt.IsCreatureBattle && sep != SephirahType.None)
                {
                    uiCtrl.OnClickStartCreatureStage(sep);
                }
                else if (pkt.StageId >= 0)
                {
                    var stageInfo = ResolveStageClassInfo(pkt.StagePackageId, pkt.StageId);
                    if (stageInfo != null)
                    {
                        if (pkt.IsBluePrimary)
                        {
                            uiCtrl.PrepareBattleBluePrimary(stageInfo, sep);
                        }
                        else if (pkt.IsEndContents)
                        {
                            uiCtrl.PrepareBattleEndContents(stageInfo, showstartstory: false, save: false, inv: false, ignoreprepareui: false);
                        }
                        else
                        {
                            var books = ResolveDropBooks(pkt.DropBookIds);
                            uiCtrl.PrepareBattle(stageInfo, books);
                        }
                    }
                }

                if (sep != SephirahType.None)
                {
                    uiCtrl.SetCurrentSephirah(sep);
                }

                CoopSessionState.StatusMessage = pkt.IsStoryLocked
                    ? "Host opened a Story-locked stage (Spectator Mode)."
                    : "Host opened Battle Setting. Waiting for Host to start...";
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleStagePrepare warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        public static void ClientHandleStageStartBattle(StageStartBattleSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            IsCurrentStageStoryLocked = pkt.IsStoryLocked;
            CoopSessionState.IsSpectatorMode = pkt.ClientIsSpectator;
            if (pkt.BattleSessionId > CurrentBattleSessionId)
            {
                CurrentBattleSessionId = pkt.BattleSessionId;
            }

            _pendingClientStartBattle = pkt;
            _pendingStartBattleReceivedAt = Time.realtimeSinceStartup;
            _nextPendingStartAttemptAt = 0f;
            _pendingStartBattlePrepared = false;

            // Try immediately; if Client is still exiting Victory/BattleResult or BattleSetting is still
            // mid-transition, TickClient() will keep retrying cleanly without dropping this packet.
            TickClient();
        }

        public static void TickClient()
        {
            if (_pendingClientStartBattle == null) return;

            if (CoopSessionState.Role != CoopRole.Client)
            {
                _pendingClientStartBattle = null;
                return;
            }

            var pkt = _pendingClientStartBattle;

            // Only consider this start request fulfilled if Client has entered THIS specific battle session
            if (RuinaSimpleCoop.Features.BattleSync.BattleTurnSyncService.IsBattleActive)
            {
                if (_lastEnteredBattleSessionId == pkt.BattleSessionId && pkt.BattleSessionId > 0)
                {
                    _pendingClientStartBattle = null;
                    return;
                }

                // Client is still finishing the PREVIOUS battle (e.g. Victory banner / EndBattlePhase).
                // Auto-dismiss the Victory/Defeat banner if visible so Client exits cleanly and follows Host!
                RuinaSimpleCoop.Features.BattleSync.BattleTurnSyncService.TryDismissVictoryBannerOnClient();
                return;
            }

            float now = Time.realtimeSinceStartup;
            float elapsed = now - _pendingStartBattleReceivedAt;
            if (elapsed > 25.0f)
            {
                Debug.LogWarning("[RuinaSimpleCoop] Pending StageStartBattleSync timed out after 25s.");
                _pendingClientStartBattle = null;
                return;
            }

            var uiCtrl = global::UI.UIController.Instance;
            if (uiCtrl == null) return;

            // If Client is still on the BattleResult (Victory/Defeat summary) screen while Host has
            // already started the next Act/stage, auto-close BattleResult so Client can follow immediately.
            var resultPanel = uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleResult) as global::UI.UIBattleResultPanel;
            if (uiCtrl.CurrentUIPhase == global::UI.UIPhase.BattleResult ||
                (resultPanel != null && resultPanel.IsActivated))
            {
                if (now >= _nextPendingStartAttemptAt)
                {
                    _nextPendingStartAttemptAt = now + 0.4f;
                    try
                    {
                        CoopSessionState.IsApplyingNetworkSync = true;
                        if (resultPanel != null)
                        {
                            resultPanel.OnClickEndBattleButton();
                        }
                        else
                        {
                            uiCtrl.CallUIPhase(global::UI.UIPhase.Sephirah);
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[RuinaSimpleCoop] Auto-close BattleResult warning: {ex.Message}");
                    }
                    finally
                    {
                        CoopSessionState.IsApplyingNetworkSync = false;
                    }
                }
                return;
            }

            var stageModel = StageController.Instance != null ? StageController.Instance.GetStageModel() : null;
            if (stageModel == null && pkt.StageId >= 0)
            {
                if (!_pendingStartBattlePrepared && now >= _nextPendingStartAttemptAt)
                {
                    _pendingStartBattlePrepared = true;
                    _nextPendingStartAttemptAt = now + 0.4f;
                    try
                    {
                        CoopSessionState.IsApplyingNetworkSync = true;
                        var stageInfo = ResolveStageClassInfo(pkt.StagePackageId, pkt.StageId);
                        if (stageInfo != null)
                        {
                            if (pkt.IsCreatureBattle && (SephirahType)pkt.Sephirah != SephirahType.None)
                            {
                                uiCtrl.OnClickStartCreatureStage((SephirahType)pkt.Sephirah);
                            }
                            else
                            {
                                uiCtrl.PrepareBattle(stageInfo, new List<DropBookXmlInfo>());
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        Debug.LogWarning($"[RuinaSimpleCoop] TickClient PrepareBattle warning: {ex.Message}");
                    }
                    finally
                    {
                        CoopSessionState.IsApplyingNetworkSync = false;
                    }
                }
                return;
            }

            var battleSetting = uiCtrl.GetUIPanel(global::UI.UIPanelType.BattleSetting) as global::UI.UIBattleSettingPanel;
            bool battleSettingReady = battleSetting != null &&
                (battleSetting.IsActivated || uiCtrl.CurrentUIPhase == global::UI.UIPhase.BattleSetting);

            // Wait for PrepareBattle's curtain/fade transition to activate UIBattleSettingPanel
            // (up to 3.0s before falling back to direct OnClickGameStart).
            if (!battleSettingReady && elapsed < 3.0f)
            {
                return;
            }

            if (now < _nextPendingStartAttemptAt)
            {
                return;
            }
            // Give UIBgScreenChangeAnim.StartBg (~1s curtain animation) enough time to finish
            // and invoke async UIController.StartBattle() without restarting the animation mid-way.
            _nextPendingStartAttemptAt = now + 2.5f;
            _clientAuthorizedStartUntil = now + 10.0f;

            try
            {
                CoopSessionState.IsApplyingNetworkSync = true;
                SephirahType sep = (SephirahType)pkt.Sephirah;

                if (sep != SephirahType.None)
                {
                    uiCtrl.SetCurrentSephirah(sep);
                    StageController.Instance?.SetCurrentSephirah(sep);
                }

                if (CoopSessionState.Config != null && CoopSessionState.Config.RosterOverrideEnabled)
                {
                    RuinaSimpleCoop.Features.Roster.FloorRosterService.ApplyToAllOpenedFloors(CoopSessionState.GetDesiredUnitCount());
                }

                // Ensure Client's StageModel is on the exact same Act/Wave as Host (e.g. Act 2 Lulu, not Act 1)
                var clientStageModel = StageController.Instance?.GetStageModel();
                if (pkt.CurrentWaveIndex > 0 && clientStageModel?.waveList != null)
                {
                    int limit = Math.Min(pkt.CurrentWaveIndex, clientStageModel.waveList.Count);
                    for (int w = 0; w < limit; w++)
                    {
                        var wave = clientStageModel.waveList[w];
                        if (wave != null && !wave.IsUnavailable())
                        {
                            wave.Defeat();
                        }
                    }
                }

                _lastEnteredBattleSessionId = pkt.BattleSessionId;

                if (battleSettingReady)
                {
                    battleSetting.SetCurrentSephirahButton();
                    if (pkt.EnabledSlotIndices != null && pkt.EnabledSlotIndices.Count > 0)
                    {
                        ApplyBattleSettingEnabledSlots(pkt.EnabledSlotIndices);
                    }
                    battleSetting.OnClickBattleStart();
                }
                else
                {
                    uiCtrl.OnClickGameStart();
                }

                // Clear pending only if the stage actually began transitioning or battle became active
                if (RuinaSimpleCoop.Features.BattleSync.BattleTurnSyncService.IsBattleActive ||
                    (StageController.Instance != null && StageController.Instance.State == StageController.StageState.Battle))
                {
                    _pendingClientStartBattle = null;
                }

                CoopSessionState.StatusMessage = pkt.ClientIsSpectator
                    ? "Entered Battle as Spectator (Story-locked stage)."
                    : "Entered Battle with Host!";
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] ClientHandleStageStartBattle warning: {ex.Message}");
            }
            finally
            {
                CoopSessionState.IsApplyingNetworkSync = false;
            }
        }

        private static StageClassInfo ResolveStageClassInfo(string packageId, int id)
        {
            var list = StageClassInfoList.Instance;
            if (list == null) return null;

            var lorId = string.IsNullOrEmpty(packageId) ? new LorId(id) : new LorId(packageId, id);
            return list.GetData(lorId);
        }

        private static List<DropBookXmlInfo> ResolveDropBooks(List<int> dropBookIds)
        {
            var result = new List<DropBookXmlInfo>();
            if (dropBookIds == null || DropBookXmlList.Instance == null) return result;

            for (int i = 0; i < dropBookIds.Count; i++)
            {
                var info = DropBookXmlList.Instance.GetData(dropBookIds[i]);
                if (info != null)
                {
                    result.Add(info);
                }
            }
            return result;
        }
    }
}
