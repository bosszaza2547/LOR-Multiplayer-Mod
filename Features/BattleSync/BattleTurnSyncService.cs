using System;
using System.Collections.Generic;
using RuinaSimpleCoop.Core;
using RuinaSimpleCoop.Features.EmotionEgo;
using RuinaSimpleCoop.Features.Lobby;
using RuinaSimpleCoop.Network;
using RuinaSimpleCoop.Network.Packets;
using UnityEngine;

namespace RuinaSimpleCoop.Features.BattleSync
{
    /// <summary>
    /// Coordinates Battle Ready indicators, Host-only Turn Start, battle lifecycle state,
    /// and Disconnect Takeover / Reconnect recovery.
    /// </summary>
    public static class BattleTurnSyncService
    {
        private static readonly Queue<BattleTurnStartSyncPacket> PendingTurnStarts = new Queue<BattleTurnStartSyncPacket>();
        private static readonly Queue<BattleRollDiceSyncPacket> PendingRollActions = new Queue<BattleRollDiceSyncPacket>();
        private static readonly HashSet<string> HostReadyScenePlayers = new HashSet<string>();
        private static int _lastDismissedFinalUiSessionId = -1;
        private static bool _pendingVictoryDismiss;
        private static int _pendingVictoryDismissSessionId;
        private static readonly HarmonyLib.AccessTools.FieldRef<BattleFinalEndUI, BattleFinalEndUI.AfterAnimEvent> FinalEndFuncRef =
            HarmonyLib.AccessTools.FieldRefAccess<BattleFinalEndUI, BattleFinalEndUI.AfterAnimEvent>("_endFunc");
        private static readonly System.Reflection.FieldInfo FinalEndAnimatorField =
            HarmonyLib.AccessTools.Field(typeof(BattleFinalEndUI), "_animator");
        private static bool _isBattleSceneActive;
        private static int _activeBattleSessionId;
        private static float _hostSceneBarrierStartedAt;
        private static bool _hostSceneBarrierForced;
        private static bool _pendingHostPostBattleRestore;
        private static float _hostPostBattleRestoreAt;

        public const float HostSceneBarrierTimeoutSeconds = 15.0f;

        public static bool IsApplyingTurnStart { get; private set; }
        public static bool IsApplyingRollSync { get; private set; }
        public static bool IsBattleActive =>
            _isBattleSceneActive &&
            StageController.Instance != null &&
            StageController.Instance.State == StageController.StageState.Battle;
        public static bool IsInCardSelectionPhase =>
            IsBattleActive && StageController.Instance.Phase == StageController.StagePhase.ApplyLibrarianCardPhase;

        public static void Reset()
        {
            PendingTurnStarts.Clear();
            PendingRollActions.Clear();
            HostReadyScenePlayers.Clear();
            _isBattleSceneActive = false;
            _activeBattleSessionId = 0;
            _lastDismissedFinalUiSessionId = -1;
            _pendingVictoryDismiss = false;
            _pendingVictoryDismissSessionId = 0;
            _hostSceneBarrierStartedAt = 0f;
            _hostSceneBarrierForced = false;
            _pendingHostPostBattleRestore = false;
            BattleRoundStateSyncService.Reset();
            BattleActionQueueSyncService.Reset();
            BattleCombatDiceStreamService.Reset();
            BattlePostActionSyncService.Reset();
            BattleCardSyncService.ClearPendingCardActions();
            BattleDiceDeterminismService.Reset();
            PerPlayerEmotionService.Reset();
            IsApplyingTurnStart = false;
            IsApplyingRollSync = false;
            CoopSessionState.IsWaitingForBattleEnd = false;
            StageSync.StageSyncService.ResetSessionIds();
        }

        public static void OnBattleStarted()
        {
            // Do NOT clear PendingRollActions or PendingRoundSeeds here — Host may have already
            // sent Act 2 packets while Client was still finishing Act 1's Victory screen!
            _isBattleSceneActive = true;
            _activeBattleSessionId = StageSync.StageSyncService.CurrentBattleSessionId;
            _hostSceneBarrierStartedAt = Time.realtimeSinceStartup;
            _hostSceneBarrierForced = false;
            HostReadyScenePlayers.Clear();

            // Guarantee previous Act's Victory/Defeat curtain banner is never left visible in the new Act
            ForceHideVictoryBannerIfVisible();
            if (_pendingVictoryDismiss && _pendingVictoryDismissSessionId < _activeBattleSessionId)
            {
                _pendingVictoryDismiss = false;
            }

            // Discard only stale turn starts & round states from older battle sessions
            PruneTurnStarts(_activeBattleSessionId);
            BattleRoundStateSyncService.PruneOlderSessions(_activeBattleSessionId);
            int keepFromPrev = _activeBattleSessionId > 0 ? _activeBattleSessionId - 1 : int.MaxValue;
            BattleActionQueueSyncService.Reset(preserveAfterSessionId: keepFromPrev);
            BattleCombatDiceStreamService.Reset(preserveAfterSessionId: keepFromPrev);
            BattlePostActionSyncService.Reset(preserveAfterSessionId: keepFromPrev);
            BattleDiceDeterminismService.Reset();
            PerPlayerEmotionService.OnBattleStarted();

            // Mode 1 -> Mode 2 transition: reset all Prep Ready (IsReady) AND Battle Ready (IsBattleReady) to false
            ResetAllPrepAndBattleReadyFlags(broadcast: CoopSessionState.Role == CoopRole.Host);

            if (CoopSessionState.Role == CoopRole.Host)
            {
                BattleRngAndSpeedService.HostGenerateAndBroadcastSeed(BattleSeedPhase.StartBattle, 0);
                BattleRngAndSpeedService.HostBroadcastTimeLevel(BattleRngAndSpeedService.GetCurrentTimeLevel());
            }
            else if (CoopSessionState.Role == CoopRole.Client)
            {
                var readyPkt = new BattleSceneReadyPacket
                {
                    PlayerId = CoopSessionState.LocalPlayerId,
                    BattleSessionId = _activeBattleSessionId
                };
                CoopLobbyManager.ClientSend(PacketType.BattleSceneReady, JsonUtility.ToJson(readyPkt));
            }
        }

        public static void HostHandleClientSceneReady(LobbyPlayerState sender, BattleSceneReadyPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Host || sender == null || pkt == null) return;
            if (pkt.BattleSessionId != _activeBattleSessionId && _activeBattleSessionId > 0) return;
            HostReadyScenePlayers.Add(sender.PlayerId);
        }

        public static void HostForceStartBattleScene()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            _hostSceneBarrierForced = true;
            CoopSessionState.StatusMessage = "Host forced battle round start.";
        }

        public static bool IsHostWaitingForClientScenes(out int readyCount, out int expectedCount)
        {
            readyCount = 0;
            expectedCount = 0;
            if (CoopSessionState.Role != CoopRole.Host || _hostSceneBarrierForced) return false;

            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                var p = CoopSessionState.Players[i];
                if (p == null || p.IsHost || p.IsDummy || !p.IsConnected || p.IsWaitingForBattleEnd) continue;
                expectedCount++;
                if (HostReadyScenePlayers.Contains(p.PlayerId))
                {
                    readyCount++;
                }
            }

            if (expectedCount == 0 || readyCount >= expectedCount) return false;
            if (Time.realtimeSinceStartup - _hostSceneBarrierStartedAt >= HostSceneBarrierTimeoutSeconds)
            {
                return false;
            }
            return true;
        }

        public static void OnRoundStarted(int roundTurn)
        {
            while (PendingTurnStarts.Count > 0 &&
                   PendingTurnStarts.Peek().BattleSessionId == _activeBattleSessionId &&
                   PendingTurnStarts.Peek().RoundTurn < roundTurn)
            {
                PendingTurnStarts.Dequeue();
            }
            BattleActionQueueSyncService.OnRoundStarted(roundTurn);
            BattleCombatDiceStreamService.OnRoundStarted(roundTurn);
            BattlePostActionSyncService.OnRoundStarted(roundTurn);
            ResetAllBattleReadyFlags(broadcast: CoopSessionState.Role == CoopRole.Host);
        }

        public static void OnBattleEnded()
        {
            int endedSessionId = _activeBattleSessionId;
            _isBattleSceneActive = false;
            HostReadyScenePlayers.Clear();
            _hostSceneBarrierForced = false;

            // Session-aware cleanup: ONLY drop queued packets from the ended battle (<= endedSessionId),
            // NEVER wipe Act 2 / next-stage packets that arrived while Client was on the Victory screen!
            PruneTurnStarts(endedSessionId + 1);
            PruneRollActions(endedSessionId + 1);
            BattleRngAndSpeedService.Reset(preserveAfterSessionId: endedSessionId);
            BattleRoundStateSyncService.Reset(preserveAfterSessionId: endedSessionId);
            BattleActionQueueSyncService.Reset(preserveAfterSessionId: endedSessionId);
            BattleCombatDiceStreamService.Reset(preserveAfterSessionId: endedSessionId);
            BattlePostActionSyncService.Reset(preserveAfterSessionId: endedSessionId);
            BattleDiceDeterminismService.Reset();
            PerPlayerEmotionService.Reset();
            ResetAllBattleReadyFlags(broadcast: false);

            if (CoopSessionState.Role == CoopRole.Host)
            {
                // Defer roster rebuild & snapshot broadcast until the battle scene has fully closed
                // so we never mutate UI panels mid-scene-transition (which causes a post-battle freeze).
                _pendingHostPostBattleRestore = true;
                _hostPostBattleRestoreAt = Time.realtimeSinceStartup + 0.6f;
            }
            else if (CoopSessionState.Role == CoopRole.Client)
            {
                CoopSessionState.IsWaitingForBattleEnd = false;
            }
        }

        private static void PruneTurnStarts(int minSessionIdToKeep)
        {
            var kept = new List<BattleTurnStartSyncPacket>();
            while (PendingTurnStarts.Count > 0)
            {
                var item = PendingTurnStarts.Dequeue();
                if (item != null && item.BattleSessionId >= minSessionIdToKeep)
                {
                    kept.Add(item);
                }
            }
            for (int i = 0; i < kept.Count; i++) PendingTurnStarts.Enqueue(kept[i]);
        }

        private static void PruneRollActions(int minSessionIdToKeep)
        {
            var kept = new List<BattleRollDiceSyncPacket>();
            while (PendingRollActions.Count > 0)
            {
                var item = PendingRollActions.Dequeue();
                if (item != null && item.BattleSessionId >= minSessionIdToKeep)
                {
                    kept.Add(item);
                }
            }
            for (int i = 0; i < kept.Count; i++) PendingRollActions.Enqueue(kept[i]);
        }

        private static void ResetAllPrepAndBattleReadyFlags(bool broadcast)
        {
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                CoopSessionState.Players[i].IsReady = false;
                CoopSessionState.Players[i].IsBattleReady = false;
            }

            if (broadcast && CoopSessionState.Role == CoopRole.Host)
            {
                CoopLobbyManager.HostBroadcastCurrentLobbyState(null);
            }
        }

        public static void TickHost()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            if (!_pendingHostPostBattleRestore) return;
            if (IsBattleActive) return;
            if (Time.realtimeSinceStartup < _hostPostBattleRestoreAt) return;

            _pendingHostPostBattleRestore = false;
            try
            {
                CoopLobbyManager.HostOnBattleEndedRestoreReconnects();
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] TickHost post-battle restore warning: {ex.Message}");
            }
        }

        public static void SetLocalBattleReady(bool ready)
        {
            if (CoopSessionState.Role == CoopRole.Offline) return;

            if (CoopSessionState.Role == CoopRole.Host)
            {
                var local = CoopSessionState.GetLocalPlayer();
                if (local != null)
                {
                    local.IsBattleReady = ready;
                    CoopLobbyManager.HostBroadcastCurrentLobbyState(null);
                }
                return;
            }

            if (CoopSessionState.Role == CoopRole.Client)
            {
                var local = CoopSessionState.GetLocalPlayer();
                if (local != null) local.IsBattleReady = ready;

                var pkt = new BattleReadyTogglePacket
                {
                    PlayerId = CoopSessionState.LocalPlayerId,
                    IsReady = ready
                };
                CoopLobbyManager.ClientSend(PacketType.BattleReadyToggle, JsonUtility.ToJson(pkt));
            }
        }

        public static void HostHandleBattleReadyToggle(LobbyPlayerState sender, BattleReadyTogglePacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Host || sender == null || pkt == null) return;
            sender.IsBattleReady = pkt.IsReady;
            CoopLobbyManager.HostBroadcastCurrentLobbyState(
                $"{sender.PlayerName} is {(pkt.IsReady ? "Ready for combat" : "still picking cards")}.");
        }

        /// <summary>
        /// Called on Host right when CompleteApplyingLibrarianCardPhase begins.
        /// Captures the authoritative card assignments for all librarians + generates combat RNG seed
        /// and broadcasts to all Clients so their turn resolution starts in lockstep.
        /// </summary>
        public static void HostBroadcastTurnStart(bool auto)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;

            var stage = StageController.Instance;
            int roundTurn = stage != null ? stage.RoundTurn : 0;
            int combatSeed = BattleRngAndSpeedService.GenerateSeed(roundTurn, BattleSeedPhase.CombatStart);
            BattleRngAndSpeedService.ApplySeed(combatSeed);
            BattleDiceDeterminismService.OnCombatStarted(roundTurn, combatSeed);

            // Reset everyone's Battle Ready to Not Ready (Red) as soon as Host starts the turn/dice roll
            ResetAllBattleReadyFlags(broadcast: true);

            var pkt = new BattleTurnStartSyncPacket
            {
                BattleSessionId = _activeBattleSessionId,
                RoundTurn = roundTurn,
                CombatSeed = combatSeed,
                Auto = auto,
                Assignments = BattleCardSyncService.CaptureAllLibrarianAssignments()
            };

            CoopLobbyManager.HostBroadcast(PacketType.BattleTurnStartSync, PacketSerializer.Serialize(pkt));
            CoopSessionState.StatusMessage = $"Combat started (Round {roundTurn}).";
        }

        public static void HostBroadcastRollDiceAction(int action)
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            var stage = StageController.Instance;
            var pkt = new BattleRollDiceSyncPacket
            {
                BattleSessionId = _activeBattleSessionId,
                Action = action,
                RoundTurn = stage != null ? stage.RoundTurn : 0,
                StagePhase = stage != null ? (int)stage.Phase : -1
            };
            CoopLobbyManager.HostBroadcast(PacketType.BattleRollDiceSync, JsonUtility.ToJson(pkt));
        }

        public static void ClientReceiveRollDiceAction(BattleRollDiceSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;

            // Action 2 (Host dismissed Victory/Defeat banner) is handled independently of
            // PendingRollActions so EndBattle cleanup / RoundTurn / StageState never drops it!
            if (pkt.Action == 2)
            {
                _pendingVictoryDismiss = true;
                if (pkt.BattleSessionId > _pendingVictoryDismissSessionId)
                {
                    _pendingVictoryDismissSessionId = pkt.BattleSessionId;
                }
                if (TryDismissVictoryBannerOnClient())
                {
                    _pendingVictoryDismiss = false;
                }
                return;
            }

            PendingRollActions.Enqueue(pkt);
            TryApplyPendingRollActionOnClient();
        }

        public static void ClientReceiveTurnStart(BattleTurnStartSyncPacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            PendingTurnStarts.Enqueue(pkt);
            TryApplyPendingTurnStartOnClient();
        }

        public static void ClientHandleBattleStateNotice(BattleStateNoticePacket pkt)
        {
            if (CoopSessionState.Role != CoopRole.Client || pkt == null) return;
            CoopSessionState.IsWaitingForBattleEnd = pkt.WaitingForBattleEnd;
            if (!string.IsNullOrEmpty(pkt.Notice))
            {
                CoopSessionState.StatusMessage = pkt.Notice;
            }
        }

        /// <summary>
        /// Called every frame from CoopRuntimeBehaviour.Update() on Client to advance
        /// Speed Dice Roll / ApplyLibrarianCardPhase as soon as the Host's sync arrives.
        /// </summary>
        public static void TickClient()
        {
            if (CoopSessionState.Role != CoopRole.Client) return;
            if (_pendingVictoryDismiss && TryDismissVictoryBannerOnClient())
            {
                _pendingVictoryDismiss = false;
            }
            BattleRoundStateSyncService.TickClient();
            BattleCardSyncService.FlushPendingClientCardActions();
            if (PendingRollActions.Count > 0)
            {
                TryApplyPendingRollActionOnClient();
            }
            if (PendingTurnStarts.Count > 0)
            {
                TryApplyPendingTurnStartOnClient();
            }
        }

        public static void ForceHideVictoryBannerIfVisible()
        {
            try
            {
                var ui = BattleManagerUI.Instance;
                var finalUi = ui?.ui_unitListInfoSummary?.battleFinalEndUI;
                if (finalUi == null) return;

                var anim = FinalEndAnimatorField != null ? FinalEndAnimatorField.GetValue(finalUi) as Component : null;
                if (anim != null && anim.gameObject.activeSelf)
                {
                    anim.gameObject.SetActive(false);
                }
                finalUi.OnDisableUI();
                if (FinalEndFuncRef != null) FinalEndFuncRef(finalUi) = null;
            }
            catch { }
        }

        /// <summary>
        /// Dismisses the in-battle Victory / Defeat curtain banner (BattleFinalEndUI) on Client
        /// when Host has already moved past it or started the next stage.
        /// Uses vanilla's own OnSubmit() callback ONCE per battle session so Act 1 -> Act 2
        /// transitions cleanly without leaving the banner stuck on screen.
        /// </summary>
        public static bool TryDismissVictoryBannerOnClient()
        {
            if (CoopSessionState.Role != CoopRole.Client) return false;
            if (_lastDismissedFinalUiSessionId == _activeBattleSessionId && _activeBattleSessionId > 0) return false;

            var ui = BattleManagerUI.Instance;
            if (ui == null) return false;

            var finalUi = ui.ui_unitListInfoSummary != null ? ui.ui_unitListInfoSummary.battleFinalEndUI : null;
            if (finalUi == null) return false;

            var anim = FinalEndAnimatorField != null ? FinalEndAnimatorField.GetValue(finalUi) as Component : null;
            bool bannerVisible = anim != null
                ? anim.gameObject.activeInHierarchy
                : finalUi.gameObject.activeInHierarchy;
            if (!bannerVisible) return false;

            // Only submit once EndFinalBattle() has wired _endFunc so we never fire prematurely
            var endFunc = FinalEndFuncRef != null ? FinalEndFuncRef(finalUi) : null;
            if (endFunc == null) return false;

            try
            {
                _lastDismissedFinalUiSessionId = _activeBattleSessionId;
                _pendingVictoryDismiss = false;
                finalUi.OnSubmit();
                if (FinalEndFuncRef != null) FinalEndFuncRef(finalUi) = null;
                if (anim != null && anim.gameObject.activeSelf)
                {
                    anim.gameObject.SetActive(false);
                }
                finalUi.OnDisableUI();
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] TryDismissVictoryBannerOnClient warning: {ex.Message}");
                return false;
            }
        }

        private static void TryApplyPendingRollActionOnClient()
        {
            if (PendingRollActions.Count == 0) return;
            var stage = StageController.Instance;
            if (stage == null || stage.State != StageController.StageState.Battle) return;

            while (PendingRollActions.Count > 0)
            {
                var pkt = PendingRollActions.Peek();

                // Discard stale actions from earlier rounds
                if (pkt.RoundTurn < stage.RoundTurn)
                {
                    PendingRollActions.Dequeue();
                    continue;
                }

                // Action 2: Host dismissed Victory / Defeat curtain banner (BattleFinalEndUI)
                if (pkt.Action == 2)
                {
                    if (TryDismissVictoryBannerOnClient())
                    {
                        PendingRollActions.Dequeue();
                        continue;
                    }
                    // Wait until Client reaches EndBattle / Victory banner
                    return;
                }

                // Wait until Client reaches the same round
                if (stage.RoundTurn < pkt.RoundTurn) return;

                // If Client already rolled dice or moved into CardSelection / Combat, drop stale roll/skip actions for this round
                if (stage.Phase != StageController.StagePhase.RoundStartPhase_UI &&
                    stage.Phase != StageController.StagePhase.RoundStartPhase_System)
                {
                    PendingRollActions.Dequeue();
                    continue;
                }

                // SkipRoundStartUI (Action 1) only executes in RoundStartPhase_UI (0).
                // If Client is already in RoundStartPhase_System (1), drop the stale Skip so StopSpeedDiceRoll behind it isn't blocked!
                if (pkt.Action == 1)
                {
                    if (stage.Phase == StageController.StagePhase.RoundStartPhase_System)
                    {
                        PendingRollActions.Dequeue();
                        continue;
                    }
                }
                // StopSpeedDiceRoll (Action 0) only executes in RoundStartPhase_System (1) AFTER
                // RoundStartPhase_System has actually run (consumed RoundSeed & initialized speed dice).
                // If Client is still in RoundStartPhase_UI (0), skip intro UI first and keep Action 0 queued.
                // If Client is in RoundStartPhase_System (1) but hasn't run RoundStartPhase_System yet, wait!
                else if (pkt.Action == 0)
                {
                    if (stage.Phase == StageController.StagePhase.RoundStartPhase_UI)
                    {
                        try
                        {
                            IsApplyingRollSync = true;
                            stage.SkipRoundStartUI();
                        }
                        catch { }
                        finally { IsApplyingRollSync = false; }
                        return;
                    }

                    if (!BattlePhasePatches.HasClientRunRoundStartSystem(stage.RoundTurn))
                    {
                        return;
                    }
                }

                PendingRollActions.Dequeue();

                try
                {
                    IsApplyingRollSync = true;
                    if (pkt.Action == 0)
                    {
                        stage.StopSpeedDiceRoll();
                    }
                    else if (pkt.Action == 1)
                    {
                        stage.SkipRoundStartUI();
                    }
                }
                catch (Exception ex)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] TryApplyPendingRollActionOnClient warning: {ex.Message}");
                }
                finally
                {
                    IsApplyingRollSync = false;
                }
            }
        }

        /// <summary>
        /// Bulletproof catch-up called when Host's BattleRoundStateSync for the current round
        /// has already arrived (meaning Host already rolled speed dice and entered CardSelection),
        /// ensuring Client never gets stuck waiting to roll speed dice.
        /// </summary>
        public static void ClientTryAutoAdvanceRollPhase(StageController stage)
        {
            if (CoopSessionState.Role != CoopRole.Client || stage == null) return;

            if (stage.Phase == StageController.StagePhase.RoundStartPhase_UI)
            {
                try
                {
                    IsApplyingRollSync = true;
                    stage.SkipRoundStartUI();
                }
                catch { }
                finally { IsApplyingRollSync = false; }
            }
            else if (stage.Phase == StageController.StagePhase.RoundStartPhase_System &&
                     BattlePhasePatches.HasClientRunRoundStartSystem(stage.RoundTurn))
            {
                try
                {
                    IsApplyingRollSync = true;
                    stage.StopSpeedDiceRoll();
                }
                catch { }
                finally { IsApplyingRollSync = false; }
            }
        }

        private static void TryApplyPendingTurnStartOnClient()
        {
            if (PendingTurnStarts.Count == 0) return;
            var stage = StageController.Instance;
            if (stage == null || stage.State != StageController.StageState.Battle) return;

            while (PendingTurnStarts.Count > 0 && PendingTurnStarts.Peek().RoundTurn < stage.RoundTurn)
            {
                PendingTurnStarts.Dequeue();
            }

            if (PendingTurnStarts.Count == 0) return;
            var nextPkt = PendingTurnStarts.Peek();

            // Wait until Client reaches the same round
            if (stage.RoundTurn < nextPkt.RoundTurn) return;

            // Safety catch-up: Host already started combat for this round, so if Client is still
            // waiting in RoundStartPhase_UI or RoundStartPhase_System (unrolled dice), advance it immediately!
            if (stage.Phase == StageController.StagePhase.RoundStartPhase_UI)
            {
                try
                {
                    IsApplyingRollSync = true;
                    stage.SkipRoundStartUI();
                }
                catch { }
                finally { IsApplyingRollSync = false; }
                return;
            }
            if (stage.Phase == StageController.StagePhase.RoundStartPhase_System)
            {
                if (!BattlePhasePatches.HasClientRunRoundStartSystem(stage.RoundTurn)) return;
                try
                {
                    IsApplyingRollSync = true;
                    stage.StopSpeedDiceRoll();
                }
                catch { }
                finally { IsApplyingRollSync = false; }
                return;
            }

            if (stage.Phase != StageController.StagePhase.ApplyLibrarianCardPhase) return;

            var pkt = PendingTurnStarts.Dequeue();

            try
            {
                IsApplyingTurnStart = true;

                // Apply authoritative librarian card assignments so both sides match 100%
                try
                {
                    BattleCardSyncService.ApplyAuthoritativeTurnAssignments(pkt.Assignments);
                }
                catch (Exception assignEx)
                {
                    Debug.LogWarning($"[RuinaSimpleCoop] ApplyAuthoritativeTurnAssignments warning: {assignEx.Message}");
                }

                // Apply combat RNG seed right before combat phase starts
                BattleRngAndSpeedService.ApplySeed(pkt.CombatSeed);
                BattleDiceDeterminismService.OnCombatStarted(pkt.RoundTurn, pkt.CombatSeed);
                ResetAllBattleReadyFlags(broadcast: false);

                // Always pass auto: true on Client so vanilla's (!auto && !_bFirstInputEntered) guard
                // never silently drops the turn start when Client didn't click/press anything this round!
                stage.CompleteApplyingLibrarianCardPhase(true);
                CoopSessionState.StatusMessage = $"Combat started (Round {pkt.RoundTurn}).";
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] TryApplyPendingTurnStartOnClient warning: {ex.Message}");
            }
            finally
            {
                IsApplyingTurnStart = false;
            }
        }

        public static void HostTriggerStartTurnFromHud()
        {
            if (CoopSessionState.Role != CoopRole.Host) return;
            if (!IsInCardSelectionPhase) return;

            try
            {
                StageController.Instance?.CompleteApplyingLibrarianCardPhase(true);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RuinaSimpleCoop] HostTriggerStartTurnFromHud warning: {ex.Message}");
            }
        }

        public static void ResetAllBattleReadyFlags(bool broadcast)
        {
            for (int i = 0; i < CoopSessionState.Players.Count; i++)
            {
                CoopSessionState.Players[i].IsBattleReady = false;
            }

            if (broadcast && CoopSessionState.Role == CoopRole.Host)
            {
                CoopLobbyManager.HostBroadcastCurrentLobbyState(null);
            }
        }
    }
}
